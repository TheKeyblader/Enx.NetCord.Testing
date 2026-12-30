---
name: Discord probe
description: Outil de sonde contre le vrai Discord (ADR 0015, tools/Enx.NetCord.Testing.Probe) — recette d'un scénario qui transcrit un point test-manuel de docs/user-review.md, règles de sûreté (jeton jamais stocké, fabrique unique des transports, masquage, cibles), recette d'analyse d'un journal et format du rapport. À charger pour /probe/write, /probe/analyze et tout changement de l'outil.
---

# Sonde contre le vrai Discord

Décisions : [ADR 0015](../../../docs/adr/0015-real-discord-probe-tool.md) et son
[amendement 15C](../../../docs/adr/0015-real-discord-probe-tool.md#amendement-15c--capture-gateway-telle-que-mp-03-la-livrée)
(capture Gateway). **Comment l'outil est fait** (dossiers, types, exécution, capture Gateway,
journal, tests, résultat attendu d'un run complet, ce qui reste à faire) :
[`docs/technical/probe.md`](../../../docs/technical/probe.md) ; cette skill ne le recopie pas, elle
donne la recette et les règles à ne jamais affaiblir. Les noms de types cités ici sont les noms
réels de l'outil.

## Ce que fait l'outil, et qui le lance

| Commande | Réseau | Qui |
| --- | --- | --- |
| `list`, `plan <UR-NNN> [--steps …]`, `report <journal.jsonl>` | non, ni configuration ni jeton | agent, utilisateur |
| `configure`, `doctor`, `run <UR-NNN>…`, `sweep` | oui (sauf `configure`) | **utilisateur seul**, hors d'OpenCode |

Forme canonique (seule permise aux agents) :
`dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-004`. **Jamais `run`, `sweep`,
`doctor`, `configure`.** `plan` n'ouvre ni configuration ni jeton ; `--steps` filtre l'affichage mais
le `plan_hash` est celui du plan entier (celui du journal). Détail des commandes :
[`probe.md`](../../../docs/technical/probe.md), « Commandes ».

## Règles de sûreté (à vérifier à chaque diff)

Résumé des § 1 à § 3 et § 5 à § 7 de l'ADR 0015 et de ses amendements
[15F](../../../docs/adr/0015-real-discord-probe-tool.md#amendement-15f--exceptions-nommées-aux-gardes-des-comptes-et-des-mentions)
et [15G](../../../docs/adr/0015-real-discord-probe-tool.md#amendement-15g--réponse-du-bot-à-son-propre-message),
qui **priment** en cas de doute. Rien ici ne s'assouplit pour les besoins d'un scénario.

1. **Jeton** : saisi sans écho par `run`/`sweep`/`doctor`, jamais stocké ; une clé `Token` dans
   la configuration fait refuser le démarrage. Aucun argument, variable, entrée redirigée ni
   fichier pour lui.
2. **Fabrique unique** (`Live/LiveSession.cs`, un fichier) : seul endroit qui construit
   `HttpClient` vers Discord, `ClientWebSocket`, `WebSocketConnectionProvider`, les clients
   NetCord, les sources de configuration (`ConfigurationBuilder`, `AddUserSecrets`,
   `AddEnvironmentVariables`) et lit le jeton (`ReadKey`). Il porte aussi `LiveGatewayTransports` (les clients NetCord derrière le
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
   réel dans `tests/Enx.NetCord.Testing.Probe.Tests/` (conventions : « Tests hors ligne » plus bas).
5. **Cibles** : routes et corps n'ont que des `Ref` (aucun ID littéral) ; hôte figé
   (`https://discord.com/api/v10/`, `gateway.discord.gg` ou `resume_gateway_url` reçu) ; guildes
   de la liste blanche ; refus si le bot est membre d'une guilde hors liste (et arrêt sur un
   `GUILD_CREATE` hors liste) ; bans et expulsions (`user_ids` d'un `bulk-ban` compris) seulement
   sur `Users:*` ou la sentinelle `1`, jamais l'opérateur ni le bot ; `prune` jamais ; messages
   privés seulement aux comptes `Users:*`. **Aucune mention** : un message qui en porte une part
   avec `allowed_mentions {"parse": []}` ou pas du tout ; de même la modification d'un message à
   mention et une réponse ; une instance de stage ne notifie jamais. Les seules ouvertures sont les
   **exceptions nommées** de `Rest/GuardExceptions.cs` (liste fermée : un amendement par entrée).
   **Jamais non plus** une route qui fait plus que son nom (`Rest/SideEffectRoutes.cs` : webhooks
   `slack`/`github`, intégrations, `prune`, événements, automodération, abonnement à une annonce…) ;
   crosspost seulement dans un salon créé par la run ; sanction ou déplacement vocal d'un membre
   seulement sur le bot ou un compte de test. Un scénario qui écrit une route nouvelle vérifie
   dans la spec et les docs ce qu'elle fait au-delà de son nom : sinon, l'ajouter aux refus, ou
   dire dans `probe.md` pourquoi elle est acceptable.
   Ces gardes ne sont pas les seuls fichiers de sûreté : `Rest/ProbeHttpHandler.cs` (point de sortie,
   hôte figé, appels à `TargetPolicy`), `GatewayHostPolicy` (`GatewayRuntime.cs`),
   `RefusingRestRequestHandler` (`NetCordGuards.cs`) et tout appel ajouté, retiré ou déplacé à
   `GuardExceptions.Allows`, `KnowBot`, `BeginScenario`, `AllowCreated`, `AllowCaptured`,
   `TrustTemporaryChannel`, `GatewayHostPolicy.Check`, `GatewayHostPolicy.AllowResumeUrl` ou au
   constructeur de `SendExemption` sont relus ligne à ligne, avec leurs tests : signale-les dans ton
   rapport (liste complète : `.opencode/agents/reviewer.md`, point 12).
   `GuardExceptions.cs`, `TargetPolicy.cs`, `MessageGuard.cs`, `MessageGuard.SelfReply.cs`,
   `ReplyReferences.cs`, `SideEffectRoutes.cs`,
   `GuardPayload.cs`, `MessageRoutes.cs` et leurs tests se relisent ligne à ligne : `probe.md`,
   « Exceptions nommées et garde des mentions ».
6. **Journal** : en-têtes par liste d'inclusion (§ 5), `Authorization` jamais écrit (`auth` dit
   `bot`/`second-bot`/`none`) ; frame d'une guilde tierce journalisée sans `d`
   (`"dropped": "foreign-guild"`) ; fichiers et images base64 remplacés par type et taille.
   **Tiers** (MP-01T) : rien d'un compte que la configuration ne nomme pas n'est écrit, pas même au
   JSONL. `JournalWriter` passe chaque entrée par `Journal/ThirdPartyFilter.cs` (trace
   `{"dropped":"third-party","ref":"third-party#n"}`, règles par formes : `probe.md`, « Payloads de
   tiers »). Verdicts, captures et requêtes lisent la vraie réponse en mémoire. **Tout nouveau code
   qui écrit une valeur sortie de son objet** (relevé, raison, « observé ») la lit dans la copie
   filtrée (`IJournal.ThirdParties`) ; une forme nouvelle qui désigne un compte s'ajoute au filtre et
   à `ThirdPartyFilterTests`.
   **Données personnelles des comptes nommés** : le JSONL les garde (il ne se copie pas), mais le
   résumé `.md` (`SummaryWriter`) et la console (`RunCommand.Say`) passent par
   `Journal/UserScrubber.cs`.
   Une valeur scalaire de profil lue par un chemin (`avatar`, `username`, `global_name`,
   `discriminator`, `email`, `nick`…) y devient `<profile …>` d'après le **dernier segment du
   chemin** (`UserScrubber.ProfileMask`) : un attendu ou un `Observe` sur un champ de profil au nom
   nouveau s'ajoute à cette liste.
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
   `author.id`) ; (c) le JSONL garde les profils des comptes nommés : voir la recette d'analyse (étapes 1 et 5) ;
   (d) `{member#n}` numérote des apparitions, pas des membres : un même membre isolé (sans clé ni voisin
   qui le relie à un compte) vu deux fois reçoit deux numéros ; (e) une présence est reconnue **avant** un
   utilisateur : un objet qui porte `user.id` et un `status` en chaîne s'affiche `{presence of …}`.
   **Invitations** : une liste (`GET …/invites`) ne garde que les salons **créés par la run**
   (`TargetPolicy.OwnInvites`, filtre à la réception) ; les codes sont masqués
   (`<redacted:invite#n>`, réponses et `INVITE_*`). Un scénario crée ses invitations sur ses salons
   temporaires ; il compare deux codes par leur `created_at` ou par leur alias à l'analyse.
   Ce qui est trop court pour le registre, et `vanity_url_code`, se masque par chemin
   (`PathMasks`), jamais dans ce que les attendus jugent ; une nouvelle valeur secrète courte s'y
   ajoute. Un geste sur un rôle attend l'état demandé (`Json.Grants`/`Withholds`,
   `AtLeast`/`AtMost` avec `CaptureRolePosition`), pas tout `GUILD_ROLE_UPDATE`.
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
   (`IWebSocketConnectionProvider.ConnectAsync.…`, dans `netcord.log` ou une exception). Un jeton
   altéré ne s'obtient que par `SecretRef.Altered()`.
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
   **Un secret de route est inscrit avant la requête** : `RequestFactory` inscrit les jetons altérés,
   `ScenarioRunner` les secrets capturés, le handler les jetons `token`/`url` de webhook vus dans une
   réponse ; un jeton qui n'entre par aucune de ces trois portes arrête l'exécution par le fusible.
   **La console passe par le même fusible** (`GuardedConsole`, posé par `ProbeServices.Console`) :
   une commande écrit par `services.Console`, jamais par `System.Console`. Une ligne retenue arrête
   la run (`StopOnConsoleLeak`).
8. **Nettoyage** inscrit dès la réponse qui crée la ressource, **avant** son entrée au journal
   (`ProbeRestRequest.OnSuccess`), et déroulé dans un `finally`. Un nouveau chemin qui envoie une
   requête créatrice pose ce rappel et signale le doute (`SendTrace`, `RestFailure.Network`) :
   `probe.md`, « Restes signalés ».
9. **Confirmation** : `run` affiche bot, guildes et coûts ; pour un scénario destructeur, à
   quota, à effet d'application ou à attente de plus de 2 min, l'accord consiste à taper l'ID
   du scénario. Aucune option ne la saute.
10. **Débit** : séquentiel, 429 respectés (trois reprises), budget de 100 réponses
    401/403/429, arrêt sur un 401 inattendu, budget d'`IDENTIFY` (plan + 50 restants requis,
    arrêt à plan + 10). `run` refuse un intent privilégié non activé (`GuildUsers` ⇒ « Server
    Members Intent »), `GatewayPreflight`.
11. **Dépendances** : `NetCord` et `Microsoft.Extensions.Configuration{,.UserSecrets,.EnvironmentVariables}`,
    rien d'autre.
12. **Gardes Gateway** : l'hôte est `wss://gateway.discord.gg` (port par défaut, pas
    d'utilisateur) ou l'hôte d'un `resume_gateway_url` reçu dans un `READY` de la run, pour les
    deux voies (chemin et query libres : `?v=9` d'UR-039) ; **une URI refusée arrête la run** (un
    scénario ne choisit pas l'hôte) ; un `GUILD_CREATE` d'une guilde hors liste blanche
    **arrête** la run sur les deux voies ; un client NetCord a un `RestClientConfiguration` dont
    le handler **refuse** tout (rien ne sort par un `HttpClient` de NetCord ; le client shardé
    reçoit `TotalShardCount` et `MaxConcurrency`, donc aucun `GET /gateway/bot` par NetCord). Les
    journaux n'ont aucun jeton (registre + fusible sur chaque entrée `gateway.*`).
    Les `IDENTIFY` sont espacés de 5,5 s avant **tout** op 2, sur les deux voies, par le
    décorateur de connexion et `RawGatewayConnection` : n'ajoute pas une seconde attente ailleurs
    (`GatewaySession.ConnectAsync` n'attend plus elle-même), elle doublerait le délai.
13. **Cibles d'une frame** : `Gateways/FrameTargets.cs` est une garde, à relire ligne à ligne comme
    `Rest/TargetPolicy.cs` ; aucun compte ni guilde hors configuration n'est visé par une frame.
    **Jeton sur la voie brute** : le jeton du bot n'est **jamais** lu par un scénario : la frame
    le décrit (`TokenKind.Bot`), le runner le met à l'envoi
    (`ProbeCredentials.BotTokenForGateway`), le journal le masque. `TokenKind.Invalid` est une
    constante de l'outil, plausible (base64 d'un ID + deux segments), **inscrite au registre
    avant toute frame**. Un scénario n'écrit jamais une valeur de jeton.
14. **Données de tiers sur la Gateway** (UR-069) : `GatewayFramePrivacy.DropReason` a **une règle
    générale**, pas une liste de noms d'events (une liste fermée oublierait un event et ferait
    fuite ; la règle échoue du côté sûr). Elle ne s'applique qu'à un dispatch **sans
    `guild_id`** (un dispatch de guilde est jugé par la liste blanche, `foreign-guild`) et jamais
    à `READY`/`RESUMED`. Une frame reçue illisible ⇒ `dropped: "unreadable"` ; un **compte nommé
    inconnu** ⇒ `foreign-dm` ; sans compte nommé mais un salon que l'outil ne connaît pas
    (`Channels:*`, salons créés par la run, salons appris d'un dispatch gardé dont les acteurs de
    premier niveau sont tous des comptes configurés : jamais une mention, un message cité, un
    objet imbriqué ni le bot seul) ⇒ `unknown-private-channel`. Tables et définitions de
    « compte nommé » : [`probe.md`](../../../docs/technical/probe.md), « Payloads de tiers ».
    - Une frame écartée n'est **jamais comparée ni capturée**, sur aucune des deux voies
      (NetCord : jamais comparée par `DispatchEvaluator` ; brute : sautée même par
      `Frame.Op(0)`, listée par son nom dans `skipped`, jamais capturée ni citée dans un
      `reason`). Gardes de second rang : `FrameEvaluator.Check` ne lit pas un payload `Dropped`,
      `CaptureFromLast` ne lit jamais une frame écartée.
    - **Une seule entrée par frame** : `GatewayFramePrivacy.Screen` (`DropReason`, puis le filtre
      des membres), posée une fois à la réception (`HandleCapture.OnFrame`,
      `RawGatewayConnection.Handle`). `DropReason` **apprend**, elle n'est donc pas idempotente.
      La frame **rendue** voyage seule (`GatewayJournal.Frame`, `CapturedFrame`,
      `RawEvent.Frame`) ; un nouveau chemin qui lit une frame reçue ne garde pas l'original.
    - **Membres, présences, états vocaux** (MP-01P) : dans **toutes** les guildes, ce qui porte
      sur un compte autre que le bot ou un `Users:*` est écarté (`dropped: "third-party"`, ou un
      élément retiré d'une liste et compté dans `filtered`). Un nouveau dispatch ou une nouvelle
      liste qui porte un membre ou une présence s'ajoute à `MemberDispatches` ou `MemberLists`
      et à `GatewayThirdPartyTests`.
    - Un event ajouté à la règle ajoute une ligne à `Families()` dans `GatewayPrivacyTests` (trois
      voies : la règle seule, la voie NetCord avec le journal, la voie brute avec attente et
      capture) ; les charges de ces tests donnent au tiers un nom d'utilisateur secret et
      vérifient qu'aucune trace n'en reste dans tout le journal.
    - **À l'analyse** : un `Never` ou une absence ne dit **rien** d'un dispatch écarté. Lire les
      `gateway.frame` qui portent `dropped` (`t`, `s`, `conn`) : s'il y en a dans la fenêtre
      d'une étape, la preuve de cette étape est incomplète et le rapport le dit.
    - Un scénario qui lit un DM : un dispatch de l'opérateur lui-même est gardé ; ceux qui ne
      nomment que le salon ne le sont qu'après un dispatch **reçu** et gardé dont l'opérateur est
      l'acteur, ou après `TrustChannel`, posé sur la réponse d'une étape
      `POST /users/@me/channels` vers un `Users:*`. Jamais d'après une frame envoyée. Un DM que la
      run n'a pas ouvert ⇒ attente `mismatch`/`inconclusive` sans valeur : c'est le sens sûr, à
      dire dans le scénario.
    - Le `d.token` d'un dispatch est inscrit au registre à la réception, avant toute écriture.
15. **Interdits à l'agent** : ne lance jamais l'outil autrement que par `list`, `plan`, `report` ;
    ne lis jamais le fichier user-secrets
    (`~/.microsoft/usersecrets/enx-netcord-testing-probe/secrets.json`, `UserSecretsId` fixe) ;
    ne demande ni n'affiche un jeton ; n'écris aucun ID brut ni champ de profil dans un rapport
    ou un fichier du dépôt (alias seulement : `$G1`, `$CH1`, `{message}`). Si un jeton apparaît
    dans la conversation ou un fichier, dis-le dans ton rapport (fichier, `seq`), **sans le
    recopier**, pour que l'utilisateur le régénère.

## Recette : écrire un scénario (`/probe/write UR-NNN`)

1. Lis le point dans `docs/user-review.md` : **Hypothèse**, **Procédure**, **Résultat attendu**,
   **Si différent**. Le texte du point est la spécification.
2. Crée `Scenarios/UrNNN<Sujet>.cs` et inscris-le au catalogue (à la main, pas de réflexion).
3. Une étape par numéro de la procédure (`"1"`, `"1.a"`, `"1.b"`) ; `Connect`/`Disconnect`
   suffixés (`"2.connect"`, `"A.connect"`).
4. `$CH1`/`$M` → salon et message temporaires de `$G1` (substitution générale, pas un écart).
   `$G2`/`$CH2` ne se substituent pas. Une guilde où le bot **ne doit pas** être se déclare par
   `GuildWithoutBot("G2")`, jamais par `Guild` : `run` refuse sinon de démarrer sans le bot dans
   chaque guilde requise. Tout autre écart à la procédure : `Deviation("…")`.
5. Attendu **en données** : statut, `code`, chemins `errors.…`, valeurs par chemin ; dispatchs
   attendus et interdits dans une fenêtre ; alternatives nommées (`.Or("…", …)`) pour chaque
   « alternative » ou « fauxcord : … » du point ; `Observe(...)` pour les « noter / copier ».
6. Étape infaisable (jeton utilisateur, OAuth2, action hors Discord, geste que rien ne peut suivre) :
   `NotAutomated("raison")`, jamais omise. Elle peut porter l'`ExpectDispatches` du point : le
   plan l'affiche `(intended: …)` et ne l'évalue pas.
7. Coûts : déclare quotas (`Cost.Quota`) et actions destructrices (`Cost.Destructive`, réservé à ce qui
   peut faire perdre ou changer quelque chose que la run n'a pas créé) ; ce qui est à lire avant
   d'accepter sans rien coûter, comme une règle de relance `--steps`, va dans `Cost.Note` ; le
   reste est déduit (gestes, attentes, `IDENTIFY`). Beaucoup d'`IDENTIFY` ⇒ `Cost.Quota("identify", 1, "1000 per 24 h…")`
   par étape (confirmation typée). Un quota ou une perte causés par des étapes se déclarent **sur elles**
   (`scenario.CostsOf(coût, "1.a", "2")` : montant par étape, additionné ; perte écrite une fois ; nomme
   **toute** étape qui peut la causer, dans le doute une de plus). `scenario.Costs(…)` reste à la
   préparation, aux notes et à un effet qui couvre tout le plan.
   **Ce qu'un geste humain laisse derrière lui** (droit donné, bot invité, départ d'un compte,
   sticker déposé, autorisation) : déclare-le, le socle l'affiche à tout arrêt, avant le nettoyage,
   dans le résumé et avec `report` (jamais de `Cost.Note` ni d'étape « à défaire » pour cela).
   - `scenario.UndoByHand("…", first: true)` puis `.Human(…).Leaves(x)` : listé dès la consigne
     affichée (passée ou expirée, le geste a pu être fait). `first` seulement pour ce qui nuit le
     plus s'il est oublié.
   - `scenario.UndoPreparationByHand("…")` : préparation faite avant la run, listée dès son début.
   - Retrait, seulement s'il est prouvé : `.Undoes(x)` sur l'étape humaine dont le fait désigne
     l'annulation sans ambiguïté (Entrée d'une consigne « retire … », `GUILD_MEMBER_ADD` du compte),
     ou sur une requête qui ne matche que si la chose a disparu. Ce qui nuit s'il
     reste (`first`) se retire sur une lecture, pas sur Entrée (`Json.RoleWithout`, UR-135 `7.a`), et ce
     qu'une annulation ne rend pas (rôles, pseudo après un départ) a sa propre entrée.
     `.CleanupUndoes(x)` sur l'étape
     dont le nettoyage la fait disparaître. Un fait ambigu (n'importe quel
     `GUILD_STICKERS_UPDATE`) ne retire rien : ajoute une requête de confirmation.
   - Le texte nomme les choses par alias, sans ID.
8. Gestes humains : recette « Écrire une étape humaine » ci-dessous.
9. `dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-NNN` : relis la sortie
   (pas d'erreur de plan, coûts justes, nettoyage complet), joins-la au rapport.
10. Liste dans « Points utilisateur » les prérequis nouveaux (compte, guilde, intent à activer).

### Écrire une étape humaine

Types : [`probe.md`](../../../docs/technical/probe.md), « Gestes humains ». Exemple à copier :
`Scenarios/Ur005InteractionRules.cs` et `Ur041InteractionCallback.cs`.

1. **Déclare un handle et connecte-le avant le premier geste** (`0.connect`). `GatewayIntents.Guilds`
   suffit pour une interaction, et avec lui le `Connect` attend les guildes.
2. **Le moins de gestes possible.** Regroupe tout ce qu'une même interaction prouve : d'abord ce qui
   doit partir dans les 3 s, puis le reste avec le même jeton (15 min). Dis le nombre de gestes dans
   le résumé du scénario et le rapport. Une attente longue va en **dernier**, sans geste :
   `Wait(durée, raison, since: jeton)`.
3. **Une consigne courte, en anglais, qui dit ce que l'utilisateur verra** (« It will fail on screen:
   that is expected. »). Les ressources sont des trous `Ref` : la console montre leur nom
   (`#probe-…`, `/probe-…`). `Command(command).In(salon)` quand le salon compte : indispensable avant
   de supprimer ou de modifier « le salon du geste ».
4. **La fin est un fait observable** ; `Enter()` seulement si Discord ne montre rien. Capture
   `id` et `CaptureSecret("token", "interaction-token", …)` sur l'étape humaine. **Une étape qui
   prouve l'effet d'un geste emploie une `Ref` capturée sur lui** (l'`id` de la guilde du
   `GUILD_DELETE`, dans la route) : geste passé ou expiré, elle est `inconclusive` au lieu de rendre
   un faux `match`.
5. **Les requêtes qui suivent un geste** sont des étapes `Rest` à `ProbeAuth.None` sur les routes à
   jeton, sans rien qui attende entre le geste et la première (250 ms d'espacement chacune : trois
   requêtes au plus avant les 3 s restent sûres).
6. **Numérotation** : suis la procédure, mais garde un `N.run` par geste ; si un cas se prouve sur
   l'interaction d'un autre geste, dis-le par `Deviation`, avec la relance partielle à faire.
7. **Ressource du geste** : la commande vient de `TempGuildCommand` (jamais une commande de
   l'utilisateur) ; on ne supprime que ce que la run a créé.
8. **Teste hors ligne** : le geste se joue en poussant le dispatch depuis `fixture.Say` sur la ligne
   `ACTION`, passer en répondant `skip` par `fixture.Replies` (`HumanStepTests`,
   `InteractionScenarioTests`, qui vérifie aussi qu'aucun jeton n'est écrit).
9. **Prérequis à annoncer** : pas d'*Interactions Endpoint URL* sur l'application, scope
   `applications.commands`, `Users:Operator` autorisé à utiliser les commandes, intents du handle.

### Vocabulaire à utiliser

Types, déclencheurs, références, attendus, coûts et rendu : [`probe.md`](../../../docs/technical/probe.md),
« Modèle de scénario ». Ce qui suit est la façon de s'en servir.

- **Raison d'une étape dépendante** : `Capture(path, out var x, "libellé-sans-espace")` nomme la référence ; ce
  libellé est ce que lit l'analyse dans « {…} has no value » quand la précondition manque (UR-011 0.b). Ajouter à
  l'étape de précondition une alternative qui dit le geste (`empty DM: write to the bot from the operator account`).
- **Juger sans citer** (le contenu d'un message, un sondage) : `Json.Empty`, `NotEmpty`, `Omitted` dans un
  attendu REST ou un `Where`, `ObserveShape(nom, chemin)` sur une étape, `ObservingShape(chemins…)` sur un
  dispatch attendu : le verdict lit la vraie valeur, le journal n'écrit que `empty`, `non-empty`, `null` ou
  `absent`. Jamais `Json.Is(texte)`, `Observe` ni une complétion de geste sur le contenu. Chaque absence a un
  témoin lisible (une lecture qui a le droit de voir la valeur). Cela ne filtre pas les réponses et les frames
  journalisées : le texte d'un compte connu y reste, la consigne donne donc un texte neutre.
- **État du portail** (un intent activé ou non) : `GET /applications/@me`, `Json.AnyBit`/`NoBit` sur `flags`,
  en `Precondition` avec une alternative qui dit quoi changer (`Ur128MessageContent`). Un changement demandé en
  cours de run : `UndoByHand`, `Leaves` sur l'Entrée qui le demande, `Undoes` sur la lecture qui le voit rendu.
- **Après un changement au portail** : rien ne dit quand il prend effet, ni que REST suit les `flags`. Une
  étape `Wait` (avec sa raison) avant de lire l'état, une autre avant ce qui le mesure, et un témoin relu en
  fin de groupe : un résultat qui change entre les deux lectures rend l'analyse non concluante. La limite est
  écrite dans `probe.md`.
- **Lier un jugement à une attribution** (un rôle, une permission que la run donne) : la relire, la capturer
  par `CaptureIfMatched` (`Json.Holds(role)` sur les `roles` du membre), et citer la référence dans le `Scope`
  de la fenêtre ou les `Needs` de la lecture qui en dépendent. Sans elle ces étapes sont `inconclusive`, au
  lieu d'un `match` obtenu parce que l'attribution a échoué. Même règle pour un geste qui vise un message d'un
  geste précédent : sa référence va dans le `Scope`.
- **Corps énorme** (limite de taille) : `ProbeJson.FromLiteral` avec une suite d'un même caractère : `plan`
  l'abrège, le journal le tronque à 1 024 caractères ; au-delà de 30 s d'envoi plus 1 s par Mio, l'étape est
  `inconclusive`.
- **Références** : `Guild("G1")`, `Channel("CH2")`, `User("Operator")`, `Application`, `Bot`,
  `Unknown` (l'ID `1`) donnent des `Ref`. `TempTextChannel(guild, "ur004", replaces: "CH1")` crée le
  salon `probe-ur004-<run>` avant l'étape 1 et inscrit sa suppression (le plan affiche `replaces
  $CH1 -> {channel}`). `Capture("id", out var dm)` : le nom du `Ref` est celui de la variable.
  `CaptureSecret("token", "interaction-token", out var t)` pour un secret.
- **Noms des ressources créées** : salon, rôle et commande s'appellent `probe-urNNN…` (le numéro du point,
  d'où `TempTextChannel(guild, "ur004")` et `TempGuildCommand(guild, "ur005")`), emoji et sticker
  `probe_urNNN…`. `sweep` ne supprime que ces noms (`SweepCommand.IsOfARun`) : un « probe » de
  l'utilisateur n'est pas à lui. `SweepNameTests` le vérifie, pour les salons, rôles, commandes, emojis et
  stickers, sur tout le catalogue.
- **Fils** : pas de `Cleanup` sur un fil, et `sweep` ne les liste pas ; on le crée sous un salon ou un
  forum de la run, avec qui il part. `PUT`/`DELETE …/thread-members/{user_id}` hors `@me` est refusé
  par la garde : `NotAutomated`. Aides communes dans `UrThreads` (salons, fils, webhook,
  `NotAdministrator`, `DenyManageThreads`) et, pour retirer au bot un accès par des rôles de la run,
  `UrBotView`. Détail : `probe.md`, « Fils (MP-THREAD-01) » et « Fils, cas limites ».
- **Fin d'un état du bot** (timeout) : une lecture passe aussi pendant l'état ; seule une écriture
  acceptée le prouve, et elle porte `Undoes`. La fenêtre qui juge « rien à l'échéance » part du
  geste (`ExpectDispatchesSince`), pas de l'attente.
- **Attente réelle longue ou volume** (une heure d'archivage, 51 fils) : des étapes d'un numéro à
  part, **toutes** `.OnRequest()`, coûts par `CostsOf`, lancées par `--steps N`.
- **Corps** : `Json($$"""{…}""")` (un `Ref` y devient une chaîne JSON entre guillemets ; jamais de
  `SecretRef`) ; `ProbeJson.FromLiteral(unJsonObject.ToJsonString())` pour un corps construit ou trop
  long (`plan` abrège toute suite de 64 caractères identiques en `<'d' x 4096>`, la longueur reste dans
  l'empreinte). `RawBody("{")` envoie un corps **tel quel** (le plan l'affiche `raw "{"`) : ni `Ref`, ni
  `<run>`, ni `allowed_mentions` ajouté ; erreur de plan avec `Json(…)`, hors `Rest`, ou avec un ID
  littéral. `KeepAllowedMentions()` sinon `allowed_mentions: {"parse": []}` est ajouté aux messages
  (sauf au `PATCH` d'un message de salon, qui part tel quel).
  `Header` n'accepte que `X-Audit-Log-Reason`, `X-Discord-Locale`, `Accept-Language`.
- **Mentions et exceptions** : ne jamais écrire `@everyone`, `@here` ni `<@…>` à la main. La mention
  d'un compte s'écrit `{{a.Mention}}` dans une chaîne et demande `.RealMentions(a)` sur l'étape
  (`Users:Operator` et `Users:Second` seuls, salon temporaire de préparation, `flags` 4096 à la
  création) ; le DM du bot avec lui-même demande `.SelfDirectMessage()` ; une réponse du bot à son
  propre message qui le notifie demande `.SelfReply()` (amendement 15G : le message cité est créé
  par la run, `TempMessage` ou `POST` d'une étape, dans un salon temporaire de préparation ; sans
  mention dans le texte ; `allowed_mentions` absent avec `KeepAllowedMentions()`, ou
  `{"parse": [], "replied_user": true}` ; pas de `flags` 4096). La modification d'un message qui
  répond à autrui (lu dans n'importe quelle réponse de Discord) n'est envoyée qu'inerte. Une étape hors de
  `GuardExceptions.Table` est une erreur de plan : ne pas ajouter d'entrée sans amendement. Un
  attendu vide (« personne n'est mentionné ») a besoin d'un **témoin** `.Precondition()` qui prouve
  qu'une mention est lue (UR-163 `2.0`), et le corps « sans `allowed_mentions` » d'un point demande
  `KeepAllowedMentions()`.
- **Requête et route** : `Query("around", m4)` prend un `Ref` (jamais un ID littéral), résolu à
  l'exécution et envoyé après les `Query(nom, "texte")` ; un `Ref` capturé par une étape **suivante**
  est une erreur de plan. Segment encodé (emoji `%F0%9F%91%8D`) : `ProbeRoute.From("/channels/", ch,
  "/messages/", m, "/reactions/", Uri.EscapeDataString(emoji), "/@me")`, car un trou n'accepte que des
  `Ref`. Un emoji personnalisé inexistant s'écrit `wave:{scenario.Unknown}`.
- **Corps tableau** : un index de tête (`[0].id`, `[5]`) pour `GET …/messages` et
  `GET …/reactions/{emoji}` ; `Capture("[0].id", out var x)` fonctionne ; sur un corps objet, un index de
  tête est « absent » ; `Json.Absent` sur `[0]` dit « liste vide ».
- **`Cleanup(method, route[, corps])`** : requête de nettoyage inscrite quand l'étape a réussi et que ses captures
  sont connues, déroulée avec les ressources temporaires, à l'envers, dans le `finally` ; la route peut
  utiliser le `Ref` capturé par la même étape (`plan` : `cleanup … (once 4.a succeeded)`).
  Un DM ne se supprime pas : `DELETE /channels/{dm}` le **ferme** (il quitte la liste, ses messages
  restent). **Un troisième argument, le corps, fait de la requête une restauration** :
  `.Cleanup(HttpMethod.Patch, $"/guilds/{g1}", $$"""{"system_channel_id": {{original}} }""")` remet le
  réglage que l'étape a lu (`Capture("system_channel_id", out var original)`) ; `{"mute": false}` ou
  `{"communication_disabled_until": null}` lèvent ce qu'un `PATCH` accepté aurait posé. Le journal écrit
  `restored` (et non `deleted`). Une valeur `null` ne se capture pas : l'étape est `inconclusive` et rien
  n'est restauré. Un scénario qui change un réglage de guilde ou un membre le **restaure**, et déclare
  `Cost.Destructive` quand il ne peut pas (les rôles d'un membre). **Valeur qui peut être vide** (description
  d'une guilde, UR-092) : ne pas exiger qu'elle le soit ni l'écraser à l'aveugle ; la lecture 0.x inscrit la
  restauration de la valeur, l'étape qui écrit inscrit la remise à `null` (déroulées à l'envers : vider, puis
  rendre). L'écriture vise l'ID **capturé** par la lecture, pour ne rien envoyer quand `--steps` l'écarte.
- **Ce que `Capture` sait lire** : une **chaîne** JSON non vide seulement. Un nombre ne se capture pas, donc
  ne se restaure pas : envoyer une requête qui ne peut pas réussir, et dire quoi remettre à la main. Une
  valeur capturée devient un **alias que le résumé substitue partout** au texte : ne capturer ni un texte
  court ni un texte courant (un nom de guilde, par exemple) sans nécessité (quand la restauration l'impose, le
  résumé `.md` peut en être brouillé : l'analyse lit alors le JSONL). **Une liste d'ID se rend par
  indices** : une étape par position (`roles[0]`, `roles[1]`…), chacune avec son `Cleanup` qui redonne
  l'élément ; la position absente est `inconclusive`, et ce qui dépasse le nombre d'étapes se déclare en
  `Cost.Destructive` (UR-019).
- **`CaptureIfCreated("id", out var created)`** : pour une étape de création invalide dont le refus est le
  résultat **attendu** (un refus n'est ni une capture ratée ni un `inconclusive`). Avec
  `.Cleanup(HttpMethod.Delete, $"/channels/{created}")`, si Discord crée quand même la ressource, elle
  est supprimée à la fin et l'étape est un `mismatch` qui nomme l'alternative « created ». Le plan
  affiche `capture id -> {created} (only if created)`. Pour une étape qui doit réussir, garder `Capture`.
- **`CaptureIfMatched("user.id", out var muted)`** : la référence vaut preuve d'un état (le mute posé) ;
  rien n'est gardé si la réponse n'est pas l'attendu principal. Ne pas faire dépendre d'une capture
  l'inscription d'un `Cleanup` qui doit partir sur tout 2xx : la mettre dans une étape `GET` à part
  (UR-145 2.b / 2.c).
- **Séries** : `Times(251).CaptureEach("id", out var lot)` envoie la même requête 251 fois et garde chaque ID
  **créé** ; `.CleanupEach(HttpMethod.Delete, item => ProbeRoute.From("/channels/", item))` inscrit une
  suppression par élément ; `ForEach(HttpMethod.Put, lot, item => ProbeRoute.From(…, item))` envoie une
  requête par élément d'une liste capturée. `.Expect(…)` vaut pour chaque itération, `.ExpectLast(…)`
  pour la dernière ; pas de `Capture`/`Cleanup` d'une étape de série.
- **Interactions, NetCord, fichiers** : `TempGuildCommand(guild, purpose, options?)` ;
  `NetCord(NetCordCall.InteractionResponse(id, token, NetCordCallback.Deferred(flags), withResponse: true))`
  quand le point teste **ce que NetCord écrit ou lit** (sinon `Rest`) : relevé `NetCord` et, sur une 2xx
  illisible, `netcord.log` ; `.Files(ProbeFile.Text(nom, texte), ProbeFile.Generated(nom, taille))` avec
  `Json(…)` comme `payload_json`.
- **Formulaire à champs nommés** : `.Form("file", ProbeFile.Binary(nom, type, octets), ("name", "probe_urNNN_<run>"),
  …)`, sur `POST /guilds/{g}/stickers` seulement (erreur de plan ailleurs : aucune route de message n'en prend,
  la garde des mentions lit du JSON). Fichiers engendrés par `GeneratedImages` (PNG, APNG, GIF, Lottie, JPEG,
  PNG incompressible, en 16 bits pour passer 512 Kio à 320×320), jamais lus sur le disque ni compressés (empreinte stable d'une machine à l'autre). Avant de
  créer dans un quota de places, un `GET` avec `Json.CountAtMost(n)` + `CaptureIfMatched`, et `.Needs(…)` sur
  les créations.
- **Octets et texte non Unicode** (UR-162) : `.RawBytes(octets, asPayloadJson)` sur
  `POST /channels/{c}/messages` seulement, sans `@`, `\`, octet `C0` ou `C1` ni ID littéral ; `RawBody` pour un substitut isolé,
  qui ne passe pas la garde sur une route de message (`NotAutomated`, ou une autre route si le point le
  permet, avec `Deviation`). Une réponse qui garde le substitut se compare à `Json.Is("""a\ud800b""")`
  (`LoneSurrogates`).
- **Ressources** : `TempMessage(channel, "texte")` (message du bot, supprimé avant le salon) ;
  `GuildOnShard(shard, of)` (première guilde de la liste blanche dont le bot est membre sur ce shard,
  `inconclusive` si aucune).
- **Gateway** : `scenario.Gateway("bot", intents, shards)` **déclare** un client, `Step(…).Connect(bot)` le
  connecte (une seule fois : trois passes d'intents = trois handles) ; `ExpectDispatches(bot, w =>
  w.Scope(channel).InOrder(Dispatch.Named(…).Where("pinned", Json.Is(true))).Never(…).Or(…))` s'ajoute à
  n'importe quelle étape ; `w.AnyOrder(a, b)` exige des events différents dans un ordre quelconque (ordre
  non stable chez Discord : ne contrôle pas un seul des deux, et donne à chaque alternative tous les faits
  attendus, sinon elle masque un dispatch manquant) ; `w.AtMostOnce(d)` fait d'un second dispatch
  correspondant un `mismatch` (« un seul event »), toujours avec l'`InOrder` qui attend le premier ;
  `scenario.RawGateway("A", heartbeat)` et `Step(…).Raw(a, e => e.Open()…)` pour
  la voie brute (`Frames.Identify(TokenKind.Bot, …)`, `ExpectOp`, `ExpectClose`, `Frame.Quiet`, `Collect`).
  Voie brute : `Abort()` coupe sans closing (session reprenable) ; `CloseClient(1000)` ferme, 1000 comme 1001
  terminent la session ; un `Capture` suivi du `Resume` qui l'utilise dans le même échange est permis ;
  `Frames.Resume(token, session, SeqSpec.Literal(n) | SeqSpec.LastOf(connexion, +1000))` ; `intents: null`
  omet le champ de l'`IDENTIFY` ; `.With(champ, json)` remplace ou ajoute un champ (`IDENTIFY`, `RESUME`),
  `.Without(champ)` l'omet (`IDENTIFY`, `RESUME` ; un `seq` omis n'est pas lu) ; `Frames.Binary(frame)` l'envoie
  en message binaire (journal en texte,
  donc masqué). Un silence a des alternatives (`Frame.Quiet(d).Or("…", Frame.Op(9))`). Pendant un échange l'outil
  ne bat pas : pour observer plus longtemps que l'intervalle, une étape `Wait` puis un `Quiet` court.
  `Quiet` saute les dispatchs : pour dire qu'un dispatch n'est pas venu sur la voie brute,
  `Frame.NoDispatch("GUILD_MEMBERS_CHUNK", d)`.
  **Une frame ne nomme un ID que par `Frames.Targeting(4 | 8, $$"""{"guild_id": {{guild}}}""")`** :
  `guild_id` (liste blanche ou `scenario.Unknown`), `user_ids` (bot, `Users:*`, `Unknown`),
  `channel_id` (une référence ou `null`). Jamais d'ID écrit en texte. Un attendu de dispatch se met
  dans l'échange (`Expect(Frame.Dispatch(…))`), pas en `ExpectDispatches` sur une étape brute.
  `.Needs(…)` retient aussi un échange. Un geste fait **sur** le bot (déplacé, déconnecté) se clôt
  par `HumanCompletion.Event(…).AboutTheBot()` ; sur un autre compte de `Users:*` (banni, exclu), par
  `.AboutAccount(ref)` : sans lui, le dispatch qui porte l'ID de ce compte est écarté comme venant d'un tiers.
  La fenêtre s'ouvre **avant** le déclencheur et se ferme après 2 s sans dispatch de sa portée (15 s au
  plus) ; une alternative reconnue reste un `mismatch` qui la nomme. Exemple complet : `probe.md`, « Modèle
  de scénario ».
- **Un dispatch tardif tombe dans la fenêtre suivante** : une étape qui produit un dispatch et précède une
  fenêtre dont un `Never` ou un ordre peut le voir porte sa **propre fenêtre** (un pin avant un « jamais de
  `CHANNEL_PINS_UPDATE` », un envoi avant un « jamais de `MESSAGE_CREATE` »). Un `Never` vise aussi le
  dispatch précis (`MESSAGE_CREATE` où `type = 6`), pas tout l'event. La fenêtre d'une étape ne peut pas citer
  l'ID que cette étape capture : filtrer sur un autre champ (`content`, `author.id`). Cela vaut aussi
  pour une préparation (`0.x`, `1.0x`).
- **Un silence pendant un geste que rien ne prouve sur le moment** (le tiers écrit dans un salon que le
  bot ne voit pas) : finir le geste sur `Enter`, prouver l'action par une lecture ultérieure dont la
  valeur est capturée (`CaptureIfMatched`), et juger le silence sur une étape `.Needs(…)` de cette
  preuve, par `ExpectDispatchesSince("<étape du geste>", bot, w => …)`. Jamais un `Never` sur l'étape
  `Enter` elle-même : un geste non fait donnerait `match`.
- **Le bot se retire un accès** : ne refuser `VIEW_CHANNEL` qu'à un rôle temporaire sous le sien qu'il
  se donne, avec le retrait en `Cleanup` du don, enregistré après les créations de salons. Jamais au
  bot, à son rôle ni à `@everyone` : sans la vue, il ne peut plus modifier ni supprimer le salon.
- **Une lecture qui suit une écriture sans corps (204) ou un refus ne prouve rien sans elle** : écriture ratée,
  la lecture est quand même `match`. La retenir par `Needs` sur une relecture dont la valeur n'est capturée que si elle
  montre l'état voulu (`CaptureIfMatched`), ou par une `Precondition` placée en fin de scénario (elle bloque **toute**
  la suite). De même un attendu de refus ne vaut que si la permission retirée est relue.
- **Une consigne nomme ce que l'utilisateur voit** : par `Ref`, seulement une ressource de `setup` ou un
  alias configuré (`InstructionTests`). Un salon ou un fil créé par une étape s'écrit en toutes lettres
  (`probe-urNNN-…`) ; sa `Ref` reste dans la complétion, ou, si la complétion ne la cite pas, dans un
  `.Needs(…)` du geste, qui le retient tant qu'elle n'a pas de valeur.
- **Geste dont le point juge la valeur attendue** (`data.id` de la commande choisie) : ne pas finir le
  geste sur cette valeur (`HumanCompletion.Command`), sinon une mauvaise valeur devient une expiration.
  Finir sur le fait le plus large (`HumanCompletion.Event(Dispatch.Named("INTERACTION_CREATE")…).In(salon)`)
  et juger la valeur par l'`ExpectDispatches` de la même étape.
- **Étapes `0.x`** : ce que la procédure suppose (« un DM où l'opérateur a écrit », « un message `$M` du
  bot ») s'écrit en étapes `0.a`, `0.b`… avant l'étape 1, avec leurs `Capture`/`Cleanup` ; ce n'est pas un
  écart. **`--steps 3` n'en lance qu'une partie** : les préconditions, le `Connect` des clients lus et la
  lecture `GET` d'un `Needs` sont ajoutés d'eux-mêmes (voir « Sélection » plus bas) ; les autres `0.x`
  (création, lecture qui ne fait que préparer un rétablissement) se nomment (`--steps 0,3`), sinon les
  étapes qui en dépendent sont `inconclusive` ou rien n'est rétabli.
  Quand **toute la suite** n'a de sens que si une étape apparie (le membre sur lequel la run agit,
  UR-019 0.a, UR-030 0.a), marque-la `.Precondition()` : sinon rien n'est envoyé après elle. Ne la pose pas sur
  une étape dont un `mismatch` est attendu (UR-010, « guild without … ») ni sur une capture dont les
  étapes dépendantes sont déjà `inconclusive`.
  Marque-la aussi quand une étape suivante, ou son nettoyage, **supprimerait un état antérieur au run**
  (ADR 0015 § 7.4) : ban, surnom, timeout, liste de commandes remplacée par un `PUT` (UR-019 14,
  UR-027, UR-028, UR-030, UR-048, UR-051). `--steps` ajoute la garde à toute sélection qui nomme une étape
  qui la suit (avec `Precondition("7")`, une des étapes citées) : `--steps` ne la contourne pas, et le
  `Cost.Destructive` dit qu'elle est ajoutée. La garde lit à part de toute capture dont la suite a besoin :
  une précondition qui lit la capture d'une étape non choisie est écartée, et `plan` l'écrit
  (« left out: … »).
- **Retirer une permission au bot** (permissions, hiérarchie) : jamais de son rôle par le bot. Permission d'un salon : des
  salons temporaires la refusent par overwrite à un rôle temporaire que le bot se donne, et dont le retrait s'exécute
  **avant toute suppression de salon ou de webhook**. Permission de la guilde : un geste humain qui la retire puis la rend,
  chaque étape tenant à une lecture des rôles (`Needs`). Jamais de `DELETE` du rôle géré du bot. Sans rôle à créer,
  l'overwrite d'un salon temporaire peut viser le bot lui-même, tant qu'il ne refuse ni `VIEW_CHANNEL`,
  `MANAGE_CHANNELS`, `MANAGE_ROLES` ni `CONNECT` (le salon reste supprimable). Détail : `probe.md`,
  « Permissions et fonctionnalités de guilde » et « Permissions : overwrites, contenu, mentions ».
- **Un `match` doit démontrer l'hypothèse** : quand un autre état donne la même réponse (un refus faute d'une permission non
  rendue, un 204 sur un compte déjà membre, un 200 qui ignore le champ), l'étape tient à un témoin (`CaptureIfMatched` puis
  `Needs`, ou précondition) ou juge la valeur rendue, avec une alternative nommée.
- **Sélection `--steps` et quotas** : `plan --steps` et `run` ajoutent d'eux-mêmes les préconditions, le
  `Connect` des clients lus et la lecture `GET` d'un `Needs` (« added: … », comptés dans les coûts) ;
  `Precondition("7")` restreint l'ajout aux sélections qui nomment ces étapes. `.OnRequest()` sort une
  étape d'un run sans `--steps` (quota long à revenir, UR-024 3.a et 3.b). `.Costs(Cost.…)` rattache un
  coût à l'étape : il ne compte que si elle est retenue, comme `scenario.CostsOf(…)` (un coût de
  `scenario.Costs(…)` compte toujours).
  Détail : `probe.md`, « Sélection ».
- **Dates, positions, séries refusées** : `FromNow(TimeSpan)` dans un `Json(…)` écrit une date relative à
  l'envoi (timeout d'un membre) ; `CaptureRolePositions(guild, bot, out var p)` puis
  un corps de `Cleanup` `$$"""{{new CapturedArray(p)}}"""` rétablit l'ordre des rôles sous celui du bot ;
  `UntilRefused(refus)` arrête une série au premier 4xx. `Json.Entry(ref, chemin, valeur)` juge l'entrée
  d'un objet indexé par ID, `Json.Item(ref, chemin, valeur)` l'élément d'une **liste** dont l'`id` est celui de
  `ref` (`channels` de `GUILD_CREATE`) ; `Json.BotRoleAtLeast(bot, n)` la position du rôle propre du bot.
- **Étape qui suppose un geste** : un geste passé ou expiré ne bloque rien. Capturer une valeur sur le geste
  (`Capture("guild_id", …)`) et la citer dans le `Scope(...)` des étapes à fenêtre, ou par `.Needs(…)` sur une
  étape `Rest` ; une référence dans un simple `Where` donnerait un `mismatch`. Ne pas retenir ainsi un geste de
  remise en état. Un geste terminé par `Entrée` n'a rien à capturer : `.Confirm(out var fait)`, cité par `Needs`,
  distingue « tenté et refusé par le client » (on juge) de `skip` (`inconclusive`). Un message que l'utilisateur
  crée se relit avant d'agir dessus (`CaptureIfMatched` sur ce qui le prouve). Tester chaque geste passé
  (`GestureDependencyTests`, `PollRunTests`).
- **Précondition que le bot ne crée pas seul** (message d'un tiers, salon forum/media/annonces d'une guilde
  Community) : par défaut, pas de clé de configuration (une clé de `requires` absente fait refuser tout le
  run). Quand le scénario ne peut rien faire sans elle (un compte qui existe sans être membre :
  `Users:OtherBot`, `Users:Second`, UR-003 et UR-019), elle est requise par ce scénario seul. Quand **une
  seule étape** en a besoin, elle est **facultative** (`OptionalChannel`, `OptionalUser`, `OptionalGuild`) : absente de
  `requires`, l'étape est `inconclusive` et le reste tourne ; dis-le par un `Deviation` (`plan` ne la liste
  pas). Les deux se déclarent dans les prérequis du rapport. Sinon, l'étape qui fournit la précondition est
  une capture (`Capture` ou `CaptureIfCreated`) ; si elle échoue, celles qui en
  dépendent sont `inconclusive` d'elles-mêmes. Pour une création refusée dans une guilde non Community,
  l'alternative nommée `guild without the Community feature` (un `mismatch` connu, pas une régression) ;
  pour un salon d'annonces, `guild without the NEWS feature`. Un **salon media** n'est pas créable par un
  bot (400 `50024`, même en Community avec `NEWS`) : les étapes qui en ont besoin sont `inconclusive`.
  Une précondition vérifiable (`0.b` : le message du haut du DM est de `$Operator`) est une attente : si
  elle est fausse, c'est `0.b` qui est en `mismatch`.
- Un message trop ancien (> 14 jours) ne se crée pas : le scénario envoie le snowflake `1` (un ID de 2015
  qui ne nomme aucun message) et le dit dans un `Deviation`.
- **Présences et états vocaux** : les autres membres sont écartés par le socle (règle 14), un scénario
  n'exige donc ni guilde unique ni nombre de membres. Ses index et ses comptes sur `members`,
  `presences` et `voice_states` ne portent que sur le bot et les `Users:*` : s'il lui faut distinguer
  « tous les membres » d'une partie, il exige qu'un compte connu soit membre
  (`UrKnownMembers.Require`). Un compteur de Discord (`approximate_presence_count`) n'est pas
  filtré : le dire par un `Deviation`. Il ne relève jamais `activities` ni `presences` (`Observe`,
  `Observing`) : celles d'un `Users:*` seraient recopiées dans le résumé.

### Convention des attendus

L'attendu d'une étape est ce que **fait le fake** ; ce que Discord a
répondu d'autre et qui reste plausible est une alternative nommée (`guild with NEWS`, `structure checked
first`, `… (the fake before PAR-ERR-03G)` pour l'ancienne réponse du fake…). Un `mismatch` sur une
alternative nommée est une information, pas une régression. Quand une tâche change le fake, **le
scénario suit** : la nouvelle réponse devient l'attendu principal, l'ancienne une alternative
`ScenarioLabels.FormerFake(libellé, tâche)`. Sur une route que le fake **ne fait pas**, l'observation
qui dément le point devient de même l'attendu principal, et ce que le point supposait une
alternative `ScenarioLabels.FormerHypothesis(libellé, date du run)`. Quand l'attendu est une observation ou la cible d'une
correction pas encore faite, l'alternative est `ScenarioLabels.CurrentFakeUntil(libellé, tâche)`
(`… (current fake, before PAR-REST-07B)`) : tableau et lecture dans
[`probe.md`](../../../docs/technical/probe.md), « Résultat attendu d'un run complet ». **La tâche livrée, le
libellé passe à `FormerFake`** : le vérifier dans le code du fake, pas dans la roadmap. Une observation que le
fake ne suit pas est donc **toujours** l'attendu principal, même sans tâche de correction : l'alternative dit
alors en clair ce que fait le fake (UR-009 6.a : 500 code 0 observé, alternative
`BASE_TYPE_REQUIRED, the fake choice`). Une étape **jamais observée** attend au contraire ce que fait le fake
(UR-019 19.b : 403 `50001`, alternative `the guild is hidden`). Quand le **point** et le
**fake** se contredisent (le texte du point dit une chose, le code en fait une autre), l'attendu principal est
ce que fait le code, lu dans le code et ses tests, et le texte du point est l'alternative nommée ; le rapport
signale la contradiction à l'orchestrateur. Quand le fake ne fait pas encore ce que le point
demande (« manque »), l'attendu est le point et l'alternative nomme ce que fait le fake (UR-003 2.c).
Ce que la garde de l'outil interdit (expulser ou bannir le bot ou le propriétaire, un jeton
d'utilisateur) est un `NotAutomated` qui dit pourquoi : ne jamais assouplir la garde pour un
scénario ; un scénario qui en a besoin se signale dans « Tâches à créer » (`architect`).

### Exemple REST pur (UR-004, extrait de `Scenarios/Ur004PatchChannel.cs`)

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

Attendus : `Expect.Status(400).Code(50035).FieldError(path, code, message?)` (`FieldErrorPresent(path)` :
n'importe quelle erreur sur le champ), `.WithBody(path, Json.Is | Null | Present | Absent | AbsentOrNull | Empty | NotEmpty | Omitted | AnyBit | NoBit)`,
`.Or("libellé", Expect.…)`. `WithBody("errors.type", Json.Absent)` attend l'**absence** d'une erreur sur un
champ.

## Recette : analyser un journal (`/probe/analyze UR-NNN <chemin>`)

1. Lis d'abord le résumé `.md` (nettoyé des profils de comptes). Le `.jsonl` garde les **profils des
   comptes de la configuration** (ceux des tiers y sont des traces `dropped: "third-party"` : un
   champ sous une trace n'est pas absent, il n'est pas écrit ; un journal d'avant MP-01T les garde
   en entier) : ne l'interroge que par des **chemins précis** comparés ou relevés
   (`jq 'select(.kind=="rest" and .step=="4.a") | .response_body.type'`, `rg '"step":"4.b"' | jq .status`),
   jamais un corps ou un objet entier (`.response_body`, `.d`, `.recipients`, `.` seul), jamais `cat`, `head`
   ou `rg` qui rend une ligne entière de `rest`/`frame` (chemin absolu fourni ; les journaux sont dans
   `probe-logs/` du checkout principal, ignorés par git).
2. Vérifie que `plan_hash` de `run.start` égale celui de `plan UR-NNN` au commit courant ;
   sinon, signale que le scénario a changé depuis l'exécution.
3. Pour chaque étape : attendu, observé, verdict ; pour un `mismatch`, cite l'alternative
   reconnue et la preuve (`seq`) ; pour un `inconclusive`, la raison et s'il faut relancer
   (`--steps`, avec les étapes `0.x` que `plan UR-NNN --steps …` n'ajoute pas de lui-même).
4. Rapproche chaque écart du « Si différent » du point et des lignes de parité notées
   « à confirmer (UR-NNN) ». Compare au **résultat attendu d'un run complet** du scénario
   ([`probe.md`](../../../docs/technical/probe.md)) : les `inconclusive` d'avance et les `mismatch`
   nommés connus n'en sont pas.
5. **Jamais d'ID brut** dans le rapport : alias seulement. **Jamais de champ de profil d'un compte**
   (`username`, `global_name`, `avatar`, `banner`, `nick`, `clan`, statut ou activité d'une présence…) :
   alias seulement, comme pour les IDs (règle 6 de sûreté). Si le journal contient un jeton en
   clair (le fusible aurait dû l'arrêter), signale-le en tête **sans le recopier** (fichier,
   `seq`) : défaut de masquage à corriger et jeton à régénérer.

**Points de lecture d'un journal qui se connecte à la Gateway** (chemins précis seulement, jamais `.payload` entier) :

- **D'abord** l'`expectation` de sujet `gateway.compression` (UR-060) : `match` si `HELLO` puis `READY` sont arrivés en JSON texte ; `mismatch` si l'outil est retombé sur le flux
  zlib de NetCord (une `observation` « compress=uncompressed » le dit).
- L'ordre des dispatchs se lit **par `s` d'une même connexion**, jamais entre REST et Gateway. Les dispatchs sautés sont dans `skipped` et `observed_text` (`(skipped: GUILD_CREATE ×2)`),
  surtout pour `Frame.Quiet`, qui ne regarde ni eux ni les `op 11` automatiques (`auto: true`). Les frames écartées (`dropped`) : règle 14 de sûreté.
- Un `netcord.log` de niveau `Warning` ou plus signale un écart de seam. `run.end` porte `identify` et `identify_refused`.
- Gestes : entrées `human` (`outcome`, `waited_ms`) ; un `ignored` dit qu'un autre compte ou un autre salon a
  été vu. Un `10062` se lit avec `since_interaction_ms` : au-delà de 3 000, l'étape n'a pas mesuré ce qu'elle
  visait, à relancer. Une étape `NetCord` a en plus un relevé `NetCord`.
- E13 (`X-RateLimit-Remaining` aux étapes 404/403) n'a pas d'étape : les `rest` du JSONL portent `response_headers`, l'analyse les relit.

```bash
jq -c 'select(.kind=="gateway.frame" and .step=="1.a" and .dir=="in") | {seq,conn,shard,op,t,s}'
jq -c 'select(.kind=="gateway.close") | {seq,conn,handle,code,by}'
jq -c 'select(.kind=="expectation" and .subject=="gateway") | {step,verdict,alternative,observed_text,window_ms,evidence}'
jq -c 'select(.kind=="netcord.log")'
jq 'select(.kind=="run.end") | .identify'
```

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

## Tests hors ligne

`tests/Enx.NetCord.Testing.Probe.Tests/` (xUnit v3, `using Xunit` global) : fichiers et appuis dans
[`probe.md`](../../../docs/technical/probe.md), « Tests ». Conventions :

- **Aucun nom de transport ni de source** : ne nomme ni `LiveSession`, ni `HttpClient`, ni `ConfigurationBuilder`
  (le test d'architecture échoue, commentaires et chaînes exceptés). Le transport REST se simule par
  `HttpMessageInvoker` + `StubHandler` ; `ProbeConfiguration.FromPairs` remplace toute source de configuration ;
  les IDs de `Ids` et les jetons de `FakeTokens` sont synthétiques.
- **Temps** : `DelayClock` + `time.CompleteAsync(tâche)` pour toute attente REST (429, pacing, `Wait`) : l'horloge
  n'avance que pour finir un `Task.Delay` de l'outil. Un délai d'expiration (`CancellationTokenSource`) ne la fait pas
  avancer : attends que le serveur simulé soit bloqué, puis `time.Advance`. Aucun garde-fou ne compte des tours :
  c'est une durée réelle (`Stopwatch`). Avec un socket scripté,
  `VirtualTimeTask.CompleteRealAsync(tâche, transports.World)` (ce que fait `GatewayFixture.RunAsync`) : l'horloge
  n'avance que quand l'outil a traité tout ce que le serveur a dit, et saute à la prochaine échéance après 50 ms
  réelles et cinq tours sans usage de l'horloge (MP-TEST-12) : une longue attente virtuelle ne coûte presque rien. Le serveur scripté répond **dans l'envoi**
  du client (`socket.WhenSent(n, …)`, `fixture.Client(…)`), jamais par un `Task.Run` qui attend puis pousse : l'horloge
  le doublerait (MP-TEST-04, 06). Le client NetCord est `ScriptedGatewayClient`, qui passe **par le vrai décorateur**.
  Un nom de lambda `_` seul est un paramètre : pas de `_ =` dedans.
- **Garde** : le `ScriptedTransport` ne la joue pas. Le run complet d'un scénario pose
  `new GatewayFixture { Guarded = true }` et vérifie `fixture.Refusals` vide. Le catalogue est jugé sans rien à
  ajouter (`GuardExceptionTests.Catalog_EveryDeclaredRequest_PassesTheGuard`) ; s'il refuse une capture qu'il
  invente, corriger la valeur qu'il donne, jamais la garde.
- **Avancer à la main** : avant l'avance, **tout** ce qui doit avoir eu lieu à l'instant courant est fait. Le minuteur
  que l'avance doit déclencher est armé (`await fixture.Time.ArmedAsync(délai)` ; une entrée `gateway.wait` ne le prouve
  pas, elle s'écrit avant le `Task.Delay`) **et** aucun autre fil n'a de travail horodaté en cours. Le minuteur armé ne
  suffit que si aucun autre fil ne travaille : avec deux shards, attends aussi l'`op 2` du premier au journal
  (`TestWait.UntilAsync`), sinon l'avance le date avec le second, ou le second réclame le créneau avant lui
  (MP-TEST-07). Les horodatages sont alors exacts : pas de tolérance d'un pas.
- **Jamais d'attente sans borne** : `TestWait.ReceivedAsync`, `WaitForSentAsync`, `ArmedAsync`, `.WaitAsync(TestWait.Guard)`.
  Un journal ou une liste lus pendant qu'un autre fil écrit rendent une copie sous verrou (MP-TEST-05).
- **Debug ET Release** : les suites se lancent dans les deux, et sous charge (`-e DOTNET_PROCESSOR_COUNT=1`), qui fait
  sortir les courses.
- **`IDENTIFY` multiples** : tout test qui en envoie plusieurs par la voie NetCord **sans faire avancer l'horloge
  virtuelle** crée sa fixture avec `spacing: TimeSpan.Zero` (`GatewayCaptureTests.Open` le fait par défaut) ; sinon
  l'attente ne finit jamais et l'hôte de test se bloque. Les tests de l'espacement (`IdentifySpacingTests`) avancent
  `fixture.Time` à la main et lisent `gateway.wait` (`wait_ms`) ; ils filtrent sur la cause `identify-spacing` (le complément
  `identify-spacing-late` s'écrit à part) et attendent la tâche ou le minuteur armé avant chaque avance, jamais un
  `SettleAsync` seul.
- `new GatewayRuntime(…)` sans `IdentifyPacer` en crée un propre : c'est ce que font les tests.
- **Un scénario REST se teste par `PlanReplica`** (`PlanReplica.cs`), le double d'un Discord qui répond à chaque
  étape par son attendu principal : un run complet doit tout apparier (`Mp02AScenarioTests`, une `Theory` sur
  les ID), et `Overrides[étape]` essaie une alternative nommée (le `mismatch` porte son libellé). Un scénario
  qui ajoute une étape l'ajoute à ces tests sans autre écriture ; il y ajoute les cas propres : requête envoyée
  telle que la procédure la dit (corps exact), étape `NotAutomated`, nettoyage inscrit seulement si Discord a
  créé ou accepté. Une série (`Times`) n'est pas répondue : écrire la réplique à la main (`Ur011ScenarioTests`).
- `TestWait.UntilAsync` (`GatewayTestSupport.cs`) : sondage partagé d'une condition rendue vraie par un autre fil.

### Attentes et tests qui ne bloquent jamais (MP-TEST-02)

Un réveil perdu (tester la condition puis lire la version pour s'endormir) bloque `dotnet test` (l'horloge virtuelle ne
bouge pas) et coûte le délai (30 s) dans l'outil réel. Règles :

- **Une attente sur une capture passe par `HandleCapture.WaitUntilAsync(condition, délai, jeton)`**, qui lit la version **avant** d'évaluer
  la condition. Jamais `while (!condition) await WaitForChangeAsync(capture.Version, …)`. `WaitForChangeAsync(version, …)` ne s'appelle
  qu'avec une version lue avant la lecture de l'état (`CollectWindowAsync`) ; le test d'architecture (`LiveSessionIsolationTests`) la limite à
  `WaitUntilAsync` et `CollectWindowAsync`.
- **Tout test qui ne fait pas avancer l'horloge virtuelle** (`ProbeApp.RunAsync` avec `TestServices.Create`, sans `CompleteRealAsync`) porte
  `[Fact(Timeout = …)]` : le délai de garde est réel, il fait **échouer** le test au lieu de bloquer l'hôte. **30 s au plus** (`GatewayWaitTests`,
  `GatewayRunCommandTests`) : à 60 s, `--blame-hang-timeout 60s` tuerait l'hôte avant l'échec propre. **Jamais de `Skip`**, pas de délai réel pour
  faire passer un test.
- **Un arrêt de la run réveille les attentes** : `GatewayRuntime.Fail` appelle les rappels de chaque `HandleCapture` (`OnFail`), et un `IDENTIFY`
  refusé par le budget notifie sa capture. Tout nouveau chemin qui pose `_failure` ou change ce qu'une condition lit appelle `Fail` ou `Notify`, sinon
  l'arrêt attend le délai (30 s en réel).
- Le défaut se teste **de façon déterministe** : la condition de `WaitUntilAsync` déclenche elle-même le changement (`capture.OnClose(…)`) au premier appel
  et rend `false` (`GatewayWaitTests`). Pas de test de contrainte avec 16 clients concurrents : il n'a jamais reproduit la course.

### Commandes de test et de relecture

```bash
dotnet tool restore                                        # une fois par worktree : installe CSharpier
dotnet tool run csharpier format tools/Enx.NetCord.Testing.Probe tests/Enx.NetCord.Testing.Probe.Tests   # + .slnx et Directory.Packages.props s'ils ont changé
dotnet build -c Release                                    # toute la solution, style et analyseurs compris
dotnet test tests/Enx.NetCord.Testing.Probe.Tests          # hors ligne, aucun transport réel
dotnet test --filter "FullyQualifiedName~Architecture"     # le test de la fabrique unique
dotnet tool run csharpier check .
dotnet run --project tools/Enx.NetCord.Testing.Probe -- list
dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-004 [--steps 1,3]
dotnet run --project tools/Enx.NetCord.Testing.Probe -- report <journal.jsonl>   # régénère le .md à côté
```

## Pièges

- **Chaînes brutes interpolées** : `$$"""{"a": {{x}}}"""` ne compile pas (CS9007, une suite de `}` en
  contenu doit être plus courte que le nombre de `$`) : écrire `{{x}} }` avec une espace. Pour un JSON dense
  en tests, construire un `JsonObject`.
- **ID littéral interdit dans un corps** : une chaîne ou un nombre de 15 chiffres ou plus dans les parties
  littérales d'un `Json(...)` est une erreur de plan (passe par un `Ref`). Un masque de permissions s'écrit par le
  trou `{{new PermissionMask(bits)}}` (chaîne décimale sur le fil, `0x…` dans `plan`), jamais en littéral ; un bit
  hors de `NetCord.Permissions` y est refusé.
- **Un `Ref` ne se passe jamais en chaîne** : un trou de route n'accepte que `Ref` et `SecretRef` ; un segment
  littéral fait de chiffres (même `1`) est une erreur de plan, `scenario.Unknown` vaut `1` (un emoji
  écrit `1` se passe donc par `Unknown`).
- **Numéro dans un chemin qui n'est pas un ID** (`answers/5`) : la garde des cibles lit tout segment de
  chiffres autre que `1` comme un ID et la requête ne part pas. Jouer le cas avec `1`, sinon
  `NotAutomated` avec la requête à envoyer à la main (UR-233 7.b) ; la garde ne s'assouplit pas.
- **Emoji dans une chaîne** : `{{new EmojiText(emoji, "nom")}}` part en `<:nom:id>` et se juge par
  `Json.Kept(préfixe, emoji)` ou, réduit, par `Json.Is("… :nom:")`.
- **Nettoyage** : il passe toujours par le registre (`Cleanup`, `CleanupEach`, ressources temporaires), jamais par
  une étape de suppression finale ; la suppression est inscrite **avant** toute écriture au journal (`probe.md`,
  « Exécution d'un scénario »).
- **Journal** : un champ de `fields` ne peut pas s'appeler `seq`, `at`, `kind` ni `step` (`ArgumentException`).
- **Date relative au run** : un plan est statique. Pour « maintenant + 5 min », créer une invitation
  (`max_age` 300) sur un salon temporaire, capturer son `expires_at` (le code en `CaptureSecret`, supprimé au
  nettoyage) et l'envoyer tel quel (UR-030, UR-028 étape 4).

## Où lire le reste

| Sujet | `probe.md` |
| --- | --- |
| Dossiers, types et fichiers | « Projet et dossiers » |
| Commandes, codes de sortie | « Commandes » |
| Fabrique unique, garde de session | « Fabrique unique et garde de session » |
| Clés et refus de configuration | « Configuration » |
| Contrôles avant `run`, confirmation, `doctor`, `sweep` | « Contrôles avant exécution » |
| Transport REST, cibles, débit | « Transport REST » |
| Langage des scénarios, coûts, plan | « Modèle de scénario » |
| Exécution et nettoyage | « Exécution d'un scénario » |
| Capture Gateway : voies, fenêtres, `IDENTIFY`, gardes, payloads de tiers | « Capture Gateway » |
| Entrées du journal, masquage, résumé | « Journal » |
| Résultat attendu d'un run complet, par scénario | « Résultat attendu d'un run complet » |
| Écarts avec l'ADR, MP-04B à MP-06 | « Écarts avec l'ADR 0015 », « À implémenter » |
