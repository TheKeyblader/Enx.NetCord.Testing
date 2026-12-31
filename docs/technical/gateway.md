# Gateway — conception interne

> Domaine : `src/Enx.NetCord.Testing/Gateway/**` et le journal des frames (`Recording/GatewayFrame*.cs`,
> `Recording/RecordedGatewayFrame.cs`).
> Tenu par le `gateway-implementer` ([règles](README.md)). Le « pourquoi » est
> dans l'[ADR 0009](../adr/0009-gateway-fake.md) ; le modèle d'état que la Gateway lit
> (`StateChange`, abonnement, projection) dans [`state.md`](state.md) ; la livraison d'une
> interaction par la Gateway dans [`interactions.md`](interactions.md).
>
> Livré : connexion en mémoire, `HELLO`, `IDENTIFY`, `READY`, `RESUME`, `HEARTBEAT`, close codes
> protocolaires, pompe des faits, `FlushAsync`, `WaitForReadyAsync`, fabriques, seams de temps,
> options (M3-01), protocole de session aligné sur l'observé d'UR-039 (PAR-GW-06, amendement 09C ; PAR-GW-08) ;
> `GUILD_CREATE` initiaux et à l'arrivée du bot, filtre d'intents par session,
> mise en forme par session (M3-02) ; traduction des faits de salons (group DM compris), messages
> (éphémères compris), réactions, pins, saisie et `USER_UPDATE`, intents de guilde et de DM (M3-03A) ;
> guilde (`GUILD_UPDATE`, départ du bot), membres, rôles, bans et permissions de commandes (M3-03B) ;
> journal interne des frames (M3-01B) et sa projection publique, `discord.Recorded.GatewayFrames` (M3-10A) ; table d'intents complète et `MESSAGE_CONTENT` dans les
> dispatchs de messages (M3-04) ; `INTERACTION_CREATE` et contrôle d'une session prête
> (M3-08 ; terminal public `DispatchAsync` : [`interactions.md`](interactions.md), « Voie Gateway ») ;
> commandes de test `Disconnect`, `RequestReconnect` et `InvalidateSession` (M3-05), `Dispatch` (M3-11) ;
> `GET /gateway` et `GET /gateway/bot` (M3-06) ; commandes du client identifié, op 3, 4 et 8 :
> `GUILD_MEMBERS_CHUNK`, `VOICE_STATE_UPDATE` et `voice_states` (M3-07) ; présence d'un tiers : `PRESENCE_UPDATE`,
> `presences` de `GUILD_CREATE` et de `GUILD_MEMBERS_CHUNK` (M3-07C) ; invitations (M3-03F, M4-REST-03E).
> Emojis et stickers : dans l'objet guilde et les réactions (M4-REST-04A, M4-REST-04), `GUILD_EMOJIS_UPDATE` et
> `GUILD_STICKERS_UPDATE` (M3-03E). Webhooks : `WEBHOOKS_UPDATE` (M3-03G). Sondages :
> `MESSAGE_POLL_VOTE_ADD` et `_REMOVE` (M4-REST-06B). Événements planifiés et scènes : `GUILD_SCHEDULED_EVENT_*`,
> `STAGE_INSTANCE_*` et leurs deux tableaux de `GUILD_CREATE` (M4-REST-07D). Auto-modération :
> `AUTO_MODERATION_RULE_*` et `AUTO_MODERATION_ACTION_EXECUTION` (M4-REST-07E). Journal d'audit :
> `GUILD_AUDIT_LOG_ENTRY_CREATE` (M4-REST-08C). API de branchement d'un client que le fake ne
> construit pas : `Token`, `PublicKey`, `Create…Configuration` (M5-01A). Le reste est marqué
> « à implémenter (ID) » (dernière section).

## Types et fichiers

| Type | Fichier (`Gateway/`) | Rôle |
| --- | --- | --- |
| `FakeDiscordGateway` | `FakeDiscordGateway.cs` | API publique : `FlushAsync`, `WaitForReadyAsync` (un client, un client shardé), `Disconnect`, `RequestReconnect`, `InvalidateSession`, `Dispatch` |
| `FakeGatewayServer` | `FakeGatewayServer.cs` | verrou, sessions, connexions, providers, pompe, signal de repos, `IDENTIFY`/`RESUME`, commandes de test |
| `GatewayCommandTarget` | `FakeGatewayServer.cs` | le client visé par une commande : `SessionId` et `Status` lus avant de prendre `Gate` |
| `FakeWebSocketConnectionProvider`, `ExpectedReconnect` | `FakeWebSocketConnectionProvider.cs` | un par client (un par shard) ; la reconnexion que NetCord doit, début et fin de sa tentative |
| `FakeWebSocketConnection`, `ClientEnd` | `FakeWebSocketConnection.cs` | une tentative de NetCord : file sortante, lecture en attente, close ; la façon dont le client l'a quittée (`Closed`, `Aborted`, `Disposed`) |
| `FakeGatewaySession` | `FakeGatewaySession.cs` | identifiant, shard, intents, borne, séquence, dispatchs conservés, connexion liée |
| `GatewayFrames`, `GatewayFrame`, `GatewayPayloads` | `GatewayFrames.cs`, `GatewayPayloads.cs` | enveloppe `{t, s, op, d}` sérialisée une fois (`GatewayFrame` : octets, `Opcode`, `EventName`, `Sequence` ; `InteractionId` et `SessionNumber` d'une interaction, « Marque de flot »), `HelloPayload`, `ReadyPayload`, `GatewayJsonContext` |
| `GatewayFrameJournal`, `GatewayFrameEntry`, `GatewayFrameRedaction` | `../Recording/`, fichiers du même nom | journal interne des frames (`Snapshot`, `SnapshotFrom`), son entrée, masquage des jetons (« Journal des frames ») |
| `RecordedGatewayFrame`, `GatewayFrameDirection` | `../Recording/`, fichiers du même nom | publics, namespace racine : une frame projetée, son sens (« Projection publique ») ; lus par `DiscordRecording.GatewayFrames` |
| `GatewayCloseCodes`, `DiscordGatewayCloseCode` | fichiers du même nom | libellés, destin de la session, reconnexion de NetCord ; énumération publique |
| `GatewayIntentRules` | `GatewayIntentRules.cs` | bits documentés et privilégiés |
| `EventIntents` | `EventIntents.cs` | intents requis par event, selon que le dispatch a une guilde et qu'il concerne le bot lui-même (`RequiredFor(nom, inGuild, concernsCurrentUser)`, `Allows(dispatch, intents)`) ; toute la liste des docs, events non encore produits compris |
| `GatewayClientFactory` | `GatewayClientFactory.cs` | configurations de client Gateway, shardé ou non ; leur partie REST vient de `RestClientFactory` (« Fabriques ») |
| `GatewayFlow`, `GatewayFlowMark` | `GatewayFlow.cs` | la frame que traite le flot d'exécution courant (`AsyncLocal`) : connexion, numéro de session, interaction (« Marque de flot ») |
| `FakeGatewayLogger` | `FakeGatewayLogger.cs` | journal d'un client ou d'un shard : transmet tout à celui de l'appelant, garde l'exception d'un handler avec son interaction (« Journal du client ») |
| `GatewayRoutes` | `../Rest/Routes/Gateway/GatewayRoutes.cs` | `GET /gateway`, `GET /gateway/bot` (« Sharding ») ; DTO dans `../Serialization/GatewayResponses.cs` |
| `ImmediateReconnectStrategy`, `TimeProviderLatencyTimer` | fichiers du même nom | seams de temps ; la première prévient aussi le provider de la fin d'une reconnexion |
| `GatewayDispatches` | `Dispatch/GatewayDispatches.cs` | traduction fait → dispatchs (`Translate(fait, botId)`, fonction pure du fait et de l'ID du bot) |
| `GatewayDispatch`, `GatewaySessionShape` | `Dispatch/GatewayDispatch.cs` | un dispatch (nom, guilde, `d` commun ou mis en forme par session, `ConcernsCurrentUser`, `IgnoresMembership`, `InteractionId`) ; paramètres de session qui changent `d` |
| `GuildDispatches` | `Dispatch/GuildDispatches.cs` | `GUILD_CREATE` d'une `GuildProjection` (`GuildCreateOf`, `WriteGuildCreate`, `MembersFor`), `GUILD_UPDATE` (`GuildUpdateOf`), `GUILD_DELETE` (`GuildDeleteOf`) |
| `GuildMembersRequest`, `VoiceStateRequest`, `PresenceUpdateRequest` | `GatewayClientMessages.cs` | lecture du `d` d'un op 8, 4 et 3 (« Commandes du client identifié ») ; `TryGetSnowflake`, `TryGetFlag`, `TryGetValue` |
| `MemberDispatches` | `Dispatch/MemberDispatches.cs` | `GUILD_MEMBER_ADD`/`_UPDATE`/`_REMOVE` ; `GUILD_MEMBERS_CHUNK` (`ChunksOf`) |
| `VoiceDispatches` | `Dispatch/VoiceDispatches.cs` | `VOICE_STATE_UPDATE` (`UpdateOf`), élément de `GUILD_CREATE.voice_states` (`PartialOf`) |
| `PresenceDispatches` | `Dispatch/PresenceDispatches.cs` | `PRESENCE_UPDATE` (`UpdateOf`), élément de `presences` de `GUILD_CREATE` et de `GUILD_MEMBERS_CHUNK` (`PartialOf`) |
| `RoleDispatches` | `Dispatch/RoleDispatches.cs` | `GUILD_ROLE_CREATE`/`_UPDATE`/`_DELETE` |
| `BanDispatches` | `Dispatch/BanDispatches.cs` | `GUILD_BAN_ADD`/`_REMOVE` |
| `CommandDispatches` | `Dispatch/CommandDispatches.cs` | `APPLICATION_COMMAND_PERMISSIONS_UPDATE` |
| `InviteDispatches` | `Dispatch/InviteDispatches.cs` | `INVITE_CREATE` (`CreateOf`), `INVITE_DELETE` (`DeleteOf`) |
| `ExpressionDispatches` | `Dispatch/ExpressionDispatches.cs` | `GUILD_EMOJIS_UPDATE` (`EmojisUpdateOf`), `GUILD_STICKERS_UPDATE` (`StickersUpdateOf`) |
| `WebhookDispatches` | `Dispatch/WebhookDispatches.cs` | `WEBHOOKS_UPDATE` (`UpdateOf`) |
| `ChannelDispatches` | `Dispatch/ChannelDispatches.cs` | `CHANNEL_CREATE`/`_UPDATE`/`_DELETE`, `CHANNEL_PINS_UPDATE`, `TYPING_START` |
| `ThreadDispatches` | `Dispatch/ThreadDispatches.cs` | `THREAD_CREATE`, `_UPDATE`, `_DELETE`, `THREAD_MEMBER_UPDATE`, `THREAD_MEMBERS_UPDATE` ; élément de `GUILD_CREATE.threads` (`WriteInGuildCreate`) |
| `MessageDispatches` | `Dispatch/MessageDispatches.cs` | `MESSAGE_CREATE`/`_UPDATE` (`WriteMessage`), `MESSAGE_DELETE`, `MESSAGE_DELETE_BULK` ; éphémères |
| `ReactionDispatches` | `Dispatch/ReactionDispatches.cs` | `MESSAGE_REACTION_ADD`/`_REMOVE`/`_REMOVE_ALL`/`_REMOVE_EMOJI` |
| `PollDispatches` | `Dispatch/PollDispatches.cs` | `MESSAGE_POLL_VOTE_ADD` (`AddOf`), `MESSAGE_POLL_VOTE_REMOVE` (`RemoveOf`) |
| `ScheduledEventDispatches` | `Dispatch/ScheduledEventDispatches.cs` | `GUILD_SCHEDULED_EVENT_CREATE`/`_UPDATE`/`_DELETE` (`CreateOf`, `UpdateOf`, `DeleteOf`), `_USER_ADD`/`_USER_REMOVE` (`UserAddOf`, `UserRemoveOf`) ; élément de `GUILD_CREATE.guild_scheduled_events` (`ObjectOf`) |
| `StageInstanceDispatches` | `Dispatch/StageInstanceDispatches.cs` | `STAGE_INSTANCE_CREATE`/`_UPDATE`/`_DELETE` |
| `AutoModerationDispatches` | `Dispatch/AutoModerationDispatches.cs` | `AUTO_MODERATION_RULE_CREATE`/`_UPDATE`/`_DELETE` (`CreateOf`, `UpdateOf`, `DeleteOf`), `AUTO_MODERATION_ACTION_EXECUTION` (`ExecutionOf`, mis en forme par session) |
| `AuditLogDispatches` | `Dispatch/AuditLogDispatches.cs` | `GUILD_AUDIT_LOG_ENTRY_CREATE` (`CreateOf`) |
| `UserDispatches` | `Dispatch/UserDispatches.cs` | `USER_UPDATE` |
| `InteractionDispatches` | `Dispatch/InteractionDispatches.cs` | `INTERACTION_CREATE` (`CreateOf`) |
| DTO des `d` | `Dispatch/DispatchPayloads.cs` | `d` qui ne sont pas une ressource REST (suppression, réactions, `PollVotePayload` partagé par les deux events de vote, pins, saisie, `GuildDeletePayload`, `GuildUserEventPayload` partagé par `GUILD_MEMBER_REMOVE` et `GUILD_BAN_*`, `GuildRoleEventPayload`, `GuildRoleDeletePayload`, `GuildEmojisUpdatePayload`, `GuildStickersUpdatePayload`, `InviteCreatePayload`, `InviteDeletePayload`, `WebhooksUpdatePayload`, `ThreadDeletePayload`, `VoiceStatePayload`, `GuildMembersChunkPayload`, `PresencePayload` et ses `PresenceUserPayload`, `ActivityPayload`, `ClientStatusPayload`, `ScheduledEventUserPayload` partagé par les deux events d'inscription), inscrits dans `GatewayJsonContext` |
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
  `UncompressedGatewayCompression`. Tout autre `compress` est ignoré. `v` absent, `9` ou `10` : version
  prise en charge, gardée par la connexion (`ApiVersion`, 10 si `v` est absent) et rendue par `READY.v` ; rien
  d'autre n'en dépend, les payloads sont ceux de la v10. Toute autre valeur : pas de `HELLO`, close 4012
  **retenu** (`_heldClose`) jusqu'au premier message du client, que le fake ignore : NetCord envoie
  `IDENTIFY` aussitôt après l'ouverture, et le close remis plus tôt ferait échouer `StartAsync`. Hôte et
  chemin sont ignorés.
- **Message du client.** Au-delà de 4 096 octets (`MaxClientMessageSize`), JSON illisible,
  ou objet sans `op` entier : close 4002. Le type du message n'est pas lu : un message binaire est traité comme un
  texte (observé, UR-133 ; ce qui contredit l'ADR, voir « Écarts entre le code et l'ADR 0009 »). Un surrogate isolé (`"\ud800"`, JSON valide pour l'analyseur) ne
  lève jamais hors de `SendAsync`, que NetCord relancerait sans fin : `TryGetMember` saute un nom illisible,
  `GetStringOrNull` tient un `token` ou un `session_id` illisible pour faux (hypothèse, non observé).
- **Close en cours.** Tant que le fake a mis un close en file, un message du client est journalisé puis
  ignoré sans exception par `OnMessageUnderLock` (le premier libère le close retenu,
  `ReleaseHeldCloseUnderLock`). Une fois le close **remis**, l'envoi reste
  permis jusqu'à ce que le client libère la connexion (`Abort`, `Dispose`, `CloseAsync`) ou que le
  fake soit fermé, comme `ClientWebSocket` en `CloseReceived`.
- **Aucune écriture après un close** : `EnqueueUnderLock` ignore toute frame qui suit.
- **Reconnexion due.** À chaque close du fake, si `GatewayCloseCodes.NetCordReconnects(code)`
  (tout code sauf 4004, 4010 à 4014), et à chaque op 7, le provider note `ExpectReconnect(cause, connexion)` :
  une instance neuve d'`ExpectedReconnect` (`Cause`, texte du diagnostic ; `AfterConnection`). Elle est effacée par :
  - `BindUnderLock`, quand une connexion du provider est liée à une session ;
  - `OnClientEndedUnderLock`, quand le client quitte la connexion qui a reçu ce close ou cet op 7 autrement que
    NetCord avant de se reconnecter : l'attente n'est gardée qu'après un `Dispose` qui suit la **lecture** du close
    (`CloseDelivered`) ou un `Abort` qui suit celle de l'op 7 (`ReconnectDelivered`) ;
  - `CloseAsync` sur **toute** connexion du provider, même une nouvelle, ouverte et pas encore liée (client fermé
    dans un handler `Connect`) : NetCord ne l'appelle que pour s'arrêter (`WebSocketClient.CloseIfStartedAsync`) ;
  - la fin de la tentative de NetCord (puce suivante).
- **Fin de la tentative.** `WebSocketClient.ResumeAsync` énumère `GetDelays()` dans un `foreach` : l'énumérateur est
  libéré à chaque sortie (connecté, échec, client fermé). `ImmediateReconnectStrategy`, qui connaît le provider de son
  client, appelle `BeginReconnect` au début de l'énumération et `EndReconnect` dans son `finally`, sur le thread de
  NetCord et hors de tout verrou (les deux prennent `Gate`). Un client fermé pendant que NetCord traite la coupure (à
  coup sûr : dans son handler `Disconnect` ou `Close`, exécuté avant la reconnexion) ne retient donc pas la barrière.
  - `BeginReconnect` rend l'attente présente ; nul si la connexion qui l'a causée est encore ouverte (client relancé
    entre-temps : une autre tentative y répondra). Cas très artificiel non couvert, où la barrière peut finir trop
    tôt : un handler `Close` ferme le client, le relance, puis appelle `Disconnect(...)` ; si la nouvelle connexion est
    déjà libérée quand l'ancienne tentative énumère ses délais, celle-ci prend l'attente de la nouvelle et l'efface.
  - `EndReconnect` ignore une attente qui n'est plus **cette instance** (une autre coupure est survenue depuis). Sans
    connexion ouverte du provider, il efface l'attente et signale les barrières. S'il en reste une, pas encore liée
    (`RESUME` refusé, `IDENTIFY` à venir), l'attente demeure et la retient (`LastAttempt`) : elle cesse quand cette
    connexion est liée, ou quand le client la quitte, de quelque façon que ce soit.
  - Client shardé : `CreateShardedConfiguration` associe la stratégie d'un shard au dernier provider créé pour lui.
    NetCord appelle la fabrique du provider avant celle de la stratégie
    (`ShardedGatewayClient.GetGatewayClientConfiguration`) ; dans l'ordre inverse, la stratégie serait sans provider,
    ou avec celui du démarrage précédent, et ne préviendrait plus (les tests shardés échoueraient).
- **Limites de la barrière**, écrites dans les remarques XML de `FakeDiscordGateway` :
  - une `ReconnectStrategy` de l'appelant ne prévient pas le fake : un client fermé pendant que NetCord traite une
    coupure fait attendre la barrière jusqu'à l'annulation du jeton ;
  - un client que le test quitte sans `CloseAsync`, entre la lecture de la coupure par NetCord et son traitement, ne se
    distingue pas d'un client qui se reconnecte dans deux combinaisons, et deux seulement : `Dispose` après la lecture
    du close, `Abort` après celle de l'op 7. NetCord s'arrête sans énumérer les délais, et la barrière attend.
    `CloseAsync`, ou un `FlushAsync` avant, l'évite ;
  - un client libéré sans `CloseAsync` dans son handler `Disconnect` ou `Close` se reconnecte quand même (`Dispose`
    n'annule pas le jeton de `ResumeAsync`) : la barrière attend cette reconnexion, qui vient, et la session reste liée.
- **Dispose sans `CloseAsync`.** NetCord ne se reconnecte pas, par un accident de son code
  (`ConnectionState.Dispose` libère le jeton de déconnexion avant la connexion ; la tâche de lecture,
  que personne n'observe, s'arrête sur `ObjectDisposedException`). Le test
  `Dispose_ConnectedClientWithoutCloseAsync_NeitherReconnectsNorBlocksTheBarrier`
  (`GatewayHandshakeTests`) échouerait si NetCord changeait cet ordre.

### Marque de flot

Décision : [amendement 09D](../adr/0009-gateway-fake.md#amendement-09d--lexception-dun-handler-dinteraction-signalée-au-test).
NetCord lit une frame et exécute ses handlers dans un même flot (`WebSocketClient.ReadAsync` appelle
`HandleMessageReceived` après `ReceiveAsync`) : une valeur `AsyncLocal` posée par la lecture suit les handlers, même
suspendus, jusqu'à la journalisation de leur échec. Elle dit de quelle interaction vient une exception.

- **Origine, portée par la frame.** `InteractionDispatches.CreateOf` pose `GatewayDispatch.InteractionId` ;
  `ProcessFactUnderLock` est seul à le passer à `DispatchUnderLock`, qui écrit `GatewayFrame.InteractionId` et
  `SessionNumber` (`FakeGatewaySession.Number`). Les deux sont nuls pour toute autre frame, un
  `Dispatch("INTERACTION_CREATE", …)` du test compris : le JSON n'est jamais analysé. La frame conservée les garde, donc
  un rejeu aussi : le handler s'exécute alors deux fois, et lève deux fois.
- **Pose.** `FakeWebSocketConnection.ReceiveAsync` appelle `GatewayFlow.Begin(this)` en première instruction, à chaque
  appel, même s'il lève ensuite : la marque de la frame précédente ne survit pas dans la boucle de lecture, seulement
  dans les handlers qu'elle a lancés. La méthode doit rester **non asynchrone** : une méthode `async` rend sa valeur
  `AsyncLocal` à l'appelant en sortant.
- **Remplissage.** `TakeUnderLock` recopie l'origine de la frame dans la marque du lecteur (`GatewayFlowMark.Fill`) avec le
  **dernier** fragment d'une frame texte, celui dont le flot exécute les handlers ; rien pour un fragment intermédiaire
  ni pour un close. Une lecture en attente garde sa marque (`_pendingMark`), remplie par `EnqueueUnderLock` avant
  `TrySetResult`. L'origine n'est jamais lue sur la connexion : elle n'a plus de session dès qu'un close est mis en file,
  alors que des frames restent à lire devant lui.
- **Lecture** : `GatewayFlow.Current`, sans verrou ; une marque ne change plus une fois sa lecture terminée. Seul
  `FakeGatewayLogger` la lit (« Journal du client »).

## Sessions

Une connexion est « ouverte », puis « liée » à une session (`Session`/`Connection` sont
réciproques), puis fermée. Une session est prête (liée), détachée (reprenable) ou terminée
(`Ended`, ses dispatchs conservés effacés). `IDENTIFY` accepté crée la session **et** met `READY`
en file dans la même étape. Une session peut passer d'une connexion à une autre par `RESUME` : la
première est alors « dépossédée » (`FakeWebSocketConnection.Dispossessed`, voir « `RESUME` »).

### `IDENTIFY`

Sur une connexion non liée ; un second `IDENTIFY` sur une connexion liée ferme en 4005 et termine la
session. `FakeGatewayServer.Identify` contrôle dans cet ordre, le premier refus l'emporte :

1. `d` absent ou qui n'est pas un objet ⇒ **op 9 `d: false`**, sans close, comme au point 3.
2. `shard` : s'il est présent et non nul, un tableau de deux entiers (`TryGetInt32Strict`) avec
   `num_shards ≥ 1` et `shard_id` dans `[0, num_shards[` ; mal formé ou hors bornes ⇒ 4010. Absent ou
   nul : `[0, 1]`.
3. `token` absent, nul ou d'un autre type que chaîne ⇒ **op 9 `d: false`**, sans close : la connexion
   reste sans session et accepte un nouvel `IDENTIFY`. C'est le `ValueKind` qui décide : une chaîne
   illisible (surrogate isolé) est un jeton faux, en 4004.
4. `token` chaîne : `Bot ` toléré, comparé au jeton brut du bot ⇒ 4004.
5. `intents` : un entier non signé, écrit en nombre ou en chaîne de chiffres (`TryGetUnsigned`) ; absent, nul,
   de toute autre forme, ou avec un bit absent de `GatewayIntentRules.Documented` ⇒ 4013.
6. intent privilégié absent de `FakeDiscordOptions.PrivilegedIntents` ⇒ 4014.
7. `presence` ni absente ni nulle, et mal formée (`PresenceUpdateRequest.IsValid`, comme un op 3) ⇒ 4001
   (hypothèse, UR-144).

`large_threshold` : un entier est ramené dans `[50, 250]` (`DefaultLargeThreshold`,
`MaxLargeThreshold`, `Math.Clamp`) ; absent ou d'un autre type : 50. Il ne ferme jamais la connexion (1 et 300
acceptés : observé, UR-083).

Puis, sous le verrou Gateway : abonnement si besoin, pompe, `TakeProjection()` (projection et
borne `B`), `projection.BotGuilds` filtrées par shard, et seulement alors le contrôle 8 : plus de
2 500 guildes du bot sur ce shard (`MaxGuildsPerShard`) ⇒ 4011. Ensuite : fin de la session
détachée que **le même provider** avait laissée (`FakeGatewaySession.Provider`, celui de la dernière
connexion qui l'a tenue) pour le même `(shard_id, num_shards)`, création de la
session (borne `B`, intents, shard, `large_threshold`), liaison, `READY` avec `s = 1`, puis, si
`EventIntents.Allows("GUILD_CREATE", intents)` (intent `GUILDS`), un `GUILD_CREATE` par guilde du
shard, dans l'ordre de création des guildes, `s` = 2, 3…, mis en forme pour la session
(`GuildDispatches.WriteGuildCreate(guilde, session.Shape)`, voir « `GUILD_CREATE` »).

`READY` (`ReadyPayload`) : `v` de la connexion (9 ou 10), `user` du bot, `guilds` = `[{id, unavailable: true}]` (guildes du
bot sur le shard, quel que soit l'intent ; forme observée le 2026-12-06, UR-002), `session_id`,
`resume_gateway_url` = `wss://{Hostname}`, `shard` seulement s'il a été envoyé, `application`
`{id, flags: 0}`. `properties` et `compress` sont lus sans effet ; `presence`, une fois contrôlée, aussi.

### Session

- `session_id` : `Number` en 32 chiffres hexadécimaux (`x32`), numéro d'ordre dans le fake : sans
  hasard, sans horloge, sans état partagé entre fakes (deux fakes donnent les mêmes).
- `s` part de 1 (`NextSequence`) et croît de 1 par dispatch, `RESUMED` compris. Les autres
  opcodes ont `s` et `t` nuls.
- Conservation : `Retain(frame)` pour tout dispatch traduit et pour les `GUILD_CREATE`
  initiaux, session détachée comprise, jusqu'à `End()` ; **`READY` n'est pas conservé**. Un `RESUME`
  depuis `seq` 1 rejoue donc les `GUILD_CREATE` initiaux (observé, UR-039 point 8). Pas
  d'expiration par le temps.
- `Shape` (`GatewaySessionShape.Of(intents, largeThreshold)`) : ce qui change le `d` que la session
  reçoit, et rien d'autre : les seuls intents gardés sont ceux de `ShapingIntents`
  (`GUILD_PRESENCES` pour `GUILD_CREATE`, `MESSAGE_CONTENT` pour les messages), pour que la pompe
  calcule un `d` par `GatewaySessionShape` distincte.

### `RESUME`

`FakeGatewayServer.Resume` pompe, cherche la session nommée (`FindResumedSession`), puis répond. Un `RESUME` ne ferme
jamais la connexion, et sa réponse ne dépend pas de ce que la connexion tenait :

| Cas | Réponse |
| --- | --- |
| `d` absent ou qui n'est pas un objet, jeton faux ou non chaîne, `seq` négatif, absent ou illisible, `session_id` absent ou inconnu, session terminée | op 9 `d: false` ; la connexion reste ouverte, sans session |
| session détachée | liaison, rejeu, `RESUMED` |
| session liée à **une autre connexion** | transfert : l'autre connexion est déliée, sans close ni frame, et marquée dépossédée ; puis liaison, rejeu, `RESUMED` |
| session de **cette connexion** | rejeu, `RESUMED`, liaison inchangée |

- **Connexion qui tenait déjà une autre session** : cette session est d'abord **détachée**, donc conservée et
  reprenable (extrapolé), que le `RESUME` soit accepté ou refusé. Après un refus, la connexion est sans session, comme
  après tout op 9 : l'`IDENTIFY` par lequel NetCord répond y est accepté, et termine la session détachée du même
  client et du même shard. NetCord n'envoie jamais de lui-même un `RESUME` sur une connexion liée ; s'il y est forcé
  (`SendMessageAsync`), son `SessionId` reste l'ancien, et `WaitForReadyAsync`, qui suit ce nom, dit le client non prêt :
  utiliser `FlushAsync`.
- **`seq`** (`TryGetSequence`) : un nombre positif ou nul, entier ou non, ou une chaîne de chiffres.
- **Rejeu** : dispatchs conservés de `s > seq` (`RetainedAfter`), avec leur `s` d'origine, puis `RESUMED`
  (`d: {}`, `s` suivant). `seq` n'est **pas** comparé au dernier `s` : au-delà, rien n'est rejoué.
- **Transfert** : `BindUnderLock` fait suivre `FakeGatewaySession.Provider`, pour que « une session vivante
  par client et par shard » vise le client qui tient la session. Un fait déjà committé mais pas encore lu est
  pompé avant le transfert : l'ancienne connexion le reçoit, la nouvelle le reçoit par le rejeu. Les deux
  clients NetCord nomment ensuite la même session : `WaitForReadyAsync` suit la session et réussit pour les deux
  (limite écrite dans ses remarques XML). Un close du client dépossédé, même 1000, ne touche plus la session.
- **Connexion dépossédée** : elle n'a plus de session, mais reste authentifiée. Op 1 ⇒ op 11 ; op 3, 4, 8, 31 et 43
  sont acceptés **sans effet**, sans 4003 ni réponse (`ProcessSessionCommand` sans session) : ni état vocal, ni
  `GUILD_MEMBERS_CHUNK`. Un `d` mal formé d'un op 3, 4 ou 8 ferme en 4001, comme sur une connexion liée. `IDENTIFY` et
  `RESUME` sont acceptés, donc reprise possible de la session. La barrière ne la compte pas
  comme une poignée de main en cours : son client ne sait rien du transfert. La marque tombe
  au premier `IDENTIFY` ou `RESUME` reçu sur elle ; s'il est refusé par un op 9, les commandes ferment de nouveau en
  4003. L'op 9 `d: false` qu'une telle connexion a reçu de Discord sans rien demander (après 38 s le 2026-12-06 ; après
  37 s, puis 6 s et 15 s à la seconde dépossession le 2026-12-27 ; cause inconnue) n'est pas imité.

### Autres messages

- `HEARTBEAT` (op 1), à tout moment : op 11 aussitôt, `d` sans effet.
- Op 3, 4, 8, 31 ou 43 : close 4003 sur une connexion sans session, sauf une connexion dépossédée (« `RESUME` »). Avec une session : « Commandes du client
  identifié » pour 3, 4 et 8 ; 31 et 43 (hors périmètre) sont ignorés, quel que soit leur `d`.
- Tout autre opcode, y compris ceux réservés au serveur (0, 7, 9, 10, 11) : 4001.
- Après un op 9, la connexion n'a pas de session : l'`IDENTIFY` que NetCord y renvoie est accepté.

### Commandes du client identifié (op 3, 4, 8)

`FakeGatewayServer.ProcessSessionCommand`, sous `Gate`. Deux règles communes (hypothèses, UR-144) :

- **`d` mal formé** (type, champ requis absent) : close 4001, comme pour la `presence` d'`IDENTIFY` ; la session reste
  reprenable. C'est, avec un opcode inconnu, la seule cause de 4001 du protocole.
  Un champ `null` vaut un champ absent, parce que NetCord écrit tous les champs d'un op 8 ; un
  snowflake est une chaîne ou un nombre.
- **Demande bien formée mais impossible** : ignorée, connexion ouverte. Rien, dans le protocole, ne répond par
  une erreur. Un bot qui attend la réponse attend donc, comme en production.

Aucune limite de débit n'est simulée, ni les 120 envois par minute ni celle de l'op 8 (une liste entière par
guilde et par 30 s, `RATE_LIMITED`) : M6-02.

**Op 8** (`SendGuildMembers`). Pompe d'abord : ce qui est committé avant la demande précède la réponse. Puis :

| Demande | Réponse |
| --- | --- |
| guilde d'un autre shard, inconnue ou sans le bot | aucune |
| `query` vide (`IsMemberList`), sans `GUILD_MEMBERS` | aucune, quel que soit `limit` |
| `query` vide | `RequestGuildMembers` : tous les membres, ou `limit` s'il n'est pas nul |
| `query` non vide | `RequestGuildMembers` (nom ou pseudo, sans casse), 100 au plus (`MaxFilteredMembers`) ; `limit` 0 vaut 100 |
| `user_ids` (l'emporte sur `query`) | `FindGuildMembers` pour les 100 premiers IDs distincts ; les non-membres dans `not_found` |

Les deux lectures rendent un `MembersById` : membres et présences pris sous un seul verrou de l'état
([`state.md`](state.md), « Op 8, une lecture atomique »). `MemberDispatches.ChunksOf` écrit des morceaux de 1 000
(`MaxMembersPerChunk`), par ID croissant, et un morceau vide sans correspondance. `presences` est omis, sauf s'il est
demandé **et** que la session a `GUILD_PRESENCES` : chaque morceau porte alors celles de **ses** membres non hors ligne
(`PresenceDispatches.PartialOf`, par ID croissant), `[]` si aucun ne l'est (hypothèse, UR-150). `nonce` est omis au-delà
de 32 octets UTF-8 ou s'il n'est pas une chaîne. Les morceaux ne passent pas par la pompe : `DispatchUnderLock` les numérote, les conserve et les met en
file pour cette seule session ; `RESUME` les rejoue et `FlushAsync` les attend comme toute frame.

**Op 4** (`UpdateVoiceState`). `channel_id` doit être présent, même nul ; `self_mute` et `self_deaf` absents valent
`false` (NetCord les omet). `FakeDiscordState.SetVoiceState` ([`state.md`](state.md), « États vocaux ») reçoit
l'ID de la session comme `session_id` ; son refus est ignoré, et la pompe dispatche aussitôt le fait.

- **Fin avec la session.** Toute fin de session passe par `EndSessionUnderLock` (close 1000 ou 1001 du client,
  code qui termine la session, op 9 `false`, session périmée remplacée), qui appelle
  `EndVoiceStatesOfSession` ; une session détachée garde son état vocal. La fermeture du fake ne publie rien.
  Une session périmée est terminée après la projection de la nouvelle : celle-ci voit l'état vocal dans son
  `GUILD_CREATE`, puis un départ.
- **Un tiers** entre en vocal par le seed (`SeededVoiceChannel.Join`, `Leave`, `SeededGuild.SetMemberMute`,
  `SetMemberDeaf` ; [`state.md`](state.md), « Tiers en vocal par le seed »). Rien ne lui est propre dans `Gateway/` : ses
  faits passent par la pompe, `VoiceDispatches` et `GuildDispatches.MembersFor` comme ceux du bot. Son `session_id`
  (`VoiceStateEntity.SeedSessionId`) n'est celui d'aucune session du fake : aucune fin de session, session périmée
  remplacée comprise, ne termine son état vocal.
- **Le bot déplacé ou déconnecté par le seed** reçoit ces `VOICE_STATE_UPDATE` avec le `session_id` de la session qui l'a
  fait entrer (hypothèse, UR-152) ; cette session continue, et peut renvoyer un op 4.
- **Pas de serveur vocal** (`docs/vision.md`) : le fake n'envoie jamais `VOICE_SERVER_UPDATE` de lui-même.
  `GatewayClient.JoinVoiceChannelAsync` de NetCord attend cet event après `VOICE_STATE_UPDATE` : il lève
  `TimeoutException` au bout de son `timeout` (5 s **réelles** par défaut), le bot restant dans le salon. Un test lui
  passe un `timeProvider` virtuel, appelle `UpdateVoiceStateAsync`, ou envoie l'event par `Dispatch` après l'appel :
  NetCord rend alors un `VoiceClient`, qui n'a aucun serveur où se connecter.

**Op 3.** Contrôle de forme seulement (`status` parmi `online`, `dnd`, `idle`, `invisible`, `offline`). Rien n'est
gardé ni dispatché : le bot n'est pas averti de sa propre présence, et toutes les sessions du fake sont les
siennes. La frame est dans le journal. La présence d'un tiers vient du seed (« Présences », plus bas).

## Close codes

`FakeGatewayServer.CloseUnderLock` met le close en file (libellé de `GatewayCloseCodes.Describe`),
l'ajoute à la liste des closes envoyés (diagnostics de `WaitForReadyAsync`), puis applique
`GatewayCloseCodes.FateOf` à la session liée : terminée pour 4004, 4005, 4007, 4009 et 4010 à 4014,
détachée pour tout autre code. Après 4005, NetCord se reconnecte, son `RESUME` reçoit op 9 et il
s'identifie de nouveau. Produits par le protocole : 4001, 4002, 4003, 4004, 4005, 4010, 4011, 4012,
4013, 4014. 4000, 4007, 4008 et 4009 ne viennent que de `Disconnect` (« Commandes de test ») ; 4008
automatique : M6-02.

## Commandes de test

`FakeDiscordGateway.Disconnect(closeCode, client)`, `RequestReconnect(client)` et
`InvalidateSession(resumable, client)` (ADR 0009, § 8) délèguent à `FakeGatewayServer`, dont
`ForEachTargetedSession` fait, sous `Gate` : `ObjectDisposedException` si le fake est fermé, pompe (ce que le test
a committé avant la commande est dispatché avant elle), relance de la panne de pompe, choix des sessions, action.
Elles rendent la main sans attendre le client ; `FlushAsync` reste la seule barrière. Synchrones, elles peuvent
être appelées depuis un handler.

| Commande | Frame | Session et connexion | Réaction de NetCord (`GatewayClient`, `WebSocketClient`) |
| --- | --- | --- | --- |
| `Disconnect` | close, après les frames non lues | `CloseUnderLock` : connexion déliée aussitôt, session détachée ou terminée selon `FateOf` | event `Disconnect` ; voir le tableau des codes |
| `RequestReconnect` | op 7, `d: null` | liée jusqu'à ce que le client coupe, puis détachée | `AbortAndResumeAsync` : `Abort` sans close, event `Close` (pas `Disconnect`), connexion neuve, `RESUME`, event `Resume` |
| `InvalidateSession` | op 9, `d` = `resumable` | connexion ouverte, sans session (« poignée de main en cours » pour la barrière) ; session détachée si `resumable`, sinon terminée | `IDENTIFY` sur la même connexion, sans lire `d` : session neuve dans les deux cas |

| Codes passés à `Disconnect` | Session | NetCord |
| --- | --- | --- |
| 4000 à 4003, 4008, et tout code non documenté par Discord (1000, 1001… : hypothèse, UR-136) | détachée | se reconnecte, `RESUME` ⇒ rejeu, `RESUMED` |
| 4005, 4007, 4009 | terminée | se reconnecte, `RESUME` ⇒ op 9 ⇒ `IDENTIFY` sur cette connexion : session neuve |
| 4004, 4010 à 4014 | terminée | ne se reconnecte pas (`DisconnectEventArgs.Reconnect` faux), `Status` `Disconnected` ; `StartAsync` peut le relancer |

- **Code.** De 1000 à 4999, sinon `ArgumentOutOfRangeException`. L'énumération ne nomme que les codes de Discord ;
  un autre s'écrit par conversion et part sans libellé.
- **Cible.** `client` nul : toutes les sessions prêtes (`IsReady`). Sinon `EnsureOwned` (instance du jeton,
  `ArgumentException`), puis la session prête nommée par `client.SessionId`. Un shard d'un `ShardedGatewayClient` est
  un `GatewayClient` qui porte ce même jeton : `sharded[1]` vise ce shard seul ; il n'y a pas de surcharge pour le client
  shardé, `client` nul couvrant tous ses shards. La session, et non la connexion, désigne la cible : après un
  transfert par `RESUME`, une commande sur le premier client agit sur la connexion qui a repris la session, et la
  connexion dépossédée n'est jamais visée, même avec `client` nul.
- **Aucune cible** : `InvalidOperationException`, « No gateway client is ready. Connect a client with… » ou « The
  gateway client has no ready session (status …, session …)… ». Deux commandes sans `FlushAsync` entre elles : la
  seconde peut ne trouver aucune session prête, puisque la première l'a détachée ou terminée.
- **Course avec un envoi du client.** Avant la lecture du close, un message est ignoré (« Close en cours »). Après un
  op 9 et avant l'`IDENTIFY`, un op 3, 4 ou 8 ferme en 4003 (« or this session has been invalidated »,
  `opcodes-and-status-codes.mdx`).
- **Events manqués.** Ceux committés entre un `Disconnect` qui garde la session (ou un op 7) et la reprise sont
  rejoués une fois. Après un op 9 ou un code qui termine la session, rien n'est rejoué : l'état d'arrivée est
  dans les `GUILD_CREATE` de la session neuve.
- **`Dispatch`**, quatrième commande, n'envoie ni close ni opcode de contrôle : section suivante.
- **Sans commande**, une coupure du côté du client s'écrit avec NetCord seul : `client.CloseAsync` avec un code
  autre que 1000 et 1001, un message seedé, puis `client.ResumeAsync(sessionId, sequence)`.
- **Non imité.** Discord peut fermer la connexion quelques secondes après un op 7, et l'envoyer avant `HELLO`
  (`gateway-events.mdx`, « Reconnect ») : le fake n'a pas de minuteur et ne vise que des sessions prêtes.

### `Dispatch` : un event qui ne vient pas de l'état

`FakeDiscordGateway.Dispatch(eventName, dataJson, guildId)` contrôle ses arguments, puis
`FakeGatewayServer.Dispatch(eventName, data, guildId)` fait, sous `Gate`, le même préambule que les autres commandes
(`PrepareCommandUnderLock` : fake fermé, pompe, panne de pompe) et appelle `DispatchUnderLock` pour chaque session visée. Ce
n'est pas un fait : rien n'est committé, `Translate` et `ProcessFactUnderLock` ne sont pas appelés.

| Sujet | Règle |
| --- | --- |
| Sessions visées | toutes les sessions **vivantes** du shard, **détachées comprises**, comme un fait : la frame est numérotée, conservée, rejouée par `RESUME` (UR-154). Après un `Disconnect` qui garde la session, sans `FlushAsync`, l'event est reçu une seule fois, en direct ou par rejeu, selon que NetCord a déjà repris ou non. Forme déterministe du rejeu : `client.CloseAsync` avec le code 4000, `Dispatch`, `client.ResumeAsync(sessionId, sequence)` |
| Session invalidée ou terminée par une commande | `FlushAsync` d'abord. Tant que NetCord ne s'est pas identifié de nouveau : après `InvalidateSession(resumable: true)`, l'event est conservé par une session que NetCord ne reprendra pas, donc perdu ; après `InvalidateSession()` ou un `Disconnect` en 4005, 4007 ou 4009, l'appel lève (aucune session vivante). Ensuite, il atteint la session neuve |
| Shard | `OwnsGuild(guildId)` ; sans `guildId`, shard 0 |
| Intents | `EventIntents.Allows(eventName, inGuild: guildId is not null, …)`, d'après le nom seul ; un nom absent de la table (inconnu, autre casse) passe partout. Une session filtrée ne reçoit rien, sans erreur ni numéro |
| Adhésion, `MESSAGE_CONTENT` | non appliqués |
| `dataJson` | écrit tel quel dans la frame (octets UTF-8 du texte reçu, espaces compris). `guild_id` n'y est ni lu ni ajouté |
| Ordre | après les faits committés avant l'appel (pompés d'abord), avant ceux qui le suivent |
| Barrière | aucune ; `FlushAsync` attend la frame comme une autre. Plusieurs `Dispatch` peuvent se suivre sans `FlushAsync` |
| Session identifiée après l'appel | ne reçoit rien : l'event n'est dans aucune projection |
| Journal | une entrée `ToClient` ordinaire, rien ne la distingue ; un `token` du payload (`VOICE_SERVER_UPDATE`) est en clair dans le journal interne, masqué dans la projection publique, remis intact au client |

Refus, dans cet ordre, sans rien envoyer ni numéroter. Ceux de `READY`, de `RESUMED`, d'un `d` non objet et de plus de
63 niveaux s'ajoutent au texte de l'ADR 0009 (UR-154) :

| Cas | Exception |
| --- | --- |
| `eventName` ou `dataJson` nul | `ArgumentNullException` |
| `eventName` vide ou blanc ; `READY` ou `RESUMED`, dont NetCord tire son `SessionId` et son état | `ArgumentException` (`eventName`) |
| `dataJson` : JSON invalide (commentaire et virgule finale compris), surrogate isolé, plus de 63 niveaux (`MaxDataDepth` : l'enveloppe en ajoute un, et NetCord en lit 64), ou autre chose qu'un objet (le `d` de tout event documenté en est un) | `ArgumentException` (`dataJson`) |
| fake fermé | `ObjectDisposedException` |
| panne de pompe | `InvalidOperationException`, cause en exception interne |
| aucune session vivante | `InvalidOperationException`, « No gateway client has a session to receive the event {nom}. Connect a client with… » |
| sessions vivantes, aucune sur ce shard | `InvalidOperationException`, « No gateway client covers the shard of the guild {id}, for the event {nom}: the connected shards are 1 of 2. … » (ou « …covers shard 0, which receives the events without guild… ») |

Limites :

- NetCord met son cache à jour d'après l'event, l'état du fake non : après un `Dispatch` d'un event que l'état modélise,
  le REST et le cache divergent. Rien ne l'interdit, les XML docs le disent.
- Un `d` que NetCord ne sait pas lire échoue dans son traitement : erreur dans le logger du client, aucun handler appelé,
  session toujours prête. Un event sans mise en cache (`GUILD_INTEGRATIONS_UPDATE`) n'est lu que si un handler y est abonné : sans
  lui, rien n'est écrit non plus. Un event mis en cache (`PRESENCE_UPDATE`) est toujours lu.
- « D'après le nom seul » : `ConcernsCurrentUser` n'est jamais posé. `THREAD_MEMBERS_UPDATE` et `GUILD_MEMBER_UPDATE`
  exigent donc `GUILD_MEMBERS` même s'ils portent sur le bot, que Discord en dispense (« Caveats »).
- `MaxFactsPerFlush` compte des faits : un handler qui redispatche sans fin son propre event ne l'atteint pas, seul le
  jeton de `FlushAsync` l'arrête.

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
des continuations asynchrones. Le journal des frames a son propre verrou feuille, pris en dernier.

### Abonnement et pompe

- `EnsureSubscribedUnderLock` : au premier `IDENTIFY`, `SubscribeGateway()` ; l'ensemble des
  guildes du bot (`_botGuilds`) est initialisé depuis `Initial.Members`, puis la tâche de fond
  `PumpLoopAsync` lit le canal (`WaitToReadAsync`). Sans abonnement, rien ne s'accumule.
- `PumpUnderLock` lit tous les faits disponibles dans l'ordre. Appelants, jamais deux à la fois
  (ils prennent `Gate`) : la tâche de fond, `IDENTIFY` et `RESUME` avant de toucher une session,
  un op 8 avant sa réponse et un op 4 après son effet, `FlushAsync`, `EnsureInteractionReceiver` et les
  commandes de test avant d'agir.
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
2. **Traduction** : `GatewayDispatches.Translate(fait, botId)` (fait → dispatchs), passée au
   constructeur de `FakeGatewayServer` avec l'ID du bot ; le paramètre `translate` reste le seam des
   tests de panne.
3. **Par dispatch et par session** : un dispatch sans guilde passe, comme un dispatch
   `IgnoresMembership` (`INTERACTION_CREATE` seul : adressé à l'application, sa guilde ne sert qu'au
   shard) ; tout autre dispatch de guilde passe si
   la guilde est celle du fait (membre avant **ou** après), sinon si `_botGuilds` la contient ;
   puis, par session, sauter une session terminée, un fait de numéro `≤ Bound` (déjà dans la
   projection), un autre shard (`OwnsGuild`) et une session sans l'intent de l'event
   (`EventIntents.Allows(dispatch, intents)`) ; enfin le `d` de la session
   (`DataFor(session.Shape)`, calculé une fois par `GatewaySessionShape` distincte et par dispatch),
   `NextSequence`, `Retain`, écriture sur la connexion si la session est liée.

La frame conservée est celle de la session : un `RESUME` rejoue la forme que ses intents lui donnaient.

Les faits d'un salon privé **sans le bot** (DM entre deux utilisateurs, group DM sans lui ; amendement 14B de
l'ADR 0014) n'arrivent pas jusqu'ici : `FakeDiscordState.Publish` les numérote sans les mettre en file
(`IsBotAbsentChannelFactUnderLock`), sauf `InteractionCreated` et les faits d'un message éphémère. La règle « un
dispatch sans guilde passe » reste donc entière, et `Gateway/` n'a aucun cas propre. La pompe voit des numéros de fait
croissants, pas forcément consécutifs. Liste des faits écartés : [`state.md`](state.md), « Salon privé sans le bot ».

De même pour ce que le bot n'a pas le droit de voir (ADR 0019, § 7) : l'état ne met en file ni le contenu d'un salon de
guilde non vu, ni un ban ou une invitation dont le bot n'a pas la permission, et le fait d'un salon non vu porte déjà le
salon **masqué**, dans `GUILD_CREATE` comme dans `CHANNEL_*`. La traduction l'écrit comme un autre ; NetCord en fait un
`ObfuscatedGuildChannel` dans son cache. Un `CHANNEL_UPDATE` de plus part quand la vue d'un salon se perd ou revient, après
les dispatchs du geste qui en est la cause ; au retour, un `THREAD_LIST_SYNC` le suit. Règles : [`state.md`](state.md), « Ce que la Gateway dit au bot ».

### Intents (`EventIntents`)

`RequiredFor(nom, inGuild, concernsCurrentUser)` : `inGuild` est vrai quand le dispatch a une guilde ;
`concernsCurrentUser` reprend `GatewayDispatch.ConcernsCurrentUser`, que la traduction met à vrai pour un
dispatch sur le bot lui-même (`GUILD_MEMBER_UPDATE`, `THREAD_MEMBERS_UPDATE`). Un dispatch sans guilde (DM, group DM,
message éphémère, `USER_UPDATE`) prend l'intent de DM ; une session reçoit l'event si elle a **l'un** des
intents rendus. La pompe appelle `Allows(dispatch, intents)` ; la commande `Dispatch`, `Allows(nom, inGuild, intents)`.

| Event | Avec guilde | Sans guilde |
| --- | --- | --- |
| `GUILD_CREATE`, `GUILD_UPDATE`, `GUILD_DELETE`, `GUILD_ROLE_*` | `GUILDS` | (toujours de guilde) |
| `THREAD_CREATE`, `_UPDATE`, `_DELETE`, `THREAD_MEMBER_UPDATE`, `THREAD_LIST_SYNC` | `GUILDS` | (toujours de guilde) |
| `STAGE_INSTANCE_*` | `GUILDS` | (toujours de guilde) |
| `VOICE_CHANNEL_STATUS_UPDATE` †, `VOICE_CHANNEL_START_TIME_UPDATE` † | `GUILDS` | (toujours de guilde) |
| `THREAD_MEMBERS_UPDATE` | `GUILD_MEMBERS` ; `GUILDS` **ou** `GUILD_MEMBERS` si le bot lui-même est ajouté ou retiré (« Caveats ») | (toujours de guilde) |
| `GUILD_MEMBER_ADD`, `GUILD_MEMBER_REMOVE` | `GUILD_MEMBERS` (privilégié) | (toujours de guilde) |
| `GUILD_MEMBER_UPDATE` | `GUILD_MEMBERS` ; **aucun** pour le bot lui-même (`gateway.mdx`, « Caveats ») | (toujours de guilde) |
| `GUILD_BAN_ADD`, `GUILD_BAN_REMOVE`, `GUILD_AUDIT_LOG_ENTRY_CREATE` | `GUILD_MODERATION` | (toujours de guilde) |
| `GUILD_EMOJIS_UPDATE`, `GUILD_STICKERS_UPDATE`, `GUILD_SOUNDBOARD_*` † | `GUILD_EXPRESSIONS` (`GatewayIntents.GuildEmojisAndStickers`) | (toujours de guilde) |
| `GUILD_INTEGRATIONS_UPDATE`, `INTEGRATION_*` † | `GUILD_INTEGRATIONS` | (toujours de guilde) |
| `WEBHOOKS_UPDATE` | `GUILD_WEBHOOKS` | (toujours de guilde) |
| `INVITE_CREATE`, `INVITE_DELETE` | `GUILD_INVITES` | `GUILD_INVITES` (seul intent listé ; jamais émis : le fake n'a que des invitations de guilde) |
| `VOICE_STATE_UPDATE`, `VOICE_CHANNEL_EFFECT_SEND` † | `GUILD_VOICE_STATES` | (toujours de guilde) |
| `PRESENCE_UPDATE` | `GUILD_PRESENCES` (privilégié) | (toujours de guilde) |
| `GUILD_SCHEDULED_EVENT_*` (utilisateurs compris) | `GUILD_SCHEDULED_EVENTS` | (toujours de guilde) |
| `AUTO_MODERATION_RULE_*` | `AUTO_MODERATION_CONFIGURATION` | (toujours de guilde) |
| `AUTO_MODERATION_ACTION_EXECUTION` | `AUTO_MODERATION_EXECUTION` | (toujours de guilde) |
| `CHANNEL_CREATE`, `CHANNEL_UPDATE`, `CHANNEL_DELETE` | `GUILDS` | `GUILDS` (group DM, UR-022) |
| `CHANNEL_PINS_UPDATE` | `GUILDS` | `DIRECT_MESSAGES` |
| `MESSAGE_CREATE`, `MESSAGE_UPDATE`, `MESSAGE_DELETE` | `GUILD_MESSAGES` | `DIRECT_MESSAGES` |
| `MESSAGE_DELETE_BULK` | `GUILD_MESSAGES` | `GUILD_MESSAGES` (jamais émis : la suppression en lot est refusée en DM) |
| `MESSAGE_REACTION_ADD`, `_REMOVE`, `_REMOVE_ALL`, `_REMOVE_EMOJI` | `GUILD_MESSAGE_REACTIONS` | `DIRECT_MESSAGE_REACTIONS` |
| `TYPING_START` | `GUILD_MESSAGE_TYPING` | `DIRECT_MESSAGE_TYPING` |
| `MESSAGE_POLL_VOTE_ADD`, `_REMOVE` | `GUILD_MESSAGE_POLLS` | `DIRECT_MESSAGE_POLLS` |
| `USER_UPDATE`, `APPLICATION_COMMAND_PERMISSIONS_UPDATE`, `INTERACTION_CREATE` et tout event absent | aucun | aucun |

† : event (ou, sur une ligne mixte, le dernier nommé) que le fake ne produit pas encore ; la table le
connaît déjà. Source : `gateway.mdx`, « List of Intents » (63 events, comparés à la table par
`EventIntentsTests`) et « Caveats ». Un intent privilégié non activé
(`FakeDiscordOptions.PrivilegedIntents`) ferme l'`IDENTIFY` qui le demande en 4014 : une telle session
n'existe pas, le filtre n'a rien à en savoir. `MESSAGE_CONTENT` n'est dans la table pour aucun event : il
change le `d` (« `MESSAGE_CONTENT` », plus bas).

### Traduction

`GatewayDispatches.Translate(fait, botId)`, fonction pure du fait et de l'ID du bot (fixe pour la vie du
fake ; il distingue les faits d'adhésion du bot lui-même) : elle ne relit jamais l'état. Ce que le payload
nomme sans que le fait le porte (utilisateurs mentionnés, destinataires d'un group DM, utilisateur du
`member` d'une réaction ou d'une saisie, rôles d'une guilde modifiée) est joint au fait par l'état quand il
le met en file (`WithGatewayContextUnderLock`, [`state.md`](state.md), « Contexte Gateway d'un fait »).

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
| `PollVoteAdded`, `PollVoteRemoved` | `MESSAGE_POLL_VOTE_ADD`, `MESSAGE_POLL_VOTE_REMOVE` (« Sondages ») |
| `ThreadCreated`, `ThreadUpdated`, `ThreadDeleted`, `ThreadMembersUpdated` | `THREAD_CREATE`, `THREAD_UPDATE`, `THREAD_DELETE`, `THREAD_MEMBERS_UPDATE`, parfois deux (« Fils ») ; aucun pour un fil que le bot ne voit pas, sauf son propre retrait (« Fils non vus ») |
| `UserUpdated` | `USER_UPDATE` (sans guilde) |
| `GuildUpdated` | `GUILD_UPDATE` (la guilde) |
| `MemberRemoved` du bot | `GUILD_DELETE` **puis** `GUILD_MEMBER_REMOVE` du bot (la guilde ; voir « Départ du bot ») |
| `MemberAdded` du bot | aucun (`GUILD_CREATE` vient de `BotJoinedGuild` ; pas de `GUILD_MEMBER_ADD`, hypothèse UR-002) |
| `MemberAdded` d'un tiers, `MemberUpdated`, `MemberRemoved` d'un tiers | `GUILD_MEMBER_ADD`, `_UPDATE` (`ConcernsCurrentUser` pour le bot), `_REMOVE` |
| `VoiceStateUpdated` | `VOICE_STATE_UPDATE` (la guilde), celui du bot compris |
| `PresenceUpdated` | `PRESENCE_UPDATE` (la guilde) ; un fait, donc un dispatch, par guilde de l'utilisateur |
| `RoleCreated`, `RoleUpdated`, `RoleDeleted` | `GUILD_ROLE_CREATE`, `_UPDATE`, `_DELETE` |
| `BanAdded`, `BanRemoved` | `GUILD_BAN_ADD`, `GUILD_BAN_REMOVE` |
| `BanUpdated` (re-ban) | aucun (hypothèse, UR-027) |
| `CommandPermissionsUpdated` | `APPLICATION_COMMAND_PERMISSIONS_UPDATE` (la guilde des permissions) |
| `ApplicationCommandCreated`, `_Updated`, `_Deleted` | aucun (Discord n'envoie plus d'`APPLICATION_COMMAND_*`) |
| `InteractionCreated` de voie `Gateway` | `INTERACTION_CREATE` (la guilde de l'interaction, `IgnoresMembership` ; sans guilde en DM et group DM) |
| `InteractionCreated` de voie `Direct` ou `Http` | aucun |
| `InviteCreated`, `InviteDeleted` | `INVITE_CREATE`, `INVITE_DELETE` (la guilde) |
| `GuildEmojisUpdated`, `GuildStickersUpdated` | `GUILD_EMOJIS_UPDATE`, `GUILD_STICKERS_UPDATE` (la guilde) |
| `ApplicationEmojisUpdated` | aucun (Discord n'a pas d'event) |
| `WebhooksUpdated` | `WEBHOOKS_UPDATE` (la guilde) ; un par fait, donc deux pour un déplacement |
| `ScheduledEventCreated`, `ScheduledEventUpdated`, `ScheduledEventDeleted` | `GUILD_SCHEDULED_EVENT_CREATE`, `_UPDATE`, `_DELETE` (la guilde) |
| `ScheduledEventUserAdded`, `ScheduledEventUserRemoved` | `GUILD_SCHEDULED_EVENT_USER_ADD`, `_USER_REMOVE` (la guilde) |
| `StageInstanceCreated`, `StageInstanceUpdated`, `StageInstanceDeleted` | `STAGE_INSTANCE_CREATE`, `_UPDATE`, `_DELETE` (la guilde) |
| `AutoModerationRuleCreated`, `AutoModerationRuleUpdated`, `AutoModerationRuleDeleted` | `AUTO_MODERATION_RULE_CREATE`, `_UPDATE`, `_DELETE` (la guilde) |
| `AutoModerationActionExecuted` | `AUTO_MODERATION_ACTION_EXECUTION` (la guilde) ; un par action exécutée |
| `AuditLogEntryCreated` | `GUILD_AUDIT_LOG_ENTRY_CREATE` (la guilde de l'entrée) ; après les dispatchs du geste (« Journal d'audit ») |
| tout autre fait (`BotIdentityCreated`, `UserCreated`, `GuildCreated` sans le bot, `ApplicationInstalled`…) | aucun |

`GatewayDispatch.Shaped(nom, guilde, shape)` crée un dispatch dont le `d` dépend de la session : une
fonction pure du fait et de `GatewaySessionShape`, appelée sous `Gate` : `GUILD_CREATE`, un message dont
`MESSAGE_CONTENT` protège quelque chose, `AUTO_MODERATION_ACTION_EXECUTION`, et le `THREAD_MEMBERS_UPDATE` qui ajoute ou
retire le bot. Sans `Shape`, `Data` est commun à toutes les sessions (tous les
autres dispatchs).

### Salons (`ChannelDispatches`)

- `CHANNEL_*` d'un salon de guilde : le DTO de la famille du salon (`GuildWire.ToChannelUnion`, celui de
  `GET /channels/{channel_id}` et des `channels` de `GUILD_CREATE`), avec `guild_id`. `CHANNEL_DELETE` porte le
  salon tel qu'il était, sans `MESSAGE_DELETE` ni `MESSAGE_DELETE_BULK` pour ses messages (observé, UR-008). La
  suppression d'une catégorie publie d'abord un `CHANNEL_UPDATE` par enfant (`parent_id: null`, position inchangée),
  puis le `CHANNEL_DELETE` de la catégorie, dans l'ordre des faits (observé, UR-008). Tout
  `PATCH /channels/{channel_id}` accepté d'un salon de guilde produit un `CHANNEL_UPDATE`, avec ou sans changement
  (observé, UR-010) ; un group DM, seulement si son nom ou son icône change. Quand ce `PATCH`
  déplace le salon dans une catégorie, le `CHANNEL_UPDATE` de la catégorie, inchangée, suit celui du salon (observé,
  UR-009 ; autres cas : UR-178). Sans date de pin, l'objet salon (group DM
  compris) **omet** `last_pin_timestamp`, même si le salon a déjà eu des pins, au contraire de `CHANNEL_PINS_UPDATE`
  et de `GUILD_CREATE` (UR-142 ; « `GUILD_CREATE` »). Une catégorie n'a pas de `nsfw` (`CategoryChannelResponse`),
  extrapolé de la réponse d'un `PATCH` (UR-010).
- `CHANNEL_*` d'un group DM : `PrivateGroupChannelResponse` (`UserWire.ToGroupDmChannel`, l'objet de
  `GET /channels/{channel_id}`) avec `recipients` (le bot n'y figure pas), sans `guild_id`. NetCord le lit comme
  un `UnknownGuildChannel` de guilde 0, sans cache.
- `CHANNEL_PINS_UPDATE` : `guild_id` (absent en DM), `channel_id`, `last_pin_timestamp` **toujours écrit**,
  `null` quand aucun pin ne reste, au format `yyyy-MM-ddTHH:mm:ss.ffffff+00:00` (six décimales, observé le
  2026-12-06, UR-017). Les autres horodatages des dispatchs gardent le format `O` des réponses REST.
- `TYPING_START` : `channel_id`, `guild_id` (absent en DM), `user_id`, `timestamp` en secondes Unix (entier),
  `member` complet (avec `user`) en guilde quand l'utilisateur est membre. Une saisie dans une catégorie n'en produit
  aucun : l'état ne publie pas de `TypingStarted` (UR-141, [`state.md`](state.md)) ; un forum ou un media, si.

### Messages (`MessageDispatches`)

- `MESSAGE_CREATE` et `MESSAGE_UPDATE` : l'objet message de `GET /channels/{channel_id}/messages/{message_id}`
  (`MessageWire.ToResponse`, recopié par `DispatchJson.CopyProperties`), puis les champs en plus
  (`gateway-events.mdx`, « Message Create Extra Fields ») : `guild_id` ; `member` de l'auteur, **partiel** (le
  membre des routes REST sans `user`, `MemberWire.ToPartialMember`) ; `mentions` réécrit, chaque utilisateur avec son `member` partiel s'il est
  membre de la guilde. Un message de webhook, entrant ou de type 2 (copie d'un message publié), n'a pas de `member`
  (docs : « Missing for […] messages from webhooks ») : son auteur, synthétique, n'est membre d'aucune guilde
  ([`state.md`](state.md), « Webhooks »).
  `MESSAGE_UPDATE` est le message complet (observé, UR-017) avec `tts` toujours faux (docs).
  `channel_type` (facultatif) n'est pas écrit : NetCord ne le lit pas.
- **Éphémère** (drapeau 64 sur le message, ou `MessageDeleted.IsEphemeral`) : dispatch sans guilde (ni
  `guild_id`, ni `member`, ni `member` des mentions), donc shard 0, et intent `DIRECT_MESSAGES` (avertissement
  de `gateway-events.mdx`, « Messages » ; amendement 07B § 2 de l'ADR 0007 ; UR-044). Seul le bot les reçoit :
  le fake n'a pas d'autre session. Documenté pour la création et la modification ; `MESSAGE_DELETE` d'un
  éphémère et le shard 0 sont des hypothèses, à confirmer (UR-044).
- `MESSAGE_DELETE` : `id`, `channel_id`, `guild_id` (absent en DM et pour un éphémère). `MESSAGE_DELETE_BULK` :
  `ids` (ordre de la requête, ceux réellement supprimés : ni ID inconnu, ni message système non supprimable, conservé
  par `bulk-delete`, UR-023), `channel_id`, `guild_id`. La purge d'un ban produit les mêmes events (un
  `MessageDeleted` ou un `MessagesBulkDeleted` par salon).
- Pin et dépin publient `MessageEdited` (⇒ `MESSAGE_UPDATE` avec `pinned`) et `ChannelPinsUpdated` ; un pin publie
  aussi le message système (type 6, `MESSAGE_CREATE`), en dernier. Les dispatchs suivent l'ordre des faits :
  `MESSAGE_UPDATE` d'abord, sauf au dépin d'un message épinglé, où `CHANNEL_PINS_UPDATE` passe avant. **Discord n'a pas
  d'ordre stable** entre les deux (UR-017) ; celui du fake, observé dans chaque cas, est gardé pour rester
  déterministe, sans qu'un bot doive en dépendre. Seul le `MESSAGE_CREATE` vient toujours après. Le dépin d'un message
  non épinglé publie aussi les deux, avec la date recalculée sur les pins restants. La suppression d'un message
  épinglé ne donne que `MESSAGE_DELETE`, et le salon garde la date du pin (UR-143).
  `Rest/Pins/PinDispatchTests.cs` fige ces suites sur une connexion brute.

#### `MESSAGE_CONTENT`

`MessageContentAccess` (`State/MessageContentAccess.cs`) porte la règle, fonction pure du `MessageSnapshot` et
de l'ID du bot, hors de la Gateway, que les réponses REST appliquent aussi, d'après l'application
(`FakeDiscordState.AsReadByApplication`, [`state.md`](state.md)).
`WithoutIntent(message, botId)` rend le message tel que le voit une app sans l'intent, ou **la même instance**
s'il est lisible en entier : `MessageDispatches.Of` écrit alors un `d` commun, et sinon un dispatch
`Shaped` qui choisit entre les deux d'après l'intent de la session.

- **Champs cachés** : `content` à `""`, `embeds`, `attachments` et `components` à `[]`, `poll` omis
  (`message.mdx`, « Message Object », note 2 ; le guide `you-might-not-need-a-privileged-intent.mdx` range `poll`
  parmi les valeurs vides, la page de la ressource, plus précise, l'emporte). Tout le reste passe : auteur,
  `member`, mentions, drapeaux, références, réactions, champs d'interaction.
- **Lisible sans l'intent** (`CanRead`) : message sans guilde (DM ; group DM par hypothèse, UR-128), message du
  bot (donc ses réponses d'interaction, éphémères compris : la règle lit le message, pas la guilde du dispatch),
  message d'un webhook entrant que l'application possède (`MessageSnapshot.Webhook.ApplicationId` ; hypothèse,
  `gateway.mdx` ne cite pas les webhooks : à confirmer, UR-187), message dont `mentions` contient le bot. Une réponse
  qui le notifie le mentionne ; une réponse à une **réponse d'interaction** ne compte pas, sauf, par hypothèse (UR-128),
  si son contenu nomme le bot (`<@id>`, `<@!id>`). Le contenu cherché (`NamesInContent`) est `content` ou, pour un
  message Components V2 (`IS_COMPONENTS_V2`), celui de ses Text Display.
  Une édition est jugée sur les mentions que le message a après elle. L'exclusion lit
  `MessageSnapshot.RepliesToInteractionResponse`, fixé à la création ([`state.md`](state.md), « `MESSAGE_CONTENT` ») :
  elle tient après la suppression de la réponse d'interaction citée (`MESSAGE_UPDATE` d'un pin ou des drapeaux,
  lecture REST, forward), et vaut pour une réponse initiale comme pour un followup.
- **`referenced_message`** : jugé pour lui-même (son auteur, ses mentions), quel que soit le message qui le
  porte. Exception : la cible d'une commande de message (`interaction_metadata.target_message_id`) reste
  lisible dans la réponse à cette commande. Le message cité ne porte pas le message auquel il répond lui-même,
  mais il porte `RepliesToInteractionResponse` : l'exclusion s'y applique aussi.
- **`message_snapshots`** : la copie d'un forward n'a pas d'auteur ; elle suit le message qui la porte.

### Réactions (`ReactionDispatches`) et utilisateur (`UserDispatches`)

- `MESSAGE_REACTION_ADD` : `user_id`, `channel_id`, `message_id`, `guild_id` (absent en DM), `member` complet
  (en guilde, si l'utilisateur est membre), `emoji` partiel (ci-dessous), `message_author_id` (omis quand un webhook
  entrant a envoyé le message, car il n'est pas un utilisateur : hypothèse, à confirmer, UR-187 ; pour le message d'une
  interaction, le bot), `burst`,
  `burst_colors` d'une super réaction seulement (vide : couleurs non modélisées ; absent d'une réaction normale, donc
  `BurstColors` nul dans NetCord, UR-089), `type` (0 normal, 1 super). L'objet réaction d'un message, lui, garde
  `burst_colors: []` (`message.mdx`).
- `MESSAGE_REACTION_REMOVE` : `user_id`, `channel_id`, `message_id`, `guild_id`, `emoji`, `burst`, `type`.
  `_REMOVE_ALL` : `channel_id`, `message_id`, `guild_id`. `_REMOVE_EMOJI` : `channel_id`, `guild_id`, `message_id`,
  `emoji`.
- **`emoji` partiel** (`PartialEmojiPayload`, commun aux trois events qui en portent un) : `id` (écrit `null` pour un
  emoji unicode), `name`, et `animated` **seulement s'il est vrai**. Les docs disent `animated` rendu « for animated
  emoji » dans ces trois events (`emoji.mdx`, « Custom Emoji Examples ») ; l'omettre sinon est une hypothèse (UR-077),
  la même que pour les réactions d'un message par REST. Les trois faits (`ReactionAdded`, `ReactionRemoved`,
  `ReactionEmojiCleared`) portent l'emoji **gardé par la réaction** (`ReactionEntity.Emoji`), jamais celui que nomme la
  route ou le seed : un retrait par `autre_nom:id` rend le vrai nom et le vrai `animated` ([`state.md`](state.md),
  « Réactions avec un emoji personnalisé »).
- **Emoji supprimé** : `name` est écrit `null` dans `_ADD` et `_REMOVE` quand le fait porte `EmojiDeleted` (emoji de la
  guilde ou de l'application), `animated` restant écrit s'il est vrai. Les docs disent seulement que `name` « may be
  `null` » dans ces deux events ; `_REMOVE_EMOJI` n'y est pas cité et garde le nom, comme la réaction lue par REST.
  Hypothèses, UR-077.
- `USER_UPDATE` : l'utilisateur courant de `GET /users/@me` (`UserWire.ToCurrentUser`), sans intent. L'état ne
  modifie un profil que par `PATCH /users/@me` (le bot), seul cas où Discord envoie l'event ; un `UserUpdated`
  n'est publié que si une valeur change.

### Guilde (`GuildDispatches`) et départ du bot

- `GUILD_UPDATE` : l'objet guilde de `GET /guilds/{guild_id}` (`GuildWire.ToGuild(…, withCounts: false)`,
  recopié par `DispatchJson.CopyProperties`), avec les rôles que l'état joint à `GuildUpdated.Roles` (ordre de
  `DetailsOf`) et les emojis et stickers de `GuildUpdated.Guild` (mêmes règles que dans `GUILD_CREATE`), **puis `guild_id`**. Les docs ne listent pas `guild_id` (« The inner payload is a guild
  object ») ; NetCord le lit pourtant (`GatewayClient`, `GetGuildId`) et, sans lui, l'event échoue dans son
  traitement et n'atteint ni le cache ni `GuildUpdate`. Discord l'envoie, égal à `id` (observé, UR-092).
  NetCord ne lève `GuildUpdate` que pour une guilde déjà en cache (avec `GUILDS`, toujours le cas).
- **`features`** (ADR 0018) : `GuildWire.ToGuild` écrit la liste de `GuildSnapshot.Features`, donc la même dans
  `GUILD_CREATE` et `GUILD_UPDATE`, sans règle propre à la Gateway. Un `guild.SetFeatures(…)` publie un seul `GuildUpdated`,
  d'où un seul `GUILD_UPDATE`, avec l'ensemble complet ; aucun salon ne change, donc aucun `CHANNEL_UPDATE`. Rien si
  l'ensemble est le même, à l'ordre et aux doublons près ; rien pour une guilde sans le bot, qui apprend l'ensemble courant par
  son `GUILD_CREATE` d'arrivée. État : [`state.md`](state.md), « Fonctionnalités de la guilde ».
- Suppression d'un salon désigné par un réglage : l'état efface le réglage dans le même commit et publie
  `GuildUpdated` puis `ChannelDeleted` (`FakeDiscordState.DeleteChannel`) ; la traduction suit l'ordre des faits.
  `GUILD_UPDATE`, qui porte déjà le réglage effacé, part donc **avant** `CHANNEL_DELETE` (observé pour le salon
  système, UR-016 ; les autres réglages extrapolés).
- **Départ du bot.** `MemberRemoved` dont l'utilisateur est le bot (`DELETE /users/@me/guilds/{guild_id}`,
  `guild.RemoveMember(discord.ApplicationId)`, sans cause distincte : amendement 04F § 2) produit, dans cet
  ordre, `GUILD_DELETE` avec le seul `id` (`GuildDeletePayload`, sans `unavailable` : amendement 04B § 3),
  puis le `GUILD_MEMBER_REMOVE` du bot (`user.mdx`, « Leave Guild » : « Fires a Guild Delete Gateway event
  and a Guild Member Remove Gateway event »). Les deux passent le filtre d'adhésion (bot membre avant le
  fait) ; `GUILD_DELETE` sous `GUILDS`, `GUILD_MEMBER_REMOVE` sous `GUILD_MEMBERS`. Après le fait, plus rien
  de la guilde n'est dispatché. NetCord retire la guilde du cache au `GUILD_DELETE` ; le
  `GUILD_MEMBER_REMOVE` qui suit est sans effet sur le cache.

### Membres (`MemberDispatches`), rôles (`RoleDispatches`), bans (`BanDispatches`), commandes (`CommandDispatches`)

- `GUILD_MEMBER_ADD` et `GUILD_MEMBER_UPDATE` : `guild_id`, puis l'objet membre des routes REST
  (`MemberWire.ToMember`, `user` compris) recopié par `CopyProperties`. `GUILD_MEMBER_ADD` vient du seul
  `MemberAdded` d'un tiers (seed : aucune route ne fait entrer un membre). `GUILD_MEMBER_UPDATE` vient de
  `MemberUpdated` (pseudo, rôles, timeout… ; l'état ne le publie que si une valeur change) ; pour le bot, le
  dispatch porte `ConcernsCurrentUser` et passe sans `GUILD_MEMBERS`.
- `GUILD_MEMBER_REMOVE`, `GUILD_BAN_ADD`, `GUILD_BAN_REMOVE` : `GuildUserEventPayload` (`guild_id`, `user` de
  `UserWire.ToUser`), les trois tables des docs étant identiques.
- Ban d'un membre : l'état publie `MemberRemoved`, `BanAdded`, puis la purge (`MessagesBulkDeleted` ou
  `MessageDeleted` par salon, traduits par `MessageDispatches`) : `GUILD_MEMBER_REMOVE`, `GUILD_BAN_ADD`,
  `MESSAGE_DELETE_BULK`/`MESSAGE_DELETE` (hypothèse, UR-027). Un re-ban (`BanUpdated`) n'envoie rien ; sa purge
  suit le même chemin. Un bot sans `BAN_MEMBERS` ni `VIEW_AUDIT_LOG` ne reçoit ni `GUILD_BAN_ADD` ni `GUILD_BAN_REMOVE`
  (documenté) : l'état ne met pas le fait en file ; `GUILD_MEMBER_REMOVE` et la purge arrivent quand même.
- `GUILD_ROLE_CREATE`/`_UPDATE` : `GuildRoleEventPayload` (`guild_id`, `role` de `RoleWire.ToRole`, l'objet des
  routes REST) ; un `PATCH /guilds/{guild_id}/roles` publie un `RoleUpdated` par rôle déplacé. Un rôle
  créé n'envoie que son `GUILD_ROLE_CREATE` : les voisins ne sont pas renumérotés (observé, UR-024, point 2).
- `GUILD_ROLE_DELETE` : `guild_id`, `role_id`. L'état publie d'abord un `MemberUpdated` par porteur du rôle, puis
  `RoleDeleted` : chaque `GUILD_MEMBER_UPDATE`, dont `roles` n'a déjà plus le rôle, précède donc le
  `GUILD_ROLE_DELETE` (observé pour un porteur, UR-024, point 5). Sans `GUILD_MEMBERS`, seul celui du bot, s'il
  portait le rôle, arrive avant (règle de `ConcernsCurrentUser`). Entre plusieurs porteurs, l'ordre est celui de
  leur arrivée dans la guilde : déterministe, non observé, sans qu'un bot doive en dépendre.
- `APPLICATION_COMMAND_PERMISSIONS_UPDATE` : l'objet de `GET …/commands/{command_id}/permissions`
  (`CommandWire.ToResponse`), guilde du dispatch = celle des permissions (adhésion et shard), sans intent.

### Emojis et stickers (`ExpressionDispatches`)

Décision : [ADR 0017](../adr/0017-custom-emojis-and-stickers.md), § 3 ; faits : [`state.md`](state.md), « Emojis et stickers ».

- **`GUILD_EMOJIS_UPDATE`** (`GuildEmojisUpdatePayload`) : `guild_id`, `emojis` ; **`GUILD_STICKERS_UPDATE`**
  (`GuildStickersUpdatePayload`) : `guild_id`, `stickers`. Toujours la liste complète après le commit, par ordre de
  création, `[]` après la dernière suppression : NetCord remplace celle de son cache (`SyncGuildEmojis`,
  `SyncGuildStickers`). Les éléments sont ceux de l'objet guilde (`EmojiWire.ToEmoji`, `StickerWire.ToSticker`,
  `withUser: false` ; hypothèse, UR-081).
- **Un event par mutation**, du seed comme du REST. Aucun pour une modification qui ne change rien, ni pour un emoji
  d'application (`ApplicationEmojisUpdated`).
- **Rôle supprimé** : l'état le retire des `roles` des emojis sans publier `GuildEmojisUpdated` (l'ADR écarte ce fait) ; seuls
  partent les `GUILD_MEMBER_UPDATE` des porteurs, puis `GUILD_ROLE_DELETE`. Le cache de NetCord garde donc ce rôle dans
  `GuildEmoji.AllowedRoles` jusqu'au prochain event qui porte les emojis (hypothèse, UR-081).
- **Sans `GUILD_EXPRESSIONS`**, un emoji ou un sticker créé après `READY` n'entre dans le cache qu'au prochain `GUILD_UPDATE`.

### Invitations (`InviteDispatches`)

- **`INVITE_CREATE`** (`InviteCreatePayload`, « Invite Create Event Fields ») : `channel_id`, `code`, `created_at`, `guild_id`,
  `inviter` (`UserWire.ToUser`), `max_age`, `max_uses`, `target_type` et `target_user` (omis sans cible), `temporary`, `uses`,
  `expires_at` (écrit `null` pour une invitation sans fin). L'objet est plat : ce n'est pas l'invitation des routes REST
  (`guild` et `channel` partiels), d'où un DTO propre. `target_user` vient d'`InviteCreated.TargetUser`, joint à la mise en file.
- **`uses` est la constante 0** (documenté : « always will be 0 »), jamais `InviteSnapshot.Uses` : une invitation seedée avec
  `Uses = 41` est annoncée à 0, et seules les listes REST rendent 41.
- **`INVITE_DELETE`** (`InviteDeletePayload`) : `channel_id`, `guild_id`, `code`.
- **Origine des faits** : `InviteCreated` par `POST /channels/{channel_id}/invites` et `channel.Invite` du seed ; `InviteDeleted`
  par `DELETE /invites/{code}`, `guild.DeleteInvite` du seed, la suppression du salon et l'épuisement.
- **Épuisement** : un membre qui prend la dernière utilisation (`SeededMemberOptions.InviteCode`) donne `INVITE_DELETE` puis
  `GUILD_MEMBER_ADD`, dans l'ordre des faits (hypothèse, UR-230) ; l'adhésion de tout autre tiers, `GUILD_MEMBER_ADD` seul.
  Chaque event a son propre intent, et le bot sans `MANAGE_CHANNELS` ne reçoit que le second ([`state.md`](state.md),
  « Invitations par le seed »).
- **`role_ids`** : les rôles de `InviteSnapshot.RoleIds`, donc ceux gardés à la création (sans `@everyone`, rôle géré ni ID
  inconnu : [`state.md`](state.md), « Invitations »), dans l'ordre reçu. Le champ est facultatif dans la table des docs ;
  l'omettre sans rôle, comme `target_user` sans cible, est une hypothèse (UR-230). Une invitation du seed n'en a jamais.
- **Non écrit** : `target_application` (l'état n'a que son ID, la réponse REST ne le rend pas non plus ; M4-REST-03B). `type`
  n'est pas dans la table des docs ; NetCord le lit (`Invite.Type`) et prend son absence pour 0, une invitation de guilde, la
  seule que le fake connaisse.
- **Sans fait, donc sans dispatch** : une invitation réutilisée (`unique` faux) et une invitation expirée.
- **Salon supprimé** : un `INVITE_DELETE` par invitation vivante, en ordre de création, puis `CHANNEL_DELETE`. Les docs
  réservent ces events aux bots qui ont `MANAGE_CHANNELS` **sur le salon**, ce qui suppose un salon encore là ; un handler lit
  donc encore le salon dans le cache de NetCord. Règle portée par l'état ([`state.md`](state.md), « Invitations »).
- **Permission** : sans `MANAGE_CHANNELS` dans le salon, le bot ne reçoit pas ces events (documenté) ; l'état ne met pas le
  fait en file, et juge les invitations d'un salon supprimé avant que le salon ne disparaisse.

### Webhooks (`WebhookDispatches`)

- **`WEBHOOKS_UPDATE`** (`WebhooksUpdatePayload`, « Webhooks Update Event Fields ») : `guild_id`, `channel_id`. L'event ne nomme
  pas le webhook : le bot relit ceux du salon. NetCord ne met rien en cache.
- **Un event par fait** `WebhooksUpdated` ([`state.md`](state.md), « Webhooks ») : création, modification,
  suppression, que la requête porte le jeton du bot ou celui du webhook. Un déplacement en donne deux, l'ancien salon puis le
  nouveau ; un `PATCH` accepté qui ne change rien en donne un (hypothèses, UR-187). Exécuter un webhook, ou toucher à
  ses messages, n'en donne aucun.
- **Salon supprimé** : `CHANNEL_DELETE` seul, l'état retirant ses webhooks sans fait (hypothèse, UR-187), au contraire de ses
  invitations.
- **Guilde quittée par le bot** : le jeton du webhook permet encore de le modifier ; le fait est publié, le filtre
  d'adhésion l'écarte.
- **Aucune permission** : les docs n'en posent pas pour recevoir l'event. `MANAGE_WEBHOOKS` concerne les routes (M4-REST-05D,
  [`rest.md`](../parity/rest.md)).

### Présences (`PresenceDispatches`)

Présence d'un tiers, posée par `Seed.SetPresence` ([amendement 04O de l'ADR
0004](../adr/0004-fake-discord-public-api.md#amendement-04o--présence-dun-tiers-par-le-seed) ; modèle, fait et lectures :
[`state.md`](state.md), « Présences »). La Gateway n'en garde aucune.

`PresencePayload` a deux emplois : le `d` de `PRESENCE_UPDATE` (`UpdateOf`, commun à toutes les sessions) et un élément de
`presences` dans `GUILD_CREATE` et `GUILD_MEMBERS_CHUNK` (`PartialOf`).

| Champ | Valeur |
| --- | --- |
| `user` | `{ "id": "…" }` seulement (« the only field which must be sent is the `id` field », `gateway-events.mdx`, « Presence Update »). NetCord en fait un `User` sans nom : `presence.User.Username` vaut `null` |
| `guild_id` | la guilde du dispatch ; omis par `PartialOf` |
| `status` | `online`, `idle`, `dnd`, ou `offline` pour une présence nulle |
| `activities` | toujours un tableau ; chaque activité : `name`, `type`, `created_at` (millisecondes Unix, entier), puis `state`, `details`, `url` s'ils sont renseignés |
| `client_status` | toujours un objet (`Presence.Platform` de NetCord n'est pas nullable) : une clé `desktop`, `mobile` ou `web` par plateforme active, avec le statut de la présence ; `{}` hors ligne |

- **Routage** : dispatch de guilde ordinaire (adhésion, shard, `GUILD_PRESENCES`, conservation, rejeu). Un `SetPresence` d'un
  membre de trois guildes du bot en donne trois, par ID de guilde croissant, chacun sur le shard de sa guilde. Une
  présence identique à la précédente ne publie rien.
- **Aucun `PRESENCE_UPDATE`** pour le bot (UR-144), ni à l'arrivée ou au départ d'un membre en ligne (hypothèse, UR-151) :
  son `GUILD_MEMBER_ADD` ou `_REMOVE` seul. Le cache d'un client connecté n'a donc pas la présence d'un arrivant avant son
  prochain changement ; NetCord retire celle d'un membre qui part. Hors ligne, il garde une ligne `Offline`.
- **`vr`** : la clé est documentée, mais le paquet NetCord épinglé (`1.0.0-beta.30`) n'a pas `Platform.VR`, présent sur
  sa branche `main` seulement. Le seed ne peut pas la demander, le fake ne l'écrit pas.
- **Non modélisés** : Rich Presence (`timestamps`, `assets`, `party`…), `emoji`, statut différent par plateforme, statut
  personnalisé masqué par la confidentialité du profil.

### Interactions (`InteractionDispatches`)

- **`d`** : `InteractionWire.Serialize(creation, applicationId)`, le sérialiseur unique des trois voies
  (`Interactions/`, ADR 0007, § 2), appelé tel quel : ni DTO ni contexte JSON propre à la Gateway
  (l'amendement 06B ne vaut que pour les `d` qu'elle seule écrit). L'ID de l'application est celui du bot
  (`FakeDiscord` leur donne le même), donc le `botId` de `Translate`. L'interaction a été figée au commit
  (`InteractionCreation`) : rien n'est relu dans l'état, et le `d` est commun à toutes les sessions
  (`MESSAGE_CONTENT` n'y change rien : le `message` d'un composant est du bot, la cible d'une commande de
  message est lisible sans l'intent). Limite : le `referenced_message` que porte l'un de ces messages est
  écrit en entier, même d'un tiers et sans l'intent ; ni les docs ni l'ADR ne le tranchent (à confirmer,
  UR-128, j).
- **Routage** : aucun intent ; shard de `guild_id`, sinon shard 0. Le filtre d'adhésion ne s'applique pas :
  l'event arrive aussi d'une guilde sans le bot (amendement 07D, § 4 ; à confirmer, UR-127), y compris celle où
  l'application est installée sans lui (`guild.InstallApplication()`, amendement 04L de l'ADR 0004 ; à
  confirmer, UR-135), sans que les autres faits de cette guilde passent. Il arrive de même, sur le shard 0, d'un
  salon privé sans le bot, dont l'état n'écarte pas ce fait (« Traitement d'un fait » ; à confirmer, UR-139). Pour une
  guilde sans le bot, NetCord donne `Interaction.Guild` nul, comme pour une session sans `GUILDS` : son cache n'a pas
  la guilde.
- **Ordre et reprise** : un fait comme un autre, numéroté, conservé, rejoué par `RESUME` à sa place parmi les
  faits antérieurs et postérieurs.
- **Contrôle avant le commit** : `FakeGatewayServer.EnsureInteractionReceiver`, voir « Barrières ».

### `GUILD_CREATE`

Une seule forme, écrite par `GuildDispatches.WriteGuildCreate(GuildProjection, GatewaySessionShape)`
(la `GuildProjection` de l'état, voir [`state.md`](state.md)). Appelants :

- `FakeGatewayServer`, pour les `GUILD_CREATE` initiaux d'une session (`session.Shape`) ;
- `GuildDispatches.GuildCreateOf`, pour une guilde créée avec le bot ou une arrivée du bot (mise en
  forme par session) ;
- `Interactions/InteractionGuildCache.Create`, hors de toute session : la voie directe, en transport
  `Gateway`, écrit ce `d` pour `InteractionGuildCache.DefaultSession` (intents par défaut de NetCord,
  `AllNonPrivileged`, `large_threshold` par défaut : `members` réduit au bot et aux membres en vocal ; forme fixe, UR-099), le
  relit en `JsonGuild` et le fait passer par le cache de NetCord
  (`ImmutableGatewayClientCacheProvider.FromJson`) pour obtenir la `Guild` d'`Interaction.Guild`. Aucune
  seconde projection d'une guilde (ADR 0009, § 5) ; détail dans [`interactions.md`](interactions.md),
  « `Interaction.Guild` ». Tout changement de la forme ci-dessous change donc aussi cette guilde.

Forme :

1. l'objet guilde de `GET /guilds/{guild_id}` (`GuildWire.ToGuild(details, withCounts: false)`,
   recopié propriété par propriété depuis le JSON du DTO REST) : `owner_id` du propriétaire stocké,
   rôles par ordre de création, `emojis` et `stickers` par ordre de création, sans `user` (`GuildSnapshot.Emojis`,
   `GuildSnapshot.Stickers` ; hypothèse, UR-081), pas de compteurs approximatifs. Tout le DTO est écrit par
   `FakeDiscordJsonContext` ;
2. `joined_at` (adhésion du bot, format `O`), `large` (`member_count > LargeThreshold`),
   `unavailable: false`, `member_count` (tous les membres, propriétaire et bot compris),
   `voice_states` (`VoiceDispatches.PartialOf` : sans `guild_id`, documenté ; sans `member`, et quels que soient
   les intents : hypothèses, UR-144) ;
3. `members` (`MembersFor`, DTO `GuildMemberResponse` de `MemberWire`) : sans `GUILD_PRESENCES`, ou
   au-delà de 75 000 membres (`MaxMembersWithPresences`), le bot (observé le 2026-12-06,
   UR-002) et les membres en vocal ; avec, tous les membres si `member_count ≤
   LargeThreshold`, sinon le bot, les membres en ligne (`GuildProjection.Presences`), en vocal, et ceux qui ont un rôle
   ou un pseudo (à confirmer, UR-084) ; ordre d'adhésion ;
4. `channels` (DTO REST de la famille, par ID croissant, donc avec `guild_id` : à confirmer, UR-084), les salons que le bot
   ne voit pas compris, sous leur forme masquée. Un salon sans date
   de pin qui en a déjà eu une (`ChannelSnapshot.WasEverPinned`) y porte `last_pin_timestamp: null`, ajouté par
   `WriteChannel` après les champs du DTO ; un salon jamais épinglé n'a pas la clé (UR-142). La règle ne dépend ni du
   type du salon ni de la cause du `GUILD_CREATE` (extrapolé). NetCord lit `LastPin` nul dans les deux cas ;
5. `presences` : celle de chaque membre **listé dans `members`** qui n'est pas hors ligne
   (`PresenceDispatches.PartialOf`), par ID d'utilisateur croissant, jamais celle du bot :
   - grande guilde, avec `GUILD_PRESENCES` : les membres en ligne. Docs : « will only include non-offline members if the size is
     greater than `large threshold` » ;
   - petite guilde, avec l'intent : les membres en ligne aussi. La même phrase laisse entendre que les hors-ligne y
     figurent, sans dire sous quelle forme : ils sont omis (hypothèse, UR-150), et `Guild.Presences` de NetCord n'a pas de ligne
     pour eux ;
   - sans l'intent : les seuls membres en vocal qui sont en ligne. Docs : « members and presences returned in this event
     will only contain your bot and users in voice channels » ; `Interaction.Guild.Presences` de la voie directe suit ce cas ;
6. `threads` : les fils actifs que le bot voit, déjà choisis par la projection (« Fils ») ; dans le JSON, il précède
   `presences` ;
7. `stage_instances` : toutes les scènes ouvertes (`GuildProjection.StageInstances`), même d'un salon non vu (SI8) ;
   `guild_scheduled_events` : les événements `SCHEDULED` et `ACTIVE` que le bot voit (`GuildProjection.ScheduledEvents`, SE16),
   sans `user_count`, même sans l'intent `GUILD_SCHEDULED_EVENTS` (hypothèse : à confirmer, UR-239) ; les deux par ID
   croissant, avec les objets des dispatchs ;
   `soundboard_sounds` vide (non modélisé).

Seuls les champs documentés (`gateway-events.mdx`, « Guild Create Extra Fields ») sont écrits ; les
champs non documentés vus le 2026-12-06 ne sont pas imités.

### Sharding

Une seule formule, `FakeGatewaySession.IsOnShard(guildId, shardId, shardCount)` :
`(guild_id >> 22) % num_shards == shard_id` ; sans guilde, seulement le shard 0. Elle sert à :

- la pompe et `EnsureInteractionReceiver`, par `FakeGatewaySession.OwnsGuild(guildId)`, avec le
  `ShardCount` **de la session** ;
- `Identify`, pour `READY.guilds`, les `GUILD_CREATE` initiaux et le contrôle des 2 500 guildes.

Le fake ne connaît donc pas de nombre de shards global. Des sessions de `num_shards` différents
coexistent (un passage de 2 à 3 shards), plusieurs sessions peuvent avoir le même shard, et chacune
reçoit tout ce que sa propre formule lui donne (`gateway.mdx`, « Sharding »).

**Routes** (`GatewayRoutes`, sans validateur ni lecture de l'état) :

| Route | Authentification | Réponse |
| --- | --- | --- |
| `GET /gateway` | aucune (`Bot` ou `Anonymous` dans l'inventaire) | `url` |
| `GET /gateway/bot` | jeton du bot, sinon 401 du pipeline | `url`, `shards: 1`, `session_start_limit` `{ total: 1000, remaining: 1000, reset_after: 0, max_concurrency: 1 }` |

- `url` vient de `FakeGatewayServer.UrlOf(RestPipelineContext.DefaultHostname)`, la fonction qui écrit
  aussi `resume_gateway_url`. Un handler ne reçoit pas l'hôte du contexte ; `FakeDiscord` ne crée que des
  contextes à l'hôte par défaut.
- Les valeurs sont constantes : ni les `IDENTIFY` ni le nombre de guildes ne les changent. Le fake ne
  refuse aucun `IDENTIFY` pour son débit.
- Limite de `shards: 1` : au-delà de 2 500 guildes du bot (`MaxGuildsPerShard`), un client qui suit la
  recommandation est fermé en 4011, alors que Discord recommanderait plus de shards. Un tel test fixe
  `TotalShardCount`.
- **Qui appelle `GET /gateway/bot`.** Le code du bot, ou un `ShardedGatewayClient` dont la configuration
  n'a pas `TotalShardCount` ou `MaxConcurrency`. Les clients de `CreateShardedGatewayClient` ont toujours
  les deux (« Fabriques ») : ils ne l'appellent jamais d'eux-mêmes. Un client construit hors fabrique (host,
  M5-01) avec plusieurs shards et sans `MaxConcurrency` lit ici `max_concurrency: 1` : NetCord démarre alors
  les shards un par un, avec 5 s **réelles** entre deux (`Task.Delay(5000)`). Lui donner un `MaxConcurrency`
  au moins égal au nombre de shards l'évite.

## Fils

Décision : [ADR 0020](../adr/0020-threads.md), § 8 (proposée). Livré par M4-REST-01E, la traduction des quatre faits et
`GUILD_CREATE.threads`, et par M4-REST-01G, les fils non vus et `THREAD_LIST_SYNC`. Faits et
instantanés : [`state.md`](state.md), « Fils » ; hypothèses T1 à T39 : [`rest-validation.md`](rest-validation.md), « Fils ».

### Traduction (`ThreadDispatches`)

| Fait | Dispatchs, dans l'ordre (guilde du fil) |
| --- | --- |
| `ThreadCreated` | `THREAD_CREATE` : l'objet fil, `newly_created: true`, `member` si `Thread.BotMember` est non nul |
| `ThreadUpdated` | `THREAD_UPDATE` : l'objet fil ; puis, si `Unarchived` et `Thread.BotMember` non nul, `THREAD_MEMBER_UPDATE` : le membre de fil du bot et `guild_id` (ordre documenté, `threads.mdx`, « Unarchiving a Thread ») |
| `ThreadDeleted` | `THREAD_DELETE` : `id`, `guild_id`, `parent_id`, `type`, rien d'autre |
| `ThreadMembersUpdated` | si le bot est dans `Added` et que `IsCreation` est faux : `THREAD_CREATE` sans `newly_created`, avec `member` ; puis `THREAD_MEMBERS_UPDATE` (le `THREAD_CREATE` est documenté, `gateway-events.mdx`, « Thread Create » ; son rang avant `THREAD_MEMBERS_UPDATE` est T32) |
| `ThreadAccessGained` | `THREAD_LIST_SYNC` (plus bas) |

- **Fil que le bot ne voit pas** : son fait n'arrive pas jusqu'ici (« Fils non vus »).
- **Objet fil** : le DTO REST (`ThreadWire`, celui de `GET /channels/{channel_id}`), avec `guild_id`. Les compteurs et
  `last_message_id` n'ont pas d'event : aucun `THREAD_UPDATE` pour un message envoyé ou supprimé.
- **Ordres qui en résultent** : envoi dans un fil archivé ⇒ `THREAD_UPDATE`, `THREAD_MEMBER_UPDATE` si le bot est déjà
  membre, `THREAD_MEMBERS_UPDATE` si l'auteur entre (précédé de `THREAD_CREATE` si l'auteur est le bot), `MESSAGE_CREATE` ;
  renommage ⇒ `THREAD_UPDATE`, puis le `MESSAGE_CREATE` du message de type 4 (T16, T19).
- **`THREAD_MEMBERS_UPDATE`** : `id`, `guild_id`, `member_count` (50 au plus), `added_members` (membre de fil, `member`
  de guilde avec `user`, `presence: null`, que le fait ne porte pas) et `removed_member_ids`, chacun omis s'il est vide
  (hypothèse). `ConcernsCurrentUser` quand le bot est ajouté ou retiré ; le `d` dépend alors de la session
  (`GatewayDispatch.Shaped`, `GUILD_MEMBERS` dans `ShapingIntents`) : avec l'intent, tout ; sans, les deux listes ne
  nomment que le bot. Quand le bot n'est pas concerné, seule une session avec l'intent reçoit l'event, et le `d` est commun.
- **Archivage paresseux** : l'état archive un fil échu quand une opération concerne sa guilde, pas à l'échéance
  ([`state.md`](state.md), « Fils »). Son `THREAD_UPDATE` part donc à ce moment-là : avancer l'horloge puis appeler
  `FlushAsync` ne suffit pas, il faut lire le fil (`GET /channels/{channel_id}`) entre les deux. Discord, lui, l'envoie de
  lui-même. Écrit dans la doc XML de `FakeDiscordGateway.FlushAsync`.
- **Events d'un salon** : `MESSAGE_*`, `MESSAGE_REACTION_*`, `CHANNEL_PINS_UPDATE` et `TYPING_START` d'un fil passent par
  les traductions existantes, avec l'ID du fil pour `channel_id`. Le `MESSAGE_UPDATE` du message d'origine porte
  `thread` et `HAS_THREAD` : c'est `MessageWire` qui l'écrit (01A).
- **`GUILD_CREATE.threads`** (`WriteInGuildCreate`) : `GuildProjection.Threads` tel quel, les fils **actifs que le bot
  voit**, par ID croissant. Le filtre est fait dans la projection de l'état, `Gateway/` n'en a pas. Chaque fil a son
  `member` quand le bot en est membre, **sans `id` ni `user_id`** (`channel.mdx`, « Thread Member Structure » : « omitted
  on the member sent within each thread in the `GUILD_CREATE` event »), au contraire de `THREAD_CREATE`. La voie directe
  des interactions (`InteractionGuildCache`) en hérite : `Interaction.Guild.ActiveThreads` est rempli.
- **Suppression du parent** : aucun fait de fil, donc aucun `THREAD_DELETE` (T21). NetCord retire lui-même de son cache les
  fils du salon au `CHANNEL_DELETE`.
- **Cache de NetCord** (`Guild.ActiveThreads`) : `THREAD_CREATE` ajoute, un `THREAD_UPDATE` archivé retire, un désarchivage
  remet, `THREAD_DELETE` retire. Le retrait du bot d'un fil n'y change rien, `CurrentUser` compris.

### Fils non vus

Un fil est vu avec son parent ; un fil privé demande en plus que le bot en soit membre ou ait `MANAGE_THREADS` dans le
parent. L'état en juge à la publication du fait et ne met pas en file celui d'un fil non vu ([`state.md`](state.md), « Ce
que la Gateway dit au bot ») : la traduction ne connaît pas les permissions. La même règle filtre `GUILD_CREATE.threads` et
les events des messages du fil, si bien que l'un ne va jamais sans l'autre :

- parent non vu : rien, même si le bot est membre du fil, public ou privé, ou qu'il y est ajouté à ce moment-là. Un post
  suit de même son forum ;
- fil privé vu par `MANAGE_THREADS`, bot administrateur du seed compris, sans en être membre : tout part ;
- **exception documentée** : le `THREAD_MEMBERS_UPDATE` qui **retire le bot** d'un fil part toujours (`threads.mdx`,
  « Losing Access to Channels » : « they will not receive any new Gateway events unless they are removed from the thread, in
  which case they will receive a Thread Members Update ») ; sans `GUILD_MEMBERS`, il ne nomme que lui ;
- bot **ajouté** à un fil dont il ne voit pas le parent : les docs se contredisent (« Syncing for the current user » :
  « always sent when the current user is added to or removed from a thread »). Le fake suit la section la plus précise et se
  tait (hypothèse, UR-228) ;
- perdre la vue ne retire pas le bot du fil et ne produit aucun event de fil (documenté, même section). NetCord garde donc
  dans `ActiveThreads` des fils périmés, comme avec Discord, jusqu'au `THREAD_LIST_SYNC` suivant.

### `THREAD_LIST_SYNC` (`ThreadDispatches.ListSyncOf`)

Produit par le fait `ThreadAccessGained`, à la fin d'un geste qui rend au bot la vue de salons (overwrite, rôle donné,
rôle retiré ou supprimé s'il portait un refus, permissions d'un rôle, déplacement avec `lock_permissions`) ou qui lui donne
`MANAGE_THREADS` dans un salon déjà vu. Intent `GUILDS`, un seul event par guilde et par geste.

| Champ | Valeur |
| --- | --- |
| `guild_id` | la guilde |
| `channel_ids` | les salons texte, d'annonces, forum et media gagnés, par ID croissant, **ceux sans fil actif compris** ; jamais omis |
| `threads` | les fils actifs de ces salons que le bot voit désormais, par ID croissant : l'objet fil, sans `member` (hypothèse) |
| `members` | les adhésions du bot à ces fils : `id`, `user_id`, `join_timestamp`, `flags` |

- **Rang** : en dernier, après l'event de la cause et les `CHANNEL_UPDATE` en clair (hypothèse, UR-228) : le client connaît
  alors le salon.
- **Sans fil actif**, l'event part quand même, `threads` vide : les docs admettent ces salons dans `channel_ids`, « so you
  know to clear that data ». NetCord (`SyncGuildActiveThreads`) remplace les fils des salons cités : sans l'event, un fil
  archivé ou supprimé pendant la perte de vue resterait dans son cache.
- **`MANAGE_THREADS` gagné** : les docs ne parlent que de l'accès à un salon, avec le rôle de modérateur pour exemple. Le fake
  y voit un gain, puisque les events des fils privés commencent alors à arriver (hypothèse, UR-228). Tous les salons où la
  permission est gagnée sont cités, leurs fils déjà connus compris.
- **Bot ajouté à un fil privé** : `THREAD_CREATE` puis `THREAD_MEMBERS_UPDATE` (« Traduction »), jamais `THREAD_LIST_SYNC` ;
  un modérateur, qui voyait déjà le fil, les reçoit aussi (documenté, « Gaining Access to Private Threads »).
- **Fils échus** : archivés avant le geste, donc absents de la liste, sans `THREAD_UPDATE` puisque le bot ne les voyait pas.
- Arrivée du bot dans la guilde : `GUILD_CREATE.threads` suffit.

Tests : `ThreadDispatchTests` (vue, contenu, cache, intent, `RESUME`, shard), `ChannelVisibilityTests` (rang et
`channel_ids` pour chaque geste).

## Journal d'audit

Décision : [ADR 0023](../adr/0023-audit-log.md), § 7 (proposée). L'entrée, son fait, la fusion et la réserve de
`VIEW_AUDIT_LOG` sont dans l'état ([`state.md`](state.md), section de même nom) ; la Gateway ne fait que traduire
(`AuditLogDispatches`), sans relire ni l'état ni une permission.

| Fait | Dispatch | `d` |
| --- | --- | --- |
| `AuditLogEntryCreated` | `GUILD_AUDIT_LOG_ENTRY_CREATE` | l'entrée de la route ([`rest-validation.md`](rest-validation.md), « Journal d'audit », « Rendu ») et `guild_id` |

- **Guilde du dispatch** : `Entry.GuildId`, donc le shard de la guilde.
- **Forme** : `guild_id`, puis l'entrée de la route (`AuditLogWire.ToEntry`, `FakeDiscordJsonContext`) recopiée par
  `DispatchJson.CopyProperties`. Un champ que la route ajoute à l'entrée arrive donc dans l'event sans toucher la Gateway.
  `target_id` est toujours présent, `null` compris (16, 26, 27, 33) ; `reason`, `changes` et `options` sont omis comme par la
  route. Aucun objet lié (`users`…) : l'event ne porte que l'entrée (documenté).
- **Intent** : `GUILD_MODERATION`, dans `AllNonPrivileged`, donc dans les intents par défaut de NetCord : un bot
  connecté sans configuration reçoit l'event.
- **`VIEW_AUDIT_LOG`** (documenté) : aucun filtre dans la Gateway. Sans elle au moment du fait, timeout du bot compris,
  l'état ne le met pas en file ; `BAN_MEMBERS` suffit au `GUILD_BAN_ADD`, pas à l'entrée. Le fait suit les écritures du
  geste : celui qui retire `VIEW_AUDIT_LOG` au bot n'est pas annoncé, celui qui la lui donne l'est (hypothèse, UR-210) ;
  l'entrée est écrite dans les deux cas. Un `RESUME` rejoue ce qui a été mis en file.
- **Un event par entrée écrite**, donc aucun pour un geste du seed qui ne nomme pas de modérateur, ni pour une fusion :
  l'état ne publie rien quand une entrée absorbe un geste (documenté, « subsequent updates currently do not fire a Gateway
  event »). L'event garde donc le `count` de la première action, quand la route rend le total (clé et durée de la fusion :
  AL7).
- **Ordre**, fixé par l'état : après les dispatchs du geste (`GUILD_MEMBER_REMOVE`, `GUILD_BAN_ADD`, `MESSAGE_DELETE` de
  la purge) et avant les `CHANNEL_UPDATE` et le `THREAD_LIST_SYNC` que le suivi de la vue ajoute en fin de commit. Pour un
  overwrite : le `CHANNEL_UPDATE` du salon modifié, l'entrée, puis ceux de la vue. Un `bulk-ban` envoie toutes ses
  entrées après tous ses bans (AL11, AL14). Un `PATCH` de membre donne `GUILD_MEMBER_UPDATE`, `VOICE_STATE_UPDATE`, puis
  une entrée par action concernée : 24, 25, puis 26 ou 27 (AL9, AL20). La création d'un fil public donne `THREAD_CREATE`,
  `THREAD_MEMBERS_UPDATE`, le `MESSAGE_CREATE` du salon parent, puis l'entrée ; son renommage, `THREAD_UPDATE`, le
  `MESSAGE_CREATE` du message système, puis l'entrée.
- **Jeton d'un webhook** : jamais dans l'event, l'état n'en fait pas un changement. Le masquage de
  `Recorded.GatewayFrames` ne le cacherait pas : il porte sur les propriétés nommées `token`, pas sur une `key` de `changes`.
- **Lecture par REST** : l'entrée est déjà dans `GET /guilds/{guild_id}/audit-logs` quand le premier event du geste
  arrive ; Discord peut tarder.
- **Départ du bot** : l'expulsion du bot lui-même par un modérateur donne `GUILD_DELETE` et `GUILD_MEMBER_REMOVE`, sans
  l'entrée ; il n'est plus membre quand elle est écrite (filtre d'adhésion).
- **NetCord** : `GatewayClient.GuildAuditLogEntryCreate` rend un `AuditLogEntry` (`GuildId` lu de `guild_id`), sans cache.
  `Changes` est un dictionnaire par `key`, donc une clé n'y figure qu'une fois. `AuditLogEvent` n'a pas de nom pour les
  actions de positions, 16 et 33 : leur `ActionType` est la valeur numérique seule.

Hypothèses AL7, AL9, AL11, AL14 et AL20 : [`rest-validation.md`](rest-validation.md), « Journal d'audit ».

Tests : `AuditLogDispatchTests` ; `ChannelVisibilityTests` (avec et sans `VIEW_AUDIT_LOG`, bot en timeout, permission
retirée ou donnée par le geste lui-même, rang devant les events de la vue) ; `ShardedGatewayClientTests` (trois shards) ;
`AuditLogEventConformanceTests` (entrées jugées contre la spec : 1, 10 à 16, 20, 22 à 25, 30 à 33, 40, 42, 50 à 52, 60 à
62, 72, 90 à 92, 110 à 112).

**À compléter avec le dernier lot de l'état** (M4-REST-08F), sans code dans la Gateway : conformité des nouvelles actions.

## Sondages

Décision : [ADR 0021](../adr/0021-polls.md), § 8 (proposée). Les faits, la passe des échéances et le silence d'un salon
non vu sont dans l'état ([`state.md`](state.md), « Sondages ») ; la Gateway ne fait que traduire (`PollDispatches`).

| Fait | Dispatch | `d` |
| --- | --- | --- |
| `PollVoteAdded` | `MESSAGE_POLL_VOTE_ADD` | `user_id`, `channel_id`, `message_id`, `guild_id` (omis hors guilde), `answer_id` (entier) |
| `PollVoteRemoved` | `MESSAGE_POLL_VOTE_REMOVE` | les mêmes, par le même DTO (`PollVotePayload`) |

- **Guilde du dispatch** : `GuildId` du fait, donc le shard de la guilde ; shard 0 hors guilde. Un vote dans un fil porte
  l'ID du fil en `channel_id`.
- **Un event par réponse votée ou retirée** (documenté), donc par appel de `Vote` ou `RemoveVote` du seed. Aucun
  `MESSAGE_UPDATE` avec un vote (P20) : les comptes se relisent par REST.
- **Intents** : `GUILD_MESSAGE_POLLS` en guilde, `DIRECT_MESSAGE_POLLS` sinon, non privilégiés, donc dans les intents par
  défaut de NetCord. Aucune mise en forme par session : le `d` ne porte que des ID, `MESSAGE_CONTENT` n'y change rien (P20).
- **Aucun filtre dans la Gateway** : l'état ne met pas en file le vote d'un salon ou d'un fil non vu, ni d'un salon privé
  sans le bot (`ContentChannelOf`).
- **La fin d'un sondage** n'a pas de traduction propre : `MessageEdited` puis `MessageCreated`, traduits comme pour tout
  message. Le message de résultat (type 46, embed `poll_result`) passe par `MessageDispatches.WriteMessage` sans cas
  particulier ; NetCord y lit `MessageType.PollResult` et `EmbedType.PollResult`, et retrouve guilde et salon dans son
  cache. Sans `MESSAGE_CONTENT`, le sondage d'un tiers perd `poll` et son résultat ses `embeds` ; `type` et
  `message_reference` restent.
- **Échéance** : la passe est paresseuse. Avancer l'horloge puis appeler `FlushAsync` ne dispatche rien ; il faut une
  opération REST ou un geste du seed entre les deux.
- **Session neuve** : la passe tourne dans `ProjectUnderLock`, avant la lecture du numéro de changement. Une session qui
  s'identifie après une échéance ne reçoit donc aucun event pour elle ; une session déjà connectée reçoit les deux.
- **Ce que le bot voit à l'instant de la passe** décide du dispatch, et la passe précède toute opération de guilde
  ([`state.md`](state.md), « Où la passe est lancée ») : un sondage échu avant le départ du bot, ou avant qu'il perde la
  vue du salon, donne ses deux events **avant** `GUILD_DELETE` ou avant ce que la perte de la vue dispatche.

Hypothèses P12 et P20 à P22 : [`rest-validation.md`](rest-validation.md), « Sondages » (UR-233).

Tests : `PollDispatchTests` ; `ShardedGatewayClientTests` (trois shards) ; `ChannelVisibilityTests` (salon non vu) ; hors de
`Gateway/`, `Facade/SeedPrivateChannelGatewayTests` (salon privé sans le bot), `Facade/SeedPollGatewayTests` (guilde sans
le bot) et `Rest/Polls/PollExpiryTests` (chaque opération qui lance la passe).

## Événements planifiés, stages et auto-modération

Décision : [ADR 0022](../adr/0022-scheduled-events-stages-auto-moderation.md), § 8 (proposée). Les faits, la passe des
échéances et le silence d'un événement non vu sont dans l'état ([`state.md`](state.md), section de même nom) : la
Gateway ne fait que traduire, sans relire ni l'état ni une permission.

### Événements planifiés et scènes (`ScheduledEventDispatches`, `StageInstanceDispatches`)

| Dispatch | `d` |
| --- | --- |
| `GUILD_SCHEDULED_EVENT_CREATE`, `_UPDATE`, `_DELETE` | l'objet de la route ([`rest-validation.md`](rest-validation.md), « Rendu »), par `ScheduledEventWire.ToEvent`, **sans** `user_count`, même quand il y a des inscrits (SE14) ; le `_DELETE` porte l'événement tel qu'il était, `entity_id` de sa scène compris |
| `GUILD_SCHEDULED_EVENT_USER_ADD`, `_USER_REMOVE` | `guild_scheduled_event_id`, `user_id`, `guild_id` (`ScheduledEventUserPayload`), sans `GUILD_SCHEDULED_EVENT_UPDATE` (SE15) |
| `STAGE_INSTANCE_CREATE`, `_UPDATE`, `_DELETE` | l'objet de la route, par `StageInstanceWire.ToStageInstance` ; le `_DELETE` porte la scène telle qu'elle était |

- **Une seule forme** : `GUILD_CREATE` (point 7 de sa forme) écrit les mêmes objets
  (`ScheduledEventDispatches.ObjectOf`, `StageInstanceWire.ToStageInstance`), avec `FakeDiscordJsonContext`.
  `InteractionGuildCache` lit cette forme : `Interaction.Guild.ScheduledEvents` et `StageInstances` suivent.
- **Début, fin et annulation** d'un événement sont des `_UPDATE`.
- **Intents** : `GUILD_SCHEDULED_EVENTS` pour les uns, `GUILDS` pour les autres, tous deux dans les intents par défaut de
  NetCord. Sans `GUILD_SCHEDULED_EVENTS`, une session a encore `guild_scheduled_events` dans `GUILD_CREATE` (hypothèse : à
  confirmer, UR-239).
- **Vue** : l'état ne met pas en file le fait d'un événement dont le bot ne voit pas le salon (SE4, SE15) ; ceux d'une
  scène passent toujours (SI8). Les deux ne vont donc **pas** par paires : un événement de stage démarré dans un salon non vu
  donne `STAGE_INSTANCE_CREATE` seul. Un événement externe est vu de tous.
- **Vue perdue ou rendue** : aucun event ne le dit pour les événements planifiés, au contraire des fils. Un événement créé
  pendant que le salon était caché n'est annoncé qu'à son prochain changement, par un `_UPDATE` sans `_CREATE` ; un
  événement supprimé pendant ce temps reste dans le cache de NetCord. Même règle si un `PATCH` change le salon : l'état
  juge le seul salon d'arrivée (cas que le bot ne peut pas provoquer, la route exigeant ses permissions des deux côtés).
- **Ordres**, tous fixés par l'état : scène puis événement quand l'un entraîne l'autre (SI6) ; **à l'inverse** à la
  suppression d'un salon, les `GUILD_SCHEDULED_EVENT_DELETE` (événements terminés compris, par ID) puis
  `STAGE_INSTANCE_DELETE`, avant `CHANNEL_DELETE` (SE11, SI9). Aucun `MESSAGE_CREATE` de type 27, 28, 29 ou 31
  n'accompagne une scène (SI10).
- **Échéance d'un événement externe** (SE12) : comme la fin d'un sondage (« Sondages »). Avancer l'horloge puis appeler
  `FlushAsync` ne dispatche rien ; il faut une opération REST ou un geste du seed entre les deux. Une session qui
  s'identifie après l'heure voit l'événement `ACTIVE` dans `GUILD_CREATE`, sans event ; celles déjà connectées reçoivent
  l'`_UPDATE`.
- **NetCord** : `Guild.ScheduledEvents` et `Guild.StageInstances` de son cache suivent `GUILD_CREATE` puis les events ; il ne
  retire un événement qu'au `_DELETE`, un événement terminé ou annulé y reste donc. Il ne lit ni
  `guild_scheduled_event_id` d'une scène, ni `guild_scheduled_event_exceptions` : à vérifier sur la frame
  (`discord.Recorded.GatewayFrames`).

Hypothèses SE4, SE10 à SE12, SE14 à SE16 (UR-239), SI5, SI6, SI8 à SI10 (UR-240) :
[`rest-validation.md`](rest-validation.md), section de même nom.

Tests : `ScheduledEventDispatchTests`, `StageInstanceDispatchTests` ; `ChannelVisibilityTests` (salon non vu, vue rendue) ;
`GuildCreateTests` (les deux tableaux, `Interaction.Guild`) ; `ShardedGatewayClientTests` (trois shards) ; hors de `Gateway/`,
`Facade/SeedScheduledEventTests` et `ScheduledEventAndStageEventsConformanceTests` (formes jugées contre la spec).

### Auto-modération (`AutoModerationDispatches`)

| Dispatch | `d` |
| --- | --- |
| `AUTO_MODERATION_RULE_CREATE`, `_UPDATE`, `_DELETE` | l'objet de la route, par `AutoModerationWire.ToRule` et `FakeDiscordJsonContext` ; le `_DELETE` porte la règle telle qu'elle était |
| `AUTO_MODERATION_ACTION_EXECUTION` | `guild_id`, `action` (`type`, `metadata` ; `AutoModerationWire.ToAction`), `rule_id`, `rule_trigger_type`, `user_id`, `channel_id` (celui du fil dans un fil), `message_id` (omis si la règle bloque le message), `alert_system_message_id` (omis hors de l'action 2), `content`, `matched_keyword`, `matched_content` (ces deux-là `null` quand le test ne les donne pas) : `AutoModerationActionExecutionPayload` |

- **Intents** : `AUTO_MODERATION_CONFIGURATION` pour les règles, `AUTO_MODERATION_EXECUTION` pour les exécutions, tous deux
  dans les intents par défaut de NetCord.
- **`MANAGE_GUILD`** (AM9, documenté) : l'état ne met pas en file un fait d'auto-modération sans elle ; aucun filtre ici. La
  vue du salon n'est **pas** une condition : un bot qui a `MANAGE_GUILD` reçoit l'exécution, `content` compris, d'un salon
  qu'il ne voit pas, sans le `MESSAGE_CREATE` du message (hypothèse : à confirmer, UR-241). À l'inverse, sans
  `MANAGE_GUILD`, il reçoit le message, l'alerte et le timeout, sans l'exécution.
- **`MESSAGE_CONTENT`** : l'exécution est un `GatewayDispatch.Shaped`. Sans l'intent, `content` et `matched_content` valent
  `""` (documenté, `change-log.mdx`, « Message Content in Auto Moderation events »), même quand le test n'a pas donné
  `matched_content` (hypothèse, AM10). **Exception** : un contenu qui nomme le bot (`<@id>`, `<@!id>`,
  `MessageContentAccess.NamesInContent`) reste entier pour toute session, comme dans le `MESSAGE_CREATE` du même message ;
  `gateway.mdx` (« Message Content Intent ») vise tous les champs saisis par un utilisateur, sans citer cet event : à
  confirmer (UR-241). `matched_keyword`, un mot de la règle, reste. L'alerte de type 24 et le message non bloqué passent par
  `MessageDispatches.WriteMessage`, sans cas particulier : sans l'intent, l'alerte d'un tiers perd ses `embeds`.
- **Ordres**, fixés par l'état : `MESSAGE_CREATE` du message non bloqué, puis par action, par type croissant quel que soit
  l'ordre de la règle, l'effet (`MESSAGE_CREATE` de l'alerte, `GUILD_MEMBER_UPDATE` du timeout) avant son
  `AUTO_MODERATION_ACTION_EXECUTION` (AM10, AM12). Une action qui n'a rien fait (timeout du propriétaire, salon d'alerte
  supprimé) n'a pas d'exécution.
- **Déclenchement** : seulement par le seed, `TriggerAutoModeration` ; un message ordinaire, même filtré par une règle, ne
  dispatche que son `MESSAGE_CREATE`.
- **`GUILD_CREATE`** ne porte aucune règle ; NetCord n'a pas de cache pour elles.

Hypothèses AM8, AM10 à AM12 (UR-241) : [`rest-validation.md`](rest-validation.md), section de même nom.

Tests : `AutoModerationDispatchTests` ; `ChannelVisibilityTests` (avec et sans `MANAGE_GUILD`, salon non vu) ;
`ShardedGatewayClientTests` (trois shards) ; `AutoModerationEventsConformanceTests` (règles des cinq déclencheurs et actions
jugées contre la spec, champs de l'exécution contre la table des docs).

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
   en cours), sauf une connexion dépossédée (« `RESUME` ») ;
3. par provider : reconnexion attendue après un close ou un op 7 du fake (« Reconnexion due »). Sans elle, la
   Gateway semblerait au repos entre l'`Abort` de NetCord et l'ouverture de sa nouvelle connexion. Elle cesse aussi
   quand NetCord renonce (client fermé, échec : « Fin de la tentative ») ; la barrière rend alors la main, et
   `WaitForReadyAsync` dit que le client n'est pas prêt.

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
Une requête à une route à jeton retenue pendant une livraison HTTP ([`hosting.md`](hosting.md), « Livraison en cours »)
n'est pas vue par `FlushAsync`, qui n'en dépend pas : son handler tourne dans le serveur web, pas dans un dispatch.

**Appel depuis un handler : non pris en charge** (`FlushAsync`, `WaitForReadyAsync`, `DispatchAsync`). La boucle
de lecture de NetCord (`WebSocketClient.ReadAsync`) exécute le handler jusqu'à sa première vraie suspension, sans
attendre la suite (`HandleMessageReceived` est `async void`). D'où deux cas :

- bloquer (`.Result`, `.Wait()`) dans cette première partie ne rend jamais la main, sauf annulation du jeton : le
  client ne revient pas dans `ReceiveAsync`, que la barrière attend (déduit du code, non testé) ;
- attendre (`await`) n'interbloque pas : le handler se suspend, NetCord reprend sa lecture et la barrière se
  termine. Mais une barrière en cours n'attend plus la suite de ce handler (testé pour `DispatchAsync` :
  `DispatchAsync_AwaitedInAHandler_TheOuterDispatchDoesNotWaitForIt`).

**`FakeGatewayServer.EnsureInteractionReceiver(ulong? guildId)`** (interne, synchrone), appelé par
`FakeDiscordInteractions.DispatchAsync` avant de créer une interaction de voie `Gateway`, vérifie qu'une session
**prête** la recevrait. Sous `Gate` :
`ObjectDisposedException` si le fake est fermé, pompe, relance de la panne de pompe, puis cherche une session
`IsReady` (ni terminée ni détachée) qui possède `guildId` (`OwnsGuild` ; nul : shard 0). Ni intent ni adhésion
n'entrent en compte. Il ne prend le verrou de l'état pour rien d'autre que ce que fait la pompe et ne committe
rien ; l'appelant ne doit pas tenir le verrou de l'état.

- « Prête » est le critère d'`IsSessionReady`, donc de `WaitForReadyAsync`, vu du fake : vrai dès l'`IDENTIFY`
  accepté, même si le client n'a pas encore lu `READY` (le dispatch le suit dans la file) ; faux dès qu'un close
  est en file, même non lu.
- Sinon `InvalidOperationException`. Aucune session prête : « No gateway client is ready to receive the
  interaction. Connect a client with CreateGatewayClient() (or CreateShardedGatewayClient()), call StartAsync and
  await discord.Gateway.WaitForReadyAsync(client) before dispatching the interaction. » Des sessions prêtes, mais
  pas sur ce shard : « No ready gateway client covers the shard of the guild {id}: the ready shards are 1 of 2. »
  (ou « …covers shard 0, which receives the interactions of private channels… »), suivi du même conseil.
- **Course.** La réponse ne vaut que sous `Gate`, relâché au retour : une session peut se perdre entre le contrôle
  et le commit. L'interaction existe alors sans être reçue. Session détachée : le dispatch est conservé, un
  `RESUME` le rejoue. Session terminée, ou nouvelle session identifiée après le commit (`Bound` au moins égal au
  numéro du fait) : jamais reçu. La barrière rend la main quand même, et la photographie montre une interaction
  sans réponse. Un test qui ferme son client pendant qu'il dispatche est le seul à voir ce cas ; le contrôle
  n'essaie pas de l'empêcher.

## Journal des frames

`FakeGatewayServer.Frames` (`GatewayFrameJournal`, un par fake, jamais remis à zéro) garde une
`GatewayFrameEntry` par frame, dans les deux sens, close compris (ADR 0009, § 10). Il est **interne** :
les tests du dépôt le lisent par `discord.GatewayServer.Frames.Snapshot()` pour les octets bruts, `s` ou le
libellé d'un close. Sa **projection** est publique, `discord.Recorded.GatewayFrames` (« Projection publique »,
plus bas). Il est distinct du journal REST (`RestJournal`, `Recorded.Requests`) et n'est ni une source d'état ni
une barrière.

| Sens (`GatewayFrameDirection`) | Moment de l'ajout | Où |
| --- | --- | --- |
| `FromClient`, message | message complet (`EndOfMessage`), avant son traitement ; aussi quand un close est en cours et que le message est ignoré | `FakeGatewayServer.OnMessageUnderLock` |
| `FromClient`, close | `CloseAsync` du client, avant la fin de la connexion ; `Abort` et `Dispose` n'envoient pas de frame, donc pas d'entrée | `FakeWebSocketConnection.CloseAsync` |
| `ToClient` | écriture dans la file sortante, lue ou non par le client ; rien pour une frame écartée après un close | `FakeWebSocketConnection.EnqueueUnderLock` |

- **Champs** : `ConnectionNumber`, `SessionId` (session liée au moment de l'ajout : nul pour `HELLO`, pour
  l'`IDENTIFY` ou le `RESUME` qui lie la session, sur une connexion dépossédée, et pour tout ce que le
  client envoie après un close du fake ; un second `IDENTIFY`, refusé en 4005, porte la session ; un close
  du fake porte celle qu'il détache ou termine), `Direction`, `Opcode`, `EventName` (`t`) et `Sequence`
  (`s`) d'un dispatch, `Json` (le message entier, enveloppe comprise), `IsReplay`, `CloseCode`,
  `CloseDescription`.
- **Ordre.** Une écriture se fait sous `Gate` : l'ordre des entrées est celui des transitions. Le close
  4012 retenu entre au moment où il est mis en file, donc **après** l'`IDENTIFY` ignoré qui le libère.
- **Session détachée.** Un dispatch qu'elle conserve n'est écrit sur aucune connexion : il n'entre qu'au
  rejeu, avec `IsReplay`. Un dispatch déjà reçu puis rejoué a deux entrées, la seconde marquée.
  `RESUMED` n'est pas un rejeu.
- **Message que le fake ne décode pas** (plus de 4 096 octets, JSON illisible, texte ou binaire) : `Opcode` et
  `Json` nuls, car rien n'y serait masqué à coup sûr. Un JSON valide sans `op` entier garde son `Json`. Un
  nom que le masquage ne peut pas comparer à `token` (surrogate isolé, que l'analyseur accepte) rend `Json`
  nul pour la même raison, mais le message garde son `Opcode` et est traité ; un nom écarté avant
  déséchappement, comme `"x\ud800"`, garde son `Json`.
- **Masquage** (`GatewayFrameRedaction.MaskTokens`) : la valeur de **toute** propriété `token`, quels que
  soient l'opcode, la profondeur et le type, devient `"[redacted]"` (`RestRedaction.Mask`) : un `IDENTIFY` mal
  formé ne révèle pas le jeton non plus. Un `token` nul est gardé, il explique le refus. Les autres octets
  restent tels qu'envoyés. Deux niveaux :
  - à l'**enregistrement**, les seuls messages du client : le jeton du bot n'entre jamais dans le journal. Les frames
    du fake y restent en clair : aucune ne porte le jeton du bot, mais celle d'`INTERACTION_CREATE` garde le `token` de
    l'interaction (`d.token`), et celle d'un `Dispatch` tout ce que le test y a mis ;
  - à la **projection**, les deux sens : aucun `token` n'est lisible par l'API publique.
- **Détachement.** L'entrée est immuable ; `Json` est le tableau écrit une fois par `GatewayFrames`
  (partagé avec la file et la session, jamais modifié) ou la copie du message reçu. `ReadPayload()`
  l'analyse à la demande et rend un `JsonElement` neuf : la pompe ne paie aucune analyse.
- **Verrou feuille** propre au journal, pris en dernier, sous lequel rien d'autre n'est pris ni appelé.
  `Snapshot()` et `SnapshotFrom(start)` (les entrées à partir d'un index) ne prennent que lui et rendent une copie :
  une lecture n'attend jamais `Gate`.

### Projection publique

Décision et signatures : [amendement 12D](../adr/0012-agnostic-assertions.md#amendement-12d--journal-des-frames-gateway-et-ses-assertions)
de l'ADR 0012 (forme de l'API et masquage : UR-157). `discord.Recorded.GatewayFrames` (`DiscordRecording`) rend des
`RecordedGatewayFrame` ; les assertions qui les lisent sont décrites dans [`assertions.md`](assertions.md),
« Assertions sur les frames Gateway ».

**Une frame** : `RecordedGatewayFrame.From(entry)`, qui ne lève jamais, quoi que le client ait envoyé.

| Propriété | Valeur |
| --- | --- |
| `Direction`, `EventName`, `IsReplay`, `CloseCode`, `ConnectionNumber`, `SessionId` | ceux de l'entrée |
| `Opcode` (`GatewayOpcode?` de NetCord) | celui de l'entrée s'il est dans `[0, 255]`, converti sans contrôle d'appartenance (31 et 43, absents de l'énumération, restent lisibles) ; `null` sinon : close, message non décodé ou sans `op` entier, `op` hors de l'octet |
| `Data` (`JsonElement?`) | le `d` masqué et détaché (`Clone`), voir ci-dessous |
| `Sequence`, `CloseDescription` | ceux de l'entrée ; **internes**, pour les messages d'échec |

`Data` est lu ainsi, dans cet ordre :

1. `Json` nul (close, message non décodé, nom de propriété illisible) ⇒ `null` ;
2. `MaskTokens`, **dans les deux sens** : une frame du client l'est déjà, mais la garantie publique ne dépend alors d'aucun
   autre chemin. Nom illisible ⇒ `null`. C'est le seul cas d'un dispatch sans `Data`, et seul un `Dispatch` du test y mène
   (nom écrit avec un surrogate isolé échappé, `"\ud800"`) ;
3. racine qui n'est pas un objet, ou sans membre `d` ⇒ `null` ; le membre est lu par `TryGetMember`, qui saute un nom
   illisible ;
4. `d: null` ⇒ un `JsonElement` de genre `Null`, comme `RecordedRestRequest.RequestBody`.

Le JSON est celui de l'émetteur : NetCord écrit les IDs de ses commandes (`guild_id` d'un op 4 ou 8) en **nombres**, le fake
les siens en chaînes. Un jeton écrit ailleurs que dans une propriété `token` (contenu d'un message, URL) n'est pas masqué.

**La photographie** : `ObjectDisposedException` si le fake est fermé, puis, sous le `_gate` de `DiscordRecording`,
projection des entrées nouvelles (`SnapshotFrom(_projectedFrames.Count)`) et copie de la liste, le mécanisme de `Requests`.

- **Identité** : une entrée est projetée une fois ; toutes les photographies rendent la même instance.
- **Ordre** : celui du journal, donc des transitions du serveur, les deux sens mêlés.
- **Verrous** : `_gate`, puis le verrou feuille du journal ; jamais `Gate`. La lecture est permise depuis un handler et
  pendant qu'une barrière attend.
- Une liste déjà prise reste lisible après `DisposeAsync`. Rien n'attend : un test appelle `FlushAsync` avant de lire.

## Fabriques

`GatewayClientFactory` est la seule source des règles de branchement d'un client Gateway, `RestClientFactory`
([`rest-pipeline.md`](rest-pipeline.md)) celle de la configuration REST, celle d'un client Gateway comprise. Chacune
construit une configuration neuve par client ; celle de l'appelant n'est pas modifiée. `FakeDiscord` publie ces
configurations (« API de branchement », plus bas) et ses propres fabriques les emploient : `CreateGatewayClient(c)` est
`new GatewayClient(Token, CreateGatewayClientConfiguration(c))`, de même pour `CreateShardedGatewayClient` et
`CreateRestClient`.

| Propriété | Règle |
| --- | --- |
| `WebSocketConnectionProvider`, `Compression` (`UncompressedGatewayCompression`), `Hostname` | toujours ceux du fake (provider neuf par client, par shard pour un client shardé) |
| `RestClientConfiguration` | `Hostname`, handler et `NoWaitRateLimitManager` neufs du fake ; `Version`, `DefaultRequestProperties` de l'appelant ; `Logger` : le sien, sinon (client simple) le `Logger` du client s'il est aussi un `IRestLogger` |
| `Logger` | `FakeGatewayLogger` autour de celui de l'appelant (nul admis), voir « Journal du client » |
| `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` | ceux de l'appelant, sinon `ImmediateReconnectStrategy`, `NullRateLimiterProvider.Instance`, `TimeProviderLatencyTimer` |
| `DefaultMessageProperties`, `Version`, `CacheProvider`, `Intents`, `ConnectionProperties`, `LargeThreshold`, `Presence`, `Shard` | ceux de l'appelant |

Client shardé : mêmes règles par fabrique. `TotalShardCount` : celui de l'appelant ; sinon 1 si
`ShardRange` est absent (NetCord n'appelle pas `GET /gateway/bot` : amendement 09C, point 15) ; sinon
nul, et le constructeur de NetCord lève `InvalidOperationException`, comme en production : il exige
`TotalShardCount` avec `ShardRange` et ne le demande pas à Discord. `MaxConcurrency` :
celui de l'appelant, sinon `TotalShardCount` (un seul lot, donc pas de 5 s réelles). Un
`MaxConcurrency` explicite inférieur au nombre de shards coûte 5 s réelles par lot. Un test de
garde (`GatewayConfigurationTests`) compare les propriétés publiques des trois configurations
NetCord à la liste connue.

Propriété : l'appelant possède le client (`using`) et le libère avant le fake. `FakeDiscord.DisposeAsync`
appelle `FakeGatewayServer.Close()` : connexions coupées sans close, sessions terminées, barrières
en attente échouées en `ObjectDisposedException`, abonnement libéré hors de `Gate` ; idempotent.

### API de branchement

Décision : [ADR 0010](../adr/0010-hosting-integration.md), § 1 et § 2. Membres publics de `FakeDiscord` pour un client que
le fake ne construit pas lui-même (host, test). Le package Hosting n'a pas d'autre accès au cœur.

| Membre | Rend |
| --- | --- |
| `Token` (`IEntityToken`) | l'instance de `BotToken` que portent tous les clients du fake ; lisible après la fermeture |
| `PublicKey` | `SigningKey.PublicKey` : `SigningKey` (interne) est l'unique `InteractionSigningKey.ForApplication(ApplicationId)` du fake, calculée à sa première utilisation ; lisible après la fermeture |
| `CreateRestClientConfiguration(c)` | `RestClientFactory.CreateConfiguration`, sans journal de repli : transport du fake, `Version`, `DefaultRequestProperties` et `Logger` de l'appelant |
| `CreateGatewayClientConfiguration(c)` | `GatewayClientFactory.CreateConfiguration` |
| `CreateShardedGatewayClientConfiguration(c)` | `GatewayClientFactory.CreateShardedConfiguration` ; un nombre de shards invalide n'est refusé que par le constructeur du client |

- **Fake fermé** : les trois méthodes lèvent `ObjectDisposedException`. Une configuration obtenue avant donne un client dont
  `StartAsync` lève la même exception.
- **Une configuration par client** : NetCord dispose avec le client la compression et le handler REST reçus, et
  `ExpectedReconnect` est tenu par provider. Une configuration shardée sert à tous les démarrages de son client ; ses
  fabriques vont ensemble (provider, puis stratégie et journal du même shard).
- **Appartenance par l'instance du jeton** (`EnsureOwned`). Un client construit avec un autre jeton de même texte
  s'identifie et reçoit tout, mais `WaitForReadyAsync(client)`, `Disconnect`, `RequestReconnect` et `InvalidateSession` le
  refusent : `ArgumentException`, « The client was not built with the token of this fake: … ». `FlushAsync` et les
  commandes sans client le couvrent.
- **Limite.** L'instance du jeton dit le fake, pas la configuration. Un client construit avec le jeton d'un fake et la
  configuration d'un autre se connecte au second si leurs jetons ont le même texte (c'est le cas de deux fakes par
  défaut). Le premier ne le voit pas, mais accepte son jeton ; comme les identifiants de session sont numérotés par
  fake, il peut le confondre avec un de ses clients.
- **Provider orphelin.** Une configuration qu'aucun client n'utilise (`IOptionsMonitor` peut recréer des options) laisse un
  provider dans la liste du serveur. Il n'a ni connexion ni reconnexion attendue : `DescribeBusyUnderLock` n'en dit rien,
  donc il ne retient aucune barrière et n'apparaît dans aucun message.
- **Configuration du fake rendue au fake** (`CreateGatewayClient(discord.CreateGatewayClientConfiguration())`) : une
  `ImmediateReconnectStrategy` ou un `TimeProviderLatencyTimer` ne sont jamais pris pour ceux de l'appelant, ils sont refaits
  (`OfTheCaller`). Gardée, la stratégie préviendrait le provider de la première configuration, et un client fermé dans
  son handler `Disconnect` bloquerait la barrière. Le `FakeGatewayLogger` de la première est enveloppé une seconde fois, sans
  effet : son provider n'a pas de connexion, seul le second attribue les exceptions.

### Journal du client

NetCord attrape l'exception d'un handler et l'écrit dans le journal du client, au niveau `Error` : c'est le seul endroit
où le fake peut la voir. `FakeGatewayLogger(inner, context, provider)`, un par client ou par shard :

- **`Log`** transmet l'appel **tel quel** au journal de l'appelant, d'abord, puis observe, même si ce journal lève (NetCord
  avale ce qu'il lève). Le fake n'appelle jamais `formatter` et ne lit ni `TState` ni le nom de l'event.
- **Retenu** : exception non nulle, niveau `Error` ou plus, flot marqué d'une interaction, connexion du **même provider**
  (l'erreur d'un autre client, journalisée dans le flot du handler, n'est pas celle de l'interaction), fake ouvert
  (`RestPipelineContext.Interceptions.IsClosed`). Alors `State.RecordInteractionHandlerFault(interaction, session, exception)`
  ([`state.md`](state.md), « Exceptions des handlers »). L'exception d'un handler `Close` que le handler de l'interaction
  déclenche par `client.CloseAsync()` est donc retenue ; celle d'un handler né d'une autre frame ne l'est pas.
- **`IsEnabled`** : celui du journal de l'appelant, `false` sans lui (NetCord ne le consulte pas).
- **Journal REST.** Sans `RestClientConfiguration.Logger`, NetCord prend le `Logger` du client s'il est un `IRestLogger`,
  ce que l'enveloppe masquerait. Client simple : `GatewayClientFactory.CreateConfiguration` passe le journal de l'appelant,
  s'il est un `IRestLogger`, comme `fallbackLogger` de `RestClientFactory.CreateConfiguration`, qui fait ce repli.
  Client shardé : NetCord appelle `LoggerFactory(null)` pour ce seul usage, et reçoit le journal de l'appelant **nu** ; la
  fabrique de l'appelant est appelée autant de fois que sans le fake. Avec un shard, le provider de ce shard est déjà créé
  (même ordre que pour la stratégie de reconnexion, « Connexion en mémoire »).
- **Ordre des échecs.** NetCord attend les tâches des handlers d'un client dans l'ordre d'inscription : l'échec du second
  n'est journalisé qu'après la fin du premier.
- **Garde `PAR-SEAM-04`** : `InteractionHandlerFaultTests.HandlerThrows_AfterARealSuspension_NetCordLogsItInTheFlowOfItsFrame`
  échoue si NetCord ne journalise plus dans le flot de la frame. Non vus : un travail lancé sans être attendu, un flot coupé
  par `ExecutionContext.SuppressFlow()`.

`DispatchAsync` relance ces exceptions, `WaitForAsync` les tardives : [`interactions.md`](interactions.md), « Exceptions des
handlers ».

## Écarts entre le code et l'ADR 0009

Le premier contredit une phrase du § 1, démentie par une observation du vrai Discord, qui l'emporte (UR-061). Les autres
ne changent aucune décision de l'ADR, amendement 09C compris. Le dernier porte sur l'amendement 04D de l'ADR 0004.

| Point | Texte de l'ADR | Code |
| --- | --- | --- |
| Message binaire du client | § 1 : « Un message binaire […] venant du client ferme en 4002 » | lu comme un texte (observé le 2026-12-27, UR-133) ; 4002 seulement si son JSON est illisible |
| `GuildCreated` → `GUILD_CREATE` | « `GuildCreated` aussi » ; la consigne de M3-02 le disait « sans projection » | `GuildCreated` porte une `Projection` (non nulle si et seulement si le bot rejoint dans le même commit), pour que la forme reste unique et que la traduction ne relise pas l'état ; aucun `BotJoinedGuild` n'est publié dans ce cas, le nombre de faits de `CreateGuild` ne change pas |
| Mise en forme par session | « mise en forme propre à la session (`MESSAGE_CONTENT`) » | introduite dès M3-02 pour `large` et `members` de `GUILD_CREATE` (`GatewayDispatch.Shape`) ; `MESSAGE_CONTENT` passe par la même (M3-04) |
| `members` et propriétaire | amendement 04D § 4 de l'ADR 0004 : `GUILD_CREATE` compte le propriétaire dans `member_count` **et** `members` | `member_count` le compte toujours ; `members` ne le liste qu'avec `GUILD_PRESENCES` (sans cet intent, le bot, observé, UR-002, et les membres en vocal, documenté ; à confirmer avec l'intent, UR-084) |

## Hypothèses et observations

| Point | Statut | Renvoi |
| --- | --- | --- |
| `IDENTIFY` sans `intents` ⇒ 4013 | observé, conforme | UR-039 (2) |
| `intents: "1"` ⇒ lu comme le nombre, `READY` | observé le 2026-12-27, conforme | UR-039 (12.i) |
| `intents` de toute autre forme (nul, non entier, négatif, booléen, chaîne non numérique) ⇒ 4013, comme absent | extrapolé, sans étape de sonde | UR-039 (2) |
| ordre des refus : le **shard** précède le jeton et les intents ; `"token": 1` ⇒ op 9 `d: false`, connexion ouverte | observé, conforme | UR-039 (1.a à 1.c, 12.a) |
| jeton faux seul ⇒ 4004, `"x"` compris ; jeton (4004) contrôlé avant `intents` (4013) | observé le 2026-12-27, conforme | UR-039 (1.d, 1.e, 12.c) |
| `token` absent ou nul ⇒ même op 9 que pour un nombre | observé le 2026-12-27, conforme | UR-095 ; UR-039 (12.g, 12.h) |
| `token` objet, tableau ou booléen ⇒ même op 9 | extrapolé, sans étape de sonde | UR-095 |
| `shard` `"0"`, `[0]`, `["0",1]`, `[0,"1"]` ⇒ 4010 | observé, conforme | UR-039 (12.b, 12.d à 12.f) |
| toute autre forme mal formée de `shard` ⇒ 4010 | extrapolé, sans étape de sonde | UR-039 (12) |
| `shard` contrôlé avant le type de `token` ; `intents` inconnus (4013) avant privilégiés (4014) et 4011 | hypothèse (ordre vu : shard avant jeton faux) : à confirmer | UR-039 (1), sans étape de sonde |
| `d` d'`IDENTIFY` = 1 ⇒ op 9 `d: false` | observé le 2026-12-27, conforme | UR-039 (12.j) |
| `d` d'`IDENTIFY` absent ou d'un autre type non objet, `d` de `RESUME` non objet ⇒ op 9 `d: false` | extrapolé, sans étape de sonde | UR-039 (12.j) |
| `seq` = 1.5 ⇒ rejeu puis `RESUMED` ; `seq` = -1 ⇒ op 9 `d: false` | observé le 2026-12-27, conforme | UR-039 (7.c, 7.d) |
| `seq` absent ou illisible ⇒ op 9 `d: false` | extrapolé de `seq` négatif (7.d) : à confirmer | UR-039 (7.e : `seq` absent ; illisible : sans étape) |
| `seq` en chaîne de chiffres ⇒ lu comme le nombre | extrapolé d'`intents`, sans étape de sonde | UR-039 (12.i) |
| `RESUME` avec jeton faux ⇒ op 9 `d: false` | observé, conforme | UR-039 (3.b) |
| `RESUME` d'une session liée à une autre connexion ⇒ transfert et `RESUMED` ; l'ancienne reste ouverte, sans dispatch | observé, conforme ; op 9 tardif sur l'ancienne non imité (cause inconnue) | UR-039 (4.b, 4.c) |
| le même, depuis une connexion qui tient déjà une session ⇒ transfert et `RESUMED`, pas de 4005 | observé le 2026-12-27, conforme | UR-039 (4.i) |
| session que cette connexion tenait : détachée, reprenable | extrapolé : à confirmer | UR-039 (4.l) |
| `RESUME` refusé (jeton faux, session inconnue, `seq` négatif…) sur une connexion liée ⇒ op 9 `d: false`, connexion sans session | extrapolé des refus sur une connexion sans session (3.b, 7.d, 9.a) : à confirmer | UR-039 (4.j : jeton faux ; 4.k : connexion sans session) |
| connexion dépossédée : op 3 accepté, op 1 ⇒ op 11, pas de 4003 | observé le 2026-12-27, conforme | UR-039 (4.h) |
| connexion dépossédée : op 4, 8, 31 et 43 acceptés sans effet ni réponse ; `d` mal formé ⇒ 4001 | extrapolé d'op 3 (4.h) : à confirmer | UR-039 (4.m) ; `d` mal formé : UR-144 |
| connexion dépossédée : `IDENTIFY` accepté | observé après l'op 9 non sollicité ; sans lui, extrapolé | UR-136, UR-039 (4.f) |
| double `IDENTIFY` ⇒ 4005 ; session **non** reprenable ensuite | observé, conforme | UR-039 (5) |
| op 3 et 31 avant `IDENTIFY` ⇒ 4003 ; op 1 ⇒ op 11 | observé, conforme (op 4, 8, 43 non testés) | UR-039 (6) |
| `seq` trop grand ⇒ `RESUMED`, pas de 4007 | observé, conforme (contredit la description de 4007 des docs) | UR-039 (7) |
| `RESUME` valide : `GUILD_CREATE` rejoué puis `RESUMED` avec `s` | observé, conforme | UR-039 (8) |
| `RESUME` de sa propre session sur la connexion liée ⇒ rejeu puis `RESUMED` | observé, conforme | UR-039 (10) |
| `IDENTIFY` accepté sur la connexion qui vient de recevoir un op 9 | observé, conforme | UR-039 (9) |
| `InvalidateSession` : après un op 9 `d: false` non sollicité, `IDENTIFY` accepté sur la même connexion | observé le 2026-12-27, conforme | UR-136 (1), UR-039 (4.f) |
| `InvalidateSession` : après un op 9 `d: true` non sollicité, `IDENTIFY` et `RESUME` acceptés sur la même connexion | hypothèse, étendue des précédents ; ne se provoque pas, sans relance prévue | UR-136 (1) |
| session gardée après 4000 à 4003 et 4008 ; terminée après 4007 et 4009 | documenté : `gateway.mdx`, « Resuming » (« disconnected with a close code that indicates it can reconnect ») ; « start a new session » pour 4007 et 4009 (`opcodes-and-status-codes.mdx`) | — |
| session gardée après un close du **serveur** en 1000, 1001 ou autre code non documenté | hypothèse (ADR 0009, § 3 ; les docs ne disent la session invalidée que pour un 1000 ou 1001 du client) ; ne se provoque pas, sans relance prévue | UR-136 (2) |
| objet sans `op` entier ⇒ 4002 | observé, conforme | UR-039 (11) |
| message binaire sur une connexion `encoding=json` ⇒ lu comme un texte (op 1 ⇒ op 11) | observé le 2026-12-27, conforme | UR-133, UR-039 (14) |
| message binaire au JSON illisible ⇒ 4002 ; tout opcode en binaire, `IDENTIFY` compris, traité comme en texte | extrapolé de l'op 1, sans étape de sonde | UR-133 |
| `?v=9` ⇒ `HELLO` puis `READY` avec `v = 9` | observé, conforme | UR-039 (13), UR-073 |
| `v` autre que 9 et 10 ⇒ 4012 sans `HELLO` | documenté pour le code, forme non observée : à confirmer | UR-039 (13) |
| `compress=uncompressed` accepté par Discord | observé | UR-060 |
| `READY.guilds` = `{id, unavailable: true}` ; `GUILD_CREATE` initial avec `unavailable: false`, `joined_at`, `large`, `owner_id`, `member_count` total, `members` réduit au bot (sans `GUILD_PRESENCES`) | observé le 2026-12-06, conforme | UR-002 (connexion préalable) |
| départ du bot : `GUILD_DELETE` `{id}` sans `unavailable`, **puis** son `GUILD_MEMBER_REMOVE` (docs, `user.mdx`) ; expulsion par un tiers = mêmes dispatchs ; pas de `GUILD_MEMBER_ADD` à l'arrivée du bot | implémenté selon les docs et les hypothèses ; à confirmer (étapes 1 et 2 d'UR-002 non jouées, UR-025 points 5 et 7 sans réponse) | UR-002, UR-025 |
| `GUILD_UPDATE` porte `guild_id` (non documenté, lu par NetCord) | observé le 2026-12-27, conforme | UR-092 |
| suppression d'un salon désigné : `GUILD_UPDATE` (réglage effacé) **avant** `CHANNEL_DELETE` | observé le 2026-12-10 pour le salon système, conforme ; autres réglages : extrapolé | UR-016 |
| ban d'un membre : `GUILD_MEMBER_REMOVE`, `GUILD_BAN_ADD`, purge (`MESSAGE_DELETE_BULK` au-delà d'un message par salon) ; re-ban sans second `GUILD_BAN_ADD` | hypothèse : à confirmer | UR-027 |
| suppression d'un salon : un `INVITE_DELETE` par invitation vivante, avant `CHANNEL_DELETE` ; invitation réutilisée ou expirée : aucun event | hypothèse (docs : « Sent when an invite is deleted », rien sur ces cas) : à confirmer | UR-088 |
| `uses` d'`INVITE_CREATE` toujours 0 | documenté (`gateway-events.mdx`, « Invite Create Event Fields ») | — |
| `role_ids` d'`INVITE_CREATE` omis pour une invitation sans rôle | hypothèse (docs : champ facultatif, sans dire quand) : à confirmer | UR-230 |
| dernière utilisation d'une invitation : `INVITE_DELETE`, puis `GUILD_MEMBER_ADD` | hypothèse (docs muettes) : à confirmer | UR-230 |
| `WEBHOOKS_UPDATE` à la création, à la modification et à la suppression d'un webhook | documenté (`webhook.mdx`, « Fires a Webhooks Update ») | — |
| suppression d'un salon qui a des webhooks : aucun `WEBHOOKS_UPDATE` | hypothèse (`channel.mdx`, « Delete/Close Channel », ne cite que `CHANNEL_DELETE`) : à confirmer | UR-187 (6) |
| webhook déplacé : un `WEBHOOKS_UPDATE` pour l'ancien salon, puis un pour le nouveau ; `PATCH` sans changement : un `WEBHOOKS_UPDATE` | hypothèse : à confirmer | UR-187 (7, 8) |
| suppression d'un rôle porté : un `GUILD_MEMBER_UPDATE` par porteur, puis `GUILD_ROLE_DELETE` | observé le 2026-12-27, conforme ; ordre entre plusieurs porteurs : extrapolé | UR-024 (5) |
| rôle créé par le bot en position 1 sans renumérotation : `GUILD_ROLE_CREATE` seul, aucun `GUILD_ROLE_UPDATE` des voisins | observé le 2026-12-27 (trois fois), conforme | UR-024 (2) |
| `@everyone` déplacé : il reste en 0, sans `GUILD_ROLE_UPDATE` pour lui ; Discord renumérote alors les autres rôles, un `GUILD_ROLE_UPDATE` chacun | observé le 2026-12-27 (une fois) ; renumérotation non reproduite | UR-024 (1) |
| `nonce` de `MESSAGE_CREATE` dans le type JSON envoyé, nombre ou chaîne | observé (message rendu par la route), conforme | UR-011 (8), UR-129 (3) |
| doublon `enforce_nonce` : aucun `MESSAGE_CREATE` | hypothèse | UR-129 (4) |
| `GUILD_MEMBER_UPDATE` du bot lui-même sans `GUILD_MEMBERS` | documenté (`gateway.mdx`, « Caveats ») | — |
| `members` avec `GUILD_PRESENCES` : tous jusqu'à `large_threshold`, au-delà les membres en ligne, en vocal, avec rôle ou pseudo, et le bot | documenté (`gateway-events.mdx`, « Request Guild Members »), non observé : à confirmer | UR-084 |
| `channels` de `GUILD_CREATE` avec `guild_id` (DTO REST réutilisé) | hypothèse : à confirmer | UR-084 |
| op 8 : intents, 100 membres au plus (préfixe, `user_ids`), morceaux de 1 000, `nonce` de 32 octets ; membres en vocal dans `GUILD_CREATE.members` | documenté (`gateway-events.mdx`, « Request Guild Members », « Guild Create ») | — |
| `d` mal formé d'un op 3, 4 ou 8, ou `presence` d'`IDENTIFY` ⇒ 4001 | hypothèse (« an invalid payload for an opcode ») : à confirmer | UR-144 |
| op 8 sans réponse (intent manquant, guilde inconnue, sans le bot ou d'un autre shard) ; pseudo et casse ; `limit` 0 avec un préfixe ; troncature à 100 IDs ; `user_ids` avant `query` ; morceau vide ; ordre par ID | hypothèse : à confirmer | UR-144 |
| op 4 ignoré (guilde ou salon impossible) ou sans changement ⇒ aucun event ; `session_id` = session Gateway ; `suppress` à l'arrivée dans un stage | hypothèse : à confirmer | UR-144 |
| départ d'un salon vocal : avant `GUILD_DELETE` ou `GUILD_MEMBER_REMOVE`, après `CHANNEL_DELETE`, à la fin de la session | hypothèse : à confirmer | UR-144 |
| bot déplacé ou déconnecté par un modérateur : ses `VOICE_STATE_UPDATE` gardent le `session_id` de sa session ; un membre rendu muet, parti puis revenu, revient avec `mute: true` | hypothèse : à confirmer | UR-152 |
| op 3 : aucun `PRESENCE_UPDATE` au bot pour sa propre présence | hypothèse : à confirmer | UR-144 |
| `client_status` : aucune clé de plateforme pour un utilisateur hors ligne | documenté (`gateway-events.mdx`, « Client Status Object » : « If a user is offline or invisible, the corresponding field is not present ») | — |
| `PRESENCE_UPDATE` : `user` réduit à `id`, `activities` toujours présent, objet `client_status` présent même vide (`{}`) hors ligne | hypothèse (docs : seul `id` est garanti) : à confirmer | UR-150 |
| `presences` de `GUILD_CREATE` : objets sans `guild_id`, hors-ligne absents même dans une petite guilde | hypothèse (docs : phrase du champ, citée dans « `GUILD_CREATE` ») : à confirmer | UR-150 |
| `presences` d'un `GUILD_MEMBERS_CHUNK` : objets sans `guild_id` des seuls membres en ligne du morceau, `[]` sans aucun | hypothèse : à confirmer | UR-150 |
| aucun `PRESENCE_UPDATE` à l'arrivée ou au départ d'un membre en ligne | hypothèse : à confirmer | UR-151 |
| `large_threshold` 1 ou 300 ⇒ `READY`, aucun close ; 1 non appliqué tel quel (`large: false` avec 16 membres) | observé le 2026-12-27, conforme | UR-083, UR-039 (15) |
| `large` = `member_count > large_threshold` ; 300 compte pour 250, 1 pour 50 (« ramené » et « ignoré, donc 50 » ne se distinguent pas pour 1) | extrapolé, sans étape de sonde | UR-083 |
| `CHANNEL_*` d'un group DM sous `GUILDS`, sans `guild_id`, `CHANNEL_DELETE` quand le bot quitte | hypothèse (docs : `GUILDS`) : à confirmer | UR-022 |
| `CHANNEL_PINS_UPDATE` : `last_pin_timestamp` toujours présent, `null` sans pin, six décimales et `+00:00` ; `MESSAGE_UPDATE` complet au pin | observé le 2026-12-06, conforme | UR-017 |
| ordre de `MESSAGE_UPDATE` et `CHANNEL_PINS_UPDATE` au pin et au dépin | observé le 2026-12-27 : non stable chez Discord ; le fake garde un ordre fixe, vu dans chaque cas | UR-017 |
| `MESSAGE_CREATE` du message système d'un pin après les deux autres | observé, 9 fois sur 9 | UR-017 |
| suppression d'un message épinglé : `MESSAGE_DELETE` seul, date du salon gardée ; dépin d'un message non épinglé : `CHANNEL_PINS_UPDATE` avec la date recalculée | observé le 2026-12-27 (`null` sans pin restant) ; suppression en masse et purge d'un ban : extrapolé | UR-143 |
| `GUILD_CREATE` : `last_pin_timestamp` absent d'un salon jamais épinglé, `null` d'un salon épinglé puis entièrement dépinglé | observé le 2026-12-27 sur un salon texte (`null` : une fois) ; voix, stage, annonces, et `GUILD_CREATE` d'une arrivée du bot : extrapolé | UR-142 |
| `CHANNEL_UPDATE` : `last_pin_timestamp` absent sans date de pin, même d'un salon entièrement dépinglé | observé le 2026-12-27 ; `CHANNEL_DELETE` et group DM : extrapolé ; `CHANNEL_CREATE` : sans objet, un salon neuf n'a jamais eu de pin | UR-142 |
| dépin dans un salon qui n'a jamais eu de pin : `GUILD_CREATE` garde la clé absente | extrapolé | UR-142 |
| aucun `TYPING_START` pour une saisie dans une catégorie ; un pour un forum, avec `member` | observé le 2026-12-27 (catégorie : une fois) ; media comme un forum : extrapolé | UR-141 |
| éphémères : `MESSAGE_CREATE`/`_UPDATE`/`_DELETE` au bot sous `DIRECT_MESSAGES`, sans `guild_id` ni `member` | documenté pour CREATE/UPDATE (`gateway-events.mdx`, « Messages ») ; `MESSAGE_DELETE` et shard 0 : hypothèse, à confirmer (décision de l'amendement 07B) | UR-044 |
| `INTERACTION_CREATE` sans intent | documenté (`gateway.mdx`, « List of Intents » : absent de la liste, donc envoyé sans intent) | — |
| `INTERACTION_CREATE` d'une guilde sans le bot, sur le shard de cette guilde ; d'un group DM, sur le shard 0 | hypothèse (amendement 07D, § 4) : à confirmer | UR-127 |
| guilde où l'application est installée sans utilisateur bot : `INTERACTION_CREATE` livré, éphémères du bot dispatchés sans guilde ; absente de `READY.guilds`, ni `GUILD_CREATE` ni autre dispatch de guilde, `APPLICATION_COMMAND_PERMISSIONS_UPDATE` compris (l'installation n'est pas une adhésion) | hypothèse (amendement 04L de l'ADR 0004) : à confirmer | UR-135 |
| salon privé sans le bot (DM entre deux utilisateurs, group DM) : `INTERACTION_CREATE` livré (shard 0) et éphémères du bot dispatchés ; aucun autre dispatch (`CHANNEL_CREATE`, message, réaction, pin, réponse publique du bot) | hypothèse (amendement 14B de l'ADR 0014, § 2) : à confirmer | UR-139 |
| `INTERACTION_CREATE` sans `MESSAGE_CONTENT` : `referenced_message` d'un tiers, porté par le message de l'interaction, écrit en entier | hypothèse : à confirmer | UR-128 (j) |
| `TYPING_START`, `MESSAGE_REACTION_ADD` et `MESSAGE_REACTION_REMOVE` du bot lui-même reçus par sa session | observé le 2026-12-27 en guilde, conforme ; DM : extrapolé | UR-089 |
| `burst_colors` absent du `MESSAGE_REACTION_ADD` d'une réaction normale | observé le 2026-12-27 | UR-089 |
| `burst_colors` présent (vide dans le fake) pour une super réaction | documenté (`gateway-events.mdx`, « Message Reaction Add »), couleurs non modélisées | — |
| `emoji.animated` de `MESSAGE_REACTION_ADD`, `_REMOVE` et `_REMOVE_EMOJI` : écrit pour un emoji animé | documenté (`emoji.mdx`, « Custom Emoji Examples ») | — |
| `emoji.animated` omis pour un emoji non animé ou unicode ; `name` et `animated` d'un retrait = ceux gardés par la réaction (emoji existant ; supprimé : ligne suivante) | hypothèse : à confirmer | UR-077 |
| emoji supprimé : `name: null` dans `MESSAGE_REACTION_ADD` et `_REMOVE` | admis par les docs (« may be `null` », `emoji.mdx`) ; toujours `null`, `animated` gardé, nom gardé dans `_REMOVE_EMOJI` : hypothèse, à confirmer | UR-077 |
| `emojis` et `stickers` de `GUILD_CREATE` et `GUILD_UPDATE` : tous ceux de la guilde, par ordre de création, sans `user` | hypothèse : à confirmer | UR-081 |
| `GUILD_EMOJIS_UPDATE`, `GUILD_STICKERS_UPDATE` : liste complète | documenté (`gateway-events.mdx`, « Guild Emojis Update », « Guild Stickers Update ») | — |
| les mêmes : un event par mutation, éléments sans `user`, aucun `GUILD_EMOJIS_UPDATE` à la suppression d'un rôle qui restreint un emoji | hypothèse : à confirmer | UR-081 |
| `mentions[].member` partiel pour un mentionné membre de la guilde, absent sinon | documenté (« Message Create Extra Fields ») | — |
| sans `MESSAGE_CONTENT` : champs vidés, `poll` omis ; lisibles : message du bot, DM, mention, réponse qui notifie, cible d'une commande de message | documenté (`gateway.mdx`, « Message Content Intent » ; `message.mdx` ; `you-might-not-need-a-privileged-intent.mdx`) | — |
| sans `MESSAGE_CONTENT` : `referenced_message` jugé pour lui-même, cible d'une commande lisible dans la réponse, `message_snapshots` jugés comme leur porteur, mention de rôle ou `@everyone` insuffisante, group DM lisible comme un DM (les docs disent « DMs with the app »), réponse à une réponse d'interaction lisible si son contenu nomme le bot | hypothèse : à confirmer | UR-128 |
| message d'un webhook de l'application lisible sans `MESSAGE_CONTENT` ; `MESSAGE_REACTION_ADD` sans `message_author_id` sur le message d'un webhook | hypothèse : à confirmer | UR-187 |
| déplacer un salon sous une catégorie : `CHANNEL_UPDATE` du salon **puis** de la catégorie | observé le 2026-12-10 ; reproduit : l'état publie deux `ChannelUpdated` ([`state.md`](state.md)), traduits sans règle propre | UR-009 |
| aucun `CHANNEL_UPDATE` de catégorie pour l'ancienne catégorie, la sortie d'une catégorie, un `parent_id` inchangé, un déplacement par le lot de positions ou la création sous une catégorie | hypothèse : à confirmer | UR-178 |
| salon non vu : dispatché masqué dans `GUILD_CREATE`, `CHANNEL_CREATE`, `CHANNEL_UPDATE`, `CHANNEL_DELETE` (nom, drapeau, un overwrite ; `id`, `type`, `position`, `parent_id` gardés) ; `CHANNEL_UPDATE` complet au retour de la vue, catégorie parente comprise ; interactions en clair | documenté (`channel.mdx`, « Obfuscated Channels » ; `change-log.mdx`) | — |
| le même : `CHANNEL_UPDATE` masqué à la **perte** de la vue ; valeur des autres champs réduits ; après l'event de la cause, par ID croissant, catégories en dernier | hypothèse : à confirmer | UR-214 |
| salon non vu : aucun event de message, réaction, vote, pin ou saisie, réponse publique du bot à une interaction comprise ; `VOICE_STATE_UPDATE` et `WEBHOOKS_UPDATE` envoyés | hypothèse : à confirmer | UR-214 |
| `GUILD_BAN_*` réservés à `BAN_MEMBERS` ou `VIEW_AUDIT_LOG`, `INVITE_*` à `MANAGE_CHANNELS` dans le salon | documenté (`gateway-events.mdx`) ; valeur jugée au moment du fait : hypothèse | UR-210 |
| op 4 vers un salon plein sans `MOVE_MEMBERS` : ignoré ; sans `CONNECT` : ignoré, sans close | limite documentée (`voice-connections.mdx`) ; le reste : hypothèse | UR-210 |
| `THREAD_DELETE` réduit à quatre champs ; `newly_created` à la création seule ; `THREAD_MEMBER_UPDATE` au désarchivage ; `member` sans `id` ni `user_id` dans `GUILD_CREATE.threads` ; `THREAD_MEMBERS_UPDATE` du retrait du bot | documenté (`gateway-events.mdx`, `threads.mdx`, `channel.mdx`) | — |
| ordre des events à la création d'un fil (T5) | hypothèse : à confirmer | UR-204 |
| bot ajouté : `THREAD_CREATE` avant `THREAD_MEMBERS_UPDATE` (T32) ; listes vides omises ; aucun event de fil quand un membre quitte la guilde (T22) | hypothèse : à confirmer | UR-205 |
| envoi dans un fil archivé, renommage : ordre des events (T16, T19) ; auteur d'un renommage ou d'un pin | hypothèse : à confirmer | UR-206, UR-221, UR-223 |
| fil supprimé : `THREAD_DELETE` seul ; salon parent supprimé : aucun `THREAD_DELETE` (T21) | hypothèse : à confirmer | UR-207 |
| fil non vu : aucun event, sauf le retrait du bot ; aucun event de fil à la perte de la vue ; `THREAD_LIST_SYNC` au gain | documenté (`threads.mdx`, « Details about Thread Access and Syncing ») | — |
| `THREAD_LIST_SYNC` : après les `CHANNEL_UPDATE` ; envoyé sans aucun fil actif ; aussi pour `MANAGE_THREADS` gagné ; `threads` sans `member` | hypothèse : à confirmer | UR-228 |
| bot ajouté à un fil dont il ne voit pas le parent : aucun event | hypothèse (docs contradictoires) : à confirmer | UR-228 |
| `MESSAGE_POLL_VOTE_ADD`, `_REMOVE` : champs, intents, un event par réponse votée | documenté (`gateway-events.mdx`, « Message Poll Vote Add », « Message Poll Vote Remove » ; `gateway.mdx`, « List of Intents ») | — |
| les mêmes : envoyés sans `MESSAGE_CONTENT`, aucun `MESSAGE_UPDATE` pour un vote (P20), tus dans un salon non vu (P21) | hypothèse : à confirmer | UR-233 |
| fin d'un sondage : un seul `MESSAGE_UPDATE`, puis le `MESSAGE_CREATE` de type 46, par la route comme à l'échéance (P12, P22) | `MESSAGE_UPDATE` documenté (`poll.mdx`) ; unicité, ordre et échéance : hypothèse, à confirmer | UR-233 |
| `GUILD_SCHEDULED_EVENT_*`, `STAGE_INSTANCE_*` : objets, champs des inscriptions, intents | documenté (`gateway-events.mdx`, « Guild Scheduled Event Create » et suivants, « Stage Instance Create » et suivants ; `gateway.mdx`, « List of Intents ») | — |
| événement planifié : sans `user_count` ; tu dans un salon non vu, sans event quand la vue change ; aucun `_UPDATE` pour une inscription ; `_UPDATE` à chaque échéance d'un externe ; terminés absents de `GUILD_CREATE` ; `guild_scheduled_events` écrit dans `GUILD_CREATE` même sans l'intent `GUILD_SCHEDULED_EVENTS` ; `creator` (docs : `creator?`) toujours écrit ; `_DELETE` avant `CHANNEL_DELETE` | hypothèse : à confirmer | UR-239 |
| scène : event avant celui de son événement, sauf à la suppression du salon ; dite même d'un salon non vu ; aucun message système | hypothèse : à confirmer | UR-240 |
| `AUTO_MODERATION_*` : objet de la règle, champs de l'exécution et leurs omissions, intents, `MANAGE_GUILD`, `content` et `matched_content` vides sans `MESSAGE_CONTENT` | documenté (`gateway-events.mdx`, « Auto Moderation » ; `gateway.mdx`, « List of Intents » ; `change-log.mdx`, « Message Content in Auto Moderation events ») | — |
| exécution d'une règle : une par action, par type croissant, après l'effet de l'action et le message ; sans `MESSAGE_CONTENT`, contenu entier s'il nomme le bot (exception générale de `gateway.mdx`), et `matched_content` à `""` là où il serait `null` ; envoyée pour un salon non vu ; aucune pour une action sans effet | hypothèse : à confirmer | UR-241 |
| `GUILD_AUDIT_LOG_ENTRY_CREATE` : l'entrée et `guild_id`, intent, `VIEW_AUDIT_LOG` | documenté (`gateway-events.mdx`, « Guild Audit Log Entry Create » ; `gateway.mdx`, « List of Intents ») | — |
| le même : après les events du geste (AL14) | hypothèse : à confirmer | UR-245 |
| le même : `VIEW_AUDIT_LOG` jugée au moment du fait, perdue pendant un timeout | hypothèse : à confirmer | UR-210 |

## À implémenter

- **M4-REST-08F** : tests de `GUILD_AUDIT_LOG_ENTRY_CREATE` à compléter avec le dernier lot de l'état, sans code dans la
  Gateway (dernier paragraphe de « Journal d'audit »).

Les events non produits sont marqués † dans la table des intents.

## Tests

`tests/Enx.NetCord.Testing.Tests/Gateway/` : `FakeWebSocketConnectionTests`,
`GatewayHandshakeTests` (dont la garde « dispose sans `CloseAsync` » et un handler de `Ready`
qui enchaîne des appels REST), `GatewayCloseCodeTests`, `GatewaySessionProtocolTests` (protocole observé d'UR-039 :
v9, ordre des refus d'`IDENTIFY`, `token` non chaîne, `d` non objet, formes d'`intents` et de `seq`, `RESUME` d'une session
détachée, liée ailleurs ou liée ici, accepté ou refusé sur une connexion qui en tient une autre, commandes d'une
connexion dépossédée et barrière ; chaque cas extrapolé y est marqué « extrapolated » ou « hypothesis »), `GatewayCommandTests` (réaction de NetCord à chaque
close code, op 7, op 9 ; envoi qui croise un close ; events manqués rejoués une fois ; cibles : un client, tous, un shard,
session transférée ; refus ; barrière quand le client ferme au lieu de se reconnecter), `GatewayDispatchCommandTests`
(`Dispatch` : event typé, `UnknownEvent`, octets de la frame, jonction vocale achevée, état inchangé, intents, shards, ordre
avec les faits, appel depuis un handler, rejeu, `d` illisible, refus), `GatewayReconnectBarrierTests`
(client fermé, abandonné ou libéré dans un handler de la coupure, un shard sur trois, fermeture juste après une commande,
reconnexions en série et imbriquées, `BeginReconnect`/`EndReconnect` pas à pas, stratégie de l'appelant), `GatewayPumpTests`, `GatewayPumpFailureTests`,
`GatewayBarrierTests`, `GatewayConfigurationTests` (garde de dérive ; journal de l'appelant : appels transmis, journal REST),
`InteractionHandlerFaultTests` (exception d'un handler gardée avec son interaction : suspension, deux clients, shards, close en
file, rejeu, handler `Close`, autre event, `Dispatch`, sans journal, fake fermé ; marque de flot), `GatewayOptionsTests`,
`CreateGatewayClientTests`, `ClientBuiltByTheCallerTests` (API de branchement : clients construits par le test, configuration rendue
au fake, providers orphelins, jetons étrangers, deux fakes, fake fermé ; `Token`, `PublicKey` et la configuration REST :
`../Facade/FakeDiscordWiringTests`), `ShardedGatewayClientTests` (`READY` par shard, un dispatch par domaine sur trois
shards, `num_shards` différents en même temps, deux sessions sur un shard, `ShardRange`, aucun
`GET /gateway/bot` ; les routes : `../Rest/Gateway/GatewayRoutesTests`), `GuildCreateTests` (initiaux, forme brute
observée, emojis de la guilde, événements planifiés et scènes, `last_pin_timestamp` par salon, arrivée du bot, intents, `GUILD_PRESENCES` et `large_threshold`, `presences` selon l'intent et la taille, rejeu, shards),
`RequestGuildMembersTests` (op 8 : morceaux, bornes, intents, `presences` par morceau, par ID et par préfixe, shards, deux
sessions, rejeu, fait committé juste avant, forme brute, `d` mal formé), `PresenceDispatchTests` (`PRESENCE_UPDATE` d'un
tiers : forme brute par statut, activités et plateformes, cache, intent absent ou désactivé, trois shards, guilde sans le bot,
arrivée et départ en ligne, rejeu), `VoiceStateDispatchTests` (op 4 du bot, fin de l'état vocal, session périmée remplacée ou invalidée,
`JoinVoiceChannelAsync`), `VoiceStateThirdPartyTests` (tiers mis en
vocal par le seed : retrait, ban, salon supprimé, `members` de `GUILD_CREATE` ; `SetVoiceState` appelée directement
pour ses refus et un changement de session), `PresenceUpdateTests` (op 3, `presence` d'`IDENTIFY`,
op 31 et 43 ignorés),
`ChannelDispatchTests` (salons de guilde et cache NetCord, catégorie supprimée, group DM brut, DM 1:1 et
retrait d'un destinataire sans dispatch, pins bruts et intents, saisie, dont catégorie muette et forum), `ThreadDispatchTests`
(les cinq events de fils et le cache, formes brutes, ordres, entrée et départ du bot, avec et sans `GUILD_MEMBERS`, fil
privé, archivage paresseux, `GUILD_CREATE.threads`, parent supprimé, rejeu, shards), `MessageDispatchTests` (forme
brute avec `member` et mentions partiels, réponse citée, doublon `enforce_nonce`, `tts` d'une mise à jour, message de webhook édité, pin, suppressions, intents
de guilde et de DM, éphémères, shards), `MessageContentTests` (deux sessions, forme brute, chaque exception,
édition qui retire la mention, réponses, dont celle d'un tiers à une réponse d'interaction (Components V2 comprise), messages de webhook, message cité, forward, rejeu,
privilégié désactivé ; hors de `Gateway/`, pour cette réponse d'un tiers : `State/InteractionResponseReplyStateTests`, fait
gardé par l'état, et `Rest/Messages/InteractionResponseReplyContentTests`, lectures REST et `160014`), `EventIntentsTests`
(table comparée à la liste des docs, events non listés, cas du bot lui-même), `ReactionDispatchTests` (dont
`animated` d'un emoji animé ou non et `name` nul d'un emoji supprimé, bruts et lus par NetCord, `BurstColors` nul d'une réaction normale et `message_author_id` absent pour un message de webhook),
`PollDispatchTests` (votes en guilde, en DM et dans un fil, forme brute, intents avec et sans `MESSAGE_CONTENT`, fil privé, rejeu ;
fin par la route, par le seed et à l'échéance ; session neuve après une échéance ; l'exemple de l'ADR 0021),
`ScheduledEventDispatchTests` (cycle de vie et cache, forme brute comparée à la route, statuts, échéances d'un externe et
session neuve, salon supprimé, inscriptions, intent, guilde sans le bot, rejeu), `StageInstanceDispatchTests` (cycle de vie et
cache, forme brute comparée à la route, ordres avec l'événement lié, salon supprimé, intent, rejeu),
`AutoModerationDispatchTests` (règle par REST et par le seed, forme brute comparée à la route ; message bloqué ou non, ordres,
alerte, timeout, fil, action sans effet, champs bruts, deux sessions avec et sans `MESSAGE_CONTENT`, intents, guilde sans le
bot, rejeu),
`ExpressionDispatchTests` (emojis et stickers : création, modification, suppression et cache, liste vide, formes brutes, intent, guilde sans
le bot, emoji d'application, modification sans effet, rôle d'un emoji supprimé), `UserDispatchTests`, `GuildDispatchTests`
(`GUILD_UPDATE` et cache, `features` et seul dispatch d'un `SetFeatures`, emoji créé après `READY` sans `GUILD_EXPRESSIONS`, forme brute comparée à `GET /guilds/{guild_id}`, salon désigné supprimé : `GUILD_UPDATE` puis `CHANNEL_DELETE`,
départ du bot par REST et par le seed puis plus rien de la guilde, forme brute de `GUILD_DELETE`, intents,
`APPLICATION_COMMAND_PERMISSIONS_UPDATE` sans intent, permissions posées par `guild.SetCommandPermissions`),
`MemberDispatchTests` (ajout, mise à jour, retrait et cache,
formes brutes, arrivée du bot sans `GUILD_MEMBER_ADD`, `GUILD_MEMBERS` désactivé : seule la mise à jour du bot
passe, guilde sans le bot), `RoleDispatchTests` (création, modification, suppression et cache, formes brutes,
positions, rôle créé sans mise à jour des voisins, rôle porté supprimé : un ou plusieurs porteurs, bot porteur, sans
`GUILD_MEMBERS` ; intent), `BanDispatchTests` (ban d'un membre avec purge, re-ban,
levée, forme brute, intent), `AuditLogDispatchTests` (ban, `bulk-ban`, expulsion et levée par le bot, `PATCH` de membre à trois
entrées, fusion de deux suppressions, gestes du seed avec et sans
modérateur, dont les invitations, ordre, dont celui d'une invitation, d'un webhook et d'un fil, jeton de webhook absent, entrée lisible par REST depuis un handler, forme brute comparée à la route, `changes` et `options` compris, intents, dont ceux par défaut
de NetCord, guilde sans le bot, expulsion du bot, rejeu), `InviteDispatchTests` (création, suppression, formes brutes, cible, rôles, réutilisation, intent,
salon et catégorie supprimés, expiration, guilde quittée par le bot), `WebhookDispatchTests` (création, modification,
suppression, par le bot et par le jeton du webhook, déplacement, modification sans effet, exécution, forme brute, intent, guilde quittée par le bot, salon
supprimé), `InteractionDispatchTests` (commande et bouton reçus, guilde du cache, octets de la
voie directe, réponse du bot, session sans intent, shards, DM et group DM, guilde sans le bot, voies directe et HTTP
sans dispatch, ordre, rejeu, `EnsureInteractionReceiver` et salon d'un message), `GatewayFrameJournalTests` (ordre des deux sens, dispatch d'une mutation REST,
jeton masqué même mal formé, surrogates isolés, closes des deux côtés, `Abort` et `Dispose` sans entrée, rejeu
marqué, messages ignorés ou non décodés, payload détaché, lecture pendant que `Gate` est tenu et pendant des écritures),
`RecordedGatewayFrameTests` (projection publique, `harness:gateway-frames` : ordre, identité des instances, fake fermé ou sans
client, `Data` des deux sens, jetons masqués et remis intacts au client, rejeu, closes, opcodes hors énumération, noms
illisibles, attribution par shard et par client, lecture depuis un handler, pendant que `Gate` est tenu et à deux lecteurs) ; support dans `GatewayTestSupport` et `DispatchTestSupport` (session brute,
`ReceiveDispatchAsync`).

Ce que le bot voit : `ChannelVisibilityTests` (salons masqués de `GUILD_CREATE` et cache NetCord, forme brute, sept types de
salons, vue perdue et rendue par overwrite, catégorie, rôle et vocal, ordre des events, silence du contenu, rejeu, bot parti
puis revenu, interaction, état vocal, événement planifié et scène d'un salon non vu, bans, journal d'audit et invitations réservés, op 4 sans `CONNECT` ou vers un salon
plein).

Salon privé sans le bot, hors de `Gateway/` : `Facade/SeedPrivateChannelGatewayTests` (gestes des participants : aucun
event, `s` inchangé ; mêmes gestes dans un group DM du bot : dispatchés), `Interactions/UserInstallDispatchTests`
(interactions et réponse éphémère reçues, ni réponse publique ni réaction) et `State/StateChangeFlowTests` (faits
numérotés, non mis en file).

Gestes d'un tiers par le seed (amendement 04G de l'ADR 0004), hors de `Gateway/` : `Facade/SeedGesturesGatewayTests`
(saisie, édition, suppression, retrait d'une réaction normale ou super : dispatchés en guilde et dans un DM du bot,
rien pour une guilde ou un DM sans le bot).

Tiers en vocal par le seed (amendement 04N de l'ADR 0004), hors de `Gateway/` : `Facade/SeedVoiceGatewayTests` (ordre des
gestes et des réglages, cache, `PATCH` du bot sur un tiers, `GUILD_CREATE` initial, session sans `GUILD_VOICE_STATES`,
guilde sans le bot, bot déplacé puis déconnecté, session fermée, invalidée ou remplacée sans effet sur le tiers).

Invitations par le seed (amendement 04H de l'ADR 0004), hors de `Gateway/` : `Facade/SeedInviteGatewayTests` (création annoncée
avec `uses` à 0, révocation, adhésion qui épuise l'invitation ou par une invitation illimitée, un intent à la fois, bot sans
`MANAGE_CHANNELS`, guilde sans le bot).

Emojis, hors de `Gateway/` : `Rest/Emojis/EmojiGuildObjectTests` (cache après `GUILD_CREATE` puis `GUILD_UPDATE` ; faits
d'emojis sans leur intent, l'event suivant arrive).

Fonctionnalités de guilde, hors de `Gateway/` : `Rest/Guilds/GuildFeaturesTests` (`features` de `GUILD_CREATE`, un seul
`GUILD_UPDATE` par `SetFeatures`, aucun pour le même ensemble, guilde sans le bot jusqu'à son arrivée).

Présence d'un tiers par le seed (amendement 04O de l'ADR 0004), hors de `Gateway/` : `Facade/SeedPresenceGatewayTests`
(l'exemple de l'amendement).

`tests/Enx.NetCord.Testing.Tests/Architecture/JsonContextTests` garde l'amendement 06B de l'ADR 0006 : le cœur n'a que
deux contextes, `FakeDiscordJsonContext` et `GatewayJsonContext` ; leurs options de génération sont identiques, sans
politique de nommage ni convertisseur global ; aucune racine de `GatewayJsonContext` n'est un type de `Serialization/`,
même dans une collection. Un `d` qui est une ressource entière s'écrit avec `FakeDiscordJsonContext`.
