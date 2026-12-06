# 0015 — Outil de sonde contre le vrai Discord

- **Statut** : Acceptée
- **Date** : 2026-12-03
- **Auteur** : agent `architect` (demande de l'utilisateur du 2026-12-03)
- **Tâches liées** : MP-ADR-15, MP-ADR-15A, MP-ADR-15B, MP-00 à MP-05 ; créées : MP-01A, MP-01B,
  MP-00B, MP-04B, MP-06 ; ajoutées par MP-ADR-15A : MP-00C, OPS-01 ; amendement 15C :
  MP-ADR-15C, MP-ADR-15D, MP-03 et MP-03C (livrées), MP-03D, MP-04, MP-RUN-03
- **Amendements** :
  - [15C — Capture Gateway telle que MP-03 l'a livrée](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée)
    (**Accepté**, 2026-12-06 ; mis à jour le même jour par MP-ADR-15D, après MP-03C)
- **Revue** : acceptée par l'utilisateur le 2026-12-06 (MP-ADR-15B) : UR-055 à UR-059 et UR-061
  validés en session, sans changement de fond
- **Précisions** : MP-ADR-15A (2026-12-03), après les relectures de MP-00 et de MP-00B : § 1
  (ligne de commande stricte), § 5 (forme du fusible), § 7 et § 9 (permissions posées), § 10
  (partage de `tests/`, valeur d'une observation). Retouches en place, chacune signalée par une
  note ; aucune décision de fond ne change. Ce n'est pas l'« amendement 15A » du § 8, qui reste
  à écrire pour MP-06.
- **Points utilisateur** (`docs/user-review.md`) : UR-055 (l'ADR ; consignes de la console en
  anglais), UR-056 (jeton jamais stocké, exécution réelle hors d'OpenCode), UR-057 (bot dédié),
  UR-058 (journaux avec IDs réels), UR-059 (jetons de bot seulement) et UR-061 (l'observé
  l'emporte sur les docs qu'il contredit), validés le 2026-12-06 ; UR-060
  (`compress=uncompressed`, test manuel) reste ouvert ; voir
  [Points utilisateur](#points-utilisateur). Amendement 15C : UR-068 (ses décisions, ouvert) et
  UR-069 (payload écarté comparé par la voie brute, traité le 2026-12-06 par MP-03C)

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
  C'était l'état à la rédaction : depuis MP-00, `dotnet run *` n'est plus permis en général
  (§ 9), et `tools/**` est partagé (§ 10).
- `docs/vision.md` : « zéro réseau » décrit la bibliothèque et ses tests. L'outil n'est ni
  publié ni référencé par `src/` ; il sert l'objectif 6 (« parité mesurée ») en ajoutant une
  troisième source à la spec et aux docs : le comportement observé.
- Discord (lu à la tête de la référence `discord-api-docs`, `0a2391b`, en avance sur le SHA
  épinglé) : 50 requêtes par seconde et par bot (`topics/rate-limits.mdx:122`) ; blocage de l'IP
  au-delà de 10 000 réponses 401, 403 ou 429 en 10 minutes (`:132`) ; 200 créations de commandes
  par jour et par portée (`interactions/application-commands.mdx:208`) ; 1 000 `IDENTIFY` par
  24 h, tous shards confondus et hors `RESUME`, au-delà desquels les sessions sont fermées et
  **le jeton du bot est réinitialisé** (`events/gateway.mdx:190`) ; `max_concurrency` `IDENTIFY`
  par tranche de 5 s (`:783`) ; automatiser un compte d'utilisateur est interdit (`topics/oauth2.mdx:316`) ; un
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
- `RestRequestHandler(HttpMessageHandler handler, bool disposeHandler)` est public
  (`Rest/RestRequestHandler.cs:17`) : un `RestClient` NetCord peut passer par le même
  `HttpMessageHandler` que l'outil, sans le disposer.
- `GatewayClientConfiguration.RestClientConfiguration` et son équivalent shardé configurent
  `client.Rest`, que le client shardé utilise pour `GET /gateway/bot`
  (`Gateway/ShardedGatewayClient.cs:273`).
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

**Option C.** Sept propriétés sont normatives ; les noms de types de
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
  rendu de `plan`, attentes sur les 429 avec un `TimeProvider` de test. Aucun test ne
  construit de configuration ni de transport réel (§ 7.6).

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

> **Précision (MP-ADR-15A, 2026-12-03).** Règle arrêtée à la relecture de MP-00 et réalisée
> par MP-01A, avec ses tests hors ligne. La version initiale ne disait rien des arguments en
> trop ni de la casse.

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
`RestClient` construit avec `new RestRequestHandler(probeHttpHandler, disposeHandler: false)` :
ses requêtes passent par le même handler, donc par les mêmes gardes et le même journal, et
disposer ce client ne dispose pas le handler partagé. L'exception levée, ou la valeur rendue,
est consignée comme observation.

> **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 1 (accepté,
> 2026-12-06).** Le déclencheur `NetCord` n'est pas livré (MP-04). La règle reste : mêmes gardes,
> même journal. Le moyen change : `ProbeHttpHandler` refuse une requête qui ne porte pas de
> description de sonde, donc ce constructeur seul ne suffit pas. Le `RestClient` de l'étape est
> distinct du `client.Rest` d'un client Gateway, qui refuse tout.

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
- `RestClientConfiguration.RequestHandler = new RestRequestHandler(probeHttpHandler,
  disposeHandler: false)`, pour le client simple comme pour le client shardé. Sans cela,
  `client.Rest` (dont le `GET /gateway/bot` du client shardé) sortirait par un `HttpClient` de
  NetCord, hors des gardes et du journal.

> **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 1 (accepté,
> 2026-12-06).** Remplace le dernier point : le `client.Rest` d'un client Gateway reçoit un
> handler qui **refuse toute requête**. Le client shardé reçoit `TotalShardCount` et
> `MaxConcurrency`, et n'appelle donc pas `GET /gateway/bot`.

**Cycle de vie d'un handle.** `scenario.Gateway(label, intents, shards)` **déclare** un
client ; il ne connecte rien. Deux déclencheurs d'étape le font vivre :

- `Connect(handle)` crée le client, le démarre et attend `READY` sur chaque shard (puis le
  `GUILD_CREATE` des guildes de la liste blanche quand l'intent `GUILDS` est demandé). Sans
  `READY`, l'étape est `inconclusive`, avec le close code, et les étapes qui utilisent ce
  handle le deviennent aussi.
- `Disconnect(handle)` ferme le client (close 1000) et attend la fin de ses connexions. Un
  handle encore connecté à la fin du scénario est fermé avant le nettoyage.

Un handle se connecte une fois. Trois passes d'intents (UR-044), ou une reconnexion avec
d'autres intents (UR-002), sont trois handles et trois paires `Connect`/`Disconnect`. La
construction du plan vérifie la portée, sans réseau : une étape qui observe un handle
(`ExpectDispatches`, fait attendu d'une étape `Human`) alors qu'il n'est pas connecté à cet
endroit du plan est une **erreur de plan**, visible dès `plan`.

NetCord sert ici à **tenir la session** (heartbeat, reconnexion, reprise) pendant un scénario
qui attend un humain plusieurs minutes. L'observation, ce sont les frames brutes, jamais les
events typés de NetCord. En prime : un message de NetCord de niveau `Warning` ou plus (frame
qu'il n'a pas su lire) est journalisé, ce qui signale un écart de seam.

> **À vérifier au premier lancement (MP-03)** : que Discord accepte `compress=uncompressed`
> dans l'URL. C'est une option publique de NetCord, mais rien hors ligne ne le prouve. Repli :
> garder la compression par défaut et journaliser les frames reçues par un décorateur
> d'`IGatewayCompression` (résultat de `Decompress`), les frames envoyées restant lues à la
> connexion.
>
> **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 4 (accepté,
> 2026-12-06).** L'outil fait lui-même la vérification, à la première `Connect` d'une run
> (`expectation` de sujet `gateway.compression`), et le repli est automatique, avec le flux zlib.

**Voie brute**, pour les points de protocole (UR-039). NetCord ne sait envoyer ni un
`IDENTIFY` sans `intents`, ni un `RESUME` sur une connexion déjà identifiée. Un
`RawGatewayConnection` sur `System.Net.WebSockets.ClientWebSocket` (BCL, aucune dépendance)
ouvre une URL, envoie une frame, attend une frame ou un close. Plusieurs connexions vivent
côte à côte (UR-039 § 4). Les entrées portent `transport: "raw"`.

Heartbeat de la voie brute : Discord ferme une connexion qui ne bat pas (intervalle annoncé
par `HELLO`, environ 41 s). Or une connexion A doit rester ouverte pendant que B agit, et les
`IDENTIFY` sont espacés de 5,5 s.

- **Pendant un échange** (le bloc `Raw` d'une étape), le heartbeat est **manuel** : seul le
  scénario envoie, pour que l'étape observe exactement ce qu'elle a provoqué.
- **Entre deux échanges**, il est **automatique** : l'outil envoie l'op 1 à l'intervalle de
  `HELLO` avec le dernier `s` reçu et répond à un op 1 du serveur. Ces frames sont
  journalisées avec `auto: true` et ne comptent dans aucune attente.

  > **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 3
  > (accepté, 2026-12-06).** L'outil bat à **90 %** de l'intervalle de `HELLO`.
- Un scénario peut déclarer une connexion sans heartbeat automatique
  (`RawGateway("A", heartbeat: RawHeartbeat.Manual)`), pour observer une fermeture faute de
  battement.
- Si une connexion est fermée par le serveur alors qu'aucun échange n'est en cours, l'échange
  suivant sur elle est `inconclusive`, avec le close code et le `seq` de la fermeture.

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

  > **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 5 et § 6
  > (accepté, 2026-12-06).** L'espacement de 5,5 s est **global**, pas par groupe. Un `IDENTIFY`
  > au-delà du budget est coupé avant de partir. Le § 5 dit aussi ce que le compte couvre, le
  > § 6 ce qu'est la constante.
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
| `Connect` / `Disconnect` | ouvre ou ferme un handle Gateway NetCord (§ 3) |
| `NetCord` | un appel par un client NetCord (délégué), pour tester NetCord |
| `NotAutomated` | étape de la procédure que l'outil ne fait pas, avec la raison |

Une étape `Connect` ou `Disconnect` n'existe pas dans la procédure du point : elle porte le
numéro de l'étape qu'elle prépare, suffixé (`"2.connect"`), ou celui de la passe (`"A.connect"`).

> **[Amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 2 et § 3
> (accepté, 2026-12-06).** MP-03 ajoute les **séries** au déclencheur `Rest` (`Times`, `ForEach`,
> `CaptureEach`, `CleanupEach`, `ExpectLast`). Une étape `NotAutomated` peut garder ses dispatchs
> attendus, affichés et non évalués. Une attente de la voie brute saute les dispatchs qu'elle ne
> nomme pas. `Human` et `NetCord` restent à MP-04.

**Références.** Une route est une chaîne interpolée dont les trous n'acceptent qu'un `Ref` :
`$"/channels/{channel}/messages/pins/{message}"`. Passer un ID en chaîne ne compile pas, et un
segment littéral fait de chiffres est refusé à la construction du plan. Un `Ref` vient de la
configuration (`scenario.Guild("G1")`), d'une ressource temporaire (`TempTextChannel`), d'une
capture (`Capture("id", out var message)`) ou vaut `scenario.Unknown` (l'ID `1`, pour les
« inexistant »).

- **Corps JSON.** Même règle, par `ProbeJson`. Un `Ref` y est rendu en **chaîne JSON entre
  guillemets**, comme Discord sérialise un Snowflake : `{"parent_id": {{parent}}}` devient
  `{"parent_id": "1445…"}`. L'auteur n'écrit donc jamais les guillemets autour d'un trou.
- **Jetons.** Un jeton d'interaction ou de webhook est un `SecretRef` : utilisable dans une
  route, masqué partout ailleurs. Il est **interdit dans un corps** (`ProbeJson` n'a pas de
  trou pour lui : cela ne compile pas) et dans une consigne. Le code d'un scénario n'a aucun
  accès à sa valeur.
- **Jeton altéré.** Plusieurs procédures demandent un jeton faux mais plausible (UR-005 :
  « followup avec un jeton altéré »). La seule façon d'en obtenir un est `token.Altered()`,
  qui rend un autre `SecretRef`. À l'exécution, l'outil en dérive la valeur (fin du jeton
  remplacée, différence garantie) et **l'inscrit au registre** avec son propre alias
  (`<redacted:interaction-token#2~altered>`) avant toute requête : la quasi-copie est masquée
  comme l'original (§ 5). Un « jeton d'une autre interaction » (UR-041) est simplement le
  `SecretRef` de cette autre interaction, déjà inscrit.

**Ressources temporaires.** `TempTextChannel`, `TempCategory`, `TempMessage`,
`TempGuildCommand`… créent la ressource avant l'étape 1, sous un nom préfixé `probe-`, et
enregistrent sa suppression au même moment (§ 7).

**Substitution générale, qui n'est pas un écart.** Dans une procédure, `$CH1` veut dire « un
salon texte de `$G1` où le bot écrit », et `$M` « un message de ce salon ». Un scénario les
remplace par un salon et un message temporaires de `$G1` : il ne modifie jamais `$CH1`
lui-même, sauf si l'étape dépend d'une propriété de ce salon précis, ce qu'elle déclare.
`plan` et le résumé affichent la correspondance (`$CH1 → {channel}`). `Deviation` reste
réservé à ce qui change la requête, l'ordre des étapes ou le résultat attendu. `$G2` et `$CH2`
ne se substituent pas : le bot n'en est pas membre, et il n'y envoie que des requêtes dont un
refus est attendu.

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

- **Un fait Gateway exige un handle.** Une fin d'étape fondée sur une frame (`Interaction`,
  `GUILD_DELETE`, `MESSAGE_CREATE`) est lue sur un handle connecté à cet endroit du plan : celui
  que l'étape désigne (`.On(handle)`), ou le seul connecté. Aucun handle connecté, ou
  plusieurs sans désignation, est une erreur de plan. Un `INTERACTION_CREATE` arrive quels que
  soient les intents : un handle sans intent suffit à le recevoir.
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
| `gateway.frame` | `conn`, `handle`, `shard`, `transport`, `dir` (`in`, `out`), `op`, `t`, `s`, `payload` ou `dropped`, `auto` (heartbeat automatique de la voie brute) |
| `gateway.wait` | `handle`, `cause` (`identify-spacing`), `wait_ms` |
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

   > **Erratum (MP-ADR-15A, 2026-12-03).** La version initiale décrivait le jeton de bot comme
   > « trois segments base64url séparés par des points », sans longueur, et le motif de webhook
   > sans exception. C'était trop large : `1.0.0` et `errors.name._errors` ont cette forme, et
   > toute route à jeton déjà masqué a celle du webhook. Le fusible aurait sauté dès `run.start`.
   > La forme à bornes basses est celle de la skill `discord-probe`, arrêtée à la relecture de
   > MP-ADR-15.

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

> **Erratum (MP-ADR-15A, 2026-12-03).** La version initiale demandait une seule règle globale,
> écrite sur le chemin du projet, et affirmait que « tout autre moyen de lancer le binaire
> tombe déjà sous `ask` ». C'était faux : `dotnet run *` était permis à tous, donc aussi depuis
> le dossier du projet ; `dotnet build -t:Run` passait par `dotnet build *` ; et le shell de
> l'orchestrateur est ouvert. Elle laissait aussi l'ordre d'évaluation des règles à vérifier :
> c'est fait. Le bloc YAML et les points ci-dessus décrivent ce que MP-00 a posé après sa
> relecture.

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

  > **Précision (MP-ADR-15A, 2026-12-03).** Ces deux partages ont été posés à la relecture de
  > MP-00 ; la version initiale ne parlait que de `tools/`.
- **`AGENTS.md`** (MP-00, par l'orchestrateur) : ligne `discord-prober` dans le tableau des
  agents ; `tools/Enx.NetCord.Testing.Probe/` et ses tests dans l'arborescence ; « rien
  d'autre sans ADR » étendu à `tools/` ; l'exécution de la sonde ajoutée aux actions externes
  qu'un agent ne fait pas ; commandes et skill.
- **`docs/user-review.md`** : l'en-tête dit qu'un `test-manuel` se déroule avec l'outil. Une
  procédure nouvelle doit rester transcriptible : étapes numérotées, IDs par alias, résultat
  attendu étape par étape. La « Réponse » d'un `test-manuel` commence par « Observé le
  AAAA-MM-JJ (sonde | manuel) : … ».
- **`docs/parity/README.md`** : la règle d'or « la référence est Discord (spec + docs) » gagne
  une troisième source, l'observation datée du vrai Discord.
  - Elle tranche ce que spec et docs laissent ouvert, et **l'emporte si elle les contredit** :
    arbitrage de l'orchestrateur (UR-061, validé le 2026-12-06), repris par
    `docs/parity/README.md`. La divergence est alors notée dans la ligne de parité, avec la
    date, et signalée au rapport d'audit et dans un point utilisateur.
  - Elle prime sur un tiers (fauxcord, souvenirs).
  - Une observation obtenue par la procédure manuelle du point (`curl`, petit bot) vaut aussi ;
    la sonde est préférée, pour son relevé complet et rejouable.
  - La preuve citée est la « Réponse » du point, qui dit la date et le moyen : les journaux ne
    sont pas commités.

  > **Précision (MP-ADR-15A, 2026-12-03).** Arbitrages de l'orchestrateur à la relecture de
  > MP-00B, soumis à l'utilisateur par UR-061, qu'il a validé le 2026-12-06 (MP-ADR-15B). La
  > version initiale ne donnait à l'observation que les points laissés ouverts par la spec et
  > les docs, ne reconnaissait que la sonde, et ne fixait pas le début de la « Réponse ».
  > `docs/parity/README.md` porte la règle et sa nuance : une divergence se signale au rapport
  > d'audit et dans un point utilisateur.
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
internal sealed class SecretRef
{
    /// <summary>
    /// A plausible but wrong copy of this token. Its value is derived at run time, keeps the token prefix
    /// and is registered for redaction under its own alias before any request uses it.
    /// </summary>
    public SecretRef Altered();
}

/// <summary>A route whose holes only accept <see cref="Ref"/> and <see cref="SecretRef"/>.</summary>
[InterpolatedStringHandler]
internal sealed class ProbeRoute
{
    public ProbeRoute(int literalLength, int formattedCount);
    public void AppendLiteral(string value);
    public void AppendFormatted(Ref value);
    public void AppendFormatted(SecretRef value);
}

/// <summary>A JSON body: literal JSON and <see cref="Ref"/> holes, each rendered as a quoted JSON string.</summary>
[InterpolatedStringHandler]
internal sealed class ProbeJson
{
    public ProbeJson(int literalLength, int formattedCount);
    public void AppendLiteral(string value);
    public void AppendFormatted(Ref value);
    // No SecretRef overload: a token in a body does not compile.
}

/// <summary>A console instruction; a reference is shown by its name (<c>#probe-ur005</c>), never by its ID.</summary>
[InterpolatedStringHandler]
internal sealed class ProbeText { /* same shape as ProbeJson: Ref holes only */ }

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

    /// <summary>Declares a NetCord client behind the capturing provider. Nothing connects until a <c>Connect</c> step.</summary>
    public GatewayHandle Gateway(string label, GatewayIntents intents, int shards = 1);
    /// <summary>Declares a raw WebSocket connection, opened by the exchange that calls <c>Open</c>.</summary>
    public RawGatewayHandle RawGateway(string label, RawHeartbeat heartbeat = RawHeartbeat.AutomaticBetweenExchanges);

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
    /// <summary>Starts the client of a handle and waits for READY on each shard. A handle connects once.</summary>
    public StepBuilder Connect(GatewayHandle gateway);
    /// <summary>Closes the client of a handle and waits for its connections to end.</summary>
    public StepBuilder Disconnect(GatewayHandle gateway);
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

internal enum RawHeartbeat { AutomaticBetweenExchanges, Manual }

/// <summary>The observable fact that ends a human step.</summary>
internal abstract record HumanCompletion
{
    /// <summary>Reads the fact on this handle. Optional when exactly one handle is connected at that point of the plan.</summary>
    public HumanCompletion On(GatewayHandle gateway);
}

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

Les types auxiliaires des exemples (`GatewayHandle`, `RawGatewayHandle`, la fabrique
`Interaction` de `HumanCompletion`, `DispatchWindowBuilder` et `Dispatch`, `RawExchangeBuilder`
et `Frames`, `JsonExpectation` et `Json`, `NetCordProbeContext`) suivent le même principe : des
données décrites à la construction du plan, exécutées ensuite. Le délégué d'une étape
`NetCord` reçoit des objets NetCord déjà construits par l'outil ; il ne lit pas leur jeton.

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
        // General substitution: the procedure's $CH1 is a temporary channel of $G1.
        var channel = scenario.TempTextChannel(g1, "ur004");

        scenario.Step("1.a", "rate_limit_per_user below the minimum")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN",
                    "int value should be greater than or equal to 0."));

        scenario.Step("2.b", "unknown parent")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            // A Ref hole is rendered as a quoted JSON string: {"parent_id": "1"}.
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
var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
var message = scenario.TempMessage(channel, "to pin");   // the procedure's $M

scenario.Step("2.connect", "connect before the pin").Connect(bot);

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

Le handle reste connecté pour les étapes suivantes ; le scénario le ferme par un `Disconnect`,
ou l'outil à la fin.

Geste humain, UR-005 (deux réponses de suite, réponse après 3 s, followup au jeton altéré) :

```csharp
var probe = scenario.TempGuildCommand(g1, "probe");
// INTERACTION_CREATE needs a connection but no intent; GUILDS lets Connect wait for GUILD_CREATE.
var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

scenario.Step("1.connect", "connect to receive the interactions").Connect(bot);

// One handle is connected: the completions below read it without naming it.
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

// The altered token is another SecretRef, registered for redaction before the request leaves.
scenario.Step("9", "followup with an altered token")
    .Rest(HttpMethod.Post, $"/webhooks/{scenario.Application}/{first.Token.Altered()}", ProbeAuth.None)
    .Json($$"""{"content": "x"}""")
    .Expect(Expect.Status(401).Code(50027)
        .Or("unknown webhook, as fauxcord", Expect.Status(404).Code(10015)));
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

Deux shards et trois passes d'intents, UR-044. Chaque passe a son handle, connecté puis
fermé : le plan compte 3 × 2 = 6 `IDENTIFY`.

```csharp
var guild = scenario.GuildOnShard(shard: 1, of: 2);
var channel = scenario.TempTextChannel(guild, "ur044");
var probe = scenario.TempGuildCommand(guild, "probe");

Pass("A", GatewayIntents.DirectMessages, received: true);
Pass("B", GatewayIntents.GuildMessages, received: false);
Pass("C", GatewayIntents.DirectMessages | GatewayIntents.GuildMessages, received: true);

void Pass(string pass, GatewayIntents intents, bool received)
{
    var bot = scenario.Gateway(pass, intents, shards: 2);

    scenario.Step($"{pass}.connect", "connect two shards").Connect(bot);

    scenario.Step($"{pass}.1", "ask for /probe in a guild of shard 1")
        .Human($"In #{channel}, run the slash command /probe.",
            Interaction.Command(probe).From(scenario.User("Operator")).In(channel)
                .On(bot).Capture(out var interaction));

    scenario.Step($"{pass}.2", "ephemeral response")
        .Rest(HttpMethod.Post, $"/interactions/{interaction.Id}/{interaction.Token}/callback", ProbeAuth.None)
        .Json($$"""{"type": 4, "data": {"content": "x", "flags": 64}}""")
        .Expect(Expect.Status(204))
        .ExpectDispatches(bot, window =>
        {
            if (received)
            {
                window.InOrder(Dispatch.Named("MESSAGE_CREATE").OnShard(0)
                    .Where("guild_id", Json.Absent).Where("member", Json.Absent));
            }
            else
            {
                window.Never("MESSAGE_CREATE");
            }
        });

    scenario.Step($"{pass}.disconnect", "close both shards").Disconnect(bot);
}
```

Ce que l'agent et le relecteur voient avec `plan UR-004`, sans réseau, ni configuration, ni
jeton :

```text
UR-004  PATCH /channels/{channel_id}: messages and order of errors      plan 9f2c41d7
requires  Guilds:G1  Channels:CH2
replaces  $CH1 -> {channel}
costs     none (11 requests, about 6 s, 0 IDENTIFY)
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
de la Gateway (§ 3), au premier lancement de MP-03. L'outil la vérifie lui-même
([amendement 15C](#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée), § 4).

### Tâches à créer

| ID | Contenu | Agent | Dépend de |
| --- | --- | --- | --- |
| MP-00 (précisée) | Agent, skill, commandes ; squelette du projet et de ses tests ; `.slnx` ; versions dans `Directory.Packages.props` ; `.gitignore` (`probe-logs/`) ; permissions (dont la règle globale sur `dotnet run` de l'outil, et `tools/*.py` pour `rest-implementer`), **avec l'essai de l'ordre d'évaluation des règles, prérequis de son `APPROVE`** ; `AGENTS.md`, `docs/models.md`, en-tête de `docs/user-review.md` ; checklist du `reviewer` (§ 9) | orchestrator | MP-ADR-15 |
| MP-00B | `docs/parity/README.md` : l'observation de la sonde comme troisième source | parity-auditor | MP-ADR-15 |
| MP-01A (remplace le début de MP-01) | Socle : commandes, configuration des IDs, saisie du jeton, fabrique unique des transports et son test d'architecture, handler REST (cibles, hôte), journal et masquage (registre, `Altered()`, fusible), nettoyage, `plan`/`run`/`report`/`doctor`/`configure`/`sweep`, tests hors ligne ; scénario pilote UR-004 | discord-prober | MP-00 |
| — | **Lancement pilote par l'utilisateur**, dans un terminal hors d'OpenCode : `configure`, `doctor`, `run UR-004` ; il valide le socle avant d'écrire d'autres scénarios | utilisateur | MP-01A |
| MP-01B (reste de MP-01) | UR-011, UR-014 | discord-prober | pilote |
| MP-03 | Capture Gateway, handles et étapes `Connect`/`Disconnect`, budget d'`IDENTIFY`, voie brute et son heartbeat, fenêtres de dispatchs ; UR-002, UR-008, UR-017, UR-039. À faire **avant** MP-02 : plusieurs points du lot REST observent aussi des dispatchs | discord-prober | pilote |
| MP-02 | Lot REST, inchangé. Les étapes à dispatch ou à geste y sont déclarées dès l'écriture, et complétées par MP-04B si MP-03 ou MP-04 manquent encore | discord-prober | MP-01B, MP-03 de préférence |
| MP-04 | Scénarios interactifs, inchangé | discord-prober | MP-03 |
| MP-04B | Compléter les étapes humaines et Gateway des scénarios de MP-02 (UR-001 § 7, UR-019, UR-024, UR-025 § 7, UR-027) | discord-prober | MP-02, MP-04 |
| MP-05 | Inchangé : UR-022 et les étapes OAuth2 isolées | architect | MP-04 |
| MP-06 | Différentiel REST contre le fake : amendement 15A, puis implémentation ; extension Gateway après M3-10 | architect, puis discord-prober | MP-02 |

> **Précision (MP-ADR-15A, 2026-12-03).** MP-00 est faite, et diffère de sa ligne sur trois
> points. Les permissions ne sont pas une règle globale par chemin : `dotnet run *` est retiré
> des permissions générales, avec des refus par sous-commande en dernier (§ 9). L'essai de
> l'ordre des règles est fait ; **MP-00C** (orchestrator, après MP-01A) le refait quand `list`
> et `plan` existent. Le squelette des deux projets, le `.slnx` et les versions sont passés à
> MP-01A, qui réalise aussi la ligne de commande stricte (§ 1) et les tests de faux positifs du
> fusible (§ 5). **OPS-01** (orchestrator) durcit `find *`, `sed -n *` et `git -C *`.

## Points utilisateur

À reporter par l'orchestrateur dans `docs/user-review.md`.

> **Acceptation (MP-ADR-15B, 2026-12-06).** Les points ci-dessous sont reportés sous UR-055 à
> UR-060, et l'arbitrage du § 10 sous UR-061. L'utilisateur a validé en session, le 2026-12-06,
> UR-055 à UR-059 et UR-061 : l'ADR passe « Acceptée », sans changement de fond. Les consignes
> de la console restent en anglais. UR-060 (`compress=uncompressed`) reste ouvert jusqu'au
> premier lancement de MP-03. La liste est gardée telle qu'elle a été proposée.

- **Outil dans la solution, trois paquets `Microsoft.Extensions.Configuration*`** (`décision`) :
  compilé par la CI, jamais exécuté par elle ; `tools/` soumis à la règle des dépendances.
- **Bot dédié obligatoire** (`décision`) : l'outil refuse de tourner si le bot est membre d'une
  guilde hors liste blanche. Plus strict qu'une simple liste de cibles ; à assouplir si le bot
  de test sert aussi ailleurs.
- **Jeton saisi à chaque lancement, jamais stocké** (`décision`) : `run`, `sweep` et `doctor`
  demandent le jeton sans écho ; aucune source de configuration n'en porte. Alternative
  écartée : jeton chiffré dans user-secrets par une phrase secrète tapée au lancement, plus
  commode mais qui laisse un chiffré à la portée d'un processus d'agent. **Risque résiduel** :
  le code que `discord-prober` écrit s'exécute sous le compte de l'utilisateur (`dotnet test`,
  `plan`) ; les gardes de l'outil arrêtent une erreur, pas un code malveillant. Contre
  celui-ci, seule l'absence du jeton au repos tient, puis la relecture avant fusion pour le
  code que l'utilisateur lance lui-même. Régénérer le jeton en fin de campagne est recommandé.
- **Exécution réelle impossible depuis un agent** (`décision`) : terminal interactif exigé et
  refus quand `OPENCODE_SESSION_ID` est défini. L'utilisateur lance donc l'outil depuis un
  terminal hors d'OpenCode, ce qui est son usage prévu.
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

---

## Amendement 15C — Capture Gateway telle que MP-03 l'a livrée

- **Statut** : Accepté
- **Date** : 2026-12-06
- **Auteur** : agent `architect`
- **Tâche** : MP-ADR-15C (relecture de MP-03)
- **Mise à jour** : MP-ADR-15D (2026-12-06), après MP-03C : § 2 (attente de `READY`), § 3, § 5,
  § 6, § 7, modèle interne, conséquences, tâches et points utilisateur. Retouches en place,
  chacune signalée par une note ; aucune décision ne change.

> Premier amendement écrit de cette ADR. Sa lettre est celle de sa tâche : l'« amendement 15A »
> que le § 8 réserve à MP-06 reste à écrire.

### Contexte

MP-03 a livré la capture Gateway du § 3 et les scénarios UR-002, UR-008, UR-017 et UR-039. Sa
relecture a approuvé le code, qui s'écarte du texte sur quatre points et le complète sur
d'autres, et a demandé de les consigner. Cet amendement décrit ce qui est fait et dit pourquoi.
Il ne change aucun comportement.

Dans la suite, « § N » désigne une section de cet amendement, « § N de l'ADR » une section du
texte initial. État du code à `25b2cb0` (fusion `b6935b1`).

> **Mise à jour (MP-ADR-15D, 2026-12-06).** MP-03C (`ef3e110`, `4092ac5`, `d8a0857`, `2b18c3a`,
> fusion `31decbc`) a fermé les limites que cet amendement nommait : l'espacement des `IDENTIFY`
> que NetCord envoie de lui-même et d'un scénario au suivant (§ 5), la frame écartée que la voie
> brute comparait encore (§ 6, UR-069), le test de `RefusingRestRequestHandler`. Les passages
> concernés décrivent maintenant le code à `2b18c3a` ; une note dit, à chaque endroit, ce que le
> texte disait. Les quatre décisions restent celles de MP-03.

**Écarts** : le code ne fait pas ce que le texte dit.

| Texte de l'ADR | Code livré | § |
| --- | --- | --- |
| § 3 : le `client.Rest` d'un client NetCord passe par `new RestRequestHandler(probeHttpHandler, disposeHandler: false)` | il reçoit un handler qui refuse toute requête | 1 |
| § 3 : deux `IDENTIFY` d'un même groupe (`shard_id % max_concurrency`) sont espacés de 5,5 s | deux `IDENTIFY` sont espacés de 5,5 s, quel que soit le groupe | 5 |
| § 7, garde 3 : une URI Gateway refusée rend l'étape `inconclusive` | elle arrête la run | 6 |
| § 3 : heartbeat automatique de la voie brute « à l'intervalle de `HELLO` » | à 90 % de cet intervalle | 3 |

**Compléments** : le texte était muet ou laissait le choix.

- § 4 de l'ADR : rien pour répéter une requête (les 251 pins d'UR-017 n'étaient qu'un argument
  contre l'option D) ; rien pour garder l'attendu d'une étape que l'outil ne sait pas encore
  faire (§ 2).
- § 3 de l'ADR : la fenêtre de dispatchs a ses deux durées, pas le moment où elle s'ouvre ni
  sa portée exacte (§ 2). L'attente d'une frame sur la voie brute ne dit pas quoi faire des
  dispatchs que le scénario n'a pas provoqués (§ 3). `compress=uncompressed` était « à vérifier
  au premier lancement », sans dire par qui (§ 4). Le budget d'`IDENTIFY` ne dit pas ce que
  devient l'`IDENTIFY` de trop (§ 5).
- § 7 de l'ADR : l'arrêt sur un `GUILD_CREATE` hors liste blanche ne nomme pas la voie brute
  (§ 6).

**Faits vérifiés.**

- Référence `netcord` @ `92e737c` (tête de `main`, en avance sur le SHA épinglé `670c3a8`) ;
  l'outil compile contre le package 1.0.0-beta.30, qui fait foi.
  - `IRestRequestHandler` est public : `SendAsync(HttpRequestMessage, CancellationToken)`,
    `AddDefaultHeader(string, IEnumerable<string>)`, `Dispose()`.
    `RestClientConfiguration.RequestHandler` l'accepte (`Rest/RestClientConfiguration.cs:21`).
  - `ShardedGatewayClient` n'appelle `GetGatewayBotAsync` que si `MaxConcurrency` **ou**
    `TotalShardCount` manque dans sa configuration (`Gateway/ShardedGatewayClient.cs:271-279`).
    Il démarre ensuite les shards par lots de `max_concurrency`, avec `Task.Delay(5000)` entre
    deux lots (`:341`).
  - `IGatewayCompression` (`Name`, `Initialize`, `Decompress`, `Dispose`) et
    `ZLibGatewayCompression` sont publics (`Gateway/Compression/`), ainsi qu'`IGatewayLogger`
    (`Logging/`).
  - Ajout de MP-ADR-15D, pour le § 5 : NetCord envoie une frame texte en **un** message
    (`WebSocketMessageFlags.EndOfMessage`, `Gateway/WebSocketClient.cs:227`), et le jeton
    d'annulation qu'il passe à `IWebSocketConnection.SendAsync` est lié à la connexion : il est
    annulé quand elle tombe (`:691`, `:746`).
- Outil : `ProbeHttpHandler` (MP-01A) refuse toute requête qui ne porte pas sa description de
  sonde, c'est-à-dire l'étape, l'authentification et l'attendu que `RequestFactory` y attache
  (`Rest/ProbeHttpHandler.cs:63-66`).

### Options

**REST d'un client Gateway.**

- *A — Partager le handler de l'outil* (texte initial). Les requêtes de NetCord passeraient les
  gardes et le journal. Mais elles n'ont pas de description de sonde : le handler de MP-01A les
  refuserait toutes, plus loin et avec un message qui ne nomme pas NetCord. Il faudrait lui
  apprendre une requête sans étape ni attendu, pour un client dont aucun scénario Gateway
  n'utilise le REST.
- *B — Refuser* (MP-03). Un handler qui ne sait que lever. Rien ne sort, par construction.

**Espacement des `IDENTIFY`.**

- *A — Par groupe* (texte initial) : c'est la règle de Discord. Il faut tenir un instant par
  groupe, pour un gain nul avec `max_concurrency` à 1, qui est la valeur d'un bot de test.
- *B — Global* (MP-03) : un seul instant, celui du dernier `IDENTIFY` de la run (du lancement
  depuis MP-03C, § 5). Jamais moins prudent que A.

**Dispatchs qu'une attente de la voie brute ne nomme pas.**

- *A — Comparer la frame suivante, quelle qu'elle soit.* Un `IDENTIFY` valide demande `GUILDS` :
  Discord envoie un `GUILD_CREATE` par guilde après `READY`, et un `RESUME` rejoue des events
  avant `RESUMED`. Leur nombre dépend du compte : chaque scénario devrait les énumérer, et
  serait faux dès qu'une guilde s'ajoute à la liste blanche.
- *B — Sauter les dispatchs non nommés, sauf ceux qui disent quelle session a la connexion*
  (MP-03).
- *C — Sauter tout jusqu'à la frame attendue.* Cacherait un op 9 ou un close, qui sont
  justement ce que ces points observent.

**`compress=uncompressed` refusé par Discord.**

- *A — Repli à la main* : l'utilisateur relance après un changement de code. Un lancement
  perdu, des gestes à refaire.
- *B — Repli automatique, consigné* (MP-03).

### Décision

**B dans les quatre cas.** Sept points décrivent ce qui est livré.

#### 1. Le `client.Rest` d'un client Gateway refuse tout

- `LiveGatewayTransports.CreateClient` (`Live/LiveSession.cs`) donne à tout client NetCord,
  simple ou shardé, `RestClientConfiguration { RequestHandler = new RefusingRestRequestHandler() }`
  (`Gateways/NetCordGuards.cs`). `SendAsync` lève `ProbeGuardException`. `AddDefaultHeader` ne
  garde rien : l'en-tête `Authorization` que NetCord y dépose n'est retenu par aucun objet de
  l'outil.
- Le client shardé reçoit `TotalShardCount` (les shards du handle) et `MaxConcurrency`
  (`session_start_limit.max_concurrency`, que l'outil a lu : § 5). NetCord n'appelle donc pas
  `GET /gateway/bot`. Le client simple n'envoie aucune requête REST pour se connecter.
- Le but du § 3 de l'ADR est tenu : rien ne sort par un `HttpClient` de NetCord, hors des
  gardes et du journal. La seule requête prévue, `GET /gateway/bot`, est faite par l'outil,
  par sa voie REST, avant la run.
- **Étape `NetCord` (§ 2 de l'ADR, MP-04).** Elle n'est pas livrée. Sa règle reste : mêmes
  gardes, même journal, `via: "netcord"`. Deux contraintes s'y ajoutent :
  - son délégué reçoit un `RestClient` **distinct**, jamais le `client.Rest` d'un handle
    Gateway ;
  - `new RestRequestHandler(probeHttpHandler, disposeHandler: false)` ne suffit pas, puisque
    le handler refuse une requête sans description. MP-04 choisit le moyen ; le plus direct est
    un `IRestRequestHandler` de l'outil, qui attache la description de l'étape puis passe par
    le transport REST de l'outil.

#### 2. Séries, étapes « intended », fenêtres de dispatchs

**Séries.** Une étape `Rest` peut répéter sa requête.

| Méthode de `StepBuilder` | Effet |
| --- | --- |
| `Times(n)` | envoie `n` fois la même requête, de 2 à 1 000 |
| `ForEach(method, list, item => route)` | envoie une requête par élément d'une liste capturée par une étape antérieure |
| `CaptureEach(path, out RefList list)` | garde l'ID de chaque itération qui a créé quelque chose (2xx) ; un refus n'est pas une capture ratée |
| `CleanupEach(method, item => route)` | inscrit une requête de nettoyage par élément, au moment où il est créé (propriété 6) |
| `ExpectLast(expectation)` | attendu de la dernière itération quand il diffère : le 251ᵉ pin est refusé |

- La série est une donnée du plan. `plan` l'affiche (`× 251`, `expect each`, `expect last`,
  `capture each`, le nettoyage par élément) et les coûts comptent chaque itération et chaque
  nettoyage.
- Journal : un `rest` par itération, et une `expectation` pour l'étape, pas une par itération.
  Elle dit « all N iterations as expected », ou donne la première itération qui diffère, son
  rang et le nombre de celles qui diffèrent. C'est la lecture de la propriété 7 pour une
  série : l'attente est celle de l'étape.
- `Observe` consigne une valeur par itération (`nom[i]`).
- Une itération dont l'élément n'a pas été capturé, ou qui reçoit un 5xx non attendu, rend
  l'étape `inconclusive` ; un échec réseau arrête la série. Chacune de ces deux causes ajoute
  une `expectation` `inconclusive` : une étape de série en écrit donc une, ou une par cause de
  non-conclusion, en plus de celle de la première différence s'il y en a une.
- Erreurs de plan : `Capture` ou `Cleanup` sur une série, `ExpectLast` ou `CaptureEach` hors
  série, `ForEach` sur la liste d'une étape postérieure.

**`NotAutomated` avec ses dispatchs attendus.** Une étape que l'outil ne fait pas encore peut
porter `ExpectDispatches`.

- `plan` affiche la fenêtre, suivie de `(intended: not evaluated until the step is automated)`.
  Elle entre donc dans `plan_hash`, et le `reviewer` la relit.
- Le runner ne l'évalue pas : l'étape est `inconclusive` (« not automated: … »), et sa fenêtre
  ne compte pas dans les attentes annoncées.
- La portée reste vérifiée : le handle doit être connecté à cet endroit du plan.
- Raison : la propriété 4 veut la procédure complète, et l'attendu du point est écrit une fois.
  MP-04 remplacera le déclencheur par `Human` sans toucher à l'attendu. UR-002 garde ainsi les
  dispatchs de l'invitation et de l'expulsion.

**Fenêtres de dispatchs.** Les durées sont celles du § 3 de l'ADR : 2 s de silence, 15 s au
plus, réglables par `Window(quiet, max)`. MP-03 précise le reste.

- La fenêtre **s'ouvre avant le déclencheur** de l'étape : un dispatch peut arriver avant la
  réponse REST qui l'a provoqué. Sur une étape `Connect`, elle part du début de la connexion.
- Le silence se compte sur les dispatchs **de la portée** : un dispatch hors portée ne la
  prolonge pas.
- Elle se ferme aussi dès qu'une connexion du handle se termine. Si l'attendu n'est pas atteint
  et qu'aucune alternative n'est reconnue, l'étape est `inconclusive` : ce qui manque a pu se
  perdre avec la connexion.
- Portée (`Scope(ref…)`) : un dispatch en fait partie si son `guild_id`, son `channel_id` ou,
  pour un event `CHANNEL_*` ou `GUILD_*`, son `id` est l'un des `Ref`. Sans `Scope`, tous les
  dispatchs comptent. Une frame dont le payload est écarté (§ 6) n'est jamais dans la portée.
- `InOrder` attend une sous-suite ordonnée : d'autres dispatchs de la portée peuvent
  s'intercaler. `Never` interdit un dispatch. Une alternative nommée garde la portée de la
  fenêtre et reste un `mismatch`.
- Si le déclencheur n'a pas tourné, la fenêtre n'est pas ouverte : `inconclusive`.
- Les 2 s de silence comptent dans les attentes annoncées par `plan`.
- Erreurs de plan : une fenêtre sur une étape `Raw`, ou sur le `Disconnect` du handle qu'elle
  lit.

**`Connect`.** `READY` est attendu sur chaque shard, en tout 30 s plus un espacement (5,5 s) par
shard du handle (`GatewaySession.ReadyBudget`) : 35,5 s pour un shard, 41 s pour deux. Sans lui,
l'étape est `inconclusive`, avec le close code. Avec l'intent `GUILDS`, l'outil attend ensuite,
15 s au plus en tout, autant de `GUILD_CREATE` que les `READY` annoncent de guildes ; s'il en
manque, il le consigne (`observation` « guilds after READY ») sans faire échouer l'étape.

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Le texte disait « 30 s au plus en tout ». Depuis
> MP-03C, l'`IDENTIFY` de chaque shard attend son créneau dans la connexion (§ 5), le premier
> aussi quand le dernier `IDENTIFY` du lancement est récent : ces attentes sont dans la durée
> de `Connect`, et le budget de `READY` les compte.

#### 3. Attentes de la voie brute

- Une attente (`Expect`, `ExpectOp`, `ExpectDispatch`, `ExpectClose`) lit l'événement suivant
  de la connexion : une frame ou un close. Elle attend 10 s ; rien reçu ⇒ `inconclusive`,
  jamais `mismatch`.
- **Elle saute les dispatchs (op 0) qu'elle ne nomme pas.** Ne sont jamais sautés :
  - `READY` et `RESUMED`, qui disent quelle session la connexion a : un `READY` là où
    `RESUMED` est attendu est un `mismatch` ;
  - une frame d'un autre opcode (op 9, op 7, op 1, op 11…) ;
  - un close.
- `Frame.Op(0)` sans nom attend « un dispatch quelconque » : elle n'en saute aucun, sauf une
  frame dont le payload est écarté du journal, que **toute** attente saute (§ 6).
- Un dispatch sauté n'est pas perdu. Il a son entrée `gateway.frame`, et l'`expectation` le
  liste dans son champ `skipped` et dans `observed_text` (`(skipped: GUILD_CREATE ×2)`).
- `Frame.Quiet(d)` suit la même règle. « Rien pendant `d` » veut dire : aucune frame de
  contrôle, ni `READY`, ni `RESUMED`, ni close. Un dispatch arrivé pendant ce silence est dans
  `skipped` : l'analyse le lit. La XML doc de `Frame.Quiet` le dit depuis MP-03C.
- `Collect` ne saute rien : c'est un relevé. D'une frame, il ne note que l'opcode et le nom de
  l'event, jamais le payload.
- Heartbeat automatique entre deux échanges : à **90 %** de l'intervalle de `HELLO`, pour
  qu'un battement n'arrive pas en retard à cause de la latence. Le reste est celui du § 3 de
  l'ADR.

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Le texte disait que `Frame.Op(0)` ne saute aucun
> dispatch, sans exception. MP-03C a ajouté celle de la frame écartée : § 6.

#### 4. `compress=uncompressed` : vérifié par l'outil, repli automatique (UR-060)

- Chaque `Connect` construit d'abord son client avec `UncompressedGatewayCompression`.
- La **première `Connect` réussie d'une run** écrit une `expectation` de sujet
  `gateway.compression`. Attendu : `HELLO` puis `READY` en JSON texte, sans close du serveur.
  Un `match` est la preuve que demande UR-060. Les `Connect` suivantes n'écrivent rien de plus.
- **Repli.** Si aucune frame n'est arrivée et que la connexion s'est terminée, l'outil dispose
  le client et en reconstruit un, **une seule fois**, avec le flux zlib de NetCord :
  `ZLibGatewayCompression`, enveloppé par `CapturingGatewayCompression`.
  - Ce décorateur journalise chaque message qu'il décompresse. Celui de la connexion ne
    journalise alors plus les frames reçues, pour ne pas les écrire deux fois ; il garde les
    ouvertures, les frames envoyées et les closes.
  - Une `observation` « compress=uncompressed » dit pourquoi. L'`expectation` devient un
    `mismatch` (« the zlib stream of NetCord was used instead ») et le scénario continue.
  - Le premier essai n'a reçu aucun `HELLO`, donc envoyé aucun `IDENTIFY` : le repli ne coûte
    rien au budget.
- Limites.
  - L'outil ne distingue pas un refus de la compression d'une autre cause sans frame (réseau).
    Le second essai échoue alors de la même façon et l'étape est `inconclusive`.
  - Dans une run en repli, chaque `Connect` refait d'abord l'essai non compressé : une
    connexion de plus, sans `IDENTIFY`.
- UR-060 reste ouvert jusqu'au premier lancement (MP-RUN-03) ; sa « Réponse » citera cette
  `expectation`.

#### 5. Budget et espacement des `IDENTIFY`

Les seuils du § 3 de l'ADR sont inchangés : `remaining` ≥ plan + 50 pour commencer, arrêt à
plan + 10.

- **Compte du plan.** Par scénario : les shards de chaque `Connect`, plus les frames
  `IDENTIFY` de ses échanges bruts. Il porte sur le plan entier, même avec `--steps`. `plan`
  l'affiche, et chaque `IDENTIFY` après le premier ajoute 5,5 s aux attentes annoncées.
- **Avant la run.** Dès qu'un scénario du lancement déclare un handle, NetCord ou brut, `run`
  lit `GET /gateway/bot` par la voie REST de l'outil. Il refuse (code de sortie 2) si
  `session_start_limit.remaining` est inférieur à la **somme des plans du lancement** plus 50.
  Il en garde `max_concurrency`.
- **Pendant la run.** Chaque op 2 sortant est compté au moment de partir, sur les deux voies.
  Celui qui porterait le total au-delà de plan + 10 **ne part pas** :
  - voie NetCord : la frame est journalisée avec `refused: true`, la connexion est abandonnée
    (`Abort`) et la run s'arrête ;
  - voie brute : la frame n'est ni envoyée ni journalisée, et la run s'arrête.

  Une run déjà en échec n'envoie plus aucun `IDENTIFY`. `run.end` porte `identify` (partis) et
  `identify_refused` (coupés).
- Le seuil d'arrêt vaut par scénario ; le refus initial et l'espacement valent pour le
  lancement.
- **Espacement global.** 5,5 s depuis le dernier `IDENTIFY` **du lancement**, quel que soit le
  groupe (`GatewaySettings.DefaultSpacing`). L'attente se fait là où la frame part, avant
  **tout** op 2 (`GatewayRuntime.WaitIdentifySpacingAsync`) :
  - voie NetCord : dans le décorateur de connexion (`CapturingWebSocketConnection.SendAsync`),
    avant de journaliser, de compter et de transmettre la frame. Elle retient donc aussi les
    `IDENTIFY` que NetCord envoie de lui-même : les shards suivants d'un `Connect` (NetCord ne
    laisse que 5 s entre deux lots) et une reconnexion après une session invalidée. NetCord
    envoie une frame en un seul message : rien n'en est parti quand l'attente commence.
    `GatewaySession.ConnectAsync` n'attend plus avant de démarrer le client ;
  - voie brute : dans `RawGatewayConnection.SendAsync`.

  L'ordre est le même sur les deux voies : attendre le créneau, compter (le budget peut
  refuser), envoyer.
- **Un `IdentifyPacer` par lancement** (`Gateways/GatewayRuntime.cs`). `RunCommand` le crée et
  le passe au `GatewayRuntime` de chaque scénario ; le runtime, lui, reste créé par scénario,
  avec son compte et son seuil d'arrêt. Le premier `IDENTIFY` d'un scénario attend donc le
  dernier du précédent.
- **Créneaux.** Chaque appelant réserve le sien (`Reserve`) : le plus tardif de « maintenant »
  et de la fin du créneau précédent. Deux `IDENTIFY` qui se présentent ensemble sont espacés
  l'un de l'autre, pas seulement du précédent.
- **Claim atomique.** Au réveil, `TryClaim` vérifie l'écart au dernier `IDENTIFY` réellement
  parti **et** enregistre celui-ci, sous un seul verrou. Si l'écart est trop court (le
  précédent est parti en retard sur son créneau, par exemple à cause d'un minuteur), rien
  n'est enregistré : l'appelant attend le complément et recommence. L'écart réel entre deux
  `IDENTIFY` n'est donc jamais sous 5,5 s. Le compte du budget confirme le claim (`Confirm`),
  ou le rend (`Unclaim`) s'il refuse la frame : un `IDENTIFY` qui ne part pas ne retarde
  personne.
- **Attente annulée.** Le jeton que NetCord passe à l'envoi est lié à la connexion : une
  connexion qui tombe pendant l'attente l'annule. Le créneau est alors rendu (`Release`) s'il
  est encore le dernier réservé. Sans cela, chaque reconnexion annulée allongerait l'attente
  suivante de 5,5 s.
- **Run en échec.** Une run déjà en échec n'attend pas : son `IDENTIFY` est refusé aussitôt.
  Un échec qui survient pendant l'attente la termine, et l'`IDENTIFY` est refusé de même. Les
  deux comptent dans `identify_refused`.
- **Horloge.** Les instants du pacer sont des durées depuis sa création, lues sur l'horloge
  monotone (`TimeProvider.GetTimestamp`), jamais sur l'heure murale : une heure système
  corrigée pendant le lancement ne raccourcit ni n'allonge l'espacement. Le journal garde son
  horodatage mural.
- **Journal.** Une attente est une entrée `gateway.wait` (`handle`, `cause`, `wait_ms`).
  `cause` vaut `identify-spacing` pour l'attente du créneau, `identify-spacing-late` pour un
  complément. Un complément de moins de 1 ms est attendu sans entrée : il n'apprend rien à
  l'analyse.
- **Ce que `plan` annonce.** Le coût reste par scénario : 5,5 s par `IDENTIFY` après le
  premier. L'attente du premier `IDENTIFY` d'un scénario après le dernier du précédent, 5,5 s
  au plus, n'y est pas comptée.
- **Intents privilégiés.** `run` refuse avant toute connexion si un handle NetCord demande
  `GUILD_MEMBERS`, `GUILD_PRESENCES` ou `MESSAGE_CONTENT` et que les drapeaux de
  `GET /applications/@me` ne portent ni le drapeau de l'intent ni sa variante limitée. Il dit
  quoi activer dans le portail. Les `intents` d'un `IDENTIFY` brut ne sont pas contrôlés : c'est
  un nombre que le scénario choisit, parfois pour observer un close code.

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Le texte décrivait l'espacement de MP-03 : attendu
> avant de démarrer le client d'un `Connect` et avant chaque `IDENTIFY` brut, mesuré depuis le
> dernier `IDENTIFY` **du scénario**. Deux puces en disaient les limites : « Global vaut par
> scénario » (le premier `IDENTIFY` d'un scénario n'attendait pas le dernier du précédent) et
> « Limite » (un `IDENTIFY` que NetCord envoie de lui-même, shard suivant ou reconnexion,
> n'était pas retardé). MP-03C a fermé les deux. Elles sont remplacées par les puces
> « Espacement global » à « Ce que `plan` annonce ». La décision ne change pas : espacement
> global, option B.

#### 6. Gardes Gateway et données de tiers

- **Hôte.** Une connexion ne s'ouvre que sur une URI `wss`, au port par défaut, sans
  `userinfo`, dont l'hôte est `gateway.discord.gg` ou celui d'un `resume_gateway_url` (lui-même
  `wss`) reçu dans un `READY` de la run, sur l'une ou l'autre voie. Le chemin et la query sont
  libres. Le contrôle précède l'ouverture : dans le décorateur pour la voie NetCord, dans
  `RawGatewayConnection.OpenAsync` pour la voie brute.
- La voie brute n'ouvre que `wss://gateway.discord.gg/` suivi de la query du scénario, qui
  commence par `?` : un scénario ne choisit pas l'hôte.
- **Un refus arrête la run**, au lieu de rendre l'étape `inconclusive` (§ 7 de l'ADR, garde 3).
  Seul NetCord peut proposer un autre hôte, pour une reprise. Un hôte inattendu signale donc un
  défaut de l'outil ou du seam, pas du scénario : continuer n'apprendrait rien.
- **`GUILD_CREATE` hors liste blanche.** Il arrête la run sur les **deux** voies : après un
  `IDENTIFY` valide, la voie brute reçoit les guildes comme la voie NetCord. La frame est
  journalisée sans son payload.
- Un arrêt (budget, hôte, guilde) est constaté au prochain contrôle, au plus tard à la fin de
  l'étape en cours. Les connexions sont fermées, puis le nettoyage REST est déroulé.
- **Payloads non journalisés.** L'entrée garde `op`, `t` et `s`, et porte `dropped` :
  - `foreign-guild` : un dispatch dont la guilde (`guild_id`, ou `id` d'un `GUILD_CREATE`,
    `GUILD_UPDATE` ou `GUILD_DELETE`) n'est pas dans la liste blanche ;
  - `foreign-dm` : un `MESSAGE_CREATE` ou `MESSAGE_UPDATE` sans guilde, dont l'auteur n'est ni
    le bot ni un compte `Users:*`.

  Sur la **voie NetCord**, une telle frame n'est jamais comparée : elle est hors de toute
  portée (§ 2).
- **Sur la voie brute, une frame écartée n'est jamais comparée ni capturée** (MP-03C, UR-069).
  - `RawEvent.Frame` porte `Dropped`, calculé à la réception par le `DropReason` qui écarte le
    payload de l'entrée `gateway.frame` (`GatewayFramePrivacy`) : ce que le journal n'écrit
    pas, un échange ne le lit pas.
  - Une attente **saute toujours** une frame `Dropped`, quoi qu'elle attende : l'attente qui
    nomme ce dispatch, et `Frame.Op(0)`, qui n'en saute aucun autre (§ 3). La frame est listée
    dans `skipped` par son nom d'event, rien de plus, et l'attente continue sur la frame
    suivante.
  - Elle n'est donc jamais la « dernière frame » d'un échange : un `Capture` qui suit lit la
    frame comparée, pas elle.
  - Défense en profondeur, si une frame écartée arrivait quand même jusque-là :
    `FrameEvaluator.Check` ne lit pas son payload (un `mismatch` qui ne cite que l'opcode et le
    nom de l'event), et `CaptureFromLast` ne capture rien d'une frame que `DropReason` écarte.
  - Un `GUILD_CREATE` hors liste blanche reçu pendant un échange est sauté de même. La run
    s'arrête toujours, au prochain contrôle.
- **Limite.** Les autres dispatchs sans `guild_id` gardent leur payload : une réaction ou une
  frappe d'un tiers en message privé y laisse un `user_id`. Ils ne sont pas `Dropped` : une
  attente brute peut les comparer. L'extension de la règle à ces dispatchs est en cours
  (MP-03D), avant ou avec MP-04, qui traite l'interaction d'un tiers (§ 4 de l'ADR).
- **Jeton invalide de la voie brute.** `GatewayConstants.InvalidToken` est une constante qui a
  la forme d'un jeton. Son premier segment est le base64 de l'ID `1`, qui ne nomme aucun
  compte : ce n'est jamais un vrai jeton altéré. Elle est inscrite au registre (alias
  `invalid-token`) à la création de la partie Gateway de la run, donc avant toute frame.
- Un scénario n'écrit jamais une valeur de jeton : il écrit `TokenKind.Bot` ou
  `TokenKind.Invalid`. Le vrai jeton est lu au rendu de la frame
  (`ProbeCredentials.BotTokenForGateway`), puis masqué par le registre.

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Le texte portait une puce « Limite : la voie brute
> compare encore une frame écartée » : une attente qui nommait le dispatch, ou `Frame.Op(0)`,
> le comparait et pouvait écrire une valeur du payload dans le `reason` d'une `expectation` ;
> un `Capture` pouvait l'écrire dans une entrée `resource`. MP-03C l'a fermée : la puce « Sur
> la voie brute, une frame écartée n'est jamais comparée ni capturée » la remplace. L'autre
> limite reste, avec sa tâche (MP-03D).

#### 7. Journal : ajouts au § 5 de l'ADR

| Entrée | Ajout |
| --- | --- |
| `gateway.frame` | `refused` : `IDENTIFY` coupé par le budget, ou tenté sur une run déjà en échec (voie NetCord) ; `dropped` vaut `foreign-guild` ou `foreign-dm` |
| `gateway.open`, `gateway.close` | `handle` ; `by` vaut aussi `error` (ouverture ratée, connexion rompue) |
| `gateway.wait` | `cause` vaut aussi `identify-spacing-late` : le complément attendu quand l'`IDENTIFY` précédent est parti en retard sur son créneau, écrit à partir de 1 ms (§ 5). Une analyse qui compte les créneaux filtre sur `identify-spacing` |
| `expectation` | `subject` : `gateway` (fenêtre), `gateway.raw` (attente brute), `gateway.compression` ; `handle` ; `window_ms` pour une fenêtre ; `skipped` pour une attente brute : les dispatchs non nommés et les frames écartées, par leur nom d'event (§ 3, § 6) |
| `observation` | `compress=uncompressed`, `guilds after READY`, `NOM.chemin` (dispatch reconnu, `Observing`), `nom[i]` (série) |
| `netcord.log` | `handle`, `exception` (nom du type) ; niveau `Warning` ou plus |
| `run.end` | `identify_refused` : les `IDENTIFY` qui ne sont pas partis, coupés par le budget ou tentés sur une run déjà en échec ; ils ne sont pas dans `identify` |

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Ligne `gateway.wait` ajoutée (MP-03C) ; lignes
> `expectation` et `run.end` précisées.

### Modèle interne : ajouts

Tout reste `internal`. Signatures du code livré (`Model/ScenarioBuilder.cs`, `Model/Series.cs`,
`Model/GatewayModel.cs`, `Gateways/`) :

```csharp
namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>The identifiers a series step captures, one per iteration.</summary>
internal sealed class RefList
{
    public IReadOnlyList<Ref> Items { get; }
    public int Count { get; }
}

internal sealed partial class StepBuilder
{
    /// <summary>Sends the request of the step <paramref name="count"/> times (2 to 1000).</summary>
    public StepBuilder Times(int count);
    /// <summary>Sends one request per item of a list captured by an earlier step.</summary>
    public StepBuilder ForEach(HttpMethod method, RefList items, Func<Ref, ProbeRoute> route, ProbeAuth auth = ProbeAuth.Bot);
    /// <summary>Keeps the identifier of each iteration that created something (a 2xx).</summary>
    public StepBuilder CaptureEach(string path, out RefList list);
    /// <summary>Registers one cleanup request per captured item.</summary>
    public StepBuilder CleanupEach(HttpMethod method, Func<Ref, ProbeRoute> route);
    /// <summary>The expectation of the last iteration, when it differs from the others.</summary>
    public StepBuilder ExpectLast(RestExpectation expectation);
}

internal sealed class DispatchWindowBuilder
{
    public DispatchWindowBuilder Scope(params Ref[] references);
    public DispatchWindowBuilder InOrder(params DispatchMatcher[] dispatches);
    public DispatchWindowBuilder Never(params string[] names);
    /// <summary>Names another window the point anticipates; matching it is still a mismatch.</summary>
    public DispatchWindowBuilder Or(string label, Action<DispatchWindowBuilder> alternative);
    /// <summary>Sets the silence that closes the window (2 s) and its longest duration (15 s).</summary>
    public DispatchWindowBuilder Window(TimeSpan quiet, TimeSpan max);
}

/// <summary>Which token a raw frame carries. The scenario never sees the value.</summary>
internal enum TokenKind { Bot, Invalid }

internal static class Frames
{
    public static IdentifyFrame Identify(TokenKind token = TokenKind.Bot, long? intents = 1, (int Index, int Total)? shard = null);
    public static ResumeFrame Resume(TokenKind token, Ref session, SeqSpec seq);
}

internal static class Frame
{
    public static FrameExpectation Op(int op);                 // Op(0): any dispatch, skips none but a dropped frame
    public static FrameExpectation Dispatch(string name);      // skips the dispatches it does not name
    public static FrameExpectation Close(int code);
    public static FrameExpectation Quiet(TimeSpan duration);   // no control frame, READY, RESUMED or closing
}

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>The REST handler of the NetCord Gateway clients: it sends nothing.</summary>
internal sealed class RefusingRestRequestHandler : IRestRequestHandler;

/// <summary>The fallback of UR-060: journals each message the inner compression decompresses.</summary>
internal sealed class CapturingGatewayCompression(IGatewayCompression inner, HandleCapture capture, int shard) : IGatewayCompression;

/// <summary>What a launch decided: the planned IDENTIFY, 5.5 s between two of them, 10 more than the plan stop the run.</summary>
internal sealed record GatewaySettings(int PlannedIdentify, int MaxConcurrency = 1, TimeSpan? IdentifySpacing = null, int Slack = 10);
```

Ajouts de MP-03C (`Gateways/GatewayRuntime.cs`, `Gateways/RawGatewayConnection.cs`, à `2b18c3a`) :

```csharp
namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>When the next IDENTIFY of a launch may leave. One per launch, given to the runtime of every scenario.</summary>
internal sealed class IdentifyPacer(TimeProvider time)
{
    /// <summary>Reserves the next slot: the instant it opens (never before now) and how long to wait for it.</summary>
    public (TimeSpan Slot, TimeSpan Wait) Reserve(TimeSpan spacing);
    /// <summary>Gives a reserved slot back (the wait was cancelled), while it is still the last one reserved.</summary>
    public void Release(TimeSpan slot, TimeSpan spacing);
    /// <summary>Checks the gap to the last IDENTIFY and records this one, in one step: zero when claimed, otherwise what is still missing.</summary>
    public TimeSpan TryClaim(TimeSpan spacing);
    /// <summary>The claimed IDENTIFY is counted and leaves: the claim stands.</summary>
    public void Confirm();
    /// <summary>The claimed IDENTIFY was refused and does not leave: the claim is given back.</summary>
    public void Unclaim();
}

internal sealed class GatewayRuntime   // excerpt: what MP-03C added or changed
{
    /// <summary>Creates the runtime of one scenario run; without a pacer it gets its own (the tests).</summary>
    public GatewayRuntime(IProbeGatewayTransports transports, IJournal journal, ProbeConfiguration configuration,
        ProbeCredentials credentials, TimeProvider time, GatewaySettings settings, IdentifyPacer? pacer = null);
    /// <summary>Waits for the slot of an IDENTIFY about to leave: every IDENTIFY goes through here before it is counted and sent.</summary>
    public Task WaitIdentifySpacingAsync(string handle, CancellationToken cancellationToken);
    /// <summary>Counts an IDENTIFY about to be sent; false when the budget refuses it, and the caller must not send it.</summary>
    public bool CountIdentify();
}

internal abstract record RawEvent(long JournalSeq)
{
    /// <summary>A frame of the server. Dropped: the journal does not carry its payload, so an exchange never compares it nor captures a value of it.</summary>
    internal sealed record Frame(GatewayFrame Value, long JournalSeq, bool Dropped) : RawEvent(JournalSeq);
}
```

### Exemples

Une série, UR-017 § 3 (extrait de `Scenarios/Ur017Pins.cs`) :

```csharp
scenario.Step("3.a", "send 251 messages to pin")
    .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
    .Json($$"""{"content": "probe pin"}""")
    .Times(251)
    .CaptureEach("id", out var batch)
    .Expect(Expect.Status(200).WithBody("id", Json.Present));

scenario.Step("3.b", "pin the 251 messages: the 251st is refused")
    .ForEach(HttpMethod.Put, batch, item => ProbeRoute.From("/channels/", channel, "/messages/pins/", item))
    .Expect(Expect.Status(204))
    .ExpectLast(Expect.Status(400).Code(30003)
        .Or("30003 as a 403", Expect.Status(403).Code(30003))
        .Or("accepted: the limit is not 250", Expect.Status(204)));
```

Ce que `plan UR-017 --steps 3.a,3.b` montre de ces deux étapes :

```text
3.a  POST /channels/{channel}/messages  {"content":"probe pin","allowed_mentions":{"parse":[]}}  × 251
     send 251 messages to pin
     capture each id -> {batch[1]} … {batch[251]} (only if created)
     expect each 200
            body id = present
3.b  PUT /channels/{channel}/messages/pins/{batch[1]}  × 251 (each item: first /channels/{channel}/messages/pins/{batch[1]}, last /channels/{channel}/messages/pins/{batch[251]})
     pin the 251 messages: the 251st is refused
     expect each 204
     expect last 400, code 30003
     or     "30003 as a 403": 403, code 30003
     or     "accepted: the limit is not 250": 204
```

Une étape humaine qui garde son attendu, UR-002 § 1 (extrait de `Scenarios/Ur002BotGuild.cs`) :

```csharp
scenario.Step("1", "invite the bot to $G2: GUILD_CREATE seen, without GUILD_MEMBER_ADD for the bot")
    .NotAutomated("the invitation is an OAuth2 authorization by a human with Manage Server on $G2 (MP-04 prints the URL and waits for the GUILD_CREATE); the bot cannot join a guild by itself")
    .ExpectDispatches(bot, window => window
        .Scope(g2)
        .InOrder(Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g2)))
        .Never("GUILD_MEMBER_ADD")
        .Or("a GUILD_MEMBER_ADD of the bot follows the GUILD_CREATE", other => other.InOrder(
            Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g2)),
            Dispatch.Named("GUILD_MEMBER_ADD").Where("user.id", Json.Is(scenario.Bot))))
        .Or("a GUILD_MEMBER_ADD of the bot comes first", other => other.InOrder(
            Dispatch.Named("GUILD_MEMBER_ADD").Where("user.id", Json.Is(scenario.Bot)),
            Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g2)))));
```

Ce que `plan UR-002` montre de cette étape :

```text
1    NOT AUTOMATED: the invitation is an OAuth2 authorization by a human with Manage Server on $G2 (MP-04 prints the URL and waits for the GUILD_CREATE); the bot cannot join a guild by itself
     invite the bot to $G2: GUILD_CREATE seen, without GUILD_MEMBER_ADD for the bot
     dispatches on bot scope $G2, window 2 s of silence, 15 s at the most (intended: not evaluated until the step is automated)
       in order GUILD_CREATE where id = $G2
       never GUILD_MEMBER_ADD
       or "a GUILD_MEMBER_ADD of the bot follows the GUILD_CREATE":
         in order GUILD_CREATE where id = $G2, GUILD_MEMBER_ADD where user.id = $BOT
       or "a GUILD_MEMBER_ADD of the bot comes first":
         in order GUILD_MEMBER_ADD where user.id = $BOT, GUILD_CREATE where id = $G2
```

Une attente brute qui saute les guildes, puis un silence (exemple écrit pour cet amendement,
pas un extrait d'un scénario livré) :

```csharp
var a = scenario.RawGateway("A");

scenario.Step("3", "a valid IDENTIFY, then nothing")
    .Raw(a, exchange => exchange
        .Open().ExpectOp(10)
        .Send(Frames.Identify())                  // TokenKind.Bot, intents 1 (GUILDS)
        .ExpectDispatch("READY")
        .Expect(Frame.Quiet(TimeSpan.FromSeconds(3))));
```

Les `GUILD_CREATE` qui suivent `READY` ne font pas échouer le silence. L'`expectation` les
porte (entrée abrégée) :

```json
{"kind":"expectation","step":"3","subject":"gateway.raw","handle":"A","expected_text":"nothing for 3 s","observed_text":"nothing (skipped: GUILD_CREATE ×2)","verdict":"match","skipped":["GUILD_CREATE","GUILD_CREATE"],"evidence":[]}
```

Une attente « un dispatch quelconque » devant une frame écartée (ajout de MP-ADR-15D, d'après
`RawGatewayTests.Exchange_AnExpectationOfAnyDispatch_SkipsADispatchOfAGuildOutsideTheWhitelist_AndComparesTheNext`) :

```csharp
scenario.Step("1", "any dispatch")
    .Raw(a, exchange => exchange
        .Open().ExpectOp(10)
        .Send(Frames.Identify())
        .ExpectDispatch("READY")
        .Expect(Frame.Op(0)));
```

Après `READY`, le serveur envoie un `GUILD_UPDATE` d'une guilde hors liste blanche, puis un
`MESSAGE_CREATE` de `$G1`. Le premier est sauté sans être lu, le second est comparé (entrées
abrégées) :

```json
{"kind":"gateway.frame","step":"1","handle":"A","dir":"in","op":0,"t":"GUILD_UPDATE","s":2,"dropped":"foreign-guild"}
{"kind":"expectation","step":"1","subject":"gateway.raw","handle":"A","expected_text":"op 0","observed_text":"op 0 MESSAGE_CREATE (skipped: GUILD_UPDATE)","verdict":"match","skipped":["GUILD_UPDATE"]}
```

Deux scénarios d'un même lancement (ajout de MP-ADR-15D, d'après
`IdentifySpacingTests.Send_AnIdentifyAfterTheLastOneOfAnotherScenarioOfTheSameLaunch_WaitsForTheSpacing`) :
le dernier `IDENTIFY` du premier est parti depuis 2 s quand le second se connecte. Le journal
du second porte l'attente, avant son `IDENTIFY` :

```json
{"kind":"gateway.wait","step":"0.connect","handle":"bot","cause":"identify-spacing","wait_ms":3500}
```

### Conséquences

**Positives.**

- Le REST d'un client Gateway ne peut pas sortir de l'outil, et la garde tient en un type de
  dix lignes, sans dépendre du handler REST.
- Une procédure à répétition s'écrit en deux étapes et se relit dans `plan` ; son journal a une
  `expectation`, pas 251.
- Un scénario de protocole ne dépend pas du nombre de guildes du bot.
- UR-060 est tranché par le premier lancement, sans relance en cas de refus.
- L'`IDENTIFY` de trop n'est pas envoyé : le budget est une borne, pas un constat.
- Depuis MP-03C, deux `IDENTIFY` d'un lancement ne sont jamais à moins de 5,5 s l'un de
  l'autre, quels que soient celui qui les envoie (l'outil ou NetCord), la voie et le scénario
  (§ 5).
- Depuis MP-03C, ce que le journal n'écrit pas d'une frame n'y entre par aucun autre chemin
  de la voie brute, ni `expectation` ni `resource` (§ 6).

**Négatives et limites.**

- `Frame.Quiet` ne dit pas « aucune frame » : l'analyse doit lire `skipped`. La skill
  `discord-probe` le rappelle.
- Le repli de compression est tenté pour toute absence de frame, pas seulement pour un refus
  de `compress=uncompressed` (§ 4).
- Une attente brute qui nomme un dispatch ne le voit jamais s'il vient d'une guilde hors liste
  blanche ou d'un message privé d'un tiers : la frame est sautée, et l'attente finit sur la
  frame suivante ou sans rien (`mismatch` ou `inconclusive`). L'analyse lit `skipped` (§ 6).
- Un lancement de plusieurs scénarios peut durer jusqu'à 5,5 s de plus par scénario que ce
  que les plans annoncent : l'attente du premier `IDENTIFY` après le scénario précédent n'est
  pas dans le coût d'un plan (§ 5).
- Les dispatchs privés d'un tiers autres que `MESSAGE_CREATE` et `MESSAGE_UPDATE` gardent leur
  payload, et la voie brute peut les comparer (§ 6) : MP-03D, en cours.
- L'étape `NetCord` ne peut pas reprendre le câblage du § 2 de l'ADR tel quel (§ 1).

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Deux limites sont retirées, fermées par MP-03C :
> « l'espacement ne couvre pas les `IDENTIFY` que NetCord envoie de lui-même, et il repart de
> zéro à chaque scénario d'un même lancement », et « sur la voie brute, une frame dont le
> payload est écarté du journal peut encore être comparée, et une valeur de ce payload écrite
> dans une `expectation` ou une `resource` ». Les troisième et quatrième puces ci-dessus sont
> ce que leur correction coûte.

**Tests.** Hors ligne, dans `tests/Enx.NetCord.Testing.Probe.Tests/` : `GatewayCaptureTests`
(budget, hôte, `GUILD_CREATE` hors liste, payloads de tiers, décorateur de compression),
`GatewayHandleTests` (fenêtres, `gateway.compression`, repli zlib, `NotAutomated` non évalué),
`RawGatewayTests` (dispatchs sautés, `Quiet`, jeton invalide, espacement, `identify_refused`,
heartbeat ; depuis MP-03C : frame écartée sautée par une attente nommée et par `Frame.Op(0)`,
jamais capturée, jamais lue par l'évaluateur), `GatewayRunCommandTests` (refus sous plan + 50,
intents privilégiés), `SeriesAndSetupTests` (séries). MP-03C a ajouté `IdentifySpacingTests`
(attente dans le décorateur pour un shard suivant et pour une reconnexion, créneaux de deux
`IDENTIFY` simultanés, d'un scénario au suivant, échec de la run pendant l'attente, créneau
rendu sur annulation, complément après un départ en retard, claim et `Unclaim` du pacer,
`Connect` à deux shards) et `NetCordGuardsTests` (`RefusingRestRequestHandler` refuse toute
requête et ne garde aucun en-tête).

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Le texte finissait par « Aucun test ne nomme
> `RefusingRestRequestHandler` : MP-03C ». `NetCordGuardsTests` le fait.

**Tâches à créer.**

> **Mise à jour (MP-ADR-15D, 2026-12-06).** **MP-03C est livrée** (`ef3e110`, `4092ac5`,
> `d8a0857`, `2b18c3a`, fusion `31decbc`), ses cinq points compris ; sa ligne est gardée telle
> qu'elle a été proposée. Restent **MP-03D** (en cours) et **MP-04**.

| ID | Contenu | Agent | Dépend de |
| --- | --- | --- | --- |
| MP-03D | Étendre la règle du § 6 (payload écarté du journal, frame sautée sans être comparée ni capturée) aux autres dispatchs privés d'un tiers. En cours ; sa règle sera consignée ici une fois livrée | discord-prober | MP-03C ; avant ou avec MP-04 |
| MP-03C (livrée) | (1) Faire attendre l'espacement de 5,5 s dans le décorateur de connexion, avant de laisser partir un op 2 : il couvre alors les shards suivants d'un `Connect` et les reconnexions de NetCord ; garder l'instant du dernier `IDENTIFY` d'un scénario au suivant dans un même lancement. (2) Test hors ligne de `RefusingRestRequestHandler`. (3) Skill `discord-probe` : renvoi à cet amendement ; retirer « `doctor` ne lit pas encore `GET /gateway/bot` », qu'il lit depuis MP-01A (`DoctorCommand.CheckGatewayAsync`). (4) Voie brute : ne jamais comparer ni capturer une frame dont le payload est écarté ; la sauter et la lister dans `skipped` (§ 6). (5) XML doc de `Frame.Quiet` (`Model/GatewayModel.cs`) : « No frame and no closing » contredit le saut des dispatchs non nommés (§ 3) | discord-prober | MP-03 ; avant UR-044 (MP-04) |

**Tâches impactées.**

- **MP-04** : l'étape `NetCord` suit les deux contraintes du § 1. Les étapes `Human` remplacent
  le déclencheur des étapes « intended » sans toucher à leur attendu (§ 2). La règle des
  payloads de tiers est étendue aux autres dispatchs privés par MP-03D, avant ou avec MP-04
  (§ 6). UR-044, premier scénario à plusieurs shards, n'attend plus rien de l'espacement : il
  retient les shards suivants depuis MP-03C (§ 5).
- **MP-RUN-03** : la `expectation` `gateway.compression` du premier `run` est la preuve
  d'UR-060 ; elle se lit en premier.
- **MP-03B** : `doctor` affiche déjà `remaining` et `max_concurrency` ; il lui reste les
  intents privilégiés et le shard de chaque guilde.

**Parité.** Aucune ligne concernée, aucune matrice modifiée : l'outil ne change pas le fake.

### Points utilisateur

À reporter par l'orchestrateur dans `docs/user-review.md`. Les décisions sont déjà livrées et
relues, et aucune n'affaiblit un garde-fou de l'ADR. Le dernier point n'est pas une décision :
c'est un défaut du code livré, corrigé depuis.

> **Mise à jour (MP-ADR-15D, 2026-12-06).** Les cinq décisions sont reportées sous **UR-068**,
> qui reste ouvert. Le dernier point est reporté sous **UR-069**, traité le 2026-12-06 : MP-03C
> l'a corrigé. Deux puces sont retouchées : l'espacement, qui ne vaut plus par scénario, et le
> défaut de la voie brute, qui disait « à corriger (MP-03C (4)) ».

- **Les attentes de la voie brute sautent les dispatchs qu'elles ne nomment pas** (`décision`) :
  `READY`, `RESUMED`, les autres opcodes et les closes ne sont jamais sautés ; les dispatchs
  sautés sont listés (`skipped`). Alternative écartée : comparer strictement, donc énumérer
  dans chaque scénario les guildes du bot. À revoir si un point doit observer « aucun dispatch ».
- **Repli zlib automatique quand `compress=uncompressed` ne donne aucune frame** (`décision`) :
  consigné par une `observation` et un `mismatch` de `gateway.compression`. Alternative
  écartée : arrêter et faire relancer.
- **Espacement global des `IDENTIFY`, 5,5 s** (`décision`) : plus lent que la règle par groupe
  de Discord quand `max_concurrency` dépasse 1, jamais moins prudent. Depuis MP-03C, il vaut
  pour tout le lancement, d'un scénario au suivant, et pour les `IDENTIFY` que NetCord envoie
  de lui-même (§ 5).
- **Le `client.Rest` d'un client Gateway de la sonde refuse tout** (`décision`) : à la place du
  handler partagé du texte initial. L'étape `NetCord` de MP-04 aura son propre `RestClient`.
- **Une URI Gateway refusée arrête la run** (`décision`) : au lieu d'une étape `inconclusive`.
- **Voie brute : un payload écarté du journal pouvait y entrer par une attente** (`info`,
  UR-069, corrigé) : une attente brute comparait une frame d'une guilde hors liste blanche ou
  un message privé d'un tiers, et écrivait la valeur lue dans une `expectation` ou une
  `resource`. Le § 5 de l'ADR veut ces payloads hors du journal. Aucun scénario livré n'y
  était exposé : UR-039 ne demande pas `DIRECT_MESSAGES` et ne nomme aucun dispatch de guilde
  (ses attentes ne nomment que `READY`, `RESUMED`, des opcodes et des closes, et ses `Capture`
  ne lisent que `READY`). Corrigé par MP-03C : une telle frame est toujours sautée, jamais
  comparée ni capturée (§ 6). Reste l'extension aux autres dispatchs privés d'un tiers
  (MP-03D).
