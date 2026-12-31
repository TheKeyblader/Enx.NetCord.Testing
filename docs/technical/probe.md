# Outil de sonde — conception interne

> Décisions et règles de sûreté : [ADR 0015](../adr/0015-real-discord-probe-tool.md) et son
> [amendement 15C](../adr/0015-real-discord-probe-tool.md#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée).
> Ce fichier décrit **comment l'outil est fait** (`tools/Enx.NetCord.Testing.Probe/`) et ce qui
> reste à faire. Recette d'un scénario et d'une analyse : skill `discord-probe`. Règles
> d'écriture : [`README.md`](README.md). Tenu par `discord-prober` dans la même tâche que le code.

L'outil déroule les points `test-manuel` de `docs/user-review.md` contre le vrai Discord. Tout y
est `internal`. Un agent n'utilise que `list`, `plan` et `report` ; `run`, `sweep`, `doctor` et
`configure` sont lancés par l'utilisateur, hors d'OpenCode (ADR 0015, § 6, § 7 et § 9).

## Projet et dossiers

Console `net10.0`, dans la solution (dossier `/tools/`), `TreatWarningsAsErrors`, `IsPackable`
faux, `UserSecretsId` fixe (`enx-netcord-testing-probe`). Quatre paquets : `NetCord` et
`Microsoft.Extensions.Configuration{,.UserSecrets,.EnvironmentVariables}` (ADR 0015, § 1). La
cible MSBuild `ProbeSourceRevision` ajoute le commit à la version (`-dirty` si l'arbre est
modifié) ; le journal la porte.

| Dossier | Rôle | Types principaux |
| --- | --- | --- |
| `Program.cs` | composition : seul fichier, avec `Live/`, qui nomme la fabrique | — |
| `Cli/` | ligne de commande, dispatch, codes de sortie, services injectés | `CommandLine`, `ProbeApp`, `ProbeServices`, `IProbeConsole`, `IProbeSession`, `IConfigurationStore`, `ProbeRefusalException` |
| `Commands/` | une classe par commande, contrôles avant exécution | `OfflineCommands`, `RunCommand`, `DoctorCommand`, `SweepCommand`, `ConfigureCommand`, `Preflight`, `GatewayPreflight` |
| `Configuration/` | IDs et liste blanche, jamais de jeton | `ProbeConfiguration` |
| `Live/` | **seule** fabrique des transports réels et des sources de configuration | `LiveSession`, `LiveConfigurationStore`, `SessionGuard` |
| `Model/` | vocabulaire des scénarios : le plan comme données | `ScenarioBuilder`, `StepBuilder`, `Ref`, `SecretRef`, `ProbeRoute`, `ProbeJson`, `ProbeText`, `HumanCompletion`, `NetCordCall`, `ProbeFile`, `RestExpectation`, `ProbePlan`, `GatewayHandle`, `RawGatewayHandle`, `GatewayScope`, `RefList`, `Cost`, `Verdict` |
| `Plan/` | rendu de `plan`, empreinte, coûts | `PlanRenderer`, `RequestDefaults`, `CostAnalyzer` |
| `Rest/` | transport REST gardé | `ProbeHttpHandler`, `HandlerRestTransport`, `TargetPolicy`, `RestRuntime`, `ProbeCredentials`, `InvalidResponseBudget`, `NetCordRequestHandler`, `IProbeNetCordRest` |
| `Gateways/` | capture Gateway, gardes, budget et espacement des `IDENTIFY` | `GatewayRuntime`, `IdentifyPacer`, `GatewayHostPolicy`, `HandleCapture`, `CapturingWebSocketConnection`, `CapturingGatewayCompression`, `RawGatewayConnection`, `GatewayFramePrivacy`, `GatewayJournal`, `RefusingRestRequestHandler`, `HandleLogger` |
| `Execution/` | exécution d'un plan | `ScenarioRunner`, `RunState`, `RequestFactory`, `HumanStepRunner`, `NetCordStep`, `ExpectationEvaluator`, `JsonPath`, `GatewaySession`, `DispatchEvaluator`, `FrameEvaluator` |
| `Journal/` | JSONL, masquage, résumé | `JournalWriter`, `Redactor`, `ThirdPartyFilter`, `BodySanitizer`, `SummaryWriter`, `UserScrubber`, `UndoList`, `LogLocator` |
| `Scenarios/` | un fichier par point UR, catalogue écrit à la main | `IProbeScenario`, `ScenarioCatalog`, `UrNNN<Sujet>` |

Scénarios livrés : UR-001, UR-002, UR-003, UR-004, UR-005, UR-008, UR-009, UR-010, UR-011, UR-014, UR-016, UR-017,
UR-019, UR-023, UR-024, UR-025, UR-027, UR-028, UR-030, UR-033, UR-039, UR-041, UR-042, UR-043, UR-044,
UR-048, UR-049, UR-051, UR-052 (qui porte aussi UR-053), UR-077, UR-078, UR-079, UR-080,
UR-081, UR-088, UR-089, UR-092, UR-125 (qui porte aussi UR-126, UR-127 et UR-139), UR-128, UR-135 (qui porte aussi le
point (7) d'UR-125), UR-144, UR-145 (qui porte les cas 1 et 2 d'UR-152), UR-150 (qui porte aussi UR-151),
UR-153, UR-161, UR-162, UR-163, UR-176, UR-192, UR-193, UR-194, UR-204, UR-205 (qui porte aussi
UR-221), UR-206, UR-207, UR-208, UR-209, UR-210, UR-212, UR-213, UR-214, UR-215, UR-216, UR-223,
UR-225, UR-226, UR-228, UR-231, UR-104, UR-230, UR-233.

## Commandes

`CommandLine.Parse` rend un `ProbeArgs` ou un message d'erreur ; `ProbeApp.RunAsync` appelle la
commande et traduit les exceptions en code de sortie (`ExitCodes`).

| Commande | Classe | Session réelle |
| --- | --- | --- |
| `list` | `OfflineCommands.List` | non |
| `plan <UR-NNN> [--steps 1,3]` | `OfflineCommands.Plan` | non |
| `report <journal.jsonl>` | `OfflineCommands.Report` (réécrit le `.md` voisin) | non |
| `configure` | `ConfigureCommand` (`IConfigurationStore`) | fichier user-secrets, sans réseau ni jeton |
| `doctor` | `DoctorCommand` | oui |
| `run <UR-NNN>… [--steps …] [--out <dossier>] [--dry-run]` | `RunCommand` | oui, sauf `--dry-run` (rend les plans) |
| `sweep` | `SweepCommand` | oui |

- **Ligne de commande stricte** : nom de commande comparé avec la casse ; option inconnue,
  répétée ou sans valeur, argument en trop ⇒ usage et code 2. `plan` prend exactement un ID
  `UR-NNN` ; `run` refuse un ID répété, et `--steps` avec plusieurs scénarios.
- **Codes de sortie** : 0 allée au bout, écarts compris ; 1 interrompue (`ProbeAbortException`,
  `RedactionFailureException`, annulation, exception imprévue) ; 2 refus
  (`ProbeRefusalException`, `ProbeConfigurationException`, erreur de plan `ScenarioException`,
  ligne de commande).
- Toute ligne et toute consigne de saisie de toute commande passent par `GuardedConsole`, que
  `ProbeServices.Console` pose autour de la console reçue : balayage du `Redactor` de la session
  quand il y en a une, puis fusible (« Journal », « Masquage »). Un code 0 devient 1 quand une
  ligne a été retenue.
- `list`, `plan` et `report` ne lisent ni configuration ni jeton : `plan` affiche les alias
  (`$G1`, `{channel}`).

## Fabrique unique et garde de session

`Live/LiveSession.cs` est le seul fichier qui nomme `HttpClient`, `SocketsHttpHandler`,
`ClientWebSocket`, `WebSocketConnectionProvider`, `GatewayClient`, `ShardedGatewayClient`, `RestClient`
(construction) et les implémentations d'`IProbeNetCordRest`,
`BotToken`, les compressions de NetCord, `ConfigurationBuilder`, `AddUserSecrets`,
`AddEnvironmentVariables` et `ReadKey` (ADR 0015, § 7, garde 6).

- Trois entrées : `LiveConfigurationStore.Load`, `LiveConfigurationStore.Save` et
  `LiveSession.OpenAsync`. Chacune commence par `SessionGuard.Require`, qui lève
  `ProbeRefusalException` si `OPENCODE_SESSION_ID` est défini ou si l'entrée standard est
  redirigée. `SessionGuard.Evaluate` est la décision pure, testée hors ligne.
- `OpenAsync` charge la configuration, lit le jeton sans écho (`ReadSecret` ; un texte de moins
  de 20 caractères ou avec une espace est refusé), puis construit `Redactor`,
  `ProbeCredentials` (qui inscrit le jeton au registre), `TargetPolicy`, `RestRuntime`, le
  `HttpClient` au-dessus de `ProbeHttpHandler` (sans redirection automatique, sans cookies, sans
  délai global) et `LiveGatewayTransports`. Le jeton du second bot n'est demandé que si
  `SessionRequest.NeedsSecondBot`.
- `LiveGatewayTransports` (`IProbeGatewayTransports`) construit les clients NetCord et le
  `RawClientSocket` (`IRawSocket`) ; il est créé une fois, après la garde.
- `LiveNetCordRest` (`IProbeNetCordRest`) construit, pour chaque étape `NetCord`, un `RestClient`
  **sans jeton** dont le seul `RequestHandler` est celui reçu : rien ne sort sans le transport de
  l'outil. Ses deux classes (dont l'appel d'une ligne à `SendInteractionResponseAsync`) ne sont pas
  exécutées par les tests hors ligne.
- Le reste du code ne reçoit que des interfaces : `IProbeSession`, `IProbeRestTransport`,
  `IProbeGatewayTransports`, `IProbeNetCordRest`, `IRawSocket`, `IGatewayClientHandle`,
  `IConfigurationStore`.
- `LiveSessionIsolationTests` lit les sources (commentaires et chaînes blanchis) : noms de
  transports et de sources de configuration présents dans ce seul fichier ; fabrique nommée
  seulement par ce fichier et `Program.cs` ; les trois entrées commencent par la garde, aucun
  transport n'est construit avant elle ; le projet de tests et les fichiers MSBuild ne nomment
  ni transport, ni source, ni fabrique ; le décorateur enveloppe un provider reçu et n'en
  construit pas.

## Configuration

`ProbeConfiguration.FromPairs` reçoit des paires `Section:Clé` (user-secrets, puis variables
`ENX_PROBE_*`, qui l'emportent). Clés : tableau de l'ADR 0015, § 6 ; `KnownKeys` liste celles
que `configure` demande. `Channels:Media` (salon media de `$G1` créé à la main, un bot n'en crée
pas) est facultative (UR-010 4 ; `4.0` en relit le type). `Channels:Join` (salon de `$G1` dont le
dernier message est un message d'arrivée, en général le salon système juste après une arrivée)
l'est aussi (UR-153 3, et UR-128 m.2 à m.4). `Guilds:G5` (seconde guilde du bot, avec au
moins un emoji personnalisé) l'est aussi (UR-014 9.l, UR-078 6) ; la même valeur que `Guilds:G1` est
refusée. UR-176 l'exige et y travaille sans Community. `Guilds:G6` (guilde que l'on vient de créer,
avec le bot) est facultative (UR-194 4). `Stickers:G2Sticker` (ID d'un sticker d'une guilde où le bot n'est **pas**, UR-080 6) est
facultative ; son alias est `$G2Sticker`, distinct de `$G2`, et elle compte dans `NonGuildIds` : la
garde des cibles laisse la route `GET /stickers/{id}` la nommer. L'outil ne peut pas vérifier que la
guilde de ce sticker est sans le bot : l'étape observe l'objet (`guild_id`).

- Refus (`ProbeConfigurationException`) : une clé dont le dernier segment contient « token » ;
  une valeur qui a la forme d'un jeton (`Redactor.TryFindLeak`) ; une clé d'ID
  (`ApplicationId`, `SecondBot:ApplicationId`, `Guilds:*`, `Channels:*`, `Users:*`, `Stickers:*`) qui n'est
  pas un Snowflake de 15 à 20 chiffres ; `Guilds:G3` égale à une autre clé `Guilds:*` (UR-025 fait
  quitter `$G3` au bot : une recopie lui ferait quitter une guilde encore utile).
- Vues : `WhitelistedGuilds` (toutes les `Guilds:*`), `ConfiguredUsers`, `ConfiguredChannels`,
  `Operator`, `NonGuildIds`, `Aliases` (ID → `$G1`, `$APP`…), `Missing(requires)`.
- `ConfigureCommand` refuse une saisie qui ressemble à un jeton, valide l'ensemble fusionné
  avant d'écrire, et n'écrit que les clés changées.

## Contrôles avant exécution

`RunCommand.RunAsync`, dans l'ordre : plans construits et coûts affichés ; session ouverte ;
clés requises présentes (`Missing`) ; `Preflight.RunAsync` ; `Preflight.RequireGuilds` ;
`GatewayPreflight.RunAsync` si un plan déclare un handle ; puis, par scénario, confirmation et
exécution. Les requêtes de ces contrôles vont dans un `BufferedJournal`, rejoué après
`run.start`.

- `Preflight` : `GET /users/@me` (un bot), `GET /applications/@me` (l'application configurée),
  `GET /users/@me/guilds?limit=200`. Avec `requireWhitelist` (`run`, `sweep`), une guilde hors
  liste blanche fait refuser ; `doctor` le signale seulement.
- `Preflight.RequireGuilds`, pour chaque plan choisi, contre la liste de
  `GET /users/@me/guilds` : refus (code 2, avant toute confirmation) si le bot n'est pas dans une
  guilde de `ProbePlan.GuildsWithBot` (« the bot is not a member of $G1… ») ou s'il est dans une
  guilde de `ProbePlan.GuildsWithoutBot` (« the bot is a member of $G2… »). Les premières sont
  toutes les `Guilds:*` de `Requires` moins les secondes, que le scénario déclare par
  `ScenarioBuilder.GuildWithoutBot` (UR-001, UR-002, UR-019, UR-025 et UR-048, `$G2` ; UR-002 aussi, parce que sa
  procédure commence par y inviter le bot). La sélection `--steps` ne change pas ce contrôle. Les
  guildes de `GuildOnShard` sont choisies à l'exécution parmi celles du bot.
- Avant la confirmation, `run` nomme chaque guilde visée (`RunCommand.GuildNamesAsync`) : les requises,
  les facultatives dont la clé est posée (`ProbePlan.OptionalGuilds`, `$G5`) et celle que
  `GuildOnShard` choisit (`ProbePlan.ShardGuilds`), sous la forme `$G[shard 1 of 2] = $G3`.
- `GatewayPreflight` : d'abord les intents privilégiés des handles NetCord et des `IDENTIFY` bruts
  des échanges, binaires compris (`GUILD_MEMBERS`,
  `GUILD_PRESENCES`, `MESSAGE_CONTENT` : drapeau de l'intent ou sa variante limitée dans
  `flags`), puis `GET /gateway/bot` ; refus si `session_start_limit.remaining` est inférieur à
  la somme des `IDENTIFY` des plans plus `Reserve` (50). Rend `GatewayLimits`
  (`Remaining`, `MaxConcurrency`).
- Confirmation (`RunCommand.Confirm`) : `y`, ou l'ID du scénario à taper quand
  `CostSummary.RequiresTypedConfirmation` (quota ou effet destructif déclaré, effet
  d'application, plus de 2 min d'attentes ; une `Cost.Note` seule ne le demande pas). Aucune option
  ne la saute.
- `doctor` écrit son propre journal (`doctor-….jsonl`) et affiche : jeton et application,
  guildes hors liste, propriétaire d'une guilde du bot qui serait un `Users:*` autre que l'opérateur
  (`CheckOwnersAsync`, `warn`), `$G2` sans le bot, `$CH1` dans `$G1`, opérateur membre de `$G1`, intents
  privilégiés, `remaining` et `max_concurrency`, shard de chaque guilde pour deux shards,
  scénarios lançables (clés présentes et guildes conformes à `Preflight.GuildProblem`, sinon
  `warn` avec la raison).
- `sweep` liste salons, rôles, commandes de guilde, emojis et stickers des guildes du bot, puis les
  commandes globales et les emojis de l'application, puis les supprime après un `y` ; il écrit aussi son
  journal (`sweep-….jsonl`). Noms retenus (`SweepCommand.IsOfARun`), tous avec le numéro d'un point :
  `^probe-ur\d{3}` (salon, rôle, commande de guilde ou globale), `^probe_ur\d{3}` (emoji, dont le nom
  n'a pas de tiret) et `^probe[-_]ur\d{3}` (sticker), ces deux derniers sans égard à la casse. Une
  suppression ne se reprend pas : un salon `probe-results` ou une commande `/probe` de l'utilisateur
  ne sont pas touchés. C'est plus étroit que le `probe-*` de l'ADR 0015 § 7.4. `SweepNameTests` vérifie
  que tout salon, rôle, commande, emoji et sticker qu'un scénario du catalogue demande de créer porte un
  tel nom (pour un sticker, le champ `name` du formulaire).

## Transport REST

`IProbeRestTransport.SendAsync(ProbeRestRequest)` rend un `ProbeRestResponse` (statut, en-têtes,
corps, `Failure`, `JournalSeq`). Chemin réel : `HandlerRestTransport` (un `HttpMessageInvoker`)
→ `ProbeHttpHandler`, seul point de sortie. Le transport attache à la requête sa description
(`ProbeHttpHandler.RequestKey`) et un `ProbeRequestOutcome` ; **une requête sans description
est refusée** (`ProbeGuardException`).

Ordre dans `ProbeHttpHandler.SendAsync` :

1. Hôte : URI absolue `https://discord.com/api/v10/…`, port par défaut, sans `userinfo`.
2. Cibles : `TargetPolicy.Check` (ci-dessous).
3. Jeton : `ProbeCredentials.HeaderFor(auth)`, ajouté ici seulement (`Bot …`, ou rien).
4. Budget de réponses invalides épuisé ⇒ `ProbeAbortException`, sauf requête de nettoyage.
5. Une requête à la fois (sémaphore), puis par tentative : attente (`PaceAsync`), envoi avec un
   délai par tentative (`RestRuntime.AttemptTimeout`, 30 s), inscription des jetons de webhook
   vus dans la réponse (`token`, URL `/webhooks/<id>/<jeton>`), entrée `rest`, mise à jour des
   buckets. Sur une 2xx, `ProbeRestRequest.OnSuccess` est appelé **avant** l'inscription des
   jetons et l'entrée `rest` : l'appelant enregistre ce que la requête a créé avant qu'une écriture
   puisse échouer. Le handler dit aussi à `ProbeRestRequest.Trace` (`SendTrace`) où en est la
   requête : reçue (`Held`, avant chaque tentative), partie (`Left`), répondue (`Answered`).

Règles d'envoi (`RestRuntime`) :

| Règle | Valeur | Détail |
| --- | --- | --- |
| Espacement | `Pacing`, 250 ms | entre deux requêtes ; entrée `rest.wait`, cause `pacing` |
| Bucket | par méthode et chemin réel : les ID qui suivent `channels`, `guilds` et `webhooks` sont gardés (avec le jeton du webhook), les autres ID et l'emoji d'une réaction sont effacés, si bien que deux `DELETE …/roles/{x}` d'une guilde attendent ensemble (`ProbeHttpHandler.BucketKey`, en mémoire seulement : les messages citent la route en alias) | après `X-RateLimit-Remaining: 0`, attend `X-RateLimit-Reset-After` ; cause `bucket`. Tout 429 ferme aussi le bucket (tous si `global`) pour `retry_after`, rejoué ou non |
| 429 | `MaxRetries`, 3 reprises | attend `retry_after` (corps) ou `Retry-After` ; cause `429` ; pas de reprise si l'étape attend 429, si l'attente dépasse le plafond ou si le budget est épuisé ⇒ `RestFailure.RateLimited`, la raison portant la durée annoncée |
| Plafond d'attente | `MaxWait`, 5 min ; `MaxCleanupWait`, 15 min pour un nettoyage | une attente de 429 ou de bucket plus longue n'est pas dormie : la requête ne part pas (`ProbeQuotaException` ⇒ `RestFailure.RateLimited`, « not sent: … »), l'étape est `inconclusive`. Les requêtes suivantes du même bucket sont refusées de même (les autres si la limite est globale) ; un nettoyage refusé est listé en reste avec la raison, et `sweep` écrit la raison sur sa ligne `FAILED` |
| Annonce | `RestRuntime.Notify` (`run`, `doctor`, `sweep` : la console) | chaque attente de 429 ou de bucket, dormie (`[wait] <durée> before <méthode route>`) ou non (`[not waited]`), durée au format de `WaitText.Of` ; la ligne dit si Ctrl+C arrête le run, ou que le nettoyage continue (ses requêtes partent sans jeton d'annulation) ; l'espacement n'est pas annoncé. Une ligne que la console refuse ne fait pas échouer la requête |
| Réponses invalides | `InvalidResponseBudget`, 100 par lancement | 401, 403 et 429 comptés |
| 401 inattendu | arrêt | route authentifiée, hors nettoyage, statut non prévu par l'étape |
| Réseau, délai | `RestFailure.Network` | jamais rejoué ; l'étape est `inconclusive` |
| 5xx non prévu | `inconclusive` | jugé par `ScenarioRunner`, pas par le handler |

`TargetPolicy.Check` lit chaque segment numérique du chemin, hors la sentinelle `1` : après
`guilds/`, il doit être dans la liste blanche ; ailleurs, configuré, créé par la run
(`AllowCreated`) ou capturé d'une réponse autorisée (`AllowCaptured`). S'y ajoutent les contrôles
des mentions, du stage, des DM et de la modération (voir « Exceptions nommées et garde des
mentions »), qui lisent le corps (`GuardPayload`). Un refus rend `RestFailure.Refused` : la requête
ne part pas, l'étape est `inconclusive`.

`RequestFactory.Build` transforme un `ProbeRequestSpec` en `ProbeRestRequest` : résout les `Ref`
et les `SecretRef` (un jeton altéré est dérivé et inscrit au registre à ce moment), remplace
`<run>` par l'identifiant de la run, ajoute `allowed_mentions: {"parse": []}` aux messages
(`RequestDefaults.WithAllowedMentions`, sauf `KeepAllowedMentions`), et dit au handler quels
statuts l'étape prévoit.

**Routes à jeton d'interaction** (`/interactions/…/callback`, `/webhooks/{APP}/{token}…`) :
`ProbeAuth.None`. Quand une route porte le jeton d'une interaction dont l'instant de réception est
connu (`RunState.Received`), `RequestFactory` pose `InteractionReceivedAt` et l'entrée `rest` écrit
`since_interaction_ms` ; un jeton altéré hérite de l'instant de son original.

**Multipart** (`StepBuilder.Files`, `ProbeFile`) : `HandlerRestTransport` envoie
`multipart/form-data`, `payload_json` (le corps JSON de l'étape) puis `files[n]`. Le contenu d'un
fichier est un court texte du scénario ou des octets engendrés à l'envoi (`ProbeFile.Generated`,
64 Mio au plus), ou un contenu binaire engendré par le scénario (`ProbeFile.Binary`, dont `plan` montre
les 8 premiers chiffres du SHA-256 pour que l'empreinte suive le contenu) : rien n'est lu sur le disque.
`GeneratedAudio.SilentOggOpus` (`Model/GeneratedAudio.cs`) engendre ainsi le court Ogg Opus muet
des messages vocaux d'UR-213.
La garde des cibles et le journal ne lisent que
`payload_json` ; `request_body` vaut `{payload_json, files: [{name, filename, content_type, size}]}`.
Le délai d'une tentative gagne 1 s par Mio de corps.

**Formulaire à champs nommés** (`StepBuilder.Form(fileField, file, champs…)`, `ProbeForm`) : la création
d'un sticker (`name`, `description`, `tags`, puis la partie `file`), sans `payload_json` ; `<run>` est
remplacé dans les valeurs, un ID littéral y est refusé. Il n'est admis que sur
`POST /guilds/{guild_id}/stickers` (erreur de plan ailleurs), sans corps JSON, `Files`, `ForEach` ni
exception : **aucune route de message ne le prend**, la garde des mentions continue donc de ne lire que
du JSON (à l'envoi, `GuardPayload` tient un tel formulaire pour illisible, ce qu'aucune garde ne juge sur
cette route). Une série `Times` le répète (UR-080 5). Au journal, `request_body` vaut
`{form: {champs}, files: [{name, filename, content_type, size}]}` ; les champs passent par le même
masquage qu'un corps JSON, aucun octet du fichier n'est écrit.

**Corps en octets** (`StepBuilder.RawBytes(octets, asPayloadJson)`, `ProbeRawBytes`, UR-162) : un corps
qui n'est pas de l'UTF-8 part tel quel en `application/json`, ou comme seule partie `payload_json` d'un
multipart. Il n'est admis que sur un `POST /channels/{channel}/messages` sans autre corps, fichier,
série ni exception (erreur de plan ailleurs), et ses octets ASCII ne portent ni `@`, ni `\`, ni ID
littéral : la garde des mentions lit chaque octet invalide comme U+FFFD, alors que Discord pourrait le
**retirer** et souder ce qui l'entoure. Les octets `C0` et `C1` sont aussi refusés : ils n'ouvrent
que des formes trop longues d'un caractère ASCII (`C1 80` pour `@`), qu'un décodeur laxiste lirait. La garde lit ce qui part (`GuardPayload.ReadAsync`). Au journal,
`request_body` vaut `{bytes, length, part?}`, chaque octet hors ASCII imprimable écrit `\xNN` ; `plan`
montre la même forme.

**Substitut isolé** (`Journal/LoneSurrogates.Readable`) : du JSON dont une chaîne porte `\ud800` sans sa
paire s'analyse, mais lire la chaîne lève. Avant analyse, chaque échappement isolé devient les six
caractères qui l'écrivent : `ProbeRestResponse.ParseBody` (verdicts, captures), `BodySanitizer.Body`
(journal, filtre des tiers compris) et `ProbeHttpHandler.RegisterSecrets`. Un attendu écrit donc la
valeur gardée `"""a\ud800b"""`, distincte d'un caractère retiré (`ab`) ou remplacé (`a\uFFFDb`). La
lecture d'un corps par les gardes ne change pas : il reste illisible pour elles.

**Appel par NetCord** (`NetCordRequestHandler`, un `IRestRequestHandler` par étape) : il reçoit la
requête décrite par l'étape et n'accepte de NetCord qu'**un** message, de même méthode et de même
chemin, au corps `application/json` ; sinon `ProbeGuardException`, rien n'est envoyé. Il remplace le
corps et la query par ceux de NetCord, marque `Via = "netcord"` et passe par
`IProbeRestTransport` : mêmes gardes, même espacement, même journal. NetCord reçoit le statut et le
corps, **sans en-tête de quota** (les reprises appartiennent au transport) ; les en-têtes par défaut
de NetCord sont ignorés.

**Invitations.** Deux protections valent pour tous les scénarios.

- **Listes** (`TargetPolicy.OwnInvites`) : une 2xx à `GET /guilds/{guild}/invites` ou
  `GET /channels/{channel}/invites` est réduite, dès sa réception dans `ProbeHttpHandler`, aux
  invitations des salons **créés par la run** ; une réponse qui n'est pas une liste devient `[]`.
  Le journal, les attendus, les captures et NetCord ne voient rien des invitations qui étaient là
  avant, pas même leur nombre.
- **Codes** : un `code` de type chaîne, d'au moins 8 caractères, dans un objet qui porte `channel`,
  `channel_id` ou `guild` est inscrit au registre (`<redacted:invite#n>`, `ProbeHttpHandler.Walk`),
  y compris quand l'étape ne le capture pas. Deux alias identiques désignent le même code : c'est
  ainsi que l'analyse lit une réutilisation.

**Masques par chemin** (`Journal/PathMasks`). Ce que le registre ne peut pas tenir (moins de
`Redactor.MinimumSecretLength` caractères, où `Register` lève) est masqué là où il se trouve :

- `vanity_url_code` non nul, où qu'il soit : `<redacted:vanity-code>` ;
- le `code` de moins de 8 caractères d'un objet d'invitation (mêmes clés que ci-dessus) et le
  segment d'un chemin `/invites/{code}` (champ `path`) : `<redacted:invite>`, sans numéro, la
  réutilisation se lisant alors par `created_at`. `CaptureSecret("code", "invite")` garde un tel
  code sans l'inscrire ;
- `old_value` et `new_value` d'un changement d'entrée d'audit dont `key` vaut `code` ou
  `vanity_url_code` (`GET …/audit-logs`, `GUILD_AUDIT_LOG_ENTRY_CREATE`), quelle que soit leur
  longueur : `<redacted:invite>` ou `<redacted:vanity-code>`.

Appliqués à ce qui est écrit ou cité : `BodySanitizer.Body` (avant troncature), `JournalWriter`
(toute entrée, donc le résumé) et `Shown` du runner et de la session Gateway (relevés, valeurs
citées dans les écarts). Les attendus jugent la réponse et la frame brutes : aucun verdict n'en
dépend.

`User-Agent` : `DiscordBot (<UserAgentUrl>, <version>)`, l'URL par défaut étant neutre.

## Modèle de scénario

Un scénario implémente `IProbeScenario` (`Id`, `Title`, `Describe(ScenarioBuilder)`) et
s'inscrit dans `ScenarioCatalog.Default`. `ScenarioPlans.Build` rend un `ProbePlan` immuable,
sans réseau ni configuration. Une erreur de plan est une `ScenarioException`, visible dès
`plan`. Exemple écrit pour ce fichier (ce n'est pas un scénario livré) :

```csharp
internal sealed class Ur900Example : IProbeScenario
{
    public string Id => "UR-900";
    public string Title => "Pin a message: status and dispatches";

    public void Describe(ScenarioBuilder scenario)
    {
        var channel = scenario.TempTextChannel(scenario.Guild("G1"), "ur900", replaces: "CH1");
        var message = scenario.TempMessage(channel, "to pin");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        scenario.Step("1.connect", "connect before the pin").Connect(bot);

        scenario.Step("1", "pin the message")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{message}")
            .Expect(Expect.Status(204).Or("pin refused", Expect.Status(403).Code(50013)))
            .ExpectDispatches(bot, window => window
                .Scope(channel)
                .InOrder(Dispatch.Named("MESSAGE_UPDATE").Where("pinned", Json.Is(true)))
                .Never("MESSAGE_DELETE"));
    }
}
```

### Références

- `Ref` : Snowflake symbolique. `RefKind` : `Configured` (`Guild`, `Channel`, `User`),
  `Application`, `Bot` (lu par `Preflight`), `Unknown` (l'ID `1`), `Temporary`
  (`TempTextChannel`, `TempMessage`), `Captured` (`Capture`, `CaptureIfCreated`,
  `CaptureEach`, `Capture` d'un échange brut), `ShardGuild` (`GuildOnShard(shard, of)` : première
  guilde de la liste blanche dont le bot est membre et qui tombe sur ce shard, résolue à
  l'exécution).
- Le libellé d'une capture est le nom de la variable ; un troisième argument de `Capture` le
  remplace. C'est la seule phrase qu'un scénario peut mettre dans la raison des étapes qui en
  dépendent (`{…} has no value: …`), ce que fait UR-011 0.b pour le message de l'opérateur.
- `ProbeRoute` : chaîne interpolée dont les trous n'acceptent que `Ref` et `SecretRef` ;
  `ProbeRoute.From(…)` pour un segment encodé. `Validate` refuse un segment littéral fait de
  chiffres.
- `ProbeJson` : JSON littéral à trous `Ref`, rendus en chaîne JSON entre guillemets ; aucun
  trou `SecretRef`. `ProbeJson.FromLiteral` pour un corps construit. Une chaîne ou un nombre de
  15 chiffres ou plus dans la partie littérale est une erreur de plan ; `Query(nom, texte)` et
  `RawBody` refusent aussi un ID littéral.
- `EmojiText(ref, nom)` (`Model/ProbeJson.cs`) est le trou d'un emoji écrit **dans** une chaîne :
  `<:nom:id>` à l'envoi, l'alias dans `plan`. Le nom est fait de 2 à 32 lettres, chiffres ou `_`
  (`ScenarioException` sinon). Le refus des ID littéraux lit aussi la forme `<:nom:chiffres>` et
  `<a:nom:chiffres>` d'un ID de 15 chiffres ou plus. UR-230 3.
- `FromNow(décalage)` est l'autre trou de `ProbeJson` : une date écrite quand la requête est
  construite (`RequestFactory`, horloge de la run, `RunState.Time`), en ISO 8601 UTC ; `plan` la
  montre en `now+27d23h59m`, si bien que l'empreinte ne dépend pas du jour. UR-019 15.a et 15.b.
- `PermissionMask(bits)` (`Model/ProbeJson.cs`) est le trou d'un masque de permissions : la requête
  porte la chaîne décimale, `plan` montre la forme `0x…`. Un masque qui atteint 10^14 (sondages,
  messages vocaux) s'écrirait sinon comme un ID et serait refusé dans la partie littérale.
  `Json.RoleWithout` décrit de même un grand masque en hexadécimal (`Model/Expectations.cs`).
  Le refus des ID littéraux ne lit pas ce trou : `PermissionMask` n'accepte donc que les bits de
  l'énumération `NetCord.Permissions` et lève `ScenarioException`, sans montrer la valeur, sur tout
  autre bit (un snowflake en porte).
- `SecretRef` : `CaptureSecret(path, kind, out …)` ; `Altered()` rend un autre `SecretRef`, dont
  la valeur (`RunState.Alter` : quatre derniers caractères changés) est inscrite au registre
  sous l'alias de l'original suffixé `~altered`.
- Une référence capturée utilisée avant l'étape qui la définit est une erreur de plan.
- Ressources temporaires : créées avant l'étape 1 (`SetupResource`), nommées
  `probe-<objet>-<run>`, où `<objet>` commence par le numéro du point (`ur004`, `ur023-pin`), sans quoi
  `sweep` les laisse. `replaces: "CH1"` déclare la substitution générale. Cinq méthodes :
  `TempTextChannel`, `TempMessage`, `TempGuildCommand(guild, purpose, options?)` (commande slash
  `probe-…` d'une guilde ; `options` est le tableau JSON, sans ID littéral),
  `TempMessageCommand(guild, purpose)` (commande de message) et `TempRole(guild, purpose)` (rôle
  mentionnable sans permission, qu'une consigne nomme pour le faire mentionner ; le bot a besoin de
  `MANAGE_ROLES`). Les deux commandes déclarent elles-mêmes
  `Cost.Quota("application-command creates", 1, …)`.
  `SetupResource.Display` (`#probe-ur004-<run>`, `/probe-ur005-<run>`, `@probe-ur128-role-<run>`) est le nom
  qu'une consigne montre.
- `GuildWithoutBot(alias)` rend la même `Ref` que `Guild(alias)` et déclare que le bot ne doit pas
  être membre de cette guilde au lancement ; `plan` l'écrit sur une ligne `absent`.
- `OptionalChannel(alias)` et `OptionalUser(alias)` rendent la même `Ref` que `Channel` et `User`,
  mais la clé est retirée de `Requires` : `run` ne la refuse pas quand elle manque, les étapes qui
  l'envoient sont `inconclusive` (`RunState.Resolve` : `$Media is not configured (Channels:Media)`)
  et le reste tourne. Une valeur configurée passe les mêmes contrôles (Snowflake, `TargetPolicy`).
  Utilisées par UR-001 11 (`Users:Second`), UR-010 4 (`Channels:Media`), UR-153 3 et UR-128 m.2 à m.4
  (`Channels:Join`) ; `plan` ne les liste
  pas dans `requires`, le scénario les dit par un `Deviation`. Une clé demandée à la fois comme
  obligatoire et comme facultative est une erreur de plan (`ScenarioBuilder.Declare`), tout comme
  la clé facultative d'un compte dont une étape humaine attend le geste (`ScenarioBuilder.Build`).
- `OptionalGuild(alias)` (`Model/ScenarioBuilder.OptionalGuild.cs`) fait de même pour une guilde :
  configurée, elle est dans la liste blanche comme toute `Guilds:*` ; `Preflight.RequireGuilds` ne
  l'exige pas. Utilisée par UR-014 9.l et UR-078 6 (`Guilds:G5`).
- `OptionalSticker(alias)` : de même pour un sticker (`Stickers:G2Sticker`, UR-080 6).
- **Place avant une création** : `Json.CountAtMost(n)` juge qu'un tableau a au plus `n` éléments. UR-080
  `4.0` lit `GET /guilds/$G1`, garde l'ID par `CaptureIfMatched` si `stickers` en a au plus un (4.a à 4.c
  en créent trois, et 4.d a besoin d'un emplacement libre pour que son refus ne soit pas `30039`), et les
  créations 4.a à 4.d portent `Needs` sur cette référence : sans place elles sont `inconclusive`, le
  reste du scénario tourne.

### Déclencheurs d'une étape

`StepBuilder` : un seul déclencheur par étape (`StepTrigger`).

| Déclencheur | Méthode | Notes |
| --- | --- | --- |
| `Rest` | `Rest(method, route, auth)` | avec `Json`, `RawBody`, `RawBytes`, `Form`, `Files`, `Query`, `Header` (`X-Audit-Log-Reason`, `X-Discord-Locale`, `Accept-Language`), `KeepAllowedMentions`, `Cleanup`, `Capture…`, `Observe`, `Expect` |
| `Rest` en série | `Times(n)` (2 à 1 000) ou `ForEach(method, list, item => route)` | avec `CaptureEach`, `CleanupEach`, `ExpectLast` ou `UntilRefused(refus)` ; ni `Capture` ni `Cleanup` |
| `Rest` écrit par NetCord | `NetCord(NetCordCall.InteractionResponse(interaction, token, callback, withResponse))` | `callback` : `NetCordCallback.Deferred(flags?)` ou `Message(content, flags?)` ; route `POST …/callback` (`?with_response=True`) en `ProbeAuth.None` ; `Expect`, `Capture`, `Observe`, `Cleanup` ; ni corps, ni en-tête, ni série |
| `Human` | `Human(consigne, fin, délai?)` | 5 min par défaut ; `Capture`, `CaptureSecret`, `Observe` lisent le `d` du dispatch ; pas d'attendu propre (verdict `observed`), mais `ExpectDispatches` permis |
| `Wait` | `Wait(duration, reason, since?)` | attente réelle, entrée `rest.wait` de cause `scenario` ; avec `since` (un jeton d'interaction capturé), jusqu'à `duration` **après la réception** de l'interaction |
| `Connect` / `Disconnect` | `Connect(handle)`, `Disconnect(handle)` | handle déclaré par `scenario.Gateway(label, intents, shards)` (1 à 16 shards) |
| `Raw` | `Raw(connection, exchange => …)` | connexion déclarée par `scenario.RawGateway(label, heartbeat)` |
| `NotAutomated` | `NotAutomated(reason)` | toujours `inconclusive` ; peut porter `ExpectDispatches`, affiché « intended » et non évalué |

`ExpectDispatches(handle, window => …)` s'ajoute à toute étape sauf `Raw` et sauf le
`Disconnect` du handle lu. Seule une étape `Rest` prend corps, fichiers et attendu ; les captures et
les relevés vont aux étapes `Rest` et `Human`.

`ExpectDispatchesSince("<étape>", handle, window => …)` ouvre la fenêtre avant le déclencheur d'une
étape **antérieure** et la juge sur celle qui la porte : ce qu'un geste (ou une autre étape) a fait
arriver, ou non, jugé quand une lecture a prouvé l'action. L'étape d'origine doit être déclarée avant,
faire quelque chose (ni `NotAutomated`, ni `Connect`, ni `Disconnect`) et le handle y être connecté
(`GatewayScope.Validate`). `--steps` n'ajoute pas l'étape d'origine.

**Gestes humains** (`Model/HumanModel.cs`). La consigne est un `ProbeText` : texte anglais et trous
`Ref` (aucun `SecretRef`, aucune chaîne, aucun ID littéral) ; `plan` affiche les alias, la run les
noms des ressources créées (`RunState.Name`). La fin est une `HumanCompletion` :

| Fin | Fait observé |
| --- | --- |
| `Command(command)`, `Autocomplete(command)` | `INTERACTION_CREATE` de type 2 ou 4 dont `data.id` est la commande |
| `Component(customId)`, `ModalSubmit(customId)` | `INTERACTION_CREATE` de type 3 ou 5 avec ce `custom_id` |
| `Event(Dispatch.Named(…).Where(…))` | le dispatch qui remplit le filtre |
| `Enter()` | Entrée ; rien à capturer ; seulement pour un geste que Discord ne montre pas |

Compléments, qui gardent le type : `.On(handle)` (sinon le seul handle connecté à cet endroit ;
`GatewayScope.Validate` le fixe au plan, aucun ou plusieurs est une erreur), `.By(HumanActor.Second)`
(défaut `Operator` ; la clé `Users:*` devient un prérequis), `.In(channel)` (seul un geste dont le
`channel_id` est ce salon compte). `plan` écrit la consigne, le fait attendu, le compte, le handle et
le délai ; `CostAnalyzer` compte les gestes.

**Secrets d'un échange brut** : `RawExchangeBuilder.CaptureSecret("d.token", kind, out …)` garde le
jeton de la dernière frame reçue comme un `SecretRef`.

**`Precondition()`** marque une étape à attendu dont dépend la suite (`ProbeStep.Precondition`,
écrit par `plan`, donc compté dans `plan_hash`). Le marquage est explicite, pas déduit du numéro
`0.x` : plusieurs étapes `0.x` ont un `mismatch` connu qui ne doit rien bloquer (UR-010 0.a,
0.b, 0.d, « guild without … ») et d'autres ne conditionnent que les étapes qui citent leur
capture, déjà `inconclusive` sans elle (UR-011, UR-014). Deux raisons de marquer une étape :

- la suite ne prouve rien sans elle : UR-019 0.a (`$Second` n'est pas lisible dans `$G1`, les requêtes
  suivantes ne prouvent rien), 0.b (`$OtherBot` est membre : plusieurs étapes perdraient leur sens)
  et 14.b (le ban posé, que suppose le `PUT` d'un banni) ;
- une étape suivante, ou son nettoyage, **supprimerait un état antérieur au run**, ce que l'ADR 0015
  § 7.4 interdit (l'outil ne supprime que ce qu'il a créé) :

| Étape marquée | État qui arrête le run | Ce qui le supprimerait |
| --- | --- | --- |
| UR-001 11.0 | le bot est devenu membre de `$G2` | le `PUT` de 11 écraserait un ban de `$Second` antérieur au run, et son nettoyage le lèverait |
| UR-003 3.0 | le bot a un avatar | 3 le remplacerait ; l'outil ne sait remettre que l'absence d'avatar |
| UR-019 14.a | `$OtherBot` est devenu membre | le ban de 14.b l'exclurait de `$G1` |
| UR-019 14.a2 | un ban d'`$OtherBot` | le nettoyage de 14.b, qui ne doit lever que le ban posé par la run |
| UR-027 0.a, 0.b | un ban d'`$OtherBot` ou de `$Second` | 2 et les nettoyages de 1, 3 et 5 |
| UR-028 0.a | un surnom ou une date de timeout de `$Second` | les nettoyages de 3.b et 4.timeout |
| UR-030 0.a | une date de timeout du bot (qui rendrait aussi 2 illisible) | le nettoyage de 1 |
| UR-030 3.a | une date de timeout de `$Second` | le nettoyage de 3.b |
| UR-048 0.a | une commande de `$G1` | le `PUT` de 7.c (et de 7.a s'il passe) ; `--steps` ne l'ajoute qu'avec 7 |
| UR-051 0.a | une commande de `$G1` | le `PUT` de 5 s'il passe ; `--steps` ne l'ajoute qu'avec 4 ou 5 |

UR-019 garde aussi, par `Needs` (l'étape seule est retenue) : 0.n et 0.d (un pseudo de `$Second` ou du
bot, que les nettoyages de 8.a et 8.b effaceraient) et 15.0 (une date de timeout de `$Second`, que
ceux de 15.a et 15.b lèveraient).

Les étapes 14 d'UR-019, 11 d'UR-001 et 3 d'UR-003 sont déclarées en dernier, pour que leurs gardes ne
retiennent rien d'autre.

**Sélection** (`ProbePlan.Selection`). `--steps` ajoute de lui-même ce dont dépendent les étapes
choisies, parmi les étapes qui précèdent la dernière d'entre elles :

- les préconditions (`Precondition()`), sauf celle qui lit la capture d'une étape non choisie (elle
  ne pourrait pas partir et retiendrait tout ce qui suit). `Precondition("7")` la restreint aux
  sélections qui nomment une des étapes citées, celles que protège l'état lu (`ProbeStep.Guards`,
  écrit par `plan`) ;
- le `Connect` des clients dont une étape choisie lit les dispatchs ou un geste ;
- la lecture (`GET` seulement) qui donne la référence d'un `Needs`.

Une étape `OnRequest` n'est jamais ajoutée. `plan --steps` écrit « added: … », `run` l'écrit avant la
confirmation, et les coûts sont ceux des étapes retenues. Une dépendance écartée est écrite de même,
avec la raison (`StepSelection.LeftOut`) : « left out: 2.0 (needs 1) » (elle lit la capture d'une étape non
choisie), « (not a read) » (la référence d'un `Needs` vient d'une écriture) ou « (on request) ». Ne sont **pas** ajoutées les lectures qui ne
font que préparer un rétablissement (UR-019 0.r1 à 0.r5 : le coût le dit) ni les autres étapes qui
créent une ressource citée.

Une garde de la table ne se contourne donc plus par `--steps`. Pour relancer des étapes malgré une
garde qui ne tient pas, il n'y a pas de sélection : on retire l'état qui l'arrête (une liste de
commandes vide est exigée en entier, l'attendu ne sachant pas dire « aucune commande hors celles du
run » ; Discord peut rendre une date de timeout **passée** pour un membre libre, `guild.mdx`, sur
laquelle la garde arrête aussi).

**Dépendre d'un geste.** Un geste passé (`skip`) ou expiré ne bloque rien de lui-même : sans lien
explicite, l'étape suivante se juge et peut nommer une alternative que la run n'a jamais provoquée.
Le geste capture une valeur du dispatch qui le termine (`Capture("guild_id", …)`), et l'étape qui
en dépend la cite :

- à fenêtre de dispatchs : dans son `Scope(...)` (un `Scope` non résolu donne `inconclusive`, même
  pour un `Connect` ; une référence non résolue dans un `Where` donnerait un `mismatch`) ;
- `Rest`, voie brute, `Wait` et `Human` : **`Needs(...)`** (`ProbeStep.Needs`, écrit par `plan`) : ni la
  requête, ni l'échange, ni l'attente, ni le geste n'ont lieu, et l'étape est `inconclusive`, tant qu'une
  référence n'a pas de valeur. Une étape `Human` n'est pas demandée non plus si son instruction ou son
  fait de fin cite une référence sans valeur (`HumanStepRunner`) : `Needs` sert à la valeur qu'aucun des
  deux ne cite (UR-194 1.b et la capture de 1.a).
  Contrairement à `Precondition()`, seule cette étape est retenue : les gestes de remise en état
  restent demandés.

Un geste terminé par `Entrée` n'a aucun dispatch à capturer. **`Confirm(out fait)`**
(`ProbeStep.Confirms`, `Human` à `Entrée` seulement, erreur de plan sinon) donne à la référence une
valeur quand l'utilisateur confirme : la sentinelle `TargetPolicy.Sentinel`, jamais un ID et jamais
journalisée (`ScenarioRunner.RunHumanStepAsync`). L'étape qui la cite par `Needs` n'a pas lieu après
un `skip`. C'est ce qui distingue « tenté et refusé par le client » (rien n'est émis, l'attendu se
juge) de « passé » (`inconclusive`). `plan` écrit « confirms {…} » sous le geste, donc `plan_hash` le
compte.

La capture d'un `guild_id` ou d'un `user.id` configuré devient un `resource` du journal ; le résumé
garde l'alias configuré (`$G1`, `$Second`, « Résumé »).

**`Cleanup(method, route, body?)`** inscrit une requête de nettoyage une fois l'étape réussie (2xx) et ses
captures connues. Sans corps, c'est la suppression d'une ressource ; **avec un corps** (`ProbeJson`, qui
peut citer une capture de la même étape), c'est la **restauration d'une valeur** : le réglage de guilde
lu par l'étape (UR-016, `PATCH /guilds/{g}` avec le salon d'origine), un timeout levé ou un mute retiré
(UR-019). Une valeur `null` ne se capture pas : l'étape qui la lit est `inconclusive` et rien n'est
restauré, ce qui est juste puisque le réglage était vide.

Quand la requête écraserait un état que la lecture n'a pas pu garder, deux nettoyages empilés le
couvrent (UR-092, `Scenarios/Ur092GuildUpdate.cs`) : l'étape de lecture 0.a inscrit la restauration
du texte lu, l'étape 1 inscrit la remise à `null` ; le déroulement à l'envers vide puis rend le
texte, et sans texte seule la remise à `null` existe. L'étape 1 vise l'ID de guilde **capturé** par
0.a (`{guildAsRead}`) : si la lecture n'a pas eu lieu (échec, `--steps` sans 0), rien n'est envoyé.

Limites d'UR-092 :

- Après un timeout ou un 5xx de l'étape 1, le nettoyage de 0.a, qui écrit le même champ, couvre le
  doute (« Restes signalés ») ; sans texte lu en 0.a, la console demande de la défaire par
  `{"description":null}`.
- Après un arrêt brutal, un timeout ou un nettoyage refusé, la description peut rester à la valeur
  du run ; `sweep` ne la retrouve pas.
- Le texte capturé devient un alias substitué partout dans le résumé `.md` : court ou courant, il le
  brouille, et l'analyse lit alors le JSONL.
- La valeur envoyée porte `<run>`, pour différer de celle d'un run précédent. L'attendu REST ne peut
  donc pas la comparer (seul le corps d'une requête remplace `<run>`) : il dit seulement qu'une
  description est rendue, et une ancienne description conservée y vaut `match`. L'analyse compare
  les relevés « description after the PATCH » et « description before the run ». « no
  GUILD_UPDATE » ne prouve rien si le `PATCH` n'a rien changé.

**Présences et états vocaux (UR-145, UR-150).** Les autres membres de `$G1` sont écartés par le
socle (« Payloads de tiers ») : les scénarios n'exigent ni guilde unique ni nombre de membres, et
aucune sélection d'étapes n'expose un tiers. Les index de `presences` et de `members` (UR-150 2.a,
2.c, 4.b) ne portent que sur le bot et les `Users:*`. Restent les préconditions dont un attendu ou
le nettoyage a besoin (`UrKnownMembers.Require`) : UR-145 `0.g` (`$Second` membre, ni muet ni
sourd) et `0.a` (hors vocal) ; UR-150 `0.g1` (`$Second` membre), `0.g2` (`$Operator` membre : sans
un membre connu hors vocal, 4.b ne distinguerait pas « le bot et les membres en vocal » de « tous »)
et `0.a`. UR-150 151.3b et 151.2b lisent un compteur de Discord, que le filtre ne touche pas : ils
attendent 0 (`$Second` parti) puis 1 (revenu) si aucun autre membre n'est en ligne, sinon l'analyse
retranche les présences écartées du `GUILD_CREATE` de `0.connect` (`filtered.presences`). L'écart
entre les deux dit si un 1 compte `$Second` ou le bot.

**Gestes et dépendances.** UR-145 : 2.b, 2.c, 3, 4.a, 4.b, 5.a et 5.b demandent le geste 2.a ;
152.2b demande le mute de 2.b, relu par 2.c, et le départ 152.2a (sans départ, rejoindre `$V1` est un
déplacement, qui garde le mute). 2.c (`GET` du membre) ne garde `{muted}` que si la réponse porte
`mute = true` (`CaptureIfMatched`) ; 2.b ne capture rien, pour que tout 2xx inscrive son nettoyage. UR-150 : 2.a demande 1.c (`--steps 0,2` le laisse donc `inconclusive` : lancer
`0,1,2`), 2.c demande 2.b, 4.b demande 4.a ; 151.3, 151.3b, 151.1 et 151.2b demandent le contrôle
151.w, 151.3b en plus le départ 151.3 et 151.2b le retour 151.1. 5.c et 151.1, qui remettent en
état, sont demandés dans tous ces cas (`GestureDependencyTests`). UR-150 3 demande la guilde lue
par 2.b (`Needs`).

**Gestes faits sur le bot (UR-152, cas 1).** Ce qu'un modérateur fait au bot (le déplacer, le
déconnecter) arrive avec l'ID du bot et sans auteur. `AboutTheBot()`
(`EventCompletion.OnTheBot`) fait compter le dispatch dont le compte est le bot
(`HumanStepRunner.IsActor`) ; les conditions du dispatch attendu restent exigées.

**Gestes faits sur un autre compte (UR-210 5.a).** Un ban arrive avec l'ID du banni, jamais celui
de son auteur : sans précision, le dispatch serait écarté comme venant d'un tiers.
`AboutAccount(compte)` (`EventCompletion.Subject`) ne fait compter que le dispatch de ce compte,
et seulement s'il est dans `Users:*` ; `plan` l'écrit « about {banned} »
(`EventCompletion.Describe`). `GUILD_MEMBER_REMOVE` ne distingue pas un ban d'une expulsion ou d'un
départ : la consigne dit « Ban, not Kick », et 5.a ne vaut que si `$OtherBot` figure dans
*Server Settings > Bans* à 5.b (`Deviation` du scénario).

**Activités (UR-150).** Les activités de `$Second` restent au JSONL (compte `Users:*`) ; aucune
étape ne les relève, ni par `Observe` ni par `Observing` sur `activities` ou `presences`, pour
qu'aucun nom de jeu ou de morceau n'entre dans le résumé (`Ur150ScenarioTests` le vérifie).

**Voix (UR-145).** Un membre hors vocal ne peut pas être modifié (`40032`) : le nettoyage
`mute: false` inscrit par 2.b ne passe que si `$Second` est en vocal à la fin. L'étape humaine 5.c l'y
ramène après la déconnexion de 5.b ; la précondition `0.g` refuse de démarrer si `$Second` est déjà
muet ou sourd côté serveur, pour ne pas lever un réglage antérieur à la run. Si `$Second` est
ressorti du vocal avant l'étape 5 (152.2b passée), 5.a et 5.b nomment « $Second is out of voice »
(`40032`).

### Attendus

- `Expect.Status(n)` puis `Code`, `FieldError(path, code, message?)`, `FieldErrorPresent`,
  `WithBody(path, Json.…)`, `Or(label, alternative)`. `Json` : `Is(long | string | bool | Ref)`,
  `Null`, `Present`, `Absent`, `AbsentOrNull`. Chemins pointés simples (`JsonPath`), index de
  tête compris (`[0].id`).
- **Formes, pour ce qui ne doit pas être cité** (le contenu d'un message) : `Json.Empty`, `NotEmpty`
  (chaîne, liste ou objet) et `Omitted` (chemin absent). Le verdict lit la vraie réponse ; l'observé, la
  raison et le relevé ne disent que `empty`, `non-empty`, `null` ou `absent` (`Execution/ContentShape.cs`),
  y compris à travers `Json.Entry` et `Json.Item` (`JsonExpectation.IsShape`). Côté relevés :
  `StepBuilder.ObserveShape(nom, chemin)` (`ObserveSpec.ShapeOnly`) et, sur un dispatch attendu,
  `DispatchMatcher.ObservingShape(chemins…)` : les noms des champs d'un objet, chacun avec ce mot. Le
  chemin `$` désigne tout le corps.
- `Json.AnyBit(masque)` et `NoBit(masque)` : un nombre dont au moins un bit, ou aucun, du masque est mis
  (les `flags` de `GET /applications/@me`).
- `Json.Kept(préfixe, emoji)` (`JsonExpectation.EmojiKept`) : la chaîne est exactement le préfixe
  suivi de `<:nom:id>` de l'`EmojiText` ; `plan` l'écrit avec l'alias. Un texte réduit à `:nom:` se
  juge par `Json.Is` (UR-230 3).
- `Json.Holds(ref)` : une liste de chaînes qui contient l'ID de la référence (les `roles` d'un membre, où le
  rôle géré du bot empêche de juger un index).
- `Json.Includes(mots…)` et `Lacks(mots…)` : une liste de chaînes qui contient tous ces mots, ou aucun
  (`features` d'une guilde) ; les deux sont fausses sur ce qui n'est pas une liste.
- `Json.RoleWithout(rôle, bits)` juge qu'un rôle d'une liste est là sans ces bits ;
  `Json.ExactPermissions(id, valeur)` qu'un élément d'une liste (rôle, guilde) porte exactement ces
  `permissions`. Le plan écrit la valeur en hexadécimal : un masque de quinze chiffres s'y lirait comme un
  ID. `Json.RoleAbove(haut, bas)` juge que la `position` du premier rôle dépasse celle du second ; faux
  si l'un des deux manque.
- `Json.RoleWith(rôle, bits)` est le pendant de `Json.RoleWithout` : le rôle est listé et porte tous
  ces bits. `Json.Grants(bits)` et `Json.Withholds(bits)` jugent de même le masque d'un seul rôle
  (`role.permissions` d'un `GUILD_ROLE_UPDATE`).
- `Json.AtLeast(ref)` et `Json.AtMost(ref)` : un nombre au moins, ou au plus, égal à celui que
  porte la référence (une position lue par `CaptureRolePosition`).
- Ces formes ne changent pas ce que le journal écrit des réponses et des frames elles-mêmes : le contenu
  d'un compte connu y reste (« Payloads de tiers », limites).
- `ExpectationEvaluator` : attendu principal, puis chaque alternative ; une alternative
  reconnue reste un `mismatch` qui la nomme.
- `Verdict` : `Match`, `Mismatch`, `Inconclusive`, `Observed`. Verdict d'étape : le pire de ses
  attentes (`VerdictExtensions.Worst` : mismatch, puis inconclusive, match, observed).

### Portée Gateway dans le plan

`GatewayScope.Validate` parcourt les étapes dans l'ordre. Erreurs de plan : `Connect` répété
pour un handle ; `Disconnect` ou fenêtre sur un handle non connecté à cet endroit ; `Open`
d'une connexion brute déjà ouverte ; envoi ou attente sur une connexion non ouverte (un
`ExpectClose`, un `Abort` ou un `CloseClient` la ferme pour le plan) ; `SeqSpec.LastOf` d'une
connexion jamais ouverte.

### Coûts et rendu

`CostAnalyzer.Analyze` déduit : requêtes (création et suppression des ressources temporaires,
itérations et nettoyages de série compris), attentes (`Wait`, silence de chaque fenêtre,
`Collect` et `Frame.Quiet`, 5,5 s par `IDENTIFY` après le premier), `IDENTIFY` (shards de
chaque `Connect` plus frames `IDENTIFY` des échanges), effets d'application (écriture sur
`/applications/…/commands`, `/users/@me`, `/applications/@me`). Le scénario déclare le reste :
`Cost.Quota`, `Cost.Destructive` (perte ou changement possible) et `Cost.Note` (à lire avant
d'accepter, sans coût ni perte : la règle de relance d'UR-005 et d'UR-041). Les entrées « à défaire à
la main » du scénario (ci-dessous) sont ajoutées à la ligne des coûts, donc à la confirmation et à
« Costs accepted » du résumé.

Le compte porte sur les étapes de la run (`CostAnalyzer.Analyze(plan, étapes)`) : avec `--steps`,
les requêtes, attentes, `IDENTIFY`, gestes, effets d'application, mentions réelles, entrées à défaire
et `quotas` de `run.end` sont ceux des seules étapes retenues, ajoutées comprises ; le contrôle
`IDENTIFY` de `GatewayPreflight` aussi. La préparation (`SetupResource`) tourne toujours et compte
toujours. Un coût déclaré par le **scénario** (`ScenarioBuilder.Costs`) vaut quelle que soit la
sélection : ce que la préparation consomme ou perd, les `Cost.Note`, et les effets qui couvrent tout
le plan (destruction d'UR-125 et d'UR-135). Un coût causé par des étapes se déclare sur elles
(`ScenarioBuilder.CostsOf(coût, "1.a", "2"…)`, ou `StepBuilder.Costs`) et ne compte que si l'une
d'elles est retenue ; une étape non déclarée est une erreur de plan. `Cost.Merge` additionne les
quotas de même nom et même limite (un `QuotaCost` de 1 par étape qui crée), n'écrit qu'une fois un
effet nommé par plusieurs étapes, et met les notes après les quotas et les effets. Un quota compte
les créations **attendues** : les étapes dont le refus est attendu n'y sont pas, sauf UR-004 (toute
demande de création de salon). Sans `--steps`, `plan` affiche le
coût d'une run sans les étapes `OnRequest`, puis une ligne `on request` avec le coût de celles-ci.

### À défaire à la main

Un scénario déclare ce qu'un geste humain laisse derrière lui (`ManualUndo` : texte en alias, sans
ID ; `first` pour ce qui passe en tête) :

| Déclaration | Listé |
| --- | --- |
| `ScenarioBuilder.UndoByHand` puis `StepBuilder.Leaves` sur une étape `Human` | dès que la consigne de l'étape va s'afficher ; une étape passée, expirée ou interrompue le laisse, une étape non demandée (précondition, Gateway absente, `--steps`) ne le liste pas |
| `ScenarioBuilder.UndoPreparationByHand` | dès le début de la run : la préparation est faite avant elle et l'outil ne peut pas la vérifier. `UndoLedger.Start` l'inscrit en mémoire avant `run.start`, `JournalPreparation` écrit ensuite ses entrées `by_hand` : un journal qui refuse tout ne la fait pas perdre |

Une ligne n'est retirée que sur une annulation prouvée : `Undoes` sur une étape `Human` (le fait
attendu ou Entrée est arrivé, sans attendre la fenêtre de dispatchs), `Undoes` sur une étape `Rest`
(verdict `match`), `CleanupUndoes` sur une étape à nettoyage (nettoyage `deleted`, `restored` ou
`already-gone`). Quand une confirmation par Entrée ne prouve rien, la ligne est retirée par une
lecture : `Json.RoleWithout(rôle, bits)` juge qu'un rôle d'une liste est là sans ces permissions
(UR-135 `7.a`) ; un rôle absent ou illisible ne le prouve pas. Un geste redemandé la remet. `plan` affiche les entrées (`undo [n] …`) et les
étapes qui les laissent ou les retirent ; elles entrent donc dans `plan_hash`. Une entrée qu'aucune
étape ne laisse, `Leaves` hors d'une étape `Human` et `CleanupUndoes` sans `Cleanup` sont des
erreurs de plan.

La fin d'un timeout du bot se prouve par une écriture acceptée, jamais par une lecture : un bot en
timeout lit encore son membre et les salons (UR-194 3.e, UR-228 5.8).

`UndoLedger` tient la liste : la mémoire d'abord, puis une entrée `by_hand` au journal à chaque
changement, écrite avant la consigne. `ScenarioRunner` l'affiche (`UndoList.Lines`) :

- en **première instruction** de son `finally`, avant la fermeture de la Gateway et le nettoyage :
  aucune attente réseau entre l'arrêt et la liste, quel que soit l'arrêt (fin, Ctrl+C, Gateway,
  fusible, budget, 401, journal, exception imprévue). La console utilisée n'arrête pas la run
  (`RunCommand` passe `say`, sans `StopOnConsoleLeak`) ;
- puis `RunCommand` la redonne en **dernier**, après le nettoyage et ses échecs, moins les lignes que
  le nettoyage a retirées (« Nothing is left to undo by hand » s'il les a toutes retirées). Un
  journal qui ne se ferme pas ou un résumé qui ne s'écrit pas est dit, sans empêcher les
  `CLEANUP FAILED` ni la liste (`report` refait le résumé). Un journal qui ne se ferme pas arrête
  en plus le lancement, après la liste : aucun scénario suivant ne démarre.

`run.end` porte la liste finale (`by_hand`) ; le résumé la met dans sa section « TO UNDO BY HAND »,
avant le tableau des étapes. `report` la refait, au résumé et à la console : depuis `run.end`, ou,
après un processus tué, en rejouant les entrées `by_hand` (`UndoList.Read`). Un processus tué entre
l'annulation faite et son entrée laisse la ligne.

`PlanRenderer.Render` écrit le plan ; `PlanRenderer.Hash` est l'empreinte `plan_hash` : huit
chiffres hexadécimaux du SHA-256 du plan **entier** rendu, quelle que soit la sélection
`--steps`. Une suite de 64 caractères identiques ou plus est abrégée (`Abbreviate`).

## Exécution d'un scénario

`ScenarioRunner.RunAsync(plan, settings)`, avec un `RunState` (valeurs des `Ref` et des
secrets) :

1. La préparation est inscrite à la liste « à défaire à la main », puis `run.start`, le rejeu des
   entrées des contrôles et les entrées `by_hand` de la préparation.
2. `SetupAsync` : crée chaque ressource temporaire. La suppression est inscrite dès la réponse,
   par `OnSuccess`, **avant** toute écriture au journal, entrée `rest` comprise : un fusible sauté
   sur la réponse de création ne laisse rien derrière lui. Un salon créé est déclaré à
   `GatewayFramePrivacy.TrustChannel`. Une création dont l'effet est douteux apparaît dans
   `leftovers` avec le geste « run `sweep` » (« Restes signalés » ci-dessous).
3. Étapes sélectionnées (`ProbePlan.Select` : `--steps 3` choisit `3`, `3.a`, `3.b`, plus ce dont
   elles dépendent, « Sélection » ; sans `--steps`, tout sauf les étapes `OnRequest`). Pour
   chacune : `step.start`, marque de la capture si l'étape a une fenêtre, déclencheur, fenêtre
   de dispatchs, `step.end`. Après chaque étape, un arrêt demandé par la Gateway est levé
   (`GatewayRuntime.ThrowIfFailed`). Après une étape `Precondition` dont le verdict n'est pas
   `match`, aucune des suivantes ne s'exécute : ni requête, ni connexion, ni fenêtre ; chacune est
   `inconclusive` (« not sent: the precondition step 0.a did not hold »), sauf `NotAutomated`,
   qui garde sa raison. La run reste `completed`.
4. `finally` : la liste « à défaire à la main » s'affiche, puis `GatewaySession.ShutdownAsync`
   (connexions brutes, puis clients NetCord ; son échec est la raison d'arrêt, le nettoyage tourne
   quand même), puis `UnwindAsync`, qui déroule le registre de nettoyage à l'envers, sans jeton d'annulation. Un
   404 vaut `already-gone`, y compris pour une restauration (la ressource visée n'existe plus :
   rien à remettre), un 2xx `deleted` (`DELETE`) ou `restored` (toute autre méthode : la
   restauration d'une valeur) ; un échec est écrit avec le geste manuel. Pour une restauration, le
   geste cite la méthode, la route et le corps de la requête, références résolues (« put back
   what it changed (PATCH … with {…}) »). Une 2xx est connue par `OnSuccess` : un fusible sauté
   sur le corps rendu par la suppression la laisse `deleted`. Un fusible pendant le nettoyage le
   laisse finir, puis la run est `aborted` avec sa raison.
5. `run.end`.

Une étape qui échoue n'arrête pas le scénario : `RunState.Resolve` lève `UnresolvedException`
pour une référence sans valeur, et l'étape qui en dépend est `inconclusive`. Annulation,
`ProbeAbortException`, `RedactionFailureException` et toute autre exception donnent une run
`aborted`, nettoyage fait.

Étape `Rest` : captures définies et nettoyage de l'étape inscrit dès la réponse (`OnSuccess` sur
une 2xx), avant toute écriture au journal, entrée `rest` comprise ; de même pour chaque itération
d'une série avec `CaptureEach` et `CleanupEach`. `CaptureIfCreated` ignore un refus ; `CaptureIfMatched` ne garde rien (sans échec) si la
réponse n'est pas l'attendu principal de l'étape (`match`), qui doit exister.

**Positions de rôles** (`CaptureRolePositions(guilde, bot, out positions)`, UR-024 0.b). La capture
d'un `GET …/roles` garde le tableau `[{id, position}]` qu'un `PATCH` de positions reprend : les rôles
sous celui du bot (`tags.bot_id`), `@everyone` exclu (`ScenarioRunner.Positions`). Le trou
`CapturedArray(ref)` de `ProbeJson` le rend tel quel (`plan` montre son étiquette) ; il ne prend
qu'une `Ref`, jamais un `SecretRef`. UR-024 l'inscrit en `Cleanup` de 1.b et de 7.b : le corps du
rétablissement, à la console comme au journal, porte les ID bruts des rôles. Un run tué les laisse
renumérotés, `sweep` ne le rétablit pas. L'attendu `Json.BotRoleAtLeast(bot, n)` juge que le rôle
propre du bot est à la position `n` ou au-dessus.

**Position d'un rôle** (`CaptureRolePosition(rôle, out position)`, UR-216 2.f et 2.i). La capture
d'un `GET …/roles` garde la `position` de ce rôle ; ce n'est ni une cible autorisée ni une
ressource au journal. Elle sert à la fin d'un geste qui glisse un rôle : au-dessus, le rôle glissé
prend au moins la position qu'avait celui du bot (`AtLeast`) ; redescendu, au plus celle que le
bot a alors (`AtMost`). Un renommage ou un autre changement du rôle ne finit pas le geste. Avec
`onlyIfMatched` (2.i), rien n'est gardé d'une réponse autre que l'attendu principal : le geste qui
dépend de cette position n'est pas demandé ; 2.f garde la sienne dans tous les cas, 2.h ne tenant
pas au masque du rôle temporaire.

**Objet indexé par ID** (`data.resolved.channels`). `Json.Entry(ref, chemin, valeur)` s'applique au
chemin de l'objet : il lit l'entrée dont la clé est l'ID de `ref`, puis y juge `valeur` au `chemin`
(`$` pour l'entrée elle-même). Il vaut pour un attendu REST comme pour un dispatch ; une entrée
absente ne satisfait rien, `Json.Absent` compris. UR-033 juge ainsi l'entrée du salon choisi (1 :
`$room` ; 3.run : le DM) et UR-125 celle de `$CH2` (1.run) ; le group DM de 7.run reste observé, son
ID n'étant pas connu avant le geste.

**Élément d'une liste par son ID** (`channels` de `GUILD_CREATE`). `Json.Item(ref, chemin, valeur)` lit
l'élément dont `id` vaut l'ID de `ref`, puis y juge `valeur` au `chemin` ; sans cet élément l'attendu est
faux, même `Json.Absent`. Un écart ne cite que l'élément, pas la liste. UR-010 10.f.

**Restes signalés.** Une requête qui a pu créer ou changer quelque chose sans que son nettoyage
soit inscrit ajoute un `leftover` : création temporaire, étape à `Cleanup` ou itération à
`CleanupEach`, jamais un `GET`. Deux voies :

- réponse lue sans exception et douteuse (`ScenarioRunner.Doubt`) : `RestFailure.Network` (délai
  dépassé, erreur réseau) ou statut 5xx (« server error 502 »). `Refused` et `RateLimited` n'en
  laissent pas. Un 5xx que l'attendu de l'étape ou une de ses alternatives nomme n'en laisse pas
  non plus : l'auteur du scénario connaît cette réponse et ce qu'elle fait. Aucun scénario n'en
  nomme aujourd'hui ; le 500 observé par UR-009 6.a tombe sur une étape sans `Cleanup` propre
  (les salons qu'elle vise sont ceux que les étapes 1 suppriment), donc sans reste ;
- exception à l'envoi, sauf quand `SendTrace.MayHaveTakenEffect` l'exclut : `ProbeAbortException`
  (401 inattendu, budget épuisé), requête pas encore partie, ou statut 3xx/4xx reçu. Partie sans
  réponse, répondue 2xx ou 5xx, ou transport qui ne dit rien : signalée.

Le geste (`CutShort`, `CreationCutShort`) ne propose `sweep` que pour ce qu'il retrouve
(`SweepCanFind`) : un salon, un rôle, une commande (de guilde ou globale), un emoji (de guilde ou
d'application) ou un sticker créés par un `POST` sous un nom que `sweep` retient
(`SweepCommand.IsOfARun` ; pour un sticker, le champ `name` du formulaire). Sinon (DM, timeout, mute,
ajout d'un membre, message, réglage) il dit que `sweep` ne le trouve pas, quoi vérifier (le titre de
l'étape, ou la route de la création temporaire) et la requête qui défait.

**Images des emojis** (`Scenarios/Ur077Images.cs`, `EmojiImages`) : un PNG, un GIF animé, un WebP
animé et un WebP fixe de 128×128, opaques et en aplats, écrits dans le code, et le PNG incompressible
de 320×320 d'UR-078 4 (`IncompressiblePng`, environ 300 Kio, engendré par `NoisePng`). Le journal en
garde le type et la longueur (`BodySanitizer`). `plan` abrège une image de 2000 caractères base64 ou
plus en `<N chars, sha256 …>` (`PlanRenderer.AbbreviateImages`). `BodySanitizer.Body` remplace les
images `data:` d'un corps JSON **avant** de juger sa longueur : le corps d'UR-078 4 (environ 410 000
caractères) n'est donc pas tronqué et ne laisse aucun base64 au journal.

**Fichiers engendrés** (`Scenarios/GeneratedImages.cs`) : octet par octet, sans compresseur (blocs
deflate « stored »), pour que les octets, et l'empreinte d'un plan, soient les mêmes sur toute machine.
`Png(taille)` (palette de deux couleurs), `AnimatedPng` (`acTL`, deux images d'une demi-seconde),
`AnimatedGif` (deux images, un code « clear » tous les deux pixels, sans table LZW), `Lottie()` (un
carré de 320×320), `NoisePng` (RVB pseudo-aléatoire à graine fixe, incompressible, 8 ou 16 bits par
canal) et `Jpeg` (un gris uni en JPEG « baseline », deux bits par bloc de 8×8). UR-080 envoie des carrés
de 320×320 ; son 4.h prend le `NoisePng` de 16 bits (environ 600 Kio), qui ne dépasse que la limite de
taille.

Un reste est identifié par la requête qui le défait (`UndoKey`) : listé une seule fois, et pas du
tout si un nettoyage inscrit la couvre (`ScenarioRunner.Covers`) : la même requête (le timeout retiré
après chaque étape 6 d'UR-019, par exemple), ou la même méthode et la même route avec un corps qui
écrit tous les champs du sien (la description rendue par 0.a d'UR-092 couvre sa remise à `null`). Si ce
nettoyage échoue, c'est son geste qui est listé.

Étape `Human` (`HumanStepRunner.RunAsync`) : une référence de la consigne ou de la fin attendue sans
valeur (capture manquée, clé facultative absente, aucune guilde sur le shard) rend l'étape
`inconclusive` tout de suite (« not asked: … »), sans consigne ni attente. Sinon la marque de la
capture du handle est prise avant la consigne ; la console dit le geste, le compte et le délai. L'attente finit sur le premier dispatch
gardé (jamais une frame `dropped`) qui correspond, du bon compte et, avec `In`, du bon salon ; un
autre compte ou un autre salon est journalisé `ignored` (et, pour le salon, redit à
l'utilisateur) sans arrêter l'attente. Un dispatch qui ne nomme aucun compte compte, sauf pour une
interaction (`InteractionCompletion`) : sans auteur, elle est `ignored`. `skip` puis
Entrée passe l'étape ; la ligne est lue par `IProbeConsole.WaitLineAsync`, et le fait l'emporte sur
une ligne arrivée en même temps. Avant la consigne, `IProbeConsole.DiscardTypedLines` jette les
lignes déjà complètes, pour qu'une Entrée tapée entre deux gestes ne réponde pas au suivant.
`WriterConsole` lit tant qu'une ligne vient tout de suite, garde la lecture qui attend et ne jette
pas la fin de l'entrée. Chaque lecture a son fil, et `WriterConsole.Read` ne rend la main qu'une fois
ce fil démarré : un démarrage tardif (machine chargée) n'est pas pris pour une entrée vide
(`HumanStepTests.WriterConsole_Discard_DecidesOnlyOnReadsWhoseThreadRuns` lit l'état de chaque
lecture jugée). « Tout de
suite » est jugé par une fonction injectable du constructeur (`returnsAtOnce`) : par défaut 100 ms
de temps réel, seul moyen de savoir si une vraie entrée a une ligne ; les tests répondent d'après ce
qu'ils ont tapé, sans horloge. Limite : un fil démarré puis suspendu plus de 100 ms avant de rendre
une ligne déjà tapée laisse cette ligne à la prochaine consigne. Passée, expirée ou sans handle
connecté : `inconclusive`, et les étapes qui citent ses captures le sont aussi. Ctrl+C interrompt la
run, nettoyage fait.

Étape `NetCord` (`NetCordStep.SendAsync`) : la réponse jugée est celle du transport, pas celle que
NetCord a lue. Ce que la méthode rend ou lève est un relevé `NetCord` (« returned null », « returned
an InteractionCallbackResponse (resource message: present) », « threw RestException » : le type
seul) ; une 2xx que NetCord ne sait pas lire écrit en plus `netcord.log`. Ce que lève le
**transport** (fusible, journal, abandon) n'est pas un résultat de l'étape :
`NetCordRequestHandler.TransportFailure` le garde, que NetCord l'avale ou l'enveloppe, et
`NetCordStep` le relance tel quel, donc la run s'arrête comme pour une étape `Rest`. Les relevés
sont écrits après l'appel : un journal qui échoue là arrête aussi la run.

`Wait` avec `since` sans interaction reçue (geste passé) : rien n'est attendu, `inconclusive`.

**DM ouvert par la run** (`ScenarioRunner.TrustDirectMessage`) : la réponse 2xx d'une étape
`POST /users/@me/channels` vers un `Users:*` déclare le salon à `TrustChannel`.

Série (`RunSeriesStepAsync`) : un `rest` par
itération, **une** `expectation` pour l'étape (« all N iterations as expected », ou la première
itération qui diffère, son rang et le nombre de celles qui diffèrent), plus une `expectation`
`inconclusive` par cause (itération non résolue ou 5xx non prévu ; échec réseau, qui arrête la
série). `Observe` écrit `nom[i]`, et `ObserveShape` de même, la forme seule (`ScenarioRunner.Observed`, partagé
avec `WriteObservations`). Avec `UntilRefused(refus)`, le premier 4xx est jugé par `refus` et
**arrête la série** (une limite dont les refus comptent dans le quota) ; l'observation « requests
accepted before the first refusal » en donne le rang, et une série finie sans refus est un
`mismatch`. L'attente de la série conforme cite le refus attendu et le rang de la requête refusée.

## Capture Gateway

`GatewaySession` exécute les étapes Gateway d'une run sur un `GatewayRuntime`, créé par
scénario : journal, `GatewayHostPolicy`, `GatewayFramePrivacy`, compte des `IDENTIFY`, étape
courante, cause d'arrêt (`Fail`, `ThrowIfFailed`). Les deux voies écrivent les mêmes entrées
(`GatewayJournal`), avec `transport` valant `netcord` ou `raw`.

### Voie NetCord

- `LiveGatewayTransports.CreateClient(GatewayClientSpec, HandleCapture)` construit un
  `GatewayClient`, ou un `ShardedGatewayClient` si le handle a plusieurs shards, avec :
  `CapturingWebSocketConnectionProvider` autour du `WebSocketConnectionProvider` de NetCord (un
  par shard) ; `RestClientConfiguration.RequestHandler = new RefusingRestRequestHandler()` ;
  `HandleLogger` ; pour le client shardé, `TotalShardCount` et `MaxConcurrency`, donc aucun
  `GET /gateway/bot` par NetCord.
- `RefusingRestRequestHandler.SendAsync` lève `ProbeGuardException` ; `AddDefaultHeader` ne
  garde rien (le type n'a aucun champ).
- `CapturingWebSocketConnection` délègue tout et journalise : `OpenAsync` (hôte contrôlé
  d'abord), une entrée par frame (fragments réunis jusqu'à `EndOfMessage`), `CloseAsync`,
  `Abort`, close du serveur (`by` : `server`, `client`, `error`). Avant de transmettre un op 2,
  elle attend le créneau d'`IDENTIFY`, puis le compte ; s'il est refusé, elle abandonne la
  connexion et lève.
- `HandleCapture` garde, par handle, les frames reçues (`CapturedFrame`, avec `Dropped`) et les
  closes ; `OnFrame` prend la décision de confidentialité, écrit l'entrée, autorise l'hôte du
  `resume_gateway_url` d'un `READY`, arrête la run sur un `GUILD_CREATE` hors liste blanche.
- `HandleLogger` écrit `netcord.log` pour un message de niveau `Warning` ou plus.

`GatewaySession.ConnectAsync` : crée le client, le démarre, attend `READY` sur chaque shard
pendant `ReadyBudget` (30 s plus 5,5 s par shard), puis, avec l'intent `GUILDS`, autant de
`GUILD_CREATE` que les `READY` annoncent de guildes (15 s ; s'il en manque, `observation`
« guilds after READY », sans échec). Sans `READY` : `inconclusive`, avec le close code. Un
handle ne se connecte qu'une fois. `DisconnectAsync` ferme (1000) et attend la fin des
connexions (10 s).

**Compression** (UR-060). Chaque `Connect` essaie d'abord `GatewayCompressionMode.Uncompressed`
(`compress=uncompressed`). Si aucune frame n'est arrivée et qu'une connexion s'est terminée, le
client est disposé et reconstruit **une fois** en `ZLibStream` : `ZLibGatewayCompression`
enveloppée par `CapturingGatewayCompression`, qui journalise chaque message décompressé (la
connexion ne journalise alors plus les frames reçues). Une `observation`
« compress=uncompressed » le dit. La première `Connect` réussie d'une run écrit l'`expectation`
de sujet `gateway.compression` (`ReportCompression`) : `match` si `HELLO` puis `READY` sont
arrivés en JSON texte sans close du serveur, `mismatch` sinon. Le premier essai n'a envoyé
aucun `IDENTIFY`. L'outil ne distingue pas un refus de la compression d'une panne réseau.

**Attentes sur une capture.** Toute attente passe par `HandleCapture.WaitUntilAsync`, qui lit le
temps écoulé puis la version avant d'évaluer la condition : elle n'abandonne jamais sur un état
plus ancien que l'instant qui clôt le délai. `WaitForChangeAsync` n'est appelée que par elle et par
`CollectWindowAsync` (vérifié par `LiveSessionIsolationTests`) ; son délai est arrondi à la
milliseconde supérieure (un délai plus court serait tronqué à zéro et l'appelant, qui boucle,
tournerait à vide). Un arrêt de la run réveille les attentes (`GatewayRuntime.OnFail`).

### Fenêtres de dispatchs

`DispatchWindowBuilder` : `Scope(ref…)`, `InOrder(…)`, `AnyOrder(…)`, `Never(…)`, `AtMostOnce(…)`,
`Or(label, …)`, `Window(quiet, max)` ; `Dispatch.Named(nom)` puis `Where(chemin de d, Json.…)`, `OnShard(n)`,
`Observing(chemins)`.

- La marque est prise **avant** le déclencheur (`GatewaySession.MarkOf`) ; sur une étape
  `Connect`, la fenêtre part du début de la connexion.
- `CollectWindowAsync` ferme la fenêtre après `Quiet` (2 s) sans dispatch **de la portée**,
  `Max` (15 s) au plus, ou dès qu'une connexion du handle se termine. L'horloge est lue avant la
  liste des frames : la fenêtre ne se ferme pas sur une liste plus ancienne que l'instant qui la
  clôt.
- Portée (`DispatchEvaluator.InScope`) : `guild_id`, `channel_id`, ou `id` d'un event
  `CHANNEL_*` ou `GUILD_*`, parmi les `Ref` ; sans `Scope`, tout dispatch. Une frame `Dropped`
  n'est jamais dans la portée.
- `InOrder` : sous-suite ordonnée ; `AnyOrder` : au moins deux dispatchs d'events **différents**
  (`ScenarioException` sinon), dans un ordre quelconque entre eux, après ce qui est déclaré avant et
  avant ce qui est déclaré après (`DispatchExpectation.Unordered`, `Groups()`) ; `Never` : aucun
  dispatch correspondant ; une alternative reconnue reste un `mismatch`. Le plan et le journal
  écrivent un groupe `(A and B, in any order)` (`GroupTexts()`).
- `AtMostOnce` (`DispatchExpectation.Single`) : un second dispatch correspondant dans la fenêtre est
  un `mismatch` (« un seul `THREAD_LIST_SYNC` »). Il ne dit rien de l'arrivée du premier : sans
  `InOrder`, c'est une `ScenarioException`. Le plan écrit `at most once …`, le journal `at_most_once`.
- `mismatch` sans alternative alors qu'une connexion s'est terminée ⇒ `inconclusive`. Handle
  non connecté ou déclencheur non exécuté ⇒ `inconclusive`.
- Fenêtre ouverte à une étape antérieure (`DispatchSpec.Since`) : `ScenarioRunner` garde la marque
  de cette étape (`_origins`), vide si elle n'a pas été jouée (geste passé, étape retenue ou non
  sélectionnée) ⇒ `inconclusive`. Une connexion terminée depuis ⇒ `inconclusive` aussi pour une
  alternative et pour un `match` qui porte un `Never`.
- `match` d'un attendu principal qui porte un `Never`, avec une frame illisible (ni `op` ni `t`)
  dans la fenêtre ⇒ `inconclusive`, la frame parmi les preuves (`EvaluateDispatchesAsync`). Une
  alternative ou un `mismatch` ne sont pas rétrogradés ; le résumé compte les frames illisibles par
  étape (`## Unreadable frames`, `SummaryWriter.AppendUnreadable`).
- Entrée `expectation` de sujet `gateway`, avec `window_ms` ; `Observing` écrit une
  `observation` `NOM.chemin`.

### Voie brute

`RawGatewayConnection` au-dessus d'un `IRawSocket` : une tâche de lecture garde chaque
événement (`RawEvent.Frame`, avec `Dropped`, ou `RawEvent.Close`) dans une file ; une connexion
laissée ouverte ne perd rien. Chaque événement porte son instant de réception (`ReceivedAt`,
horloge de la run). `IRawSocket.OnReadingEnded` signale la fin de la lecture (sans effet sur la
vraie socket).

- `RawExchangeBuilder` : `Open(query?)`, `Send(frame)`, `Expect(…)` (`ExpectOp`,
  `ExpectDispatch`, `ExpectClose`), `Collect(nom, durée)`, `Capture(path, out …)`, `Abort()`,
  `CloseClient(code)`. `Frames` : `Identify(TokenKind, intents, shard)` (`.With(champ, json)`
  remplace ou ajoute un champ de `d`, `.Without(champ)` l'omet ; `intents: null` omet le champ),
  `Resume(token, session, SeqSpec)` (`SeqSpec.Literal(n)` ou
  `SeqSpec.LastOf(connexion, +1000)` ; `.With(champ, json)`, `.Without(champ)`), `Heartbeat`, `Op`, `Text`,
  `Binary(frame)`, `Targeting(op, d)`. `Frame` : `Op`, `Dispatch`, `Close`, `Quiet`,
  `NoDispatch`.
- **Frames qui citent un ID** : `Frames.Targeting` (`TargetingFrame`, `d` en `ProbeJson` :
  `{"guild_id": {{guild}}}`) est la seule frame qui nomme un ID, et seulement en op 4 ou op 8.
  `FrameTargets.Refusal` juge le `d` : `guild_id` est une guilde de la liste blanche (`Guilds:*`)
  ou `1` ; `user_ids` (une valeur ou une liste) sont le bot, des comptes `Users:*` ou `1` ;
  `channel_id` est un ID ou `null` ; aucune autre propriété ne contient d'ID. Tout `channel_id` est
  admis parce que l'op 4 ne déplace que le bot, dans une guilde de la liste blanche : la frame ne vise
  aucun compte et n'écrit rien dans le salon, et UR-144 vise exprès un salon textuel et un salon
  inexistant. Les valeurs sont des
  chaînes, et un nom écrit deux fois est jugé deux fois. Une valeur citée qui n'est pas faite de
  chiffres est refusée : aucune frame ne peut porter un jeton.
  - Au plan (`StepBuilder.CheckFrame`, `CheckCitedFields`) : la même garde sur des valeurs de
    remplacement, pour qu'une référence mal placée soit une erreur de plan ; aucune mention ; une
    frame écrite en texte (`Op`, `Text`, `.With`) qui contient 15 chiffres de suite, même échappés,
    est une erreur de plan (`FrameTargets.HoldsLiteralId`).
  - À l'envoi (`GatewaySession.RenderTargeting`) : la garde sur les vraies valeurs. Un refus
    (`ProbeGuardException`) n'envoie rien et rend l'étape `inconclusive`.
  - `plan` écrit la frame avec les alias. `Binary` la refuse.
- **Message binaire** : `Frames.Binary` (`BinaryFrame`) envoie le texte d'une autre frame dans un
  message binaire (`IRawSocket.SendBinaryAsync`). Le journal écrit **le texte**, jamais un
  encodage des octets, avec `binary: true` : le masquage le lit comme une frame texte. Un
  `IDENTIFY` binaire est compté et espacé comme un autre. `Binary` refuse un `RESUME` et un
  `HEARTBEAT` à `SeqSpec.LastOf` : le plan ne contrôle pas leurs références dans l'enveloppe.
- Un `IDENTIFY` ne lit le jeton que s'il l'envoie (ni `.With("token", …)` ni
  `.Without("token")`) ; un `RESUME` le lit toujours, même avec `.With("token", …)`, sauf
  `.Without("token")`.
- `ResumeFrame.Without("seq")` : le `seq` n'est ni envoyé ni résolu ; `GatewayScope` ne demande
  alors pas que la connexion qu'il nomme ait été ouverte, et un `seq` jamais reçu ne retient pas
  la frame (`GatewaySession.RenderFrame`).
- Le plan compte comme `IDENTIFY` un `Frames.Op(2, …)`, comme la run.
- `Abort()` coupe sans closing : la session reste reprenable. `CloseClient(code)` ferme du côté
  client ; 1000 comme 1001 terminent la session. Un `Capture` suivi du `Resume` qui l'utilise,
  dans le même échange, est permis (`StepBuilder.Raw` le vérifie au plan).
- `Open` n'ouvre que `wss://gateway.discord.gg/` suivi de la query du scénario
  (`?v=10&encoding=json` par défaut) : un scénario ne choisit pas l'hôte.
- **Jeton** : la frame décrit `TokenKind.Bot` ou `TokenKind.Invalid` ; `RenderFrame` lit le
  vrai jeton par `ProbeCredentials.BotTokenForGateway`. `GatewayConstants.InvalidToken` a la
  forme d'un jeton dont le premier segment encode l'ID `1` ; elle est inscrite au registre
  (alias `invalid-token`) à la création de `GatewaySession`.
- **Heartbeat** : pendant un échange (`BeginExchange` … `EndExchange`), l'outil ne bat pas.
  Entre deux échanges, `HeartbeatLoopAsync` bat à 90 % de l'intervalle de `HELLO` et répond à
  un op 1 ; ces frames et leurs op 11 portent `auto: true` et n'entrent dans aucune attente.
  `RawHeartbeat.Manual` ne bat jamais. La tâche de lecture démarre elle-même la boucle, qui
  arme son premier intervalle avant que `HELLO` soit lisible : l'intervalle compte à partir de
  `HELLO`. Il est arrondi à la milliseconde supérieure (nul, la boucle tournerait à vide sur la
  tâche de lecture).
- **Fenêtre jugée à la réception** (`NextAsync(depuis, fenêtre)`, pour `ExpectAsync` et
  `CollectAsync`) : un événement reçu dans la fenêtre est lu même si l'échange y vient après
  sa fin ; un événement reçu après reste dans la file pour la lecture suivante. La réception est
  l'instant où la tâche de lecture date le message ; elle publie avant cela qu'elle en tient un,
  et une fenêtre close sur une file vide attend qu'elle l'ait rangé. Une annulation est
  observée même quand un événement attend déjà.
- **Attente** (`GatewaySession.ExpectAsync`) : lit l'événement suivant, 10 s au plus (la durée
  pour `Frame.Quiet`) ; rien reçu ⇒ `inconclusive`. `IsSkippable` saute, sans les comparer : les
  dispatchs (op 0) que l'attente ne nomme pas, sauf `READY` et `RESUMED` ; et **toute** frame
  `Dropped`, même pour `Frame.Op(0)`, qui n'en saute aucune autre. Un autre opcode ou un close
  n'est jamais sauté. Les frames sautées sont dans `skipped` et `observed_text`
  (`(skipped: GUILD_CREATE ×2)`).
- `Frame.Quiet(d)` : `match` si rien d'autre que des dispatchs sautés n'arrive pendant `d` ; sinon
  `mismatch`, qui nomme l'alternative du silence (`.Or("…", Frame.Op(9))`) si ce qui est arrivé la
  remplit. Pour observer plus longtemps qu'un intervalle de heartbeat, une étape `Wait` puis un
  `Quiet` court : l'outil ne bat pas pendant un échange, et la file garde ce qui est arrivé
  pendant l'attente.
- `Frame.NoDispatch(nom, d)` : `Quiet` saute les dispatchs, et ne peut donc pas dire qu'un dispatch
  n'est pas venu. Celle-ci compare les dispatchs de ce nom : en recevoir un est un `mismatch`, les
  autres sont sautés.
- `Collect` relève opcode et nom d'event, jamais un payload.
- `Capture` lit la dernière frame comparée, jamais une frame `Dropped`
  (`RawAction.CaptureFromLast`) ; `FrameEvaluator.Check` ne lit pas non plus le payload d'une
  frame écartée.
- Connexion fermée par le serveur entre deux échanges ⇒ échange suivant `inconclusive`, avec le
  code et le `seq` du close.

### Budget et espacement des `IDENTIFY`

`GatewaySettings(PlannedIdentify, MaxConcurrency, IdentifySpacing, Slack)` : espacement de
5,5 s (`DefaultSpacing`), `Slack` de 10.

- **Ordre, sur les deux voies** : attendre le créneau (`WaitIdentifySpacingAsync`), compter
  (`CountIdentify`), envoyer. Voie NetCord : dans `CapturingWebSocketConnection.SendAsync`,
  donc aussi pour les shards suivants d'un `Connect` et les reconnexions de NetCord (NetCord
  envoie une frame en un seul message : rien n'en est parti quand l'attente commence). Voie
  brute : dans `RawGatewayConnection.SendAsync`.
- **Compte** : `CountIdentify` refuse l'`IDENTIFY` qui porterait le total au-delà du plan plus
  `Slack`, et tout `IDENTIFY` d'une run déjà en échec. Voie NetCord : frame journalisée
  `refused: true`, connexion abandonnée. Voie brute : frame ni envoyée ni journalisée.
  `run.end` porte `identify` (partis) et `identify_refused`. Le seuil d'arrêt vaut par
  scénario.
- Le délai d'attente du créneau est arrondi à la milliseconde supérieure (tronqué, un reste
  sous la milliseconde ferait reboucler `TryClaim` sans attendre).
- **`IdentifyPacer`** : un par lancement, créé par `RunCommand` et passé au `GatewayRuntime` de
  chaque scénario (sans pacer, le runtime crée le sien : les tests). Instants en durées
  monotones depuis sa création (`TimeProvider.GetTimestamp`).
  - `Reserve` : créneau de l'appelant, le plus tardif de « maintenant » et de la fin du créneau
    précédent.
  - `TryClaim` : au réveil, compare au dernier `IDENTIFY` réclamé et enregistre celui-ci, sous
    un seul verrou ; écart trop court ⇒ rend le complément, que l'appelant attend avant de
    recommencer.
  - `Confirm` / `Unclaim` : appelés par `CountIdentify` selon qu'il accepte ou refuse. Un seul
    emplacement d'annulation (`_undo`) suffit parce qu'`Unclaim` n'est atteint que run en
    échec ; ne pas l'appeler ailleurs, ni ajouter un claim non suivi de `CountIdentify`.
  - `Release` : rend le créneau d'une attente annulée s'il est encore le dernier réservé (le
    jeton que NetCord passe à l'envoi est annulé quand la connexion tombe).
- `GatewaySession.ConnectAsync` n'attend pas lui-même le créneau : une seconde attente
  doublerait le délai.
- Une run en échec n'attend pas ; un échec pendant l'attente la termine.
- Entrée `gateway.wait` : cause `identify-spacing` (créneau) ou `identify-spacing-late`
  (complément, écrit à partir de 1 ms). `run` dit aussi à la console chaque attente de créneau
  (`GatewayRuntime.Notify` : « [wait] 5.5 s before the IDENTIFY of bot »), pas les compléments.
- `plan` annonce 5,5 s par `IDENTIFY` après le premier d'un scénario ; l'attente du premier
  après le scénario précédent n'y est pas comptée.

### Gardes

- **Hôte** (`GatewayHostPolicy.Check`) : URI `wss`, port par défaut, sans `userinfo`, hôte
  `gateway.discord.gg` ou celui d'un `resume_gateway_url` (`wss`) reçu dans un `READY` de la
  run, sur l'une ou l'autre voie. Chemin et query libres. Contrôle avant l'ouverture, dans le
  décorateur et dans `RawGatewayConnection.OpenAsync`. Un refus **arrête la run**.
- **`GUILD_CREATE` hors liste blanche** (`GatewayFramePrivacy.IsForeignGuildCreate`) : arrête la
  run sur les deux voies ; la frame est journalisée sans payload.
- **Cibles d'une frame envoyée** (`Gateways/FrameTargets.cs`, pur, relu ligne à ligne comme
  `TargetPolicy`) : « Voie brute », « Frames qui citent un ID ».
- Un arrêt est constaté au prochain contrôle, au plus tard à la fin de l'étape ; les connexions
  sont fermées, puis le nettoyage REST est déroulé.

### Payloads de tiers

`GatewayFramePrivacy.Screen(frame, inbound)` est l'unique entrée d'une frame reçue : il rend un
`ScreenedFrame` (la frame à lire, `DropReason`, `Filtered`), et le journal, les attendus, les
captures, les relevés, les gestes, le résumé et la console ne lisent que lui. Il applique d'abord
`DropReason`, qui rend la raison pour laquelle le payload entier n'est pas écrit, ou `null`, puis,
sur une frame reçue et gardée, le filtre des membres (ci-dessous). L'entrée garde `op`, `t`, `s` et
porte `dropped`.

| Ordre | Cas | `dropped` |
| --- | --- | --- |
| 1 | frame reçue illisible (pas un objet JSON, plus de 64 niveaux, ou un nom de propriété répété dans un objet) | `unreadable` |
| 2 | autre qu'un dispatch avec un objet `d` | gardée |
| 3 | dispatch de guilde (`guild_id`, ou `id` de `GUILD_CREATE`/`UPDATE`/`DELETE`) | gardé si la guilde est dans la liste blanche, sinon `foreign-guild` |
| 4 | `READY`, `RESUMED` | gardés |
| 5 | dispatch sans guilde qui nomme un compte inconnu | `foreign-dm` |
| 6 | dispatch sans guilde, tous les comptes nommés connus | gardé |
| 7 | dispatch sans guilde, aucun compte nommé, un salon | gardé si le salon est connu, sinon `unknown-private-channel` |

- **Comptes connus** : le bot (`BotId`) et les `Users:*`. **Compte nommé** : objet utilisateur
  (`id` et `username`), tout `id` sous une clé d'`AccountKeys` (`user`, `author`, `recipients`,
  `mentions`, `member`), champ d'`AccountIdFields` ou clé finissant par `user_id` ou `user_ids`
  (chaîne, nombre ou tableau). Parcours récursif ; au-delà de 32 niveaux, compte inconnu.
- **Salon** : `channel_id`, ou `id` d'un `CHANNEL_*` autre que `CHANNEL_PINS_UPDATE`.
  **Salons connus** : `Channels:*`, salons créés par la run et DM qu'elle ouvre avec un `Users:*`
  (`TrustChannel`), salons **appris** d'un dispatch **reçu** et gardé dont tous les acteurs de
  premier niveau (`author.id`, `user.id`, `user_id`, `recipients[].id`) sont des comptes configurés.
  Une mention, un message cité, un objet imbriqué, le bot seul ou une frame envoyée n'apprennent
  rien.
- **Jetons des dispatchs** (`GatewayRuntime.RegisterSecrets`) : `d.token` d'un dispatch
  (`interaction-token` pour `INTERACTION_CREATE`, `gateway-token` sinon) est inscrit au registre à
  la réception, sur les deux voies, **avant** l'entrée, la comparaison et la capture. De même
  `d.code` d'un `INVITE_CREATE` ou d'un `INVITE_DELETE` (`invite`), qui peut précéder la réponse
  qui crée l'invitation.
- **Une décision par frame.** `DropReason` apprend, donc n'est pas idempotente : `Screen` est
  appelé une fois à la réception (`HandleCapture.OnFrame`, `RawGatewayConnection.Handle`) et
  la réponse voyage (`GatewayJournal.Frame`, `CapturedFrame.Dropped`, `RawEvent.Frame.Dropped`).
  Un nouveau chemin qui lit une frame reçue passe par `Screen` et ne garde pas l'original.
- Une frame écartée n'est jamais comparée ni capturée, sur aucune des deux voies. Un `Never`
  ne dit donc rien d'un dispatch écarté : l'analyse lit les entrées qui portent `dropped`.
- Une frame **envoyée** illisible reste journalisée en texte.

**Présences, états vocaux et membres de tiers** (MP-01P). La liste blanche laisse passer tout
dispatch de ses guildes, donc aussi ce qui parle d'un autre membre. `Screen` l'écarte, dans
**toutes** les guildes, quand le compte n'est ni le bot ni un `Users:*` :

| Dispatch | Compte lu à | Écarté |
| --- | --- | --- |
| `PRESENCE_UPDATE`, `GUILD_MEMBER_ADD`, `_UPDATE`, `_REMOVE` | `user.id` | le payload entier : `dropped: "third-party"` |
| `VOICE_STATE_UPDATE`, `VOICE_CHANNEL_EFFECT_SEND` | `user_id` | idem |
| `GUILD_CREATE` | `members[].user.id`, `presences[].user.id`, `voice_states[].user_id` | l'élément |
| `GUILD_MEMBERS_CHUNK` | `members[].user.id`, `presences[].user.id` | l'élément |
| `THREAD_MEMBERS_UPDATE` | `added_members[].user_id` (porte `member` et `presence`), `removed_member_ids[]` (ID nus) | l'élément |
| `THREAD_LIST_SYNC` | `members[].user_id` (Discord n'y met que les adhésions du bot) | l'élément |

- Un élément n'est gardé que si l'ID est une **chaîne** connue à ce chemin **et** que tout autre
  compte qu'il nomme est connu. Forme inattendue (liste qui n'en est pas une, élément sans ID,
  `d` qui n'est pas un objet) : écartée. Avant que `BotId` soit connu, le bot l'est aussi.
- **Trace neutre** : un payload écarté entier porte `dropped: "third-party"` et la frame rendue
  n'a plus de `d` ; des éléments retirés donnent `filtered` (un nombre par liste, ni ID ni nom).
  Une liste vidée reste une liste vide : « absent » et « écarté » se distinguent. Le résumé les
  totalise par étape (`## Left out (third parties)`).
- **Ce que l'analyse ne voit plus** : les index (`members[1]`, `presences[0]`) et les comptes de
  dispatchs ne portent que sur le bot et les `Users:*`. `member_count` et les champs qui ne sont
  pas ces listes restent tels que reçus.

**Tout ce qui est écrit** (MP-01T, renforce 15E). `JournalWriter` passe **chaque entrée** par
`ThirdPartyFilter.Filter` (`Journal/ThirdPartyFilter.cs`) : réponses et requêtes REST, payloads
Gateway, relevés, attendus, ressources. Le filtre ci-dessus reste : il agit avant, sur ce que les
attendus Gateway lisent. Celui-ci ne connaît ni route ni event, seulement des formes, pour qu'un
payload imprévu échoue du côté sûr. **Comptes connus** : le bot, les `Users:*`, `ApplicationId`,
`SecondBot:ApplicationId` et l'ID inventé des scénarios (`TargetPolicy.Sentinel`).

| Forme d'un compte inconnu | Écrit à la place |
| --- | --- |
| objet utilisateur : `username`, ou `id` sous `user`, `author`, `recipients`, `mentions`, `inviter`, `target_user`, `creator`, `users`, `nicks` | la trace |
| objet avec `user_id` (état vocal, membre de fil, saisie, réaction, audit) | la trace |
| objet dont l'`author` est un tiers (message, cité ou `resource.message` compris) : contenu, embeds et pièces jointes partent avec lui | la trace, avec `id`, `timestamp`, `edited_timestamp`, `pinned`, `flags` |
| objet avec un `user` tiers et sans `name` (membre, ban, présence, votant, `interaction_metadata`) | la trace |
| objet avec un `member.user` tiers, sans `author` ni `user` connu : interaction d'une guilde (options, valeurs de modal et de menu, `locale` partent avec elle), résultat de recherche de membres | la trace |
| membre sans `user` (`resolved.members`, `member` d'un message), rattaché par sa clé, son `user_id` ou le champ voisin | la trace |
| champ qui désigne un compte (`AccountIdFields`, `*user_id(s)`, `creator_id`, `not_found`, `removed_member_ids`, `participants`, `tags.bot_id`), `authorizing_integration_owners["1"]`, surcharge de permission d'un membre | le `ref` |
| entrée d'audit (`action_type`) : `target_id`, sauf pour une action qui vise autre chose qu'un compte (liste `ActionsOnNoAccount` ; une action inconnue vise un compte), et `options.id` d'une surcharge de membre | le `ref` ; d'une cible tierce, `changes` et `reason` en trace sans `ref` |
| `message_snapshots[].message` (message transféré, sans auteur) | trace **sans** `ref`, avec `type`, `timestamp`, `edited_timestamp`, `flags` |
| `account` d'une intégration (compte personnel chez le service) | trace sans `ref` |
| son ID ailleurs dans l'entrée ou plus tard (chemin, query, capture, clé d'une table) | le `ref` |

- **Trace** : `{"dropped":"third-party","ref":"third-party#n"}`, plus, s'ils y sont, `type`,
  `guild_id`, `channel_id`, `message_id`, `guild_scheduled_event_id`, `join_source_type` et
  `joined_at` (UR-028 ordonne les membres par leur arrivée), et, sous `member`, la trace de son
  membre (`members[0].member.joined_at` se lit donc). Une liste garde sa longueur et son ordre ; un même compte garde le
  même `ref` dans un journal, sans ID, nom ni avatar. L'entrée porte `third_party` (nombre
  d'objets et de champs remplacés), totalisé par `## Left out (third parties)`.
- **Jugé sur la vraie réponse, écrit depuis la filtrée.** Verdicts, captures et requêtes suivantes
  lisent la réponse ou la frame en mémoire (`ExpectationEvaluator`, `DispatchEvaluator`,
  `FrameEvaluator`). Toute valeur **citée** (`observed`, `observed_text`, `reason`, relevés) est lue
  dans la copie filtrée : `IJournal.ThirdParties`, donné en `show` aux évaluateurs. Une absence
  attendue reste donc un écart même quand la valeur est écartée, et `JsonPath.TryGet` rend la trace,
  jamais `absent`, pour un chemin qui la traverse. Un relevé ou une capture ne passe jamais une
  valeur isolée au journal sans ce filtre : hors de son objet, un nom n'est plus reconnaissable.
- **Corps** (`BodySanitizer.Body`) : plus de 256 Kio, la tête est coupée dans le JSON **filtré** ;
  ce qui commence comme du JSON et ne se lit pas (clé répétée, plus de 64 niveaux, coupé) est écrit
  `{"dropped":"unreadable","length":n}`. C'est le cas du corps volontairement invalide d'UR-004
  (étape 8, `{`) : le journal n'en garde que la longueur, `plan` en montre le texte.
- **Ce que l'analyse ne voit plus** : le contenu et les champs de profil des tiers, et l'ordre
  numérique de leurs IDs (UR-027 : les bans d'autres comptes que ceux de la run).
- **Limites** : le texte libre reste tel quel : contenu écrit par un compte connu, nom et sujet
  d'un salon (titre d'un fil compris), nom d'un rôle ou d'un webhook, nom et description d'un
  événement planifié, `changes` d'une entrée d'audit qui ne vise pas un compte.

## Journal

`JournalWriter` : JSONL, une entrée par ligne, écrite et vidée aussitôt sous un verrou, après le
filtre des tiers (« Payloads de tiers ») puis le masquage des jetons. Champs
communs `seq`, `at` (UTC, milliseconde), `kind`, `step` ; un champ propre ne peut pas porter
l'un de ces noms. Fichiers : `probe-logs/<ID>-<AAAAMMJJ>T<HHMMSS>Z.jsonl` et `.md`
(`LogLocator` remonte jusqu'à `Enx.NetCord.Testing.slnx`) ; `--out` change le dossier.

| `kind` | Champs propres |
| --- | --- |
| `run.start` | `scenario`, `title`, `tool_version`, `plan_hash`, `run_id`, `steps`, `aliases`, `bot`, `costs`, `deviations`, `replaces` |
| `setup` | `resource`, `resource_kind`, `outcome`, `reason` |
| `resource` | `alias`, `id`, `created` |
| `step.start` / `step.end` | `title`, `trigger` ; `verdict`, `reason` |
| `rest` | `attempt`, `via` (`raw`, `netcord`), `auth`, `method`, `route`, `path`, `query`, `request_headers`, `request_body`, `status`, `response_headers`, `response_body`, `elapsed_ms`, `since_interaction_ms` (route à jeton d'interaction) |
| `human` | `handle`, `actor`, `instruction`, `completion`, `outcome` (`done`, `ignored`, `skipped`, `timeout`, `input-ended`, `interrupted`), `reason`, `waited_ms`, `evidence` |
| `rest.wait` | `cause` (`429`, `bucket`, `pacing`, `scenario`), `wait_ms`, `global`, `scope` ; `waited: false` quand l'attente dépasse le plafond |
| `gateway.open` / `gateway.close` | `conn`, `handle`, `shard`, `transport`, `uri` ; `code`, `description`, `by` |
| `gateway.frame` | `conn`, `handle`, `shard`, `transport`, `dir`, `op`, `t`, `s`, `payload` ou `dropped`, `filtered`, `auto`, `refused` |
| `gateway.wait` | `handle`, `cause`, `wait_ms` |
| `expectation` | `subject` (`rest`, `gateway`, `gateway.raw`, `gateway.compression`), `expected`, `observed`, `expected_text`, `observed_text`, `verdict`, `alternative`, `reason`, `evidence` ; `handle`, `window_ms`, `skipped` |
| `observation` | `name`, `path`, `value` |
| `cleanup` | `resource`, `outcome` (`deleted`, `restored`, `already-gone`, `failed`), `manual`, `evidence` |
| `netcord.log` | `handle`, `level`, `message`, `exception` |
| `redaction.failure` | `family`, `blocked_kind` |
| `by_hand` | `item`, `gesture`, `first`, `state` (`pending`, `undone`) |
| `run.end` | `outcome`, `verdicts`, `invalid_responses`, `identify`, `identify_refused`, `quotas`, `leftovers`, `by_hand`, `reason` |

**Masquage** (`Redactor`, ADR 0015, § 5 ; les valeurs trop courtes pour le registre et
`vanity_url_code` relèvent de `PathMasks`, « Transport REST ») :

1. Registre : `Register(value, kind)` rend l'alias `<redacted:kind#n>` ; `RegisterAltered` pour
   un jeton altéré. Inscrits : jetons des bots (`ProbeCredentials`), jeton invalide constant,
   secrets capturés (`ScenarioRunner`), jetons altérés (`RunState.Resolve`), jetons de webhook
   vus dans une réponse (`ProbeHttpHandler.RegisterSecrets`), jetons des dispatchs
   (`GatewayRuntime.RegisterSecrets`).
2. Balayage : `Sweep` remplace toute valeur inscrite, des plus longues aux plus courtes. Il est
   appliqué à chaque ligne du journal (`JournalWriter`), aux corps journalisés
   (`BodySanitizer.Body`) et à la console (`GuardedConsole`).
3. Fusible : `TryFindLeak` teste la forme des trois familles (`TokenFamily`) sur la ligne
   balayée, au journal et à la console ; `SummaryWriter` ne le rappelle pas (le résumé est
   construit depuis le JSONL, déjà passé au fusible).
   - `JournalWriter` : la ligne est remplacée par `redaction.failure` et
     `RedactionFailureException` arrête la run.
   - `GuardedConsole` : la ligne (ou la consigne) est remplacée par `<line withheld: …>`, sans
     lever, pour que les lignes suivantes (un nettoyage à finir à la main) s'écrivent ;
     `ProbeServices.StopOnConsoleLeak` lève ensuite, à chaque ligne de progression du runner
     (run arrêtée, nettoyage fait), avant chaque confirmation de `run` et avant celle de `sweep`.
     `ProbeServices.Screen` donne le texte balayé et passé au fusible à `RunCommand`, **avant**
     le nettoyage des profils, qui pourrait casser la forme cherchée.

Le motif du jeton de bot ne compte que si un suffixe de 23 à 27 caractères du premier segment
se décode en chiffres ASCII (`AnySuffixDecodesToDigits`), ou si l'un des trois segments
contient un caractère qui n'est pas une lettre : un nom .NET pointé fait de seules lettres
n'est pas pris pour un jeton. Le même contrôle refuse une valeur de configuration et une saisie
de `configure`.

**Corps et en-têtes** (`BodySanitizer`) : en-têtes par liste d'inclusion (requête :
`Content-Type`, `X-Audit-Log-Reason`, `X-Discord-Locale`, `Accept-Language` ; réponse :
`Content-Type`, `Allow`, `Retry-After`, `X-RateLimit-*`), `Authorization` jamais écrit ; image
en *data URI* remplacée par son type et sa taille ; corps de plus de 256 Kio tronqué, son
`head` coupé avant le premier objet imbriqué laissé ouvert. Le balayage précède la troncature.

**Résumé** (`SummaryWriter.Build`, relancé par `report`) : en-tête, « TO UNDO BY HAND » s'il reste
quelque chose (« À défaire à la main »), tableau *étape / attendu /
observé / verdict*, écarts, relevés, éléments de tiers écartés, nettoyage. Les IDs connus deviennent leur alias, tout
autre long nombre `<id>` ; une capture qui vaut un ID configuré garde l'alias configuré
(`$G2`, pas `{invited}`). `UserScrubber` y remplace un objet utilisateur par son alias seul
(`$Operator`, `$BOT`, ou `{user#n}` pour un compte non configuré), un membre sans `user` par
`{member of …}`, une présence par `{presence of …}` ; la console de `run` passe par le même
nettoyage, avec sa propre numérotation. Le JSONL reste complet.

Une **valeur scalaire de profil lue par son chemin** n'a pas la forme d'un objet utilisateur :
`UserScrubber.ProfileMask` la reconnaît au dernier segment du chemin (`username`, `global_name`,
`discriminator`, `avatar`, `banner`, `accent_color`, `email`, `nick`, `display_name`) et la remplace
par `<profile avatar>` (etc.) dans l'« observé » (`chemin = valeur`), la raison d'un `mismatch`
(`body chemin: valeur`), résumé et console, et dans les relevés du résumé. Restent visibles : `null`,
`absent`, un booléen, et le discriminateur `0`. Le masquage suit le nom du champ, pas son
propriétaire (le `avatar` d'un webhook est masqué aussi). Un texte entre guillemets ou un nombre
qui n'est pas du JSON sur un de ces chemins est masqué.

## Tests

`tests/Enx.NetCord.Testing.Probe.Tests/` (xUnit v3), hors ligne : aucun transport réel, aucune
source de configuration. Appuis : `TestSupport.cs` (`ScriptedTransport`, `StubHandler`,
`MemoryJournal`, `ScriptedConsole`, `FakeSession`, IDs et jetons synthétiques),
`GatewayTestSupport.cs` (`ScriptedWebSocketConnection`, `ScriptedGatewayClient`, qui passe par
le vrai décorateur, `ScriptedRawSocket`, `TestWait`), `VirtualClockSupport.cs`
(`DelayClock`, `ObservedTimeProvider`, `ScriptedWorld`, `VirtualTimeTask.CompleteRealAsync`), `GatewayFixture`,
`ScenarioHarness.cs` (la configuration se passe en paramètre : `Ids.ConfigurationWithOtherBot()` pour
les scénarios qui exigent `Users:OtherBot`), `PlanReplica.cs`.

`PlanReplica` est le **double d'un Discord qui répond par l'attendu principal** : il répond à chaque étape
`Rest` d'un plan par son attendu principal (statut, `code`, arbre `errors`, valeurs du corps, formes et
bits, captures numérotées), aux créations de ressources par un 201 et à tout nettoyage par un 200 ;
`Overrides` remplace la réponse d'une étape pour essayer une alternative nommée. Il écrit aussi les
éléments attendus d'une liste (`Json.Item`), un rôle sans permission pour `Json.RoleWithout` et un jeton
factice pour `CaptureSecret` ; un ID déjà écrit par l'attendu est celui que la capture reprend. Un test qui joue des
gestes lui donne l'ID du message qu'il invente (`Know`), relit ceux qu'il a choisis (`IdOf`, `Resolve`) et peut fixer
le texte d'une valeur attendue non vide (`NotEmptyText`). Un run complet contre ce double
doit tout apparier (les étapes `NotAutomated`, `Connect` et `Disconnect` restent `inconclusive`, faute
de transport Gateway), sans reste à nettoyer : c'est la vérification hors ligne qu'un scénario est
cohérent avec lui-même. Il ne sait pas répondre à une série (`Times`, `ForEach`) : un test qui en
déroule une y répond lui-même (`Mp02BScenarioTests.Script`).

| Sujet | Fichiers |
| --- | --- |
| Fabrique unique, garde, attentes sur capture | `Architecture/LiveSessionIsolationTests` |
| Ligne de commande, configuration | `CommandLineTests`, `ConfigurationTests` |
| Handler REST, cibles | `ProbeHttpHandlerTests` |
| Masquage, résumé | `RedactionTests`, `SummaryTests`, `ConsoleFuseTests`, `RunCommandTests` |
| Nettoyage quand le journal échoue, restes signalés, préconditions, guildes requises | `CreationCleanupTests`, `LeftoverTests`, `PreconditionTests` |
| Plan, primitives, séries | `PlanTests`, `ScenarioPrimitivesTests`, `RawBodyAndOptionalCaptureTests`, `SeriesAndSetupTests` |
| Exécution, nettoyage | `ScenarioRunnerTests`, `RunnerResilienceTests`, `RunCommandTests`, `ExpectationEvaluatorTests` |
| Gateway : capture, fenêtres, voie brute | `GatewayCaptureTests`, `GatewayHandleTests`, `RawGatewayTests`, `FrameTargetTests` (frames qui citent un ID, `NoDispatch`, `Needs`), `GatewayScenarioTests`, `GatewayWaitTests` |
| Budget, espacement, intents | `GatewayRunCommandTests`, `IdentifySpacingTests` |
| Gardes NetCord, payloads de tiers | `NetCordGuardsTests`, `GatewayPrivacyTests`, `GatewayThirdPartyTests`, `ThirdPartyFilterTests` |
| À défaire à la main | `ByHandTests` |
| Gestes, interactions, NetCord | `HumanStepTests`, `InteractionStepTests`, `NetCordStepTests` (`ScriptedNetCordRest` écrit le message de NetCord) |
| Multipart, DM | `MultipartTests`, `DirectMessageTrustTests` |
| Permissions et fonctionnalités de guilde | `PermissionScenarioTests` (ordre du nettoyage d'UR-192, rôle du bot jamais retiré ni supprimé, écritures de `features` gardées, témoins de la hiérarchie et de `$OtherBot` non membre, champ ignoré, attente tenue par `Needs`, attentes nouvelles), `PermissionContentScenarioTests` (`PermissionMask`, aucun ID littéral ni `@everyone` envoyé, masque refusé, salons créés tous nettoyés, Ogg engendré), `InvitePrivacyTests` (listes réduites aux salons de la run, codes masqués à la Gateway, invitations créées sur des salons de la run seulement), `PathMaskTests` (masques par chemin à la Gateway, effet destructeur d'UR-088 8, gestes d'UR-216 qui ne finissent que sur l'état demandé), `ProbeHttpHandlerTests` (les mêmes masques au journal REST), `PermissionContentRunTests` (UR-088, UR-209, UR-210, UR-212 à UR-214 et UR-216 joués en entier contre `PlanReplica`, gestes construits d'après leurs conditions ; gestes passés avec une garde qui ne lit aucun changement ; rôle qui refuse `CONNECT` repris avant la suppression de son salon ; UR-214 : preuves manquantes et gestes passés qui retiennent le jugement, rôles repris avant toute suppression), `WindowSinceTests` (`ExpectDispatchesSince`) |
| Scénarios | `Ur011ScenarioTests`, `Ur014ScenarioTests`, `Ur017ScenarioTests`, `Ur019ScenarioTests`, `Ur089ScenarioTests`, `Ur092ScenarioTests`, `Ur144ScenarioTests` (chaque frame qui cite un ID passe la garde), `Ur128ScenarioTests` (les deux groupes joués comme le fake, état du portail, gestes passés, aucun texte de tiers au journal), `Ur145ScenarioTests`, `Ur150ScenarioTests`, `GestureDependencyTests` (UR-145, UR-150 : chaque geste passé, `Needs`), `Ur153ScenarioTests`, `Mp02AScenarioTests` (UR-001, UR-003, UR-009, UR-010, UR-016, UR-019, UR-023), `Mp02ADispatchWindowTests` (fenêtres d'UR-016 2.b et d'UR-023 3.b, 5.a et 5.c), `Mp02BScenarioTests` (UR-024, UR-025, UR-027, UR-028, UR-030, UR-048, UR-051), `Ur039ScenarioTests` (serveur scripté aux règles du fake), `InteractionScenarioTests` (UR-005, UR-041, gestes joués par le script), `Mp04dScenarioTests` (UR-033, UR-042, UR-043, UR-044, UR-049, UR-052, gestes joués par le script ; UR-044 avec une guilde synthétique sur le shard 1, et sans elle), `Ur163ScenarioTests`, `UserInstallScenarioTests` (UR-125, UR-135, payloads du fake écrits à la main) |
| Fils | `ThreadRunTests` (UR-204 à UR-208, UR-215, UR-223, UR-225, UR-226, UR-228 et UR-231 joués en entier contre `PlanReplica`, gestes construits d'après leurs conditions ; nombre de salons créés et tous nettoyés ; gestes passés ; étapes lourdes envoyées sur demande seulement, avec les attentes d'UR-225 ; second `THREAD_LIST_SYNC` en `mismatch` ; timeout non posé qui retient sa levée ; accès d'UR-228 pris par des rôles seulement, tous repris ; followup d'UR-231 après le refus de `MANAGE_THREADS` ; aucune écriture qui nomme un autre membre ; refus d'overwrite qui retient la suite d'UR-206 ; témoins et préconditions qui retiennent ce qu'ils prouvent ; dispatchs en retard d'une seconde virtuelle pris par la fenêtre de leur étape), `AtMostOnceWindowTests`, `GatewayThirdPartyTests` (`members` de `THREAD_LIST_SYNC`), `PreconditionTests`, `InstructionTests` (consignes du catalogue) |
| Sondages, DM refusés, invitations, emoji d'une autre guilde | `PollRunTests` (UR-104 et UR-233 joués en entier contre `PlanReplica` ; aucune requête ne finit un sondage ; fin naturelle sur demande seulement ; conversion en components V2 en dernière modification ; un cas par geste passé, avec l'ensemble exact des étapes retenues ; message de `$Operator` sans sondage ; réponse qui n'est plus en attente), `DirectMessageInviteEmojiRunTests` (UR-230 en entier, sans `Guilds:G5`, départs et retours passés, rôles à vérifier jamais rayés, `--steps` qui relève le membre et le rôle du bot, les deux rôles de la seconde invitation dont un supprimé avant l'arrivée, invitation au rôle lue sans authentification, même code rendu pour la paire, rôle géré accepté, permission rendue après tout ce qui suppose le refus et non démontrée, bot administrateur, messages du DM supprimés, `EmojiText` et ID d'emoji littéral refusé) |
| Exceptions nommées, garde des mentions | `GuardExceptionTests` (voir « Exceptions nommées et garde des mentions ») |

Un geste se simule en poussant le dispatch depuis `GatewayFixture.Say` quand la ligne commence par
`ACTION` ; les lignes tapées se donnent par `GatewayFixture.Replies`.

**Horloge virtuelle sans Gateway.** `DelayClock.CompleteAsync` n'avance que pour finir un délai que
l'outil attend (`Task.Delay` sur l'horloge : espacement, 429, `Wait`), droit à son échéance ; tant
que l'outil travaille, il attend sans rien avancer, avec un garde-fou réel de 30 s. Un minuteur de
`CancellationTokenSource` (délai d'une tentative) garde un travail en cours : il ne fait jamais
avancer l'horloge, et le test qui veut son expiration avance lui-même, une fois le serveur bloqué
(`ProbeHttpHandlerTests`). `VirtualTimeTests` le prouve avec une vraie seconde de calcul.

**Horloge virtuelle et serveur scripté.** `VirtualTimeTask.CompleteRealAsync` n'avance
l'horloge que quand `ScriptedWorld.Settled` : tout message poussé par un serveur scripté a été
traité (le lecteur a demandé le suivant ou a fini de lire), ou le lecteur attend l'horloge
(espacement d'un `IDENTIFY`). Cet état « garé » suit la minuterie de l'attente (`VirtualWait`,
`ObservedTimeProvider.CreateTimer`) : le lecteur est garé quand l'envoi qu'il fait arme une minuterie,
et libéré sur le fil qui la déclenche, avant la suite de l'attente. Elle avance par pas de 250 ms, avec une pause réelle entre deux, tant
que l'outil se sert de l'horloge (`ObservedTimeProvider.Activity` : lecture, donc toute entrée de
journal, ou minuteur créé, changé, déclenché, libéré) ; après 50 ms réelles **et**
cinq tours sans aucun usage, elle saute à la prochaine échéance (`UntilNextTimer`), sans jamais
dépasser un minuteur de plus d'un pas.
Les pas seuls ne suffisent pas : `Task.Delay(1)` dure un tic du minuteur système, environ 15,6 ms sous
Windows, et sept minutes virtuelles dépassaient les 25 s du garde-fou (MP-TEST-12). Ce qui reste
plus longtemps sans toucher à l'horloge peut donc être doublé par un délai d'expiration : un calcul long,
ou un fil prêt que la machine chargée ne planifie pas. Un test qui contient un tel travail avance
l'horloge à la main. La reprise d'un shard après l'espacement de son `IDENTIFY` est couverte : le
lecteur est libéré au déclenchement de la minuterie, et l'horloge ne bouge plus jusqu'au traitement
de son message. `GatewayWaitTests` le vérifie en lisant `ScriptedWorld.Settled` au moment où l'envoi
est réclamé après l'attente (`OnTimestamp` pendant `IdentifyPacer.TryClaim`). Le serveur répond dans
l'envoi du client (`WhenSent`), pas sur un autre fil. Un test qui exige des horodatages exacts avance l'horloge une fois, quand le minuteur
à déclencher est armé (`ObservedTimeProvider.ArmedAsync`) **et** qu'aucun autre fil n'a de
travail horodaté en cours : avec plusieurs shards, l'`op 2` du premier doit aussi être au
journal. `ObservedTimeProvider` a deux crochets, `OnArm` (création d'un minuteur) et
`OnTimestamp` (lecture de l'horloge monotone), pour placer un événement à un point précis de
l'outil.

**Rien ne bloque sans borne.** Les attentes des appuis échouent avec un message (`TestWait.Guard`,
10 s ; `CompleteRealAsync`, 25 s ; `DelayClock.CompleteAsync`, 30 s), toujours en temps réel, jamais
en nombre de tours. `hang.runsettings` (propriété `RunSettingsFilePath` du
projet de tests) arrête l'hôte après 3 minutes sans test terminé et le fichier de séquence nomme
les tests en cours. Un test qui ne fait pas avancer l'horloge virtuelle porte un délai de garde
(`Timeout`, 30 s au plus) ; les suites se lancent en Debug et en Release.

## Résultat attendu d'un run complet

Un `inconclusive` du tableau est attendu ; un `mismatch` qui nomme une alternative dit ce que
Discord a fait à la place de l'hypothèse du fake ; un `mismatch` sans alternative est une
réponse que personne n'avait prévue. Tout autre écart est une information à analyser.

| Scénario | `inconclusive` d'avance | `mismatch` connus |
| --- | --- | --- |
| UR-001 | 7 (geste humain) ; 11 sans `Users:Second` (clé facultative) ; exige `Guilds:G1` (10.7) | aucun inattendu : 2.b, 2.c, 2.f, 4.b, 9.a et 9.b attendent l'observé du 2026-12-10, et 10.7 l'ordre de l'amendement 05I, que le fake suit (PAR-ERR-02A et 03D ; anciennes réponses nommées `FormerFake`) ; 2.f a été observée par UR-019 (étape 8) ; 2.d, 2.e, 2.g à 2.j, 10 et 11 n'ont jamais été observés (2.g à 2.j attendent la réponse du fake, 403 `50001`) |
| UR-002 | étapes 1 et 2 (gestes humains) ; `0.connect` exige l'intent `GUILD_MEMBERS` activé dans le portail | aucun |
| UR-003 | 3 tant que le bot a un avatar ; exige `Users:OtherBot` | 3.0 tant que le bot a l'avatar du run du 2026-12-10 (« the bot has an avatar, which step 3 would lose » ; à retirer dans le portail pour rejouer 3) ; 2.b n'a jamais été observée (attendu du fake, 400 `50007` comme pour tout bot, exception `self-dm` ; le 403 `50007` du point est nommé) ; aucun inattendu ailleurs : 1, 2.a et 2.c attendent l'observé du 2026-12-10, que le fake suit depuis PAR-REST-01A (anciennes réponses nommées `FormerFake`) ; 4 ne compare ni `avatar`, ni `discriminator`, ni `mfa_enabled`, propres au compte (l'avatar reste dans le JSONL, `<profile avatar>` dans le résumé) |
| UR-004 | 12.c (`icon` d'un group DM : un bot n'en crée pas sans OAuth2, `NotAutomated`) ; 24.h (un bot ne crée pas de salon media, UR-010). Dans une `$G1` sans Community, en plus : 24.d | `$G1` actuelle (Community et `NEWS` depuis le 2026-12-10) : 2.a, 7.f, 7.g, 13.a et 17.e, alternative « guild with NEWS » (13.b ramène le salon au type 0). Sans Community, en plus : 24.c (alternative « guild without the Community feature ») |
| UR-005 | aucun, hors geste passé ou expiré (3 gestes) | aucun connu ; lire le nom d'auteur et le salon de 1.e, et les `since_interaction_ms` de 1.a à 1.c (< 3 000) |
| UR-008 | aucun | aucun connu ; lire le 51ᵉ salon et les trois `CHANNEL_UPDATE` de 4.c |
| UR-009 | aucun ; les positions par défaut de 1.a à 1.e sont des relevés (la guilde n'est pas neuve) | aucun inattendu : les attendus sont l'observé du 2026-12-10, que le fake suit (4 depuis M3-03C, ancienne réponse nommée `FormerFake`), sauf 6.a (volontairement) ; 3.c ne compare pas l'ordre, l'analyse le lit (`$T2` avant `$T1` : tri par position) ; une relance demande `0` et `1` (les salons sont créés à l'étape 1), et `4` avant `5` |
| UR-010 | 4 sans `Channels:Media` (clé facultative). Dans une guilde sans NEWS, en plus : 5.a, 5.b, 6.a, 9.c, 9.d, 9.e (le salon d'annonces n'existe pas) ; sans Community : 2.b, 7.f à 7.j, 7.m, 10.a, 10.d (forum et stage absents) | aucun inattendu dans la `$G1` actuelle (Community et `NEWS`) : les attendus de 0 à 9 sont l'observé du 2026-12-10 ; 4, 6.d et le groupe 10 n'ont jamais été observés (10 attend l'extrapolation du fake). Si `4.0` n'est pas `match` (`$Media` n'est pas un salon media : un forum répond aussi `50008`), l'analyse écarte 4. Sans NEWS ou sans Community : 0.a, 0.b, 0.d (alternatives « guild without … ») ; une relance demande `0` |
| UR-011 | 9.g (salon media non créable, UR-108). DM vide ou dernier message du bot : 2.c, 4.a, 6, la raison nomme le geste (« write-to-the-bot-from-the-operator-account »). Guilde sans `NEWS`, en plus : 9.k, 9.l, 9.m ; sans Community, en plus : 9.f, 9.i | DM vide ou dernier message du bot : 0.b (« empty DM: … » ou « the newest message is the bot's: … ») ; guilde sans `NEWS` : 9.c (« guild without the NEWS feature ») ; sans Community : 9.b (« guild without the Community feature »). Aucun autre connu ; 10.c (depuis son corps `[]`), 10.f et les fenêtres de 11.d et 11.e n'ont jamais été observés |
| UR-014 | 9.l0 et 9.l sans `Guilds:G5` (clé facultative) ; 10.f (super réaction : geste humain et compte Nitro) | aucun connu contre Discord (attendus observés le 2026-12-06 et le 2026-12-27) ; 9.l n'a jamais été observée. Un fake d'avant PAR-ERR-05B ou PAR-ERR-03J est nommé `FormerFake` (9.a à 9.d, 9.m, 10.c, 11.a, 11.b) |
| UR-077 | 3 (emoji d'une guilde sans le bot : aucun moyen d'en avoir l'ID) ; 4.b à 4.f si le geste 4.a est passé | aucun connu, jamais observé. 4.c et 4.e attendent `name: null` (le fake depuis M3-03E, selon `emoji.mdx` ; « the name is kept » nomme l'ancien), 4.f le nom gardé ; sans le 403 `30010` de 7.v, 7.u ne prouve rien de l'ordre |
| UR-078 | 6.a et 6.b sans `Guilds:G5` ; 10 (51ᵉ emoji) | aucun connu (observé le 2026-12-27) ; 4 (image incompressible), 5.b (WebP fixe), 6.a, 6.b et 7.b (rôle inconnu au `PATCH`) n'ont jamais été observées. Avec une `$G1` au quota d'emojis, les créations répondent 400 `30008` |
| UR-079 | 3.b sans `Users:OtherBot` ; 5 (2001ᵉ emoji) | aucun connu (observé le 2026-12-27) ; 4.a2 n'a jamais été observée et attend la réponse du fake (`user` absent) |
| UR-080 | 6 sans `Stickers:G2Sticker` ; 4.a à 4.d, 4.h et 4.i avec plus d'un sticker dans `$G1` (`4.0` en `mismatch`) ; 4.e à 4.g si 4.a n'a rien créé | 1 à 3 : aucun (observé le 2026-12-27). Les créations, les suites et 7 (pack inexistant) n'ont jamais été observées : leurs attendus sont l'hypothèse du point, la spec et le fake (`user` au `POST` de 4.a et au `PATCH` de 4.f, 400 `50035` au-delà de 512 Kio en 4.h, 400 `50046` pour le JPEG de 4.i, 404 `10061` en 7). Dans une `$G1` boostée, 5 accepte ses six créations (« no refusal in 6 requests ») |
| UR-081 | 7.b et 7.e si le geste 7.a est passé | aucun connu, jamais observé. 4 ne dit rien si 2 n'a pas créé l'emoji ; 7.c est en `mismatch` sans sticker déposé |
| UR-016 | 0.a ou 0.b si le réglage d'origine est vide (capture impossible, rien à restaurer) | aucun connu contre Discord (attendus observés le 2026-12-10). 3 attend `max_members` 25000000, que le fake suit depuis PAR-REST-04B ; `approximate_presence_count` n'est jugé que présent, sa valeur est relevée |
| UR-017 (et UR-141, UR-142, UR-143) | 3.d (message de commande slash : geste humain). Guilde sans Community, en plus : 4.e, 4.f ; exige `Users:Operator` (7.h) | guilde sans Community : 4.d (alternative « guild without the Community feature ») |
| UR-019 (avec UR-146 et les cas 8 et 9 d'UR-132) | 4 (kick du bot et du propriétaire : amendement 15F, § 4, `NotAutomated`) ; 8.a à 8.c si `$Second` ou le bot a un pseudo (gardes 0.n, 0.d), 15.a et 15.b si `$Second` a une date de timeout (garde 15.0) ; 0.r*n* au-delà du nombre de rôles de `$Second` (capture impossible) ; exige `Guilds:G2` sans le bot, `Users:Second` (membre de `$G1`) et `Users:OtherBot` (hors de `$G1`) | aucun connu contre Discord. 9 attend l'observé (404 `10013`), que le fake suit depuis PAR-REST-07B ; 9.b (corps `{`, envoyé tel quel par `RawBody`, cas 5 d'UR-237) n'a jamais été observée et attend la réponse du fake, extrapolée de 9 : 404 `10013`, et non 400 `50109` ; 19.a attend l'observé (404 `10004`), que le fake suit depuis PAR-ERR-02A ; 19.b et 19.c n'ont jamais été observées et attendent la réponse du fake, 403 `50001` (« the guild is hidden » nomme 404 `10004`) |
| UR-023 | 2 (message système de l'autre partie d'un DM : geste humain) ; 1.c, 3 et 5 si le fil ne liste pas de message de départ (1.b mismatch nommé « the thread lists no starter message ») ; 5.c et 5.d si le renommage de 5.a n'a créé aucun message (5.b) | aucun connu. 1.a à 4.c attendent l'observé du 2026-12-10 (le fake le suit depuis PAR-REST-08A) ; 5 n'a jamais été observée (hypothèse du fake). La fenêtre de 3.b n'a jamais été observée : un `MESSAGE_DELETE` à la place du `MESSAGE_DELETE_BULK` (un seul message supprimé) y est une alternative nommée. Le silence de 5.c (ni `MESSAGE_DELETE_BULK`, ni `MESSAGE_DELETE`) ne prouve quelque chose que si la fenêtre de 5.a a reçu le `MESSAGE_CREATE` de type 4 du renommage, son témoin (1 `IDENTIFY`, `GUILDS` et `GUILD_MESSAGES`) |
| UR-024 | 1.b, 4.b, 4.c, 7.b, 7.c si le rôle du bot est sous la position 3 (0.b) ; 3.a et 3.b sans `--steps 3` ; exige `Users:Second` (membre de `$G1`, sans rôle qui compte : 5.c attend une liste vide), l'intent `GUILD_MEMBERS` et un bot avec `MANAGE_ROLES` dont le rôle propre est en haut de la liste | aucun connu ; 3.a s'arrête au premier refus (rôles que `$G1` avait = 250 − créations acceptées), 3.b est le contrôle (250 rôles, `@everyone` compris) |
| UR-025 | 3 (guilde possédée par le bot : une application n'en crée plus), 7 (expulsion par un modérateur, geste humain) ; 1 si le bot est dans moins de trois guildes (alternative de 0.a) ; exige `Guilds:G1`, `Guilds:G3` (que 5.a fait quitter) et `Guilds:G2` sans le bot ; `Guilds:G4` nomme la troisième guilde du bot | aucun connu |
| UR-027 | 1.b (purge : messages postés par un membre), 4 (bot et propriétaire : amendement 15F, § 4), 7.b (jeton OAuth2 valide), 8 (messages de cinq heures) ; 6.b à 6.d si `$G1` a moins de deux bans (alternative de 6.a) ; exige `Users:Second` (membre de `$G1`), `Users:OtherBot` (hors de `$G1`), l'intent `GUILD_MEMBERS` et un bot avec `BAN_MEMBERS` et `MANAGE_GUILD`, au-dessus de `$Second` | aucun connu |
| UR-028 | 0.b (verdict) et 3.e si `$Second` n'a pas de nom d'affichage (capture impossible) ; exige `Users:Second` (membre de `$G1`, qui a trois membres au moins) et un bot avec `MANAGE_GUILD`, `MANAGE_NICKNAMES`, `MANAGE_ROLES`, `MODERATE_MEMBERS` et `CREATE_INSTANT_INVITE`, au-dessus de `$Second` | aucun connu ; 2.a ne montre la page par défaut que dans une guilde de plus de 25 membres |
| UR-030 | aucun ; exige `Users:Second` (membre de `$G1`, non administrateur) et un bot avec `MODERATE_MEMBERS` et `CREATE_INSTANT_INVITE`, **sans `ADMINISTRATOR`**, au-dessus de `$Second` | aucun connu |
| UR-048 | 8.g (permissions d'une commande posées à la main) ; exige `Guilds:G2` (guilde sans le bot) et `Users:OtherBot` | aucun connu dans une `$G1` sans commande ; avec des commandes de message, sous une sélection sans 7 (0.a n'est alors pas ajoutée), la limite de 15 arrive plus tôt (alternative de 5.x) |
| UR-051 | 3 (limite de 200 créations par jour : jamais atteinte exprès) | aucun connu si `$G1` n'a aucune commande avant le run ; sinon, sous `--steps 1,2,3` seulement, 4 et 5 n'étant pas choisis |
| UR-039 (et cas d'UR-083, UR-095, UR-133, UR-136) | aucun ; beaucoup d'`IDENTIFY` (coûts : `plan UR-039`) | 4.h ou 4.m si l'op 9 tardif d'une connexion dépossédée (environ 37 s après le transfert, observé, cause non établie, non modélisé) tombe dans leur échange (alternative « late INVALID_SESSION ») ; aucun autre connu |
| UR-041 | aucun, hors geste passé ou expiré (5 gestes) | aucun connu ; 3.a : un relevé `NetCord` « threw … » avec `netcord.log` dit que NetCord n'a pas lu la réponse |
| UR-033 | 4.list (les salons proposés par le client, `NotAutomated`) ; hors geste passé ou expiré (3 gestes) ; 3.global et 3.run si 3.dm n'est pas `match` | aucun connu ; `data.resolved` (les deux gestes à option `CHANNEL`) se lit au résumé ou au JSONL, sa clé étant un ID |
| UR-042 | aucun, hors geste passé ou expiré (2 gestes) | aucun connu ; 4.a et 4.b sont la référence des routes de messages à laquelle comparer 1.a à 3.d |
| UR-043 | aucun, hors geste passé ou expiré (3 gestes) | aucun connu ; un `404` après la suppression (étape 4) ne prouve quelque chose que si 1.c, 1.d (ou 2.c, 2.d) sont `match` |
| UR-044 | tout le scénario sans guilde de la liste blanche sur le shard 1 de 2 où le bot est : 0.guild le dit, et rien n'est envoyé, ni `IDENTIFY` ni consigne (1 geste) | aucun connu ; les absences de 2.a à 2.c ne disent « pas sous `GUILD_MESSAGES` » que si la passe 3 reçoit les trois dispatchs |
| UR-049 | aucun, hors geste passé ou expiré (2 gestes) | aucun connu |
| UR-052 (avec UR-053) | aucun, hors geste passé ou expiré (3 gestes) ; 4.a à 5.e si 4.0 n'est pas `match` | aucun connu |
| UR-089 | 1 (saisie : étape 4.0 d'UR-017, non rejouée) ; si 0.a n'est pas `match`, les absences de 2 et 3 ne prouvent rien | aucun connu |
| UR-092 | 0.a si `$G1` n'a pas de description (capture impossible, rien à rendre) ; exige `MANAGE_GUILD` | aucun connu ; « no GUILD_UPDATE » ne prouve rien si le `PATCH` n'a rien changé (comparer les deux descriptions relevées) |
| UR-125 (avec UR-126, UR-127, UR-139) | 5.routes, 6.commands, 7.channel (`NotAutomated`) ; hors geste passé ou expiré (8 gestes) ; exige la préparation de « Application installée par l'utilisateur » | aucun connu ; les attendus sont des hypothèses du fake jamais observées (un `mismatch` sur un payload nomme le champ à lire dans les observations de l'étape) |
| UR-128 | i (group DM, `NotAutomated`) ; hors geste passé ou expiré (12 gestes) ; tout a à j si `0.flags` n'est pas `match` ; k à m ne partent que sur `--steps k,l,m` (7 gestes) ; m.2 à m.4 sans `Channels:Join` (clé facultative) ; exige `Users:Operator` et l'intent `MESSAGE_CONTENT` activé au portail au départ ; k à m exigent en plus une application non vérifiée (`k.0`) | aucun contre Discord : attendus du fake jamais observés (« `MESSAGE_CONTENT` (MP-UR128) ») |
| UR-135 (avec UR-125 (7)) | aucun, hors geste passé ou expiré (11 gestes, plus `6.restore`) ; exige la préparation d'UR-135 | aucun connu ; les attendus sont des hypothèses du fake jamais observées. `2.d` et les guildes de `READY` se lisent au journal |
| UR-144 | 8.stage (salon de scène : serveur Communauté) et 9.expel (le bot ne peut pas revenir seul) ; `NotAutomated` ; 2 gestes de `$Second` ; 3.c sans guilde de la liste blanche sur le shard 1 de 2 ; 4.b si 4.a ne donne pas de pseudo au bot ; 12 si le geste de 12.w est passé ; 7.d et 9.a si la jonction de 7.c n'est pas lue, 10.f si 10.d ne la lit pas (un silence ne prouverait rien) ; les limites de 100 membres et de 100 `user_ids` ne sont pas vérifiées ; exige `Guilds:G2` sans le bot, `Users:Second`, les intents `GUILD_MEMBERS` et `GUILD_PRESENCES` | l'ordre des membres de 6 n'est pas jugé ; « ignoré » est « pas de `VOICE_STATE_UPDATE` en 5 s » ; si Discord met fin seul à l'état vocal (le bot n'ouvre pas de connexion vocale), les départs de 9, 10 et 11 ne sont pas ceux du point ; un silence ne se lit qu'avec son témoin : 2.a et 2.b avec 4.d, 3.a à 3.c avec 4.b à 4.d, 7.a et 7.b avec 7.c, 10.f seulement si 10.d **et** 10.e sont `match` |
| UR-145 (avec les cas 1 et 2 d'UR-152) | hors geste passé ou expiré (4 gestes de `$Second`, 2 de l'opérateur) ; tout ce qui suit une garde (`0.g`, `0.a`) qui n'est pas `match` ; ce qui dépend d'un geste passé (« Gestes et dépendances ») ; exige `Users:Second`, l'intent `GUILD_MEMBERS`, un bot avec `MANAGE_CHANNELS`, `CONNECT`, `MUTE_MEMBERS`, `DEAFEN_MEMBERS`, `MOVE_MEMBERS` et un opérateur avec `MOVE_MEMBERS` | aucun connu ; le nombre de `VOICE_STATE_UPDATE` de 2.b et 5.a se compte au résumé ; 152.1b n'est pas le cas du point si Discord a mis fin à l'état vocal du bot avant le geste |
| UR-150 (avec UR-151) | hors geste passé ou expiré (9 gestes de `$Second`) ; tout ce qui suit une garde qui n'est pas `match` ; ce qui dépend d'un geste passé (« Gestes et dépendances ») ; exige `Users:Operator`, `Users:Second`, les intents `GUILD_MEMBERS` et `GUILD_PRESENCES`, `$Operator` et `$Second` invisibles au départ | aucun connu ; 2.a, 151.3b et 151.2b sont faussés si `$Operator` n'est pas invisible ; 151.3b et 151.2b valent plus de 0 et de 1 si un autre membre de `$G1` est en ligne (retrancher `filtered.presences` de `0.connect`) |
| UR-153 | 2.c et 2.d si 2.b n'est pas `match` ; 3.0, 3.a et 3.b sans `Channels:Join` (clé facultative) | 3.0 si `$Join` n'est pas un salon de `$G1` ; 3.a si le dernier message de `$Join` n'est pas un message d'arrivée (rien n'est alors envoyé) ; 1.b, 1.c, 2.d et 3.b n'ont jamais été observées. 1.b et 1.c déclarent `SelfReply` (« Réponse à soi-même »). Aucun geste, aucune connexion |
| UR-161 | 8 (`@everyone` dans un texte relu) et le témoin humain (`NotAutomated`) ; hors clic passé ou expiré (2 clics de l'opérateur, 7.f et 7.h sont alors `inconclusive`) ; tout ce qui suit 1 si elle n'est pas `match` | aucun contre Discord : attendus du fake jamais observés ; le bot est l'auteur cité, le témoin humain dit si la règle en dépend |
| UR-162 | 3.b et 4.b (messages à substitut isolé : un corps illisible qui porte `\u` ne part pas sur une route de message ; à envoyer par `curl`, procédure du point) ; exige `Guilds:G1` | aucun connu, jamais observé : les attendus sont l'hypothèse E20 du fake. 3.a et 4.a portent le substitut sur un `PATCH` du salon temporaire : ils ne disent rien de `content`. Si 1, 2 ou 5 crée un message, 7 est en `mismatch` |
| UR-163 | aucun ; exige `Guilds:G1`, `Users:Operator` et `Users:Second`, membres de `$G1` (0.a, 0.b) | aucun connu. Si 1 ne rend aucune mention, `2.0` arrête la run : elle ne tranche rien (le drapeau `SUPPRESS_NOTIFICATIONS` n'a jamais été observé) |
| UR-176 | 4.a sans `Channels:Media` (clé facultative) ; 5.e et 6.e (`NotAutomated`) ; 2, 3 et 6 si `$G5` a `NEWS` ou une fonctionnalité modifiable (0.a) ; 1.c à 1.f hors geste passé (2 gestes) ; 1.d à 1.f si `NEWS` part avec `COMMUNITY` ; exige `Guilds:G5` sans Community | aucun connu : 1, 2.a, 2.b, 3, 5 et 6 n'ont jamais été observées (attendus : ADR 0018, fake permissif pour 5, `features` ignoré pour 6) |
| UR-192 | 4.k (`NotAutomated`) ; 3, 9.a et 10 si le bot ou `@everyone` a la permission (0.c à 0.e) ; 2, 7, 8, 4 et 6 hors geste passé (5 gestes) ; exige la préparation de « Permissions (MP-UR192) » | aucun connu : seul le 400 `50013` d'un lot de positions a été observé (UR-024). Les attendus sont les réponses du fake ; « the fake before M4-REST-05B » (7, 9.a) et « the fake before M4-REST-05C » (1, 5, 11.b, 11.c, 12.a, 12.b, 13) nomment les anciennes |
| UR-193 | 3.0 ou 1.0 en `mismatch` : la suite (3.c, 1, 2) ne part pas ; 1.e si 1.c est passé ; 2.a à 2.f hors geste passé (4 gestes), 2.a à 2.d et 2.f si le rôle invité n'est pas sous celui du bot (1.b) ; exige `Users:Second` et `Users:OtherBot` (hors de `$G1`) | aucun connu, jamais observé ; en 2.a à 2.d et 2.f, l'attendu applique au rôle géré de `$OtherBot` la règle que le fake n'a que pour celui de son bot (H5 de `rest-validation.md`) |
| UR-194 | 1.b si 1.a n'a pas posé le timeout ou hors geste passé, 3 hors geste passé (2 gestes) ; 3 pour un bot administrateur ; 3.b si le témoin 3.0 n'est pas passé (pas de `SEND_MESSAGES`) ; 4 sans `Guilds:G6` | aucun connu, jamais observé ; 2 est en `mismatch` pour un bot non administrateur |
| UR-204 | 7.c à 7.b pour un bot administrateur ou à plusieurs rôles (7.0, 7.guard) ; 7.a et 7.b si le témoin 7.w n'est pas `match` ; 2.r et 4.ar si 2 et 4.a ne le sont pas | aucun connu, jamais observé : ADR 0020, T1 à T8 et T34 |
| UR-205 (avec UR-221) | 2.x, 3.x, 4.b, 5, 7.a, 221.3 à 221.6 (`NotAutomated`) ; hors geste passé ou expiré (4 gestes) ; 1.r, si 1.b ne lit pas `member_count` 0 ; 2.a et 2.r si 1 échoue ; de 221.8 à la fin si 221.8w n'est pas `match` ; 221.7a et 221.7b si le pin ne fait pas de `$Operator` un membre (221.8r) | aucun connu, jamais observé. 1 se joue sur un fil que le bot a créé puis quitté ; les messages système d'ajout et de retrait ont `$Operator` pour auteur |
| UR-206 | 7 (`NotAutomated`) ; 5.g hors geste passé (1 geste) ; 3.a à 3.h, 5 et 6 pour un bot administrateur ou à plusieurs rôles ; 1.a à 2.r si 1 n'archive pas ; 3.f à 3.h si 3.er n'est pas `match` ; 5.0 à 5.e sans Community ; 5.c, 5.a, 5.b, 5.d et 5.e si 5.0r ne relit pas l'overwrite ; 6 et la suite si 6.w n'est pas `match` | aucun connu, jamais observé. 3 attend `160005` (code supposé) ; l'autre lecture, `50083`, est nommée |
| UR-207 | aucun ; 3 à 5 sans Community ; 5.r si 5.c n'est pas `match` | aucun connu, jamais observé. 3.c nomme `30048` à la place de `50035` |
| UR-208 | aucun ; 3 et 4 sans Community | aucun connu, jamais observé : T27 et T28 |
| UR-215 | 4 (`NotAutomated`) ; un refus dont le témoin n'est pas `match` (1.a : 1.w1r) ; 3.r si 3 n'est pas `match` | aucun connu, jamais observé |
| UR-223 | 2.x, 2.y (`NotAutomated`) ; 4.0 à 4 sans `--steps 4` ; 1, 1.t et 1.r si 1.c n'archive pas ; 2.w à 2.f si 2.b ne verrouille pas ou si 2.cr ne relit pas l'overwrite ; 2.0 et la suite de 2 pour un bot administrateur ou à plusieurs rôles ; 3.m et 3 si le renommage échoue ; 5.1 et 5.d si 5.cr n'archive pas | aucun connu, jamais observé. 5 attend `50035` à la deuxième page |
| UR-225 | 1.a à 1.g sans `--steps 1` ; 2.f, 2.c et 2.d sans `Guilds:G5` (clé facultative) ; 3.w et 3 sans 3.br ; 5 si 5.1 ne pose pas `REQUIRE_TAG` ; tout sans Community | aucun connu, jamais observé. 2.a et 2.b n'attendent pas de code de champ : il est relevé |
| UR-226 | 1 et 2 si le témoin 0.w n'est pas `match` | aucun connu, jamais observé |
| UR-228 | hors geste passé ou expiré (5 gestes) ; 5.2 à 5.4 si 5.1r ne lit pas le timeout ; 5.8 à 5 si 5.6 ne le lit pas ; 5.8r à 5 si le message de 5.8 est refusé (timeout plus long que demandé : la ligne « à défaire » reste) ; 5.4 si 5.3 ne lit pas le fil du geste parmi les fils actifs ; tout ce qui suit 0.b et 0.c si elles ne sont pas `match` | aucun connu, jamais observé : les attendus sont le fake (`state.md`, `gateway.md`, « Fils ») |
| UR-231 | hors geste passé ou expiré (3 gestes) ; 1.b à 1.r sans le geste 1.h ; 1 et 1.r si 1.dr ne relit pas l'overwrite (bot administrateur ou à plusieurs rôles) ; 3.0 à 4.r dans ce cas aussi ; 5 sans le geste 5.h ; 5.0 à 5 sans Community | aucun connu, jamais observé. 3.r ne dit « clic impossible » qu'avec ce que l'utilisateur a vu du bouton |
| UR-209 | hors geste passé ou expiré (2 gestes) ; tout ce qui suit 0.b si elle n'est pas `match` | aucun connu, jamais observé : les attendus sont HO1 à HO5 |
| UR-210 | 1, 2.m, 3.b à 3.f, 5.t (`NotAutomated`) ; hors geste passé ou expiré (6 gestes) ; 5.a et 5.b sans `Users:OtherBot` (clé facultative) ; exige `Users:Second` et l'intent `GUILD_MEMBERS` | aucun connu, jamais observé. Les mentions du point restent à faire à la main |
| UR-212 | hors geste passé ou expiré (6 gestes) ; 4 sans `Guilds:G2` (clé facultative) ; exige `Users:Second` | aucun connu, jamais observé : les attendus sont HO6 à HO10. 3.b peut répondre 404 `10009` |
| UR-213 | 7 (`NotAutomated`) ; 4.b hors geste passé (1 geste) | aucun connu, jamais observé : les attendus sont HM5 à HM9. 6 ne vaut que si `@everyone` de `$G1` n'a jamais été modifié |
| UR-214 | aucun `NotAutomated` ; hors geste passé (5 gestes) ; 2.v et 2.t si les gestes de 2.act ne sont pas relus (2.p) ou si le masquage ne l'est pas (1.c1, 2.o) ; 2.t sans le témoin 0.m ; 5.v2 si 5.v ne lit pas l'état vocal (404 ou 403, tous deux nommés) ; tout ce qui suit 0.b et 0.c si elles ne sont pas `match` | aucun connu, jamais observé : les attendus sont le fake (`FakeDiscordState.BotView.cs`, `state.md`, « Ce que la Gateway dit au bot ») |
| UR-088 | 6 (`NotAutomated`) ; 8.k hors geste passé ou expiré (1 geste) ; 7.b et 7.c si 7.a ne crée pas ; 7.f, 8.e et 8.k sans leurs invitations ; 8.a ou 8.f si le réglage n'était pas posé ; 8.c sans 8.a `match`, 8.h sans 8.f `match` | aucun connu, jamais observé : les attendus sont l'hypothèse du point |
| UR-216 | aucun `NotAutomated` ; hors geste passé ou expiré (8 gestes) ; 3.d si 3.c2 ne lit pas `VIEW_AUDIT_LOG` ; 4.d si 4.c ne lit pas `MANAGE_GUILD` ; 2.g sans 2.f, 2.h sans la position lue en 2.f, 2.j sans 2.i, 2.k sans 2.i, 4.e sans 4.c, 2.n, 2.o, 2.p, 2.r, 2.on et 2.back sans 2.m ; tout ce qui suit 0.b si elle n'est pas `match` | aucun connu, jamais observé : les attendus sont le fake (HI1 à HI4) |
| UR-104 | aucun | aucun connu, jamais observé. 6 (`{"emoji":{}}`) attend le refus `BASE_TYPE_REQUIRED` ; « an empty emoji object counts as an emoji » est l'hypothèse écrite dans le point |
| UR-233 | 2, 7.b, 10.e (`NotAutomated`) ; 3 et 4 sans `--steps` ; hors geste passé ou expiré (14 gestes) ; 6.n et 6.s sans Community ; 12, 12.r, 12.w, 3.b0, 3.b, 3.v et 3.f sans *Create Expressions* | aucun connu, jamais observé : les attendus sont ceux de l'ADR 0021 (P1 à P23). Une relance de 3 et 4 : `--steps 0.connect,3,4` |
| UR-230 | 0.n si `$Second` n'a pas de pseudo, 0.r*n* au-delà de ses rôles (captures impossibles) ; hors geste passé ou expiré (8 gestes) ; sans `Guilds:G5`, les étapes de 3 qui écrivent l'emoji de `$G5` (3.q et 3.s restent) ; 2.gb, 3.z et 3.z2 (`NotAutomated`) ; 2.gf et 3.0b si le bot porte un autre rôle que le sien | aucun connu, jamais observé : attendus des amendements 04S et 04H de l'ADR 0004 et 19B de l'ADR 0019 (rôles d'invitation compris ; 2.gf : 403 `50013`, le premier des deux cas du point pour le rôle géré). 1.close passé retient 1.d à 1.m (`Confirm`) ; confirmé sans avoir fermé les DM, 1.e le montre (accepté) et 1.d à 1.m sont à écarter ; 3.d et ce qui en dépend si le bot est administrateur ou porte un autre rôle |

UR-039 : l'attendu de chaque étape est le fake (amendement 09C de l'ADR 0009, aligné sur les runs
des 2026-12-06 et 2026-12-27) ; ce qu'il faisait avant est l'alternative
« (the fake before PAR-GW-06) » ou « (the fake before PAR-GW-08) ». Les étapes 4.f à 4.m, 7.c à
7.e, 12.c à 12.j, 14 et 15 ajoutent des cas au point. Ce que le run du 2026-12-27 n'a pas tranché
se relance avec `--steps 4,7.a,7.e` : 3 `IDENTIFY` (4.a, 4.f, 7.a).

**Ordre de l'étape 4.** Les numéros ne suivent pas l'ordre : 4.a, 4.b, 4.c, 4.f, 4.g, 4.h, 4.m,
4.j, 4.k, 4.i, 4.l. 4.j (jeton faux) passe avant 4.i pour que F soit encore liée à la session de
B. Sur le chemin attendu, 4.j a déjà détaché cette session de F : 4.i reprend donc une session
**détachée** depuis une connexion liée. Extrapolations du fake que l'étape vise : une connexion
dépossédée accepte op 4, 8, 31 et 43 sans effet (4.m) ; un `RESUME` refusé sur une connexion liée
répond op 9 `d: false` sans close (4.j) et lui retire sa session (4.k attend 4003 sur un op 3) ; la
session qu'une connexion laisse en reprenant une autre reste reprenable (4.l, celle de A que W
tenait). Le verdict de 4.m prouve seulement qu'aucun close ne suit les quatre commandes (op 11
reçu), pas qu'elles sont sans effet : les dispatchs sautés avant l'op 11 sont à lire (`skipped` du
journal). 4.f ne répond à UR-136 que pour un `IDENTIFY` sans op 9 préalable.

**Dépendances.** 4.g, 4.h, 4.m et 4.l dépendent de la session que 4.f ouvre : si A ne l'obtient
pas, elles sont `inconclusive`. D'autres dépendances ne sont pas tenues par l'outil (`Needs` tient à
une valeur capturée, pas à un verdict ; `Precondition` arrêterait tout le reste du scénario) ; l'analyse
écarte, quel que soit leur verdict : 4.j si 4.b n'est pas `match`, 4.h et 4.m si 4.g ne l'est pas,
4.l si 4.i ne l'est pas. Si 4.h reçoit « late INVALID_SESSION », écarter aussi 4.m, sur la même
connexion. 7.d reprend la session de 7.c :
si Discord la termine à 7.c (4007), 7.d répond op 9 et ne dit rien du `seq` négatif. 7.e envoie le
`RESUME` sans `seq`, puis le même avec `seq` sur la même connexion : ce second échange est le
contrôle, sans `RESUMED` le refus ne prouve rien. 15 lit `large` sur le premier `GUILD_CREATE`,
d'une guilde de 2 à 50 membres ; 15.b (300) ne prouve que l'acceptation ou le refus.

UR-089 est à moitié porté par UR-017 : la saisie du bot est son étape 4.0 (`run UR-017 --steps 0,4`, qui
couvre aussi UR-141). Elle n'attend que `channel_id` et `user_id` ; la présence de `member`, que UR-089
demande, se lit au JSONL :
`jq 'select(.kind=="gateway.frame" and .step=="4.0" and .t=="TYPING_START") | .payload.d | has("member")' <journal.jsonl>`.

UR-017 : l'attendu est le fake, aligné sur les runs des 2026-12-06 et 2026-12-27 ; ce qu'il faisait
avant est l'alternative « (the fake before PAR-REST-06A) » (1.c, 2.a, 2.b, 4.b, 4.c, 4.e, 4.f, 5,
6.p, 6.y) ou « (the fake before PAR-REST-06B) » (4.c, 6.l, 6.n). Chaque groupe
se relance seul, avec le handle `bot` (`0`) quand il a des fenêtres :

| Relance | Objet | Coût hors préparation (3 ressources) |
| --- | --- | --- |
| `--steps 0,1,2` | idempotence, pin et dépin, `edited_timestamp` relevé | 8 requêtes, 1 `IDENTIFY` |
| `--steps 0,4` | pins et typing d'une catégorie (muette) et d'un forum ; UR-141 (4.0 est le contrôle : sans son `TYPING_START`, le point n'est pas concluant) | 2 salons |
| `--steps 0,6` | `last_pin_timestamp` et `pinned_at` au format REST, `before` valide, date gardée après suppression, relecture après le dépin (6.q), recalcul après un dépin (6.r à 6.z, où 6.w1 relève la date du pin de E pour que 6.z distingue « la date de E est gardée » d'une autre) ; salon à part, 3.b le remplirait. Le groupe 6 se relance **en entier** : ses étapes s'enchaînent | 1 salon, 5 messages |
| `--steps 7` | UR-142, sur le handle `late` connecté après ses salons | 3 salons, 1 DM, 1 `IDENTIFY` |

**Ordre `MESSAGE_UPDATE` / `CHANNEL_PINS_UPDATE`.** Discord n'en a pas de stable (observé le
2026-12-27) : chaque pin et dépin qui a une fenêtre exige **les deux**, dans un ordre quelconque
(`DispatchWindowBuilder.AnyOrder`). Le message système d'un pin (1.a, 2.c, 6.c, 6.g, 6.s, 6.w) suit
les deux ; chacune des places qu'il pourrait prendre avant est une alternative nommée. 7.j et 7.k
exigent les deux sans contrôler le message système. La date de `CHANNEL_PINS_UPDATE` est contrôlée
aux dépins (présente à 1.c et 6.y, `null` à 2.a et 6.p). L'ordre observé se lit dans
`observed_text`.

3.b exige un `$CH1` sans pin : 2.a dépingle `$M`, 2.d supprime le dernier, et les groupes 6 et 7
n'épinglent que dans leurs salons. Le groupe 3 se relance avec `--steps 0,1.a,1.d,2.a,3` : 3.c a
besoin du message système (`1.a`, `1.d`), et sans `2.a` `$M` reste épinglé, donc le 250ᵉ pin est
refusé.

Un pin avant une fenêtre qui interdit `CHANNEL_PINS_UPDATE` (2.c, 6.c, 6.g, 6.w) et l'envoi de C
avant le dépin (6.o) ont leur propre fenêtre ; les dépins n'interdisent que le message système
(`MESSAGE_CREATE` de type 6).

**Lire 7.connect.** L'attendu ne dit que l'arrivée du `GUILD_CREATE` : aucune primitive ne choisit
un élément d'un tableau. L'analyse lit, pour les salons `{never}`, `{unpinned}` et `{voice}` (IDs dans
les entrées `resource`), la valeur de la clé (`null`, une date, ou `"absent"`) :
`jq --arg id <ID> 'select(.kind=="gateway.frame" and .step=="7.connect" and .t=="GUILD_CREATE") | .payload.d.channels[] | select(.id==$id) | if has("last_pin_timestamp") then .last_pin_timestamp else "absent" end' <journal.jsonl>`.
Les dates de 6.d à 6.n se lisent dans le JSONL (`response_body`, chemins précis) : le résumé
remplace une date capturée par son alias (`{afterA}`, `{afterB}`, `{pinnedB}`).

UR-004 : les créations acceptées (12.a, 12.b, 12.d à 12.g, 16.b, 20.a à 20.d, 23, 24.c, 24.e, 24.g par
`CaptureIfCreated` ; les salons vocaux de 11.a et 16.c et la catégorie de 24.a) et le DM de 4.a
(fermé, pas supprimé : ses messages restent) sont nettoyés à l'envers avant le salon
temporaire ; si une fermeture échoue, le geste manuel est écrit dans le journal et le résumé.
Les étapes 14 à 24 créent ce qu'il leur faut : `--steps 14,15,16,17,18,19,20,21,22,23,24` les
relance seules. Le scénario déclare `quota channels-create: 19` (toutes les demandes de création,
la préparation comprise) : la run, même partielle, demande de taper « UR-004 ». 22.b
(`PATCH /guilds/$G1`) n'envoie que des valeurs invalides, dont un nom d'un caractère qui la fait
refuser quel que soit le sort de `verification_level` ; il n'y a donc pas de `Cleanup` de
restauration. Si la guilde changeait quand même (alternative « the guild was changed »), le nom et
le niveau à remettre sont dans la réponse de 22.a au journal ; seul le niveau est observé.
24.i et 24.j renvoient 21.b et 21.c au forum créé en 24.e.
Sauf mention contraire ci-dessus, les attendus des étapes 14 à 24 sont des hypothèses du fake, pas des observations.
UR-008 : 2.c attend `CHANNEL_PARENT_INVALID_PARENT` (observé, et le fake depuis PAR-REST-02A) et
nomme « CHANNEL_PARENT_INVALID (the fake before PAR-REST-02A) ».
UR-010 : les étapes 0 à 9 attendent l'observé, que le fake suit depuis PAR-REST-02C, 02D et M4-REST-10
(anciennes réponses nommées `FormerFake`, dont le salon media que le fake créait). Le fake répond comme
`$G1` quand sa guilde a `NEWS` et `COMMUNITY` (ADR 0018) ; « guild without NEWS » nomme la réponse d'une
guilde sans la fonctionnalité, chez Discord comme dans le fake. Le groupe 10 attend ce que le fake **extrapole** : `topic` ignoré sur un
stage (10.a) et à la création d'un salon vocal (10.b), slowmode appliqué à la création d'une annonce
(10.c), 64000 au plus pour le bitrate d'un stage (10.d), pas de `nsfw` sur une catégorie au `GET`
(10.e) ni dans le `GUILD_CREATE` d'une seconde connexion (10.f, 2ᵉ `IDENTIFY`).

UR-014 : un emoji mal formé vaut 400 `10014` au `PUT` comme au `GET` et aux `DELETE` (observé,
2026-12-27), ce qu'attendent 9.a à 9.d et 10.c ; 9.e à 9.h attendent que le message inconnu passe
avant la forme de l'emoji (`10008`). Un `type` hors bornes ne donne que `ENUM_TYPE_COERCE` (9.m),
et un chemin mal formé masque la query (11.a, 11.b : `errors.limit` absent).

UR-048 1.a nomme aussi 403 `20012` : c'est la réponse observée sur les emojis de l'application d'un
autre bot (UR-079 3.b). UR-089 2 attend `MESSAGE_REACTION_ADD` sans `burst_colors`.

**UR-078 et UR-079** attendent l'observé du 2026-12-27 (voir « Attendus des emojis et stickers ») ; ce
que le point supposait avant est nommé `FormerHypothesis`.

**UR-153 3** lit d'abord `$Join` (3.0) : 3.a et 3.b ne partent que si c'est un salon de `$G1`
(`guild_id`), leur chemin portant l'ID que 3.0 capture (`CaptureIfMatched`). 3.b ne répond qu'à un
message que 3.a a lu de type 7 : sinon 3.a est `mismatch` (alternative qui le dit) et rien n'est
envoyé. Une réponse acceptée est supprimée.

UR-011, étapes ajoutées : 0.e envoie deux pièces jointes pour 4.c ; 7.j et 7.k départagent les
fenêtres de `after` (curseur éloigné, `limit=3`) ; 11 déroule UR-129 ; 12.a envoie un corps **JSON**
de 26 214 446 octets (25 Mio de `content` et l'enveloppe) à côté de 12.b. UR-160 est aux étapes
11.a et 11.b d'UR-014.

**Garde de 0.b.** 2.c, 4.a et 6 suppriment en masse, modifient et suppriment « le message de
l'autre partie » : 0.b ne le capture (`CaptureIfMatched`) que si son auteur est `$Operator`. DM
vide ou dernier message du bot : 0.b est `mismatch` (alternative qui le dit), les trois étapes sont
`inconclusive` et rien de destructeur ne part.

**Alignement du 2026-12-27.** 3 et 10 à 11 attendent le fake d'après PAR-ERR-04B et PAR-ERR-04D
(`FormerFake` pour l'ancien). 10.c édite un message inexistant avec `[]`, que Discord ne convertit
pas : `STRING_TYPE_CONVERT` dit que le corps est jugé avant le message, `10008` l'inverse. 10.f
(`{}`) n'a jamais été observé. **Lire 11.d et 11.e** : le doublon `enforce_nonce` ne doit produire
qu'un `MESSAGE_CREATE`, lu sur le handle `bot` de 11.connect ; les fenêtres reconnaissent le
message à son `content` (« probe enforce nonce »), que seuls ces deux envois portent.

**Lire 4.c.** L'édition ne liste que la première des deux pièces jointes de 0.e : l'attendu (le
fake) est la première gardée et la seconde retirée. L'alternative « the attachment the list omits
is kept too » dit que la liste ne retire rien.

**Lire 12.** 12.b est la procédure d'UR-159 (`ProbeFile.Generated`, 26 214 401 octets) ; 12.a ne
prouve rien d'un envoi multipart. Le corps n'est pas dans le journal : `ProbeHttpHandler` écrit
`payload_json` et, par fichier, le nom, le type et la taille (12.b) ; `BodySanitizer` tronque celui
de 12.a (`truncated`, `length`, les 1 024 premiers caractères), que `plan` affiche
`<'a' x 26214400>` (`PlanRenderer.Abbreviate`). Un refus en amont peut couper la connexion pendant
l'envoi : l'étape est alors `inconclusive` avec la raison `network error: …`
(`HandlerRestTransport`), indice de ce refus. Un envoi plus long qu'`AttemptTimeout` (30 s) plus
1 s par Mio de corps (55 s ici) la rend `inconclusive` avec `timeout: …`.

Relances ciblées : `--steps 0,10` (UR-011, 10.c et 10.f ; `0.b` ne sert pas à ces étapes mais
`0` prépare `$M`), `--steps 11` (UR-129 et UR-011D, autonome : 1 `IDENTIFY`), `--steps 12` (UR-159 ; 12.b seule :
`--steps 12.b`) ; `--steps 0,9` (UR-014), `--steps 0,10` (UR-140), `--steps 11` (UR-160) ;
`--steps 2` (UR-153, 2.d) et `--steps 3` (UR-153 3, avec `Channels:Join`), `--steps 2,10,11`
(UR-001 : sous-ressources non observées et UR-132), `--steps 2.d,2.e,2.g,2.h,2.i,2.j` (UR-001, étape
10 du point : lectures seules), `--steps 1.a,1.b,3,5` (UR-023 : la fenêtre de 3.b et l'étape 5, jamais observées ; `0.connect`
ajouté d'office ; `--steps 1.a,1.b,5` suffit à l'étape 5, qui porte son témoin), `--steps 0,1,3` (UR-009,
tri du listing), `--steps 0,4,6` (UR-010 avec `Channels:Media` : salon media et secondes
observations de `topic`).

**UR-005 et UR-041** demandent à l'opérateur de lancer la commande temporaire `/probe-…` dans le
salon temporaire : l'application n'a pas d'*Interactions Endpoint URL* (sinon rien n'arrive sur la
Gateway), le bot est invité avec le scope `applications.commands`, `Users:Operator` peut utiliser les
commandes. UR-005 dure environ 16 min (jeton de plus de 15 min, attente en dernier, sans geste).
Leurs requêtes doivent partir dans les 3 s du geste : un `since_interaction_ms` au-delà explique un
`10062`. UR-041 supprime à l'étape 5.a son **propre** salon temporaire (le nettoyage le note
`already-gone`).

**Geste manqué** (UR-005, UR-041). Chaque geste a 5 minutes. Passé ce délai, ou après `skip`, son
étape est `inconclusive` et la run **continue** : les étapes qui citent son jeton ou son ID ne sont
pas envoyées (`inconclusive`, « {…} has no value »), un `Wait` compté depuis ce jeton n'attend pas,
et le geste suivant est demandé. Dans UR-005 :

| Geste manqué | Étapes `inconclusive` | Effet sur la suite | Relance |
| --- | --- | --- | --- |
| A (`1.run`) | 1.a à 1.h, 4.a, 4.b | B et C sont demandés ; pas d'attente de 15 minutes, la run finit après C | `--steps 0.connect,1,4` |
| B (`2.run`) | 2.a, 2.b | aucun ; l'attente de B compte dans les 930 s de 4.a | `--steps 0.connect,2` |
| C (`3.run`) | 3.a, 3.b | idem | `--steps 0.connect,3` |

Un geste fait **trop tard**, après l'apparition de la consigne suivante, compte pour le geste
suivant s'il est du même genre (dans UR-005, les trois sont la même commande) : ses cas portent sur
une interaction neuve et restent justes, ceux du geste manqué restent `inconclusive`. Fait avant
cette consigne, il est ignoré. Le nettoyage ne dépend d'aucun geste : la commande et le salon
temporaires sont supprimés dans le `finally`, Ctrl+C compris (`ScenarioRunner.RunAsync`) ; après un
processus tué, `sweep` les retrouve. Dans UR-041, 5.a supprime le salon temporaire même si le geste
E a été manqué (seule 5.b est alors `inconclusive`), un geste C ou D manqué rend aussi 1.f
`inconclusive`, et les groupes de relance sont `0.connect,1.run,1.a,1.b,1.c,1.d` (A),
`0.connect,2,6.a` (B), `0.connect,3,1.e,4` (C), `0.connect,3,1.f,6.run,6.b` (D) et `0.connect,5`
(E), à passer à `--steps`.

**Lire UR-041 1.f.** 1.a et 1.b envoient un jeton altéré ; le jeton d'une autre interaction est
celui du geste C, différé donc encore valide, envoyé sur l'autocomplétion du geste D juste avant 6.b
(callback 8, un choix court), d'où `3` dans la relance du groupe D. Son refus ne dit « jeton
étranger » que si les deux sont vivants : le jeton de C (3.a ou 1.e acceptée) et l'interaction D (6.b
répondue ensuite, 204 ou 400 ; un `10062` en 6.b l'écarte). Le jeton de A ne convient pas : resté sans
réponse, il peut être invalidé après 3 s.

**Lire UR-005 3.b.** Sans réponse, `@original` n'existe pas non plus : un `match` de 3.b ne prouve
le cas « après un modal » que si 3.a est `match`.

### Interactions : gestes et relances (MP-04D)

| Scénario | Gestes de l'opérateur | Relances (`--steps`) |
| --- | --- | --- |
| UR-033 | commande à option `CHANNEL` visant le salon temporaire ; sous-commande `list` ; commande globale dans le DM avec le bot | `0,1`, `0,2`, `0,3` |
| UR-042 | la même commande deux fois | `0.connect,1.run,1.a`, `0.connect,2,3`, `4.a,4.b` |
| UR-043 | la même commande trois fois (éphémère, publique, différée) | `0.connect,1,4,5`, `0.connect,2,4,6`, `0.connect,3,4,7` |
| UR-044 | la commande une fois | `0,1` (passe 1), `0,1.run,1.a,1.d,2,3` (passes 2 et 3 : la 3 est le contrôle de la 2), `0,1.run,1.a,1.d,3` (passe 3) |
| UR-049 | l'entrée globale puis l'entrée de guilde d'un même nom | `0,1`, `0,2` |
| UR-052 | la commande deux fois, puis un message dans le salon | `0.connect,1` (UR-052), `0.connect,1.run,1.a,1.b,2,3.run,4,5` (UR-053) |

Les prérequis sont ceux d'UR-005 (pas d'*Interactions Endpoint URL*, scope `applications.commands`,
`Users:Operator` autorisé à utiliser les commandes), plus un DM ouvrable avec le bot (UR-033) et une
guilde sur le shard 1 de 2 (UR-044).

**Commandes globales (UR-033 `3.global`, UR-049 `0.global`).** Chacune est créée par une étape, avec
son `Cleanup` `DELETE`, et annoncée par `Cost.Destructive` ; après un processus tué, `sweep` la
retrouve à son nom `probe-urNNN…`.

**Gestes terminés par tout `INTERACTION_CREATE` (UR-049).** Les deux gestes finissent sur n'importe
quelle commande de l'opérateur dans le salon (`HumanCompletion.Event`), et la fenêtre de l'étape juge
`data.id` : une complétion `Command` aurait changé un mauvais ID en expiration.

**Préconditions (UR-044 `0.guild`, UR-033 `3.dm`).** La préparation qui échoue n'arrête pas la run :
sans guilde sur le shard 1, `0.guild` (`GET /guilds/{guild}`, `Precondition`) porte la raison et
retient tout le reste, `IDENTIFY` et consigne compris. `3.dm` retient de même le geste dans le DM.

**Une fenêtre par étape (UR-044).** Une étape n'observe qu'un handle : les trois passes d'intents sont
donc trois handles de deux shards connectés l'un après l'autre, les passes 2 et 3 sur des followups
éphémères de la même interaction.

### Application installée par l'utilisateur (MP-UR125)

`Ur125UserInstall` porte UR-125, UR-126, UR-127 et UR-139 : un geste par lieu, les attendus étant
ceux du fake. `Ur135InstalledWithoutBot` porte UR-135, `$G2` cette fois autorisée sans le bot, et le
point (7) d'UR-125. Les aides communes sont dans `UserInstallProbe`. Lancer **UR-125 d'abord** : il
exige `$G2` sans autorisation, UR-135 l'exige autorisée.

**Préparation, à la main** (l'outil ne prend aucun jeton OAuth2, UR-168) :

| # | À faire | Vérifié par | À remettre après |
| --- | --- | --- | --- |
| 1 | Portail des développeurs, *Installation* : cocher **User Install** (contexte d'installation) ; aucune *Interactions Endpoint URL* dans *General Information* | `0.app` | décocher *User Install* si l'application ne doit pas le rester |
| 2 | Toujours dans *Installation*, copier l'*Install Link*, l'ouvrir avec le compte `$Operator` et choisir **Add to my apps** ; `$Second` n'installe rien | `0.app` affiche le compte d'installations ; le payload de `1.run` porte la clé `"1"` | `$Operator` : *User Settings* → *Authorized Apps* → retirer l'application |
| 3 | `$G2` : le bot n'y est pas et l'application n'y est **pas du tout** autorisée (*Server Settings* → *Integrations*) | contrôle « without the bot » avant la run, puis `0.g2` (403 `50001`) | — |
| 4 | `$G2` : `$Operator` en est propriétaire, `$Second` un membre sans rôle, et `@everyone` **sans** « Mention @everyone, @here and All Roles » (les trois autres droits de réponse laissés) | `app_permissions` de `2.run` (311296) | rendre le droit à `@everyone` |
| 5 | `$Operator` et `$Second` : un DM entre eux ; un **group DM** créé par `$Second` avec `$Operator` et un ami, l'ami retiré ensuite (un payload qui nomme un compte hors configuration est écarté) | `5.run`, `7.run` | quitter le group DM |

`0.app`, `0.g2`, `0.global` et `0.dm` sont des préconditions : une préparation manquante arrête le
scénario avant tout `IDENTIFY` et toute consigne, avec sa raison.

| Geste | Fait par | Lieu | Points |
| --- | --- | --- | --- |
| `1.run` commande | `$Operator` | `$CH2` de `$G2` | UR-125 (1), UR-126 (1), UR-127 (1) |
| `2.run` clic | `$Second` | même message | UR-125 (5), UR-127 (2) |
| `3.run` commande | `$Operator` | salon temporaire de `$G1` | UR-125 (2), UR-126 (3) |
| `4.run` commande | `$Operator` | DM avec le bot | UR-125 (3) |
| `5.run` commande | `$Operator` | DM avec `$Second` | UR-125 (4), UR-126 (2), UR-139 (1, 2, 5) |
| `6.run` écrire, réagir, cliquer | `$Second` | même DM | UR-139 (3, 4, 7) |
| `7.run` commande | `$Operator` | group DM | UR-125 (4), UR-127 (3), UR-139 (6) |
| `8.run` commande de guilde | `$Operator` | salon temporaire de `$G1` | UR-125 (6) |

**Relances.** `--steps 0,<groupes>` : `0` porte les préconditions, la commande globale et la
connexion. Les témoins restent avec leur cas : `0,1,2` (clic), `0,5,6` (DM entre utilisateurs). Le
témoin à clé `"0"` de la limite de followups est le groupe `3`.

**DM entre les deux comptes** : son ID est pris sur `5.run`. `5.a` juge le silence du message
public, `6.run` que ni le message, ni la réaction, ni la saisie de `$Second` n'arrivent au bot,
`6.a` l'éphémère (`EphemeralToTheBot`, comme `2.a`). Le silence de `6.run` **n'a pas de témoin** : un
clic de `$Second` sans message ni réaction rend aussi `match`. L'utilisateur note que les deux gestes
ont été faits (la consigne le demande, la `Deviation` le rappelle au résumé) ; sans cette note, le
verdict ne prouve que le clic. `7.run` juge les deux `channel.recipients` du
group DM.

**Permissions du bot** (`3.run`, et `10.run` d'UR-135) : la fenêtre n'exclut que les quatre droits
de réponse (`442368`) pour `app_permissions` et `channel.app_permissions`. Que ce soient ceux du bot
se lit à l'analyse : dans UR-125, `channel.app_permissions` égale `app_permissions` à `3.run` ; dans
UR-135, comparer `10.run` à `10c.run`.

**`NotAutomated`** (`5.routes`, `6.commands`, `7.channel`) : les routes de salon d'un salon privé
sans le bot (MP-UR139B, sur le group DM de la configuration de MP-UR022A) et le `CHANNEL_CREATE`
d'un group DM créé avant la run. Ce que le client propose à `$Second` (UR-139, 7) se note à la main
pendant `6.run`. UR-125 (7), le clic après l'expulsion du bot, se joue dans UR-135.

**Effets qui restent** : les messages envoyés dans `$CH2`, le DM des deux comptes, le group DM et le
DM avec le bot. La commande globale est créée par `POST` sous un nom propre à la run et supprimée au
nettoyage ; après un processus tué, `sweep` la retrouve.

**UR-135, préparation en plus** (les lignes 1, 2 et 4 ci-dessus restent) :

| À faire | Vérifié par | À remettre après |
| --- | --- | --- |
| Portail des développeurs, *OAuth2* → *URL Generator* : scope `applications.commands` **seul** ; ouvrir l'URL avec `$Operator` et choisir `$G2` | `0.g2` (200) ; contrôle « without the bot » avant la run | *Server Settings* → *Integrations* de `$G2` → retirer l'application (obligatoire avant de rejouer UR-125) |

**`6.run` est le geste le plus risqué** : tant qu'il n'est pas retiré, **tous les membres de `$G2`
sont administrateurs**. `$G2` ne doit contenir que des comptes de test ; sinon taper `skip`. Le
retrait est demandé aussitôt après, par `6.restore` (après la réponse `6.a`, due en 3 s), même si
`6.run` a été passé ou a expiré. `6.restore` ne s'affiche ni après Ctrl+C ni après un autre arrêt
(Gateway en échec, fusible, budget, 401, journal) : la liste « à défaire à la main » le redit alors,
en tête. Un rôle temporaire sur un seul compte ne répond pas au point : `app_permissions` y est tiré de `@everyone`,
pas des rôles de l'invocateur.

**Vérification du retrait** : `7.a` relève les `roles` de `$G2` et juge le rôle d'ID `$G2`,
`@everyone` (`Json.RoleWithout`) : ses `permissions` ne doivent pas porter le bit 8
(*Administrator*). Ce verdict `match` est la seule preuve qui retire la ligne de la liste « à
défaire à la main » : l'Entrée de `6.restore` n'en est pas une. S'il y est encore (alternative
« Administrator is still on »),
le retirer tout de suite ; `8.click` le signale aussi par son alternative « the response bits with
Mention everyone ». À `6.run`, « les quatre droits d'avant » veut dire qu'*Administrator* n'ajoute
rien **ou** que le rôle n'a pas été enregistré : les `roles` de `7.a` ne les départagent pas, le
retrait étant déjà fait ; en cas de doute, rejouer `0,1,6`.

**Preuves liées aux gestes** : `7.b` et `7.c` prennent la guilde dans le `GUILD_CREATE` de `7.run`,
`8.a`, `8.click` et `9.a` dans le `GUILD_DELETE` de `8.run` (`{invited}`, `{expelled}`, tous deux
`$G2`, que le résumé écrit `$G2`). Sans le geste, ces étapes sont `inconclusive` et leurs requêtes ne
partent pas. La fenêtre de `8.run` attend `GUILD_CREATE` puis `GUILD_DELETE` : un `GUILD_DELETE` seul
(départ de `7.b` arrivé en retard) est un `mismatch`, et `8.a` à `9.a` ne prouvent alors rien.
`11.g2r` relit la surcharge posée à `11.g2` : le silence de `11.g2` ne vaut que si elle existe.

Pendant la run : `7.run` et `8.run` invitent le bot (URL à scope `bot`), `8.run` l'expulse ; `9.run`
réautorise `applications.commands` seul ; `11.g2` et `11.g1` désactivent une commande pour
`@everyone` (retirer la surcharge de `$G1` avant `10c.run` si la commande n'est plus proposée).

| Geste | Fait par | Ce qui le termine | Points |
| --- | --- | --- | --- |
| `4.run` commande de guilde dans `$CH2` | `$Operator` | interaction | UR-135 (4) |
| `5.run` commande globale `[0, 1]` | `$Operator` | interaction | UR-135 (5) |
| `6.run` `@everyone` administrateur, commande | `$Operator` | interaction | UR-135 (6) |
| `6.restore` retirer *Administrator* | `$Operator` | Entrée | sûreté |
| `7.run` inviter le bot | `$Operator` | `GUILD_CREATE` | UR-135 (7) |
| `8.run` réinviter puis expulser | `$Operator` | `GUILD_DELETE` (fenêtre : `GUILD_CREATE` puis lui) | UR-135 (8) |
| `8.click` clic sur le bouton de `5.a` | `$Second` | interaction | UR-125 (7) |
| `9.run` réautoriser | `$Operator` | Entrée | UR-135 (9) |
| `11.g2`, `11.g1` permissions d'une commande | `$Operator` | Entrée, puis `APPLICATION_COMMAND_PERMISSIONS_UPDATE` | UR-135 (11) |
| `10.run`, `10c.run` commandes dans `$G1` | `$Operator` | interaction | UR-135 (10) et son contrôle |

**Relances** : `0` porte les préconditions, la connexion et les créations de commandes globales et de
`$G1` ; la commande de `$G2` est l'étape `1.a`. Groupes : `0,2` (lectures), `0,1` (routes de
commandes), `0,1,4`, `0,1,6`, `0,5`, `0,5,7,8` (le clic a besoin du bouton et de l'expulsion),
`0,1,8,9` (`8.click` demande alors le bouton qu'un run précédent a laissé dans `$CH2`, sinon
`skip`), `0,1,11`, `0,10,10c`.

**Si `9.run` n'est pas fait** (passé, expiré, run arrêté), l'application n'est plus autorisée dans
`$G2` et le nettoyage de la commande de `$G2` finit en `failed` (403) : réautoriser l'application
(`applications.commands` seul), puis supprimer la commande à la main.

**À défaire à la main** (déclaré par les scénarios, affiché par le socle : « À défaire à la
main ») :

| Entrée | Listée | Retirée par |
| --- | --- | --- |
| *Administrator* sur `@everyone` de `$G2` (en tête) | `6.run` demandé | `7.a` (`match` : rôle lu sans le bit 8) ; sans `7.a` (`--steps`, bot absent), elle reste |
| bot à expulser de `$G2` | `7.run`, `8.run` demandés | `7.b` (`match`) ; le nettoyage posé par `7.a` |
| surcharges de `/probe-ur135g` (`$G2`), `/probe-ur135c` (`$G1`) | `11.g2`, `11.g1` demandés | la suppression de la commande au nettoyage |
| autorisation de l'application dans `$G2` | préparation | rien |
| « Mention @everyone… » de `$G2` | préparation (UR-125 et UR-135) | rien |
| application du compte `$Operator`, *User Install* | préparation (UR-125 et UR-135) | rien |
| group DM à quitter | préparation (UR-125) | rien |

Autres scénarios : **UR-150** liste le départ de `$Second` (en tête, `151.3`, retiré par `151.1`),
ses rôles et son pseudo à lui rendre (en tête, `151.3`, que rien ne retire : revenir ne les rend
pas), le statut personnalisé (`1.b`), et en préparation les statuts à remettre et le lien d'invitation ;
**UR-081** liste le sticker déposé (`7.a`), retiré par `7.e` seul (`GET` du sticker en 404 `10060`).

**Effets qui restent** : les messages envoyés dans `$CH2` ; après un processus tué, `sweep` retrouve
les commandes globales.

### Permissions et fonctionnalités de guilde (MP-UR192, MP-UR176)

UR-192 mesure des refus : le bot doit manquer d'une permission **sans jamais perdre le moyen de
nettoyer**. Il ne retire rien à son rôle lui-même.

- **Permission d'un salon** : des salons temporaires portent un overwrite qui la refuse à un rôle de
  la run (`TempRole`), que le bot se donne après les avoir créés (0.l). Le retrait de ce rôle s'exécute
  avant toute suppression de salon ou de webhook : un `CONNECT` refusé refuse aussi `MANAGE_CHANNELS`
  sur un salon vocal (`permissions.mdx`, « Implicit Permissions »), et seul ce retrait le rend
  supprimable.
- **Permission de la guilde** : l'utilisateur la retire du rôle du bot puis la rend (gestes A.1, B.1,
  C.1). Chaque étape qui la suppose absente tient à une lecture des rôles (`Needs`) ; C.2 et C.3
  prouvent qu'elle est revenue et retirent les lignes « à défaire à la main ».
- **Rôle au-dessus du bot** (4.a à 4.c, 6) : l'utilisateur y glisse un rôle de la run (D.1), puis le
  redescend (E.1) ; sans cela, le bot ne peut pas le supprimer. 4 et 6 tiennent à deux témoins du
  groupe D : D.2 lit le rôle au-dessus de celui du bot (`Json.RoleAbove`), D.3 renomme un rôle resté
  dessous. Sans `MANAGE_ROLES` (non rendue à C.1), tout 4 répondrait `50013` quelle que soit la
  hiérarchie.
- **Expulsions** : aucune (UR-167) ; 3 vise le snowflake `1`.

Préparation d'UR-192 : le rôle géré est le seul rôle du bot (0.a), en position 2 au moins, sans
`ADMINISTRATOR` (0.b, précondition de tout le reste), `KICK_MEMBERS`, `CREATE_INSTANT_INVITE` ni
`MUTE_MEMBERS`, avec `VIEW_CHANNEL`, `MANAGE_CHANNELS`, `MANAGE_ROLES`, `MANAGE_WEBHOOKS`,
`SEND_MESSAGES`, `CONNECT` et `READ_MESSAGE_HISTORY` ; `@everyone` n'a aucune des permissions que la
run suppose absentes ; `$Second` est membre de `$G1`. **Relance** : `--steps` ajoute les préconditions,
pas les gardes qui donnent un `Needs` : nommer les groupes (`--steps 0,A,2,7,8.c,8.d,C` ;
`0,A,B,8.b,C` ; `0,D,6,4,E` ; sans geste `0,1,3,5,8.a,9,10,11,12,13`).

**UR-193** ne tente jamais de supprimer le rôle du bot : le rôle géré essayé est celui de
`$OtherBot`, que l'utilisateur invite (permissions=1024), expulse, réinvite (permissions=0) puis
expulse. L'entrée « retirer `$OtherBot` » reste listée tant que 1.c ou 1.g ne l'a pas montré parti.
3.0 précède 3.c après le groupe 6 : précondition, elle ne retient ainsi que les étapes qui veulent
`$OtherBot` absent. 2 tient au rôle invité lu sous celui du bot (1.b) et au rôle de la run créé en
préparation (`MANAGE_ROLES`). 2.e ne distingue pas le rôle géré de la hiérarchie : le rôle du bot
n'est pas sous lui-même.

**UR-176** écrit les `features` de `$G5` (`INVITES_DISABLED`, `RAID_ALERTS_DISABLED`, `VERIFIED`)
seulement si 0.a a prouvé qu'elle n'en a aucune modifiable : la liste vide envoyée ensuite, et au
nettoyage, la rend telle qu'elle était. `COMMUNITY` n'est pas écrit (l'activer change des réglages
qu'aucune requête ne rend) ni `DISCOVERABLE` (il publie la guilde). `INVITES_DISABLED` suspend les
invitations d'une guilde de test pendant quelques secondes. 5.a à 5.d jugent la valeur rendue : un 200
qui ignore le champ est une alternative nommée. 4.b ne part qu'après un salon media de `$G1` lu par
4.a.

**Effets qui restent** : un run arrêté entre A.1 et C.1 laisse le bot sans la permission, donc le rôle
de la run sur lui et les salons : rendre les permissions à la main, puis `sweep` **deux fois** (les
salons passent avant les rôles, et le salon vocal ne s'efface qu'une fois le rôle supprimé). Un rôle
resté au-dessus du bot se supprime à la main. Une run d'UR-194 arrêtée pendant le timeout du bot :
attendre sa fin, puis `sweep`. Les salons créés par l'activation de Community (UR-176) peuvent rester
après sa désactivation : ils sont listés à part, à supprimer à la main. Après un processus tué,
`sweep` ne rétablit ni les positions de rôles ni les `features` de `$G5` : réactiver alors les
invitations et les alertes d'activité dans ses réglages. Créations : trois rôles pour UR-192 (un
quatrième si 2 est accepté), deux pour UR-193, quatre pour UR-176 ; aucun pour UR-194.

### Permissions : overwrites, contenu, mentions (MP-PERM-01)

`Ur209OverwriteGrants`, `Ur210MentionsVoiceAndEvents`, `Ur212OverwriteEdgeCases` et
`Ur213MessagePermissions`. Le rôle géré est le seul rôle du bot (0.a), sans `ADMINISTRATOR` (0.b,
précondition). Rien n'est retiré de ce rôle par le bot :

- **Permission refusée** : un overwrite d'un salon temporaire vise le bot lui-même (aucun rôle à
  créer). Il ne cache jamais le salon et ne refuse ni `MANAGE_CHANNELS` ni `MANAGE_ROLES`, donc le
  salon reste supprimable. `CONNECT` passe par un rôle temporaire que le bot se donne, et dont le
  retrait s'exécute avant les suppressions.
- **Ce qu'un bot ne peut pas écrire** (accorder ce qu'il n'a pas, ou `MANAGE_ROLES`) : un geste de
  l'utilisateur sur un salon ou une catégorie temporaire. Ajouter le rôle aux permissions d'un salon
  est déjà un `CHANNEL_UPDATE` : le geste attend l'overwrite qui porte le `allow` voulu, et une garde
  `GET` le relit (UR-209 A.2 et B.2, UR-212 8.a1). La valeur attendue est exacte : la consigne demande
  de laisser toutes les autres permissions sur la barre neutre.
- **Gestes qu'un dispatch ne prouve pas** : n'importe quel `GUILD_ROLE_UPDATE` du rôle termine
  UR-212 7.on ; 7.back renomme un rôle de la run, et son 200 seul prouve le retour de
  `MANAGE_ROLES` (7.b et 7.c en dépendent, il retire l'entrée « à défaire »). UR-210 5.b finit sur
  Entrée : sa fenêtre porte sur la guilde lue du ban (5.a), et l'entrée « à défaire » reste listée.
- **Mentions** : aucune mention réelle n'est envoyée et aucune exception n'est ajoutée ; une forme
  inerte ne prouverait rien sur le filtrage. Ces cas sont `NotAutomated`. De l'étape 2 d'UR-210,
  seul `tts` est mesuré : webhook du bot (2.a, 2.b) contre webhook de l'utilisateur (2.a1, lu par
  2.1 tant qu'il est le seul du salon).

**Préparation.** Le détail, permission par permission, est la note de coût que `plan` affiche : un
bot ne peut refuser par overwrite que ce qu'il a. UR-209 veut un bot sans `MANAGE_MESSAGES`
(précondition 0.b). UR-210 veut un bot sans `BAN_MEMBERS` ni `VIEW_AUDIT_LOG`, avec
`MANAGE_WEBHOOKS` et `CREATE_INSTANT_INVITE`. UR-210 et UR-212 déplacent `$Second` en vocal. Les
clés facultatives sont `Users:OtherBot`, membre de `$G1` (bans d'UR-210), et `Guilds:G2`,
application autorisée sans le bot (4 d'UR-212).

**Coûts.** Aucun `IDENTIFY` au-delà de 2 par run ; 6 gestes au plus par scénario.

| Point | Rôles créés | Salons créés | Commandes créées | Gestes |
| --- | --- | --- | --- | --- |
| UR-209 | 1 | 6, plus un si 3.c est accepté | 0 | 2 |
| UR-210 | 1 | 7 | 1 | 6 |
| UR-212 | 2 | 9, plus le DM de `$Operator` | 4 | 6 |
| UR-213 | 0 | 5 | 0 | 1 |

**Relance.** `--steps` ajoute les préconditions, pas les gardes qui donnent un `Needs` ni les
salons : nommer les groupes. UR-209 : `0,2` ; `0,A,4,1` ; `0,B,3` ; `0,5`. UR-210 : `0,2` ; `0,3` ;
`0,4,6` (6 a besoin du salon rempli par 4) ; `0,5`. UR-212 : `0,1,2,3` ; `0,5,6` ; `0,7` ; `4` ;
`0,8`. UR-213 : `0,6` ; `0,1,2` ; `0,5` ; `0,3,4`.

**À défaire à la main, effets qui restent.**

- UR-209 : rien ; les overwrites des gestes disparaissent avec leurs salons.
- UR-210 : débannir `$OtherBot` et le réinviter au besoin (liste « à défaire » dès 5.a). Après un
  processus tué entre 5.c et le nettoyage, le salon `probe-ur210-quiet-*` refuse `MANAGE_CHANNELS`
  au bot : le supprimer à la main. Entre 4.d et 4.f, lancer `sweep` **deux fois**. Les invitations
  de 5.d et 5.e partent avec leurs salons, ou expirent en 5 minutes.
- UR-212 : rendre `MANAGE_ROLES` au rôle du bot (7.off), puis lancer `sweep` **deux fois** ; retirer
  le refus d'« Embed Links » posé dans `$G2` (4.b). `$Second` peut rester muet après un processus tué :
  le rétablir à la main. Après 5.role, `sweep` **deux fois** ; 5.off reprend le rôle avant que l'étape 7
  retire `MANAGE_ROLES`. Après un processus tué passé 4.a, la commande `probe-ur212-here-*` reste dans
  `$G2`, que `sweep` ne lit pas sans le bot : y autoriser le bot, lancer `sweep`, puis le retirer et
  autoriser de nouveau l'application avec `applications.commands` seul.
- UR-213 : rien.

### Salons masqués au bot (MP-PERM-02)

`Ur214HiddenChannels`. Un bot qui ne voit pas un salon ne peut ni modifier ses overwrites ni le
supprimer. La règle : `VIEW_CHANNEL` n'est refusé qu'à des **rôles temporaires de la run**, sous
celui du bot (0.c, précondition), qu'il se donne ; jamais à lui-même, à son rôle ni à `@everyone`.
La vue se rend en retirant le rôle (`MANAGE_ROLES` de guilde suffit), jamais en supprimant
l'overwrite. Les retraits sont le nettoyage des `PUT …/members/{bot}/roles/{role}`, enregistrés après
les créations de salons : ils s'exécutent avant les suppressions.

- **Ce qui est joué.** Masquage d'un salon par un overwrite posé sur un rôle porté (1.b), d'un salon
  texte et d'un vocal par le don d'un rôle qu'ils refusent (1.c), d'une catégorie et de ses salons
  synchronisés (1.e) ; gestes du tiers dans un salon masqué (2.act) ; second client pour le
  `GUILD_CREATE` (4) ; état vocal et webhook (5) ; interaction, réponse publique et éphémère (6) ;
  vue rendue (3.a à 3.c), catégorie créée avant ses salons pour que « la catégorie en dernier » et
  « par ID » diffèrent.
- **Ordre.** 0, 1, 2 (le geste), 4, 5, 6, 3 puis les preuves de 2 : le silence de 2 se juge depuis
  2.act (`ExpectDispatchesSince`) sur 2.v et 2.t, après qu'une lecture a montré l'épingle éditée et
  réagie (2.p), la suppression (2.v) et l'overwrite (2.o). Les témoins 0.m et 0.n montrent que le bot
  recevait `TYPING_START` et `MESSAGE_CREATE` de ce salon. 5.v2 ne part que si 5.v lit l'état vocal.
- **Processus tué après 1.a.** Lancer `sweep` **deux fois** : `GET /guilds/{guild}/channels` omet les
  salons masqués ; la première passe supprime les rôles, la seconde les salons. Un `PUT` de rôle dont
  la réponse est perdue n'a pas de nettoyage : les rôles partent quand même en fin de run, les salons
  restants se balaient avec `sweep`.
- **Coûts.** 3 rôles, 6 salons, 1 commande, 1 webhook, 5 gestes, 2 `IDENTIFY`.
- **Préparation.** Bot à un seul rôle, sans `ADMINISTRATOR`, avec `VIEW_CHANNEL`, `MANAGE_CHANNELS`,
  `MANAGE_ROLES`, `MANAGE_WEBHOOKS`, `SEND_MESSAGES`, `READ_MESSAGE_HISTORY`, `PIN_MESSAGES` et
  `CONNECT` ; `$Operator` propriétaire ou administrateur de `$G1`, hors de tout vocal.
- **À défaire à la main** : rien. `$Operator` reste dans le vocal jusqu'à sa suppression.

### Invitations (MP-UR088)

`Ur088InviteBounds` et `Ur216InvitePermissions`. Toute invitation est créée sur un salon temporaire
de la run et part avec lui ; la seule exception de chemin est le message privé d'UR-088 5, où la
création attendue est un refus.

**UR-088.** Bot `GUILDS`, `GUILD_INVITES`, `GUILD_VOICE_STATES`.

- 3 juge une réutilisation par `created_at`, égal à celui du premier `POST`, et par le silence
  d'`INVITE_CREATE` ; le journal donne le même alias aux deux codes.
- 6 reste à la main : il faut le code d'une invitation d'une guilde que le bot a quittée, que
  l'outil ne reçoit pas.
- 7 attend 62 s, puis environ quatre minutes ; l'absence d'`INVITE_DELETE` se juge depuis 7.a
  (`ExpectDispatchesSince`).
- 8 désigne un salon de la run comme salon système, puis comme salon AFK, et le supprime : c'est
  un **effet destructeur** déclaré sur 8.c, 8.e, 8.h et 8.k (confirmation saisie). Les deux salons
  sont à noter avant le run ; les valeurs lues et relevées en 8.a et 8.f sont rendues par le
  nettoyage seul. Processus tué : les remettre à la main, `sweep` ne rend aucun réglage de guilde.
  Réglage vide au départ : l'étape de lecture est `inconclusive`, il n'y a rien à rendre. Un run
  partiel prend 8 en entier (`--steps 0,8`). 8.c et 8.h exigent que 8.a et 8.f soient `match`
  (capture `id` par `CaptureIfMatched`, puis `Needs`) : une lecture ratée ou écartée les retient,
  un réglage vide non. 8.k ne part que si le `VOICE_STATE_UPDATE` d'`$Operator` a prouvé le geste.

**UR-216.** Bot `GUILDS`, à un seul rôle, sans `ADMINISTRATOR`, `MANAGE_GUILD` ni
`PRIORITY_SPEAKER` (précondition 0.b).

- **Ce que le bot se retire.** La vue d'un salon, par un rôle temporaire qu'il se donne (3.b),
  comme pour UR-214 ; `CREATE_INSTANT_INVITE`, par des overwrites sur lui-même qui ne touchent ni
  `MANAGE_CHANNELS` ni `MANAGE_ROLES`.
- **Processus tué.** Avant `sweep`, dans Server Settings > Roles : rendre Manage Roles au rôle du
  bot, redescendre `probe-ur216-above-…` sous lui (un rôle au-dessus ne se supprime pas) et retirer
  Manage Server ; puis `sweep` **deux fois** (la première passe supprime le rôle qui cache un
  salon, la seconde le salon).
- **Preuves.** 3.d exige `VIEW_AUDIT_LOG` lu en 3.c2, 4.d `MANAGE_GUILD` lu en 4.c. Chaque geste
  sur un rôle finit sur l'état demandé : bits donnés ou retirés (`Grants`, `Withholds`), masque
  exact du rôle temporaire (2.e), position (2.h, 2.k). La consigne de 2.h dit de taper `skip` si
  le geste est fait et que rien ne se passe : 2.i le lit. 4.e et 2.on ne sont demandés que si 4.c
  et 2.m ont lu le changement à défaire (un geste fait puis passé compris), 2.k que si 2.i est
  `match`.
- **Ce que l'utilisateur change.** `MANAGE_SERVER` (4.b, 4.e), Priority Speaker d'un rôle (2.e),
  la position d'un rôle au-dessus de celui du bot (2.h, 2.k), `MANAGE_ROLES` du bot (2.off, 2.on)
  et un overwrite *Manage Permissions* (2.p). Les trois changements à défaire restent listés
  jusqu'à la lecture qui les montre défaits (4.f, 2.l, 2.back).
- **Ordre.** 3 et 4 d'abord : la liste de la guilde ne porte alors que l'invitation du salon caché.
  Puis 1, avec un témoin 1.w (le même corps est refusé en `50035` là où le bot peut inviter), puis 2.
- **Préparation.** `VIEW_CHANNEL`, `CREATE_INSTANT_INVITE`, `MANAGE_CHANNELS`, `MANAGE_ROLES`,
  `VIEW_AUDIT_LOG` ; `@everyone` sans Priority Speaker.

### `MESSAGE_CONTENT` (MP-UR128)

`Ur128MessageContent` : ce qu'une application sans `MESSAGE_CONTENT` lit d'un message. La session
(handle `bot`) s'identifie avec `GUILDS` et `GUILD_MESSAGES` seuls, pour les deux groupes. Aucun texte
n'est comparé ni relevé : chaque attendu et chaque relevé sur un contenu est une forme (« Attendus »), le
contraire de l'hypothèse étant une alternative nommée (`the content is readable` ou `… is empty`). Chaque
absence a son témoin : une lecture REST (ou la réponse d'un `POST`) faite avec l'intent, qui distingue un
contenu vidé d'un contenu jamais écrit.

**Préparation, à la main.**

| À avoir | Pour |
| --- | --- |
| `ApplicationId`, `Guilds:G1`, `Users:Operator` | les deux groupes |
| Portail des développeurs, *Bot* → *Privileged Gateway Intents* : **MESSAGE CONTENT INTENT activé** au départ | les deux groupes (`0.flags`, `k.0`) |
| bot dans `$G1` avec `MANAGE_CHANNELS`, `MANAGE_ROLES`, envoi et lecture de l'historique ; scope `applications.commands` | préparation, `e.0`, `k.role` |
| une application de test **non vérifiée**, que rien d'autre n'exécute pendant la run | k à m (`k.0`) : intent coupé, toute session de l'application qui le demande est refusée (close 4014), et sur une application vérifiée l'accès vient d'une revue que ce geste remettrait en cause |
| opérateur dans `$G1` : *Mention @everyone*, *Create Polls*, *Pin Messages* (ou *Manage Messages*) | e.3, g.1, k.6, k.7 |
| `Channels:Join` (facultatif) : un salon de `$G1` dont le dernier message est une arrivée de membre | m.2 à m.4 |

**Lancement**, l'intent activé au départ des deux :

```bash
dotnet run --project tools/Enx.NetCord.Testing.Probe -- run UR-128                  # a à j, 12 gestes
dotnet run --project tools/Enx.NetCord.Testing.Probe -- run UR-128 --steps k,l,m    # k à m, 7 gestes
```

Le second demande de **désactiver** l'intent (`k.off1`, après les préparations et leurs témoins `k.w1` à
`k.w5`), puis de le **réactiver** (`k.z1`). L'état est lu dans les `flags` de `GET /applications/@me` :
`0.flags` demande l'un des bits 18 et 19, `k.0` le bit 19 sans le bit 18 (intent d'une application non
vérifiée), `k.off2` aucun des deux. Ce sont des préconditions : rien n'est envoyé ensuite, aucun geste demandé, et
l'alternative nommée dit quoi faire (pour `k.0` : activer l'intent, le **laisser** activé, relancer et ne
le couper que quand `k.off1` le demande ; pour `k.z2` : l'activer suffit). La ligne « réactiver l'intent »
est listée « à défaire à la main » dès `k.off1` ; seul `k.z2` (`match`) la retire. Après un arrêt entre les
deux, ou un `k.off2` en `mismatch` (`k.z1` et `k.z2` ne partent alors pas), vérifier le portail à la main.

**Propagation d'un changement du portail : limite.** Rien ne documente en combien de temps un intent coupé
atteint les `flags`, ni que le filtrage des réponses REST les suit aussitôt. La run attend 30 s après
`k.off1` (`k.wait1`), lit les `flags` (`k.off2`), puis attend encore 60 s (`k.wait2`) : des marges
choisies, pas un délai connu. `k.r8` relit après m le message de `k.r1` : un résultat différent de celui de
`k.r1` montre une propagation en cours, et l'analyse ne conclut alors sur aucune étape `k.r*`, `l` ni `m`.
Deux résultats identiques et lisibles n'excluent pas un filtrage plus lent que la run.

**Rôle du bot.** Un jugement sur la mention d'un rôle n'est rendu que si le bot est lu avec ce rôle :
`e.held` et `k.held` (`GET /guilds/$G1/members/$BOT`, `Json.Holds`) ne capturent que sur `match`. La
référence est dans la portée (`Scope`) des fenêtres de `e.1` et `k.6` et dans les `Needs` de `e.2` et
`k.r3` : sans elle ils sortent `inconclusive`. De même, `c.1`, `j.1` et `k.3` portent dans leur portée le
message ou la réponse que le geste vise.

**Étapes.**

| Cas | Étapes | Geste de l'opérateur | Jugé |
| --- | --- | --- | --- |
| a | a.1 à a.3 | écrire sans mention | dispatch vide, témoin, `referenced_message` de la réponse du bot vide |
| j | j.1, j.2 | cliquer le bouton de la réponse de a | `message.referenced_message.content` lisible |
| b | b.1 à b.3 | mentionner le bot | lisible, réponse comprise |
| c | c.1, c.2 | commande de message sur a | cible lisible dans `resolved.messages`, la réponse et son dispatch |
| d | d.1 à d.3 | transférer a | copie de l'opérateur vide, témoin ; copie du bot lisible |
| e | e.0 à e.4, dont `e.held` | mentionner le rôle, puis `@everyone` | rôle lu sur le bot (`e.held`), puis vide, témoins |
| f | f.1 à f.6 | répondre avec notification au message du bot, lancer la commande slash, répondre à sa réponse | lisible puis vide |
| h | h.1, h.2 | répondre à la réponse slash, notification coupée, en écrivant la mention du bot | lisible |
| g | g.1, g.2 | envoyer un sondage | `poll` absent |
| i | `NotAutomated` | — | group DM avec le bot : il faudrait un jeton OAuth2 (MP-UR022A non livrée) |
| k | k.0 à k.r8 | écrire, commande de message, transférer, mentionner rôle et `@everyone`, épingler, désactiver l'intent | témoins avec l'intent, puis message, transfert, mentions, réponse, réponse à la commande, liste et pins |
| l | l.1 | — | 403 `160014` |
| m | m.1 ; m.2 à m.4 | — | 400 `50021` pour le message système du pin ; de même pour l'arrivée de `$Join` |
| fin | k.z1, k.z2 | réactiver l'intent | — |

**Relances.** Le salon temporaire disparaît avec la run : un cas se relance avec ce qui le prépare.
`--steps a,j` ; `--steps b` ; `--steps a,c` ; `--steps a,d` ; `--steps e` (le don du rôle en fait partie,
`e.0`) ; `--steps f` ou `f,h` ; `--steps g` ; k à m, toujours `--steps k,l,m`. `0.flags` et `0.connect` sont
ajoutés seuls à une sélection de a à j.

**Avant de conclure.**

- h et f.5 : les consignes ne sont pas vérifiables par la complétion (jamais sur le contenu). Vérifier dans
  le JSONL que le texte du message de `h.1` contient `<@` suivi de l'ID du bot, et que celui de `f.5` ne le
  contient pas ; sinon h ou le témoin de f ne prouvent rien et se relancent (`--steps f,h`).
- `k.6` mentionne à la fois le rôle du bot et `@everyone` : un `k.r3` lisible ne dirait pas lequel des
  deux l'explique (e les sépare, avec l'intent activé).
- k à m : comparer `k.r8` à `k.r1` (« Propagation », ci-dessus).

**Écarts à la procédure** (au plan) : « le tiers » est l'opérateur, clic de j compris ; a et j partagent
une réponse du bot ; réponses et transferts du bot portent `allowed_mentions {"parse": []}` ; les témoins
REST sont en plus ; h coupe la notification ; k à m créent leurs propres messages, et leur e réunit rôle
et `@everyone` ; le transfert de d par le bot sans intent est l ; m transfère d'abord le message système
d'un pin de l'opérateur (type 6), l'arrivée d'un membre (type 7) étant facultative.

**Nettoyage et restes.** Commandes, rôle, message et salon temporaires sont supprimés ; transferts et pins
partent avec le salon ; rien n'est écrit dans `$Join`. Après un processus tué, `sweep` retrouve ce qui
porte `probe-ur128…`, et le portail est à vérifier. `@everyone` notifie les membres de `$G1`. Le texte
tapé par l'opérateur (celui que donnent les consignes) reste dans le JSONL, comme pour tout compte
connu : n'y rien taper de personnel.

### Fils (MP-THREAD-01)

`Ur204ThreadCreation`, `Ur205ThreadMembers` (qui porte aussi UR-221, étapes `221.*`),
`Ur206ThreadArchiving`, `Ur207ThreadDeletionAndForums`, `Ur208ThreadWebhooks` et
`Ur215ThreadRefusals` ; gestes REST communs dans `UrThreads` (`Channel`, `Message`, `FromMessage`,
`PublicThread`). L'attendu principal est celui d'ADR 0020 et des hypothèses T de
`rest-validation.md`, « Fils », que le fake le livre déjà ou non.

**Gardes, nettoyage, `sweep`.** Aucune exception n'est ajoutée et aucune garde n'est assouplie.

- `TargetPolicy` : l'ID d'un fil est autorisé comme tout ID capturé d'une réponse ou d'un geste
  (`AllowCaptured`). Un fil n'est jamais un salon temporaire de préparation
  (`TrustTemporaryChannel`) : aucune mention réelle ne peut y être écrite.
- `SideEffectRoutes` refuse `PUT` et `DELETE …/thread-members/{user_id}` dès que l'ID n'est pas
  `@me`, celui du bot ou un ID inconnu compris. Ces cas restent `NotAutomated`.
- Nettoyage : un fil ne porte aucun `Cleanup`. Il part avec son salon parent, toujours un salon de
  la run (temporaire, second salon ou forum, chacun avec son `Cleanup`).
- `sweep` ne liste pas les fils : `GET /guilds/{guild_id}/channels` ne les rend pas. Après un
  processus tué, il supprime le salon parent `probe-urNNN…`, et les fils avec lui.
- `ThirdPartyFilter` des frames : `THREAD_MEMBERS_UPDATE.removed_member_ids`, liste d'ID nus, est
  filtrée élément par élément comme `added_members` (`GatewayFrames`, `MemberLists`).

**À la main.**

| Point | Étapes `NotAutomated` | Raison |
| --- | --- | --- |
| UR-205 | 2.x, 3.x, 4.b | `thread-members` d'un autre ID que le bot |
| UR-205 | 5 | un compte doit quitter la guilde puis y être réinvité, pour observer l'absence d'un event |
| UR-205 | 7.a | le bot devrait se refuser `VIEW_CHANNEL`, et ne pourrait plus le reprendre ni supprimer le salon |
| UR-221 | 221.3 à 221.6 | `thread-members` d'un autre ID que le bot, ou le bot par son ID |
| UR-206 | 7 | une heure d'attente réelle |
| UR-215 | 4 | le sélecteur est un écran du client, qu'aucune route ne lit |

**Gestes** (tous de `$Operator`) : UR-205 en a quatre (ajouter le bot à un fil privé, l'en retirer,
lancer une commande dans un fil, épingler un message), UR-206 un (5.6 : créer un fil privé et y
ajouter le bot). Les gestes d'ajout et de retrait attendent le `THREAD_MEMBERS_UPDATE` qui nomme le
bot ; la frame ne nomme pas d'acteur. Le pin (221.8) attend son message système : `MESSAGE_CREATE`
de type 6, de `$Operator`, qui cite le message demandé. Le `THREAD_MEMBERS_UPDATE` de `$Operator`
n'est pas la complétion, puisque c'est ce que le point cherche ; il est jugé par la fenêtre du geste.

**Permission refusée.** Comme pour « Permissions : overwrites » : un overwrite d'un salon temporaire
vise le bot, jamais son rôle. UR-206 ne la rend jamais : le verrou archivé (3.a à 3.d) et le verrou
actif (3.e à 3.h) ont chacun leur salon, et le `Needs` de l'overwrite relu retient ce qui en dépend.
3.a, l'envoi, passe après 3.b à 3.d : accepté, il désarchiverait le fil.

**Ce qui retient quoi.** Une réponse 204 ou un refus ne donne rien à capturer. Ce qui en dépend
tient à une relecture dont la valeur n'est capturée que si elle montre l'état voulu
(`CaptureIfMatched`, puis `Needs`) :

- UR-205 1.b (`member_count` 0) retient 1.r seulement : 1, l'envoi, part toujours. Les docs disent ce
  compte « approximatif » : en retard, il laisse 1.r sans conclusion ;
- UR-206 3.er (le dernier message du fil est inchangé : l'envoi de 3.e n'a rien écrit) retient 3.f à
  3.h ; 5.0r retient 5.c, 5.a, 5.b, 5.d et 5.e ;
- UR-215 1.w1r retient 1.a. L'overwrite de 1.w1 ne refuse que `SEND_TTS_MESSAGES`, sans effet sur la
  run : la relecture a une valeur à montrer. Le bot doit avoir cette permission pour la refuser.

Ou à une `Precondition` placée en fin de scénario, qui ne retient que ce qu'elle prouve : UR-205
221.8w, UR-206 6.w, UR-207 5.c, UR-215 3.

**Verdict à lire avec les précédents.** UR-205 3.r (« still archived ») reste `match` si 3.b et 3.c
sont refusées : il ne dit que quitter ou rejoindre ne désarchive pas un fil que si elles ont rendu 204.

**Fenêtres.** Une préparation dont le dispatch tromperait la fenêtre suivante a la sienne : UR-204
1.0b, UR-205 6.b, UR-207 1.0b.

**Consignes.** Seules les ressources de `setup` ont un nom à l'écran (`RunState.Name`) : un fil ou un
salon créé par une étape est écrit en toutes lettres, `…` à la place du `<run>`
(`probe-ur205-private-…`), sa `Ref` restant dans la complétion (ou dans un `Needs`), qui retient le
geste si elle n'est pas capturée. `InstructionTests` refuse toute autre `Ref` dans une consigne du
catalogue. Le rappel « that was in another channel » de `HumanStepRunner` nomme le salon attendu
quand l'utilisateur le connaît (`RunState.KnownName` : nom d'une ressource de `setup` ou alias de la
configuration), et dit sinon « where the instruction says », sans étiquette ni ID.

**Au journal.** UR-208 3.r juge `owner_id` contre l'ID du webhook sur la réponse reçue, mais le
journal l'écrit `third-party#n` (un webhook n'est pas un compte connu) : l'analyse lit le verdict
(`match` : le webhook ; « another owner » : un autre), pas la valeur.

**Préparation.** Le détail est la note de coût de `plan`. UR-204 et UR-206 veulent un bot non
administrateur avec un seul rôle. UR-205 veut l'intent `GUILD_MEMBERS` et un `$Operator` avec
`MANAGE_THREADS` et `PIN_MESSAGES`. UR-206 (5), UR-207 (3 à 5) et UR-208 (3, 4) veulent une `$G1` Community (forum).

**Coûts.** Salons créés : UR-204 2, UR-205 1 (et une commande de guilde), UR-206 5, UR-207 3, UR-208
2, UR-215 1. Un `IDENTIFY` au plus par scénario, aucun pour UR-215.

**À défaire à la main** : rien.

### Fils, cas limites (MP-THREAD-02)

`Ur223ThreadArchivalEdgeCases`, `Ur225ForumEdgeCases`, `Ur226MissingFileComponent`,
`Ur228ThreadListSync` et `Ur231ArchivedThreadTokens`. Gestes REST communs ajoutés à `UrThreads`
(`ThreadArchived`, `Patch`, `NotAdministrator`, `DenyManageThreads`, `Webhook`) ; le masquage par
rôles d'UR-214 est passé dans `UrBotView` (`HidingGuards`, `GiveRole`, `TakeRole`, `Masked`,
`Clear`, `MemberUpdate`), sans changer les empreintes d'UR-206, UR-208 ni UR-214. Aucune exception
n'est ajoutée et aucune garde n'est assouplie.

**Sur demande.** Deux étapes trop lourdes pour un run ordinaire sont `OnRequest` :

| Étape | Commande | Coût |
| --- | --- | --- |
| UR-225 1 (désépinglage) | `run UR-225 --steps 1` | 8 requêtes et deux attentes (62 et 65 min) : environ 2 h 10 |
| UR-223 4 (plus de 50 fils archivés) | `run UR-223 --steps 4` | 107 requêtes, 51 fils créés : environ 1 min |

**À la main.** UR-223 2.x et 2.y ajoutent et retirent un autre membre (`thread-members` d'un ID qui
n'est pas `@me`, refusé par `SideEffectRoutes`).

**Ce que chaque point joue autrement que sa procédure** (aussi dans les `Deviation` du plan) :

- UR-223 5 : l'outil écrit les deux requêtes de `GetJoinedPrivateArchivedGuildThreadsAsync`
  (`GET /channels/{id}/threads/archived/private`, curseur = ID du dernier fil) ; 5.d est le témoin
  avec une date pour curseur.
- UR-225 6 : l'outil ne sait pas renvoyer une liste relue ; il réécrit le tag avec l'ID, le nom et
  l'emoji que 6.c a montrés, et un tag de plus.
- UR-228 1 et 3 : l'accès est pris puis rendu par des rôles temporaires, comme pour UR-214. 4 : le
  silence se juge tant que la vue est retirée (4.s), l'ajout se prouve une fois rendue (4).
- UR-228 5 : la levée anticipée est jouée avant l'échéance. Un bot en timeout ne peut rien
  supprimer : l'attente inconditionnelle de 6 min (5.7) couvre une levée qui n'a pas été faite.
  L'échéance se prouve par un message du bot (5.8). Ce qui est arrivé depuis le geste 5.5, pendant
  le timeout ou à l'échéance (`THREAD_LIST_SYNC`, `THREAD_CREATE`), est jugé par la lecture qui
  suit (5.8r), pour qu'un dispatch inattendu ne laisse pas « à défaire » un timeout fini.
- UR-228 1 : le bot est seul membre des fils du salon, `members` ne peut donc rien montrer d'autre ;
  c'est 5.4 qui juge qu'il n'y a pas l'adhésion de `$Operator` au fil de son geste (`Never`).
- UR-231 1 : `MANAGE_THREADS` est refusé au bot dans le salon avant le followup, pour que seul le
  jeton le fasse passer ; 2 est joué avant, sur un premier followup (1.f) envoyé avant
  l'archivage, le bot ne pouvant plus réarchiver ensuite. 3 : le bouton est sur un message du bot
  dans un autre fil, archivé et non verrouillé.

**Gestes et ce qui les prouve.**

| Point | Geste | Preuve |
| --- | --- | --- |
| UR-228 4.act | ajouter le bot à un fil dont il ne voit pas le parent (`Entrée`, ou `skip`) | 4 : le bot relu comme membre du fil |
| UR-228 5.1, 5.5 | timeout de 5 min au bot, puis fil privé sans lui (`Entrée`) | 5.1r, 5.6 : `communication_disabled_until` |
| UR-228 5.2 | lever le timeout | `GUILD_MEMBER_UPDATE` du bot (`AboutTheBot`) |
| UR-228 5.10 | écrire dans le fil (`Entrée`) | 5 : le message relu |
| UR-231 1.h, 5.h | lancer la commande dans un fil, puis dans un post avec ce post en option | `INTERACTION_CREATE` |
| UR-231 3 | noter ce que le client montre du bouton d'un fil archivé, tenter le clic (`Entrée`) | rien : 3.r juge l'absence d'`INTERACTION_CREATE`, à lire avec cette note, que le journal ne porte pas |

**Permissions du bot** (un seul rôle, sans `ADMINISTRATOR`) : `VIEW_CHANNEL`, `MANAGE_CHANNELS`,
`SEND_MESSAGES`, `SEND_MESSAGES_IN_THREADS`, `READ_MESSAGE_HISTORY`, `CREATE_PUBLIC_THREADS`,
`MANAGE_THREADS`, `MANAGE_ROLES` (sauf UR-226) ; plus `CREATE_PRIVATE_THREADS` (UR-223, UR-228),
`PIN_MESSAGES` (UR-223), `CREATE_GUILD_EXPRESSIONS` et `MANAGE_GUILD_EXPRESSIONS` (UR-225),
`MANAGE_WEBHOOKS` (UR-231), `ATTACH_FILES` (UR-226). UR-225 et UR-231 veulent une `$G1`
Community ; UR-228 un `$Operator` propriétaire ou administrateur.

**Coûts d'un run sans `--steps`.**

| Point | Requêtes, durée de `plan` | Créations | Gestes, `IDENTIFY` |
| --- | --- | --- | --- |
| UR-223 | 39, environ 20 s | 3 salons, 6 fils | 0, 0 |
| UR-225 | 32, environ 16 s | 5 forums, 2 emojis | 0, 0 |
| UR-226 | 5, environ 3 s | 1 salon | 0, 0 |
| UR-228 | 47, environ 7 min | 3 rôles, 5 salons | 5, 1 |
| UR-231 | 35, environ 25 s | 3 salons, 1 commande, 1 webhook | 3, 1 |

**À défaire à la main** : UR-228 seul, « remove the timeout of the bot in $G1; if the run stopped
during the timeout, then run sweep », listé dès 5.1 et rayé par la levée lue en 5.2, puis redemandé
par 5.5. Après 5.5, seul un message du bot accepté prouve l'échéance (5.8, comme UR-194 3.e) : la
lecture de son membre répond 200 pendant un timeout aussi. Refusé (durée choisie plus longue que
5 min), la ligne reste et 5.8r à 5 ne partent pas : aucune fenêtre n'affirme rien d'une échéance.

### Sondages (MP-POLL-01)

`Ur104PollBounds` (11 requêtes, environ 6 s, ni geste ni `IDENTIFY`) et `Ur233Polls` (97 requêtes,
environ 67 s, 14 gestes, 1 `IDENTIFY`). Chaque sondage vit dans un salon de la run, ou dans un DM où
il est supprimé à la fin.

UR-104 sépare le texte **absent** (`BASE_TYPE_REQUIRED` : 3.a pour la question, 5 pour une réponse) du
texte **vide** `""` (`BASE_TYPE_BAD_LENGTH` : 3 et 4) ; 6 (`{"emoji":{}}` seul) attend le refus d'un
texte absent.

- **L'outil ne finit jamais un sondage** : `POST …/polls/{message}/expire` est une route à effet de
  bord (« Routes à effet de bord »). UR-233 2, le `expire` de 3 et 10.e sont `NotAutomated`. La fin
  explicite se lit sur un sondage que `$Operator` crée (2.h) et clôt (2.e) ; la fin naturelle par 3
  et 4, `OnRequest` : `run UR-233 --steps 0.connect,3,4` (20 requêtes, environ 62 min d'attente,
  1 geste).
- **Numéro de réponse** : `TargetPolicy` lit comme un ID tout segment de chemin fait de chiffres,
  sauf la sentinelle `1` (`scenario.Unknown`). Seul `answers/1` est lu ; `answers/5` et `/11` (7.b)
  sont à la main.
- **Step 11** (routes d'interaction) : les deux éphémères (11.a, 11.b) reprennent les gestes de 5 et
  de 1.o0, et le refus du callback 7 (1.o) laisse le clic sans réponse, ce qui sert à 11.b. Deux
  lancements de plus (`Followups`) : `11.run`, différé en public, porte le premier followup éphémère
  (11.f), la conversion en components V2 (11.e) puis le `PATCH` par la route de salon (11.g1) suivi du
  followup `poll` seul (11.g) ; 11.e et 11.g1 ne partent qu'après une lecture (11.e0, 11.g0) qui
  montre la réponse encore en attente (`flags` 128), ce qu'un 11.f ou 11.e accepté ferait cesser.
  `11.run2`, répondu par un texte, porte le `PATCH …/@original` d'un `poll` sur une réponse affichée
  (11.d).
- **Résultat d'un webhook** (4, P15) : jugé par la lecture REST, les frames d'un auteur webhook
  étant écartées comme celles d'un tiers.
- **Geste passé** : chaque vote capture `message_id` (`Vote`), que les lectures suivantes citent par
  `Needs` ; 2.p relit le message de `$Operator` et ne retient la référence que s'il porte
  `poll.question` ; 8.h3, 9.a et 9.b sont confirmés (`Confirm`). Le retrait (9, 9.r) et le vote (9.c)
  dans le fil archivé se jugent dans des fenêtres distinctes, et 9.b vote dans un **second** sondage
  du fil (9.q) où `$Operator` n'a jamais voté : après un retrait refusé, le silence du premier ne
  dirait rien du vote. Les votes attendus filtrent `answer_id` ; les silences jugent tout vote.
- **Emoji d'une réponse** (12, `AnswerEmoji`) : `AnimatedEmoji` crée l'emoji animé dans `$G1`
  (`EmojiImages.AnimatedGif`, supprimé à la fin), sans `$G5`. La réponse l'envoie par son seul `id` ;
  12 et 12.r attendent le fake (`name` `null`, `animated` `false`) avec l'alternative « Discord
  completes name and animated ». 12.u (`id` inexistant, la sentinelle) et 12.w (`name` faux) nomment
  les refus `520004`, `10014` et `50035`. `name` est capturé à la création : le journal l'écrit donc
  `{emojiName120}` quand Discord le complète.
- **Message de résultat de cet emoji** : aucun geste de plus. À côté du sondage naturel simple (3.a,
  sans vote, lu par 3 et 3.t), un second sondage (3.b), dans son propre salon (3.b0), porte sur sa
  réponse `a` un second emoji (3.e) ; `$Operator` la vote (3.v) et 3.f lit les noms des champs de
  l'embed dans l'ordre de la table de `message.mdx` : `fields[5]` `victor_answer_emoji_id` puis rien
  pour le fake ; `victor_answer_emoji_name` (avec le vrai nom) et `_animated` en alternative nommée ;
  sinon « another order or shape », que le relevé tranche.
- **Attente** : le titre de 3.w, affiché avant l'attente, annonce les 62 minutes.
- **Sans *Create Expressions*** (403 à 12.0 ou 3.e) : 12, 12.r et 12.w ne partent pas, ni 3.b0, 3.b,
  3.v et 3.f ; 12.u, 3, 3.t et 4 partent.
- **Hypothèses sans étape** (ADR 0021, `rest-validation.md`, « Sondages ») : P10 (`expire` sans
  permission ni refus dans un fil archivé ou verrouillé), P16 (message de résultat dans un fil), P18
  (votant parti, message supprimé) et la seconde moitié de P15 (résultat du sondage d'une
  interaction). P8, P9 et P11 demandent `expire` : à la main (2, 3).

Le bot a un seul rôle, sans `ADMINISTRATOR`, avec `VIEW_CHANNEL`, `MANAGE_CHANNELS`,
`MANAGE_ROLES`, `MANAGE_WEBHOOKS`, `SEND_MESSAGES`, `SEND_POLLS`, `EMBED_LINKS`, `ATTACH_FILES`,
`READ_MESSAGE_HISTORY`, `CREATE_PUBLIC_THREADS`, `SEND_MESSAGES_IN_THREADS` et
`CREATE_GUILD_EXPRESSIONS` ; un emplacement d'emoji animé est libre dans `$G1` ; l'intent
`MESSAGE_CONTENT` est activé au portail (le sondage de `$Operator` relu en REST) et `$Operator`
accepte un DM du bot.

### DM refusés, invitations, emoji d'une autre guilde (MP-UR230)

`Ur230DirectMessagesInvitesEmojis` : 94 requêtes, environ 58 s, 8 gestes, 1 `IDENTIFY`
(`GUILDS`, `GUILD_INVITES`, `GUILD_MEMBERS`). La run crée deux salons et deux rôles sans permission
(`probe-ur230-kept-…`, `probe-ur230-gone-…`), tous supprimés à la fin.

| Gestes | Compte | Preuve |
| --- | --- | --- |
| 1.close, 2.h : fermer puis rouvrir les DM de `$G1` | `$Second` | `Entrée`, confirmée pour 1.close (`Confirm`) ; 1.e montre la fermeture, 2.i la réouverture (200) |
| 1.j, 1.t : lancer la commande globale dans le DM, avant et après le départ | `$Second` | `INTERACTION_CREATE` ; 1.t passe par `skip` si le client ne la propose plus |
| 1.leave, 2.a, 2.f : partir, entrer par l'invitation à usage unique, repartir et revenir par l'illimitée | `$Second` | `GUILD_MEMBER_REMOVE`, `GUILD_MEMBER_ADD` |
| 3.k : lancer la commande dans le salon | `$Operator` | `INTERACTION_CREATE` |

- Le « compte sans guilde commune » est `$Second` une fois parti : `$G1` doit être sa seule guilde
  commune avec le bot. L'ouverture du DM se juge sur un DM ouvert avant la fermeture.
- Le code d'une invitation est un secret : aucune consigne ne le porte, `$Operator` le copie dans
  les réglages du serveur.
- Rôles d'invitation (M4-REST-03F, 03G), sans geste de plus : l'invitation illimitée de 2.e donne les
  deux rôles, 2.ed en supprime un avant l'arrivée de 2.f. La fenêtre de 2.f (5 s de silence, 20 s au
  plus) attend un seul rôle dès `GUILD_MEMBER_ADD` et aucun `GUILD_MEMBER_UPDATE` ; 2.fm relit le
  membre. `role_ids` d'`INVITE_CREATE` se juge sans rôle (2.0 : absent, alternative `[]`) puis avec
  (2.e).
- 2.ga lit l'invitation sans authentification (`ProbeAuth.None`), donc sans `MANAGE_GUILD`. La liste
  de la guilde lue par le bot sans cette permission est `NotAutomated` (2.gb) : elle tient à son rôle
  géré, qu'aucune requête ne lui retire.
- Deux invitations identiques sauf leurs rôles (2.gc, 2.gd) sont créées sur un second salon, sans
  `unique` : 2.ge y attend deux entrées, quel que soit le sort des gestes. Leurs codes se comparent
  aussi par alias au journal.
- Des deux cas du point pour le rôle géré du bot, seul le premier est joué : 2.gf attend 403
  `50013`, le rôle géré d'un bot qui n'en a qu'un (0.o) étant son plus haut (comme UR-216 2.b).
  « Écarté sans erreur » suppose un bot qui a un rôle plus haut.
- 2.ed non `match` ⇒ écarter ce que 2.f, 2.fm et 2.ga disent des rôles. Pas de `Precondition` : elle
  retiendrait aussi 2.h. De même, `--steps 2.f` sans 2.ed laisse les deux rôles : prendre 2 en entier.
- `$Second` perd ses rôles en partant. 0.m les relève avec le pseudo (précondition de 1.leave et 2.f,
  donc ajoutée par `--steps`), 0.n et 0.r1 à 0.r3 inscrivent le rétablissement du pseudo et de trois
  rôles (un rôle géré ressort en geste manuel). « À défaire à la main » liste le retour dans `$G1`
  (rayé par 2.a ou 2.f), la réouverture des DM (rayée par 2.i) et la vérification des rôles et du
  pseudo contre 0.m, posée par 1.leave et 2.f et **jamais rayée** : revenir ne les rend pas.
- Ce que le bot écrit dans le DM de `$Second` est supprimé à la fin (1.b, 1.e, 1.o, 1.l, 2.i, et les
  réponses d'interaction, relues par 1.kr et 1.ur pour en avoir l'ID).
- 1.close passé retient 1.d à 1.m (`Confirm`). Confirmé sans avoir fermé les DM, 1.e n'est pas
  refusé : écarter 1.d à 1.m et vérifier les DM de `$Second` à la main, le 200 de 2.i rayant alors leur
  entrée sans rien prouver.
- Section 3 : le bot n'a qu'un rôle et n'est pas administrateur (0.o, 3.0b,
  `UrPermissions.OwnRole` et `UrThreads.NotAdministrator`), sinon il garderait
  `USE_EXTERNAL_EMOJIS` malgré l'overwrite ; 3.d et ce qui en dépend ne partent pas.
- L'emoji d'une autre guilde est le premier de `Guilds:G5` (facultative), écrit
  `<:probe_ext:{id}>` ; témoins : le même avant le refus de `USE_EXTERNAL_EMOJIS` au bot par
  overwrite de membre, un emoji d'application et `<:ghost:1>`. Pas de bouton par le webhook : un
  composant interactif demande un webhook d'une application.
- Permission changée entre la commande et la réponse, sans geste de plus : après 3.s, 3.u retire le
  refus, 3.v montre par un message que l'emoji est de nouveau gardé, puis 3.x (followup) et 3.y
  (`@original`) réécrivent avec le jeton de 3.k. Réduit : `app_permissions` de la commande décide ;
  gardé (alternative) : la permission du moment. L'autre sens demande une autre commande. Le callback 7
  (3.z) demande un clic ; le group DM, l'installation utilisateur et l'application sans bot (3.z2)
  demandent chacun leur commande et des prérequis que la run n'a pas : `NotAutomated`.

### Effets qui restent après un run (MP-02A)

Ce que l'outil ne remet pas, et que la confirmation typée annonce (`Cost.Destructive`) :

| Scénario | Effet laissé | Où lire de quoi le remettre à la main |
| --- | --- | --- |
| UR-001 | aucun : `run` refuse de démarrer quand le bot est dans `$G2` (sinon 1.b la renommerait « x », 5 l'en ferait partir, 10.1 créerait un rôle, retiré à la fin, s'il y entrait en cours de run ; 11 n'est alors pas envoyée) | — |
| UR-003 | aucun : 3 n'est envoyée qu'à un bot sans avatar, et son nettoyage le retire ; si Discord refuse ce retrait (débit des changements d'avatar), le WebP de 1×1 reste | portail des développeurs |
| UR-009 | si Discord renumérote les voisins (alternative de 3.a), les positions des salons que `$G1` avait déjà | observation de 2 (listing) |
| UR-010 | si Discord acceptait 4 en créant un post (un fil) dans `$Media`, le post : le `DELETE` du message sur `$Media` rendrait 404, lu « already gone » | observation « channel of the message » de 4 ; post « probe message <run> » (le salon qu'elle nomme peut être `$Media` : l'outil ne le supprime pas) |
| UR-019 | les rôles de `$Second` au-delà du cinquième (2.a, 3.b et 13 remplacent la liste) ; un timeout de 15.a si la run est tuée (le nettoyage le lève) ; le ban de `$OtherBot` si la run est tuée après 14.b (`sweep` ne le retrouve pas) | observations « roles before the run » et « nickname before the run » de 0.a, « nickname of the bot before the run » de 0.d |

UR-019 rend ses rôles à `$Second` : `Capture` ne lit qu'une chaîne, donc cinq étapes 0.r1 à 0.r5
lisent `roles[0]` à `roles[4]`, chacune avec un `Cleanup` `PUT …/roles/{originalRole…}`, inscrit
avant toute écriture (un rôle gardé par la run est redonné sans effet ; un rôle géré qu'un `PUT`
refuse ressort en geste manuel). Le rôle temporaire de 0.c (`probe-ur019-<run>`, sans permission)
est supprimé à la fin, `sweep` le retrouve. 5.b n'inscrit l'expulsion de `$OtherBot` que si la
réponse porte le membre ajouté (`CaptureIfCreated("user.id")`) : un 204 sans corps (déjà membre)
n'inscrit rien.

### Effets qui restent après un run (MP-02B)

| Scénario | Effet laissé | Où lire de quoi le remettre à la main |
| --- | --- | --- |
| UR-024 | les rôles du run sont supprimés, les positions lues en 0.b rendues ; 3.a, sur demande seulement, consomme jusqu'à 250 créations de rôles (environ 48 h de quota) | `sweep` retire les rôles `probe-…` d'un run interrompu, pas les positions renumérotées par 1.b |
| UR-027 | **`$Second` n'est plus membre de `$G1`** (1.a ; le ban est levé, pas l'adhésion ni ses rôles), et **les messages qu'il a écrits dans la dernière heure, dans tous les salons de `$G1`, sont purgés** : le réinviter à la main ; `--steps 0,2,3,4,5,7,8,9` l'évite. Les bans d'`$OtherBot` sont levés | observation « roles before the run » de 0.c |
| UR-028 | aucun : le surnom posé est retiré, le rôle créé supprimé, le timeout de cinq minutes levé, et 0.a arrête le run si `$Second` avait un surnom ou un timeout | observations « … before the run » de 0.a |
| UR-030 | aucun si le timeout est refusé (celui de `$Second`, 3.b, est levé). S'il est accepté, le bot peut ne pas pouvoir le lever : il prend fin seul en cinq minutes (le salon temporaire part alors avec `sweep`), et 3.b est refusé | — |
| UR-048 | les commandes du run sont supprimées (7.c remplace la liste de `$G1`, que 0.a veut vide) ; 24 créations du quota de 200 par jour et par guilde, jusqu'à 32 si Discord accepte ce qu'il devrait refuser | `sweep` retire les commandes `probe-urNNN…` d'un run interrompu, que 0.a refuserait |
| UR-051 | les commandes du run sont supprimées ; 4 créations du quota quotidien, jusqu'à 9 si Discord accepte ce qu'il devrait refuser | idem |
| UR-025 | **le bot quitte `$G3`** (5.a), une guilde gardée pour cela : le réinviter à la main avant de relancer UR-025 ; `--steps 0,1,2,3,4,6,7` l'évite. Les autres scénarios ne l'utilisent pas | — (l'outil ne peut pas réinviter un bot) |

**Une date relative au run.** Un plan est statique : il ne peut pas écrire « maintenant + 5
minutes ». UR-030 (et l'étape 4 d'UR-028) crée une invitation (`max_age` 300) sur un salon temporaire, capture son
`expires_at` et l'envoie comme `communication_disabled_until` ; le code est capturé comme secret et
l'invitation est supprimée au nettoyage.

UR-025 déclare ses étapes 5 après 6 et 7 : le départ d'une guilde ne se défait pas.

**UR-030, validité du résultat.** Un 403 `50013` en 1 ne prouve le point que si le bot a
`MODERATE_MEMBERS` et **pas** `ADMINISTRATOR` (Discord refuse le timeout d'un administrateur,
`guild.mdx`). L'attendu ne lit pas un champ de bits : l'analyse le vérifie sur les rôles du bot (0.a)
et les permissions des rôles de `$G1`, `@everyone` compris (0.c), **dans le journal JSONL** : le
résumé écrit `<id>` à la place des ID de rôles, il ne relie donc pas les deux. La commande ne sort que
des booléens, une ligne pour `@everyone` et une par rôle du bot (`ADMINISTRATOR` = bit 3,
`MODERATE_MEMBERS` = bit 40 ; un bit vaut s'il est mis sur l'une des lignes) :
`jq -sc '([.[] | select(.kind=="rest" and .step=="0.a" and .status==200) | .response_body.roles[]]) as $mine | .[] | select(.kind=="rest" and .step=="0.c" and .status==200) | .response_body[] | select(.name=="@everyone" or (.id | IN($mine[]))) | (.permissions | tonumber) as $p | {everyone: (.name=="@everyone"), administrator: (($p / 8 | floor) % 2 == 1), moderate_members: (($p / 1099511627776 | floor) % 2 == 1)}' <journal.jsonl>`.
3.b est le témoin (le bot met `$Second` en timeout) ; il vient après 1 et 2 pour qu'une garde en 3.a
ne les bloque pas.

**UR-028, résumé.** 0.b capture le nom d'utilisateur et le nom d'affichage de `$Second` :
`SummaryWriter` remplace ensuite chaque occurrence de ces textes par `{username}` et `{globalName}`,
ce qui peut brouiller le résumé quand un nom est court ou courant. Le journal JSONL garde les valeurs.

UR-024 1.b porte sa propre fenêtre : un déplacement d'`@everyone` accepté dispatcherait un
`GUILD_ROLE_UPDATE` qui, sans elle, tomberait dans le `Never` de la fenêtre de 2.a.

UR-024 : 3.a et 3.b (la limite de 250 rôles) sont `OnRequest`, hors d'un run sans `--steps` : Discord
accorde environ 250 créations de rôles par 48 h et par guilde, refus compris. Un 429 de plus de cinq
minutes n'est pas attendu par le transport (`RestFailure.RateLimited`) : il arrête la série et rend 3.a
`inconclusive`. 0.b contrôle que le rôle du bot est à la position 3 ou au-dessus ; sinon 1.b, 4.b, 4.c,
7.b et 7.c ne sont pas envoyées (`Needs`). `--steps 0,2,4` n'envoie ni 1.b ni 7.b, donc aucun
rétablissement de positions.

### Effets qui restent après un run (MP-UR077)

Chaque emoji, rôle et sticker créés par UR-077, UR-078, UR-079, UR-080 et UR-081 sont supprimés à la
fin, y compris ceux qu'un refus attendu aurait laissé créer (`CaptureIfCreated`) ; aucun emoji ni
sticker antérieur n'est modifié ni supprimé. Après une run tuée, `sweep` les retrouve. Restent : les
créations comptées dans le quota propre aux routes d'emojis et de stickers (UR-080 : douze demandes de
création au plus ; refus attendus : 4.d, 4.h, 4.i et la dernière de 5), et le sticker déposé à la
main pour UR-081 7.a si 7.d est passé (`sweep` le retrouve s'il a gardé son nom `probe-ur081`) ; il
reste alors listé « à défaire à la main » tant que `7.e` n'a pas lu son absence (7.a passé : `7.e` n'a pas d'ID
et la ligne reste).

**Lecture d'UR-081 2, 3 et 7.a** : seul l'élément `[0]` de `emojis` ou `stickers` est contrôlé, et
`$G1` peut en porter d'autres. Chercher celui de la run (`probe_ur081_…`, `probe-ur081`) dans les
observations « emojis » (2, 3) et « stickers of the event » (7.a), ou dans la frame du journal quand
une alternative a répondu (elle n'observe rien en 2 et 3). La capture de 7.a lit aussi `[0]` : 7.b
peut lire un autre sticker ; 6.a, 6.b, 6.c et 7.c jugent de même le premier élément.

**Gestes à passer** : UR-077 4.a est demandé même si 0.a n'a pas créé l'emoji, et UR-081 7.d même
sans sticker déposé à 7.a (un geste ne dépend d'aucune capture) ; la consigne dit de taper `skip`.

Le bot a besoin dans `$G1` de `CREATE_GUILD_EXPRESSIONS` et `MANAGE_GUILD_EXPRESSIONS`, et de
`MANAGE_ROLES` pour UR-081 ; UR-081 demande un emplacement de sticker libre et UR-080 au moins quatre
(sans quoi 4.a à 4.d sont `inconclusive`).

### Attendus des emojis et stickers

Le fake a les routes d'emojis et de stickers (M4-REST-04) et leurs events (M3-03E). Les attendus
viennent de la spec, des docs, de l'hypothèse du point ou de l'observé du 2026-12-27 (UR-078, UR-079,
UR-080 1 à 3). Les routes n'existant pas avant cet observé, elles n'ont pas d'alternative
`FormerFake` ; seuls les events en ont (M3-03E).

- **UR-078 et UR-080** : le fake répond l'attendu principal de chaque étape. Les hypothèses non
  observées (UR-078 4, 5.b, 6.b, 7.b ; UR-080 4 à 7) sont donc aussi les siennes : un `match` les
  confirme, un écart change le fake.
- **UR-079** : de même, sauf 3.b : le fake n'a qu'une application et répond 404 `10002` à une autre
  (alternative « unknown application »), là où l'attendu est 403 `20012`. 4.a2 (`user` absent d'un
  renommage accepté) est extrapolé de la création.
- **UR-077** : le fake répond l'attendu principal. Pour un emoji supprimé, `name` vaut `null` dans
  `MESSAGE_REACTION_ADD` et `_REMOVE` (4.c, 4.e ; « the name is kept (the fake before M3-03E) ») et
  reste dans `_REMOVE_EMOJI` (4.f ; alternative « name null »).
- **UR-081** : le fake répond l'attendu principal, events compris (2, 3, 8 ; « no event (the fake
  before M3-03E) »). 4 attend qu'un rôle supprimé ne publie pas de `GUILD_EMOJIS_UPDATE`.

### Attendus d'ordre qui ne sont pas encore le fake

Libellés communs (`Scenarios/ScenarioLabels.cs`) :

| Aide | Libellé | Sens |
| --- | --- | --- |
| `FormerFake(label, task)` | `… (the fake before PAR-…)` | ancienne réponse du fake, qu'une observation ou une ADR a fait changer |
| `FormerHypothesis(label, date)` | `… (the hypothesis before the run of AAAA-MM-JJ)` | ce que le point supposait d'une route que le fake ne faisait pas encore, avant l'observation |
| `CurrentFakeUntil(label, task)` | `… (current fake, before PAR-…)` | réponse actuelle du fake, l'attendu principal étant une observation qu'il ne suit pas encore |

Le fake juge la forme des ID du chemin et de la query avant tout (400 `50035` seul) ; sous
`/channels/{channel_id}` (PAR-ERR-03C), le salon passe ensuite avant le corps ; `/guilds/{guild_id}`
juge l'accès avant le corps, ses sous-ressources le corps d'abord (PAR-ERR-03D), sauf `GET` et `PATCH
…/members/{user_id}`, où un utilisateur inexistant (`10013`) passe avant la guilde et le corps
(PAR-REST-07B, UR-019 9). UR-001, UR-011 et UR-014 attendent cet ordre, l'ancien étant nommé
`FormerFake`. Restent en avance sur le fake :

| Étape | Attendu principal | Alternative (le fake aujourd'hui) | Tâche |
| --- | --- | --- | --- |
| UR-009 6.a | 500 code 0 (observé) | 400 `50035` `BASE_TYPE_REQUIRED` | aucune : divergence volontaire |

Lecture à l'analyse : un `match` sur l'attendu principal confirme l'observation, et le fake **doit
changer** (sauf divergence volontaire) ; un résultat égal à la réponse actuelle du fake contredit une
observation datée. Une étape dont la correction est encore à livrer nomme sa tâche par
`CurrentFakeUntil` (aucune à ce jour) ; à la livraison, passer son libellé à `FormerFake`.

## Hypothèses et observations

| Point | Sujet | Où dans l'outil | Statut |
| --- | --- | --- | --- |
| UR-060 | la Gateway accepte `compress=uncompressed` | `expectation` `gateway.compression`, repli zlib | observé : accepté (réponse d'UR-002) ; « Réponse » d'UR-060 à renseigner |
| UR-068 | choix de la capture Gateway (amendement 15C) | sections « Capture Gateway » | décision validée |
| UR-069 | payload écarté jamais comparé ni capturé | « Payloads de tiers », `IsSkippable` | corrigé |

## Écarts avec l'ADR 0015

Aucun ne change une décision.

**Complément (MP-01P), renforcement de l'amendement 15E.** 15E écarte par défaut les payloads de
tiers hors liste blanche et en privé ; le code écarte en plus, dans les guildes de la liste
blanche, la présence, l'état vocal et l'objet membre de tout compte autre que le bot et les
`Users:*`, avant le journal et tout lecteur (« Payloads de tiers »). Rien de ce que 15E écarte
n'est gardé ; l'ADR est inchangée.

Le reste est ce que l'ADR décide et que le code n'a pas encore.

| ADR 0015 | Code | Tâche |
| --- | --- | --- |
| § 4 et amendement 15C, § 1 : étape `NetCord` comme un « délégué » qui reçoit un `RestClient` | l'étape est une **donnée** (`NetCordCall`), pour que `plan` l'affiche et que seule la fabrique construise le client ; le `RestClient` reste distinct et aux mêmes gardes. Une seule méthode : `SendInteractionResponseAsync` | une autre méthode de NetCord : une variante de `NetCordCall` avec le premier scénario qui en a besoin |
| § 4 : faits d'un geste | `.In(channel)` en plus (un geste fait dans un autre salon est ignoré) | — |
| § 4 : inviter le bot, l'outil affiche l'URL OAuth2 | pas d'URL affichée ; UR-002 1 et 2 restent `NotAutomated` | MP-04B |
| § 4 : `TempCategory` | absent | avec le premier scénario qui en a besoin |
| § 8 : rejeu contre le fake | aucun ; l'outil ne référence pas `Enx.NetCord.Testing` | MP-06 |
| restes `probe-…` retirés par `sweep` | il couvre aussi les emojis (guilde, application) et les stickers ; les emojis s'appellent `probe_…`, leur nom n'ayant pas de tiret | — |

## Exceptions nommées et garde des mentions

Livré d'après les amendements
[15F](../adr/0015-real-discord-probe-tool.md#amendement-15f--exceptions-nommées-aux-gardes-des-comptes-et-des-mentions)
et [15G](../adr/0015-real-discord-probe-tool.md#amendement-15g--réponse-du-bot-à-son-propre-message)
de l'ADR 0015 (MP-01J, MP-01I, MP-UR163, MP-01V). Restent à faire le group DM désigné par la
configuration (en fin de section) et l'amendement 15I (« Fin d'un sondage de la run », MP-POLL-03).

**Ce qui est relu ligne à ligne** (la liste fait foi dans `.opencode/agents/reviewer.md`, point 12,
et toute différence ici est une erreur de ce fichier) :

- fichiers : la fabrique des transports (`Live/LiveSession.cs`), le masquage (`Journal/`) ; dans
  `Rest/`, `ProbeHttpHandler.cs` (point de sortie, hôte figé, appels à `TargetPolicy`),
  `GuardExceptions.cs` (liste fermée), `TargetPolicy.cs` (état et contrôles), `MessageGuard.cs` (table
  des mentions, sans état), `MessageGuard.SelfReply.cs` (lignes 3.a à 3.e, sans état),
  `ReplyReferences.cs` (réponses lues dans ce que Discord rend, sans état), `SideEffectRoutes.cs`
  (routes à effet de bord, sans état), `GuardPayload.cs` (lecture d'un corps) et `MessageRoutes.cs`
  (classeur de routes) ; ailleurs,
  `GatewayHostPolicy` (`GatewayRuntime.cs`) et `RefusingRestRequestHandler` (`NetCordGuards.cs`) ;
- tout appel ajouté, retiré ou déplacé à `GuardExceptions.Allows` (`ScenarioBuilder.CheckGuards`),
  `KnowBot`, `BeginScenario`, `AllowCreated`, `AllowCaptured`, `TrustTemporaryChannel`,
  `GatewayHostPolicy.Check`, `GatewayHostPolicy.AllowResumeUrl` ou au constructeur de
  `SendExemption` ;
- tests : le test d'architecture de l'outil, `GuardExceptionTests`, les contrôles d'hôte et de cible
  de `ProbeHttpHandlerTests`, les contrôles d'hôte de `GatewayCaptureTests` et de `RawGatewayTests`,
  `NetCordGuardsTests`.

**Liste fermée.** `GuardExceptions.Table` : des `GuardExceptionEntry(Scenario, Step, Kind)`, avec
`GuardExceptionKind` `RealMentions`, `SelfDirectMessage` ou `SelfReply`. Elle contient
`("UR-003", "2.b", SelfDirectMessage)`, `("UR-163", "1" | "2" | "3.a" | "3.b", RealMentions)` et
`("UR-153", "1.b" | "1.c", SelfReply)`, `("UR-161", "1" | "6.a" | "7.a", SelfReply)`. Aucune autre
entrée sans amendement.

**Déclaration dans une étape** (`StepBuilder`, sur une étape `Rest`) :

| Méthode | Effet dans le plan |
| --- | --- |
| `RealMentions(params Ref[] accounts)` | `accounts` ne contient que `User("Operator")` et `User("Second")`, sinon erreur de plan ; ligne `exception: real-mentions ($Operator, $Second)` dans `plan` |
| `SelfDirectMessage()` | le `recipient_id` du corps est `scenario.Bot`, sinon erreur de plan ; ligne `exception: self-dm` |
| `SelfReply()` | la réponse peut notifier l'auteur cité, le bot lui-même (« Réponse à soi-même ») ; ligne `exception: self-reply` ; aucun coût, personne n'est notifié |

- `ScenarioBuilder.Build` lève `ScenarioException` (`CheckGuards`) si le couple (scénario, étape)
  n'est pas dans la table pour cette nature (`GuardExceptions.Allows`). La ligne `exception:`
  (`PlanRenderer`) entre dans `plan_hash`.
- Une étape à exception est une requête unique au corps JSON : avec `Times`, `ForEach`, `NetCord`,
  `RawBody`, `RawBytes`, `Form` ou un fichier joint, ou avec deux exceptions, c'est une erreur de
  plan. `RealMentions` ne se déclare que sur `POST /channels/{c}/messages` et
  `PATCH /channels/{c}/messages/{m}`, `SelfDirectMessage` que sur `POST /users/@me/channels`,
  `SelfReply` que sur `POST /channels/{c}/messages`.
- **Mention dans une chaîne** (`Ref.Mention`, type `UserMention`, surcharge
  `ProbeJson.AppendFormatted`) : `$$"""{"content": "{{a.Mention}}"}"""` part en `<@id>` et
  s'affiche `<@$Operator>` dans `plan`. Elle n'est acceptée que dans le corps d'une requête dont
  l'exception nomme ce compte : ailleurs (autre route, nettoyage, préparation, autre compte),
  erreur de plan, même avec `allowed_mentions` inerte. Un ID écrit en dur dans une mention
  (`<@…>`, `<@&…>`, `<#…>`, 15 chiffres ou plus) est aussi une erreur de plan.
- **Contrôle dès le plan** (`CheckMentions` de `ScenarioBuilder`) : chaque corps de message
  (préparation, étapes, séries, nettoyages, `RawBody` compris) est rendu avec des ID fictifs,
  complété des défauts, puis jugé par `MessageGuard.Refusal` sans les faits d'une run (lignes 3.a,
  3.d, 6, 8 et 11 sautées). Un refus certain est une erreur de plan, visible dès `plan`. Les octets
  de `RawBytes` sont lus, chaque octet invalide remplacé ; ce que Discord en lirait n'étant pas sûr,
  `StepBuilder.RawBytes` les restreint à la déclaration (« Corps en octets »). Les champs de `Form`
  ne sont pas lus : aucune route de message n'en prend.
- `CostAnalyzer` déduit le coût « real mentions: N messages, $Operator, $Second » (`N` compte les
  créations), affiché avant la confirmation ; il n'impose pas la confirmation typée.
- `KeepAllowedMentions` garde son sens (ne pas ajouter le défaut) et n'est pas une échappatoire :
  la garde juge le corps tel qu'il part. Les étapes 1 et 2 d'UR-163 le déclarent : avec le défaut,
  elles ne mentionneraient personne.

**Garde à l'envoi.** `RequestFactory.Build` résout l'exception de l'étape en `SendExemption` (ID des
comptes) sur `ProbeRestRequest.Exemption` ; `ProbeHttpHandler` lit le corps **tel qu'il part**
(`GuardPayload.ReadAsync`), appelle `TargetPolicy.Check`, puis `TargetPolicy.Record` sur une 2xx.
Seul point de sortie, donc valable aussi pour une étape `NetCord`. Un refus est un
`ProbeGuardException` : la requête ne part pas, l'étape est `inconclusive`. Une exception posée sur
une route qu'elle ne concerne pas est elle-même un refus.

`TargetPolicy.Check` reçoit le **chemin réel**, pas le template : tout ce qui suit se décide sur
les segments du chemin, décodés du codage pour cent (`MessageRoutes.Segments`). Un segment décodé
qui contient `/` ou `\` (`%2F`, `%5C`) est refusé : Discord pourrait y lire deux segments là où la
garde n'en lit qu'un.
`MessageRoutes.Classify` sert à la garde, sur le chemin, et à `RequestDefaults`, sur le template,
où un trou vaut un segment d'ID.

**Lecture d'un corps** (`GuardPayload`), commune aux quatre contrôles ci-dessous :

- `JsonDocument`, jamais `JsonNode` : avec une clé dupliquée, `JsonNode` peut réussir l'analyse puis
  lever à la lecture.
- **Toutes les occurrences** d'une clé sont lues, et la plus stricte décide : une seule occurrence
  qui ferait refuser fait refuser (`allowed_mentions` n'est inerte que si chacune l'est, `flags`
  n'a le bit 4096 que si chacune l'a, chaque `user_ids` et chaque `recipient_id` sont jugés).
- Noms et chaînes sont **décodés** avant d'être comparés ou cherchés : `\u0040everyone` est
  `@everyone`.
- *Corps illisible* : pas du JSON ; racine, ou objet à lire, qui n'est pas un objet (absent n'est
  pas illisible : il n'y a rien à juger) ; un nom ou une chaîne indécodable, où que ce soit dans le
  corps (surrogate isolé) ; un envoi multipart sans partie `payload_json`, ou avec une partie de
  formulaire autre que `payload_json` et `files[n]`. Deux parties `payload_json` : jamais envoyé.
- Un corps illisible est **refusé** si son texte brut contient `\u`, ou le texte que le contrôle
  cherche : `@everyone`, `@here` ou `<@` (mentions), `recipient_id` (DM), `user_ids` (`bulk-ban`) ;
  toujours, pour une instance de stage. Sinon il part, et Discord le refuse.

1. **Mentions** (`TargetPolicy.CheckMentions`, table dans `MessageGuard.Refusal`). Routes qui créent
   ou modifient un message :

   | Route | Objet lu | Défaut `{"parse": []}` ajouté |
   | --- | --- | --- |
   | `POST /channels/{c}/messages` | racine | oui |
   | `PATCH /channels/{c}/messages/{m}` | racine | **non** : les modifications d'UR-011 partent comme elles sont écrites |
   | `POST /channels/{c}/threads` (fil de forum ou media) | `message` ; absent, il n'y a pas de message à juger | oui, dans `message` |
   | `POST /webhooks/…` | racine | oui |
   | `PATCH /webhooks/{id}/{token}/messages/{m}` | racine | oui |
   | `POST /interactions/{id}/{token}/callback` | `data` | oui |

   Envoi multipart : l'objet est lu dans la partie `payload_json`. Un callback ne reçoit le défaut
   que de type 4 ou 7.

   - *Mentions du texte* : dans toute valeur de chaîne de l'objet lu, parcours récursif, après
     décodage : `@everyone`, `@here`, `<@&chiffres>`, `<@chiffres>`, `<@!chiffres>`.
   - *Inerte* : `allowed_mentions` est un objet dont `parse` est un tableau vide, sans `users` ni
     `roles` non vides, sans `replied_user: true`. Absent n'est pas inerte.
   - *Message à mention* : message dont le texte **envoyé** portait une mention. Retenu à la
     réponse 2xx d'une création ou d'une modification dont le texte en porte une, inerte ou non,
     par l'`id` rendu (`message.id` pour un fil de forum, `resource.message.id` pour un callback).
   - *Jeton retenu* : sur une route à jeton, où `@original` n'a pas d'ID, la même réponse retient
     aussi le segment `{token}`. Dès lors, toute modification sous ce jeton vise un message à
     mention, et l'`id` de **toute** réponse 2xx sous ce jeton (`GET …/@original`, followup,
     modification) est retenu comme message à mention : un `PATCH` par ID sur la route de salon
     n'y échappe pas. `TargetPolicy` ne garde jamais le jeton : son empreinte SHA-256.
   - *Relevé à l'envoi aussi* : la cible d'une modification à mention et le jeton sont retenus dès
     que la requête passe la garde (une réponse perdue peut cacher un message modifié).
   - *Callback de type 7* : il ne nomme pas son message ; dès qu'un message à mention existe, il est
     traité comme la modification d'un tel message (ligne 11), quel que soit son jeton. Un jeton
     retenu suffit aussi (un callback sans `with_response` ne rend aucun ID).
   - *Limites* : un callback sans `with_response` ne rend aucun ID ; un ID appris seulement d'un
     dispatch Gateway n'est pas retenu comme message à mention.
   - *Message du bot* et *réponse à autrui* : lus dans la réponse de Discord (« Réponse à
     soi-même »). Une réponse à autrui compte comme un message à mention.
   - *Message exempté* : message créé par une requête `RealMentions` du scénario (même relevé).

   Décision, dans l'ordre ; le premier refus l'emporte :

   | # | Étape | Cas | Décision |
   | --- | --- | --- | --- |
   | 1 | toutes | corps illisible dont le texte brut contient `\u`, `@everyone`, `@here` ou `<@` | refusée |
   | 2 | toutes | corps illisible sans ces textes | envoyée, Discord la refuse |
   | 3 | sans `SelfReply` | `message_reference` présent, `allowed_mentions` non inerte | refusée : une réponse peut mentionner l'auteur du message cité |
   | 3.a | `SelfReply` | pas une réponse à soi-même : auteur non démontré, autre salon, transfert, `message_reference` absent ou illisible | refusée (« the exception self-reply only replies to a message this scenario created as the bot ») |
   | 3.b | `SelfReply` | le texte porte une mention, quelle qu'elle soit | refusée, même inerte |
   | 3.c | `SelfReply` | une occurrence d'`allowed_mentions` n'a pas la forme `parse` vide, `replied_user` vrai, sans `users` ni `roles` non vides ni autre clé (une valeur inerte en fait partie : l'étape n'aurait pas besoin d'exception) ; ou une occurrence de `flags` n'est pas un nombre, ou porte le bit 4096 | refusée |
   | 3.d | `SelfReply` | le salon de la route n'est pas un salon temporaire de la préparation | refusée |
   | 3.e | `SelfReply` | le reste : les lignes suivantes ne s'appliquent pas | envoyée |
   | 4 | `RealMentions` | le texte porte `@everyone`, `@here`, un rôle ou un ID hors de sa liste | refusée, même inerte |
   | 5 | `RealMentions` | `allowed_mentions` ni absent ni inerte | refusée |
   | 6 | `RealMentions` | le salon de la route n'est pas un salon temporaire créé par la run | refusée |
   | 7 | `RealMentions` | création dont `flags` n'a pas le bit 4096 | refusée |
   | 8 | `RealMentions` | modification d'un message qui n'est pas exempté | refusée |
   | 9 | `RealMentions` | tout le reste, **que le corps porte une mention ou non** (UR-163 3.b envoie `{"content": null}`) | envoyée |
   | 10 | sans exception | le texte porte une mention, `allowed_mentions` non inerte | refusée (« … needs allowed_mentions {"parse": []} or a named exception (ADR 0015, amendment 15F) ») |
   | 11 | sans exception | modification non inerte d'une réponse à autrui, ou d'un message à mention, **même sans mention dans le corps** : Discord pourrait relire le texte stocké | refusée |
   | 12 | sans exception | tout le reste : aucune mention, ou inerte ; un `PATCH` sans `allowed_mentions` d'un message sans mention (UR-011) | envoyée |

   Pour la ligne 6, `TargetPolicy` tient les salons temporaires dans un ensemble distinct de celui
   des ID capturés : seules les ressources de préparation y entrent (`TrustTemporaryChannel`,
   appelé par `ScenarioRunner`), pas un salon créé par une étape. Pour la ligne 4, la liste de
   l'exception est recoupée avec `Users:Operator` et `Users:Second` de la configuration.

   **Durée de ces relevés.** `TargetPolicy` vit le temps du lancement, qui peut dérouler plusieurs
   scénarios. Ce qui **permet** ne vaut que pour un scénario : messages du bot, messages exemptés et salons
   temporaires, oubliés par `BeginScenario` au début de chacun. Ce qui **refuse** vaut pour tout le
   lancement : messages à mention, jetons retenus, salon du DM vers le bot (les réponses à autrui comptent comme des messages à mention).
2. **Notification d'un stage** (`CheckStageNotification`). `POST /stage-instances` notifie
   `@everyone` sans aucun texte quand `send_start_notification` est vrai. Refusée si une occurrence
   de `send_start_notification` vaut autre chose que `false`, ou si le corps est illisible. Aucune
   exception ne l'ouvre.
3. **DM** (`CheckDirectMessage`, sur `POST /users/*/channels`). `TargetPolicy` reçoit l'ID du bot de
   `Preflight` (`KnowBot`, depuis `GET /users/@me`), jamais de la configuration. `recipient_id` égal
   à cet ID : envoyée avec `SelfDirectMessage`, refusée sans. Avec `SelfDirectMessage`, un autre
   destinataire ou aucun : refusée. Sans exception : la sentinelle `1`, ou un `Users:*` une fois le
   bot connu ; un `recipient_id` qui n'est ni une chaîne ni un nombre est refusé. L'`id` du salon
   rendu par une requête `SelfDirectMessage` est retenu : toute requête dont le chemin le nomme est
   refusée, sauf `DELETE /channels/{id}`.
4. **Modération** (`CheckModeration`). Cibles : le segment d'utilisateur de `PUT`/`DELETE
   …/bans/{u}` et de `DELETE …/members/{u}`, et chaque entrée de chaque `user_ids` de
   `POST /guilds/{g}/bulk-ban`. Pour chaque cible, dans l'ordre :

   | # | Cible | Décision |
   | --- | --- | --- |
   | 1 | la sentinelle `1` | passe |
   | 2 | l'ID du bot, **même inscrit sous `Users:*`** ; ou ID du bot pas encore connu | refusée |
   | 3 | l'opérateur | refusée |
   | 4 | hors de `Users:*` | refusée |
   | 5 | un autre `Users:*` | passe |

   Corps d'un `bulk-ban` : illisible, voir « Lecture d'un corps » ; `user_ids` absent (`{}`) ou
   tableau vide (`[]`), il passe ; une occurrence de `user_ids` qui n'est pas un tableau, refusé ;
   une entrée est une chaîne ou un nombre, comparés par leur texte décimal ; toute autre entrée
   (`null`, booléen, objet, tableau, chaîne indécodable), refusée.

   **Limite : le propriétaire.** La garde ne connaît pas le propriétaire d'une guilde. Le § 4 de
   l'amendement 15F suppose qu'il n'est pas un `Users:*`, ou qu'il est l'opérateur : c'est une
   hypothèse de configuration. Si `Users:Second` possède `$G1`, un ban de `$Second` (UR-027 1.a)
   vise le propriétaire. `doctor` lit donc `GET /guilds/{g}` pour chaque guilde de la liste blanche
   dont le bot est membre et avertit (`warn`) quand `owner_id` est un `Users:*` autre que
   l'opérateur, en nommant l'alias du compte et de la guilde.

### Routes à effet de bord

Ce que le nom d'une route ne dit pas : expulser, bannir, sanctionner, notifier ou écrire un
message. Relevé sur la spec et les docs épinglées (MP-01J). Aucune exception nommée n'ouvre ces
refus. `GET` n'est pas jugé.

**Envoyées, et pourquoi c'est acceptable** : `PATCH /guilds/{g}` avec `features` (UR-176 : suspend
les invitations ou les alertes de raid d'une guilde de test, rendu par une liste vide) ;
`PUT /channels/{c}/permissions/{id}` et `permission_overwrites` à la création (UR-192, UR-193 : des
salons de la run) ; `PATCH /webhooks/{id}` avec `channel_id` (UR-192 : un webhook de la run entre deux
salons de la run) ; `PUT`/`DELETE …/members/{u}/roles/{r}` (le bot, `$Second` ou `$OtherBot`, des
comptes de test).

**Jamais envoyées** (`SideEffectRoutes.Refusal`) : aucun scénario n'en a besoin.

| Requête | Effet | Source |
| --- | --- | --- |
| `POST /webhooks/{id}/{token}/slack` et `/github` | pas d'`allowed_mentions` dans leur schéma : un texte peut mentionner `@everyone` | spec (`SlackWebhook`, `GithubWebhook`) |
| `DELETE /guilds/{g}/integrations/{id}` | expulse le bot associé | `guild.mdx` |
| `POST /guilds/{g}/prune` | expulse des membres que personne ne nomme | `guild.mdx` |
| `DELETE /guilds/{g}` | retire tous les membres | prudence (absente de la spec) |
| `PUT /guilds/{g}/incident-actions` | coupe invitations et DM pour tous les membres | `guild.mdx` |
| `PATCH /guilds/{g}/requests/{id}` | admet ou rejette un utilisateur | spec |
| `…/guilds/{g}/scheduled-events…` | peut notifier les membres intéressés | prudence (les docs n'en disent rien) |
| `…/guilds/{g}/auto-moderation…` | une règle écrit des alertes et met des membres en sourdine | `auto-moderation.mdx` |
| `PATCH /guilds/{g}/voice-states/{u}` et `/@me` | déplace un membre, ou le fait passer orateur | spec |
| `POST /channels/{c}/followers` | message système dans le salon cible, puis relais des messages d'un autre salon | `channel.mdx`, `message.mdx` (`CHANNEL_FOLLOW_ADD`) |
| `PUT`/`DELETE /channels/{c}/recipients/{u}` | ajoute (notifié) ou expulse un membre d'un group DM | `channel.mdx` ; notification : prudence |
| `PUT`/`DELETE /channels/{c}/thread-members/{u}` (hors `@me`) | un tiers ajouté à un fil est notifié, un tiers retiré en sort | `channel.mdx` ; notification : prudence |
| `POST /channels/{c}/polls/{m}/expire` | poste un message de résultat qui mentionne l'auteur | `message.mdx` |
| `/lobbies…` | ajoute et retire des membres, écrit dans les salons liés | `lobby.mdx` |
| `/partner-sdk…` | agit sur des comptes d'utilisateurs | spec |
| `PATCH /guilds/{g}` avec `owner_id` | donne la guilde à un autre | prudence (absent de la spec) |
| `POST /channels/{c}/invites` avec `temporary` autre que `false` | expulse à sa déconnexion qui est entré par elle | `invite.mdx` |
| callback de type 12 | lance une activité ; les docs ne disent pas s'il poste un message | prudence |

Un champ est cherché dans **toutes** ses occurrences ; un corps illisible qui peut le cacher est
refusé (« Lecture d'un corps »).

**Envoyées sous condition** (`TargetPolicy`, elles dépendent de la run) :

| Requête | Condition | Étapes |
| --- | --- | --- |
| `POST …/messages/{m}/crosspost` | salon **créé par la run** (préparation, ou `id` rendu par `POST /guilds/{g}/channels` dans le scénario), ou sentinelle `1` : un salon neuf n'a pas d'abonnés (`CheckCrosspost`) | UR-011 |
| `PATCH /guilds/{g}/members/{u}` avec `communication_disabled_until` non nul, `mute` ou `deaf` vrai, ou `channel_id` quelle que soit sa valeur (`null` déconnecte du vocal) | `u` est le bot (`@me`, son ID ou `ApplicationId`), un `Users:*` autre que l'opérateur, ou `1` (`CheckMemberChange`) ; un tiers et l'opérateur sont refusés. Lever un timeout, un `mute` ou un `deaf` passe toujours | UR-019, UR-028, UR-030, UR-145 (lot MP-UR150) |

**Limite : rôles et pseudo.** La garde ne restreint ni les rôles ni le pseudo d'un membre tiers dont
l'ID a été capturé.

**Acceptées telles quelles**, et pourquoi :

- `POST /channels/{c}/invites` (UR-028, UR-030) et `DELETE /invites/{code}` : ne notifient personne.
- `PUT /guilds/{g}/members/{u}` (UR-019, UR-027) et `POST /users/@me/channels` avec `access_tokens`
  (UR-003) : ajouter quelqu'un demande son jeton OAuth2, que l'outil n'a jamais ; les scénarios
  envoient `"x"`.
- Rôles d'un membre, suppressions (salon, rôle, message, emoji, sticker, webhook), départ d'une
  guilde (`DELETE /users/@me/guilds/{g}`, UR-025) : l'effet est celui du nom.
- Épingle (UR-017), création d'un fil, renommage d'un salon ou d'un fil (UR-023 5.a, sur le fil que
  la run a créé : `CHANNEL_NAME_CHANGE`, `threads.mdx`), instance de stage (déjà sans notification) :
  un message système sans mention ni notification, dans un salon que la run nomme.
- `PATCH /guilds/{g}` (UR-016, UR-092) : `system_channel_id` change le salon des messages
  d'arrivée ; la valeur est remise au nettoyage.
- Un `poll` dans un message : son résultat mentionne l'auteur, c'est-à-dire le bot.
- Une commande de point d'entrée `handler` 2 (Discord poste un message à son lancement) : la créer ne
  poste rien ; UR-048 n'envoie que `handler` 1.
- Typing, soundboard, statut vocal, onboarding, écran d'accueil, widget, modèles, entitlements,
  cibles d'une invitation, réglages de l'application : aucun des effets cherchés n'est documenté.

**Étapes qui en relèvent.**

| Étape | Requête | Attendu |
| --- | --- | --- |
| UR-003 2.b | `POST /users/@me/channels` vers le bot (`SelfDirectMessage`), `CaptureIfCreated("id")`, `Cleanup(DELETE /channels/{dm})` | 403 `50007` (celui du point) ; alternatives : la forme observée en 2.c (400 `50007`), 400 `50033`, salon créé |
| UR-019 19.b | `DELETE /guilds/$G2/members/1` | 404 `10004`, comme 19.a ; alternatives « missing access » et « the user is looked up first » |
| UR-019 19.c | `PUT /guilds/$G2/bans/1` `{}`, `Cleanup(DELETE …/bans/1)` | idem |
| UR-019 4, UR-027 4 | `NotAutomated` : refusé par l'amendement 15F, § 4 | — |
| UR-027 5.a, 5.b | `bulk-ban` de `[]`, puis de `[$OtherBot, 1]`, que la garde lit et laisse passer | celui du point |
| UR-163 0.a, 0.b | `GET` des membres `$Operator` et `$Second` (`Precondition`) | 200 |
| UR-163 1 | Text Display `<@$Operator>` et bouton accessoire libellé `<@$Second>` (`flags` 36864, sans `allowed_mentions`) | `[$Operator]` ; alternatives : personne (« the fake before PAR-REST-MENTIONS-V2 »), le libellé mentionne aussi |
| UR-163 2.0 | relecture du message de 1 (`Precondition`) | au moins une mention : sans elle, le `[]` de 2 ne prouverait rien |
| UR-163 2 | description de média, placeholder et libellé d'option `<@$Second>` | `[]` ; alternative : un de ces textes mentionne |
| UR-163 3.a | Text Display `<@$Operator>`, `allowed_mentions {"parse": []}` | `[]` |
| UR-163 3.b | `PATCH` `{"content": null}` de ce message | `[$Operator]` ; alternative : composants stockés non relus (« the fake before PAR-REST-MENTIONS-V2 ») |

Le cas 9 d'UR-132 est porté par UR-019 19.a à 19.c. UR-163 écrit dans un salon temporaire ; 2.0
appartient au groupe 2 pour que `--steps 2` seul n'envoie rien (`--steps 1,2`), et un `[]` en 3.b
ne se lit qu'avec la mention de l'étape 1.

**Tests** (hors ligne). `GuardExceptionTests` passe par le vrai `ProbeHttpHandler` sur un réseau
simulé : pour tout refus, **aucune** requête ne sort. Il verrouille la liste (un littéral égal à
`GuardExceptions.Table`, à relire avec elle, et la même liste que les étapes du catalogue qui
déclarent une exception), les erreurs de plan, les routes, une ligne de la table des mentions par
test, la lecture d'un corps, ce qui est retenu et pour combien de temps, le stage, le DM, la
modération, les routes à effet de bord et `doctor` ; et il passe **tout le catalogue** par
`TargetPolicy`, deux fois.
`Catalog_EveryDeclaredRequest_PassesTheGuard` construit **chaque requête déclarée** (préparation,
étapes, séries, nettoyages), un geste humain étant remplacé par la valeur de ses captures : aucune
n'est sautée, une référence sans valeur fait échouer le test. `Catalog_ARunWithoutGatewayNorUser_…`
fait le même tour par le `ScenarioRunner`, qui n'y atteint **pas** les étapes derrière une connexion
ou un geste. `GatewayFixture.Guarded` met la garde (`GuardedTransport`) entre le runner et le réseau
simulé d'un run complet : `Mp04dScenarioTests` s'en sert. Le corps que NetCord sérialise pour une
étape `NetCord` n'est pas celui que ces tests jugent. `Ur163ScenarioTests`, `Ur019ScenarioTests` et
`Mp02AScenarioTests` couvrent les scénarios.

**Group DM désigné par la configuration — à implémenter (MP-UR022A, amendement 15F, § 6).** Rien
de ce qui suit n'est livré. Clés `Channels:GDM`, `Channels:GDM2`… (alias qui commence par `GDM`) :
des groupes *en attente*. Les groupes admis seront remis à zéro avec ce qui permet
(`BeginScenario`).

Ce lot devra aussi ouvrir `PUT` et `DELETE /channels/{c}/recipients/{u}` sur un groupe admis, et sur
`$CH1` et un DM pour les refus de l'étape 3 (UR-022 3 à 5) : aujourd'hui « Routes à effet de bord »
les refuse toujours.

- `TargetPolicy` : seul `GET /channels/{id}` atteint un groupe en attente. `ProbeHttpHandler` juge
  la réponse dès qu'elle est lue, **avant `OnSuccess`**, avant l'entrée `rest` et avant de la
  rendre à l'appelant.
- **2xx admise** : `type` 3, et chaque `recipients[].id` est un `Users:*` ou le bot (Discord ne
  liste pas l'appelant, UR-022 ; s'il le fait, ce n'est pas un tiers). Alors `TrustGroup(id)`, et
  le corps est journalisé et rendu comme toute réponse.
- **2xx non admise** (autre type, destinataire inconnu, corps illisible) : le groupe est refusé
  jusqu'à la fin du scénario, et le corps est remplacé par `{"dropped": "foreign-group"}` **partout** :
  dans l'entrée `rest` et dans la `ProbeRestResponse` rendue au runner, dont `Expect`, `Observe` et
  `Capture` écriraient sinon des morceaux dans `expectation` et `observation`. L'attendu de
  l'étape (`type` 3) ne s'apparie donc pas ; c'est une `Precondition()`, la suite ne part pas.
- **Autre statut** (404, 403, 429, 5xx) : le corps est une erreur, sans profil ; il est journalisé
  et rendu tel quel, et le groupe reste en attente : une lecture suivante peut l'admettre.
- **Par scénario.** `TargetPolicy` vit le temps du lancement, `GatewayFramePrivacy` celui d'un
  scénario : au début de chaque scénario (`ScenarioRunner.RunAsync`, avant `SetupAsync`), tous les
  groupes, admis ou refusés, redeviennent en attente dans `TargetPolicy`. Sans cela, un groupe
  admis par un scénario serait une cible du suivant, dont la Gateway ne le connaît pas.
- Test : un run entier contre un groupe dont un destinataire n'est pas configuré ; ni son ID ni
  son nom n'apparaissent dans **aucune** ligne du JSONL, ni dans le résumé, ni à la console, et
  aucune requête autre que la lecture n'est partie. Un second test : 404 puis 200 admise.
- `GatewayFramePrivacy` tient tout `Channels:*` pour connu : en exclure les groupes en attente.
  `TrustGroup` appelle `TrustChannel`. D'ici là, et pour un groupe refusé, tout dispatch sans
  guilde dont le salon est ce groupe est écarté (`unknown-private-channel`), **avant** le jugement
  sur les comptes : un dispatch de comptes configurés dans ce salon n'y échappe pas, et n'apprend
  pas le salon.
- Le scénario UR-022 automatise alors 2 à 6 et, sans groupe, la fin de 2 et de 3 (`$CH1`
  substitué, DM avec `$Operator`) ; 1, la création du second groupe de 5 et 7 restent des gestes
  humains (`curl` avec un `access_token` que l'outil ne voit jamais). Supprimer le groupe est un
  `Cost.Destructive`.

### Réponse à soi-même

Livré d'après
l'[amendement 15G](../adr/0015-real-discord-probe-tool.md#amendement-15g--réponse-du-bot-à-son-propre-message)
de l'ADR 0015 (MP-01V, MP-UR161). Les numéros de ligne sont ceux de la table
des mentions ci-dessus. L'exception se retire en supprimant `MessageGuard.SelfReply.cs`, sa nature,
ses entrées et `StepBuilder.SelfReply()` ; la modification d'une réponse à autrui
(`ReplyReferences.cs`) ne dépend pas d'elle.

**Message du bot** (fait de `TargetPolicy`, qui *permet* : oublié par `BeginScenario`). `Record`
retient le couple (salon de la route, `id` rendu) sur la 2xx d'un `POST /channels/{c}/messages`
(`ReplyReferences.MessageOfTheBot`) : la réponse est un objet, sans `webhook_id`, d'un seul `id`,
dont **chaque** `author` est un objet dont chaque `id` est celui reçu par `KnowBot`. Rien d'autre ne
l'y fait entrer : ni une référence définie par le scénario, ni la configuration, ni `AllowCaptured`,
ni un dispatch, ni la réponse d'une autre route (`GET`, webhook, callback), ni une création faite
avant que le bot soit connu. Un `TempMessage` de préparation passe par le même handler : il y entre.

**Réponse à soi-même** (`MessageGuard.RepliesToItself`) : l'objet lu porte `message_reference`, et
**chaque** occurrence est un objet où :

- il y a au moins un `message_id`, et chacune de ses occurrences (chaîne ou nombre) désigne un
  message du bot retenu pour le salon de la route ;
- chaque occurrence de `channel_id` (chaîne ou nombre) égale ce salon ;
- chaque occurrence de `type` est le nombre 0.

Une clé répétée **dans** `message_reference` doit donc satisfaire sa condition à chaque fois
(« Lecture d'un corps »). Toute autre valeur d'une de ces trois clés, `null` compris, et l'absence
de `message_id` n'en font pas une réponse à soi-même (ligne 3.a).

Lignes 3.a à 3.e : `MessageGuard.SelfReplyRefusal`. La ligne 3.c refuse aussi
`SUPPRESS_NOTIFICATIONS` (15G, § 2 : la réponse doit notifier pour que l'étape ait un sens). Dès le
plan (`CheckMentions`, sans les faits d'une run) : 3.b et 3.c ; 3.a et 3.d sont sautées. 1.b d'UR-153
déclare `KeepAllowedMentions`, sinon le défaut `{"parse": []}` lui serait ajouté.

**Modification d'une réponse** (15G, § 3). `Record` juge la **réponse** 2xx de Discord, pas le corps
envoyé : Discord pose lui-même un `message_reference` sur la réponse initiale à une commande de
message (`message.mdx`, `target_message_id`), souvent vers le message d'un humain. La réponse est lue
par `ReplyReferences` (`JsonDocument` : toutes les occurrences d'une clé ; un nom ou une chaîne
indécodable ne cache que lui-même, et ne prouve rien), après le relevé du message du bot de cette même
réponse. Sur toute route, `GET` compris :

- *Messages rendus* : **tout objet** de la réponse qui porte un `id` et un `message_reference`, à
  toute profondeur (parcours récursif, comme pour les mentions du texte). Pas de liste de formes :
  la règle couvre la racine, une entrée de liste, `items[].message` (pins), `resource.message`
  (callback), `message` (fil de forum), `referenced_message`, la clé `messages` de
  `GET /guilds/{g}/messages/search`, et les routes à venir.
- *Réponse à autrui* : un message rendu dont `message_reference` est présent et ne vise pas un
  message du bot retenu (`message_id` retenu pour `message_reference.channel_id`, à défaut pour le
  salon de la route). `type` n'est pas regardé : un transfert ou un message système qui cite
  compte aussi.
- Son `id` est retenu comme *message à mention* (ce qui refuse : tout le lancement). Sur une route à
  jeton, le jeton l'est aussi, `@original` n'ayant pas d'ID, avec tous les effets du *jeton retenu*.

Les lignes 11 et « callback de type 7 » s'appliquent alors telles quelles. Une réponse à soi-même
n'est pas retenue **à ce titre** ; elle l'est, comme tout message, si son texte porte une mention.
Hors ce cas, ses modifications passent par la ligne 12 quel que soit leur `allowed_mentions`, la
ligne 10 jugeant toujours leur texte.

Prix : des refus de plus, sans risque (l'étape est `inconclusive`). Après la lecture d'un message
système qui cite le message d'un tiers (une épingle), un callback de type 7 non inerte est refusé
jusqu'à la fin du lancement. Deux étapes livrées peuvent l'être aussi, selon ce que Discord répond :
UR-042 3.c, si le followup de 3.a ou de 3.b est accepté et porte un `message_reference` (le jeton est
alors retenu) ; UR-011 4.a, si le dernier message de l'opérateur dans le DM est lui-même une réponse.

Limites restantes, toutes trois derrière un callback sans `with_response`, qui ne rend aucun message :

- la première modification sous son jeton n'est pas connue comme celle d'une réponse ; la réponse à
  ce `PATCH` la fait retenir, trop tard pour lui ;
- sa création elle-même : le corps d'un callback de type 4 ne porte pas de `message_reference`, la
  ligne 3 ne la voit donc pas, même non inerte ;
- l'ID appris d'un dispatch : le `MESSAGE_CREATE` qui suit ce callback donne l'ID de la réponse, qu'un
  dispatch ne fait pas retenir ; un `PATCH /channels/{c}/messages/{m}` sans `allowed_mentions` part
  alors tel quel.

Le défaut `{"parse": []}` couvre les deux premières, sur les routes à jeton seulement (callback de
type 4 ou 7, `PATCH /webhooks/…`), sauf pour une étape qui écrit son `allowed_mentions` ou déclare
`KeepAllowedMentions`. Il ne couvre pas la troisième : `PATCH /channels/{c}/messages/{m}` ne le reçoit
jamais (`TakesDefault`). Aucun scénario livré n'invoque une commande de message ; celui qui le fera
demande `with_response`, ou lit `@original`, avant toute modification, ce que le `reviewer` contrôle
sur `plan`.

**Étapes.**

| Étape | Requête | Attendu |
| --- | --- | --- |
| UR-153 1.b | réponse à `$M1` sans `allowed_mentions` (`SelfReply`, `KeepAllowedMentions`) | `mentions` `[bot]` (hypothèse du point) ; alternative : `[]` |
| UR-153 1.c | la même avec `{"parse": [], "replied_user": true}` (`SelfReply`) | `[bot]` ; alternative : `[]` |

Lecture d'UR-153 : 1.b `[]` et 1.c `[bot]`, l'absence du champ ne notifie pas (l'étape 1 d'UR-161 est
à revoir) ; `[]` aux deux, Discord n'inscrit pas l'auteur qui se cite, et la variante d'UR-161 ne
tranche rien.

**UR-161** (`Ur161ReplyPingAfterEdit`, variante de 15G, § 4). Le bot cite ses messages `$Q1` à `$Q5`
(préparation) : 1, 6.a et 7.a sans `allowed_mentions` (`SelfReply`) ; 2, 6.b et 7.b avec
`{"parse": [], "replied_user": false}` ; modifications telles que le point les écrit, les callbacks de
7.f et 7.h (`with_response`) portant `{"type": 7, "data": {"content": "x"}}` sous
`KeepAllowedMentions` ; 7.e et 7.g sont des clics de l'opérateur ; 8 et le témoin humain
`NotAutomated`. L'étape 1 est une `Precondition` : si le bot n'est pas dans ses `mentions`, rien ne part
ensuite. L'attendu est le fake (« selon la création ») ; « jamais », « toujours », « la dernière
modification explicite décide » sont des alternatives. Les `mentions` des dispatchs de chaque étape
sont relevées dans sa fenêtre. Relance : `--steps 0,1,2,5`, `0,1,6` ou `0,1,7`. Le lancer seul : un
message à mention laissé par un autre scénario du lancement fait refuser ses callbacks de type 7.

**Tests** (`GuardExceptionTests.SelfReply.cs`, `.Replies.cs` et `.Bodies.cs`, aucune requête ne sort
d'un refus) : chaque ligne ; l'auteur non démontré sous chacune de ses formes ; les formes de
`message_reference` refusées ; la modification non inerte d'une réponse à autrui refusée, un test par
forme de réponse rendue ; le jeton retenu ; la modification d'une réponse à soi-même envoyée, et
refusée (ligne 11) quand son texte envoyé portait une mention ; une réponse portant un substitut
isolé, journal compris ; `RawBytes` et `Form` refusés au plan avec chaque exception, et jugés par la
garde sur ce qui partirait.

### Fin d'un sondage de la run — à implémenter (MP-POLL-03)

Rien de ce qui suit n'est livré. Décision :
[amendement 15I](../adr/0015-real-discord-probe-tool.md#amendement-15i--fin-dun-sondage-du-bot-créé-par-la-run)
de l'ADR 0015 (UR-236). Aucun fichier nouveau dans `Rest/` : la garde tient dans `GuardExceptions.cs`,
`TargetPolicy.cs`, `ReplyReferences.cs` et `SideEffectRoutes.cs`, le plan dans `Model/ProbeRoute.cs` et
`ScenarioBuilder.cs`.

**Préalable : MP-REV-03.** La liste relue ligne à ligne fait foi dans `.opencode/agents/reviewer.md`,
point 12, et n'a ni `ReplyReferences.cs`, ni `MessageGuard.SelfReply.cs` (que « Ce qui est relu ligne
à ligne », plus haut, cite pourtant), ni `Model/ProbeRoute.cs`. Sa mise à jour (MP-REV-03, par
l'orchestrateur : ces trois fichiers) **précède** MP-POLL-03, qui touche le premier et le troisième.
Tout autre fichier de garde qu'il faudrait ajouter est signalé dans le rapport.

**Natures et liste.** `GuardExceptionKind.OwnPollEnd` et `OwnPollAnswers` ; cinq entrées de plus dans
`GuardExceptions.Table` : `("UR-233", "2.x" | "2.d" | "12.x", OwnPollEnd)` et
`("UR-233", "7.b" | "7.b2", OwnPollAnswers)`. Rien d'autre.

**Déclarations** (`StepBuilder`, sur une étape `Rest`), aux règles d'une étape à exception (requête
unique : ni `Times`, ni `ForEach`, ni `NetCord`, ni seconde exception) ; la ligne `exception:` entre
dans `plan_hash`.

| Méthode | Ne se déclare que sur | Ligne de `plan` | Coût |
| --- | --- | --- | --- |
| `EndsOwnPoll()` | `POST /channels/{c}/polls/{m}/expire`, sans corps | `exception: own-poll-end` | `CostAnalyzer` : « poll ends: N result messages that mention the bot », avant la confirmation, sans confirmation typée |
| `ReadsOwnPollAnswers()` | `GET /channels/{c}/polls/{m}/answers/N`, `N` écrit en clair, `[0-9]{1,2}`, sans corps | `exception: own-poll-answers` | aucun : une lecture |

Erreurs de plan : une déclaration hors liste (`CheckGuards`), sur une autre route ou une autre
méthode, ou avec un corps ; une étape, une préparation ou un nettoyage qui écrit `…/polls/{m}/expire`
avec une méthode autre que `GET` sans `EndsOwnPoll` (refus certain, à montrer dès `plan`) ; un
segment littéral `answers/N` sans `ReadsOwnPollAnswers` (« Numéro de réponse », plus bas).

Une branche **explicite** par nature, aux deux endroits qui en ont aujourd'hui une par défaut :

- `StepBuilder.CheckExemption` : sa branche par défaut range toute nature inconnue sous `self-dm`.
  Chaque nature y a sa branche (`SelfDirectMessage` compris), et la branche par défaut lève. Son
  premier message (« a single Rest request with a JSON body ») ne doit plus supposer de corps : les
  deux natures nouvelles n'en ont pas, et en avoir un est une erreur de plan.
- `PlanRenderer.ExemptionText` : sa branche par défaut afficherait `real-mentions` pour les deux
  natures nouvelles. Chaque nature y a sa branche (`RealMentions` compris), la branche par défaut
  lève, et un test lit les deux lignes `exception:` dans le `plan` d'UR-233.

**Sondage du bot** (fait de `TargetPolicy`, qui *permet* : oublié par `BeginScenario`). Un ensemble
de couples (salon de la route, `id` rendu), rempli par `Record` au même endroit que le *message du bot*
(« Réponse à soi-même ») et aux mêmes conditions (`ReplyReferences.MessageOfTheBot` rend l'`id`), plus
une : la racine de la réponse porte au moins un `poll`, et **chaque** occurrence est un objet
(`"poll": null` ne prouve rien). Rien d'autre ne l'y fait entrer ; en particulier ni la réponse à
`expire`, ni un `GET`, ni un dispatch, ni un message de webhook ou de callback. La réponse à `expire`
n'entre pas non plus parmi les messages du bot : `MessageRoutes.Classify` ne classe pas cette route,
à garder ainsi. Deux contrôles lisent ce fait, et lui seul dit qu'un sondage est celui du bot : la
ligne 5 de la garde à l'envoi et le numéro de réponse, ci-dessous.

**Garde à l'envoi.** La ligne `expire` quitte `SideEffectRoutes.Route` (dont le commentaire reste
vrai : aucune exception n'ouvre ce qui y reste) pour un contrôle de `TargetPolicy` (`CheckPollEnd`),
appelé juste après `SideEffectRoutes.Refusal`. Il juge `["channels", c, "polls", m, "expire"]` pour
toute méthode autre que `GET`, dans cet ordre ; `CheckIds` a déjà refusé un `c` ou un `m` inconnu.

| # | Refus si | Message |
| --- | --- | --- |
| 1 | l'étape n'a pas l'exception `OwnPollEnd` | `Ending a poll posts a message that mentions its author: it takes the named exception own-poll-end.` |
| 2 | la méthode n'est pas `POST` | `A poll is only ended by POST.` |
| 3 | un corps est présent (`!payload.IsAbsent`) | `The end of a poll takes no body.` |
| 4 | `c` n'est pas un salon temporaire (`_temporaryChannels` ; un salon créé par une étape ne suffit pas) | `A poll is only ended in a temporary channel this run created.` |
| 5 | (`c`, `m`) n'est pas un *sondage du bot* (la sentinelle `1` comprise) | `A poll is only ended when the run created it as the bot in this channel.` |
| 6 | `m` est un *message à mention* (`_mentionMessages`) | `A poll whose message carries a mention is never ended.` |

`CheckExemption` (celui de `TargetPolicy`) : `OwnPollEnd` ne convient qu'à `POST` sur ces segments,
`OwnPollAnswers` qu'à `GET` sur `["channels", _, "polls", _, "answers", _]` ; sur toute autre route,
le refus existant (« The named exception of the step does not apply to this route. »). Une autre
exception posée sur `expire` est refusée par la ligne 1.

**Numéro de réponse** (15I, § 5). `CheckIds` reçoit la méthode et l'exception de l'étape. Le segment
d'indice 5 de `["channels", c, "polls", m, "answers", n]` n'est sauté que si **tout** ce qui suit
est vrai ; les indices 1 et 3 sont jugés avant lui, comme aujourd'hui.

| # | Condition | Sinon |
| --- | --- | --- |
| 1 | la méthode est `GET`, le chemin a ces six segments et `n` est fait d'un ou deux chiffres ASCII (`[0-9]{1,2}`, jamais `\d`, qui lit en .NET les chiffres d'autres écritures) | jugé comme aujourd'hui |
| 2 | l'étape a l'exception `OwnPollAnswers` | jugé comme aujourd'hui |
| 3 | (`c`, `m`) est un *sondage du bot*, le fait de la ligne 5 de la fin, lu au même ensemble | refus : `The exception own-poll-answers only reads a poll this scenario created as the bot in this channel.` |

« Jugé comme aujourd'hui » : la sentinelle `1` passe, tout autre nombre reçoit le refus actuel
(« The ID at '…' is neither configured, created by this run nor captured from a response. »). Les
lectures `answers/1` livrées ne changent donc pas, dont celles d'un message qui n'est pas un sondage
du bot (7.c, 10) ; la sentinelle est reconnue avant cette table, sous l'exception aussi. Le salon
temporaire n'est pas demandé (`_temporaryChannels` n'est pas consulté : le sondage d'un salon créé
par une étape, d'un fil ou d'un DM convient, s'il est un sondage du bot), ni l'absence de mention :
ces conditions gardent d'un message publié, et un `GET` n'en publie aucun.

**Numéro de réponse dans le plan.** `ProbeRoute.Validate` lève aujourd'hui sur tout segment littéral
fait de chiffres. `StepBuilder.Rest` lui passe la méthode : `Validate` laisse passer un tel segment
pour `GET` seulement, quand le gabarit est exactement `/channels/{}/polls/{}/answers/N`, `N` de
`[0-9]{1,2}`, et la route le retient (elle « porte un numéro de réponse »). Ses autres appelants
(préparation, nettoyage, séries) ne passent pas de méthode et refusent comme avant. La déclaration
venant après `Rest` dans la chaîne, c'est la construction de l'étape, là où le `CheckExemption` de
`StepBuilder` est appelé, qui lie les deux, dans les deux sens : une route qui porte un numéro de
réponse sans `ReadsOwnPollAnswers` lève l'erreur actuelle du segment littéral ; `ReadsOwnPollAnswers`
sur une route qui n'en porte pas (dont `answers/{scenario.Unknown}`) lève « own-poll-answers goes on
GET /channels/{c}/polls/{m}/answers/N only. ». Le plan ne connaît pas le fait de la ligne 3 : la
garde le juge à l'envoi. Vérifier ce que `plan`, le journal et le résumé écrivent de ce segment
(masque des chemins, clé de bucket) : `answers/5` doit s'y lire tel quel.

**Étapes d'UR-233** (`Ur233Polls`). Attendus : le fake, hypothèses P8, P9 et P11 à P14 de
[`rest-validation.md`](rest-validation.md), « Sondages », les autres issues en alternatives nommées.

| Étape | Requête | Attendu |
| --- | --- | --- |
| 2.x0 | un sondage du bot dans le salon temporaire | 200 |
| 2.x | `expire` (`EndsOwnPoll`), dans une fenêtre de dispatchs : les motifs `MESSAGE_UPDATE` et `MESSAGE_CREATE` de type 46 de 2.e ; `CaptureIfCreated("id", …)` : la référence n'existe que si Discord a répondu 2xx | 200, `poll.results.is_finalized`, `poll.expiry` et `edited_timestamp` relevés ; ordre et nombre des events comme en 2.e |
| 2.x1, 2.x2 | relire le sondage, puis le message de résultat par une lecture du salon après le sondage (`GET …/messages` avec `after`, la référence du sondage ; 3.t lit de même le salon ; une étape `Rest` ne capture que dans sa réponse, pas dans un dispatch) ; `Needs` la capture de 2.x | comme 2.r et 2.t, `mentions` relevé |
| 2.d | `expire` du même sondage (`EndsOwnPoll`), `Needs` la capture de 2.x : elle ne part que si la première fin a été acceptée (`CaptureIfMatched` ne conviendrait pas : il la retiendrait dès qu'une alternative de 2.x répond en 200) | 400 `520001` ; alternative : accepté |
| 7.b, 7.b2 | `GET …/answers/5`, puis `…/answers/11` (`ReadsOwnPollAnswers`), sur le sondage de 7.0 et dans son salon : un *sondage du bot* dès que 7.0 est accepté (`POST /channels/{c}/messages` de la run, auteur le bot, `poll` rendu) ; sans la capture de 7.0, elles ne partent pas | 200 et liste vide ; 400 `50035` |
| 12.v, 12.x, 12.t | `$Operator` vote la réponse à emoji du sondage de 12 ; `expire` (`EndsOwnPoll`), `Needs` le vote capturé de 12.v : sans vote, le résultat n'a pas de vainqueur à lire ; lecture du message de résultat, `Needs` la capture (`CaptureIfCreated`) de 12.x | l'attendu de 3.f |
| 2 | `NotAutomated`, réduit à ses deux cas restants : message du bot sans sondage, sondage de `$Operator` | à la main |
| 10.e | inchangé | à la main |

12.x rend inutiles 3.e, 3.b0, 3.b, 3.v et 3.f (62 minutes, un emoji et un salon de plus) : les
retirer, avec leurs coûts et leur `Deviation`. Le run par défaut compte alors un geste de plus (12.v).
La fin naturelle simple (3.0, 3.a, 3.w, 3, 3.t) et celle du webhook (4) restent à la demande : elles
seules lisent P22 et P15. La fin explicite est rangée dans le groupe 2, avec celle de `$Operator`,
pour que `--steps 0.connect,2` la relance sans l'attente du groupe 3. Mettre à jour les deux
`Deviation` sur `expire` et `answers`.

**À réécrire dans la même tâche.**

- Ce fichier : « Sondages (MP-POLL-01) » (comptes de requêtes et de gestes, les deux premiers
  points, « Message de résultat de cet emoji », le dernier point) ; « Transport REST » (ce que
  `TargetPolicy.Check` lit d'un chemin) et « Références » (ce que `Validate` refuse), pour le numéro
  de réponse ; « Routes à effet de bord » (la ligne `expire` passe de « Jamais envoyées » à
  « Envoyées sous condition ») ; « Liste fermée » et le tableau des déclarations ; l'en-tête de
  « Exceptions nommées et garde des mentions » ; dans « Tests », la ligne de `PollRunTests`
  (« aucune requête ne finit un sondage ») ; dans « Résultat attendu d'un run complet », la ligne
  UR-233 (`NotAutomated` : 2 et 10.e seulement ; étapes retirées du groupe 3) ; cette section, qui
  devient « livré d'après ».
- `Ur233Polls` : le résumé de la classe (« The tool never ends a poll… ») ; le motif de 10.e et
  celui de 2 (« expire is never sent by the tool ») : l'outil ne termine qu'un sondage que la run a
  créé comme le bot, pas un message de départ de fil ni le sondage d'un autre compte.
- `PollRunTests.Run_APollScenario_NeverEndsAPoll` ne disparaît pas : UR-104 n'envoie toujours aucun
  `expire`, et dans UR-233 seules 2.x, 2.d et 12.x en envoient, toutes sur un sondage créé par une
  étape de la run.
- La skill `discord-probe`, « Numéro dans un chemin qui n'est pas un ID » : sa fin (« la garde ne
  s'assouplit pas ») devient la règle livrée, `answers/N` sous `ReadsOwnPollAnswers`, pour les
  seules étapes de la liste fermée, tout autre cas restant `1` ou `NotAutomated`. Elle cite aussi
  `EndsOwnPoll` là où elle énumère les exceptions.

**Tests** (`GuardExceptionTests`, par le vrai `ProbeHttpHandler` : aucune requête ne sort d'un refus).

- Une ligne du tableau par test ; pour la ligne 4 : `$CH1`, un salon créé par une étape, un fil, un DM.
- Ligne 5, une forme par test : `id` capturé d'un `GET`, message de webhook de la run
  (`webhook_id`), auteur autre que le bot, sondage créé dans un autre salon, dans le scénario
  précédent, ou avant `KnowBot`, message sans `poll`, `"poll": null`, message de résultat et réponse
  d'un `expire` précédent, sentinelle `1`.
- Accepté : un sondage du bot dans le salon temporaire, deux fois de suite.
- Après un `expire` accepté, rien de plus n'est permis : le message de résultat ne peut être cité
  sous `SelfReply`.
- `SideEffectRoutes` : ses autres lignes refusent toujours, exceptions `OwnPollEnd` et
  `OwnPollAnswers` comprises.
- Liste : le littéral égal à `GuardExceptions.Table` et la liste des étapes du catalogue qui déclarent
  une exception ; les erreurs de plan ci-dessus, dont chaque déclaration hors liste.
- Numéro de réponse, sous `OwnPollAnswers` et sur un sondage du bot : `answers/0`, `5`, `11` et `99`
  partent, dans le salon temporaire comme dans un salon créé par une étape ; `answers/100`, un nombre
  de 17 chiffres inconnu, un segment de chiffres non ASCII (`٥`, que `\d` accepterait), `answers/5`
  par une autre méthode que `GET` et `answers/5` suivi d'un segment sont refusés.
- Numéro de réponse sans déclaration : `answers/5` sur un sondage du bot est refusé par le refus
  d'aujourd'hui (« The ID at … »), de même sous une autre exception.
- Numéro de réponse sous `OwnPollAnswers`, hors d'un sondage du bot (ligne 3) : `answers/5` est
  refusé, et `answers/1` part comme aujourd'hui, une forme par test, celles de la ligne 5 de la fin :
  sondage d'un autre compte (auteur autre que le bot), sondage d'un webhook de la run
  (`webhook_id`), `id` connu d'une simple lecture (capturé d'un `GET`), message du bot sans `poll`,
  `"poll": null`, sondage créé dans un autre salon, dans le scénario précédent, ou avant `KnowBot`,
  message de résultat. `answers/5` sous un message inconnu ou sous la sentinelle `1` en message est
  refusé aussi.
- `OwnPollAnswers` sur une autre route (`GET …/messages/{m}`) : « The named exception of the step
  does not apply to this route. » ; sur `expire` : refus de la ligne 1 de la fin (« Ending a poll
  posts a message… »), `CheckPollEnd` passant avant `CheckExemption`.
- Plan : `GET …/answers/5` et `…/answers/11` se construisent sous `ReadsOwnPollAnswers` dans UR-233
  7.b et 7.b2 ; lèvent une erreur : les mêmes sans déclaration, la déclaration dans une autre étape
  ou un autre scénario (hors liste), sur `answers/{scenario.Unknown}`, `answers/100`, `answers/٥`,
  `answers/5` par une autre méthode, dans un nettoyage, une préparation ou une série, ou sur un
  autre gabarit.
- `PollRunTests` : le scénario entier derrière la garde, avec ses nouvelles étapes ; seules 2.x, 2.d
  et 12.x envoient `expire`.

## À implémenter

- **MP-POLL-03** : fin d'un sondage de la run et numéro de réponse (amendement 15I), après
  MP-REV-03 : voir « Fin d'un sondage de la run ».

- **MP-04B** : étapes humaines des scénarios livrés avant `Human` (UR-002 étapes 1 et 2,
  UR-017 3.d, UR-001 7, UR-023 2), qui remplacent leur `NotAutomated` **sans toucher à leur
  attendu**. Un `INTERACTION_CREATE` arrive quels que soient les intents. UR-019 4 et UR-027 4
  (expulser ou bannir le bot et le propriétaire) restent des gestes humains, faits hors de toute run
  (amendement 15F, § 4).
- **MP-06** : rejeu d'un plan contre le fake, REST d'abord, après un amendement de l'ADR 0015
  (§ 8), qui tranchera la traduction du seed et la dépendance vers `Enx.NetCord.Testing`.
  Faisabilité par l'API publique du fake :

  | Composant | Faisable | Moyen, et ce qui manque |
  | --- | --- | --- |
  | Requête REST brute | oui | `discord.CreateRestClient()`, puis `RestClient.SendRequestAsync` avec un corps arbitraire |
  | Réponse brute | oui, sans en-têtes | `discord.Recorded.Requests` : statut et corps JSON de chaque tentative |
  | IDs | oui | les `Ref` du plan se résolvent contre le seed au lieu de la configuration |
  | État de départ | en partie | `$G1`, `$CH1`, `$G2` sans le bot, opérateur : `discord.Seed` ; le reste d'une vraie guilde n'est pas reproduit |
  | Attentes réelles | oui | une étape `Wait` avance le `TimeProvider` du fake |
  | Gestes humains | au cas par cas | une traduction par type de geste (`discord.Interactions…`, `guild.RemoveMember(…)`) |
  | Dispatchs | oui | `discord.Recorded.GatewayFrames` (public depuis M3-10A, jetons masqués) après `discord.Gateway.FlushAsync()` ; il faut un client Gateway connecté au fake |

  Coût : un transport REST vers le fake derrière `IProbeRestTransport`, un traducteur des
  prérequis vers le seed, un normalisateur (horodatages, en-têtes de quota).
