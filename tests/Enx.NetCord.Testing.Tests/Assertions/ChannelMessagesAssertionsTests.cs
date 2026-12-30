using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>The three assertions on a <see cref="ChannelMessages"/> (M5-ERGO-01B, amendment 12E of ADR 0012).</summary>
public sealed class ChannelMessagesAssertionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ChannelMessages> SnapshotAsync(FakeDiscord discord, params string[] contents)
    {
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        general.Message("from alice", guild.Member("alice"));
        foreach (var content in contents)
        {
            await rest.SendMessageAsync(general.Id, content, cancellationToken: Ct);
        }

        return discord.Messages.In(general.Id);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task ShouldHaveSent_Matches_ReturnsTheInstancesOfTheSnapshotOldestFirst()
    {
        await using var discord = FakeDiscord.Create();
        var messages = await SnapshotAsync(discord, "one", "two", "three");

        var all = messages.ShouldHaveSent();
        var matching = messages.ShouldHaveSent(m => m.Content.StartsWith('t'));
        var once = messages.ShouldHaveSentOnce(m => m.Content == "two");

        Assert.Equal(messages.Sent, all);
        Assert.Equal(["two", "three"], matching.Select(m => m.Content));
        Assert.Same(messages.Sent[1], once);
        messages.ShouldNotHaveSent(m => m.Content == "from alice");
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task ShouldHaveSent_NoMatch_Fails()
    {
        await using var discord = FakeDiscord.Create();
        var messages = await SnapshotAsync(discord, "one", "two");

        Assert.Throws<FakeDiscordAssertionException>(() => messages.ShouldHaveSent(m => m.Content == "three"));
        Assert.Throws<FakeDiscordAssertionException>(() => messages.ShouldHaveSentOnce(m => m.Content == "three"));
        Assert.Throws<FakeDiscordAssertionException>(() => messages.ShouldHaveSentOnce());
        Assert.Throws<FakeDiscordAssertionException>(() => messages.ShouldNotHaveSent());
        Assert.Throws<FakeDiscordAssertionException>(() => messages.ShouldNotHaveSent(m => m.Content == "one"));
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task ShouldHaveSent_Predicate_IsCalledOnceForEachMessageOfTheBotAndItsExceptionEscapes()
    {
        await using var discord = FakeDiscord.Create();
        var messages = await SnapshotAsync(discord, "one", "two");
        var seen = new List<string>();
        var thrown = new FormatException("mine");

        messages.ShouldHaveSent(m =>
        {
            seen.Add(m.Content);
            return true;
        });

        Assert.Equal(["one", "two"], seen);
        Assert.Same(thrown, Assert.Throws<FormatException>(() => messages.ShouldHaveSent(_ => throw thrown)));
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public void Assertions_NullReceiver_Throw()
    {
        ChannelMessages messages = null!;

        Assert.Throws<ArgumentNullException>(() => messages.ShouldHaveSent());
        Assert.Throws<ArgumentNullException>(() => messages.ShouldHaveSentOnce());
        Assert.Throws<ArgumentNullException>(() => messages.ShouldNotHaveSent());
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task Assertions_AfterTheFakeIsDisposed_StillReadTheSnapshot()
    {
        var discord = FakeDiscord.Create();
        var messages = await SnapshotAsync(discord, "one");

        await discord.DisposeAsync();

        Assert.Equal("one", messages.ShouldHaveSentOnce().Content);
    }
}
