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

> Les points validés le 2026-12-22 (UR-108, 116, 120, 122, 124, 130, 131, 134, 137, 138, 147, 148,
> 149) et ceux que la sonde du 2026-12-27 a tranchés (UR-079, 083, 089, 092, 095, 129, 133, 136, 141,
> 142, 143, 159, 160) sont encore à leur place dans cette section : leur champ « Statut » fait foi.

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
  10. (ajout PAR-ERR-02A) Sous-ressources de `$G2` non encore observées, lectures seules :
      `GET …/members`, `GET …/roles/$G2`, `GET …/bans`, `GET …/invites`, `GET …/emojis`,
      `GET …/stickers`. Le fake rend 403 `50001` (extrapolé).
- **Résultat attendu** : 1 ⇒ 404 `10004` ; 2-4 ⇒ 403 `50001` (guilde inexistante en 4 ⇒ 404
  `10004`) ; 5 ⇒ 404 `10004` ; 6 ⇒ ~~400 `50035`~~ 403 `50001` (observé, UR-004 § 3) ;
  7 ⇒ followup accepté ; 9 ⇒ 404 `10004` ×2, puis 403 `50001` ; 8 ⇒ 404 `10004`
  (hypothèse du fake ; si 200, la preview d'une guilde découvrable échappe à `GuildAccess`).
- **Si différent** : changer le profil de la famille dans `GuildAccess` (aucun handler à toucher)
  ou l'ordre du pipeline (ADR 0005) ; corriger `errors.md` et les tests concernés.
- **Réponse** (partielle) : Observé le 2026-12-10 (sonde, outil `1.0.0+1c8126a`, plan `7db2f0e4`, aucun nettoyage nécessaire) : `$G2` sans le bot. 1 ⇒ `GET`/`PATCH`/`preview` de `$G2` et `GET /guilds/1` ⇒ 404 `10004` (conforme). 2 ⇒ `GET …/channels` ⇒ 403 `50001`, mais `GET …/members/{bot}` et `GET …/roles` ⇒ **404 `10004`** (profil « cachée », pas « refusée »). 3 ⇒ `GET /channels/$CH2` et `…/messages` ⇒ 403 `50001` (conforme). 4 ⇒ commandes de `$G2` ⇒ 403 `50001` ; pour une guilde **inexistante** aussi 403 `50001` (pas 404). 5 ⇒ 404 `10004`. 8 ⇒ preview d'une guilde non découvrable 404 `10004` ; cas découvrable non observé. 9 ⇒ `PATCH /guilds/1` et `PATCH /guilds/$G2` `{"name":""}` ⇒ 404 `10004` (accès avant forme) ; **`POST /guilds/$G2/channels` `{"name":""}` ⇒ 400 `50035`** (forme avant accès : E2 démentie pour cette route ; `BASE_TYPE_BAD_LENGTH` + `CHANNEL_NAME_INVALID` réunis, E12 confirmée à la création). Toutes les 4xx portent les en-têtes `X-RateLimit-*` (E13). Restent : 7 (geste humain, MP-04B), 8 avec une guilde Discovery. Suites : PAR-ERR-02A, PAR-ERR-03D, M1-ADR-05I.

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
- **Réponse** (partielle) : Observé le 2026-12-06 (sonde, outil `b2481df`, plan `67bc0642`,
  1 `IDENTIFY`) : étapes 1 (invitation dans `$G2`) et 2 (expulsion) **non jouées** (gestes
  humains, MP-04B) : l'hypothèse reste ouverte. Seule la connexion préalable (`GUILDS` +
  `GUILD_MEMBERS`) a été observée : `compress=uncompressed` accepté (UR-060) ; `READY.guilds` =
  `[{id, unavailable: true}]` ; puis `GUILD_CREATE` de `$G1` seul, sans `GUILD_MEMBER_ADD` dans la
  fenêtre de 2 s (trivial pour un bot déjà membre : ce n'est pas la preuve de l'hypothèse) ; ce
  `GUILD_CREATE` initial porte `unavailable: false`, `joined_at`, `large`, `owner_id`,
  `member_count` (total réel) et un tableau `members` réduit au **seul bot**.
  Suites : MP-04B (étapes 1 et 2), M3-02 (forme du `GUILD_CREATE` initial : `members` = le bot),
  PAR-GW-01 après l'observation des étapes 1 et 2.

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
- **Réponse** (partielle) : Observé le 2026-12-10 (sonde, outil `1.0.0+1c8126a`, plan `c00e857c`) : 1 (`access_tokens` invalides) ⇒ **400 `50033`** « Invalid Recipient(s) » (pas 403 `50025`) ; 2.a `recipient_id` inconnu ⇒ **400 `50033`** (pas `10013`) ; 2.c DM vers un autre bot ⇒ **400** `50007` « Cannot send messages to this user », aucun salon créé ; 3 `PATCH /users/@me` avatar WebP ⇒ 200, `avatar` = hash de 32 caractères hexadécimaux ; 4 `GET /users/@me` ⇒ `bot` true, `verified` true, `global_name`/`avatar`/`banner`/`email`/`accent_color` null, `locale` « en-US », `flags`/`public_flags`/`premium_type` 0 ; `discriminator` et `mfa_enabled` propres au compte (le fake garde `"0"`/`false`) ; champs non écrits par le fake : `avatar_decoration_data`, `banner_color`, `bio`, `clan`, `collectibles`, `display_name_styles`. Reste : 2.b (DM vers le bot lui-même, geste humain ; 400 `50007` par analogie, non observé). Suite : PAR-REST-01A (livré le 2026-12-28).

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

### UR-010 — Lot C : conversion et bornes par type de salon (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-13 ; ADR 0013 § 1, § 5 ; roadmap `PAR-REST-02` (complète UR-004)
- **Concerne** : `PATCH /channels/{channel_id}`, `POST /guilds/{guild_id}/channels`, `POST /channels/{channel_id}/messages`, `30013`, `30052`, `40058`, `50035`
- **Hypothèse** : conversion 0 → 5 remet `rate_limit_per_user` à 0 et s'applique avant les
  autres champs ; sans `NEWS`, Discord refuse ~~(le fake accepte)~~ et le fake refuse aussi,
  « (0,) » (UR-004, UR-065 ; révision M1-ADR-05G, livré par PAR-ERR-03G) ; création d'un
  type 5 ou 13 sans la fonctionnalité acceptée par le fake (E19, UR-066) ; `topic` > 1024 hors forum ⇒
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
  9. (ajout M1-ADR-05G) Dans `$G1` (sans `NEWS` ni Community) : `POST /guilds/$G1/channels`
     `{"name":"probe-news","type":5}`, puis `{"name":"probe-stage","type":13}` ; noter statut,
     `code`, arbre `errors` (supprimer ce qui a été créé). Dans une guilde Community : sur un salon
     d'annonces `{"type":2}`, puis `{"type":0}`, puis retour `{"type":5}` ; sur un salon texte
     `{"type":2}`.
- **Fake depuis le 2026-12-27** : aligné sur l'observé par PAR-REST-02C et PAR-REST-02D (merge
  `79fdf48`) ; l'hypothèse ci-dessus et le résultat attendu ci-dessous décrivent l'état antérieur.
  Restent la création des types 5 et 13 selon les `features` (M4-ADR-10) et les extrapolations que
  vérifiera MP-UR010A.
- **Résultat attendu** : 9 ⇒ le fake rend 201 aux deux créations (E19, UR-066 ; le résultat
  fixe la réponse de M4-REST-10) ; en guilde Community « (0, 5) », 200, 200, puis « (0, 5) »
  (le fake, sans `NEWS`, refuse le retour en 5 avec « (0,) » : écart assumé, UR-067) ; 1 ⇒ `type: 5`, slowmode 0 ou absent (noter le refus en guilde non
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
  convertible, reçoit `CHANNEL_TYPE_CHANGE_INVALID` depuis PAR-ERR-03G, observé sur un vocal ;
  et la création de type 14 ⇒ 400 `50024`, observé UR-004 2ᵉ exécution § 12.b) (tests
  `Rest/Channels/ModifyChannelTypeTests.cs`, `State/ChannelUpdateStateTests.cs`) ; 8 ⇒ hypothèses
  de l'amendement 05C de l'ADR 0005 : `rate_limit_per_user` seul (`topic` > 1024 jugé en phase 2,
  E9) ; `name` à deux codes (`BASE_TYPE_BAD_LENGTH`, `CHANNEL_NAME_INVALID`, E12) ; `type`
  `BASE_TYPE_CHOICES` (E10).
- **Si différent** : corriger `ChannelTraits`, les refus d'état, `errors.md` ; le résultat de 1
  en guilde non Community fixe le contenu de M4-REST-10.
- **Réponse** (partielle) : Observé le 2026-12-10 (sonde, outil `1.0.0+1c8126a`, plan `249df1a3`, `$G1` sans `COMMUNITY` ni `NEWS`, sans boost, 4 salons nettoyés) : création type 5 ⇒ 400 `50035` `BASE_TYPE_CHOICES` « Value must be one of {0, 2, 4, 6, 13, 14, 15, 16, 21}. » (accolades) ; types 13 et 16 ⇒ 400 `50024` sans arbre ; forum (15) ⇒ 201 ; voix sans `bitrate` ⇒ 64000, `user_limit` 0. 1 ⇒ `{"type":5}` sur un texte ⇒ « (0,) ». 2 ⇒ `topic` de 1025 sur un texte ⇒ `BASE_TYPE_MAX_LENGTH` « Must be 1024 or fewer in length. » (phase 1 : 8 ⇒ réuni avec `rate_limit_per_user` `NUMBER_TYPE_MIN` dans un seul 400) ; forum ⇒ 200. 3 ⇒ `user_limit` 100 ⇒ `NUMBER_TYPE_MAX` « int value should be less than or equal to 99. » ; `bitrate` 500000 ⇒ **400 `50035`** `bitrate` `NUMBER_TYPE_MAX` « int32 value should be less than or equal to 96000. » (pas `30052`). 6 ⇒ `topic` « x » sur une voix ⇒ 400 `CHANNEL_TOPIC_INVALID` « Field contains at least one word that is not allowed. » (une valeur seulement) ; `nsfw` sur une catégorie ⇒ 200, champ absent, un `CHANNEL_UPDATE`. 7 ⇒ `bitrate`/`user_limit`/`video_quality_mode` null ⇒ 200, inchangés ; `rtc_region` null ⇒ null ; `default_sort_order` null ⇒ null ; `default_forum_layout` null ⇒ 0 ; `default_tag_setting` « x » ⇒ `ENUM_TYPE_COERCE` ; `available_tags` accepté ; `flags` 2 ⇒ reste 0 ; `{"type":14}` sur un texte ⇒ « (0,) » ; `default_thread_rate_limit_per_user` null sur un texte ⇒ champ **absent** ; `{"type":16}` sur un forum ⇒ `CHANNEL_TYPE_CHANGE_INVALID`. **Tout `PATCH` accepté produit un `CHANNEL_UPDATE`**, même sans changement visible (14 sur 14). Restent : 4, 5, 6.a, 9.c-9.e et E18 (guilde Community avec `NEWS`), 6.b avec une autre valeur. Suites : M4-ADR-10 (création 5/13/16 sans fonctionnalité contredit UR-066), PAR-REST-02C.
  _Complément_ — Observé le 2026-12-10 (sonde, 2ᵉ lancement, outil `1.0.0+b99e056`, plan `249df1a3`, run complet, `$G1` **Community avec `NEWS`** (ajoutées ensemble, effets non séparables), sans boost, 6 salons nettoyés) : refus de forme, `null` de 7, création de voix et `CHANNEL_UPDATE` par `PATCH` accepté (19/19) reproduits. Création : type 5 ⇒ **201** (400 `50035` sans `NEWS`), type 13 ⇒ **201** (400 `50024` sans Community), forum ⇒ 201 dans les deux guildes, **media (16) ⇒ 400 `50024` même avec Community et `NEWS`**. 1 ⇒ `{"type":5}` sur un texte en slowmode 30 ⇒ 200, **`rate_limit_per_user` conservé à 30** (l'hypothèse de remise à 0 est réfutée), retour en texte ⇒ 200, 30. 5 ⇒ `default_thread_rate_limit_per_user` **absent** à la lecture d'un salon d'annonces tant qu'il n'est pas posé ; `PATCH` à 5 ⇒ 200, présent ensuite. 6.a ⇒ `rate_limit_per_user` 5 sur des annonces ⇒ **200, appliqué**, un `CHANNEL_UPDATE`. 6.b ⇒ `CHANNEL_TOPIC_INVALID` reproduit (même valeur « x »). 7.k ⇒ `{"type":14}` sur un texte ⇒ « Value must be one of (0, 5). » avec `NEWS` (« (0,) » sans). 9.c ⇒ `{"type":2}` sur des annonces ⇒ « (0, 5) » ; 9.d annonces → texte ⇒ 200 ; **9.e retour en 5 ⇒ 200** (la conversion à sens unique d'UR-067 ne vaut que sans `NEWS`). Restent : 4 (aucun salon media créable par le bot), 6.b avec une autre valeur de `topic`.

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
- **Réponse** (partielle) : Observé le 2026-12-06 (sonde, outil `b2481df`, plan `b36bea9b`,
  45 étapes, nettoyage complet). Précondition manquée : le DM bot ↔ `$Operator` était **vide**
  (0.b : 200 `[]`), donc 2.c, 4.a et 6 non jouées (aucune requête destructive partie) ; 9.g et
  9.k à 9.m non jouées (salons media et d'annonces non créés).
  1. 1.a ⇒ `errors.message_reference` `MESSAGE_REFERENCE_UNKNOWN_MESSAGE` (conforme) ; 1.b ⇒
     `errors.embeds` `MAX_EMBED_SIZE_EXCEEDED` (conforme) ; 1.c ⇒ **`errors.allowed_mentions`**
     (pas `.users`) `MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE` « parse:["users"] and users:
     [ids...] are mutually exclusive. » ; 1.d ⇒ `errors.allowed_mentions.parse.0`
     **`ENUM_TYPE_COERCE`** « Value "x" is not a valid enum value. » ; 1.e ⇒ `errors.embeds.0.url`
     porte **deux** erreurs : `URL_TYPE_INVALID_SCHEME` « Scheme "x" is not supported. Scheme must
     be one of ('http', 'https'). » puis `URL_TYPE_INVALID_URL` « Not a well formed URL. ».
  2. 2.a doublon ⇒ `errors.messages.1` **`SET_TYPE_ALREADY_CONTAINS_VALUE`** « The set already
     contains this value » ; 2.b ⇒ 400 `50034` « You can only bulk delete messages that are under
     14 days old. » (conforme).
  3. Crosspost d'un message de salon texte ⇒ **403 `50001`** (pas 400 `50024` ; cause, type ou
     permission, non établie).
  4. 4.b ⇒ 400 `50006` (conforme) ; 4.c non automatisée ; 4.d `attachments: [{"id": <pièce
     absente>}]` ⇒ **400 `50035` `errors.attachments.0` `ATTACHMENT_NOT_FOUND`** « Attachment
     data not found » (le fake rend 200).
  5. `POST {}` sur un salon inexistant ⇒ 404 `10003` (conforme, E1).
  7. `around` ⇒ 2 + cible + 2 (conforme) ; `before` et `after` ensemble ⇒ 200, **`after` seul
     appliqué**.
  8. `"nonce": 123` ⇒ renvoyé **en nombre**.
  9. Catégorie et forum créés ; annonces refusées (`BASE_TYPE_CHOICES` « Value must be one of {0,
     2, 4, 6, 13, 14, 15, 16, 21}. » : `$G1` sans `NEWS`) ; media refusé 400 `50024`. Message dans
     une catégorie ⇒ 400 `50008` (conforme) ; dans un forum ⇒ **400 `50008`** (pas `40058`) ;
     `GET …/messages` d'une catégorie ou d'un forum ⇒ **200 `[]`** ; bulk-delete dans une
     catégorie ⇒ **204** ; message de catégorie ⇒ 404 `10008` (conforme).
  10. 10.a ⇒ 403 `50001` (conforme, E1) ; 10.b `GET /channels/1/messages?limit=abc` ⇒ **400
      `50035` `NUMBER_TYPE_COERCE`** : la query est validée **avant** la portée (E4 infirmée pour
      la query) ; 10.c `{"content":123}` ⇒ 404 `10008`, non probant (`123` est sans doute
      converti en chaîne).
  Restent ouverts : 2.c, 4.a, 6 (relance après qu'`$Operator` a écrit au bot en DM), cause du
  crosspost (3), 4.c, media (9.g) et annonces (9.k à 9.m : guilde avec `NEWS`), 10.c.
  Suites : M1-ADR-05H, PAR-ERR-04A, PAR-ERR-04B, MP-UR011B, MP-RUN-01C.

  _Complément_ — Observé le 2026-12-19 (sonde, 2ᵉ lancement, outil `1.0.0+061a9b7`, plan
  `b36bea9b`, run complet, 46 étapes : 30 conformes, 14 différentes, 2 non conclues (4.c, 9.g) ;
  `$G1` Community avec `NEWS` ; 0 `IDENTIFY`, nettoyage complet, message de `$Operator` intact).
  Tout ce qui avait été joué le 2026-12-06 est **reproduit à l'identique** (1, 2.a, 2.b, 3, 4.b,
  4.d, 5, 7, 8, 9.a-9.j, 9.n, 10). Précondition 0.b remplie.
  - **2.c** bulk-delete dans le DM (un message du DM et un message de `$CH1`) ⇒ **403 `50003`**
    « Cannot execute action on a DM channel » : le type du salon est jugé avant les messages.
  - **4.a** édition du message de `$Operator` dans le DM ⇒ **403 `50005`** « Cannot edit a message
    authored by another user ».
  - **6** suppression du message de `$Operator` dans le DM ⇒ **403 `50003`** (le message reste).
  - **3** (cause) : crosspost dans un salon texte ⇒ 403 `50001` « Missing Access », reproduit ;
    le même bot, dans la même guilde, crosspost dans un salon d'annonces créé par la run (9.l ⇒ 200) :
    la cause est **le type de salon**, pas une permission.
  - **9** : annonces ⇒ 201 ; media ⇒ 400 `50024` même avec Community et `NEWS` (comme UR-010), donc
    9.g non jouable ; **9.k** ⇒ 200, `flags` 0 ; **9.l** crosspost ⇒ 200, `flags` 1
    (`CROSSPOSTED`) ; **9.m** second crosspost ⇒ 400 `40033` « This message has already been
    crossposted. » (**avec point final**, le fake l'omet).
  - **7.i** `after` seul appliqué, reproduit mais non discriminant (5 messages seulement après le
    curseur) ; **10.c** ⇒ 404 `10008`, toujours non probant.
  Restent : 4.c (multipart, MP-04C), 7.i en variante discriminante et 10.c en corps non
  convertible (MP-UR011B) ; 9.g clos comme non observable (UR-108). Suites : PAR-ERR-04A
  (point final de `40033`), PAR-ERR-04B, MP-UR011B, MP-RUN-01C.

  _Complément_ — Observé le 2026-12-27 (sonde, `--steps 0,4.c,7,10,11,12`, plan `669b421f`,
  nettoyage complet) : **4.c** une édition qui ne liste que la première de deux pièces jointes garde
  celle-là et retire l'autre ; **7** `before` et `after` ensemble ⇒ `after` seul, qui rend les
  messages les plus proches du curseur (discriminant) ; **10** objet en `content` sur un message
  inexistant ⇒ 404 `10008` ; `"content": 123` ⇒ 200, converti en `"123"` ; `[]` ⇒ 400 `50035`
  `content` `STRING_TYPE_CONVERT` « Could not interpret "[]" as string. ». Reste 10.c : le 404 ne dit
  pas si le message est cherché avant le corps, ou si un objet est converti (MP-UR011D ; l'ordre du
  fake ne change pas d'ici là). Suites : PAR-ERR-04D.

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
- **Résultat attendu** : 1 ⇒ 404 `10014` ×3, puis 204 ; 2 ⇒ `[]` ; 3 ⇒ 204 ; 4 ⇒ 400 `30010`, puis 204 ; 5 ⇒ 400 `50035` ; 6 ⇒ 204, deux réactions ; 7 ⇒ ~~400 `10014`~~ 404 `10003` (amendement 05C, E1) ; 8 ⇒ ~~400 `10014`~~ 404 `10014` (E3 ; le fake rend toujours 404 pour `10014`, `DiscordError.UnknownEmoji`, corrigé le 2026-12-06 après la relecture de MP-01B), 404 `10003` (E7).
- **Si différent** : corriger `State/Reactions.cs` (parseur), `FakeDiscordState.Reactions.cs`, `ReactionValidators.cs`, `errors.md`, `rest.md` et les tests.
- **Réponse** (partielle) : Observé le 2026-12-06 (sonde, outil `b2481df`, plan `2564f05e`,
  38 étapes, 29 conformes, 9 différentes, nettoyage complet) :
  1. `DELETE` d'une réaction absente ⇒ **204** pour `…/@me`, `…/{user_id}` et `…/{emoji_name}`
     (fauxcord avait raison) ; `DELETE …/reactions` sans réaction ⇒ 204 (conforme).
  2. `GET …/{emoji}` inutilisé ⇒ 200 `[]` (conforme).
  3. `PUT …/wave:1/@me` (emoji personnalisé inexistant) ⇒ **400 `10014` « Unknown Emoji »**.
  4. 20 emojis ⇒ 204 ; le 21ᵉ ⇒ **403** `30010` « Maximum number of reactions reached (20) » ;
     reposer le 1ᵉʳ ⇒ 204.
  5. `?type=2` ⇒ 400 `50035`, `errors.type` porte **deux** erreurs : `BASE_TYPE_CHOICES` « Value
     must be one of (0, 1). » et `NUMBER_TYPE_MAX` « int32 value should be less than or equal to
     1. ».
  6. `é` ⇒ **400 `10014`** ; `❤` et `❤️` ⇒ 204, **deux** réactions distinctes (conforme).
  7. Salon inexistant + emoji mal formé ⇒ 404 `10003` (conforme, E1).
  8. Message inexistant + emoji mal formé ⇒ **404 `10008`** (le message passe avant la forme de
     l'emoji : E3 démentie) ; `PUT /channels/1/messages/abc/…` ⇒ **400 `50035`
     `errors.message_id` `NUMBER_TYPE_COERCE`** « Value "abc" is not snowflake. » (la forme d'un
     ID du chemin passe avant la portée : E7 démentie, le fake actuel avait raison).
  Restent à observer (MP-UR014B) : emoji mal formé sur `GET` et les trois `DELETE` (statut,
  ordre), `日本` et ASCII seuls, emoji personnalisé existant d'une autre guilde, `type=-1`.
  Décisions associées : UR-070, UR-071, UR-072. Suites : M1-ADR-05H, PAR-ERR-05A, PAR-ERR-03C
  (ordre), M4-ADR-04A, MP-UR014B.
  Observé le 2026-12-27 (sonde, `--steps 0,9,10,11`, plan `26081f18`) : emoji mal formé (`x`) sur
  `GET …/{emoji}` et les trois `DELETE` ⇒ **400 `10014`** (404 dans le fake, UR-072) ; sur un
  message inexistant ⇒ 404 `10008` pour les quatre (conforme) ; `日本`, `1` et `a` au `PUT` ⇒ 400
  `10014` (conforme, UR-071) ; `?type=-1` ⇒ 400 `50035` `type` **`ENUM_TYPE_COERCE`** seul,
  « Value "-1" is not a valid enum value. ». Reste 9.l (emoji personnalisé d'une autre guilde,
  `Guilds:G5` non configuré, MP-RUN-08). Suites : PAR-ERR-05B.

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
- **Réponse** (partielle) : Observé le 2026-12-06 (sonde, outil `b2481df`, plan `6e2c7f18`,
  526 requêtes, 1 `IDENTIFY`, 11 conformes, 8 différentes, 1 non automatisée (3.d), nettoyage
  complet ; `$G1` est Community) :
  1. `PUT` pins deux fois ⇒ 204 ×2, le second **sans dispatch** (conforme). `DELETE` d'un message
     jamais épinglé ⇒ 204 **avec** `MESSAGE_UPDATE` (`pinned: false`) puis `CHANNEL_PINS_UPDATE`
     (`last_pin_timestamp` du pin restant). Un seul message système type 6 (conforme).
  2. Pin ⇒ `MESSAGE_UPDATE` (`pinned: true`), `CHANNEL_PINS_UPDATE`, puis `MESSAGE_CREATE` type 6
     (auteur le bot, `message_reference` vers le message), deux fois sur deux (conforme). Dépin du
     seul pin ⇒ **`CHANNEL_PINS_UPDATE` (`last_pin_timestamp: null`) puis `MESSAGE_UPDATE`**, sans
     message système : ordre inverse de celui du 1 (chacun vu une fois : stabilité à confirmer).
     `last_pin_timestamp` du dispatch : 6 décimales, `+00:00`. `GET /channels/$CH1` après le
     dernier dépin ⇒ clé **absente** (ni `null`). Supprimer un message épinglé ⇒ `MESSAGE_DELETE`
     seul (conforme).
  3. 251ᵉ pin ⇒ 400 `30003` « Maximum number of pins reached (250) » (conforme) ; pin du message
     type 6 (salon plein) ⇒ 400 `50021` « Cannot execute action on a system message », testé avant
     `30003` (conforme) ; type 20 non testé (geste humain).
  4. `GET …/pins` sur catégorie et forum ⇒ **200 `{"items":[],"has_more":false}`** ; `POST
     …/typing` ⇒ **204** (pas de `50024`).
  5. `before=yesterday` ⇒ 400 `50035` **`DATE_TIME_TYPE_PARSE`** « Could not parse yesterday.
     Should be ISO8601. ».
  Restent à observer : ordre du dépin (relance `--steps 0,1,2`), type 20 (MP-04B). Extrapolations
  retenues par le fake : media comme forum (pas de `50024`), clé `last_pin_timestamp` omise aussi
  pour un DM. Suites : PAR-REST-06A, M3-03 (forme de `CHANNEL_PINS_UPDATE`), MP-UR017B.
  Observé le 2026-12-27 (sonde, `--steps 0,1,2` trois fois, `0,4`, `0,6`, plan `8368f71e`) : re-pin ⇒
  204 sans dispatch (3/3), un seul message système. **L'ordre entre `MESSAGE_UPDATE` et
  `CHANNEL_PINS_UPDATE` n'est pas stable** : avec le 2026-12-06, `MESSAGE_UPDATE` arrive en premier
  8 fois sur 11 au pin, 2 sur 5 au dépin d'un message épinglé, 2 sur 5 au dépin d'un message non
  épinglé. Le `MESSAGE_CREATE` système suit toujours les deux (9/9). Chaque ordre du fake a été
  observé : il est gardé, sans qu'un bot doive en dépendre. Liste des pins : plus récent d'abord,
  `before` exclusif. Reste le type 20 (MP-04B). Suites : PAR-REST-06B, PAR-GW-09, MP-UR017C.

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
  7. `mute`/`deaf`/`channel_id` acceptés hors vocal (Discord : 400, `40032` ?) : la route ne consulte pas encore l'état vocal de M3-07 (M1-REST-07C).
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
- **Réponse** (partielle) : Observé le 2026-12-10 (sonde, outil `1.0.0+1c8126a`, plan `b19419f6` ; `Users:OtherBot` mal configuré : membre de `$G1`, donc 1.b, 2.b, 5.b non concluants) :
  1.a utilisateur inexistant ⇒ 404 `10013` (conforme). 2.a `PATCH roles:["<rôle inconnu>"]` ⇒ **200**, l'ID inconnu est ignoré (ni `10011` ni `50035`) et les rôles du membre sont remplacés ; 2.b `PUT …/roles/<inconnu>` sur un membre ⇒ 404 `10011`. 3.a `PUT …/roles/@everyone` ⇒ **404 `10011`** (ni `50028` ni 204) ; 3.b `PATCH roles:[@everyone]` ⇒ 200, `@everyone` jamais dans `roles`. 5.a `PUT …/members/{déjà membre}` avec `access_token:"x"` ⇒ **403 `50025`** (jeton lu avant « déjà membre »). 6.a timeout au 2099-01-01 ⇒ 400 `50035` `communication_disabled_until` **`INVALID_COMMUNICATION_DISABLED_TIMESTAMP`** « Invalid communication disabled timestamp » ; 6.b/6.c date non ISO ⇒ `DATE_TIME_TYPE_PARSE` « Could not parse <valeur>. Should be ISO8601. ». 7 `PATCH mute:true` hors vocal ⇒ **400 `40032`** « Target user is not connected to voice. ». 8 recherche `a` ⇒ liste vide (ordre non observé). 9 `PATCH nick:123` sur un utilisateur inexistant ⇒ 404 `10013` : membre résolu **avant** la forme du corps (E3 démentie pour `PATCH …/members/{user_id}`). Restent : 1.b, 2.b, 5.b (non-membre, `Users:OtherBot` hors de `$G1`), 4 (geste humain), 8 (terme qui trouve plusieurs membres). Suites : PAR-REST-07A, MP-UR019B, relance MP-RUN-02B.
  _Complément_ — Observé le 2026-12-10 (sonde, 2ᵉ lancement, outil `1.0.0+b99e056`, plan `b19419f6`) : le bot n'était plus membre d'**aucune** guilde (`/users/@me/guilds` vide), donc 0.a, 1.b, 2.a, 2.b, 3.a-3.c, 5.a, 5.b, 7, 8 ⇒ 404 `10004` ; 1.b, 2.b, 5.b restent non concluants. Ordre sur une guilde où le bot n'est pas : `GET`/`PATCH …/members/{inexistant}` ⇒ **404 `10013` avant `10004`** (et avant la forme du corps, 9 stable) ; `communication_disabled_until` invalide ⇒ **400 `50035` avant `10004`** (codes et messages de 6.a-6.c stables) ; `10004` avant le jeton (`50025`), avant le rôle (`10011`), avant le mute (`40032`). Rien n'a été écrit.
  _Complément_ — Observé le 2026-12-11 (sonde, 3ᵉ lancement, outil `1.0.0+027f7c5`, plan `b19419f6`, `$OtherBot` hors de `$G1`, 17 étapes, aucun jeton dans le journal) : 1.b utilisateur existant non membre ⇒ 404 `10007` « Unknown Member » (conforme) ; 2.b `PUT …/members/$OtherBot/roles/<rôle inconnu>` sur un **non-membre** ⇒ **404 `10011`** : le rôle est cherché **avant** le membre (et 3.a montre que `@everyone` y compte comme rôle inconnu) ; 5.b `PUT …/members/$OtherBot {"access_token":"x"}` ⇒ 403 `50025` « Invalid OAuth2 access token » (conforme). Stables : 1.a, 2.a (le 2026-12-10, le seul rôle de `$Second` avait disparu après 2.a : liste bien remplacée), 3.a, 5.a, 6.a-6.c, 7, 9. `X-RateLimit-Remaining` présent sur toutes les réponses, 404 et 403 compris. Non observés (à ne pas noter comme tels) : le `DELETE …/roles/{role_id}` (même ordre retenu par extrapolation) ; l'ordre `10013` vs `10011` sur ces routes. Non probants : 3.b/3.c (`$Second` sans rôle en 0.a). Restent : 4 (geste humain, MP-04B / MP-ADR-15F), 8 (terme qui trouve plusieurs membres), 3.b/3.c sur un membre qui porte un rôle. Le rôle retiré à `$Second` le 2026-12-10 n'a pas été remis (sans gravité si le compte est jetable). Suites : PAR-REST-07A (amendée), MP-UR019B (amendée), relance MP-RUN-02B `--steps 0,3,8`.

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
- **Mise à jour PAR-ERR-03C** : livré ; tout ID mal formé du chemin (`user_id` compris) rend son `50035` seul,
  avant l'accès ; le corps du `PUT` est jugé après l'accès (extrapolé).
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
  5. (ajout PAR-REST-08A) `bulk-delete` de deux messages système non supprimables, sans message
     ordinaire. Attendu : 204, rien de supprimé, aucun `MESSAGE_DELETE_BULK` (hypothèse du fake).
- **Résultat attendu** : 1 ⇒ 403 `50021` (observé le 2026-12-10) ; 2 ⇒ 403 `50003` ; 3 ⇒ 204, seul
  le message ordinaire est supprimé (observé) ; 4 ⇒ 204 (observé) ; 5 ⇒ 204, rien de supprimé,
  aucun `MESSAGE_DELETE_BULK` (hypothèse). Relance : MP-RUN-16.
- **Si différent** : corriger `IsDeletableMessageType`/l'ordre dans `FakeDiscordState.Messages.cs`,
  le bulk-delete, `errors.md`, `rest.md` et les tests.
- **Réponse** (partielle) : Observé le 2026-12-10 (sonde, outil `1.0.0+1c8126a`, plan `fce5072f`, nettoyage complet) :
  1 `DELETE` du message de départ d'un fil (type 21) ⇒ **403** `50021` « Cannot execute action on a system message » (code conforme, statut 403 et non 400). 3 `bulk-delete` d'un message ordinaire et du message de départ ⇒ **204**, seul le message ordinaire est supprimé, le message système reste (le fake supprime les deux). 4 `DELETE` du message système d'un pin (type 6) ⇒ 204 (conforme). Types 1 à 5 : extrapolés. Reste : 2 (`50003` dans un DM, geste humain, MP-04B). Suite : PAR-REST-08A.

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
- **Réponse** (partielle) : Observé le 2026-12-27 (sonde, plan `c8f45e47`, run interrompu à 3.a, les
  242 rôles créés tous supprimés) :
  1. `DELETE` d'`@everyone` ⇒ 400 `50028` « Invalid Role » (conforme). `PATCH` qui le met en
     position 3 ⇒ **200** : `@everyone` reste en 0, les autres rôles sont renumérotés de façon
     contiguë, ordre conservé, un `GUILD_ROLE_UPDATE` par rôle renuméroté (7 ; vu une fois).
  2. Un rôle créé prend la **position 1** (trois fois), sans renumérotation ni `GUILD_ROLE_UPDATE`.
  3. 250 rôles au plus, `@everyone` et rôles gérés compris ; le suivant ⇒ 400 `30005` « Maximum
     number of **server** roles reached (250) ». Discord limite aussi à environ 250 créations de
     rôles par 48 h ; les refus `30005` comptent.
  4. Non concluant : 400 `50013`, le rôle du bot étant trop bas (statut **400**, pas 403).
  5. Supprimer un rôle porté ⇒ **`GUILD_MEMBER_UPDATE` puis `GUILD_ROLE_DELETE`** ; rôle retiré.
  6. `"permissions":"abc"` ⇒ **`NUMBER_TYPE_COERCE`** « Value "abc" is not int. », aussi au `PATCH`
     d'un rôle inexistant (forme avant recherche).
  7. `GET …/roles` rend l'ordre des ID, même quand les positions ne le suivent pas (conforme).

  Reste 4 : `run UR-024 --steps 0,2,4`, rôle du bot en haut de la liste. Suites : PAR-REST-15,
  MP-01U, MP-UR024B.
  Choix de PAR-REST-15, à revoir si tu le souhaites : `guild.Role` du seed continue d'empiler les
  rôles (le dernier déclaré est le plus haut), pour qu'un test puisse décrire une hiérarchie ; seul
  un rôle créé par l'API arrive en position 1.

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
  7. (ajout M4-REST-05B) `{"limit":2}` avec un bot sans aucune permission. Le fake n'en exige pas, aucune source n'en documentant.
- **Résultat attendu** : celui des hypothèses 1 à 6 ; 7 ⇒ 200.
- **Si différent** : corriger `State/MemberSearch.cs`, `FakeDiscordState.Members.cs`,
  `MemberSearchValidators.cs`, `MemberWire.cs`, `rest.md`, `errors.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-030 — Timeout du bot par lui-même (`test-manuel`, complète UR-019)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04D, amendement 04D § 3 ; implémentation M1-06
- **Concerne** : `rest.md` `PATCH /guilds/{guild_id}/members/{user_id}` ; `errors.md` `50013` ; test `ModifyGuildUserAsync_TimeoutOfTheOwnerTheBotItselfOrAnAdministrator_Returns50013`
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
  3. `app_permissions` en DM avec le bot = `"442368"` (les quatre bits de la note *** des docs,
     l. 49 ; valeur du code `BotDmPermissions` et de l'exemple du tutoriel « user-installable
     app » ; l'ancienne mention `"360448"` était une erreur de calcul, relevée par la revue de
     M2-13 le 2026-12-22) ; reste à voir si Discord en envoie davantage.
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
  3 ⇒ `"442368"` ; 4 ⇒ seul le DM proposé, résolu sans `recipients`.
- **Si différent** : 1 ⇒ écrire `null` dans `InteractionChannelPayload` ; 2 ⇒ omettre `options` ;
  3 ⇒ changer `BotDmPermissions` (`State/FakeDiscordState.Permissions.cs`) ; 4 ⇒ ajuster
  `ResolveOptionsUnderLock` ; puis retirer « à confirmer (UR-033) » des notes.
- **Réponse** : _(à remplir)_

### UR-039 — Protocole de session Gateway (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-ADR-09, ADR 0009 § 2 et § 3 ; hypothèses : `docs/technical/gateway.md` (« Hypothèses et observations »)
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
- **Réponse** (partielle) : Observé le 2026-12-06 (sonde, outil `b2481df`, plan `5c66d214`,
  15 `IDENTIFY`, voie brute) :
  1. Jeton faux + shard `[5, 2]` + intents `1 << 30` ⇒ **4010** ; bon jeton ⇒ 4010 ; shard valide
     ⇒ **4013** (pas 4014) : le **shard est contrôlé avant le jeton et avant les intents** ;
     4004 jamais vu (masqué par le shard), ordre jeton/intents inconnu.
  2. Sans `intents` ⇒ 4013 (conforme).
  3. `RESUME` avec jeton faux ⇒ op 9 `d: false`, connexion ouverte (conforme).
  4. `RESUME` sur B d'une session liée à A ⇒ **`RESUMED` sur B** (`s` = 3) : la session est
     transférée ; A n'est pas fermée, ne reçoit plus de dispatch (elle reçoit environ 38 s plus tard
     un op 9 `d: false` non sollicité, cause non établie, à ne pas modéliser).
  5. Double `IDENTIFY` ⇒ 4005 (conforme), mais le `RESUME` qui suit ⇒ **op 9 `d: false`** : la
     session n'est **pas** reprenable après 4005.
  6. op 1 ⇒ op 11 ; op 3 ⇒ 4003 ; op 31 ⇒ 4003 (conforme ; op 4, 8, 43 non testés).
  7. `seq` = dernier `s` + 1000 ⇒ **`RESUMED`** (`s` = 3) : `seq` non contrôlé, pas de 4007.
  8. `RESUME` valide ⇒ `GUILD_CREATE` `s` = 2 rejoué puis `RESUMED` `s` = 3 (conforme).
  9. `RESUME` inconnu ⇒ op 9 `false`, puis `IDENTIFY` ⇒ `READY` (conforme).
  10. `RESUME` de sa propre session sur la même connexion ⇒ **rejeu puis `RESUMED`**, pas de 4005.
  11. `{"d":null}` et `{"op":"x"}` ⇒ 4002 (conforme).
  12. `"token": 1` ⇒ **op 9 `d: false`**, connexion ouverte (pas de close) ; `"shard": "0"` ⇒
      **4010** (pas 4001).
  13. `?v=9` ⇒ `HELLO` puis `READY` avec `v` = 9 (Discord accepte la v9).
  Restent ouverts (MP-UR039B) : 4004 seul, ordre jeton/intents, op 9 pour un jeton non chaîne vs
  jeton faux, étendue du 4010 sur un `shard` mal formé, op 9 tardif sur A. Décision associée :
  UR-073 (v9). Suites : M3-01C (amendement ADR 0009), PAR-GW-06, MP-UR039B.
  Observé le 2026-12-27 (sonde, plan `0c08a8f6`, 17 `IDENTIFY`, voie brute) :
  - jeton faux seul ⇒ **4004** ; jeton faux + intents `1 << 30`, shard valide ⇒ **4004** (le jeton
    avant les intents) ; `token` `"x"` ⇒ 4004 ; `shard` `[0]`, `["0",1]`, `[0,"1"]` ⇒ 4010 ;
  - connexion dépossédée : op 9 `d: false` non sollicité après environ 37 s (à la seconde
    dépossession, deux op 9, après 6 s et 15 s ; cause inconnue, à ne pas modéliser) ; op 3 puis
    heartbeat ⇒ **op 11, pas de 4003** ;
  - une connexion liée qui reprend la session d'une autre ⇒ **`RESUMED`, pas de 4005** ;
  - `seq` = 1.5 ⇒ **accepté** (rejeu puis `RESUMED`) ; `seq` = -1 ⇒ **op 9 `d: false`** ;
  - `intents: "1"` ⇒ **`READY`** puis `GUILD_CREATE` ; `d` d'`IDENTIFY` = 1 ⇒ **op 9 `d: false`**.

  L'étape 4.j (jeton faux sur une connexion liée) n'est pas probante : 4.i avait déjà déplacé la
  session. Restent : ce cas, `seq` absent, l'ordre 4013/4014/4011, la forme du refus 4012, le sort de
  la session abandonnée par un `RESUME`, op 4, 8, 31 et 43 sur une connexion dépossédée
  (MP-UR039C). Suites : PAR-GW-08, livrée. Extrapolations qu'elle retient, à revoir si tu le
  souhaites : la session abandonnée reste reprenable ; un `RESUME` refusé sur une connexion liée ⇒
  op 9 `d: false`, sans close ; op 4, 8, 31 et 43 acceptés sans effet sur une connexion dépossédée
  (liste complète : `docs/technical/gateway.md`).

### UR-041 — Réponse initiale d'une interaction : codes, limites, `with_response` (`test-manuel`, complète UR-005)

- **Statut** : Ouvert
- **Origine** : M2-02 ; PAR-ERR-01
- **Concerne** : `rest.md` `POST /interactions/{interaction_id}/{interaction_token}/callback` ; `interactions.md` `callback:1`, `5`, `6`, `7`, `8`, `9`, `callback:with_response`, `rule:3s-deadline`, `rule:single-ack`, `rule:modal-origin`, `rule:callback-type` ; `errors.md` `10062`, `40060`, `50035`, `10003` ; tests `Rest/Interactions/InteractionCallbackRouteTests`, `Interactions/InteractionCallbackTests`, `Conformance/Rest/InteractionCallbackConformanceTests`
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

### UR-077 — Réactions avec un emoji personnalisé (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-04A ; [ADR 0017](adr/0017-custom-emojis-and-stickers.md) § 4 ; complète UR-014, UR-070, UR-072
- **Concerne** : `PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me`, `GET …/reactions/{emoji_name}`, les `DELETE` de réaction, `10014`, `30010` ; `MESSAGE_REACTION_ADD`, `MESSAGE_REACTION_REMOVE`, `MESSAGE_REACTION_REMOVE_EMOJI` (`gateway.md`) ; tableau « Hypothèses » de [`state.md`](technical/state.md) (« Emojis et stickers ») ; tests `Rest/Reactions/`, `State/ReactionStateTests`, `ReactionDispatchTests.Reactions_CustomEmoji_RawShapeHasAnimatedOnlyForAnAnimatedEmoji` (M4-REST-04A)
- **Hypothèse / décision** : le nom de `name:id` est ignoré, la réaction porte le nom réel ; un emoji d'une guilde sans le bot ou `available: false` ⇒ 400 `10014`, un emoji de l'application est accepté ; on rejoint une réaction existante même si l'emoji a été supprimé ; renommer l'emoji ne réécrit pas les réactions posées ; `animated` n'est écrit que s'il est vrai ; `GET`/`DELETE` d'un `name:id` inconnu ⇒ `[]`/204 ; à l'ajout, `10014` avant `30010`. Côté Gateway, les events de réaction rendent le nom et l'`animated` gardés par la réaction, sauf pour un emoji supprimé : `name` vaut alors `null` dans `MESSAGE_REACTION_ADD` et `_REMOVE`, selon `emoji.mdx` (« may be »), et le nom est gardé dans `_REMOVE_EMOJI` (M3-03E ; test `ReactionDispatchTests.Reactions_DeletedEmoji_…`).
- **Procédure** : dans G1, créer un emoji `$E` et un emoji d'application `$AE`. (1) `PUT …/reactions/x:$E/@me` puis `GET` du message ; (2) `PUT` avec `$AE` ; (3) `PUT` avec un emoji de G2 (guilde sans le bot) ; (4) un humain réagit avec `$E`, supprimer `$E`, puis `PUT …/$E/@me` ; (5) renommer un emoji déjà utilisé puis `GET` du message ; (6) `GET`/`DELETE` d'un `name:id` inconnu ; (7) message à 20 emojis distincts, puis `PUT` d'un emoji inconnu ; (8) bot connecté avec `GUILD_MESSAGE_REACTIONS` : relever `emoji` dans les trois events pour un emoji animé, un emoji non animé et l'emoji supprimé de (4), dont on retire ensuite la réaction.
- **Résultat attendu** : 204 et nom réel ; 204 ; 400 `10014` ; 204 ; ancien nom ; `[]`/204 ; 400 `10014` (pas `30010`) ; (8) `animated: true` pour l'animé, champ absent pour le non animé, `name` de l'emoji supprimé : `null` dans `MESSAGE_REACTION_ADD` et `_REMOVE`, nom gardé dans `_REMOVE_EMOJI` (fake depuis M3-03E, selon `emoji.mdx`) ; relever aussi `animated` d'un emoji animé supprimé.
- **Si différent** : ajuster la règle des réactions (`FakeDiscordState.Reactions.cs`), les tests et les notes de `rest.md`/`errors.md`.
- **Réponse** : _(à remplir)_

### UR-078 — Emojis de guilde par REST (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-04A ; [ADR 0017](adr/0017-custom-emojis-and-stickers.md) § 1, § 2
- **Concerne** : les cinq routes `/guilds/{guild_id}/emojis…`, `30008`, `30018`, `10011`, `50035` ; tableau « Hypothèses » de [`state.md`](technical/state.md) ; tests `ListGuildEmojisTests` (liste, M4-REST-04A), les autres à venir (M4-REST-04)
- **Hypothèse / décision** : liste par ordre de création, doublons de nom permis ; nom de 2 à 32 caractères parmi `A-Z a-z 0-9 _` (jeu de caractères non documenté) ; rôle inconnu dans `roles` ⇒ 404 `10011` ; image > 256 Kio ⇒ 400 `50035` `image` `BINARY_TYPE_MAX_SIZE` ; seul le GIF est reconnu animé ; `30008`/`30018` en 400 avec « (50) » ; emoji d'une autre guilde ⇒ 404 `10014` ; `user` toujours rendu sur ces routes.
- **Procédure** : `POST` deux fois le même nom ; `POST` d'un nom avec `-` ou une lettre accentuée ; `POST` avec `roles: ["1"]` ; `POST` d'une image de 300 Kio ; `POST` d'un WebP animé ; `GET /guilds/$G1/emojis/<id d'un emoji de G2>` ; si possible, un 51ᵉ emoji statique.
- **Résultat attendu** : comme l'hypothèse.
- **Si différent** : ajuster la validation (`rest-validation.md`), l'état et les tests.
- **Réponse** (partielle) : Observé le 2026-12-27 (sonde, plan `dcca548d`) : deux `POST` du même nom
  ⇒ 201 et 201, listés dans l'ordre de création (conforme). Nom avec `-` ou `é` ⇒ 400 `50035`
  `name` `STRING_TYPE_REGEX` « String value did not match validation regex. ». `roles: ["1"]` ⇒
  **201**, rôle inconnu ignoré (`roles: []`). WebP animé ⇒ 201 **`animated: true`**. `user`
  **absent** des réponses de `POST` et de `PATCH`, présent au `GET` unitaire et à la liste (le bot).
  Emoji inexistant ou supprimé (`GET`, `DELETE`) ⇒ 404 `10014` ; `DELETE` ⇒ 204. Petit PNG complété
  par des zéros jusqu'à 300 Kio ⇒ 201 (non probant pour la limite de taille). Restent : la limite de
  256 Kio (MP-UR078B), l'emoji d'une autre guilde (`Guilds:G5`), `30008`/`30018`. Suites : M4-REST-04.

### UR-079 — Emojis d'application (`test-manuel`)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : M4-ADR-04A ; [ADR 0017](adr/0017-custom-emojis-and-stickers.md) § 1, § 2
- **Concerne** : les cinq routes `/applications/{application_id}/emojis…`, `30008`, `50001`, `50035` ; tableau « Hypothèses » de [`state.md`](technical/state.md) ; tests `EmojiStateTests`, `SeedEmojiTests` (état et seed, M4-REST-04A), routes à venir (M4-REST-04)
- **Hypothèse / décision** : nom déjà pris (comparaison sensible à la casse) ⇒ 400 `50035` `name` `APPLICATION_EMOJI_NAME_ALREADY_TAKEN` ; 2001ᵉ ⇒ 400 `30008` ; `user` = le bot ; `application_id` d'une autre application ⇒ 403 `50001`.
- **Procédure** : `POST` deux fois le même nom, puis le même nom avec une autre casse ; `GET` de la liste ; `GET /applications/<autre>/emojis`.
- **Résultat attendu** : comme l'hypothèse.
- **Si différent** : ajuster l'état, la validation et les tests.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `367ecd80`) : même nom deux fois ⇒ 400 `50035`
  `name` `APPLICATION_EMOJI_NAME_ALREADY_TAKEN` « An emoji named {nom} already exists for this
  application. Applications can not have duplicate emoji names. », de même au `PATCH` vers un nom
  pris ; autre casse ⇒ 201. Liste ⇒ `{"items":[…]}` avec `user` = le bot ; `user` présent au `GET`
  unitaire, **absent** de la réponse du `POST`. `GET /applications/1/emojis` ⇒ **404 `10002`**
  « Unknown Application » ; application d'un autre bot ⇒ **403 `20012`** « You are not authorized to
  perform this action on this application ». `DELETE` ⇒ 204, puis `GET` et `DELETE` ⇒ 404 `10014`.
  `30008` au 2001ᵉ non testé, reste une hypothèse. Suites : M4-REST-04. Facultatif (ajout MP-ALIGN-06) :
  `run UR-079 --steps 1,4` relève si `user` figure dans la réponse d'un renommage accepté (étape 4.a2 ; le fake l'omet).

### UR-080 — Stickers de guilde (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-04A ; [ADR 0017](adr/0017-custom-emojis-and-stickers.md) § 1, § 2
- **Concerne** : les cinq routes `/guilds/{guild_id}/stickers…`, `GET /stickers/{sticker_id}`, `30039`, `50046` ; tableau « Hypothèses » de [`state.md`](technical/state.md) ; tests à venir (M4-REST-04)
- **Hypothèse / décision** : description vide rendue `""` ; format déduit du fichier (PNG contre APNG ; NetCord envoie `image/png` pour les deux) ; Lottie sans `VERIFIED`/`PARTNERED` ⇒ 400 `50046` ; 6ᵉ sticker sans boost ⇒ 400 `30039` « Maximum number of stickers reached (5) » ; `GET /stickers/{id}` d'un sticker de G2 (sans le bot) ⇒ 200.
- **Procédure** : `POST` d'un PNG, d'un APNG, d'un GIF et d'un Lottie, description vide ; six créations ; `GET /stickers/<sticker de G2>`. (ajout M4-REST-04) `user` présent ou non dans la réponse du `POST` puis du `PATCH` ; `POST` d'un fichier de plus de 512 Kio, puis d'un JPEG (codes) ; `GET /sticker-packs/1` (statut du `10061`, 404 par hypothèse).
- **Résultat attendu** : comme l'hypothèse.
- **Si différent** : ajuster l'état, la validation et les tests.
- **Réponse** (partielle) : Observé le 2026-12-27 (sonde, lectures seules, plan `be15e8e3`) : liste
  d'une guilde sans sticker ⇒ 200 `[]` ; sticker inexistant, par `GET /stickers/{id}` comme par
  `GET /guilds/$G1/stickers/{id}` ⇒ 404 `10060` « Unknown sticker » (« s » minuscule). Les créations,
  les limites et le sticker d'une guilde sans le bot restent à observer : `probe run UR-080` (plan
  `2ddc781d` après MP-ALIGN-06, qui ajoute 4.h, 4.i et 7). Avant : un sticker au plus dans `$G1`, permissions Create Expressions et
  Manage Expressions pour le bot ; `Stickers:G2Sticker` (sticker d'une guilde sans le bot) pour l'étape 6.

### UR-081 — Events Gateway des emojis et stickers (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-04A ; [ADR 0017](adr/0017-custom-emojis-and-stickers.md) § 3
- **Concerne** : `GUILD_EMOJIS_UPDATE`, `GUILD_STICKERS_UPDATE` (`gateway.md`), objet guilde (`GET /guilds/{guild_id}`, preview, `GUILD_CREATE`) ; tableau « Hypothèses » de [`state.md`](technical/state.md) ; tests `EmojiGuildObjectTests`, `GuildCreateTests`, `GuildDispatchTests` (objet guilde, M4-REST-04A), `ExpressionDispatchTests` (events, M3-03E)
- **Hypothèse / décision** : un event par création, modification ou suppression, avec la liste complète ; pas de `user` dans les emojis des events ni dans les `emojis`/`stickers` imbriqués de l'objet guilde ; supprimer un rôle cité par un emoji le retire sans `GUILD_EMOJIS_UPDATE`.
- **Procédure** : bot connecté avec `GUILD_EXPRESSIONS`, dérouler UR-078 et UR-080, puis supprimer un rôle cité par un emoji ; `GET /guilds/$G1` pour l'objet imbriqué.
- **Résultat attendu** : comme l'hypothèse.
- **Si différent** : ajuster les faits, la traduction en dispatchs et les DTO.
- **Réponse** : _(à remplir)_

### UR-083 — `large_threshold` hors de 50–250 dans `IDENTIFY` (`test-manuel`)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : M3-02 ; [ADR 0009](adr/0009-gateway-fake.md) § 5 ; [`gateway.md`](technical/gateway.md) « Hypothèses et observations »
- **Concerne** : `op 2`, `GUILD_CREATE` (`large`) de `docs/parity/gateway.md` ; `GuildCreateTests.Identify_LargeThresholdOutOfRange_IsClampedTo50To250`
- **Hypothèse / décision** : le fake lit `large_threshold` dans `IDENTIFY` (50 par défaut) et ramène une valeur hors de 50–250 dans cet intervalle, sans fermer la connexion ; `large` = `member_count > large_threshold`. Les docs donnent l'intervalle, pas le sort d'une valeur hors bornes.
- **Procédure** : connexion brute, `IDENTIFY` avec `large_threshold: 1`, puis une autre avec `300` ; journaliser le close éventuel et `large` du `GUILD_CREATE` d'une guilde de quelques membres.
- **Résultat attendu** : session acceptée, `large` conforme à une valeur ramenée (50 ou 250).
- **Si différent** : refus (4001/4002 ?) ou valeur ignorée ⇒ aligner `FakeGatewayServer.Identify`, le test et la note `op 2`.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `0c08a8f6`) : `large_threshold` 1 puis 300 ⇒ `READY`, aucun close ; `large: false` sur une guilde de 16 membres, donc la valeur 1 n'est pas appliquée telle quelle. Conforme au fake (« ramené à 50 » et « ignoré, donc 50 » ne se distinguent pas). Suites : notes, PAR-GW-08.

### UR-084 — `members` et `channels` du `GUILD_CREATE` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-02 ; complète UR-002
- **Concerne** : `GUILD_CREATE` de `docs/parity/gateway.md` ; `GuildCreateTests`
- **Hypothèse / décision** : (1) avec `GUILD_PRESENCES`, `members` contient tous les membres d'une guilde de `large_threshold` membres ou moins, et au-delà le bot et les membres en ligne, avec rôle, pseudo ou en vocal (`gateway-events.mdx`, non observé ; depuis M3-07C, le fake compte aussi les présences posées par `Seed.SetPresence`) ; (2) les salons de `GUILD_CREATE.channels` portent `guild_id` (le fake réutilise les DTO REST ; d'après des bibliothèques tierces, Discord ne l'émet pas, NetCord le réinjecte) ; (3) le propriétaire n'apparaît dans `members` qu'avec `GUILD_PRESENCES` (le texte de l'amendement 04D § 4 de l'ADR 0004 le comptait toujours ; l'observé UR-002 prime).
- **Procédure** : relire le journal de sonde UR-002 du 2026-12-06 pour `channels[].guild_id` ; bot avec `GUILD_PRESENCES` activé, `GUILD_CREATE` d'une guilde de moins de 50 membres puis d'une de plus de 50.
- **Résultat attendu** : (1) tous les membres / sous-ensemble ; (2) `guild_id` absent ; (3) cohérent avec (1).
- **Si différent** : ajuster `GuildDispatches`/`GatewayDispatch.Shape`, les tests et la ligne `GUILD_CREATE` ; si `guild_id` est absent chez Discord, l'ôter des salons du `GUILD_CREATE`.
- **Réponse** : _(à remplir)_

### UR-085 — Valeurs des options d'une autocomplétion (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-04 ; [ADR 0007](adr/0007-interaction-model.md)
- **Concerne** : `option:focused`, `interaction:4` (`docs/parity/interactions.md`) ; `AutocompleteTests.Materialize_Autocomplete_…`, `…ValidNumberInput…`
- **Hypothèse / décision** : la valeur tapée de l'option `focused` est envoyée en **chaîne JSON** quel que soit son type (`"12"` pour un `INTEGER`), placée après les options déjà remplies ; les docs ne montrent qu'un exemple de chaîne. Forme des options numériques **non** `focused` d'une autocomplétion : nombre JSON (comme une commande exécutée), non observé.
- **Procédure** : enregistrer une commande avec une option `INTEGER` en `autocomplete: true` et une option `NUMBER` ordinaire ; remplir la seconde (`2.5`), taper `12` dans la première ; journaliser le `data.options` brut reçu (`INTERACTION_CREATE`) ; refaire en tapant d'abord la première.
- **Résultat attendu** : `{"value":"12","focused":true}` (chaîne) ; `2.5` en nombre ; options dans l'ordre de saisie.
- **Si différent** : aligner `AutocompleteRequest` et `InteractionWire`, les tests, la ligne `option:focused`.
- **Réponse** : _(à remplir)_

### UR-086 — Commande de message sur un message éphémère (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-04
- **Concerne** : `interaction:2/message` ; `MessageCommandTests.ExecuteAsync_EphemeralMessage_ThrowsInvalidOperationException`
- **Hypothèse / décision** : le menu Apps n'est pas proposé sur un message éphémère : le fake refuse localement (`InvalidOperationException`) une commande de message qui vise un éphémère.
- **Procédure** : faire répondre au bot un message éphémère, clic droit (ou appui long) sur ce message → Apps : la commande de message apparaît-elle ? Si oui, l'exécuter et journaliser `data.resolved.messages`.
- **Résultat attendu** : pas de menu Apps.
- **Si différent** : accepter la cible éphémère et la projeter dans `resolved.messages` (forme observée).
- **Réponse** : _(à remplir)_

### UR-088 — Invitations : bornes, réutilisation, codes et events (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-088`, MP-RUN-20)
- **Origine** : M4-REST-03 (`feat/M4-REST-03`, `7fd87a2`), M3-03F (`feat/M3-03F`, `dabef4d`)
- **Concerne** : `GET/POST /channels/{channel_id}/invites`, `GET /guilds/{guild_id}/invites`, `GET/DELETE /invites/{code}` (`rest.md`), `10006`, `10013`, `50001`, `50003`, `50024`, `50035`, `50109` (`errors.md`), `INVITE_CREATE`/`INVITE_DELETE`/`CHANNEL_DELETE` (`gateway.md`) ; tests `tests/Enx.NetCord.Testing.Tests/Rest/Invites/*`, `Gateway/InviteDispatchTests`, `InvitesConformanceTests` ; tableau « Hypothèses » de [`state.md`](technical/state.md) (invitations)
- **Hypothèse / décision** : `max_age` borné à 5184000 (spec) et non 604800 (`channel.mdx`) ; `POST` sans corps ⇒ 200 avec les défauts (`max_age` 86400) ; `unique` faux ⇒ réutilisation d'une invitation du même salon, même inviteur et mêmes réglages ; `GET /invites/{code}` sans métadonnées (`uses`, `max_uses`, `max_age`, `temporary`, `created_at`), listes avec ; catégorie ⇒ 400 `50024`, DM ⇒ 403 `50003`, `target_type` sur un salon texte ⇒ 400 `50024`, `target_type: 1` sans `target_user_id` ⇒ `BASE_TYPE_REQUIRED`, `target_user_id` inconnu ⇒ 404 `10013` ; `DELETE /invites/{code}` d'une guilde quittée ⇒ 403 `50001` ; invitation expirée ⇒ 404 `10006`, sans `INVITE_DELETE` ; suppression du salon ⇒ un `INVITE_DELETE` par invitation vivante, en ordre de création, avant `CHANNEL_DELETE` ; invitation réutilisée ⇒ aucun `INVITE_CREATE` (M3-03F) ; `approximate_presence_count` = présences posées par le seed, sans le bot (M3-07C, UR-151).
- **Procédure** : bot de test dans `$G1` avec un salon texte `$CH1`, un salon vocal et une catégorie, connecté à la Gateway avec les intents `GUILDS` et `GUILD_INVITES`.
  1. `POST /channels/$CH1/invites` avec `max_age` 604801, puis 5184000, puis 5184001.
  2. `POST /channels/$CH1/invites` sans corps ; noter le statut et `max_age`.
  3. Deux `POST {}` successifs : même `code` ? Idem avec `{"max_uses":3}` deux fois, puis avec `{"unique":true}`. Noter les `INVITE_CREATE` reçus à chaque `POST`, et si leur payload contient `type`.
  4. `GET /invites/<code>` et `GET /invites/<code>?with_counts=true` : champs de métadonnées présents ? `approximate_presence_count` ? Corps de `DELETE /invites/<code>`.
  5. `POST` sur la catégorie ; `POST` et `GET` sur un DM ; `{"target_type":1}` sans `target_user_id` ; `{"target_type":1,"target_user_id":"1"}` ; `target_type` sur `$CH1`.
  6. `DELETE /invites/<code d'une invitation de $G2>` (guilde quittée par le bot).
  7. Invitation `max_age` 60 : `GET` après 61 s, puis attendre quelques minutes et lire la liste des invitations avant de conclure qu'aucun event n'arrive ; supprimer un salon qui porte deux invitations : `INVITE_DELETE` reçus ? Ordre entre eux et par rapport à `CHANNEL_DELETE` ?
  8. (ajout PAR-REST-01A) Supprimer un salon qui porte une invitation **et** que la guilde désigne (`system_channel_id`) ; idem avec un salon vocal AFK occupé par un membre (UR-144). Attendu : `INVITE_DELETE`, `GUILD_UPDATE`, `CHANNEL_DELETE`, puis `VOICE_STATE_UPDATE` (`GUILD_UPDATE` avant `CHANNEL_DELETE` est observé, UR-016 ; la place des deux autres est une hypothèse ; test `State/ChannelRemovalStateTests`).
- **Résultat attendu** : comme l'hypothèse (1 : 200, 200, 400 `50035`).
- **Si différent** : aligner `InviteValidators`, `FakeDiscordState.Invites.cs` (dont `DeleteInvitesOfChannelUnderLock`), `InviteDispatches`, les tests et les notes de parité (citer UR-088).
- **Réponse** : _(à remplir)_

### UR-089 — Le bot reçoit-il ses propres `TYPING_START` et réactions ? (`test-manuel`)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : M3-03A (`feat/M3-03A`, `2a12032`)
- **Concerne** : `TYPING_START`, `MESSAGE_REACTION_ADD`, `MESSAGE_REACTION_REMOVE` (`gateway.md`) ; `tests/Enx.NetCord.Testing.Tests/Gateway/ReactionDispatchTests`, `MessageDispatchTests` (typing)
- **Hypothèse / décision** : oui, comme pour ses propres messages : le fake dispatche au bot les faits qu'il a lui-même produits par REST (`POST /channels/{id}/typing`, `PUT …/reactions/{emoji}/@me`).
- **Procédure** : bot connecté avec `GUILD_MESSAGE_TYPING` et `GUILD_MESSAGE_REACTIONS` ; `POST /channels/$CH1/typing`, puis `PUT /channels/$CH1/messages/<id>/reactions/%F0%9F%91%8D/@me`, puis `DELETE` de la même réaction ; noter les dispatchs reçus dans les 10 s.
- **Résultat attendu** : `TYPING_START` (avec `member`), `MESSAGE_REACTION_ADD`, `MESSAGE_REACTION_REMOVE` reçus par le bot.
- **Si différent** : ne pas dispatcher au bot ses propres gestes (filtre par auteur dans la traduction), tests et notes de `gateway.md` citant UR-089.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `bae661d5`, et UR-017 4.0) : oui. Le bot reçoit son `TYPING_START` (avec `member`), son `MESSAGE_REACTION_ADD` (avec `member` et `message_author_id`) et son `MESSAGE_REACTION_REMOVE` (conforme). Hors question : le `MESSAGE_REACTION_ADD` d'une réaction normale **n'a pas de `burst_colors`**, alors que le fake écrit `[]` ; avec Discord, `BurstColors` de NetCord vaut donc `null`. Suites : PAR-GW-09.

### UR-091 — Composants : `id` attribués, champs renvoyés, callbacks 4 et 7 (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-05 (`feat/M2-05`)
- **Concerne** : `component:1`, `component:2`, `callback:4`, `callback:7`, `50006`, `10008` ; tests `Button_IdsChosenByTheBot_AreKeptAndOthersSkipThem`, `SendRequest_PatchWithNullComponents_ClearsThemAndAnAbsentFieldKeepsThem`, `Message_FromAButton_CreatesANewMessageOfTypeDefault`, `ComponentCallbackTests`
- **Hypothèse / décision** : (1) Discord attribue un `id` à chaque composant sans `id`, dans l'ordre du document (parent avant enfants), en sautant les `id` déjà pris ; un menu sans `min_values`/`max_values` reçoit 1 ; un champ inconnu (`ComponentType` envoyé par NetCord) n'est pas renvoyé. (2) Une réponse 4 à un composant crée un message de type 0 (`DEFAULT`). (3) `UPDATE_MESSAGE` (7) qui viderait le message ⇒ 400 `50006` ; `attachments: [{id: <inconnu>}]` ⇒ 400 `50035` `ATTACHMENT_NOT_FOUND` (`data.attachments.N` au callback 7, `attachments.N` sur les éditions par jeton) : observé pour `PATCH /channels/{c}/messages/{m}` (UR-011, 4.d), étendu par hypothèse aux deux autres voies (PAR-ERR-04A, 2026-12-22 ; auparavant ignoré) ; 7 en réponse à un modal ouvert par une commande ⇒ 404 `10008`. (4) `PATCH /channels/{c}/messages/{m}` avec `components: null` ou `[]` vide les composants (analogie avec `embeds`), champ absent ⇒ inchangés ; un clic sur un `custom_id` absent du message est refusé localement par le fake (le client Discord ne peut pas le produire).
- **Procédure** : bot de test dans `$G1` ; (1) envoyer un message avec une rangée de deux boutons sans `id`, dont l'un a `id: 1`, et un string select sans bornes ; relire le message (`GET`) : `id` de la rangée et du second bouton, `min_values`/`max_values` ; (2) cliquer un bouton, répondre par callback 4, relire le type du message ; (3) sur un message texte + bouton : callback 7 `{"content":"","components":[]}`, puis `{"attachments":[{"id":"1"}]}`, et le même corps sur `PATCH /channels/$CH1/messages/<id>` et sur `PATCH /webhooks/$APP/<token>/messages/@original` ; ouvrir un modal depuis une commande slash, le soumettre, répondre 7. (4) message avec un bouton, `PATCH {"components": null}`, relire ; idem `[]`.
- **Résultat attendu** : (1) rangée `id` 2, second bouton `id` 3, menus `1`/`1`, pas de `ComponentType` ; (2) type 0 ; (3) 400 `50006`, puis 400 `50035` `ATTACHMENT_NOT_FOUND` sur les trois voies, puis 404 `10008`. (4) 200, `components: []`.
- **Si différent** : ajuster `MessageComponents.Normalize`, `InteractionCallbackValidators`, les tests et les notes (citer UR-091).
- **Réponse** : _(à remplir)_

### UR-092 — `GUILD_UPDATE` porte-t-il `guild_id` ? (`test-manuel`)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : M3-03B (`feat/M3-03B`, `7ba75c4`)
- **Concerne** : `GUILD_UPDATE` (`gateway.md`) ; `GuildDispatchTests.ModifyGuild_RawShape_IsTheGuildObjectOfTheRestRoute`
- **Hypothèse / décision** : le fake ajoute `guild_id` (égal à `id`) à l'objet guilde de `GUILD_UPDATE` : les docs ne le listent pas, mais NetCord le lit pour retrouver la guilde et, sans lui, avale l'erreur (handler jamais appelé, cache inchangé).
- **Procédure** : bot connecté avec `GUILDS` ; `PATCH /guilds/$G1` `{"description":"x"}` ; relever le `d` brut du `GUILD_UPDATE`.
- **Résultat attendu** : `guild_id` présent et égal à `id`.
- **Si différent** : retirer le champ du fake, signaler à NetCord que `GUILD_UPDATE` est perdu (tâche `PAR-SEAM-*`), tests et note citant UR-092.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `5acd2f38`) : le `d` brut de `GUILD_UPDATE` porte `guild_id`, égal à `id` (conforme). La description de `$G1` a été rendue. Suites : notes, PAR-GW-09.

### UR-095 — `IDENTIFY` : `token` absent ou `null` traité comme un `token` non chaîne (`décision`, `test-manuel`)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : M3-01C ; amendement 09C de l'ADR 0009, point 4 ; livré par PAR-GW-06, `docs/technical/gateway.md`, « Hypothèses et observations »
- **Concerne** : `gateway.md` `op 2`, `op 9`, `4001`, `4004` ; `FakeGatewayServer.Identify` ; tests de PAR-GW-06
- **Hypothèse / décision** : la sonde n'a essayé qu'un `token` nombre (UR-039, point 12 : op 9 `d: false`, connexion ouverte). Le fake étend cette réponse à tout `token` qui n'est pas une chaîne, absent ou `null` compris, à la place du 4001 actuel. Alternative : garder 4001 pour un `token` absent ou `null` jusqu'à observation.
- **Procédure** : sonde `UR-039`, étapes 12.g (`IDENTIFY` sans `token`) et 12.h (`"token": null`), sur des connexions isolées.
- **Résultat attendu** : op 9 `d: false`, connexion ouverte, dans les deux cas.
- **Si différent** : 4001 (ou le code observé) pour ces cas, tests et note de `gateway.md` citant UR-095.
- **Réponse** (partielle) : décision validée par l'utilisateur le 2026-12-18 : op 9 `d: false` pour un `token` absent ou `null`, dès PAR-GW-06. Observé le 2026-12-27 (sonde, plan `0c08a8f6`) : `IDENTIFY` sans `token`, puis avec `"token": null` ⇒ op 9 `d: false`, connexion ouverte (heartbeat suivant ⇒ op 11) : conforme. Suites : notes, PAR-GW-08.

### UR-098 — Codes de champ des refus de structure des composants (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-05B (`86d0de9`, `414c3bf`, merge `5344b3a`)
- **Concerne** : `component:validation`, `component:1`, `component:2`, `component:3`, `component:18`, `component:28`, `callback:5`, `callback:9`, `50035` ; tests `ComponentValidationTests`, `MessageComponentValidationTests`, `InteractionComponentValidationTests`, `ModalComponentTypesTests` (PAR-INT-03) ; `docs/technical/rest-validation.md` « Composants des messages » (tableau des hypothèses)
- **Hypothèse / décision** : les bornes viennent de la spec épinglée et de `components/reference.mdx`, mais aucune source (docs, spec, fauxcord) ne donne les **codes de champ** des refus de structure. Le fake rend 400 `50035` avec : `BASE_TYPE_MAX_LENGTH` « Must be 5 or fewer in length. » (plus de 5 rangées) et « Must be 40 or fewer in length. » (plus de 40 composants V2) ; `UNION_TYPE_CHOICES` (type non permis à ce niveau) ; `COMPONENT_LAYOUT_WIDTH_EXCEEDED` (sur le premier enfant qui dépasse la rangée) ; `COMPONENT_CUSTOM_ID_DUPLICATED` (sur le second `custom_id`) ; `BUTTON_COMPONENT_FIELD_NOT_ALLOWED` (champ interdit selon le style) ; `BUTTON_COMPONENT_INVALID_URL` (schéma refusé) ; `SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES`. Les composants d'un callback 5 sont jugés bien qu'ignorés ensuite. Depuis M2-05D, une édition sans `flags` (`PATCH` de message, callback 7, `@original`/followup par jeton) est jugée par l'état avec le drapeau `IS_COMPONENTS_V2` stocké, avec les **mêmes codes** que la phase 1 (hypothèse) : message classique ⇒ `BASE_TYPE_MAX_LENGTH` au-delà de 5 rangées, `UNION_TYPE_CHOICES` « (1,) » pour un type de premier niveau non permis ; message V2 ⇒ 40 composants, liste V2. Le drapeau se pose par une édition et ne se retire pas (`flags: 0` ignoré, documenté mais réponse exacte non observée).
- **Procédure** : avec le bot de test, `POST /channels/{id}/messages` sur un salon texte pour chacun des corps : 6 rangées héritées ; deux boutons au même `custom_id` ; un bouton et un menu dans la même rangée ; un bouton lien (style 5) avec `custom_id` ; un bouton premium (style 6) avec `label` ; une URL `ftp://…` ; un menu `min_values` 3 / `max_values` 2 ; `flags` 32768 avec un bouton au premier niveau ; `flags` 32768 avec 41 composants au total ; un texte (type 10) au premier niveau sans `flags` ; puis, en `PATCH` sans `flags` d'un message hérité, le corps à 6 rangées et `[{"type":10,"content":"x"}]` (M2-05D) ; poser `flags: 32768` par `PATCH` sur un message hérité vidé, puis envoyer `flags: 0` et relire `flags`. Enfin, callback 5 dont `data.components` contient un bouton sans `custom_id` (déclencheur : une commande slash). (ajout PAR-INT-03) Callback 9, une commande slash par essai : un bouton (type 2) dans un `Label` ; un champ texte (type 4) au premier niveau ; un composant sans `type`. Ne pas essayer le Color Picker (28), que Discord accepte. Attendu : `50035` au `type` (`data.components.0.component.type` ou `data.components.0.type`), `UNION_TYPE_CHOICES` pour les deux premiers. Puis `POST /channels/{id}/messages` avec une rangée dont le `type` est la chaîne `"1"` : le fake l'accepte et rend un entier (extrapolé du `type` d'un salon, UR-004). (ajout PAR-INT-06, tests `ComponentIntegerSpellingTests`) Un bouton `"id":"5","style":"2"` et un menu `"min_values":"0","max_values":"2"`, puis `GET` du message : le fake les accepte et rend des entiers, `id` 5 compris. (ajout PAR-INT-08, tests `ComponentBooleanSpellingTests`) Un bouton `"disabled":"true"` et un menu `"min_values":null,"max_values":null,"disabled":null` dont une option porte `"default":null`, puis `GET` : le fake rend `disabled` `true` pour le bouton, les bornes du menu à 1, et omet le `disabled` du menu et le `default` de l'option (si Discord rend `false` : `MessageComponents.Normalize`). (ajout PAR-INT-10) Un menu `"min_values":3` sans `max_values` : attendu 400 `50035` à `min_values`, `SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES`. (ajout PAR-INT-09, tests `ComponentNullFieldTests`) Un bouton `"label":null,"emoji":null` et un menu `"placeholder":null` dont une option porte `"description":null`, puis `GET` : attendu, ces champs sont absents, ni `""` ni `null`. Relever statut, `code` et `errors.components…` (chemin, `code`, `message`).
- **Résultat attendu** : les codes et chemins ci-dessus ; `PATCH` sans `flags` : `50035`, `components` `BASE_TYPE_MAX_LENGTH` puis `components.0.type` `UNION_TYPE_CHOICES` ; `flags: 0` sur un message V2 : 200, `flags` garde 32768 ; callback 5 ⇒ `50035`.
- **Si différent** : aligner `ComponentValidation` et ses tests sur l'observé (tests citant UR-098), `rest-validation.md`, notes des lignes ; callback 5 ⇒ composants ignorés sans contrôle si Discord répond 204.
- **Réponse** : _(à remplir)_

### UR-102 — Visibilité des commandes : `contexts` et `dm_permission` appliqués, permissions reportées (`décision`)

- **Statut** : Ouvert
- **Origine** : M2-11 (branche `feat/M2-11`, relecture APPROVE)
- **Concerne** : `interaction:2/*`, `interaction:4`, `services:application-commands` ; tests `CommandRegistryValidationTests` (contexts, `dm_permission`) ; roadmap M2-11B, M2-13
- **Hypothèse / décision** :
  - **Globale inutilisable** : une commande globale enregistrée mais inutilisable dans le salon (ses `contexts` n'admettent pas `GUILD` (0) en guilde ou `BOT_DM` (1) en DM, ou `dm_permission: false` en DM) est **refusée** avec un message explicite (`InvalidOperationException`), au lieu d'être traitée comme absente.
  - **`contexts` absent** vaut `[0, 1, 2]`. Les deux champs sont appliqués ensemble ; c'est une hypothèse, car les docs donnent `contexts` comme remplaçant de `dm_permission` sans dire comment ils se combinent.
  - **Appliqués depuis** : `default_member_permissions`, les permissions de commandes et `nsfw` (M2-11B : une commande cachée à l'invocateur lève une erreur avec la cause et le remède ; hypothèses en UR-197 et UR-198), `integration_types` (M2-13B). `USE_APPLICATION_COMMANDS` et `SEND_MESSAGES` de l'invocateur (M2-11C, UR-211). `file_types` à la soumission (PAR-INT-HTTP-03 et PAR-INT-11, UR-234).
- **Procédure** (`test-manuel`, partie hypothèse) : enregistrer en global une commande avec `dm_permission: false` et `contexts: [0, 1]`, puis l'invoquer en DM avec le bot ; relever si le client la propose et si l'interaction arrive.
- **Résultat attendu** : non proposée en DM (`dm_permission` l'emporte).
- **Réponse** (partielle) : décision validée par l'utilisateur le 2026-12-19, telle que livrée (globale inutilisable refusée, `contexts` absent = `[0, 1, 2]`, les deux champs appliqués ensemble, le reste reporté à M2-11B et M2-13). Reste l'observation ; le point se ferme avec elle.

### UR-103 — Autocomplétion : options déjà remplies jugées sur leurs choix et leurs bornes (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-11 (branche `feat/M2-11`, relecture APPROVE)
- **Concerne** : `interaction:4`, `rule:autocomplete` ; test `CommandRegistryValidationTests.ExecuteAsync_AutocompleteFilledOptionOutsideItsChoices_Throws` et ses voisins (bornes, longueurs)
- **Hypothèse / décision** : dans une requête d'autocomplétion, les options déjà remplies doivent respecter leurs `choices`, `min_value`/`max_value` et `min_length`/`max_length` ; sinon le fake lève `InvalidOperationException`, car il suppose que Discord n'envoie rien. L'option tapée (`focused`) n'est jugée que sur son type, et les options requises peuvent manquer. Source : les docs, « as long as that input passes client-side validation ».
- **Procédure** : commande `/search` avec `limit` (INTEGER, `min_value` 1, `max_value` 10) et `query` (STRING, `autocomplete: true`) ; dans le client, remplir `limit` avec 50, puis taper dans `query` ; relever si une interaction de type 4 arrive au bot. Recommencer avec une chaîne trop courte pour un `min_length`.
- **Résultat attendu** : aucune autocomplétion envoyée tant que `limit` est hors bornes.
- **Si différent** : accepter les options remplies hors bornes dans l'autocomplétion et adapter les tests.
- **Réponse** : _(à remplir)_

### UR-104 — Sondages d'un message : bornes, codes de champ, `poll` à l'édition (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-104`, MP-RUN-22)
- **Origine** : M1-REST-03D (branche `feat/M1-REST-03D`)
- **Concerne** : `POST /channels/{channel_id}/messages`, `PATCH /channels/{channel_id}/messages/{message_id}`, `50035` ; tests `PollMessageTests`
- **Hypothèse / décision** :
  - **Bornes** : le texte d'une réponse est limité à 55 caractères, comme le dit `poll.mdx` ; la spec dit 300.
  - **Champs manquants** : une question sans texte, ou une réponse sans texte ni emoji, donne `50035` `BASE_TYPE_REQUIRED` ; un texte présent mais vide (`""`) donne `BASE_TYPE_BAD_LENGTH`.
  - **Emoji vide** : `{"emoji":{}}`, sans `id` ni `name`, n'est pas un emoji : une réponse qui n'a que lui est refusée (`BASE_TYPE_REQUIRED`, hypothèse).
  - **Édition** : un `poll` envoyé à l'édition d'un message sans sondage est ignoré sans erreur, car il est absent de `MessageEditRequestPartial` ; un message à sondage ne se modifie pas (`520003`, ADR 0021).
  - **Résultats** : `answer_id` vaut 1, 2, … ; `expiry` = création + `duration` heures (24 par défaut) ; `results` = `{answer_counts: [], is_finalized: false}`.
- **Procédure** : dans `$CH1`, envoyer des sondages avec une réponse de 56 caractères, puis de 300 ; une question absente, puis `""` ; une réponse vide, puis `""` ; une réponse `{"poll_media":{"emoji":{}}}`. Puis un `PATCH` d'un message à sondage avec un autre `poll`. Relever statut, `code` et arbre `errors`, ainsi que `answer_id`, `expiry` et `results` de la réponse.
- **Résultat attendu** : 400 `50035` au-delà de 55 caractères ; `BASE_TYPE_REQUIRED` pour un texte absent ou un emoji `{}`, `BASE_TYPE_BAD_LENGTH` pour un texte `""` ; le `PATCH` d'un message à sondage rend 400 `520003` (M4-REST-06A ; voir UR-233).
- **Réponse** : _(à remplir)_

### UR-105 — Transfert d'un message (`message_reference.type` 1) : refus et forme (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-03D (branche `feat/M1-REST-03D`)
- **Concerne** : `POST /channels/{channel_id}/messages`, `50021`, `50035`, `10003`, `50001` ; tests `ForwardMessageTests`
- **Hypothèse / décision** :
  - **Refus** :
    - un type non transférable (autre que 0, 19, 20 ou 23) ou un message à sondage ⇒ `50021` ;
    - un salon source inconnu ou inaccessible ⇒ `10003`/`50001` ;
    - un message absent du salon source ⇒ `50035` `MESSAGE_REFERENCE_UNKNOWN_MESSAGE`, **même avec `fail_if_not_exists: false`**.
  - **Contenu propre** : le contenu propre du transfert est conservé à côté du snapshot.
  - **Profondeur** : transférer un transfert ne copie que les champs propres de celui-ci, sans imbriquer son snapshot.
  - **Message créé** : type 0, drapeau `HAS_SNAPSHOT`, un seul snapshot sans `author`, pas de `referenced_message`.
- **Procédure** : transférer depuis `$CH1` vers `$CH1` :
  1. un message système (pin, type 6) ;
  2. un message à sondage ;
  3. un message de `$CH2` (guilde sans le bot) ;
  4. un ID inexistant, avec puis sans `fail_if_not_exists: false` ;
  5. un message ordinaire avec un `content` propre ;
  6. un transfert.
  Relever statut, `code`, chemin d'erreur et forme du message créé.
- **Résultat attendu** : celui de l'hypothèse.
- **Réponse** : _(à remplir)_

### UR-106 — Limite de taille des fichiers : 413 `40005` et ordre des refus (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-03D (branche `feat/M1-REST-03D`)
- **Concerne** : `40005`, `POST /channels/{channel_id}/messages`, routes d'interaction (callback, followups, `@original`, `PATCH …/messages/{message_id}` à jeton : testées depuis M2-19, `40005` après les paramètres de route et de query, avant le corps et l'état) ; tests `UploadLimitTests`, `InteractionUploadLimitTests` ; `docs/technical/interactions.md` « Limites d'envoi (`40005`) »
- **Hypothèse / décision** :
  - **Seuils** : un fichier de plus de 20 Mio, ou un corps de plus de 25 Mio, donne **413** `40005` (`reference.mdx`, `message.mdx`).
  - **Ordre** : ce refus passe **avant** toute lecture du JSON, donc avant un `50035`. Le statut et l'ordre ne sont pas documentés.
  - **Autres routes** : le même lecteur s'applique au callback d'interaction et aux routes à jeton.
- **Procédure** :
  1. envoyer un fichier de 20 Mio + 1 octet avec un `content` de plus de 2 000 caractères ;
  2. envoyer plusieurs fichiers dont la somme dépasse 25 Mio ;
  3. relever le statut, le `code` et le texte ;
  4. (M2-19) répondre à une interaction (callback 4) avec un fichier de 20 Mio + 1 octet, puis envoyer un followup avec le même fichier.
- **Résultat attendu** : 413, `40005` « Request entity too large », sans arbre `errors`.
- **Réponse** : _(à remplir)_

### UR-108 — Message dans un salon media : non observable, le fake garde `50008` comme le forum (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : analyse de la sonde UR-011 du 2026-12-19 (étape 9.g) ; tâches PAR-ERR-04A, MP-UR011B
- **Concerne** : `errors.md` `40058`, `50008` ; `POST /channels/{channel_id}/messages` sur un salon media (type 16) ; tests `MessageChannelTypeTests`
- **Hypothèse / décision** : le bot ne peut pas créer de salon media (400 `50024`, observé deux fois, même dans une guilde Community avec `NEWS`). L'étape 9.g d'UR-011 est donc **close comme non observable**. Le fake traite le salon media comme le forum, dont le comportement est observé : 400 `50008`. `40058` n'a ainsi aucun producteur observé : depuis PAR-ERR-04A (2026-12-22), il est retiré du catalogue, donc `RestEffect.Error(400, 40058)` n'est plus accepté par `discord.Rest.Intercept`. Autre choix : ajouter à l'outil une clé `Channels:Media`, avec un salon media créé à la main. Ce serait coûteux pour une seule étape.
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel que livré. Aucune tâche ; à rouvrir si un salon media est créé à la main pour la sonde.

### UR-110 — Champs d'interaction des messages de réponse : `interaction` déprécié, modal, followups (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-15 (merge `0d73a4a`, relecture APPROVE) ; suites non faites : M2-15B
- **Concerne** : `callback:4`, `interaction:5`, `rule:followups`, `field:message` ; `GET /channels/{channel_id}/messages/{message_id}`, `MESSAGE_CREATE` ; tests `InteractionMessageFieldsTests` ; `docs/technical/state.md` (messages d'une réponse d'interaction)
- **Hypothèse / décision** : le message d'une réponse d'interaction (callbacks 4 et 5, followups) porte `webhook_id`, `application_id` et `interaction_metadata`, fixés à sa création. Trois points restent à confirmer :
  1. L'objet déprécié `interaction` est écrit sur la réponse **et sur les followups** d'une commande, mais **pas** sur la réponse à un modal soumis depuis une commande. Les docs l'excluent pour les composants ; pour le modal, c'est une hypothèse.
  2. Un modal soumis sans modal ouvert par une interaction du fake (`ModalSubmit(customId, user, channel)`) n'a pas de `triggering_interaction_metadata`. La spec exige pourtant ce champ : c'est un écart assumé, faute d'interaction d'ouverture.
  3. Le `original_response_message_id` d'un followup qui suit un callback 6 ou 7 est l'ID du message du composant.
- **Procédure** :
  1. exécuter une commande slash qui répond (callback 4) puis envoie un followup, et lire les deux messages par `GET /channels/{id}/messages/{id}` ;
  2. exécuter une commande qui ouvre un modal, le soumettre, répondre par un callback 4 et lire ce message (présence d'`interaction` et de `interaction_metadata.triggering_interaction_metadata`) ;
  3. cliquer un bouton, répondre par un callback 6 puis un followup, et relever `interaction_metadata.original_response_message_id` du followup.
- **Résultat attendu (fake)** : `interaction` présent aux étapes 1 (réponse et followup), absent à l'étape 2 ; `triggering_interaction_metadata` présent à l'étape 2 (modal ouvert par une interaction) ; à l'étape 3, l'ID du message du bouton.
- **Réponse** : _(à remplir)_

### UR-112 — Message V2 : champs hérités refusés et pièces jointes (`test-manuel`, complète UR-098)

- **Statut** : Ouvert
- **Origine** : M2-06 (merge M2-06, relecture APPROVE)
- **Concerne** : `component:validation`, `component:13` ; `POST /channels/{channel_id}/messages`, `PATCH /channels/{channel_id}/messages/{message_id}`, callbacks 4/5/7, followups ; `50035` ; tests `ComponentsV2Tests`, `InteractionComponentValidationTests` ; `docs/technical/rest-validation.md` (« Champs hérités d'un message V2 »)
- **Hypothèse / décision** :
  1. Avec `IS_COMPONENTS_V2` (`1 << 15`), `content`, `embeds`, `sticker_ids` et `poll` sont refusés (`resources/message.mdx`) : 400 `50035` au champ fautif, code `MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2`, message « The field "content" cannot be used in a message with the IS_COMPONENTS_V2 flag. » (code et message supposés). À la création : phase 1 ; à l'édition (`PATCH`, callback 7, `PATCH` à jeton) : jugé sur le message après édition, après la résolution du message et de l'interaction. `shared_client_theme` n'est pas refusé (ignoré).
  2. Pièces jointes (`files[n]`) acceptées avec V2, parce que le composant fichier (type 13) en exige une (`attachment://`) ; `resources/webhook.mdx` cite pourtant `files[n]` parmi les champs refusés.
  3. Un message porteur d'un `poll` ne devient jamais V2.
- **Procédure** :
  1. `POST /channels/$CH1/messages` `{"flags":32768,"content":"x","components":[{"type":10,"content":"y"}]}` ; relever statut, `code`, chemin et code de champ de l'arbre `errors`. Refaire avec `embeds`, puis `poll`.
  2. Envoyer `{"content":"x"}`, puis `PATCH` de ce message `{"flags":32768}` ; puis `{"flags":32768,"content":"","components":[{"type":10,"content":"y"}]}`.
  3. `POST` multipart d'un message V2 avec `files[0]` (`a.png`) et un composant fichier `{"type":13,"file":{"url":"attachment://a.png"}}` ; puis un followup d'interaction du même type.
- **Résultat attendu (fake)** : 1 et 2 (premier `PATCH`) ⇒ 400 `50035` au champ `content` (`embeds`, `poll`) ; second `PATCH` ⇒ 200 ; 3 ⇒ 200, composant fichier rendu avec `name`/`size` de la pièce.
- **Si différent** : aligner `ComponentValidation.AddLegacyField`, `MessageComponents.CheckEdited`, les tests et `rest-validation.md` ; refuser `files[n]` si Discord le refuse.
- **Réponse** : _(à remplir)_

### UR-113 — Poser `IS_COMPONENTS_V2` sur le message d'un autre auteur (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-06 (suite de M2-05D)
- **Concerne** : `PATCH /channels/{channel_id}/messages/{message_id}`, `50005` ; `ComponentsV2Tests` ; `docs/technical/rest-validation.md`
- **Hypothèse / décision** : un `PATCH` qui pose `IS_COMPONENTS_V2` sur le message d'un autre auteur est refusé 403 `50005` (« Cannot edit a message authored by another user »), comme toute édition de contenu ; `SUPPRESS_EMBEDS` seul reste accepté. Discord pourrait demander `MANAGE_MESSAGES` ou rendre un autre code.
- **Procédure** : un message d'un utilisateur dans `$CH1` ; le bot envoie `PATCH /channels/$CH1/messages/{id}` `{"flags":32768,"content":null}`, une fois sans `MANAGE_MESSAGES`, une fois avec.
- **Résultat attendu (fake)** : 403 `50005` dans les deux cas.
- **Si différent** : aligner `FakeDiscordState.EditMessage` et le test.
- **Réponse** : _(à remplir)_

### UR-114 — Composants : codes de champ de M2-06 et rendu des médias (`test-manuel`, complète UR-098)

- **Statut** : Ouvert
- **Origine** : M2-06
- **Concerne** : `component:validation`, `component:11`, `component:12`, `component:13` ; `50035` ; `ComponentValidationTests`, `ComponentsV2Tests`
- **Hypothèse / décision** : codes de champ supposés (règles documentées par `components/reference.mdx`, codes non observés) : `COMPONENT_ID_DUPLICATED` (deux composants au même `id`), `FILE_COMPONENT_ATTACHMENT_REFERENCE_REQUIRED` (composant fichier dont l'URL n'est pas `attachment://`), `SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS`, `SELECT_COMPONENT_OPTION_VALUE_DUPLICATED`, `SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE`. Rendu : un média externe a `proxy_url` = `url` (pas de proxy réel) ; un composant fichier dont l'`attachment://` ne désigne aucune pièce garde l'URL et rend `name`/`size` `null` (comme UR-107 pour les embeds).
- **Procédure** : un `POST /channels/$CH1/messages` raté par règle : deux boutons au même `id` ; un fichier `{"type":13,"file":{"url":"https://example.com/a.png"}}` ; un menu de chaînes à 2 options et `max_values` 3 ; deux options de même `value` ; un menu d'utilisateurs avec trois `default_values` sans `max_values`. Puis un `POST` V2 réussi avec une miniature externe, et un composant fichier `attachment://absent.png` sans pièce (s'il est accepté).
- **Résultat attendu (fake)** : 400 `50035` avec le code de champ ci-dessus au chemin du composant ; rendu comme décrit.
- **Si différent** : aligner les codes (ou retirer une règle que Discord n'applique pas), `component:13` passe ✅ si le rendu est confirmé.
- **Réponse** : _(à remplir)_

### UR-115 — Miniature : champ `size` accepté, rendu ou non dans la réponse (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : `/parity/sync` du 2026-12-20 (PAR-SYNC-2026-12-20 ; spec observée à `1d9e9cc`, docs `f97af66`)
- **Concerne** : `component:11`, `component:validation` ; `ComponentValidationTests`, `ComponentsV2Tests` ; PAR-INT-03
- **Hypothèse / décision** : la spec ajoute `size` (`ThumbnailComponentSizes`, 0 à 4) à la **requête** d'une miniature, mais pas au schéma de **réponse**. Le fake lit `size`, refuse une valeur hors de 0 à 4 (`50035`) et ne le rend pas. NetCord @92e737c n'a pas de propriété `Size`.
- **Procédure** : `POST /channels/$CH1/messages` avec `flags` 32768 et une section dont l'accessoire est `{"type":11,"media":{"url":"https://example.com/a.png"},"size":4}`, puis un second envoi avec `"size":5`. Relever le corps de chaque réponse.
- **Résultat attendu (fake)** : premier envoi 200, sans `size` dans l'accessoire rendu ; second envoi 400 `50035` au chemin `components.0.accessory.size`.
- **Si différent** : si Discord rend `size`, l'ajouter au DTO de miniature (PAR-INT-03) ; aligner le code de champ du refus.
- **Réponse** : _(à remplir)_

### UR-116 — API des permissions de commande posées par le seed (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M2-07C, [amendement 04J de l'ADR 0004](adr/0004-fake-discord-public-api.md) (« Proposé ») ; implémentation : M2-07D ; acceptation : M2-07E
- **Concerne** : `SeededGuild.SetCommandPermissions` (API publique) ; `rest.md` `GET …/commands/permissions`, `GET`/`PUT …/{command_id}/permissions` ; `gateway.md` `APPLICATION_COMMAND_PERMISSIONS_UPDATE` ; `docs/technical/state.md` « Permissions de commande posées par le seed » (livré par M2-07D, tests `Facade/SeedCommandPermissionsTests`)
- **Hypothèse / décision** : un test pose les overwrites d'une commande dans une guilde (geste d'un administrateur, impossible au bot par REST : `PUT` ⇒ 403 `20001`). Six choix :
  1. méthode `SetCommandPermissions(ulong commandId, IEnumerable<ApplicationCommandGuildPermissionProperties>)` sur `SeededGuild`, sans retour (alternatives : entrée `discord.Commands`, nom sans verbe) ;
  2. overwrites écrits avec le type de NetCord (alternative : modèle propre avec `Everyone`/`AllChannels`) ;
  3. aucune aide pour les constantes : `guild.Id` (`@everyone`) et `guild.Id - 1` (tous les salons), expliquées en XML doc (alternative : propriétés sur `SeededGuild`) ;
  4. cibles contrôlées : rôle ou salon hors de la guilde, utilisateur inconnu du fake ⇒ `InvalidOperationException` ; utilisateur non membre accepté (alternative : tout accepter) ;
  5. la liste remplace l'existante (comme le `PUT`), doublon (type, ID) refusé, pas de geste unitaire ; 100 overwrites au plus ;
  6. guilde sans le bot acceptée (comme les autres gestes du seed) ; rien n'y est dispatché.
- **Réponse** : validé par l'utilisateur le 2026-12-22, les six choix tels quels. Tâche : M2-07E (04J « Accepté »).

### UR-117 — Permissions de commande : overwrite dont la cible disparaît, dispatch d'une liste vidée (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-07C (comportement de l'état livré par M2-07, rendu atteignable publiquement par 04J)
- **Concerne** : `GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions`, `APPLICATION_COMMAND_PERMISSIONS_UPDATE` ; `Facade/SeedCommandPermissionsTests` (M2-07D)
- **Hypothèse / décision** : le fake garde un overwrite après la suppression de son rôle ou de son salon, ou le départ de son utilisateur ; quand tout est retiré, il dispatche l'event avec `permissions: []`. Les docs sont muettes.
- **Procédure** (manuelle seulement : la sonde ne peut pas poser de permissions avec un jeton de bot) : (1) dans G1, un administrateur humain (Paramètres du serveur > Intégrations > l'application) refuse une commande au rôle `$R`, le bot connecté journalise l'event ; (2) le bot lit le `GET` de permissions de la commande ; (3) l'administrateur supprime `$R`, le bot relit le `GET` et note tout event ; (4) l'administrateur retire tous les overwrites de la commande : noter l'event, puis le `GET`.
- **Résultat attendu (fake)** : (1) event avec la liste entière ; (2) la liste ; (3) overwrite de `$R` toujours présent, sans event ; (4) event avec `permissions: []`, puis `GET` 200 `permissions: []` (ou 404 `10066`, suivi par `errors.md`).
- **Si différent** : retirer les overwrites à la suppression d'une cible (opérations de rôles, salons, membres, avec le fait) ; ajuster le dispatch d'une liste vidée.
- **Réponse** : _(à remplir)_

### UR-118 — Messages de réponse d'interaction : références et `member` de l'`interaction` dépréciée (`test-manuel`, complète UR-110)

- **Statut** : Ouvert
- **Origine** : M2-15B (`2f0bb6b`…`3e5fb69`, merge `f4638f6`)
- **Concerne** : `callback:4`, `interaction:2/message`, `interaction:3/button`, `field:message`, `rule:followups`, `rule:original-response` ; `rest.md` `GET …/messages/{message_id}`, `@original` ; `gateway.md` `MESSAGE_CREATE`/`MESSAGE_UPDATE` ; tests `InteractionResponseReferenceTests` (`SendResponse_MessageOfAButton_ReferencesTheComponentMessageWithoutResolvingIt`, `SendResponse_DeferredMessageCommand_KeepsTheReferenceThroughTheEdit`, `SendResponse_ModalSubmitResponse_HasNoMessageReference`, `SendResponse_SlashAndUserCommands_HaveNoMessageReference`, `GetMessage_MemberOfTheDeprecatedObject_IsFrozenAtCreation`) ; `docs/technical/state.md` « Champs d'interaction du message »
- **Hypothèse / décision** : documenté (`message.mdx`) : la réponse à une commande de message (type 23) porte `message_reference` vers la cible et `referenced_message` (`null` si la cible est supprimée) ; `referenced_message` n'est rendu que pour les types 19, 21 et 23 (note 4). Hypothèses du fake : (1) la réponse à un **composant** est un message de type 0 avec un `message_reference` vers le message du composant, sans `referenced_message` ; (2) un followup, la réponse à un modal et la réponse à une commande slash ou utilisateur n'ont **pas** de `message_reference` ; (3) le `member` partiel de l'objet `interaction` déprécié (guilde seulement, sans `user`) est **figé à la création** de la réponse, alors que `user` est lu à la projection ; (4) éditer la réponse à une commande de message par la route de salon ne pingue pas l'auteur de la cible (seul un message de type 19 rejoue le ping de réponse) ; (5) le message système de pin (type 6) garde `message_reference` sans `referenced_message`.
- **Procédure** : (1) cliquer un bouton dont le bot répond par un message (callback 4), puis `GET …/messages/{id}` de la réponse ; (2) exécuter une commande de message et envoyer un followup, puis relire le followup ; même chose pour une commande slash et pour la réponse à un modal ; (3) exécuter une commande slash en guilde, changer le pseudo de l'invocateur, relire la réponse ; (4) éditer la réponse d'une commande de message et regarder si l'auteur de la cible est notifié ; (5) épingler un message et relire le message système type 6.
- **Résultat attendu (fake)** : (1) `message_reference.message_id` = message du bouton, pas de `referenced_message` ; (2) aucun `message_reference` ; (3) `interaction.member.nick` = ancien pseudo ; (4) aucune mention ; (5) `message_reference` présent, `referenced_message` absent.
- **Si différent** : aligner `MessageReferenceValue.IsResolvedFor`, `MessageInteractionValue.InvokerMember` (projeté au lieu de figé) et leurs tests (citant UR-118), notes de parité, `state.md`.
- **Réponse** : _(à remplir)_

### UR-119 — Composants : `channel_types`, total des textes V2, options `default`, `shared_client_theme` (`test-manuel`, complète UR-098)

- **Statut** : Ouvert
- **Origine** : M2-06B (`c5283a3`, `46b96d9`, merge M2-06B)
- **Concerne** : `component:validation`, `component:3`, `component:8`, `component:10`, `50035` ; tests `ComponentLimitsTests`, `InteractionComponentLimitsTests`, `ComponentValidationTests` ; `docs/technical/rest-validation.md` « Composants des messages » (tableau des hypothèses)
- **Hypothèse / décision** : bornes issues de la spec épinglée et des docs ; codes de champ sans source : `channel_types` d'un menu de salons jugé contre l'énumération `ChannelTypes` **observée** pour le `type` d'un salon (0-6, 10-16, 21 ; extrapolée au menu, même `$ref`) ⇒ `ENUM_TYPE_COERCE` à `channel_types.I`, doublon ⇒ `BASE_TYPE_ARRAY_UNIQUE` à `channel_types` ; total de 4000 caractères des textes d'un message V2 (points de code) ⇒ `BASE_TYPE_MAX_LENGTH` à `components` (création, ou édition jugée par l'état avec le drapeau stocké) ; plus d'options `default: true` que `max_values` (1 si absent) ⇒ `SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE` à `options` ; `shared_client_theme` avec `IS_COMPONENTS_V2`, sur `POST …/messages` seulement (seul `MessageCreateRequest` le porte) ⇒ `MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2` au champ. Les options de commande gardent leur liste de 13 types (sans 6 ni 21) et `BASE_TYPE_CHOICES`, non alignée.
- **Procédure** : un `POST /channels/$CH1/messages` par cas : menu de salons avec `channel_types` `[99]`, `[0,7]`, `[0,0]`, puis `[6,21]` ; message `flags: 32768` avec plusieurs textes totalisant 4001 caractères (puis la même chose en `PATCH` sans `flags` d'un message V2) ; menu de chaînes avec 2 options `default` sans `max_values`, puis 3 options `default` avec `max_values: 2` ; `flags: 32768` avec `shared_client_theme`. Relever statut, `code` et `errors` (chemin, `code`, `message`), et si l'erreur de total s'ajoute à d'autres erreurs de champ.
- **Résultat attendu (fake)** : les codes et chemins ci-dessus ; `[6,21]` accepté.
- **Si différent** : aligner `ComponentValidation`, `MessageComponents` et leurs tests (citant UR-119), séparer l'énumération du menu de celle du `type` de salon si 6 ou 21 y sont refusés, `rest-validation.md`, notes des lignes.
- **Réponse** : _(à remplir)_

### UR-120 — API des gestes d'un tiers dans un salon par le seed (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M1-ADR-04G, [amendement 04G de l'ADR 0004](adr/0004-fake-discord-public-api.md#amendement-04g--gestes-dun-tiers-dans-un-salon) (« Proposé », `3cfac0b`, `9a66ea9`) ; implémentation : M1-06C ; acceptation : M1-ADR-04G-ACC
- **Concerne** : `Typing`, `EditMessage`, `DeleteMessage`, `RemoveReaction` sur `SeededTextChannel`, `SeededVoiceChannel`, `SeededDMChannel` (API publique) ; notes `rest.md` (`PATCH`/`DELETE …/messages/{message_id}`, `POST …/typing`, `DELETE …/reactions/{emoji_name}/{user_id}`) ; `gateway.md` `TYPING_START`, `MESSAGE_UPDATE`, `MESSAGE_DELETE`, `MESSAGE_REACTION_REMOVE` ; livré par M1-06C (`docs/technical/state.md`, « Gestes d'un tiers dans un salon » ; tests `SeedGesturesTests`)
- **Hypothèse / décision** : un test fait jouer à un utilisateur autre que le bot quatre gestes que le bot connecté observe, sans requête REST. Huit choix :
  1. périmètre : ces quatre gestes ; critère « le bot ne peut pas produire le fait lui-même (ou seulement avec une permission de modération) et le dispatch est couramment traité » ; `DeleteMessage` et `RemoveReaction` y entrent bien que le bot ait une route en guilde (alternative : édition et saisie seulement) ;
  2. noms : `Typing(userId)` (alternative : `StartTyping`), `EditMessage`, `DeleteMessage`, `RemoveReaction` ;
  3. `EditMessage(messageId, content)` sans acteur (seul l'auteur édite) et limité au contenu (alternative : embeds, drapeaux) ; un message du bot s'édite et se supprime aussi, même en DM, où l'autre partie ne le peut pas sur Discord : le test peut donc simuler un event que seul le bot provoquerait (alternative : refuser les messages du bot en DM) ;
  4. `DeleteMessage(messageId)` sans acteur (`MESSAGE_DELETE` ne dit pas qui) ; un second appel lève ;
  5. `RemoveReaction(messageId, emoji, userId, burst = false)`, pendant de `Reaction` ; une réaction absente lève `InvalidOperationException` même si la route REST répond 204 (alternative : silencieux) ;
  6. `Typing` : rien n'est stocké, un event par appel, pas d'expiration ; en salon privé, seuls le bot et les destinataires ;
  7. écartés : renommer ou supprimer un emoji ou un sticker par un tiers (renvoyé ici par l'ADR 0017 § 5), dépingler, gestes sur salons, rôles et guilde, un « acteur » (`discord.As(alice)`) ;
  8. reportés : voix et présence (M3-07), votes (M4-REST-06), fils (M4-REST-01), webhooks (M4-REST-02), rôles, pseudo et timeout d'un membre par le seed (M1-ADR-04K).
- **Réponse** : validé par l'utilisateur le 2026-12-22, les huit choix tels quels. Tâche : M1-ADR-04G-ACC (04G « Accepté »).

### UR-121 — Édition d'un message système par son auteur : non refusée (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04G (relevé en lisant `FakeDiscordState.EditMessage`), confirmé par la revue
- **Concerne** : `PATCH /channels/{channel_id}/messages/{message_id}`, `50021` ; seed `EditMessage` de 04G (M1-06C), qui rejoue l'opération telle quelle
- **Hypothèse / décision** : l'édition ne contrôle pas le type du message ; le bot peut éditer le contenu d'un message système dont il est l'auteur (le type 6 créé par son propre pin) et le fake répond 200. Discord refuse probablement (`50021` « Cannot execute action on a system message »), docs muettes.
- **Procédure** : avec le bot, `PUT /channels/$CH1/messages/pins/{id}` d'un message, relever l'ID du message système type 6 créé (auteur : le bot), puis `PATCH /channels/$CH1/messages/{id6}` `{"content":"x"}`.
- **Résultat attendu (fake)** : 200, contenu changé.
- **Si différent** : refus dans l'état pour tout appelant (le seed en hérite), test citant UR-121, `rest.md`, `errors.md` `50021` (tâche PAR-REST-08B).
- **Réponse** : _(à remplir)_

### UR-122 — API des rôles, du pseudo et du timeout d'un membre par le seed (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M1-ADR-04K, [amendement 04K de l'ADR 0004](adr/0004-fake-discord-public-api.md#amendement-04k--rôles-pseudo-et-timeout-dun-membre-par-le-seed) (« Proposé », `fb02ee0`, `5a73f85`, `e2b0a52`) ; implémentation : M1-06D ; acceptation : M1-ADR-04K-ACC
- **Concerne** : `SeededMemberOptions`, `SeededGuild.Member` (deux surcharges), `SetMemberRoles`, `SetMemberNickname`, `SetMemberTimeout` (API publique) ; note `rest.md` `PATCH /guilds/{guild_id}/members/{user_id}` ; `gateway.md` `GUILD_MEMBER_ADD`, `GUILD_MEMBER_UPDATE` ; `docs/technical/state.md` « Rôles, pseudo et timeout d'un membre » (livré, M1-06D)
- **Hypothèse / décision** : un test décrit un membre à sa création et fait jouer à un modérateur trois gestes que le bot connecté observe, sans requête REST. Sept choix :
  1. deux voies : options à la création (`GUILD_MEMBER_ADD` seul) et gestes ensuite (`GUILD_MEMBER_UPDATE`) ; alternative : options seules, mais ni le bot ni le propriétaire ne seraient atteints ;
  2. pas de poignée `SeededMember`, `Member` rend toujours un `ulong` ;
  3. `SetMemberRoles(userId, roleIds)` remplace la liste entière (alternative : `AddMemberRole` / `RemoveMemberRole`) ;
  4. timeout en **durée** comptée sur l'horloge du fake (`TimedOutFor`, `SetMemberTimeout(userId, TimeSpan?)`, `null` le lève) ; alternative : un instant `DateTimeOffset`, comme le champ Discord ;
  5. `JoinedAt` explicite en option, non comparé à l'horloge, rendu en UTC (alternative : le retirer, `joined_at` restant l'horloge) ;
  6. un geste qui ne change rien ne publie rien et ne lève pas (alternative : lever, comme `RemoveReaction` de 04G) ; un rôle inconnu et `@everyone` dans la liste lèvent, même si la route les ignore ;
  7. hors périmètre : `mute`/`deaf`, avatar et bannière de guilde, `flags`, `pending`, `premium_since`, raison d'audit, hiérarchie des rôles (le seed joue un modérateur qui a le droit).
- **Réponse** : validé par l'utilisateur le 2026-12-22, les sept choix tels quels. Tâche : M1-ADR-04K-ACC (04K « Accepté »).

### UR-123 — Timeout d'un bot par un modérateur (`test-manuel`, complète UR-030)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04K, amendement 04K ; implémentation : M1-06D
- **Concerne** : `gateway.md` `GUILD_MEMBER_UPDATE` ; `rest.md` `PATCH /guilds/{guild_id}/members/{user_id}` ; seed `SetMemberTimeout(discord.ApplicationId, …)` ; tests `SetMemberTimeout_TheBot_IsAcceptedByTheSeedWhileTheBotStillGets50013` et `SeedGestures_WithoutTheGuildUsersIntent_OnlyTheBotsUpdateArrives` (`Facade/`)
- **Hypothèse / décision** : les docs n'excluent du timeout que le propriétaire et les membres `ADMINISTRATOR` (`resources/guild.mdx`). Le fake accepte donc qu'un modérateur (le seed) mette le bot en timeout, et le bot reçoit le `GUILD_MEMBER_UPDATE` de lui-même sans l'intent `GUILD_MEMBERS`. Le refus du bot par lui-même reste l'hypothèse d'UR-030.
- **Procédure** (G1, bot **sans** `ADMINISTRATOR`, connecté sans `GUILD_MEMBERS` ; second compte humain avec `MODERATE_MEMBERS`) : (1) avec le compte humain, mettre le bot en timeout 5 minutes (client Discord) ; (2) relever les dispatchs reçus par le bot, puis `GET /guilds/$G1/members/$APP` ; (3) lever le timeout depuis le client et relever à nouveau les dispatchs.
- **Résultat attendu (fake)** : (1) accepté ; (2) un `GUILD_MEMBER_UPDATE` du bot avec `communication_disabled_until` dans le futur, relu identique par le `GET` ; (3) un second `GUILD_MEMBER_UPDATE` avec `communication_disabled_until: null`.
- **Si différent** : si Discord refuse le timeout d'un bot, refus pour tout appelant (`FakeDiscordState.Members.cs`, `SeedGuard`, tests citant UR-123) ; si le dispatch diffère, corriger `MemberDispatches`, `gateway.md` et les tests.
- **Réponse** : _(à remplir)_

### UR-124 — Installation utilisateur : `WithUserInstall()` sur la requête (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M2-13, [amendement 07D de l'ADR 0007](adr/0007-interaction-model.md) (« Proposé », `0656878`, `ca32dc4`, `7883fa3`, `e579afc`) ; implémentation : M2-13B ; acceptation : M2-ADR-07D-ACC
- **Concerne** : `InteractionRequest.WithUserInstall()` (API publique) ; `interactions.md` `field:authorizing_integration_owners`, `field:dm-context`, `field:app_permissions`, `rule:followups`, `interaction:2/*` ; `docs/technical/interactions.md` (livré, M2-13B) ; tests `UserInstallInteractionTests`, `UserInstallWebhookRouteTests`, `UserInstallDispatchTests`
- **Hypothèse / décision** :
  - l'installation par l'utilisateur est dite par la requête (`.WithUserInstall()`, redéclarée par `SlashCommandRequest`/`ModalSubmitRequest`, gardée par `Autocomplete(…)`), pas par un seed : le bot ne l'observe que dans un payload ; les requêtes de composant et `ModalSubmit(opened)` la refusent et héritent de l'installation du message ou de l'interaction d'origine ;
  - elle rend possibles une guilde sans le bot (au lieu du refus local de 04B § 4) et un group DM seedé (contexte 2) ;
  - `integration_types` devient appliqué, défaut `[0]` : une commande enregistrée sans ce champ n'est pas utilisable en installation utilisateur (une vraie application configurée pour les deux installations aurait `[0, 1]`) ; une globale `[1]` invoquée sans `WithUserInstall()` est désormais refusée (changement de comportement) ;
  - un composant ou un modal affiché perd la clé `"0"` quand le bot a quitté la guilde, et est refusé localement s'il ne reste aucune clé ;
  - reportés : guilde installée sans utilisateur bot (M2-13C), DM entre utilisateurs et group DM sans le bot (M2-13D), éphémère forcé sans `USE_EXTERNAL_APPS` (M2-13E).
- **Si différent** : un état seedé demanderait un amendement de l'ADR 0004 et une API de seed ; un défaut `[0, 1]` demanderait une option de `FakeDiscordOptions`.
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel quel. Tâche : M2-ADR-07D-ACC (07D « Accepté »).

### UR-125 — Payload d'une interaction autorisée par une installation utilisateur (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-13, amendement 07D § 1 à § 3
- **Concerne** : `field:authorizing_integration_owners`, `field:dm-context`, `field:app_permissions`, `field:channel` ; tests `UserInstallInteractionTests`
- **Hypothèse / décision** :
  - en guilde sans le bot : `guild_id`, `guild`, `member` complets, `app_permissions` = permissions de l'invocateur ∩ (`ATTACH_FILES | EMBED_LINKS | MENTION_EVERYONE | USE_EXTERNAL_EMOJIS`) ;
  - en group DM : `context` 2, `app_permissions` `"180224"` (documenté), `channel` de type 3 avec `recipients` ;
  - une commande de guilde ne porte que `"0"` ;
  - un bouton cliqué par un tiers garde les clés du message, et son `app_permissions` dérive de celui qui clique ; après l'expulsion du bot, un bouton d'un message à `{"0", "1"}` ne porte plus que `"1"` ; un bot revenu ensuite ne rend pas `"0"` à un message qui ne l'avait pas.
- **Procédure** : application de test avec « User Install » activé, installée sur le compte `$U1` ; commande globale `/probe` (`integration_types: [0, 1]`, `contexts: [0, 1, 2]`) qui répond avec un bouton ; bot qui journalise le JSON brut. (1) `$U1` lance `/probe` dans `$CH2` (G2 sans le bot) ; (2) dans `$CH1` (G1 avec le bot) ; (3) dans le DM du bot ; (4) dans un group DM (avec une option `CHANNEL` qui vise ce group DM : relever les champs du `channel` racine et du salon résolu, dont `owner_id`, `icon`, `application_id`, `managed`, et si une valeur nulle est omise ou écrite `null`) et dans un DM avec `$U2` ; (5) `$U2`, qui n'a pas installé l'application, clique le bouton de l'étape 1 ; (6) `$U1` lance une commande de guilde de G1 ; (7) dans G1, `$U1` lance `/probe` (message à `{"0": $G1, "1": $U1}`), le bot est expulsé de G1, puis `$U2` clique le bouton.
- **Résultat attendu (fake)** : (1) `{"1": $U1}`, `context` 0, `member` présent ; (2) `{"0": $G1, "1": $U1}` et `app_permissions` du bot ; (3) `{"0": "0", "1": $U1}`, `context` 1, `"442368"` ; (4) `{"1": $U1}`, `context` 2, `"180224"`, `channel` racine avec `owner_id` et `managed`, valeurs nulles omises, salon résolu sans ces champs ; (5) `{"1": $U1}`, `user` = `$U2`, `app_permissions` = permissions de `$U2` réduites ; (6) `{"0": $G1}` seul ; (7) `{"1": $U1}` seule.
- **Si différent** : table du lieu et calcul des permissions, projection du salon partiel, tests citant UR-125, lignes `field:*`.
- **Réponse** : _(à remplir)_

### UR-126 — Limite de cinq followups : `40094` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-13, amendement 07D § 4
- **Concerne** : `rule:followups`, `POST /webhooks/{webhook_id}/{webhook_token}`, `errors.md` `40094` ; tests `UserInstallWebhookRouteTests`
- **Hypothèse / décision** : avec la clé `"1"` seule, le sixième followup créé ⇒ 400 `40094` (code documenté, statut hypothétique) ; un followup supprimé compte toujours ; le premier followup après un `defer` ne compte pas ; avec la clé `"0"`, aucune limite ; la limite se juge sur les clés écrites à la création de l'interaction.
- **Procédure** : après l'étape 1 d'UR-125 (réponse de type 5), avec le jeton de l'interaction : (1) six `POST /webhooks/$APP/$TOKEN_I` ; (2) nouvelle interaction (réponse de type 4) : cinq followups, suppression d'un, puis un sixième ; (3) même série dans G1 avec le bot.
- **Résultat attendu (fake)** : (1) le premier édite le message en attente, les cinq suivants passent, un septième ⇒ 400 `40094` ; (2) le sixième ⇒ 400 `40094` ; (3) tous acceptés.
- **Si différent** : condition et place du refus, statut de la fabrique `DiscordError`, tests citant UR-126.
- **Réponse** : _(à remplir)_

### UR-127 — Ce que le bot voit d'une interaction hors de ses guildes (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-13, amendement 07D § 4 ; M3-08
- **Concerne** : `gateway.md` `INTERACTION_CREATE`, `MESSAGE_CREATE` ; `interactions.md` `harness:gateway-dispatch` ; `rest.md` `GET /channels/{channel_id}/messages/{message_id}`, `@original` ; tests `InteractionDispatchTests`, `DispatchAsync_UserInstallInAGuildWithoutTheBot_IsAnswered`
- **Hypothèse / décision** : `INTERACTION_CREATE` arrive par la Gateway même si le bot n'est pas membre (shard de `guild_id`) ; la réponse publique n'est ni dispatchée ni lisible par les routes de salon (403 `50001`), seulement par `@original` ; une réponse éphémère est dispatchée au bot comme tout éphémère, sans `guild_id` (`gateway-events.mdx` « Messages », 07B § 2 ; extension à une guilde sans le bot : hypothèse).
- **Procédure** : bot connecté à la Gateway, journal des dispatchs. (1) `$U1` lance `/probe` dans `$CH2` ; le bot répond en public, puis `GET /channels/$CH2/messages/{id}` et `GET …/messages/@original` ; (2) même commande avec une réponse éphémère ; (3) bot lancé avec deux shards : `$U1` lance `/probe` dans un group DM, relever le shard qui reçoit l'interaction.
- **Résultat attendu (fake)** : (1) `INTERACTION_CREATE` reçu, aucun `MESSAGE_CREATE`, `GET` de salon 403 `50001`, `@original` 200 ; (2) `MESSAGE_CREATE` de l'éphémère sans `guild_id` ; (3) shard 0.
- **Si différent** : filtre de M3-08, note de 07B § 2, profil `GuildAccess`, tests citant UR-127.
- **Réponse** : _(à remplir)_

### UR-128 — `MESSAGE_CONTENT` : cas que les docs ne tranchent pas (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-04, M3-04B (réponses REST, `160014`) ; scénario de sonde : MP-UR128
- **Concerne** : `gateway.md` `message-content`, `MESSAGE_CREATE`, `MESSAGE_UPDATE` ; `errors.md` `160014` ; `rest.md`, routes qui rendent un message (dont `POST` et `GET /channels/{channel_id}/messages`) ; `docs/technical/gateway.md`, `rest-validation.md` ; tests `MessageContentTests`, `MessageContentRestTests`, `InteractionMessageContentTests`, `InteractionResponseReplyContentTests`
- **Hypothèse / décision** : sans l'intent, `content` est vide, `embeds`, `attachments`, `components` valent `[]` et `poll` est omis (`message.mdx`, préféré au guide des intents qui le contredit). Au-delà des exceptions documentées (messages du bot, DM avec l'application, mention du bot, cible d'une commande de message), le fake suppose : `referenced_message` jugé pour lui-même, `message_snapshots` jugé comme le message qui le porte, mention par un rôle ou `@everyone` insuffisante, group DM traité comme un DM, réponse à une réponse d'interaction lisible si son contenu nomme le bot. La Gateway suit l'intent de la **session** ; les réponses REST et `160014` suivent celui de l'**application** (portail). `160014` : statut **403** et ordre (après `10003`/`50001`, message absent et `50021`) non documentés.
- **Procédure** : cas a à j, intent **activé au portail** mais omis de la session ; cas k à m, intent **désactivé au portail**. Bot connecté sans `MESSAGE_CONTENT`, avec `GUILDS` et `GUILD_MESSAGES` (et `DIRECT_MESSAGES` pour i) ; relever les `MESSAGE_CREATE` bruts. « Le tiers » est un compte humain, en guilde sauf en i. (a) le bot répond à un message du tiers qui ne le mentionne pas ; (b) même chose avec un message qui mentionne le bot ; (c) le bot répond publiquement à une commande de message ; (d) le tiers, puis le bot, transfèrent un message du tiers ; (e) le tiers mentionne un rôle du bot, puis `@everyone` ; (f) contrôle : le tiers répond avec notification à un message ordinaire du bot, puis à une réponse de commande slash ; (g) contrôle : le tiers envoie un sondage ; (h) le tiers répond à une réponse de commande slash en écrivant `<@bot>` ; (i) le tiers écrit dans un group DM dont le bot fait partie (peut-être irréalisable avec un bot ordinaire : le cas reste alors ouvert) ; (j) le bot répond, avec un bouton, à un message du tiers qui ne le mentionne pas ; un autre compte clique : relever `message.referenced_message.content` dans `INTERACTION_CREATE` ; (k) relire par REST (message seul, liste, pins) les messages de a, d, e et i, puis la cible de c hors de la réponse à la commande ; (l) le bot transfère un message du tiers qui ne le mentionne pas : relever le statut HTTP, le code et le texte ; (m) le bot transfère un message système d'un tiers (arrivée d'un membre).
- **Résultat attendu (fake)** : (a) `referenced_message.content` vide ; (b) lisible ; (c) cible lisible dans `referenced_message` ; (d) `message_snapshots` vidé pour le tiers, lisible pour le bot ; (e) vide dans les deux cas ; (f) lisible, puis vide ; (g) `poll` absent ; (h) lisible ; (i) lisible ; (j) lisible (écrit en entier, contrairement à a) ; (k) vidés ou lisibles comme sur la Gateway, cible de c vidée ; (l) 403 `160014` ; (m) 400 `50021`, pas `160014`.
- **Si différent** : `State/MessageContentAccess.cs`, `ResolveForward`, `DiscordError.CannotForwardUnreadableMessage`, tests citant UR-128, `gateway.md`, `errors.md`, `rest.md`.
- **Sonde** : scénario livré (MP-UR128, plan `8f7bfe27`), cas i excepté ; lancements : MP-RUN-15 de la roadmap. N'écrire que le texte donné par les consignes : le journal garde celui de l'opérateur.
- **Réponse** : _(à remplir)_

### UR-129 — Messages : URL d'embed, `nonce` en chaîne, `enforce_nonce` (`test-manuel`, complète UR-011)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : PAR-ERR-04A
- **Concerne** : `POST /channels/{channel_id}/messages`, `50035` ; tests `SendMessageTests` ; `docs/technical/rest-validation.md`
- **Hypothèse / décision** : UR-011 n'a observé que `embeds.0.url` = `"x"` et `"nonce": 123`. Le fake suppose que la règle vaut pour toutes les URL d'embed ; qu'une URL bien formée d'un autre schéma ne donne que `URL_TYPE_INVALID_SCHEME` ; qu'un `nonce` chaîne revient en chaîne ; que `123` et `"123"` sont le même `nonce` pour `enforce_nonce`.
- **Procédure** : `POST /channels/$CH1/messages` avec (1) `embeds: [{"title":"t","url":"ftp://x.y/a"}]` ; (2) `embeds: [{"title":"t","image":{"url":"x"}}]` ; (3) `{"content":"x","nonce":"123"}` ; (4) `{"content":"x","nonce":456,"enforce_nonce":true}`, puis aussitôt le même corps avec `"nonce":"456"`.
- **Résultat attendu (fake)** : (1) `errors.embeds.0.url` : `URL_TYPE_INVALID_SCHEME` seul ; (2) `errors.embeds.0.image.url` : `URL_TYPE_INVALID_SCHEME` puis `URL_TYPE_INVALID_URL`, liste `('http', 'https')` ; (3) `"nonce":"123"` ; (4) le second envoi rend le premier message.
- **Si différent** : `EmbedValidation`, `MessageFormReaders`, tests citant UR-129, `rest-validation.md`.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `669b421f`) : (1) `embeds.0.url` en `ftp://` ⇒ `URL_TYPE_INVALID_SCHEME` **puis** `URL_TYPE_INVALID_URL` ; (2) `embeds.0.image.url: "x"` ⇒ **`URL_TYPE_INVALID_URL` seul** ; (3) `"nonce":"123"` rendu en chaîne ; (4) le second envoi rend le premier message, avec **le `nonce` tel qu'envoyé la seconde fois** (`"456"` après `456`). Les autres champs URL restent extrapolés. Suites : PAR-ERR-04D.

### UR-130 — `DispatchAsync` : ce que l'ADR 0009 ne fixait pas (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M3-08, ADR 0009 § 11
- **Concerne** : `InteractionRequest.DispatchAsync` (API publique) ; `interactions.md` `harness:gateway-dispatch` ; tests `InteractionDispatchAsyncTests` ; `docs/technical/interactions.md`, « Voie Gateway »
- **Hypothèse / décision** : `request.DispatchAsync(ct)` envoie l'interaction à un client connecté et rend l'`InteractionResult`. (1) L'exception d'un handler n'est pas relancée : NetCord l'attrape et l'écrit dans le journal du client. (2) Une annulation pendant l'attente laisse l'interaction créée, son ID est dans le message de l'exception. (3) L'appel depuis un handler est déconseillé par la XML doc, pas refusé. (4) Aucune option de client pour le résultat, dont les messages gardent le client du fake.
- **À trancher** : surtout (1). Un handler qui échoue donne un résultat sans réponse, sans dire pourquoi. Autre choix : le fake enveloppe le journal du client et signale l'exception.
- **Si différent** : `FakeDiscordInteractions.DispatchAsync`, XML docs, tests cités.
- **Réponse** : le 2026-12-22, l'utilisateur **change (1)** : le fake doit signaler au test l'exception d'un handler ; (2), (3) et (4) validés tels quels. Tâches : M3-ADR-08C (amendement : forme du signal), puis M3-08C (implémentation).

### UR-131 — API du harnais Services : client connecté, commandes texte, dispatch (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M3-ADR-08B, amendement 08B de l'[ADR 0008](adr/0008-services-harness.md) (« Proposé »)
- **Concerne** : `services:text-commands`, `services:application-commands`, `services:component-interactions`, `message-content` ; livré par M3-09 (`docs/technical/services.md`, tests `TextCommandHarnessTests`, `ConnectedHarnessTests`)
- **Hypothèse / décision** :
  1. `ConnectGateway(configuration)` sur le builder : `BuildAsync` démarre le client et attend qu'il soit prêt. `AddCommands(service, prefix)` demande aussi la connexion ; le préfixe est une chaîne ou la fonction du bot ; un seul service par harnais.
  2. `WaitForCommandAsync(messageId)` attend l'exécution, relance l'exception du module et lève si aucune commande n'a été exécutée, avec la raison. La réponse du bot se lit dans `discord.Recorded`.
  3. Intents : sans configuration, le harnais demande `AllNonPrivileged | MessageContent` dès qu'il a des commandes texte, pour que `AddCommands(commands, "!")` suffise. Une configuration passée n'est jamais modifiée. Autre choix : ne jamais ajouter l'intent, plus fidèle, mais le premier test échoue toujours.
  4. Sur un harnais connecté, `bot.ExecuteAsync(request)` passe par `INTERACTION_CREATE` au lieu de l'exécution directe, sans API de plus. `Interaction.Guild` vient alors du cache du client. Autre choix : une méthode dédiée.
  5. Les trois assertions de l'amendement 12C sont étendues à `TextCommandResult`, décidées dans 08B plutôt que dans l'ADR 0012.
- **Écartés** : `bot.StartAsync()`, un client fourni par le test, une lecture rendant `null`, `params string[]`, un préfixe « mention » intégré, des `Replies` dans le résultat.
- **Si différent** : nouvel amendement, puis correction du harnais livré par M3-09.
- **Réponse** : validé par l'utilisateur le 2026-12-22, les cinq choix tels quels. Tâche : M3-ADR-08B-ACC (08B « Accepté »).

### UR-132 — Routes de guilde : corps mal formé jugé avant l'accès (`décision`, `test-manuel`, étend UR-001 et UR-019)

- **Statut** : Ouvert
- **Origine** : M1-ADR-05I, amendement 05I de l'[ADR 0005](adr/0005-rest-routing-and-pipeline.md) (« Proposé ») ; livré par PAR-ERR-03D le 2026-12-28 (`GuildRouteRefusalOrderTests`), emojis, stickers et invitations de guilde compris : pour les emojis et les stickers, le fake jugeait auparavant l'accès d'abord
- **Concerne** : `errors.md` `10004`, `50001`, `50035`, `10013`, `10007` ; `rest.md`, routes sous `/guilds/{guild_id}` ; PAR-ERR-03C, PAR-ERR-03D
- **Hypothèse / décision** : `/guilds/{guild_id}` juge l'accès d'abord (observé, UR-001 9.a, 9.b). Toute sous-ressource `/guilds/{guild_id}/…` juge le corps d'abord : observé sur `POST …/channels` (UR-001 9.c) et `PATCH …/members/{user_id}` (UR-019), extrapolé ailleurs. La forme des ID du chemin et de la query précède l'accès partout, et son `50035` est rendu seul, sans les erreurs du corps (hypothèse).
- **Procédure** (étape 10 d'UR-001, `$G2` sans le bot) : (1) `POST /guilds/$G2/roles` `{"color":"x"}` ; (2) `POST /guilds/$G2/bulk-ban` `{}` ; (3) `PATCH /guilds/$G2/channels` `[{"id":"x"}]` ; (4) `PATCH /guilds/$G2/roles/1` `{"color":"x"}` ; (5) `PUT /guilds/$G2/bans/1` `{"delete_message_seconds":-1}` ; (6) `GET /guilds/$G2/members?limit=abc`, puis `GET /guilds/$G2?with_counts=x` ; (7) `PATCH /guilds/$G1/roles/abc` `{"color":"x"}` ; (8) `PATCH /guilds/$G1/members/$OtherBot` `{"nick":5}`, `$OtherBot` existant mais non membre ; (9) `PUT` et `DELETE /guilds/$G2/members/1`, `PUT /guilds/$G2/bans/1` `{}`.
- **Résultat attendu** : 1 à 6 ⇒ 400 `50035` ; 7 ⇒ 400 `50035` sur `role_id` seul, sans `color` ; 8 ⇒ 400 `50035` avant `10007` ; 9 ⇒ refus d'accès (`10004` ou `50001`), pas `10013`.
- **Si différent** : inverser la liaison de la route concernée ; un autre critère demande un amendement court ; si 7 réunit les deux erreurs, l'étape du pipeline transmet les siennes au validateur.
- **Réponse** (partielle) : décision validée par l'utilisateur le 2026-12-22, telle que proposée (PAR-ERR-03C, PAR-ERR-03D). Reste l'observation (MP-UR001C, MP-UR019B) ; le point se ferme avec elle.

### UR-133 — Gateway : message binaire sur une connexion `encoding=json` (`test-manuel`)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : PAR-GW-06 ; scénario de sonde : MP-UR039B
- **Concerne** : `gateway.md` `4002` ; `docs/technical/gateway.md` ; test `Message_Binary_ClosesWith4002`
- **Hypothèse / décision** : une frame binaire ferme la connexion en 4002, même si son contenu est du JSON valide (ni documenté, ni essayé).
- **Procédure** : ouvrir `?v=10&encoding=json` en brut, lire `HELLO`, envoyer `{"op":1,"d":null}` dans une frame binaire.
- **Résultat attendu (fake)** : close 4002.
- **Si différent** : traiter le message binaire comme du texte dans `FakeGatewayServer.Decode`, corriger le test, la note de `4002` et `docs/technical/gateway.md`.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `0c08a8f6`) : `{"op":1,"d":null}` en message binaire ⇒ **op 11**, pas de 4002 : le message est lu comme du texte. Binaire au JSON invalide et `IDENTIFY` binaire non essayés (même lecture, par extrapolation). Suites : PAR-GW-08.

### UR-134 — Forme de `guild.InstallApplication()` (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M2-13C, amendement 04L § 1 de l'[ADR 0004](adr/0004-fake-discord-public-api.md) (« Proposé »)
- **Concerne** : API publique `SeededGuild` ; livré par M2-13F (`docs/technical/state.md`, « Application installée sans utilisateur bot » ; tests `SeedInstallApplicationTests`)
- **Hypothèse / décision** : un geste sans paramètre sur `SeededGuild`, sans geste inverse, sans effet dans une guilde du bot ; `withBot` inchangé (il décrit l'adhésion du bot, qui implique l'installation) ; l'installation par l'utilisateur reste `WithUserInstall()` sur la requête. Écartés : paramètre `withApplication` de `Seed.Guild`, énumération à la place de `withBot`, option globale du fake.
- **Si différent** : réviser l'amendement 04L et le code livré (nom, paramètre de `Seed.Guild`, désinstallation).
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel quel. Tâche : M2-ADR-04L-ACC (04L « Accepté »).

### UR-135 — Guilde où l'application est autorisée sans utilisateur bot (`test-manuel`, étend UR-001, UR-125, UR-127)

- **Statut** : Ouvert
- **Origine** : M2-13C, amendement 04L § 1 à § 3 de l'ADR 0004 ; scénario de sonde : MP-UR135
- **Concerne** : `rest.md` routes `/applications/{application_id}/guilds/{guild_id}/commands…` ; `errors.md` `50001` ; `interactions.md` `field:authorizing_integration_owners`, `field:app_permissions`, `field:resolved`, `field:channel`, `rule:followups` ; `gateway.md` `INTERACTION_CREATE`, `membership-filter`, `READY`, `GUILD_CREATE`, `APPLICATION_COMMAND_PERMISSIONS_UPDATE`
- **Hypothèse / décision** (livré par M2-13F) :
  - commandes de guilde acceptées avec `applications.commands` seul (documenté) ; le reste de la guilde vu comme une guilde sans le bot ;
  - `{"0": guilde}` et `app_permissions` racine = `@everyone` réduit aux quatre bits de réponse (documentés) ; même valeur quand `"1"` est aussi écrite, et `ADMINISTRATOR` sur `@everyone` ⇒ les quatre bits (hypothèses) ;
  - salon partiel : `app_permissions` = permissions de l'utilisateur bot, omis si le bot n'est pas membre (documenté pour `resolved`) ; même règle dans le `channel` racine, où la présence de `permissions` et `app_permissions` est elle-même une hypothèse ; bot membre et clé `"1"` seule : le salon partiel porte les permissions du bot, la racine celles de l'invocateur réduites (hypothèse) ;
  - `INTERACTION_CREATE` livré par la Gateway sans `GUILD_CREATE` ni entrée dans `READY.guilds` ; réponse publique ni dispatchée ni lisible par le salon ;
  - aucun `APPLICATION_COMMAND_PERMISSIONS_UPDATE` dans une guilde installée sans le bot (docs muettes) ;
  - l'installation finit quand le bot part ou est expulsé, même si elle l'avait précédé ; les commandes de la guilde et leurs permissions restent au registre.
- **Procédure** : guilde jetable `$G3`, salon `$CH3`, où un administrateur autorise l'application avec le scope `applications.commands` seul ; `$U1` y est membre et a aussi installé l'application sur son compte ; `$G1` est une guilde où le bot est membre, avec un rôle propre ; bot connecté à la Gateway, journal brut.
  1. `PUT /applications/$APP/guilds/$G3/commands` avec une commande `/probe3` qui a une option `CHANNEL`, puis `GET` de la liste et `GET …/commands/permissions`.
  2. `GET /guilds/$G3`, `GET /guilds/$G3/channels`, `GET /channels/$CH3`, `GET /users/@me/guilds`.
  3. Relever `READY.guilds` et les `GUILD_CREATE` à la connexion.
  4. `$U1` lance `/probe3` dans `$CH3` en visant `$CH3` : relever `authorizing_integration_owners`, `context`, `app_permissions`, `guild`, `member`, puis `permissions` et `app_permissions` du `channel` racine et de `data.resolved.channels[$CH3]` ; le bot répond en public, puis `GET /channels/$CH3/messages/{id}` et `GET …/messages/@original` ; six followups.
  5. `$U1` lance dans `$CH3` une commande globale `integration_types: [0, 1]` avec une option `CHANNEL` ; mêmes relevés.
  6. Donner `ADMINISTRATOR` à `@everyone`, relancer `/probe3`.
  7. Inviter le bot (scope `bot`), puis `DELETE /users/@me/guilds/$G3` ; refaire le `GET` de l'étape 1.
  8. Réinviter le bot, le faire expulser par un administrateur (geste humain), refaire le `GET`.
  9. Réautoriser `applications.commands` seul, puis `GET` de la liste : `/probe3` existe-t-elle encore, avec le même `id` ?
  10. Dans `$G1`, `$U1` lance une commande globale `integration_types: [1]` avec une option `CHANNEL`, puis une commande `[0]` (contrôle) : relever `app_permissions` racine, `channel.app_permissions` et celui du salon résolu.
  11. Dans `$G3` (état de l'étape 9), un administrateur modifie les permissions de `/probe3` dans Paramètres du serveur → Intégrations (geste humain) : relever si le bot reçoit `APPLICATION_COMMAND_PERMISSIONS_UPDATE` ; même geste dans `$G1` en contrôle.
- **Résultat attendu (fake)** : (1) 200 partout ; (2) 404 `10004`, 403 `50001`, 403 `50001`, `$G3` absente de la liste ; (3) `$G3` absente, aucun `GUILD_CREATE` ; (4) `{"0": $G3}`, `context` 0, `app_permissions` racine = `@everyone` ∩ quatre bits, `channel` racine et salon résolu avec `permissions` de `$U1` et sans `app_permissions`, `INTERACTION_CREATE` reçu, aucun `MESSAGE_CREATE`, salon 403 `50001`, `@original` 200, six followups acceptés ; (5) `{"0": $G3, "1": $U1}`, même `app_permissions` racine, salons partiels sans `app_permissions` ; (6) `"442368"` ; (7) 403 `50001` ; (8) 403 `50001` ; (9) `/probe3` relue avec le même `id` ; (10) commande `[1]` : racine = permissions de `$U1` ∩ quatre bits, `channel.app_permissions` et salon résolu = permissions du bot ; commande `[0]` : les trois valeurs = permissions du bot ; (11) aucun dispatch pour `$G3`, un pour `$G1`.
- **Si différent** : 1, 2, 7 à 9 ⇒ profil `Installation` de `GuildAccess`, fin de l'installation au départ du bot, retrait des commandes ; 4 à 6 ⇒ `InstalledApplicationPermissionsUnderLock` ; 4, 5, 10 ⇒ règle des salons partiels (`InteractionWire.ToChannel`) ; 11 ⇒ filtre d'adhésion de `CommandPermissionsUpdated` ; tests citant UR-135 et lignes de parité.
- **Réponse** : _(à remplir)_

### UR-136 — Gateway : op 9 non sollicité, close 1000 ou 1001 du serveur (`test-manuel`, étend UR-039)

- **Statut** : Traité (2026-12-27), tranché par la sonde pour (1) ; (2) reste une hypothèse
- **Origine** : M3-05, ADR 0009 § 3 et § 8
- **Concerne** : `gateway.md` `op 9`, `INVALID_SESSION` ; tests `GatewayCommandTests` ; `docs/technical/gateway.md`, « Commandes de test »
- **Hypothèse / décision** : (1) après un op 9 que le client n'a pas provoqué par un `RESUME`, la connexion reste ouverte et accepte un `IDENTIFY`, ou un `RESUME` si `d` est vrai. C'est ce que fait NetCord ; les docs disent de se reconnecter, sans exclure la même connexion. (2) Un close 1000, 1001 ou d'un autre code non documenté **venant du serveur** laisse la session reprenable ; les docs ne traitent que le close du client.
- **Procédure** : (1) refaire le point 4 d'UR-039 (`RESUME` d'une session liée à une connexion A depuis une connexion B) ; A a reçu un op 9 `d: false` après environ 38 s : envoyer alors un `IDENTIFY` valide sur A. Le cas `d: true` et le point (2) ne se provoquent pas à volonté : les relever si un journal de sonde en montre un.
- **Résultat attendu (fake)** : (1) `READY` sur A, sans close ; (2) `RESUME` accepté, `RESUMED`.
- **Si différent** : `InvalidateSession` et `FateOf` (`Gateway/FakeGatewayServer.cs`), tests citant UR-136, `gateway.md`.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `0c08a8f6`) : (1) après l'op 9 `d: false` non sollicité sur A, un `IDENTIFY` sur la même connexion ⇒ `READY`, sans close (conforme). `d: true` et (2) ne se provoquent pas : ils restent des hypothèses, sans relance prévue. Suites : notes, PAR-GW-08.

### UR-137 — `Disconnect` refuse un code de fermeture hors de 1000 à 4999 (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M3-05, ADR 0009 § 8
- **Concerne** : `discord.Gateway.Disconnect` (API publique) ; tests `GatewayCommandTests`
- **Hypothèse / décision** : `Disconnect` lève `ArgumentOutOfRangeException` pour un code hors de 1000 à 4999, la plage des codes WebSocket. L'ADR ne prévoyait pas ce contrôle. Un code valide mais absent de `DiscordGatewayCloseCode` passe par conversion (`(DiscordGatewayCloseCode)1001`).
- **Si différent** : retirer le contrôle et ses tests.
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel que livré. Aucune tâche.

### UR-138 — Forme du seed d'un salon privé sans le bot (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M2-13D, amendement 14B § 1 de l'[ADR 0014](adr/0014-private-channels-dm-and-group-dm.md) (« Proposé »)
- **Concerne** : API publique `DiscordSeed` (`DMChannelBetween`, paramètre `withBot` de `GroupDMChannel`) ; livré par M2-13G (`docs/technical/state.md`, « Salon privé sans le bot »)
- **Hypothèse / décision** :
  - `Seed.DMChannelBetween(userId, otherUserId, id)` pour le DM de deux utilisateurs, unique par paire et distinct du DM du bot ;
  - `Seed.GroupDMChannel(recipients, name, id, withBot: false)`, un à dix participants, premier destinataire propriétaire ;
  - même poignée `SeededDMChannel`, où le seed refuse le bot comme auteur ;
  - aucune fermeture ni changement de destinataires ;
  - `WithUserInstall()` reste obligatoire sur la requête.
  - Écartés : surcharge `Seed.DMChannel(alice, bob)` (`DMChannel(alice, 5001)` changerait de sens sans erreur de compilation), option de requête à salon synthétique, poignée propre, propriétaire au choix.
- **Si différent** : réviser l'amendement 14B et le code livré par M2-13G (nom de la méthode, paramètre, propriétaire, bornes).
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel quel. Tâche : M2-ADR-14B-ACC (14B « Accepté »).

### UR-139 — Salon privé sans le bot : DM entre utilisateurs et group DM (`test-manuel`, étend UR-125, UR-126, UR-127)

- **Statut** : Ouvert
- **Origine** : M2-13D, amendement 14B § 2 de l'ADR 0014 ; scénario de sonde : MP-UR139
- **Concerne** : `rest.md` `GET`/`PATCH`/`DELETE /channels/{channel_id}`, `GET`/`POST /channels/{channel_id}/messages` ; `errors.md` `50001` ; `interactions.md` `field:dm-context`, `field:authorizing_integration_owners`, `field:app_permissions`, `field:channel`, `rule:followups` ; `gateway.md` `INTERACTION_CREATE`, `membership-filter`
- **Hypothèse / décision** (livré par M2-13G) :
  - routes de salon ⇒ 403 `50001`, et non 404 `10003` ; routes à jeton utilisables ;
  - `context` 2, `{"1": invocateur}`, `app_permissions` `"180224"` dans un DM entre utilisateurs comme dans un group DM (documentés) ;
  - `channel.recipients` liste tous les participants, invocateur compris ;
  - group DM sans le bot : `owner_id` = le créateur, `application_id` omis, `managed: false` écrit ;
  - composant cliqué par un participant qui n'a pas installé l'application : clés du message ;
  - `INTERACTION_CREATE` livré par la Gateway (shard 0) ; aucun autre event de ce salon (message, réaction, `CHANNEL_CREATE`, réponse publique du bot) ; un éphémère est dispatché ;
  - sixième followup ⇒ 400 `40094`.
- **Procédure** : application avec « User Install », installée sur `$U1` ; commande globale `/probe` (`integration_types: [0, 1]`, `contexts: [0, 1, 2]`) qui répond en public avec un bouton, et `/probe-eph` qui répond en éphémère ; bot connecté avec `GUILDS`, `DIRECT_MESSAGES`, `DIRECT_MESSAGE_REACTIONS`, `DIRECT_MESSAGE_TYPING`, journal brut. `$DM` = DM entre `$U1` et `$U2` ; `$GDM` = group DM créé par `$U2` avec `$U1` et `$U3`.
  1. `$U1` lance `/probe` dans `$DM` : relever `context`, `authorizing_integration_owners`, `app_permissions`, `user`/`member`, tous les champs de `channel` (dont `recipients`).
  2. `GET /channels/$DM`, `GET /channels/$DM/messages`, `POST /channels/$DM/messages`, `POST /channels/$DM/typing`, `GET /channels/$DM/messages/{id de la réponse}`, puis `GET …/messages/@original` par le jeton.
  3. `$U2` écrit dans `$DM`, réagit à la réponse du bot, puis clique le bouton : relever les events reçus et le payload du clic.
  4. `$U1` lance `/probe-eph` dans `$DM` : le bot reçoit-il `MESSAGE_CREATE`, avec quels champs ?
  5. Six followups publics sur l'interaction de l'étape 1.
  6. Créer `$GDM` bot connecté : un `CHANNEL_CREATE` arrive-t-il ? Refaire 1 à 3 dans `$GDM` et relever `owner_id`, `application_id`, `managed`, `name`, `icon`, `recipients` ; ajouter `PATCH /channels/$GDM` `{"name":"x"}` et `DELETE /channels/$GDM`.
  7. `$U2`, qui n'a pas installé l'application, tente `/probe` dans `$DM` (contrôle : la commande ne doit pas lui être proposée).
- **Résultat attendu (fake)** : (1) `context` 2, `{"1": $U1}`, `"180224"`, `user` sans `member` ni `guild_id`, `channel` de type 1 avec `recipients` = `$U1` et `$U2` ; (2) 403 `50001` sur les cinq routes de salon, 200 par `@original` ; (3) aucun event pour le message et la réaction ; clic : `INTERACTION_CREATE`, `{"1": $U1}`, `user` = `$U2` ; (4) `MESSAGE_CREATE` reçu sans `guild_id` ; (5) sixième ⇒ 400 `40094` ; (6) aucun `CHANNEL_CREATE` ; `channel` de type 3, `owner_id` = `$U2`, sans `application_id`, `managed: false`, `recipients` = les trois ; `PATCH` et `DELETE` ⇒ 403 `50001` ; (7) sans objet côté fake (refus local sans `WithUserInstall()`).
- **Si différent** : 2, 6 ⇒ code rendu par `GuildAccess.ResolveChannel` pour un salon `BotAbsent` ; 1, 6 ⇒ `InteractionWire.ToChannel` et `InvocationPermissionsUnderLock` ; 3, 4, 6 ⇒ tableau des faits écartés par `Publish` ; 5 ⇒ UR-126 ; tests citant UR-139 et lignes de parité.
- **Réponse** : _(à remplir)_

### UR-140 — Réactions : `ℹ️`, `€`, utilisateur inconnu, super réactions (`test-manuel`, complète UR-014 et UR-071)

- **Statut** : Ouvert
- **Origine** : PAR-ERR-05A ; scénario : MP-UR014B
- **Concerne** : `rest.md` `PUT …/reactions/{emoji_name}/@me`, `DELETE …/reactions/{emoji_name}/{user_id}` ; `errors.md` `10014`, `30010` ; tests `AddReactionTests`, `RemoveReactionTests`, `ReactionStateTests`
- **Hypothèse / décision** : (1) la règle d'UR-071 (aucune lettre Unicode) admet une exception, `ℹ` (U+2139), seule lettre de la table des emojis Unicode : accepté, avec ou sans sélecteur de variante. (2) `€` reste accepté à tort, faute de table d'emojis. (3) `DELETE …/{user_id}` d'un utilisateur qui n'existe pas ⇒ 204, comme une réaction absente, et non 404 `10013`. (4) Les super réactions comptent dans la limite de 20 emojis distincts (atteignable par le seed seulement).
- **Procédure** (G1, `$CH1`, un message `$M` du bot) : (1) `PUT /channels/$CH1/messages/$M/reactions/%E2%84%B9%EF%B8%8F/@me`, puis `%E2%84%B9` ; (2) `PUT …/reactions/%E2%82%AC/@me` ; (3) `PUT …/reactions/%F0%9F%91%8D/@me`, puis `DELETE …/reactions/%F0%9F%91%8D/1` ; (4) facultatif, compte Nitro requis : un message portant 20 emojis dont une super réaction, puis un 21ᵉ emoji posé par le bot.
- **Résultat attendu** : (1) 204 ; (2) 400 `10014` sur Discord, 204 dans le fake ; (3) 204 ; (4) 403 `30010`.
- **Si différent** : `ReactionEmoji.TryParse`, `FakeDiscordState.Reactions.cs`, notes de parité et tests citant UR-140.
- **Réponse** (partielle) : Observé le 2026-12-27 (sonde, plan `26081f18`) : (1) `ℹ️` et `ℹ` ⇒ 204 ; (2) `€` ⇒ 400 `10014` (le fake l'accepte à tort) ; (3) `DELETE …/👍/1` ⇒ 204 ; (4) non joué (Nitro requis), facultatif. Suites : PAR-ERR-05B (refus de la catégorie Unicode Sc).

### UR-141 — `TYPING_START` sur un salon sans discussion (`test-manuel`, complète UR-017)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : PAR-REST-06A
- **Concerne** : `rest.md` `POST /channels/{channel_id}/typing` ; `gateway.md` `TYPING_START` ; tests `TriggerTypingTests`
- **Hypothèse / décision** : le typing sur une catégorie, un forum ou un salon media répond 204 (observé pour les deux premiers, UR-017) **et** émet `TYPING_START` comme dans un salon texte. Seule la réponse a été observée.
- **Procédure** : bot connecté avec `GUILDS` et `GUILD_MESSAGE_TYPING`, journal brut ; `POST /channels/$CH1/typing` (contrôle : le bot reçoit-il ses propres `TYPING_START`, UR-089), puis `POST /channels/$CAT/typing` et `POST /channels/$FORUM/typing`.
- **Résultat attendu (fake)** : 204 et un `TYPING_START` à chaque fois. Si le contrôle ne donne rien, le point n'est pas concluant.
- **Si différent** : ne plus publier `TypingStarted` pour ces types (`FakeDiscordState.Typing.cs`), tests citant UR-141, notes de parité.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `8368f71e`) : typing sur une **catégorie** ⇒ 204 **sans `TYPING_START`** (une observation, 5 s d'attente) ; sur un **forum** ⇒ 204 avec `TYPING_START` (avec `member`) ; contrôle sur un salon texte reçu. Salon media non testé, traité comme un forum. Suites : PAR-REST-06B.

### UR-142 — `last_pin_timestamp` nul dans les objets salon de la Gateway (`test-manuel`, complète UR-017)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : PAR-REST-06A
- **Concerne** : `rest.md` `GET /channels/{channel_id}` ; `gateway.md` `GUILD_CREATE`, `CHANNEL_CREATE`, `CHANNEL_UPDATE`, `CHANNEL_DELETE`, `MESSAGE_UPDATE` ; tests `PinDispatchTests`, `UnpinMessageTests`
- **Hypothèse / décision** : la clé est omise d'un objet salon sans pin, en REST (observé pour un salon texte, UR-017) comme dans les events de la Gateway et pour un DM (extrapolé). `channel.mdx` dit qu'elle « may be `null` in events such as `GUILD_CREATE` » : Discord pourrait donc l'y écrire `null`. `CHANNEL_PINS_UPDATE` écrit toujours `null` (observé).
- **Procédure** : bot connecté avec `GUILDS`, `GUILD_MESSAGES`, journal brut. (1) Relever dans `GUILD_CREATE` un salon texte jamais épinglé, un salon texte entièrement dépinglé et un salon vocal. (2) `PATCH` de chacun, relever `CHANNEL_UPDATE`. (3) `GET /channels/{id}` d'un DM et d'un salon vocal sans pin. (4) Au pin puis au dépin d'un message jamais édité, relever `edited_timestamp` dans `MESSAGE_UPDATE`.
- **Résultat attendu (fake)** : (1) à (3) clé absente ; (4) `edited_timestamp` inchangé (`null`).
- **Si différent** : DTO de salon de la Gateway à distinguer du DTO REST (`Serialization/ChannelResponses.cs`, `Gateway/Dispatch/`), tests citant UR-142, notes de parité.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `8368f71e`) : dans `GUILD_CREATE`, clé absente d'un salon texte jamais épinglé et d'un salon vocal, mais **`null` sur un salon texte épinglé puis entièrement dépinglé** (une observation) ; dans `CHANNEL_UPDATE`, absente des trois. `GET` d'un DM et d'un salon vocal sans pin : absente. `edited_timestamp` reste `null` au pin et au dépin. Suites : PAR-GW-09.

### UR-143 — `last_pin_timestamp` après la suppression d'un message épinglé (`test-manuel`, complète UR-017)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : PAR-REST-06A (relecture)
- **Concerne** : `rest.md` `GET /channels/{channel_id}` ; `docs/technical/state.md` ; tests `PinMessageTests`, `InteractionWebhookRouteTests`
- **Hypothèse / décision** : après la suppression d'un message épinglé (simple, en masse, purge d'un ban, route à jeton), `last_pin_timestamp` suit les pins restants et la clé disparaît s'il n'en reste aucun. Aucun `CHANNEL_PINS_UPDATE` n'est émis (observé pour la suppression simple, UR-017 ; documenté pour les autres). Autre issue possible : Discord garde la date du pin supprimé.
- **Procédure** : salon texte neuf, bot connecté avec `GUILDS` et `GUILD_MESSAGES`, journal brut.
  1. Épingler A, puis B au moins 2 s plus tard ; `GET /channels/{id}`.
  2. `DELETE` du message B, relever les dispatchs, relire le salon.
  3. `DELETE` du message A, relire le salon.
  4. Envoyer C sans l'épingler, puis `DELETE /channels/{id}/messages/pins/{C}` et relever `CHANNEL_PINS_UPDATE`.
- **Résultat attendu (fake)** : (2) `MESSAGE_DELETE` seul, date du pin de A ; (3) clé absente ; (4) `last_pin_timestamp: null`.
- **Si différent** : retirer le recalcul des chemins de suppression, tests citant UR-143, `state.md`.
- **Réponse** : Observé le 2026-12-27 (sonde, plan `8368f71e`) : supprimer un message épinglé émet `MESSAGE_DELETE` seul et **ne recalcule pas** `last_pin_timestamp` : après la suppression de B, `GET` rend encore la date de B, et toujours après celle de A (dernier pin). Le dépin d'un message jamais épinglé émet ensuite `CHANNEL_PINS_UPDATE` avec `null`. Suppression en masse, purge d'un ban et route à jeton : par extrapolation. Suites : PAR-REST-06B, MP-UR017C (relire le salon après ce dépin).

### UR-144 — Commandes Gateway du bot : op 3, op 4, op 8 (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-07
- **Concerne** : `gateway.md` `op 2`, `op 3`, `op 4`, `op 8`, `4001`, `UPDATE_PRESENCE`, `UPDATE_VOICE_STATE`, `REQUEST_GUILD_MEMBERS`, `GUILD_MEMBERS_CHUNK`, `VOICE_STATE_UPDATE`, `PRESENCE_UPDATE`, `GUILD_CREATE` ; `docs/technical/gateway.md`, `docs/technical/state.md` ; tests `RequestGuildMembersTests`, `VoiceStateDispatchTests`, `VoiceStateThirdPartyTests`, `PresenceUpdateTests`
- **Hypothèse / décision** : un `d` mal formé ferme la connexion (4001) ; une demande bien formée mais impossible est ignorée, connexion ouverte. L'état vocal finit avec l'adhésion, le salon ou la session ; une session seulement détachée le garde.
- **Procédure** : `probe run UR-144` (plan `bcbf8e6a`, MP-01Q) en automatise la plus grande partie ; restent à la main le stage, les expulsions, les limites de 100 membres et de 100 `user_ids`, l'ordre des membres. À la main : guilde de test avec un salon vocal, un stage, un salon texte et un second compte ; bot connecté avec `GUILDS`, `GUILD_VOICE_STATES` et `GUILD_MEMBERS` sauf mention contraire, journal brut. Résultat attendu (fake) entre crochets.
  1. Op 3, 4 et 8 avec `d: {}` ; `IDENTIFY` avec `presence: {}` [close 4001].
  2. Op 8, `query: ""`, sans `GUILD_MEMBERS`, `limit` 0 puis 5 [aucune réponse, connexion ouverte].
  3. Op 8 vers une guilde inconnue, sans le bot, ou d'un autre shard [aucune réponse].
  4. Op 8 par préfixe : pseudo, autre casse, sans résultat, `limit: 0` [pseudo trouvé, casse ignorée, un morceau vide, 100 membres au plus].
  5. Op 8 avec plus de 100 `user_ids`, puis avec `query` et `user_ids` [les 100 premiers ; `user_ids` l'emporte].
  6. Op 8, forme de la réponse [membres par ID croissant, `not_found` absent s'il est vide].
  7. Op 4 vers un salon texte, un salon inconnu, puis deux fois le même salon [ignoré ; un seul event pour la répétition].
  8. Op 4 vers le salon vocal, puis le stage [`session_id` de la session Gateway ; `suppress: true` dans le stage].
  9. Bot en vocal : supprimer le salon ; expulser le bot ; expulser le second compte en vocal [départ après `CHANNEL_DELETE`, avant `GUILD_DELETE` et `GUILD_MEMBER_REMOVE`].
  10. Bot en vocal : close 1000, puis coupure suivie d'un `RESUME`, vus par une seconde session [départ après le close 1000, aucun départ après la reprise].
  11. Second compte en vocal, `IDENTIFY` avec puis sans `GUILD_VOICE_STATES` [`voice_states` présent dans les deux cas, sans `member`].
  12. Op 3 avec `GUILD_PRESENCES` [aucun `PRESENCE_UPDATE` pour le bot].
- **Si différent** : `Gateway/GatewayClientMessages.cs`, `Gateway/FakeGatewayServer.cs`, `State/FakeDiscordState.{VoiceStates,MemberRequests}.cs`, tests citant UR-144, notes de parité.
- **Réponse** : _(à remplir)_

### UR-145 — Voix par `PATCH` d'un membre : refus hors vocal, ordre des events (`test-manuel`, étend UR-019)

- **Statut** : Ouvert
- **Origine** : M1-REST-07C (`a6bf1c5`, `0dcfadb`)
- **Concerne** : `rest.md` `PATCH /guilds/{guild_id}/members/{user_id}` ; `errors.md` `10003`, `40032`, `50024` ; `gateway.md` `GUILD_MEMBER_UPDATE`, `VOICE_STATE_UPDATE` ; tests `ModifyMemberVoiceTests`
- **Hypothèse** : seul `mute: true` hors vocal est observé (UR-019, 7 : `40032`). Le fake rend aussi
  `40032` pour `mute: false`, `deaf` et `channel_id` (ID ou `null`). En vocal : salon inconnu ou
  d'une autre guilde ⇒ 404 `10003`, salon textuel ⇒ 400 `50024` ; `mute`/`deaf` ⇒
  `GUILD_MEMBER_UPDATE` puis un seul `VOICE_STATE_UPDATE` ; déplacement ou déconnexion seuls ⇒
  `VOICE_STATE_UPDATE` sans `GUILD_MEMBER_UPDATE`.
- **Procédure** (`$G1`, `$Second` humain, salons vocaux `$V1` et `$V2`, salon textuel `$T` ; bot avec
  `MUTE_MEMBERS`, `DEAFEN_MEMBERS`, `MOVE_MEMBERS`, connecté avec `GUILD_MEMBERS` et `GUILD_VOICE_STATES`) :
  1. `$Second` hors vocal : `PATCH /guilds/$G1/members/$Second` `{"mute":false}`, `{"deaf":true}`,
     `{"channel_id":"$V1"}`, puis `{"channel_id":null}`.
  2. `$Second` rejoint `$V1` (geste humain) : `PATCH {"mute":true}` ; noter les events dans l'ordre.
  3. `PATCH {"channel_id":"$V2"}` ; noter les events.
  4. `PATCH {"channel_id":"1"}`, puis `{"channel_id":"$T"}`.
  5. `PATCH {"mute":false}`, puis `{"channel_id":null}` ; noter les events.
- **Résultat attendu** : 1 ⇒ 400 `40032` ×4 ; 2 ⇒ `GUILD_MEMBER_UPDATE` puis `VOICE_STATE_UPDATE` ;
  3 ⇒ `VOICE_STATE_UPDATE` seul ; 4 ⇒ 404 `10003`, puis 400 `50024` ; 5 ⇒ comme 2, puis
  `VOICE_STATE_UPDATE` seul avec `channel_id: null`.
- **Si différent** : corriger `FakeDiscordState.Members.cs`, les matrices et les tests.
- **Réponse** : _(à remplir)_

### UR-146 — Routes de membres : extrapolations restantes (`test-manuel`, complète UR-019)

- **Statut** : Ouvert
- **Origine** : PAR-REST-07A (`a6bf1c5`, `0dcfadb`)
- **Concerne** : `rest.md` `/guilds/{guild_id}/members/{user_id}…` ; `errors.md` `10011`, `10013`, `40007`, `50025`, `50035` ; tests `MemberRolesTests`, `ModifyMemberTests`, `RemoveAndAddMemberTests`
- **Hypothèse** : le `DELETE` d'un rôle suit l'ordre observé du `PUT` (`10011` avant `10007`) ;
  `10011` précède `10013` ; un rôle d'une autre guilde est ignoré par le `PATCH` comme un rôle
  inconnu ; `40007` (banni) précède `50025` ; un timeout de 28 jours juste est accepté.
- **Procédure** (`$G1`, `$G2`, `$OtherBot` hors de `$G1`) :
  1. `DELETE /guilds/$G1/members/$OtherBot/roles/1`.
  2. `PUT /guilds/$G1/members/1/roles/1`.
  3. `PATCH /guilds/$G1/members/$Second` `{"roles":["<rôle de $G2>"]}`.
  4. Bannir `$OtherBot`, `PUT /guilds/$G1/members/$OtherBot` `{"access_token":"x"}`, lever le ban.
  5. `PATCH /guilds/$G1/members/$Second` `communication_disabled_until` à maintenant + 28 jours
     moins une minute, puis plus une minute ; remettre à `null`.
- **Résultat attendu** : 1 et 2 ⇒ 404 `10011` ; 3 ⇒ 200, rôle ignoré ; 4 ⇒ 403 `40007` ;
  5 ⇒ 200, puis 400 `50035`.
- **Si différent** : corriger l'opération d'état concernée, les matrices et les tests.
- **Réponse** : _(à remplir)_

### UR-147 — Réponse d'un tiers par le seed : `ReplyTo`, `MentionRepliedUser` (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M1-ADR-04M, [ADR 0004, amendement 04M](adr/0004-fake-discord-public-api.md) (« Proposé »)
- **Concerne** : M1-06E (implémentation), M3-04D
- **Décision** : deux options sur `SeededMessageOptions`, `ReplyTo` (ID du message cité) et
  `MentionRepliedUser` (vrai par défaut) ; une cible inconnue, supprimée, éphémère ou d'un autre
  salon lève `InvalidOperationException` au lieu de créer un message sans référence ; ni transfert
  ni `fail_if_not_exists: false`. La limite « un `EditMessage` rend le ping à une réponse créée sans
  lui » est levée par M3-04D (UR-161).
- **Alternatives rejetées** : un geste `channel.Reply(...)` ; `MessageReferenceProperties` de NetCord.
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel quel. Tâches : M1-ADR-04M-ACC (04M « Accepté »), M1-06E (implémentation).

### UR-148 — Un tiers en vocal par le seed : `Join`, `Leave`, `SetMemberMute`, `SetMemberDeaf` (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M3-ADR-VOICE, [ADR 0004, amendement 04N](adr/0004-fake-discord-public-api.md) (« Proposé »)
- **Concerne** : M3-07B (implémentation), `ModifyMemberVoiceTests`
- **Décision** : `Join(userId, options?)` et `Leave(userId)` sur la poignée du salon vocal,
  `SetMemberMute`/`SetMemberDeaf` sur la guilde, refusés hors vocal pour tout appelant (le seed peut
  aujourd'hui rendre muet un membre hors vocal : cette exception disparaît) ; `Leave` lève si le
  membre n'est pas dans ce salon ; le seed peut déplacer ou déconnecter le bot, jamais le connecter.
- **Alternatives rejetées** : `guild.SetVoiceState(userId, channelId?)`, miroir de l'op 4 ;
  `mute`/`deaf` laissés hors du seed.
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel quel. Tâches : M1-ADR-04M-ACC (04N « Accepté »), M3-07B (implémentation).

### UR-149 — Présence d'un tiers par le seed : `Seed.SetPresence` (`décision`)

- **Statut** : Traité (2026-12-22)
- **Origine** : M3-ADR-PRESENCE, [ADR 0004, amendement 04O](adr/0004-fake-discord-public-api.md) (« Proposé »)
- **Concerne** : M3-07C (implémentation)
- **Décision** : une présence par utilisateur (pas par guilde), remplacée entièrement à chaque
  appel ; types propres `SeededPresenceOptions` et `SeededActivity` avec les énumérations de NetCord ;
  défaut hors ligne ; `Invisible` et le bot refusés ; `client_status` toujours écrit ; pas de Rich
  Presence.
- **Alternatives rejetées** : présence par guilde ; `PresenceProperties` de NetCord ; JSON brut.
- **Réponse** : validé par l'utilisateur le 2026-12-22, tel quel. Tâches : M1-ADR-04M-ACC (04O « Accepté »), M3-07C (implémentation).
- **Livré** le 2026-12-23 (merge `a78819b`), sans la plateforme `VR` : NetCord `1.0.0-beta.30` n'a pas `Platform.VR` (M3-07F l'ajoutera après une montée de version).

### UR-150 — Forme de `PRESENCE_UPDATE` et de `presences` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-ADR-PRESENCE, amendement 04O
- **Concerne** : `gateway.md` `PRESENCE_UPDATE`, `GUILD_CREATE`, `GUILD_MEMBERS_CHUNK` ; M3-07C
- **Hypothèse** : `user` réduit à `id` ; objet `client_status` présent même vide (`{}`) hors ligne
  (l'absence des clés est documentée, `gateway-events.mdx:1269`) ; `activities` toujours présent ; `presences` du `GUILD_CREATE` sans `guild_id` et sans membre hors ligne, même dans une
  petite guilde (`gateway-events.mdx` ne promet « only non-offline members » qu'au-dessus de
  `large_threshold`) ; sans l'intent, `members` réduit au bot et aux membres en vocal.
- **Procédure** (`$G1` petite, `$Second` humain, bot avec `GUILDS`, `GUILD_MEMBERS`, `GUILD_PRESENCES`) :
  1. `$Second` passe en ligne, lance une activité, puis passe hors ligne : relever chaque dispatch brut.
  2. Reconnecter le bot, `$Second` hors ligne puis en ligne : relever `presences` du `GUILD_CREATE`.
  3. Op 8 `{"guild_id":"$G1","query":"","limit":0,"presences":true}` : relever `presences`.
  4. Reconnecter sans `GUILD_PRESENCES`, `$Second` en vocal : relever `members`.
- **Résultat attendu** : les formes de l'hypothèse.
- **Si différent** : corriger la projection de guilde et les dispatchs de présence, tests, `gateway.md`.
- **Réponse** : _(à remplir)_

### UR-151 — Arrivée et départ d'un membre en ligne, `approximate_presence_count` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-ADR-PRESENCE, amendement 04O
- **Concerne** : `gateway.md` `PRESENCE_UPDATE`, `GUILD_MEMBER_ADD`, `GUILD_MEMBER_REMOVE` ; `rest.md` `GET /guilds/{guild_id}` ; M3-07C
- **Hypothèse** : ni l'arrivée ni le départ d'un membre en ligne ne produisent de
  `PRESENCE_UPDATE` ; `approximate_presence_count` compte les membres non hors ligne, sans le bot.
- **Procédure** (bot avec `GUILD_PRESENCES` et `GUILD_MEMBERS`, `$Second` en ligne hors de `$G1`) :
  1. `$Second` rejoint `$G1` ; noter les dispatchs dans l'ordre.
  2. `GET /guilds/$G1?with_counts=true` ; comparer le compteur aux membres en ligne, bot compris ou non.
  3. `$Second` quitte `$G1` ; noter les dispatchs.
- **Résultat attendu** : 1 ⇒ `GUILD_MEMBER_ADD` seul ; 2 ⇒ bot non compté ; 3 ⇒ `GUILD_MEMBER_REMOVE` seul.
- **Si différent** : ajouter le `PRESENCE_UPDATE` ou compter le bot ; tests et matrices.
- **Réponse** : _(à remplir)_

### UR-152 — Bot déplacé ou déconnecté par un modérateur, `mute` après un départ (`test-manuel`, complète UR-144 et UR-145)

- **Statut** : Ouvert
- **Origine** : M3-ADR-VOICE, amendement 04N
- **Concerne** : `gateway.md` `VOICE_STATE_UPDATE` ; `rest.md` `PATCH /guilds/{guild_id}/members/{user_id}` ; M3-07B ; tests `SeedVoiceTests`, `SeedVoiceGatewayTests`, `VoiceStateThirdPartyTests`
- **Hypothèse** : le bot déplacé ou déconnecté reçoit ses `VOICE_STATE_UPDATE` avec un `session_id`
  inchangé ; un tiers rendu muet, parti puis revenu, revient avec `mute: true`.
- **Procédure** (`$G1`, vocaux `$V1` et `$V2`, `$Second` humain, un modérateur humain) :
  1. Le bot rejoint `$V1` (op 4) ; le modérateur le déplace vers `$V2`, puis le déconnecte ; noter les dispatchs.
  2. `$Second` rejoint `$V1` ; le modérateur le rend muet ; `$Second` quitte, puis revient ; noter les dispatchs.
- **Résultat attendu** : 1 ⇒ deux `VOICE_STATE_UPDATE`, même `session_id` ; 2 ⇒ retour avec `mute: true`.
- **Si différent** : corriger les états vocaux et leurs tests.
- **Réponse** : _(à remplir)_

### UR-153 — Répondre à son propre message, répondre à un message système (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04M, amendement 04M
- **Concerne** : `rest.md` `POST /channels/{channel_id}/messages` ; `gateway.md` `MESSAGE_CREATE` ; M1-06E
- **Hypothèse** : l'auteur qui se répond à lui-même figure dans ses propres `mentions` ; un message
  système (type 6) peut être cité. Le relecteur se souvient d'un refus
  `REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE`, non vérifié hors ligne.
- **Procédure** (`$G1`, `$CH1`) :
  1. `POST /channels/$CH1/messages` `{"content":"a"}` (`$M1`), puis `{"content":"b","message_reference":{"message_id":"$M1"}}` : relever `mentions`.
  2. Épingler `$M1` ; répondre au message système type 6 produit : relever statut, `code`, arbre `errors`.
- **Résultat attendu** : 1 ⇒ `mentions` contient le bot ; 2 ⇒ 200 (hypothèse du fake) ou 400 `50035`.
- **Si différent** : corriger l'opération de création de message (route et seed), `errors.md`, tests.
- **Réponse** (partielle) : Observé le 2026-12-27 (sonde, plan `f13a5ca2`) : 1 avec `allowed_mentions {"parse": []}` ⇒ 200, type 19, `mentions` vide ; la réponse avec notification n'est pas jouée (MP-ADR-15G). 2 ⇒ **400 `50035`**, `message_reference` `REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE` « Cannot reply to a system message » (message de pin, type 6), ce que dit aussi `message.mdx`. Suites : PAR-REST-14.

### UR-154 — `Gateway.Dispatch` : sessions en reconnexion et refus (`décision`)

- **Statut** : Ouvert
- **Origine** : M3-11 (`8c3be21`, `4eb8695`), ADR 0009 § 8
- **Concerne** : `discord.Gateway.Dispatch` (API publique) ; `gateway.md` `op 0` ; tests `GatewayDispatchCommandTests`
- **Hypothèse / décision** :
  1. l'event vise aussi un client déconnecté qui reprendra sa session : il le reçoit à la reprise,
     comme sur Discord. En contrepartie, un `Dispatch` vers un client abandonné sans `CloseAsync`
     ne lève pas d'erreur (alternative : seulement les sessions prêtes) ;
  2. `READY`, `RESUMED`, un `d` qui n'est pas un objet JSON et plus de 63 niveaux d'imbrication sont
     refusés (`ArgumentException`), ce que l'ADR ne prévoyait pas ;
  3. un event dont le client n'a pas l'intent est filtré sans erreur, comme sur Discord
     (alternative : lever quand aucune session n'a l'intent).
- **Si différent** : changement local à `FakeGatewayServer.Dispatch`, tests et XML docs.
- **Réponse** : _(à remplir)_

### UR-155 — `DispatchAsync` relance l'exception d'un handler : forme du signal (`décision`)

- **Statut** : Ouvert
- **Origine** : M3-ADR-08C, [amendement 09D de l'ADR 0009](adr/0009-gateway-fake.md) (« Proposé »), suite de la réponse à UR-130 ; implémentation : M3-08C
- **Concerne** : `InteractionRequest.DispatchAsync`, `FakeDiscordInteractions.WaitForAsync`, `CreateGatewayClient` / `CreateShardedGatewayClient`, `FakeDiscordServices.ExecuteAsync` et `ConnectGateway` (contrats publics) ; `interactions.md` `harness:gateway-dispatch` ; `docs/technical/interactions.md`, « À implémenter (M3-08C) »
- **Hypothèse / décision** :
  1. `DispatchAsync` relance l'exception telle quelle, comme `ExecuteAsync` et le harnais ; `InteractionResult` ne la porte pas (alternative : un membre `HandlerExceptions`, ou les deux).
  2. Plusieurs exceptions pour une interaction (plusieurs handlers ou clients) ⇒ `AggregateException` (alternative : la première seulement).
  3. Le résultat d'un dispatch qui lève n'est pas rendu et son ID n'est pas donné au test (alternative : une exception du fake qui porte l'ID et enveloppe l'originale, au prix d'`Assert.ThrowsAsync<MonException>`).
  4. Une exception tardive est relancée par `WaitForAsync` de cette interaction, avant sa condition ; `GetResult` ne lève jamais ; sans attente, rien ne la signale (alternatives rejetées : `FlushAsync`, `DisposeAsync`).
  5. Le journal du client est enveloppé : celui de l'appelant reçoit toujours chaque appel, sa configuration n'est pas modifiée.
  6. Est aussi signalée l'exception du handler d'un event que le handler de l'interaction déclenche lui-même sur son client (`Close` après `client.CloseAsync()`).
  7. Harnais Services connecté : son handler laisse sortir l'exception du module. Un `request.DispatchAsync` lancé par le test la relance donc (ou `WaitForAsync` si le module s'est suspendu) ; `bot.ExecuteAsync` la relance une seule fois. Le journal de la configuration de `ConnectGateway` la reçoit désormais au niveau `Error`. Un refus de routage du harnais ne sort que de `bot.ExecuteAsync`. L'exception du handler d'un autre client du test sort aussi de `bot.ExecuteAsync`.
- **Livré tel que proposé** le 2026-12-23 (M3-08C, merge `6be05c5`). Précision sur (7) : `bot.ExecuteAsync` ne relance l'exception d'un autre client que si elle est gardée avant le repos de la Gateway ; dans ce cas il n'attend pas un module encore suspendu.
- **Si différent** : réviser l'amendement 09D, puis reprendre M3-08C.
- **Réponse** : _(à remplir)_ — si validé tel quel : M3-ADR-09D-ACC passe 09D à « Accepté ».

### UR-156 — Signaler aussi l'exception d'un handler d'un autre event (`décision`)

- **Statut** : Ouvert
- **Origine** : M3-ADR-08C, amendement 09D
- **Concerne** : `discord.Gateway.FlushAsync`, handlers `MessageCreate`, `GuildUserAdd`… ; guide 03
- **Hypothèse / décision** : non étendu. Un handler de `MESSAGE_CREATE` qui lève reste muet pour le
  test (NetCord le journalise). Le mécanisme de 09D le permettrait, mais `FlushAsync` n'a pas de
  sujet : il faudrait décider quel appel lève, et quoi faire d'une exception tardive.
- **Si différent** : nouvel amendement de l'ADR 0009 (`FlushAsync` relance les exceptions des
  handlers des dispatchs qu'il a attendus), puis implémentation dans `Gateway/`.
- **Réponse** : _(à remplir)_

### UR-157 — Journal public des frames Gateway et ses assertions (`décision`)

- **Statut** : Ouvert
- **Origine** : M3-10, [amendement 12D de l'ADR 0012](adr/0012-agnostic-assertions.md) (« Proposé », `2ca5f69`, `0941245`)
- **Concerne** : `discord.Recorded.GatewayFrames`, `RecordedGatewayFrame`, `GatewayFrameDirection`, `RecordedGatewayFrameAssertions` (API publique) ; `gateway.md` `harness:gateway-frames` ; `docs/technical/assertions.md`, « Assertions sur les frames Gateway »
- **Hypothèse / décision** :
  1. Une seule liste des frames des deux sens, closes compris (alternatives : les dispatchs seuls, ou deux listes typées).
  2. Les assertions ont un seul récepteur, la suite de frames : `discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_CREATE")` (alternative : aussi sur `discord.Recorded`, douze méthodes).
  3. `ShouldHaveDispatched` et non `ShouldHaveReceived` : le journal voit ce que le fake écrit, pas ce que le client lit.
  4. `Opcode` est l'énumération `GatewayOpcode` de NetCord (alternative : un entier, sans type NetCord dans la signature).
  5. `Data` est un `JsonElement?`, comme `RequestBody` : un prédicat s'écrit `f.Data!.Value.GetProperty(…)` (alternative : `JsonElement` non nullable).
  6. Un rejeu et une seconde session comptent chacun pour une frame : `…Once` échoue alors, et le message dit comment filtrer (`IsReplay`, `SessionId`).
  7. Toute propriété `token` est masquée dans les deux sens, y compris dans un payload que le test a écrit pour `Gateway.Dispatch`. Le journal REST, lui, masque les jetons de chemin et de query mais garde ses corps. La garantie s'arrête aux propriétés `token` : un jeton écrit dans un contenu de message, une URL ou le libellé d'un close du client reste lisible.
  8. `s` et le libellé d'un close ne sont pas publics.
- **Livré** tel que proposé par M3-10A et M3-10B (merge `1317ea4`, 2026-12-23).
- **Si différent** : réviser l'amendement 12D, puis le code, avant la première version publiée.
- **Réponse** : _(à remplir)_ — si validé tel quel : M3-ADR-12D-ACC passe 12D à « Accepté ».

### UR-158 — Assertions Gateway : nom d'event contrôlé sur sa forme seulement (`info`)

- **Statut** : Ouvert
- **Origine** : M3-10, amendement 12D de l'ADR 0012, point 6
- **Concerne** : `ShouldHaveDispatched`, `ShouldNotHaveDispatched`
- **Hypothèse / décision** : `"MessageCreate"` est refusé (`ArgumentException`), mais `"MESSAGE_CRAETE"` passe et fait réussir `ShouldNotHaveDispatched`. Aucune liste d'events n'est tenue : pas de spec qui les énumère, et `Gateway.Dispatch` accepte tout nom. Même limite qu'un ID bien formé mais faux dans un motif de route.
- **Si différent** : générer une liste des events documentés et refuser un nom inconnu, au prix d'une synchro à chaque nouvel event Discord.
- **Réponse** : _(à remplir)_

### UR-159 — Envoi trop gros vers un salon inconnu : `10003` avant 413 (`test-manuel`, complète UR-106)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : PAR-ERR-03C (`feat/PAR-ERR-03C`, `57f1c9b`, `1fb37b5`)
- **Concerne** : `40005`, `10003` (`errors.md`), `POST /channels/{channel_id}/messages` (`rest.md`) ; `tests/Enx.NetCord.Testing.Tests/Rest/Messages/UploadLimitTests`
- **Hypothèse / décision** : le salon est résolu avant le contrôle de taille, comme pour les autres erreurs de corps. Un rejet en amont par Discord (413) reste plausible.
- **Procédure** : `POST /channels/1/messages` en multipart avec un fichier de plus de 25 Mio.
- **Résultat attendu** : 404 `10003`.
- **Si différent** : contrôler la taille avant la portée dans `RestPipeline`, aligner le test (citer UR-159).
- **Réponse** : Observé le 2026-12-27 (sonde, plan `669b421f`) : salon inconnu, corps JSON de 26 214 446 octets, puis fichier multipart de 26 214 401 octets ⇒ 404 `10003` les deux fois (conforme). Suites : notes, PAR-ERR-04D.

### UR-160 — Plusieurs erreurs de chemin et de query dans une requête (`test-manuel`, complète UR-011 et UR-014)

- **Statut** : Traité (2026-12-27), tranché par la sonde
- **Origine** : PAR-ERR-03C (`feat/PAR-ERR-03C`, `57f1c9b`)
- **Concerne** : `50035` (`errors.md`) ; `ChannelRouteRefusalOrderTests.GetReactions_MalformedMessageIdAndInvalidQuery_ReturnsBothInOneError`
- **Hypothèse / décision** : les erreurs de chemin et de query sont réunies dans un seul `50035`, sans celles du corps ; une erreur de conversion masque les erreurs de bornes (UR-074).
- **Procédure** : `GET /channels/$CH1/messages/abc/reactions/%F0%9F%91%8D?limit=abc`, puis la même avec `limit=0`.
- **Résultat attendu** : 400 `50035` avec `errors.message_id` et `errors.limit`, puis `errors.message_id` seul.
- **Si différent** : ajuster `ReadRouteForm`, les tests et `rest-pipeline.md` (citer UR-160).
- **Réponse** : Observé le 2026-12-27 (sonde, plan `26081f18`, une seule route) : `limit=abc` comme `limit=0` ⇒ 400 `50035` avec `errors.message_id` **seul** : l'erreur du chemin est rendue sans celles de la query. Suites : PAR-ERR-03J.

### UR-161 — Ping d'une réponse après édition du message (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M3-04D (`c58c0e8`, `43c83de`) ; numéroté UR-159 avant la fusion d'`origin/main` du 2026-12-27 (les messages de commit antérieurs gardent l'ancien numéro)
- **Concerne** : `rest.md` `PATCH /channels/{channel_id}/messages/{message_id}`, `PATCH …/messages/@original` ; `interactions.md` `callback:7` ; `gateway.md` `MESSAGE_UPDATE` ; tests `ReplyMessageTests.ModifyMessageAsync_ContentOfAReply*`, `ModifyMessageAsync_AfterAnEditThatChangedThePing_*`, `ReplyEditStateTests`, `SeedReplyTests.EditOfASeededReply_*`, `SeedReplyGatewayTests.EditMessage_ReplyWhoseTargetWasDeleted_*`, `ReplyUpdateMentionsTests`
- **Hypothèse / décision** : une réponse garde l'auteur cité et le ping demandé à sa création. Une édition du `content` sans `allowed_mentions` laisse l'auteur dans `mentions` si la création le notifiait, cible présente ou supprimée (« selon la création »). Avec `allowed_mentions`, son `replied_user` décide seul. Sans `content`, les mentions ne bougent pas. Lecture contraire de `message.mdx` : une édition sans `allowed_mentions` applique les défauts, et `replied_user` « defaults to false », donc elle ne mentionnerait **jamais** l'auteur cité ; « Allowed Mentions Object » va dans ce sens (défaut du message cible, « regardless of the allowances used when it was created » ; non tranché par PAR-INT-MENTIONS-01, qui fixe le défaut du message cible sans toucher à l'auteur cité : à observer, MP-UR161). Non retenue, avec une confiance faible : la phrase d'« Edit Message » porte sur l'analyse du contenu, et l'auteur cité vient de `message_reference`.
- **Procédure** : `probe run UR-161` (plan `4a684c0f`, après accord sur UR-169) fait 1 à 7 dans la variante où le bot se cite lui-même ; 8 et le témoin humain restent à la main. À la main : G1, `$CH1`, un humain `$U` ; le bot journalise les `MESSAGE_UPDATE`. Envoyer les corps REST exactement comme écrits (pas `ReplyAsync` de NetCord, qui ajoute `allowed_mentions` ; sonde : `KeepAllowedMentions`). Noter `mentions` après chaque appel.
  1. Création avec ping : `$U` poste `$Q1` ; le bot répond `$R1` **sans** champ `allowed_mentions`.
  2. Création sans ping : `$U` poste `$Q2` ; le bot répond `$R2` avec `{"parse":["users"],"replied_user":false}`.
  3. Cibles présentes : `PATCH $R1` puis `PATCH $R2` `{"content":"a"}`.
  4. Supprimer `$Q1` et `$Q2`, puis `PATCH $R1` et `$R2` `{"content":"b"}`.
  5. `PATCH $R2` `{"content":"c","allowed_mentions":{"parse":[],"replied_user":true}}`, puis `{"content":"d"}`. `PATCH $R1` `{"content":"c","allowed_mentions":{"parse":[]}}`, puis `{"content":"d"}`.
  6. Refaire 5 sur deux réponses neuves, avec et sans ping, dont la cible existe encore.
  7. Deux réponses neuves à bouton, `$R3` avec ping et `$R4` sans ; supprimer les cibles ; cliquer ; répondre par le callback 7 `{"content":"x"}`.
  8. Réponse neuve à bouton `$R5` : `PATCH` `{"content":"<@$U> @everyone","allowed_mentions":{"parse":[]}}` ; cliquer ; répondre par le callback 7 avec les seuls `components`.
- **Résultat attendu** : 1 ⇒ `[$U]` ; 2 ⇒ `[]`. Étapes 3 et 4, une des trois issues :

  | Issue | `$R1` (créée avec ping) | `$R2` (créée sans ping) |
  | --- | --- | --- |
  | jamais | `[]` | `[]` |
  | toujours | `[$U]` | `[$U]` |
  | selon la création (fake) | `[$U]` | `[]` |

  5 et 6 ⇒ `$R2` : `[$U]` puis `[]` ; `$R1` : `[]` puis `[$U]`. 7 ⇒ `$R3` `[$U]`, `$R4` `[]`. 8 ⇒ `mentions` `[]` et `mention_everyone` faux. Chaque `MESSAGE_UPDATE` porte les mêmes `mentions` que la réponse REST.
- **Si différent** : 1 ⇒ `[]` : la création du fake est à corriger. « Jamais » : ne plus passer l'auteur cité quand `allowed_mentions` est absent. « Toujours » : le passer dans tous les cas. Résultat différent entre 3 et 4 : exiger que la cible existe. La dernière édition explicite fait foi en 5-6 : rendre `PingsRepliedAuthor` modifiable. 7 diffère du `PATCH` : séparer la règle du callback 7. 8 recalcule : reconstruire aussi sans `content`.
- **Réponse** : _(à remplir)_

### UR-162 — Corps REST dont une chaîne n'est pas du texte Unicode (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : PAR-ERR-UTF8 (`b044293`, `e515f2b`, `4091277`, merge `ea90c4d`)
- **Concerne** : `50109` (`errors.md`), toutes les routes REST qui lisent un corps ; hypothèse E20 de `docs/technical/rest-validation.md` ; tests `InvalidUnicodeBodyTests`
- **Hypothèse / décision** : un corps qui n'est pas de l'UTF-8 valide, ou qui porte un substitut échappé sans sa paire (`"\ud800"`), est refusé en entier comme un JSON invalide : 400 `50109`. Ni les docs, ni la spec, ni fauxcord ne traitent le cas. La confiance est plus faible pour le substitut isolé : `"\ud800"` respecte la grammaire JSON, et `message.mdx` (« Discord may strip certain characters from message content, like invalid unicode characters ») rend plausible un 200 avec le caractère retiré. Un bot NetCord n'en envoie pas (NetCord écrit U+FFFD à la place).
- **Procédure** : `probe run UR-162` (plan `c3d11a05`, MP-UR162) fait 1, 2, 5 et 6 ; 3 et 4 n'y sont essayées que sur un `PATCH` de salon, ce qui ne prouve rien pour `content` : les faire par `curl`. À la main : `$CH1`, bot avec `SEND_MESSAGES`. Préparer `printf '{"content":"a\xff"}' > bad.json` et `printf '{"content":"x","\xff":1}' > badkey.json`. Chaque étape est un `curl -sS -i -X POST "https://discord.com/api/v10/channels/$CH1/messages" -H "Authorization: Bot $TOKEN"` complété par ce qui suit (sans l'en-tête `Content-Type`, `--data-binary` envoie un formulaire et l'étape ne prouve rien). Noter le statut, le `code` et le `content` rendu.
  1. `-H "Content-Type: application/json" --data-binary @bad.json`
  2. `-H "Content-Type: application/json" --data-binary @badkey.json`
  3. `-H "Content-Type: application/json" --data-binary '{"content":"a\ud800b"}'`
  4. `-H "Content-Type: application/json" --data-binary '{"content":"x","ignored":"\ud800"}'`
  5. `-F 'payload_json=<bad.json;type=application/json'`
  6. Témoin : `-H "Content-Type: application/json" --data-binary '{"content":"\ud83d\ude00"}'`
- **Résultat attendu** : 1 à 5 ⇒ 400 `50109`, aucun message créé. 6 ⇒ 200, `content` « 😀 ». Juger séparément les octets non UTF-8 (1, 2, 5) et le substitut isolé (3, 4).
- **Si différent** : si Discord accepte en retirant ou en remplaçant le caractère, faire de même dans `Rest/RestJson.cs` pour le seul cas concerné ; aligner `InvalidUnicodeBodyTests`, `errors.md` `50109`, `rest-pipeline.md` et E20.
- **Réponse** : _(à remplir)_

### UR-163 — Mentions d'un message Components V2 (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : PAR-REST-MENTIONS-V2 (`fd0e1b0`, `98373a7`, merge `123833c`)
- **Concerne** : `POST /channels/{channel_id}/messages`, `PATCH /channels/{channel_id}/messages/{message_id}` (`rest.md`), `callback:4`, `callback:7` (`interactions.md`) ; tests `ComponentsV2MentionsTests` (dont `ModifyMessageAsync_EmptyContentAloneOnAComponentsV2Message_ReadsTheStoredComponentsAgain`), `ComponentsV2MentionsInteractionTests` ; `docs/technical/state.md`, « Texte lu pour les mentions »
- **Hypothèse / décision** : `message.mdx` dit que les mentions d'un message V2 viennent du contenu de ses composants. Deux points restent supposés. (a) Seuls les Text Display mentionnent ; les libellés, placeholders et descriptions de médias ne mentionnent pas. (b) Un `PATCH` qui n'envoie que `content` vide ou `null` sur un message V2 relit les mentions dans les composants stockés, selon l'`allowed_mentions` de ce `PATCH` ou le défaut.
- **Procédure** : `$CH1`, bot avec `SEND_MESSAGES`, deux comptes humains `$A` et `$B` membres de `$G1`. Messages avec `flags: 32768`, sans `allowed_mentions` sauf indication. Noter `mentions` après chaque appel.
  1. `POST` : un Text Display `<@$A>` et une section (Text Display « texte ») dont le bouton accessoire a le libellé `<@$B>`.
  2. `POST` : une galerie dont un média a la description `<@$B>`, et une rangée avec un menu dont le placeholder et le libellé d'une option sont `<@$B>`.
  3. `POST` : un Text Display `<@$A>` avec `allowed_mentions: {"parse":[]}` ; puis `PATCH` de ce message avec `{"content":null}`.
- **Résultat attendu** : 1 ⇒ `[$A]` ; 2 ⇒ `[]` ; 3 ⇒ `[]` à la création, puis `[$A]`.
- **Si différent** : 1 ou 2 ⇒ ajouter les textes concernés à `MentionTextsOf`. 3 reste `[]` ⇒ sur un message V2, ne reconstruire qu'à l'envoi de `components`.
- **Réponse** : _(à remplir)_

### UR-164 — Sonde : mentions réelles de tes deux comptes pour UR-163 (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15F, amendement 15F de l'[ADR 0015](adr/0015-real-discord-probe-tool.md) (« Proposé »), § 1 et § 2
- **Concerne** : règle des mentions de l'outil de sonde ; MP-01J, MP-UR163
- **Hypothèse / décision** : règle de sûreté assouplie. Les quatre requêtes d'UR-163 partent avec des mentions réelles de `$Operator` et `$Second`, dans un salon temporaire, avec `SUPPRESS_NOTIFICATIONS` (un badge, pas de notification poussée d'après les docs). Jamais `@everyone`, `@here` ni un rôle. En contrepartie, l'outil refuse à l'envoi, pour tous les scénarios, tout message qui pourrait mentionner quelqu'un : fils de forum, réponses et modifications d'un message qui porte déjà une mention compris. Non observé : que le drapeau ne change pas `mentions` ; l'étape 1 le contrôle.
- **Si différent** : refuser ⇒ UR-163 reste manuel. Sans le drapeau ⇒ amendement court, deux ou trois vraies notifications sur ces comptes.
- **Réponse** : _(à remplir)_

### UR-165 — Sonde : message privé du bot vers lui-même (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15F, amendement 15F de l'ADR 0015, § 3
- **Concerne** : garde 9 du § 7 de l'ADR 0015 ; UR-003 2.b ; `POST /users/@me/channels`, `50007`
- **Hypothèse / décision** : règle assouplie pour la seule étape UR-003 2.b. Si Discord crée le salon, il est fermé au nettoyage, et la garde n'y laisse passer rien d'autre que cette fermeture.
- **Si différent** : refuser ⇒ 2.b reste un `curl` à la main.
- **Réponse** : _(à remplir)_

### UR-166 — Sonde : ID `1` admis en expulsion, ban et `bulk-ban` (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15F, amendement 15F de l'ADR 0015, § 5
- **Concerne** : garde 9 ; UR-019 19.b et 19.c, UR-132 cas 9, UR-027
- **Hypothèse / décision** : règle assouplie, générale et non par étape. `1` n'est pas un compte (UR-019 1.a, UR-003 2.a). Un ban de `1` accepté dans une guilde du bot serait levé au nettoyage. En contrepartie, la garde lit désormais `user_ids` d'un `bulk-ban`, ce qu'elle ne faisait pas.
- **Si différent** : exiger une exception nommée par étape ⇒ amendement court.
- **Réponse** : _(à remplir)_

### UR-167 — Sonde : expulsion et ban du bot ou du propriétaire, toujours à la main (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15F, amendement 15F de l'ADR 0015, § 4
- **Concerne** : UR-019 4, UR-027 4 ; `50013` ; `DELETE /guilds/{guild_id}/members/{user_id}`, `PUT /guilds/{guild_id}/bans/{user_id}` (`rest.md`, à confirmer)
- **Hypothèse / décision** : refus d'automatiser. Si Discord acceptait, le bot sortirait de `$G1` en plein run et plus aucun nettoyage ne serait possible. L'ID du bot est refusé même s'il est inscrit par erreur sous `Users:*`. Limite : l'outil ne connaît pas le propriétaire de la guilde ; `Users:Second` ne doit donc jamais être ce compte (avertissement de `doctor` prévu, MP-01J).
- **Si différent** : étape isolée en fin de scénario, coût destructif annoncé, propriétaire configuré sous sa propre clé.
- **Réponse** : _(à remplir)_

### UR-168 — Sonde : aucun jeton OAuth2 d'utilisateur, group DM créé à la main (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-05, amendement 15F de l'ADR 0015, § 6
- **Concerne** : garde 1 du § 7 de l'ADR 0015 ; UR-022, UR-027 7, UR-019 5, UR-002
- **Hypothèse / décision** : l'outil ne saisit jamais d'`access_token` d'utilisateur. Un group DM créé à la main et inscrit sous `Channels:GDM…` devient une cible, après lecture que tous ses destinataires sont des `Users:*` ou le bot ; un groupe refusé ne laisse au journal ni payload ni profil. UR-022 2 à 6 s'automatisent ainsi ; les créations de groupe (1 et 7) restent à la main.
- **Si différent** : accepter un jeton collé ⇒ nouvel amendement. Refuser le groupe configuré ⇒ UR-022 entièrement manuel.
- **Réponse** : _(à remplir)_

### UR-169 — Sonde : réponse du bot à son propre message, avec notification (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15G, amendement 15G de l'[ADR 0015](adr/0015-real-discord-probe-tool.md) (« Proposé »), § 1 et § 2
- **Concerne** : garde des mentions de l'outil de sonde ; UR-153 1.b ; MP-01V
- **Hypothèse / décision** : règle assouplie pour des étapes nommées. L'outil envoie une réponse qui notifie l'auteur cité seulement s'il a lui-même créé le message cité dans le scénario et que Discord a rendu le bot comme auteur ; sinon la requête ne part pas. Aucune mention dans le texte, salon temporaire : personne d'autre que le bot ne peut être notifié. UR-153 envoie deux requêtes (sans `allowed_mentions`, puis avec `replied_user: true`).
- **Si différent** : refuser ⇒ UR-153 1.b reste un `curl` à la main. Une seule requête ⇒ retirer 1.c de la liste.
- **Réponse** : _(à remplir)_

### UR-170 — Sonde : modification d'une réponse à autrui refusée sans `allowed_mentions` inerte (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15G, amendement 15G de l'ADR 0015, § 3
- **Concerne** : garde des mentions (complément de 15F, § 2) ; MP-01V
- **Hypothèse / décision** : règle durcie. 15F laissait passer la modification d'une réponse à un humain quand son texte ne porte pas de mention ; elle pourrait remettre l'auteur cité dans `mentions` (question d'UR-161). Elle sera refusée. Deux étapes livrées peuvent alors être `inconclusive` selon la réponse de Discord (UR-042 3.c, UR-011 4.a).
- **Si différent** : amendement court qui retire le § 3.
- **Réponse** : _(à remplir)_

### UR-171 — Sonde : UR-161 joué avec le bot comme auteur cité, témoin humain à la main (`décision`)

- **Statut** : Ouvert
- **Origine** : MP-ADR-15G, amendement 15G de l'ADR 0015, § 4
- **Concerne** : UR-161 ; MP-UR161 ; `PATCH /channels/{channel_id}/messages/{message_id}`, `callback:7`
- **Hypothèse / décision** : pas d'exception pour répondre avec notification à `$Operator` ou `$Second`. La sonde joue les étapes 1 à 7 avec des messages du bot ; elle ne tranche rien si Discord n'inscrit pas l'auteur qui se cite (UR-153 1.b le dira). Restent à la main : un témoin avec un humain (étapes 1 à 3 du point) et l'étape 8 (`@everyone` dans un texte que Discord pourrait relire).
- **Si différent** : accepter une vraie notification sur tes deux comptes ⇒ amendement court, exception aux limites d'UR-164, après les résultats d'UR-163.
- **Réponse** : _(à remplir)_

### UR-172 — API des fonctionnalités de guilde : `Seed.Guild(features:)`, `SetFeatures`, `GuildFeatures` (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-10, [ADR 0018](adr/0018-guild-features.md) (« Proposée ») § 1, § 2
- **Concerne** : `DiscordSeed.Guild`, `SeededGuild.SetFeatures`, `GuildFeatures` ; M4-REST-10
- **Hypothèse / décision** : des chaînes, comme Discord et NetCord ; aucune fonctionnalité par défaut ; deux constantes (`Community`, `News`), sans que l'une entraîne l'autre ; `SetFeatures` remplace l'ensemble et publie un `GUILD_UPDATE` s'il change. Écartés : énumération fermée, préréglage « guilde Community », `guild.EnableCommunity()`.
- **Si différent** : avant M4-REST-10 si possible ; ensuite, API publique à changer.
- **Réponse** : _(à remplir)_

### UR-173 — Seed d'un salon d'annonces ou d'un stage sans la fonctionnalité : permissif (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-10, ADR 0018 § 4 (révise l'ADR 0013 § 6)
- **Concerne** : `SeededGuild`/`SeededCategory` `AnnouncementChannel`, `StageChannel` ; `Slowmode` d'un salon d'annonces
- **Hypothèse / décision** : le seed n'exige ni n'ajoute de fonctionnalité (compatibilité, pas de `GUILD_UPDATE` caché). `Slowmode` devient accepté sur un salon d'annonces, comme sur Discord. Écartés : refuser, ajouter `NEWS`/`COMMUNITY` en silence.
- **Si différent** : exiger la fonctionnalité au seed ⇒ des tests existants cassent.
- **Réponse** : _(à remplir)_

### UR-174 — `MediaChannel` au seed (`décision`, révise UR-006)

- **Statut** : Ouvert
- **Origine** : M4-ADR-10, ADR 0018 § 3, § 4 (révise l'ADR 0013 § 6)
- **Concerne** : `SeededGuild.MediaChannel`, `SeededCategory.MediaChannel` (poignée `SeededForumChannel`) ; `POST /guilds/{guild_id}/channels` ; UR-010
- **Hypothèse / décision** : UR-006, que tu as validé le 2026-11-28, excluait le salon media du seed parce qu'il se créait par `CreateGuildChannelAsync`. Discord refuse à un bot la création du type 16 (400 `50024`), avec ou sans `COMMUNITY` et `NEWS` (UR-010), et le fake va s'aligner : le seed devient la seule façon d'en obtenir un. Le reste d'UR-006 tient, l'annuaire reste exclu.
- **Si différent** : retirer les deux méthodes ⇒ un salon media est inatteignable dans un test.
- **Réponse** : _(à remplir)_

### UR-175 — Création des types 5, 13 et 16 par le bot refusée sans la fonctionnalité (`décision`, révise UR-066 et UR-007, décision 3)

- **Statut** : Ouvert
- **Origine** : M4-ADR-10, ADR 0018 § 3, § 5 ; UR-010
- **Concerne** : `POST /guilds/{guild_id}/channels`, `PATCH /channels/{channel_id}` ; E19 ; M4-REST-10
- **Hypothèse / décision** : aligné sur l'observé. Changement de comportement : un test dont le bot crée un salon d'annonces ou un stage doit ajouter `features:` à sa guilde ; un salon media se prépare par le seed.
- **Si différent** : garder la création permissive ⇒ un bot passe ses tests puis échoue sur Discord.
- **Réponse** : _(à remplir)_

### UR-176 — `NEWS` et `COMMUNITY` séparées, rang des refus, ce qui ouvre un salon media (`test-manuel`, complète UR-010)

- **Statut** : Ouvert
- **Origine** : M4-ADR-10, ADR 0018 ; hypothèses F1 à F4 de `docs/technical/rest-validation.md`
- **Concerne** : `POST /guilds/{guild_id}/channels`, `PATCH /channels/{channel_id}` ; `50035`, `50024` ; M4-REST-10
- **Hypothèse / décision** : `NEWS` seule ouvre le type 5, `COMMUNITY` seule le type 13 (docs ; la sonde ne les a vues qu'ensemble).
- **Procédure** : 1. désactiver la communauté de `$G1` et lire `features` ; s'il reste `NEWS` sans `COMMUNITY`, rejouer `POST` type 5, `POST` type 13 et `PATCH` 0 → 5. 2. Guilde sans `NEWS` : `POST` `{"name":"","type":5}`, puis `{"name":"x","type":5,"parent_id":"1"}`. 3. `POST` `{"name":"","type":13}`. 4. Relever les `features` d'une guilde où un salon media existe.
- **Résultat attendu (fake)** : 1 ⇒ type 5 : 201, type 13 : 400 `50024` ; 2 ⇒ `name` seul, puis `type` seul ; 3 ⇒ `name` seul.
- **Si différent** : changer la fonctionnalité lue par `CanCreate`/`CanBecome`, ou le rang du refus.
- **Réponse** : _(à remplir)_

### UR-177 — Fonctionnalités de guilde encore sans effet (`info`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-10, ADR 0018 § 6
- **Concerne** : `ROLE_ICONS`, `ENHANCED_ROLE_COLORS`, `DISCOVERABLE`, stickers Lottie, `features` de `PATCH /guilds/{guild_id}`
- **Hypothèse / décision** : étiquettes gardées et rendues, sans effet, jusqu'à M4-REST-10C et 10D (`50074` est livré par M4-REST-10B, UR-237) ; le Lottie reste refusé par REST. Les paliers de boost ne sont pas planifiés.
- **Réponse** : _(à remplir)_

### UR-178 — `CHANNEL_UPDATE` de la catégorie : cas non observés (`test-manuel`, complète UR-009)

- **Statut** : Ouvert
- **Origine** : M3-03C ; suite d'UR-009, étape 4
- **Concerne** : `gateway.md` `CHANNEL_UPDATE` ; `rest.md` `PATCH /channels/{channel_id}`, `PATCH /guilds/{guild_id}/channels`, `POST /guilds/{guild_id}/channels` ; tests `State/ChannelUpdateStateTests.cs`
- **Hypothèse / décision** : seule la catégorie qu'un salon rejoint par `PATCH /channels/{channel_id}` est annoncée (observé, UR-009). Rien pour l'ancienne catégorie, la sortie, le parent inchangé, le lot de positions ni la création.
- **Procédure** : bot connecté avec l'intent `GUILDS`, catégories A et B, salon texte T ; noter les dispatchs et leur ordre.
  1. `PATCH /channels/T` `{"parent_id":"A"}`, puis la même requête une seconde fois.
  2. `PATCH /channels/T` `{"parent_id":"B"}`.
  3. `PATCH /channels/T` `{"parent_id":null}`.
  4. `PATCH /guilds/$G1/channels` `[{"id":"T","parent_id":"A"}]`.
  5. `POST /guilds/$G1/channels` `{"name":"x","parent_id":"A"}`.
- **Résultat attendu** : 1 ⇒ T puis A, puis T seul ; 2 ⇒ T puis B, rien pour A ; 3 ⇒ T seul ; 4 ⇒ T seul ; 5 ⇒ un `CHANNEL_CREATE`, aucun `CHANNEL_UPDATE`.
- **Si différent** : `UpdateChannel`, `UpdateChannelPositions` ou `CreateGuildChannel`, tests et matrices.
- **Réponse** : _(à remplir)_

### UR-179 — Refus d'un sticker à l'envoi : `50081` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-03E (`b4b9ccd`)
- **Concerne** : `POST /channels/{channel_id}/messages`, `50081` ; `StickerMessageTests.SendMessageAsync_StickerTheMessageCannotTake_Is50081AndWritesNothing`, `…_InvalidStickerAndAnotherRefusal_AnswersTheOtherOne`, `…_RepeatedStickerId_KeepsEachOccurrence`
- **Hypothèse / décision** : 400 `50081` pour un ID inconnu, d'une autre guilde, non `available`, ou en DM ; un ID répété est accepté ; une réponse à un message inconnu passe avant. Les docs disent seulement « stickers in the server » et donnent le code. Les stickers standard (packs), absents du fake, reçoivent aussi `50081`.
- **Procédure** : `POST /channels/{id}/messages` avec `sticker_ids` : (1) un ID inventé ; (2) un sticker d'une autre guilde du bot ; (3) un sticker indisponible, si la guilde en a un ; (4) un sticker de guilde en DM ; (5) deux fois le même ID ; (6) un ID inventé avec une réponse à un message inconnu ; (7) un ID lu dans `GET /sticker-packs`.
- **Résultat attendu** : 1 à 4 ⇒ 400 `50081`, aucun message ; 5 ⇒ 200, deux `sticker_items` ; 6 ⇒ `50035` à `message_reference` ; 7 ⇒ `50081` dans le fake, inconnu chez Discord.
- **Si différent** : `ResolveMessageStickers`, tests, `errors.md`, `rest.md`.
- **Réponse** : _(à remplir)_

### UR-180 — Stickers à l'édition et après suppression : `50080` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-REST-03E (`b4b9ccd`, `88ba06c`) ; choix de `50080` plutôt qu'une édition ignorée : orchestrateur, sur avis de la revue
- **Concerne** : `PATCH /channels/{channel_id}/messages/{message_id}`, `callback:7`, `50080`, `50006`, `50035`, `50005` ; `StickerMessageTests` (`SendRequest_Patch…`, `GetMessageAsync_StickerRenamedThenDeleted_StillShowsItAsItWasSent`)
- **Hypothèse / décision** : une édition n'ajoute ni ne remplace de sticker. Une autre liste non vide ⇒ 400 `50080` ; la même liste (mêmes ID, même ordre) est sans effet ; `[]` ou `null` retire. Le message garde l'`id`, le nom et le format copiés à l'envoi. Le code est documenté ; son emploi, son statut et son rang ne le sont pas.
- **Procédure** : stickers S1 et S2 de la guilde, requêtes `curl` (NetCord n'a pas `sticker_ids` à l'édition). Envoyer A (texte et S1), B (texte seul), C (S1 seul), D (texte et S2).
  1. `PATCH` A `sticker_ids: [S2]`, puis relire.
  2. `PATCH` A `sticker_ids: [S1]`.
  3. `PATCH` B `sticker_ids: [S1]`.
  4. `PATCH` A `flags: 32768`, `content: null` et un composant texte, sans `sticker_ids`.
  5. `PATCH` A `sticker_ids: []`, puis relire.
  6. `PATCH` C `sticker_ids: []`.
  7. Renommer S2 et relire D ; supprimer S2 et relire D ; `PATCH` D `sticker_ids: [S2]`.
- **Résultat attendu** : 1 ⇒ 400 `50080`, A inchangé, aucun `MESSAGE_UPDATE` ; 2 ⇒ 200, S1 gardé ; 3 ⇒ 400 `50080` ; 4 ⇒ 400 `50035` à `sticker_ids` ; 5 ⇒ 200, `sticker_items` absent ; 6 ⇒ 400 `50006` ; 7 ⇒ ancien nom rendu à chaque relecture, puis 200.
- **Si différent** : `EditMessage` (`FakeDiscordState.Messages.cs`), copie des stickers, tests, `rest.md`, `errors.md`, `rest-validation.md`.
- **Réponse** : _(à remplir)_

### UR-181 — Commande de point d'entrée (Activities) : hors périmètre (`décision`)

- **Statut** : Ouvert
- **Origine** : PAR-INT-01 (`2cf3c815`, `71951c66`) ; ADR 0007 § 3
- **Concerne** : `interactions.md` `interaction:2/primary_entry_point`, `services:application-commands`
- **Hypothèse / décision** : la ligne passe de ⬜ à ➖. Cette commande est réservée aux applications qui ont une Activity, un non-objectif de `vision.md`, et l'ADR 0007 exclut une requête publique pour elle. NetCord expose pourtant `EntryPointCommandInteraction`, et avec `APP_HANDLER` l'application reçoit l'interaction et peut y répondre par un message : ce cas est écarté par choix de périmètre, pas faute de support.
- **Si différent** : ligne remise à ⬜, amendement de l'ADR 0007 et requête publique à concevoir.
- **Réponse** : _(à remplir)_

### UR-182 — API des permissions d'un rôle par le seed (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04P, ADR 0004, amendement 04P
- **Concerne** : `SeededRoleOptions`, `SeededGuild.Role`, `SeededGuild.SetRolePermissions`
- **Hypothèse / décision** : type d'options à quatre réglages (`Permissions`, `Color`, `Hoist`, `Mentionable`) plutôt qu'un paramètre `permissions` ; sans option, aucune permission, comme aujourd'hui ; geste `SetRolePermissions` valable pour `@everyone` (`guild.Id`), ce qui revient sur 04G ; ni bits ni hiérarchie contrôlés ; compatibilité de source seulement.
- **Si différent** : garder `Permissions` seul, ou retirer le geste si la création suffit.
- **Réponse** : _(à remplir)_ — si validé tel quel : M1-ADR-04P-ACC.

### UR-183 — API des stickers d'un message seedé (`décision`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04Q, ADR 0004, amendement 04Q
- **Concerne** : `SeededMessageOptions.StickerIds`
- **Hypothèse / décision** : propriété plutôt que geste ; trois stickers au plus (`ArgumentException`) ; règle selon l'auteur : le bot suit la route REST, un tiers peut envoyer tout sticker disponible du fake, salon privé compris ; sticker refusé ⇒ `InvalidOperationException` ; incompatible avec `ComponentsV2`.
- **Si différent** : règle de la route pour tous, sans changement d'état, mais sans aucun sticker en salon privé.
- **Réponse** : _(à remplir)_ — si validé tel quel : M1-ADR-04P-ACC.

### UR-184 — Sticker d'un tiers hors de la guilde du salon (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M1-ADR-04Q, ADR 0004, amendement 04Q
- **Concerne** : `gateway.md` `MESSAGE_CREATE` ; tests `SeedMessageStickersGatewayTests` (M1-06G)
- **Hypothèse / décision** : un utilisateur peut envoyer un sticker d'une autre guilde, ou un sticker de guilde en DM, et le bot le reçoit en `sticker_items` (`id`, `name`, `format_type`) comme un sticker de la guilde. Les docs de l'API n'en disent rien.
- **Procédure** : manuelle (la sonde n'emploie jamais de jeton d'utilisateur), avec un compte abonné Nitro et un bot qui journalise ses dispatchs :
  1. envoyer un sticker de la guilde A dans un salon de `$G1`, où se trouve le bot ;
  2. envoyer le même sticker en DM au bot ;
  3. relever les deux `MESSAGE_CREATE`.
- **Résultat attendu** : `sticker_items` présent dans les deux cas, sans autre champ.
- **Si différent** : règle « auteur tiers » de `ResolveMessageStickers`, ou projection du message.
- **Réponse** : _(à remplir)_

### UR-185 — Erratum E-002 du contrat OpenAPI (`décision`, sur le modèle d'UR-012)

- **Statut** : Ouvert
- **Origine** : PAR-REST-13 (`d502f110`)
- **Concerne** : `tests/Enx.NetCord.Testing.Conformance/Contract/extract-openapi-contract.py`, `ContractInfrastructureTests` ; les 12 lignes « Schema drift @1d9e9cc » de `rest.md`
- **Hypothèse / décision** : dans la spec de Discord, `CollapsibleComponentResponse` et `OverflowMenuComponentResponse` ne déclarent que `id` ; ils correspondent donc à tout composant et chaque `oneOf` qui les liste échoue. Le contrat de test leur ajoute leur `type` obligatoire (24 et 25, documentés dans `components/reference.mdx`). Le script échoue dès que la spec change ces schémas, pour qu'on retire l'erratum. Rien n'est signalé à Discord.
- **Si différent** : garder l'ancien pin, ou signaler le défaut en amont.
- **Réponse** : _(à remplir)_

### UR-186 — Webhooks : refus des routes (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-REST-02 (`50ea038`, `fb71adc`)
- **Concerne** : `rest.md`, routes de webhooks ; `errors.md` `30007`, `220001` à `220003`, `10015`, `50027`, `50003`, `50024`, `50035` ; tests `Rest/Webhooks/*`, `WebhooksConformanceTests`
- **Hypothèse** : `30007` et `220001` à `220003` en 400 ; webhook inconnu ⇒ 404 `10015`, jugé avant un jeton faux ⇒ 401 `50027` ; nom contenant « clyde » ou « discord » ⇒ `50035` `USERNAME_INVALID_CONTAINS` ; salon privé ⇒ `50003`, catégorie ⇒ `50024` ; déplacement vers une autre guilde ⇒ `10003` ; `channel_id: null` ignoré ; `…/messages/@original` d'un webhook entrant ⇒ `10008`.
- **Procédure** (G1, bot avec `MANAGE_WEBHOOKS`) :
  1. créer 16 webhooks dans `$CH1` ;
  2. `POST /webhooks/{id}/{faux jeton}`, puis avec un `{id}` inconnu ;
  3. créer un webhook nommé « discord bot », puis « clyde » ;
  4. exécuter un webhook de forum sans fil, puis avec `thread_id` et `thread_name` ensemble ; exécuter celui de `$CH1` avec `thread_name` ;
  5. `POST /channels/{catégorie}/webhooks`, puis sur un DM du bot ;
  6. `PATCH /webhooks/{id}` avec le `channel_id` d'une autre guilde du bot, puis `{"channel_id": null}` ;
  7. `GET /webhooks/{id}/{jeton}/messages/@original`.
- **Résultat attendu** : les statuts et codes ci-dessus ; 6, second cas ⇒ 200 sans déplacement.
- **Si différent** : `DiscordError`, ordre des contrôles de `FakeDiscordState.Webhooks.cs`, tests et matrices.
- **Réponse** : _(à remplir)_

### UR-187 — Webhooks : comportement des messages (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-REST-02 (`50ea038`, `c7d7a18`)
- **Concerne** : `rest.md`, exécution et messages d'un webhook, `POST`/`GET …/messages` ; `gateway.md` `message-content`, `MESSAGE_CREATE`, `MESSAGE_REACTION_ADD` ; tests `ExecuteWebhookTests`, `WebhookMessageRouteTests`, `MessageContentTests`, `ReactionDispatchTests`
- **Hypothèse** : auteur avec `discriminator` « 0000 » et hash d'avatar tiré de `avatar_url` ; contenu lisible sans `MESSAGE_CONTENT` par l'application qui possède le webhook ; répondre à ce message ne notifie personne ; `MESSAGE_REACTION_ADD` sans `message_author_id` ; un fichier fait répondre 200 même sans `wait` ; les webhooks restent quand le bot quitte la guilde.
- **Procédure** (G1, bot connecté **sans** l'intent `MESSAGE_CONTENT`, qui journalise ses dispatchs) :
  1. exécuter son webhook avec `wait=true` et `avatar_url`, relire le message par `GET`, relever le `MESSAGE_CREATE` ;
  2. y répondre avec le bot, relever `mentions` ;
  3. y réagir, relever le `MESSAGE_REACTION_ADD` ;
  4. exécuter avec un fichier, sans `wait` (facultatif : documenté depuis `webhook.mdx` @391bea7, `wait` vaut alors `true`) ;
  5. retirer le bot de la guilde, le réinviter, lister les webhooks ;
  6. (intent `GUILD_WEBHOOKS`) supprimer le salon d'un webhook, relever les dispatchs (`WEBHOOKS_UPDATE` ou non) ;
  7. (ajout M3-03G, même intent) déplacer un webhook de `$CH1` vers un autre salon de `$G1` par `PATCH` `channel_id`,
     relever les events et leur ordre ;
  8. (ajout M3-03G, même intent) renvoyer le même `name` par `PATCH`, relever s'il y a un event.
- **Résultat attendu** : les comportements ci-dessus ; 6 ⇒ `CHANNEL_DELETE` sans `WEBHOOKS_UPDATE` ; 7 ⇒ deux
  `WEBHOOKS_UPDATE`, l'ancien salon puis le nouveau ; 8 ⇒ un `WEBHOOKS_UPDATE`.
- **Si différent** : `MessageContentAccess`, `UserWire.ToWebhookAuthor`, `FakeDiscordState.{Messages,Reactions,Channels}.cs` et leurs tests ; 6 à 8 : `ApplyWebhookChangeUnderLock` (`FakeDiscordState.Webhooks.cs`), `WebhookDispatchTests`, `WebhookResourceRouteTests`, ligne `WEBHOOKS_UPDATE` de `gateway.md`.
- **Réponse** : _(à remplir)_

### UR-188 — Permissions : le bot d'une guilde seedée est administrateur par défaut (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-19, [ADR 0019](adr/0019-permissions.md) § 3
- **Concerne** : `Seed.Guild`, `SeededGuild.BotRoleId` ; toute route soumise à une permission
- **Hypothèse / décision** : les permissions sont toujours appliquées au bot, et `Seed.Guild` crée son rôle géré avec `ADMINISTRATOR`. `botPermissions:` (sixième paramètre, nommé) choisit ce que ce rôle donne ; `0` ne crée aucun rôle. Effets par défaut : permissions rendues du bot, un rôle de plus (une des 250 places) et un ID de plus par guilde, et le seed ne peut plus mettre le bot en timeout tant qu'il est administrateur.
- **Alternatives** : bot limité à `@everyone` (87 fichiers de tests du dépôt à reprendre, d'après l'architecte) ; interrupteur dans `FakeDiscordOptions` ; classe `SeededGuildOptions`, que l'ADR 0018 annonçait pour un sixième réglage.
- **Si différent** : à dire de préférence avant M4-REST-05A, qui migre les tests sur ce défaut.
- **Réponse** : _(à remplir)_ — UR-188 à UR-191 validés tels quels : M4-ADR-19-ACC.

### UR-189 — Permissions : rang du rôle du bot, et rôle jamais retiré par le seed (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-19, ADR 0019 § 3 et § 4
- **Concerne** : `SeededRoleOptions.AboveBot`, `guild.SetMemberRoles`
- **Hypothèse / décision** : (1) le rôle du bot naît en position 249, au-dessus de tout rôle seedé, sauf ceux marqués `AboveBot` ; Discord crée tout rôle en position 1. (2) `guild.SetMemberRoles` sur le bot conserve toujours son rôle géré (arbitrage de l'orchestrateur) : on restreint le bot par `botPermissions` ou `SetRolePermissions(BotRoleId, …)`.
- **Alternatives** : (1) position 1, ou hisser le rôle à chaque création ; (2) la liste remplace tout, et le bot perd ses permissions sans que le test l'ait écrit.
- **Réponse** : _(à remplir)_

### UR-190 — Permissions : API de seed des overwrites (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-19, ADR 0019 § 6
- **Concerne** : poignées de salon et de catégorie (M4-REST-05C)
- **Hypothèse / décision** : `SetPermissionOverwrite(targetId, allow, deny)` remplace l'overwrite de la cible, `RemovePermissionOverwrite(targetId)` le retire ; le type de cible (rôle ou membre) est déduit de l'ID.
- **Alternatives** : `PermissionOverwriteProperties` de NetCord ; option à la création du salon ; `Allow` et `Deny` séparés.
- **Réponse** : _(à remplir)_

### UR-191 — Permissions : `USE_EXTERNAL_APPS` par défaut, obfuscation Gateway reportée (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-19, ADR 0019 § 3 et § 7
- **Concerne** : `DefaultEveryonePermissions` ; `gateway.md` `CHANNEL_*`, `GUILD_CREATE`
- **Hypothèse / décision** : (1) `@everyone` d'une guilde seedée reçoit `USE_EXTERNAL_APPS` : `1071698660929` devient `1126971605503553`, même avec `botPermissions: 0`. (2) L'obfuscation Gateway est venue dans un lot à part, M4-REST-05E (livré, UR-214) ; plus rien à décider sur ce point.
- **Alternatives** : (1) attendre le relevé d'une guilde neuve (UR-194, 4), ce qui bloque M2-13E ; (2) livrer l'obfuscation avec les lots REST.
- **Réponse** : _(à remplir)_

### UR-192 — Permissions : ordre et codes des refus (`test-manuel`, complète UR-019, UR-024, UR-027, UR-030)

- **Statut** : Ouvert
- **Origine** : M4-ADR-19, ADR 0019 § 2 et § 4 ; hypothèses H1 à H4, H9, H16 à H20 de [`rest-validation.md`](technical/rest-validation.md)
- **Concerne** : `errors.md` `50013`, `50001`, `10011` ; lignes de `rest.md` des routes citées
- **Hypothèse** : la permission de la route suit l'accès (avant le corps sous `/channels` et sur la guilde elle-même, après lui sur ses sous-ressources) et précède l'existence de la cible ; la hiérarchie la suit. Tout refus est un 403, sauf la hiérarchie du lot de positions de rôles (400, observé).
- **Procédure** (G1, bot **sans** `ADMINISTRATOR`, permissions ajustées à chaque étape) :
  1. sans `MANAGE_CHANNELS` : `PATCH /channels/$CH1` `{"rate_limit_per_user":-1}` ;
  2. sans `MANAGE_ROLES` : `POST /guilds/$G1/roles` `{"color":-1}` ;
  3. sans `KICK_MEMBERS` : `DELETE /guilds/$G1/members/<inexistant>` ;
  4. avec `KICK_MEMBERS` : expulser un membre de rôle supérieur, le propriétaire, puis le bot (à la main, UR-167) ;
  5. sans `SEND_MESSAGES` : `POST /channels/$CH1/typing` ;
  6. `PATCH /guilds/$G1/roles` avec `[{<inconnu>, 1}, {<rôle au-dessus du bot>, 2}]`, puis dans l'ordre inverse ;
  7. sans `MANAGE_ROLES` : le même lot avec un seul rôle connu ;
  8. `PATCH /guilds/$G1/channels` : `position` seule sur un salon que le bot ne voit pas, avec puis sans `MANAGE_CHANNELS` ; `lock_permissions` sans `MANAGE_ROLES` ;
  9. ajouter à un rôle un bit que le bot n'a pas ; `PUT /channels/$CH1/permissions/<rôle>` avec `MANAGE_ROLES` dans `allow` (le même `PUT` quand le bot a déjà un overwrite `MANAGE_ROLES` dans le salon : voir UR-209, étape 3) ;
  10. sans `CREATE_INSTANT_INVITE` : `PUT /guilds/$G1/members/<id>` avec un `access_token` invalide ;
  11. salon vocal vu sans `CONNECT` : `GET /guilds/$G1/channels`, `GET /channels/<vocal>`, `GET /channels/<vocal>/messages` ;
  12. sans `MANAGE_WEBHOOKS` : `PATCH`, `DELETE` puis `GET /webhooks/<webhook du bot>` ;
  13. avec `MANAGE_WEBHOOKS` dans le salon d'origine seulement : `PATCH /webhooks/<id>` avec un autre `channel_id`.
- **Résultat attendu** : 1 ⇒ 403 `50013` (pas `50035`) ; 2 ⇒ 400 `50035` ; 3 ⇒ 403 `50013` ; 4 ⇒ 403 `50013` trois fois ; 5 ⇒ 403 `50013` ; 6 ⇒ 404 `10011`, puis 400 `50013` ; 7 ⇒ 403 `50013` ; 8 ⇒ 204, puis 403 `50013` deux fois ; 9 ⇒ 403 `50013` deux fois ; 10 ⇒ 403 `50013` ; 11 ⇒ salon listé, puis 403 `50001` deux fois ; 12 ⇒ 403 `50013` deux fois, puis 200 ; 13 ⇒ 403 `50013`.
- **Si différent** : une ligne de la table des permissions de `rest-validation.md`, le code du lot concerné et ses tests.
- **Réponse** : _(à remplir)_

### UR-193 — Permissions : rôle géré du bot et overwrites (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-19, ADR 0019 § 3 à § 5 ; hypothèses H5 à H7, H10, H12, H15
- **Concerne** : `rest.md` `PUT`/`DELETE /channels/{channel_id}/permissions/{overwrite_id}`, routes de rôles ; `gateway.md` `CHANNEL_UPDATE`, `GUILD_ROLE_*` ; `errors.md` `10009`, `30060`
- **Hypothèse** : résultats ci-dessous.
- **Procédure** (G1, bot avec `MANAGE_ROLES` et `MANAGE_CHANNELS`) :
  1. inviter un bot avec `permissions=8`, un autre avec `permissions=0` ; `GET /guilds/$G1/roles` ; relever l'objet `tags` complet (le fake n'y met que `bot_id` ; y a-t-il un `integration_id` ?) ;
  2. supprimer, donner puis retirer le rôle géré par REST ; le donner aussi au bot, qui l'a déjà (le fake refuse même quand rien ne changerait) ;
  3. `PUT /channels/$CH1/permissions/<id>` : rôle inexistant, utilisateur inexistant, puis non-membre ;
  4. `DELETE` d'un overwrite absent ;
  5. créer un salon dans une catégorie qui a un overwrite, sans `permission_overwrites`, puis modifier celui de la catégorie ;
  6. supprimer un rôle porté par un membre et par un overwrite, relever l'ordre des events.
- **Résultat attendu** : 1 ⇒ un rôle `managed` au nom du bot avec `tags.bot_id`, aucun pour `permissions=0` ; 2 ⇒ 403 `50013` ; 3 ⇒ 404 `10011`, 404 `10013`, 204 ; 4 ⇒ 404 `10009` ; 5 ⇒ l'enfant copie la liste puis la suit, avec un `CHANNEL_UPDATE` ; 6 ⇒ `GUILD_MEMBER_UPDATE`, `CHANNEL_UPDATE`, `GUILD_ROLE_DELETE`.
- **Si différent** : lots M4-REST-05A et 05C, leurs tests et les lignes citées.
- **Réponse** : _(à remplir)_

### UR-194 — Permissions : valeurs rendues (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-19, ADR 0019 § 1 ; hypothèses H8, H11, H14 ; M2-13E dépend de l'étape 4
- **Concerne** : `interactions.md` `field:app_permissions` ; `rest.md` `GET /users/@me/guilds`
- **Hypothèse** : résultats ci-dessous.
- **Procédure** :
  1. mettre un membre en timeout, lire `member.permissions` d'une interaction qu'il déclenche (un message à bouton posté avant, si l'interaction lui reste possible) ;
  2. `GET /users/@me/guilds` pour un bot administrateur : `permissions` ;
  3. mettre le bot en timeout (à la main), puis `POST /channels/$CH1/messages` ;
  4. créer une guilde neuve, lire `permissions` du rôle `@everyone`.
- **Résultat attendu** : 1 ⇒ au plus `VIEW_CHANNEL` et `READ_MESSAGE_HISTORY` ; 2 ⇒ tous les bits ; 3 ⇒ 403 `50013` ; 4 ⇒ à comparer à `1126971605503553`, qui n'a ni `SEND_POLLS`, ni `PIN_MESSAGES`, ni `CREATE_GUILD_EXPRESSIONS`.
- **Si différent** : `FakeDiscordState.Permissions.cs`, `DefaultEveryonePermissions` et leurs tests.
- **Réponse** : _(à remplir)_

### UR-195 — Refus de structure des composants d'un modal (`test-manuel`, complète UR-098 et UR-041)

- **Statut** : Ouvert (refus branchés au callback 9 par PAR-INT-05B ; tests `ModalComponentValidationTests`)
- **Origine** : PAR-INT-05A (`6440835`)
- **Concerne** : `callback:9`, `component:validation`, `component:4`, `component:18`, `component:19`, `50035` ; tests `ComponentValidationTests` ; [`rest-validation.md`](technical/rest-validation.md), « Hypothèses des composants d'un modal »
- **Hypothèse** : les règles viennent de la spec et des docs, mais plusieurs codes de champ et messages sont supposés (tableau de `rest-validation.md`). Le `label` d'un champ de texte placé dans un `Label` est refusé d'après `change-log.mdx` (25/08/2025, « not allowed »), alors que la référence le dit seulement « deprecated » et que la spec l'admet.
- **Procédure** : avec le bot de test, une commande slash par essai, répondre par un callback 9 qui n'a qu'un défaut :
  1. champ de texte avec `label` dans un `Label` ;
  2. menu avec `disabled: true` ;
  3. menu, puis téléversement de fichier, avec `min_values: 0` sans `required` ;
  4. deux `custom_id` identiques, puis deux `id` identiques ;
  5. deux textes (type 10) totalisant 4001 caractères ;
  6. menu d'utilisateurs avec une valeur par défaut `type: "role"` ;
  7. `file_types: ["pdf"]`, puis `[".pdf", ".PDF"]`, puis `["Image"]` ;
  8. cas que le fake accepte : `min_length` > `max_length` ; deux `default` dans un groupe radio ; `min_values` > `max_values` pour un téléversement, puis pour un groupe de cases ; rangée de deux, puis de cinq champs de texte.

  Relever le statut, le `code` et `errors.data.components…` (chemin, code, message) ; pour l'étape 8, noter aussi si le modal s'ouvre et se soumet.
- **Résultat attendu** : 1 à 7 ⇒ 400 `50035` avec les codes du tableau ; 8 ⇒ 204, modal affiché.
- **Si différent** : aligner `ComponentValidation.Modals.cs`, ses tests et `rest-validation.md`.
- **Réponse** : _(à remplir)_

### UR-196 — Emoji personnalisé d'un composant désigné par son seul `id` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : relecture de PAR-INT-05A ; correction : PAR-INT-10
- **Concerne** : `component:2`, `component:3`, `component:validation`, `50035` ; `ComponentEmojiTests`, `ComponentValidationTests`
- **Hypothèse / décision** : la spec déclare `name` requis dans l'emoji d'un composant (`ComponentEmojiForRequest`), mais `EmojiProperties.Custom(id)` de NetCord n'écrit que `{"id":…}` : c'est la façon normale d'employer un emoji personnalisé. Le fake le refusait (`BASE_TYPE_REQUIRED`) ; PAR-INT-10 le fait accepter, un emoji sans `id` ni `name` restant refusé. Rendu supposé : le nom de l'emoji à l'envoi (un renommage ne le change pas), et `animated` s'il est vrai. Un `id` inconnu est accepté, comme il l'était déjà avec un `name`, et rendu avec `name` `""` : aucune source ne dit que Discord le refuse.
- **Procédure** (G1, un emoji personnalisé `$E` de la guilde) : `POST /channels/$CH1/messages` avec
  1. un bouton `"emoji":{"id":"$E"}` ;
  2. un menu de chaînes dont une option porte `"emoji":{"id":"$E"}` ;
  3. un bouton avec l'`id` d'un emoji inexistant ;
  4. un bouton `"emoji":{}` ;
  5. un bouton avec l'`id` d'un emoji **animé** ;
  6. renommer `$E`, puis relire le message de 1 ;
  7. un bouton `"emoji":{"id":"$E","name":"autre"}`, où `name` n'est pas le vrai nom.

  Relever le statut, l'arbre `errors`, puis l'`emoji` rendu par `GET`.
- **Résultat attendu (fake)** : 1 et 2 ⇒ 200, avec l'`id` et le nom de l'emoji ; 3 ⇒ 200, `name` `""` (à surveiller : Discord pourrait répondre 400 `50035`) ; 4 ⇒ 400 `50035` ; 5 ⇒ `animated: true` ; 6 ⇒ ancien nom ; 7 ⇒ 200, nom envoyé gardé.
- **Si différent** : `ComponentValidation.ReadEmoji`, `MessageComponents` et leurs tests.
- **Réponse** : _(à remplir)_

### UR-197 — Commandes `nsfw` : administrateur, group DM et DM entre utilisateurs (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-11B (`d97ce4b`)
- **Concerne** : `interaction:2/chat_input`, `interaction:2/user`, `interaction:2/message` ; `CommandVisibilityTests` ; « Hypothèses » d'[`interactions.md`](technical/interactions.md)
- **Hypothèse** : en guilde, une commande `nsfw` exige un salon `nsfw`, même pour un administrateur ; elle est admise dans un group DM et dans un DM entre deux utilisateurs.
- **Procédure** : enregistrer une commande globale `nsfw`, ouverte aux deux installations et aux trois contextes. Activer dans le client l'accès aux commandes réservées aux adultes, puis chercher la commande dans le sélecteur : 1. en administrateur, dans un salon ordinaire ; 2. dans un salon `nsfw` ; 3. dans un group DM ; 4. dans un DM entre deux utilisateurs.
- **Résultat attendu** : 1 absente ; 2, 3 et 4 présente.
- **Si différent** : `State/FakeDiscordState.CommandVisibility.cs` et ses tests.
- **Réponse** : _(à remplir)_

### UR-198 — Permissions de commandes : installation, homonymes, timeout (`test-manuel`, complète UR-102)

- **Statut** : Ouvert
- **Origine** : M2-11B (`d97ce4b`)
- **Concerne** : `interaction:2/*`, `interaction:4`, `services:application-commands` ; `CommandVisibilityTests`
- **Hypothèse** : `default_member_permissions` vaut aussi dans une guilde où l'application n'est pas installée ; une installation par l'utilisateur ne contourne pas un refus de la guilde ; une commande de guilde cachée ne laisse pas voir la globale de même nom ; un membre en timeout n'a plus aucune commande d'une application installée dans la guilde (M2-11C : le timeout retire `USE_APPLICATION_COMMANDS`), mais garde celles d'une application installée par lui seulement.
- **Procédure**, avec un membre ordinaire qui a installé l'application ; relever si le sélecteur propose la commande :
  1. commande globale `default_member_permissions: "0"`, dans une guilde sans l'application ;
  2. commande refusée à `@everyone` (Paramètres du serveur > Intégrations), dans une guilde qui a l'application ;
  3. commande de guilde à `"0"`, de même nom qu'une globale ouverte à tous ;
  4. commande sans permission requise, pendant un timeout : dans une guilde qui a l'application, puis dans une guilde qui ne l'a pas.
- **Résultat attendu** : 1, 2 et 3 absente ; 4 absente, puis présente.
- **Si différent** : `State/FakeDiscordState.CommandVisibility.cs` et ses tests.
- **Réponse** : _(à remplir)_

### UR-199 — Éphémère forcé d'une application installée par l'utilisateur (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-13E (`d93eacf`)
- **Concerne** : `rule:ephemeral`, `callback:4`, `callback:5` ; `ForcedEphemeralTests`
- **Hypothèse** : dans une guilde sans l'application, la réponse et les followups sont éphémères si l'invocateur n'a pas `USE_EXTERNAL_APPS` ou `SEND_MESSAGES`, sans erreur ; pour un composant, c'est celui qui clique qui est jugé ; le jugement est figé à la création de l'interaction ; un membre en timeout est concerné.
- **Procédure** (guilde sans l'application, le bot répond sans drapeau éphémère) ; relever `flags` du message, ou l'erreur :
  1. invocateur sans `SEND_MESSAGES`, avec une commande slash ou `MESSAGE` (`USER` est refusée, UR-211) ;
  2. invocateur en timeout, de même ;
  3. un membre sans `USE_EXTERNAL_APPS` clique sur un bouton d'un message public de l'application, qui répond par un message ;
  4. rendre `USE_EXTERNAL_APPS` à l'invocateur entre la réponse et un followup.
- **Résultat attendu** : drapeau 64 dans les quatre cas.
- **Si différent** : règle d'éphémère forcé de l'état, `ForcedEphemeralTests`.
- **Réponse** : _(à remplir)_

### UR-200 — Permissions des réactions et des webhooks : cas limites (`test-manuel`, complète UR-077 et UR-192)

- **Statut** : Ouvert
- **Origine** : M4-REST-05D (`f42e604`) ; ADR 0019
- **Concerne** : routes de réactions, `/channels/{channel_id}/webhooks`, `/webhooks/{webhook_id}` ; `50013`, `50001`, `10014`, `50024` ; `ReactionPermissionTests`
- **Hypothèse** : une réaction nouvelle avec un emoji externe exige `USE_EXTERNAL_EMOJIS`, une réaction rejointe ne l'exige pas ; un emoji réservé à des rôles est inconnu (`10014`) pour qui n'en a aucun, administrateur compris, et ouvert à tous si `@everyone` est dans la liste (la doc dit seulement « roles allowed to use this emoji ») ; `MANAGE_WEBHOOKS` est jugée avant le type du salon.
- **Procédure** : bot sans `ADMINISTRATOR` (sauf en 5), sur le message d'un membre.
  1. Sans `READ_MESSAGE_HISTORY` : `PUT` d'une réaction sur un message inexistant.
  2. Sans `ADD_REACTIONS` : `PUT` d'un nouvel emoji, puis d'un emoji déjà posé.
  3. Sans `USE_EXTERNAL_EMOJIS` : les deux mêmes essais, avec l'emoji d'une autre guilde du bot.
  4. Sans `MANAGE_MESSAGES` : `DELETE …/reactions/{emoji}/{ID du bot}`.
  5. Bot administrateur, emoji réservé à un rôle qu'il n'a pas : `PUT` ; puis de même avec `@everyone` dans la liste.
  6. Sans `MANAGE_WEBHOOKS` : `POST /channels/<catégorie>/webhooks`.
  7. Sans `VIEW_CHANNEL` sur le salon d'un webhook créé par le bot : `GET`, puis `PATCH /webhooks/{webhook_id}`.
- **Résultat attendu (fake)** : 1 ⇒ 403 `50013` ; 2 et 3 ⇒ 403 `50013`, puis 204 ; 4 ⇒ 403 `50013` ; 5 ⇒ 400 `10014`, puis 204 ; 6 ⇒ 403 `50013`, avant `50024` ; 7 ⇒ à relever (le changelog du 2022 exige `VIEW_CHANNEL` : 403 attendu de Discord).
- **Si différent** : `FakeDiscordState.Reactions.cs`, `FakeDiscordState.Webhooks.cs` et leurs tests.
- **Réponse** : _(à remplir)_

### UR-201 — Permissions sur les membres : champs du `PATCH`, hiérarchie, bans (`test-manuel`, complète UR-192)

- **Statut** : Ouvert
- **Origine** : M4-REST-05B (`c248b6b`) ; ADR 0019 § 4 (H4, H13)
- **Concerne** : `PATCH /guilds/{guild_id}/members/{user_id}`, `PUT`/`DELETE …/members/{user_id}/roles/{role_id}`, `PUT …/bans/{user_id}`, `POST …/bulk-ban`, `PATCH …/roles` ; `50013` ; `MemberPermissionTests`, `BanPermissionTests`, `RolePermissionTests`
- **Hypothèse** : un champ envoyé sans changement exige sa permission ; le bot ne peut agir que sur un membre dont le plus haut rôle est sous le sien, administrateur ou non ; il ne se renomme pas par son propre ID ; à position égale, le rôle au plus petit ID est le plus haut.
- **Procédure** : bot sans `ADMINISTRATOR`, avec les permissions voulues sauf celle qui est testée ; `$Haut` = membre qui porte un rôle au-dessus du bot. Pour 7, n'employer qu'un compte de test, car le ban réussirait si l'hypothèse est fausse.
  1. Renvoyer le pseudo actuel d'un membre, sans `MANAGE_NICKNAMES`.
  2. Membre en vocal : `{"channel_id":null}` sans `MOVE_MEMBERS` ; puis un déplacement avec `MOVE_MEMBERS`, vers un salon où le bot n'a pas `CONNECT`.
  3. Changer le pseudo de `$Haut`, puis lever son timeout.
  4. `PATCH …/members/{ID du bot}` `{"nick":"x"}`.
  5. Donner, puis retirer à un membre un rôle au-dessus du bot ; donner un tel rôle à un membre qui l'a déjà.
  6. `PATCH …/roles` `[{"id":"<rôle au-dessus>"}]`, sans `position`.
  7. Bannir `$Haut`, puis `bulk-ban` de `$Haut` avec un compte ordinaire.
- **Résultat attendu (fake)** : 403 `50013` partout, sauf 6 ⇒ 400 `50013`, et le `bulk-ban` de 7 ⇒ 200 avec `$Haut` dans `failed_users` (le compte ordinaire est banni).
- **Si différent** : `CheckMemberUpdateUnderLock`, `UpdateRolePositions`, `FakeDiscordState.Bans.cs` et leurs tests.
- **Réponse** : _(à remplir)_

### UR-202 — Fils : API de seed (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-20, [ADR 0020](adr/0020-threads.md) « Proposée »
- **Concerne** : API publique `SeededThread`, `SeededThreadOptions` ; gestes `Thread`, `PrivateThread`, `ThreadFromMessage`, `Tag`, `Post` ; `AddMember`, `RemoveMember`, `Archive`, `Unarchive(bool locked = false)` ; implémentation M4-REST-01A à 01D
- **Décision** : noms et formes ci-dessus. Un geste sans effet lève `InvalidOperationException`, comme `RemoveReaction` ; `Unarchive()` déverrouille aussi ; `AddMember` et `RemoveMember` font entrer ou sortir le tiers de lui-même, sans message système, même dans un fil privé ; ni `RequireTag` ni emoji d'un tag dans le seed (le `PATCH` du forum y pourvoit).
- **Réponse** : _(à remplir)_

### UR-203 — Fils : écarts assumés du modèle (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-20, [ADR 0020](adr/0020-threads.md)
- **Concerne** : M4-REST-01A à 01D ; `THREAD_UPDATE`, `160006`, `160007`, `50013`
- **Décision** :
  1. L'archivage automatique suit l'horloge du test, sans minuteur : le `THREAD_UPDATE` ne part qu'à l'opération suivante sur un fil. Un test qui veut l'event tout de suite appelle `thread.Archive()`. Alternative écartée : l'archiver depuis `Gateway.FlushAsync`.
  2. Le message de départ d'un fil (type 21) est calculé, pas stocké : on ne peut ni y réagir ni l'épingler.
  3. `archive_timestamp` est à la seconde et strictement croissant par salon parent, sinon NetCord perdrait des fils entre deux pages (comme `pinned_at`, UR-018). Discord garde les millisecondes.
  4. Le `50013` d'une création de fil est jugé après le corps : une seule route sert les trois sortes de fils.
  5. Une mention n'ajoute personne au fil ; pas de plafond de fils actifs ; la liste des membres n'est pas restreinte par l'intent privilégié ; `position` d'un message n'est pas modélisé.
- **Réponse** : _(à remplir)_

### UR-215 — Fils : refus et message de départ (`test-manuel`, complète UR-204)

- **Statut** : Ouvert (sonde prête : `run UR-215`, MP-RUN-19)
- **Origine** : M4-REST-01A (`db1cdb9`)
- **Concerne** : overwrites, invitations, webhooks et création de fil sur un fil ; réponse et transfert du message de départ ; lot de positions ; `50024`, `50035`, `50021`
- **Hypothèse / décision** : un fil est refusé partout où un salon de guilde est exigé ; le message de départ se comporte comme un message système.
- **Procédure** :
  1. Sur un fil : `PUT …/permissions/{id}`, `POST …/invites`, `POST …/webhooks`, `POST …/threads`.
  2. Répondre au message de départ, puis le transférer.
  3. `PATCH /guilds/{guild_id}/channels` avec l'ID du fil et une `position`.
  4. Paramètres du serveur → Intégrations → une commande : chercher un fil dans le sélecteur de salons.
  5. Transférer un message qui a un fil ; lire `message_snapshots[0].message.flags`.
- **Résultat attendu (fake)** : 1 ⇒ 400 `50024` aux quatre ; 2 ⇒ 400 `50035`, puis 400 `50021` ; 3 ⇒ 204, l'ID est ignoré ; 4 ⇒ aucun fil proposé ; 5 ⇒ bit 32 (`HAS_THREAD`) absent.
- **Si différent** : `CreateThread`, les résolutions de salon (invitations, webhooks, overwrites), `CreateMessage`, `UpdateChannelPositions`.
- **Réponse** : _(à remplir)_

### UR-250 — Suivi d'un salon d'annonces : perte de la source (`test-manuel`)

- **Statut** : Ouvert (à la main : la sonde refuse la route `followers`)
- **Origine** : M4-REST-02C (`fecee850`, `05da0114`)
- **Concerne** : `GET /webhooks/{webhook_id}`, `WEBHOOKS_UPDATE` ; `FollowAnnouncementChannelTests`, `CrosspostRelayTests`
- **Hypothèse / décision** : le webhook de suivi survit à la suppression du salon suivi, comme au départ du bot de la guilde suivie (seul cas documenté, `webhook.mdx`), sans `source_guild` ni `source_channel`.
- **Procédure** : 1. suivre un salon d'annonces, puis le supprimer en observant la Gateway ; relire le webhook ; 2. sur un autre suivi, retirer le bot de la guilde suivie ; relire le webhook.
- **Résultat attendu** : 1. le webhook reste, sans `source_guild` ni `source_channel`, et aucun `WEBHOOKS_UPDATE` n'arrive pour le salon suiveur ; 2. même webhook, sans source.
- **Si différent** : `FakeDiscordState.Webhooks.cs`, `rest.md`, `gateway.md`.
- **Réponse** : _(à remplir)_

### UR-249 — Copie d'un message publié : `mention_channels` (`test-manuel`)

- **Statut** : Ouvert (à la main, comme UR-250)
- **Origine** : M4-REST-02C (`05da0114`)
- **Concerne** : `POST /channels/{channel_id}/messages/{message_id}/crosspost`, `MESSAGE_CREATE` ; `CrosspostMentionChannelsTests`
- **Hypothèse / décision** : la copie nomme les salons de la guilde suivie qui prennent des messages et que `@everyone` voit (texte, annonces, vocal, stage, fils publics), figés à la copie. Les docs (`message.mdx`, note 3) réservent le champ aux salons textuels d'une guilde publique (« lurkable ») ; le fake ne juge pas cette condition.
- **Procédure** : 1. publier un message qui nomme un salon texte, un salon d'annonces, un salon vocal, un stage, un fil public, un fil privé, un forum, un salon masqué à `@everyone` et un salon d'une autre guilde ; 2. recommencer depuis une guilde non publique ; 3. renommer un salon nommé, puis relire la copie.
- **Résultat attendu** : 1. seuls le salon texte, le salon d'annonces, le vocal, le stage et le fil public ; 2. même résultat ; 3. l'ancien nom.
- **Si différent** : `RelayMessageUnderLock`, `rest.md`, `gateway.md`.
- **Réponse** : _(à remplir)_

### UR-248 — Copie d'un message publié dans un salon suiveur (`test-manuel`)

- **Statut** : Ouvert (à la main, comme UR-250)
- **Origine** : M4-REST-02C (`fecee850`, `05da0114`)
- **Concerne** : `POST /channels/{channel_id}/messages/{message_id}/crosspost`, `MESSAGE_CREATE` ; `CrosspostRelayTests`
- **Hypothèse / décision** : sondages, transferts et messages système ne sont pas copiés ; modifier ou supprimer l'original ne change pas encore la copie (M4-REST-02D). Sans `MESSAGE_CONTENT`, le bot reçoit la copie vidée, même s'il a écrit l'original.
- **Procédure** : 1. publier un message avec une mention, un embed et un fichier ; 2. publier un sondage, puis un transfert ; 3. modifier, puis supprimer l'original du 1 ; 4. relire la copie d'un message du bot sans l'intent ; 5. convertir le salon suiveur en salon d'annonces, le faire suivre par un troisième salon, puis y publier la copie du 1.
- **Résultat attendu** : 1. copie de type 0, `IS_CROSSPOST`, mêmes URL de fichiers, `mentions` vide ; 2. ni l'un ni l'autre copiés ; 3. à relever : contenu et `flags` de la copie (`SOURCE_MESSAGE_DELETED`), events reçus ; 4. `content` vide ; 5. seconde copie avec les URL de fichiers et les `mention_channels` du premier original.
- **Si différent** : `RelayMessageUnderLock`, `rest.md` ; le 3 fixe le contenu de M4-REST-02D.
- **Réponse** : _(à remplir)_

### UR-247 — Suivi d'un salon d'annonces : forme du webhook et message système (`test-manuel`)

- **Statut** : Ouvert (à la main, comme UR-250)
- **Origine** : M4-REST-02C (`fecee850`)
- **Concerne** : `POST /channels/{channel_id}/followers`, routes `/webhooks/{webhook_id}`, `10015`, `MESSAGE_CREATE` ; `FollowAnnouncementChannelTests`
- **Hypothèse / décision** : le webhook prend le nom et l'icône de la guilde suivie (exemple de `webhook.mdx`) ; le message de type 12 est écrit par le bot, avec ce nom pour contenu.
- **Procédure** : 1. suivre un salon ; relever le `name` et l'avatar du webhook ; 2. relever auteur, `content` et `message_reference` du message de type 12 ; 3. appeler `GET /webhooks/{webhook_id}/x`.
- **Résultat attendu** : 1. nom et icône de la guilde (le client affiche peut-être « Guilde #salon ») ; 2. auteur = le bot, `content` = nom du webhook, référence sans `message_id` ; 3. 404 `10015`.
- **Si différent** : `FollowChannel`, `rest.md`, `errors.md`.
- **Réponse** : _(à remplir)_

### UR-246 — Suivi d'un salon d'annonces : refus (`test-manuel`)

- **Statut** : Ouvert (à la main, comme UR-250)
- **Origine** : M4-REST-02C (`fecee850`)
- **Concerne** : `POST /channels/{channel_id}/followers`, `50003`, `50013`, `50024`, `50035` ; `FollowAnnouncementChannelTests`
- **Hypothèse / décision** : le salon suivi est jugé avant le salon cible, qui doit être un salon texte ; seule la permission est documentée (`MANAGE_WEBHOOKS` dans la cible).
- **Procédure** : 1. suivre un salon texte ; 2. viser un salon vocal, un salon d'annonces, puis un DM ; 3. envoyer `{}` ; 4. suivre deux fois le même salon vers la même cible ; 5. suivre dans la même guilde ; 6. retirer `MANAGE_WEBHOOKS` au bot dans la cible ; 7. déplacer le webhook de suivi vers un salon vocal par `PATCH /webhooks/{webhook_id}`.
- **Résultat attendu** : 1. 400 `50024` ; 2. 400 `50024` deux fois, puis 403 `50003` ; 3. 400 `50035` ; 4. deux webhooks ; 5. 200 ; 6. 403 `50013` ; 7. 400 `50024`.
- **Si différent** : `FollowChannel`, `rest.md`, `errors.md`.
- **Réponse** : _(à remplir)_

### UR-245 — Journal d'audit : ordre de l'event et clés de `changes` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-23, ADR 0023 ; hypothèses AL13, AL14, AL18 de `docs/technical/rest-validation.md`
- **Concerne** : `GUILD_AUDIT_LOG_ENTRY_CREATE` (M4-REST-08C), `changes` (M4-REST-08B, 08D)
- **Procédure** : 1. capture Gateway d'un ban et d'une expulsion ; 2. relever les clés de `changes` à la création, à la modification et à la suppression d'un salon et d'un rôle, puis pour un pseudo, un timeout et un overwrite, et pour une invitation, un webhook, un emoji, un sticker et un fil ; 3. faire bloquer par une règle d'auto-modération le message d'un compte de test ; 4. retirer, puis redonner *View Audit Log* au bot par un rôle (complète UR-210, dont le scénario est déjà prêt) ; 5. dans une catégorie masquée au bot, retirer l'overwrite qui lui montrait un salon.
- **Résultat attendu** : 1. l'event du journal après `GUILD_BAN_ADD` et `GUILD_MEMBER_REMOVE` ; 2. clés du tableau de `docs/technical/state.md`, « Journal d'audit » ; 3. `user_id` = `target_id` = ce membre ; 4. pas d'event du journal au retrait, un au don ; 5. `CHANNEL_UPDATE` du salon, l'entrée, puis `CHANNEL_UPDATE` de la catégorie.
- **Réponse** : _(à remplir)_

### UR-244 — Journal d'audit : cibles, silences et fusion (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-23, ADR 0023 ; hypothèses AL5 à AL11, AL16, AL17, AL19, AL20 de `docs/technical/rest-validation.md`
- **Concerne** : entrées écrites par les mutations (M4-REST-08A à 08F)
- **Procédure** : 1. supprimer deux messages du même auteur à 10 s d'écart, puis un troisième après 6 min ; 2. relever `target_id` des actions 26, 72, 73, 74 et 83 à 85 ; 3. pseudo et rôle dans un même `PATCH` ; 4. `PATCH` de `roles` qui donne un rôle et en retire un autre, puis un qui en donne deux ; 5. `bulk-ban` de deux utilisateurs ; 6. message supprimé par son auteur, puis ban répété ; 7. `PATCH` puis `DELETE` d'un webhook par son jeton, avec et sans `Authorization` ; 8. le bot supprime en masse deux de ses propres messages ; 9. dépingler un message non épinglé ; 10. `PATCH` d'un membre qui ne change que `flags` ; 11. le bot se déplace, puis se déconnecte, par `PATCH` ; 12. le bot supprime le message d'un webhook ; 13. `PATCH` d'un rôle avec son nom actuel, puis d'un salon avec sa seule `position` ; 14. un `PATCH` de salon qui change le nom, ajoute, modifie et retire un overwrite ; 15. poser un overwrite sur une catégorie qui a un enfant synchronisé ; 16. utiliser une invitation, puis en épuiser une ; 17. désarchiver un fil par un message, puis y ajouter et en retirer un membre.
- **Résultat attendu** : 1. une entrée, `count` 2, puis une seconde entrée ; 2. cible de 83 à 85 : l'ID de la scène ; 3. deux entrées, 24 puis 25 ; 4. une seule entrée 25 par requête, avec `$add` et `$remove`, puis `$add` à deux rôles (une phrase des docs, « only one change », peut faire attendre une entrée par rôle) ; 5. deux entrées ; 6. aucune ; 7. aucune ; 8. une entrée 73 ; 9. aucune ; 10. aucune ; 11. une entrée 26, puis une 27 ; 12. une entrée 72, `target_id` égal à l'ID du webhook, absent de `users` ; 13. aucune entrée dans les deux cas ; 14. une 11, puis les overwrites ajoutés ou modifiés dans l'ordre envoyé, puis le retiré ; 15. une seule entrée, celle de la catégorie ; 16. aucune ; 17. aucune.
- **Réponse** : _(à remplir)_

### UR-243 — Journal d'audit : lecture et raison (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-23, ADR 0023 ; hypothèses AL1 à AL4, AL12 de `docs/technical/rest-validation.md`
- **Concerne** : `GET /guilds/{guild_id}/audit-logs`, `X-Audit-Log-Reason` (M4-REST-08A)
- **Procédure** : 1. lire sans *View Audit Log* ; 2. `action_type=9999`, puis `limit=0` ; 3. `before` et `after` ensemble ; 4. raison de 513 caractères sur une expulsion, sur un `GET`, puis sur une écriture non journalisée ; 5. raison sur le `DELETE` du message d'autrui ; 6. relever les huit listes après un ban ; 7. avec *View Audit Log*, mais sans voir le salon d'un webhook et d'un fil journalisés, relever `webhooks` et `threads` (ne pas recopier un jeton s'il apparaît).
- **Résultat attendu** : 1. 403 `50013` ; 2. 400 `50035` ; 3. `before` seul compte ; 4. 400 `50035` sur `reason`, 200, 400 ; 5. raison présente dans l'entrée ; 6. huit listes toujours présentes ; 7. les deux sont listés, le webhook sans `token`.
- **Réponse** : _(à remplir)_

### UR-241 — Auto-modération : refus et déclenchement (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-22, ADR 0022 § 6 ; hypothèses AM1 à AM12 de `docs/technical/rest-validation.md`
- **Concerne** : `/guilds/{guild_id}/auto-moderation/rules`, `AUTO_MODERATION_*` (M4-REST-07C, 07E)
- **Procédure** : 1. `GET` d'une règle inconnue ; 2. créer une septième règle `KEYWORD` ; 3. créer une règle `TIMEOUT` sans *Moderate Members* ; 4. créer une règle avec une regex invalide ; 5. créer une règle sans `actions`, puis un timeout sans `duration_seconds` ; 6. règle `KEYWORD` avec blocage, alerte et timeout, puis un membre sans *Manage Server* écrit le mot ; 7. le bot, sans *Manage Server*, envoie lui-même un message, puis crée un post dont le titre contient le mot ; 8. règle `KEYWORD` avec `keyword_filter` et `allow_list`, puis `PATCH` avec `allow_list: null`, puis sans la clé ; 9. sans *Manage Server*, lire une règle inexistante ; 10. `PATCH` d'une règle `SPAM` avec `mention_total_limit: 999` ; 11. mettre `@everyone` dans `exempt_roles`, puis écrire un mot filtré ; 12. créer une règle `KEYWORD_PRESET`, puis `MEMBER_PROFILE`, sans `trigger_metadata` ; 13. `custom_message` de 151, puis de 300 caractères ; 14. sans l'intent *Message Content*, déclencher une règle avec un message ordinaire, puis avec un message qui mentionne le bot ; 15. avec *Manage Server* mais sans voir le salon, y déclencher une règle ; 16. règle sans blocage, avec alerte et timeout : relever l'ordre des events ; 17. déclencher une règle à timeout avec le propriétaire du serveur ; 18. `PATCH` d'une règle `MENTION_SPAM` avec `mention_total_limit` et `mention_raid_protection_enabled: false`, puis un autre sans cette dernière clé, et relire la règle.
- **Résultat attendu** : 1. 404, code à relever (le fake rend `0`) ; 2. refus, forme à relever ; 3. 403 `50013` ; 4. refus de Discord, là où le fake accepte ; 5. 400 `50035` ; 6. trois `AUTO_MODERATION_ACTION_EXECUTION` par type d'action croissant, sans `message_id`, `alert_system_message_id` sur l'alerte. Relever la forme du message de type 24 et `content` sans l'intent `MESSAGE_CONTENT` ; 7. si Discord bloque : 400 `200000` pour le message, 400 `200001` pour le titre (le fake ne les produit que par `Rest.Intercept`) ; 8. `allow_list` vidée dans les deux cas ; 9. 403 `50013`, et non 404 ; 10. 400 `50035` ; 11. personne ne déclenche la règle ; 12. 400 `50035` ; 13. accepté ; 14. `content` et `matched_content` vides, puis remplis ; 15. l'exécution arrive, sans `MESSAGE_CREATE` ; 16. message, alerte, exécution, `GUILD_MEMBER_UPDATE`, exécution ; 17. aucune exécution pour le timeout ; 18. protection désactivée dans les deux cas.
- **Réponse** : _(à remplir)_

### UR-240 — Scènes : ouverture, fermeture, lien avec l'événement (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-22, ADR 0022 § 4 et § 5 ; hypothèses SI1 à SI10 de `docs/technical/rest-validation.md`
- **Concerne** : `/stage-instances`, `STAGE_INSTANCE_*` (M4-REST-07B, 07D)
- **Procédure** : 1. ouvrir deux fois la même scène ; 2. `GET` d'un stage sans scène ; 3. démarrer un événement de stage, et relever son `entity_id` ; 4. fermer sa scène ; 5. démarrer un événement de stage quand une scène est déjà ouverte ; 6. ouvrir une scène, changer son sujet, la fermer, puis lire les messages du salon ; 7. supprimer un salon stage dont l'événement est en cours ; 8. renommer un événement de stage en cours, puis lire la scène ; 9. ouvrir une scène avec le `guild_scheduled_event_id` d'un événement vocal ; 10. ouvrir, puis fermer la scène d'un événement avec un bot modérateur de scène sans *Create Events* ni *Manage Events* ; 11. `PATCH` et `DELETE` sans permission de modérateur, sur un salon sans scène ; 12. ouvrir une scène avec un `guild_scheduled_event_id` inconnu, puis d'un autre salon, puis valide ; 13. ouvrir une scène dans un salon que le bot ne voit pas, et relever les events du bot ; 14. terminer, puis (sur un autre) supprimer un événement de stage en cours, et relever l'ordre des events, à l'étape 4 aussi.
- **Résultat attendu** : 1. 400 `150006` ; 2. 404 `10067` ; 3. `STAGE_INSTANCE_CREATE` puis `GUILD_SCHEDULED_EVENT_UPDATE`, sujet égal au nom de l'événement, `entity_id` égal à l'ID de la scène ; 4. événement terminé ; 5. 400 `180002` ; 6. le fake n'écrit aucun message de type 27, 28, 29 ou 31 : relever ceux de Discord ; 7. `GUILD_SCHEDULED_EVENT_DELETE`, `STAGE_INSTANCE_DELETE`, puis `CHANNEL_DELETE` ; 8. sujet inchangé ; 9. 400 `50035`, code de champ à relever ; 10. événement démarré, puis terminé ; 11. 403 `50013`, et non 404 `10067` ; 12. 404 `10070`, 400 `50035`, puis 200 et événement en cours ; 13. `STAGE_INSTANCE_CREATE` reçu ; 14. `STAGE_INSTANCE_DELETE`, puis l'event de l'événement.
- **Réponse** : _(à remplir)_

### UR-239 — Événements planifiés : dates, statuts, salon (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-22, ADR 0022 § 1 à § 3 et § 7 ; hypothèses SE1 à SE17 de `docs/technical/rest-validation.md`
- **Concerne** : `/guilds/{guild_id}/scheduled-events`, `GUILD_SCHEDULED_EVENT_*` (M4-REST-07A, 07D)
- **Procédure** : 1. créer un événement externe avec un début passé, puis avec une fin avant le début ; 2. `PATCH status` 1→2→3, un `PATCH` quelconque, puis `GET` par ID et liste ; 3. `PATCH status` 1→3 ; 4. `GET` d'un ID inconnu ; 5. supprimer le salon d'un événement vocal ; 6. laisser passer les heures d'un événement externe ; 7. passer un événement vocal en externe sans la clé `channel_id`, puis avec `"channel_id": null` ; 8. créer un événement vocal dans un salon inconnu avec un bot sans *Create Events* ; 9. faire partir puis bannir le créateur d'un événement, et relire l'événement ; 10. `PATCH` avec `entity_metadata: null` sur un événement externe, puis `status: null` ; 11. cacher au bot un salon qui a un événement planifié, puis le lui rendre, et relever les events reçus ; 12. relever `creator` et `user_count` d'un `GUILD_SCHEDULED_EVENT_CREATE` ; 13. s'inscrire à un événement puis se désinscrire, et relever les events ; 14. se connecter sans l'intent *Guild Scheduled Events*, et lire `guild_scheduled_events` de `GUILD_CREATE`.
- **Résultat attendu** : 1. 400 `50035`, codes `GUILD_SCHEDULED_EVENT_SCHEDULE_PAST` et `…_SCHEDULE_INVALID` ; 2. 400 `180000`, puis lisible par son ID et absent de la liste ; 3. 400 `50035` sur `status` ; 4. 404 `10070` ; 5. `GUILD_SCHEDULED_EVENT_DELETE` avant `CHANNEL_DELETE` ; 6. deux `GUILD_SCHEDULED_EVENT_UPDATE`, statuts 2 puis 3 ; 7. 400 `50035` sur `channel_id`, puis 200 ; 8. 404 `10003`, et non 403 `50013` ; 9. `creator` toujours rendu ; 10. 400 `50035`, puis `status` ignoré ; 11. `CHANNEL_UPDATE` seul, sans `GUILD_SCHEDULED_EVENT_*` ; 12. `creator` présent, `user_count` absent ; 13. `…_USER_ADD`, puis `…_USER_REMOVE`, sans `…_UPDATE` ; 14. liste remplie.
- **Réponse** : _(à remplir)_

### UR-237 — Salons obligatoires d'une communauté : `50074` et `50086` (`test-manuel`, complète UR-177)

- **Statut** : Ouvert
- **Origine** : M4-REST-10B (`78c55d70`) et PAR-REST-07B (`2472bd80`) ; ADR 0018 § 6
- **Concerne** : `DELETE /channels/{channel_id}`, `50074`, `50086` ; tests `CommunityRequiredChannelTests`
- **Hypothèse / décision** : dans une guilde `COMMUNITY`, supprimer le salon des règles ou des mises à jour rend 400 `50074`, jugé après `50001` et `50013`. Le seed n'y est pas soumis. `50086` n'est pas produit : les docs donnent le code et son message, sans la requête qui le déclenche.
- **Procédure** : sur une guilde de test `COMMUNITY` : 1. avec *Manage Channels*, supprimer le salon des règles, puis celui des mises à jour ; 2. recommencer sans cette permission ; 3. convertir le salon des règles en salon d'annonces ; 4. donner un salon vocal à `rules_channel_id`. Relever le statut HTTP de `50074`, et toute requête qui rend `50086`. 5. sur n'importe quelle guilde, `PATCH` d'un membre dont l'ID d'utilisateur n'existe pas, avec un corps JSON illisible (`{`) (PAR-REST-07B ; couvert par `run UR-019`, étape 9.b).
- **Résultat attendu** : 1. 400 `50074` ; 2. 403 `50013` ; 3. conversion acceptée ; 4. 400 `50035` ; 5. 404 `10013`, et non 400 `50109`.
- **Réponse** : _(à remplir)_

### UR-234 — Fichiers admis par un `FileUpload` : `file_types` (`test-manuel`, complète UR-195)

- **Statut** : Ouvert
- **Origine** : PAR-INT-HTTP-03 (`3258aaf3`), PAR-INT-11 (`c42b7ff7`), PAR-INT-13 (`c43297bb`)
- **Concerne** : `interaction:5`, `component:19`, `option:11` ; tests `ModalSubmitTests`, `CommandRegistryValidationTests`, `CommandFileTypesTests`
- **Hypothèse / décision** : seule l'extension du nom compte, sans tenir compte de la casse (documenté) ; une extension composée est comparée à la fin du nom ; une liste vide accepte tout fichier. Les groupes `image`, `video` et `audio` sont recopiés des docs, qui préviennent qu'ils changeront (« Do not hardcode ») : à comparer à chaque synchro. Le fake lève une exception, car le client Discord ne laisserait pas soumettre le fichier.
- **Procédure** : afficher un modal avec chacune de ces listes, puis tenter les fichiers : `[".pdf"]` avec `a.PDF`, `a.txt` et un `.txt` renommé en `.pdf` ; `[".tar.gz"]` avec `a.tar.gz` ; `[]` avec n'importe quel fichier ; `["image"]` avec `a.heic`. Puis enregistrer une commande à option `ATTACHMENT` avec `["Image"]`, `["pdf"]`, `[""]`, `[".pdf",".PDF"]`, et enfin `[".PDF"]` : relever statut, champ et casse rendue (PAR-INT-13).
- **Résultat attendu** : `a.PDF`, le fichier renommé, `a.tar.gz` et tout fichier avec `[]` acceptés ; `a.txt` et `a.heic` refusés avant l'envoi de l'interaction ; à l'enregistrement, 400 `50035` à `options.0.file_types` pour les quatre premières listes, `[".PDF"]` accepté.
- **Si différent** : `FileTypeFilter.Check`.
- **Réponse** : _(à remplir)_

### UR-232 — Sondages : édition refusée, fin automatique, votes par le seed (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-ADR-21 (`e42cf582`, `07e26376`, `55858d7d`), [ADR 0021](adr/0021-polls.md) « Proposée » ; livré par M4-REST-06A à 06C
- **Concerne** : `SeededMessageOptions.Poll`, `Vote`, `RemoveVote`, `EndPoll` ; `520003` ; message de résultat (type 46)
- **Hypothèse / décision** : (1) toute modification d'un message à sondage rend 400 `520003` (UR-104). (2) Un sondage échu se termine à l'opération suivante du fake, sans minuteur ; le message de résultat date de cette opération, ce qui peut changer ce qu'un ban purge. (3) Un membre vote par `channel.Vote(messageId, answerId, userId)`, une voix par appel ; en choix unique, voter pour une autre réponse sans `RemoveVote` lève. (4) Le décompte est exact et définitif dès la fin ; `520002` et `520004` ne sont jamais produits.
- **Alternatives** : (1) garder l'édition des autres champs ; (2) fin explicite seule, ou un minuteur sur l'horloge du fake ; (3) un second vote qui remplace le premier ; un geste `channel.Poll(question, answers, author)`.
- **Réponse** : _(à remplir)_

### UR-233 — Sondages : édition, fin, votants, votes (`test-manuel`, complète UR-104)

- **Statut** : Ouvert (sonde prête : `run UR-233`, MP-RUN-22)
- **Origine** : M4-ADR-21 ; hypothèses P1 à P23 de [`rest-validation.md`](technical/rest-validation.md), « Sondages »
- **Concerne** : `520001`, `520003`, `520006`, `50005` ; `expire`, votants ; `MESSAGE_POLL_VOTE_ADD`, `MESSAGE_POLL_VOTE_REMOVE`
- **Procédure** (bot seul, sauf 8 et 9) :
  1. `PATCH` d'un message à sondage du bot avec `content`, puis `flags` seul, puis `{}`, puis `{"flags":32768,"content":null,"poll":null,"components":[…]}` ; même chose par `PATCH …/@original` d'une réponse à sondage (P1 à P3).
  2. `expire` sur un message sans sondage, sur un sondage déjà terminé, sur le sondage d'un autre compte (P8, P9).
  3. `expire` sur son propre sondage, Gateway capturée : `expiry` et `is_finalized` de la réponse, nombre et ordre des `MESSAGE_UPDATE` et du `MESSAGE_CREATE` de type 46, `edited_timestamp`, forme du message de résultat (P11 à P14). Refaire avec un sondage d'une heure laissé à échéance (P22).
  4. Sondage envoyé par webhook, puis fin naturelle : auteur et mentions du message de résultat (P15).
  5. Callback 4 avec `flags: 64` et un `poll` (P5).
  6. Sondage avec contenu, embed, fichier, rangée de composants ; puis dans un salon d'annonces, un stage, un fil (P6, P7).
  7. Votants : `answers/5` d'un sondage à deux réponses, `answers/11`, message sans sondage, bot sans `READ_MESSAGE_HISTORY` ; ordre avec deux votants humains (P19).
  8. Un compte humain vote puis retire sa voix : events reçus sans `MESSAGE_CONTENT`, absence de `MESSAGE_UPDATE`, silence dans un salon non vu, `answer_counts` avant et après (P17, P20, P21).
  9. Un compte humain vote dans un fil archivé : vote accepté ou non, fil désarchivé ou non, events (P23).
  10. Créer un fil depuis un message à sondage, puis `expire` et votants sur le message de départ du fil (type 21).
  11. Interactions (M4-REST-06C) : `poll` dans un followup éphémère, puis dans un `defer` éphémère complété ; callback 7 sur un message à sondage ; `PATCH …/@original` avec `poll` sur une réponse déjà affichée ; le même sur un `defer`, avec `flags: 32768` ; premier followup `{"flags":64,"poll":…}` après un `defer` **public** ; `defer`, `PATCH` du message en attente par la route de salon, puis followup avec `poll` seul. Relever statut, code et champ.
  12. Sondage dont une réponse porte un emoji animé de la guilde, donné par son seul `id` : lire le message, voter pour elle, terminer, lire le message de résultat (M4-T-06 ; dans la sonde par MP-POLL-02).
- **Résultat attendu (fake prévu)** : 1 ⇒ 400 `520003` partout ; 2 ⇒ 400 `520006`, 400 `520001`, 403 `50005` ; 5 ⇒ 400 `50035` ; 8 ⇒ `MESSAGE_POLL_VOTE_ADD` puis `_REMOVE`, sans `MESSAGE_UPDATE` ; 9 ⇒ vote impossible ; 10 ⇒ `520006`, puis `10008` ; 11 ⇒ 400 `50035` au champ `poll` (les deux éphémères), 400 `520003`, sondage ignoré, 400 `50035`, 400 `50035` (hypothèse fragile : `flags: 64` est ailleurs ignoré après un `defer` public), sondage créé ; 12 ⇒ hypothèse inverse du fake : Discord rendrait `name` et `animated` (le fake rend `name: null` et omet `victor_answer_emoji_name`), à relever ; pour le reste, relever et comparer aux hypothèses.
- **Si différent** : ADR 0021 § 3 pour 1, sinon les lignes P1 à P23.
- **Réponse** : _(à remplir)_

### UR-231 — Fils : interactions et éditions dans un fil archivé, `applied_tags` d'un post (`test-manuel`, complète UR-208)

- **Statut** : Ouvert (sonde prête : `run UR-231`, MP-RUN-21)
- **Origine** : M4-REST-01F (`da5cd53e`, `1d6e4757`) ; ADR 0020
- **Concerne** : `50083` ; `callback:4`, `callback:7`, `rule:followups`, `field:channel` ; messages de webhook
- **Hypothèse / décision** : une route à jeton ne juge pas le verrou d'un fil ; un envoi désarchive le fil, une édition dans un fil archivé est refusée, une suppression passe ; aucune interaction ne peut naître dans un fil archivé.
- **Procédure** :
  1. Lancer une commande dans un fil, l'archiver et le verrouiller, puis envoyer un followup.
  2. Archiver de nouveau, modifier la réponse, puis supprimer le followup.
  3. Cliquer un bouton dans un fil archivé.
  4. Modifier, puis supprimer, un message de webhook dans un fil archivé.
  5. Lancer une commande dans un post tagué, avec ce post en option de salon ; relever le payload brut.
- **Résultat attendu (fake)** : 1 ⇒ fil désarchivé, toujours verrouillé ; 2 et 4 ⇒ 400 `50083`, puis 204 ; 3 ⇒ clic impossible ; 5 ⇒ `applied_tags` présent dans `channel`, absent de `resolved.channels`.
- **Si différent** : `IsInArchivedThreadUnderLock`, `CheckTakesInteractions`, `EditWebhookMessage` ; `ThreadChannelPayloadTests` pour 5.
- **Réponse** : _(à remplir)_

### UR-229 — Seed : DM refusés, invitations, emojis d'une autre guilde (`décision`)

- **Statut** : Ouvert
- **Origine** : lot ADR-SEED (`bb96c01e`, `388cd86a`, `58dbd615`) ; amendements 04S et 04H de l'ADR 0004, 19B de l'ADR 0019 ; 04S livré par M1-06K, 04H par M4-REST-03D à 03G, 19B par PAR-PERM-06A et 06B
- **Concerne** : `Seed.SetAcceptsDirectMessages`, `channel.Invite`, `SeededMemberOptions.InviteCode`, `guild.DeleteInvite`, contenu des messages
- **Hypothèse / décision** : (1) refuser les DM se règle par utilisateur, par un geste (`Seed.SetAcceptsDirectMessages(userId, false)`) ; l'ouverture du DM réussit, l'envoi rend 403 `50007`. (2) `general.Invite(inviterId, options)` rend le code ; un membre entre par `InviteCode`, ce qui compte une utilisation. (3) Sans `USE_EXTERNAL_EMOJIS`, l'emoji d'une autre guilde devient `:nom:` dans le texte, sans refus.
- **Limite connue** : un membre entré par `InviteCode` ne garde pas la source de son adhésion ; `GuildUserInfo.SourceInviteCode` (`SearchGuildUsersAsync`) reste `null`, alors que Discord le remplit. L'amendement 04H l'écarte ; si ton bot s'en sert, dis-le (M4-REST-03H).
- **Alternatives** : (1) réglage par guilde, comme sur Discord, ou option à la création ; (2) `guild.Invite(...)`, ou compteur réglé à la main ; (3) refuser le message, ou ne rien juger.
- **Réponse** : _(à remplir)_

### UR-230 — DM refusés, invitation épuisée, emoji externe (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-230`, MP-RUN-22)
- **Origine** : lot ADR-SEED ; complète UR-088
- **Concerne** : `50007`, `50278` ; `INVITE_DELETE`, `GUILD_MEMBER_ADD` ; `USE_EXTERNAL_EMOJIS`
- **Procédure** :
  1. Un compte ferme ses DM pour la seule guilde commune : ouvrir le DM, envoyer un message valide, puis un corps invalide ; modifier un ancien message, réagir, saisir ; répondre à une commande lancée dans ce DM. Refaire avec un compte sans guilde commune.
  2. Un compte entre par une invitation à une seule utilisation (bot avec `MANAGE_CHANNELS`, intents `GUILD_INVITES` et `GUILD_MEMBERS`) ; puis par une invitation illimitée. Refaire avec une invitation qui donne deux rôles, dont un supprimé avant l'arrivée : relever `roles` de `GUILD_MEMBER_ADD`, un éventuel `GUILD_MEMBER_UPDATE`, et `roles` de l'invitation lue sans `MANAGE_GUILD` ; créer deux invitations identiques sauf leurs rôles (même code ou non), puis une avec le rôle géré du bot ; relever `role_ids` d'`INVITE_CREATE` avec et sans rôle (M4-REST-03F, 03G ; dans la sonde par MP-UR230B).
  3. Bot sans `USE_EXTERNAL_EMOJIS` : emoji d'une autre de ses guildes dans `content`, un embed, un bouton, un Text Display, par envoi, édition, webhook du bot et réponse d'interaction ; puis un emoji d'application et un ID inexistant. Pour les réponses d'interaction, refaire en group DM, avec une application installée par l'utilisateur seulement, installée sans bot, par callback 7, et avec une permission changée entre la commande et la réponse (PAR-PERM-06B ; la sonde ne couvre que la permission rendue entre la commande et la réponse).
- **Résultat attendu (fake prévu)** : 1 ⇒ ouverture 200, envoi 403 `50007`, `50035` d'abord pour le corps invalide, le reste accepté ; 2 ⇒ `INVITE_DELETE` avant `GUILD_MEMBER_ADD`, invitation absente des listes ; `uses` augmente de un pour l'illimitée ; rôles présents dès `GUILD_MEMBER_ADD`, le rôle supprimé ignoré, `roles` rendu à tous, deux codes différents, rôle géré : 403 `50013` si c'est le plus haut rôle du bot, sinon écarté sans erreur, `role_ids` absent sans rôle ; 3 ⇒ 200 et `:nom:` dans `content` et le Text Display ; relever le reste.
- **Si différent** : amendements 04S, 04H et 19B, et leurs consignes de `docs/technical/state.md`.
- **Réponse** : _(à remplir)_

### UR-228 — Fils : retour de l'accès et `THREAD_LIST_SYNC` (`test-manuel`, complète UR-205 et UR-214)

- **Statut** : Ouvert (sonde prête : `run UR-228`, MP-RUN-21)
- **Origine** : M4-REST-01G (`b2acf56f`) ; ADR 0020
- **Concerne** : `THREAD_LIST_SYNC`, `channel-visibility`, `THREAD_MEMBERS_UPDATE`
- **Hypothèse / décision** : l'event part à chaque gain d'accès, même sans fil actif ; gagner `MANAGE_THREADS` dans un salon déjà vu compte comme un gain d'accès ; le bot ajouté à un fil dont il ne voit pas le parent n'en est pas prévenu.
- **Procédure** (bot non administrateur) :
  1. Lui rendre `VIEW_CHANNEL` sur un salon qui a un fil public et un fil privé dont il est membre ; relever l'ordre des events et le `d` brut.
  2. Recommencer sur un salon sans aucun fil.
  3. Lui donner `MANAGE_THREADS` dans un salon déjà vu qui a un fil privé dont il n'est pas membre.
  4. Lui retirer `VIEW_CHANNEL` sur le parent, puis le faire ajouter au fil par un modérateur.
  5. Bot avec `MANAGE_THREADS` : le mettre en timeout, créer un fil privé sans lui, puis laisser échoir le timeout et écrire dans le fil. Refaire en levant le timeout avant l'échéance.
- **Résultat attendu (fake)** : 1 ⇒ `CHANNEL_UPDATE` puis un seul `THREAD_LIST_SYNC`, dont `members` ne contient que l'adhésion du bot ; 2 ⇒ le même event, `threads` vide ; 3 ⇒ un `THREAD_LIST_SYNC` avec le fil privé ; 4 ⇒ aucun event ; 5 ⇒ fil non annoncé pendant le timeout ; à l'échéance, rien, puis les messages du fil arrivent sans `THREAD_CREATE` ; à la levée, `GUILD_MEMBER_UPDATE` puis `THREAD_LIST_SYNC` avec le fil.
- **Si différent** : `State/FakeDiscordState.BotView.cs` et `Gateway/Dispatch/ThreadDispatches.cs`.
- **Réponse** : _(à remplir)_

### UR-227 — Exemple : deux façons de tester, modules déclarés deux fois (`décision`)

- **Statut** : Ouvert
- **Origine** : M5-03 (`683a8448`)
- **Concerne** : `samples/SampleBot.Tests` (`HostTests`, `SampleBotHarness`), guide 01
- **Hypothèse / décision** : `HostTests` teste le vrai bot démarré ; les tests de modules par `discord.Services()` restent, car le guide 01 s'appuie dessus et ils montrent le résultat et l'exception d'une commande, que le vrai host cache. Les modules restent donc déclarés dans le bot et dans `SampleBotHarness`.
- **Alternatives** : tout tester par le vrai host, avec une seule déclaration, mais sans ces détails.
- **Réponse** : _(à remplir)_

### UR-226 — Composant fichier dont la pièce n'existe pas (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-226`, MP-RUN-21)
- **Origine** : PAR-INT-HTTP (relecture), suite d'UR-107 ; M2-06
- **Concerne** : `component:13`
- **Hypothèse** : un composant fichier (type 13) dont `attachment://nom` ne désigne aucune pièce du message est accepté ; `name` et `size` sont rendus `null`.
- **Procédure** : envoyer un message V2 dont un composant fichier désigne `attachment://absent.txt`, sans pièce jointe, puis avec une pièce d'un autre nom.
- **Résultat attendu (fake)** : 200 les deux fois, `name` et `size` à `null`, `url` inchangée. Un refus `50035` est plausible : relever le chemin et le code.
- **Si différent** : `Rest/ComponentValidation.cs` et le rendu du composant.
- **Réponse** : _(à remplir)_

### UR-225 — Forums : cas limites (`test-manuel`, complète UR-207)

- **Statut** : Ouvert (sonde prête : `run UR-225`, MP-RUN-21)
- **Origine** : M4-REST-01D (`bc420ef8`) ; ADR 0020
- **Concerne** : `PATCH /channels/{channel_id}` (forum, post), `POST /guilds/{guild_id}/channels` ; `10014`, `50013`, `50035`
- **Hypothèse / décision** : désépingler un post compte comme une activité ; retirer un tag `moderated` demande `MANAGE_THREADS` (documenté ; seul le code `50013` est supposé) ; `flags` n'est pas lu à la création d'un salon.
- **Procédure** :
  1. Épingler un post à archivage d'une heure, attendre plus d'une heure, désépingler, relire tout de suite puis une heure plus tard.
  2. Forum : un tag avec `emoji_id` **et** `emoji_name` ; `default_reaction_emoji: {}` ; un `emoji_id` d'une autre guilde. Relever le code de champ (`FORUM_EMOJI_EXCLUSIVE` est inventé).
  3. Le bot, auteur d'un post et sans `MANAGE_THREADS`, en retire un tag `moderated`.
  4. Créer un forum avec `flags: 16`, puis le relire.
  5. Forum `REQUIRE_TAG` dont tous les tags sont `moderated`, bot sans `MANAGE_THREADS` : créer un post sans tag.
  6. Forum dont un tag porte un emoji de la guilde : supprimer l'emoji, puis renvoyer la liste des tags telle que relue, avec un tag de plus.
- **Résultat attendu (fake)** : 1 ⇒ actif, puis archivé une heure après le désépinglage ; 2 ⇒ 400 `50035` deux fois, puis 400 `10014` ; 3 ⇒ 403 `50013` ; 4 ⇒ `REQUIRE_TAG` absent ; 5 ⇒ 400 `40066`, et non `40067` ; 6 ⇒ accepté.
- **Si différent** : « Fils » de [`rest-validation.md`](technical/rest-validation.md) et de [`state.md`](technical/state.md).
- **Réponse** : _(à remplir)_

### UR-223 — Fils : archivage, cas limites (`test-manuel`, complète UR-206)

- **Statut** : Ouvert (sonde prête : `run UR-223`, MP-RUN-21)
- **Origine** : M4-REST-01C (`29dc4190`, `031ad6e8`) ; ADR 0020 § 5
- **Concerne** : `PATCH` d'un fil, pins, saisie, `…/thread-members`, listes de fils archivés ; `50083`, `160005`, `50035`
- **Hypothèse / décision** : retirer un pin est refusé comme épingler ; le verrou refuse l'ajout d'un membre, pas l'arrivée, le départ ni le retrait ; l'auteur du message de renommage n'entre pas dans le fil.
- **Procédure** :
  1. Fil archivé : retirer un pin, puis `POST …/typing`.
  2. Fil verrouillé, bot sans `MANAGE_THREADS` : ajouter un membre ; puis rejoindre, quitter, retirer un membre.
  3. Renommer un fil dont le bot n'est pas membre ; relire ses membres.
  4. Salon de plus de 50 fils archivés : liste publique sans `limit`.
  5. Au moins 3 fils privés archivés : `GetJoinedPrivateArchivedGuildThreadsAsync` de NetCord avec `BatchSize = 2`.
- **Résultat attendu (fake)** : 1 ⇒ 400 `50083`, puis 204 et le fil reste archivé ; 2 ⇒ 403 `160005`, puis 204 (le retrait exige `MANAGE_THREADS` ou le créateur) ; 3 ⇒ le bot n'y est pas ; 4 ⇒ 50 fils et `has_more: true` ; 5 ⇒ `50035` à la deuxième page, car NetCord appelle la liste privée avec un ID comme curseur (à signaler à NetCord si confirmé).
- **Si différent** : `State/FakeDiscordState.Thread{Archival,Updates,Lists}.cs`.
- **Réponse** : _(à remplir)_

### UR-224 — Fils : `thread.Archive()` sur un fil déjà échu lève une exception (`décision`)

- **Statut** : Ouvert
- **Origine** : M4-REST-01C (`cc40025e`) ; ADR 0020
- **Concerne** : seed, `SeededThread.Archive`
- **Hypothèse / décision** : après avoir avancé l'horloge au-delà de la durée d'archivage, le fil s'est déjà archivé seul ; `Archive()` lève alors `InvalidOperationException`, comme pour tout fil déjà archivé.
- **Alternatives** : ne rien faire dans ce cas, plus souple mais qui masque un geste sans effet.
- **Réponse** : _(à remplir)_

### UR-222 — NetCord : `GetGuildThreadUsersAsync` peut boucler sans fin (`info`)

- **Statut** : Ouvert
- **Origine** : M4-REST-01B (`79854eba`) ; vérifié dans `QueryPaginationAsyncEnumerable.cs` (NetCord)
- **Concerne** : `GET /channels/{channel_id}/thread-members` ; `ThreadMemberTests`
- **Constat** : NetCord redemande une page tant qu'il en reçoit une de `BatchSize` éléments (100 par défaut). Or, d'après les docs, Discord ne pagine cette route qu'avec `with_member=true` avant l'API v11. Sans `WithGuildUsers`, un fil d'exactement `BatchSize` membres renvoie donc la même liste à chaque appel, sans fin. Le fake suit les docs et reproduit la boucle.
- **À faire** : rien dans le fake. Dans un bot, passer `WithGuildUsers = true` évite le problème. À toi de voir si tu veux le signaler à NetCord, de préférence après l'étape 7 d'UR-221, qui le confirme.
- **Réponse** : _(à remplir)_

### UR-221 — Fils : membres, cas limites (`test-manuel`, complète UR-205)

- **Statut** : Ouvert (étapes 1, 2, 7 et 8 jouées par `run UR-205`, MP-RUN-19 ; 3 à 6 à la main)
- **Origine** : M4-REST-01B (`96fdda6f`) ; ADR 0020 § 3, T9 et T12
- **Concerne** : les six routes `…/thread-members`, les réponses d'interaction dans un fil ; `50024`, `50013`, `10007` ; `ThreadMemberTests`
- **Hypothèse / décision** : l'auteur d'un message entre dans le fil, mais pas une application qui y répond à une interaction ; ces routes refusent un salon qui n'est pas un fil par `50024` ; ajouter quelqu'un qui ne voit pas le salon parent réussit.
- **Procédure** :
  1. Dans un fil que le bot n'a pas rejoint, lancer une commande, répondre, envoyer un followup ; `GET …/thread-members/<bot>`.
  2. `GET` et `PUT …/thread-members` sur un salon texte.
  3. `PUT` d'un membre de la guilde qui ne voit pas le salon parent.
  4. Sans `MANAGE_THREADS` : `DELETE …/thread-members/<ID du bot>` sur un fil public, puis `PUT` avec ce même ID et lecture des messages.
  5. Sans `SEND_MESSAGES_IN_THREADS` : `PUT` d'un utilisateur inconnu.
  6. Sur un fil privé non `invitable` d'autrui : `PUT` d'une personne déjà membre.
  7. Fil de quelques membres : `GET …/thread-members?limit=1`, puis avec `with_member=true` en plus.
  8. Un tiers non membre du fil y épingle un message ; relire les membres.
- **Résultat attendu (fake)** : 1 ⇒ 404 `10007` ; 2 ⇒ 400 `50024` ; 3 ⇒ 204 ; 4 ⇒ 403 `50013`, puis 204 sans message système ; 5 et 6 ⇒ 403 `50013` ; 7 ⇒ tous les membres, puis un seul (documenté : seule `with_member=true` pagine avant l'API v11) ; 8 ⇒ il est devenu membre.
- **Si différent** : `State/FakeDiscordState.ThreadMembers.cs` ; pour 1, T9 de l'ADR 0020 (`JoinAsAuthorUnderLock` dans les réponses d'interaction).
- **Réponse** : _(à remplir)_

### UR-204 — Fils : création (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-204`, MP-RUN-19)
- **Origine** : M4-ADR-20 ; hypothèses T1 à T8, T34 de [`rest-validation.md`](technical/rest-validation.md), « Fils »
- **Concerne** : les deux `POST` de fils ; `THREAD_CREATE`, `THREAD_MEMBERS_UPDATE` ; `160004`, `50068`, `50021`, `50013`
- **Procédure** (`$CH1`, capture Gateway) :
  1. Envoyer deux messages, puis `POST /channels/$CH1/messages/<premier>/threads`.
  2. Même appel sur le dernier message du salon.
  3. Répéter 1 sur le même message ; supprimer le fil et répéter encore.
  4. `POST /channels/$CH1/threads` sans `type`, avec `type: 11`, avec `type: 10`.
  5. Même appel que 1 sur un message système (pin).
  6. `GET /channels/<fil>/messages`, puis pin, modification et réaction sur le message de départ.
  7. Retirer `CREATE_PUBLIC_THREADS` au bot, puis créer un fil avec un `name` vide.
- **Résultat attendu** : 1 ⇒ `THREAD_CREATE`, `THREAD_MEMBERS_UPDATE`, `MESSAGE_UPDATE`, et un message 18 d'ID neuf dans `$CH1` ; 2 ⇒ pas de message 18 ; 3 ⇒ 400 `160004` les deux fois ; 4 ⇒ type 12, puis type 11 avec un message 18 portant l'ID du fil, puis 400 `50035` `BASE_TYPE_CHOICES` ; 5 ⇒ 400 `50068` ; 6 ⇒ le message 21 porte l'ID du fil, puis 400 `50021` aux trois ; 7 ⇒ 400 `50035`.
- **Si différent** : T1 à T8 et T34, `CreateThread`.
- **Réponse** : _(à remplir)_

### UR-205 — Fils : membres (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-205`, MP-RUN-19)
- **Origine** : M4-ADR-20 ; T9, T11 à T14, T22, T29, T31, T32
- **Concerne** : les six routes `thread-members` ; `THREAD_MEMBERS_UPDATE`, `THREAD_CREATE` ; `10007`, `10013`, `30033`
- **Procédure** :
  1. Le bot envoie un message dans un fil qu'il n'a pas rejoint.
  2. `PUT`, puis `DELETE …/thread-members/<membre>`, deux fois chacun ; lire les messages du fil.
  3. Les mêmes sur un fil archivé.
  4. `GET …/thread-members/<non-membre>` ; `PUT …/thread-members/<ID inconnu>`.
  5. Un membre du fil quitte la guilde.
  6. Ajouter le bot à un fil privé depuis un autre compte.
  7. Le bot rejoint un fil ; lui retirer `VIEW_CHANNEL` sur le parent ; un modérateur le retire du fil.
  8. À la main, avec les intents `GUILD_MEMBERS` et `GUILD_PRESENCES` : ajouter un membre en ligne à un fil, le retirer ; lire les deux `THREAD_MEMBERS_UPDATE` bruts.
- **Résultat attendu** : 1 ⇒ le bot devient membre, avec un `THREAD_MEMBERS_UPDATE` ; 2 ⇒ 204 à chaque fois, un event par changement réel, puis un message de type 1 et un de type 2 (auteur le bot, `mentions` le membre), `MESSAGE_CREATE` après `THREAD_MEMBERS_UPDATE`, `message_count` augmenté ; 3 ⇒ 204, le fil reste archivé ; 4 ⇒ 404 `10007`, puis 404 `10013` ; 5 ⇒ aucun `THREAD_MEMBERS_UPDATE` ; 6 ⇒ `THREAD_CREATE` sans `newly_created`, puis `THREAD_MEMBERS_UPDATE` ; 7 ⇒ aucun event à la perte d'accès, puis un `THREAD_MEMBERS_UPDATE` avec le bot dans `removed_member_ids` (documenté) ; 8 ⇒ `presence: null` à l'ajout, et la liste vide (`added_members` ou `removed_member_ids`) absente.
- **Si différent** : « Fils » de [`state.md`](technical/state.md) et de [`gateway.md`](technical/gateway.md).
- **Réponse** : _(à remplir)_

### UR-206 — Fils : archivage, verrou et permissions (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-206`, MP-RUN-19)
- **Origine** : M4-ADR-20 ; T15 à T20, T30, T33
- **Concerne** : `PATCH /channels/{channel_id}` d'un fil, messages, réactions, pins ; `50083`, `160005`, `50013`
- **Procédure** :
  1. Archiver un fil, puis modifier un message, réagir, épingler, retirer une réaction, supprimer un message.
  2. Envoyer un message dans le fil archivé ; relever l'ordre des events.
  3. Archiver et verrouiller ; avec un bot sans `MANAGE_THREADS` : envoyer, supprimer son message, en supprimer un lot, retirer sa réaction. Refaire les trois derniers dans un fil verrouillé **actif**.
  4. Renommer un fil archivé sans `archived: false` ; renommer un fil actif.
  5. Sans `MANAGE_THREADS`, `PATCH` de `invitable`, `flags` et `applied_tags`, par le créateur puis par un autre.
  6. Avec `SEND_MESSAGES_IN_THREADS` mais sans `SEND_MESSAGES` : envoyer dans un fil un message avec une pièce jointe et `@everyone`.
  7. (long) Créer un fil avec `auto_archive_duration: 60` et le relire après 61 minutes sans activité.
- **Résultat attendu** : 1 ⇒ 400 `50083` aux trois premiers, succès aux deux derniers ; 2 ⇒ `THREAD_UPDATE`, `THREAD_MEMBER_UPDATE`, `MESSAGE_CREATE` ; 3 ⇒ 403 `160005` partout (code supposé), puis succès dans le fil actif ; 4 ⇒ 400 `50083`, puis `THREAD_UPDATE` et un message de type 4 ; 5 ⇒ `invitable` et `flags` 403 `50013` pour les deux, `applied_tags` accepté pour le créateur seul ; 6 ⇒ 200, pièce jointe gardée ; 7 ⇒ `archived: true`, `archive_timestamp` proche de la création plus 60 minutes, un `THREAD_UPDATE` reçu.
- **Si différent** : table des refus de `rest-validation.md`, « Fils ».
- **Réponse** : _(à remplir)_

### UR-207 — Fils : suppression et forums (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-207`, MP-RUN-19)
- **Origine** : M4-ADR-20 ; T21, T24 à T26
- **Concerne** : `DELETE /channels/{channel_id}`, posts, `available_tags` ; `THREAD_DELETE` ; `10087`, `40061`, `40067`, `30047`, `30048`
- **Procédure** :
  1. Supprimer un fil créé d'un message, puis relire ce message.
  2. Supprimer un salon qui a deux fils actifs ; relever les events.
  3. `PATCH` d'un forum avec deux tags de même nom, puis un nom de 21 caractères, puis 21 tags.
  4. Post avec un tag inconnu ; poser `REQUIRE_TAG`, puis poster sans tag.
  5. Épingler deux posts ; supprimer le premier message d'un post.
- **Résultat attendu** : 1 ⇒ `THREAD_DELETE` seul, le message garde `HAS_THREAD` et perd `thread` ; 2 ⇒ `CHANNEL_DELETE` sans `THREAD_DELETE` ; 3 ⇒ 400 `40061`, puis 400 `50035` deux fois (relever si 21 tags donnent plutôt `30048`) ; 4 ⇒ 400 `10087`, puis 400 `40067` ; 5 ⇒ 400 `30047` au second, puis le post reste.
- **Si différent** : « Fils » de `state.md` et de `gateway.md`.
- **Réponse** : _(à remplir)_

### UR-208 — Fils : webhooks (`test-manuel`, complète UR-186 et UR-187)

- **Statut** : Ouvert (sonde prête : `run UR-208`, MP-RUN-19)
- **Origine** : M4-ADR-20 ; T27, T28
- **Concerne** : exécution et messages de webhook ; `10008`, `10087`, `40067`
- **Procédure** :
  1. Exécuter un webhook avec le `thread_id` d'un fil archivé et verrouillé.
  2. Lire le message créé sans `thread_id`.
  3. `thread_name` dans un forum, puis lire `owner_id` du post.
  4. `thread_name` sans `applied_tags` dans un forum à `REQUIRE_TAG` ; puis avec un tag inconnu ; puis avec un tag `moderated`.
- **Résultat attendu** : 1 ⇒ fil désarchivé ; 2 ⇒ 404 `10008` ; 3 ⇒ `owner_id` est l'ID du webhook ; 4 ⇒ 400 `40067`, 400 `10087`, puis 200 avec le tag appliqué.
- **Si différent** : `ExecuteWebhook`, T27.
- **Réponse** : _(à remplir)_

### UR-209 — Permissions d'un salon : ce que le bot peut y accorder (`test-manuel`, complète UR-192 et UR-193)

- **Statut** : Ouvert (scénario prêt : `run UR-209`, `051d0516`)
- **Origine** : PAR-PERM-03, [ADR 0019](adr/0019-permissions.md) § 5 ; hypothèses HO1 à HO5 de [`rest-validation.md`](technical/rest-validation.md)
- **Concerne** : `PUT /channels/{channel_id}/permissions/{overwrite_id}`, `PATCH /channels/{channel_id}` ; `50013` ; M4-REST-05C
- **Hypothèse** : seuls les bits ajoutés à ce que l'overwrite porte déjà sont jugés ; le bot peut accorder ce qu'il a dans la guilde **ou** dans la catégorie parente ; un overwrite du salon qui lui donne `MANAGE_ROLES` lève toute limite (documenté), que cet overwrite vise le bot, un de ses rôles ou `@everyone` (supposé).
- **Procédure** (bot non administrateur, avec `MANAGE_ROLES`) :
  1. Sans `MANAGE_MESSAGES`, sur un overwrite existant qui le refuse déjà : `PUT` du même overwrite avec `SEND_MESSAGES` accordé en plus.
  2. La catégorie refuse au bot un bit qu'il a dans la guilde : `PUT` qui accorde ce bit sur un salon enfant.
  3. Un overwrite du salon accorde `MANAGE_ROLES` à un rôle du bot : `PUT` d'un bit que le bot n'a pas, puis du bit `MANAGE_ROLES`. Refaire le second à la **création** d'un salon.
  4. `PATCH` qui déplace le salon vers une catégorie accordant un bit au bot, et pose ce bit dans le même corps.
  5. `PATCH` d'une liste avec un bit interdit puis une cible inconnue ; puis d'une liste qui cite deux fois la même cible.
- **Résultat attendu** : 1, 2 et 4 ⇒ accepté ; 3 ⇒ 204 deux fois, puis 403 `50013` à la création ; 5 ⇒ 403 `50013`, puis 200 avec la dernière entrée.
- **Si différent** : « Overwrites » de [`state.md`](technical/state.md).
- **Réponse** : _(à remplir)_

### UR-212 — Permissions d'un salon : cas limites (`test-manuel`, complète UR-209)

- **Statut** : Ouvert (scénario prêt : `run UR-212`, `785f0a64`)
- **Origine** : M4-REST-05C (`1ab7401` à `2106df7`) ; hypothèses HO6 à HO10 de [`rest-validation.md`](technical/rest-validation.md)
- **Concerne** : `PUT`/`DELETE /channels/{channel_id}/permissions/{overwrite_id}`, `POST`/`PATCH /guilds/{guild_id}/channels`, `PATCH /guilds/{guild_id}/members/{user_id}` ; `50003`, `50013`
- **Procédure** :
  1. `PUT` d'un overwrite sans `type`, pour un rôle, puis pour un membre.
  2. Créer un salon avec `permission_overwrites: []` sous une catégorie qui a des permissions propres.
  3. `PUT`, puis `DELETE` d'un overwrite sur un DM.
  4. Guilde où l'application est installée sans utilisateur bot : interaction dans un salon qui modifie les permissions d'`@everyone` ; relever `app_permissions`.
  5. Membre en vocal : rendre muet quand `MUTE_MEMBERS` n'est refusé au bot que dans ce salon ; puis, avec `MUTE_MEMBERS` mais sans `CONNECT` dans ce salon.
  6. Déplacer un membre quand `MOVE_MEMBERS` n'est refusé au bot que dans le salon de départ.
  7. `PATCH /guilds/{guild_id}/channels` avec le `parent_id` actuel et `lock_permissions: true`, sans puis avec `MANAGE_ROLES`.
  8. Membre sans rôle administrateur, à qui un overwrite du salon accorde `ADMINISTRATOR` (si Discord l'accepte) : chercher dans ce salon une commande à `default_member_permissions: "0"`, puis une à `"8"` ; y invoquer aussi une commande sans restriction et relever `member.permissions`.
- **Résultat attendu (fake)** : 1 ⇒ 204 deux fois ; 2 ⇒ liste vide, rien n'est copié ; 3 ⇒ 403 `50003` deux fois ; 4 ⇒ `app_permissions` reflète l'overwrite ; 5 ⇒ 403 `50013` deux fois (sans `CONNECT`, les autres permissions du salon vocal tombent, `permissions.mdx`) ; 6 ⇒ membre déplacé ; 7 ⇒ 403 `50013`, puis 204 avec une liste inchangée ; 8 ⇒ aucune des deux commandes ; `member.permissions` contient le bit 8, sans autre permission ajoutée.
- **Si différent** : `State/FakeDiscordState.Overwrites.cs`, `CheckMemberUpdateUnderLock` et leurs tests.
- **Réponse** : _(à remplir)_

### UR-210 — Mentions sans `MENTION_EVERYONE`, op 4 et events réservés (`test-manuel`)

- **Statut** : Ouvert (scénario prêt : `run UR-210`, `e2ba4446` ; mentions (1, 2, 3.b à 3.f) à la main)
- **Origine** : PAR-PERM-03, [ADR 0019](adr/0019-permissions.md) § 2 et § 7 ; HM1 à HM4, HG1 à HG4
- **Concerne** : routes de messages, exécution d'un webhook, réponses d'interaction ; `op 4`, `GUILD_BAN_*`, `INVITE_*` ; M1-REST-03C, PAR-PERM-02, PAR-PERM-04, M4-REST-05E
- **Hypothèse / décision** : sans `MENTION_EVERYONE`, le message part sans erreur, mais ne mentionne ni `@everyone` ni un rôle non mentionnable. La permission est celle du bot, du bot créateur pour un webhook entrant, et l'`app_permissions` pour une interaction (ce dernier cas ne vient que du changelog de 2022).
- **Procédure** :
  1. Bot sans `MENTION_EVERYONE` : envoyer `@everyone` et un rôle non mentionnable ; puis éditer un message pour les y ajouter.
  2. Même contenu, avec `tts: true`, par un webhook créé par un utilisateur, puis par un webhook créé par le bot :
     a. sans `MENTION_EVERYONE` ni `SEND_TTS_MESSAGES` ;
     b. avec les deux, mais sans `SEND_MESSAGES` ;
     c. envoi avec la permission, puis sans elle édition qui remet `@everyone` ;
     d. bot expulsé, si le webhook existe encore ;
     e. bot en timeout.
  3. Même bot, réponses d'interaction : `@everyone` et un rôle non mentionnable, `tts: true`, `allowed_mentions.parse: ["everyone","roles"]` ; relever aussi `app_permissions` et `tts` :
     a. sans `MENTION_EVERYONE` ni `SEND_TTS_MESSAGES` : réponse, followup, édition d'`@original` ;
     b. bouton (callback 7) sur un panneau posté quand le bot avait la permission ;
     c. permission accordée entre l'interaction et un followup ;
     d. DM du bot, puis group DM ;
     e. application installée par l'utilisateur seulement, invocateur avec puis sans `MENTION_EVERYONE`, et avec puis sans `SEND_TTS_MESSAGES` ;
     f. application installée sans utilisateur bot, `@everyone` ayant les deux permissions.
  4. Op 4 vers un salon vocal plein, sans puis avec `MOVE_MEMBERS` ; op 4 sans `CONNECT`.
  5. Bot sans `BAN_MEMBERS` ni `VIEW_AUDIT_LOG` pendant qu'un tiers bannit ; sans `MANAGE_CHANNELS` pendant qu'un tiers crée une invitation ; bot en timeout pendant qu'un tiers bannit.
  6. `PATCH` d'un membre vers un salon vocal plein, bot avec `MOVE_MEMBERS` et `CONNECT`.
- **Résultat attendu** : 1 ⇒ 200, `mention_everyone` faux, rôle absent de `mention_roles` ; 2 ⇒ webhook d'un utilisateur : tout est gardé ; du bot : a, d et e, rien ne mentionne et `tts` est faux, sans erreur ; b, tout est gardé ; c, `mention_everyone` faux ; 3 ⇒ aucune erreur ; a, b et c : ni `mention_everyone`, ni le rôle (b : retirés au clic ; c : la permission accordée après coup ne compte pas), `tts` faux pour a et c ; d : `mention_everyone` et `tts` vrais ; e : selon l'invocateur ; f : tout est gardé, `tts` compris ; 4 ⇒ aucun `VOICE_STATE_UPDATE` sans la permission, ni fermeture ; 5 ⇒ aucun `GUILD_BAN_ADD`, aucun `INVITE_CREATE` ; 6 ⇒ 200, membre déplacé.
- **Si différent** : « Permissions de mention » et « Ce que la Gateway dit au bot » de [`state.md`](technical/state.md).
- **Réponse** : _(à remplir)_

### UR-213 — Permissions des messages : refus selon le contenu (`test-manuel`, complète UR-210)

- **Statut** : Ouvert (scénario prêt : `run UR-213`, `effb91e8`)
- **Origine** : M1-REST-03C (`c1de33b`) ; hypothèses HM5 à HM9 de [`rest-validation.md`](technical/rest-validation.md), « Permissions des messages »
- **Concerne** : routes `/channels/{channel_id}/messages` ; `50013`, `160002`, `50173` ; `MessagePermissionTests`
- **Procédure**, avec un bot sans `ADMINISTRATOR`, la permission visée étant refusée par un overwrite du salon :
  1. Envoyer un embed (sans `EMBED_LINKS`), un fichier (sans `ATTACH_FILES`), un sondage (sans `SEND_POLLS`), un message vocal (sans `SEND_VOICE_MESSAGES`, mais avec `ATTACH_FILES` ; puis sans les deux).
  2. Envoyer avec `tts: true` sans `SEND_TTS_MESSAGES`.
  3. Sans `SEND_MESSAGES`, modifier le texte d'un message du bot ; puis, sans `EMBED_LINKS`, y ajouter un embed.
  4. `PATCH` du message d'un autre avec `{}`, sans `MANAGE_MESSAGES`.
  5. Sans `READ_MESSAGE_HISTORY`, répondre à un message, puis en transférer un depuis ce salon.
  6. Guilde neuve : relever les permissions d'`@everyone`, dont `SEND_POLLS` et `SEND_VOICE_MESSAGES`.
  7. Sans `SEND_MESSAGES` mais avec `MENTION_EVERYONE`, modifier un message du bot pour y ajouter `@everyone`.
- **Résultat attendu (fake)** : 1 ⇒ 403 `50013`, et `50173` pour le message vocal (code documenté, emploi et statut supposés), `50013` s'il manque aussi `ATTACH_FILES` ; 2 ⇒ 200, `tts: false` ; 3 ⇒ 200, puis 403 `50013` ; 4 ⇒ 403 `50013` ; 5 ⇒ `160002` (documenté ; statut 403 supposé), puis 200 (`160009` laisse un doute) ; 6 ⇒ absents dans le fake, à comparer ; 7 ⇒ 200, `mention_everyone` vrai.
- **Si différent** : « Permissions des messages » de [`rest-validation.md`](technical/rest-validation.md) et `MessagePermissionTests` ; pour 6, les permissions par défaut du seed.
- **Réponse** : _(à remplir)_

### UR-217 — Hosting : signature Ed25519 écrite en C# plutôt que libsodium (`décision`)

- **Statut** : Ouvert
- **Origine** : M5-ADR-10 (`0118c45`), ADR 0010
- **Concerne** : `hosting:http-interactions`
- **Hypothèse / décision** : pour signer les fausses interactions HTTP, le cœur portera environ 150 lignes de code managé (RFC 8032), vérifiées par les vecteurs de la RFC et par libsodium dans les tests. .NET 10 n'offre pas d'Ed25519. La clé est jetable et ne protège rien. Elle est dérivée de l'ID d'application : deux fakes de même ID signent de la même clé.
- **Alternatives** : P/Invoke vers libsodium (environ 40 lignes), au prix d'un appel natif dans le cœur. Le bot testé garde de toute façon besoin de libsodium, que NetCord exige pour vérifier la signature.
- **Réponse** : _(à remplir)_

### UR-218 — Hosting : API publique et contenu des packages (`décision`)

- **Statut** : Ouvert
- **Origine** : M5-ADR-10 (`0118c45`), ADR 0010 ; revient sur un rejet de l'ADR 0008, § 2
- **Concerne** : `Enx.NetCord.Testing`, `Enx.NetCord.Testing.Hosting`
- **Hypothèse / décision** : (1) le cœur expose `Token`, `PublicKey` et trois `Create…Configuration`. (2) La voie HTTP (`request.PostAsync`, `Interactions.PingAsync`) est dans le cœur et prend le `HttpClient` du test ; pas d'aide `WebApplicationFactory`. (3) Le package Hosting ne dépend que du cœur et de `NetCord.Hosting` : ni ASP.NET, ni harnais Services. (4) Les webhook events HTTP restent hors de ce jalon.
- **Alternatives** : `InternalsVisibleTo` vers le package Hosting ; voie HTTP dans le package Hosting, avec ASP.NET.
- **Réponse** : _(à remplir)_

### UR-219 — Hosting : démarrage, erreurs et attente (`décision`)

- **Statut** : Ouvert
- **Origine** : M5-ADR-10 (`0118c45`), ADR 0010
- **Concerne** : `AddFakeDiscord`, `host.StartAsync()`, `DispatchAsync`, `PostAsync`
- **Hypothèse / décision** : (1) `AddFakeDiscord` s'appelle en dernier ; un oubli ou un mauvais ordre lève une exception au lieu de laisser le bot joindre le vrai Discord. (2) `host.StartAsync()` rend la main quand le bot est prêt ; un intent privilégié non activé fait échouer le démarrage. (3) Avec le vrai host, l'exception d'un handler va dans ses journaux et n'est pas relancée par `DispatchAsync` (limite des options de NetCord). (4) En HTTP, l'attente s'arrête à la réponse ; la suite s'attend par `WaitForAsync`. Une signature valide suivie d'un statut d'erreur lève une exception. (5) Pendant une livraison HTTP, un followup ou une édition envoyé par le bot attend que sa réponse soit enregistrée, sinon il serait refusé à tort (`10015`). Limite : un bot qui attend un followup **avant** de répondre reste bloqué jusqu'à l'annulation du test ou au délai du `HttpClient`, puis reçoit un message qui nomme la faute ; Discord, lui, refuse aussitôt. Autre limite (M5-02) : un endpoint écrit à la main qui oublie `CompleteAsync()` après un corps complet n'est pas détecté. (6) M5-01 : un host qui contient aussi un client NetCord construit à la main, sans le jeton du fake, refuse de démarrer. Un bot qui a volontairement un second client doit le remplacer dans ses tests. (7) Limite : la garde ne reconnaît un client qu'à son jeton et ne voit ni un `WebhookClient` construit sans client REST, ni un client enregistré avec une clé, ni un `RestClient` construit avec le jeton du fake mais sans sa configuration ; ceux-là contacteraient le vrai Discord. Documenté, non refusé.
- **Alternatives** : (2) laisser le test appeler `WaitForReadyAsync` ; (4) un middleware de suivi, absent en production ; (5) remplacer le parseur de NetCord côté serveur, ce qui n'exercerait plus la vérification de signature.
- **Réponse** : _(à remplir)_

### UR-220 — Forme des interactions HTTP envoyées par Discord (`test-manuel`)

- **Statut** : Ouvert (hors de portée de la sonde : il faut un endpoint public)
- **Origine** : M5-ADR-10 (`0118c45`) ; hypothèses H4 à H7 de `docs/technical/hosting.md`
- **Concerne** : `interaction:1`, `callback:1`, `hosting:http-interactions`
- **Hypothèse** : horodatage en secondes Unix décimales ; `User-Agent` `Discord-Interactions/1.0 (+https://discord.com)` ; `PING` avec `user` et `entitlements`, que NetCord lit alors que les docs ne montrent que `type`.
- **Procédure** : avec une application de test, pointer « Interactions Endpoint URL » vers un endpoint public qui journalise.
  1. Enregistrer l'URL ; relever les en-têtes et le corps du `PING`, dont `user.id`, `app_permissions` et `attachment_size_limit` (l'ID d'utilisateur du fake est donné de mémoire).
  2. Lancer une commande et répondre 202 sans corps ; relever ce que voit l'utilisateur, puis répondre par REST.
- **Résultat attendu** : 1 ⇒ comme l'hypothèse ; 2 ⇒ Discord accepte le 2xx vide et la réponse REST s'affiche.
- **Si différent** : en-têtes et payload de `PostAsync` et `PingAsync` (M5-02).
- **Réponse** : _(à remplir)_

### UR-216 — Permissions des invitations (`test-manuel`, complète UR-088)

- **Statut** : Ouvert (sonde prête : `run UR-216`, MP-RUN-20)
- **Origine** : M4-REST-03C (`9675c0f`) ; hypothèses HI1 à HI4 de [`rest-validation.md`](technical/rest-validation.md), « Permissions »
- **Concerne** : `POST` et `GET /channels/{channel_id}/invites`, `GET /guilds/{guild_id}/invites`, `DELETE /invites/{code}` ; `50013` ; `InvitePermissionTests`
- **Hypothèse / décision** : refus `50013`, avant le corps et le type de salon. HI1 : `MANAGE_ROLES` pour `role_ids` se juge dans la guilde, pas par un overwrite ; une liste vide n'exige rien. HI2 : « higher permissions » désigne la hiérarchie des rôles, pas leurs bits ; `@everyone` et les ID inconnus sont ignorés. HI3 : `DELETE` avec le seul `MANAGE_CHANNELS` d'un salon non vu répond `50013`, non `50001`. HI4 : la liste de la guilde inclut les salons non vus.
- **Procédure**, avec un bot sans `ADMINISTRATOR` :
  1. Sans `CREATE_INSTANT_INVITE` : `POST` avec `max_uses: 1000`, puis sur une catégorie.
  2. Avec `CREATE_INSTANT_INVITE`, `POST` avec `role_ids` : sans `MANAGE_ROLES`, puis donné par overwrite seulement, puis par rôle ; dans ce dernier cas, essayer un rôle au-dessus du bot, le propre rôle du bot, un rôle plus bas qui porte des permissions que le bot n'a pas, `@everyone`, un ID inconnu.
  3. Avec `VIEW_AUDIT_LOG` seul : `GET` de la liste de la guilde ; relever les champs et la présence des salons cachés au bot.
  4. Refuser `VIEW_CHANNEL` sur un salon qui porte une invitation : `DELETE` avec `MANAGE_CHANNELS`, puis avec `MANAGE_GUILD`.
- **Résultat attendu (fake)** : 1 ⇒ `50013` les deux fois ; 2 ⇒ `50013` sans `MANAGE_ROLES`, avec l'overwrite seul, pour le rôle au-dessus et pour celui du bot ; 200 pour les autres ; 3 ⇒ pas de métadonnées, salons cachés listés ; 4 ⇒ `50013`, puis 200.
- **Si différent** : `State/FakeDiscordState.Invites.cs`, ses tests et les notes de parité.
- **Réponse** : _(à remplir)_

### UR-214 — Salons que le bot ne voit pas : ce que la Gateway envoie (`test-manuel`)

- **Statut** : Ouvert (sonde prête : `run UR-214`, MP-RUN-20)
- **Origine** : M4-REST-05E (`e51e080`) ; ADR 0019 § 7
- **Concerne** : `channel-visibility`, `GUILD_CREATE`, `CHANNEL_CREATE`, `CHANNEL_UPDATE`, `CHANNEL_DELETE` ; `ChannelVisibilityTests`
- **Hypothèse / décision** : un salon non vu arrive masqué (documenté) ; ses messages, réactions, pins et saisies ne sont pas envoyés ; `VOICE_STATE_UPDATE`, `WEBHOOKS_UPDATE` et `INTERACTION_CREATE` le sont toujours.
- **Procédure**, avec un bot non administrateur, connecté avec les intents de messages, réactions, saisie et vocal :
  1. Lui retirer `VIEW_CHANNEL` sur un salon par overwrite, puis par rôle, puis sur la catégorie ; relever les events et leur ordre.
  2. Dans ce salon, un tiers écrit, édite, réagit, épingle, saisit et supprime.
  3. Rendre la vue ; relever les events, ceux de la catégorie compris.
  4. Relever tous les champs d'un salon masqué dans `GUILD_CREATE`.
  5. Un tiers entre dans un salon vocal non vu ; modifier un webhook d'un salon non vu.
  6. Y lancer une commande du bot, avec une réponse publique puis éphémère.
- **Résultat attendu (fake)** : 1 ⇒ un `CHANNEL_UPDATE` masqué par salon, après l'event de la cause ; 2 ⇒ aucun event ; 3 ⇒ `CHANNEL_UPDATE` complets, par ID croissant, catégories en dernier si elles n'ont pas été modifiées elles-mêmes ; 4 ⇒ autres champs vides ou à zéro ; 5 ⇒ `VOICE_STATE_UPDATE` et `WEBHOOKS_UPDATE` reçus ; 6 ⇒ `INTERACTION_CREATE` en clair, `MESSAGE_CREATE` pour la seule réponse éphémère.
- **Si différent** : `State/FakeDiscordState.BotView.cs` et ses tests.
- **Réponse** : _(à remplir)_

### UR-211 — Permissions qu'exige toute commande : `USE_APPLICATION_COMMANDS` et `SEND_MESSAGES` (`test-manuel`)

- **Statut** : Ouvert
- **Origine** : M2-11C (`8cdfbb7`)
- **Concerne** : `interaction:2/*`, `interaction:4`, `rule:ephemeral`, `services:application-commands` ; `CommandInvocationPermissionTests`
- **Hypothèse / décision** : si l'application est installée dans la guilde, un membre sans `USE_APPLICATION_COMMANDS` ou sans `SEND_MESSAGES` n'a aucune commande ; si elle n'est installée que par lui, la commande passe et répond en éphémère, sauf une commande `USER` sans `SEND_MESSAGES`, refusée (« Permission Denied », documenté). `SEND_MESSAGES` pour les commandes slash et `MESSAGE` ne vient que d'un mainteneur de Discord (`discord-api-docs`, discussion 5097, 2022) ; la différence entre application installée et externe, que du centre d'aide. Ni l'installation par l'utilisateur ni une permission de commande ne remplacent `USE_APPLICATION_COMMANDS`.
- **Procédure**, avec un membre ordinaire et une commande de chaque type (slash, `USER`, `MESSAGE`) qui répond publiquement :
  1. guilde avec l'application, sans `USE_APPLICATION_COMMANDS` ;
  2. même cas, le membre ayant aussi installé l'application, puis étant autorisé dans Paramètres du serveur > Intégrations ;
  3. guilde avec l'application, sans `SEND_MESSAGES` ; cliquer aussi sur un bouton de l'application ;
  4. guilde sans l'application (installée par le membre), sans `USE_APPLICATION_COMMANDS` ;
  5. même guilde, sans `SEND_MESSAGES`.
- **Résultat attendu** : 1 et 2 ⇒ aucune commande ; 3 ⇒ aucune commande, mais le bouton répond ; 4 ⇒ réponses avec le drapeau 64 ; 5 ⇒ drapeau 64 pour slash et `MESSAGE`, « Permission Denied » pour `USER`.
- **Si différent** : `State/FakeDiscordState.CommandVisibility.cs` et `CommandInvocationPermissionTests`.
- **Réponse** : _(à remplir)_

## Traités

### UR-242 — Journal d'audit : API et limites (`décision`)

- **Statut** : Traité (2026-12-30), décisions 1 à 7 confirmées par l'utilisateur
- **Origine** : M4-ADR-23, ADR 0023 (« Proposée »)
- **Concerne** : `Ban`, `RemoveMember`, `SetMemberRoles`, `SetMemberNickname`, `SetMemberTimeout`, `SetMemberMute`, `SetMemberDeaf`, `DeleteInvite`, `DeleteMessage` ; M4-REST-08A à 08F
- **Hypothèse / décision** : 1. neuf gestes du seed prennent `moderatorId` et `reason`, facultatifs ; un geste sans modérateur n'écrit aucune entrée, alors que Discord en écrit une. Un modérateur qui agit sur lui-même écrit une entrée, sauf départ et message supprimé par son auteur. 2. Le test lit le journal par `GetGuildAuditLogAsync` et l'event : ni lecteur `discord.AuditLog`, ni assertion dédiée. 3. Suppressions répétées réunies en une entrée pendant cinq minutes (durée rapportée par des tiers) ; rétention de 45 jours appliquée à la lecture. 4. `changes` tirés des champs que le fake garde ; actions 21, 28, 41, 80 à 82, 121, 130 et suivantes jamais produites. 5. Raison de plus de 512 caractères refusée sur toute écriture du bot. 6. Un bot connecté avec *Guild Moderation* reçoit un event de plus par geste journalisé : un test qui compte les events peut changer. 7. Les paramètres facultatifs ajoutés ne changent rien à un appel, mais un geste passé comme groupe de méthodes (`Action<ulong> a = channel.DeleteMessage;`) doit devenir une lambda.
- **Alternative** : propriétaire de la guilde pour auteur par défaut ; une portée `ActingAs(membre)`.
- **Réponse** : 2026-12-30 : ok. Un geste du seed sans modérateur n'écrit aucune entrée ; pas d'auteur par défaut. ADR 0023 à accepter (M4-ADR-22-ACC).

### UR-238 — Événements planifiés, scènes et auto-modération : API et limites (`décision`)

- **Statut** : Traité (2026-12-30), décisions 1 à 6 confirmées par l'utilisateur
- **Origine** : M4-ADR-22, ADR 0022 (« Proposée »)
- **Concerne** : `SeededGuild`, `SeededTextChannel`, `SeededVoiceChannel`, `SeededThread` ; M4-REST-07A à 07E
- **Hypothèse / décision** : 1. le fake enregistre et valide les règles d'auto-modération sans juger aucun contenu ; le test déclenche une règle par `TriggerAutoModeration`, qui rend `null` si le message est bloqué. Une règle mal écrite n'est pas détectée, et un message du bot n'est jamais bloqué. 2. Douze gestes de seed, par ID, sans poignée d'événement ; la règle s'écrit avec `AutoModerationRuleProperties` de NetCord. 3. Un événement externe suit ses heures ; un événement vocal ou de stage attend qu'on le démarre. Récurrence et fins automatiques (salon vide) absentes. 4. Un événement terminé reste lisible par son ID. 5. Passer un événement en externe par `ModifyGuildScheduledEventAsync` est refusé : les docs exigent `channel_id: null`, que NetCord n'envoie pas (UR-239, étape 7). 6. `custom_message` jusqu'à 300 caractères (spec) et non 150 (docs).
- **Alternative** : juger `keyword_filter` et les regex dans le fake (coûteux, syntaxe Rust) ; une poignée `SeededScheduledEvent`.
- **Réponse** : 2026-12-30 : ok. Le fake ne juge aucun contenu ; `TriggerAutoModeration` déclenche une règle. L'hypothèse du point 5 reste à observer (UR-239, étape 7). ADR 0022 à accepter (M4-ADR-22-ACC).

### UR-236 — Sonde : terminer un sondage du bot (`décision`)

- **Statut** : Traité (2026-12-30), alternative retenue par l'utilisateur
- **Origine** : MP-POLL-01 ; ADR 0015 § 7 et § 9
- **Concerne** : `tools/Enx.NetCord.Testing.Probe/Rest/SideEffectRoutes.cs` ; UR-233, étapes 2, 3, 7.b et 10
- **Hypothèse / décision** : la sonde refuse la route `expire`, car la fin d'un sondage publie un message qui mentionne son auteur, et `answers/5`, dont le numéro est lu comme un ID. On garde ces refus : assouplir une garde de sûreté demande ton accord. Ces étapes restent manuelles.
- **Alternative** : une exception nommée, limitée à un sondage que le bot a créé pendant la run (il ne mentionne alors que lui-même) ; tâche MP-ADR-15I.
- **Réponse** : 2026-12-30 : ok pour l'exception nommée, limitée à un sondage que le bot a créé pendant la run ; amendement en MP-ADR-15I, puis code de la sonde.

### UR-235 — Messages d'un salon : lecture, attente et assertions (`décision`)

- **Statut** : Traité (2026-12-30), décisions 1 à 8 confirmées par l'utilisateur
- **Origine** : M5-ERGO-01, M3-ADR-12D ; amendement 12E de l'ADR 0012 (« Proposé », `d8c64111`, `3599e8dd`)
- **Concerne** : `discord.Messages`, `ChannelMessages`, `ChannelMessagesAssertions` ; `docs/technical/assertions.md`, « Messages d'un salon »
- **Hypothèse / décision** :
  1. La lecture vient de l'état : un message envoyé puis supprimé n'est plus dans `Sent` (alternative : un journal des envois).
  2. `Sent` suit l'auteur et le type : un message du bot posé par le seed en fait partie, un avis d'épinglage non, une réponse différée encore en attente non plus (elle reste dans `All`).
  3. Les assertions s'appellent `ShouldHaveSent…`, comme celles des frames Gateway (alternative : `ShouldHaveSentMessage…`).
  4. Elles portent sur la photographie `discord.Messages.In(id)` (alternative : `discord.Messages.ShouldHaveSentOnce(id, …)`).
  5. `WaitForAsync` prend une condition sur la photographie entière, comme celle des interactions (alternative : `WaitForSentAsync(predicate)`).
  6. La lecture constate les échéances du salon (archivage d'un fil, fin d'un sondage), comme `GetResult`.
  7. Le message d'échec cite les dix dernières requêtes refusées, sans filtre par salon.
  8. Un handler `MESSAGE_CREATE` qui lève n'interrompt pas `WaitForAsync`, qui attend jusqu'au délai du test (à traiter avec UR-156 si tu veux l'inverse).
- **Livré** : M5-ERGO-01A et 01B (`4758cb07`) ; utilisé dans les samples par M5-ERGO-01C.
- **Retours d'usage** (M5-ERGO-01C) : rien ne dit « le bot n'a rien envoyé nulle part » (`ShouldNotHaveSent` juge un seul salon ; `Recorded.ShouldNotHaveRequested` reste la voie) ; la note d'échec conseille `FlushAsync` même quand l'attente est déjà faite.
- **Si différent** : réviser l'amendement 12E, puis le code, les samples et les guides.
- **Réponse** : 2026-12-30 : ok. La lecture montre l'état actuel du salon, sans journal des envois. Amendement 12E à accepter (M3-ADR-12E-ACC).

### UR-111 — API des composants d'un message seedé (`décision`)

- **Statut** : Traité (2026-12-20)
- **Origine** : M2-05C, [amendement 04I de l'ADR 0004](adr/0004-fake-discord-public-api.md#amendement-04i--composants-dun-message-seedé) (merge `5b433b0`) ; implémentation : M2-05E, puis M2-05F
- **Concerne** : `SeededMessageOptions.Components`, `SeededMessageOptions.ComponentsV2` (API publique) ; `Message(…, options)` des trois poignées ; `interaction:3/button`, `interaction:2/message`, `component:1`, `GET /channels/{channel_id}/messages/{message_id}` (notes) ; `docs/technical/state.md` « À implémenter (M2-05C) »
- **Hypothèse / décision** : un test peut seeder un message du bot porteur de composants, puis simuler un clic dessus. Six choix :
  1. `Components` prend les types de NetCord (`IEnumerable<IMessageComponentProperties>?`, ceux qu'un bot passe à `MessageProperties.Components`), sérialisés sans réflexion par leur `WriteTo` public. Alternative : un modèle propre au fake, indépendant de NetCord mais à maintenir.
  2. `IS_COMPONENTS_V2` se pose par un booléen explicite `ComponentsV2` (au moins un composant, `content` vide). Alternatives : le déduire des types du premier niveau, ou une option `MessageFlags Flags`.
  3. Contrôle strict : le seed refuse ce que le REST refuserait (`ArgumentException` citant chemin, code et message).
  4. Auteur limité au bot (`resources/webhook.mdx`).
  5. Changement de comportement : tout message de l'état a une liste de composants (vide par défaut, rendue `components: []`) ; un clic sur un composant absent d'un message seedé lèvera `InvalidOperationException`.
  6. `ComponentsV2` avec un `content` non vide est refusé par le seed (`resources/message.mdx`) ; le REST du fake le refuse aussi depuis M2-06.
- **Réponse** : validé par l'utilisateur le 2026-12-20 : les six choix tels quels. Tâches : M2-05G (amendement 04I « Accepté »), M2-05E (implémentation, débloquée).

### UR-109 — API des assertions sur `ServiceExecutionResult` (`décision`)

- **Statut** : Traité (2026-12-20)
- **Origine** : M2-14D, [amendement 12C de l'ADR 0012](adr/0012-agnostic-assertions.md) « Accepté » (merge `e781696`) ; suite d'UR-100
- **Concerne** : `ServiceExecutionResultAssertions` (API publique, livrée par M2-14E, merge `ace20b1` ; tests `ServiceExecutionResultAssertionsTests`) ; `services:execution-result` ; `docs/technical/services.md` ; sample M2-T-01C
- **Hypothèse / décision** : trois méthodes, `ShouldHaveSucceeded()`, `ShouldHaveFailed()` et `ShouldHaveFailed<TFailResult>()`, acceptées sans tour de validation, car elles restent dans le cadre d'UR-100. Quatre choix d'ergonomie sont révisables :
  1. `ShouldHaveSucceeded()` rend `result.Interaction`, ce qui permet d'enchaîner les assertions de 12B (`result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(…)`). Alternatives : rendre le `ServiceExecutionResult`, ou ne rien rendre.
  2. Une surcharge non générique `ShouldHaveFailed()` (tout `IFailResult`) s'ajoute aux deux méthodes nommées par UR-100. Alternative : n'avoir que `ShouldHaveFailed<IFailResult>()`.
  3. Pas de prédicat ni de surcharge `string message` : le `Message` se vérifie sur la valeur rendue. Ils pourraient s'ajouter plus tard sans rupture.
  4. Le message d'échec ne reprend pas le bloc d'état complet de l'interaction, car son formateur est interne au cœur et l'ADR 0008 exclut l'`InternalsVisibleTo`. Alternative : exposer publiquement ce formateur, ce qui demanderait un amendement.
- **Réponse** : validé par l'utilisateur le 2026-12-20 : les quatre choix tels quels. Aucune tâche nouvelle ; le sample suit avec M2-T-01C.

### UR-107 — `attachment://nom` sans pièce jointe de ce nom : laissé tel quel (`décision`)

- **Statut** : Traité (2026-12-19)
- **Origine** : M1-REST-03D (branche `feat/M1-REST-03D`)
- **Concerne** : `POST`/`PATCH …/messages` (embeds), et depuis M2-19 les messages d'interaction (callbacks 4 et 7, followups, éditions à jeton) ; tests `AttachmentUrlRewriteTests`, `InteractionAttachmentUrlRewriteTests` ; `State/AttachmentLinks.cs`
- **Hypothèse / décision** : les URL `attachment://nom` d'un embed (image, miniature, icônes du pied et de l'auteur) sont réécrites en URL CDN de la pièce de ce nom. Sans pièce de ce nom, l'URL reste telle quelle, car les docs sont muettes. Autre choix possible : refuser en `50035`.
- **Réponse** : validé par l'utilisateur le 2026-12-19 : laissé tel quel. Aucune tâche nouvelle (M2-19 étend la réécriture aux routes d'interaction).

### UR-101 — Commande *ad hoc* seulement si aucune commande n'est visible, tous types confondus (`décision`)

- **Statut** : Traité (2026-12-19)
- **Origine** : M2-11 (branche `feat/M2-11`, relecture APPROVE) ; [ADR 0007](adr/0007-interaction-model.md) § 1
- **Concerne** : `interaction:2/chat_input`, `interaction:2/user`, `interaction:2/message`, `interaction:4` ; tests `CommandRegistryValidationTests`, `ApplicationCommandHarnessTests`, `RegisteredCommandInteractionTests.ExecuteAsync_UnregisteredCommandWhereNoCommandIsVisible_KeepsItsStableAdHocId` ; `docs/technical/interactions.md`, « Validation contre le registre »
- **Hypothèse / décision** : une requête de commande n'est *ad hoc* (validation structurelle seule, `data.id` stable par nom et type) que si **aucune** commande n'est visible dans le salon (guilde du salon et globales utilisables), quel que soit son type. Si une seule commande est visible, même d'un autre type, un nom inconnu lève `InvalidOperationException` en listant les noms visibles. C'est la lecture littérale de l'ADR, et elle attrape une faute de type dans le test. Conséquences :
  - une commande enregistrée dans la guilde A et invoquée dans la guilde B, où rien n'est visible, devient *ad hoc* au lieu d'être refusée ;
  - un test qui enregistre une commande et en invoque une autre, non enregistrée, dans la même guilde échoue désormais.
  Autre lecture possible : « aucune commande visible **du même type** ».
- **Réponse** : validé par l'utilisateur le 2026-12-19 : lecture littérale de l'ADR (tous types confondus), telle que livrée. Aucune tâche.

### UR-100 — Sample : succès d'une exécution vérifié avec la bibliothèque de test, faute d'assertion sur `ServiceExecutionResult` (`décision`)

- **Statut** : Traité (2026-12-19)
- **Origine** : M2-T-01 (merge `c87a8d5`, relecture APPROVE)
- **Concerne** : `samples/SampleBot.Tests` (`CommandTests`, `ResetButtonTests`, `FeedbackModalTests`) ; [ADR 0008](adr/0008-services-harness.md) ; amendement 12B de l'[ADR 0012](adr/0012-agnostic-assertions.md) ; `docs/technical/services.md`
- **Hypothèse / décision** : le sample vérifie qu'une exécution a réussi avec `Assert.IsNotAssignableFrom<IFailResult>(result.Execution)` (xUnit). C'est l'idiome de l'ADR 0008, et l'amendement 12B laisse `Execution`, un type NetCord, à la bibliothèque de test de l'utilisateur. Le test-engineer trouve cette ligne lourde à répéter dans un sample qui sert de vitrine. Proposition : des assertions `ShouldHaveSucceeded()` / `ShouldHaveFailed<TFailResult>()` sur `ServiceExecutionResult`, ce qui demande un nouvel amendement de l'ADR 0012 (architect), puis l'implémentation.
- **Réponse** : « ajouter », validé par l'utilisateur le 2026-12-19. Tâches : M2-14D (amendement de l'ADR 0012, architect), M2-14E (implémentation), M2-T-01C (sample).

### UR-099 — `Interaction.Guild` en voie directe : forme fixe, intents par défaut de NetCord (`décision`)

- **Statut** : Traité (2026-12-19)
- **Origine** : M2-10 (branche `feat/M2-10`, relecture APPROVE)
- **Concerne** : `field:guild-context`, `harness:direct-gateway-transport`, `services:*` (`Context.Guild`) ; `Interactions/InteractionGuildCache.cs` ; tests `InteractionGuildTests`, `HarnessGuildTests` ; `docs/technical/interactions.md`, section « `Interaction.Guild` »
- **Hypothèse / décision** : en transport `Gateway`, la guilde passée à NetCord est la `GuildProjection` de l'état écrite comme un `GUILD_CREATE` d'une session aux intents **par défaut de NetCord** (`AllNonPrivileged`, sans `GUILD_PRESENCES`, `large_threshold` 50) : `Guild.Users` ne contient que le bot (et, depuis M3-07, les membres en vocal), quels que soient les intents du `GatewayClient` que le test aurait configuré. En transport `Http` et en DM : `null` (comme le vrai NetCord, sans cache). Alternative : lire les intents dans les options du fake ou du harnais (API publique, donc amendement d'ADR par l'architect) pour qu'un bot avec `GuildPresences` voie tous les membres.
- **Réponse** : validé par l'utilisateur le 2026-12-19, tel que livré (intents par défaut de NetCord). Aucune tâche ; à rouvrir si un besoin réel apparaît.

### UR-097 — API des assertions sur `InteractionResult` (`décision`)

- **Statut** : Traité (2026-12-18)
- **Origine** : M2-14, [amendement 12B de l'ADR 0012](adr/0012-agnostic-assertions.md) « Proposé » (`e874f23`, `b16c735`, merge `01a8520`)
- **Concerne** : `InteractionResultAssertions` (API publique, à implémenter en M2-14B) ; future ligne `harness:interaction-assertions` ; `docs/technical/assertions.md`
- **Hypothèse / décision** : dix méthodes d'extension `Should…` sur la photographie `InteractionResult` (sans attente, valeur rendue non nulle, prédicats avec `[CallerArgumentExpression]`). Quatre choix d'ergonomie :
  1. Contenu vérifié par la valeur rendue ou par un prédicat, **sans surcharge `string content`** (`Assert.Equal("Pong!", result.ShouldHaveRespondedWithMessage().Content)`) ; une surcharge pourrait s'ajouter plus tard sans rupture.
  2. `ShouldNotHaveResponded()` est **strict** : il échoue aussi quand une tentative a été refusée (`10062`…) ; un bot qui répond trop tard n'est pas silencieux.
  3. `ShouldHaveSuggestedChoices()` **échoue sur une liste vide** ; « aucune suggestion » s'écrit `ShouldHaveResponded(InteractionCallbackType.Autocomplete)` puis `Assert.Empty`.
  4. **Aucune assertion sur `ServiceExecutionResult`** : on passe par `result.Interaction.Should…`.
- **Réponse** : validé par l'utilisateur le 2026-12-18, les quatre choix tels que proposés ; l'amendement 12B passe « Accepté » (M2-14C) ; M2-14B l'implémente tel quel.

### UR-096 — `InteractionResult.Requests` : quelles requêtes sont rattachées à une interaction (`décision`)

- **Statut** : Traité (2026-12-18)
- **Origine** : M2-03B (`feat/M2-03B`)
- **Concerne** : `InteractionResult.Requests` (API publique), `harness:interaction-result` ; `InteractionRoutes.AttachToInteraction`, `WebhookRoutes.AttachToInteraction` ; tests `InteractionRequestsTests` ; `docs/technical/interactions.md` « Rattachement au journal »
- **Hypothèse / décision** : `Requests` contient les requêtes du bot sur la route de callback (rattachée par `interaction_id` seul, même avec un mauvais jeton, refus `10062` compris) et sur les 7 routes `/webhooks/{application_id}/{token}…` (rattachées par le jeton, même expiré `50027` ou avant la réponse initiale `10015`, si `webhook_id` est l'application) ; refusées comprises. Elle ne contient **pas** les requêtes des routes de salon (`PATCH`/`DELETE /channels/{id}/messages/{id}`) sur un message de l'interaction. Alternative écartée : rattacher aussi ces requêtes de salon.
- **Réponse** : validé par l'utilisateur le 2026-12-18, tel que livré. Aucune tâche.

### UR-094 — Client shardé : `TotalShardCount` = 1 par défaut, même après M3-06 (`décision`)

- **Statut** : Traité (2026-12-18)
- **Origine** : M3-01C ; amendement 09C de l'ADR 0009, point 15
- **Concerne** : `CreateShardedGatewayClient`, `GatewayClientFactory.CreateShardedConfiguration` ; `rest.md` `GET /gateway/bot` ; M3-06
- **Hypothèse / décision** : sans `TotalShardCount` ni `ShardRange`, le fake fixe `TotalShardCount` à 1 ; NetCord n'appelle donc pas `GET /gateway/bot` et `discord.Recorded` ne contient aucune requête que le test n'a pas faite, y compris après M3-06. Alternative écartée : laisser NetCord interroger la route.
- **Réponse** : validé par l'utilisateur le 2026-12-18, tel que livré. Aucune tâche (M3-06 garde ce défaut).

### UR-093 — Amendements 09C, 06B et 15E posés « Accepté » sans tour de validation (`décision`)

- **Statut** : Traité (2026-12-18)
- **Origine** : lot M3-01C (merge `8c278cb`) ; [ADR 0009](adr/0009-gateway-fake.md) amendement 09C, [ADR 0006](adr/0006-wire-serialization.md) amendement 06B, [ADR 0015](adr/0015-real-discord-probe-tool.md) amendement 15E
- **Concerne** : statut des trois amendements ; `GatewayJsonContext` (reste dans `Gateway/`) ; règle fail-closed des dispatchs sans `guild_id` de la sonde
- **Hypothèse / décision** : les trois amendements consignent des points validés, des observations et du code livré, d'où « Accepté » directement. Alternative écartée : les repasser « Proposé ».
- **Réponse** : validé par l'utilisateur le 2026-12-18 : les trois amendements restent « Accepté ». Aucune tâche.

### UR-090 — API publique des composants et des modals soumis (`décision`)

- **Statut** : Traité (2026-12-18)
- **Origine** : M2-05 (`feat/M2-05`, `bd5a8b2`) ; [ADR 0007](adr/0007-interaction-model.md)
- **Concerne** : `discord.Interactions.Button/StringMenu/UserMenu/RoleMenu/MentionableMenu/ChannelMenu/ModalSubmit`, `ModalSubmitRequest` ; `interaction:3/*`, `interaction:5`, `rule:modal-origin`
- **Hypothèse / décision** : signatures de l'ADR 0007 pour les builders ; noms hors ADR choisis pour les champs d'un modal : `WithUsers`, `WithRoles`, `WithMentionables`, `WithChannels`, `WithFile` (appel répété = fichier de plus), `WithRadioGroup(customId, string?)`, `WithCheckboxGroup`, `WithCheckbox`. `ModalSubmit(opened)` exige un callback 9 accepté ; `ModalSubmit(customId, user, channel)` reste libre ; un même modal peut être soumis plusieurs fois.
- **Réponse** : validé par l'utilisateur le 2026-12-18, noms et règles tels que livrés. Aucune tâche.

### UR-087 — Cible d'une commande utilisateur sans lien avec le salon (`décision`)

- **Statut** : Traité (2026-12-10)
- **Origine** : M2-04
- **Concerne** : `discord.Interactions.UserCommand(name, user, channel, targetUser)`, `interaction:2/user`
- **Hypothèse / décision** : la cible peut être n'importe quel utilisateur connu du fake (bot et invocateur compris), même sans lien avec le salon (par exemple hors d'un DM) ; `resolved.members` n'est écrit que si la cible est membre de la guilde. Choix permissif, comme `WithUser`, pour ne pas refuser un geste valide ; l'alternative serait de refuser une cible qui ne peut pas être vue dans ce salon.
- **Réponse** : validé par l'utilisateur le 2026-12-10 : la cible reste permissive (tout utilisateur connu du fake), comme `WithUser`.

### UR-082 — API de seed des emojis et stickers, image non conservée (`décision`)

- **Statut** : Traité (2026-12-10)
- **Origine** : M4-ADR-04A ; [ADR 0017](adr/0017-custom-emojis-and-stickers.md) § 1, § 5 (statut « Proposée »)
- **Concerne** : API publique `SeededGuild.Emoji`, `SeededGuild.Sticker`, `DiscordSeed.ApplicationEmoji`, `SeededEmojiOptions`, `SeededStickerOptions` ; dernière ligne du tableau « Hypothèses » de [`state.md`](technical/state.md) (« Emojis et stickers »)
- **Hypothèse / décision** : (1) les trois méthodes rendent un `ulong` et non une poignée (alternative : `SeededEmoji { Id, Name }` et une surcharge de `Reaction`) ; (2) le seed ignore les limites de palier (50, 50, 5 : une guilde peut avoir été boostée) ; (3) créateur par défaut = propriétaire de la guilde ; (4) options `Animated`, `Roles`, `CreatorId`, `Available`, `managed`/`require_colons` hors seed ; `SeededStickerOptions.Format` expose `NetCord.StickerFormat` ; (5) le seed (`Fixture`) permet à tout utilisateur de réagir avec un emoji d'application ; (6) ni octets ni hash d'image conservés : un WebP, AVIF ou APNG animé envoyé comme emoji est tenu pour statique (seul le GIF est reconnu), à revoir avec M4-CDN-01. L'ADR passe à « Acceptée » si ces choix sont validés.
- **Réponse** : validé par l'utilisateur le 2026-12-10, tel que proposé (les six choix) ; l'ADR 0017 passe à « Acceptée » (M4-ADR-04B).

### UR-009 — Lot B : positions et listing (`test-manuel`)

- **Statut** : Traité (2026-12-10), tranché par la sonde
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
  _Note (2026-12-10)_ : le fake rend 204 pour ce cas (salons comptés par `Distinct()`), contrairement
  à ce texte ; la sonde a confirmé ce texte (400 `40009`) : c'est le fake qui est à corriger (PAR-REST-02B).
- **Si différent** : changer la règle de position par défaut ou le tri du listing dans l'état,
  et le § 4 de l'ADR 0013.
- **Réponse** (partielle) : Observé le 2026-12-10 (sonde, outil `1.0.0+1c8126a`, plan `07bf8ff6`, guilde non neuve, 5 salons nettoyés) : 1 ⇒ position par défaut « 1 + max du groupe » (texte, voix/stage, catégories) observée ; guilde vide non observée. 2 ⇒ listing par ID croissant (non discriminant : anciens salons tous à 0). 3 ⇒ `PATCH {"position":0}` ⇒ un seul `CHANNEL_UPDATE`, aucune renumérotation. 4 ⇒ déplacement sous une catégorie : position inchangée, **deux** `CHANNEL_UPDATE` (le salon et la catégorie parente ; une observation). 5 ⇒ **400 `40009`** dès que deux entrées portent `parent_id`, même si l'une garde son parent courant (le fake compte à tort les seuls changements) ; deux changements réels ⇒ 400 `40009`, rien d'écrit ; `[{"id":"1","position":0}]` ⇒ **204** (ID inconnu ignoré, pas `10003`). 6 ⇒ sans `id` ⇒ **500** code 0 (une tentative, à rejouer) ; même `id` deux fois avec deux parents ⇒ **400 `40009`** (le texte d'origine du point était juste, la correction MP-02A est annulée) ; `[]` ⇒ 204 sans `CHANNEL_UPDATE`. Suite : PAR-REST-02B.
  _Complément_ — Observé le 2026-12-10 (sonde, 2ᵉ lancement, outil `1.0.0+b99e056`, plan `07bf8ff6`, run complet, `$G1` devenue Community avec `NEWS`) : **tout se reproduit à l'identique**, avec et sans fonctionnalités : positions « 1 + max du groupe » (un salon d'annonces de plus dans le groupe texte ne change rien) ; 3 un seul `CHANNEL_UPDATE` ; 4 **deux `CHANNEL_UPDATE` reproduits** (le salon déplacé, puis la catégorie parente) ; 5 et 6.b ⇒ 400 `40009` ; ID inconnu ⇒ 204 ; **6.a sans `id` ⇒ 500 reproduit** (`{"message":"500: Internal Server Error","code":0}`, 2 essais sur 2, sans en-têtes de quota) ; `PATCH /guilds/{id}/channels` dans un bucket de 5 requêtes par 10 s, les 400 et le 500 comptent. Non observés : guilde neuve (position du premier salon), tri discriminant du listing (MP-UR001B).
  _Complément_ — Observé le 2026-12-27 (sonde, `--steps 0,1,3`, plan `98a9031a`) : après `{"position":0}` sur un salon récent, le listing reste **par ID croissant**, pas par position (tri discriminant). Positions des salons existants inchangées. Reste la guilde neuve.

### UR-016 — Réglages de guilde : salons désignés et champs synthétiques (`test-manuel`)

- **Statut** : Traité (2026-12-10), tranché par la sonde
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
- **Réponse** : Observé le 2026-12-10 (sonde, outil `1.0.0+1c8126a`, plan `6f8d3399`, 1 `IDENTIFY`, nettoyage complet) :
  1.a `afk_channel_id` = salon texte ⇒ 400 `50035`, `errors.afk_channel_id` code **`INVALID_CHANNEL`** « Channel is invalid. » (le fake : `GUILD_CHANNEL_INVALID`) ; 1.b `system_channel_id` = salon vocal ⇒ même code et message ; 1.c les deux fautifs ⇒ un **seul** refus, sur `afk_channel_id` (premier refus ou ordre `afk` avant `system` : non tranché). 2 ⇒ `system_channel_id: null` après suppression du salon (conforme) ; dispatchs **`GUILD_UPDATE` puis `CHANNEL_DELETE`** (inverse de l'hypothèse), le `GUILD_UPDATE` porte déjà `system_channel_id: null`. 3 ⇒ `region` = **`"us-east"`** (le fake : `"deprecated"` ; valeur fixe ou propre à la guilde : non tranché), `approximate_presence_count` = 14 (présences non modélisées, le fake : 0), `premium_tier` 0, `max_members` 25000000, `max_video_channel_users` 25, `owner_id` = propriétaire. Les trois autres réglages (`rules`, `public_updates`, `safety_alerts`) restent extrapolés. Suites : PAR-REST-04A (code, `region`), M3-03 (ordre des dispatchs).

### UR-076 — ADR 0015 : longueur gardée à ~950 lignes, texte de sûreté intact (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : DOC-03 (migration de l'ADR 0015 vers `docs/technical/probe.md`, 2 210 ⇒ 951 lignes)
- **Concerne** : `docs/adr/0015-real-discord-probe-tool.md` § 6, § 7, § 9
- **Décision** : la cible de ~600 lignes n'est pas atteinte parce que les § 6, § 7 et § 9 (règles
  de sûreté) sont gardés mot pour mot. Une tâche DOC-03B pourrait retirer du § 9 la copie YAML
  des permissions (le fichier d'agent fait foi) et le récit de MP-00, soit ~80 lignes, avec une
  revue complète. Recommandé et retenu : ne pas le faire, le gain est faible face au risque de
  retoucher un texte de sûreté.
- **Réponse** : validé en session le 2026-12-06, tel que recommandé : pas de DOC-03B, aucune tâche.

> Lot du 2026-12-06 (2) : les huit décisions en attente (UR-066 à UR-068, UR-070 à UR-074) ont
> été validées en session telles que recommandées.

### UR-060 — Gateway réelle : `compress=uncompressed` accepté (`test-manuel`)

- **Statut** : Traité (2026-12-06), tranché par la sonde
- **Origine** : MP-ADR-15 ; ADR 0015 § 3
- **Concerne** : capture Gateway de l'outil de sonde (MP-03)
- **Hypothèse** : la vraie Gateway accepte `compress=uncompressed` (valeur que NetCord met dans
  l'URL avec `UncompressedGatewayCompression`) et envoie du JSON lisible.
- **Procédure** : premier lancement d'un scénario de MP-03 (`run UR-017`, par exemple).
- **Résultat attendu** : `HELLO` puis `READY` reçus en JSON texte, sans close.
- **Si différent** : repli par décorateur d'`IGatewayCompression` (ADR 0015 § 3).
- **Réponse** : Observé le 2026-12-06 (sonde) : `compress=uncompressed` accepté sur les quatre
  lancements de MP-RUN-03 (UR-017, UR-039, UR-008, UR-002), JSON texte reçu, repli zlib jamais
  déclenché. Reporté par l'orchestrateur après DOC-03.

### UR-075 — Documentation : ADR figées, dossier technique pour la conception interne (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : analyse de l'historique des ADR (54 commits en dix jours, 11 800 lignes ; ADR 0015 à
  2 210 lignes, amendement 05C de l'ADR 0005 à ~1 300 lignes) ; tâches DOC-01 à DOC-04, M1-ADR-05H redéfinie
- **Concerne** : `docs/adr/**`, `docs/architecture.md`, nouveau `docs/technical/`, prompts et permissions des agents
- **Décision** : les ADR changeaient sans cesse parce qu'elles servaient de spécification
  d'implémentation, de journal des sondes et de description du code livré. Désormais :
  1. une ADR acceptée est figée (seuls statut et « Remplacée par » changent) ; une nouvelle décision
     passe par une nouvelle ADR ou un amendement court qui ne porte que la décision ; plus de mise à
     jour « telle que livrée » ;
  2. un écart code ↔ ADR qui ne change pas la décision se note dans `docs/technical/`, pas dans l'ADR ;
  3. hypothèses et observations vont dans `user-review.md`, les matrices de parité et `docs/technical/` ;
  4. signatures internes, ordre de validation, messages exacts, consignes d'implémentation vont dans
     `docs/technical/<domaine>.md`, tenu par l'implementer du domaine dans la même tâche que le code ;
  5. ADR de ~300 lignes au plus ; `architecture.md` renvoie aux ADR au lieu de les résumer ;
  6. une revue en un seul passage pour un lot de documentation seule ; ses NIT sont corrigés sans
     nouvelle revue.
- **Réponse** : validé en session le 2026-12-06 ; l'utilisateur a proposé le dossier technique
  (nommé `docs/technical/`, comme les autres dossiers de `docs/`).

### UR-066 — Création d'un salon d'annonces par REST sans `NEWS` : laissée permise (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-05G (`183354b`, `869d720`) ; révision M1-ADR-05G de l'amendement 05C de l'ADR 0005 (E19) ; ADR 0013 § 5
- **Concerne** : `rest.md` `POST /guilds/{guild_id}/channels` ; UR-007 (décision 3, toujours valable pour la création des types 5 et 13) ; UR-010 § 9
- **Décision** : le fake se comporte comme une guilde sans `NEWS` pour la **conversion** (texte →
  annonces refusé « (0,) »), mais crée encore un salon d'annonces (201) par `POST`, comme le seed.
  La réponse de Discord n'est ni documentée ni observée ; refuser rendrait intestable un bot qui
  crée un salon d'annonces, faute de pouvoir donner `NEWS` à une guilde avant M4-REST-10.
  Alternative écartée : refuser dès maintenant (`50024` ou `50035`), sans observation. UR-010 § 9
  tranchera la réponse que M4-REST-10 appliquera aux guildes sans `NEWS`.
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-067 — Salon d'annonces existant : retour en texte permis, à sens unique, liste `(0, 5)` (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-05G ; révision M1-ADR-05G de l'amendement 05C de l'ADR 0005 (E18)
- **Concerne** : `PATCH /channels/{channel_id}` ; `errors.md` `50035` ; UR-010 § 9
- **Décision** : un salon d'annonces (seedé ou créé par REST) annonce `(0, 5)` et peut redevenir
  salon texte ; devenu texte, il annonce `(0,)` et ne repasse pas en annonces. Choix du fake : chez
  Discord, un salon d'annonces n'existe que dans une guilde qui a `NEWS`, où 5 → 0 est accepté.
  Alternative écartée : lecture littérale des docs (aucune conversion sans `NEWS`, liste `(5,)`),
  qui refuserait ce que Discord accepte de tout salon d'annonces réel.
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-068 — Sonde, capture Gateway : choix de MP-03 consignés par l'amendement 15C (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : MP-03 (merge `5a3f527`), MP-ADR-15C ; [amendement 15C de l'ADR 0015](adr/0015-real-discord-probe-tool.md#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée)
- **Concerne** : `tools/Enx.NetCord.Testing.Probe` (voies NetCord et brute) ; scénarios UR-002, UR-008, UR-017, UR-039
- **Décision** (déjà livré, aucun garde-fou de l'ADR affaibli) :
  1. Les attentes de la voie brute sautent les dispatchs qu'elles ne nomment pas (jamais `READY`,
     `RESUMED`, un autre opcode ni un close), listés dans `skipped` : `Frame.Quiet` ne veut donc
     pas dire « aucune frame ». Alternative écartée : comparaison stricte, en énumérant les
     guildes du bot dans chaque scénario. À revoir si un point doit observer « aucun dispatch ».
  2. Repli automatique sur zlib si `compress=uncompressed` ne donne aucune frame (consigné par
     un `mismatch` de `gateway.compression`, UR-060). Alternative écartée : arrêter et relancer.
  3. Espacement de 5,5 s entre `IDENTIFY`, global (pas par groupe de `max_concurrency`), pour
     tout le lancement et pour les `IDENTIFY` que NetCord envoie de lui-même (shards suivants,
     reconnexions) : livré par MP-03C. Conséquence : un `Connect` à N shards attend environ
     (N−1) × 5,5 s de plus, en temps réel.
  4. Le `client.Rest` d'un client Gateway de la sonde refuse toute requête (au lieu du handler
     REST partagé prévu au § 3).
  5. Une URI Gateway refusée arrête la run (au lieu d'une étape `inconclusive`).
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-070 — Réactions : un emoji personnalisé doit exister, donc seed d'emojis de guilde (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : analyse de la sonde UR-014 (2026-12-06), étape 3 ; tâches M4-ADR-04A, M4-REST-04A
- **Concerne** : `rest.md` `PUT …/reactions/{emoji_name}/@me` ; `errors.md` `10014` ; seed
  `channel.Reaction(message, "wave:123…")` ; tests `AddReactionTests`, `SeedReactionTests`,
  `ReactionsConformanceTests`
- **Décision** : Discord refuse un emoji personnalisé `name:id` inconnu (400 `10014`). Le fake
  l'imitera, ce qui impose un état minimal d'emojis de guilde et une API de seed
  (`guild.Emoji(name)`, nom indicatif) : un test de bot qui réagit avec `wave:123…` sans seed
  d'emoji échouera. Recommandé : l'imposer (fidélité), via un ADR de l'architecte (M4-ADR-04A)
  avant M4-REST-04A ; jusque-là, le fake continue d'accepter tout `name:id` bien formé.
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-071 — Réactions : reconnaître un emoji Unicode sans table d'emojis (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : analyse de la sonde UR-014 (2026-12-06), étape 6 ; tâche PAR-ERR-05A
- **Concerne** : `State/Reactions.cs` (`ReactionEmoji.TryParse`) ; `errors.md` `10014`
- **Décision** : Discord refuse `é` (400 `10014`) : il a une vraie table d'emojis. Le fake n'en
  embarque pas ; règle retenue : refuser tout caractère de catégorie Unicode « lettre » (L\*),
  garder le reste (symboles, `FE0F`, ZWJ, keycaps). Heuristique : faux positifs possibles (`€`
  accepté). Alternative : embarquer la table de l'emoji set Unicode (taille, mises à jour).
  `日本` et les ASCII seuls restent à observer (MP-UR014B).
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-072 — Réactions : statut de `10014` hors `PUT` (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : analyse de la sonde UR-014 (2026-12-06) ; tâches PAR-ERR-05A, MP-UR014B
- **Concerne** : `errors.md` `10014` ; `GET`/`DELETE …/reactions/{emoji_name}…`
- **Décision** : `10014` est observé en **400** sur le `PUT` seulement. Le fake passera le `PUT` à
  400 et laissera `GET` et les `DELETE` en 404 jusqu'à leur observation (MP-UR014B), plutôt que
  d'étendre le 400 partout par cohérence.
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-073 — Gateway : accepter la v9 comme Discord (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : analyse de la sonde UR-039 (2026-12-06), étape 13 ; ADR 0009 § 1 ; tâche M3-01C
- **Concerne** : `gateway.md` `4012` ; `FakeGatewayServer` (ouverture) ; test `Open_ApiVersion9_…`
- **Décision** : Discord accepte `?v=9` (`HELLO`, puis `READY` avec `v` = 9). Recommandé : le fake
  accepte `v=9` comme `v=10` (`READY.v` = 9) et garde 4012 pour les autres valeurs, ce qui retire
  un écart assumé de l'ADR 0009 sans coût. À consigner par l'amendement de M3-01C.
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-074 — Validation : une erreur de conversion coupe les contraintes, sur toutes les routes (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : analyse de la sonde UR-004, 3ᵉ exécution (2026-12-06), étape 6.j ; tâches
  M1-ADR-05H, PAR-ERR-03H, MP-UR004E
- **Concerne** : `errors.md` `50035` ; `Rest/FormValidation.cs` (`FormErrors`), tous les validateurs de corps
- **Décision** : observé sur `PATCH /channels/{channel_id}` : `{"name":"","rate_limit_per_user":"x"}`
  ne rend que l'erreur de conversion. Recommandé : appliquer la règle « une erreur de conversion
  écarte les contraintes » dans `FormErrors`, donc à toutes les routes, notée « extrapolé hors
  salons, à confirmer (UR-004, MP-UR004E) ». Risque : une route qui réunit aujourd'hui conversion
  et contraintes change de réponse sans observation propre. Restent à observer : deux conversions
  réunies, `BOOLEAN_TYPE_CONVERT` qui coupe ou non.
- **Réponse** : validé en session le 2026-12-06, tel que recommandé.

### UR-008 — Lot A : parent et suppression de catégorie (`test-manuel`)

- **Statut** : Traité (2026-12-06), tranché par la sonde
- **Origine** : M1-ADR-13 ; ADR 0013 § 2, § 3, § 7 ; roadmap `PAR-REST-02`
- **Concerne** : `PATCH`/`DELETE /channels/{channel_id}`, `50035` ; `gateway.md` `CHANNEL_UPDATE`, `CHANNEL_DELETE`, `MESSAGE_DELETE`
- **Hypothèse** : parent inconnu ⇒ `CHANNEL_PARENT_INVALID` ; parent non catégorie ⇒
  `CHANNEL_PARENT_INVALID_TYPE` ; parent donné à une catégorie ⇒ `CHANNEL_PARENT_INVALID` ;
  51ᵉ enfant ⇒ `CHANNEL_PARENT_MAX_CHANNELS` ; à la suppression d'une catégorie, les
  `CHANNEL_UPDATE` des enfants (`parent_id: null`, position inchangée) précèdent le
  `CHANNEL_DELETE` ; supprimer un salon qui contient des messages n'émet aucun `MESSAGE_DELETE`.
- **Procédure** : 1. parent inconnu, puis salon texte comme parent ; 2. parent donné à une
  catégorie ; 3. 50 salons dans une catégorie puis un 51ᵉ ; 4. supprimer une catégorie de trois
  salons ; 5. supprimer un salon qui contient des messages.
- **Réponse** : Observé le 2026-12-06 (sonde, outil `b2481df`, plan `de658ca0`, 1 `IDENTIFY`,
  ≈ 60 salons créés puis supprimés, nettoyage complet) :
  1. Parent inconnu ⇒ 400 `50035` `CHANNEL_PARENT_INVALID` « Category does not exist » ; salon
     texte comme parent ⇒ `CHANNEL_PARENT_INVALID_TYPE` « Not a category » (conformes).
  2. Parent donné à une catégorie ⇒ 400 `50035` **`CHANNEL_PARENT_INVALID_PARENT`** « Categories
     cannot have subcategories » (différent : le code, pas le message).
  3. 50 créations en 201, la 51ᵉ ⇒ 400 `50035` `CHANNEL_PARENT_MAX_CHANNELS` « Maximum number of
     channels in category reached (50) » (conforme).
  4. Trois `CHANNEL_UPDATE` (`parent_id: null` présent, `position` inchangée) puis
     `CHANNEL_DELETE` de la catégorie (conforme).
  5. `CHANNEL_DELETE` seul, sans `MESSAGE_DELETE` ni `MESSAGE_DELETE_BULK` malgré
     `GUILD_MESSAGES` (conforme).
  Extrapolation à confirmer par UR-009/UR-010 : `CHANNEL_PARENT_INVALID_PARENT` à la création
  sous un parent et au `PATCH` de positions. Suites : PAR-REST-02A, MP-UR008B.
  Le code du 2 est reproduit le 2026-12-27 (sonde, `--steps 0,2`, plan `29f3191e`).

### UR-069 — Sonde, voie brute : un payload écarté du journal peut y entrer par une attente (`info`)

- **Statut** : Traité (2026-12-06), corrigé par MP-03C
- **Origine** : relecture de MP-ADR-15C ; amendement 15C de l'ADR 0015, § 6
- **Concerne** : `GatewaySession.ExpectAsync`, `FrameEvaluator.Check`, `Capture` après une attente brute
- **Information** : sur la voie brute, une attente qui nommait un dispatch d'une guilde hors liste
  blanche ou un message privé d'un tiers (ou `Frame.Op(0)`) le comparait, et pouvait écrire la
  valeur dans `reason` ou la capturer. Aucun scénario livré n'y était exposé.
- **Réponse** : corrigé par MP-03C (merge du 2026-12-06) : une frame `Dropped` est toujours
  sautée (même `Frame.Op(0)`), listée dans `skipped` par son nom, jamais comparée ni capturée.
  Extension aux autres dispatchs privés d'un tiers (`TYPING_START`, réactions, `MESSAGE_DELETE`
  en DM) : MP-03D. ADR à mettre à jour : MP-ADR-15D.

> Lot du 2026-12-06 : les quinze décisions ouvertes (UR-045 à UR-047, UR-050, UR-054 à UR-059,
> UR-061 à UR-065) ont été validées en session telles que recommandées (« tout est ok »). Les
> entrées sont condensées ; le texte complet reste dans l'historique git du fichier (commit
> `956337e` et précédents) et dans les ADR cités.

### UR-065 — Liste de `BASE_TYPE_CHOICES` : ce que le fake accepte (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-05C, M1-ADR-05F ; amendement 05C de l'ADR 0005, § 5 ; ADR 0013 § 5
- **Concerne** : `PATCH /channels/{channel_id}`, `POST /guilds/{guild_id}/channels` ; `errors.md` `50035`
- **Décision** : liste au format tuple, croissante ; (a) énumération de `type` = docs (0-5,
  10-16) ; (b) seul `type` coupe la phase 1. Restait à choisir `(0, 5)` (écart assumé) ou `(0,)`.
- **Réponse** : validé en session le 2026-12-06, avec l'option recommandée : **`(0,)` par
  défaut**, comme une guilde sans fonctionnalités (observé UR-004 § 2, 2.a, 13.a). Un salon
  texte ne devient donc plus salon d'annonces tant que `NEWS` n'est pas modélisé (M4-REST-10).
  Suites : M1-ADR-05G (ADR 0005 révision, ADR 0013 § 5), puis PAR-ERR-03G.

### UR-064 — `PATCH` d'un DM ou d'un group DM : seulement son propre schéma (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-05C ; amendement 05C de l'ADR 0005, § 3 ; ADR 0014 § 4
- **Décision** : un DM ne lit que `name`, un group DM `name` et `icon` ; champs de guilde ignorés
  sans être validés.
- **Réponse** : observé le 2026-12-03 (sonde, UR-004 2ᵉ exécution § 9) pour le DM 1:1 ; classé
  le 2026-12-06. Group DM non observé (UR-022). Aucune tâche.

### UR-063 — `Intercept` n'est plus consommé par une portée refusée (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-05C ; amendement 05C de l'ADR 0005, § 4
- **Décision** : une portée inconnue ou hors du bot (`10003`, `10004`, `50001`) ne consomme pas la
  règle d'interception, comme un corps invalide.
- **Réponse** : validé en session le 2026-12-06. Déjà livré (M1-03C) ; aucune tâche.

### UR-062 — Résolution avant validation : étendue aux 49 routes des deux préfixes (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-05C ; amendement 05C de l'ADR 0005, § 1 et § 6
- **Décision** : l'ordre observé sur `PATCH /channels/{channel_id}` (portée avant `50035`) vaut
  pour les 22 routes `/channels/{channel_id}…` et les 27 routes `/guilds/{guild_id}…`.
- **Réponse** : validé en session le 2026-12-06. Les extrapolations E1/E2 restent à confirmer
  par la sonde (MP-01B, MP-02) ; les lignes concernées gardent leur note « à confirmer ».
  M1-ADR-05E (amendement 05C « accepté ») ne dépend plus que de PAR-ERR-03C et 03D.

### UR-061 — Parité : l'observé l'emporte sur les docs qu'il contredit (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : MP-00B ; ADR 0015 § 10
- **Réponse** : validé en session le 2026-12-06. Déjà en place (`docs/parity/README.md`, skill
  `discord-parity`) ; aucune tâche.

### UR-059 — Sonde : jetons de bot uniquement, points non automatisés (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : MP-ADR-15 ; ADR 0015 § 7
- **Réponse** : validé en session le 2026-12-06. UR-022, UR-027 § 7 et UR-019 § 5 (cas réussi)
  restent manuels ; MP-05 étudie `gdm.join`.

### UR-058 — Sonde : journaux avec IDs réels, analysés par l'agent (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : MP-ADR-15 ; ADR 0015 § 5
- **Réponse** : validé en session le 2026-12-06 : l'agent analyse le JSONL (IDs réels) ; le
  résumé Markdown reste aliasé. Aucune tâche.

### UR-057 — Sonde : bot dédié obligatoire (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : MP-ADR-15 ; ADR 0015 § 7
- **Réponse** : validé en session le 2026-12-06 : refus si le bot est membre d'une guilde hors
  liste blanche. Aucune tâche.

### UR-056 — Sonde : jeton jamais stocké, exécution réelle hors d'OpenCode (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : MP-ADR-15 ; ADR 0015 § 6, § 7, § 9
- **Réponse** : validé en session le 2026-12-06, risque résiduel compris (régénérer le jeton en
  fin de campagne). Aucune tâche.

### UR-055 — ADR 0015 : outil de sonde, à accepter (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : MP-ADR-15 ; [ADR 0015](adr/0015-real-discord-probe-tool.md)
- **Réponse** : validé en session le 2026-12-06 : l'ADR passe « Acceptée » ; consignes de la
  console en **anglais** (inchangé). Suite : MP-ADR-15B.

### UR-054 — Webhooks ordinaires avant M4-REST-02 : 404 `10015` (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M2-03
- **Réponse** : validé en session le 2026-12-06 : `10015` pour tout `webhook_id` autre que
  l'application jusqu'à M4-REST-02. Aucune tâche.

### UR-050 — Gateway fake : barrière, envoi après close, panne de pompe (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M3-01
- **Réponse** : validé en session le 2026-12-06 (barrière jusqu'à libération de la connexion,
  envoi ignoré après lecture d'un close, panne de pompe relancée, verrou Gateway unique). Suite :
  M3-01C les reporte dans l'ADR 0009.

### UR-047 — Seed : pin par un tiers, `channel.Pin` (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-04F (amendement 04F § 4) ; M1-06B
- **Réponse** : validé en session le 2026-12-06. Déjà livré ; aucune tâche.

### UR-046 — Seed : retrait d'un membre, `guild.RemoveMember` (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M1-ADR-04F (amendement 04F § 1 à 3) ; M1-06B
- **Réponse** : validé en session le 2026-12-06. Déjà livré ; aucune tâche.

### UR-045 — Amendement 07B : refus dans l'état, `Callback.Entry`, règle Gateway corrigée (`décision`)

- **Statut** : Traité (2026-12-06)
- **Origine** : M2-ADR-07B
- **Réponse** : validé en session le 2026-12-06. Déjà accepté et livré ; aucune tâche.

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
- **Réponse, 3ᵉ exécution** : Observé le 2026-12-06 (sonde, outil `b2481df`, plan `af70c1c2`, 52
  étapes, 40 conformes, 11 différentes, 1 non automatisée, nettoyage complet). Rien de ce qui
  avait été observé n'est remis en cause ; les 11 écarts portent sur des hypothèses posées après
  la 2ᵉ exécution (PAR-ERR-03F, 03G) :
  - Conformes : 1 à 5, 8, 9 ; 6.a à 6.h (`0` ⇒ `false` ; `2`, `-1`, `1.0`, `1.5` ⇒
    `BOOLEAN_TYPE_CONVERT`) ; 10, 10.b, 10.c (`BOOLEAN_TYPE_CONVERT` en query sur `GET
    /users/@me/guilds` et sur les commandes de l'application) ; 11.a à 11.e ; 12.a, 12.b, 12.d à
    12.f (`ENUM_TYPE_COERCE` seul à la création ; `50024` après la forme) ; 13.a, 13.b.
  - 6.i `{"nsfw":"true"}` ⇒ **200, `nsfw: true`** (la chaîne `"true"` est un booléen).
  - 6.j `{"name":"","rate_limit_per_user":"x"}` ⇒ **`rate_limit_per_user` `NUMBER_TYPE_COERCE`
    seul** : une erreur de conversion coupe les contraintes, pas seulement `type` (E17 démentie).
  - 7.c `{"type":"x"}` ⇒ **`NUMBER_TYPE_COERCE` « Value "x" is not int32. »**.
  - 7.d, 7.e `{"type":1}`, `{"type":11}` sur un salon texte, et 12.g création `{"name":"x",
    "type":1}` ⇒ **`BASE_TYPE_CHOICES` « Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16,
    21). »** (même liste aux trois endroits ; pas `50024` à la création).
  - 7.f, 7.g `{"type":21}`, `{"type":6}` ⇒ **`BASE_TYPE_CHOICES` « (0,) »** : 6 et 21 sont dans
    l'énumération.
  - 7.j `"+0"` et 7.k `" 0"` ⇒ **200, type 0** (lecture tolérante de la chaîne).
  - 11.f `{"video_quality_mode":99}` ⇒ **`ENUM_TYPE_COERCE`** (pas `BASE_TYPE_CHOICES (1, 2)`).
  - Décision associée : UR-074 (portée de la règle « conversion qui coupe »). Suites :
    M1-ADR-05H, PAR-ERR-03H, MP-UR004E.
- **Réponse, 4ᵉ exécution** : Observé le 2026-12-27 (sonde, plan `6c41f254`, étapes 14 à 24, 55
  étapes : 34 conformes, 20 différentes, 1 non concluante, nettoyage complet) :
  - **Coupure** : deux conversions sont rendues ensemble ; `BOOLEAN_TYPE_CONVERT` coupe les
    contraintes ; la coupure vaut à la création d'un salon et au `PATCH` d'une guilde (UR-074 confirmé).
  - **Booléens en chaîne** : `"false"`, `"True"`, `"1"` acceptés ; `"yes"` ⇒ `BOOLEAN_TYPE_CONVERT`.
  - **`type`** : `{"name":"","type":1}` réunit les trois erreurs, au `PATCH` et à la création. 3, 10,
    12, et 1 sur un salon vocal ⇒ liste de dix valeurs. **17 et 20 sont dans l'énumération** ; 7, 22
    et -1 ⇒ `ENUM_TYPE_COERCE`.
  - **`type` non entier** : `true` ⇒ lu comme 1 ; `[]`, `{}`, `99.0`, `1e3`, `4294967296` ⇒
    `ENUM_TYPE_COERCE` (« [] », « {} », « 99 », « 1000 », « 4294967296 ») ; `""` et `"0.0"` ⇒
    `NUMBER_TYPE_COERCE` « … is not int32. » ; `"-0"`, `" 0 "`, `"0_0"` ⇒ 200, type 0.
  - **Création** : 3 et 11 ⇒ liste de dix valeurs ; **6** ⇒ 400 `50035` `sku_id`
    `CHANNEL_STORE_SKU_INVALID` « Store (and only) channels need an associated SKU » ; **21** ⇒ 400
    `50035` `application_id` `APP_CHANNEL_REQUIRES_APPLICATION` « App channels need an associated
    application ».
  - **Autres énumérations** à 99 (`default_auto_archive_duration`, `default_sort_order`,
    `default_forum_layout`, `verification_level`) ⇒ **`ENUM_TYPE_COERCE`**, qui coupe aussi le nom
    trop court. `video_quality_mode: "x"` ⇒ `NUMBER_TYPE_COERCE`.
  - **Conversion** : catégorie, stage et forum ⇒ `CHANNEL_TYPE_CHANGE_INVALID`.

  Suites : PAR-ERR-03I.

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
     _Suite (2026-12-06, M1-ADR-05G, UR-065)_ : ne vaut plus pour la conversion texte → annonces,
     refusée « (0,) » ; vaut toujours pour la création des types 5 et 13 (UR-066).
  4. Le listing d'une guilde est rendu par ID, pas par position.
  5. Les limites Discord (50 salons par catégorie, 500 par guilde) s'appliquent aussi au seed.
- **Réponse** : validé (en session, 2026-11-28) : un contrôle absent ou plus permissif que
  Discord parce qu'il dépend d'une fonctionnalité pas encore modélisée (`features`, tags de
  forum) est acceptable. Conséquences : les lignes concernées restent 🟡 avec la note du
  contrôle manquant ; M4-REST-10 et M4-REST-01 ajoutent les contrôles et adaptent les tests qui
  reposaient sur le comportement permissif.
