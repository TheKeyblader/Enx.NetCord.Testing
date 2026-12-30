using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Pins.PinsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>Pin</c> on the seeded channel handles (M1-06B, amendment 04F of ADR 0004): a pin by a user other than the bot, read back through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class SeedPinTests
{
    private static readonly DateTimeOffset Now = VirtualTimeProvider.DefaultNow;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pin_ByAnotherUser_CreatesTheSystemMessageAuthoredByThatUserAndIsIdempotent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var rules = general.Message("rules", alice);
        using var rest = discord.CreateRestClient();

        general.Pin(rules, guild.OwnerId);
        general.Pin(rules, guild.OwnerId);

        Assert.Empty(discord.Recorded.Requests);
        Assert.True((await rest.GetMessageAsync(general.Id, rules, cancellationToken: Ct)).IsPinned);
        var messages = await rest.GetMessagesAsync(general.Id).ToListAsync(Ct);
        var system = Assert.Single(messages, message => message.Type == MessageType.MessagePinned);
        Assert.Equal(guild.OwnerId, system.Author.Id);
        Assert.Equal(rules, system.MessageReference?.MessageId);
        Assert.Equal(2, messages.Count);
        Assert.Equal(system.Id, discord.State.FindChannel(general.Id)?.LastMessageId);
    }

    [Fact]
    public async Task Pin_ByAnotherUser_PublishesMessageEditedThenChannelPinsUpdatedThenMessageCreated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var rules = general.Message("rules", alice);
        using var subscription = discord.State.SubscribeGateway();

        general.Pin(rules, alice);

        var facts = Drain(subscription);
        Assert.Equal(4, facts.Count);
        var edited = Assert.IsType<MessageEdited>(facts[0]);
        var pins = Assert.IsType<ChannelPinsUpdated>(facts[1]);
        var created = Assert.IsType<MessageCreated>(facts[2]);
        Assert.Equal((rules, true), (edited.Message.Id, edited.Message.Pinned));
        Assert.Equal((guild.Id, general.Id, Now), (pins.GuildId, pins.ChannelId, pins.LastPinTimestamp));
        Assert.Equal((6, alice, rules), (created.Message.Type, created.Message.AuthorId, created.Message.Reference?.MessageId));
        Assert.True(edited.Number < pins.Number && pins.Number < created.Number);
        Assert.Equal(AuditLogAction.MessagePin, Assert.IsType<AuditLogEntryCreated>(facts[3]).Entry.Action);
    }

    [Fact]
    public async Task Pin_SecondCall_PublishesNothingAndAllocatesNoId()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var rules = general.Message("rules", alice);
        general.Pin(rules, alice);
        using var subscription = discord.State.SubscribeGateway();
        var calls = generator.Calls;

        general.Pin(rules, guild.OwnerId);

        Assert.Equal(calls, generator.Calls);
        Assert.Empty(Drain(subscription));
        Assert.Equal(2, MessageCount(discord, general.Id));
    }

    private static int MessageCount(FakeDiscord discord, ulong channelId) =>
        discord.State.ListMessages(StateCaller.Fixture, channelId, limit: 100).Value.Length;

    [Fact]
    public async Task Pin_SeededPinThenPinThenRestPin_GivesStrictlyIncreasingPinTimes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = general.Message("first", alice, options: Pinned);
        var second = general.Message("second", alice);
        var third = general.Message("third", alice);
        using var rest = discord.CreateRestClient();

        general.Pin(second, alice);
        await rest.PinMessageAsync(general.Id, third, cancellationToken: Ct);

        var pins = await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct);
        Assert.Equal([third, second, first], pins.Select(pin => pin.Message.Id));
        Assert.Equal([Now.AddSeconds(2), Now.AddSeconds(1), Now], pins.Select(pin => pin.PinnedAt));
    }

    [Fact]
    public async Task Pin_ByTheBotItself_GivesTheSameResultAsTheRouteWithAnEmptyJournal()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var seeded = general.Message("a", alice);
        var routed = general.Message("b", alice);
        using var rest = discord.CreateRestClient();

        general.Pin(seeded, discord.ApplicationId);
        var journalAfterSeed = discord.Recorded.Requests.Count;
        await rest.PinMessageAsync(general.Id, routed, cancellationToken: Ct);

        Assert.Equal(0, journalAfterSeed);
        var systems = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct))
            .Where(message => message.Type == MessageType.MessagePinned)
            .ToList();
        Assert.Equal(2, systems.Count);
        Assert.All(systems, system => Assert.Equal(discord.ApplicationId, system.Author.Id));
    }

    [Fact]
    public async Task Pin_ByAUserWhoIsNotAMemberOfTheGuild_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var rules = general.Message("rules", guild.Member("alice"));
        var stranger = discord.Seed.User("stranger");

        general.Pin(rules, stranger);

        var system = Assert.Single((await discord.CreateRestClient().GetMessagesAsync(general.Id).ToListAsync(Ct)), message =>
            message.Type == MessageType.MessagePinned
        );
        Assert.Equal(stranger, system.Author.Id);
    }

    [Fact]
    public async Task Pin_VoiceAndStageChatAndAnnouncementChannel_WorksOnEachHandle()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("voice");
        var stage = guild.StageChannel("stage");
        var news = guild.AnnouncementChannel("news");
        var voiceMessage = voice.Message("v", alice);
        var stageMessage = stage.Message("s", alice);
        var newsMessage = news.Message("n", alice);

        voice.Pin(voiceMessage, alice);
        stage.Pin(stageMessage, alice);
        news.Pin(newsMessage, alice);

        Assert.True(discord.State.FindMessage(voice.Id, voiceMessage)!.Pinned);
        Assert.True(discord.State.FindMessage(stage.Id, stageMessage)!.Pinned);
        Assert.True(discord.State.FindMessage(news.Id, newsMessage)!.Pinned);
        foreach (var channel in new[] { voice.Id, stage.Id, news.Id })
        {
            Assert.Equal(2, MessageCount(discord, channel));
        }
    }

    [Fact]
    public async Task Pin_InADmByTheBotOrARecipient_CreatesTheSystemMessage()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var hello = dm.Message("hello", alice);
        var reply = dm.Message("reply", discord.ApplicationId);
        using var rest = discord.CreateRestClient();

        dm.Pin(hello, alice);
        dm.Pin(reply, discord.ApplicationId);

        Assert.Empty(discord.Recorded.Requests);
        var messages = await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct);
        var systems = messages
            .Where(message => message.Type == MessageType.MessagePinned)
            .Select(message => message.Author.Id)
            .Order()
            .ToList();
        Assert.Equal(new[] { discord.ApplicationId, alice }.Order(), systems);
    }

    [Fact]
    public async Task Pin_InAGroupDmByAnotherRecipient_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob], "Raid");
        var hello = group.Message("hello", alice);

        group.Pin(hello, bob);

        Assert.True(discord.State.FindMessage(group.Id, hello)!.Pinned);
    }

    [Fact]
    public async Task Pin_InADmByANonParticipant_ThrowsAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var mallory = discord.Seed.User("mallory");
        var dm = discord.Seed.DMChannel(alice);
        var hello = dm.Message("hello", alice);
        using var subscription = discord.State.SubscribeGateway();

        var refused = Assert.Throws<InvalidOperationException>(() => dm.Pin(hello, mallory));

        Assert.Contains("participant", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Drain(subscription));
        Assert.False(discord.State.FindMessage(dm.Id, hello)!.Pinned);
    }

    [Fact]
    public async Task Pin_UnknownMessageUnknownUserOrMessageOfAnotherChannel_ThrowsAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        var alice = guild.Member("alice");
        var rules = general.Message("rules", alice);
        var elsewhere = other.Message("elsewhere", alice);
        using var subscription = discord.State.SubscribeGateway();

        var unknownMessage = Assert.Throws<InvalidOperationException>(() => general.Pin(424242, alice));
        Assert.Contains("424242", unknownMessage.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => general.Pin(elsewhere, alice));
        var unknownUser = Assert.Throws<InvalidOperationException>(() => general.Pin(rules, 515151));
        Assert.Contains("515151", unknownUser.Message, StringComparison.Ordinal);

        Assert.Empty(Drain(subscription));
        Assert.False(discord.State.FindMessage(general.Id, rules)!.Pinned);
        Assert.False(discord.State.FindMessage(other.Id, elsewhere)!.Pinned);
    }

    [Fact]
    public async Task Pin_SystemMessage_ThrowsWithADedicatedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        general.Pin(general.Message("rules", alice), alice);
        var system = discord.State.FindChannel(general.Id)!.LastMessageId!.Value;

        var refused = Assert.Throws<InvalidOperationException>(() => general.Pin(system, alice));

        Assert.Contains("system message", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pin_The251stPin_ThrowsButAnAlreadyPinnedMessageStaysIdempotent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var pinned = general.Message("pinned", alice, options: Pinned);
        for (var i = 1; i < FakeDiscordState.MaxPinsPerChannel; i++)
        {
            general.Message("p", alice, options: Pinned);
        }

        var extra = general.Message("extra", alice);
        using var subscription = discord.State.SubscribeGateway();

        var refused = Assert.Throws<InvalidOperationException>(() => general.Pin(extra, alice));
        general.Pin(pinned, alice);

        Assert.Contains("250", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Drain(subscription));
        Assert.False(discord.State.FindMessage(general.Id, extra)!.Pinned);
    }

    [Fact]
    public async Task Pin_DisposedFake_ThrowsObjectDisposedException()
    {
        var disposed = FakeDiscord.Create();
        var guild = disposed.Seed.Guild("Gone");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("x", alice);
        await disposed.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => general.Pin(message, alice));
    }
}
