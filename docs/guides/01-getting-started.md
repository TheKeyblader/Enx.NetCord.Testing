# Démarrage : tester un bot NetCord

Ce guide montre comment tester un bot [NetCord](https://github.com/NetCordDev/NetCord) avec
Enx.NetCord.Testing, **sans contacter Discord** : un faux Discord vit en mémoire dans le processus de
test, et le vrai code de NetCord (`NetCord.Services`) s'exécute contre lui. Tous les extraits viennent
du projet d'exemple, qui est compilé et exécuté par la CI :

- le bot : [`samples/SampleBot/`](../../samples/SampleBot/) ;
- ses tests : [`samples/SampleBot.Tests/`](../../samples/SampleBot.Tests/).

Les extraits de test sont repris et exécutés dans ces tests, notamment
[`Guides/`](../../samples/SampleBot.Tests/Guides/) (à modifier en même temps que le guide).

> **Ce guide est le premier d'une série.** Sont aussi rédigés : [Gateway](03-gateway.md),
> [harnais Services](05-services.md), [Hosting](06-hosting.md) et [recettes](07-recipes.md). Les autres
> sujets (REST, interactions, parité et limites) viendront plus tard ; leurs liens pointent vers la
> documentation existante.

## Installation

**Aucun paquet NuGet n'est publié pour l'instant.** On référence les projets du dépôt. Les tests du
sample le font ainsi
([`samples/SampleBot.Tests/SampleBot.Tests.csproj`](../../samples/SampleBot.Tests/SampleBot.Tests.csproj)) :

```xml
<ItemGroup>
  <ProjectReference Include="../SampleBot/SampleBot.csproj" />
  <ProjectReference Include="../../src/Enx.NetCord.Testing/Enx.NetCord.Testing.csproj" />
  <ProjectReference Include="../../src/Enx.NetCord.Testing.Hosting/Enx.NetCord.Testing.Hosting.csproj" />
  <ProjectReference Include="../../src/Enx.NetCord.Testing.Services/Enx.NetCord.Testing.Services.csproj" />
</ItemGroup>
```

| Projet | Rôle |
| --- | --- |
| `Enx.NetCord.Testing` | le faux Discord (`FakeDiscord`), le seed, les requêtes d'interaction, le journal, les assertions |
| `Enx.NetCord.Testing.Services` | le harnais pour `NetCord.Services` (commandes d'application et texte, composants, modals) |
| `Enx.NetCord.Testing.Hosting` | `AddFakeDiscord` : brancher le host du bot, Gateway ou HTTP ([guide Hosting](06-hosting.md)) |

La bibliothèque ne dépend d'aucun framework de test : les assertions lèvent une
`FakeDiscordAssertionException` (xUnit v3 la reconnaît comme un échec d'assertion). Le sample utilise
xUnit v3, .NET 10. Si vous partez de zéro, le projet de test a besoin, en plus des références ci-dessus,
de ceci (d'après [`tests/TestProject.props`](../../tests/TestProject.props)) :

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <Nullable>enable</Nullable>
  <ImplicitUsings>enable</ImplicitUsings>
  <OutputType>Exe</OutputType>
  <IsTestProject>true</IsTestProject>
  <!-- Keep the VSTest runner. -->
  <IsTestingPlatformApplication>false</IsTestingPlatformApplication>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.12.0" />
  <PackageReference Include="xunit.v3" Version="4.0.3" />
  <PackageReference Include="xunit.runner.visualstudio" Version="4.0.1" PrivateAssets="all" />
</ItemGroup>
```

## Le bot testé

Le sample a quatre modules NetCord.Services ordinaires, sans aucune dépendance au framework de test.
Extrait de [`CommandModule.cs`](../../samples/SampleBot/CommandModule.cs) :

```csharp
public sealed class CommandModule : ApplicationCommandModule<ApplicationCommandContext>
{
    [SlashCommand("ping", "Checks that the bot is alive")]
    public string Ping() => "Pong!";

    [SlashCommand("greet", "Greets a user")]
    public string Greet([SlashCommandParameter(Description = "Who to greet")] User user) => $"Hello {user}! — {Context.User.Username}";
}
```

`/reset` répond par un bouton (`ButtonModule`), `/feedback` ouvre un modal (`ModalModule`). Le
quatrième, [`TextCommandModule`](../../samples/SampleBot/TextCommandModule.cs), porte les commandes
texte `!roll` et `!say` (voir [commandes texte](05-services.md#commandes-texte)).

## Créer le faux Discord et seeder l'état

Les extraits de test de ce guide utilisent ces espaces de noms (`SampleBot.Tests` est celui de
`SampleBotHarness`) :

```csharp
using Enx.NetCord.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;
using SampleBot;
using SampleBot.Tests;
using Xunit;
```

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice"); // ulong: the ID of the user
var general = guild.TextChannel("general").Id; // ulong: the ID of the channel
```

- `FakeDiscord.Create(FakeDiscordOptions? options = null)` crée un fake isolé ; `await using` le ferme.
- `discord.Seed.Guild(name)` crée une guilde dont le bot est membre ; `guild.Member(username)` ajoute
  un membre et rend son ID ; `guild.TextChannel(name)` crée un salon.
- La guilde a deux rôles : `@everyone` et un rôle géré propre au bot (`guild.BotRoleId`), qui le fait
  **administrateur** par défaut. Pour tester un refus, voir
  [provoquer un `50013`](07-recipes.md#provoquer-un-50013-missing-permissions).
- Les IDs sont des Snowflakes (`ulong`) déterministes.

## Le harnais `NetCord.Services`

`discord.Services()` (package `Enx.NetCord.Testing.Services`) enregistre les commandes **avec le vrai
NetCord**, puis exécute les interactions contre vos modules. Le sample range ce montage dans une classe
unique,
[`SampleBotHarness`](../../samples/SampleBot.Tests/SampleBotHarness.cs) :

```csharp
var commands = new ApplicationCommandService<ApplicationCommandContext>();
commands.AddModule<CommandModule>();
var buttons = new ComponentInteractionService<ButtonInteractionContext>();
buttons.AddModule<ButtonModule>();
var modals = new ComponentInteractionService<ModalInteractionContext>();
modals.AddModule<ModalModule>();

await using var bot = await discord
    .Services()
    .AddApplicationCommands(commands)
    .AddComponentInteractions(buttons)
    .AddComponentInteractions(modals)
    .BuildAsync(TestContext.Current.CancellationToken);
```

`BuildAsync` envoie le `PUT /applications/{application_id}/commands` au fake, comme un vrai bot au
démarrage. `bot` est un `FakeDiscordServices` : il se libère (`DisposeAsync`) avant le fake. Le sample
n'écrit pas `await using` ici : `SampleBotHarness.DisposeAsync` libère `Bot`, puis `Discord`, puis le
fournisseur de services qu'il a construit pour les commandes texte, s'il y en a un. `CreateAsync` fait le
montage ci-dessus ; `CreateWithTextCommandsAsync` y ajoute les commandes texte. Chaque test d'interaction
commence par :

```csharp
await using var harness = await SampleBotHarness.CreateAsync();
var (discord, bot) = (harness.Discord, harness.Bot);
```

Un état neuf par test, aucune fuite entre tests. La suite du guide utilise ces deux variables.

## Exécuter une slash command

On **décrit le geste de l'utilisateur** avec `discord.Interactions`, puis `bot.ExecuteAsync` l'exécute et
rend un `ServiceExecutionResult`
([`CommandTests.cs`](../../samples/SampleBot.Tests/CommandTests.cs)) :

```csharp
var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", harness.Alice, harness.General), Ct);

result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
```

Avec une option (`WithUser`, `WithString`, … sur la requête) :

```csharp
var request = discord.Interactions.SlashCommand("greet", harness.Alice, harness.General).WithUser("user", harness.Bob);
var result = await bot.ExecuteAsync(request, Ct);

result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == $"Hello <@{harness.Bob}>! — alice");
```

`Ct` est `TestContext.Current.CancellationToken` (xUnit v3).

## Assertions

Deux niveaux s'enchaînent, tous dans l'espace de noms `Enx.NetCord.Testing` :

1. **Sur `ServiceExecutionResult`** : `ShouldHaveSucceeded()` vérifie le verdict de NetCord (`is not
   IFailResult`) et rend l'`InteractionResult` ; `ShouldHaveFailed()` et `ShouldHaveFailed<TFailResult>()`
   vérifient un échec (précondition refusée, paramètres illisibles, `NotFoundResult` pour un `custom_id`
   inconnu ou pour une commande *ad hoc* que le service ne connaît pas). Une exception levée par un module
   n'est pas un échec : elle ressort telle quelle d'`ExecuteAsync`, tout comme l'`InvalidOperationException`
   d'une commande enregistrée mais mal formée (voir « Cas d'erreur » plus bas).
2. **Sur `InteractionResult`** (la photographie de ce que le bot a envoyé) :
   `ShouldHaveRespondedWithMessage(predicate)`, `ShouldHaveResponded(type)`, `ShouldHaveShownModal(customId)`,
   `ShouldHaveFollowedUp` / `ShouldHaveFollowedUpOnce` / `ShouldNotHaveFollowedUp`,
   `ShouldHaveSuggestedChoices()`, `ShouldHaveRejectedCallback` / `ShouldNotHaveRejectedCallback`,
   `ShouldNotHaveResponded()`. Les méthodes `ShouldHave…` **rendent** la valeur observée (le
   `RestMessage`, le modal…) pour enchaîner d'autres vérifications ; les `ShouldNot…` rendent `void`.

Elles lisent la photographie sans attendre : pour un travail que le bot n'attend pas, voir
`discord.Interactions.WaitForAsync` ([`interactions.md`](../technical/interactions.md)).

Le journal des requêtes REST se vérifie par motif de route
([`assertions.md`](../technical/assertions.md)) :

```csharp
// The bot answered by the callback route, and sent no followup.
discord.Recorded.ShouldHaveRequestedOnce("POST /interactions/{interaction_id}/{interaction_token}/callback");
discord.Recorded.ShouldNotHaveRequested("POST /webhooks/{webhook_id}/{webhook_token}");
```

Pour un client connecté, les frames Gateway ont leurs propres assertions
([guide Gateway](03-gateway.md#lire-et-affirmer-les-frames-gateway)). Pour ce que le bot a écrit dans un
salon, voir [la section suivante](#lire-ce-que-le-bot-a-écrit-dans-un-salon).

Un test peut aussi vérifier que le bot s'est enregistré (corps de la requête lu en `JsonElement`) :

```csharp
discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands", request =>
    request.RequestBody?.EnumerateArray().Any(c => c.GetProperty("name").GetString() == "greet") == true
);
```

## Lire ce que le bot a écrit dans un salon

`discord.Messages.In(channelId)` rend une **photographie** du salon, comme le verrait un utilisateur :
`All` (les messages de tous, du plus ancien au plus récent) et `Sent` (ceux que le bot a écrits). Ici, un
bot qui répond à `!hello` :

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
);
client.MessageCreate += async message =>
{
    if (message.Content == "!hello")
    {
        await message.ReplyAsync("Hello!", cancellationToken: Ct);
    }
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var command = general.Message("!hello", alice);
await discord.Gateway.FlushAsync(Ct);

var messages = discord.Messages.In(general.Id);
Assert.Equal(["!hello", "Hello!"], messages.All.Select(message => message.Content));
var reply = messages.ShouldHaveSentOnce(message => message.Content == "Hello!");
Assert.Equal(command, reply.MessageReference!.MessageId);
messages.ShouldNotHaveSent(message => message.MentionEveryone);

await client.Rest.DeleteMessageAsync(general.Id, reply.Id, cancellationToken: Ct);

discord.Messages.In(general.Id).ShouldNotHaveSent(); // a deleted message is gone
messages.ShouldHaveSent(); // an earlier snapshot never changes
discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages"); // the request stays
```

- `ShouldHaveSent` (au moins un), `ShouldHaveSentOnce` (exactement un) et `ShouldNotHaveSent` (aucun)
  lisent `Sent`, avec un filtre facultatif. Les deux premières rendent ce qu'elles ont trouvé. Le message
  d'échec liste les messages du salon et les requêtes refusées.
- `Sent` ne porte ni les messages des tiers, ni les messages système, ni une réponse différée encore en
  attente. Ils sont dans `All`.
- `Sent` contient aussi les réponses publiques d'interaction, les messages des webhooks de l'application et
  un message du bot posé par le seed (qui peut fausser un `ShouldHaveSentOnce()` sans filtre).

Si le handler se suspend vraiment (base de données, appel HTTP), `FlushAsync` ne l'attend pas. Attendez
alors le message avec `WaitForAsync`, et passez-lui le jeton du test : il n'a aucun minuteur. Avec le même
montage, où `gate` tient lieu de dépendance lente :

```csharp
var gate = new TaskCompletionSource();
client.MessageCreate += async message =>
{
    if (message.Content == "!slow")
    {
        await gate.Task; // stands for a database or an HTTP call
        await message.ReplyAsync("Done", cancellationToken: Ct);
    }
};

general.Message("!slow", alice);
await discord.Gateway.FlushAsync(Ct);
discord.Messages.In(general.Id).ShouldNotHaveSent(); // the handler is still waiting

var waiting = discord.Messages.WaitForAsync(general.Id, channel => channel.Sent.Count == 1, Ct);
gate.SetResult();

(await waiting).ShouldHaveSentOnce(message => message.Content == "Done");
```

Que lire ?

| Vous voulez affirmer | Utilisez |
| --- | --- |
| ce que contient le salon, et le handler n'attend que le fake | `FlushAsync`, puis `discord.Messages.In` : l'échec est immédiat |
| la même chose, avec un handler qui se suspend | `discord.Messages.WaitForAsync` |
| la requête elle-même (corps, route), ou une tentative refusée | `discord.Recorded` |
| « le bot n'a envoyé aucun message par la route de salon (une commande texte, par exemple) » | `discord.Recorded.ShouldNotHaveRequested("POST /channels/{channel_id}/messages")` |
| une réponse éphémère (elle n'est dans aucun salon) | l'`InteractionResult` |

Les réponses d'interaction, les followups et les webhooks ont leurs propres routes : cette assertion ne les
voit pas.

Une réponse envoyée ailleurs (DM, fil) se lit dans ce salon-là. Ni les permissions ni les intents du bot
ne limitent cette lecture. Détail : [`assertions.md`](../technical/assertions.md) (« Messages d'un salon »).

## Un bouton

`/reset` répond par un message avec un bouton ; le clic modifie ce message
([`ResetButtonTests.cs`](../../samples/SampleBot.Tests/ResetButtonTests.cs)) :

```csharp
var asked = await bot.ExecuteAsync(discord.Interactions.SlashCommand("reset", harness.Alice, harness.General), Ct);
var question = asked.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage();

var clicked = await bot.ExecuteAsync(discord.Interactions.Button(CommandModule.ConfirmButtonId, harness.Bob, question.Id), Ct);

var interaction = clicked.ShouldHaveSucceeded();
interaction.ShouldHaveResponded(InteractionCallbackType.ModifyMessage);
var edited = interaction.ShouldHaveRespondedWithMessage(m => m.Content == "Counters reset by bob.");
```

`Button(customId, user, message)` vise **le message qui porte le bouton** : le fake vérifie que le
composant existe et est actif sur ce message avant tout module. Le fake connaît les composants de
**tout** message : réponse ou followup d'interaction, message envoyé par une route REST de salon, message
seedé. Pour un bouton sur un message seedé, l'auteur doit être le bot et les composants se donnent par
`SeededMessageOptions` :

```csharp
// SampleBotHarness.SendMessage takes no components: seed the message through the channel handle.
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var messageId = general.Message(
    "Reset every counter?",
    discord.ApplicationId,
    options: new SeededMessageOptions
    {
        Components =
        [
            new ActionRowProperties([new ButtonProperties(CommandModule.ConfirmButtonId, "Confirm", ButtonStyle.Danger)]),
        ],
    }
);
var clicked = await bot.ExecuteAsync(discord.Interactions.Button(CommandModule.ConfirmButtonId, alice, messageId), Ct);

clicked.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Counters reset by alice.");
```

(Ici `discord` est un fake neuf, et `bot` un harnais construit sur lui avec au moins `ButtonModule`.)

## Un modal

`/feedback` ouvre un modal ; sa soumission est routée vers `ModalModule`
([`FeedbackModalTests.cs`](../../samples/SampleBot.Tests/FeedbackModalTests.cs)) :

```csharp
var opened = await bot.ExecuteAsync(discord.Interactions.SlashCommand("feedback", harness.Alice, harness.General), Ct);
opened.ShouldHaveSucceeded().ShouldHaveShownModal(CommandModule.FeedbackModalId);

var submission = discord
    .Interactions.ModalSubmit(opened.ShouldHaveSucceeded())
    .WithText(CommandModule.FeedbackInputId, "great bot");
var result = await bot.ExecuteAsync(submission, Ct);

result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
```

`ModalSubmit(InteractionResult opened)` soumet le modal que l'exécution précédente a ouvert, avec le
même utilisateur. `ModalSubmit(customId, user, channel)` teste un handler sans passer par le clic.

## Sans `NetCord.Services` : un handler `InteractionCreate`

Si le bot traite lui-même `GatewayClient.InteractionCreate`, connectez un client au fake et envoyez
l'interaction avec `DispatchAsync` :

```csharp
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
client.InteractionCreate += async interaction =>
    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var result = await discord.Interactions.SlashCommand("ping", alice, general).DispatchAsync(Ct);

result.ShouldHaveRespondedWithMessage(m => m.Content == "pong");
```

(`discord`, `alice` et `general` sont ceux de « Créer le faux Discord ».) Une exception du handler
est relancée par `DispatchAsync` ; les cas particuliers sont dans le
[guide Gateway](03-gateway.md#exception-dun-handler).

## Cas d'erreur : une commande mal formée

Le fake contrôle chaque requête contre les commandes que le bot a **réellement enregistrées**. Une
invocation que Discord n'enverrait jamais (faute de frappe, option manquante ou du mauvais type) lève
une `InvalidOperationException` au lieu d'atteindre le bot
([`MistakenCommandTests.cs`](../../samples/SampleBot.Tests/MistakenCommandTests.cs)) :

```csharp
// "pign" is a typo for "ping": the exception lists the registered commands.
var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
    bot.ExecuteAsync(discord.Interactions.SlashCommand("pign", harness.Alice, harness.General), Ct)
);
Assert.Contains("slash command '/ping'", exception.Message, StringComparison.Ordinal);

// A required option missing, or filled with the wrong type, is refused too.
var wrongType = discord.Interactions.SlashCommand("greet", harness.Alice, harness.General).WithString("user", "bob");
var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.ExecuteAsync(wrongType, Ct));
Assert.Contains("option 'user'", refused.Message, StringComparison.Ordinal);
Assert.Contains("fill it with WithUser", refused.Message, StringComparison.Ordinal);
```

Le contrôle n'a lieu que si au moins une commande est enregistrée à l'endroit où elle est invoquée ; sinon
la commande est *ad hoc* : sont vérifiés sa structure et les
[permissions qu'exige toute commande](#permissions-quexige-toute-commande). Le détail est dans
[`interactions.md`](../technical/interactions.md) (« Validation contre le registre »).

## Cas d'erreur : une commande cachée à l'invocateur

Une commande enregistrée que Discord **ne montrerait pas** à cet utilisateur, à cet endroit, lève aussi une
`InvalidOperationException`. Le message donne la cause et le remède :

| Cause | Remède |
| --- | --- |
| `default_member_permissions` (`DefaultGuildPermissions` chez NetCord) que l'invocateur n'a pas dans le salon | lui donner un rôle avec la permission (avec `"0"`, seul un rôle administrateur suffit), ou l'autoriser avec `guild.SetCommandPermissions` (sans effet si l'application n'est pas installée dans la guilde), ou lever le réglage de salon ou le timeout que nomme le message |
| permissions de la commande ou de l'application qui le refusent, lui, un de ses rôles ou le salon | les changer avec `guild.SetCommandPermissions` |
| commande `nsfw` dans un salon de guilde qui ne l'est pas | un salon `nsfw` (`SeededChannelOptions.Nsfw`), ou enregistrer la commande sans `nsfw` |

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general").Id;
using var rest = discord.CreateRestClient();
var command = new SlashCommandProperties("ban", "Bans a user") { DefaultGuildPermissions = Permissions.BanUsers };
await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, command, cancellationToken: Ct);

var hidden = await Assert.ThrowsAsync<InvalidOperationException>(() =>
    discord.Interactions.SlashCommand("ban", alice, general).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
);
Assert.Contains("default_member_permissions", hidden.Message, StringComparison.Ordinal);

var moderator = guild.Role("moderator", options: new() { Permissions = Permissions.BanUsers });
guild.SetMemberRoles(alice, [moderator]);
await discord.Interactions.SlashCommand("ban", alice, general).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
```

Un administrateur et le propriétaire de la guilde voient toutes les commandes, sauf la restriction `nsfw`
(à confirmer pour un administrateur, UR-197).
Hors d'une guilde, rien n'est caché. Règles complètes : [`interactions.md`](../technical/interactions.md)
(« Visibilité pour l'invocateur »).

### Permissions qu'exige toute commande

Quelle que soit sa définition, une commande (enregistrée ou *ad hoc*) est refusée de la même façon si
l'invocateur n'a pas, **dans le salon** :

| Où | Exigé |
| --- | --- |
| guilde où l'application est installée | `USE_APPLICATION_COMMANDS` et `SEND_MESSAGES` |
| guilde où elle ne l'est pas (`WithUserInstall()`), commande `USER` | `SEND_MESSAGES` |
| guilde où elle ne l'est pas, autre commande | rien ; la réponse peut être [éphémère](#réponses-éphémères-forcées) |

Un timeout ou un [réglage de salon](07-recipes.md#permissions-par-salon) peut retirer ces permissions. Le
message donne la cause, nomme le réglage en cause et donne l'appel qui corrige (`guild.SetMemberTimeout`,
`SetPermissionOverwrite` ou `RemovePermissionOverwrite` sur le salon, ou un rôle à donner). Le
propriétaire et les administrateurs ne sont pas concernés. Ces règles sont en partie supposées (UR-211).

## Réponses éphémères forcées

Avec `request.WithUserInstall()`, dans une guilde où l'application n'est **pas installée** (par exemple
seedée avec `withBot: false`), tout message créé en réponse est éphémère, quels que soient ses `flags`, si
l'invocateur n'a pas `USE_EXTERNAL_APPS` (`Permissions.UseExternalApplications`), `SEND_MESSAGES` ou
`USE_APPLICATION_COMMANDS` dans le salon. `result.Callback!.IsEphemeral` vaut alors `true`. Exception : une
commande `USER` sans `SEND_MESSAGES` est **refusée**. Pour reproduire ces cas, retirez une permission avec
`guild.SetRolePermissions(guild.Id, …)` (le rôle `@everyone`) ou avec un réglage de salon. Le propriétaire
de la guilde et les administrateurs ne sont jamais concernés. Ces règles restent en partie à confirmer sur
Discord (UR-199, UR-211).
Détail : [`interactions.md`](../technical/interactions.md) (« Éphémère forcé »).

## Limites actuelles

- **Pas de paquet NuGet** : références de projets uniquement.
- **Le harnais `discord.Services()` ne lit pas votre host** : `SampleBotHarness` enregistre les modules une
  seconde fois. Pour tester le bot tel que `Program.cs` l'assemble
  ([`SampleBotHost`](../../samples/SampleBot/SampleBotHost.cs)), utilisez le
  [guide Hosting](06-hosting.md).
- **Pas de webhook events HTTP** (`APPLICATION_AUTHORIZED`, `ENTITLEMENT_CREATE`…).
- **Pas de serveur vocal** : le fake n'envoie jamais `VOICE_SERVER_UPDATE` de lui-même, donc
  `JoinVoiceChannelAsync` de NetCord lève `TimeoutException`, sauf si le test envoie cet event par
  `Dispatch` après l'appel (le `VoiceClient` rendu n'a alors aucun serveur où se connecter) ; sinon,
  utilisez `UpdateVoiceStateAsync` ([limites de la Gateway](03-gateway.md#limites-connues)).
- **Gateway partielle** : des events ne sont pas encore envoyés (intégrations, droits, abonnements…) : voir
  la [matrice de parité](../parity/gateway.md).
  Un test peut en écrire un lui-même avec
  [`discord.Gateway.Dispatch`](03-gateway.md#envoyer-un-event-à-la-main-avec-dispatch).
- **REST partiel** : voir [`rest.md`](../parity/rest.md). Les quotas par bucket ne sont pas simulés
  (M6-02) ; un 429 ne se produit que si le test l'injecte.

La liste à jour est dans [`docs/parity/`](../parity/README.md) et [`docs/roadmap.md`](../roadmap.md).

## Pour aller plus loin

| Sujet | Où lire |
| --- | --- |
| REST, seed, journal, interception d'erreurs | [`docs/technical/rest-pipeline.md`](../technical/rest-pipeline.md), [`state.md`](../technical/state.md) |
| Gateway | [guide Gateway](03-gateway.md), [`docs/technical/gateway.md`](../technical/gateway.md) |
| Interactions (autocomplete, menus, éphémères, followups) | [`docs/technical/interactions.md`](../technical/interactions.md) |
| Harnais Services | [guide Services](05-services.md), [`docs/technical/services.md`](../technical/services.md), [ADR 0008](../adr/0008-services-harness.md) |
| Assertions | [`docs/technical/assertions.md`](../technical/assertions.md), [ADR 0012](../adr/0012-agnostic-assertions.md) |
| Guilde Community, permissions (`50013`), emojis personnalisés, fils, sondages, invitations, événements planifiés, scènes, auto-modération, journal d'audit | [recettes](07-recipes.md) |
| Hosting (host Gateway, bot HTTP) | [guide Hosting](06-hosting.md), [`docs/technical/hosting.md`](../technical/hosting.md), [ADR 0010](../adr/0010-hosting-integration.md) |
| Parité et limites | [`docs/parity/`](../parity/README.md) |
