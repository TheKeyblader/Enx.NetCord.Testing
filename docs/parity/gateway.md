# Parité Gateway

<!-- Baseline générée le 2026-11-25 depuis discord-api-docs@62ab2d50 (developers/events/gateway*.mdx, topics/opcodes-and-status-codes.mdx) et NetCord@bb5f4e13 (Gateway/GatewayClient.cs, GatewayOpcode.cs). Maintenue ensuite par les agents (skill discord-parity). -->

Légende — `NetCord` : ✔ géré par `GatewayClient` (opcode envoyé/traité, ou `case "EVENT"`), vide sinon. `Fake` : ⬜ à faire · 🟡 partiel · ✅ fait · ➖ hors périmètre · ⛔ bloqué. `Tests` : ⬜ / ✅ (`[Parity("<clé>")]`).

Progression `Fake` (toutes sections, hors ➖) : ✅ **16** · 🟡 **36** · ⬜ **62** · ⛔ **0** — ➖ **12** (M3-03A)

Sémantique transverse à couvrir (lignes de suivi) :

| Clé | Description | Fake | Tests | Notes |
| --- | --- | --- | --- | --- |
| `intents-filter` | Events filtrés selon les intents d'IDENTIFY | 🟡 | ✅ | M3-02 : filtre par session dans la pompe (`EventIntents`, une seule fois, après adhésion et shard) et pour les `GUILD_CREATE` initiaux. M3-03A : intent de guilde ou de DM selon que le dispatch a une guilde (`gateway.mdx`, « List of Intents ») pour `CHANNEL_*` (toujours `GUILDS`, group DM compris, UR-022), `CHANNEL_PINS_UPDATE` (`GUILDS` / `DIRECT_MESSAGES`), `MESSAGE_*` (`GUILD_MESSAGES` / `DIRECT_MESSAGES`, éphémères sous `DIRECT_MESSAGES`), réactions, `TYPING_START` ; testés dans les deux sens. `READY.guilds` sans condition d'intent. Manque : events de M3-03B et suivants (M3-04), `MESSAGE_CONTENT` (ligne `message-content`). |
| `message-content` | `content`/`embeds`/`attachments`/`components`/`poll` vidés sans MESSAGE_CONTENT (sauf DM, mention, auteur = bot) | ⬜ | ⬜ | M3-03A émet `MESSAGE_CREATE`/`_UPDATE` avec le contenu pour toute session ; le filtrage est M3-04 (`GatewayDispatch.Shape` dans `MessageDispatches.WriteMessage`). |
| `privileged-4014` | Intent privilégié non autorisé ⇒ close 4014 | ✅ | ✅ | M3-01. Documenté, faute unique : un intent privilégié non activé pour l'application ferme en 4014 (`gateway.mdx:304`, `gateway.mdx:473`, `opcodes-and-status-codes.mdx:51`). Activation simulée par `FakeDiscordOptions.PrivilegedIntents` (les trois par défaut ; `Create` refuse un bit non privilégié). L'ordre entre plusieurs fautes est porté par la ligne `4013`. |
| `shard-routing` | `(guild_id >> 22) % num_shards`, DM ⇒ shard 0 | ✅ | ✅ | M3-01 : `READY.guilds` filtré par shard. M3-02 : `GUILD_CREATE` initiaux et `GUILD_CREATE` d'une arrivée du bot routés vers le seul shard de la guilde (testé avec `ShardedGatewayClient`). M3-03A : tout dispatch de guilde suit la même formule ; un dispatch sans guilde (DM, group DM, message éphémère, `USER_UPDATE`) va au seul shard 0 (testé : message de guilde sur le shard 1, DM et éphémère sur le shard 0). `GET /gateway/bot` : M3-06 (ligne REST). |
| `resume-replay` | RESUME rejoue les dispatchs manqués depuis `seq` | 🟡 | ✅ | M3-01 : la session détachée garde ses dispatchs, `RESUME` les rejoue (`s > seq`) puis envoie `RESUMED` ; testé sur la reprise après un close 4001/4002/4005 et après un close client ≠ 1000. M3-02 : les `GUILD_CREATE` initiaux sont conservés (pas `READY`) et rejoués par un `RESUME` depuis `seq` 1, puis `RESUMED` (observé, UR-039 point 8). Le rejeu d'un event de l'état manqué se teste en M3-05. |
| `heartbeat-timeout` | Pas d'ACK ⇒ NetCord reconnecte (piloté par `TimeProvider`) | ⬜ | ⬜ | |
| `send-rate-limit` | 120 envois / 60 s ⇒ close 4008 | ⬜ | ⬜ | |
| `ready-guild-create` | READY (guildes indisponibles) puis GUILD_CREATE complet par guilde | ✅ | ✅ | M3-02, aligné sur l'observé du 2026-12-06 (UR-002) : `READY.guilds` = `{id, unavailable: true}` pour chaque guilde du bot sur le shard, sans condition d'intent ; avec `GUILDS`, un `GUILD_CREATE` complet par guilde suit dans la même étape (`s` 2, 3…), et le cache NetCord est rempli (guilde, salons, rôles, membres). Forme : voir `GUILD_CREATE`. |
| `membership-filter` | Un dispatch de guilde passe si le bot en est membre avant **ou** après le fait (ADR 0009, § 5) | 🟡 | ✅ | M3-02 : rien d'une guilde sans le bot n'est dispatché ; son arrivée (`guild.Member(discord.ApplicationId)`, ou `Seed.Guild` avec le bot après `READY`) produit un `GUILD_CREATE` complet ; une session identifiée après l'arrivée ne la reçoit qu'une fois (borne d'`IDENTIFY`). M3-03A : les `CHANNEL_*`, messages, réactions, pins et saisies d'une guilde sans le bot ne sont pas dispatchés (testé pour `CHANNEL_CREATE`). Manque : le départ (`GUILD_DELETE` reçu bien que le bot ne soit plus membre, puis plus rien) avec M3-03B. |

## Opcodes

| Clé | Nom | Client action | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `op 0` | Dispatch | Receive | 🟡 | ✅ | An event was dispatched. M3-01 : enveloppe `{t, s, op, d}`, `s` par session à partir de 1. Émis : `READY`, `RESUMED`, `GUILD_CREATE` (M3-02), puis (M3-03A) `CHANNEL_*`, `CHANNEL_PINS_UPDATE`, `TYPING_START`, `MESSAGE_*`, `MESSAGE_REACTION_*`, `USER_UPDATE` ; les events de guilde, membres, rôles et bans arrivent avec M3-03B. |
| `op 1` | Heartbeat | Send/Receive | 🟡 | ✅ | Fired periodically by the client to keep the connection alive. M3-01 : accepté à tout moment (avant `IDENTIFY` compris), acquitté par op 11, `d` sans effet ; testé aussi avec le minuteur réel de NetCord (intervalle de 5 ms). Le fake n'envoie jamais d'op 1 : NetCord l'ignore (UR-038). |
| `op 2` | Identify | Send | ✅ | ✅ | Starts a new session during the initial handshake. M3-01. Documenté, faute unique (`gateway-events.mdx:71-88`, `opcodes-and-status-codes.mdx:18`) : jeton incorrect ⇒ 4004 (`opcodes-and-status-codes.mdx:42`), `shard` invalide ⇒ 4010 (`opcodes-and-status-codes.mdx:47`, `gateway.mdx:617`), plus de 2 500 guildes sur le shard ⇒ 4011 (`gateway.mdx:614`), intent invalide ⇒ 4013 ou privilégié non activé ⇒ 4014 (`gateway.mdx:304`) ; sinon `READY` dans la même étape. Préfixe `Bot ` toléré ; `properties`, `compress`, `presence` lus sans effet ; `large_threshold` (M3-02) décide `large` et les `members` d'un `GUILD_CREATE` (50 par défaut ; hypothèse hors de cette ligne : un entier hors de 50–250 est ramené dans l'intervalle, à confirmer (UR-083)) ; une session vivante par client et par shard. Hypothèses hors de cette ligne : ordre entre fautes et `intents` absent (ligne `4013`), `d` mal typé ⇒ 4001 (ligne `4001`). |
| `op 3` | Presence Update | Send | 🟡 | ⬜ | Update the client's presence. M3-01 : 4003 avant `IDENTIFY` ; accepté sans effet après (M3-07). |
| `op 4` | Voice State Update | Send | 🟡 | ⬜ | Used to join/leave or move between voice channels. M3-01 : 4003 avant `IDENTIFY` ; accepté sans effet après (M3-07). |
| `op 6` | Resume | Send | 🟡 | ✅ | Resume a previous session that was disconnected. M3-01 : rejeu `s > seq` puis `RESUMED` ; session inconnue, terminée, jeton faux ou encore liée ⇒ op 9 `false` ; `seq` jamais émis ⇒ 4007 ; `RESUME` sur une connexion déjà liée ⇒ 4005. Hypothèses à confirmer (UR-039, points 3, 4, 7, 8 et 10) ; tests dédiés et commandes en M3-05. |
| `op 7` | Reconnect | Receive | ⬜ | ⬜ | You should attempt to reconnect and resume immediately. Commande `RequestReconnect` : M3-05. |
| `op 8` | Request Guild Members | Send | 🟡 | ⬜ | Request information about offline guild members in a large guild. M3-01 : 4003 avant `IDENTIFY` ; accepté sans effet après (`GUILD_MEMBERS_CHUNK` en M3-07). |
| `op 9` | Invalid Session | Receive | 🟡 | ✅ | The session has been invalidated. You should reconnect and identify/resume accordingly. M3-01 : `d: false` en réponse à un `RESUME` refusé ; la connexion reste ouverte et accepte un `IDENTIFY` (à confirmer, UR-039). Commande `InvalidateSession` : M3-05. |
| `op 10` | Hello | Receive | ✅ | ✅ | Sent immediately after connecting, contains the `heartbeat_interval` to use. M3-01 : `FakeDiscordOptions.GatewayHeartbeatInterval` (45 s par défaut, en millisecondes entières). |
| `op 11` | Heartbeat ACK | Receive | ✅ | ✅ | Sent in response to receiving a heartbeat to acknowledge that it has been received. M3-01 : aussitôt, sur la même connexion. |
| `op 31` | Request Soundboard Sounds | Send | ➖ | ➖ | Request information about soundboard sounds in a set of guilds. Absent de `GatewayOpcode` NetCord @bb5f4e13. |
| `op 43` | Request Channel Info | Send | ➖ | ➖ | Request ephemeral channel data for channels in a guild. Absent de `GatewayOpcode` NetCord @bb5f4e13. |

## Close codes

| Clé | Description | Reconnect | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `4000` | Unknown error | true | ⬜ | ⬜ | Par commande seulement (`Disconnect`, M3-05). |
| `4001` | Unknown opcode | true | 🟡 | ✅ | M3-01 : opcode inconnu ou réservé au serveur (0, 7, 9, 10, 11) (`opcodes-and-status-codes.mdx:39`) ; `d` d'`IDENTIFY` ou de `RESUME` mal typé (dont `shard` mal formé) ⇒ 4001 (à confirmer, UR-039, point 12) ; session reprenable, NetCord reprend. |
| `4002` | Decode error | true | 🟡 | ✅ | M3-01 : message binaire, JSON illisible, plus de 4 096 octets (`opcodes-and-status-codes.mdx:40`, `gateway.mdx:52`) ; objet sans `op` entier ⇒ 4002 (à confirmer, UR-039, point 11) ; session reprenable. |
| `4003` | Not authenticated | true | 🟡 | ✅ | M3-01 : op 3, 4, 8, 31 ou 43 avant `IDENTIFY` (un heartbeat y est admis). NetCord n'envoie rien avant `READY` : testé sur une connexion brute. À confirmer (UR-039). |
| `4004` | Authentication failed | false | 🟡 | ✅ | M3-01 : jeton d'`IDENTIFY` différent de celui du bot (`opcodes-and-status-codes.mdx:42`). Un jeton faux dans `RESUME` reçoit op 9 (UR-039, point 3) ; l'ordre entre fautes est porté par la ligne `4013`. |
| `4005` | Already authenticated | true | 🟡 | ✅ | M3-01 : second `IDENTIFY` sur une connexion liée (`opcodes-and-status-codes.mdx:43`) ; la session reste reprenable (UR-039, point 5) ; un `RESUME` sur une connexion liée ferme aussi en 4005 (UR-039, point 10). À confirmer. |
| `4007` | Invalid `seq` | true | 🟡 | ✅ | M3-01 : `RESUME` dont le `seq` dépasse le dernier `s` ; session terminée. À confirmer (UR-039). |
| `4008` | Rate limited | true | ⬜ | ⬜ | Par commande en M3-05 ; automatique (opt-in) en M6-02. |
| `4009` | Session timed out | true | ⬜ | ⬜ | Par commande seulement (M3-05) : pas d'expiration par le temps. |
| `4010` | Invalid shard | false | ✅ | ✅ | M3-01. Documenté, faute unique : `shard` invalide à l'`IDENTIFY` (`opcodes-and-status-codes.mdx:47`) ; le fake refuse `num_shards < 1` ou `shard_id` hors de `[0, num_shards[`, le premier élément étant l'indice à base zéro et le second le total (`gateway.mdx:617`). Hypothèses hors de cette ligne : `shard` mal formé ⇒ 4001 (ligne `4001`), ordre entre fautes (ligne `4013`). |
| `4011` | Sharding required | false | ✅ | ✅ | M3-01 : plus de 2 500 guildes du bot sur le shard (`gateway.mdx:614`, `opcodes-and-status-codes.mdx:48`). |
| `4012` | Invalid API version | false | 🟡 | ✅ | M3-01 : `v` différent de 10 (`opcodes-and-status-codes.mdx:49`). Écart assumé (ADR 0009 § 1) : Discord accepte encore la v9, le fake ne parle que la v10. Pas de `HELLO`, et le close est remis après le premier message du client, que le fake ignore (à confirmer, UR-039, point 13). |
| `4013` | Invalid intent(s) | false | 🟡 | ✅ | M3-01 : bit absent des docs épinglées ⇒ 4013 (`gateway.mdx:304`, `opcodes-and-status-codes.mdx:50`). Hypothèses portées par cette ligne (à confirmer, UR-039, points 1 et 2) : `intents` absent ⇒ 4013, et ordre des contrôles quand plusieurs fautes coexistent — jeton (4004), shard (4010), intents inconnus (4013), intent privilégié (4014), nombre de guildes (4011). |
| `4014` | Disallowed intent(s) | false | ✅ | ✅ | M3-01. Documenté, faute unique : intent privilégié non activé ou non approuvé (`opcodes-and-status-codes.mdx:51`, `gateway.mdx:473`) ; l'activation est `FakeDiscordOptions.PrivilegedIntents`. L'ordre entre fautes est porté par la ligne `4013`. |

## Send events (client → Discord)

| Clé | Description | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- |
| `IDENTIFY` | Triggers the initial handshake with the gateway | ✔ | ✅ | ✅ | M3-01 : voir `op 2` ; ✅ pour le comportement documenté à faute unique (`gateway-events.mdx:71-88`), hypothèses portées par les lignes `4013` et `4001`. |
| `RESUME` | Resumes a dropped gateway connection | ✔ | 🟡 | ✅ | M3-01 : voir `op 6` ; à confirmer (UR-039), tests dédiés en M3-05. |
| `HEARTBEAT` | Maintains an active gateway connection | ✔ | ✅ | ✅ | M3-01 : op 11 aussitôt, avant comme après `IDENTIFY`. |
| `REQUEST_GUILD_MEMBERS` | Requests members for a guild | ✔ | 🟡 | ⬜ | M3-01 : 4003 avant `IDENTIFY`, sans effet après (M3-07). |
| `REQUEST_SOUNDBOARD_SOUNDS` | Requests soundboard sounds in a set of guilds |  | ➖ | ➖ | Opcode absent de `GatewayOpcode` NetCord @bb5f4e13 |
| `REQUEST_CHANNEL_INFO` | Requests ephemeral channel data for channels in a guild |  | ➖ | ➖ | Opcode absent de `GatewayOpcode` NetCord @bb5f4e13 |
| `UPDATE_VOICE_STATE` | Joins, moves, or disconnects the app from a voice channel | ✔ | 🟡 | ⬜ | M3-01 : 4003 avant `IDENTIFY`, sans effet après (M3-07). |
| `UPDATE_PRESENCE` | Updates an app's presence | ✔ | 🟡 | ⬜ | M3-01 : 4003 avant `IDENTIFY`, sans effet après (M3-07). |

## Receive events (Discord → client)

Events documentés : **82** · gérés par NetCord : **71**

| Clé | Description | Intent(s) | NetCord | Fake | Tests | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| `HELLO` | Defines the heartbeat interval | — | ✔ | ✅ | ✅ | M3-01 : voir `op 10`. |
| `READY` | Contains the initial state information | — | ✔ | ✅ | ✅ | M3-01 : `v`, `user` (le bot), `guilds` (`{id, unavailable: true}`, forme observée le 2026-12-06, UR-002 ; filtrées par shard, sans condition d'intent), `session_id` (numéro d'ordre de la session dans le fake, 32 chiffres hexadécimaux), `resume_gateway_url` (hôte sentinelle), `shard` s'il a été envoyé, `application` (`id`, `flags` = 0 ; `flags_new` non émis, NetCord ne le lit pas). `s` = 1. |
| `RESUMED` | Response to [Resume](/developers/events/gateway-events#resume) | — | ✔ | 🟡 | ✅ | M3-01 : après le rejeu, `d: {}`, avec le `s` suivant (à confirmer, UR-039). |
| `RECONNECT` | Server is going away, client should reconnect to gateway and resume | — | ✔ | ⬜ | ⬜ | Commande `RequestReconnect` : M3-05. |
| `RATE_LIMITED` | Application was rate limited for a gateway opcode | — | ✔ | ⬜ | ⬜ |  |
| `INVALID_SESSION` | Failure response to [Identify](/developers/events/gateway-events#identify) or [Resume](/developers/events/gateway-events#resume) or invalid active session | — | ✔ | 🟡 | ✅ | M3-01 : voir `op 9` ; commande `InvalidateSession` en M3-05. |
| `APPLICATION_COMMAND_PERMISSIONS_UPDATE` | Application command permission was updated |  | ✔ | ⬜ | ⬜ |  |
| `AUTO_MODERATION_RULE_CREATE` | Auto Moderation rule was created | AUTO_MODERATION_CONFIGURATION (1<<20) | ✔ | ⬜ | ⬜ |  |
| `AUTO_MODERATION_RULE_UPDATE` | Auto Moderation rule was updated | AUTO_MODERATION_CONFIGURATION (1<<20) | ✔ | ⬜ | ⬜ |  |
| `AUTO_MODERATION_RULE_DELETE` | Auto Moderation rule was deleted | AUTO_MODERATION_CONFIGURATION (1<<20) | ✔ | ⬜ | ⬜ |  |
| `AUTO_MODERATION_ACTION_EXECUTION` | Auto Moderation rule was triggered and an action was executed (e.g. a message was blocked) | AUTO_MODERATION_EXECUTION (1<<21) | ✔ | ⬜ | ⬜ |  |
| `CHANNEL_CREATE` | New guild channel created | GUILDS (1<<0) | ✔ | 🟡 | ✅ | M3-03A : fait `ChannelCreated` d'un salon de guilde ⇒ le DTO REST de sa famille (avec `guild_id`), intent `GUILDS`, routé par shard ; reçu par `GuildChannelCreate` et mis en cache par NetCord. Group DM (seed) : objet group DM de `GET /channels/{id}`, `recipients` compris, sans `guild_id`, shard 0, intent `GUILDS` : à confirmer (UR-022). DM 1:1 : aucun dispatch (docs : « new guild channel »). `permission_overwrites` toujours vide (non modélisé). |
| `CHANNEL_UPDATE` | Channel was updated | GUILDS (1<<0) | ✔ | 🟡 | ✅ | M3-03A : fait `ChannelUpdated` ⇒ salon après le changement, cache NetCord mis à jour ; suppression d'une catégorie : un `CHANNEL_UPDATE` par enfant puis le `CHANNEL_DELETE`. Group DM (renommage, icône) : à confirmer (UR-022). Manque : `CHANNEL_UPDATE` de la catégorie parente quand on y déplace un salon (observé, UR-009 : l'état ne publie pas ce fait, tâche à créer) ; un `PATCH` accepté sans changement ne publie rien (UR-010, PAR-REST-02C). |
| `CHANNEL_DELETE` | Channel was deleted | GUILDS (1<<0) | ✔ | 🟡 | ✅ | M3-03A : fait `ChannelDeleted` ⇒ salon tel qu'il était, retiré du cache NetCord. Le bot qui quitte un group DM : `CHANNEL_DELETE` sans `guild_id`, à confirmer (UR-022). L'ordre `GUILD_UPDATE` avant `CHANNEL_DELETE` d'un salon désigné (UR-016) relève de M3-03B / PAR-REST-04A. |
| `CHANNEL_INFO` | Response to [Request Channel Info](/developers/events/gateway-events#request-channel-info) |  |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `CHANNEL_PINS_UPDATE` | Message was pinned or unpinned | GUILDS (1<<0), DIRECT_MESSAGES (1<<12) | ✔ | 🟡 | ✅ | M3-03A : fait `ChannelPinsUpdated` (pin, unpin, message seedé déjà épinglé) ⇒ `guild_id` (absent en DM), `channel_id`, `last_pin_timestamp` toujours présent, `null` sans pin, six décimales et `+00:00` (observé le 2026-12-06, UR-017) ; `GUILDS` en guilde, `DIRECT_MESSAGES` en DM (testé). Pas d'event à la suppression d'un message épinglé (docs). Ordre relatif du dépin (`CHANNEL_PINS_UPDATE` / `MESSAGE_UPDATE`) non figé, à confirmer (MP-RUN-04, PAR-REST-06A ; UR-032). |
| `THREAD_CREATE` | Thread created, also sent when being added to a private thread | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `THREAD_UPDATE` | Thread was updated | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `THREAD_DELETE` | Thread was deleted | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `THREAD_LIST_SYNC` | Sent when gaining access to a channel, contains all active threads in that channel | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `THREAD_MEMBER_UPDATE` | [Thread member](/developers/resources/channel#thread-member-object) for the current user was updated | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `THREAD_MEMBERS_UPDATE` | Some user(s) were added to or removed from a thread | GUILDS (1<<0), GUILD_MEMBERS (1<<1) privilégié | ✔ | ⬜ | ⬜ |  |
| `ENTITLEMENT_CREATE` | Entitlement was created |  | ✔ | ⬜ | ⬜ |  |
| `ENTITLEMENT_UPDATE` | Entitlement was updated or renewed |  | ✔ | ⬜ | ⬜ |  |
| `ENTITLEMENT_DELETE` | Entitlement was deleted |  | ✔ | ⬜ | ⬜ |  |
| `GUILD_CREATE` | Lazy-load for unavailable guild, guild became available, or user joined a new guild | GUILDS (1<<0) | ✔ | 🟡 | ✅ | M3-02. Cas 1 (initial, après `READY`) et cas 3 (le bot rejoint : `guild.Member(discord.ApplicationId)`, ou `Seed.Guild` avec le bot après `READY`), d'une seule forme (`GuildProjection`) : objet guilde de `GET /guilds/{guild_id}` (`owner_id` du propriétaire stocké, amendement 04D ; `emojis` et `stickers` vides `[]` tant que l'état ne les modélise pas, ADR 0017 en revue, M4-REST-04A) + `joined_at` (du bot), `large` (`member_count` > `large_threshold`), `unavailable: false`, `member_count` (tous les membres), `members`, `channels` (DTO REST, donc avec `guild_id` : à confirmer (UR-084)), et `voice_states`, `threads`, `presences`, `stage_instances`, `guild_scheduled_events`, `soundboard_sounds` vides (non modélisés). `members` : le bot seul sans `GUILD_PRESENCES` (observé le 2026-12-06, UR-002) ; avec, tous jusqu'à `large_threshold`, au-delà le bot et les membres ayant un rôle ou un pseudo (`gateway-events.mdx:188`, aucune présence modélisée ; à confirmer (UR-084)) ; le propriétaire n'est donc dans `members` qu'avec `GUILD_PRESENCES`, contrairement à l'amendement 04D § 4 (UR-084). Intent `GUILDS` ; routé par shard. Manque : cas 2 (guilde redevenue disponible, pas de panne simulée) ; l'arrivée du bot **sans** `GUILD_MEMBER_ADD` reste à confirmer (UR-002, étapes 1 et 2 non jouées). |
| `GUILD_UPDATE` | Guild was updated | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `GUILD_DELETE` | Guild became unavailable, or user left/was removed from a guild | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `GUILD_AUDIT_LOG_ENTRY_CREATE` | A guild audit log entry was created | GUILD_MODERATION (1<<2) | ✔ | ⬜ | ⬜ |  |
| `GUILD_BAN_ADD` | User was banned from a guild | GUILD_MODERATION (1<<2) | ✔ | ⬜ | ⬜ |  |
| `GUILD_BAN_REMOVE` | User was unbanned from a guild | GUILD_MODERATION (1<<2) | ✔ | ⬜ | ⬜ |  |
| `GUILD_EMOJIS_UPDATE` | Guild emojis were updated | GUILD_EXPRESSIONS (1<<3) | ✔ | ⬜ | ⬜ |  |
| `GUILD_STICKERS_UPDATE` | Guild stickers were updated | GUILD_EXPRESSIONS (1<<3) | ✔ | ⬜ | ⬜ |  |
| `GUILD_INTEGRATIONS_UPDATE` | Guild integration was updated | GUILD_INTEGRATIONS (1<<4) | ✔ | ⬜ | ⬜ |  |
| `GUILD_MEMBER_ADD` | New user joined a guild | GUILD_MEMBERS (1<<1) privilégié | ✔ | ⬜ | ⬜ |  |
| `GUILD_MEMBER_REMOVE` | User was removed from a guild | GUILD_MEMBERS (1<<1) privilégié | ✔ | ⬜ | ⬜ |  |
| `GUILD_MEMBER_UPDATE` | Guild member was updated | GUILD_MEMBERS (1<<1) privilégié | ✔ | ⬜ | ⬜ |  |
| `GUILD_MEMBERS_CHUNK` | Response to [Request Guild Members](/developers/events/gateway-events#request-guild-members) |  | ✔ | ⬜ | ⬜ |  |
| `GUILD_ROLE_CREATE` | Guild role was created | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `GUILD_ROLE_UPDATE` | Guild role was updated | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `GUILD_ROLE_DELETE` | Guild role was deleted | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `GUILD_SCHEDULED_EVENT_CREATE` | Guild scheduled event was created | GUILD_SCHEDULED_EVENTS (1<<16) | ✔ | ⬜ | ⬜ |  |
| `GUILD_SCHEDULED_EVENT_UPDATE` | Guild scheduled event was updated | GUILD_SCHEDULED_EVENTS (1<<16) | ✔ | ⬜ | ⬜ |  |
| `GUILD_SCHEDULED_EVENT_DELETE` | Guild scheduled event was deleted | GUILD_SCHEDULED_EVENTS (1<<16) | ✔ | ⬜ | ⬜ |  |
| `GUILD_SCHEDULED_EVENT_USER_ADD` | User subscribed to a guild scheduled event | GUILD_SCHEDULED_EVENTS (1<<16) | ✔ | ⬜ | ⬜ |  |
| `GUILD_SCHEDULED_EVENT_USER_REMOVE` | User unsubscribed from a guild scheduled event | GUILD_SCHEDULED_EVENTS (1<<16) | ✔ | ⬜ | ⬜ |  |
| `GUILD_SOUNDBOARD_SOUND_CREATE` | Guild soundboard sound was created | GUILD_EXPRESSIONS (1<<3) |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `GUILD_SOUNDBOARD_SOUND_UPDATE` | Guild soundboard sound was updated | GUILD_EXPRESSIONS (1<<3) |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `GUILD_SOUNDBOARD_SOUND_DELETE` | Guild soundboard sound was deleted | GUILD_EXPRESSIONS (1<<3) |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `GUILD_SOUNDBOARD_SOUNDS_UPDATE` | Guild soundboard sounds were updated | GUILD_EXPRESSIONS (1<<3) |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `SOUNDBOARD_SOUNDS` | Response to [Request Soundboard Sounds](/developers/events/gateway-events#request-soundboard-sounds) |  |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `INTEGRATION_CREATE` | Guild integration was created | GUILD_INTEGRATIONS (1<<4) | ✔ | ⬜ | ⬜ |  |
| `INTEGRATION_UPDATE` | Guild integration was updated | GUILD_INTEGRATIONS (1<<4) | ✔ | ⬜ | ⬜ |  |
| `INTEGRATION_DELETE` | Guild integration was deleted | GUILD_INTEGRATIONS (1<<4) | ✔ | ⬜ | ⬜ |  |
| `INTERACTION_CREATE` | User used an interaction, such as an [Application Command](/developers/interactions/application-commands) | — | ✔ | ⬜ | ⬜ |  |
| `INVITE_CREATE` | Invite to a channel was created | GUILD_INVITES (1<<6) | ✔ | ⬜ | ⬜ |  |
| `INVITE_DELETE` | Invite to a channel was deleted | GUILD_INVITES (1<<6) | ✔ | ⬜ | ⬜ |  |
| `MESSAGE_CREATE` | Message was created | GUILD_MESSAGES (1<<9), DIRECT_MESSAGES (1<<12) | ✔ | 🟡 | ✅ | M3-03A : fait `MessageCreated` (REST, seed, réponse d'interaction, message système d'un pin) ⇒ l'objet message de la route REST + `guild_id`, `member` partiel de l'auteur (sans `user`), `mentions` avec `member` partiel pour un membre de la guilde (`gateway-events.mdx`, « Message Create Extra Fields ») ; NetCord remplit `Guild`, `Channel`, un auteur et des mentionnés `GuildUser`. `GUILD_MESSAGES` en guilde, `DIRECT_MESSAGES` en DM. Éphémère : au bot sous `DIRECT_MESSAGES`, sans `guild_id` ni `member`, shard 0 (docs ; amendement 07B § 2 ; UR-044). Manque : filtrage `MESSAGE_CONTENT` (M3-04), `channel_type`, `webhook_id`/`application_id`/`interaction_metadata` d'un message d'interaction (M2-15), absence de `member` pour un message de webhook. |
| `MESSAGE_UPDATE` | Message was edited | GUILD_MESSAGES (1<<9), DIRECT_MESSAGES (1<<12) | ✔ | 🟡 | ✅ | M3-03A : fait `MessageEdited` (édition, pin et dépin, crosspost, réponse d'interaction modifiée) ⇒ le message complet (observé, UR-017), mêmes champs que `MESSAGE_CREATE`, `tts` toujours faux (docs) ; éphémère comme `MESSAGE_CREATE`. Manque : comme `MESSAGE_CREATE` ; ordre relatif du dépin non figé (MP-RUN-04). |
| `MESSAGE_DELETE` | Message was deleted | GUILD_MESSAGES (1<<9), DIRECT_MESSAGES (1<<12) | ✔ | 🟡 | ✅ | M3-03A : fait `MessageDeleted` ⇒ `id`, `channel_id`, `guild_id` (absent en DM et pour un éphémère, `IsEphemeral`) ; `GUILD_MESSAGES` en guilde, `DIRECT_MESSAGES` en DM et pour un éphémère ; aussi pour un message unique d'une purge de ban. `MESSAGE_DELETE` d'un éphémère (et shard 0) : à confirmer (UR-044). |
| `MESSAGE_DELETE_BULK` | Multiple messages were deleted at once | GUILD_MESSAGES (1<<9) | ✔ | ✅ | ✅ | M3-03A : fait `MessagesBulkDeleted` (`POST …/messages/bulk-delete`, purge de ban par salon) ⇒ `ids` (supprimés, ordre de la requête), `channel_id`, `guild_id` ; `GUILD_MESSAGES` (la suppression en lot est refusée en DM). |
| `MESSAGE_REACTION_ADD` | User reacted to a message | GUILD_MESSAGE_REACTIONS (1<<10), DIRECT_MESSAGE_REACTIONS (1<<13) | ✔ | 🟡 | ✅ | M3-03A : fait `ReactionAdded` (REST, seed) ⇒ `user_id`, `channel_id`, `message_id`, `guild_id`, `member` complet (en guilde), `emoji` `{id, name}`, `message_author_id`, `burst`, `burst_colors` vide, `type` ; intents de guilde ou de DM (testés). Réaction du bot lui-même reçue par sa session : à confirmer (UR-089). Manque : `animated` d'un emoji personnalisé et couleurs d'une super réaction (emojis non modélisés, M4-REST-04A). |
| `MESSAGE_REACTION_REMOVE` | User removed a reaction from a message | GUILD_MESSAGE_REACTIONS (1<<10), DIRECT_MESSAGE_REACTIONS (1<<13) | ✔ | 🟡 | ✅ | M3-03A : fait `ReactionRemoved` ⇒ `user_id`, `channel_id`, `message_id`, `guild_id`, `emoji`, `burst`, `type`. Retrait de sa propre réaction reçu par la session du bot : à confirmer (UR-089). Manque : `animated` (M4-REST-04A). |
| `MESSAGE_REACTION_REMOVE_ALL` | All reactions were explicitly removed from a message | GUILD_MESSAGE_REACTIONS (1<<10), DIRECT_MESSAGE_REACTIONS (1<<13) | ✔ | ✅ | ✅ | M3-03A : fait `ReactionsCleared` ⇒ `channel_id`, `message_id`, `guild_id`. |
| `MESSAGE_REACTION_REMOVE_EMOJI` | All reactions for a given emoji were explicitly removed from a message | GUILD_MESSAGE_REACTIONS (1<<10), DIRECT_MESSAGE_REACTIONS (1<<13) | ✔ | 🟡 | ✅ | M3-03A : fait `ReactionEmojiCleared` ⇒ `channel_id`, `guild_id`, `message_id`, `emoji`. Manque : `animated` (M4-REST-04A). |
| `PRESENCE_UPDATE` | User was updated | GUILD_PRESENCES (1<<8) privilégié | ✔ | ⬜ | ⬜ |  |
| `STAGE_INSTANCE_CREATE` | Stage instance was created | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `STAGE_INSTANCE_UPDATE` | Stage instance was updated | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `STAGE_INSTANCE_DELETE` | Stage instance was deleted or closed | GUILDS (1<<0) | ✔ | ⬜ | ⬜ |  |
| `SUBSCRIPTION_CREATE` | Premium App Subscription was created |  | ✔ | ⬜ | ⬜ |  |
| `SUBSCRIPTION_UPDATE` | Premium App Subscription was updated |  | ✔ | ⬜ | ⬜ |  |
| `SUBSCRIPTION_DELETE` | Premium App Subscription was deleted |  | ✔ | ⬜ | ⬜ |  |
| `TYPING_START` | User started typing in a channel | GUILD_MESSAGE_TYPING (1<<11), DIRECT_MESSAGE_TYPING (1<<14) | ✔ | 🟡 | ✅ | M3-03A : fait `TypingStarted` (`POST /channels/{id}/typing`) ⇒ `channel_id`, `guild_id`, `user_id`, `timestamp` en secondes Unix, `member` complet en guilde ; intents de guilde ou de DM (testés). Bot destinataire de sa propre saisie (seul geste de saisie modélisé) : à confirmer (UR-089). |
| `USER_UPDATE` | Properties about the user changed |  | ✔ | ✅ | ✅ | M3-03A : fait `UserUpdated` (`PATCH /users/@me`, publié seulement si une valeur change) ⇒ l'utilisateur courant de `GET /users/@me`, sans intent, shard 0 ; NetCord met à jour `Cache.User`. |
| `VOICE_CHANNEL_EFFECT_SEND` | Someone sent an effect in a voice channel the current user is connected to | GUILD_VOICE_STATES (1<<7) | ✔ | ⬜ | ⬜ | voix : payload seulement (pas d’UDP) |
| `VOICE_CHANNEL_START_TIME_UPDATE` | Voice channel start time was updated | GUILDS (1<<0) |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `VOICE_CHANNEL_STATUS_UPDATE` | Voice channel status was updated | GUILDS (1<<0) |  | ➖ | ➖ | Non géré par `GatewayClient` NetCord @bb5f4e13 |
| `VOICE_STATE_UPDATE` | Someone joined, left, or moved a voice channel | GUILD_VOICE_STATES (1<<7) | ✔ | ⬜ | ⬜ |  |
| `VOICE_SERVER_UPDATE` | Guild's voice server was updated |  | ✔ | ⬜ | ⬜ | voix : payload seulement (pas d’UDP) |
| `WEBHOOKS_UPDATE` | Guild channel webhook was created, update, or deleted | GUILD_WEBHOOKS (1<<5) | ✔ | ⬜ | ⬜ |  |
| `MESSAGE_POLL_VOTE_ADD` | User voted on a poll | GUILD_MESSAGE_POLLS (1<<24), DIRECT_MESSAGE_POLLS (1<<25) | ✔ | ⬜ | ⬜ |  |
| `MESSAGE_POLL_VOTE_REMOVE` | User removed a vote on a poll | GUILD_MESSAGE_POLLS (1<<24), DIRECT_MESSAGE_POLLS (1<<25) | ✔ | ⬜ | ⬜ |  |
