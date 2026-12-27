using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Pins.PinsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

public sealed class SeedPinnedMessageTests
{
    private static readonly DateTimeOffset Now = VirtualTimeProvider.DefaultNow;

    [Fact]
    public async Task Message_Pinned_IsListedNewestPinFirstWithoutSystemMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var rules = general.Message("rules", alice, options: Pinned);
        var faq = general.Message("faq", alice, options: Pinned);
        using var rest = discord.CreateRestClient();

        var pins = await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct);

        Assert.Equal([faq, rules], pins.Select(pin => pin.Message.Id));
        Assert.Equal([Now.AddSeconds(1), Now], pins.Select(pin => pin.PinnedAt));
        Assert.True((await rest.GetMessageAsync(general.Id, rules, cancellationToken: Ct)).IsPinned);
        Assert.Equal(2, (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Count);
        Assert.Equal(faq, discord.State.FindChannel(general.Id)?.LastMessageId);

        await rest.UnpinMessageAsync(general.Id, rules, cancellationToken: Ct);
        Assert.Equal(
            [faq],
            (await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct)).Select(pin => pin.Message.Id)
        );

        await rest.PinMessageAsync(general.Id, faq, cancellationToken: Ct);
        Assert.Single(await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Message_Pinned_SetsTheLastPinTimestampOfTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        general.Message("first", alice, options: Pinned);
        general.Message("second", alice, options: Pinned);
        using var rest = discord.CreateRestClient();

        var pins = await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct);

        Assert.Equal(Now.AddSeconds(1), pins[0].PinnedAt);
        using var raw = await GetRawAsync(rest, $"/channels/{general.Id}");
        Assert.Equal(pins[0].PinnedAt, raw.RootElement.GetProperty("last_pin_timestamp").GetDateTimeOffset());
    }

    [Fact]
    public async Task Message_Pinned_PublishesMessageCreatedThenChannelPinsUpdatedAndRecordsNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        var message = general.Message("rules", alice, options: Pinned);

        var changes = Drain(subscription);
        Assert.Equal(2, changes.Count);
        var created = Assert.IsType<MessageCreated>(changes[0]).Message;
        Assert.Equal((message, true), (created.Id, created.Pinned));
        var pins = Assert.IsType<ChannelPinsUpdated>(changes[1]);
        Assert.Equal((guild.Id, general.Id, Now), (pins.GuildId, pins.ChannelId, pins.LastPinTimestamp));
        Assert.Empty(discord.Recorded.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Message_NotPinned_PublishesOneFactAndLeavesTheChannelWithoutPins(bool withOptions)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        var message = withOptions
            ? general.Message("plain", alice, options: new SeededMessageOptions { Pinned = false })
            : general.Message("plain", alice, options: null);

        Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
        Assert.False(discord.State.FindMessage(general.Id, message)!.Pinned);
        Assert.Null(discord.State.FindChannel(general.Id)?.LastPinTimestamp);
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task Message_DefaultOptions_IsNotPinned()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");

        var message = general.Message("plain", guild.Member("alice"), options: new());

        Assert.False(discord.State.FindMessage(general.Id, message)!.Pinned);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/pins")]
    public async Task Message_PinnedMixedWithRestPins_KeepsStrictlyIncreasingPinTimesAndPagesWithoutLoss()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = general.Message("first", alice, options: Pinned);
        var viaRest = general.Message("via rest", alice);
        var third = general.Message("third", alice, options: Pinned);
        using var rest = discord.CreateRestClient();
        // The seed pinned `first` then `third`; pin the middle one last through REST, then seed two more.
        await rest.PinMessageAsync(general.Id, viaRest, cancellationToken: Ct);
        var fourth = general.Message("fourth", alice, options: Pinned);
        var fifth = general.Message("fifth", alice, options: Pinned);

        var all = await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct);
        var paged = await rest.GetChannelPinsAsync(
                general.Id,
                new PaginationProperties<DateTimeOffset> { BatchSize = 2 },
                cancellationToken: Ct
            )
            .ToListAsync(Ct);

        Assert.Equal([fifth, fourth, viaRest, third, first], all.Select(pin => pin.Message.Id));
        Assert.Equal(all.Select(pin => pin.Message.Id), paged.Select(pin => pin.Message.Id));
        Assert.Equal([Now.AddSeconds(4), Now.AddSeconds(3), Now.AddSeconds(2), Now.AddSeconds(1), Now], all.Select(pin => pin.PinnedAt));
    }

    [Fact]
    public async Task Message_PinnedAfterTheClockAdvanced_TakesTheClockSecond()
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        general.Message("first", alice, options: Pinned);
        clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromMilliseconds(700));

        general.Message("second", alice, options: Pinned);

        using var rest = discord.CreateRestClient();
        var pins = await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct);
        Assert.Equal([Start.AddMinutes(5), Start], pins.Select(pin => pin.PinnedAt));
    }

    [Fact]
    public async Task Message_PinnedWithAnOldExplicitId_KeepsTheIdTimestampButPinsNow()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var oldId = IdAt(Now.AddDays(-15), 1);

        var message = general.Message("old", guild.Member("alice"), oldId, Pinned);

        using var rest = discord.CreateRestClient();
        var pin = Assert.Single(await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct));
        Assert.Equal(oldId, message);
        Assert.Equal(Now.AddDays(-15).ToUnixTimeMilliseconds(), pin.Message.CreatedAt.ToUnixTimeMilliseconds());
        Assert.Equal(Now, pin.PinnedAt);
    }

    [Fact]
    public async Task Message_Pinned251st_ThrowsAndCreatesNothingNorConsumesAnId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        for (var i = 0; i < FakeDiscordState.MaxPinsPerChannel; i++)
        {
            general.Message($"pinned {i}", alice, options: Pinned);
        }

        var before = general.Message("probe 1", alice);
        using var subscription = discord.State.SubscribeGateway();

        var exception = Assert.Throws<InvalidOperationException>(() => general.Message("one too many", alice, options: Pinned));
        var after = general.Message("probe 2", alice);

        Assert.Equal($"Channel {general.Id} already has 250 pinned messages.", exception.Message);
        Assert.Equal(before + 1, after);
        Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
        using var rest = discord.CreateRestClient();
        Assert.Equal(
            FakeDiscordState.MaxPinsPerChannel,
            (await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct)).Count
        );
        Assert.Equal(
            FakeDiscordState.MaxPinsPerChannel + 2,
            discord.State.ListMessages(StateCaller.Fixture, general.Id, 1000).Value.Length
        );
    }

    [Fact]
    public async Task Message_PinnedInAVoiceChannel_BehavesLikeATextChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.VoiceChannel("lobby");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        var message = lobby.Message("pin in voice chat", alice, options: Pinned);

        var changes = Drain(subscription);
        Assert.IsType<MessageCreated>(changes[0]);
        var pins = Assert.IsType<ChannelPinsUpdated>(changes[1]);
        Assert.Equal((guild.Id, lobby.Id), (pins.GuildId, pins.ChannelId));
        using var rest = discord.CreateRestClient();
        var pin = Assert.Single(await rest.GetChannelPinsAsync(lobby.Id, cancellationToken: Ct).ToListAsync(Ct));
        Assert.Equal((message, Now), (pin.Message.Id, pin.PinnedAt));
        Assert.Equal(Now, pins.LastPinTimestamp);
    }

    [Fact]
    public async Task Message_PinnedInADirectMessageChannel_PublishesWithoutAGuild()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var subscription = discord.State.SubscribeGateway();

        var message = dm.Message("keep", alice, options: Pinned);

        var changes = Drain(subscription);
        Assert.Equal(2, changes.Count);
        Assert.IsType<MessageCreated>(changes[0]);
        var pins = Assert.IsType<ChannelPinsUpdated>(changes[1]);
        Assert.Equal((null, dm.Id, Now), (pins.GuildId, pins.ChannelId, pins.LastPinTimestamp));
        using var rest = discord.CreateRestClient();
        Assert.Equal(message, Assert.Single(await rest.GetChannelPinsAsync(dm.Id, cancellationToken: Ct).ToListAsync(Ct)).Message.Id);
    }

    [Fact]
    public async Task Message_PinnedInAGroupDm_IsListedAndBotMayAuthorIt()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob], "friends");

        var fromAlice = group.Message("from alice", alice, options: Pinned);
        var fromBot = group.Message("from bot", discord.ApplicationId, options: Pinned);

        using var rest = discord.CreateRestClient();
        var pins = await rest.GetChannelPinsAsync(group.Id, cancellationToken: Ct).ToListAsync(Ct);
        Assert.Equal([fromBot, fromAlice], pins.Select(pin => pin.Message.Id));
    }

    [Fact]
    public async Task Message_PinnedByANonParticipantOfAPrivateChannel_ThrowsAndPinsNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var stranger = discord.Seed.User("stranger");
        var dm = discord.Seed.DMChannel(alice);
        using var subscription = discord.State.SubscribeGateway();

        Assert.Throws<InvalidOperationException>(() => dm.Message("intruder", stranger, options: Pinned));
        Assert.Throws<InvalidOperationException>(() => dm.Message("ghost", 424242, options: Pinned));

        Assert.Empty(Drain(subscription));
        Assert.Null(discord.State.FindChannel(dm.Id)?.LastPinTimestamp);
    }

    [Fact]
    public async Task Message_PinnedWithInvalidArguments_ThrowsLikeAnUnpinnedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var taken = general.Message("taken", alice);

        Assert.Throws<ArgumentNullException>(() => general.Message(null!, alice, options: Pinned));
        Assert.Throws<ArgumentOutOfRangeException>(() => general.Message("zero", alice, 0, Pinned));
        Assert.Throws<InvalidOperationException>(() => general.Message("duplicate", alice, taken, Pinned));
        Assert.Throws<InvalidOperationException>(() => general.Message("ghost", 424242, options: Pinned));
        Assert.Null(discord.State.FindChannel(general.Id)?.LastPinTimestamp);
    }

    [Fact]
    public async Task Message_PinnedAfterDispose_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => general.Message("late", alice, options: Pinned));
    }
}
