# Harnais `NetCord.Services`

`discord.Services()` (package `Enx.NetCord.Testing.Services`) exécute vos modules avec le vrai
NetCord. Le [guide de démarrage](01-getting-started.md) couvre l'installation, les slash commands, les
boutons, les modals et les assertions sur une réponse ; ce guide ajoute le client connecté et les
commandes texte.

Les extraits sont repris et exécutés dans
[`samples/SampleBot.Tests/Guides/`](../../samples/SampleBot.Tests/Guides/) (à modifier en même temps
que le guide). Leurs espaces de noms :

```csharp
using Enx.NetCord.Testing;
using Enx.NetCord.Testing.Services;
using NetCord;
using NetCord.Gateway;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.Commands;
using SampleBot; // CommandModule of the sample bot
using Xunit;
```

`Ct` est `TestContext.Current.CancellationToken` (xUnit v3).

Le harnais se libère avant le fake : déclarez-le après, avec `await using`. Un builder ne sert qu'une
fois.

## Exécution directe (par défaut)

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general").Id;

var commands = new ApplicationCommandService<ApplicationCommandContext>();
commands.AddModule<CommandModule>(); // the sample bot's module
await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);

var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
```

Aucune connexion Gateway : le cache du client est vide. `Context.Guild` est tout de même renseigné.

## Client connecté et interactions par dispatch

`ConnectGateway()` démarre le client du harnais pendant `BuildAsync`. `ExecuteAsync` envoie alors
l'interaction par `INTERACTION_CREATE`, et `Context.Guild` vient du cache du client. Avec le même
montage que ci-dessus :

```csharp
await using var bot = await discord.Services().AddApplicationCommands(commands).ConnectGateway().BuildAsync(Ct);

var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
```

Le routage, les résultats et la relance des exceptions sont les mêmes qu'en exécution directe, et un
module qui se suspend est attendu. `ConnectGateway` accepte votre `GatewayClientConfiguration` ; elle
vaut pour un bot Gateway, pas pour les contextes `Http…`.

## Commandes texte

`AddCommands` ajoute un `CommandService` et connecte le client. Le test crée un message, puis lit
l'issue avec `WaitForCommandAsync`. Avec ce module :

```csharp
public sealed class TextModule : CommandModule<CommandContext>
{
    [Command("add")]
    public string Add(int left, int right) => $"{left + right}";
}
```

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");

var commands = new CommandService<CommandContext>();
commands.AddModule<TextModule>();
await using var bot = await discord.Services().AddCommands(commands, "!").BuildAsync(Ct);

var message = general.Message("!add 40 2", alice);
var result = await bot.WaitForCommandAsync(message, Ct);

result.ShouldHaveSucceeded();
discord.Messages.In(general.Id).ShouldHaveSentOnce(m => m.Content == "42");
```

- La réponse du bot se lit dans le salon, avec
  [`discord.Messages`](01-getting-started.md#lire-ce-que-le-bot-a-écrit-dans-un-salon), pas dans le résultat.
- Le message doit être créé **après** `BuildAsync`.
- Un préfixe chaîne ignore les messages des bots. Une autre surcharge prend la fonction de préfixe du
  bot, et d'autres une fabrique de contexte.
- Un harnais n'a qu'un service de commandes texte.

Exemple complet dans le sample : le module
[`TextCommandModule`](../../samples/SampleBot/TextCommandModule.cs) (`!roll`, avec un dé pris dans les
services, et `!say`, avec une précondition de permission) et ses tests,
[`TextCommandTests`](../../samples/SampleBot.Tests/TextCommandTests.cs).

Le bot ne reçoit pas les messages d'un salon qu'il ne voit pas : `WaitForCommandAsync` lève alors
`InvalidOperationException`. Un bot seedé est administrateur par défaut ; le cas ne se présente qu'après
l'avoir restreint ([ce que le bot voit](03-gateway.md#ce-que-le-bot-voit)).

### Intents

Il faut `GuildMessages` (guilde) ou `DirectMessages` (DM, avec `discord.Seed.DMChannel`), et
`MessageContent` pour lire le texte d'un message de guilde. Sans configuration, le harnais demande
`AllNonPrivileged | MessageContent`. Une configuration que vous passez à `ConnectGateway` est prise
telle quelle.

**Passez à `ConnectGateway` les intents de votre bot.** Sans configuration, le harnais ajoute
`MessageContent` de lui-même : les tests passent même si le vrai bot a oublié de le demander. Le sample
partage la valeur entre `Program.cs` et ses tests
([`BotSettings.Intents`](../../samples/SampleBot/BotSettings.cs)), et `SampleBotHarness` la passe par
`ConnectGateway(new() { Intents = BotSettings.Intents })`. Avec des intents sans `MessageContent`,
l'oubli se voit :

```csharp
await using var bot = await discord
    .Services()
    .ConnectGateway(new() { Intents = GatewayIntents.AllNonPrivileged })
    .AddCommands(commands, "!")
    .BuildAsync(Ct);
var message = general.Message("!add 40 2", alice);

var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(message, Ct));

Assert.Contains("MessageContent", error.Message, StringComparison.Ordinal);
```

Pour un utilisateur qui refuse les DM du bot, appelez `discord.Seed.SetAcceptsDirectMessages(userId, false)` :
le DM s'ouvre toujours, mais chaque message que le bot y envoie par la route de salon est refusé (403,
`50007` ; à confirmer, UR-230) ; une réponse d'interaction passe.

## Assertions sur les résultats

| Résultat | `ShouldHaveSucceeded()` | Échec |
| --- | --- | --- |
| `ServiceExecutionResult` (`ExecuteAsync`) | rend l'`InteractionResult` | `ShouldHaveFailed()`, `ShouldHaveFailed<TFailResult>()` |
| `TextCommandResult` (`WaitForCommandAsync`) | ne rend rien | `ShouldHaveFailed()`, `ShouldHaveFailed<TFailResult>()` |

```csharp
var unknown = general.Message("!nothing", alice);
(await bot.WaitForCommandAsync(unknown, Ct)).ShouldHaveFailed<NotFoundResult>();
```

Un échec rapporté par NetCord (précondition, paramètre illisible, commande inconnue) est rendu. Une
exception du module ou d'une précondition ressort d'`ExecuteAsync` ou de `WaitForCommandAsync` :
assertez-la avec votre framework de test.

## Limites

- Les gestionnaires de `NetCord.Hosting.Services` (`ResultHandler`, `PreExecutionHandler`) ne sont pas
  exécutés : aucun message d'échec n'est envoyé à l'utilisateur. Pour les tester, démarrez le host du bot
  ([guide Hosting](06-hosting.md)).
- Pas de `ShardedGatewayClient` dans le harnais.
- N'appelez pas `WaitForCommandAsync`, ni `ExecuteAsync` sur un harnais connecté, depuis un handler
  Gateway.

Voir aussi : [Gateway](03-gateway.md), [`docs/technical/services.md`](../technical/services.md).
