# État — conception interne

> Domaine : `src/Enx.NetCord.Testing/State/**`, `Seed/**` et `FakeDiscord*.cs`. Fichier partagé par
> les trois implementers ([règles](README.md) : deux tâches parallèles qui le touchent sont
> sérialisées).
>
> **Périmètre** : le modèle d'état et la concurrence ([ADR 0003](../adr/0003-state-model-and-concurrency.md)),
> la façade et le seed ([ADR 0004](../adr/0004-fake-discord-public-api.md) et ses amendements), les
> salons de guilde ([ADR 0013](../adr/0013-channel-hierarchy-and-types.md)), les salons privés
> ([ADR 0014](../adr/0014-private-channels-dm-and-group-dm.md)) et les interactions dans l'état
> (entité, éphémères, réponse initiale, signal de réveil : [ADR 0007](../adr/0007-interaction-model.md),
> amendements 07B et 07C), puis, au fil des familles de routes, les réglages de guilde, les rôles, les
> membres, les bans, les messages, le registre des commandes d'application et les emojis personnalisés
> ([ADR 0017](../adr/0017-custom-emojis-and-stickers.md)) et les stickers. Les règles des
> interactions vues de l'extérieur (requêtes, payload, routes, `InteractionResult`) sont dans
> [`interactions.md`](interactions.md) ; la traduction des faits
> en dispatchs, dans [`gateway.md`](gateway.md). Les réponses REST des refus décrits ici (statut, code,
> message) sont dans [`rest-validation.md`](rest-validation.md) ; le journal REST et la création des
> clients, dans [`rest-pipeline.md`](rest-pipeline.md).

## Modèle et concurrence

Une instance de `FakeDiscordState` par `FakeDiscord`, en classe partielle : un fichier
`FakeDiscordState.<Famille>.cs` par famille de routes (`Channels`, `Guilds`, `Members`, `Bans`,
`Messages`, `Pins`, `Reactions`, `Emojis`, `Roles`, `Users`, `PrivateChannels`, `Typing`, `Permissions`,
`Commands`, `Interactions`, `InteractionWebhooks`) et `FakeDiscordState.cs` pour l'identité, les
utilisateurs, la création de guilde, les DM et les lectures communes.

- **Verrou.** Un `Lock` privé (`_gate`) protège toute lecture et toute écriture. Dans la section
  critique : ni `await`, ni sérialisation, ni E/S, ni handler utilisateur, ni dispatch. Seuls
  l'horloge et le générateur d'IDs injectés sont lus sous verrou. Les waiters des interactions sont
  réveillés sous verrou sans y être exécutés (`interactions.md`).
- **Dictionnaires** (entités mutables de `Entities.cs`, qui ne sortent jamais du verrou) :
  `_users`, `_applications`, `_guilds`, `_channels`, `_roles`, `_members` (clé
  `(GuildId, UserId)`), `_messages`, `_bans` (clé `(GuildId, UserId)`), `_ephemeralMessages`
  (réponses éphémères d'interaction, hors de l'index de leur salon), `_emojis` (emojis de guilde et
  d'application, par ID), `_assigned` (tout ID jamais attribué, supprimés compris) et `_nonces` (nonce de
  message par auteur, fenêtre de 5 minutes) ; les interactions et les commandes d'application ont les leurs.
- **Relations par ID.** `GuildEntity` garde `ChannelIds`, `RoleIds`, `MemberUserIds` et `EmojiIds` ;
  `ApplicationEntity` garde `EmojiIds` ;
  `ChannelEntity` garde `MessageIds` (`SortedSet`, donc par ID croissant) et `RecipientIds`. Aucune
  entité ne porte une référence à une autre. Chaque entité a un `Ordinal` de création, qui ordonne les
  projections et départage deux créations du même instant ; l'ordre demandé par une route ne vient
  jamais de l'énumération d'un dictionnaire.
- **Forme d'une opération.** Prendre le verrou, résoudre l'accès (`GuildAccess`), vérifier
  **tout** avant la première écriture, écrire, numéroter (`NextChangeNumber`) puis `Publish` le ou
  les faits. Le résultat est un `StateResult<T>` (`State/StateResult.cs`) : une valeur détachée
  (`Snapshots.cs`) ou un seul `StateFailure`. Un `default` n'est ni l'un ni l'autre et lève à la
  lecture. Une faute d'argument qu'un bot ne peut pas commettre (liste de group DM mal formée, ID
  explicite nul, identité de bot absente) lève avant tout commit au lieu de rendre un refus.
- **Détachement.** Les lectures rendent des snapshots ou des IDs. Les `Find*` d'une ressource de guilde ou
  de salon (`FindGuild`, `FindChannel`, `FindDmChannel`, `FindMember`, `FindMessage`, `FindBan`, `FindRole`)
  lisent sans contrôle d'accès, pour le seed et les tests, jamais pour un handler de `Rest/` ; `FindUser` et
  `FindApplication` n'ont pas de portée de guilde.
- **Atomicité.** Une mutation qui crée plusieurs entités est un seul commit : `CreateGuild` pose la
  guilde, `@everyone`, le propriétaire (et son utilisateur s'il est synthétique) et l'adhésion du bot ;
  `CreateUserAndMember` pose l'utilisateur et son adhésion. Un lecteur ou un abonné n'en voit jamais
  une partie.
- **Un seul abonné.** Voir « Abonnement Gateway » plus bas. Sans abonné, rien n'est mis en file ni
  conservé ; la Gateway lit hors verrou ([`gateway.md`](gateway.md)).

## Identifiants, horloge et identité du bot

- **Horloge.** `ReadClock()` lit `TimeProvider.GetUtcNow()` une fois par mutation ; cet instant sert
  aux créations, à `joined_at`, aux éditions et à l'allocation des IDs. Par défaut,
  `VirtualTimeProvider` : figée au `2020-01-01T00:00:00Z`, `GetTimestamp` nul, minuteurs inertes.
  `FakeDiscordState.Create` est le seul endroit où les défauts sont choisis ; l'horloge se relit par
  `FakeDiscordState.Clock`.
- **Allocation.** `ResolveNewId(explicite, instant)` valide un ID explicite (non nul, sinon
  `ArgumentOutOfRangeException`) ou alloue (`Allocate`), puis vérifie qu'il n'est pas dans `_assigned`
  (sinon `InvalidOperationException`, avant tout commit). L'ID n'entre dans `_assigned` qu'au commit :
  un ID réservé puis refusé peut rester inutilisé. `Allocate` lève si l'instant sort des 42 bits
  (avant le 2015-01-01 ou après 2154 : `InvalidOperationException` qui nomme le `TimeProvider`, la
  date lue, la borne et le remède ; `new FakeTimeProvider()`, qui démarre en 2000, l'atteint dès
  `FakeDiscord.Create`, sauf ID du bot explicite, auquel cas à la première allocation), si
  le générateur rend zéro, un ID qui ne suit pas strictement le dernier alloué (`_lastAllocated`), ou
  un ID dont la milliseconde n'est pas celle demandée. Ni attente, ni nouvelle tentative.
- **Réutilisation structurelle.** L'ID du rôle `@everyone` (celui de la guilde) et celui du bot
  (partagé avec l'application, une seule entrée de `_assigned`) ne sont pas des allocations.
- **IDs explicites.** Jamais comparés au dernier ID alloué ni à l'horloge. Leur milliseconde est la date
  de création de l'entité (`Snowflake.CreatedAt` : `timestamp` d'un message, `created_at` d'un
  utilisateur). `joined_at` vient de l'horloge, pas de l'ID.
- **`DefaultSnowflakeGenerator`.** `(ms depuis 2015 << 22) | compteur`. Le compteur de 22 bits repart de
  0 à chaque nouvelle milliseconde (de 1 à l'epoch, pour exclure l'ID zéro) ; il lève s'il est épuisé
  ou si l'instant recule. Neuf par fake, donc les mêmes appels donnent les mêmes IDs.
  `Snowflake` (`State/Snowflake.cs`) porte les constantes.
- **Identité du bot.** `CreateBotIdentity` crée, en un commit, l'utilisateur bot et l'application, qui
  partagent un ID (une seule attribution) ; une seconde création lève. `FakeDiscord.Create` valide les
  options avant : un `BotToken` que `new BotToken(raw)` rejette, qui encode un ID nul ou qui contredit
  `ApplicationId` ⇒ `ArgumentException` ; un `ApplicationId` nul ⇒ `ArgumentOutOfRangeException`.
  Sans jeton, le jeton synthétique est le base64 sans padding des chiffres ASCII invariants de l'ID,
  suivi de `.fake.test`. Le nom d'utilisateur du bot est `FakeBot`.
- **Vie du fake.** `DisposeAsync` est idempotent. Ensuite, le seed, la création de client, le journal et
  une requête par un ancien client lèvent `ObjectDisposedException` (`FakeDiscord.ThrowIfDisposed`) ;
  `ApplicationId`, les IDs des poignées et les valeurs déjà détachées restent lisibles.

## Faits et file vers la Gateway

`StateChange` (`State/StateChange.cs` et les fichiers `Bans.cs`, `Pins.cs`, `Reactions.cs`,
`Interactions.cs`, `ApplicationCommands.cs`) : un record `sealed` dérivé par type de fait, numéroté
(`Number`, strictement croissant dans le fake ; ce n'est pas le `s` de la Gateway), aux données
immuables prises au commit, y compris les données liées que le dispatch exige. Un fait peut ne
correspondre à aucun event Discord. Une mutation sans effet n'en publie aucun.

| Fait | Publié par |
| --- | --- |
| `BotIdentityCreated`, `UserCreated`, `UserUpdated` | `CreateBotIdentity` ; `CreateUser`, synthèse du propriétaire, `CreateUserAndMember` ; `UpdateUser` (si une valeur change) |
| `GuildCreated` | `CreateGuild` : la guilde, `@everyone`, l'adhésion du propriétaire (`OwnerMember`) et, si le bot rejoint dans le même commit, la sienne (`BotMember`) et la guilde complète (`Projection`) ; aucun `MemberAdded` |
| `BotJoinedGuild` | `AddMember` du bot (seed `guild.Member(discord.ApplicationId)`) : la guilde complète après l'arrivée, juste après le `MemberAdded` du bot, dans le même commit |
| `ApplicationInstalled` | `InstallApplication` sur une guilde où l'application n'était pas installée (seed) ; sans dispatch. La fin de l'installation est portée par le `MemberRemoved` du bot |
| `GuildUpdated` | `UpdateGuild` (si une valeur change) ; `DeleteChannel` qui efface une référence |
| `ChannelCreated`, `ChannelUpdated`, `ChannelDeleted` | création, modification, suppression de salon (voir « Faits publiés » des salons) ; `ChannelDeleted` porte aussi le group DM quitté |
| `ChannelRecipientRemoved` | retrait d'un destinataire autre que le bot d'un group DM |
| `RoleCreated`, `RoleUpdated`, `RoleDeleted` | opérations de rôle ; les membres qui avaient le rôle le perdent dans le commit, avec un `MemberUpdated` chacun avant `RoleDeleted` |
| `MemberAdded`, `MemberUpdated`, `MemberRemoved` | ajout, modification, retrait ou départ (bot compris) d'un membre ; un ban d'un membre |
| `VoiceStateUpdated` | arrivée, changement ou départ d'un salon vocal ou stage (voir « États vocaux ») |
| `PresenceUpdated` | `SetPresence` qui change une présence, un fait par guilde de l'utilisateur (voir « Présences ») |
| `BanAdded`, `BanUpdated`, `BanRemoved` | bans (voir « Bans ») |
| `InviteCreated`, `InviteDeleted` | invitation créée ; supprimée par son code, avec son salon ou à sa dernière utilisation (voir « Invitations ») |
| `AuditLogEntryCreated` | enregistrement d'une entrée du journal d'audit, après les faits du geste (voir « Journal d'audit ») |
| `MessageCreated`, `MessageEdited`, `MessageDeleted`, `MessagesBulkDeleted` | messages ; `MessageDeleted.IsEphemeral` distingue une réponse éphémère, dont le fait ne porte que des IDs |
| `ChannelPinsUpdated` | pin, unpin, message créé épinglé |
| `ReactionAdded`, `ReactionRemoved`, `ReactionsCleared`, `ReactionEmojiCleared`, `TypingStarted` | réactions et saisie |
| `GuildEmojisUpdated`, `ApplicationEmojisUpdated`, `GuildStickersUpdated` | emoji ou sticker créé, modifié, supprimé ; la liste complète du propriétaire (« Emojis et stickers ») |
| `InteractionCreated`, `ApplicationCommand*`, `CommandPermissionsUpdated` | [`interactions.md`](interactions.md) ; `InteractionCreated` : « Interactions dans l'état » |

- **L'arrivée du bot** publie, après son `MemberAdded`, un `BotJoinedGuild` qui porte la guilde complète
  (`GuildProjection`, voir « Abonnement Gateway ») ; une guilde créée avec le bot porte la même projection sur
  `GuildCreated.Projection`, sans `BotJoinedGuild`. **Le départ du bot n'est pas un fait propre** : c'est son
  `MemberRemoved` (départ REST, expulsion, retrait par le seed). La Gateway reconnaît le bot par son ID pour suivre
  son adhésion par session, traduit l'arrivée en `GUILD_CREATE` et le départ en `GUILD_DELETE` puis
  `GUILD_MEMBER_REMOVE` du bot ([`gateway.md`](gateway.md)) ; les faits de salons, messages, réactions, pins,
  saisie et `UserUpdated` sont traduits depuis M3-03A, ceux de guilde, membres, rôles, bans et permissions de
  commandes depuis M3-03B, `InteractionCreated` de voie `Gateway` depuis M3-08, ceux d'invitations depuis M3-03F,
  ceux d'emojis et de stickers d'une guilde depuis M3-03E.
- **Contexte Gateway d'un fait.** Certains faits portent, en plus de leurs paramètres positionnels, une propriété
  `init` que l'état ne remplit qu'au moment de les mettre en file pour la Gateway (`WithGatewayContextUnderLock`,
  voir « Abonnement Gateway ») : `MessageCreated.Users` et `MessageEdited.Users` (`MessageUsers` : utilisateurs
  nommés par le message hors auteur, c'est-à-dire mentions, auteur et mentions du message cité, et leurs adhésions
  à la guilde du message), `Recipients` de `ChannelCreated`, `ChannelUpdated` et `ChannelDeleted` d'un group DM,
  `ReactionAdded.User` et `TypingStarted.User` (l'utilisateur du `member` du dispatch, seulement quand `Member`
  est non nul), `GuildUpdated.Roles` (les rôles de la guilde dans l'ordre de `GET /guilds/{guild_id}`, `DetailsOf`,
  pour l'objet guilde de `GUILD_UPDATE`), `InviteCreated.TargetUser` (l'utilisateur de `TargetUserId`). Hors file Gateway, ces propriétés gardent leur défaut (vide ou `null`).
  Les faits d'un salon privé sans le bot n'entrent pas dans la file et ne reçoivent donc aucun contexte (tableau de
  « Salon privé sans le bot »).
- Un salon supprimé, avec ses messages des deux dictionnaires, passe par `RemoveChannelUnderLock`, qui
  ne publie rien : l'appelant publie le fait du salon, et Discord n'envoie pas d'event par message.

## Abonnement Gateway

Décision : [ADR 0003](../adr/0003-state-model-and-concurrency.md). La lecture des faits et la pompe sont
dans [`gateway.md`](gateway.md) ; ce qui suit est le côté état.

- **`SubscribeGateway()`** (`FakeDiscordState.cs`) : sous le verrou, refuse un second abonné
  (`InvalidOperationException`), prend la projection (`ProjectUnderLock`) et installe le
  `ChangeSubscription`. Projection et abonnement sont pris par le même verrou : aucun fait mis en file
  n'échappe, aucun n'est vu deux fois.
- **`ChangeSubscription`** (`State/ChangeSubscription.cs`) : un `Channel<StateChange>` non borné,
  `SingleWriter = true` (toute écriture a lieu sous le verrou de l'état), `SingleReader = false`,
  `AllowSynchronousContinuations = false`. `Reader` est le lecteur du canal ; `Initial` est la
  `StateProjection` prise à l'abonnement ; `Write` et `Complete` sont réservés à l'état, qui les
  appelle sous son verrou. `Dispose()` désabonne (`Unsubscribe` : l'abonné est retiré et le canal
  complété ; les faits déjà en file restent lisibles).
- **`Publish`** (privé) écrit dans le canal s'il y a un abonné, sinon ne retient rien ; il lève d'abord, pour
  **tout** fait, le signal des attentes sur les messages d'un salon (« Lecture d'un salon par le test »), puis le
  signal des interactions pour un fait sur un message d'interaction (voir plus bas). Après ces signaux, il écarte
  les faits que le bot ne reçoit pas (`IsWithheldFromBotUnderLock` : salon privé sans le bot, contenu d'un salon non vu,
  fil non vu, event réservé ; « Ce que la Gateway dit au bot ») : ils sont
  numérotés mais pas mis en file, si bien que les numéros reçus sont croissants, pas forcément consécutifs. Dans une
  opération qui ouvre un suivi de la vue du bot (`TrackBotViewUnderLock`), le fait est retenu jusqu'à la fin du commit. Le fait
  écrit passe d'abord par `WithGatewayContextUnderLock` (`FakeDiscordState.GatewayContext.cs`), qui le complète, sous le
  même verrou, de ce que son dispatch nomme sans que le fait le porte (« Contexte Gateway d'un fait »,
  ci-dessus) : la traduction reste une fonction pure du fait (ADR 0009, § 5), et les opérations qui publient
  ne changent pas. Un utilisateur introuvable est omis (les utilisateurs ne sont jamais supprimés : cas
  théorique) ; sans abonné, rien n'est calculé.
- **`TakeProjection()`** : une projection détachée neuve et son dernier numéro, pour une nouvelle
  session ; elle ne s'abonne pas.
- **`StateProjection`** (`State/Snapshots.cs`) : `LastChangeNumber`, identité du bot, utilisateurs,
  guildes, salons, rôles et membres, chacun par `Ordinal` de création, et `BotGuilds` : la
  `GuildProjection` de chaque guilde dont le bot est membre, par ordre de création des guildes (vide sans
  identité de bot). Ni les messages ni les interactions n'y figurent. Un fait de numéro inférieur ou égal à
  `LastChangeNumber` est déjà reflété.
- **`GuildProjection`** (`State/GuildProjection.cs`) : forme unique d'une guilde complète pour `GUILD_CREATE`
  (ADR 0009, § 5) : `Details` (`GuildDetails` : guilde, rôles par ordre de création, `MemberCount` de tous les
  membres), `Channels` (par ID croissant, l'ordre de `ListGuildChannels` ; un salon que le bot ne voit pas y est sous sa
  forme masquée, `ChannelsSeenByBotUnderLock`), `Members` (chaque adhésion avec son
  utilisateur, `MemberDetails`, par ordre d'adhésion), `BotMember` (celle du bot, dont le `joined_at` est celui
  de la guilde), `VoiceStates` et `Presences` (par ID d'utilisateur croissant ; « Présences »). La Gateway choisit les membres qu'une session reçoit. Construite sous le verrou par
  `ProjectGuildUnderLock(guild, botId)` (`FakeDiscordState.Guilds.cs`), pour `BotGuilds`,
  `GuildCreated.Projection`, `BotJoinedGuild` et `ProjectInteractionGuild(guildId)`
  (`FakeDiscordState.Interactions.cs`, lecture seule, `null` si la guilde n'existe plus ou si le bot n'en est
  pas membre), qui sert `Interaction.Guild` en voie directe (M2-10, [`interactions.md`](interactions.md)) ; le
  bot doit être membre.
- **`GuildCreated`** (`State/StateChange.cs`) porte la guilde, `@everyone`, l'adhésion du propriétaire
  (`OwnerMember`) et, si le bot rejoint dans le même commit, la sienne (`BotMember`, la même que
  `OwnerMember` quand le bot est propriétaire) et `Projection` (propriété `init`, non nulle si et seulement si
  `BotMember` l'est). La pompe en tire l'adhésion du bot sans relire l'état. `GuildCreation`
  (`State/Snapshots.cs`) est la valeur que `CreateGuild` rend et que le fait recopie.
- **`BotJoinedGuild(Number, GuildProjection Guild)`** : publié par `AddMember` quand l'utilisateur ajouté est
  le bot, dans le même commit, juste après le `MemberAdded`. `CreateUserAndMember` ne crée jamais le bot ; aucune
  autre opération n'ajoute une adhésion.

## Interactions dans l'état

Décision : [ADR 0007](../adr/0007-interaction-model.md), § 6, et amendements 07B et 07C ; amendement 09D de l'ADR 0009. Requêtes,
payload, voies, routes et `InteractionResult` : [`interactions.md`](interactions.md), qui décrit aussi
l'ordre des refus de la réponse initiale et des routes à jeton ; ce fichier ne répète que le modèle.
Fichiers : `State/Interactions.cs`, `State/ComponentInteractions.cs`, `State/MessageComponents.cs`,
`State/ModalSubmissions.cs`, `State/HttpInteractionDelivery.cs`, `FakeDiscordState.Interactions.cs`,
`FakeDiscordState.ComponentInteractions.cs`, `FakeDiscordState.InteractionWebhooks.cs`,
`FakeDiscordState.HttpInteractions.cs`.

### Entité

- **`InteractionEntity`** : une par interaction, créée par `CreateSlashCommandInteraction` (commande
  slash ou autocomplétion), `CreateUserCommandInteraction`, `CreateMessageCommandInteraction`,
  `CreateComponentInteraction`, `CreateModalSubmitInteraction` ou `CreatePingInteraction` (« Livraison HTTP »), indexée
  **par ID** (`_interactions`) **et par jeton** (`_interactionIdsByToken`, comparaison ordinale), **jamais
  purgée** : un jeton expiré doit rester reconnu pour répondre `50027`, et une interaction dont le salon
  est parti reste lisible.
- Champs : `Snapshot` (immuable, voir plus bas), `Options` (les feuilles, IDs de pièces jointes
  attribués), `Attachments`, `Callback` (la réponse initiale acceptée, `null` tant que l'interaction
  n'est pas acquittée), `ResponseMessageId`, `FollowupIds`, `Modal` (callback 9), `Choices` (callback
  8), `RefusedAttempts`, `HandlerFaults`, `HttpDelivery` (`null` hors de la voie `Http` ; « Livraison HTTP »).
  - `ResponseMessageId` : le message d'un callback 4 ou 5 ; le message du composant pour 6 et 7.
  - `FollowupIds` : dans l'ordre de création. Un ID reste quand son message disparaît (seul ou avec son
    salon) et ne désigne alors plus rien ; la photographie ne liste que les followups encore présents.
    Le premier followup après un callback 5 **édite** le message de chargement : il n'est pas listé.
- **`InteractionSnapshot`** : `Id`, `Token`, `Type`, `CommandType`, `CommandId`, `CommandName`,
  `GroupName`, `SubcommandName`, `UserId`, `ChannelId`, `GuildId`, `Locale`, `Delivery`, `CreatedAt`,
  `Ordinal`, `Context` et `Owners` (« Installations d'une interaction »), `AppPermissions` (l'`app_permissions`
  envoyée) et `MaySendTts` (« Permissions de mention »), `SourceMessageId` (message d'un composant, ou du composant qui a ouvert un modal soumis,
  pour 6 et 7), `CustomId` (composant ou modal), `TargetId` (utilisateur ou message visé par une
  commande de menu contextuel, `data.target_id`) et `CommandGuildId` (guilde de la commande de guilde
  invoquée, `data.guild_id` ; `null` pour une commande globale ou *ad hoc*). `Type` vaut 1 (`PING`, `ChannelId` 0), 2 (commande), 3 (composant), 4
  (autocomplétion) ou 5 (soumission de modal) ; `CommandType` 1 (slash), 2 (`USER`), 3 (`MESSAGE`), ou 0
  avec `CommandId` 0 et `CommandName` vide pour un composant ou un modal. Le jeton n'est dans aucun type
  public.
- **Jeton** : `CreateInteractionToken`, le base64url sans remplissage de `interaction:{id}:{ordinal}`
  (alphabet `[A-Za-z0-9_-]`). Unique parce qu'il contient l'ID ; trouvé par l'index, jamais décodé.
- **Instant de création** : `CreatedAt` est l'horloge lue par la mutation, pas la milliseconde de
  l'ID ; les règles de 3 s et de 15 min comparent à lui.
- **`_adHocCommandIds`** : `(nom, type)` → `data.id` d'une commande invoquée là où **aucune** commande
  n'est visible, alloué au premier usage puis stable. Une commande visible (de la guilde, sinon globale
  utilisable dans ce contexte) est résolue par `ResolveInvokedCommandUnderLock`
  (`State/FakeDiscordState.CommandInvocations.cs`, M2-11, qui s'appuie sur `FindRegisteredCommandUnderLock`)
  et donne son ID, ainsi que sa guilde (`InteractionSnapshot.CommandGuildId`, `data.guild_id`) ; règles
  et messages dans [`interactions.md`](interactions.md), « Validation contre le registre ».
- **`CreateSlashCommandInteraction(CreateSlashCommandInput)`**, **`CreateUserCommandInteraction(CreateUserCommandInput)`**,
  **`CreateMessageCommandInteraction(CreateMessageCommandInput)`** : sans `StateCaller` (seul le test
  les appelle). Toute vérification précède toute allocation et lève `InvalidOperationException` (faute
  du test, jamais un `50001`) ; ordre dans [`interactions.md`](interactions.md), « Contrôles d'état à la
  création ». Chacune vérifie sa requête puis passe un `CommandInteractionDraft` (privé) à
  `CommitCommandInteractionUnderLock`, seule écriture : les IDs (commande *ad hoc*, pièces jointes,
  interaction) sont tous résolus avant la première écriture, une faute du générateur ne laisse aucune
  interaction partielle ; puis l'entité est indexée et `InteractionCreated(Number, InteractionCreation)`
  est publié. `CreateSlashCommandInput.IsAutocomplete` donne le type 4 ; l'option tapée porte
  `InteractionOptionInput.Focused`. **`CreateComponentInteraction(CreateComponentInput)`** et
  **`CreateModalSubmitInteraction(CreateModalSubmitInput)`** suivent le même schéma ; le commit n'alloue
  ni ne cherche de `data.id` de commande pour eux ; les fichiers d'un `FileUpload` sont des options
  `Attachment` nommées par leur champ, allouées comme celles d'une commande.
- **`InteractionCreation`** : tout ce dont le payload est projeté, pris sous le verrou du commit :
  l'interaction, l'utilisateur et son adhésion, les permissions de l'invocateur et de l'application, le
  salon (et ses destinataires en DM), la guilde, les options et les entités résolues
  (`InteractionResolved`, dont `Messages` : la cible d'une commande de message, `ResolvedMessage` =
  `MessageSnapshot` et les utilisateurs que sa projection nomme, lus sous le même verrou) ; pour un
  composant ou un modal, `SourceMessage` (`ResolvedMessage` du message source), `Component`
  (`ComponentInteractionData`) ou `ModalSubmit` (`ModalSubmitData`). Les trois voies de livraison
  projettent les mêmes octets depuis elle.
- **`InteractionCreated`** porte la `Creation` et, dans `Snapshot.Delivery`, la voie
  (`Direct`, `Gateway`, `Http`) ; la Gateway ne traduit que celle de sa voie, en `INTERACTION_CREATE`
  ([`gateway.md`](gateway.md), « Interactions »).
- **`FindInteractionMessageChannel(messageId)`** : le salon d'un message, éphémères compris (`null` si le message
  ou son salon n'existe pas), sans contrôle d'accès. Il donne la guilde d'un clic ou d'une commande de message
  **avant** la création, pour vérifier qu'une session Gateway la recevrait ; interdit à `Rest/`.

### Horloge et délais

`InitialResponseDeadline` (3 s) et `InteractionTokenLifetime` (15 min) sont des constantes statiques,
**comparées et jamais attendues**. Chaque opération lit l'horloge une fois (`ReadClock()`), comme toute
mutation, et calcule `Δ = maintenant − CreatedAt` ; les deux bornes sont **exclusives** (`Δ ≥ 3 s` : en
retard ; `Δ ≥ 15 min` : jeton expiré). Avec l'horloge fixe par défaut `Δ` vaut zéro : les règles ne
jouent que si l'horloge avance, ou par `RestEffect.Delay`.

### Messages d'une interaction

- La réponse originale et les followups sont de **vrais messages** de l'état : `MessageEntity`, auteur
  le bot, mêmes IDs, mêmes faits (`MessageCreated`, `MessageEdited`, `MessageDeleted`). Type 20 pour une
  commande slash, 23 pour une commande de menu contextuel, 0 sinon (`ResponseMessageType`).
- Le lien message → interaction n'est **pas** porté par le message : il vit dans l'interaction
  (`ResponseMessageId`, `FollowupIds`) et dans `_interactionMessageIds`, l'ensemble de tous les
  messages dont une interaction est l'origine ou la cible (réponses, followups, message source d'un 6
  ou d'un 7). Un ID n'en sort jamais (les IDs ne sont pas réutilisés).
- `_interactionMessageIds` sert à `Publish` : `ConcernsInteractionMessageUnderLock` dit si un fait
  change ce que montre un message d'interaction (création, édition, pin compris, suppression seule
  ou en lot, les quatre faits de réaction) ; alors le signal de réveil est levé. Il l'est aussi pour le
  fil ouvert depuis un tel message, qui en porte l'ID : `ThreadUpdated`, `ThreadMembersUpdated`,
  `ThreadDeleted`, et les messages créés ou supprimés dans ce fil, qui changent ses compteurs sans fait
  de fil.
- **Destinataire d'un éphémère** : il n'est pas stocké sur le message ; `EphemeralRecipientUnderLock`
  le retrouve par l'interaction dont l'éphémère est la réponse originale ou un followup (son
  utilisateur). Une requête de composant sur un éphémère d'un autre utilisateur lève
  `InvalidOperationException`.
- **Composants** : `MessageEntity.Components` / `MessageSnapshot.Components` / `ForwardedMessageValue.Components`
  (`JsonElement` détaché **non nul**, `MessageComponents.Empty` par défaut, normalisé par
  `MessageComponents.Normalize`) ; **écrits par toutes les voies** : les callbacks 4, 5 (`[]`) et
  7, les followups et les éditions par jeton, les routes de salon (`CreateMessageInput.Components`,
  `EditMessageInput.Components`, voir « Messages, pins et réactions ») et le seed (`SeededMessageOptions.Components`,
  voir « Seed »). Tout message a un tableau, `[]` au minimum (un message seedé sans option et le message système
  d'un pin compris), que `MessageWire.ToResponse` écrit sur tous les chemins qui montrent un message : un clic sur un
  composant qu'un message n'a pas est donc toujours refusé. Le callback 7 et
  les éditions par jeton jugent le premier niveau avec le drapeau stocké et les champs hérités d'un message V2
  (`MessageComponents.CheckEdited`, avant l'emptiness : refus `InvalidComponents`, voir « Messages, pins et
  réactions »). Les éléments médias des composants V2 (miniature, galerie, fichier) et les emojis désignés par leur seul
  `id` sont complétés **à l'écriture** par `FakeDiscordState.CompleteComponents` (voir « Médias des composants V2 »). Détail :
  [`interactions.md`](interactions.md), « Composants d'un message ».
- **Champs d'interaction du message** (M2-15) : `MessageEntity.Interaction` /
  `MessageSnapshot.Interaction` (`MessageInteractionValue`, `State/MessageInteractions.cs`), `null` pour
  tout message qu'aucune interaction n'a créé. Valeur **figée à la création** (`init`) : une édition, un
  callback 7, la suppression du salon ou de l'interaction ne la changent pas. Elle ne contient que des ID et des
  scalaires (les utilisateurs se lisent à la projection) :
  - `ApplicationId` (l'ID du bot, qui est celui de l'application) : `webhook_id` **et** `application_id` ;
  - `Metadata` (`InteractionMetadataValue`) : `InteractionId`, `Type` (2, 3 ou 5), `UserId`, `Owners`
    (`authorizing_integration_owners` ; voir « Installations d'une interaction ») et, selon la
    forme, `OriginalResponseMessageId` (followup seulement : `interaction.ResponseMessageId`, donc le message du
    composant pour un followup d'un 6 ou d'un 7), `TargetUserId` (commande utilisateur), `TargetMessageId`
    (commande de message), `InteractedMessageId` (composant : `SourceMessageId`), `Triggering` (soumission de
    modal : la métadonnée de l'interaction qui l'a ouvert, **sans** son `original_response_message_id`) ;
  - `DeprecatedName` : le nom de la commande avec son groupe et sa sous-commande (séparés par un espace) ; il
    n'est renseigné que pour une commande, et c'est lui qui décide si l'objet `interaction` est écrit (les
    réponses à un composant ou à un modal n'en ont pas, `receiving-and-responding.mdx`, « Message Interaction
    Object »).

  Écrite par `MessageInteractionUnderLock` (`FakeDiscordState.Interactions.cs`), aux **seuls** endroits où
  une interaction crée un message : la réponse initiale 4 ou 5 (`CreateResponseUnderLock`, sans
  `OriginalResponseMessageId`) et le followup (`CreateInteractionFollowup`). Le premier followup d'un 5 en
  chargement édite le message en attente, qui garde sa valeur. **Un callback 7 ne touche pas la valeur** du
  message du composant (les docs ne prévoient rien : il reste ce que sa première interaction en a fait, ou
  sans champ s'il vient d'une route de salon). Pour retrouver l'ouverture d'un modal, `InteractionSnapshot`
  porte `OpenedInteractionId` (écrit par `CreateModalSubmitInteraction` ; `null` pour un modal que la requête
  nomme seule : aucune interaction ne l'a ouvert, la soumission écrit alors `webhook_id`, `application_id` et
  une métadonnée sans `triggering_interaction_metadata`, que la spec exige : écart assumé).
  Les utilisateurs que ces champs nomment (l'invocateur, la cible, l'invocateur de l'ouverture) sont ajoutés
  par `MessageInteractionValue.NamedUserIds()` partout où l'état prépare les utilisateurs d'un message sans que
  la projection puisse les lire : `MessageUsersUnderLock` (contexte Gateway, y compris pour le message
  auquel on répond) et `ResolveMessageUnderLock` (`resolved.messages`, message source d'un composant).
  Projection : `MessageWire.ToResponse` (« Sérialisation », [`rest-pipeline.md`](rest-pipeline.md)) ; le
  dispatch Gateway recopie les propriétés du JSON REST, il les porte donc sans code propre.
  **Référence de la réponse** (M2-15B) : la réponse initiale (4 ou 5, `CreateResponseUnderLock`) porte aussi un
  `MessageEntity.Reference` (`MessageReferenceValue` de type 0, **pas** dans `MessageInteractionValue`), posé par
  `ResponseReference` :
  - commande de **message** : la cible (`InteractionSnapshot.TargetId`), dans le salon de la réponse
    (`guild_id` seulement en guilde, `message.mdx`, « Context Menu Command messages ») ; le message est de type 23
    et `referenced_message` est la cible **telle que la rend `GET …/messages/{id}`** (une seule projection :
    `Snapshot()` la résout dans `_messages`, `MessageWire.ToResponse` l'écrit sans `referenced_message` propre),
    ou `null` explicite si elle a été supprimée (la référence reste) ;
  - **composant** (callback 4 ou 5 sur un clic ; `SourceMessageId`) : le message du composant, qui remplace
    l'`interaction` dépréciée (`receiving-and-responding.mdx`, encadré Info). Le message est de type 0 : il a
    `message_reference` **sans** `referenced_message` (`message.mdx`, note 4 : le champ n'est renvoyé que pour les
    types 19, 21 et 23). Cette règle est `MessageReferenceValue.IsResolvedFor(messageType)` (`Type == 0` et message
    de type 19, 21 ou 23 : le message système d'un pin, de type 6, a donc `message_reference` sans `referenced_message`), partagée par `Snapshot()` et `MessageWire` : le rendu d'une réponse de composant ne résout
    donc jamais un message, et les utilisateurs du message source n'entrent pas dans le contexte Gateway ;
  - **rien** pour une commande slash ou utilisateur, un modal soumis (hypothèse), un followup (hypothèse : un
    followup est un message à part, comme les docs ne parlent que de « the original response message »), un
    callback 6 ou 7 (aucun message créé : le message du composant garde ce qu'il avait) ni le premier followup d'un 5
    (il édite le message en attente, qui garde sa référence).
  Aucune édition ne notifie l'auteur cité par ces références : seul un message créé comme **réponse** (type 19,
  `ReplyMessageType`) en garde un (« Mentions d'une édition »), un message d'interaction n'en est pas une.

  **`member` de l'`interaction` dépréciée** (M2-15B ; docs `member?`, `receiving-and-responding.mdx`,
  « Message Interaction Structure ») : `MessageInteractionValue.InvokerMember` (`MemberSnapshot?`), posé par
  `MessageInteractionUnderLock` pour une **commande en guilde** dont l'invocateur est membre (`null` en DM, pour un
  composant ou un modal, qui n'ont pas l'objet, ou si l'invocateur n'est plus membre au moment de la création). La
  valeur est **figée à la création** : un pseudo ou des rôles changés ensuite ne se voient pas, alors que l'`user`
  de l'objet est lu à la projection ; ce choix évite d'élargir la signature de `MessageWire` (qui ne reçoit que
  `findUser`) et la liste blanche de `RestIsolationTests`. Projection : `MemberWire.ToPartialMember` →
  `PartialMemberResponse` (le membre des routes de guilde **sans** `user`, `premium_since` toujours `null`,
  `pending` toujours faux), écrit sur `MessageInteractionResponse.Member` (omis sinon). La spec ne déclare pas
  `member` sur `MessageInteractionResponse` : l'écart est couvert par **une** entrée de `ContractExceptions.Default`
  (référence `receiving-and-responding.mdx:219`, opération `GET /channels/{channel_id}/messages/{message_id}`) ;
  le dispatch Gateway le porte sans code propre (il recopie les propriétés du JSON REST).

### Éphémères

Décision : amendement 07B, § 1 et § 3.

- **Deux dictionnaires** : `_messages` (messages de salon) et `_ephemeralMessages` (messages
  d'interaction qui portent le drapeau 64). Même entité, même verrou, même espace d'IDs ; **un ID n'est
  jamais dans les deux**, et sa place est fixée à la création (callbacks 4 et 5, followup) : une
  édition ne change jamais l'état éphémère, donc jamais le dictionnaire.
- **Hors du salon** : un éphémère n'entre ni dans `ChannelEntity.MessageIds`, ni dans `last_message_id`,
  ni dans les pins, ni dans une purge de ban (qui lit l'index du salon), ni dans une suppression en lot
  (qui cherche ses IDs dans `_messages`). Les lectures de salon (`TryGetMessage`, `ListMessages`…)
  ne le trouvent pas : il est inconnu, `10008`, sans filtre à écrire.
- **Lectures par jeton** : `FindInteractionMessageUnderLock(id)` cherche dans `_messages` puis dans
  `_ephemeralMessages`. `FindMessageOfInteractionUnderLock(interaction, id)` y ajoute : l'ID est la
  réponse originale ou un followup de **cette** interaction, et son salon est dans l'état.
- **Fait** : `MessageDeleted.IsEphemeral` est vrai pour une suppression par jeton d'un éphémère ; le
  fait ne porte que des IDs, c'est la seule façon pour la Gateway de savoir qu'il faut mettre le
  dispatch en forme d'éphémère (sans guilde, `DIRECT_MESSAGES`, shard 0 ; M3-03A). Les autres faits d'un
  éphémère (`MessageCreated`, `MessageEdited`) portent le message, donc son drapeau (64).
- **`RemoveChannelUnderLock(channel)`** (`FakeDiscordState.Channels.cs`) : seule fonction qui retire un
  salon de l'état. Elle retire les messages de `channel.MessageIds` de `_messages`, puis les éphémères
  dont `ChannelId` est celui du salon (cherchés dans `_ephemeralMessages`, puisqu'ils ne sont pas dans
  l'index), le salon de `_channels` et de `GuildEntity.ChannelIds`, puis lève le signal des
  interactions. Tout message a donc son salon dans l'état. Elle ne publie rien : ni fait pour le salon
  (l'appelant publie `ChannelDeleted`), ni fait par message, et les IDs restent dans `_assigned`.
  Appelants : `DeleteChannel` (salon de guilde, catégorie), `LeaveGroupDmUnderLock`.
  Un fil passe aussi par elle, seul (`DeleteChannel`) ou avec son parent (« Fils », « Suppression »).
  **À implémenter** : suppression de guilde, qui appellera cette fonction pour chaque salon, sans
  `ChannelDeleted` par salon ; le sort de leurs invitations est dans « Invitations ».
- **L'interaction reste** quand son salon part : `Response` vaut `null`, `Followups` ne liste que les
  messages existants, les attentes sont réveillées. Un composant d'un message purgé lèvera
  `InvalidOperationException` (M2-05).
- **Ce qui ne purge rien** (le message d'une interaction reste alors lisible par son jeton) :
  - fermer un DM 1:1 : `DeleteChannel` ne retire rien, le salon reste dans l'état ;
  - le départ ou l'expulsion du bot d'une guilde : ni salon ni message ne bougent ;
  - le départ, l'expulsion ou le ban de l'utilisateur qui a invoqué : la purge d'un ban ne vise que
    les messages de l'utilisateur banni ; les réponses d'interaction sont du bot ;
  - l'expiration du jeton (15 min) : elle se compare, elle ne retire rien ;
  - une suppression en lot : elle ne trouve pas un éphémère par son ID.

### Réponse initiale

`RespondToInteraction(InteractionCallbackInput)` : une mutation pour les deux entrées (la route de
callback et l'entrée inline), sous le verrou, avec l'instant lu une fois. L'ordre des contrôles
(raisons, `Δ` comparé, réponses) est dans [`interactions.md`](interactions.md), « Mutation
`RespondToInteraction` ».

Un refus ne commit rien. Une acceptation écrit `Callback`, `ResponseMessageId` s'il y a un message, et
publie les faits du message (§ « Messages d'une interaction »). Les callbacks 1, 6 (sans effet), 8, 9 et 12
acquittent sans fait.

**Refus gardés** (amendement 07B, § 5). `InteractionEntity.RefusedAttempts` est une liste
d'`InteractionCallbackRefusalRecord(Type, Entry, Elapsed, Reason, Status, Code)` :

| Champ | Contenu |
| --- | --- |
| `Type` | type de callback tenté : celui du corps validé, ou lu avec indulgence par le pipeline (`InteractionCallbackPeek`) ; `null` s'il est illisible |
| `Entry` | l'entrée (`Rest` ou `Inline`) qui a reçu la tentative |
| `Elapsed` | pour un refus d'état, le `Δ` que la règle a comparé ; sinon l'instant lu par l'entrée qui refuse, moins la création |
| `Reason` | la raison d'un refus d'état ; `null` si la tentative n'a jamais atteint l'état |
| `Status`, `Code` | statut HTTP et code JSON déjà répondus quand `Reason` est `null` ; inutilisés sinon (ils se déduisent de la raison par la table de la route) |

Qui écrit : `RespondToInteraction` (`Refuse`) pour les règles d'état ;
`RecordInteractionCallbackRefusal(interactionId, type, status, code, entry, at)` pour ce que le handler n'a pas vu
(validation, interception, ou corps refusé par l'entrée inline), appelée par le pipeline à son étape 6,
avant le journal ; elle rend `false` et n'écrit rien pour une interaction inconnue. Une tentative n'est
jamais comptée deux fois, et il n'y a pas de borne. Le record ne porte **aucune clé de tentative** (pas
d'`AttemptKey`) : l'état ne sait pas quelle ligne du journal REST correspond à un refus. Le rattachement
se fait dans l'autre sens, par le journal : chaque tentative de la route de callback pour l'ID d'une
interaction de l'état est rattachée à cette interaction (`RestAttempt.InteractionId`, lu par
`InteractionResult.Requests`) ; pour des tentatives séquentielles, les refus REST de
`RejectedCallbacks` et les requêtes de callback refusées de `Requests` sont dans le même ordre (l'entrée
inline n'a pas de ligne de journal). Aucune clé n'est prévue tant qu'aucun lecteur n'en a besoin.

**Rattachement des tentatives REST** (M2-03B). Deux lectures seules, sans `StateCaller`, appelées par
le crochet `RestInteractionAttacher` des routes à l'étape 6 du pipeline, hors de tout autre verrou du
fake, et inscrites dans `AllowedUnguardedMembers` de `Architecture/RestIsolationTests.cs` :

| Opération | Rend | Pour |
| --- | --- | --- |
| `FindCallbackRouteInteraction(interactionId)` | l'ID si l'interaction existe, sinon `null` ; le jeton n'est pas lu (comme `RecordInteractionCallbackRefusal`) | `POST /interactions/{interaction_id}/{interaction_token}/callback` |
| `FindWebhookRouteInteraction(webhookId, token)` | l'ID de l'interaction du jeton si `webhookId` est l'application, sinon `null` ; ni l'âge du jeton ni la réponse initiale ne comptent (une tentative refusée en `50027` ou `10015` reste rattachée) | les 7 routes `/webhooks/{webhook_id}/{webhook_token}…` |

Elles ne rendent qu'un ID : `HasInteraction` et `GetInteractionOutcome` restent interdites à `Rest/`.

C'est une **observation**, pas un état : aucun handler de `Rest/` ni la Gateway ne la lit, elle ne
décide d'aucune règle, son ajout ne publie aucun `StateChange` et ne prend aucune borne, mais elle réveille
les attentes. La garde `Architecture/RefusalObservationTests` vérifie qu'aucun handler ne la lit.

### Exceptions des handlers

Décision : [amendement 09D de l'ADR 0009](../adr/0009-gateway-fake.md#amendement-09d--lexception-dun-handler-dinteraction-signalée-au-test).
`InteractionEntity.HandlerFaults` garde, dans l'ordre d'arrivée, les
`InteractionHandlerFault(long SessionNumber, ExceptionDispatchInfo Exception)` : l'exception d'un handler d'un client
connecté pendant qu'il traitait cette interaction, et le numéro de la session Gateway qui la lui a livrée.

- **`RecordInteractionHandlerFault(interactionId, sessionNumber, exception)`** capture l'exception, l'ajoute sous le verrou et
  lève le signal. Une interaction inconnue est ignorée ; la méthode ne lève jamais, car le journal d'un client l'appelle.
  Seul appelant : `FakeGatewayLogger`, qui décide de l'attribution et écarte un fake fermé (l'état n'a pas cette notion ;
  [`gateway.md`](gateway.md), « Journal du client »).
- **Une observation**, comme les refus gardés : aucun `StateChange`, aucune borne, aucune règle n'en dépend. Ni `Rest/` ni
  `Gateway/` ne la lit (même garde, `RefusalObservationTests`).
- **Lecture** : `InteractionOutcomeSnapshot.HandlerFaults`, dans la photographie de `GetInteractionOutcome`, donc sous le même
  verrou que le signal qu'elle arme. Elle n'entre pas dans `InteractionResult`.

**Routes à jeton.** `ResolveInteractionTokenUnderLock(webhookId, token, now, out interaction)` rend
le refus (`UnknownWebhook`, `InvalidToken` pour un jeton jamais émis ou expiré, `NotAcknowledged`) ou
l'interaction. Ordre, table et réponses : [`interactions.md`](interactions.md), « Routes à jeton ».

### Livraison HTTP

Décision : [ADR 0010](../adr/0010-hosting-integration.md), § 3. Une interaction de voie `InteractionDelivery.Http` a une
`HttpInteractionDelivery`, lue et écrite sous le verrou : `InProgress` (vrai de la création au règlement), `Released` (le
signal des requêtes retenues, `RunContinuationsAsynchronously`), `HeldRequests` (la trace, `METHOD /template`, jamais
réduite) et `EndpointStatusCode`. Règles et diagnostic : [`hosting.md`](hosting.md), « Livraison en cours ».

| Opération | Effet |
| --- | --- |
| `CreatePingInteraction()` | interaction de type 1, sans salon, guilde ni commande ; `UserId` = `DiscordSystemUserId`, qui n'est pas un utilisateur de l'état ; **aucun fait** |
| `HoldInteractionTokenRequest(webhookId, token, operation)` | rend `Released` et inscrit la requête quand le refus serait `NotAcknowledged` et la livraison en cours ; `null` sinon. La livraison est lue **avant** l'horloge : les autres voies ne font pas de lecture de plus |
| `RespondToInteraction` | une réponse acceptée complète `Released`, sans finir la livraison |
| `RecordInteractionEndpointStatus(id, status)` | garde le statut, que `GetInteractionOutcome` rend |
| `SettleInteractionDelivery(id)` | fin de la livraison ; rend la trace ; sans effet la seconde fois |
| `CloseInteractionDeliveries()` | à la fermeture du fake : règle toutes les livraisons, plus rien n'est retenu ensuite |
| `GetHeldInteractionRequests(id, out changed)` | la trace et le signal de réveil, pour les tests |

Chacune, sauf la création et la dernière, lève le signal de réveil. Aucune attente n'a lieu sous le verrou. Seule
`HoldInteractionTokenRequest` est permise à `Rest/` (`RestIsolationTests`). Comme les refus gardés, le statut et la trace
sont des observations : ni fait, ni règle.

### Signal de réveil

Décision : amendement 07C. Un seul `TaskCompletionSource` par fake (`_interactionsObserved`), créé par
`NewInteractionObservation()` avec `TaskCreationOptions.RunContinuationsAsynchronously` : le compléter
sous le verrou n'exécute jamais le code d'un waiter.

- **`SignalInteractionsObservedUnderLock()`** remplace le signal courant par un neuf puis complète
  l'ancien, sous le verrou. Ses appelants sont listés dans [`interactions.md`](interactions.md),
  « Attentes ».
- **`GetInteractionOutcome(interactionId, out changed)`** lit `_interactionsObserved.Task` **avant** la
  photographie, sous le même verrou : un commit postérieur n'est jamais manqué, et le waiter qui voit
  `changed` complété reprend le verrou pour sa photographie suivante, qui est un commit entier. La
  photographie (`InteractionOutcomeSnapshot`) réunit l'interaction, `Callback`, la réponse originale
  (éphémère comprise), les followups existants, `Modal`, `Choices`, les refus et les exceptions des handlers, en une prise de verrou.
  `GetInteractionOutcome(interactionId)` ne garde pas le signal.
- Un signal par fake réveille aussi pour une autre interaction ; la condition d'un waiter est
  réévaluée au moins à chaque changement de la sienne.
- **Seconde source, hors état : le journal REST** (M2-03B). `RestJournal.Record` complète son propre
  signal (`ArmAttachedSignal`, `RunContinuationsAsynchronously`) quand il ajoute une tentative rattachée à
  une interaction. `FakeDiscordInteractions.TakeResult` arme ce signal, lit le journal
  (`DiscordRecording.AttachedTo`, qui appelle `RestJournal.SnapshotAttachedTo`), **puis** prend
  `GetInteractionOutcome(id, out changed)` : chaque signal est armé avant la lecture de la source qu'il
  garde. L'attente reprend au premier des deux signaux ; aucun n'est complété par la fermeture du fake,
  que l'attente quitte par le jeton lié `_disposal`. La garde sur tout `TaskCompletionSource` de `src/`
  est `Architecture/AsynchronousContinuationsTests` (voir [`interactions.md`](interactions.md), « Attentes »).

### Installations d'une interaction

Décision : [amendement 07D de l'ADR 0007](../adr/0007-interaction-model.md#amendement-07d--installation-par-lutilisateur-et-contexte-private_channel)
(M2-13B). Requêtes, lieu, commandes visibles, permissions, payload, followups et tests :
[`interactions.md`](interactions.md), « Installation par l'utilisateur ». Ce paragraphe ne dit que ce que l'état
garde.

- **Ni entité, ni index, ni fait.** L'installation par l'utilisateur n'est pas un état du fake : c'est une donnée
  de l'interaction, fixée à sa création, qui est hors de `GuildAccess` et vérifie elle-même le lieu.
- **`InteractionOwners(ulong? GuildInstall, ulong? UserInstall)`** (`State/Interactions.cs`, `readonly record
  struct`) : `GuildInstall` est l'ID de la guilde, `0` dans le DM du bot, `null` si la clé `"0"` est absente ;
  `UserInstall` est l'utilisateur qui autorise, `null` si la clé `"1"` est absente. Au moins un des deux est non
  nul. **`InteractionPlace(int Context, InteractionOwners Owners)`** : ce que rend
  `ResolveInteractionChannelUnderLock` avant que la commande ne réduise les clés.
- **`InteractionSnapshot`** porte `Context` (0, 1 ou 2) et `Owners` (les clés **écrites**), immuables comme le
  reste. `GuildId` est la guilde du salon, bot membre ou non. `InteractionCreation` les porte par
  `Interaction` : `InteractionWire` n'a rien d'autre à lire.
- **`InteractionMetadataValue.Owners`** (`State/MessageInteractions.cs`) est copié de l'interaction par
  `MessageInteractionUnderLock` quand un message est créé (callbacks 4 et 5, followup) et figé avec la valeur ;
  `Triggering` porte ceux de l'interaction qui a ouvert le modal. C'est la source des clés héritées par une
  interaction de composant, et ce que `MessageWire` écrit dans
  `interaction_metadata.authorizing_integration_owners`, par la même projection que le payload
  (`InteractionWire.ToOwners`), `triggering_interaction_metadata` compris.
- **Clés héritées, réduites à la création** : un composant et un modal affiché reprennent des clés figées (celles
  du message, celles de l'interaction d'origine), mais `GuildInstall` d'une guilde n'est gardé que si
  l'application y est installée **à cet instant** (`GuildAccess.IsApplicationInstalled`, sous le même verrou) ; sans
  clé restante, refus local. Invariant : aucune `InteractionSnapshot` n'a `GuildInstall` = une guilde où
  l'application n'était pas installée à sa création. Il ne dit rien de l'adhésion du bot : le calcul de
  `app_permissions` la teste. Les valeurs figées ne sont pas réécrites à la fin de l'installation. Détail et
  messages : [`interactions.md`](interactions.md), « Composants et modals ».
- **Entrées** : `UserInstall` (`bool`) sur `CreateSlashCommandInput`, `CreateUserCommandInput`,
  `CreateMessageCommandInput` et `CreateModalSubmitInput`.
- **Limite de followups** : sans compteur ; `CreateInteractionFollowup` compare `FollowupIds.Count` à
  `MaxUserInstallFollowups` (5) quand `Owners.GuildInstall` est nul. Refus `InteractionWebhookRefusal.FollowupLimitReached`.
- **Messages hors d'une guilde du bot** : la réponse et les followups d'une interaction dans une guilde sans le bot
  (clé `"1"` seule, ou application installée sans utilisateur bot) sont des `MessageEntity` ordinaires du salon
  (`_messages` et son index, ou `_ephemeralMessages`), auteur le bot. Le bot ne les atteint pas par les routes de
  salon (`GuildAccess` : 403 `50001`), mais par les routes à jeton ; la Gateway écarte les faits d'une
  guilde sans le bot, sauf un éphémère, traduit sans guilde et donc dispatché au bot comme tout éphémère
  (amendement 07B, § 2 ; à confirmer, UR-127). Un éphémère peut vivre dans un group DM : il part avec lui
  (`RemoveChannelUnderLock`).
- **Permissions** : `InvocationPermissionsUnderLock`, `PrivateChannelPermissions` et `ResponsePermissions` sont
  dans `FakeDiscordState.Permissions.cs`, seul fichier qui calcule des permissions.
- **Ce qui reste refusé à la création** : sans `WithUserInstall()`, une guilde où l'application n'est pas installée
  (« Application installée sans utilisateur bot » dans « Guildes, propriétaire et adhésions ») et tout salon privé
  autre que le DM du bot (`IsBotDm`) : group DM, DM entre deux utilisateurs (« Salon privé sans le bot »).

## Appelant et visibilité

`StateCaller` (`State/StateCaller.cs`) est un argument obligatoire, sans valeur par défaut, de toute
opération qui reçoit de son appelant un ID de guilde ou de salon. La valeur zéro n'est pas définie :
un appelant par défaut est refusé (`ArgumentOutOfRangeException`).

| Valeur | Sens | Qui la passe |
| --- | --- | --- |
| `Bot` | le bot vu par REST ; applique le tableau de visibilité | tout handler de `Rest/`, sans exception |
| `Fixture` | ce que le test met en scène ; aucun contrôle d'accès, et « celui qui agit n'est pas le bot » | le seed (`SeedGuard`, `SeedChannels`) |

`GuildAccess` (`State/GuildAccess.cs`) est le seul endroit qui décide si un appelant voit une guilde ou
un salon. Il s'appelle sous le verrou, avec les dictionnaires de l'état, et rend l'entité ou un échec
`UnknownGuild`, `UnknownChannel` ou `MissingAccess`. Pour `Fixture`, rien n'est contrôlé. Pour `Bot`,
l'adhésion du bot se lit dans `_members`. Trois profils (`GuildAccessProfile`) : `Hidden` et `Denied` jugent
l'adhésion du bot ; `Installation`, propre aux commandes de guilde, juge l'installation de l'application
(`GuildAccess.IsApplicationInstalled`, « Application installée sans utilisateur bot ») :

| Famille de routes | Guilde absente | Guilde existante, bot non membre |
| --- | --- | --- |
| La guilde elle-même : `/guilds/{guild_id}`, `…/preview`, départ `DELETE /users/@me/guilds/{guild_id}` (profil `Hidden`) | 404 `10004` | 404 `10004` |
| Sous-ressources observées comme la guilde (profil `Hidden`) : `GET`, `PATCH` et `PUT …/members/{user_id}`, `PUT …/members/{user_id}/roles/{role_id}`, `GET …/members/search`, `GET …/roles` (UR-001, UR-019) | 404 `10004` | 404 `10004` |
| Autres sous-ressources : `/guilds/{guild_id}/…` (salons, liste des membres, `members-search`, `members/@me`, `DELETE` d'un membre ou de son rôle, un rôle, création et modification de rôles, bans…) (profil `Denied` ; `GET …/channels` observé, UR-001 ; les autres non observées) | 404 `10004` | 403 `50001` |
| Salon de guilde et ce qui en dépend (messages, réactions, pins, typing) | salon absent : 404 `10003` | 403 `50001` |
| Commandes de guilde : `/applications/{application_id}/guilds/{guild_id}/commands…` (profil `Installation`) | 403 `50001` (observé sur la liste, UR-001 ; extrapolé aux autres routes) | application non installée : 403 `50001` ; installée sans le bot : accès, comme une guilde du bot |
| `GET /users/@me/guilds` | — | la guilde n'est pas listée |
| DM et group DM | salon absent : 404 `10003` | salon sans le bot (`BotAbsent`) : 403 `50001` ; sinon aucun contrôle |
| `GET /users/{user_id}` | — | aucun contrôle d'adhésion |
| Routes à jeton (callback d'interaction, `/webhooks/{webhook_id}/{webhook_token}…`) | — | aucun contrôle d'adhésion ; pas de `StateCaller` |
| `/webhooks/{webhook_id}` avec le jeton du bot | webhook inconnu : 404 `10015` | 403 `50001` (profil `Denied`, guilde du webhook) |

- **Salon privé** : il n'a pas d'adhésion à tester ; le bot y accède exactement s'il en fait partie, ce qui est
  fixé à sa création (`ChannelEntity.BotAbsent`, « Salon privé sans le bot »).
- **Routes à jeton.** Leurs opérations retrouvent l'interaction (ou le webhook) par son jeton, puis
  agissent sur son salon et ses messages, lus dans l'entité. Elles ne passent ni par `GuildAccess` ni
  par `StateCaller` : une réponse ou un followup reste donc accepté après le départ du bot tant que le
  jeton vit. La création d'une interaction n'a qu'un appelant, le test : elle vérifie elle-même, sous
  le verrou, qu'une installation l'autorise dans ce salon (application installée dans la guilde, DM du bot, ou
  installation par l'utilisateur : « Installations d'une interaction »), et l'échec devient une
  `InvalidOperationException`, jamais un `50001`.
- **Ordre dans une opération** : accès à la guilde ou au salon, existence de la ressource visée
  (`10007`, `10011`, `10008`), permissions, règles métier ; une permission de route (« Permissions ») passe avant
  la ressource visée. L'accès
  précède même la validation de forme sous `/channels/{channel_id}` et sur `/guilds/{guild_id}` ; sous une
  guilde, le corps d'une sous-ressource est jugé avant l'accès (amendements 05C et 05I de l'ADR 0005, proposés) :
  le pipeline résout la portée avant ou après le validateur, selon la liaison
  ([`rest-pipeline.md`](rest-pipeline.md), « Portée »).
  Pour les commandes de guilde et les routes à jeton, la forme passe avant l'accès (E5, E6 de
  [`rest-validation.md`](rest-validation.md)). Un message inconnu dans un salon que le bot ne voit pas rend
  `50001`, pas `10008`.
- **`50001` et `50013`.** `50001` : le bot ne voit pas la ressource ; `50013` : il la voit sans la
  permission. Un salon de guilde que le bot, membre, ne peut pas atteindre (ni vu, ou vocal sans `CONNECT`) rend
  aussi `MissingAccess` (« Permissions », « Application »).
- **Interception.** Les couples 403/`50001` et 404/`10004` sont acceptés par `RestEffect.Error` pour
  simuler ces refus sans seed particulier.
- Corriger une ligne du tableau revient à changer le profil qu'une famille passe à `GuildAccess`, sans
  toucher aux handlers. Statuts du tableau : voir « Hypothèses et observations » plus bas.

## Salons : types, familles, traits

Une seule entité (`ChannelEntity`, `State/Entities.cs`) et un seul instantané (`ChannelSnapshot`,
`State/Snapshots.cs`) pour tous les salons. `ChannelKind` prend les valeurs du type Discord.

| `ChannelKind` | Type | Dans l'état |
| --- | --- | --- |
| `GuildText` | 0 | oui |
| `Dm` | 1 | oui (ADR 0014) |
| `GuildVoice` | 2 | oui |
| `GroupDm` | 3 | oui (ADR 0014) |
| `GuildCategory` | 4 | oui |
| `GuildAnnouncement` | 5 | oui |
| `GuildStageVoice` | 13 | oui |
| `GuildForum` | 15 | oui, sans tags |
| `GuildMedia` | 16 | oui, sans tags ; créé par le seed seulement, REST le refuse au bot (« Fonctionnalités de la guilde ») |
| `AnnouncementThread`, `PublicThread`, `PrivateThread` | 10, 11, 12 | oui ([ADR 0020](../adr/0020-threads.md), « Fils ») ; jamais dans la liste des salons |
| — | 14 (annuaire), 6, 21 | non modélisés |

`ChannelTraits.Of(kind)` est la source unique de « ce qui s'applique à un type », pour l'état, le
fil et le seed. Un type non modélisé lève `ArgumentOutOfRangeException`.

| Type | `Family` | `SortGroup` | `CanHaveParent` | `IsMessageable` | `TopicMaxLength` | `HasNsfw` | `HasSlowmode` | `BitrateMax` | `UserLimitMax` |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| texte (0) | `Text` | `Textual` | oui | oui | 1024 | oui | oui | — | — |
| annonces (5) | `Text` | `Textual` | oui | oui | 1024 | oui | oui | — | — |
| voix (2) | `Voice` | `Voice` | oui | oui | — | oui | oui | 96000 | 99 |
| stage (13) | `Voice` | `Voice` | oui | oui | — | oui | oui | 64000 | 10000 |
| catégorie (4) | `Category` | `Category` | non | non | — | non | non | — | — |
| forum (15), media (16) | `Forum` | `Textual` | oui | non | 4096 | oui | oui | — | — |
| DM (1), group DM (3) | `Private` | `None` | non | oui | — | non | non | — | — |
| fils (10, 11, 12) | `Thread` | `None` | non | oui | — | non | oui | — | — |

- `HasThreadDefaults` (`default_auto_archive_duration`, `default_thread_rate_limit_per_user`) :
  familles `Text` et `Forum`, annonces comprises.
- `ChannelTraits.DefaultBitrate` vaut 64000. Les paliers de boost ne sont pas modélisés : le
  plafond vocal est celui d'une guilde sans boost.
- Les groupes de tri viennent du comportement des clients, pas des docs ; le défaut de position par
  groupe qui les utilise a été observé (UR-009).

## Champs et blocs

Les champs communs sont à plat ; les champs d'une famille vivent dans un bloc présent si et
seulement si le type en relève : `Voice` (`VoiceSettings`) pour la famille voix, `Forum`
(`ForumSettings`) pour la famille forum, `Group` (`GroupDmSettings`) pour un group DM.

| Champ d'état | Familles | Défaut à la création | Bornes |
| --- | --- | --- | --- |
| `Name` | toutes | — | 1 à 100 points de code pour un salon de guilde |
| `Position` | guilde | suivant du groupe de tri (plus bas) | ≥ 0 |
| `ParentId` | guilde ; toujours `null` pour une catégorie | `null` | — |
| `Flags` | toutes | `0` ; écrit par `UpdateChannel` sur un forum ou un media, et `PINNED` sur un post (« Forums ») | forum : `REQUIRE_TAG` ; media : aussi `HIDE_MEDIA_DOWNLOAD_OPTIONS` |
| `Topic` | texte, forum | `null` | 1024 ; 4096 en forum |
| `Nsfw` | texte, voix, forum | `false` | — |
| `RateLimitPerUser` | texte, annonces, voix, forum | `0` | 0 à 21600 |
| `LastMessageId`, `LastPinTimestamp` | salons à messages | `null` | — |
| `DefaultAutoArchiveDuration` | texte, forum | non défini | 60, 1440, 4320, 10080 |
| `DefaultThreadRateLimitPerUser` | texte, forum | non défini (absent du fil pour texte et annonces, `0` pour un forum) | 0 à 21600 |
| `Voice.Bitrate` | voix | 64000 | 8000 à 96000 ; 64000 au plus en stage |
| `Voice.UserLimit` | voix | `0` | 0 à 99 ; 0 à 10000 en stage |
| `Voice.RtcRegion`, `Voice.VideoQualityMode` | voix | `null`, non défini | — ; 1 ou 2 |
| `Forum.DefaultSortOrder`, `Forum.DefaultForumLayout` | forum (layout : type 15) | `null`, `0` | 0 à 1 ; 0 à 2 |
| `Forum.AvailableTags` | forum | liste vide | 20 tags, noms uniques |
| `Forum.DefaultReactionEmoji` | forum | `null` | un `emoji_id` de la guilde ou un `emoji_name` |

- Un réglage sans objet pour le type n'est **pas stocké** : `CreateGuildChannel` l'écarte,
  `UpdateChannel` l'ignore (le validateur REST l'a validé avec le schéma commun).
- `default_tag_setting` est validé par REST puis ignoré : ni stocké ni rendu. `available_tags` et
  `default_reaction_emoji` sont stockés sur un forum ou un media (« Forums »), `flags` n'est écrit que par
  `UpdateChannel`. `permission_overwrites` et `lock_permissions` sont appliqués (« Overwrites », plus bas).
- `ChannelEntity.Kind` ne change que par la conversion texte ↔ annonces, qui reste dans la famille
  texte : aucun bloc n'apparaît ni ne disparaît.

Entrées (`State/Inputs.cs`) : `CreateGuildChannelInput` (`Position` nul = position par défaut) et
`UpdateChannelInput`, où `null` veut dire « inchangé », sauf pour les champs à trois états, qui ne
s'appliquent que si leur indicateur est levé : `ChangeTopic`, `ChangeParent` (`ParentId` nul =
sortir de la catégorie), `ChangeRtcRegion`, `ChangeDefaultSortOrder`, `ChangeDefaultReactionEmoji`, `ChangeIcon`
(group DM).

## Opérations

Toutes prennent un `StateCaller`, résolvent la guilde ou le salon par `GuildAccess` sous le verrou,
vérifient **tout avant la première écriture** et rendent un `StateResult` : une valeur détachée ou
un seul `StateFailure`, le premier dans l'ordre indiqué.

### `CreateGuildChannel(caller, input)` — `FakeDiscordState.Channels.cs`

Seule opération qui crée un salon de guilde ; le seed (`SeedChannels.Create`) et
`POST /guilds/{guild_id}/channels` l'appellent. Ordre des refus :

1. guilde : `UnknownGuild`, `MissingAccess` (profil `Denied`) ;
2. 500 salons (`MaxChannelsPerGuild`) : `MaxGuildChannels` ;
3. type : type 6, `StoreChannelRequiresSku` ; type 21, `AppChannelRequiresApplication` ; puis un type
   qui n'est pas un salon de guilde modélisé (valeur hors de `ChannelKind`, ou famille `Private`) :
   `CannotExecuteOnChannelType` ; puis ce que la guilde permet à l'appelant (`CanCreate`, « Fonctionnalités
   de la guilde ») : `AnnouncementChannelRequiresNews` (type 5) ou `CannotExecuteOnChannelType` (13, 16) ;
4. parent, par `CheckParent` (invariants plus bas) ;
5. nom hors de 1 à 100 points de code : `InvalidChannelName` ;
6. `topic` plus long que `TopicMaxLength` du type : `InvalidChannelTopic` ;
7. famille voix : `ChannelBitrateTooHigh`, puis `InvalidChannelUserLimit` ;
8. famille forum : les tags, un par un (`DuplicateTagName`, `UnknownForumEmoji` ; les ID envoyés sont ignorés), puis
   l'emoji de réaction (`UnknownForumEmoji`) ;
9. overwrites envoyés (« Overwrites », plus bas).

`InvalidChannelTopic`, `ChannelBitrateTooHigh` et `InvalidChannelUserLimit` portent la borne du type
dans `Limit`. Puis l'ID est alloué (ou l'ID explicite retenu), le salon ajouté, et un `ChannelCreated` publié.
Un refus n'alloue aucun ID.

### `UpdateChannel(caller, input)`

Salon de guilde, ordre des refus :

1. salon : `UnknownChannel`, `MissingAccess` ;
2. `type` présent et différent du type courant :
   - `ChannelTraits.ConvertibleTo(kind)` vide : `ChannelTypeNotChangeable` ;
   - sinon, cible hors des conversions permises à l'appelant (`AllowedConversions`) :
     `InvalidChannelType`, avec `Choices` = `ChannelTraits.TypeChoicesOf(kind, allowed)` ;
3. parent, si `ChangeParent` et que la valeur diffère du parent courant : `CheckParent` avec le
   type **après** conversion ;
4. nom : `InvalidChannelName` ;
5. `topic` trop long : `InvalidChannelTopic` (par REST, le validateur l'a déjà refusé) ; puis `topic`
   non vide sur un salon vocal : `ChannelTopicNotAllowed` (observé avec une seule valeur, UR-010 ;
   que tout texte soit refusé est une hypothèse) ;
6. famille voix : `ChannelBitrateTooHigh`, puis `InvalidChannelUserLimit` ;
7. famille forum : les tags, un par un (`DuplicateTagName`, `UnknownTag`, `UnknownForumEmoji`), puis l'emoji de
   réaction (`UnknownForumEmoji`) ;
8. overwrites envoyés (« Overwrites », plus bas).

La conversion s'applique d'abord : les autres champs sont jugés et écrits contre le nouveau type.
Elle garde `RateLimitPerUser` (observé, UR-010). Toute mise à jour acceptée d'un salon de guilde
publie **un** `ChannelUpdated`, qu'une valeur change ou non (observé, UR-010) : type courant, parent
courant, `null` sur un salon sans parent ou corps vide compris.

Quand la mise à jour déplace le salon **dans une catégorie** (un parent différent du parent courant),
le même commit publie, juste après le fait du salon, un second `ChannelUpdated` : celui de la nouvelle
catégorie, inchangée (observé deux fois, UR-009). Non observés, donc sans fait de catégorie
(UR-178) :

- la catégorie que le salon quitte, qu'il en rejoigne une autre ou aucune (`parent_id: null`) ;
- un `parent_id` égal au parent courant ;
- le lot `UpdateChannelPositions`, qui ne publie que les salons dont la place change ;
- la création sous une catégorie (`CreateGuildChannel`).

La suppression d'une catégorie suit ses propres règles (`DeleteChannel`).

Un DM est rendu tel quel, sans fait. Un group DM ne prend que `name` (vide = effacé) et `icon`
(ADR 0014), et ne publie un `ChannelUpdated` que si l'un d'eux change (non observé).

### Conversion de type : deux lectures

- **Par type** : `ChannelTraits.ConvertibleTo(kind)`, texte ↔ annonces et rien d'autre. Elle dit
  quel salon se convertit et lequel ne se convertit jamais.
- **Par guilde** : `FakeDiscordState.CanBecome(caller, guild, target)`, le seul endroit où une
  conversion dépend de la guilde. Vrai pour `StateCaller.Fixture` ; pour `StateCaller.Bot`, faux si
  la cible est `GuildAnnouncement` et que la guilde n'a pas `NEWS` (amendement 05C de l'ADR 0005,
  § 5 ; [ADR 0018](../adr/0018-guild-features.md), « Fonctionnalités de la guilde » plus bas).

Conséquence : par REST, la conversion annonces → texte aboutit toujours, et texte → annonces
seulement dans une guilde avec `NEWS`. C'est un contrôle de l'appelant, pas un invariant : le seed
crée un salon d'annonces dans toute guilde.

### `DeleteChannel(caller, channelId)`

- Salon de guilde, dans l'ordre : `DeleteInvitesOfChannelUnderLock` (un `InviteDeleted` par invitation
  vivante, en ordre de création ; voir « Invitations »), `RemoveChannelUnderLock` (seule fonction qui
  retire un salon de l'état, avec ses messages des deux dictionnaires, sans fait par message), puis
  `ChannelDeleted` portant le salon tel qu'il était.
- Catégorie : dans le même commit, chaque enfant, par ID croissant, perd son parent et publie un
  `ChannelUpdated` qui le porte après la mutation ; puis le `ChannelDeleted` de la catégorie. Les
  enfants gardent position et messages.
- Les membres en vocal dans le salon le quittent, juste après le `ChannelDeleted` (« États vocaux »).
- Si un réglage de la guilde désignait le salon (`AfkChannelId`, `SystemChannelId`…), la référence
  est effacée dans le même commit et un `GuildUpdated`, qui la porte déjà effacée, **précède** le
  `ChannelDeleted` (observé pour le salon système, UR-016 ; les autres réglages extrapolés). Un réglage ne
  désigne jamais une catégorie.
- Ordre complet d'un salon vocal désigné, invité et occupé : `InviteDeleted`, `GuildUpdated`, `ChannelDeleted`,
  `VoiceStateUpdated`. Seul `GuildUpdated` avant `ChannelDeleted` est observé : la place des `InviteDeleted` avant
  eux et celle des `VoiceStateUpdated` après sont des hypothèses (UR-088 ; UR-144 pour le vocal).
- DM 1:1 : rien n'est écrit, le salon est rendu tel quel. Group DM : ADR 0014.
- Fil : `ThreadDeleted` seul ; un salon parent retire ses fils sans fait (« Fils », « Suppression »).

### `UpdateChannelPositions(caller, guildId, placements)` — `FakeDiscordState.Guilds.cs`

Le lot de `PATCH /guilds/{guild_id}/channels` : vérifié en entier, puis appliqué en un commit, dans
l'ordre du tableau. Ordre des refus :

1. guilde : `UnknownGuild`, `MissingAccess` ;
2. plus d'une entrée qui porte un parent : `TooManyParentChanges`. Chacune compte, que sa valeur soit
   le parent courant ou `null`, qu'elle répète un salon ou nomme un ID inconnu (observé pour le parent
   courant et le salon répété, UR-009 ; `null` et l'ID inconnu : extrapolation) ;
3. invariants de parent du salon qui se déplace ; le refus porte `Index`, l'indice de l'entrée.

Une entrée dont l'ID n'est pas un salon de cette guilde est ignorée (observé pour un ID inconnu,
UR-009 ; salon d'une autre guilde : extrapolation).

Un `ChannelUpdated` par salon dont la position ou le parent diffère réellement après le lot, dans
l'ordre de première apparition ; un salon cité deux fois reçoit ses entrées dans l'ordre et un
seul fait. La valeur rendue est le nombre de salons changés.

### `ListGuildChannels(caller, guildId)` — `FakeDiscordState.cs`

Par ID croissant, pas par position (observé, UR-009). `GUILD_CREATE.channels` suit le même ordre. Pour l'appelant
`Bot`, un salon qu'il ne voit pas est omis (`IsViewedUnderLock`, « Permissions ») ; `GUILD_CREATE` les porte tous,
les non vus masqués (« Ce que la Gateway dit au bot »).

## Invariants

Tenus pour tout appelant, seed compris.

- **Parent** (`CheckParent`), vérifiés dans cet ordre :
  1. le parent existe et appartient à la même guilde : `InvalidChannelParent` ;
  2. le parent est une catégorie : `ChannelParentNotCategory` ;
  3. le salon n'est pas une catégorie (`CanHaveParent`) : `ChannelCannotHaveParent` ;
  4. la catégorie a moins de 50 enfants (`MaxChannelsPerCategory`) : `ChannelParentFull`.

  Un parent d'une guilde dont le bot n'est pas membre est déjà refusé par le premier : aucune
  règle de visibilité ne s'ajoute.
- **Nom** d'un salon de guilde : 1 à 100 points de code (`IsValidChannelName`). Par REST, le
  validateur l'a déjà refusé ; l'état le garde pour le seed.
- **500 salons** par guilde, threads exclus.
- **Blocs** : `Voice` non nul exactement pour la famille voix, `Forum` exactement pour la famille
  forum.

## `position`

- Une valeur stockée, propre au salon, non unique. Aucune opération ne renumérote un autre salon :
  ni la création, ni le déplacement, ni la suppression (observé pour le déplacement, UR-009).
- Défaut à la création (`DefaultPosition`) : `1 + max(position)` parmi les salons de la guilde du
  **même groupe de tri**, toutes catégories confondues ; `0` s'il n'y en a pas.
- Un déplacement (`parent_id`) ne change que `ParentId`.

## `StateFailure`

`StateFailure(Kind, ResourceId, Limit, Field, Index, Choices)` (`State/StateResult.cs`). Le refus
reste unique ; les champs facultatifs ne servent qu'au message de la réponse :

| Champ | Renseigné par | Sert à |
| --- | --- | --- |
| `Limit` | `InvalidChannelUserLimit` (99 en voix, 10000 en stage) | la borne citée par le message |
| `Field` | `InvalidGuildChannelReference` | le champ de la réponse |
| `Index` | un refus de parent de `UpdateChannelPositions` | le chemin `N.parent_id` |
| `Choices` | `InvalidChannelType` | la liste de `BASE_TYPE_CHOICES`, croissante |

## Faits publiés

Les salons hors fils n'ont pas d'autre fait propre que `ChannelCreated`, `ChannelUpdated` et
`ChannelDeleted`, qui portent le `ChannelSnapshot`. Les fils ont les leurs : `ThreadCreated`,
`ThreadUpdated`, `ThreadMembersUpdated` et `ThreadDeleted` (ceux de `ThreadUpdated` : « Fils », « Archivage et verrou »).

| Mutation | Faits, dans l'ordre |
| --- | --- |
| création (seed ou `POST`) | `ChannelCreated` |
| `UpdateChannel` | salon de guilde : toujours un `ChannelUpdated`, suivi de celui de la catégorie quand le salon y est déplacé ; group DM : si une valeur change ; DM : aucun |
| `UpdateChannelPositions` | un `ChannelUpdated` par salon changé |
| suppression d'un salon | un `InviteDeleted` par invitation vivante, puis `GuildUpdated` si un réglage le désignait, puis `ChannelDeleted`, puis un `VoiceStateUpdated` par membre en vocal (`GuildUpdated` avant `ChannelDeleted` observé, UR-016 ; les places d'`InviteDeleted` et de `VoiceStateUpdated` sont des hypothèses, UR-088) |
| suppression d'une catégorie | `ChannelUpdated` par enfant (ID croissant), puis `ChannelDeleted` |
| message créé dans le salon | `MessageCreated` seul : pas de `ChannelUpdated` pour `LastMessageId` |
| création d'un fil | `ThreadCreated`, `ThreadMembersUpdated` (le créateur), puis `MessageEdited` du message d'origine et `MessageCreated` du message 18, quand il y en a |
| suppression d'un fil | `ThreadDeleted` |

- Après une conversion, le `ChannelUpdated` porte le nouveau type : c'est lui que rend le
  `CHANNEL_UPDATE`.
- Modifier une catégorie ne change rien chez ses enfants, sauf sa liste d'overwrites, que les enfants
  synchronisés reprennent (« Overwrites ») ; `channel.mdx` n'annonce un `CHANNEL_UPDATE` que pour un enfant qui
  change.
- Le fait d'une catégorie qui reçoit un salon porte son instantané courant : la catégorie ne change
  pas, ses enfants ne sont lus que par leur `ParentId`.

Leur traduction en dispatchs : ADR 0013, § 7, et [`gateway.md`](gateway.md).

## Lectures de portée

`ResolveChannelScope(caller, channelId, required, requiredInThread)` et `ResolveGuildScope(caller,
guildId, profile)` (`State/RouteScopes.cs`) : lectures sous le verrou, par `GuildAccess`, qui n'écrivent
ni ne publient rien. Elles rendent `ChannelScope(ChannelId, Schema, IsForumLike)` (faits immuables : un
forum ou un media ne se convertit jamais, un fil reste un fil) ou l'ID de la guilde. `requiredInThread`
remplace `required` quand le salon est un fil. Usage : [`rest-pipeline.md`](rest-pipeline.md), « Portée ».

## Seed des salons

API publique : ADR 0013, § 6. `SeedChannels.Create` (`Seed/SeedChannels.cs`) sert toutes les
poignées (`SeededGuild`, `SeededCategory`) :

1. `name` nul : `ArgumentNullException` ; hors de 1 à 100 points de code :
   `ArgumentOutOfRangeException` ;
2. ID explicite nul : `ArgumentOutOfRangeException` (`SeedGuard.ValidateId`) ;
3. options, d'après les traits du type : `Topic` sur un type sans topic, `Nsfw` vrai sur un type
   sans `nsfw`, `Slowmode` non nul sur un type sans slowmode (la catégorie seule, parmi les types
   semés) : `ArgumentException` ; `Topic` trop long, `Slowmode` hors de 0 à 21600, `Position`
   négative : `ArgumentOutOfRangeException`. Les messages nomment le type avec son article (« A
   category has no slowmode. », « an announcement channel ») ;
4. `CreateGuildChannel(StateCaller.Fixture, …)` ; un refus d'état devient
   `InvalidOperationException` (`SeedGuard.Unwrap`) : guilde ou catégorie disparue, catégorie ou
   guilde pleine, ID déjà attribué.

Les réglages vocaux ne sont pas dans le seed : valeurs par défaut, modifiables par REST.

## Fils (M4-REST-01)

Décision : [ADR 0020](../adr/0020-threads.md) (proposée). **Livré (01A à 01H)** : le modèle, la création dans un salon
texte ou d'annonces, les forums et media (tags, drapeaux, posts, `PINNED`), la lecture, la modification et la suppression,
les messages d'un fil, ses membres, l'archivage, le verrou, les listes, les permissions, le seed, les webhooks et les
interactions dans un fil. Refus REST, messages
et hypothèses T1 à T39 : [`rest-validation.md`](rest-validation.md), « Fils » ; dispatchs : [`gateway.md`](gateway.md),
« Fils ». Les permissions citées sont celles de la section « Permissions » : rien n'y est redéfini.

Les faits d'un fil que le bot voit sont traduits en `THREAD_*` et `GuildProjection.Threads` remplit
`GUILD_CREATE.threads` ; les messages d'un fil sont dispatchés comme ceux d'un salon.

### Modèle

Types et bloc : `State/Threads.cs`. Opérations : `State/FakeDiscordState.Threads.cs` (création),
`FakeDiscordState.ThreadMembers.cs` (membres), `FakeDiscordState.ThreadUpdates.cs` (modification),
`FakeDiscordState.ThreadArchival.cs` (archivage et verrou), `FakeDiscordState.ThreadLists.cs` (listes) et
`FakeDiscordState.Forums.cs` (posts, tags, pin).

- **`ChannelKind`** : `AnnouncementThread = 10`, `PublicThread = 11`, `PrivateThread = 12`. **`ChannelFamily.Thread`**.

  | Type | `Family` | `SortGroup` | `CanHaveParent` | `IsMessageable` | `TopicMaxLength` | `HasNsfw` | `HasSlowmode` |
  | --- | --- | --- | --- | --- | --- | --- | --- |
  | fils (10, 11, 12) | `Thread` | `None` | non (son `ParentId` est un salon, pas une catégorie) | oui | — | non | oui |

  `HasThreadDefaults` reste faux pour un fil. `ConvertibleTo` est vide : un fil ne change jamais de type.
- **`ChannelEntity.Thread`** (`ThreadSettings`), non nul si et seulement si la famille est `Thread` (invariant des
  blocs) : `OwnerId`, `Archived`, `ArchiveTimestamp`, `AutoArchiveDuration` (minutes), `Locked`, `Invitable` (faux
  seulement pour un fil privé qui le demande), `CreateTimestamp`, `LastActivityAt` (la création, puis chaque message),
  `StartedFromMessage` (le fil a un message de départ projeté), `Members` (`SortedDictionary` `UserId` →
  `ThreadMembership(JoinedAt, Flags)`). `ParentId` est le salon parent. `LastActivityAt` est aussi remis à l'instant par
  un désarchivage et un changement de durée. Le `PINNED` (`1 << 1`) des `Flags` du salon exempte de l'archivage et est
  retiré par un archivage ; seul le `PATCH` d'un post le pose. Le parent porte `LastThreadArchiveTimestamp`
  (`NextArchiveTime`). `AppliedTagIds` (`ImmutableArray<ulong>?`) est **non nul si et seulement si** le fil est un post,
  vide compris : c'est ce qui distingue un post d'un autre fil.
- **Compteurs** : aucun n'est stocké. `ChannelEntity.MessageIds` est un `ChannelMessageIds` (les IDs des messages du
  salon, hors éphémères) qui compte aussi tout ID qui y est entré : `MessageCount` est son `Count`,
  `TotalMessageSent` son `EverAdded`. Aucune opération d'envoi ou de suppression n'a donc à les tenir, et le message de
  départ, qui n'y entre pas, n'est jamais compté. L'instantané retire des deux le premier message d'un post, présent ou
  déjà supprimé (`ChannelEntity.ToSnapshot`, T10).
- **Rangement.** Le fil est dans `_channels`, comme tout salon. `GuildEntity.ThreadIds` (`SortedSet`) et
  `ChannelEntity.ThreadIds` du parent le référencent ; `GuildEntity.ChannelIds` **ne contient jamais un fil**
  (`ThreadStateTests`). `StateProjection.Channels` les contient ; `GuildProjection.Threads` en porte une partie (voir
  « Archivage et verrou »). Les énumérations de `guild.ChannelIds`, une à une :

  | Énumération | Fils |
  | --- | --- |
  | les 500 salons (`CreateGuildChannel`), les 50 enfants d'une catégorie (`CheckParent`), `DefaultPosition`, les enfants d'une catégorie supprimée, le lot de positions | non : inchangés, sans code |
  | `ListGuildChannels`, `channels` de `ProjectGuildUnderLock` | non ; les fils ont leurs listes (`ListActiveThreads`, `GuildProjection.Threads`) |
  | catégorie vue si un enfant est vu (`IsViewedUnderLock`) | non : le parent d'un fil n'est jamais une catégorie |
  | `FindRecentMessagesOf` (purge d'un ban) | **oui** : elle parcourt aussi `guild.ThreadIds` ; un `MessagesBulkDeleted` ou `MessageDeleted` par fil, comme par salon |
  | lot de positions (`PATCH /guilds/{guild_id}/channels`) | un ID de fil est ignoré comme un ID inconnu |

  Les réglages de guilde et `CheckParent` refusent un fil comme cible : il n'est pas dans `ChannelIds`.
- **Hors des fils** : invitations (`ResolveInvitableChannel`), webhooks (`ResolveWebhookChannel`), overwrites
  (`ResolveOverwrittenChannelUnderLock`, après la permission), états vocaux (contrôle de famille existant) et création
  de fil refusent la famille `Thread` par `CannotExecuteOnChannelType` (50024). `CreateGuildChannel` refuse les types
  de fil comme un type non modélisé.
- **`ChannelSnapshot.Thread`** (`ThreadSnapshot`) : les champs du bloc, les compteurs, `MemberCount` (plafonné à 50 par
  `ThreadWire`, pas dans l'état) et `BotMember` (`ThreadMemberSnapshot?`, l'adhésion du bot au moment de l'instantané).
  `BotMember` n'est rempli que par `SnapshotOfChannelUnderLock` (création, `GetChannel`, `DeleteChannel`,
  `MessageSnapshot.Thread`), pas par `ChannelEntity.ToSnapshot()`.
- **Portée** : `ChannelSchema.Thread`. La portée ne rend toujours rien de mutable ; le type d'un fil et son parent ne
  changent pas.
- **`StateFailureKind`** des fils : `ThreadAlreadyCreated` (160004), `InvalidThreadType` (`Choices` : les types permis
  dans ce parent), `InvalidMessageType` (50068), `MaxThreadMembers` (30033), `ThreadArchived` (50083) et `ThreadLocked`
  (160005) ; ceux des forums : `UnknownTag` (10087), `TagRequired` (40067), `NoTagForNonModerators` (40066), `DuplicateTagName` (40061),
  `MaxPinnedThreads` (30047), `UnknownForumEmoji` (400 `10014`) et `MaxForumTags` (seed seulement : une requête est refusée
  sur son corps). `UnknownMember` sert au membre de fil absent.

### Fil vu et permissions

`IsViewedUnderLock` renvoie vers `IsThreadViewedUnderLock` pour un fil : le parent est vu par ce membre, et, pour un fil
privé, le membre est dans le fil ou a `MANAGE_THREADS` dans le parent. Le jugement sur le parent est `ThreadAccessUnderLock`,
qui rend un `ThreadAccess` croissant : `None` (parent non vu), `Joined` (fils publics, et privés dont le membre est), `All`
(`MANAGE_THREADS`) ; le gain d'accès du bot le relit (« Ce que la Gateway dit au bot », « Fils »). Un fil n'est jamais vocal : vu et accessible se
confondent. L'accès (`GuildAccess.ResolveChannel`) rend `MissingAccess` pour un fil non vu. `Fixture` n'est jamais jugé.

Un fil n'a pas d'overwrite : les fonctions de calcul reçoivent le fil et lisent ceux du parent
(`OverwrittenChannelUnderLock`), y compris pour les permissions d'une application installée sans bot et le `tts` de ses
interactions (`MaySendTtsUnderLock`). Les filtres de mentions et de `tts` des routes de salon et des interactions n'ont
ainsi aucune règle propre aux fils (`ThreadPermissionTests`, `ThreadInteractionPermissionTests`).

La visibilité d'une commande (`FakeDiscordState.CommandVisibility.cs`) lit de même sur le parent le `nsfw`
(`threads.mdx`), les overwrites et les permissions de commande de salon ; ses messages nomment le parent et la
permission manquante y porte le nom `SEND_MESSAGES_IN_THREADS` (`LackedInChannel`). Tests :
`Interactions/ThreadCommandVisibilityTests`.

- **Valeur calculée** (`ChannelPermissionsUnderLock`, celle qui est **rendue** : `app_permissions`,
  `member.permissions`, salons résolus) : celle du parent, telle quelle, bit `SEND_MESSAGES` compris. Rien ne change dans
  ce qui est rendu.
- **Valeur effective** (`EffectivePermissionsUnderLock`, celle qui est **appliquée**) : sur la valeur du parent, le bit
  `SEND_MESSAGES` prend la valeur de `SEND_MESSAGES_IN_THREADS`, **avant** le retrait des permissions implicites.
  `MENTION_EVERYONE`, `SEND_TTS_MESSAGES`, `ATTACH_FILES` et `EMBED_LINKS` dépendent donc, dans un fil, de
  `SEND_MESSAGES_IN_THREADS` et non de `SEND_MESSAGES` (T33). Une liaison qui déclare `SEND_MESSAGES` n'a rien à changer.

### Création

`CreateThread(caller, CreateThreadInput)` crée un fil d'un salon texte ou d'annonces ; `CreatePost` (« Forums ») crée un
post. Les routes et le seed les appellent. Ordre des refus de `CreateThread` :

1. parent : `UnknownChannel`, `MissingAccess` ;
2. famille du parent autre que `Text` : `CannotExecuteOnChannelType` ;
3. appelant `Bot` : `CREATE_PRIVATE_THREADS` pour le type 12, `CREATE_PUBLIC_THREADS` sinon : `MissingPermissions`. La
   liaison `POST /channels/{channel_id}/threads` est unique et déclare `RoutePermissions.None` : ce refus suit donc le
   corps (T34) ;
4. fil d'un message : message absent du parent, `UnknownMessage` ; type hors de 0, 19, 20 et 23, `InvalidMessageType`
   (T8) ; drapeau `HAS_THREAD` déjà posé, que le fil existe encore ou non, `ThreadAlreadyCreated` (T4) ;
5. `type` (fil sans message) : absent, 12 en texte et 10 en annonces (le seed demande le fil public, `Public`) ; 11 ou
   12 en texte, 10 en annonces, sinon `InvalidThreadType` (T6) ;
6. nom hors de 1 à 100 points de code : `InvalidChannelName` (le validateur REST et le seed l'ont déjà refusé) ;
7. propriétaire inconnu : `UnknownUser` ; hors de la guilde : `UnknownMember`.

Puis, en un commit : l'ID (celui du message pour un fil d'un message, sinon `ResolveNewId`), le fil (`ArchiveTimestamp`,
`CreateTimestamp` et `LastActivityAt` à l'instant lu ; durée et slowmode par défaut du parent, sinon 1440 et 0, T7), son
propriétaire comme premier membre, et :

- fil d'un message : `HAS_THREAD` (`1 << 5`) sur le message ; si le message n'est pas `LastMessageId` du parent, un
  message de type 18 dans le parent, ID neuf (T3) ;
- fil public sans message : un message de type 18 dans le parent, **ID du fil**, `HAS_THREAD` (T3).

Le message 18 a pour auteur le propriétaire, pour contenu le nom du fil et une référence `(guild_id, channel_id du fil)`
sans `message_id` (`MessageReferenceValue.MessageId` est nullable pour lui). Faits, dans l'ordre : `ThreadCreated`,
`ThreadMembersUpdated` (le propriétaire, `IsCreation`), `MessageEdited` (message d'origine), `MessageCreated` (message
18) (T5). Un refus n'alloue aucun ID.

**`thread` d'un message.** Non stocké : `Snapshot(message, guildId)` remplit `MessageSnapshot.Thread`
(`ThreadOfMessageUnderLock`) quand un fil de même ID que le message a pour parent le salon du message. Tous les
chemins qui rendent un message passent par là, ceux à jeton (interactions, webhooks) compris ; seul le message cité
(`referenced_message`), projeté par `MessageEntity.ToSnapshot`, ne le porte pas.

**Message de départ (type 21).** Jamais dans `_messages` : `_messages` a une clé par ID, et ce message porte l'ID du
message d'origine. `StarterMessageUnderLock(thread)` le projette pour un fil dont `StartedFromMessage` est vrai : ID du
fil, `ChannelId` du fil, auteur et instant du message d'origine (propriétaire du fil et `CreateTimestamp` si l'origine a
disparu), contenu vide, référence `(guild_id, channel_id du parent, message_id)`, message d'origine en
`ReferencedMessage` ou `null` (T1). `ListMessages` l'ajoute comme le plus ancien message du fil, `GetMessage` le rend
pour l'ID du fil ; `ListReactionUsers` y rend une liste vide ; il ne compte ni dans `MessageCount` ni dans
`LastMessageId`. `TryGetMessage` rend `CannotExecuteOnSystemMessage` pour lui, d'où les refus des écritures, traduits
comme pour tout message système : 403 à la suppression (observé, UR-023), 400 au pin (observé pour un message système,
UR-017), à la modification et à la réaction (T2) ; une réponse rend `CannotReplyToSystemMessage`, un transfert
`CannotExecuteOnSystemMessage` ; un lot de suppression l'ignore (observé).

### Messages d'un fil

Les opérations de messages, de pins, de réactions et de saisie résolvent un fil comme un salon. S'y ajoutent, dans
l'opération, après l'accès, la permission et l'existence du message, avant toute écriture (contrôles de
`FakeDiscordState.ThreadArchival.cs`) :

| Opération | Règle | Contrôle |
| --- | --- | --- |
| envoi | fil verrouillé, archivé ou non, bot sans `MANAGE_THREADS` : `ThreadLocked` (T16, T17), jugé juste après `SEND_MESSAGES` ; un fil archivé est désarchivé dans le commit, une fois que plus rien ne peut refuser le message, et garde son verrou | `CheckThreadNotLockedUnderLock`, `UnarchiveForNewMessageUnderLock` |
| envoi accepté (`CreateMessage`, message système d'un pin) | `LastMessageId`, `LastActivityAt` ; les compteurs suivent `MessageIds`. L'auteur devient membre par `JoinAsAuthorUnderLock` s'il est membre de la guilde, pas encore du fil, et que le fil a moins de 1 000 membres ; au-delà le message passe et personne n'entre (T9). Un envoi dédoublonné par son `nonce` n'ajoute personne | — |
| réponse et followup d'interaction, message de webhook | envoi **sans** membre ajouté (T9, ADR 0020, § 3) : ces opérations n'appellent pas `JoinAsAuthorUnderLock` ; elles désarchivent, même un fil verrouillé (route à jeton : aucune permission jugée), sauf pour un éphémère. Détail : « Webhooks et interactions » | `UnarchiveForNewMessageUnderLock` |
| modification par jeton (webhook, interaction, callback 7) | fil archivé : `ThreadArchived` ; le verrou ne la refuse pas, et la suppression passe toujours | `CheckThreadNotArchived` |
| modification, pin, retrait de pin | fil archivé : `ThreadArchived`, pour tout appelant (T15 ; le retrait de pin est une extrapolation) ; verrouillé sans `MANAGE_THREADS` : `ThreadLocked` | `CheckThreadMessagesWritableUnderLock` |
| ajout de réaction | fil archivé : `ThreadArchived` ; le verrou ne le refuse pas | `CheckThreadNotArchived` |
| suppression, lot de suppression, retraits de réactions | refusés au seul fil **archivé et verrouillé**, bot sans `MANAGE_THREADS` : `ThreadLocked`, le lot en entier (`threads.mdx`, « Locked Threads » ; code : T30). `MessageCount` baisse, `TotalMessageSent` non ; le premier message d'un post n'est pas compté (T10) | `CheckThreadMessagesRemovableUnderLock` |
| saisie | permise dans un fil archivé, qui le reste (T15) | — |

Faits d'un envoi, dans l'ordre : `ThreadUpdated` (désarchivage), `ThreadMembersUpdated` (auteur arrivé), `MessageCreated`
(T16). Le slowmode n'est pas appliqué, comme ailleurs ; `position` d'un message n'est pas modélisé.

### Membres

Code : `State/FakeDiscordState.ThreadMembers.cs`.

| Opération | Qui | Appelée par |
| --- | --- | --- |
| `JoinThread(caller, threadId, userId)`, `LeaveThread` | un utilisateur entre ou sort **de lui-même** | `PUT`/`DELETE …/thread-members/@me` (le bot), `SeededThread.AddMember`/`RemoveMember` (`Fixture`) |
| `AddThreadMember(caller, threadId, userId)`, `RemoveThreadMember` | le bot ajoute ou retire un utilisateur | `PUT`/`DELETE …/thread-members/{user_id}` |
| `GetThreadMember`, `ListThreadMembers(caller, threadId, after, limit)` | lectures, par ID d'utilisateur croissant | les deux `GET` |

- Toutes passent par `ResolveThreadUnderLock` : l'accès au salon (`UnknownChannel`, `MissingAccess`), puis
  `CannotExecuteOnChannelType` (50024, supposé : UR-221) si le salon n'est pas un fil. Aucune ne demande `VIEW_CHANNEL`
  au-delà de cet accès, ni à l'appelant ni à l'utilisateur ajouté : ajouter quelqu'un qui ne voit pas le parent réussit
  (supposé : UR-221). Les autres hypothèses de cette section sont en UR-205.
- Un membre de fil est toujours un membre de la guilde (`CheckGuildUserUnderLock` : `UnknownUser`, puis `UnknownMember`).
- **Ordre d'un ajout** : fil ; `SEND_MESSAGES` de l'appelant `Bot`, lue `SEND_MESSAGES_IN_THREADS` (la liaison la
  déclare) ; utilisateur ; fil privé non `invitable` : le bot doit en être le créateur ou avoir `MANAGE_THREADS`
  (`MissingPermissions`) ; déjà membre : succès sans fait ; 1 000 membres (`MaxThreadMembers`,
  `FakeDiscordState.MaxThreadMembers`). Par REST, la portée juge `SEND_MESSAGES` **avant** l'opération, donc avant le
  genre du salon : hors d'un fil, un bot sans cette permission reçoit 403 `50013` et non `50024`. Le refus d'un fil
  verrouillé (`ThreadLocked`, bot sans `MANAGE_THREADS`) suit l'utilisateur et précède le fil non `invitable`.
  `JoinThread` suit le même ordre sans les deux permissions ni ce refus : ni entrer, ni sortir, ni retirer quelqu'un n'est
  refusé par le verrou.
- **Retrait** : fil ; `MANAGE_THREADS`, ou le bot créateur d'un fil **privé**, y compris quand l'ID visé est le sien ;
  un utilisateur absent du fil, inconnu compris : succès sans fait (T12). `LeaveThread` ne demande rien.
- **Messages système 1 et 2** (`RECIPIENT_ADD`, `RECIPIENT_REMOVE` ; `threads.mdx`, « New Message Types » : « when a
  user is added to or removed from a thread by someone else »). `AddThreadMember` et `RemoveThreadMember` qui changent
  réellement l'adhésion d'**un autre que le bot** créent, dans le fil, un message de type 1 ou 2
  (`CreateThreadRecipientMessageUnderLock`) : auteur le bot, contenu vide, `mentions` l'utilisateur visé. `JoinThread`,
  `LeaveThread`, l'arrivée du créateur et celle de l'auteur d'un message n'en créent pas. Là où les docs sont muettes
  (T31) : le fait `MessageCreated` suit `ThreadMembersUpdated` ; le message compte dans `MessageCount` et
  `TotalMessageSent` (T10) et devient `LastMessageId` ; dans un fil actif il vaut activité (`LastActivityAt`) ; dans un
  fil archivé il est créé sans désarchiver (T11) ; son auteur n'en devient pas membre ; il ne se supprime pas (types 1
  et 2 : `IsDeletableMessageType`). Son ID est alloué avant la première écriture.
- Un fil archivé prend et perd des membres sans être désarchivé (T11).
- **Départ de la guilde** (`RemoveGuildMember`, `LeaveGuild`, `ApplyBan`) : `RemoveFromThreadsUnderLock` retire
  l'utilisateur de tous les fils de la guilde, dans le commit, **sans fait**, avant le `MemberRemoved` (T22). Le
  propriétaire qui part reste `OwnerId` ; revenu, il n'est plus membre du fil.
- Fait : `ThreadMembersUpdated(Number, Thread, Added, RemovedIds, IsCreation)`, où `Thread` est l'instantané après la
  mutation (avant le message système) et `Added` porte un `ThreadMemberDetails` par membre : l'adhésion au fil et celle
  de la guilde avec son utilisateur (`MemberDetails`), sans présence. `IsCreation` distingue l'arrivée du propriétaire à
  la création. Le bot qui entre par un fait se lit dans `Thread.BotMember`.
- Le bot peut entrer dans un fil privé ou en sortir par chacune des quatre écritures, et y entrer par `CreateMessage` et
  `PinMessage`. Chaque fait est jugé à sa publication (« Ce que la Gateway dit au bot », « Fils »), sans suivi de la vue.
  Dans un fil privé que le bot ne voit pas, un `Pin` seedé à son nom l'y fait entrer : la modification et la date du pin,
  publiées avant l'entrée, lui sont tues, le message système non.

### Archivage et verrou

- `UpdateThread(caller, UpdateThreadInput)` : ordre des refus et permissions par champ dans `rest-validation.md`.
  `SetThreadMetadataUnderLock` écrit les métadonnées : `LastActivityAt` prend l'instant lu quand `Archived` ou
  `AutoArchiveDuration` change ; `ArchiveTimestamp` aussi, par `NextArchiveTime` pour un archivage ; archiver retire
  `PINNED`. Un nom qui change crée un message de type 4 dans le fil (`CreateThreadSystemMessageUnderLock` ; auteur : le
  bot, qui n'en devient pas membre ; contenu : le nouveau nom ; T19), son ID alloué avant la première écriture. Toujours
  un `ThreadUpdated`, même sans changement, suivi du `MessageCreated` du type 4.
- `SetThreadArchival(threadId, archived, locked)` sert le seed : il fixe les deux métadonnées, avec les mêmes écritures
  et le même fait, et rend `false`, sans rien publier, quand le fil est déjà ainsi.
- **Passe d'archivage** `ArchiveDueThreadsUnderLock(guild, now)` : pour chaque fil actif de la guilde sans `PINNED` dont
  l'échéance `LastActivityAt + AutoArchiveDuration` est `≤ now`, par échéance puis par ID croissants : `Archived = true`,
  `ArchiveTimestamp = NextArchiveTime(parent, échéance)`, un `ThreadUpdated`. Aucune horloge n'est lue si la guilde n'a
  pas de fil actif.
- **Quand elle est lancée.** Un fil se montre bien au-delà de ses routes (`thread` d'un message de son parent, salons
  `resolved` d'une interaction) et une écriture dans un fil échu ne doit pas le maintenir actif : la règle est donc
  **par guilde**, pas par fil. Elle n'a qu'un appelant, `RunDeadlinesUnderLock`, qui termine d'abord les sondages
  échus (« Sondages », « Où la passe est lancée »). La lancent, avant tout autre contrôle :
  - toute opération sur un salon ou un message de guilde, quel que soit le salon (`ResolveOperationChannelUnderLock`) ;
  - la création d'une interaction (`FindInteractionChannelUnderLock`) ;
  - les chemins qui atteignent un message sans résoudre son salon, par
    `RunDeadlinesOfChannelUnderLock(channelId, ref now)` : la réponse à une interaction (`RespondToInteraction`),
    les quatre opérations par jeton d'interaction (`ResolveInteractionTokenUnderLock`), l'exécution d'un webhook entrant
    (`ExecuteWebhook`, sur le salon du webhook), la lecture, la modification et la suppression d'un de ses messages
    (`ResolveWebhookMessageUnderLock`) et la photographie `GetInteractionOutcome`, qui **écrit** donc elle aussi ;
  - les listes de fils et les projections ci-dessous ;
  - toute opération qui peut changer ce que le bot voit (`TrackBotViewUnderLock` : rôles, rôles d'un membre, positions de
    salons, états vocaux), avant qu'elle n'écrive.

  Restent sans passe d'archivage, parce qu'ils ne montrent ni n'écrivent aucun fil : les autres opérations de guilde, de
  membre et de rôle (un membre qui part quitte ses fils, archivés ou non ; elles ne terminent que les sondages, par
  `ResolveOperationGuildUnderLock`), et les
  lectures d'inspection réservées aux tests (`FindChannel`, `FindMessage`), qui rendent l'état tel qu'il est écrit.
- **Helper des opérations.** `GuildAccess.ResolveChannel` sert aussi `ResolveChannelScope`, qui ne doit rien écrire : la
  passe n'y entre pas. `ResolveOperationChannelUnderLock(caller, channelId, ref DateTimeOffset? now)` lance
  `RunDeadlinesOfChannelUnderLock` pour la guilde du salon puis appelle `_access.ResolveChannel` ; toute **opération**
  résout son salon par lui, webhooks,
  overwrites, invitations, états vocaux et group DM compris. Il lit l'horloge au plus une fois et rend l'instant lu :
  l'opération s'en sert pour ses propres écritures, un seul instant par opération (`CreateThread`, dont le fil peut
  naître archivé, et les ajouts et retraits de membre compris). `ResolveChannelScope` garde `_access.ResolveChannel` et
  juge donc l'accès et la permission d'un fil échu sans l'archiver, ce qui ne change aucun refus de portée : ni l'un ni
  l'autre ne dépend de l'archivage.
- **Un commit à part.** La passe écrit et publie **avant** l'opération qui l'appelle, et n'en dépend pas : une opération
  ensuite refusée laisse les archivages échus écrits et leurs faits publiés. Sans abonné, rien n'est mis en file, comme
  toujours ; l'état, lui, est écrit.
- **Projections.** `ProjectUnderLock` lance la passe pour chaque guilde du bot **avant** de lire `_lastChangeNumber` :
  sinon une session neuve recevrait un `THREAD_UPDATE` que sa projection reflète déjà. `AddMember` du bot la lance
  après ses refus et **avant de publier le `MemberAdded` du bot** : ce fait ajoute déjà la guilde à `_botGuilds`, et un
  `ThreadUpdated` publié entre lui et `BotJoinedGuild` donnerait un `THREAD_UPDATE` avant `GUILD_CREATE`. Publiés avant,
  ils concernent une guilde qui n'est pas encore celle du bot : aucun dispatch, et `BotJoinedGuild` projette des fils
  déjà archivés. `SubscribeGateway` et `TakeProjection` **écrivent** donc dans l'état, et `ProjectInteractionGuild`
  n'est pas une lecture seule (elle peut publier des `ThreadUpdated`).
- **`GuildProjection.Threads`** : les fils actifs de la guilde **que le bot voit**, par ID croissant, chacun avec
  `BotMember`. `GUILD_CREATE.threads` l'écrit telle quelle : le filtre est ici, et nulle part dans `Gateway/`.
- **`NextArchiveTime(parent, instant)`**, pour tout archivage (passe, `PATCH`, seed) : l'instant tronqué à la seconde, et
  au moins une seconde après le dernier archivage d'un fil de ce parent (`ChannelEntity.LastThreadArchiveTimestamp`) :
  strictement croissant par parent, comme `pinned_at` (`NextPinTime`, UR-018). Raison : NetCord pagine les listes
  archivées par `before`, écrit `ToString("s")`, donc à la seconde et sans fuseau ; deux fils archivés au même instant
  se perdraient entre deux pages, ce qu'une horloge figée rend courant (T35). Les autres changements
  d'`ArchiveTimestamp` (création, désarchivage, durée) prennent l'instant lu, tel quel.
- `ThreadUpdated(Number, Thread, Unarchived)` : `Thread.BotMember` sert au `THREAD_MEMBER_UPDATE` d'un désarchivage.
- Listes (`FakeDiscordState.ThreadLists.cs`) : `ListActiveThreads(caller, guildId)` (profil d'accès de
  `ListGuildChannels` ; fils actifs **vus**, par ID décroissant) ; `ListArchivedThreads(caller, channelId, isPrivate,
  before, limit)` (salon, permission, puis parent de famille `Text` ou `Forum`, sinon `CannotExecuteOnChannelType` ; fils
  archivés du parent, 10 et 11 ou 12 selon la route ; `ArchiveTimestamp` décroissant, unique par parent ; `before`
  strict ; rend un `ThreadPage` avec `HasMore`). Les deux rendent l'adhésion du bot aux fils
  rendus (T23).

### Suppression

- `DeleteChannel` d'un fil : accès, `MANAGE_THREADS` (la liaison la déclare pour le schéma `Thread`,
  `rest-validation.md`, « Permission par schéma » ; l'opération relit la même constante), puis
  `RemoveChannelUnderLock` (messages des deux dictionnaires, réveil des interactions, retrait de `ThreadIds` de la
  guilde et du parent) et `ThreadDeleted(Number, Thread)`. Le message d'origine garde `HAS_THREAD`, sans fait (T21).
- `DeleteChannel` d'un parent : `RemoveThreadsOfChannelUnderLock`, après les invitations et avant le retrait du parent,
  retire chacun de ses fils par ID croissant, **sans fait** (T21).
- Message d'origine supprimé : rien pour le fil. Premier message d'un post supprimé : le post reste (T25).

### Forums

Code : `State/FakeDiscordState.Forums.cs`. Un salon media est traité comme un forum.

- **Réglages** (`ForumSettings`) : `AvailableTags` (liste ordonnée de `ForumTag(Id, Name, Moderated, EmojiId,
  EmojiName)`, `MaxForumTags` = 20) et `DefaultReactionEmoji` (`ForumEmoji`). Les `Flags` du salon portent `REQUIRE_TAG`
  (`1 << 4`) et, pour un media, `HIDE_MEDIA_DOWNLOAD_OPTIONS` (`1 << 15`) ; seul `UpdateChannel` les écrit
  (`ForumFlagsMask`).
- `CreateGuildChannel` et `UpdateChannel` jugent les tags (`CheckForumTagsUnderLock` : `DuplicateTagName`, `UnknownTag`
  pour un ID inconnu ou répété, `UnknownForumEmoji`, sauf l'emoji supprimé qu'un tag conservé porte déjà, UR-225) et
  l'emoji de réaction **avant** les overwrites et toute écriture, puis allouent les ID
  (`AllocateForumTagsUnderLock`) avant la première écriture. Le `PATCH` remplace la liste : une entrée dont l'ID est connu
  le garde. Un tag retiré sort de `AppliedTagIds` des posts du forum, archivés compris, sans fait pour eux (T24). La
  création ignore les ID envoyés.
- **`CreatePost(caller, CreatePostInput)`** (`CreateThreadInput`, `CreateMessageInput`, `AppliedTagIds`) rend un
  `PostSnapshot(Thread, Message)`. Ordre des refus : accès ; famille `Forum` ; `SEND_MESSAGES` du bot
  (`CREATE_PUBLIC_THREADS` ignoré) ; nom ; auteur (utilisateur puis membre) ; tags dédoublonnés ; permissions du contenu,
  lues dans le **forum** ; stickers. Tous les ID sont alloués avant la première écriture. En un commit : un fil public dont
  le premier message (type 0) a l'**ID du fil** (`BuildMessageUnderLock`, `StoreMessageUnderLock`, partagés avec
  `CreateMessage`), l'auteur comme propriétaire et membre, `LastMessageId` du forum = cet ID. Durée et slowmode par défaut
  du forum (T7). Faits : `ThreadCreated`, `ThreadMembersUpdated` (`IsCreation`), `MessageCreated`, puis `ThreadUpdated`
  si le post naît archivé ou verrouillé (seed). `NewPost` construit le fil et `StorePostUnderLock` écrit et publie : le
  post d'un webhook passe par les deux mêmes.
- **Tags d'un post** (`CheckPostTags(forum, current, wanted, requiresTag, mayModerate)`, création, `PATCH` et webhook) :
  chaque ID est un tag du forum (`UnknownTag`) ; sous `REQUIRE_TAG`, si `requiresTag`, un au moins
  (`NoTagForNonModerators` si tous les tags sont `Moderated` et que l'auteur ne modère pas, hypothèse UR-225, sinon
  `TagRequired`) ; un tag `Moderated` ajouté ou retiré demande `mayModerate` (documenté, `channel.mdx` ; le code `50013`
  du refus est à confirmer, T25, UR-225). L'appelant dit ce qui vaut pour l'auteur :

  | Auteur | Permission d'écrire (`SEND_MESSAGES`) | `mayModerate` | `requiresTag` | Propriétaire, membre |
  | --- | --- | --- | --- | --- |
  | `Bot` | jugée | `MANAGE_THREADS` du bot | oui | le bot, membre |
  | `Fixture` (seed) | non | oui | non | l'auteur donné, membre |
  | webhook entrant | non (route à jeton) | oui (T27) | oui (T27) | l'ID du webhook, aucun membre |
- **`PINNED`** (`UpdateThread`, posts seulement) : un seul post épinglé par forum (`CheckPostPinUnderLock`,
  `MaxPinnedThreads`) ; la passe d'archivage l'épargne ; archiver le retire. **Désépingler remet `LastActivityAt` à
  l'instant** : sans cela, un post inactif depuis longtemps serait échu avant d'être désépinglé, et son
  `archive_timestamp` dépendrait du moment de la lecture (T26, hypothèse, UR-225).

### Webhooks et interactions

Une route à jeton ne juge aucune permission : le **verrou** d'un fil ne l'arrête jamais, seul l'**archivage** le fait, et
seulement pour une modification (hypothèses T27 et T28, à confirmer : UR-208 pour l'exécution d'un webhook, UR-231 pour le
reste). Partout, l'auteur n'entre pas dans le fil
(T9, UR-221). Aucune de ces écritures ne change la vue du bot : elles n'ouvrent pas de `TrackBotViewUnderLock`, et
`IsWithheldFromBotUnderLock` tait leurs faits au bot qui ne voit pas le fil, sauf `INTERACTION_CREATE` et les éphémères
(tests : `Rest/Interactions/WebhookThreadTests`, `Interactions/ThreadInteractionTests`).

- **Envoi par webhook** (`ExecuteWebhook`) : `thread_id` désigne un fil du salon du webhook (`ChannelEntity.ThreadIds`),
  sinon `UnknownChannel`. Le message est construit (`BuildWebhookMessageUnderLock`, tous les ID alloués), puis
  `UnarchiveForNewMessageUnderLock` et `StoreMessageUnderLock`. Faits : `ThreadUpdated` si le fil était archivé, échu
  compris (le `ThreadUpdated` de la passe précède), puis `MessageCreated`. Ses permissions filtrées (mentions, `tts`) sont
  celles du parent.
- **Post par webhook** (`thread_name` en forum ou media, `CreateWebhookPostUnderLock`) : tags dédoublonnés et jugés par
  `CheckPostTags` (« Forums »), `NewPost`, puis `StorePostUnderLock` sans membre. `OwnerId` est l'ID du webhook. Faits :
  `ThreadCreated`, `MessageCreated`, sans `ThreadMembersUpdated`. `applied_tags` sans `thread_name` est ignoré
  (hypothèse).
- **Messages d'un webhook** (`ResolveWebhookMessageUnderLock`) : un message d'un fil n'est trouvé qu'avec le `thread_id`
  de ce fil, un message d'un salon qu'en son absence (`UnknownMessage`). Le `thread_id` est jugé sur le salon **actuel** du
  webhook : après un déplacement, un message d'un fil de l'ancien salon n'est plus atteint (`UnknownChannel`), un message
  de ce salon l'est encore. `EditWebhookMessage` refuse un fil archivé (`ThreadArchived`) avant tout autre contrôle du
  corps ; `DeleteWebhookMessage` l'accepte, archivé et verrouillé compris.
- **Création d'une interaction** : `CheckTakesInteractions` lève `InvalidOperationException` pour un fil archivé, après la
  passe ; et une commande dans un fil privé que l'utilisateur ne voit pas est refusée (`IsOutOfPrivateThreadUnderLock`).
  Détail : [`interactions.md`](interactions.md), « Dans un fil ».
- **Réponse et followup** (`CreateResponseUnderLock`, `CreateInteractionFollowup`) : un message non éphémère désarchive le
  fil archivé depuis l'interaction, `ThreadUpdated` puis `MessageCreated`. Le followup qui complète un callback 5
  désarchive de même, puis publie `MessageEdited`. Un éphémère n'est pas dans le fil : il ne le désarchive pas et son
  édition n'est pas refusée. L'édition par jeton et le callback 7 dans un fil archivé rendent `ThreadArchived` ; un 6, ou
  un 7 sans données, n'écrit rien et passe.

### Seed

`SeededTextChannel.Thread`, `PrivateThread`, `ThreadFromMessage` et `SeededForumChannel.Post` rendent un `SeededThread`,
qui porte les gestes de message d'un salon texte (`Message`, `EditMessage`, `DeleteMessage`, `Reaction`,
`RemoveReaction`, `Pin`, `Typing`), ceux des membres (`AddMember`, `RemoveMember`) et l'archivage (`Archive`,
`Unarchive`). `SeededForumChannel.Tag` ajoute un tag. `Seed/SeedThreads.cs` les sert :

1. `name` nul : `ArgumentNullException` ; hors de 1 à 100 points de code : `ArgumentOutOfRangeException` ; ID explicite
   nul : `ArgumentOutOfRangeException` ;
2. options (`SeededThreadOptions`) : `AutoArchiveDuration` hors de 60, 1440, 4320, 10080 et `Slowmode` hors de 0 à
   21600 : `ArgumentOutOfRangeException` ; `Invitable` faux hors d'un fil privé : `ArgumentException`.
   `AutoArchiveDuration` et `Slowmode` sont des `int?` : `null` prend la valeur par défaut du parent (T7), `0` est un
   slowmode nul demandé ;
3. `CreateThread` ou `CreatePost` en `Fixture` ; un refus devient `InvalidOperationException`, avec un message propre aux
   fils.

- L'auteur d'un `Message` seedé, et celui du message système d'un `Pin`, deviennent membres comme par REST ; `Reaction`,
  `Typing` et `EditMessage` n'ajoutent personne.
- `Archived` ou `Locked` à la création (`CreateThreadInput`) : le fil est créé puis archivé ou verrouillé dans le même
  commit ; son `ThreadUpdated` suit tous les faits de la création. `AppliedTagIds` hors d'un post, ou plus de cinq tags
  distincts : `ArgumentException`.
- `Archive(locked)` et `Unarchive(locked)` **fixent les deux métadonnées** : `Archived` par le nom du geste, `Locked` par
  le paramètre, faux par défaut. `Unarchive(locked: true)` rouvre donc un fil en le gardant verrouillé, et verrouille un
  fil actif ; `Archive()` sur un fil archivé et verrouillé le déverrouille. `InvalidOperationException` quand rien ne
  change (déjà archivé, ou déjà actif, avec ce verrou) ou que le fil n'existe plus. La passe précède le geste :
  `Archive()` sur un fil **échu** l'archive par la passe puis lève, faute de rien à changer.
- `AddMember` et `RemoveMember` : un tiers, ou le bot, entre ou sort **de lui-même** (`JoinThread`, `LeaveThread` en
  `Fixture`) : `ThreadMembersUpdated`, sans message système 1 ou 2, que seul un ajout ou un retrait par le bot produit.
  `InvalidOperationException` pour un geste sans effet (déjà membre, absent : amendement 04G de l'ADR 0004), un
  utilisateur hors de la guilde ou un 1 001ᵉ membre ; rien n'est écrit.
- `Message` dans un fil archivé le désarchive, comme l'envoi d'un utilisateur, et garde son verrou ; `EditMessage`,
  `Pin` et `Reaction` y lèvent (`ThreadArchived`). Le verrou ne refuse rien à `Fixture`.
- `Tag` (`AddForumTag`) : nom de 1 à 20 points de code (T24), 21ᵉ tag et nom déjà pris : `InvalidOperationException` ;
  publie le `ChannelUpdated` du forum. `Post` : contenu de 1 à 2000 points de code, auteur membre de la guilde, sans
  `REQUIRE_TAG`.
- Le propriétaire d'un fil et tout membre ajouté sont des membres de la guilde, bot compris.

## Salons privés

Décision : [ADR 0014](../adr/0014-private-channels-dm-and-group-dm.md). Les refus REST de ces routes
(statut, code, message, ordre) sont dans [`rest-validation.md`](rest-validation.md), « Salons privés » ;
le DTO du group DM, dans [`rest-pipeline.md`](rest-pipeline.md).

Le group DM (`ChannelKind.GroupDm`, type 3) est une ligne de la table de traits de la famille
`Private`, comme le DM : aucun groupe de tri, aucun parent, salon à messages. Il ajoute un bloc
`Group` (`GroupDmSettings(OwnerId, IconHash, ApplicationId, Managed)`), non nul si et seulement si le
type est 3 ; `ChannelSnapshot` le porte. `nicks` n'est pas modélisé, `flags` vaut `0`.

| Champ | DM (1) | Group DM (3) | Créé par le seed, avec le bot | Sans le bot |
| --- | --- | --- | --- | --- |
| `RecipientIds` | l'autre partie ; les deux sans le bot | les participants **autres que le bot**, dans l'ordre d'arrivée | ceux fournis | ceux fournis |
| `Name` | toujours `null` | `null`, ou 1 à 100 points de code | `null` ou le nom donné | idem |
| `Group.OwnerId` | — | le créateur | le bot | le premier destinataire |
| `Group.IconHash` | — | `null` ou un hash | `null` | `null` |
| `Group.ApplicationId` | — | l'application qui a créé le groupe | celle du fake | `null` |
| `Group.Managed` | — | créé par `gdm.join` | `true` | `false` |

`RecipientIds` est ce que `recipients` montre au bot : le bot n'y figure jamais. Propriétaire,
application et `managed` sont **stockés**, pas déduits de l'identité du bot : la projection JSON n'en
dépend pas.

### Invariants

Tenus pour tout appelant, seed compris.

1. **Pas de guilde.** Un salon privé n'a ni `GuildId`, ni parent, ni position, ni topic.
   `CreateGuildChannel` refuse toute la famille `Private`.
2. **La présence du bot est fixée à la création** (`BotAbsent`, « Salon privé sans le bot »). Créer un salon
   privé sans destinataire unique (group DM, DM entre deux utilisateurs) exige une identité de bot
   (`InvalidOperationException` sinon). Quand le bot quitte un group DM, le salon sort de l'état avec ses messages.
   Un salon `BotAbsent` ne sort jamais de l'état par une API publique : les routes lui répondent `50001` avant
   d'écrire, et le seed n'a aucun geste de fermeture.
3. **Destinataires** : des utilisateurs existants, distincts, dont aucun n'est le bot. Un group DM en a à la création
   de 1 à 9 avec le bot (`MaxGroupDmRecipients`), de 1 à 10 sans lui (`MaxGroupDmParticipants`) ; des retraits peuvent
   ensuite laisser le bot seul. Un DM entre deux utilisateurs en a exactement deux.
4. **Dix group DM au plus pour le bot** (`MaxGroupDmChannels`) : seuls comptent les groupes dont il fait partie. Un
   groupe quitté n'est plus dans l'état : il ne compte plus.
5. **Nom** : `null`, ou 1 à 100 points de code (`IsValidChannelName`) ; c'est l'unité de toute longueur
   de nom.
6. **Seuls les participants agissent.** `MayActIn(channel, userId)` : vrai pour tout utilisateur dans un
   salon de guilde ; dans un salon privé, pour un destinataire actuel, ou pour le bot s'il en fait partie.
   `CreateMessage`, `AddReaction`, `PinMessage` et `TriggerTyping` le contrôlent (`NotChannelRecipient`). Les
   messages d'une interaction n'y passent pas.

| Faute | Dans l'état | Par REST | Au seed |
| --- | --- | --- | --- |
| un bot comme destinataire d'un DM du bot, le bot lui-même compris | `CannotMessageUser` | 400 `50007` | `ArgumentException` pour le bot lui-même, levée par le seed sans passer par l'état |
| liste de group DM qui n'en décrit pas un (vide, plus de neuf — dix sans le bot —, doublon, le bot) | `ArgumentException` avant toute écriture | inatteignable | `ArgumentException` |
| DM entre un utilisateur et lui-même, ou avec le bot (`GetOrCreateUserDmChannel`) | `ArgumentException` | inatteignable | `ArgumentException`, levée par le seed sans passer par l'état |
| destinataire inconnu | `UnknownUser` | 400 `50033` (DM, traduit par le handler) | `InvalidOperationException` |
| onzième group DM | `MaxGroupDms` | inatteignable | `InvalidOperationException` |
| auteur ou utilisateur hors du salon | `NotChannelRecipient` | inatteignable | `InvalidOperationException` |

`MaxGroupDms` et `NotChannelRecipient` n'ont pas de fabrique `DiscordError` (le fake ne produit ni `30011`
ni ce refus par REST) ; `30004` n'est pas produit non plus. `50033` n'a pas de `StateFailureKind` : c'est la
traduction, propre à `POST /users/@me/channels`, de `UnknownUser` et des `access_tokens` (UR-003, observé).

### Opérations

- **`GetOrCreateDmChannel(CreateDmChannelInput)`** (`FakeDiscordState.cs`). Ordre : `UnknownUser`, puis
  `CannotMessageUser` (un utilisateur `IsBot`, le bot lui-même compris : un utilisateur connu, donc exclusif de
  `UnknownUser` ; observé pour un autre bot, par analogie pour lui-même, UR-003), puis le DM déjà ouvert (le plus ancien : rien n'est alloué ni publié, un ID
  explicite est ignoré), sinon création et `ChannelCreated`. Rend le salon et `Created`. Un utilisateur
  n'a jamais deux DM avec le bot.
- **`GetOrCreateUserDmChannel(CreateUserDmChannelInput(UserId, OtherUserId, Id))`**
  (`FakeDiscordState.PrivateChannels.cs`), sans `StateCaller` : le seed seul l'appelle. Ordre :
  `ValidateExplicitId` ; `UserId == OtherUserId` ⇒ `ArgumentException` « A DM is between two different users. » ; sous
  verrou, pas d'identité de bot ⇒ `InvalidOperationException` « The DM cannot be created: the bot identity does not
  exist yet. » ; l'un des deux est le bot ⇒ `ArgumentException` « The bot is not part of a DM between two users: open
  its own DM with GetOrCreateDmChannel. » ; premier utilisateur inconnu (`UserId` d'abord) ⇒ `UnknownUser` ; le DM déjà
  ouvert entre les deux, dans un ordre ou l'autre, est rendu avec `Created` faux (rien d'alloué ni de publié, un ID
  explicite ignoré) ; sinon l'ID, l'entité (`BotAbsent`, `RecipientIds` = `[UserId, OtherUserId]`) et
  `ChannelCreated`. Un refus n'alloue aucun ID.
- **`CreateGroupDmChannel(CreateGroupDmChannelInput(RecipientIds, Name, Id, WithBot = true))`**
  (`FakeDiscordState.PrivateChannels.cs`), sans `StateCaller` : le seed seul l'appelle, la route étant refusée en
  `50025`. Ordre : liste (`default`, vide, trop longue, doublon) ⇒ `ArgumentException` ; nom invalide ⇒
  `ArgumentOutOfRangeException` ; sous verrou, pas d'identité de bot ⇒ `InvalidOperationException` (dans les deux cas :
  elle sert à refuser le bot dans la liste), le bot dans la liste ⇒ `ArgumentException`, premier destinataire inconnu
  ⇒ `UnknownUser`, dix group DM du bot ⇒ `MaxGroupDms` (sauté sans le bot) ; puis l'ID, l'entité et `ChannelCreated`.
  Un refus n'alloue aucun ID. Sans le bot, la borne et le refus du bot ont leurs textes : « A group DM without the bot
  has between 1 and 10 participants. » et « The bot is not part of this group DM: it cannot be one of its
  recipients. ».
- **`UpdateChannel`** d'un group DM : `name` (`""` efface, `null` laisse) et `icon` (`ChangeIcon` +
  `IconHash` : le validateur a déjà jugé l'image en phase 1 ; l'état range le hash). Les champs de guilde
  sont ignorés. `ChannelUpdated` si une valeur change.
- **`DeleteChannel`** : DM 1:1, rien n'est écrit ; group DM, `LeaveGroupDmUnderLock` (`RemoveChannelUnderLock`
  puis `ChannelDeleted` portant le salon tel qu'il était).
- **`RemoveGroupDmRecipient(caller, channelId, userId)`** : accès, puis `CannotExecuteOnChannelType` si le
  salon n'est pas un group DM ; `userId` = le bot : il quitte le groupe (comme `DeleteChannel`) ; un
  utilisateur qui n'est pas destinataire (inconnu compris) : rien d'écrit, le salon est rendu tel quel ;
  sinon il est retiré et `ChannelRecipientRemoved` est publié, ses messages restent.
- **`CheckGroupDmRecipientAdd(caller, channelId, userId)`** : ne fait que les contrôles du `PUT …/recipients`
  qui lisent l'état, sans rien écrire : accès, `CannotExecuteOnChannelType`, `UnknownUser`. La route
  répond `50025` s'ils passent tous (aucun jeton OAuth2 n'est valide). Il n'existe aucune opération d'ajout.

### Faits et dispatchs attendus

| Mutation | Fait | Dispatch attendu | Intent |
| --- | --- | --- | --- |
| `Seed.GroupDMChannel` | `ChannelCreated` | `CHANNEL_CREATE` | `GUILDS` |
| `PATCH` : `name`, `icon` | `ChannelUpdated` si une valeur change | `CHANNEL_UPDATE` | `GUILDS` |
| le bot quitte le groupe | `ChannelDeleted`, salon tel qu'il était | `CHANNEL_DELETE` (hypothèse, UR-022) | `GUILDS` |
| retrait d'un autre destinataire | `ChannelRecipientRemoved` | **aucun** | — |
| `Seed.DMChannel`, premier appel | `ChannelCreated` | aucun : Discord n'envoie `CHANNEL_CREATE` que pour un salon de guilde | — |
| message, réaction | faits existants, `GuildId` nul | ceux d'un DM | `DIRECT_MESSAGES`, `DIRECT_MESSAGE_REACTIONS` |

Ces dispatchs sont ceux des salons dont le bot fait partie (« Salon privé sans le bot »).

Shard 0, comme tout salon sans guilde. Le fait de retrait est propre pour que `CHANNEL_UPDATE` ne soit pas
émis pour un changement de destinataires, que Discord n'annonce pas. L'intent est `GUILDS`, comme le disent
les docs (`gateway.mdx`) ; `DIRECT_MESSAGES`, par analogie avec `CHANNEL_PINS_UPDATE`, est l'alternative non
retenue (UR-022). Côté NetCord, ces trois dispatchs arrivent par `GuildChannelCreate`, `GuildChannelUpdate`
et `GuildChannelDelete` avec un `UnknownGuildChannel` de guilde `0`, sans toucher au cache : le fake n'y
adapte rien. Traduits depuis M3-03A (`ChannelDispatches`, [`gateway.md`](gateway.md)) : le `d` est l'objet de
`GET /channels/{channel_id}` d'un group DM, avec ses `recipients` que l'état joint au fait.

### Salon privé sans le bot

Décision : [amendement 14B de l'ADR 0014](../adr/0014-private-channels-dm-and-group-dm.md#amendement-14b--salon-privé-sans-le-bot)
(statut « Accepté » ; forme de l'API validée : UR-138 ; hypothèses à confirmer : UR-139). Deux salons : le DM entre
deux utilisateurs et le group DM sans le bot.

Interactions nées dans ces salons (`context` 2, clé `"1"` seule) : [`interactions.md`](interactions.md), « Salon privé
sans le bot ». Ce que la Gateway en reçoit : [`gateway.md`](gateway.md), « Traitement d'un fait ».

**Modèle.** Un bit par salon, écrit une fois :

- `ChannelEntity.BotAbsent` (`State/Entities.cs`, `internal bool BotAbsent { get; init; }`, `false` par défaut) : vrai
  pour un salon privé créé sans le bot, et pour lui seul. Aucune opération ne le réécrit (invariant 2 : la présence
  du bot est fixée à la création). `ChannelSnapshot.BotAbsent` (`State/Snapshots.cs`, propriété `init` comme `Group`)
  le recopie dans `ToSnapshot()`.
- `RecipientIds` garde son sens, « les participants autres que le bot » : dans un salon `BotAbsent`, ce sont **tous**
  les participants. Un DM entre deux utilisateurs en a deux, dans l'ordre des arguments.
- `Group` d'un groupe sans le bot : `new GroupDmSettings(OwnerId: RecipientIds[0], IconHash: null, ApplicationId: null,
  Managed: false)`. `GroupDmSettings.ApplicationId` est déjà nullable.
- Un prédicat, `IsBotDm(channel)` (`FakeDiscordState.PrivateChannels.cs`) : un salon de type `Dm` dont le bot fait
  partie. `FindDmChannelUnderLock` le lit (`FakeDiscordState.cs`) : le DM d'alice et de bob n'est le DM du bot ni avec
  l'une ni avec l'autre personne. La création d'une interaction le lit aussi (clé `"0"`, `context`, permissions).
  `GetOrCreateDmChannel` et `FindDmChannel` en héritent, et `POST /users/@me/channels`
  ouvre un DM neuf avec alice même si alice en a un avec bob.

| Salon privé | `Kind` | `BotAbsent` | `RecipientIds` | `Group` |
| --- | --- | --- | --- | --- |
| DM du bot | `Dm` | `false` | l'autre partie | — |
| DM entre deux utilisateurs | `Dm` | `true` | les deux | — |
| group DM du bot | `GroupDm` | `false` | 1 à 9 | bot propriétaire, application, `Managed` |
| group DM sans le bot | `GroupDm` | `true` | 1 à 10 | premier destinataire propriétaire, sans application, non `Managed` |

**Accès REST : un seul endroit.** `GuildAccess.ResolveChannel` (`State/GuildAccess.cs`) refuse au bot (`Bot`) un
salon privé `BotAbsent` par `MissingAccess`, à côté du contrôle d'adhésion d'un salon de guilde. Toutes les opérations
qui reçoivent un salon du bot y passent (`RouteScopes`, `TryGetMessage`, `CreateMessage`, `ResolveForward`, saisie,
pins, invitations, `UpdateChannel`, `DeleteChannel`, destinataires) : 403 `50001` partout, à la place du contrôle
d'adhésion et donc au même rang, avant `10008` et avant tout refus métier ; aucun handler de `Rest/` n'a de cas propre.
`Fixture` n'est pas contrôlé. Les routes à jeton n'y passent pas (« Appelant et visibilité ») : la réponse et les
followups d'une interaction née dans ce salon se créent, se lisent, s'éditent et se suppriment par le jeton. Aucun cas
propre non plus dans `UpdateChannel`, `DeleteChannel`, `RemoveGroupDmRecipient` et `CheckGroupDmRecipientAdd` : `Bot`
s'arrête à l'accès, et rien de public ne les appelle en `Fixture` sur un salon privé.

**Messages d'une interaction.** La réponse (`CreateResponseUnderLock`) et les followups
(`FakeDiscordState.InteractionWebhooks.cs`) créent leur `MessageEntity` sans passer par `MayActIn` : le bot reste
l'auteur de sa réponse dans un salon `BotAbsent`, et c'est voulu (amendement 14B, § 1).

**File de la Gateway : ces faits n'y entrent pas.** La présence du bot ne change jamais : il n'y a ni « avant » ni
« après » à comparer, contrairement à l'adhésion à une guilde, et la traduction, fonction pure du fait, ne peut pas le
savoir pour un fait qui ne porte que des IDs. L'état écarte donc ces faits à la source : `Publish`
(`FakeDiscordState.cs`) ne met pas en file un fait pour lequel
`IsBotAbsentChannelFactUnderLock(change)` (`FakeDiscordState.GatewayContext.cs`) est vrai ; `Gateway/` n'a rien à
filtrer. Le salon des faits de **contenu** (toutes les lignes du tableau sauf la première et la dernière) vient de
`ContentChannelOf(change)`, `null` pour un message éphémère ; le silence d'un salon de guilde non vu lit la même fonction
(« Ce que la Gateway dit au bot »).

| Fait | Écarté quand |
| --- | --- |
| `ChannelCreated`, `ChannelUpdated`, `ChannelDeleted`, `ChannelRecipientRemoved` | `Channel.BotAbsent` du snapshot (le salon d'un `ChannelDeleted` n'est plus dans `_channels`) |
| `MessageCreated`, `MessageEdited` | le salon de `Message.ChannelId` est `BotAbsent` **et** le message n'est pas éphémère (`EphemeralFlag` de `Message.Flags`) |
| `MessageDeleted` | le salon est `BotAbsent` **et** `IsEphemeral` est faux |
| `MessagesBulkDeleted`, `ReactionAdded`, `ReactionRemoved`, `ReactionsCleared`, `ReactionEmojiCleared`, `ChannelPinsUpdated`, `TypingStarted` | le salon de `ChannelId` est `BotAbsent` |
| tout autre fait, dont `InteractionCreated` | jamais |

Le salon se cherche dans `_channels` (absent ⇒ non écarté). Le signal des attentes d'interaction
(`ConcernsInteractionMessageUnderLock`, premier pas de `Publish`) reste **avant** le filtre : `WaitForAsync` voit la
réponse publique d'un salon `BotAbsent`. Le numéro de changement est alloué comme toujours : l'abonné voit des numéros
croissants, plus forcément consécutifs. Conséquences, sans autre code : `INTERACTION_CREATE` arrive (shard 0), un
éphémère est dispatché sous `DIRECT_MESSAGES` comme partout, et ni la réponse publique du bot, ni un message, une
réaction, un pin d'un participant, ni le `CHANNEL_CREATE` du groupe n'atteignent une session. Tout fait nouveau lié à un
salon s'ajoute à ce tableau : dans `ContentChannelOf` s'il dit ce qui se passe dans le salon, dans
`IsBotAbsentChannelFactUnderLock` s'il porte le salon lui-même.

C'est une **exception à « Unité atomique » de l'ADR 0003** (un fait committé reçoit un numéro et est mis en file), que
l'amendement 14B déclare. La projection n'a pas de filtre : la Gateway n'en lit que les guildes du bot
(`GuildProjection`), jamais un salon privé.

Le seed de ces salons (`DMChannelBetween`, `GroupDMChannel(…, withBot: false)`) est décrit dans « Seed ».

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (`DMChannelBetween`, `withBot: false`, premier destinataire propriétaire, pas de fermeture) | décision validée | UR-138 |
| un salon privé sans le bot existe pour une application installée par l'utilisateur ; le bot n'entre pas dans un group DM | documenté (`receiving-and-responding.mdx`, « Interaction Context Types » ; `topics/oauth2.mdx`, « Bot vs User Accounts ») | — |
| routes de salon ⇒ 403 `50001` (et non 404 `10003`) | hypothèse, extrapolée de la ligne « salon de guilde » (UR-001) | UR-139 |
| aucun dispatch de ce salon au bot (message, réaction, pin, `CHANNEL_CREATE`, réponse publique du bot) | hypothèse (celle d'UR-127, étendue) | UR-139 |
| groupe sans le bot : `owner_id` = le créateur, pas d'`application_id`, `managed` faux ; dix participants | documenté pour l'objet (`channel.mdx`) ; le choix du premier destinataire est une décision du seed | UR-138 |

## Guildes, propriétaire et adhésions

### Création

`CreateGuild(CreateGuildInput)` (`FakeDiscordState.cs`), sans `StateCaller` : le seed seul l'appelle.
`CreateGuildInput(Name, Id, OwnerId, IconHash, Description, EveryonePermissions, WithBot, Features)` ; `WithBot` est
faux dans l'état et vrai par défaut seulement dans `DiscordSeed.Guild`. Ordre :

1. `OwnerId` donné et utilisateur inconnu : `UnknownUser`, rien d'alloué ;
2. `WithBot` sans identité de bot : `InvalidOperationException` ; le bot propriétaire sans `WithBot` :
   `ArgumentException` ;
3. l'ID de la guilde, puis (sans `OwnerId`) celui du propriétaire synthétique, au même instant, tous deux
   résolus avant toute écriture ; un ID synthétique égal à l'ID explicite de la guilde lève
   `InvalidOperationException` ;
4. la guilde, `@everyone`, le propriétaire synthétique si besoin, les adhésions, un seul `GuildCreated`.

- **`@everyone`** : l'ID de la guilde, position 0, permissions `DefaultEveryonePermissions` sauf
  `EveryonePermissions`.
- **Propriétaire.** Toute guilde en a **un**, stocké (`GuildEntity.OwnerId`, jamais nul), qui est l'un de ses
  membres ; aucun repli sur le bot, aucune opération ne le retire, aucun transfert (pas d'`owner_id` dans le
  `PATCH`). Par défaut, c'est un utilisateur ordinaire `owner`, créé pour cette guilde : ni bot, ni
  `global_name`, ni avatar ; son ID est alloué **après** celui de la guilde. Avec `OwnerId`, l'utilisateur
  existant devient membre et rien de plus n'est alloué ; un `id` explicite ne vaut que pour la guilde.
- **Adhésions de création** : celle du propriétaire et, avec `WithBot`, celle du bot (la même si le bot est
  propriétaire). Adhésion ordinaire (clé `(guildId, userId)`, aucun rôle, `@everyone` implicite,
  `joined_at` lu sur l'horloge), **sans allouer d'ID**. `GuildCreated` les porte
  (`OwnerMember`, `BotMember`) ; il n'y a aucun `MemberAdded`. Le fait de l'utilisateur synthétique,
  `UserCreated`, le précède.
- Allocations : sans `OwnerId`, la guilde puis le propriétaire ; avec `OwnerId`, la guilde seule. `WithBot`
  ne change aucune allocation.

### Lectures et départs

| Lecture ou règle | Comportement |
| --- | --- |
| `owner_id` (`GET`/`PATCH /guilds/{guild_id}`, `GUILD_CREATE`) | le propriétaire stocké |
| `owner` de `GET /users/@me/guilds` | vrai si le propriétaire est le bot |
| `LeaveGuild(caller, guildId)` | profil `Hidden`. Bot non membre (même pour `Fixture`) : `UnknownGuild`. Bot propriétaire : `CannotLeaveOwnedGuild` (400 `50055`). Sinon l'adhésion du bot part (`MemberRemoved`) ; la guilde, ses salons, ses rôles et ses autres membres restent |
| `RemoveGuildMember` (expulsion) | voir ci-dessous |
| `BanGuildUser`, `BulkBanGuildUsers` | le propriétaire et le bot ne sont bannis par aucun appelant (`CannotBeBanned`) |
| timeout (`UpdateGuildMember`) | `MissingPermissions` pour le propriétaire et un membre `ADMINISTRATOR` (tout appelant, `IsOwnerOrAdministrator`) |
| listes de membres, `member_count` | comptent le propriétaire et le bot |

Pour l'appelant `Bot`, la hiérarchie des rôles s'ajoute à ces règles (« Permissions ») : elle refuse le bot lui-même
et le propriétaire à l'expulsion et au timeout. Le propriétaire stocké est celui du `is_owner` de Discord ; `Fixture`
n'est soumis ni aux permissions ni à la hiérarchie.

`CreateGuildInput` porte aussi `BotPermissions` (le rôle géré du bot, « Permissions », « Rôle du bot »).

### Réglages de la guilde

Fichiers : `State/GuildSettings.cs` (`GuildSettings`, `GuildDetails`, `Change<T>`), `State/GuildInputs.cs`
(`UpdateGuildInput`), `FakeDiscordState.Guilds.cs`.

- **`GuildSettings`** : un `record` immuable que tient `GuildEntity.Settings`. Il porte tout ce que
  `PATCH /guilds/{guild_id}` change et que l'objet guilde rend, sauf le nom, la description, l'icône et le
  propriétaire, qui restent sur l'entité : niveau de vérification, notifications par défaut, filtre de
  contenu, langue (`en-US` par défaut), délai et salon AFK (300 s par défaut), salons système, des règles, des
  mises à jour publiques et des alertes de sécurité, indicateurs du salon système, barre de boost, hash de
  `splash`, `banner`, `discovery_splash` et `home_header`. `features` n'en fait pas partie (« Fonctionnalités de
  la guilde »). `GuildSettings.Default` est le bloc d'une guilde neuve.
- **`UpdateGuild(caller, UpdateGuildInput)`** (profil `Hidden`, comme la lecture). Ordre : accès
  (`UnknownGuild`), `MANAGE_GUILD` pour le bot (`MissingPermissions`), puis chaque référence de salon, dans l'ordre du schéma de la spec (`afk_channel_id`,
  `system_channel_id`, `rules_channel_id`, `public_updates_channel_id`, `safety_alerts_channel_id`), par
  `CheckGuildChannelReference` ; **aucune écriture avant les contrôles**. Une référence vise un salon **de cette
  guilde** du bon type (AFK : voix ; les quatre autres : texte ou annonces) sinon
  `InvalidGuildChannelReference` avec `StateFailure.Field` ; une référence effacée, inchangée ou non envoyée
  n'est pas contrôlée.
- **Écriture** : nom, description et icône sur l'entité ; le reste construit le nouveau bloc par
  `current with { … }`, le compare à l'ancien (`updated != current`) et ne l'écrit que s'il diffère. Un seul
  `GuildUpdated` est publié, et seulement si quelque chose a changé ; une valeur égale à l'état courant ne
  publie rien.
- **Un réglage qui désigne un autre objet** (un salon) est effacé dans le **même commit** que la suppression
  de l'objet : `DeleteChannel` appelle `ClearChannelReferences` et publie un `GuildUpdated`, réglage déjà effacé,
  **avant** le `ChannelDeleted` (observé pour le salon système, UR-016 ; voir « `DeleteChannel` »).
- **Une valeur que plusieurs lecteurs rendent pareil se résout dans l'état**, jamais par un repli dans un
  `*Wire` : le propriétaire est `GuildEntity.OwnerId` (voir « Création »). Toute projection d'une guilde passe
  par `SnapshotOf(guild)`, sous le verrou ; `GuildDetails(Guild, Roles, MemberCount)` réunit la guilde, ses
  rôles (par ordre de création, `@everyone` d'abord) et le nombre de membres en une prise de verrou.
- **Champs synthétiques** (constantes de `GuildWire`, que l'état ne porte pas : le fake ne modélise aucun palier de
  boost) : `region` `"us-east"`, `max_members` 25000000 (les deux observés sur une guilde sans boost, UR-016, étape
  3 ; une valeur propre à la guilde n'est pas exclue), `max_video_channel_users` 25 (observé de même),
  `max_stage_video_channel_users` 50, `premium_tier` 0.
- **Champs à trois états (absent / `null` / valeur).** `Change<T>(IsSet, Value)` : `default` = non envoyé,
  `Change<T>.To(null)` = effacer (pour un `ulong?`, `Change<ulong?>`). Les entrées de guilde, de rôle, de
  membre et de commande l'utilisent ; les entrées de salon portent plutôt un indicateur `ChangeX` à côté de la
  valeur (« Champs et blocs »). Un champ où `null` veut dire « inchangé » reste un `int?` ou une chaîne
  nullable : NetCord n'envoie jamais `null`, et ce cas se teste par une requête brute.

### Fonctionnalités de la guilde

Décision et API publique : [ADR 0018](../adr/0018-guild-features.md). Réponses REST et hypothèses :
[`rest-validation.md`](rest-validation.md), « Types selon les fonctionnalités de la guilde ».

- **Modèle.** `GuildEntity.Features` et `GuildSnapshot.Features` : un `EquatableArray<string>` sans doublon
  (`DistinctFeatures`), dans l'ordre donné, vide par défaut. `CreateGuildInput.Features` le pose dans le commit de
  `CreateGuild` (le `GuildCreated` le porte). Hors de `GuildSettings` : `PATCH /guilds/{guild_id}` ne le change pas,
  `features` y est validé puis ignoré (M4-REST-10D).
- **`SetGuildFeatures(guildId, features)`** (`FakeDiscordState.Guilds.cs`), sans `StateCaller`, comme
  `CreateGuild` : le seed seul l'appelle (`SeedGuard.SetFeatures`), et `Architecture/RestIsolationTests` l'interdit à
  `Rest/`. Guilde inconnue : `UnknownGuild`. La comparaison se fait **en ensemble** : égal à l'ensemble courant,
  rien n'est écrit (l'ordre stocké reste) ni publié ; sinon la liste est remplacée et **un** `GuildUpdated` publié.
  Aucun salon n'est touché, aucun ID alloué.
- **Une seule lecture**, `HasFeature(guild, name)` (comparaison ordinale), et trois règles qui la consultent, les
  seuls endroits où un salon dépend de la guilde : `IsRequiredForCommunity` (suppression, ci-dessous),
  `CanBecome` (« Conversion de type ») et
  `CanCreate(caller, guild, kind)` (`FakeDiscordState.Channels.cs`), vraie pour `Fixture` ; pour `Bot`, fausse pour
  `GuildAnnouncement` sans `NEWS`, `GuildStageVoice` sans `COMMUNITY`, et toujours pour `GuildMedia`.
- **Refus d'une création** : `CreateGuildChannel` juge `CanCreate` au rang du type, après les refus des types 6, 21
  et non modélisés, avant le parent. Type 5 : `StateFailureKind.AnnouncementChannelRequiresNews`, **sans
  `Choices`** ; types 13 et 16 : `CannotExecuteOnChannelType`. C'est `DiscordError.AnnouncementChannelRequiresNews`
  qui compose la liste, depuis `ChannelValidators.GuildChannelTypes` moins 5 : `State/` ne dépend pas de `Rest/` et
  ne connaît pas cette liste, qui est un fait du fil.
- **Salons qu'une communauté ne perd pas** (`IsRequiredForCommunity`, `FakeDiscordState.Channels.cs`) : la guilde a
  `COMMUNITY` et le salon est son `RulesChannelId` ou son `PublicUpdatesChannelId`. `DeleteChannel` le juge pour le
  seul appelant `Bot`, après l'accès et `MANAGE_CHANNELS` et avant toute écriture
  (`StateFailureKind.ChannelRequiredForCommunity`). Il suffit que le réglage change ou que la guilde perde la
  fonctionnalité pour que le salon se supprime. `50086` n'est pas produit : aucune source ne dit quelle requête le
  rend.
- **Projections** : `GuildWire` (guilde et preview, donc `GUILD_CREATE` et `GUILD_UPDATE` par
  `GuildDispatches`), `UserWire` (`GET /users/@me/guilds`), `InviteWire` et `InteractionWire` (champ `guild` d'un
  payload d'interaction) rendent la liste du snapshot ; `GuildProjection` la porte pour le cache de NetCord, d'où
  `Interaction.Guild` la relit en transport `Gateway`.
- **Seed** (`SeedGuard.ReadFeatures`, avant l'état) : liste nulle pour `SetFeatures` ⇒ `ArgumentNullException` ; un
  nom nul, vide ou qui n'est pas fait de `A-Z`, `0-9` et `_` ⇒ `ArgumentException`, « '{name}' is not a guild
  feature name: Discord writes them in upper case, such as COMMUNITY. » ; un doublon compte une fois.
  `GuildFeatures` (`Seed/GuildFeatures.cs`, constantes `Community` et `News`) nomme ce que `HasFeature` lit.
- **Seed des salons** : aucune méthode ne demande ni n'ajoute de fonctionnalité. `MediaChannel`
  (`SeededGuild`, `SeededCategory`) rend une poignée `SeededForumChannel`, avec les options d'un forum.

### Adhésion et retrait d'un membre

- **`ResolveMember(caller, guildId, userId, profile, required)`** (`FakeDiscordState.Members.cs`) est la **seule**
  résolution d'une adhésion visée par une opération de membre : elle l'appelle sous le verrou. Ordre :
  `GuildAccess` (profil passé par l'opération, `Denied` par défaut ; `Hidden` pour la lecture, la modification par
  `…/members/{user_id}` et le don d'un rôle, voir le tableau de visibilité), puis la permission `required` (aucune par
  défaut), puis `UnknownUser` si l'utilisateur
  n'existe pas dans le fake, sinon `UnknownMember` s'il existe sans être membre. Les routes qui rendent un membre reçoivent un `MemberDetails`
  (adhésion **et** utilisateur détachés). Les deux codes sont observés (UR-019). Sur `GET` et `PATCH
  …/members/{user_id}`, la route répond `10013` avant même l'accès, par un préalable du pipeline
  ([`rest-pipeline.md`](rest-pipeline.md), « Ordre de la portée ») ; `ResolveMember` garde son ordre.
- **`AddMember(caller, AddMemberInput)`** : accès (profil `Denied`), `UnknownUser`, `UserBanned`,
  `MemberAlreadyExists`, premier rôle inconnu (`UnknownRole`, `@everyone` ignoré), administrateur avec un
  timeout (`MissingPermissions`), puis l'adhésion (`JoinedAt` donné en UTC, sinon l'horloge) et `MemberAdded`.
  `guild.Member(botId)` sur une guilde qui a déjà le bot échoue donc comme toute double adhésion. Contrôle et
  écriture communs avec `CreateUserAndMember` : « Rôles, pseudo et timeout d'un membre ».
- **`UpdateGuildMember(caller, UpdateMemberInput)`** sert `PATCH …/members/{user_id}` **et**
  `PATCH …/members/@me` : le validateur de `@me` met `request.Caller.UserId` dans l'entrée, avec
  `CurrentMember = true`, qui garde le profil `Denied` à cette route (non observée). Tout est vérifié
  avant la première écriture, dans cet ordre : `ResolveMember` ; les rôles, dans l'ordre reçu (`@everyone` est
  ignoré et les doublons écartés ; un rôle inconnu ou d'une autre guilde est ignoré pour l'appelant `Bot`, et
  `UnknownRole` pour `Fixture`, « Rôles, pseudo et timeout d'un membre ») ; le rôle géré ; les permissions et la
  hiérarchie des champs envoyés, pour l'appelant `Bot` (`CheckMemberUpdateUnderLock`, « Permissions ») ; le timeout,
  **seulement s'il est dans le futur** (un `TimeoutDuration` est d'abord converti en instant) : au-delà de `MaxMemberTimeoutDays` (28,
  `IsTimeoutTooFar`, que le validateur de la route appelle aussi) `InvalidMemberTimeout`, puis le propriétaire et
  un membre `ADMINISTRATOR` (`IsOwnerOrAdministrator`), en
  `MissingPermissions` (un timeout à effacer ou déjà passé n'est donc jamais refusé) ; la voix : membre absent de
  `_voiceStates` avec `ChannelId`, `Mute` ou `Deaf` renseigné (tout appelant : une règle de la cible, que le seed
  rencontre aussi) ⇒ `UserNotConnectedToVoice` ; enfin le salon de destination (`ResolveVoiceChannelUnderLock`,
  partagé avec `SetVoiceState` et `JoinVoiceChannel`).
- Les valeurs sont écrites champ par champ (pseudo, `""` ou `null` = effacé ; rôles ; `mute` ; `deaf` ;
  timeout ; `flags` ; avatar et bannière), et **un seul `MemberUpdated`** est publié si au moins une valeur du
  membre **change** ; la liste de rôles se compare comme un **ensemble**. Vient ensuite la voix : `ChannelId` à
  `null` ⇒ `EndVoiceStateUnderLock` ; un autre salon ⇒ `MoveVoiceState` (session et `self_*` gardés, `Suppress`
  recalculé) ; **un seul `VoiceStateUpdated`**, après le `MemberUpdated`, si le salon, `Mute` ou `Deaf` change
  pour un membre en vocal. Un déplacement seul ne publie pas de `MemberUpdated`. Ordre et absence : hypothèses.
  Une mise à jour qui ne change rien ne publie rien et rend le membre.
- **`AddMemberRole` / `RemoveMemberRole`** (`PUT`/`DELETE …/members/{user_id}/roles/{role_id}`,
  `ChangeMemberRole`) : `ResolveRole` (accès, `MANAGE_ROLES`, puis `UnknownRole` pour un rôle inconnu ou d'une autre
  guilde), `@everyone` ⇒ `UnknownRole`, puis `ResolveMember` (observé pour le `PUT`, UR-019), le rôle géré, le rôle sous
  le bot, que la requête change quelque chose ou non ; idempotents (le membre a déjà
  le rôle, ou ne l'a pas : `false`, aucun fait) ; sinon un `MemberUpdated`.
- **`CheckGuildMemberAdd(caller, guildId, userId)`** (`PUT …/members/{user_id}`) : accès (profil `Hidden`),
  `CREATE_INSTANT_INVITE`, puis `UserBanned` ; « déjà membre » n'est pas lu, le handler répondant `50025` avant (UR-019).
- **`RemoveGuildMember(caller, guildId, userId)`** (l'expulsion, et le retrait du seed) : accès, `KICK_MEMBERS`, puis le
  membre (`UnknownUser` si l'utilisateur est inconnu, `UnknownMember` s'il est connu sans être membre) ;
  puis la hiérarchie pour l'appelant `Bot` (le bot lui-même n'est pas sous lui-même : il quitte une guilde par
  `LeaveGuild`), puis `MissingPermissions` pour le propriétaire (**tout** appelant). Avec `Fixture` celui qui agit n'est
  pas le bot et l'adhésion du bot sort comme une autre. Un seul `MemberRemoved`, qui porte l'adhésion telle qu'elle était
  (rôles, pseudo, timeout). L'utilisateur, ses messages, ses réactions et ses DM restent ; aucun ban n'est
  posé ; `guild.Member(userId)` le fait revenir avec une adhésion neuve.
- **Bot retiré** (`LeaveGuild`, expulsion, `guild.RemoveMember(botId)`) : le tableau de visibilité
  s'applique dès le commit ; les routes à jeton ne changent pas ; une nouvelle interaction dans la guilde est
  refusée à l'exécution.
- Listes : `ListGuildMembersPage` par ID d'utilisateur croissant après `after` ; `SearchGuildMembers` par
  préfixe (nom ou pseudo, sans casse) par ID croissant ; `SearchGuildMembers` a le profil `Hidden`, les deux autres
  listes le profil `Denied` ; `SearchGuildMembersPage` (route hors spec que NetCord
  appelle) par `(joined_at en millisecondes, user_id)` décroissant, curseur `After`/`Before`.
  `MaxMemberTimeoutDays` = 28.

### Application installée sans utilisateur bot

Décision : [amendement 04L de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04l--application-installée-dans-une-guilde-sans-utilisateur-bot)
(statut « Accepté », forme de l'API validée : UR-134 ; hypothèses à confirmer : UR-135). L'installation ouvre les
routes de commandes de la guilde (ci-dessous) et autorise ses interactions (clé `"0"` : [`interactions.md`](interactions.md),
« Application installée sans utilisateur bot »).

**Modèle.** Une guilde a trois états, dont un seul bit est stocké :

| État | `GuildEntity.ApplicationAuthorized` | Bot dans `_members` |
| --- | --- | --- |
| non installée | `false` | non |
| installée sans le bot | `true` | non |
| installée avec le bot | indifférent | oui |

- **`GuildEntity.ApplicationAuthorized`** (`State/Entities.cs`, `internal bool`, `false` à la création) : un
  administrateur a autorisé l'application avec le scope `applications.commands` seul. Deux écritures, pas une de plus :
  `InstallApplication` le met à `true`, le départ du bot à `false`. Il n'entre ni dans `GuildSnapshot`, ni dans
  `GuildProjection`, ni dans `CreateGuildInput` : rien de ce que le bot lit d'une guilde ne le montre.
- **Une seule définition de « installée »**, dans `GuildAccess` (`State/GuildAccess.cs`) ; aucun autre fichier ne lit
  `ApplicationAuthorized` :

  ```csharp
  /// <summary>Whether the application is installed in a guild: its bot user is a member, or an administrator authorized it without the bot (ADR 0004, amendment 04L, § 1).</summary>
  internal bool IsApplicationInstalled(GuildEntity guild) => guild.ApplicationAuthorized || BotIsMember(guild.Id);
  ```

- **Invariants.** (1) Bot membre ⇒ installée, par construction : l'arrivée du bot n'écrit rien de plus (`CreateGuild`,
  `AddMember` et `BotJoinedGuild` ne changent pas). (2) Le commit qui retire l'adhésion du bot remet
  `ApplicationAuthorized` à `false` : une guilde que le bot quitte n'est plus installée, que l'autorisation ait précédé
  son arrivée ou non, jusqu'à un nouvel `InstallApplication`. (3) Une guilde installée sans le bot reste, pour les
  profils `Hidden` et `Denied`, pour `ResolveChannel` et pour le filtre d'adhésion de la Gateway, une guilde sans le bot.
  (4) Les commandes de la guilde, leurs permissions et la fenêtre de créations (`_commandCreates`) ne sont jamais
  retirées par la fin d'une installation : elles redeviennent lisibles à la suivante.

**Fait.** `internal sealed record ApplicationInstalled(long Number, ulong GuildId) : StateChange(Number);`
(`State/StateChange.cs`, à côté de `BotJoinedGuild`), parce qu'une mutation effective publie au moins un fait. Il n'a pas
de dispatch : `GatewayDispatches.Translate` le rend vide par son bras par défaut, et `MembershipGuildOf` l'ignore. La fin
de l'installation n'a pas de fait propre : elle est portée par le `MemberRemoved` du bot, dans le même commit.

**Opération** (`FakeDiscordState.Guilds.cs`) :

```csharp
/// <summary>Installs the application in a guild without its bot user (ADR 0004, amendment 04L). True when the guild was not installed; false, with nothing written, when it already was.</summary>
internal StateResult<bool> InstallApplication(StateCaller caller, ulong guildId);
```

Sous le verrou, dans cet ordre, sans rien écrire avant le dernier pas :

1. `_botId` nul ⇒ `InvalidOperationException` « The application cannot be installed: the bot identity does not exist
   yet. » (hors d'atteinte de la façade, qui crée l'identité avec le fake) ;
2. `_access.ResolveGuild(caller, guildId, GuildAccessProfile.Denied)` : `UnknownGuild` pour une guilde absente (le seul
   refus qu'atteint `Fixture`) ;
3. `_access.IsApplicationInstalled(guild)` ⇒ `false`, rien d'écrit, aucun fait, numéro de changement inchangé ;
4. `guild.ApplicationAuthorized = true`, `Publish(new ApplicationInstalled(NextChangeNumber(), guild.Id))`, `true`.

Aucun ID n'est alloué et l'horloge n'est pas lue.

**Départ du bot.** `LeaveGuild` (`FakeDiscordState.Users.cs`) et `RemoveGuildMember` quand `userId == _botId`
(`FakeDiscordState.Members.cs`) écrivent `guild.ApplicationAuthorized = false` entre le retrait de l'adhésion et le
`Publish` du `MemberRemoved`. Ce sont les deux seuls chemins : un ban ne retire jamais le bot (`CannotBeBanned`). Le
retrait d'un autre membre n'y touche pas.

**Visibilité : un troisième profil.** `GuildAccessProfile.Installation` (`State/GuildAccess.cs`), que seul
`CheckCommandScope` (`FakeDiscordState.Commands.cs`) passe, à la place de `Denied` :

```csharp
/// <summary>
/// The guild's application commands: what counts is the application's installation, not the bot's membership (ADR 0004, amendment 04L, § 2).
/// A guild where it is not installed answers <see cref="StateFailureKind.MissingAccess"/> (403 <c>50001</c>), and so does a guild that
/// does not exist (observed, UR-001).
/// </summary>
Installation,
```

| Profil `Installation`, appelant `Bot` | Résultat |
| --- | --- |
| guilde absente | `MissingAccess` (403 `50001`, observé sur la liste des commandes : UR-001) |
| guilde non installée | `MissingAccess` (403 `50001`, observé : UR-001) |
| guilde installée, avec ou sans le bot | la guilde |

`ResolveGuild` teste donc `profile == Installation ? IsApplicationInstalled(guild) : BotIsMember(guildId)` ; `Fixture`
n'est pas contrôlé, et une guilde absente lui reste `UnknownGuild`. Un seul profil sert la famille des commandes de
guilde : la réponse d'une guilde absente, propre à cette famille, se pose sur `Installation`. Huit des neuf routes
`/applications/{application_id}/guilds/{guild_id}/commands…` passent par `CheckCommandScope` (directement, par
`ResolveCommand` ou par `ResolvePermissionTarget`) : la règle est dans l'état seul, les handlers et les validateurs de
`Rest/Routes/Commands/` n'en savent rien, et l'ordre est « forme, puis accès » (E5 de
[`rest-validation.md`](rest-validation.md)). Dans une guilde installée sans
le bot, ces huit routes répondent comme dans une guilde du bot (liste, création, `PUT` en bloc, lecture, `PATCH`,
`DELETE`, limites `30032` et `30034`, les deux `GET …/permissions`). La neuvième, `PUT …/permissions`, rend 403 `20001`
sans lire l'état, dans toute guilde, installée ou non. Toutes les autres opérations gardent leur profil :
`GET /guilds/{guild_id}` et les sous-ressources observées comme la guilde y rendent 404 `10004`, ses autres
sous-ressources et ses salons 403 `50001` (tableau de visibilité, « `GuildAccess` »), `GET /users/@me/guilds` ne la
liste pas. Une installation n'est pas une adhésion : `READY.guilds`, `GUILD_CREATE` et le filtre d'adhésion de la
Gateway ne la voient pas.

**Seed.** `SeededGuild.InstallApplication()` (`Seed/SeededGuild.cs`, `public void InstallApplication()`) délègue à
`SeedGuard.InstallApplication(FakeDiscord fake, ulong guildId)` : `fake.ThrowIfDisposed()`, puis
`Unwrap(fake.State.InstallApplication(StateCaller.Fixture, guildId))`, sans retour. Aucun argument à valider, aucune
requête dans `Recorded.Requests`. Seul refus : la guilde disparue, description générique de `Unwrap`
(« Guild {id} does not exist in this fake. »). Il n'y a pas de geste inverse : une guilde `withBot: false` sans appel
dit déjà « non installée ».

**Tests** : `State/GuildAccessTests` (profil `Installation`, les autres profils dans une guilde installée sans le bot),
`State/GuildStateTests` (opération, fait unique, départ du bot), `Facade/SeedInstallApplicationTests` (seed, ce que le
bot voit par REST et Gateway), `Rest/Commands/GuildCommandRouteTests` et `CommandPermissionsRouteTests` (les neuf
routes), `Facade/SeedCommandPermissionsTests` (permissions, aucun dispatch),
`Conformance/Rest/CommandsConformanceTests`.

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (`InstallApplication()` sur `SeededGuild`, sans paramètre ni geste inverse, sans effet dans une guilde du bot) | décision validée | UR-134 |
| commandes de guilde acceptées avec `applications.commands` seul | documenté (`application-commands.mdx`, « Authorizing Your Application ») ; codes exacts non observés | UR-135 |
| le reste d'une guilde installée sans le bot se voit comme une guilde sans le bot (`10004`, `50001`) | hypothèse, extrapolée d'UR-001 | UR-135 |
| l'installation finit quand le bot part ou est expulsé, même si elle l'a précédé ; les commandes de la guilde et leurs permissions restent au registre | hypothèse | UR-135 |
| aucun `APPLICATION_COMMAND_PERMISSIONS_UPDATE` dans une guilde installée sans le bot | hypothèse (docs muettes : `gateway-events.mdx` ne dit pas qui reçoit l'event) | UR-135 |

### Rôles

Fichiers : `FakeDiscordState.Roles.cs` (lecture, modification, lot de positions, suppression, `ResolveRole`,
`MaxRolesPerGuild`) ; `CreateRole` et `ListGuildRoles` sont dans `FakeDiscordState.cs`. `CreateRole` sert la route
et le seed (`SeededGuild.Role`) ; `ListGuildRoles` sert la route de liste. Les rôles d'une guilde sont
`GuildEntity.RoleIds`, par ordre de création (`@everyone` d'abord) : c'est l'ordre de toute liste de rôles.
Discord rend l'ordre des ID, même quand les positions ne le suivent pas (observé, UR-024) : les deux
coïncident avec des IDs générés ; un seed aux IDs explicites désordonnés garde l'ordre de création.

**Positions et hiérarchie.** Plusieurs rôles peuvent partager une position (tous ceux que le bot crée sont en
1). Discord les départage par ID, le plus petit ID (le plus ancien) étant le plus haut (`permissions.mdx`,
« sorted by id » ; sens du départage : hypothèse). Le calcul suit cet ordre `(position, puis ID inversé)`
(« Permissions », « Hiérarchie »). Le rôle géré du bot est en position 249 (« Permissions », « Rôle du bot »).

- **`ResolveRole(caller, guildId, roleId, profile, required)`** : `GuildAccess` (profil passé par l'opération, `Denied`
  par défaut ; `Hidden` pour le don d'un rôle à un membre), puis la permission `required` (aucune par défaut), puis
  `UnknownRole` si le rôle n'existe pas **ou** appartient à une autre guilde. Les lectures, modifications et
  suppressions d'un rôle y passent sous le verrou. `ListGuildRoles` a le profil `Hidden` (observé, UR-001).
- **`CreateRole(caller, CreateRoleInput)`** : accès ; `MANAGE_ROLES` ; les bits demandés absents de ceux du bot (pas
  les permissions héritées d'`@everyone`) ; **limite avant toute allocation** : `MaxRolesPerGuild` (250,
  `@everyone` compris) sinon `MaxGuildRoles`, donc un refus ne consomme pas le générateur d'IDs ; puis l'ID, la
  position, l'entité, et `RoleCreated`. Position : celle donnée ; sinon **1** pour le bot (route REST), sans
  renumérotation ni `RoleUpdated` des autres rôles (observé, UR-024) ; sinon, pour le seed (`Fixture`),
  la pile du seed, sous ou au-dessus du rang du bot (« Permissions », « Rôle du bot ») : un test décrit sa
  hiérarchie par l'ordre de déclaration, ce que la règle de Discord (tous en 1) ne permettrait pas.
- **Permissions par défaut qui dépendent de l'état** : le validateur ne lit pas l'état, il pose
  `CreateRoleInput.InheritEveryonePermissions` quand le corps n'a pas de `permissions` ; l'état copie alors
  les permissions du rôle `@everyone` de la guilde (comportement documenté de la route). Le seed laisse
  `InheritEveryonePermissions` faux : sans `SeededRoleOptions`, un rôle seedé n'a aucune permission
  (« Permissions d'un rôle par le seed »).
- **Couleurs** : `colors` (`RoleColorsValue(Primary, Secondary, Tertiary)`) remplace les trois couleurs et prime
  sur `color` (déprécié, qui ne change que la couleur principale) ; une principale `null` garde l'actuelle.
  L'entité porte `Color`, `SecondaryColor` et `TertiaryColor` ; la projection écrit `color` et
  `colors.primary_color` de la même valeur.
- **`UpdateGuildRole(caller, UpdateRoleInput)`** : `ResolveRole` (`MANAGE_ROLES`), rôle sous le bot, bits **ajoutés**
  (`demandés & ~actuels`) absents de ceux du bot, puis les champs un à un ; `@everyone` se modifie
  comme un autre rôle. `RoleUpdated` n'est publié que si une valeur change. `UpdateRoleInput` : un champ à
  `null` est inchangé, sauf `Icon` et `UnicodeEmoji`, des `Change<string>` où `To(null)` efface.
- **`UpdateRolePositions(caller, guildId, placements)`** — lot de `PATCH …/roles`, validé en entier puis appliqué
  en un commit, dans l'ordre du tableau, comme `UpdateChannelPositions`. Ordre des refus : accès à la guilde ;
  `MANAGE_ROLES` ; **par entrée, dans l'ordre**, rôle inexistant dans la guilde (`UnknownRole`) puis hiérarchie
  (`RolePositionForbidden`), **le premier** refus étant rendu (« Permissions », « Hiérarchie »). Une
  entrée qui déplace `@everyone` est acceptée et **ignorée** : il reste en 0 (observé : 200, UR-024) ; les
  autres entrées du lot s'appliquent (extrapolation). Discord a alors aussi renuméroté les autres rôles de
  façon contiguë, ordre conservé, avec un `GUILD_ROLE_UPDATE` chacun : vu une fois, **non modélisé**. Les
  positions sont des **valeurs stockées** : aucune renumérotation des autres rôles, et un `position` absent
  ne change pas la valeur. Un `RoleUpdated` par rôle dont la position
  **diffère réellement** après le lot, dans l'ordre de première apparition (un rôle cité deux fois en reçoit
  un, avec la dernière valeur), pas un par entrée. La valeur rendue est la liste de **tous** les rôles de la
  guilde, par ordre de création.
- **`DeleteGuildRole(caller, guildId, roleId)`** : `ResolveRole` (`MANAGE_ROLES`), rôle géré (`ManagedRole`), rôle sous
  le bot, puis `@everyone` ⇒ `InvalidRole`. Dans le même commit, le rôle sort de `GuildEntity.RoleIds`, de `_roles` **et** de la liste `RoleIds` de chaque membre de la
  guilde ; un `MemberUpdated` par membre qui l'avait, **puis** `RoleDeleted` (ordre observé, UR-024 ; l'ordre
  entre plusieurs membres n'a pas été observé).

### États vocaux

`State/VoiceStates.cs` et `FakeDiscordState.VoiceStates.cs`. `_voiceStates` (clé `(guildId, userId)`) a une
`VoiceStateEntity` pour chaque membre **présent** dans un salon vocal ou stage, et pour lui seul : salon,
`SessionId`, `SelfMute`, `SelfDeaf`, `Suppress`. `Mute` et `Deaf` restent sur l'adhésion, leur seule place ;
`VoiceStateSnapshot` les y lit. Aucune connexion vocale n'est modélisée (`docs/vision.md`).

- **`SetVoiceState(caller, SetVoiceStateInput)`** : `ResolveMember`, puis `ChannelId` nul ⇒ départ ; sinon
  `UnknownChannel` (inconnu ou d'une autre guilde), `CannotExecuteOnChannelType` (famille autre que `Voice`).
  Rend `true` et publie un `VoiceStateUpdated` seulement si quelque chose change, session comprise. Changer de
  salon recalcule `Suppress` (vrai dans un stage). L'appelant `Bot` qui **entre** dans un salon sans `CONNECT`, ou plein
  sans `MOVE_MEMBERS`, est ignoré (`false`) : « Ce que la Gateway dit au bot », « Op 4 ».
  Appelée par l'op 4 pour le bot, avec l'ID de sa session.
- **Par l'ID du salon seul** (le seed, dont la poignée n'a pas l'ID de la guilde) :
  `JoinVoiceChannel(caller, channelId, userId, VoiceSelfFlags? flags)` et `LeaveVoiceChannel(caller, channelId,
  userId)`. La guilde se résout sous le verrou (`ResolveMemberOfChannelUnderLock` : `UnknownChannel`, salon sans
  guilde en `CannotExecuteOnChannelType`, puis `UnknownUser`, `UnknownMember`). `JoinVoiceChannel` juge ensuite la
  famille du salon, puis, sans `flags`, l'absence d'état vocal (`UserNotConnectedToVoice`) : `flags` nul déplace un
  utilisateur déjà en vocal sans toucher à sa session ni à ses `self_*`, `flags` donné remplace les deux `self_*`.
  `false`, sans fait, quand ni le salon ni les réglages ne changent. `LeaveVoiceChannel` refuse en
  `UserNotConnectedToVoice` un utilisateur hors vocal **ou dans un autre salon**.
- **ID de session.** Un état vocal existant garde le sien, quelle que soit l'opération qui l'a créé. Un état créé
  par `JoinVoiceChannel` reçoit `VoiceStateEntity.SeedSessionId(userId)` : `ffffffffffffffff` suivi de l'ID en seize
  chiffres hexadécimaux, 32 caractères comme une session de la Gateway, stable par utilisateur et égal à aucune
  d'elles : `EndVoiceStatesOfSession` ne le termine jamais.
- **`PATCH` d'un membre** : `UpdateGuildMember` lit `_voiceStates`, déplace ou termine l'état vocal et publie
  `VoiceStateUpdated` quand `Mute` ou `Deaf` change en vocal (« Adhésion et retrait d'un membre »). Ni
  `MOVE_MEMBERS`, ni `CONNECT`, ni limite d'utilisateurs.
- **Fin.** Un état vocal ne survit ni à l'adhésion, ni au salon, ni à la session. `EndVoiceStateUnderLock`
  le retire et publie le fait avec `ChannelId` nul : **avant** `MemberRemoved` (`LeaveGuild`,
  `RemoveGuildMember`, `ApplyBan`), dont l'adhésion est nommée par le fait ; **après** `ChannelDeleted`
  (`EndVoiceStatesOfChannelUnderLock`), par ID d'utilisateur croissant ; `EndVoiceStatesOfSession(sessionId)`
  quand la Gateway termine une session. Toute nouvelle opération qui retire une adhésion ou un salon doit
  l'appeler. Ordres et fin avec la session : hypothèses, UR-144.
- **Branchements prévus.** Routes `/guilds/{guild_id}/voice-states` : lecture de `_voiceStates`, `10065` si le
  membre n'y est pas.

### Présences

`State/Presences.cs` et `FakeDiscordState.Presences.cs`. `_presences` (clé : l'ID de l'utilisateur) n'a de ligne que
pour un utilisateur **non hors ligne** : `PresenceValue` porte un `PresenceStatus` (`Online`, `Idle`, `DoNotDisturb`),
des `ActivityValue` (`Name`, `Type`, `State`, `Details`, `Url`, `CreatedAt`) et des `PresencePlatform` (`Desktop`,
`Mobile`, `Web`, les clés de `client_status`, dans cet ordre). `PresenceSnapshot(UserId, Presence)` en est la valeur
détachée, `Presence` nul pour hors ligne. La présence appartient à l'utilisateur, pas à l'adhésion : elle ne change pas
quand il entre dans une guilde ou la quitte, et rien n'est publié à ce titre.

**`SetPresence(caller, SetPresenceInput)`**, sous le verrou :

1. `UnknownUser` ;
2. comparaison à la présence gardée **sans** `CreatedAt` (statut, activités dans l'ordre, plateformes) : identique, ou
   hors ligne pour un utilisateur déjà hors ligne ⇒ `false`, rien d'écrit ;
3. `CreatedAt` de chaque activité : celui de l'activité égale (tous ses autres champs) de la présence précédente si elle
   y était, sinon l'instant de la mutation (`ReadClock`, lu une fois) : « joue à X » ne redémarre pas quand seul le
   statut change ;
4. la ligne est écrite, ou retirée pour hors ligne ;
5. un `PresenceUpdated(Number, GuildId, Presence)` (`State/StateChange.cs`) par guilde dont l'utilisateur est membre,
   **par ID de guilde croissant**, dans le même commit. Aucune guilde : la présence est gardée, aucun fait, `true`.

Le bot n'est pas un cas de l'état : c'est le seed qui le refuse. `PresenceUpdated` est un fait de guilde ordinaire (ni
`IsBotAbsentChannelFactUnderLock`, ni contexte Gateway : il porte tout ce que son dispatch écrit). Aucune présence
n'expire.

**Lectures** :

- `GuildProjection.Presences` : la présence de chaque membre non hors ligne, par ID d'utilisateur croissant, prise sous le
  même verrou que le reste de la projection (`PresencesOfUnderLock`).
- **Op 8, une lecture atomique.** `MembersById` (`FakeDiscordState.MemberRequests.cs`) porte `Found` (membres par ID
  croissant), `NotFound` (IDs non membres dans l'ordre reçu) et `Presences` (celles des membres de `Found` qui en ont
  une, dans le même ordre), lus sous **un seul** verrou : une seconde lecture pour les présences est exclue, un
  `SetPresence` pourrait s'y glisser. `FindGuildMembers(caller, guildId, userIds)` sert l'op 8 par `user_ids` ;
  `RequestGuildMembers(caller, guildId, query, limit)` sert la liste entière et le préfixe, `NotFound` vide, avec la
  recherche de `SearchGuildMembers` (`SearchMembersUnderLock`). `SearchGuildMembers`, celle de la route REST, n'a pas de
  présences.
- `PresenceCount` de `GuildDetails`, `CurrentUserGuild` et `InviteDetails` (`PresenceCountUnderLock`) : les membres non
  hors ligne, sans jamais compter le bot, dont la présence n'est pas modélisée. `GuildWire` (guilde et preview),
  `UserWire` et `InviteWire` l'écrivent dans `approximate_presence_count`. Le `GuildDetails` de `GUILD_UPDATE`, sans
  comptes, garde `0`.

Ce que la Gateway en écrit (`PRESENCE_UPDATE`, `presences`) : [`gateway.md`](gateway.md), « Présences » et
« `GUILD_CREATE` ».

### Bans

Un ban est une ligne de `_bans` (clé `(guildId, userId)`) qui survit à l'adhésion : un banni n'est jamais
membre (`AddMember` et `CheckGuildMemberAdd` refusent avec `UserBanned`), ce que l'état tient pour tout appelant.

- **`BanGuildUser(caller, BanUserInput(GuildId, UserId, Reason, DeleteMessageSeconds))`** : accès, `BAN_MEMBERS`,
  utilisateur inconnu (`UnknownUser`), hiérarchie d'un membre, le propriétaire ou le bot (`CannotBeBanned`,
  `MissingPermissions`), puis `ApplyBan`. Tout utilisateur
  du fake peut être banni, membre ou non. `ApplyBan` décide d'abord de la purge (les messages que l'utilisateur
  a écrits dans la guilde depuis `maintenant − DeleteMessageSeconds` : l'instant d'un message est lu dans son
  ID (`Snowflake.CreatedAt`), comparé à l'horloge du fake, voir `FindRecentMessagesOf` ; salon par salon par
  ID croissant, au plus
  `MaxBanDeleteMessageSeconds` = 604 800), puis publie dans cet ordre : `MemberRemoved` si l'utilisateur était
  membre, `BanAdded` (nouveau ban) ou `BanUpdated` (raison remplacée, ou purge non vide), enfin les purges (un
  `MessageDeleted` pour un salon à un message, un `MessagesBulkDeleted` pour plusieurs). Un re-ban est accepté :
  la raison est remplacée ; rien n'est publié si rien ne change. La raison est gardée telle quelle, `null` pour
  aucune, sans borne de longueur.
- **`UnbanGuildUser`** : accès, `UnknownBan`, `BanRemoved`. L'utilisateur ne redevient pas membre.
- **`BulkBanGuildUsers`** : au plus `MaxBulkBanUsers` = 200 ; en un commit. Un utilisateur inconnu, protégé,
  déjà banni ou cité deux fois est un `failed_users` et rien n'est fait pour lui ; aucun utilisateur
  bannissable (liste vide comprise) ⇒ `BanFailed`, rien d'écrit ; jamais de `BanUpdated`. Les faits de chaque
  utilisateur sont ceux d'un premier ban.
- Le seed bannit par la même opération, avec `DeleteMessageSeconds` nul : aucune purge, les messages du banni
  restent.

### Invitations

Une invitation est une ligne de `_invites` (clé : le **code**, comparé en `StringComparer.Ordinal`,
donc sensible à la casse), qui appartient à un salon de guilde. Fichiers : `State/Invites.cs`
(`InviteEntity`, `InviteSnapshot`, `InviteDetails`, faits, `CreateInviteInput`) et `FakeDiscordState.Invites.cs`.

- **`InviteEntity`** : `Code`, `GuildId`, `ChannelId`, `InviterId`, `MaxAge`, `MaxUses`, `Temporary`, `CreatedAt`
  (ces champs sont fixés à la création), `Uses`, `TargetType`,
  `TargetUserId`, `TargetApplicationId`, `RoleIds` (les rôles donnés à qui entre par l'invitation, fixés à la
  création). Aucune route n'accepte une invitation : `Uses` part de 0, ou de la valeur
  donnée par le seed, et ne croît qu'à l'adhésion d'un membre par le seed (« Invitations par le seed »).
  `ExpiresAt` = `CreatedAt + MaxAge` s (`InviteEntity.ExpiryOf`, qui plafonne à `DateTimeOffset.MaxValue` pour un
  `CreatedAt` lointain), `null` quand `MaxAge` est 0 ; `IsExpiredAt(now)` est vrai à `now >= ExpiresAt`.
  `InviteSnapshot.RoleIds` les rend tels que gardés à la création (un rôle supprimé depuis y reste), vide sans rôle :
  le fait `InviteCreated` les porte. `InviteDetails` joint ce que les routes rendent (guilde, salon,
  inviteur, utilisateur cible, nombre de membres), pris sous un seul verrou ; `MetadataHidden` dit que le lecteur
  n'a pas droit aux métadonnées, et `Roles` porte les rôles qu'un membre recevrait à cet instant
  (`GrantableRolesUnderLock`).
- **`roles` de l'objet invitation** (`invite.mdx`, « Invite Structure » ; `GuildInviteResponse.roles`) : toutes les
  routes d'invitation l'écrivent (`InviteWire`), absent quand `Roles` est vide, avec les propriétés du rôle partiel que
  la page liste (`id`, `name`, `position`, `color`, `colors`, `icon`, `unicode_emoji` ; pas `permissions`). Il n'est pas
  une métadonnée : il reste sans `MANAGE_GUILD` (hypothèse).
- **Expiration paresseuse** : chaque opération d'invitation commence par `PurgeExpiredInvitesUnderLock(now)`
  (une seule lecture d'horloge par opération) qui oublie les invitations expirées **sans fait**. Les docs n'annoncent
  qu'une invitation supprimée, et le fake, passif (ADR 0009), n'a pas de minuteur : un `INVITE_DELETE` publié ici
  partirait à la prochaine opération d'invitation, à un instant sans rapport avec l'échéance (hypothèse, UR-088).
- **`ListChannelInvites` / `ListGuildInvites`** : ordre de création. Le salon se résout par
  `ResolveInvitableChannel` : accès (`UnknownChannel`, `MissingAccess`), permission de la route
  (`MissingPermissions` : `MANAGE_CHANNELS` pour la liste, `CREATE_INSTANT_INVITE` pour la création), puis
  `ChannelFamily.Private` ⇒ `CannotExecuteInDm` (50003), `ChannelFamily.Category` ⇒ `CannotExecuteOnChannelType`
  (50024) ; texte, annonces, voix, stage, forum et media sont invitables. La guilde se résout avec le profil
  `Denied`, puis exige `MANAGE_GUILD` ou `VIEW_AUDIT_LOG` ; sans `MANAGE_GUILD`, chaque invitation est marquée
  `MetadataHidden`.
- **`CreateChannelInvite(caller, CreateInviteInput)`** : refus dans l'ordre, salon invitable, inviteur inconnu
  (`UnknownUser`, atteint par le seed seul), cible
  (`TargetType` sur un salon qui n'est pas de la famille voix ⇒ `CannotExecuteOnChannelType` ; `TargetUserId`
  inconnu ⇒ `UnknownUser`), rôles (`CheckInviteRolesUnderLock` : avec des `RoleIds`, `MANAGE_ROLES` dans la guilde
  puis `CheckRoleBelowBotUnderLock` sur chacun), invitation déjà échue à son `CreatedAt`
  (`InviteAlreadyExpired`, seed seul), puis, **sans** `Unique`, la
  réutilisation : la plus ancienne invitation **vivante** de
  même salon, inviteur, `MaxAge`, `MaxUses`, `Temporary`, cible et rôles (comparés comme ensembles), dont
  `Uses < MaxUses` (ou `MaxUses` 0), est rendue telle quelle, **sans fait**. Les rôles gardés sont ceux de
  `GrantableRolesUnderLock` : les rôles de la guilde, sans doublon, dans l'ordre reçu ; `@everyone`, un rôle géré et un
  ID inconnu sont écartés. La même fonction les relit à la comparaison et à l'adhésion, donc un rôle supprimé depuis
  ne compte plus. Sinon `NextInviteCode` alloue un ID du générateur de Snowflakes
  (`ResolveNewId`, ajouté à `_assigned`) et en dérive le code : un mélange SplitMix64 de l'ID, puis huit
  caractères base 62. Même générateur, même suite de codes ; une collision avec un code vivant retire un ID de
  plus. Publie `InviteCreated(Invite, Inviter)`. Un refus n'alloue rien (les contrôles précèdent l'allocation).
- **`GetInvite(caller, code)`** : lecture **publique** : le code seul décide (`UnknownInvite`), jamais un accès
  à la guilde. `caller` est contrôlé (`Fixture` ou `Bot`) mais ne restreint rien ; il existe pour que la route
  reste dans la règle d'isolation de `RestIsolationTests` (toute opération appelée depuis `Rest/` prend un
  `StateCaller`).
- **`DeleteInvite(caller, code, expectedGuildId)`** : `UnknownInvite` (code inconnu, expiré, ou d'une autre guilde
  que `expectedGuildId`, que seul le seed passe), puis l'accès à la guilde de l'invitation (profil `Denied` :
  `MissingAccess` si le bot n'en est plus membre), puis `MANAGE_CHANNELS` dans le salon de l'invitation ou
  `MANAGE_GUILD` dans la guilde (`MissingPermissions`), puis suppression et `InviteDeleted(Invite)`. Rend
  l'invitation telle qu'elle était.
- **Suppression d'un salon** : `DeleteChannel` appelle `DeleteInvitesOfChannelUnderLock` avant `RemoveChannelUnderLock` :
  purge des expirées, sans fait, puis un `InviteDeleted` par invitation vivante du salon, en ordre de création, puis
  `ChannelDeleted`, dans le même commit (hypothèse, UR-088). L'horloge n'est lue que si le salon a une invitation.
  - Une invitation ne survit jamais à son salon : `DetailsOf` lirait un salon absent. `RemoveChannelUnderLock` ne retire pas
    les invitations : c'est à l'appelant de le faire d'abord. L'autre voie actuelle, le départ d'un group DM, n'en a pas.
  - Suppression de guilde (à implémenter) : elle devra aussi retirer les invitations de ses salons ; avec un `InviteDeleted`
    chacune (`DeleteInvitesOfChannelUnderLock`) ou sans fait, ce choix reste à faire avec elle.
  - Catégorie : elle n'a pas d'invitation, ses enfants gardent les leurs.
  - Départ du bot : la guilde, ses salons et ses invitations restent ; aucun `InviteDeleted`.
- `FindInvite(code)` : lecture sans contrôle, pour les tests (jamais depuis `Rest/`).
- Faits : `InviteCreated` ⇒ `INVITE_CREATE`, `InviteDeleted` ⇒ `INVITE_DELETE` ([`gateway.md`](gateway.md),
  « Invitations »). Permissions : ordre et hypothèses dans [`rest-validation.md`](rest-validation.md),
  « Permissions ».

### Webhooks

Un webhook est une ligne de `_webhooks` (clé : son Snowflake), qui appartient à un salon de guilde et vit avec lui :
entrant (type 1) ou de suivi d'annonces (type 2). Fichiers : `State/Webhooks.cs` (`WebhookEntity`, `WebhookSnapshot`,
`WebhookDetails`, `FollowedSourceValue`, `WebhookSourceSnapshot`, `MessageWebhookValue`, `CreateWebhookInput`,
`FollowChannelInput`, `ModifyWebhookInput`, `ExecuteWebhookInput`) et `State/FakeDiscordState.Webhooks.cs`. Les
hypothèses notées ci-dessous sont à confirmer : refus des routes (UR-186), comportement des messages de webhook
(UR-187), suivi d'annonces (UR-246 à UR-250).

- **`WebhookEntity`** : `Id`, `GuildId`, `CreatorId`, `Ordinal`, `ApplicationId`, `Token` et `Follows` fixés à la
  création ; `ChannelId`, `Name`, `AvatarHash` modifiables. `Follows` (`FollowedSourceValue` : guilde et salon suivis)
  fait le type 2, qui n'a ni `Token` ni `ApplicationId` ; un webhook entrant a les deux, et son `ApplicationId` est celui
  du bot, seul à en créer. Type 3 (application) non modélisé. Pas de seed (API publique à décider par l'`architect`).
- **Suivi** (`FollowChannel(caller, FollowChannelInput)`). Refus dans l'ordre : accès au salon suivi ; salon privé
  (`CannotExecuteInDm`) ; pas un salon d'annonces (`CannotExecuteOnChannelType`) ; salon visé par
  `ResolveWebhookChannel` (accès, `MANAGE_WEBHOOKS`, type) ; pas un salon texte (`CannotExecuteOnChannelType`) ; 15
  webhooks (`MaxWebhooks`). Rien n'est demandé sur le salon suivi, rien n'interdit de suivre deux fois ni dans la même
  guilde (hypothèses, comme l'ordre et les types refusés : UR-246). Le webhook prend le nom de la guilde suivie et son
  icône (exemple de `webhook.mdx`), figés à la création, sans les règles de nom de la création (UR-247). Tous les ID sont alloués avant la première écriture ; puis `WebhooksUpdated`, le
  message système `CHANNEL_FOLLOW_ADD` (type 12 : auteur `CreatorId`, contenu = nom du webhook,
  `message_reference` = salon et guilde suivis, sans `message_id` ; UR-247) et l'entrée d'audit `WebhookCreate` de la
  guilde visée.
- **Source** (`DetailsOf`) : `WebhookDetails.Source` est lu à chaque appel (noms et icône du moment) ; `null` si le
  créateur n'est plus membre de la guilde suivie (documenté comme « lost access ») ou si le salon suivi n'existe plus. La
  suppression du salon suivi laisse le webhook en place, sans fait (hypothèses, UR-250).
- **Lecture** : `GetWebhook` demande `MANAGE_WEBHOOKS` dans le salon pour un webhook que l'application ne possède pas,
  donc pour un type 2.
- **Copie d'un message publié** (`CrosspostMessage`). Après le `MessageEdited`, un message et un `MessageCreated` par
  webhook qui suit le salon, dans leur ordre de création (`FollowersToRelayToUnderLock`, `RelayMessageUnderLock`) ;
  rien pour un sondage, un transfert ou un message système. La copie est un message du webhook (`ApplicationId` `null`),
  de type 0, drapeau `IS_CROSSPOST` (`IsCrosspostFlag`) plus `SUPPRESS_EMBEDS`, `IS_VOICE_MESSAGE` et
  `IS_COMPONENTS_V2` de l'original, qui référence l'original (`message_id`, `channel_id`, `guild_id`). Contenu, embeds,
  pièces jointes, composants et stickers sont repris ; `mentions`, `mention_roles` et `mention_everyone` restent vides,
  pas de `tts`. Les modifications et suppressions de l'original ne sont pas reportées. À confirmer (UR-248).
  - **`mention_channels`** (`MessageEntity.ChannelMentions`, `ChannelMentionValue(Id, GuildId, Name, Kind)`), seul
    message à en avoir. Un objet par `<#id>` du texte (celui des Text Display pour un message Components V2), dans
    l'ordre et sans doublon, qui désigne un salon de la guilde suivie, messageable (`ChannelTraits.IsMessageable` :
    texte, annonces, vocal, stage, fil ; ni catégorie, ni forum, ni media), autre qu'un fil privé, et que `@everyone` voit
    (rôle et overwrite d'`@everyone`, ceux du parent pour un fil ; administrateur compris). Figé à la copie
    (`PublicChannelMentionsUnderLock`), comme les stickers : un renommage ou un overwrite postérieurs n'y changent rien.
    Champ omis quand il est vide. La condition de guilde « lurkable » des docs n'est pas jugée. Salons
    retenus (compter les salons vocaux, les stages et les fils publics parmi les « textual channels » des docs
    compris), gel à la copie et guilde non publique : hypothèses (UR-249).
  - **Pièces jointes** : la copie garde les URL de l'original (`MessageEntity.AttachmentSourceChannelId`, lu par
    `MessageSnapshot.AttachmentChannelId`, un transfert de la copie compris).
  - **Copie republiée** (salon suiveur devenu salon d'annonces) : elle garde les `mention_channels` et le salon des
    pièces jointes du premier original ; sa `message_reference` désigne la copie intermédiaire.
  - **`MESSAGE_CONTENT`** : sans l'intent, le bot lit la copie vidée, même s'il a écrit l'original, faute
    d'`ApplicationId` et d'auteur bot (hypothèse, UR-248) ; `mention_channels` n'est pas un champ protégé (`message.mdx`, note 2).
- **Jeton** : 68 caractères base64url, les premiers de deux SHA-256 de l'ID du webhook. Déterministe avec le
  générateur d'IDs, sans consommer d'ID supplémentaire ; ce n'est pas un secret fort, le fake n'en a pas besoin.
- **Salons** (`ResolveWebhookChannel`, permission comprise) : accès (`UnknownChannel`, `MissingAccess`), puis `ChannelFamily.Private` ⇒
  `CannotExecuteInDm` (50003), `ChannelFamily.Category` ⇒ `CannotExecuteOnChannelType` (50024). Texte, annonces,
  voix, stage, forum et media en prennent. 15 au plus par salon (`MaxWebhooks`, 30007).
- **Deux accès.** Les opérations des routes du bot prennent un `StateCaller` : `ListChannelWebhooks`,
  `ListGuildWebhooks` (profil `Denied`), `CreateWebhook`, `GetWebhook`, `ModifyWebhook`, `DeleteWebhook` ; les trois
  dernières refusent `UnknownWebhook`, puis l'accès à la guilde du webhook (`Denied`). Celles des routes à jeton n'en
  prennent pas (`…ByToken`, `ExecuteWebhook`, `GetWebhookMessage`, `EditWebhookMessage`, `DeleteWebhookMessage`,
  inscrites dans `AllowedUnguardedMembers`) : `UnknownWebhook` (webhook sans jeton, type 2, compris : UR-247), puis
  `InvalidWebhookToken` (50027), sans adhésion du bot. `FollowChannel` prend un `StateCaller`. `IsApplicationWebhook(id)` dit à `Rest/` si un `webhook_id` est l'application, donc un jeton d'interaction.
- **Déplacement** (`ModifyWebhook` seulement) : le salon visé est résolu comme à la création ; un type 2 ne va que dans
  un salon texte (`CannotExecuteOnChannelType` ; UR-246) ; d'une autre guilde ⇒ `UnknownChannel` ; puis sa limite de 15. Le jeton ne change pas. `ModifyWebhookByToken` force `ChannelId` à `null`.
- **Exécution** (`ExecuteWebhook`) : refus dans l'ordre, jeton, `thread_id` avec `thread_name`
  (`WebhookThreadConflict`), `thread_id` qui n'est pas un fil du salon du webhook (`UnknownChannel`), `thread_name` hors
  forum et media (`WebhookThreadNameOutsideForum`), forum ou media sans fil (`WebhookThreadRequired`), puis les tags d'un
  post (`UnknownTag`, `TagRequired`). Publie `MessageCreated` sans adhésion, précédé dans un fil des faits décrits dans
  « Fils », « Webhooks et interactions ».
- **Message d'un webhook** (entrant, ou copie reçue par un type 2). `MessageEntity.Webhook`
  (`MessageWebhookValue(ApplicationId, Author)`, `ApplicationId` nul pour un type 2, repris par le snapshot) ; `AuthorId` est l'ID du webhook, qui **n'est pas un utilisateur** de `_users`. L'auteur synthétique est
  fixé à l'envoi (nom, avatar, `bot`, `discriminator` « 0000 ») : un changement du webhook ne réécrit pas ses messages.
  - Toute lecture de l'auteur passe par `AuthorOf(message)` (`FakeDiscordState.Messages.cs`) ou par
    `MessageSnapshot.Webhook` (`MessageWire`), jamais par `_users[message.AuthorId]`.
  - Pas de `MessageInteractionValue` : mentions par défaut « tout ».
  - Une réponse à ce message ne mentionne pas son auteur (hypothèse) ; la purge d'un ban ne le touche pas.
  - `ReactionAdded.MessageAuthorId` est `null` pour lui (hypothèse), l'ID du bot pour le message d'une interaction.
  - Les composants d'un webhook entrant sont ceux d'une application : une interaction de composant sur son message est
    admise (`ComponentInteractions`), et l'application le lit sans `MESSAGE_CONTENT` (`MessageContentAccess`,
    hypothèse). La copie reçue par un type 2 n'a pas d'`ApplicationId` : ni l'un ni l'autre.
  - `GetWebhookMessage` et ses voisins le retrouvent par `message.Webhook.WebhookId` : un message d'un salon reste lisible
    après un déplacement. `EditWebhookMessage` partage `ApplyInteractionEditUnderLock` et ses refus, après
    `ThreadArchived`.
  - Leur `thread_id` est jugé comme à l'exécution (`ResolveWebhookMessageUnderLock`) : un ID qui n'est pas un fil du salon
    du webhook rend `UnknownChannel`, et le message doit être de ce fil (« Fils », « Webhooks et interactions »).
- **Suppression.** `DeleteWebhook` garde les messages. La suppression d'un salon retire ses webhooks dans
  `RemoveChannelUnderLock` (`RemoveWebhooksOfChannelUnderLock`), **sans fait** (hypothèse) ; leurs messages partent
  avec le salon. Le départ du bot ne supprime rien (hypothèse).
- **Fait** : `WebhooksUpdated(Number, GuildId, ChannelId)`, pour une création (suivi compris), une modification et une
  suppression ;
  un déplacement en publie deux, l'ancien salon d'abord. La pompe en tire `WEBHOOKS_UPDATE`
  ([`gateway.md`](gateway.md)).
- **Permissions** (appelant `Bot`) : `MANAGE_WEBHOOKS` dans le salon pour `ListChannelWebhooks` et `CreateWebhook`, dans
  le salon **visé** pour `FollowChannel` (`ResolveWebhookChannel` : accès, permission, type), dans la guilde pour `ListGuildWebhooks`, dans le salon du
  webhook pour `ModifyWebhook` et `DeleteWebhook` (`ResolveManagedWebhookUnderLock`), et aussi dans le salon d'arrivée
  d'un déplacement. `GetWebhook` ne refuse rien au propriétaire du webhook, et les opérations à jeton rien à personne
  (« Permissions ») ; l'exécution et l'édition d'un message filtrent ce qu'elles écrivent (« Permissions de mention »).
  Sans `VIEW_CHANNEL`, aucune permission ne s'applique dans le salon : `ModifyWebhook` et `DeleteWebhook` rendent
  `MissingPermissions`, `GetWebhook` d'un webhook entrant lit toujours (UR-200).

## Messages, pins et réactions

- **`CreateMessage(caller, CreateMessageInput)`** (`FakeDiscordState.Messages.cs`). Ordre : accès au salon ;
  salon sans discussion (catégorie, forum, media : un post est un fil) ⇒ `CannotSendInNonTextChannel` (`50008`),
  **pour tout appelant, seed compris** ; auteur inconnu (`UnknownUser`) ; participant
  d'un salon privé (`NotChannelRecipient`) ; destinataire du DM qui refuse les messages du bot, pour l'appelant `Bot`
  (`CannotSendMessagesToUser`, `50007` : « DM refusés par un utilisateur ») ; nonce imposé (`EnforceNonce`) : le message du même auteur créé avec
  le même nonce depuis moins de 5 minutes est rendu sans rien écrire (le nonce est par auteur, le doublon peut
  vivre dans un autre salon ; la comparaison porte sur le texte, `123` et `"123"` sont le même nonce ; la valeur
  rendue porte le nonce **de la seconde requête**, dans son type, sans changer l'entité : observé, UR-129) ;
  le type JSON reçu est gardé (`MessageEntity.NumericNonce`) pour que `MessageWire` rende le nonce tel qu'envoyé
  (`NonceResponse`, `Serialization/MessageResponses.cs`) ; référence de réponse (type 19 si le message cité est du même salon, sinon
  `UnknownMessageReference` si la réponse doit échouer ; un message cité qui est un message système, c'est-à-dire d'un
  type hors de `IsUserMessageType` (0, 19, 20, 23), ⇒ `CannotReplyToSystemMessage`, quel que soit
  `fail_if_not_exists` : observé pour le type 6, UR-153, extrapolé aux autres) ; salon à 250 pins avec `Pinned` ⇒ `MaxPins` ; puis
  l'ID, les pièces jointes, l'entité, les mentions (lues dans son texte : « Texte lu pour les mentions »),
  `last_message_id` (le plus grand ID) et `MessageCreated`, qui porte l'auteur et son adhésion à la guilde du salon à cet instant (`null` en DM).
  Avec `Pinned` : le `pinned_at` suit la règle ci-dessous, `last_pin_timestamp` suit, et `ChannelPinsUpdated`
  vient après `MessageCreated`, sans `MessageEdited` ni message système. `CreateMessageInput.Components` est
  stocké après `CompleteComponents` : la route et le seed envoient le tableau normalisé ; une entrée sans composants
  (`null`, comme celle du message système d'un pin) stocke `MessageComponents.Empty`. Les entrées d'**édition**
  (`EditMessageInput`, `InteractionMessageData`, entrée des routes à jeton) gardent leur `null`, « inchangés ».
- **Forward** (`message_reference.type` 1, `FakeDiscordState.ForwardReferenceType`). À la place de la
  référence de réponse, `ResolveForward` (sous le verrou) résout le salon source par `GuildAccess` (`10003`,
  `50001`), le message dans ce salon (`UnknownMessageReference`, même si `fail_if_not_exists` est faux), puis son type
  (`IsUserMessageType` : 0, 19, 20, 23, et sans sondage : sinon `CannotExecuteOnSystemMessage`). Le message créé a le type 0 (pas 19), le drapeau
  `HAS_SNAPSHOT` (`1 << 14`, posé par l'état seul), `MessageEntity.Reference` de type 1 (IDs du message source et de
  son salon, `guild_id` du salon source) et `MessageEntity.Forwarded`, un `ForwardedMessageValue` : copie **immuable**
  des champs minimaux d'un snapshot (type, contenu, embeds, pièces, instants, drapeaux, mentions, composants,
  stickers) prise à la création, plus `SourceChannelId` pour que les URL des pièces restent celles du message d'origine. Les utilisateurs
  mentionnés y sont **figés** en `UserSnapshot` (`MentionedUsers`) : aucune projection d'un forward n'a d'utilisateur à
  chercher, donc `MessageUsersUnderLock` (contexte Gateway) et la résolution d'un message d'interaction n'ont rien à
  collecter pour le snapshot (seuls les mentions et l'auteur du message lui-même, comme avant). Un forward d'un
  forward copie les champs propres du forward (pas de snapshot imbriqué : profondeur 1). `Snapshot()` ne résout
  `ReferencedMessage` que pour une référence de type 0 d'un message de type 19, 21 ou 23
  (`MessageReferenceValue.IsResolvedFor` ; le message d'interaction : voir « Champs d'interaction du message »), et
  l'édition d'un forward ne recalcule aucun ping de réponse.
  Un forward porte un contenu propre s'il en a un (hypothèse) et n'est jamais « vide » (`50006`).
- **Sondage** (`CreateMessageInput.Poll`, un `PollInput` validé). `CreatePoll` donne les `answer_id` (1, 2, … dans
  l'ordre) et l'`expiry` (`now` de la mutation + `DurationHours`, sur le `TimeProvider`) : `MessageEntity.Poll` est un
  `PollValue`, dont seule la fin récrit quelque chose (« Sondages »). Aucun chemin ne modifie un tel message (`520003`) : les
  contrôles d'une édition (`CheckEdited`, `WouldBeEmpty`, `WouldUpdateBeEmpty`) ne regardent donc pas le sondage stocké.
- **`attachment://`** (`AttachmentLinks`, `State/AttachmentLinks.cs`). À l'écriture des embeds (création, édition),
  `AttachmentLinks.Rewrite` remplace l'URL `attachment://nom` de l'image, de la miniature, de l'icône du pied et de
  l'icône de l'auteur par `CdnHost` + `PathOf(channel, pièce)` quand une pièce que le message a **après** la requête
  porte ce nom (comparaison exacte, puis après décodage de l'URL) ; sinon l'URL reste telle qu'envoyée (hypothèse, UR-107). L'édition règle
  d'abord les pièces (conservées, ajoutées), puis réécrit les embeds. Les URL se lisent donc partout pareil
  (routes, dispatchs, payloads) ; `MessageWire` n'a plus que la forme des pièces. Les messages d'interaction suivent
  la même règle (M2-19) : callback 4 (`CreateResponseUnderLock`), callback 7 (`UpdateSourceMessageUnderLock`),
  followup (`CreateInteractionFollowup`) et éditions par jeton (`ApplyInteractionEditUnderLock`) appellent
  `AttachmentLinks.Rewrite` après avoir réglé les pièces ([`interactions.md`](interactions.md), « Réécriture `attachment://` »).
- **`MESSAGE_CONTENT`** (`MessageContentAccess`, `State/MessageContentAccess.cs`) : fonction pure d'un
  `MessageSnapshot`, ce qu'une app sans l'intent en voit ; l'état stocke et rend toujours tout. Règle et
  exceptions : [`gateway.md`](gateway.md), « `MESSAGE_CONTENT` ». La Gateway la juge sur les intents de la
  session ; le reste sur ceux de l'**application** (ADR 0009) : `FakeDiscordState.Create` lit
  `FakeDiscordOptions.PrivilegedIntents` (le constructeur suppose l'intent). `AsReadByApplication(message)` rend
  ce qu'une réponse REST montre (la même instance avec l'intent) ; c'est une projection sans `StateCaller`, dans
  la liste blanche de `RestIsolationTests`. Le message d'un webhook de l'application compte comme le sien
  (« Webhooks »), et la mention du bot dans une réponse se cherche, pour un message `IS_COMPONENTS_V2`, dans
  ses Text Display (`NamesInContent`). Sans l'intent, `ResolveForward` refuse en dernier, à l'appelant
  `StateCaller.Bot` seulement, le forward d'un message que `CanRead` ne laisse pas lire
  (`CannotForwardUnreadableMessage`, `160014` : [`rest-validation.md`](rest-validation.md), « Forward »).
  `MessageEntity.RepliesToInteractionResponse` (`init`, copié dans `MessageSnapshot`) dit que le message répond à un
  message créé par une interaction (`Interaction` non nul : réponse initiale ou followup). `CreateMessage`, seul chemin
  qui crée une réponse (route `POST` et seed, `SeededMessageOptions.ReplyTo` : « Réponse d'un tiers par le seed »), le
  fixe d'après le message cité ; ni une édition ni la suppression de ce message ne le changent, et la copie
  `ReferencedMessage` le porte. Seul `MessageContentAccess` le lit ; il n'est jamais écrit sur le fil. Il reste faux
  pour un forward d'une réponse d'interaction, pour un message système de pin, pour les messages qu'une interaction
  crée (du bot, donc toujours lisibles) et pour un message dont la cible est éphémère ou déjà supprimée (refusé, ou
  créé sans référence ni ping avec `fail_if_not_exists` faux).
- **Dates.** `timestamp` est la milliseconde encodée dans l'ID ; `edited_timestamp` vaut `null` à la
  création. Toute édition compte : elle pose `edited_timestamp` et publie `MessageEdited`, même à contenu
  identique.
- **Accès avant existence.** `TryGetMessage` résout le salon (`GuildAccess`) avant le message
  (`UnknownMessage`). Un message éphémère d'interaction vit dans `_ephemeralMessages` et n'est jamais dans l'index
  de son salon (« Interactions dans l'état », plus bas).
- **`EditMessage`** : un message à sondage est refusé avant tout le reste (`CannotEditPollMessage`). Seul l'auteur change contenu, embeds, pièces jointes et composants, retire les stickers **et
  pose `IS_COMPONENTS_V2`** (`CannotEditOtherAuthor`, `50005`, hypothèse de M2-06) ; `sticker_ids`, quel qu'il soit,
  est réservé à l'auteur, qui reçoit ensuite `CannotEditStickers` (`50080`) pour une autre liste que celle du message ;
  un autre ne change que `SUPPRESS_EMBEDS`, et le bot, dans une guilde, avec `MANAGE_MESSAGES` quoi qu'envoie la requête
  (« Permissions des routes de messages ») ; une pièce à conserver
  que le message n'a pas ⇒ `UnknownAttachment` avec l'indice de la première (voir « Pièces conservées par une
  édition ») ; des composants dont le premier niveau ne convient pas au drapeau du message, ou un message V2 qui garde
  un `content`, des `embeds` ou des stickers après l'édition ⇒ `InvalidMessageComponents` (`50035`, voir
  ci-dessous) ; une édition qui laisserait le message sans contenu, embed, pièce jointe, composant, sticker ni
  snapshot de forward ⇒ `EmptyMessage`, avant toute écriture. `EditMessageInput.Components` est le tableau complet
  normalisé : absent (`null`) = inchangé, `[]` = vidés, sinon il remplace ; le contrôle
  d'emptiness lit `Components ??` ceux du message (`MessageComponents.HasAny`, dont le paramètre reste un
  `JsonElement?` : une entrée d'édition sans liste passe `null`).
- **Texte lu pour les mentions** (`MentionTextsOf`, `FakeDiscordState.Messages.cs`, seule sélection, commune à
  tous les chemins) : le `content` du message ; pour un message `IS_COMPONENTS_V2`, qui n'en a pas, le `content`
  de chacun de ses Text Display (type 10), à toute profondeur (conteneur, section), dans l'ordre du document
  (`MessageComponents.TextDisplayContents`, qui sert aussi au total des 4 000 caractères). Chaque texte est lu
  seul : une mention ne s'étend pas sur deux composants. `mentions` et `mention_roles` suivent l'ordre du document,
  sans doublon. Un message qui n'est pas V2 ne lit que `content`, rangées de composants comprises (elles n'ont pas
  de Text Display).

  | Texte | Mentionne | Source |
  | --- | --- | --- |
  | Text Display d'un message V2 | oui | documenté (`components/reference.mdx`, « Text Display » ; `message.mdx`, « Allowed Mentions Object », « Edit Message ») |
  | libellés de boutons et d'options, placeholders, descriptions de miniature et de galerie | non | hypothèse, à confirmer (UR-163) : aucune page ne les dit notifiants (`message.mdx` parle du « content of components ») |

- **Mentions par défaut** (`ApplyMentions`, `FakeDiscordState.Messages.cs`, seule écriture de `mentions`,
  `mention_roles` et `mention_everyone`). Sans `allowed_mentions`, `DefaultAllowedMentions(message)` donne le défaut du
  **message écrit**, jamais celui de la route (`message.mdx`, « Default Settings for Allowed Mentions ») :

  | Message | `MessageEntity.Interaction` | Défaut |
  | --- | --- | --- |
  | créé par une interaction (réponse, différé, followup, éphémères compris) : webhook d'application, type 3 | non nul | `AllowedMentionsValue.UsersOnly` : `parse: ["users"]` |
  | tout autre (route de salon, seed) | nul | `AllowedMentionsValue.Everything` : `parse: ["users","roles","everyone"]` |

  `Interaction` est fixé à la création : la règle vaut donc à l'identique à la création et à chaque édition, quelle que
  soit la route. Un webhook entrant (type 1, « Webhooks »), même possédé par une application, garde tout : son
  message ne porte pas d'`Interaction`. Un `allowed_mentions` présent décide seul. Tests :
  `Interactions/InteractionDefaultMentionsTests`.
- **Permissions des routes de messages** (ADR 0019, § 2 ; `FakeDiscordState.Messages.cs`, appelant `Bot` dans une
  guilde ; `Fixture` et les salons privés ne sont pas jugés). Chaque refus est sans écriture ni ID consommé, et rend
  `MissingPermissions` sauf deux, qui ont leur code : `CannotReplyWithoutReadingHistory` (`160002`) et
  `CannotSendVoiceMessages` (`50173`). L'ADR 0019, § 2, donne `50013` comme règle générale ; un code documenté plus
  précis l'emporte, sans changer la décision. La table par route, avec le statut de chaque règle, est dans
  [`rest-validation.md`](rest-validation.md), « Permissions des messages ».

  | Opération | Jugé juste après l'accès au salon | Jugé ensuite |
  | --- | --- | --- |
  | `CreateMessage` | `RoutePermissions.SendMessage`, avant le `50008` | après l'auteur, ce que porte le corps (`ContentPermissions` : `EMBED_LINKS`, `ATTACH_FILES`, `SEND_POLLS`), puis `SEND_VOICE_MESSAGES` d'un message vocal (`50173`) ; pour une réponse, `ReadHistory` (`160002`) une fois la cible trouvée, avant le `50035` d'un message système |
  | `ListMessages` | — | sans `ReadHistory` : liste vide, pas de refus |
  | `GetMessage` | `ReadHistory`, avant `UnknownMessage` | — |
  | `EditMessage` | — | après le message et le `50005` : `ManageMessages` pour le message d'autrui, sinon `ContentPermissions` des embeds et des fichiers envoyés |
  | `DeleteMessage` | — | après le message : `ManageMessages` pour le message d'autrui, avant le `50021` |
  | `BulkDeleteMessages` | `ManageMessages` (après le `50003` d'un DM) | — |
  | `CrosspostMessage` | `SendMessage`, avant `UnknownMessage` | `ManageMessages` pour le message d'autrui, avant le type du salon |

  Un forward ne demande, dans le salon source, que l'accès (`ResolveForward`). Sans `SEND_TTS_MESSAGES` (valeur
  appliquée), `CreateMessage` crée le message avec `tts` faux, sans refus.
- **Permissions de mention.** Décision : ADR 0019, § 2 ; sources : `message.mdx`, « Allowed Mentions Object », et
  `change-log.mdx`, 2022-06-29 ; hypothèses HM1 à HM4 de [`rest-validation.md`](rest-validation.md). `ApplyMentions`
  reste la seule écriture. Après le tri par `allowed_mentions` (envoyé ou par défaut), un message écrit sans
  `MentionEveryone` n'a ni `mention_everyone`, ni, dans `mention_roles`, un rôle dont `Mentionable` est faux. Cette
  permission ne change rien d'autre : ni le contenu, ni `mentions`, ni le statut de la réponse ; **aucune erreur**.

  Ce que l'écrivain d'un texte peut y mettre est un `MessageWritePermissions(MentionEveryone, ExternalEmojis)`
  (`State/MessageValues.cs` ; `All`, ou `From(bits)` d'une valeur de permissions). C'est un paramètre
  d'`ApplyMentions`, de `RebuildEditedMentions` et d'`ApplyInteractionEditUnderLock`, fourni par l'**opération qui
  écrit**, jamais déduit de `MessageEntity.Interaction` ni de `MessageEntity.Webhook` : un même message peut être écrit
  par plusieurs voies. `true` veut dire « porteur exempté ou qui a la permission ».

  | Opération qui écrit | Porteur | État |
  | --- | --- | --- |
  | route de salon : `CreateMessage` (envoi, réponse, forward), `EditMessage`, message d'interaction du bot compris | `ChannelWritePermissionsUnderLock(caller, channel)` : le bot, valeur **calculée** du salon (overwrites compris), relue à chaque appel ; `Fixture` et salon privé exemptés | livré (M1-REST-03C) |
  | jeton d'un webhook entrant : `ExecuteWebhook`, édition par ce jeton (`EditWebhookMessage`) | l'utilisateur `WebhookEntity.CreatorId` **s'il est un bot** : `WebhookPermissionsUnderLock(webhook, channel)`, valeur **calculée** du salon du message (overwrites et timeout compris, sans permission implicite), relue à chaque appel ; s'il n'est plus membre de la guilde, aucune permission (HM3) ; créateur non bot : exempté | livré (PAR-PERM-02) |
  | interaction : callback 4, callback 7 (`UpdateSourceMessageUnderLock`, message ordinaire du bot compris), followup, édition par le jeton de l'interaction (`@original` après un callback 6 ou 7 compris) | l'`app_permissions` de l'interaction **qui écrit**, gardée à sa création (HM4), salon privé compris : `InteractionWritePermissions(interaction)` | livré (PAR-PERM-04) |

  - **Partage d'`ApplyInteractionEditUnderLock`.** Ses appelants choisissent le porteur, pas elle : l'édition par le
    jeton d'un webhook entrant (`FakeDiscordState.Webhooks.cs`) passe par `WebhookPermissionsUnderLock`, celles de
    `.Interactions.cs` et de `.InteractionWebhooks.cs` par `InteractionWritePermissions`.
  - **`app_permissions` gardée.** `InteractionSnapshot.AppPermissions` (`required`, la valeur `App`
    d'`InvocationPermissionsUnderLock` à la création) est la seule copie : `InteractionWire` l'écrit dans le payload,
    `InteractionWritePermissions` la lit telle quelle. Ne pas la recalculer : un invocateur parti ou une installation retirée rendraient
    les bits d'un autre contexte, et Discord juge la réponse sur ce qu'il a envoyé (hypothèse, HM4). Valeur par lieu et
    par clé : [`interactions.md`](interactions.md), « Permissions d'écriture ».
  - **Créateur du webhook.** Les routes ne créent que des webhooks du bot, et le seed n'en crée pas.
    `WebhookPermissionsUnderLock` lit pourtant `CreatorId`, pour qu'un webhook d'utilisateur soit exempté sans rien
    changer : seul `CreateWebhook` avec `StateCaller.Fixture` en donne un aujourd'hui. Test :
    `Rest/Webhooks/WebhookWritePermissionTests`.
  - **Autres bits du même porteur** (le change-log les cite ensemble). `tts` sans `SEND_TTS_MESSAGES` : message rendu
    `tts: false`, sans erreur (hypothèse la plus probable) : livré pour le bot (M1-REST-03C) et pour une interaction
    (PAR-PERM-04 : `InteractionSnapshot.MaySendTts`, fixé à la création par `MaySendTtsUnderLock` et non lu dans
    l'`app_permissions` envoyée, qui n'a jamais ce bit sans le bot ; `@everyone` pour une application sans utilisateur
    bot, l'invocateur pour la seule installation utilisateur, gardé en salon privé) et pour un webhook entrant
    (PAR-PERM-02 : à l'exécution, sur les mêmes permissions que ses mentions ; `change-log.mdx`, 2022-06-29, cite
    `SEND_TTS_MESSAGES` pour « executing a webhook that the bot created » ; une édition ne change pas `tts`).
    `USE_EXTERNAL_EMOJIS` : jugé pour une réaction (« Réactions avec un emoji personnalisé ») et pour l'emoji d'une
    autre guilde écrit dans le texte d'un message (« Emojis externes dans le texte d'un message »).
- **Mentions d'une édition** (`RebuildEditedMentions`, même fichier). Une réponse garde à sa
  création `MessageEntity.RepliedAuthorId` (l'auteur du message cité) et `PingsRepliedAuthor` (la création n'avait pas
  d'`allowed_mentions`, ou `replied_user` vrai), tous deux `init` : la cible peut être supprimée ensuite. Les deux
  restent nuls ou faux pour tout autre message (forward, message système de pin, message d'interaction, référence
  abandonnée avec `fail_if_not_exists` faux). Trois chemins d'édition passent par cette méthode après avoir écrit
  contenu, composants et drapeaux (`EditMessageContent` excepté, ci-dessous) : `EditMessage` (route de salon et seed),
  `ApplyInteractionEditUnderLock` (éditions par jeton) et `UpdateSourceMessageUnderLock` (callback 7) ; les deux
  derniers atteignent une réponse du bot quand une interaction sur son composant en fait la réponse originale. Les
  mentions ne sont reconstruites que si l'édition réécrit le texte : elle envoie `content` (vide ou `null` compris),
  ou elle envoie `components` à un message qui est Components V2 **après** elle (message déjà V2, ou que l'édition
  fait passer en V2). `content` vide ou `null` envoyé seul à un message V2 : mentions relues dans les composants
  stockés ; hypothèse, à confirmer (UR-163). Sinon elles restent, quoi que dise l'`allowed_mentions` de l'édition : en particulier, les
  seuls `components` d'un message non V2 ne reconstruisent rien. `ApplyMentions` lit le texte (ci-dessus) selon
  l'`allowed_mentions` de l'édition, sinon selon le défaut du message, quoi qu'ait permis la création, puis ajoute
  l'auteur cité :

  | `allowed_mentions` de l'édition | auteur cité dans `mentions` (hors contenu) |
  | --- | --- |
  | absent | si la création demandait le ping |
  | présent | si son `replied_user` est vrai, quelle qu'ait été la création |

  Une édition ne change pas ce qui est gardé : après une édition qui retire ou ajoute le ping, la suivante sans
  `allowed_mentions` revient au choix de la création. `EditMessageContent`, `CrosspostMessage` et les pins ne touchent
  pas aux mentions. Tests des messages V2 : `Rest/Messages/ComponentsV2MentionsTests`,
  `Interactions/ComponentsV2MentionsInteractionTests`.

  **Hypothèse, à confirmer (UR-161)** : le sort de l'auteur cité à une édition sans `allowed_mentions`. Lecture
  contraire de `message.mdx` : « Edit Message » y applique les permissions par défaut, sans égard pour
  l'`allowed_mentions` de la création, et « Allowed Mentions Object » donne pour un message ordinaire
  `{"parse": ["users","roles","everyone"]}`, sans `replied_user`, qui « defaults to false », et le fait valoir à
  l'édition « regardless of the allowances used when it was created » : à la lettre, une telle
  édition ne mentionnerait **jamais** l'auteur cité. Elle n'est pas retenue : la phrase d'« Edit Message » porte sur
  l'analyse du contenu (« the content will be parsed »), alors que l'auteur cité vient de `message_reference`, qu'une
  édition ne change pas ; et la même lecture appliquée à la création priverait de ping une réponse envoyée sans
  `allowed_mentions`, que le fake notifie. « Selon la création » reste jugé le plus probable, avec une confiance
  faible : aucune source officielle ne l'établit.
- **Pièces conservées par une édition** (`RetainedAttachment(Id, Index)`, `State/Inputs.cs`) : `null` garde tout,
  sinon seules les pièces nommées restent (`PrepareEditedMediaUnderLock`, `KeptAttachmentCount`). Un ID que le message n'a
  pas refuse l'édition avant toute écriture (`UnknownAttachmentIndex`, la première faute seulement) : `400` `50035`
  `ATTACHMENT_NOT_FOUND` à `attachments.N` (`N` = position dans le tableau envoyé), observé sur l'édition d'un
  message de salon (UR-011, 4.d) et extrapolé au callback 7 (`data.attachments.N`,
  `InteractionCallbackRefusal.UnknownAttachment`) et aux deux éditions par jeton
  (`InteractionWebhookRefusal.UnknownAttachment`) ; les issues portent `AttachmentIndex`. Il est jugé après l'auteur
  (`50005`) et avant les composants et `50006` (hypothèse). Une **création** (envoi, callback 4, followup) ignore
  encore un tel ID (non observé).
- **ID d'une édition** (M4-REST-01I) : `EditMessage`, le callback 7 et les éditions par jeton (webhook entrant, interaction,
  followup qui complète un callback 5) appellent, après tous les contrôles et avant toute écriture,
  `PrepareEditedMediaUnderLock` : il rend les pièces que le message aura (conservées puis nouvelles) et les composants
  complétés contre elles, et alloue tous les ID, ceux des fichiers puis ceux des médias. `ApplyEditedMedia` écrit
  ensuite pièces, embeds (`attachment://` réécrit) et composants, sans rien allouer. Une faute du générateur laisse donc le
  message tel quel, ne publie rien et, pour un callback 7, laisse l'interaction sans réponse initiale
  (`Interactions/EditAllocationTests`).
- **Drapeaux d'une édition** (`EditedFlags`, une seule fonction pour `EditMessage`, le callback 7 et les
  éditions par jeton) : une édition qui envoie `flags` change `SUPPRESS_EMBEDS` (posé ou retiré) et peut **poser**
  `IS_COMPONENTS_V2` (`1 << 15`), jamais le retirer (`message.mdx`, Edit Message : « the `IS_COMPONENTS_V2` flag
  can only be set » ; `components/reference.mdx` : une fois posé, il ne s'enlève pas) ; les autres bits sont
  ignorés, sans erreur. Le bit est stocké dans `MessageEntity.Flags` avec les autres, à la création (réponse 4,
  followup, `POST …/messages`, qui l'acceptent) comme à l'édition. L'édition qui pose le drapeau est jugée sur ce
  que le message a **après** elle (voir ci-dessous) et réservée à l'auteur (`CannotEditOtherAuthor`) ; les
  `sticker_ids` non vides qu'elle envoie avec le drapeau sont refusés par la phase 1 (`rest-validation.md`,
  « Champs hérités d'un message V2 »).
- **Premier niveau et champs hérités d'une édition** (M2-05D, M2-06) : la phase 1 ne sait pas, pour une édition
  sans `flags`, si le message est en Components V2 ; l'état juge avec **les drapeaux après l'édition** (stockés
  plus le bit que l'édition pose) par `MessageComponents.CheckEdited(flags, composants, contenu, nombre d'embeds,
  stickers, sondage ajouté)`, avant l'emptiness et avant toute écriture. D'une part le premier niveau (`CheckTopLevel`) : message
  classique ⇒ rangées seulement (type 1) et 5 au plus ; V2 ⇒ types de la liste V2 et 40 composants **en tout**
  (nichés compris, comme `ComponentValidation`) et au plus 4000 caractères de texte en tout
  (`MessageComponents.TextLengthOf`, `MaxTextLength`, M2-06B : le même décompte que la phase 1). D'autre part, pour
  un message V2 après l'édition, les champs
  hérités qu'il garde : un `content` non vide, des `embeds`, des stickers (« must have their values reset
  to empty », `message.mdx`), ou le `poll` que l'édition ajoute à une réponse différée ; un message à sondage a été refusé avant (`520003`). La règle rend un
  `ComponentsRefusal(Count, Max, NotAllowedIndexes, IsV2, LegacyFields, TextLength)` (`IsV2` choisit la liste de types que le
  message d'erreur nomme, `LegacyFields` les champs à nommer, `TextLength` le total des textes quand il dépasse 4000) ;
  `StateFailure.Components` le porte (`StateFailureKind.InvalidMessageComponents`), `InteractionCallbackOutcome`
  et `InteractionWebhookOutcome` aussi (`ComponentsRefusal`, refus `InvalidComponents`). Les bornes
  (`MaxActionRows`, `MaxComponents`, `ComponentsV2Flag`) vivent dans `MessageComponents` et sont lues par
  `ComponentValidation` : une seule fonction, jamais deux comptes.
- **Stickers d'un message** (M1-REST-03E, `MessageStickerValue(Id, Name, FormatType)`, `State/MessageValues.cs`).
  Le message **copie** ces trois champs à sa création (`MessageEntity.Stickers`, `MessageSnapshot.Stickers`) et ne
  relit jamais `_stickers` : un sticker renommé ou supprimé ensuite ne change ni ne casse aucune projection, et aucune
  projection n'a à le chercher (les payloads d'interaction et la Gateway travaillent sur des valeurs détachées). Que
  Discord garde l'ancien nom est une **hypothèse** (UR-180). `CreateMessage` résout
  `CreateMessageInput.StickerIds` sous le verrou par `ResolveMessageStickers` (sticker `Available`, et de la guilde du
  salon pour un message du bot : « Stickers d'un message seedé » ; sinon `StateFailureKind.InvalidStickerSent`, avant
  toute allocation d'ID), pour la route comme pour le seed (`SeededMessageOptions.StickerIds`). La borne de trois
  (`FakeDiscordState.MaxMessageStickers`) est lue par `MessageValidators` et par `SeedGuard`, non par l'état. Une édition
  ne sait que les retirer (`EditMessageInput.StickerIds` vide) :
  `null` veut dire « non envoyé », la liste du message (mêmes IDs, même ordre, lue sur sa copie) est acceptée sans
  effet, et toute autre liste rend `StateFailureKind.CannotEditStickers` (`50080`), après `CannotEditOtherAuthor` et
  avant toute écriture. Le callback 7 et les éditions par jeton ne les touchent pas : un message qui en a n'y est
  jamais vide (`WouldUpdateBeEmpty`, `WouldBeEmpty`). Un forward copie ceux du message source dans
  `ForwardedMessageValue.Stickers`. Rendu : `sticker_items` (`MessageWire.ToStickerItems`), omis sans sticker, au
  premier niveau et dans le snapshot d'un forward ; `MessageContentAccess.Hide` les laisse (les champs vidés sans
  `MESSAGE_CONTENT` sont `content`, `embeds`, `attachments`, `components`, `poll`). Règles et hypothèses des refus : [`rest-validation.md`](rest-validation.md), « Messages : stickers ».
- **Médias des composants V2** (M2-06, « Unfurled Media Item », `components/reference.mdx` : seul `url` est
  réglable, le reste est donné par l'API) : `MessageComponents.Normalize` ne garde de chaque média (miniature,
  élément de galerie, fichier) que son `url` et pose les défauts que les schémas de réponse exigent (séparateur :
  `divider` vrai et `spacing` 1 ; conteneur : `accent_color` `null`, `spoiler` faux ; miniature, galerie :
  `description` `null`, `spoiler` faux ; fichier : `name` et `size` `null`). Une miniature n'écrit pas `size` (le
  schéma de réponse ne l'a pas). `FakeDiscordState.CompleteComponents` — appelée par les sites qui
  écrivent des composants (`CreateMessage`, `CreateResponseUnderLock`, le followup, l'exécution d'un webhook et, pour toute
  édition, `PrepareEditedMediaUnderLock`), **après** le règlement des pièces jointes —
  complète d'abord les emojis personnalisés (`MessageComponents.HasCustomEmoji`, `CompleteEmojis`, voir le
  point suivant), puis appelle
  `MessageComponents.ResolveMedia`, qui donne à chaque média un `id` du générateur (`ResolveNewId` + `_assigned`,
  un seul appel par média, aucun pour des composants sans média : la suite d'IDs d'un test sans V2 ne change pas),
  `proxy_url`, `width`/`height` `null`, `flags` 0 ; une URL `attachment://nom` qui désigne une pièce du message
  (`AttachmentLinks.Find`) devient l'URL CDN de la pièce (`proxy_url` sur le média), avec `attachment_id` et le
  type de contenu de la pièce, et un composant fichier reçoit le `name` et le `size` de la pièce. Un nom qui ne
  désigne aucune pièce reste tel qu'envoyé (hypothèse, comme les embeds, UR-107) ; pour un lien externe,
  `proxy_url` vaut l'URL (hypothèse : Discord passe par `images-ext-N.discordapp.net`). Les composants sont
  rendus tels que stockés (`MessageWire` n'a rien de propre aux types V2).
- **Emojis et Snowflakes des composants** (PAR-INT-10, UR-196) : `MessageComponents.Normalize` ne garde d'un
  `emoji` (bouton, option de menu) que son `id` et son `name` non `null` ; il écrit en **chaîne** tous les Snowflakes d'un
  composant (`emoji.id`, `sku_id`, `default_values.K.id` ; NetCord les envoie en nombre) et omet un `sku_id` `null`. À
  l'écriture, `CompleteEmojis` complète chaque emoji qui a un `id` : `name` absent, celui de l'`EmojiEntity` du fake, ou
  `""` pour un `id` inconnu (hypothèse) ; `animated` écrit s'il est vrai pour un emoji du fake, jamais repris de la
  requête. Ni le propriétaire de l'emoji ni le droit du bot à l'utiliser ne sont contrôlés. Le nom est lu à l'écriture :
  un renommage ne réécrit pas le message. Règles et hypothèses : [`rest-validation.md`](rest-validation.md), « Emoji
  d'un composant ».
- **`DeleteMessage`** : salon, message (`UnknownMessage`), message d'autrui sans `MANAGE_MESSAGES` dans une guilde
  (`MissingPermissions`) ou dans un DM (`CannotExecuteInDm`, `50003`), type non supprimable (1 à 5 et 21 : `CannotExecuteOnSystemMessage`,
  `IsDeletableMessageType` ; la route de suppression le traduit en 403 `50021`, `DiscordError.CannotDeleteSystemMessage`,
  observé pour le type 21, UR-023, là où le pin et le forward gardent 400). **`BulkDeleteMessages`** : un message de
  type non supprimable est conservé sans refuser la requête (observé, UR-023 ; il n'est pas dans le
  `MessagesBulkDeleted`) ; DM ⇒ `CannotExecuteInDm` ; l'âge de chaque ID est lu
  dans son Snowflake, existant ou non, et un seul ID de plus de 14 jours (`BulkDeleteMaxAge`) refuse tout
  (`MessageTooOldForBulkDelete`) ; les IDs inconnus sont ignorés, si bien qu'un salon sans discussion, qui n'en a
  aucun, accepte la requête sans rien supprimer ni publier (observé sur une catégorie, UR-011, 9.j ; extrapolé au
  forum et au media). **`CrosspostMessage`** : refus dans l'ordre, un seul rendu : salon et message
  (`TryGetMessage` : accès au salon, `SEND_MESSAGES`, puis `UnknownMessage` `10008`) ; message d'autrui sans
  `MANAGE_MESSAGES` (`MissingPermissions`) ; salon sans guilde (`CannotExecuteInDm`, `50003`) ; type autre que les
  annonces (`MissingAccess`, `50001`, observé, UR-011) ; message déjà publié, drapeau `CROSSPOSTED` posé (`MessageAlreadyCrossposted`, `40033`). Un refus ne **committe aucun
  fait** (pas de second `MessageEdited`). Sinon le drapeau est posé, un `MessageEdited` est publié, puis le message est
  copié dans le salon de chaque webhook qui suit celui-ci (« Webhooks », « Copie d'un message publié »).
- **`ListMessages`** : plus récent d'abord (par ID), curseurs `before`/`after` exclusifs, `around` centré ; au
  plus un curseur (le validateur a choisi) ; un salon sans discussion n'a aucun message et rend `[]` (observé
  pour la catégorie et le forum, UR-011, 9.h et 9.i ; extrapolé au media).
- **Réactions.** `AddReaction`, `RemoveReaction`, `ListReactionUsers` et `ClearEmojiReactions` prennent un
  `ReactionEmoji?` : après l'accès et le message (`TryGetReactionTarget`), `null` (le texte n'est pas un emoji) rend
  `UnknownEmoji` (observé, UR-014). Pour ce cas, le seed lève avant d'en arriver là.
  Puis, pour `AddReaction` : `UnknownUser`, `NotChannelRecipient`, idempotence
  (la même réaction du même type ne change rien), puis, si le message n'a pas encore cet emoji, l'emoji
  personnalisé (`UnknownEmoji`, « Réactions avec un emoji personnalisé ») et `MaxReactions` pour un 21ᵉ emoji
  (`MaxDistinctReactions` = 20) ; `ReactionAdded`. `RemoveReaction`, `ClearEmojiReactions` et `ClearReactions`
  sont idempotents : sans rien à retirer ils rendent `false` et ne publient aucun fait (UR-014).
  `RemoveReaction` ne cherche pas l'utilisateur et retire une réaction d'un seul type, normale sauf `burst`
  (les routes ne passent que la normale). Le seed ajoute et retire des réactions des deux types.
- **Pins.** `PinMessage(caller, channelId, messageId, userId)` : message (et salon), type (seuls 0 et 19
  s'épinglent, sinon `CannotExecuteOnSystemMessage`), `UnknownUser`, `NotChannelRecipient`, déjà épinglé
  (rend `false`, rien d'écrit, aucun message système, aucun ID), `MaxPins` (250, `MaxPinsPerChannel`). Un
  nouveau pin publie dans l'ordre `MessageEdited` (`pinned`), `ChannelPinsUpdated`, puis `MessageCreated` du
  message système de type 6, d'auteur `userId`, qui pointe le message épinglé et devient le `last_message_id`.
  `UnpinMessage` publie toujours deux faits et recalcule d'abord `last_pin_timestamp` sur les pins restants
  (`RefreshLastPinTimestamp`, `null` s'il n'en reste pas) : d'un message épinglé (rend `true`),
  `ChannelPinsUpdated` puis `MessageEdited` ; d'un message non épinglé (rend `false`), `MessageEdited` puis
  `ChannelPinsUpdated`. Cet ordre est l'une des observations : Discord n'en a pas de stable (UR-017). La valeur
  publiée par le dépin d'un message non épinglé est observée (UR-143) ; qu'elle remplace aussi la valeur stockée,
  lue ensuite par `GET`, est une extrapolation. Ni le pin ni le dépin ne posent `edited_timestamp` (observé,
  UR-142), et le message système d'un pin reste.
  `ListPins` rend les pins du plus récent au plus ancien (par `pinned_at`, puis par ID), `before` exclusif ;
  comme `TriggerTyping`, il ne regarde pas `IsMessageable` : une catégorie, un forum ou un media rend une page
  vide (observé pour les deux premiers, UR-017).
- **Saisie.** `TriggerTyping(caller, channelId, userId)` (`FakeDiscordState.Typing.cs`) : accès au salon, puis
  `UnknownUser`, puis `NotChannelRecipient` (salon privé), puis un `TypingStarted` par appel. Tout type de salon est
  accepté ; une catégorie (`ChannelTraits.AnnouncesTyping` faux) ne publie **rien** (observé, UR-141), un forum
  publie comme un salon texte (observé ; le media par extrapolation). Rien n'est stocké.
- **`pinned_at`** (`NextPinTime`) : l'horloge tronquée à la seconde, et au moins une seconde après le
  `last_pin_timestamp` du salon ; strictement croissant dans un salon, que le pin vienne du seed ou du REST. Il ne dépend
  pas de l'ID du message : un message ancien peut être épinglé maintenant. NetCord pagine par `before` écrit à
  la seconde, que Discord compare de façon exclusive : avec l'horloge figée, deux pins de la même seconde se
  perdraient à la page suivante. Un message supprimé sort des pins.
- **`last_pin_timestamp` après une suppression** : les quatre opérations qui retirent un message d'un salon qui
  reste (`DeleteMessage`, `BulkDeleteMessages`, la purge d'un ban, `DeleteInteractionWebhookMessage`) **ne le
  touchent pas** et ne publient pas de `ChannelPinsUpdated` : le salon garde la date du pin supprimé, même sans
  aucun pin restant, jusqu'au dépin suivant. Observé pour la suppression simple (UR-143) ; les trois autres chemins
  sont extrapolés (l'absence de l'event s'appuie aussi sur `gateway-events.mdx`, « This is not sent when a pinned
  message is deleted »).
- **`WasEverPinned`** (`ChannelEntity`, `ChannelSnapshot`) : vrai dès que `LastPinTimestamp` a reçu une date, pour
  toujours ; c'est l'accesseur `set` de cette propriété qui le pose, aucune opération n'a à y penser. Il distingue un
  salon jamais épinglé d'un salon entièrement dépinglé, dont la date est nulle dans les deux cas. Seul `GUILD_CREATE` le
  lit (observé, UR-142, [`gateway.md`](gateway.md)) ; aucune réponse REST ne le montre.

### Lecture d'un salon par le test

Décision : [amendement 12E](../adr/0012-agnostic-assertions.md#amendement-12e--messages-dun-salon--lecture-attente-et-assertions)
de l'ADR 0012. Façade, photographie et assertions : [`assertions.md`](assertions.md), « Messages d'un salon ».

**`GetChannelMessages(channelId, out changed)`** (`State/FakeDiscordState.ChannelMessages.cs`, valeurs de
`State/ChannelMessagesView.cs`) sert `discord.Messages`. Elle ne prend **pas** de `StateCaller` : aucune `GuildAccess`,
donc une guilde sans le bot, un salon qu'il ne voit pas et un salon privé sans lui se lisent. `Rest/` ne doit pas
l'appeler (`RestIsolationTests`). Sous une prise de verrou, dans cet ordre :

1. Le signal est armé, avant tout le reste : une lecture qui archive un fil ou termine un sondage réveille son propre
   waiter une fois, et aucun changement n'est manqué.
2. Salon inconnu ⇒ `UnknownChannel`. Salon dont `ChannelTraits.IsMessageable` est faux (catégorie, forum, media) ⇒
   `CannotSendInNonTextChannel` avec son type. Un refus ne lance aucune passe.
3. `RunDeadlinesOfChannelUnderLock` : la lecture **écrit** donc (fins de sondage, puis archivage des fils de la guilde).
4. Messages : l'index que lit `ListMessages` (message de départ d'un fil ouvert depuis un message compris), entier, par
   ID croissant ; `Snapshot` tel quel, jamais `AsReadByApplication`. Les éphémères n'y sont pas.
5. « Écrit par le bot » (`ChannelMessageView.IsWrittenByBot`) : `IsUserMessageType` (0, 19, 20, 23),
   `MessageContentAccess.IsAuthoredBy` (l'auteur est le bot, ou un webhook de son application : le même prédicat que
   `CanRead`) et pas le drapeau `LOADING`, qui écarte une réponse différée jusqu'à ce qu'elle soit complétée.

**Signal** (`_factSignal`) : un `TaskCompletionSource` par fake, à continuations asynchrones. `Publish` le complète
**en tête**, avant tout retour anticipé (aucun abonné, fait tu au bot), pour tout fait : un fait nouveau est couvert
par construction, au prix de réveils pour rien. Il n'est remplacé que s'il a été armé depuis sa création
(`_factSignalArmed`), si bien qu'un fait que personne n'attend n'alloue rien. Une mutation qui changerait un message
d'un salon sans publier de fait devrait lever ce signal elle-même ; aucune n'est connue. Avancer l'horloge ne publie
rien.

## Sondages (M4-REST-06)

Décision : [ADR 0021](../adr/0021-polls.md) (proposée). Le sondage est stocké à la création d'un message par la route de
salon, par un webhook entrant, par le premier message d'un post de forum et par une interaction, et rendu partout
(« Messages, pins et réactions », puce « Sondage »). Les votes (seed), la fin, le message de résultat, la passe des
échéances, les deux routes, le refus `520003`, les sondages d'interaction et les dispatchs de vote sont livrés. Côté
interactions : [`interactions.md`](interactions.md), « Sondages ». Routes, refus, messages exacts et hypothèses P1 à P23 :
[`rest-validation.md`](rest-validation.md), « Sondages » ; dispatchs : [`gateway.md`](gateway.md), « Sondages ».

### Modèle

- **Définition** : `PollValue` (`State/MessageValues.cs`) garde question, réponses, `AllowMultiselect`, `LayoutType`.
  Elle porte aussi ce que l'état fait vivre : `Expiry` (récrit par une fin anticipée), `Ended` et `Counts` (une entrée par
  réponse, dans l'ordre de `Answers`), pour qu'un `MessageSnapshot` porte de quoi écrire `results` sans relire l'état.
- **Votes** : `MessageEntity.PollVotes`, non nul si et seulement si `Poll` l'est : un `SortedSet<ulong>` d'utilisateurs
  par réponse, sous le verrou. `Snapshot()` en tire `Counts`. Aucune entité, aucun ID alloué.
- **Sondages ouverts** : `_openPolls`, un `SortedSet<(DateTimeOffset Expiry, ulong MessageId)>` du fake entier. Un
  message à sondage y entre à sa création ; il en sort quand le sondage se termine ou quand le message disparaît. La
  passe (plus bas) ne lit que son minimum, `FindOpenPolls` (tests) la liste sans passe.
- **Entrée.** Tout message qui peut porter un sondage (`CreateMessage` de la route et du seed, `CreatePost`,
  `ExecuteWebhook`, réponse d'un callback, followup) est écrit par `StoreMessageUnderLock`, qui appelle
  `TrackPollUnderLock` (sans effet si `Poll` est nul). Seul autre appelant : `ApplyInteractionEditUnderLock`, quand il
  ajoute le sondage à une réponse différée, déjà dans `_messages`. `IndexMessageUnderLock`, qu'il appelle, sert aussi au message de
  résultat. Les messages système écrits directement dans `_messages` (pin, fil) n'ont pas de sondage.
- **Retrait.** `ForgetMessageUnderLock` est le seul retrait de `_messages` ; il retire aussi l'entrée de `_openPolls`.
  Ses appelants : `DeleteMessage`, `BulkDeleteMessages`, la purge d'un ban (`ApplyBan`), `DeleteWebhookMessage`,
  `DeleteInteractionWebhookMessage` et `RemoveChannelUnderLock` (salon, fil seul ou avec son parent, group DM).
  `_openPolls` ne nomme que des messages présents, à sondage non terminé (`State/PollStateTests` ; pour un
  message d'interaction, `Interactions/InteractionPollTests`). Aucun fait de vote, aucun message de résultat pour un sondage supprimé.
- **Rendu** : `PollWire.ToPoll` (`Rest/Routes/Polls/PollWire.cs`, appelé par `MessageWire`) écrit `expiry`, et `results` avec une entrée `{id, count, me_voted: false}` par
  réponse dont `Counts` est positif, dans l'ordre des réponses (`[]` sans voix), et `is_finalized` = `Ended`. Il ne lit
  **jamais** l'horloge : un sondage échu que la passe n'a pas encore vu se rend ouvert par les lectures d'inspection
  (`FindMessage`), seules à ne pas la lancer.
- Les votes ne dépendent pas de l'adhésion : un votant qui quitte la guilde, ou qui en est banni, garde ses voix (P18).

### Création

`CreatePoll(PollInput, now)` reste le seul constructeur. Chemins livrés : `CreateMessage` (route, seed), `CreatePost`
(`POST /channels/{channel_id}/threads` d'un forum ou d'un media : le sondage est celui du premier message, dans le fil
créé ; `SEND_POLLS` est lue dans le forum) et l'exécution d'un webhook entrant. Un post à sondage se termine à l'échéance
comme un autre, son message de résultat dans le fil. Le seed d'un post (`SeededForumChannel.Post`) n'a pas de `SeededMessageOptions` : un
tiers y pose un sondage par `thread.Message(…, options)`, pas dans le premier message.

Côté interactions : `CreateResponseUnderLock` (callback 4), `CreateInteractionFollowup` et `ApplyInteractionEditUnderLock`
**quand il remplit une réponse différée** (`AddsPoll` : callback 5 dont la réponse porte encore `LOADING` ;
ailleurs, le `poll` d'une entrée d'édition est ignoré : P4). Un message éphémère n'a jamais de sondage
(`EphemeralPoll`, jugé par ces trois chemins ; `rest-validation.md`, P5) :
`_ephemeralMessages` n'en porte donc aucun, et la passe n'a pas à les connaître. `SEND_POLLS` reste jugée par
`ContentPermissions`, pour l'appelant `Bot` de la route de salon et de la création d'un post seulement.

### Un message à sondage ne se modifie pas

`StateFailureKind.CannotEditPollMessage`, ou la raison de même nom d'`InteractionCallbackRefusal` et
d'`InteractionWebhookRefusal` (`DiscordError.CannotEditPollMessage()`, 400 `520003`), rendu dès que le
message est trouvé et qu'il a un sondage, **pour tout appelant** et quelle que soit l'entrée. Le refus tient au message,
pas à l'instant : il passe **avant** l'état du fil (`CheckThreadMessagesWritableUnderLock` : `ThreadArchived`,
`ThreadLocked`), avant `CannotEditOtherAuthor` et avant toute permission (P2). Une seule place dans chaque chemin, juste
après la recherche du message :

| Opération | Où |
| --- | --- |
| `EditMessage` (route de salon), `EditMessageContent` (geste `EditMessage` du seed) | après `TryGetMessage` |
| `EditWebhookMessage` (message d'un webhook entrant) | après `ResolveWebhookMessageUnderLock` |
| `EditInteractionWebhookMessage` (`@original`, `{message_id}`) | après `FindMessageOfInteractionUnderLock`, avant `50035` de l'état et `50006` |
| `UpdateSourceMessageUnderLock`, **callback 7 seulement** (`!deferred`) | après la recherche du message source |

`ApplyInteractionEditUnderLock` ne refuse rien et n'a pas à le faire : ses appelants ont déjà tout jugé. Elle garde ses
deux appels, l'édition par jeton, que le refus ci-dessus précède, et le premier followup après un callback 5, qui
remplit un message en attente, donc sans sondage. Le callback 6 (`DeferredUpdateMessage`) ne modifie rien : il est
accepté sur un message à sondage, et c'est la modification qui le suit, par jeton, qui répond `520003`.

Les contrôles qui suivent ce refus n'ont donc jamais de sondage stocké à juger : `MessageComponents.CheckEdited` et
`WouldBeEmpty` ne comptent que celui que l'édition ajoute (`AddsPoll`), `WouldUpdateBeEmpty` n'en lit aucun.

Pin, réaction, réponse, suppression et crosspost ne sont pas des modifications.

### Votes

`FakeDiscordState.Polls.cs`. Deux opérations, que seul le seed appelle (`Fixture`) :

```csharp
internal StateResult<bool> AddPollVote(StateCaller caller, ulong channelId, ulong messageId, int answerId, ulong userId);
internal StateResult<bool> RemovePollVote(StateCaller caller, ulong channelId, ulong messageId, int answerId, ulong userId);
```

Ordre, sous le verrou : `ResolveOperationChannelUnderLock` (donc les deux passes d'abord : un vote après l'échéance
trouve un sondage terminé, et un fil échu est archivé) ; message du salon (`UnknownMessage`) ; `Poll` nul ⇒
`NotAPollMessage` ; `Ended` ⇒ `PollExpired` ; **fil** (ci-dessous) ; réponse absente de `Answers` ⇒ refus propre ;
utilisateur inconnu (`UnknownUser`) ; `IsBot` (le bot du fake compris) ⇒ refus propre ; `!MayActIn(channel, userId)` ⇒
`NotChannelRecipient`, comme `AddReaction` ; puis :

- `AddPollVote` : voix déjà donnée à cette réponse ⇒ `false`, rien d'écrit ; `AllowMultiselect` faux et une voix sur une
  autre réponse ⇒ refus propre ; sinon la voix est ajoutée et `PollVoteAdded` est publié.
- `RemovePollVote` : voix absente ⇒ `false` ; sinon retirée, `PollVoteRemoved`.

**Dans un fil**, la règle des réactions (« Fils », « Archivage et verrou » ; P23) : `AddPollVote` rend `ThreadArchived`
dans un fil archivé (`CheckThreadNotArchived`, le contrôle d'`AddReaction`), sans le désarchiver ; `RemovePollVote`
applique `CheckThreadMessagesRemovableUnderLock`, qui ne refuse rien à `Fixture`. Un fil verrouillé actif ne ferme rien.
Un vote n'est pas une activité : ni `LastActivityAt`, ni adhésion du votant au fil.

Faits (`State/Polls.cs`) : `PollVoteAdded(Number, ChannelId, GuildId, MessageId, UserId, AnswerId)` et
`PollVoteRemoved`, mêmes champs ; `GuildId` nul hors guilde. Ni `MessageEdited` ni réveil des attentes d'interaction.
Les deux entrent dans `ContentChannelOf` (`FakeDiscordState.GatewayContext.cs`) : tus dans un salon non vu et dans un
salon privé sans le bot, par les filtres existants, sans code propre. Aucun contexte Gateway à ajouter.

### Fin

```csharp
internal StateResult<MessageSnapshot> EndPoll(StateCaller caller, ulong channelId, ulong messageId);   // route expire, geste EndPoll
private void EndPollUnderLock(MessageEntity pollMessage, DateTimeOffset now, bool early);             // les trois voies
private void EndDuePollsUnderLock(ref DateTimeOffset? now);                                           // la passe
```

- **`EndPoll`** : `ResolveOperationChannelUnderLock` (la passe d'abord) ; `UnknownMessage` ; `NotAPollMessage` ; appelant
  `Bot` et auteur qui n'est pas le bot, message de webhook compris ⇒ `CannotEditOtherAuthor` ; `Ended` ⇒ `PollExpired` ;
  puis `EndPollUnderLock(poll, now, early: true)`. Rend le message après la fin. Aucune permission, aucun contrôle de
  fil archivé ou verrouillé (P10).
- **`EndPollUnderLock`**, dans cet ordre : l'ID du message de résultat est alloué **avant** toute écriture
  (`ResolveNewId(null, now)`) ; `Ended = true`, `Expiry = now` si `early` ; retrait de `_openPolls` ;
  `MessageEdited` du sondage, sans toucher `edited_timestamp` (comme un pin) ; création du message de résultat ;
  `LastMessageId` du salon ; `MessageCreated`.
- **Message de résultat** : type 46 ; auteur : celui du sondage ; `content` vide, `flags` 0, composants
  `MessageComponents.Empty` ; `mentions` : l'auteur, quand c'est un utilisateur ; `Reference` de type 0 (`message_id`,
  `channel_id`, `guild_id` du salon : PAR-REST-12), que `MessageReferenceValue.IsResolvedFor` ne résout pas (pas de
  `referenced_message`) ; un embed, ci-dessous. Hors de `IsUserMessageType` : on ne lui répond pas
  (`CannotReplyToSystemMessage`), on ne l'épingle pas ; `IsDeletableMessageType` l'accepte (`message.mdx`, table des
  types : 46 se supprime).
  - Il est écrit par `IndexMessageUnderLock` et non par `CreateMessage` : aucun contrôle d'auteur. L'auteur peut avoir quitté la guilde (le message
    n'a alors pas de `member`). Aucune attente d'interaction n'est réveillée.
  - Sondage d'un **webhook** : même identité de webhook (`webhook_id`, nom et avatar **copiés du message du sondage**,
    le webhook pouvant avoir été renommé, déplacé ou supprimé), aucune mention (P15). Sondage d'une **interaction** :
    message ordinaire du bot, sans champ d'interaction ni `webhook_id` (P15).
  - Dans un **fil** : stocké dans le fil, compté par ses compteurs ; ni `JoinAsAuthorUnderLock`, ni désarchivage, ni
    `LastActivityAt` (P16). Aucun suivi de vue à ouvrir : le message n'ajoute personne.
- **Embed `poll_result`** : `type: "poll_result"`, `fields` (`name`, `value` en chaîne, `inline: false`), dans l'ordre de
  la table de `message.mdx` : `poll_question_text` ; `victor_answer_votes` (le plus grand compte, `"0"` sans voix) ;
  `total_votes` (somme des comptes) ; puis, **seulement** si une seule réponse a ce plus grand compte et qu'il est
  positif : `victor_answer_id`, `victor_answer_text` (si la réponse a un texte), `victor_answer_emoji_id`,
  `victor_answer_emoji_name`, `victor_answer_emoji_animated` (`"true"`), chacun s'il a une valeur (P14). `EmbedValue.Type`
  (nul : `rich`) porte ce type ; `EmbedValidation`, qui juge les embeds d'une requête, ne le lit pas.
- **La passe** `EndDuePollsUnderLock` : rien, sans lire l'horloge, si `_openPolls` est vide ; sinon `now ??=
  ReadClock()`, puis tant que le minimum a `Expiry <= now` : `EndPollUnderLock(poll, now, early: false)`, donc par
  échéance puis par ID de message croissants, `Expiry` inchangé. C'est un commit à part, comme la passe d'archivage
  (« Fils », « Archivage et verrou ») : il précède l'opération, qui peut ensuite être refusée.
- **Limite assumée** (ADR 0021, § 6) : un message est daté par son ID (`Snowflake.CreatedAt`), et celui du résultat est
  alloué par la passe. Ce qui juge son âge, la purge d'un ban (`FindRecentMessagesOf`) et les 14 jours de
  `BulkDeleteMessages`, voit donc l'instant de l'opération qui a constaté l'échéance. Les faits des deux passes ne sont
  pas non plus entrelacés par instant : toutes les fins de sondage, puis tous les archivages.

### Où la passe est lancée

Règle (ADR 0021, § 6) : avant toute opération sur une guilde, un salon, un message ou une interaction, et avant toute
projection. Trois points d'entrée, pour qu'aucune opération n'ait à y penser :

1. **`RunDeadlinesUnderLock(GuildEntity? guild, ref DateTimeOffset? now)`** (`State/FakeDiscordState.Deadlines.cs`) :
   `EndDuePollsUnderLock`, `StartAndEndDueScheduledEventsUnderLock` (« Événements : la passe »), puis
   `ArchiveDueThreadsUnderLock(guild, ref now)` si la guilde est donnée ; c'est le seul appelant des deux dernières.
   `RunDeadlinesOfChannelUnderLock(channelId, ref now)` l'appelle pour la guilde d'un salon, **même privé ou inconnu**,
   avec une guilde nulle. Une opération qui a lu l'horloge avant lui passe cet instant, car le message de résultat
   alloue un ID. Parmi ses appelants, **`TrackBotViewUnderLock`** (`FakeDiscordState.BotView.cs`), qui ouvre le commit
   de toute opération pouvant changer ce que le bot voit : la passe y court **avant `new BotViewCommit`**, comme
   l'archivage aujourd'hui. Les faits des échéances sont ainsi publiés tout de suite et jugés sur ce que le bot voyait
   jusque-là ; publiés dans le commit, ils attendraient sa fin. Pour la même raison, les passes des sondages et des
   événements **ne courent pas tant qu'un `BotViewCommit` est ouvert** (`_botViewCommit` non nul) : elles ont couru à
   son ouverture, et les résolveurs que l'opération appelle ensuite ne doivent rien publier dans le commit.
2. **`ResolveOperationGuildUnderLock(caller, guildId, profile)`**, pendant de `ResolveOperationChannelUnderLock` :
   `RunDeadlinesUnderLock(null, …)` puis `_access.ResolveGuild`. Elle lance les passes des sondages et des événements,
   **pas** l'archivage : la règle des fils (ADR 0020, § 5) ne change pas. Toute opération de guilde y passe, résolveurs
   privés compris (`ResolveMember`, ceux des rôles, des emojis, des stickers, des webhooks, `CheckCommandScope`).
   `_access.ResolveGuild` ne reste appelé directement que par la portée d'une route (`RouteScopes.cs`, qui n'écrit rien)
   et par le filtre de `ListCurrentUserGuilds`.
3. **Appels explicites** de `RunDeadlinesUnderLock(null, …)`, là où rien n'est résolu par 1 ou 2 : `ExecuteWebhook`,
   après le jeton (la passe d'archivage le saute, mais il crée un message) ; `ProjectUnderLock`, une fois, avant la
   boucle des guildes et avant de lire `_lastChangeNumber` ; `GetOrCreateDmChannel` et `GetOrCreateUserDmChannel`, qui
   rendent un salon existant avec son `last_message_id` ; `SetGuildFeatures`, qui trouve sa guilde sans résolveur : un
   geste du seed sur une guilde lance la passe (ADR 0021, § 6). `CreateGroupDmChannel` n'en a pas besoin : il crée toujours un salon neuf, sans message.

Ce que chaque point couvre, et le test qui le fixe (`Rest/Polls/PollExpiryTests` ; chacun : un sondage échu, l'horloge
avancée, **cette seule opération**, puis l'assertion). La colonne « Assertion » résume le test :

| Opération | Entrée | Pourquoi | Assertion |
| --- | --- | --- | --- |
| opérations de salon et de message (`ResolveOperationChannelUnderLock`) | 1 | montrent ou écrivent un message | `GET` du message : `is_finalized` ; envoi : le résultat le précède |
| `DeleteChannel`, `RemoveGroupDmRecipient` | 1 | le salon part avec ses sondages | `MESSAGE_UPDATE`, `MESSAGE_CREATE`, puis `CHANNEL_DELETE` |
| `ListActiveThreads`, `ListArchivedThreads` | 1 | `last_message_id` et compteurs d'un fil | un test chacune : le fil rendu porte le message de résultat |
| `ProjectInteractionGuild` | 1 | `last_message_id` des salons et des fils du cache | `Interaction.Guild` montre le résultat |
| création d'une interaction (`FindInteractionChannelUnderLock`), `RespondToInteraction`, routes à jeton, `GetInteractionOutcome` (`GetResult`, `WaitForAsync`) | 1 | salon et messages du payload, message d'un composant, réponse à sondage | le payload d'un clic sur un sondage échu et `GetResult` le montrent terminé (`Interactions/InteractionPollTests`) |
| messages d'un webhook (`ResolveWebhookMessageUnderLock`) | 1 | rendent un message | `GET` par jeton : `is_finalized` |
| `GetChannelMessages` (`discord.Messages`), pour un salon qui porte des messages | 1 | montre les messages du salon | `ChannelMessagesTests` : le sondage échu est terminé et son résultat présent, `MESSAGE_UPDATE` puis `MESSAGE_CREATE` |
| `ListGuildChannels` | 2 | `last_message_id` de chaque salon | le salon rendu porte le message de résultat |
| `BanGuildUser`, `BulkBanGuildUsers` | 2 | la purge retire les messages récents du banni | un test chacune : le résultat, créé par la passe, est purgé avec `delete_message_seconds` > 0, gardé avec 0 |
| `LeaveGuild`, `RemoveGuildMember` et ban du bot | 2 | après, le bot ne reçoit plus rien de la guilde | `MESSAGE_CREATE` de type 46 reçu avant `GUILD_DELETE` |
| ce qui ouvre un `BotViewCommit` (`TrackBotViewUnderLock`) : `UpdateGuildRole`, `DeleteGuildRole`, `UpdateGuildMember`, `AddMemberRole`, `RemoveMemberRole`, les overwrites, `CreateGuildChannel`, `UpdateChannel`, `DeleteChannel`, `UpdateChannelPositions`, les états vocaux (`SetVoiceState`, `JoinVoiceChannel`, `LeaveVoiceChannel`, `EndVoiceStatesOfSession`) | 1, avant le commit | changent ce que le bot voit d'un salon | `VIEW_CHANNEL` retirée au bot après l'échéance, par un rôle puis par un overwrite : `MESSAGE_UPDATE` et `MESSAGE_CREATE` reçus, avant le `CHANNEL_UPDATE` ou le `CHANNEL_DELETE` du commit |
| `CreateRole`, `UpdateRolePositions`, `UpdateGuild` | 2 | opérations de guilde sans suivi de vue | aucune assertion propre |
| `AddMember` du bot | 1 et 2 | `GUILD_CREATE` doit montrer la fin, sans event avant | ni `MESSAGE_UPDATE` ni `MESSAGE_CREATE` avant `GUILD_CREATE` |
| `ExecuteWebhook` | 3 | crée un message après l'échéance | le résultat le précède |
| `ProjectUnderLock` (`SubscribeGateway`, `TakeProjection`) | 3 | `GUILD_CREATE` d'une session neuve | [`gateway.md`](gateway.md), « Sondages » |
| ouverture d'un DM (`GetOrCreateDmChannel`, `GetOrCreateUserDmChannel`) | 3 | `last_message_id` du salon rendu | `POST /users/@me/channels` porte le message de résultat |
| `SetGuildFeatures` | 3 | geste du seed sur une guilde | `guild.SetFeatures` après l'échéance : la fin est publiée |

Les autres opérations de guilde (membres, emojis, stickers, invitations de guilde, commandes de guilde, op 8) lancent
la passe par l'entrée 2 sans en dépendre : c'est le prix d'une règle sans liste. Le fake n'a pas de suppression de
guilde.

**Sans passe**, et pourquoi :

- `ResolveChannelScope` et `ResolveGuildScope` : la portée d'une route n'écrit jamais ; l'opération du handler la lance.
- Les lectures d'inspection, sans contrôle d'accès, pour le seed et ses messages d'erreur : `FindMessage`,
  `FindChannel`, `FindDmChannel`, `FindGuild`, `FindInteractionMessageChannel`, `HasInteraction`. Un sondage échu s'y
  montre ouvert tant qu'aucune opération n'a couru. Aucune API publique ne rend un message par ces lectures.
- Les opérations sans guilde ni salon : utilisateurs (`CreateUser`, `UpdateUser`, `ListCurrentUserGuilds`), identité du
  bot, commandes globales, emojis d'application, présence, `CreateGuild`, `CreateGroupDmChannel` (salon neuf), ping et
  livraison HTTP d'une interaction. Aucune ne montre un message ni ne change la vue d'un salon.
- Les opérations qui atteignent une ressource de guilde **sans résoudre la guilde** : `GetWebhookByToken`,
  `ModifyWebhookByToken`, `DeleteWebhookByToken` (le jeton fait foi), `GetInvite` (par son code), `GetSticker` (par son
  ID). Elles ne montrent ni message ni salon daté, et ne changent pas la vue du bot ; le test d'architecture ci-dessous
  ne les voit pas, elles n'appellent aucun résolveur.

`Architecture/OperationResolverTests` garde la règle : dans `State/FakeDiscordState*.cs`, `_access.ResolveGuild(` et
`_access.ResolveChannel(` n'apparaissent que dans les deux résolveurs d'opération et `ListCurrentUserGuilds` (la portée
d'une route, `State/RouteScopes.cs`, n'est pas dans ces fichiers), `ArchiveDueThreadsUnderLock(` et
`StartAndEndDueScheduledEventsUnderLock(` que dans `RunDeadlinesUnderLock`. **Limite** : le test ne voit que les appels de ces membres ; une opération qui lit `_guilds`,
`_channels` ou `_messages` directement, sans rien résoudre, le passe. La relecture reste le seul garde de ce cas.

**Un seul instant par opération.** La passe alloue l'ID d'un message de résultat : une opération qui a déjà lu l'horloge
ne doit pas laisser une passe la relire plus tard, sinon l'ID qu'elle alloue ensuite ne suit plus le précédent et le
générateur refuse, sondage terminé et opération perdue. Elle passe son instant (`ref now`) à toute résolution suivante :
`ResolveForward` sous `CreateMessage`, `ListActiveThreads` entre sa passe et `ResolveOperationGuildUnderLock` (qui a une
surcharge `ref`).

### Votants

```csharp
internal StateResult<ImmutableArray<UserSnapshot>> ListPollVoters(
    StateCaller caller, ulong channelId, ulong messageId, int answerId, ulong? after, int limit);
```

`ResolveOperationChannelUnderLock` ; `UnknownMessage` pour un message absent **ou sans sondage** (P19) ; une réponse que
le sondage n'a pas rend une liste vide ; sinon les votants d'ID strictement supérieur à `after`, par ID croissant,
`limit` au plus. Vaut pour un sondage terminé. Opération de lecture avec `StateCaller` : rien à ajouter à la liste
blanche de `RestIsolationTests`.

### Seed

Décision : ADR 0021, § 2 et § 4 à § 6. `SeededMessageOptions.Poll` (`MessagePollProperties?`) et trois gestes sur
`SeededTextChannel`, `SeededVoiceChannel`, `SeededDMChannel` et `SeededThread`, chacun une ligne qui délègue à
`SeedGuard`, dans l'ordre de tous les autres (arguments, `fake.ThrowIfDisposed()`, opération avec `Fixture`, refus
traduit) :

```csharp
public void Vote(ulong messageId, int answerId, ulong userId);        // SeedGuard.AddPollVote
public void RemoveVote(ulong messageId, int answerId, ulong userId);  // SeedGuard.RemovePollVote
public void EndPoll(ulong messageId);                                  // SeedGuard.EndPoll
```

- **`Poll` d'un message seedé** (`Seed/SeedPolls.cs`, sur le modèle de `SeedComponents`) : NetCord ne donne pas de
  `WriteTo` public à `MessagePollProperties` et son contexte de sérialisation est interne. Le seed écrit donc lui-même
  l'objet `poll`, par un `Utf8JsonWriter`, à partir des propriétés **publiques** (`Question.Text`, `Answers[n].PollMedia`
  avec `Text` et `Emoji.Id` / `Emoji.Name`, `DurationInHours`, `AllowMultiselect`, `LayoutType`), puis le fait lire par
  `PollValidation.ReadPoll` : mêmes bornes que la route, sans réflexion. Toute erreur de champ ⇒ `ArgumentException`
  nommée `options`, rien d'écrit. Un message seedé qui a un sondage peut avoir un `content` vide ; tout auteur que
  `Message` accepte convient. `Poll` avec `ComponentsV2` ⇒ `ArgumentException`. Un post seedé
  (`SeededForumChannel.Post`) n'a pas de `SeededMessageOptions`, donc pas de sondage.
- **Refus des gestes** (`InvalidOperationException`, rien d'écrit par le geste ; la passe qui le précède a pu terminer
  des sondages échus) :

  | Geste | Refus de l'état | Message |
  | --- | --- | --- |
  | tous | `UnknownChannel`, `UnknownMessage` | description générique de `Unwrap` |
  | tous | `NotAPollMessage` | « Message {id} has no poll. » |
  | `Vote`, `RemoveVote`, `EndPoll` | `PollExpired` | « The poll of message {id} has ended. » |
  | `Vote`, `RemoveVote` | réponse inconnue | « The poll of message {id} has no answer {answerId}: its answers are 1 to {n}. » |
  | `Vote`, `RemoveVote` | `UnknownUser`, `NotChannelRecipient` | description générique |
  | `Vote` | `ThreadArchived` | celui du geste `Reaction` dans un fil archivé |
  | `Vote`, `RemoveVote`, `EndPoll` sur le message de départ d'un fil | `NotAPollMessage` | « Message {id} has no poll. » |
  | `Vote`, `RemoveVote` | votant bot | « User {userId} is a bot: apps cannot vote on polls. » |
  | `Vote` | voix déjà donnée (`false`) | « User {userId} has already voted for answer {answerId} of message {id}. » |
  | `Vote` | choix unique, autre réponse déjà choisie | « The poll of message {id} allows one answer per user: remove the vote of user {userId} for answer {other} first. » |
  | `RemoveVote` | voix absente (`false`) | « User {userId} has no vote for answer {answerId} of message {id}. » |
  | `EditMessage` (geste existant) | `CannotEditPollMessage` | « Message {id} has a poll: a poll message cannot be edited. » |

- Guilde sans le bot, salon privé sans le bot : les gestes passent, rien n'est dispatché. Rien dans `Recorded.Requests`.

### Tests

`State/PollStateTests` (votes, choix unique, refus, passe, ordre des fins échues, horloge non lue sans sondage ouvert,
invariant de `_openPolls`), `Facade/SeedPollTests` et `Facade/SeedPollGatewayTests` (les gestes par les vrais clients
NetCord), `Rest/Polls/PollVotersRouteTests`, `PollExpireRouteTests` et `PollExpiryTests` (un test par ligne du tableau de
« Où la passe est lancée »), `Rest/Messages/PollMessageTests` (`520003`), `Rest/Threads/ForumPostPollTests`,
`Architecture/OperationResolverTests`, et `PollsConformanceTests` (projet de conformité).

## Événements planifiés, stages et auto-modération

Décision : [ADR 0022](../adr/0022-scheduled-events-stages-auto-moderation.md) (proposée). Les **événements planifiés**
sont livrés (M4-REST-07A), les **stage instances** (M4-REST-07B) et les **règles d'auto-modération** (M4-REST-07C) aussi.
Routes, corps, refus et hypothèses SE1 à SE17, SI1 à SI10, AM1 à AM12 : [`rest-validation.md`](rest-validation.md),
section de même nom ; dispatchs : [`gateway.md`](gateway.md), section de même nom.

### Événements : modèle

`State/ScheduledEvents.cs` (entité, `ScheduledEventInput`, `ScheduledEventUpdate`, instantanés, faits) et
`FakeDiscordState.ScheduledEvents.cs` (opérations).

- **`ScheduledEventEntity`** : `Id`, `GuildId`, `ChannelId` (nul pour un externe), `CreatorId`, `Name`, `Description`,
  `EntityType` (1, 2, 3), `Location` (externe seulement), `StartsAt`, `EndsAt`, `Status` (1 à 4), `ImageHash`,
  `Subscribers` (`SortedSet<ulong>`). Ni `privacy_level` (toujours 2 au rendu), ni récurrence, ni `entity_id` : celui-ci
  se déduit de la scène (« Stage instances »).
- **Rangement** : `_scheduledEvents` (par ID, pour le fake entier) et `GuildEntity.ScheduledEventIds`, l'ensemble trié
  des ID d'une guilde. Un événement terminé y reste (SE2).
- **Échéances** : `_dueScheduledEvents`, un `SortedSet<(DateTimeOffset Due, ulong EventId)>` qui ne nomme que les
  événements **externes** `SCHEDULED` (`Due` = `StartsAt`) ou `ACTIVE` (`Due` = `EndsAt`). Une seule fonction y écrit,
  `TrackScheduledEventUnderLock(entity)`, appelée après toute écriture de `Status`, `StartsAt`, `EndsAt` ou
  `EntityType` : elle retire l'entrée de l'événement (`ScheduledEventEntity.TrackedDue`) puis la remet s'il y a lieu.
  Un événement de stage ou vocal n'y entre jamais (ADR 0022, § 2).
- **Invariants par type**, jugés à la création et après toute modification : stage ⇒ salon de type 13 de la guilde ;
  vocal ⇒ salon de type 2 ; externe ⇒ `ChannelId` nul, `Location` de 1 à 100 caractères, `EndsAt` non nul. `EndsAt`,
  quand il existe, est strictement après `StartsAt`.
- **Événement vu** : `IsScheduledEventSeenUnderLock(guild, entity, viewer)` = externe, ou `IsViewedUnderLock` de son
  salon. C'est la seule question pour les lectures de l'appelant `Bot` et la projection ; le silence des faits pose la
  même sur le `ChannelId` de l'instantané.
- **Instantané** `ScheduledEventSnapshot` : les champs de l'entité, `Creator` (`UserSnapshot`), `UserCount` et
  `EntityId`, l'ID de la scène liée (`StageOfEventUnderLock`), donc non nul pour un événement de stage `ACTIVE` seul. Les
  faits le portent ; le rendu choisit d'écrire `user_count` ou non.
- **Entrées** : `ScheduledEventInput` (création) et `ScheduledEventUpdate` (modification, dont les champs effaçables
  sont des `Change<T>` : description, hash d'image, fin, salon, lieu).

### Événements : opérations

```csharp
internal StateResult<ScheduledEventSnapshot> CreateScheduledEvent(StateCaller caller, ulong guildId, ScheduledEventInput input);
internal StateResult<ScheduledEventSnapshot> UpdateScheduledEvent(StateCaller caller, ulong guildId, ulong eventId, ScheduledEventUpdate update);
internal StateResult<ScheduledEventSnapshot> DeleteScheduledEvent(StateCaller caller, ulong guildId, ulong eventId);
internal StateResult<ScheduledEventSnapshot> GetScheduledEvent(StateCaller caller, ulong guildId, ulong eventId);
internal StateResult<ImmutableArray<ScheduledEventSnapshot>> ListScheduledEvents(StateCaller caller, ulong guildId);
internal StateResult<ImmutableArray<ScheduledEventSubscriber>> ListScheduledEventUsers(
    StateCaller caller, ulong guildId, ulong eventId, ulong? before, ulong? after, int limit);
internal StateResult<bool> AddScheduledEventUser(StateCaller caller, ulong guildId, ulong eventId, ulong userId);    // seed
internal StateResult<bool> RemoveScheduledEventUser(StateCaller caller, ulong guildId, ulong eventId, ulong userId); // seed
```

Toutes commencent par `ResolveOperationGuildUnderLock` (donc la passe), puis cherchent l'événement **dans cette guilde**
(`UnknownScheduledEvent`). Ordre des refus qui suivent, le même pour toutes ; `Fixture` saute les lignes « Bot » :

| Rang | Refus | Opérations |
| --- | --- | --- |
| 1 | Bot : événement non vu ⇒ `MissingAccess` | lire, modifier, supprimer, inscrits |
| 2 | Bot : permissions sur l'événement **tel qu'il est** ⇒ `MissingPermissions` (table de `rest-validation.md`) ; son salon existe toujours, un salon supprimé emportant ses événements | modifier, supprimer |
| 3 | `Status` 3 ou 4 ⇒ `ScheduledEventFinished` | modifier, inscrire, désinscrire |
| 4 | **salon d'arrivée**, quand le type d'arrivée est stage ou vocal : absent, ou `"channel_id": null` explicite ⇒ `ScheduledEventFieldRequired` (`channel_id`) ; inconnu ou d'une autre guilde ⇒ `UnknownChannel` ; d'un type qui n'est pas celui de l'événement ⇒ `CannotExecuteOnChannelType`. **Aucun `MissingAccess` ici** : un salon que le bot ne voit pas, ou vocal sans `CONNECT`, est résolu comme un autre | créer ; modifier quand le type ou le salon change |
| 5 | Bot : permissions **à l'arrivée** ⇒ `MissingPermissions` : dans le salon résolu au rang 4, dans la guilde pour un externe. C'est ici que répond un salon d'arrivée non vu ou sans `CONNECT` : `VIEW_CHANNEL` et `CONNECT` y manquent, donc `50013` et non `50001` | créer ; modifier quand le type ou le salon change |
| 6 | forme, un `StateFailureKind` par cas, rendu en `50035` (noms, chemins et codes dans `rest-validation.md`, « Corps »), le **premier** cas trouvé seul : champ figé d'un événement `ACTIVE` ; `channel_id` absent d'un passage à l'externe ; ce que l'externe exige ou refuse ; début passé ; fin avant le début ; transition de statut | créer, modifier |
| 7 | 100 événements `SCHEDULED` ou `ACTIVE` dans la guilde (`MaxUncompletedScheduledEvents`) ⇒ `TooManyScheduledEvents` | créer |

Au rang 8, `UpdateScheduledEvent` seul : le début d'un événement de stage dont le salon d'arrivée a déjà une scène ⇒
`StageCreationFailed` (« Stage instances »).

- **Le salon avant ses permissions** (rangs 4 et 5). Type et salon d'arrivée = ceux du corps, sinon ceux de
  l'événement. Une permission ne se lit jamais dans un salon qui n'est pas résolu : un `channel_id` absent, inconnu,
  d'une autre guilde ou du mauvais type répond son refus du rang 4 **avant** tout `50013` de l'arrivée, à la création
  comme au `PATCH`. Un bot sans `CREATE_EVENTS` qui crée dans un salon inconnu reçoit donc `10003`.
- **Créateur** : l'appelant `Bot` ; pour `Fixture`, `input.CreatorId`, qui doit être membre de la guilde
  (`UnknownUser`, `UnknownMember`). Le début dans le passé n'est refusé qu'à `Bot` : le seed doit pouvoir poser un
  événement « dont l'heure est passée » (un externe ainsi seedé est démarré par la passe de l'opération suivante,
  même avec l'horloge figée).
- **Transitions** (`ChangeStatusUnderLock`, seule fonction qui écrit `Status`, appelée par `UpdateScheduledEvent` et la
  passe, et les opérations de scène) : 1 → 2, 2 → 3, 1 → 4 (`IsScheduledEventTransition`). Elle appelle
  `TrackScheduledEventUnderLock` et ne publie rien pour l'événement : son appelant le fait. Elle ouvre et ferme la scène
  liée, dont elle publie le fait (« Stage instances »). **Le statut courant redemandé** dépend de l'appelant, et
  `UpdateScheduledEvent` le juge avant de l'appeler : `Bot`, accepté, le statut ne change pas (SE7) ; `Fixture`, refusé
  (`InvalidScheduledEventTransition`), un geste du seed sans effet devant lever sans rien écrire. Un refus portant sur le
  statut (`ScheduledEventFinished`, `InvalidScheduledEventTransition` de l'état courant) le met dans
  `StateFailure.Index`, que le message du seed nomme.
- **Lieu** : un externe le garde tant que le corps ne l'envoie pas ; `entity_metadata` ou `location` à `null` l'efface
  (ce qu'un externe refuse ensuite), un objet sans `location` le laisse. Un événement qui n'est pas externe n'en a
  pas : `entity_metadata` y est sans effet.
- **Modification acceptée** : `ScheduledEventUpdated`, même sans changement (SE10), donc aussi pour le `PATCH` d'un
  bot qui redemande le statut courant. **Suppression** : tout statut ; l'entrée d'échéance part ;
  `ScheduledEventDeleted`.
- **Inscrits.** `AddScheduledEventUser` : `UnknownUser`, `UnknownMember`, bot, celui du fake compris
  (`ScheduledEventSubscriberIsBot`) ; déjà inscrit ⇒ `false`, rien d'écrit ; sinon `ScheduledEventUserAdded`.
  `RemoveScheduledEventUser` : `UnknownUser` seulement (l'inscrit peut avoir quitté la guilde) ; absent ⇒ `false` ;
  sinon `ScheduledEventUserRemoved`. Le départ, l'expulsion ou le ban d'un membre ne touche à aucune inscription
  (ADR 0022, § 3), ni aux événements qu'il a créés, qui gardent leur `creator` (hypothèse).
  `ListScheduledEventUsers` : ID d'utilisateur croissant ; `before` l'emporte sur `after` et rend les `limit` plus
  grands ID inférieurs, en ordre croissant ; `ScheduledEventSubscriber(User, Member?)`, `Member` nul pour qui n'est
  plus membre.
- **`ListScheduledEvents`** : `SCHEDULED` et `ACTIVE`, par ID croissant ; pour `Bot`, les seuls événements vus.
  `GetScheduledEvent` rend aussi un événement terminé.
- **Salon supprimé** : `DeleteChannel` appelle `DeleteScheduledEventsOfChannelUnderLock` à côté de
  `DeleteInvitesOfChannelUnderLock`, **avant** `RemoveChannelUnderLock` : un `ScheduledEventDeleted` par événement du
  salon, terminés compris, par ID croissant, jugés sur la vue d'avant (SE11). Elle retire les entités elle-même, **sans
  passer par `DeleteScheduledEvent`** : aucun statut ne change. Ordre complet : `InviteDeleted`,
  `ScheduledEventDeleted`, `StageInstanceDeleted`, `GuildUpdated`, `ChannelDeleted`, `VoiceStateUpdated`.
  **Exception à SI6** : ici l'événement part avant la scène, les deux étant emportés par le salon sans que l'un
  entraîne l'autre.
- **Faits** : `ScheduledEventCreated`, `ScheduledEventUpdated`, `ScheduledEventDeleted` (`Number`, `GuildId`,
  l'instantané) ; `ScheduledEventUserAdded`, `ScheduledEventUserRemoved` (`Number`, `GuildId`, `EventId`, `UserId`,
  `ChannelId` de l'événement). Aucun contexte Gateway à joindre. La Gateway les traduit en
  `GUILD_SCHEDULED_EVENT_…` (`ScheduledEventDispatches`).
- **Silence** : `IsWithheldFromBotUnderLock` tait les cinq faits d'un événement dont `ChannelId` est non nul et le salon
  non vu, jugé à la publication. Rien n'est rattrapé quand la vue change : pas de suivi `BotViewCommit` à ouvrir, les
  opérations d'événement ne changent la vue d'aucun salon.
- **Projection** : `GuildProjection.ScheduledEvents`, ce que `ListScheduledEvents` rend au bot
  (`ListedScheduledEventsUnderLock`). Le payload `GUILD_CREATE` l'écrit (`guild_scheduled_events`).

### Événements : la passe

`StartAndEndDueScheduledEventsUnderLock(ref DateTimeOffset? now)`, appelée par `RunDeadlinesUnderLock` **après**
`EndDuePollsUnderLock` et avant l'archivage des fils, avec la même garde que les sondages (rien tant qu'un
`BotViewCommit` est ouvert). Rien, sans lire l'horloge, si `_dueScheduledEvents` est vide ; sinon `now ??=
ReadClock()`, puis tant que le minimum a `Due <= now` : `ChangeStatusUnderLock` vers 2 (l'entrée revient avec `EndsAt`)
ou vers 3. Donc par échéance puis par ID, et un événement dont le début et la fin sont passés donne deux
`ScheduledEventUpdated` de suite. La passe n'alloue aucun ID : la règle « un seul instant par opération » ne s'y ajoute
pas.

- Aucun point d'entrée nouveau : toutes les opérations d'événement résolvent leur guilde par les résolveurs
  d'opération, comme le reste du fake. Les trois entrées de « Où la passe est lancée » démarrent et terminent donc les
  événements externes de tout le fake, quelle que soit l'opération
  (`Rest/ScheduledEvents/ScheduledEventDeadlineTests` : chaque route, un geste du seed, une lecture de salon, le départ
  du bot, la projection d'une session neuve).
- **M4-REST-03B** (`GetInvite`, sans résolveur) devra lancer `RunDeadlinesUnderLock(null, …)` avant de lire le statut
  de l'événement qu'il rend.
- Écart avec l'ADR 0003, celui de l'ADR 0021 : une lecture peut publier, et un refus suit parfois un commit.

### Stage instances

`State/StageInstances.cs` (entité, `StageInstanceInput`, instantané, faits) et `FakeDiscordState.StageInstances.cs`
(opérations). `_stageInstances`, par **ID de salon** : `StageInstanceEntity` (`Id`, `GuildId`, `ChannelId`, `Topic`,
`PrivacyLevel`, `ScheduledEventId`). `discoverable_disabled` n'est pas stocké : il est rendu `false`.

```csharp
internal StateResult<StageInstanceSnapshot> CreateStageInstance(StateCaller caller, StageInstanceInput input);
internal StateResult<StageInstanceSnapshot> GetStageInstance(StateCaller caller, ulong channelId);
internal StateResult<StageInstanceSnapshot> UpdateStageInstance(StateCaller caller, ulong channelId, string? topic, StageInstancePrivacyLevel? privacyLevel);
internal StateResult<StageInstanceSnapshot> DeleteStageInstance(StateCaller caller, ulong channelId);
```

- **Ordre**, pour les quatre : `ResolveOperationChannelUnderLock` (`UnknownChannel`, `MissingAccess`) ; pour créer, un
  salon qui n'est pas de type 13 ⇒ `CannotExecuteOnChannelType` ; Bot, sauf pour lire : modérateur de scène
  (`CheckStageModeratorUnderLock` : `MANAGE_CHANNELS`, `MUTE_MEMBERS` et `MOVE_MEMBERS` dans le salon) ⇒
  `MissingPermissions` ; puis `StageAlreadyOpen` (créer) ou `UnknownStageInstance` (les trois autres, salon d'un autre
  type compris).
- **`guild_scheduled_event_id` à la création** : événement absent de la guilde ⇒ `UnknownScheduledEvent` ; qui n'est pas
  l'événement de stage `SCHEDULED` de ce salon ⇒ `InvalidStageScheduledEvent` ; sinon la scène est créée (`Topic` et
  `PrivacyLevel` de la requête) **puis** `ChangeStatusUnderLock` démarre l'événement, sans rouvrir de scène. Aucune
  permission sur l'événement n'est demandée.
- **Lien** (ADR 0022, § 4). `ChangeStatusUnderLock`, seule fonction qui écrit `Status`, déplace la scène avec
  l'événement, pour le bot, le seed et la passe :
  - 1 → 2 d'un événement de stage : `UpdateScheduledEvent` refuse d'abord un salon d'arrivée dont la scène est ouverte
    (`StageCreationFailed`) et réserve l'ID de la scène (`ResolveNewId`), **avant** la première écriture ; puis
    `ChangeStatusUnderLock` reçoit cet ID et ouvre la scène (`OpenStageUnderLock`) : `Topic` = le nom de l'événement (100
    caractères au plus, un sujet en admet 120), `PrivacyLevel` 2, `ScheduledEventId` posé ;
  - 2 → 3 : la scène qui nomme l'événement est fermée (`CloseStageOfEventUnderLock`) ; `DeleteScheduledEvent` d'un
    événement `ACTIVE` l'appelle aussi ;
  - `DeleteStageInstance` d'une scène liée : la scène part, puis l'événement passe à 3, sans qu'aucune permission sur
    lui ne soit jugée.
  - Un seul verrou ; **le fait de la scène d'abord**, puis celui de l'événement (SI6).
  - Renommer un événement `ACTIVE` ne change pas le sujet de la scène, et modifier la scène ne renomme pas
    l'événement.
  - L'`entity_id` de l'événement (SE14) n'est pas stocké : `SnapshotOf` le lit dans `_stageInstances`
    (`StageOfEventUnderLock`). La scène s'ouvre avant que le statut change et se ferme avant aussi : le fait
    `ScheduledEventUpdated` porte la valeur du moment, et `ScheduledEventDeleted` d'un événement `ACTIVE` l'ID de la
    scène qu'il emporte.
- **Salon supprimé** : `DeleteStageInstanceOfChannelUnderLock`, après `DeleteScheduledEventsOfChannelUnderLock` et
  avant `RemoveChannelUnderLock`. L'événement lié est déjà retiré : la scène part sans changement de statut, et son
  fait **suit** ceux des événements, à l'inverse de SI6 (« Événements : opérations », « Salon supprimé »).
- **Rien d'autre ne ferme une scène** : ni le salon vide, ni l'absence d'orateur. Aucune opération de stage ne lit ni
  n'écrit `_voiceStates` ; `Suppress` reste celui de « États vocaux ». Aucune n'écrit de message : les messages
  système de stage (types 27, 28, 29, 31) sont hors périmètre (ADR 0022, § 10 ; SI10).
- **Faits** : `StageInstanceCreated`, `StageInstanceUpdated` (toute modification acceptée, même sans changement),
  `StageInstanceDeleted` (`Number`, `GuildId`, l'instantané). **Jamais tus** par la vue du salon (SI8), alors que les
  faits de l'événement lié le sont. La Gateway les traduit en `STAGE_INSTANCE_…` (`StageInstanceDispatches`).
- **Projection** : `GuildProjection.StageInstances`, toutes les scènes de la guilde par ID (`StageInstancesOfUnderLock`).
  Le payload `GUILD_CREATE` l'écrit (`stage_instances`).

### Auto-modération

`State/AutoModeration.cs` (entité, `AutoModerationRuleInput`, `AutoModerationRuleUpdate`, `AutoModerationTrigger`,
instantanés, faits, bornes de `AutoModerationRules`) et `FakeDiscordState.AutoModeration.cs` (opérations).
`_autoModerationRules` par ID, et par guilde l'ensemble trié de ses ID. `AutoModerationRuleEntity` : `Id`, `GuildId`, `CreatorId`, `Name`, `EventType`,
`TriggerType`, `TriggerMetadata` (une valeur : `KeywordFilter`, `RegexPatterns`, `AllowList`, `Presets`,
`MentionTotalLimit`, `MentionRaidProtectionEnabled`), `Actions` (`Type`, `ChannelId`, `DurationSeconds`,
`CustomMessage`), `Enabled`, `ExemptRoles`, `ExemptChannels`. **Aucune `Regex` n'est construite**, aucun joker lu. La
règle ne garde que les clés de son type de déclencheur (`AutoModerationRules.MetadataOf`).

- **Opérations** : `CreateAutoModerationRule`, `GetAutoModerationRule`, `ListAutoModerationRules` (par ID),
  `UpdateAutoModerationRule`, `DeleteAutoModerationRule`, toutes par `ResolveOperationGuildUnderLock` puis la règle
  **dans cette guilde** (`UnknownAutoModerationRule`). `MANAGE_GUILD` est déclarée par la liaison et rejugée ici.
- **Refus de l'état**, dans l'ordre, après la guilde, `MANAGE_GUILD` et la règle : Bot, une action `TIMEOUT` envoyée
  sans `MODERATE_MEMBERS` ⇒ `MissingPermissions` ; fixture, `creatorId` nommé qui n'est pas un utilisateur membre
  (`UnknownUser`, `UnknownMember` ; sans lui, le propriétaire) ; puis ce qui dépend du type de la règle, jugé sur ce
  qui est envoyé (`CheckRuleUnderLock`) : type d'event (`InvalidAutoModerationEventType`), `allow_list`
  (`TooManyAutoModerationAllowListEntries`, `Limit`), et action par action `TIMEOUT`
  (`InvalidAutoModerationTimeout`) ou salon d'alerte qui n'est pas un salon à messages de la guilde
  (`InvalidAutoModerationAlertChannel`), avec l'`Index` de l'action ; à la création, limite du type (6 pour `KEYWORD`,
  1 pour chaque autre) ⇒ `TooManyAutoModerationRules` (`Limit`). Rôles et salons exemptés ne sont pas cherchés, et rien
  n'est nettoyé quand un rôle ou un salon disparaît (AM6).
- **Modification** : ce qui est `null` ne change pas ; `trigger_metadata` envoyé **remplace** les métadonnées (AM7).
  Toute modification acceptée publie son fait, même sans changement.
- **Faits** : `AutoModerationRuleCreated`, `…Updated`, `…Deleted` (`Number`, `GuildId`, l'instantané), et
  `AutoModerationActionExecuted` (`Number`, `GuildId`, `Action`, `RuleId`, `RuleTriggerType`, `UserId`, `ChannelId`,
  `MessageId?`, `AlertSystemMessageId?`, `Content`, `MatchedKeyword?`, `MatchedContent?`). Les quatre sont **réservés** :
  `IsWithheldFromBotUnderLock` les tait quand le bot n'a pas `MANAGE_GUILD` dans la guilde au moment du fait (« Events
  réservés »). Rien dans `GuildProjection`. La Gateway les traduit en `AUTO_MODERATION_…` (`AutoModerationDispatches`).

**Déclenchement** (seed seulement) :

```csharp
internal StateResult<ulong?> TriggerAutoModerationRule(StateCaller caller, ulong channelId, AutoModerationTrigger trigger);
// AutoModerationTrigger(RuleId, AuthorId, Content, MatchedKeyword, MatchedContent)
```

1. `ResolveOperationChannelUnderLock` ; salon de guilde qui porte des messages, sinon `CannotExecuteOnChannelType`.
2. Règle de **cette** guilde (`UnknownAutoModerationRule`) ; `Enabled` ; `EventType` 1 : refus propres sinon.
3. Auteur : `UnknownUser`, `UnknownMember`, bot ⇒ refus propre. Exemptions de la règle (`CheckExemptionUnderLock`) :
   un rôle de l'auteur dans `ExemptRoles` (`@everyone` y exempte tout le monde), ou le salon (le parent, pour un fil)
   dans `ExemptChannels` ⇒ refus propre. L'exemption des membres qui ont `MANAGE_GUILD`, que les docs développeur ne
   disent pas, n'est pas appliquée (AM12).
4. Ces contrôles valent que la règle ait ou non une action `BLOCK_MESSAGE` : dans un salon de guilde, `CreateMessage` ne
   refuse rien de plus à `Fixture`. Un contenu nul ou vide est une `ArgumentException` propre au geste (« Seed »), levée
   avant l'opération ; sa longueur n'est pas contrôlée, comme pour les autres gestes du seed. Puis tous les ID
   nécessaires sont alloués (message, puis alertes), avant la première écriture.
5. Sans action `BLOCK_MESSAGE` : le message est créé par `BuildMessageUnderLock` et `SendMessageUnderLock`, le chemin
   commun avec `CreateMessage` (un fil archivé est désarchivé et l'auteur y entre), `MessageCreated`. Avec : rien n'est
   créé, rien n'est désarchivé, le résultat est `null`.
6. Puis chaque action, par `Type` croissant, l'ordre du tableau départageant :

   | Type | Écriture | Faits |
   | --- | --- | --- |
   | 1 | aucune | `AutoModerationActionExecuted`, sans `MessageId` |
   | 2 | message d'alerte dans `ChannelId` de l'action (forme ci-dessous), par `IndexMessageUnderLock` | `MessageCreated`, puis l'exécution avec `AlertSystemMessageId` ; **rien** si le salon n'existe plus |
   | 3 | `CommunicationDisabledUntil` = `now` + `DurationSeconds`, même si un timeout plus long court (AM12) | `MemberUpdated`, puis l'exécution ; **rien** pour le propriétaire et un administrateur (ADR 0019, § 4) |
   | 4 | aucune | aucun |

   `MessageId` est celui du message créé au pas 5, absent s'il est bloqué.
- **Message d'alerte** (AM11, forme rapportée par des tiers) : type 24, auteur le membre, `content` vide, `flags` 0, un
  embed de `type` `auto_moderation_message`, `description` = le contenu, `fields` (`name`, `value` en chaîne, `inline`
  faux) : `rule_name`, `channel_id`, puis s'ils ont une valeur `keyword`, `keyword_matched_content` et
  `flagged_message_id`. Hors de `IsUserMessageType` ; supprimable (`message.mdx`). Le fait du message suit les règles
  des messages : tu dans un salon d'alerte non vu, alors que l'exécution, elle, ne dépend que de `MANAGE_GUILD`.
- Le geste ne compare jamais `Content` à la règle, et rien d'autre ne déclenche une règle : `CreateMessage`,
  `EditMessage` et `UpdateGuildMember` ne lisent pas `_autoModerationRules`.

### Seed

API : ADR 0022, « API publique proposée ». Chaque geste suit l'ordre de tous les autres (arguments,
`fake.ThrowIfDisposed()`, opération avec `Fixture`, refus traduit). Les gestes d'événement sont dans
`Seed/SeedScheduledEvents.cs`, ceux de scène dans `Seed/SeedStageInstances.cs`, ceux d'auto-modération dans
`Seed/SeedAutoModeration.cs` ; tous retombent sur `SeedGuard.Describe` pour les refus communs. `ArgumentException`
avant toute écriture : nom vide ou de plus de 100 caractères, description vide ou de plus de 1000, lieu vide ou de plus
de 100, sujet vide ou de plus de 120 (points de code, comme les routes), `end` qui ne suit pas `start`, `id` nul,
`content` nul (`ArgumentNullException`) ou vide de `TriggerAutoModeration` (règle bloquante comprise).

`voice.ScheduledEvent` lit d'abord le salon (`FindChannel`) pour sa guilde et son type : un salon de stage donne un
événement de type 1, tout autre le type 2, que l'état refuse si ce n'est pas un salon vocal.

| Geste | Opération | Lot |
| --- | --- | --- |
| `guild.ScheduledEvent(name, creatorId, location, start, end, …)` | `CreateScheduledEvent`, type 3 | 07A |
| `voice.ScheduledEvent(name, creatorId, start, end, …)` | `CreateScheduledEvent`, type 1 dans un stage, 2 sinon | 07A |
| `guild.SubscribeToScheduledEvent`, `UnsubscribeFromScheduledEvent` | `AddScheduledEventUser`, `RemoveScheduledEventUser` | 07A |
| `guild.StartScheduledEvent`, `EndScheduledEvent`, `CancelScheduledEvent` | `UpdateScheduledEvent` avec `Fixture`, `status` 2, 3, 4 seul : le statut courant y est refusé, rien n'est publié | 07A |
| `guild.DeleteScheduledEvent` | `DeleteScheduledEvent` | 07A |
| `stage.OpenStage(topic, id)`, `stage.CloseStage()` | `CreateStageInstance`, `DeleteStageInstance` | 07B |
| `guild.AutoModerationRule(rule, creatorId, id)` | `CreateAutoModerationRule` | 07C |
| `channel.TriggerAutoModeration(…)` (`SeededTextChannel`, `SeededVoiceChannel`, `SeededThread`) | `TriggerAutoModerationRule` | 07C |

- **`AutoModerationRule`** (`Seed/SeedAutoModeration.cs`, sur le modèle de `SeedPolls`) : le seed écrit lui-même le
  corps de la route, par un `Utf8JsonWriter`, à partir des propriétés **publiques** d'`AutoModerationRuleProperties`,
  puis le fait lire par le lecteur de la route (`AutoModerationValidators.ReadRule`) : mêmes bornes, sans réflexion.
  Toute erreur de champ, comme une action `null` ou des actions absentes, ⇒ `ArgumentException` nommée `rule`.
  `creatorId` nul : le propriétaire de la guilde. Le type d'event, l'`allow_list` et le `TIMEOUT` incompatibles sont
  donc des `ArgumentException` ; le salon d'alerte et la limite du type, des `InvalidOperationException`.
- **Refus** (`InvalidOperationException`, rien d'écrit par le geste ; la passe qui le précède a pu courir) :

  | Geste | Refus de l'état | Message |
  | --- | --- | --- |
  | tous | `UnknownChannel`, `UnknownUser`, `UnknownMember` | description générique de `Unwrap` |
  | gestes d'événement | `UnknownScheduledEvent` | « Guild {guildId} has no scheduled event {eventId}. » |
  | `ScheduledEvent` | `TooManyScheduledEvents` | « Guild {guildId} already has 100 scheduled events that are scheduled or active. » |
  | `StartScheduledEvent`, `EndScheduledEvent`, `CancelScheduledEvent` | `InvalidScheduledEventTransition` (statut courant compris) et `ScheduledEventFinished`, **même message** | « Scheduled event {id} is {status}: only a scheduled event can start. » ; « …only an active event can end. » ; « …only a scheduled event can be canceled. » |
  | `StartScheduledEvent` | `StageCreationFailed` | « Channel {channelId} already has an open stage: close it before starting scheduled event {id}. » |
  | `SubscribeToScheduledEvent`, `UnsubscribeFromScheduledEvent` | `ScheduledEventFinished` | « Scheduled event {id} is {status}: its subscriptions no longer change. » |
  | `SubscribeToScheduledEvent` | inscrit bot | « User {userId} is a bot: apps cannot subscribe to scheduled events. » |
  | `SubscribeToScheduledEvent` | déjà inscrit (`false`) | « User {userId} is already subscribed to scheduled event {id}. » |
  | `UnsubscribeFromScheduledEvent` | non inscrit (`false`) | « User {userId} is not subscribed to scheduled event {id}. » |
  | `OpenStage` | salon vocal | « Channel {id} is not a stage channel. » |
  | `OpenStage` | `StageAlreadyOpen` | « Channel {id} already has an open stage. » |
  | `CloseStage` | `UnknownStageInstance` | « Channel {id} has no open stage. » |
  | `AutoModerationRule` | limite du type | « Guild {guildId} already has {n} auto moderation rules of trigger type {type}: the maximum is {max}. » |
  | `AutoModerationRule` | salon d'alerte | « Channel {id} is not a channel of guild {guildId} that holds messages: it cannot receive the alerts of a rule. » |
  | `TriggerAutoModeration` | `UnknownAutoModerationRule` | « Guild {guildId} has no auto moderation rule {ruleId}. » |
  | `TriggerAutoModeration` | règle désactivée | « Auto moderation rule {ruleId} is disabled: enable it before triggering it. » |
  | `TriggerAutoModeration` | `event_type` 2 | « Auto moderation rule {ruleId} applies to member profiles, not to messages. » |
  | `TriggerAutoModeration` | auteur bot | « User {userId} is a bot: only the message of a user triggers an auto moderation rule. » |
  | `TriggerAutoModeration` | rôle ou salon exempté | « Rule {ruleId} exempts role {roleId} of user {userId}. » ; « Rule {ruleId} exempts channel {channelId}. » |

- Guilde sans le bot : les gestes passent, rien n'est dispatché. Rien dans `Recorded.Requests`.
- Tests des événements : `State/ScheduledEventStateTests` (faits, passe, ordre des échéances, horloge non lue sans
  échéance, invariant de `_dueScheduledEvents`, salon supprimé), `Facade/SeedScheduledEventTests`,
  `Rest/ScheduledEvents/` et, au projet de conformité, `ScheduledEventsConformanceTests`.
- Tests des scènes : `State/StageInstanceStateTests` (lien dans les deux sens, ordre des faits, salon supprimé,
  générateur en échec, silence, projection), `Facade/SeedStageInstanceTests`, `Rest/StageInstances/StageInstanceRouteTests`
  et `StageInstancesConformanceTests`.
- Tests de l'auto-modération : `State/AutoModerationStateTests` (actions et ordre des faits, refus, générateur en échec,
  limites, silence sans `MANAGE_GUILD`), `Facade/SeedAutoModerationTests`,
  `Rest/AutoModeration/AutoModerationRuleRouteTests` et `AutoModerationConformanceTests`.
- Tests des dispatchs : `Gateway/ScheduledEventDispatchTests`, `Gateway/StageInstanceDispatchTests` et
  `Gateway/AutoModerationDispatchTests`.

## Emojis et stickers

Décision : [ADR 0017](../adr/0017-custom-emojis-and-stickers.md). Les réponses REST des refus (statut, code,
message exact) sont dans [`rest-validation.md`](rest-validation.md) ; la traduction des faits, dans
[`gateway.md`](gateway.md). Les observations du 2026-12-27 (UR-078, UR-079, UR-080) l'emportent sur les
hypothèses de l'ADR : rôle inconnu ignoré pour le bot, WebP animé reconnu, `user` absent des créations et
des modifications d'emoji, `10002` pour une application inconnue.

### Modèle

Fichiers : `State/Expressions.cs` (emojis : entité, snapshot, `EmojiRules`, entrées, faits),
`State/Stickers.cs` (stickers : `StickerRules`, `StickerEntity`, `StickerSnapshot`, entrées, fait),
`State/FakeDiscordState.Emojis.cs`, `State/FakeDiscordState.Stickers.cs`, `Seed/SeededEmojiOptions.cs`,
`Seed/SeededStickerOptions.cs`, `Rest/Routes/Emojis/`, `Rest/Routes/Stickers/`,
`Serialization/EmojiResponses.cs`, `Serialization/StickerResponses.cs`.

- **`EmojiEntity`** : `Id`, `Name`, `GuildId` **ou** `ApplicationId` (exactement un des deux, jamais aucun),
  `CreatorId`, `RoleIds` (liste sans doublon, dans l'ordre reçu ; toujours vide pour un emoji d'application),
  `Animated`, `Available`, `Ordinal`. Pas de `Managed` ni de `RequireColons` : `EmojiWire` écrit
  `managed: false` et `require_colons: true`.
- **`StickerEntity`** : `Id`, `GuildId`, `Name`, `Description` (chaîne nullable gardée telle que reçue : `""`
  reste `""`), `Tags`, `Format` (1 PNG, 2 APNG, 3 Lottie, 4 GIF ; l'état ne dépend pas de NetCord), `Available`,
  `CreatorId`, `Ordinal`. `type` vaut toujours 2 (`StickerWire`).
- **`_emojis`** et **`_stickers`** (clé : l'ID) ; `GuildEntity.EmojiIds`, `GuildEntity.StickerIds` et
  `ApplicationEntity.EmojiIds`, par ordre de création : c'est l'ordre de toute liste.
- **Aucune image** : ni octets ni hash dans l'état. Ce que l'image décide (`Animated`, `Format`) est passé dans
  l'entrée.
- **Snapshots** : `EmojiSnapshot` et `StickerSnapshot` portent le créateur **détaché** (`UserSnapshot`) : un
  fait doit suffire au dispatch. `CreatorHidden` n'est vrai que sur le snapshot qu'une lecture rend à un bot qui
  n'a pas la permission de voir le créateur. `GuildSnapshot.Emojis` et `GuildSnapshot.Stickers` sont remplis par
  `SnapshotOf`, seule projection d'une guilde : les lectures REST, `GuildProjection` (`GUILD_CREATE`,
  `Interaction.Guild`) et `GuildUpdated` (`GUILD_UPDATE`) les rendent sans étape de plus.
- **`ReactionEmoji`** porte `Animated`, hors de l'égalité (« même ID » pour un emoji personnalisé).
- Les IDs passent par `ResolveNewId` et `_assigned`, comme toute entité.
- `EmojiRules` : longueur (2 à 32), jeu de caractères (`A-Z a-z 0-9 _`) d'un nom, partagés par le seed, les
  routes et la lecture de `name:id`, et taille maximale d'une image (256 Kio). `StickerRules` : bornes du nom,
  de la description, des tags, 512 Kio et les quatre formats.

### Opérations

Chacune prend un `StateCaller`, résout l'accès, vérifie tout avant d'écrire, puis, pour une mutation, publie
**un** fait qui porte la liste complète après le commit. « accès » : la guilde, profil `Denied`. Les permissions des
routes de guilde (appelant `Bot`) se jugent sous le même verrou : `CREATE_GUILD_EXPRESSIONS` à la création, après
l'accès ; à la modification et à la suppression, après l'emoji ou le sticker, selon son créateur
(`ExpressionPermissionFor` : l'une des deux permissions d'expressions s'il est le bot, `MANAGE_GUILD_EXPRESSIONS`
sinon) ; les lectures ne refusent rien et marquent `CreatorHidden` sur les snapshots (tableau par route :
[`rest-validation.md`](rest-validation.md), « Permissions »).

| Opération | Ordre des contrôles | Fait |
| --- | --- | --- |
| `CreateGuildEmoji(caller, input)` | accès ; créateur inconnu (`UnknownUser`) ; rôles (`ResolveEmojiRolesUnderLock` : un ID qui n'est pas un rôle de la guilde est **ignoré** pour `Bot`, `UnknownRole` pour le seed) ; **`Bot` seulement** : 50 statiques (`MaxGuildEmojis`) ou 50 animés (`MaxGuildAnimatedEmojis`), comptés à part ; ID ; entité. Créateur par défaut : le propriétaire | `GuildEmojisUpdated` |
| `ListGuildEmojis`, `GetGuildEmoji` | accès ; emoji absent **ou d'un autre propriétaire** : `UnknownEmoji` | — |
| `UpdateGuildEmoji(caller, input)` | accès ; `UnknownEmoji` ; rôles comme à la création. `Name` nul = inchangé ; `RoleIds` est un `Change<…>` : non envoyé = inchangé, `null` ou `[]` = aucun rôle. Les mêmes rôles dans un autre ordre ne changent rien | `GuildEmojisUpdated` si une valeur change |
| `DeleteGuildEmoji` | accès ; `UnknownEmoji`. Les réactions posées restent | `GuildEmojisUpdated` |
| `CreateApplicationEmoji(caller, input)` | application (`UnknownApplication` pour tout ID qui n'est pas celui de l'application du fake) ; créateur inconnu ; 2000 emojis (`MaxApplicationEmojis`, **tout appelant**) ; nom déjà pris (`DuplicateEmojiName`, comparaison ordinale, avec `StateFailure.Name`) ; ID ; entité. Créateur par défaut : le bot | `ApplicationEmojisUpdated` |
| `ListApplicationEmojis`, `GetApplicationEmoji`, `UpdateApplicationEmoji`, `DeleteApplicationEmoji` | application ; `UnknownEmoji` ; nom déjà pris par un autre emoji à la modification | `ApplicationEmojisUpdated` si changement |
| `CreateGuildSticker(caller, input)` | accès ; créateur inconnu ; **`Bot` seulement** : format Lottie (`StickerFormatNotAllowed`), puis 5 stickers (`MaxGuildStickers`), avant l'ID. Créateur par défaut : le propriétaire | `GuildStickersUpdated` |
| `ListGuildStickers`, `GetGuildSticker`, `UpdateGuildSticker`, `DeleteGuildSticker` | accès ; sticker absent ou d'une autre guilde : `UnknownSticker`. `Description` est un `Change<string>` (`null` efface) | `GuildStickersUpdated` si changement |
| `GetSticker(caller, stickerId)` (`GET /stickers/{sticker_id}`) | aucun contrôle d'adhésion ; `UnknownSticker` | — |

- **Faits** : `GuildEmojisUpdated(Number, GuildId, Emojis)`, `GuildStickersUpdated(Number, GuildId, Stickers)`
  et `ApplicationEmojisUpdated(Number, ApplicationId, Emojis)` ; les listes sont des `EquatableArray` de
  snapshots pris au commit. Les deux premiers donnent `GUILD_EMOJIS_UPDATE` et `GUILD_STICKERS_UPDATE`
  ([`gateway.md`](gateway.md)) ; `ApplicationEmojisUpdated` n'a aucun dispatch : il existe parce qu'une mutation effective publie
  un fait, comme `ApplicationCommandCreated`.
- **`StateFailureKind`** : `UnknownEmoji`, `UnknownSticker`, `UnknownApplication`, `MaxGuildEmojis`,
  `MaxGuildAnimatedEmojis`, `MaxApplicationEmojis`, `DuplicateEmojiName`, `MaxGuildStickers`,
  `StickerFormatNotAllowed`. Constantes : `MaxStaticEmojisPerGuild` = 50, `MaxAnimatedEmojisPerGuild` = 50,
  `MaxStickersPerGuild` = 5, `MaxEmojisPerApplication` = 2000.
- **Limites et appelant.** `Fixture` saute les trois limites de guilde et le refus du Lottie ; il ne saute ni
  les 2000 emojis d'application ni l'unicité de leur nom. Un `POST` du bot dans une guilde semée au-delà de la
  limite est refusé : le compte lit l'état, pas ce que le bot a créé.
- **Rôle supprimé** : `DeleteGuildRole` retire le rôle de `RoleIds` de chaque emoji de la guilde, dans son
  commit, sans `GuildEmojisUpdated`.
- **Objet guilde.** `GuildWire` écrit les emojis et stickers du `GuildSnapshot` avec les DTO des routes
  (`EmojiResponse`, `GuildStickerResponse` ; [ADR 0006](../adr/0006-wire-serialization.md)).
- **`user`.** Absent des listes **imbriquées** (`emojis` et `stickers` de `GET /guilds/{guild_id}`, de sa
  preview, du `GUILD_CREATE` et des events) et des réponses de `POST` et `PATCH` d'un emoji ; présent au `GET`
  unitaire et aux listes, et sur toutes les routes de stickers, sauf `CreatorHidden`. Les DTO ont un `user`
  facultatif, omis quand il est nul, et c'est l'appelant d'`EmojiWire` ou de `StickerWire` qui le demande
  (`withUser`).

### Réactions avec un emoji personnalisé

Seul l'ajout cherche l'emoji (`AddReaction`) ; le retrait, les suppressions et la liste ne le font pas.

Permissions de l'appelant `Bot`, jugées avec l'accès et avant le message : `AddReaction`
(`READ_MESSAGE_HISTORY`), `ModerateReactions` (`MANAGE_MESSAGES`) pour `ClearReactions`, `ClearEmojiReactions` et
`RemoveReaction` d'un autre utilisateur que le bot, ou du bot nommé par `{user_id}` (`byUserId`, que seul ce
handler lève).

1. salon, permission et message (`TryGetMessage`), `UnknownUser`, `NotChannelRecipient` ;
2. **une réaction avec cet emoji existe sur le message** : même utilisateur et même type ⇒ rien ; sinon
   l'utilisateur s'ajoute, **sans résoudre l'emoji** ;
3. sinon, pour un emoji personnalisé : absent de `_emojis` ⇒ `UnknownEmoji`, **pour tout appelant** ; pour
   `Bot`, `UnknownEmoji` aussi si l'emoji n'est pas utilisable : il l'est s'il appartient à l'application du
   bot, ou à une guilde dont le bot est membre, que `Available` est vrai **et** que le bot a l'un de ses rôles
   quand `RoleIds` n'est pas vide (`@everyone` compris ; `ADMINISTRATOR` ne les remplace pas, hypothèse) ;
4. pour `Bot` dans un salon de guilde : `ADD_REACTIONS`, puis, pour l'emoji d'une autre guilde,
   `USE_EXTERNAL_EMOJIS` (`MissingPermissions`) ;
5. `MaxReactions` (21ᵉ emoji) ;
6. la réaction est créée avec `new ReactionEmoji(entity.Name, id, entity.Animated)` : le nom du chemin est
   ignoré, et la réaction garde ces valeurs si l'emoji est renommé ou supprimé.

- **REST** : `UnknownEmoji` d'une route de réactions ⇒ 400 `10014`, par `DiscordError.UnknownReactionEmoji()`,
  choisi par `ReactionRoutes.ToError` (`FromStateFailure` rend le 404 `UnknownEmoji()`, celui des ressources
  d'emojis). `MessageReactionEmojiResponse.animated` n'est écrit que s'il est vrai (`ReactionWire`) ;
  `ReactionAdded`, `ReactionRemoved` et `ReactionEmojiCleared` portent l'emoji gardé par la réaction, pas celui
  que nomme l'appelant ; leurs dispatchs écrivent `animated` selon la même règle ([`gateway.md`](gateway.md),
  « Réactions »).
- **Seed** : `SeedGuard.AddReaction` traduit `UnknownEmoji` en `InvalidOperationException` (table des messages de
  « Seed »). Un texte qui n'est pas un emoji reste une `ArgumentException`.
- **Emoji supprimé.** La réaction garde son nom et `animated`, en REST comme dans l'état. `ReactionAdded`
  (quand on rejoint une réaction existante) et `ReactionRemoved` portent `EmojiDeleted`, vrai si l'emoji
  personnalisé n'existe plus au commit : la Gateway écrit alors `name: null` dans `MESSAGE_REACTION_ADD` et
  `_REMOVE`, ce qu'admet `emoji.mdx` (hypothèse, UR-077). `ReactionEmojiCleared` ne le porte pas : son event garde le nom.
- `ReactionEmoji.TryParse` ne juge que la forme.

### Emojis externes dans le texte d'un message

Décision : [amendement 19B de l'ADR 0019](../adr/0019-permissions.md#amendement-19b--use_external_emojis-dans-le-texte-dun-message)
(statut « Proposé »). La règle suit celle des mentions (« Permissions de mention », dans « Messages, pins et réactions ») :
même porteur, mêmes opérations, aucun refus. Elle vaut pour les routes de salon, le premier message d'un post de forum, le
webhook entrant (PAR-PERM-06A) et les écritures d'une interaction (PAR-PERM-06B).

**Règle** (`ReduceExternalEmojis`, `FakeDiscordState.Messages.cs`, sous le verrou ; motif `EmojiRules.TextPattern()`,
`[GeneratedRegex]`, `State/Expressions.cs`) :

- Motif : `<`, `a` facultatif, `:`, un nom (2 à 32 lettres ASCII, chiffres ou `_`), `:`, un ID décimal, `>`. Une
  occurrence dont l'ID ne se lit pas en `ulong` ou n'est pas dans `_emojis` reste telle quelle.
- **Externe** : `EmojiEntity.GuildId` non nul et différent de la guilde du salon ; dans un salon privé (pas de guilde), tout
  emoji de guilde. Un emoji d'application (`ApplicationId`) ne l'est jamais.
- **Remplacement** : `:nom:`, avec le nom **écrit dans le texte** (pas `EmojiEntity.Name`), pour la forme animée aussi. Tout le
  texte est balayé, blocs de code compris.
- **Textes** : ceux de `MentionTextsOf`. Message ordinaire : `content`. Message `IS_COMPONENTS_V2` : le `content` de chaque
  Text Display, à toute profondeur (`MessageComponents.RewriteTextDisplays` rend une copie du tableau de composants,
  écrite par `Utf8JsonWriter`, ou le tableau reçu si rien ne change). Rien d'autre du message n'est lu.
- **Point d'entrée** : première étape d'`ApplyMentions`, quand `MessageWritePermissions.ExternalEmojis` est faux, donc
  avant que les mentions ne soient lues et avant tout fait publié (les deux balisages ne se recouvrent pas). Toute écriture
  du texte passe par là, directement à la création (`BuildMessageUnderLock`, que `CreateMessage` et `CreatePost` partagent,
  la permission lue dans `permissionChannel` : le salon, ou le forum pour le premier message d'un post ;
  `BuildWebhookMessageUnderLock` ; les messages d'interaction) ou par `RebuildEditedMentions` à l'édition. Les bornes de
  longueur et le contrôle de vide sont jugés sur le texte **envoyé** ; la réduction raccourcit toujours et ne vide jamais.
- **Édition** : la condition est celle des mentions, avec une différence : le texte n'est rejugé que si l'édition l'envoie
  (`content`, ou `components` d'un message V2 après elle). Le `content` vide envoyé seul à un message V2 relit les mentions
  des composants gardés sans les réduire (`RebuildEditedMentions` passe alors `ExternalEmojis: true`). Un texte gardé n'est
  jamais relu quand une permission change.
- **Seed** : `Fixture` est exempté par les routes de salon. `EditMessageContent` (tests de l'état seulement) ne passe pas
  par `ApplyMentions` et ne réduit rien.

| Opération qui écrit | Porteur | Tâche |
| --- | --- | --- |
| route de salon : `CreateMessage` (envoi, réponse, contenu propre d'un forward), `EditMessage` | appelant `Bot` : valeur **calculée** du salon, relue à chaque appel ; `Fixture` et salon privé exemptés | 06A |
| création d'un post de forum : `CreatePost` (premier message, `BuildMessageUnderLock`) | appelant `Bot` : valeur **calculée** du forum (`permissionChannel`) ; `Fixture` exempté | 06A |
| jeton d'un webhook entrant : `ExecuteWebhook`, `EditWebhookMessage` | `WebhookPermissionsUnderLock(webhook, channel)` : le créateur s'il est un bot (aucune permission s'il n'est plus membre) ; créateur non bot exempté | 06A |
| interaction : callback 4, callback 7, followup, éditions par son jeton | `InteractionWritePermissions(interaction)` (`FakeDiscordState.Interactions.cs`) : bit `USE_EXTERNAL_EMOJIS` d'`InteractionSnapshot.AppPermissions`, telle que gardée, salon privé compris | 06B |

- `app_permissions` ([`interactions.md`](interactions.md), « Permissions d'écriture ») : `BotDmPermissions` et
  `ResponsePermissions` ont le bit, `PrivateChannelPermissions` ne l'a pas. Une réponse d'interaction dans un group DM ou un DM
  entre utilisateurs voit donc un emoji de guilde réduit ; dans le DM du bot, il est gardé.
- Le snapshot d'un forward copie le texte source sans le rejuger. Un doublon de nonce rend l'ancien message, sans rien réécrire.
- Journal : `Recorded.Requests` garde le corps **envoyé** ; le corps de la réponse montre le texte réduit.
- **Non jugés**, laissés tels quels : ID inconnu du fake ; emoji que le bot ne peut pas utiliser alors qu'il a la permission
  (guilde sans lui, `Available` faux, `RoleIds`), au contraire d'une réaction ; embeds ; `emoji` d'un bouton, d'une option de
  menu, d'un sondage. Écarts connus, à noter dans les lignes de parité.

**Tests.** `Rest/Messages/ExternalEmojiPermissionTests` couvre les routes, le post de forum, le webhook entrant, le seed
et le DM. `Interactions/ExternalEmojiWriteTests` couvre les écritures d'une interaction : callbacks 4, 5 complété et 7,
followup, éditions par jeton, éphémères, Text Display, fil, les quatre salons privés, application sans utilisateur bot
(`@everyone`), installation utilisateur (l'invocateur), permission changée après la création, dispatch.

| | Règle retenue | Statut |
| --- | --- | --- |
| HE1 | sans la permission, le message part et l'emoji externe devient `:nom:` ; ni refus ni emoji gardé | hypothèse (docs muettes ; rapports de tiers) |
| HE2 | le nom rendu est celui du texte ; blocs de code compris | hypothèse |
| HE3 | porteur des mentions : bot, bot créateur du webhook, `app_permissions` | la permission est documentée pour ces deux derniers (`change-log.mdx`, 2022-06-29) ; son effet est supposé |
| HE4 | salon privé : exempté par une route de salon ; par une interaction, `app_permissions` décide | valeurs d'`app_permissions` documentées ; effet supposé |
| HE5 | emoji inconnu ou inutilisable, embeds, `emoji` des composants et d'un sondage : non jugés | écart assumé, à sonder |
| HE6 | un texte gardé n'est pas rejugé ; une édition ne rejuge que le texte qu'elle envoie | hypothèse |

Test manuel : UR-230 ([`user-review.md`](../user-review.md)).

### Seed des emojis et stickers

| Méthode | Opération | Faits | Refus propres |
| --- | --- | --- | --- |
| `SeededGuild.Emoji(name, id, options)` | `CreateGuildEmoji` | `GuildEmojisUpdated` | `ArgumentOutOfRangeException` : nom hors 2-32, `id` nul ; `ArgumentException` : caractère hors `A-Z a-z 0-9 _` (hypothèse, UR-078) ; `InvalidOperationException` : guilde disparue, rôle ou créateur inconnu, ID attribué |
| `DiscordSeed.ApplicationEmoji(name, id, options)` | `CreateApplicationEmoji` | `ApplicationEmojisUpdated` | les mêmes sur le nom et l'ID ; `ArgumentException` : `Roles` non vide ou `Available` faux ; `InvalidOperationException` : nom déjà pris, 2000 emojis, créateur inconnu, ID attribué |
| `SeededGuild.Sticker(name, id, options)` | `CreateGuildSticker` | `GuildStickersUpdated` | `ArgumentNullException` : `Description` nulle ; `ArgumentOutOfRangeException` : `id` nul, nom hors 2-30, description ni vide ni 2-100, `Tags` hors 1-200 (longueurs en points de code), format hors de l'énumération ; `InvalidOperationException` : guilde disparue, créateur inconnu, ID attribué |

Créateur par défaut : le propriétaire pour une guilde, le bot pour l'application ; `Tags` nul = le nom du
sticker. Les messages d'exception sont dans la table de `SeedGuard` (« Seed »).

### Hypothèses

Les lignes de parité concernées restent 🟡 « à confirmer » tant que le point n'est pas tranché.

| Règle | Statut | Point |
| --- | --- | --- |
| emoji personnalisé inconnu au `PUT` d'une réaction ⇒ 400 `10014` | observé | UR-014 § 3 ; UR-070, UR-072 |
| nom de `name:id` ignoré ; la réaction porte le nom réel | hypothèse | UR-077 |
| emoji d'une guilde sans le bot, ou `available: false` ⇒ `10014` ; emoji de l'application accepté | hypothèse | UR-077 ; MP-UR014B |
| réaction existante rejointe sans résoudre l'emoji ; nom et `animated` figés à la création de la réaction | hypothèse | UR-077 |
| `animated` écrit seulement s'il est vrai dans les réactions d'un message et les events `MESSAGE_REACTION_*` | hypothèse ; présence pour un emoji animé documentée pour les events (`emoji.mdx`, « Custom Emoji Examples ») | UR-077 |
| `GET …/reactions/{emoji_name}` d'un `name:id` inconnu ⇒ `[]` ; `DELETE` ⇒ 204 (comme une réaction absente) | hypothèse (observé pour un emoji Unicode inutilisé seulement, UR-014 § 1 et § 2) | UR-077 ; MP-UR014B |
| à l'ajout, `10014` (emoji inconnu ou inutilisable) est rendu avant `30010` (21ᵉ emoji) | hypothèse | UR-077 |
| nom d'emoji : 2 à 32 caractères (spec), parmi `A-Z a-z 0-9 _` ; un autre caractère ⇒ 400 `50035` `name` `STRING_TYPE_REGEX` | refus de `-` et `é` observé ; jeu de caractères exact : hypothèse | UR-078 |
| listes d'emojis et de stickers par ordre de création ; doublons de nom permis en guilde | observé pour les emojis ; hypothèse pour les stickers | UR-078, UR-080 |
| `30008`, `30018`, `30039` en 400, messages « Maximum number of emojis reached (50) » (« (2000) » pour l'application), « Maximum number of animated emojis reached (50) », « Maximum number of stickers reached (5) » ; 50, 50 et 5 sans boost | hypothèse (codes documentés, statut et nombres non) | UR-078, UR-079, UR-080 |
| rôle inconnu dans `roles` ignoré (observé au `POST`, extrapolé au `PATCH`) ; rôle supprimé retiré des emojis sans `GUILD_EMOJIS_UPDATE` | observé ; le retrait est une hypothèse | UR-078, UR-081 |
| image de plus de 256 Kio ⇒ 400 `50035` `image` `BINARY_TYPE_MAX_SIZE` ; WebP animé et GIF animés, APNG et AVIF tenus pour statiques | limite : hypothèse ; WebP animé observé | UR-078 |
| nom d'emoji d'application déjà pris (sensible à la casse) ⇒ `APPLICATION_EMOJI_NAME_ALREADY_TAKEN` ; `user` = le bot, absent du `POST` ; application inconnue ⇒ 404 `10002`, d'un autre bot ⇒ 403 `20012` | observé ; `20012` n'est pas atteignable (une seule application), `10002` extrapolé hors de la liste | UR-079 |
| description de sticker `""` rendue `""` ; format lu dans le fichier ; Lottie sans `VERIFIED` ni `PARTNERED` ⇒ 400 `50046` ; `GET /stickers/{sticker_id}` rend un sticker de guilde sans adhésion | hypothèse ; `10060` « Unknown sticker » observé | UR-080 |
| les deux events portent la liste complète, sans `user` dans leurs emojis ; un event par création, modification, suppression | liste complète documentée ; le reste hypothèse | UR-081 |
| `user` absent des `emojis` et `stickers` imbriqués ; présent sur les routes de stickers, `POST` et `PATCH` compris ; absent du `PATCH` d'un emoji d'application | hypothèse (observé pour les routes d'emojis de guilde et le `POST` d'application) | UR-078, UR-080, UR-081 |
| décisions d'API du seed : IDs plutôt que poignées, limites de palier non appliquées au seed, créateur par défaut | décision validée (2026-12-10) | UR-082 |

## Commandes d'application

Fichiers : `State/ApplicationCommands.cs` (types, faits), `State/CommandRules.cs`, `State/EquatableArray.cs`,
`FakeDiscordState.Commands.cs`. Routes et validation : `Rest/Routes/Commands/` ; les liens avec les
interactions (`data.id`) sont dans [`interactions.md`](interactions.md).

Un registre unique par fake : une portée **globale** et une portée par guilde, pour la seule application du
fake (celle du bot). Un nom est unique par (type, portée). Discord n'envoie aucun event Gateway pour une
commande ; les faits `ApplicationCommandCreated`, `ApplicationCommandUpdated`, `ApplicationCommandDeleted` et
`CommandPermissionsUpdated` existent parce qu'une mutation effective publie au moins un fait.

- **Une opération par portée optionnelle.** Chaque opération prend `ulong? guildId` (`null` = globale) et passe
  par **un seul** contrôle, `CheckCommandScope(caller, applicationId, guildId)` : l'application de la route
  doit être celle du bot (`MissingAccess`, `50001`), puis, pour une guilde, `GuildAccess` (profil `Installation` :
  l'application doit y être installée, avec ou sans le bot).
  Les routes globales et de guilde partagent leurs handlers et leurs validateurs. Une commande d'une autre
  portée est `UnknownApplicationCommand` (`10063`). Ces routes n'ont pas de portée de pipeline : la forme est
  jugée avant l'accès (E5 de [`rest-validation.md`](rest-validation.md)).
- **Valeurs détachées à égalité structurelle.** Le validateur lit tout le JSON une fois dans des `record`
  immuables (`CommandDefinition`, `CommandOptionValue`, `CommandChoiceValue`, `LocalizedText`). Leurs collections
  sont des `EquatableArray<T>` (égalité élément par élément, dans l'ordre) et **jamais** un `ImmutableArray`
  nu, dont l'égalité est par référence : c'est ce qui permet à `existing.Definition != incoming` de dire « rien
  n'a changé ». Un `POST`, un `PUT` ou un `PATCH` identique à l'existant ne change ni `version` ni état et ne
  publie rien. L'égalité vaut **à ordre égal** (`options` et `choices` ordonnés ; localisations triées par
  locale à la lecture, donc indépendantes de l'ordre écrit) : un `PUT` qui ne fait que réordonner publie un
  `ApplicationCommandUpdated` par commande dont le **rang** change, sans nouvelle `version`.
- **Upsert (`UpsertApplicationCommand`).** Commande de même (type, nom) : elle garde son `id`, reçoit une
  `version` neuve seulement si la définition change (et publie alors `ApplicationCommandUpdated`), sinon rien ;
  le résultat dit si elle est neuve (la route répond 201 si créée, 200 sinon). Une commande neuve : limite du
  type (`CommandType.LimitOf` : 100 slash, 15 utilisateur, 15 message, 1 point d'entrée global, 0 en guilde ;
  `MaxApplicationCommands`) puis limite quotidienne (`MaxDailyApplicationCommandCreates`), **avant** d'allouer
  un ID ; `id` et `version` sont deux IDs alloués.
- **Remplacement en bloc (`OverwriteApplicationCommands`).** Il **planifie** d'abord (quelle commande chaque
  entrée remplace, quels IDs allouer, limites par type), puis écrit : un refus, ou une faute du générateur,
  ne laisse rien. Une entrée désigne sa cible par `id`, puis par (type, nom), **en deux passes** : la première
  associe seulement les entrées dont l'`id` désigne une commande de la même portée et du **même type** (un
  `id` d'un autre type n'associe rien), la seconde cherche les commandes que personne n'a réclamées par type
  et nom ; le résultat ne dépend donc pas de l'ordre des entrées. Une commande qu'aucune entrée ne nomme est
  supprimée ; les ordinaux sont réaffectés dans l'ordre reçu, qui devient l'ordre des lectures suivantes. La
  liste rendue suit l'ordre reçu.
- **Permissions.** Supprimer ou renommer une commande supprime ses overwrites de permissions
  (`DropPermissionsOfRenamed`, `RemoveCommandUnderLock`). `SetCommandPermissions` n'est atteignable que par le
  seed (`SeededGuild.SetCommandPermissions`, appelant `StateCaller.Fixture`, voir « Permissions de commande
  posées par le seed ») : la route `PUT …/permissions` exige un jeton Bearer (voir « Une route sans chemin de
  succès » ci-dessous).
- **Ce qui dépend du type est jugé par l'état.** `PATCH` ne connaît pas le type de la commande à l'étape
  structurelle : le validateur ne vérifie que les bornes de la spec, et `UpdateApplicationCommand` rend
  `InvalidCommandName` (motif du type, `CommandRules.IsValidCommandName`), `DuplicateCommandName`,
  `InvalidCommandDescription` (1 à 100 pour un type qui en a une : `CommandRules.HasDescription`) — **un seul
  refus**, dans cet ordre, après `Intercept`. Les champs sans objet pour le type (description d'un menu
  contextuel, options hors slash, `handler` hors point d'entrée) sont validés puis **ignorés**.
- **Taille d'une définition (8000 caractères).** `CommandRules.SizeOf` (`MaxSize` = 8000) est **la seule
  fonction** qui compte, appelée par deux étages : le validateur pour `POST` et `PUT`
  (`DiscordError.AddCommandTooLarge(errors, path)`) et l'état pour `PATCH`, sur la définition **résultante**
  (`CommandTooLarge`, avant d'allouer la `version`). Elle compte, en points de code, le nom, la description,
  puis chaque option (récursivement, sous-commandes et groupes compris) avec ses choix ; le `value` d'un choix
  ne compte que s'il est une **chaîne** (hypothèse). Avec des localisations, **seule la plus longue** de chaque
  champ compte, valeur par défaut comprise : une localisation ne compte donc que si elle dépasse le texte par
  défaut.
- **Limite quotidienne par portée.** `CommandRules.MaxDailyCreates` = 200 créations par portée et par fenêtre
  glissante `CommandCreateWindow` (24 h), mémorisées par `RecordCommandCreate` dans `_commandCreates` (clé `0`
  pour la portée globale). `RecentCommandCreates(guildId, now)` retire les instants échus (borne **incluse** :
  un instant vieux d'exactement 24 h ne compte plus). **On ne compte que les créations** : supprimer une
  commande n'en rend aucune, une modification ou une commande inchangée n'en prend aucune. Le contrôle se fait
  **avant** d'allouer un ID, et un `PUT` dont les créations dépasseraient la limite est refusé en entier.
- **Une route sans chemin de succès.** `PUT …/permissions` exige un jeton Bearer, que le fake n'a pas : le handler
  répond `BotsCannotUseThisEndpoint` (403 `20001`) ; un test arrange l'état par `guild.SetCommandPermissions`
  (`StateCaller.Fixture`). De même pour `PUT …/recipients/{user_id}` d'un group DM : l'opération d'état ne fait que
  les contrôles (`CheckGroupDmRecipientAdd`) et le handler répond `InvalidOAuth2AccessToken` (`50025`).

Hypothèses (codes de champ, statuts de `30032`/`30034`, fenêtre glissante, comptage d'un `value` numérique) :
UR-048 et UR-051.

### Permissions de commande posées par le seed

Décision : [amendement 04J de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04j--permissions-de-commande-posées-par-le-seed)
(statut « Accepté », forme de l'API validée : UR-116). Livré par M2-07D : le seed pose les overwrites
que le bot ne peut pas poser par REST, et l'opération d'état contrôle leurs cibles pour tout appelant.

**Surface publique** (`Seed/SeededGuild.cs`) :
`public void SetCommandPermissions(ulong commandId, IEnumerable<ApplicationCommandGuildPermissionProperties> permissions)`,
avec sa XML doc (`permissions`, `ArgumentNullException`, `ObjectDisposedException`, « Nothing is written » sur un
refus). Les deux types viennent de
NetCord (`NetCord.Rest.ApplicationCommandGuildPermissionProperties`, `NetCord.ApplicationCommandGuildPermissionType`) :
le seed ne lit que leurs propriétés `Id`, `Type` et `Permission`, sans sérialisation ni DTO de plus.

**`SeedGuard.SetCommandPermissions(fake, guildId, commandId, permissions)`**, un seul refus rendu, dans cet ordre :

1. `ArgumentNullException.ThrowIfNull(permissions)`.
2. L'énumérable est parcouru **une fois** et converti en `ImmutableArray<CommandPermissionEntry>`
   (`new(p.Id, (int)p.Type, p.Permission)`), sans rien lire de l'état. Refus, dès l'élément fautif, dans l'ordre :
   élément `null` ; `Type` autre que `Role`, `User`, `Channel` (comparaison aux trois valeurs, sans `Enum.IsDefined`) ;
   couple (`Type`, `Id`) déjà vu (un `HashSet`) ; 101ᵉ élément (`FakeDiscordState.MaxCommandPermissions`), sans
   énumérer la suite.
3. `fake.ThrowIfDisposed()`.
4. `fake.State.SetCommandPermissions(StateCaller.Fixture, fake.ApplicationId, guildId, commandId, entries)` ; un refus
   devient une `InvalidOperationException` (tableau ci-dessous), par un `switch` sur `Failure.Kind` avant `Unwrap`,
   comme `BanUser`.

L'unicité porte sur le **couple** (type, ID), pas sur l'ID : avec l'horloge figée les IDs se suivent, et l'utilisateur
créé juste avant une guilde a l'ID `guildId - 1`, qui est aussi la constante « tous les salons ». Les deux overwrites
sont alors légitimes dans une même liste (`ApplicationCommandGuildPermissions.Permissions` de NetCord, un dictionnaire
par ID, lèverait à la lecture : limite de NetCord, pas du fake).

| Refus | Exception | Message |
| --- | --- | --- |
| élément `null` | `ArgumentException` (`permissions`) | « The permission overwrites of a command cannot contain null. » |
| type hors des trois valeurs | `ArgumentException` (`permissions`) | « Permission overwrite {id} has the undefined type {type}: use Role, User or Channel. » |
| couple (type, ID) en double | `ArgumentException` (`permissions`) | « Permission overwrite {type} {id} is given twice: a command has one overwrite per role, user or channel. » |
| plus de 100 | `ArgumentException` (`permissions`) | « A command has at most 100 permission overwrites. » (le texte de l'état) |
| guilde disparue (`UnknownGuild`) | `InvalidOperationException` | description générique de `Unwrap` |
| commande (`UnknownApplicationCommand`) | `InvalidOperationException` | « Command {commandId} is neither a command of guild {guildId}, nor a global command, nor the application ID ({applicationId}). » |
| rôle (`UnknownRole`) | `InvalidOperationException` | « Role {id} is not a role of guild {guildId}: a role overwrite names one of its roles, or {guildId} for @everyone. » |
| utilisateur (`UnknownUser`) | `InvalidOperationException` | description générique de `Unwrap` (« User {id} does not exist in this fake. ») |
| salon (`UnknownChannel`) | `InvalidOperationException` | « Channel {id} is not a channel of guild {guildId}: a channel overwrite names one of its channels, or {guildId - 1} for all channels. » |

**État** (`FakeDiscordState.Commands.cs`, `SetCommandPermissions`) : après `ResolvePermissionTarget`, sous le verrou et
avant toute écriture, `CheckPermissionEntriesUnderLock` contrôle les cibles, pour tout appelant, et rend le **premier**
refus dans l'ordre de la liste. Aucun `StateFailureKind`, aucun fait de plus ; `ResourceId` est l'ID de la cible.

```csharp
// Null when every overwrite names something of the guild; else UnknownRole, UnknownUser, UnknownChannel or
// CannotExecuteOnChannelType (a thread), with the ID of the first one that does not.
private StateFailure? CheckPermissionEntriesUnderLock(ulong guildId, ImmutableArray<CommandPermissionEntry> permissions);
```

| `Type` | Accepté | Sinon |
| --- | --- | --- |
| 1, rôle | un rôle de `_roles` dont `GuildId` est la guilde ; `guildId` est donc `@everyone`, sans cas particulier | `UnknownRole` |
| 2, utilisateur | un utilisateur de `_users`, membre ou non, bot compris | `UnknownUser` |
| 3, salon | `guildId - 1` (« tous les salons », **avant** toute recherche : la constante l'emporte sur un salon qui aurait cet ID) ; sinon un salon de `_channels` dont `GuildId` est la guilde, de tout type, catégorie comprise, **sauf un fil** | `UnknownChannel` ; un fil : `CannotExecuteOnChannelType` |

Un fil suit les overwrites de commande de son salon parent (`application-commands.mdx`, « Permissions ») et n'en a pas
à lui : une entrée qui le nomme ne serait jamais lue, elle est donc refusée (**hypothèse**). Le message du seed :
« Channel {id} is a thread: a channel overwrite of command permissions names a channel, and applies to its threads.
Name its parent channel {parentId}. »

Le reste de l'opération : la commande visée est une commande de la guilde, une commande globale ou
l'ID de l'application (`ResolvePermissionTarget`) ; avec `Fixture`, `CheckCommandScope` accepte une guilde sans le bot ;
une liste égale à l'existante, **dans le même ordre**, ne publie rien, toute autre publie un
`CommandPermissionsUpdated` (une liste vidée aussi, avec `Permissions` vide) ; aucun ID n'est alloué. La garde des
100 overwrites de l'état reste, pour ses appelants internes.

`Rest/Routes/Commands/` n'est pas touché (les deux `GET` lisent ces valeurs, le `PUT` reste 403 `20001`), ni
`Gateway/Dispatch/CommandDispatches.cs` (le fait est rendu sans intent, filtré par l'adhésion et le shard : dans une
guilde sans le bot, rien n'est dispatché).

**Ce que l'état ne fait pas** : retirer un overwrite quand son rôle ou son salon est supprimé, ou quand son utilisateur
quitte la guilde (non documenté ; l'overwrite reste et se relit par `GET`) ; retirer les permissions quand
l'installation de l'application finit au départ du bot (elles restent au registre et se relisent à l'installation
suivante : « Application installée sans utilisateur bot »). Leur effet sur l'invocateur d'une commande est décrit dans
[`interactions.md`](interactions.md), « Visibilité pour l'invocateur » (un overwrite dont la cible n'existe plus est sans effet).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (`SetCommandPermissions` sur `SeededGuild`, type de NetCord, cibles contrôlées, guilde sans le bot acceptée) | décision validée | UR-116 |
| un overwrite survit à la suppression de sa cible ; `APPLICATION_COMMAND_PERMISSIONS_UPDATE` porte la liste entière, vide quand tout est retiré | hypothèse | UR-117 |

**Tests** (`Facade/SeedCommandPermissionsTests`, sauf mention) : relecture par `GetApplicationCommandGuildPermissionsAsync`
(ordre de la réponse JSON brute, `Recorded.Requests` et générateur d'IDs inchangés), constantes `guild.Id` et
`guild.Id - 1`, commande globale et ID de l'application, remplacement, liste vide, liste identique (aucun fait) et
réordonnée (un fait), chaque refus du tableau (rien n'est écrit, aucun fait), même ID sous deux types, 100 acceptés et
101 refusés sans énumérer la suite, détachement, énumérable parcouru une fois, fake fermé, guilde `withBot: false`
(acceptée, `GET` ⇒ `50001`, puis lisible après `guild.Member(discord.ApplicationId)`), et le dispatch
`APPLICATION_COMMAND_PERMISSIONS_UPDATE` reçu par un vrai `GatewayClient` (aucun dans une guilde sans le bot).
`Rest/Commands/CommandPermissionsRouteTests` : suppression et renommage de la commande effacent des permissions posées par
le seed ; ses tests des faits et de la garde des 100 gardent l'appel d'état. `Conformance/Rest/CommandsConformanceTests`
prépare ses lectures par le seed. `Gateway/GuildDispatchTests` (dispatch sans intent) et `Gateway/GatewayPumpTests`
(numérotation de la pompe) posent aussi leurs permissions par `guild.SetCommandPermissions`.

## Seed

Types publics : `DiscordSeed` (`FakeDiscord.Seed`), `SeededGuild`, `SeededCategory`, `SeededTextChannel`
(texte et annonces), `SeededVoiceChannel` (voix et stage), `SeededForumChannel` (forum et media), `SeededDMChannel`,
`SeededChannelOptions`, `SeededMessageOptions`, `SeededMemberOptions`, `SeededRoleOptions`,
`SeededVoiceStateOptions`, `SeededPresenceOptions`, `SeededActivity`, `SeededInviteOptions`, `GuildFeatures`.
Décisions : ADR 0004
et ses amendements, ADR 0013, 0014 et 0018.

- Une poignée garde le fake et un ID (et, pour `SeededGuild`, l'ID du propriétaire, fixé à la création : le
  fake n'a aucun transfert), jamais une ligne d'état. Les IDs des poignées restent lisibles après la fermeture
  du fake.
- Chaque méthode : arguments (`ArgumentNullException`, `ValidateId` ⇒ `ArgumentOutOfRangeException` pour un ID
  nul), puis `FakeDiscord.ThrowIfDisposed`, puis l'opération d'état avec `StateCaller.Fixture`. Un refus d'état
  devient une `InvalidOperationException` décrite par `SeedGuard.Unwrap` ; les valeurs d'état sans description
  propre reprennent `StateFailure.ToString()`. Le seed n'écrit pas dans `Recorded.Requests` et n'est pas une
  preuve de parité d'une route.
- Un salon, un utilisateur, un message supprimés : la poignée désigne alors une ressource absente et
  l'opération lève `InvalidOperationException` (« does not exist in this fake »).

| Méthode | Opération d'état | Faits publiés | Refus propres |
| --- | --- | --- | --- |
| `DiscordSeed.Guild(name, id, withBot, ownerId, features)` | `CreateGuild` | `UserCreated` (propriétaire synthétique), `GuildCreated` | `ArgumentException` : le bot propriétaire sans `withBot`, nom de fonctionnalité mal formé ; `InvalidOperationException` : propriétaire inconnu, ID déjà attribué |
| `SeededGuild.SetFeatures(features)` | `SetGuildFeatures` | `GuildUpdated` si l'ensemble change | « Fonctionnalités de la guilde » ; guilde disparue |
| `DiscordSeed.User(username, id)` | `CreateUser` | `UserCreated` | ID déjà attribué |
| `DiscordSeed.SetPresence(userId, status, options)` | `SetPresence` | `PresenceUpdated` par guilde de l'utilisateur | « Présence d'un tiers par le seed » |
| `DiscordSeed.SetAcceptsDirectMessages(userId, accepts)` | `SetAcceptsDirectMessages` | aucun | « DM refusés par un utilisateur » |
| `DiscordSeed.DMChannel(userId, id)` | `GetOrCreateDmChannel` | `ChannelCreated` au premier appel | `ArgumentException` : le bot ; `InvalidOperationException` : utilisateur inconnu, ID attribué, `id` différent de celui du DM déjà ouvert |
| `DiscordSeed.DMChannelBetween(userId, otherUserId, id)` | `GetOrCreateUserDmChannel` | `ChannelCreated` au premier appel (hors file Gateway) | `ArgumentException` : même utilisateur, le bot ; `InvalidOperationException` : utilisateur inconnu, ID attribué, `id` différent de celui du DM déjà ouvert |
| `DiscordSeed.GroupDMChannel(recipients, name, id, withBot)` | `CreateGroupDmChannel` | `ChannelCreated` (hors file Gateway sans le bot) | voir « Salons privés » ; le seed contrôle ses arguments sous leur nom avant l'état. Sans le bot : bornes et propriétaire propres, jamais refusé pour le nombre de groupes |
| `SeededGuild.Category`, `TextChannel`, `AnnouncementChannel`, `VoiceChannel`, `StageChannel`, `ForumChannel`, `MediaChannel` | `CreateGuildChannel` | `ChannelCreated` | voir « Seed des salons » |
| `SeededGuild.Role(name, id, options)` | `CreateRole` | `RoleCreated` | guilde disparue, 250 rôles, ID attribué (« Permissions d'un rôle par le seed ») |
| `SeededGuild.SetRolePermissions(roleId, permissions)` | `UpdateGuildRole` | `RoleUpdated` si les bits changent | guilde disparue, rôle inconnu ou d'une autre guilde |
| `SeededGuild.Member(username, id, options)` | `CreateUserAndMember` | `UserCreated`, `InviteDeleted` si l'invitation est épuisée, `MemberAdded` | `ArgumentException` / `ArgumentOutOfRangeException` : options (« Rôles, pseudo et timeout d'un membre », `InviteCode` vide) ; guilde disparue, rôle inconnu, administrateur en timeout, invitation qui n'est pas vivante, ID attribué ; rien n'est créé |
| `SeededGuild.Member(userId, options)` | `AddMember` | `InviteDeleted` si l'invitation est épuisée, `MemberAdded` (+ `BotJoinedGuild` pour le bot) | les mêmes arguments, `InviteCode` pour le bot ; utilisateur ou rôle inconnu, déjà membre (le bot d'une guilde créée avec lui, le propriétaire), banni, administrateur en timeout, invitation qui n'est pas vivante |
| `Invite(inviterId, options)` (salons texte, annonces, voix, stage, forum, media) | `CreateChannelInvite` | `InviteCreated` | voir « Invitations par le seed » |
| `SeededGuild.DeleteInvite(code)` | `DeleteInvite` | `InviteDeleted` | code qui n'est pas une invitation vivante de la guilde |
| `SeededGuild.Ban(userId, reason, moderatorId)` | `BanGuildUser`, sans purge | `MemberRemoved` si membre, puis `BanAdded` (`BanUpdated` si la raison change), puis `AuditLogEntryCreated` pour un nouveau ban avec modérateur | `ArgumentException` : le bot (le seed ne lève pas de ban), raison de plus de 512 caractères ; `InvalidOperationException` : guilde ou utilisateur inconnu, propriétaire, modérateur non membre |
| `SeededGuild.RemoveMember(userId, moderatorId, reason)` | `RemoveGuildMember` | `MemberRemoved`, puis `AuditLogEntryCreated` avec un modérateur autre que le membre | `ArgumentException` : raison de plus de 512 caractères, ou sans modérateur ; guilde ou utilisateur inconnu, non membre (jamais entré, déjà retiré, banni), propriétaire (bot compris), modérateur non membre |
| `SeededGuild.SetMemberRoles(userId, roleIds, moderatorId, reason)` | `UpdateGuildMember` | `MemberUpdated` si l'ensemble change, puis `AuditLogEntryCreated` avec un modérateur | `ArgumentException` : `@everyone`, raison trop longue ou sans modérateur ; guilde, utilisateur ou rôle inconnu, non-membre, modérateur non membre |
| `SeededGuild.SetMemberNickname(userId, nickname, moderatorId, reason)` | `UpdateGuildMember` | `MemberUpdated` si le pseudo change, puis `AuditLogEntryCreated` avec un modérateur | `ArgumentOutOfRangeException` : plus de 32 caractères ; raison comme ci-dessus ; guilde ou utilisateur inconnu, non-membre, modérateur non membre |
| `SeededGuild.SetMemberTimeout(userId, duration, moderatorId, reason)` | `UpdateGuildMember` | `MemberUpdated` si l'instant change, puis `AuditLogEntryCreated` avec un modérateur | `ArgumentOutOfRangeException` : durée hors de ]0, 28 jours] ; raison comme ci-dessus ; guilde ou utilisateur inconnu, non-membre, propriétaire, administrateur, modérateur non membre |
| `SeededVoiceChannel.Join(userId, options)` | `JoinVoiceChannel` | `VoiceStateUpdated` si le salon ou les réglages changent | `ArgumentException` : options pour le bot ; salon ou utilisateur inconnu, non-membre, bot hors vocal (« Tiers en vocal par le seed ») |
| `SeededVoiceChannel.Leave(userId)` | `LeaveVoiceChannel` | `VoiceStateUpdated`, salon nul | salon ou utilisateur inconnu, non-membre, membre absent de ce salon |
| `SeededGuild.SetMemberMute(userId, mute, moderatorId, reason)`, `SetMemberDeaf(userId, deaf, moderatorId, reason)` | `UpdateGuildMember` | `MemberUpdated` puis `VoiceStateUpdated` si la valeur change, puis `AuditLogEntryCreated` avec un modérateur | raison trop longue ou sans modérateur ; guilde ou utilisateur inconnu, non-membre, membre hors vocal, modérateur non membre |
| `SeededGuild.InstallApplication()` | `InstallApplication` | `ApplicationInstalled` si l'application n'était pas installée | guilde disparue |
| `SeededGuild.SetCommandPermissions(commandId, permissions)` | `SetCommandPermissions` | `CommandPermissionsUpdated` si la liste change | voir « Permissions de commande posées par le seed » : `ArgumentException` (null, type indéfini, doublon, plus de 100) avant l'état ; `InvalidOperationException` : guilde, commande, rôle, utilisateur ou salon inconnu |
| `Message(content, authorId, id, options)` (trois poignées de messages) | `CreateMessage` | `MessageCreated` (+ `ChannelPinsUpdated` si `Pinned`) | `ArgumentException` : composants refusés, auteur autre que le bot avec composants (« Composants d'un message seedé »), plus de trois stickers ou `ComponentsV2` avec des stickers ; `ArgumentOutOfRangeException` : `ReplyTo` nul (0) ; `InvalidOperationException` : salon ou auteur inconnu, cible d'une réponse hors du salon, sticker que l'auteur ne peut pas envoyer là (« Stickers d'un message seedé »), ID attribué, 250 pins, participant d'un salon privé |
| `Reaction(messageId, emoji, userId, burst)` | `AddReaction` | `ReactionAdded` | `ArgumentException` : emoji ni unicode ni `name:id` ; message ou utilisateur inconnu, emoji personnalisé d'une nouvelle réaction inconnu, 20 emojis |
| `SeededGuild.Emoji`, `DiscordSeed.ApplicationEmoji` | `CreateGuildEmoji`, `CreateApplicationEmoji` | `GuildEmojisUpdated`, `ApplicationEmojisUpdated` | voir « Seed des emojis et stickers » |
| `SeededGuild.Sticker` | `CreateGuildSticker` | `GuildStickersUpdated` | voir « Seed des emojis et stickers » |
| `Pin(messageId, userId)` | `PinMessage` | `MessageEdited`, `ChannelPinsUpdated`, `MessageCreated` (type 6), `AuditLogEntryCreated` dans une guilde | message ou utilisateur inconnu, type qui ne s'épingle pas, 250 pins, participant d'un salon privé |
| `Typing(userId)` | `TriggerTyping` | `TypingStarted`, à chaque appel | salon ou utilisateur inconnu, non-participant d'un salon privé |
| `EditMessage(messageId, content)` | `EditMessage` | `MessageEdited`, à chaque appel | message inconnu, message qui resterait vide, contenu donné à un message Components V2 |
| `DeleteMessage(messageId, moderatorId, reason)` (sans les deux derniers sur `SeededDMChannel`) | `DeleteMessage` | `MessageDeleted`, puis `AuditLogEntryCreated` avec un modérateur autre que l'auteur, sauf fusion | message inconnu (déjà supprimé, éphémère), type qui ne se supprime pas, raison trop longue ou sans modérateur, modérateur non membre |
| `RemoveReaction(messageId, emoji, userId, burst)` | `RemoveReaction` | `ReactionRemoved` | `ArgumentException` : emoji ni unicode ni `name:id` ; message inconnu, réaction que l'utilisateur n'a pas |

Messages d'exception propres au seed (`SeedGuard` ; ceux des composants, d'`ArgumentException`, sont dans « Composants d'un message seedé ») :

| Cas | Message |
| --- | --- |
| bannir le bot | « The bot cannot be banned by the seed, which lifts no ban. » (`ArgumentException`) |
| bannir le propriétaire | « User {id} owns guild {id} and cannot be banned: the owner stays a member. » |
| retirer le propriétaire | « User {id} owns guild {id} and cannot be removed: the owner stays a member. » |
| timeout du propriétaire | « User {id} owns guild {id} and cannot be timed out. » |
| timeout d'un administrateur | « User {id} has the ADMINISTRATOR permission in guild {id} and cannot be timed out. » |
| membre créé administrateur et en timeout | « A member who has the ADMINISTRATOR permission cannot be timed out: drop TimedOutFor or the administrator role. » |
| `@everyone` parmi les rôles d'un membre (`ArgumentException`) | « Role {id} is @everyone, which every member has: it is never listed among a member's roles. » |
| pseudo trop long (`ArgumentOutOfRangeException`) | « A nickname is at most 32 characters long. » |
| durée de timeout nulle, négative ou de plus de 28 jours (`ArgumentOutOfRangeException`) | « A timeout lasts more than zero and at most 28 days. » |
| options données pour le bot à `Join` (`ArgumentException`) | « The self mute and deafen flags of the bot are its own: pass no options to move it. » |
| `Join` du bot hors vocal | « The bot joins a voice channel through its own Gateway client (opcode 4): the seed only moves or disconnects it once it is in voice. » |
| `Leave` d'un membre absent de ce salon | « User {userId} is not in voice channel {channelId}. » |
| `SetMemberMute`, `SetMemberDeaf` d'un membre hors vocal | « User {userId} is not in a voice channel of guild {guildId}: a member is muted or deafened by the guild only while connected to voice. » |
| permissions de commande : commande, rôle, salon inconnus | messages du tableau de « Permissions de commande posées par le seed » (`SeedGuard.SetCommandPermissions`) |
| adhésion d'un banni | « User {id} is banned from the guild and cannot be added until the ban is lifted through REST. » |
| 251ᵉ pin | « Channel {id} already has 250 pinned messages. » |
| 251ᵉ rôle d'une guilde (`@everyone` compris) | « Guild {id} already has 250 roles. » |
| nouvelle réaction avec un emoji personnalisé inconnu | « Custom emoji {id} does not exist in this fake: seed it with SeededGuild.Emoji or DiscordSeed.ApplicationEmoji before reacting with it. » |
| nom d'emoji de longueur hors 2-32 (`ArgumentOutOfRangeException`) | « An emoji name is between 2 and 32 characters long. » |
| nom d'emoji avec un autre caractère (`ArgumentException`) | « '{name}' is not an emoji name: only A-Z, a-z, 0-9 and _ are allowed. » |
| rôles ou `Available` faux sur un emoji d'application (`ArgumentException`) | « An application emoji has no roles. », « An application emoji is always available. » |
| 2001ᵉ emoji d'application, nom déjà pris | « The application already has 2000 emojis. », « Another emoji of the application already has this name. » |
| nom de sticker de longueur hors 2-30 (`ArgumentOutOfRangeException`) | « A sticker name is between 2 and 30 characters long. » |
| description de sticker non vide hors 2-100 (`ArgumentOutOfRangeException`) | « A sticker description that is not empty is between 2 and 100 characters long. » |
| tags de sticker hors 1-200 (`ArgumentOutOfRangeException`) | « The tag list of a sticker is between 1 and 200 characters long. » |
| format de sticker hors de l'énumération (`ArgumentOutOfRangeException`) | « This is not a sticker format. » |
| message système épinglé ou supprimé | « Message {id} is a system message: this action does not apply to it. » |
| édition qui laisserait le message vide | « Message {id} would be left empty: a message keeps a content, an embed, an attachment, a component or a sticker. » |
| plus de trois stickers (`ArgumentException`) | « A message has at most 3 stickers. » |
| `ComponentsV2` avec des stickers (`ArgumentException`) | « A Components V2 message shows only its components: it cannot have stickers. » |
| sticker que le message ne peut pas prendre | « Sticker {stickerId} cannot be sent in channel {channelId}: a message takes available stickers of this fake, and a message of the bot only those of the guild of its channel. » |
| contenu donné à un message Components V2 | « Message {id} is a Components V2 message: it shows only its components and cannot be given a content. » |
| réponse à `ReplyTo = 0` (`ArgumentOutOfRangeException`) | « The message a reply targets has a nonzero ID. » |
| cible d'une réponse inconnue, d'un autre salon, supprimée ou éphémère | « Message {replyTo} is not a message of channel {channelId}: a reply targets an existing message of the same channel, and never an ephemeral one. » |
| retrait d'une réaction que l'utilisateur n'a pas | « User {userId} has no reaction {emoji} on message {messageId}. » (« no super reaction » quand `burst` ; `{emoji}` : l'argument tel que reçu) |
| non participant d'un salon privé avec le bot | « The user is not a participant of private channel {id}: only the bot and the recipients of a DM or group DM write or react in it. » |
| non participant d'un salon privé sans le bot (le bot compris) | « The user is not a participant of private channel {id}: the bot is not part of this channel, only its participants write, react or pin in it. » |
| DM entre un utilisateur et lui-même (`ArgumentException`) | « A DM is between two different users. » |
| DM entre utilisateurs avec le bot (`ArgumentException`) | « The bot is not part of a DM between two users: use DMChannel(userId) for the DM between the bot and a user. » |
| DM déjà ouvert, `id` explicite différent | « The DM channel between users {a} and {b} is already open as {id}; the explicit ID {requested} cannot apply to it. » (`{a}`, `{b}` : les arguments, dans leur ordre) |
| group DM sans le bot : liste vide ou de plus de dix (`ArgumentException`) | « A group DM without the bot has between 1 and 10 participants. » |
| group DM sans le bot qui liste le bot (`ArgumentException`) | « The bot is not part of this group DM: it cannot be one of its recipients. » |

`SeedGuard.CreateMessage`, `AddReaction`, `PinMessage` et `TriggerTyping` passent leur résultat à `UnwrapInChannel`, qui traite un
`NotChannelRecipient` d'un salon `BotAbsent` (`FindChannel(ResourceId)`, `ResourceId` étant l'ID du salon) avant
`Unwrap` ; `Unwrap` et `Describe` ne voient pas l'état. La poignée d'un salon sans le bot s'emploie comme celle du DM
du bot (`SeededDMChannel`, aucun membre propre), et `discord.Interactions` reçoit son `Id`.

Les refus propres au propriétaire (bannir, retirer) ne se distinguent que par `MissingPermissions` ET
`userId == OwnerId` : toute autre cause tombe dans la description générique de `Unwrap`. Pour un timeout,
`MissingPermissions` désigne le propriétaire si `userId == OwnerId`, sinon un administrateur.

- **IDs explicites.** Non nuls, jamais attribués dans ce fake (suppression comprise) ; leur milliseconde fixe
  la date de création de l'entité, sans faire reculer l'horloge ni avancer le générateur. Pas de paramètre
  `createdAt` : pour une date historique, le test compose le Snowflake. Le seed n'impose aucun ordre
  chronologique de création.
- **`SeededMessageOptions.Pinned`** : le message naît épinglé, sans message système (un état, pas un geste) ;
  `Pin` joue le geste sur un message existant, avec message système.
- **Une adhésion n'est pas exigée d'un auteur** dans un salon de guilde : un membre retiré garde ses messages
  et le seed peut encore lui en attribuer.
- **`FakeDiscord.ApplicationId`** : l'ID partagé par le bot et l'application, lisible après la fermeture.

**Hors du seed** : désinstaller l'application, lever un ban, bannir en lot, purger des messages, une date de pin explicite, dépingler au
nom d'un tiers, le retrait en lot, un transfert de propriété, `nicks`, l'icône d'un group DM, l'ajout ou le
retrait d'un destinataire, la fermeture d'un salon privé sans le bot, un réglage « DM refusé » par guilde ou à la création
d'un utilisateur, le blocage du bot ; le forward
(`message_snapshots`), une réponse à une cible absente ou d'un autre salon, le filtrage des autres mentions d'un message
seedé, une cible ajoutée par `EditMessage` ; les stickers standard (packs, absents du fake), un sticker ajouté ou retiré
par `EditMessage`, l'abonnement d'un utilisateur ; d'un
membre, `mute` et `deaf` à la création, l'avatar et la bannière de guilde, `flags`, `pending`, `premium_since`, une raison
d'audit et un instant de timeout explicite ; en vocal, la caméra et le partage d'écran, un `session_id` choisi,
`VOICE_SERVER_UPDATE` et le statut d'un salon vocal ; d'un rôle, des couleurs en dégradé, une icône, un emoji, une
position explicite, `managed` et ses `tags`, et, une fois créé, le renommer, le recolorer, le déplacer ou le supprimer
(amendement 04P : seules ses permissions se changent). L'amendement 04G écarte aussi : renommer ou supprimer un emoji ou un
sticker, modifier ou supprimer un salon ou la guilde, vider l'ensemble des réactions ou des messages, le profil
d'un tiers, et pour `EditMessage` un acteur ou d'autres champs que le contenu.

### Composants d'un message seedé

Décision : [amendement 04I de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04i--composants-dun-message-seedé)
(UR-111).

**Surface publique** (`Seed/SeededMessageOptions.cs`) : `IEnumerable<IMessageComponentProperties>? Components { get; init; }`
(les types de NetCord, ceux de `MessageProperties.Components`) et `bool ComponentsV2 { get; init; }`. La signature de
`Message(content, authorId, id, options)` ne change pas sur `SeededTextChannel`, `SeededVoiceChannel` et
`SeededDMChannel` ; leur XML doc ajoute `ArgumentException`.

**Lecture des options** : `Seed/SeedComponents.cs`.

```csharp
internal static class SeedComponents
{
    // The normalized components ([] when none) and the flags of a seeded message; every refusal is an ArgumentException named "options".
    internal static (JsonElement Components, int Flags) Read(FakeDiscord fake, string content, ulong authorId, SeededMessageOptions? options);
}
```

Ordre, un seul refus rendu, rien lu de l'état (`fake.ApplicationId` se lit sans verrou, même après la fermeture) :

1. `options` nul, ou `Components` nul et `ComponentsV2` faux ⇒ `(MessageComponents.Empty, 0)`.
2. L'énumérable est parcouru **une fois** et copié ; un élément `null` ⇒ refus.
3. `ComponentsV2` sans composant ⇒ refus ; `ComponentsV2` avec `content.Length > 0` ⇒ refus (règle documentée,
   indépendante de ce que les routes jugent de `content` à côté du drapeau).
4. Aucun composant ⇒ `(MessageComponents.Empty, 0)`.
5. `authorId != fake.ApplicationId` ⇒ refus.
6. Écriture (`SeedComponents.Write`) : un `Utf8JsonWriter` sur un `ArrayBufferWriter<byte>` écrit `{"components":[…]}`,
   chaque élément par `component.WriteTo(writer)` (le `WriteTo` public de `IJsonSerializable<IMessageComponentProperties>` :
   NetCord écrit avec son propre contexte, le fake n'ajoute ni `JsonSerializable` ni DTO) ; lecture par
   `JsonElement.ParseValue` (valeur détachée, aucun `JsonDocument` à disposer). Toute exception pendant l'écriture ou la
   relecture (un `WriteTo` qui lève, un JSON incomplet) devient un refus qui la garde en `InnerException` ; un `CustomId`
   nul, lui, s'écrit `"custom_id": null` et tombe à l'étape 7.
7. Contrôle : `ComponentValidation.ReadMessageComponents(root, "components", ComponentValidation.ModeOf(flags, creating: true), errors, out _)`,
   avec `flags` = `MessageComponents.ComponentsV2Flag` ou `0`. Le mode n'est donc jamais `null` : le premier niveau
   est jugé ici, comme pour un `POST`, et `MessageComponents.CheckEdited` n'a rien à rejuger. Le `content` d'un message V2
   est refusé à l'étape 3 : l'étape 7 ne le voit pas. `errors.Flatten()` non vide ⇒ refus ; le résultat du lecteur est la
   liste **normalisée** (`MessageComponents.Normalize`).

C'est la seule dépendance de `Seed/` vers `Rest/` : elle est voulue (un seul lecteur de composants).
`FormErrors.Flatten()` (`internal IReadOnlyList<(string Path, string Code, string Message)>`) lit les erreurs à plat,
dans l'ordre d'ajout, avec la même coupure par les erreurs de conversion que `Root`
([`rest-validation.md`](rest-validation.md), « Coupure par une erreur de conversion »).

| Refus (`ArgumentException`, `paramName` `options`) | Message |
| --- | --- |
| élément `null` | « The components of a seeded message cannot contain null. » |
| `ComponentsV2` sans composant | « A Components V2 message shows only its components: ComponentsV2 needs at least one component. » |
| `ComponentsV2` avec un contenu | « A Components V2 message has no content: pass an empty content and use a text display component. » |
| auteur autre que le bot | « Only the bot ({botId}) sends components: user {authorId} cannot author a seeded message that has some. » |
| NetCord lève à l'écriture | « The components could not be written by NetCord: {message}. » |
| structure refusée | « The components are not a structure Discord accepts: {path}: {code} ({message}); … » (toutes les erreurs, dans l'ordre du lecteur ; pas de point final) |

**Dans `SeedGuard.CreateMessage`**, `SeedComponents.Read` passe avec les contrôles d'arguments, **avant** tout refus de
l'état : des composants refusés dans un salon inconnu lèvent `ArgumentException`. L'ordre complet est dans « Stickers
d'un message seedé ».

**État** (aucun fait, aucun `StateFailureKind` de plus ; `CreateMessage` ne rejuge pas les composants, la route et le
seed les ont lus avant) :

- Les listes de composants ne sont jamais `null` : `MessageEntity.Components`, `MessageSnapshot.Components` et
  `ForwardedMessageValue.Components` sont des `JsonElement` non nuls (`MessageComponents.Empty` par défaut). Un message
  seedé sans option et le message système d'un pin ont `[]`, rendu `components: []`. `CreateMessage` stocke
  `CompleteComponents(input.Components, channel.Id, attachments, now) ?? MessageComponents.Empty` (la résolution des
  médias, « Médias des composants V2 », vaut pour le seed comme pour une route : un message seedé V2 qui a une miniature,
  une galerie ou un fichier **consomme des IDs du générateur**, un par média après l'ID du message, dans l'ordre du
  document ; sans média, aucun ; un refus n'en consomme aucun). `CompleteComponents` rend `null` pour une
  entrée `null` : `[]` à une création, « inchangés » à une édition.
- `FindMessageComponentUnderLock` rend toujours le composant ou lève : un clic sur un composant que le message n'a pas
  est refusé pour **tout** message, seedé compris (`InvalidOperationException`, « it has no component » quand la liste est
  vide). `ComponentInteractionData.ComponentId` est un `int` non nul : `MessageComponents.IdOf` d'un composant trouvé est
  toujours renseigné, sinon `UnreachableException` (voir [`interactions.md`](interactions.md), « Contrôles d'état à la
  création »).
- `MessageComponents.HasAny` garde son paramètre `JsonElement?` : `MessageValidators` et les entrées d'édition lui
  passent une liste absente (`null` = « non envoyée »).

**Tests** : `Facade/SeedMessageComponentsTests` (rendu par `GET`, `id` choisis et générés, menu au premier niveau, clics,
callback 7 et `PATCH`, V2 et ses médias, onze refus qui ne créent rien et ne consomment aucun ID, salon inconnu, trois
poignées, `Pinned` avec composants, détachement), `Facade/SeedMessageComponentsGatewayTests` (`MESSAGE_CREATE`),
`State/MessageStateTests` et `State/PinStateTests` (`[]`), `Rest/Validation/FormValidationTests` (`Flatten`) ;
`Interactions/ComponentInteractionTests` et `ComponentCallbackTests` prennent désormais un bouton seedé là où
un message sans composant était cliqué.

### Réponse d'un tiers par le seed

Décision : [amendement 04M de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04m--réponse-dun-tiers-à-un-message-par-le-seed)
(UR-147). Une réponse est un état de la création, pas un geste : deux options de `Seed/SeededMessageOptions.cs`,
`ulong? ReplyTo { get; init; }` et `bool MentionRepliedUser { get; init; }` (vrai par défaut), sur la même méthode
`Message(content, authorId, id, options)` des trois poignées.

`SeedGuard.CreateMessage` n'ajoute la référence que si `ReplyTo` est renseigné (`MentionRepliedUser` seul est sans effet) :

- `Reference: new MessageReferenceInput(replyTo, ChannelId: null, FailIfNotExists: true)` : une réponse (jamais un
  forward), dans le salon du message ;
- `AllowedMentions` : `null` quand `MentionRepliedUser` est vrai (tout est permis, ping compris) ; sinon tout reste
  permis sauf `RepliedUser`, et les mentions du contenu sont celles d'un message sans l'option ;
- `UnknownMessageReference` est traduit dans `CreateMessage`, avant `UnwrapInChannel` : le message cite l'ID du salon,
  que `Describe` n'a pas. `CannotReplyToSystemMessage` y est traduit de même (`InvalidOperationException`).

Tout le reste est dans l'opération de la route (`FakeDiscordState.CreateMessage`), que le seed ne duplique pas :

- la cible se cherche dans `_messages` et doit être du salon : un éphémère, qui vit dans `_ephemeralMessages`, et un
  message d'un autre salon donnent le même `UnknownMessageReference`, avant le contrôle des pins et toute allocation ;
- type 19, `MessageEntity.Reference` (message, salon, guilde) et `RepliesToInteractionResponse` d'après la cible
  (« `MESSAGE_CONTENT` », dans « Messages, pins et réactions ») ;
- `ApplyMentions` ajoute l'auteur cité **après** les mentionnés du contenu ; un auteur que le contenu nomme n'est listé
  qu'une fois ;
- `Snapshot` résout `ReferencedMessage` tant que la cible existe ; supprimée, la réponse garde son type et sa référence, et
  `MessageWire` écrit `referenced_message: null` ;
- un seul fait, `MessageCreated` (+ `ChannelPinsUpdated` avec `Pinned`), dont le contexte Gateway joint l'auteur et les
  mentionnés du message cité (`MessageUsersUnderLock`).

**Le choix du ping est gardé avec la réponse** : une édition sans `allowed_mentions` (le geste du seed, ou un `PATCH`
du bot sur sa propre réponse) mentionne l'auteur cité selon `MentionRepliedUser`, que la cible existe encore ou non
(« Messages, pins et réactions », « Mentions d'une édition » ; à confirmer, UR-161).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (deux options, ping par défaut, refus d'une cible absente au lieu d'un message sans référence) | validée | UR-147 |
| réponse d'un utilisateur à son propre message avec ping : il figure dans ses propres `mentions` | hypothèse (règle de l'opération, partagée avec la route) | UR-153 |
| un message système n'est pas cité (règle de l'opération, partagée avec la route) ; un forward, une réponse et une réponse d'interaction (types 0, 19, 20, 23) le sont | type 6 observé le 2026-12-27 (sur la route) ; les autres types système et la citation d'un forward extrapolés | UR-153 |
| contenu d'une réponse à une réponse d'interaction, sans `MESSAGE_CONTENT` | hypothèse | UR-128 |
| ping d'une réponse après édition, cible présente ou supprimée | hypothèse | UR-161 |

**Tests** : `Facade/SeedReplyTests` (type, référence, `referenced_message`, mentions avec et sans ping, à la création et
après édition, chaque refus sans ID consommé, cible supprimée, réponse épinglée, à composants, DM, guilde sans le bot,
salon privé sans le bot et auteur non participant refusé) et `Facade/SeedReplyGatewayTests` (`MESSAGE_CREATE` et
`MESSAGE_UPDATE` par un vrai `GatewayClient`, réponse à une réponse d'interaction ou à un followup). Les mentions d'une
édition : `State/ReplyEditStateTests`, `Rest/Messages/ReplyMessageTests` (route) et
`Interactions/ReplyUpdateMentionsTests` (callback 7 et `@original`).

### Gestes d'un tiers dans un salon

Décision : [amendement 04G de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04g--gestes-dun-tiers-dans-un-salon)
(statut « Accepté », forme de l'API validée, UR-120). Quatre gestes, sur les trois poignées qui portent des messages
(`SeededTextChannel`, `SeededVoiceChannel`, `SeededDMChannel`), chacun une ligne qui délègue à `SeedGuard`, comme
`Reaction` et `Pin` :

```csharp
public void Typing(ulong userId);
public void EditMessage(ulong messageId, string content);
public void DeleteMessage(ulong messageId, ulong? moderatorId = null, string? reason = null); // SeededDMChannel: messageId only
public void RemoveReaction(ulong messageId, string emoji, ulong userId, bool burst = false);
```

`SeededThread` porte aussi `DeleteMessage`, avec les trois paramètres. `moderatorId` et `reason` sont ceux du journal
d'audit (« Journal d'audit », « Seed »).

**`SeedGuard`** : quatre méthodes, dans l'ordre de toutes les autres (arguments, `fake.ThrowIfDisposed()`, opération
d'état avec `StateCaller.Fixture`, refus traduit), sans retour.

| Méthode | Arguments, avant l'état | Opération d'état |
| --- | --- | --- |
| `TriggerTyping(fake, channelId, userId)` | aucun | `TriggerTyping(Fixture, channelId, userId)` |
| `EditMessage(fake, channelId, messageId, content)` | `ArgumentNullException.ThrowIfNull(content)` | `EditMessage(Fixture, new EditMessageInput(channelId, messageId, ChangeContent: true, Content: content))` : rien d'autre n'est renseigné, donc ni embeds, ni pièces, ni composants, ni drapeaux, et `AllowedMentions` nul (mentions reconstruites avec le défaut du message édité : « Mentions par défaut ») |
| `DeleteMessage(fake, channelId, messageId, moderatorId, reason)` | `reason` contrôlée (`ReadModeratorReason` : 512 caractères au plus, jamais sans `moderatorId`) | `DeleteMessage(Fixture, channelId, messageId)`, sous l'origine du modérateur (`ActAsModerator`) ; le snapshot rendu est ignoré |
| `RemoveReaction(fake, channelId, messageId, emoji, userId, burst)` | `SeedGuard.ReadEmoji`, partagé avec `AddReaction` : `ArgumentNullException`, puis `ReactionEmoji.TryParse` ⇒ `ArgumentException` | `RemoveReaction(Fixture, channelId, messageId, parsed, userId, burst)` |

Comme `Message`, `EditMessage` ne borne pas la longueur du contenu : c'est la validation de la route qui la juge.

**Ce que l'état fait pour eux** (aucun effet par REST, aucun fait ni `StateFailureKind` propre) :

- `TriggerTyping` (`FakeDiscordState.Typing.cs`) : accès au salon, `UnknownUser`, puis `!MayActIn(channel, userId)` ⇒
  `NotChannelRecipient` (ID du salon), comme `AddReaction` et `PinMessage`, puis le fait ; aucun contrôle du type de salon.
  La route ne passe que le bot, que `MayActIn` accepte partout où la route arrive : le seul salon où il le refuse, un
  salon privé sans le bot, répond 403 `50001` dès l'accès.
- `RemoveReaction` (`FakeDiscordState.Reactions.cs`) : `bool burst = false` en dernier, comme `AddReaction`, choisit
  `BurstUserIds` ou `NormalUserIds` et se reporte dans `ReactionRemoved.Burst` ; les deux routes ne le passent pas.
  `ReactionDispatches.RemoveOf` en tire `burst` et `type`. L'opération ne contrôle pas la participation : dans un salon
  privé sans le bot, le retrait d'une réaction du bot tombe sur le refus « n'a pas cette réaction ».

`EditMessage` et `DeleteMessage` sont ceux des routes : avec `Fixture`, l'opération ne compare pas l'auteur au bot
(`CannotEditOtherAuthor`) et ne refuse pas le message d'autrui en DM (`CannotExecuteInDm`). C'est ce qui fait du geste
celui de l'auteur, ou d'un modérateur pour la suppression.

**Refus** (`InvalidOperationException`, rien d'écrit, aucun fait ; un seul refus rendu, dans l'ordre de l'opération) :

| Geste | Refus de l'état | Message |
| --- | --- | --- |
| tous | `UnknownChannel` (salon supprimé, group DM quitté) | description générique de `Unwrap` |
| `Typing` | `UnknownUser` | description générique |
| `Typing` | `NotChannelRecipient` | description générique (« … write or react in it. ») |
| `EditMessage`, `DeleteMessage`, `RemoveReaction` | `UnknownMessage` (absent, déjà supprimé, d'un autre salon, éphémère) | description générique |
| `EditMessage` | `EmptyMessage` : contenu vide et rien d'autre à montrer (un message seedé par un tiers n'a que son contenu et ses stickers) | « Message {id} would be left empty: a message keeps a content, an embed, an attachment, a component or a sticker. » (`SeedGuard.Describe`) |
| `EditMessage` | `InvalidMessageComponents` : contenu non vide sur un message `IS_COMPONENTS_V2` (seul cas atteignable, l'entrée n'ayant ni composants ni drapeaux) | « Message {id} is a Components V2 message: it shows only its components and cannot be given a content. » (testé sur `Failure.Kind` avant `Unwrap`) |
| `DeleteMessage` | `CannotExecuteOnSystemMessage` (types 1 à 5 et 21, `IsDeletableMessageType`) | description générique |
| `RemoveReaction` | l'utilisateur n'a pas cette réaction de ce type sur le message (jamais posée, déjà retirée, autre type, utilisateur inconnu du fake) | « User {userId} has no reaction {emoji} on message {messageId}. », « no super reaction » quand `burst` ; `{emoji}` est l'argument tel que reçu |

Un participant refusé dans un salon privé sans le bot reçoit le message propre de `UnwrapInChannel` (`Typing`). Une
réaction absente n'est pas un `StateFailure` : l'opération rend un succès sans fait (`false`), que
`SeedGuard.RemoveReaction` transforme en refus. L'emoji personnalisé n'est pas résolu : la réaction se cherche par
l'égalité de `ReactionEmoji` (l'ID seul), le nom écrit dans `name:id` ne compte pas.

**Ce que font les gestes** :

- `Typing` : rien n'est stocké, un `TypingStarted` par appel (deux appels, deux faits), `Timestamp` = l'horloge,
  `Member` = l'adhésion de l'utilisateur à cet instant (`null` en salon privé ou pour un non-membre, qu'un salon de
  guilde accepte comme il accepte un auteur non membre). Le bot peut être passé : même fait que sa route.
- `EditMessage` : `edited_timestamp` = l'horloge ; un `MessageEdited` à chaque appel, même à contenu identique ;
  mentions reconstruites ; embeds, pièces, composants, pins et réactions intacts. Aucun contrôle de type : l'opération
  n'en a pas, pour la route non plus, et un test n'obtient l'ID d'un message système que par une lecture REST. Un message
  du bot s'édite aussi (le fait est celui de son `PATCH`), y compris un message d'interaction non éphémère, avec le
  réveil des attentes que l'opération fait déjà.
- `DeleteMessage` : l'ID n'est jamais réattribué ; un message épinglé sort des pins sans `ChannelPinsUpdated`, et le
  `last_pin_timestamp` du salon ne change pas (UR-143) ;
  `last_message_id` du salon ne recule pas ; un `MessageDeleted`. Un second appel lève (`UnknownMessage`). Supprimer la
  réponse non éphémère d'une interaction est permis : la route à jeton `@original` rend ensuite `10008`.
- `RemoveReaction` : la réaction disparaît du message quand son dernier utilisateur part (`IsEmpty`) ; un
  `ReactionRemoved`. Un utilisateur retiré de la guilde garde ses réactions, donc peut encore les perdre par le seed.
- Guilde sans le bot, salon privé sans le bot : les quatre gestes passent (`Fixture` ; dans un salon privé, pour ses
  destinataires), et rien n'est dispatché au bot.

La saisie d'un tiers est toujours dispatchée, comme celle du bot lui-même (observé, UR-089).

**Tests** : `Facade/SeedGesturesTests` (les gestes par les vrais clients NetCord, leurs refus), `Facade/SeedGesturesGatewayTests`
(les quatre dispatchs, rien sans le bot), `State/TypingStateTests` et `State/ReactionStateTests` (participants, retrait
d'une super-réaction).

### Rôles, pseudo et timeout d'un membre

Décision : [amendement 04K de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04k--rôles-pseudo-et-timeout-dun-membre-par-le-seed)
(statut « Accepté », forme de l'API validée, UR-122). Deux voies, deux sens, comme `SeededMessageOptions.Pinned` et
`Pin` : des options qui décrivent le membre à sa création, trois gestes de modérateur sur un membre existant.

**Surface publique** :

```csharp
// Seed/SeededMemberOptions.cs
public sealed class SeededMemberOptions { RoleIds; Nickname; TimedOutFor; JoinedAt; }   // four init-only properties

// SeededGuild
public ulong Member(string username, ulong? id = null, SeededMemberOptions? options = null);
public ulong Member(ulong userId, SeededMemberOptions? options = null);
public void SetMemberRoles(ulong userId, IEnumerable<ulong> roleIds, ulong? moderatorId = null, string? reason = null);
public void SetMemberNickname(ulong userId, string? nickname, ulong? moderatorId = null, string? reason = null);
public void SetMemberTimeout(ulong userId, TimeSpan? duration, ulong? moderatorId = null, string? reason = null);
```

Les cinq méthodes délèguent à `SeedGuard` (`CreateUserAndMember`, `AddMember`, `SetMemberRoles`, `SetMemberNickname`,
`SetMemberTimeout`). `guild.Member` ne se convertit pas en groupe de méthodes à un argument (`ids.Select(guild.Member)`),
le paramètre facultatif n'étant pas comblé : écrire la lambda. Il en va de même, depuis les paramètres du journal
d'audit, pour `DeleteMessage` des poignées de salon et de fil (`ids.ForEach(channel.DeleteMessage)` ne compile plus ;
celle d'un DM n'a pas changé) et pour `SetMemberRoles`, `SetMemberNickname`, `SetMemberTimeout`, `SetMemberMute` et
`SetMemberDeaf`.

**Arguments, avant l'état** (un seul refus rendu, rien lu de l'état ; `paramName` = `options` pour une option, le nom de
l'argument pour un geste). Une seule lecture sert aux options et aux gestes (`SeedGuard.ReadMemberRoles`,
`ReadMemberNickname`, `ReadMemberTimeout` ; les options sont lues dans l'ordre rôles, pseudo, durée) :

| Valeur | Lecture | Refus |
| --- | --- | --- |
| rôles (`RoleIds`, `roleIds`) | énumérés **une fois**, copiés ; doublons confondus, ordre de première apparition ; `null` en option = aucun | geste : `ArgumentNullException` si `roleIds` est nul ; un élément égal à l'ID de la guilde ⇒ `ArgumentException` |
| pseudo (`Nickname`, `nickname`) | `null` ou vide = aucun | plus de `MaxMemberNickLength` (32) **points de code** (`EnumerateRunes`, la mesure de `FormValidation.CheckMaxLength`) ⇒ `ArgumentOutOfRangeException` |
| durée (`TimedOutFor`, `duration`) | `null` = pas de timeout (option) ou timeout levé (geste) | `<= TimeSpan.Zero` ou `> TimeSpan.FromDays(MaxMemberTimeoutDays)` ⇒ `ArgumentOutOfRangeException` |
| `reason` (gestes) | lue **avant** les autres arguments (`ReadModeratorReason`) ; vide ou faite d'espaces = aucune | plus de 512 caractères, ou sans `moderatorId` ⇒ `ArgumentException` |
| `JoinedAt` | aucun contrôle (ni l'horloge, ni l'ID de l'utilisateur) ; le seed le passe tel quel, l'état le ramène en UTC | aucun |

`MaxMemberNickLength` est une constante de l'état, à côté de `MaxMemberTimeoutDays` (`FakeDiscordState.Members.cs`) ;
`MemberValidators.NickMaxLength` la reprend, pour que `Seed/` ne dépende pas de `Rest/`. Puis `fake.ThrowIfDisposed()`,
puis l'opération d'état avec `StateCaller.Fixture`.

**État : création.** Le seed ne calcule aucun instant : il passe la **durée**, et l'état en tire
`communication_disabled_until` = l'instant de la mutation (`ReadClock`, lu une fois) + la durée.

- `CreateUserAndMember` prend un `MemberFixture(RoleIds, Nick, TimedOutFor, JoinedAt)` facultatif (`State/MemberInputs.cs`) ;
  `AddMember` construit le même `record` depuis son `AddMemberInput` (qui porte `Nick`, `RoleIds`, `JoinedAt` et
  `TimedOutFor`). Les deux passent par **un** contrôle, `CheckMemberFixtureUnderLock`, avant toute allocation et toute
  écriture, puis par `StoreMemberUnderLock`, qui écrit l'adhésion sans rien publier.
- Le contrôle rend le réglage à stocker : rôles sans doublon ni `@everyone`, pseudo vide = aucun, et **`JoinedAt` ramené
  en UTC** (`ToUniversalTime()`, même instant). `MemberWire`, `InteractionWire` et `GuildDispatches` écrivent
  `JoinedAt.ToString("O")` sans conversion : un décalage non nul sortirait en `+02:00` là où Discord et l'horloge du fake
  rendent `+00:00`. La normalisation vaut pour tout appelant, pas seulement pour le seed.
- Ordre de `AddMember` : accès, `UnknownUser`, `UserBanned`, `MemberAlreadyExists`, premier rôle inconnu ou d'une autre
  guilde (`UnknownRole`), puis, s'il y a une durée, `MissingPermissions` quand `@everyone` ou l'un des rôles **donnés** a
  `ADMINISTRATOR` (`HasAdministratorUnderLock`). Ordre de `CreateUserAndMember` : accès, `UnknownRole`,
  `MissingPermissions`, **puis** l'ID de l'utilisateur : un refus ne crée ni utilisateur ni adhésion et ne consomme pas le
  générateur. Le propriétaire n'est jamais créé par ces opérations (il est déjà membre), donc seul l'administrateur est
  jugé ici ; ce refus nomme la guilde (`ResourceId`), l'utilisateur pouvant ne pas exister encore.
- Faits : `UserCreated` puis `MemberAdded` (+ `BotJoinedGuild` pour le bot) ; `MemberAdded` porte le membre tel qu'il naît
  (rôles, pseudo, timeout, `joined_at`). **Aucun `MemberUpdated`.** `MemberDispatches` rend l'objet membre des routes :
  `GUILD_MEMBER_ADD` porte ces valeurs.

**État : gestes** (`UpdateGuildMember`, `FakeDiscordState.Members.cs`). Les trois gestes passent une `UpdateMemberInput`
qui ne renseigne qu'un champ :

| Geste | Entrée |
| --- | --- |
| `SetMemberRoles` | `RoleIds:` la copie |
| `SetMemberNickname` | `Nick: Change<string>.To(nickname)` (l'opération efface pour `null` et `""`) |
| `SetMemberTimeout(duration)` | `TimeoutDuration:` la durée, que l'opération convertit sous le verrou en `Change<DateTimeOffset?>.To(now + duration)` avant ses contrôles ; aucun validateur de route ne le renseigne |
| `SetMemberTimeout(null)` | `CommunicationDisabledUntil: Change<DateTimeOffset?>.To(null)` |

Deux règles dépendent de l'appelant :

1. **Le refus du timeout est en deux parties**, comme l'expulsion (04F). Pour **tout** appelant : le propriétaire et un
   membre `ADMINISTRATOR` (`IsOwnerOrAdministrator`, règle documentée de la cible). Pour l'appelant **`Bot` seulement** :
   `MODERATE_MEMBERS` et la hiérarchie, qui refuse aussi le bot lui-même (hypothèse d'UR-030).
2. **Un rôle inconnu est `UnknownRole` pour `Fixture`**, alors que le `PATCH` du bot l'ignore (200, observé, UR-019) :
   nommer un rôle absent est une erreur du test ;
   `UpdateGuildMember_UnknownRoleForTheFixtureCaller_FailsWithUnknownRole` (`State/MemberUpdateStateTests`) la fixe.

**Un** `MemberUpdated` si la valeur change, rien sinon. Les rôles se comparent comme un ensemble (les réordonner ne
publie rien ; une liste qui change est stockée dans l'ordre donné). Le timeout se compare par instant : deux
`SetMemberTimeout` de même durée sur une horloge figée, le second ne publie rien ; sur une horloge avancée entre les
deux, deux faits. Lever un timeout absent, effacer un pseudo absent : rien. Le `MemberUpdated` du bot donne un
`GUILD_MEMBER_UPDATE` reçu sans `GUILD_MEMBERS` (`ConcernsCurrentUser`, [`gateway.md`](gateway.md)).

**Refus** (`InvalidOperationException`, rien d'écrit, aucun fait, aucun ID alloué) :

| Cas | Refus de l'état | Message |
| --- | --- | --- |
| guilde disparue, utilisateur inconnu, non-membre (geste), déjà membre ou banni (création) | `UnknownGuild`, `UnknownUser`, `UnknownMember`, `MemberAlreadyExists`, `UserBanned` | descriptions génériques de `Unwrap` |
| rôle inconnu ou d'une autre guilde | `UnknownRole` | description générique (« Role {id} does not exist in this guild of this fake. ») |
| timeout du propriétaire (geste) | `MissingPermissions` et `userId == ownerId` | « User {userId} owns guild {guildId} and cannot be timed out. » |
| timeout d'un administrateur (geste) | `MissingPermissions`, autre cible | « User {userId} has the ADMINISTRATOR permission in guild {guildId} and cannot be timed out. » |
| membre créé administrateur **et** en timeout | `MissingPermissions` | « A member who has the ADMINISTRATOR permission cannot be timed out: drop TimedOutFor or the administrator role. » |

Comme `BanUser` et `RemoveMember`, ces traductions supposent que `MissingPermissions` n'a que ces causes pour `Fixture`,
qui n'est soumis à aucune permission (le rôle géré du bot a sa propre cause, `ManagedRole`). `InvalidMemberTimeout` est inatteignable par le seed (la durée est bornée avant l'état, et l'instant
calculé sur la même lecture d'horloge).

**Ce qui n'est pas contrôlé, et pourquoi** :

- Rien n'expire : `communication_disabled_until` reste rendu une fois dépassé, et vaut alors « plus en timeout »
  (`resources/guild.mdx`). Un test obtient un timeout passé en avançant son horloge.
- Un membre déjà en timeout qui **reçoit** ensuite un rôle `ADMINISTRATOR` le garde tel quel : l'opération ne juge le
  timeout que lorsqu'on le pose.
- Un membre en timeout reste auteur possible d'un message seedé et d'une interaction : `Fixture` met en scène. Les
  permissions réduites d'un membre en timeout (`topics/permissions.mdx`, « Permissions For Timed Out Members » : tout sauf
  `VIEW_CHANNEL` et `READ_MESSAGE_HISTORY`, propriétaire et administrateurs exemptés) sont calculées
  (« Permissions ») : rendues dans une interaction et appliquées au bot sur les routes, jamais au seed.
- Ni permission ni hiérarchie des rôles : `Fixture` n'y est pas soumis. Le seul rôle `managed` du fake est celui du
  bot : le seed ne le donne à personne d'autre et ne le retire pas au bot (« Permissions », « Rôle du bot »).
- Les rôles donnés au bot ou à un membre entrent aussitôt dans `GuildPermissionsUnderLock` : `app_permissions` et
  `member.permissions` d'une interaction, `permissions` de `GET /users/@me/guilds`, droits du bot sur les routes.

**Tests** : `Facade/SeedMemberOptionsTests` (chaque réglage, seul et ensemble, `joined_at` en `+00:00`, refus sans
allocation), `Facade/SeedMemberGesturesTests` (les trois gestes, leurs refus et messages, `app_permissions` du bot,
guilde sans le bot), `Facade/SeedMemberGatewayTests` (`GUILD_MEMBER_ADD` et `GUILD_MEMBER_UPDATE` par un vrai
`GatewayClient`, avec et sans `GUILD_MEMBERS`), `State/MemberUpdateStateTests` (refus par appelant, une seule lecture
d'horloge, contrôle commun avant toute allocation, UTC).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (options et gestes, `SetMemberRoles` en liste complète plutôt qu'ajout et retrait, timeout en durée, `JoinedAt`, gestes sans effet quand rien ne change) | décision validée | UR-122 |
| un modérateur peut mettre un bot en timeout ; le bot reçoit alors son `GUILD_MEMBER_UPDATE` | hypothèse (les docs n'excluent que le propriétaire et `ADMINISTRATOR`) | UR-123, avec UR-030 |

### Tiers en vocal par le seed

Décision : [amendement 04N de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04n--un-tiers-en-vocal-par-le-seed)
(statut « Accepté », UR-148). `SeededVoiceChannel.Join(userId, options)` et `Leave(userId)`, `SeededGuild.SetMemberMute`
et `SetMemberDeaf`, `Seed/SeededVoiceStateOptions.cs` (`SelfMute`, `SelfDeaf`). Le modèle est celui d'« États vocaux ».

| `SeedGuard` | Arguments, avant l'état | Opération d'état (`Fixture`) |
| --- | --- | --- |
| `JoinVoice(fake, channelId, userId, options)` | `userId == fake.ApplicationId` et `options` non nul ⇒ `ArgumentException` (`options`) | `JoinVoiceChannel` avec `flags` nul pour le bot, sinon les réglages demandés (`options` nul : faux tous deux) |
| `LeaveVoice(fake, channelId, userId)` | aucun | `LeaveVoiceChannel` |
| `SetMemberMute`, `SetMemberDeaf(fake, guildId, userId, value, moderatorId, reason)` | `reason` contrôlée (`ReadModeratorReason`) | `UpdateGuildMember` avec `Mute` ou `Deaf` seul, sous l'origine du modérateur |

`UserNotConnectedToVoice` est traduit dans chacune, avant `Unwrap`, car son message dépend du geste (tableau des
messages ci-dessus) ; les autres refus prennent les descriptions génériques.

- `Join` d'un tiers remplace l'état vocal entier, comme l'op 4. Dans un stage, `Suppress` est vrai à l'arrivée et à
  chaque changement de salon (`StartsSuppressed`).
- Le bot n'entre en vocal que par son op 4, qui lie l'état vocal à sa session Gateway : le seed ne lui en invente pas.
  Une fois en vocal, `Join` le déplace et `Leave` le déconnecte comme le ferait un modérateur, `session_id` et `self_*`
  inchangés. `SetMemberMute` et `SetMemberDeaf` valent pour lui comme pour un tiers.
- `mute` et `deaf` restent sur `MemberEntity` après le départ : un membre muet qui revient publie un état vocal
  `mute: true`.
- Fin : `RemoveMember`, `Ban` et la suppression du salon terminent l'état vocal d'un tiers dans les ordres d'« États
  vocaux » ; la fermeture d'une session Gateway ne le touche pas.
- Guilde sans le bot : les gestes passent ; la Gateway ne dispatche rien (filtre d'adhésion).

**Tests** : `Facade/SeedVoiceTests` (les gestes, leurs refus, le bot après un `UpdateVoiceStateAsync`, le `PATCH` d'un
tiers en vocal), `Facade/SeedVoiceGatewayTests` (ce qu'un vrai `GatewayClient` en reçoit : [`gateway.md`](gateway.md),
« Tests »), `State/VoiceStateStateTests` (ordre des refus, sessions), `State/MemberUpdateStateTests` (`mute` et
`deaf` hors vocal refusés aux deux appelants).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (`Join` et `Leave` sur la poignée du salon, `SetMemberMute` et `SetMemberDeaf` sur la guilde, bot déplaçable mais jamais connecté par le seed, `Leave` qui lève hors du salon) | décision validée | UR-148 |
| un bot déplacé ou déconnecté par un modérateur reçoit son `VOICE_STATE_UPDATE`, `session_id` inchangé ; `mute` et `deaf` survivent au départ et reviennent à l'entrée suivante | hypothèse | UR-152 |
| `suppress` à l'arrivée dans un stage, ordres de fin | hypothèse | UR-144 |

### Présence d'un tiers par le seed

Décision : [amendement 04O de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04o--présence-dun-tiers-par-le-seed)
(statut « Accepté », UR-149). `DiscordSeed.SetPresence(userId, status, options)`, `Seed/SeededPresenceOptions.cs`
(`Activities`, `Platforms`), `Seed/SeededActivity.cs`. Le modèle est celui de « Présences ». Les énumérations
`UserStatusType`, `UserActivityType` et `Platform` de NetCord ne paraissent que dans ces types : `State/` garde les
siennes.

`SeedGuard.SetPresence(fake, userId, status, options)` rend un seul refus, dans cet ordre :

| Contrôle | Exception | Message |
| --- | --- | --- |
| `userId == fake.ApplicationId` | `ArgumentException` (`userId`) | « The bot sets its own presence through the Gateway (IDENTIFY, opcode 3), not through the seed. » |
| `status` = `Invisible` | `ArgumentException` (`status`) | « An invisible user is seen offline by everyone else: use UserStatusType.Offline. » |
| `status` hors de l'énumération | `ArgumentException` (`status`) | « The status {status} is not a status Discord defines. » |
| activité `null`, nom vide, type hors de `UserActivityType` | `ArgumentException` (`options`) | « An activity has a name and a type Discord defines. » |
| plateforme hors de `Platform`, ou citée deux fois | `ArgumentException` (`options`) | « A platform is desktop, mobile or web, listed once. » |
| `Offline` avec au moins une activité ou une plateforme | `ArgumentException` (`options`) | « An offline user has no activity and no active platform. » |
| utilisateur inconnu (état, après `ThrowIfDisposed`) | `InvalidOperationException` | description générique de `Unwrap` |

`Activities` et `Platforms` sont énumérés **une fois** et copiés. `Platforms` nul ou vide, statut non hors ligne ⇒
`[Desktop]`. Les plateformes sont gardées dans l'ordre de l'énumération, quel que soit l'ordre donné : deux listes de
mêmes plateformes sont la même présence. `SeededActivity` contrôle `name` (`ArgumentNullException`) dans son
constructeur. Ni `Url` (Discord ne la valide que pour un stream) ni les longueurs ne sont validées.

**Ce qui n'est pas modélisé** : la présence du bot (l'op 3 et `presence` d'`IDENTIFY` restent sans effet, UR-144) ;
`PRESENCE_UPDATE` pour un changement de nom ou d'avatar d'un tiers (aucune opération ne modifie le profil d'un tiers).

**Tests** : `State/PresenceStateTests` (comparaison, `created_at`, faits par guilde, entrée et départ, op 8, comptes) et
`Facade/SeedPresenceTests` (refus, remplacement, plateformes, `approximate_presence_count` des routes) ; ce que le bot
reçoit : [`gateway.md`](gateway.md), « Tests ».

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (par utilisateur, types propres et énumérations de NetCord, remplacement entier, `Invisible` et le bot refusés, `client_status` toujours écrit) | décision validée | UR-149 |
| aucun `PRESENCE_UPDATE` quand un utilisateur en ligne entre dans une guilde ou la quitte ; `approximate_presence_count` (membres non hors ligne, sans le bot) | hypothèse | UR-151 |

### Permissions d'un rôle par le seed

Décision : [amendement 04P de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04p--permissions-dun-rôle-par-le-seed)
(statut « Proposé », forme de l'API à valider, UR-182). Deux voies, comme pour un membre (04K) : des options qui décrivent
le rôle à sa création, un geste d'administrateur sur un rôle existant, `@everyone` compris.

**Surface publique** :

```csharp
// Seed/SeededRoleOptions.cs
public sealed class SeededRoleOptions { Permissions; Color; Hoist; Mentionable; }   // four init-only properties

// SeededGuild
public ulong Role(string name, ulong? id = null, SeededRoleOptions? options = null);
public void SetRolePermissions(ulong roleId, Permissions permissions);
```

`Role` a une seule signature, sans surcharge : deux méthodes à paramètres facultatifs rendraient `guild.Role("x")`
ambigu. Comme `guild.Member`, elle ne se convertit pas en groupe de méthodes à un argument : écrire la lambda.

Les deux méthodes délèguent à `SeedGuard` (`CreateRole`, `SetRolePermissions`).

| Méthode | Ordre | Entrée de l'état |
| --- | --- | --- |
| `CreateRole` | `ArgumentNullException.ThrowIfNull(name)`, `ValidateId(id)`, `fake.ThrowIfDisposed()`, puis l'état | `CreateRole(StateCaller.Fixture, new CreateRoleInput(guildId, name, id, Permissions: (ulong)(options?.Permissions ?? 0), Color: options?.Color.RawValue ?? 0, Hoist: options?.Hoist ?? false, Mentionable: options?.Mentionable ?? false))` |
| `SetRolePermissions` | `fake.ThrowIfDisposed()`, puis l'état | `UpdateGuildRole(StateCaller.Fixture, new UpdateRoleInput(guildId, roleId, Permissions: (ulong)permissions))` |

- **Aucun refus d'argument ne vient des options.** `NetCord.Color` tient sur trois octets par construction (son
  constructeur `Color(int)` tronque) : `RawValue` est toujours dans 0-16777215, la borne de la route. Les bits de
  `Permissions` ne sont pas contrôlés : la route garde tout entier non négatif (`RoleValidators.ReadPermissions`), le
  seed garde la valeur telle quelle, bits inconnus compris, et l'état la rend telle quelle. `AllPermissions` ne sert pas
  de masque ici.
- `InheritEveryonePermissions` reste faux et `Position` nul : sans option, le rôle n'a aucune permission, sa couleur est 0,
  il n'est ni `hoist` ni `mentionable`, et sa position est `1 + max`. Le seed ne renseigne jamais `Colors`, `IconHash` ni
  `UnicodeEmoji`, et ne borne pas le nom.
- **Refus** (`InvalidOperationException` par `SeedGuard.Unwrap`, rien d'écrit, aucun fait) : guilde disparue
  (`UnknownGuild`), ID déjà attribué (création), rôle inconnu ou d'une autre guilde (`UnknownRole`, description
  générique « Role {id} does not exist in this guild of this fake. »), 251ᵉ rôle (`MaxGuildRoles`, « Guild {id} already
  has 250 roles. », `SeedGuard.Describe`, borne `FakeDiscordState.MaxRolesPerGuild`).

**État** : aucune opération propre au seed, `CreateRole` et `UpdateGuildRole` sont celles des routes ; `Fixture` passe
`GuildAccess` dans une guilde sans le bot.

- `CreateRole` publie **un** `RoleCreated` qui porte les quatre réglages ; `UpdateGuildRole` publie **un** `RoleUpdated`
  si les bits changent et rien sinon ; il n'alloue aucun ID et ne lit pas l'horloge.
- `@everyone` (`roleId == guildId`) se modifie comme un autre rôle. `SetRolePermissions(guild.Id, 0)` est accepté : la
  guilde ne donne alors plus rien à personne, propriétaire et administrateurs exceptés.
- Les bits entrent aussitôt dans le calcul (« Permissions ») : `GuildPermissionsUnderLock` (`member.permissions`,
  `app_permissions` et permissions des membres résolus d'une interaction, `permissions` de `GET /users/@me/guilds`, les
  droits du bot sur les routes), `InstalledApplicationPermissionsUnderLock` (`@everyone` d'une guilde où l'application
  est installée sans le bot) et `HasAdministratorUnderLock` (refus du timeout). `ADMINISTRATOR` donné par un rôle seedé
  vaut `AllPermissions` dans une interaction.
- Un membre en timeout dont un rôle **devient** `ADMINISTRATOR` garde son timeout : l'opération ne juge le timeout que
  lorsqu'on le pose (« Rôles, pseudo et timeout d'un membre »).
- Ni permission ni hiérarchie pour `Fixture` : le seed donne `ADMINISTRATOR`, modifie un rôle placé au-dessus de ceux du
  bot, le rôle géré et `@everyone`. L'appelant `Bot` est jugé sur ces mêmes bits, hiérarchie et overwrites de salon
  compris (« Overwrites »).

**Gateway** : `RoleDispatches` rend `RoleCreated` et `RoleUpdated` (`GUILD_ROLE_CREATE`, `GUILD_ROLE_UPDATE`, sous
`GUILDS`) avec l'objet rôle de la route, et `GuildProjection` porte les rôles dans `GUILD_CREATE`. Rien n'est dispatché
pour une guilde sans le bot.

**Tests** : `Facade/SeedRoleTests` (chaque réglage, seul et ensemble, effet sur les permissions d'une interaction et sur
`GET /users/@me/guilds`, `@everyone`, refus et messages), `Facade/SeedRoleGatewayTests` (`GUILD_ROLE_CREATE`,
`GUILD_ROLE_UPDATE` et `GUILD_CREATE` par un vrai `GatewayClient`), `State/RoleStateTests` (`UpdateGuildRole` en
`Fixture` dans une guilde sans le bot).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (type d'options à quatre réglages, défaut sans permission, geste `SetRolePermissions` qui vaut pour `@everyone`, bits non contrôlés) | décision à valider | UR-182 |

### Stickers d'un message seedé

Décision : [amendement 04Q de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04q--stickers-dun-message-seedé)
(statut « Proposé », forme de l'API à valider, UR-183). Un sticker est un état de la création, comme `Pinned` et
`ReplyTo` : une option de `Seed/SeededMessageOptions.cs`, `IEnumerable<ulong>? StickerIds { get; init; }`, sur la même
méthode `Message(content, authorId, id, options)` des trois poignées.

**`SeedGuard.CreateMessage`**, arguments avant l'état (un seul refus rendu, rien lu de l'état) :

1. `content` nul, `ValidateId(id)`, `ReplyTo` nul (0) : inchangés.
2. **Stickers** : `options?.StickerIds` est énuméré **une fois** et copié (`ulong[]`), ordre et doublons gardés ; `null`
   ou vide = aucun. Plus de `FakeDiscordState.MaxMessageStickers` éléments ⇒ `ArgumentException`.
3. `SeedComponents.Read` (inchangé).
4. Drapeau `MessageComponents.ComponentsV2Flag` rendu par l'étape 3 **et** au moins un sticker ⇒ `ArgumentException`.
5. `fake.ThrowIfDisposed()`, puis `CreateMessageInput(…, StickerIds: copie)` (`null` quand elle est vide) et
   `CreateMessage(StateCaller.Fixture, …)`.

Un ID nul (0) n'a pas de contrôle propre : c'est un sticker inconnu, refusé par l'état comme un autre.
`MaxMessageStickers` (3) est une constante de l'état (`FakeDiscordState.Messages.cs`), lue aussi par
`MessageValidators` : `Seed/` ne dépend pas de `Rest/` pour une borne (même montage que `MaxMemberNickLength`).

| Refus | Type, `paramName` | Message |
| --- | --- | --- |
| plus de trois stickers | `ArgumentException`, `options` | « A message has at most 3 stickers. » |
| `ComponentsV2` avec des stickers | `ArgumentException`, `options` | « A Components V2 message shows only its components: it cannot have stickers. » |
| sticker que le message ne peut pas prendre | `InvalidOperationException` | « Sticker {stickerId} cannot be sent in channel {channelId}: a message takes available stickers of this fake, and a message of the bot only those of the guild of its channel. » |

Le troisième traduit `StateFailureKind.InvalidStickerSent` (`ResourceId` = l'ID du sticker fautif, le premier dans
l'ordre donné) dans `CreateMessage`, avant `UnwrapInChannel`, à côté d'`UnknownMessageReference` : le message cite le
salon, que `Describe` n'a pas.

**État : la règle dépend de l'auteur** (`FakeDiscordState.Messages.cs`) :

```csharp
// ownGuildOnly: caller == StateCaller.Bot || author.Id == _botId
private StateResult<ImmutableArray<MessageStickerValue>> ResolveMessageStickers(
    ChannelEntity channel, IReadOnlyList<ulong>? stickerIds, bool ownGuildOnly);
```

| Auteur du message | Sticker admis |
| --- | --- |
| le bot (toute requête REST, et un message seedé dont l'auteur est le bot) | connu, `Available`, **et** de la guilde du salon : aucun en salon privé |
| tout autre utilisateur (seed seulement) | connu et `Available`, quelle que soit sa guilde ; salon de guilde, DM, group DM, salon privé sans le bot |

- Un seul `StateFailureKind` (`InvalidStickerSent`) pour tous les refus : inconnu, supprimé, non `Available`, hors de la
  guilde du salon pour le bot. Le seed ne distingue pas les causes.
- La place du contrôle : après le salon, `CannotSendInNonTextChannel`, l'auteur, `NotChannelRecipient`, le
  nonce imposé et la référence, **avant** le contrôle des pins et toute allocation. Un refus ne consomme aucun ID ; une
  cible de réponse inconnue est rendue avant un sticker refusé.
- Le reste est l'opération de la route, que le seed ne duplique pas : copie figée (`MessageStickerValue`), doublons
  gardés, `sticker_items` sur tous les chemins, lisibles sans `MESSAGE_CONTENT`, `Forwarded.Stickers`. Le contrôle de
  vide d'`EditMessage` compte les stickers que le message garde (`stickersAfterEdit`) : le geste
  `EditMessage(messageId, "")` sur un message à stickers passe donc, et aucun geste du seed n'ajoute ni ne retire un
  sticker.
- Un message tient aussi par ses stickers, ce que dit le message d'`EmptyMessage` de `SeedGuard.Describe`.
- Par REST, l'appelant `Bot` a toujours le bot pour auteur : la règle du bot.
- Un message seedé du bot avec `Components` classiques et des stickers est accepté (la route l'accepte aussi).

**Tests** : `Facade/SeedMessageStickersTests` (stickers relus par un vrai `RestClient`, ordre et doublons, règle par
auteur, salons privés avec et sans le bot, chaque refus sans ID consommé et son message, les arguments avant l'état,
copie figée, combinaisons avec `Pinned`, `ReplyTo` et des composants), `Facade/SeedMessageStickersGatewayTests`
(`MESSAGE_CREATE` par un vrai `GatewayClient`, rien pour une guilde sans le bot), `State/MessageStateTests` (règle par
auteur et par appelant).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (`StickerIds`, trois au plus, règle par auteur, refus en `InvalidOperationException`) | décision à valider | UR-183 |
| un tiers envoie un sticker d'une autre guilde, ou un sticker de guilde en salon privé ; le bot le reçoit en `sticker_items` (`id`, `name`, `format_type`) comme un sticker de la guilde | hypothèse (docs de l'API muettes sur ce qu'un utilisateur envoie) | UR-184 |
| ID répété gardé ; copie figée après renommage ou suppression | hypothèse (règles de l'opération) | UR-179, UR-180 |

### DM refusés par un utilisateur

Décision : [amendement 04S de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04s--utilisateur-qui-refuse-les-dm-du-bot)
(statut « Proposé »). Un geste du seed, un booléen par utilisateur, un refus de plus dans `CreateMessage`.

**Surface publique** : `DiscordSeed.SetAcceptsDirectMessages(ulong userId, bool accepts)`, qui délègue à
`SeedGuard.SetAcceptsDirectMessages(fake, userId, accepts)`.

| Étape | Refus |
| --- | --- |
| `fake.ThrowIfDisposed()` | `ObjectDisposedException` |
| `userId == fake.ApplicationId` | `ArgumentException`, `userId` : « The bot does not send direct messages to itself: pass another user. » |
| `State.SetAcceptsDirectMessages(userId, accepts)` rend `UnknownUser` | `InvalidOperationException` par `SeedGuard.Unwrap` (description générique de l'utilisateur absent) |

**État** :

- `UserEntity.RefusesBotDirectMessages` (`bool`, faux à la création). Il n'entre ni dans `UserSnapshot` ni dans un DTO : rien
  ne l'écrit sur le fil.
- `SetAcceptsDirectMessages(userId, accepts)` (`FakeDiscordState.Users.cs`), sans `StateCaller` : le seed seul l'appelle, comme
  `GetOrCreateUserDmChannel`. Sous le verrou : `UnknownUser`, sinon la valeur est écrite. **Aucun fait**, aucun numéro de
  changement, ni horloge ni ID, que la valeur change ou non. Le bot n'y est pas refusé (le seed l'a déjà fait).
- `StateFailureKind.CannotSendMessagesToUser`, **distinct** de `CannotMessageUser` (le 400 de l'ouverture d'un DM avec un bot) :
  `DiscordError.FromStateFailure` le rend par `DiscordError.CannotSendMessagesToUser()` (403 `50007`
  « Cannot send messages to this user »).
- **`CreateMessage`** : le refus vaut pour `caller == StateCaller.Bot`, dans un salon de type DM (1) dont le bot fait partie
  (`!BotAbsent`) et dont l'unique destinataire a `RefusesBotDirectMessages`. Place : après l'accès au salon,
  `CannotSendInNonTextChannel`, l'auteur et `NotChannelRecipient` ; **avant** le nonce imposé (un doublon de nonce ne rend donc pas
  l'ancien message), la référence d'une réponse, `ResolveForward`, les stickers, les pins et toute allocation. Le corps est déjà
  jugé par le validateur de la route (`50035`, `50006`) : le refus le suit. `ResourceId` = l'ID du destinataire.
- **Non jugés** : `StateCaller.Fixture` (seed, message du bot compris) ; un group DM ; un salon `BotAbsent` (déjà `50001`) ;
  `GetOrCreateDmChannel` (l'ouverture réussit, le salon est créé ou retrouvé) ; `ListMessages`, `GetMessage`, `EditMessage`,
  `DeleteMessage`, `AddReaction`, `PinMessage` (et son message système), `TriggerTyping`, le message de résultat d'un sondage ;
  les messages d'une interaction (`CreateResponseUnderLock`, `CreateInteractionFollowup`, `ApplyInteractionEditUnderLock`,
  `UpdateSourceMessageUnderLock`), qui ne passent pas par `CreateMessage`.
- Le pipeline ne change pas : un salon privé n'a pas de permission de route, et la tentative entre au journal avec son 403. Une
  règle `Intercept` de la route est consommée avant le refus, comme pour tout refus d'état.

**Tests** : `Rest/Messages/DirectMessageRefusalTests` (par un vrai `RestClient` : ouverture réussie ; 403 `50007` pour un
message, une réponse, un forward et un doublon de nonce, rien d'écrit, d'ID consommé ni de `MESSAGE_CREATE` ; corps invalide
jugé d'abord ; édition, suppression, réaction, pin et saisie acceptés ; envoi rétabli dans le même salon),
`Facade/SeedDirectMessagesTests` (arguments, utilisateur inconnu, aucun fait ni entrée de journal, messages seedés),
`Interactions/DirectMessageRefusalInteractionTests` (callback 4, followup et édition acceptés), `State/MessageStateTests`
(`Fixture` et group DM non jugés).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (un geste, par utilisateur, sans option de création) | décision à valider | UR-229 |
| l'ouverture du DM réussit pour un utilisateur qui refuse ; l'envoi rend 403 `50007` | code documenté ; lieu et statut : hypothèse (rapports de tiers) | UR-230 |
| refus après la forme du corps, avant le nonce et la référence | hypothèse | UR-230 |
| édition, suppression, réaction, pin et saisie non refusés ; écritures par jeton d'interaction non refusées | hypothèse | UR-230 |
| `50278` jamais produit ; group DM non concerné | décision (aucune source sur leur emploi) | UR-230 |

### Invitations par le seed

Décision : [amendement 04H de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04h--invitations-par-le-seed)
(statut « Proposé »), livré par M4-REST-03D (état, seed) et M4-REST-03E (`uses` d'`INVITE_CREATE`). L'état des invitations :
« Invitations », plus haut.

**Surface publique** :

```csharp
// Seed/SeededInviteOptions.cs
public sealed class SeededInviteOptions { MaxAge; MaxUses; Uses; Temporary; CreatedAt; }   // five init-only properties

// SeededTextChannel, SeededVoiceChannel, SeededForumChannel
public string Invite(ulong inviterId, SeededInviteOptions? options = null);
// SeededMemberOptions
public string? InviteCode { get; init; }
// SeededGuild
public void DeleteInvite(string code);
```

`SeededCategory`, `SeededThread` et `SeededDMChannel` n'ont pas la méthode : la route n'y crée pas d'invitation.

**`SeedGuard.CreateInvite(fake, channelId, inviterId, options)`**, arguments avant l'état (un seul refus rendu, `paramName`
`options`) :

| Cas | Refus | Message |
| --- | --- | --- |
| `MaxAge` négatif, non entier en secondes ou au-delà de `FakeDiscordState.MaxInviteMaxAge` | `ArgumentOutOfRangeException` | « An invite lasts a whole number of seconds, from 0 (it never expires) to 5184000. » |
| `MaxUses` hors de 0 à `MaxInviteMaxUses` | `ArgumentOutOfRangeException` | « An invite is limited to 100 uses at most; 0 means unlimited. » |
| `Uses` négatif | `ArgumentOutOfRangeException` | « An invite cannot have been used a negative number of times. » |
| `MaxUses > 0` et `Uses >= MaxUses` | `ArgumentException` | « An invite used {uses} times out of {maxUses} no longer exists: seed fewer uses, then let a member join through it. » |

Puis `fake.ThrowIfDisposed()` et `CreateChannelInvite(StateCaller.Fixture, …)`. `MaxAge` nul vaut `DefaultInviteMaxAge`.

**État** (`State/Invites.cs`, `FakeDiscordState.Invites.cs`) :

- `CreateInviteInput` porte `Uses` (0 par défaut) et `CreatedAt` (rangé en UTC ; nul = l'horloge), que seul le seed donne.
  Le seed passe `Unique: true` : jamais de réutilisation. `IsSimilarInvite` ne distingue pas l'origine : un `POST` du bot
  sans `unique` peut rendre une invitation seedée **du bot**, de mêmes réglages et encore utilisable.
- `CreateChannelInvite` : l'inviteur inconnu ⇒ `UnknownUser`, pour tout appelant, après le salon et avant la cible (par REST
  c'est toujours le bot : inatteignable). Une invitation déjà échue (`now >= InviteEntity.ExpiryOf(createdAt, maxAge)`) ⇒
  `StateFailureKind.InviteAlreadyExpired`, propre au seed, sans fabrique `DiscordError`, avant toute allocation ; message du
  seed (culture invariante) : « An invite created at {createdAt:O} that lasts {maxAge} seconds is already expired at the clock
  of this fake. ». Un `CreatedAt` **postérieur** à l'horloge est accepté, sans contrôle : `created_at` le rend tel quel et
  `ExpiresAt` court depuis lui. Le code vient de `NextInviteCode(now)` : **un ID du générateur est consommé**, comme par la
  route. `Fixture` saute les permissions ; les refus de type de `ResolveInvitableChannel` restent pour tout appelant.
- **Adhésion par une invitation** : `AddMemberInput` et `MemberFixture` (l'entrée de `CreateUserAndMember`) portent
  `InviteCode`. Contrôle commun, `CheckJoinInviteUnderLock`, sous le verrou, **après** les refus existants (accès,
  `UnknownUser`, `UserBanned`, `MemberAlreadyExists`, rôles, administrateur en timeout) et avant toute écriture ou
  allocation : `PurgeExpiredInvitesUnderLock(now)`, puis invitation absente ou d'une autre guilde ⇒ `UnknownInvite`,
  puis les rôles de l'invitation ajoutés à ceux de l'adhésion (ci-dessous), et l'administrateur en timeout rejugé sur
  l'union (`MissingPermissions`).
  Écriture, dans le commit de l'adhésion, par `UseInviteUnderLock` : `Uses + 1` ; si `MaxUses > 0` et `Uses >= MaxUses`,
  l'invitation sort de `_invites`. Faits, dans l'ordre : `UserCreated` (utilisateur nouveau), `InviteDeleted` (épuisement
  seulement, avec le `Uses` final), `MemberAdded`. Aucune route ne passe `InviteCode`. `MemberEntity` ne garde pas le code :
  `source_invite_code`, `join_source_type` et `inviter_id` de `POST /guilds/{guild_id}/members-search` n'en dépendent pas.
  `Uses` plafonne à `int.MaxValue`.
- **Rôles d'une invitation.** Le membre reçoit les `role_ids` de l'invitation (`channel.mdx`, « Create Channel
  Invite ») : ceux de `SeededMemberOptions.RoleIds` d'abord, puis ceux de `GrantableRolesUnderLock` qu'il n'a pas déjà. Il
  naît avec : `MemberAdded`, donc `GUILD_MEMBER_ADD`, les porte, sans `MemberUpdated`. La hiérarchie du bot et les
  permissions de l'inviteur ne sont pas rejugées à l'adhésion. Seule la route pose des rôles :
  `SeededInviteOptions` n'en a pas.
- **`DeleteInvite`** reçoit la guilde attendue du seed (`expectedGuildId`, nul par REST) : invitation d'une autre guilde ⇒
  `UnknownInvite`. `Fixture` passe l'accès et la permission.

**Seed, côté membre et révocation** :

| Cas | Type | Message |
| --- | --- | --- |
| `InviteCode` vide | `ArgumentException`, `options` | « An invite code is not empty: leave InviteCode null for a member who joins without an invite. » |
| `InviteCode` donné pour le bot (`Member(discord.ApplicationId, options)`) | `ArgumentException`, `options` | « The bot does not join a guild through an invite: leave InviteCode null. » |
| `UnknownInvite` à l'adhésion ou à `DeleteInvite` | `InvalidOperationException` | « Invite '{code}' is not a live invite of guild {guildId}: it does not exist, belongs to another guild, has expired or was used up. » |
| `DeleteInvite(null)` | `ArgumentNullException` | — |

Un refus à l'adhésion ne crée ni utilisateur ni membre et ne consomme aucun ID.

**Lectures et Gateway** : `uses` réel dans `GET /channels/{channel_id}/invites` et `GET /guilds/{guild_id}/invites` (masqué
sans `MANAGE_GUILD`) ; `approximate_member_count` suit l'adhésion. `InviteDeleted` passe par la règle de
permission existante (« Ce que la Gateway dit au bot »), sans code Gateway. `InviteCreated` porte le `Uses` réel, mais
`INVITE_CREATE` écrit toujours 0, même pour une invitation seedée déjà utilisée (`gateway-events.mdx` : « always will be 0 » ;
[`gateway.md`](gateway.md), « Invitations »).

**Tests** : `Facade/SeedInviteTests` (réglages relus par un vrai `RestClient`, bornes, refus),
`Facade/SeedInviteJoinTests` (`uses`, épuisement, refus d'adhésion), `Facade/SeedInviteGatewayTests` (vrai
`GatewayClient` : `uses` à 0, ordre à l'épuisement, intents, permission), `State/InviteStateTests` (faits, atomicité, `CreatedAt` futur ou extrême).

| Règle | Statut | Point |
| --- | --- | --- |
| forme de l'API (poignées de salon, code rendu, `InviteCode` d'un membre, `DeleteInvite` sur la guilde) | décision à valider | UR-229 |
| la dernière utilisation supprime l'invitation et envoie `INVITE_DELETE` | hypothèse (rapports de tiers, docs muettes) | UR-230 |
| `INVITE_DELETE` avant `GUILD_MEMBER_ADD` | hypothèse | UR-230 |
| le membre qui entre reçoit les rôles de l'invitation | documenté (`channel.mdx`, « Create Channel Invite ») | — |
| `GUILD_MEMBER_ADD` porte déjà ces rôles, sans `GUILD_MEMBER_UPDATE` | hypothèse | UR-230 |
| un rôle supprimé depuis est ignoré ; la hiérarchie n'est pas rejugée à l'adhésion | hypothèse | UR-230 |
| deux invitations aux rôles différents ne sont pas « similaires » | hypothèse | UR-230 |
| un rôle géré de `role_ids` que la hiérarchie laisse passer (le bot a un rôle plus haut) est écarté sans refus ; un rôle d'une autre guilde est ignoré comme un ID inconnu | hypothèse | UR-230 |
| `roles` de l'objet invitation : absent sans rôle, rôles supprimés retirés, rendu aussi sans `MANAGE_GUILD` | champ documenté (`invite.mdx`) ; ces trois points : hypothèses | UR-230 |
| `uses` d'`INVITE_CREATE` vaut toujours 0, même pour une invitation seedée déjà utilisée | documenté (`gateway-events.mdx`, « Invites ») | — |
| `CreatedAt` postérieur à l'horloge accepté | décision | — |
| l'adhésion ne garde pas l'invitation : `source_invite_code` reste `null` | décision (source d'adhésion non modélisée) | — |
| bornes de la route appliquées au seed, dont `max_age` ≤ 5184000 | hypothèse héritée de la route | UR-088 |
| `temporary` rendu, jamais appliqué | décision (aucune connexion d'utilisateur n'est modélisée) | — |

## Permissions

Décision : [ADR 0019](../adr/0019-permissions.md) (proposée). **Livré** : le calcul, le rôle géré du bot
et sa protection, l'accès au salon, le filtre de la liste des salons et les permissions des pins et de la saisie
(M4-REST-05A) ; la hiérarchie, « n'accorder que ce qu'on a » et les permissions des rôles, des membres et des bans
(M4-REST-05B) ; les permissions des réactions, des réglages de guilde, des emojis, des stickers et des webhooks
(M4-REST-05D) ; les overwrites de salon, `MANAGE_CHANNELS` et le lot de positions de salons (M4-REST-05C) ; les
permissions des messages et le filtre des mentions du bot (M1-REST-03C, « Permissions des routes de messages » et
« Permissions de mention ») ; ce que la Gateway dit au bot selon ce qu'il voit et peut (M4-REST-05E). Réponses
REST et hypothèses : [`rest-validation.md`](rest-validation.md), « Permissions » ; déclaration par liaison :
[`rest-pipeline.md`](rest-pipeline.md), « Permission d'une route ».

### Calcul

Le calcul est dans `FakeDiscordState.Permissions.cs`, seul endroit qui combine des bits ; `GuildAccess` en reçoit une
fonction (`IsAccessibleToBotUnderLock`) pour juger l'accès au salon, sans le recopier. Tout s'appelle sous le verrou.

| Fonction | Rend |
| --- | --- |
| `GuildPermissionsUnderLock(guild, member)` | `AllPermissions` pour le propriétaire stocké ; sinon l'OU d'`@everyone` et des rôles, `AllPermissions` si `ADMINISTRATOR` ; puis le timeout |
| `ChannelPermissionsUnderLock(guild, channel, member)` | valeur **calculée** du salon, celle qui est rendue. `AllPermissions` pour le propriétaire et l'administrateur ; sinon, sur l'OU des rôles, l'overwrite d'`@everyone` (retire `deny`, puis ajoute `allow`), l'OU des `deny` puis l'OU des `allow` des overwrites de ses rôles, l'overwrite du membre ; puis le timeout. La liste de la catégorie n'est jamais lue. Le bit `ADMINISTRATOR` d'un overwrite reste dans la valeur et ne dispense de rien |
| `BotChannelPermissionsUnderLock(guild, channel)` | la valeur calculée du bot, `null` s'il n'est pas membre |
| `EffectivePermissionsUnderLock(guild, channel, member)` | valeur **appliquée** : la calculée, puis les implicites (tableau suivant) ; `channel` nul = `GuildPermissionsUnderLock` |

- **Timeout** : `MemberEntity.CommunicationDisabledUntil` strictement après `ReadClock()`, et le membre n'est ni
  propriétaire ni administrateur ⇒ `& (VIEW_CHANNEL | READ_MESSAGE_HISTORY)`. Appliqué à la valeur calculée, donc rendu
  (hypothèse H8). L'horloge n'est lue que si le membre a une échéance.
- **Implicites**, dans cet ordre, valeur appliquée seulement :

  | Condition | Effet |
  | --- | --- |
  | `VIEW_CHANNEL` absent | 0 |
  | salon vocal ou stage, `CONNECT` absent | il ne reste que `VIEW_CHANNEL` |
  | `SEND_MESSAGES` absent | retire `MENTION_EVERYONE`, `SEND_TTS_MESSAGES`, `ATTACH_FILES`, `EMBED_LINKS` |

- **Lecteurs** : `InvocationPermissionsUnderLock` (`User`, `App`, `ChannelApp`) et les membres et salons résolus
  prennent la valeur calculée du salon de l'interaction, ou du salon résolu ; `CurrentUserGuildOf` prend
  `GuildPermissionsUnderLock`. `BotDmPermissions`, `PrivateChannelPermissions`, `ResponsePermissions` et
  `InstalledApplicationPermissionsUnderLock` sont des règles à part (« Installations d'une interaction ») ; la dernière
  applique au salon le seul overwrite d'`@everyone` (hypothèse) et rend la valeur entière, que
  `InvocationPermissionsUnderLock` réduit aux permissions d'une réponse et où `MaySendTtsUnderLock` lit le bit du `tts`.
- **Qui est administrateur** : `HasAdministratorUnderLock` ne lit que les rôles. `IsOwnerOrAdministrator` (avec le
  propriétaire) juge le refus d'un timeout et la visibilité d'une commande (`HiddenCommandMessageUnderLock`), qui retire
  aussi `ADMINISTRATOR` des permissions comparées à `default_member_permissions` : le bit qu'un overwrite de salon
  accorde ne dispense pas de la visibilité (`permissions.mdx`) ; qu'il ne satisfasse pas non plus un
  `default_member_permissions` qui demande `ADMINISTRATOR` (`"8"`) est une **hypothèse (UR-212, étape 8)**.
- Un fil lit les overwrites de son parent (« Fils », « Fil vu et permissions »).

### Rôle du bot

- **Modèle** : `RoleEntity.BotId` (`ulong?`, rendu `tags.bot_id` par `RoleWire.ToRole`, `tags` absent sinon) ;
  `GuildEntity.BotRoleId` (`ulong?`) ; `CreateGuildInput.BotPermissions` (`ulong`) ; constante
  `BotRolePosition = MaxRolesPerGuild - 1` (249).
- **`CreateGuild`** : avec `WithBot` et `BotPermissions != 0`, l'ID du rôle est résolu après celui du propriétaire
  synthétique (ou après celui de la guilde avec `OwnerId`), avant toute écriture ; `AddBotRoleUnderLock` crée le rôle
  (`Name` = nom d'utilisateur du bot, `Managed`, `BotId`, `Position = BotRolePosition`, les bits donnés, ni couleur ni
  `hoist`), qui entre dans `RoleIds` après `@everyone` et dans les `RoleIds` du membre bot. `GuildCreation.BotRole` porte
  le rôle ; aucun fait de plus que ceux de la guilde. `BotPermissions == 0` ou `WithBot` faux : chemin d'avant, aucune allocation. Le rôle compte dans
  `MaxRolesPerGuild` : 248 autres rôles au plus (observé, UR-024 : rôles gérés compris dans les 250).
- **`DefaultEveryonePermissions`** = `1126971605503553` : la valeur historique `1071698660929` plus `USE_EXTERNAL_APPS`
  (bit 50 ; `change-log.mdx` : « enabled for servers by default »), pour toute guilde seedée, quel que soit
  `botPermissions`. Les autres bits absents attendent l'observation de H14.
- **Pile du seed** (`SeededRolePositionUnderLock`, appelant `Fixture`, sans `Position`) : `1 + max` des positions
  **inférieures à** `BotRolePosition`, que la guilde ait ou non un rôle du bot. Avec `CreateRoleInput.AboveBot` :
  `1 + max(BotRolePosition, max des positions)`. La route REST garde la position 1 (UR-024).
- **Départ du bot** (`RemoveGuildMember` par le seed, `LeaveGuild`) : `RemoveBotRoleUnderLock` retire le rôle géré de
  `RoleIds`, de `_roles` et des emojis qui lui étaient réservés dans le même commit, sans fait propre (le bot ne voit
  plus la guilde) ; `GuildEntity.BotRoleId` redevient nul. Ses overwrites partent avec lui, sans `ChannelUpdated` ;
  l'overwrite qui nomme le bot reste, comme celui de tout membre parti. Un
  retour par `guild.Member(discord.ApplicationId, options)` est une adhésion ordinaire, sans rôle géré.
- **Seed** : `DiscordSeed.Guild(…, botPermissions)` ; `SeededRoleOptions.AboveBot`. `SeededGuild.BotRoleId` est une
  valeur de la poignée, fixée à la création comme `OwnerId` et **jamais relue dans l'état** : après le départ du bot elle
  nomme un rôle qui n'existe plus, comme toute poignée d'une ressource supprimée (seul `GuildEntity.BotRoleId` suit
  l'état). `SetRolePermissions(guild.BotRoleId.Value, …)` passe par `UpdateGuildRole` en `Fixture`, rôle géré compris.
- **Le rôle géré ne quitte pas le bot par le seed** : `UpdateGuildMember` en `Fixture` sur le bot ajoute
  `GuildEntity.BotRoleId` à la liste reçue s'il n'y est pas, avant de comparer : `guild.SetMemberRoles(bot, [mods])`
  donne `[rôle géré, mods]`, `SetMemberRoles(bot, [])` ne change rien et ne publie rien. Donné à un **autre** membre
  (`SetMemberRoles`, `SeededMemberOptions.RoleIds`) : `InvalidOperationException`, rien d'écrit (« Role {id} is the
  managed role of the bot. »). Aucun autre geste du seed ne porte une liste de rôles pour le bot : `guild.Member(bot,
  options)` n'a lieu que sans rôle géré.
- **Le rôle géré est protégé de l'appelant `Bot`** : sans cela `GuildEntity.BotRoleId` désignerait un rôle supprimé, ou
  le bot perdrait ses permissions par une route. `StateFailureKind.ManagedRole` (403 `50013`, H5), rien d'écrit, pour :
  sa suppression (`DeleteGuildRole`) ; son don ou son retrait par `PUT` et `DELETE
  …/members/{user_id}/roles/{role_id}`, même quand rien ne changerait ; un `roles` de `PATCH …/members/{user_id}` qui
  l'ajoute à un membre ou le retire au bot. Pour `PATCH …/members/{bot}` : `roles` qui omet le rôle géré le **retire**,
  donc refus ; `roles` qui le contient ne l'ajoute ni ne le retire, il n'est pas jugé ; `roles` absent, rien. Ces refus
  ne dépendent d'aucune permission calculée. Sa **modification** suit la hiérarchie comme celle d'un autre rôle : le bot
  ne modifie pas son propre rôle le plus haut.
- **Tests** : un test qui décrit un bot sans permissions (il lit ses permissions, compte les rôles d'une guilde, le met
  en timeout par le seed) crée la guilde avec `botPermissions: 0` ; le rôle du bot occupe une place dans la limite de
  250 rôles et consomme un ID après celui du propriétaire.

### Application

`Fixture` n'est jamais jugé. Pour `Bot`, dans une guilde dont il est membre :

| Contrôle | Fonction | Refus |
| --- | --- | --- |
| Accès au salon | `GuildAccess`, après l'adhésion, pour un salon de guilde : `IsAccessibleToBotUnderLock(channel)` faux | `MissingAccess` |
| Permission de la route | `CheckPermissionsUnderLock(caller, guild, channel, required)` : `required` (`All` ou `Any`) satisfait par la valeur appliquée ; `CheckChannelPermissionsUnderLock` pour un salon résolu (un salon privé n'a aucune permission) | `MissingPermissions` |
| Conditionnelle | même fonction, appelée par l'opération quand le champ est envoyé ou que la cible la demande (`CheckMemberUpdateUnderLock`, familles de 05D ; `permission_overwrites` et lot de positions, « Overwrites ») | `MissingPermissions` (`MissingAccess` pour un `parent_id` du lot de positions) |
| Hiérarchie | `CheckRoleBelowBotUnderLock`, `CheckMemberBelowBotUnderLock` | `MissingPermissions` (`RolePositionForbidden` pour le lot de positions de rôles) |
| N'accorder que ce qu'on a | `CheckGrantedBits` | `MissingPermissions` |

- Les bits exigés par route sont des constantes `RequiredPermissions` de `State/RoutePermissions.cs` (`None`,
  `ReadHistory`, `SendMessage`, `ManageMessages`, `PinMessage`, `TriggerTyping`, `ManageRoles`, `ManageChannels`, `AddMember`, `KickMember`, `ReadBans`, `BanMember`,
  `BulkBan`, `AddReaction`, `ModerateReactions`, `ModifyGuild`, `CreateExpression`, `ManageWebhooks` ; les
  conditionnelles sont privées à leur opération), lues par la liaison **et** par l'opération d'état : une seule
  définition. Les lectures de portée (`ResolveChannelScope`, `ResolveGuildScope`) prennent ces bits et jugent accès à la
  guilde, accès au salon, permission ; l'opération rejuge sous son verrou, dans le même ordre, puis cherche sa cible.
  `TryGetMessage` prend les bits (pin et dépin) et les juge après l'accès et avant le message.
- **Vu et accessible : deux notions**, lues sur la valeur **calculée** du bot :

  | Notion | Vrai si | Sert à |
  | --- | --- | --- |
  | Vu (`IsViewedUnderLock`) | `VIEW_CHANNEL` ; **ou** le bot a un état vocal dans ce salon ; **ou** le salon est une catégorie dont un enfant est vu (`permissions.mdx`, « Channel Visibility » ; `channel.mdx`, « Obfuscated Channels ») | `ListGuildChannels` ; le « salon vu » d'une entrée `parent_id` du lot de positions ; `IsUnseenByBotUnderLock` : forme masquée et silence côté Gateway |
  | Accessible (`IsAccessibleToBotUnderLock`) | vu **et**, pour un salon vocal ou un stage, `CONNECT` ou un état vocal du bot dans ce salon | `GuildAccess` : toute route sous `/channels/{channel_id}` (`MissingAccess`, H9) |

  Un salon vocal verrouillé (`VIEW_CHANNEL` sans `CONNECT`) est donc **listé**, avec sa catégorie, et ses routes
  répondent `50001`. Une catégorie vue par un enfant, ou le salon vocal où le bot est connecté sans `VIEW_CHANNEL`, sont
  accessibles sans que la valeur appliquée s'élargisse : `GET /channels/{channel_id}` répond 200, une route qui exige
  une permission répond `MissingPermissions`. `CONNECT` est jugé pour toute route d'un salon vocal ou d'un stage,
  gestion comprise (`permissions.mdx` : son refus retire aussi `MANAGE_CHANNELS`) ; `SET_VOICE_CHANNEL_STATUS` d'un
  membre connecté fait exception, à traiter avec sa route.
- **Accès au salon et filtre de la liste** vont ensemble : `GuildAccess` juge toutes les routes de salon (il n'est pas
  dans les liaisons) et `ListGuildChannels(Bot)` omet un salon non vu. Les deux suivent le calcul : un overwrite qui
  retire `VIEW_CHANNEL` sort le salon de la liste et ferme ses routes, un overwrite qui ne retire que `CONNECT` le
  laisse listé.
- **Lectures sans refus** : sans `READ_MESSAGE_HISTORY`, la liste des pins rend une page vide (`message.mdx`) ; c'est
  une règle de l'opération, pas une permission de route. `ListMessages` rend de même une liste vide.
- **Texte d'un message** : `ChannelWritePermissionsUnderLock(caller, channel)` (`FakeDiscordState.Permissions.cs`) dit
  si ce que l'appelant écrit garde `@everyone`, `@here`, les rôles non `mentionable` et les emojis d'une autre guilde ;
  un filtre, jamais un refus.
- **Règles de tout appelant**, en `MissingPermissions`, à côté de la hiérarchie : le propriétaire ne sort pas (kick,
  ban), le bot n'est pas banni (`CannotBeBanned` : le ban laisserait derrière lui son rôle géré et l'installation), ni le
  propriétaire ni un administrateur ne sont mis en timeout. `SeedGuard` traduit les refus du propriétaire ; l'appelant
  `Fixture` n'en rencontre pas d'autre.
- **Rôle géré, appelant `Bot`** : suppression, don et retrait refusés (« Rôle du bot ») ; modification selon la
  hiérarchie.

#### Hiérarchie

- **Rang** (`RankOf(guild, role, position?)`) : `(Position, IsRole, ulong.MaxValue - Id)`, comparé comme un tuple : la
  plus grande position, puis le plus petit ID ; `IsRole`, faux pour le seul `@everyone`, le met sous tout autre rôle
  quelle que soit sa position. `HighestRoleUnderLock(guild, member)` est le rang le plus haut de ses rôles, celui
  d'`@everyone` sans rôle.
- **`IsBelowUnderLock(guild, actor, rank)`** : vrai si l'acteur est le propriétaire, sinon si `rank` est strictement sous
  `HighestRoleUnderLock(actor)`. `ADMINISTRATOR` ne joue pas, et le timeout ne change rien au rang.
- **`CheckRoleBelowBotUnderLock(caller, guild, role, position?)`** et **`CheckMemberBelowBotUnderLock(caller, guild,
  member)`** : `null` pour `Fixture` ; la seconde refuse aussi le propriétaire, qui n'est sous personne, et le bot
  lui-même, propriétaire ou non. Un administrateur sous un rôle `AboveBot` ne touche ni à ce rôle ni à son porteur.
- **Seuls les rôles donnés ou retirés** sont jugés par `roles` d'un `PATCH` de membre et par les routes `…/roles/{role_id}`,
  pas le rang du membre qui les reçoit.
- **Permissions d'un `PATCH` de membre** (`CheckMemberUpdateUnderLock`), après le membre et les rôles, avant le timeout et
  la voix : table de [`rest-validation.md`](rest-validation.md), « Permission par route ».
- **Droits vocaux et salon** : `mute`, `deaf` et la déconnexion sont jugés dans le salon vocal **actuel** du membre
  (hypothèse), dans la guilde pour un membre qui n'est pas en vocal. La valeur est l'**effective**, comme partout : sans
  `VIEW_CHANNEL` ou sans `CONNECT` dans ce salon, le bot n'y a ni `MUTE_MEMBERS`, ni `DEAFEN_MEMBERS`, ni
  `MOVE_MEMBERS`. Un déplacement est jugé dans le salon **d'arrivée** seul (`MOVE_MEMBERS` et `CONNECT`, hypothèse) ;
  le salon quitté ne compte pas. HO10 de [`rest-validation.md`](rest-validation.md).

- **`UpdateRolePositions`, appelant `Bot`** : après l'accès et `MANAGE_ROLES`, le lot est jugé **entrée par
  entrée, dans l'ordre du tableau**, et le premier refus est rendu, rien n'étant écrit : (1) l'entrée d'`@everyone` est
  ignorée, avant tout autre contrôle (observé : 200, UR-024, 1) ; (2) rôle inconnu ⇒ `UnknownRole` ; (3) le rôle, puis
  sa position d'arrivée, strictement sous le rang du bot, sinon `RolePositionForbidden`, traduit en **400** `50013`
  (observé, UR-024, 4 : `[{connu, 2}, {inconnu, 1}]` ⇒ 400 `50013`, non `10011`). Un `StateFailureKind` propre, parce
  que `MissingPermissions` se traduit en 403. À confirmer (UR-024, reste 4) : l'observation ne dit pas si l'existence de
  l'entrée précède sa hiérarchie, ni ce que répond un ID inconnu cité **avant** un rôle hors d'atteinte.
- **N'accorder que ce qu'on a** : `CheckGrantedBits(caller, granted, held, resourceId)` refuse les bits de `granted`
  absents de `held`, sauf pour `Fixture` et pour une base qui a `ADMINISTRATOR` (code : H16). `UpdateGuildRole` lui passe
  les bits **ajoutés**, `CreateRole` les bits demandés (pas les permissions héritées d'`@everyone`), avec pour base
  `GuildPermissionsUnderLock(bot)`. L'appelant choisit la base ; celle d'un overwrite est ci-dessous.
- **Webhooks** : `ListChannelWebhooks`, `CreateWebhook` et `ListGuildWebhooks` jugent `MANAGE_WEBHOOKS`, la constante
  que déclare leur liaison (salon, ou guilde pour la liste de guilde). `ModifyWebhook` et `DeleteWebhook`, sans portée,
  la jugent dans le salon du webhook, après `UnknownWebhook` et l'accès à la guilde (H20) ;
  `ModifyWebhook` qui déplace la juge aussi dans le salon d'arrivée (`ResolveWebhookChannel`, après son accès et avant
  son type, H20). `GetWebhook` ne la juge pas : l'application qui possède le webhook en est dispensée
  (`webhook.mdx`), et tout webhook du fake est celui de son application. Les opérations `…ByToken` et d'exécution ne
  jugent rien.
- **Réglages, emojis, stickers, réactions** : `UpdateGuild` juge `ModifyGuild` après l'accès ; les autres familles
  sont décrites avec leurs opérations (« Réactions avec un emoji personnalisé », « Emojis et stickers »).

### Overwrites

`State/FakeDiscordState.Overwrites.cs` écrit les listes, `State/FakeDiscordState.Permissions.cs` les lit
(`ChannelPermissionsUnderLock`).

- **Modèle** : `ChannelEntity.Overwrites` (`ImmutableArray<PermissionOverwriteValue>`, ordre d'insertion, une entrée par
  cible ; `PermissionOverwriteValue(TargetId, Kind, Allow, Deny)`, `Kind` : `Role` 0, `Member` 1), copie immuable dans
  `ChannelSnapshot.Overwrites`, `MaxChannelOverwrites = 1000`. Salons de guilde seulement, catégories comprises.
- **Entrées** (`State/Inputs.cs`) : `PermissionOverwriteInput(TargetId, Kind?, Allow, Deny)`. Sans `Kind`, un rôle de la
  guilde est un rôle, tout autre ID un utilisateur. `CreateGuildChannelInput.Overwrites` et
  `UpdateChannelInput.Overwrites` portent la liste entière : `null` = non envoyée, vide = aucun overwrite.
- **Opérations** : `SetChannelOverwrite(caller, channelId, PermissionOverwriteInput)` (remplace ou ajoute) et
  `DeleteChannelOverwrite(caller, channelId, targetId)`. Ordre commun : accès au salon (`10003`, `50001`), salon privé
  (`CannotExecuteInDm`, hypothèse), `MANAGE_ROLES` dans le salon. Puis, pour l'écriture, cible, « n'accorder que ce
  qu'on a », 1 001ᵉ entrée (`MaxChannelOverwrites` ; remplacer reste permis) ; pour la suppression, `UnknownOverwrite`
  (aucun bit jugé).
- **Cible** (`ResolveOverwriteTargetUnderLock`) : un rôle de la guilde, `@everyone` compris (sinon `UnknownRole`), ou un
  utilisateur du fake, membre ou non (sinon `UnknownUser`).
- **Naissance** : liste du corps ; sinon copie de celle de la catégorie (`InheritedOverwritesUnderLock`) ; sinon vide.
  Le seed passe par la même opération.
- **Synchronisation** : toute opération qui écrit la liste d'une catégorie (`PUT`, `DELETE`, `PATCH`, seed) compare,
  **avant** d'écrire, la liste de chaque enfant à celle de la catégorie (`SyncedChildrenUnderLock` : mêmes cibles, mêmes
  bits, ordre indifférent) ; les enfants égaux reçoivent la nouvelle liste dans le même commit.
  `ChannelPlacement.LockPermissions` copie la liste de la nouvelle catégorie quand l'entrée change le parent.
- **Retraits** : `DeleteGuildRole` retire l'entrée du rôle de chaque salon de la guilde, dans son commit
  (`RemoveRoleOverwritesUnderLock`) ; le départ du bot fait de même pour son rôle géré, sans fait. L'overwrite d'un
  membre qui part reste.
- **Faits**, dans l'ordre : `ChannelUpdated` du salon visé, puis ceux des enfants synchronisés par ordre de création
  (pour `UpdateChannel`, avant celui de la catégorie rejointe) ; pour un rôle supprimé, les `ChannelUpdated` par ordre de
  création, après les `MemberUpdated` et avant `RoleDeleted` (hypothèse H12). Ne publient rien : un `PUT` qui récrit
  l'entrée stockée à l'identique, et un enfant synchronisé dont la liste ne change pas. `UpdateChannel` garde sa règle :
  tout `PATCH` accepté publie le `ChannelUpdated` du salon, liste inchangée comprise (UR-010).
- **Liste entière** (`ReadOverwritesUnderLock`, appelant `Bot` compris) : **une seule passe**, entrée par entrée dans
  l'ordre du corps : cible (H6), puis « n'accorder que ce qu'on a » ; le premier refus est rendu, rien n'est écrit. Une
  cible inconnue citée après une entrée au bit interdit répond donc `50013`. Chaque entrée se compare à l'entrée
  **stockée** de sa cible, jamais à une entrée précédente du corps ; d'une cible répétée, toutes les occurrences sont
  jugées et la dernière est écrite (HO5). Dans `UpdateChannel`, l'ordre est : accès, `MANAGE_CHANNELS`, `MANAGE_ROLES`
  si la liste est envoyée, type, parent, nom, topic, bitrate, user_limit, puis la liste ; dans `CreateGuildChannel`, la
  liste vient en dernier.
- **« N'accorder que ce qu'on a » dans un overwrite, appelant `Bot`** (ADR 0019, § 5 ; `channel.mdx`, « Edit Channel
  Permissions » et « Modify Channel » ; `guild.mdx`, « Create Guild Channel » ; `change-log.mdx`, 2021-01-22) :
  `CheckOverwriteGrantUnderLock`. Hypothèses HO1 à HO5 : [`rest-validation.md`](rest-validation.md).

  | Pas | Ce qui est lu | Issue |
  | --- | --- | --- |
  | 1. bits jugés | `granted = (allow & ~old.Allow) \| (deny & ~old.Deny)`, où `old` est l'entrée **stockée** de la même cible, `(0, 0)` si elle n'existe pas (HO1) | `granted == 0` : admis |
  | 2. dispense | `GuildPermissionsUnderLock(bot)` porte `ADMINISTRATOR` (elle le porte aussi pour le propriétaire, qui a tout) | admis |
  | 3. exception | une entrée **stockée** du salon, de cible le bot, un de ses rôles ou `@everyone`, porte `MANAGE_ROLES` dans `Allow` (HO3) | admis, quels que soient les bits, **`MANAGE_ROLES` compris** (documenté : `change-log.mdx`, 2021-01-22) |
  | 4. `MANAGE_ROLES` | `granted` porte `MANAGE_ROLES`, accordé ou refusé | `MissingPermissions` (H17) |
  | 5. base | `held = GuildPermissionsUnderLock(bot) \| (ChannelPermissionsUnderLock(guild, parent, bot) & ~ADMINISTRATOR)`, le second terme seulement si le salon a une catégorie ; valeurs **calculées**, sans règle implicite ; la liste du salon lui-même n'est pas lue (HO2) | `granted & ~held != 0` : `MissingPermissions` (H16) ; sinon admis |

  La fonction juge **elle-même** le pas 2, avant le pas 4 : sans cela un administrateur se verrait refuser
  `MANAGE_ROLES`. Elle n'appelle `CheckGrantedBits(caller, granted, held, resourceId)` que pour le **seul pas 5** ; le
  terme de la catégorie y perd `ADMINISTRATOR`, qu'un overwrite ne donne pas, pour que l'aide ne dispense personne à ce
  pas.

  Par écriture : `PUT …/permissions/{overwrite_id}`, une entrée ; `PATCH /channels/{channel_id}` avec
  `permission_overwrites`, chaque entrée du corps face à l'entrée stockée de sa cible, une cible absente du corps
  (retirée) n'étant pas jugée ; avec `parent_id` dans le même corps, `parent` du pas 5 est la catégorie **d'arrivée**
  (aucune pour `null`), les contrôles d'overwrites venant après `CheckParent` dans l'ordre d'`UpdateChannel` (HO4), et
  le pas 3 lit toujours la liste stockée du salon ; `POST /guilds/{guild_id}/channels` avec `permission_overwrites`,
  `old = (0, 0)`, **sans pas 3** (aucun salon n'existe ; « only possible for guild administrators », `guild.mdx`) et
  avec `held = GuildPermissionsUnderLock(bot)` seul, même si `parent_id` est envoyé (« only permissions your bot has
  in the guild »). Jamais jugés : la liste copiée de la catégorie à la naissance, les enfants synchronisés, la copie
  de `lock_permissions` (qui exige `MANAGE_ROLES`, H18), `Fixture`.
- **`UpdateChannelPositions`, appelant `Bot`** : aucune permission déclarée, les droits sont jugés **par entrée**, dans
  l'ordre du tableau, après le contrôle `40009` (`guild.mdx`, « Modify Guild Channel Positions ») et sur l'état d'avant
  le lot : droits sur le salon (`CheckPlacementOfChannelUnderLock`), `CheckParent`, droits d'arrivée
  (`CheckPlacementDestinationUnderLock`). Une entrée dont l'ID n'est pas un salon de la guilde reste ignorée.
  `position` seule : `MANAGE_CHANNELS` dans la guilde **ou** sur la catégorie parente actuelle du salon, sans exiger de
  voir le salon, sinon `MissingPermissions` (code : H18). `parent_id` : le salon est vu, `MANAGE_CHANNELS` sur le salon
  **et** sur la destination (la nouvelle catégorie, ou la guilde pour une sortie de catégorie), sinon `MissingAccess`
  (403 `50001`, documenté) ; avec `lock_permissions: true`, `MANAGE_ROLES` sur le salon en plus, même si le parent ne
  change pas (code : H18). Rien n'est écrit si une entrée est refusée ; un `ChannelUpdated` par salon dont la position,
  le parent ou la liste diffère.
- **Seed** : `SetPermissionOverwrite` et `RemovePermissionOverwrite` sur `SeededCategory`, `SeededTextChannel`,
  `SeededVoiceChannel`, `SeededForumChannel`, par `SeedGuard`, appelant `Fixture`. `Kind` déduit. `allow` et `deny`
  peuvent se recouvrir : gardés tels quels, `allow` l'emporte dans le calcul. `InvalidOperationException` sans écriture :
  salon disparu, cible inconnue, 1 001ᵉ entrée, retrait d'une entrée absente.

### Ce que la Gateway dit au bot

Décision : ADR 0019, § 7. Tout est dans `FakeDiscordState.BotView.cs`, décidé **dans le commit qui publie le fait** : le
fait mis en file porte déjà la forme due au bot, ou n'est pas mis en file. La traduction ne relit ni l'état ni une
permission, et un `RESUME` rejoue ce qui a été mis en file, même si la vue a changé depuis. Rien n'est jugé pour une
guilde dont le bot n'est pas membre (application installée sans utilisateur bot, bot parti) : aucun membre à calculer, le
filtre d'adhésion de la Gateway écarte déjà ces faits.

Hypothèses de cette section, à confirmer : **UR-214** (forme masquée, perte de la vue, ordre, silence, états vocaux,
webhooks, réponse publique d'interaction) ; UR-210 pour l'op 4 et les events réservés.

`IsUnseenByBotUnderLock(channel)` est la question unique : bot membre, et `IsViewedUnderLock` faux (pas
`IsAccessibleToBotUnderLock` : un salon vocal verrouillé, vu sans `CONNECT`, reste en clair et ses messages sont dits).

**Forme masquée** (`Obfuscated(ChannelSnapshot)`), dans `GuildProjection.Channels` (donc `GUILD_CREATE` et
`Interaction.Guild`, comme le vrai cache), `ChannelCreated`, `ChannelUpdated` et `ChannelDeleted` :

| Champ | Valeur | Source |
| --- | --- | --- |
| `id`, `type`, `position`, `parent_id` | gardés | `channel.mdx`, « Obfuscated Channels » |
| `flags` | `CHANNEL_OBFUSCATED` (`1 << 17`) | drapeau documenté ; les autres effacés : hypothèse |
| `permission_overwrites` | une entrée, `VIEW_CHANNEL` refusé à `@everyone` | documenté |
| `name` | `___hidden___` (`ObfuscatedChannelName`) | `change-log.mdx`, « Channel Obfuscation is Now Live for All Bots » |
| `guild_id` | gardé | hypothèse |
| tout autre champ | sa valeur dans un salon où rien n'a été réglé | hypothèse (« Other fields should not be relied on ») |

**Suivi de la vue** (`BotViewCommit`). Une opération qui publie un fait de salon de guilde, ou qui peut changer ce que le
bot voit, ouvre un suivi juste après le verrou :

```csharp
lock (_gate)
{
    using var view = TrackBotViewUnderLock(guildId); // ou TrackBotViewOfChannelUnderLock(channelId)
```

- À l'ouverture : quels salons de la guilde le bot ne voit pas ; aucun n'est jugé si le bot est propriétaire ou
  administrateur (`SeesEveryChannel`). Pendant l'opération, `Publish` confie les faits au suivi. La comparaison finale n'est
  sautée que s'il voit tout avant **et** après.
- À la fin : les faits partent dans leur ordre, `ChannelCreated` et `ChannelUpdated` sous la forme due d'après l'état
  **committé en entier**, `ChannelDeleted` d'après la vue d'**avant** (le salon n'est plus là). Sans cette attente, une
  catégorie dont les enfants synchronisés suivent serait jugée sur un état à moitié écrit.
- Puis un `ChannelUpdated` de plus, en clair ou masqué, pour chaque salon dont la vue a changé sans qu'un
  `ChannelUpdated` du même commit l'ait dit : ID croissant, catégories en dernier (ordre : hypothèse). Le retour de la vue,
  catégorie parente comprise, est documenté ; l'event à la **perte** est une hypothèse, sans laquelle le cache d'un bot
  garderait en clair un salon qu'il ne voit plus.
- Un suivi déjà ouvert n'est pas rouvert (`null`). Opérations qui en ouvrent un : `CreateGuildChannel`, `UpdateChannel`,
  `DeleteChannel`, `UpdateChannelPositions`, `SetChannelOverwrite`, `DeleteChannelOverwrite`, `UpdateGuildRole`,
  `DeleteGuildRole`, `UpdateGuildMember`, `ChangeMemberRole`, `SetVoiceState`, `JoinVoiceChannel`, `LeaveVoiceChannel`,
  `EndVoiceStatesOfSession`. **Toute opération nouvelle de ce genre doit le faire** : un fait de salon publié hors d'un suivi
  part en clair, et un gain d'accès n'est pas dit.
- Pas de suivi à l'arrivée ni au départ du bot : `GUILD_CREATE` et `GUILD_DELETE` disent la guilde entière. Le départ, qui
  retire le rôle géré et ses overwrites sans fait, ne laisse donc rien à dire ; le retour relit l'état.
- Un timeout ne change pas la vue des **salons** (`VIEW_CHANNEL` reste), mais celle des fils privés (« Fils », plus bas) ; un
  propriétaire et un administrateur voient tout.

**Silence** (`IsWithheldFromBotUnderLock`, lu par `Publish`). Le contenu d'un salon non vu (`ContentChannelOf` : messages,
réactions, pins, saisie) n'est pas mis en file (hypothèse : aucune source ne le dit). Le reste passe :

| Fait | Pourquoi il est dit |
| --- | --- |
| `InteractionCreated` | documenté : les interactions suivent une autre voie, sans masquage (`channel.mdx`) ; `channel` y est en clair |
| message éphémère | adressé à son interaction, sans guilde ; la réponse **publique** du bot dans un salon non vu, elle, est tue (hypothèse, UR-214) |
| `VoiceStateUpdated`, `GuildProjection.VoiceStates` | les docs n'y mettent pas de condition (hypothèse, UR-214) |
| `WebhooksUpdated` | de même (hypothèse, UR-214) |

**Op 4** (`SetVoiceState`, appelant `Bot`, `MayBotEnterUnderLock` ; hypothèses HG1, HG2 et HG4 de
[`rest-validation.md`](rest-validation.md)). Jugé après les refus existants et seulement quand le bot **entre** dans
le salon (aucun état vocal, ou un état dans un autre salon ; changer `self_mute` ou `self_deaf` sur place n'est pas
jugé). La demande est **ignorée** (`false`, aucun fait, l'état vocal d'avant est gardé, comme les demandes ignorées
d'UR-144) dans deux cas : le salon n'a pas `CONNECT` pour le bot (valeur appliquée) ; ou `VoiceSettings.UserLimit`
est positif, le salon compte déjà autant d'états vocaux (bots compris) et le bot n'y a pas `MOVE_MEMBERS` (valeur
calculée). Source de la limite : `voice-connections.mdx`, « Bot users respect the voice channel's user limit […]
Having `MOVE_MEMBERS` permission bypasses this limit ». `JoinVoiceChannel` (seed) et `UpdateGuildMember`
(`channel_id` d'un `PATCH`, qui exige `MOVE_MEMBERS`) ne lisent pas la limite.

**Events réservés** (`gateway-events.mdx` ; HG3). Un fait dont l'event exige une permission n'est pas mis en file quand le
bot ne l'a pas au moment du fait :

| Fait | Condition, sur la valeur appliquée du bot |
| --- | --- |
| `BanAdded`, `BanRemoved` | `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` dans la guilde (perdues pendant un timeout) ; `MemberRemoved` et la purge d'un ban ne sont pas conditionnés |
| `InviteCreated`, `InviteDeleted` | `MANAGE_CHANNELS` dans le salon de l'invitation, donc un salon vu ; les `InviteDeleted` d'un salon supprimé sont publiés, donc jugés, **avant** le retrait du salon |
| `AuditLogEntryCreated` | `VIEW_AUDIT_LOG` seule dans la guilde (`RoutePermissions.ViewAuditLog`, perdue pendant un timeout) |

Les quatre faits d'auto-modération le sont aussi (`AutoModerationPermissions` : `MANAGE_GUILD` dans la guilde).

**Fils.** Une seule question, `IsUnseenByBotUnderLock` (donc `IsThreadViewedUnderLock`, « Fil vu et permissions »), pour les
trois choses qui montrent un fil : `GuildProjection.Threads`, son contenu (`ContentChannelOf` rend l'ID du fil) et ses faits
(`IsUnseenThreadFactUnderLock`). `ThreadCreated`, `ThreadUpdated`, `ThreadDeleted` et `ThreadMembersUpdated` d'un fil non vu
ne sont pas mis en file (documenté, `threads.mdx`), sauf un `ThreadMembersUpdated` dont `RemovedIds` contient le bot
(documenté, « Losing Access to Channels »).

- La vue se juge **à la publication** : `DeleteChannel` publie `ThreadDeleted` avant de retirer le fil de l'état ; l'entrée du
  bot est écrite avant son fait, qui part donc ; dans un même message qui désarchive un fil privé non vu et y fait entrer le
  bot, le `ThreadUpdated` est tu et le `ThreadMembersUpdated` non.
- Les opérations d'un fil n'ouvrent pas de suivi : elles ne changent la vue d'aucun salon.
- **Gain d'accès** (`ThreadAccessGained(Number, GuildId, ChannelIds, Threads)`, `THREAD_LIST_SYNC`). `BotViewCommit` relève à
  l'ouverture le `ThreadAccess` du bot dans chaque salon des familles `Text` et `Forum`, et le compare à la fin, après ses
  `ChannelUpdated`. Tout salon où il a **augmenté** est dans `ChannelIds`, même sans fil actif : `None` à `Joined` ou `All`
  (vue gagnée), `Joined` à `All` (`MANAGE_THREADS` gagné ; hypothèse, UR-228). `Threads` : leurs fils actifs vus, avec
  `BotMember`. Ni un salon créé dans le commit, qui n'a pas de fil, ni une perte ne donnent de fait ; rien non plus pour un
  bot qui arrive, part, ou était déjà administrateur.
- **Fils échus** : `TrackBotViewUnderLock` lance la passe d'archivage avant d'ouvrir le suivi, donc sur la vue d'avant le
  geste, et la liste ne contient que des fils encore actifs.
- **Timeout du bot** (hypothèse, UR-228 ; `ThreadDispatchTests`). `CutByTimeout` retire `MANAGE_THREADS`, donc `All` devient
  `Joined` pour un bot ni propriétaire ni administrateur : un fil privé dont il n'est pas membre n'est plus vu, et celui créé
  pendant le timeout n'est pas annoncé. Deux fins possibles :
  - **levé avant l'échéance** (`SetMemberTimeout(bot, null)`) : l'opération est suivie, `Joined` redevient `All`, un
    `THREAD_LIST_SYNC` part ;
  - **échu** : l'horloge seule n'ouvre aucun commit, donc rien ne part, et le geste suivant se compare à une vue déjà rendue.
    Les events du fil arrivent de nouveau, sans que le bot ait reçu son `THREAD_CREATE`.

## Journal d'audit (M4-REST-08A à 08E livrés ; 08F à implémenter)

Décision : [ADR 0023](../adr/0023-audit-log.md) (proposée). **08A est livré** : modèle, origine, enregistreur, lecture,
expulsion, bans et gestes `Ban` et `RemoveMember`. **08B est livré** : `changes`, `options`, fusion, membres, messages,
pins et les gestes du seed correspondants. **08D est livré** : guilde, salons, overwrites, rôles, lots de positions et
la comparaison (`State/AuditChanges.cs`). **08E est livré** : invitations, webhooks, emojis et stickers de guilde,
fils, listes `webhooks` et `threads` de la lecture, gestes `DeleteInvite` et `Invite`. Reste **08F** (objets de
l'ADR 0022). Route, query, rendu, raison et
hypothèses AL1 à AL20 : [`rest-validation.md`](rest-validation.md), section de même nom ; dispatch (08C) :
[`gateway.md`](gateway.md), section de même nom. Chaque lot récrit sa partie telle que livrée et retire sa ligne de
« À implémenter ».

### Modèle

`State/AuditLog.cs` (valeurs, fait, query et page), `FakeDiscordState.AuditLog.cs` (origine, enregistreur, lecture) et
`AuditChanges.cs` (comparaison).

- **`AuditLogEntrySnapshot`** : `Id`, `GuildId`, `Action` (`int` : les constantes internes `AuditLogAction`, car
  l'`AuditLogEvent` de NetCord ignore 16 et 33), `AuthorId`, `TargetId` (`ulong?`), `Reason`, `CreatedAt`, plus les
  propriétés `Changes` (`ImmutableArray<AuditChange>`, vide par défaut) et `Options` (`AuditOptions?`). Immuable :
  c'est à la fois ce qui est rangé et la valeur détachée qui sort. Il n'y a pas d'entité mutable : une fusion remplace
  l'élément de la liste par une copie au `Count` plus élevé, et le snapshot déjà publié garde le sien.
- **Rangement** : `GuildEntity.AuditLog`, une liste par ordre de création, donc par ID croissant. Les entrées restent
  quand le bot part.
- **Fait** : `AuditLogEntryCreated(Number, Entry)`, la guilde étant `Entry.GuildId`. Aucun contexte Gateway :
  `AuditLogDispatches` le traduit en `GUILD_AUDIT_LOG_ENTRY_CREATE` ([`gateway.md`](gateway.md)). Il n'est mis en file
  que si le bot a `VIEW_AUDIT_LOG` dans la guilde (`IsWithheldFromBotUnderLock`).
- **`AuditChange(string Key, AuditValue? Old, AuditValue? New)`**. `AuditValue` est une petite hiérarchie fermée de
  valeurs typées : `AuditText`, `AuditBoolean`, `AuditInstant`, `AuditNamedObjects` (les `{id, name}` de `$add` et
  `$remove`), `AuditInteger`, `AuditUInt64` (Snowflake et permissions, une chaîne sur le fil), `AuditTexts`
  (`features`), et les objets `AuditRoleColors`, `AuditOverwrites`, `AuditForumTags`, `AuditForumReactionEmoji`, qui
  gardent les valeurs de l'état. Leur égalité de record fait la comparaison (les listes sont des `EquatableArray<T>`).
  **Aucun JSON sous le verrou** : `AuditLogWire` les sérialise (`rest-validation.md`, « Rendu »).
- **`AuditOptions(ChannelId, Count, MessageId, Id, Type, RoleName)`**, toutes nullables : une propriété par clé de
  « Optional Audit Entry Info » que le fake produit. `Type` est un `PermissionOverwriteKind`. 08F ajoute
  `AutoModerationRuleName` et `AutoModerationRuleTriggerType`.

### Origine

`AuditOrigin(ulong AuthorId, string? Reason)` suit le flot d'exécution, comme `GatewayFlow` : un champ d'instance
`AsyncLocal<AuditOrigin?>` de l'état, posé par `ActAs(origin)` (`null` : personne), qui rend un `AuditOriginScope`
jetable rétablissant la valeur d'avant. **Aucune opération ne reçoit l'auteur ni la raison en paramètre**, et aucun
handler ne change. `IsAuditAuthor(userId)` dit à une opération qu'elle agit sur son propre auteur.

| Qui pose l'origine | Quand | Valeurs |
| --- | --- | --- |
| `RestPipeline`, autour de l'appel du handler | `ReceivesAuditOrigin` : l'appelant résolu est le bot, la méthode n'est pas `GET`, **et** le template de la route n'a ni `{webhook_token}` ni `{interaction_token}` ; sinon il pose `null` | son ID ; `FakeRestRequest.AuditLogReason`, `null` si vide ou fait d'espaces |
| `SeedGuard` (`ActAsModerator`), autour de l'opération | le geste reçoit un `moderatorId` ; sinon il pose `null` | cet ID ; la raison du geste |
| `SeedGuard.PinMessage`, autour de l'opération | toujours : le pin nomme déjà son auteur | le `userId` du geste, membre ou non ; aucune raison |
| `SeedGuard.CreateInvite`, autour de l'opération | toujours : l'invitation nomme déjà son auteur | l'`inviterId` du geste, membre ou non ; aucune raison |

À implémenter (08F) : le créateur d'un événement, qui nomme déjà son auteur, pose la même origine.

Sans origine, la préparation ne rend rien : c'est la règle « pas d'auteur, pas d'entrée », pour les builders du seed et
les gestes sans modérateur. Le pipeline pose l'origine dans sa méthode `async` (la valeur ne survit pas à son retour) ;
`SeedGuard`, synchrone, la retire par `using`. **Deux cas où l'appelant résolu ne suffit pas** :

- **Routes à jeton.** Le `RestClient` de NetCord joint `Authorization` à toute requête : sur `/webhooks/{id}/{token}`
  et sur les routes d'interaction, le pipeline résout donc le bot, et `ApplyWebhookChangeUnderLock` comme
  `RemoveWebhookUnderLock` servent aux deux familles de routes. C'est le **pipeline** qui les exclut, d'après le
  template (un paramètre de chemin que `RestRedaction.IsTokenName` reconnaît), en un seul endroit : aucune liaison ne
  le déclare, aucune opération ne le sait (AL19).
- **Passe des échéances.** Elle court dans l'opération qui la déclenche, donc dans son flot : `RunDeadlinesUnderLock`,
  par où passent tous ses points d'entrée (résolution d'un salon ou d'une guilde, ouverture d'un `BotViewCommit`,
  appels explicites), **suspend l'origine** (`ActAs(null)`, rétablie à la sortie). Un fil archivé ou un événement
  démarré par l'horloge pendant une requête du bot n'est signé de personne, donc n'écrit rien. La passe a lieu avant
  tout contrôle de l'opération, donc avant sa préparation.

### Enregistreur

Deux temps, parce que `ResolveNewId` et `Allocate` peuvent lever et que rien ne doit lever après une écriture :

```csharp
// After the refusals of the operation, before its first write. May throw (ID allocation). Null: nothing to record.
private AuditDraft? PrepareAuditUnderLock(
    GuildEntity guild, int action, ulong? targetId, DateTimeOffset? instant,
    AuditOptions? options = null, ImmutableArray<AuditChange> changes = default);

// After the writes and the Publish calls of the operation. Never throws, never refuses, never allocates.
private void RecordAuditUnderLock(AuditDraft? draft);

// A comparison: the changes are known once written. Empty: nothing is recorded, and the ID of the draft stays unused.
private void RecordAuditUnderLock(AuditDraft? draft, ImmutableArray<AuditChange> changes);

// One overwrite (actions 13 to 15), before it is written. Null: nobody signs, or nothing differs (no ID allocated).
private AuditDraft? PrepareOverwriteAuditUnderLock(
    GuildEntity guild, ulong channelId, PermissionOverwriteValue? before, PermissionOverwriteValue? after);

// A whole list that replaces another (FakeDiscordState.Overwrites.cs): added or modified first, then removed.
private List<AuditDraft?> PrepareOverwriteListAuditUnderLock(
    GuildEntity guild, ulong channelId,
    ImmutableArray<PermissionOverwriteValue> stored, ImmutableArray<PermissionOverwriteValue> replacement);
```

`AuditDraft(Entry, Added)` est privé à l'enregistreur : une entrée nouvelle (`Added` nul), ou l'entrée existante qui
absorbe l'action et le `count` à lui ajouter.

**Préparation**, une fois **par entrée** que l'opération écrira, dans l'ordre où elle les enregistrera et après les ID
qu'elle alloue pour elle-même (le message système d'un pin) : sans origine, `null` ; sinon l'instant que l'opération a
lu, ou l'horloge si elle n'en a lu aucun (`instant` nul : une opération que personne ne signe ne lit pas l'horloge),
puis `ResolveNewId(null, now)`, et le brouillon porte l'entrée telle qu'elle sera rangée. Rien n'est écrit, pas même
`_assigned` : un ID réservé peut rester inutilisé (ADR 0003, « Unité atomique »). Deux brouillons d'une opération ne
peuvent pas porter le même ID : `Allocate` refuse un ID qui ne suit pas strictement le précédent. `BulkBanGuildUsers`
établit donc la liste des bannis, puis prépare tous ses brouillons avant de bannir le premier. `UpdateGuildMember` en
prépare **trois au plus** (`PrepareMemberUpdateAuditUnderLock`, `PrepareMemberRolesAuditUnderLock`,
`PrepareMemberVoiceAuditUnderLock`).

**Enregistrement**, après les écritures et après les `Publish` propres à l'opération, brouillon par brouillon : `null`,
rien ; une entrée nouvelle va dans `_assigned` et `GuildEntity.AuditLog`, puis
`Publish(new AuditLogEntryCreated(…))`. Les faits que le suivi de la vue ajoute à la fin du commit (« Ce que la Gateway
dit au bot ») le suivent. L'enregistrement ne refuse jamais : tout contrôle est fait avant (raison par le pipeline ou
`SeedGuard`, modérateur par `SeedGuard`).

**Fusion** : un brouillon dont les `options` portent un `Count` et dont une entrée de la guilde de même `Action`,
`AuthorId`, `TargetId` et `Options.ChannelId` a été créée depuis **moins de cinq minutes** (`AuditMergeWindow`, comptées
depuis la création et non depuis la dernière fusion) ne réserve aucun ID (AL7) : il désigne la plus récente, et
l'enregistrement lui ajoute `count`. L'ID et la raison sont gardés, rien n'est publié.

**Comparaison** : l'opération prend le snapshot d'avant et prépare son brouillon avant d'écrire, puis enregistre
`AuditChanges.X(before, after)` après : la comparaison est une fonction pure, qui ne lève pas. Une modification dont
`changes` est vide n'écrit rien, et son ID reste inutilisé (AL5). Pour un overwrite, les deux valeurs sont connues avant
l'écriture : rien n'est réservé quand elles sont égales. Pour un lot de positions, le `count` est calculé avant la
première écriture (les salons dont la position ou la catégorie finale diffère, les rôles dont la position finale
diffère) : à 0, aucun brouillon.

**À implémenter** (08F, AL18) : l'auteur d'une entrée d'auto-modération (143 à 145) est le membre visé et non
l'origine : une surcharge de la préparation le prend, et vaut sans origine.

**Coût pour les tests** : toute entrée créée consomme un Snowflake du générateur, qu'un client soit connecté ou non, et
qu'elle vienne d'une requête du bot ou d'un geste à modérateur ; une fusion n'en consomme pas. Les ID alloués ensuite
dans le même test sont décalés : chaque lot ajuste les tests qui comparent un ID alloué à une valeur attendue, comme ceux
qui comptent les faits ou les frames (`State/StateTestSupport.WithoutAuditEntry`). Une modification **sans effet**
comparée décale aussi : son `changes` n'est connu qu'après l'écriture, donc elle réserve un ID à la préparation, puis
l'abandonne (un `PATCH` d'un rôle avec son nom actuel consomme un Snowflake). Une XML doc qui dit « no ID is allocated »
devient fausse dès qu'un modérateur est nommé, et le lot la corrige.

### Lecture

`ListAuditLog(caller, guildId, query)` rend un `AuditLogPage` (entrées et utilisateurs, détachés). Dans l'ordre :
`ResolveOperationGuildUnderLock` (profil `Denied` ; `Architecture/OperationResolverTests`), `VIEW_AUDIT_LOG` rejugée
sous le verrou pour `Bot` (`RoutePermissions.ViewAuditLog`), puis :

- **rétention** : une entrée dont `CreatedAt` précède de plus de 45 jours l'horloge est écartée du résultat. Elle
  reste dans la liste : une lecture ne modifie rien, et rien ne purge le journal (AL15) ;
- **filtres** : `user_id` sur `AuthorId`, `action_type`, `target_id` ; `before` (ID strictement inférieur), sinon
  `after` (strictement supérieur) ;
- **ordre et taille** : ID décroissant, croissant quand `after` seul est donné ; les `limit` premières ;
- **utilisateurs** des seules entrées rendues, par ID croissant et sans doublon : les auteurs, et les cibles qui sont un
  ID de `_users` (les ID sont uniques dans le fake, et l'ID d'un webhook n'y est pas).

La page porte aussi `Webhooks` (`WebhookDetails`) et `Threads` (`ChannelSnapshot`) : les cibles des entrées **rendues**
dont l'action est dans la plage des webhooks (50 à 52) ou des fils (110 à 112) et qui existent encore, chacune une
fois, par ID croissant (`TargetsOf`). Un objet supprimé n'y est pas. La vue du bot sur le salon n'est pas jugée :
`VIEW_AUDIT_LOG` suffit (hypothèse, AL4). Comme une page peut montrer des fils, `ListAuditLog` archive d'abord les fils
dus de la guilde (`RunDeadlinesUnderLock`), comme toute opération qui en montre un (ADR 0020, § 5).

À implémenter (08F) : `ScheduledEvents` et `AutoModerationRules` de la page. La route rend ces listes vides d'ici là.

### Actions par opération

« Écrit » suppose une origine et un effet : l'opération n'enregistre un brouillon que là où elle change quelque chose
(le dépin d'un message non épinglé publie ses faits et n'écrit rien). Les lignes 08A à 08E sont livrées ; celles de
08F sont à implémenter. ADR 0023, § 2 : 41 (modification d'une invitation) n'est jamais produite, faute de route.

| Lot | Opération | Action, cible | `changes`, `options` | N'écrit pas |
| --- | --- | --- | --- | --- |
| 08A | `RemoveGuildMember` | 20, le membre | — | auteur = cible ; `LeaveGuild` n'appelle rien |
| 08A | `BanGuildUser`, `BulkBanGuildUsers` | 22, l'utilisateur ; une entrée par banni, dans l'ordre de la requête, après tous les bans (AL11) | — | déjà banni ; ni 20 pour le membre retiré, ni 72 ou 73 pour la purge |
| 08A | `UnbanGuildUser` | 23, l'utilisateur | — | — |
| 08B | `UpdateGuildMember` | jusqu'à trois entrées, dans cet ordre (AL9) : une 24 ; **une** 25, quel que soit le nombre de rôles (AL20) ; une 26 ou une 27. Un `PATCH` de pseudo et de rôles : au plus une 24 et une 25 | 24 : `nick`, `communication_disabled_until`, `mute`, `deaf`, les seules clés qui changent (clés supposées, AL13) ; 25 : au plus deux changements, `$add` puis `$remove`, chacun présent s'il a au moins un rôle, `new_value` = le tableau `[{id, name}, …]` de ses rôles par ID croissant, sans `old_value` (clés et forme documentées) ; 26 : cible `null`, `channel_id` d'arrivée, `count` 1, fusion ; 27 : cible `null`, `count` 1, fusion | champ envoyé sans changement ; `flags`, `avatar`, `banner` ; déplacement vers le salon où le membre est déjà |
| 08B | `ChangeMemberRole` | 25, le membre | `$add` ou `$remove`, tableau d'un rôle | rôle déjà porté, ou absent |
| 08B | pseudo du bot par `…/members/@me` (`UpdateGuildMember`) | 24, le bot, auteur = cible (AL10) | `nick` | `avatar`, `banner` |
| 08B | `DeleteMessage` | 72, l'auteur du message (AL8) | `channel_id`, `count` 1 ; fusion | auteur de l'origine = auteur du message ; DM ; éphémère |
| 08B | `BulkDeleteMessages` | 73, le salon | `count` = messages supprimés ; fusion | aucun message supprimé |
| 08B | `PinMessage`, `UnpinMessage` | 74, 75, l'auteur du message (AL8) | `channel_id`, `message_id` | DM ; message déjà épinglé, ou non épinglé |
| 08D | `UpdateGuild` | 1, la guilde | comparaison | aucun réglage changé |
| 08D | `CreateGuildChannel`, `UpdateChannel`, `DeleteChannel` | 10, 11, 12, le salon | comparaison ; `permission_overwrites` à la création et à la suppression seulement | ce que la suppression emporte, enfants d'une catégorie, invitations, webhooks et fils compris ; group DM ; `PATCH` sans changement ou de la seule `position` ; fil (110 à 112) |
| 08D | `SetChannelOverwrite`, `DeleteChannelOverwrite`, et les overwrites d'un `UpdateChannel` (AL17 : après la 11, ajoutés ou modifiés dans l'ordre de la nouvelle liste, puis retirés dans celui de l'ancienne) | 13, 14, 15, le salon ; une entrée par overwrite | `id`, `type`, `allow`, `deny` (clés supposées, AL13) ; options `id`, `type`, `role_name` pour un rôle (documentées) | overwrite écrit tel qu'il est ; enfants synchronisés |
| 08D | `UpdateChannelPositions`, `UpdateRolePositions` | 16, 33, cible `null` (AL16) | `count` = salons ou rôles déplacés ; fusion | rien ne bouge ; overwrites copiés par `lock_permissions` |
| 08D | `CreateGuildRole`, `UpdateGuildRole`, `DeleteGuildRole` | 30, 31, 32, le rôle | comparaison | ce qu'un rôle supprimé emporte (`MemberUpdated`, overwrites, restrictions d'emojis) ; le rôle géré du bot, créé avec sa guilde |
| 08E | `CreateChannelInvite`, `DeleteInvite` | 40, 42, cible `null` | comparaison, contre l'absent | invitation réutilisée (aucune création), expirée (purge, même pendant une écriture du bot), épuisée, emportée avec son salon. Seule une adhésion épuise une invitation, et seul le seed en fait une par invitation (`SeededMemberOptions.InviteCode`, sans origine) : aucune écriture du bot ne le peut |
| 08E | `CreateWebhook`, `ModifyWebhook` (`ApplyWebhookChangeUnderLock`), `DeleteWebhook` (`RemoveWebhookUnderLock`) ; `CreateGuildEmoji`, `UpdateGuildEmoji`, `DeleteGuildEmoji` ; `CreateGuildSticker`, `UpdateGuildSticker`, `DeleteGuildSticker` | 50 à 52, 60 à 62, 90 à 92, l'objet | comparaison | routes à jeton (pas d'origine) ; `PATCH` sans changement ; emojis d'application ; restriction d'un emoji retirée avec un rôle ; webhooks emportés avec leur salon |
| 08E | `CreateThread` (depuis un salon ou un message), `CreatePost` (forum, media), `UpdateThread`, `DeleteChannel` d'un fil | 110, 111, 112, le fil | comparaison | archivage par l'horloge (origine suspendue), désarchivage par un message, membres d'un fil, fils emportés avec leur salon ; `SetThreadArchival` du seed |
| 08F | événements planifiés | 100, 101, 102, l'événement | comparaison | passe des échéances (origine suspendue) |
| 08F | scènes | 83, 84, 85, la scène, par son ID (AL8) | comparaison ; options `channel_id` (documentée) | scène ouverte ou fermée par son événement : une seule entrée, celle du geste |
| 08F | règles d'auto-modération | 140, 141, 142, la règle | comparaison | — |
| 08F | `TriggerAutoModeration` | 143, 144, 145, le membre, par action exécutée | `auto_moderation_rule_name`, `auto_moderation_rule_trigger_type`, `channel_id` | action sautée |

**Comparaison** (`State/AuditChanges.cs` : `Guild`, `Channel`, `Overwrite`, `Role`, `Invite`, `Webhook`, `Emoji`,
`Sticker`, `Thread`) : une fonction par objet, de deux snapshots (`null` pour l'absent) vers
`ImmutableArray<AuditChange>`. Une clé par champ stocké de l'objet, nommée comme dans sa réponse ; `null` d'un côté
omet ce côté, et un champ sans valeur des deux côtés n'est pas un changement. Une chaîne vide est une valeur (la
`description` `""` d'un sticker s'écrit). Exclus : `id`, `guild_id`, `position` (actions 16 et 33), tout champ dérivé
ou de lecture (compteurs, horodatages, `last_message_id`, permissions calculées), les constantes (`type` d'un webhook
ou d'un sticker, `require_colons`, `managed` d'un emoji) et le créateur (`user`). Le **jeton d'un webhook est un
secret** : il n'est jamais un changement. Deux noms propres au journal (documentés) : `channel_id` d'une invitation,
`avatar_hash` d'un webhook. Les clés, dans l'ordre où elles sont écrites (AL13) :

| Objet | Clés |
| --- | --- |
| guilde (1) | `name`, `icon`, `description`, `home_header`, `splash`, `discovery_splash`, `features`, `banner`, `owner_id`, `afk_channel_id`, `afk_timeout`, `system_channel_id`, `system_channel_flags`, `verification_level`, `default_message_notifications`, `explicit_content_filter`, `preferred_locale`, `rules_channel_id`, `safety_alerts_channel_id`, `public_updates_channel_id`, `premium_progress_bar_enabled` |
| salon (10 à 12) | `type`, `flags`, `name`, `parent_id`, `rate_limit_per_user`, `topic`, `bitrate`, `user_limit`, `rtc_region`, `nsfw`, `video_quality_mode`, `default_auto_archive_duration`, `default_thread_rate_limit_per_user`, `available_tags`, `default_reaction_emoji`, `default_sort_order`, `default_forum_layout` ; `permission_overwrites` à la création et à la suppression. Un champ que la famille du salon n'a pas n'a pas de valeur |
| overwrite (13 à 15) | `id`, `type`, `allow`, `deny` |
| rôle (30 à 32) | `name`, `permissions`, `color`, `colors`, `hoist`, `managed`, `mentionable`, `icon`, `unicode_emoji` |
| invitation (40, 42) | `code`, `channel_id`, `inviter_id`, `max_uses`, `uses`, `max_age`, `temporary` ; puis, quand l'invitation les porte, `target_type`, `target_user`, `target_application` (ID) et `roles` (tableau des ID gardés, un rôle supprimé depuis compris), nommés comme dans l'objet invitation (clés non documentées pour le journal : hypothèse, UR-245) |
| webhook (50 à 52) | `name`, `channel_id`, `avatar_hash`, `application_id` |
| emoji (60 à 62) | `name`, `roles` (tableau d'ID en chaînes), `animated`, `available` |
| sticker (90 à 92) | `name`, `tags`, `format_type`, `description`, `available` |
| fil (110 à 112) | `type`, `flags`, `name`, `parent_id`, `rate_limit_per_user`, `owner_id`, `archived`, `auto_archive_duration`, `locked`, `invitable` (fil privé seulement), `applied_tags` (posts seulement, tableau d'ID en chaînes) |

`features` et `owner_id` sont comparés bien qu'aucune opération journalisée ne les change encore (M4-REST-10D pour les
premières). Du DTO d'un rôle, `tags` et `flags` sont dérivés ou constants.

### Seed

API : ADR 0023, « API publique proposée » : neuf gestes, tous livrés. `Ban` et `RemoveMember` (08A) ;
`SetMemberRoles`, `SetMemberNickname`, `SetMemberTimeout`, `SetMemberMute`, `SetMemberDeaf` et `DeleteMessage` (08B,
`DeleteMessage` sur `SeededTextChannel`, `SeededVoiceChannel` et `SeededThread`, pas sur `SeededDMChannel`) ;
`SeededGuild.DeleteInvite(code, moderatorId, reason)` (08E). `SeedGuard` fait trois contrôles de plus avant
l'opération (la raison avant tout autre contrôle, `ReadModeratorReason` ; le modérateur après les contrôles
d'argument, `ActAsModerator`) :

| Contrôle | Refus |
| --- | --- |
| `reason` de plus de 512 caractères (même compte que la route) | `ArgumentException` : « The audit log reason is {n} characters long: the maximum is 512. » |
| `reason` sans `moderatorId` (pas pour `Ban`) | `ArgumentException` : « An audit log reason needs a moderator: pass moderatorId. » |
| `moderatorId` inconnu, ou non membre de la guilde (`FindMember`) | `InvalidOperationException` : « User {id} is not a member of guild {guildId} and cannot act as a moderator. » |

- Une raison vide ou faite d'espaces vaut `null`. Le modérateur est lu avant l'opération, hors de son verrou : le seed
  n'a pas de concurrent.
- `Ban` : `BanUserInput.Reason` et l'origine reçoivent la même raison. `RemoveMember`, `SetMember*`, `DeleteMessage` :
  la même opération que la route, dans la portée de `ActAsModerator`, qui pose `null` sans modérateur et efface donc
  une origine ambiante (un geste appelé pendant un handler du bot n'est pas signé par le bot). `DeleteMessage` d'un
  salon inconnu ou sans guilde ne nomme personne et laisse l'opération répondre. `SetMemberMute` et `SetMemberDeaf`
  écrivent 24 (`mute`, `deaf`) ; `DeleteInvite` écrit 42, comme la route.
- **Modérateur égal à la cible** : `RemoveMember` et `DeleteMessage` n'écrivent rien (ce sont un départ et une
  suppression par l'auteur, déjà muets dans le tableau des actions) ; `SetMemberRoles`, `SetMemberNickname`,
  `SetMemberTimeout`, `SetMemberMute` et `SetMemberDeaf` écrivent leur entrée, auteur et cible confondus, comme le
  pseudo du bot par `…/members/@me` (AL10). `Ban` écrit sa 22 comme pour toute autre cible.
- **Sans modérateur, aucun geste n'écrit d'entrée, `Ban` compris**, alors que Discord en écrit toujours une pour un
  ban : les `<remarks>` de `Ban` et de `RemoveMember` le disent (texte de l'ADR), et la recette DOC-AUDIT-01 aussi.
- `Pin` pose l'origine avec son `userId`, sans exiger qu'il soit membre : il écrit toujours sa 74 quand le message
  change. `Invite` fait de même avec `inviterId` : son entrée 40 est datée de l'horloge, pas du `CreatedAt` seedé, et
  consomme un Snowflake de plus. À implémenter (08F) : `ScheduledEvent` avec `creatorId`. Les autres gestes de
  l'ADR 0022 n'ont pas d'auteur.
- Les builders d'emojis, de stickers et de fils, et `SeededThread.Archive`, n'écrivent rien : ils n'ont pas
  d'auteur au journal.
- Guilde sans le bot : l'entrée est écrite, rien n'est dispatché.

### Fichiers et tests

`State/` (un seul lot à la fois) : `AuditLog.cs`, `FakeDiscordState.AuditLog.cs`, `FakeDiscordState.BotView.cs` et les
fichiers d'opérations de la famille du lot ; `Seed/SeededGuild.cs`, `SeededTextChannel.cs`, `SeededVoiceChannel.cs`,
`SeededForumChannel.cs`, `SeededThread.cs`, `SeedGuard.cs`.

Tests livrés : `Rest/AuditLog/AuditLogRouteTests` (actions 20, 22 et 23, filtres, ordre, pagination, rétention,
refus), `AuditLogOriginTests` (la décision du pipeline par table, raison, requêtes concurrentes, handler du bot qui
écrit pendant un geste, ID d'entrée qui lève, réserve de l'event), `MemberAuditLogTests` (24 à 27), `MessageAuditLogTests`
(72 à 75), `AuditLogMergeTests` (clé et fenêtre de fusion), `GuildAuditLogTests` (1), `ChannelAuditLogTests` (10 à 12,
silences des gestes du seed), `OverwriteAuditLogTests` (13 à 15, ordre d'un `PATCH`), `RoleAuditLogTests` (30 à 32),
`PositionAuditLogTests` (16 et 33), `StructureAuditLogFailureTests` (chaque ID qui lève, pour chaque opération de 08D),
`InviteAuditLogTests` (40 et 42, gestes `Invite` et `DeleteInvite`), `WebhookAuditLogTests` (50 à 52, liste
`webhooks` sans jeton, routes à jeton), `ExpressionAuditLogTests` (60 à 62 et 90 à 92), `ThreadAuditLogTests` (110 à
112, liste `threads`, archivage), `ResourceAuditLogFailureTests` (chaque ID qui lève, pour chaque opération de 08E)
et `AuditLogTestSupport` ; `Facade/SeedAuditLogTests` ; `Conformance/Rest/AuditLogConformanceTests`.

L'event est testé par `Gateway/AuditLogDispatchTests` (08C).

Tests attendus des lots suivants : un test **par ligne du tableau des actions**, qui garde aussi les silences. Chaque
lot ajuste les tests existants qui comptent les faits ou les frames d'un bot connecté ou comparent un ID alloué.

Tests exigés pour les deux exclusions de l'origine (ceux de 08E sont livrés) :

| Lot | Test | Attendu |
| --- | --- | --- |
| 08E | un webhook modifié, puis supprimé, par son jeton avec un **`RestClient` authentifié** du bot (`ModifyWebhookWithTokenAsync`, `DeleteWebhookWithTokenAsync`) ; le même par `PATCH /webhooks/{webhook_id}` | aucune entrée 51 ni 52 par le jeton ; une entrée 51 signée du bot par la route authentifiée |
| 08E | un fil dû, archivé par la passe des échéances pendant une requête d'écriture du bot dans la guilde | l'entrée de la requête seule, aucune 111 |
| 08F | un événement externe dont l'heure est passée, démarré par la passe pendant une requête d'écriture du bot | aucune entrée 101 |

## Hypothèses et observations

Chaque ligne a son point dans [`user-review.md`](../user-review.md) ; les lignes de parité concernées restent
🟡 « à confirmer » tant qu'il n'est pas tranché. Corriger une ligne revient à changer le profil d'une famille
dans `GuildAccess` ou une constante de l'opération, sans toucher aux handlers.

| Règle | Statut | Point |
| --- | --- | --- |
| `GET`, `PATCH /guilds/{guild_id}` et `preview` d'une guilde sans le bot ⇒ 404 `10004` (aucune guilde n'est tenue pour *discoverable* : `DISCOVERABLE` reste une étiquette sans effet, ADR 0018, § 6) | observé (sonde, 2026-12-10) ; preview d'une guilde découvrable non observée | UR-001 |
| `GET`, `PATCH`, `PUT …/members/{user_id}`, `PUT …/members/{user_id}/roles/{role_id}`, `GET …/members/search` et `GET …/roles` d'une guilde sans le bot ⇒ 404 `10004` | observé (sonde, 2026-12-10) | UR-001, UR-019 |
| salons et `GET …/channels` d'une guilde sans le bot ⇒ 403 `50001` ; de même les sous-ressources que la ligne précédente ne cite pas | salons et liste : observé ; le reste : hypothèse | UR-001 |
| commandes d'une guilde où l'application n'est pas installée, ou inexistante ⇒ 403 `50001` | observé sur la liste (sonde, 2026-12-10) ; autres routes extrapolées | UR-001 |
| `DELETE /users/@me/guilds/{guild_id}` d'une guilde inconnue ou sans le bot ⇒ 404 `10004` | observé sans le bot (sonde, 2026-12-10) ; guilde inconnue : hypothèse | UR-001, UR-025 |
| une réponse ou un followup reste accepté après le départ du bot, tant que le jeton vit | hypothèse (seul indice : followups sans installation, `receiving-and-responding.mdx`) | UR-001 |
| ordre accès, ressource visée, permissions, règles métier | hypothèse du pipeline ; l'accès avant la validation de forme est observé pour `PATCH /channels/{channel_id}` | UR-001, UR-004 |
| `READY.guilds` : les guildes dont le bot est membre, quel que soit l'intent, sous la forme `{id, unavailable: true}` | observé le 2026-12-06 (sonde, connexion avec `GUILDS` et `GUILD_MEMBERS`) | UR-002 |
| pas de `GUILD_MEMBER_ADD` pour l'arrivée du bot ; `GUILD_DELETE` sans `unavailable` | hypothèse (étapes 1 et 2 non jouées) | UR-002 |
| un bot expulsé reçoit les mêmes events qu'un bot qui part | hypothèse | UR-025 |
| `50055` au départ d'un propriétaire ; `owner` de `GET /users/@me/guilds` | hypothèse | UR-025, UR-026 |
| `50013` pour l'expulsion et le ban du propriétaire ; timeout du bot par lui-même refusé | hypothèse | UR-019, UR-027, UR-030 |
| permissions et hiérarchie des membres : champ sans changement jugé, déconnexion et `CONNECT`, levée d'un timeout, pseudo et ban d'un membre supérieur, rôle trop haut sans changement, position d'arrivée et entrée sans `position` d'un lot de rôles ([`rest-validation.md`](rest-validation.md), « Permissions », « Hypothèses ») | hypothèse | UR-201 |
| un modérateur (le seed) peut mettre le bot en timeout | hypothèse | UR-123 |
| ordre `MemberRemoved` puis `BanAdded` ; purge en `MESSAGE_DELETE` ou `MESSAGE_DELETE_BULK` | hypothèse | UR-027 |
| état vocal : refus, `suppress` dans un stage, ordre du départ (avant `MemberRemoved`, après `ChannelDeleted`), fin avec la session | hypothèse | UR-144 |
| présence : rien à l'entrée ni au départ d'une guilde, `approximate_presence_count` = membres non hors ligne sans le bot | hypothèse | UR-151 |
| `400 50007` pour le DM avec un autre bot, `400 50033` pour un destinataire inconnu ou des jetons invalides | observé le 2026-12-10 | UR-003 |
| `400 50007` pour le DM avec soi-même, par analogie avec un autre bot | hypothèse | UR-003 |
| invitations (M4-REST-03) : `max_age` jusqu'à 5184000 (spec) ou 604800 (docs), réutilisation d'une invitation « similaire », corps absent = défauts, `10006` pour un code expiré, pas de fait à l'expiration, un `InviteDeleted` par invitation vivante avant le `ChannelDeleted` de son salon, `50003` (DM) et `50024` (catégorie, cible sans salon vocal), `50001` à la suppression pour un bot qui a quitté la guilde, lecture sans métadonnées | hypothèse | UR-088 |
| permissions des invitations (HI1 à HI4) : `role_ids` jugés dans la guilde et par la hiérarchie, `50013` à la suppression avec le seul droit d'un salon non vu, liste d'une guilde avec les salons non vus | hypothèse | UR-216 |
| re-pin sans fait ; dépin d'un message non épinglé qui publie quand même ; ordre `MESSAGE_UPDATE`, `CHANNEL_PINS_UPDATE`, `MESSAGE_CREATE` au pin ; `50021` pour le message système d'un pin ; 200 vide et 204 sur une catégorie et un forum | observé le 2026-12-06 | UR-017 |
| ordre entre `MESSAGE_UPDATE` et `CHANNEL_PINS_UPDATE` au dépin | non stable chez Discord ; le fake garde un ordre fixe | UR-017 |
| types non épinglables autres que 6 ; media comme forum | hypothèse | UR-017 |
| aucun `TypingStarted` sur une catégorie ; publié sur un forum | observé le 2026-12-27 (media comme forum : hypothèse) | UR-141 |
| `edited_timestamp` inchangé par un pin ou un dépin | observé le 2026-12-27 | UR-142 |
| `last_pin_timestamp` inchangé par la suppression d'un message épinglé ; recalculé et publié par le dépin d'un message non épinglé | observé le 2026-12-27 (suppression en masse, purge d'un ban, route à jeton, et valeur stockée après ce dépin : extrapolation) | UR-143 |
| `pinned_at` tronqué à la seconde et strictement croissant par salon | décision (pagination de NetCord) | UR-018 |
| group DM : objet, limites, `PATCH`, `DELETE`, routes de destinataires, intent des `CHANNEL_*` | hypothèse | UR-022 |
| membres : `10013` et `10007` (`ResolveMember`), rôle avant membre sur `PUT …/roles/{role_id}`, `@everyone` en `10011` sur cette route, rôles inconnus et `@everyone` ignorés dans `roles` d'un `PATCH`, `50025` avant « déjà membre », `40032` pour `mute` hors vocal, code du timeout à plus de 28 jours | observé le 2026-12-10 et le 2026-12-11 | UR-019 |
| membres : `DELETE` d'un rôle comme le `PUT`, `10011` avant `10013`, rôle d'une autre guilde ignoré, `40007` avant `50025`, timeout de 28 jours juste accepté | hypothèse | UR-146 |
| voix par `PATCH` d'un membre : `deaf`, `false` comme `true` et `channel_id` suivent `mute` hors vocal, place de ce refus ; `10003` / `50024` d'un salon refusé ; ordre `MemberUpdated` puis `VoiceStateUpdated`, aucun `MemberUpdated` pour un déplacement seul | hypothèse | UR-145 |
| rôles : `30005` (statut, message, `@everyone` compté dans les 250), `50028` à la suppression d'`@everyone`, position 1 d'un rôle créé, déplacement d'`@everyone` accepté et sans effet sur lui, `GUILD_MEMBER_UPDATE` avant `GUILD_ROLE_DELETE` | observé | UR-024 |
| rôles : `10011` du lot de positions contrôlé avant toute écriture | hypothèse | UR-024 |
| commandes : statuts de `30032` et `30034`, fenêtre glissante de 24 h, `value` numérique d'un choix non compté dans les 8000, `PUT` refusé en entier | hypothèse | UR-048, UR-051 |
| ordre descendant de `GET /users/@me/guilds` avec `before`, taille par défaut de `members-search` | hypothèse | UR-025, UR-028 |
| décisions d'API du seed : salons, réactions, salons privés, ban, pin posé, retrait, pin par un tiers, propriétaire | décision | UR-006, UR-015, UR-018, UR-020, UR-021, UR-026, UR-029, UR-031, UR-032, UR-046, UR-047 |
| gestes d'un tiers dans un salon : quatre gestes, leurs noms, pas d'acteur pour `EditMessage` ni `DeleteMessage`, `RemoveReaction` qui lève sur une réaction absente, `Typing` sans expiration | décision validée | UR-120 |

## Écarts entre le code et l'ADR 0013

Aucun ne change une décision.

- `ChannelSnapshot` porte aussi `LastPinTimestamp` et `WasEverPinned` (pins) et `Group` (ADR 0014).
- La suppression d'un salon efface les réglages de guilde qui le désignaient et publie un
  `GuildUpdated` ; l'ADR ne le décrit pas.
- `default_auto_archive_duration` et `default_thread_rate_limit_per_user` sont acceptés à la
  création comme à la modification.
- Trois règles de l'ADR 0013 démenties par UR-010 : la conversion vers les annonces garde le slowmode
  (§ 5 dit remis à zéro) ; un salon d'annonces prend `rate_limit_per_user` (§ 1) ; `ChannelUpdated`
  est publié même sans changement (§ 7).
- Deux règles démenties par UR-009 (§ 4) : `40009` compte les entrées qui portent `parent_id` et non
  les changements ; un ID inconnu du lot est ignoré et ne rend pas `10003`.

L'[ADR 0018](../adr/0018-guild-features.md) remplace deux autres règles de l'ADR 0013, sans écart du code : la
création et la conversion par le bot dépendent des fonctionnalités de la guilde (§ 5) ; le seed prend le
slowmode d'un salon d'annonces et crée des salons media (§ 6).

## Écarts entre le code et les ADR 0003, 0004 et 0014

Aucun ne change une décision de conception. Les réponses HTTP que les ADR 0004 et 0014 posaient en hypothèse et
que l'observation du vrai Discord a démenties sont les deux dernières entrées.

- **ADR 0003.** `ChangeSubscription` crée son canal avec `SingleReader = false` : la décision (un seul lecteur
  logique, qui redistribue hors verrou) tient, mais le canal tolère l'attente de la tâche de fond pendant que
  `IDENTIFY` ou `FlushAsync` lisent, et expose `Count` ; les lectures restent sérialisées par le verrou
  Gateway.
- **ADR 0004, façade.** La façade a grandi au-delà de l'ADR : `Rest`,
  `Interactions`, `Gateway`, `CreateGatewayClient`, `CreateShardedGatewayClient` et les options
  `UnimplementedRoutes`, `PrivilegedIntents` et `GatewayHeartbeatInterval`, décidés par les ADR 0005, 0007,
  0008 et 0009.
- **ADR 0004, amendement 04O.** L'amendement cite quatre plateformes, VR comprise ; `Platform` de la version de NetCord
  référencée (`1.0.0-beta.30`) n'a que `Desktop`, `Mobile` et `Web`. L'état, le seed et son message n'en connaissent que
  trois, et toute autre valeur est refusée, y compris le `VR` d'un NetCord plus récent.
- **ADR 0004, journal.** Le journal a le même contrat (photographie détachée, une entrée par tentative, jetons
  masqués) ; sa mise en œuvre est dans [`rest-pipeline.md`](rest-pipeline.md), « Journal REST ».
- **ADR 0014, opérations.** `CheckGroupDmRecipientAdd` n'est pas dans l'ADR : elle porte les contrôles du `PUT`
  qui lisent l'état.
- **ADR 0014, `POST /users/@me/channels`** (§§ 2 et 4, UR-003). La route rend 400 `50033` avec `access_tokens`
  (ADR : 403 `50025`) et pour un destinataire inconnu (ADR : 404 `10013`), et 400 `50007` pour un destinataire bot,
  autre bot compris (ADR : 403 `50007`, le bot lui seul). Le `PUT …/recipients/{user_id}` garde 403 `50025`.
- **ADR 0004, amendement 04B, tableau de visibilité** (UR-001, UR-019). Le profil est propre à chaque opération : les
  sous-ressources observées d'une guilde sans le bot rendent 404 `10004` (ADR : 403 `50001` pour toutes), et les
  commandes d'une guilde inconnue rendent 403 `50001` (ADR : 404 `10004`). L'exemple de l'amendement, où
  `GetGuildRolesAsync` attend `50001`, reçoit `10004`.

## Écarts entre le code et l'ADR 0007

Aucun ne change une décision.

- **Lien message ↔ interaction** (§ 6) : l'ADR dit les messages « liés à leur interaction et, s'ils sont
  éphémères, à l'utilisateur qui les voit ». Le lien interaction → message est gardé par l'interaction
  (`ResponseMessageId`, `FollowupIds`, `_interactionMessageIds`). Le message ne porte que ce que Discord en
  montre (`MessageEntity.Interaction`, M2-15 : les **ID** de l'interaction d'origine, pas l'entité) ; le
  destinataire d'un éphémère n'y est pas : il se retrouve par l'interaction (`EphemeralRecipientUnderLock`).

## À implémenter

| ID | Quoi |
| --- | --- |
| M4-REST-08F | ADR 0023 : reste du journal d'audit (événements planifiés, scènes, auto-modération : actions, objets liés, auteur d'un événement seedé) (« Journal d'audit ») |

## Tests

`tests/Enx.NetCord.Testing.Tests/State/` : `FakeDiscordStateTests`, `StateChangeFlowTests` (atomicité,
numéros, abonnement), `SnowflakeGeneratorTests` et `VirtualTimeProviderTests` (IDs, horloge), `GuildAccessTests`
(tableau de visibilité), `GuildStateTests` (propriétaire, départ), `MemberRemovalStateTests`, `MemberUpdateStateTests`,
`ChannelStateTests`, `ChannelUpdateStateTests` (conversion en `Fixture` et en `Bot`, parent, bornes),
`ChannelRemovalStateTests`, `PrivateChannelStateTests`, `MessageStateTests`, `PinStateTests`,
`ReactionStateTests`, `EmojiStateTests`, `TypingStateTests`, `RoleStateTests`, `UserUpdateTests`, `RouteScopeStateTests`,
`RoutePermissionStateTests` et `PermissionRecheckStateTests` (rejugement des permissions sous le verrou),
`VoiceStateStateTests`, `PresenceStateTests`, `ReplyEditStateTests`, `InteractionResponseReplyStateTests` ;
`ChannelRemovalStateTests` couvre aussi les éphémères et la purge avec le salon, et
`Interactions/InteractionCallbackStateTests` la réponse initiale dans l'état ;
`Interactions/InteractionMessageFieldsTests` les champs d'interaction des messages de réponse (REST, Gateway,
`resolved.messages`), et `Conformance/Rest/InteractionWebhookConformanceTests` leur forme contre le contrat strict.
`tests/Enx.NetCord.Testing.Tests/Facade/` : `DiscordSeedTests`, `SeedChannelTests`, `SeedChannelNameTests`,
`SeedPrivateChannelTests`, `SeedBanTests`, `SeedRemoveMemberTests`, `SeedMemberOptionsTests`, `SeedMemberGesturesTests`,
`SeedMemberGatewayTests`, `SeedRoleTests`, `SeedRoleGatewayTests`, `SeedPinnedMessageTests`, `SeedPinTests`,
`SeedMessageStickersTests`, `SeedMessageStickersGatewayTests`, `SeedPermissionOverwriteTests`,
`SeedReactionTests`, `SeedEmojiTests`, `SeedReplyTests`, `SeedReplyGatewayTests`, `SeedPresenceTests`, `SeedPresenceGatewayTests`, `SeedVoiceTests`, `SeedVoiceGatewayTests`, `SeedGesturesTests`, `SeedGesturesGatewayTests`, `SeedMessageComponentsTests`, `SeedMessageComponentsGatewayTests`, `SeedCommandPermissionsTests`, `FakeDiscordIdentityTests`, `FakeDiscordLifetimeTests`, `FakeDiscordRestTests`.
Pour ce que la Gateway dit au bot, avec un vrai `GatewayClient` : `Gateway/ChannelVisibilityTests` (salon masqué, silence,
events réservés, op 4) et `Gateway/ThreadDispatchTests` (fils vus et non vus, gain d'accès).
Pour le salon privé sans le bot : `PrivateChannelStateTests`, `GuildAccessTests` et `StateChangeFlowTests` (état),
`Facade/SeedPrivateChannelTests` (API publique), `Facade/SeedPrivateChannelGatewayTests` (rien n'est reçu par un vrai
`GatewayClient`) et `Rest/Channels/PrivateChannelWithoutBotRouteTests` (403 `50001` de chaque route de salon).
`Architecture/RestIsolationTests` vérifie qu'aucun fichier de `Rest/` ne passe `StateCaller.Fixture` ni
n'appelle une lecture réservée au seed (`FindGuild`, `FindMember`…).
