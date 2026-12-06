# Architecture — Enx.NetCord.Testing

> Document vivant, tenu par l'agent `architect`. Les décisions sont tracées dans `docs/adr/`.
> Les noms de types ci-dessous sont **indicatifs** tant que l'ADR correspondante n'est pas
> « Acceptée ».
>
> **Vue d'ensemble seulement** ([ADR 0016](adr/0016-documentation-governance.md)) : ce fichier
> renvoie aux ADR pour les décisions et à [`docs/technical/`](technical/README.md) pour le détail
> de la conception interne. Un amendement futur s'y résume en une ou deux lignes au plus, avec
> son renvoi. Le détail encore présent ci-dessous migre vers `docs/technical/` (DOC-02 à DOC-04).

## Vue d'ensemble

```
             Code du bot (modules NetCord.Services, handlers Gateway, IHost)
                    │ utilise les vrais types NetCord
     ┌──────────────┼───────────────────────────┬────────────────────────┐
 RestClient     GatewayClient / Sharded      Interaction.CreateFromJson   ASP.NET Core
     │ IRestRequestHandler   │ IWebSocketConnectionProvider   │            │ POST signé
     ▼                       ▼                                ▼            ▼
┌────────────────────────────────────────────────────────────────────────────────┐
│ FakeDiscord (façade publique, IAsyncDisposable)                               │
│  ├─ Rest     : FakeRestRequestHandler → Router → Handlers/<Domaine>           │
│  │             (auth, validation, erreurs Discord, en-têtes rate limit,       │
│  │              enregistrement des requêtes)                                  │
│  ├─ Gateway  : FakeGatewayServer → sessions → FakeWebSocketConnection         │
│  │             (HELLO/IDENTIFY/READY/HEARTBEAT/RESUME, intents, shards)       │
│  ├─ Interactions : requêtes → payload unique → 3 voies → InteractionResult    │
│  ├─ Seed     : builders d'état (guildes, salons, membres, rôles, messages…)   │
│  ├─ Recorded : journal des requêtes REST, frames Gateway                      │
│  └─ State    : FakeDiscordState (source unique) ──StateChange──► Gateway      │
│                ISnowflakeGenerator · TimeProvider · options                    │
└────────────────────────────────────────────────────────────────────────────────┘
```

## Packages

| Package | Dépend de | Contenu |
| --- | --- | --- |
| `Enx.NetCord.Testing` | `NetCord` | État, REST, Gateway, interactions bas niveau, seed, enregistrements, assertions agnostiques |
| `Enx.NetCord.Testing.Services` | + `NetCord.Services` | Harnais modules : enregistrement des commandes contre le fake, exécution avec contextes NetCord, résultats |
| `Enx.NetCord.Testing.Hosting` | + `NetCord.Hosting*`, `Microsoft.AspNetCore.*` (FrameworkReference) | `UseFakeDiscord(...)` pour `IHostBuilder`/`IServiceCollection`, signature Ed25519, helpers `WebApplicationFactory` |

## Couches

### Façade et seed

- [ADR 0004 — Façade, seed et journal](adr/0004-fake-discord-public-api.md) :
  `await using var discord = FakeDiscord.Create(options)` crée un fake isolé et une identité
  bot/application. `discord.CreateRestClient()` fournit un vrai client dont l'appelant est
  propriétaire. Chaque client a son handler en mémoire ; tous ceux du même fake voient le même
  état et alimentent le même journal. `discord.CreateGatewayClient(configuration)` et
  `discord.CreateShardedGatewayClient(configuration)` ([ADR 0009](adr/0009-gateway-fake.md), § 9)
  prennent la configuration NetCord du bot (intents, shard, cache…) et y remplacent le
  transport ; sans argument, les défauts de NetCord, hors transport et seams de temps. Le client
  se démarre, puis `discord.Gateway.WaitForReadyAsync(client)` (section Gateway). Jusqu'à M3-01,
  le WebSocket du fake refuse encore de se connecter
  ([ADR 0008](adr/0008-services-harness.md), M2-12).
- `var channel = discord.Seed.Guild("Test").TextChannel("general")` crée les deux ressources
  immédiatement. La guilde et le salon sont des poignées avec `Id` ; les feuilles renvoient
  des IDs (`Member` renvoie celui de l'utilisateur). Pas de `out`, de `Build()` ni de faux POST.
- [Amendement 04B de l'ADR 0004](adr/0004-fake-discord-public-api.md#amendement-04b--adhésion-du-bot-aux-guildes-seedées)
  (**accepté**) : `Seed.Guild("Test")` inscrit aussi le bot, dans le même commit ;
  `Seed.Guild("Elsewhere", withBot: false)` crée une guilde que le bot ne voit pas, et
  `guild.Member(discord.ApplicationId)` l'y fait entrer plus tard. L'adhésion n'alloue aucun ID.
- [Amendement 04D](adr/0004-fake-discord-public-api.md#amendement-04d--propriétaire-des-guildes-seedées)
  (**accepté**) : toute guilde a un propriétaire stocké, qui est l'un de ses membres. Par défaut,
  `Seed.Guild("Test")` crée dans le même commit un utilisateur `owner` qui n'est pas le bot (un
  ID alloué après celui de la guilde) ; `Seed.Guild("Test", ownerId: alice)` désigne un
  utilisateur existant et l'inscrit, `ownerId: discord.ApplicationId` fait du bot le
  propriétaire. `guild.OwnerId` rend son ID. `owner_id`, `owner`, le départ du bot (`50055`
  s'il est propriétaire) et la protection provisoire du bot et du propriétaire (`50013` :
  expulsion, ban, timeout) lisent cette seule valeur, sans repli sur le bot.
- [Amendement 04E](adr/0004-fake-discord-public-api.md#amendement-04e--seed-dun-ban)
  (**accepté**) : `guild.Ban(userId, reason)` bannit un utilisateur, membre ou non, comme le
  ferait un modérateur, par l'opération d'état de la route. Un membre banni sort de la guilde
  dans le même commit ; aucun message n'est purgé. Le bot et le propriétaire ne se bannissent
  pas par le seed, qui ne lève pas non plus de ban.
- [Amendement 05C](adr/0004-fake-discord-public-api.md#amendement-05c--seed-dun-message-épinglé)
  (**accepté**) : `channel.Message("rules", alice, options: new() { Pinned = true })` crée un
  message déjà épinglé, sans message système type 6. `pinned_at` suit la règle des pins REST :
  horloge tronquée à la seconde, strictement croissant par salon. `SeededMessageOptions` vaut
  pour les trois poignées qui portent des messages.
- [Amendement 04F](adr/0004-fake-discord-public-api.md#amendement-04f--retrait-dun-membre-et-pin-par-un-tiers)
  (**accepté**) : `guild.RemoveMember(userId)` retire un membre comme un départ ou une expulsion
  par un tiers, par l'opération d'état de la route et sans requête REST. Le bot se retire ainsi
  (`guild.RemoveMember(discord.ApplicationId)`), et la guilde lui devient invisible ; le
  propriétaire, bot ou non, ne se retire pas. `channel.Pin(messageId, userId)` fait épingler un
  message existant par un utilisateur : le message système type 6 a cet utilisateur pour auteur.
- Le seed accepte un ID explicite non nul, jamais attribué dans ce fake. Sa milliseconde
  encodée fixe la date de création sans faire reculer l'horloge ni avancer le générateur.
- [ADR 0013 — Hiérarchie et types de salons](adr/0013-channel-hierarchy-and-types.md), § 6 :
  tout salon seedé est une poignée. `guild.Category("Lobby")` rend une `SeededCategory`, d'où
  l'on crée ses salons (`lobby.TextChannel("general")`) ; s'ajoutent `AnnouncementChannel`,
  `VoiceChannel`, `StageChannel` et `ForumChannel`. Un `SeededChannelOptions` facultatif porte
  `Topic`, `Nsfw`, `Slowmode` et `Position` ; une option sans objet pour le type demandé lève
  `ArgumentException` si sa valeur diffère du défaut.
- [ADR 0014 — Salons privés](adr/0014-private-channels-dm-and-group-dm.md), § 3 (**acceptée**) :
  `discord.Seed.DMChannel(alice)` ouvre ou retrouve le DM du bot avec un utilisateur ;
  `discord.Seed.GroupDMChannel([alice, bob], name)` crée un group DM dont le bot est
  propriétaire. Les deux rendent une `SeededDMChannel` (`Id`, `Message`, `Reaction`), où seuls
  le bot et les destinataires du salon écrivent ou réagissent.

### State

- [ADR 0003 — Modèle d'état et concurrence](adr/0003-state-model-and-concurrency.md) :
  un `FakeDiscordState` interne par fake, des dictionnaires mutables pour users, applications,
  guilds, channels, roles, members (clé guilde/utilisateur) et messages en M1.
- Lectures et commits sous un verrou synchrone unique. Seules des valeurs détachées en sortent ;
  la guilde et son rôle `@everyone`, par exemple, sont créés en une seule mutation.
- Au commit, les `StateChange` typés sont ordonnés et mis en file si la Gateway est abonnée.
  Elle les traduit hors verrou ; RESUME rejoue les dispatchs numérotés par session, pas l'état.
- `TimeProvider` et `ISnowflakeGenerator` injectables ; par défaut une horloge virtuelle fixe
  et des Snowflakes Discord strictement croissants, alloués avec un compteur de 22 bits
  par milliseconde.
- [ADR 0013 — Hiérarchie et types de salons](adr/0013-channel-hierarchy-and-types.md) : une
  seule entité de salon pour texte, annonces, voix, stage, catégorie, forum et media, avec un
  bloc par famille (`Voice`, `Forum`) et une table de traits par type (champs applicables,
  groupe de tri, parent permis). Threads en M4-REST-01.
  - Invariants tenus pour tout appelant, seed compris : le parent est une catégorie de la même
    guilde, une catégorie n'a pas de parent et au plus 50 enfants.
  - Supprimer une catégorie détache ses enfants dans le même commit : un `ChannelUpdated` par
    enfant, puis le `ChannelDeleted`.
  - `position` est une valeur stockée, jamais renumérotée chez les voisins ; par défaut, la
    suivante du groupe de tri (textuel, vocal, catégorie). Le listing d'une guilde est rendu par
    ID croissant.
  - Seule conversion de type : texte ↔ annonces (`ChannelTraits.ConvertibleTo`, par type). Pour
    le bot, un salon ne **devient** salon d'annonces que dans une guilde qui a `NEWS`, et aucune
    guilde du fake ne l'a avant M4-REST-10 (révision M1-ADR-05G de l'amendement 05C de
    l'ADR 0005, UR-065 ; à implémenter : PAR-ERR-03G) : par REST, seule la conversion annonces →
    texte aboutit, à sens unique. C'est un contrôle de l'appelant `Bot`, tenu en un seul endroit
    de l'état, pas un invariant : le seed (`Fixture`) crée un salon d'annonces dans toute guilde,
    et la création d'un type 5 par REST reste permise (écart UR-007, E19 ; à observer : UR-010 ;
    jusqu'à M4-REST-10).
- [ADR 0014 — Salons privés](adr/0014-private-channels-dm-and-group-dm.md) (**acceptée**) : le
  group DM (type 3) est une ligne de la table de traits, de la même famille que le DM, avec un
  bloc `Group` (propriétaire, icône, application, `managed`).
  - `RecipientIds` liste les participants autres que le bot. Tout salon privé de l'état contient
    le bot : aucune règle d'accès ne s'ajoute. Le bot n'est jamais son propre destinataire :
    l'état refuse le DM avec soi-même (403 `50007` par REST, `ArgumentException` au seed).
  - Invariants : neuf destinataires au plus (dix participants avec le bot), dix group DM au
    plus ; dans un salon privé, seuls ses participants écrivent ou réagissent.
  - Quand le bot quitte un group DM, le salon sort de l'état avec ses messages (`ChannelDeleted`).
    Le retrait d'un autre destinataire publie `ChannelRecipientRemoved`, sans event Discord.
- [Amendement 07B de l'ADR 0007](adr/0007-interaction-model.md#amendement-07b--éphémères-et-refus-de-réponse-dans-létat)
  (**accepté**) : deux dictionnaires de messages. Un message éphémère d'interaction vit dans le
  second, hors de l'index de son salon : les opérations par salon l'ignorent sans filtre à écrire.
  - Une seule fonction retire un salon de l'état, avec ses messages des deux dictionnaires, dans
    le même commit et sans fait par message. Tout message a son salon dans l'état.
  - Chaque interaction garde la liste de ses réponses initiales refusées. C'est une observation
    de test : ni `Rest/` ni la Gateway ne la lisent, elle ne décide d'aucune règle et son ajout ne
    publie aucun `StateChange`.

### REST

- [ADR 0005 — Table de routes, pipeline REST et interception](adr/0005-rest-routing-and-pipeline.md) :
  `RouteTable` sépare l'inventaire statique dérivé hors ligne de la spec épinglée (méthode,
  template, `operationId`, politique d'authentification) des handlers enregistrés explicitement
  par clé `METHOD /template`. Une opération inventoriée peut ne pas encore avoir de handler.
- `FakeRestRequestHandler` retire un seul préfixe `/api/v{N}`, sépare la query et découpe le
  chemin **avant** de décoder chaque segment une fois (`%40me` → `@me`, `%2F` ne sépare pas
  deux segments). Le littéral prime sur le paramètre ; si le chemin est connu mais pas la
  méthode, le fake renvoie 405 avec les méthodes autorisées dans `Allow`.
- Le pipeline identifie l'appelant, résout l'opération et applique sa politique d'authentification
  (401, code `0` si l'authentification requise échoue). Suivent la validation structurelle,
  l'interception, puis le handler : contrôles métier et commit sous le verrou de l'ADR 0003.
  Hors verrou : sérialisation, ajout des en-têtes de quota, puis enregistrement de la tentative.
  Un échec local est journalisé sans réponse HTTP fictive.
- [Amendement 05C de l'ADR 0005](adr/0005-rest-routing-and-pipeline.md#amendement-05c--résolution-avant-validation-validation-en-deux-phases)
  (**proposé**, d'après UR-004 ; livré : socle M1-03C, puis `GET`, `PATCH` et `DELETE
  /channels/{channel_id}` par PAR-ERR-03B ; à implémenter pour les autres routes : PAR-ERR-03C
  et D) : la **portée** est résolue avant la validation.
  - Une route sous `/channels/{channel_id}` ou `/guilds/{guild_id}` déclare ce salon ou cette
    guilde dans sa liaison (`RouteScope`). À une étape 2 bis, le pipeline lit l'ID puis résout la
    portée, accès compris, par une lecture d'état qui appelle `GuildAccess` : `10003`, `10004` ou
    `50001` passent avant `50035`. Observé pour `PATCH /channels/{channel_id}`, extrapolé aux
    autres routes des deux préfixes ; commandes de guilde et routes à jeton inchangées.
  - Seuls des faits immuables sortent de cette lecture : l'ID et, pour un salon, son schéma de
    requête (`ChannelSchema` : guilde, DM, group DM). L'opération d'état du handler résout de
    nouveau sous son verrou : le salon peut disparaître entre les deux.
  - Validation en deux phases. Phase 1, hors verrou : forme de la requête selon le schéma de la
    portée, réunie dans un seul `50035` (dont le nom vide d'un salon de guilde et l'`icon` d'un
    group DM). Phase 2, dans l'opération d'état : tout ce qui lit une donnée modifiable (ressource
    secondaire, `type`, `parent_id`, bornes par type, limites), un refus à la fois.
  - `type` d'un salon de guilde, d'après la seconde exécution d'UR-004 (révisions M1-ADR-05F et
    M1-ADR-05G de l'amendement ; à implémenter : PAR-ERR-03G, le code rend encore les réponses de
    PAR-ERR-03B) :
    - Phase 1, **avant tout autre champ** : un `type` hors des types de salon des docs (0 à 5,
      10 à 16) ⇒ `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. », **seul** dans
      l'arbre ; le reste du corps n'est pas validé. Au `PATCH` (observé) comme à la création.
      Seul `type` coupe ainsi la validation.
    - Phase 2, `PATCH` : un salon texte ou d'annonces qui reçoit un type qu'il ne peut pas
      prendre ⇒ `BASE_TYPE_CHOICES` avec sa liste au format tuple, portée par
      `StateFailure.Choices` : son type et les conversions que la guilde permet au bot. Le fake
      se comporte comme une guilde sans `NEWS` (UR-065) : `(0,)` pour un salon texte, `{"type":5}`
      compris (observé), `(0, 5)` pour un salon d'annonces (choix du fake). Un salon qui ne se
      convertit jamais (voix, stage, catégorie, forum, media) ⇒ `CHANNEL_TYPE_CHANGE_INVALID`
      « This channel's type cannot be changed ».
    - Phase 2, création : un type des docs que le fake ne crée pas (14 observé ; 1, 3, 10 à 12)
      ⇒ 400 `50024`, sans arbre `errors`, donc après un `50035` de forme (ordre non observé).
  - Les listes de `BASE_TYPE_CHOICES` sont écrites par `FormValidation.FormatChoices` (seule
    exception : les locales des commandes) ; une valeur seule s'écrit `(n,)`.
- `X-Audit-Log-Reason` : le pipeline lit l'en-tête, le décode d'URL (NetCord l'encode avec
  `Uri.EscapeDataString`) et l'expose aux validateurs par `FakeRestRequest.AuditLogReason`,
  `null` s'il est absent. Seuls les bans s'en servent, comme raison du ban ; les autres routes
  (expulsion, rôles, salons) l'ignorent encore. Aucun journal d'audit avant M4-REST-08, et le
  fake ne borne pas la longueur, que Discord limite à 512 caractères.
- `DiscordError` est le catalogue interne de fabriques d'erreurs (statut HTTP et corps JSON), avec un arbre
  `errors` pour `50035` ([catalogue](parity/errors.md)). Pour une route non implémentée,
  `FakeDiscordOptions.UnimplementedRoutes` choisit `Lenient` (défaut : 404, code `0`) ou
  `Strict` (journalise puis lève `NotSupportedException`). Ce choix ne modifie aucune réponse
  d'un handler : un salon inconnu reste un 404, code `10003`.
- Visibilité (amendement 04B de l'ADR 0004, **accepté**) : un helper d'état unique (`GuildAccess`,
  nom indicatif) résout guilde et salon sous le verrou, pour toute opération qui reçoit un ID de
  guilde ou de salon. Appelant interne obligatoire (`StateCaller`) : `Bot`, seule valeur passée
  par `Rest/`, applique le tableau ; `Fixture` (seed, commandes de test) n'est pas contrôlé.
  Hors d'une guilde du bot : 404 `10004` pour la guilde elle-même, 403 `50001` pour ses
  sous-ressources, ses salons et ses commandes. Les routes à jeton agissent à portée
  d'interaction ou de webhook, résolue par le jeton : elles ne passent ni par le helper ni par
  `StateCaller`, et ne contrôlent pas l'adhésion. Le même helper sert à l'étape 2 bis du pipeline
  (amendement 05C de l'ADR 0005, proposé), qui passe aussi `Bot`.
- Salons privés ([ADR 0014](adr/0014-private-channels-dm-and-group-dm.md), § 4 et § 6,
  **acceptée**) : un group DM répond comme un DM 1:1 partout où l'état teste « salon sans
  guilde ». S'y ajoutent `PATCH /channels/{channel_id}` (`name`, `icon`), `DELETE` (le bot quitte
  le groupe, ensuite 404 `10003`) et `DELETE …/recipients/{user_id}`. Créer un group DM ou y
  ajouter un destinataire reste refusé (403 `50025`) : le fake n'a aucun grant OAuth2.
  Le validateur connaît le schéma du salon (amendement 05C de l'ADR 0005, livré pour ces routes
  par PAR-ERR-03B) et juge tout en phase 1 ; l'état ne juge plus l'icône.
  - `icon` n'appartient qu'au schéma du group DM : une chaîne qui n'est pas une image en *data
    URI* ⇒ `50035` `IMAGE_INVALID`, une valeur qui n'est pas une chaîne ⇒ `BASE_TYPE_BAD_TYPE`.
    Sur un salon de guilde ou un DM 1:1, la clé est ignorée sans être lue.
  - `name` d'un DM ou d'un group DM : 0 à 100 points de code, sinon `BASE_TYPE_BAD_LENGTH`
    « Must be between 0 and 100 in length. ». Les champs de guilde y sont ignorés sans être
    validés. Codes d'`icon` et message du nom : hypothèses, à confirmer (UR-022).
  - `/channels/{channel_id}` choisit son DTO par type de salon, `PrivateGroupChannelResponse`
    pour le type 3.
- `discord.Rest.Intercept(route, effect)` applique un `RestEffect` à la prochaine tentative
  éligible, avant toute mutation : erreur du catalogue, délai virtuel via `TimeProvider` avant
  le traitement normal, ou 429 par utilisateur. Est éligible une tentative que le handler aurait
  reçue : ni un corps invalide ni (amendement 05C de l'ADR 0005, proposé) une portée inconnue ou
  hors du bot ne consomment la règle.
- En M1, NetCord lit les en-têtes de quota, mais les clients du fake utilisent un
  `IRateLimitManager` interne sans attente, car le gestionnaire par défaut peut retarder l'appel
  **avant** le handler, hors de l'horloge virtuelle. La simulation des quotas par bucket et
  des 429 qui en découlent relève de M6-02.

### Gateway

- [ADR 0009 — Gateway fake](adr/0009-gateway-fake.md) (**acceptée**) : un serveur passif. Le
  fake traite chaque message du client dans `SendAsync`, avant de rendre la main ; il n'a aucun
  minuteur.
- Connexion : `FakeWebSocketConnectionProvider` (un par client, un par shard) rend une
  `FakeWebSocketConnection` neuve à chaque tentative de NetCord. Frames texte JSON non
  compressées, fragmentées à la taille du tampon du client. Dans l'URI, `compress=uncompressed`
  est accepté ; `zlib-stream`, `zstd-stream` et `encoding=etf` lèvent `NotSupportedException` à
  l'ouverture ; `v` différent de 10 ferme en 4012. Entre la mise en file d'un close et sa
  remise, un message du client est journalisé puis ignoré, sans exception.
- Session : créée par `IDENTIFY` avec `READY` dans la même étape, prête ou détachée
  (reprenable), puis terminée. `session_id` est le numéro d'ordre de la session dans le fake
  (déterministe) ; `s` par session, à partir de 1. La session garde tous ses dispatchs, y
  compris ceux produits pendant qu'elle est détachée ; `RESUME` les rejoue puis envoie
  `RESUMED`. Pas d'expiration par le temps. Un close 1000 ou 1001 du client termine la session.
- Close codes : 4001 à 4005, 4007 et 4010 à 4014 sont produits par le protocole ; 4000, 4008 et
  4009 seulement par commande. Intents privilégiés autorisés par
  `FakeDiscordOptions.PrivilegedIntents` (tous par défaut), sinon 4014.
- Temps : les attentes réelles de NetCord sont neutralisées par ses seams. Stratégie de
  reconnexion à une tentative sans délai, `NullRateLimiterProvider`, `ILatencyTimer` sur le
  `TimeProvider`, un seul lot de shards. Le heartbeat de NetCord est un `PeriodicTimer` réel :
  `HELLO` annonce 45 s (`GatewayHeartbeatInterval`), donc aucun battement dans un test. Avancer
  l'horloge virtuelle n'a aucun effet sur la Gateway.
- Des faits aux dispatchs : un verrou Gateway, pris avant celui de l'état, jamais l'inverse. Une
  pompe lit les `StateChange` dans l'ordre ; `IDENTIFY`, `RESUME` et les commandes pompent avant
  d'agir. Par session : adhésion du bot (suivie par la pompe, jamais relue dans l'état), shard,
  intents, mise en forme (`MESSAGE_CONTENT`), numérotation. Un dispatch de guilde passe si le bot
  en est membre avant **ou** après le fait : le `GUILD_CREATE` d'une arrivée et le `GUILD_DELETE`
  d'un départ passent tous deux. À l'`IDENTIFY`, projection et borne sont prises ensemble : les
  faits déjà dans la projection ne sont pas rendus deux fois.
- `READY.guilds` ne liste que les guildes dont le bot est membre, filtrées par shard, quel que
  soit l'intent ; les `GUILD_CREATE` qui suivent exigent `GUILDS`. L'arrivée du bot est un fait
  `BotJoinedGuild`, qui porte la guilde complète et devient `GUILD_CREATE` ; son départ devient
  `GUILD_DELETE` (amendement 04B de l'ADR 0004). Retirer le bot est un changement d'état (départ
  REST, ou `guild.RemoveMember(discord.ApplicationId)` par le seed : amendement 04F, accepté),
  jamais une commande Gateway ; le bot propriétaire ne part pas (amendement 04D).
- Sharding : `(guild_id >> 22) % num_shards` avec le `num_shards` de chaque session ; un dispatch
  sans guilde ne va qu'au shard 0.
- Group DM ([ADR 0014](adr/0014-private-channels-dm-and-group-dm.md), § 5, **acceptée**) :
  `CHANNEL_CREATE`, `CHANNEL_UPDATE` et `CHANNEL_DELETE` sans `guild_id`, shard 0, sous l'intent
  `GUILDS` comme le disent les docs (à confirmer, UR-022). Le `ChannelCreated` d'un DM 1:1 reste
  sans dispatch.
- Barrière : `await discord.Gateway.FlushAsync()` attend le repos. Tous les faits sont traduits,
  les files sont vides, chaque client est revenu attendre dans `ReceiveAsync`, aucune poignée de
  main ni reconnexion n'est en cours. NetCord a alors mis son cache à jour et appelé les
  handlers ; un handler qui n'attend que le fake est terminé (les appels REST au fake se
  terminent sans suspension : invariant du pipeline). Un handler qui se suspend pour de bon
  continue après la barrière. `WaitForReadyAsync(client)` y ajoute la vérification que le client
  est prêt, et lève avec le close code sinon. Aucun délai de garde : le test passe toujours son
  jeton d'annulation (`TestContext.Current.CancellationToken`), et l'annulation décrit ce qui
  n'est pas au repos.
- Commandes de test, synchrones et sans barrière : `Disconnect(closeCode, client)`,
  `RequestReconnect(client)`, `InvalidateSession(resumable, client)` et
  `Dispatch(eventName, dataJson, guildId)` pour un event que l'état ne modélise pas. Un client
  est reconnu sans registre : son `Token` est l'instance de jeton du fake, puis son `SessionId`
  public désigne la session. Un client d'un autre fake lève `ArgumentException`.
- Clients : `discord.CreateGatewayClient(configuration)` et
  `discord.CreateShardedGatewayClient(configuration)` prennent la configuration NetCord du bot et
  y remplacent le transport (WebSocket, compression, hôte, REST). L'appelant possède le client
  et le dispose avant le fake.
- Journal interne des frames dans `Recording/` (M3-01B), une entrée par frame dans les deux
  sens, jetons masqués, sous un verrou feuille distinct ; son exposition et les assertions
  relèvent de M3-10.

### Interactions

- [ADR 0007 — Modèle d'interaction](adr/0007-interaction-model.md) :
  `discord.Interactions.SlashCommand("greet", alice, general.Id).WithUser("user", bob)` décrit le
  geste d'un utilisateur à partir d'IDs du seed. À l'exécution, l'interaction devient une
  ressource de l'état (ID, jeton, instant de création) et le fake sérialise **un** payload,
  identique pour les trois voies.
- Trois voies de livraison :
  1. **Directe** (M2) : `request.ExecuteAsync(handler)` relit les octets avec NetCord, appelle
     `Interaction.CreateFromJson` puis le handler. Transport `Gateway` : la réponse initiale part
     en REST. Transport `Http` : pas de guilde, réponse inline comme `NetCord.Hosting.AspNetCore`,
     donc sans `RestException` ; une seconde réponse lève `InvalidOperationException`.
  2. **Gateway** (M3-08) : le fait `InteractionCreated` devient un dispatch `INTERACTION_CREATE`
     pour un `GatewayClient` connecté ; la réponse revient par REST.
  3. **HTTP** (M5-02) : POST signé des mêmes octets vers l'endpoint ASP.NET Core du bot ; la
     réponse initiale est le corps de la réponse HTTP.
- Une seule capture, côté serveur : la route `POST /interactions/{interaction_id}/{interaction_token}/callback`
  et l'entrée inline mènent à la même mutation d'état. Réponse originale et followups passent
  par les routes `/webhooks/{webhook_id}/{webhook_token}…`, partagées avec les webhooks et
  distinguées par `webhook_id` = ID de l'application.
- Réponse et followups sont de vrais messages de l'état. Un message éphémère
  ([amendement 07B](adr/0007-interaction-model.md#amendement-07b--éphémères-et-refus-de-réponse-dans-létat),
  **accepté**) est rangé hors de son salon : lisible par les routes à jeton de son interaction,
  inconnu des routes de salon (`10008`). Il part avec son salon.
  - Salon de l'interaction disparu (hypothèses, à confirmer) : `@original` et
    `…/messages/{message_id}` répondent 404 `10008`, un followup 404 `10003`. L'interaction
    reste ; `Response` vaut `null`.
  - Gateway : le bot reçoit ses messages éphémères sous l'intent `DIRECT_MESSAGES`, sans
    `guild_id` ni `member` (`gateway-events.mdx:1127`). M3-03 les met en forme, sans les écarter.
- La validation structurelle reste à l'étape 3 du pipeline REST (`50035`, `50109`), avant
  l'interception. Les règles qui dépendent de l'état sont appliquées ensuite sous le verrou,
  avec le `TimeProvider` et sans attente : réponse initiale unique (`40060`), délai de 3 s
  (`10062`), jeton de 15 min (`50027`), suite avant réponse initiale (`10015`), types de
  callback permis par type d'interaction.
- `InteractionResult` est une photographie détachée. Lus dans l'état, en une fois : `Callback`
  (avec `Entry`, REST ou inline), `Response` et `Followups` (des `RestMessage` NetCord dans leur
  état courant), `Modal`, `AutocompleteChoices` et `RejectedCallbacks`. Lues dans le journal,
  juste avant : les `Requests` rattachées à l'interaction. `GetResult` reprend une
  photographie ; `WaitForAsync(id, condition)` réévalue une condition après chaque commit, refus
  ou ajout au journal rattaché.
  - Réveil ([amendement 07C](adr/0007-interaction-model.md#amendement-07c--moment-du-réveil-des-attentes),
    **accepté**) : un signal par fake, armé avant la photographie et levé **sous** le verrou de
    l'état, avec des continuations asynchrones. La condition ne s'exécute jamais sous le verrou et
    lit toujours un commit entier ; elle peut être réévaluée pour le changement d'une autre
    interaction.
- Refus de réponse initiale (amendement 07B, § 5) : gardés avec l'interaction, dans l'ordre, par
  celui qui refuse. La mutation écrit ceux des règles d'état, avec le `Δ` comparé ; le pipeline
  REST écrit à l'étape 6, avant le journal, ceux que le handler n'a pas vus (validation,
  interception) ; l'entrée inline écrit les siens. La route accepte l'anonyme : aucun refus
  d'authentification. Pas de borne.

### Services (package dédié)

- [ADR 0008 — Harnais NetCord.Services](adr/0008-services-harness.md) :
  `discord.Services()` rend un `FakeDiscordServicesBuilder`. Le test construit ses services
  NetCord comme son bot (`AddModule<T>`, builders de délégués, configuration) et passe les
  **instances** : `AddApplicationCommands(service)`, `AddComponentInteractions(service)`. Le
  harnais compose les requêtes de l'ADR 0007 par l'API publique du cœur ; il n'a ni second
  modèle d'interaction, ni accès interne, ni réflexion.
- Le type de contexte fixe le transport du harnais : contexte à `GatewayClient` ⇒ transport
  `Gateway`, contexte `Http…` ⇒ transport `Http`, un seul par harnais. Les contextes de NetCord
  sont reconnus par une table statique ; un contexte propre passe par une fabrique
  `(interaction, client, services)`.
- Le harnais crée et possède son client : `discord.CreateGatewayClient()` (ajout au cœur
  demandé par l'ADR 0008 : REST branché sur le fake ; le harnais ne le démarre pas) ou
  `discord.CreateRestClient()`. Le provider vient du test (`UseServices`), qui en reste
  propriétaire ; un scope est créé par exécution si le provider en fournit. Un client connecté
  dans le harnais (commandes texte, exécution par dispatch) relève de M3-ADR-08B, sur les
  barrières de l'[ADR 0009](adr/0009-gateway-fake.md), § 11.
- `BuildAsync()` enregistre les commandes avec le vrai NetCord : un
  `ApplicationCommandServiceManager` et un seul `RegisterCommandsAsync`, global par défaut ou
  dans une guilde (`RegisterCommandsInGuild`), donc un `PUT` sur le registre de M2-07.
- `bot.ExecuteAsync(request)` route l'interaction vers le service inscrit pour son type, puis
  rend un `ServiceExecutionResult` : `Execution` (l'`IExecutionResult` de NetCord) et
  `Interaction` (l'`InteractionResult`). Un `IFailResult` est rendu sans que le harnais réponde
  à l'utilisateur ; une exception du module est relancée telle quelle.
- Hors périmètre du harnais : le pipeline de `NetCord.Hosting.Services` (pré-exécution, *result
  handler*, `host.AddSlashCommand`), testé avec le vrai host en M5, et les commandes texte, qui
  passent par un `MESSAGE_CREATE` de la Gateway (M3).

### Hosting (package dédié)

- `services.AddFakeDiscord(discord)` / `builder.UseFakeDiscord(discord)` : `PostConfigure` des
  options NetCord (`GatewayClientOptions`, `ShardedGatewayClientOptions`, `RestClientOptions`)
  pour injecter `RequestHandler`, le `RateLimitManager` REST sans attente, `WebSocketConnectionProvider`,
  `Compression`, `Hostname`, le token et `PublicKey`. S'y ajoutent les seams de temps de
  l'[ADR 0009](adr/0009-gateway-fake.md), § 4 et § 9, quand l'hôte ne les a pas fixés :
  `ReconnectStrategy` à une tentative sans délai, `NullRateLimiterProvider`, `ILatencyTimer` sur
  le `TimeProvider`, et `MaxConcurrency` pour démarrer les shards en un seul lot.
- Après `await host.StartAsync()`, `IDENTIFY` est traité : `discord.Gateway.FlushAsync()` attend
  `READY`. Le jeton d'un client du host est construit par NetCord.Hosting : la façon de le
  rattacher à `WaitForReadyAsync(client)` et aux commandes ciblées relève de M5-ADR-10.
- Signature Ed25519 des requêtes HTTP d'interaction (ADR à venir).

## Transverse

- **Documentation** ([ADR 0016 — Gouvernance de la documentation](adr/0016-documentation-governance.md)) :
  les ADR portent les décisions et sont figées une fois acceptées ; la conception interne telle
  que livrée vit dans [`docs/technical/`](technical/README.md), un fichier par domaine, tenu par
  l'implementer dans la même tâche que le code.
- **Enregistrements** : `discord.Recorded.Requests` renvoie un instantané détaché des
  tentatives REST terminées (méthode, chemin, template, paramètres, query, corps JSON,
  statut et réponse JSON). Le seed n'y écrit pas. Les réponses d'interaction se lisent dans
  `InteractionResult`, qui renvoie aussi aux requêtes du journal ; les réponses refusées y
  viennent de l'état (ADR 0007, amendement 07B). Les frames Gateway vont dans un journal interne
  distinct ([ADR 0009](adr/0009-gateway-fake.md), § 10, M3-01B) : une entrée par frame dans les deux sens,
  jetons d'`IDENTIFY` et de `RESUME` masqués ; son exposition publique relève de M3-10.
- **Assertions** ([ADR 0012 — Assertions agnostiques](adr/0012-agnostic-assertions.md)) :
  méthodes d'extension `Should…` sans dépendance à un framework, vérifiées tout de suite sur
  une photographie, qui rendent ce qu'elles ont trouvé pour que le test poursuive avec sa
  bibliothèque. Lot 1 : `ShouldHaveRequested`, `ShouldHaveRequestedOnce` et
  `ShouldNotHaveRequested`, sur `discord.Recorded` ou sur une suite de `RecordedRestRequest`.
  - L'argument est un motif de route : la clé `METHOD /template` de l'ADR 0005, où un paramètre
    peut être remplacé par une valeur, ex.
    `discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{welcome.Id}/messages")`.
    Elles comptent des tentatives, erreurs comprises.
  - Un écart lève `FakeDiscordAssertionException`, dont le message liste les requêtes
    enregistrées ; un motif que la table de routes ne résout pas, ou dont une valeur est mal
    formée, lève `ArgumentException`. Une valeur bien formée mais fausse n'est pas détectable.
  - Les assertions sur `InteractionResult` (M2-14) et sur la Gateway (M3-10) suivront par
    amendement de l'ADR 0012.
- **Options** : `FakeDiscordOptions` fixe l'identité (`BotToken`, `ApplicationId`), l'horloge
  et le générateur d'IDs. M1-ADR-05 précise l'option de traitement des routes non implémentées.
  L'[ADR 0009](adr/0009-gateway-fake.md) ajoute `PrivilegedIntents` (les intents privilégiés
  activés pour l'application, tous par défaut) et `GatewayHeartbeatInterval` (45 s par défaut,
  seul réglage qui touche au temps réel) ; `FakeDiscord.Create` refuse un bit non privilégié
  dans le premier et un intervalle hors de 1 ms à 4 294 967 294 ms pour le second.
- **AOT** : sérialisation source-generated, sans réflexion ([ADR 0006 — Sérialisation](adr/0006-wire-serialization.md)).

## Outils (hors packages)

`tools/` ne contient rien de publié, et rien de `src/`, `tests/` ou `samples/` ne s'y réfère
(sauf les tests de l'outil de sonde).

- `tools/generate-route-inventory.py` : dérive `Rest/RouteInventory.g.cs` de la spec épinglée
  ([ADR 0005](adr/0005-rest-routing-and-pipeline.md), `docs/parity/sources.md`).
- `tools/Enx.NetCord.Testing.Probe/` ([ADR 0015 — Outil de sonde](adr/0015-real-discord-probe-tool.md),
  **acceptée**) : console `net10.0` qui déroule les points `test-manuel` de
  `docs/user-review.md` contre le **vrai** Discord. C'est le seul endroit du dépôt qui parle à
  Discord. Compilé par la CI, jamais exécuté par elle ni par `dotnet test`.
  - Un scénario par point UR, déclaratif : étapes numérotées comme la procédure, IDs
    symboliques (`$G1`, ressources temporaires `probe-…`, captures), résultat attendu en données.
    Un verdict par attente : conforme, différent, non concluant, relevé.
  - REST brut par `HttpClient` (statut, `code`, arbre `errors`, en-têtes de quota), séquentiel,
    429 respectés. Gateway : `GatewayClient` NetCord dont l'`IWebSocketConnectionProvider` est
    décoré pour journaliser chaque frame, ou `ClientWebSocket` nu pour les points de protocole.
    Un handle Gateway est déclaré, puis ouvert et fermé par des étapes `Connect`/`Disconnect` ;
    le plan donne le nombre d'`IDENTIFY`.
  - [Amendement 15C](adr/0015-real-discord-probe-tool.md#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée)
    (**accepté**) : la capture Gateway telle que MP-03 l'a livrée, puis MP-03C (mise à jour
    MP-ADR-15D).
    - Le `client.Rest` d'un client NetCord de la sonde refuse toute requête. Le client shardé
      reçoit `TotalShardCount` et `MaxConcurrency`, donc n'appelle pas `GET /gateway/bot`.
    - `IDENTIFY` : `run` refuse si `remaining` est sous plan + 50 ; à plan + 10, l'`IDENTIFY`
      de trop n'est pas envoyé et la run s'arrête.
    - Espacement : 5,5 s entre deux `IDENTIFY`, quel que soit le groupe, pour tout le
      lancement. L'attente se fait dans le décorateur de connexion et dans la connexion brute,
      avant tout op 2 : elle retient aussi les shards suivants et les reconnexions de NetCord,
      et le premier `IDENTIFY` d'un scénario après le dernier du précédent (un `IdentifyPacer`
      par lancement, sur l'horloge monotone). `READY` est attendu 30 s plus 5,5 s par shard.
    - Hôte limité à `gateway.discord.gg` ou à un `resume_gateway_url` reçu dans la run. Un
      `GUILD_CREATE` hors liste blanche arrête la run sur les deux voies ; le payload d'un
      dispatch d'une guilde hors liste blanche ou d'un message privé d'un tiers n'est pas
      journalisé, et une telle frame n'est jamais comparée ni capturée, sur aucune des deux
      voies (extension aux autres dispatchs privés d'un tiers : MP-03D, en cours).
    - La première `Connect` d'une run vérifie `compress=uncompressed` (UR-060). Sans aucune
      frame, repli automatique sur le flux zlib, journalisé par un décorateur de compression.
    - Séries de requêtes (`Times`, `ForEach`, `CaptureEach`, `CleanupEach`, `ExpectLast`).
      Une fenêtre de dispatchs s'ouvre avant le déclencheur (2 s de silence, 15 s au plus).
      Une attente de la voie brute saute les dispatchs qu'elle ne nomme pas et toute frame
      dont le payload est écarté, jamais `READY`, `RESUMED`, un autre opcode ni un close.
  - Journal JSONL et résumé Markdown dans `probe-logs/` (ignoré par git : IDs privés) ; jetons
    masqués par registre, balayage et fusible.
  - Jetons de bot seulement. Le jeton n'est **jamais stocké** : saisi sans écho à chaque
    lancement réel. Les IDs viennent de `dotnet user-secrets` ou de variables d'environnement.
  - Un seul type construit les transports réels, et il exige un terminal interactif et le jeton
    saisi. `list`, `plan` (le dry-run) et `report` sont hors ligne, sans configuration ni
    jeton : l'agent `discord-prober` s'en sert. `run`, `sweep`, `doctor` et `configure` sont
    lancés par l'utilisateur seul, hors d'OpenCode.
  - Ces gardes arrêtent une erreur d'agent ; contre du code malveillant, seule l'absence du
    jeton au repos tient (ADR 0015, § 7).
  - Ne référence pas `Enx.NetCord.Testing`. Le rejeu d'un scénario contre le fake est reporté
    (MP-06).

## Arborescence `src/Enx.NetCord.Testing/`

```
FakeDiscord.cs  FakeDiscordOptions.cs
State/        (entités dont l'interaction et son jeton, FakeDiscordState, StateChange, ISnowflakeGenerator)
Rest/         (FakeDiscordRest, RestEffect, FakeRestRequestHandler, RouteTable, FakeRestRequest/Response,
               DiscordError, RateLimitHeaders, gestionnaire de rate limit sans attente)
Rest/Routes/<Domaine>/   (Channels, Messages, Reactions, Threads, Guilds, Members, Roles, Bans,
                          Emojis, Stickers, Webhooks, Invites, Users, Applications, Commands,
                          Interactions, AutoModeration, ScheduledEvents, StageInstances, Polls, …)
Gateway/      (FakeWebSocketConnection*, FakeGatewayServer, FakeGatewaySession, EventIntents)
Gateway/Dispatch/<Domaine>Dispatches.cs
Interactions/ (FakeDiscordInteractions, Requests/, exécution directe, traitement des callbacks,
               InteractionResult)
Seed/         (builders d'état fluents)
Recording/    (journal)
Assertions/   (FakeDiscordAssertionException, RecordedRequestAssertions, motif de route, message d'échec)
Serialization/ (FakeDiscordJsonContext, DTO internes du protocole Discord)
```
