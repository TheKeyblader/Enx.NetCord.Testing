using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The stage instances of the state (M4-REST-07B, ADR 0022): the link with the stage event both ways, the facts and their order, what leaves
/// with the channel and what never closes a stage. The order of the facts and the links are hypotheses, to confirm with UR-240.
/// </summary>
public sealed class StageInstanceStateTests
{
    private sealed record Fixture(FakeDiscordState State, ulong GuildId, ulong UserId, ulong StageId);

    private static Fixture Create(ISnowflakeGenerator? ids = null)
    {
        var state = NewState(ids: ids);
        var (guild, _, user) = Seed(state);
        var stage = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildStageVoice, "stage"))
            .ValueOrThrow();
        return new Fixture(state, guild.Id, user.Id, stage.Id);
    }

    private static ulong Event(Fixture f, ulong? channelId = null, string name = "Town hall") =>
        f
            .State.CreateScheduledEvent(
                StateCaller.Fixture,
                f.GuildId,
                new ScheduledEventInput(name, GuildScheduledEventEntityType.StageInstance, Start.AddHours(1))
                {
                    ChannelId = channelId ?? f.StageId,
                    CreatorId = f.UserId,
                }
            )
            .ValueOrThrow()
            .Id;

    private static StateResult<ScheduledEventSnapshot> Update(Fixture f, ulong eventId, ScheduledEventUpdate update) =>
        f.State.UpdateScheduledEvent(StateCaller.Fixture, f.GuildId, eventId, update);

    private static ScheduledEventUpdate Status(GuildScheduledEventStatus status) => new() { Status = status };

    private static StageInstanceSnapshot Open(Fixture f, ulong? eventId = null, ulong? id = null) =>
        f
            .State.CreateStageInstance(
                StateCaller.Fixture,
                new StageInstanceInput(f.StageId, "Topic") { ScheduledEventId = eventId, Id = id }
            )
            .ValueOrThrow();

    private static StateFailureKind? Stage(Fixture f, ulong? channelId = null)
    {
        var result = f.State.GetStageInstance(StateCaller.Fixture, channelId ?? f.StageId);
        return result.TryGetValue(out _) ? null : result.Failure.Kind;
    }

    private static GuildScheduledEventStatus StatusOf(Fixture f, ulong eventId) =>
        f.State.GetScheduledEvent(StateCaller.Fixture, f.GuildId, eventId).ValueOrThrow().Status;

    [Fact]
    public void Start_StageEvent_OpensItsStageBeforeTheFactOfTheEvent()
    {
        var f = Create();
        var id = Event(f);
        using var subscription = f.State.SubscribeGateway();

        Update(f, id, Status(GuildScheduledEventStatus.Active)).ValueOrThrow();

        var changes = Drain(subscription);
        Assert.Equal([typeof(StageInstanceCreated), typeof(ScheduledEventUpdated)], changes.Select(change => change.GetType()));
        var stage = ((StageInstanceCreated)changes[0]).Stage;
        Assert.Equal(
            ("Town hall", StageInstancePrivacyLevel.GuildOnly, f.StageId, f.GuildId),
            (stage.Topic, stage.PrivacyLevel, stage.ChannelId, stage.GuildId)
        );
        Assert.Equal(id, stage.ScheduledEventId);
        // The fact of the event carries the entity of the moment (SE14).
        var read = ((ScheduledEventUpdated)changes[1]).Event;
        Assert.Equal((GuildScheduledEventStatus.Active, (ulong?)stage.Id), (read.Status, read.EntityId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndOfAnActiveStageEvent_ClosesItsStageFirst(bool delete)
    {
        var f = Create();
        var id = Event(f);
        Update(f, id, Status(GuildScheduledEventStatus.Active)).ValueOrThrow();
        var stageId = f.State.GetStageInstance(StateCaller.Fixture, f.StageId).ValueOrThrow().Id;
        using var subscription = f.State.SubscribeGateway();

        if (delete)
        {
            f.State.DeleteScheduledEvent(StateCaller.Fixture, f.GuildId, id).ValueOrThrow();
        }
        else
        {
            Update(f, id, Status(GuildScheduledEventStatus.Completed)).ValueOrThrow();
        }

        var changes = Drain(subscription);
        Assert.Equal(
            [typeof(StageInstanceDeleted), delete ? typeof(ScheduledEventDeleted) : typeof(ScheduledEventUpdated)],
            changes.Select(change => change.GetType())
        );
        // A deleted active event is told as it was, with the stage it takes with it; a completed one has none left (SE14).
        Assert.Equal(
            delete ? stageId : null,
            delete ? ((ScheduledEventDeleted)changes[1]).Event.EntityId : ((ScheduledEventUpdated)changes[1]).Event.EntityId
        );
        Assert.Equal(StateFailureKind.UnknownStageInstance, Stage(f));
    }

    [Fact]
    public void Create_NamingTheScheduledEventOfTheStage_StartsItAfterTheStageFact()
    {
        var f = Create();
        var id = Event(f);
        using var subscription = f.State.SubscribeGateway();

        var stage = Open(f, id);

        Assert.Equal(("Topic", (ulong?)id), (stage.Topic, stage.ScheduledEventId));
        var changes = Drain(subscription);
        Assert.Equal([typeof(StageInstanceCreated), typeof(ScheduledEventUpdated)], changes.Select(change => change.GetType()));
        Assert.Equal(stage.Id, ((ScheduledEventUpdated)changes[1]).Event.EntityId);
        Assert.Equal(GuildScheduledEventStatus.Active, StatusOf(f, id));
    }

    [Fact]
    public void Delete_StageOfAnEvent_CompletesTheEventAfterTheStageFact()
    {
        var f = Create();
        var id = Event(f);
        Open(f, id);
        using var subscription = f.State.SubscribeGateway();

        f.State.DeleteStageInstance(StateCaller.Fixture, f.StageId).ValueOrThrow();

        var changes = Drain(subscription);
        Assert.Equal([typeof(StageInstanceDeleted), typeof(ScheduledEventUpdated)], changes.Select(change => change.GetType()));
        Assert.Null(((ScheduledEventUpdated)changes[1]).Event.EntityId);
        Assert.Equal(GuildScheduledEventStatus.Completed, StatusOf(f, id));
    }

    [Fact]
    public void Writes_OfAStageWithoutAnEvent_PublishOneFactEachAndLeaveTheScheduledEventAlone()
    {
        var f = Create();
        var id = Event(f);
        using var subscription = f.State.SubscribeGateway();

        Open(f);
        // A modification that changes nothing is still published.
        f.State.UpdateStageInstance(StateCaller.Fixture, f.StageId, null, null).ValueOrThrow();
        f.State.DeleteStageInstance(StateCaller.Fixture, f.StageId).ValueOrThrow();

        // No voice state and no message: nothing but the three facts of the stage.
        Assert.Equal(
            [typeof(StageInstanceCreated), typeof(StageInstanceUpdated), typeof(StageInstanceDeleted)],
            Drain(subscription).Select(change => change.GetType())
        );
        Assert.Equal(GuildScheduledEventStatus.Scheduled, StatusOf(f, id));
    }

    [Fact]
    public void Start_StageEventWhoseChannelHasAnOpenStage_IsRefusedBeforeAnyWrite()
    {
        var f = Create();
        var id = Event(f);
        Open(f);
        using var subscription = f.State.SubscribeGateway();

        var result = Update(f, id, new ScheduledEventUpdate { Name = "Renamed", Status = GuildScheduledEventStatus.Active });

        Assert.False(result.TryGetValue(out _));
        Assert.Equal((StateFailureKind.StageCreationFailed, f.StageId), (result.Failure.Kind, result.Failure.ResourceId));
        Assert.Empty(Drain(subscription));
        var read = f.State.GetScheduledEvent(StateCaller.Fixture, f.GuildId, id).ValueOrThrow();
        Assert.Equal(("Town hall", GuildScheduledEventStatus.Scheduled), (read.Name, read.Status));
    }

    [Fact]
    public void Update_MovingAVoiceEventToAStageAndStartingIt_OpensTheStageOfArrival()
    {
        var f = Create();
        var voice = f
            .State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(f.GuildId, ChannelKind.GuildVoice, "lounge"))
            .ValueOrThrow();
        var id = f
            .State.CreateScheduledEvent(
                StateCaller.Fixture,
                f.GuildId,
                new ScheduledEventInput("Talk", GuildScheduledEventEntityType.Voice, Start.AddHours(1))
                {
                    ChannelId = voice.Id,
                    CreatorId = f.UserId,
                }
            )
            .ValueOrThrow()
            .Id;

        Update(
                f,
                id,
                new ScheduledEventUpdate
                {
                    EntityType = GuildScheduledEventEntityType.StageInstance,
                    ChannelId = Change<ulong?>.To(f.StageId),
                    Name = "Keynote",
                    Status = GuildScheduledEventStatus.Active,
                }
            )
            .ValueOrThrow();

        var stage = f.State.GetStageInstance(StateCaller.Fixture, f.StageId).ValueOrThrow();
        Assert.Equal(("Keynote", (ulong?)id), (stage.Topic, stage.ScheduledEventId));
    }

    [Fact]
    public void Start_VoiceEvent_OpensNothing()
    {
        var f = Create();
        var voice = f
            .State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(f.GuildId, ChannelKind.GuildVoice, "lounge"))
            .ValueOrThrow();
        var id = f
            .State.CreateScheduledEvent(
                StateCaller.Fixture,
                f.GuildId,
                new ScheduledEventInput("Talk", GuildScheduledEventEntityType.Voice, Start.AddHours(1))
                {
                    ChannelId = voice.Id,
                    CreatorId = f.UserId,
                }
            )
            .ValueOrThrow()
            .Id;
        using var subscription = f.State.SubscribeGateway();

        Update(f, id, Status(GuildScheduledEventStatus.Active)).ValueOrThrow();

        Assert.IsType<ScheduledEventUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal(StateFailureKind.UnknownStageInstance, Stage(f, voice.Id));
    }

    [Fact]
    public void Refusals_AndAnAssignedId_DoNotCallTheGeneratorNorWrite()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        var f = Create(generator);
        var id = Event(f);
        var other = Event(f);
        var calls = generator.Calls;

        Assert.False(
            f.State.CreateStageInstance(StateCaller.Fixture, new StageInstanceInput(f.StageId, "T") { ScheduledEventId = 1 })
                .TryGetValue(out _)
        );
        Assert.Throws<InvalidOperationException>(() => Open(f, id: other));
        Assert.Equal(calls, generator.Calls);
        Assert.Equal(StateFailureKind.UnknownStageInstance, Stage(f));
        Open(f);
        calls = generator.Calls;

        Assert.False(f.State.CreateStageInstance(StateCaller.Fixture, new StageInstanceInput(f.StageId, "T")).TryGetValue(out _));
        Assert.False(Update(f, id, Status(GuildScheduledEventStatus.Active)).TryGetValue(out _));

        Assert.Equal(calls, generator.Calls);
    }

    [Fact]
    public void Writes_WithAFailingGenerator_LeaveTheEventAndTheChannelUntouched()
    {
        var failing = false;
        var ids = new DefaultSnowflakeGenerator();
        var f = Create(new ScriptedGenerator(at => failing ? throw new InvalidOperationException("no more IDs") : ids.Next(at)));
        var id = Event(f);
        using var subscription = f.State.SubscribeGateway();
        failing = true;

        Assert.Throws<InvalidOperationException>(() =>
            Update(f, id, new ScheduledEventUpdate { Name = "Renamed", Status = GuildScheduledEventStatus.Active })
        );
        Assert.Throws<InvalidOperationException>(() => Open(f, id));

        Assert.Empty(Drain(subscription));
        Assert.Equal(StateFailureKind.UnknownStageInstance, Stage(f));
        var read = f.State.GetScheduledEvent(StateCaller.Fixture, f.GuildId, id).ValueOrThrow();
        Assert.Equal(("Town hall", GuildScheduledEventStatus.Scheduled), (read.Name, read.Status));
    }

    [Fact]
    public void DeleteChannel_PublishesEventsThenTheStageThenTheChannel_WithoutChangingAStatus()
    {
        var f = Create();
        var active = Event(f);
        var pending = Event(f, name: "Later");
        var stageId = Open(f, active).Id;
        f.State.JoinVoiceChannel(StateCaller.Fixture, f.StageId, f.UserId, default(VoiceSelfFlags)).ValueOrThrow();
        using var subscription = f.State.SubscribeGateway();

        f.State.DeleteChannel(StateCaller.Fixture, f.StageId).ValueOrThrow();

        var changes = Drain(subscription);
        Assert.Equal(
            [
                typeof(ScheduledEventDeleted),
                typeof(ScheduledEventDeleted),
                typeof(StageInstanceDeleted),
                typeof(ChannelDeleted),
                typeof(VoiceStateUpdated),
            ],
            changes.Select(change => change.GetType())
        );
        Assert.Equal(
            [(active, GuildScheduledEventStatus.Active, (ulong?)stageId), (pending, GuildScheduledEventStatus.Scheduled, null)],
            changes.OfType<ScheduledEventDeleted>().Select(change => (change.Event.Id, change.Event.Status, change.Event.EntityId))
        );
    }

    [Fact]
    public void Stage_OfAChannelThatEmpties_StaysOpen()
    {
        var f = Create();
        Open(f);

        f.State.JoinVoiceChannel(StateCaller.Fixture, f.StageId, f.UserId, default(VoiceSelfFlags)).ValueOrThrow();
        f.State.LeaveVoiceChannel(StateCaller.Fixture, f.StageId, f.UserId).ValueOrThrow();

        Assert.Null(Stage(f));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Facts_OfAStageTheBotDoesNotSee_AreStillPublishedUnlikeThoseOfItsEvent(bool hidden)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var stage = guild.StageChannel("stage");
        var alice = guild.Member("alice");
        if (hidden)
        {
            stage.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        }

        var id = stage.ScheduledEvent("Town hall", alice, DateTimeOffset.UnixEpoch.AddYears(100));
        using var subscription = discord.State.SubscribeGateway();

        guild.StartScheduledEvent(id);
        discord.State.UpdateStageInstance(StateCaller.Fixture, stage.Id, "Renamed", null).ValueOrThrow();
        stage.CloseStage();

        // SI8: the facts of a stage do not depend on what the bot sees of its channel.
        Assert.Equal(
            hidden
                ? [typeof(StageInstanceCreated), typeof(StageInstanceUpdated), typeof(StageInstanceDeleted)]
                :
                [
                    typeof(StageInstanceCreated),
                    typeof(ScheduledEventUpdated),
                    typeof(StageInstanceUpdated),
                    typeof(StageInstanceDeleted),
                    typeof(ScheduledEventUpdated),
                ],
            Drain(subscription).Select(change => change.GetType())
        );
    }

    [Fact]
    public async Task Projection_HoldsTheOpenStagesOfTheGuildByIdHiddenOnesIncluded()
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var (first, second, idle) = (guild.StageChannel("a"), guild.StageChannel("b"), guild.StageChannel("c"));
        first.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        discord.Seed.Guild("Other").StageChannel("elsewhere").OpenStage("Elsewhere");
        var later = second.OpenStage("Second", IdAt(Start, 900));
        var sooner = first.OpenStage("First", IdAt(Start, 800));

        var projection = discord.State.TakeProjection().BotGuilds.Single(g => g.Guild.Id == guild.Id);

        Assert.Equal([sooner, later], projection.StageInstances.Select(stage => stage.Id));
        Assert.DoesNotContain(projection.StageInstances, stage => stage.ChannelId == idle.Id);
    }
}
