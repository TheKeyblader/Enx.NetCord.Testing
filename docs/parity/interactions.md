# Parité Interactions

<!-- Baseline 2026-11-25 : discord-api-docs@62ab2d50 (developers/interactions/*.mdx, developers/components/reference.mdx) et NetCord@bb5f4e13 (InteractionType.cs, ApplicationCommandType.cs, ApplicationCommandOptionType.cs, Rest/InteractionCallbackType.cs, Components/ComponentType.cs, *Interaction.cs, NetCord.Services). Maintenue par les agents (skill discord-parity). -->

Progression `Fake` (hors ➖) : ✅ **2** · 🟡 **21** · ⬜ **60** · ⛔ **0** — ➖ **2**

Légende — `NetCord` : type/classe NetCord correspondant (vide ⇒ non supporté). `Fake` : ⬜ · 🟡 · ✅ · ➖ · ⛔. `Tests` : ⬜ / ✅ (`[Parity("<clé>")]`).

## Types d'interaction

| Clé | Discord | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `interaction:1` | PING | `PingInteraction` | ⬜ | ⬜ | HTTP uniquement (Hosting) |
| `interaction:2/chat_input` | APPLICATION_COMMAND · CHAT_INPUT (1) | `SlashCommandInteraction` | 🟡 | ✅ | M2-01 : `discord.Interactions.SlashCommand(…)`, voie directe (ADR 0007), payload unique lu par `Interaction.CreateFromJson` ; refus local hors d'une guilde du bot (04B § 4). Manque : capture des callbacks (M2-02), validation contre le registre (M2-11), voies Gateway (M3-08) et HTTP (M5-02) |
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
| `callback:1` | PONG | `Pong` | ⬜ | ⬜ | |
| `callback:4` | CHANNEL_MESSAGE_WITH_SOURCE | `Message` | ⬜ | ⬜ | crée le message (flags EPHEMERAL, IS_COMPONENTS_V2) |
| `callback:5` | DEFERRED_CHANNEL_MESSAGE_WITH_SOURCE | `DeferredMessage` | ⬜ | ⬜ | |
| `callback:6` | DEFERRED_UPDATE_MESSAGE | `DeferredModifyMessage` | ⬜ | ⬜ | composants uniquement |
| `callback:7` | UPDATE_MESSAGE | `ModifyMessage` | ⬜ | ⬜ | composants uniquement |
| `callback:8` | APPLICATION_COMMAND_AUTOCOMPLETE_RESULT | `Autocomplete` | ⬜ | ⬜ | ≤ 25 choix |
| `callback:9` | MODAL | `Modal` | ⬜ | ⬜ | interdit en réponse à modal/autocomplete |
| `callback:10` | PREMIUM_REQUIRED (déprécié) | — | ➖ | ➖ | Déprécié côté Discord, absent de NetCord @bb5f4e13 |
| `callback:12` | LAUNCH_ACTIVITY | `LaunchActivity` | ⬜ | ⬜ | enregistrement seulement |
| `callback:with_response` | `?with_response=true` → `InteractionCallbackResponse` | `SendResponseAsync(withResponse: true)` | ⬜ | ⬜ | |

## Règles de cycle de vie

| Clé | Règle | Fake | Tests | Notes |
| --- | --- | --- | --- | --- |
| `rule:single-ack` | 2e callback initial ⇒ `40060 Interaction has already been acknowledged` | ⬜ | ⬜ | |
| `rule:token-15min` | token webhook valable 15 min ⇒ `50027 Invalid Webhook Token` | ⬜ | ⬜ | `TimeProvider` |
| `rule:3s-deadline` | callback après 3 s ⇒ `10062 Unknown interaction` (opt-in) | ⬜ | ⬜ | désactivé par défaut |
| `rule:original-response` | GET/PATCH/DELETE `@original` | ⬜ | ⬜ | cf. rest.md `/webhooks/{application_id}/{interaction_token}/messages/@original` |
| `rule:followups` | followups `POST /webhooks/{application_id}/{token}` + edit/delete | ⬜ | ⬜ | |
| `rule:ephemeral` | flag 64 : invisible pour les autres, non relisible par REST bot | ⬜ | ⬜ | |
| `rule:modal-origin` | modal seulement depuis commande/composant | ⬜ | ⬜ | |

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
| `harness:direct-gateway-transport` | voie directe, transport `Gateway` : `request.ExecuteAsync(handler)`, réponse initiale par `POST /interactions/{interaction_id}/{interaction_token}/callback` | 🟡 | ✅ | M2-01 : la réponse part bien en REST ; la route de callback n'est pas implémentée avant M2-02 (404 code `0` en mode `Lenient`) |
| `harness:direct-http-transport` | voie directe, transport `Http` : réponse inline, `null` même avec `withResponse`, seconde réponse ⇒ `InvalidOperationException` | 🟡 | ✅ | M2-01 : contrat du delegate tenu ; l'entrée inline qui capture la réponse relève de M2-02 |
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
