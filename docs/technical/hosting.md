# Hosting et interactions HTTP — conception interne

> Domaine : le package `Enx.NetCord.Testing.Hosting`, et ce que le cœur gagne pour lui : API de branchement,
> signature Ed25519, voie HTTP des interactions. Décision : [ADR 0010](../adr/0010-hosting-integration.md) (proposée).
> Tenu par l'`interactions-implementer` ([README](README.md)).

**Rien n'est livré.** Tout ce fichier est « à implémenter », lot par lot : chaque lot récrit sa section au présent,
telle que le code est livré, et retire sa ligne du tableau des lots. « § N » désigne une section de l'ADR 0010.

## Lots

| Lot | Agent | Contenu | Écrit dans | Dépend de |
| --- | --- | --- | --- | --- |
| M5-02A | `interactions-implementer` | signature Ed25519 managée, paire de clés d'un fake | `Interactions/Http/`, tests | M5-ADR-10 |
| M5-01A | `gateway-implementer` | API de branchement du cœur : `Token`, `PublicKey`, `Create…Configuration` | `FakeDiscord.cs`, `Gateway/GatewayClientFactory.cs`, tests, [`gateway.md`](gateway.md) | M5-02A |
| M5-01 | `interactions-implementer` | package Hosting : `AddFakeDiscord`, `UseFakeDiscord`, gardes, cycle de vie | `src/Enx.NetCord.Testing.Hosting/**`, tests `Hosting/` | M5-01A |
| M5-02 | `interactions-implementer` | voie HTTP : `PostAsync`, `PingAsync`, `EndpointStatusCode` | `Interactions/**`, `State/**`, tests, [`interactions.md`](interactions.md), [`state.md`](state.md) | M5-02A, M5-01A ; M5-01 pour les tests sur un host |
| M5-03 | `test-engineer` | samples : host réel du bot Gateway, bot HTTP | `samples/**` | M5-01, M5-02 |
| PAR-SEAM-05 | `parity-auditor` | seams Hosting dans « Seams NetCord surveillés » de `sources.md` | `docs/parity/sources.md` | M5-01 |

M5-02A précède M5-01A parce que `PublicKey` appelle le signataire ; M5-01A et M5-02 ne touchent pas les mêmes
fichiers. Les lots qui écrivent dans `State/` suivent la règle n° 2 d'`AGENTS.md`.

Projets de test : `tests/Enx.NetCord.Testing.Tests` reçoit une référence au package Hosting, `Microsoft.Extensions.Hosting`,
`NetCord.Hosting.Services`, `NetCord.Hosting.AspNetCore`, `Microsoft.AspNetCore.TestHost`, `libsodium` et le
`FrameworkReference` `Microsoft.AspNetCore.App`. Ces paquets ne sont **jamais** des dépendances de `src/` (§ 5).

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
| Commandes | `Hosting/NetCord.Hosting.Services/ApplicationCommands/ApplicationCommandServiceHostedService.cs` | au démarrage, un `ApplicationCommandServiceManager` et **un** `RegisterCommandsAsync` global, avec le `RestClient` du conteneur, dont le jeton doit être `IEntityToken` |
| Exécution | `…/ApplicationCommands/ApplicationCommandInteractionHandler.cs`, `ApplicationCommandResultHandler.cs` | un scope par interaction, pré-exécution, `service.ExecuteAsync`, puis *result handler* : un `IFailResult` est journalisé et renvoyé par `SendResponseAsync(Message(failResult.Message))` ; le même handler sert Gateway, shardé et HTTP |
| HTTP | `Hosting/NetCord.Hosting.AspNetCore/HttpEventParser.cs`, `IHttpInteractionParser.cs`, `IHttpInteractionProcessor.cs` | `PublicKey` absent ⇒ `InvalidOperationException` ; lit `X-Signature-Ed25519`, `X-Signature-Timestamp` et **`request.ContentLength`** octets ; valide `timestamp ‖ corps` ; en-tête absent ou signature fausse ⇒ 401 ; `PingInteraction` ⇒ `Pong` écrit par NetCord ; type inconnu ⇒ 400 ; le répondeur écrit le callback dans le corps puis `CompleteAsync` |
| Validateur | `NetCord/Rest/HttpEventValidator.cs`, `NetCord/Libsodium.cs`, `NetCord/NetCord.csproj` | clé de 64 caractères hexadécimaux, signature de 128 ; `crypto_sign_ed25519_verify_detached` par `LibraryImport("libsodium")` ; **aucune** `PackageReference` vers libsodium (`Documentation/guides/installing-native-dependencies.md` : à la charge du bot) |
| `PING` | `NetCord/PingInteraction.cs`, `NetCord/IInteraction.cs` | le constructeur déréférence `user` (ou `member` avec `guild_id`) et énumère `entitlements` : un `PING` sans eux fait lever NetCord |
| Sans Hosting.AspNetCore | `NetCord/Rest/HttpInteractionFactory.cs` | `Create(octets, répondeur, client)` et `HttpEventValidator` sont publics : un endpoint écrit à la main suit le même protocole |

BCL : `Microsoft.NETCore.App.Ref` 10.0.16 et 11.0.1 (`System.Security.Cryptography.xml`) n'ont aucun type Ed25519.

## Hypothèses

| # | Point | Statut | Lot qui le prouve ou le consigne |
| --- | --- | --- | --- |
| H1 | `IHostedLifecycleService` : `StartingAsync` de tous les services avant tout `StartAsync`, `StartedAsync` après tous ; une exception de `StartedAsync` sort de `host.StartAsync()` | supposé (docs .NET) | M5-01, test |
| H2 | `TestServer` transmet `Content-Length` d'un `ByteArrayContent` | supposé | M5-02, test |
| H3 | `TestServer` rend la réponse au client dès `CompleteAsync`, avant la fin du handler | supposé | M5-02, test (handler qui répond puis envoie un followup) |
| H4 | `X-Signature-Timestamp` : secondes Unix en décimal | hypothèse (non documenté) | UR à attribuer |
| H5 | `User-Agent: Discord-Interactions/1.0 (+https://discord.com)` | hypothèse (non documenté) | UR à attribuer |
| H6 | Payload du `PING` : `id`, `application_id`, `type`, `token`, `version`, `user` (utilisateur système de Discord), `entitlements: []`, `authorizing_integration_owners: {}`, `app_permissions`, `attachment_size_limit` | hypothèse ; `overview.mdx` ne montre que `type` | UR à attribuer |
| H7 | Corps d'une réponse hors 2xx jamais lu ; 2xx sans corps = pas de réponse inline | 202 sans corps documenté (`receiving-and-responding.mdx`) ; le reste : hypothèse | UR à attribuer |
| H8 | Contrôle de routine de Discord : signature bien formée d'une autre clé | documenté sans détail (`overview.mdx`) | — |

## API de branchement du cœur — à implémenter (M5-01A)

Cinq membres publics de `FakeDiscord` (§ « API publique »), sans logique nouvelle : ils ouvrent ce que les fabriques
font déjà.

| Membre | Rend |
| --- | --- |
| `Token` | l'instance `BotToken` du fake, typée `IEntityToken` ; lisible après la fermeture |
| `PublicKey` | la clé publique de la paire du fake (M5-02A), 64 caractères hexadécimaux minuscules ; calculée une fois, à la première lecture ; lisible après la fermeture |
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
- Le lot retire de `gateway.md` (« À implémenter ») le renvoi « M5-01 … M5-ADR-10 » et décrit les membres dans
  « Fabriques ».

## Signature Ed25519 — à implémenter (M5-02A)

`Interactions/Http/Ed25519.cs`, `internal static`, sans dépendance : `System.Numerics.BigInteger` et
`System.Security.Cryptography.SHA512`. Transcription de la RFC 8032, § 5.1.5 et § 5.1.6 (code de référence du § 6).
Pas de temps constant : la clé est jetable (§ « Options »).

- Constantes : `p = 2^255 − 19` ; `L = 2^252 + 27742317777372353535851937790883648493` ; `d = −121665 / 121666 mod p` ;
  point de base `B`, `y = 4/5 mod p`, `x` pair. Points en coordonnées étendues, addition complète, multiplication
  scalaire par doublements et additions.
- Clé : `h = SHA-512(graine)` ; `a` = les 32 premiers octets, petit-boutistes, bornés (trois bits bas à 0, bit 255 à
  0, bit 254 à 1) ; `préfixe` = les 32 suivants ; clé publique `A = encode([a]B)`.
- Signature de `M` : `r = SHA-512(préfixe ‖ M) mod L` ; `R = encode([r]B)` ; `k = SHA-512(R ‖ A ‖ M) mod L` ;
  `S = (r + k·a) mod L` ; résultat `R ‖ S`, 64 octets. `encode` : `y` sur 32 octets petit-boutistes, bit de poids
  fort = bit bas de `x`.
- **Paire d'un fake** (`InteractionSigningKey`, calculée une fois, à la demande) : graine =
  `SHA-256(UTF-8("Enx.NetCord.Testing/ed25519/v1/" + ID d'application en décimal))`. **Clé étrangère** (signature
  `Invalid`) : même formule, suffixe `/invalid`.
- Tests sans bibliothèque native : vecteurs de la RFC 8032, § 7.1 (TEST 1, 2, 3, 1024 et SHA(abc)) : clé publique et
  signature. Test croisé, avec `libsodium` : `new HttpEventValidator(clé).Validate(signature, horodatage, corps)`
  accepte la signature du fake, refuse un corps altéré et la clé étrangère. Mesurer le coût d'une signature ; s'il
  dépasse quelques millisecondes, une table de multiples de `B` suffit.

## Package Hosting — à implémenter (M5-01)

Projet : références au cœur et à `NetCord.Hosting`, rien d'autre (retirer la référence au harnais Services,
`NetCord.Hosting.Services`, `NetCord.Hosting.AspNetCore` et le `FrameworkReference`). Une classe publique,
`FakeDiscordHostingExtensions`, namespace `Enx.NetCord.Testing` ; le reste est interne.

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
   de cycle de vie. Les clients présents à cet instant (`GatewayClient`, `ShardedGatewayClient`, `RestClient`
   parmi les descripteurs) sont notés pour lui.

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

- **`StartingAsync` : garde.** Pour chaque client noté, relit `IOptions<T>.Value` et compare ce que le
  `PostConfigure` y a posé (provider ou fabrique, `Hostname`, `RequestHandler`, `RestClientConfiguration`, `Token`,
  `PublicKey`) ; vérifie que l'`ITokenFactory` résolue est celle du fake. Sinon `InvalidOperationException` « The
  NetCord options of the host no longer carry the transport of the fake ({type}.{property}): something configured
  them after AddFakeDiscord. Call AddFakeDiscord last. ». Rien n'est encore connecté.
- **`StartedAsync` : prêt.** Pour `GatewayClient` puis `ShardedGatewayClient`, s'ils sont notés et que
  `AutoStartStop` vaut vrai : `discord.Gateway.WaitForReadyAsync(client, cancellationToken)`. Son exception
  (close codes compris) sort telle quelle. Un host REST seul n'attend rien.
- Les quatre autres méthodes ne font rien : l'arrêt est celui de NetCord.Hosting (`CloseAsync`).

### Tests (`tests/Enx.NetCord.Testing.Tests/Hosting/`)

Host Gateway : prêt au retour de `StartAsync`, `PUT` des commandes dans `Recorded`, `DispatchAsync` jusqu'au module
(`hosting:gateway`, `services:minimal-api` avec `host.AddSlashCommand`), commande texte par message seedé,
`Disconnect(code, clientDuHost)` puis reprise, exception d'un module rendue en message par le *result handler*.
Jeton de la configuration ignoré : `client.Token` est `discord.Token`. Seams de temps du bot gardés. Refus : appel
avant `AddDiscordGateway`, host sans NetCord.Hosting, deux fakes, `ConfigureDiscordGateway` posé après (garde), intent
privilégié non activé (4014 dans le message). `AutoStartStop` faux. Shardé (`hosting:sharded`) : un shard par défaut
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
   hexadécimal minuscule, `X-Signature-Timestamp`, `User-Agent` (H5) ; `SendAsync` avec `ResponseContentRead`. Une
   exception du transport, dont celle que `TestServer` relance de l'application, sort telle quelle ;
6. statut noté **avec l'interaction** (observation, comme `HandlerFaults` : ni fait ni dispatch, mais elle réveille
   les attentes) : `InteractionResult.EndpointStatusCode`, aussi rendu par `GetResult` ;
7. `Valid` et statut hors 2xx ⇒ `InvalidOperationException` « The interactions endpoint answered {status} to the
   validly signed interaction {id}. », suivie pour 401 de « The host does not verify signatures with the public key
   of this fake: call AddFakeDiscord(discord), or give the bot discord.PublicKey. » ;
8. `Valid`, 2xx et corps non vide ⇒ entrée inline existante `(interactionId, contentType, octets)`, multipart
   compris ; corps vide ⇒ rien. Hors `Valid`, le corps n'est jamais lu ;
9. `TakeResult`.

- **`PING` dans l'état** : interaction de type 1 ; la règle `rule:callback-type` y accepte 1 seul, tout autre type
  est refusé 400 `50035` « Value must be one of (1,). », gardé dans `RejectedCallbacks`. Les routes à jeton lui
  appliquent leurs règles ordinaires. Payload : H6 ; `user` et `entitlements` sont nécessaires à NetCord.
- **Barrière** : le retour de `SendAsync`. Un bot qui répond puis continue (followup) s'attend par
  `Interactions.WaitForAsync` (H3) ; l'écrire dans la XML doc de `PostAsync`.
- **Délai de 3 s** : inchangé, comparé sur l'horloge du fake à l'entrée inline.
- Tests (`Interactions/Http/`, un host `TestServer` avec NetCord.Hosting.AspNetCore) : slash, composant, modal et
  autocomplétion en inline (`Callback.Entry` `Inline`, aucun callback dans `Recorded`, `Interaction.Guild` `null`) ;
  `defer` puis followup attendu ; réponse par REST et 202 (`Entry` `Rest`) ; `PING` ⇒ `Pong` (`interaction:1`,
  `callback:1`) ; endpoint qui répond 4 à un `PING` ⇒ refus « (1,) » (le test de M2-T-04, par la voie HTTP) ;
  `Invalid` et `Missing` ⇒ 401, rien d'appliqué ; clé d'un autre fake ⇒ exception avec la cause ; route inconnue ⇒
  exception ; horloge avancée de 3 s dans le handler ⇒ `10062` dans `RejectedCallbacks` ; endpoint écrit avec
  `HttpEventValidator` et `HttpInteractionFactory` seuls ; même fake, mêmes octets de signature
  (`hosting:http-interactions`, `harness:direct-http-transport`).
- Le lot décrit la voie dans `interactions.md` (« Voies de livraison », « À implémenter ») et l'observation dans
  `state.md` (« Interactions dans l'état »).

## Samples — à implémenter (M5-03)

- `samples/SampleBot` : sortir de `Program.cs` un `SampleBotHost` (`CreateBuilder(args)` : les enregistrements ;
  `Build(builder)` : le host et ses modules), que `Program.cs` et les tests appellent. `SampleBot.Tests` teste ce
  host par `AddFakeDiscord`, sans réenregistrer les modules ; garder un test de module par `discord.Services()`
  pour montrer les deux usages (§ 4).
- Bot HTTP : un second sample ASP.NET minimal (`AddDiscordRest`, `AddHttpApplicationCommands`,
  `UseHttpInteractions("/interactions")`), testé par `WebApplicationFactory<Program>` et `PostAsync`, avec le paquet
  `libsodium` dans le projet de test.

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
  ASP.NET du bot.
- **`verify_key`** : quand `GET /applications/@me` sera lié, il rendra `discord.PublicKey`.
- **`Program.cs` à instructions de premier niveau** d'un host non web : non intercepté (§ 1).
