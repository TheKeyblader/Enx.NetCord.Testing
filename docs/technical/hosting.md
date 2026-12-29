# Hosting et interactions HTTP — conception interne

> Domaine : le package `Enx.NetCord.Testing.Hosting`, et ce que le cœur gagne pour lui : API de branchement,
> signature Ed25519, voie HTTP des interactions. Décision : [ADR 0010](../adr/0010-hosting-integration.md) (proposée).
> Tenu par l'`interactions-implementer` ([README](README.md)).

**Livré : les projets et les paquets (« Lot préparatoire »), et la signature (« Signature Ed25519 »), interne au
cœur.** Le reste de ce fichier est « à implémenter », lot par lot : chaque lot récrit sa section au présent, telle que
le code est livré, et retire sa ligne du tableau des lots. « § N » désigne une section de l'ADR 0010.

## Lots

Chaque lot n'écrit que dans le périmètre que les permissions de son agent ouvrent déjà (`.opencode/agents/`) : rien
à y changer. Ce qu'aucun implementer ne peut écrire (paquets, `csproj` de tests, `.slnx`) est livré par M5-00.

| Lot | Agent | Contenu | Écrit dans | Dépend de |
| --- | --- | --- | --- | --- |
| M5-01A | `gateway-implementer` | API de branchement du cœur : `Token`, `PublicKey`, `Create…Configuration` | `src/Enx.NetCord.Testing/FakeDiscord.cs`, `Gateway/GatewayClientFactory.cs`, `tests/Enx.NetCord.Testing.Tests/{Gateway,Facade}/`, [`gateway.md`](gateway.md) (« Fabriques », « À implémenter ») ; **pas** ce fichier | — |
| M5-01 | `interactions-implementer` | package Hosting : `AddFakeDiscord`, `UseFakeDiscord`, gardes, cycle de vie | `src/Enx.NetCord.Testing.Hosting/` (code ; le `csproj` est celui de M5-00), `tests/Enx.NetCord.Testing.Tests/Hosting/`, ce fichier (dont la section de M5-01A), `docs/parity/interactions.md` | M5-01A |
| M5-02 | `interactions-implementer` | voie HTTP : `PostAsync`, `PingAsync`, `EndpointStatusCode`, retenue des routes à jeton | `src/Enx.NetCord.Testing/{Interactions,State,Serialization}/`, `Rest/Routes/{Webhooks,Interactions}/`, `tests/Enx.NetCord.Testing.Tests/{Interactions/Http,Rest/Interactions,Architecture}/`, ce fichier, [`interactions.md`](interactions.md), [`state.md`](state.md), `docs/parity/{interactions,errors}.md` | M5-01A, M5-01 |
| M5-03 | `test-engineer` | samples : host réel du bot Gateway, bot HTTP | `samples/` (dont les `csproj` ; le `.slnx` est celui de M5-00) | M5-01, M5-02 |
| PAR-SEAM-05 | `parity-auditor` | seams Hosting dans « Seams NetCord surveillés » de `sources.md` | `docs/parity/sources.md` | M5-01 |

- M5-02 dépend **fermement** de M5-01 : ses tests passent par un host, et les deux lots écrivent dans ce fichier.
- **Section de M5-01A.** Le `gateway-implementer` n'écrit pas ici : il décrit ce qu'il livre dans `gateway.md`. M5-01,
  qui consomme cette API, remplace alors « API de branchement du cœur » par un renvoi à `gateway.md`.
- M5-02 n'a besoin d'aucun fichier du pipeline REST : `RouteBinding` se construit avec un `RestRouteHandler`
  asynchrone depuis `WebhookRoutes`.
- Les lots qui écrivent dans `State/` ou `FakeDiscord.cs` suivent la règle n° 2 d'`AGENTS.md`.

### Lot préparatoire — livré (M5-00)

Projets, paquets et squelettes, sans code de la lib :

| Fichier | Contenu |
| --- | --- |
| `Directory.Packages.props` | épingle `Microsoft.AspNetCore.TestHost` et `Microsoft.AspNetCore.Mvc.Testing` en `10.0.14` (le train des `Microsoft.Extensions.*`), `libsodium` en `1.0.22` (la version que NetCord épingle pour ses tests, `netcord` @ `92e737c`) |
| `src/Enx.NetCord.Testing.Hosting/Enx.NetCord.Testing.Hosting.csproj` | référence le cœur et `NetCord.Hosting`, rien d'autre : ce sont les deux seules dépendances du paquet produit, sans `FrameworkReference` |
| `tests/Enx.NetCord.Testing.Tests/Enx.NetCord.Testing.Tests.csproj` | référence les trois projets de `src/`, `NetCord.Hosting.Services`, `NetCord.Hosting.AspNetCore`, `Microsoft.AspNetCore.TestHost`, `libsodium` et le framework `Microsoft.AspNetCore.App`. Pas de `Microsoft.Extensions.Hosting` : le framework partagé ASP.NET le fournit, une référence directe y serait redondante (NU1510) |
| `samples/SampleHttpBot/SampleHttpBot.csproj` | `Sdk="Microsoft.NET.Sdk.Web"` ; `NetCord.Hosting.Services`, `NetCord.Hosting.AspNetCore`, `libsodium`. `WarnOnPackingNonPackableProject` y est faux : le SDK Web, contrairement au SDK simple, avertit quand `dotnet pack` de la solution écarte un projet non packable |
| `samples/SampleHttpBot/Program.cs` | squelette : une application web vide, sans client NetCord, et `public partial class Program;` pour `WebApplicationFactory<Program>` ; M5-03 l'écrit |
| `samples/SampleHttpBot.Tests/SampleHttpBot.Tests.csproj` | importe `tests/TestProject.props` ; référence `SampleHttpBot`, le cœur, le package Hosting et `Microsoft.AspNetCore.Mvc.Testing` ; aucun test avant M5-03 |
| `Enx.NetCord.Testing.slnx` | contient les deux projets du sample HTTP, dans `/samples/` |

- `libsodium` et les paquets ASP.NET ne sont **jamais** des dépendances de `src/` (§ 5). Le projet de test du sample
  reçoit `libsodium` par sa référence au bot, bibliothèque native comprise
  (`runtimes/<rid>/native/` de son dossier de sortie).
- La `ProjectReference` de `samples/SampleBot.Tests` vers le package Hosting revient à M5-03.
- Tant que `SampleHttpBot.Tests` est vide, `dotnet test` affiche « No test is available » pour lui et sort avec le
  code 0 : ni la commande ni la CI n'échouent.

## Seams NetCord vérifiés

Référence `netcord` @ `92e737c` ; `Hosting/**` et les fichiers cités sont identiques au tag `1.0.0-beta.30`.

| Seam | Fichier | Ce qui est vérifié |
| --- | --- | --- |
| Options → client | `Hosting/NetCord.Hosting/{Rest/RestClient,Gateway/GatewayClient,Gateway/ShardedGatewayClient}ServiceCollectionExtensions.cs` | `AddOptions<T>().BindConfiguration("Discord").PostConfigure(délégué du bot)` ; le client est un singleton construit de `IOptions<T>.Value` ; `RestClient` d'un host Gateway est `client.Rest` ; chaque `AddDiscord…` enregistre `IOptions<IDiscordOptions>` |
| Jeton | `Hosting/NetCord.Hosting/ConfigurationHelper.cs`, `ITokenFactory.cs` | `ParseToken` rend `ITokenFactory.CreateToken(texte)` si le service existe (`GetService` : le dernier enregistré), sinon `BotToken` ou `BearerToken` ; un jeton qui n'est pas `IEntityToken` fait lever la fabrique du client Gateway |
| Options Gateway | `Gateway/GatewayClientOptions.cs` | `Token` `[Required]`, `PublicKey`, `AutoStartStop`, et chaque propriété de `GatewayClientConfiguration` **sauf `Logger`** : `CreateConfiguration` impose `GatewayMicrosoftExtensionsLogger` (`ILogger<GatewayClient>`, aussi `IRestLogger`) |
| Options shardées | `Gateway/ShardedGatewayClientOptions.cs` | chaque seam sous deux formes, valeur et fabrique par shard ; les deux à la fois ⇒ `InvalidOperationException` « Cannot specify both … » ; `MaxConcurrency`, `ShardRange`, `TotalShardCount` ; pas de journal |
| Options REST | `Rest/RestClientOptions.cs` | `Token` facultatif, `PublicKey`, `Hostname`, `Version`, `RequestHandler`, `DefaultRequestProperties`, `RateLimitManager` |
| Démarrage | `Gateway/GatewayClientHostedService.cs`, `ShardedGatewayClientHostedService.cs` | `StartAsync` inscrit les handlers puis attend `client.StartAsync()` si `AutoStartStop` (vrai par défaut) ; `StopAsync` appelle `CloseAsync` |
| Commandes | `Hosting/NetCord.Hosting.Services/ApplicationCommands/ApplicationCommandServiceHostedService.cs` | au démarrage, un `ApplicationCommandServiceManager` des services dont `AutoRegisterCommands` n'est pas faux (aucun : rien n'est envoyé) et **un** `RegisterCommandsAsync` global, avec le `RestClient` du conteneur, dont le jeton doit être `IEntityToken` |
| Exécution | `…/ApplicationCommands/ApplicationCommandInteractionHandler.cs`, `ApplicationCommandResultHandler.cs` | un scope par interaction, pré-exécution, `service.ExecuteAsync`, puis *result handler* : un `IFailResult` est journalisé et renvoyé par `SendResponseAsync(Message(failResult.Message))` ; le même handler sert Gateway, shardé et HTTP |
| HTTP | `Hosting/NetCord.Hosting.AspNetCore/HttpEventParser.cs`, `IHttpInteractionParser.cs`, `IHttpInteractionProcessor.cs` | `PublicKey` absent ⇒ `InvalidOperationException` ; lit `X-Signature-Ed25519`, `X-Signature-Timestamp` et **`request.ContentLength`** octets ; valide `timestamp ‖ corps` ; en-tête absent ou signature fausse ⇒ 401 ; `PingInteraction` ⇒ `Pong` écrit par NetCord ; type inconnu ⇒ 400 ; le répondeur (`HttpInteractionParser.GetData`) copie le callback dans le corps, appelle `Response.CompleteAsync()` et **rend la main au module**, qui poursuit sans attendre que le client ait lu |
| Validateur | `NetCord/Rest/HttpEventValidator.cs`, `NetCord/Libsodium.cs`, `NetCord/NetCord.csproj` | clé de 64 caractères hexadécimaux, signature de 128 ; `crypto_sign_ed25519_verify_detached` par `LibraryImport("libsodium")` ; **aucune** `PackageReference` vers libsodium (`Documentation/guides/installing-native-dependencies.md` : à la charge du bot) |
| `PING` | `NetCord/PingInteraction.cs`, `NetCord/IInteraction.cs` | le constructeur déréférence `user` (ou `member` avec `guild_id`) et énumère `entitlements` : un `PING` sans eux fait lever NetCord |
| Sans Hosting.AspNetCore | `NetCord/Rest/HttpInteractionFactory.cs` | `Create(octets, répondeur, client)` et `HttpEventValidator` sont publics : un endpoint écrit à la main suit le même protocole |

BCL : `Microsoft.NETCore.App.Ref` 10.0.16 et 11.0.1 (`System.Security.Cryptography.xml`) n'ont aucun type Ed25519.

## Hypothèses

H1 à H3 sont **vérifiées dans les sources .NET 10** (`dotnet/runtime` et `dotnet/aspnetcore`, tag `v10.0.0`) ; leurs
tests restent, comme gardes de dérive.

| # | Point | Statut | Lot qui le prouve ou le consigne |
| --- | --- | --- | --- |
| H1 | `IHostedLifecycleService` : `StartingAsync` de tous les services, puis tous les `StartAsync`, puis `StartedAsync` ; une exception de l'un sort de `host.StartAsync()` (seule : telle quelle ; plusieurs, avec `ServicesStartConcurrently` : `AggregateException`) ; le jeton passé aux services est annulé à `HostOptions.StartupTimeout` | vérifié (`Microsoft.Extensions.Hosting/src/Internal/Host.cs`, `StartAsync`) | M5-01, test |
| H2 | `TestServer` transmet `Content-Length` d'un `ByteArrayContent` | vérifié (`Hosting/TestHost/src/ClientHandler.cs` : lit `Content.Headers.ContentLength`, recopie les en-têtes du contenu) | M5-02, test |
| H3 | `TestServer` publie la réponse à la première écriture du corps ou à `CompleteAsync`, avant la fin du handler, et **réveille le client sur un autre fil** (`TaskCompletionSource` à `RunContinuationsAsynchronously`) | vérifié (`Hosting/TestHost/src/HttpContextBuilder.cs`) ; c'est la course que règle « Livraison en cours » | M5-02, tests de la retenue |
| H4 | `X-Signature-Timestamp` : secondes Unix en décimal | hypothèse (non documenté) | UR-220 |
| H5 | `User-Agent: Discord-Interactions/1.0 (+https://discord.com)` | hypothèse (non documenté) | UR-220 |
| H6 | Payload du `PING` : `id`, `application_id`, `type`, `token`, `version`, `user` (utilisateur système de Discord), `entitlements: []`, `authorizing_integration_owners: {}`, `app_permissions`, `attachment_size_limit` | hypothèse ; `overview.mdx` ne montre que `type` | UR-220 |
| H7 | Corps d'une réponse hors 2xx jamais lu ; 2xx sans corps = pas de réponse inline | 202 sans corps documenté (`receiving-and-responding.mdx`) ; le reste : hypothèse | UR-220 |
| H8 | Contrôle de routine de Discord : signature bien formée d'une autre clé | documenté sans détail (`overview.mdx`) | — |
| H9 | Une route à jeton reçue alors que la réponse inline n'est pas encore traitée ⇒ `10015` chez Discord ; le fake la retient à la place tant que la livraison est en cours | `10015` avant toute réponse : ADR 0007, § 5 ; l'ordre réseau, lui, n'est pas reproductible : décision du fake | UR-219 |

Points utilisateur : UR-217 (signature managée, clé dérivée), UR-218 (API publique, packages, webhook events), UR-219
(démarrage, erreurs, attente), UR-220 (forme des requêtes HTTP de Discord).

## API de branchement du cœur — à implémenter (M5-01A)

Cinq membres publics de `FakeDiscord` (§ « API publique »), sans logique nouvelle : ils ouvrent ce que les fabriques
font déjà. Le `gateway-implementer` rend compte de ce lot dans `gateway.md` ; cette section est remplacée par un
renvoi dans M5-01 (« Lots »).

| Membre | Rend |
| --- | --- |
| `Token` | l'instance `BotToken` du fake, typée `IEntityToken` ; lisible après la fermeture |
| `PublicKey` | `InteractionSigningKey.PublicKey` de la paire du fake (« Signature Ed25519 »), 64 caractères hexadécimaux minuscules ; calculée une fois, à la première lecture ; lisible après la fermeture |
| `CreateRestClientConfiguration(configuration)` | `RestClientFactory.CreateConfiguration` (hôte, handler et gestionnaire de quotas neufs) plus `Version`, `DefaultRequestProperties` et `Logger` de l'appelant : la fonction privée `CreateRestConfiguration` de `GatewayClientFactory`, à partager |
| `CreateGatewayClientConfiguration(configuration)` | `GatewayClientFactory.CreateConfiguration` |
| `CreateShardedGatewayClientConfiguration(configuration)` | `GatewayClientFactory.CreateShardedConfiguration` |

- Les trois méthodes lèvent `ObjectDisposedException` sur un fake fermé et ne modifient pas leur argument.
  `CreateGatewayClient(c)` reste `new GatewayClient(Token, CreateGatewayClientConfiguration(c))`.
- XML docs : une configuration par client (le client dispose le handler reçu) ; chaque appel crée des instances
  neuves ; un client construit sans `discord.Token` s'identifie, mais `WaitForReadyAsync(client)` et les commandes
  ciblées le refusent (`ArgumentException`).
- **À vérifier** : un provider créé puis jamais utilisé (`FakeGatewayServer.CreateProvider` l'ajoute à sa liste) ne
  doit ni retenir `FlushAsync` ni compter dans un diagnostic. `IOptionsMonitor` peut recréer des options, donc un
  provider orphelin par host. Un test le fige.
- Tests : les configurations rendues donnent des clients équivalents à ceux des fabriques (connexion, `READY`, REST,
  reconnexion sans délai, barrière) ; la garde `GatewayConfigurationTests.ConfigurationTypes_PublicProperties_AreAllKnownToTheFactory`
  reste la seule liste de propriétés.
- Le lot retire de `gateway.md` (« À implémenter ») ce qu'il livre du renvoi « M5-01A, M5-01 » et décrit les membres dans
  « Fabriques ».

## Signature Ed25519

Dossier `src/Enx.NetCord.Testing/Interactions/Http/`, tout est interne. Aucun code de la lib ne s'en sert encore :
M5-01A publie la clé, M5-02 signe les requêtes.

**`Ed25519`** (statique) signe, sans vérifier : `CreateKey(graine)` rend une `Ed25519.Key` (scalaire, préfixe, clé
publique), `Sign(clé, message)` rend 64 octets. Transcription de la
[RFC 8032](https://www.rfc-editor.org/rfc/rfc8032), § 5.1, avec `BigInteger` et `SHA512` / `IncrementalHash` de la
BCL, sans réflexion. Elle n'est **pas à temps constant** et ne protège pas la clé : elle ne sert qu'à signer de
fausses requêtes avec une clé jetable, sa XML doc l'interdit ailleurs.

- Constantes : `p = 2^255 − 19` ; `L = 2^252 + 27742317777372353535851937790883648493` ; `d = −121665 / 121666 mod p`
  et le point de base `B`, écrits en décimal comme dans la table 1 du § 5.1 (`TwoD` garde `2·d`, seule forme utile).
- Points en coordonnées étendues, une seule addition, complète (§ 5.1.4), qui sert aussi au doublement ;
  multiplication scalaire par doublements et additions, depuis le bit de poids fort.
- Clé (§ 5.1.5) : `h = SHA-512(graine)` ; `a` = les 32 premiers octets, petit-boutistes, bornés (trois bits bas à 0,
  bit 255 à 0, bit 254 à 1) ; `préfixe` = les 32 suivants ; clé publique `A = encode([a]B)`. Une graine qui n'a pas
  32 octets lève `ArgumentOutOfRangeException`.
- Signature de `M` (§ 5.1.6) : `r = SHA-512(préfixe ‖ M) mod L` ; `R = encode([r]B)` ;
  `k = SHA-512(R ‖ A ‖ M) mod L` ; `S = (r + k·a) mod L` ; résultat `R ‖ S`. `encode` : `y` sur 32 octets
  petit-boutistes, bit de poids fort = bit bas de `x`.

**`InteractionSigningKey`** est la paire de clés, calculée une fois, à la première lecture, quel que soit le fil :
la construire ne coûte rien.

| Membre | Rend |
| --- | --- |
| `ForApplication(applicationId)` | la paire du fake ; graine = `SHA-256(UTF-8("Enx.NetCord.Testing/ed25519/v1/" + ID d'application en décimal))` |
| `ForeignTo(applicationId)` | la clé étrangère (signature `Invalid`) : même texte, suffixe `/invalid` |
| `PublicKey` | la clé publique, 64 caractères hexadécimaux minuscules |
| `Sign(timestamp, body)` | la valeur de `X-Signature-Ed25519` pour `UTF-8(timestamp) ‖ body`, 128 caractères hexadécimaux minuscules |

**Coût** (mesure ponctuelle, Release, corps de 2 Kio) : environ 1 ms par signature, 4,5 ms pour la première, compilation
JIT comprise ; autant pour la clé publique, une fois par paire. Une table de multiples de `B` n'est donc pas nécessaire ;
c'est le repli si ce coût devait gêner.

**Tests** (`tests/Enx.NetCord.Testing.Tests/Interactions/Http/`) : `Ed25519Tests`, sans bibliothèque native, vérifie clé
publique et signature sur les vecteurs de la RFC 8032, § 7.1 (TEST 1, 2, 3, 1024 et SHA(abc)).
`InteractionSigningKeyTests` passe par `HttpEventValidator` de NetCord (`libsodium`) : signature acceptée, sur une
interaction réaliste et sur 64 paires et corps de tailles différentes ; refusée si un octet du corps, de l'horodatage
ou de la signature change, ou si la clé est l'étrangère. Il fixe aussi le déterminisme et le texte des graines.

## Package Hosting — à implémenter (M5-01)

Projet (réduit par M5-00) : références au cœur et à `NetCord.Hosting`, rien d'autre. Aucune `PackageReference`
`Microsoft.Extensions.*` : `IHostedLifecycleService`, `IPostConfigureOptions<T>`, `IServiceCollection` et
`IServiceProviderIsService` viennent par `NetCord.Hosting` (`Microsoft.Extensions.Hosting.Abstractions`,
`Options.ConfigurationExtensions`, `Options.DataAnnotations`). Une classe publique, `FakeDiscordHostingExtensions`,
namespace `Enx.NetCord.Testing` ; le reste est interne.

### `AddFakeDiscord(services, discord)`

Dans l'ordre :

1. arguments non nuls ; `discord.ThrowIfDisposed` n'étant pas public, un fake fermé échoue à la première
   `Create…Configuration`, au premier `PostConfigure` ;
2. un `FakeDiscord` déjà enregistré dans `services` : le même ⇒ retour sans effet ; un autre ⇒
   `InvalidOperationException` « Another FakeDiscord is already wired to this host: a host is wired to one fake. » ;
3. aucun descripteur de type `IOptions<IDiscordOptions>` ⇒ `InvalidOperationException` « The host registers no
   NetCord.Hosting client: call AddFakeDiscord after AddDiscordGateway, AddDiscordShardedGateway or AddDiscordRest.
   A client built by hand is wired with FakeDiscord.CreateGatewayClient, CreateShardedGatewayClient or
   CreateRestClient instead. » ;
4. enregistrements : l'instance du fake (singleton donné : le conteneur ne la dispose pas) ; un `ITokenFactory`
   qui rend `discord.Token` quel que soit le texte ; un `IPostConfigureOptions<T>` par type d'options ; le service
   de cycle de vie. Aucune liste de clients n'est notée ici : elle est lue au démarrage (« Cycle de vie »).

`UseFakeDiscord(builder, discord)` est `builder.ConfigureServices((_, services) => services.AddFakeDiscord(discord))` :
ses refus sortent de `Build()`.

### Recopie dans les options

Chaque `PostConfigure` construit une configuration d'entrée avec ce que le bot a posé, appelle le cœur, puis recopie.
Le journal de la configuration rendue n'a pas de place dans les options : il est abandonné (§ 1).

| Options | Entrée donnée au cœur | Recopié depuis la configuration rendue | Posé à part |
| --- | --- | --- | --- |
| `GatewayClientOptions` | `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer`, `RestClientConfiguration` | `WebSocketConnectionProvider`, `Compression`, `Hostname`, `RestClientConfiguration`, `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` | `Token` = `discord.Token.RawToken`, `PublicKey` |
| `ShardedGatewayClientOptions` | les mêmes, valeur ou fabrique réunies en fabrique ; `MaxConcurrency`, `ShardRange`, `TotalShardCount` | les `…Factory` de transport et de temps, `Hostname`, `RestClientConfiguration`, `MaxConcurrency`, `TotalShardCount` | `Token`, `PublicKey` ; les propriétés **valeur** correspondantes remises à `null` |
| `RestClientOptions` | `Version`, `DefaultRequestProperties` | `Hostname`, `RequestHandler`, `RateLimitManager` | `Token`, `PublicKey` |

- **Shardé.** NetCord refuse une valeur et sa fabrique ensemble : après la recopie, seule la fabrique reste. Si le
  bot avait posé les deux pour un même seam, la paire est laissée telle quelle, pour que NetCord lève son erreur
  comme en production.
- **Journal REST.** `RestClientConfiguration.Logger` reste celui du bot, `null` sinon : NetCord se rabat alors sur
  le journal du client, qui est un `IRestLogger`.
- Options nommées : seul le nom par défaut, celui de NetCord.Hosting.
- Chaque `PostConfigure` retient ce qu'il a posé, par instance d'options, pour la garde.

### Cycle de vie (`IHostedLifecycleService`)

- **Clients du host, lus au démarrage.** `IServiceProviderIsService.IsService` pour `GatewayClient`,
  `ShardedGatewayClient` et `RestClient` : la liste est celle du conteneur **construit**, donc un client ajouté
  après `AddFakeDiscord` y est. Repli pour un conteneur tiers qui n'offre pas ce service : les trois types sont
  tenus pour présents (relire des options inutilisées est sans effet).
- **`StartingAsync` : garde.** Pour chaque client du host, relit `IOptions<T>.Value` (`RestClientOptions` dès que
  `RestClient` est un service, qu'il vienne d'`AddDiscordRest` ou du client Gateway) et compare ce que le
  `PostConfigure` y a posé (provider ou fabrique, `Hostname`, `RequestHandler`, `RestClientConfiguration`, `Token`,
  `PublicKey`) ; vérifie que l'`ITokenFactory` résolue est celle du fake. Sinon `InvalidOperationException` « The
  NetCord options of the host no longer carry the transport of the fake ({type}.{property}): something configured
  them after AddFakeDiscord. Call AddFakeDiscord last. ». Rien n'est encore connecté. Un `AddDiscordGateway` posé
  après `AddFakeDiscord` passe la garde si son délégué ne touche pas au transport, et la déclenche sinon.
- **`StartedAsync` : prêt.** Pour `GatewayClient` puis `ShardedGatewayClient`, s'ils sont des services et que
  `AutoStartStop` vaut vrai : `discord.Gateway.WaitForReadyAsync(client, cancellationToken)`. Son exception
  (close codes compris) sort telle quelle. Un host REST seul n'attend rien.
- **Borne de l'attente.** Le jeton reçu est celui de `host.StartAsync(ct)` lié à `HostOptions.StartupTimeout`
  (infini par défaut ; H1). Un test qui démarre le host passe son jeton. Un host que le test ne démarre pas
  lui-même (`WebApplicationFactory`, sans jeton) se borne par
  `services.Configure<HostOptions>(o => o.StartupTimeout = …)` : c'est le garde-fou du développeur, hors du fake,
  qui n'a pas de délai réel. À l'annulation, le message de `WaitForReadyAsync` dit ce qui n'est pas au repos
  (ADR 0009, § 7) ; l'écrire dans la XML doc d'`AddFakeDiscord`.
- Les quatre autres méthodes ne font rien : l'arrêt est celui de NetCord.Hosting (`CloseAsync`).

### Tests (`tests/Enx.NetCord.Testing.Tests/Hosting/`)

Host Gateway : prêt au retour de `StartAsync`, `PUT` des commandes dans `Recorded`, `DispatchAsync` jusqu'au module
(`hosting:gateway`, `services:minimal-api` avec `host.AddSlashCommand`), commande texte par message seedé,
`Disconnect(code, clientDuHost)` puis reprise, exception d'un module rendue en message par le *result handler*.
Jeton de la configuration ignoré : `client.Token` est `discord.Token`. Seams de temps du bot gardés. Refus : appel
avant `AddDiscordGateway`, host sans NetCord.Hosting, deux fakes, `ConfigureDiscordGateway` posé après (garde),
**client ajouté après** (`AddDiscordRest`, `AddFakeDiscord`, puis `AddDiscordGateway(o => o.Hostname = …)` : garde ;
le même sans toucher au transport : branché et attendu), intent privilégié non activé (4014 dans le message),
jeton de démarrage annulé pendant l'attente (message de la barrière ; annulé par le test, sans délai réel).
`AutoStartStop` faux. `AutoRegisterCommands` faux :
aucun `PUT`. Shardé (`hosting:sharded`) : un shard par défaut
sans `GET /gateway/bot`, trois shards sans attente réelle, `Disconnect` sur un shard. Host REST seul : `RestClient`
branché, `IOptions<IDiscordOptions>.Value.PublicKey`. Fake fermé avant le host : pas de blocage. **Garde de dérive** :
les propriétés publiques des trois types d'options comparées à la liste connue de la recopie.

## Voie HTTP — à implémenter (M5-02)

`InteractionRequest.PostAsync` et `FakeDiscordInteractions.PingAsync` mènent au même chemin interne, dans l'ordre :

1. arguments (`client`, `requestUri` non vide, `Signature` défini : `ArgumentOutOfRangeException` sinon) ; fake non
   fermé ; jeton d'annulation ;
2. création dans l'état, voie `InteractionDelivery.Http` (aucun dispatch Gateway) : `Materialize` pour une requête,
   avec ses refus locaux habituels ; pour le `PING`, une opération d'état propre, sans salon ni utilisateur du test ;
3. les octets du payload unique ; horodatage = secondes Unix de l'horloge du fake, en décimal invariant ;
4. signature de `UTF-8(horodatage) ‖ octets` : `Valid` avec la paire du fake, `Invalid` avec la clé étrangère,
   `Missing` sans aucun des deux en-têtes ;
5. `POST` : `ByteArrayContent` (`Content-Type: application/json`, `Content-Length` fixé), `X-Signature-Ed25519` en
   hexadécimal minuscule, `X-Signature-Timestamp`, `User-Agent` (H5) ; `SendAsync` avec `ResponseContentRead` : il
   ne revient qu'une fois le corps **entièrement** reçu, donc la réponse terminée par l'endpoint. Le répondeur de
   NetCord la termine avant de rendre la main ; un endpoint écrit à la main qui écrit le corps sans le terminer,
   puis attend un followup, se bloque (« Handler qui attend… »). Une exception du transport, dont celle que
   `TestServer` relance de l'application, sort telle quelle, sauf appels retenus (« Livraison en cours ») ;
6. statut noté **avec l'interaction** (observation, comme `HandlerFaults` : ni fait ni dispatch, mais elle réveille
   les attentes) : `InteractionResult.EndpointStatusCode`, aussi rendu par `GetResult` ;
7. `Valid`, 2xx et corps non vide ⇒ entrée inline existante `(interactionId, contentType, octets)`, multipart
   compris ; 2xx et corps vide ⇒ rien (le bot répond par REST). Hors 2xx ou hors `Valid`, le corps n'est jamais lu ;
8. **règlement de la livraison**, dans un `finally` qui couvre les étapes 5 à 7 : les appels retenus sont libérés ;
9. `Valid` et statut hors 2xx ⇒ `InvalidOperationException` « The interactions endpoint answered {status} to the
   validly signed interaction {id}. », suivie pour 401 de « The host does not verify signatures with the public key
   of this fake: call AddFakeDiscord(discord), or give the bot discord.PublicKey. » ;
10. `TakeResult`.

- **`PING` dans l'état** : interaction de type 1 ; la règle `rule:callback-type` y accepte 1 seul, tout autre type
  est refusé 400 `50035` « Value must be one of (1,). », gardé dans `RejectedCallbacks`. Les routes à jeton lui
  appliquent leurs règles ordinaires. Payload : H6 ; `user` et `entitlements` sont nécessaires à NetCord.
- **Barrière** : la réponse réglée. Un appel retenu est libéré à cet instant et reprend sur le pool : il peut finir
  après le retour de `PostAsync`. Tout ce que le bot fait après avoir répondu s'attend par
  `Interactions.WaitForAsync(id, r => …)` ; l'écrire dans la XML doc de `PostAsync`, avec la règle de l'étape 5 :
  un endpoint termine sa réponse HTTP avant d'attendre une route à jeton.
- **Délai de 3 s** : inchangé, comparé sur l'horloge du fake à l'entrée inline.

### Livraison en cours : retenue des routes à jeton

Pourquoi : le répondeur de NetCord rend la main au module dès `CompleteAsync()`, et `TestServer` réveille le test
sur un autre fil (H3). Sans retenue, le followup qui suit un `defer` arrive avant l'étape 7 et reçoit `10015`.

- **État.** L'interaction de voie `InteractionDelivery.Http` naît **en livraison** : un drapeau, un signal
  (`TaskCompletionSource` à `RunContinuationsAsynchronously`, créé par une fabrique unique, comme
  `NewInteractionObservation` : la garde `Architecture/AsynchronousContinuationsTests` le contrôle) et la **trace**
  des appels retenus (`METHOD template`) : toute requête retenue pendant la livraison y reste, qu'elle attende
  encore, qu'elle ait été libérée ou que son appel REST ait été annulé ; elle ne sert qu'au diagnostic. Les voies
  directe et Gateway, transport `Http` de `ExecuteAsync` compris, ne sont jamais en livraison : leur réponse inline
  est appliquée dans le répondeur, avant le retour au handler.
- **Qui est retenu.** Une requête à l'une des sept routes à jeton que `ResolveInteractionTokenUnderLock` refuserait
  `NotAcknowledged` alors que son interaction est en livraison. Donc jamais : un jeton inconnu ou expiré (`50027`),
  une interaction déjà répondue (par l'entrée inline ou par la route de callback), une requête refusée par sa forme
  (la validation précède le handler), la route de callback `POST /interactions/{id}/{token}/callback`.
- **Où.** Dans les handlers de `WebhookRoutes`, pour un webhook qui est l'application : une opération d'état rend
  le signal ou `null` sous le verrou, en inscrivant l'appel dans la trace ; **l'inscription lève le signal de
  réveil des attentes** (`SignalInteractionsObservedUnderLock`), pour qu'un test, ou un diagnostic, voie l'appel
  retenu sans sonder. Le handler attend le signal **hors du verrou** (`WaitAsync(cancellationToken)` : l'annulation
  de l'appel REST met fin à son attente et sort en `OperationCanceledException`, sa trace reste), puis appelle
  l'opération d'état ordinaire, qui rejuge tout avec une horloge relue. Les liaisons concernées se construisent
  avec un `RestRouteHandler` asynchrone (`new RouteBinding(…)`) : ni `RouteBinding.cs` ni `RestPipeline.cs` ne
  changent.
- **Libération.** Le signal des appels retenus est complété, sous le verrou, par le premier de deux événements :
  1. **une réponse initiale est acceptée**, quelle que soit son entrée : la mutation `RespondToInteraction` le
     complète dès qu'elle pose le callback, pour l'entrée inline de l'étape 7 comme pour la route de callback
     appelée par le bot pendant la livraison. Les appels retenus n'attendent donc pas la fin de l'échange HTTP
     quand le bot a répondu par REST ;
  2. **le règlement** (étape 8) : le drapeau tombe et le signal est complété s'il ne l'était pas, le signal de
     réveil des attentes est levé. Un appel libéré là voit l'absence de réponse (corps vide, callback refusé,
     statut hors 2xx, envoi échoué, annulation) et reçoit le `10015` ordinaire.

  Le drapeau, lui, ne tombe qu'au règlement, mais plus rien ne se retient après une réponse acceptée (« Qui est
  retenu »). `FakeDiscordInteractions.Close()`, appelé par `FakeDiscord.DisposeAsync`, règle toutes les livraisons
  en cours.
- **Journal.** Une tentative retenue n'entre dans `Recorded` et dans `InteractionResult.Requests` qu'à sa fin,
  comme toute tentative.
- **Invariant REST** (ADR 0009, § 7). Seconde suspension possible d'un appel REST, après le délai d'interception.
  `FlushAsync` ne la voit pas et n'en dépend pas : le handler d'une interaction HTTP tourne dans le serveur web, pas
  dans un handler de dispatch. Le lot la décrit dans `interactions.md`, « Routes à jeton » ; [`gateway.md`](gateway.md)
  (« Barrières ») est hors de son périmètre : il y demande une ligne par « Tâches à créer », pour le
  `gateway-implementer`.
- **Handler qui attend une route à jeton avant de répondre, ou avant d'avoir terminé sa réponse.** Le premier cas
  vaut pour tout bot ; le second pour un endpoint écrit à la main (étape 5). Il ne peut plus répondre : `SendAsync`
  ne revient que par le jeton du test, `HttpClient.Timeout` (100 s par défaut, délai du `HttpClient` du test et non
  du fake) ou `Close()`. L'étape 8 libère alors l'appel, qui reçoit `10015`. Si la **trace** n'est pas vide quand
  l'envoi échoue (un appel a été retenu pendant la livraison, même annulé depuis), `PostAsync` lève à la place de
  l'exception d'origine, gardée en `InnerException` : `OperationCanceledException` (jeton du test annulé) ou
  `InvalidOperationException` (tout autre échec), message « The interactions endpoint did not answer the
  interaction {id}, and {n} request(s) of the bot waited for its inline response during the delivery: {METHOD
  template, …}. The handler called a token route before responding, or before completing its response; Discord
  answers 404 10015 Unknown Webhook there. discord.Interactions.GetResult({id}) reads the outcome. ». Trace vide :
  l'exception d'origine sort telle quelle (étape 5).
- **Double réponse.** Un bot qui répond inline **et** par la route de callback est en faute dans les deux ordres :
  la première arrivée est appliquée, l'autre refusée (`40060`, dans `RejectedCallbacks` pour l'entrée inline).
  L'ordre d'arrivée n'est pas fixé par le fake, comme chez Discord ; aucun test du dépôt ne l'affirme.

### Tests (`tests/Enx.NetCord.Testing.Tests/Interactions/Http/`)

Un host `TestServer` avec NetCord.Hosting.AspNetCore, branché par `AddFakeDiscord`.

- Voie : slash, composant, modal et autocomplétion en inline (`Callback.Entry` `Inline`, aucun callback dans
  `Recorded`, `Interaction.Guild` `null`) ; réponse par REST et 202 (`Entry` `Rest`) ; `PING` ⇒ `Pong`
  (`interaction:1`, `callback:1`) ; endpoint qui répond 4 à un `PING` ⇒ refus « (1,) » (le test de M2-T-04, par la
  voie HTTP) ; `Invalid` et `Missing` ⇒ 401, rien d'appliqué ; clé d'un autre fake ⇒ exception avec la cause ; route
  inconnue ⇒ exception ; horloge avancée de 3 s dans le handler ⇒ `10062` dans `RejectedCallbacks` ; endpoint écrit
  avec `HttpEventValidator` et `HttpInteractionFactory` seuls ; même fake, mêmes octets de signature
  (`hosting:http-interactions`, `harness:direct-http-transport`).
- Retenue, **handler qui enchaîne sans se suspendre** : `await RespondAsync(defer)` puis `await FollowupAsync(…)` ;
  `await RespondAsync(message)` puis `await ModifyResponseAsync(…)`. Le followup rend 200, le test l'attend par
  `WaitForAsync`.
- Retenue, **preuve qui ne dépend pas de l'ordonnancement** : un `DelegatingHandler` du test, posé sur
  `TestServer.CreateHandler()`, garde la réponse jusqu'à ce que l'état montre un appel retenu (lecture interne,
  attendue par le signal de réveil, que l'inscription lève), puis la laisse passer : le followup aboutit, jamais
  `10015`.
- Retenue, **libérée par la route de callback** : le handler lance un followup sans `await` (retenu), répond par
  la route de callback, **puis** attend le followup, et seulement alors rend 202. Le followup aboutit pendant que
  l'échange HTTP est encore ouvert : sans la libération n° 1, ce handler se bloquerait.
- Retenue, libérée par l'entrée inline : followup lancé sans `await`, puis réponse inline (le followup aboutit
  après elle).
- Non retenus : bot qui répond par la route de callback puis envoie un followup avant de rendre 202 (aucune
  attente) ; callback inline refusé puis followup ⇒ `10015`.
- Faute du bot : handler qui attend un followup avant de répondre ; le test annule son propre jeton quand l'état
  montre l'appel retenu (sans délai réel) ⇒ `OperationCanceledException` au message ci-dessus, et le handler a reçu
  `10015`. Variantes : endpoint écrit à la main qui écrit le corps sans le terminer puis attend un followup, même
  message ; appel REST du bot annulé avant le jeton du test, le message le nomme encore (trace) ; `Close()` du fake
  pendant la retenue ⇒ rien ne reste bloqué.

Le lot décrit la voie et la retenue dans `interactions.md` (« Voies de livraison », « Routes à jeton », « À
implémenter ») et l'état de livraison dans `state.md` (« Interactions dans l'état »).

## Samples — à implémenter (M5-03)

- `samples/SampleBot` : sortir de `Program.cs` un `SampleBotHost` (`CreateBuilder(string[] args)` : les
  enregistrements ; `Build(builder)` : le host et ses modules), que `Program.cs` appelle avec ses `args` et les
  tests avec `[]`. `SampleBot.Tests` (qui reçoit une `ProjectReference` vers le package Hosting) teste ce host par
  `AddFakeDiscord`, sans réenregistrer les modules ; garder un test de module par `discord.Services()` pour montrer
  les deux usages (§ 4).
- Bot HTTP : `samples/SampleHttpBot` et `samples/SampleHttpBot.Tests`, dont M5-00 a posé les projets et le `.slnx`.
  ASP.NET minimal (`AddDiscordRest`, `AddHttpApplicationCommands`, `UseHttpInteractions("/interactions")`), testé
  par `WebApplicationFactory<Program>` et `PostAsync`, dont un module qui fait `defer` puis followup, attendu par
  `WaitForAsync`.

## Parité

| Ligne (`interactions.md`) | Lot | Attendu |
| --- | --- | --- |
| `hosting:gateway`, `hosting:sharded`, `services:minimal-api` | M5-01 | ✅ si les tests ci-dessus passent |
| `interaction:1`, `callback:1`, `hosting:http-interactions`, `harness:direct-http-transport` | M5-02 | 🟡 « à confirmer » tant que H4 à H7 sont ouvertes |
| `hosting:webhook-events` | — | reste ⬜ : hors périmètre (§ 5) |

## Limites et pistes

- **Exception d'un handler du host** : non relancée par `DispatchAsync` (§ 1). Piste, si le besoin se confirme : un
  `ILoggerProvider` du package qui transmet les erreurs de la catégorie de `GatewayClient` au journal de la
  configuration rendue par le cœur, lequel les attribue déjà au flot de la frame.
- **Fin du handler HTTP** inconnue du fake (§ 3) : une barrière plus forte demanderait un maillon dans le pipeline
  ASP.NET du bot. Le même maillon (option C de la course, rejetée) rendrait `10015` aussitôt au handler qui appelle
  une route à jeton avant de répondre ; à reconsidérer si ce délai de diagnostic gêne.
- **Endpoint écrit à la main** : il doit **terminer** sa réponse HTTP (`CompleteAsync`, ou rendre la main) avant
  d'attendre une route à jeton. Tant que le corps n'est pas terminé, `PostAsync` ne l'a pas lu, la livraison reste
  en cours et l'appel reste retenu : le test se bloque jusqu'au diagnostic de « Handler qui attend… ». Le répondeur
  de NetCord.Hosting.AspNetCore termine toujours la réponse.
- **`verify_key`** : quand `GET /applications/@me` sera lié, il rendra `discord.PublicKey`.
- **`Program.cs` à instructions de premier niveau** d'un host non web : non intercepté (§ 1).
