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
public sealed class HostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ping_ThroughTheRealHost_RepliesPong()
    {
        // A fake Discord with what the scenario needs.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));

        // The bot of Program.cs, with one more line to wire it to the fake. Call AddFakeDiscord last.
        var builder = SampleBotHost.CreateBuilder(args: []);
        builder.Services.AddFakeDiscord(discord);
        using var host = SampleBotHost.Build(builder);

        // Returns once the bot is connected and its commands are registered on the fake. The fake has no timeout: pass
        // the token of the test.
        await host.StartAsync(Ct);

        // Alice types /ping in #general: the bot receives the interaction over the gateway.
        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    [Fact]
    public async Task StartAsync_Host_RegistersTheCommands()
    {
        await using var bot = await RunningSampleBot.StartAsync();

        bot.Discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands", request =>
            request.RequestBody?.EnumerateArray().Any(c => c.GetProperty("name").GetString() == "greet") == true
        );
    }

    [Fact]
    public async Task Confirm_AfterReset_EditsTheQuestion()
    {
        await using var bot = await RunningSampleBot.StartAsync();
        var (discord, general) = (bot.Discord, bot.General.Id);
        var asked = await discord.Interactions.SlashCommand("reset", bot.Alice, general).DispatchAsync(Ct);
        var question = asked.ShouldHaveRespondedWithMessage();

        var clicked = await discord.Interactions.Button(CommandModule.ConfirmButtonId, bot.Alice, question.Id).DispatchAsync(Ct);

        clicked.ShouldHaveRespondedWithMessage(m => m.Content == "Counters reset by alice.");
    }

    [Fact]
    public async Task ModalSubmit_AfterFeedback_RepliesWithTheText()
    {
        await using var bot = await RunningSampleBot.StartAsync();
        var discord = bot.Discord;
        var opened = await discord.Interactions.SlashCommand("feedback", bot.Alice, bot.General.Id).DispatchAsync(Ct);

        var result = await discord.Interactions.ModalSubmit(opened).WithText(CommandModule.FeedbackInputId, "great bot").DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }

    [Fact]
    public async Task Roll_DieOfTheTest_RepliesWithItsFace()
    {
        await using var bot = await RunningSampleBot.StartAsync(new FixedDice(4));

        // A text command is a message: send it, then wait until the bot has received it and done its requests.
        bot.General.Message("!roll", bot.Alice);
        await bot.Discord.Gateway.FlushAsync(Ct);

        bot.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{bot.General.Id}/messages", request =>
            request.RequestBody?.GetProperty("content").GetString() == "You rolled 4 (d6)."
        );
    }

    [Fact]
    public async Task Say_MemberWithoutManageMessages_TheHostRepliesWithTheReason()
    {
        await using var bot = await RunningSampleBot.StartAsync();

        bot.General.Message("!say Free cake!", bot.Alice);
        await bot.Discord.Gateway.FlushAsync(Ct);

        // The module did not run. NetCord.Hosting answers a failure itself, which the harness of discord.Services() does not.
        bot.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{bot.General.Id}/messages", request =>
            request.RequestBody?.GetProperty("content").GetString()!.Contains("ManageMessages") == true
        );
    }

    [Fact]
    public async Task Roll_DieThatThrows_TheHostRepliesWithTheExceptionMessage()
    {
        await using var bot = await RunningSampleBot.StartAsync(new BrokenDice());

        bot.General.Message("!roll", bot.Alice);
        await bot.Discord.Gateway.FlushAsync(Ct);

        // As in production, the exception does not reach the test: NetCord.Hosting logs it and tells the user its message.
        // Assert on what the bot sent.
        bot.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{bot.General.Id}/messages", request =>
            request.RequestBody?.GetProperty("content").GetString() == "The die rolled under the table."
        );
    }

    [Fact]
    public async Task Ping_AfterAConnectionLoss_StillReplies()
    {
        await using var bot = await RunningSampleBot.StartAsync();
        var client = bot.Host.Services.GetRequiredService<GatewayClient>();

        // The commands of discord.Gateway act on the client of the host.
        bot.Discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        await bot.Discord.Gateway.WaitForReadyAsync(client, Ct);

        var result = await bot.Discord.Interactions.SlashCommand("ping", bot.Alice, bot.General.Id).DispatchAsync(Ct);
        result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    [Fact]
    public async Task StartAsync_MessageContentNotEnabledForTheApplication_Fails()
    {
        // The bot asks for the Message Content intent, which this application did not enable in the Developer Portal.
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = default });
        var builder = SampleBotHost.CreateBuilder(args: []);
        builder.Services.AddFakeDiscord(discord);
        using var host = SampleBotHost.Build(builder);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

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
