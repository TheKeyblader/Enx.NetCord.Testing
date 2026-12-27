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
| `Journal/` | JSONL, masquage, résumé | `JournalWriter`, `Redactor`, `BodySanitizer`, `SummaryWriter`, `UserScrubber`, `LogLocator` |
| `Scenarios/` | un fichier par point UR, catalogue écrit à la main | `IProbeScenario`, `ScenarioCatalog`, `UrNNN<Sujet>` |

Scénarios livrés : UR-001, UR-002, UR-003, UR-004, UR-005, UR-008, UR-009, UR-010, UR-011, UR-014, UR-016, UR-017,
UR-019, UR-023, UR-039, UR-041.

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
que `configure` demande.

- Refus (`ProbeConfigurationException`) : une clé dont le dernier segment contient « token » ;
  une valeur qui a la forme d'un jeton (`Redactor.TryFindLeak`) ; une clé d'ID
  (`ApplicationId`, `SecondBot:ApplicationId`, `Guilds:*`, `Channels:*`, `Users:*`) qui n'est
  pas un Snowflake de 15 à 20 chiffres.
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
  `ScenarioBuilder.GuildWithoutBot` (UR-001 et UR-002, `$G2` ; UR-002 aussi, parce que sa
  procédure commence par y inviter le bot). La sélection `--steps` ne change pas ce contrôle. Les
  guildes de `GuildOnShard` sont choisies à l'exécution parmi celles du bot.
- `GatewayPreflight` : d'abord les intents privilégiés des handles NetCord (`GUILD_MEMBERS`,
  `GUILD_PRESENCES`, `MESSAGE_CONTENT` : drapeau de l'intent ou sa variante limitée dans
  `flags`), puis `GET /gateway/bot` ; refus si `session_start_limit.remaining` est inférieur à
  la somme des `IDENTIFY` des plans plus `Reserve` (50). Rend `GatewayLimits`
  (`Remaining`, `MaxConcurrency`). Les `intents` d'un `IDENTIFY` brut ne sont pas contrôlés.
- Confirmation (`RunCommand.Confirm`) : `y`, ou l'ID du scénario à taper quand
  `CostSummary.RequiresTypedConfirmation` (coût déclaré, effet d'application, plus de 2 min
  d'attentes). Aucune option ne la saute.
- `doctor` écrit son propre journal (`doctor-….jsonl`) et affiche : jeton et application,
  guildes hors liste, `$G2` sans le bot, `$CH1` dans `$G1`, opérateur membre de `$G1`, intents
  privilégiés, `remaining` et `max_concurrency`, shard de chaque guilde pour deux shards,
  scénarios lançables (clés présentes et guildes conformes à `Preflight.GuildProblem`, sinon
  `warn` avec la raison).
- `sweep` liste salons, rôles et commandes de guilde `probe-…` (`probe…` pour une commande) des
  guildes du bot, puis les supprime après un `y` ; il écrit aussi son journal (`sweep-….jsonl`).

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
| Bucket | par `METHOD route-avec-alias` | après `X-RateLimit-Remaining: 0`, attend `X-RateLimit-Reset-After` ; cause `bucket` |
| 429 | `MaxRetries`, 3 reprises | attend `retry_after` (corps) ou `Retry-After` ; cause `429` ; pas de reprise si l'étape attend 429, si l'attente dépasse 5 min ou si le budget est épuisé ⇒ `RestFailure.RateLimited` |
| Réponses invalides | `InvalidResponseBudget`, 100 par lancement | 401, 403 et 429 comptés |
| 401 inattendu | arrêt | route authentifiée, hors nettoyage, statut non prévu par l'étape |
| Réseau, délai | `RestFailure.Network` | jamais rejoué ; l'étape est `inconclusive` |
| 5xx non prévu | `inconclusive` | jugé par `ScenarioRunner`, pas par le handler |

`TargetPolicy.Check` lit chaque segment numérique du chemin, hors la sentinelle `1` : après
`guilds/`, il doit être dans la liste blanche ; ailleurs, configuré, créé par la run
(`AllowCreated`) ou capturé d'une réponse autorisée (`AllowCaptured`). S'y ajoutent : ban
(`PUT`/`DELETE …/bans/{u}`) et expulsion (`DELETE …/members/{u}`) seulement sur un `Users:*`,
jamais l'opérateur ; `POST /users/@me/channels` seulement vers un `Users:*`. Un refus rend
`RestFailure.Refused` : la requête ne part pas, l'étape est `inconclusive`.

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
64 Mio au plus) : rien n'est lu sur le disque. La garde des cibles et le journal ne lisent que
`payload_json` ; `request_body` vaut `{payload_json, files: [{name, filename, content_type, size}]}`.
Le délai d'une tentative gagne 1 s par Mio de corps.

**Appel par NetCord** (`NetCordRequestHandler`, un `IRestRequestHandler` par étape) : il reçoit la
requête décrite par l'étape et n'accepte de NetCord qu'**un** message, de même méthode et de même
chemin, au corps `application/json` ; sinon `ProbeGuardException`, rien n'est envoyé. Il remplace le
corps et la query par ceux de NetCord, marque `Via = "netcord"` et passe par
`IProbeRestTransport` : mêmes gardes, même espacement, même journal. NetCord reçoit le statut et le
corps, **sans en-tête de quota** (les reprises appartiennent au transport) ; les en-têtes par défaut
de NetCord sont ignorés.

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
- `ProbeRoute` : chaîne interpolée dont les trous n'acceptent que `Ref` et `SecretRef` ;
  `ProbeRoute.From(…)` pour un segment encodé. `Validate` refuse un segment littéral fait de
  chiffres.
- `ProbeJson` : JSON littéral à trous `Ref`, rendus en chaîne JSON entre guillemets ; aucun
  trou `SecretRef`. `ProbeJson.FromLiteral` pour un corps construit. Une chaîne ou un nombre de
  15 chiffres ou plus dans la partie littérale est une erreur de plan ; `Query(nom, texte)` et
  `RawBody` refusent aussi un ID littéral.
- `SecretRef` : `CaptureSecret(path, kind, out …)` ; `Altered()` rend un autre `SecretRef`, dont
  la valeur (`RunState.Alter` : quatre derniers caractères changés) est inscrite au registre
  sous l'alias de l'original suffixé `~altered`.
- Une référence capturée utilisée avant l'étape qui la définit est une erreur de plan.
- Ressources temporaires : créées avant l'étape 1 (`SetupResource`), nommées
  `probe-<objet>-<run>`. `replaces: "CH1"` déclare la substitution générale. Trois méthodes :
  `TempTextChannel`, `TempMessage`, `TempGuildCommand(guild, purpose?, options?)` (commande slash
  `probe-…` d'une guilde ; `options` est le tableau JSON, sans ID littéral ; elle déclare elle-même
  `Cost.Quota("application-command creates", 1, …)`).
  `SetupResource.Display` (`#probe-room-<run>`, `/probe-<run>`) est le nom qu'une consigne montre.
- `GuildWithoutBot(alias)` rend la même `Ref` que `Guild(alias)` et déclare que le bot ne doit pas
  être membre de cette guilde au lancement ; `plan` l'écrit sur une ligne `absent`.

### Déclencheurs d'une étape

`StepBuilder` : un seul déclencheur par étape (`StepTrigger`).

| Déclencheur | Méthode | Notes |
| --- | --- | --- |
| `Rest` | `Rest(method, route, auth)` | avec `Json`, `RawBody`, `Query`, `Header` (`X-Audit-Log-Reason`, `X-Discord-Locale`, `Accept-Language`), `KeepAllowedMentions`, `Cleanup`, `Capture…`, `Observe`, `Expect` |
| `Rest` en série | `Times(n)` (2 à 1 000) ou `ForEach(method, list, item => route)` | avec `CaptureEach`, `CleanupEach`, `ExpectLast` ; ni `Capture` ni `Cleanup` |
| `Rest` écrit par NetCord | `NetCord(NetCordCall.InteractionResponse(interaction, token, callback, withResponse))` | `callback` : `NetCordCallback.Deferred(flags?)` ou `Message(content, flags?)` ; route `POST …/callback` (`?with_response=True`) en `ProbeAuth.None` ; `Expect`, `Capture`, `Observe`, `Cleanup` ; ni corps, ni en-tête, ni série |
| `Human` | `Human(consigne, fin, délai?)` | 5 min par défaut ; `Capture`, `CaptureSecret`, `Observe` lisent le `d` du dispatch ; pas d'attendu propre (verdict `observed`), mais `ExpectDispatches` permis |
| `Wait` | `Wait(duration, reason, since?)` | attente réelle, entrée `rest.wait` de cause `scenario` ; avec `since` (un jeton d'interaction capturé), jusqu'à `duration` **après la réception** de l'interaction |
| `Connect` / `Disconnect` | `Connect(handle)`, `Disconnect(handle)` | handle déclaré par `scenario.Gateway(label, intents, shards)` (1 à 16 shards) |
| `Raw` | `Raw(connection, exchange => …)` | connexion déclarée par `scenario.RawGateway(label, heartbeat)` |
| `NotAutomated` | `NotAutomated(reason)` | toujours `inconclusive` ; peut porter `ExpectDispatches`, affiché « intended » et non évalué |

`ExpectDispatches(handle, window => …)` s'ajoute à toute étape sauf `Raw` et sauf le
`Disconnect` du handle lu. Seule une étape `Rest` prend corps, fichiers et attendu ; les captures et
les relevés vont aux étapes `Rest` et `Human`.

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
0.b, 0.d, 0.e, « guild without … ») et d'autres ne conditionnent que les étapes qui citent leur
capture, déjà `inconclusive` sans elle (UR-011, UR-014). Seule UR-019 0.a est marquée : si
`$Second` n'est pas lisible dans `$G1`, les requêtes suivantes ne prouvent rien.

**`Cleanup(method, route, body?)`** inscrit une requête de nettoyage une fois l'étape réussie (2xx) et ses
captures connues. Sans corps, c'est la suppression d'une ressource ; **avec un corps** (`ProbeJson`, qui
peut citer une capture de la même étape), c'est la **restauration d'une valeur** : le réglage de guilde
lu par l'étape (UR-016, `PATCH /guilds/{g}` avec le salon d'origine), un timeout levé ou un mute retiré
(UR-019). Une valeur `null` ne se capture pas : l'étape qui la lit est `inconclusive` et rien n'est
restauré, ce qui est juste puisque le réglage était vide.

### Attendus

- `Expect.Status(n)` puis `Code`, `FieldError(path, code, message?)`, `FieldErrorPresent`,
  `WithBody(path, Json.…)`, `Or(label, alternative)`. `Json` : `Is(long | string | bool | Ref)`,
  `Null`, `Present`, `Absent`, `AbsentOrNull`. Chemins pointés simples (`JsonPath`), index de
  tête compris (`[0].id`).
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
`Cost.Quota`, `Cost.Destructive`. Le compte porte sur le plan entier, même avec `--steps`.

`PlanRenderer.Render` écrit le plan ; `PlanRenderer.Hash` est l'empreinte `plan_hash` : huit
chiffres hexadécimaux du SHA-256 du plan **entier** rendu, quelle que soit la sélection
`--steps`. Une suite de 64 caractères identiques ou plus est abrégée (`Abbreviate`).

## Exécution d'un scénario

`ScenarioRunner.RunAsync(plan, settings)`, avec un `RunState` (valeurs des `Ref` et des
secrets) :

1. `run.start`, puis rejeu des entrées des contrôles.
2. `SetupAsync` : crée chaque ressource temporaire. La suppression est inscrite dès la réponse,
   par `OnSuccess`, **avant** toute écriture au journal, entrée `rest` comprise : un fusible sauté
   sur la réponse de création ne laisse rien derrière lui. Un salon créé est déclaré à
   `GatewayFramePrivacy.TrustChannel`. Une création dont l'effet est douteux apparaît dans
   `leftovers` avec le geste « run `sweep` » (« Restes signalés » ci-dessous).
3. Étapes sélectionnées (`ProbePlan.Select` : `--steps 3` choisit `3`, `3.a`, `3.b`). Pour
   chacune : `step.start`, marque de la capture si l'étape a une fenêtre, déclencheur, fenêtre
   de dispatchs, `step.end`. Après chaque étape, un arrêt demandé par la Gateway est levé
   (`GatewayRuntime.ThrowIfFailed`). Après une étape `Precondition` dont le verdict n'est pas
   `match`, aucune des suivantes ne s'exécute : ni requête, ni connexion, ni fenêtre ; chacune est
   `inconclusive` (« not sent: the precondition step 0.a did not hold »), sauf `NotAutomated`,
   qui garde sa raison. La run reste `completed`. `--steps` sans l'étape marquée ne la contrôle
   pas.
4. `finally` : `GatewaySession.ShutdownAsync` (connexions brutes, puis clients NetCord), puis
   `UnwindAsync`, qui déroule le registre de nettoyage à l'envers, sans jeton d'annulation. Un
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
d'une série avec `CaptureEach` et `CleanupEach`. `CaptureIfCreated` ignore un refus.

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
(`SweepCanFind`) : un salon, un rôle ou une commande de guilde créés par un `POST` sous un nom
`probe-…` (`probe` pour une commande). Sinon (DM, timeout, mute, ajout d'un membre, message,
réglage) il dit que `sweep` ne le trouve pas, quoi vérifier (le titre de l'étape, ou la route de
la création temporaire) et la requête qui défait.

Un reste est identifié par la requête qui le défait (`UndoKey`) : listé une seule fois, et pas du
tout si le nettoyage inscrit par une autre étape envoie cette même requête (le timeout retiré
après chaque étape 6 d'UR-019, par exemple) ; si ce nettoyage échoue, c'est son geste qui est
listé.

Étape `Human` (`HumanStepRunner.RunAsync`) : la marque de la capture du handle est prise avant la
consigne ; la console dit le geste, le compte et le délai. L'attente finit sur le premier dispatch
gardé (jamais une frame `dropped`) qui correspond, du bon compte et, avec `In`, du bon salon ; un
autre compte ou un autre salon est journalisé `ignored` (et, pour le salon, redit à
l'utilisateur) sans arrêter l'attente. Un dispatch qui ne nomme aucun compte compte. `skip` puis
Entrée passe l'étape ; la ligne est lue par `IProbeConsole.WaitLineAsync`, et le fait l'emporte sur
une ligne arrivée en même temps. Passée, expirée ou sans handle connecté : `inconclusive`, et les
étapes qui citent ses captures le sont aussi. Ctrl+C interrompt la run, nettoyage fait.

Étape `NetCord` (`NetCordStep.SendAsync`) : la réponse jugée est celle du transport, pas celle que
NetCord a lue. Ce que la méthode rend ou lève est un relevé `NetCord` (« returned null », « returned
an InteractionCallbackResponse (resource message: present) », « threw RestException » : le type
seul) ; une 2xx que NetCord ne sait pas lire écrit en plus `netcord.log`.

`Wait` avec `since` sans interaction reçue (geste passé) : rien n'est attendu, `inconclusive`.

**DM ouvert par la run** (`ScenarioRunner.TrustDirectMessage`) : la réponse 2xx d'une étape
`POST /users/@me/channels` vers un `Users:*` déclare le salon à `TrustChannel`.

Série (`RunSeriesStepAsync`) : un `rest` par
itération, **une** `expectation` pour l'étape (« all N iterations as expected », ou la première
itération qui diffère, son rang et le nombre de celles qui diffèrent), plus une `expectation`
`inconclusive` par cause (itération non résolue ou 5xx non prévu ; échec réseau, qui arrête la
série). `Observe` écrit `nom[i]`.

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

`DispatchWindowBuilder` : `Scope(ref…)`, `InOrder(…)`, `Never(…)`, `Or(label, …)`,
`Window(quiet, max)` ; `Dispatch.Named(nom)` puis `Where(chemin de d, Json.…)`, `OnShard(n)`,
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
- `InOrder` : sous-suite ordonnée ; `Never` : aucun dispatch correspondant ; une alternative
  reconnue reste un `mismatch`.
- `mismatch` sans alternative alors qu'une connexion s'est terminée ⇒ `inconclusive`. Handle
  non connecté ou déclencheur non exécuté ⇒ `inconclusive`.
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
  `SeqSpec.LastOf(connexion, +1000)` ; `.With(champ, json)`), `Heartbeat`, `Op`, `Text`,
  `Binary(frame)`. `Frame` : `Op`, `Dispatch`, `Close`, `Quiet`.
- **Message binaire** : `Frames.Binary` (`BinaryFrame`) envoie le texte d'une autre frame dans un
  message binaire (`IRawSocket.SendBinaryAsync`). Le journal écrit **le texte**, jamais un
  encodage des octets, avec `binary: true` : le masquage le lit comme une frame texte. Un
  `IDENTIFY` binaire est compté et espacé comme un autre. `Binary` refuse un `RESUME` et un
  `HEARTBEAT` à `SeqSpec.LastOf` : le plan ne contrôle pas leurs références dans l'enveloppe.
- Un `IDENTIFY` ne lit le jeton que s'il l'envoie (ni `.With("token", …)` ni
  `.Without("token")`) ; un `RESUME` le lit toujours, même avec `.With("token", …)`.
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
  pendant l'attente (UR-039 4.d et 4.e).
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
  (complément, écrit à partir de 1 ms).
- `plan` annonce 5,5 s par `IDENTIFY` après le premier d'un scénario ; l'attente du premier
  après le scénario précédent n'y est pas comptée.

### Gardes

- **Hôte** (`GatewayHostPolicy.Check`) : URI `wss`, port par défaut, sans `userinfo`, hôte
  `gateway.discord.gg` ou celui d'un `resume_gateway_url` (`wss`) reçu dans un `READY` de la
  run, sur l'une ou l'autre voie. Chemin et query libres. Contrôle avant l'ouverture, dans le
  décorateur et dans `RawGatewayConnection.OpenAsync`. Un refus **arrête la run**.
- **`GUILD_CREATE` hors liste blanche** (`GatewayFramePrivacy.IsForeignGuildCreate`) : arrête la
  run sur les deux voies ; la frame est journalisée sans payload.
- Un arrêt est constaté au prochain contrôle, au plus tard à la fin de l'étape ; les connexions
  sont fermées, puis le nettoyage REST est déroulé.

### Payloads de tiers

`GatewayFramePrivacy.DropReason(frame, inbound)` rend la raison pour laquelle le payload n'est
pas écrit, ou `null`. L'entrée garde `op`, `t`, `s` et porte `dropped`.

| Ordre | Cas | `dropped` |
| --- | --- | --- |
| 1 | frame reçue illisible (pas un objet JSON, ou plus de 64 niveaux) | `unreadable` |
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
  la réception, sur les deux voies, **avant** l'entrée, la comparaison et la capture.
- **Une décision par frame.** `DropReason` apprend, donc n'est pas idempotente : elle est
  appelée une fois à la réception (`HandleCapture.OnFrame`, `RawGatewayConnection.Handle`) et
  la réponse voyage (`GatewayJournal.Frame`, `CapturedFrame.Dropped`, `RawEvent.Frame.Dropped`).
  Un nouveau chemin qui lit une frame reçue prend la décision de l'entrée.
- Une frame écartée n'est jamais comparée ni capturée, sur aucune des deux voies. Un `Never`
  ne dit donc rien d'un dispatch écarté : l'analyse lit les entrées qui portent `dropped`.
- Une frame **envoyée** illisible reste journalisée en texte.

## Journal

`JournalWriter` : JSONL, une entrée par ligne, écrite et vidée aussitôt sous un verrou. Champs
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
| `rest.wait` | `cause` (`429`, `bucket`, `pacing`, `scenario`), `wait_ms`, `global`, `scope` |
| `gateway.open` / `gateway.close` | `conn`, `handle`, `shard`, `transport`, `uri` ; `code`, `description`, `by` |
| `gateway.frame` | `conn`, `handle`, `shard`, `transport`, `dir`, `op`, `t`, `s`, `payload` ou `dropped`, `auto`, `refused` |
| `gateway.wait` | `handle`, `cause`, `wait_ms` |
| `expectation` | `subject` (`rest`, `gateway`, `gateway.raw`, `gateway.compression`), `expected`, `observed`, `expected_text`, `observed_text`, `verdict`, `alternative`, `reason`, `evidence` ; `handle`, `window_ms`, `skipped` |
| `observation` | `name`, `path`, `value` |
| `cleanup` | `resource`, `outcome` (`deleted`, `restored`, `already-gone`, `failed`), `manual`, `evidence` |
| `netcord.log` | `handle`, `level`, `message`, `exception` |
| `redaction.failure` | `family`, `blocked_kind` |
| `run.end` | `outcome`, `verdicts`, `invalid_responses`, `identify`, `identify_refused`, `quotas`, `leftovers`, `reason` |

**Masquage** (`Redactor`, ADR 0015, § 5) :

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

**Résumé** (`SummaryWriter.Build`, relancé par `report`) : en-tête, tableau *étape / attendu /
observé / verdict*, écarts, relevés, nettoyage. Les IDs connus deviennent leur alias, tout
autre long nombre `<id>`. `UserScrubber` y remplace un objet utilisateur par son alias seul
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
`MemoryJournal`, `VirtualTime`, `ScriptedConsole`, `FakeSession`, IDs et jetons synthétiques),
`GatewayTestSupport.cs` (`ScriptedWebSocketConnection`, `ScriptedGatewayClient`, qui passe par
le vrai décorateur, `ScriptedRawSocket`, `TestWait`), `VirtualClockSupport.cs`
(`ObservedTimeProvider`, `ScriptedWorld`, `VirtualTimeTask.CompleteRealAsync`), `GatewayFixture`,
`ScenarioHarness.cs` (la configuration se passe en paramètre : `Ids.ConfigurationWithOtherBot()` pour
les scénarios qui exigent `Users:OtherBot`), `PlanReplica.cs`.

`PlanReplica` est le **double d'un Discord qui répond par l'attendu principal** : il répond à chaque étape
`Rest` d'un plan par son attendu principal (statut, `code`, arbre `errors`, valeurs du corps, captures
numérotées), aux créations de ressources par un 201 et à tout nettoyage par un 200 ; `Overrides`
remplace la réponse d'une étape pour essayer une alternative nommée. Un run complet contre ce double
doit tout apparier (les étapes `NotAutomated`, `Connect` et `Disconnect` restent `inconclusive`, faute
de transport Gateway), sans reste à nettoyer : c'est la vérification hors ligne qu'un scénario est
cohérent avec lui-même. Il ne sait pas répondre à une série (`Times`, `ForEach`).

| Sujet | Fichiers |
| --- | --- |
| Fabrique unique, garde, attentes sur capture | `Architecture/LiveSessionIsolationTests` |
| Ligne de commande, configuration | `CommandLineTests`, `ConfigurationTests` |
| Handler REST, cibles | `ProbeHttpHandlerTests` |
| Masquage, résumé | `RedactionTests`, `SummaryTests`, `ConsoleFuseTests`, `RunCommandTests` |
| Nettoyage quand le journal échoue, restes signalés, préconditions, guildes requises | `CreationCleanupTests`, `LeftoverTests`, `PreconditionTests` |
| Plan, primitives, séries | `PlanTests`, `ScenarioPrimitivesTests`, `RawBodyAndOptionalCaptureTests`, `SeriesAndSetupTests` |
| Exécution, nettoyage | `ScenarioRunnerTests`, `RunnerResilienceTests`, `RunCommandTests`, `ExpectationEvaluatorTests` |
| Gateway : capture, fenêtres, voie brute | `GatewayCaptureTests`, `GatewayHandleTests`, `RawGatewayTests`, `GatewayScenarioTests`, `GatewayWaitTests` |
| Budget, espacement, intents | `GatewayRunCommandTests`, `IdentifySpacingTests` |
| Gardes NetCord, payloads de tiers | `NetCordGuardsTests`, `GatewayPrivacyTests` |
| Gestes, interactions, NetCord | `HumanStepTests`, `InteractionStepTests`, `NetCordStepTests` (`ScriptedNetCordRest` écrit le message de NetCord) |
| Multipart, DM | `MultipartTests`, `DirectMessageTrustTests` |
| Scénarios | `Ur011ScenarioTests`, `Ur014ScenarioTests`, `Mp02AScenarioTests` (UR-001, UR-003, UR-009, UR-010, UR-016, UR-019, UR-023), `Ur039ScenarioTests` (serveur scripté aux règles du fake), `InteractionScenarioTests` (UR-005, UR-041, gestes joués par le script) |

Un geste se simule en poussant le dispatch depuis `GatewayFixture.Say` quand la ligne commence par
`ACTION` ; les lignes tapées se donnent par `GatewayFixture.Replies`.

**Horloge virtuelle et serveur scripté.** `VirtualTimeTask.CompleteRealAsync` n'avance
l'horloge que quand `ScriptedWorld.Settled` : tout message poussé par un serveur scripté a été
traité (le lecteur a demandé le suivant ou a fini de lire), ou le lecteur attend l'horloge
(espacement d'un `IDENTIFY`). Après l'expiration du minuteur d'un shard, l'horloge continue
d'avancer jusqu'à la reprise de son envoi (`Unpark`) : un test à plusieurs shards qui vérifie des
horodatages avance donc l'horloge à la main. Le serveur répond dans l'envoi du client
(`WhenSent`), pas sur un autre fil. Un test qui exige des horodatages exacts avance l'horloge une fois, quand le minuteur
à déclencher est armé (`ObservedTimeProvider.ArmedAsync`) **et** qu'aucun autre fil n'a de
travail horodaté en cours : avec plusieurs shards, l'`op 2` du premier doit aussi être au
journal. `ObservedTimeProvider` a deux crochets, `OnArm` (création d'un minuteur) et
`OnTimestamp` (lecture de l'horloge monotone), pour placer un événement à un point précis de
l'outil.

**Rien ne bloque sans borne.** Les attentes des appuis échouent avec un message (`TestWait.Guard`,
10 s ; `CompleteRealAsync`, 25 s). `hang.runsettings` (propriété `RunSettingsFilePath` du
projet de tests) arrête l'hôte après 3 minutes sans test terminé et le fichier de séquence nomme
les tests en cours. Un test qui ne fait pas avancer l'horloge virtuelle porte un délai de garde
(`Timeout`, 30 s au plus) ; les suites se lancent en Debug et en Release.

## Résultat attendu d'un run complet

Un `inconclusive` du tableau est attendu ; un `mismatch` qui nomme une alternative dit ce que
Discord a fait à la place de l'hypothèse du fake ; un `mismatch` sans alternative est une
réponse que personne n'avait prévue. Tout autre écart est une information à analyser.

| Scénario | `inconclusive` d'avance | `mismatch` connus |
| --- | --- | --- |
| UR-001 | 7 (geste humain) | aucun dans la guilde du fake ; 9.a, 9.b, 9.c (alternative « current fake », voir « Attendus d'ordre… ») |
| UR-002 | étapes 1 et 2 (gestes humains) ; `0.connect` exige l'intent `GUILD_MEMBERS` activé dans le portail | aucun |
| UR-003 | 2.b (le bot lui-même : refusé par la garde, `NotAutomated`) ; exige `Users:OtherBot` | 2.c (alternative « a DM channel with a bot is created » : le fake ne refuse pas encore un DM vers un bot) ; 4 si le bot a un avatar (toujours après un premier run, 3 en pose un) : l'« observé » du résumé montre `<profile avatar>`, le hash reste dans le JSONL |
| UR-005 | aucun, hors geste passé ou expiré (3 gestes) | aucun connu ; lire le nom d'auteur et le salon de 1.e, et les `since_interaction_ms` de 1.a à 1.c (< 3 000) |
| UR-041 | aucun, hors geste passé ou expiré (5 gestes) | aucun connu ; 3.a : un relevé `NetCord` « threw … » avec `netcord.log` dit que NetCord n'a pas lu la réponse |
| UR-004 | 12.c (`icon` d'un group DM : un bot n'en crée pas sans OAuth2, `NotAutomated`) ; 24.h (un bot ne crée pas de salon media, UR-010). Dans une `$G1` sans Community, en plus : 24.d | `$G1` actuelle (Community et `NEWS` depuis le 2026-12-10) : 2.a, 7.f, 7.g, 13.a et 17.e, alternative « guild with NEWS » (13.b ramène le salon au type 0) ; 24.g, alternative « a bot cannot create a media channel (observed, UR-010) ». Sans Community, en plus : 24.c (alternative « guild without the Community feature ») |
| UR-008 | aucun | aucun connu (2.c attend l'observé, que le fake ne répond pas encore) ; lire le 51ᵉ salon et les trois `CHANNEL_UPDATE` de 4.c |
| UR-009 | aucun ; les positions par défaut de 1.a à 1.e sont des relevés (la guilde n'est pas neuve) | 6.b : le fake répond 204, le texte du point dit 40009 (alternative « two parents count as two changes ») |
| UR-010 | dans une guilde sans NEWS : 5.a, 5.b, 6.a, 9.c, 9.d, 9.e (le salon d'annonces n'existe pas) ; sans Community : 2.b, 4, 7.f à 7.j, 7.m (forum et media absents) | 0.a, 0.b, 0.d, 0.e (alternatives « guild without … ») ; 1.b si la guilde a NEWS |
| UR-011 | 4.c (pièce jointe : multipart). Dans une guilde sans Community, en plus : 9.f, 9.g, 9.i, 9.k, 9.l, 9.m (leurs salons n'existent pas) | guilde sans Community : 9.b, 9.c, 9.d (alternative « guild without the Community feature ») ; 5, 10.a, 10.b (alternative « current fake », voir « Attendus d'ordre… ») |
| UR-014 | aucun | 7 et 8.b (alternative « current fake », voir « Attendus d'ordre… ») |
| UR-016 | 0.a ou 0.b si le réglage d'origine est vide (capture impossible, rien à restaurer) | 3 si la guilde a des membres en ligne (`approximate_presence_count` ≠ 0) |
| UR-017 | 3.d (message de commande slash : geste humain). Guilde sans Community, en plus : 4.e, 4.f | guilde sans Community : 4.d (alternative « guild without the Community feature ») |
| UR-019 | 4 (kick du bot et du propriétaire : refusé par la garde, `NotAutomated`) ; exige `Users:Second` (membre de `$G1`, sans rôle qui compte) et `Users:OtherBot` (hors de `$G1`) | 9 (alternatives « the member is looked up first ») si l'ordre de l'amendement 05C est faux |
| UR-023 | 2 (message système de l'autre partie d'un DM : geste humain) ; 1.c et 3 si le fil ne liste pas de message de départ (1.b mismatch nommé « the thread lists no starter message ») | aucun connu |
| UR-039 (et cas d'UR-083, UR-095, UR-133, UR-136) | aucun ; beaucoup d'`IDENTIFY` (coûts : `plan UR-039`) | 4.e si A reçoit encore un op 9 après un transfert (alternative « late INVALID_SESSION, not resumable », observé le 2026-12-06, cause non établie) ; aucun autre connu |

UR-039 : l'attendu de chaque étape est le fake (amendement 09C de l'ADR 0009) ; ce qu'il faisait
avant est l'alternative « (the fake before PAR-GW-06) ». Les étapes 4.d à 4.j, 7.c, 7.d, 12.c à
12.j, 14 et 15 ajoutent des cas au point ; une relance les vise avec
`--steps 1.d,1.e,4,7.a,7.c,7.d,12,14,15` (4 en entier, les sessions viennent de 4.a et 4.f ; 7.a
avant 7.c et 7.d).

**Lire l'op 9 de 4.e.** L'outil bat pour A (connexion E) pendant 4.d, à 90 % de l'intervalle de
`HELLO` (environ 37 s) : l'op 9 pourrait répondre à ce heartbeat. L'analyse compare son `seq` de
journal et son heure (`at`) à ceux de l'op 1 `auto: true` de E avant de le dire non sollicité.
4.f ne répond à UR-136 (1) que si 4.e a vu l'op 9 ; sans lui, elle dit seulement qu'une
connexion dépossédée accepte un `IDENTIFY`.

**Dépendances.** 4.g à 4.i dépendent de la session que 4.f ouvre : si A ne l'obtient pas, elles
sont `inconclusive`. 4.j dépend de 4.i : si 4.i transfère la session de B (F) vers W, F est
dépossédée et 4.j ne teste plus une connexion liée. 7.d reprend la session de 7.c : si Discord la
termine à 7.c (4007), 7.d répond op 9 et ne dit rien du `seq` négatif. 15 lit `large` sur le
premier `GUILD_CREATE`, d'une guilde de 2 à 50 membres ; 15.b (300) ne prouve que l'acceptation
ou le refus.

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
UR-008 : 2.c attend `CHANNEL_PARENT_INVALID_PARENT` (observé) et nomme « CHANNEL_PARENT_INVALID
(current fake, before PAR-REST-02A) ».
UR-014 : le résultat attendu du point écrit `400 10014` aux étapes 7 et 8, alors que le fake et
son hypothèse 1 disent `404 10014` ; le scénario attend 404 et nomme 400 en alternative.

**UR-005 et UR-041** demandent à l'opérateur de lancer la commande temporaire `/probe-…` dans le
salon temporaire : l'application n'a pas d'*Interactions Endpoint URL* (sinon rien n'arrive sur la
Gateway), le bot est invité avec le scope `applications.commands`, `Users:Operator` peut utiliser les
commandes. UR-005 dure environ 16 min (jeton de plus de 15 min, attente en dernier, sans geste).
Leurs requêtes doivent partir dans les 3 s du geste : un `since_interaction_ms` au-delà explique un
`10062`. Une relance partielle inclut `0.connect` et l'étape de geste des cas visés (`1.run`…).
UR-041 supprime à l'étape 5.a son **propre** salon temporaire (le nettoyage le note `already-gone`).

### Effets qui restent après un run (MP-02A)

Ce que l'outil ne remet pas, et que la confirmation typée annonce (`Cost.Destructive`) :

| Scénario | Effet laissé | Où lire de quoi le remettre à la main |
| --- | --- | --- |
| UR-001 | aucun : `run` refuse de démarrer quand le bot est dans `$G2` (sinon 1.b la renommerait « x » et 5 l'en ferait partir, s'il y entrait en cours de run) | — |
| UR-003 | l'avatar du bot reste le WebP de 1×1 | — |
| UR-009 | si Discord renumérote les voisins (alternative de 3.a), les positions des salons que `$G1` avait déjà | observation de 2 (listing) |
| UR-019 | 3.b retire tous les rôles de `$Second` | observation « roles before the run » de 0.a |

UR-019 5.b n'inscrit l'expulsion de `$OtherBot` que si la réponse porte le membre ajouté
(`CaptureIfCreated("user.id")`) : un 204 sans corps (déjà membre) n'inscrit rien.

### Attendus d'ordre qui ne sont pas encore le fake

Les routes de messages et de réactions n'ont pas de `RouteScope` avant PAR-ERR-03C et
PAR-ERR-03D : le fake valide le corps (ou le chemin) avant de chercher le salon. Pour huit
étapes, l'attendu principal est la cible de l'amendement 05C de l'ADR 0005 et l'alternative
nommée `<libellé> (current fake, before PAR-ERR-03C)` (`ScenarioLabels.CurrentFake`) ou, pour les
routes `/guilds/{guild_id}`, `… before PAR-ERR-03D)` (`ScenarioLabels.CurrentFakeGuild`) est ce que
le fake répond aujourd'hui.

| Étape | Attendu principal (05C) | Alternative « current fake » |
| --- | --- | --- |
| UR-011 5 | 404 `10003` (E1) | 400 `50006` |
| UR-011 10.a | 403 `50001` (E1) | 400 `50006` |
| UR-011 10.b | 404 `10003` (E4, query) | 400 `50035` |
| UR-014 7 | 404 `10003` (E1) | 404 `10014` |
| UR-014 8.b | 404 `10003` (E7) | 400 `50035` |
| UR-001 9.a | 404 `10004` (E2) | 400 `50035` (03D) |
| UR-001 9.b | 404 `10004` (E2) | 400 `50035` (03D) |
| UR-001 9.c | 403 `50001` (E2) | 400 `50035` (03D) |

Lecture à l'analyse : un `match` sur l'attendu principal confirme l'extrapolation, et
PAR-ERR-03C/D **doit changer le fake** ; un résultat égal à l'alternative « current fake »
dit que l'extrapolation E1/E4/E7 est fausse et que le fake actuel est juste (corriger
l'amendement 05C, pas le fake). Ces étapes sont des `mismatch` nommés tant que le fake n'est pas
changé : attendu, pas une régression. Une fois PAR-ERR-03C/D livrés, retirer le suffixe.

Deux écarts du **point lui-même** avec le fake, écrits chacun dans le sens de ce que le point dit du
fake. UR-009 6.b : le point écrit 400 `40009` pour un salon cité deux fois avec deux parents, mais le
fake compte les salons, non les entrées, et rend 204 ; l'attendu principal est le fake (204), le texte
du point est l'alternative nommée. UR-003 2.c : le point écrit 403 `50007` pour un DM vers un autre bot
et dit que le fake « manque » ; l'attendu principal est le point (403), l'alternative nommée est ce que
fait le fake aujourd'hui (il crée le DM). Aucune tâche de correction n'existe encore pour 2.c.

## Hypothèses et observations

| Point | Sujet | Où dans l'outil | Statut |
| --- | --- | --- | --- |
| UR-060 | la Gateway accepte `compress=uncompressed` | `expectation` `gateway.compression`, repli zlib | observé : accepté (réponse d'UR-002) ; « Réponse » d'UR-060 à renseigner |
| UR-068 | choix de la capture Gateway (amendement 15C) | sections « Capture Gateway » | décision validée |
| UR-069 | payload écarté jamais comparé ni capturé | « Payloads de tiers », `IsSkippable` | corrigé |

## Écarts avec l'ADR 0015

Aucun ne change une décision : ce que l'ADR décide et que le code n'a pas encore.

| ADR 0015 | Code | Tâche |
| --- | --- | --- |
| § 4 et amendement 15C, § 1 : étape `NetCord` comme un « délégué » qui reçoit un `RestClient` | l'étape est une **donnée** (`NetCordCall`), pour que `plan` l'affiche et que seule la fabrique construise le client ; le `RestClient` reste distinct et aux mêmes gardes. Une seule méthode : `SendInteractionResponseAsync` | une autre méthode de NetCord : une variante de `NetCordCall` avec le premier scénario qui en a besoin |
| § 4 : faits d'un geste | `.In(channel)` en plus (un geste fait dans un autre salon est ignoré) | — |
| § 4 : inviter le bot, l'outil affiche l'URL OAuth2 | pas d'URL affichée ; UR-002 1 et 2 restent `NotAutomated` | MP-04B |
| § 4 : `TempCategory` | absent | avec le premier scénario qui en a besoin |
| § 8 : rejeu contre le fake | aucun ; l'outil ne référence pas `Enx.NetCord.Testing` | MP-06 |

## À implémenter

- **MP-04B, MP-04C** : étapes humaines des scénarios livrés avant `Human` (UR-002 étapes 1 et 2,
  UR-017 3.d, UR-001 7, UR-023 2), qui remplacent leur `NotAutomated` **sans toucher à leur
  attendu** ; pièce jointe d'UR-011 4.c et cas 12.b, avec `StepBuilder.Files`. Un
  `INTERACTION_CREATE` arrive quels que soient les intents. Deux étapes que la **garde** (ADR 0015, § 7) interdit
  à l'outil et qu'un geste humain seul peut faire : UR-003 2.b (`POST /users/@me/channels` vers le bot
  lui-même, qui n'est pas un `Users:*`) et UR-019 4 (expulser le bot et le propriétaire). Les
  autoriser demande un amendement de l'ADR 0015 (l'`architect`), non un changement de code.
- **MP-05** : UR-022 et étapes OAuth2 isolées, faisabilité sans jeton d'utilisateur.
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
  | Dispatchs | pas avant M3-10 | le journal des frames du fake est interne |

  Coût : un transport REST vers le fake derrière `IProbeRestTransport`, un traducteur des
  prérequis vers le seed, un normalisateur (horodatages, en-têtes de quota).
