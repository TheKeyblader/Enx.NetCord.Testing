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
}
