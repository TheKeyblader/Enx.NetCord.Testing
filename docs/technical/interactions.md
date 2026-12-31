# Interactions — conception interne

> Domaine : `src/Enx.NetCord.Testing/Interactions/**`, `Rest/Routes/{Interactions,Webhooks}/**` et,
> dans `State/`, les fichiers `Interactions.cs`, `FakeDiscordState.Interactions.cs`,
> `FakeDiscordState.CommandInvocations.cs` et `FakeDiscordState.InteractionWebhooks.cs`. Tenu par l'`interactions-implementer`
> ([règles](README.md)). Le « pourquoi » est dans l'[ADR 0007](../adr/0007-interaction-model.md)
> (amendements 07B, 07C et 07D). Le harnais NetCord.Services est dans [`services.md`](services.md), la
> livraison par la Gateway dans [`gateway.md`](gateway.md), le modèle d'état (dictionnaires de
> messages, retrait d'un salon, verrou) dans [`state.md`](state.md), le pipeline REST dans
> [`rest-pipeline.md`](rest-pipeline.md).
>
> Livré : `SlashCommand`, `UserCommand`, `MessageCommand`, `SlashCommand(…).Autocomplete(…)`, leur
> validation contre les commandes visibles (M2-11), les
> composants (`Button` et les cinq menus), les deux `ModalSubmit`, les composants des messages
> d'interaction gardés dans l'état, la voie directe (deux transports, `Interaction.Guild` en transport
> `Gateway` compris), la voie Gateway (`DispatchAsync`, M3-08), la réponse initiale (route de
> callback et entrée inline, 6 et 7 compris), les sept routes à jeton, `InteractionResult` (dont
> `Requests`, les requêtes REST rattachées), `GetResult`, `WaitForAsync` (réveillé par l'état et par le
> journal), et l'installation par l'utilisateur (`WithUserInstall()`, M2-13B), salons privés sans le bot compris
> (M2-13G), et la voie HTTP signée (`PostAsync`, `PingAsync`, M5-02 : [`hosting.md`](hosting.md), « Voie HTTP »).

## Types et fichiers

| Type | Fichier | Rôle |
| --- | --- | --- |
| `FakeDiscordInteractions` | `Interactions/FakeDiscordInteractions.cs` | API publique : fabrique de requêtes, exécution directe, dispatch par la Gateway, entrée inline, photographie, attentes |
| `InteractionRequest`, `SlashCommandRequest`, `ModalSubmitRequest` | `InteractionRequest.cs`, `SlashCommandRequest.cs`, `ModalSubmitRequest.cs` | requêtes publiques ; elles ne lisent pas l'état avant l'exécution |
| `UserCommandRequest`, `MessageCommandRequest`, `AutocompleteRequest`, `ComponentRequest` | `ContextMenuCommandRequests.cs`, `AutocompleteRequest.cs`, `ComponentRequest.cs` | requêtes **internes**, rendues comme `InteractionRequest` (ADR 0007, API) |
| `InteractionArguments` | `InteractionArguments.cs` | contrôles d'arguments (`ArgumentException`) : noms, `custom_id`, valeurs choisies, locale, ID non nul, bornes |
| `InteractionWire` | `InteractionWire.cs` | projection d'une `InteractionCreation` vers `InteractionCreatePayload`, puis octets UTF-8 |
| `InteractionGuildCache` | `InteractionGuildCache.cs` | la `Guild` de NetCord passée à `Interaction.CreateFromJson` en transport `Gateway`, construite depuis la `GuildProjection` de l'état (voir « `Interaction.Guild` ») |
| `MessageComponents` | `State/MessageComponents.cs` | composants d'un message tels que l'état les garde : normalisation, recherche par `custom_id`, lectures |
| `CreateComponentInput`, `ModalFieldInput`, `CreateModalSubmitInput`, `ComponentInteractionData`, `SubmittedModalComponent`, `ModalSubmitData` | `State/ComponentInteractions.cs` | entrées des requêtes de composant et de modal, `data` projetée |
| `ModalSubmissions` | `State/ModalSubmissions.cs` | composants soumis d'un modal, sans l'état : contre le modal affiché, ou depuis les champs de la requête |
| `InteractionResult` & co | `InteractionExecution.cs` | résultat public, `InteractionTransport`, `InteractionExecutionOptions`, `InteractionCallbackEntry`, `InteractionModal` |
| `InteractionEntity`, `InteractionSnapshot`, `InteractionCreation` | `State/Interactions.cs` | l'interaction dans l'état, sa photographie, ce dont le payload est projeté |
| `FakeDiscordState.ResolveInvokedCommandUnderLock` & co | `State/FakeDiscordState.CommandInvocations.cs` | commandes visibles, résolution du nom, du chemin de sous-commande et contrôle des options contre la définition (M2-11) |
| `InteractionCallbackInput`, `InteractionCallbackOutcome`, `InteractionCallbackRefusal` | `State/Interactions.cs` | entrée, issue et raison de refus d'une réponse initiale |
| `InteractionWebhookMessageInput`, `InteractionWebhookOutcome`, `InteractionWebhookRefusal` | `State/Interactions.cs` | idem pour les routes à jeton |
| `InteractionCallbackValidators`, `InteractionCallbackPeek`, `InteractionCallbackRefusals` | `Rest/Routes/Interactions/` | lecteur structurel partagé, lecture indulgente du type, table refus → erreur |
| `InteractionRoutes`, `WebhookRoutes`, `WebhookValidators` | `Rest/Routes/{Interactions,Webhooks}/` | les huit liaisons de routes, chacune avec son crochet de rattachement `AttachToInteraction` |
| `DiscordRecording.AttachedTo` | `Recording/DiscordRecording.cs` | requêtes du journal rattachées à une interaction, mêmes instances que `Recorded.Requests` |
| `RestMessageProjection` | `Recording/RestMessageProjection.cs` | interne, statique : `ToRestMessage(message, state, client)`, seul chemin d'un message de l'état vers le `RestMessage` d'une photographie ; partagé avec `discord.Messages` ([`assertions.md`](assertions.md), « Messages d'un salon ») |
| `SignalWait` | `Recording/SignalWait.cs` | interne, statique : `WaitAsync(signal, otherSignal, disposal, cancellationToken)`, relais des attentes du test (voir « Attentes ») ; partagé avec `discord.Messages` |

## Requêtes

- Une requête ne vérifie que ses arguments, au moment de l'appel fluent : `InteractionArguments`
  lève `ArgumentException` (nom de commande ou d'option : 1 à 32 caractères, lettres minuscules,
  chiffres, `-`, `_`, devanagari et thaï ; chemin de `SlashCommand` : un à trois segments ;
  locale : liste de `reference.mdx` ; chaîne : 6 000 caractères au plus ; entier : ±(2^53 − 1) ;
  nombre : fini, ±2^53) ou `ArgumentOutOfRangeException` (ID nul, valeur hors borne).
- `SlashCommandRequest` garde les options dans l'ordre d'ajout (`InteractionOptionInput`, un champ
  utile par type). `WithAttachment` copie les octets. `Create` appelle
  `FakeDiscordState.CreateSlashCommandInteraction(CreateSlashCommandInput)`.
- `UserCommand(name, user, channel, targetUser)` et `MessageCommand(name, user, targetMessage)` :
  nom vérifié par `InteractionArguments.ValidateContextMenuName` (1 à 32 caractères, casse mixte et
  espaces permis, pas seulement des blancs), IDs non nuls. Ils appellent
  `CreateUserCommandInteraction` et `CreateMessageCommandInteraction`.
- `SlashCommandRequest.Autocomplete(focusedOption, input, type)` rend un `AutocompleteRequest` qui
  **copie** à l'appel les options déjà ajoutées et la locale, puis ajoute l'option tapée en dernier
  (`Focused = true`, saisie dans `String`) ; les `With…` ultérieurs sur la commande ne la changent
  pas. `type` : `String`, `Integer` ou `Double` (les seuls types qui admettent l'autocomplétion,
  `application-commands.mdx`), sinon `ArgumentOutOfRangeException`. La saisie est vérifiée par
  `ValidateAutocompleteInput` : chaîne ≤ 6 000 caractères ; entier : vide ou entier invariant dans
  ±(2^53 − 1) ; nombre : vide ou nombre invariant fini dans ±2^53 (le client n'envoie pas de nombre
  invalide). `Create` appelle `CreateSlashCommandInteraction` avec `IsAutocomplete = true`.
- `Button(customId, user, message)`, `StringMenu(…, params string[] values)`, `UserMenu`, `RoleMenu`,
  `MentionableMenu`, `ChannelMenu(…, params ulong[] ids)` (signatures de l'ADR 0007) rendent un
  `ComponentRequest` interne : `custom_id` de 1 à 100 caractères (`ValidateCustomId`), IDs non nuls ;
  valeurs ≤ 25, sans doublon ni `null` (`ValidateValues`, `ValidateIds`). `Create` appelle
  `CreateComponentInteraction`.
- `ModalSubmit(customId, user, channel)` et `ModalSubmit(InteractionResult opened)` rendent un
  `ModalSubmitRequest` public. Le second lève `ArgumentException` si `opened.Modal` est `null` ; il garde
  `opened.InteractionId` et le `custom_id` du modal. Champs (noms hors ADR, qui ne fixe que `WithText`
  et `WithValues` et renvoie le reste à M2-05) : `WithText` (≤ 4 000), `WithValues` (menu de chaînes),
  `WithUsers`, `WithRoles`, `WithMentionables`, `WithChannels`, `WithFile` (appel répété sur le même
  `custom_id` = fichier de plus, 10 au plus), `WithRadioGroup(customId, string? value)`,
  `WithCheckboxGroup`, `WithCheckbox(customId, bool)`. Un `custom_id` déjà rempli lève
  `ArgumentException` (sauf `WithFile` sur un `FileUpload`). Chaque champ devient un `ModalFieldInput`
  (`Type` = type de composant). Locale : celle de `WithLocale` (`InteractionRequest.HasLocale`), sinon,
  pour un modal affiché, celle de l'interaction d'origine (`null` passé à l'état). `Create` appelle
  `CreateModalSubmitInteraction`.
- `FakeDiscordInteractions.Materialize` vérifie que la requête vient de ce fake
  (`ArgumentException` sinon), puis `request.Create` (un commit) et `InteractionWire.Serialize`.

### Contrôles d'état à la création

Sous le verrou et avant toute allocation ; chaque écart est une `InvalidOperationException` (faute
du test). `CreateSlashCommandInteraction` (commande et autocomplétion) :

1. le fake a une identité de bot (`InteractionBotIdUnderLock`) ;
2. le salon existe ; une installation y autorise l'interaction (`ResolveInteractionChannelUnderLock` :
   guilde où l'application est installée, DM du bot, ou `WithUserInstall()` ; voir « Installation par
   l'utilisateur », « Lieu de l'interaction ») ; ce n'est pas un fil archivé, échu compris, et, en guilde, le salon accepte
   des messages (`CheckTakesInteractions`, `ChannelTraits.IsMessageable` ; le même contrôle vaut pour les composants et les
   modals) ;
3. l'utilisateur existe, n'est pas le bot, est membre de la guilde (ou participant du DM) ;
4. au plus 25 options, sans doublon de nom (l'option tapée d'une autocomplétion compte : la remplir
   aussi par un `With…` est un doublon) ; une autocomplétion a exactement une option `Focused` ;
5. la commande contre les commandes visibles (`ResolveInvokedCommandUnderLock`, voir « Validation contre
   le registre ») : nom, chemin de sous-commande, options ;
6. chaque option nomme une entité de ce contexte : utilisateur connu ; rôle de la guilde ; salon
   de la guilde (en DM ou group DM, ce salon lui-même) ; un `Mentionable` est un utilisateur, sinon un rôle.

`CreateUserCommandInteraction` : 1, 2, 3, le nom contre les commandes visibles (5), puis la cible est un
utilisateur connu du fake, quel qu'il soit (le bot et l'invocateur compris, membre de la guilde ou non,
même sans lien avec le salon), comme l'utilisateur d'une option `WithUser` (décision à revoir, UR-087).

`CreateMessageCommandInteraction` : 1, puis le message existe dans un salon (`_messages`) ; un
éphémère (`_ephemeralMessages`) est refusé avec un message qui le dit (hypothèse : le menu Apps
d'un éphémère n'est pas proposé, à confirmer (UR-086)) ; puis 2 sur **le salon du message**, 3, et le
nom contre les commandes visibles (5).

`CreateComponentInteraction` (`State/FakeDiscordState.ComponentInteractions.cs`) : 1 ; le message
existe (`_messages` ou `_ephemeralMessages`) ; son auteur est le bot ou un webhook entrant de
l'application (seuls les messages de l'application portent ses composants) ; un éphémère n'est cliqué
que par son destinataire (`EphemeralRecipientUnderLock` : l'utilisateur de l'interaction dont il est la réponse ou un followup) ;
le salon du message, avec les installations **héritées du message** à la place de celles du lieu
(« Composants et modals »), et 3 ; puis `FindMessageComponentUnderLock`, pour **tout** message (l'état
garde les composants de chacun, `[]` s'il n'en a aucun, seedé compris) : composant trouvé par
`custom_id` à toute profondeur — rangées, conteneurs, sections (accessoire compris), labels — (sinon le
message liste les `custom_id` du message, ou dit « it has no component » pour une liste vide), du type
demandé, non `disabled` ; pour un menu, nombre de valeurs dans `min_values`..`max_values` (1 par défaut),
valeurs d'un menu de chaînes parmi ses `options` ; après la résolution, salons d'un menu de salons parmi
ses `channel_types` (`CheckChannelTypes`). L'`id` du composant trouvé devient
`ComponentInteractionData.ComponentId` (`int`, jamais nul : toute liste stockée est normalisée, voir
« Composants d'un message » ; un composant sans `id` serait un bug de l'état, `UnreachableException`).
Les entités choisies sont
résolues par `ResolveSelectedEntitiesUnderLock`, qui passe par `ResolveOptionsUnderLock` avec une
option fictive par valeur (`User`, `Role`, `Mentionable`, `Channel`) : mêmes règles et mêmes
messages d'erreur que les options.

`CreateModalSubmitInteraction` : 1 ; modal affiché (`OpenedInteractionId`) : l'interaction existe et a
un `Modal` (callback 9 accepté), sinon `InvalidOperationException` ; utilisateur, salon et locale par
défaut sont les siens ; `ModalSubmissions.FromModal` construit la soumission et la contrôle (ci-dessous) ;
message source = celui de l'interaction d'origine s'il existe encore avec son salon. Modal du test :
`ModalSubmissions.FromFields`, sans autre contrôle. Puis 2 (modal affiché : installations héritées de
l'interaction d'origine, `ResolveModalPlaceUnderLock`), 3 et la résolution des entités des champs ;
chaque fichier d'un `FileUpload` devient une option `Attachment` nommée par son champ, allouée par le
commit.

`ModalSubmissions.FromModal` (pur, sans état) normalise le modal (`MessageComponents.Normalize` avec
`keepAllFields: true`, pour les `id`) et répond à chaque composant de premier niveau : `Label` (18,
avec son enfant), rangée héritée (1, avec ses enfants), `TextDisplay` (10) ; aucun autre n'y arrive, le
callback 9 l'ayant refusé (« Composants d'un modal »). Un
champ du modal se remplit par le `ModalFieldInput` de même `custom_id`, qui doit être du même type
(sinon le message nomme les deux genres et la méthode `With…` attendue) ; un champ omis garde ce que le
modal montre. Contrôles, `required` vrai par défaut : texte (pré-rempli par `value`, `min_length` 0,
`max_length` 4 000 ; vide et requis ⇒ refus) ; menus, `FileUpload`, `CheckboxGroup` (nombre dans
`min_values` (1)..`max_values` (1, ou le nombre d'options d'un `CheckboxGroup`), vide permis si non
requis ; options pour un menu de chaînes et un `CheckboxGroup` ; défauts : options `default`,
`default_values`) ; `RadioGroup` (option offerte ; `null` seulement si non requis ; défaut : première
option `default`) ; `Checkbox` (défaut : `default`) ; fichiers d'un `FileUpload` contre ses `file_types`
(`CheckFileTypes`, ci-dessous). Un `With…` qui ne nomme aucun champ du modal lève
`InvalidOperationException` listant les `custom_id` du modal. `FromFields` : chaque champ dans un `Label`,
`id` 1, 2, 3… (le label, puis son champ).

`CheckFileTypes` applique `FileTypeFilter.Check` (`State/FileTypeFilter.cs`), partagé avec les options `ATTACHMENT` d'une commande
(« Validation contre le registre ») et tiré de `reference.mdx`, « File Type Filtering » : seule compte la **fin du nom** de fichier,
sans tenir compte de la casse, comparée aux extensions de la liste et à celles des groupes qu'elle nomme (`Groups` : `image`, `video`,
`audio`, liste des docs épinglées). Les docs demandent de ne pas coder ces listes en dur (« subject to change ») ; le fake n'a
pas d'autre source et peut donc retarder sur Discord : à comparer à chaque synchro, et le message le dit quand un groupe est en
cause. Ni le contenu ni le type MIME donné à
`WithFile` ne sont lus. `file_types` absent, `null` ou vide accepte tout fichier. Le contrôle suit celui du nombre de fichiers ;
le premier fichier refusé lève « The file upload 'F' does not take the file 'N': its file_types ('image', '.pdf') accept only
names ending with .png, …, .pdf, whatever the case. Give WithFile such a file name, or add the extension to the file_types of
the component. », suivi, avec un groupe, de « The extensions of 'image' come from the Discord documentation the fake follows and
may lag behind Discord. » Un modal que seule la requête nomme (`FromFields`) n'a pas de `file_types` : rien n'est contrôlé.

Puis, pour toutes : permissions de l'invocateur et de l'application par
`InvocationPermissionsUnderLock` → `ChannelPermissionsUnderLock` (voir « Permissions ») ;
`CommitCommandInteractionUnderLock` alloue les IDs avant toute écriture
(commande *ad hoc* si besoin — jamais pour un composant ni un modal —, pièces jointes, interaction),
pose le jeton, indexe l'entité par ID et par jeton et publie `InteractionCreated`. Le brouillon
(`CommandInteractionDraft`) porte en plus, pour un composant ou un modal, `CustomId`, `SourceMessage`
(→ `InteractionSnapshot.SourceMessageId`), `Component` ou `ModalSubmit`, recopiés dans
`InteractionCreation`.

- **`resolved` d'une commande de menu.** `USER` : `users` = la cible ; `members` = son adhésion
  partielle (avec `permissions`) si elle est membre de la guilde du salon, **absent** sinon (NetCord
  indexe `members` par `target_id` dès que la clé existe). `MESSAGE` : `messages` = la cible,
  projetée par `MessageWire.ToResponse` exactement comme `GET /channels/{id}/messages/{id}` ; les
  utilisateurs que la projection nomme (auteur, mentions, et ceux du message auquel elle répond)
  sont lus sous le verrou dans `ResolvedMessage.Users`, la projection hors verrou ne lit pas l'état.
  Ni `users` ni `members` pour l'auteur (exemple de `application-commands.mdx`).

- **`data.id`, `data.guild_id`.** La commande résolue par `ResolveInvokedCommandUnderLock` (remise au
  commit dans `CommandInteractionDraft.Command`) donne son ID et, si c'est une commande de guilde, sa
  guilde (`InteractionSnapshot.CommandGuildId` → `data.guild_id`, omis pour une commande globale ou *ad
  hoc* : « the id of the guild the command is registered to », `receiving-and-responding.mdx`). Sans
  commande visible, l'ID est alloué au premier usage et stable par `(nom, type)` (`_adHocCommandIds`) :
  une commande `USER` « inspect » et une commande slash « inspect » ont deux IDs, une autocomplétion a
  l'ID de sa commande slash.
- **Jeton.** `CreateInteractionToken` : base64url de `interaction:{id}:{ordinal}`, sans
  remplissage. Le fake le retrouve par index, jamais en le décodant. Il n'est dans aucun type
  public : le bot le lit sur `interaction.Token`.
- **Horloge.** L'instant de création est lu une fois sur le `TimeProvider` ; les règles de 3 s et
  de 15 min le comparent, pas la milliseconde encodée dans l'ID.

### Validation contre le registre

`ResolveInvokedCommandUnderLock(type, nom, groupe, sous-commande, options, autocomplétion, salon, guilde, membre, lieu)`
(`State/FakeDiscordState.CommandInvocations.cs`, M2-11, ADR 0007 § 1), appelée par les trois créations de
commande sous le verrou, après le salon et l'invocateur et **avant** la résolution des entités : un nom
mal écrit est signalé avant une entité absente. Elle rend la `CommandEntity` résolue, ou `null` (*ad hoc*).
Chaque écart lève `InvalidOperationException`, rien n'est alloué ni publié.

**Commandes visibles** (`VisibleCommandsUnderLock`) : celles de la guilde du salon si l'application y est installée
(`CommandGuildOf` ; aucune en DM ni en group DM, ni pour une guilde quittée, dont les commandes restent au
registre), puis les globales que ce lieu peut utiliser (`IsGlobalCommandUsable`) et qu'aucune commande de la
guilde de même type et nom ne masque (la guilde prime, UR-049). Une globale est utilisable si :

- ses `contexts` contiennent celui du lieu (`IsContextAllowed`) : `GUILD` (0), `BOT_DM` (1) — **et**
  `dm_permission` n'est pas `false` (déprécié mais documenté) —, `PRIVATE_CHANNEL` (2) dans un group DM et un DM entre
  deux utilisateurs ;
- ses `integration_types` contiennent une installation du lieu : `GUILD_INSTALL` (0) ou `USER_INSTALL` (1)
  (« Installation par l'utilisateur »).

`contexts` absent à la création vaut `[0, 1, 2]`, `integration_types` absent `[0]` (`CommandValidators`) : une
commande enregistrée sans `integration_types` n'est pas utilisable par une installation utilisateur. Toutes les commandes comptent, quel que soit leur type (entry point compris).

Ordre des contrôles et messages (extraits) :

| Ordre | Écart | Message |
| --- | --- | --- |
| 1 | commande globale de ce nom et type, `contexts` sans celui du lieu (`UnusableGlobalCommandMessage`) | « The global slash command '/x' cannot be used in the guild G: its contexts [1] do not include GUILD (0). » ; en DM : « … in the DM channel C: its contexts [0] do not include BOT_DM (1), or its dm_permission is false. » ; group DM : « … in the group DM C: its contexts [0, 1] do not include PRIVATE_CHANNEL (2). » ; DM entre deux utilisateurs : « … in the DM C between two users: its contexts … » |
| 1 bis | puis `integration_types` sans installation du lieu | guilde où l'application n'est pas installée : « … cannot be used in the guild G, where the application is not installed: its integration_types [0] do not include USER_INSTALL (1). » ; group DM : « … in the group DM C: its integration_types [0] do not include USER_INSTALL (1). » ; DM entre deux utilisateurs : « … in the DM C between two users: its integration_types … » ; guilde ou DM du bot, sans `WithUserInstall()` : « … cannot be used without a user installation: its integration_types [1] do not include GUILD_INSTALL (0). Call WithUserInstall() on the request. » |
| 2 | aucune commande de ce nom et type, alors qu'**au moins une** commande est visible | « The slash command '/x' is not one of the commands visible in the channel C: slash command '/ping', user command 'Inspect'. Register it (…) » |
| 2 bis | aucune commande visible | *ad hoc* : `null` ; s'appliquent seulement les contrôles structurels et les permissions qu'exige toute commande (« Permissions qu'exige toute commande ») |
| 2 ter | commande trouvée, mais cachée à l'invocateur (« Visibilité pour l'invocateur ») | voir cette section |
| 3 | chemin (slash) : commande à sous-commandes invoquée seule ; sous-commande ou groupe inconnu ; groupe nommé comme sous-commande ; sous-commande d'une commande qui n'en a pas | « The slash command '/config' has subcommands: it cannot be invoked alone. Name one of 'config show', 'config roles add'. », « … has no subcommand 'hide'. Name one of … », « 'roles' is a subcommand group of … », « … has no subcommand: invoke it as 'ping'. » |
| 4 | option que la feuille ne définit pas | « The slash command '/x' has no option 'y'. Its options are 'a' (a STRING, required), … » (« has no option, but the request gives 'y'. » sans option) |
| 5 | type de l'option différent de la définition (option tapée comprise) | « The option 'y' of the slash command '/x' is an INTEGER, but the request gives a USER: fill it with WithInteger. » |
| 6 | option requise absente (**pas** pour une autocomplétion, `application-commands.mdx` : « options that are otherwise required might not be present ») | « The slash command '/x' (roles add) requires 'role' (a ROLE, required), which the request does not give. » |
| 7 | option tapée (`focused`) dont la définition n'a pas `autocomplete: true` | « The option 'y' of … does not enable autocomplete: Discord sends no autocompletion for it. » |
| 8 | valeur hors des `choices` (chaîne : égalité ordinale ; entier et nombre : égalité numérique) | « The value "medium" of the option 'mode' of … is not one of its choices: "fast" (Fast), "slow" (Slow). » |
| 9 | `min_value`/`max_value` (entier, nombre) ; `min_length`/`max_length` (chaîne, longueur UTF-16 comme `InteractionArguments`) | « … is below its min_value 1. », « … has 6 characters, more than its max_length 5. » |
| 10 | salon hors des `channel_types` (salon existant ; un salon inconnu est signalé par la résolution des entités) | « The channel C of the option 'where' of … is of type 2 (GuildVoice), not one of its channel_types [0]. » |
| 11 | fichier d'une option `ATTACHMENT` hors de ses `file_types` (`FileTypeFilter.Check`, la règle et le message d'un `FileUpload`, avec `WithAttachment` et « of the option ») | « The option 'file' of the slash command '/x' does not take the file 'notes.txt': its file_types ('.pdf') accept only names ending with .pdf, … » |

Les contrôles 8 à 11 s'appliquent aux options remplies, autocomplétion comprise (hypothèse : le client
n'envoie que des saisies qui passent sa validation, `application-commands.mdx`) ; la saisie partielle de
l'option tapée n'est jugée que par son type. Une commande `USER` ou `MESSAGE` n'a que les contrôles 1, 1 bis, 2, 2 bis
et 2 ter.

### Visibilité pour l'invocateur

`HiddenCommandMessageUnderLock(command, channel, guild, member, place)` (`State/FakeDiscordState.CommandVisibility.cs`,
M2-11B) rend la raison pour laquelle Discord ne montre pas à l'invocateur une commande utilisable dans ce lieu, ou
`null`. Elle vaut pour toute invocation (slash, autocomplétion, `USER`, `MESSAGE`), sur les trois voies puisqu'elle est
dans la création ; un composant ou un modal ne nomme pas de commande et n'est pas jugé. Hors d'une guilde, rien n'est
caché. Dans une guilde, dans cet ordre, le premier point qui décide l'emporte :

1. **`nsfw`** : commande `nsfw` dans un salon qui ne l'est pas ⇒ cachée, à un administrateur aussi.
2. **Administrateur ou propriétaire** (`IsOwnerOrAdministrator` : propriétaire stocké, ou `ADMINISTRATOR` dans un rôle du
   membre ou `@everyone`) ⇒ visible. `ADMINISTRATOR` est une permission de la guilde : le bit qu'un overwrite du salon
   accorde n'ouvre aucune commande, alors que `member.permissions` le garde (valeur montrée ≠ valeur appliquée,
   « Permissions »).

   **2 bis. Permissions qu'exige toute commande** (section suivante) : s'il en manque une, la commande est refusée. Aucun
   overwrite de commande ne les remplace (hypothèse, UR-211).
3. **Overwrites de commande pour un salon**, si l'application est installée dans la guilde : celui de la commande pour ce salon, sinon
   celui de la commande pour « tous les salons » (guilde − 1), sinon les deux mêmes de l'application (`commandId` = ID de
   l'application). Un refus cache la commande ; une autorisation passe seulement à l'étape suivante.
4. **Overwrites de membre de la commande** : l'utilisateur, sinon ses rôles (un seul qui autorise suffit : boîte « Is *at
   least one* configuration for a role that the user belongs to set to true for the command? », « Yes » ⇒ « Command can be
   run! », et la même « on the app-level » à l'étape 5), sinon `@everyone` (ID de la guilde). Celui qui existe **décide seul** : ni l'application ni
   `default_member_permissions` ne sont lus.
5. **Overwrites de membre de l'application**, même ordre : un refus cache la commande, une autorisation **ne suffit pas**
   (étape suivante).
6. **`default_member_permissions`** : `null` ⇒ visible ; `"0"` ⇒ cachée ; sinon l'invocateur doit avoir **tous** les bits
   dans ce salon (`EffectivePermissionsUnderLock`, overwrites du salon compris, sans leur bit `ADMINISTRATOR` : `"8"` reste
   cachée à qui ne le tient que d'un overwrite ; hypothèse, UR-212, étape 8).

Les étapes 3 à 6 sont le diagramme officiel de Discord (`change-log.mdx`, 17 novembre 2022,
`images/new-permissions-flowchart.svg`) ; l'étape 2 est sa note et `application-commands.mdx`, « Permissions ». Un
overwrite dont la cible n'existe plus ne désigne plus ni un rôle du membre ni ce salon : il est sans effet.

| Cause | Message (après « The slash command '/x' ») |
| --- | --- |
| `nsfw` | « is age-restricted (nsfw) and the channel C is not: Discord does not show it there. Invoke it in an age-restricted channel (SeededChannelOptions.Nsfw), or register the command without nsfw. » |
| overwrite | « is hidden from the user U in the channel C of the guild G: the permissions of the command deny @everyone. Change them with guild.SetCommandPermissions(ID, …), or … » ; la cible est « this channel », « all channels », « this user », « their role R » ou « @everyone » ; pour l'application : « the permissions of the application (every command without an overwrite of its own) deny … », avec l'ID de l'application |
| `default_member_permissions` | « is hidden from …: its default_member_permissions requires ManageGuild, and the user lacks ManageGuild there. Give them a role with ManageGuild, or allow them, one of their roles or @everyone with guild.SetCommandPermissions(ID, …). » ; quand autre chose que l'absence de rôle retire la permission, la cause est nommée (ci-dessous) ; `"0"` : « … is "0", which hides it from everyone but the administrators. Invoke it as one, or allow them, … » ; application non installée : « … The application is not installed in the guild: no command permission of the guild applies to it. » |

`ExplainLackedPermissionsUnderLock` donne les causes et le remède des permissions manquantes. Causes et remèdes se cumulent
(« and »), et suivre tout le remède suffit :

| Cause | « , because … » | Remède |
| --- | --- | --- |
| timeout | « they are in timeout » | « End their timeout with guild.SetMemberTimeout(U, null) » |
| permissions implicites absentes (`VIEW_CHANNEL`, `CONNECT` en vocal, `SEND_MESSAGES` pour celles qui en dépendent) | « they do not have ViewChannel, without which Discord ignores it » (« them » s'il manque plusieurs permissions) | celui de la permission implicite (lignes suivantes) |
| rien ne donne la permission : ni `@everyone`, ni un rôle, ni un overwrite d'un niveau inférieur à celui qui la refuse | (aucune) | « Give them a role with X » |
| un overwrite du salon la refuse | « the overwrite of @everyone in the channel C denies X », « the overwrite of their role R … », « their own overwrite … » | « Call RemovePermissionOverwrite(ID) on the channel C », ou, s'il porte autre chose, « Call SetPermissionOverwrite(ID, allow: Permissions.A \| Permissions.B, deny: Permissions.D) on the channel C », qui garde le reste |

Seuls les overwrites **en cause** sont nommés, chacun avec sa cause et son appel : un refus qu'un niveau supérieur (les rôles pour `@everyone`, le
membre pour tous) ou un autre rôle autorise de nouveau n'en est pas une. L'appel porte toujours sur le salon : un salon synchronisé avec
sa catégorie a sa propre copie de la liste, et la catégorie n'est jamais lue. L'appel proposé est celui d'une poignée de seed
(`SeededTextChannel`, `SeededVoiceChannel`…) ; pour un salon créé par le bot en REST, qui n'en a pas, passer par
`PUT`/`DELETE /channels/{channel_id}/permissions/{overwrite_id}`.

Une commande cachée **reste enregistrée** : elle ne rend pas les autres noms *ad hoc*, et la liste du contrôle 2 la
marque « (hidden here) ». Une commande de guilde cachée ne laisse pas paraître la globale de même type et nom.

Non modélisés : l'âge de l'utilisateur et son réglage pour les DM
(supposé majeur et activé), la fonctionnalité de guilde `APPLICATION_COMMAND_PERMISSIONS_V2` (ancienne logique
exclusive), l'invocateur qui ne voit pas le salon dans une guilde où l'application n'est pas installée (sa commande passe), et, partout, l'utilisateur d'un composant ou d'un modal qui ne voit pas le salon, fil privé compris (seules les commandes sont jugées).

**Dans un fil** (ADR 0020, § 4), `nsfw`, les overwrites et les permissions de commande sont ceux du salon **parent** (`threads.mdx`, « Age-Restricted Threads » ; `application-commands.mdx`, « Permissions »), lus par `OverwrittenChannelUnderLock`, et `SEND_MESSAGES_IN_THREADS` tient lieu de `SEND_MESSAGES` : ce qui manque est nommé sous ce nom (`LackedInChannel`). Les messages nomment le parent : « the parent channel P of the thread T is not » pour `nsfw`, « the permissions of the command deny the parent channel of the thread » pour un overwrite de commande, « in the parent channel P » et « on the parent channel P » dans les causes et les remèdes. Une permission de commande de type salon qui nomme un fil est refusée par le seed (`CannotExecuteOnChannelType`) au lieu d'être gardée sans effet : **hypothèse** (UR-215), les docs ne parlent que de salons. Tests : `Interactions/ThreadCommandVisibilityTests`.

**Fil privé que l'utilisateur ne voit pas.** Seuls ses membres et ceux qui ont `MANAGE_THREADS` dans le parent le voient (`threads.mdx`, « Private Threads ») : une commande, enregistrée ou *ad hoc*, y lève `InvalidOperationException` pour tout autre, où que l'application soit installée. `UninvocableCommandMessageUnderLock` le dit **après** les permissions qui manquent (sans `VIEW_CHANNEL` dans le parent, le fil n'est pas vu non plus, et ce remède-là vient d'abord) : « they are not in it and lack ManageThreads in its parent channel P, so Discord does not show it to them. Add them with thread.AddMember(U), or give them a role with ManageThreads. » Le contrôle est `IsOutOfPrivateThreadUnderLock`, sur le jugement commun `ThreadAccessUnderLock` ; il ne dit rien du parent non vu (application non installée : voir « Non modélisés »).

**Fil archivé.** Aucune interaction n'y est créée, commande, autocomplétion, composant ou modal : `CheckTakesInteractions` lève `InvalidOperationException` et nomme `thread.Unarchive()`. Documenté pour les commandes (`threads.mdx`, « Active & Archived Threads »), étendu aux autres familles (hypothèse T28, UR-231). Ce qu'une interaction écrit dans un fil archivé **depuis** : « Mutation `RespondToInteraction` » et « Routes à jeton ». Tests : `Interactions/ThreadInteractionTests`.

Tests : `Interactions/CommandVisibilityTests` (chaque branche du diagramme), `Interactions/ChannelOverwriteInvocationTests`
(overwrites du salon : refus, admission, messages, et le remède suivi pour chaque combinaison d'overwrites),
`Services/ApplicationCommandHarnessTests.ExecuteAsync_CommandHiddenFromTheUser_IsRefusedBeforeTheService`.

### Permissions qu'exige toute commande

`UninvocableCommandMessageUnderLock(type, label, channel, guild, member, place)` (`State/FakeDiscordState.CommandVisibility.cs`,
M2-11C) rend la raison pour laquelle l'invocateur ne peut utiliser **aucune** commande de ce type dans ce salon, quelle que
soit sa définition, ou `null`. Elle est appelée pour une commande enregistrée (étape 2 bis ci-dessus) comme pour une commande *ad
hoc* (contrôle 2 bis), sur `EffectivePermissionsUnderLock`. Le propriétaire et les administrateurs ont tout ; un salon privé
n'exige rien.

| Lieu | Slash, autocomplétion, `MESSAGE` | `USER` |
| --- | --- | --- |
| guilde où l'application est installée, avec ou sans bot, `WithUserInstall()` ou non | `USE_APPLICATION_COMMANDS` et `SEND_MESSAGES`, sinon refus | idem |
| guilde où elle ne l'est pas (`WithUserInstall()`) | rien : la réponse devient éphémère (« Éphémère forcé ») | `SEND_MESSAGES`, sinon refus ; sans `USE_APPLICATION_COMMANDS`, réponse éphémère |

- **`USE_APPLICATION_COMMANDS`** : `permissions.mdx` (« Allows members to use application commands, including slash commands
  and context menu commands »). La différence entre application installée (« completely inaccessible ») et externe
  (« only reply privately ») ne vient que du centre d'aide de Discord, « Moderating Apps on Discord ».
- **`SEND_MESSAGES`** : pour `USER`, `application-commands.mdx`, « User Commands » (« they will receive a 'Permission Denied'
  error from the interaction »), sans exception pour une application externe. Pour celle-ci, `application.mdx` et le centre
  d'aide **divergent** : ils décrivent une commande, sans distinction de type, qui passe et répond en éphémère. Le fake suit la
  page propre aux commandes `USER` et refuse : hypothèse (UR-211). Pour les autres types, les docs sont muettes ;
  un mainteneur de Discord l'exige pour toutes les commandes (« requiring `SEND_MESSAGES` as well as
  `USE_APPLICATION_COMMANDS` to be able to use commands (slash, context, etc) is an intentional choice »,
  `discord-api-docs`, discussion 5097, 28 septembre 2022). Cette réponse précède les applications installées par l'utilisateur, pour
  lesquelles `application.mdx`, « User Context », décrit une commande invoquée sans `SEND_MESSAGES`, à réponse éphémère.
- **Articulation avec l'éphémère forcé** : les deux règles ne se croisent que pour une application externe. `SEND_MESSAGES`
  n'y force donc l'éphémère que pour une commande slash ou `MESSAGE`, un composant et un modal.
- **Composants et modals** : jamais refusés (même réponse : « they can still interact with these components »).
- **Timeout** : il ne laisse que `VIEW_CHANNEL` et `READ_MESSAGE_HISTORY` (`permissions.mdx`), donc aucune commande d'une
  application installée.

Message : « The user command 'Inspect' cannot be invoked by the user U in the channel C of the guild G (Discord answers them
"Permission Denied"): a command of an application installed in the guild needs UseApplicationCommands and SendMessages, and the
user lacks SendMessages there. Give them a role with SendMessages, or invoke it as an administrator. » La parenthèse n'est écrite
que pour `USER` sans `SEND_MESSAGES` ; application externe : « a user command needs SendMessages ». Cause et remède viennent
d'`ExplainLackedPermissionsUnderLock`.

`@everyone` a les deux bits par défaut (`DefaultEveryonePermissions`) : un test qui le réduit par `SetRolePermissions` doit les
garder pour qu'un membre ordinaire invoque une commande.
Tests : `Interactions/CommandInvocationPermissionTests` et, avec des overwrites du salon,
`Interactions/ChannelOverwriteInvocationTests` (voies directe et Gateway, harnais Services).

### Permissions

`State/FakeDiscordState.Permissions.cs` est le seul fichier qui les calcule
([ADR 0019](../adr/0019-permissions.md), § 1). Une interaction en lit deux valeurs :

- **montrée** : `ChannelPermissionsUnderLock(guild, channel, member)`, sans permission implicite, pour
  `member.permissions`, `app_permissions` et les deux champs de permissions des salons partiels : `AllPermissions` pour le
  propriétaire stocké ou `ADMINISTRATOR` dans un rôle, sinon l'OR de `@everyone` et des rôles du membre, puis les overwrites du
  salon (`@everyone`, rôles, membre), réduit par un timeout. Le bit `ADMINISTRATOR` d'un overwrite y reste, seul : il
  n'ajoute aucune autre permission ;
- **appliquée** : `EffectivePermissionsUnderLock(guild, channel, member)`, la même avec les permissions implicites, pour la
  visibilité d'une commande (« Visibilité pour l'invocateur », qui en ôte le bit `ADMINISTRATOR`) et l'éphémère forcé
  (« Éphémère forcé »).

`InvocationPermissionsUnderLock(channel, guild, member, owners)` rend le triplet `(User, App, ChannelApp)`
d'une interaction : invocateur, `app_permissions` à la racine, `app_permissions` d'un salon partiel. La valeur
racine suit les **clés écrites** (`InteractionSnapshot.Owners`, après réduction par la commande ou par
l'héritage) ; l'adhésion du bot ne la départage qu'avec la clé `"0"` d'une guilde :

| Clés | Invocateur (`member.permissions`, `permissions` des salons) | `app_permissions` à la racine |
| --- | --- | --- |
| `"0"` présente, en guilde, bot membre | `ChannelPermissionsUnderLock(guild, channel, member)` | `BotChannelPermissionsUnderLock(guild, channel)` |
| `"0"` présente, en guilde, bot absent, avec ou sans `"1"` | idem | `InstalledApplicationPermissionsUnderLock(guild, channel) & ResponsePermissions` |
| `"1"` seule, en guilde (application non installée, ou commande `integration_types: [1]`) | idem | celles de l'invocateur `& ResponsePermissions` (UR-125) |
| DM du bot, quelles que soient les clés | `BotDmPermissions` | `BotDmPermissions` |
| group DM, DM entre deux utilisateurs | `PrivateChannelPermissions` | `PrivateChannelPermissions` |

`InstalledApplicationPermissionsUnderLock(guild, channel)` lit le rôle `@everyone` (`_roles[guild.Id]`), vaut
`AllPermissions` s'il porte `ADMINISTRATOR`, sinon ce rôle puis son overwrite dans le salon (hypothèse, UR-212, étape 4).
Elle rend la valeur entière : `InvocationPermissionsUnderLock` la réduit à `ResponsePermissions`, `MaySendTtsUnderLock` y
lit `SEND_TTS_MESSAGES` (« Permissions d'écriture »). Le propriétaire n'y joue aucun rôle. Avec les permissions par défaut
d'une guilde (`DefaultEveryonePermissions`, qui a les quatre bits), la valeur envoyée est `"442368"`.

`ChannelApp` ne dépend jamais des clés : ce sont les permissions de l'utilisateur bot dans la guilde, `null` s'il n'en
est pas membre et hors d'une guilde (« Salons partiels »).

« L'invocateur » est l'utilisateur de **cette** interaction : pour un composant, celui qui clique, pas celui dont
l'installation autorise. `BotDmPermissions` et `ResponsePermissions` valent `ATTACH_FILES | EMBED_LINKS |
MENTION_EVERYONE | USE_EXTERNAL_EMOJIS` (442368, la valeur de l'exemple du tutoriel
`developing-a-user-installable-app.mdx`) ; `PrivateChannelPermissions` vaut `ATTACH_FILES | EMBED_LINKS |
MENTION_EVERYONE` (180224).

### Salons partiels

Une seule règle vaut pour tout salon partiel de guilde, dans `data.resolved.channels` comme dans le `channel` racine
(une seule projection, `InteractionWire.ToChannel`) :

| Bot dans la guilde | `permissions` | `app_permissions` |
| --- | --- | --- |
| membre, quelles que soient les clés | invocateur | `BotChannelPermissionsUnderLock(guild, channel)` |
| absent, application installée ou non | invocateur | **omis** |

Sources : `resources/channel.mdx`, « Channel Structure », `app_permissions?` (« computed permissions for the bot user in
the channel ») : la valeur est celle de l'utilisateur bot, pas celle de la racine, et les deux diffèrent pour une
commande `integration_types: [1]` dans une guilde du bot ; `change-log.mdx`, 16 juillet 2026, « Resolved Channel
`app_permissions` in Interactions » : « only present when the application's bot user is in the guild ». `channel.mdx`
réserve `permissions` et `app_permissions` à `resolved` ; le fake les écrit aussi dans le `channel` racine, avec la
même règle (hypothèse, UR-135). Un salon privé, racine ou résolu, n'a aucun des deux.

Un **fil**, racine ou résolu, ajoute `thread_metadata` (`receiving-and-responding.mdx`, « Resolved Data Structure »),
pris de `ThreadWire.ToThread` ; sans lui, NetCord lève `NullReferenceException` à la lecture de
`GuildThread.Metadata`. `parent_id` est le salon parent ; `position`, `nsfw` et `topic`, qu'un fil n'a pas, sont omis, et
les autres champs d'un fil (`owner_id`, `message_count`, `member_count`, `member`…) ne sont pas dans la liste des docs.
Le `channel` racine d'un **post** porte aussi ses `applied_tags`, `[]` sans tag, pas `resolved.channels`, dont les docs
donnent la liste fermée des champs, sans celui-là : **hypothèse**, les docs ne listent pas les champs du `channel` racine.
`permissions` et `app_permissions` sont ceux du salon parent, `SEND_MESSAGES_IN_THREADS` compris. Le type jugé par les
`channel_types` d'une option ou d'un menu est celui du fil (10, 11 ou 12), jamais celui de son parent.
Tests : `Interactions/ThreadChannelPayloadTests`.

La valeur passe par `ResolvedChannel.AppPermissions` (`ulong?`) pour un salon résolu et par
`InteractionCreation.ChannelAppPermissions` pour le `channel` racine, que `CommandInteractionDraft` porte jusqu'au
commit. Elle est `required` dans les deux records : une création qui l'oublierait ne compile pas, au lieu d'omettre le
champ en silence. `InteractionSnapshot.AppPermissions` est la valeur racine, gardée pour juger ce que
l'interaction écrit (« Permissions d'écriture »). NetCord ne lit pas `app_permissions` d'un
salon (`JsonChannel` n'a que `permissions`, `netcord` @ `92e737cb`) : ces cas se testent sur le payload brut
(`Materialize`).

## Payload unique

`InteractionWire.ToPayload` projette `InteractionCreation` (valeurs détachées lues sous le
verrou) hors verrou ; `FakeDiscordJsonContext.Default.InteractionCreatePayload` sérialise. Tous
les champs viennent de l'état :

| Champ | Valeur |
| --- | --- |
| `id`, `application_id`, `type`, `version` | ID alloué ; application du fake ; `2` pour une commande, `3` pour un composant, `4` pour une autocomplétion, `5` pour une soumission de modal ; `1` |
| `token` | voir ci-dessus |
| `data` (commande) | `id` (chaîne), `name`, `type` (1, 2 ou 3) ; `guild_id` pour une commande de guilde enregistrée, omis sinon ; `options` : feuilles, sous `SUB_COMMAND` puis `SUB_COMMAND_GROUP` si le chemin les nomme ; absent sans option (toujours pour `USER` et `MESSAGE`) ; `resolved` absent s'il est vide ; `target_id` pour `USER` et `MESSAGE` seulement |
| `data` (composant) | `custom_id`, `component_type`, `id` = `id` **entier** du composant dans le message, toujours écrit (composant imbriqué dans un conteneur ou une section compris) ; `values` pour un menu (toujours, même vide ; ID en chaînes pour un menu d'entités), absent pour un bouton ; `resolved` des entités choisies |
| `data` (modal) | `custom_id`, `components` (`InteractionModalComponentPayload` : `type`, `id`, et `component` d'un label, `components` d'une rangée, `custom_id` et `value` — chaîne pour un texte, chaîne ou `null` pour un `RadioGroup`, booléen pour une `Checkbox` — ou `values` — menus, `CheckboxGroup`, `FileUpload` (ID des pièces allouées, lus dans les options `Attachment` nommées par le champ) —) ; `resolved` des entités et des pièces jointes |
| `message` | composant, ou modal ouvert depuis un composant : le message projeté par `MessageWire.ToResponse` (le JSON de `GET …/messages/{id}`, composants gardés compris), utilisateurs lus sous le verrou (`ResolvedMessage`) ; omis sinon |
| `data.options[].focused` | `true` sur l'option tapée d'une autocomplétion, **omis** ailleurs ; sa `value` est la saisie, **chaîne JSON quel que soit le type** (hypothèse : l'exemple des docs ne montre qu'une chaîne) |
| `data.resolved` | utilisateurs, membres (avec permissions), rôles, salons (permissions de l'invocateur et de l'utilisateur bot, ces dernières omises s'il n'est pas membre de la guilde : « Salons partiels »), pièces jointes, chacun une fois, dans l'ordre de première mention ; cible d'une commande `USER` (utilisateur, membre) ou `MESSAGE` (`messages`) |
| `guild_id`, `guild`, `guild_locale` | guilde du salon : `id`, `features` = les fonctionnalités de la guilde à l'exécution, dans leur ordre ([`state.md`](state.md), « Fonctionnalités de la guilde »), dans les deux transports (`Interaction.GuildReference` de NetCord), `locale` = `preferred_locale` |
| `channel`, `channel_id` | salon partiel, `app_permissions` omis si l'utilisateur bot n'est pas membre de la guilde (« Salons partiels ») ; en DM sans `name` ni permissions, avec `recipients` (les deux participants si le bot n'en est pas) ; group DM (type 3) : idem, plus `name`, `icon`, `owner_id`, `application_id` et `managed`, chacun **omis** s'il est nul (`GET /channels/{channel_id}` écrit `null`), `recipients` sans le bot. Un salon privé **résolu** (`data.resolved.channels`) n'a ni `recipients`, ni `icon`, `owner_id`, `application_id` et `managed`, absents de la liste fermée des docs (`receiving-and-responding.mdx`, « Resolved Data Structure ») ; `name` reste |
| `member` ou `user` | membre (avec `permissions`) en guilde, bot membre ou non (NetCord déréférence `member` dès que `guild_id` est présent) ; `user` en DM et group DM |
| `app_permissions` | permissions de l'application (« Permissions ») |
| `locale` | celle de la requête, `en-US` par défaut |
| `entitlements` | `[]`, toujours présent (M4-REST-09) |
| `authorizing_integration_owners` | `InteractionWire.ToOwners(InteractionSnapshot.Owners)` : `"0"` = `GuildInstall` (la guilde, ou `"0"` en DM du bot), `"1"` = `UserInstall`, chacune écrite si elle est non nulle |
| `context` | `InteractionSnapshot.Context` : `0` en guilde, `1` en DM du bot, `2` en group DM et en DM entre deux utilisateurs |
| `attachment_size_limit` | 20 Mio : `InteractionWire.AttachmentSizeLimit` = `MessageFormReaders.MaxFileSize`, la limite par fichier que le fake applique à tout téléversement (« Limites d'envoi ») ; `reference.mdx` (« Uploading Files ») la calcule comme le maximum de la limite par défaut et des limites Nitro et de boost, non modélisées |

Une pièce jointe d'option ou de `FileUpload` a des URLs déterministes fictives
(`/ephemeral-attachments/{application_id}/{id}/{nom}`) : le fake n'en sert aucune (M4-CDN-01).
L'objet `guild` du payload reste partiel ; la guilde complète que NetCord expose dans `Interaction.Guild`
ne vient pas du payload (voir « `Interaction.Guild` »).
`data.id` est un `InteractionOptionValue` (chaîne pour une commande, entier pour un composant) ;
`InteractionOptionValueKind.Null` écrit le `null` explicite d'un `RadioGroup` sans choix.

### Composants d'un message

`MessageEntity.Components` (et `MessageSnapshot.Components`) : `JsonElement` détaché, jamais `null`, `[]`
quand il n'y en a aucun. **Toutes les voies qui créent ou éditent un message les stockent** : routes de salon
(`POST`/`PATCH /channels/{channel_id}/messages…`, lues par `MessageValidators.ValidateCreate`/`ValidateEdit`),
callback 4 (`InteractionMessageData.Components`, sinon `[]`) et 5 (`[]`), callback 7 et éditions par jeton
(remplacent si `components` est envoyé), followup (sinon `[]`), et le seed
(`SeededMessageOptions.Components`/`ComponentsV2`, lus par le même lecteur ; sans option, `[]`) :
[`state.md`](state.md), « Composants d'un message seedé ». Toute liste stockée est passée par
`MessageComponents.Normalize` : chaque composant a un `id` non nul, que rend `data.id` d'une interaction de
composant.

Un seul lecteur, `ComponentValidation.ReadMessageComponents` (`Rest/ComponentValidation.cs`), appelé par
`MessageValidators`, `InteractionCallbackValidators.ReadMessage` (erreurs sous `data.components…`) et
`WebhookValidators.ReadMessage` : il **juge la structure** (`50035` en phase 1, sans lire l'état : limites,
types permis par position, largeur d'une rangée, styles de bouton, `custom_id` uniques…) puis rend les
composants par `MessageComponents.Normalize`. Structure des composants, y compris le jugement à l'édition,
chemins et messages d'erreur : voir [`rest-validation.md`](rest-validation.md), « Composants des messages ».
Un callback dont les composants sont refusés reste sans réponse et accepte la suivante.

Le Collapsible (24), l'Overflow Menu (25) et le Menu Action Item (26), que la spec épinglée admet mais que NetCord n'a pas,
sont absents des listes de positions : refusés partout, `50035` `UNION_TYPE_CHOICES` à leur `type`, là même où Discord les
accepte (24 : premier niveau V2 et conteneur ; 25 : rangée et accessoire de section ; 26 : groupe d'un 25). La liste nommée
par le message est celle du fake. Le contenu du composant refusé n'est pas lu.

`MessageComponents.Normalize` rend les composants comme Discord les rend : `id` généré dans l'ordre du
document (parent avant enfants) quand il est absent ou `0`, sans reprendre un `id` déjà présent ;
`type`, `id` et les champs entiers (`IntegerFields` : `style`, `min_values`, `max_values`, `min_length`, `max_length`,
`spacing`, `accent_color`) écrits en entiers (schémas `*ComponentResponse`), même envoyés en chaîne (`"1"`, que la phase 1
accepte et que NetCord ne sait pas relire ; acceptation extrapolée du `type` d'un salon (UR-004), à confirmer (UR-098)). Un
`id` en chaîne compte donc comme déjà présent (`IdOf`), et `TryCoerceIntegerField` lit toutes les écritures que
`FormValidation.ReadEnumeration` accepte (`" 3 "`, `"+3"`, `"0_3"`, `true`). Un modal reste gardé tel qu'envoyé, sauf
les extensions de ses `file_types`, en minuscules : ses entiers sont normalisés à la soumission
(`ModalSubmissions.FromModal`), comme ses booléens. Les booléens (`BooleanFields` : `disabled`, `spoiler`,
`divider`, `required`, `default` d'une case à cocher ; `default` d'une option, par `WriteOptions`) sont écrits en booléens JSON, quelle que soit l'écriture acceptée par la phase 1 (`"true"`, `"False"`, `1`, `"0"`…), et `ReadBool` les lit de même.
`min_values`/`max_values`, entiers requis de la réponse, valent 1 pour un menu qui ne les donne pas ou les envoie `null`.
**Un champ envoyé `null` est un champ omis**, dans un composant (`label`, `custom_id`, `emoji`, `sku_id`, `placeholder`,
`default_values`, `channel_types`, `disabled`…) comme dans une option (`description`, `emoji`, `default`) : les schémas de
requête admettent ce `null`, pas ceux de réponse, sauf pour l'`url` d'un bouton, gardée telle qu'envoyée, et pour la
`description` d'une miniature ou d'un élément de galerie et l'`accent_color` d'un conteneur, dont `null` est la valeur par
défaut (`Defaults`). Que Discord omette ces champs plutôt que d'écrire une valeur par défaut (`false`, `""`) : à confirmer
(UR-098). Pour les types 1 à 8, seuls les champs
du schéma `*ComponentResponse` de la spec (`ResponseFields`). Les Snowflakes d'un composant (`sku_id`, `emoji.id`,
`default_values.K.id`) sont écrits en **chaîne** (`SnowflakeType`), alors que NetCord les envoie en nombre ;
un `emoji` ne garde que son `id` et son `name` non `null` (`animated` est dit par l'état à l'écriture, [`state.md`](state.md),
« Emojis et Snowflakes des composants »). Ordre des `id` et champs non renvoyés : à
confirmer (UR-091). `MessageComponents.Enumerate`/`FindByCustomId` descendent par `components`,
`component` et `accessory`, dans cet ordre (conteneurs V2 compris) : un bouton accessoire d'une section ou un
menu dans une rangée d'un conteneur se clique comme dans un message classique, mêmes refus, et `data.id` est
l'`id` du composant imbriqué (`Interactions/ComponentsV2InteractionTests`). Côté NetCord, un `ComponentContainer`
expose la rangée d'un menu comme le menu lui-même (`StringMenu` dans `Components`) ; la rangée n'est visible que
dans le JSON.

Projection : **une seule**, `MessageWire.ToResponse`, qui écrit les composants gardés
(`MessageComponentResponse`, enveloppe d'un `JsonElement` écrite telle quelle par son convertisseur). Elle
sert `GET …/messages/{id}`, les dispatchs `MESSAGE_CREATE`/`MESSAGE_UPDATE`, le `message` et les
`resolved.messages` du payload, `resource.message` du callback, les réponses des routes à jeton et les
messages d'`InteractionResult` : un même message a le même JSON partout.

## Voies de livraison

| Voie | État | Détail |
| --- | --- | --- |
| Directe, transport `Gateway` | livrée | `ExecuteAsync` : `Materialize`, relecture par `JsonSerializer.Deserialize` avec le `JsonTypeInfo<JsonInteraction>` de `Discord.SerializerOptions`, `Interaction.CreateFromJson(json, guild, responder, client)` (`guild` : celle du cache, voir « `Interaction.Guild` »), handler attendu, `TakeResult` |
| Directe, transport `Http` | livrée | même chemin, `guild` `null`, répondeur inline |
| Gateway | livrée | `DispatchAsync` : le fait `InteractionCreated` de voie `Gateway` devient `INTERACTION_CREATE` ([`gateway.md`](gateway.md)), reçu par les clients connectés du test ; barrière : `FlushAsync` (voir « Voie Gateway ») |
| HTTP signée | livrée | `PostAsync` : POST des mêmes octets, signés ([ADR 0010](../adr/0010-hosting-integration.md), § 3). Un 2xx avec corps est l'entrée inline, un 2xx sans corps l'absence de réponse inline ; hors 2xx, le corps n'est jamais lu, et une signature valide lève. Tant que la livraison est en cours, les routes à jeton de l'interaction sans réponse sont retenues (« Routes à jeton »). `PingAsync` suit le même chemin pour un `PING`. Détail : [`hosting.md`](hosting.md), « Voie HTTP » |

`InteractionDelivery` (`Direct`, `Gateway`, `Http`) est porté par le fait `InteractionCreated` :
la Gateway ne traduit que ceux de sa voie. `Http` est la voie de `PostAsync` et de `PingAsync` (qui ne publie aucun
fait) ; le transport `Http` d'`ExecuteAsync` reste de voie `Direct`.

### Exécution directe

1. `options.Transport` doit être défini (`ArgumentOutOfRangeException` sinon) ; le fake ne doit
   pas être fermé ; le jeton d'annulation est vérifié.
2. Client : `options.Client`, sinon `OwnedClient()`, un `RestClient` du fake créé à la demande et
   libéré par `Close()` à la fermeture du fake.
3. `Materialize`, relecture, guilde du cache (`CachedGuild`), `CreateFromJson`, handler. Un handler qui rend `null` lève
   `InvalidOperationException`. Le handler n'est ni interrompu ni informé du jeton :
   `running.WaitAsync(cancellationToken)` n'abandonne que l'attente. Une exception du handler est
   propagée telle quelle.
4. `TakeResult` rend la photographie ; elle est lisible plus tard par `GetResult`.

### Voie Gateway

`InteractionRequest.DispatchAsync(CancellationToken cancellationToken = default)` rend le même
`Task<InteractionResult>` qu'`ExecuteAsync`, sans handler ni options : le code du bot est celui des clients
connectés du test. Une seule méthode, sur la classe de base (son type de retour ne dépend pas de la requête :
rien à redéclarer). `FakeDiscordInteractions.DispatchAsync`, dans l'ordre :

1. fake non fermé, jeton non annulé, client du résultat (`OwnedClient()`) : rien n'est encore créé ;
2. salon visé, sans rien créer, par `InteractionRequest.FindTargetChannel(state)` :

   | Requête | Salon |
   | --- | --- |
   | slash, autocomplétion, commande d'utilisateur, modal du test | `State.FindChannel` du salon de la requête |
   | composant, commande de message | `State.FindInteractionMessageChannel` (éphémères compris) |
   | modal affiché | `State.FindChannel` du salon de l'interaction d'origine (`State.FindInteraction`) |

3. salon trouvé : `GatewayServer.EnsureInteractionReceiver(channel.GuildId)` lève
   `InvalidOperationException` si aucune session prête ne couvre le shard. Salon inconnu : contrôle sauté, la
   création lève son message, plus précis, et ne committe rien. Les autres fautes de la requête (utilisateur,
   options…) ne se voient qu'à la création, donc **après** l'absence de session ;
4. `request.Create(state, InteractionDelivery.Gateway)`, un commit ; pas `Materialize` : la pompe sérialise le
   payload depuis le fait ;
5. `Gateway.FlushAsync(cancellationToken)` ; son échec l'emporte, même si l'exception d'un handler est déjà gardée ;
6. `TakeResult(…, out faults)` lit l'état et les exceptions des handlers en une prise de verrou, puis `ThrowHandlerFaults`
   relance celles-ci (« Exceptions des handlers ») ; sans exception, la photographie est rendue.

Conséquences (testées, sauf mention « non testé ») :

- **Annulation.** Avant l'étape 4, rien n'est créé. Pendant l'attente, l'interaction existe et le bot peut encore y
  répondre : l'`OperationCanceledException` (jeton de l'appelant) nomme son ID, que seul le résultat aurait donné,
  et reprend le diagnostic de `FlushAsync`. Un jeton annulé alors que la Gateway est déjà au repos rend le résultat (non testé).
- **Gateway qui ne se stabilise pas, ou pompe arrêtée, après le commit** : `InvalidOperationException` qui nomme aussi
  l'ID, celle de `FlushAsync` en `InnerException`. Le premier cas est testé (plus de 10 000 faits pendant l'attente) ;
  le second (bug du fake) passe par le même `catch`, mais `FakeDiscord` n'expose pas le `translate` qui le provoquerait.
  Fermeture du fake pendant l'attente : `ObjectDisposedException`, non enveloppée.
- **Handler qui se suspend** (`Task.Delay`, E/S, signal) : NetCord reprend sa lecture dès la première suspension, la
  barrière n'attend pas la suite. La photographie montre ce qui est fait à cet instant (par exemple un `defer`) ;
  `WaitForAsync(result.InteractionId, …)` attend le reste. Un handler qui n'attend que le fake est terminé.
- **Exception d'un handler** : relancée, comme par la voie directe (« Exceptions des handlers »).
- **Plusieurs sessions prêtes du même shard** : toutes reçoivent l'interaction ; la première réponse acceptée gagne,
  les autres reçoivent `40060` et figurent dans `RejectedCallbacks`. Un handler perdant qui n'attrape pas cette
  `RestException` lève comme tout handler : `DispatchAsync` la relance et ne rend pas le résultat, que `GetResult(id)` lit
  (réponse gagnante et refus).
- **Sans handler** : résultat sans réponse, aucune erreur (non testé).
- **Même requête réutilisée** (après un refus, une exécution ou un dispatch) : nouvelle interaction à chaque appel.
- **Session perdue entre les étapes 3 et 4** : `EnsureInteractionReceiver` rend son verrou avant le commit ;
  l'interaction existe alors sans être reçue (sauf `RESUME`) et le résultat n'a pas de réponse. Non testé (course).
- **Appel depuis un handler : non pris en charge.** Bloquer dessus (`.Result`, `.Wait()`) avant la
  première suspension du handler ne rend jamais la main, sauf annulation du jeton : NetCord exécute cette partie dans sa
  boucle de lecture et ne lit plus rien (comme `FlushAsync`, [`gateway.md`](gateway.md) ; non testé ici). L'attendre (`await`) ne bloque pas, mais suspend le handler, que le dispatch englobant n'attend plus. Le
  fake ne le refuse pas ; la XML doc l'interdit.

### Exceptions des handlers

Décision : [amendement 09D de l'ADR 0009](../adr/0009-gateway-fake.md#amendement-09d--lexception-dun-handler-dinteraction-signalée-au-test)
(forme à valider : UR-155 ; autres events : UR-156). NetCord attrape l'exception d'un handler et la journalise ; le journal
que le fake donne au client la garde avec l'interaction que traite le flot ([`gateway.md`](gateway.md), « Marque de flot » et
« Journal du client » ; [`state.md`](state.md), « Exceptions des handlers »). `FakeDiscordInteractions` ne lit que
`InteractionOutcomeSnapshot.HandlerFaults`, par `TakeResult(…, out faults)`.

`ThrowHandlerFaults(interactionId, faults)` : aucune ⇒ rien ; une ⇒ `ExceptionDispatchInfo.Throw()`, même instance et pile
conservée ; plusieurs ⇒ `AggregateException`, tri stable par numéro de session (l'ordre d'arrivée départage), message
« Several handlers threw while handling the interaction {id}. » (`AggregateException.Message` y ajoute celui de chaque
exception).

| Appel | Exception gardée |
| --- | --- |
| `DispatchAsync` | relancée une fois la Gateway au repos ; la photographie n'est pas rendue. Ce que le bot a envoyé avant reste dans l'état et le journal : `GetResult(id)`, dont seul le handler connaît l'ID |
| `WaitForAsync` | relancée à chaque tour **avant** `condition` : une attente en cours est réveillée, une attente posée après coup lève aussitôt, même si la condition tient |
| `GetResult`, `ExecuteAsync`, `FlushAsync`, `DisposeAsync`, `DispatchAsync` d'une autre interaction | jamais relancée |

- **Vue par `DispatchAsync`** : l'exception levée avant la première vraie suspension du handler, journalisée avant que le client
  relise, donc avant le repos.
- **Tardive, vue par `WaitForAsync`** : handler qui se suspend, puis lève ; handler qui lève derrière un handler **inscrit
  avant lui** sur le même client et encore suspendu (NetCord attend leurs tâches dans l'ordre, `HandleTasksAsync` ; un
  délégué non asynchrone qui lève à l'appel est, lui, journalisé sur-le-champ) ; handler qui ferme son propre client, dont la
  barrière n'attend plus rien. Sans `WaitForAsync`, elle ne va qu'au journal de l'appelant.
- **Close mis en file devant une interaction non lue** : la faute porte la session d'origine ; `DispatchAsync` la relance après
  la reprise.
- **Non signalés** : l'exception d'un handler né d'une autre frame (le `MESSAGE_CREATE` de la réponse du bot), un
  `Gateway.Dispatch("INTERACTION_CREATE", …)`, un travail lancé sans être attendu, un flot coupé par
  `ExecutionContext.SuppressFlow()`.

Tests : `InteractionDispatchAsyncTests` (relance) et `Gateway/InteractionHandlerFaultTests` (attribution) ; harnais
connecté : [`services.md`](services.md), « Interaction par dispatch ».

### Transport `Gateway`

Le répondeur est `client.SendInteractionResponseAsync(id, token, callback, withResponse,
properties, cancellationToken)` : la réponse passe par le pipeline REST, la route de callback
et ses `RestException`.

### `Interaction.Guild`

NetCord ne lit pas la guilde dans le payload : sa surcharge Gateway de `Interaction.CreateFromJson` la prend
dans le cache du client (`cache.Guilds[guild_id]`), rempli par `GUILD_CREATE` ; son parseur HTTP
(`HttpInteractionFactory` → `IInteraction.CreateFromJson`) passe `null`. `FakeDiscordInteractions.CachedGuild`
reproduit les deux :

- **Transport `Gateway`, interaction de guilde** : après le commit de l'interaction,
  `FakeDiscordState.ProjectInteractionGuild(guildId)` prend sous le verrou, en une fois, la `GuildProjection`
  de la guilde (`ProjectGuildUnderLock`, la forme unique de l'ADR 0009, § 5, celle des `GUILD_CREATE`
  initiaux et de l'arrivée du bot). `InteractionGuildCache.Create` l'écrit par
  `GuildDispatches.WriteGuildCreate` — les octets du `d` d'un `GUILD_CREATE` — pour la session
  `InteractionGuildCache.DefaultSession` (intents par défaut de NetCord, `AllNonPrivileged`, sans
  `GUILD_PRESENCES` ; `large_threshold` 50), les relit en `JsonGuild` (`Discord.SerializerOptions`) et les
  donne à `ImmutableGatewayClientCacheProvider.FromJson(...).Create(botId, client)` : la `Guild` est celle que
  construit le cache immuable de NetCord, ses entités gardent le client de l'exécution. Elle contient donc
  l'état **au moment de l'exécution** : nom, réglages, rôles, salons, `member_count` (tous les membres),
  `joined_at` du bot, `voice_states` = les membres présents dans un salon vocal ou stage, bot compris
  ([`state.md`](state.md), « États vocaux »), `members` = **le bot et les membres en vocal** (comme un bot réel
  sans `GUILD_PRESENCES`), `presences` = celles des membres en vocal qui ne sont pas hors ligne
  ([`gateway.md`](gateway.md), « Présences » et « `GUILD_CREATE` »), `threads` = les fils actifs que le bot voit (`GuildProjection.Threads`,
  [`gateway.md`](gateway.md), « Fils »), `stage_instances` = toutes les scènes ouvertes, `guild_scheduled_events` = les
  événements planifiés ou en cours que le bot voit (`GuildProjection.StageInstances` et `ScheduledEvents`,
  [`gateway.md`](gateway.md), « Événements planifiés, stages et auto-modération ») ; `soundboard_sounds` vide (non
  modélisé). L'invocateur n'est donc
  dans `Guild.Users`, et sa présence dans `Guild.Presences`, que s'il est en vocal. `VoiceState.User` est `null` :
  un élément de `voice_states` n'a pas de `member` (à confirmer, UR-144) ; lire `Guild.Users[userId]`. Aucune
  projection propre aux interactions : un champ ajouté au `GUILD_CREATE` arrive aussi dans `Interaction.Guild`.
- **Transport `Http`** : `null`.
- **DM, group DM, guilde dont le bot n'est pas membre** (application installée sans utilisateur bot, installation par
  l'utilisateur, ou bot parti entre le commit et la projection), guilde disparue : `null`. `GuildId`, `GuildReference`
  et `User` (un `GuildInteractionUser` en guilde) restent remplis par le payload.

La voie directe ne connaît pas de session : la forme suit les défauts de NetCord, pas les intents d'un
`GatewayClient` éventuel du test (celui du harnais Services n'est jamais démarré). La projection n'est pas
prise sous le verrou du commit de l'interaction : le cache d'un vrai client n'est pas lié au payload.

### Transport `Http`

Le répondeur reproduit `HttpInteractionParser` : `callback.Serialize()` donne le corps, qui va à
`RespondInline(id, mediaType, octets)` ; il renvoie `null` même avec `withResponse` et ne lève
jamais de `RestException`. Un second appel lève `InvalidOperationException` (compteur
`Interlocked`) : rien n'atteint le fake, ce n'est pas une tentative refusée.
`client.SendInteractionResponseAsync` reste possible sur ce transport : c'est l'entrée REST,
rapportée `InteractionCallbackEntry.Rest`.

## Réponse initiale

Deux entrées, une mutation (`RespondToInteraction`).

- **Route** `POST /interactions/{interaction_id}/{interaction_token}/callback`
  (`InteractionRoutes`). Anonyme admis, aucune portée résolue, aucun `StateCaller`. Validateur :
  `interaction_id` Snowflake, `with_response` booléen (`FormValidation.ReadQueryBoolean` :
  `true`/`false` sans casse, `1`/`0`, sinon `BOOLEAN_TYPE_CONVERT`), puis
  `InteractionCallbackValidators.TryRead`. Réponse : 204, ou 200 avec `InteractionCallbackResponseBody`
  (`interaction.{id, type, activity_instance_id, response_message_id, response_message_loading,
  response_message_ephemeral}` et `resource` pour 4, 7 et 12 seulement).
- **Entrée inline** `RespondInline`. Même lecteur et même mutation ; ni authentification, ni
  interception, aucune ligne dans `Recorded.Requests`. Un corps refusé par le lecteur est
  gardé par `RecordInteractionCallbackRefusal` avec le statut et le code que la route aurait
  répondus.

### Lecteur structurel (`TryRead`)

Corps JSON, ou multipart (`payload_json`, `files[n]`) lu par `MessageFormReaders.TryReadBody`, qui
juge d'abord les limites d'envoi : corps de plus de 25 Mio ou fichier `files[n]` de plus de 20 Mio ⇒
413 `40005` (voir « Limites d'envoi ») ; puis JSON illisible : `50109`. Puis, dans un seul `50035` : `type` requis et dans `{1, 4, 5, 6, 7, 8,
9, 12, 13}` (sinon `BASE_TYPE_CHOICES`) ; `data` non objet hors types 1, 6, 12, 13 :
`MODEL_TYPE_CONVERT`. Par type :

| Type | Lecture de `data` |
| --- | --- |
| 4, 5, 7 | message : `content` (2 000), `tts`, `flags`, `embeds` (`EmbedValidation`), `allowed_mentions` avec `parse` exclusif de ses listes, métadonnées de pièces jointes avec `title` borné (hypothèse UR-042) ; `components` jugés par `ComponentValidation.ReadMessageComponents` puis normalisés (« Composants d'un message » ; structure des composants, y compris le jugement à l'édition : voir [`rest-validation.md`](rest-validation.md), « Composants des messages ») ; `poll` lu par `PollValidation.ReadPoll` pour 4 et 5, jamais pour 7 (« Sondages ») |
| 4 | en plus : message vide ⇒ `50006` « Cannot send an empty message » |
| 8 | `choices` : 25 au plus, `name` 1 à 100, `value` chaîne (6 000) ou nombre, `name_localizations` |
| 9 | `custom_id` 1 à 100, `title` 1 à 45, `components` jugés par `ComponentValidation.ReadModalComponents` (« Composants d'un modal ») |
| 1, 6, 12, 13 | ignoré |

Le lecteur ne lit pas l'état : un callback mal formé vers une interaction inconnue reçoit
`50035`, pas `10062`.

### Composants d'un modal

`ReadModal` (`InteractionCallbackValidators`) lit `custom_id` et `title`, puis remet `components` à
`ComponentValidation.ReadModalComponents(root, "components", scope)`, qui juge toute la structure (types par position, champs
requis, bornes, `custom_id` et `id` uniques, options, valeurs par défaut) : règles, codes, messages et hypothèses (UR-195,
UR-098) dans [`rest-validation.md`](rest-validation.md), « Composants d'un modal ». Le lecteur rend le tableau même quand il
contient des composants refusés : `ReadModal` ne le clone, et ne crée l'`InteractionModalValue`, que si la vue `data` des
erreurs est vide (`scope.IsEmpty`). Les fautes de `custom_id`, de `title` et des composants sont réunies dans un seul `50035`
sous `data` ; comme partout, une erreur de conversion (`BASE_TYPE_BAD_TYPE`, `ENUM_TYPE_COERCE`…) masque les autres fautes, et
seules les conversions sont alors rendues (UR-074, `FormErrors`). Le refus est le même par la route (voie directe, dispatch) et par l'entrée inline.

Un modal refusé ne change rien : aucun fait, pas de `Callback` ni de `Modal` ; le refus (type 9, 400, `50035`) va dans
`RejectedCallbacks`, l'interaction reste sans réponse et le bot peut encore répondre. `ModalSubmit(opened)` ne reçoit donc que
des modals valides.

Un modal accepté est gardé **tel qu'envoyé** (`InteractionModal.Components`), sans être complété, à une exception près : les
extensions des `file_types` d'un `FileUpload` sont gardées et rendues en minuscules
(`ComponentValidation.NormalizeModalComponents` ; documenté, `reference.mdx`, « File Type Filtering »). Un entier écrit en
chaîne (`"18"`) est accepté (extrapolé du `type` d'un salon (UR-004), à confirmer (UR-098)) : la soumission rend l'entier. Le
Color Picker (28) d'un `Label` est refusé parce que NetCord ne l'a pas et que `ModalSubmit` ne saurait pas le remplir.

### Limites d'envoi (`40005`)

Les quatre routes d'interaction qui portent un corps de message (callback, followup, deux éditions par jeton) et l'entrée
inline lisent leur corps par `MessageFormReaders.TryReadBody`, et en héritent les bornes (détail et sources :
[`rest-validation.md`](rest-validation.md), « Limites d'envoi ») : `MaxRequestSize` (25 Mio) pour le corps,
`MaxFileSize` (20 Mio) par fichier, ⇒ 413 `40005` « Request entity too large. Try sending something smaller in
size » (`DiscordError.RequestEntityTooLarge`). Place dans l'ordre des refus :

| Route | Avant `40005` | Après `40005` |
| --- | --- | --- |
| callback (route) | `50035` sur `interaction_id` et `with_response` (`InteractionRoutes.ValidateCreateResponse`) | `50109`, `50035` du corps, `50006`, puis tous les refus de l'état (`10062`, `40060`…) |
| callback (inline) | — | idem ; le refus est gardé par `RecordInteractionCallbackRefusal` (413, `40005`, `Inline`) |
| followup, `PATCH …/@original`, `PATCH …/messages/{id}` | `50035` sur `webhook_id`, `message_id` et la query (`WebhookValidators`) | `50109`, `50035` du corps, `50006`, puis l'état (`10015`, `50027`, `10003`, `10008`) |

Un callback refusé en `40005` laisse l'interaction sans réponse : il entre dans `RejectedCallbacks` (type lu par
`InteractionCallbackPeek` dans `payload_json`) et une réponse suivante dans les bornes est acceptée. Statut 413,
texte et ordre sont des hypothèses (UR-106). `attachment_size_limit` du payload annonce la même borne par fichier.

### Mutation `RespondToInteraction`

Sous le verrou, avec l'instant lu une fois. Si l'interaction existe, le signal de réveil est levé
d'emblée (acceptation comme refus). Contrôles, dans cet ordre ; le premier qui échoue écrit un
`InteractionCallbackRefusalRecord` (raison, `Δ` comparé) et ne commit rien :

| Ordre | Raison | Condition | Réponse |
| --- | --- | --- | --- |
| 0 | `UnknownInteraction` | ID inconnu (aucun enregistrement : rien à garder) | 404 `10062` « Unknown interaction » |
| 1 | `UnknownInteraction` | jeton de la route différent du sien | 404 `10062` |
| 2 | `Expired` | `Δ ≥ 3 s` (`InitialResponseDeadline`, borne exclusive) | 404 `10062` |
| 3 | `AlreadyAcknowledged` | `Callback` déjà posé | 400 `40060` « Interaction has already been acknowledged. » |
| 4 | `CallbackTypeNotAllowed` | type absent de `AllowedCallbackTypes(type d'interaction)` | 400 `50035` sur `type`, `BASE_TYPE_CHOICES` listant les types permis |
| 5 | `UnknownChannel` | callback 4 ou 5 : salon de l'interaction absent | 404 `10003` (hypothèse, UR-041) |
| 5 | `EphemeralPoll` | callback 4 à `poll` dont l'état force l'éphémère (`ForcesEphemeral`) ; un corps qui porte lui-même le drapeau est refusé à la lecture | 400 `50035` sur `data.poll` (« Sondages » ; hypothèse P5, UR-233) |
| 5 | `UnknownMessage` | callback 6 ou 7 : pas de message source (modal du test ou ouvert par une commande), ou message disparu | 404 `10008` (hypothèse) |
| 5 bis | `CannotEditPollMessage` | callback 7, même sans données, sur un message à sondage ; un 6 passe | 400 `520003` « Cannot edit a poll message » (portée : hypothèses P1 à P3, UR-233) |
| 5 bis | `ThreadArchived` | callback 7 avec des données, sur un message non éphémère d'un fil archivé depuis l'interaction (`IsInArchivedThreadUnderLock`) ; un 6, ou un 7 sans données, n'écrit rien et passe | 400 `50083` « Thread is archived » (code documenté pour l'édition d'un message ; callback : hypothèse T28) |
| 6 | `UnknownAttachment` | callback 7 qui veut conserver une pièce (`data.attachments[].id`) que le message n'a pas ; la première seulement (`UnknownAttachmentIndex`) | 400 `50035` sur `data.attachments.N`, `ATTACHMENT_NOT_FOUND` « Attachment data not found » (extrapolé de l'édition d'un message de salon, UR-011, 4.d) |
| 7 | `InvalidComponents` | callback 7 : premier niveau des composants, ou champs hérités, incompatibles avec le drapeau `IS_COMPONENTS_V2` du message après la mise à jour (`MessageComponents.CheckEdited`) | 400 `50035` sous `data` ([`rest-validation.md`](rest-validation.md), « Composants des messages ») |
| 8 | `EmptyMessage` | callback 7 qui touche au contenu, aux embeds, aux pièces ou aux composants et laisserait le message sans aucun d'eux (`WouldUpdateBeEmpty`) ; un message à stickers, que le callback ne peut pas retirer, n'est jamais vide | 400 `50006` « Cannot send an empty message » |

`AllowedCallbackTypes` : commande ⇒ 4, 5, 9, 12 ; composant ⇒ 4, 5, 6, 7, 9, 12 ; soumission de
modal ⇒ 4, 5, 6, 7, 12 ; autocomplétion ⇒ 8 seul ; ping ⇒ 1. Le type 13 n'est permis nulle part.
Les raisons n'ont pas de statut dans l'état : `InteractionCallbackRefusals.ToError` en tire
l'erreur de la route, et `ToRejected` le couple lu par `InteractionResult`.

Effets d'une acceptation, en un commit :

- **4 et 5** : message du bot, type 20 (commande slash), 23 (menu contextuel) ou 0 ; `flags`
  filtrés par `CallbackMessageFlags` ; un 5 ne garde que `EPHEMERAL` et pose `LOADING` ; un
  éphémère va dans `_ephemeralMessages` (rien dans le salon, ni `last_message_id`), un autre dans
  `_messages` et l'index du salon ; fait `MessageCreated` (porteur du drapeau 64). Non éphémère, dans un fil
  archivé depuis l'interaction, même verrouillé, il le désarchive d'abord (`ThreadUpdated` ; hypothèse T28), et le bot
  n'entre pas dans le fil (T9). Les pièces sont
  allouées avant les embeds, dont les URL `attachment://nom` sont réécrites par `AttachmentLinks.Rewrite`
  (voir « Réécriture `attachment://` »).
- **6 et 7** : agissent sur `SourceMessageId` (éphémère ou non), qui devient la réponse originale
  (`ResponseMessageId`, inscrit dans `_interactionMessageIds`) ; les ID des pièces nouvelles et des médias de composants
  sont alloués **avant** toute écriture (l'acquittement compris), par `PrepareEditedMediaUnderLock`
  ([`state.md`](state.md), « ID d'une édition ») ; un 7 applique contenu, pièces conservées
  (toutes connues du message : `UnknownAttachment` sinon) et ajoutées,
  **puis** les embeds envoyés, réécrits contre les pièces que le message a après la mise à jour,
  composants envoyés, `SUPPRESS_EMBEDS`, mentions (si le texte est réécrit : « Mentions »), `edited_timestamp`
  et publie `MessageEdited` ; un 6 ne change rien.
- **8** : `Choices` (réponse d'une autocomplétion, seul type qu'elle accepte ; `Response` reste `null`,
  une route à jeton rend `10008`). **9** : `Modal`. **1, 12** : acquittement seul ; le 12 rend un
  `activity_instance.id` déterministe `i-{interaction}-activity`. Aucun fait pour 1, 6, 8, 9, 12.

### Mentions

Sans `allowed_mentions`, le défaut est celui du **message écrit**, pas de la route : `parse: ["users"]` pour un
message créé par une interaction, tout pour un message ordinaire. La règle est dans l'état, en un seul point
([`state.md`](state.md), « Mentions par défaut ») ; aucun appelant ne la connaît.

| Écriture | Message écrit | Sans `allowed_mentions` |
| --- | --- | --- |
| callback 4, followup | créé par l'interaction | utilisateurs seuls |
| `@original` ou premier followup après un 5 | le différé, créé par l'interaction | utilisateurs seuls (l'`allowed_mentions` du 5 n'est pas gardé) |
| callback 7, puis `@original` | le message du composant | utilisateurs seuls s'il vient d'une interaction, tout s'il est ordinaire (`POST /channels/{id}/messages`, seed) |
| édition par jeton, `PATCH` de salon | réponse ou followup | utilisateurs seuls |

- Une édition sans `allowed_mentions` revient à ce défaut, quoi qu'ait permis la création.
- Un callback 7, comme toute édition, ne reconstruit les mentions que s'il réécrit le texte : `content` envoyé
  (vide ou `null` compris), ou `components` envoyés à un message Components V2 après la mise à jour. Sinon elles
  restent, même avec un `allowed_mentions`. Le texte d'un message V2 est celui de ses Text Display
  ([`state.md`](state.md), « Texte lu pour les mentions »), à la création (4, followup) comme à l'édition.
- `content` vide ou `null` envoyé **seul** (sans `components`) à un message Components V2 relit donc les mentions dans
  ses composants stockés, selon l'`allowed_mentions` de l'édition ou le défaut : hypothèse, à confirmer (UR-163).
- Le ping de l'auteur cité par une réponse du bot : [`state.md`](state.md), « Mentions d'une édition » (UR-161).

### Permissions d'écriture

Décision : [ADR 0019](../adr/0019-permissions.md), § 2 et amendement 19B. Deux faits d'`InteractionSnapshot`, fixés à la
création et jamais recalculés, filtrent ce qu'une interaction écrit, sans erreur ni changement des utilisateurs mentionnés :

- **`AppPermissions`**, l'`app_permissions` **envoyée** (le payload lit la même valeur) : son `MENTION_EVERYONE` juge les
  mentions et son `USE_EXTERNAL_EMOJIS` l'emoji d'une autre guilde écrit dans le texte, par
  `InteractionWritePermissions(interaction)` (`State/FakeDiscordState.Interactions.cs`), un `MessageWritePermissions` que
  reçoit chaque écriture de texte ;
- **`MaySendTts`**, que calcule `MaySendTtsUnderLock` (`State/FakeDiscordState.Permissions.cs`) : le `SEND_TTS_MESSAGES`, dans le salon, de celui dont
  vient l'`app_permissions`, lu **avant** la réduction à `ResponsePermissions`. La valeur envoyée ne peut pas le dire : sans
  utilisateur bot ou en salon privé, elle n'a jamais ce bit.

| Permission absente | Effet | Écritures |
| --- | --- | --- |
| `MENTION_EVERYONE` | `mention_everyone` faux ; un rôle non `mentionable` absent de `mention_roles`, quel que soit l'`allowed_mentions` | callback 4, callback 7, followup, édition par le jeton (`@original` après un 5, un 6 ou un 7 compris) |
| `USE_EXTERNAL_EMOJIS` | `<:nom:id>` et `<a:nom:id>` d'une autre guilde gardés `:nom:`, dans `content` ou, pour un message V2, dans ses Text Display ([`state.md`](state.md), « Emojis externes dans le texte d'un message ») | les mêmes, éphémères compris, pour le texte que l'écriture envoie |
| `SEND_TTS_MESSAGES` | `tts: false` | callback 4, followup (une édition ne change pas `tts`) |

L'interaction **qui écrit** décide, pas celle qui a créé le message : un clic juge le panneau qu'il met à jour, même
message ordinaire du bot. Une route de salon sur le même message juge le bot ([`state.md`](state.md), « Permissions de
mention »).

| Lieu et clés | `app_permissions` (« Permissions ») | `@everyone`, rôle non `mentionable` | emoji d'une autre guilde | `tts` |
| --- | --- | --- | --- | --- |
| guilde, clé `"0"`, bot membre | celles du bot dans le salon ; toutes pour un administrateur (défaut du seed) | selon le bot | selon le bot | selon le bot |
| guilde, clé `"0"`, sans utilisateur bot | `@everyone & ResponsePermissions` | selon `@everyone` | selon `@everyone` | selon `@everyone` dans le salon |
| guilde, clé `"1"` seule, bot membre ou non | invocateur `& ResponsePermissions` | selon l'invocateur | selon l'invocateur | selon l'invocateur dans le salon |
| DM du bot | `BotDmPermissions` | gardé (pas de rôle en DM) | gardé | gardé |
| group DM, DM entre deux utilisateurs | `PrivateChannelPermissions` | gardé | réduit, quelle que soit la guilde de l'emoji | gardé |

Dans un fil, « le salon » est son parent. Un emoji de l'application n'est jamais réduit.

| Règle | Statut |
| --- | --- |
| les permissions `MENTION_EVERYONE` et `SEND_TTS_MESSAGES` d'une réponse sont celles du bot, overwrites compris ; sans utilisateur bot, elles « dépendent d'`@everyone` » | documenté (`change-log.mdx`, 2022-06-29, « Changes to Bot Permissions for Interactions and Webhooks ») ; à confirmer (UR-210, 3.a, 3.f) |
| la même règle vaut pour les éditions d'une réponse et les followups | documenté pour le bot (`change-log.mdx`, 2023-11-01, « Fix Message Edit Interaction Response Permissions » : « updated to follow a bot user's permissions ») ; à confirmer (UR-210, 3.a) |
| `MaySendTts` lit la valeur **calculée** du salon (overwrites et timeout compris), sans permission implicite : un bot sans `SEND_MESSAGES` mais avec `SEND_TTS_MESSAGES` garde le `tts` de sa réponse, alors qu'une route de salon lit la valeur appliquée ([`state.md`](state.md), « Permissions des routes de messages ») | hypothèse : une réponse ne demande pas `SEND_MESSAGES` au bot, et l'`app_permissions` est elle aussi une valeur calculée ; à confirmer (UR-210) |
| filtrer sans refuser | hypothèse (HM4 de [`rest-validation.md`](rest-validation.md)), à confirmer (UR-210, 3.a) |
| un clic juge un message que l'interaction n'a pas créé | hypothèse (HM4), à confirmer (UR-210, 3.b) |
| valeurs de la création, valables toute la vie du jeton | hypothèse (HM4), à confirmer (UR-210, 3.c) |
| salon privé : `@everyone` et `tts` gardés | `MENTION_EVERYONE` documenté dans la valeur envoyée ; `tts` : hypothèse (`permissions.mdx` ne donne `SEND_TTS_MESSAGES` qu'aux salons de guilde, et l'ADR 0019, § 2, exempte les salons privés, comme pour une route de salon), à confirmer (UR-210, 3.d) |
| clé `"1"` seule : l'invocateur décide des mentions, des emojis externes et du `tts` | hypothèse (`application.mdx`, « User Context » : « forced to respect the user's permissions »), à confirmer (UR-210, 3.e, pour les mentions et le `tts` ; UR-230 pour les emojis externes) |
| `USE_EXTERNAL_EMOJIS` compte pour une réponse, un followup et leurs éditions | documenté (`change-log.mdx`, 2022-06-29 et 2023-11-01) ; l'absence du bit dans un group DM et un DM entre utilisateurs aussi (`receiving-and-responding.mdx`) |
| sans ce bit, l'emoji devient `:nom:` au lieu d'un refus | hypothèse (HE1 à HE6 de [`state.md`](state.md)), à confirmer (UR-230, étape 3) |

Tests : `Interactions/InteractionWritePermissionTests` (route, entrée inline, dispatch, chaque écriture, éphémères,
permissions changées ou bot retiré après la création, salons privés, guilde sans le bot, installation utilisateur) ;
`Interactions/ExternalEmojiWriteTests` (les mêmes cas pour l'emoji d'une autre guilde, plus les Text Display et un fil) ;
`Services/ApplicationCommandHarnessTests` (réponse d'un module).

### Réécriture `attachment://`

Comme les routes de salon (`FakeDiscordState.Messages.cs`), toute écriture d'embeds d'un message
d'interaction passe par `AttachmentLinks.Rewrite(embeds, channelId, attachments)` (`State/AttachmentLinks.cs`) :
l'URL `attachment://nom` de l'image, de la miniature et des icônes de pied et d'auteur devient
`https://cdn.discordapp.com/attachments/{channel_id}/{attachment_id}/{nom}` de la pièce de ce nom ; un nom
qu'aucune pièce ne porte reste tel quel (décision UR-107). L'état réécrit à l'écriture : toutes les lectures
(`InteractionResult`, routes à jeton, `GET` de salon, dispatchs, `resource.message`) voient l'URL CDN.

| Écriture | Méthode | Pièces comparées |
| --- | --- | --- |
| callback 4 | `CreateResponseUnderLock` | celles de la réponse (un 5 n'a ni embed ni pièce) |
| callback 7 | `UpdateSourceMessageUnderLock` | celles du message après la mise à jour (conservées + ajoutées) |
| followup | `CreateInteractionFollowup` | celles du followup |
| édition par jeton, et premier followup après un 5 | `ApplyInteractionEditUnderLock` | celles du message après l'édition |

Un embed non renvoyé par une édition garde l'URL déjà réécrite.

## Routes à jeton

Sept clés `…/webhooks/{webhook_id}/{webhook_token}…` (`WebhookRoutes`), un handler par clé,
partagées avec les webhooks entrants : `IsApplicationWebhook(webhook_id)` départage, dans le
validateur et le handler ([`rest-validation.md`](rest-validation.md), « Webhooks » ; état :
[`state.md`](state.md), « Webhooks »). Ce qui suit ne vaut que pour une interaction.

Anonyme admis, pas de portée, pas de `StateCaller`. Les opérations d'état
(`GetInteractionWebhookMessage`, `Edit…`, `Delete…`, `CreateInteractionFollowup`) résolvent d'abord le
jeton par `ResolveInteractionTokenUnderLock`, dans cet ordre :

| Ordre | Refus | Condition | Réponse |
| --- | --- | --- | --- |
| 1 | `UnknownWebhook` | `webhook_id` n'est pas l'application : garde de l'état, que les routes n'atteignent pas. Elles envoient tout autre `webhook_id` aux opérations des webhooks entrants (`ExecuteWebhook`, `GetWebhookMessage`…), qui rendent `10015` si aucun webhook n'a cet ID, ou si c'est celui d'un webhook de type 2 (suivi d'annonces), qui n'a pas de jeton (hypothèse, UR-247) | 404 `10015` « Unknown Webhook » |
| 2 | `InvalidToken` | jeton jamais émis, ou `Δ ≥ 15 min` (`InteractionTokenLifetime`, borne exclusive) | 401 `50027` « Invalid Webhook Token » |
| 3 | `NotAcknowledged` | pas de réponse initiale | 404 `10015` |
| 4 | `UnknownChannel` | followup : salon disparu, **avant** le message en attente d'un `defer` | 404 `10003` |
| 4 | `UnknownMessage` | message qui n'est ni la réponse originale ni un followup de cette interaction, ou disparu (salon compris), ou callback sans message (8, 9, 12) | 404 `10008` (UR-043, UR-053) |
| 4 bis | `CannotEditPollMessage` | édition, quel que soit le corps, d'un message à sondage | 400 `520003` « Cannot edit a poll message » (P1 à P3, UR-233) |
| 4 bis | `ThreadArchived` | édition d'un message non éphémère d'un fil archivé (`IsInArchivedThreadUnderLock`) ; le verrou ne la refuse pas, et la suppression passe | 400 `50083` « Thread is archived » (hypothèse T28, UR-231) |
| 5 | `FollowupLimitReached` | followup d'une interaction à clé `"1"` seule (`Owners.GuildInstall` nul) qui en a déjà créé `MaxUserInstallFollowups` (5) ; après la branche qui complète un `defer`, avant toute allocation | 400 `40094` « This interaction has hit the maximum number of follow up messages » (UR-126) |
| 5 | `EphemeralPoll` | `poll` ajouté à la réponse éphémère d'un callback 5 (`@original` ou premier followup), ou à un followup que l'état force éphémère (après `FollowupLimitReached`) | 400 `50035` sur `poll` (« Sondages » ; P5, UR-233) |
| 5 | `UnknownAttachment` | édition qui veut conserver une pièce (`attachments[].id`) que le message n'a pas ; la première seulement | 400 `50035` sur `attachments.N`, `ATTACHMENT_NOT_FOUND` « Attachment data not found » (extrapolé de l'édition d'un message de salon, UR-011, 4.d) |
| 6 | `InvalidComponents` | édition : même contrôle que le callback 7 (`MessageComponents.CheckEdited`) | 400 `50035` ([`rest-validation.md`](rest-validation.md), « Composants des messages ») |
| 7 | `EmptyMessage` | édition qui touche au contenu, aux embeds ou aux pièces et laisserait le message sans contenu, embed, pièce ni composant (`WouldBeEmpty`) : les composants comptés sont ceux envoyés (`components` non vide ne refuse jamais ; `components: []` les retire), sinon ceux que le message garde ; un `poll` compte s'il est ajouté (`AddsPoll`), pas s'il est ignoré ; un message à stickers, que l'édition ne peut pas retirer, n'est jamais vide (même règle au callback 7) | 400 `50006` (à confirmer, UR-091) |

- **Followup** : `wait` toujours vrai (le message est rendu quelle que soit la query) ; `thread_id`, `username` et `avatar_url` ignorés
  (hypothèse, UR-005). Premier followup après un callback 5 dont le message porte encore `LOADING` :
  il **édite** ce message (contenu forcé, drapeau éphémère ignoré) et ne crée rien. Sinon un message
  du bot au type de la réponse originale, éphémère (drapeau 64) rangé hors du salon ; son ID entre
  dans `FollowupIds` ; fait `MessageCreated`. Dans un fil archivé, l'un comme l'autre, s'il n'est pas éphémère, le désarchive :
  `ThreadUpdated` précède `MessageCreated` ou `MessageEdited`, une fois tous les ID alloués.
- **Contrôles d'une édition** : `CheckInteractionEdit` (`EphemeralPoll`, `UnknownAttachment`, `InvalidComponents`,
  `EmptyMessage`) juge l'édition par jeton **et** le premier followup après un callback 5, qui est une édition : le message
  en attente a pu être modifié par la route de salon.
- **Limite de cinq** : `FollowupIds.Count` suffit. Il garde l'ID d'un followup supprimé (qui compte donc
  encore) et n'a pas le premier followup d'un `defer` (il édite). Elle se juge sur les clés écrites à la création
  de l'interaction, que le départ du bot ne révise pas. Un refus se lit dans `InteractionResult.Requests`, pas
  dans `RejectedCallbacks` ; éditions, suppressions et `@original` ne sont pas limitées.
- **Édition** (`ApplyInteractionEditUnderLock`) : champs absents inchangés (composants compris),
  pièces réglées avant les embeds (réécriture `attachment://`, voir plus haut), état éphémère immuable,
  `LOADING` retiré, `edited_timestamp`, fait `MessageEdited`.
- **Suppression** : retire le message du dictionnaire où il se trouve ; fait `MessageDeleted`
  portant `IsEphemeral`. L'interaction garde l'ID, qui ne désigne plus rien.
- Un jeton ne lit que les messages de son interaction.

**Retenue pendant une livraison HTTP** (M5-02). Avant l'opération d'état, la liaison que construit `WebhookRoutes.Bind` appelle
`HoldInteractionTokenRequest` : si le refus serait `NotAcknowledged` (ordre 3) et que l'interaction est livrée par
`PostAsync` ou `PingAsync` sans que la réponse de l'endpoint soit réglée, la requête attend, hors du verrou, une réponse
initiale acceptée ou ce règlement, puis l'opération ordinaire juge tout de nouveau, horloge relue. Elle n'entre dans le
journal qu'à sa fin. Les autres voies ne sont jamais retenues. C'est, avec le délai d'interception, la seule suspension
possible d'un appel REST. Conditions, libération et diagnostic : [`hosting.md`](hosting.md), « Livraison en cours ».

Lecture et refus (`WebhookValidators`, `WebhookRoutes`) :

- Les erreurs de `webhook_id` et du `message_id` éventuel sont regroupées dans **un seul**
  `FormErrors`.
- Followup : les paramètres de query `thread_id`, `wait` et `with_components` et les champs du
  corps `username`, `avatar_url`, `thread_name` et `applied_tags` sont lus **par leur type, sans
  leurs bornes**, puis ignorés : un champ que Discord ignore pour un followup ne doit pas faire
  refuser la requête (ADR 0007, § 5). Le reste du corps passe par `MessageFormReaders`.
- Édition : `SUPPRESS_EMBEDS` est le seul drapeau modifiable, `IS_COMPONENTS_V2` peut être posé ; les ID des pièces et des
  médias de composants sont alloués **avant** toute écriture.
- Les refus de l'état sont des `InteractionWebhookRefusal`, traduits par `WebhookRoutes.ToError` ;
  ils n'utilisent pas `StateFailureKind`.

### Rattachement au journal

Les huit liaisons (callback et sept routes à jeton) passent un `RestInteractionAttacher` à
`RouteBinding.Of(…, interactionAttacher: AttachToInteraction)`. Le pipeline l'appelle à l'étape 6 pour
toute tentative **répondue**, handler appelé ou non (validation, interception comprises), avant de
masquer les jetons, hors de tout verrou d'état ([`rest-pipeline.md`](rest-pipeline.md)). Le crochet ne lit
que `RouteParameters` et ne lève jamais :

| Route | Lecture | Opération d'état | Rattachée si |
| --- | --- | --- | --- |
| callback | `interaction_id` (entier décimal) | `FindCallbackRouteInteraction` | l'interaction existe, quel que soit le jeton (comme `RecordInteractionCallbackRefusal` : tout refus de `RejectedCallbacks` venu de REST a sa requête) |
| `/webhooks/…` | `webhook_id`, `webhook_token` | `FindWebhookRouteInteraction` | `webhook_id` est l'application et le jeton a été émis par ce fake, **même expiré** (`50027`) ou avant la réponse initiale (`10015`) |

Non rattachées : une tentative sans réponse (annulée, en faute, route non implémentée), un 401
d'authentification (le crochet n'est posé qu'après), un jeton jamais émis ou un autre `webhook_id`, les
routes de salon sur un message de l'interaction, et l'entrée inline (pas de requête REST).

## Éphémères, purge, refus gardés

Le modèle d'état (deux dictionnaires, retrait d'un salon sans fait par message, liste des refus)
est dans [`state.md`](state.md). Côté interactions :

- La place d'un message est fixée à sa création. Les routes de salon ignorent un éphémère : 404
  `10008`.
- Retirer un salon réveille les attentes ; la réponse et les followups éphémères ou publics partent
  avec lui, `Response` vaut `null` et `Followups` ne liste que les messages existants.
- Écrivains d'un refus de réponse initiale : la mutation (règles d'état, avec le `Δ` comparé) ;
  le pipeline REST à l'étape 6, **avant** le journal, quand le handler n'a pas été appelé
  (validation, interception) par le crochet `RestRefusalRecorder` de la liaison
  (`InteractionRoutes.RecordRefusal` lit le type par `InteractionCallbackPeek`, une lecture
  indulgente) ; l'entrée inline pour un corps refusé par le lecteur. Rien n'est écrit pour une
  interaction inconnue, une faute locale ou une annulation. Pas de borne.
- `Elapsed` d'un refus d'état est le `Δ` comparé ; sinon l'instant lu par le pipeline (celui de
  l'entrée de journal) ou par l'entrée inline, moins la création.

## `InteractionResult`

`TakeResult(id, client, out changed, out attached)` lit deux sources, dans cet ordre : il arme
`RestJournal.ArmAttachedSignal()` (`attached`), lit le journal par `DiscordRecording.AttachedTo(id)`
(`RestJournal.SnapshotAttachedTo`, puis projection partagée), **puis** appelle
`GetInteractionOutcome(id, out changed)` : en une prise de verrou, l'interaction, `Callback`, la
réponse originale (éphémère comprise), les followups existants, le modal, les choix et les refus. Tout
ce que `Requests` montre a donc déjà son effet dans le reste. `GetInteractionOutcome` **écrit** aussi : avant de lire,
il termine les sondages échus du fake entier, puis archive les fils échus de la guilde de l'interaction ([`state.md`](state.md),
« Où la passe est lancée »). `GetResult` et chaque tour de `WaitForAsync` peuvent donc publier `MessageEdited`,
`MessageCreated` et `ThreadUpdated`.

Assertions sur la photographie : `InteractionResultAssertions` (amendement 12B de
l'[ADR 0012](../adr/0012-agnostic-assertions.md)), détail dans [`assertions.md`](assertions.md).

Chaque `MessageSnapshot` passe par `RestMessageProjection.ToRestMessage` : il est sérialisé comme la réponse des routes à jeton et de
`GET …/messages/{id}` (`MessageWire.ToResponse`, composants gardés compris, puis
`FakeDiscordJsonContext`), relu par NetCord avec `Discord.SerializerOptions` (`JsonMessage`) et
enveloppé dans un `RestMessage` qui garde le client du fake. Les choix deviennent des
`ApplicationCommandOptionChoice` (`JsonApplicationCommandOptionChoice`).

- `Callback` : type, `data` détaché, `IsDeferred` (5 et 6), `IsEphemeral`, `Entry`.
- `Response` : `null` si le message est absent ou parti avec son salon ; pour 6 et 7, le message
  du composant.
- `Requests` : les tentatives rattachées (voir « Rattachement au journal »), dans l'ordre du journal,
  erreurs comprises. L'inverse n'est pas vrai : l'effet d'une requête est dans l'état **avant** qu'elle entre au
  journal, donc une attente sur `Followups` ne dit rien de `Requests`. Ce sont **les instances** de `Recorded.Requests` (ADR 0012, « Identité ») :
  `DiscordRecording` garde, à côté de sa projection, un dictionnaire tentative → enregistrement (égalité
  de référence) pour les seules tentatives rattachées, rempli par la même mise à jour
  (`CatchUpUnderLock`) que `Requests`. Une liste vide n'alloue rien.

- `EndpointStatusCode` : le statut de l'endpoint pour `PostAsync` et `PingAsync`, `null` par les autres voies et tant
  qu'il n'a pas répondu.

### Attentes

- `GetResult(id)` : `InvalidOperationException` pour un ID inconnu, `ObjectDisposedException`
  après la fermeture.
- `WaitForAsync(id, condition, ct)` : vérifie l'ID, puis boucle : `TakeResult(…, out changed, out
  attached, out faults)`, `ThrowHandlerFaults` (« Exceptions des handlers »), condition (hors tout verrou
  du fake), puis attente du premier de `changed`, `attached` ou de l'annulation.
  L'attente passe par un relais `TaskCompletionSource(RunContinuationsAsynchronously)`
  (`SignalWait.WaitAsync`) : ni un changement, ni la fermeture du fake, ni l'annulation du test
  n'exécutent la suite de l'attente sur leur fil. `_disposal` (jamais disposé) est annulé par
  `Close()` : les attentes échouent en `ObjectDisposedException`, sur le pool. C'est `SignalWait` qui choisit
  l'exception : `OperationCanceledException` avec le jeton du test, qui l'emporte, sinon
  `ObjectDisposedException` au nom de `FakeDiscord`.
- **Signal** (amendement 07C). Un `TaskCompletionSource` par fake
  (`NewInteractionObservation`, `RunContinuationsAsynchronously`, fabrique unique). Il est remplacé
  puis complété par `SignalInteractionsObservedUnderLock`, sous le verrou ; la photographie
  suivante arme le neuf. Appelants : `RespondToInteraction` (dès que l'interaction existe),
  `RecordInteractionCallbackRefusal`, `RecordInteractionHandlerFault` (exception d'un handler),
  `RemoveChannelUnderLock`, et `Publish` pour un fait sur un
  message d'interaction (`ConcernsInteractionMessageUnderLock` : création, édition (pin compris),
  suppression, suppression en lot, réactions ; et le fil ouvert depuis un tel message, qui en porte l'ID :
  `ThreadUpdated`, `ThreadMembersUpdated`, `ThreadDeleted`, messages créés ou supprimés dans le fil, pour ses
  compteurs), et la livraison HTTP (requête retenue, statut de l'endpoint, règlement). Le signal est armé avant la
  passe d'archivage : une photographie qui archive un tel fil réveille son propre waiter une fois, sans boucler. Un waiter réveillé reprend le verrou pour sa
  photographie : il voit un commit entier. Un signal par fake réveille aussi pour une autre
  interaction ; la condition est réévaluée au moins à chaque changement de la sienne.
- **Signal du journal** (seconde source). `RestJournal.Record` remplace puis complète son signal,
  sous son verrou, quand il ajoute une tentative rattachée (`RunContinuationsAsynchronously`) : une
  requête qui ne change rien dans l'état (lecture `GET …/@original`, followup refusé en `10015`)
  réveille l'attente. Il n'est jamais complété à la fermeture : l'attente en sort par `_disposal`.
  `SignalWait.WaitAsync(changed, attached, _disposal.Token, token)` pose une continuation par signal, sous un jeton
  `detach` lié au jeton du test et à la fermeture : annulé par l'un ou l'autre (abandon), et annulé par
  l'attente elle-même dès qu'elle reprend, sur le pool. Les deux continuations sont donc retirées de
  leur signal à la reprise **et** à l'abandon : un signal longtemps muet (celui du journal quand
  l'état réveille, ou l'inverse) n'en accumule pas une par tour. Annuler ce jeton n'exécute aucun code
  du waiter. Règles pour toute source future : le signal est armé avant la lecture de
  **chaque** source qu'il garde, et le compléter n'exécute jamais le code d'un waiter.
- **Ce qui tient l'invariant** (M2-18). Deux relais séparent un changement du waiter : le signal (de l'état
  ou du journal) et le relais `resumed` de `SignalWait.WaitAsync`, chacun avec
  `RunContinuationsAsynchronously` ; l'un ou l'autre suffit à faire reprendre le waiter sur le pool.
  `WaitForAsyncWakeTests` le prouve par le comportement (une condition qui bloque jusqu'au retour de l'appel
  REST ou inline du bot ne rend la main qu'après ce retour) : il échoue quand **les deux** options manquent,
  et montre alors aussi le réveil perdu de l'amendement 07C (§ 4) — le waiter lit l'état au milieu de la
  mutation (le signal est levé avant l'écriture), arme le signal neuf et manque le changement ; un modal
  accepté en `Http`, qui ne publie aucun message, n'est jamais vu. Chaque création est tenue par la garde
  textuelle `Architecture/AsynchronousContinuationsTests` : sur tout `src/` (commentaires et chaînes
  blanchis par `RestIsolationScanner.Sanitize`), `new TaskCompletionSource(…)` (générique ou non), et
  `new(…)` à type cible affecté à, initialisant ou rendu par le corps d'expression d'un membre déclaré
  `TaskCompletionSource` (champ, local, propriété, méthode) par le **même type**, dans n'importe quel
  fichier de `src/` (les déclarations sont réunies d'abord, par type englobant le plus proche : une classe
  `partial` comme `FakeDiscordState` déclare un champ dans un fichier et le crée dans un autre, et le
  `_attached` de `DiscordRecording`, un dictionnaire, n'est pas confondu avec celui de `RestJournal`), doivent porter `RunContinuationsAsynchronously` dans leurs arguments.
  Un `new(…)` à type cible après `return`, passé en argument ou dans une branche d'une expression
  conditionnelle (`_t = prêt ? new() : null`) n'est pas vu : écrire ces créations explicitement. Sites couverts : `NewInteractionObservation`
  (état), `RestJournal.NewAttachedSignal`, `SignalWait.WaitAsync`, le délai virtuel de `RestPipeline.DelayAsync`, la
  réception en attente de `FakeWebSocketConnection` et `FlushWaiter` de `FakeGatewayServer` ; aucun n'a dû
  être corrigé.

## Écarts entre le code et l'ADR 0007

Aucun ne change une décision.

| Point | Texte de l'ADR | Code |
| --- | --- | --- |
| `Requests` de `InteractionResult` | « entrées de `Recorded.Requests` rattachées à l'interaction » | livré (M2-03B) ; le rattachement est précisé : callback par l'ID seul, routes à jeton par le jeton même expiré ; les routes de salon sur un message de l'interaction ne sont pas rattachées |
| champs de `ModalSubmitRequest` autres que `WithText`/`WithValues` | renvoyés à M2-05 (« même schéma ») | `WithUsers`, `WithRoles`, `WithMentionables`, `WithChannels`, `WithFile`, `WithRadioGroup`, `WithCheckboxGroup`, `WithCheckbox` ; `ModalSubmit(opened)` exige un callback 9 accepté : à revoir (UR-090) |
| `WithLocale` sur les types dérivés | `SlashCommandRequest`, `ModalSubmitRequest` | livré pour les deux ; les requêtes de composant rendent `InteractionRequest` (`WithLocale` de base) |
| contrôle de composant « désactivé ou d'un autre type » (§ 1) | toujours | conforme : sur tout message (routes de salon, interactions, seed), à toute profondeur d'un message V2 |
| contenu du callback 7 (§ 5, « contenu dépendant de l'état ») | l'ADR ne liste aucun refus pour une pièce jointe « conservée » que le message n'a pas | refusée (`UnknownAttachment`, 400 `50035` `ATTACHMENT_NOT_FOUND`), une seule règle pour les éditions par salon (observée, UR-011, 4.d), par jeton et par callback 7 (extrapolées) |
| Validation contre le registre (§ 1) | « sans commande visible, la commande est *ad hoc* » ; options, types, requises, choix, bornes | livrée (M2-11). « Sans commande visible » est lu au sens strict : **aucune** commande visible, tous types confondus (une commande d'un autre type rend le nom inconnu ; une commande de la guilde A invoquée dans la guilde B sans commande est *ad hoc*) : à revoir (UR-101) ; une globale enregistrée mais inutilisable dans ce contexte (`contexts`, `dm_permission`) est refusée avec un message propre plutôt que comptée comme absente (UR-102) ; ajouts hors de la liste de l'ADR : chemin de sous-commande, `channel_types`, `autocomplete` de l'option tapée, `data.guild_id`, visibilité pour l'invocateur (`default_member_permissions`, permissions de commandes, `nsfw`, M2-11B ; `USE_APPLICATION_COMMANDS` et `SEND_MESSAGES`, qui valent aussi pour une commande *ad hoc*, M2-11C) |

## Hypothèses et observations

| Point | Statut | Renvoi |
| --- | --- | --- |
| statuts et libellés de `10062`, `40060`, `10015`, `50027`, `10008` sur les routes d'interaction | hypothèses (le catalogue donne les codes, pas les statuts) | UR-005, UR-041 |
| type de callback interdit ⇒ 400 `50035` sur `type` ; autocomplétion : 8 seul | hypothèse | UR-041 |
| type 12 accepté hors autocomplétion, sans message | hypothèse | UR-005 |
| type d'un composant de modal hors de sa position ⇒ `UNION_TYPE_CHOICES` à son `type` | règle de la spec, code et message : hypothèses | à confirmer (UR-098) |
| autres refus de structure d'un modal, et cas acceptés faute de source ([`rest-validation.md`](rest-validation.md), « Hypothèses des composants d'un modal ») | règles : spec et docs ; codes, messages et cas acceptés : hypothèses | à confirmer (UR-195) |
| `type` et autres entiers d'un composant (`id`, `style`, `min_values`, `max_values`, `min_length`, `max_length`…), message ou modal, écrits en chaîne (`"1"`) acceptés, rendus en entiers | acceptation : hypothèse (la spec déclare un entier), extrapolée du `type` d'un salon (UR-004) ; rendu en entier : schémas `*ComponentResponse` | à confirmer (UR-098) |
| booléens d'un composant (`disabled`, `default`, `spoiler`, `divider`, `required`) écrits `"true"`, `1`… acceptés, rendus en booléens | acceptation : hypothèse, extrapolée des booléens d'un salon (UR-004) ; rendu : schémas `*ComponentResponse` | à confirmer (UR-098) |
| champ facultatif d'un composant ou d'une option envoyé `null` (`label`, `emoji`, `placeholder`, `disabled`…) rendu absent | acceptation : schémas de requête ; absence de `null` : schémas `*ComponentResponse` ; omission plutôt qu'une valeur par défaut : hypothèse | à confirmer (UR-098) |
| fichier d'un `FileUpload` ou d'une option `ATTACHMENT` jugé sur l'extension de son nom, casse ignorée, groupes compris | documenté (`reference.mdx`, « File Type Filtering ») | — |
| `file_types` : extension composée (`.tar.gz`) comparée à la fin du nom ; liste vide = tout fichier ; refus à la soumission (faute du test), jamais une interaction reçue sans le fichier | hypothèses (docs muettes) | à confirmer (UR-234) |
| Color Picker (28) dans un `Label` refusé de même | limite du fake (NetCord ne l'a pas) ; Discord l'accepte (`components/reference.mdx`) | — |
| jeton jamais émis ⇒ `50027` (fauxcord : `10015`) ; followup avant la réponse initiale ⇒ `10015` | hypothèses arbitrées | UR-005 |
| paramètres de followup ignorés plutôt que refusés | hypothèse | UR-005 |
| `allowed_mentions.parse` exclusif et `title` de pièce jointe bornés sur le callback | hypothèse | UR-042 |
| salon disparu : `10008` (messages), `10003` (followup, callback 4 et 5) ; la purge d'un éphémère avec son salon est un choix du fake | hypothèses | UR-043, UR-040 |
| type d'un message de followup | à confirmer | UR-052 |
| token sur un message qui n'est pas de l'interaction ⇒ `10008` | à confirmer | UR-053 |
| messages éphémères reçus sous `DIRECT_MESSAGES`, sans `guild_id` ni `member` ; `MESSAGE_DELETE` : extension | documenté (`gateway-events.mdx`), extension non vérifiée | UR-044 |
| forme du payload (`guild.features`, `context`, `authorizing_integration_owners`, champs de `channel`) | à confirmer | UR-033 |
| `data.id` : guilde avant globale | à confirmer | UR-049 |
| `data.guild_id` présent pour une commande de guilde, omis pour une globale | documenté (`receiving-and-responding.mdx`, « Application Command Data Structure ») ; NetCord ne l'expose pas | — |
| visibilité d'une globale par `contexts` (0 en guilde, 1 en DM avec le bot) et `dm_permission: false` en DM | documenté (`application-commands.mdx`, « Contexts », `dm_permission`) ; combinaison des deux champs : hypothèse | à confirmer (UR-102) |
| ordre des overwrites de commande, de l'application, puis `default_member_permissions` ; administrateurs toujours admis | documenté (diagramme de `change-log.mdx`, 17 novembre 2022 ; `application-commands.mdx`, « Permissions ») | — |
| `ADMINISTRATOR` accordé par un overwrite du salon : gardé dans `member.permissions`, n'ouvre ni une commande à `default_member_permissions: "0"` ni une à `"8"` | hypothèse | à confirmer (UR-212, étape 8) |
| commande `nsfw` : salon `nsfw` requis en guilde, admise dans tout salon privé ; un administrateur n'en est pas dispensé | salon et DM du bot : documentés (`application-commands.mdx`, « Using Age-Restricted Commands ») ; group DM, DM entre deux utilisateurs et administrateur : hypothèses | à confirmer (UR-197) |
| application non installée dans la guilde : overwrites de commande ignorés, `default_member_permissions` appliqué | overwrites : centre d'aide de Discord (« Command Permissions: control access to specific app commands from server-installed apps ») ; `default_member_permissions` : hypothèse | à confirmer (UR-198) |
| application installée **et** `WithUserInstall()` : les permissions de la guilde cachent la commande quand même | hypothèse | à confirmer (UR-198) |
| commande de guilde cachée : la globale de même type et nom ne reparaît pas | hypothèse | à confirmer (UR-198) |
| membre en timeout : aucune commande d'une application installée ; celles d'une application externe restent invocables, jugées sur les seules permissions que le timeout laisse | installée : documenté (`permissions.mdx`, « Permissions For Timed Out Members ») ; externe : hypothèse | à confirmer (UR-198) |
| `USE_APPLICATION_COMMANDS` absente : commandes d'une application installée refusées, `WithUserInstall()` et overwrite de commande compris | permission documentée (`permissions.mdx`) ; « inaccessible » : centre d'aide ; `WithUserInstall()` et overwrite : hypothèses | à confirmer (UR-211) |
| `USE_APPLICATION_COMMANDS` absente, application externe : commande admise, réponse éphémère | hypothèse (centre d'aide seul) | à confirmer (UR-211) |
| `SEND_MESSAGES` absente : commande `USER` refusée, application externe comprise | application installée : documenté (`application-commands.mdx`, « User Commands ») ; application externe : hypothèse, sources divergentes (`application.mdx`, « User Context », et le centre d'aide décrivent une réponse éphémère, sans exclure `USER`) | à confirmer (UR-211) |
| `SEND_MESSAGES` absente : commandes slash et `MESSAGE` d'une application installée refusées aussi | hypothèse (mainteneur de Discord, `discord-api-docs`, discussion 5097) ; docs muettes | à confirmer (UR-211) |
| options remplies d'une autocomplétion jugées comme à l'envoi (choix, bornes) ; option tapée seulement par son type et `autocomplete` | docs (« as long as that input passes client-side validation ») ; bornes : hypothèse | à confirmer (UR-103) |
| « sans commande visible » : aucune, tous types confondus ; commande d'une autre guilde ⇒ *ad hoc* | décision du fake (lecture stricte de l'ADR 0007 § 1) | à revoir (UR-101) |
| `value` de l'option `focused` : chaîne JSON même pour `INTEGER`/`NUMBER` ; option tapée envoyée en dernier ; options numériques remplies en nombres JSON | hypothèse (docs : exemple chaîne seul) | à confirmer (UR-085) |
| commande de message sur un éphémère : refusée localement | hypothèse | à confirmer (UR-086) |
| cible d'une commande `USER` : tout utilisateur connu, même sans lien avec le salon | décision du fake | à revoir (UR-087) |
| `resolved.members` absent quand la cible d'une commande `USER` n'est pas membre ; pas de `users`/`members` pour l'auteur d'une cible `MESSAGE` | d'après les exemples de `application-commands.mdx` | — |
| `id` des composants générés dans l'ordre du document (parent avant enfants) | règle documentée (« generated sequentially »), ordre exact : hypothèse | à confirmer (UR-091) |
| champs d'un composant hors schéma de réponse (ex. `ComponentType` envoyé par NetCord) non renvoyés | hypothèse (Discord reconstruit les composants) | à confirmer (UR-091) |
| `data.id` (entier) du composant dans une interaction de composant ; `values` toujours présent pour un menu, même vide | `components/reference.mdx` (« Interaction Response Structure ») ; note * de `receiving-and-responding.mdx` | — |
| édition (callback 7, jeton, salon) vidant le message ⇒ `50006` ; callback 6/7 sans message ⇒ `10008` ; `PATCH` avec `components: null` | hypothèses (une règle pour les trois éditions) | à confirmer (UR-091) |
| pièce « conservée » que le message n'a pas ⇒ `50035` `ATTACHMENT_NOT_FOUND`, avant les composants et `50006` | observé sur l'édition d'un message de salon ; callback 7, routes à jeton et ordre : extrapolés | UR-011 (4.d) |
| réponse 4 à un composant ou à un modal : message de type 0 | hypothèse | à confirmer (UR-091) |
| noms des champs `With…` de `ModalSubmitRequest` ; `ModalSubmit(opened)` exige un callback 9 | décision du fake (API publique) | à revoir (UR-090) |
| un modal affiché peut être soumis plusieurs fois | choix du fake (Discord laisse resoumettre après un échec) | — |
| `Interaction.Guild` : guilde du cache en transport `Gateway`, `null` en `Http` | source NetCord (`Interaction.CreateFromJson` avec cache, `HttpInteractionFactory`) | — |
| guilde du cache = `GUILD_CREATE` d'une session aux intents par défaut de NetCord (`members` : le bot et les membres en vocal ; `presences` : celles de ces membres), projetée à l'exécution | décision du fake (la voie directe n'a pas de session), forme fixe à revoir (UR-099) ; sans `GUILD_PRESENCES`, le bot dans `members` est observé (UR-002), les membres en vocal, dans `members` et `presences`, sont documentés (`gateway-events.mdx`, « Guild Create ») ; `voice_states` sans `member` : hypothèse (UR-144) | UR-099, UR-002, UR-144 |
| `RadioGroup` sans choix : `value: null` écrit ; champ omis d'un modal = ce que le modal montre | docs (« or null ») ; défauts : hypothèse | — |
| `40005` (413) sur le callback et les routes à jeton : statut, texte et place (après les paramètres de route, avant le corps et l'état) | code et bornes documentés ; statut et ordre : hypothèses | à confirmer (UR-106) |
| `attachment://nom` sans pièce de ce nom laissé tel quel dans une réponse, un followup ou une édition | décision du fake | UR-107 |
| aucune interaction dans un fil archivé ; réponse ou followup non éphémère qui désarchive, verrou compris ; édition par jeton et callback 7 ⇒ 400 `50083`, suppression permise | commandes : documenté (`threads.mdx`) ; le reste : hypothèses T28 | à confirmer (UR-231) |
| `applied_tags` dans le `channel` racine d'un post, pas dans `resolved.channels` | hypothèse (docs muettes sur le `channel` racine) | à confirmer (UR-231) |
| commande refusée dans un fil privé que l'utilisateur ne voit pas | visibilité documentée (`threads.mdx`, « Private Threads ») ; refus local du fake | — |
| `poll` d'un message éphémère ⇒ 400 `50035` au champ ; `poll` d'une édition ignoré hors réponse différée ; `520003` au callback 7 et aux éditions par jeton | hypothèses P3 à P5 (« Sondages ») ; ajout à une réponse différée : documenté (`webhook.mdx`) | à confirmer (UR-233) |
| `attachment_size_limit` = 20 Mio | `reference.mdx` (maximum des limites ; Nitro et boost non modélisés) | — |

## Sondages

Décision : [ADR 0021](../adr/0021-polls.md), § 2 et § 3. Modèle, fin et passe des échéances : [`state.md`](state.md),
« Sondages » ; bornes du `poll`, code et texte du refus éphémère, hypothèses P1 à P5 (UR-233) :
[`rest-validation.md`](rest-validation.md), « Sondages ». Tests : `Interactions/InteractionPollTests`.

- **Lecture** : `PollValidation.ReadPoll`, le lecteur de la route de salon, pour les callbacks 4 et 5 (`data.poll`), le
  followup et les deux `PATCH` à jeton ; ses erreurs entrent dans le `50035` de la requête, même quand le sondage serait
  ensuite ignoré. Celui d'un 5 est jugé puis abandonné avec le reste de son message ; celui d'un 7 n'est pas lu
  (`IncomingWebhookUpdateForInteractionCallbackRequestPartial` ne l'a pas). L'entrée le porte dans
  `InteractionMessageData.Poll` ou `InteractionWebhookMessageInput.Poll`, que l'exécution d'un webhook entrant partage.
- **Création** : `CreateResponseUnderLock` (callback 4), `CreateInteractionFollowup` et `ApplyInteractionEditUnderLock`.
  Cette dernière n'ajoute le sondage que si `AddsPoll` : message encore `LOADING` (`webhook.mdx` : « Polls can only be
  added when editing a deferred interaction response »), par `@original` ou par le premier followup. Une modification par la
  route de salon ne retire pas `LOADING` : la réponse reste différée et prend encore un sondage. Partout
  ailleurs, le `poll` d'une modification est ignoré, et ne sauve pas le message d'être vide (`50006`). Le message étant
  déjà dans `_messages`, elle appelle `TrackPollUnderLock` elle-même. L'échéance part de l'écriture du sondage, pas du `defer`.
  Aucune permission : le jeton fait foi (ADR 0019, § 2). L'auteur est le bot : il le clôt par `EndMessagePollAsync`.
- **Éphémère** : à la lecture si le corps d'un 4 ou d'un followup porte `EPHEMERAL` ; dans l'état (`EphemeralPoll`) si l'éphémère
  vient du callback 5 ou de `ForcesEphemeral`. `DiscordError.AddEphemeralPoll` est le seul écrivain du champ. Un refus de
  callback entre dans `RejectedCallbacks`, et l'interaction peut encore recevoir une réponse.
- **Components V2** : `poll` et `IS_COMPONENTS_V2` dans le même corps ⇒ 400 `50035` à la lecture, édition comprise. Une
  réponse en attente que la route de salon a passée en V2 est jugée par l'état, au même champ
  (`MessageComponents.CheckEdited`, `addsPoll`).
- **Modification** : `CannotEditPollMessage` dans `EditInteractionWebhookMessage`, juste après
  `FindMessageOfInteractionUnderLock`, et dans `UpdateSourceMessageUnderLock` pour le **callback 7 seulement**, avant l'état
  du fil et tout autre refus du message (P2). Le callback 6 est accepté ; c'est l'édition par jeton qui le suit qui est refusée.
- **Fin** : `expire`, `EndPoll` du seed ou l'échéance. Aucun appel propre : la passe court par les points d'entrée de ces
  chemins (création d'une interaction, `RespondToInteraction`, routes à jeton, `GetInteractionOutcome`), donc `GetResult`
  termine aussi les sondages échus, et le clic sur un message à sondage échu porte le sondage terminé.
- **`InteractionResult`** : aucun membre propre. Le sondage se lit dans `Response.Poll` et `Followups[n].Poll` ; le message de
  résultat est un message ordinaire du salon, sans champ d'interaction (P15), hors de la photographie.
- **Piège NetCord** : `MessageOptions` (`ModifyResponseAsync`) n'a pas de `Poll`. Un bot NetCord ajoute un sondage après un
  `defer` par `SendFollowupMessageAsync` ; `PATCH …/@original` avec `poll` se teste en JSON brut.

## Installation par l'utilisateur

Décision : [amendement 07D de l'ADR 0007](../adr/0007-interaction-model.md#amendement-07d--installation-par-lutilisateur-et-contexte-private_channel)
(M2-13B). Modèle d'état : [`state.md`](state.md), « Installations d'une interaction ». Les effets sur les
commandes visibles, les permissions, le payload et les followups sont décrits dans leurs sections.

### Requête

- `InteractionRequest.WithUserInstall()` pose un drapeau interne `UserInstall` (`bool`) et rend la requête ;
  elle n'a pas d'argument, donc pas d'`ArgumentException`. `SlashCommandRequest` et `ModalSubmitRequest` la
  redéclarent avec `new` pour rendre leur type, comme `WithLocale`. `SlashCommandRequest.Autocomplete(…)`
  **copie** le drapeau avec les options et la locale ; l'appeler ensuite sur l'`AutocompleteRequest` rendu est
  permis aussi. Un second appel est sans effet.
- Deux requêtes la refusent **à l'appel**, par `InvalidOperationException` (la requête sait ce qu'elle est, sans
  lire l'état) ; le message est celui de `UserInstallRefusal`, `private protected virtual`, nul par défaut :

  | Requête | Message |
  | --- | --- |
  | `ComponentRequest` (bouton, menus) | « A component interaction is authorized by the installation of its message: WithUserInstall() does not apply. Call it on the request that created the message. » |
  | `ModalSubmitRequest` né de `ModalSubmit(opened)` | « The submission of a displayed modal is authorized like the interaction that opened it: WithUserInstall() does not apply. » |

- Le drapeau va à l'état par `CreateSlashCommandInput.UserInstall`, `CreateUserCommandInput.UserInstall`,
  `CreateMessageCommandInput.UserInstall` et `CreateModalSubmitInput.UserInstall` (lu pour un modal du test
  seulement). `CreateComponentInput` n'en a pas.

### Lieu de l'interaction

`ResolveInteractionChannelUnderLock(channelId, installer)` (`State/FakeDiscordState.Interactions.cs`)
rend, avec le salon et la guilde, le **lieu** (`InteractionPlace` : `Context` et `InteractionOwners`, types dans
`state.md`). `installer` est l'invocateur si la requête a `WithUserInstall()`, sinon `null`. « Installée » est
`GuildAccess.IsApplicationInstalled`, lue par `GuildInstallationUnderLock` :

| Salon | Application | `WithUserInstall()` | `Context` | `Owners.GuildInstall` | `Owners.UserInstall` |
| --- | --- | --- | --- | --- | --- |
| de guilde | installée, avec ou sans le bot | non | 0 | ID de la guilde | — |
| de guilde | installée, avec ou sans le bot | oui | 0 | ID de la guilde | invocateur |
| de guilde | non installée | non | refus | | |
| de guilde | non installée | oui | 0 | — | invocateur |
| DM du bot | — | non | 1 | `0` | — |
| DM du bot | — | oui | 1 | `0` | invocateur |
| group DM, avec ou sans le bot | — | non | refus | | |
| group DM, avec ou sans le bot | — | oui | 2 | — | invocateur |
| DM entre deux utilisateurs | — | non | refus | | |
| DM entre deux utilisateurs | — | oui | 2 | — | invocateur |

`Context` porte les valeurs de Discord ; NetCord les nomme `InteractionContextType.Guild` (0),
`BotDMChannel` (1, `BOT_DM`) et `DMChannel` (2, `PRIVATE_CHANNEL`).

Le DM du bot est `IsBotDm(channel)` (« Salon privé sans le bot »). Les trois refus passent avant le contrôle de
l'invocateur :

- guilde où l'application n'est pas installée : « The channel {id} belongs to the guild {guild}, where the application
  is not installed: Discord only delivers this interaction to an application the user installed. Seed the guild with
  the bot, add it with guild.Member(discord.ApplicationId), install the application with guild.InstallApplication(),
  or call WithUserInstall() on the request. » ;
- group DM : « The channel {id} is a group DM: only an application the user installed receives interactions
  there. Call WithUserInstall() on the request. » ;
- DM entre deux utilisateurs : « The channel {id} is a DM between two users, without the bot: only an application the
  user installed receives interactions there. Call WithUserInstall() on the request. ».

`IsMessageable` est contrôlé dans toute guilde ; l'invocateur est membre de la guilde, ou participant du salon
privé, bot présent ou non. Le lieu dit les installations **possibles** ; la commande réduit les clés écrites.

### Clés écrites d'une commande

`WrittenOwners(place.Owners, command)` (`State/FakeDiscordState.CommandInvocations.cs`) donne
`InteractionSnapshot.Owners` : globale résolue ⇒ installations du lieu ∩ `IntegrationTypes` ; commande de
guilde ⇒ `GuildInstall` seul, même avec `WithUserInstall()` (UR-125) ; *ad hoc* ⇒ le lieu tel quel. Jamais
vide : `ResolveInvokedCommandUnderLock` a refusé la commande (contrôle 1 bis).

Avec NetCord.Services, une commande s'ouvre à l'installation utilisateur par
`[SlashCommand(…, IntegrationTypes = [ApplicationIntegrationType.UserInstall], Contexts = […])]`, ou
`ApplicationCommandServiceConfiguration.DefaultIntegrationTypes`.

### Composants et modals

Un composant et un modal affiché **héritent** leurs clés, puis les **réduisent** à ce qui vaut encore à la
création de la nouvelle interaction. Les deux passent par la même fonction, `InheritedOwnersUnderLock(inherited,
guild)` (`State/FakeDiscordState.ComponentInteractions.cs`), dans cet ordre :

1. clés héritées : pour un composant, `message.Interaction?.Metadata.Owners` (valeur figée à la création du
   message, M2-15), sinon, pour un message sans champ d'interaction (route de salon, seed), `GuildInstall` = la
   guilde du salon si l'application y est installée à l'instant du clic, ou `0` dans le DM du bot, et rien dans un
   group DM ; pour un modal affiché, `Owners` de l'interaction d'origine (`OpenedInteractionId`) ;
2. réduction : dans un salon de guilde où l'application **n'est pas installée à cet instant**, `GuildInstall` devient
   `null` (`guild.RemoveMember(discord.ApplicationId)` est public et met fin à l'installation, même quand elle avait
   précédé le bot). La clé `"0"` du DM du bot et `UserInstall` ne sont jamais retirés ; aucune clé n'est ajoutée : un
   bot arrivé ou un `guild.InstallApplication()` postérieur rend `"0"` aux messages qui l'avaient, jamais à ceux qui
   ne l'avaient pas ;
3. refus local, avant le contrôle de l'invocateur, s'il ne reste **aucune** clé :

   | Requête | Lieu | Message |
   | --- | --- | --- |
   | composant | guilde, application non installée | « The message {id} is in the guild {guild}, where the application is not installed, and no user installation authorized it: Discord would not deliver this interaction. » |
   | composant | group DM | « The message {id} is in a group DM, and no user installation authorized it: Discord would not deliver this interaction. » |
   | modal affiché | guilde, application non installée | « The modal was displayed in the guild {guild}, where the application is no longer installed, and no user installation authorized the interaction that opened it: Discord would not deliver this submission. » |

`Context` vient du salon dans les deux cas (0, 1 ou 2), pas de l'interaction d'origine. `Owners` de la nouvelle
interaction sont les clés réduites. Invariant, pour toute interaction : aucune `InteractionSnapshot` n'a
`GuildInstall` = une guilde où l'application n'était pas installée à sa création. Il ne dit rien de l'adhésion du bot,
que « Permissions » teste (`TryGetValue`) au lieu de la supposer. Les clés du **message** et de l'interaction
d'origine ne sont pas réécrites (`interaction_metadata` reste figé).

`interaction_metadata.authorizing_integration_owners` d'un message (et de son
`triggering_interaction_metadata`) porte les clés écrites de l'interaction qui l'a créé
(`InteractionMetadataValue.Owners`) : `MessageWire.ToMetadata` les écrit par `InteractionWire.ToOwners`, comme le
payload, sur tous les chemins qui montrent le message (callback, routes à jeton, routes de salon, dispatchs).

- `CreateComponentInteraction` : celui qui clique reste contrôlé par `ResolveInvokerUnderLock` et, pour un
  éphémère, par `EphemeralRecipientUnderLock` ; il n'a pas à être celui qui autorise.
- `CreateModalSubmitInteraction` : modal affiché ⇒ ci-dessus ; modal du test ⇒ le lieu tel quel
  (`ResolveInteractionChannelUnderLock`), avec `CreateModalSubmitInput.UserInstall`.

### Voies et harnais

- **Voie Gateway** : le fait `InteractionCreated` de voie `Gateway` devient `INTERACTION_CREATE` même si le bot n'est
  pas membre de la guilde (le filtre d'adhésion de [`gateway.md`](gateway.md) ne s'y applique pas) ; shard de
  `guild_id` s'il est présent, sinon 0. Voie HTTP : rien de propre.
- **Messages d'une guilde sans le bot**, application installée ou non : rien de propre dans `Gateway/`. Un
  message public y est un fait de guilde, que le filtre d'adhésion écarte ; un éphémère est traduit sans guilde
  (amendement 07B, § 2) et passe donc au bot sous `DIRECT_MESSAGES`, comme tout éphémère
  ([`gateway.md`](gateway.md), « Messages »).
- Harnais Services : `bot.ExecuteAsync(request)` reçoit la requête avec son drapeau
  ([`services.md`](services.md)) ; dans une guilde sans le bot, application installée ou non, `Context.Guild` vaut
  `null`.

### Éphémère forcé

M2-13E, M2-11C. Dans une guilde où l'application **n'est pas installée**, une réponse publique demande à l'invocateur
`USE_EXTERNAL_APPS` (`permissions.mdx` : « When disabled […] the responses will be ephemeral. This only applies to apps not
also installed to the server »), `SEND_MESSAGES` (`application.mdx`, « User Context ») et `USE_APPLICATION_COMMANDS` (centre
d'aide de Discord seul, « Moderating Apps on Discord » : hypothèse). S'il en manque une, **tout message créé** en réponse est
éphémère, quels que soient ses `flags`. Une commande `USER` sans `SEND_MESSAGES` n'arrive pas jusque-là : elle est refusée
(« Permissions qu'exige toute commande »).

- `ForcesEphemeralUnderLock(channel, guild, member)` (`State/FakeDiscordState.Interactions.cs`) juge une fois, dans le
  commit de toute interaction, sur `EffectivePermissionsUnderLock`, et fige le résultat dans
  `InteractionSnapshot.ForcesEphemeral`. « Installée » est `GuildInstallationUnderLock`, pas les clés écrites : une commande
  `integration_types: [1]` dans une guilde de l'application n'est pas concernée. Un salon privé non plus.
- `ResponseFlags(interaction, flags)` est la **seule** lecture des `flags` d'un message créé : callbacks 4 et 5
  (`CreateResponseUnderLock`), followup (`CreateInteractionFollowup`). Le message a donc le drapeau 64, est rangé hors du
  salon et dispatché comme tout éphémère ; `Callback.IsEphemeral` vaut `true`. Un callback 7 ou une édition ne crée rien
  et ne change pas l'état éphémère du message.
- `@everyone` a les trois bits par défaut (`DefaultEveryonePermissions`) : un test les retire par
  `guild.SetRolePermissions(guild.Id, …)`, ou dans un seul salon par `SetPermissionOverwrite`. Le propriétaire et les
  administrateurs ne sont jamais concernés.

Tests : `Interactions/ForcedEphemeralTests` (voies directe, inline, Gateway et harnais Services) et
`Interactions/ChannelOverwriteInvocationTests` (overwrites du salon, voies directe et Gateway).

### Hypothèses de l'installation par l'utilisateur

Sauf mention contraire, à confirmer (UR-125) pour le payload, les clés et les permissions ; UR-126 pour `40094` ; UR-127 pour ce que le
bot voit hors de ses guildes.

| Point | Statut |
| --- | --- |
| clés et `context` par lieu ; `"1"` = l'utilisateur qui autorise ; `"0": "0"` en DM du bot | documenté (`receiving-and-responding.mdx`, « Authorizing Integration Owners Object ») |
| `app_permissions` d'un group DM (180224) | documenté (note *** de l'« Interaction Structure ») |
| `app_permissions` à la racine, en guilde, clé `"1"` seule : invocateur `& ResponsePermissions` | hypothèse (`application.mdx`, « User Context » : « forced to respect the user's permissions ») |
| payload d'une guilde sans le bot : `guild`, `member` complets | hypothèse |
| `channel` partiel d'un group DM | hypothèse |
| commande de guilde : clé `"0"` seule, même avec `WithUserInstall()` | hypothèse |
| composant : clés du message, quel que soit celui qui clique | docs (tutoriel `developing-a-user-installable-app.mdx`, « Using metadata for message component interactions ») pour `"1"` ; clé `"0"` héritée : hypothèse |
| composant, modal affiché : clé `"0"` retirée quand l'application n'est plus installée dans la guilde, refus s'il ne reste rien ; jamais ajoutée si elle l'a été depuis | retrait : règle des docs (« Authorizing Integration Owners Object » : la clé n'est présente que si l'application est autorisée pour ce contexte d'installation) ; non-ajout : hypothèse |
| composant à clé `"1"` seule : `app_permissions` dérive de celui qui **clique**, pas de celui qui autorise | hypothèse |
| `app_permissions` du DM du bot à clé `"1"` seule (442368) | documenté par l'exemple du tutoriel |
| `40094` : statut 400, followup supprimé compté, premier followup d'un `defer` non compté, place dans l'ordre | code documenté ; le reste : hypothèses |
| `INTERACTION_CREATE` livré hors des guildes du bot, shard | hypothèse (UR-127) |
| message public d'une guilde sans le bot : aucun dispatch (amendement 04B, § 3) | hypothèse |
| éphémère : `MESSAGE_CREATE` au bot sans guilde, dans tous les lieux | documenté là où le bot est présent (DM, group DM, guilde du bot : amendement 07B, § 2) ; dans une guilde sans le bot : hypothèse tirée de `gateway-events.mdx`, « Messages » (« sent directly to the user and the bot who sent the message rather than through the guild channel ») |
| réponse publique refusée faute de `SEND_MESSAGES` : rendue éphémère, pas refusée par une erreur | la réponse ne peut pas être publique : documenté (`application.mdx`, « User Context ») ; éphémère plutôt qu'erreur : hypothèse, à confirmer (UR-199), sauf pour une commande `USER`, refusée (« Permissions qu'exige toute commande ») |
| éphémère forcé jugé sur celui qui déclenche **cette** interaction (clic, modal soumis), une fois, à sa création | hypothèse (comme `app_permissions`), à confirmer (UR-199) |
| éphémère forcé pour un membre en timeout | hypothèse (il ne garde que `VIEW_CHANNEL` et `READ_MESSAGE_HISTORY`, `permissions.mdx`), à confirmer (UR-199) |

### Tests

- `Interactions/UserInstallInteractionTests` : chaque lieu du tableau (payload brut et `Interaction` de NetCord),
  les autres requêtes, les refus et leurs messages, clic d'un tiers, modal affiché puis soumis, départ du bot
  entre les deux gestes (composant et modal), éphémère d'un group DM que le bot quitte, clés gardées avec
  le message et relues par le client NetCord (routes à jeton, `GET` du salon, `MESSAGE_CREATE`) ; salons partiels
  sans le bot (option, menu et champ de salons) et avec lui à clé `"1"` seule. Dans ses
  guildes, `@everyone` n'a que cinq bits (`guild.SetRolePermissions(guild.Id, …)`, dont `USE_APPLICATION_COMMANDS` et
  `USE_EXTERNAL_APPS`, sans lesquels les commandes d'alice seraient refusées ou leurs réponses éphémères) et bob est propriétaire : par
  défaut `@everyone` a déjà les quatre bits de `ResponsePermissions`, et rien ne distinguerait celui qui autorise de
  celui qui clique.
- `Interactions/CommandRegistryValidationTests` : `integration_types` par lieu, clés réduites, contexte 2,
  commande de guilde après le départ du bot.
- `Rest/Interactions/UserInstallWebhookRouteTests` : `40094`, followup supprimé, premier après un `defer`, aucune
  limite avec la clé `"0"`, `50001` par le salon et 200 par `@original`.
- `Interactions/UserInstallDispatchTests` : ce qu'un `GatewayClient` reçoit d'une guilde sans le bot.
- `Services/HarnessGuildTests` : une commande `IntegrationTypes = [UserInstall]` par le harnais.

## Application installée sans utilisateur bot

Décision : [amendement 04L de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04l--application-installée-dans-une-guilde-sans-utilisateur-bot)
(statut « Accepté », forme de l'API validée : UR-134 ; hypothèses : UR-135). Modèle, seed `guild.InstallApplication()` et routes
de commandes de guilde : [`state.md`](state.md), « Application installée sans utilisateur bot ». Deux règles pour une
interaction :

1. la clé `"0"` d'une guilde suit **l'installation** (`GuildAccess.IsApplicationInstalled`, lue par
   `GuildInstallationUnderLock` et `InheritedOwnersUnderLock`) ; l'adhésion du bot ne décide que de ses permissions et
   de `Interaction.Guild`. Lieu, refus et invariant : « Lieu de l'interaction » et « Composants et modals » ;
2. sans utilisateur bot, `app_permissions` à la racine vient de `@everyone` (« Permissions »), et un salon partiel n'en
   porte pas (« Salons partiels »).

### Commandes et clés écrites

Dans une guilde installée sans le bot :

- les commandes de la guilde sont visibles et priment sur les globales de même type et nom ; une commande de guilde
  ne porte que la clé `"0"`, même avec `WithUserInstall()` ;
- une globale `integration_types: [0]` y est utilisable sans `WithUserInstall()` ; une globale `[1]` exige
  `WithUserInstall()` (sinon refus « cannot be used without a user installation… ») ; une globale `[0, 1]` avec
  `WithUserInstall()` écrit `{"0": guilde, "1": invocateur}` ;
- sans aucune commande visible, la commande est *ad hoc* et porte le lieu tel quel ;
- composant d'un message : clés du message, réduites comme partout (« Composants et modals »).

### Followups, messages, voies

- **Followups** : la limite de cinq se juge sur `Owners.GuildInstall is null`, donc ne s'applique pas dans une guilde
  installée sans le bot, clé `"1"` écrite ou non.
- **Messages** : la réponse et les followups publics sont des messages ordinaires du salon, auteur le bot, comme dans
  une guilde sans le bot. Le bot les lit par les routes à jeton (`@original`, `…/messages/{message_id}`), pas par les
  routes de salon (403 `50001`). Leur `interaction_metadata.authorizing_integration_owners` porte les clés écrites
  (`{"0": guilde}`, avec `"1"` le cas échéant).
- **Voie Gateway** : rien de propre dans `Gateway/`. `EnsureInteractionReceiver` et `INTERACTION_CREATE` ignorent
  l'adhésion (shard de `guild_id`) ; le fait `ApplicationInstalled` n'a pas de dispatch ; la guilde n'est ni dans
  `READY.guilds` ni l'objet d'un `GUILD_CREATE` ; un message public y reste écarté par le filtre d'adhésion, un
  éphémère est dispatché sans guilde.
- **`Interaction.Guild`** : `null` dans les deux transports, puisque `ProjectInteractionGuild` rend `null` sans
  l'adhésion du bot et que le cache d'un vrai client n'a pas reçu de `GUILD_CREATE`.
- **Harnais Services** : rien de propre. `RegisterCommandsInGuild(guildId)` y réussit, et `Context.Guild` est nul.

### Tests

Fixture d'`InstalledApplicationInteractionTests` : une guilde créée **avec** le bot, un rôle destiné au bot
(`MANAGE_MESSAGES`, par `SeededRoleOptions`), `@everyone` réduit par `guild.SetRolePermissions` à trois bits dont un
seul de `ResponsePermissions` (comme dans les deux guildes d'`UserInstallInteractionTests`), puis
`guild.RemoveMember(discord.ApplicationId)` et **ensuite** `guild.InstallApplication()` : dans l'autre ordre le départ
du bot défait l'installation. Bob propriétaire, alice membre sans rôle. Tout ce décor vient du seed : rien au journal
REST.

- `Interactions/InstalledApplicationInteractionTests` (payload brut par `Materialize` et `Interaction` de NetCord) :
  `{"0": guilde}` et `context` 0 sans `WithUserInstall()`, `{"0", "1"}` avec ; `guild_id`, `guild`, `member` écrits ;
  `app_permissions` racine = `@everyone & ResponsePermissions` pour alice **et** pour bob (propriétaire :
  `member.permissions` complet, `app_permissions` inchangé), avec et sans la clé `"1"` ; `@everyone` administrateur ⇒
  `"442368"` ; option `CHANNEL` : le salon de `resolved` et le `channel` racine portent `permissions` (invocateur) et
  **n'ont pas** `app_permissions` ; les quatre autres requêtes (utilisateur, message, autocomplétion, modal du test) ;
  bouton cliqué par un tiers et modal affiché puis soumis dans la guilde ; le bot arrive (`app_permissions` = les
  siennes) puis repart (requête refusée, bouton d'un message `{"0"}` refusé, bouton d'un message `{"0", "1"}` réduit à
  `{"1"}`), puis `InstallApplication()` (de nouveau `{"0", "1"}`, mais `{"1"}` pour un message créé entre les deux) ;
  les quatre textes de refus ; `Interaction.Guild` nul dans les deux transports de la voie directe.
- `Interactions/UserInstallInteractionTests` : salons partiels (`resolved` et `channel` racine) sans `app_permissions`
  dans la guilde sans le bot, par une option, un menu et un champ de salons ; dans la guilde du bot, commande globale
  `integration_types: [1]` : racine = invocateur réduit, salons partiels = permissions du bot (un rôle propre au bot
  les distingue).
- `Interactions/CommandRegistryValidationTests` : commande de guilde visible et prioritaire, clé `"0"` seule avec
  `WithUserInstall()` ; globales `[0]`, `[1]`, `[0, 1]` ; guilde que le bot a quittée : commande de guilde ni visible
  ni résolue.
- `Rest/Interactions/UserInstallWebhookRouteTests` : six followups acceptés (avec et sans la clé `"1"`) ; réponse
  publique ⇒ `50001` par `GET /channels/{channel_id}/messages/{message_id}`, 200 par `@original`, avec
  `interaction_metadata.authorizing_integration_owners` = `{"0": guilde}`.
- `Interactions/UserInstallDispatchTests` (un vrai `GatewayClient`) : `DispatchAsync` d'une commande de guilde ⇒
  `INTERACTION_CREATE` reçu, `Interaction.Guild` nul, aucun `GUILD_CREATE`, réponse publique non dispatchée, éphémère
  dispatché sans `guild_id`.
- `Interactions/InteractionGuildTests` : `ProjectInteractionGuild` ⇒ `null` pour une guilde installée sans le bot.
- `Services/HarnessGuildTests` et `Services/ServicesRegistrationTests` : une commande de guilde enregistrée par le
  harnais puis exécutée dans une guilde installée sans le bot (`Context.Guild` nul) ; `RegisterCommandsInGuild` d'une
  guilde non installée ⇒ `RestException` `50001` propagée.

### Hypothèses

Toutes les lignes à confirmer relèvent d'UR-135 (guilde où l'application est autorisée avec `applications.commands`
seul) ; la forme de l'API, d'UR-134.

| Point | Statut |
| --- | --- |
| clé `"0"` = la guilde dès que l'application y est autorisée, sans utilisateur bot | documenté (`receiving-and-responding.mdx`, « Authorizing Integration Owners Object » ; `application-commands.mdx`, « Authorizing Your Application ») |
| `app_permissions` racine = `@everyone & ResponsePermissions` sans utilisateur bot | documenté (`change-log.mdx`, 2022-06-29, « Calculated Permissions in Interaction Payloads ») |
| la même valeur quand la clé `"1"` est aussi écrite ; `ADMINISTRATOR` sur `@everyone` ⇒ les quatre bits | hypothèse (UR-135) |
| salon de `resolved` : `app_permissions` omis quand l'utilisateur bot n'est pas membre de la guilde, `permissions` gardé | documenté (`change-log.mdx`, 2026-07-16, « Resolved Channel `app_permissions` in Interactions ») |
| salon de `resolved` : `app_permissions` = permissions de l'utilisateur bot, non la valeur racine | documenté (`resources/channel.mdx`, « Channel Structure », `app_permissions?` ; `change-log.mdx`, 2026-07-16 : « containing the bot's permissions in that channel ») ; le cas où les deux diffèrent (bot membre, clé `"1"` seule) : lecture littérale, hypothèse (UR-135) |
| `channel` racine : `permissions` et `app_permissions` écrits, et `app_permissions` omis sans le bot comme dans `resolved` | hypothèse (UR-135) : `channel.mdx` réserve les deux champs à `resolved` |
| aucune limite de followups avec la clé `"0"` | documenté (`receiving-and-responding.mdx`, « Create Followup Message ») |
| `INTERACTION_CREATE` livré par la Gateway dans une guilde installée sans le bot ; réponse publique ni dispatchée ni lisible par le salon ; éphémère dispatché sans guilde | hypothèse (celle d'UR-127, étendue ; UR-135) |
| ni `READY.guilds` ni `GUILD_CREATE` pour cette guilde | documenté (`gateway-events.mdx` : « Guilds the user is in », « current user joins a new Guild ») |
| aucun `APPLICATION_COMMAND_PERMISSIONS_UPDATE` dans une guilde installée sans le bot : le fait est un fait de guilde, écarté par le filtre d'adhésion | hypothèse (UR-135) : `gateway-events.mdx` ne dit pas qui reçoit l'event. Test : `Facade/SeedCommandPermissionsTests` ([`state.md`](state.md)) |
| clé `"0"` retirée d'un composant et d'un modal au départ du bot, même si l'installation l'avait précédé | hypothèse (UR-135 ; fin de l'installation : [`state.md`](state.md)) |
| composant d'un message sans champ d'interaction dans une guilde installée sans le bot : clé `"0"` | hypothèse (UR-135) |

## Salon privé sans le bot

Décision : [amendement 14B de l'ADR 0014](../adr/0014-private-channels-dm-and-group-dm.md#amendement-14b--salon-privé-sans-le-bot)
(statut « Accepté » ; forme de l'API validée : UR-138 ; hypothèses : UR-139). Deux salons : le DM entre deux utilisateurs
(`Seed.DMChannelBetween`) et le group DM sans le bot (`Seed.GroupDMChannel(…, withBot: false)`). Seed, modèle
(`BotAbsent`), refus 403 `50001` des routes de salon et faits écartés de la Gateway : [`state.md`](state.md), « Salon
privé sans le bot ».

Une seule règle pour une interaction : **« DM du bot » se lit `IsBotDm(channel)`**
(`State/FakeDiscordState.PrivateChannels.cs`), jamais `Kind == Dm` ni « sans guilde et pas un group DM ». Trois
fonctions en dépendent : `GuildInstallationUnderLock` (clé `"0"`), `InteractionContextOf` (`context` 1 ou 2) et
`InvocationPermissionsUnderLock`. Le reste suit, sans API propre : `WithUserInstall()` et les fabriques de requêtes
suffisent.

### Lieu, commandes, cibles, permissions

- **Lieu** : `context` 2 et `{"1": invocateur}`, `WithUserInstall()` obligatoire ; tableau et messages de refus dans
  « Lieu de l'interaction ». L'invocateur est dans `RecipientIds`, qui liste tous les participants d'un salon sans le
  bot ; un autre utilisateur est refusé (« is not a participant of the DM channel »), le bot aussi.
- **Commandes visibles** : aucune commande de guilde (`CommandGuildOf` rend `null`) ; une globale est utilisable si
  `contexts` contient 2 et `integration_types` contient 1 ; sans commande visible, *ad hoc*. Messages : « Validation
  contre le registre », où `PrivatePlaceLabel(channel)` (`State/FakeDiscordState.CommandInvocations.cs`) nomme le salon.
- **Cibles** : commande utilisateur, tout utilisateur du fake ; commande de message, un message du salon, celui d'un
  participant (seedé par `dm.Message`) ou une réponse du bot, le lieu étant résolu sur le salon du message ; option,
  menu ou champ de salon, ce salon lui-même, sans `recipients` dans `resolved`.
- **Permissions** : 180224 (`app_permissions` racine), comme dans un group DM du bot, et non les 442368 du DM du bot.

### Payload, composants, followups

- **Payload** : `recipients` du `channel` racine liste tous les participants, invocateur compris
  (`InteractionCreation.ChannelRecipients`) ; un group DM y ajoute `owner_id` = le premier destinataire et
  `managed: false`, `application_id` étant omis (nul). Ni `guild_id`, ni `member` ; `user` à la racine.
  `Interaction.Channel` de NetCord est un `DMChannel` ou un `GroupDMChannel`, `Interaction.Context` vaut
  `InteractionContextType.DMChannel`.
- **Composants et modals** : rien de propre dans `InheritedOwnersUnderLock` (seule la clé d'une guilde se retire). Un
  message du bot dans un salon sans lui naît toujours d'une interaction à clé `"1"` : les refus « no user
  installation authorized it » sont hors d'atteinte ici. Tout participant clique un message
  public ; un éphémère reste à son destinataire. `ModalSubmit(opened)` reprend `{"1": invocateur}`.
- **Followups** : la limite de cinq s'applique d'elle-même (`Owners.GuildInstall is null`).
- **Messages de l'interaction** : auteur le bot, rangés dans le salon (ou parmi les éphémères). Le bot les atteint par
  les routes à jeton, pas par les routes de salon (403 `50001`). Un participant peut y réagir par le seed
  (`dm.Reaction`).

### Voies et harnais

- **Voie directe** : rien de propre. **Voie Gateway** : `INTERACTION_CREATE` arrive sur le shard 0 (pas de guilde) ;
  la réponse publique et ce qu'un participant fait ensuite dans le salon ne sont pas dispatchés (l'état ne met pas ces
  faits en file) ; un éphémère l'est, sous `DIRECT_MESSAGES`. Rien de propre dans `Gateway/`.
- **`Interaction.Guild`** : `null` dans les deux transports.
- **Harnais Services** : rien de propre ; une commande `IntegrationTypes = [UserInstall]`,
  `Contexts = [InteractionContextType.DMChannel]` s'y exécute par `bot.ExecuteAsync(request.WithUserInstall())`.

### Tests

Chacun pour le DM entre deux utilisateurs **et** le group DM sans le bot, sauf mention.

- `Interactions/PrivateChannelWithoutBotInteractionTests` (payload brut par `Materialize` et `Interaction` de NetCord) :
  `context`, clé `"1"` seule, `user` sans `member` ni `guild_id`, `app_permissions` ; `channel` de chaque type ; DM et
  group DM du bot inchangés ; refus sans `WithUserInstall()` (trois requêtes, texte exact), invocateur hors du salon,
  bot ; commandes utilisateur et de message, autocomplétion, modal du test ; bouton et menu de salons utilisés par
  l'autre participant ; callback 7 ; modal affiché puis soumis ; éphémère réservé à son destinataire ; transport `Http`.
- `Interactions/CommandRegistryValidationTests` : globale sans le contexte 2, globale `integration_types: [0]`, globale
  `[0, 1]` ouverte au contexte 2.
- `Rest/Interactions/UserInstallWebhookRouteTests` : réponse et followup lus, édités et supprimés par le jeton, 403
  `50001` par le salon, `interaction_metadata.authorizing_integration_owners` ; sixième followup ⇒ `40094`.
- `Interactions/UserInstallDispatchTests` (un vrai `GatewayClient`) : `DispatchAsync` d'une commande et d'un clic ⇒
  `INTERACTION_CREATE` reçu ; réponse publique et réaction d'un participant non dispatchées ; éphémère dispatché sans
  `guild_id`.
- `Services/HarnessGuildTests` : une commande `Contexts = [DMChannel]` par le harnais, dans un `DMChannelBetween`,
  refusée dans le DM du bot.

### Hypothèses

| Point | Statut |
| --- | --- |
| `context` 2 et clé `"1"` seule dans un DM entre utilisateurs et un group DM sans le bot | documenté (`receiving-and-responding.mdx`, « Interaction Context Types », « Authorizing Integration Owners Object ») |
| `app_permissions` = 180224 dans un DM entre utilisateurs | documenté (note *** de l'« Interaction Structure » : « (G)DMs with other users ») |
| `channel.recipients` liste tous les participants, invocateur compris | hypothèse (UR-139) ; l'autre lecture : sans l'invocateur |
| group DM sans le bot : `owner_id` écrit, `application_id` omis, `managed: false` écrit | hypothèse (UR-139 ; champs du group DM dans le `channel` racine : UR-125) |
| composant cliqué par un participant qui n'a pas installé l'application : clés du message | docs (tutoriel `developing-a-user-installable-app.mdx`) ; même statut qu'en guilde (UR-125) |
| `INTERACTION_CREATE` par la Gateway, réponse publique non dispatchée, éphémère dispatché | hypothèse (celle d'UR-127, étendue ; UR-139) |
| réponse publique illisible par les routes de salon (403 `50001`) | hypothèse (UR-139) |

## Particularités de NetCord et pièges de test

- `InteractionCallbackResponseResource` déréférence `resource` sans garde : une réponse
  `with_response` pour un callback 1, 5, 6, 8 ou 9 (sans `resource` selon la spec) ferait lever
  NetCord ; le fake ne met `resource` que pour 4, 7 et 12. Un 6 ou un 7 rend toujours le message du
  composant dans `InteractionCallbackOutcome.Message` (`resource.message` est requis pour un 7).
- `response_message_loading` se lit dans les drapeaux du message stocké (`LOADING`, 128), jamais
  dans le type de callback.
- Les messages d'une commande sont de type `MessageType.ApplicationCommand` (20), ceux d'un menu
  contextuel `MessageType.ContextMenuCommand` (23). `MessageFlags` n'a pas de `None` : utiliser
  `default`.
- L'épinglage d'un message de type 20 est refusé `50021` (UR-017) : pour réveiller une attente
  dans un test, passer par une réaction.
- Côté propriétés NetCord, un menu est un composant de **premier niveau** (`IMessageComponentProperties`) :
  NetCord l'enveloppe lui-même dans une rangée ; un bouton passe par `ActionRowProperties`. NetCord
  écrit un champ `ComponentType` parasite sur ses menus d'entités, retiré par la normalisation.
- `UserMenuInteractionData.SelectedValues` (et les autres menus d'entités) **masque** la liste d'ID de
  la base : c'est la liste typée (`User`, `GuildInteractionUser` en guilde, `Role`, `Mentionable`,
  `Channel`). `MessageComponentInteractionData.Id` est l'`id` entier du composant (0 si absent).
- `ModalInteractionData` ne lit au premier niveau que `TextDisplay` et `Label` : une rangée héritée
  devient un composant inconnu pour NetCord (le JSON reste fidèle).

## Tests

`tests/Enx.NetCord.Testing.Tests/Interactions/` : `SlashCommandExecutionTests`,
`SlashCommandOptionTests`, `SlashCommandValidationTests`, `CommandRegistryValidationTests` (M2-11 : noms
visibles, `contexts`/`dm_permission`, *ad hoc*, `data.guild_id`, chemins, chaque contrôle d'option,
autocomplétion, rien de publié sur refus), `UserCommandTests`, `MessageCommandTests`,
`AutocompleteTests` (callback 8 par REST et inline, 26 choix ⇒ `50035`, 4/5/9 refusés `50035`,
`40060`), `ComponentInteractionTests` (bouton, cinq menus, forme du payload, contrôles locaux),
`ComponentCallbackTests` (6, 7, `with_response` sur 7 et 12, `50006`, `40060`, inline, modal ouvert
par un bouton ou une commande), `InteractionDefaultMentionsTests` (« Mentions » : chaque écriture du tableau,
`allowed_mentions` explicite, dispatchs), `ComponentsV2MentionsInteractionTests` (mentions lues dans les Text
Display : 4, 5 complété, 7, followup, dispatchs), `ModalSubmitTests` (deux requêtes, tous les genres de champ, contrôles, `file_types` compris),
`InteractionGuildTests` (`Interaction.Guild` : contenu, lecture à l'exécution, égalité avec le cache d'un
`GatewayClient` prêt, bot puis tiers en vocal, présences, chaque famille, transport `Http` et DM `null`, méthodes qui atteignent le fake),
`InteractionPayloadTests`,
`InteractionCallbackTests`, `InteractionCallbackStateTests`, `InteractionResultApiTests`,
`RejectedCallbacksTests` (dont les réveils de `WaitForAsync`), `WaitForAsyncWakeTests` (M2-18 : condition
qui bloque jusqu'au retour de l'appel du bot — réponse acceptée par REST, refusée par REST, acceptée par
l'entrée inline — évaluée seulement après ce retour ; réveil par une réponse initiale acceptée plus tard,
4, 5 et 9, transports `Gateway` et `Http`), `InteractionDispatchAsyncTests` (M3-08, avec un vrai
`GatewayClient` prêt : chaque famille reçue et comparée au payload direct, chaque famille refusée sans rien créer
quand seul un autre shard est prêt — IDs comptés par un `ISnowflakeGenerator` et numéro du dernier fait —, puis les
conséquences listées dans « Voie Gateway » et la relance d'« Exceptions des handlers » ; le dispatch lui-même est testé par
`Gateway/InteractionDispatchTests`, l'attribution d'une exception par `Gateway/InteractionHandlerFaultTests`),
`ThreadInteractionTests` (fil archivé : chaque famille refusée, désarchivage par les trois voies, éphémères, `50083`,
générateur qui échoue), `EditAllocationTests` (générateur qui échoue à chaque ID d'une édition, sur les six chemins qui
éditent un message : rien d'écrit, rien de publié), `ThreadChannelPayloadTests` et `ThreadCommandVisibilityTests` (« Dans un fil »), et `Http/`
(voie HTTP, retenue : [`hosting.md`](hosting.md), « Voie HTTP »). Gardes :
`Architecture/AsynchronousContinuationsTests` (tout `TaskCompletionSource` de `src/` est créé avec
`RunContinuationsAsynchronously` ; voir « Attentes »),
`Architecture/RefusalObservationTests` (aucun handler de `Rest/` ne lit la liste des refus),
`Architecture/RestIsolationTests` (`AllowedUnguardedMembers` : membres de l'état permis à `Rest/`
sans `StateCaller` ; côté interactions, `RespondToInteraction`, `RecordInteractionCallbackRefusal`
et les opérations des routes à jeton). Routes : `tests/…/Rest/Interactions/` (dont `InteractionCallbackRouteTests`, qui fige
aussi les listes à une valeur de `type` par la route — « (8,) » pour une autocomplétion, « (1,) » pour un ping reçu de
`PingAsync` —, et `InteractionWebhookRouteTests`, par les alias
NetCord de `Interaction` et par un jeton brut ; expiration par `FakeTimeProvider.Advance`
de 15 min − 1 ms puis + 1 ms), `InteractionUploadLimitTests` (`40005` : fichier à la limite accepté, un
octet de trop ou corps de plus de 25 Mio refusés sur le callback, l'entrée inline, le followup et les deux
éditions ; `40005` avant le `50035` du corps, le `10062` d'un mauvais jeton et le `50027` d'un jeton jamais
émis) et `InteractionAttachmentUrlRewriteTests` (`attachment://` réécrit sur les callbacks 4 et 7, le
followup, la complétion d'un 5, les deux éditions, pièce conservée comprise ; nom inconnu laissé tel quel),
`ComponentsUnknownToNetCordTests` (24, 25, 26 à chaque position : callback 4, followup, `@original` ; un test échoue quand
`ComponentType` de NetCord gagne 24, 25, 26 ou 28) et `ModalComponentTypesTests` (types d'un modal au callback 9, 28 compris,
modal valide ensuite affiché et soumis), `ModalComponentValidationTests` (chaque refus de structure par la route, en voie directe
et par dispatch : erreur exacte, aucun fait, réponse suivante acceptée ; fautes écrites avec les types de NetCord, entrée inline
comprise ; cas acceptés faute de source ; modal de tous les composants de NetCord, défauts et propriétés remplies, affiché puis
soumis ; un test échoue quand NetCord gagne un composant de modal ou de `Label`), `ComponentIntegerSpellingTests` (entiers
d'un composant écrits en chaîne, V2 imbriqués compris : relus en entiers par `GET` et par NetCord, `id` gardé et sauté par les
`id` générés, bornes d'un modal appliquées à la soumission) et `ComponentBooleanSpellingTests` (booléens dans les autres écritures :
réponse d'interaction, `POST`, `PATCH` et `GET` d'un message lus par NetCord, clic refusé, composants V2, soumission d'un modal ;
`null` de `min_values`, `max_values`, `disabled` et `default`) et `ComponentNullFieldTests` (chaque autre champ envoyé `null`
rendu absent par `POST`, `PATCH`, `GET` et une réponse d'interaction ; `null` gardé là où le schéma l'admet ; `min_values`
au-dessus de 1 avec `max_values` `null` refusé pour les cinq menus).
Conformité : `tests/…/Conformance/Rest/`
(`InteractionCallbackConformanceTests`, `InteractionWebhookConformanceTests`, dont les composants
normalisés de `resource.message`, d'un followup et de son édition), en transport `Gateway`.
