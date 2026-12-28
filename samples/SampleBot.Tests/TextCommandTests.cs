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
    private const string SendMessageRoute = "POST /channels/{channel_id}/messages";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Roll_NoArgument_ThrowsASixSidedDie()
    {
        var dice = new LoadedDice(4);
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(dice);

        var message = harness.SendMessage(harness.Alice, "!roll");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        Assert.Equal([6], dice.Rolls);
        AssertReplied(harness, message, "You rolled 4 (d6).");
    }

    [Fact]
    public async Task Roll_NumberOfSides_ThrowsThatDie()
    {
        var dice = new LoadedDice(17);
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(dice);

        var message = harness.SendMessage(harness.Alice, "!roll 20");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        Assert.Equal([20], dice.Rolls);
        AssertReplied(harness, message, "You rolled 17 (d20).");
    }

    [Theory]
    [InlineData("!roll 1")]
    [InlineData("!roll 101")]
    public async Task Roll_SidesOutOfRange_RepliesWithTheRange(string command)
    {
        var dice = new LoadedDice(1);
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(dice);

        var message = harness.SendMessage(harness.Alice, command);
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        // For NetCord the command ran: refusing the number is what the module chose to answer, without throwing the die.
        result.ShouldHaveSucceeded();
        Assert.Empty(dice.Rolls);
        AssertReplied(harness, message, "A die has between 2 and 100 sides.");
    }

    [Fact]
    public async Task Roll_SidesThatAreNotANumber_FailsBeforeTheModule()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var result = await harness.Bot.WaitForCommandAsync(harness.SendMessage(harness.Alice, "!roll twenty"), Ct);

        // NetCord could not read the number, so Roll was not called. The harness reports the failure and sends nothing;
        // the real host would tell the user, with its result handler, which the harness does not run.
        result.ShouldHaveFailed();
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessageRoute);
    }

    [Fact]
    public async Task UnknownCommand_IsNotFound()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var result = await harness.Bot.WaitForCommandAsync(harness.SendMessage(harness.Alice, "!dance"), Ct);

        result.ShouldHaveFailed<NotFoundResult>();
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessageRoute);
    }

    [Fact]
    public async Task MessageWithoutThePrefix_IsNotACommand()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));
        var message = harness.SendMessage(harness.Alice, "roll 20");

        // No command ran, so there is no result to read: the exception says why.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Bot.WaitForCommandAsync(message, Ct));

        Assert.Contains("does not start with the prefix '!'", exception.Message, StringComparison.Ordinal);
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessageRoute);
    }

    [Fact]
    public async Task Say_GuildOwner_RepeatsTheWholeText()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var message = harness.SendMessage(harness.Owner, "!say The meeting starts at 8.");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        AssertReplied(harness, message, "The meeting starts at 8.");
    }

    [Fact]
    public async Task Say_TextWithAMention_PingsNobody()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var message = harness.SendMessage(harness.Owner, "!say @everyone");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        var request = AssertReplied(harness, message, "@everyone");

        // The text is repeated as it is, and the empty lists tell Discord to notify nobody for it.
        var allowed = request.RequestBody!.Value.GetProperty("allowed_mentions");
        Assert.Empty(allowed.GetProperty("parse").EnumerateArray());
        Assert.Empty(allowed.GetProperty("users").EnumerateArray());
        Assert.Empty(allowed.GetProperty("roles").EnumerateArray());
    }

    [Fact]
    public async Task Say_ModeratorWhoIsNotTheOwner_RepeatsTheText()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var message = harness.SendMessage(harness.Moderator, "!say Please keep it friendly.");
        var result = await harness.Bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        AssertReplied(harness, message, "Please keep it friendly.");
    }

    [Fact]
    public async Task Say_RolePermissionsChangeWhileTheBotRuns_FollowsThem()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        // The bot is already connected. A message does not say what a role grants: NetCord reads that in the guild it
        // caches, which GUILD_ROLE_UPDATE keeps up to date. The bot receives that event before the next message, so the
        // test needs no other wait than WaitForCommandAsync.
        harness.Guild.SetRolePermissions(harness.ModeratorRole, permissions: default);
        var refused = await harness.Bot.WaitForCommandAsync(harness.SendMessage(harness.Moderator, "!say Free cake!"), Ct);

        refused.ShouldHaveFailed<MissingPermissionsResult>();
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessageRoute);

        harness.Guild.SetRolePermissions(harness.ModeratorRole, Permissions.ManageMessages);
        var message = harness.SendMessage(harness.Moderator, "!say The cake is gone.");
        var allowed = await harness.Bot.WaitForCommandAsync(message, Ct);

        allowed.ShouldHaveSucceeded();
        AssertReplied(harness, message, "The cake is gone.");
    }

    [Fact]
    public async Task Say_MemberWithoutManageMessages_IsRefused()
    {
        await using var harness = await SampleBotHarness.CreateWithTextCommandsAsync(new LoadedDice(1));

        var result = await harness.Bot.WaitForCommandAsync(harness.SendMessage(harness.Alice, "!say Free cake!"), Ct);

        var refusal = result.ShouldHaveFailed<MissingPermissionsResult>();
        Assert.Equal(Permissions.ManageMessages, refusal.MissingPermissions);
        harness.Discord.Recorded.ShouldNotHaveRequested(SendMessageRoute);
    }

    // The bot sent one message in #general: a reply to the command, with this text. Returns that request.
    private static RecordedRestRequest AssertReplied(SampleBotHarness harness, ulong command, string content) =>
        harness.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{harness.General}/messages", request =>
            request.RequestBody is { } body
            && body.GetProperty("content").GetString() == content
            && body.GetProperty("message_reference").GetProperty("message_id").ToString() == command.ToString(CultureInfo.InvariantCulture)
        );

    // A die that always shows the same face, and remembers the number of sides of each throw.
    private sealed class LoadedDice(int face) : IDice
    {
        public List<int> Rolls { get; } = [];

        public int Roll(int sides)
        {
            Rolls.Add(sides);
            return face;
        }
    }
}
