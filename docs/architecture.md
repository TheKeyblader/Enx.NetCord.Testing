# Architecture — Enx.NetCord.Testing

> Vue d'ensemble, tenue par l'agent `architect` ([ADR 0016](adr/0016-documentation-governance.md)).
> Elle dit **quelles couches** existent et **où lire la suite** : les décisions sont dans
> [`docs/adr/`](adr/), la conception interne telle que livrée dans
> [`docs/technical/`](technical/README.md). Rien n'est plus détaillé ici que dans ces fichiers ; un
> amendement s'y résume en une ou deux lignes, avec son renvoi.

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

Le fake n'intercepte NetCord que par ses seams publics (`IRestRequestHandler`,
`IWebSocketConnectionProvider`, `Hostname`, `Interaction.CreateFromJson`). Un seul état est partagé
par le REST, la Gateway et les interactions : une mutation REST publie les faits dont la Gateway
tire les dispatchs. Le déterminisme (`TimeProvider`, Snowflakes injectables) et la compatibilité
AOT sont des contraintes de toutes les couches.

## Packages

| Package | Dépend de | Contenu |
| --- | --- | --- |
| `Enx.NetCord.Testing` | `NetCord` | État, REST, Gateway, interactions bas niveau, seed, enregistrements, assertions agnostiques |
| `Enx.NetCord.Testing.Services` | + `NetCord.Services` | Harnais modules : enregistrement des commandes contre le fake, exécution avec contextes NetCord, résultats |
| `Enx.NetCord.Testing.Hosting` | + `NetCord.Hosting` (ni ASP.NET ni harnais Services : [ADR 0010](adr/0010-hosting-integration.md), § 5) | `AddFakeDiscord(...)` / `UseFakeDiscord(...)` pour `IServiceCollection`/`IHostBuilder` ; la signature Ed25519 et la voie HTTP sont dans le cœur |

## Couches

### Façade et seed

`await using var discord = FakeDiscord.Create(options)` crée un fake isolé avec l'identité du bot et
de son application ; `CreateRestClient`, `CreateGatewayClient` et `CreateShardedGatewayClient` en
tirent de vrais clients NetCord dont l'appelant est propriétaire. `discord.Seed` crée les
ressources (guildes, salons, membres, messages, bans, DM) et renvoie des poignées à `Id`.

- Décisions : [ADR 0004](adr/0004-fake-discord-public-api.md) et ses amendements (adhésion du bot,
  propriétaire, ban, pin, retrait d'un membre ; 04I, accepté et livré : composants d'un message seedé, écrits
  avec les types de NetCord et contrôlés comme ceux d'une requête ; 04J, accepté, livré par M2-07D : permissions
  d'une commande dans une guilde posées par `guild.SetCommandPermissions` ; 04G, accepté, livré par M1-06C : gestes
  d'un tiers dans un salon, `Typing`, `EditMessage`, `DeleteMessage` et `RemoveReaction` sur les poignées qui portent
  des messages ; 04K, accepté, livré par M1-06D : rôles, pseudo, timeout et date d'adhésion
  d'un membre, par `SeededMemberOptions` à la création et `guild.SetMemberRoles`, `SetMemberNickname`,
  `SetMemberTimeout` ensuite ; 04L, accepté, livré par M2-13F : `guild.InstallApplication()`, application
  installée dans une guilde sans utilisateur bot, dont les commandes de guilde et la clé `"0"` des interactions
  suivent l'installation et non l'adhésion ; 04M, accepté, livré par M1-06E : réponse d'un tiers à un message,
  `SeededMessageOptions.ReplyTo` et `MentionRepliedUser` ; 04N, accepté, livré par M3-07B : un tiers en vocal,
  `voice.Join` et `Leave`, `guild.SetMemberMute` et `SetMemberDeaf` ; 04O, accepté, livré par M3-07C : présence d'un
  tiers, `Seed.SetPresence` ; 04P, proposé, livré par M1-06H : permissions, couleur, `hoist` et `mentionable` d'un
  rôle par `SeededRoleOptions` à la création, `guild.SetRolePermissions` ensuite, `@everyone` compris ; 04Q, proposé,
  livré par M1-06G : stickers d'un message seedé, `SeededMessageOptions.StickerIds`, ceux de la guilde du salon pour
  le bot, tout sticker du fake pour un tiers ; 04S, proposé, livré par M1-06K : `Seed.SetAcceptsDirectMessages`,
  utilisateur qui refuse les DM du bot, 403 `50007` à l'envoi et non à l'ouverture ; 04H, proposé, livré par
  M4-REST-03D et 03E : invitations, `Invite` sur les poignées de salon, adhésion par `SeededMemberOptions.InviteCode`, qui compte une
  utilisation et supprime l'invitation épuisée, `guild.DeleteInvite`),
  [ADR 0013](adr/0013-channel-hierarchy-and-types.md) § 6 (poignées de salons),
  [ADR 0014](adr/0014-private-channels-dm-and-group-dm.md) § 3 (DM, group DM ; amendement 14B, accepté, livré par
  M2-13G : salon privé **sans le bot**, `Seed.DMChannelBetween` et `Seed.GroupDMChannel(…, withBot: false)`, lieu des
  interactions d'une application installée par l'utilisateur),
  [ADR 0017](adr/0017-custom-emojis-and-stickers.md) § 5 (acceptée ; livré par M4-REST-04A : emojis d'une guilde et
  de l'application, `guild.Emoji` et `Seed.ApplicationEmoji` ; livré par M4-REST-04 : stickers d'une guilde,
  `guild.Sticker`),
  [ADR 0018](adr/0018-guild-features.md) (proposée, livré par M4-REST-10 : `features` d'une guilde, données par
  `Seed.Guild(…, features:)` et `guild.SetFeatures` ; `guild.MediaChannel`, `Slowmode` d'un salon d'annonces),
  [ADR 0019](adr/0019-permissions.md) § 3 et § 6 (proposée ; livré par M4-REST-05A : rôle géré du bot, administrateur
  par défaut, `Seed.Guild(…, botPermissions:)`, `BotRoleId`, `AboveBot` ; livré par M4-REST-05C : overwrites d'un salon
  par `SetPermissionOverwrite` et `RemovePermissionOverwrite`),
  [ADR 0020](adr/0020-threads.md) § 10 (proposée ; livré par M4-REST-01A à 01D : `Thread`, `PrivateThread` et
  `ThreadFromMessage` d'un salon texte ou d'annonces (`PrivateThread` : texte seulement), `Post` d'un forum ou d'un
  media, qui rendent un `SeededThread` avec ses messages, ses membres et son archivage ; `Tag` d'un forum ou d'un media),
  [ADR 0021](adr/0021-polls.md), « API publique proposée » (proposée ; livré par M4-REST-06A : sondage d'un message
  seedé, `SeededMessageOptions.Poll` ; `Vote`, `RemoveVote` et `EndPoll` sur `SeededTextChannel`, `SeededVoiceChannel`,
  `SeededDMChannel` et `SeededThread`),
  [ADR 0022](adr/0022-scheduled-events-stages-auto-moderation.md), « API publique proposée » (acceptée ; livré par
  M4-REST-07A : `ScheduledEvent` sur la guilde et sur un salon vocal ou stage, inscriptions, début, fin et annulation
  par des gestes de la guilde ; livré par M4-REST-07B : `OpenStage` et `CloseStage` ; livré par M4-REST-07C :
  `guild.AutoModerationRule`, écrite avec le type de NetCord, et `TriggerAutoModeration`, seul moyen de déclencher une
  règle),
  [ADR 0023](adr/0023-audit-log.md), « API publique proposée » (acceptée ; un geste n'écrit une entrée du journal
  d'audit que s'il nomme son auteur, par `moderatorId` et `reason` facultatifs ; livré par M4-REST-08A : `Ban` et
  `RemoveMember` ; livré par M4-REST-08B : `SetMemberRoles`, `SetMemberNickname`, `SetMemberTimeout`,
  `SetMemberMute`, `SetMemberDeaf` et `DeleteMessage` ; livré par M4-REST-08E : `DeleteInvite` ; les gestes qui
  nomment déjà leur auteur écrivent aussi la leur : `Pin` (08B), `Invite` (08E) ; le créateur d'un événement, à
  implémenter par M4-REST-08F).
- Détail : [`state.md`](technical/state.md) (« Seed »), [`rest-pipeline.md`](technical/rest-pipeline.md)
  (création des clients).

### State

Une instance de `FakeDiscordState` par fake : entités mutables derrière **un seul verrou
synchrone**, valeurs détachées en sortie, commits atomiques qui publient des `StateChange` numérotés
à la Gateway abonnée. Snowflakes et horloge injectables.

- Décisions : [ADR 0003](adr/0003-state-model-and-concurrency.md) ; salons
  ([ADR 0013](adr/0013-channel-hierarchy-and-types.md) : une entité, une table de traits par type) ;
  salons privés ([ADR 0014](adr/0014-private-channels-dm-and-group-dm.md) ; amendement 14B, accepté, livré par
  M2-13G : la présence du bot y est fixée à la création) ; états vocaux (livrés, M3-07 ; un tiers y entre par le seed,
  amendement 04N de l'ADR 0004, livré par M3-07B) ; présence d'un utilisateur (amendement 04O de l'ADR 0004, livré
  par M3-07C) ; interactions dans l'état
  ([ADR 0007](adr/0007-interaction-model.md), amendements 07B et 07C : éphémères, refus gardés, signal
  de réveil) ; emojis personnalisés et stickers ([ADR 0017](adr/0017-custom-emojis-and-stickers.md),
  acceptée : une entité d'emoji à propriétaire, guilde ou application, que toute nouvelle réaction doit
  trouver ; livré par M4-REST-04A : cette entité, la liste d'une guilde (`GET /guilds/{guild_id}/emojis`), les emojis
  dans l'objet guilde et la règle des réactions ; livré par M4-REST-04 : les autres routes d'emojis, de guilde et
  d'application, les stickers de guilde, leurs routes et leur seed ; livré par M3-03E : `GUILD_EMOJIS_UPDATE` et
  `GUILD_STICKERS_UPDATE` ; détail dans [`state.md`](technical/state.md), « Emojis et stickers ») ; fonctionnalités de
  guilde ([ADR 0018](adr/0018-guild-features.md), proposée, livré par M4-REST-10 : le bot ne crée un salon d'annonces
  ou un stage que dans une guilde qui a `NEWS` ou `COMMUNITY`, le seed n'y est pas soumis ; livré par M4-REST-10B :
  `50074` à la suppression du salon des règles ou des mises à jour d'une communauté ; livré par M4-REST-10E :
  `features` dans les payloads Gateway et d'interaction ; restent à implémenter : M4-REST-10C et 10D) ; fils
  ([ADR 0020](adr/0020-threads.md), proposée ; livré par M4-REST-01A à 01H : un fil est un salon de l'état, rangé hors
  de la liste des salons, avec ses membres, un archivage jugé paresseusement sur l'horloge, les posts de forum et de
  media, les webhooks et les interactions dans un fil ; détail dans [`state.md`](technical/state.md) et
  [`rest-validation.md`](technical/rest-validation.md), « Fils (M4-REST-01) » ; dispatchs : voir « Gateway »).
- Sondages : [ADR 0021](adr/0021-polls.md) (proposée ; livré par M4-REST-06A : état, seed et les deux routes de
  `Rest/Routes/Polls/`, votants et `expire`) : votes posés par le seed, fin par la route `expire`, par `EndPoll` ou à
  l'échéance, jugée paresseusement sur l'horloge comme l'archivage d'un fil, message de résultat (type 46) ; un message à
  sondage ne se modifie plus (`520003`). Détail dans [`state.md`](technical/state.md) et
  [`rest-validation.md`](technical/rest-validation.md), « Sondages (M4-REST-06) » ; dispatchs de vote (06B) : voir
  « Gateway » ; sondage d'une interaction (06C) : voir « Interactions ».
- Événements planifiés, stage instances, auto-modération : [ADR 0022](adr/0022-scheduled-events-stages-auto-moderation.md)
  (acceptée ; livré par M4-REST-07A : événements planifiés, état, passe des échéances, routes et seed ; livré par
  M4-REST-07B : stage instances ; livré par M4-REST-07C : règles d'auto-modération et `TriggerAutoModeration` ;
  dispatchs, 07D et 07E : voir « Gateway ») : un événement externe commence et finit à ses heures par la passe des
  échéances, les autres par une requête ou un geste du seed ; une scène et son événement de stage vont ensemble ; les
  règles sont stockées sans qu'aucun contenu soit jugé. Détail : [`state.md`](technical/state.md),
  [`rest-validation.md`](technical/rest-validation.md) et [`gateway.md`](technical/gateway.md), « Événements planifiés,
  stages et auto-modération ».
- Journal d'audit : [ADR 0023](adr/0023-audit-log.md) (acceptée ; livré par M4-REST-08A : origine d'une entrée, raison,
  enregistreur, route de lecture, rétention de 45 jours, entrées d'une expulsion, d'un ban et d'une levée de ban ;
  livré par M4-REST-08B : membres, messages, fusion ; par 08D : guilde, salons, overwrites, rôles, positions ; par
  08E : invitations, webhooks, emojis, stickers, fils ; event Gateway, 08C, et sa note de permission dans les
  assertions, 08G : voir « Gateway » et [`assertions.md`](technical/assertions.md) ; reste à implémenter :
  M4-REST-08F, événements planifiés, scènes, règles d'auto-modération et leurs exécutions) : l'opération qui
  a un auteur et un effet écrit son entrée dans son commit, l'auteur et la raison (`X-Audit-Log-Reason`) suivant le flot
  d'exécution ; fusion et rétention de 45 jours sur l'horloge ; lecture par `GET /guilds/{guild_id}/audit-logs`, event
  `GUILD_AUDIT_LOG_ENTRY_CREATE` réservé à `VIEW_AUDIT_LOG`. Détail : [`state.md`](technical/state.md),
  [`rest-validation.md`](technical/rest-validation.md) et [`gateway.md`](technical/gateway.md), « Journal d'audit ».
- Détail : [`state.md`](technical/state.md).

### REST

`RouteTable` (inventaire dérivé de la spec épinglée, handlers enregistrés par clé `METHOD /template`),
puis un pipeline : résolution, identité, forme du chemin et de la query puis portée (pour une route
qui en déclare une), validation, interception, handler (contrôles métier et commit sous le verrou),
en-têtes de quota, journal. Erreurs Discord par le catalogue
`DiscordError`. `discord.Rest.Intercept` injecte une erreur, un délai virtuel ou un 429.

- Décisions : [ADR 0005](adr/0005-rest-routing-and-pipeline.md) et ses amendements 05C (portée résolue
  avant la validation, validation en deux phases) et 05I (proposé : forme du chemin et de la query jugée
  avant la portée, livré par PAR-ERR-03C pour les routes sous `/channels/{channel_id}` et par PAR-ERR-03D pour
  celles sous `/guilds/{guild_id}`, avec l'ordre corps / accès déclaré par la liaison de la route) ; visibilité
  des guildes : amendement 04B de l'ADR 0004, et 04L, § 2 (accepté, livré par M2-13F : les commandes
  de guilde jugées sur l'installation de l'application) ; salon privé sans le bot : amendement 14B de l'ADR 0014, § 2
  (accepté, livré par M2-13G : 403 `50001` par les routes de salon, routes à jeton inchangées) ; permissions :
  [ADR 0019](adr/0019-permissions.md) (proposée ; livré par M4-REST-05A à 05D : un calcul unique dans l'état,
  appliqué au seul appelant `Bot`, permission déclarée par la liaison et jugée avec la portée, hiérarchie des rôles,
  overwrites de salon ; livré par M1-REST-03C, PAR-PERM-02 et 04 : mentions et `tts` réduits sans erreur aux
  permissions de qui écrit, le bot, un webhook entrant qu'il a créé ou une interaction ; amendement 19B, proposé, livré
  par PAR-PERM-06A et 06B : de même, l'emoji d'une autre guilde écrit dans un message est réduit à `:nom:` sans
  `USE_EXTERNAL_EMOJIS`, par les routes comme par une interaction ; livré par M4-REST-03C :
  permissions des invitations ; 05E, dernier lot du § 8 : voir « Gateway »).
- Détail : [`rest-pipeline.md`](technical/rest-pipeline.md) (table, pipeline, interception, quotas,
  journal, sérialisation), [`rest-validation.md`](technical/rest-validation.md) (ordre des refus,
  messages exacts, hypothèses), [`state.md`](technical/state.md) (`GuildAccess`, `StateCaller`).
- Sérialisation : DTO internes et contexte source-generated, sans réflexion
  ([ADR 0006](adr/0006-wire-serialization.md)).
- En-têtes lus pour les handlers : `FakeRestRequest.AuditLogReason`, et `FakeRestRequest.Locale`
  (`X-Discord-Locale`, sinon la balise d'`Accept-Language` de plus forte qualité), qui ne sert qu'aux
  listes de commandes. Détail : [`rest-pipeline.md`](technical/rest-pipeline.md), « Étapes d'une
  tentative ».
- Les quotas par bucket et les 429 qui en découlent sont à implémenter (M6-02).

### Gateway

Serveur **passif** : le fake traite chaque message du client avant de rendre la main et n'a aucun
minuteur. Connexion en mémoire, sessions créées par `IDENTIFY` et reprenables, close codes, intents
privilégiés configurables, sharding. Une pompe lit les faits de l'état dans l'ordre ; la barrière
`discord.Gateway.FlushAsync()` attend le repos.

- Décision : [ADR 0009](adr/0009-gateway-fake.md) et ses amendements 09C (protocole de session aligné
  sur le vrai Discord, v9 acceptée, départ du bot) et 09D (proposé, livré par M3-08C : le journal du client
  est enveloppé, sans rien retirer à celui de l'appelant, pour signaler l'exception d'un handler d'interaction) ; group DM :
  [ADR 0014](adr/0014-private-channels-dm-and-group-dm.md), § 5, et son amendement 14B, § 2 (accepté, livré par
  M2-13G : rien d'un salon privé sans le bot n'est dispatché, sauf `INTERACTION_CREATE` et un éphémère) ; permissions :
  [ADR 0019](adr/0019-permissions.md), § 7 (proposée, livré par M4-REST-05E, dernier des lots 05A à 05E : salon non vu
  masqué et son contenu tu, events de ban et d'invitation réservés aux permissions documentées, op 4 ignorée sans
  `CONNECT` ou dans un salon plein) ; fils : [ADR 0020](adr/0020-threads.md), § 8 (proposée, livré par M4-REST-01E et
  01G : rien d'un fil que le bot ne voit pas n'est dispatché, sauf son retrait du fil, `INTERACTION_CREATE` et un
  éphémère) ; sondages : [ADR 0021](adr/0021-polls.md), § 8 (proposée, livré par M4-REST-06B : un event par vote posé ou
  retiré, sans `MESSAGE_UPDATE` ; la fin d'un sondage part par `MESSAGE_UPDATE` puis `MESSAGE_CREATE`, sans traduction
  propre) ; événements planifiés, scènes et auto-modération :
  [ADR 0022](adr/0022-scheduled-events-stages-auto-moderation.md), § 8 (acceptée, livré par M4-REST-07D et 07E : rien
  d'un événement dont le bot ne voit pas le salon, les scènes toujours, l'auto-modération réservée à `MANAGE_GUILD`) ;
  journal d'audit : [ADR 0023](adr/0023-audit-log.md), § 7 (acceptée, livré par M4-REST-08C : un event par entrée
  créée, aucun pour une fusion, réservé à `VIEW_AUDIT_LOG`).
- Détail : [`gateway.md`](technical/gateway.md) ; pour les permissions, [`state.md`](technical/state.md), « Ce que la
  Gateway dit au bot ».
- Livré : connexion, handshake, `READY`, `RESUME`, pompe, barrières ; `GUILD_CREATE` initiaux et à
  l'arrivée du bot (projection de l'état) ; filtre d'intents par session (`EventIntents`, table complète)
  et `MESSAGE_CONTENT` dans les dispatchs de messages (M3-04) comme dans les réponses REST qui rendent un message
  (M3-04B) ; traduction des faits en dispatchs
  (`Gateway/Dispatch/`) pour les salons, messages, réactions, pins, saisie, utilisateur, guilde, membres,
  rôles, bans, permissions de commandes, emojis et stickers (`GUILD_EMOJIS_UPDATE`, `GUILD_STICKERS_UPDATE`, M3-03E),
  invitations (M3-03F), webhooks (`WEBHOOKS_UPDATE`, M3-03G), fils (`THREAD_CREATE`, `THREAD_UPDATE`,
  `THREAD_DELETE`, `THREAD_MEMBER_UPDATE`, `THREAD_MEMBERS_UPDATE`, `threads` de `GUILD_CREATE`, M4-REST-01E ;
  `THREAD_LIST_SYNC` quand le bot gagne la vue d'un salon, M4-REST-01G), votes de sondage (`MESSAGE_POLL_VOTE_ADD`,
  `MESSAGE_POLL_VOTE_REMOVE`, M4-REST-06B), événements planifiés et scènes (`GUILD_SCHEDULED_EVENT_CREATE`, `_UPDATE`,
  `_DELETE`, `_USER_ADD`, `_USER_REMOVE`, `STAGE_INSTANCE_CREATE`, `_UPDATE`, `_DELETE`, `guild_scheduled_events` et
  `stage_instances` de `GUILD_CREATE`, M4-REST-07D), auto-modération (`AUTO_MODERATION_RULE_CREATE`, `_UPDATE`,
  `_DELETE`, `AUTO_MODERATION_ACTION_EXECUTION`, M4-REST-07E) et journal d'audit (`GUILD_AUDIT_LOG_ENTRY_CREATE`,
  M4-REST-08C) ; `INTERACTION_CREATE` (M3-08) ; journal
  interne des frames (M3-01B) et sa projection publique (M3-10A, voir « Enregistrements ») ; protocole de
  session aligné sur l'amendement 09C (PAR-GW-06) ; commandes de test
  `discord.Gateway.Disconnect`, `RequestReconnect` et `InvalidateSession` (close codes, op 7, op 9 ; M3-05) et
  `Dispatch` (un event écrit par le test, qui ne vient pas de l'état ; M3-11) ;
  sharding (une formule par session, `ShardedGatewayClient`) et routes `GET /gateway`, `GET /gateway/bot` (M3-06) ;
  commandes du client identifié (M3-07) : op 8 et `GUILD_MEMBERS_CHUNK`, op 4 et états vocaux (`VOICE_STATE_UPDATE`,
  `voice_states` de `GUILD_CREATE`, sans serveur vocal), op 3 contrôlé et sans effet ; présence d'un tiers
  (amendement 04O de l'ADR 0004, M3-07C) : `PRESENCE_UPDATE`, `presences` de `GUILD_CREATE` et de
  `GUILD_MEMBERS_CHUNK`.
- À implémenter : voir [`gateway.md`](technical/gateway.md), « À implémenter ».

### Interactions

`discord.Interactions` décrit le geste d'un utilisateur : `SlashCommand(...)` (et son
`Autocomplete(...)`), `UserCommand`, `MessageCommand`, les composants (`Button`, `StringMenu`,
`UserMenu`, `RoleMenu`, `MentionableMenu`, `ChannelMenu`) et `ModalSubmit`. À l'exécution,
l'interaction devient une ressource de l'état (ID, jeton, instant) et le fake sérialise **un**
payload, identique pour les trois voies de livraison, toutes livrées : directe
(`request.ExecuteAsync(handler)`), Gateway (`request.DispatchAsync`, M3-08) et HTTP signée
(`request.PostAsync`, M5-02 ; voir « Hosting »). Une seule capture côté
serveur : la route de callback et l'entrée inline mènent à la même mutation. `InteractionResult` est
une photographie détachée (réponse, followups, modal, choix, refus), avec `GetResult` et `WaitForAsync`.
`Interaction.Guild` est livré : en transport `Gateway`, la guilde que le cache de NetCord relit de la
`GuildProjection` de l'état ; `null` en transport `Http` et en DM.

- Décision : [ADR 0007](adr/0007-interaction-model.md) et ses amendements 07B (éphémères, refus gardés),
  07C (réveil des attentes) et 07D (accepté, livré par M2-13B : `request.WithUserInstall()` pour une
  application installée par l'utilisateur, guilde sans le bot et group DM compris, `integration_types`
  appliqué, cinq followups au plus hors installation de guilde) ; amendement 09D de l'[ADR 0009](adr/0009-gateway-fake.md)
  (proposé, livré par M3-08C : `DispatchAsync` relance l'exception d'un handler, `WaitForAsync` celle qui arrive après ;
  le handler du harnais Services laisse sortir celle du module) ; dans un fil : [ADR 0020](adr/0020-threads.md), § 4 et
  § 9 (proposée, livré par M4-REST-01A, 01F et 01H : permissions du salon parent, interaction refusée dans un fil archivé
  et commande dans un fil privé que l'utilisateur ne voit pas, fil désarchivé par une réponse non éphémère) ; sondage
  dans une réponse : [ADR 0021](adr/0021-polls.md), § 2 et § 3 (proposée, livré par M4-REST-06C : `poll` du callback 4,
  d'un followup et de `@original` d'une réponse différée, refusé dans un message éphémère ; `520003` au callback 7 et aux
  modifications par jeton).
- Détail : [`interactions.md`](technical/interactions.md) (dont « `Interaction.Guild` » et « Sondages ») ; état :
  [`state.md`](technical/state.md), « Interactions dans l'état » ; assertions sur `InteractionResult` :
  amendement 12B de l'[ADR 0012](adr/0012-agnostic-assertions.md), accepté et livré
  ([`assertions.md`](technical/assertions.md)).

### Services (package dédié)

`discord.Services()` construit un harnais qui enregistre les commandes avec le vrai NetCord
(`ApplicationCommandServiceManager`) et exécute les interactions contre les services du test,
sans second modèle d'interaction : il compose l'API publique du cœur.

- Décision : [ADR 0008](adr/0008-services-harness.md) et son amendement 08B (accepté, livré par
  M3-09 : client connecté, commandes texte, interactions par dispatch).
- Détail : [`services.md`](technical/services.md). Livré : commandes d'application (M2-08),
  composants et modals (M2-09), assertions sur `ServiceExecutionResult` (amendement 12C de
  l'[ADR 0012](adr/0012-agnostic-assertions.md), M2-14E), client connecté, commandes texte et
  interactions par dispatch (amendement 08B, M3-09).

### Hosting (package dédié)

`services.AddFakeDiscord(discord)` / `builder.UseFakeDiscord(discord)`, appelé après les `AddDiscord…` du bot,
pose par `PostConfigure` les seams du fake dans les options NetCord (REST, Gateway, shardé), son jeton (par
`ITokenFactory` : le client du host est reconnu par les barrières et les commandes de test) et sa clé publique ;
`host.StartAsync()` rend la main quand le bot est prêt. Le package ne connaît aucun seam : il recopie la configuration
branchée que rend le cœur (`discord.Token`, `PublicKey`, `CreateGatewayClientConfiguration`…). Le host est le harnais :
ses modules s'exécutent par `DispatchAsync` ou, pour un bot HTTP, par `request.PostAsync(httpClient, uri)`, voie du
**cœur** signée en Ed25519 par une implémentation managée (`discord.Interactions.PingAsync` pour le `PING`) ; tant que
cette livraison est en cours, les routes à jeton de l'interaction attendent sa réponse inline.

- Décision : [ADR 0010](adr/0010-hosting-integration.md) (proposée ; livré par M5-00, M5-02A, M5-01A, M5-01, M5-01B,
  M5-02 et M5-03 : projets et paquets, signature, API de branchement du cœur, package, voie HTTP, samples
  `SampleBot` et `SampleHttpBot` testés sur leur host réel).
- Détail : [`hosting.md`](technical/hosting.md) ; API de branchement : [`gateway.md`](technical/gateway.md),
  « API de branchement ».

## Transverse

- **Documentation** ([ADR 0016](adr/0016-documentation-governance.md)) : les ADR portent les
  décisions et sont figées ; la conception interne est dans [`docs/technical/`](technical/README.md),
  un fichier par domaine, tenu avec le code ; la parité Discord dans [`docs/parity/`](parity/README.md).
- **Enregistrements** : `discord.Recorded.Requests` renvoie un instantané détaché des tentatives REST
  (méthode, chemin, template, corps, statut, réponse). Les frames Gateway vont dans un journal interne
  distinct (M3-01B : une entrée par frame, dans les deux sens). `discord.Recorded.GatewayFrames` en rend une
  photographie publique, où toute propriété `token` est masquée, dans les deux sens (amendement 12D de
  l'[ADR 0012](adr/0012-agnostic-assertions.md), proposé, livré par M3-10A).
  Détail : [`rest-pipeline.md`](technical/rest-pipeline.md), « Journal REST », et
  [`gateway.md`](technical/gateway.md), « Journal des frames » et « Projection publique ».
- **Assertions** ([ADR 0012](adr/0012-agnostic-assertions.md)) : méthodes d'extension `Should…` sans
  framework de test, vérifiées tout de suite sur une photographie, par motif de route. Amendement 12B
  (accepté, livré) : des assertions `Should…` sur la photographie `InteractionResult`
  (`InteractionResultAssertions`). Amendement 12C (accepté, livré) : `ShouldHaveSucceeded` /
  `ShouldHaveFailed` sur `ServiceExecutionResult`, dans le package Services
  (`ServiceExecutionResultAssertions`). Amendement 12D (proposé, livré par M3-10B) : `ShouldHaveDispatched…` et
  `ShouldHaveSent…` sur une suite de frames Gateway (`RecordedGatewayFrameAssertions`), après la barrière `FlushAsync`.
  Détail : [`assertions.md`](technical/assertions.md) (dont « Assertions sur les frames Gateway »),
  [`services.md`](technical/services.md).
- **Messages d'un salon** (amendement 12E de l'[ADR 0012](adr/0012-agnostic-assertions.md), accepté, livré par
  M5-ERGO-01P, 01A et 01B) : `discord.Messages.In(channelId)` photographie ce que le salon contient et ce que le bot y a
  écrit (`ChannelMessages`), `WaitForAsync` attend un changement de l'état, `ShouldHaveSent`, `ShouldHaveSentOnce` et
  `ShouldNotHaveSent` l'affirment (`ChannelMessagesAssertions`). Détail : [`assertions.md`](technical/assertions.md),
  « Messages d'un salon » ; lecture de l'état : [`state.md`](technical/state.md), « Lecture d'un salon par le test ».
- **Options** : `FakeDiscordOptions` fixe l'identité (jeton, application), l'horloge, le générateur
  d'IDs, le traitement des routes non implémentées (ADR 0005) et, pour la Gateway, les intents
  privilégiés et l'intervalle de heartbeat (ADR 0009).
- **AOT** : sérialisation source-generated, sans réflexion ([ADR 0006](adr/0006-wire-serialization.md)) ;
  un contexte par transport, `FakeDiscordJsonContext` et `GatewayJsonContext` (amendement 06B).

## Outils (hors packages)

`tools/` ne contient rien de publié, et rien de `src/`, `tests/` ou `samples/` ne s'y réfère (sauf
les tests de l'outil de sonde).

- `tools/generate-route-inventory.py` : dérive `Rest/RouteInventory.g.cs` de la spec épinglée
  ([ADR 0005](adr/0005-rest-routing-and-pipeline.md), [`docs/parity/sources.md`](parity/sources.md)).
- `tools/Enx.NetCord.Testing.Probe/` : console qui déroule les points `test-manuel` de
  [`docs/user-review.md`](user-review.md) contre le **vrai** Discord. Seul endroit du dépôt qui parle à
  Discord ; compilé par la CI, jamais exécuté par elle ni par un agent (seuls `list`, `plan` et
  `report`, hors ligne). Le jeton n'est jamais stocké. Décisions :
  [ADR 0015](adr/0015-real-discord-probe-tool.md), amendements 15C (capture Gateway), 15E (payloads
  de tiers écartés par défaut), 15F (proposé, livré par MP-01J, sauf le group DM configuré,
  MP-UR022A : exceptions nommées aux gardes des comptes et des mentions, jamais de jeton
  d'utilisateur), 15G (proposé, livré par MP-01V : réponse du bot à son propre message,
  dont l'auteur est démontré par l'outil ; modification non inerte d'une réponse à autrui refusée) et
  15I (accepté, à implémenter par MP-POLL-03 : `expire` sur un sondage que le bot a créé pendant la
  run, dans un salon temporaire ; `answers/{n}` lu comme un numéro de réponse sur un sondage que le
  bot a créé pendant la run, et sur aucun autre) ;
  détail : [`probe.md`](technical/probe.md).

## Arborescence `src/Enx.NetCord.Testing/`

```
FakeDiscord.cs  FakeDiscordOptions.cs  FakeDiscordMessages.cs
State/        (entités dont l'interaction et son jeton, FakeDiscordState, StateChange, ISnowflakeGenerator)
Rest/         (FakeDiscordRest, RestEffect, FakeRestRequestHandler, RouteTable, FakeRestRequest/Response,
               DiscordError, RateLimitHeaders, gestionnaire de rate limit sans attente)
Rest/Routes/<Domaine>/   (Channels, Messages, Reactions, Threads, Guilds, Members, Roles, Bans,
                          Emojis, Stickers, Webhooks, Invites, Users, Applications, Commands,
                          Interactions, AutoModeration, ScheduledEvents, StageInstances, Polls, AuditLog, …)
Gateway/      (FakeDiscordGateway, FakeWebSocketConnection*, FakeGatewayServer, FakeGatewaySession,
               EventIntents, GatewayClientFactory, GatewayJsonContext et payloads des frames)
Gateway/Dispatch/   (GatewayDispatches : fait → dispatchs ; <Domaine>Dispatches.cs ; DTO des `d`)
Interactions/ (FakeDiscordInteractions, requêtes par type d'interaction, exécution directe,
               traitement des callbacks, InteractionResult)
Interactions/Http/  (signature Ed25519 managée, envoi HTTP signé, fin de la réponse du bot)
Seed/         (builders d'état fluents)
Recording/    (DiscordRecording, RecordedRestRequest, RecordedGatewayFrame, GatewayFrameDirection, ChannelMessages ;
               journal interne des frames Gateway et masquage de leurs jetons ; projection d'un message vers
               RestMessage et relais des attentes du test, partagés par les interactions et discord.Messages)
Assertions/   (FakeDiscordAssertionException, RecordedRequestAssertions, InteractionResultAssertions,
               RecordedGatewayFrameAssertions, ChannelMessagesAssertions, motif de route, messages d'échec)
Serialization/ (FakeDiscordJsonContext, DTO internes du protocole Discord)
```

Arborescence **cible** : les familles de `Rest/Routes/` et les domaines de `Gateway/Dispatch/` non
encore livrés arrivent au fil des tâches de la [roadmap](roadmap.md).
