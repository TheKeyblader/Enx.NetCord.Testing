using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Conformance.GuildFeatureShapes;

namespace Enx.NetCord.Testing.Conformance.Gateway;

/// <summary>
/// The scheduled event and stage events received by the real NetCord <see cref="GatewayClient"/>: the objects checked against the schemas of
/// the REST resources, which <c>events/gateway-events.mdx</c> refers to, and the user events against their table of fields. Which events a
/// change sends, in what order, and what <c>GUILD_CREATE</c> leaves out are hypotheses, to confirm with UR-239 (scheduled events) and
/// UR-240 (stages).
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ScheduledEventAndStageEventsConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static readonly DateTimeOffset Start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    [Parity("GUILD_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [Parity("GUILD_SCHEDULED_EVENT_DELETE")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_ADD")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_REMOVE")]
    [Parity("STAGE_INSTANCE_CREATE")]
    [Parity("STAGE_INSTANCE_UPDATE")]
    [Parity("STAGE_INSTANCE_DELETE")]
    public async Task EventsAndStages_EveryDispatch_HasTheDocumentedShape()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var start = DateTimeOffset.UnixEpoch.AddYears(100);
        guild.ScheduledEvent("Picnic", alice, "Paris", start, start.AddHours(1));
        var open = guild.StageChannel("open");
        open.OpenStage("Questions");
        var stage = guild.StageChannel("stage");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);

        var id = stage.ScheduledEvent("Town hall", alice, start);
        guild.SubscribeToScheduledEvent(id, alice);
        guild.UnsubscribeFromScheduledEvent(id, alice);
        guild.StartScheduledEvent(id);
        await client.Rest.ModifyStageInstanceAsync(stage.Id, static options => options.Topic = "Answers", cancellationToken: Ct);
        guild.EndScheduledEvent(id);
        guild.DeleteScheduledEvent(id);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        var frames = discord.Recorded.GatewayFrames.Where(static frame => frame.EventName is not (null or "READY")).ToArray();
        Assert.Equal(
            [
                "GUILD_CREATE",
                "GUILD_SCHEDULED_EVENT_CREATE",
                "GUILD_SCHEDULED_EVENT_USER_ADD",
                "GUILD_SCHEDULED_EVENT_USER_REMOVE",
                "STAGE_INSTANCE_CREATE",
                "GUILD_SCHEDULED_EVENT_UPDATE",
                "STAGE_INSTANCE_UPDATE",
                "STAGE_INSTANCE_DELETE",
                "GUILD_SCHEDULED_EVENT_UPDATE",
                "GUILD_SCHEDULED_EVENT_DELETE",
            ],
            frames.Select(static frame => frame.EventName)
        );

        var guildCreate = frames[0].Data!.Value;
        ThreadShape.Conforms(Assert.Single(guildCreate.GetProperty("stage_instances").EnumerateArray()), "StageInstanceResponse");
        ThreadShape.Conforms(
            Assert.Single(guildCreate.GetProperty("guild_scheduled_events").EnumerateArray()),
            "ExternalScheduledEventResponse"
        );
        foreach (var frame in frames[1..])
        {
            var data = frame.Data!.Value;
            switch (frame.EventName)
            {
                case "GUILD_SCHEDULED_EVENT_USER_ADD" or "GUILD_SCHEDULED_EVENT_USER_REMOVE":
                    Assert.Equal(["guild_scheduled_event_id", "user_id", "guild_id"], ThreadShape.Names(data));
                    break;
                case "STAGE_INSTANCE_CREATE" or "STAGE_INSTANCE_UPDATE" or "STAGE_INSTANCE_DELETE":
                    ThreadShape.Conforms(data, "StageInstanceResponse");
                    break;
                default:
                    ThreadShape.Conforms(data, "StageScheduledEventResponse");
                    break;
            }
        }
    }

    [Theory]
    [Parity("GUILD_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [Parity("GUILD_SCHEDULED_EVENT_DELETE")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_ADD")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_REMOVE")]
    [Parity("STAGE_INSTANCE_CREATE")]
    [Parity("STAGE_INSTANCE_DELETE")]
    [InlineData(GuildScheduledEventEntityType.External)]
    [InlineData(GuildScheduledEventEntityType.Voice)]
    [InlineData(GuildScheduledEventEntityType.StageInstance)]
    // A subscription sends no update of the event (SE15) and GUILD_CREATE lists no finished one (SE16, UR-239); the stage goes before its
    // event (SI6, UR-240).
    public async Task ScheduledEvent_OfTheBot_HasTheSameValuesByRestGatewayGuildCreateAndCache(GuildScheduledEventEntityType type)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var external = type == GuildScheduledEventEntityType.External;
        var stageEvent = type == GuildScheduledEventEntityType.StageInstance;
        ulong? channelId =
            external ? null
            : stageEvent ? guild.StageChannel("stage").Id
            : guild.VoiceChannel("lounge").Id;
        using var client = await StartAsync(discord);
        var events = new ConcurrentQueue<(string Kind, EventValues Values)>();
        var users = new ConcurrentQueue<(string Kind, ulong EventId, ulong UserId, ulong GuildId)>();
        var stages = new ConcurrentQueue<(string Kind, StageValues Values)>();
        client.GuildScheduledEventCreate += e => Enqueue(events, ("create", Values(e)));
        client.GuildScheduledEventUpdate += e => Enqueue(events, ("update", Values(e)));
        client.GuildScheduledEventDelete += e => Enqueue(events, ("delete", Values(e)));
        client.GuildScheduledEventUserAdd += e => Enqueue(users, ("add", e.GuildScheduledEventId, e.UserId, e.GuildId));
        client.GuildScheduledEventUserRemove += e => Enqueue(users, ("remove", e.GuildScheduledEventId, e.UserId, e.GuildId));
        client.StageInstanceCreate += s => Enqueue(stages, ("create", Values(s)));
        client.StageInstanceDelete += s => Enqueue(stages, ("delete", Values(s)));

        // Created by a request: the response, the dispatch, the read and a new session say the same.
        GuildScheduledEvent created = null!;
        var frames = await FramesOfAsync(discord, async () =>
            created = await client.Rest.CreateGuildScheduledEventAsync(
                guild.Id,
                new GuildScheduledEventProperties("Meetup", GuildScheduledEventPrivacyLevel.GuildOnly, Start.AddHours(1), type)
                {
                    ChannelId = channelId,
                    Metadata = external ? new("Paris") : null,
                    ScheduledEndTime = external ? Start.AddHours(2) : null,
                    Description = "Bring snacks.",
                },
                cancellationToken: Ct
            )
        );
        var createdWire = LastBody(discord);
        var createFrame = Assert.Single(frames);
        Assert.Equal("GUILD_SCHEDULED_EVENT_CREATE", createFrame.EventName);
        Same(createdWire, createFrame.Data!.Value);
        await AssertReadersAsync(created);

        // A subscription has its own events, and no update of the event.
        frames = await FramesOfAsync(discord, () => guild.SubscribeToScheduledEvent(created.Id, alice));
        Assert.Equal("GUILD_SCHEDULED_EVENT_USER_ADD", Assert.Single(frames).EventName);

        // Started: a stage event brings its stage instance first.
        GuildScheduledEvent active = null!;
        frames = await FramesOfAsync(discord, async () => active = await ModifyAsync(GuildScheduledEventStatus.Active));
        var activeWire = LastBody(discord);
        Assert.Equal(
            stageEvent ? ["STAGE_INSTANCE_CREATE", "GUILD_SCHEDULED_EVENT_UPDATE"] : ["GUILD_SCHEDULED_EVENT_UPDATE"],
            frames.Select(static frame => frame.EventName)
        );
        Same(activeWire, frames[^1].Data!.Value);
        ThreadShape.Conforms(frames[^1].Data!.Value, SchemaOf(type));
        await AssertReadersAsync(active);
        StageInstance? stage = null;
        if (stageEvent)
        {
            stage = await client.Rest.GetStageInstanceAsync(channelId!.Value, cancellationToken: Ct);
            var stageWire = LastBody(discord);
            Assert.Equal(stage.Id, active.EntityId);
            Same(stageWire, frames[0].Data!.Value);
            Assert.Equal(Values(stage), Values(client.Cache.Guilds[guild.Id].StageInstances[stage.Id]));
            var (data, cached) = await JoinAsync(discord, guild.Id);
            Same(stageWire, Assert.Single(data.GetProperty("stage_instances").EnumerateArray()));
            Assert.Equal(Values(stage), Values(cached.StageInstances[stage.Id]));
        }

        frames = await FramesOfAsync(discord, () => guild.UnsubscribeFromScheduledEvent(created.Id, alice));
        Assert.Equal("GUILD_SCHEDULED_EVENT_USER_REMOVE", Assert.Single(frames).EventName);

        // Completed: the stage closes first; the event stays in the cache but leaves a new session.
        GuildScheduledEvent completed = null!;
        frames = await FramesOfAsync(discord, async () => completed = await ModifyAsync(GuildScheduledEventStatus.Completed));
        var completedWire = LastBody(discord);
        Assert.Equal(
            stageEvent ? ["STAGE_INSTANCE_DELETE", "GUILD_SCHEDULED_EVENT_UPDATE"] : ["GUILD_SCHEDULED_EVENT_UPDATE"],
            frames.Select(static frame => frame.EventName)
        );
        Same(completedWire, frames[^1].Data!.Value);
        var cache = client.Cache.Guilds[guild.Id];
        Assert.Equal(Values(completed), Values(cache.ScheduledEvents[created.Id]));
        Assert.Empty(cache.StageInstances);
        var (over, lateCache) = await JoinAsync(discord, guild.Id);
        Assert.Empty(over.GetProperty("guild_scheduled_events").EnumerateArray());
        Assert.Empty(over.GetProperty("stage_instances").EnumerateArray());
        Assert.Empty(lateCache.ScheduledEvents);
        Assert.Empty(lateCache.StageInstances);

        frames = await FramesOfAsync(discord, () =>
            client.Rest.DeleteGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct)
        );
        var deleteFrame = Assert.Single(frames);
        Assert.Equal("GUILD_SCHEDULED_EVENT_DELETE", deleteFrame.EventName);
        Same(completedWire, deleteFrame.Data!.Value);
        Assert.Empty(client.Cache.Guilds[guild.Id].ScheduledEvents);

        // What NetCord gave to the handlers.
        Assert.Equal(
            [("create", Values(created)), ("update", Values(active)), ("update", Values(completed)), ("delete", Values(completed))],
            events
        );
        Assert.Equal([("add", created.Id, alice, guild.Id), ("remove", created.Id, alice, guild.Id)], users);
        Assert.Equal(stage is null ? [] : [("create", Values(stage)), ("delete", Values(stage))], stages);

        Task<GuildScheduledEvent> ModifyAsync(GuildScheduledEventStatus status) =>
            client.Rest.ModifyGuildScheduledEventAsync(guild.Id, created.Id, options => options.Status = status, cancellationToken: Ct);

        // The read, the cache of the connected client and the GUILD_CREATE and cache of a new one.
        async Task AssertReadersAsync(GuildScheduledEvent expected)
        {
            var read = await client.Rest.GetGuildScheduledEventAsync(guild.Id, expected.Id, cancellationToken: Ct);
            var readWire = LastBody(discord);
            var (data, cached) = await JoinAsync(discord, guild.Id);

            var values = Values(expected);
            Assert.Equal(values, Values(read));
            Assert.Equal(values, Values(client.Cache.Guilds[guild.Id].ScheduledEvents[expected.Id]));
            Assert.Equal(values, Values(cached.ScheduledEvents[expected.Id]));
            Same(readWire, Assert.Single(data.GetProperty("guild_scheduled_events").EnumerateArray()));
        }
    }

    [Theory]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [InlineData(GuildScheduledEventEntityType.External)]
    [InlineData(GuildScheduledEventEntityType.Voice)]
    [InlineData(GuildScheduledEventEntityType.StageInstance)]
    public async Task CanceledScheduledEvent_IsDispatchedWithTheShapeOfItsTypeAndKeptInTheCache(GuildScheduledEventEntityType type)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var id = type switch
        {
            GuildScheduledEventEntityType.External => guild.ScheduledEvent("Meetup", alice, "Paris", Start.AddHours(1), Start.AddHours(2)),
            GuildScheduledEventEntityType.Voice => guild.VoiceChannel("lounge").ScheduledEvent("Meetup", alice, Start.AddHours(1)),
            _ => guild.StageChannel("stage").ScheduledEvent("Meetup", alice, Start.AddHours(1)),
        };
        using var client = await StartAsync(discord);
        GuildScheduledEvent canceled = null!;

        var frames = await FramesOfAsync(discord, async () =>
            canceled = await client.Rest.ModifyGuildScheduledEventAsync(
                guild.Id,
                id,
                options => options.Status = GuildScheduledEventStatus.Canceled,
                cancellationToken: Ct
            )
        );

        var frame = Assert.Single(frames);
        Assert.Equal("GUILD_SCHEDULED_EVENT_UPDATE", frame.EventName);
        Same(LastBody(discord), frame.Data!.Value);
        ThreadShape.Conforms(frame.Data!.Value, SchemaOf(type));
        Assert.Equal(GuildScheduledEventStatus.Canceled, canceled.Status);
        Assert.Equal(Values(canceled), Values(client.Cache.Guilds[guild.Id].ScheduledEvents[id]));
    }

    [Fact]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    // One update at the start and one at the end of an external event, told by the next operation (SE12, UR-239).
    public async Task ExternalScheduledEvent_StartedThenCompletedByTheClock_IsDispatchedAsItIsRead()
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var id = guild.ScheduledEvent("Meetup", guild.Member("alice"), "Paris", Start.AddHours(1), Start.AddHours(2));
        using var client = await StartAsync(discord);

        foreach (var status in new[] { GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Completed })
        {
            clock.Advance(TimeSpan.FromHours(1));
            GuildScheduledEvent read = null!;

            var frames = await FramesOfAsync(discord, async () =>
                read = await client.Rest.GetGuildScheduledEventAsync(guild.Id, id, cancellationToken: Ct)
            );

            var frame = Assert.Single(frames);
            Assert.Equal("GUILD_SCHEDULED_EVENT_UPDATE", frame.EventName);
            Same(LastBody(discord), frame.Data!.Value);
            ThreadShape.Conforms(frame.Data!.Value, "ExternalScheduledEventResponse");
            Assert.Equal(status, read.Status);
            Assert.Equal(Values(read), Values(client.Cache.Guilds[guild.Id].ScheduledEvents[id]));
        }
    }

    [Theory]
    [Parity("GUILD_CREATE")]
    [Parity("STAGE_INSTANCE_CREATE")]
    [Parity("STAGE_INSTANCE_UPDATE")]
    [Parity("STAGE_INSTANCE_DELETE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageInstance_OfTheBot_HasTheSameValuesByRestGatewayGuildCreateAndCache(bool linked)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var channel = guild.StageChannel("stage");
        ulong? eventId = linked ? channel.ScheduledEvent("Town hall", guild.Member("alice"), Start.AddHours(1)) : null;
        using var client = await StartAsync(discord);
        var dispatched = new ConcurrentQueue<(string Kind, StageValues Values)>();
        client.StageInstanceCreate += s => Enqueue(dispatched, ("create", Values(s)));
        client.StageInstanceUpdate += s => Enqueue(dispatched, ("update", Values(s)));
        client.StageInstanceDelete += s => Enqueue(dispatched, ("delete", Values(s)));
        StageInstance created = null!;
        StageInstance modified = null!;

        var frames = await FramesOfAsync(discord, async () =>
            created = await client.Rest.CreateStageInstanceAsync(
                new StageInstanceProperties(channel.Id, "Questions") { GuildScheduledEventId = eventId },
                cancellationToken: Ct
            )
        );
        var createdWire = LastBody(discord);

        // The stage before the event it starts (SI6, UR-240).
        Assert.Equal(
            linked ? ["STAGE_INSTANCE_CREATE", "GUILD_SCHEDULED_EVENT_UPDATE"] : ["STAGE_INSTANCE_CREATE"],
            frames.Select(static frame => frame.EventName)
        );
        Same(createdWire, frames[0].Data!.Value);
        Assert.Equal(eventId is { } id ? ThreadShape.Id(id) : null, createdWire.GetProperty("guild_scheduled_event_id").GetString());
        await AssertEventUpdateAsync(frames);
        await AssertReadersAsync(created);

        frames = await FramesOfAsync(discord, async () =>
            modified = await client.Rest.ModifyStageInstanceAsync(channel.Id, options => options.Topic = "Answers", cancellationToken: Ct)
        );
        var modifiedWire = LastBody(discord);
        var update = Assert.Single(frames);
        Assert.Equal("STAGE_INSTANCE_UPDATE", update.EventName);
        Same(modifiedWire, update.Data!.Value);
        await AssertReadersAsync(modified);

        frames = await FramesOfAsync(discord, () => client.Rest.DeleteStageInstanceAsync(channel.Id, cancellationToken: Ct));
        Assert.Equal(
            linked ? ["STAGE_INSTANCE_DELETE", "GUILD_SCHEDULED_EVENT_UPDATE"] : ["STAGE_INSTANCE_DELETE"],
            frames.Select(static frame => frame.EventName)
        );
        Same(modifiedWire, frames[0].Data!.Value);
        await AssertEventUpdateAsync(frames);
        Assert.Empty(client.Cache.Guilds[guild.Id].StageInstances);
        var (over, _) = await JoinAsync(discord, guild.Id);
        Assert.Empty(over.GetProperty("stage_instances").EnumerateArray());
        Assert.Equal([("create", Values(created)), ("update", Values(modified)), ("delete", Values(modified))], dispatched);

        // The update of the event the stage starts or completes is the event as a read gives it.
        async Task AssertEventUpdateAsync(RecordedGatewayFrame[] stageFrames)
        {
            if (eventId is { } scheduled)
            {
                await client.Rest.GetGuildScheduledEventAsync(guild.Id, scheduled, cancellationToken: Ct);
                Same(LastBody(discord), stageFrames[1].Data!.Value);
            }
        }

        async Task AssertReadersAsync(StageInstance expected)
        {
            var read = await client.Rest.GetStageInstanceAsync(channel.Id, cancellationToken: Ct);
            var readWire = LastBody(discord);
            var (data, cached) = await JoinAsync(discord, guild.Id);

            var values = Values(expected);
            Assert.Equal(values, Values(read));
            Assert.Equal(values, Values(client.Cache.Guilds[guild.Id].StageInstances[expected.Id]));
            Assert.Equal(values, Values(cached.StageInstances[expected.Id]));
            Same(readWire, Assert.Single(data.GetProperty("stage_instances").EnumerateArray()));
        }
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        return client;
    }

    /// <summary>Opens a new session, returns its <c>GUILD_CREATE</c> and the guild its cache holds, then closes it.</summary>
    private static async Task<(JsonElement GuildCreate, Guild Cached)> JoinAsync(FakeDiscord discord, ulong guildId)
    {
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        using var late = await StartAsync(discord);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        var guildCreate = discord.Recorded.GatewayFrames.Skip(before).Single(static frame => frame.EventName == "GUILD_CREATE");
        var cached = late.Cache.Guilds[guildId];
        await late.CloseAsync(cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        return (guildCreate.Data!.Value, cached);
    }
}
