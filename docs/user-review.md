# Points à revoir par l'utilisateur

> Tenu par l'orchestrateur, sur `main` (règle « Autonomie et points utilisateur » d'AGENTS.md).
> Les agents ne s'arrêtent pas pour demander : ils tranchent, implémentent et consignent ici ce
> qui mérite un regard humain. Traite les points à ton rythme : remplis le champ **Réponse**
> (ou réponds en session) ; l'orchestrateur passe alors le point en « Traité » et crée les
> tâches qui en découlent.

## Types de points

| Type | Sens | Ce qu'on attend de toi |
| --- | --- | --- |
| `test-manuel` | Comportement du fake fondé sur une hypothèse que les sources hors ligne ne tranchent pas | Lancer la procédure contre le vrai Discord, noter le résultat observé |
| `décision` | Arbitrage fait à ta place (API publique, périmètre, compromis) | Valider ou demander un changement |
| `info` | À savoir, sans action requise (limite connue, dette assumée) | Rien, ou réagir si besoin |

## Format d'un point

```markdown
### UR-NNN — <titre court> (`<type>`)

- **Statut** : Ouvert | Traité (AAAA-MM-JJ)
- **Origine** : <ID de tâche>, <ADR / commit>
- **Concerne** : <lignes de parité (`METHOD /path`, `10003`…)>, <tests (`Class.Method`)>
- **Hypothèse / décision** : ce que le fake fait aujourd'hui, et pourquoi (sources consultées).
- **Procédure** (`test-manuel`) : étapes reproductibles contre le vrai Discord (bot de test,
  guilde de test, appel `curl` ou petit bot NetCord), permissions nécessaires.
- **Résultat attendu** : statut HTTP, `code` JSON, corps, events Gateway et leur ordre.
- **Si différent** : ce qu'il faudra changer (fake, test, matrice).
- **Réponse** : _(à remplir)_ — pour un `test-manuel` : « Observé le AAAA-MM-JJ (sonde | manuel) : … »
```

Pour un `test-manuel`, la ligne de parité concernée reste 🟡 avec la note « à confirmer
(UR-NNN) » tant que le point est ouvert, sauf si les sources officielles suffisent déjà. Une
fois le résultat connu, le test du fake est aligné sur le comportement observé et cite UR-NNN.
La « Réponse » d'un `test-manuel` commence par la date et le moyen de l'observation
(« Observé le 2026-12-10 (sonde) : … ») ; l'observé l'emporte sur les docs qu'il contredit
(`docs/parity/README.md`).

## Prérequis communs aux tests manuels

- Une application Discord **de test** avec son bot (jeton dans `$TOKEN`, ID dans `$APP`).
- Une guilde de test **G1** où le bot est membre, avec un salon texte `$CH1` ; une guilde **G2**
  dont le bot n'est **pas** membre (le retirer après avoir noté `$G2` et un salon `$CH2`).
- Appels REST : `curl -sS -i -H "Authorization: Bot $TOKEN" -H "Content-Type: application/json"
  https://discord.com/api/v10/...` ; noter le statut HTTP, le `code` et l'arbre `errors`.
- Interactions et Gateway : un petit bot NetCord (ou `SampleBot`) connecté, qui journalise les
  dispatchs reçus et le résultat brut de ses réponses.
- **Outil de sonde** ([ADR 0015](adr/0015-real-discord-probe-tool.md), jalon MP) : dès qu'un
  point a son scénario, le dérouler avec `tools/Enx.NetCord.Testing.Probe` depuis un terminal
  hors d'OpenCode (`plan UR-NNN` pour relire, `run UR-NNN`, jeton saisi), puis faire analyser
  le journal (`/probe/analyze`). Pour l'outil : bot **dédié** (membre des seules guildes de la
  liste blanche), un second compte humain pour les bans et expulsions ; pour UR-044, une guilde
  sur le shard 1. Une procédure nouvelle doit rester transcriptible en scénario : étapes
  numérotées, IDs par alias (`$G1`, `$CH1`…), résultat attendu étape par étape.

## Ouverts

### UR-001 — Visibilité d'une guilde sans le bot (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-05, M1-REST-06 ; [ADR 0004, amendement 04B § 2](adr/0004-fake-discord-public-api.md) ; roadmap `PAR-ERR-02`
- **Concerne** : `errors.md` `10004`, `50001` ; `rest.md` `/guilds/{guild_id}…`, `/channels/{channel_id}`, `/applications/{application_id}/guilds/{guild_id}/commands`, `DELETE /users/@me/guilds/{guild_id}`
- **Hypothèse** : guilde elle-même hors du bot ⇒ 404 `10004` (documenté pour `GET` seulement) ;
  sous-ressources, salons et commandes de guilde ⇒ 403 `50001` (observé, non documenté) ;
  départ d'une guilde non membre ⇒ 404 `10004` ; ~~validation `50035` avant `50001`/`10004`~~
  (démenti sur `PATCH /channels/{channel_id}` par UR-004 § 3 ; l'accès passe avant la forme du
  corps, étendu par extrapolation à `/channels/{channel_id}…` et `/guilds/{guild_id}…` :
  amendement 05C de l'ADR 0005, E1/E2) ;
  réponse et followup d'interaction acceptés après le départ du bot tant que le jeton vit.
- **Procédure** :
  1. `GET`, `PATCH {"name":"x"}` et `GET …/preview` sur `/guilds/$G2`, puis `GET /guilds/1` (inexistante).
  2. `GET /guilds/$G2/channels`, `GET /guilds/$G2/members/$APP`, `GET /guilds/$G2/roles`.
  3. `GET /channels/$CH2`, `GET /channels/$CH2/messages`.
  4. `GET /applications/$APP/guilds/$G2/commands`, puis la même chose avec une guilde inexistante.
  5. `DELETE /users/@me/guilds/$G2`.
  6. `PATCH /channels/$CH2` avec un corps mal formé `{"rate_limit_per_user": -1}` : `50035` ou `50001` ?
     **Répondu par UR-004 § 3 (sonde, 2026-12-03) : 403 `50001`** — l'accès passe avant la
     validation, contrairement à l'hypothèse ci-dessous.
  7. Interaction reçue dans G1, puis retirer le bot de G1 et, dans les 15 min, `POST` un followup.
  8. (ajout M1-REST-06) Si G2 est une guilde **publique** (découverte), `GET /guilds/$G2/preview` :
     Discord rend peut-être la preview à un bot non membre ; le fake rend 404 `10004`.
  9. (ajout M1-ADR-05C, E2) `PATCH /guilds/1` `{"name":""}`, puis le même sur `/guilds/$G2` ;
     `POST /guilds/$G2/channels` `{"name":""}`.
- **Résultat attendu** : 1 ⇒ 404 `10004` ; 2-4 ⇒ 403 `50001` (guilde inexistante en 4 ⇒ 404
  `10004`) ; 5 ⇒ 404 `10004` ; 6 ⇒ ~~400 `50035`~~ 403 `50001` (observé, UR-004 § 3) ;
  7 ⇒ followup accepté ; 9 ⇒ 404 `10004` ×2, puis 403 `50001` ; 8 ⇒ 404 `10004`
  (hypothèse du fake ; si 200, la preview d'une guilde découvrable échappe à `GuildAccess`).
- **Si différent** : changer le profil de la famille dans `GuildAccess` (aucun handler à toucher)
  ou l'ordre du pipeline (ADR 0005) ; corriger `errors.md` et les tests concernés.
- **Réponse** : _(à remplir)_

### UR-002 — Bot qui rejoint ou quitte une guilde, côté Gateway (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : [ADR 0004, amendement 04B § 3](adr/0004-fake-discord-public-api.md) ; roadmap `PAR-GW-01` (implémentation en M3-02)
- **Concerne** : `gateway.md` `GUILD_CREATE`, `GUILD_DELETE`, `GUILD_MEMBER_ADD`
- **Hypothèse** : l'arrivée du bot produit un `GUILD_CREATE` complet **sans** `GUILD_MEMBER_ADD`
  pour le bot ; son départ produit un `GUILD_DELETE` avec le seul `id`, **sans** `unavailable`.
- **Procédure** : bot connecté avec les intents `GUILDS` et `GUILD_MEMBERS` (privilégié, à activer
  dans le portail) ; l'inviter dans une guilde, puis l'en expulser ; noter les dispatchs bruts.
- **Résultat attendu** : `GUILD_CREATE` seul à l'arrivée ; `GUILD_DELETE` `{ "id": … }` au départ.
- **Si différent** : ajuster la traduction du fait d'adhésion en M3-02 et l'amendement 04B.
- **Réponse** : _(à remplir)_

### UR-003 — Utilisateurs et DM (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-01 ; roadmap `PAR-REST-01`
- **Concerne** : `rest.md` `POST /users/@me/channels`, `PATCH /users/@me`, `GET /users/@me` ; `errors.md` `10013`, `50007`, `50025`
- **Hypothèse** : `access_tokens` invalide (group DM) ⇒ 403 `50025` ; `recipient_id` inconnu ⇒
  `10013` (fauxcord) ; DM vers soi-même ou un autre bot ⇒ `50007` (vers soi-même : refus d'état
  `CannotMessageUser`, 403 `50007`, décidé par l'ADR 0014 et implémenté en M1-REST-02C1 ; vers
  un autre bot : manque) ; avatar/banner WebP accepté ;
  champs `verified`/`email`/`locale` de `GET /users/@me` pour un bot tels que le fake les rend.
- **Procédure** :
  1. `POST /users/@me/channels` `{"access_tokens":["x"],"nicks":{}}`.
  2. `POST /users/@me/channels` `{"recipient_id":"1"}`, puis avec `$APP`, puis avec l'ID d'un autre bot.
  3. `PATCH /users/@me` `{"avatar":"data:image/webp;base64,<petit webp>"}` (limite de
     changements d'avatar : le faire en dernier).
  4. `GET /users/@me` : copier le JSON complet.
- **Résultat attendu** : 1 ⇒ 403 `50025` ; 2 ⇒ `10013`, puis `50007` deux fois ; 3 ⇒ 200 ;
  4 ⇒ comparer au JSON du fake (`tests/Enx.NetCord.Testing.Tests/Rest/Users/CurrentUserRoutesTests.cs`).
- **Si différent** : corriger les handlers `Routes/Users`, `errors.md` et `rest.md`.
- **Réponse** : _(à remplir)_

### UR-005 — Règles des réponses d'interaction (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-ADR-07 ; [ADR 0007 § règles](adr/0007-interaction-model.md) ; roadmap `PAR-ERR-01`
- **Concerne** : `interactions.md` `rule:*`, `callback:*` ; `errors.md` `40060`, `10062`, `10015`, `50027`, `10008`, `50035`
- **Hypothèse** (tableau de l'ADR 0007) : second callback ⇒ 400 `40060` ; callback après 3 s ou
  jeton d'une autre interaction ⇒ 404 `10062` ; jeton jamais émis ⇒ 401 `50027` (fauxcord :
  404 `10015`) ; jeton > 15 min ⇒ 401 `50027` ; followup avant réponse initiale ⇒ 404 `10015` ;
  `@original` absent (supprimé, ou callback 8/9/12) ⇒ 404 `10008` ; type de callback interdit
  (6/7 hors composant, 9 sur modal, 1 hors `PING`, autre que 8 sur autocomplete) ⇒ 400 `50035` ;
  type 12 accepté hors autocomplete ; `thread_id`/`username`/`avatar_url` d'un followup ignorés ;
  message éphémère inconnu (`10008`) des routes de salon et absent des dispatchs.
  _Suite (2026-12-02)_ : « absent des dispatchs » est contredit par `gateway-events.mdx:1127`
  (le bot reçoit ses éphémères sous `DIRECT_MESSAGES`) ; corrigé par l'amendement 07B, voir UR-044.
- **Procédure** : bot NetCord avec une commande slash `/probe` et un bouton ; pour chaque cas,
  une exécution de `/probe` dont le handler fait l'appel indiqué et journalise l'exception
  `RestException` (statut, `code`) : deux réponses de suite ; réponse après `Task.Delay(3500)` ;
  followup avant réponse ; `GET @original` après une réponse modal ; callback type 6 sur la
  commande ; followup avec `thread_id`/`username` ; réponse éphémère puis
  `GET /channels/{id}/messages/{id}` avec le jeton du bot ; followup après 15 min ; followup
  avec un jeton altéré.
- **Résultat attendu** : les statuts et codes de l'hypothèse.
- **Si différent** : corriger les règles de l'ADR 0007 (amendement), le traitement des
  callbacks et `errors.md`.
- **Réponse** : _(à remplir)_

### UR-008 — Lot A : parent et suppression de catégorie (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-13 ; ADR 0013 § 2, § 3, § 7 ; roadmap `PAR-REST-02`
- **Concerne** : `PATCH`/`DELETE /channels/{channel_id}`, `50035` ; `gateway.md` `CHANNEL_UPDATE`, `CHANNEL_DELETE`, `MESSAGE_DELETE`
- **Hypothèse** : parent inconnu ⇒ `CHANNEL_PARENT_INVALID` ; parent non catégorie ⇒
  `CHANNEL_PARENT_INVALID_TYPE` ; parent donné à une catégorie ⇒ `CHANNEL_PARENT_INVALID` ;
  51ᵉ enfant ⇒ `CHANNEL_PARENT_MAX_CHANNELS` ; à la suppression d'une catégorie, les
  `CHANNEL_UPDATE` des enfants (`parent_id: null`, position inchangée) précèdent le
  `CHANNEL_DELETE` ; supprimer un salon qui contient des messages n'émet aucun `MESSAGE_DELETE`.
- **Procédure** (G1, bot connecté avec l'intent `GUILDS`, qui journalise les dispatchs) :
  1. `PATCH /channels/$CH1` `{"parent_id":"1"}`, puis avec l'ID d'un autre salon texte.
  2. `PATCH` d'une catégorie avec `{"parent_id":"<autre catégorie>"}`.
  3. Créer 50 salons dans une catégorie, puis un 51ᵉ.
  4. Supprimer une catégorie de trois salons ; noter l'ordre des dispatchs et les `position`.
  5. Supprimer un salon contenant des messages ; noter les dispatchs.
- **Résultat attendu** : 1-3 ⇒ 400 `50035` avec les codes ci-dessus ; 4 ⇒ trois
  `CHANNEL_UPDATE` puis `CHANNEL_DELETE` ; 5 ⇒ `CHANNEL_DELETE` seul.
- **Si différent** : corriger `DiscordError.FromStateFailure`, l'ordre des faits de
  `DeleteChannel`, `errors.md` et le § 7 de l'ADR 0013.
- **Réponse** : _(à remplir)_

### UR-009 — Lot B : positions et listing (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-13, M1-REST-06 ; ADR 0013 § 4 ; roadmap `PAR-REST-02`
- **Concerne** : `GET`/`POST`/`PATCH /guilds/{guild_id}/channels`, `PATCH /channels/{channel_id}`, `40009`, `10003` ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Guilds/*`
- **Hypothèse** : position par défaut = suivante du groupe (texte, annonces et forum ensemble ;
  voix et stage ; catégories) ; aucun voisin renuméroté ; un déplacement garde la position ;
  listing rendu par ID ; `40009` ne compte que les `parent_id` différents du parent courant ;
  ID inconnu ⇒ 404 `10003`.
- **Procédure** (guilde neuve) :
  1. Créer texte, voix, catégorie, puis un second texte, sans `position` ; noter chaque `position`.
  2. `GET /guilds/$G1/channels` : noter l'ordre du tableau.
  3. `PATCH /channels/<texte 2>` `{"position":0}` ; relire tous les salons et les dispatchs.
  4. `PATCH /channels/<texte 1>` `{"parent_id":"<catégorie>"}` ; noter sa `position`.
  5. `PATCH /guilds/$G1/channels` avec deux entrées dont une seule change réellement de parent,
     puis deux qui changent, puis `[{"id":"1","position":0}]`.
  6. (ajout M1-REST-06) `PATCH /guilds/$G1/channels` avec `[{"position":1}]` (sans `id`), puis
     le même `id` deux fois avec deux `parent_id` différents, puis `[]`.
- **Résultat attendu** : 1 ⇒ 0, 0, 0, 1 ; 2 ⇒ ordre des ID ; 3 ⇒ un seul `CHANNEL_UPDATE`,
  texte 1 inchangé ; 4 ⇒ position inchangée ; 5 ⇒ 204, puis 400 `40009`, puis 404 `10003` ;
  6 ⇒ 400 `50035` (`id` `BASE_TYPE_REQUIRED`), 400 `40009` (le salon cité deux fois compte une
  fois, mais deux parents), 204 sans `CHANNEL_UPDATE` (hypothèses du fake : lot validé en entier
  puis appliqué en un commit, un `CHANNEL_UPDATE` par salon réellement changé, dans l'ordre du
  tableau).
- **Si différent** : changer la règle de position par défaut ou le tri du listing dans l'état,
  et le § 4 de l'ADR 0013.
- **Réponse** : _(à remplir)_

### UR-010 — Lot C : conversion et bornes par type de salon (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-13 ; ADR 0013 § 1, § 5 ; roadmap `PAR-REST-02` (complète UR-004)
- **Concerne** : `PATCH /channels/{channel_id}`, `POST /guilds/{guild_id}/channels`, `POST /channels/{channel_id}/messages`, `30013`, `30052`, `40058`, `50035`
- **Hypothèse** : conversion 0 → 5 remet `rate_limit_per_user` à 0 et s'applique avant les
  autres champs ; sans `NEWS`, Discord refuse (le fake accepte) ; `topic` > 1024 hors forum ⇒
  `50035` `BASE_TYPE_BAD_LENGTH` ; `user_limit` 100 ⇒ `50035` `NUMBER_TYPE_MAX` ; bitrate trop
  haut ⇒ 400 `30052` ; message dans un salon media ⇒ `40058` ; bitrate par défaut 64000 ;
  `default_thread_rate_limit_per_user` présent et modifiable sur un salon d'annonces (docs
  contradictoires : `channel.mdx:442` vs `guild.mdx:928`).
- **Procédure** :
  1. Guilde Community : `PATCH` d'un salon texte en slowmode 30 avec `{"type":5}` ; copier le JSON. Même appel en guilde non Community.
  2. `{"topic":"<1025 caractères>"}` sur un salon texte, puis sur un forum.
  3. Salon vocal : `{"user_limit":100}`, `{"bitrate":500000}` ; créer un salon vocal sans `bitrate` et lire sa valeur.
  4. `POST` d'un message dans un salon media.
  5. `GET` d'un salon d'annonces : `default_thread_rate_limit_per_user` présent ? puis `PATCH` de ce champ.
  6. (ajout M1-REST-02B1) Champs sans objet pour le type : `PATCH` d'un salon d'annonces
     `{"rate_limit_per_user":5}`, d'un salon vocal `{"topic":"x"}`, d'une catégorie
     `{"nsfw":true}` ; noter statut, JSON et dispatchs.
  7. (ajout M1-REST-02B2) `null` et refus non couverts : sur un salon vocal `{"bitrate":null}`,
     `{"user_limit":null}`, `{"video_quality_mode":null}`, `{"rtc_region":null}` (après l'avoir
     fixé) ; sur un forum `{"default_sort_order":null}`, `{"default_forum_layout":null}`,
     `{"default_tag_setting":"x"}`, `{"available_tags":[{"name":"t"}]}`, `{"flags":2}` ; sur un
     salon texte `{"type":14}`, `{"default_thread_rate_limit_per_user":null}` ; sur un forum
     `{"type":16}`. Noter statut, JSON (le champ est-il remis à zéro, inchangé, effacé ?), code et
     message de champ, dispatchs.
  8. (ajout M1-ADR-05C) `PATCH /channels/$CH1` `{"topic":"<1025 caractères>","rate_limit_per_user":-1}` ;
     `POST /guilds/$G1/channels` `{"name":""}`, puis `{"name":"x","type":14}`.
- **Résultat attendu** : 1 ⇒ `type: 5`, slowmode 0 ou absent (noter le refus en guilde non
  Community) ; 2 ⇒ `50035` puis 200 ; 3 ⇒ `50035`, 400 `30052`, 64000 ; 4 ⇒ `40058` ; 5 ⇒ présent, 200 ;
  6 ⇒ 200, salon inchangé, aucun `CHANNEL_UPDATE` (tests
  `ModifyGuildChannelAsync_TopicAndNsfwOnACategoryOrAVoiceChannel_AreIgnoredWithoutAChange`,
  `UpdateChannel_FieldsTheTypeHasNoUseFor_AreIgnoredWithoutAChange`) ; 7 ⇒ hypothèses du fake :
  `null` laisse inchangés `bitrate`, `user_limit`, `video_quality_mode`, `default_forum_layout`,
  `default_thread_rate_limit_per_user` ; `null` efface `rtc_region` (automatique) et
  `default_sort_order` ; `default_tag_setting` invalide ⇒ `50035` `BASE_TYPE_CHOICES` ; tags et
  `flags` acceptés sans effet visible ; `{"type":14}` et `{"type":16}` ⇒ `50035` `type`
  ~~`CHANNEL_TYPE_INVALID`~~ `BASE_TYPE_CHOICES` « Value must be one of (<types permis>,). »
  (observé pour `{"type":2}`, UR-004 § 2 ; fake aligné par PAR-ERR-03B ; mais un forum, non
  convertible, recevra `CHANNEL_TYPE_CHANGE_INVALID` après PAR-ERR-03G, observé sur un vocal ;
  et la création de type 14 ⇒ 400 `50024`, observé UR-004 2ᵉ exécution § 12.b) (tests
  `Rest/Channels/ModifyChannelTypeTests.cs`, `State/ChannelUpdateStateTests.cs`) ; 8 ⇒ hypothèses
  de l'amendement 05C de l'ADR 0005 : `rate_limit_per_user` seul (`topic` > 1024 jugé en phase 2,
  E9) ; `name` à deux codes (`BASE_TYPE_BAD_LENGTH`, `CHANNEL_NAME_INVALID`, E12) ; `type`
  `BASE_TYPE_CHOICES` (E10).
- **Si différent** : corriger `ChannelTraits`, les refus d'état, `errors.md` ; le résultat de 1
  en guilde non Community fixe le contenu de M4-REST-10.
- **Réponse** : _(à remplir)_

### UR-011 — Messages : codes, statuts et pagination (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-03 (`3aea9b6`…`18f71be`), M1-REST-03B (`3bec8aa`) ; roadmap `PAR-ERR-04`
- **Concerne** : `rest.md` `/channels/{channel_id}/messages…` (7 lignes) ; `errors.md` `50003`, `50005`, `50006`, `50008`, `50024`, `50034`, `50035`, `40033`, `40058` ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Messages/*` (`SendRequest_InvalidField_*`, `SendRequest_InvalidEmbed_*`, `SendRequest_BulkDeleteWithInvalidMessages_*`, `MessageChannelTypeTests`)
- **Hypothèse** :
  - codes de champ `50035` : `MESSAGE_REFERENCE_UNKNOWN_MESSAGE` (réponse à un message
    inexistant), `MAX_EMBED_SIZE_EXCEEDED`, `MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE`,
    `BASE_TYPE_ARRAY_UNIQUE` (doublons du bulk-delete), `URL_TYPE_INVALID_URL`,
    `BASE_TYPE_CHOICES` (`allowed_mentions.parse.N`, `message_reference.type`) ;
  - statuts : `50003` ⇒ 403, `50005` ⇒ 403, `50024` ⇒ 400 ;
  - ~~`50006` (message vide) et `50035` passent avant `10003`/`50001`~~ (inversé par
    l'amendement 05C de l'ADR 0005, d'après UR-004 § 3 : le salon est résolu avant la forme du
    corps, extrapolation E1 ; le message est cherché après, E3) ; `50006` aussi quand une
    édition viderait le message ;
  - en DM, supprimer le message de l'autre partie ⇒ 403 `50003` ;
  - `around` : `limit / 2` messages plus anciens, puis la cible et les suivants ; plusieurs
    curseurs ⇒ `around`, puis `before`, puis `after`, sans erreur ;
  - texte de `50034` repris du message observé de Discord (pas de la table des docs) ; un
    `nonce` numérique est renvoyé en chaîne ;
  - `attachments[].id` à l'édition : un `id` qui est un index `files[n]` désigne un fichier
    téléversé, sinon une pièce existante à conserver.
  - (ajout M1-REST-03B) statut 400 de `50008` (message dans une catégorie), `40058` (forum,
    et aussi salon media : les docs ne citent que le forum) et `40033` (second crosspost) ;
    `GET …/messages` et `bulk-delete` d'une catégorie, d'un forum ou d'un media ⇒ 400 `50024`
    (Discord pourrait rendre `[]` ou `10008`) ; `GET`/`PATCH`/`DELETE`/`crosspost` d'un message
    dans ces salons ⇒ 404 `10008`.
- **Procédure** (G1, `$CH1`, un DM du bot avec un utilisateur qui y a écrit) :
  1. `POST /channels/$CH1/messages` avec chaque corps invalide (réponse à `"message_id":"1"`,
     embed de plus de 6000 caractères, `allowed_mentions` `{"parse":["users"],"users":["1"]}`,
     `parse: ["x"]`, URL d'embed `"x"`) ; relever `errors.<chemin>._errors[0].code`.
  2. `POST …/messages/bulk-delete` avec deux ID identiques ; avec un message de plus de 14 jours
     (noter le texte) ; dans le DM (noter statut et code).
  3. `POST …/messages/{id}/crosspost` sur un message de `$CH1` (salon texte).
  4. `PATCH` du contenu d'un message d'un autre utilisateur ; `PATCH {"content":""}` sur un
     message sans embed ; `PATCH` avec `attachments: [{"id":"<id existant>"}]`.
  5. `POST {}` sur `/channels/1/messages` (inexistant).
  6. `DELETE` du message de l'utilisateur dans le DM.
  7. 7 messages, puis `GET …/messages?around=<4ᵉ>&limit=5` ; puis `?before=A&after=B`.
  8. `POST` avec `"nonce": 123`.
  9. (ajout M1-REST-03B, avec une catégorie `$CAT`, un forum `$FORUM`, un salon d'annonces
     `$NEWS`, un salon media si la guilde est Community) `POST /channels/$CAT/messages`
     `{"content":"x"}`, puis sur `$FORUM` et le media ; `GET /channels/$CAT/messages` puis
     `$FORUM` ; `POST /channels/$CAT/messages/bulk-delete` avec deux ID récents ; deux
     `POST …/crosspost` de suite sur un message de `$NEWS` ; `GET /channels/$CAT/messages/1`.
  10. (ajout M1-ADR-05C) `POST /channels/$CH2/messages` `{}` ; `GET /channels/1/messages?limit=abc` ;
      `PATCH /channels/$CH1/messages/1` `{"content":123}`.
- **Résultat attendu** : 1-2 ⇒ les codes ci-dessus, 400 `50034` et 403 `50003` en DM ; 3 ⇒
  400 `50024` ; 4 ⇒ 403 `50005`, 400 `50006`, pièce conservée ; 5 ⇒ ~~400 `50006`~~ 404 `10003`
  (amendement 05C, E1) ; 10 ⇒ 403 `50001`, 404 `10003`, 400 `50035` (E1, E4, E3) ; 6 ⇒ 403
  `50003` ; 7 ⇒ 2 plus anciens + cible + 2 suivants, puis réponse 200 ; 8 ⇒ `"nonce":"123"` ;
  9 ⇒ 400 `50008`, 400 `40058` (×2), 400 `50024` (×2), 400 `50024`, 200 puis 400 `40033`,
  404 `10008`.
- **Si différent** : corriger `DiscordError`, `Routes/Messages/MessageValidators.cs`,
  `EmbedValidation.cs`, `FakeDiscordState.Messages.cs`, `errors.md`, `rest.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-014 — Réactions : codes et règles d'emoji (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-04 (`912b344`) ; roadmap `PAR-ERR-05`
- **Concerne** : `rest.md` `PUT`/`DELETE …/reactions/{emoji_name}/@me`, `DELETE …/reactions/{emoji_name}/{user_id}`, `GET`/`DELETE …/reactions/{emoji_name}`, `DELETE …/reactions` ; `errors.md` `10014`, `30010`, `50035` ; tests `AddReactionTests`, `RemoveReactionTests`, `ClearReactionsTests`, `ListReactionsTests`
- **Hypothèse** :
  1. `DELETE …/@me`, `…/{user_id}` et `…/{emoji_name}` d'une réaction absente ⇒ 404 `10014` (fauxcord : 204) ; `DELETE …/reactions` sans réaction ⇒ 204.
  2. `GET …/{emoji_name}` d'un emoji que personne n'a utilisé ⇒ `[]`.
  3. Tout emoji personnalisé `name:id` bien formé est accepté, même sans guilde qui le porte (emojis de guilde en M4-REST-04) ; l'alternative serait `10014`.
  4. 21ᵉ emoji distinct ⇒ 400 `30010` ; un emoji déjà présent reste accepté.
  5. `type` hors `{0,1}` ⇒ `50035` `BASE_TYPE_CHOICES`.
  6. « Emoji unicode » = au moins un caractère non ASCII, sans lettre ASCII ni blanc : `é` ou `日本` sont acceptés ; `❤` et `❤️` (sélecteur de variante) comptent comme deux emojis.
  7. ~~Ordre : `50035` d'ID, puis `10014` (emoji mal formé), puis `10003`/`50001`/`10008`.~~
     Inversé par l'amendement 05C de l'ADR 0005 (d'après UR-004 § 3) : salon (`10003`/`50001`,
     E1), puis forme (`10014` d'emoji, E3), puis message (`10008`) ; un ID de message mal formé
     sous un salon inconnu ⇒ `10003` (E7).
- **Procédure** (G1, `$CH1`, un message `$M` du bot) :
  1. `DELETE /channels/$CH1/messages/$M/reactions/%F0%9F%91%8D/@me` sans avoir réagi ; idem `…/{user_id}` et `…/reactions/%F0%9F%91%8D` ; puis `DELETE …/reactions`.
  2. `GET …/reactions/%F0%9F%94%A5`.
  3. `PUT …/reactions/wave:1234/@me` (emoji inexistant).
  4. Poser 21 emojis distincts, puis reposer le 1ᵉʳ.
  5. `GET …/reactions/%F0%9F%91%8D?type=2`.
  6. `PUT …/reactions/%C3%A9/@me` (`é`), puis `❤` puis `❤️` ; `GET` du message : une ou deux réactions ?
  7. `PUT /channels/1/messages/$M/reactions/x/@me` (salon inexistant, emoji mal formé).
  8. (ajout M1-ADR-05C) `PUT /channels/$CH1/messages/1/reactions/x/@me` ;
     `PUT /channels/1/messages/abc/reactions/%F0%9F%91%8D/@me`.
- **Résultat attendu** : 1 ⇒ 404 `10014` ×3, puis 204 ; 2 ⇒ `[]` ; 3 ⇒ 204 ; 4 ⇒ 400 `30010`, puis 204 ; 5 ⇒ 400 `50035` ; 6 ⇒ 204, deux réactions ; 7 ⇒ ~~400 `10014`~~ 404 `10003` (amendement 05C, E1) ; 8 ⇒ 400 `10014` (E3), 404 `10003` (E7).
- **Si différent** : corriger `State/Reactions.cs` (parseur), `FakeDiscordState.Reactions.cs`, `ReactionValidators.cs`, `errors.md`, `rest.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-016 — Réglages de guilde : salons désignés et champs synthétiques (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-06 (`06be6cb`)
- **Concerne** : `rest.md` `GET`/`PATCH /guilds/{guild_id}`, `DELETE /channels/{channel_id}` ; `errors.md` `50035` ; `gateway.md` `GUILD_UPDATE`, `CHANNEL_DELETE` ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Guilds/*`, `State/GuildStateTests.cs`
- **Hypothèse** :
  1. Un réglage qui désigne un salon (`afk_channel_id`, `system_channel_id`, `rules_channel_id`,
     `public_updates_channel_id`, `safety_alerts_channel_id`) exige un salon de la guilde du bon
     type, sinon 400 `50035` avec un code de champ **inventé** `GUILD_CHANNEL_INVALID` ; un seul
     refus est rendu.
  2. Supprimer le salon désigné efface le réglage dans le même commit : `CHANNEL_DELETE` puis
     `GUILD_UPDATE`.
  3. `owner_id` d'une guilde sans propriétaire dans l'état = ID du bot ; `region` = `"deprecated"` ;
     `approximate_presence_count` = 0 ; limites d'une guilde sans boost.
     _Suite (2026-12-02)_ : la partie `owner_id` devient caduque avec l'amendement 04D de l'ADR 0004
     (toute guilde a un propriétaire stocké, cf. UR-029) ; la note de `rest.md` sera corrigée par M1-06.
     _Suite (2026-12-02)_ : UR-029 validé, point 3 clos pour `owner_id` ; seuls `region`,
     `approximate_presence_count` et les limites restent à confirmer.
- **Procédure** (G1, bot `MANAGE_GUILD`, connecté avec l'intent `GUILDS`) :
  1. `PATCH /guilds/$G1` `{"afk_channel_id":"$CH1"}` (salon texte), puis
     `{"system_channel_id":"<salon vocal>"}`, puis les deux à la fois.
  2. `PATCH {"system_channel_id":"$CH1"}`, supprimer `$CH1`, relire la guilde ; noter les dispatchs et leur ordre.
  3. `GET /guilds/$G1?with_counts=true` : copier `owner_id`, `region`, `approximate_*`.
- **Résultat attendu** : 1 ⇒ 400 `50035`, noter le code et le message de champ (et si les deux
  champs sont signalés ensemble) ; 2 ⇒ `system_channel_id: null`, `CHANNEL_DELETE` puis
  `GUILD_UPDATE` ; 3 ⇒ comparer au JSON du fake.
- **Si différent** : corriger `GuildValidators.cs`, `FakeDiscordState.Guilds.cs`/`Channels.cs`,
  `GuildWire.cs`, `errors.md`, `rest.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-017 — Pins et typing : idempotence, ordre des faits, codes (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-05 (`6bf22af`, `81cafda`, merge `eac5253`)
- **Concerne** : `rest.md` `GET …/messages/pins`, `PUT`/`DELETE …/messages/pins/{message_id}`, `POST /channels/{channel_id}/typing` ; `errors.md` `30003`, `50021`, `50024`, `50035` ; `gateway.md` `CHANNEL_PINS_UPDATE`, `MESSAGE_UPDATE`, `MESSAGE_CREATE` ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Pins/*`, `Rest/Typing/TriggerTypingTests.cs`
- **Hypothèse** :
  1. Épingler un message déjà épinglé, ou dépingler un message non épinglé ⇒ 204 sans fait (fauxcord).
  2. Ordre des faits au pin : `MESSAGE_UPDATE` (`pinned: true`), `CHANNEL_PINS_UPDATE`, puis
     `MESSAGE_CREATE` d'un message système type 6 (auteur : le bot, `message_reference` vers le
     message) ; au dépin : `MESSAGE_UPDATE` puis `CHANNEL_PINS_UPDATE`, le message système reste ;
     `last_pin_timestamp` recalculé, `null` quand le dernier pin est retiré. Supprimer un message
     épinglé le retire des pins sans `CHANNEL_PINS_UPDATE` (docs).
  3. `30003` (251ᵉ pin) ⇒ statut 400 ; `50021` (pin d'un message système, tout type autre que 0
     et 19) ⇒ statut 400.
  4. `GET …/messages/pins` et `POST …/typing` sur une catégorie ou un forum ⇒ 400 `50024`
     (cohérent avec UR-011) ; `PUT`/`DELETE pins/{id}` ⇒ 404 `10008`.
  5. `before` illisible ⇒ `50035`, code de champ `DATE_TYPE_PARSE`.
- **Procédure** (G1, `$CH1`, bot connecté avec `GUILDS` + `GUILD_MESSAGES`, qui journalise les dispatchs bruts) :
  1. `PUT /channels/$CH1/messages/pins/$M` deux fois ; `DELETE …/pins/<message jamais épinglé>`.
  2. Épingler `$M`, noter les dispatchs et leur ordre ; dépingler le seul pin, relire `GET /channels/$CH1` (`last_pin_timestamp`).
  3. Épingler 251 messages ; épingler le message « a épinglé un message » (type 6), puis un message de commande slash (type 20).
  4. `GET /channels/$CAT/messages/pins`, `POST /channels/$CAT/typing`, idem sur `$FORUM`.
  5. `GET /channels/$CH1/messages/pins?before=hier` : relever `errors.before._errors[0].code`.
- **Résultat attendu** : 1 ⇒ 204 ×3, un seul message système ; 2 ⇒ l'ordre ci-dessus,
  `last_pin_timestamp: null` ; 3 ⇒ 400 `30003`, 400 `50021`, et noter si le type 20 est accepté ;
  4 ⇒ 400 `50024` ×4 ; 5 ⇒ `DATE_TYPE_PARSE`.
- **Si différent** : corriger `FakeDiscordState.Pins.cs`, `PinValidators.cs`, `DiscordError`,
  `errors.md`, `rest.md` et les tests ; l'ordre des faits fixe la traduction de M3-03.
- **Réponse** : _(à remplir)_

### UR-019 — Membres de guilde : codes, statuts et ordre (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-07 (`2790ada`, `762b99f`, `73b256b`)
- **Concerne** : `rest.md` `/guilds/{guild_id}/members…` (9 lignes) ; `errors.md` `10007`, `10011`, `10013`, `50013`, `50025`, `50028`, `50035` ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Members/*`, `Conformance/Rest/MembersConformanceTests.cs`
- **Hypothèse** :
  1. `GET`/`PATCH`/`DELETE …/members/{user_id}` : utilisateur inexistant ⇒ 404 `10013`,
     utilisateur existant non membre ⇒ 404 `10007`.
  2. Ordre : guilde (`10004`/`50001`) → membre (`10007`) → `@everyone` (`50028`) → rôle (`10011`) ;
     rôle inconnu dans `roles` d'un `PATCH` ⇒ 404 `10011` (pas `50035`), rien n'est modifié.
  3. `PUT`/`DELETE …/roles/{guild_id}` (`@everyone`) ⇒ 400 `50028` ; `@everyone` dans `roles`
     d'un `PATCH` ignoré.
  4. Expulser le bot lui-même ou le propriétaire ⇒ 403 `50013` (souvenir de discord.py, non documenté).
  5. `PUT …/members/{user_id}` (OAuth2) ⇒ toujours 403 `50025` après `10004`/`50001` (pas de grants
     modélisés), sauf utilisateur déjà membre ⇒ 204 sans fait (`guild.mdx:1048`), vérifié
     **avant** le jeton (ordre supposé).
  6. Timeout au-delà de 28 jours ⇒ `50035` avec un code de champ **inventé**
     `GUILD_MEMBER_TIMEOUT_TOO_LONG` ; date illisible (non ISO 8601, ex. `12/25/2026`) ⇒
     `DATE_TYPE_PARSE` (code partagé avec le `before` des pins, UR-017).
  7. `mute`/`deaf`/`channel_id` acceptés hors vocal (Discord : 400, `40032` ?), faute de voice states.
  8. `search` trié par ID d'utilisateur croissant (Discord : pertinence, non documenté).
- **Procédure** (G1, bot avec `MANAGE_ROLES`, `KICK_MEMBERS`, `MODERATE_MEMBERS`, `MANAGE_NICKNAMES`) :
  1. `GET /guilds/$G1/members/1` (inexistant), puis `GET /guilds/$G1/members/<utilisateur réel non membre>`.
  2. `PATCH /guilds/$G1/members/$USER {"roles":["424242"]}` ; `PUT /guilds/$G1/members/<non membre>/roles/424242`.
  3. `PUT /guilds/$G1/members/$USER/roles/$G1` ; `PATCH {"roles":["$G1"]}` puis relire le membre.
  4. `DELETE /guilds/$G1/members/$APP`, puis sur le propriétaire.
  5. `PUT /guilds/$G1/members/$USER {"access_token":"x"}` (membre existant), puis sur un non-membre.
  6. `PATCH {"communication_disabled_until":"<now+29 j>"}`, puis `"tomorrow"` : relever l'arbre `errors`.
  7. `PATCH {"mute":true}` sur un membre hors vocal.
  8. `GET /guilds/$G1/members/search?query=a&limit=10` avec plusieurs membres en `a…`.
- **Ajout M1-ADR-05C** (amendement 05C de l'ADR 0005, E3 : ressource secondaire cherchée après la
  forme du corps) : `PATCH /guilds/$G1/members/1` `{"nick":123}` ⇒ fake 400 `50035` (plutôt que
  `10007`).
- **Résultat attendu** : 1 ⇒ `10013` puis `10007` ; 2 ⇒ 404 `10011`, puis 404 `10007` ; 3 ⇒
  400 `50028`, membre inchangé ; 4 ⇒ 403 `50013` ×2 ; 5 ⇒ 204, puis 403 `50025` ; 6 ⇒ noter codes
  et messages ; 7 ⇒ noter statut et code ; 8 ⇒ noter l'ordre.
- **Si différent** : corriger `FakeDiscordState.Members.cs`, `MemberValidators.cs`, `DiscordError`,
  `errors.md`, `rest.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-022 — Group DM : comportement réel de Discord, lot D (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04C, [ADR 0014, lot D](adr/0014-private-channels-dm-and-group-dm.md) ; roadmap `PAR-REST-05`
- **Concerne** : `rest.md` `GET`/`PATCH`/`DELETE /channels/{channel_id}`, `PUT`/`DELETE /channels/{channel_id}/recipients/{user_id}` ; `errors.md` `10003`, `10013`, `50024`, `50025`, `50035`, `50109` ; `gateway.md` `CHANNEL_CREATE`, `CHANNEL_UPDATE`, `CHANNEL_DELETE` ; tests (M1-REST-02C2, `9e44a0c`) `Rest/Channels/ModifyGroupDmChannelTests`, `Rest/Channels/DeleteGroupDmChannelTests`, `Rest/Recipients/GroupDmRecipientTests`, `Conformance/Rest/RecipientsConformanceTests`
- **Hypothèse** (implémentée par M1-REST-02C2 ; `PUT …/recipients` réussi n'existe pas : 403 `50025` même pour un destinataire déjà présent ou le bot ; codes de longueur `BASE_TYPE_MAX_LENGTH`, erratum ADR 0014) :
  - objet : `owner_id` = le bot, `managed: true`, `application_id` = l'application, `recipients` sans le bot ;
  - limites : 10 participants bot compris, 10 groupes actifs ;
  - `PATCH` : `name: ""` efface, `name: null` ne change rien, `icon: null` retire l'icône, icône
    invalide ⇒ `50035` `IMAGE_INVALID` sur un group DM, ignorée sur tout autre salon ; depuis
    PAR-ERR-03B (amendement 05C de l'ADR 0005, errata ADR 0014) : jugée en phase 1, valeur non
    texte ⇒ `BASE_TYPE_BAD_TYPE` « Value must be of type string. » ; nom de plus de 100 points
    de code ⇒ `BASE_TYPE_BAD_LENGTH` « Must be between 0 and 100 in length. » (déduit de la
    spec) ; champs de guilde ignorés sans validation (UR-064) ;
  - `DELETE` du salon : le bot quitte, 200 avec le salon, puis 404 `10003` ;
  - destinataires : `PUT` sans corps ⇒ `50109` ; ordre structurel → accès → `50024` (hors group
    DM) → `10013` → `50025` ; `DELETE` d'un non-destinataire ⇒ 204 ; `DELETE` du bot = départ ;
  - Gateway : `CHANNEL_CREATE`/`CHANNEL_UPDATE`/`CHANNEL_DELETE` d'un group DM sous l'intent
    `GUILDS` (lecture des docs, `gateway.mdx:320-322` ; alternative : `DIRECT_MESSAGES`), rien au
    retrait d'un destinataire.
- **Procédure** (coûteuse : application de test avec URI de redirection, un ou deux comptes
  utilisateur qui accordent `gdm.join`, échange du code contre un jeton ; bot connecté qui
  journalise les dispatchs bruts) :
  1. `POST /users/@me/channels` `{"access_tokens":["<jeton>"],"nicks":{}}` : copier le JSON, noter les dispatchs.
  2. `PATCH /channels/$GDM` avec `{"name":"x"}`, `{"name":""}`, `{"name":null}`, `{"icon":null}`,
     `{"icon":"data:image/png;base64,xx"}`, `{"topic":"x"}`, `{"icon":5}`, `{"name":"<101 caractères>"}`,
     `{"rate_limit_per_user":-1}` ; puis `{"icon":"data:image/png;base64,xx"}` sur `$CH1`.
  3. `PUT /channels/$GDM/recipients/$USER2` avec `{"access_token":"x"}`, puis sans corps, puis
     `{}`, puis avec un `user_id` inexistant ; même `PUT` sur `$CH1` et sur un DM 1:1.
  4. `DELETE /channels/$GDM/recipients/$USER`, deux fois ; noter les dispatchs.
  5. Dans un autre groupe : `DELETE /channels/$GDM/recipients/$APP`.
  6. `DELETE /channels/$GDM`, puis `GET /channels/$GDM` ; noter les dispatchs.
  7. Refaire 1 et 6 avec le seul intent `GUILDS`, puis le seul `DIRECT_MESSAGES`.
- **Mise à jour M1-ADR-05C** (amendement 05C de l'ADR 0005, note de l'ADR 0014 sous le `PUT`) :
  ordre des routes de destinataires : `channel_id` mal formé, puis accès (`10003`, ou `50001` pour
  un salon de guilde sans le bot), puis forme (`50109`, `50035` réuni), puis `50024`, `10013`,
  `50025` ; un DM ou un group DM ignore les champs de guilde sans les valider (E8).
- **Résultat attendu** : 1 ⇒ `type: 3`, `owner_id` = `$APP`, `managed: true`, `CHANNEL_CREATE` ;
  2 ⇒ nom posé, effacé, inchangé, icône retirée, 400 `50035` `IMAGE_INVALID`, `topic` ignoré, un
  `CHANNEL_UPDATE` par changement, puis 200 sur `$CH1` sans changement ; 3 ⇒ 403 `50025`, 400
  `50109`, noter `{}`, 404 `10013`, 400 `50024` ×2 ; 4 ⇒ 204 ×2, aucun dispatch ; 5 ⇒ 204 et
  `CHANNEL_DELETE` ; 6 ⇒ 200, `CHANNEL_DELETE`, puis 404 `10003` ; 7 ⇒ dispatchs reçus avec
  `GUILDS`, pas avec `DIRECT_MESSAGES` seul.
- **Si différent** : corriger l'ADR 0014, `FakeDiscordState.Channels.cs`, les routes de
  M1-REST-02C2, `errors.md`, `rest.md` et les tests ; si 6 rend 403 `50001`, garder une liste des
  groupes quittés ; si l'intent diffère, ajuster M3-03.
- **Réponse** : _(à remplir ; le point peut rester ouvert, les lignes restant 🟡)_

### UR-023 — Suppression d'un message système : `50021` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-05B (`e62a992`)
- **Concerne** : `rest.md` `DELETE /channels/{channel_id}/messages/{message_id}`, `POST /channels/{channel_id}/messages/bulk-delete` ; `errors.md` `50021`, `50003` ; tests `Rest/Messages/DeleteMessageTests.cs` (`DeleteMessageAsync_NonDeletableSystemMessage_*`, `DeleteMessageAsync_NonDeletableSystemMessageOfTheOtherPartyInADm_*`), `MessagesConformanceTests`
- **Hypothèse** : les types non supprimables viennent de la colonne *Deletable* de
  `developers/resources/message.mdx:82-120` (1, 2, 3, 4, 5, 21 refusés ; 6 et 24 acceptés, le 24
  sans contrôle de `MANAGE_MESSAGES` faute de permissions calculées). Statut 400 (non documenté,
  repris du pin) ; ordre `10003`/`50001` → `10008` → `50003` (message d'autrui en DM) → `50021` ;
  `bulk-delete` ne produit pas `50021` (docs muettes).
- **Procédure** :
  1. Dans un group DM du bot, ou un fil (message type 21 `THREAD_STARTER_MESSAGE`) d'un salon
     de G1 : `DELETE /channels/<id>/messages/<message système>`.
  2. Même appel sur un message système dont l'auteur est l'autre partie, dans un DM.
  3. `POST /channels/$CH1/messages/bulk-delete` avec un message ordinaire et un message système
     non supprimable récents.
  4. `DELETE` du message système type 6 créé par un pin.
- **Résultat attendu** : 1 ⇒ 400 `50021` ; 2 ⇒ 403 `50003` ; 3 ⇒ noter statut, `code` et
  messages réellement supprimés ; 4 ⇒ 204.
- **Si différent** : corriger `IsDeletableMessageType`/l'ordre dans `FakeDiscordState.Messages.cs`,
  le bulk-delete, `errors.md`, `rest.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-024 — Rôles de guilde : codes, positions et dispatchs (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-08 (`d7ffba1`)
- **Concerne** : `rest.md` `/guilds/{guild_id}/roles…` (6 lignes) ; `errors.md` `10011`, `30005`, `50028`, `50035` ; `gateway.md` `GUILD_ROLE_DELETE`, `GUILD_MEMBER_UPDATE` ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Roles/*`, `State/RoleStateTests.cs`, `Conformance/Rest/RolesConformanceTests.cs`
- **Hypothèse** :
  1. Supprimer ou déplacer `@everyone` ⇒ 400 `50028` (fauxcord pour la suppression).
  2. Un rôle créé prend la position `max + 1`, même règle que le seed, sans renumérotation des
     voisins (analogie ADR 0013 § 4). Discord le place probablement en 1, juste au-dessus
     d'`@everyone` : sans renumérotation, une position 1 reproduirait sans doute l'affichage
     (à égalité, le rôle d'ID plus grand se classe dessous, tri de discord.py, à vérifier) ;
     noter aussi les `GUILD_ROLE_UPDATE` reçus pour les autres rôles.
  3. 250 rôles au plus, `@everyone` compris ⇒ 400 `30005`.
  4. ID inconnu dans un lot de positions ⇒ 404 `10011`, lot refusé en entier.
  5. Supprimer un rôle porté par des membres ⇒ `GUILD_ROLE_DELETE` seul, sans `GUILD_MEMBER_UPDATE`.
  6. `permissions` illisible ⇒ `50035` `BIGINT_TYPE_COERCE` « Value "x" is not int64. ».
  7. `GET …/roles` rendu dans l'ordre de création, `@everyone` en premier.
  8. Sans test manuel (peu risqué) : `@everyone` renommable ; `icon`, `unicode_emoji` et couleurs
     secondaire/tertiaire acceptés sans les features `ROLE_ICONS`/`ENHANCED_ROLE_COLORS`
     (M4-REST-10) ; `X-Audit-Log-Reason` ignoré ; `POST` sans `permissions` ⇒ celles d'`@everyone` ;
     `position` du lot ≥ 0 (la spec ne fixe pas de minimum) ; `PATCH` avec le seul `color`
     (déprécié) sur un rôle holographique : `secondary_color`/`tertiary_color` conservés, alors
     que Discord refuse ce mélange en écriture via `colors`.
- **Procédure** (G1, bot `MANAGE_ROLES`, connecté avec `GUILDS` + `GUILD_MEMBERS`, qui journalise les dispatchs) :
  1. `DELETE /guilds/$G1/roles/$G1` ; `PATCH /guilds/$G1/roles` `[{"id":"$G1","position":3}]`.
  2. Guilde à 3 rôles : `POST /guilds/$G1/roles` `{}`, puis `GET /guilds/$G1/roles` ; noter toutes les positions.
  3. Créer des rôles jusqu'au refus ; noter le nombre de rôles, `@everyone` compris.
  4. `PATCH /guilds/$G1/roles` avec un ID connu déplacé et un ID inconnu ; relire les positions.
  5. Supprimer un rôle porté par un membre ; noter les dispatchs et les `roles` du membre.
  6. `POST /guilds/$G1/roles` `{"permissions":"abc"}` ; relever l'arbre `errors`.
  7. `GET /guilds/$G1/roles` sur une guilde dont les positions ne suivent pas les ID.
- **Ajout M1-ADR-05C** (E3) : `PATCH /guilds/$G1/roles/1` `{"permissions":"abc"}` ⇒ fake 400
  `50035` (plutôt que `10011`).
- **Résultat attendu** : 1 ⇒ 400 `50028` ×2 ; 2 ⇒ noter la position (le fake : `max + 1`) ;
  3 ⇒ 400 `30005` à la 251ᵉ ; 4 ⇒ 404 `10011`, rien d'appliqué ; 5 ⇒ `GUILD_ROLE_DELETE` seul,
  rôle retiré du membre ; 6 ⇒ `BIGINT_TYPE_COERCE` ; 7 ⇒ noter l'ordre.
- **Si différent** : corriger `FakeDiscordState.Roles.cs`, `RoleValidators.cs`, `DiscordError`,
  `errors.md`, `rest.md` et les tests ; le point 5 fixe la traduction de M3-03.
- **Réponse** : _(à remplir)_

### UR-025 — Guildes de l'utilisateur courant : pagination, départ, propriétaire (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-10 (`09b7ae4`)
- **Concerne** : `rest.md` `GET /users/@me/guilds`, `DELETE /users/@me/guilds/{guild_id}`, `GET /users/@me/guilds/{guild_id}/member` ; `errors.md` `50055`, `10004`, `50035` ; tests `Rest/Users/CurrentUserGuildsRoutesTests`, `Conformance/Rest/UsersConformanceTests`
- **Hypothèse** :
  1. `before` seul ⇒ les `limit` guildes immédiatement sous le curseur, en ordre **décroissant**.
     Ce choix sert NetCord : `QueryPaginationAsyncEnumerable` prend le dernier élément comme
     curseur suivant ; des pages croissantes produiraient doublons ou trous. Les docs sont
     muettes. Alternative : Discord rend des pages croissantes (lecture tierce de discord.py,
     `data[0]` comme curseur) ; alors `PaginationDirection.Before` de NetCord serait fautif sur
     cette route et le fake masquerait le bogue.
  2. `limit` 200 par défaut ; `after` ⇒ croissant ; `before` + `after` ⇒ intersection croissante.
  3. Départ d'une guilde dont le bot est propriétaire ⇒ 400 `50055 Invalid Guild`.
  4. Départ d'une guilde inconnue ou sans le bot ⇒ 404 `10004` ; après un départ, `GET /guilds/{id}`
     ⇒ `10004`, sous-ressources ⇒ 403 `50001` (tableau 04B).
  5. `GET /users/@me/guilds/{id}/member` avec un jeton Bot ⇒ 401 code `0` (spec : OAuth2 seul) ;
     fauxcord répond 403 `50001`. La ligne est ➖ (OAuth2 utilisateur hors périmètre).
  6. Le départ publie `GUILD_DELETE` puis `GUILD_MEMBER_REMOVE` (`user.mdx:325`), traduits en M3-03.
- **Procédure** (bot de test dans au moins 3 guildes, dont une qu'il possède) :
  1. `GET /users/@me/guilds?before=<id de la 3ᵉ>&limit=2` ; noter l'ordre.
  2. `GET /users/@me/guilds` sans `limit` ; noter le nombre maximal.
  3. `DELETE /users/@me/guilds/<guilde possédée>`.
  4. `DELETE /users/@me/guilds/$G2`.
  5. Après un départ réussi de G1 (bot connecté, intents `GUILDS` + `GUILD_MEMBERS`) : noter les
     dispatchs, puis `GET /guilds/$G1` et `GET /guilds/$G1/channels`.
  6. `GET /users/@me/guilds/$G1/member` avec le jeton Bot.
  7. (ajout M1-ADR-04F, variante expulsion) Bot reconnecté dans une autre guilde avec `GUILDS` +
     `GUILD_MEMBERS` : un administrateur humain l'expulse ; relever les dispatchs et leur ordre.
     Hypothèse (amendement 04F § 2) : mêmes dispatchs que le départ volontaire (`GUILD_DELETE`
     avec le seul `id`, sans `unavailable`, puis `GUILD_MEMBER_REMOVE` du bot) ; sinon le fait
     `MemberRemoved` du bot devra porter la cause (M3-03).
- **Résultat attendu** : 1 ⇒ les 2 guildes juste sous le curseur, ordre décroissant ; 2 ⇒ ≤ 200 ;
  3 ⇒ 400 `50055` ; 4 ⇒ 404 `10004` ; 5 ⇒ `GUILD_DELETE` puis `GUILD_MEMBER_REMOVE`, puis 404
  `10004` et 403 `50001` ; 6 ⇒ 401 `0`.
- **Si différent** : 1 croissant ⇒ aligner le fake sur Discord et remonter le bogue de pagination
  à NetCord (tâche à créer) ; sinon corriger `FakeDiscordState.Users.cs`, `UserValidators.cs`,
  `DiscordError`, `rest.md`, `errors.md` et les tests ; 5 fixe la traduction de M3-03.
- **Réponse** : _(à remplir)_

### UR-027 — Bans de guilde : events, codes et pagination (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-09 (`4605354`, `525a511`)
- **Concerne** : `rest.md` `GET /guilds/{guild_id}/bans`, `GET`/`PUT`/`DELETE /guilds/{guild_id}/bans/{user_id}`, `POST /guilds/{guild_id}/bulk-ban`, `PUT /guilds/{guild_id}/members/{user_id}` ; `errors.md` `10013`, `10026`, `40007`, `50013`, `500000` ; `gateway.md` `GUILD_BAN_ADD`, `GUILD_MEMBER_REMOVE`, `MESSAGE_DELETE`, `MESSAGE_DELETE_BULK` ; tests `Rest/Bans/BanUserTests`, `ReadBansTests`, `UnbanAndBulkBanTests`, `Conformance/Rest/BansConformanceTests`
- **Hypothèse** :
  1. Un ban publie `GUILD_MEMBER_REMOVE`, puis `GUILD_BAN_ADD`, puis la purge : `MESSAGE_DELETE`
     pour un salon à un seul message purgé, `MESSAGE_DELETE_BULK` au-delà (faits traduits en M3-03).
  2. `DELETE` d'un non-banni ⇒ 404 `10026` (fauxcord ; le `GET` est documenté en 404), pas 204.
  3. Re-ban ⇒ 204, raison remplacée, purge refaite, pas de second `GUILD_BAN_ADD` (fait interne
     `BanUpdated` sans event).
  4. Bannir le bot ou le propriétaire ⇒ 403 `50013` (sans calcul de permissions) ; dans
     `bulk-ban`, ils vont dans `failed_users`.
  5. `bulk-ban` sans aucun banni, liste vide comprise ⇒ HTTP 500 `500000` « Failed to ban users »
     (code documenté, statut supposé), rien d'écrit.
  6. `before` ⇒ les `limit` bans juste sous le curseur, en ordre croissant (pagination arrière de
     NetCord) ; `before` l'emporte sur `after` (documenté).
  7. `PUT …/members/{user_id}` d'un banni ⇒ 403 `40007`, avant « déjà membre » et avant `50025`.
  8. `delete_message_seconds` l'emporte sur `delete_message_days` (86 400 s par jour) ; `null` ignoré.
  9. Sans test manuel : `X-Audit-Log-Reason` non borné (512 caractères chez Discord) ; pas de
     seed public de ban (les tests passent par l'état). _Suite (2026-12-02)_ : seed public
     `guild.Ban(userId, reason)` livré par M1-ADR-04E (UR-031).
- **Procédure** (serveur de test, bot `BAN_MEMBERS` + `MANAGE_GUILD`, Gateway écoutée avec
  `GUILD_MODERATION`, `GUILD_MEMBERS`, `GUILD_MESSAGES` ; A, B, C membres, D non membre) :
  1. A poste 2 messages dans `#general` et 1 dans `#random` ; B 1 dans `#general`. `PUT /guilds/$G1/bans/{A}`
     `{"delete_message_seconds":3600}` avec `X-Audit-Log-Reason: test` ; noter les events et leur ordre.
  2. `DELETE /guilds/$G1/bans/{D}`.
  3. Re-bannir A avec la raison « autre » ; `GET /guilds/$G1/bans/{A}` ; noter un éventuel second `GUILD_BAN_ADD`.
  4. `PUT …/bans/{bot}`, puis `…/bans/{propriétaire}` (jeton d'un autre administrateur) ; puis les
     deux dans un `POST /guilds/$G1/bulk-ban`.
  5. `POST /guilds/$G1/bulk-ban` `{"user_ids":[]}`, puis avec seulement des bannis ou des inconnus.
  6. Avec 5 bans : `GET /guilds/$G1/bans?before=<5ᵉ>&limit=2`, puis `?before=<id>&after=<id>`.
  7. `PUT /guilds/$G1/members/{A}` (A banni) avec un `access_token` valide, puis invalide.
  8. `PUT …/bans/{B}` `{"delete_message_seconds":60,"delete_message_days":7}`, B ayant des messages de 5 h.
- **Résultat attendu** : 1 ⇒ `GUILD_MEMBER_REMOVE`, `GUILD_BAN_ADD`, `MESSAGE_DELETE_BULK`
  (`#general`), `MESSAGE_DELETE` (`#random`) ; 2 ⇒ 404 `10026` ; 3 ⇒ 204, raison « autre », pas de
  second event ; 4 ⇒ 403 `50013`, `failed_users` ; 5 ⇒ 500 `500000` ×2 ; 6 ⇒ 3ᵉ et 4ᵉ bans,
  croissants, `before` seul compte ; 7 ⇒ 403 `40007` ×2 ; 8 ⇒ seuls les messages des 60 dernières
  secondes supprimés.
- **Si différent** : corriger `FakeDiscordState.Bans.cs`, `BanValidators.cs`, `DiscordError`,
  `rest.md`, `errors.md` et les tests ; 1 et 3 fixent la traduction de M3-03 (`BanUpdated` retiré
  ou traduit).
- **Réponse** : _(à remplir)_

### UR-028 — `POST /guilds/{guild_id}/members-search` : route hors spec (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-07B (`b4a74b2`, `b7ef3a7`)
- **Concerne** : `rest.md` `POST /guilds/{guild_id}/members-search` (🟡 « à confirmer (UR-028) ») ; `errors.md` `50035`, `50109`, `10004`, `50001` ; tests `Rest/Members/SearchGuildUsersTests`, `Conformance/Rest/MembersConformanceTests` (`SearchGuildUsersAsync_*`)
- **Hypothèse** : la route n'est ni dans `discord-api-spec`, ni dans `discord-api-docs`, ni dans
  fauxcord. Le fake suit ce que NetCord écrit (`GuildUsersSearchPaginationProperties`, classes
  `…GuildUsersSearchQuery`) et lit (`JsonGuildUserInfo`) ; le reste est supposé :
  1. Tri `(guild_joined_at, user_id)` décroissant ; `after` rend les membres arrivés avant le
     curseur, `before` les `limit` membres juste au-dessus (ordre décroissant) ; `before` l'emporte
     si les deux sont envoyés. NetCord inverse `before`/`after` côté client.
  2. `limit` : 25 par défaut, 1 à 1000, sinon `50035`.
  3. `usernames` : préfixe du username, du `global_name` ou du pseudo, casse ignorée (diffère de
     `GET members/search`, qui ignore `global_name`). `and_query` exige tous les termes, `or_query`
     au moins un, les deux se cumulent ; une plage `gte`/`lte` compte comme un terme.
     `role_ids` et `guild_joined_at.range` (qu'aucune classe NetCord n'émet) sont supposés.
  4. `safety_signals` : seul `communication_disabled_until` est comparé à l'état ; les trois autres
     ne correspondent à personne, sauf `unusual_account_activity: false` (tout le monde).
  5. Réponse : `guild_id`, `members`, `page_result_count`, `total_result_count` ;
     `join_source_type` = 0 (absent de l'énum NetCord 3/5/6), `source_invite_code`/`inviter_id` `null`.
  6. Erreurs : `BIGINT_TYPE_COERCE` (horodatage ou borne non entière), `MODEL_TYPE_CONVERT`
     (`and_query`/`or_query` non objet), `BASE_TYPE_REQUIRED` (curseur incomplet) ; clés de terme
     inconnues ignorées.
- **Procédure** (G1 avec 3 membres ou plus aux dates de jonction différentes, bot `MANAGE_GUILD`) :
  1. `POST /guilds/$G1/members-search` `{"limit":2}`, puis avec `"after":{"guild_joined_at":<ms>,"user_id":"<id>"}`, puis avec `before`, puis les deux.
  2. `{}` sans `limit` ; `limit` à 0, 1000, 1001.
  3. `usernames` avec un nom exact, un préfixe, un pseudo de guilde, un nom d'affichage, en `and_query` puis `or_query` ; essayer `role_ids` et `guild_joined_at.range`.
  4. `safety_signals.communication_disabled_until.range.gte` sur un membre en timeout ; les trois autres signaux.
  5. Lire la réponse brute ; noter `join_source_type` du bot et d'un humain.
  6. Envoyer des corps invalides (horodatage chaîne, `and_query: []`, curseur sans `user_id`).
- **Résultat attendu** : celui des hypothèses 1 à 6.
- **Si différent** : corriger `State/MemberSearch.cs`, `FakeDiscordState.Members.cs`,
  `MemberSearchValidators.cs`, `MemberWire.cs`, `rest.md`, `errors.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-030 — Timeout du bot par lui-même (`test-manuel`, complète UR-019)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04D, amendement 04D § 3 ; implémentation M1-06
- **Concerne** : `rest.md` `PATCH /guilds/{guild_id}/members/{user_id}` ; `errors.md` `50013` ; test `ModifyGuildUserAsync_TimeoutOfTheOwnerOrAnAdministrator_Returns50013`
- **Hypothèse** : le bot ne peut pas se mettre lui-même en timeout (403 `50013`), comme il ne peut
  ni s'expulser ni se bannir.
- **Procédure** : G1, bot avec `MODERATE_MEMBERS` : `PATCH /guilds/$G1/members/$APP`
  `{"communication_disabled_until":"<maintenant + 1 h>"}`.
- **Résultat attendu** : 403 `50013`.
- **Si différent** : retirer le bot de la règle provisoire pour le timeout
  (`FakeDiscordState.Members.cs`), corriger le test et `errors.md`.
- **Réponse** : _(à remplir)_

### UR-033 — Forme du payload d'interaction (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-01 (`18dba9f`, `5fe1cb2`, `53a42aa`)
- **Concerne** : `interactions.md` `field:channel`, `field:resolved`, `field:app_permissions`, `option:1`, `option:7` ; tests `InteractionPayloadTests` (`Materialize_GuildCommand_WritesTheGuildFieldsAndNoUser`, `Materialize_DMCommand_WritesTheUserAndNoGuildField`, `Materialize_ResolvedDMChannel_OmitsRecipientsAndPermissions`), `SlashCommandOptionTests` (`ExecuteAsync_SubcommandWithoutOptions_SendsAnEmptyList`, `ExecuteAsync_ChannelOptionInADM_ResolvesTheDMItself`), `SlashCommandExecutionTests.ExecuteAsync_DMWithTheBot_HandlerReceivesTheUserAndTheBotDMContext`
- **Hypothèse** : les docs (`receiving-and-responding.mdx`, `application-commands.mdx`) ne fixent
  pas quatre détails ; NetCord lit les deux formes possibles dans chaque cas.
  1. Les champs facultatifs absents d'un salon partiel (`parent_id`, `topic`, `last_message_id`)
     sont **omis**, pas écrits `null`.
  2. Une sous-commande sans option envoie `"options": []`.
  3. `app_permissions` en DM avec le bot = `"360448"` (les quatre bits de la note *** des docs,
     l. 49) ; reste à voir si Discord en envoie davantage.
  4. Une option `CHANNEL` invoquée en DM ne peut viser que ce DM, résolu sans `recipients`
     (`id`, `type`, `flags`).
- **Procédure** : un bot de test qui journalise le JSON brut de chaque `INTERACTION_CREATE`.
  1. `/ping` dans un salon texte sans catégorie, sans sujet ni message ; puis une option `CHANNEL`
     visant ce salon (`resolved.channels.*`).
  2. Enregistrer `/tag list` (sous-commande sans option) et la lancer ; relever `data.options[0]`.
  3. `/ping` dans le DM avec le bot ; relever `app_permissions`.
  4. Commande globale avec option `CHANNEL`, ouverte dans le DM avec le bot : noter les salons
     proposés par le client, valider avec le DM, relever `data.resolved.channels`.
- **Résultat attendu** : 1 ⇒ champs absents ; 2 ⇒ `{"name":"list","type":1,"options":[]}` ;
  3 ⇒ `"360448"` ; 4 ⇒ seul le DM proposé, résolu sans `recipients`.
- **Si différent** : 1 ⇒ écrire `null` dans `InteractionChannelPayload` ; 2 ⇒ omettre `options` ;
  3 ⇒ changer `BotDmPermissions` (`State/FakeDiscordState.Permissions.cs`) ; 4 ⇒ ajuster
  `ResolveOptionsUnderLock` ; puis retirer « à confirmer (UR-033) » des notes.
- **Réponse** : _(à remplir)_

### UR-039 — Protocole de session Gateway (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-ADR-09, ADR 0009 § 2, § 3 et « Hypothèses à confirmer »
- **Concerne** : `gateway.md` `4001` à `4007`, `4012`, `4013` (ordre entre fautes, `intents` absent), `RESUME`, `RESUMED`, `INVALID_SESSION` ; tests de M3-01, M3-04 et M3-05. Les cas à faute unique de `4010`, `4014` et `op 2` sont documentés (✅) ; seuls l'ordre entre plusieurs fautes et l'`IDENTIFY` sans `intents` relèvent de ce point.
- **Hypothèse** :
  1. ordre des refus d'`IDENTIFY` : 4004, 4010, 4013, 4014, 4011 ;
  2. `IDENTIFY` sans champ `intents` ⇒ 4013 ;
  3. `RESUME` avec un jeton faux ⇒ op 9 `d: false` ;
  4. `RESUME` d'une session encore liée à une connexion ouverte ⇒ op 9 `d: false` (Discord la transfère peut-être) ;
  5. session reprenable après 4005 ;
  6. op 3, 4, 8, 31 ou 43 avant `IDENTIFY` ⇒ 4003 ;
  7. `seq` trop grand ⇒ 4007 ;
  8. `RESUMED` porte un `s` ;
  9. `IDENTIFY` accepté sur la connexion qui vient de recevoir un op 9.
  10. (ajout M3-01) `RESUME` sur une connexion déjà liée à une session ⇒ 4005 ;
  11. (ajout M3-01) objet JSON sans `op` entier ⇒ 4002 ;
  12. (ajout M3-01) `d` d'`IDENTIFY` ou de `RESUME` mal typé (ex. `token` nombre, `shard` chaîne) ⇒ 4001 ;
  13. (ajout M3-01) URL `v=9` : le fake ne parle que la v10 (écart assumé, ADR 0009 § 1) et ferme en
      4012 au premier message, sans `HELLO` ; Discord accepte encore la v9.
- **Procédure** : client WebSocket brut sur `wss://gateway.discord.gg/?v=10&encoding=json`, bot de test.
  1. `IDENTIFY` avec jeton faux, shard `[5, 2]` et intents `1 << 30`, puis retirer une erreur à la fois ; noter le close code à chaque essai.
  2. `IDENTIFY` valide sans champ `intents`.
  3. `IDENTIFY` valide, couper la socket, rouvrir, `RESUME` avec un jeton faux.
  4. `IDENTIFY` valide sur une connexion A ; sans la fermer, ouvrir B et `RESUME` la session de A ; noter ce que reçoivent A et B.
  5. `IDENTIFY` deux fois ; après le close, `RESUME` de la session.
  6. Avant `IDENTIFY` : op 1, puis op 3, puis (nouvelle connexion) op 31.
  7. `RESUME` avec `seq` = dernier `s` + 1000.
  8. `RESUME` valide : copier la frame `RESUMED`.
  9. `RESUME` d'une session inconnue, puis `IDENTIFY` sur la même connexion.
  10. `IDENTIFY` valide, puis `RESUME` de cette même session sur la même connexion.
  11. Envoyer `{"d":null}` puis (nouvelle connexion) `{"op":"x"}`.
  12. `IDENTIFY` avec `"token": 1`, puis avec `"shard": "0"`.
  13. Ouvrir `?v=9&encoding=json` : noter si `HELLO` arrive, puis envoyer `IDENTIFY`.
- **Résultat attendu** : 1 ⇒ 4004, puis 4010, puis 4013 ; 2 ⇒ 4013 ; 3 ⇒ op 9 `false` ; 4 ⇒ op 9
  `false` sur B, A inchangée ; 5 ⇒ 4005 puis `RESUMED` ; 6 ⇒ op 11, puis 4003 deux fois ; 7 ⇒ 4007 ;
  8 ⇒ `s` non nul ; 9 ⇒ op 9 puis `READY` ; 10 ⇒ 4005 ; 11 ⇒ 4002 ×2 ; 12 ⇒ 4001 ×2 ; 13 ⇒ noter
  (Discord : `HELLO` puis `READY` en v9 ; le fake : 4012).
- **Si différent** : corriger l'ordre des contrôles et les tableaux de l'ADR 0009 § 2 et § 3, les
  tests de M3-01, M3-04 et M3-05, `gateway.md`.
- **Réponse** : _(à remplir)_

### UR-041 — Réponse initiale d'une interaction : codes, limites, `with_response` (`test-manuel`, complète UR-005)

- **Statut** : Ouvert
- **Origine** : M2-02 ; PAR-ERR-01
- **Concerne** : `rest.md` `POST /interactions/{interaction_id}/{interaction_token}/callback` ; `interactions.md` `callback:1`, `5`, `6`, `7`, `8`, `9`, `callback:with_response`, `rule:3s-deadline`, `rule:single-ack`, `rule:modal-origin` ; `errors.md` `10062`, `40060`, `50035`, `10003` ; tests `Rest/Interactions/InteractionCallbackRouteTests`, `Interactions/InteractionCallbackTests`, `Conformance/Rest/InteractionCallbackConformanceTests`
- **Hypothèse** :
  1. Interaction inconnue, jeton étranger, ou réponse 3 s ou plus après la création ⇒ 404 `10062` ;
     seconde réponse ⇒ 400 `40060`.
  2. Type de callback interdit pour le type d'interaction (ex. 7 ou 1 pour une commande slash) ⇒
     400 `50035` sur `type`, `BASE_TYPE_CHOICES`, « Value must be one of (4, 5, 9, 12). ».
  3. `with_response=true` : `resource` seulement pour 4, 7 et 12 (spec). Si Discord l'omet pour
     un 5 (defer), `SendResponseAsync(withResponse: true)` de NetCord lève
     `NullReferenceException` (PAR-SEAM-03).
  4. Callback 5 : contenu et drapeaux autres qu'`EPHEMERAL` (ex. `SUPPRESS_NOTIFICATIONS`)
     ignorés, pas refusés.
  5. Salon de l'interaction supprimé avant une réponse 4 ou 5 ⇒ 404 `10003` (Discord pourrait
     répondre `10062` ou accepter).
  6. Limites : le fake suit la spec (6000 caractères par valeur de choix d'autocomplétion,
     40 composants de modal) ; les docs disent 100 (`application-commands.mdx:155`) et 5
     (`receiving-and-responding.mdx:322`).
- **Procédure** (bot de test, une commande slash `/ping` enregistrée, réponse par REST brute) :
  1. Répondre `{"type":4,"data":{"content":"x"}}` à un ID/jeton inconnu, puis après 3 s, puis deux fois.
  2. Répondre `{"type":7}` puis `{"type":1}` à `/ping` ; relever l'arbre `errors`.
  3. Répondre `{"type":5}` avec `?with_response=true` ; relever le corps.
  4. Répondre `{"type":5,"data":{"flags":4096}}` ; noter s'il est accepté.
  5. Supprimer le salon pendant que l'interaction attend, puis répondre `{"type":4,…}`.
  6. Autocomplete : renvoyer un choix de 101 caractères ; modal : 6 composants.
- **Résultat attendu** : celui des hypothèses 1 à 6.
- **Si différent** : corriger `FakeDiscordState.Interactions.cs` (`RespondToInteraction`,
  `AllowedCallbackTypes`), `InteractionCallbackValidators.cs`, `InteractionCallbackRefusals.cs`,
  `DiscordError`, les matrices et les tests ; pour 3, signaler à NetCord.
- **Réponse** : _(à remplir)_

### UR-042 — Callback d'interaction : `allowed_mentions` exclusif et `title` de pièce jointe (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-DEBT-10 (`3638191`) ; écart hérité de la copie de M2-02
- **Concerne** : `rest.md` `POST /interactions/{interaction_id}/{interaction_token}/callback` ; `interactions.md` `callback:4`, `callback:7` ; `errors.md` `50035` ; tests `Rest/Validation/MessageFormReadersTests`, `Rest/Interactions/**` ; M2-03 (followups, réponse originale)
- **Hypothèse** : les routes de messages refusent `parse` combiné à une liste de même type
  (`MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE`) et un `title` de pièce jointe de plus de 1024
  caractères ; le callback d'interaction ne fait aucun des deux contrôles
  (`rejectParseWithList: false`, `checkTitleLength: false`). Probablement un oubli de la copie de
  M2-02 plutôt qu'une règle Discord : le corps du callback reprend le schéma des messages.
  Conservé tel quel par M1-DEBT-10 (refactoring sans changement observable).
- **Procédure** : bot de test avec `/ping` ; répondre par REST brute
  `{"type":4,"data":{"content":"x","allowed_mentions":{"parse":["users"],"users":["<id>"]}}}`,
  puis une réponse multipart avec `attachments: [{"id":0,"filename":"a.txt","title":"<1025 caractères>"}]`.
- **Résultat attendu** : 400 `50035` dans les deux cas, comme pour `POST /channels/{id}/messages`.
  Arbitrage de l'orchestrateur : l'hypothèse la plus probable (refus, comme les messages) sera
  appliquée par M2-03 au callback, aux followups et à `@original` (paramètres à `true`).
- **Si différent** : si Discord accepte, repasser les paramètres à `false` pour les routes à
  jeton et corriger les tests de M2-03.
- **Réponse** : _(à remplir)_

### UR-043 — Routes à jeton après la suppression du salon (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-ADR-07B, [ADR 0007 amendement 07B](adr/0007-interaction-model.md#amendement-07b--éphémères-et-refus-de-réponse-dans-létat) § 3 et § 4 ; roadmap `PAR-ERR-06`
- **Concerne** : `interactions.md` `rule:original-response`, `rule:followups`, `rule:ephemeral` ; `errors.md` `10003`, `10008` ; `rest.md` `/webhooks/{webhook_id}/{webhook_token}…` ; tests de M2-03
- **Hypothèse** : salon supprimé ⇒ `GET`/`PATCH`/`DELETE` sur `@original` et sur
  `…/messages/{message_id}` répondent 404 `10008`, pour une réponse éphémère comme publique ;
  `POST` followup ⇒ 404 `10003`. La purge de l'éphémère est un choix du fake (UR-040) : Discord
  pourrait le garder.
- **Procédure** : bot avec `/probe` dans un salon temporaire. Répondre en éphémère (type 4,
  `flags: 64`), envoyer un followup, noter son ID. Supprimer le salon (`DELETE /channels/$CH`).
  Dans les 15 min : `GET`, `PATCH {"content":"x"}`, `DELETE` sur `@original` et sur le followup,
  puis `POST` d'un nouveau followup. Refaire avec une réponse publique, puis avec un `defer`
  suivi d'un premier followup après suppression.
- **Résultat attendu** : 404 `10008` sur les six routes de message ; 404 `10003` sur le `POST`.
- **Si différent** : corriger le tableau du § 4, les handlers de M2-03 et `errors.md`. Si Discord
  répond 200 pour l'éphémère, la purge diverge de Discord : à re-décider.
- **Réponse** : _(à remplir)_

### UR-044 — Dispatch Gateway des messages éphémères (`test-manuel`, corrige le dernier point d'UR-005)

- **Statut** : Ouvert
- **Origine** : M2-ADR-07B, ADR 0007 amendement 07B § 2 ; roadmap `PAR-GW-04`, M3-03
- **Concerne** : `gateway.md` `MESSAGE_CREATE`, `MESSAGE_UPDATE`, `MESSAGE_DELETE` ; `interactions.md` `rule:ephemeral`
- **Hypothèse** : documenté (`gateway-events.mdx:1127` et `1146`) : le bot reçoit `MESSAGE_CREATE`
  et `MESSAGE_UPDATE` de ses messages éphémères, sous `DIRECT_MESSAGES`, sans `guild_id` ni
  `member`. Non documenté : `MESSAGE_DELETE` d'un éphémère supprimé, même intent, sans
  `guild_id` ; ces dispatchs vont au shard 0.
- **Procédure** : bot connecté en deux shards, qui journalise les dispatchs bruts. Dans une
  guilde du shard 1, répondre en éphémère, l'éditer (`PATCH @original`), le supprimer
  (`DELETE @original`). Trois passes : `DIRECT_MESSAGES` seul, `GUILD_MESSAGES` seul, les deux.
- **Résultat attendu** : les trois dispatchs avec `DIRECT_MESSAGES` seulement, sans `guild_id`,
  reçus sur le shard 0.
- **Si différent** : ajuster le § 2 de l'amendement et la traduction de M3-03 ; si
  `MESSAGE_DELETE` n'est pas envoyé, M3-03 écarte ce seul fait.
- **Réponse** : _(à remplir)_

### UR-045 — Amendement 07B : refus dans l'état, `Callback.Entry`, règle Gateway corrigée (`décision`)

- **Statut** : Ouvert
- **Origine** : M2-ADR-07B (`013d7b1`, `8411cc8`)
- **Concerne** : API publique `InteractionCallbackSnapshot.Entry`, `InteractionResult.RejectedCallbacks` ; `State/`, `Rest/RestPipeline.cs` ; tâches M2-16, M2-17
- **Décision** : (1) tous les refus de réponse initiale sont gardés avec l'interaction, dans
  l'état, sans borne ; le pipeline REST y écrit à l'étape 6 ceux que le handler n'a pas vus
  (validation, interception). (2) `Callback.Entry` (énumération `InteractionCallbackEntry`, REST
  ou inline) devient public. (3) La règle « pas de dispatch des éphémères » est corrigée d'après
  les docs (hors du cadrage initial de la tâche, validé par la revue).
- **Réponse** : _(à remplir)_

### UR-046 — Seed : retrait d'un membre, `guild.RemoveMember` (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04F, [ADR 0004 amendement 04F](adr/0004-fake-discord-public-api.md#amendement-04f--retrait-dun-membre-et-pin-par-un-tiers) § 1 à 3 (`f14efac`, `9473638`) ; implémentation M1-06B
- **Concerne** : API publique `SeededGuild.RemoveMember(userId)` ; `rest.md` `DELETE /guilds/{guild_id}/members/{user_id}` ; `gateway.md` `GUILD_DELETE`, `GUILD_MEMBER_REMOVE`
- **Décision** : une seule méthode pour départ et expulsion, bot compris, par l'opération d'état
  de l'expulsion (`StateCaller.Fixture`) et sans journal REST ; tout propriétaire refusé
  (`InvalidOperationException`), ainsi qu'un non-membre ; la règle « le bot ne s'expulse pas »
  (`50013`) ne vaut plus que pour l'appelant REST. Le bot revient par `guild.Member(discord.ApplicationId)`.
- **Réponse** : _(à remplir)_

### UR-047 — Seed : pin par un tiers, `channel.Pin` (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04F, amendement 04F § 4 (`f14efac`) ; renvoi de 05C ; implémentation M1-06B
- **Concerne** : API publique `Pin(messageId, userId)` sur `SeededTextChannel`, `SeededVoiceChannel`, `SeededDMChannel` ; `rest.md` `PUT /channels/{channel_id}/messages/pins/{message_id}`
- **Décision** : ajout plutôt que rejet, parce que par REST l'auteur du message système type 6 ne
  peut être que le bot. Geste idempotent, sans valeur de retour, par l'opération de la route ;
  un non-participant d'un salon privé est refusé. Pas d'`Unpin` par un tiers. Alternative
  écartée : ne rien ajouter et laisser le test épingler par `PinMessageAsync`.
- **Réponse** : _(à remplir)_

### UR-048 — Commandes d'application : codes, permissions et `PUT` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-07 (`ea1b347`, `8256210`)
- **Concerne** : `rest.md` `/applications/{application_id}/commands…` et `/applications/{application_id}/guilds/{guild_id}/commands…` (15 lignes) ; `errors.md` `50001`, `10063`, `10066`, `20001`, `30032`, `50035` ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Commands/*`, `Conformance/Rest/CommandsConformanceTests`
- **Hypothèse** :
  1. `application_id` d'une autre application ⇒ 403 `50001` (fauxcord).
  2. `PUT …/commands/{command_id}/permissions` avec un jeton Bot ⇒ 403 `20001` « Bots cannot use
     this endpoint » (la doc dit seulement « will result in an error ») ; aucun chemin de succès.
  3. `GET …/commands/{command_id}/permissions` d'une commande sans overwrite ⇒ 200
     `permissions: []` (fauxcord), pas 404 `10066`.
  4. Codes de champ `50035` : `STRING_TYPE_REGEX` (motif du nom) ;
     `APPLICATION_COMMAND_NAME_ALREADY_EXISTS` (nom pris au `PATCH`, doublon `N.name` au `PUT`) ;
     `APPLICATION_COMMAND_OPTIONS_REQUIRED_INVALID_ORDER`, `…_OPTIONS_NAME_ALREADY_EXISTS`,
     `…_OPTIONS_TYPE_INVALID`, `…_OPTIONS_AUTOCOMPLETE_CHOICES` ; chemins `options.N.…`.
  5. `30032` (statut 400) à la 101ᵉ commande slash, 16ᵉ user ou message.
  6. `description` et `options` d'une commande user/message validées puis ignorées ; `type` 4 sur
     une route de guilde ⇒ `50035` `BASE_TYPE_CHOICES`.
  7. `PUT` : une entrée dont l'`id` désigne une commande d'un autre type n'y est pas associée
     (rabat sur type+nom, sinon création ; l'ancienne est supprimée si personne ne la revendique).
  8. Unicité des noms en casse exacte ; `dm_permission`/`contexts`/`integration_types` acceptés
     sur les routes de guilde ; `null` = inchangé hors localisations, `options` et
     `default_member_permissions` ; renommer supprime les overwrites.
- **Procédure** (application de test, jeton Bot) : pour chaque point, l'appel correspondant sur
  `/applications/$APP/commands` (ou `/guilds/$G1/commands`) : avec un autre `application_id` ;
  `PUT …/{id}/permissions` `{"permissions":[]}` ; `GET …/{id}/permissions` d'une commande neuve ;
  chaque corps invalide du point 4 ; créer jusqu'au refus ; `POST` `{"type":2,"name":"x","description":"y","options":[…]}` puis `{"type":4,…}` sur la route de guilde ; `PUT` avec `[{"id":"<id d'une commande USER>","type":1,"name":"z","description":"d"}]` ; les cas du point 8.
- **Ajout M1-ADR-05C** (E5 : commandes de guilde inchangées, validation avant l'accès) :
  `PUT /applications/$APP/guilds/$G2/commands` avec le corps `{}` ⇒ fake 400 `50035`.
- **Résultat attendu** : celui des hypothèses 1 à 8.
- **Si différent** : corriger `State/FakeDiscordState.Commands.cs`, `CommandRules.cs`,
  `Rest/Routes/Commands/CommandValidators.cs`, `DiscordError`, `rest.md`, `errors.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-049 — `data.id` d'une interaction : commande enregistrée, guilde avant globale (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-07 (`ea1b347`)
- **Concerne** : `interactions.md` `interaction:2/chat_input`, `harness:application-commands-registration` ; tests `RegisteredCommandInteractionTests`
- **Hypothèse** : une interaction reprend l'ID de la commande enregistrée de même type et nom,
  celle de la guilde d'abord, puis la globale, sinon un ID ad hoc stable (M2-01). Discord affiche
  pourtant les deux commandes quand une guilde et l'application en ont une de même nom :
  l'utilisateur choisit, et `data.id` désigne celle qu'il a choisie.
- **Procédure** : enregistrer `/ping` en global et dans G1 ; dans G1, invoquer chacune des deux
  entrées proposées par le client ; relever `data.id` et `data.guild_id`.
- **Résultat attendu** : deux entrées visibles ; `data.id` = l'ID de l'entrée choisie, `data.guild_id`
  présent seulement pour la commande de guilde.
- **Si différent / si confirmé** : le builder d'interaction devra permettre de choisir la portée
  (tâche M2-11) ; la priorité « guilde d'abord » reste le défaut.
- **Réponse** : _(à remplir)_

### UR-050 — Gateway fake : barrière, envoi après close, panne de pompe (`décision`)

- **Statut** : Ouvert
- **Origine** : M3-01 (`1fdbcf2`, `11df874`, `568b2f4`) ; amendement ADR 0009 à rédiger (M3-01C)
- **Concerne** : API publique `FakeDiscordGateway.FlushAsync`, `WaitForReadyAsync` ; `gateway.md` `op 0`, `4012` ; skill `fake-gateway-event`
- **Décision** :
  1. `FlushAsync` attend aussi que NetCord ait libéré une connexion dont il a lu le close
     (plus fort que l'ADR 0009 § 7 : ses handlers `Disconnect` synchrones ont tourné). Un NetCord
     futur qui ne la libérerait plus ferait attendre la barrière jusqu'au jeton du test, avec
     diagnostic.
  2. Un envoi du client après lecture d'un close est ignoré (comme `ClientWebSocket` en
     `CloseReceived`) au lieu de lever ; il ne lève qu'après libération (l'ADR disait « fermée
     une fois le close remis »).
  3. Une exception de traduction arrête la pompe pour de bon : chaque `FlushAsync` /
     `WaitForReadyAsync` suivant lève `InvalidOperationException` qui l'enveloppe.
  4. Un seul verrou Gateway (connexions comprises) au lieu de verrous feuilles par connexion.
- **Réponse** : _(à remplir)_

### UR-051 — Commandes d'application : taille, bornes, limite quotidienne, localisation (`test-manuel`, complète UR-048)

- **Statut** : Ouvert
- **Origine** : M2-07B (`3e1ee5e`, `d3997c8`)
- **Concerne** : `rest.md` `POST`/`PUT`/`PATCH` de `/applications/{application_id}/commands…` et `/applications/{application_id}/guilds/{guild_id}/commands…`, `GET` des deux listes ; `errors.md` `30034`, `50035` ; tests `Rest/Commands/{CommandSizeLimitTests,CommandOptionBoundsTests,CommandLocalizedListTests,CommandDailyCreateLimitTests}`, `Conformance/Rest/CommandsConformanceTests`
- **Hypothèse** :
  1. Taille > 8000 caractères (`application-commands.mdx:482`) ⇒ 400 `50035`,
     `errors._errors[0].code = APPLICATION_COMMAND_TOO_LARGE`, « Command exceeds maximum size
     (8000) », à la racine (`N._errors` dans un `PUT`) ; code de mémoire de rapports de
     développeurs. Comptent : nom et description de la commande et des options (récursif), nom
     et valeur des choix **chaîne** (pas les numériques), la plus longue localisation de chaque champ.
  2. `min_value` > `max_value` et `min_length` > `max_length` ⇒ `50035` `NUMBER_TYPE_MIN` sur
     `options.N.max_value`/`max_length`. Les docs (`application-commands.mdx:110-113`) ne disent
     pas que Discord refuse : le **refus lui-même** est une hypothèse.
  3. 201ᵉ création en 24 h ⇒ **400** `30034` (alternative : 429 avec `retry_after`, la doc parlant de
     « global rate limit » ; un 429 simulé ferait attendre NetCord pour de vrai). Un compteur pour
     la portée globale, un par guilde ; fenêtre glissante de 24 h (pas de remise à zéro à heure
     fixe) ; seules les créations comptent (ni éditions, ni commandes identiques d'un `PUT`, ni
     suppressions) ; un `PUT` qui dépasserait est refusé en entier.
  4. Listes : sans `with_localizations`, dictionnaires `*_localizations` absents et
     `name_localized`/`description_localized` selon `X-Discord-Locale`, sinon `Accept-Language`
     (documenté, `:1168`, `:1193`) ; pas de repli entre locales proches (`en-GB` ≠ `en-US`) ; sans
     en-tête, aucun `*_localized`.
- **Procédure** (application de test, jeton Bot) :
  1. `POST /applications/$APP/commands` d'une commande de 8001 caractères ; refaire avec des choix
     numériques et des localisations pour fixer le décompte.
  2. `POST` avec une option `{"type":4,"min_value":10,"max_value":5}`, puis une option chaîne
     `{"min_length":10,"max_length":5}`.
  3. Créer/supprimer 201 commandes dans G1, puis en global ; noter statut, corps, en-têtes ;
     vérifier l'effet d'une édition, d'une suppression, et l'heure de remise à disposition.
  4. Commande localisée en `fr` seulement ; `GET …/commands` avec `Accept-Language: fr`, puis
     `X-Discord-Locale: fr`, puis `?with_localizations=true`, puis `Accept-Language: fr-CA`.
- **Résultat attendu** : celui des hypothèses 1 à 4.
- **Si différent** : corriger `State/CommandRules.cs`, `State/FakeDiscordState.Commands.cs`,
  `Rest/Routes/Commands/CommandValidators.cs`, `RestPipeline.ReadLocale`, `DiscordError`,
  `rest.md`, `errors.md` et les tests cités.
- **Réponse** : _(à remplir)_

### UR-052 — Type d'un message de followup (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-03 (`16ca5ab`)
- **Concerne** : `rest.md` `POST /webhooks/{webhook_id}/{webhook_token}` ; `interactions.md` `rule:followups` ; `InteractionWebhookRouteTests.SendFollowupMessageAsync_AfterAResponse_CreatesAChannelMessageListedInFollowups`
- **Hypothèse** : un followup a le type de la réponse originale (20 `CHAT_INPUT_COMMAND` pour une
  slash command, 23 pour un menu contextuel, 0 pour un composant). Les docs ne le disent pas ;
  fauxcord crée un message de type 0.
- **Procédure** : bot NetCord, slash command qui répond `InteractionCallback.Message("a")`, puis
  `SendFollowupMessageAsync("b")` ; lire `type` (et `message_reference`, `interaction_metadata`)
  du message rendu, puis par `GET /channels/$CH1/messages/{id}`.
- **Résultat attendu** : `type` 20, pas de `message_reference`.
- **Si différent** : changer le type des followups dans `State/FakeDiscordState.InteractionWebhooks.cs`
  et l'assertion du test.
- **Réponse** : _(à remplir)_

### UR-053 — Route à jeton sur un message qui n'est pas de l'interaction (`test-manuel`, complète UR-043)

- **Statut** : Ouvert
- **Origine** : M2-03 ; amendement 07B § 2
- **Concerne** : `rest.md` `GET`/`PATCH`/`DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}` ; `errors.md` `10008` ; `InteractionWebhookRouteTests.FollowupMessageRoutes_MessageOfAnotherInteractionOrOfTheChannel_Return10008`
- **Hypothèse** : un jeton valide ne lit que la réponse originale et les followups de son
  interaction ; un message d'une autre interaction ou un message ordinaire du salon rend 404
  `10008` (« a message sent with that token », `receiving-and-responding.mdx:426` ; code non documenté).
- **Procédure** : deux slash commands A et B dans `$CH1`, chacune avec réponse et followup ; avec
  le jeton de A, `GET /webhooks/$APP/{tokenA}/messages/{followupB}` puis `…/{id d'un message
  posté par un utilisateur}` ; idem en `PATCH {"content":"x"}` et `DELETE`.
- **Résultat attendu** : 404, `code` 10008, rien de modifié.
- **Si différent** : ajuster `FindMessageOfInteractionUnderLock`, `WebhookRoutes.ToError`, le test et les notes.
- **Réponse** : _(à remplir)_

### UR-054 — Webhooks ordinaires avant M4-REST-02 : 404 `10015` (`décision`)

- **Statut** : Ouvert
- **Origine** : M2-03 (`16ca5ab`)
- **Concerne** : `rest.md` les 7 routes `/webhooks/{webhook_id}/{webhook_token}…` ; `errors.md` `10015` ; `InteractionWebhookRouteTests.TokenRoutes_WebhookIdThatIsNotTheApplication_Return10015`
- **Décision** : tant que les webhooks ordinaires ne sont pas modélisés (M4-REST-02), tout
  `webhook_id` autre que l'ID de l'application rend 404 `10015 Unknown Webhook`, comme Discord pour
  un webhook inconnu. Un bot qui exécute un vrai webhook échoue donc en test jusqu'à M4-REST-02
  (avant M2-03 : 404 code 0, route non implémentée). Autre option : garder le 404 code 0 de route
  non implémentée (ou `NotSupportedException` en mode `Strict`) pour les webhooks ordinaires.
- **Réponse** : _(à remplir)_

### UR-055 — ADR 0015 : outil de sonde, à accepter (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15 ; [ADR 0015](adr/0015-real-discord-probe-tool.md) (statut « Proposée »)
- **Concerne** : `tools/Enx.NetCord.Testing.Probe/`, roadmap MP-00 à MP-06
- **Décision** : l'ADR passe « Acceptée » si tu la valides. Points saillants :
  1. Outil console `net10.0` dans la `.slnx`, compilé par la CI, jamais exécuté par elle ni
     par `dotnet test` ; dépendances : `NetCord` et trois paquets
     `Microsoft.Extensions.Configuration*` ; « rien d'autre sans ADR » étendu à `tools/`.
  2. Rejeu des scénarios contre le fake (diff automatique réel ↔ fake) reporté à MP-06, REST
     d'abord.
  3. Consignes de la console en **anglais** (règle de langue d'`AGENTS.md`) ; à inverser si tu
     préfères le français.
- **Réponse** : _(à remplir)_

### UR-056 — Sonde : jeton jamais stocké, exécution réelle hors d'OpenCode (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15 ; ADR 0015 § 6, § 7 et § 9
- **Concerne** : commandes `run`, `sweep`, `doctor`, `configure` de l'outil ; agent `discord-prober`
- **Décision** :
  1. Le jeton du bot est saisi sans écho à chaque `run`, `sweep` et `doctor`, jamais stocké.
     L'outil refuse de démarrer s'il trouve une clé `Token` dans sa configuration (user-secrets
     et variables `ENX_PROBE_*` ne portent que des IDs). Alternative écartée : jeton chiffré
     par une phrase secrète, plus commode, mais qui laisse un chiffré copiable par un processus
     d'agent.
  2. Exécution réelle refusée dans une session OpenCode (`OPENCODE_SESSION_ID` défini) et sans
     terminal interactif : tu lances l'outil depuis un terminal ordinaire.
  3. **Risque résiduel** : le code écrit par `discord-prober` s'exécute sous ton compte
     (`dotnet test`, `plan`). Les gardes arrêtent une erreur d'agent, pas du code
     malveillant ; contre celui-ci tiennent l'absence du jeton au repos et la relecture avant
     fusion. Régénérer le jeton en fin de campagne est recommandé.
- **Réponse** : _(à remplir)_

### UR-057 — Sonde : bot dédié obligatoire (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15 ; ADR 0015 § 7
- **Concerne** : garde de liste blanche de l'outil
- **Décision** : l'outil refuse de tourner si le bot est membre d'une guilde hors de la liste
  blanche (plus strict qu'une liste de cibles). À assouplir si ton bot de test sert ailleurs.
- **Réponse** : _(à remplir)_

### UR-058 — Sonde : journaux avec IDs réels, analysés par l'agent (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15 ; ADR 0015 § 5
- **Concerne** : `probe-logs/` (ignoré par git), commande `/probe/analyze`
- **Décision** : le JSONL garde les IDs réels (guildes, comptes) ; le résumé Markdown les
  remplace par des alias. L'agent analyse le JSONL : ces IDs passent donc par le fournisseur
  du modèle. Alternative : ne lui donner que le résumé aliasé (analyse moins fine).
- **Réponse** : _(à remplir)_

### UR-059 — Sonde : jetons de bot uniquement, points non automatisés (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15 ; ADR 0015 § 7 (conditions de Discord : pas de self-bot)
- **Concerne** : UR-022, UR-027 § 7, cas réussi d'UR-019 § 5 ; roadmap MP-05
- **Décision** : aucun jeton utilisateur. Ces points restent sans réponse automatisée ;
  MP-05 étudiera un flux OAuth2 (`gdm.join`) pour UR-022.
- **Réponse** : _(à remplir)_

### UR-060 — Gateway réelle : `compress=uncompressed` accepté (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15 ; ADR 0015 § 3
- **Concerne** : capture Gateway de l'outil de sonde (MP-03)
- **Hypothèse** : la vraie Gateway accepte `compress=uncompressed` (valeur que NetCord met dans
  l'URL avec `UncompressedGatewayCompression`) et envoie du JSON lisible.
- **Procédure** : premier lancement d'un scénario de MP-03 (`run UR-017`, par exemple).
- **Résultat attendu** : `HELLO` puis `READY` reçus en JSON texte, sans close.
- **Si différent** : repli par décorateur d'`IGatewayCompression` (ADR 0015 § 3).
- **Réponse** : _(à remplir)_

### UR-061 — Parité : l'observé l'emporte sur les docs qu'il contredit (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-00B (relecture) ; ADR 0015 § 10 (précisé par MP-ADR-15A)
- **Concerne** : `docs/parity/README.md` (règle d'or), skill `discord-parity`
- **Décision** : une observation datée du vrai Discord (sonde de préférence, ou procédure
  manuelle du point) tranche ce que spec et docs laissent ouvert, **et l'emporte quand elle
  contredit des docs claires** : le fake suit l'observé, la ligne de parité note la divergence
  avec la date. L'ADR 0015 ne couvrait que les points ouverts. Alternative : suivre les docs et
  seulement signaler l'écart.
- **Réponse** : _(à remplir)_

### UR-062 — Résolution avant validation : étendue aux 49 routes des deux préfixes (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-05C ; [amendement 05C de l'ADR 0005](adr/0005-rest-routing-and-pipeline.md), § 1 et § 6
- **Concerne** : `errors.md` `10003`, `10004`, `50001`, `50035` ; les lignes `/channels/{channel_id}…` et `/guilds/{guild_id}…` de `rest.md` ; tâches M1-03C, PAR-ERR-03B à 03E
- **Décision** : l'ordre observé sur `PATCH /channels/{channel_id}` (UR-004 § 3 : `10003`/`50001`
  avant `50035`) est étendu à toutes les routes dont le template commence par
  `/channels/{channel_id}` (22) ou `/guilds/{guild_id}` (27). Ressources secondaires (message,
  rôle, membre) cherchées après la forme du corps ; commandes de guilde, routes à jeton et
  `/users/…` inchangées. Une seule observation ; fauxcord va dans le même sens. Extrapolations
  E1 à E13, à trancher par des étapes REST ajoutées à UR-001, UR-004, UR-010, UR-011, UR-014,
  UR-019, UR-024, UR-048. Alternative : s'en tenir à la route observée jusqu'aux prochaines sondes.
- **Observé le 2026-12-03** (UR-004 2ᵉ exécution, toujours sur `/channels/{channel_id}` seul) :
  E4 (salon avant un corps illisible), E8, E9, E12, E13 confirmées ; E10 et E11 démenties (voir
  UR-065). E1/E2 (les autres routes) restent sans preuve : MP-01B (UR-011, UR-014) et MP-02
  (UR-001) les trancheront.
- **Réponse** : _(à remplir)_

### UR-063 — `Intercept` n'est plus consommé par une portée refusée (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-05C ; amendement 05C de l'ADR 0005, § 4
- **Concerne** : `discord.Rest.Intercept` (API publique, comportement), `RestInterceptionTests`
- **Décision** : une requête vers un salon ou une guilde inconnus ou hors du bot reçoit `10003`,
  `10004` ou `50001`, et la règle d'interception reste armée pour la tentative suivante (avant :
  elle recevait l'effet injecté). Même règle que pour un corps invalide. Aucune signature ne
  change ; la XML doc définira « eligible » (M1-03C). Alternative : intercepter avant la portée.
- **Réponse** : _(à remplir)_

### UR-064 — `PATCH` d'un DM ou d'un group DM : seulement son propre schéma (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-05C ; amendement 05C de l'ADR 0005, § 3 ; ADR 0014 § 4
- **Concerne** : `PATCH /channels/{channel_id}` sur les types 1 et 3
- **Décision** : un DM ne lit que `name` (ignoré, salon inchangé, observé UR-004 § 4), un group DM
  que `name` et `icon` ; les champs de guilde y sont ignorés **sans être validés** (aujourd'hui :
  `50035` sur `{"rate_limit_per_user":-1}`). Extrapolation E8, confirmée par MP-UR004B.
- **Réponse** : Observé le 2026-12-03 (sonde, UR-004 2ᵉ exécution § 9) : sur un DM,
  `{"rate_limit_per_user":-1}` ⇒ 200, salon inchangé. Confirmé pour le DM 1:1 ; group DM non
  observé (UR-022). Ce n'est plus une décision : le fake suit l'observé. Reste Ouvert seulement
  pour validation de forme ; tu peux le classer.

### UR-065 — Liste de `BASE_TYPE_CHOICES` : ce que le fake accepte (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-05C ; amendement 05C de l'ADR 0005, § 5 ; ADR 0013 § 5
- **Concerne** : `PATCH /channels/{channel_id}`, `POST /guilds/{guild_id}/channels` ; `errors.md` `50035`
- **Décision** : la liste donne le type courant et ses conversions permises, croissante, au format
  tuple. Le fake annonce donc `(0, 5)` pour un salon texte, alors que Discord a rendu `(0,)` dans
  une guilde sans `NEWS` (UR-004 § 2) : écart assumé jusqu'à M4-REST-10 (fonctionnalités de
  guilde). `CHANNEL_TYPE_INVALID` disparaît, y compris à la création (type 14 ⇒
  `(0, 2, 4, 5, 13, 15, 16)`, non observé). Listes de chaînes (`('a', 'b')`) et locales des
  commandes (sans guillemets) : formes inchangées, non observées. Ajouts PAR-ERR-03B : un `type`
  hors énumération reçoit la liste de la spec `(0, 2, 4, 5, 13, 14, 15)` (14 refusé ensuite, 16
  absent mais accepté) ; listes à une valeur au format `(n,)` (ping, autocomplétion, option dans
  un groupe : `(1)` → `(1,)`/`(8,)`) ; `icon` non texte d'un group DM ⇒ `BASE_TYPE_BAD_TYPE`
  (avant `IMAGE_INVALID`). Toutes hypothèses, sondées par MP-UR004B.
- **Observé le 2026-12-03** (sonde, UR-004 2ᵉ exécution) : `(0,)` sans `NEWS` confirmé (2.a,
  13.a) ; **démentis** : salon non convertible (vocal) ⇒ `CHANNEL_TYPE_CHANGE_INVALID` « This
  channel's type cannot be changed » et non `(2,)` ; création de type 14 ⇒ 400 `50024`, pas de
  liste ; `type` hors énumération ⇒ `ENUM_TYPE_COERCE` seul, pas la liste de la spec. Le fake
  sera aligné par PAR-ERR-03G. M1-ADR-05F ajoute deux décisions, sondées par MP-UR004C :
  (a) l'énumération de `type` devient celle des docs (0-5, 10-16) : les types 1, 3, 10, 11, 12
  passent la phase 1 et reçoivent ensuite `BASE_TYPE_CHOICES`/`CHANNEL_TYPE_CHANGE_INVALID` au
  `PATCH`, `50024` à la création (alternative : liste de la spec + 16, qui leur rendrait
  `ENUM_TYPE_COERCE`) ; (b) seul `type` coupe la phase 1 (alternative : toute erreur de
  conversion coupe les contraintes, sur toutes les routes). Reste à décider : garder `(0, 5)` tant que `NEWS` n'est pas
  modélisé (écart assumé), ou rendre `(0,)` par défaut (une guilde sans fonctionnalités, comme
  la plupart des guildes de test). Restent hypothèses : `icon` d'un group DM (UR-022), format des
  listes de chaînes et à une valeur hors `type`.
- **Réponse** : _(à remplir)_

## Traités

> Lot du 2026-12-02 : toutes les décisions ouvertes ont été validées en session telles que
> recommandées (outil `question`). Les entrées ci-dessous sont condensées ; le détail reste dans
> les ADR cités et dans l'historique git du fichier (commit `0e761f9` et précédents).

### UR-004 — `PATCH /channels/{channel_id}` : messages et ordre des erreurs (`test-manuel`)

- **Statut** : Traité (2026-12-03), premier point tranché par l'outil de sonde
- **Origine** : M1-REST-02 ; roadmap `PAR-ERR-03`
- **Concerne** : `rest.md` `PATCH /channels/{channel_id}` ; `errors.md` `50035`, `10003`, `50001`
- **Hypothèse** (fake) : `BOOLEAN_TYPE_COERCE` « Value "x" is not boolean. » ; `type` différent ⇒
  `CHANNEL_TYPE_INVALID` ; un `50035` structurel avant `10003`/`50001` ; un seul arbre pour
  validation et refus métier.
- **Réponse** : Observé le 2026-12-03 (sonde, outil `95b3729`, plan `daae31e7`, 11 étapes, 6
  conformes, 5 différentes, nettoyage complet) :
  1. `-1` ⇒ 400 `50035` `NUMBER_TYPE_MIN` « int value should be greater than or equal to 0. »
     (conforme) ; `21601` ⇒ `NUMBER_TYPE_MAX` « int value should be less than or equal to
     21600. » (conforme) ; `"x"` ⇒ `NUMBER_TYPE_COERCE` « Value "x" is not int. » (conforme) ;
     `{"nsfw":"x"}` ⇒ **`BOOLEAN_TYPE_CONVERT` « Must be either true or false. »** (différent).
  2. `{"type":2}` sur un salon texte d'une guilde sans `NEWS` ⇒ 400 `50035`, `type` :
     **`BASE_TYPE_CHOICES` « Value must be one of (0,). »** (différent) ; `{"parent_id":"1"}` ⇒
     `CHANNEL_PARENT_INVALID` « Category does not exist » (conforme, message confirmé).
  3. `/channels/1` ⇒ **404 `10003`** ; `$CH2` ⇒ **403 `50001`** (différent : existence et
     accès sont vérifiés **avant** la validation du corps ; répond aussi au point 6 d'UR-001).
  4. PATCH `{"name":"x"}` d'un DM 1:1 ⇒ 200, salon inchangé, sans `name` (conforme).
  5. Un seul 400 `50035` réunit `name` (`BASE_TYPE_BAD_LENGTH` « Must be between 1 and 100 in
     length. » **et** `CHANNEL_NAME_INVALID` « Channel name cannot be "" ») et
     `rate_limit_per_user` (`NUMBER_TYPE_MIN`), **sans** `type` (différent : la forme du corps et
     la règle du nom sont réunies, le refus de type vient après).
- **Suites** : M1-ADR-05C (ordre du pipeline, validation en deux phases), PAR-ERR-03A (booléens
  du corps), PAR-ERR-03B (alignement de la route), MP-UR004B (questions restées ouvertes :
  booléen numérique, `type` 5 sans `NEWS`, phase de `parent_id`, booléen en query).
- **Réponse, 2ᵉ exécution** : Observé le 2026-12-03 (sonde, outil `ba17e11`, plan `dadee725`, 26
  étapes, 15 conformes, 10 différentes dont 2 connues, 1 non automatisée, nettoyage complet) :
  - 1 à 5 rejouées : mêmes réponses ; `{"type":5}` refusé « (0,) » dans une guilde sans `NEWS`.
  - 6.a `{"nsfw":1}` ⇒ **200, `nsfw: true`** (un nombre est accepté comme booléen).
  - 6.b `{"name":""}` ⇒ les deux codes (conforme) ; 6.c `{"name":"","parent_id":"1"}` ⇒ `name`
    seul (conforme : `parent_id` en phase 2).
  - 7.a `{"type":99}` ⇒ **`ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. »** ; 7.b
    `{"name":"","type":99}` ⇒ **`type` seul** (un `type` hors énumération coupe le reste de la
    validation).
  - 8 `PATCH /channels/1` corps `{` ⇒ 404 `10003` (conforme : salon avant lecture du corps).
  - 9 `{"rate_limit_per_user":-1}` sur un DM ⇒ 200 inchangé (conforme : clé ignorée).
  - 10 `GET /guilds/$G1?with_counts=maybe` ⇒ **`BOOLEAN_TYPE_CONVERT` « Must be either true or
    false. »** (même message que le corps).
  - 11.b `{"type":0}` sur un salon vocal ⇒ 400 `50035`, `type` : **`CHANNEL_TYPE_CHANGE_INVALID`
    « This channel's type cannot be changed »** (sans point final).
  - 12.a création `{"name":""}` ⇒ les deux codes (conforme) ; 12.b création de type 14 ⇒
    **400 `50024` « Cannot execute action on this channel type »**, sans arbre `errors`.
  - 13.b retour en type 0 ⇒ 200.
  - Quotas : les réponses 404/403 portent `X-RateLimit-*` et décrémentent le compteur du salon.
  - Suites : PAR-ERR-03F (booléens), PAR-ERR-03G (`type`), M1-ADR-05F (statuts E du tableau),
    MP-UR004C (scénario réaligné, nouvelles questions).

### UR-040 — Réponses éphémères hors du dictionnaire des messages ; heure des requêtes journalisées (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M2-02 (`6206c14`, `c7913ef`) ; amendement M2-ADR-07B
- **Concerne** : `interactions.md` `rule:ephemeral` ; `State/FakeDiscordState.Interactions.cs` (`_ephemeralMessages`) ; `RestAttempt.RecordedAt`
- **Décision** : (1) éphémères rangés à part, même visibilité que l'ADR 0007 § 6 ; (2) refus de
  callback stockés dans l'état (`InteractionEntity.Refusals`) ; (3) `RecordedAt` reste interne.
- **Réponse** : validé (en session, 2026-12-02), avec l'option « purger avec le salon » : quand un
  salon est supprimé, ses messages éphémères sortent de l'état dans le même commit (plus
  d'orphelins). `RecordedAt` reste interne. Conséquence : M2-ADR-07B fixe cette règle (et la
  réponse des routes à jeton sur un éphémère purgé), puis une tâche d'implémentation la suit.

### UR-038 — Écarts de NetCord face au protocole Gateway (`info`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M3-ADR-09, ADR 0009 (Contexte, Conséquences)
- **Concerne** : `gateway.md` `op 1`, `heartbeat-timeout`
- **Information** : NetCord @ `670c3a8` ignore l'op 1 du serveur, ne détecte pas l'absence d'op 11,
  pas de jitter au premier heartbeat, n'utilise pas `resume_gateway_url`, ne lit pas le `d` de l'op 9.
- **Réponse** : noté, rien à signaler en amont (en session, 2026-12-02). Aucune tâche.

### UR-037 — Temps et Gateway : heartbeat 45 s, pas de 4009 ni 4008 automatiques (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M3-ADR-09, ADR 0009 § 2 et § 4
- **Concerne** : `gateway.md` `heartbeat-timeout`, `send-rate-limit`, `op 1`, `op 11`, `4008`, `4009` ; `FakeDiscordOptions.GatewayHeartbeatInterval`, `PrivilegedIntents`
- **Décision** : horloge virtuelle sans effet sur la Gateway, heartbeat 45 s, pas de connexion
  zombie simulée, intents privilégiés activés par défaut, bornes de `Create`.
- **Réponse** : validé (en session, 2026-12-02). ADR 0009 inchangée.

### UR-036 — Pas de délai de garde réel dans `FlushAsync` (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M3-ADR-09, ADR 0009 § 7
- **Concerne** : `FakeDiscordGateway.FlushAsync`, `WaitForReadyAsync` ; guides (M6-01), skill `fake-gateway-event`
- **Décision** : arrêt par le `CancellationToken` du test, avec diagnostic ; borne de 10 000 faits ;
  pas de minuteur réel dans `src/`.
- **Réponse** : validé (en session, 2026-12-02). ADR 0009 inchangée.

### UR-035 — Fabriques Gateway : la configuration NetCord du bot (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M3-ADR-09, ADR 0009 § 7 et § 9 (`ee89ed5`)
- **Concerne** : `FakeDiscord.CreateGatewayClient(GatewayClientConfiguration?)`, `CreateShardedGatewayClient(…)`, `DiscordGatewayCloseCode`
- **Décision** : pas de surcharge `(intents, shard)` ; seams de transport remplacés sans erreur ;
  client reconnu par l'instance de son jeton ; énumération `DiscordGatewayCloseCode`.
- **Réponse** : validé (en session, 2026-12-02). ADR 0009 inchangée.

### UR-034 — Commandes Gateway synchrones, une seule barrière (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M3-ADR-09, [ADR 0009](adr/0009-gateway-fake.md) § 7 et § 8
- **Concerne** : API publique `FakeDiscordGateway` (`Disconnect`, `RequestReconnect`, `InvalidateSession`, `Dispatch`, `FlushAsync`)
- **Décision** : commandes synchrones ; `FlushAsync` seule barrière.
- **Réponse** : validé (en session, 2026-12-02). ADR 0009 inchangée.

### UR-032 — Seed d'un message épinglé : `SeededMessageOptions` (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-REST-05C, [ADR 0004 amendement 05C](adr/0004-fake-discord-public-api.md#amendement-05c--seed-dun-message-épinglé)
- **Concerne** : API publique `SeededMessageOptions.Pinned`, `Message(content, authorId, id, options)` ; `gateway.md` `CHANNEL_PINS_UPDATE`
- **Décision** : classe d'options, message né épinglé sans message système type 6,
  `MessageCreated` puis `ChannelPinsUpdated`, 251ᵉ pin seedé ⇒ `InvalidOperationException`.
- **Réponse** : validé (en session, 2026-12-02). Déjà implémenté (M1-REST-05C) ; aucune tâche.

### UR-031 — Seed d'un ban : `guild.Ban` (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-ADR-04E, [ADR 0004 amendement 04E](adr/0004-fake-discord-public-api.md#amendement-04e--seed-dun-ban)
- **Concerne** : API publique `SeededGuild.Ban(userId, reason)`
- **Décision** : le ban seedé suit la route (membre retiré, raison remplacée au re-ban), sans purge
  ni journal REST ; bot et propriétaire refusés ; ni `Unban` ni bulk.
- **Réponse** : validé (en session, 2026-12-02). L'implémentation reste la tâche M1-ADR-04E, inchangée.

### UR-029 — Propriétaire synthétique par défaut et `ownerId` (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-ADR-04D, [ADR 0004 amendement 04D](adr/0004-fake-discord-public-api.md#amendement-04d--propriétaire-des-guildes-seedées) ; implémentation M1-06
- **Concerne** : API publique `DiscordSeed.Guild(…, ownerId)`, `SeededGuild.OwnerId` ; `rest.md` `GET /guilds/{guild_id}`, `GET`/`DELETE /users/@me/guilds…` ; `errors.md` `50055`, `50013`
- **Décision** : propriétaire stocké et membre, par défaut un utilisateur synthétique `owner` non
  bot ; `ownerId` désigne un utilisateur existant ou le bot ; règle `50013` « bot ou propriétaire ».
- **Réponse** : validé (en session, 2026-12-02). Déjà implémenté (M1-06). Clôt UR-026 ; le point 3
  d'UR-016 est caduc.

### UR-026 — Propriétaire par défaut des guildes seedées (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-REST-10 (revue), M1-REST-06
- **Concerne** : `rest.md` `GET /guilds/{guild_id}`, `GET /users/@me/guilds`, `DELETE /users/@me/guilds/{guild_id}`, `DELETE /guilds/{guild_id}/members/{user_id}` ; `errors.md` `50055`, `50013`
- **Décision** : remplacée par l'amendement 04D (pistes (a) et (b) ensemble).
- **Réponse** : clos avec UR-029 (en session, 2026-12-02).

### UR-021 — Group DM : périmètre sans OAuth2 et départ du bot (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-ADR-04C, [ADR 0014 § 4](adr/0014-private-channels-dm-and-group-dm.md)
- **Concerne** : `rest.md` `POST /users/@me/channels`, `PUT /channels/{channel_id}/recipients/{user_id}`, `DELETE /channels/{channel_id}`
- **Décision** : aucun grant OAuth2 simulé (403 `50025` toujours, ligne du `PUT` 🟡) ; le group DM
  quitté par le bot sort de l'état (404 `10003` ensuite).
- **Réponse** : validé (en session, 2026-12-02). ADR 0014 inchangée.

### UR-020 — Seed des salons privés : `DMChannel`, `GroupDMChannel`, `SeededDMChannel` (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-ADR-04C, [ADR 0014 § 3](adr/0014-private-channels-dm-and-group-dm.md) ; implémentation M1-REST-02C1
- **Concerne** : API publique `DiscordSeed.DMChannel`, `DiscordSeed.GroupDMChannel`, `SeededDMChannel`
- **Décision** : noms alignés sur NetCord, poignée unique, ouverture par l'opération d'état de
  `POST /users/@me/channels`, bot toujours propriétaire, non-participant refusé.
- **Réponse** : validé (en session, 2026-12-02). Déjà implémenté ; M6-01 peut documenter ce seed.

### UR-018 — `pinned_at` à la seconde, pas de seed public de pin (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-REST-05 ; M1-REST-05C
- **Concerne** : `rest.md` `GET …/messages/pins` ; `State/FakeDiscordState.Pins.cs`
- **Décision** : (1) `pinned_at` tronqué à la seconde, strictement croissant par salon, pour la
  pagination `before` de NetCord ; (2) seed de pin levé par UR-032.
- **Réponse** : validé (en session, 2026-12-02). Aucune tâche.

### UR-015 — Seed des réactions (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-REST-04
- **Concerne** : API publique `Reaction(messageId, emoji, userId, burst = false)` sur `SeededTextChannel`, `SeededVoiceChannel`, `SeededDMChannel`
- **Décision** : méthode sur la poignée de salon plutôt qu'une poignée de message ; `burst: true`
  sème une super réaction.
- **Réponse** : validé (en session, 2026-12-02). Aucune tâche.

### UR-012 — Erratum E-001 du contrat OpenAPI (`décision`)

- **Statut** : Traité (2026-12-02)
- **Origine** : M1-T-01 (merge `01e6f35`) ; `extract-openapi-contract.py` (`apply_errata`) ; roadmap `PAR-SPEC-01`
- **Concerne** : `errors.md` `50035` ; `ChannelsConformanceTests`, `ContractInfrastructureTests`
- **Décision** : erratum local (code chaîne des erreurs de champ `50035`) ; le script échoue si la
  spec change de forme.
- **Réponse** : garder l'erratum, rien en amont (en session, 2026-12-02). PAR-SPEC-01 inchangée.

### UR-013 — Garde « un scénario de conformité par handler », sans exemption (`décision`)

- **Statut** : Traité (2026-11-28)
- **Origine** : M1-T-01 ; `ContractInfrastructureTests.ConformanceTests_EveryImplementedOperation_HasAScenarioTaggedWithItsKey` ; skill `dotnet-test-conventions` § Conformité
- **Concerne** : toutes les futures tâches REST/interactions
- **Décision** : tout handler REST enregistré doit avoir au moins un test non ignoré
  `[Parity("METHOD /path")]` dans le projet de conformité, terminé par `ContractAssert.Conforms` ;
  sinon `dotnet test` échoue. Pas de liste d'exemptions. L'extrait couvre toutes les opérations
  de la spec : ajouter un handler n'exige jamais de régénérer le contrat. Depuis M1-T-04 (merge
  `3b13a29`), le contrat est strict : les propriétés non déclarées par la spec sont rejetées.
- **Réponse** : solution proposée validée (en session, 2026-11-28) : garde stricte, sans liste
  d'exemptions, et texte du point mis à jour pour M1-T-04. Aucune tâche à créer.

### UR-006 — API de seed des salons (`décision`)

- **Statut** : Traité (2026-11-28)
- **Origine** : M1-ADR-13 ; [ADR 0013 § 6](adr/0013-channel-hierarchy-and-types.md)
- **Concerne** : API publique `SeededGuild`, `SeededCategory`, `SeededVoiceChannel`, `SeededForumChannel`, `SeededChannelOptions` (implémentation M1-REST-02B1)
- **Décision** : tout salon seedé rend une poignée, jamais un ID nu. Le parent se lit dans
  l'appel (`category.TextChannel(...)`). Une seule classe d'options pour tous les types, qui
  lève `ArgumentException` sur une option sans objet pour le type si sa valeur diffère du défaut
  (ex. `Topic` sur un salon vocal). Pas de réglages vocaux (`bitrate`, `user_limit`) dans le
  seed ; media et annuaire exclus. `Slowmode` y est (absorbe M1-REST-02D).
- **Réponse** : « ok pour la décision actuelle » (en session, 2026-11-28). ADR 0013 § 6 inchangé ;
  M1-REST-02B1 l'implémente tel quel.

### UR-007 — Périmètre des types de salons et des contrôles (`décision`)

- **Statut** : Traité (2026-11-28)
- **Origine** : M1-ADR-13 ; ADR 0013 § 1, § 4, § 5
- **Concerne** : `rest.md` `/channels/{channel_id}`, `/guilds/{guild_id}/channels` ; tâche M4-REST-10
- **Décision** :
  1. Le type 16 (media) est modélisé alors que la spec OpenAPI ne le liste pas (docs et NetCord oui).
  2. Tags de forum reportés à M4-REST-01 ; d'ici là validés puis ignorés.
  3. Aucune guilde n'exige `NEWS` ou Community pour un salon d'annonces ou stage (contrôles en M4-REST-10).
  4. Le listing d'une guilde est rendu par ID, pas par position.
  5. Les limites Discord (50 salons par catégorie, 500 par guilde) s'appliquent aussi au seed.
- **Réponse** : validé (en session, 2026-11-28) : un contrôle absent ou plus permissif que
  Discord parce qu'il dépend d'une fonctionnalité pas encore modélisée (`features`, tags de
  forum) est acceptable. Conséquences : les lignes concernées restent 🟡 avec la note du
  contrôle manquant ; M4-REST-10 et M4-REST-01 ajoutent les contrôles et adaptent les tests qui
  reposaient sur le comportement permissif.
