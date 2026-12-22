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
> (M2-13G). Le reste est marqué « à implémenter (ID) » (voir « À implémenter »).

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
   l'utilisateur », « Lieu de l'interaction ») ; en guilde, le salon accepte des messages
   (`CheckMessageable`, `ChannelTraits.IsMessageable`) ;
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
existe (`_messages` ou `_ephemeralMessages`) ; son auteur est le bot (seuls les messages de
l'application portent ses composants) ; un éphémère n'est cliqué que par son destinataire
(`EphemeralRecipientUnderLock` : l'utilisateur de l'interaction dont il est la réponse ou un followup) ;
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
avec son enfant), rangée héritée (1, avec ses enfants), `TextDisplay` (10) ; tout autre est omis. Un
champ du modal se remplit par le `ModalFieldInput` de même `custom_id`, qui doit être du même type
(sinon le message nomme les deux genres et la méthode `With…` attendue) ; un champ omis garde ce que le
modal montre. Contrôles, `required` vrai par défaut : texte (pré-rempli par `value`, `min_length` 0,
`max_length` 4 000 ; vide et requis ⇒ refus) ; menus, `FileUpload`, `CheckboxGroup` (nombre dans
`min_values` (1)..`max_values` (1, ou le nombre d'options d'un `CheckboxGroup`), vide permis si non
requis ; options pour un menu de chaînes et un `CheckboxGroup` ; défauts : options `default`,
`default_values`) ; `RadioGroup` (option offerte ; `null` seulement si non requis ; défaut : première
option `default`) ; `Checkbox` (défaut : `default`). Un `With…` qui ne nomme aucun champ du modal lève
`InvalidOperationException` listant les `custom_id` du modal. `FromFields` : chaque champ dans un `Label`,
`id` 1, 2, 3… (le label, puis son champ).

Puis, pour toutes : permissions de l'invocateur et de l'application par
`InvocationPermissionsUnderLock` → `PermissionsUnderLock` (propriétaire stocké ou `ADMINISTRATOR` ;
overwrites : M4-REST-05) ; `CommitCommandInteractionUnderLock` alloue les IDs avant toute écriture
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

`ResolveInvokedCommandUnderLock(type, nom, groupe, sous-commande, options, autocomplétion, salon, guilde, lieu)`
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
| 2 bis | aucune commande visible | *ad hoc* : `null`, seuls les contrôles structurels s'appliquent |
| 3 | chemin (slash) : commande à sous-commandes invoquée seule ; sous-commande ou groupe inconnu ; groupe nommé comme sous-commande ; sous-commande d'une commande qui n'en a pas | « The slash command '/config' has subcommands: it cannot be invoked alone. Name one of 'config show', 'config roles add'. », « … has no subcommand 'hide'. Name one of … », « 'roles' is a subcommand group of … », « … has no subcommand: invoke it as 'ping'. » |
| 4 | option que la feuille ne définit pas | « The slash command '/x' has no option 'y'. Its options are 'a' (a STRING, required), … » (« has no option, but the request gives 'y'. » sans option) |
| 5 | type de l'option différent de la définition (option tapée comprise) | « The option 'y' of the slash command '/x' is an INTEGER, but the request gives a USER: fill it with WithInteger. » |
| 6 | option requise absente (**pas** pour une autocomplétion, `application-commands.mdx` : « options that are otherwise required might not be present ») | « The slash command '/x' (roles add) requires 'role' (a ROLE, required), which the request does not give. » |
| 7 | option tapée (`focused`) dont la définition n'a pas `autocomplete: true` | « The option 'y' of … does not enable autocomplete: Discord sends no autocompletion for it. » |
| 8 | valeur hors des `choices` (chaîne : égalité ordinale ; entier et nombre : égalité numérique) | « The value "medium" of the option 'mode' of … is not one of its choices: "fast" (Fast), "slow" (Slow). » |
| 9 | `min_value`/`max_value` (entier, nombre) ; `min_length`/`max_length` (chaîne, longueur UTF-16 comme `InteractionArguments`) | « … is below its min_value 1. », « … has 6 characters, more than its max_length 5. » |
| 10 | salon hors des `channel_types` (salon existant ; un salon inconnu est signalé par la résolution des entités) | « The channel C of the option 'where' of … is of type 2 (GuildVoice), not one of its channel_types [0]. » |

Les contrôles 8 à 10 s'appliquent aux options remplies, autocomplétion comprise (hypothèse : le client
n'envoie que des saisies qui passent sa validation, `application-commands.mdx`) ; la saisie partielle de
l'option tapée n'est jugée que par son type. Une commande `USER` ou `MESSAGE` n'a que les contrôles 1 et 2.
Non contrôlés : `file_types` d'une option `ATTACHMENT` (filtre du client par extension),
`default_member_permissions` et permissions de commandes, `nsfw` (voir « À implémenter »).

### Permissions

`State/FakeDiscordState.Permissions.cs` est le seul fichier qui les calcule.
`BasePermissionsUnderLock(guild, member)` est l'OR de `@everyone` et des rôles du membre, sans
permission implicite (ce que rend `/users/@me/guilds`). `PermissionsUnderLock(guild, member)` y
ajoute le propriétaire stocké et `ADMINISTRATOR` ⇒ `AllPermissions` ; elle sert `member.permissions`,
`app_permissions` et les deux champs de permissions des salons partiels. Les overwrites de salon
(M4-REST-05) s'ajouteront dans ce fichier.

`InvocationPermissionsUnderLock(channel, guild, member, owners, botId)` rend le triplet `(User, App, ChannelApp)`
d'une interaction : invocateur, `app_permissions` à la racine, `app_permissions` d'un salon partiel. La valeur
racine suit les **clés écrites** (`InteractionSnapshot.Owners`, après réduction par la commande ou par
l'héritage) ; l'adhésion du bot ne la départage qu'avec la clé `"0"` d'une guilde :

| Clés | Invocateur (`member.permissions`, `permissions` des salons) | `app_permissions` à la racine |
| --- | --- | --- |
| `"0"` présente, en guilde, bot membre | `PermissionsUnderLock(guild, member)` | `PermissionsUnderLock(guild, bot)` |
| `"0"` présente, en guilde, bot absent, avec ou sans `"1"` | idem | `InstalledApplicationPermissionsUnderLock(guild)` |
| `"1"` seule, en guilde (application non installée, ou commande `integration_types: [1]`) | idem | celles de l'invocateur `& ResponsePermissions` (UR-125) |
| DM du bot, quelles que soient les clés | `BotDmPermissions` | `BotDmPermissions` |
| group DM, DM entre deux utilisateurs | `PrivateChannelPermissions` | `PrivateChannelPermissions` |

`InstalledApplicationPermissionsUnderLock(guild)` lit le rôle `@everyone` (`_roles[guild.Id]`), vaut
`AllPermissions` s'il porte `ADMINISTRATOR`, puis applique `& ResponsePermissions`. Le propriétaire n'y joue aucun
rôle. Avec les permissions par défaut d'une guilde (`DefaultEveryonePermissions`, qui a les quatre bits), la valeur
est `"442368"`.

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
| membre, quelles que soient les clés | invocateur | `PermissionsUnderLock(guild, bot)` |
| absent, application installée ou non | invocateur | **omis** |

Sources : `resources/channel.mdx`, « Channel Structure », `app_permissions?` (« computed permissions for the bot user in
the channel ») : la valeur est celle de l'utilisateur bot, pas celle de la racine, et les deux diffèrent pour une
commande `integration_types: [1]` dans une guilde du bot ; `change-log.mdx`, 16 juillet 2026, « Resolved Channel
`app_permissions` in Interactions » : « only present when the application's bot user is in the guild ». `channel.mdx`
réserve `permissions` et `app_permissions` à `resolved` ; le fake les écrit aussi dans le `channel` racine, avec la
même règle (hypothèse, UR-135). Un salon privé, racine ou résolu, n'a aucun des deux.

La valeur passe par `ResolvedChannel.AppPermissions` (`ulong?`) pour un salon résolu et par
`InteractionCreation.ChannelAppPermissions` pour le `channel` racine, que `CommandInteractionDraft` porte jusqu'au
commit. Elle est `required` dans les deux records : une création qui l'oublierait ne compile pas, au lieu d'omettre le
champ en silence. `InteractionCreation.AppPermissions` est la valeur racine. NetCord ne lit pas `app_permissions` d'un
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
| `guild_id`, `guild`, `guild_locale` | guilde du salon : `id`, `features: []`, `locale` = `preferred_locale` |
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

`MessageComponents.Normalize` rend les composants comme Discord les rend : `id` généré dans l'ordre du
document (parent avant enfants) quand il est absent ou `0`, sans reprendre un `id` déjà présent ;
`min_values`/`max_values` à 1 pour un menu qui ne les donne pas ; pour les types 1 à 8, seuls les champs
du schéma `*ComponentResponse` de la spec (`ResponseFields`). Ordre des `id` et champs non renvoyés : à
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
| HTTP signée | à implémenter (M5-02) | POST des mêmes octets, signés ; un corps de réponse vide se lit comme l'absence de réponse inline, quel que soit le statut |

`InteractionDelivery` (`Direct`, `Gateway`, `Http`) est porté par le fait `InteractionCreated` :
la Gateway ne traduit que ceux de sa voie. `Http` n'a pas encore d'appelant public (M5-02).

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
5. `Gateway.FlushAsync(cancellationToken)`, puis `TakeResult`.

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
- **Exception d'un handler** : NetCord l'attrape (`WebSocketClient.InvokeEventAsync`) et l'écrit dans
  `GatewayClientConfiguration.Logger` ; elle ne sort pas de `DispatchAsync`, contrairement à la voie directe.
- **Plusieurs sessions prêtes du même shard** : toutes reçoivent l'interaction ; la première réponse acceptée gagne,
  les autres reçoivent `40060` et figurent dans `RejectedCallbacks`.
- **Sans handler** : résultat sans réponse, aucune erreur (non testé).
- **Même requête réutilisée** (après un refus, une exécution ou un dispatch) : nouvelle interaction à chaque appel.
- **Session perdue entre les étapes 3 et 4** : `EnsureInteractionReceiver` rend son verrou avant le commit ;
  l'interaction existe alors sans être reçue (sauf `RESUME`) et le résultat n'a pas de réponse. Non testé (course).
- **Appel depuis un handler : non pris en charge.** Bloquer dessus (`.Result`, `.Wait()`) avant la
  première suspension du handler ne rend jamais la main, sauf annulation du jeton : NetCord exécute cette partie dans sa
  boucle de lecture et ne lit plus rien (comme `FlushAsync`, [`gateway.md`](gateway.md) ; non testé ici). L'attendre (`await`) ne bloque pas, mais suspend le handler, que le dispatch englobant n'attend plus. Le
  fake ne le refuse pas : rien dans les seams de NetCord ne dit qu'un appel vient d'un handler ; la XML doc l'interdit.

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
  sans `GUILD_PRESENCES`) ; `presences`, `threads`… vides. L'invocateur n'est donc dans `Guild.Users` que s'il
  est en vocal. `VoiceState.User` est `null` : un élément de `voice_states` n'a pas de `member` (à confirmer,
  UR-144) ; lire `Guild.Users[userId]`. Aucune projection propre aux interactions : un champ ajouté au
  `GUILD_CREATE` arrive aussi dans `Interaction.Guild`.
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
| 4, 5, 7 | message : `content` (2 000), `tts`, `flags`, `embeds` (`EmbedValidation`), `allowed_mentions` avec `parse` exclusif de ses listes, métadonnées de pièces jointes avec `title` borné (hypothèse UR-042) ; `components` jugés par `ComponentValidation.ReadMessageComponents` puis normalisés (« Composants d'un message » ; structure des composants, y compris le jugement à l'édition : voir [`rest-validation.md`](rest-validation.md), « Composants des messages ») ; `poll` accepté sans modèle |
| 4 | en plus : message vide ⇒ `50006` « Cannot send an empty message » |
| 8 | `choices` : 25 au plus, `name` 1 à 100, `value` chaîne (6 000) ou nombre, `name_localizations` |
| 9 | `custom_id` 1 à 100, `title` 1 à 45, `components` 1 à 40 |
| 1, 6, 12, 13 | ignoré |

Le lecteur ne lit pas l'état : un callback mal formé vers une interaction inconnue reçoit
`50035`, pas `10062`.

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
| 5 | `UnknownMessage` | callback 6 ou 7 : pas de message source (modal du test ou ouvert par une commande), ou message disparu | 404 `10008` (hypothèse) |
| 6 | `UnknownAttachment` | callback 7 qui veut conserver une pièce (`data.attachments[].id`) que le message n'a pas ; la première seulement (`UnknownAttachmentIndex`) | 400 `50035` sur `data.attachments.N`, `ATTACHMENT_NOT_FOUND` « Attachment data not found » (extrapolé de l'édition d'un message de salon, UR-011, 4.d) |
| 7 | `InvalidComponents` | callback 7 : premier niveau des composants, ou champs hérités, incompatibles avec le drapeau `IS_COMPONENTS_V2` du message après la mise à jour (`MessageComponents.CheckEdited`) | 400 `50035` sous `data` ([`rest-validation.md`](rest-validation.md), « Composants des messages ») |
| 8 | `EmptyMessage` | callback 7 qui touche au contenu, aux embeds, aux pièces ou aux composants et laisserait le message sans aucun d'eux (`WouldUpdateBeEmpty`) | 400 `50006` « Cannot send an empty message » |

`AllowedCallbackTypes` : commande ⇒ 4, 5, 9, 12 ; composant ⇒ 4, 5, 6, 7, 9, 12 ; soumission de
modal ⇒ 4, 5, 6, 7, 12 ; autocomplétion ⇒ 8 seul ; ping ⇒ 1. Le type 13 n'est permis nulle part.
Les raisons n'ont pas de statut dans l'état : `InteractionCallbackRefusals.ToError` en tire
l'erreur de la route, et `ToRejected` le couple lu par `InteractionResult`.

Effets d'une acceptation, en un commit :

- **4 et 5** : message du bot, type 20 (commande slash), 23 (menu contextuel) ou 0 ; `flags`
  filtrés par `CallbackMessageFlags` ; un 5 ne garde que `EPHEMERAL` et pose `LOADING` ; un
  éphémère va dans `_ephemeralMessages` (rien dans le salon, ni `last_message_id`), un autre dans
  `_messages` et l'index du salon ; fait `MessageCreated` (porteur du drapeau 64). Les pièces sont
  allouées avant les embeds, dont les URL `attachment://nom` sont réécrites par `AttachmentLinks.Rewrite`
  (voir « Réécriture `attachment://` »).
- **6 et 7** : agissent sur `SourceMessageId` (éphémère ou non), qui devient la réponse originale
  (`ResponseMessageId`, inscrit dans `_interactionMessageIds`) ; les pièces nouvelles sont allouées
  **avant** toute écriture (l'acquittement compris) ; un 7 applique contenu, pièces conservées
  (toutes connues du message : `UnknownAttachment` sinon) et ajoutées,
  **puis** les embeds envoyés, réécrits contre les pièces que le message a après la mise à jour,
  composants envoyés, `SUPPRESS_EMBEDS`, mentions, `edited_timestamp` et publie `MessageEdited` ; un 6
  ne change rien.
- **8** : `Choices` (réponse d'une autocomplétion, seul type qu'elle accepte ; `Response` reste `null`,
  une route à jeton rend `10008`). **9** : `Modal`. **1, 12** : acquittement seul ; le 12 rend un
  `activity_instance.id` déterministe `i-{interaction}-activity`. Aucun fait pour 1, 6, 8, 9, 12.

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
partagées avec les webhooks ordinaires (M4-REST-02). Anonyme admis, pas de portée, pas de
`StateCaller`. Les opérations d'état (`GetInteractionWebhookMessage`, `Edit…`, `Delete…`,
`CreateInteractionFollowup`) résolvent d'abord le jeton par `ResolveInteractionTokenUnderLock`,
dans cet ordre :

| Ordre | Refus | Condition | Réponse |
| --- | --- | --- | --- |
| 1 | `UnknownWebhook` | `webhook_id` n'est pas l'application | 404 `10015` « Unknown Webhook » (aucun webhook ordinaire avant M4-REST-02, UR-054) |
| 2 | `InvalidToken` | jeton jamais émis, ou `Δ ≥ 15 min` (`InteractionTokenLifetime`, borne exclusive) | 401 `50027` « Invalid Webhook Token » |
| 3 | `NotAcknowledged` | pas de réponse initiale | 404 `10015` |
| 4 | `UnknownChannel` | followup : salon disparu, **avant** le message en attente d'un `defer` | 404 `10003` |
| 4 | `UnknownMessage` | message qui n'est ni la réponse originale ni un followup de cette interaction, ou disparu (salon compris), ou callback sans message (8, 9, 12) | 404 `10008` (UR-043, UR-053) |
| 5 | `FollowupLimitReached` | followup d'une interaction à clé `"1"` seule (`Owners.GuildInstall` nul) qui en a déjà créé `MaxUserInstallFollowups` (5) ; après la branche qui complète un `defer`, avant toute allocation | 400 `40094` « This interaction has hit the maximum number of follow up messages » (UR-126) |
| 5 | `UnknownAttachment` | édition qui veut conserver une pièce (`attachments[].id`) que le message n'a pas ; la première seulement | 400 `50035` sur `attachments.N`, `ATTACHMENT_NOT_FOUND` « Attachment data not found » (extrapolé de l'édition d'un message de salon, UR-011, 4.d) |
| 6 | `InvalidComponents` | édition : même contrôle que le callback 7 (`MessageComponents.CheckEdited`) | 400 `50035` ([`rest-validation.md`](rest-validation.md), « Composants des messages ») |
| 7 | `EmptyMessage` | édition qui touche au contenu, aux embeds ou aux pièces et laisserait le message sans contenu, embed, pièce ni composant (`WouldBeEmpty`) : les composants comptés sont ceux envoyés (`components` non vide, ou un sondage, ne refuse jamais ; `components: []` les retire), sinon ceux que le message garde | 400 `50006` (à confirmer, UR-091) |

- **Followup** : `wait` toujours vrai (le message est rendu quelle que soit la query) ; `thread_id`, `username` et `avatar_url` ignorés
  (hypothèse, UR-005). Premier followup après un callback 5 dont le message porte encore `LOADING` :
  il **édite** ce message (contenu forcé, drapeau éphémère ignoré) et ne crée rien. Sinon un message
  du bot au type de la réponse originale, éphémère (drapeau 64) rangé hors du salon ; son ID entre
  dans `FollowupIds` ; fait `MessageCreated`.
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

Lecture et refus (`WebhookValidators`, `WebhookRoutes`) :

- Les erreurs de `webhook_id` et du `message_id` éventuel sont regroupées dans **un seul**
  `FormErrors`.
- Followup : les paramètres de query `thread_id`, `wait` et `with_components` et les champs du
  corps `username`, `avatar_url`, `thread_name` et `applied_tags` sont lus **par leur type, sans
  leurs bornes**, puis ignorés : un champ que Discord ignore pour un followup ne doit pas faire
  refuser la requête (ADR 0007, § 5). Le reste du corps passe par `MessageFormReaders`.
- Édition : `SUPPRESS_EMBEDS` est le seul drapeau modifiable ; les pièces jointes sont allouées
  **avant** toute écriture.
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
ce que `Requests` montre a donc déjà son effet dans le reste.

Assertions sur la photographie : `InteractionResultAssertions` (amendement 12B de
l'[ADR 0012](../adr/0012-agnostic-assertions.md)), détail dans [`assertions.md`](assertions.md).

Chaque `MessageSnapshot` est sérialisé comme la réponse des routes à jeton et de
`GET …/messages/{id}` (`MessageWire.ToResponse`, composants gardés compris, puis
`FakeDiscordJsonContext`), relu par NetCord avec `Discord.SerializerOptions` (`JsonMessage`) et
enveloppé dans un `RestMessage` qui garde le client du fake. Les choix deviennent des
`ApplicationCommandOptionChoice` (`JsonApplicationCommandOptionChoice`).

- `Callback` : type, `data` détaché, `IsDeferred` (5 et 6), `IsEphemeral`, `Entry`.
- `Response` : `null` si le message est absent ou parti avec son salon ; pour 6 et 7, le message
  du composant.
- `Requests` : les tentatives rattachées (voir « Rattachement au journal »), dans l'ordre du journal,
  erreurs comprises. Ce sont **les instances** de `Recorded.Requests` (ADR 0012, « Identité ») :
  `DiscordRecording` garde, à côté de sa projection, un dictionnaire tentative → enregistrement (égalité
  de référence) pour les seules tentatives rattachées, rempli par la même mise à jour
  (`CatchUpUnderLock`) que `Requests`. Une liste vide n'alloue rien.

### Attentes

- `GetResult(id)` : `InvalidOperationException` pour un ID inconnu, `ObjectDisposedException`
  après la fermeture.
- `WaitForAsync(id, condition, ct)` : vérifie l'ID, puis boucle : `TakeResult(…, out changed, out
  attached)`, condition (hors tout verrou du fake), puis attente du premier de `changed`, `attached`
  ou de l'annulation.
  L'attente passe par un relais `TaskCompletionSource(RunContinuationsAsynchronously)`
  (`WaitForSignalAsync`) : ni un changement, ni la fermeture du fake, ni l'annulation du test
  n'exécutent la suite de l'attente sur leur fil. `_disposal` (jamais disposé) est annulé par
  `Close()` : les attentes échouent en `ObjectDisposedException`, sur le pool.
- **Signal** (amendement 07C). Un `TaskCompletionSource` par fake
  (`NewInteractionObservation`, `RunContinuationsAsynchronously`, fabrique unique). Il est remplacé
  puis complété par `SignalInteractionsObservedUnderLock`, sous le verrou ; la photographie
  suivante arme le neuf. Appelants : `RespondToInteraction` (dès que l'interaction existe),
  `RecordInteractionCallbackRefusal`, `RemoveChannelUnderLock`, et `Publish` pour un fait sur un
  message d'interaction (`ConcernsInteractionMessageUnderLock` : création, édition (pin compris),
  suppression, suppression en lot, réactions). Un waiter réveillé reprend le verrou pour sa
  photographie : il voit un commit entier. Un signal par fake réveille aussi pour une autre
  interaction ; la condition est réévaluée au moins à chaque changement de la sienne.
- **Signal du journal** (seconde source). `RestJournal.Record` remplace puis complète son signal,
  sous son verrou, quand il ajoute une tentative rattachée (`RunContinuationsAsynchronously`) : une
  requête qui ne change rien dans l'état (lecture `GET …/@original`, followup refusé en `10015`)
  réveille l'attente. Il n'est jamais complété à la fermeture : l'attente en sort par `_disposal`.
  `WaitForSignalAsync(changed, attached, token)` pose une continuation par signal, sous un jeton
  `detach` lié au jeton de l'attente : annulé par le test ou la fermeture (abandon), et annulé par
  l'attente elle-même dès qu'elle reprend, sur le pool. Les deux continuations sont donc retirées de
  leur signal à la reprise **et** à l'abandon : un signal longtemps muet (celui du journal quand
  l'état réveille, ou l'inverse) n'en accumule pas une par tour. Annuler ce jeton n'exécute aucun code
  du waiter. Règles pour toute source future : le signal est armé avant la lecture de
  **chaque** source qu'il garde, et le compléter n'exécute jamais le code d'un waiter.
- **Ce qui tient l'invariant** (M2-18). Deux relais séparent un changement du waiter : le signal (de l'état
  ou du journal) et le relais `resumed` de `WaitForSignalAsync`, chacun avec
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
  (état), `RestJournal.NewAttachedSignal`, `WaitForSignalAsync`, le délai virtuel de `RestPipeline.DelayAsync`, la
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
| Validation contre le registre (§ 1) | « sans commande visible, la commande est *ad hoc* » ; options, types, requises, choix, bornes | livrée (M2-11). « Sans commande visible » est lu au sens strict : **aucune** commande visible, tous types confondus (une commande d'un autre type rend le nom inconnu ; une commande de la guilde A invoquée dans la guilde B sans commande est *ad hoc*) : à revoir (UR-101) ; une globale enregistrée mais inutilisable dans ce contexte (`contexts`, `dm_permission`) est refusée avec un message propre plutôt que comptée comme absente (UR-102) ; ajouts hors de la liste de l'ADR : chemin de sous-commande, `channel_types`, `autocomplete` de l'option tapée, `data.guild_id` ; non appliqués : `default_member_permissions`, permissions de commandes, `nsfw` (M2-11B) : à revoir (UR-102) |

## Hypothèses et observations

| Point | Statut | Renvoi |
| --- | --- | --- |
| statuts et libellés de `10062`, `40060`, `10015`, `50027`, `10008` sur les routes d'interaction | hypothèses (le catalogue donne les codes, pas les statuts) | UR-005, UR-041 |
| type de callback interdit ⇒ 400 `50035` sur `type` ; autocomplétion : 8 seul | hypothèse | UR-041 |
| type 12 accepté hors autocomplétion, sans message | hypothèse | UR-005 |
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
| guilde du cache = `GUILD_CREATE` d'une session aux intents par défaut de NetCord (`members` : le bot et les membres en vocal), projetée à l'exécution | décision du fake (la voie directe n'a pas de session), forme fixe à revoir (UR-099) ; `members` sans `GUILD_PRESENCES` : le bot est observé (UR-002), les membres en vocal sont documentés (`gateway-events.mdx`, « Guild Create ») ; `voice_states` sans `member` : hypothèse (UR-144) | UR-099, UR-002, UR-144 |
| `RadioGroup` sans choix : `value: null` écrit ; champ omis d'un modal = ce que le modal montre | docs (« or null ») ; défauts : hypothèse | — |
| `40005` (413) sur le callback et les routes à jeton : statut, texte et place (après les paramètres de route, avant le corps et l'état) | code et bornes documentés ; statut et ordre : hypothèses | à confirmer (UR-106) |
| `attachment://nom` sans pièce de ce nom laissé tel quel dans une réponse, un followup ou une édition | décision du fake | UR-107 |
| `attachment_size_limit` = 20 Mio | `reference.mdx` (maximum des limites ; Nitro et boost non modélisés) | — |

## À implémenter (M3-08C) : exception d'un handler signalée par `DispatchAsync`

Décision : [amendement 09D de l'ADR 0009](../adr/0009-gateway-fake.md#amendement-09d--lexception-dun-handler-dinteraction-signalée-au-test)
(UR-130 ; forme à valider : UR-155 ; autres events : UR-156). Un lot en deux parties sur une branche : la partie
« Gateway » (`gateway-implementer`), puis la partie « Interactions » (`interactions-implementer`). **Chaque partie
compile et passe ses tests seule** : la première livre l'enregistrement et la lecture des fautes dans l'état, la
seconde ce qui les relance. Chaque partie reporte ce qu'elle livre dans son fichier ([`gateway.md`](gateway.md),
« Fabriques » et « Connexion en mémoire » ; [`state.md`](state.md), « Interactions dans l'état » ; ici, « Voie
Gateway » et « Attentes » ; [`services.md`](services.md), « Interaction par dispatch ») et retire cette section.

### Seam de NetCord (`netcord` @ `92e737c`)

| Fait | Où | Ce que le fake en tire |
| --- | --- | --- |
| l'exception d'un handler est attrapée, à l'appel du délégué ou à l'attente de sa tâche, puis journalisée : `Log(LogLevel.Error, <nom du champ d'event>, exception, formatter)` | `WebSocketClient.InvokeEventAsync`, `HandleTasksAsync`, `LogEventHandlerException` | niveau et exception suffisent ; ni l'état (un nom de champ privé) ni le texte ne sont lus |
| l'échec de NetCord à traiter un dispatch (lecture du payload comprise) est journalisé de même, avec le `JsonGatewayMessage` (type interne) en état | `GatewayClient.HandleMessageAsync` | signalé comme l'exception d'un handler |
| `WebSocketClient.Log` avale ce que le journal lève et ne consulte pas `IsEnabled` | `WebSocketClient.Log` | le journal du fake n'ajoute aucune exception à celles du journal de l'appelant ; il reçoit tout, quel que soit `IsEnabled` |
| `GatewayClientConfiguration.Logger` (`IGatewayLogger`, public) ; `ShardedGatewayClientConfiguration.LoggerFactory` (`Func<Shard?, IGatewayLogger?>`), appelée avec `null` pour le journal REST, avec le shard en **dernier** argument de la configuration d'un shard | `GatewayClientConfiguration.cs`, `ShardedGatewayClient.GetGatewayClientConfiguration` | point de branchement ; le provider du shard existe quand la fabrique du journal est appelée |
| le client REST d'un client Gateway prend `RestClientConfiguration.Logger`, sinon `Logger as IRestLogger` | `RestClient.GetLogger` | à préserver : le journal du fake n'est pas un `IRestLogger` |
| `ReadAsync` appelle `connection.ReceiveAsync` puis `HandleMessageReceived` (`async void`) dans le **même flot** ; chaque méthode asynchrone de la chaîne capture l'`ExecutionContext` à sa suspension | `WebSocketClient.ReadAsync`, `HandleMessageReceived` | une valeur `AsyncLocal` posée dans `ReceiveAsync` est vue par le handler et par la journalisation de son échec, même après une vraie suspension |
| un event que le handler déclenche lui-même sur son client s'exécute dans **son** flot : `client.CloseAsync()` appelle les handlers `Close` avant de rendre la main | `WebSocketClient.CloseAsync`, `HandleClosed` | l'exception d'un tel handler est journalisée dans le flot de l'interaction : signalée avec elle (amendement 09D, point 2) |

### Partie Gateway

- **État** (`State/Interactions.cs`, `FakeDiscordState.Interactions.cs` ; l'écriture **et** la lecture, pour que cette
  partie se teste seule) : `InteractionEntity` garde, dans l'ordre d'arrivée, ses
  `InteractionHandlerFault(long SessionNumber, ExceptionDispatchInfo Exception)` (capturée à l'enregistrement).
  `RecordInteractionHandlerFault(interactionId, sessionNumber, exception)` : sous le verrou ; interaction inconnue ou
  fake fermé ⇒ rien, sans exception ; ajout, puis `SignalInteractionsObservedUnderLock()` ; **aucun** `StateChange`.
  Une observation, comme les refus (amendement 07B, § 5) : aucun handler REST ni la Gateway ne la lisent, elle n'a
  pas de borne. `GetInteractionOutcome(id, out changed)` rend les fautes dans `InteractionOutcomeSnapshot.HandlerFaults`,
  sous la **même** prise de verrou que le signal qu'il arme (règle des sources de réveil, amendement 07C). Elles
  n'entrent pas dans `InteractionResult` : aucun membre public.
- **Origine portée par la frame** : `GatewayDispatch.InteractionId` (`ulong?`, `init`), posé par
  `InteractionDispatches.CreateOf` depuis le fait `InteractionCreated`. `DispatchUnderLock(session, eventName, data,
  interactionId = null)` le reçoit en **paramètre facultatif**, que seul `ProcessFactUnderLock` passe, et écrit dans le
  `GatewayFrame` `InteractionId` et `SessionNumber = session.Number` (deux propriétés `init`, nulles pour toute autre
  frame). La frame retenue par la session les garde : le rejeu d'un `RESUME` les porte (le handler s'exécute alors deux
  fois : deux exceptions). Un dispatch brut de `Gateway.Dispatch` n'en a pas, même nommé `INTERACTION_CREATE`. Aucune
  analyse du JSON.
- **Marque de flot** (`Gateway/GatewayFlow.cs`, interne) : `static AsyncLocal<GatewayFlowMark?>` et
  `GatewayFlowMark` (classe scellée, mutable : `Connection`, `SessionNumber` (`long?`), `InteractionId`
  (`ulong?`)). `FakeWebSocketConnection.ReceiveAsync` pose une marque **neuve** en première instruction, avant le
  verrou et avant toute exception, à **chaque** appel : la marque de la frame précédente ne survit pas dans la
  boucle de lecture. La méthode doit rester **non asynchrone** (une méthode `async` rendrait sa valeur `AsyncLocal`
  à l'appelant en sortant) : le dire en commentaire.
- **Remplissage** : `TakeUnderLock` recopie `SessionNumber` et `InteractionId` **de la frame** dans la marque du lecteur
  quand il rend le **dernier** fragment d'une frame texte (c'est cet appel dont le flot exécute
  `HandleMessageReceived`) ; rien pour un fragment intermédiaire ni pour un close. Jamais `connection.Session` :
  `CloseUnderLock` la met à `null` dès qu'un close est mis en file, alors que des frames restent à lire devant lui.
  Lecture en attente : la marque est gardée avec `_pendingReceive` et remplie par `EnqueueUnderLock` **avant**
  `TrySetResult`. Toujours sous `Gate`.
- **Journal** (`Gateway/FakeGatewayLogger.cs`, `internal sealed class FakeGatewayLogger : IGatewayLogger`), un par
  client, un par shard : journal de l'appelant (nul admis), état, provider du client.
  - `Log<TState>` : `try { inner?.Log(logLevel, state, exception, formatter); } finally { Observe(logLevel, exception); }`.
    L'appel est transmis **tel quel** et d'abord ; `formatter` n'est jamais appelé par le fake.
  - `Observe` ne lève jamais. Il ne retient que : `exception` non nulle, `logLevel >= LogLevel.Error`, marque du flot
    courant présente, `InteractionId` non nul, `Connection` du **même provider** (l'erreur d'un autre client
    journalisée dans le flot d'un handler n'est pas celle de l'interaction). Alors
    `State.RecordInteractionHandlerFault(mark.InteractionId, mark.SessionNumber, exception)`. Le nom de l'event n'est
    pas regardé : l'exception d'un handler `Close` déclenché par le handler de l'interaction est retenue.
  - `IsEnabled(logLevel)` : celui du journal de l'appelant, `false` sans lui.
- **`GatewayClientFactory`** :
  - `CreateConfiguration` : `Logger = new FakeGatewayLogger(configuration?.Logger, …, provider)` ; et, dans la
    configuration REST de ce client, `Logger` = celui de la configuration REST de l'appelant, sinon
    `configuration?.Logger as IRestLogger` (le repli que NetCord ferait sur le journal de l'appelant, que l'enveloppe
    masquerait) ;
  - `CreateShardedConfiguration` : `LoggerFactory = shard => shard is null ? factory?.Invoke(null) : new FakeGatewayLogger(factory?.Invoke(shard), …, providers.GetValueOrDefault(shard.Value.Id))`.
    Pour `null`, le journal de l'appelant est rendu **nu** : NetCord n'en fait qu'un `as IRestLogger`, la configuration
    REST du client shardé ne change donc pas. La fabrique de l'appelant est appelée autant de fois que sans le fake.
  - `GatewayConfigurationTests` : la liste des propriétés ne change pas ; les assertions `Assert.Same(logger, …)` deviennent
    « le journal de l'appelant reçoit chaque appel » et « `Rest` garde son journal ».
- La configuration de l'appelant n'est pas modifiée, et rien ne dépend de `TState`, du texte ni du nom de l'event.

### Partie Interactions

Elle ne touche ni `State/` ni `Gateway/` : elle lit `InteractionOutcomeSnapshot.HandlerFaults`, livré par la partie Gateway.

- **Relance** (`FakeDiscordInteractions.ThrowHandlerFaults(interactionId, faults)`) : aucune ⇒ rien ; une ⇒
  `fault.Exception.Throw()` ; plusieurs ⇒ `AggregateException`, tri stable par `SessionNumber` (l'ordre d'arrivée
  départage), message exact : « Several handlers threw while handling the interaction {id}. ».
- **`DispatchAsync`**, étapes 5 et 6 de « Voie Gateway » :

  | Étape | Issue |
  | --- | --- |
  | 5. `Gateway.FlushAsync` échoue | exception d'aujourd'hui (annulation, Gateway instable, fake fermé), **même** si une faute est déjà gardée |
  | 6. lecture des fautes, puis photographie | faute(s) ⇒ `ThrowHandlerFaults`, la photographie n'est pas rendue ; sinon `TakeResult` |

  Une exception levée avant la première vraie suspension est journalisée avant que le client revienne dans
  `ReceiveAsync`, donc avant le repos : elle est vue à l'étape 6. Une exception : NetCord attend les tâches des
  handlers d'un client dans l'ordre d'inscription (`HandleTasksAsync`) ; si un handler inscrit **avant** s'est
  suspendu, la faute d'une tâche suivante n'est journalisée qu'à sa reprise, et devient tardive (`WaitForAsync`).
  Un délégué non asynchrone qui lève à l'appel est journalisé sur-le-champ.
- **`WaitForAsync`** (`WaitCoreAsync`) : à chaque tour, après la photographie et **avant** `condition(result)`,
  `ThrowHandlerFaults`. Une faute enregistrée réveille l'attente par le signal de l'état (une source de plus dans
  « Signal ») ; un appel fait après la faute lève aussitôt. `GetResult` et `ExecuteAsync` ne changent pas.
- **Harnais Services** (`FakeDiscordServices.OnInteractionCreateAsync`, amendement 09D, point 5) : le handler note
  l'issue dans son journal (`execution.SetResult`), **puis laisse sortir** l'exception de l'**exécution**, par
  `ExceptionDispatchInfo.Throw()` : ce que `InScopeAsync` lève ou rend en `IExceptionResult` (module, précondition,
  fabrique de contexte, scope). NetCord la journalise, le cœur la garde avec l'interaction comme celle de tout
  handler. Ce que `Route` lève (« No service of the harness receives… », pas de contexte d'autocomplétion) **ne sort
  pas** : une interaction destinée à un autre client du test ne doit pas échouer parce que le harnais ne la sert pas ;
  ces refus restent dans le journal, que seul `bot.ExecuteAsync` lit. Les distinguer par le lieu où l'exception
  naît (`Route` avant le `try` de l'exécution, ou une issue distincte), jamais par son message.
  `OnMessageCreateAsync` ne change pas (autres events : point 6, UR-156).

  | Appel du test, harnais connecté | Module qui lève avant toute suspension | Module qui lève après s'être suspendu |
  | --- | --- | --- |
  | `bot.ExecuteAsync(request)` | relancée par le `request.DispatchAsync` qu'il compose ; l'entrée du journal reste, non lue (comme à l'annulation) | `DispatchAsync` rend la photographie ; relancée par la lecture du journal (`WaitForOutcomeAsync`), comme aujourd'hui |
  | `request.DispatchAsync(ct)` | relancée par `DispatchAsync` | relancée par `WaitForAsync(id, …)` |

  Une seule relance par appel dans les quatre cas : `bot.ExecuteAsync` ne lit son journal que si `DispatchAsync` n'a
  pas levé. La faute tardive d'un module déjà relancé par le journal reste gardée avec l'interaction ; seul un
  `WaitForAsync` sur son ID la relancerait. Conséquences à écrire dans [`services.md`](services.md), « Interaction
  par dispatch » (la phrase « son exception n'est relancée nulle part » disparaît) : le journal du client du harnais
  (configuration de `ConnectGateway`) reçoit désormais l'exception du module au niveau `Error` ; la faute du handler
  d'un autre client du test sort de `bot.ExecuteAsync` ; si cet autre client et le module lèvent tous deux,
  `AggregateException`.

### Cas à couvrir

| Cas | Attendu |
| --- | --- |
| handler qui lève de façon synchrone, ou avant sa première suspension | `DispatchAsync` relance la même instance ; le journal de l'appelant l'a reçue une fois |
| réponse envoyée, puis exception | relance ; `GetResult(id)` (ID capturé par le handler) montre la réponse, `Recorded` la requête |
| handler qui se suspend (signal du test) puis lève | `DispatchAsync` rend la photographie ; `WaitForAsync` en cours est réveillée et relance ; un second `WaitForAsync` relance aussitôt ; `GetResult` ne lève pas |
| deux handlers du même client : le premier se suspend, le second lève avant toute suspension | `DispatchAsync` rend la photographie ; la faute arrive à la reprise du premier, par `WaitForAsync` |
| deux interactions dispatchées, les deux handlers suspendus, le second lève | seule l'attente de la seconde lève ; celle de la première se termine par sa condition |
| deux handlers du même client lèvent ; deux clients, shardés ou non, lèvent | `AggregateException`, ordre des sessions puis d'arrivée |
| handler d'un autre event (`MessageCreate`), né d'une autre frame, qui lève pendant un `DispatchAsync` | non signalé ; le journal de l'appelant le reçoit |
| le handler de l'interaction appelle `client.CloseAsync()`, et un handler `Close` du même client lève | signalé avec l'interaction : l'event est déclenché dans le flot du handler |
| close mis en file avant la lecture de la frame : le handler d'un event précédent est retenu par le test, `DispatchAsync` est lancé, puis `Gateway.Disconnect(4000)`, puis le handler est relâché ; le handler de l'interaction lève | signalé, avec le numéro de la session d'origine (porté par la frame : la connexion n'a plus de session) ; `DispatchAsync` relance après la reprise |
| harnais Services connecté, module qui lève : `bot.ExecuteAsync` ; `request.DispatchAsync` lancé par le test ; module suspendu | les quatre cas du tableau « Harnais Services », une relance chacun |
| harnais Services connecté sans service pour ce type, second client qui répond, `request.DispatchAsync` lancé par le test | photographie rendue : le refus de routage du harnais ne sort pas |
| `Gateway.Dispatch("INTERACTION_CREATE", …)` dont le handler lève | non signalé |
| client sans journal ; journal de l'appelant qui lève | signalé dans les deux cas |
| journal de l'appelant : tous les appels (niveaux `Debug` compris), mêmes arguments ; `client.Rest` garde son journal (`ConsoleLogger`, `IGatewayLogger` et `IRestLogger`) | inchangé par rapport à un client hors fake |
| annulation ou Gateway instable alors qu'une faute est gardée | exception de la barrière |
| fake fermé pendant qu'un handler suspendu lève | rien ne lève hors du journal de l'appelant |
| garde `PAR-SEAM-*` : NetCord journalise l'échec d'un handler suspendu dans le flot de sa frame | un test nommé pour la garde, qui échoue si la marque est absente ou d'une autre frame |

Limites à écrire dans les XML docs : un travail lancé sans être attendu (`_ = Task.Run(…)`) et un flot coupé par
`ExecutionContext.SuppressFlow()` ne sont pas vus ; une exception tardive sans `WaitForAsync` ne va qu'au journal de
l'appelant ; le résultat d'un dispatch qui lève n'est pas rendu.

### Tests, XML docs et textes à corriger

- `Interactions/InteractionDispatchAsyncTests` : `DispatchAsync_HandlerThrows_TheClientLogsItAndTheResultHasNoResponse`
  devient `DispatchAsync_HandlerThrows_RethrowsItAndTheClientStillLogsIt` ; un test par ligne du tableau
  (`[Parity("harness:gateway-dispatch")]`). `Services/ConnectedHarnessTests` : relance unique du module dans les
  quatre cas, refus de routage muet, faute d'un second client. Partie Gateway, seule : `Gateway/GatewayConfigurationTests`
  (journal transmis, journal REST) et les cas d'attribution, lus dans `State.GetInteractionOutcome(id, out _).HandlerFaults`
  (`DispatchAsync` ne relance pas encore : `…TheClientLogsItAndTheResultHasNoResponse` reste vert jusqu'à la seconde partie).
- XML doc d'`InteractionRequest.DispatchAsync` : remplacer « An exception of a handler does not come out of this
  method: NetCord catches it and writes it to the client's logger. » par « An exception thrown by a handler of a
  connected client while it handles this interaction is rethrown unchanged once the Gateway is idle (an
  AggregateException when several handlers threw); the client's logger still receives it, and what the bot sent
  before throwing remains. A handler that throws after it really suspended is reported by
  FakeDiscordInteractions.WaitForAsync instead. » ; ajouter l'`<exception cref="Exception">` de l'amendement.
  `WaitForAsync` : même `<exception>` et « checked before the condition ». `CreateGatewayClient` et
  `CreateShardedGatewayClient` : « the logger is wrapped: it still receives every call ». Harnais : le commentaire
  « No exception leaves them: NetCord would only log it » ne vaut plus que pour `OnMessageCreateAsync` ; XML doc de
  `ConnectGateway` : « the logger of the configuration receives the exception of a module ».
- `docs/parity/interactions.md`, `harness:gateway-dispatch` : « son exception reste chez NetCord (journal du
  client) » ⇒ relancée par `DispatchAsync`, tardive par `WaitForAsync`.
- Skill `fake-interaction`, « Voie Gateway » : « Une assertion dans un handler ne fait pas échouer le test » ⇒ elle le
  fait échouer à `DispatchAsync`.
- Guides (`docs-writer`, tâche à part) : `03-gateway.md`, « Recevoir une interaction », la puce « Une exception d'un
  handler **ne ressort pas** de `DispatchAsync`… » ⇒ « Une exception d'un handler **ressort** de `DispatchAsync`,
  telle quelle ; ce que le handler a envoyé avant reste lisible. Si le handler s'est suspendu avant de lever, c'est
  `WaitForAsync` qui la relance. » ; la phrase « garde la configuration de votre bot (intents, shard, cache,
  logger…) » reste vraie (le logger reçoit tout). `01-getting-started.md`, « Sans `NetCord.Services` » : une phrase,
  « une exception du handler fait échouer `DispatchAsync` ».

## À implémenter

- **M3-08C** : exception d'un handler signalée par `DispatchAsync` et `WaitForAsync` (section précédente).
- **Visibilité par permissions (tâche proposée M2-11B)** : `default_member_permissions` et
  permissions de commandes, posées par REST ou par le seed public `guild.SetCommandPermissions`
  (`SetCommandPermissions(commandId, permissions)` d'une guilde seedée,
  [amendement 04J de l'ADR 0004](../adr/0004-fake-discord-public-api.md#amendement-04j--permissions-de-commande-posées-par-le-seed),
  M2-07D) : utilisateur, rôle,
  `@everyone`, salon, « tous les salons » = guilde − 1, ID de l'application pour les défauts ;
  administrateur toujours admis ; masquant
  une commande à l'invocateur ⇒ `InvalidOperationException` dans `ResolveInvokedCommandUnderLock` ; `nsfw`
  (salon age-restricted).
- **M2-13E** : éphémère forcé sans `USE_EXTERNAL_APPS` (fin de « Hypothèses de l'installation par l'utilisateur »).
- **M5-02** : voie HTTP signée ; elle atteint l'état par `Materialize`, l'entrée inline et la
  photographie ; le rattachement du package Hosting à ces opérations internes est décidé par M5-ADR-10.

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
  `guild_id` s'il est présent, sinon 0. **M5-02** : rien de propre.
- **Messages d'une guilde sans le bot**, application installée ou non : rien de propre dans `Gateway/`. Un
  message public y est un fait de guilde, que le filtre d'adhésion écarte ; un éphémère est traduit sans guilde
  (amendement 07B, § 2) et passe donc au bot sous `DIRECT_MESSAGES`, comme tout éphémère
  ([`gateway.md`](gateway.md), « Messages »).
- Harnais Services : `bot.ExecuteAsync(request)` reçoit la requête avec son drapeau
  ([`services.md`](services.md)) ; dans une guilde sans le bot, application installée ou non, `Context.Guild` vaut
  `null`.

### Hypothèses de l'installation par l'utilisateur

À confirmer (UR-125) pour le payload, les clés et les permissions ; UR-126 pour `40094` ; UR-127 pour ce que le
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

Non modélisé (amendement 07D, « Conséquences ») : éphémère forcé sans `USE_EXTERNAL_APPS` (M2-13E ;
`DefaultEveryonePermissions` n'a pas ce bit aujourd'hui).

### Tests

- `Interactions/UserInstallInteractionTests` : chaque lieu du tableau (payload brut et `Interaction` de NetCord),
  les autres requêtes, les refus et leurs messages, clic d'un tiers, modal affiché puis soumis, départ du bot
  entre les deux gestes (composant et modal), éphémère d'un group DM que le bot quitte, clés gardées avec
  le message et relues par le client NetCord (routes à jeton, `GET` du salon, `MESSAGE_CREATE`) ; salons partiels
  sans le bot (option, menu et champ de salons) et avec lui à clé `"1"` seule. Dans ses
  guildes, `@everyone` n'a que trois bits et bob est propriétaire : par défaut `@everyone` a déjà les quatre bits
  de `ResponsePermissions`, et rien ne distinguerait celui qui autorise de celui qui clique.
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

Fixture d'`InstalledApplicationInteractionTests` : une guilde créée **avec** le bot, `@everyone` réduit par
`ModifyGuildRoleAsync` à trois bits dont un seul de `ResponsePermissions` (comme `UserInstallInteractionTests`), puis
`guild.RemoveMember(discord.ApplicationId)` et **ensuite** `guild.InstallApplication()` : dans l'autre ordre le départ
du bot défait l'installation. Bob propriétaire, alice membre sans rôle.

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
par un bouton ou une commande), `ModalSubmitTests` (deux requêtes, tous les genres de champ, contrôles),
`InteractionGuildTests` (`Interaction.Guild` : contenu, lecture à l'exécution, égalité avec le cache d'un
`GatewayClient` prêt, bot puis tiers en vocal, chaque famille, transport `Http` et DM `null`, méthodes qui atteignent le fake),
`InteractionPayloadTests`,
`InteractionCallbackTests`, `InteractionCallbackStateTests`, `InteractionResultApiTests`,
`RejectedCallbacksTests` (dont les réveils de `WaitForAsync`), `WaitForAsyncWakeTests` (M2-18 : condition
qui bloque jusqu'au retour de l'appel du bot — réponse acceptée par REST, refusée par REST, acceptée par
l'entrée inline — évaluée seulement après ce retour ; réveil par une réponse initiale acceptée plus tard,
4, 5 et 9, transports `Gateway` et `Http`), `InteractionDispatchAsyncTests` (M3-08, avec un vrai
`GatewayClient` prêt : chaque famille reçue et comparée au payload direct, chaque famille refusée sans rien créer
quand seul un autre shard est prêt — IDs comptés par un `ISnowflakeGenerator` et numéro du dernier fait —, puis les
conséquences listées dans « Voie Gateway » ; le dispatch lui-même est testé par `Gateway/InteractionDispatchTests`). Gardes :
`Architecture/AsynchronousContinuationsTests` (tout `TaskCompletionSource` de `src/` est créé avec
`RunContinuationsAsynchronously` ; voir « Attentes »),
`Architecture/RefusalObservationTests` (aucun handler de `Rest/` ne lit la liste des refus),
`Architecture/RestIsolationTests` (`AllowedUnguardedMembers` : membres de l'état permis à `Rest/`
sans `StateCaller` ; côté interactions, `RespondToInteraction`, `RecordInteractionCallbackRefusal`
et les opérations des routes à jeton). Routes : `tests/…/Rest/Interactions/` (dont `InteractionCallbackRouteTests`, qui fige
aussi les listes à une valeur de `type` — « (8,) » par la route pour une autocomplétion, « (1,) » par
`InteractionCallbackRefusals.ToError` pour un ping, que le fake ne crée pas —, et `InteractionWebhookRouteTests`, par les alias
NetCord de `Interaction` et par un jeton brut ; expiration par `FakeTimeProvider.Advance`
de 15 min − 1 ms puis + 1 ms), `InteractionUploadLimitTests` (`40005` : fichier à la limite accepté, un
octet de trop ou corps de plus de 25 Mio refusés sur le callback, l'entrée inline, le followup et les deux
éditions ; `40005` avant le `50035` du corps, le `10062` d'un mauvais jeton et le `50027` d'un jeton jamais
émis) et `InteractionAttachmentUrlRewriteTests` (`attachment://` réécrit sur les callbacks 4 et 7, le
followup, la complétion d'un 5, les deux éditions, pièce conservée comprise ; nom inconnu laissé tel quel).
Conformité : `tests/…/Conformance/Rest/`
(`InteractionCallbackConformanceTests`, `InteractionWebhookConformanceTests`, dont les composants
normalisés de `resource.message`, d'un followup et de son édition), en transport `Gateway`.
