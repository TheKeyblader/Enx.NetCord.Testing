# Hosting : tester le bot tel qu'il tourne

Ce guide s'adresse à un bot [NetCord](https://github.com/NetCordDev/NetCord) construit sur un host
(`NetCord.Hosting`) : le test démarre **le host de production**, branché sur le faux Discord par
`AddFakeDiscord`, et y agit comme un utilisateur. Il couvre le bot Gateway (Generic Host) et le bot HTTP
(ASP.NET Core). L'installation, le seed et les assertions sont présentés dans le
[guide de démarrage](01-getting-started.md).

Les exemples viennent des projets d'exemple :

- bot Gateway : [`samples/SampleBot/`](../../samples/SampleBot/) et
  [`HostTests.cs`](../../samples/SampleBot.Tests/HostTests.cs) ;
- bot HTTP : [`samples/SampleHttpBot/`](../../samples/SampleHttpBot/) et
  [`InteractionEndpointTests.cs`](../../samples/SampleHttpBot.Tests/InteractionEndpointTests.cs).

Les extraits propres à ce guide sont exécutés dans
[`HostingGuideTests.cs`](../../samples/SampleBot.Tests/Guides/HostingGuideTests.cs) (à modifier en même
temps que le guide).

## Paquets et références

Le projet de test lui-même (propriétés, xUnit v3, `Microsoft.NET.Test.Sdk`) est décrit dans le
[guide de démarrage](01-getting-started.md#installation) ; voici les références propres à ce guide.

**Aucun paquet NuGet n'est publié pour l'instant** : on référence les projets du dépôt. Pour un bot
Gateway, le projet de test référence le bot, le cœur et `Enx.NetCord.Testing.Hosting` :

```xml
<ItemGroup>
  <ProjectReference Include="../SampleBot/SampleBot.csproj" />
  <ProjectReference Include="../../src/Enx.NetCord.Testing/Enx.NetCord.Testing.csproj" />
  <ProjectReference Include="../../src/Enx.NetCord.Testing.Hosting/Enx.NetCord.Testing.Hosting.csproj" />
</ItemGroup>
```

Pour un bot HTTP, ajoutez `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory`) :

```xml
<ItemGroup>
  <ProjectReference Include="../SampleHttpBot/SampleHttpBot.csproj" />
  <ProjectReference Include="../../src/Enx.NetCord.Testing/Enx.NetCord.Testing.csproj" />
  <ProjectReference Include="../../src/Enx.NetCord.Testing.Hosting/Enx.NetCord.Testing.Hosting.csproj" />
  <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" />
</ItemGroup>
```

(Le dépôt centralise les versions ; sans cela, ajoutez `Version` à chaque `PackageReference`.)

**libsodium.** Un bot HTTP vérifie la signature de chaque requête avec la bibliothèque native libsodium,
que NetCord ne fournit pas. Le projet de test en a besoin lui aussi. Dans le sample, c'est le bot qui la
référence, et le projet de test la reçoit par sa référence au bot :

```xml
<PackageReference Include="libsodium" />
```

Si votre bot l'installe autrement (paquet du système, image Docker), ajoutez la référence au projet de
test. Un bot Gateway n'en a pas besoin.

## Bot Gateway

### Partager les enregistrements

Le test doit enregistrer les mêmes services et modules que `Program.cs`. Le sample les sort dans une classe,
[`SampleBotHost`](../../samples/SampleBot/SampleBotHost.cs), en deux étapes pour que le test puisse
s'intercaler :

- `CreateBuilder(args)` : les services (`AddDiscordGateway`, `AddApplicationCommands`, `AddCommands`,
  `AddComponentInteractions`…) ;
- `Build(builder)` : le host et ses modules.

```csharp
public static HostApplicationBuilder CreateBuilder(string[] args)
{
    var builder = Host.CreateApplicationBuilder(args);

    builder
        .Services.AddSingleton<IDice, RandomDice>()
        .AddDiscordGateway(options => options.Intents = BotSettings.Intents)
        .AddApplicationCommands()
        .AddCommands(options => options.Prefix = BotSettings.Prefix)
        .AddComponentInteractions<ButtonInteraction, ButtonInteractionContext>()
        .AddComponentInteractions<ModalInteraction, ModalInteractionContext>();

    return builder;
}

/// <summary>Second step: the host and its modules, ready to be started.</summary>
/// <param name="builder">The builder <see cref="CreateBuilder"/> returned.</param>
public static IHost Build(HostApplicationBuilder builder)
{
    var host = builder.Build();

    host.AddApplicationCommandModule<CommandModule>();
    host.AddCommandModule<TextCommandModule>();
    // With one component service for buttons and one for modals, NetCord needs to be told which one gets a module.
    host.AddComponentInteractionModule<ButtonInteractionContext, ButtonModule>();
    host.AddComponentInteractionModule<ModalInteractionContext, ModalModule>();

    return host;
}
```

`Program.cs` se réduit alors à :

```csharp
var builder = SampleBotHost.CreateBuilder(args);
var host = SampleBotHost.Build(builder);

await host.RunAsync();
```

### Le premier test

```csharp
using Enx.NetCord.Testing;
using Microsoft.Extensions.DependencyInjection;
using SampleBot;
using Xunit;
```

```csharp
[Fact(Timeout = 30_000)]
public async Task Ping_ThroughTheRealHost_RepliesPong()
{
    // Canceled by the delay above: what ends a wait for a bot that never answers.
    var ct = TestContext.Current.CancellationToken;

    // A fake Discord with what the scenario needs.
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));

    // The bot of Program.cs, with one more line to wire it to the fake. Call AddFakeDiscord last.
    var builder = SampleBotHost.CreateBuilder(args: []);
    builder.Services.AddFakeDiscord(discord);
    using var host = SampleBotHost.Build(builder);

    // Returns once the bot is connected and its commands are registered on the fake.
    await host.StartAsync(ct);

    // Alice types /ping in #general: the bot receives the interaction over the gateway.
    var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(ct);

    result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
}
```

- **`AddFakeDiscord` s'appelle après les `AddDiscord…`** du bot (sinon `InvalidOperationException`). Il
  branche les clients de `NetCord.Hosting` : transport, jeton et clé publique. Le test n'a besoin d'aucun
  jeton, et vos réglages (intents, présence, shards…) sont gardés. Avec un `IHostBuilder`, utilisez
  `UseFakeDiscord`.
- **Remplacez les dépendances externes avant lui**, par exemple `builder.Services.AddSingleton(dice)` : le
  dernier enregistrement l'emporte.
- **`StartAsync`** rend la main quand chaque client (ou shard) a sa session et que les commandes sont
  enregistrées. Un refus de Discord, comme un intent privilégié que l'application n'a pas activé
  (`FakeDiscordOptions.PrivilegedIntents`), fait échouer le démarrage avec le code de fermeture. Avec
  `AutoStartStop` à `false`, rien n'est attendu : démarrez le client, puis attendez
  `discord.Gateway.WaitForReadyAsync(client, ct)`.
- **Libérez le host avant le fake** : déclaré après lui avec `using`, c'est le cas. Un host n'est branché
  qu'à un fake.

### Exécuter et attendre

`DispatchAsync` livre l'interaction par la Gateway, attend que celle-ci soit au repos et rend
l'`InteractionResult`. Un module qui n'attend que le fake est alors terminé. S'il se suspend vraiment
(`Task.Delay`, E/S), attendez la suite avec `WaitForAsync`, avec une condition sur ce que vous allez
affirmer :

```csharp
var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(ct);

result = await discord.Interactions.WaitForAsync(result.InteractionId, r => r.Response?.Content == "Pong!", ct);
```

Un message ordinaire (commande texte) n'est pas une interaction : créez-le, puis attendez
`FlushAsync` avant de lire le salon avec
[`discord.Messages`](01-getting-started.md#lire-ce-que-le-bot-a-écrit-dans-un-salon).

```csharp
// A text command is a message: send it, then wait until the bot has received it and done its requests.
bot.General.Message("!roll", bot.Alice);
await bot.Discord.Gateway.FlushAsync(ct);

bot.Discord.Messages.In(bot.General.Id).ShouldHaveSentOnce(m => m.Content == "You rolled 4 (d6).");
```

(`bot` est le [`RunningSampleBot`](../../samples/SampleBot.Tests/RunningSampleBot.cs) du sample, qui
range le montage ci-dessus dans une classe ; ici avec un dé fixé à 4.)

**L'exception d'un module n'arrive pas au test** : comme en production, `NetCord.Hosting` la journalise et
répond à l'utilisateur avec son message. Affirmez ce que le bot a envoyé.

## Bot HTTP

Le sample est une application ASP.NET Core minimale : `AddDiscordRest().AddHttpApplicationCommands()`,
puis `UseHttpInteractions("/interactions")`. `WebApplicationFactory<Program>` la lance en mémoire, sans
ouvrir de port ; `Program.cs` déclare `public partial class Program;` pour cela
([`Program.cs`](../../samples/SampleHttpBot/Program.cs)) :

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDiscordRest().AddHttpApplicationCommands();

var app = builder.Build();

app.AddApplicationCommandModule<CommandModule>();

// Verifies the signature of each request with the public key, then runs the command.
app.UseHttpInteractions("/interactions");

await app.RunAsync();

// The entry point that WebApplicationFactory<Program> starts in the tests.
public partial class Program;
```

Les tests :

```csharp
using System.Net;
using Enx.NetCord.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCord;
using NetCord.Rest;
using Xunit;
```

```csharp
private static WebApplicationFactory<Program> CreateBot(FakeDiscord discord) =>
    new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        web.ConfigureTestServices(services =>
        {
            // CreateClient starts the application, without a token to cancel: bound the start, so that a bot that
            // never gets ready fails the test instead of hanging it.
            services.Configure<HostOptions>(options => options.StartupTimeout = TimeSpan.FromSeconds(30));
            services.AddFakeDiscord(discord); // last
        })
    );
```

### Poster une interaction

`PostAsync` envoie à l'endpoint la requête signée que Discord enverrait. `AddFakeDiscord` a donné au bot
la clé publique du fake.

```csharp
[Fact(Timeout = 30_000)]
public async Task Ping_SignedRequest_RepliesInTheHttpResponse()
{
    var ct = TestContext.Current.CancellationToken;

    // A fake Discord with what the scenario needs.
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));

    // The application of Program.cs, started by CreateClient.
    await using var app = CreateBot(discord);
    using var http = app.CreateClient();

    // Alice types /ping in #general: Discord POSTs the interaction to the endpoint.
    var result = await discord
        .Interactions.SlashCommand("ping", alice, general.Id)
        .PostAsync(http, "/interactions", cancellationToken: ct);

    Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
    result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
}
```

`PostAsync` revient quand l'endpoint a **répondu**, pas quand le module a fini. Après un `defer`, attendez
ce que vous allez affirmer :

```csharp
var deferred = await discord
    .Interactions.SlashCommand("members", alice, general.Id)
    .PostAsync(http, "/interactions", cancellationToken: ct);

// PostAsync returns when the endpoint has responded, not when the command has finished: the answer may not be
// there yet. Wait for what the test is about to assert, with the token of the test.
Assert.True(deferred.Callback!.IsDeferred);
var answered = await discord.Interactions.WaitForAsync(deferred.InteractionId, r => r.Response?.Content is { Length: > 0 }, ct);

// Alice, bob, the owner of the guild and the bot.
answered.ShouldHaveRespondedWithMessage(m => m.Content == "This server has 4 members.");
```

(Ici la guilde a aussi un membre `bob` : `guild.Member("bob")`.)

### `PING` et signatures refusées

Discord vérifie une URL d'interactions par un `PING`, et envoie de temps en temps des requêtes mal
signées, que le bot doit refuser. `PingAsync` et `HttpInteractionSignature` rejouent les deux :

```csharp
// What Discord sends to check an Interactions Endpoint URL, when you save it and from time to time afterwards.
var ping = await discord.Interactions.PingAsync(http, "/interactions", cancellationToken: ct);

Assert.Equal(InteractionCallbackType.Pong, ping.Callback!.Type);
```

```csharp
var forged = await discord
    .Interactions.SlashCommand("ping", alice, general.Id)
    .PostAsync(http, "/interactions", new() { Signature = HttpInteractionSignature.Invalid }, ct);

Assert.Equal(HttpStatusCode.Unauthorized, forged.EndpointStatusCode);
forged.ShouldNotHaveResponded();
```

`HttpInteractionSignature.Missing` retire les deux en-têtes de signature, et vaut aussi pour `PingAsync`.
À l'inverse, un endpoint qui répond autre chose qu'un succès à une requête **bien** signée fait lever
`InvalidOperationException`.

La forme exacte des requêtes de Discord (en-têtes, champs du `PING`) n'est pas entièrement documentée :
le fake suit des hypothèses à confirmer (UR-220).

## Pièges

### `AddComponentInteractionModule<T>()` avec deux services de composants

Dès que deux services de composants sont enregistrés (boutons et modals, par exemple),
`AddComponentInteractionModule<T>()` ne sait plus lequel choisir et lève `InvalidOperationException`
(`Multiple services of type … were registered`). Précisez aussi le type de contexte :

```csharp
host.AddComponentInteractionModule<ButtonInteractionContext, ButtonModule>();
host.AddComponentInteractionModule<ModalInteractionContext, ModalModule>();
```

### Les variables d'environnement `Discord__*` de la machine

Le host de test lit la même configuration que la production. Le fake remplace le jeton et la clé publique,
et ce que le code pose explicitement l'emporte, mais un réglage que le code ne pose pas vient de
l'environnement. Le plus gênant est `Discord__AutoStartStop=false` : le bot ne démarre pas, et
`StartAsync` n'attend rien. La ligne de commande l'emportant sur l'environnement avec
`Host.CreateApplicationBuilder(args)`, un test peut fixer la valeur :

```csharp
var builder = SampleBotHost.CreateBuilder(args: ["--Discord:AutoStartStop=true"]);
```

### Le premier followup après un `defer`

Comme sur Discord, le premier followup qui suit une réponse différée **complète la réponse d'origine** au
lieu de créer un message. Il se lit dans `result.Response` (et `ShouldHaveRespondedWithMessage`), pas dans
`result.Followups` (ni `ShouldHaveFollowedUp`). C'est le cas de la commande `/members` ci-dessus, qui
appelle `FollowupAsync`.

### `[Fact(Timeout = …)]` et le jeton du test

Le fake n'a aucun délai d'expiration, et un bot bloqué n'annule pas
`TestContext.Current.CancellationToken`. Un délai `[Fact(Timeout = …)]` l'annule : mettez-en un sur tout
test qui attend le bot, et passez le jeton partout.

xUnit exige alors que la méthode de test **cite** `TestContext.Current.CancellationToken` (règle
xUnit1069, une erreur si les avertissements sont traités comme des erreurs). Le lire par une propriété
comme `Ct` ne compte pas : écrivez `var ct = TestContext.Current.CancellationToken;` dans le test.

### Les clients que le fake ne voit pas

`AddFakeDiscord` branche les clients de `NetCord.Hosting`, et le host refuse de démarrer avec un
`GatewayClient`, `ShardedGatewayClient` ou `RestClient` que vous enregistrez vous-même sans le brancher
(remède : construisez-le avec `discord.CreateGatewayClient`, `CreateShardedGatewayClient` ou
`CreateRestClient`). Il **ne voit pas** un `WebhookClient` (ni un client enregistré avec une clé ou construit hors du
conteneur), qui peut alors joindre le vrai Discord. Donnez-lui le client REST du host :
`new WebhookClient(id, token, new WebhookClientConfiguration { Client = rest })`.

## Host ou `discord.Services()` ?

Les deux coexistent dans un même projet de test (mais pas sur le même fake).

| | Host (ce guide) | [`discord.Services()`](05-services.md) |
| --- | --- | --- |
| Ce qui est testé | le bot tel qu'il tourne : enregistrements, configuration, démarrage, gestionnaires de `NetCord.Hosting` | des modules `NetCord.Services` seuls |
| Résultat d'une commande | non : on observe ce que le bot a envoyé | `ServiceExecutionResult` : succès, précondition refusée… |
| Exception d'un module | journalisée par `NetCord.Hosting`, qui répond à l'utilisateur | relancée dans le test |

Utilisez le host pour vérifier que le bot est bien assemblé et réagit comme en production, par exemple au
message d'échec envoyé par `NetCord.Hosting`. Utilisez le harnais pour tester finement une commande.

## Voir aussi

- [`docs/technical/hosting.md`](../technical/hosting.md) : branchement, garde du démarrage, voie HTTP ;
- [guide Gateway](03-gateway.md) : déconnexions, frames, `FlushAsync` ;
- [ADR 0010](../adr/0010-hosting-integration.md).

Les webhook events HTTP (`APPLICATION_AUTHORIZED`, `ENTITLEMENT_CREATE`…) ne sont pas pris en charge.
