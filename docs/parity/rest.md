# Parité REST

<!-- Baseline générée le 2026-11-25 depuis discord-api-spec@65423001 et NetCord@bb5f4e13 (voir sources.md). Les agents maintiennent ensuite les colonnes Fake/Tests/Notes à la main (skill discord-parity). -->

Opérations de la spec : **250** · exposées par `RestClient` NetCord : **189** · routes NetCord hors spec : **8**

Progression `Fake` (hors ➖) : ✅ **2** · 🟡 **69** · ⬜ **125** · ⛔ **0** — ➖ **62**

Légende — `NetCord` : méthode(s) de `RestClient` (vide ⇒ non exposé ⇒ ➖ sauf besoin justifié). `Fake` : ⬜ à faire · 🟡 partiel · ✅ fait · ➖ hors périmètre · ⛔ bloqué. `Tests` : ⬜ / ✅ (test `[Parity("METHOD /path")]`). `Notes` : ce qui manque, liens ADR/tâches.

## /applications

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/applications/@me` | get_my_application | `GetCurrentApplicationAsync` | ⬜ | ⬜ | |
| PATCH | `/applications/@me` | update_my_application | `ModifyCurrentApplicationAsync` | ⬜ | ⬜ | |
| GET | `/applications/{application_id}` | get_application |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| PATCH | `/applications/{application_id}` | update_application |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/applications/{application_id}/activity-instances/{instance_id}` | applications_get_activity_instance |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| POST | `/applications/{application_id}/attachment` | upload_application_attachment |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/applications/{application_id}/commands` | list_application_commands | `GetGlobalApplicationCommandsAsync` | 🟡 | ✅ | M2-07 : les commandes globales de l'application, dans l'ordre de la liste (création, ou ordre du dernier `PUT`), sans les commandes de guilde ; `[]` sans commande. `application_id` autre que celui du bot ⇒ 403 `50001` (reprise de fauxcord, **hypothèse, à confirmer (UR-048)**). Un appel sans `Authorization` ⇒ 401. **Manque** : `with_localizations` est ignorée (jamais de `name_localized`/`description_localized`, les dictionnaires `*_localizations` sont toujours rendus quand ils existent) |
| POST | `/applications/{application_id}/commands` | create_application_command | `CreateGlobalApplicationCommandAsync` | 🟡 | ✅ | M2-07 : **upsert documenté**. Une commande de même type et de même nom (comparaison exacte, **hypothèse** pour les noms mixtes des commandes contextuelles) est remplacée : 200, même `id`, `version` nouvelle **seulement si la définition change** ; sinon 201, `id` et `version` alloués par le générateur. Types 1 à 4 (slash, user, message, entry point ; `handler` 1 par défaut pour le type 4, ignoré ailleurs) ; défauts rendus : `dm_permission: true`, `contexts: [0, 1, 2]`, `integration_types: [0]`, `nsfw: false`, `default_member_permissions: null` ; `description` vide et `options` ignorées hors slash. Validation `50035` complète (voir `errors.md`) ; limite de 100/15/15/1 commandes par type ⇒ `30032` (création seulement, **statut hypothèse**). **Manque** : taille cumulée de 8000 caractères, `*_localized`, `min_value` > `max_value`, valeurs de `channel_types`, limite quotidienne de 200 créations par guilde |
| PUT | `/applications/{application_id}/commands` | bulk_set_application_commands | `BulkOverwriteGlobalApplicationCommandsAsync` | 🟡 | ✅ | M2-07 : remplace **tout** le registre global, rend les commandes **dans l'ordre reçu** (c'est aussi l'ordre des lectures suivantes). L'association se fait en deux passes (d'abord par `id`, puis par type et nom parmi les commandes non revendiquées), donc ne dépend pas de l'ordre des entrées : une entrée garde l'`id` de la commande qu'elle désigne par `id` (renommage possible) sinon de celle de même type et nom ; un `id` qui désigne une commande **d'un autre type** n'associe rien (une commande ne change jamais de type : l'entrée se rabat sur le type et le nom, sinon elle est créée ; **hypothèse, à confirmer, UR-048**). Un `PUT` identique, à ordre égal, ne change rien ; un simple réordonnancement publie un fait interne `ApplicationCommandUpdated` par commande dont le rang change (ADR 0003) ; les autres sont créées, une commande non nommée est supprimée avec ses permissions ; `version` conservée si la définition ne change pas. Contrôle de toute la liste avant écriture : 130 entrées au plus, pas deux entrées de même type et nom ni de même `id` (`50035` indexé `N.name`), limites par type (`30032`). Corps `null` = liste vide. Appelé tel quel par `ApplicationCommandServiceManager.RegisterCommandsAsync` (testé). Mêmes manques que `POST` ; **hypothèses** : forme des erreurs de doublon (`APPLICATION_COMMAND_NAME_ALREADY_EXISTS` sur `N.name`), rejet de deux `id` identiques |
| DELETE | `/applications/{application_id}/commands/{command_id}` | delete_application_command | `DeleteGlobalApplicationCommandAsync` | 🟡 | ✅ | M2-07 : **à confirmer (UR-048, `application_id` étranger ⇒ 403 `50001`, repris de fauxcord)**. `50035` structurel d'abord (IDs de la route). 204 ; la commande et ses permissions disparaissent, `10063` ensuite et pour un ID inconnu ou **de guilde** (la portée de la route compte). Une interaction qui l'invoque ensuite retombe sur un `data.id` ad hoc |
| GET | `/applications/{application_id}/commands/{command_id}` | get_application_command | `GetGlobalApplicationCommandAsync` | 🟡 | ✅ | M2-07 : **à confirmer (UR-048, `application_id` étranger ⇒ 403 `50001`, repris de fauxcord)**. `50035` structurel d'abord (IDs de la route). La commande avec ses options (sous-commandes, groupes, choix, bornes, `channel_types`, `file_types`, localisations), `10063` si elle n'existe pas dans la portée globale |
| PATCH | `/applications/{application_id}/commands/{command_id}` | update_application_command | `ModifyGlobalApplicationCommandAsync` | 🟡 | ✅ | M2-07 : tout champ envoyé remplace entièrement l'ancien ; `null` efface `name_localizations`, `description_localizations`, `options` et `default_member_permissions` (NetCord n'envoie jamais `null` : testé à la main), `null` ailleurs = inchangé (**hypothèse**). `version` nouvelle seulement si la définition change. Ce qui dépend du type est jugé par l'état (donc après `Intercept`, un seul refus rendu) : motif du nom (`STRING_TYPE_REGEX`), nom déjà pris (`APPLICATION_COMMAND_NAME_ALREADY_EXISTS`), description 1-100 pour slash et entry point, **ignorée** pour user/message, `options` ignorées hors slash. Renommer supprime les permissions de la commande (doc de `application-commands.mdx`). `10063`. Mêmes manques que `POST` ; `type` n'est pas modifiable |
| GET | `/applications/{application_id}/emojis` | list_application_emojis | `GetApplicationEmojisAsync` | ⬜ | ⬜ | |
| POST | `/applications/{application_id}/emojis` | create_application_emoji | `CreateApplicationEmojiAsync` | ⬜ | ⬜ | |
| DELETE | `/applications/{application_id}/emojis/{emoji_id}` | delete_application_emoji | `DeleteApplicationEmojiAsync` | ⬜ | ⬜ | |
| GET | `/applications/{application_id}/emojis/{emoji_id}` | get_application_emoji | `GetApplicationEmojiAsync` | ⬜ | ⬜ | |
| PATCH | `/applications/{application_id}/emojis/{emoji_id}` | update_application_emoji | `ModifyApplicationEmojiAsync` | ⬜ | ⬜ | |
| GET | `/applications/{application_id}/entitlements` | get_entitlements | `GetEntitlementsAsync` | ⬜ | ⬜ | |
| POST | `/applications/{application_id}/entitlements` | create_entitlement | `CreateTestEntitlementAsync` | ⬜ | ⬜ | |
| DELETE | `/applications/{application_id}/entitlements/{entitlement_id}` | delete_entitlement | `DeleteTestEntitlementAsync` | ⬜ | ⬜ | |
| GET | `/applications/{application_id}/entitlements/{entitlement_id}` | get_entitlement | `GetEntitlementAsync` | ⬜ | ⬜ | |
| POST | `/applications/{application_id}/entitlements/{entitlement_id}/consume` | consume_entitlement | `ConsumeEntitlementAsync` | ⬜ | ⬜ | |
| GET | `/applications/{application_id}/guilds/{guild_id}/commands` | list_guild_application_commands | `GetGuildApplicationCommandsAsync` | 🟡 | ✅ | M2-07 : les commandes de cette guilde seulement, rendues avec `guild_id`. Visibilité (ADR 0004, amendement 04B) : guilde inconnue ⇒ 404 `10004`, guilde dont le bot n'est pas membre ⇒ 403 `50001` (comme les sous-ressources de guilde, **hypothèse héritée d'UR-001**). Même manque que la liste globale (`with_localizations`) |
| POST | `/applications/{application_id}/guilds/{guild_id}/commands` | create_guild_application_command | `CreateGuildApplicationCommandAsync` | 🟡 | ✅ | M2-07 : comme la création globale (201/200, `version`, validation), dans la portée de la guilde : un nom peut exister en global **et** en guilde, deux commandes de même type et nom dans la même guilde sont une seule. Pas de `PRIMARY_ENTRY_POINT` dans une guilde (docs) : `type` 4 ⇒ `50035` `BASE_TYPE_CHOICES` « Value must be one of (1, 2, 3). » (**hypothèse**) ; limites par type de la guilde (`30032`). `50035` structurel d'abord, puis `10004`/`50001` (**à confirmer, UR-001 ; UR-048 pour un `application_id` étranger**). Mêmes manques que la création globale ; `dm_permission`, `contexts` et `integration_types` sont acceptés et rendus (la doc les réserve aux commandes globales, aucun refus) |
| PUT | `/applications/{application_id}/guilds/{guild_id}/commands` | bulk_set_guild_application_commands | `BulkOverwriteGuildApplicationCommandsAsync` | 🟡 | ✅ | M2-07 : comme le `PUT` global dans la portée de la guilde (ordre reçu, `id` conservés, suppression des absentes, liste contrôlée avant écriture) ; les commandes globales ne sont pas touchées. `50035` structurel d'abord (IDs, corps), puis `10004`/`50001` (**à confirmer, UR-001 ; UR-048 pour un `application_id` étranger**). `ApplicationCommandServiceManager.RegisterCommandsAsync(…, guildId)` fait ce seul `PUT` (testé) |
| GET | `/applications/{application_id}/guilds/{guild_id}/commands/permissions` | list_guild_application_command_permissions | `GetApplicationCommandsGuildPermissionsAsync` | 🟡 | ✅ | M2-07 : **à confirmer (UR-001, `10004`/`50001` sur une route de commandes de guilde ; UR-048, `application_id` étranger ⇒ 403 `50001`)**. `50035` structurel d'abord, puis `10004`/`50001`. Une entrée par commande qui a des overwrites dans cette guilde (par ID de commande), `[]` sinon ; `10004`/`50001`. Les overwrites ne s'obtiennent que par l'opération d'état `SetCommandPermissions` (test) : le `PUT` REST est refusé aux bots, voir plus bas |
| DELETE | `/applications/{application_id}/guilds/{guild_id}/commands/{command_id}` | delete_guild_application_command | `DeleteGuildApplicationCommandAsync` | 🟡 | ✅ | M2-07 : **à confirmer (UR-001, `10004`/`50001` sur une route de commandes de guilde ; UR-048, `application_id` étranger ⇒ 403 `50001`)**. `50035` structurel d'abord, puis `10004`/`50001`. 204, ne touche pas la commande globale de même nom ; `10063` (y compris pour l'ID d'une commande globale), `10004`, `50001` |
| GET | `/applications/{application_id}/guilds/{guild_id}/commands/{command_id}` | get_guild_application_command | `GetGuildApplicationCommandAsync` | 🟡 | ✅ | M2-07 : **à confirmer (UR-001, `10004`/`50001` sur une route de commandes de guilde ; UR-048, `application_id` étranger ⇒ 403 `50001`)**. `50035` structurel d'abord, puis `10004`/`50001`. La commande de la guilde avec `guild_id` ; `10063` si elle n'est pas de cette guilde (une commande globale aussi), `10004`, `50001` |
| PATCH | `/applications/{application_id}/guilds/{guild_id}/commands/{command_id}` | update_guild_application_command | `ModifyGuildApplicationCommandAsync` | 🟡 | ✅ | M2-07 : comme le `PATCH` global (champs remplacés, `version`, refus d'état), dans la portée de la guilde ; `10063`, `10004`, `50001`. Mêmes manques que `POST` |
| GET | `/applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions` | get_guild_application_command_permissions | `GetApplicationCommandGuildPermissionsAsync` | 🟡 | ✅ | M2-07 : les overwrites de la commande dans la guilde (`id` de la commande, `application_id`, `guild_id`, `permissions` dans l'ordre posé). La commande peut être de la guilde, **globale**, ou l'ID de l'application (« toutes les commandes sans overwrite », `application-commands.mdx`). Une commande sans overwrite rend **200 et `permissions: []`** (comportement que fauxcord attribue à Discord), pas `10066` : **à confirmer** (voir `errors.md`, `10066`). `10063` pour une commande inconnue, `10004`, `50001` |
| PUT | `/applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions` | set_guild_application_command_permissions | `OverwriteApplicationCommandGuildPermissionsAsync` | 🟡 | ✅ | M2-07 : **aucun chemin de succès**. `application-commands.mdx` : cette route exige un jeton Bearer (`applications.commands.permissions.update`) d'un utilisateur et « authenticating with a bot token will result in an error » ; la spec liste pourtant `BotToken`. Le fake n'a pas d'OAuth2 (non-objectif de `vision.md`) : après la validation des IDs de la route (`50035`), il répond **403 `20001` « Bots cannot use this endpoint »** à tout appelant (hypothèse sur le code et le statut, à confirmer), sans lire le corps ni changer l'état. Un test arrange les overwrites par `SetCommandPermissions` (≤ 100, publie `CommandPermissionsUpdated`, futur `APPLICATION_COMMAND_PERMISSIONS_UPDATE`, voir `gateway.md`). **Manque** : le succès avec un jeton Bearer (validation du corps `permissions`, `50035`) |
| GET | `/applications/{application_id}/role-connections/metadata` | get_application_role_connections_metadata | `GetApplicationRoleConnectionMetadataRecordsAsync` | ⬜ | ⬜ | |
| PUT | `/applications/{application_id}/role-connections/metadata` | update_application_role_connections_metadata | `UpdateApplicationRoleConnectionMetadataRecordsAsync` | ⬜ | ⬜ | |

## /channels

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| DELETE | `/channels/{channel_id}` | delete_channel | `DeleteChannelAsync` | 🟡 | ✅ | Salon de guilde de tout type modélisé (texte, annonces, voix, stage, catégorie, forum, media) : supprimé avec ses messages (ID jamais réutilisé), renvoie le salon tel qu'il était (DTO de sa famille), `ChannelDeleted` publié (le dispatch `CHANNEL_DELETE` vient en M3). **Catégorie** (ADR 0013, § 3) : ses enfants ne sont pas supprimés, ils perdent leur `parent_id` (position et messages conservés) ; dans un même commit, un `ChannelUpdated` par enfant (ID croissant, portant l'enfant après la mutation) puis le `ChannelDeleted` de la catégorie. DM : « fermer » ne détruit rien (doc : on peut le rouvrir) — salon renvoyé tel quel, aucun changement committé, `GET`/`POST /users/@me/channels` retrouvent le même salon. **Group DM (M1-REST-02C2, ADR 0014 § 4) : le bot quitte le groupe** : réponse 200 avec le salon tel qu'il était (`PrivateGroupChannelResponse`), salon et messages retirés de l'état, un `ChannelDeleted`, ID jamais réutilisé, la poignée de seed devient périmée, un emplacement libéré parmi les dix ; ensuite `10003` (et non `50001`). **À confirmer (UR-022)** : le départ définitif, la réponse 200 avec le salon, `10003` après départ, le `CHANNEL_DELETE` et son intent `GUILDS`. `10003` inconnu, `50001` guilde sans le bot, `50035` `NUMBER_TYPE_COERCE` sur `channel_id`. **À confirmer (UR-008)** : ordre « enfants d'abord » des `CHANNEL_UPDATE` avant le `CHANNEL_DELETE`, enfants qui gardent leur position, aucun `MESSAGE_DELETE` pour les messages du salon supprimé. **M2-16 (amendement 07B de l'ADR 0007, § 3)** : une seule fonction interne retire un salon de l'état (ce chemin, le départ d'un group DM par cette route ou par `DELETE …/recipients/{bot}`) ; elle retire ses messages **des deux dictionnaires**, dont les réponses éphémères d'interaction, dans le même commit et **sans fait par message** ; l'interaction reste, ses messages n'existent plus (`Response` `null`). Supprimer une catégorie ne purge pas ses enfants. Purge des éphémères : choix du fake, **à confirmer** (UR-040, PAR-ERR-06). Manque : permission `MANAGE_CHANNELS` (M4-REST-05), threads (M4-REST-01), salons Rules/Community Updates non supprimables (`50074`, M4-REST-10), `X-Audit-Log-Reason` (M1-REST-02) |
| GET | `/channels/{channel_id}` | get_channel | `GetChannelAsync` | 🟡 | ✅ | Types 0, 2, 4, 5, 13, 15 et 16 (ADR 0013, M1-REST-02B1) : un DTO par famille, choisi par le type (`GuildChannelResponse` de la spec). Texte et annonces : `topic`, `rate_limit_per_user` (toujours `0` pour le type 5), `default_thread_rate_limit_per_user`, `parent_id`. Voix et stage : `bitrate` (64000 par défaut), `user_limit`, `rtc_region` (`null`), `video_quality_mode` (absent tant que non défini), pas de `topic`. Catégorie : ni `topic`, ni `last_message_id`, ni `rate_limit_per_user`, `parent_id: null`, `nsfw: false`. Forum et media : `topic` (jusqu'à 4096), `available_tags: []`, `default_reaction_emoji: null`, `default_sort_order`, `default_forum_layout` (type 15 seulement). `position` par groupe de tri (texte/annonces/forum/media ensemble, voix/stage ensemble, catégories), `parent_id` d'un salon dans une catégorie. `permission_overwrites` toujours `[]`. Et `PrivateChannelResponse` (DM 1:1), ainsi que **`PrivateGroupChannelResponse`** (group DM, type 3 ; ADR 0014, M1-REST-02C1) choisi par le type du salon : `recipients` = les participants autres que le bot (dans l'ordre, `[]` si le bot est seul), `name` et `icon` toujours écrits (`null` sans nom ni icône), `owner_id` = le bot, `managed: true`, `application_id` = l'application, `last_message_id`, `flags: 0`. Un group DM ne se crée que par le seed (`Seed.GroupDMChannel`) : le fake n'a aucun grant OAuth2 ; le bot y est toujours participant, seuls lui et ses destinataires écrivent ou réagissent. **À confirmer (UR-022)** : `owner_id`/`managed`/`application_id` d'un groupe créé par une application, `name: null`, `recipients` sans le bot. `10003` inconnu, `50001` salon d'une guilde dont le bot n'est pas membre (profil « refusée », ADR 0004 amendement 04B), `50035` `NUMBER_TYPE_COERCE`. **À confirmer (UR-009, UR-010)** : groupes de tri et position par défaut (`1 + max` du groupe), bitrate par défaut 64000, `rate_limit_per_user` 0 d'une annonce, `default_thread_rate_limit_per_user` d'une annonce, champs par famille d'après les exemples de `channel.mdx` ; type 16 absent de la spec (retenu d'après les docs et NetCord). Manque : threads (M4-REST-01), tags et `default_reaction_emoji` réels (M4-REST-01), `last_pin_timestamp`, `permission_overwrites` et `permissions` (M4-REST-05) |
| PATCH | `/channels/{channel_id}` | update_channel | `ModifyGroupDMChannelAsync`, `ModifyGuildChannelAsync` | 🟡 | ✅ | Salon de guilde de tout type modélisé (texte, annonces, voix, stage, catégorie, forum, media ; ADR 0013, M1-REST-02B2), schéma `UpdateGuildChannelRequestPartial` : `name` (1–100 ; > 100 → `BASE_TYPE_BAD_LENGTH` à l'étape structurelle, vide → par l'état), `topic` (`null` l'efface ; structurel ≤ 4096 comme la spec, puis par l'état **1024 hors forum/media**, 4096 en forum/media : `BASE_TYPE_BAD_LENGTH` « Must be between 0 and 1024 in length. »), `nsfw`, `rate_limit_per_user` (0–21600, chaîne numérique coercée), `position` (≥ 0, valeur stockée, voisins jamais renumérotés), `type` (enum de la spec `0,2,4,5,13,14,15`, plus `16` (media, ADR 0013 § 1), sinon `BASE_TYPE_CHOICES`). **`parent_id` à trois états** (clé absente = inchangé, `null` = sortir de la catégorie, ID = déplacer) avec les quatre invariants de l'ADR 0013 § 2, dans l'ordre (parent inexistant ou d'une autre guilde, parent non catégorie, catégorie sans parent, catégorie pleine à 50) → `50035` sur `parent_id` ; envoyer le parent courant, ou `null` à un salon sans parent, ne change rien, ne publie rien et n'est pas contrôlé ; un déplacement ne change que `ParentId` (ni position ni autre champ). **Conversion de type** (§ 5) : 0 ↔ 5 seulement, avant les autres champs du même `PATCH` (validés contre le nouveau type), un seul `ChannelUpdated` ; 0 → 5 remet `rate_limit_per_user` à 0 ; tout autre couple, type 14 compris → `50035` `CHANNEL_TYPE_INVALID`. **Champs par type** (§ 1) : voix/stage `bitrate` (≥ 8000 structurel ; plafond 96000 voix / 64000 stage → `30052`), `user_limit` (≥ 0 structurel ; plafond 99 voix / 10000 stage → `50035` `NUMBER_TYPE_MAX`), `rtc_region` (`null` = automatique), `video_quality_mode` (1 ou 2) ; texte/annonces/forum/media `default_auto_archive_duration` (60, 1440, 4320, 10080) et `default_thread_rate_limit_per_user` (0–21600, annonces comprises) ; forum/media `default_sort_order` (0–1, `null` l'efface), forum seul `default_forum_layout` (0–2) ; `available_tags`, `default_reaction_emoji`, `default_tag_setting` et `flags` validés (types, tailles) puis **ignorés** pour tout type (M4-REST-01, UR-007) ; `permission_overwrites` non validé ni appliqué (M4-REST-05). Un champ sans objet pour le type (un `bitrate` sur un texte, un `topic` sur une voix) est validé puis ignoré sans changement. `null` sur `rate_limit_per_user`/`position`/`nsfw`/`bitrate`/`user_limit`/`video_quality_mode`/`default_*` = inchangé (hypothèse). `ChannelUpdated` publié (dispatch `CHANNEL_UPDATE` en M3) seulement si une valeur change. Contrôles métier et commit sous le même verrou (une seule opération d'état, rien n'est écrit si l'un est refusé). **À confirmer (UR-004, UR-008, UR-010)** : codes de champ et messages des quatre refus de parent (`CHANNEL_PARENT_INVALID` « Category does not exist » / « Categories cannot have subcategories », `CHANNEL_PARENT_INVALID_TYPE` « Not a category », `CHANNEL_PARENT_MAX_CHANNELS` « Maximum number of channels in category reached (50) » ; seul le message « Category does not exist » est rapporté par un tiers) ; `CHANNEL_TYPE_INVALID` pour toute conversion hors 0 ↔ 5 ; `rate_limit_per_user` remis à 0 par la conversion 0 → 5 ; conversion appliquée avant les autres champs ; statut HTTP 400 de `30052` (code et message documentés, statut non) ; forme du refus de `topic` (> 1024 hors forum), de `user_limit` (> plafond) ; `default_thread_rate_limit_per_user` sur une annonce (docs contradictoires) ; `null` = inchangé pour les champs vocaux, `default_*` et `video_quality_mode` (`rtc_region` et `default_sort_order` : `null` efface/automatique) ; pas de contrôle de la fonctionnalité `NEWS` ni Community pour le type 13 (M4-REST-10) ; `parent_id: null` n'est **pas émis par NetCord** (propriétés `WhenWritingNull`) : testé par une requête construite à la main et par l'opération d'état directe ; plafonds de bitrate d'une guilde sans boost uniquement (paliers non modélisés). **Autres hypothèses non vérifiées** : `name` vide refusé sur un salon de guilde (`BASE_TYPE_BAD_LENGTH`, 1–100), `name: null` = inchangé ; ordre de l'ADR 0005 (`50035` structurel avant `10003`/`50001`, y compris pour un salon inconnu ou d'une guilde sans le bot), non vérifié contre Discord ; les refus décidés par l'état (type, parent, nom vide, `topic`, `bitrate`, `user_limit`) ne sont pas réunis avec les erreurs structurelles dans le même arbre `errors` : un seul refus d'état est signalé (premier dans l'ordre type, parent, nom, topic, bitrate, user_limit), alors que Discord réunit tout dans un seul `50035` (point 5 d'UR-004) ; ces refus passent après `Intercept` (ADR 0005) et sont journalisés comme réponse du handler ; un nom > 100 sur un DM reçoit le message de guilde « Must be between 1 and 100 in length. » ; PATCH sur un DM 1:1 : la spec prévoit `UpdateDMRequestPartial` (`name` 0–100, nullable), le fake l'accepte (nom vide ou `null` compris) et renvoie le salon **inchangé** (aucun nom de DM modélisé), comportement réel non vérifié ; le schéma DM n'ayant que `name`, les autres champs d'un DM sont validés comme ceux d'un salon de guilde (le type du salon est inconnu à l'étape structurelle). **Group DM (M1-REST-02C2, ADR 0014 § 4 ; `UpdateGroupDMRequestPartial`)** : `name` (`""` efface le nom, `null` ou absent ne change rien, plus de 100 points de code ⇒ `50035`) et `icon` (image en *data URI* ⇒ hash dérivé comme un avatar ; `null` retire l'icône ; toute autre valeur ⇒ `50035` `IMAGE_INVALID` sur `icon`, **pour un group DM seulement** : ignorée sur un salon de guilde ou un DM 1:1, décidée par l'état et donc après `Intercept`), un `ChannelUpdated` si une valeur change, rien sinon ; les champs de guilde (`topic`, `position`, `nsfw`…) sont validés puis ignorés. NetCord ne peut envoyer ni `name: null` ni `icon: null` (`WhenWritingNull`) : ces cas se testent à la main (`SendRequestAsync`), `ImageProperties.Empty` écrit `null`. **À confirmer (UR-022)** : `name: ""` efface le nom, `null` = inchangé, `icon: null`, `IMAGE_INVALID` sur `icon`, champs de guilde ignorés, `CHANNEL_UPDATE` et son intent. Un champ que le type n'a pas (`topic` sur une voix ou une catégorie, `nsfw`/`rate_limit_per_user` sur une catégorie, `rate_limit_per_user` sur une annonce, `bitrate` sur un texte) est validé puis ignoré sans changement (à confirmer, UR-010). Manque : permission `MANAGE_CHANNELS`/`MANAGE_ROLES` (M4-REST-05), threads (`archived`, `locked`…), `permission_overwrites`, `flags` et tags/`default_reaction_emoji` réels (M4-REST-01), `X-Audit-Log-Reason` (M1-REST-02), contrôles par `features` de guilde (M4-REST-10) ; le `name` d'un group DM est validé comme celui d'un salon de guilde (1-100 : le message `BASE_TYPE_BAD_LENGTH` dit « between 1 and 100 » alors que la spec du group DM dit 0-100) |

## /channels/{id}/followers

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/channels/{channel_id}/followers` | follow_channel | `FollowAnnouncementGuildChannelAsync` | ⬜ | ⬜ | |

## /channels/{id}/invites

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/invites` | list_channel_invites | `GetGuildChannelInvitesAsync` | ⬜ | ⬜ | |
| POST | `/channels/{channel_id}/invites` | create_channel_invite | `CreateGuildChannelInviteAsync` | ⬜ | ⬜ | |

## /channels/{id}/messages

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/messages` | list_messages | `GetMessagesAroundAsync`, `GetMessagesAsync` | 🟡 | ✅ | Liste triée par ID décroissant (ordre de Discord), `limit` 1–100 (défaut 50 ; `NUMBER_TYPE_MIN`/`MAX`/`COERCE`), `before`/`after` exclusifs, `around` (`limit / 2` messages plus anciens, puis la cible et les suivants jusqu'à `limit`) ; `10003`, `50001` (salon d'une guilde sans le bot), `50035` (`channel_id`, `limit`, curseurs). DM, voix et stage acceptés ; catégorie, forum et media → `400` `50024` (**hypothèse à confirmer (UR-011)** : Discord refuse de les lister plutôt que de répondre `[]`). **Hypothèses non vérifiées** : partage exact de `around` (moitié avant / cible + reste après) ; plusieurs curseurs à la fois (documentés exclusifs, comportement réel inconnu) : le fake applique `around`, puis `before`, puis `after` sans erreur. Manque : permissions `VIEW_CHANNEL`/`READ_MESSAGE_HISTORY` (M4-REST-05), intent `MESSAGE_CONTENT` (contenu vidé pour une application sans l'intent : M3), threads (M1-REST-03). `pinned` reflète l'état des pins (M1-REST-05) et le message système type 6 créé par un pin (`CHANNEL_PINNED_MESSAGE`) apparaît dans la liste, comme dans `GET …/messages/{message_id}`. `reactions` : rendu (`count`, `count_details`, `me`, `me_burst`, `burst_colors` toujours `[]`, `emoji`) dans l'ordre de la première réaction, propriété omise sans réaction (M1-REST-04) |
| POST | `/channels/{channel_id}/messages` | create_message | `SendMessageAsync` | 🟡 | ✅ | JSON **et** `multipart/form-data` (`payload_json` + `files[n]`, `attachments` en métadonnées ; fichiers sans métadonnée nommés d'après la part). `content` ≤ 2000 (`BASE_TYPE_MAX_LENGTH`), `embeds` ≤ 10 avec limites de champs, 25 champs, 6000 caractères au total, couleurs, URL ; `message_reference` (réponse : type `19`, `referenced_message`, ping de l'auteur selon `allowed_mentions.replied_user`, `fail_if_not_exists` ; cible hors du salon = inexistante) ; `allowed_mentions` (`parse`/`users`/`roles`/`replied_user`) appliqué aux mentions `<@id>`, `<@&id>`, `@everyone`/`@here` ; `tts`, `flags` (seuls `SUPPRESS_EMBEDS`, `SUPPRESS_NOTIFICATIONS`, `IS_VOICE_MESSAGE`, `IS_COMPONENTS_V2` sont conservés) ; `nonce` renvoyé, `enforce_nonce` (même auteur et nonce dans les 5 dernières minutes → message existant renvoyé, rien committé) ; pièces jointes : `id` fictif, `size`, `url` déterministe `https://cdn.discordapp.com/attachments/{channel_id}/{id}/{filename}` (le fake ne sert aucun fichier). `50006` message vide, `10003`, `50001`, `50035` (arbre `errors`), `50109`. DM et group DM acceptés (ADR 0014, M1-REST-02C1) : dans un salon privé, seuls le bot et les destinataires actuels écrivent (refus d'état `NotChannelRecipient`, **atteignable par le seed seulement** : par REST l'auteur est toujours le bot, donc sans code d'erreur ; `Seed.…Message` lève `InvalidOperationException`). Selon le type de salon (ADR 0013, M1-REST-03B) : texte, annonces, voix et stage (chat intégré) acceptent les messages ; catégorie → `400` `50008` (Cannot send messages in a non-text channel), forum et media → `400` `40058` (Cannot send a message in a forum channel), après `10003`/`50001`, avant tout commit (rien committé, aucun fait publié) ; **codes documentés, statut 400 et refus du media (non décrit par la doc) = hypothèses à confirmer (UR-011)**. `MessageCreated` publié (dispatch `MESSAGE_CREATE` en M3). **Hypothèses non vérifiées** (UR) : codes de champ `MESSAGE_REFERENCE_UNKNOWN_MESSAGE`, `MAX_EMBED_SIZE_EXCEEDED`, `MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE`, `URL_TYPE_INVALID_URL`, `BASE_TYPE_CHOICES` d'`allowed_mentions.parse` ; `50006` renvoyé avant `10003` (validation structurelle d'abord, ADR 0005) ; un `nonce` numérique est renvoyé sous forme de chaîne. Manque : URL `attachment://fichier` d'un embed (image, thumbnail, icônes) acceptées mais **non réécrites** vers l'URL CDN de la pièce jointe, `components`, `sticker_ids`, `poll`, `shared_client_theme` acceptés puis ignorés (ils comptent seulement comme « non vide »), forward (`message_reference.type` 1 refusé), limite de 25 MiB (`40005`), `Content-Type` `application/x-www-form-urlencoded`, permissions `SEND_MESSAGES`/`SEND_TTS_MESSAGES`/`MENTION_EVERYONE`, rôle non mentionnable (M4-REST-05), `50007`, intents, `member`/`guild_id` (absents des réponses REST, présents dans les events : M3), limite 4000 pour Nitro (le fake applique 2000) (M1-REST-03) |
| POST | `/channels/{channel_id}/messages/bulk-delete` | bulk_delete_messages | `DeleteMessagesAsync` | 🟡 | ✅ | `messages` requis, 2 à 100 IDs distincts (`BASE_TYPE_BAD_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE`, `NUMBER_TYPE_COERCE` par indice, `BASE_TYPE_REQUIRED`) ; les IDs inconnus ou d'un autre salon comptent mais sont ignorés (doc) ; un ID de plus de 14 jours (lu dans le snowflake, que le message existe ou non) refuse toute la requête avec `50034` sans rien supprimer ; DM → `50003` ; catégorie, forum et media → `50024` (hypothèse à confirmer (UR-011)) ; `204`, `MessagesBulkDeleted` publié (dispatch `MESSAGE_DELETE_BULK` en M3) avec les seuls IDs supprimés, rien si aucun. NetCord n'appelle la route que pour 2 IDs ou plus (un seul ID passe par `DELETE …/{message_id}`). **Hypothèses non vérifiées** : codes `BASE_TYPE_BAD_LENGTH`/`BASE_TYPE_ARRAY_UNIQUE` (doc : « 400 BAD REQUEST » sans code) ; limite de 100 sans le code `50016` (la doc du code mentionne « fewer than 100 »). Les messages système non supprimables ne sont **pas** refusés ici (`message.mdx` ne dit rien de la suppression en masse, `50021` non produit : à confirmer (UR-023), M1-REST-05B). Manque : permission `MANAGE_MESSAGES` (M4-REST-05), `X-Audit-Log-Reason` (M1-REST-03) |
| GET | `/channels/{channel_id}/messages/pins` | list_pins | `GetChannelPinsAsync` | 🟡 | ✅ | `{ items: [{ pinned_at, message }], has_more }`, du pin le plus récent au plus ancien (puis ID décroissant) ; `before` (date-time ISO 8601, exclusif ; NetCord l'écrit à la seconde, lu en UTC) et `limit` 1–50 (défaut 50) ; `has_more` vrai si des pins plus anciens restent ; les messages portent `pinned: true`. `10003`, `50001`, `50035` (`channel_id`, `limit`, `before` : seuls les formats ISO 8601 sont acceptés, avec ou sans fuseau ni fractions ; code de champ `DATE_TYPE_PARSE` **hypothèse à confirmer (UR-017)**). Une catégorie, un forum ou un media rend `50024` (**hypothèse à confirmer (UR-017)**, comme la liste des messages, UR-011) ; DM acceptés. **`pinned_at` a une précision d'une seconde et croît strictement par salon** (une seconde de plus que le pin précédent si l'horloge virtuelle n'a pas avancé) : NetCord pagine avec `before` écrit à la seconde, deux pins de la même seconde seraient perdus. Même règle pour un message seedé déjà épinglé (`Message(…, options: new() { Pinned = true })`, M1-REST-05C : sans message système type 6, `ChannelPinsUpdated` publié après `MessageCreated`, 251ᵉ pin refusé par `InvalidOperationException`). Manque : permissions `VIEW_CHANNEL`/`READ_MESSAGE_HISTORY` (« no pins will be returned », M4-REST-05) |
| DELETE | `/channels/{channel_id}/messages/pins/{message_id}` | delete_pin | `UnpinMessageAsync` | 🟡 | ✅ | `204` ; retire `pinned`, publie `MessageEdited` puis `ChannelPinsUpdated` (`last_pin_timestamp` = pin restant le plus récent, `null` s'il n'en reste pas : **hypothèse à confirmer (UR-017)**) ; le message système du pin reste. Dépiner un message non épinglé : `204` sans rien publier (**hypothèse à confirmer (UR-017)**, comme fauxcord). `10003`, `10008` (aussi pour une catégorie ou un forum), `50001`, `50035`. Manque : permission `PIN_MESSAGES` (M4-REST-05), `X-Audit-Log-Reason`, dispatchs `MESSAGE_UPDATE` et `CHANNEL_PINS_UPDATE` (M3-03) ; DM acceptés |
| PUT | `/channels/{channel_id}/messages/pins/{message_id}` | create_pin | `PinMessageAsync` | 🟡 | ✅ | `204` ; `pinned: true`, `last_pin_timestamp` du salon (lisible dans `GET /channels/{id}`) ; publie dans l'ordre `MessageEdited` (`MESSAGE_UPDATE`), `ChannelPinsUpdated` (`CHANNEL_PINS_UPDATE`) puis `MessageCreated` d'un message système type 6 `CHANNEL_PINNED_MESSAGE` (documenté, `message.mdx` : auteur = le bot, `message_reference` vers le message épinglé, contenu vide, compte dans `last_message_id`). Idempotent : un message déjà épinglé rend `204` sans rien publier ni créer de message système (**hypothèse à confirmer (UR-017)**, comme fauxcord) ; au plus 250 pins par salon (`30003`, statut 400 **hypothèse à confirmer (UR-017)**, limite des docs actuelles ; fauxcord a gardé 50), vérifié après l'idempotence. Un message système (type autre que 0 ou 19, dont le type 6 créé par un pin) ne s'épingle pas : `50021` (code et message documentés, statut 400 **hypothèse à confirmer (UR-017)**). `10003`, `10008` (message absent ou d'un autre salon, aussi pour une catégorie ou un forum), `50001`, `50035`. L'ordre des trois faits est une **hypothèse à confirmer (UR-017)**. `50019` (« only be pinned to the channel it was sent in ») n'est pas produit : un message d'un autre salon est inconnu (`10008`). Manque : permission `PIN_MESSAGES` (M4-REST-05), `X-Audit-Log-Reason`, dispatchs (M3-03) ; DM acceptés. Geste jouable par le seed (M1-06B, amendement 04F) : `channel.Pin(messageId, userId)` sur les poignées texte, voix et DM, par la même opération d'état (`Fixture`, sans requête REST ni entrée du journal) ; le message système type 6 a cet utilisateur pour auteur. Ordre des refus de l'état : message et son type, `UnknownUser`, participant d'un salon privé (seed seulement : le bot l'est toujours), idempotence, puis 250 pins |
| DELETE | `/channels/{channel_id}/messages/{message_id}` | delete_message | `DeleteMessageAsync` | 🟡 | ✅ | `204`, message retiré (l'ID n'est jamais réutilisé), `last_message_id` du salon inchangé (Discord ne le recule pas), `MessageDeleted` publié (dispatch `MESSAGE_DELETE` en M3). `10008` inconnu, ou d'un autre salon ; catégorie, forum ou media : `10008` (aucun message n'y existe) ; `10003`, `50001` (contrôlés avant `10008`), `50035` sur `channel_id`/`message_id`. Dans un DM ou un group DM, supprimer le message de l'autre partie → `403` `50003` (**hypothèse non vérifiée, à confirmer**, UR ; group DM : à confirmer (UR-022)) ; les messages d'un salon privé n'ont pour auteurs que le bot et les destinataires (refus d'état `NotChannelRecipient` à la création, atteignable par le seed seulement) ; message d'autrui dans une guilde : accepté. Message système non supprimable → `400` `50021` (M1-REST-05B) : types `RECIPIENT_ADD` 1, `RECIPIENT_REMOVE` 2, `CALL` 3, `CHANNEL_NAME_CHANGE` 4, `CHANNEL_ICON_CHANGE` 5 et `THREAD_STARTER_MESSAGE` 21, colonne *Deletable* de `message.mdx:82-120` ; le message système type 6 d'un pin est supprimable (`true`) et le type 24 (`true*`, `MANAGE_MESSAGES`) accepté faute de permissions ; contrôlé après `10003`/`50001`/`10008` et après `50003`, sans rien committer ni publier ; testé. **Statut 400 et ordre `50003` avant `50021` non documentés : hypothèses à confirmer (UR-023)**. Manque : permission `MANAGE_MESSAGES` pour le message d'un autre (le fake l'autorise en guilde : M4-REST-05), `X-Audit-Log-Reason`, thread associé (M1-REST-03) ; supprimer un message épinglé le retire des pins sans `CHANNEL_PINS_UPDATE` (M1-REST-05) |
| GET | `/channels/{channel_id}/messages/{message_id}` | get_message | `GetMessageAsync` | 🟡 | ✅ | Forme `MessageResponse` (`author`, `mentions`, `mention_roles`, `attachments`, `embeds`, `components: []`, `edited_timestamp`, `message_reference`/`referenced_message` d'une réponse — `referenced_message` absent pour un message qui n'en est pas une, `null` explicite quand la cible a été supprimée (doc : absent = inconnu, `null` = supprimé) ; pas de `guild_id` ni de `member`, comme la réponse REST de Discord). `10008`, y compris un message d'un autre salon ; catégorie, forum ou media : `10008` (aucun message n'y existe) ; `10003`, `50001` contrôlés avant `10008` ; `50035`. DM acceptés. `reactions` rendu (M1-REST-04) : `count`, `count_details`, `me`, `me_burst`, `burst_colors` (toujours `[]`), `emoji` ; propriété omise sans réaction. Manque : permissions `VIEW_CHANNEL`/`READ_MESSAGE_HISTORY` (M4-REST-05), intent `MESSAGE_CONTENT` (M3), `thread`, `poll`, `resolved`, `interaction_metadata`, `application_id`/`webhook_id` (messages de webhook et de réponse d'interaction : M2/M4), `position` (M1-REST-03) |
| PATCH | `/channels/{channel_id}/messages/{message_id}` | update_message | `ModifyMessageAsync` | 🟡 | ✅ | `content` (≤ 2000, `null` l'efface), `embeds` (liste complète, `null`/`[]` efface), `flags` (seul `SUPPRESS_EMBEDS` est modifiable, posé ou retiré ; autres bits ignorés sans erreur comme le documente Discord), `allowed_mentions` (mentions reconstruites depuis le nouveau contenu), `attachments` (API v10 : liste de ce qui reste ; un `id` égal à l'index d'un fichier téléversé `files[n]` (indices non contigus acceptés) décrit ce fichier, tout autre `id` désigne une pièce existante conservée ; absent = tout conserver ; les fichiers sont ajoutés) ; `edited_timestamp` pris sur l'horloge, posé à chaque édition même identique (comme Discord), `MessageEdited` publié (dispatch `MESSAGE_UPDATE` en M3). `50005` : édition du contenu, des embeds ou des pièces jointes d'un message d'un autre auteur ; changer seulement `flags` d'un message d'autrui est accepté (Discord l'exige sous `MANAGE_MESSAGES`, non calculé). `50006` si le message n'aurait plus ni contenu, ni embed, ni pièce jointe. `10008` (catégorie, forum ou media : `10008`, aucun message n'y existe), `10003`, `50001`, `50035`, `50109`. **Hypothèses non vérifiées** : classification des `attachments[].id` ci-dessus (NetCord numérote ses fichiers de 0 et ne sait donc que remplacer les pièces jointes) ; `50006` à l'édition (le fake réutilise le code de l'envoi). Une réponse conserve à l'édition la mention de l'auteur cité (sauf `allowed_mentions.replied_user` faux, ou cible supprimée). Manque : `components`/`sticker_ids` acceptés et ignorés — non stockés, donc un message qui n'en avait que ces champs-là et dont on édite `embeds: []` reçoit à tort `50006` —, `IS_COMPONENTS_V2`, `poll`, permission `MANAGE_MESSAGES` (M4-REST-05) (M1-REST-03) |
| POST | `/channels/{channel_id}/messages/{message_id}/crosspost` | crosspost_message | `CrosspostMessageAsync` | 🟡 | ✅ | Salon d'annonces (type 5, seedé par `AnnouncementChannel`, dans une catégorie ou non) : pose `CROSSPOSTED`, publie `MessageEdited` (dispatch `MESSAGE_UPDATE` en M3) ; testé via le vrai `RestClient` (M1-REST-02B1). Sur un autre salon de guilde (texte…) → `400` `50024` (Cannot execute action on this channel type), sur un DM → `403` `50003`, après `10003`/`50001`/`10008`, sans rien committer ; testé. Second crosspost du même message → `400` `40033` (This message has already been crossposted), contrôlé après le type du salon, sans rien committer (pas de second `MessageEdited`) ; testé. Sur une catégorie, un forum ou un media : aucun message n'y existe, donc `10008` (hypothèse à confirmer (UR-011)) ; le statut 400 de `40033` est une hypothèse (UR-011). Manque : suivi de salon (`channel-follow`), `SEND_MESSAGES`/`MANAGE_MESSAGES` (M4-REST-05), message système non publiable (`50021`) (M1-REST-03) |
| DELETE | `/channels/{channel_id}/messages/{message_id}/reactions` | delete_all_message_reactions | `DeleteAllMessageReactionsAsync` | 🟡 | ✅ | Supprime toutes les réactions (normales et super) et publie `ReactionsCleared` ; un message sans réaction répond 204 sans rien publier (aucun emoji nommé : pas de `10014`, hypothèse à confirmer (UR-014)). `10003`, `10008`, `50001` (salon d'une guilde sans le bot), `50035` (`channel_id`, `message_id`). Manque : permission `MANAGE_MESSAGES` (M4-REST-05), dispatch `MESSAGE_REACTION_REMOVE_ALL` (M3-03) |
| DELETE | `/channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}` | delete_all_message_reactions_by_emoji | `DeleteAllMessageReactionsForEmojiAsync` | 🟡 | ✅ | Supprime les réactions normales et super d'un emoji, publie `ReactionEmojiCleared`. `10014` si l'emoji n'est pas un emoji ou si personne n'a réagi avec (**hypothèses à confirmer (UR-014)**, voir `errors.md` `10014`), `10003`, `10008`, `50001`, `50035`. Manque : permission `MANAGE_MESSAGES` (M4-REST-05), dispatch `MESSAGE_REACTION_REMOVE_EMOJI` (M3-03) |
| GET | `/channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}` | list_message_reactions_by_emoji | `GetMessageReactionsAsync` | 🟡 | ✅ | Tableau d'`UserResponse` par ID croissant ; `after` exclusif, `limit` 1–100 (défaut 25), `type` 0 normale / 1 super (`BASE_TYPE_CHOICES` sinon, forme hypothèse). Un emoji sans réaction donne `[]` (**hypothèse à confirmer (UR-014)**), un segment qui n'est pas un emoji `10014`. `10003`, `10008`, `50001`, `50035`. Manque : permission `READ_MESSAGE_HISTORY` (M4-REST-05) ; les emojis personnalisés `name:id` ne sont pas rattachés à une guilde (M4-REST-04) |
| DELETE | `/channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me` | delete_my_message_reaction | `DeleteCurrentUserMessageReactionAsync` | 🟡 | ✅ | Retire la réaction normale du bot et publie `ReactionRemoved` ; une réaction que le bot n'a pas faite rend `10014` (**hypothèse à confirmer (UR-014)**, Discord rapporté par des tiers, fauxcord rend 204). `10003`, `10008`, `50001`, `50035` (ordre : `50035` d'ID, puis `10014` d'emoji invalide, puis `10003`/`50001`/`10008`). Manque : dispatch `MESSAGE_REACTION_REMOVE` (M3-03) |
| PUT | `/channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me` | add_my_message_reaction | `AddMessageReactionAsync` | 🟡 | ✅ | Ajoute la réaction normale du bot (204) et publie `ReactionAdded` ; idempotent (204 sans rien publier si le bot a déjà réagi). Emoji unicode (encodé dans l'URL, décodé par segment) ou personnalisé `name:id` : tout `name:id` bien formé est accepté, **hypothèse à confirmer (UR-014)** tant que les emojis de guilde ne sont pas modélisés (M4-REST-04). Au plus 20 emojis distincts par message (`30010`, 400 hypothèse, UR-014). `10003`, `10008`, `50001`, `10014`, `50035`. Manque : permissions `READ_MESSAGE_HISTORY`/`ADD_REACTIONS` (M4-REST-05), dispatch `MESSAGE_REACTION_ADD` (M3-03), super réactions par REST (la spec n'a pas de `type` sur le `PUT`) ; DM et group DM acceptés (le bot y réagit toujours : la règle « seuls les participants réagissent » ne s'applique qu'au seed) |
| DELETE | `/channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/{user_id}` | delete_user_message_reaction | `DeleteUserMessageReactionAsync` | 🟡 | ✅ | Retire la réaction normale d'un utilisateur (le seed pose celles des autres : `SeededTextChannel.Reaction`, `SeededVoiceChannel.Reaction`, `SeededDMChannel.Reaction` ; API de seed : UR-015 ; dans un DM ou un group DM seuls le bot et les destinataires réagissent, `NotChannelRecipient` atteignable par le seed seulement) et publie `ReactionRemoved` ; `10014` si l'utilisateur n'a pas réagi ou si le segment n'est pas un emoji (**hypothèses à confirmer (UR-014)**). `10003`, `10008`, `50001`, `50035` (`user_id`). Manque : permission `MANAGE_MESSAGES` (M4-REST-05), dispatch `MESSAGE_REACTION_REMOVE` (M3-03) ; un `user_id` inconnu donne `10014`, pas `10013` |
| POST | `/channels/{channel_id}/messages/{message_id}/threads` | create_thread_from_message | `CreateGuildThreadAsync` | ⬜ | ⬜ | |

## /channels/{id}/permissions

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/permissions/member/{user_id}` | get_channel_member_permissions |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/channels/{channel_id}/permissions/role/{role_id}` | get_channel_role_permissions |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| DELETE | `/channels/{channel_id}/permissions/{overwrite_id}` | delete_channel_permission_overwrite | `DeleteGuildChannelPermissionAsync` | ⬜ | ⬜ | |
| PUT | `/channels/{channel_id}/permissions/{overwrite_id}` | set_channel_permission_overwrite | `ModifyGuildChannelPermissionsAsync` | ⬜ | ⬜ | |

## /channels/{id}/pins

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/pins` | deprecated_list_pins |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| DELETE | `/channels/{channel_id}/pins/{message_id}` | deprecated_delete_pin |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| PUT | `/channels/{channel_id}/pins/{message_id}` | deprecated_create_pin |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /channels/{id}/polls

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/polls/{message_id}/answers/{answer_id}` | get_answer_voters | `GetMessagePollAnswerVotersAsync` | ⬜ | ⬜ | |
| POST | `/channels/{channel_id}/polls/{message_id}/expire` | poll_expire | `EndMessagePollAsync` | ⬜ | ⬜ | |

## /channels/{id}/recipients

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| DELETE | `/channels/{channel_id}/recipients/{user_id}` | delete_group_dm_user | `GroupDMChannelDeleteUserAsync` | 🟡 | ✅ | M1-REST-02C2, ADR 0014 § 4 et § 5. 204 sans corps, après `50035` (`NUMBER_TYPE_COERCE` sur `channel_id` et `user_id`, tous rapportés ensemble), `10003`/`50001` (accès) et `50024` (salon qui n'est pas un group DM : salon de guilde, DM 1:1). Un destinataire est retiré (un `ChannelRecipientRemoved`, **sans** event Gateway : Discord n'en documente aucun) ; ses messages restent ; il n'écrit plus. Un `user_id` qui n'est pas destinataire, inconnu compris, ou déjà retiré : 204, rien n'est écrit ni publié. `user_id` = le bot : 204, le bot quitte le groupe comme par `DELETE /channels/{channel_id}` (un `ChannelDeleted`) ; **M2-16** : par la même fonction unique de retrait de salon (messages retirés des deux dictionnaires, sans fait par message). **À confirmer (UR-022)** : 204 pour un non-destinataire, `50024` hors group DM (fauxcord), départ du bot par cette route, absence de dispatch. Manque : permissions de propriétaire (aucun calcul), `X-Audit-Log-Reason` |
| PUT | `/channels/{channel_id}/recipients/{user_id}` | add_group_dm_user | `GroupDMChannelAddUserAsync` | 🟡 | ✅ | M1-REST-02C2, ADR 0014 § 4. **Jamais un succès** : le fake n'a aucun grant OAuth2 (`gdm.join`, UR-021), aucun `access_token` ne peut être valide et aucun destinataire n'est ajouté (aucune écriture, aucun fait). Ordre des refus : étape structurelle (`NUMBER_TYPE_COERCE` des deux IDs ; corps requis par la spec : absent ou non JSON ⇒ `50109`, pas un objet ⇒ `MODEL_TYPE_CONVERT` ; `access_token` et `nick` : chaîne de 152 133 caractères au plus, `null` ou absents, sinon `BASE_TYPE_BAD_TYPE` / `BASE_TYPE_MAX_LENGTH`, donc `{}` est bien formé), puis salon (`10003`, `50001`), puis `50024` si ce n'est pas un group DM, puis `10013` pour un utilisateur inconnu, puis `403` `50025` quel que soit le jeton (`null` ou absent compris ; le bot et un destinataire déjà présent aussi, faute de source). **À confirmer (UR-022)** : l'ordre des contrôles, `50109` sans corps, `50024` hors group DM, `10013` au `PUT` d'un inconnu, le statut 403 de `50025` (UR-003) ; reste 🟡 : le succès (201 avec le salon, ou 204) n'est pas simulable. Le code `BASE_TYPE_MAX_LENGTH` (au lieu de `BASE_TYPE_BAD_LENGTH` de l'ADR) est celui d'une borne seulement maximale, comme `access_token` de `PUT /guilds/{guild_id}/members/{user_id}` |

## /channels/{id}/send-soundboard-sound

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/channels/{channel_id}/send-soundboard-sound` | send_soundboard_sound |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; soundboard (rouvrir si NetCord l’ajoute) |

## /channels/{id}/thread-members

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/thread-members` | list_thread_members | `GetGuildThreadUsersAsync` | ⬜ | ⬜ | |
| DELETE | `/channels/{channel_id}/thread-members/@me` | leave_thread | `LeaveGuildThreadAsync` | ⬜ | ⬜ | |
| PUT | `/channels/{channel_id}/thread-members/@me` | join_thread | `JoinGuildThreadAsync` | ⬜ | ⬜ | |
| DELETE | `/channels/{channel_id}/thread-members/{user_id}` | delete_thread_member | `DeleteGuildThreadUserAsync` | ⬜ | ⬜ | |
| GET | `/channels/{channel_id}/thread-members/{user_id}` | get_thread_member | `GetGuildThreadUserAsync` | ⬜ | ⬜ | |
| PUT | `/channels/{channel_id}/thread-members/{user_id}` | add_thread_member | `AddGuildThreadUserAsync` | ⬜ | ⬜ | |

## /channels/{id}/threads

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/channels/{channel_id}/threads` | create_thread | `CreateForumGuildThreadAsync`, `CreateGuildThreadAsync` | ⬜ | ⬜ | |
| GET | `/channels/{channel_id}/threads/archived/private` | list_private_archived_threads | `GetJoinedPrivateArchivedGuildThreadsAsync`, `GetPrivateArchivedGuildThreadsAsync` | ⬜ | ⬜ | |
| GET | `/channels/{channel_id}/threads/archived/public` | list_public_archived_threads | `GetPublicArchivedGuildThreadsAsync` | ⬜ | ⬜ | |
| GET | `/channels/{channel_id}/threads/search` | thread_search |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /channels/{id}/typing

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/channels/{channel_id}/typing` | trigger_typing_indicator | `TriggerTypingAsync` | 🟡 | ✅ | `204` (la doc : « Returns a 204 empty response » ; la spec liste aussi un `200` à objet vide, non produit) ; publie `TypingStarted` (utilisateur = le bot, instant de l'horloge, membre en guilde) à chaque appel, rien n'est stocké (l'indicateur de 10 s n'est pas relu). `10003`, `50001`, `50035` ; une catégorie, un forum ou un media rend `50024` (**hypothèse à confirmer (UR-017)**) ; DM, vocal et stage acceptés. Manque : permission `SEND_MESSAGES` (M4-REST-05), dispatch `TYPING_START` (M3-03) |

## /channels/{id}/users

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/users/@me/threads/archived/private` | list_my_private_archived_threads |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /channels/{id}/voice-status

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| PUT | `/channels/{channel_id}/voice-status` | update_voice_channel_status | `SetVoiceGuildChannelStatusAsync` | ⬜ | ⬜ | |

## /channels/{id}/webhooks

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/channels/{channel_id}/webhooks` | list_channel_webhooks | `GetChannelWebhooksAsync` | ⬜ | ⬜ | |
| POST | `/channels/{channel_id}/webhooks` | create_webhook | `CreateWebhookAsync` | ⬜ | ⬜ | |

## /gateway

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/gateway` | get_gateway | `GetGatewayAsync` | ⬜ | ⬜ | |
| GET | `/gateway/bot` | get_bot_gateway | `GetGatewayBotAsync` | ⬜ | ⬜ | |

## /guilds

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/templates/{code}` | get_guild_template | `GetGuildTemplateAsync` | ⬜ | ⬜ | |
| GET | `/guilds/{guild_id}` | get_guild | `GetGuildAsync` | 🟡 | ✅ | M1-REST-06 : `GuildResponse` complet (toutes les propriétés requises du schéma, vérifiées en mode strict : `roles` réels avec `@everyone`, réglages, images), `?with_counts` (`True`/`False` de NetCord, `1`/`0`, sinon `50035` `BOOLEAN_TYPE_COERCE`) ajoute `approximate_member_count` (membres réels) et `approximate_presence_count` (**toujours 0** : aucune présence modélisée ; à confirmer, UR-016). Guilde inconnue **ou sans le bot** ⇒ 404 `10004` (à confirmer, UR-001). **Manque** : `features` toujours vide (M4-REST-10), `emojis`/`stickers` vides (familles Emojis et Stickers), pas de `vanity_url_code`, palier de boost ni widget (constantes) ; `region` = `deprecated` : à confirmer (UR-016) ; limites `max_members` 500000 / vidéo 25 / stage 50 = guilde sans boost |
| PATCH | `/guilds/{guild_id}` | update_guild | `ModifyGuildAsync` | 🟡 | ✅ | M1-REST-06 : `name` (2-100), `description` (0-300, `null` l'efface), images `icon`/`splash`/`banner`/`discovery_splash`/`home_header` (hash dérivé des octets ; `null` supprime ; un JPEG `data:image/jpg` de NetCord est accepté), `verification_level`, `default_message_notifications`, `explicit_content_filter`, `preferred_locale`, `afk_timeout`, `system_channel_flags`, `premium_progress_bar_enabled`, et les salons `afk_channel_id` (voix) / `system_channel_id`, `rules_channel_id`, `public_updates_channel_id`, `safety_alerts_channel_id` (texte ou annonces de **cette** guilde, sinon `50035` de champ `GUILD_CHANNEL_INVALID` : **code et message à confirmer, UR-016**) ; énumérations de la spec en `BASE_TYPE_CHOICES`. Un `GuildUpdated` n'est publié que si une valeur change ; supprimer un salon désigné par un réglage l'efface (`GuildUpdated` après le `ChannelDeleted` : à confirmer, UR-016). Guilde hors du bot ⇒ 404 `10004` (à confirmer, UR-001). **Manque** : `features`, `region` (déprécié) et `owner_id` (absent de la spec) validés puis ignorés ; `MANAGE_GUILD` non calculé (M4-REST-05) ; les prérequis de fonctionnalités (bannière, splash, salon de règles en guilde Community) ne sont pas contrôlés ; refus multiples non réunis dans un seul arbre `errors` (UR-004, point 5) |

## /guilds/{id}/audit-logs

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/audit-logs` | list_guild_audit_log_entries | `GetGuildAuditLogAsync` | ⬜ | ⬜ | |

## /guilds/{id}/auto-moderation

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/auto-moderation/rules` | list_auto_moderation_rules | `GetAutoModerationRulesAsync` | ⬜ | ⬜ | |
| POST | `/guilds/{guild_id}/auto-moderation/rules` | create_auto_moderation_rule | `CreateAutoModerationRuleAsync` | ⬜ | ⬜ | |
| DELETE | `/guilds/{guild_id}/auto-moderation/rules/{rule_id}` | delete_auto_moderation_rule | `DeleteAutoModerationRuleAsync` | ⬜ | ⬜ | |
| GET | `/guilds/{guild_id}/auto-moderation/rules/{rule_id}` | get_auto_moderation_rule | `GetAutoModerationRuleAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/auto-moderation/rules/{rule_id}` | update_auto_moderation_rule | `ModifyAutoModerationRuleAsync` | ⬜ | ⬜ | |

## /guilds/{id}/bans

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/bans` | list_guild_bans | `GetGuildBansAsync` | 🟡 | ✅ | M1-REST-09 : liste de `GuildBanResponse` conforme (mode strict), triée par ID d'utilisateur croissant (jamais par ordre de bannissement). `limit` 1-1000 (1000 par défaut), `after` (bans au-dessus du curseur), `before` (les `limit` bans **les plus proches** sous le curseur, rendus croissants : c'est ce qui rend correcte la pagination arrière de NetCord) ; `before` et `after` ensemble : seul `before` compte (documenté). `10004`/`50001` pour la guilde. Manque : `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` (M4-REST-05). **À confirmer (UR-027)** : « les `limit` plus proches » pour `before` (fauxcord prend les plus petits) |
| DELETE | `/guilds/{guild_id}/bans/{user_id}` | unban_user_from_guild | `UnbanGuildUserAsync` | 🟡 | ✅ | M1-REST-09 : 204 et fait `BanRemoved` (`GUILD_BAN_REMOVE` en M3-03) ; `10026` si l'utilisateur n'est pas banni (jamais 204 idempotent : documenté pour Get, hypothèse pour Delete, UR-027) ; l'utilisateur ne redevient pas membre. Le corps `{}` que la spec déclare requis n'est pas lu (NetCord n'en envoie pas). Manque : `BAN_MEMBERS` (M4-REST-05), `X-Audit-Log-Reason` (journal d'audit, M4) |
| GET | `/guilds/{guild_id}/bans/{user_id}` | get_guild_ban | `GetGuildBanAsync` | 🟡 | ✅ | M1-REST-09 : `GuildBanResponse` conforme (`user`, `reason` toujours présent, `null` sans raison) ; `10026` pour un utilisateur non banni **ou inconnu du fake** (après `10004`/`50001`). Manque : `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` (M4-REST-05) |
| PUT | `/guilds/{guild_id}/bans/{user_id}` | ban_user_from_guild | `BanGuildUserAsync` | 🟡 | ✅ | M1-REST-09 : 204. `delete_message_seconds` 0-604800 (NetCord n'envoie que lui, et seulement s'il est non nul) et `delete_message_days` 0-7 (déprécié, accepté : jours × 86400 s ; les secondes l'emportent si les deux sont envoyés, **hypothèse UR-027**), `null` ignoré ; corps absent ⇒ `50109`. La raison est l'en-tête `X-Audit-Log-Reason` (décodé de l'URL, comme Discord) **stockée comme raison du ban** (le journal d'audit n'est pas modélisé). Banni ⇒ l'appartenance est retirée (`MemberRemoved`) puis `BanAdded` (`GUILD_MEMBER_REMOVE` puis `GUILD_BAN_ADD` en M3-03 : **ordre à confirmer, UR-027**), puis la purge des messages de l'utilisateur dans les salons de la guilde dont l'ID date d'au plus `delete_message_seconds` avant l'horloge du fake (borne incluse ; messages des autres guildes intouchés) : un `MessageDeleted` pour un salon qui n'a qu'un message purgé, un `MessagesBulkDeleted` (`MESSAGE_DELETE_BULK`) pour un salon qui en a plusieurs (**hypothèse, UR-027**). Permis pour un utilisateur qui n'est pas membre ; `10013` pour un utilisateur inconnu du fake ; le **bot** et le **propriétaire** sont refusés en `50013` (hypothèse, comme le kick : UR-019/UR-027) : règle provisoire unique bot ou propriétaire stocké (`IsProtectedMember`, amendement 04D) ; propriétaire par défaut = utilisateur `owner`. Rebannir un utilisateur déjà banni : 204, la raison est **remplacée**, les messages sont supprimés de nouveau ; **pas de second `GUILD_BAN_ADD`, à confirmer UR-027** : l'état publie un fait interne `BanUpdated` (sans event Discord) quand la raison change ou que des messages sont purgés, et rien si la raison est identique et qu'il n'y a rien à purger. La longueur de `X-Audit-Log-Reason` (512 caractères chez Discord) **n'est pas bornée** par le fake. Un banni ne peut ni être ajouté par `PUT …/members/{user_id}` (`40007`) ni par le seed. Le seed pose un ban par la même opération d'état, sans purge ni entrée au journal REST : `guild.Ban(userId, reason)` (amendement 04E de l'ADR 0004, M1-ADR-04E, UR-031 ; le bot et le propriétaire sont refusés). Manque : `BAN_MEMBERS` et la hiérarchie des rôles (M4-REST-05) ; l'entrée du journal d'audit (M4) |

## /guilds/{id}/bulk-ban

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/guilds/{guild_id}/bulk-ban` | bulk_ban_users_from_guild | `BanGuildUsersAsync` | 🟡 | ✅ | M1-REST-09 : 200 `BulkBanUsersResponse` conforme. `user_ids` requis (au plus 200 uniques : `BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE`, `BASE_TYPE_REQUIRED`), `delete_message_seconds` 0-604800, raison = `X-Audit-Log-Reason` pour chaque ban. Un utilisateur **inconnu du fake, déjà banni, le bot ou le propriétaire** va dans `failed_users` (documenté : « could not be banned or were already banned ») sans rien changer (la raison d'un ban existant est conservée) ; les autres sont bannis comme par le `PUT` (mêmes faits, dans l'ordre de la requête, un seul commit sous verrou) ; `banned_users`/`failed_users` suivent l'ordre de la requête. Protection : règle provisoire unique bot ou propriétaire stocké (`IsProtectedMember`, amendement 04D) ; propriétaire par défaut = utilisateur `owner`. **Aucun** utilisateur banni (liste vide comprise) ⇒ `500000` « Failed to ban users » (documenté), rien n'est écrit ; **statut HTTP 500 et liste vide ⇒ `500000` (plutôt qu'un `50035`) = hypothèses, UR-027**. Manque : `BAN_MEMBERS` **et** `MANAGE_GUILD` (M4-REST-05) |

## /guilds/{id}/channels

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/channels` | list_guild_channels | `GetGuildChannelsAsync` | 🟡 | ✅ | M1-REST-06 : tableau des salons de la guilde (DTO par famille, écrit par un `JsonConverter` fermé : ADR 0006 règle 5 ; chaque élément conforme à une branche du `oneOf` de la spec), par **ID croissant** (pas par position : à confirmer, UR-009), sans threads ni DM ; guilde inconnue ⇒ 404 `10004`, guilde du fake sans le bot ⇒ 403 `50001` (à confirmer, UR-001). **Manque** : filtrage par `VIEW_CHANNEL` (M4-REST-05) ; threads (M4-REST-01) ; `permission_overwrites` toujours `[]` |
| PATCH | `/guilds/{guild_id}/channels` | bulk_update_guild_channels | `ModifyGuildChannelPositionsAsync` | 🟡 | ✅ | M1-REST-06 (ADR 0013 § 4) : tableau `{id, position?, parent_id?, lock_permissions?}` validé en entier (erreurs par indice `0.id`) puis appliqué en un commit, 204 ; `position` seule valeur écrite, **aucun voisin renuméroté** ; `parent_id` à trois états (absent, `null` sort de la catégorie, ID déplace) avec les quatre invariants de parent ; **plusieurs** salons dont le parent change réellement ⇒ 400 `40009` (un parent identique au courant ne compte pas ; un salon cité deux fois compte une fois) ; un `ChannelUpdated` par salon réellement changé, dans l'ordre du tableau (un fait par salon, état final) ; ID inconnu ou d'une autre guilde ⇒ 404 `10003` sans rien écrire. Les refus de parent du lot sont rendus à `N.parent_id` (indice de l'entrée fautive, comme `N.id` du validateur ; le chemin exact chez Discord est une hypothèse à confirmer, UR-009). `40009` : code, message et **statut 400 documentés** (`guild.mdx:961`) ; à confirmer (UR-009) : la lecture « salons **distincts** dont le parent change réellement », un salon cité deux fois, `[]` (204 sans fait), l'ordre des faits, le 404 `10003` d'un ID inconnu, et `id` obligatoire (`BASE_TYPE_REQUIRED`, choix du fake : la spec n'exige rien). **Manque** : `lock_permissions` validé sans effet (M4-REST-05) |
| POST | `/guilds/{guild_id}/channels` | create_guild_channel | `CreateGuildChannelAsync` | 🟡 | ✅ | M1-REST-06 : 201 avec le salon, créé par `CreateGuildChannel` (les invariants du seed y sont : parent, 50 par catégorie, 500 par guilde, position par défaut du groupe de tri, un refus n'alloue aucun ID) pour les types 0, 2, 4, 5, 13, 15 et 16 (media : accepté malgré la spec, ADR 0013 § 1, **non couvert par la conformité** car la spec n'énumère pas 16) ; `name` obligatoire 1-100 (`BASE_TYPE_REQUIRED`/`BASE_TYPE_BAD_LENGTH`), `type` hors énumération de la spec ⇒ `BASE_TYPE_CHOICES`, 14 ⇒ `CHANNEL_TYPE_INVALID` ; bornes par type : topic 1024 (4096 forum), bitrate (`30052`), `user_limit` ; 500 salons ⇒ 400 `30013` (**statut non documenté**, UR-010). Un champ sans objet pour le type est validé puis ignoré. **Manque** : `permission_overwrites` vérifié (type, 100 max) mais non appliqué, ni la reprise des permissions de la catégorie (M4-REST-05) ; `available_tags`, `default_reaction_emoji`, `default_tag_setting` validés et ignorés (M4-REST-01) ; ni `NEWS` ni Community exigés (M4-REST-10) ; codes de champ de parent hypothèses (UR-004, lot A) |

## /guilds/{id}/emojis

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/emojis` | list_guild_emojis | `GetGuildEmojisAsync` | ⬜ | ⬜ | |
| POST | `/guilds/{guild_id}/emojis` | create_guild_emoji | `CreateGuildEmojiAsync` | ⬜ | ⬜ | |
| DELETE | `/guilds/{guild_id}/emojis/{emoji_id}` | delete_guild_emoji | `DeleteGuildEmojiAsync` | ⬜ | ⬜ | |
| GET | `/guilds/{guild_id}/emojis/{emoji_id}` | get_guild_emoji | `GetGuildEmojiAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/emojis/{emoji_id}` | update_guild_emoji | `ModifyGuildEmojiAsync` | ⬜ | ⬜ | |

## /guilds/{id}/incident-actions

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| PUT | `/guilds/{guild_id}/incident-actions` | update_guild_incident_actions |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /guilds/{id}/integrations

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/integrations` | list_guild_integrations | `GetGuildIntegrationsAsync` | ⬜ | ⬜ | |
| DELETE | `/guilds/{guild_id}/integrations/{integration_id}` | delete_guild_integration | `DeleteGuildIntegrationAsync` | ⬜ | ⬜ | |

## /guilds/{id}/invites

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/invites` | list_guild_invites | `GetGuildInvitesAsync` | ⬜ | ⬜ | |

## /guilds/{id}/members

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/members` | list_guild_members | `GetGuildUsersAsync` | 🟡 | ✅ | M1-REST-07 : tableau de `GuildMemberResponse` (conforme, mode strict) par **ID d'utilisateur croissant**, `after` exclusif, `limit` 1–1000 (**défaut 1**, comme la doc ; `NUMBER_TYPE_MIN`/`MAX`/`COERCE`, `NUMBER_TYPE_COERCE` sur `after`) ; NetCord pagine par `after` jusqu'à une page courte. Guilde inconnue `10004`, sans le bot `50001`. Manque : l'intent privilégié `GUILD_MEMBERS` que la doc exige n'est pas contrôlé ; `premium_since` toujours `null`, `pending` toujours `false`, `avatar_decoration_data` et `collectibles` absents |
| PATCH | `/guilds/{guild_id}/members/@me` | update_my_guild_member | `ModifyCurrentGuildUserAsync` | 🟡 | ✅ | M1-REST-07 : modifie le membre du bot ; `nick` (≤ 32, `null` ou `""` l'efface), `avatar` et `banner` (data URI → hash par guilde ; `null` retire), `bio` (≤ 300, validée puis ignorée : un membre n'a pas de bio). 200 `GuildMemberResponse` (forme de `PrivateGuildMemberResponse` sans `permissions`, absent car facultatif) ; publie `MemberUpdated` seulement si une valeur change. Manque : `CHANGE_NICKNAME` (M4-REST-05) ; `GUILD_MEMBER_UPDATE` (M3). Le seul membre possible est le bot : il est toujours membre d'une guilde qu'il voit (amendement 04B), donc pas de `10007` |
| GET | `/guilds/{guild_id}/members/search` | search_guild_members | `FindGuildUserAsync` | 🟡 | ✅ | M1-REST-07 : `query` (requis, 1–100 : `BASE_TYPE_REQUIRED`/`BASE_TYPE_BAD_LENGTH`) = préfixe du **username ou du pseudo de guilde**, sans tenir compte de la casse ; `limit` 1–1000 (défaut 1). Résultats par ID d'utilisateur croissant (**hypothèse** : Discord classe par pertinence, non documenté). Manque : le `global_name` n'est pas comparé (la doc ne cite que username et nick) |
| DELETE | `/guilds/{guild_id}/members/{user_id}` | delete_guild_member | `KickGuildUserAsync` | 🟡 | ✅ | M1-REST-07 : 204, retire l'appartenance (l'utilisateur reste ; ses autres appartenances aussi) et publie `MemberRemoved` (`GUILD_MEMBER_REMOVE` en M3). `10013` pour un ID d'utilisateur inconnu, `10007` s'il existe sans être membre (UR-019). Le **bot lui-même** et le **propriétaire** sont refusés en `50013` (hypothèse, UR-019 ; le bot quitte par `DELETE /users/@me/guilds/{guild_id}`, implémenté en M1-REST-10) : règle provisoire (`IsProtectedMember`, amendement 04D) partagée avec le ban, le `bulk-ban` et le timeout ; propriétaire par défaut = utilisateur `owner`. Depuis M1-06B (amendement 04F) l'opération d'état sépare les deux refus : le **propriétaire** l'est pour tout appelant, « le bot ne s'expulse pas » ne vaut que pour l'appelant `Bot` (aucun changement par REST). Geste jouable par le seed : `guild.RemoveMember(userId)` (appelant `Fixture`, bot compris, sans requête REST ni entrée du journal, un seul `MemberRemoved` ; propriétaire refusé en `InvalidOperationException`). Manque : `KICK_MEMBERS` et la hiérarchie des rôles (M4-REST-05), `X-Audit-Log-Reason` (journal d'audit, M4) |
| GET | `/guilds/{guild_id}/members/{user_id}` | get_guild_member | `GetGuildUserAsync` | 🟡 | ✅ | M1-REST-07 : `GuildMemberResponse` conforme (mode strict) : `user`, `nick`, `roles` (jamais `@everyone`), `joined_at`, `mute`, `deaf`, `flags`, `communication_disabled_until`, `avatar`/`banner` de guilde. `10013` pour un ID d'utilisateur inconnu du fake, puis `10007` pour un utilisateur existant qui n'est pas membre (**ordre à confirmer, UR-019**), `10004`/`50001` pour la guilde. Manque : `premium_since` toujours `null`, `pending` toujours `false`, `avatar_decoration_data` et `collectibles` absents |
| PATCH | `/guilds/{guild_id}/members/{user_id}` | update_guild_member | `ModifyGuildUserAsync` | 🟡 | ✅ | M1-REST-07 : tout est validé (`nick` ≤ 32, `roles` ≤ 350 uniques, `mute`/`deaf`, `channel_id`, `communication_disabled_until` ISO 8601, `flags`) puis appliqué d'un bloc ; 200 `GuildMemberResponse`, `MemberUpdated` publié seulement si une valeur change. `nick` `null`/`""` l'efface ; `roles` remplace la liste (`@everyone` ignoré, rôle inconnu ⇒ `10011` sans rien écrire) ; timeout : passé accepté tel quel, au-delà de 28 jours `50035`, propriétaire ou `ADMINISTRATOR` `50013` (documenté), et **le bot lui-même** (règle provisoire unique « bot ou propriétaire », amendement 04D ; hypothèse, UR-019/UR-030). Manque : `mute`/`deaf` sont **stockés tels quels** (Discord répond 400 si le membre n'est pas en vocal, mais les voice states ne sont pas modélisés) ; `channel_id` validé puis ignoré (déplacement vocal) ; `flags` stockés sans masque ; permissions (`MANAGE_NICKNAMES`, `MANAGE_ROLES`, `MODERATE_MEMBERS`…) et hiérarchie : M4-REST-05 ; `GUILD_MEMBER_UPDATE` : M3 |
| PUT | `/guilds/{guild_id}/members/{user_id}` | add_guild_member | `AddGuildUserAsync` | 🟡 | ✅ | M1-REST-07 : `access_token` (requis, ≤ 10240), `nick`, `roles` (≤ 250), `mute`, `deaf`, `flags` validés ; l'ajout exige un jeton OAuth2 `guilds.join` et le fake n'a **aucun grant OAuth2** : après `10004`/`50001`, un utilisateur **déjà membre** rend 204 sans rien changer ni publier (documenté : « 204 No Content if the user is already a member », `guild.mdx:1048` ; NetCord rend `null`) **sans regarder le jeton** (l'ordre jeton/déjà-membre est une hypothèse, UR-019), tout autre cas rend `50025` (comme le group DM de `POST /users/@me/channels`, hypothèse, UR-019). Jamais de 201 ; pour faire entrer un utilisateur, utiliser le seed (`guild.Member(userId)`). **M1-REST-09** : un utilisateur **banni** de la guilde rend `403` `40007` « The user is banned from this guild » (code documenté, statut hypothèse, UR-027), contrôlé avant « déjà membre » (un banni n'est jamais membre). À reprendre si des grants OAuth2 sont modélisés |
| DELETE | `/guilds/{guild_id}/members/{user_id}/roles/{role_id}` | delete_guild_member_role | `RemoveGuildUserRoleAsync` | 🟡 | ✅ | M1-REST-07 : 204 ; idempotent (rôle non porté : 204 sans fait). Contrôles dans l'ordre guilde → membre `10013`/`10007` → `@everyone` `50028` → rôle `10011` (rôle d'une autre guilde compris). Publie `MemberUpdated` quand le rôle est retiré. Manque : `MANAGE_ROLES` et la hiérarchie (M4-REST-05) ; rôles `managed` non refusés ; `GUILD_MEMBER_UPDATE` : M3 |
| PUT | `/guilds/{guild_id}/members/{user_id}/roles/{role_id}` | add_guild_member_role | `AddGuildUserRoleAsync` | 🟡 | ✅ | M1-REST-07 : 204 ; idempotent (rôle déjà porté : 204 sans fait) ; mêmes contrôles et même ordre que le `DELETE`. Le rôle est ajouté en fin de `roles`. Mêmes manques (permissions, hiérarchie, `GUILD_MEMBER_UPDATE`) |

## /guilds/{id}/messages

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/messages/search` | guild_search | `SearchGuildMessagesAsync` | ⬜ | ⬜ | |

## /guilds/{id}/new-member-welcome

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/new-member-welcome` | get_guild_new_member_welcome |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /guilds/{id}/onboarding

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/onboarding` | get_guilds_onboarding | `GetGuildOnboardingAsync` | ⬜ | ⬜ | |
| PUT | `/guilds/{guild_id}/onboarding` | put_guilds_onboarding | `ModifyGuildOnboardingAsync` | ⬜ | ⬜ | |

## /guilds/{id}/permissions

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/permissions/member/{user_id}` | get_guild_member_permissions |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/guilds/{guild_id}/permissions/role/{role_id}` | get_guild_role_permissions |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /guilds/{id}/preview

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/preview` | get_guild_preview | `GetGuildPreviewAsync` | 🟡 | ✅ | M1-REST-06 : `GuildPreviewResponse` conforme (mode strict), `approximate_member_count` réel, `approximate_presence_count` toujours 0. Même visibilité que `GET /guilds/{guild_id}` : guilde sans le bot ⇒ 404 `10004` — **à confirmer (UR-001)** : Discord rend peut-être la preview d'une guilde découvrable (Discovery) à un non-membre, que le fake ne modélise pas (aucune notion de guilde publique) ; `approximate_presence_count` toujours 0 : à confirmer (UR-016). **Manque** : `features`, `emojis`, `stickers` vides |

## /guilds/{id}/prune

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/prune` | preview_prune_guild | `GetGuildPruneCountAsync` | ⬜ | ⬜ | |
| POST | `/guilds/{guild_id}/prune` | prune_guild | `GuildPruneAsync` | ⬜ | ⬜ | |

## /guilds/{id}/regions

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/regions` | list_guild_voice_regions | `GetGuildVoiceRegionsAsync` | ⬜ | ⬜ | |

## /guilds/{id}/requests

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/requests` | get_guild_join_requests |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| PATCH | `/guilds/{guild_id}/requests/{request_id}` | action_guild_join_request |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /guilds/{id}/roles

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/roles` | list_guild_roles | `GetGuildRolesAsync` | 🟡 | ✅ | M1-REST-08 : tableau de `GuildRoleResponse` conformes (mode strict : `colors` à trois couleurs, `icon`/`unicode_emoji` `null` écrits, `flags` 0), `@everyone` (ID = guilde, position 0) en premier puis les rôles **par ordre de création** (l'ordre n'est pas documenté : à confirmer (UR-024)). `10004` guilde inconnue, `50001` guilde sans le bot ; `GET /guilds/{guild_id}` rend les mêmes rôles. **Manque** : `tags` (rôles de bot, d'intégration, de boost) jamais rendus, `managed` toujours `false` ; `GUILD_ROLE_*` : M3 |
| PATCH | `/guilds/{guild_id}/roles` | bulk_update_guild_roles | `ModifyGuildRolePositionsAsync` | 🟡 | ✅ | M1-REST-08 : corps tableau `{id, position?}` validé en entier (erreurs `0.id` : `BASE_TYPE_REQUIRED`/`NUMBER_TYPE_COERCE`, `0.position` : `NUMBER_TYPE_MIN`/`NUMBER_TYPE_COERCE`, `MODEL_TYPE_CONVERT`, `BASE_TYPE_BAD_TYPE` à la racine ; le minimum 0 de `position` est une **hypothèse** : la spec n'en fixe aucun, borne reprise de `PATCH …/channels`, à confirmer (UR-024)), puis contrôlé avant d'écrire, entrée par entrée (rôle inconnu ou d'une autre guilde ⇒ `10011`, **hypothèse** : Discord peut répondre `50035` sur `N.id`, à confirmer (UR-024)), puis appliqué dans l'ordre du tableau ; réponse 200 = **tous** les rôles de la guilde. Positions = **valeurs stockées**, aucune renumérotation des voisins (ADR 0013 § 4) : deux rôles peuvent partager une position (Discord les trie par ID). Un fait `RoleUpdated` par rôle dont la position change réellement (un rôle cité deux fois : un seul, dernière valeur). `@everyone` non déplaçable : une entrée qui change sa position ⇒ 400 `50028` (**code, statut et message à confirmer (UR-024)**) ; position 0 ou absente acceptée. **Manque** : `MANAGE_ROLES` et hiérarchie (M4-REST-05) ; `GUILD_ROLE_UPDATE` : M3 |
| POST | `/guilds/{guild_id}/roles` | create_guild_role | `CreateGuildRoleAsync` | 🟡 | ✅ | M1-REST-08 : 200 avec le rôle (la spec ne liste pas de 201) ; tous les champs facultatifs : `name` 1-100 (défaut `new role`), `permissions` chaîne ou entier (défaut = permissions d'`@everyone`, documenté ; `BIGINT_TYPE_COERCE` « Value "x" is not int64. » sinon, **forme à confirmer (UR-024)**), `color` (déprécié) et `colors` 0-16777215 (un `tertiary_color` impose le style holographique 11127295/16759788/16761760, documenté), `hoist`, `mentionable`, `icon` (image → hash, `IMAGE_INVALID`), `unicode_emoji` ≤ 100 (`BASE_TYPE_MAX_LENGTH`). Limite 250 rôles `@everyone` compris ⇒ 400 `30005` (**statut non documenté, comptage d'`@everyone` à confirmer (UR-024)**), avant toute allocation d'ID. Position = au-dessus des rôles existants (`max + 1`) : même règle que le seed, aucune renumérotation des voisins (analogie ADR 0013 § 4) ; **Discord place probablement le rôle en position 1** : à confirmer (UR-024). `RoleCreated` publié. **Manque** : `MANAGE_ROLES` (M4-REST-05) ; `ROLE_ICONS` et `ENHANCED_ROLE_COLORS` **non exigés** (features non modélisées, M4-REST-10) : `icon`, `unicode_emoji` et couleurs secondaire/tertiaire sont acceptés dans toute guilde ; `X-Audit-Log-Reason` ignoré ; `GUILD_ROLE_CREATE` : M3 |
| GET | `/guilds/{guild_id}/roles/member-counts` | guild_role_member_counts |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| DELETE | `/guilds/{guild_id}/roles/{role_id}` | delete_guild_role | `DeleteGuildRoleAsync` | 🟡 | ✅ | M1-REST-08 : 204 ; le rôle disparaît de la guilde **et** de la liste `roles` de tous ses membres dans le même commit ; un seul fait `RoleDeleted`, **pas de `MemberUpdated`** (Discord n'envoie que `GUILD_ROLE_DELETE`, à confirmer (UR-024)). `10011` (rôle inconnu, déjà supprimé ou d'une autre guilde), `10004`/`50001` guilde. `@everyone` non supprimable ⇒ 400 `50028` (**code, statut et message à confirmer (UR-024)**, comme fauxcord), rien n'est modifié. **Manque** : `MANAGE_ROLES` et hiérarchie (M4-REST-05) ; rôles `managed` non protégés ; les surcharges de permissions de salons qui visaient le rôle (M4-REST-05) ; `GUILD_ROLE_DELETE` : M3 |
| GET | `/guilds/{guild_id}/roles/{role_id}` | get_guild_role | `GetGuildRoleAsync` | 🟡 | ✅ | M1-REST-08 : `GuildRoleResponse` conforme (mode strict). `10004`/`50001` d'abord (guilde inconnue / sans le bot), puis `10011` pour un rôle inconnu **ou d'une autre guilde**. `@everyone` lisible. Mêmes manques que la liste (`tags`, `managed`) |
| PATCH | `/guilds/{guild_id}/roles/{role_id}` | update_guild_role | `ModifyGuildRoleAsync` | 🟡 | ✅ | M1-REST-08 : tous les champs facultatifs **et nullables** : `null` ou absent laisse la valeur, sauf `icon`/`unicode_emoji` que `null` efface (ce qu'envoie `ImageProperties.Empty`). `colors` remplace le jeu des trois couleurs (primaire non citée = inchangée), prime sur `color` (déprécié : ne change que la couleur primaire). Mêmes validations que la création, appliquées avant toute écriture. `RoleUpdated` publié **seulement si une valeur change**. `@everyone` modifiable comme un autre rôle (aucune restriction propre : à confirmer (UR-024)). Un `color` seul sur un rôle à gradient ou holographique ne change que la couleur primaire : `secondary_color` et `tertiary_color` sont **conservés** (à confirmer (UR-024)). `10011`, `10004`/`50001`. **Manque** : `MANAGE_ROLES`, hiérarchie et « on ne peut accorder que les permissions que l'on a » (M4-REST-05) ; `ROLE_ICONS`/`ENHANCED_ROLE_COLORS` non exigés (M4-REST-10) ; `GUILD_ROLE_UPDATE` : M3 |

## /guilds/{id}/scheduled-events

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/scheduled-events` | list_guild_scheduled_events | `GetGuildScheduledEventsAsync` | ⬜ | ⬜ | |
| POST | `/guilds/{guild_id}/scheduled-events` | create_guild_scheduled_event | `CreateGuildScheduledEventAsync` | ⬜ | ⬜ | |
| DELETE | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}` | delete_guild_scheduled_event | `DeleteGuildScheduledEventAsync` | ⬜ | ⬜ | |
| GET | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}` | get_guild_scheduled_event | `GetGuildScheduledEventAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}` | update_guild_scheduled_event | `ModifyGuildScheduledEventAsync` | ⬜ | ⬜ | |
| POST | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/exceptions` | create_guild_scheduled_event_exception |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| DELETE | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/exceptions/{exception_id}` | delete_guild_scheduled_event_exception |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| PATCH | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/exceptions/{exception_id}` | update_guild_scheduled_event_exception |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users` | list_guild_scheduled_event_users | `GetGuildScheduledEventUsersAsync` | ⬜ | ⬜ | |
| GET | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users/counts` | count_guild_scheduled_event_users |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/{guild_scheduled_event_exception_id}/users` | list_guild_scheduled_event_exception_users |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /guilds/{id}/soundboard-sounds

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/soundboard-sounds` | list_guild_soundboard_sounds |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; soundboard (rouvrir si NetCord l’ajoute) |
| POST | `/guilds/{guild_id}/soundboard-sounds` | create_guild_soundboard_sound |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; soundboard (rouvrir si NetCord l’ajoute) |
| DELETE | `/guilds/{guild_id}/soundboard-sounds/{sound_id}` | delete_guild_soundboard_sound |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; soundboard (rouvrir si NetCord l’ajoute) |
| GET | `/guilds/{guild_id}/soundboard-sounds/{sound_id}` | get_guild_soundboard_sound |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; soundboard (rouvrir si NetCord l’ajoute) |
| PATCH | `/guilds/{guild_id}/soundboard-sounds/{sound_id}` | update_guild_soundboard_sound |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; soundboard (rouvrir si NetCord l’ajoute) |

## /guilds/{id}/stickers

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/stickers` | list_guild_stickers | `GetGuildStickersAsync` | ⬜ | ⬜ | |
| POST | `/guilds/{guild_id}/stickers` | create_guild_sticker | `CreateGuildStickerAsync` | ⬜ | ⬜ | |
| DELETE | `/guilds/{guild_id}/stickers/{sticker_id}` | delete_guild_sticker | `DeleteGuildStickerAsync` | ⬜ | ⬜ | |
| GET | `/guilds/{guild_id}/stickers/{sticker_id}` | get_guild_sticker | `GetGuildStickerAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/stickers/{sticker_id}` | update_guild_sticker | `ModifyGuildStickerAsync` | ⬜ | ⬜ | |

## /guilds/{id}/templates

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/templates` | list_guild_templates | `GetGuildTemplatesAsync` | ⬜ | ⬜ | |
| POST | `/guilds/{guild_id}/templates` | create_guild_template | `CreateGuildTemplateAsync` | ⬜ | ⬜ | |
| DELETE | `/guilds/{guild_id}/templates/{code}` | delete_guild_template | `DeleteGuildTemplateAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/templates/{code}` | update_guild_template | `ModifyGuildTemplateAsync` | ⬜ | ⬜ | |
| PUT | `/guilds/{guild_id}/templates/{code}` | sync_guild_template | `SyncGuildTemplateAsync` | ⬜ | ⬜ | |

## /guilds/{id}/threads

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/threads/active` | get_active_guild_threads | `GetActiveGuildThreadsAsync` | ⬜ | ⬜ | |

## /guilds/{id}/vanity-url

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/vanity-url` | get_guild_vanity_url | `GetGuildVanityInviteAsync` | ⬜ | ⬜ | |

## /guilds/{id}/voice-states

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/voice-states/@me` | get_self_voice_state | `GetCurrentGuildUserVoiceStateAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/voice-states/@me` | update_self_voice_state | `ModifyCurrentGuildUserVoiceStateAsync` | ⬜ | ⬜ | |
| GET | `/guilds/{guild_id}/voice-states/{user_id}` | get_voice_state | `GetGuildUserVoiceStateAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/voice-states/{user_id}` | update_voice_state | `ModifyGuildUserVoiceStateAsync` | ⬜ | ⬜ | |

## /guilds/{id}/webhooks

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/webhooks` | get_guild_webhooks | `GetGuildWebhooksAsync` | ⬜ | ⬜ | |

## /guilds/{id}/welcome-screen

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/welcome-screen` | get_guild_welcome_screen | `GetGuildWelcomeScreenAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/welcome-screen` | update_guild_welcome_screen | `ModifyGuildWelcomeScreenAsync` | ⬜ | ⬜ | |

## /guilds/{id}/widget

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/widget` | get_guild_widget_settings | `GetGuildWidgetSettingsAsync` | ⬜ | ⬜ | |
| PATCH | `/guilds/{guild_id}/widget` | update_guild_widget_settings | `ModifyGuildWidgetSettingsAsync` | ⬜ | ⬜ | |

## /guilds/{id}/widget.json

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/widget.json` | get_guild_widget | `GetGuildWidgetAsync` | ⬜ | ⬜ | |

## /guilds/{id}/widget.png

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/guilds/{guild_id}/widget.png` | get_guild_widget_png |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /interactions

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/interactions/{interaction_id}/{interaction_token}/callback` | create_interaction_response | `SendInteractionResponseAsync` | 🟡 | ✅ | M2-02, ADR 0007 § 3 et 5. **Route à jeton** (amendement 04B de l'ADR 0004) : l'ID et le jeton de la route donnent la portée, sans `GuildAccess` ni `StateCaller` (l'état, `RespondToInteraction`, est dans la liste blanche de `RestIsolationTests`), sans contrôle d'appartenance du bot ; l'inventaire accepte `Bot` ou anonyme. Corps **JSON ou multipart** (`payload_json` + `files[n]`), lu par le lecteur unique de l'étape 3 (`InteractionCallbackValidators`, le même que l'entrée inline du transport `Http`) : `type` requis parmi 1, 4, 5, 6, 7, 8, 9, 12, 13 (`BASE_TYPE_REQUIRED`, `BASE_TYPE_CHOICES`), `data` lu selon le type (message de 4/5/7 : `content` ≤ 2000, embeds, `allowed_mentions`, `attachments`, `flags` ; ≤ 25 choix pour 8 ; modal pour 9 ; ignoré pour 1/6/12/13), `50006` pour un 4 vide, `50109`, `50035` (`interaction_id`, `with_response`). État, dans l'ordre : interaction ou jeton inconnu **`10062`** → délai de 3 s (borne exclusive, comparé à l'horloge du fake, jamais attendu) **`10062`** → réponse initiale déjà donnée **`40060`** → type de callback non permis pour le type d'interaction **`50035`** sur `type` (`BASE_TYPE_CHOICES` « Value must be one of (…). » : forme **hypothèse**) → salon (`10003`) ou message du composant (`10008`). Un refus ne commit rien mais est gardé avec l'interaction (`InteractionResult.RejectedCallbacks`, durée écoulée de la règle). Succès : `204`, ou **`200` `InteractionCallbackResponse`** avec `with_response=true` (NetCord écrit `?with_response=True` ; `interaction` : `id`, `type`, `response_message_id`/`_loading`/`_ephemeral` quand un message existe, `activity_instance_id` pour 12 ; `resource` seulement pour 4 et 7 (message) et 12 (instance), comme la spec — **NetCord déréférence `resource` sans garde : `SendResponseAsync(withResponse: true)` sur un 5/6/8/9 lève chez NetCord**, les tests envoient alors la requête à la main). 4 et 5 créent un message du bot (type 20, 23 pour un menu contextuel) lisible par `GET`, `MessageCreated` publié ; un **éphémère** reste hors du salon (`10008` par les routes de salon, aucun `last_message_id`) mais son fait porte `EPHEMERAL` (la Gateway le filtrera, M3-03) ; 6/7 agissent sur le message source (composants, M2-05) ; 1, 6, 8, 9, 12 acquittent sans fait. Statuts `404` (`10062`), `400` (`40060`, `50035`) : hypothèses corroborées par fauxcord (UR-005). Manque : composants et sondages acceptés mais non modélisés, routes de followups et `@original` (M2-03), types d'interaction composant/modal (M2-05/06), `13` (jamais créé), jeton de 15 min (`50027`, M2-03) |

## /invites

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| DELETE | `/invites/{code}` | invite_revoke | `DeleteInviteAsync` | ⬜ | ⬜ | |
| GET | `/invites/{code}` | invite_resolve | `GetInviteAsync` | ⬜ | ⬜ | |
| GET | `/invites/{code}/target-users` | get_invite_target_users | `GetInviteTargetUsersAsync` | ⬜ | ⬜ | |
| PUT | `/invites/{code}/target-users` | update_invite_target_users | `UpdateInviteTargetUsersAsync` | ⬜ | ⬜ | |
| POST | `/invites/{code}/target-users/bulk-add` | bulk_add_invite_target_users |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| POST | `/invites/{code}/target-users/bulk-delete` | bulk_remove_invite_target_users |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/invites/{code}/target-users/job-status` | get_invite_target_users_job_status | `GetInviteTargetUsersJobStatusAsync` | ⬜ | ⬜ | |
| DELETE | `/invites/{code}/target-users/{user_id}` | remove_invite_target_user |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| PUT | `/invites/{code}/target-users/{user_id}` | add_invite_target_user |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /lobbies

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/lobbies` | create_lobby |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| PUT | `/lobbies` | create_or_join_lobby |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| DELETE | `/lobbies/{lobby_id}` | delete_lobby |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| GET | `/lobbies/{lobby_id}` | get_lobby |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| PATCH | `/lobbies/{lobby_id}` | edit_lobby |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| PATCH | `/lobbies/{lobby_id}/channel-linking` | edit_lobby_channel_link |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| DELETE | `/lobbies/{lobby_id}/members/@me` | leave_lobby |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/lobbies/{lobby_id}/members/@me/invites` | create_linked_lobby_guild_invite_for_self |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/lobbies/{lobby_id}/members/bulk` | bulk_update_lobby_members |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| DELETE | `/lobbies/{lobby_id}/members/{user_id}` | delete_lobby_member |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| PUT | `/lobbies/{lobby_id}/members/{user_id}` | add_lobby_member |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/lobbies/{lobby_id}/members/{user_id}/invites` | create_linked_lobby_guild_invite_for_user |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| GET | `/lobbies/{lobby_id}/messages` | get_lobby_messages |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/lobbies/{lobby_id}/messages` | create_lobby_message |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| PUT | `/lobbies/{lobby_id}/messages/{message_id}/moderation-metadata` | update_lobby_message_external_moderation_metadata |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |

## /oauth2

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/oauth2/@me` | get_my_oauth2_authorization | `GetCurrentAuthorizationInformationAsync` | ⬜ | ⬜ | |
| GET | `/oauth2/applications/@me` | get_my_oauth2_application | `GetCurrentBotApplicationInformationAsync` | ⬜ | ⬜ | |
| GET | `/oauth2/keys` | get_public_keys |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/oauth2/userinfo` | get_openid_connect_userinfo |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## /partner-sdk

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| PUT | `/partner-sdk/dms/{user_id_1}/{user_id_2}/messages/{message_id}/moderation-metadata` | update_user_message_external_moderation_metadata |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/partner-sdk/provisional-accounts/unmerge` | partner_sdk_unmerge_provisional_account |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/partner-sdk/provisional-accounts/unmerge/bot` | bot_partner_sdk_unmerge_provisional_account |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/partner-sdk/token` | partner_sdk_token |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |
| POST | `/partner-sdk/token/bot` | bot_partner_sdk_token |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; Social SDK hors vision |

## /skus

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/skus/{sku_id}/subscriptions` | get_sku_subscriptions | `GetSkuSubscriptionsAsync` | ⬜ | ⬜ | |
| GET | `/skus/{sku_id}/subscriptions/{subscription_id}` | get_sku_subscription | `GetSkuSubscriptionAsync` | ⬜ | ⬜ | |

## /soundboard-default-sounds

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/soundboard-default-sounds` | get_soundboard_default_sounds |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 ; soundboard (rouvrir si NetCord l’ajoute) |

## /stage-instances

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| POST | `/stage-instances` | create_stage_instance | `CreateStageInstanceAsync` | ⬜ | ⬜ | |
| DELETE | `/stage-instances/{channel_id}` | delete_stage_instance | `DeleteStageInstanceAsync` | ⬜ | ⬜ | |
| GET | `/stage-instances/{channel_id}` | get_stage_instance | `GetStageInstanceAsync` | ⬜ | ⬜ | |
| PATCH | `/stage-instances/{channel_id}` | update_stage_instance | `ModifyStageInstanceAsync` | ⬜ | ⬜ | |

## /sticker-packs

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/sticker-packs` | list_sticker_packs | `GetStickerPacksAsync` | ⬜ | ⬜ | |
| GET | `/sticker-packs/{pack_id}` | get_sticker_pack | `GetStickerPackAsync` | ⬜ | ⬜ | |

## /stickers

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/stickers/{sticker_id}` | get_sticker | `GetStickerAsync` | ⬜ | ⬜ | |

## /users

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/users/@me` | get_my_user | `GetCurrentUserAsync` | ✅ | ✅ | Forme `UserPIIResponse` (`discriminator` `"0"`, `mfa_enabled` false, `locale` `en-US`, `verified` true, `email` null). Pas d'identité OAuth2/Bearer (la sécurité `OAuth2` de l'opération ne correspond jamais) ; `flags`, `public_flags`, `accent_color`, `avatar_decoration_data`, `collectibles`, `primary_guild` toujours vides (M1-REST-01) |
| PATCH | `/users/@me` | update_my_user | `ModifyCurrentUserAsync` | 🟡 | ✅ | `username` (2–32 caractères, `BASE_TYPE_BAD_LENGTH`), `avatar`/`banner` (data URI base64 png/jpeg/gif et, écart toléré, webp ; le `data:image/jpg` que NetCord écrit pour un JPEG est accepté comme `jpeg` (M1-DEBT-08) : la doc `reference.mdx` (Image Data) ne liste que JPG, GIF et PNG mais aucune erreur Discord documentée ne permettrait de refuser webp, `null` retire ; hash déterministe dérivé des octets, `a_` pour un GIF) ; fait `UserUpdated` publié (aucun dispatch `USER_UPDATE` avant M3), seulement si une valeur change. Tous les champs optionnels (docs), alors que la spec marque `username` requis (écart documenté, NetCord n'envoie que les champs renseignés). Manque : contenu de l'image non décodé (signature PNG/JPEG… non vérifiée), mots interdits du username (`discord`, `everyone`…), limite de changements de username, discriminator (M1-REST-01) |
| GET | `/users/@me/applications/{application_id}/entitlements` | get_current_user_application_entitlements |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| DELETE | `/users/@me/applications/{application_id}/role-connection` | delete_application_user_role_connection |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| GET | `/users/@me/applications/{application_id}/role-connection` | get_application_user_role_connection | `GetCurrentUserApplicationRoleConnectionAsync` | ⬜ | ⬜ | |
| PUT | `/users/@me/applications/{application_id}/role-connection` | update_application_user_role_connection | `UpdateCurrentUserApplicationRoleConnectionAsync` | ⬜ | ⬜ | |
| POST | `/users/@me/channels` | create_dm | `CreateGroupDMChannelAsync`, `GetDMChannelAsync` | 🟡 | ✅ | DM 1:1 : get-or-create (même salon au 2e appel, fait `ChannelCreated` publié une seule fois — aucun dispatch avant M3 ; Discord n'envoie pas `CHANNEL_CREATE` pour un DM, `events/gateway-events.mdx` « Sent when a new guild channel is created » : M3 devra ignorer le `ChannelCreated` d'un DM), `recipient_id` accepté en nombre (NetCord) ou en chaîne, `10013` si `recipient_id` inconnu (comportement fauxcord, non vérifié sur Discord), `50035` (`BASE_TYPE_REQUIRED`/`NUMBER_TYPE_COERCE`). **`recipient_id` = le bot lui-même** (ADR 0014, § 2, invariant 3 ; M1-REST-02C1) : 403 `50007` (« Cannot send messages to this user »), aucun salon créé, après `10013` dont il est exclusif ; **à confirmer (UR-003)** : cas et statut 403 (un DM avec soi-même est supposé refusé comme un DM vers un bot). Group DM : la **création** n'est pas simulable, le fake n'a aucun grant OAuth2 (`gdm.join`), donc tout `access_tokens` non vide est refusé avec `50025` (HTTP 403 : documenté pour `50025` dans `merging-accounts.mdx:347`, non vérifié pour un group DM) ; `access_tokens: []` est traité comme absent. Un group DM existant se sème (`Seed.GroupDMChannel`) et se lit par `GET /channels/{channel_id}` ; à confirmer (UR-022). Manque : DM vers un autre bot (`50007`, UR-003), option de seed « DM refusé » (M1-REST-01) |
| GET | `/users/@me/connections` | list_my_connections | `GetCurrentUserConnectionsAsync` | ⬜ | ⬜ | |
| GET | `/users/@me/guilds` | list_my_guilds | `GetCurrentUserGuildsAsync` | 🟡 | ✅ | M1-REST-10 : les guildes dont le bot est **membre** (`withBot: false` : absente ; départ puis réinscription par le seed : suit), au format `MyGuildResponse` (`id`, `name`, `icon`, `banner`, `owner`, `permissions` chaîne, `features` `[]` ; `icon`/`banner` toujours écrits, `null` sans valeur) ; `with_counts` (NetCord écrit `True`/`False`) ajoute `approximate_member_count` (bot compris) et `approximate_presence_count` (0). `limit` 1–200 (défaut 200), `before`/`after` snowflakes, `shard` entier ≥ 0 (validé et **ignoré**), erreurs `50035` regroupées. Pagination dans l'ordre des IDs : sans curseur ou avec `after` ⇒ croissant ; **`before` seul ⇒ les `limit` guildes les plus proches en dessous, en ordre décroissant** ; `before` et `after` ensemble ⇒ intersection, croissante. **L'ordre décroissant est choisi pour que le paginateur de NetCord fonctionne** (`QueryPaginationAsyncEnumerable` prend le dernier élément d'une page comme curseur suivant : un ordre croissant produirait des doublons ou des guildes manquantes) ; **Discord ne le documente pas**. Autre possibilité : Discord rend des pages croissantes, les plus proches sous le curseur ; `PaginationDirection.Before` de NetCord serait alors fautif et le fake masquerait ce bogue. **`permissions` synthétique tant que M4-REST-05 n'existe pas** : OU des bits stockés d'`@everyone` (par défaut `1071698660929`) et des rôles du bot, sans expansion `ADMINISTRATOR`/propriétaire ni overwrite. **`owner` = le bot est le propriétaire stocké** de la guilde (`Seed.Guild(…, ownerId: discord.ApplicationId)`) ; par défaut le propriétaire est un utilisateur `owner` qui n'est pas le bot, donc `owner: false`, cohérent avec `owner_id` de `GET /guilds/{id}` (amendement 04D de l'ADR 0004, UR-029 ; `approximate_member_count` compte le bot et le propriétaire). **À confirmer (UR-025)** : ordre d'une page `before` et de `before`+`after`, défaut 200 sans `limit`. Manque : `features`, `permissions` réelles (M4-REST-05), filtre `shard` (grand sharding), présence |
| DELETE | `/users/@me/guilds/{guild_id}` | leave_guild | `LeaveGuildAsync` | 🟡 | ✅ | M1-REST-10 : 204 ; l'appartenance du bot est retirée dans **un** commit qui publie `MemberRemoved` pour l'utilisateur du bot (M3-03 en tirera `GUILD_DELETE` : pas de nouveau fait, le retrait du bot est déjà reconnaissable à `User.Id`, symétrique de `MemberAdded` pour `GUILD_CREATE`, ADR 0004 04B § 3 ; les docs disent « Guild Delete **et** Guild Member Remove »). La guilde, ses salons, rôles, messages et autres membres **restent dans l'état** ; ensuite `GET /guilds/{id}` rend `10004` (profil « masquée »), les sous-ressources et salons `50001`, la liste ne la montre plus, un second `DELETE` rend `10004`, et `guild.Member(discord.ApplicationId)` du seed réinscrit le bot (`MemberAdded`). Le seed retire aussi le bot, sans requête REST, par `guild.RemoveMember(discord.ApplicationId)` (M1-06B, amendement 04F) : même fait `MemberRemoved`, mêmes effets REST (la traduction Gateway, dont l'écart `GUILD_MEMBER_REMOVE`, reste à M3-03, UR-025). `10004` aussi pour une guilde inconnue ou **sans le bot** (ligne « hypothèse » du tableau 04B), `50035` `guild_id` non snowflake. **Propriétaire** : refusé en 400 `50055` quand le propriétaire de la guilde est le bot (`Seed.Guild(…, ownerId: discord.ApplicationId)` ; hypothèse, UR-025 : Discord refuse bien le départ du propriétaire, mais aucune source épinglée ne donne le code ni le statut) ; une guilde seedée par défaut a pour propriétaire un utilisateur `owner` qui n'est pas le bot : elle se quitte, et le propriétaire reste membre (amendement 04D de l'ADR 0004, UR-029). Manque : `GUILD_DELETE`/`GUILD_MEMBER_REMOVE` côté Gateway (M3-03), invalidation des interactions en cours |
| GET | `/users/@me/guilds/{guild_id}/member` | get_my_guild_member | `GetCurrentUserGuildUserAsync` | ➖ | ✅ | **Réservé à un jeton OAuth2** : la spec ne déclare que `security: [{"OAuth2": ["guilds.members.read"]}]` (`specs/openapi.json`, `get_my_guild_member`, **sans** `BotToken`, contrairement à `list_my_guilds` et `leave_guild`) et la doc dit « Requires the `guilds.members.read` OAuth2 scope » (`developers/resources/user.mdx:320`). Le fake n'a pas d'identité Bearer (ADR 0005 ; « OAuth2 utilisateur complet » est un non-objectif, `vision.md:84`) : le pipeline répond **401** `{"message":"401: Unauthorized","code":0}` au bot, sans handler ni état lu (testé via `GetCurrentUserGuildUserAsync`). Le 401 d'un jeton Bot sur une route OAuth2 est une hypothèse : **fauxcord répond 403 `50001`** pour un appelant sans jeton OAuth2 `guilds.members.read` (`fauxcord/src/routes/users.ts:318-324`), le fake 401 `0` ; à trancher par UR-025. À reprendre si des identités Bearer et leurs scopes sont modélisées |
| GET | `/users/{user_id}` | get_user | `GetUserAsync` | ✅ | ✅ | Forme `UserResponse` (`bot` omis pour un humain, pas de champs de compte) ; `10013` si l'utilisateur n'existe pas dans l'état (seed ou identité du bot), `50035` `NUMBER_TYPE_COERCE` (`Value "abc" is not snowflake.`) si `user_id` n'est pas un snowflake. Champs de profil riches toujours vides (M1-REST-01) |

## /voice

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| GET | `/voice/regions` | list_voice_regions | `GetVoiceRegionsAsync` | ⬜ | ⬜ | |

## /webhooks

| Method | Path | operationId | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| DELETE | `/webhooks/{webhook_id}` | delete_webhook | `DeleteWebhookAsync` | ⬜ | ⬜ | |
| GET | `/webhooks/{webhook_id}` | get_webhook | `GetWebhookAsync` | ⬜ | ⬜ | |
| PATCH | `/webhooks/{webhook_id}` | update_webhook | `ModifyWebhookAsync` | ⬜ | ⬜ | |
| DELETE | `/webhooks/{webhook_id}/{webhook_token}` | delete_webhook_by_token | `DeleteWebhookWithTokenAsync` | ⬜ | ⬜ | |
| GET | `/webhooks/{webhook_id}/{webhook_token}` | get_webhook_by_token | `GetWebhookWithTokenAsync` | ⬜ | ⬜ | |
| PATCH | `/webhooks/{webhook_id}/{webhook_token}` | update_webhook_by_token | `ModifyWebhookWithTokenAsync` | ⬜ | ⬜ | |
| POST | `/webhooks/{webhook_id}/{webhook_token}` | execute_webhook | `ExecuteWebhookAsync`, `SendInteractionFollowupMessageAsync` | ⬜ | ⬜ | |
| POST | `/webhooks/{webhook_id}/{webhook_token}/github` | execute_github_compatible_webhook |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |
| DELETE | `/webhooks/{webhook_id}/{webhook_token}/messages/@original` | delete_original_webhook_message | `DeleteInteractionResponseAsync` | ⬜ | ⬜ | |
| GET | `/webhooks/{webhook_id}/{webhook_token}/messages/@original` | get_original_webhook_message | `GetInteractionResponseAsync` | ⬜ | ⬜ | |
| PATCH | `/webhooks/{webhook_id}/{webhook_token}/messages/@original` | update_original_webhook_message | `ModifyInteractionResponseAsync` | ⬜ | ⬜ | |
| DELETE | `/webhooks/{webhook_id}/{webhook_token}/messages/{message_id}` | delete_webhook_message | `DeleteInteractionFollowupMessageAsync`, `DeleteWebhookMessageAsync` | ⬜ | ⬜ | |
| GET | `/webhooks/{webhook_id}/{webhook_token}/messages/{message_id}` | get_webhook_message | `GetInteractionFollowupMessageAsync`, `GetWebhookMessageAsync` | ⬜ | ⬜ | |
| PATCH | `/webhooks/{webhook_id}/{webhook_token}/messages/{message_id}` | update_webhook_message | `ModifyInteractionFollowupMessageAsync`, `ModifyWebhookMessageAsync` | ⬜ | ⬜ | |
| POST | `/webhooks/{webhook_id}/{webhook_token}/slack` | execute_slack_compatible_webhook |  | ➖ | ➖ | Non exposé par NetCord @bb5f4e13 |

## Routes NetCord hors spec publique

| Method | Route | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| GET | `/applications/{application_id}/rpc` | `GetApplicationAsync` | ⬜ | ⬜ | Dans l'inventaire du fake (`NetCordOnlyRoutes`, auth Bot) ; handler à venir |
| GET | `/applications/{application_id}/skus` | `GetSkusAsync` | ⬜ | ⬜ | Dans l'inventaire du fake (`NetCordOnlyRoutes`, auth Bot) ; handler à venir |
| POST | `/channels/{channel_id}/attachments` | `CreateGoogleCloudPlatformStorageBucketsAsync` | ⬜ | ⬜ | Dans l'inventaire du fake (`NetCordOnlyRoutes`, auth Bot) ; handler à venir |
| POST | `/guilds` | `CreateGuildAsync` | ⬜ | ⬜ | Dans l'inventaire du fake (`NetCordOnlyRoutes`, auth Bot) ; handler à venir |
| POST | `/guilds/templates/{code}` | `CreateGuildFromGuildTemplateAsync` | ⬜ | ⬜ | Dans l'inventaire du fake (`NetCordOnlyRoutes`, auth Bot) ; nom de paramètre `code` repris de la spec (`GET`) ; handler à venir |
| DELETE | `/guilds/{guild_id}` | `DeleteGuildAsync` | ⬜ | ⬜ | Dans l'inventaire du fake (`NetCordOnlyRoutes`, auth Bot) ; `guild_id` repris de la spec (`GET`/`PATCH`) ; handler à venir |
| POST | `/guilds/{guild_id}/members-search` | `SearchGuildUsersAsync` | 🟡 | ✅ | M1-REST-07B (`Rest/Routes/Members/`, `MemberSearchValidators`, `SearchGuildMembersPage`). Route **hors spec et hors docs** (ni `discord-api-spec` ni `discord-api-docs` ni fauxcord) : le fake suit ce que NetCord écrit et lit (`RestClient.Undocumented.cs`, `GuildUsersSearchPaginationProperties`, `JsonGuildUserInfo`), le reste est **hypothèse, à confirmer (UR-028)**. Corps : `and_query`/`or_query` (objets de termes), `limit` (1–1000, défaut 25), curseur `before`/`after` `{guild_joined_at (ms), user_id}`. Termes : `user_id.or_query`, `usernames.or_query` (préfixe du username, du **nom d'affichage** (`global_name`) **ou** du pseudo, casse ignorée : hypothèse UR-028, le client Discord cherche aussi le nom d'affichage ; `GET members/search` ne le compare pas), `role_ids.or_query`/`and_query` et `guild_joined_at.range.gte/lte` (une seule condition) — **ces deux derniers termes ne sont émis par aucune classe de requête NetCord** (`UserIdsGuildUsersSearchQuery`, `UsernamesGuildUsersSearchQuery`, `SafetySignalsGuildUsersSearchQuery` seulement) : atteignables par un `IGuildUsersSearchQuery` maison ou `SendRequestAsync`, et leur existence comme leur sémantique sont des hypothèses (UR-028) —, `safety_signals` (`communication_disabled_until.range.gte` lu dans l'état ; `unusual_dm_activity_until`, `unusual_account_activity`, `automod_quarantined_username` ne sont jamais vrais) ; un terme inconnu est ignoré ; **deux requêtes NetCord du même type dans un même côté** (deux `UserIdsGuildUsersSearchQuery`) écrivent la clé deux fois (`user_id`…) : `System.Text.Json` n'en garde qu'une, **la dernière**, le fake ne fusionne pas (figé par un test). `and_query` = tous les termes, `or_query` = au moins un, les deux côtés se cumulent. **Ordre = `(joined_at ms, user_id)` décroissant** ; NetCord inverse `before`/`after` (sa direction `Before`, par défaut, envoie `after`) : `after` = les clés **sous** le curseur (les plus récentes d'abord), `before` = les `limit` clés **au-dessus**, les plus proches, rendues en ordre décroissant (NetCord inverse alors la page) ; `before` l'emporte sur `after`. Réponse : `{guild_id, members:[{member, source_invite_code:null, join_source_type:0 (« non spécifié » : absent de l'énum NetCord `GuildUserJoinSourceType` = 3, 5, 6, que NetCord lit sans erreur ; la valeur d'un bot (1 ?) est à confirmer, UR-028), inviter_id:null}], page_result_count, total_result_count}` (NetCord ne lit que `members`). Erreurs : `10004`/`50001` (04B, profil refusée), `50035` (`limit`, termes, curseur : `BIGINT_TYPE_COERCE` pour un entier 64 bits), `50109` (corps absent). Pas de contrat OpenAPI (hors spec) : le scénario de conformité vérifie les objets NetCord. Manque : permissions (`MANAGE_GUILD`/`KICK_MEMBERS`, M4-REST-05), source de jonction réelle, `join_source_type`/`inviter_id`, termes que NetCord n'émet pas (`joined_discord_at`, `source_invite_code`…) |
| POST | `/guilds/{guild_id}/mfa` | `ModifyGuildMfaLevelAsync` | ⬜ | ⬜ | Dans l'inventaire du fake (`NetCordOnlyRoutes`, auth Bot) ; handler à venir |
