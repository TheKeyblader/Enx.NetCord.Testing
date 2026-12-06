---
name: Discord probe
description: Outil de sonde contre le vrai Discord (ADR 0015, tools/Enx.NetCord.Testing.Probe) — recette d'un scénario qui transcrit un point test-manuel de docs/user-review.md, règles de sûreté (jeton jamais stocké, fabrique unique des transports, masquage, cibles), recette d'analyse d'un journal et format du rapport. À charger pour /probe/write, /probe/analyze et tout changement de l'outil.
---

# Sonde contre le vrai Discord

Référence normative : [ADR 0015](../../../docs/adr/0015-real-discord-probe-tool.md), avec son
[amendement 15C](../../../docs/adr/0015-real-discord-probe-tool.md#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée)
(la capture Gateway telle que MP-03 l'a livrée, finie par MP-03C : section « Ajouts de MP-03C » plus bas). Les noms
de types de ce fichier sont **les noms réels du socle** (MP-01A, section « Socle » en bas) ; ceux
du « Modèle interne proposé » de l'ADR restent indicatifs.

## Ce que fait l'outil, et qui le lance

| Commande | Réseau | Qui |
| --- | --- | --- |
| `list`, `plan <UR-NNN> [--steps …]`, `report <journal.jsonl>` | non, ni configuration ni jeton | agent, utilisateur |
| `configure`, `doctor`, `run <UR-NNN>…`, `sweep` | oui (sauf `configure`) | **utilisateur seul**, hors d'OpenCode |

Forme canonique (seule permise aux agents) :
`dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-004`.

## Règles de sûreté (à vérifier à chaque diff)

Résumé des § 1 à § 3 et § 5 à § 7 de l'ADR 0015, qui **prime** en cas de doute.

1. **Jeton** : saisi sans écho par `run`/`sweep`/`doctor`, jamais stocké ; une clé `Token` dans
   la configuration fait refuser le démarrage. Aucun argument, variable, entrée redirigée ni
   fichier pour lui.
2. **Fabrique unique** (`Live/LiveSession.cs`, un fichier) : seul endroit qui construit
   `HttpClient` vers Discord, `ClientWebSocket`, `WebSocketConnectionProvider`, les clients
   NetCord, les sources de configuration (`ConfigurationBuilder`, `AddUserSecrets`,
   `AddEnvironmentVariables`) et lit le jeton (`ReadKey`). Depuis MP-03, il porte aussi `LiveGatewayTransports` (les clients NetCord derrière le
   décorateur, `IProbeGatewayTransports`) et `RawClientSocket` (le `ClientWebSocket`, `IRawSocket`), construits **après** la garde, une seule fois ;
   `BotToken`, `RestRequestHandler`, `UncompressedGatewayCompression` et `ZLibGatewayCompression` n'y sont nommés qu'ici (le test d'architecture le lit). Chacune de ses trois entrées
   (`LiveConfigurationStore.Load`, `.Save`, `LiveSession.OpenAsync`) appelle d'abord
   `SessionGuard.Require` : refus (code de sortie 2) si l'entrée standard est redirigée ou si
   `OPENCODE_SESSION_ID` est défini. Le test d'architecture (lecture des sources,
   `LiveSessionIsolationTests`) le garantit ; ne l'affaiblis jamais. `LiveSession` et
   `LiveConfigurationStore` ne sont nommés que dans ce fichier et dans `Program.cs`, jamais dans
   les tests.
3. **Ligne de commande stricte** : `list`, `plan` et `report` refusent tout argument inconnu ou
   en trop (une permission `-- plan *` laisse passer n'importe quelle suite : `plan UR-004 run
   UR-005` est refusé par l'outil, test à l'appui). Les noms de commande sont comparés **en
   tenant compte de la casse** : `Run`, `DOCTOR` sont rejetés.
4. **Tests hors ligne** : transport injecté ; aucune source de configuration, aucun transport
   réel dans `tests/Enx.NetCord.Testing.Probe.Tests/`.
5. **Cibles** : routes et corps n'ont que des `Ref` (aucun ID littéral) ; hôte figé
   (`https://discord.com/api/v10/`, `gateway.discord.gg` ou `resume_gateway_url` reçu) ; guildes
   de la liste blanche ; refus si le bot est membre d'une guilde hors liste (et arrêt sur un
   `GUILD_CREATE` hors liste) ; bans et expulsions seulement sur `Users:*`, jamais l'opérateur ;
   messages privés seulement aux comptes `Users:*`.
6. **Journal** : en-têtes par liste d'inclusion (§ 5), `Authorization` jamais écrit (`auth` dit
   `bot`/`second-bot`/`none`) ; frame d'une guilde tierce journalisée sans `d`
   (`"dropped": "foreign-guild"`) ; fichiers et images base64 remplacés par type et taille.
   **Données personnelles des comptes** : le JSONL reste complet (il ne se copie pas), mais le résumé
   `.md` (`SummaryWriter`) et la console (`RunCommand.Say`) passent par `Journal/UserScrubber.cs`.
   Un objet utilisateur, reconnu par sa forme (`id` et `username`, chaînes), où qu'il soit
   (`recipients[]`, `author`, `member.user`, `owner`, y compris cité dans le texte d'une raison ou
   d'un « observé »), y est remplacé par son **alias seul** (`$Operator`, `$Second`, `$BOT`) ou,
   pour un compte que la configuration ne nomme pas, par `{user#n}` dans l'ordre de première
   apparition. Pas de forme réduite : ni `username`, ni `global_name`, `avatar`, `banner`, `clan`,
   `primary_guild`, `avatar_decoration_data`, `collectibles`, `display_name_styles` n'est comparé par
   un point, et une liste de champs à retirer vieillirait avec Discord. L'analyse compare toujours
   la forme du salon (`type`, `name` absent, `recipients` en alias). Tout nouveau chemin qui écrit
   un corps dans un fichier ou un terminal à copier passe par ce nettoyage ; un scénario qui
   observe un utilisateur (`Observe`) n'a rien d'autre à faire.
   **Compléments du nettoyage** : un **membre sans son `user`** (`joined_at` + `roles`, ex.
   `resolved.members`, `MESSAGE_CREATE.member`) devient `{member of $alias}` quand sa clé ou un
   `author`/`user`/`user_id` voisin dit à qui il est, `{member#n}` sinon ; un membre qui garde son
   `user` perd `nick`, `avatar`, `banner`, `avatar_decoration_data`. Une **présence** (`user.id` +
   `status`/`activities`, ex. `presences[]`, `PRESENCE_UPDATE`) devient `{presence of $alias}`. Le
   même ID d'un compte non nommé, en clair ailleurs (`recipient_id`, `user_id`, clé de `resolved`),
   lit le même `{user#n}` dans le résumé. Un corps de plus de 256 Kio est tronqué et son `head` coupé
   avant le premier objet imbriqué laissé ouvert (`BodySanitizer.Head`).
   **Limites à connaître** : (a) la console a son propre nettoyeur : son `{user#n}` n'est pas numéroté
   comme celui du résumé (l'alias nommé est le même) ; (b) une attente qui compare un objet utilisateur
   entier s'affiche `"$Operator" instead of "$Operator"` : **comparer des scalaires** (`recipients[0].id`,
   `author.id`) ; (c) le JSONL contient tout, profils compris : voir la recette d'analyse (étapes 1 et 5) ;
   (d) `{member#n}` numérote des apparitions, pas des membres : un même membre isolé (sans clé ni voisin
   qui le relie à un compte) vu deux fois reçoit deux numéros ; (e) une présence est reconnue **avant** un
   utilisateur : un objet qui porte `user.id` et un `status` en chaîne s'affiche `{presence of …}`.
7. **Masquage** : registre (inscription **avant** l'écriture de l'entrée), balayage littéral,
   puis fusible sur la forme des jetons :
   - bot : `[A-Za-z0-9_-]{23,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{27,}` (bornes **basses** : un
     segment plus long reste attrapé ; 1ᵉʳ segment = base64 de l'ID, 2ᵉ = horodatage, 3ᵉ =
     signature) ;
   - interaction : préfixe `aW50ZXJhY3Rpb246` (base64 de `interaction:`) ;
   - webhook : `webhooks/<id>/<jeton>` dans une URL ou un chemin, sauf jeton déjà remplacé par
     `<redacted:…>`.
   Faux positifs à couvrir par des tests : `1.0.0` (`tool_version`), chemins pointés
   (`errors.rate_limit_per_user._errors`), placeholders `<redacted:…>`, noms .NET pointés des traces de pile
   (`IWebSocketConnectionProvider.ConnectAsync.…`, dans `netcord.log` ou une exception). Précision de la forme
   « trois segments » de l'ADR § 5, issue de la relecture de MP-ADR-15. Un jeton altéré ne
   s'obtient que par `SecretRef.Altered()`.
   **Parade contre trois identifiants .NET longs** (`IWebSocketConnectionProvider.ConnectAsync.MoveNextHelperAsyncStateMachine`
   a la forme brute d'un jeton de bot) : la forme du jeton de bot ne compte comme une fuite que si
   (a) **un suffixe** du 1ᵉʳ segment, d'au moins 23 caractères et lu depuis son propre début par
   groupes entiers de quatre caractères, se décode en base64url vers des chiffres ASCII seulement
   (`Redactor.AnySuffixDecodesToDigits` : le motif peut avoir avalé des lettres qui précèdent le
   vrai jeton, `"x" + jeton`, et décalé l'alignement base64 ; un ID comme `100000000000000000`
   s'encode en lettres seules), ou (b) l'un des trois segments contient un caractère hors
   `[A-Za-z]`. Le 1ᵉʳ segment d'un vrai jeton est le base64 de l'ID décimal du bot et est un
   suffixe de ce qui précède le premier point : (a) l'attrape quel que soit le préfixe de lettres.
   Un nom .NET fait de seules lettres, dont aucun suffixe ne décode en chiffres, est écarté. Un
   identifiant .NET qui contient un chiffre (`…StateMachine2`) reste un faux positif : le fusible
   l'arrête, ce qui est le sens sûr (`RedactionTests`). Le même contrôle (`TryFindLeak`) sert à
   refuser une **valeur** de configuration qui a la forme d'un jeton, et la saisie de `configure`.
8. **Nettoyage** inscrit à la création de chaque ressource `probe-…`, déroulé dans un `finally`.
9. **Confirmation** : `run` affiche bot, guildes et coûts ; pour un scénario destructeur, à
   quota, à effet d'application ou à attente de plus de 2 min, l'accord consiste à taper l'ID
   du scénario. Aucune option ne la saute.
10. **Débit** : séquentiel, 429 respectés (trois reprises), budget de 100 réponses
    401/403/429, arrêt sur un 401 inattendu, budget d'`IDENTIFY` (plan + 50 restants requis,
    arrêt à plan + 10).
11. **Dépendances** : `NetCord` et `Microsoft.Extensions.Configuration{,.UserSecrets,.EnvironmentVariables}`,
    rien d'autre.

## Recette : écrire un scénario (`/probe/write UR-NNN`)

1. Lis le point dans `docs/user-review.md` : **Hypothèse**, **Procédure**, **Résultat attendu**,
   **Si différent**. Le texte du point est la spécification.
2. Crée `Scenarios/UrNNN<Sujet>.cs` et inscris-le au catalogue (à la main, pas de réflexion).
3. Une étape par numéro de la procédure (`"1"`, `"1.a"`, `"1.b"`) ; `Connect`/`Disconnect`
   suffixés (`"2.connect"`, `"A.connect"`).
4. `$CH1`/`$M` → salon et message temporaires de `$G1` (substitution générale, pas un écart).
   `$G2`/`$CH2` ne se substituent pas. Tout autre écart à la procédure : `Deviation("…")`.
5. Attendu **en données** : statut, `code`, chemins `errors.…`, valeurs par chemin ; dispatchs
   attendus et interdits dans une fenêtre ; alternatives nommées (`.Or("…", …)`) pour chaque
   « alternative » ou « fauxcord : … » du point ; `Observe(...)` pour les « noter / copier ».
6. Étape infaisable (jeton utilisateur, OAuth2, action hors Discord) : `NotAutomated("raison")`,
   jamais omise.
7. Coûts : déclare quotas (`Cost.Quota`) et actions destructrices (`Cost.Destructive`) ; le
   reste est déduit (gestes, attentes, `IDENTIFY`).
8. Gestes humains : consigne en anglais, fait observable sur un handle désigné (`.On(handle)`)
   ou le seul connecté.
9. `dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-NNN` : relis la sortie
   (pas d'erreur de plan, coûts justes, nettoyage complet), joins-la au rapport.
10. Liste dans « Points utilisateur » les prérequis nouveaux (compte, guilde, intent à activer).

## Recette : analyser un journal (`/probe/analyze UR-NNN <chemin>`)

1. Lis d'abord le résumé `.md` (nettoyé des profils de comptes). Le `.jsonl` est **complet, profils
   compris** : ne l'interroge que par des **chemins précis** comparés ou relevés
   (`jq 'select(.kind=="rest" and .step=="4.a") | .response_body.type'`, `rg '"step":"4.b"' | jq .status`),
   jamais un corps ou un objet entier (`.response_body`, `.d`, `.recipients`, `.` seul), jamais `cat`, `head`
   ou `rg` qui rend une ligne entière de `rest`/`frame` (chemin absolu fourni ; les journaux sont dans
   `probe-logs/` du checkout principal, ignorés par git).
2. Vérifie que `plan_hash` de `run.start` égale celui de `plan UR-NNN` au commit courant ;
   sinon, signale que le scénario a changé depuis l'exécution.
3. Pour chaque étape : attendu, observé, verdict ; pour un `mismatch`, cite l'alternative
   reconnue et la preuve (`seq`) ; pour un `inconclusive`, la raison et s'il faut relancer
   (`--steps`).
4. Rapproche chaque écart du « Si différent » du point et des lignes de parité notées
   « à confirmer (UR-NNN) ».
5. **Jamais d'ID brut** dans le rapport : alias seulement. **Jamais de champ de profil d'un compte**
   (`username`, `global_name`, `avatar`, `banner`, `nick`, `clan`, statut ou activité d'une présence…) :
   alias seulement, comme pour les IDs (règle 6 de sûreté). Si le journal contient un jeton en
   clair (le fusible aurait dû l'arrêter), signale-le en tête **sans le recopier** (fichier,
   `seq`) : défaut de masquage à corriger et jeton à régénérer.

### Format du rapport d'analyse

```markdown
## UR-NNN — <titre>

- **Exécution** : <date UTC>, outil <version> (<commit>), plan_hash <ok | différent>
- **Réponse proposée** (à coller dans le point, format imposé par `docs/user-review.md`) :
  > Observé le AAAA-MM-JJ (sonde) : 1 ⇒ <observé> (conforme) ; 2 ⇒ <observé> (différent : …) ; …
- **Écarts** : <étape> — attendu <…>, observé <…> → à changer : <fichier/règle du fake>, <test>
- **Parité** : <ligne> : note « à confirmer (UR-NNN) » à retirer | à remplacer par « … »
- **À relancer** : `run UR-NNN --steps 3,5` — <raison>
- **Tâches à créer** : <ID proposé> — <contenu> — <agent> — <dépendances>
- **Statut proposé du point** : Traité | reste Ouvert (<pourquoi>)
```

## Socle (MP-01A)

### Dossiers et noms réels

```text
tools/Enx.NetCord.Testing.Probe/        tout `internal`, TreatWarningsAsErrors, UserSecretsId fixe
  Program.cs                            composition ; seul fichier, avec Live/, à nommer LiveSession
  Cli/         CommandLine (stricte) · ProbeApp (dispatch, codes de sortie) · ProbeServices
               (IProbeConsole, IProbeSession, IConfigurationStore, ProbeRefusalException)
  Commands/    OfflineCommands (list, plan, report) · RunCommand · DoctorCommand · SweepCommand ·
               ConfigureCommand · Preflight (users/@me, applications/@me, users/@me/guilds)
  Configuration/ ProbeConfiguration (IDs, liste blanche, refus d'une clé *Token*)
  Execution/   ScenarioRunner · RunState + RequestFactory · ExpectationEvaluator · JsonPath · GatewaySession
               (les étapes Gateway) · GatewayEvaluators (DispatchEvaluator, FrameEvaluator)
  Gateways/    (MP-03) GatewayRuntime (journal, gardes, budget et espacement des IDENTIFY, hôtes) + IdentifyPacer (MP-03C,
               l'instant du dernier IDENTIFY, partagé par les scénarios d'un lancement) ·
               GatewayTransports (IProbeGatewayTransports, IRawSocket, IGatewayClientHandle) · HandleCapture
               (ce qu'une poignée a envoyé et reçu) · CapturingWebSocket (le décorateur du provider de NetCord et
               le décorateur de compression de repli) · RawGatewayConnection (voie brute, heartbeat) ·
               GatewayFrames (GatewayFrame, vie privée des payloads, entrées `gateway.*`) · NetCordGuards
               (journal `netcord.log`, REST refusé des clients NetCord)
  Journal/     Redactor (registre, balayage, fusible) · JournalWriter (+ BufferedJournal, NullJournal) ·
               BodySanitizer · SummaryWriter · UserScrubber (profils de comptes → alias) · LogLocator
  Live/        LiveSession.cs (SEUL fichier qui nomme les transports réels et les sources de
               configuration) · SessionGuard.cs (décision pure, testable)
  Model/       Ref · SecretRef · ProbeRoute · ProbeJson · ScenarioBuilder + StepBuilder · Expectations
               (Expect, Json, RestExpectation) · Cost · ProbePlan · Verdict · GatewayModel (GatewayHandle,
               RawGatewayHandle, Dispatch, Frames, Frame, RawExchangeBuilder) · GatewayScope · Series (RefList)
  Plan/        PlanRenderer (rendu + plan_hash) · CostAnalyzer
  Rest/        ProbeHttpHandler (le DelegatingHandler unique) · HandlerRestTransport ·
               TargetPolicy · RestRuntime (+ ProbeCredentials, InvalidResponseBudget) · RestTypes
  Scenarios/   IProbeScenario · ScenarioCatalog (à la main) · UrNNN<Sujet>.cs
tests/Enx.NetCord.Testing.Probe.Tests/ xUnit v3, `using Xunit` global, TestSupport.cs (Ids, FakeTokens,
               MemoryJournal, ScriptedTransport, StubHandler, VirtualTime, ScriptedConsole, FakeSession) ;
               GatewayTestSupport.cs (Wire, ScriptedWebSocketConnection, ScriptedGatewayClient, ScriptedRawSocket,
               ScriptedGatewayTransports, VirtualTimeTask.CompleteRealAsync) · GatewayFixture.cs
```

Le transport REST est derrière `IProbeRestTransport`. Le chemin réel est
`HandlerRestTransport(HttpMessageInvoker)` → `ProbeHttpHandler` (hôte figé
`https://discord.com/api/v10/`, `TargetPolicy`, jeton ajouté **ici** seulement, un `rest` entrée par
tentative, 429 attendu par `TimeProvider`, `X-RateLimit-Remaining: 0` ⇒ attente du `Reset-After`, 250 ms
entre deux requêtes, un 401 inattendu ou le budget de 100 réponses invalides ⇒ `ProbeAbortException`).
Les tests passent `HttpMessageInvoker` + `StubHandler` : ils ne nomment jamais `HttpClient`.

### Déclarer un scénario (API réelle)

`IProbeScenario.Describe(ScenarioBuilder)` : `Guild("G1")`, `Channel("CH2")`, `User("Operator")`,
`Application`, `Bot`, `Unknown` (l'ID `1`) donnent des `Ref` ; `TempTextChannel(guild, "ur004", replaces: "CH1")`
crée le salon `probe-ur004-<run>` avant l'étape 1 et inscrit sa suppression (la substitution générale
s'affiche `replaces $CH1 -> {channel}`) ; `Costs(Cost.Quota(…), Cost.Destructive(…))` ; `Deviation("…")` ;
`Step("1.a", "titre")` rend un `StepBuilder`, un seul déclencheur parmi `Rest(method, $"/route/{ref}", auth)`,
`Wait(duration, reason)`, `NotAutomated(reason)`, et depuis MP-03 `Connect(handle)`, `Disconnect(handle)`, `Raw(connexion, e => …)`
(section « Ajouts de MP-03 », plus bas : un scénario Gateway lit les dispatchs par `ExpectDispatches`).

Autour de `Rest` : `Json($$"""{…}""")` (un `Ref` y devient une chaîne JSON entre guillemets, jamais de
`SecretRef`), `Query`, `Header` (seulement `X-Audit-Log-Reason`, `X-Discord-Locale`, `Accept-Language`),
`KeepAllowedMentions()` (sinon `allowed_mentions: {"parse": []}` est ajouté aux messages),
`Cleanup(method, $"/route/{ref}")` (requête de nettoyage inscrite quand l'étape a réussi et que ses
captures sont connues, déroulée avec les ressources temporaires, à l'envers, dans le `finally` ; la route
peut utiliser le `Ref` capturé par la même étape ; `plan` l'affiche `cleanup … (once 4.a succeeded)`),
`Capture("id", out var dm)` (nom du `Ref` = nom de la variable), `CaptureSecret("token", "interaction-token", out var t)`,
`Observe(nom, "chemin.pointé[0]")` (`$` = tout le corps), `Expect(…)`.
Deux ajouts de MP-UR004B :
- `RawBody("{")` : corps envoyé **tel quel**, sans JSON (le plan l'affiche `raw "{"`) ; ni `Ref`, ni `<run>`,
  ni `allowed_mentions` ajouté ; erreur de plan avec `Json(…)`, hors `Rest`, ou avec un ID littéral (15 chiffres).
- `CaptureIfCreated("id", out var created)` : comme `Capture`, mais un refus (non 2xx), qui est le résultat
  **attendu** d'une étape de création invalide, n'est ni une capture ratée ni un `inconclusive`. Avec
  `.Cleanup(HttpMethod.Delete, $"/channels/{created}")`, si Discord crée quand même la ressource, elle est
  supprimée à la fin (et l'étape est un `mismatch` qui nomme l'alternative « created »). Le plan l'affiche
  `capture id -> {created} (only if created)`. Pour une étape qui doit réussir, garder `Capture`.

Attendus : `Expect.Status(400).Code(50035).FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN", "message exact")`
(`FieldErrorPresent(path)` : n'importe quelle erreur sur le champ), `.WithBody("type", Json.Is(1))`
(`Json.Is(long|string|bool|Ref)`, `Json.Null`, `Json.Present`, `Json.Absent`, `Json.AbsentOrNull`),
`.Or("structure checked first", Expect.Status(400).Code(50035))` (une alternative reconnue reste un
`mismatch`, citée ; `WithBody("errors.type", Json.Absent)` attend l'**absence** d'une erreur sur un champ). Verdict d'étape = le pire de ses attentes : mismatch > inconclusive > match > observed.

Exemple complet, REST pur, UR-004 (`Scenarios/Ur004PatchChannel.cs`, extrait des étapes 1.a, 2.b, 3.b, 4) :

```csharp
internal sealed class Ur004PatchChannel : IProbeScenario
{
    public string Id => "UR-004";
    public string Title => "PATCH /channels/{channel_id}: messages and order of errors";

    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var ch2 = scenario.Channel("CH2");
        var operatorUser = scenario.User("Operator");
        var channel = scenario.TempTextChannel(g1, "ur004", replaces: "CH1");   // $CH1 of the procedure

        scenario.Step("1.a", "rate_limit_per_user below the minimum")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0."));

        scenario.Step("2.b", "unknown parent")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"parent_id": {{scenario.Unknown}} }""")                 // rendered {"parent_id":"1"}
            .Expect(Expect.Status(400).Code(50035).FieldError("parent_id", "CHANNEL_PARENT_INVALID"))
            .Observe("parent error message", "errors.parent_id._errors[0].message");

        scenario.Step("3.b", "structural error on a channel of a guild without the bot")
            .Rest(HttpMethod.Patch, $"/channels/{ch2}")                         // $CH2 is not substituted
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(403).Code(50001).Or("structure checked first", Expect.Status(400).Code(50035)));

        scenario.Step("4.a", "open a 1:1 DM with the operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            .Expect(Expect.Status(200).WithBody("type", Json.Is(1)));

        scenario.Step("4.b", "PATCH the name of the DM")
            .Rest(HttpMethod.Patch, $"/channels/{dm}")
            .Json($$"""{"name": "x"}""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(dm)).WithBody("name", Json.AbsentOrNull));
    }
}
```

Le scénario complet a **52 étapes** (MP-UR004C) : 1.a à 5 (la procédure du point, tranchée le 2026-12-03) puis 6 à
13, les questions restées ouvertes ou nées des deux exécutions ; `plan UR-004` en donne le rendu et le `plan_hash`
(requiert aussi `ApplicationId`, déjà obligatoire pour l'outil : 10.c lit les commandes de l'application).
**Convention** : depuis que le fake suit l'observé, l'attendu d'une étape est ce que **fait le fake** ; ce que
Discord a répondu d'autre et qui reste plausible est une alternative nommée (`guild with NEWS`, `structure checked
first`, `… (the fake before PAR-ERR-03G)` pour l'ancienne réponse du fake…).
**Résultat attendu d'un run complet** : dans une `$G1` sans `NEWS` (le cas observé, UR-065), le fake aligné
(PAR-ERR-03F, PAR-ERR-03G) rend `(0,)` et le run donne d'avance **aucun `mismatch` connu** et **1 `inconclusive`**
(12.c). Tout `mismatch` est donc une information : une alternative nommée dit ce que Discord a fait à la place de
l'hypothèse du fake, un `mismatch` sans alternative est une réponse que personne n'avait prévue. Dans une guilde
**avec** `NEWS` (non testée), 2.a, 7.d, 7.e et 13.a donneraient l'alternative « guild with NEWS » (4 `mismatch`
nommés) et 13.b ramènerait le salon au type 0.
Une étape qui ne peut jamais être automatisée (12.c, `icon` d'un group DM : un bot n'en crée pas sans OAuth2)
reste dans le plan en `NotAutomated`, donc un run complet compte toujours **un** `inconclusive`. Le DM de 4.a
est **fermé** au nettoyage (`DELETE /channels/{dm}` : un DM ne se supprime pas, il quitte la liste et ses
messages restent) ; le salon vocal de 11.a et les créations de 12.a, 12.b et 12.d à 12.g (seulement si Discord
les a créées) sont supprimés aussi, à l'envers, avant le salon temporaire ; si une fermeture échoue, le geste
manuel est écrit dans le journal et le résumé. E13 (`X-RateLimit-Remaining` aux étapes 404/403) n'a pas d'étape :
les `rest` du JSONL portent déjà `response_headers` (`X-RateLimit-*`), l'analyse les relit.

**Ajouts de MP-UR004C** (aucun changement du langage, seulement des étapes ; hypothèses de PAR-ERR-03F et 03G) :
- 6.a, 6.d à 6.i : les booléens du corps (`1` ⇒ `true` observé, `0` ⇒ `false`, `2`/`-1`/`1.0`/`1.5`/`"true"` refusés
  `BOOLEAN_TYPE_CONVERT`) ; 6.j : une erreur de conversion hors `type` coupe-t-elle la validation (E17) ?
- 7.a à 7.k : `type` hors énumération ⇒ `ENUM_TYPE_COERCE` seul (observé pour 99) ; chaîne non numérique, 21 et 6 (hors
  énumération des docs), 1 et 11 (dans l'énumération : refus de phase 2 `(0,)`), puis les chaînes `"0"`, `"00"`
  (acceptées), `"+0"`, `" 0"` (refusées) : hypothèses de `TryReadChannelType` (E14). Le corps `1.0` part tel quel
  (`JsonNode` conserve le texte du nombre, un test le fixe).
- 10, 10.b, 10.c : la requête booléenne invalide sur trois routes (`GET /guilds/{id}?with_counts`, `GET /users/@me/guilds
  ?with_counts`, `GET /applications/{app}/commands?with_localizations`) : `BOOLEAN_TYPE_CONVERT` observé pour la première,
  extrapolé aux deux autres.
- 11.b à 11.f (salon vocal temporaire) : `CHANNEL_TYPE_CHANGE_INVALID` seul ou réuni au nom vide (11.c, phase du refus),
  son propre type accepté (11.d), 13 refusé (11.e), `video_quality_mode` hors énumération (11.f : `BASE_TYPE_CHOICES (1, 2)`).
- 12.b, 12.d à 12.g : création d'un type 14 ⇒ `50024` sans `errors` (observé), 99 ⇒ `ENUM_TYPE_COERCE`, 99 et nom vide
  ⇒ `type` seul, nom vide et 14 ⇒ forme avant `50024` (E16), type 1 ⇒ `50024` ; chacune est `CaptureIfCreated` avec
  son nettoyage et un nom `probe-ur004-…-<run>`.

### Ajouts de MP-01B (UR-011, UR-014)

Trois ajouts au langage, et la façon de traiter une précondition que le bot ne crée pas seul.
- **Corps tableau** : `JsonPath` accepte un index de tête (`[0].id`, `[5]`, `[0].author.id`), pour `GET …/messages` et
  `GET …/reactions/{emoji}` qui répondent un tableau racine ; `Capture("[0].id", out var x)` fonctionne. Un index de tête sur un
  corps objet est « absent » (jamais une erreur) ; `Json.Absent` sur `[0]` dit « liste vide ».
- **Identifiant dans la requête** : `Query("around", m4)` prend un `Ref` (jamais un ID littéral, qui reste refusé) ; il est
  résolu à l'exécution, envoyé **après** les `Query(nom, "texte")`, et affiché `?limit=5&around={m4}` par `plan`. Un `Ref`
  capturé par une étape suivante est une erreur de plan.
- **Corps trop long** : `Json(ProbeJson.FromLiteral(unJsonObject.ToJsonString()))` (le gestionnaire interpolé n'accepte pas de
  chaîne en trou). `plan` abrège toute suite de 64 caractères identiques ou plus en `<'d' x 4096>` (`PlanRenderer.Abbreviate`) :
  la longueur reste dans le rendu, donc dans l'empreinte.
- **Route avec un segment encodé** (emoji `%F0%9F%91%8D`) : `ProbeRoute.From("/channels/", ch, "/messages/", m, "/reactions/",
  Uri.EscapeDataString(emoji), "/@me")`, car un trou d'une route interpolée n'accepte que des `Ref`. Un emoji personnalisé
  inexistant s'écrit `wave:{scenario.Unknown}` (le trou suit un littéral) : l'ID `1`.
- **Étapes `0.x`** : ce que la procédure suppose (« un DM où l'opérateur a écrit », « un message `$M` du bot ») s'écrit en
  étapes `0.a`, `0.b`… avant l'étape 1, avec ses `Capture`/`Cleanup` ; elles ne sont pas un écart. **`--steps 3` ne les lance
  pas** : un relancement partiel doit les inclure (`--steps 0,3`), sinon les étapes qui en dépendent sont `inconclusive`.
- **Précondition qu'on ne peut pas créer** (message d'un tiers, salon forum/media/annonces d'une guilde Community) : pas de clé de
  configuration facultative (une clé de `requires` absente fait refuser tout le run). L'étape qui la lit est une capture
  (`Capture` ou `CaptureIfCreated`) ; si elle échoue, les étapes qui en dépendent sont `inconclusive` d'elles-mêmes
  (`UnresolvedException`). Pour une création refusée dans une guilde non Community, l'alternative nommée
  `guild without the Community feature` (un `mismatch` connu, pas une régression). Une précondition vérifiable
  (`0.b` : le message du haut du DM est de `$Operator`) est une attente : si elle est fausse, c'est `0.b` qui est en `mismatch`.
- Un message trop ancien (> 14 jours) ne se crée pas : le scénario envoie le snowflake `1` (un ID de 2015 qui ne nomme aucun
  message) et le dit dans un `Deviation`.

**Résultat attendu d'un run complet d'UR-011** (guilde `$G1` sans Community, DM où `$Operator` a écrit en dernier) : 4.c est
`inconclusive` (pièce jointe : multipart, MP-04) ; 9.b, 9.c et 9.d sont 3 `mismatch` connus (alternative « guild without the
Community feature ») et 9.f, 9.g, 9.i, 9.k, 9.l, 9.m sont `inconclusive` (leurs salons n'existent pas). Dans une guilde Community, seul 4.c
est `inconclusive`. **UR-014** : aucune étape non automatisée ; tout `mismatch` est à analyser (les alternatives nommées disent ce que
le point imaginait). Point d'attention du point UR-014 : son résultat attendu écrit `400 10014` pour les étapes 7 et 8, alors que le
fake et son hypothèse 1 disent `404 10014` ; le scénario attend 404 et nomme 400 en alternative.

**Attendus d'ordre qui ne sont pas encore le fake.** Les routes de messages et de réactions n'ont pas de `RouteScope` avant
PAR-ERR-03C/03D : le fake valide le corps (ou le chemin) avant de chercher le salon. Pour cinq étapes, l'attendu principal est la
cible de l'amendement 05C et l'alternative nommée `<libellé> (current fake, before PAR-ERR-03C)`
(`ScenarioLabels.CurrentFake`) est ce que le fake répond **aujourd'hui** :

| Étape | Attendu principal (05C) | Alternative « current fake » |
| --- | --- | --- |
| UR-011 5 | 404 `10003` (E1) | 400 `50006` |
| UR-011 10.a | 403 `50001` (E1) | 400 `50006` |
| UR-011 10.b | 404 `10003` (E4, query) | 400 `50035` |
| UR-014 7 | 404 `10003` (E1) | 404 `10014` |
| UR-014 8.b | 404 `10003` (E7) | 400 `50035` |

Lecture à l'analyse : un `match` sur l'attendu principal ⇒ l'extrapolation est confirmée et PAR-ERR-03C/D **doit changer le fake** ;
un résultat égal à l'alternative « current fake » ⇒ l'extrapolation E1/E4/E7 est fausse et le fake actuel est juste (corriger
l'amendement 05C, pas le fake). Ces étapes sont donc des `mismatch` nommés tant que le fake n'est pas changé : attendu, pas une
régression. Une fois PAR-ERR-03C/D livrés, retirer le suffixe (l'alternative redevient un cas ordinaire).

### Attentes et tests qui ne bloquent jamais (MP-TEST-02)

Un blocage intermittent de `dotnet test` (1 lancement sur 8 en Release) venait d'un **réveil perdu** : `GatewaySession` testait sa
condition (« `READY` reçu ? ») puis lisait `capture.Version` pour s'endormir ; un `READY` arrivé entre les deux était manqué, et sur
l'horloge virtuelle des tests `run` (qui ne bouge pas) l'attente ne finissait jamais. Dans l'outil réel, la même faille coûtait
jusqu'à la durée du délai (30 s) à chaque occurrence. Règles qui en découlent :

- **Une attente sur une capture passe par `HandleCapture.WaitUntilAsync(condition, délai, jeton)`**, qui lit la version **avant** d'évaluer
  la condition. Jamais `while (!condition) await WaitForChangeAsync(capture.Version, …)` : la version se lit avant la condition, pas au
  moment d'attendre. `WaitForChangeAsync(version, …)` ne s'appelle qu'avec une version lue avant la lecture de l'état (`CollectWindowAsync`).
- **Tout test qui ne fait pas avancer l'horloge virtuelle** (`ProbeApp.RunAsync` avec `TestServices.Create`, sans `CompleteRealAsync`) porte
  `[Fact(Timeout = …)]` : le délai de garde est réel, il fait **échouer** le test au lieu de bloquer l'hôte. Une attente qui ne dépend que
  de la mise à jour de la capture ne doit pas avoir besoin du temps virtuel pour finir.
- **Le délai de garde reste sous le seuil de blocage de la CI** (`--blame-hang-timeout 60s`) : 30 s au plus (`GatewayWaitTests`,
  `GatewayRunCommandTests`). À 60 s, le collecteur tuerait l'hôte avant l'échec propre du test.
- **Un arrêt de la run réveille les attentes** : `GatewayRuntime.Fail` appelle les rappels que chaque `HandleCapture` y a inscrits
  (`OnFail`), et un `IDENTIFY` refusé par le budget notifie sa capture. Tout nouveau chemin qui pose `_failure` ou qui change ce qu'une condition
  d'attente lit doit réveiller les captures (`Fail`, ou `Notify`), sinon l'arrêt attend le délai de l'attente (30 s en réel).
- Le test d'architecture (`LiveSessionIsolationTests`) limite `WaitForChangeAsync(` à `WaitUntilAsync` et `CollectWindowAsync`.
- Le défaut se teste **de façon déterministe**, pas par la charge : la condition de `WaitUntilAsync` déclenche elle-même le changement
  (`capture.OnClose(…)`) au premier appel et rend `false` (`GatewayWaitTests`). Un test de contrainte avec 16 clients concurrents n'a jamais
  reproduit la course (fenêtre de quelques instructions) : n'en écris pas à la place.
- **Horodatages d'un test à horloge virtuelle** : `VirtualTimeTask.CompleteRealAsync` avance de 250 ms depuis un autre fil. Deux horodatages pris
  à deux instants d'une même action peuvent dériver d'un pas : une borne mesurée sur des entrées du journal (`at`) admet un pas de tolérance
  (voir `Identify_TwoOfThem_AreSpacedByFiveAndAHalfSecondsAndTheWaitIsJournaled`, qui échouait par intermittence avec une borne exacte).
- **Délai de garde, jamais de `Skip`** ; pas de délai réel pour faire passer un test.

### Commandes de test et de relecture

```bash
dotnet build -c Release                                    # sans warning, toute la solution
dotnet test tests/Enx.NetCord.Testing.Probe.Tests          # hors ligne, aucun transport réel
dotnet test --filter "FullyQualifiedName~Architecture"     # le test de la fabrique unique
dotnet format --verify-no-changes
dotnet run --project tools/Enx.NetCord.Testing.Probe -- list
dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-004 [--steps 1,3]
dotnet run --project tools/Enx.NetCord.Testing.Probe -- report <journal.jsonl>   # régénère le .md à côté
```

`plan` n'ouvre ni configuration ni jeton ; `--steps` filtre l'affichage mais le `plan_hash` est celui du
plan entier (celui du journal). Jamais `run`, `sweep`, `doctor`, `configure`.

### Journal : entrées en plus de l'ADR

`resource` (`alias`, `id`, `created`) : une ressource temporaire ou une capture, utilisée par le résumé pour
remplacer les IDs par des alias ; `setup` (`resource`, `resource_kind`, `outcome`, `reason`) ; `expectation`
porte aussi `expected_text` / `observed_text` (une ligne, pour le résumé) ; `observation` porte `path`.
Un champ de `fields` ne peut pas s'appeler `seq`, `at`, `kind` ni `step` (réservés, `ArgumentException`).
Avec `ScenarioRunner`, un 429 attendu (`Expect.Status(429)` en attente principale) n'est jamais rejoué.

### Pièges

- **Chaînes brutes interpolées** : `$$"""{"a": {{x}}}"""` ne compile pas (CS9007, une suite de `}` en
  contenu doit être plus courte que le nombre de `$`) : écrire `{{x}} }` avec une espace. Pour un JSON dense
  en tests, construire un `JsonObject`.
- **Nettoyage toujours déroulé** : `ScenarioRunner.RunAsync` déroule le registre dans un `finally`, quelle
  que soit l'exception (journal, `Redactor`, JSON, bug) ; l'exception devient `aborted` (code de sortie 1,
  `ProbeApp` attrape aussi le reste). La suppression est inscrite **avant** toute écriture au journal. Si la
  création est coupée après le départ de la requête (l'ID est perdu), la ressource apparaît dans `leftovers`
  avec le geste « run `sweep` ».
- **Délai par tentative** : `HttpClient.Timeout` est infini ; chaque tentative a son délai
  (`RestRuntime.AttemptTimeout`, 30 s, sur le `TimeProvider`), hors attentes de 429, de bucket et de pacing.
  Un dépassement est un échec réseau (`inconclusive`), jamais rejoué.
- **ID littéral interdit dans un corps** : une chaîne ou un nombre de 15 chiffres ou plus dans les parties
  littérales d'un `Json(...)` est une erreur de plan (passe par un `Ref`). Un champ numérique légitime de 15
  chiffres ou plus (masque de permissions) devra être déclaré par un `Ref` ou une exception à créer.
- **Un `Ref` ne se passe jamais en chaîne** : un trou de route n'accepte que `Ref` et `SecretRef` ; un
  segment littéral fait de chiffres (même `1`) est une erreur de plan, `scenario.Unknown` vaut `1`.
- **`UserSecretsId`** fixe (`enx-netcord-testing-probe`) : le fichier est
  `~/.microsoft/usersecrets/enx-netcord-testing-probe/secrets.json`, jamais lu par un agent.
- **Version avec commit** : `ProbeSourceRevision` (cible MSBuild de la `.csproj`) exécute `git rev-parse`
  et ajoute `-dirty` si l'arbre est modifié ; hors dépôt git la version reste `1.0.0`.
- **Tests Gateway** : un test qui attend une frame venue d'un autre fil (socket scripté) avance le temps avec
  `VirtualTimeTask.CompleteRealAsync`, qui laisse une vraie milliseconde entre deux avances ; `VirtualTime.CompleteAsync`
  (`Task.Yield`) dépasserait un délai virtuel avant que le lecteur ait livré la frame. Un test qui joue le serveur le fait par
  `ScriptedWebSocketConnection` / `ScriptedRawSocket` (`Push`, `PushClose`, `WaitForSentAsync`) ; le client NetCord est
  `ScriptedGatewayClient`, qui passe **par le vrai décorateur**. Un nom de lambda `_` seul est un paramètre : pas de `_ =` dedans.
- **Tests** : `FakeTimeProvider` + `VirtualTime.CompleteAsync` pour toute attente (429, pacing, `Wait`) ; les
  IDs de `Ids` et les jetons de `FakeTokens` sont synthétiques ; `ProbeConfiguration.FromPairs` remplace
  toute source de configuration ; ne nomme ni `LiveSession`, ni `HttpClient`, ni `ConfigurationBuilder`
  (le test d'architecture échoue, commentaires et chaînes exceptés).
- **Un secret de route doit être inscrit avant la requête** : `RequestFactory` inscrit les jetons altérés,
  `ScenarioRunner` les secrets capturés, le handler les jetons `token`/`url` de webhook vus dans une
  réponse ; un jeton qui n'entre par aucune de ces trois portes arrête l'exécution par le fusible.
- **Code de sortie** : 0 allée au bout (écarts compris), 1 interrompue (Ctrl+C, budget, 401 inattendu,
  fusible), 2 refus d'une garde, de la ligne de commande ou de la configuration.

### Ajouts de MP-03 (Gateway : UR-002, UR-008, UR-017, UR-039)

**Deux voies, un journal** (ADR 0015 § 3). Voie NetCord : `scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages, shards: 1)`
**déclare** un client ; `Step("0.connect", …).Connect(bot)` le crée (un `GatewayClient`, ou un `ShardedGatewayClient` si `shards > 1`), le
démarre et attend `READY` sur chaque shard, puis les `GUILD_CREATE` des guildes annoncées si l'intent `GUILDS` est demandé ;
`Disconnect(bot)` le ferme (1000) ; un handle encore connecté à la fin est fermé **avant** le nettoyage REST. Un handle ne se connecte
qu'**une fois** : trois passes d'intents = trois handles. Voie brute : `scenario.RawGateway("A", heartbeat)` déclare une connexion ;
`Step(…).Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify(…)).ExpectClose(4004))` fait un échange. Rien de réel ne s'ouvre hors de
`Live/LiveSession.cs` : le décorateur (`CapturingWebSocketConnectionProvider`) **enveloppe** le provider qu'on lui donne et ne le construit jamais.

**Fenêtres de dispatchs** : `.ExpectDispatches(bot, w => w.Scope(channel).InOrder(Dispatch.Named("MESSAGE_UPDATE").Where("pinned", Json.Is(true)),
…).Never("MESSAGE_DELETE").Or("CHANNEL_PINS_UPDATE first", other => other.InOrder(…)))` sur n'importe quelle étape (Rest, Wait, Connect,
`NotAutomated`) :
- la fenêtre **s'ouvre avant le déclencheur** et se ferme après **2 s sans dispatch de sa portée**, **15 s** au plus (`w.Window(quiet, max)`) ;
  elle compte 2 s dans les attentes annoncées ;
- `InOrder` = sous-suite ordonnée (d'autres dispatchs de la portée peuvent s'intercaler) ; `Never` = aucun dispatch qui corresponde ;
  `Where("chemin.de.d", Json.…)` lit le payload `d` ; `Json.Is(unRef)` compare à l'ID résolu (`scenario.Bot` = l'utilisateur du bot) ;
  `.Observing("position")` consigne la valeur dans une `observation` `NOM.chemin` ; `OnShard(n)` ;
- `Scope(ref…)` : un dispatch est de la portée si son `guild_id`, son `channel_id` ou (événements `CHANNEL_*`/`GUILD_*`) son `id` est l'un
  des refs ; une frame d'une guilde ou d'un compte tiers est écartée du journal et jamais comparée ;
- une alternative reconnue reste un `mismatch` qui la nomme ; si une connexion se ferme pendant la fenêtre et que l'attendu n'est pas
  atteint, l'étape est `inconclusive` (ce qui manque a pu être perdu avec elle) ;
- **erreur de plan** (visible dès `plan`) : une fenêtre sur un handle qui n'est pas connecté **à cet endroit du plan**, un `Connect` répété, un
  `Disconnect` d'un handle non connecté, un `Open` d'une connexion brute déjà ouverte, un `Send`/`Expect` sur une connexion non ouverte, un
  `SeqSpec.LastOf` d'une connexion jamais ouverte, une fenêtre sur une étape `Raw`.
- **Étape humaine (MP-04)** : `NotAutomated(…)` peut porter `ExpectDispatches` : le plan l'affiche `(intended: not evaluated until the step is
  automated)`, le runner ne l'évalue pas (`inconclusive`). C'est ainsi que UR-002 garde ses attendus pour MP-04.
- Avec `--steps`, l'étape `0.connect` n'est **pas** lancée si elle n'est pas dans la sélection : `--steps 0,3`, comme pour les étapes `0.x`
  de MP-01B ; sans elle, les fenêtres sont `inconclusive` (« not connected »).

**Voie brute** (`Frames`, `Frame`) : `Frames.Identify(TokenKind.Bot | Invalid, intents: 1, shard: (index, total))` (`intents: null` omet le champ ;
`.With("token", "1")` remplace un champ de `d` par du JSON brut), `Frames.Resume(token, session, SeqSpec.Literal(n) | SeqSpec.LastOf(connexion, +1000))`,
`Frames.Heartbeat(null | SeqSpec)`, `Frames.Op(3, """{…}""")`, `Frames.Text("""{"d":null}""")`. Le jeton du bot n'est **jamais** lu par un scénario : la
frame le décrit (`TokenKind.Bot`), le runner le met à l'envoi (`ProbeCredentials.BotTokenForGateway`), le journal le masque. `TokenKind.Invalid` est une
constante de l'outil, plausible (base64 d'un ID + deux segments), **inscrite au registre avant toute frame**. Attentes : `ExpectOp(n)`, `ExpectDispatch("READY")`,
`ExpectClose(4004)`, `Expect(Frame.Op(9).Where("d", Json.Is(false)).Or("closing 4004", Frame.Close(4004)))`, `Expect(Frame.Quiet(3 s))` (aucune frame,
aucun closing), `Collect("nom", 2 s)` (relevé, sans attente) ; `Capture("d.session_id", out var session)` garde une chaîne de la dernière frame ; `Abort()` coupe
sans closing (la session reste reprenable), `CloseClient(1000)` ferme (1000 et 1001 terminent la session). Un `Capture` suivi du `Resume` qui l'utilise dans le même échange est permis.
**Heartbeat** : pendant un échange, l'outil ne bat pas ; entre deux échanges il bat à 90 % de l'intervalle de `HELLO` (frames `auto: true`) et répond à un op 1 ;
`RawHeartbeat.Manual` ne bat jamais. Une connexion fermée par le serveur entre deux échanges rend l'échange suivant `inconclusive` (code et `seq` du closing). Un délai
d'attente d'une frame est **10 s** : rien reçu ⇒ `inconclusive` (jamais `mismatch`).
**Dispatchs sautés** : un `IDENTIFY` valide demande `GUILDS`, donc un `GUILD_CREATE` par guilde suit le `READY` (et un `RESUME` rejoue des
événements avant `RESUMED`). Une attente (`Expect`) saute, sans les comparer, les dispatchs op 0 qu'elle ne nomme pas, **sauf `READY` et `RESUMED`**
(qui disent quelle session la connexion a : un `READY` attendu à la place de `RESUMED` est un `mismatch`) ; une attente « un dispatch quelconque »
(`Frame.Op(0)`) n'en saute aucun, **hors** une frame dont le payload est écarté du journal (guilde hors liste blanche, message privé d'un tiers : MP-03C, plus bas). Ils restent journalisés (`gateway.frame`), sont listés dans le champ `skipped` de l'`expectation` et dans son `observed_text`
(`(skipped: GUILD_CREATE ×2)`) : à lire à l'analyse, surtout pour `Frame.Quiet`, qui ne regarde ni les dispatchs sautés ni les `op 11` automatiques.
Un `GUILD_CREATE` hors liste blanche arrête la run sur la voie brute comme sur la voie NetCord. `run.end` porte `identify` (envoyés) et `identify_refused`
(coupés par le budget avant de partir).

**Budget d'`IDENTIFY`** (ADR 0015 § 3) : le plan compte `Connect` (shards) + frames `IDENTIFY` des échanges bruts ; `plan` l'affiche dans `costs` (`N IDENTIFY`) ; chaque
`IDENTIFY` annoncé ajoute **5,5 s** d'attente au coût ; `run` lit `GET /gateway/bot` et **refuse** si `session_start_limit.remaining < plan + 50` ; à
l'exécution, dix `IDENTIFY` de plus que le plan arrêtent la run (l'`IDENTIFY` fautif ne part pas). Deux `IDENTIFY` sont espacés de 5,5 s (`gateway.wait`, cause
`identify-spacing`). Un scénario qui envoie beaucoup d'`IDENTIFY` déclare `Cost.Quota("identify", n, "1000 per 24 h…")` (confirmation typée). `run` refuse aussi
(avant toute connexion) un **intent privilégié** que `GET /applications/@me` ne dit pas activé (`GatewayIntents.GuildUsers` ⇒ « Server Members Intent »).

**Gardes** : l'hôte est `wss://gateway.discord.gg` (port par défaut, pas d'utilisateur) ou l'hôte d'un `resume_gateway_url` reçu dans un `READY` de la run, pour les deux
voies (chemin et query libres : `?v=9` d'UR-039) ; un `GUILD_CREATE` d'une guilde hors liste blanche **arrête** la run ; un client NetCord a un `RestClientConfiguration`
dont le handler **refuse** tout (rien ne sort par un `HttpClient` de NetCord). Les journaux n'ont aucun jeton (registre + fusible sur chaque entrée `gateway.*`).

**Séries** : `Step(…).Rest(…).Times(251).CaptureEach("id", out var lot)` envoie la même requête 251 fois et garde chaque ID **créé** (un refus de la dernière itération n'est
pas une capture ratée) ; `.CleanupEach(HttpMethod.Delete, item => ProbeRoute.From("/channels/", item))` inscrit une suppression par élément créé ; `Step(…).ForEach(HttpMethod.Put,
lot, item => ProbeRoute.From(…, item))` envoie une requête par élément d'une liste capturée plus tôt ; `.Expect(…)` vaut pour chaque itération et `.ExpectLast(…)` pour la dernière
(`expect each` / `expect last` dans `plan`). Un `rest` par itération est journalisé ; l'`expectation` de l'étape est **une** entrée : « all N iterations as expected », ou la
première itération qui diffère avec son rang et le nombre de celles qui diffèrent. `Observe` s'applique à chaque itération (`nom[i]`). Pas de `Capture`/`Cleanup` d'une étape de série.

**Ressources** : `TempMessage(channel, "texte")` crée un message du bot (`allowed_mentions` vide ajouté) avant l'étape 1 et inscrit sa suppression (avant celle du salon) ;
`GuildOnShard(shard, of)` désigne la première guilde de la liste blanche **dont le bot est membre** (`GET /users/@me/guilds`) et dont `(id >> 22) % of == shard`, `inconclusive` si
aucune. `TempGuildCommand`, `Human`, `Interaction.…` et `.On(handle)` restent à MP-04.

**UR-060** (`compress=uncompressed`) : la **première** `Connect` d'une run écrit une `expectation` de sujet `gateway.compression` (« HELLO then READY in JSON text, no closing ») :
`match` quand c'est vrai. Si aucune frame ne vient avec l'URL non compressée et que la connexion se ferme, l'outil reconstruit **une fois** le client avec le flux zlib de NetCord
(`ZLibGatewayCompression` + `CapturingGatewayCompression`, qui journalise ce qu'il décompresse), consigne une `observation` « compress=uncompressed » et la `expectation` devient un
`mismatch` (« the zlib stream of NetCord was used instead »). À lire à l'analyse de **toute** run qui se connecte, d'abord.

**Résultat attendu des quatre scénarios** (fake actuel, hypothèses des points) : UR-017 a **1 `inconclusive` d'avance** (3.d, message de commande slash, humain) ; en guilde sans
Community, 4.d est un `mismatch` connu (« guild without the Community feature ») et 4.e, 4.f sont `inconclusive`. UR-008 : aucun `inconclusive` attendu ; le 51ᵉ salon et les trois
`CHANNEL_UPDATE` de 4.c sont les attentes à lire. UR-002 : 1 et 2 `inconclusive` (humains) ; `0.connect` exige l'intent `GUILD_MEMBERS` activé dans le portail. UR-039 : 15 `IDENTIFY`
(environ 80 s d'attente), aucun `inconclusive` d'avance ; chaque `mismatch` qui nomme une alternative dit ce que Discord a fait à la place de l'hypothèse du fake.

**Lecture d'un journal Gateway** (chemins précis seulement, jamais `.payload` entier) : `jq -c 'select(.kind=="gateway.frame" and .step=="1.a" and .dir=="in") | {seq,conn,shard,op,t,s}'`
(ordre des dispatchs : **par `s` d'une même connexion**, jamais entre REST et Gateway), `jq -c 'select(.kind=="gateway.close") | {seq,conn,handle,code,by}'`,
`jq -c 'select(.kind=="expectation" and .subject=="gateway") | {step,verdict,alternative,observed_text,window_ms,evidence}'`, `jq -c 'select(.kind=="netcord.log")'` (un message
de niveau `Warning` ou plus signale un écart de seam), `jq 'select(.kind=="run.end") | .identify'`.

**Laissé à MP-04 / MP-03B** : les étapes humaines (`Human`, URL d'invitation d'UR-002, geste de commande slash d'UR-017 3.d), le déclencheur `NetCord` (UR-041), le multipart
(UR-042), `ProbeText`, `TempGuildCommand`, et `.On(handle)` (rendre le type dérivé pour `.On(bot).Capture(…)`). `doctor` lit `GET /gateway/bot` depuis MP-01A
(`DoctorCommand.CheckGatewayAsync`) ; il reste à MP-03B les intents privilégiés et le shard de chaque guilde.

### Ajouts de MP-03C (amendement 15C, § 3, § 5 et § 6)

- **Espacement des `IDENTIFY`** : 5,5 s attendues **avant tout op 2**, par `GatewayRuntime.WaitIdentifySpacingAsync`, appelée par le décorateur de connexion
  (`CapturingWebSocketConnection.SendAsync`) pour la voie NetCord (donc aussi les shards suivants d'un `Connect` et les reconnexions que NetCord déclenche seul) et par
  `RawGatewayConnection.SendAsync` pour la voie brute. `GatewaySession.ConnectAsync` n'attend plus elle-même : ne rajoute pas une seconde attente (elle doublerait le délai).
  - **Créneau réservé** : chaque appelant réserve le sien (`IdentifyPacer.Reserve`), deux `IDENTIFY` simultanés sont donc espacés l'un de l'autre ; le claim de l'envoi
    (`IdentifyPacer.TryClaim`, confirmé par `CountIdentify` via `Confirm`, rendu par `Unclaim` si le budget refuse) repousse le créneau suivant à `maintenant + 5,5 s`
    (plus d'`IdentifyPacer.Sent` depuis `2b18c3a`). Un `IDENTIFY` que le budget refuse ne retarde personne : la run s'arrête.
  - **Un seul `IdentifyPacer` par lancement** : `RunCommand.RunAsync` le crée et le passe au `GatewayRuntime` de chaque scénario (le runtime, lui, est recréé par plan).
    Le premier `IDENTIFY` d'un scénario attend donc le dernier du précédent. `new GatewayRuntime(…)` sans pacer en crée un propre (les tests).
  - Une run déjà en échec n'attend pas ; un échec **pendant** l'attente la termine (`Fail` signale `_failureSignal`) : l'`IDENTIFY` est alors refusé, il ne part pas.
  - **Attente annulée** (le jeton de NetCord est lié à la connexion) : le créneau est rendu (`IdentifyPacer.Release`) s'il est encore le dernier réservé ; sans cela chaque
    reconnexion annulée allongerait l'attente suivante d'un espacement.
  - **Au réveil**, l'attente appelle `IdentifyPacer.TryClaim`, qui sous un seul verrou vérifie l'écart au dernier `IDENTIFY` parti **et** enregistre celui-ci : si l'écart est trop
    court elle attend ce qu'il manque et recommence, donc l'écart réel n'est jamais sous 5,5 s, même si un minuteur est en retard. Le claim **est** l'enregistrement de l'envoi
    (`CountIdentify` le confirme, ou le rend par `Unclaim` si le budget refuse l'`IDENTIFY`). Les instants du pacer sont des décalages monotones de `TimeProvider.GetTimestamp()`,
    jamais l'horloge murale (le journal garde la sienne). Le complément s'écrit `gateway.wait` avec `cause: "identify-spacing-late"` à partir de 1 ms (en dessous il est attendu sans
    entrée) ; la première attente reste `identify-spacing` : un test qui compte les attentes filtre sur `identify-spacing`. Un test du retard pilote l'horloge et attend la
    tâche (ou l'entrée du journal) avant chaque avance, jamais un `SettleAsync` seul.
  - Le `READY` d'un `Connect` est attendu `30 s + shards × 5,5 s` (`GatewaySession.ReadyBudget`) : chaque shard attend son créneau, le premier aussi si le dernier `IDENTIFY` du lancement est récent.
  - Sous le `FakeTimeProvider` des tests, `CompleteRealAsync` avance de 250 ms sur un autre fil : un `wait_ms` journalisé n'est exact qu'à un pas près (`Assert.InRange(wait_ms, 1, 5500)`
    et l'écart entre les deux op 2), et **les suites se lancent en Debug ET en Release** (les durées diffèrent, un test exact en Release peut échouer en Debug).
  - **Tests** : tout test qui envoie plusieurs `IDENTIFY` par la voie NetCord **sans faire avancer l'horloge virtuelle** crée sa fixture avec `spacing: TimeSpan.Zero`
    (`GatewayCaptureTests.Open` le fait par défaut) ; sinon l'attente ne finit jamais et l'hôte de test se bloque (MP-TEST-02). Les tests de l'espacement lui-même
    (`IdentifySpacingTests`) avancent `fixture.Time` à la main et lisent `gateway.wait` (`wait_ms`).
- **Voie brute et confidentialité (UR-069)** : `RawEvent.Frame` porte `Dropped` (la frame dont `GatewayFramePrivacy.DropReason` écarte le payload du journal). Une attente brute
  **saute toujours** une telle frame, **même `Frame.Op(0)`** (« un dispatch quelconque »), et la liste par son nom dans `skipped` : rien de son contenu n'est comparé, cité dans un
  `reason` ni capturé. Gardes de second rang : `FrameEvaluator.Check` refuse de lire un payload `Dropped` (`mismatch` sans valeur), `CaptureFromLast` ne lit jamais une frame écartée.
  Un `GUILD_CREATE` hors liste blanche reçu pendant un échange est donc sauté (et la run s'arrête quand même, comme avant, au contrôle suivant).
  Un scénario brut qui demande `DIRECT_MESSAGES` ou nomme un dispatch de guilde peut donc le faire sans exposer de donnée de tiers ; les autres dispatchs
  privés d'un tiers sont couverts depuis MP-03D (section suivante).
- **`RefusingRestRequestHandler`** a ses tests (`NetCordGuardsTests`) : toute requête est refusée (`ProbeGuardException`), `AddDefaultHeader` ne garde rien (le type n'a ni champ ni propriété).
- **`Frame.Quiet`** : « aucune frame de contrôle, ni `READY`, ni `RESUMED`, ni close » ; les dispatchs non nommés sont sautés et listés dans `skipped`.

### Ajouts de MP-03D (confidentialité des dispatchs privés, UR-069)

`GatewayFramePrivacy.DropReason` (`Gateways/GatewayFrames.cs`) a **une règle générale**, pas une liste de noms d'events : une liste fermée oublierait un event
(ou celui que Discord ajoute) et ferait fuite ; la règle échoue du côté sûr. Elle ne s'applique qu'à un dispatch **sans `guild_id`** (un dispatch de guilde est jugé
par la liste blanche, `foreign-guild`, comme avant) et jamais à `READY`/`RESUMED` (ils disent quelle session la connexion a).
0. **Une frame reçue qui ne se lit pas** (pas un objet JSON, ou plus de 64 niveaux : `JsonNode.Parse` refuse) ⇒ `dropped: "unreadable"`, aucun texte au journal, jamais
   comparée ; une frame **envoyée** illisible (un échange brut qui l'envoie exprès) reste journalisée en texte.
1. **Un compte nommé que l'outil ne connaît pas** ⇒ payload écarté, raison `foreign-dm`. Les comptes connus : le bot et les `Users:*` de la configuration. Un compte
   est **nommé** par un objet utilisateur (`id` et `username` chaînes, où qu'il soit : `author`, `user`, `recipients[]`, `mentions[]`, `referenced_message.author`…), par
   **tout** `id` sous une clé de `GatewayFramePrivacy.AccountKeys` (`user`, `author`, `recipients`, `mentions`, `member` : un utilisateur partiel ou un membre sans `username`
   compte), ou par un champ d'ID : `GatewayFramePrivacy.AccountIdFields` (`user_id`, `message_author_id`, `author_id`, `recipient_id`, `owner_id`, `inviter_id`) et toute clé
   qui finit par `user_id` ou `user_ids` (valeur chaîne, **nombre** ou tableau). Le parcours est récursif ; une charge de plus de 32 niveaux (qui s'analyse encore) compte comme
   un compte inconnu.
2. **Aucun compte nommé, mais un salon privé** (`channel_id`, ou l'`id` d'un `CHANNEL_*` : `MESSAGE_DELETE`, `MESSAGE_DELETE_BULK`, `MESSAGE_REACTION_REMOVE_ALL`,
   `MESSAGE_REACTION_REMOVE_EMOJI`, `CHANNEL_PINS_UPDATE`, un `CHANNEL_DELETE` sans destinataires) ⇒ rien ne dit qui est l'autre partie : écarté, raison
   `unknown-private-channel`, **sauf** si le salon est connu : les `Channels:*` de la configuration (salons de guilde) et les salons **créés par la run** dans une guilde
   de la liste blanche (`ScenarioRunner.SetupAsync` appelle `TrustChannel`, car un dispatch réel d'un salon de guilde porte `guild_id`, mais la sonde ne doit pas en dépendre
   pour lire sa propre preuve : sans cela, un `Never` sur un dispatch sans `guild_id` serait vrai à vide) ; ou un salon privé confirmé par `GatewayFramePrivacy.TrustChannel(id)`
   (**pas encore branché** pour un DM ouvert par REST : aucun scénario n'écoute un DM, MP-04 le fera) ; ou **appris** d'un dispatch gardé dont les **acteurs** sont tous des comptes
   **configurés** : `author.id`, `user.id`, `user_id`, `recipients[].id` **au premier niveau** du payload. Une **mention**, un message cité, un objet imbriqué ou le bot ne sont jamais
   des acteurs : un message du bot qui mentionne l'opérateur dans le DM d'un tiers n'apprend rien ; un message de l'opérateur dans son DM ⇒ les `MESSAGE_DELETE` de ce DM
   sont ensuite gardés.
3. **Les comptes nommés sont tous connus** ⇒ gardé. Le bot seul (son propre message, sa propre réaction) est gardé et **n'apprend aucun salon**.
- **Une seule décision par frame** : `DropReason` **apprend** (règle 2), elle n'est donc **pas idempotente** et ne se rappelle pas pour la même frame. L'appelant la pose
  une fois à la réception (`HandleCapture.OnFrame`, `RawGatewayConnection.Handle`) et la fait voyager : `GatewayJournal.Frame(…, string? dropReason, …)`, `RawEvent.Frame.Dropped`,
  `CapturedFrame.Dropped` ; `CaptureFromLast` lit le `Dropped` mémorisé de la dernière frame (`last` est un `RawEvent.Frame`). Sinon une frame journalisée `dropped`
  pourrait être comparée ou capturée après un apprentissage. Un nouveau chemin qui lit une frame reçue prend la décision de l'entrée, jamais `DropReason`. La décision
  n'écrit rien d'autre dans le journal : `dropped` porte la raison (`foreign-guild`, `foreign-dm`, `unknown-private-channel`, `unreadable`), l'analyse lit `t`, `s`, `conn`,
  jamais un payload.
- **À l'analyse** : un `Never`/une absence ne dit **rien** d'un dispatch écarté (jamais comparé). Lire les `gateway.frame` qui portent `dropped` (`t`, `s`, `conn`) : s'il y en a dans
  la fenêtre d'une étape, la preuve de cette étape est incomplète et le rapport le dit.
- **Les deux voies** passent par la même fonction : NetCord (`HandleCapture.OnFrame`, `CapturedFrame.Dropped`, jamais comparée par `DispatchEvaluator`) et brute
  (`RawEvent.Frame.Dropped` : sautée même par `Frame.Op(0)`, listée par son nom dans `skipped`, jamais capturée ni citée).
- **Aucun scénario livré ne perd de preuve** : UR-017 (pins, typing) lit des dispatchs de **salons de guilde** (`guild_id` présent : `CHANNEL_PINS_UPDATE`,
  `MESSAGE_UPDATE`, `MESSAGE_CREATE` de type 6) ; UR-002, UR-008 et UR-039 n'en lisent aucun en privé. Les empreintes des quatre plans sont inchangées.
- **Écrire un scénario qui lit un DM** (MP-04) : un dispatch de l'opérateur lui-même est gardé ; ceux qui ne nomment que le salon (`CHANNEL_PINS_UPDATE`,
  `MESSAGE_DELETE`…) ne le sont qu'après un dispatch gardé dont l'opérateur est l'acteur (pas une mention) dans ce salon, ou après `TrustChannel` (à brancher sur la capture d'un `POST /users/@me/channels`
  vers un `Users:*`). Sinon l'attente est `mismatch`/`inconclusive` sans valeur : c'est le sens sûr, à dire dans le scénario.
- **Tests** : `GatewayPrivacyTests` (une ligne par famille dans `Families()`, trois voies : la règle seule, la voie NetCord avec le journal, la voie brute avec attente
  et capture). Les charges de ces tests donnent au tiers un nom d'utilisateur secret et vérifient que ni son ID, ni son salon, ni son message, ni ce nom n'est
  dans tout le journal. Un event ajouté à la règle ajoute une ligne à `Families()`. `TestWait.UntilAsync` (`GatewayTestSupport.cs`) est le sondage partagé
  d'une condition rendue vraie par un autre fil.
- **`IdentifyPacer`** : l'invariant de `_undo` est écrit dans `GatewayRuntime.cs` (un seul emplacement partagé, `Unclaim` n'est atteint que run déjà en échec, tout
  autre claim finit par `Confirm`) ; ne pas appeler `Unclaim` ailleurs et ne pas ajouter de claim non suivi de `CountIdentify`.
