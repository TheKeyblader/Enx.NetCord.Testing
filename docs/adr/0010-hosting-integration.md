# 0010 — Hosting : brancher un `IHost` sur le fake, interactions HTTP signées

- **Statut** : Proposée
- **Date** : 2026-12-29
- **Auteur** : agent `architect`
- **Tâches liées** : M5-ADR-10 ; M5-01 (découpée : M5-01A, M5-01), M5-02 (découpée : M5-02A, M5-02), M5-03 ;
  à créer : PAR-SEAM-05
- **Points utilisateur** (`docs/user-review.md`) : à attribuer (signature managée, voie HTTP dans le cœur, package
  sans ASP.NET, attente de `READY` au démarrage, exceptions des handlers du host, payload du `PING`)

> Cette ADR porte la décision. Seams lus fichier par fichier, règles de recopie des options, messages d'erreur,
> algorithme de signature, hypothèses et consignes par lot : [`docs/technical/hosting.md`](../technical/hosting.md)
> ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Un bot NetCord réel est un `IHost` : `AddDiscordGateway()`, des modules ajoutés par `AddApplicationCommands()`,
parfois un endpoint ASP.NET qui reçoit les interactions en HTTP. Les ADR [0004](0004-fake-discord-public-api.md),
[0007](0007-interaction-model.md) (§ 3 et § 4), [0008](0008-services-harness.md) et [0009](0009-gateway-fake.md)
(§ 7, § 9, § 11) renvoient ici quatre questions : comment brancher ce host sans le réécrire, comment le fake
reconnaît un client que NetCord.Hosting a construit, comment signer une interaction HTTP, et ce que devient le
harnais Services devant un host qui enregistre lui-même ses modules.

**Vérifié** dans `netcord` @ `92e737c` (`Hosting/**` et les fichiers cités sont identiques au tag `1.0.0-beta.30`,
la version de `Directory.Packages.props`) :

- Les trois `AddDiscord…` (`Rest`, `Gateway`, `ShardedGateway`) lient les options à la section `Discord`, leur
  appliquent le délégué du bot par `PostConfigure`, puis construisent le client à partir d'elles. Les options
  exposent **tous** les seams du tableau de l'ADR 0009, § 9, **sauf le journal** : NetCord.Hosting impose le sien.
- Le jeton est construit par `ConfigurationHelper.ParseToken`, qui consulte d'abord un service **public**,
  `ITokenFactory`. Chaque `AddDiscord…` enregistre `IOptions<IDiscordOptions>` (`Token`, `PublicKey`).
- `GatewayClientHostedService` attend `client.StartAsync()` ; `ApplicationCommandServiceHostedService` enregistre
  toutes les commandes au démarrage, par **un** `RegisterCommandsAsync` global, avec le `RestClient` du conteneur.
- `NetCord.Hosting.Services` transforme l'exception d'un module en résultat, que son *result handler* journalise
  et renvoie à l'utilisateur en message : elle n'atteint jamais le journal du client.
- HTTP (`NetCord.Hosting.AspNetCore`) : en-têtes `X-Signature-Ed25519` et `X-Signature-Timestamp`, vérification de
  `timestamp ‖ corps` par `HttpEventValidator` ; en-tête absent ou signature fausse ⇒ 401 ; NetCord répond seul
  `PONG` à un `PING` ; `PingInteraction` déréférence `user` et `entitlements`.
- `HttpEventValidator` appelle **libsodium par P/Invoke**, et le paquet `NetCord` **ne livre pas** cette
  bibliothèque : son guide demande au bot de l'installer (paquet NuGet `libsodium` ou bibliothèque du système).
- BCL : le pack de référence `Microsoft.NETCore.App.Ref` 10.0.16 (et 11.0.1) n'a **aucun** type Ed25519 ; le nom
  n'y apparaît que dans des identifiants de `CompositeMLDsaAlgorithm`.

**Supposé** (à prouver par les tests des lots, liste dans `hosting.md`) : le comportement de `TestServer`
(`Content-Length` transmis, réponse rendue dès qu'elle est complète) ; l'ordre et la propagation des exceptions
d'`IHostedLifecycleService` ; côté Discord, la forme du `PING`, de l'horodatage et du `User-Agent`.

## Options

### Branchement

- **A — `PostConfigure` des options NetCord.** Le host construit ses clients par le code de NetCord.Hosting ; le
  fake n'y pose que ses seams. Limite : pas de seam pour le journal.
- **B — Remplacer les descripteurs** de `RestClient`, `GatewayClient` et `ShardedGatewayClient` par des fabriques
  qui appellent `discord.CreateGatewayClient(…)`. Il faudrait recopier chaque propriété des options vers une
  configuration et réécrire les journaux de NetCord.Hosting, qui sont internes : le host testé ne serait plus
  celui de production.
- **C — `InternalsVisibleTo`** du cœur vers le package Hosting, plutôt qu'une API publique de branchement :
  rejeté, comme pour le harnais (ADR 0008, § 1) ; deux versions désassorties casseraient à l'exécution.

### Signature Ed25519

| | A — libsodium par P/Invoke | B — implémentation managée | C — remplacer `IHttpInteractionParser` |
| --- | --- | --- | --- |
| Coût | ~40 lignes | ~150 lignes (transcription de la RFC 8032, § 6) et ses vecteurs de test | ~30 lignes |
| Portabilité | celle de libsodium, que rien dans nos dépendances ne livre | toute plateforme .NET, AOT compris | toute plateforme |
| Clé publique | calculée par libsodium : un bot **Gateway** en aurait besoin pour démarrer | calculée sans bibliothèque native | sans objet |
| Risque | appel natif dans le cœur ; casse si NetCord change de vérificateur | une erreur de calcul, vue aussitôt : libsodium vérifie chaque signature dans les tests | ne teste plus la vérification du bot ; lie le fake à ASP.NET |
| Fidélité | vraie signature | vraie signature | aucune |

L'argument habituel contre une cryptographie écrite à la main (canaux cachés, protection de la clé) ne joue pas :
la clé est jetable, dérivée d'un ID public, et ne signe que des requêtes de test.

## Décision

**Branchement A, par une API publique du cœur ; signature B.** La voie HTTP vit dans le **cœur** et ne demande
qu'un `HttpClient` ; le package Hosting ne dépend pas d'ASP.NET.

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
  délégué du bot. L'appel lève `InvalidOperationException` si aucun `AddDiscord…` ne le précède (le host n'utilise
  pas NetCord.Hosting : un client construit à la main se branche par `discord.CreateGatewayClient`), ou si un
  **autre** fake est déjà branché ; le même fake deux fois est sans effet. Un host, un fake ; plusieurs hosts
  peuvent partager un fake.
- **Garde au démarrage.** Avant qu'aucun service hébergé ne démarre, le host vérifie que les options finales et la
  fabrique de jetons sont toujours celles du fake, et refuse de démarrer sinon : un `ConfigureDiscordGateway`
  ajouté après coup ne peut pas renvoyer le bot vers le vrai Discord.
- **Journal.** Le client du host garde le journal de NetCord.Hosting. L'amendement 09D de l'ADR 0009 ne s'y
  applique donc pas : `DispatchAsync` rend la photographie, et l'exception d'un handler va aux journaux du host.
- **Reste au développeur** : offrir un point où ajouter des services avant `Build()` (une méthode qui rend le
  builder, ou `WebApplicationFactory` pour une application web) ; disposer le host avant le fake ; remplacer ses
  propres services par ceux du test.

**Rejeté :** l'option B ; brancher sans contrôle d'ordre (un oubli enverrait le jeton réel sur le réseau) ;
intercepter un `Program.cs` à instructions de premier niveau d'un host non web (réécrire `HostFactoryResolver`,
par réflexion).

### 2. Le client Gateway du host

- **Rattachement par le jeton, sans registre.** `AddFakeDiscord` enregistre une `ITokenFactory` qui rend
  **l'instance** de jeton du fake. La règle de l'ADR 0009, § 7 vaut telle quelle :
  `WaitForReadyAsync(client)`, `Disconnect(code, client)`, `RequestReconnect` et `InvalidateSession` acceptent le
  client résolu par `host.Services.GetRequiredService<GatewayClient>()`, ou un shard du client shardé.
- **`host.StartAsync()` rend la main quand le bot est prêt.** Une fois tous les services hébergés démarrés, le
  branchement attend `WaitForReadyAsync` pour le client (ou chaque shard) que le host démarre lui-même. Un intent
  privilégié non activé fait échouer `StartAsync` avec son close code. Les commandes sont alors enregistrées sur
  le fake : `discord.Recorded` montre le `PUT` du host. Sans `AutoStartStop`, rien n'est attendu.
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
  l'horodatage de l'horloge du fake. Le `HttpClient` est celui du test : `TestServer`, `WebApplicationFactory`, ou
  tout autre. Le fake ne dépend ni de `Microsoft.AspNetCore.TestHost` ni de NetCord.Hosting.AspNetCore : un
  endpoint écrit sans eux se teste de même.
- **Réponse inline.** Un statut 2xx avec un corps est l'entrée inline de l'ADR 0007 : même validateur, même
  mutation, `Callback.Entry` vaut `Inline`, un refus se lit dans `RejectedCallbacks`. Un 2xx sans corps (le 202
  documenté) est l'absence de réponse inline : le bot répond par REST.
- **Barrière de la voie** (ADR 0007, § 4) : `PostAsync` rend la photographie quand la réponse HTTP est lue et
  appliquée. Ce que le bot fait **après** avoir répondu (followup après un `defer`) s'attend par
  `Interactions.WaitForAsync`.
- **`PING` : `discord.Interactions.PingAsync(client, requestUri)`.** C'est la vérification que Discord fait de
  l'endpoint, pas le geste d'un utilisateur : pas de requête fluente. L'interaction de type 1 existe dans l'état ;
  seul `PONG` y est accepté (règle de l'ADR 0007, § 5).
- **Erreurs de signature.** `HttpInteractionOptions.Signature` vaut `Valid`, `Invalid` (bien formée, d'une autre
  clé : le contrôle de routine de Discord) ou `Missing`. Hors `Valid`, le statut se lit dans
  `InteractionResult.EndpointStatusCode` (401 attendu) et le corps n'est jamais pris pour une réponse. Avec
  `Valid`, un statut hors 2xx est une faute de montage : `InvalidOperationException` qui donne le statut, et pour
  401 la cause probable (le host ne vérifie pas avec la clé de ce fake).
- **libsodium reste requis par NetCord** pour vérifier : le projet de test d'un bot HTTP référence le paquet
  `libsodium`, comme le bot. Nos projets de `tests/` et de `samples/` aussi, eux seuls.

**Rejeté :** les options A et C ; une paire de clés aléatoire ; `PING` comme `InteractionRequest` (ni voie directe
ni Gateway ne le livrent) ; un middleware ASP.NET qui dirait au fake quand le handler a fini (il imposerait
ASP.NET au package et un maillon que la production n'a pas).

### 4. Les modules du host

Le host **est** le harnais : il a ses modules, son conteneur, ses scopes, son *result handler*. Aucune API de plus.

- Bot Gateway : `request.DispatchAsync()` ; bot HTTP : `request.PostAsync(…)` ; commande texte : un message seedé,
  puis `FlushAsync`. Les commandes enregistrées au démarrage remplissent le registre : les requêtes sont validées
  contre elles et portent leur vrai `data.id` (ADR 0007, § 1).
- Le test lit ce que voit l'utilisateur (`InteractionResult`, `discord.Recorded`, l'état). Il n'a pas
  l'`IExecutionResult` : l'exception d'un module devient le message d'échec du *result handler*, comme en production.
- `discord.Services()` reste l'outil des tests de **modules** (NetCord.Services nu, exception relancée, verdict de
  NetCord). Les deux ne se cumulent pas sur un même fake : chacun enregistre les commandes, et un `PUT` remplace
  la liste.

### 5. Packages et périmètre

- `Enx.NetCord.Testing.Hosting` dépend du cœur et de `NetCord.Hosting`, plus les abstractions
  `Microsoft.Extensions.*` qu'il emploie. **Pas** de `FrameworkReference` ASP.NET, ni NetCord.Hosting.Services, ni
  NetCord.Hosting.AspNetCore, ni le harnais Services. Aucune réflexion : compatible AOT.
- Le cœur ne gagne aucune dépendance. `tests/` et `samples/` reçoivent `Microsoft.AspNetCore.TestHost` et
  `libsodium`, qui ne sont pas des dépendances de `src/`.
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
    /// <exception cref="InvalidOperationException">The endpoint answered a validly signed request with a non-success status.</exception>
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

    var builder = SampleBotHost.CreateBuilder();                    // the bot's own registrations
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
  vérification par libsodium). Une signature coûte quelques millisecondes. Si la BCL offre un jour Ed25519, le
  signataire se remplace sans changer l'API.
- **Limites assumées.** Pas de relance de l'exception d'un handler du host ; la barrière HTTP s'arrête à la réponse ;
  deux fakes de même ID d'application signent de la même clé, comme ils ont le même jeton ; libsodium reste
  nécessaire aux tests HTTP, par NetCord.
- **Passages rendus caducs.** Cette ADR fait foi sur le rejet d'une configuration branchée publique (ADR 0008,
  § 2 : le besoin est nouveau, NetCord.Hosting construit lui-même le client ; le contrat est « une configuration
  par client »), sur « pas de requête publique pour `PING` » (ADR 0007, § 3), sur « un client du host suivra le § 9
  amendé » (amendement 09D), sur la ligne Hosting d'`architecture.md` (ASP.NET, helpers `WebApplicationFactory`) et
  sur le gotcha de signature d'`AGENTS.md`.
- **Parité.** Aucune ligne promue ici. Les lots mettent à jour `interaction:1`, `callback:1`,
  `harness:direct-http-transport`, `services:minimal-api`, `hosting:gateway`, `hosting:sharded` et
  `hosting:http-interactions` ; `hosting:webhook-events` reste ⬜.
- **Tâches.** M5-02A (signature, cœur), M5-01A (API de branchement du cœur, `PublicKey`), M5-01 (package Hosting),
  M5-02 (voie HTTP), M5-03 (samples), PAR-SEAM-05 (seams Hosting surveillés dans `sources.md`). Agents, fichiers,
  dépendances et tests : [`hosting.md`](../technical/hosting.md), « Lots ».
