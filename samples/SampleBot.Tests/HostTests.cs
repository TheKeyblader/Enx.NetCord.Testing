using Enx.NetCord.Testing;
using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Gateway;
using Xunit;

namespace SampleBot.Tests;

/// <summary>
/// The whole bot: the host of <c>Program.cs</c>, connected to a fake Discord by <c>AddFakeDiscord</c>. A test does what a user
/// does, then reads what the user would see. The other classes of this project test the modules alone, without a host, with
/// <c>discord.Services()</c>: <see cref="SampleBotHarness"/>. Use one or the other with a given fake, not both.
/// </summary>
/// <remarks>
/// The fake has no timeout: pass it the token of the test everywhere. A bot that hangs does not cancel that token, the delay of
/// <c>[Fact(Timeout = …)]</c> does: give one to every test that waits for the bot.
/// </remarks>
public sealed class HostTests
{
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

    [Fact(Timeout = 30_000)]
    public async Task StartAsync_Host_RegistersTheCommands()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var bot = await RunningSampleBot.StartAsync(cancellationToken: ct);

        bot.Discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands", request =>
            request.RequestBody?.EnumerateArray().Any(c => c.GetProperty("name").GetString() == "greet") == true
        );
    }

    [Fact(Timeout = 30_000)]
    public async Task Confirm_AfterReset_EditsTheQuestion()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var bot = await RunningSampleBot.StartAsync(cancellationToken: ct);
        var (discord, general) = (bot.Discord, bot.General.Id);
        var asked = await discord.Interactions.SlashCommand("reset", bot.Alice, general).DispatchAsync(ct);
        var question = asked.ShouldHaveRespondedWithMessage();

        var clicked = await discord.Interactions.Button(CommandModule.ConfirmButtonId, bot.Alice, question.Id).DispatchAsync(ct);

        clicked.ShouldHaveRespondedWithMessage(m => m.Content == "Counters reset by alice.");
    }

    [Fact(Timeout = 30_000)]
    public async Task ModalSubmit_AfterFeedback_RepliesWithTheText()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var bot = await RunningSampleBot.StartAsync(cancellationToken: ct);
        var discord = bot.Discord;
        var opened = await discord.Interactions.SlashCommand("feedback", bot.Alice, bot.General.Id).DispatchAsync(ct);

        var result = await discord.Interactions.ModalSubmit(opened).WithText(CommandModule.FeedbackInputId, "great bot").DispatchAsync(ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }

    [Fact(Timeout = 30_000)]
    public async Task Roll_DieOfTheTest_RepliesWithItsFace()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var bot = await RunningSampleBot.StartAsync(new FixedDice(4), ct);

        // A text command is a message: send it, then wait until the bot has received it and done its requests.
        bot.General.Message("!roll", bot.Alice);
        await bot.Discord.Gateway.FlushAsync(ct);

        bot.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{bot.General.Id}/messages", request =>
            request.RequestBody?.GetProperty("content").GetString() == "You rolled 4 (d6)."
        );
    }

    [Fact(Timeout = 30_000)]
    public async Task Say_MemberWithoutManageMessages_TheHostRepliesWithTheReason()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var bot = await RunningSampleBot.StartAsync(cancellationToken: ct);

        bot.General.Message("!say Free cake!", bot.Alice);
        await bot.Discord.Gateway.FlushAsync(ct);

        // The module did not run. NetCord.Hosting answers a failure itself, which the harness of discord.Services() does not.
        bot.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{bot.General.Id}/messages", request =>
            request.RequestBody?.GetProperty("content").GetString()!.Contains("ManageMessages") == true
        );
    }

    [Fact(Timeout = 30_000)]
    public async Task Roll_DieThatThrows_TheHostRepliesWithTheExceptionMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var bot = await RunningSampleBot.StartAsync(new BrokenDice(), ct);

        bot.General.Message("!roll", bot.Alice);
        await bot.Discord.Gateway.FlushAsync(ct);

        // As in production, the exception does not reach the test: NetCord.Hosting logs it and tells the user its message.
        // Assert on what the bot sent.
        bot.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{bot.General.Id}/messages", request =>
            request.RequestBody?.GetProperty("content").GetString() == "The die rolled under the table."
        );
    }

    [Fact(Timeout = 30_000)]
    public async Task Ping_AfterAConnectionLoss_StillReplies()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var bot = await RunningSampleBot.StartAsync(cancellationToken: ct);
        var client = bot.Host.Services.GetRequiredService<GatewayClient>();

        // The commands of discord.Gateway act on the client of the host.
        bot.Discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        await bot.Discord.Gateway.WaitForReadyAsync(client, ct);

        var result = await bot.Discord.Interactions.SlashCommand("ping", bot.Alice, bot.General.Id).DispatchAsync(ct);
        result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    [Fact(Timeout = 30_000)]
    public async Task StartAsync_MessageContentNotEnabledForTheApplication_Fails()
    {
        var ct = TestContext.Current.CancellationToken;

        // The bot asks for the Message Content intent, which this application did not enable in the Developer Portal.
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = default });
        var builder = SampleBotHost.CreateBuilder(args: []);
        builder.Services.AddFakeDiscord(discord);
        using var host = SampleBotHost.Build(builder);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(ct));

        Assert.Contains("4014", error.Message, StringComparison.Ordinal); // Discord's "Disallowed intent(s)"
    }

    private sealed class FixedDice(int face) : IDice
    {
        public int Roll(int sides) => face;
    }

    private sealed class BrokenDice : IDice
    {
        public int Roll(int sides) => throw new InvalidOperationException("The die rolled under the table.");
    }
}
