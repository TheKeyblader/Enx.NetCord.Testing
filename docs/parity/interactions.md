# Parité Interactions

<!-- Baseline 2026-11-25 : discord-api-docs@62ab2d50 (developers/interactions/*.mdx, developers/components/reference.mdx) et NetCord@bb5f4e13 (InteractionType.cs, ApplicationCommandType.cs, ApplicationCommandOptionType.cs, Rest/InteractionCallbackType.cs, Components/ComponentType.cs, *Interaction.cs, NetCord.Services). Maintenue par les agents (skill discord-parity). -->

Progression `Fake` (hors ➖) : ✅ **2** · 🟡 **42** · ⬜ **44** · ⛔ **0** — ➖ **2**

Légende — `NetCord` : type/classe NetCord correspondant (vide ⇒ non supporté). `Fake` : ⬜ · 🟡 · ✅ · ➖ · ⛔. `Tests` : ⬜ / ✅ (`[Parity("<clé>")]`).

## Types d'interaction

| Clé | Discord | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `interaction:1` | PING | `PingInteraction` | ⬜ | ⬜ | HTTP uniquement (Hosting) |
| `interaction:2/chat_input` | APPLICATION_COMMAND · CHAT_INPUT (1) | `SlashCommandInteraction` | 🟡 | ✅ | M2-01 : `discord.Interactions.SlashCommand(…)`, voie directe (ADR 0007), payload unique lu par `Interaction.CreateFromJson` ; refus local hors d'une guilde du bot (04B § 4). M2-07 : `data.id` reprend l'ID de la commande enregistrée de même nom et type (celle de la guilde d'abord, puis la globale), sinon l'ID ad hoc stable de M2-01 ; **à confirmer (UR-049)**. Manque : capture des callbacks (M2-02), validation contre le registre (M2-11 : options, `data.guild_id`, permissions par défaut), voies Gateway (M3-08) et HTTP (M5-02) |
| `interaction:2/user` | APPLICATION_COMMAND · USER (2) | `UserCommandInteraction` | ⬜ | ⬜ | |
| `interaction:2/message` | APPLICATION_COMMAND · MESSAGE (3) | `MessageCommandInteraction` | ⬜ | ⬜ | |
| `interaction:2/primary_entry_point` | APPLICATION_COMMAND · PRIMARY_ENTRY_POINT (4) | `EntryPointCommandInteraction` | ⬜ | ⬜ | Activities hors vision : builder minimal seulement |
| `interaction:3/button` | MESSAGE_COMPONENT · Button | `ButtonInteraction` | ⬜ | ⬜ | |
| `interaction:3/string_select` | MESSAGE_COMPONENT · String Select | `StringMenuInteraction` | ⬜ | ⬜ | |
| `interaction:3/user_select` | MESSAGE_COMPONENT · User Select | `UserMenuInteraction` | ⬜ | ⬜ | `resolved.users/members` |
| `interaction:3/role_select` | MESSAGE_COMPONENT · Role Select | `RoleMenuInteraction` | ⬜ | ⬜ | `resolved.roles` |
| `interaction:3/mentionable_select` | MESSAGE_COMPONENT · Mentionable Select | `MentionableMenuInteraction` | ⬜ | ⬜ | |
| `interaction:3/channel_select` | MESSAGE_COMPONENT · Channel Select | `ChannelMenuInteraction` | ⬜ | ⬜ | `resolved.channels` |
| `interaction:4` | APPLICATION_COMMAND_AUTOCOMPLETE | `AutocompleteInteraction` | ⬜ | ⬜ | option `focused` |
| `interaction:5` | MODAL_SUBMIT | `ModalInteraction` | ⬜ | ⬜ | composants V2 de modal (Label, FileUpload, Radio/Checkbox) |

## Champs de l'objet interaction

| Clé | Champ | Fake | Tests | Notes |
| --- | --- | --- | --- | --- |
| `field:guild-context` | `guild_id`, `guild` (partiel), `member` (+ `permissions`) | 🟡 | ✅ | `guild` = `{id, features: [], locale}` ; `member.permissions` sans overwrites (M4-REST-05) ; `Interaction.Guild` (cache Gateway) vaut `null` jusqu'à M2-10 |
| `field:dm-context` | `user` (DM / bot DM), `context` = 1/2 | 🟡 | ✅ | DM avec le bot : `user`, `context` 1. Group DM et DM sans le bot (`context` 2) refusés localement : installation utilisateur, M2-13 |
| `field:channel` | `channel` partiel + `channel_id` | 🟡 | ✅ | champs du salon partiel des docs applicables au type, dont `permissions` et `app_permissions` (salon de guilde) ; DM : `recipients` ; champs facultatifs absents **omis** plutôt qu'écrits `null` : à confirmer (UR-033) |
| `field:app_permissions` | permissions calculées de l'app dans le salon | 🟡 | ✅ | racine et `app_permissions` des salons partiels de guilde : rôles du bot, propriétaire et `ADMINISTRATOR` (tout) ; overwrites : M4-REST-05. DM avec le bot : `ATTACH_FILES | EMBED_LINKS | MENTION_EVERYONE | USE_EXTERNAL_EMOJIS` (360448), documentés par `receiving-and-responding.mdx:49` ; seule la valeur réelle, si Discord en envoie davantage, est à confirmer (UR-033) |
| `field:locale` | `locale`, `guild_locale` | ✅ | ✅ | `WithLocale` (locales Discord), `en-US` par défaut ; `guild_locale` = locale préférée de la guilde |
| `field:entitlements` | `entitlements` (SKUs de test) | 🟡 | ✅ | toujours `[]` jusqu'à M4-REST-09 |
| `field:authorizing_integration_owners` | guild install / user install | 🟡 | ✅ | installation de guilde seule (`{"0": guild_id}` ou `{"0": "0"}` en DM) ; installation utilisateur : M2-13 |
| `field:attachment_size_limit` | limite d'upload | ✅ | ✅ | constante 10 MiB (guilde sans boost) |
| `field:resolved` | users/members/roles/channels/messages/attachments | 🟡 | ✅ | slash : users, members partiels (+ `permissions`), roles, channels partiels (`permissions`, `app_permissions` ; sans `recipients`, absent de la liste des docs), attachments (`ephemeral: true`) ; champs facultatifs absents omis : à confirmer (UR-033) ; `messages` avec les commandes de message (M2-04) |
| `field:message` | message source (composants) | ⬜ | ⬜ | doit exister dans l'état |

## Types de commande & options

| Clé | Discord | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `option:1` | SUB_COMMAND | `SubCommand` | 🟡 | ✅ | interaction : `SlashCommand("cmd sub", …)`, options imbriquées (`options: []` si vide : à confirmer (UR-033)). Définition au registre : M2-07, M2-11 |
| `option:2` | SUB_COMMAND_GROUP | `SubCommandGroup` | 🟡 | ✅ | interaction : `SlashCommand("cmd group sub", …)`. Définition au registre : M2-07, M2-11 |
| `option:3` | STRING | `String` | 🟡 | ✅ | interaction : `WithString`, ≤ 6000 caractères. min/max length, choices : M2-11 |
| `option:4` | INTEGER | `Integer` | 🟡 | ✅ | interaction : `WithInteger`, bornes ±(2^53−1), nombre JSON. min/max value, choices : M2-11 |
| `option:5` | BOOLEAN | `Boolean` | 🟡 | ✅ | interaction : `WithBoolean`. Définition au registre : M2-07, M2-11 |
| `option:6` | USER | `User` | 🟡 | ✅ | interaction : `WithUser`, `resolved.users` + `members` partiels si membre. Définition au registre : M2-07, M2-11 |
| `option:7` | CHANNEL | `Channel` | 🟡 | ✅ | interaction : `WithChannel` (salon de la guilde, ou le DM lui-même : à confirmer (UR-033)), `resolved.channels`. `channel_types` : M2-11 |
| `option:8` | ROLE | `Role` | 🟡 | ✅ | interaction : `WithRole` (rôle de la guilde), `resolved.roles`. Définition au registre : M2-07, M2-11 |
| `option:9` | MENTIONABLE | `Mentionable` | 🟡 | ✅ | interaction : `WithMentionable`, résolu en utilisateur (+ membre) ou en rôle. Définition au registre : M2-07, M2-11 |
| `option:10` | NUMBER | `Double` | 🟡 | ✅ | interaction : `WithNumber`, double fini dans ±2^53. min/max value, choices : M2-11 |
| `option:11` | ATTACHMENT | `Attachment` | 🟡 | ✅ | interaction : `WithAttachment`, `resolved.attachments` (ID neuf par exécution, URL `ephemeral-attachments` fictive) ; CDN fake : aucun fichier servi |

## Callbacks

| Clé | Discord | NetCord (`InteractionCallbackType`) | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `callback:1` | PONG | `Pong` | 🟡 | ✅ | M2-02 : n'est permis que pour `PING` ; une commande qui répond `Pong` est refusée `50035` (code : hypothèse, PAR-ERR-01). Aucune requête `PING` publique (NetCord.Hosting y répond seul, M5-02). Refus prouvé par la route REST (`RestException` `50035` sur `type`) et par l'entrée inline (transport `Http`) |
| `callback:4` | CHANNEL_MESSAGE_WITH_SOURCE | `Message` | 🟡 | ✅ | M2-02 (ADR 0007 § 6) : vrai message de l'état, auteur le bot, type 20 (23 pour une commande de menu), `content`/`tts`/`embeds`/`allowed_mentions`/pièces jointes multipart lus comme un message, drapeaux limités à SUPPRESS_EMBEDS, EPHEMERAL, SUPPRESS_NOTIFICATIONS, IS_VOICE_MESSAGE, IS_COMPONENTS_V2 ; réponse vide ⇒ `50006` ; fait `MessageCreated`. Manque : composants et sondage acceptés mais non modélisés (`Response.Components` vide, `Callback.Data` les garde), `webhook_id`/`application_id`/`interaction_metadata` absents du message (M2-15). Prouvé par la route REST (204, message relisible par `GET …/messages/{id}`) et par l'entrée inline |
| `callback:5` | DEFERRED_CHANNEL_MESSAGE_WITH_SOURCE | `DeferredMessage` | 🟡 | ✅ | M2-02 : message vide avec `LOADING` (128), plus `EPHEMERAL` si demandé ; les autres drapeaux et le contenu sont ignorés (`receiving-and-responding.mdx:304` ; ignorer plutôt que refuser : hypothèse). Prouvé par la route REST et par l'entrée inline. M2-03 : complété par `PATCH @original` ou par le premier followup (`rule:followup-after-defer`) |
| `callback:6` | DEFERRED_UPDATE_MESSAGE | `DeferredModifyMessage` | 🟡 | ✅ | M2-02 : refusé `50035` hors composant et modal (prouvé sur une commande) ; le chemin accepté (acquitte, `Response` = message du composant) est codé mais ne peut être exercé qu'avec les requêtes de composant (M2-05) |
| `callback:7` | UPDATE_MESSAGE | `ModifyMessage` | 🟡 | ✅ | M2-02 : refusé `50035` hors composant et modal (prouvé) ; chemin accepté codé (édite le message du composant, `MessageEdited` ; message absent ⇒ `10008`, hypothèse) mais non exercé avant M2-05 |
| `callback:8` | APPLICATION_COMMAND_AUTOCOMPLETE_RESULT | `Autocomplete` | 🟡 | ✅ | M2-02 : lecteur prouvé (≤ 25 choix ⇒ sinon `50035`, `name` 1-100, valeur chaîne ≤ 6000 ou nombre, `name_localizations`) ; refusé `50035` hors autocomplétion (prouvé sur une commande) ; `AutocompleteChoices` (`ApplicationCommandOptionChoice` NetCord) rempli quand une autocomplétion existera (M2-04). **Contradiction spec ↔ docs** : la spec (`ApplicationCommandOptionStringChoice.value`, `maxLength` 6000) autorise 6000 caractères par valeur chaîne, les docs 100 (`application-commands.mdx:155`, « up to 100 characters if string ») ; le fake suit la spec, plus permissive, pour ne pas refuser à tort une réponse que Discord accepterait (à confirmer, point utilisateur) |
| `callback:9` | MODAL | `Modal` | 🟡 | ✅ | M2-02 : `Modal` (`custom_id` 1-100, `title` 1-45, `components` 1-40 selon la spec, JSON détaché non modélisé), sans message ; refusé sur une soumission de modal et une autocomplétion (matrice prouvée au niveau de l'état). Soumission du modal affiché : M2-05. **Contradiction spec ↔ docs** : la spec (`ModalInteractionCallbackRequestData.components`, `maxItems` 40) accepte 40 composants, les docs 1 à 5 (`receiving-and-responding.mdx:322`) ; le fake suit la spec, plus permissive (à confirmer, point utilisateur) |
| `callback:10` | PREMIUM_REQUIRED (déprécié) | — | ➖ | ➖ | Déprécié côté Discord, absent de NetCord @bb5f4e13 |
| `callback:12` | LAUNCH_ACTIVITY | `LaunchActivity` | 🟡 | ✅ | M2-02 : acquitte sans message ni fait, accepté hors autocomplétion (portée : hypothèse, PAR-ERR-01) ; ID d'instance déterministe `i-{interaction_id}-activity` prêt pour `with_response` |
| `callback:with_response` | `?with_response=true` → `InteractionCallbackResponse` | `SendResponseAsync(withResponse: true)` | 🟡 | ✅ | M2-02 : route REST, query booléenne (`True`/`true`/`1`, sinon `50035` `BOOLEAN_TYPE_CONVERT` « Must be either true or false. », extrapolé de `with_counts` observé sur `GET /guilds/{guild_id}` le 2026-12-03, UR-004 2ᵉ exécution, PAR-ERR-03F) ⇒ 200 et `InteractionCallbackResponse` (`interaction` avec `response_message_id`, `response_message_loading`, `response_message_ephemeral`), sinon 204. `resource` seulement pour 4 et 7 (message) et 12 (`activity_instance`, ID `i-{interaction_id}-activity`), comme le schéma de la spec : prouvé pour 4 (via NetCord) et 5 (sans `resource`, corps envoyé à la main) ; 7 attend les composants (M2-05), 12 non testé par la route. Piège NetCord : `InteractionCallbackResponseResource` déréférence `resource` sans garde, donc `withResponse: true` sur un callback 1, 5, 6, 8 ou 9 lève `NullReferenceException` si Discord omet `resource` comme le dit la spec (à confirmer, point utilisateur). Transport `Http` : `null`, comme NetCord.Hosting |

## Règles de cycle de vie

| Clé | Règle | Fake | Tests | Notes |
| --- | --- | --- | --- | --- |
| `rule:single-ack` | 2e callback initial ⇒ `40060 Interaction has already been acknowledged` | 🟡 | ✅ | M2-02 : règle de la mutation d'état (prouvée par `RespondToInteraction`), ordre existence → délai → acquittement → type ; en transport `Http`, une seconde réponse inline lève `InvalidOperationException` sans tentative (ADR 0007 § 3). Prouvé aussi par la route REST (second `SendResponseAsync` ⇒ `RestException` `40060`, première réponse conservée) et par l'entrée inline après une réponse REST (refus tracé sans exception). Statut 400 : hypothèse (PAR-ERR-01) |
| `rule:token-15min` | token webhook valable 15 min ⇒ `50027 Invalid Webhook Token` | 🟡 | ✅ | M2-03 (ADR 0007 § 5) : sur les sept routes à jeton `/webhooks/{webhook_id}/{webhook_token}…`, `Δ` = horloge du fake − création, **borne exclusive** (15 min exactement ⇒ refus ; 15 min − 1 ms accepté), comparé et jamais attendu, avant le contrôle de la réponse initiale ; un jeton **jamais émis** rend aussi `50027` (hypothèse : fauxcord rend `10015`). Statut 401 et code de l'expiration : observés, non documentés (PAR-ERR-01). Le callback garde sa règle de 3 s (`10062`) |
| `rule:3s-deadline` | callback après 3 s ⇒ `10062 Unknown interaction` | 🟡 | ✅ | M2-02 : toujours actif, **comparé** et jamais attendu (ADR 0007 § 5) : `Δ` = horloge du fake − création, borne exclusive (3 s exactement ⇒ refus) ; avec l'horloge figée par défaut `Δ` vaut 0. Refus lisible dans `RejectedCallbacks` (`Elapsed` = `Δ` comparé). Prouvé par la route REST (`RestException` `10062`, `Elapsed` dans `RejectedCallbacks`) et par l'entrée inline. Statut 404 et code : hypothèse corroborée par fauxcord (PAR-ERR-01) |
| `rule:original-response` | GET/PATCH/DELETE `@original` | 🟡 | ✅ | M2-03 : routes `/webhooks/{webhook_id}/{webhook_token}/messages/@original` (et `…/messages/{message_id}` avec l'ID de la réponse) quand `webhook_id` = application ; lecture **éphémère comprise**, édition sur place (l'état éphémère ne change jamais), `LOADING` retiré, `MessageEdited` ; suppression ⇒ `MessageDeleted` (avec `IsEphemeral`), `Response` vaut `null`. Ordre : `10015` (webhook non application) → `50027` → `10015` (sans réponse initiale) → `10008` (callback 8/9/12, message supprimé ou parti avec son salon : **hypothèse UR-043**, PAR-ERR-06) ; édition vidant le message ⇒ `50006`. Corps lus avec les règles des routes de messages (**hypothèse UR-042**). Manque : `webhook_id`/`interaction_metadata` du message (M2-15), réponse originale d'un composant (6/7, M2-05) |
| `rule:followups` | followups `POST /webhooks/{application_id}/{token}` + edit/delete | 🟡 | ✅ | M2-03 : `POST /webhooks/{webhook_id}/{webhook_token}` crée un message du bot dans le salon de l'interaction (type de la réponse originale, 20 : **hypothèse**), lisible par les routes de salon sauf s'il est **éphémère** (rangé hors du salon, amendement 07B § 1) ; listé dans `InteractionResult.Followups` (ordre de création, messages existants seulement) ; `GET`/`PATCH`/`DELETE …/messages/{message_id}` n'agissent que sur les messages **de cette interaction** (sinon `10008`, amendement 07B § 2). `wait` toujours vrai (200 + message) ; `thread_id`, `username`, `avatar_url` ignorés (hypothèse ADR 0007 § 5). Adhésion du bot non contrôlée : bot retiré par le seed ⇒ followup accepté (amendement 04F). Salon disparu ⇒ `10003` (**hypothèse UR-043**). Manque : limite de 5 followups des installations utilisateur (M2-13), webhooks ordinaires (M4-REST-02) |
| `rule:followup-after-defer` | après `DEFERRED_CHANNEL_MESSAGE_WITH_SOURCE`, le premier followup édite le message en attente, puis `PATCH @original` complète | 🟡 | ✅ | M2-03 (`receiving-and-responding.mdx:479`) : tant que la réponse d'un callback 5 porte `LOADING`, le followup l'édite (retire `LOADING`, **drapeau éphémère ignoré**, rien n'est créé ni listé dans `Followups`) ; une fois complétée (par ce followup ou par `PATCH @original`), un followup crée un message. Salon disparu ⇒ `10003` avant ce cas. Comportement déprécié chez Discord, reproduit tel quel |
| `rule:unacked-token` | route à jeton avant la réponse initiale ⇒ `10015 Unknown Webhook` | 🟡 | ✅ | M2-03 (ADR 0007 § 5) : followup, `@original` et `…/messages/{message_id}` d'une interaction sans réponse initiale acceptée ⇒ **404 `10015`**, après le contrôle du jeton. Observé, non documenté ; fauxcord accepte la requête (PAR-ERR-01) |
| `rule:ephemeral` | flag 64 : invisible pour les autres, non relisible par REST bot | 🟡 | ✅ | M2-02 (ADR 0007 § 6) : la réponse éphémère est un message de l'état gardé **hors du salon** (`10008` par `GET …/messages/{id}`, absente de la liste, `last_message_id` inchangé), lisible dans `InteractionResult.Response` ; son fait `MessageCreated` porte le drapeau 64 et M3-03 devra le filtrer. Lecture par les routes à jeton : M2-03. Absence de dispatch : hypothèse (PAR-ERR-01). **M2-16** (amendement 07B § 3) : l'éphémère **part avec son salon**, comme tout message (une seule fonction de retrait de salon vide les deux dictionnaires de messages dans le même commit, aucun fait par message ; `Response` d'une interaction dont le salon a disparu vaut `null`, l'interaction reste) ; un DM 1:1 « fermé » ne purge rien ; supprimer une catégorie ne purge pas ses enfants. Sort de l'éphémère à la suppression du salon : choix du fake (UR-040), **à confirmer** (PAR-ERR-06). **M2-03** : lecture, édition et suppression d'un éphémère par les routes à jeton de son interaction ; followup éphémère rangé lui aussi hors du salon ; `MessageDeleted` porte `IsEphemeral` pour que M3-03 le mette en forme (intent `DIRECT_MESSAGES`, sans `guild_id`, amendement 07B § 2 : à faire en M3-03/PAR-GW-04) ; routes à jeton après la purge : `10008` (messages) et `10003` (followup), **hypothèse UR-043** |
| `rule:modal-origin` | modal seulement depuis commande/composant | 🟡 | ✅ | M2-02 : matrice des types permis par type d'interaction (`receiving-and-responding.mdx:266-282`) : 9 refusé pour une soumission de modal, un `PING` et une autocomplétion (`50035`, hypothèse) ; prouvée au niveau de l'état, faute de requêtes de modal et d'autocomplétion (M2-04, M2-05) |
| `rule:rejected-callbacks` | réponses initiales refusées observables par le test (`InteractionResult.RejectedCallbacks`), dans l'ordre, une fois chacune ; `Callback.Entry` dit par où la réponse acceptée est arrivée | 🟡 | ✅ | Observation du fake, sans équivalent Discord (ADR 0007, amendement 07B § 5 et § 6). M2-16 : liste gardée **dans l'état** avec l'interaction, écrite par celui qui refuse (mutation d'état pour `10062`/`40060`/type interdit/`10003`/`10008` avec le `Δ` comparé ; pipeline REST à l'étape 6, avant le journal, pour la validation et les interceptions ; entrée inline pour sa validation). **M2-17** : `RejectedCallbacks` est la copie de cette seule liste, lue dans la même prise de verrou que `Callback`/`Response`/`Modal`/`AutocompleteChoices`, sans journal ni horloge ; statut et code d'un refus d'état tirés de la raison par la table de la réponse REST ; ordre des ajouts, entrées REST et inline mêlées (prouvé pour les quatre sources : validation, interception, règle d'état, inline) ; toute requête de callback refusée du journal a son refus ; le type d'une tentative refusée est lu avec indulgence (`InteractionCallbackPeek`, multipart compris) par les deux entrées ; rien n'est gardé pour une interaction inconnue ; aucune source de `Rest/` ni de `Gateway/` ne lit la liste (garde d'architecture). `Callback.Entry` public : `Rest` ou `Inline`, indépendant du transport. `GetResult`/`WaitForAsync` publics depuis M2-03 (ligne `harness:interaction-result`). Manque : `InteractionResult.Requests` et réveil par le journal (M2-03B). Statuts et codes des refus : hypothèses (PAR-ERR-01) |

## Composants (`ComponentType`)

| Clé | Discord | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `component:1` | Action Row | `ActionRow` | ⬜ | ⬜ | |
| `component:2` | Button | `Button` | ⬜ | ⬜ | styles, link/premium |
| `component:3` | String Select | `StringMenu` | ⬜ | ⬜ | |
| `component:4` | Text Input | `TextInput` | ⬜ | ⬜ | modal |
| `component:5` | User Select | `UserMenu` | ⬜ | ⬜ | |
| `component:6` | Role Select | `RoleMenu` | ⬜ | ⬜ | |
| `component:7` | Mentionable Select | `MentionableMenu` | ⬜ | ⬜ | |
| `component:8` | Channel Select | `ChannelMenu` | ⬜ | ⬜ | |
| `component:9` | Section | `Section` | ⬜ | ⬜ | V2 |
| `component:10` | Text Display | `TextDisplay` | ⬜ | ⬜ | V2 |
| `component:11` | Thumbnail | `Thumbnail` | ⬜ | ⬜ | V2 |
| `component:12` | Media Gallery | `MediaGallery` | ⬜ | ⬜ | V2 |
| `component:13` | File | `File` | ⬜ | ⬜ | V2, `attachment://` |
| `component:14` | Separator | `Separator` | ⬜ | ⬜ | V2 |
| `component:16` | Content Inventory Entry (non documenté) | `ContentInventoryEntry` | ➖ | ➖ | Absent de discord-api-docs @62ab2d50 |
| `component:17` | Container | `Container` | ⬜ | ⬜ | V2 |
| `component:18` | Label | `Label` | ⬜ | ⬜ | modal |
| `component:19` | File Upload | `FileUpload` | ⬜ | ⬜ | modal |
| `component:21` | Radio Group | `RadioGroup` | ⬜ | ⬜ | modal |
| `component:22` | Checkbox Group | `CheckboxGroup` | ⬜ | ⬜ | modal |
| `component:23` | Checkbox | `Checkbox` | ⬜ | ⬜ | modal |
| `component:validation` | limites (5 rows, 5 boutons/row, 40 composants V2, `custom_id` ≤ 100…) ⇒ `50035` | — | ⬜ | ⬜ | |

## Harnais NetCord.Services / Hosting

| Clé | Cible | Fake | Tests | Notes |
| --- | --- | --- | --- | --- |
| `harness:direct-gateway-transport` | voie directe, transport `Gateway` : `request.ExecuteAsync(handler)`, réponse initiale par `POST /interactions/{interaction_id}/{interaction_token}/callback` | 🟡 | ✅ | M2-01 : la réponse part bien en REST. M2-02 : la route de callback est enregistrée ; la réponse est acceptée (204, ou 200 avec `withResponse`) et se lit dans `InteractionResult` (`Callback.Entry` = `Rest`, `Response`) ; un refus lève la `RestException` de Discord (`10062`, `40060`, `50035`, `50006`) et figure dans `RejectedCallbacks`, interceptions comprises. Manque : `Interaction.Guild` (M2-10) |
| `harness:direct-http-transport` | voie directe, transport `Http` : réponse inline, `null` même avec `withResponse`, seconde réponse ⇒ `InvalidOperationException` | 🟡 | ✅ | M2-02 : l'entrée inline applique le même lecteur (`InteractionCallbackValidators`) et la même mutation d'état que la route REST, sans journal ; un refus n'est jamais signalé au bot et se lit dans `RejectedCallbacks` (entrée `Inline`). M2-17 : l'entrée inline écrit elle-même ses refus de validation dans l'état (`RecordInteractionCallbackRefusal`), à leur place parmi les refus REST ; une réponse REST d'un bot HTTP se lit `Callback.Entry` = `Rest`. Manque : la voie HTTP signée (M5-02) |
| `harness:interaction-result` | `InteractionResult` (photographie : `Callback`, `Response`, `Followups`, `Modal`, `AutocompleteChoices`, `RejectedCallbacks`, `Requests`), `discord.Interactions.GetResult(id)` et `WaitForAsync(id, condition, ct)` | 🟡 | ✅ | M2-03 (ADR 0007 § 4) : `GetResult` et `WaitForAsync` **publics** ; `Followups` = followups existants, ordre de création. `WaitForAsync` réévalue la condition après chaque changement observable : réponse initiale acceptée ou refusée, refus gardé, retrait du salon, et **tout fait sur un message de l'interaction** (réponse originale ou followup), qu'il vienne d'une route à jeton ou d'une route de salon (`PATCH`/`DELETE` de message, suppression en masse, réactions, pin ; la purge d'un ban ne touche jamais un message du bot). Signal armé sous le verrou de la photographie qu'il suit, levé sous le verrou du commit avec `RunContinuationsAsynchronously` (aucun waiter n'est exécuté par le changement). ID non attribué ⇒ `InvalidOperationException` ; fake fermé, ou fermé pendant l'attente ⇒ `ObjectDisposedException` (l'attente reprend toujours sur le pool, jamais dans `DisposeAsync` ni dans le `Cancel()` du jeton du test, amendement 07C) ; aucune garde de temps (jeton du test). Manque : `Requests` (requêtes du journal rattachées) et réveil par le journal : **le rattachement exige un crochet du pipeline REST à l'étape 6** (jetons masqués dans le journal ; `Rest/RestPipeline.cs`, `RestAttempt.cs`, `RestJournal.cs` hors périmètre de M2-03) ⇒ M2-03B |
| `harness:application-commands-registration` | `ApplicationCommandServiceManager.RegisterCommandsAsync(rest, applicationId, guildId?)` contre le fake : un seul `PUT` (global, ou dans une guilde) sur le registre de commandes | 🟡 | ✅ | M2-07 : testé avec le vrai `ApplicationCommandServiceManager` et un module `ApplicationCommandModule` (slash, user, message) : une requête `PUT /applications/{application_id}[/guilds/{guild_id}]/commands`, `id` rendus dans l'ordre des commandes du service, relecture par `GET`. Le harnais `discord.Services()` (M2-12) n'existe pas encore : l'enregistrement est piloté à la main. Hypothèses du `PUT` : voir `rest.md` |
| `services:application-commands` | `ApplicationCommandService<TContext>` (Gateway et Http contexts) | ⬜ | ⬜ | |
| `services:register-commands` | `CreateCommandsAsync` ⇒ `PUT /applications/{id}/commands` cohérent | ⬜ | ⬜ | |
| `services:autocomplete` | `IAutocompleteProvider` via `AutocompleteInteraction` | ⬜ | ⬜ | |
| `services:component-interactions` | `ComponentInteractionService<TContext>` (boutons, menus, modals) | ⬜ | ⬜ | |
| `services:text-commands` | `CommandService<TContext>` via `MESSAGE_CREATE` | ⬜ | ⬜ | |
| `services:minimal-api` | `host.AddSlashCommand(...)` (NetCord.Hosting.Services) | ⬜ | ⬜ | |
| `hosting:gateway` | `UseDiscordGateway()` branché sur le fake | ⬜ | ⬜ | |
| `hosting:sharded` | `UseDiscordShards()` | ⬜ | ⬜ | |
| `hosting:http-interactions` | `UseHttpInteractions()` + POST signé Ed25519 | ⬜ | ⬜ | |
| `hosting:webhook-events` | Webhook events HTTP (`APPLICATION_AUTHORIZED`, `ENTITLEMENT_CREATE`…) | ⬜ | ⬜ | `IWebhookHandler` |
