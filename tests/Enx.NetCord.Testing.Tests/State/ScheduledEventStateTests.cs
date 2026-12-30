using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The scheduled events of the state (M4-REST-07A, ADR 0022): the facts published, the deadline pass and its index, the subscriptions and the
/// deletion with a channel. The facts and their order are hypotheses, to confirm with UR-239.
/// </summary>
public sealed class ScheduledEventStateTests
{
    private static ScheduledEventInput External(ulong creator, double startHours = 1, double endHours = 2) =>
        new("Meetup", GuildScheduledEventEntityType.External, Start.AddHours(startHours))
        {
            EndsAt = Start.AddHours(endHours),
            Location = "Paris",
            CreatorId = creator,
        };

    private static ulong Create(FakeDiscordState state, ulong guildId, ScheduledEventInput input) =>
        state.CreateScheduledEvent(StateCaller.Fixture, guildId, input).ValueOrThrow().Id;

    private static ScheduledEventUpdate Status(GuildScheduledEventStatus status) => new() { Status = status };

    [Fact]
    public void Writes_PublishOneFactEachAndNothingForARefusalOrARepeatedSubscription()
    {
        var state = NewState();
        var (guild, _, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        var id = Create(state, guild.Id, External(user.Id));
        Assert.True(state.AddScheduledEventUser(StateCaller.Fixture, guild.Id, id, user.Id).ValueOrThrow());
        Assert.False(state.AddScheduledEventUser(StateCaller.Fixture, guild.Id, id, user.Id).ValueOrThrow());
        Assert.True(state.RemoveScheduledEventUser(StateCaller.Fixture, guild.Id, id, user.Id).ValueOrThrow());
        Assert.False(state.RemoveScheduledEventUser(StateCaller.Fixture, guild.Id, id, user.Id).ValueOrThrow());
        state.UpdateScheduledEvent(StateCaller.Fixture, guild.Id, id, new ScheduledEventUpdate()).ValueOrThrow();
        Assert.False(
            state.UpdateScheduledEvent(StateCaller.Fixture, guild.Id, id, Status(GuildScheduledEventStatus.Completed)).TryGetValue(out _)
        );
        state.DeleteScheduledEvent(StateCaller.Fixture, guild.Id, id).ValueOrThrow();

        Assert.Collection(
            Drain(subscription),
            change => Assert.Equal(id, Assert.IsType<ScheduledEventCreated>(change).Event.Id),
            change => Assert.Equal((id, user.Id), Added(change)),
            change => Assert.Equal(user.Id, Assert.IsType<ScheduledEventUserRemoved>(change).UserId),
            // A modification that changes nothing is still published.
            change => Assert.IsType<ScheduledEventUpdated>(change),
            change => Assert.IsType<ScheduledEventDeleted>(change)
        );

        static (ulong, ulong) Added(StateChange change)
        {
            var added = Assert.IsType<ScheduledEventUserAdded>(change);
            return (added.EventId, added.UserId);
        }
    }

    [Fact]
    public void DueIndex_HoldsThePendingDueInstantOfEachExternalEventOnly()
    {
        var state = NewState();
        var (guild, _, user) = Seed(state);
        var voice = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildVoice, "lounge"))
            .ValueOrThrow();
        var later = Create(state, guild.Id, External(user.Id, 3, 4));
        var sooner = Create(state, guild.Id, External(user.Id, 1, 5));
        Create(
            state,
            guild.Id,
            new ScheduledEventInput("Talk", GuildScheduledEventEntityType.Voice, Start.AddHours(1))
            {
                ChannelId = voice.Id,
                CreatorId = user.Id,
            }
        );

        Assert.Equal([(Start.AddHours(1), sooner), (Start.AddHours(3), later)], state.FindDueScheduledEvents());

        // Active, it waits for its end; finished or deleted, for nothing.
        state.UpdateScheduledEvent(StateCaller.Fixture, guild.Id, sooner, Status(GuildScheduledEventStatus.Active)).ValueOrThrow();
        Assert.Equal([(Start.AddHours(3), later), (Start.AddHours(5), sooner)], state.FindDueScheduledEvents());
        state.UpdateScheduledEvent(StateCaller.Fixture, guild.Id, sooner, Status(GuildScheduledEventStatus.Completed)).ValueOrThrow();
        state
            .UpdateScheduledEvent(StateCaller.Fixture, guild.Id, later, new ScheduledEventUpdate { StartsAt = Start.AddHours(2) })
            .ValueOrThrow();
        Assert.Equal([(Start.AddHours(2), later)], state.FindDueScheduledEvents());
        state.DeleteScheduledEvent(StateCaller.Fixture, guild.Id, later).ValueOrThrow();
        Assert.Empty(state.FindDueScheduledEvents());
    }

    [Fact]
    public void Operations_WithoutAPendingExternalEvent_DoNotReadTheClock()
    {
        var clock = new CountingTimeProvider(Start);
        var state = NewState(clock);
        var (guild, _, user) = Seed(state);
        var id = Create(state, guild.Id, External(user.Id));
        state.UpdateScheduledEvent(StateCaller.Fixture, guild.Id, id, Status(GuildScheduledEventStatus.Canceled)).ValueOrThrow();
        var reads = clock.Reads;

        state.GetScheduledEvent(StateCaller.Fixture, guild.Id, id).ValueOrThrow();
        state.ListScheduledEvents(StateCaller.Fixture, guild.Id).ValueOrThrow();
        state.GetGuild(StateCaller.Fixture, guild.Id).ValueOrThrow();

        Assert.Equal(reads, clock.Reads);
    }

    [Fact]
    public void Operations_WithAPendingExternalEvent_ReadTheClockOnce()
    {
        var clock = new CountingTimeProvider(Start);
        var state = NewState(clock);
        var (guild, _, user) = Seed(state);
        var id = Create(state, guild.Id, External(user.Id));
        var reads = clock.Reads;

        state.GetScheduledEvent(StateCaller.Fixture, guild.Id, id).ValueOrThrow();

        Assert.Equal(reads + 1, clock.Reads);
    }

    [Fact]
    public async Task DeadlinePass_EndsPollsThenStartsEventsThenArchivesThreads()
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = general.Thread("talk", alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 });
        var poll = new PollInput("Q", [new PollAnswerInput("A", null)], 1, false, 1);
        discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, alice, string.Empty, Poll: poll))
            .ValueOrThrow();
        // Both are due after the poll and the thread: the order is that of the passes, not of the instants.
        var id = guild.ScheduledEvent("Meetup", alice, "Paris", Start.AddHours(2), Start.AddHours(3));
        using var subscription = discord.State.SubscribeGateway();
        clock.Advance(TimeSpan.FromDays(1));

        // A new Gateway session runs every pass on the guilds of the bot.
        discord.State.TakeProjection();

        var changes = Drain(subscription);
        Assert.Collection(
            changes,
            change => Assert.IsType<MessageEdited>(change),
            change => Assert.IsType<MessageCreated>(change),
            change => Assert.Equal(GuildScheduledEventStatus.Active, Assert.IsType<ScheduledEventUpdated>(change).Event.Status),
            change => Assert.Equal((id, GuildScheduledEventStatus.Completed), Updated(change)),
            change => Assert.Equal(thread.Id, Assert.IsType<ThreadUpdated>(change).Thread.Id)
        );

        static (ulong, GuildScheduledEventStatus) Updated(StateChange change)
        {
            var updated = Assert.IsType<ScheduledEventUpdated>(change).Event;
            return (updated.Id, updated.Status);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Writes_EventOfAChannelTheBotDoesNotSee_PublishNoEventFact(bool hidden)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var voice = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        if (hidden)
        {
            voice.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        }

        var start = DateTimeOffset.UnixEpoch.AddYears(100);
        using var subscription = discord.State.SubscribeGateway();

        // The counterpart, an external event, is seen by every member and told of.
        ulong Schedule() =>
            hidden ? voice.ScheduledEvent("Talk", alice, start) : guild.ScheduledEvent("Meetup", alice, "Paris", start, start.AddHours(1));

        var id = Schedule();
        discord.State.UpdateScheduledEvent(StateCaller.Fixture, guild.Id, id, new ScheduledEventUpdate { Name = "Renamed" }).ValueOrThrow();
        guild.SubscribeToScheduledEvent(id, alice);
        guild.UnsubscribeFromScheduledEvent(id, alice);
        guild.DeleteScheduledEvent(id);
        // A second one goes with its channel, in the commit that judges what the bot sees.
        var left = Schedule();
        discord.State.DeleteChannel(StateCaller.Fixture, voice.Id).ValueOrThrow();

        var changes = Drain(subscription);
        var facts = changes
            .Select(change => change.GetType())
            .Where(type => type.Name.StartsWith("ScheduledEvent", StringComparison.Ordinal))
            .ToList();
        Assert.Single(changes.OfType<ChannelDeleted>());
        if (hidden)
        {
            Assert.Empty(facts);
            Assert.Empty(discord.State.ListScheduledEvents(StateCaller.Fixture, guild.Id).ValueOrThrow());
        }
        else
        {
            Assert.Equal(
                [
                    typeof(ScheduledEventCreated),
                    typeof(ScheduledEventUpdated),
                    typeof(ScheduledEventUserAdded),
                    typeof(ScheduledEventUserRemoved),
                    typeof(ScheduledEventDeleted),
                    typeof(ScheduledEventCreated),
                ],
                facts
            );
            // An external event outlives the channel.
            Assert.Equal(left, Assert.Single(discord.State.ListScheduledEvents(StateCaller.Fixture, guild.Id).ValueOrThrow()).Id);
        }
    }

    [Fact]
    public async Task DeleteChannel_PublishesTheDeletionOfItsEventsBeforeThatOfTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        var first = voice.ScheduledEvent("a", alice, DateTimeOffset.UnixEpoch.AddYears(100));
        var second = voice.ScheduledEvent("b", alice, DateTimeOffset.UnixEpoch.AddYears(100));
        guild.CancelScheduledEvent(second);
        using var subscription = discord.State.SubscribeGateway();

        discord.State.DeleteChannel(StateCaller.Fixture, voice.Id).ValueOrThrow();

        var changes = Drain(subscription);
        Assert.Equal([first, second], changes.OfType<ScheduledEventDeleted>().Select(change => change.Event.Id));
        // No status changes on the way out.
        Assert.Empty(changes.OfType<ScheduledEventUpdated>());
        Assert.IsType<ChannelDeleted>(changes[^1]);
        Assert.Empty(discord.State.ListScheduledEvents(StateCaller.Fixture, guild.Id).ValueOrThrow());
    }
}
