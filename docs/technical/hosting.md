# Hosting et interactions HTTP — conception interne

> Domaine : le package `Enx.NetCord.Testing.Hosting`, et ce que le cœur gagne pour lui : API de branchement,
> signature Ed25519, voie HTTP des interactions. Décision : [ADR 0010](../adr/0010-hosting-integration.md) (proposée).
> Tenu par l'`interactions-implementer` ([README](README.md)).

**Livré : les projets et les paquets (« Lot préparatoire »), la signature (« Signature Ed25519 »), interne au cœur,
l'API de branchement du cœur, le package (« Package Hosting ») et la voie HTTP du cœur (« Voie HTTP »).** Restent les
samples, « à implémenter » : leur lot récrit sa section au présent, telle que le code est livré, et retire sa ligne du
tableau des lots.
« § N » désigne une section de l'ADR 0010.

## Lots

Chaque lot n'écrit que dans le périmètre que les permissions de son agent ouvrent déjà (`.opencode/agents/`) : rien
à y changer. Ce qu'aucun implementer ne peut écrire (paquets, `csproj` de tests, `.slnx`) est livré par M5-00.

| Lot | Agent | Contenu | Écrit dans | Dépend de |
| --- | --- | --- | --- | --- |
| M5-03 | `test-engineer` | samples : host réel du bot Gateway, bot HTTP | `samples/` (dont les `csproj` ; le `.slnx` est celui de M5-00) | — |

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
| H1 | `IHostedLifecycleService` : `StartingAsync` de tous les services, puis tous les `StartAsync`, puis `StartedAsync` ; une exception de l'un sort de `host.StartAsync()` (seule : telle quelle ; plusieurs, avec `ServicesStartConcurrently` : `AggregateException`) ; le jeton passé aux services est annulé à `HostOptions.StartupTimeout` | vérifié (`Microsoft.Extensions.Hosting/src/Internal/Host.cs`, `StartAsync`) | gardé par `HostGuardTests` (aucun service démarré quand la garde lève) et `HostLifetimeTests` (4014, annulation, `StartupTimeout`) |
| H2 | `TestServer` transmet `Content-Length` d'un `ByteArrayContent` | vérifié (`Hosting/TestHost/src/ClientHandler.cs` : lit `Content.Headers.ContentLength`, recopie les en-têtes du contenu) | `HttpInteractionTests`, contre l'endpoint de NetCord, qui le lit |
| H3 | `TestServer` publie la réponse à la première écriture (ou au premier vidage) du corps, avant la fin du handler, et **réveille le client sur un autre fil** (`TaskCompletionSource` à `RunContinuationsAsynchronously`) | vérifié (`Hosting/TestHost/src/HttpContextBuilder.cs`) ; c'est la course que règle « Livraison en cours » | `HttpInteractionHoldTests` |
| H3b | `TestServer` **ne termine pas le corps** à `CompleteAsync`, et n'y publie pas une réponse encore vide : son `ResponseBodyPipeWriter.Complete()` ne fait rien, le flux ne finit qu'avec la requête. Et une annulation ne fait que signaler `RequestAborted` à l'application : tant qu'elle n'a rien écrit, `HttpClient.SendAsync` ne rend pas la main | vérifié (`ResponseBodyPipeWriter.cs`, `HttpContextBuilder.ClientInitiatedAbort`), puis constaté : lire jusqu'à la fin du flux bloquait tout module qui fait `defer` puis followup ; voir « Fin de la réponse » | `HttpInteractionHoldTests`, `InteractionResponseBodyTests` |
| H4 | `X-Signature-Timestamp` : secondes Unix en décimal | hypothèse (non documenté) | UR-220 |
| H5 | `User-Agent: Discord-Interactions/1.0 (+https://discord.com)` | hypothèse (non documenté) | UR-220 |
| H6 | Payload du `PING` : `id`, `application_id`, `type`, `token`, `version`, `user` (utilisateur système de Discord), `entitlements: []`, `authorizing_integration_owners: {}`, `app_permissions`, `attachment_size_limit` | hypothèse ; `overview.mdx` ne montre que `type` | UR-220 |
| H7 | Corps d'une réponse hors 2xx jamais lu ; 2xx sans corps = pas de réponse inline | 202 sans corps documenté (`receiving-and-responding.mdx`) ; le reste : hypothèse | UR-220 |
| H8 | Contrôle de routine de Discord : signature bien formée d'une autre clé | documenté sans détail (`overview.mdx`) | — |
| H9 | Une route à jeton reçue alors que la réponse inline n'est pas encore traitée ⇒ `10015` chez Discord ; le fake la retient à la place tant que la livraison est en cours | `10015` avant toute réponse : ADR 0007, § 5 ; l'ordre réseau, lui, n'est pas reproductible : décision du fake | UR-219 |

Points utilisateur : UR-217 (signature managée, clé dérivée), UR-218 (API publique, packages, webhook events), UR-219
(démarrage, erreurs, attente), UR-220 (forme des requêtes HTTP de Discord).

## API de branchement du cœur

`Token`, `PublicKey` et les trois `Create…Configuration` de `FakeDiscord` : [`gateway.md`](gateway.md), « API de
branchement ». Le package n'a pas d'autre accès au cœur, hors `discord.Gateway.WaitForReadyAsync`.

## Signature Ed25519

Dossier `src/Enx.NetCord.Testing/Interactions/Http/`, tout est interne. `FakeDiscord.PublicKey` publie la clé, que le
package Hosting pose dans les options du host ; `HttpInteractionSender` signe les requêtes (« Voie HTTP »).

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

## Package Hosting

Projet : références au cœur et à `NetCord.Hosting`, rien d'autre. Aucune `PackageReference` `Microsoft.Extensions.*` :
`IHostedLifecycleService`, `IPostConfigureOptions<T>`, `IValidateOptions<T>` et `IServiceCollection` viennent par
`NetCord.Hosting`. Aucune réflexion : les analyseurs AOT et trim du build (`IsAotCompatible`) ne signalent rien.

| Fichier | Contenu |
| --- | --- |
| `FakeDiscordHostingExtensions.cs` | seule classe publique (namespace `Enx.NetCord.Testing`) : `AddFakeDiscord`, `UseFakeDiscord` |
| `Internal/HostWiring.cs` | le branchement d'**un** host : `ITokenFactory`, et par type d'options `IPostConfigureOptions<T>` et `IValidateOptions<T>` |
| `Internal/OptionsSeal.cs` | retient les valeurs posées dans une instance d'options, et les compare |
| `Internal/FakeDiscordHostedService.cs` | `IHostedLifecycleService` : garde du démarrage, attente du bot |

### `AddFakeDiscord(services, discord)`

Dans l'ordre :

1. arguments non nuls ; `discord.ThrowIfDisposed` n'étant pas public, un fake fermé échoue à la première
   `Create…Configuration`, au premier `PostConfigure` (`ObjectDisposedException`, au démarrage du host) ;
2. un `HostWiring` déjà enregistré dans `services` : du même fake ⇒ retour sans effet ; d'un autre ⇒
   `InvalidOperationException` « Another FakeDiscord is already wired to this host: a host is wired to one fake. ».
   Le témoin est `HostWiring`, pas `FakeDiscord` : un test qui a déjà mis son fake dans le conteneur est branché
   quand même ;
3. aucun descripteur de type `IOptions<IDiscordOptions>` ⇒ `InvalidOperationException` « The host registers no
   NetCord.Hosting client: call AddFakeDiscord after AddDiscordGateway, AddDiscordShardedGateway or AddDiscordRest.
   A client built by hand is wired with FakeDiscord.CreateGatewayClient, CreateShardedGatewayClient or
   CreateRestClient instead. » ;
4. enregistrements : l'instance du fake (singleton donné : le conteneur ne la dispose pas) ; un `HostWiring`, donné
   comme `ITokenFactory` (rend `discord.Token` quel que soit le texte) et comme `IPostConfigureOptions<T>` et
   `IValidateOptions<T>` des trois types d'options ; le service de cycle de vie, par une fabrique. Aucune liste de
   clients n'est notée ici : elle est lue au démarrage (« Cycle de vie »).

`UseFakeDiscord(builder, discord)` est `builder.ConfigureServices((_, services) => services.AddFakeDiscord(discord))` :
ses refus sortent de `Build()`.

### Recopie dans les options

Chaque `PostConfigure` construit une configuration d'entrée avec ce que le bot a posé, appelle le cœur, puis recopie.
Le journal de la configuration rendue n'a pas de place dans les options : il est abandonné (§ 1).

| Options | Entrée donnée au cœur | Recopié depuis la configuration rendue | Posé à part |
| --- | --- | --- | --- |
| `GatewayClientOptions` | `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer`, `RestClientConfiguration` | `WebSocketConnectionProvider`, `Compression`, `Hostname`, `RestClientConfiguration`, `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` | `Token` = `discord.Token.RawToken`, `PublicKey` |
| `ShardedGatewayClientOptions` | les mêmes, valeur ou fabrique réunies en fabrique ; `MaxConcurrency`, `ShardRange`, `TotalShardCount` | les `…Factory` de transport et de temps, `Hostname`, `RestClientConfiguration`, `MaxConcurrency`, `TotalShardCount` | `Token`, `PublicKey` ; les propriétés **valeur** correspondantes remises à `null` |
| `RestClientOptions` | rien : `Version` et `DefaultRequestProperties` du bot restent en place | `Hostname`, `RequestHandler`, `RateLimitManager` | `Token`, `PublicKey` |

- **Shardé.** NetCord refuse une valeur et sa fabrique ensemble : après la recopie, seule la fabrique reste. Si le
  bot avait posé les deux pour un même seam, la paire est laissée telle quelle, pour que NetCord lève son erreur
  comme en production.
- **Journal REST.** `RestClientConfiguration.Logger` reste celui du bot, `null` sinon : NetCord se rabat alors sur
  le journal du client, qui est un `IRestLogger`.
- Options nommées : seul le nom par défaut, celui de NetCord.Hosting.

### Garde du transport

Chaque `PostConfigure` finit par sceller l'instance d'options (`OptionsSeal<T>`, table à clés faibles :
`IOptionsMonitor` et `IOptionsSnapshot` peuvent créer plusieurs instances) :

| Options | Propriétés scellées |
| --- | --- |
| `GatewayClientOptions` | `WebSocketConnectionProvider`, `Compression`, `Hostname`, `RestClientConfiguration`, `Token`, `PublicKey` |
| `ShardedGatewayClientOptions` | les mêmes, avec les valeurs **et** les fabriques du provider et de la compression ; `ReconnectStrategy`, `RateLimiterProvider` et `LatencyTimer`, valeurs et fabriques ; `TotalShardCount`, `ShardRange`, `MaxConcurrency` |
| `RestClientOptions` | `RequestHandler`, `Hostname`, `RateLimitManager`, `Token`, `PublicKey` |

Les réglages du bot (intents, présence, cache…) ne sont pas scellés : ils peuvent changer après `AddFakeDiscord`, comme
les seams de temps d'un client **non shardé**. Ceux d'un client shardé, et son nombre de shards, sont scellés sans être
le transport, parce que le branchement en calcule une valeur :

- une valeur de temps posée après coup rencontrerait la fabrique du fake, et NetCord lèverait « Cannot specify both
  '…' and '…Factory' at the same time. » alors que le bot n'a posé aucune fabrique ;
- un `TotalShardCount` posé après coup garderait le `MaxConcurrency` calculé avant lui (1), donc 5 s réelles entre deux
  shards.

Le refus précède l'erreur de NetCord : la validation a lieu avant que les options servent à construire le client.

Le sceau est vérifié deux fois :

- **à la création des options** (`IValidateOptions<T>`, après tous les `PostConfigure`) : elles ne sont jamais données
  à un client, même résolu entre `Build()` et le démarrage. La garde lève elle-même, au lieu de rendre un échec que les
  options emballeraient dans une `OptionsValidationException` ;
- **au démarrage du host** (« Cycle de vie ») : un `IOptions<T>` remplacé par le bot n'est ni post-configuré ni validé,
  et une instance peut avoir été modifiée depuis.

Refus : `InvalidOperationException` « The NetCord options of the host no longer carry the wiring of the fake
({culprit}): something configured them after AddFakeDiscord. Call AddFakeDiscord last. », où `{culprit}` est
`{type}.{propriété}` ou `ITokenFactory`.

Un `AddDiscordGateway` posé après `AddFakeDiscord` est branché et attendu si son délégué ne touche à aucune propriété
scellée, refusé sinon. Un `IOptions<IDiscordOptions>` propre au bot n'est pas jugé : seul le contrôle de signature HTTP le lit.

### Cycle de vie (`IHostedLifecycleService`)

- **Clients du host, lus au démarrage.** `GetServices<IOptions<IDiscordOptions>>()` : chaque `AddDiscord…` y enregistre
  ses options, donc la liste est celle du conteneur **construit** et ne contient que les clients de NetCord.Hosting,
  ceux que le host démarre. Le conteneur y ajoute l'`IOptions<>` générique ouvert, dont la lecture lèverait
  (`IDiscordOptions` est une interface) : seuls les trois types d'options connus sont lus. `RestClientOptions` n'est
  donc relu que si `AddDiscordRest` a été appelé : le `RestClient` d'un host Gateway est `client.Rest`, couvert par
  `RestClientConfiguration`.
- **`StartingAsync` : garde**, avant tout service. Dans l'ordre : sceau des options de chaque client ; `ITokenFactory`
  résolue, qui doit être le `HostWiring` ; puis `Token` de **tous** les `GatewayClient`, `ShardedGatewayClient` et
  `RestClient` enregistrés sans clé (`GetServices<T>()`, donc aussi un client masqué par un enregistrement ultérieur),
  qui doit être l'instance `discord.Token`. Ce dernier contrôle vise un client **enregistré à la main**, que les options
  ne décrivent pas : `InvalidOperationException` « A {client} of the host cannot be recognized as wired to the fake: it
  was registered by hand, without the token instance of the fake, and might reach the real Discord. Build it with
  FakeDiscord.CreateGatewayClient, CreateShardedGatewayClient or CreateRestClient. ». Le jeton est le seul indice public :
  un client REST branché sur le fake mais **anonyme** (`new RestClient(discord.CreateRestClientConfiguration())`) ou à
  `BearerToken` est refusé aussi, alors qu'il n'irait pas chez Discord. L'enregistrer avec une clé, que la garde ne lit
  pas, ou le construire hors du conteneur.
- **Les clients sont construits dès `StartingAsync`** par ce contrôle, sans rien connecter : leurs options sont lues
  avant le `StartAsync` de tout service hébergé. Un service du bot qui y charge un réglage du client (intents, présence
  lus d'une base) arrive trop tard, même enregistré avant `AddDiscord…`, alors qu'il serait à temps en production.
  Charger ces réglages dans la configuration, avant `Build()`.
- **Portée de la garde.** Les clients sont lus dans une portée asynchrone, créée par `StartingAsync` : un client `Scoped`
  est donc jugé comme les autres, `ValidateScopes` actif (`Development`) ou non. La portée n'est fermée qu'avec le
  service, par le conteneur du host : elle possède les clients `Transient` qu'elle a lus, et l'un d'eux peut être celui du
  host sous un autre enregistrement (`AddTransient(sp => sp.GetRequiredService<GatewayClient>().Rest)`), que la fermer
  aussitôt disposerait. `Dispose` bloque sur `DisposeAsync`, comme `Host.Dispose` : une portée fermée en synchrone lève
  si elle contient un service seulement `IAsyncDisposable`. Restent deux effets :
  - une fabrique `Scoped` qui exige une requête HTTP en cours (`IHttpContextAccessor`) est appelée sans requête, et son
    exception fait échouer le démarrage ; enregistrer ce client avec une clé l'évite ;
  - un client `Transient` a un exemplaire de plus, retenu jusqu'à la libération du host.
- **`StartedAsync` : prêt.** Pour chaque `GatewayClientOptions` et `ShardedGatewayClientOptions` lues, sauf
  `AutoStartStop` faux : `discord.Gateway.WaitForReadyAsync(client, cancellationToken)`. Son exception (close codes
  compris) sort telle quelle. Un host REST seul n'attend rien ; un client enregistré à la main, que le host ne démarre
  pas, n'est pas attendu.
- **Borne de l'attente.** Le jeton reçu est celui de `host.StartAsync(ct)` lié à `HostOptions.StartupTimeout`
  (infini par défaut ; H1). Un test qui démarre le host passe son jeton. Un host que le test ne démarre pas
  lui-même (`WebApplicationFactory`, sans jeton) se borne par
  `services.Configure<HostOptions>(o => o.StartupTimeout = …)` : c'est le garde-fou du développeur, hors du fake,
  qui n'a pas de délai réel. À l'annulation, le message de `WaitForReadyAsync` dit ce qui n'est pas au repos
  (ADR 0009, § 7).
- Les quatre autres méthodes ne font rien : l'arrêt est celui de NetCord.Hosting (`CloseAsync`, close 1000). Le fake
  reste utilisable ensuite, un autre host peut s'y brancher. Un fake fermé **avant** le host ne bloque pas son arrêt.
- **Second `StopAsync`** du même host : `InvalidOperationException`, comme en production. NetCord refuse de fermer un
  client qui n'est pas connecté, et son service ne le vérifie pas ; le fake n'y change rien. Un host que le test arrête
  lui-même se libère ensuite par `Dispose`, sans second arrêt.

### Tests (`tests/Enx.NetCord.Testing.Tests/Hosting/`)

Tous passent par un vrai `IHost` ou `WebApplication`. `HostingTestSupport.CreateBuilder` part de
`Host.CreateEmptyApplicationBuilder`, sans `appsettings.json` : ses surveillances de fichiers sont une ressource limitée
de la machine, et les tests sont parallèles. Une exception voulue : `GatewayHostTests.StartAsync_BotWithAMinimalCommand_IsReadyAndRunsIt`,
l'exemple de la XML doc, part de `Host.CreateApplicationBuilder` comme le ferait un développeur.

| Classe | Couvre |
| --- | --- |
| `GatewayHostTests` | `hosting:gateway`, `services:minimal-api` : module et commande minimale exécutés par `DispatchAsync`, un seul `PUT` des commandes (aucun si `AutoRegisterCommands` est faux), exception rendue par le *result handler*, bouton (`AddComponentInteractions`), commande texte, commandes de test sur le client du host, identité et réglages, hosts et fakes en parallèle |
| `ShardedGatewayHostTests` | `hosting:sharded` : un shard par défaut sans `GET /gateway/bot`, trois shards sans attente réelle, `Disconnect` d'un shard, valeur ou fabrique du bot, erreurs de NetCord conservées |
| `RestHostTests` | REST seul ; bot HTTP sur `TestServer` : commandes enregistrées, et l'endpoint accepte un `PING` signé par le fake, refuse (401) la clé étrangère. La livraison des interactions : « Voie HTTP », « Tests » |
| `HostGuardTests` | chaque refus et son message ; chaque propriété scellée modifiée après coup, aucun service démarré, `ServicesStartConcurrently` compris ; client masqué, anonyme, `Scoped` ou alias `Transient` ; libération de la portée, synchrone et asynchrone ; remède du `WebhookClient` |
| `HostLifetimeTests` | 4014, annulation, `StartupTimeout`, `AutoStartStop` faux, arrêt, second arrêt, fake fermé avant le host ou avant son démarrage |
| `HostingOptionsDriftTests` | garde de dérive : propriétés publiques des trois types d'options, et types qui implémentent `IDiscordOptions` |

`StartAsync_StartupTimeout_BoundsAHostStartedWithoutToken` est le seul à dépendre d'un minuteur réel (1 ms), celui du
Generic Host : le bot n'y est jamais prêt, l'issue ne dépend donc pas de l'instant où il se déclenche.

## Voie HTTP

| Fichier (`src/Enx.NetCord.Testing/`) | Contenu |
| --- | --- |
| `Interactions/HttpInteractionOptions.cs` | public : `HttpInteractionOptions`, `HttpInteractionSignature` |
| `Interactions/FakeDiscordInteractions.cs` | `PingAsync`, chemin commun `DeliverAsync` (étapes 1, 2 et 10) |
| `Interactions/Http/HttpInteractionSender.cs` | signature, envoi, règlement, diagnostic (étapes 3 à 9) |
| `Interactions/Http/InteractionResponseBody.cs` | fin de la réponse du bot |
| `State/FakeDiscordState.HttpInteractions.cs`, `State/HttpInteractionDelivery.cs` | `PING`, retenue, statut, règlement ([`state.md`](state.md), « Livraison HTTP ») |
| `Rest/Routes/Webhooks/WebhookRoutes.cs` | `Bind` : lie une route à jeton et retient sa requête ; `HandleOnceReleasedAsync` : l'attente |

`InteractionRequest.PostAsync` et `FakeDiscordInteractions.PingAsync` mènent au même chemin interne, dans l'ordre :

1. arguments (`client`, `requestUri` non vide, `Signature` défini : `ArgumentOutOfRangeException` sinon) ; fake non
   fermé ; jeton d'annulation ; construction de la requête, pour qu'une URI mal formée ne crée rien ;
2. création dans l'état, voie `InteractionDelivery.Http` (aucun dispatch Gateway) : `Materialize` pour une requête,
   avec ses refus locaux habituels ; pour le `PING`, `CreatePingInteraction`, sans salon ni utilisateur du test ;
3. les octets du payload unique ; horodatage = secondes Unix de l'horloge du fake, en décimal invariant ;
4. signature de `UTF-8(horodatage) ‖ octets` : `Valid` avec la paire du fake, `Invalid` avec la clé étrangère,
   `Missing` sans aucun des deux en-têtes ;
5. `POST` : `ByteArrayContent` (`Content-Type: application/json`, `Content-Length` fixé), `X-Signature-Ed25519` en
   hexadécimal minuscule, `X-Signature-Timestamp`, `User-Agent` (H5) ; `SendAsync` avec `ResponseHeadersRead`, puis
   le corps lu jusqu'à la fin de la **réponse** (« Fin de la réponse »). Une exception du transport, dont celle que
   `TestServer` relance de l'application, sort telle quelle, sauf appels retenus (« Livraison en cours ») ;
6. statut noté **avec l'interaction** (observation, comme `HandlerFaults` : ni fait ni dispatch, mais elle réveille
   les attentes) : `InteractionResult.EndpointStatusCode`, aussi rendu par `GetResult` ;
7. `Valid`, 2xx et corps non vide ⇒ entrée inline existante `(interactionId, contentType, octets)`, multipart
   compris ; 2xx et corps vide ⇒ rien (le bot répond par REST). Hors 2xx ou hors `Valid`, le corps n'est jamais lu ;
8. **règlement de la livraison**, dans un `finally` qui couvre les étapes 5 à 7 : les appels retenus sont libérés ;
9. `Valid` et statut hors 2xx ⇒ `InvalidOperationException` « The interactions endpoint answered {status} to the
   validly signed interaction {id}. », suivie pour 401 de « The host does not verify signatures with the public key
   of this fake: call AddFakeDiscord(discord), or give the bot discord.PublicKey. » ;
10. `TakeResult`. Un fake fermé pendant la livraison lève ici `ObjectDisposedException`.

- **`PING` dans l'état** : interaction de type 1, qui ne publie aucun fait et n'ajoute aucun utilisateur ; la règle
  `rule:callback-type` y accepte 1 seul, tout autre type est refusé 400 `50035` « Value must be one of (1,). », gardé
  dans `RejectedCallbacks`. Les routes à jeton lui appliquent leurs règles ordinaires. Payload (H6) :
  `InteractionWire.SerializePing` ; `user` et `entitlements` sont nécessaires à NetCord. `user` est l'utilisateur
  système de Discord, d'ID `DiscordSystemUserId` (`643945264868098049`) ; `app_permissions` est celle du DM du bot.
- **Barrière** : la réponse réglée. Un appel retenu est libéré à cet instant et reprend sur le pool : il peut finir
  après le retour de `PostAsync`. Tout ce que le bot fait après avoir répondu s'attend par
  `Interactions.WaitForAsync(id, r => …)` ; la condition porte sur ce que le test affirme ensuite : l'effet d'un appel
  est dans l'état avant que sa requête soit dans `Requests`.
- **Délai de 3 s** : inchangé, comparé sur l'horloge du fake à l'entrée inline.

### Fin de la réponse

Le flux du corps ne dit pas où finit la réponse (H3b) : sous `TestServer` il ne se termine qu'avec le handler, qui
peut attendre un followup retenu, lequel attend la réponse. `InteractionResponseBody.ReadAsync` s'arrête donc dès que
les octets lus forment une réponse entière (`IsComplete`) :

| Corps | Entier quand |
| --- | --- |
| avec `Content-Length` | autant d'octets que l'en-tête l'annonce |
| `multipart/*` | il finit par le délimiteur final `--{boundary}--` (blancs de fin ignorés) |
| tout autre | il est **une** valeur JSON complète, qui finit par `}` (blancs de fin ignorés) |

Des octets qui ne sont ni l'un ni l'autre ne sont jamais entiers : la fin du flux décide, et l'entrée inline refuse le
corps. Un corps non lu (hors 2xx, signature non valide) n'attend rien.

- **Le reste de la requête est drainé en arrière-plan** (`DrainAsync`), puis la réponse libérée. La libérer plus tôt
  annulerait `HttpContext.RequestAborted` sous un handler encore en cours, ce que ne fait pas un client qui a reçu sa
  réponse. Une exception de l'application une fois la réponse lue n'est donc pas relancée, comme en production.
- **Exception juste après la réponse : une course.** `TestServer` interrompt alors le flux : `PostAsync` réussit si la
  réponse était déjà lue, lève l'exception sinon. Un test n'affirme ni l'un ni l'autre. Le cas ne concerne qu'un endpoint
  écrit à la main ou un middleware : NetCord.Hosting journalise l'exception d'un handler sans la relancer.
- **Réponse vide terminée par `CompleteAsync()`**, dans un endpoint écrit à la main qui poursuit : `TestServer` ne la
  publie pas (H3b), donc `PostAsync` n'en revient qu'à la fin du handler. Remède : rendre la main, ou poser
  `Response.ContentLength = 0` **et** appeler `Response.Body.FlushAsync()` avant `CompleteAsync()` ; la longueur seule ne
  suffit pas, rien n'étant publié sans écriture ni vidage.
- **Abandon.** Le jeton du test, la fermeture du fake (`_disposal`) et `HttpClient.Timeout` bornent l'envoi **et** la
  lecture, par un jeton lié et `WaitAsync` : `PostAsync` rend la main même si `TestServer` attend toujours l'application (H3b). Le minuteur est celui
  du client du test ; le fake n'en a pas. Sorties : `OperationCanceledException` au jeton du test, ou
  `TaskCanceledException` qui contient une `TimeoutException`, comme `HttpClient`. La fermeture du fake finit toujours
  `PostAsync` par `ObjectDisposedException`, quoi que l'échange ait levé (un `10015` de fermeture que l'endpoint laisse
  sortir, par exemple), sauf si le jeton du test est annulé, qui prime comme dans `WaitForAsync` ; elle annule
  l'échange depuis le pool, donc `DisposeAsync` n'exécute ni l'application ni la suite du test.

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
- **Où.** Dans la liaison que construit `WebhookRoutes.Bind`, pour un webhook qui est l'application :
  `HoldInteractionTokenRequest` rend le signal ou `null` sous le verrou, en inscrivant l'appel dans la trace ;
  **l'inscription lève le signal de réveil des attentes** (`SignalInteractionsObservedUnderLock`), pour qu'un test, ou
  un diagnostic, voie l'appel retenu sans sonder. `HandleOnceReleasedAsync` attend le signal **hors du verrou**
  (`WaitAsync(cancellationToken)` : l'annulation de l'appel REST met fin à son attente et sort en
  `OperationCanceledException`, sa trace reste), puis appelle l'opération d'état ordinaire, qui rejuge tout avec une horloge relue. Les liaisons concernées se construisent
  avec un `RestRouteHandler` asynchrone (`new RouteBinding(…)`) : ni `RouteBinding.cs` ni `RestPipeline.cs` ne
  connaissent la retenue.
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
  en cours (`CloseInteractionDeliveries`) ; plus rien n'est retenu ensuite, même pour une interaction créée entre-temps.
- **Journal.** Une tentative retenue n'entre dans `Recorded` et dans `InteractionResult.Requests` qu'à sa fin,
  comme toute tentative.
- **Invariant REST** (ADR 0009, § 7). Seconde suspension possible d'un appel REST, après le délai d'interception.
  `FlushAsync` ne la voit pas et n'en dépend pas : le handler d'une interaction HTTP tourne dans le serveur web, pas
  dans un handler de dispatch. Côté routes : [`interactions.md`](interactions.md), « Routes à jeton ».
- **Handler qui attend une route à jeton avant de répondre, ou avant la fin de sa réponse.** Le premier cas
  vaut pour tout bot ; le second pour un endpoint écrit à la main qui n'a écrit qu'une partie du corps. Il ne peut plus
  répondre : l'échange ne finit que par le jeton du test, `HttpClient.Timeout` (100 s par défaut, délai du `HttpClient`
  du test et non du fake) ou `Close()`. L'étape 8 libère alors l'appel, qui reçoit `10015`. Si la **trace** n'est pas vide quand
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

`HttpBotTestSupport` démarre un host sur `TestServer`, branché par `AddFakeDiscord` : modules, handler unique
(`IHttpInteractionHandler`) ou endpoint écrit à la main. Aucun port, aucun délai réel dont l'issue dépende.

**`HttpInteractionTests`**, la voie : slash, commandes utilisateur et message, multipart, composant, modal et autocomplétion en inline (`Callback.Entry`
`Inline`, rien dans `Recorded`, `Interaction.Guild` `null`) ; réponse par REST puis 200, 202 ou 204 sans corps (`Entry`
`Rest`) ; aucune réponse ; en-têtes de la requête (H2, H4, H5) et signature identique pour deux fakes semblables ; `PING`
⇒ `Pong`, son payload (H6), endpoint qui répond autre chose ⇒ refus ; `Invalid` et `Missing` ⇒ 401, rien d'appliqué, et
corps ignoré si l'endpoint les accepte ; clé d'un autre fake ⇒ exception avec la cause ; route inconnue ⇒ exception ;
horloge avancée de 3 s dans le handler ⇒ `10062` dans `RejectedCallbacks` ; endpoint écrit avec `HttpEventValidator` et
`HttpInteractionFactory` seuls ; exception de l'application, telle quelle ; arguments. Le refus « (1,) » d'un `PING`
par la route de callback est dans `Rest/Interactions/InteractionCallbackRouteTests`.

**`InteractionResponseBodyTests`** : fin de la réponse, coupée à chaque octet pour un multipart de NetCord.

**`HttpInteractionHoldTests`**, la retenue et la fin de l'échange :

- **Réponse avant la fin du handler** : `PostAsync` revient pendant que le handler tourne, et `RequestAborted` n'est pas
  signalé à celui-ci.
- **Handler qui enchaîne sans se suspendre** : `await RespondAsync(defer)` puis `await FollowupAsync(…)` ;
  `await RespondAsync(message)` puis `await ModifyResponseAsync(…)`. Le followup rend 200, le test l'attend par
  `WaitForAsync`.
- **Preuve qui ne dépend pas de l'ordonnancement** : un `DelegatingHandler` du test, posé sur
  `TestServer.CreateHandler()`, garde la réponse jusqu'à ce que l'état montre un appel retenu (lecture interne,
  attendue par le signal de réveil, que l'inscription lève), puis la laisse passer : le followup aboutit, jamais
  `10015`.
- **Libérée par la route de callback** : le handler lance un followup sans `await` (retenu), répond par
  la route de callback, **puis** attend le followup, et seulement alors rend la main. Le followup aboutit pendant que
  l'échange HTTP est encore ouvert : sans la libération n° 1, ce handler se bloquerait.
- **Libérée par l'entrée inline** : les sept routes à jeton, dont six appelées avant la réponse inline et retenues ;
  chacune est jugée après elle comme d'ordinaire (`10008` pour un followup inconnu).
- **Non retenus** : bot qui répond par la route de callback puis envoie un followup avant de rendre la main (aucune
  attente) ; callback inline refusé puis followup ⇒ `10015` ; voie directe, deux transports ⇒ `10015` aussitôt.
- **Faute du bot** : handler qui attend un followup avant de répondre ; le test annule son propre jeton quand l'état
  montre l'appel retenu (sans délai réel) ⇒ `OperationCanceledException` au message ci-dessus, et le handler a reçu
  `10015`. Variantes : endpoint écrit à la main qui attend un followup au milieu de son corps, même message ; appel
  REST du bot annulé avant le jeton du test, le message le nomme encore (trace) ; envoi qui échoue autrement ⇒
  `InvalidOperationException`.
- **Fermeture du fake** : `ObjectDisposedException` avec un appel retenu, sans appel retenu (l'application n'est pas
  exécutée par `DisposeAsync`), et quand l'endpoint laisse sortir l'échec de l'appel libéré.
- **Réponse vide** vidée avec sa longueur : `PostAsync` revient avant la fin du handler.
- **`HttpClient.Timeout`** : seul minuteur réel (1 ms), celui du client du test ; le handler ne répond jamais, l'issue ne
  dépend pas de l'instant où il se déclenche.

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
| `hosting:gateway`, `hosting:sharded`, `services:minimal-api` | livré | ✅ |
| `interaction:1`, `callback:1`, `hosting:http-interactions`, `harness:direct-http-transport` | livré | 🟡 « à confirmer (UR-220) » tant que H4 à H7 sont ouvertes |
| `hosting:webhook-events` | — | reste ⬜ : hors périmètre (§ 5) |

## Limites et pistes

- **Clients que la garde ne voit pas.** Elle couvre les clients de NetCord.Hosting, et les `GatewayClient`,
  `ShardedGatewayClient` et `RestClient` enregistrés sans clé, masqués compris. Lui échappent, et peuvent atteindre le
  vrai Discord :
  1. un **`WebhookClient`** : sans `Client` dans sa configuration, il crée son propre `RestClient`, au transport réel, et
     ne l'expose pas. Il n'est donc pas refusé. Remède, à la charge du bot :
     `new WebhookClient(id, token, new WebhookClientConfiguration { Client = rest })`, avec le `RestClient` du host ;
  2. un client enregistré **avec une clé** (`AddKeyedSingleton`) ;
  3. un client construit **hors du conteneur**, par exemple dans un module ;
  4. un client qui porte `discord.Token` **sans la configuration du fake** (`new RestClient(discord.Token)`) : son jeton
     le fait passer pour branché, et rien de public ne dit son transport.
- **Exception d'un handler du host** : non relancée par `DispatchAsync` (§ 1). Piste, si le besoin se confirme : un
  `ILoggerProvider` du package qui transmet les erreurs de la catégorie de `GatewayClient` au journal de la
  configuration rendue par le cœur, lequel les attribue déjà au flot de la frame.
- **Fin du handler HTTP** inconnue du fake (§ 3) : une barrière plus forte demanderait un maillon dans le pipeline
  ASP.NET du bot. Le même maillon (option C de la course, rejetée) rendrait `10015` aussitôt au handler qui appelle
  une route à jeton avant de répondre ; à reconsidérer si ce délai de diagnostic gêne.
- **Endpoint écrit à la main** : il doit **terminer** sa réponse HTTP (`CompleteAsync`, ou rendre la main) avant
  d'attendre une route à jeton. Le fake ne voit pas un oubli de `CompleteAsync` quand le corps est écrit en entier : sous
  `TestServer`, rien ne distingue les deux (H3b), et le followup aboutit, alors qu'un vrai serveur garderait la réponse
  ouverte. Un corps incomplet, lui, mène au diagnostic de « Handler qui attend… ». Le répondeur de
  NetCord.Hosting.AspNetCore termine toujours la réponse.
- **Délai de 3 s jugé à la lecture.** L'entrée inline compare l'horloge du fake quand `PostAsync` a lu la réponse, pas quand
  le bot l'a écrite. Un handler qui répond **puis** avance l'horloge de 3 s ou plus peut donc recevoir un `10062` à tort.
  Avancer l'horloge depuis le test, après le retour de `PostAsync`.
- **`verify_key`** : quand `GET /applications/@me` sera lié, il rendra `discord.PublicKey`.
- **`Program.cs` à instructions de premier niveau** d'un host non web : non intercepté (§ 1).
