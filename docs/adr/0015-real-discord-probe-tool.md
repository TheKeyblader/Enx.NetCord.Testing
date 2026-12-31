# 0015 — Outil de sonde contre le vrai Discord

- **Statut** : Acceptée
- **Date** : 2026-12-03
- **Auteur** : agent `architect` (demande de l'utilisateur du 2026-12-03)
- **Tâches liées** : MP-ADR-15, MP-ADR-15A, MP-ADR-15B, MP-00 à MP-06 ; amendement 15C :
  MP-ADR-15C, MP-ADR-15D, MP-03, MP-03C, MP-03D, MP-04
- **Amendements** :
  - [15C — Capture Gateway telle que MP-03 l'a livrée](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée)
    (**Accepté**, 2026-12-06)
  - [15E — Payloads de tiers : règle générale, fermée par défaut](#amendement-15e--payloads-de-tiers--règle-générale-fermée-par-défaut)
    (**Accepté**, 2026-12-11)
  - [15F — Exceptions nommées aux gardes des comptes et des mentions](#amendement-15f--exceptions-nommées-aux-gardes-des-comptes-et-des-mentions)
    (**Proposé**, 2026-12-27)
  - [15G — Réponse du bot à son propre message](#amendement-15g--réponse-du-bot-à-son-propre-message)
    (**Proposé**, 2026-12-27)
  - [15I — Fin d'un sondage du bot créé par la run](#amendement-15i--fin-dun-sondage-du-bot-créé-par-la-run)
    (**Accepté**, 2026-12-30)
- **Revue** : acceptée par l'utilisateur le 2026-12-06 (MP-ADR-15B) : UR-055 à UR-059 et UR-061
  validés en session, sans changement de fond
- **Précisions** : MP-ADR-15A (2026-12-03), intégrées au texte : § 1 (ligne de commande
  stricte), § 5 (forme du fusible), § 7 et § 9 (permissions posées), § 10 (partage de `tests/`,
  valeur d'une observation). Ce n'est pas l'« amendement 15A » du § 8, qui reste à écrire pour
  MP-06.
- **Migration** : DOC-03 (2026-12-06, [ADR 0016](0016-documentation-governance.md)) : le modèle
  interne, les exemples et le détail de mise en œuvre sont dans
  [`docs/technical/probe.md`](../technical/probe.md). Aucune décision ne change ; la
  numérotation des sections est conservée ; § 6, § 7 et § 9 inchangés, d'où la taille (UR-076).
- **Points utilisateur** (`docs/user-review.md`) : UR-055 à UR-061 ; amendement 15C : UR-068 et
  UR-069 ; amendement 15I : UR-236 ; voir [Points utilisateur](#points-utilisateur)

> Les numéros 0010 et 0011 restent réservés à `M5-ADR-10` et `M7-ADR-11` : le saut de 0014 à
> 0015 ne les consomme pas.

## Contexte

`docs/user-review.md` compte 31 points `test-manuel` ouverts (UR-001 à UR-053). Chacun décrit
une hypothèse du fake, une **Procédure** numérotée et un **Résultat attendu**. Les dérouler à
la main (`curl`, petit bot) est long, et le relevé est fragile : un arbre `errors` recopié à
moitié ou un ordre d'events noté de mémoire ne tranche rien. Tant qu'un point reste ouvert, sa
ligne de parité reste 🟡 « à confirmer ».

L'utilisateur veut un petit programme qui déroule ces procédures contre le vrai Discord avec
ses jetons de bot. Il le lance, fait les gestes humains quand le programme les demande, et le
programme journalise de quoi trancher. Un agent `discord-prober` écrit les scénarios et lit les
journaux. **Il ne lance jamais l'outil contre Discord** : c'est une action externe, avec les
jetons de l'utilisateur.

### Ce que demandent les points ouverts

| Point | Nature | Exigence |
| --- | --- | --- |
| UR-004 | REST pur, sans état | corps mal formés (`"rate_limit_per_user": "x"`), arbre `errors` complet, messages exacts |
| UR-017 | REST et dispatchs | ordre de trois dispatchs après un `PUT`, 251 pins (long), salons temporaires de plusieurs types |
| UR-005 | Geste humain | une slash command tapée par cas, réponse par REST dans les 3 s, une attente réelle de 15 min |
| UR-039 | Protocole brut | frames hors séquence ou mal typées, close codes, deux connexions à la fois |
| UR-044 | Shards et intents | deux shards, trois passes d'intents, une guilde qui tombe sur le shard 1 |

D'autres points ajoutent des coûts : quota quotidien de créations de commandes (UR-051),
changement d'avatar (UR-003), départ du bot d'une guilde (UR-025), bans de comptes réels
(UR-027). UR-022 (group DM) et quelques étapes isolées demandent un jeton OAuth2 d'utilisateur.

### Contraintes

- `AGENTS.md` : dépendances limitées à NetCord et `Microsoft.Extensions.*` ; une question à
  l'utilisateur avant toute action externe ; le shell des agents est une liste blanche. À la
  rédaction, `dotnet run *` y était permis à tous et `tools/**` appartenait à
  `rest-implementer` : § 9 et § 10 changent les deux.
- `docs/vision.md` : « zéro réseau » décrit la bibliothèque et ses tests. L'outil n'est ni
  publié ni référencé par `src/` ; il sert l'objectif 6 (« parité mesurée ») en ajoutant une
  troisième source à la spec et aux docs : le comportement observé.
- Discord (référence `discord-api-docs` @ `0a2391b`, en avance sur le SHA épinglé :
  `topics/rate-limits.mdx`, `events/gateway.mdx`, `interactions/application-commands.mdx`,
  `topics/oauth2.mdx`) : 50 requêtes par seconde et par bot ; blocage de l'IP au-delà de 10 000
  réponses 401, 403 ou 429 en 10 minutes ; 200 créations de commandes par jour et par portée ;
  1 000 `IDENTIFY` par 24 h, hors `RESUME`, au-delà desquels les sessions sont fermées et **le
  jeton du bot est réinitialisé** ; `max_concurrency` `IDENTIFY` par tranche de 5 s ;
  automatiser un compte d'utilisateur est interdit.

### Seams NetCord vérifiés

Référence `netcord` @ `670c3a8` (SHA épinglé) ; le package 1.0.0-beta.30 fait foi.

- `IWebSocketConnectionProvider` et `IWebSocketConnection` sont publics
  (`NetCord/Gateway/WebSockets/`) : la connexion que rend `WebSocketConnectionProvider` peut
  être enveloppée. NetCord lit une frame en plusieurs `ReceiveAsync` jusqu'à `EndOfMessage` et
  envoie chaque message en un `SendAsync`.
- `GatewayClientConfiguration.Compression` accepte `UncompressedGatewayCompression`, dont le
  nom part dans l'URL (`compress=uncompressed`). `ShardedGatewayClientConfiguration` a ses
  fabriques par shard (`WebSocketConnectionProviderFactory`, `CompressionFactory`,
  `IntentsFactory`) et `TotalShardCount`.
- `RestClientConfiguration` configure `client.Rest`, que le client shardé utilise pour
  `GET /gateway/bot`. `RestException` ne porte ni les en-têtes ni le corps brut.

## Options

### Option A — Garder les procédures manuelles, mieux outillées

Des fichiers `.http` ou des scripts `curl` par point, et `SampleBot` pour les dispatchs. Aucun
code à maintenir. Mais le relevé reste manuel, les captures d'IDs d'une étape à l'autre aussi,
rien ne compare l'observé à l'attendu, et les points de protocole (UR-039) ou à geste humain
chronométré (UR-005) restent hors de portée.

### Option B — Tests xUnit « live », filtrés

Un projet `tests/…Live` dont les tests appellent Discord quand un jeton est configuré.
L'infrastructure existe déjà. Trois défauts la disqualifient :

- `dotnet test` est permis à tous les agents et lancé par la CI : l'interdit « l'agent ne
  lance jamais l'outil » ne tiendrait qu'à la présence d'un secret sur la machine.
- Un test passe ou échoue. Ici, un écart est une réponse à consigner, et une étape peut être
  non concluante sans que rien soit faux.
- Un runner de tests n'a pas de console pour guider un geste humain ni demander une confirmation.

### Option C — Outil console dédié, scénarios déclaratifs en C#

Un exécutable dans `tools/`, un scénario par point UR, des étapes décrites comme des données
(requête, résultat attendu, captures), un journal JSONL et un résumé.

### Option D — Le même outil, scénarios dans des fichiers de données

Les scénarios en YAML ou JSON, interprétés. L'agent n'écrirait pas de C#. Mais les procédures
réelles ont des captures, des répétitions (251 pins), des attentes d'events et des gestes : il
faudrait un mini-langage, sans compilateur pour le vérifier. YAML demanderait en plus une
dépendance hors de la liste d'`AGENTS.md`.

## Décision

**Option C.** Sept propriétés sont normatives ; les types qui les portent sont décrits dans
[`docs/technical/probe.md`](../technical/probe.md).

1. **Plan déclaratif.** Un scénario se décrit sans réseau ni configuration. `plan` l'affiche en
   entier : c'est le dry-run.
2. **IDs symboliques.** Un chemin ou un corps ne contient jamais d'ID littéral, seulement des
   références (`$G1`, un salon créé par l'exécution, une capture).
3. **Attendu en données.** Le résultat attendu est déclaré à côté de la requête, pas calculé
   par du code ; les alternatives connues sont nommées.
4. **Procédure complète.** Chaque étape de la procédure du point a une étape de scénario, même
   quand l'outil ne sait pas la faire (`NotAutomated`, avec la raison).
5. **Coûts annoncés** avant toute requête.
6. **Nettoyage enregistré** au moment où la ressource est créée.
7. **Un verdict par attente**, parmi quatre valeurs.

### 1. Projet

- **Emplacement** : `tools/Enx.NetCord.Testing.Probe/`, console `net10.0`, dans la solution
  (dossier `/tools/`). La CI le compile et `dotnet format` le contrôle : il ne pourrit pas
  quand NetCord change. La CI ne l'exécute jamais, et `dotnet test` non plus : ce n'est pas un
  projet de test. `IsPackable` reste `false`.
- **Réglages** : `TreatWarningsAsErrors=true`. Tout est `internal` : pas d'API publique, pas de
  `GenerateDocumentationFile`. Pas d'`IsAotCompatible` : l'outil n'est ni publié ni distribué.
- **JSON** : l'outil lit et écrit des documents (`JsonDocument`, `JsonNode`,
  `Utf8JsonWriter`). **Aucun DTO Discord** : un modèle typé filtrerait l'observation par nos
  propres hypothèses, et un champ inattendu disparaîtrait du journal.
- **Dépendances** : `NetCord` (client Gateway, § 3), `Microsoft.Extensions.Configuration`,
  `Microsoft.Extensions.Configuration.UserSecrets` et
  `Microsoft.Extensions.Configuration.EnvironmentVariables` (§ 6), versions dans
  `Directory.Packages.props`. Rien d'autre : pas de `System.CommandLine`, de bibliothèque de
  console, de YAML ni de journalisation. La règle « rien d'autre sans ADR » d'`AGENTS.md` vaut
  donc aussi pour `tools/`.
- **Références** : l'outil ne référence pas `Enx.NetCord.Testing` (§ 8). Aucun projet de
  `src/`, `tests/` ou `samples/` ne le référence, sauf ses propres tests.
- **Tests de l'outil** : `tests/Enx.NetCord.Testing.Probe.Tests/` (xUnit v3). Ils sont hors
  ligne : le transport est injecté. Ils couvrent ce dont dépend la sûreté : masquage (§ 5),
  garde des cibles (§ 7), verdicts, rendu de `plan`, attentes sur les 429 avec un
  `TimeProvider` de test. Aucun test ne construit de configuration ni de transport réel (§ 7.6).

Commandes, lancées par `dotnet run --project tools/Enx.NetCord.Testing.Probe -- <commande>` :

| Commande | Réseau | Configuration (IDs) | Jeton | Qui |
| --- | --- | --- | --- | --- |
| `list` : scénarios, prérequis, coûts | non | non | non | agent, utilisateur |
| `plan <UR-NNN> [--steps 1,3]` : le dry-run | non | non | non | agent, utilisateur |
| `report <journal.jsonl>` : régénère le résumé | non | non | non | agent, utilisateur |
| `configure` : saisie interactive des IDs | non | écrit | non | utilisateur |
| `doctor` : contrôles en lecture seule contre Discord | oui | lit | saisi | utilisateur |
| `run <UR-NNN>… [--steps 1,3] [--out <dossier>]` | oui | lit | saisi | utilisateur |
| `sweep` : supprime les restes `probe-*` | oui | lit | saisi | utilisateur |

Le dry-run est une **commande**, pas une option : une règle de permission se rédige sur un
préfixe (`… -- plan *`), pas sur un drapeau qui peut être n'importe où. `run --dry-run` existe
comme alias, pour l'utilisateur. `run` accepte plusieurs scénarios : le jeton n'est saisi
qu'une fois par lancement (§ 6), chaque scénario gardant son journal et sa confirmation.

**Ligne de commande stricte.** Une permission sur un préfixe laisse passer n'importe quelle
suite : `… -- plan *` permet aussi `… -- plan UR-004 run UR-005`. C'est donc l'outil qui
garantit qu'une ligne commençant par `plan` ne fait que `plan`.

- `list`, `plan` et `report` refusent tout argument inconnu ou en trop : un message d'usage, un
  code de sortie non nul, rien d'exécuté. `plan` prend un ID de scénario et, au plus,
  `--steps` ; `report` prend un chemin de journal ; `list` ne prend rien.
- Les noms de commande sont comparés **en tenant compte de la casse** : `Run` et `DOCTOR` ne
  sont pas des commandes, et affichent l'usage. Les refus du § 9 nomment les sous-commandes en
  minuscules : une autre graphie ne doit pas désigner la même commande en leur échappant.

### 2. Transport REST brut

**`HttpClient` direct par défaut**, vers `https://discord.com/api/v10`. NetCord ne convient pas
à l'observation : ses méthodes typées ne peuvent pas envoyer un corps mal formé ; une réussite
devient un objet NetCord, sans les champs qu'il ne connaît pas ; une erreur devient une
`RestException` sans en-têtes ni corps brut ; son gestionnaire de quotas attend et rejoue un
429 sans le montrer ; un défaut de NetCord (PAR-SEAM-03) masquerait la réponse de Discord.

Un seul point de passage : un `DelegatingHandler` de l'outil, placé sous le `HttpClient`. Il
applique la garde des cibles (§ 7), journalise la requête et la réponse brutes (§ 5), compte
les réponses invalides et enregistre les jetons qu'il voit passer.

**NetCord quand même**, pour les étapes qui testent NetCord lui-même (UR-041 § 3 :
`SendResponseAsync(withResponse: true)` sur un `defer`). Les requêtes d'une étape `NetCord`
passent par les mêmes gardes et le même journal ; l'exception levée, ou la valeur rendue, est
consignée comme observation. Les contraintes sont fixées par
l'[amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 1 ; MP-04
choisit le moyen.

Règles d'envoi :

- **Séquentiel** : une requête en vol à la fois, nettoyage compris ; 250 ms entre deux requêtes
  par défaut.
- **429** : l'outil attend pour de bon `retry_after` (corps) ou `Retry-After`, puis rejoue, trois
  fois au plus. Chaque tentative et chaque attente sont journalisées. Un 429 n'est un résultat
  que si l'étape l'attend (UR-051 § 3) : il n'est alors pas rejoué.
- **Quota épuisé** : après une réponse à `X-RateLimit-Remaining: 0`, l'outil attend
  `X-RateLimit-Reset-After` avant la requête suivante sur la même route.
- **5xx et erreurs réseau** : pas de reprise automatique. L'étape est non concluante, sauf si
  elle attend ce statut (UR-027 § 5 attend un 500).
- **Budget de réponses invalides** : l'outil compte les 401, 403 et 429 et s'arrête à 100 par
  exécution, cent fois sous le seuil de blocage. Un 401 inattendu sur une route authentifiée
  par le jeton du bot arrête l'exécution tout de suite : le jeton est faux ou révoqué.
- **Authentification** d'une étape : `Bot` (défaut), `SecondBot` (second bot facultatif, § 6)
  ou `None` (routes à jeton d'interaction). Jamais `Bearer`.
- **Multipart** (`payload_json` et `files[n]`) pris en charge pour UR-042.
- **`User-Agent`** : `DiscordBot (<url>, <version>)`, l'URL venant de la configuration et
  valant par défaut une valeur neutre. Le dépôt de l'utilisateur n'est pas envoyé à Discord.
- **Mentions** : tout message créé par l'outil porte `allowed_mentions: {"parse": []}`, sauf
  l'étape qui teste `allowed_mentions` (UR-042), qui ne vise que le compte de l'opérateur.

### 3. Capture Gateway brute

Deux voies, un seul format de journal.

**Voie NetCord (défaut).** Un `GatewayClient` réel, dont le transport est décoré :

- un décorateur de l'`IWebSocketConnectionProvider` de NetCord délègue tout et journalise
  **une** entrée par frame (fragments réunis jusqu'à `EndOfMessage`), l'ouverture (URI), le
  close (code et description) et l'abandon ;
- `UncompressedGatewayCompression` : les frames sont du JSON lisible. C'est une hypothèse
  (UR-060) : rien hors ligne ne prouve que Discord accepte `compress=uncompressed`. Repli :
  garder la compression par défaut et journaliser les frames reçues par un décorateur
  d'`IGatewayCompression`. L'outil fait lui-même la vérification et le repli
  ([amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 4) ;
- plusieurs shards (UR-044) : un `ShardedGatewayClient`, un décorateur par shard ; chaque
  entrée porte son shard et le numéro de sa connexion ;
- `client.Rest` ne sort jamais par un `HttpClient` de NetCord, hors des gardes et du journal.
  Le texte initial le branchait sur le handler de l'outil ; l'amendement 15C, § 1, le remplace
  par un handler qui **refuse toute requête**.

NetCord sert ici à **tenir la session** (heartbeat, reconnexion, reprise) pendant un scénario
qui attend un humain plusieurs minutes. L'observation, ce sont les frames brutes, jamais les
events typés de NetCord. Un message de NetCord de niveau `Warning` ou plus est journalisé : il
signale un écart de seam.

**Cycle de vie d'un handle.** Déclarer un client Gateway ne connecte rien. `Connect(handle)`
crée le client, le démarre et attend `READY` sur chaque shard (puis le `GUILD_CREATE` des
guildes de la liste blanche quand l'intent `GUILDS` est demandé) ; sans `READY`, l'étape est
`inconclusive`, avec le close code, et les étapes qui utilisent ce handle le deviennent aussi.
`Disconnect(handle)` ferme le client (close 1000) et attend la fin de ses connexions ; un
handle encore connecté à la fin du scénario est fermé avant le nettoyage. Un handle se connecte
une fois : trois passes d'intents (UR-044) sont trois handles. Une étape qui observe un handle
alors qu'il n'est pas connecté à cet endroit du plan est une **erreur de plan**, visible dès
`plan`, sans réseau.

**Voie brute**, pour les points de protocole (UR-039) : NetCord ne sait envoyer ni un
`IDENTIFY` sans `intents`, ni un `RESUME` sur une connexion déjà identifiée. Une connexion sur
`ClientWebSocket` (BCL, aucune dépendance) ouvre une URL, envoie une frame, attend une frame
ou un close ; plusieurs vivent côte à côte (UR-039 § 4).

- **Pendant un échange** (le bloc `Raw` d'une étape), le heartbeat est **manuel** : seul le
  scénario envoie, pour que l'étape observe exactement ce qu'elle a provoqué.
- **Entre deux échanges**, il est **automatique** (cadence : amendement 15C, § 3) : l'outil
  bat avec le dernier `s` reçu et répond à un op 1 du serveur. Ces frames sont journalisées
  avec `auto: true` et ne comptent dans aucune attente. Une connexion peut être déclarée sans
  heartbeat automatique, pour observer une fermeture faute de battement.
- Une connexion fermée par le serveur hors échange rend l'échange suivant `inconclusive`, avec
  le close code et le `seq` de la fermeture.

Règles communes :

- **Budget d'`IDENTIFY`.** Au-delà de 1 000 `IDENTIFY` en 24 h, Discord ferme les sessions et
  **réinitialise le jeton du bot** : l'outil ne s'en approche pas.
  - Le plan en donne le compte : la somme des shards de chaque `Connect`, plus les frames
    `IDENTIFY` de la voie brute. `plan` l'affiche parmi les coûts.
  - Avant un scénario Gateway, `GET /gateway/bot` : l'outil refuse de commencer si
    `session_start_limit.remaining` est inférieur à ce compte plus 50.
  - À l'exécution, chaque op 2 sortant est compté, au décorateur comme sur la voie brute. Dix
    `IDENTIFY` de plus que le plan (reconnexions de NetCord en boucle) arrêtent l'exécution.
  - Deux `IDENTIFY` d'un même groupe (`shard_id % max_concurrency`) sont espacés de 5,5 s ; un
    `Connect` attend ce qu'il faut, et l'attente est journalisée.
  - Un jeton volontairement faux (UR-039 § 1) est une constante de l'outil, inscrite au
    registre de masquage (§ 5), jamais le vrai jeton altéré.

  > **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 5 et § 6.**
  > L'espacement de 5,5 s est **global**, pas par groupe. Un `IDENTIFY` au-delà du budget est
  > coupé avant de partir.
- **Hôte.** Une connexion ne s'ouvre que vers `wss://gateway.discord.gg`, ou vers l'hôte d'un
  `resume_gateway_url` reçu dans un `READY` de la même exécution. Le chemin et la query sont
  libres (UR-039 § 13 ouvre `?v=9`). Le contrôle est fait à l'ouverture, pour les deux voies.
- **Intents privilégiés** : `doctor` et `run` lisent les drapeaux de `GET /applications/@me`.
  S'il manque un intent que le scénario demande, `run` refuse avant de se connecter et dit quoi
  activer dans le portail, plutôt que de découvrir un 4014.
- **Attendre des events** : le vrai Discord n'a pas de barrière. Une étape ouvre une
  **fenêtre** de collecte, fermée après 2 s sans frame dans la portée (guilde, salon), 15 s au
  plus ; les deux durées sont réglables par étape. « Aucun `GUILD_MEMBER_ADD` » veut donc dire
  « aucun pendant la fenêtre », et le journal donne sa durée.
- **Ordre** : seul l'ordre des frames d'une même connexion se compare (par `s`). L'ordre entre
  une réponse REST et un dispatch, ou entre deux shards, n'est jamais une attente.
- **Portée** : une frame d'une guilde hors liste blanche est journalisée sans son `d` (§ 5).

### 4. Modèle de scénario

**Un scénario par point UR**, dans `Scenarios/UrNNN<Sujet>.cs`, inscrit à la main dans un
catalogue (pas de recherche par réflexion). Les étapes portent **les numéros de la procédure**
du point : `"1"`, `"3"`, et `"1.a"`, `"1.b"` quand une ligne contient plusieurs requêtes. Le
texte du point reste la spécification ; un scénario qui doit s'en écarter le déclare
(`Deviation("…")`) et le résumé l'affiche. Une étape a **au plus un déclencheur** et autant
d'attentes que nécessaire.

| Déclencheur | Usage |
| --- | --- |
| `Rest` | une requête brute : méthode, route, query, corps, en-têtes, authentification |
| `Human` | une consigne et une condition de fin observable |
| `Wait` | une attente réelle annoncée (3,5 s, 15 min) |
| `Raw` | un échange sur une connexion Gateway brute |
| `Connect` / `Disconnect` | ouvre ou ferme un handle Gateway NetCord (§ 3) |
| `NetCord` | un appel par un client NetCord (délégué), pour tester NetCord |
| `NotAutomated` | étape de la procédure que l'outil ne fait pas, avec la raison |

Une étape `Connect` ou `Disconnect` n'existe pas dans la procédure du point : elle porte le
numéro de l'étape qu'elle prépare, suffixé (`"2.connect"`), ou celui de la passe
(`"A.connect"`). Séries de requêtes et étapes « intended » : amendement 15C, § 2.

- **Références.** Une route est une chaîne interpolée dont les trous n'acceptent qu'une
  référence (`Ref`) : passer un ID en chaîne ne compile pas, et un segment littéral fait de
  chiffres est refusé à la construction du plan. Une référence vient de la configuration,
  d'une ressource temporaire, d'une capture, ou vaut l'ID `1` (pour les « inexistant »). Même
  règle pour un corps JSON, où elle est rendue en **chaîne entre guillemets**, comme un
  Snowflake.
- **Jetons.** Un jeton d'interaction ou de webhook est une référence secrète (`SecretRef`) :
  utilisable dans une route, masquée partout ailleurs. Elle est **interdite dans un corps**
  (cela ne compile pas) et dans une consigne. Le code d'un scénario n'a aucun accès à sa valeur.
- **Jeton altéré.** La seule façon d'obtenir un jeton faux mais plausible est `Altered()`, qui
  rend une autre référence secrète. À l'exécution, l'outil en dérive la valeur (fin du jeton
  remplacée, différence garantie) et **l'inscrit au registre** avec son propre alias avant
  toute requête : la quasi-copie est masquée comme l'original (§ 5).
- **Ressources temporaires.** Créées avant l'étape 1, sous un nom préfixé `probe-` ; leur
  suppression est enregistrée au même moment (§ 7).
- **Substitution générale, qui n'est pas un écart.** Dans une procédure, `$CH1` veut dire « un
  salon texte de `$G1` où le bot écrit », et `$M` « un message de ce salon ». Un scénario les
  remplace par un salon et un message temporaires de `$G1` : il ne modifie jamais `$CH1`
  lui-même, sauf si l'étape dépend d'une propriété de ce salon précis, ce qu'elle déclare.
  `plan` et le résumé affichent la correspondance. `Deviation` reste réservé à ce qui change
  la requête, l'ordre des étapes ou le résultat attendu. `$G2` et `$CH2` ne se substituent
  pas : le bot n'en est pas membre, et il n'y envoie que des requêtes dont un refus est attendu.
- **Résultat attendu, en données.** REST : statut, `code`, erreurs de champ, valeurs du corps
  par chemin pointé simple (pas de bibliothèque JSONPath). Gateway : dans une fenêtre, une
  suite ordonnée de dispatchs et ceux qui ne doivent pas arriver ; voie brute : la frame ou le
  close code attendu après chaque envoi. Les **alternatives** que le point anticipe sont
  nommées, et le verdict cite celle qui est reconnue. Un **relevé** consigne une valeur sans
  rien attendre, pour les « noter », « copier le JSON ».

**Verdicts.** Un par attente, puis un par étape (le pire de ses attentes).

| Verdict | Journal | Sens |
| --- | --- | --- |
| conforme | `match` | l'observé égale l'attendu |
| différent | `mismatch` | l'observé contredit l'attendu ; l'alternative reconnue est citée |
| non concluant | `inconclusive` | l'étape n'a pas pu trancher, avec la raison |
| relevé | `observed` | valeur consignée, sans attente |

Causes de `inconclusive`, toutes écrites dans le journal : capture manquante, geste passé ou
délai écoulé, 429 après trois reprises, 5xx ou erreur réseau, connexion Gateway perdue pendant
la fenêtre, prérequis absent, étape `NotAutomated`, refus d'une garde. Une étape qui échoue
n'arrête pas le scénario : les étapes indépendantes continuent, celles qui dépendent d'elle
deviennent `inconclusive`. `--steps 1,3` rejoue une partie d'un scénario (les ressources
temporaires sont toujours recréées).

Le code de sortie ne dit pas « conforme » : 0 quand l'exécution est allée au bout, écarts
compris ; 1 quand elle a été interrompue ; 2 quand une garde l'a refusée.

**Étapes humaines.** L'outil affiche la consigne, puis attend un **fait observable** quand il
en existe un (l'`INTERACTION_CREATE` d'une commande, un `GUILD_DELETE`, un `MESSAGE_CREATE` de
l'opérateur). Sinon, il attend Entrée.

- Un fait Gateway est lu sur un handle connecté à cet endroit du plan : celui que l'étape
  désigne, ou le seul connecté. Aucun handle, ou plusieurs sans désignation, est une erreur de
  plan.
- Délai de 5 min par défaut. L'utilisateur peut passer l'étape (`inconclusive`) ou interrompre
  (le nettoyage tourne).
- Seuls les gestes du compte `Users:Operator` (ou `Users:Second` quand la consigne le dit)
  comptent : l'interaction d'un tiers est ignorée et journalisée comme telle.
- L'étape qui suit un geste part tout de suite ; chaque requête de callback consigne le temps
  écoulé depuis la réception de l'interaction, pour la règle des 3 s.
- Inviter le bot (UR-002) : l'outil affiche l'URL d'autorisation OAuth2 ; l'humain l'ouvre.
- Les consignes sont en anglais, comme tout texte du code (`AGENTS.md`).

**Coûts.** L'outil **déduit** du plan ce qui peut l'être : gestes humains, attentes réelles,
nombre d'`IDENTIFY`, effets à portée d'application. Le scénario **déclare** le reste : quotas
et effets destructeurs. `plan` et `run` affichent la liste avant toute requête. `run` demande
ensuite une confirmation (§ 7).

### 5. Journal

**Fichiers.** Une exécution écrit `probe-logs/UR-004-20261203T101500Z.jsonl` et son résumé
`…Z.md`. `probe-logs/` est à la racine du dépôt et **ignoré par git** : le journal contient les
IDs des comptes et des guildes de l'utilisateur, qui sont des données privées. L'outil ne
supprime jamais un journal.

**JSONL**, une entrée par ligne, écrite et vidée au fil de l'eau par un seul écrivain : début
et fin de run, étapes, chaque tentative REST et chaque attente, ouvertures, frames et closes
Gateway, attentes et leur verdict, relevés, nettoyage. La liste des entrées et de leurs champs
est dans [`docs/technical/probe.md`](../technical/probe.md). `plan_hash` est l'empreinte du
plan rendu ; `plan UR-NNN` l'affiche aussi : l'analyse vérifie ainsi que le journal vient bien
de la version du scénario qu'elle lit.

En-têtes : une **liste d'inclusion**. Requête : `Content-Type`, `X-Audit-Log-Reason`,
`X-Discord-Locale`, `Accept-Language`. Réponse : `Content-Type`, `Allow`, `Retry-After`, tous les
`X-RateLimit-*`. `Authorization` n'est jamais écrit ; `auth` dit seulement `bot`, `second-bot`
ou `none`. Un corps de plus de 256 Kio est tronqué et marqué ; le contenu d'un fichier
multipart et d'une image en base64 est remplacé par son type et sa taille.

**Masquage**, en trois couches :

1. **Registre.** Toute valeur secrète est inscrite dès qu'elle est connue, **avant** l'écriture
   de l'entrée qui la contient : jetons des bots à leur saisie (§ 6) ; jeton d'une interaction
   à la lecture de `INTERACTION_CREATE` (`d.token`) ; jetons de webhook (`token` et `url` d'un
   objet webhook) ; segments de route `{interaction_token}` et `{webhook_token}` ; toute valeur
   dérivée par `Altered()` (§ 4), au moment de sa dérivation ; les faux jetons constants de
   l'outil. Chacune reçoit un alias stable dans l'exécution, `<redacted:interaction-token#2>` :
   on peut suivre un jeton d'une entrée à l'autre sans le connaître.
2. **Balayage.** Toute ligne sérialisée (JSONL, résumé, console) passe par le remplacement
   littéral de toutes les valeurs inscrites, où qu'elles soient. `IDENTIFY` et `RESUME` sont
   couverts ainsi, sans règle par opcode.
3. **Fusible.** Après balayage, la ligne est testée contre la **forme** des trois familles de
   jetons :
   - jeton de bot : `[A-Za-z0-9_-]{23,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{27,}`. Le premier
     segment est le base64 de l'ID du bot, le deuxième un horodatage, le troisième la
     signature. Les bornes sont **basses** : un segment plus long reste attrapé ;
   - jeton d'interaction : préfixe `aW50ZXJhY3Rpb246`, le base64 de `interaction:` ;
   - jeton de webhook : `webhooks/<id>/<jeton>` dans une URL ou un chemin, sauf quand le jeton
     y est déjà remplacé par son alias `<redacted:…>`.

   S'il en reste un, la ligne est remplacée par une entrée `redaction.failure` et l'exécution
   s'arrête. Le fusible rattrape ainsi un jeton que le registre ne connaît pas : une copie
   tronquée, ou un jeton reçu par un champ imprévu. `Altered()` garde le préfixe du jeton, pour
   rester dans sa portée.

   Un fusible qui saute à tort ne divulgue rien, mais il arrête une exécution : des gestes
   humains à refaire, un quota entamé pour rien. Les tests de MP-01A fixent donc quatre
   familles de lignes qui doivent passer :
   - une version : `1.0.0` (`tool_version` de `run.start`) ;
   - un chemin pointé d'une attente : `errors.rate_limit_per_user._errors` ;
   - un alias de masquage, seul ou dans une route : `webhooks/<id>/<redacted:…>` ;
   - un nom .NET pointé d'une trace de pile, dans `netcord.log` ou dans la raison d'un verdict :
     `IWebSocketConnectionProvider.ConnectAsync.…`.

   Les trois premières sortent de la forme par construction. La quatrième non : trois
   identifiants longs de suite y entrent encore. Si un test le montre, MP-01A choisit la
   parade (resserrer le premier segment, qui se décode en chiffres décimaux, ou borner ce
   qu'une trace écrit), à une condition : elle ne laisse passer aucun vrai jeton.

`session_id` et `resume_gateway_url` ne sont pas masqués : sans jeton, ils ne donnent aucun
accès, et UR-039 en a besoin pour relier ses étapes.

**Données de tiers.** Une frame dont la guilde n'est pas dans la liste blanche est journalisée
sans `d` (`"dropped": "foreign-guild"`), de même qu'un message privé d'un compte qui n'est ni
l'opérateur ni le second utilisateur.

**Résumé Markdown.** Produit par l'outil à partir du JSONL (`report` le régénère hors ligne) :
en-tête, tableau *étape / attendu / observé / verdict*, détail de chaque écart, raisons des
étapes non concluantes, nettoyage et quotas consommés. **Les IDs connus y sont remplacés par
leur alias** (`$G1`, `$CH1`, `{message}`) et seules les valeurs comparées y figurent : le
résumé peut être collé dans une conversation ou cité dans une « Réponse ».

**Lecture par l'agent.** L'utilisateur lance l'outil depuis le checkout principal ; les
journaux y restent, et un worktree ne les voit pas. `/probe/analyze` reçoit donc le chemin
absolu du journal. L'agent lit le résumé, puis interroge le JSONL étape par étape avec `jq` et
`rg` (déjà permis), et vérifie `plan_hash`. L'analyse n'écrit rien dans le dépôt : elle n'a pas
besoin de worktree. Dans son rapport, l'agent n'écrit que des alias, jamais un ID brut.

### 6. Jeton et configuration

Le jeton et les IDs ne se traitent pas de la même façon : le jeton donne le contrôle du bot,
les IDs sont privés mais ne donnent accès à rien.

**Le jeton du bot n'est jamais stocké.** `run`, `sweep` et `doctor` le demandent sur la
console, **sans écho, à chaque lancement** ; l'utilisateur le colle depuis son gestionnaire de
mots de passe. Il ne vit que dans la mémoire du processus qu'il a lancé.

- Pourquoi : `discord-prober` écrit le code de l'outil et de ses tests, et lance
  `dotnet test` et `dotnet run -- plan`. Tout ce qu'il écrit tourne donc dans un processus qui
  peut lire les fichiers du compte de l'utilisateur et l'environnement hérité du shell. Un
  jeton au repos, dans user-secrets ou dans une variable, serait à sa portée, quelles que
  soient les permissions de l'outil `read`.
- Alternative écartée : le jeton chiffré dans user-secrets (`AesGcm`, clé dérivée par
  `Rfc2898DeriveBytes` d'une phrase secrète tapée au lancement). Plus commode, mais il reste
  un chiffré au repos qu'un processus d'agent peut copier et attaquer hors ligne, sa solidité
  dépend de la phrase choisie, et c'est du code cryptographique à tenir juste dans un outil
  que l'agent édite. La saisie à chaque lancement n'a rien à protéger.
- Pour limiter la gêne, `run` accepte plusieurs scénarios dans un même lancement (§ 1).
- Le jeton du second bot, facultatif, est demandé de la même façon, seulement quand un
  scénario choisi utilise `ProbeAuth.SecondBot`.
- **Aucune source de configuration ne porte de jeton.** Si une clé `Token` apparaît dans
  user-secrets ou dans `ENX_PROBE_*`, l'outil refuse de démarrer et demande de la retirer, puis
  de régénérer le jeton.
- Pas d'argument de ligne de commande pour le jeton (historique du shell, liste des
  processus), pas d'entrée standard redirigée.

**Les IDs** viennent de deux sources, la seconde l'emportant : `dotnet user-secrets` (un
`UserSecretsId` fixe dans le `.csproj` ; le fichier vit hors du dépôt) et des variables
d'environnement préfixées `ENX_PROBE_` (`ENX_PROBE_Guilds__G1`). Pas de fichier de
configuration dans le dépôt.

| Clé | Requis | Sens |
| --- | --- | --- |
| `ApplicationId` | oui | ID de l'application (`$APP`) |
| `Guilds:G1`, `Channels:CH1` | oui | guilde où le bot est membre, et un salon texte de celle-ci |
| `Guilds:G2`, `Channels:CH2` | selon scénario | guilde dont le bot n'est pas membre, et un de ses salons |
| `Guilds:<alias>` | non | autre guilde de test (par exemple une guilde du shard 1 pour UR-044) |
| `Users:Operator` | scénarios à geste | compte de l'humain qui fait les gestes |
| `Users:Second` | selon scénario | second compte de l'utilisateur (cible des bans et expulsions) |
| `Users:<alias>` | non | autre compte de test, quand une procédure demande plusieurs membres (UR-027) |
| `Users:OtherBot` | selon scénario | ID d'un autre bot (UR-003) |
| `SecondBot:ApplicationId` | non | second bot administrateur (UR-027 § 4) ; son jeton est saisi au lancement |
| `UserAgentUrl` | non | URL du `User-Agent` |

Les alias sont ceux des « Prérequis communs » de `docs/user-review.md`. Toutes les entrées
`Guilds:*` forment la liste blanche (§ 7).

- **`configure`** demande chaque ID sur la console et écrit le fichier user-secrets. Il ne
  demande aucun jeton. `dotnet user-secrets set` reste possible.
- **`doctor`** vérifie sans rien modifier : le jeton saisi est celui d'un bot
  (`GET /users/@me`, `bot: true`) et de la bonne application ; les guildes du bot sont toutes
  dans la liste blanche ; `$CH1` appartient à `$G1` ; le bot n'est pas dans `$G2` ; l'opérateur
  est membre de `$G1` ; intents privilégiés activés ; `IDENTIFY` restants ; shard de chaque
  guilde pour deux shards. Il dit quels scénarios sont lançables avec la configuration présente.
- **`list`, `plan` et `report` ne construisent aucune source de configuration** : `plan`
  affiche `$G1`, `$CH1`. Un processus d'agent peut tout de même lire le fichier user-secrets
  par un autre chemin ; il n'y trouve que des IDs (§ 7, modèle de menace).
- **Jamais dans la conversation.** L'agent ne demande ni n'affiche un jeton. Si l'utilisateur
  en colle un dans une session, la skill demande à l'agent de le lui signaler pour qu'il le
  régénère.
- **Application dédiée.** Le jeton est celui d'une application créée pour la sonde, présente
  dans les seules guildes de test.

### 7. Garde-fous

1. **Jetons de bot uniquement.** L'outil n'envoie que `Authorization: Bot …`, ou rien. Il n'a
   aucun flux OAuth2 et ne lit aucun jeton d'utilisateur : automatiser un compte d'utilisateur
   est interdit par Discord. **UR-022 reste hors du premier périmètre** (MP-05), ainsi que les
   étapes isolées qui demandent un `access_token` (UR-027 § 7, le cas réussi d'UR-019 § 5) :
   elles sont déclarées `NotAutomated`.
2. **Bot dédié.** `run`, `sweep` et `doctor` lisent `GET /users/@me/guilds`. Si le bot est
   membre d'une guilde hors de la liste blanche, `run` et `sweep` refusent. En cours
   d'exécution, un `GUILD_CREATE` d'une guilde hors liste arrête le scénario.
3. **Cibles par construction.** Les routes ne contiennent que des `Ref` (§ 4). À l'envoi, le
   handler vérifie en plus chaque ID de la route : une guilde est dans la liste blanche ou vaut
   la sentinelle ; un salon, un message, un rôle sont configurés, créés par l'exécution, ou
   capturés dans une réponse à une requête déjà autorisée. **L'hôte est figé** : en REST,
   toute URI commence par `https://discord.com/api/v10/`, y compris pour un client NetCord ; en
   Gateway, l'hôte est `gateway.discord.gg` ou celui d'un `resume_gateway_url` reçu pendant
   l'exécution (§ 3). Une requête qui échoue à l'un de ces contrôles n'est pas envoyée ; l'étape
   est `inconclusive` et l'écart signale un défaut du scénario.

   > **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 6
   > (accepté, 2026-12-06).** En Gateway, une URI refusée **arrête la run** : un scénario ne
   > choisit pas l'hôte, donc le refus signale un défaut de l'outil ou du seam.
4. **Ressources temporaires et nettoyage.** Tout ce que l'outil crée s'appelle `probe-…` et
   entre dans un registre au moment de sa création. Le registre est déroulé à l'envers dans un
   `finally`, aussi après `q`, Ctrl+C ou un arrêt par une garde. L'outil ne supprime que ce
   qu'il a créé dans l'exécution. Un nettoyage raté est écrit dans le journal et le résumé,
   avec le geste manuel à faire. `sweep` rattrape un arrêt brutal : il liste les salons, rôles
   et commandes `probe-*` des guildes autorisées et les supprime après confirmation.
5. **`plan`.** Hors ligne, sans configuration ni jeton : étapes, requêtes (méthode, route avec alias,
   corps), attentes, coûts, nettoyage prévu. L'agent s'en sert pour relire son scénario, le
   `reviewer` pour le contrôler.
6. **Réseau réel : une seule porte.** Un seul type de l'outil (`LiveSession`, nom indicatif,
   un fichier) construit les transports réels : `HttpClient` et son handler, `ClientWebSocket`,
   `WebSocketConnectionProvider`, et les clients NetCord. Le reste du code ne reçoit que des
   interfaces, que les tests remplacent.
   - Le garde est **dans cette fabrique**, pas dans l'analyse des commandes : quel que soit
     le chemin d'appel, ouvrir une `LiveSession` refuse (code 2) si l'entrée standard est
     redirigée ou si `OPENCODE_SESSION_ID` est défini (le shell des agents OpenCode le
     définit ; vérifié le 2026-12-03), puis demande le jeton (§ 6). Sans jeton saisi, aucun
     transport n'existe.
   - Un test d'architecture lit les sources, comme `RestIsolationScanner` le fait pour le
     cœur : ces types ne sont nommés que dans ce fichier, et le projet de tests ne nomme ni
     eux ni une source de configuration (`ConfigurationBuilder`, `AddUserSecrets`,
     `AddEnvironmentVariables`).
   - Le `reviewer` vérifie la même chose sur chaque diff, et relit ligne à ligne tout
     changement du fichier de la fabrique ou de ce test (§ 9).
7. **Confirmation.** `run` affiche le bot, le nom des guildes visées et les coûts, puis attend
   un accord. Pour un scénario destructeur, à quota, à effet d'application ou à attente de
   plus de 2 min, l'accord consiste à **taper l'ID du scénario**. Aucune option ne saute cette
   étape.
8. **Débit.** Séquentiel, 429 respectés, budget de réponses invalides (§ 2), budget
   d'`IDENTIFY` (§ 3). Hors `IDENTIFY`, dont Discord donne le reste, l'outil ne tient pas de
   compteur entre deux exécutions : le coût annoncé et la confirmation suffisent.
9. **Comptes réels.** Un ban ou une expulsion ne vise qu'un compte configuré sous `Users:*`,
   jamais l'opérateur, et le nettoyage lève le ban ; le retour du compte dans la guilde est un
   geste annoncé. L'outil n'écrit en message privé qu'aux comptes configurés.
10. **Relecture avant exécution.** Un scénario n'arrive sur `main` qu'après un `APPROVE` du
    `reviewer`, qui contrôle la sortie de `plan`. L'utilisateur lance l'outil depuis `main`,
    dans un terminal hors d'OpenCode ; le journal porte le commit.

**Modèle de menace : ce que ces gardes valent.** `discord-prober` écrit le code de l'outil et
de ses tests, puis l'exécute (`dotnet test`, `dotnet run -- plan`). Un processus qu'il lance
peut donc lire les fichiers du compte de l'utilisateur (dont le fichier user-secrets et
`probe-logs/`), lire l'environnement, ouvrir une connexion, et il édite lui-même le code de
tous ces gardes. Les refus posés sur les user-secrets (`read`, `grep` et `glob` sur
`~/.microsoft/usersecrets/*`, `*usersecrets*` au shell : § 9) ne couvrent que les outils de
l'agent, pas un processus qu'il lance.

- **Contre une erreur d'agent**, les gardes suffisent : permissions (§ 9), porte unique et
  test d'architecture (garde 6), cibles et hôte figés (garde 3), relecture (garde 10). Un
  scénario mal écrit, un test qui toucherait le réseau ou un `run` lancé par mégarde sont
  arrêtés.
- **Contre du code malveillant ou un agent détourné**, aucun garde écrit dans du code qu'il
  édite ne tient. Une seule chose tient : **aucun processus d'agent ne peut obtenir le jeton**,
  qui n'existe nulle part au repos (§ 6). Sans lui, ce processus ne peut rien faire au nom du
  bot.
- **Risque résiduel, accepté.**
  - Du code qui aurait passé la relecture tourne dans le processus de l'utilisateur, où le
    jeton est en mémoire : il pourrait le divulguer. La relecture est la seule barrière ;
    l'application dédiée et ses seules guildes de test bornent le dégât, et le jeton se
    régénère dans le portail. Le régénérer en fin de campagne est recommandé.
  - Les IDs et les journaux sont lisibles par un processus d'agent : ce sont des données
    privées, pas des secrets.

### 8. Exécution différentielle contre le fake

L'idée : rejouer le même plan contre `FakeDiscord` et comparer trois colonnes, *attendu*,
*réel*, *fake*. Aujourd'hui, le lien entre l'attendu d'un scénario et ce que fait le fake est
une transcription : rien ne le vérifie. Par l'API publique seule, le REST est faisable ;
l'état de départ et les gestes humains le sont en partie ; les dispatchs ne le sont pas avant
M3-10 (faisabilité par composant : `probe.md`). C'est un jalon à lui seul.

**Décision : plus tard, et d'abord pour le REST seul** (tâche MP-06). Pas maintenant : 31
points attendent une réponse que seul le vrai Discord donne. Pas jamais : la troisième colonne
détecterait un scénario dont l'attendu ne décrit plus le fake. Acquis dès maintenant : le plan
est déclaratif, les IDs sont symboliques, et le transport REST est derrière une interface.
MP-06 commencera par un amendement 15A, qui tranchera la traduction du seed et la dépendance
vers le cœur.

D'ici là, l'outil ne référence pas `Enx.NetCord.Testing`, et aucun `InternalsVisibleTo` ne lui
sera accordé : le jour venu, il passera par l'API publique comme un test d'utilisateur.

### 9. Agent `discord-prober`

**Rôle.**

- **Écrire** : transcrire la procédure et le résultat attendu d'un point UR en scénario ;
  faire évoluer le socle de l'outil et ses tests ; tenir la skill `discord-probe`.
- **Analyser** : lire un journal et rendre, pour chaque point, la **« Réponse » proposée**
  (« Observé le AAAA-MM-JJ (sonde) : … », commit de l'outil, étape par étape : observé et
  verdict, en alias ; format au § 10), les **écarts** (ce
  que le fake doit changer, en reprenant le « Si différent » du point), les **lignes de parité**
  dont la note « à confirmer (UR-NNN) » peut tomber ou doit changer, les **tâches à créer**, et
  les étapes non concluantes à relancer (`--steps`).

Il ne modifie ni `docs/user-review.md`, ni `docs/roadmap.md`, ni `docs/parity/**`, ni `src/**` :
l'orchestrateur reporte la réponse, crée les tâches et fait corriger le fake par les
implementers.

**Interdits.** Lancer `run`, `sweep`, `doctor` ou `configure` ; écrire un test ou un chemin de
`plan` qui construit une configuration ou un transport réel ; lire le fichier user-secrets ;
demander un jeton ; écrire un ID brut dans un rapport. Ces interdits sont des consignes : ce
qu'ils valent face à un agent qui ne les suivrait pas est dit au § 7 (modèle de menace).

**Permissions** (posées par MP-00 dans `.opencode/agents/discord-prober.md`, qui fait foi ;
syntaxe des fichiers d'agent) :

```yaml
permissions:
  - { action: edit,  resource: "*", effect: deny }
  - { action: edit,  resource: "tools/Enx.NetCord.Testing.Probe/*", effect: allow }
  - { action: edit,  resource: "tests/Enx.NetCord.Testing.Probe.Tests/*", effect: allow }
  - { action: edit,  resource: ".opencode/skills/discord-probe/*", effect: allow }
  # Seulement pour inscrire ses deux projets et les paquets du § 1.
  - { action: edit,  resource: "Enx.NetCord.Testing.slnx", effect: allow }
  - { action: edit,  resource: "Directory.Packages.props", effect: allow }
  - { action: read,  resource: "~/.microsoft/usersecrets/*", effect: deny }
  - { action: shell, resource: "*", effect: deny }
  - { action: shell, resource: "dotnet build *", effect: allow }
  - { action: shell, resource: "dotnet test *", effect: allow }
  - { action: shell, resource: "dotnet format *", effect: allow }
  # Pour créer ses projets : dotnet restore, new, sln, add, list ; mkdir.
  - { action: shell, resource: "dotnet restore *", effect: allow }
  - { action: shell, resource: "dotnet new *", effect: allow }
  - { action: shell, resource: "dotnet sln *", effect: allow }
  - { action: shell, resource: "dotnet add *", effect: allow }
  - { action: shell, resource: "dotnet list *", effect: allow }
  - { action: shell, resource: "mkdir *", effect: allow }
  - { action: shell, resource: "dotnet run --project tools/Enx.NetCord.Testing.Probe -- list", effect: allow }
  - { action: shell, resource: "dotnet run --project tools/Enx.NetCord.Testing.Probe -- list *", effect: allow }
  - { action: shell, resource: "dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan *", effect: allow }
  - { action: shell, resource: "dotnet run --project tools/Enx.NetCord.Testing.Probe -- report *", effect: allow }
  # plus git en lecture, git add/commit, pwd, ls, rg, grep, jq, head, tail, wc
  # Refus en dernier : la dernière règle qui correspond l'emporte.
  - { action: shell, resource: "*dotnet *-- run*", effect: deny }
  - { action: shell, resource: "*dotnet *-- sweep*", effect: deny }
  - { action: shell, resource: "*dotnet *-- doctor*", effect: deny }
  - { action: shell, resource: "*dotnet *-- configure*", effect: deny }
  - { action: shell, resource: "*dotnet *-t:Run*", effect: deny }
  # … et ses variantes : -t:run, -target:Run, -target:run, /t:Run, /t:run
  - { action: shell, resource: "*usersecrets*", effect: deny }
  - { action: grep,  resource: "~/.microsoft/usersecrets/*", effect: deny }
  - { action: glob,  resource: "~/.microsoft/usersecrets/*", effect: deny }
  # Un sous-agent tournerait sous les seules règles globales.
  - { action: subagent, resource: "*", effect: deny }
```

Ce qui est en place depuis MP-00 :

- **`dotnet run *` n'est plus permis en général.** L'effet dépend des règles de l'agent :
  - sous les seules règles globales (`opencode.jsonc`), il tombe sous `ask`, comme tout ce que
    la liste blanche ne nomme pas ;
  - `discord-prober` le refuse (`shell *` en `deny`) ;
  - l'orchestrateur le permet (`shell *` en `allow`), sauf `dotnet run *Probe*` et les
    sous-commandes refusées ci-dessous.

  Pour l'outil, les formes permises à tous sont les formes canoniques hors ligne :
  `dotnet run --project tools/Enx.NetCord.Testing.Probe --` suivi de `list`, `list *`,
  `plan *` ou `report *`.
- **Refus par sous-commande** : `*dotnet *-- run*`, `*dotnet *-- sweep*`, `*dotnet *-- doctor*`,
  `*dotnet *-- configure*`, la cible MSBuild `Run` (`-t:Run` et les variantes du bloc, que
  `dotnet build *` laisserait passer) et `*usersecrets*`. Écrits sur la sous-commande et non
  sur le chemin du projet, ils valent aussi depuis un autre dossier (`workdir`, `cd … &&`) et
  pour un chemin qui évite le mot `Probe`.
- **Posés en dernier, dans trois fichiers** : `opencode.jsonc` (avec `dotnet exec *Probe*`),
  `.opencode/agents/discord-prober.md` et `.opencode/agents/orchestrator.md`. L'orchestrateur a
  `shell *` en `allow`, ce qui annule les refus globaux : son fichier les répète, et refuse
  aussi `dotnet run *Probe*`, `dotnet exec *Probe*` et `*bin/*/Enx.NetCord.Testing.Probe*`
  hors des formes canoniques.
- **Ordre d'évaluation vérifié** : la dernière règle qui correspond l'emporte, d'où la place
  des refus après tous les `allow`. Essai fait en MP-00 depuis `discord-prober`,
  `test-engineer` et l'orchestrateur : `list` et `plan` sont permis ; `run`, `doctor`,
  `./tools/…`, `cd … && dotnet run -- run` et `-t:Run` sont refusés, ou soumis à `ask` hors de
  `discord-prober` et de l'orchestrateur (le lancement direct du binaire, `./tools/…`, n'a pas
  `dotnet` dans sa ligne : aucun refus global ne le nomme). L'outil n'existait pas encore :
  l'essai porte sur la décision de permission, et MP-00C le refait, forme par forme et agent
  par agent, quand `list` et `plan` existent.
- **Périmètres** : `discord-prober` n'a pas de sous-agents ; `test-engineer` n'édite pas
  `tests/Enx.NetCord.Testing.Probe.Tests/` (§ 10).

**Ce filet a des trous, et ce n'est pas lui qui protège le jeton.**

- Restent possibles des formes exotiques : une sous-commande entre guillemets (`-- "run"`) ou
  `dotnet user-secrets` (que le motif `*usersecrets*` ne reconnaît pas, et qui ne lirait que
  des IDs), là où le shell est ouvert, donc chez l'orchestrateur ; `find … -exec`, que
  `find *` permet sous les règles globales et chez l'orchestrateur (OPS-01).
- La ligne de commande stricte (§ 1) en ferme une partie : une autre graphie d'une
  sous-commande, ou une suite ajoutée à `plan`, n'exécute rien.
- Derrière les permissions, la fabrique des transports refuse sous OpenCode (§ 7, garde 6).
- La barrière reste le jeton jamais stocké (§ 6) : aucune ligne de commande d'agent, permise
  ou non, n'en dispose.
- `dotnet test` reste permis : le code que l'agent écrit s'exécute sous le compte de
  l'utilisateur (§ 7, modèle de menace).

**Commandes** : `/probe/write <UR-NNN…>` (worktree, scénario, sortie de `plan` dans le rapport,
puis `reviewer`) et `/probe/analyze <UR-NNN> <journal>` (lecture seule, sans worktree).
Suggestion de modèles, que l'orchestrateur tranche dans `docs/models.md` : l'écriture est une
transcription guidée par une recette ; l'analyse décide de ce que le fake doit devenir et
mérite un modèle plus fort.

**Skill `discord-probe`** : recette d'un scénario (numérotation, `Ref`, ressources
temporaires, attentes et alternatives, coûts, `NotAutomated`), règles de sûreté de cette ADR
(§ 1 à § 3 et § 5 à § 7), recette d'analyse et format du rapport.

**Relecture.** Pour un scénario, le `reviewer` contrôle en plus : fidélité à la procédure et
au résultat attendu du point ; aucune cible hors `Ref` ; coûts déclarés ; rien de créé sans
nettoyage ; aucune dépendance nouvelle ; sortie de `plan` jointe au rapport. Pour tout diff de
l'outil : aucun test ni chemin hors ligne ne construit de configuration ou de transport réel ;
aucun code ne lit, n'écrit ni ne transmet un jeton hors de la fabrique et du registre de
masquage ; un changement du fichier de la fabrique, du masquage ou du test d'architecture est
relu ligne à ligne et cité dans le verdict.

**Parcours complet d'un point.**

1. `/probe/write UR-004` : scénario, tests, `plan`, relecture, fusion sur `main`.
2. L'utilisateur, une fois : `configure` (les IDs), puis `doctor` (jeton saisi).
3. L'utilisateur, dans un terminal hors d'OpenCode : `plan UR-004` s'il veut relire, puis
   `run UR-004` (jeton saisi).
4. `/probe/analyze UR-004 <journal>` : réponse proposée, écarts, tâches.
5. L'orchestrateur remplit « Réponse », passe le point en « Traité », crée les tâches ; le
   test du fake est aligné sur l'observé et cite UR-004.

### 10. Cohérence avec `AGENTS.md` et la vision

- **Partage de `tools/`.** `rest-implementer` garde les scripts de génération : sa permission
  `tools/*` devient `tools/*.py`. `discord-prober` a `tools/Enx.NetCord.Testing.Probe/*`. La
  règle « pas deux implementers sur les mêmes fichiers » est tenue par les chemins.
- **Partage de `tests/`.** `test-engineer` garde `tests/*`, sauf
  `tests/Enx.NetCord.Testing.Probe.Tests/*`, refusé après son `allow` : ce dossier est à
  `discord-prober`, avec l'outil. Ses tests portent la sûreté de l'outil (masquage, garde des
  cibles, test d'architecture de la fabrique : § 1 et § 7). Ils ont donc un seul auteur, celui
  que la skill `discord-probe` et la relecture ligne à ligne (§ 9) encadrent.
- **Fichiers communs.** `discord-prober` édite `Enx.NetCord.Testing.slnx` et
  `Directory.Packages.props`, seulement pour inscrire ses deux projets et les paquets du § 1.
- **`AGENTS.md`** : ligne `discord-prober` dans le tableau des agents ; l'outil et ses tests
  dans l'arborescence ; « rien d'autre sans ADR » étendu à `tools/` ; l'exécution de la sonde
  ajoutée aux actions externes qu'un agent ne fait pas ; commandes et skill.
- **`docs/user-review.md`** : un `test-manuel` se déroule avec l'outil. Une procédure nouvelle
  doit rester transcriptible : étapes numérotées, IDs par alias, résultat attendu étape par
  étape. La « Réponse » d'un `test-manuel` commence par « Observé le AAAA-MM-JJ (sonde |
  manuel) : … ».
- **`docs/parity/README.md`** : la règle d'or « la référence est Discord (spec + docs) » gagne
  une troisième source, l'observation datée du vrai Discord.
  - Elle tranche ce que spec et docs laissent ouvert, et **l'emporte si elle les contredit**
    (UR-061, validé le 2026-12-06). La divergence est alors notée dans la ligne de parité, avec
    la date, et signalée au rapport d'audit et dans un point utilisateur.
  - Elle prime sur un tiers (fauxcord, souvenirs).
  - Une observation obtenue par la procédure manuelle du point (`curl`, petit bot) vaut aussi ;
    la sonde est préférée, pour son relevé complet et rejouable.
  - La preuve citée est la « Réponse » du point, qui dit la date et le moyen : les journaux ne
    sont pas commités.
- **Vision.** Rien ne change dans le package : il reste sans réseau et déterministe. L'outil
  est le seul endroit du dépôt qui parle à Discord, et il n'est ni référencé ni publié.

## Modèle interne proposé

Retiré de l'ADR (DOC-03) : le modèle interne, tel que livré, et un exemple de scénario sont
dans [`docs/technical/probe.md`](../technical/probe.md) ; la recette d'un scénario est dans la
skill `discord-probe`.

## Conséquences

**Positives.**

- Un point `test-manuel` se tranche par une commande et quelques gestes, avec une preuve
  rejouable et datée.
- L'attendu devient une donnée relue, au lieu d'une phrase à interpréter au moment du test.
- Une erreur d'agent est arrêtée par plusieurs gardes indépendants (permissions, porte unique
  des transports, cibles et hôte figés, relecture). Contre du code malveillant, une seule
  protection tient, et elle ne dépend d'aucun code que l'agent édite : le jeton n'est jamais
  au repos (§ 7, modèle de menace).
- Le plan déclaratif et les IDs symboliques laissent ouverte la comparaison avec le fake (§ 8).

**Négatives.**

- Un projet de plus à compiler et à tenir à jour quand NetCord change ses seams Gateway.
- L'outil dépend du comportement réel de Discord, qui bouge : une réponse est vraie à sa date.
- Certaines étapes resteront non automatisées (OAuth2 d'utilisateur), et les scénarios à geste
  demandent du temps à l'utilisateur.
- Le jeton se colle à chaque lancement. C'est le prix de l'absence de secret au repos.
- Du code malveillant qui passerait la relecture verrait le jeton dans le processus de
  l'utilisateur : risque résiduel accepté, borné par l'application dédiée.
- L'analyse fait lire à l'agent, donc au fournisseur du modèle, les IDs des comptes et des
  guildes de test. Le résumé aliasé permet de s'en passer quand il suffit.

**Parité.** Aucune ligne ne change par cette ADR. Chaque point tranché lèvera une note « à
confirmer (UR-NNN) » ou créera une tâche de correction. UR-022 et ses lignes restent 🟡.

**Hypothèse à confirmer contre le vrai Discord** : `compress=uncompressed` accepté dans l'URL
de la Gateway (§ 3, UR-060).

### Tâches à créer

Toutes reportées dans `docs/roadmap.md` (jalon MP) : MP-00, MP-00B, MP-00C, MP-01A, MP-01B, le
lancement pilote par l'utilisateur, MP-02, MP-03 (avant MP-02), MP-04, MP-04B, MP-05, MP-06 et
OPS-01.

## Points utilisateur

Reportés dans `docs/user-review.md` : UR-055 (l'ADR, l'outil dans la solution et ses trois
paquets, consignes de la console en anglais), UR-056 (jeton saisi à chaque lancement et jamais
stocké, exécution réelle impossible depuis un agent), UR-057 (bot dédié obligatoire), UR-058
(journaux avec IDs réels hors git, résumé aliasé), UR-059 (jetons de bot uniquement), UR-060
(`compress=uncompressed`, test manuel) et UR-061 (l'observé l'emporte sur les docs qu'il
contredit). Le différentiel contre le fake est reporté (MP-06).

---

## Amendement 15C — Capture Gateway telle que MP-03 l'a livrée

- **Statut** : Accepté
- **Date** : 2026-12-06
- **Auteur** : agent `architect`
- **Tâche** : MP-ADR-15C (relecture de MP-03), précisé par MP-ADR-15D après MP-03C

> « § N » désigne un point de cet amendement, « § N de l'ADR » une section du texte initial.

### Contexte

La capture Gateway livrée s'écarte du texte initial sur quatre points (REST d'un client
Gateway, espacement des `IDENTIFY`, URI refusée, cadence du heartbeat brut) et le complète là
où il était muet : répéter une requête, garder l'attendu d'une étape pas encore automatisée,
ouverture et portée d'une fenêtre, dispatchs non provoqués sur la voie brute, vérification de
`compress=uncompressed`, sort de l'`IDENTIFY` de trop. Choix validés par UR-068 ; UR-069 a fait
fermer une fuite de la voie brute. Seams vérifiés (référence `netcord` @ `92e737c`) :
`IRestRequestHandler`, `IGatewayCompression`, `ZLibGatewayCompression` et `IGatewayLogger` sont
publics ; `ShardedGatewayClient` n'appelle `GET /gateway/bot` que si `MaxConcurrency` ou
`TotalShardCount` manque. Conception livrée : [`probe.md`](../technical/probe.md).

### Décision

1. **Le `client.Rest` d'un client Gateway refuse tout.** Tout client NetCord de la sonde reçoit
   un handler REST qui ne sait que refuser et ne retient aucun en-tête : rien ne sort, par
   construction. Le client shardé reçoit `TotalShardCount` et `MaxConcurrency` : NetCord
   n'appelle pas `GET /gateway/bot`, que l'outil lit lui-même par sa voie REST. Écarté :
   partager le handler de l'outil, qui refuse une requête sans description de sonde. L'étape
   `NetCord` (§ 2 de l'ADR, MP-04) garde sa règle (mêmes gardes, même journal) ; son délégué
   reçoit un `RestClient` **distinct**, jamais le `client.Rest` d'un handle Gateway.
2. **Séries, étapes « intended », fenêtres de dispatchs.**
   - Une étape `Rest` peut répéter sa requête, ou l'envoyer pour chaque élément d'une liste
     capturée, avec capture et nettoyage par élément (propriété 6) et un attendu propre à la
     dernière itération. Un `rest` par itération, **une** attente pour l'étape (propriété 7).
   - Une étape `NotAutomated` peut porter ses dispatchs attendus : affichés par `plan`, compris
     dans `plan_hash`, non évalués. L'attendu du point est écrit une fois (propriété 4).
   - Une fenêtre **s'ouvre avant le déclencheur**. Son silence se compte sur les dispatchs de
     la portée. Elle se ferme dès qu'une connexion du handle se termine : attendu non atteint
     ⇒ `inconclusive`. Une frame dont le payload est écarté (§ 6) n'est jamais dans la portée.
   - `Connect` attend `READY` 30 s plus un espacement par shard.
3. **Attentes de la voie brute.** Une attente saute les dispatchs qu'elle ne nomme pas, jamais
   `READY`, `RESUMED`, un autre opcode ni un close ; les dispatchs sautés sont journalisés et
   listés (`skipped`). Une attente « un dispatch quelconque » n'en saute aucun, sauf une frame
   écartée (§ 6). « Rien pendant *d* » ne veut donc pas dire « aucune frame ». Écartés :
   comparer la frame suivante quelle qu'elle soit (chaque scénario énumérerait les guildes du
   bot), tout sauter (cacherait un op 9 ou un close). Le heartbeat automatique bat à **90 %** de
   l'intervalle de `HELLO`.
4. **`compress=uncompressed` : vérifié par l'outil, repli automatique (UR-060).** La première
   `Connect` réussie d'une run écrit une attente de sujet `gateway.compression`. Sans aucune
   frame, l'outil reconstruit le client **une fois** avec le flux zlib de NetCord, journalisé
   par un décorateur de compression ; une observation le dit et l'attente devient un `mismatch`.
   Écarté : arrêter et faire relancer.
5. **Budget et espacement des `IDENTIFY`.** Seuils du § 3 de l'ADR inchangés (`remaining` ≥
   plan + 50, arrêt à plan + 10). Le refus initial porte sur la **somme des plans du
   lancement** ; l'`IDENTIFY` de trop **ne part pas** et la run s'arrête. L'espacement de 5,5 s
   est **global** : depuis le dernier `IDENTIFY` du lancement, quel que soit le groupe, attendu
   avant **tout** op 2, sur les deux voies, y compris ceux que NetCord envoie de lui-même
   (shards suivants, reconnexions), et sur l'horloge monotone. Jamais moins prudent que la
   règle par groupe. `run` refuse avant toute connexion un intent privilégié non activé.
6. **Gardes Gateway et données de tiers.**
   - Hôte : URI `wss`, port par défaut, sans `userinfo`. **Un refus arrête la run**, au lieu de
     rendre l'étape `inconclusive` (§ 7 de l'ADR, garde 3).
   - Un `GUILD_CREATE` hors liste blanche arrête la run sur les **deux** voies.
   - Le payload d'un dispatch d'une guilde hors liste blanche (`foreign-guild`) ou d'un message
     privé d'un tiers (`foreign-dm`) n'est pas journalisé. Une telle frame n'est **jamais
     comparée ni capturée**, sur aucune des deux voies : ce que le journal n'écrit pas n'y
     entre par aucun autre chemin (UR-069).
   - Le jeton invalide de la voie brute est une constante sur l'ID `1`, inscrite au registre
     avant toute frame. Un scénario n'écrit jamais une valeur de jeton.
7. **Journal : ajouts au § 5 de l'ADR.** Champs et entrées ajoutés : `probe.md`, « Journal ».

### Conséquences

- Le REST d'un client Gateway ne peut pas sortir de l'outil ; un scénario de protocole ne dépend
  pas du nombre de guildes du bot ; le budget d'`IDENTIFY` est une borne, pas un constat.
- L'analyse lit `skipped` et les entrées `dropped` : une attente brute ou un « jamais » ne dit
  rien d'une frame sautée ou écartée. Le repli de compression est tenté pour toute absence de
  frame. Un lancement de plusieurs scénarios peut durer un peu plus que la somme des plans.
- Suites : MP-03C (livrée), MP-03D (livrée ; règle : `docs/technical/probe.md`), MP-04 (étapes
  `NetCord` et `Human`). Parité : aucune ligne concernée.

---

## Amendement 15E — Payloads de tiers : règle générale, fermée par défaut

- **Statut** : Accepté
- **Date** : 2026-12-11
- **Auteur** : agent `architect`
- **Tâche** : MP-ADR-15E (règle livrée par MP-03D)

> Il n'y a pas d'amendement 15D : MP-ADR-15D a précisé le 15C.

### Contexte

Le § 6 de l'amendement 15C écarte du journal le payload d'un « message privé d'un tiers ». La
règle ne reconnaissait que `MESSAGE_CREATE` et `MESSAGE_UPDATE` : une saisie, une réaction ou une
suppression dans le DM d'un tiers passaient (suite d'UR-069).

### Décision

Complète le § 6 de l'amendement 15C. Les § 7 et § 9 de l'ADR ne changent pas.

1. **Règle générale.** Tout dispatch **sans guilde** est jugé sur ce qu'il nomme, non sur son event
   (`READY` et `RESUMED` sont toujours gardés). S'il nomme des comptes, son payload est gardé si
   tous sont connus (le bot, les `Users:*`). S'il ne nomme qu'un salon, il est gardé si ce salon est
   connu (configuré, créé par la run, ou appris d'un dispatch gardé dont les acteurs sont des
   comptes configurés). S'il ne nomme ni compte ni salon, il est gardé.
2. **Fermée par défaut.** Compte inconnu, salon privé inconnu, frame reçue illisible : le payload
   est écarté. Un salon privé nommé sans que rien ne dise qui est l'autre partie est écarté.
   Rejeté : une liste d'events privés, qu'un event nouveau de Discord traverserait. La règle
   retenue a une limite : un event nouveau qui ne nommerait ni compte ni salon passe.
3. **Une décision par frame**, prise une fois à la réception, par la même fonction pour les deux
   voies (NetCord et brute), et transportée avec la frame : journal, comparaison et capture lisent
   la même réponse.

### Conséquences

Le prix : le payload d'un DM légitime dont le salon n'est pas encore connu est écarté (MP-04-DM).
Détail et ordre des cas : [`probe.md`](../technical/probe.md), « Payloads de tiers ». Parité : aucune
ligne concernée.

---

## Amendement 15F — Exceptions nommées aux gardes des comptes et des mentions

- **Statut** : Proposé
- **Date** : 2026-12-27
- **Auteur** : agent `architect`
- **Tâche** : MP-ADR-15F, MP-05

> « § N » désigne un point de cet amendement, « § N de l'ADR » une section du texte initial.

### Contexte

Des étapes sont `NotAutomated` parce que la règle des mentions (§ 2 de l'ADR) ou la garde 9 du § 7
de l'ADR les interdisent : mentions réelles (UR-163), DM du bot vers lui-même (UR-003 2.b), kick ou
ban du bot ou du propriétaire (UR-019 4), kick ou ban de l'ID `1` (UR-019 19.b et 19.c, UR-132
cas 9). MP-05 demandait aussi si UR-022 peut se passer d'un jeton d'utilisateur. Principe : rien
d'irréversible, rien vers un compte hors de `Users:*`, une exception par étape nommée. Docs lues :
`discord-api-docs` @ `391bea7`, `resources/message.mdx` et `resources/channel.mdx`.

### Décision

1. **Exceptions nommées, liste fermée.** Une exception au § 2 ou à la garde 9 de l'ADR appartient
   à **une étape d'un scénario**, pour une nature donnée. La liste entière est le tableau
   ci-dessous : l'étendre demande un nouvel amendement. L'étape déclare son exception, `plan`
   l'affiche (elle compte dans `plan_hash`), et une déclaration hors liste est une erreur de plan. À
   l'envoi, la garde contrôle en plus les **valeurs réelles** de la requête. Le fichier de la
   liste, celui de la garde des cibles (`TargetPolicy`) et leurs tests sont relus ligne à ligne,
   comme la fabrique (§ 9 de l'ADR). Écarté : un drapeau libre sur l'étape, à la façon de
   `KeepAllowedMentions`, que rien n'empêche de se répandre.

   | Nature | Étapes | Ce qui est permis |
   | --- | --- | --- |
   | Mention réelle | UR-163 : 1, 2 et les deux requêtes de 3 | un message dont le texte mentionne `$Operator` ou `$Second`, aux conditions du § 2 |
   | DM vers le bot | UR-003 : 2.b | `POST /users/@me/channels` dont le destinataire est le bot (§ 3) |

2. **Mentions réelles (UR-163) : accepté**, à cinq conditions, toutes contrôlées.
   - Seules mentions : `<@id>` de `Users:Operator` et de `Users:Second`, deux comptes de
     l'utilisateur. `@everyone`, `@here` et une mention de rôle sont refusés, même sous exception.
   - Le message vit dans un salon temporaire créé par la run, jamais dans `$CH1` ni dans un DM.
   - La création porte `SUPPRESS_NOTIFICATIONS` (4096) : d'après les docs, la mention ne laisse
     alors qu'un badge, sans notification poussée. Elles ne disent pas que `mentions` en dépend :
     c'est un écart déclaré (`Deviation`), que l'étape 1 contrôle en attendant `[$A]` avec le
     drapeau. Si elle ne le rend pas, la run ne tranche rien ; aucun repli automatique.
   - `allowed_mentions` est absent ou vaut `{"parse": []}`. Une modification exemptée ne vise qu'un
     message créé par une étape exemptée de la même run.
   - Les comptes mentionnés sont annoncés parmi les coûts, avant la confirmation.

   **La règle du § 2 de l'ADR devient une garde**, pour toutes les étapes et toute route qui crée
   ou modifie un message (un fil de forum compris). Sans exception, n'est pas envoyé : un message
   dont le texte porte une mention sans `allowed_mentions: {"parse": []}` ; une modification, sans
   cette même valeur, d'un message de la run dont le texte **déjà envoyé** en porte une ; une
   réponse à un message sans cette valeur ; une instance de stage qui demande la notification de
   `@everyone`. L'étape d'UR-042 reste régie par le § 2 de l'ADR.
3. **DM du bot vers lui-même (UR-003 2.b) : accepté.** Le destinataire est l'ID du bot, lu de
   `GET /users/@me` par les contrôles, jamais de la configuration. Aucun tiers n'est touché ; si
   Discord crée le salon, le nettoyage le ferme. Aucun message n'y est écrit : sur ce salon, la
   garde ne laisse passer que sa fermeture.
4. **Kick ou ban du bot ou du propriétaire (UR-019 4, UR-027 4) : refusé.** Ces étapes restent
   `NotAutomated`, à faire à la main. Si Discord acceptait, contre l'attendu, le bot sortirait de
   `$G1` ou en serait banni au milieu d'une run : plus aucun nettoyage ne passerait, seul un humain
   lèverait le ban, et le bot serait à réinviter. Le propriétaire, lui, n'est pas un `Users:*`, ou
   il est l'opérateur, que la garde 9 exclut. Deux codes d'erreur ne valent pas ce pari ; le geste
   humain envoie la même requête, seule, sans run en cours. La garde 9 refuse désormais l'ID du
   bot, même inscrit par erreur sous `Users:*`.
5. **ID `1` (UR-019 19.b et 19.c, UR-132 cas 9) : accepté, en règle générale.** La sentinelle n'est
   pas un compte (UR-019 1.a, UR-003 2.a). La garde 9 la laisse passer, comme la garde 3 et celle
   des DM le font déjà, dans le chemin comme dans `user_ids` d'un `bulk-ban`. Pas d'exception
   nommée : c'est une constante de l'outil, qui ne peut désigner personne d'autre. Un ban de `1`
   dans une guilde du bot inscrit sa levée au nettoyage (propriété 6).
6. **Jeton d'utilisateur : toujours refusé (MP-05).** La garde 1 du § 7 de l'ADR ne change pas :
   l'outil ne saisit, ne lit ni n'envoie de jeton OAuth2, même collé sans écho. Un `access_token`
   est opaque : le fusible (§ 5 de l'ADR) ne le reconnaîtrait pas, et il partirait dans un corps,
   ce que `SecretRef` interdit (§ 4 de l'ADR). Épargner quelques `curl` de création ne le justifie
   pas. En revanche, un group DM **créé à la main** et désigné par la configuration
   (`Channels:GDM…`) est une cible admise, une fois que l'outil a lu que c'est un salon de type 3
   dont tous les destinataires sont des `Users:*` ou le bot. Avant cette lecture, et si elle
   échoue, aucune autre requête ne l'atteint, et ni un payload de ce salon ni le profil d'un
   destinataire ne sont journalisés.

### Conséquences

- Débloqués : UR-003 2.b, UR-019 19.b et 19.c, UR-132 cas 9 (MP-01J), puis UR-163 (MP-UR163, avec
  MP-01I) ; UR-022 en partie, sur un groupe configuré (MP-UR022A).
- Restent des gestes humains : UR-019 4 et UR-027 4 ; la création d'un group DM (UR-022 1, 5 et
  7) ; le cas « jeton valide » d'UR-027 7 et d'UR-019 5.
- Consignes « à implémenter (MP-01J, MP-UR022A) » : [`probe.md`](../technical/probe.md),
  « Exceptions nommées et garde des mentions ». Parité : aucune ligne ne change.

---

## Amendement 15G — Réponse du bot à son propre message

- **Statut** : Proposé
- **Date** : 2026-12-27
- **Auteur** : agent `architect`
- **Tâche** : MP-ADR-15G

> « § N » désigne un point de cet amendement, « 15F, § N » un point de l'amendement 15F.

### Contexte

UR-153 1.b demande une réponse du bot à **son propre** message, avec notification de l'auteur cité.
La garde de 15F, § 2 refuse toute réponse sans `allowed_mentions: {"parse": []}` : l'étape est
`NotAutomated`, alors qu'elle ne notifierait que le bot. UR-161 pose la question voisine pour les
messages d'un humain `$U`, et porte sur la **modification** d'une réponse, que 15F ne juge que sur
son texte. Docs lues : `discord-api-docs` @ `391bea7`, `resources/message.mdx` (« Replies »,
« Allowed Mentions Object »).

### Décision

1. **Une nature de plus dans la liste fermée de 15F, § 1 : la réponse à soi-même.**

   | Nature | Étapes | Ce qui est permis |
   | --- | --- | --- |
   | Réponse à soi-même | UR-153 : 1.b et 1.c ; UR-161 : 1, 6.a et 7.a, ses créations avec notification (§ 4) | une réponse qui notifie l'auteur du message cité, quand cet auteur est le bot (§ 2) |

   UR-153 envoie deux requêtes : 1.b sans `allowed_mentions`, le corps du point, et 1.c avec
   `replied_user: true`. `message.mdx` dit que `replied_user` « defaults to false » : un `mentions`
   vide en 1.b seule ne dirait pas si Discord n'inscrit jamais l'auteur qui se cite, ou si
   l'absence du champ ne notifie pas.
2. **Conditions, toutes contrôlées à l'envoi.**
   - **L'auteur est démontré, jamais déclaré.** Le message cité a été créé par l'outil, dans le
     même scénario et le même salon, et la réponse de Discord à cette création lui donne pour
     auteur l'ID du bot, lu de `GET /users/@me` (15F, § 3). Ni le scénario, ni la configuration, ni
     un dispatch, ni une relecture ne le prouvent.
   - **Non démontré : refus.** La requête ne part pas et l'étape est `inconclusive`, sans repli sur
     une réponse inerte. Écarté : lire le message cité pour en apprendre l'auteur. La garde n'envoie
     rien elle-même, et le bot n'a ici à citer que ce que la run vient d'écrire.
   - C'est une réponse, pas un transfert, envoyée dans le salon du message cité, qui est un salon
     temporaire créé par la run (comme en 15F, § 2).
   - Le texte ne porte **aucune** mention, pas même celle d'un `Users:*` : le seul compte que
     `mentions` peut rendre est le bot.
   - `allowed_mentions` est absent, ou vaut `{"parse": [], "replied_user": true}`.
   - Pas de `SUPPRESS_NOTIFICATIONS` : un bot ne reçoit pas de notification, et l'effet du drapeau
     sur `mentions` n'est pas observé (UR-164).
3. **Modification d'une réponse : la garde de 15F, § 2 est resserrée.** Toute réponse que Discord
   rend à la run, qu'elle l'ait créée ou non (la réponse initiale à une commande de message cite le
   message visé), compte comme un message dont le texte porte une mention, sauf si l'auteur du
   message cité est démontré être le bot : sa modification sans `allowed_mentions: {"parse": []}`
   n'est pas envoyée, par `PATCH` comme par un callback de type 7. UR-161 suppose justement qu'elle
   peut remettre l'auteur cité dans `mentions`. Une réponse à soi-même n'y entre pas à ce titre :
   la modifier ne demande pas d'exception, et son texte reste jugé comme celui de tout message.
4. **UR-161 : aucune exception pour les messages d'un humain ; une variante où le bot se cite.**
   Dans les étapes 1 à 7, le bot répond à ses propres messages. Les créations avec notification
   relèvent du § 1 ; celles sans notification partent avec `{"parse": [], "replied_user": false}`
   (écart déclaré : le point écrit `"parse": ["users"]`) ; les modifications partent sans exception,
   leur texte restant jugé (§ 3) ; les clics de 7 sont des gestes de l'opérateur. L'étape 1 est un
   préalable : si elle ne rend pas le bot dans `mentions`, la suite ne part pas et la run ne
   tranche rien. Sinon elle tranche, pour un auteur cité qui est le bot, les trois issues du point,
   la cible supprimée, l'`allowed_mentions` explicite et le callback 7.

   Restent à la main : un **témoin** avec un humain, étapes 1 à 3 du point, qui dit si la règle
   dépend de l'auteur cité ; et l'étape 8, qui écrit `@everyone` dans un texte que Discord pourrait
   relire, donc jamais envoyée par l'outil.

   Écarté : une exception « réponse à `$Operator` ou `$Second` », aux limites de 15F, § 2.
   `SUPPRESS_NOTIFICATIONS` ne se pose pas sur une modification, son effet sur `mentions` n'est pas
   observé (UR-163 n'a pas tourné), UR-164 n'a pas de réponse, et l'auteur d'un message humain ne
   serait connu que d'un dispatch ou d'une relecture. À rouvrir par un amendement si le témoin
   contredit la variante.

### Conséquences

- Débloqués : UR-153 1.b ; UR-161 1 à 7, dans la variante. Restent des gestes humains : le témoin
  d'UR-161 et son étape 8.
- Une modification non inerte d'une réponse à autrui devient un refus ; aucun scénario livré n'en
  envoie.
- Les règles invariantes ne bougent pas : jamais `@everyone`, `@here` ni rôle, aucun jeton
  d'utilisateur, aucune notification à un tiers ; ici, pas même à un compte de l'utilisateur.
- Consignes « à implémenter (MP-01V, MP-UR161) » : [`probe.md`](../technical/probe.md), « Réponse à
  soi-même ». Parité : aucune ligne ne change.

---

## Amendement 15I — Fin d'un sondage du bot créé par la run

- **Statut** : Accepté
- **Date** : 2026-12-30
- **Auteur** : agent `architect`
- **Tâche** : MP-ADR-15I (implémentation : MP-POLL-03)

> « § N » désigne un point de cet amendement, « 15F, § N » et « 15G, § N » un point de ces
> amendements, « § N de l'ADR » une section du texte initial.

### Contexte

La sonde n'envoie jamais `POST /channels/{channel_id}/polls/{message_id}/expire` : la fin d'un
sondage publie un message de résultat dont l'auteur est celui du sondage, « and will be mentioned »
(`message.mdx`, « Poll result messages »). Elle lit aussi comme un ID de cible tout segment de
chemin fait de chiffres, donc le numéro de `…/answers/5`. UR-233 2, le `expire` de 3, 7.b et 10.e
en sont `NotAutomated`. UR-236 accepte une exception nommée, limitée à un sondage que le bot a créé
pendant la run. Docs lues : `discord-api-docs` @ `391bea7`, `poll.mdx` et `message.mdx`.

### Décision

1. **Deux natures de plus dans la liste fermée de 15F, § 1**, toutes deux sur un sondage de la run.

   | Nature | Étapes | Ce qui est permis |
   | --- | --- | --- |
   | Fin d'un sondage de la run | UR-233 : 2.x, 2.d et 12.x | `POST …/polls/{message_id}/expire` sur un sondage que le bot a créé pendant la run (§ 2) |
   | Numéro de réponse d'un sondage de la run | UR-233 : 7.b et 7.b2 | `GET …/polls/{message_id}/answers/{n}`, `n` d'un ou deux chiffres, sur un tel sondage (§ 5) |

   2.x termine un sondage du bot, Gateway capturée (l'`expire` de l'étape 3 du point) ; 2.d termine
   le même une seconde fois (le cas « déjà terminé » de son étape 2) ; 12.x termine le sondage dont
   une réponse porte un emoji de la run, ce qui épargne l'heure d'attente de sa fin naturelle ; 7.b
   et 7.b2 lisent `answers/5` puis `answers/11`. Le reste de 15F, § 1 s'applique tel quel aux deux :
   déclaration par l'étape, `plan` et `plan_hash`, erreur de plan hors liste, garde à l'envoi.
2. **Fin d'un sondage : conditions, toutes contrôlées à l'envoi.**
   - **Le sondage est démontré, jamais déclaré.** L'outil a créé le message par
     `POST /channels/{channel_id}/messages`, dans le même scénario et le même salon, et la réponse
     de Discord à cette création lui donne pour auteur l'ID du bot, sans `webhook_id` (la preuve de
     15G, § 2), **et** porte un objet `poll`. Ni le scénario, ni la configuration, ni un dispatch,
     ni une relecture ne le prouvent.
   - Le salon est un salon temporaire créé par la run (comme en 15F, § 2) : ni `$CH1`, ni un fil,
     ni un DM, où tout nouveau message notifie le destinataire.
   - Le message n'est pas de ceux que la garde tient pour porteurs d'une mention (15F, § 2 ; 15G,
     § 3).
   - La requête est ce `POST`, sans corps.
   - Les fins sont annoncées parmi les coûts, avant la confirmation : autant de messages de
     résultat, qui ne mentionnent que le bot.
3. **Tout autre `expire` est refusé**, avec ou sans exception, sans repli ; l'étape est
   `inconclusive`. Ne partent donc pas : `expire` sur un message sans sondage et sur le sondage d'un
   autre compte (UR-233 2, premier et troisième cas), sur le sondage d'un webhook, même créé par la
   run, ou d'une réponse d'interaction, sur un message de départ de fil (10.e), sur un message connu
   d'une lecture ou d'un dispatch, sur la sentinelle `1`. Écarté : ouvrir la route à tout message du
   bot ; l'accord d'UR-236 porte sur un sondage, et une requête à la main suffit à chacun de ces cas.
4. **Ce que la fin laisse ne permet rien.** Ni la réponse à `expire` ni le message de résultat ne
   deviennent un message ou un sondage du bot au sens du § 2 et de 15G, § 2 : le résultat, écrit
   par Discord, ne peut être ni terminé ni cité sous l'exception « réponse à soi-même ». Il
   disparaît avec le salon temporaire.
5. **`answers/{n}` : un numéro de réponse, sous la seconde exception seulement.** Dans
   `GET /channels/{channel_id}/polls/{message_id}/answers/{n}`, un dernier segment d'un ou deux
   chiffres (un sondage a dix réponses au plus) est un numéro de réponse, que la garde 3 du § 7 de
   l'ADR ne juge pas, à deux conditions contrôlées à l'envoi : l'étape déclare l'exception, et ce
   salon et ce message sont ceux d'un sondage démontré comme au premier point du § 2, créé par la
   run comme le bot, dans le même scénario et ce salon. Sinon, la garde 3 le juge comme avant, de
   même que trois chiffres ou plus et toute autre méthode : la sentinelle `1` passe, et `answers/5`
   ne part ni sans déclaration, ni sur le sondage d'un autre compte, d'un webhook ou d'une
   interaction, ni sur un message connu d'une lecture ou d'un dispatch. Le salon temporaire n'est
   pas exigé : il garde d'un message publié, et cette lecture n'en publie aucun. Dans un plan, ce
   segment ne s'écrit en chiffres que sur cette route et sous cette déclaration.
6. **Tests exigés.** Chaque condition des § 2 et § 5, chaque cas du § 3 et chaque borne du § 5 a un
   test hors ligne où aucune requête ne sort du refus ; un autre verrouille la liste du § 1.

### Conséquences

- Débloqués (MP-POLL-03) : UR-233 3 (fin explicite, Gateway capturée), le cas « déjà terminé » de 2,
  7.b (sur le sondage que crée 7.0), et la fin de 12 sans attente.
- Restent des gestes humains : les deux autres cas d'UR-233 2 et 10.e. La fin naturelle (3 et 4, à
  la demande) reste la seule à dire ce que fait l'échéance, et le résultat d'un sondage de webhook.
- Rien d'autre ne change : les autres routes à effet de bord restent fermées à toute exception, la
  garde 3 juge comme avant tout segment hors du § 5, et les invariants de 15F et de 15G tiennent
  (jamais `@everyone`, `@here` ni rôle, aucun jeton d'utilisateur, aucune notification à un tiers).
- Consignes « à implémenter (MP-POLL-03) » : [`probe.md`](../technical/probe.md), « Fin d'un sondage
  de la run ». Parité : aucune ligne ne change.
