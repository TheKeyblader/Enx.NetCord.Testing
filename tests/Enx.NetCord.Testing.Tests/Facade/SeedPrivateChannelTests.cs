using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>Seed of DM and group DM channels (ADR 0014, § 3): fixtures the bot then reads through the real REST client.</summary>
public sealed class SeedPrivateChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task DMChannel_UserMessageAndReaction_AreReadByTheBotWithoutAnyRequestInTheJournal()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var hello = dm.Message("hello", alice);
        dm.Reaction(hello, "👍", alice); // the reaction of someone else (M1-REST-04B)
        using var rest = discord.CreateRestClient();

        Assert.Empty(discord.Recorded.Requests);

        Assert.Equal(dm.Id, (await rest.GetDMChannelAsync(alice, cancellationToken: Ct)).Id);
        var message = await rest.GetMessageAsync(dm.Id, hello, cancellationToken: Ct);
        Assert.Equal("hello", message.Content);
        Assert.Equal(alice, message.Author.Id);
        var reactor = Assert.Single(await rest.GetMessageReactionsAsync(dm.Id, hello, "👍").ToListAsync(Ct));
        Assert.Equal(alice, reactor.Id);
        Assert.Equal(1, Assert.Single(message.Reactions).Count);
    }

    [Fact]
    public async Task DMChannel_CalledTwice_ReturnsAHandleOnTheSameChannelAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var first = discord.Seed.DMChannel(alice);
        using var subscription = discord.State.SubscribeGateway();

        var second = discord.Seed.DMChannel(alice);

        Assert.Equal(first.Id, second.Id);
        Assert.Empty(Drain(subscription));
        Assert.Single(discord.State.TakeProjection().Channels);
    }

    [Fact]
    public async Task DMChannel_ThenGetDMChannelAsync_FindsTheSeededChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();

        var read = await rest.GetDMChannelAsync(alice, cancellationToken: Ct);

        Assert.Equal(dm.Id, read.Id);
        Assert.Single(discord.State.TakeProjection().Channels);
    }

    [Fact]
    public async Task DMChannel_ExplicitId_UsesItForANewChannelAndRefusesADifferentOneForAnOpenChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");

        var fresh = discord.Seed.DMChannel(alice, id: 5001);
        var sameAgain = discord.Seed.DMChannel(alice, id: 5001);

        Assert.Equal(5001UL, fresh.Id);
        Assert.Equal(5001UL, sameAgain.Id);
        Assert.Throws<InvalidOperationException>(() => discord.Seed.DMChannel(alice, id: 5002));
        Assert.Throws<InvalidOperationException>(() => discord.Seed.DMChannel(bob, id: 5001)); // already assigned
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.DMChannel(bob, id: 0));
    }

    [Fact]
    [Parity("50007")]
    public async Task DMChannel_TheBotItself_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentException>(() => discord.Seed.DMChannel(discord.ApplicationId));
        Assert.Empty(discord.State.TakeProjection().Channels);
    }

    [Fact]
    public async Task DMChannel_UnknownUser_ThrowsInvalidOperation()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<InvalidOperationException>(() => discord.Seed.DMChannel(123456));
    }

    [Fact]
    public async Task DMChannel_DisposedFake_ThrowsObjectDisposed()
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Seed.DMChannel(alice));
        Assert.Throws<ObjectDisposedException>(() => discord.Seed.GroupDMChannel([alice]));
    }

    [Fact]
    public async Task Message_NonParticipantOfADm_ThrowsInvalidOperationAndLeavesTheChannelEmpty()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var carol = discord.Seed.User("carol");
        var dm = discord.Seed.DMChannel(alice);

        Assert.Throws<InvalidOperationException>(() => dm.Message("intruder", carol));
        var botMessage = dm.Message("from the bot", discord.ApplicationId);
        using var rest = discord.CreateRestClient();

        Assert.Equal(discord.ApplicationId, (await rest.GetMessageAsync(dm.Id, botMessage, cancellationToken: Ct)).Author.Id);
        Assert.Equal(botMessage, discord.State.FindDmChannel(alice)!.LastMessageId); // the refused message left no trace
    }

    [Fact]
    public async Task Reaction_NonParticipantOfADm_ThrowsInvalidOperation()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var carol = discord.Seed.User("carol");
        var dm = discord.Seed.DMChannel(alice);
        var hello = dm.Message("hello", alice);

        Assert.Throws<InvalidOperationException>(() => dm.Reaction(hello, "👍", carol));
        Assert.Throws<ArgumentException>(() => dm.Reaction(hello, "nope", alice));
        Assert.Throws<ArgumentNullException>(() => dm.Reaction(hello, null!, alice));
        dm.Reaction(hello, "👍", discord.ApplicationId);
        dm.Reaction(hello, "👍", alice);
    }

    [Fact]
    public async Task Message_ArgumentChecks_ThrowLikeTheGuildChannelHandle()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);

        Assert.Throws<ArgumentNullException>(() => dm.Message(null!, alice));
        Assert.Throws<ArgumentOutOfRangeException>(() => dm.Message("x", alice, id: 0));
        Assert.Throws<InvalidOperationException>(() => dm.Message("x", 987654)); // unknown user
        var message = dm.Message("x", alice, id: 6001);
        Assert.Equal(6001UL, message);
        Assert.Throws<InvalidOperationException>(() => dm.Message("y", alice, id: 6001));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GroupDMChannel_RecipientsAndName_AreReadAndWrittenByTheParticipantsOnly()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([alice, bob], "Raid night");
        using var rest = discord.CreateRestClient();

        var read = Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct));
        Assert.Equal("Raid night", read.Name);
        Assert.Equal([alice, bob], read.Users.Keys.Order());
        Assert.DoesNotContain(discord.ApplicationId, read.Users.Keys); // the bot is not one of its own recipients

        var hello = group.Message("hello", bob);
        group.Reaction(hello, "🎉", alice);
        Assert.Equal("hello", (await rest.GetMessageAsync(group.Id, hello, cancellationToken: Ct)).Content);
        Assert.Throws<InvalidOperationException>(() => group.Message("intruder", carol));
        Assert.Throws<InvalidOperationException>(() => group.Reaction(hello, "🎉", carol));
    }

    [Fact]
    public async Task GroupDMChannel_ExplicitIdAndNoName_UsesTheIdAndLeavesTheNameNull()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");

        var group = discord.Seed.GroupDMChannel([alice], id: 8001);

        Assert.Equal(8001UL, group.Id);
        Assert.Null(discord.State.FindChannel(8001)!.Name);
        Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([alice], id: 8001));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.GroupDMChannel([alice], id: 0));
    }

    [Fact]
    public async Task GroupDMChannel_PublishesAChannelCreatedWithoutAnyRequestInTheJournal()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        using var subscription = discord.State.SubscribeGateway();

        var group = discord.Seed.GroupDMChannel([alice], "Raid");

        var created = Assert.IsType<ChannelCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal((group.Id, ChannelKind.GroupDm, (ulong?)null), (created.Channel.Id, created.Channel.Kind, created.Channel.GuildId));
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task GroupDMChannel_InvalidArguments_Throw()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var many = Enumerable.Range(0, 10).Select(i => discord.Seed.User($"u{i}")).ToArray();

        Assert.Throws<ArgumentNullException>(() => discord.Seed.GroupDMChannel(null!));
        Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([]));
        Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel(many)); // ten besides the bot
        Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([alice, alice]));
        Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([alice, discord.ApplicationId]));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.GroupDMChannel([alice], name: ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.GroupDMChannel([alice], name: new string('a', 101)));
        Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([alice, 424242]));

        // The exceptions carry the public parameter names.
        Assert.Equal("recipients", Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([])).ParamName);
        Assert.Equal("recipients", Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel(many)).ParamName);
        Assert.Equal("recipients", Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([alice, alice])).ParamName);
        Assert.Equal("recipients", Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([discord.ApplicationId])).ParamName);
        Assert.Equal("name", Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.GroupDMChannel([alice], name: "")).ParamName);
        Assert.DoesNotContain(discord.State.TakeProjection().Channels, c => c.Kind == ChannelKind.GroupDm);

        var nine = discord.Seed.GroupDMChannel(many.Take(9)); // the largest group
        Assert.Equal(9, discord.State.FindChannel(nine.Id)!.RecipientIds.Length);
    }

    [Fact]
    public async Task GroupDMChannel_EleventhGroup_ThrowsInvalidOperation()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        for (var i = 0; i < 10; i++)
        {
            discord.Seed.GroupDMChannel([alice]);
        }

        Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([alice]));
    }

    // --- Private channels without the bot (ADR 0014, amendment 14B) ----------------------------------------------------------------------

    [Fact]
    public async Task DMChannelBetween_EitherOrder_IsOneChannelDistinctFromTheBotsDmAndLeavesNoRequest()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");

        var between = discord.Seed.DMChannelBetween(alice, bob);
        var reversed = discord.Seed.DMChannelBetween(bob, alice);
        var hello = between.Message("rock, paper?", bob);
        between.Reaction(hello, "👍", alice);
        between.Pin(hello, alice);
        var withBot = discord.Seed.DMChannel(alice);

        Assert.Equal(between.Id, reversed.Id);
        Assert.NotEqual(between.Id, withBot.Id);
        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        Assert.Equal(withBot.Id, (await rest.GetDMChannelAsync(alice, cancellationToken: Ct)).Id);
    }

    [Fact]
    public async Task DMChannelBetween_ExplicitId_UsesItForANewChannelAndRefusesADifferentOneForAnOpenChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");

        var fresh = discord.Seed.DMChannelBetween(alice, bob, id: 5001);
        var sameAgain = discord.Seed.DMChannelBetween(bob, alice, id: 5001);

        Assert.Equal((5001UL, 5001UL), (fresh.Id, sameAgain.Id));
        var thrown = Assert.Throws<InvalidOperationException>(() => discord.Seed.DMChannelBetween(bob, alice, id: 5002));
        Assert.Equal(
            $"The DM channel between users {bob} and {alice} is already open as 5001; the explicit ID 5002 cannot apply to it.",
            thrown.Message
        );
        Assert.Throws<InvalidOperationException>(() => discord.Seed.DMChannelBetween(alice, discord.Seed.User("carol"), id: 5001));
    }

    [Fact]
    public async Task DMChannelBetween_InvalidArguments_ThrowUnderThePublicParameterNames()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        const string SameUser = "A DM is between two different users.";
        const string TheBot = "The bot is not part of a DM between two users: use DMChannel(userId) for the DM between the bot and a user.";

        var same = Assert.Throws<ArgumentException>(() => discord.Seed.DMChannelBetween(alice, alice));
        var first = Assert.Throws<ArgumentException>(() => discord.Seed.DMChannelBetween(discord.ApplicationId, alice));
        var second = Assert.Throws<ArgumentException>(() => discord.Seed.DMChannelBetween(alice, discord.ApplicationId));

        Assert.Equal(("otherUserId", "userId", "otherUserId"), (same.ParamName, first.ParamName, second.ParamName));
        Assert.StartsWith(SameUser, same.Message, StringComparison.Ordinal);
        Assert.StartsWith(TheBot, first.Message, StringComparison.Ordinal);
        Assert.StartsWith(TheBot, second.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.DMChannelBetween(alice, bob, id: 0));
        var unknown = Assert.Throws<InvalidOperationException>(() => discord.Seed.DMChannelBetween(alice, 424242));
        Assert.Equal("User 424242 does not exist in this fake.", unknown.Message);
        Assert.Empty(discord.State.TakeProjection().Channels);

        await discord.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => discord.Seed.DMChannelBetween(alice, bob));
    }

    [Fact]
    public async Task GroupDMChannelWithoutTheBot_FirstRecipientOwnsItAndItDoesNotCountAgainstTheBotsTen()
    {
        await using var discord = FakeDiscord.Create();
        var users = Enumerable.Range(0, 10).Select(i => discord.Seed.User($"u{i}")).ToArray();
        for (var i = 0; i < 10; i++)
        {
            discord.Seed.GroupDMChannel([users[0]]);
        }

        var group = discord.Seed.GroupDMChannel(users, "Friends", withBot: false);

        var channel = discord.State.FindChannel(group.Id)!;
        Assert.Equal((users[0], (ulong?)null, false), (channel.Group!.OwnerId, channel.Group.ApplicationId, channel.Group.Managed));
        Assert.Equal(users, channel.RecipientIds);
        Assert.Equal("Friends", channel.Name);
        Assert.Empty(discord.Recorded.Requests);
        discord.Seed.GroupDMChannel([users[0]], withBot: false); // an eleventh and more without the bot are never refused
        Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([users[0]])); // the bot's limit is unchanged
    }

    [Fact]
    public async Task GroupDMChannelWithoutTheBot_InvalidArguments_ThrowWithTheirOwnMessages()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var eleven = Enumerable.Range(0, 11).Select(i => discord.Seed.User($"u{i}")).ToArray();
        const string Bounds = "A group DM without the bot has between 1 and 10 participants.";

        var none = Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([], withBot: false));
        var tooMany = Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel(eleven, withBot: false));
        var listsBot = Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([alice, discord.ApplicationId], withBot: false));

        Assert.Equal(("recipients", "recipients", "recipients"), (none.ParamName, tooMany.ParamName, listsBot.ParamName));
        Assert.StartsWith(Bounds, none.Message, StringComparison.Ordinal);
        Assert.StartsWith(Bounds, tooMany.Message, StringComparison.Ordinal);
        Assert.StartsWith(
            "The bot is not part of this group DM: it cannot be one of its recipients.",
            listsBot.Message,
            StringComparison.Ordinal
        );
        Assert.Throws<ArgumentException>(() => discord.Seed.GroupDMChannel([alice, alice], withBot: false));
        Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([alice, 424242], withBot: false));
        Assert.Empty(discord.State.TakeProjection().Channels);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleOfAChannelWithoutTheBot_OnlyItsParticipantsWriteReactAndPin(bool group)
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var carol = discord.Seed.User("carol");
        var channel = group ? discord.Seed.GroupDMChannel([alice, bob], withBot: false) : discord.Seed.DMChannelBetween(alice, bob);
        var hello = channel.Message("hello", alice);
        var expected =
            $"The user is not a participant of private channel {channel.Id}: the bot is not part of this channel, only its participants write, react or pin in it.";

        foreach (var outsider in new[] { carol, discord.ApplicationId })
        {
            Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => channel.Message("intruder", outsider)).Message);
            Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => channel.Reaction(hello, "👍", outsider)).Message);
            Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => channel.Pin(hello, outsider)).Message);
        }

        channel.Reaction(hello, "👍", bob);
        channel.Pin(hello, bob);
    }

    [Fact]
    public async Task HandleOfTheBotsDm_OutsiderKeepsTheUsualMessage()
    {
        await using var discord = FakeDiscord.Create();
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        var carol = discord.Seed.User("carol");

        var thrown = Assert.Throws<InvalidOperationException>(() => dm.Message("intruder", carol));

        Assert.Equal(
            $"The user is not a participant of private channel {dm.Id}: only the bot and the recipients of a DM or group DM write or react in it.",
            thrown.Message
        );
    }
}
