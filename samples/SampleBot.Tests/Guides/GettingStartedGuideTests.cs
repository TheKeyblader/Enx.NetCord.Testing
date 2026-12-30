using Enx.NetCord.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;
using SampleBot;
using SampleBot.Tests;
using Xunit;

// Not nested under SampleBot, as the namespace of a reader's test would not be: the usings above are all a snippet needs.
namespace DocGuides;

/// <summary>
/// The C# snippets of <c>docs/guides/01-getting-started.md</c> that no other test of this project already runs as written
/// (<c>CommandTests</c>, <c>ResetButtonTests</c> and <c>SampleBotHarness</c> hold the others).
/// This project has no access to the internals of the libraries: what compiles here compiles for a reader.
/// </summary>
public sealed class GettingStartedGuideTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // "Sans NetCord.Services : un handler InteractionCreate", with the setup of "Créer le faux Discord et seeder l'état".
    [Fact]
    public async Task DispatchAsync_HandlerOfTheGatewayClient_Answers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice"); // ulong: the ID of the user
        var general = guild.TextChannel("general").Id; // ulong: the ID of the channel

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        client.InteractionCreate += async interaction =>
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var result = await discord.Interactions.SlashCommand("ping", alice, general).DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "pong");
    }

    // "Assertions", first journal snippet.
    [Fact]
    public async Task RecordedAssertions_AfterAnAnswer_FindTheCallbackAndNoFollowup()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);
        await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", harness.Alice, harness.General), Ct);

        // The bot answered by the callback route, and sent no followup.
        discord.Recorded.ShouldHaveRequestedOnce("POST /interactions/{interaction_id}/{interaction_token}/callback");
        discord.Recorded.ShouldNotHaveRequested("POST /webhooks/{webhook_id}/{webhook_token}");
    }

    // "Lire ce que le bot a écrit dans un salon": the two snippets, the second on the setup of the first.
    [Fact]
    public async Task Messages_ReplyThenSlowHandler_AreReadInTheChannel()
    {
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
    }

    // "Un bouton", button of a seeded message: "discord" is a new fake, and "bot" a harness built on it with ButtonModule.
    [Fact]
    public async Task Button_OnASeededMessageOfTheBot_ReachesTheModule()
    {
        await using var discord = FakeDiscord.Create();
        var buttons = new ComponentInteractionService<ButtonInteractionContext>();
        buttons.AddModule<ButtonModule>();
        await using var bot = await discord.Services().AddComponentInteractions(buttons).BuildAsync(Ct);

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
    }

    // "Un modal".
    [Fact]
    public async Task ModalSubmit_OfTheModalTheCommandOpened_Answers()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        var opened = await bot.ExecuteAsync(discord.Interactions.SlashCommand("feedback", harness.Alice, harness.General), Ct);
        opened.ShouldHaveSucceeded().ShouldHaveShownModal(CommandModule.FeedbackModalId);

        var submission = discord
            .Interactions.ModalSubmit(opened.ShouldHaveSucceeded())
            .WithText(CommandModule.FeedbackInputId, "great bot");
        var result = await bot.ExecuteAsync(submission, Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }

    // "Cas d'erreur : une commande mal formée".
    [Fact]
    public async Task ExecuteAsync_MistypedNameThenWrongOptionType_BothThrow()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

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
    }

    // "Cas d'erreur : une commande cachée à l'invocateur".
    [Fact]
    public async Task ExecuteAsync_CommandHiddenFromTheInvoker_ThrowsUntilARoleShowsIt()
    {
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
    }

    // "ModalSubmit(customId, user, channel) tests a handler without going through the click."
    [Fact]
    public async Task ModalSubmit_WithoutAnOpenedModal_ReachesTheHandler()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        var submission = discord
            .Interactions.ModalSubmit(CommandModule.FeedbackModalId, harness.Alice, harness.General)
            .WithText(CommandModule.FeedbackInputId, "great bot");
        var result = await bot.ExecuteAsync(submission, Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }
}
