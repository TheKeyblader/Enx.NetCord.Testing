# 0015 — Outil de sonde contre le vrai Discord

- **Statut** : Proposée
- **Date** : 2026-12-03
- **Auteur** : agent `architect` (demande de l'utilisateur du 2026-12-03)
- **Tâches liées** : MP-ADR-15, MP-00 à MP-05 ; à créer : MP-01A, MP-01B, MP-00B, MP-04B, MP-06
- **Points utilisateur** (`docs/user-review.md`) : à attribuer par l'orchestrateur, voir
  [Points utilisateur](#points-utilisateur)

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

Cinq points lus pour calibrer le modèle, et ce qu'ils exigent de l'outil :

| Point | Nature | Exigence |
| --- | --- | --- |
| UR-004 | REST pur, sans état | corps mal formés (`"rate_limit_per_user": "x"`), arbre `errors` complet, messages exacts |
| UR-017 | REST et dispatchs | ordre de trois dispatchs après un `PUT`, 251 pins (long), salons temporaires de plusieurs types |
| UR-005 | Geste humain | une slash command tapée par cas, réponse par REST dans les 3 s, une attente réelle de 15 min |
| UR-039 | Protocole brut | frames hors séquence ou mal typées, close codes, deux connexions à la fois |
| UR-044 | Shards et intents | deux shards, trois passes d'intents, une guilde qui tombe sur le shard 1 |

D'autres points ajoutent des coûts : 201 créations de commandes pour épuiser le quota
quotidien (UR-051), un changement d'avatar (UR-003), le départ du bot d'une guilde (UR-025),
des bans de comptes réels (UR-027). UR-022 (group DM) et quelques étapes isolées (UR-027 § 7,
UR-019 § 5) demandent un jeton OAuth2 d'utilisateur.

### Contraintes

- `AGENTS.md` : dépendances limitées à NetCord et `Microsoft.Extensions.*` ; une question à
  l'utilisateur avant toute action externe ; `tools/**` appartient aujourd'hui à
  `rest-implementer` (pour `generate-route-inventory.py`) ; le shell des agents est une liste
  blanche, où **`dotnet run *` et `dotnet test *` sont permis à tous** (`opencode.jsonc`).
- `docs/vision.md` : « zéro réseau » décrit la bibliothèque et ses tests. L'outil n'est ni
  publié ni référencé par `src/` ; il sert l'objectif 6 (« parité mesurée ») en ajoutant une
  troisième source à la spec et aux docs : le comportement observé.
- Discord (lu à la tête de la référence `discord-api-docs`, `0a2391b`, en avance sur le SHA
  épinglé) : 50 requêtes par seconde et par bot (`topics/rate-limits.mdx:122`) ; blocage de l'IP
  au-delà de 10 000 réponses 401, 403 ou 429 en 10 minutes (`:132`) ; 200 créations de commandes
  par jour et par portée (`interactions/application-commands.mdx:208`) ; 1 000 démarrages de
  session par jour, `max_concurrency` `IDENTIFY` par tranche de 5 s (`events/gateway.mdx:717`,
  `:783`) ; automatiser un compte d'utilisateur est interdit (`topics/oauth2.mdx:316`) ; un
  group DM se crée avec des jetons `gdm.join` d'utilisateurs (`resources/user.mdx:357`) ;
  `User-Agent: DiscordBot ($url, $versionNumber)` attendu (`reference.mdx:245`).

### Seams NetCord vérifiés

Référence `netcord` @ `670c3a8` (SHA épinglé) ; présence des types et membres contrôlée dans le
package 1.0.0-beta.30, qui fait foi.

- `IWebSocketConnectionProvider.CreateConnection()` et `IWebSocketConnection` (`OpenAsync`,
  `SendAsync`, `ReceiveAsync`, `CloseAsync`, `Abort`, `CloseStatus`, `CloseStatusDescription`)
  sont publics (`NetCord/Gateway/WebSockets/`). `WebSocketConnectionProvider` est public ; la
  `WebSocketConnection` qu'il rend est interne, mais typée par l'interface : on peut l'envelopper.
- NetCord lit une frame en plusieurs `ReceiveAsync` jusqu'à `EndOfMessage`
  (`Gateway/WebSocketClient.cs:529-541`) et envoie chaque message en un `SendAsync` marqué
  `EndOfMessage` (`:227`, `:746`).
- `GatewayClientConfiguration.Compression` accepte `UncompressedGatewayCompression`
  (`Gateway/Compression/`). Son `Name` (`uncompressed`) part dans l'URL :
  `…/?v=10&encoding=json&compress=uncompressed` (`Gateway/GatewayClient.cs:874`).
- `ShardedGatewayClientConfiguration` : `WebSocketConnectionProviderFactory`,
  `CompressionFactory`, `IntentsFactory` (toutes `Func<Shard, …>`), `TotalShardCount`.
- `RestRequestHandler(HttpMessageHandler handler)` est public (`Rest/RestRequestHandler.cs:12`) :
  un `RestClient` NetCord peut passer par le même `HttpMessageHandler` que l'outil.
- `RestException` porte `StatusCode` et `Error` (`RestError` : `Code`, `Message`, arbre
  `IRestErrorGroup`), mais ni les en-têtes ni le corps brut (`Rest/RestException.cs:44-48`).

## Options

### Option A — Garder les procédures manuelles, mieux outillées

Des fichiers `.http` ou des scripts `curl` par point, et `SampleBot` pour les dispatchs. Aucun
code à maintenir. Mais le relevé reste manuel, les captures d'IDs d'une étape à l'autre aussi,
rien ne compare l'observé à l'attendu, et les points de protocole (UR-039) ou à geste humain
chronométré (UR-005) restent hors de portée.

### Option B — Tests xUnit « live », filtrés

Un projet `tests/…Live` dont les tests appellent Discord quand un jeton est configuré.
L'infrastructure existe déjà. Trois défauts la disqualifient :

- `dotnet test` est permis à tous les agents et lancé par la CI. Un test live n'est séparé de
  Discord que par la présence d'un secret sur la machine : l'interdit « l'agent ne lance jamais
  l'outil » ne tiendrait qu'à un filtre.
- Un test passe ou échoue. Ici, un écart n'est pas un échec : c'est une réponse à consigner, et
  une étape peut être non concluante sans que rien soit faux.
- Un runner de tests n'a pas de console pour guider un geste humain ni demander une confirmation.

### Option C — Outil console dédié, scénarios déclaratifs en C#

Un exécutable dans `tools/`, un scénario par point UR, des étapes décrites comme des données
(requête, résultat attendu, captures), un journal JSONL et un résumé.

### Option D — Le même outil, scénarios dans des fichiers de données

Les scénarios en YAML ou JSON, interprétés. L'agent n'écrirait pas de C#. Mais les procédures
réelles ont des captures (« l'ID du message créé à l'étape 1 »), des répétitions (251 pins), des
attentes d'events et des gestes : il faudrait un mini-langage, sans compilateur pour le
vérifier. YAML demanderait en plus une dépendance hors de la liste d'`AGENTS.md`.

## Décision

**Option C.** Les dix sections qui suivent reprennent les questions de la tâche.

Sept propriétés sont normatives ; les noms de types de
[Modèle interne proposé](#modèle-interne-proposé) restent indicatifs.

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

- **Emplacement** : `tools/Enx.NetCord.Testing.Probe/`, console `net10.0`, assembly et espace
  de noms `Enx.NetCord.Testing.Probe`.
- **Dans la solution** : oui, dossier `/tools/` de `Enx.NetCord.Testing.slnx`. La CI le compile
  (`dotnet build -c Release`) et `dotnet format` le contrôle : il ne pourrit pas quand NetCord
  change. `IsPackable` reste `false` (défaut de `Directory.Build.props`). La CI ne l'exécute
  jamais, et `dotnet test` non plus : ce n'est pas un projet de test.
- **Réglages** : `TreatWarningsAsErrors=true` dans le `.csproj` (le build de la solution doit
  rester sans warning). Pas de `GenerateDocumentationFile` : tout est `internal`, l'outil n'a
  pas d'API publique. Pas d'`IsAotCompatible` : l'outil n'est ni publié ni distribué, et
  `Microsoft.Extensions.Configuration` n'a pas à être compatible AOT pour lui.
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
- **Tests de l'outil** : `tests/Enx.NetCord.Testing.Probe.Tests/` (xUnit v3,
  `TestProject.props`, `InternalsVisibleTo`). Ils sont hors ligne : le transport est injecté.
  Ils couvrent ce dont dépend la sûreté : masquage (§ 5), garde des cibles (§ 7), verdicts,
  rendu de `plan`, attentes sur les 429 avec un `TimeProvider` de test.

Commandes, lancées par `dotnet run --project tools/Enx.NetCord.Testing.Probe -- <commande>` :

| Commande | Réseau | Secrets | Qui |
| --- | --- | --- | --- |
| `list` : scénarios, prérequis, coûts | non | non | agent, utilisateur |
| `plan <UR-NNN> [--steps 1,3]` : le dry-run | non | non | agent, utilisateur |
| `report <journal.jsonl>` : régénère le résumé | non | non | agent, utilisateur |
| `configure` : saisie interactive des secrets | non | écrit | utilisateur |
| `doctor` : contrôles en lecture seule contre Discord | oui | lit | utilisateur |
| `run <UR-NNN> [--steps 1,3] [--out <dossier>]` | oui | lit | utilisateur |
| `sweep` : supprime les restes `probe-*` | oui | lit | utilisateur |

Le dry-run est une **commande**, pas une option : une règle de permission se rédige sur un
préfixe (`… -- plan *`), pas sur un drapeau qui peut être n'importe où. `run --dry-run` existe
comme alias, pour l'utilisateur.

### 2. Transport REST brut

**`HttpClient` direct par défaut**, vers `https://discord.com/api/v10`. NetCord ne convient pas
à l'observation :

- ses méthodes typées ne peuvent pas envoyer un corps mal formé ;
- une réussite devient un objet NetCord, sans les champs qu'il ne connaît pas ;
- une erreur devient une `RestException` sans en-têtes ni corps brut ;
- son gestionnaire de quotas attend et rejoue un 429 sans le montrer ;
- un défaut de NetCord (PAR-SEAM-03) masquerait la réponse de Discord.

Un seul point de passage : un `DelegatingHandler` de l'outil (`ProbeHttpHandler`, nom
indicatif) placé sous le `HttpClient`. Il applique la garde des cibles (§ 7), journalise la
requête et la réponse brutes (§ 5), compte les réponses invalides et enregistre les jetons
qu'il voit passer.

**NetCord quand même**, pour les étapes qui testent NetCord lui-même (UR-041 § 3 :
`SendResponseAsync(withResponse: true)` sur un `defer`). L'étape `NetCord` reçoit un
`RestClient` construit avec `new RestRequestHandler(probeHttpHandler)` : ses requêtes passent
par le même handler, donc par les mêmes gardes et le même journal. L'exception levée, ou la
valeur rendue, est consignée comme observation.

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

- `CapturingWebSocketConnectionProvider : IWebSocketConnectionProvider` enveloppe
  `new WebSocketConnectionProvider()` ; sa `CapturingWebSocketConnection` délègue tout et
  journalise.
- En réception, elle accumule les fragments jusqu'à `EndOfMessage` et écrit **une** entrée par
  frame, sur une copie. Un message `Close` devient une entrée avec `CloseStatus` et
  `CloseStatusDescription`. `OpenAsync` (URI), `CloseAsync` et `Abort` ont chacun la leur.
- `Compression = new UncompressedGatewayCompression()` : les frames sont du JSON lisible.
- Deux shards (UR-044) : un `ShardedGatewayClient` avec `TotalShardCount = 2`,
  `WebSocketConnectionProviderFactory = shard => new Capturing…(shard)` et
  `CompressionFactory`. Chaque entrée porte son shard et le numéro de sa connexion.

NetCord sert ici à **tenir la session** (heartbeat, reconnexion, reprise) pendant un scénario
qui attend un humain plusieurs minutes. L'observation, ce sont les frames brutes, jamais les
events typés de NetCord. En prime : un message de NetCord de niveau `Warning` ou plus (frame
qu'il n'a pas su lire) est journalisé, ce qui signale un écart de seam.

> **À vérifier au premier lancement (MP-03)** : que Discord accepte `compress=uncompressed`
> dans l'URL. C'est une option publique de NetCord, mais rien hors ligne ne le prouve. Repli :
> garder la compression par défaut et journaliser les frames reçues par un décorateur
> d'`IGatewayCompression` (résultat de `Decompress`), les frames envoyées restant lues à la
> connexion.

**Voie brute**, pour les points de protocole (UR-039). NetCord ne sait envoyer ni un
`IDENTIFY` sans `intents`, ni un `RESUME` sur une connexion déjà identifiée. Un
`RawGatewayConnection` sur `System.Net.WebSockets.ClientWebSocket` (BCL, aucune dépendance)
ouvre une URL, envoie une frame, attend une frame ou un close. Le heartbeat y est manuel par
défaut (le scénario décide quand envoyer l'op 1) et automatique sur demande. Plusieurs
connexions vivent côte à côte (UR-039 § 4). Les entrées portent `transport: "raw"`.

Règles communes :

- **Budget de sessions** : avant un scénario Gateway, `GET /gateway/bot`. L'outil refuse de
  commencer si `session_start_limit.remaining` est inférieur au nombre d'`IDENTIFY` du plan
  plus 50, et espace les `IDENTIFY` d'un même groupe (`shard_id % max_concurrency`) de 5,5 s.
  Un jeton volontairement faux (UR-039 § 1) est une constante de l'outil, jamais le vrai jeton
  altéré.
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
catalogue (pas de recherche par réflexion). `Id` vaut `UR-NNN`. Les étapes portent **les
numéros de la procédure** du point : `"1"`, `"3"`, et `"1.a"`, `"1.b"` quand une ligne de la
procédure contient plusieurs requêtes. Le texte du point reste la spécification ; un scénario
qui doit s'en écarter le déclare (`Deviation("…")`) et le résumé l'affiche.

Une étape a **au plus un déclencheur** et autant d'attentes que nécessaire.

| Déclencheur | Usage |
| --- | --- |
| `Rest` | une requête brute : méthode, route, query, corps, en-têtes, authentification |
| `Human` | une consigne et une condition de fin observable |
| `Wait` | une attente réelle annoncée (3,5 s, 15 min) |
| `Raw` | un échange sur une connexion Gateway brute |
| `NetCord` | un appel par un client NetCord (délégué), pour tester NetCord |
| `NotAutomated` | étape de la procédure que l'outil ne fait pas, avec la raison |

**Références.** Une route est une chaîne interpolée dont les trous n'acceptent qu'un `Ref` :
`$"/channels/{channel}/messages/pins/{message}"`. Passer un ID en chaîne ne compile pas, et un
segment littéral fait de chiffres est refusé à la construction du plan. Un `Ref` vient de la
configuration (`scenario.Guild("G1")`), d'une ressource temporaire (`TempTextChannel`), d'une
capture (`Capture("id", out var message)`) ou vaut `scenario.Unknown` (l'ID `1`, pour les
« inexistant »). Un jeton d'interaction est un `SecretRef` : utilisable dans une route, masqué
partout ailleurs. Les corps JSON suivent la même règle.

**Ressources temporaires.** `TempTextChannel`, `TempCategory`, `TempMessage`,
`TempGuildCommand`… créent la ressource avant l'étape 1, sous un nom préfixé `probe-`, et
enregistrent sa suppression au même moment (§ 7). Un scénario ne modifie jamais `$CH1` : il
travaille dans un salon temporaire de `$G1`.

**Résultat attendu, en données.**

- REST : statut, `code`, erreurs de champ (chemin dans l'arbre `errors`, `code`, message
  facultatif), valeurs du corps par chemin (égal, `null`, présent, absent, égal à un `Ref`).
  Les chemins sont des chemins pointés simples (`errors.name._errors[0].code`) : pas de
  bibliothèque JSONPath.
- Gateway : dans une fenêtre, une suite ordonnée de dispatchs (nom, valeurs par chemin, shard)
  et une liste de dispatchs qui ne doivent pas arriver. Voie brute : la frame ou le close code
  attendu après chaque envoi.
- **Alternatives nommées** : `Expect.Status(400).Code(30034).Or("429 with retry_after",
  Expect.Status(429))`. Beaucoup de points disent déjà « alternative : … » ou « Discord pourrait
  répondre … » ; le verdict cite alors l'alternative reconnue.
- **Relevés** : `Observe("verified")` consigne une valeur sans rien attendre, pour les
  « noter », « copier le JSON » des procédures.

**Verdicts.** Un par attente, puis un par étape (le pire de ses attentes).

| Verdict | Journal | Sens |
| --- | --- | --- |
| conforme | `match` | l'observé égale l'attendu |
| différent | `mismatch` | l'observé contredit l'attendu ; l'alternative reconnue est citée |
| non concluant | `inconclusive` | l'étape n'a pas pu trancher, avec la raison |
| relevé | `observed` | valeur consignée, sans attente |

Causes de `inconclusive`, toutes écrites dans le journal : capture manquante (une étape
précédente a échoué), geste passé ou délai écoulé, 429 après trois reprises, 5xx ou erreur
réseau, connexion Gateway perdue pendant la fenêtre, prérequis absent (pas de second
utilisateur, aucune guilde sur le shard 1), étape `NotAutomated`, refus d'une garde.

Une étape qui échoue n'arrête pas le scénario : les étapes indépendantes continuent, celles
qui dépendent d'elle deviennent `inconclusive`. `--steps 1,3` rejoue une partie d'un scénario
(les ressources temporaires sont toujours recréées).

Le code de sortie ne dit pas « conforme » : 0 quand l'exécution est allée au bout, écarts
compris ; 1 quand elle a été interrompue ; 2 quand une garde l'a refusée.

**Étapes humaines.** L'outil affiche la consigne, puis attend un **fait observable** quand il
en existe un : l'`INTERACTION_CREATE` de la commande `/probe` venant de l'opérateur, le
`GUILD_DELETE` d'une expulsion du bot, le `MESSAGE_CREATE` d'un message de l'opérateur. Sinon
(activer un intent dans le portail), il attend Entrée.

```text
[UR-005 · step 3 of 9] HUMAN
  In #probe-ur005 (G1), run the slash command /probe.
  Waiting for INTERACTION_CREATE from @operator … 4:52 left      [s] skip   [q] abort
```

- Délai de 5 min par défaut. `s` passe l'étape (`inconclusive`), `q` interrompt (le nettoyage
  tourne).
- Seuls les gestes du compte `Users:Operator` (ou `Users:Second` quand la consigne le dit)
  comptent : l'interaction d'un tiers est ignorée et journalisée comme telle.
- L'étape qui suit un geste part tout de suite. Chaque requête de callback consigne le temps
  écoulé depuis la réception de l'interaction, pour la règle des 3 s.
- Inviter le bot (UR-002) : l'outil affiche l'URL d'autorisation OAuth2 du bot pour la guilde
  visée ; c'est l'humain qui l'ouvre.
- Les consignes sont en anglais, comme tout texte du code (`AGENTS.md`) ; les numéros d'étape
  sont ceux de la procédure française.

**Coûts.** L'outil **déduit** du plan ce qui peut l'être : gestes humains, attentes réelles et
leur somme, nombre d'`IDENTIFY`, effets à portée d'application (commandes globales,
`PATCH /users/@me`). Le scénario **déclare** le reste : `Cost.Quota("application-commands-create",
201, "200 per day per scope")`, `Cost.Destructive("bans $Second from $G1, then unbans")`.
`plan` et `run` affichent la liste avant toute requête. `run` demande ensuite une confirmation
(§ 7).

### 5. Journal

**Fichiers.** Une exécution écrit `probe-logs/UR-004-20261203T101500Z.jsonl` et son résumé
`…Z.md`. `probe-logs/` est à la racine du dépôt (l'outil remonte jusqu'à
`Enx.NetCord.Testing.slnx`) et **ignoré par git** : le journal contient les IDs des comptes et
des guildes de l'utilisateur, qui sont des données privées. L'outil ne supprime jamais un
journal.

**JSONL**, une entrée par ligne, écrite et vidée au fil de l'eau par un seul écrivain. Champs
communs : `seq` (entier croissant), `at` (UTC, ISO 8601 à la milliseconde), `kind`, `step`
(absent hors étape).

| `kind` | Champs propres |
| --- | --- |
| `run.start` | `scenario`, `tool_version` (avec le commit), `plan_hash`, `steps`, alias → ID de la configuration, identité du bot, coûts acceptés |
| `step.start` / `step.end` | `title`, `trigger` ; `verdict`, `reason` |
| `rest` | `attempt`, `via` (`raw`, `netcord`), `auth`, `method`, `route` (avec alias), `path`, `query`, `request_headers`, `request_body`, `status`, `response_headers`, `response_body`, `elapsed_ms`, `since_interaction_ms` |
| `rest.wait` | `cause` (`429`, `bucket`, `pacing`), `wait_ms`, `global`, `scope` |
| `gateway.open` / `gateway.close` | `conn`, `shard`, `transport`, `uri` ; `code`, `description`, `by` (`server`, `client`) |
| `gateway.frame` | `conn`, `shard`, `transport`, `dir` (`in`, `out`), `op`, `t`, `s`, `payload` ou `dropped` |
| `human` | `prompt`, `outcome` (`done`, `skipped`, `timeout`, `aborted`), `waited_ms`, `matched` (`seq` du fait observé) |
| `expectation` | `subject`, `expected`, `observed`, `verdict`, `alternative`, `reason`, `evidence` (liste de `seq`) |
| `observation` | `name`, `value` |
| `cleanup` | `resource`, `outcome`, `evidence` |
| `netcord.log` | `level`, `message` |
| `run.end` | `outcome` (`completed`, `aborted`), décompte des verdicts, réponses invalides, `IDENTIFY` consommés, quotas consommés, restes non nettoyés |

`plan_hash` est l'empreinte du plan rendu. `plan UR-NNN` l'affiche aussi : l'analyse vérifie
ainsi que le journal vient bien de la version du scénario qu'elle lit.

En-têtes : une **liste d'inclusion**. Requête : `Content-Type`, `X-Audit-Log-Reason`,
`X-Discord-Locale`, `Accept-Language`. Réponse : `Content-Type`, `Allow`, `Retry-After`, tous les
`X-RateLimit-*`. `Authorization` n'est jamais écrit ; `auth` dit seulement `bot`, `second-bot`
ou `none`. Un corps de plus de 256 Kio est tronqué et marqué ; le contenu d'un fichier
multipart et d'une image en base64 est remplacé par son type et sa taille.

**Masquage**, en trois couches :

1. **Registre.** Toute valeur secrète est inscrite dès qu'elle est connue, **avant** l'écriture
   de l'entrée qui la contient : jetons des bots au démarrage ; jeton d'une interaction à la
   lecture de `INTERACTION_CREATE` (`d.token`) ; jetons de webhook (`token` et `url` d'un objet
   webhook) ; segments de route `{interaction_token}` et `{webhook_token}`. Chacune reçoit un
   alias stable dans l'exécution, `<redacted:interaction-token#2>` : on peut suivre un jeton
   d'une entrée à l'autre sans le connaître.
2. **Balayage.** Toute ligne sérialisée (JSONL, résumé, console) passe par le remplacement
   littéral de toutes les valeurs inscrites, où qu'elles soient. `IDENTIFY` et `RESUME` sont
   couverts ainsi, sans règle par opcode.
3. **Fusible.** Après balayage, la ligne est testée contre la forme d'un jeton de bot. S'il en
   reste un, la ligne est remplacée par une entrée `redaction.failure` et l'exécution s'arrête.

`session_id` et `resume_gateway_url` ne sont pas masqués : sans jeton, ils ne donnent aucun
accès, et UR-039 en a besoin pour relier ses étapes.

**Données de tiers.** Une frame dont la guilde n'est pas dans la liste blanche est journalisée
sans `d` (`"dropped": "foreign-guild"`), de même qu'un message privé d'un compte qui n'est ni
l'opérateur ni le second utilisateur.

**Résumé Markdown.** Produit par l'outil à partir du JSONL (`report` le régénère hors ligne).
Il contient l'en-tête (scénario, version et commit de l'outil, date, `plan_hash`, coûts), un
tableau *étape / attendu / observé / verdict*, le détail de chaque écart, les raisons des
étapes non concluantes, le nettoyage et les quotas consommés. **Les IDs connus y sont remplacés
par leur alias** (`$G1`, `$CH1`, `{message}`) et seules les valeurs comparées y figurent : le
résumé peut être collé dans une conversation ou cité dans une « Réponse ».

**Lecture par l'agent.** L'utilisateur lance l'outil depuis le checkout principal ; les
journaux y restent, et un worktree ne les voit pas. `/probe/analyze` reçoit donc le chemin
absolu du journal. L'agent lit le résumé, puis interroge le JSONL étape par étape avec `jq` et
`rg` (déjà permis), et vérifie `plan_hash`. L'analyse n'écrit rien dans le dépôt : elle n'a pas
besoin de worktree. Dans son rapport, l'agent n'écrit que des alias, jamais un ID brut.

### 6. Secrets et configuration

Deux sources, la seconde l'emportant : **`dotnet user-secrets`** (un `UserSecretsId` fixe dans
le `.csproj` ; le fichier vit hors du dépôt) et des **variables d'environnement** préfixées
`ENX_PROBE_` (`ENX_PROBE_Guilds__G1`). Pas de fichier de configuration dans le dépôt, pas
d'argument de ligne de commande pour un secret (historique du shell, liste des processus).

| Clé | Requis | Sens |
| --- | --- | --- |
| `Token` | oui | jeton du bot de test |
| `ApplicationId` | oui | ID de l'application (`$APP`) |
| `Guilds:G1`, `Channels:CH1` | oui | guilde où le bot est membre, et un salon texte de celle-ci |
| `Guilds:G2`, `Channels:CH2` | selon scénario | guilde dont le bot n'est pas membre, et un de ses salons |
| `Guilds:<alias>` | non | autre guilde de test (par exemple une guilde du shard 1 pour UR-044) |
| `Users:Operator` | scénarios à geste | compte de l'humain qui fait les gestes |
| `Users:Second` | selon scénario | second compte de l'utilisateur (cible des bans et expulsions) |
| `Users:<alias>` | non | autre compte de test, quand une procédure demande plusieurs membres (UR-027) |
| `Users:OtherBot` | selon scénario | ID d'un autre bot (UR-003) |
| `SecondBot:Token`, `SecondBot:ApplicationId` | non | second bot administrateur (UR-027 § 4) |
| `UserAgentUrl` | non | URL du `User-Agent` |

Les alias sont ceux des « Prérequis communs » de `docs/user-review.md`. Toutes les entrées
`Guilds:*` forment la liste blanche (§ 7).

- **`configure`** demande chaque clé sur la console, sans écho pour les jetons, et écrit le
  fichier user-secrets. Le jeton ne passe ainsi ni par l'historique du shell ni par un fichier
  du dépôt. `dotnet user-secrets set` reste possible.
- **`doctor`** vérifie sans rien modifier : le jeton est celui d'un bot (`GET /users/@me`,
  `bot: true`) et de la bonne application ; les guildes du bot sont toutes dans la liste
  blanche ; `$CH1` appartient à `$G1` ; le bot n'est pas dans `$G2` ; l'opérateur est membre de
  `$G1` ; intents privilégiés activés ; sessions restantes ; shard de chaque guilde pour deux
  shards. Il dit quels scénarios sont lançables avec la configuration présente.
- **`list`, `plan` et `report` ne construisent aucune source de configuration** : ils ne
  peuvent pas lire un secret, même par erreur. `plan` affiche `$G1`, `$CH1`.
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
   capturés dans une réponse à une requête déjà autorisée. Une requête qui échoue à ce contrôle
   n'est pas envoyée ; l'étape est `inconclusive` et l'écart signale un défaut du scénario.
4. **Ressources temporaires et nettoyage.** Tout ce que l'outil crée s'appelle `probe-…` et
   entre dans un registre au moment de sa création. Le registre est déroulé à l'envers dans un
   `finally`, aussi après `q`, Ctrl+C ou un arrêt par une garde. L'outil ne supprime que ce
   qu'il a créé dans l'exécution. Un nettoyage raté est écrit dans le journal et le résumé,
   avec le geste manuel à faire. `sweep` rattrape un arrêt brutal : il liste les salons, rôles
   et commandes `probe-*` des guildes autorisées et les supprime après confirmation.
5. **`plan`.** Hors ligne et sans secrets : étapes, requêtes (méthode, route avec alias,
   corps), attentes, coûts, nettoyage prévu. L'agent s'en sert pour relire son scénario, le
   `reviewer` pour le contrôler.
6. **Exécution réelle réservée à un humain.** `run`, `sweep`, `doctor` et `configure` refusent
   de démarrer (code 2) si l'entrée standard est redirigée, ou si `OPENCODE_SESSION_ID` est
   défini (le shell des agents OpenCode le définit ; vérifié le 2026-12-03). Les permissions
   de l'agent interdisent déjà ces commandes (§ 9) ; ce refus dans l'outil tient encore si
   une règle de permission est mal écrite.
7. **Confirmation.** `run` affiche le bot, le nom des guildes visées et les coûts, puis attend
   un accord. Pour un scénario destructeur, à quota, à effet d'application ou à attente de
   plus de 2 min, l'accord consiste à **taper l'ID du scénario**. Aucune option ne saute cette
   étape.
8. **Débit.** Séquentiel, 429 respectés, budget de réponses invalides (§ 2), budget de
   sessions (§ 3). L'outil ne tient pas de compteur entre deux exécutions : le coût annoncé et
   la confirmation suffisent.
9. **Comptes réels.** Un ban ou une expulsion ne vise qu'un compte configuré sous `Users:*`,
   jamais l'opérateur, et le nettoyage lève le ban ; le retour du compte dans la guilde est un
   geste annoncé. L'outil n'écrit en message privé qu'aux comptes configurés.
10. **Relecture avant exécution.** Un scénario n'arrive sur `main` qu'après un `APPROVE` du
    `reviewer`, qui contrôle la sortie de `plan`. L'utilisateur lance l'outil depuis `main` ; le
    journal porte le commit.

### 8. Exécution différentielle contre le fake

L'idée : rejouer le même plan contre `FakeDiscord` et comparer trois colonnes, *attendu*,
*réel*, *fake*. Aujourd'hui, le lien entre l'attendu d'un scénario et ce que fait le fake est
une transcription : rien ne le vérifie.

**Faisabilité par l'API publique seule**, composant par composant :

| Composant | Faisable ? | Comment, et ce qui manque |
| --- | --- | --- |
| Requête REST brute | oui | `discord.CreateRestClient()` puis `RestClient.SendRequestAsync(HttpMethod, HttpContent, FormattableString, …)`, public (`Rest/RestClient.cs:129`) : corps arbitraire |
| Réponse brute | oui, sans en-têtes | `discord.Recorded.Requests` rend le statut et le corps JSON de chaque tentative, erreurs comprises |
| IDs | oui | les `Ref` du plan se résolvent contre le seed au lieu de la configuration |
| État de départ | en partie | `$G1`, `$CH1`, `$G2` sans le bot, opérateur : `discord.Seed`. Le reste d'une vraie guilde (autres salons, rôles, réglages) n'est pas reproduit |
| Attentes réelles | oui | une étape `Wait` avance le `TimeProvider` du fake |
| Gestes humains | au cas par cas | `discord.Interactions.SlashCommand(…)`, `guild.RemoveMember(…)` : une traduction par type de geste |
| Dispatchs | non, pas encore | `CreateGatewayClient` remplace le transport, donc pas de décorateur ; le journal des frames est interne jusqu'à M3-10 |

**Coût** : un transport REST vers le fake, un traducteur des prérequis vers le seed, un
normalisateur (horodatages, en-têtes de quota), une traduction par geste, et une dépendance de
l'outil vers `Enx.NetCord.Testing`. C'est un jalon à lui seul, et sa partie Gateway dépend de
M3-10.

**Décision : plus tard, et d'abord pour le REST seul** (tâche MP-06).

- Pas maintenant : 31 points attendent une réponse que seul le vrai Discord donne. Le socle et
  les premiers journaux passent avant, et ils diront quelles normalisations comptent vraiment.
- Pas jamais : la troisième colonne détecterait un scénario dont l'attendu ne décrit plus le
  fake, et transformerait une réponse en diff du fake.
- Ce qui est acquis dès maintenant, sans surcoût : les trois propriétés qui rendent le rejeu
  possible. Le plan est déclaratif, les IDs sont symboliques, et le transport REST est derrière
  une interface. MP-06 commencera par un amendement 15A, qui tranchera la traduction du seed
  et la dépendance vers le cœur.

D'ici là, l'outil ne référence pas `Enx.NetCord.Testing`, et aucun `InternalsVisibleTo` ne lui
sera accordé : le jour venu, il passera par l'API publique comme un test d'utilisateur.

### 9. Agent `discord-prober`

**Rôle.**

- **Écrire** : transcrire la procédure et le résultat attendu d'un point UR en scénario ;
  faire évoluer le socle de l'outil et ses tests ; tenir la skill `discord-probe`.
- **Analyser** : lire un journal et rendre, pour chaque point, la **« Réponse » proposée**
  (date, commit de l'outil, étape par étape : observé et verdict, en alias), les **écarts** (ce
  que le fake doit changer, en reprenant le « Si différent » du point), les **lignes de parité**
  dont la note « à confirmer (UR-NNN) » peut tomber ou doit changer, les **tâches à créer**, et
  les étapes non concluantes à relancer (`--steps`).

Il ne modifie ni `docs/user-review.md`, ni `docs/roadmap.md`, ni `docs/parity/**`, ni `src/**` :
l'orchestrateur reporte la réponse, crée les tâches et fait corriger le fake par les
implementers.

**Interdits.** Lancer `run`, `sweep`, `doctor` ou `configure` ; lire les secrets ; demander
un jeton ; écrire un ID brut dans un rapport.

**Permissions** (à poser en MP-00 ; syntaxe des fichiers d'agent) :

```yaml
permissions:
  - { action: edit,  resource: "*", effect: deny }
  - { action: edit,  resource: "tools/Enx.NetCord.Testing.Probe/*", effect: allow }
  - { action: edit,  resource: "tests/Enx.NetCord.Testing.Probe.Tests/*", effect: allow }
  - { action: edit,  resource: ".opencode/skills/discord-probe/*", effect: allow }
  - { action: read,  resource: "~/.microsoft/usersecrets/*", effect: deny }
  - { action: shell, resource: "*", effect: deny }
  - { action: shell, resource: "dotnet build *", effect: allow }
  - { action: shell, resource: "dotnet test *", effect: allow }
  - { action: shell, resource: "dotnet format *", effect: allow }
  - { action: shell, resource: "dotnet run --project tools/Enx.NetCord.Testing.Probe -- list*", effect: allow }
  - { action: shell, resource: "dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan *", effect: allow }
  - { action: shell, resource: "dotnet run --project tools/Enx.NetCord.Testing.Probe -- report *", effect: allow }
  # plus git en lecture, git add/commit, pwd, ls, rg, jq, head, tail, wc (comme les implementers)
```

Deux précisions pour MP-00 :

- `opencode.jsonc` permet `dotnet run *` à **tous** les agents. Il faut une règle globale qui
  refuse `dotnet run --project tools/Enx.NetCord.Testing.Probe*` hors `list`, `plan` et
  `report`. L'ordre d'évaluation des règles d'OpenCode n'a pas été vérifié ici : MP-00 le
  contrôle par un essai. Tout autre moyen de lancer le binaire tombe déjà sous `ask`, donc
  devant l'utilisateur.
- `dotnet test` reste permis : les tests de l'outil n'ouvrent aucune connexion.

**Commandes** : `/probe/write <UR-NNN…>` (worktree, scénario, sortie de `plan` dans le rapport,
puis `reviewer`) et `/probe/analyze <UR-NNN> <journal>` (lecture seule, sans worktree).
Suggestion de modèles, que l'orchestrateur tranche dans `docs/models.md` : l'écriture est une
transcription guidée par une recette ; l'analyse décide de ce que le fake doit devenir et
mérite un modèle plus fort.

**Skill `discord-probe`** : recette d'un scénario (numérotation, `Ref`, ressources
temporaires, attentes et alternatives, coûts, `NotAutomated`), règles de sûreté de cette ADR
(§ 5 à § 7), recette d'analyse et format du rapport.

**Relecture.** Pour un scénario, le `reviewer` contrôle en plus : fidélité à la procédure et
au résultat attendu du point ; aucune cible hors `Ref` ; coûts déclarés ; rien de créé sans
nettoyage ; aucune dépendance nouvelle ; sortie de `plan` jointe au rapport.

**Parcours complet d'un point.**

1. `/probe/write UR-004` : scénario, tests, `plan`, relecture, fusion sur `main`.
2. L'utilisateur, une fois : `configure`, puis `doctor`.
3. L'utilisateur : `plan UR-004` s'il veut relire, puis `run UR-004`.
4. `/probe/analyze UR-004 <journal>` : réponse proposée, écarts, tâches.
5. L'orchestrateur remplit « Réponse », passe le point en « Traité », crée les tâches ; le
   test du fake est aligné sur l'observé et cite UR-004.

### 10. Cohérence avec `AGENTS.md` et la vision

- **Partage de `tools/`.** `rest-implementer` garde les scripts de génération : sa permission
  `tools/*` devient `tools/*.py`. `discord-prober` a `tools/Enx.NetCord.Testing.Probe/*`. La
  règle « pas deux implementers sur les mêmes fichiers » est tenue par les chemins.
- **`AGENTS.md`** (MP-00, par l'orchestrateur) : ligne `discord-prober` dans le tableau des
  agents ; `tools/Enx.NetCord.Testing.Probe/` et ses tests dans l'arborescence ; « rien
  d'autre sans ADR » étendu à `tools/` ; l'exécution de la sonde ajoutée aux actions externes
  qu'un agent ne fait pas ; commandes et skill.
- **`docs/user-review.md`** : l'en-tête dit qu'un `test-manuel` se déroule avec l'outil. Une
  procédure nouvelle doit rester transcriptible : étapes numérotées, IDs par alias, résultat
  attendu étape par étape.
- **`docs/parity/README.md`** : la règle d'or « la référence est Discord (spec + docs) » gagne
  une troisième source. Une observation de la sonde, datée, tranche un point que spec et docs
  laissent ouvert, et prime sur un tiers (fauxcord, souvenirs). La preuve citée est la
  « Réponse » du point : les journaux ne sont pas commités.
- **Vision.** Rien ne change dans le package : il reste sans réseau et déterministe. L'outil
  est le seul endroit du dépôt qui parle à Discord, et il n'est ni référencé ni publié.

## Modèle interne proposé

L'outil n'a pas d'API publique : tout est `internal`. Ces signatures fixent le vocabulaire des
scénarios ; `discord-prober` peut les ajuster tant que les sept propriétés de la décision
tiennent.

```csharp
namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>One user-review point as a declarative plan.</summary>
internal interface IProbeScenario
{
    /// <summary>The user-review identifier, for example <c>UR-004</c>.</summary>
    string Id { get; }

    /// <summary>A short title shown by <c>list</c>.</summary>
    string Title { get; }

    /// <summary>Declares fixtures, costs and steps. Never reads the configuration or the network.</summary>
    void Describe(ScenarioBuilder scenario);
}

/// <summary>A symbolic snowflake: configured, created by the run, captured, or the unknown sentinel.</summary>
internal sealed class Ref;

/// <summary>A symbolic secret (interaction or webhook token): usable in a route, masked everywhere else.</summary>
internal sealed class SecretRef;

/// <summary>A route whose holes only accept <see cref="Ref"/> and <see cref="SecretRef"/>.</summary>
[InterpolatedStringHandler]
internal sealed class ProbeRoute
{
    public ProbeRoute(int literalLength, int formattedCount);
    public void AppendLiteral(string value);
    public void AppendFormatted(Ref value);
    public void AppendFormatted(SecretRef value);
}

/// <summary>A JSON body with the same rule: literals and symbolic references only.</summary>
[InterpolatedStringHandler]
internal sealed class ProbeJson { /* same shape as ProbeRoute */ }

/// <summary>A console instruction; a reference is shown by its name (<c>#probe-ur005</c>), never by its ID.</summary>
[InterpolatedStringHandler]
internal sealed class ProbeText { /* same shape as ProbeRoute */ }

internal sealed class ScenarioBuilder
{
    /// <summary>A configured guild, by its alias (<c>G1</c>).</summary>
    public Ref Guild(string alias);
    /// <summary>A configured channel, by its alias (<c>CH1</c>).</summary>
    public Ref Channel(string alias);
    /// <summary>A configured user (<c>Operator</c>, <c>Second</c>, <c>OtherBot</c>).</summary>
    public Ref User(string alias);
    /// <summary>A configured guild the bot is in and that maps to the given shard; the scenario is inconclusive when none fits.</summary>
    public Ref GuildOnShard(int shard, int of);
    /// <summary>The application (<c>$APP</c>).</summary>
    public Ref Application { get; }
    /// <summary>The bot user; <c>doctor</c> reads its ID, which older applications do not share with the application.</summary>
    public Ref Bot { get; }
    /// <summary>The snowflake <c>1</c>: a resource that does not exist.</summary>
    public Ref Unknown { get; }

    /// <summary>Creates a text channel named <c>probe-…</c> before step 1 and registers its deletion.</summary>
    public Ref TempTextChannel(Ref guild, string purpose);
    /// <summary>Creates a message in a temporary channel and registers its deletion.</summary>
    public Ref TempMessage(Ref channel, string content);
    /// <summary>Registers a guild command named <c>probe…</c> and its deletion.</summary>
    public Ref TempGuildCommand(Ref guild, string name);

    /// <summary>Connects a NetCord client through the capturing provider when the run starts.</summary>
    public GatewayHandle Gateway(GatewayIntents intents, int shards = 1);
    /// <summary>Declares a raw WebSocket connection, opened by the step that first uses it.</summary>
    public RawGatewayHandle RawGateway(string label);

    /// <summary>Declares what the tool cannot derive from the plan: quotas and destructive effects.</summary>
    public void Costs(params Cost[] costs);
    /// <summary>Records how the scenario departs from the procedure of the point.</summary>
    public void Deviation(string note);

    /// <summary>Adds a step numbered like the procedure (<c>"3"</c>, <c>"1.a"</c>).</summary>
    public StepBuilder Step(string number, string title);
}

internal sealed class StepBuilder
{
    // Trigger: at most one per step.
    public StepBuilder Rest(HttpMethod method, ProbeRoute route, ProbeAuth auth = ProbeAuth.Bot);
    public StepBuilder Human(ProbeText instruction, HumanCompletion until, TimeSpan? timeout = null);
    public StepBuilder Wait(TimeSpan duration, string reason);
    public StepBuilder Raw(RawGatewayHandle connection, Action<RawExchangeBuilder> exchange);
    public StepBuilder NetCord(string description, Func<NetCordProbeContext, Task> call);
    public StepBuilder NotAutomated(string reason);

    // Request details.
    public StepBuilder Json(ProbeJson body);
    public StepBuilder Query(string name, string value);
    public StepBuilder Header(string name, string value);

    // What to keep and what to expect.
    public StepBuilder Capture(string path, out Ref value);
    public StepBuilder Observe(string name, string path);
    public StepBuilder Expect(RestExpectation expectation);
    public StepBuilder ExpectDispatches(GatewayHandle gateway, Action<DispatchWindowBuilder> window);
}

internal enum ProbeAuth { Bot, SecondBot, None }

/// <summary>The expected REST result, as data.</summary>
internal sealed record RestExpectation
{
    public RestExpectation Code(int code);
    public RestExpectation FieldError(string path, string code, string? message = null);
    public RestExpectation Body(string path, JsonExpectation value);
    /// <summary>Names another result the point already anticipates; matching it is still a mismatch.</summary>
    public RestExpectation Or(string label, RestExpectation alternative);
}

internal static class Expect
{
    public static RestExpectation Status(int status);
}

internal abstract record Cost
{
    public static Cost Quota(string name, int amount, string limit);
    public static Cost Destructive(string effect);
}

internal enum Verdict { Match, Mismatch, Inconclusive, Observed }
```

Les types auxiliaires des exemples (`GatewayHandle`, `RawGatewayHandle`, `HumanCompletion` et
sa fabrique `Interaction`, `DispatchWindowBuilder` et `Dispatch`, `RawExchangeBuilder` et
`Frames`, `JsonExpectation` et `Json`, `NetCordProbeContext`) suivent le même principe : des
données décrites à la construction du plan, exécutées ensuite.

### Exemples

REST pur, UR-004 (extrait). Les étapes portent les numéros de la procédure :

```csharp
internal sealed class Ur004PatchChannel : IProbeScenario
{
    public string Id => "UR-004";
    public string Title => "PATCH /channels/{channel_id}: messages and order of errors";

    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var ch2 = scenario.Channel("CH2");
        var channel = scenario.TempTextChannel(g1, "ur004");

        scenario.Step("1.a", "rate_limit_per_user below the minimum")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN",
                    "int value should be greater than or equal to 0."));

        scenario.Step("2.b", "unknown parent")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"parent_id": {{scenario.Unknown}}}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("parent_id", "CHANNEL_PARENT_INVALID"));

        scenario.Step("3.b", "structural error on a channel of a guild without the bot")
            .Rest(HttpMethod.Patch, $"/channels/{ch2}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(400).Code(50035)
                .Or("access checked first", Expect.Status(403).Code(50001)));
    }
}
```

REST et dispatchs, UR-017 § 2 :

```csharp
var bot = scenario.Gateway(GatewayIntents.Guilds | GatewayIntents.GuildMessages);
var message = scenario.TempMessage(channel, "to pin");

scenario.Step("2.a", "pin: order of the dispatches")
    .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{message}")
    .Expect(Expect.Status(204))
    .ExpectDispatches(bot, window => window
        .Scope(channel)
        .InOrder(
            Dispatch.Named("MESSAGE_UPDATE").Where("pinned", Json.Is(true)),
            Dispatch.Named("CHANNEL_PINS_UPDATE"),
            Dispatch.Named("MESSAGE_CREATE").Where("type", Json.Is(6))
                .Where("author.id", Json.Is(scenario.Bot))));
```

Geste humain, UR-005 (deux réponses de suite, puis réponse après 3 s) :

```csharp
var probe = scenario.TempGuildCommand(g1, "probe");

scenario.Step("1", "ask for /probe")
    .Human($"In #{channel}, run the slash command /probe.",
        Interaction.Command(probe).From(scenario.User("Operator")).In(channel)
            .Capture(out var first));

scenario.Step("1.a", "first callback")
    .Rest(HttpMethod.Post, $"/interactions/{first.Id}/{first.Token}/callback", ProbeAuth.None)
    .Json($$"""{"type": 4, "data": {"content": "a"}}""")
    .Expect(Expect.Status(204));

scenario.Step("1.b", "second callback")
    .Rest(HttpMethod.Post, $"/interactions/{first.Id}/{first.Token}/callback", ProbeAuth.None)
    .Json($$"""{"type": 4, "data": {"content": "b"}}""")
    .Expect(Expect.Status(400).Code(40060));

scenario.Step("2", "ask for /probe again")
    .Human($"In #{channel}, run /probe once more.",
        Interaction.Command(probe).From(scenario.User("Operator")).In(channel)
            .Capture(out var late));

scenario.Step("2.a", "let the 3 s deadline pass").Wait(TimeSpan.FromSeconds(3.5), "3 s deadline");

scenario.Step("2.b", "callback after the deadline")
    .Rest(HttpMethod.Post, $"/interactions/{late.Id}/{late.Token}/callback", ProbeAuth.None)
    .Json($$"""{"type": 4, "data": {"content": "late"}}""")
    .Expect(Expect.Status(404).Code(10062));
```

Protocole brut, UR-039 § 2 et § 6 :

```csharp
var a = scenario.RawGateway("A");

scenario.Step("2", "IDENTIFY without intents")
    .Raw(a, exchange => exchange
        .Open().ExpectOp(10)
        .Send(Frames.Identify(intents: null))
        .ExpectClose(4013));

var b = scenario.RawGateway("B");

scenario.Step("6.a", "heartbeat before IDENTIFY")
    .Raw(b, exchange => exchange.Open().ExpectOp(10).Send(Frames.Heartbeat(null)).ExpectOp(11));

scenario.Step("6.b", "presence update before IDENTIFY")
    .Raw(b, exchange => exchange.Send(Frames.Op(3, """{"since":null,"activities":[],"status":"online","afk":false}"""))
        .ExpectClose(4003));
```

Deux shards, UR-044 (une des trois passes) :

```csharp
var guild = scenario.GuildOnShard(shard: 1, of: 2);
var channel = scenario.TempTextChannel(guild, "ur044");
var probe = scenario.TempGuildCommand(guild, "probe");
var bot = scenario.Gateway(GatewayIntents.DirectMessages, shards: 2);

scenario.Step("1.a", "ask for /probe in a guild of shard 1")
    .Human($"In #{channel}, run the slash command /probe.",
        Interaction.Command(probe).From(scenario.User("Operator")).In(channel)
            .Capture(out var interaction));

scenario.Step("1.b", "ephemeral response: dispatch on shard 0, without guild_id")
    .Rest(HttpMethod.Post, $"/interactions/{interaction.Id}/{interaction.Token}/callback", ProbeAuth.None)
    .Json($$"""{"type": 4, "data": {"content": "x", "flags": 64}}""")
    .Expect(Expect.Status(204))
    .ExpectDispatches(bot, window => window
        .InOrder(Dispatch.Named("MESSAGE_CREATE").OnShard(0)
            .Where("guild_id", Json.Absent).Where("member", Json.Absent)));
```

Ce que l'agent et le relecteur voient avec `plan UR-004`, sans réseau ni secret :

```text
UR-004  PATCH /channels/{channel_id}: messages and order of errors      plan 9f2c41d7
requires  Guilds:G1  Channels:CH2
costs     none (11 requests, about 6 s)
setup     POST /guilds/$G1/channels  {"name":"probe-ur004-<run>","type":0}  -> {channel}
1.a  PATCH /channels/{channel}  {"rate_limit_per_user": -1}
     expect 400, code 50035, errors.rate_limit_per_user: NUMBER_TYPE_MIN
            "int value should be greater than or equal to 0."
3.b  PATCH /channels/$CH2  {"rate_limit_per_user": -1}
     expect 400, code 50035
     or     "access checked first": 403, code 50001
cleanup   DELETE /channels/{channel}
```

Et deux entrées du journal produit par `run` :

```json
{"seq":14,"at":"2026-12-03T10:15:02.412Z","kind":"rest","step":"1.a","attempt":1,"via":"raw","auth":"bot","method":"PATCH","route":"/channels/{channel}","path":"/channels/1445001122334455667","request_body":{"rate_limit_per_user":-1},"status":400,"response_headers":{"x-ratelimit-remaining":"4","x-ratelimit-reset-after":"1.000"},"response_body":{"message":"Invalid Form Body","code":50035,"errors":{"rate_limit_per_user":{"_errors":[{"code":"NUMBER_TYPE_MIN","message":"int value should be greater than or equal to 0."}]}}},"elapsed_ms":183}
{"seq":15,"at":"2026-12-03T10:15:02.413Z","kind":"expectation","step":"1.a","subject":"rest","expected":{"status":400,"code":50035,"errors":{"rate_limit_per_user":{"code":"NUMBER_TYPE_MIN","message":"int value should be greater than or equal to 0."}}},"observed":{"status":400,"code":50035,"errors":{"rate_limit_per_user":{"code":"NUMBER_TYPE_MIN","message":"int value should be greater than or equal to 0."}}},"verdict":"match","evidence":[14]}
```

## Conséquences

**Positives.**

- Un point `test-manuel` se tranche par une commande et quelques gestes, avec une preuve
  rejouable et datée.
- L'attendu devient une donnée relue, au lieu d'une phrase à interpréter au moment du test.
- Les garde-fous sont dans l'outil et dans les permissions : ni l'un ni l'autre ne repose sur
  la seule discipline d'un agent.
- Le plan déclaratif et les IDs symboliques laissent ouverte la comparaison avec le fake (§ 8).

**Négatives.**

- Un projet de plus à compiler et à tenir à jour quand NetCord change ses seams Gateway.
- L'outil dépend du comportement réel de Discord, qui bouge : une réponse est vraie à sa date.
- Certaines étapes resteront non automatisées (OAuth2 d'utilisateur), et les scénarios à geste
  demandent du temps à l'utilisateur.
- L'analyse fait lire à l'agent, donc au fournisseur du modèle, les IDs des comptes et des
  guildes de test. Le résumé aliasé permet de s'en passer quand il suffit.

**Parité.** Aucune ligne ne change par cette ADR. Chaque point tranché lèvera une note « à
confirmer (UR-NNN) » ou créera une tâche de correction. UR-022 et ses lignes restent 🟡.

**Hypothèse à confirmer contre le vrai Discord** : `compress=uncompressed` accepté dans l'URL
de la Gateway (§ 3), au premier lancement de MP-03.

### Tâches à créer

| ID | Contenu | Agent | Dépend de |
| --- | --- | --- | --- |
| MP-00 (précisée) | Agent, skill, commandes ; squelette du projet et de ses tests ; `.slnx` ; versions dans `Directory.Packages.props` ; `.gitignore` (`probe-logs/`) ; permissions (dont la règle globale sur `dotnet run` de l'outil, et `tools/*.py` pour `rest-implementer`) ; `AGENTS.md`, `docs/models.md`, en-tête de `docs/user-review.md` ; checklist du `reviewer` | orchestrator | MP-ADR-15 |
| MP-00B | `docs/parity/README.md` : l'observation de la sonde comme troisième source | parity-auditor | MP-ADR-15 |
| MP-01A (remplace le début de MP-01) | Socle : commandes, configuration, transport REST et handler, journal et masquage, garde des cibles, nettoyage, `plan`/`run`/`report`/`doctor`/`configure`/`sweep`, tests hors ligne ; scénario pilote UR-004 | discord-prober | MP-00 |
| — | **Lancement pilote par l'utilisateur** : `configure`, `doctor`, `run UR-004` ; il valide le socle avant d'écrire d'autres scénarios | utilisateur | MP-01A |
| MP-01B (reste de MP-01) | UR-011, UR-014 | discord-prober | pilote |
| MP-03 | Capture Gateway, voie brute, fenêtres de dispatchs ; UR-002, UR-008, UR-017, UR-039. À faire **avant** MP-02 : plusieurs points du lot REST observent aussi des dispatchs | discord-prober | pilote |
| MP-02 | Lot REST, inchangé. Les étapes à dispatch ou à geste y sont déclarées dès l'écriture, et complétées par MP-04B si MP-03 ou MP-04 manquent encore | discord-prober | MP-01B, MP-03 de préférence |
| MP-04 | Scénarios interactifs, inchangé | discord-prober | MP-03 |
| MP-04B | Compléter les étapes humaines et Gateway des scénarios de MP-02 (UR-001 § 7, UR-019, UR-024, UR-025 § 7, UR-027) | discord-prober | MP-02, MP-04 |
| MP-05 | Inchangé : UR-022 et les étapes OAuth2 isolées | architect | MP-04 |
| MP-06 | Différentiel REST contre le fake : amendement 15A, puis implémentation ; extension Gateway après M3-10 | architect, puis discord-prober | MP-02 |

## Points utilisateur

À reporter par l'orchestrateur dans `docs/user-review.md`.

- **Outil dans la solution, trois paquets `Microsoft.Extensions.Configuration*`** (`décision`) :
  compilé par la CI, jamais exécuté par elle ; `tools/` soumis à la règle des dépendances.
- **Bot dédié obligatoire** (`décision`) : l'outil refuse de tourner si le bot est membre d'une
  guilde hors liste blanche. Plus strict qu'une simple liste de cibles ; à assouplir si le bot
  de test sert aussi ailleurs.
- **Exécution réelle impossible depuis un agent** (`décision`) : terminal interactif exigé et
  refus quand `OPENCODE_SESSION_ID` est défini. L'utilisateur ne peut donc pas lancer `run`
  depuis le shell d'une session OpenCode.
- **Journaux avec IDs réels, hors git ; résumé aliasé** (`décision`) : l'analyse du JSONL
  expose ces IDs au fournisseur du modèle. Alternative : ne donner que le résumé à l'agent.
- **Jetons de bot uniquement** (`décision`) : UR-022, UR-027 § 7 et le cas réussi d'UR-019 § 5
  restent sans réponse automatisée.
- **Différentiel contre le fake reporté** (`décision`) : MP-06, REST d'abord.
- **Consignes de la console en anglais** (`décision`) : règle de langue d'`AGENTS.md` ; à
  inverser si l'utilisateur préfère des consignes en français.
- **Prérequis à préparer** (`info`) : une application de test dédiée, `$G1` et `$G2`, un second
  compte pour les bans et expulsions, éventuellement un second bot et une guilde tombant sur le
  shard 1 ; le lancement pilote d'UR-004 après MP-01A.
- **`compress=uncompressed` accepté par la Gateway** (`test-manuel`, vérifié par le premier
  lancement de MP-03) : sinon, repli par décorateur de compression (§ 3).
