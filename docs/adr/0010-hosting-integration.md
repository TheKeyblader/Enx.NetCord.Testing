# 0010 — Hosting : brancher un `IHost` sur le fake, interactions HTTP signées

- **Statut** : Proposée
- **Date** : 2026-12-29
- **Auteur** : agent `architect`
- **Tâches liées** : M5-ADR-10 ; M5-01 (découpée : M5-01A, M5-01), M5-02 (découpée : M5-02A, M5-02), M5-03 ;
  à créer : M5-00, PAR-SEAM-05
- **Points utilisateur** (`docs/user-review.md`) : UR-217 (signature managée, clé dérivée), UR-218 (API publique,
  packages, webhook events), UR-219 (démarrage, erreurs, attente), UR-220 (forme des requêtes HTTP de Discord)

> Cette ADR porte la décision. Seams lus fichier par fichier, règles de recopie des options, messages d'erreur,
> algorithme de signature, hypothèses et consignes par lot : [`docs/technical/hosting.md`](../technical/hosting.md)
> ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Un bot NetCord réel est un `IHost`, parfois avec un endpoint ASP.NET qui reçoit les interactions en HTTP. Les ADR
[0004](0004-fake-discord-public-api.md), [0007](0007-interaction-model.md) (§ 3, § 4), [0008](0008-services-harness.md)
et [0009](0009-gateway-fake.md) (§ 7, § 9, § 11) renvoient ici quatre questions : brancher ce host sans le réécrire,
reconnaître un client construit par NetCord.Hosting, signer une interaction HTTP, situer le harnais Services.

**Vérifié** dans `netcord` @ `92e737c` (`Hosting/**` et les fichiers cités sont identiques au tag `1.0.0-beta.30`,
la version de `Directory.Packages.props`) :

- Les trois `AddDiscord…` (`Rest`, `Gateway`, `ShardedGateway`) lient les options à la section `Discord`, leur
  appliquent le délégué du bot par `PostConfigure`, puis construisent le client à partir d'elles. Les options
  exposent **tous** les seams du tableau de l'ADR 0009, § 9, **sauf le journal** : NetCord.Hosting impose le sien.
- Le jeton est construit par `ConfigurationHelper.ParseToken`, qui consulte d'abord un service **public**,
  `ITokenFactory`. Chaque `AddDiscord…` enregistre `IOptions<IDiscordOptions>` (`Token`, `PublicKey`).
- `GatewayClientHostedService` attend `client.StartAsync()` ; `ApplicationCommandServiceHostedService` enregistre
  au démarrage les commandes de chaque service (sauf `AutoRegisterCommands` à faux), par **un**
  `RegisterCommandsAsync` global, avec le `RestClient` du conteneur.
- `NetCord.Hosting.Services` transforme l'exception d'un module en résultat, que son *result handler* journalise
  et renvoie à l'utilisateur en message : elle n'atteint jamais le journal du client.
- HTTP (`NetCord.Hosting.AspNetCore`) : en-têtes `X-Signature-Ed25519` et `X-Signature-Timestamp`, vérification de
  `timestamp ‖ corps` par `HttpEventValidator` ; en-tête absent ou signature fausse ⇒ 401 ; NetCord répond seul
  `PONG` à un `PING` ; `PingInteraction` déréférence `user` et `entitlements`. Le répondeur écrit le corps, appelle
  `CompleteAsync()`, puis **rend la main au module**, qui continue pendant que la réponse voyage.
- `HttpEventValidator` appelle **libsodium par P/Invoke**, et le paquet `NetCord` **ne livre pas** cette
  bibliothèque : son guide demande au bot de l'installer (paquet NuGet `libsodium` ou bibliothèque du système).
- BCL : le pack de référence `Microsoft.NETCore.App.Ref` 10.0.16 (et 11.0.1) n'a **aucun** type Ed25519.

**Vérifié** dans les sources .NET 10 (`Host.StartAsync`, `Microsoft.AspNetCore.TestHost`) : l'ordre et les
exceptions d'`IHostedLifecycleService`, `HostOptions.StartupTimeout`, le `Content-Length` transmis par `TestServer`,
et sa réponse, publiée au client **sur un autre fil** que celui du handler. **Supposé** : côté Discord, la forme du
`PING`, de l'horodatage et du `User-Agent` (UR-220).

## Options

### Branchement

- **A — `PostConfigure` des options NetCord.** Le host construit ses clients par le code de NetCord.Hosting ; le
  fake n'y pose que ses seams. Limite : pas de seam pour le journal.
- **B — Remplacer les descripteurs** des trois clients par des fabriques qui appellent `discord.CreateGatewayClient(…)`.
  Il faudrait recopier chaque propriété des options et réécrire les journaux de NetCord.Hosting, qui sont
  internes : le host testé ne serait plus celui de production.
- **C — `InternalsVisibleTo`** du cœur vers le package Hosting, au lieu d'une API publique : deux versions
  désassorties casseraient à l'exécution (ADR 0008, § 1).

### Signature Ed25519

| | A — libsodium par P/Invoke | B — implémentation managée | C — remplacer `IHttpInteractionParser` |
| --- | --- | --- | --- |
| Coût | ~40 lignes | ~150 lignes (transcription de la RFC 8032, § 6) et ses vecteurs de test | ~30 lignes |
| Portabilité | celle de libsodium, que rien dans nos dépendances ne livre | toute plateforme .NET, AOT compris | toute plateforme |
| Clé publique | calculée par libsodium : un bot **Gateway** en aurait besoin pour démarrer | calculée sans bibliothèque native | sans objet |
| Risque | appel natif dans le cœur ; casse si NetCord change de vérificateur | une erreur de calcul, vue aussitôt : libsodium vérifie chaque signature dans les tests. Ni canal caché ni clé à protéger : elle est jetable, dérivée d'un ID public | ne teste plus la vérification du bot ; lie le fake à ASP.NET |
| Fidélité | vraie signature | vraie signature | aucune |

### Réponse inline puis route à jeton

Un module qui répond inline puis enchaîne un followup atteint le fake **avant** que le test ait lu la réponse HTTP :
la route à jeton verrait une interaction sans réponse et rendrait `10015`.

- **A — Retenir la route à jeton** tant que la livraison HTTP n'a pas rendu son issue. Sans horloge ; un appel REST
  peut alors se suspendre, et un handler fautif (route à jeton **avant** de répondre) n'est jugé qu'à la fin.
- **B — Lire la réponse plus tôt côté test** (`ResponseHeadersRead`, `HttpMessageHandler` du fake). **Ne supprime
  pas la course** : `TestServer` réveille toujours le client sur un autre fil, pendant que le module poursuit de
  façon synchrone jusqu'à son appel REST ; un vrai socket, pareil.
- **C — Appliquer la réponse côté serveur**, par un `IHttpInteractionParser` du fake dans le pipeline du bot.
  Supprime la course et rend `10015` aussitôt, mais remplace le parseur de production (vérification comprise),
  impose ASP.NET et ne couvre pas un endpoint écrit à la main.

## Décision

**Branchement A, par une API publique du cœur ; signature B ; route à jeton retenue (A).** La voie HTTP vit dans
le **cœur** et ne demande qu'un `HttpClient` ; le package Hosting ne dépend pas d'ASP.NET.

### 1. Brancher un host

`services.AddFakeDiscord(discord)` (ou `builder.UseFakeDiscord(discord)`) ajoute un `PostConfigure` aux trois types
d'options NetCord, qu'ils servent ou non, et applique le tableau de l'ADR 0009, § 9 :

| Options | Toujours celles du fake | Celles du bot, sinon celles du fake | Celles du bot |
| --- | --- | --- | --- |
| `GatewayClientOptions` | `Token`, `PublicKey`, provider WebSocket, compression, `Hostname`, transport de `RestClientConfiguration` | `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` | intents, shard, présence, cache, `AutoStartStop`… |
| `ShardedGatewayClientOptions` | les mêmes, par shard | les mêmes ; `TotalShardCount` (1 sans `ShardRange`), `MaxConcurrency` (le nombre de shards) | le reste |
| `RestClientOptions` | `Token`, `PublicKey`, `Hostname`, `RequestHandler`, `RateLimitManager` | — | `Version`, `DefaultRequestProperties` |

- **Une seule source des règles.** Le package Hosting ne connaît aucun seam : il demande au cœur une configuration
  branchée (`CreateGatewayClientConfiguration`…, « API publique ») et la recopie dans les options. La stratégie de
  reconnexion sans délai y naît **avec** le provider de son client, comme dans la fabrique.
- **À appeler en dernier**, après les `AddDiscord…` du bot : le `PostConfigure` du fake passe alors après le
  délégué du bot. L'appel lève `InvalidOperationException` si aucun `AddDiscord…` ne le précède (un client
  construit à la main se branche par `discord.CreateGatewayClient`), ou si un **autre** fake est déjà branché ; le
  même fake deux fois est sans effet. Un host, un fake ; plusieurs hosts peuvent partager un fake.
- **Garde au démarrage.** Avant qu'aucun service hébergé ne démarre, le host vérifie, pour chaque client NetCord
  que le conteneur sait fournir (liste lue **au démarrage** : un client ajouté après `AddFakeDiscord` y est), que
  ses options finales et la fabrique de jetons sont toujours celles du fake, et refuse de démarrer sinon : rien
  d'ajouté après coup ne peut renvoyer le bot vers le vrai Discord.
- **Journal.** Le client du host garde le journal de NetCord.Hosting. L'amendement 09D de l'ADR 0009 ne s'y
  applique donc pas : `DispatchAsync` rend la photographie, et l'exception d'un handler va aux journaux du host.
- **Reste au développeur** : offrir un point où ajouter des services avant `Build()` (une méthode qui rend le
  builder, ou `WebApplicationFactory` pour une application web) ; disposer le host avant le fake.

**Rejeté :** les options B et C ; brancher sans contrôle d'ordre (un oubli enverrait le jeton réel sur le réseau) ;
intercepter un `Program.cs` à instructions de premier niveau d'un host non web (`HostFactoryResolver`, réflexion).

### 2. Le client Gateway du host

- **Rattachement par le jeton, sans registre.** `AddFakeDiscord` enregistre une `ITokenFactory` qui rend
  **l'instance** de jeton du fake. La règle de l'ADR 0009, § 7 vaut telle quelle :
  `WaitForReadyAsync(client)`, `Disconnect(code, client)`, `RequestReconnect` et `InvalidateSession` acceptent le
  client résolu par `host.Services.GetRequiredService<GatewayClient>()`, ou un shard du client shardé.
- **`host.StartAsync()` rend la main quand le bot est prêt.** Une fois tous les services hébergés démarrés, le
  branchement attend `WaitForReadyAsync` pour le client (ou chaque shard) que le host démarre lui-même. Un intent
  privilégié non activé fait échouer `StartAsync` avec son close code. Les commandes sont alors enregistrées sur
  le fake : `discord.Recorded` montre le `PUT` du host. Sans `AutoStartStop`, rien n'est attendu. L'attente suit
  le jeton du démarrage, que le host annule à `HostOptions.StartupTimeout` : c'est la borne d'un host que le test
  ne démarre pas lui-même (`WebApplicationFactory`).
- **Shardé** : mêmes défauts que la fabrique (amendement 09C, 15) : un shard sans `TotalShardCount`, un seul lot
  sans `MaxConcurrency`, donc ni `GET /gateway/bot` ni 5 secondes réelles.

**Rejeté :** un registre des clients du host ; reconnaître un client par le texte de son jeton (deux fakes par
défaut ont le même) ; laisser le test attendre `READY` lui-même (une ligne que tous écriraient).

### 3. Interactions HTTP signées

- **Signature managée, interne au cœur.** La paire de clés est dérivée de l'ID de l'application, sans hasard :
  même test, même clé, mêmes signatures. `discord.PublicKey` la publie en hexadécimal ; `AddFakeDiscord` l'écrit
  dans `IDiscordOptions.PublicKey`, à la place de celle du bot.
- **Troisième voie de l'ADR 0007, § 3 : `request.PostAsync(client, requestUri)`.** L'interaction est créée dans
  l'état, puis les **mêmes octets** que les autres voies partent en `POST`, avec les deux en-têtes de signature et
  l'horodatage de l'horloge du fake. Le `HttpClient` est celui du test (`TestServer`, `WebApplicationFactory`, tout
  autre) : le fake ne dépend ni de TestHost ni de NetCord.Hosting.AspNetCore, un endpoint écrit sans eux se teste de même.
- **Réponse inline.** Un statut 2xx avec un corps est l'entrée inline de l'ADR 0007 : même validateur, même
  mutation, `Callback.Entry` vaut `Inline`, un refus se lit dans `RejectedCallbacks`. Un 2xx sans corps (le 202
  documenté) est l'absence de réponse inline : le bot répond par REST.
- **Une livraison en cours retient les routes à jeton.** De la création de l'interaction jusqu'à ce que `PostAsync`
  ait **réglé** la réponse de l'endpoint (appliquée, refusée, absente, ou envoi échoué), une requête du bot à une
  route à jeton de cette interaction, **encore sans réponse**, attend, sans horloge, la première de deux choses :
  une réponse initiale acceptée, par l'entrée inline **ou** par la route de callback, ou cette issue ; puis elle
  est jugée comme toujours. `defer` puis followup, ou réponse puis `ModifyResponseAsync`, enchaînés sans suspension,
  réussissent donc dans l'ordre où le bot les écrit. N'attendent jamais : la route de callback (un bot peut
  répondre par REST), une interaction déjà répondue, les autres voies. C'est, avec le délai d'interception, la
  seconde exception à l'invariant « un appel REST se termine sans suspension » de l'ADR 0009, § 7 ; la garantie
  de `FlushAsync` n'en dépend pas : un handler HTTP n'est pas un handler de dispatch.
- **Handler qui attend une route à jeton avant d'avoir répondu**, ou, pour un endpoint écrit à la main, avant
  d'avoir **terminé** sa réponse HTTP. Discord lui rendrait `10015` aussitôt ; ici il ne peut plus répondre, et la
  livraison ne finit que par le jeton du test, le `HttpClient.Timeout` du test (100 s par défaut) ou la fermeture
  du fake. L'appel retenu reçoit alors le `10015` de l'ADR 0007, et `PostAsync` lève en nommant la faute et toute
  requête retenue pendant la livraison, même annulée depuis. Jamais de blocage muet ; toujours passer le jeton du test.
  Le second cas ne vaut que si le corps écrit n'est pas **entier** : un corps entier est lu et appliqué sans attendre
  la fin de la réponse HTTP, et la route à jeton aboutit.
- **Barrière de la voie** (ADR 0007, § 4) : `PostAsync` rend la photographie quand la réponse est réglée. Un appel
  retenu, libéré à cet instant, peut ne pas y figurer : ce que le bot fait **après** avoir répondu s'attend par
  `Interactions.WaitForAsync`.
- **`PING` : `discord.Interactions.PingAsync(client, requestUri)`.** C'est la vérification que Discord fait de
  l'endpoint, pas le geste d'un utilisateur : pas de requête fluente. L'interaction de type 1 existe dans l'état ;
  seul `PONG` y est accepté (règle de l'ADR 0007, § 5).
- **Erreurs de signature.** `HttpInteractionOptions.Signature` vaut `Valid`, `Invalid` (bien formée, d'une autre
  clé : le contrôle de routine de Discord) ou `Missing`. Hors `Valid`, le statut se lit dans
  `InteractionResult.EndpointStatusCode` (401 attendu) et le corps n'est jamais pris pour une réponse. Avec `Valid`,
  un statut hors 2xx est une faute de montage : `InvalidOperationException` (statut ; pour 401, la clé publique).
- **libsodium reste requis par NetCord** pour vérifier : un bot HTTP référence déjà le paquet `libsodium`, et son
  projet de test le reçoit par lui. Nos projets de `tests/` et de `samples/` le référencent, eux seuls.

**Rejeté :** les options A et C de la signature, B et C de la course ; une paire de clés aléatoire ; `PING` comme
`InteractionRequest` (ni voie directe ni Gateway ne le livrent) ; un middleware ASP.NET qui dirait au fake quand
le handler a fini (un maillon que la production n'a pas) ; un délai de garde réel dans le fake.

### 4. Les modules du host

Le host **est** le harnais : il a ses modules, son conteneur, ses scopes, son *result handler*. Aucune API de plus.

- Bot Gateway : `request.DispatchAsync()` ; bot HTTP : `request.PostAsync(…)` ; commande texte : un message seedé,
  puis `FlushAsync`. Les commandes enregistrées au démarrage remplissent le registre : les requêtes sont validées
  contre elles et portent leur vrai `data.id` (ADR 0007, § 1).
- Le test lit ce que voit l'utilisateur (`InteractionResult`, `discord.Recorded`, l'état), pas l'`IExecutionResult` :
  l'exception d'un module devient le message d'échec du *result handler*, comme en production.
- `discord.Services()` reste l'outil des tests de **modules** (NetCord.Services nu, exception relancée). Les deux
  ne se cumulent pas sur un même fake : chacun enregistre les commandes, et un `PUT` remplace la liste.

### 5. Packages et périmètre

- `Enx.NetCord.Testing.Hosting` référence le cœur et `NetCord.Hosting`, rien d'autre : les abstractions
  `Microsoft.Extensions.*` qu'il emploie viennent par ce paquet. **Pas** de `FrameworkReference` ASP.NET, ni
  NetCord.Hosting.Services, ni NetCord.Hosting.AspNetCore, ni le harnais Services. Aucune réflexion : compatible AOT.
- Le cœur ne gagne aucune dépendance. `tests/` et `samples/` reçoivent `Microsoft.AspNetCore.TestHost`,
  `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory`) et `libsodium`, jamais `src/` : lot M5-00.
- **Hors périmètre** : les *webhook events* HTTP (`hosting:webhook-events`, à décider à part) ; la relance des
  exceptions d'un handler du host ; un `verify_key` de l'application (à poser avec sa route).

## API publique proposée

Cœur, namespace `Enx.NetCord.Testing` :

```csharp
public sealed class FakeDiscord
{
    /// <summary>Gets the token the bot authenticates with; a client built with this instance belongs to this fake.</summary>
    public IEntityToken Token { get; }
    /// <summary>Gets the hex-encoded Ed25519 public key that verifies the HTTP interactions signed by this fake.</summary>
    public string PublicKey { get; }

    /// <summary>Returns a new configuration for one REST client: the fake's transport, the caller's other settings.</summary>
    /// <remarks>One configuration per client: the client disposes the handler it receives.</remarks>
    public RestClientConfiguration CreateRestClientConfiguration(RestClientConfiguration? configuration = null);
    /// <summary>Returns the configuration <see cref="CreateGatewayClient"/> would use: build the client with <see cref="Token"/>.</summary>
    public GatewayClientConfiguration CreateGatewayClientConfiguration(GatewayClientConfiguration? configuration = null);
    public ShardedGatewayClientConfiguration CreateShardedGatewayClientConfiguration(ShardedGatewayClientConfiguration? configuration = null);
}

public abstract class InteractionRequest
{
    /// <summary>Creates the interaction and POSTs its signed payload to the bot's HTTP endpoint; a 2xx body is the inline response.</summary>
    /// <remarks>Until the response is settled, the bot's requests to the token routes of this unanswered interaction wait for it: an endpoint must complete its HTTP response before it awaits one.</remarks>
    /// <exception cref="InvalidOperationException">The endpoint answered a validly signed request with a non-success status, or never answered while the bot waited on a token route.</exception>
    public Task<InteractionResult> PostAsync(HttpClient client, [StringSyntax(StringSyntaxAttribute.Uri)] string requestUri,
        HttpInteractionOptions? options = null, CancellationToken cancellationToken = default);
}

public sealed class FakeDiscordInteractions
{
    /// <summary>Sends the signed PING Discord sends to verify an Interactions Endpoint URL; only PONG is an accepted response.</summary>
    public Task<InteractionResult> PingAsync(HttpClient client, [StringSyntax(StringSyntaxAttribute.Uri)] string requestUri,
        HttpInteractionOptions? options = null, CancellationToken cancellationToken = default);
}

public sealed class HttpInteractionOptions { public HttpInteractionSignature Signature { get; init; } }
/// <summary>What the signature headers carry: this fake's signature, a well-formed one from another key, or nothing.</summary>
public enum HttpInteractionSignature { Valid = 0, Invalid = 1, Missing = 2 }

public sealed class InteractionResult
{
    /// <summary>Gets the status the bot's endpoint answered with, for an interaction delivered over HTTP; otherwise null.</summary>
    public HttpStatusCode? EndpointStatusCode { get; }
}
```

Package `Enx.NetCord.Testing.Hosting`, même namespace que `FakeDiscord` :

```csharp
public static class FakeDiscordHostingExtensions
{
    /// <summary>Wires the NetCord clients of this host to the fake: transport, token, public key. Call it after the bot's AddDiscord… calls.</summary>
    /// <exception cref="InvalidOperationException">No NetCord.Hosting client is registered yet, or another fake is already wired.</exception>
    public static IServiceCollection AddFakeDiscord(this IServiceCollection services, FakeDiscord discord);
    public static IHostBuilder UseFakeDiscord(this IHostBuilder builder, FakeDiscord discord);
}
```

Exemples (pseudo-tests ; `SampleBotHost` et `Program` sont le code du bot) :

```csharp
async Task Ping_ThroughTheRealHost_RepliesPong()                    // a Gateway bot
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
    var builder = SampleBotHost.CreateBuilder(args: []);            // the bot's own registrations
    builder.Services.AddFakeDiscord(discord);                       // last
    using var host = SampleBotHost.Build(builder);                  // adds the modules, as Program.cs does
    await host.StartAsync(ct);                                      // connected, READY, commands registered on the fake
    var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(ct);
    Assert.Equal("Pong!", result.Response!.Content);
    discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, host.Services.GetRequiredService<GatewayClient>());
    await discord.Gateway.FlushAsync(ct);                           // the host's client reconnected and resumed
}

async Task Ping_OverSignedHttp_RepliesInline()                      // an ASP.NET Core bot
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
    await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        web.ConfigureTestServices(services => services.AddFakeDiscord(discord)));
    using var http = app.CreateClient();
    var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, "/interactions", cancellationToken: ct);
    Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
    Assert.Equal("Pong!", result.Response!.Content);
    var forged = await discord.Interactions.PingAsync(http, "/interactions", new() { Signature = HttpInteractionSignature.Invalid }, ct);
    Assert.Equal(HttpStatusCode.Unauthorized, forged.EndpointStatusCode);
}
```

## Conséquences

- Le host testé est celui de production, construit par NetCord.Hosting ; le test n'ajoute qu'une ligne. Le prix :
  il faut l'appeler en dernier, et le bot doit laisser le test atteindre ses services avant `Build()`.
- Le cœur porte ~150 lignes de cryptographie, figées par une RFC et prouvées deux fois (vecteurs de la RFC,
  libsodium). Si la BCL offre un jour Ed25519, le signataire se remplace sans changer l'API.
- **Limites assumées.** Pas de relance de l'exception d'un handler du host ; la barrière HTTP s'arrête à la réponse ;
  un handler qui attend une route à jeton avant d'avoir répondu, ou terminé sa réponse, n'a son `10015` qu'à la fin
  de la livraison ; ce second cas ne vaut que pour un corps qui n'est pas entier, si bien que le fake ne voit pas une
  réponse laissée ouverte après un corps entier ; un bot
  qui répond deux fois, inline **et** par la route de callback, voit l'une refusée selon l'ordre d'arrivée, comme
  chez Discord ; deux fakes de même ID d'application signent de la même clé ; libsodium reste nécessaire aux tests
  HTTP, par NetCord.
- **Passages rendus caducs.** Cette ADR fait foi sur le rejet d'une configuration branchée publique (ADR 0008,
  § 2 : le besoin est nouveau, NetCord.Hosting construit lui-même le client), sur « pas de requête publique pour
  `PING` » (ADR 0007, § 3), sur l'invariant REST de l'ADR 0009, § 7 (une exception de plus), sur « un client du host
  suivra le § 9 amendé » (amendement 09D), sur la ligne Hosting d'`architecture.md` et sur le gotcha de signature
  d'`AGENTS.md`.
- **Parité.** Aucune ligne promue ici. Les lots mettent à jour `interaction:1`, `callback:1`, `services:minimal-api`,
  `harness:direct-http-transport` et les lignes `hosting:*` ; `hosting:webhook-events` reste ⬜.
- **Tâches.** M5-00 (paquets, `csproj`, `.slnx`), M5-02A (signature, cœur), M5-01A (API de branchement du cœur,
  `PublicKey`), M5-01 (package Hosting), M5-02 (voie HTTP), M5-03 (samples), PAR-SEAM-05 (seams Hosting surveillés
  dans `sources.md`). Agents, fichiers, dépendances et tests : [`hosting.md`](../technical/hosting.md), « Lots ».
