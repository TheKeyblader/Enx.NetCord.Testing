# Enx.NetCord.Testing

Bibliothèque .NET qui permet d'**écrire des tests unitaires et d'intégration pour des bots
[NetCord](https://github.com/NetCordDev/NetCord)** sans contacter Discord : un « faux Discord »
**en mémoire, dans le processus de test**, branché sur les points d'extension officiels de NetCord
(REST, Gateway, interactions), avec un état cohérent (ce qu'on crée par POST se relit par GET et
déclenche les events Gateway correspondants) et des assertions orientées Discord.

Inspirations (références opencode `fauxcord` et `shardix`) :

- **fauxcord** : mock Discord *stateful* (REST v10 + Gateway), API de contrôle de test, codes
  d'erreur Discord, suivi de dérive de spec et matrice de couverture.
- **shardix `@shardix/testing`** : ergonomie côté développeur (`createTestingApplication`,
  `mockInteraction`, `executeInteraction` → réponse inspectable).

À lire avant toute tâche : `docs/vision.md`, `docs/architecture.md`, `docs/parity/README.md`,
`docs/roadmap.md`, les ADR de `docs/adr/`, `docs/technical/README.md` et le fichier
`docs/technical/<domaine>.md` du domaine de la tâche.

## Langue

- Échanges avec l'utilisateur, docs `docs/**`, roadmap, ADR : **français**.
- Code, identifiants, commentaires, XML docs, messages d'exception/log, noms de tests,
  messages de commit (Conventional Commits) : **anglais**.

## Autonomie et points utilisateur

Les agents travaillent en **grande autonomie** : ils tranchent, documentent et continuent, au
lieu d'interrompre l'utilisateur. Ce qui mérite son regard est **consigné dans
[`docs/user-review.md`](docs/user-review.md)**, qu'il traite à son rythme.

- **Par défaut, décider** : choisir l'option la plus cohérente avec `docs/vision.md`, les ADR et
  le comportement réel de Discord, la documenter (ADR pour une décision d'architecture,
  `docs/technical/` ou section « Décisions » du rapport sinon), puis ajouter un point dans
  `docs/user-review.md` si l'utilisateur pourrait vouloir la revoir (API publique, périmètre,
  compromis coût/qualité, contradiction spec ↔ NetCord). Une décision révisable ne bloque
  jamais la tâche.
- **Tests manuels à faire** : quand un comportement du fake repose sur une hypothèse non
  vérifiable hors ligne (spec ou docs muettes ou contradictoires, comportement seulement
  rapporté par des tiers, ordre d'events, code d'erreur exact), implémenter l'hypothèse la
  plus probable, puis consigner dans `docs/user-review.md` le test manuel qui permettrait de
  la confirmer contre le vrai Discord (procédure, résultat attendu, lignes de parité et tests
  concernés). Le statut de parité reste 🟡 avec une note « à confirmer (UR-NNN) » tant que
  le point n'est pas tranché, sauf si les sources officielles suffisent.
- **Poser une question** (outil `question`) **seulement** avant une action irréversible ou
  externe (publication NuGet, `git push`, suppression de données hors du dépôt,
  `worktree_remove` forcé), ou si **aucune** option raisonnable ne permet de continuer sans
  risque de travail jeté en masse. Dans le doute, consigner plutôt que demander.
- **Jamais d'appel au vrai Discord par un agent** : l'outil de sonde
  (`tools/Enx.NetCord.Testing.Probe`, [ADR 0015](docs/adr/0015-real-discord-probe-tool.md))
  n'est lancé (`run`, `sweep`, `doctor`, `configure`) que par l'utilisateur, hors d'OpenCode ;
  les agents n'utilisent que `list`, `plan` et `report`. Aucun agent ne demande ni n'affiche
  un jeton.
- **Qui écrit le fichier** : l'orchestrateur, sur `main`, comme la roadmap. Les sous-agents
  listent leurs points dans la section « Points utilisateur » de leur rapport (format du
  fichier) ; l'orchestrateur les reporte et attribue les IDs `UR-NNN`.
- Quand l'utilisateur répond à un point (dans le fichier ou en session), l'orchestrateur le
  passe en « Traité », crée les tâches qui en découlent et fait corriger parité et tests.

## Stack

- Cible .NET **10** (`net10.0`), compilée par le SDK **11** (`global.json`), C# `latest`,
  `Nullable` + `ImplicitUsings` activés, `EnforceCodeStyleInBuild` et `TreatWarningsAsErrors` sur
  tous les projets.
- Dépendances runtime autorisées : `NetCord`, `NetCord.Services`, `NetCord.Hosting*`,
  `Microsoft.Extensions.*`. Rien d'autre sans ADR, `tools/` compris (l'outil de sonde :
  `NetCord` et trois paquets `Microsoft.Extensions.Configuration*`, ADR 0015 § 1).
- Compatible **Native AOT / trimming** comme NetCord (`IsAotCompatible=true`) : pas de
  réflexion non annotée, sérialisation `System.Text.Json` source-generated obligatoire. Pour
  ses réponses JSON, le fake sérialise des DTO internes conformes à la spec Discord avec
  `FakeDiscordJsonContext` dans `Serialization/` ; réserver les `NetCord.JsonModels` aux API
  NetCord qui les exigent ([ADR 0006](docs/adr/0006-wire-serialization.md)).
- Tests de la lib : **xUnit v3** (à confirmer dans l'ADR 0002) ; la lib publiée doit rester
  **agnostique du framework de test** (pas de dépendance xUnit/NUnit/MSTest dans `src/`).
- Gestion centralisée des versions : `Directory.Packages.props`, `Directory.Build.props`,
  solution `.slnx`.

## Arborescence cible

```
src/
  Enx.NetCord.Testing/                 # cœur : FakeDiscord (état), REST fake, Gateway fake, builders, assertions
  Enx.NetCord.Testing.Services/        # harnais pour NetCord.Services (slash/user/message commands, components, modals, text commands)
  Enx.NetCord.Testing.Hosting/         # intégration Generic Host / ASP.NET Core (HTTP interactions signées)
tests/
  Enx.NetCord.Testing.Tests/           # tests de la lib (un dossier par domaine : Rest/, Gateway/, Interactions/…)
  Enx.NetCord.Testing.Conformance/     # tests de conformité : NetCord réel ↔ fake, pilotés par docs/parity
  Enx.NetCord.Testing.Probe.Tests/     # tests hors ligne de l'outil de sonde
tools/
  generate-route-inventory.py          # inventaire des routes depuis la spec épinglée (rest-implementer)
  Enx.NetCord.Testing.Probe/           # outil de sonde contre le VRAI Discord (ADR 0015, discord-prober) ; jamais exécuté par la CI ni par un agent
samples/
  SampleBot/ + SampleBot.Tests/        # exemple de bot NetCord et de ses tests (documentation vivante)
docs/
  vision.md  architecture.md  user-review.md  models.md
  roadmap.md    # ce qui reste à faire ; roadmap-done.md : ce qui est fait
  adr/          # décisions, figées une fois acceptées (ADR 0016)
  technical/    # conception interne telle que livrée, un fichier par domaine, vivant (ADR 0016)
  parity/  guides/
.opencode/  agents/  commands/  skills/
```

## Commandes

```bash
dotnet tool restore                          # une fois par clone ou worktree : installe CSharpier
dotnet build -c Release                      # compile et contrôle le style et les analyseurs (warning = erreur)
dotnet test                                  # toute la solution
dotnet test --filter "FullyQualifiedName~Rest"   # un domaine
dotnet tool run csharpier format .           # met en page (à lancer avant de commiter)
dotnet tool run csharpier check .            # contrôle de format : mise en page
dotnet pack -c Release                       # vérifie le packaging (ne jamais push)
```

- **CSharpier décide seul de la mise en page** du C# et du XML MSBuild (`csproj`, `props`, `slnx`) :
  ne retouche pas sa sortie à la main. Version dans `dotnet-tools.json`, largeur (140) dans
  `.editorconfig` (`max_line_length`). Il ignore de lui-même `*.g.cs`, `obj/` et ce que `.gitignore`
  exclut.
- **Ne lance pas `dotnet format style` ni `dotnet format analyzers` pour contrôler** : le build signale
  déjà les mêmes règles (`EnforceCodeStyleInBuild`), et ces deux commandes coûtent plus d'une minute.
  La CI les garde comme filet. Jamais `dotnet format` sans sous-commande : ses règles d'espaces
  contredisent CSharpier.
- `dotnet csharpier …` est équivalent, mais la liste blanche du shell (`opencode.jsonc`) ne connaît
  que la forme `dotnet tool …`.
- `git blame` sans le commit de reformatage : `git config blame.ignoreRevsFile .git-blame-ignore-revs`
  (une fois par clone). Un futur reformatage de tout le dépôt y ajoute son SHA, pas la mise en page
  d'un lot.

## Principes d'architecture (résumé, détail dans `docs/architecture.md`)

1. **Brancher, ne pas forker** : on n'intercepte NetCord **que** via ses seams publics —
   `RestClientConfiguration.RequestHandler` (`IRestRequestHandler`),
   `GatewayClientConfiguration.WebSocketConnectionProvider` (`IWebSocketConnectionProvider`),
   `Hostname`, `Interaction.CreateFromJson(...)` + `InteractionResponseDelegate`,
   `NetCord.JsonModels.*` (publics). Pas de réflexion sur l'interne NetCord.
2. **Un seul état** (`FakeDiscordState`) partagé par REST, Gateway et interactions ; les
   mutations REST produisent les dispatchs Gateway que Discord enverrait.
3. **Fidélité Discord** : formes JSON, codes HTTP, `code` d'erreur JSON (`10003 Unknown Channel`,
   `50035 Invalid Form Body`…), en-têtes de rate limit, Snowflakes. La référence est
   `discord-api-spec` + `discord-api-docs`, pas ce que NetCord « accepte » ; une observation
   datée du vrai Discord (outil de sonde ou procédure manuelle, « Réponse » d'un point de
   `docs/user-review.md`) tranche ce qu'elles laissent ouvert et l'emporte si elle les
   contredit (`docs/parity/README.md`, UR-061).
4. **Déterminisme** : horloge (`TimeProvider`) et générateur de Snowflakes injectables,
   aucun `Task.Delay` réel, aucun réseau.
5. **API de test lisible** : façon shardix — `await using var discord = FakeDiscord.Create(...)`,
   builders fluents (`discord.Guild("g").TextChannel("general")`), `ExecuteSlashCommandAsync(...)`
   retournant une réponse inspectable, `discord.Recorded.Requests`, assertions dédiées.

## Conventions de code

- `public` minimal ; tout le reste `internal` (+ `InternalsVisibleTo` vers les tests).
- XML doc sur **toute** API publique (`GenerateDocumentationFile`, CS1591 en erreur dans `src/`).
- `async` partout, suffixe `Async`, `CancellationToken` en dernier paramètre, `ConfigureAwait(false)`
  dans `src/`.
- Pas de `Thread.Sleep`/`Task.Delay` réels ; utiliser `TimeProvider`.
- Un endpoint REST fake = un handler dans `src/Enx.NetCord.Testing/Rest/Routes/<Domaine>/`,
  enregistré dans la table de routes ; voir la skill `fake-rest-endpoint`.
- Un event Gateway = une méthode de dispatch dans `Gateway/Dispatch/` ; voir la skill
  `fake-gateway-event`.
- Erreurs Discord : passer par l'helper central (`DiscordError.UnknownChannel()`, etc.),
  jamais de JSON d'erreur écrit à la main.
- Tests : nom `Method_Scenario_Expected`, cas nominal **+** 404/`Unknown *`, 401/403
  (auth/permissions si modélisées) **+** validation (`50035`).

## Parité Discord (obligatoire)

La parité est suivie dans `docs/parity/` (méthodo : `docs/parity/README.md`).

- **Toute PR qui ajoute/modifie un comportement fake met à jour la ligne correspondante**
  des matrices (`rest.md`, `gateway.md`, `interactions.md`, `errors.md`) : statut `Fake`,
  `Tests`, et une note si l'implémentation est partielle.
- Statuts : ⬜ à faire · 🟡 partiel · ✅ fait (implémenté **et** testé) · ➖ hors périmètre
  (NetCord n'expose pas la route, ou justification écrite) · ⛔ bloqué (raison obligatoire).
- `docs/parity/sources.md` épingle les commits de NetCord / discord-api-spec / discord-api-docs
  de la dernière synchro. `/parity/sync` les met à jour et liste la dérive.
- Ne jamais marquer ✅ sans test ; ne jamais marquer ➖ « par flemme » (même politique que
  `spec/skip.ts` de fauxcord : justification vérifiable obligatoire).

## ADR et documentation technique

Règles d'UR-075, fixées par l'[ADR 0016](docs/adr/0016-documentation-governance.md) ; rôle de
chaque document dans [`docs/technical/README.md`](docs/technical/README.md).

- **Une ADR porte une décision** (contexte, options, décision, API publique, conséquences),
  ~300 lignes au plus ; un amendement, ~80 lignes, décision seulement
  ([modèle](docs/adr/0000-template.md)).
- **Une ADR acceptée est figée** : seuls « Statut » et « Remplacée par » changent. Une nouvelle
  décision = une nouvelle ADR (qui remplace) ou un amendement. Jamais de mise à jour pour
  décrire le code livré ni pour reporter une sonde.
- **Le « comment » va dans `docs/technical/<domaine>.md`** : modèle et signatures internes,
  ordre de validation, messages exacts, tableaux d'hypothèses et d'observations (renvoi à
  UR-NNN), consignes « à implémenter (ID) ». Tenu par l'implementer du domaine **dans la même
  tâche que le code**, réécrit en place, sans historique ni numéros de ligne.
- Un écart code ↔ ADR qui ne change pas la décision se note dans `docs/technical/` ; s'il la
  change, l'implementer le signale dans « Tâches à créer » pour l'`architect`.
- Observations du vrai Discord : `docs/user-review.md`, matrices de parité et `docs/technical/`.
- `docs/architecture.md` donne la vue d'ensemble et renvoie aux ADR et à `docs/technical/` ; les
  skills donnent la recette et renvoient à `docs/technical/` au lieu de recopier.

## Travail multi-agents

Agents (`.opencode/agents/`) :

| Agent | Rôle | Écrit dans |
| --- | --- | --- |
| `orchestrator` (primaire, défaut) | planifie, découpe, délègue, intègre, tient la roadmap | `docs/roadmap.md`, `docs/roadmap-done.md` |
| `architect` | conçoit l'API publique et les seams, rédige les ADR (courtes, décision seulement) | `docs/adr/**`, `docs/architecture.md`, `docs/technical/**` (consignes « à implémenter » d'une ADR nouvelle seulement, et `hosting.md` à sa création) |
| `parity-auditor` | compare NetCord ↔ spec/docs Discord ↔ fake, met à jour les matrices | `docs/parity/**` |
| `rest-implementer` | endpoints REST fake + état, seed, journal, assertions | `src/**/{Rest,State,Seed,Recording,Serialization,Assertions}/**`, `FakeDiscord*.cs`, `tools/*.py`, tests associés (dont `Architecture/`, `Interactions/` quand l'état change), skill `fake-rest-endpoint`, `docs/technical/{rest-pipeline,rest-validation,state,assertions}.md` |
| `gateway-implementer` | faux WebSocket, handshake, dispatchs | `src/**/Gateway/**`, `State/**`, `Recording/**`, `Rest/Routes/Gateway/**` + `Rest/{RestRoutes,DiscordError}.cs`, `FakeDiscord*.cs`, tests associés, `gateway.md`/`rest.md`, skill `fake-gateway-event`, `docs/technical/{gateway,state}.md` |
| `interactions-implementer` | builders d'interactions, réponses, harnais Services/Hosting | `src/**/Interactions/**`, `Rest/Routes/{Interactions,Webhooks}/**` + `Rest/{RestRoutes,DiscordError}.cs`, `State/**`, `Recording/**`, `src/Enx.NetCord.Testing.Services/**`, `src/Enx.NetCord.Testing.Hosting/**`, tests associés (dont `Architecture/`, `Conformance/Rest/`), `interactions.md`/`rest.md`, skill `fake-interaction`, `docs/technical/{interactions,services,hosting,state}.md` |
| `test-engineer` | tests de conformité, samples, couverture | `tests/**` (sauf `Enx.NetCord.Testing.Probe.Tests/`), `samples/**` |
| `reviewer` | relecture read-only, vérifie parité + conventions ; verdict `APPROVE` / `CHANGES_REQUESTED` / `BLOCKED` | (rien) |
| `parity-status` | tableau de bord de parité (`/parity/status`), lecture seule | (rien) |
| `docs-writer` | README, guides, XML docs manquantes | `README.md`, `docs/guides/**` |
| `discord-prober` | outil de sonde contre le vrai Discord (ADR 0015) : scénarios des points `test-manuel`, analyse des journaux ; ne lance jamais l'outil | `tools/Enx.NetCord.Testing.Probe/**`, `tests/Enx.NetCord.Testing.Probe.Tests/**`, skill `discord-probe`, `docs/technical/probe.md` (+ `.slnx`, `Directory.Packages.props` pour ses projets) |

Modèles affectés à chaque agent : voir `docs/models.md` (comparatif et sources dans ce fichier).
Ne jamais choisir un modèle du provider `opencode` (Zen, payé au token) : abonnements uniquement
(`claude-agent`, `opencode-go`). Le provider `openai` n'est plus disponible (2026-11-28).

Règles de coordination :

1. **La roadmap est le tableau de bord** : chaque tâche a un ID (`M1-REST-03`…).
   **Seul l'orchestrateur l'écrit**, sur `main` : `[~]` avec le nom de l'agent quand il
   délègue, `[x]` + lien commit/fichiers après fusion, en déplaçant alors la ligne de
   `docs/roadmap.md` (reste à faire) vers `docs/roadmap-done.md` (fait), sous le même jalon.
   Les sous-agents ne modifient aucun des deux et listent les suites dans leur rapport
   (« Tâches à créer » : ID proposé, agent, dépendances).
2. **Pas deux implementers sur les mêmes fichiers** : l'orchestrateur découpe par domaine
   (une ligne de matrice ou un dossier `Routes/<Domaine>`) ; un changement transverse
   (`State/`, table de routes, `FakeDiscord` public) passe d'abord par l'`architect`.
3. **Un worktree OpenCode par tâche** qui écrit dans le dépôt, créé par l'orchestrateur
   (`tools.opencode.worktree_create`) ; l'orchestrateur reste sur `main`, fusionne et supprime
   le worktree. Voir « Worktrees » ci-dessous.
4. Chaque sous-agent termine par un **rapport** : fichiers touchés, lignes de parité modifiées,
   fichier `docs/technical/` mis à jour,
   commandes lancées + résultat (`dotnet build`, `dotnet test` et `csharpier check`, cf.
   « Commandes »), décisions prises,
   skill mise à jour, tâches à créer, **points utilisateur** (décisions à revoir, tests
   manuels à faire ; « aucun » sinon).
5. « Fini » = build sans warning + tests verts + matrices à jour + fichier
   `docs/technical/<domaine>.md` à jour + XML docs + skill à jour si une convention nouvelle est
   apparue + `reviewer` `APPROVE` (un `BLOCKED` n'en est pas un). Transition : un fichier
   technique qui existe est mis à jour ; seul `docs/technical/hosting.md` n'existe pas encore : il
   est créé par l'`architect` avec l'ADR de M5-ADR-10. D'ici là, un implementer qui toucherait
   au Hosting ne le crée pas ; son rapport porte « fichier technique pas encore créé
   (`hosting.md`) » et met ce qu'il faudrait y reporter dans « Tâches à créer ».
6. **Permissions** : chaque agent n'édite que son périmètre (`permissions` de son fichier). On
   écrit avec `edit`/`write` ; un refus signale un fichier hors périmètre : ne jamais le
   contourner par le shell (`cat >`, `python3`, `sed -i`), mais s'arrêter et le signaler dans
   le rapport. Le shell est en liste blanche (`opencode.jsonc`) : une commande par appel,
   sans `;`/`&&`, chaque maillon d'un pipe autorisé.

### Worktrees (sous-agents)

Quand ton prompt indique un worktree (`Worktree : <directory>`, branche `feat/<ID>` que
l'orchestrateur a créée : `worktree_create` part d'une HEAD détachée) :

1. **Avant toute autre action**, déplace ta session dans un appel `execute` **seul** :
   `await tools.opencode.session.move({ directory: "<directory>" })` (sans `sessionID` : la
   session courante). Le déplacement s'applique à la frontière suivante : ne lance rien qui
   dépende du dossier dans le même appel.
2. Vérifie ensuite avec `pwd` et `git branch --show-current` que tu es dans le worktree et sur
   la branche attendue. Sinon, arrête-toi et signale-le dans ton rapport, sans rien écrire.
3. Si la tâche touche du code, lance `dotnet tool restore` une fois : un nouveau worktree n'a pas
   encore CSharpier.
4. Travaille, builde, teste et **commite** dans le worktree (Conventional Commits, ID de tâche).
   N'écris jamais dans le checkout principal, ne fusionne pas, ne supprime pas le worktree :
   c'est le rôle de l'orchestrateur.
5. Le rapport final indique le worktree, la branche et les commits créés.

Sans worktree indiqué alors que la tâche écrit dans le dépôt, demande-le à l'orchestrateur
dans ton rapport plutôt que d'écrire dans le checkout principal.

Commandes (`.opencode/commands/`) : `/next`, `/implement <ID|endpoint|event>`,
`/parity/audit [domaine]`, `/parity/sync`, `/parity/status`, `/adr <sujet>`, `/review`,
`/bootstrap`, `/probe/write <UR-NNN…>`, `/probe/analyze <UR-NNN> <journal>`.

Skills (`.opencode/skills/`) : `netcord-seams`, `discord-parity`, `fake-rest-endpoint`,
`fake-gateway-event`, `fake-interaction`, `dotnet-test-conventions`, `discord-probe`.

## Gotchas connus (à compléter au fil de l'eau)

- NetCord appelle les routes **sans** préfixe `/api/v10` dans `SendRequestAsync` mais le
  `HttpRequestMessage` final contient `https://{Hostname}/api/v{N}/...` : router sur le chemin
  **après** `/api/v{N}`, en décodant `%40me` → `@me`.
- Snowflakes 64 bits : toujours `ulong`, sérialisés en **chaîne** JSON.
- Le rôle `@everyone` a l'ID de la guilde (comportement Discord, cf. fauxcord).
- Les réponses d'interaction passent par `POST /interactions/{id}/{token}/callback` (REST) ;
  les followups par `/webhooks/{application_id}/{token}`. Le fake doit relier les deux à
  l'interaction d'origine.
- Gateway : l'auth se fait dans `IDENTIFY`, pas via en-tête. NetCord active zstd/zlib par
  défaut : le fake force `Compression = new UncompressedGatewayCompression()` dans la
  configuration qu'il fournit, mais doit aussi tolérer le paramètre `compress=` dans l'URL.
- `RestClient` construit `https://{Hostname}/api/v{N}{route}{query}` (`RestClient.cs`) :
  `Hostname` sert seulement à reconnaître les requêtes ; aucune requête ne sort, tout passe
  par l'`IRestRequestHandler` fake.
- HTTP interactions (NetCord.Hosting.AspNetCore) vérifient une signature Ed25519
  (`X-Signature-Ed25519` + `X-Signature-Timestamp`, via `HttpEventValidator` → libsodium
  natif) : le fake signe avec sa propre paire de clés et injecte la clé publique dans
  `IDiscordOptions.PublicKey`. Le moyen de signer (libsodium P/Invoke vs implémentation
  managée) est à trancher par ADR (cf. `docs/roadmap.md` M5).
