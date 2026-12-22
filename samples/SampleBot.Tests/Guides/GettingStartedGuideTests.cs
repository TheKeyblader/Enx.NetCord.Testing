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
/// (<c>CommandTests</c>, <c>ResetButtonTests</c>, <c>MistakenCommandTests</c> and <c>SampleBotHarness</c> hold the others).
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
        var alice = guild.Member("alice");              // ulong: the ID of the user
        var general = guild.TextChannel("general").Id;  // ulong: the ID of the channel

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        client.InteractionCreate += async interaction =>
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var result = await discord.Interactions.SlashCommand("ping", alice, general).DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "pong");
    }

    // "Assertions", first journal snippet. As written, its two lines name the same route and contradict each other: the second one
    // fails after the first one passed. Corrected form: the route that is not expected is the one of a followup.
    [Fact]
    public async Task RecordedAssertions_AfterAnAnswer_FindTheCallbackAndNoFollowup()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);
        await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", harness.Alice, harness.General), Ct);

        discord.Recorded.ShouldHaveRequestedOnce("POST /interactions/{interaction_id}/{interaction_token}/callback");
        discord.Recorded.ShouldNotHaveRequested("POST /webhooks/{webhook_id}/{webhook_token}");

        Assert.Throws<FakeDiscordAssertionException>(
            () => discord.Recorded.ShouldNotHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback"));
    }

    // "Un bouton", button of a seeded message. "bot" is the harness built on this same "discord".
    [Fact]
    public async Task Button_OnASeededMessageOfTheBot_ReachesTheModule()
    {
        await using var discord = FakeDiscord.Create();
        var buttons = new ComponentInteractionService<ButtonInteractionContext>();
        buttons.AddModule<ButtonModule>();
        await using var bot = await discord.Services()
            .AddComponentInteractions(buttons)
            .BuildAsync(Ct);

        // Outside the sample's harness, which only exposes the ID of the channel: keep the seeded handle.
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var messageId = general.Message(
            "Reset every counter?",
            discord.ApplicationId,
            options: new SeededMessageOptions
            {
                Components = [new ActionRowProperties([new ButtonProperties(CommandModule.ConfirmButtonId, "Confirm", ButtonStyle.Danger)])],
            });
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

        var submission = discord.Interactions.ModalSubmit(opened.ShouldHaveSucceeded())
            .WithText(CommandModule.FeedbackInputId, "great bot");
        var result = await bot.ExecuteAsync(submission, Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }

    // "ModalSubmit(customId, user, channel) tests a handler without going through the click."
    [Fact]
    public async Task ModalSubmit_WithoutAnOpenedModal_ReachesTheHandler()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        var submission = discord.Interactions.ModalSubmit(CommandModule.FeedbackModalId, harness.Alice, harness.General)
            .WithText(CommandModule.FeedbackInputId, "great bot");
        var result = await bot.ExecuteAsync(submission, Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }
}
