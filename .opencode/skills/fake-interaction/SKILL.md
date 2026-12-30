---
name: Fake interaction
description: Recette pour ajouter un type d'interaction (slash/user/message command, autocomplete, bouton, menus, modal, entry point) ou un type de callback au faux Discord, avec builder, capture des réponses, règles Discord, harnais NetCord.Services et tests.
---

# Ajouter une interaction

Cette skill donne la **recette**. Ce qui existe (types, ordre des refus, messages exacts, tableaux
d'état, hypothèses) est décrit dans [`docs/technical/interactions.md`](../../../docs/technical/interactions.md)
(requêtes, payload, voies, callback, routes à jeton, `InteractionResult`),
[`docs/technical/state.md`](../../../docs/technical/state.md) (« Interactions dans l'état ») et
[`docs/technical/services.md`](../../../docs/technical/services.md) (harnais). Lis-les avant
d'écrire du code, et mets-les à jour dans la même tâche. Décision : [ADR 0007](../../../docs/adr/0007-interaction-model.md)
et ses amendements 07B/07C/07D.

## 1. Sources

- `discord-api-docs/developers/interactions/receiving-and-responding.mdx` (objet interaction,
  types, callbacks, followups, 3 s / 15 min), `application-commands.mdx` (options, sous-commandes,
  autocomplete, `resolved`), `developers/components/reference.mdx` (types, `custom_id`, modals,
  Components V2 avec flag `IS_COMPONENTS_V2`).
- NetCord : `NetCord/Interaction.cs` (`CreateFromJson` → classe concrète selon `type` /
  `data.type` / `data.component_type`), `NetCord/JsonModels/JsonInteraction*.cs`,
  `NetCord/Rest/InteractionCallback*.cs`, `NetCord.Services/**/…Contexts.cs`.
- shardix : `packages/testing/src/index.ts` (`mockInteraction`, `executeInteraction`).

## 2. Requête (`src/Enx.NetCord.Testing/Interactions/`)

Modèle et contrôles : `interactions.md`, « Requêtes » et « Contrôles d'état à la création ».

- Une requête par famille, sous-classe d'`InteractionRequest` (namespace public
  `Enx.NetCord.Testing`) : contexte positionnel (action, utilisateur, lieu/cible), facultatif
  fluent, **une méthode par type d'option** (`WithString`, `WithInteger`, `WithUser`…), jamais
  de `WithOption(name, object)`. Ex. : `discord.Interactions.SlashCommand("config roles add",
  alice, general.Id).WithRole("role", mods)`.
- **Deux niveaux de validation** : l'appel fluent ne vérifie que ses arguments
  (`ArgumentException`, via `InteractionArguments`) ; tout ce qui lit l'état est vérifié à
  l'exécution, **sous le verrou, avant toute allocation**, et lève `InvalidOperationException`
  (jamais une erreur Discord). Un refus ne publie aucun fait et n'écrit rien dans le journal.
- **Création = une mutation d'état** (`FakeDiscordState.Create…Interaction`, dans
  `State/FakeDiscordState.Interactions.cs`) : sans `StateCaller` (seul appelant : le test), tous
  les IDs alloués **avant** d'écrire, interaction indexée par ID et par jeton, fait
  `InteractionCreated(Creation)`. Le fait porte l'`InteractionCreation` complète : les trois voies
  de livraison projettent les **mêmes octets** avec `InteractionWire.Serialize(creation, applicationId)`.
  Une nouvelle famille écrit **seulement ses contrôles** (bot par `InteractionBotIdUnderLock`, salon
  par `ResolveInteractionChannelUnderLock`, invocateur par `ResolveInvokerUnderLock`, permissions par
  `InvocationPermissionsUnderLock`, puis ce qui lui est propre) et remet un `CommandInteractionDraft`
  à **`CommitCommandInteractionUnderLock`**, seule écriture (allocation, jeton, index, fait) ; ne
  jamais recopier l'allocation. Un champ propre au type (`TargetId`, `SourceMessageId`) est une
  propriété `init` d'`InteractionSnapshot`, projetée par `InteractionWire`.
- **Commandes : une seule résolution** (M2-11). Toute création d'une interaction de commande (slash,
  autocomplétion, `USER`, `MESSAGE`, et un futur entry point) appelle `ResolveInvokedCommandUnderLock`
  (`State/FakeDiscordState.CommandInvocations.cs`) **après** le salon et l'invocateur, **avant** la
  résolution des entités, et passe le résultat au brouillon (`Command = registered`) ; le commit n'en
  cherche jamais une autre (`data.id`, `data.guild_id`). Une règle de visibilité nouvelle s'ajoute, jamais
  dans une création, à `IsGlobalCommandUsable` si elle dépend du **lieu**, à `HiddenCommandMessageUnderLock`
  (`State/FakeDiscordState.CommandVisibility.cs`, M2-11B) si elle dépend de l'**invocateur** et de la définition, à
  `UninvocableCommandMessageUnderLock` (même fichier, M2-11C) si elle vaut pour **toute** commande, *ad hoc* comprise ; une
  commande cachée reste enregistrée (pas d'*ad hoc*). Règles et messages : `interactions.md`, « Validation contre le registre »,
  « Visibilité pour l'invocateur » et « Permissions qu'exige toute commande ».
- **Piège de test (M2-11C)** : un `@everyone` réduit par `SetRolePermissions` doit garder `VIEW_CHANNEL`, `SEND_MESSAGES` et
  `USE_APPLICATION_COMMANDS` pour qu'un membre ordinaire invoque une commande, et un membre en timeout n'en invoque aucune, là où
  l'application est installée. Pour lire les permissions d'un tel membre dans un payload, passer par `ModalSubmit`, qui n'exige rien.
- **Piège de test (M2-11B)** : une commande à `default_member_permissions` est refusée au membre seedé sans rôle ;
  lui donner un rôle (`SeededRoleOptions.Permissions`) ou `guild.SetCommandPermissions`. Le propriétaire et un
  administrateur passent toujours : ne pas prouver un refus avec eux.
- **Piège de test (M2-11)** : dès qu'une commande est visible (guilde du salon ou globale), un nom non
  enregistré lève `InvalidOperationException`. Un test qui veut une commande *ad hoc* l'invoque là où rien
  n'est visible (autre guilde, DM sans globale) ; un test qui a enregistré des commandes (REST ou harnais)
  et veut un nom inconnu du **service** l'enregistre aussi par REST (le service rend `NotFoundResult`) ;
  une autocomplétion vise une option `autocomplete: true` de la définition.
- Une entité de `resolved` qui demande une projection REST (message de `MessageWire.ToResponse`) est
  capturée **sous le verrou** avec tout ce que la projection lit (`ResolvedMessage.Users`) : la
  projection hors verrou ne rappelle jamais `FindUser` ni l'état.
- API : la méthode publique rend le type annoncé par l'ADR (`InteractionRequest` pour `UserCommand`,
  `MessageCommand`, `Autocomplete`, `Button` et les menus ; `ModalSubmitRequest` pour `ModalSubmit`) ; la classe concrète reste **interne** tant que l'ADR ne lui donne
  pas de `With…` public. Nom d'une commande de menu contextuel : `InteractionArguments.ValidateContextMenuName`
  (casse mixte et espaces permis), jamais `ValidateName` (réservé à `CHAT_INPUT` et aux options).
- Une requête dérivée d'une autre (`Autocomplete` depuis `SlashCommandRequest`) **copie** à l'appel
  les options et la locale : modifier la requête source ensuite ne la change pas.
- Composant ou modal : même commit (`CommitCommandInteractionUnderLock`), le brouillon porte en plus
  `CustomId`, `SourceMessage`, `Component` ou `ModalSubmit` (propriétés `init`) ; le commit n'alloue de
  `data.id` de commande que pour les types 2 et 4. Des entités choisies (menu, champ de modal) se
  résolvent par `ResolveSelectedEntitiesUnderLock` (qui passe par `ResolveOptionsUnderLock`), jamais par
  une copie ; des fichiers (`FileUpload`) sont des options `Attachment` nommées par leur champ.
- **Composants d'un message** : tout lecteur qui reçoit des `components` de message les passe par
  `MessageComponents.Normalize` (`id`, défauts, champs du schéma de réponse) avant de les stocker ;
  `keepAllFields: true` seulement pour lire un modal. Un champ envoyé `null` y est un champ omis ; si le schéma de réponse admet
  `null`, le dire dans `Defaults` (`"null"`) ou à côté de l'`url` d'un bouton, dans `Write`. **Une seule projection de message** :
  `MessageWire.ToResponse` (composants gardés compris) pour tout chemin (`GET`, dispatchs, payload,
  `resolved.messages`, `resource.message`, routes à jeton, `InteractionResult`) ; ne jamais ajouter
  une seconde projection ni de post-traitement. `MessageEntity.Components` n'est **jamais** `null`
  (`[]` = aucun, seed compris) et toute liste stockée est normalisée : un composant trouvé a toujours un
  `id`, d'où `ComponentInteractionData.ComponentId` en `int` (ne jamais réintroduire un `id` facultatif ni
  un message « non contrôlé »). Détail : `interactions.md`, « Composants d'un message ».
- **Composant que la spec a et que NetCord n'a pas** (24, 25, 26, 28) : ne pas l'ajouter aux listes de
  positions (`ComponentValidation` pour un message, `ComponentValidation.Modals` pour un modal) ; il est alors
  refusé `50035` à son `type`. Ligne ➖ propre dans `interactions.md`, sans rétrograder le composant qui le
  contiendrait ; test par corps brut (`ComponentsUnknownToNetCordTests`). Quand NetCord l'expose, le test
  sur `ComponentType` échoue : l'ajouter à la liste, à la normalisation et, pour un modal, à
  `ModalSubmissions`. Un composant de modal que NetCord gagne fait aussi échouer
  `ModalComponentValidationTests.EveryComponent_Covers…` : l'ajouter à `EveryComponent`.
- **Piège de test (PAR-INT-05B)** : le callback 9 juge toute la structure d'un modal (`rest-validation.md`, « Composants
  d'un modal ») ; un modal écrit dans un test doit être complet : `type`, `label` d'un `Label`, `custom_id` uniques,
  `style`, 2 options pour un `RadioGroup`, `required: false` avec `min_values: 0`. Corriger les données, pas la règle. Un refus
  nouveau s'ajoute à `ModalComponentValidationTests.Refusals`, joué en voie directe et par dispatch.
- Payload : DTO internes de `Serialization/InteractionPayloads.cs`, champs facultatifs du
  contexte **omis** (pas `null`) ; `value` d'option par `InteractionOptionValue` + convertisseur
  fermé. Les projections partagées (`UserWire.ToUser`, `RoleWire.ToRole`, `MessageWire.CdnHost`)
  sont **lues** depuis `Rest/Routes/**`, jamais modifiées par cette famille.
- Permissions : **un seul fichier**, `State/FakeDiscordState.Permissions.cs`. Ne jamais recalculer
  un OR de rôles ailleurs ; les overwrites du salon y sont lus. Une valeur **montrée** se lit par
  `ChannelPermissionsUnderLock`, une règle **appliquée** par `EffectivePermissionsUnderLock`, et « est administrateur » par
  `IsOwnerOrAdministrator` : le bit `ADMINISTRATOR` d'un overwrite est montré, jamais appliqué.
- Refus faute d'une permission de l'invocateur : cause et remède viennent d'`ExplainLackedPermissionsUnderLock` (timeout, permission
  implicite, rôle à donner, overwrite à lever, avec l'appel exact) ; ne pas écrire un autre texte. Suivre tout le remède doit
  suffire : une cause nouvelle s'ajoute à `ChannelOverwriteInvocationTests`, qui suit le message pour chaque combinaison.
- `CreatedAt` d'une interaction = l'instant lu par la mutation, pas `Snowflake.CreatedAt(id)` :
  les bornes 3 s / 15 min s'y comparent.
- Piège : le salon d'une interaction doit être « messageable » (`ChannelTraits.Of(kind)`) ; un
  group DM, un DM entre deux utilisateurs et une guilde où l'application n'est pas installée exigent
  `WithUserInstall()`, sinon refus local.
  « Installée » = bot membre, ou `guild.InstallApplication()` (sans utilisateur bot, amendement 04L de l'ADR 0004) :
  toujours `_access.IsApplicationInstalled(guild)`, jamais l'adhésion du bot ni `ApplicationAuthorized`.
- **DM du bot = `IsBotDm(channel)`, jamais `Kind == Dm` seul** ni « sans guilde et pas un group DM » (M2-13G,
  amendement 14B de l'ADR 0014) : un DM peut être entre deux utilisateurs (`Seed.DMChannelBetween`), sans le bot, comme un
  group DM (`withBot: false`). `context` 2, clé `"1"` seule ; le bot y lit ses messages par le jeton seulement. Une règle
  de salon privé se teste dans les quatre : `PrivateChannelWithoutBotInteractionTests` (`Seed(group)`). Détail :
  `interactions.md`, « Salon privé sans le bot ».
- **Installations** (M2-13B, amendement 07D) : toute création porte un `InteractionPlace` (`Context`,
  `Owners`) dans son brouillon. Requête à lieu propre : `ResolveInteractionChannelUnderLock`, puis
  `WrittenOwners` pour une commande. Requête née d'un message ou d'une interaction : clés héritées, réduites par
  `InheritedOwnersUnderLock`, et `UserInstallRefusal` redéfini pour refuser `WithUserInstall()` à l'appel.
  Le payload et `app_permissions` à la racine se tirent des clés **écrites**. La clé `"0"` n'implique pas que le bot
  soit membre : lire son adhésion par `TryGetValue`, jamais `_members[(guilde, bot)]`. Détail : `interactions.md`,
  « Installation par l'utilisateur » et « Application installée sans utilisateur bot ».
- **Éphémère forcé** (M2-13E, M2-11C) : dans une guilde où l'application n'est pas installée, sans `USE_EXTERNAL_APPS`,
  `USE_APPLICATION_COMMANDS` ou `SEND_MESSAGES` de l'invocateur, tout message créé est éphémère (`InteractionSnapshot.ForcesEphemeral`, posé par le
  commit). Un chemin qui **crée** un message d'interaction lit ses `flags` par `ResponseFlags(interaction, flags)`, jamais
  directement. Piège de test : un `@everyone` réduit par `SetRolePermissions` doit garder ces trois bits pour qu'une réponse
  reste publique dans cette guilde.
- **Salons partiels** (`resolved.channels` et `channel` racine) : `app_permissions` = permissions de l'**utilisateur
  bot**, omis s'il n'est pas membre de la guilde, quelles que soient les clés ; ce n'est pas la valeur racine. Toute
  nouvelle création remplit `ChannelAppPermissions` (`required`) avec le troisième élément
  d'`InvocationPermissionsUnderLock`. NetCord ne lit pas ce champ : le tester sur le payload brut (`Materialize`).
- **Piège de test** : pour une guilde installée sans le bot qui en a eu un, retirer le bot **puis** appeler
  `guild.InstallApplication()` : le départ du bot met fin à l'installation.
- **Piège de test** : `@everyone` a par défaut les quatre bits de `ResponsePermissions` ; pour savoir de qui
  dérive `app_permissions`, réduire ce rôle par `guild.SetRolePermissions(guild.Id, …)`, bot membre ou non
  (`UserInstallInteractionTests.Seed`) ; un rôle propre au bot reçoit ses permissions à sa création
  (`SeededRoleOptions`). Jamais par le REST du bot : c'est du décor. Une commande enregistrée sans `IntegrationTypes`
  vaut `[0]` : invisible dans une guilde où l'application n'est pas installée.

## 3. Exécution et capture (`Interactions/`)

Voies, transports, réponse initiale, routes à jeton, `InteractionResult` et attentes :
`interactions.md` (« Voies de livraison », « Réponse initiale », « Routes à jeton »,
« `InteractionResult` »).

- Voie directe : `request.ExecuteAsync(handler, options, ct)` → `Materialize` → relecture par
  `Discord.SerializerOptions` → `Interaction.CreateFromJson(json, guild, delegate, client)`.
  Le delegate dépend du transport (`Gateway` : pipeline REST ; `Http` : `callback.Serialize()` +
  `RespondInline`). `guild` aussi (`FakeDiscordInteractions.CachedGuild`) : `Gateway` ⇒ la guilde du cache
  NetCord, `Http` et DM ⇒ `null` (comme NetCord). **Jamais de seconde projection d'une guilde** : la
  `GuildProjection` de l'état (`ProjectInteractionGuild`), écrite par `GuildDispatches.WriteGuildCreate`, relue
  en `JsonGuild` et construite par `ImmutableGatewayClientCacheProvider.FromJson` (`InteractionGuildCache`) ;
  un champ ajouté au `GUILD_CREATE` arrive tout seul dans `Interaction.Guild`. Détail : `interactions.md`,
  « `Interaction.Guild` ». Le client par défaut est **possédé par le fake** (créé paresseusement, disposé
  par `FakeDiscord.DisposeAsync`) : l'objet `Interaction` reste utilisable après `ExecuteAsync`.
- **Une capture, deux entrées** : la route de callback et l'entrée inline appellent le même
  lecteur sans état (`InteractionCallbackValidators.TryRead`) puis la même mutation
  (`FakeDiscordState.RespondToInteraction`). Ne jamais écrire un second chemin de capture.
- Corps de message (callback 4/5/7, followups, `@original`, édition) : lire par les lecteurs
  partagés de `Rest/MessageFormReaders.cs` (`TryReadBody`, `ReadAllowedMentions`,
  `ReadNewAttachments` ou `ReadAttachmentMetadata` + `ReadFiles`), jamais par une copie. Les
  paramètres `rejectParseWithList` et `checkTitleLength` valent `true` partout (UR-042) ; une
  nouvelle route de message choisit sa valeur par la règle de Discord, pas par copie. Ces lecteurs
  portent aussi les limites d'envoi (`40005`, avant le JSON) : ne jamais lire un corps de message
  autrement. Toute écriture d'embeds dans l'état (création, mise à jour, édition) règle **d'abord** les
  pièces, puis passe les embeds par `AttachmentLinks.Rewrite(embeds, channelId, pièces du message)` ;
  jamais `message.Embeds.AddRange(embeds)` brut. Détail : `interactions.md`, « Limites d'envoi » et
  « Réécriture `attachment://` ».
- **Mentions** : tout texte écrit dans l'état (`content`, ou Text Display d'un message Components V2) passe par
  `ApplyMentions` (création) ou `RebuildEditedMentions` (édition, **après** l'écriture du contenu, des composants et des
  drapeaux ; elle ne fait rien si le texte n'est pas réécrit), avec l'`allowed_mentions` reçu ou `null`. Ne jamais
  choisir un défaut dans l'appelant : `DefaultAllowedMentions` le tire du message **écrit** (`MessageEntity.Interaction` non nul ⇒ utilisateurs seuls), donc un
  message créé par une interaction doit recevoir son `Interaction` **avant** l'appel. Test d'un ping de rôle ou d'`@everyone`
  par une réponse : `AllowedMentions = AllowedMentionsProperties.All`. Détail : `state.md`, « Texte lu pour les
  mentions », « Mentions par défaut » et « Mentions d'une édition ».
- **Permissions d'écriture** (PAR-PERM-04, PAR-PERM-06B) : toute écriture d'un message par une interaction passe à
  `ApplyMentions`, `RebuildEditedMentions` ou `ApplyInteractionEditUnderLock` la valeur
  `InteractionWritePermissions(interaction.Snapshot)` de l'interaction **qui écrit** (mentions et emojis d'une autre
  guilde), jamais `MessageWritePermissions.All` ni une permission recalculée ; un `tts` créé suit `Snapshot.MaySendTts`,
  jamais l'`app_permissions` envoyée, dont le masque `ResponsePermissions` efface ce bit. Filtre, jamais un refus. Piège
  de test : le bot seedé est administrateur ; pour un filtre, `Seed.Guild(…, botPermissions: 0)`, un `@everyone` réduit
  et `SetPermissionOverwrite(discord.ApplicationId, …)` (`InteractionWritePermissionTests`). Sans le bot, c'est
  `@everyone` (application installée) ou l'invocateur (installation utilisateur) qu'il faut régler ; un salon privé
  garde tout, sauf l'emoji d'une guilde hors du DM du bot (`:nom:`, `ExternalEmojiWriteTests`). Détail :
  `interactions.md`, « Permissions d'écriture ».
- **Écrire dans un fil** (M4-REST-01F) : un message non éphémère créé par un jeton (interaction, webhook) s'écrit toujours par
  `UnarchiveForNewMessageUnderLock(channel, now)` puis `StoreMessageUnderLock(channel, message, now)`, **une fois tous les ID
  alloués** (pièces, composants, sondage), jamais par `_messages.Add` ; aucun membre ajouté, aucun verrou jugé. Une édition
  par jeton refuse d'abord un fil archivé (`IsInArchivedThreadUnderLock`, `50083`). Une nouvelle famille d'interaction passe
  par `CheckTakesInteractions` (fil archivé, salon sans messages). Test : ordre des faits lu par `State.SubscribeGateway()`,
  et générateur d'ID qui échoue sur la pièce jointe (rien d'écrit, fil toujours archivé ; `ThreadInteractionTests`). Une
  interaction dans un fil privé demande `thread.AddMember(user)`. Détail : `state.md`, « Webhooks et interactions ».
- **Éditer un message** (M4-REST-01I) : après les contrôles et avant toute écriture (acquittement compris),
  `PrepareEditedMediaUnderLock` alloue tous les ID (pièces, puis médias des composants) ; `ApplyEditedMedia` écrit ensuite.
  Jamais `AllocateAttachments` ni `CompleteComponents` une fois le message touché. Un nouveau chemin d'édition entre dans
  `EditAllocationTests`. Détail : `state.md`, « ID d'une édition ».
- **Refus gardés** : une liste par interaction (`InteractionEntity.RefusedAttempts`), écrite par
  celui qui refuse, **sous le verrou, avant** que la main revienne au bot. Le type d'une tentative
  refusée se lit **toujours** par `InteractionCallbackPeek.PeekType`, jamais par un second lecteur.
  `RejectedCallbacks` est la copie de cette liste prise dans le même `GetInteractionOutcome` que
  le reste ; statut et code d'un refus d'état : `InteractionCallbackRefusals.StatusOf(Reason)`.
  Ne jamais reconstruire les refus depuis le journal. Ni `Rest/` ni `Gateway/` ne lisent la liste
  (garde `Architecture/RefusalObservationTests`). Détail : `state.md`, « Réponse initiale ».
- **Une photographie ne lit jamais l'horloge** : deux `TakeResult` donnent les mêmes valeurs.
- **Réveil** (amendement 07C) : `GetInteractionOutcome(id, out changed)` arme le signal **sous le
  même verrou** que la photographie ; `SignalInteractionsObservedUnderLock()` le lève **sous le
  verrou du commit**. Règles de code :
  - Tout message qu'une interaction crée ou désigne est inscrit dans `_interactionMessageIds`
    **avant** son `Publish` ; un nouveau fait sur un message s'ajoute au `switch` de
    `ConcernsInteractionMessageUnderLock`.
  - Toute **source hors état** arme son signal **avant** de lire ce qu'il garde. Le journal REST
    (M2-03B) en est une : `TakeResult` arme `RestJournal.ArmAttachedSignal()`, lit
    `DiscordRecording.AttachedTo(id)`, **puis** l'état. Une source de plus = un `out Task` de plus à
    `TakeResult` et une continuation de plus dans `SignalWait.WaitAsync` (`Recording/`), posée sous le jeton `detach`
    (lié au jeton du test et à la fermeture du fake, annulé par l'attente dès sa reprise) : chaque continuation est retirée
    de son signal à la reprise **et** à l'abandon, sinon un signal muet en accumule une par tour.
  - **Rattachement au journal** : toute route qui agit pour une interaction (callback, routes à jeton,
    et toute route à jeton future) passe `interactionAttacher:` à `RouteBinding.Of` ; le crochet ne lit
    que `RouteParameters`, ne lève jamais et appelle une opération d'état en lecture seule qui rend un
    ID (`FindCallbackRouteInteraction`, `FindWebhookRouteInteraction`), inscrite dans
    `AllowedUnguardedMembers`. Rattacher aussi les refus (validation, `50027`, `10015`) : c'est ce que
    `InteractionResult.Requests` montre. `Requests` rend les **instances** de `Recorded.Requests`
    (`DiscordRecording.AttachedTo`), jamais une nouvelle projection. Détail : `interactions.md`,
    « Rattachement au journal ».
  - **Piège** : `CancellationTokenSource.Cancel()` exécute ses callbacks en synchrone, et
    `Task.WaitAsync(token)` n'a pas de continuations asynchrones ; ni `ConfigureAwait(false)` ni
    `ConfigureAwaitOptions.ForceYielding` (qui ne cède que sur une tâche déjà terminée) n'y
    changent rien : la suite de l'attente tournerait **dans** `DisposeAsync` ou le `Cancel()` du
    test. Toute attente du fake sur un signal ou un jeton passe donc par un relais
    `TaskCompletionSource(RunContinuationsAsynchronously)` (`SignalWait.WaitAsync`, à réutiliser, jamais à recopier ;
    signal par `ContinueWith`, jeton par `UnsafeRegister`). Sans ce relais, un `Cancel()` du
    fake (ex. `_disposal` dans `Close()`) exécuterait du code de waiter dans `DisposeAsync`.
  - **Tout `TaskCompletionSource` de `src/`** (signal, relais, attente de la Gateway ou du pipeline) est
    créé avec `RunContinuationsAsynchronously` : garde `Architecture/AsynchronousContinuationsTests`
    (analyse textuelle). Elle voit `new TaskCompletionSource(…)` et un `new(…)` à type cible affecté,
    initialisé ou rendu par `=>` d'un membre que le même type (parties `partial` comprises) déclare `TaskCompletionSource` ;
    écrire explicitement une création après `return`, passée en argument ou dans une branche d'un
    ternaire (`_t = prêt ? new() : null`).
  - Tests de réveil : garde de 5 s par `WaitAsync(TimeSpan, ct)`, `IsCompleted == false` avant le
    geste qui réveille ; non-régression : continuation `ExecuteSynchronously` qui note
    `insideDispose && thread == thread du dispose`
    (`Interactions/InteractionResultApiTests.cs`, `…NeverResumesTheWaitInside…`). Pour prouver qu'un
    waiter ne tourne pas **dans** l'appel du bot : condition qui, une fois le changement visible, bloque
    sur un `ManualResetEventSlim` levé après le retour de l'appel (`Wait(Guard)` noté puis vérifié)
    (`Interactions/WaitForAsyncWakeTests.cs`).
- **Pièges NetCord** :
  - `InteractionCallbackResponseResource` déréférence `resource` sans garde : `with_response`
    sur 1/5/6/8/9 (sans `resource` selon la spec) ferait lever NetCord. Comportement du fake (6/7,
    `response_message_loading`) : `interactions.md`, « Particularités de NetCord et pièges de test ».
  - `MessageType.ApplicationCommand` (20) et `ContextMenuCommand` (23) ; `MessageFlags` n'a pas de
    `None` (`default`).
  - `UserCommandInteractionData` indexe `resolved.members[target_id]` **dès que `members` existe** :
    ne jamais écrire `members` (même vide) quand la cible n'est pas membre, sinon NetCord lève
    `KeyNotFoundException`. `MessageCommandInteractionData` lit `resolved.messages[target_id]` sans garde.
  - `ApplicationCommandOptionChoice` (NetCord) expose `ValueString`/`ValueNumeric`, pas `Value`.
  - Propriétés de composants NetCord : un menu est de **premier niveau** (`IMessageComponentProperties`,
    NetCord l'enveloppe dans une rangée) ; un bouton passe par `ActionRowProperties`. NetCord envoie un
    `ComponentType` parasite sur ses menus d'entités (retiré par la normalisation).
  - `UserMenuInteractionData.SelectedValues` (et `Role`/`Mentionable`/`Channel`) **masque** la liste d'ID :
    c'est la liste typée (`GuildInteractionUser` en guilde). `MessageComponentInteraction` exige
    `message` ; `ModalInteractionData` ne lit au premier niveau que `Label` et `TextDisplay`.
  - Une guilde seedée a un propriétaire créé par le seed (membre) : `Guild.UserCount` d'une guilde seedée avec
    deux membres vaut 4 (propriétaire, bot, deux membres) ; `Guild.Users` n'a que le bot et
    les membres en vocal (sans `GUILD_PRESENCES`).
  - Tests de composant : créer le message par une réponse d'interaction
    (`ComponentInteractionTests.PanelAsync`, un `POST …/callback` au journal), par `SendMessageAsync`, ou par
    le seed (`channel.Message(content, discord.ApplicationId, options: new SeededMessageOptions { Components = … })`,
    rien au journal ; `ComponentsV2 = true` et contenu vide pour un message V2) : les trois sont contrôlés pareil.
  - Message V2 côté NetCord : `ComponentContainer.Components` expose la rangée d'un menu comme le **menu**
    lui-même (`StringMenu`, pas `ActionRow`) ; pour prouver la rangée et son `id`, lire le JSON
    (`Materialize`). `ComponentSection.Accessory` est le bouton (`Button`). Exemples :
    `Interactions/ComponentsV2InteractionTests`.
- Messages d'interaction : un éphémère vit **hors de `_messages`** (`_ephemeralMessages`), sa place
  est fixée à la création ; ne l'exposer à aucune route de salon. Le seul retrait d'un salon est
  `RemoveChannelUnderLock`. Détail : `state.md`, « Éphémères ».
- Conformité des routes d'interaction : une route à jeton à ajouter se range dans
  `Rest/Routes/{Interactions,Webhooks}/`, s'enregistre dans `RestRoutes.Bindings`, appelle l'état
  sans `StateCaller` et s'ajoute à `AllowedUnguardedMembers` de
  `tests/…/Architecture/RestIsolationTests.cs` (comme toute opération d'état à jeton appelée
  depuis `Rest/`). Ses refus passent par `InteractionCallbackRefusals.ToError` /
  `WebhookRoutes.ToError`, jamais par du JSON d'erreur écrit à la main. Ordre des refus : `interactions.md`.
  Les clés à jeton servent aussi les webhooks entrants : aiguiller par `IsApplicationWebhook(webhook_id)`
  (`interactions.md`, « Routes à jeton »).
- Règles Discord à respecter par tout nouveau type : un seul callback initial (`40060`), followup
  ou édition avant callback (`10015`), jeton expiré à 15 min via `TimeProvider` (`50027`), type de
  callback permis par `AllowedCallbackTypes` (`50035`), modal seulement depuis commande/composant,
  édition (callback 7, jeton, salon) qui viderait le message (`50006`, composants comptés ; jamais pour un message à stickers).
- **Sondage** (M4-REST-06C, ADR 0021) : tout chemin qui **modifie** un message refuse d'abord `message.Poll is not null`
  (`520003`), juste après l'avoir trouvé, avant l'état du fil et le reste ; un acquittement (6) n'est pas une modification.
  Tout chemin qui **crée** un message lit le `poll` par `PollValidation.ReadPoll`, le refuse sur un éphémère (dans la
  lecture si le corps a le drapeau, dans l'état après `ResponseFlags` sinon ; `DiscordError.EphemeralPoll`) et le crée par
  `CreatePoll(poll, now)` ; `StoreMessageUnderLock` l'indexe, un message déjà stocké demande `TrackPollUnderLock`. Une édition n'en ajoute un
  que par `AddsPoll` (réponse d'un 5 encore en chargement). Pièges de test : `MessageOptions` de NetCord n'a pas de `Poll`
  (JSON brut par `MessagesTestSupport.SendRawAsync`, ou premier followup) ; `PollTestContext` donne guilde, horloge et
  `Expire()` ; `State.FindOpenPolls()` lit l'index sans lancer la passe. Détail : `interactions.md`, « Sondages ».
- Tests : la relecture par NetCord prouve l'objet reçu ; la **forme JSON** se teste sur les octets
  de `discord.Interactions.Materialize(request, InteractionDelivery.Direct)` (interne). Tests de
  route : `tests/Enx.NetCord.Testing.Tests/Rest/Interactions/` (les routes à jeton y aussi, par les
  alias NetCord de `Interaction` : `SendFollowupMessageAsync`, `GetResponseAsync`…, et par
  `rest.SendInteractionFollowupMessageAsync(discord.ApplicationId, "no-such-token", …)` pour un
  jeton brut) ; expiration par `FakeTimeProvider.Advance(15 min − 1 ms)` puis `+1 ms`.
- **Voie Gateway** : `await request.DispatchAsync(ct)` avec un client prêt (`CreateGatewayClient`, `StartAsync`,
  `WaitForReadyAsync`) et un handler `InteractionCreate`. Une nouvelle famille redéfinit
  `FindTargetChannel(state)` (le salon visé, sans rien créer ni juger ; `null` si la cible n'existe pas) et s'ajoute à
  `Families` d'`InteractionDispatchAsyncTests`, qui prouve d'un coup la livraison, le payload et le refus sans
  création sur un mauvais shard. Tout ce qui peut échouer sans l'interaction passe **avant** le commit. Une assertion
  dans un handler `InteractionCreate` fait échouer le test à `DispatchAsync`, qui relance l'exception du handler (M3-08C) ;
  après une vraie suspension, seul `WaitForAsync(id, …)` la relance, avant sa condition ; dans le handler d'un **autre**
  event, elle reste dans le journal du client (mettre alors ce qu'il reçoit dans une file, examinée après la barrière).
  Le résultat d'un dispatch qui lève se lit par `GetResult(id)`, ID noté par le handler. Jamais d'appel depuis un handler.
  Détail : `interactions.md`, « Voie Gateway » et « Exceptions des handlers ».
- **Exceptions des handlers** : les lire dans `InteractionOutcomeSnapshot.HandlerFaults`, par le `TakeResult(…, out faults)`
  des contrôles d'interaction, et les relancer par `ThrowHandlerFaults` ; jamais dans `Rest/` ni `Gateway/`, jamais dans
  `InteractionResult`. Tests : suspendre par un signal du test ; pour retenir un handler **sans** le suspendre (la barrière
  l'attend alors), le bloquer (`ManualResetEventSlim.Wait(Ct)`, `World.BlockUntilAFaultIsKept`) ; un client qui se ferme
  n'est plus attendu par la barrière, donc son exception est toujours tardive.
- **Voie HTTP signée** : `await request.PostAsync(http, HttpBotTestSupport.EndpointUri, cancellationToken: Ct)` (`PingAsync` pour un
  `PING`), contre un bot de `HttpBotTestSupport` (`Interactions/Http/`) : `StartModulesAsync`, `StartAsync` (un handler) ou
  `StartHandwrittenAsync`. Détail : `hosting.md`, « Voie HTTP ». Pièges :
  - `TestServer` ne termine pas le corps à `CompleteAsync` et n'interrompt pas `SendAsync` à l'annulation : ne jamais lire une
    réponse jusqu'à la fin du flux ni attendre `SendAsync` sans `WaitAsync` ;
  - NetCord avale l'exception d'un handler : l'endpoint rend 200 sans corps. Une assertion dans le handler ne fait rien échouer :
    sortir la valeur par un `TaskCompletionSource` ;
  - ce que le bot fait après sa réponse s'attend par `WaitForAsync`, sur ce que le test affirme : `Followups` est à jour avant
    `Requests` ;
  - un appel retenu s'attend par `HttpBotTestSupport.WaitForHeldAsync`, jamais par un délai ; `.WaitAsync(Guard, Ct)` borne ce
    qu'une régression bloquerait ;
  - une nouvelle route à jeton se lie par `WebhookRoutes.Bind`, qui la retient pendant une livraison ;
  - deux fakes à l'ID d'application par défaut ont la même clé : en donner un autre pour tester une clé étrangère.

## 4. Harnais Services (`src/Enx.NetCord.Testing.Services/`)

Modèle, cycle de vie et messages : `services.md`.

- Le harnais **compose l'API publique du cœur** (`CreateGatewayClient`, `CreateRestClient`,
  `request.ExecuteAsync(handler, options)`, `request.DispatchAsync`, `Gateway.FlushAsync`) : jamais d'`InternalsVisibleTo` ni de second chemin
  d'exécution. Un besoin d'API interne du cœur = tâche pour l'`architect`.
- Un service inscrit = une `ServiceRegistration` (famille, transport, type d'interaction, délégué
  `ServiceExecutor`) ; une famille d'interactions (commandes, composants) a sa fabrique
  `ServiceRegistration.For…` et sa table dans `KnownContexts` ; routage, recouvrement, scope et
  relance sont communs, ne pas les dupliquer. Le harnais ne lit jamais le `custom_id` : le service
  NetCord choisit son handler (inconnu ⇒ `NotFoundResult` rendu).
- **Client connecté** (`ConnectGateway`, `AddCommands`) : une exécution lancée par un event s'inscrit dans
  l'`ExecutionJournal` par la **première instruction** du handler, avant tout `await` (sinon la Gateway peut être
  au repos sans elle), et l'issue y est notée avant toute sortie. Commande texte : aucune exception ne sort du handler (NetCord
  l'avalerait), elle est relancée à la lecture. Interaction : l'exception de l'**exécution** sort, et le cœur la relance ;
  un refus de `Route` ne sort jamais (`services.md`, « Interaction par dispatch »). Une lecture = `FlushAsync`, la tâche de l'exécution, `FlushAsync` ; jamais de délai.
- Commandes texte : `var id = general.Message("!ping", alice)` **après** `BuildAsync`, puis
  `(await bot.WaitForCommandAsync(id, ct)).ShouldHaveSucceeded()` ; la réponse du bot se lit dans
  `discord.Recorded`. Le harnais demande `MessageContent` seulement si le test ne donne pas de configuration.
- Table des contextes : égalité **exacte** de `typeof(TContext)` (un contexte dérivé passe par une
  fabrique), construction par un délégué, jamais `Activator`/`MakeGenericType`.
- Relance : `ExceptionDispatchInfo.Throw` **seulement** sur `IExceptionResult` ; tout autre
  `IFailResult` est rendu dans `ServiceExecutionResult.Execution`.
- Tests (`tests/…/Services/`) : modules **publics** (exigence d'`AddModule<T>`) dans
  `ServicesTestModules.cs` ; DI testée avec un provider écrit à la main (`ScopingServiceProvider`,
  `FlatServiceProvider`), sans conteneur ; transport Http vérifié par `Callback.Entry == Inline`.
  `Context.Guild` n'existe que sur les contextes Gateway ; un module `Http…` lit `Context.Interaction.Guild`
  (`null`).
  Composants : panneau créé par `ComponentInteractionTests.PanelAsync` (internal, réponse directe en
  Gateway : compte pour **un** `POST …/callback` dans le journal), par une commande du harnais, ou par le
  seed (`SeededMessageOptions.Components`, rien au journal) ; flux de modal par `discord.Interactions.ModalSubmit(clic.Interaction)` sur le résultat du
  clic exécuté par le harnais.
  Commandes texte : modules dans `TextCommandTestModules.cs`. Module suspendu : `TestGate` fourni par
  `GateServiceProvider` (`Entered`, `Release`), jamais de délai ; avec un provider à scopes, la réponse du bot, reçue
  elle aussi, ouvre un second scope.
- Assertions du package (`Assertions/`, namespace racine) : elles n'utilisent que l'API publique du
  cœur (échec = `new FakeDiscordAssertionException(message, inner)` ; les formateurs du cœur restent
  internes, un formateur propre vit dans `Internal/`). Un test qui juge le **succès ou l'échec** d'une
  exécution, hors contrat du harnais lui-même, écrit `result.ShouldHaveSucceeded().ShouldHave…` /
  `result.ShouldHaveFailed<T>()` plutôt que `Assert.IsNotAssignableFrom<IFailResult>` ; une exception de
  type reader se provoque avec un type reader qui lève (`ThrowingTypeReader`,
  `ThrowingComponentTypeReader`) et se lit en `InnerException`.

### Host réel (`src/Enx.NetCord.Testing.Hosting/`)

Modèle, garde et messages : `hosting.md`, « Package Hosting ».

- Le package ne passe que par l'API publique du cœur (`Token`, `PublicKey`, `Create…Configuration`,
  `Gateway.WaitForReadyAsync`). Une option de NetCord.Hosting qui porte le transport se recopie **et** se scelle dans
  `HostWiring` ; `HostingOptionsDriftTests` échoue quand NetCord en ajoute une.
- `AddFakeDiscord(discord)` est le **dernier** enregistrement ; les modules et commandes minimales s'ajoutent sur le host
  construit (`host.AddApplicationCommandModule<T>()`, `host.AddSlashCommand(…)`) **avant** `StartAsync`.
- Tests (`tests/…/Hosting/`) : `HostingTestSupport.CreateBuilder()` (host vide, sans surveillance de fichiers), ou
  `WebApplication.CreateEmptyBuilder` avec `UseTestServer()` et `AddRouting()` ; `host.StartAsync(Ct)` puis
  `request.DispatchAsync(Ct)`, sans barrière entre les deux. L'exception d'un module se lit dans la réponse (*result
  handler* de NetCord), `DispatchAsync` ne la relance pas.
- `GetServices<IOptions<IDiscordOptions>>()` rend aussi l'`IOptions<>` générique ouvert, dont `.Value` lève : filtrer sur
  les types d'options connus.

## 5. Tests et parité

Tests dans `tests/Enx.NetCord.Testing.Tests/Interactions/` et `/Services/`, attribut
`[Parity("interaction:2/chat_input")]`, `[Parity("callback:4")]`, `[Parity("component:2")]`.
Mettre à jour `docs/parity/interactions.md`.

### Scénario de conformité (obligatoire, en plus des tests ci-dessus)

Tout handler REST enregistré, y compris les routes à jeton
(`POST /interactions/{interaction_id}/{interaction_token}/callback`,
`/webhooks/{webhook_id}/{webhook_token}…`), exige **au moins un** test non ignoré
`[Parity("METHOD /path")]` (clé exacte de la route) dans
`tests/Enx.NetCord.Testing.Conformance/Rest/`, à côté des autres familles
(`InteractionCallbackConformanceTests.cs`, `InteractionWebhookConformanceTests.cs`).

Le test exécute une interaction **en transport `Gateway`** : la réponse initiale part en REST.
L'entrée inline du transport `Http` ne passe pas par le journal REST, donc `Conforms(…,
"POST /interactions/…/callback")` y échouerait avec « never reached ». Le handler répond par le
vrai client NetCord, et le test **se termine par**
**`ContractAssert.Conforms(discord, "POST /interactions/{interaction_id}/{interaction_token}/callback")`**
(signature `Conforms(FakeDiscord discord, params string[] expectedOperations)` : ajouter les
routes de webhook atteintes ; citer aussi la route de callback).

Sans lui, la garde `ConformanceTests_EveryImplementedOperation_HasAScenarioTaggedWithItsKey`
fait échouer `dotnet test`. Il n'y a pas de liste d'exemptions (UR-013). `Conforms` valide
**toutes** les tentatives du journal, erreurs comprises (`40060`, `10015`, `50027`…), et exige
que chaque route citée ait été atteinte. Un test de conformité n'appelle jamais `Assert.Skip()`.
Un écart de schéma est un bug du fake (corriger `src/` ; un test `Skip` ne compte pas pour la
garde). Détail et régénération du contrat : `dotnet-test-conventions` § Conformité ; exemple de
style : `fake-rest-endpoint` § 4.

Check-list de fin : build sans warning, tests verts, **scénario de conformité `[Parity]` +
`ContractAssert.Conforms` ajouté pour chaque handler REST enregistré**,
`docs/parity/interactions.md` et `docs/technical/{interactions,state,services}.md` à jour, skill
mise à jour si convention nouvelle.
