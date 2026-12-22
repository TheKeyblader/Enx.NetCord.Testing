using System.Globalization;
using Enx.NetCord.Testing;
using NetCord;
using NetCord.Services;
using Xunit;

namespace SampleBot.Tests;

/// <summary>
/// The text commands of the sample bot. A test sends a message, then <c>WaitForCommandAsync</c> waits for the bot to have
/// handled it. What the bot sent is read in the journal of the requests the fake received.
/// </summary>
public sealed class TextCommandTests
{
    private const string SendMessage = "POST /channels/{channel_id}/messages";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Roll_NoArgument_ThrowsASixSidedDie()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(4));

        var message = harness.Say(harness.Alice, "!roll");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        AssertReplied(harness, message, "You rolled 4 (d6).");
    }

    [Fact]
    public async Task Roll_NumberOfSides_ThrowsThatDie()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(17));

        var message = harness.Say(harness.Alice, "!roll 20");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        AssertReplied(harness, message, "You rolled 17 (d20).");
    }

    [Theory]
    [InlineData("!roll 1")]
    [InlineData("!roll 101")]
    public async Task Roll_SidesOutOfRange_RepliesWithTheRange(string command)
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var message = harness.Say(harness.Alice, command);
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        // For NetCord the command ran: refusing the number is what the module chose to answer.
        result.ShouldHaveSucceeded();
        AssertReplied(harness, message, "A die has between 2 and 100 sides.");
    }

    [Fact]
    public async Task Roll_SidesThatAreNotANumber_FailsBeforeTheModule()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var result = await harness.Bot.WaitForCommandAsync(harness.Say(harness.Alice, "!roll twenty"), Ct);

        // NetCord could not read the number, so Roll was not called. The harness reports the failure and sends nothing;
        // the real host would tell the user, with its result handler, which the harness does not run.
        result.ShouldHaveFailed();
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessage);
    }

    [Fact]
    public async Task UnknownCommand_IsNotFound()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var result = await harness.Bot.WaitForCommandAsync(harness.Say(harness.Alice, "!dance"), Ct);

        result.ShouldHaveFailed<NotFoundResult>();
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessage);
    }

    [Fact]
    public async Task MessageWithoutThePrefix_IsNotACommand()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));
        var message = harness.Say(harness.Alice, "roll 20");

        // No command ran, so there is no result to read: the exception says why.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Bot.WaitForCommandAsync(message, Ct));

        Assert.Contains("does not start with the prefix '!'", exception.Message, StringComparison.Ordinal);
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessage);
    }

    [Fact]
    public async Task Say_GuildOwner_RepeatsTheWholeText()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var message = harness.Say(harness.Owner, "!say The meeting starts at 8.");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        AssertReplied(harness, message, "The meeting starts at 8.");
    }

    [Fact]
    public async Task Say_MemberWithoutManageMessages_IsRefused()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var result = await harness.Bot.WaitForCommandAsync(harness.Say(harness.Alice, "!say Free cake!"), Ct);

        var refusal = result.ShouldHaveFailed<MissingPermissionsResult>();
        Assert.Equal(Permissions.ManageMessages, refusal.MissingPermissions);
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessage);
    }

    // The bot sent one message in #general: a reply to the command, with this text.
    private static void AssertReplied(SampleBotHarness harness, ulong command, string content)
        => harness.Discord.Recorded.ShouldHaveRequestedOnce(
            $"POST /channels/{harness.General}/messages",
            request => request.RequestBody is { } body
                && body.GetProperty("content").GetString() == content
                && body.GetProperty("message_reference").GetProperty("message_id").ToString() == command.ToString(CultureInfo.InvariantCulture));

    // A die that always shows the same face.
    private sealed class LoadedDice(int face) : IDice
    {
        public int Roll(int sides) => face;
    }
}
