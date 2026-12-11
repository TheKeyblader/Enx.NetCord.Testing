# Gateway — conception interne

> Domaine : `src/Enx.NetCord.Testing/Gateway/**` et le journal des frames (`Recording/`, côté
> Gateway, à venir). Tenu par le `gateway-implementer` ([règles](README.md)). Le « pourquoi » est
> dans l'[ADR 0009](../adr/0009-gateway-fake.md) ; le modèle d'état que la Gateway lit
> (`StateChange`, abonnement, projection) dans [`state.md`](state.md) ; la livraison d'une
> interaction par la Gateway dans [`interactions.md`](interactions.md).
>
> Livré : connexion en mémoire, `HELLO`, `IDENTIFY`, `READY`, `RESUME`, `HEARTBEAT`, close codes
> protocolaires, pompe des faits, `FlushAsync`, `WaitForReadyAsync`, fabriques, seams de temps,
> options (M3-01) ; `GUILD_CREATE` initiaux et à l'arrivée du bot, filtre d'intents par session,
> mise en forme par session (M3-02) ; traduction des faits de salons (group DM compris), messages
> (éphémères compris), réactions, pins, saisie et `USER_UPDATE`, intents de guilde et de DM (M3-03A).
> Les faits de guilde, membres, rôles et bans ne sont pas encore traduits (M3-03B). Le reste est
> marqué « à implémenter (ID) » (dernière section).

## Types et fichiers

| Type | Fichier (`Gateway/`) | Rôle |
| --- | --- | --- |
| `FakeDiscordGateway` | `FakeDiscordGateway.cs` | API publique : `FlushAsync`, `WaitForReadyAsync` (un client, un client shardé) |
| `FakeGatewayServer` | `FakeGatewayServer.cs` | verrou, sessions, connexions, providers, pompe, signal de repos, `IDENTIFY`/`RESUME` |
| `FakeWebSocketConnectionProvider` | `FakeWebSocketConnectionProvider.cs` | un par client (un par shard) ; attente de reconnexion due |
| `FakeWebSocketConnection` | `FakeWebSocketConnection.cs` | une tentative de NetCord : file sortante, lecture en attente, close |
| `FakeGatewaySession` | `FakeGatewaySession.cs` | identifiant, shard, intents, borne, séquence, dispatchs conservés, connexion liée |
| `GatewayFrames`, `GatewayPayloads` | fichiers du même nom | enveloppe `{t, s, op, d}`, `HelloPayload`, `ReadyPayload`, `GatewayJsonContext` |
| `GatewayCloseCodes`, `DiscordGatewayCloseCode` | fichiers du même nom | libellés, destin de la session, reconnexion de NetCord ; énumération publique |
| `GatewayIntentRules` | `GatewayIntentRules.cs` | bits documentés et privilégiés |
| `EventIntents` | `EventIntents.cs` | intents requis par event, selon que le dispatch a une guilde (`RequiredFor(nom, inGuild)`, `Allows`) ; events produits par M3-02 et M3-03A |
| `GatewayClientFactory` | `GatewayClientFactory.cs` | configurations de client, shardé ou non |
| `ImmediateReconnectStrategy`, `TimeProviderLatencyTimer` | fichiers du même nom | seams de temps |
| `GatewayDispatches` | `Dispatch/GatewayDispatches.cs` | traduction fait → dispatchs (`Translate`, fonction pure) |
| `GatewayDispatch`, `GatewaySessionShape` | `Dispatch/GatewayDispatch.cs` | un dispatch (nom, guilde, `d` commun ou mis en forme par session) ; paramètres de session qui changent `d` |
| `GuildDispatches` | `Dispatch/GuildDispatches.cs` | `GUILD_CREATE` d'une `GuildProjection` (`GuildCreateOf`, `WriteGuildCreate`, `MembersFor`) |
| `ChannelDispatches` | `Dispatch/ChannelDispatches.cs` | `CHANNEL_CREATE`/`_UPDATE`/`_DELETE`, `CHANNEL_PINS_UPDATE`, `TYPING_START` |
| `MessageDispatches` | `Dispatch/MessageDispatches.cs` | `MESSAGE_CREATE`/`_UPDATE` (`WriteMessage`), `MESSAGE_DELETE`, `MESSAGE_DELETE_BULK` ; éphémères |
| `ReactionDispatches` | `Dispatch/ReactionDispatches.cs` | `MESSAGE_REACTION_ADD`/`_REMOVE`/`_REMOVE_ALL`/`_REMOVE_EMOJI` |
| `UserDispatches` | `Dispatch/UserDispatches.cs` | `USER_UPDATE` |
| DTO des `d` | `Dispatch/DispatchPayloads.cs` | `d` qui ne sont pas une ressource REST (suppression, réactions, pins, saisie), inscrits dans `GatewayJsonContext` |
| `DispatchJson` | `Dispatch/DispatchJson.cs` | `CopyProperties` (recopie d'un DTO REST sérialisé, sauf des noms), `Id`, `OptionalId`, `FullMember` (membre avec `user` d'une réaction ou d'une saisie) |

## Connexion en mémoire

`FakeGatewayServer.CreateProvider()` (numéroté) et `CreateConnection(provider)` (numérotée dans
l'ordre de création) lèvent `ObjectDisposedException` si le fake est fermé. Une connexion est à
usage unique.

| Membre | Comportement |
| --- | --- |
| `OpenAsync(uri)` | lit la query de l'URI, enregistre la connexion, met `HELLO` en file ; terminée de façon synchrone ; une seconde ouverture lève `InvalidOperationException` |
| `SendAsync` | assemble les fragments (`EndOfMessage`), puis traite le message **avant de rendre la main** ; lève `WebSocketException` (`InvalidState`) si la connexion n'est pas ouverte, ou si le client l'a quittée, ou si le fake l'a coupée |
| `ReceiveAsync(buffer)` | frame suivante, fragmentée à la taille du tampon (`EndOfMessage` faux tant qu'il reste des octets) ; file vide : tâche en attente, complétée par `TrySetResult` avec des continuations asynchrones ; un seul lecteur à la fois (`InvalidOperationException`) ; connexion fermée pour le client : `WebSocketException` |
| frame `Close` | fournie après les frames déjà en file : `(0, Close, true)`, avec `CloseStatus` et `CloseStatusDescription` (libellé Discord) |
| `CloseAsync(status)` | client : 1000 ou 1001 terminent la session, un autre code la laisse reprenable |
| `Abort()`, `Dispose()` | coupure sans close, session reprenable ; idempotents ; une lecture en attente échoue en `WebSocketException` |

- **Query.** `encoding=etf` : `NotSupportedException` (« …only speaks JSON (encoding=json)… »).
  `compress=zlib-stream` ou `zstd-stream` : `NotSupportedException` qui nomme
  `UncompressedGatewayCompression`. Tout autre `compress` est ignoré. `v` absent ou `10` : version
  prise en charge ; toute autre valeur : pas de `HELLO`, close 4012 **retenu** (`_heldClose`)
  jusqu'au premier message du client, que le fake ignore : NetCord envoie `IDENTIFY` aussitôt après
  l'ouverture, et le close remis plus tôt ferait échouer `StartAsync`. Hôte et chemin sont ignorés.
- **Message du client.** Au-delà de 4 096 octets (`MaxClientMessageSize`), binaire, JSON illisible,
  ou objet sans `op` entier : close 4002.
- **Close en cours.** Tant que le fake a mis un close en file, un message du client est ignoré sans
  exception (le close retenu est libéré par le premier). Une fois le close **remis**, l'envoi reste
  permis jusqu'à ce que le client libère la connexion (`Abort`, `Dispose`, `CloseAsync`) ou que le
  fake soit fermé, comme `ClientWebSocket` en `CloseReceived`.
- **Aucune écriture après un close** : `EnqueueUnderLock` ignore toute frame qui suit.
- **Reconnexion due.** À chaque close du fake, si `GatewayCloseCodes.NetCordReconnects(code)`
  (tout code sauf 4004, 4010 à 4014), le provider note `ExpectReconnect(code, connexion)` ;
  `BindUnderLock` l'efface quand une connexion du provider est liée à une session. Si le client
  libère la connexion sans avoir lu le close, l'attente est effacée (il ne se reconnectera pas à
  cause de lui).
- **Dispose sans `CloseAsync`.** NetCord ne se reconnecte pas, par un accident de son code
  (`ConnectionState.Dispose` libère le jeton de déconnexion avant la connexion ; la tâche de lecture,
  que personne n'observe, s'arrête sur `ObjectDisposedException`). Le test
  `Dispose_ConnectedClientWithoutCloseAsync_NeitherReconnectsNorBlocksTheBarrier`
  (`GatewayHandshakeTests`) échouerait si NetCord changeait cet ordre.

## Sessions

Une connexion est « ouverte », puis « liée » à une session (`Session`/`Connection` sont
réciproques), puis fermée. Une session est prête (liée), détachée (reprenable) ou terminée
(`Ended`, ses dispatchs conservés effacés). `IDENTIFY` accepté crée la session **et** met `READY`
en file dans la même étape.

### `IDENTIFY`

Sur une connexion non liée (un second `IDENTIFY` ou un `RESUME` sur une connexion liée : 4005).
`d` doit être un objet avec un `token` chaîne, sinon 4001. Contrôles dans cet ordre, le premier
qui échoue ferme la connexion :

1. `token` : `Bot ` toléré, comparé au jeton brut du bot ⇒ 4004.
2. `shard` : s'il est présent et non nul, un tableau de deux entiers (`TryGetInt32Strict`), sinon
   4001 ; `num_shards < 1` ou `shard_id` hors de `[0, num_shards[` ⇒ 4010. Absent : `[0, 1]`.
3. `intents` : absent ou nul ⇒ 4013 ; non nombre ⇒ 4001 ; un bit absent de
   `GatewayIntentRules.Documented` ⇒ 4013.
4. intent privilégié absent de `FakeDiscordOptions.PrivilegedIntents` ⇒ 4014.

`large_threshold` : un entier est ramené dans `[50, 250]` (`DefaultLargeThreshold`,
`MaxLargeThreshold`, `Math.Clamp` ; hypothèse : à confirmer (UR-083), Discord pourrait refuser) ; absent ou d'un autre type :
50. Il ne ferme jamais la connexion.

Puis, sous le verrou Gateway : abonnement si besoin, pompe, `TakeProjection()` (projection et
borne `B`), `projection.BotGuilds` filtrées par shard, et seulement alors le contrôle 5 : plus de
2 500 guildes du bot sur ce shard (`MaxGuildsPerShard`) ⇒ 4011. Ensuite : fin de la session
détachée que **le même provider** avait laissée pour le même `(shard_id, num_shards)`, création de la
session (borne `B`, intents, shard, `large_threshold`), liaison, `READY` avec `s = 1`, puis, si
`EventIntents.Allows("GUILD_CREATE", intents)` (intent `GUILDS`), un `GUILD_CREATE` par guilde du
shard, dans l'ordre de création des guildes, `s` = 2, 3…, mis en forme pour la session
(`GuildDispatches.WriteGuildCreate(guilde, session.Shape)`, voir « `GUILD_CREATE` »).

`READY` (`ReadyPayload`) : `v` 10, `user` du bot, `guilds` = `[{id, unavailable: true}]` (guildes du
bot sur le shard, quel que soit l'intent ; forme observée le 2026-12-06, UR-002), `session_id`,
`resume_gateway_url` = `wss://{Hostname}`, `shard` seulement s'il a été envoyé, `application`
`{id, flags: 0}`. `properties`, `compress` et `presence` sont lus sans effet.

### Session

- `session_id` : `Number` en 32 chiffres hexadécimaux (`x32`), numéro d'ordre dans le fake : sans
  hasard, sans horloge, sans état partagé entre fakes (deux fakes donnent les mêmes).
- `s` part de 1 (`NextSequence`) et croît de 1 par dispatch, `RESUMED` compris. Les autres
  opcodes ont `s` et `t` nuls.
- Conservation : `Retain(sequence, frame)` pour tout dispatch traduit et pour les `GUILD_CREATE`
  initiaux, session détachée comprise, jusqu'à `End()` ; **`READY` n'est pas conservé**. Un `RESUME`
  depuis `seq` 1 rejoue donc les `GUILD_CREATE` initiaux (observé, UR-039 point 8). Pas
  d'expiration par le temps.
- `Shape` (`GatewaySessionShape.Of(intents, largeThreshold)`) : ce qui change le `d` que la session
  reçoit, et rien d'autre : les seuls intents gardés sont ceux de `ShapingIntents`
  (`GUILD_PRESENCES` ; M3-04 ajoutera `MESSAGE_CONTENT`), pour que la pompe calcule un `d` par forme
  réellement distincte.

### `RESUME`

`d` objet avec `seq` entier, sinon 4001. Pompe, puis :

| Cas | Réponse |
| --- | --- |
| jeton faux, `session_id` absent ou inconnu, session terminée, ou encore liée à une connexion | op 9 `d: false` ; la connexion reste ouverte, sans session |
| `seq` supérieur au dernier `s` de la session | session terminée, close 4007 |
| sinon | liaison, dispatchs de `s > seq` rejoués avec leur `s` d'origine, puis `RESUMED` (`d: {}`, `s` suivant) |

### Autres messages

- `HEARTBEAT` (op 1), à tout moment : op 11 aussitôt, `d` sans effet.
- Op 3, 4, 8, 31 ou 43 : close 4003 avant `IDENTIFY` ; après, ignorés (sans effet jusqu'à M3-07).
- Tout autre opcode, y compris ceux réservés au serveur (0, 7, 9, 10, 11) : 4001.
- Après un op 9, la connexion n'a pas de session : l'`IDENTIFY` que NetCord y renvoie est accepté.

## Close codes

`FakeGatewayServer.CloseUnderLock` met le close en file (libellé de `GatewayCloseCodes.Describe`),
l'ajoute à la liste des closes envoyés (diagnostics de `WaitForReadyAsync`), puis applique
`GatewayCloseCodes.FateOf` à la session liée : terminée pour 4004, 4007, 4009 et 4010 à 4014,
détachée pour tout autre code. Produits aujourd'hui par le protocole : 4001, 4002, 4003, 4004,
4005, 4007, 4010, 4011, 4012, 4013, 4014. 4000, 4008 et 4009 : à implémenter par commande (M3-05) ;
4008 automatique : M6-02.

## Le temps

Aucun minuteur dans la Gateway du fake. Les attentes de NetCord sont neutralisées par ses seams
(`GatewayClientFactory.CreateConfiguration`) :

| Attente de NetCord | Seam |
| --- | --- |
| heartbeat (`PeriodicTimer` réel) | `HELLO.heartbeat_interval` = `GatewayHeartbeatInterval` (45 000 ms par défaut) : aucun battement dans un test ; un intervalle court et un signal du test prouvent l'échange op 1 / op 11 |
| reconnexion (`Task.Delay`) | `ImmediateReconnectStrategy` : une tentative, délai nul (`Task.Delay(TimeSpan.Zero)` est terminé) ; finie pour ne pas boucler quand le fake est fermé |
| débit (120 / 60 s réels) | `NullRateLimiterProvider.Instance` |
| latence (`Stopwatch`) | `TimeProviderLatencyTimer` sur le `TimeProvider` du fake : zéro avec l'horloge figée |
| lots de shards (`Task.Delay(5000)`) | un seul lot : `MaxConcurrency` (voir « Fabriques ») |

Avancer l'horloge virtuelle n'a aucun effet sur la Gateway : pas de 4009 automatique, pas
d'expiration. `FakeDiscord.Create` valide `GatewayHeartbeatInterval` (1 ms à 4 294 967 294 ms,
`ArgumentOutOfRangeException`) et `PrivilegedIntents` (seulement `GuildUsers`, `GuildPresences`,
`MessageContent`, `ArgumentException`). Pas de chien de garde, de connexion zombie ni de débit
serveur (M6-02).

## Pompe et filtrage

### Verrou

Un seul verrou, `FakeGatewayServer.Gate`, protège sessions, connexions, providers, curseur,
adhésions, files sortantes de toutes les connexions et attentes de barrière. Il est pris
**avant** celui de l'état (abonnement, projection), jamais l'inverse : l'état n'appelle pas la
Gateway sous son verrou, il écrit dans le canal. Sous `Gate` : ni `await`, ni I/O, ni appel dans
NetCord ou le test ; toute tâche complétée pour un tiers (lecture en attente, barrière) l'est avec
des continuations asynchrones. Le journal des frames (à venir) aura son propre verrou feuille.

### Abonnement et pompe

- `EnsureSubscribedUnderLock` : au premier `IDENTIFY`, `SubscribeGateway()` ; l'ensemble des
  guildes du bot (`_botGuilds`) est initialisé depuis `Initial.Members`, puis la tâche de fond
  `PumpLoopAsync` lit le canal (`WaitToReadAsync`). Sans abonnement, rien ne s'accumule.
- `PumpUnderLock` lit tous les faits disponibles dans l'ordre. Appelants, jamais deux à la fois
  (ils prennent `Gate`) : la tâche de fond, `IDENTIFY` et `RESUME` avant de toucher une session,
  `FlushAsync`. Les commandes de test pompent aussi avant d'agir (à implémenter).
- **Panne.** Une exception de `ProcessFactUnderLock` arrête la pompe pour de bon
  (`FailPumpUnderLock`) : un fait sauté rendrait tous les suivants peu fiables. Les barrières en
  attente échouent, et chaque barrière suivante relance `InvalidOperationException` (« The fake
  Gateway stopped: translating a state change threw. This is a bug of the fake… », cause en
  exception interne). La boucle de fond libère alors l'abonnement hors de `Gate`. Seuls
  `ObjectDisposedException` et `ChannelClosedException` (fake fermé) sont rattrapés. Un test
  peut faire échouer la pompe par la fonction de traduction injectée au constructeur.

### Traitement d'un fait (`ProcessFactUnderLock`)

1. **Adhésion.** `MembershipGuildOf(change)` : `GuildCreated`, `BotJoinedGuild`, `MemberAdded` du
   bot, `MemberRemoved` du bot ; la pompe note si le bot était membre de cette guilde **avant**,
   applique le fait à `_botGuilds` (`GuildCreated` avec `BotMember`, `MemberAdded` du bot,
   `BotJoinedGuild` : ajout idempotent ; `MemberRemoved` du bot : retrait), puis note s'il l'est
   **après**. Elle ne relit jamais l'état. `_botGuilds` part de `Initial.BotGuilds`.
2. **Traduction** : `GatewayDispatches.Translate` (fait → dispatchs).
3. **Par dispatch et par session** : un dispatch sans guilde passe ; un dispatch de guilde passe si
   la guilde est celle du fait (membre avant **ou** après), sinon si `_botGuilds` la contient ;
   puis, par session, sauter une session terminée, un fait de numéro `≤ Bound` (déjà dans la
   projection), un autre shard (`OwnsGuild`) et une session sans l'intent de l'event
   (`EventIntents.Allows(nom, dispatch.GuildId is not null, intents)`) ; enfin le `d` de la session
   (`DataFor(session.Shape)`, calculé une fois par `GatewaySessionShape` distincte et par dispatch),
   `NextSequence`, `Retain`, écriture sur la connexion si la session est liée.

Pas encore appliqué : `MESSAGE_CONTENT` (M3-04), qui passera par la même mise en forme
(`GatewayDispatch.Shape`) : aujourd'hui, toute session reçoit `content`, `embeds` et `attachments`.

### Intents (`EventIntents`)

`RequiredFor(nom, inGuild)` : `inGuild` est vrai quand le dispatch a une guilde. Un dispatch sans guilde
(DM, group DM, message éphémère, `USER_UPDATE`) prend l'intent de DM ; une session reçoit l'event si elle
a **l'un** des intents rendus.

| Event | Avec guilde | Sans guilde |
| --- | --- | --- |
| `GUILD_CREATE`, `CHANNEL_CREATE`, `CHANNEL_UPDATE`, `CHANNEL_DELETE` | `GUILDS` | `GUILDS` (group DM, UR-022) |
| `CHANNEL_PINS_UPDATE` | `GUILDS` | `DIRECT_MESSAGES` |
| `MESSAGE_CREATE`, `MESSAGE_UPDATE`, `MESSAGE_DELETE` | `GUILD_MESSAGES` | `DIRECT_MESSAGES` |
| `MESSAGE_DELETE_BULK` | `GUILD_MESSAGES` | `GUILD_MESSAGES` (jamais émis : la suppression en lot est refusée en DM) |
| `MESSAGE_REACTION_ADD`, `_REMOVE`, `_REMOVE_ALL`, `_REMOVE_EMOJI` | `GUILD_MESSAGE_REACTIONS` | `DIRECT_MESSAGE_REACTIONS` |
| `TYPING_START` | `GUILD_MESSAGE_TYPING` | `DIRECT_MESSAGE_TYPING` |
| `USER_UPDATE` et tout event absent | aucun | aucun |

Source : `gateway.mdx`, « List of Intents ». M3-04 complète la table pour les events des tâches suivantes.

### Traduction

`GatewayDispatches.Translate`, fonction pure du fait : elle ne relit jamais l'état. Ce que le payload
nomme sans que le fait le porte (utilisateurs mentionnés, destinataires d'un group DM, utilisateur du
`member` d'une réaction ou d'une saisie) est joint au fait par l'état quand il le met en file
(`WithGatewayContextUnderLock`, [`state.md`](state.md), « Contexte Gateway d'un fait »).

| Fait | Dispatch (guilde du dispatch) |
| --- | --- |
| `GuildCreated` dont `Projection` est non nulle (le bot rejoint dans le même commit) | `GUILD_CREATE` (la guilde) |
| `BotJoinedGuild` | `GUILD_CREATE` (la guilde) |
| `ChannelCreated`, `ChannelUpdated`, `ChannelDeleted` d'un salon de guilde | `CHANNEL_CREATE`, `_UPDATE`, `_DELETE` (la guilde) |
| les mêmes, d'un group DM (type 3) | les mêmes, sans guilde (shard 0) |
| les mêmes, d'un DM 1:1 (type 1) | aucun (Discord n'envoie `CHANNEL_CREATE` que pour un salon de guilde ; la fermeture d'un DM ne publie pas de fait) |
| `ChannelRecipientRemoved` | aucun (ADR 0014, § 5) |
| `ChannelPinsUpdated` | `CHANNEL_PINS_UPDATE` |
| `TypingStarted` | `TYPING_START` |
| `MessageCreated`, `MessageEdited` | `MESSAGE_CREATE`, `MESSAGE_UPDATE` ; sans guilde pour un éphémère |
| `MessageDeleted` | `MESSAGE_DELETE` ; sans guilde si `IsEphemeral` |
| `MessagesBulkDeleted` | `MESSAGE_DELETE_BULK` |
| `ReactionAdded`, `ReactionRemoved`, `ReactionsCleared`, `ReactionEmojiCleared` | `MESSAGE_REACTION_ADD`, `_REMOVE`, `_REMOVE_ALL`, `_REMOVE_EMOJI` |
| `UserUpdated` | `USER_UPDATE` (sans guilde) |
| tout autre fait, dont `MemberAdded` du bot (pas de `GUILD_MEMBER_ADD`, hypothèse UR-002) | aucun (M3-03B pour guilde, membres, rôles, bans, permissions de commandes) |

`GatewayDispatch.Shaped(nom, guilde, shape)` crée un dispatch dont le `d` dépend de la session : une
fonction pure du fait et de `GatewaySessionShape`, appelée sous `Gate`. Sans `Shape`, `Data` est
commun à toutes les sessions (tous les dispatchs de M3-03A).

### Salons (`ChannelDispatches`)

- `CHANNEL_*` d'un salon de guilde : le DTO de la famille du salon (`GuildWire.ToChannelUnion`, celui de
  `GET /channels/{channel_id}` et des `channels` de `GUILD_CREATE`), avec `guild_id`. `CHANNEL_DELETE` porte le
  salon tel qu'il était. La suppression d'une catégorie publie d'abord un `CHANNEL_UPDATE` par enfant (sans
  parent), puis le `CHANNEL_DELETE` de la catégorie, dans l'ordre des faits.
- `CHANNEL_*` d'un group DM : `PrivateGroupChannelResponse` (`UserWire.ToGroupDmChannel`, l'objet de
  `GET /channels/{channel_id}`) avec `recipients` (le bot n'y figure pas), sans `guild_id`. NetCord le lit comme
  un `UnknownGuildChannel` de guilde 0, sans cache.
- `CHANNEL_PINS_UPDATE` : `guild_id` (absent en DM), `channel_id`, `last_pin_timestamp` **toujours écrit**,
  `null` quand aucun pin ne reste, au format `yyyy-MM-ddTHH:mm:ss.ffffff+00:00` (six décimales, observé le
  2026-12-06, UR-017). Les autres horodatages des dispatchs gardent le format `O` des réponses REST.
- `TYPING_START` : `channel_id`, `guild_id` (absent en DM), `user_id`, `timestamp` en secondes Unix (entier),
  `member` complet (avec `user`) en guilde quand l'utilisateur est membre.

### Messages (`MessageDispatches`)

- `MESSAGE_CREATE` et `MESSAGE_UPDATE` : l'objet message de `GET /channels/{channel_id}/messages/{message_id}`
  (`MessageWire.ToResponse`, recopié par `DispatchJson.CopyProperties`), puis les champs en plus
  (`gateway-events.mdx`, « Message Create Extra Fields ») : `guild_id` ; `member` de l'auteur, **partiel** (le
  membre des routes REST sans `user`) ; `mentions` réécrit, chaque utilisateur avec son `member` partiel s'il est
  membre de la guilde. `MESSAGE_UPDATE` est le message complet (observé, UR-017) avec `tts` toujours faux (docs).
  `channel_type` (facultatif) n'est pas écrit : NetCord ne le lit pas.
- **Éphémère** (drapeau 64 sur le message, ou `MessageDeleted.IsEphemeral`) : dispatch sans guilde (ni
  `guild_id`, ni `member`, ni `member` des mentions), donc shard 0, et intent `DIRECT_MESSAGES` (avertissement
  de `gateway-events.mdx`, « Messages » ; amendement 07B § 2 de l'ADR 0007 ; UR-044). Seul le bot les reçoit :
  le fake n'a pas d'autre session. Documenté pour la création et la modification ; `MESSAGE_DELETE` d'un
  éphémère et le shard 0 sont des hypothèses, à confirmer (UR-044).
- `MESSAGE_DELETE` : `id`, `channel_id`, `guild_id` (absent en DM et pour un éphémère). `MESSAGE_DELETE_BULK` :
  `ids` (ordre de la requête, ceux réellement supprimés), `channel_id`, `guild_id`. La purge d'un ban suit le même
  chemin (un `MessageDeleted` ou un `MessagesBulkDeleted` par salon).
- Pin et dépin publient `MessageEdited` (⇒ `MESSAGE_UPDATE` avec `pinned`) et `ChannelPinsUpdated` ; un pin publie
  aussi le message système (type 6, `MESSAGE_CREATE`). L'ordre relatif du dépin reste à trancher (MP-RUN-04,
  PAR-REST-06A) : les tests ne le figent pas.

### Réactions (`ReactionDispatches`) et utilisateur (`UserDispatches`)

- `MESSAGE_REACTION_ADD` : `user_id`, `channel_id`, `message_id`, `guild_id` (absent en DM), `member` complet
  (en guilde, si l'utilisateur est membre), `emoji` partiel `{id, name}` (`id` nul pour un emoji unicode),
  `message_author_id`, `burst`, `burst_colors` vide, `type` (0 normal, 1 super). `animated` n'est pas écrit
  (emojis non modélisés, M4-REST-04A).
- `MESSAGE_REACTION_REMOVE` : `user_id`, `channel_id`, `message_id`, `guild_id`, `emoji`, `burst`, `type`.
  `_REMOVE_ALL` : `channel_id`, `message_id`, `guild_id`. `_REMOVE_EMOJI` : `channel_id`, `guild_id`, `message_id`,
  `emoji`.
- `USER_UPDATE` : l'utilisateur courant de `GET /users/@me` (`UserWire.ToCurrentUser`), sans intent. L'état ne
  modifie un profil que par `PATCH /users/@me` (le bot), seul cas où Discord envoie l'event ; un `UserUpdated`
  n'est publié que si une valeur change.

### `GUILD_CREATE`

Une seule forme, écrite par `GuildDispatches.WriteGuildCreate(GuildProjection, GatewaySessionShape)`
pour les initiaux comme pour une arrivée du bot (la `GuildProjection` de l'état, voir
[`state.md`](state.md)) :

1. l'objet guilde de `GET /guilds/{guild_id}` (`GuildWire.ToGuild(details, withCounts: false)`,
   recopié propriété par propriété depuis le JSON du DTO REST) : `owner_id` du propriétaire stocké,
   rôles par ordre de création, `emojis` et `stickers` vides (`[]`), pas de compteurs approximatifs.
   L'ADR 0017 (en revue) fait porter emojis et stickers à la projection complète : M4-REST-04A
   ajoutera ces entités à `GuildProjection` et les écrira ici, sans changer le reste de la forme ;
2. `joined_at` (adhésion du bot, format `O`), `large` (`member_count > LargeThreshold`),
   `unavailable: false`, `member_count` (tous les membres, propriétaire et bot compris),
   `voice_states` vide ;
3. `members` (`MembersFor`, DTO `GuildMemberResponse` de `MemberWire`) : sans `GUILD_PRESENCES`, ou
   au-delà de 75 000 membres (`MaxMembersWithPresences`), le bot seul (observé le 2026-12-06,
   UR-002 ; personne n'est en vocal dans le fake) ; avec, tous les membres si `member_count ≤
   LargeThreshold`, sinon le bot et les membres qui ont un rôle ou un pseudo (aucune présence
   modélisée : personne d'autre n'est en ligne ; à confirmer, UR-084) ; ordre d'adhésion ;
4. `channels` (DTO REST de la famille, par ID croissant, donc avec `guild_id` : à confirmer, UR-084), puis `threads`, `presences`,
   `stage_instances`, `guild_scheduled_events`, `soundboard_sounds` vides.

Seuls les champs documentés (`gateway-events.mdx`, « Guild Create Extra Fields ») sont écrits ; les
champs non documentés vus le 2026-12-06 ne sont pas imités.

### Sharding

`FakeGatewaySession.OwnsGuild(guildId)` : `(guild_id >> 22) % ShardCount == ShardId` avec le
`ShardCount` de la session ; sans guilde, seulement `ShardId == 0`. `READY.guilds` et les
`GUILD_CREATE` initiaux sont filtrés par la même formule.

## Barrières

`FlushAsync(ct)` : sous `Gate`, `ObjectDisposedException` si fermé, pompe, relance de la panne de
pompe ; si `DescribeBusyUnderLock()` est nul, repère `_closeMarkAtIdle` et rend une tâche terminée.
Sinon, un `FlushWaiter(_factsRead)` est mis en attente ; un jeton déjà annulé lève
`OperationCanceledException` sur-le-champ, un jeton annulé plus tard échoue le waiter avec le même
message. Le waiter est complété par `SignalUnderLock`, appelé à chaque signal (fait lu, frame
rendue, lecteur en attente, session liée, close, fin de connexion).

« Occupé » (`DescribeBusyUnderLock`, tous les motifs sont réunis dans le message) :

1. faits non encore lus dans le canal ;
2. par connexion ouverte : close **remis** mais connexion non libérée par le client ; frames non
   lues ; client pas revenu attendre dans `ReceiveAsync` ; connexion sans session (poignée de main
   en cours) ;
3. par provider : reconnexion attendue après un close du fake.

Messages : « FlushAsync was canceled before the Gateway became idle. Not idle: <motifs>. » ;
pour la borne `MaxFactsPerFlush` (10 000 faits lus pendant un même appel, vérifiée à chaque
pompe) : « The Gateway does not settle: more than 10000 state changes were committed during one
FlushAsync. A handler may be reacting to its own events. ». Fake fermé : `ObjectDisposedException`.

**`WaitForReadyAsync(client)`** : `client.Token` doit être **l'instance** du jeton du fake
(`ReferenceEquals`, sinon `ArgumentException`) ; le repère de closes est lu avant la barrière ;
après elle, `client.Status == Ready` et `IsSessionReady(client.SessionId)` (session non terminée
et liée). Sinon `InvalidOperationException` « The gateway client is not ready (status …, session
…). » suivie des closes envoyés depuis le dernier repos (« Close codes sent since the Gateway was
last idle: 4014 Disallowed intent(s). ») ou de « The fake sent no close code since the Gateway
was last idle. ». La version shardée refuse un client sans shard (non démarré) et nomme chaque
shard non prêt (« Shard {id} is not ready … »).

Garanties pour le test après `FlushAsync` : tout ce qui a été committé avant est traduit, NetCord
a mis son cache à jour et appelé les handlers, un handler qui n'attend que le fake est terminé
(invariant du pipeline REST : aucun appel REST du fake ne se suspend, hors délai d'interception).
Un handler qui se suspend pour de bon (`Task.Delay`, `Task.Run`, I/O, délai d'une interception, 429
`shared` intercepté, après lequel NetCord attend en temps réel) continue après la barrière.
`FlushAsync` ne doit pas être appelée depuis un handler.

## Fabriques

`GatewayClientFactory` (appelée par `FakeDiscord.CreateGatewayClient` et
`CreateShardedGatewayClient`) construit une configuration neuve par client ; celle de l'appelant
n'est pas modifiée.

| Propriété | Règle |
| --- | --- |
| `WebSocketConnectionProvider`, `Compression` (`UncompressedGatewayCompression`), `Hostname` | toujours ceux du fake (provider neuf par client, par shard pour un client shardé) |
| `RestClientConfiguration` | `Hostname`, handler et `NoWaitRateLimitManager` neufs du fake ; `Version`, `DefaultRequestProperties`, `Logger` de l'appelant |
| `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` | ceux de l'appelant, sinon `ImmediateReconnectStrategy`, `NullRateLimiterProvider.Instance`, `TimeProviderLatencyTimer` |
| `DefaultMessageProperties`, `Version`, `CacheProvider`, `Intents`, `ConnectionProperties`, `LargeThreshold`, `Presence`, `Shard`, `Logger` | ceux de l'appelant |

Client shardé : mêmes règles par fabrique. `TotalShardCount` : celui de l'appelant ; sinon 1 si
`ShardRange` est absent (NetCord n'appelle pas `GET /gateway/bot`) ; sinon nul. `MaxConcurrency` :
celui de l'appelant, sinon `TotalShardCount` (un seul lot, donc pas de 5 s réelles). Un
`MaxConcurrency` explicite inférieur au nombre de shards coûte 5 s réelles par lot. Un test de
garde (`GatewayConfigurationTests`) compare les propriétés publiques des trois configurations
NetCord à la liste connue.

Propriété : l'appelant possède le client (`using`) et le libère avant le fake. `FakeDiscord.DisposeAsync`
appelle `FakeGatewayServer.Close()` : connexions coupées sans close, sessions terminées, barrières
en attente échouées en `ObjectDisposedException`, abonnement libéré hors de `Gate` ; idempotent.

## Écarts entre le code et l'ADR 0009

Aucun ne change une décision de l'ADR. Les six premiers sont validés (UR-050) et à consigner par
l'amendement M3-01C ; les trois derniers viennent de M3-02 (le dernier porte sur l'amendement 04D
de l'ADR 0004) ; les observations d'UR-039 sont dans la
section suivante.

| Point | Texte de l'ADR | Code |
| --- | --- | --- |
| Verrous | files des connexions et journal : verrous feuilles | un seul verrou `Gate` pour tout, files comprises |
| Barrière | le client est revenu attendre dans `ReceiveAsync` | s'ajoute : un close remis mais dont la connexion n'est pas libérée par le client compte comme occupé |
| Envoi après close | connexion fermée dès que le close est remis | l'envoi reste permis jusqu'à la libération par le client |
| `v` ≠ 10 | `HELLO` puis close 4012 | pas de `HELLO` ; close retenu jusqu'au premier message |
| Client shardé | NetCord interroge `GET /gateway/bot` sans `TotalShardCount` | `TotalShardCount` vaut 1 par défaut |
| Panne de pompe | non prévue | gardée, relancée par chaque barrière |
| `GuildCreated` → `GUILD_CREATE` | « `GuildCreated` aussi » ; la consigne de M3-02 le disait « sans projection » | `GuildCreated` porte une `Projection` (non nulle si et seulement si le bot rejoint dans le même commit), pour que la forme reste unique et que la traduction ne relise pas l'état ; aucun `BotJoinedGuild` n'est publié dans ce cas, le nombre de faits de `CreateGuild` ne change pas |
| Mise en forme par session | « mise en forme propre à la session (`MESSAGE_CONTENT`) » | introduite dès M3-02 pour `large` et `members` de `GUILD_CREATE` (`GatewayDispatch.Shape`) ; `MESSAGE_CONTENT` l'utilisera |
| `members` et propriétaire | amendement 04D § 4 de l'ADR 0004 : `GUILD_CREATE` compte le propriétaire dans `member_count` **et** `members` | `member_count` le compte toujours ; `members` ne le liste qu'avec `GUILD_PRESENCES` (sans cet intent, le bot seul : observé, UR-002 ; à confirmer avec l'intent, UR-084) |

## Hypothèses et observations

| Point | Statut | Renvoi |
| --- | --- | --- |
| `IDENTIFY` sans `intents` ⇒ 4013 | observé, conforme | UR-039 (2) |
| ordre des refus : le **shard** précède le jeton et les intents ; `shard` mal formé ⇒ 4010 ; `token` non chaîne ⇒ op 9 | observé ; le code contrôle le jeton avant le shard, ferme en 4001 un `shard` ou un `token` mal formé : à aligner (PAR-GW-06) | UR-039 (1, 12) |
| `RESUME` avec jeton faux ⇒ op 9 `d: false` | observé, conforme | UR-039 (3) |
| `RESUME` d'une session liée à une autre connexion ⇒ transfert et `RESUMED` ; l'ancienne reste ouverte, sans dispatch | observé ; le code répond op 9 : à aligner (PAR-GW-06) | UR-039 (4) |
| double `IDENTIFY` ⇒ 4005 ; session **non** reprenable ensuite | observé ; le code la laisse reprenable : à aligner | UR-039 (5) |
| op 3 et 31 avant `IDENTIFY` ⇒ 4003 ; op 1 ⇒ op 11 | observé, conforme (op 4, 8, 43 non testés) | UR-039 (6) |
| `seq` trop grand ⇒ `RESUMED`, pas de 4007 | observé ; le code ferme en 4007 : à aligner | UR-039 (7) |
| `RESUME` valide : `GUILD_CREATE` rejoué puis `RESUMED` avec `s` | observé, conforme | UR-039 (8) |
| `RESUME` sur la connexion liée ⇒ rejeu puis `RESUMED` ; code : 4005 | observé : à aligner | UR-039 (10) |
| `IDENTIFY` accepté sur la connexion qui vient de recevoir un op 9 | observé, conforme | UR-039 (9) |
| objet sans `op` entier ⇒ 4002 | observé, conforme | UR-039 (11) |
| `?v=9` ⇒ `HELLO` puis `READY` avec `v = 9` | observé ; décision : accepter la v9 (UR-073) ; code : 4012 | UR-039 (13), UR-073 |
| `compress=uncompressed` accepté par Discord | observé | UR-060 |
| `READY.guilds` = `{id, unavailable: true}` ; `GUILD_CREATE` initial avec `unavailable: false`, `joined_at`, `large`, `owner_id`, `member_count` total, `members` réduit au bot (sans `GUILD_PRESENCES`) | observé le 2026-12-06, conforme | UR-002 (connexion préalable) |
| `GUILD_DELETE` du bot : avec ou sans `GUILD_MEMBER_REMOVE` ; pas de `GUILD_MEMBER_ADD` à l'arrivée du bot | à confirmer (étapes 1 et 2 non jouées) | UR-002, UR-025 |
| `members` avec `GUILD_PRESENCES` : tous jusqu'à `large_threshold`, au-delà les membres avec rôle ou pseudo et le bot | documenté (`gateway-events.mdx`, « Request Guild Members »), non observé : à confirmer | UR-084 |
| `channels` de `GUILD_CREATE` avec `guild_id` (DTO REST réutilisé) | hypothèse : à confirmer | UR-084 |
| `large` = `member_count > large_threshold` ; `large_threshold` hors de 50–250 ramené dans l'intervalle | hypothèse : à confirmer | UR-083 |
| `CHANNEL_*` d'un group DM sous `GUILDS`, sans `guild_id`, `CHANNEL_DELETE` quand le bot quitte | hypothèse (docs : `GUILDS`) : à confirmer | UR-022 |
| `CHANNEL_PINS_UPDATE` : `last_pin_timestamp` toujours présent, `null` sans pin, six décimales et `+00:00` ; `MESSAGE_UPDATE` complet au pin | observé le 2026-12-06, conforme | UR-017 |
| ordre du dépin (`CHANNEL_PINS_UPDATE` / `MESSAGE_UPDATE`) | non figé par les tests ; le code suit l'ordre des faits (`MessageEdited` puis `ChannelPinsUpdated`) | MP-RUN-04, PAR-REST-06A |
| éphémères : `MESSAGE_CREATE`/`_UPDATE`/`_DELETE` au bot sous `DIRECT_MESSAGES`, sans `guild_id` ni `member` | documenté pour CREATE/UPDATE (`gateway-events.mdx`, « Messages ») ; `MESSAGE_DELETE` et shard 0 : hypothèse, à confirmer (décision de l'amendement 07B) | UR-044 |
| `TYPING_START`, `MESSAGE_REACTION_ADD` et `MESSAGE_REACTION_REMOVE` du bot lui-même reçus par sa session | hypothèse (Discord envoie à toute session qui a l'intent, auteur compris) : à confirmer | UR-089 |
| `mentions[].member` partiel pour un mentionné membre de la guilde, absent sinon | documenté (« Message Create Extra Fields ») | — |
| déplacer un salon sous une catégorie : `CHANNEL_UPDATE` du salon **et** de la catégorie | observé le 2026-12-10 ; l'état ne publie que le salon : non reproduit (tâche à créer) | UR-009 |

## À implémenter

- **M3-01B — journal des frames** (`Recording/`). Une entrée par frame dans les deux sens : client
  → fake à la réception du message complet dans `SendAsync`, avant son traitement ; fake → client
  à l'écriture dans la file d'une connexion, close compris ; un dispatch conservé par une session
  détachée n'y entre qu'au rejeu, marqué comme tel. Chaque entrée : numéro de connexion,
  `session_id` s'il existe, sens, opcode, `t`, `s`, payload détaché, code et libellé pour un
  close. `token` d'`IDENTIFY` et de `RESUME` masqué. Verrou feuille propre, pris en dernier ;
  une entrée est ajoutée par un appelant qui tient `Gate` (l'ordre est celui des transitions) ;
  une lecture ne prend que ce verrou. Les messages ignorés pendant une fermeture y figurent.
  L'exposition publique et les assertions : M3-10 (amendement de l'ADR 0012).
- **M2-10 — `Interaction.Guild`** : réutiliser la `GuildProjection` de l'état (forme unique d'une
  guilde complète, ADR 0009 § 5) plutôt qu'une projection propre aux interactions.
- **M3-03B — traduction, seconde moitié.** Même recette (un fichier `Dispatch/<Domaine>Dispatches.cs`
  par domaine, fait enrichi côté état s'il manque une donnée). Le bot retiré d'une guilde
  (`MemberRemoved` du bot : route de départ ou `guild.RemoveMember`) produit `GUILD_DELETE` avec
  le seul `id`, puis plus rien pour cette guilde ; jamais de commande Gateway pour le retirer.
  `GUILD_UPDATE` (avant `CHANNEL_DELETE` à la suppression d'un salon désigné, UR-016), membres, rôles,
  bans, `APPLICATION_COMMAND_PERMISSIONS_UPDATE`.
- **M3-04 — intents.** Compléter la table `EventIntents` pour les events de M3-03B et suivants (la
  distinction guilde / DM est en place) ; le filtre par session est en place dans la pompe.
  `MESSAGE_CONTENT` (`content`, `embeds`, `attachments`, `components` vidés hors mentions, auteur bot et
  DM) par `GatewayDispatch.Shape` dans `MessageDispatches.WriteMessage` (et `ShapingIntents`) et, par
  M3-04B, dans les réponses REST.
- **M3-05 — commandes de test**, synchrones et sans barrière, qui pompent avant d'agir :
  `Disconnect(closeCode, client)` (close du serveur, destin de la session par `FateOf`),
  `RequestReconnect(client)` (op 7, session reprenable), `InvalidateSession(resumable, client)`
  (op 9 ; session terminée si `resumable` est faux), tests de rejeu d'un event manqué et d'un
  `RESUME` de session liée, 4000, 4008, 4009. Cible : un client nul vise toutes les sessions
  prêtes ; sinon la session de ce client, reconnue par `ReferenceEquals(client.Token, jeton du fake)`
  puis `client.SessionId` ; un client d'un autre fake : `ArgumentException` ; aucune session
  visée : `InvalidOperationException`.
- **M3-11 — `Dispatch(eventName, dataJson, guildId)`.** Nom vide ou JSON invalide :
  `ArgumentException`. Routage par shard et intents d'après le nom d'event (nom inconnu : toutes
  les sessions) ; numéroté, conservé, rejoué ; ne modifie pas l'état ; sans filtre d'adhésion ni
  `MESSAGE_CONTENT`.
- **M3-06 — sharding** : `GET /gateway` (URL sentinelle), `GET /gateway/bot` (`shards: 1`,
  `session_start_limit` `{ total: 1000, remaining: 1000, reset_after: 0, max_concurrency: 1 }`) ;
  revoir le défaut `TotalShardCount = 1` du client shardé.
- **M3-07** : op 3, 4 et 8 (`GUILD_MEMBERS_CHUNK`). **M3-08 / M3-09** : `INTERACTION_CREATE` sans
  intent requis (guilde ou shard 0), `DispatchAsync` qui commit puis attend `FlushAsync`
  (`InvalidOperationException` avant tout commit sans session prête) ; commandes texte du harnais
  Services ([`services.md`](services.md)). **M5-01** : `UseFakeDiscord` applique les règles du
  tableau des fabriques aux options NetCord, seams de temps compris ; rattachement d'un client du
  host à `WaitForReadyAsync` : M5-ADR-10.
- **M3-01C / PAR-GW-06** : aligner `IDENTIFY`, `RESUME` et 4005 sur le tableau des observations,
  accepter la v9 (`READY.v` = 9).
- **Tests attendus**, en plus du cas nominal de chaque ligne de parité : M3-03B, après l'arrivée du
  bot (`GuildCreateTests`), les faits suivants de la guilde sont reçus ; le bot quitte une guilde :
  le `GUILD_DELETE` **est reçu**, bien que le bot ne soit plus membre après le fait, et un message
  seedé ensuite dans cette guilde ne l'est pas. M3-05, un envoi du client entre un `Disconnect` et la
  remise du close est ignoré sans exception ; un `RESUME` d'une session liée depuis un second client
  suit l'observation d'UR-039 (transfert), non l'hypothèse d'origine (op 9).
- **Découpage de M3** : M3-01 (livré) absorbe les fabriques et les seams de temps ; M3-01B le
  journal ; M3-02 (livré) `GuildProjection` et `GUILD_CREATE` ; M3-03 la traduction, par domaine (M3-03A
  livré : salons, messages, réactions, pins, saisie, utilisateur ; M3-03B : guilde, membres, rôles, bans) ; M3-04 les intents, la partie REST de `MESSAGE_CONTENT` revenant au
  `rest-implementer` (M3-04B) ; M3-05 la reprise et les commandes ; M3-06 le sharding et les deux
  routes REST ; M3-07 les envois op 3, 4, 8 ; M3-08 `INTERACTION_CREATE` ; M3-09 les commandes texte
  (après M3-ADR-08B) ; M3-10 l'exposition du journal ; M3-11 `Dispatch`.

## Tests

`tests/Enx.NetCord.Testing.Tests/Gateway/` : `FakeWebSocketConnectionTests`,
`GatewayHandshakeTests` (dont la garde « dispose sans `CloseAsync` » et un handler de `Ready`
qui enchaîne des appels REST), `GatewayCloseCodeTests`, `GatewayPumpTests`, `GatewayPumpFailureTests`,
`GatewayBarrierTests`, `GatewayConfigurationTests` (garde de dérive), `GatewayOptionsTests`,
`CreateGatewayClientTests`, `ShardedGatewayClientTests`, `GuildCreateTests` (initiaux, forme brute
observée, arrivée du bot, intents, `GUILD_PRESENCES` et `large_threshold`, rejeu, shards),
`ChannelDispatchTests` (salons de guilde et cache NetCord, catégorie supprimée, group DM brut, DM 1:1 et
retrait d'un destinataire sans dispatch, pins bruts et intents, saisie), `MessageDispatchTests` (forme
brute avec `member` et mentions partiels, réponse citée, `tts` d'une mise à jour, pin, suppressions, intents
de guilde et de DM, éphémères, shards), `ReactionDispatchTests`, `UserDispatchTests` ; support dans
`GatewayTestSupport` et `DispatchTestSupport` (session brute, `ReceiveDispatchAsync`).
