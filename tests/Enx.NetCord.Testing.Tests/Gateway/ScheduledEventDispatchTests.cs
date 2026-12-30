using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M4-REST-07D (ADR 0022, § 8): the scheduled events of the state translated into <c>GUILD_SCHEDULED_EVENT_*</c>, received by the real NetCord
/// <see cref="GatewayClient"/>. The objects, the fields and the intent are documented; the absence of <c>user_count</c>, the events of a
/// deadline and those of a deleted channel are hypotheses, to confirm with UR-239.
/// </summary>
public sealed class ScheduledEventDispatchTests
{
    private const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents;

    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] UserFields = ["guild_scheduled_event_id", "user_id", "guild_id"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDiscord Create(FakeTimeProvider? clock = null) =>
        FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock ?? new FakeTimeProvider(Start) });

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null)];
    }

    private static Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture) => FramesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    private static string[] Events(IEnumerable<RecordedGatewayFrame> frames) => [.. frames.Select(frame => frame.EventName!)];

    private static ConcurrentQueue<(string Event, GuildScheduledEvent Item)> RecordEvents(GatewayClient client)
    {
        var events = new ConcurrentQueue<(string, GuildScheduledEvent)>();
        client.GuildScheduledEventCreate += item => Add("create", item);
        client.GuildScheduledEventUpdate += item => Add("update", item);
        client.GuildScheduledEventDelete += item => Add("delete", item);
        return events;

        ValueTask Add(string name, GuildScheduledEvent item)
        {
            events.Enqueue((name, item));
            return default;
        }
    }

    // ----- The event ------------------------------------------------------------------------

    [Fact]
    [Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [Parity("GUILD_SCHEDULED_EVENT_DELETE")]
    public async Task RestLifecycle_NetCordReadsEachEventAndItsCacheFollows()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);
        var events = RecordEvents(client);

        var created = await client.Rest.CreateGuildScheduledEventAsync(
            guild.Id,
            new GuildScheduledEventProperties(
                "Picnic",
                GuildScheduledEventPrivacyLevel.GuildOnly,
                Start.AddHours(1),
                GuildScheduledEventEntityType.External
            )
            {
                Metadata = new GuildScheduledEventMetadataProperties("Paris"),
                ScheduledEndTime = Start.AddHours(2),
            },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("Picnic", client.Cache.Guilds[guild.Id].ScheduledEvents[created.Id].Name);

        await client.Rest.ModifyGuildScheduledEventAsync(guild.Id, created.Id, options => options.Name = "Dinner", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("Dinner", client.Cache.Guilds[guild.Id].ScheduledEvents[created.Id].Name);

        await client.Rest.DeleteGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(client.Cache.Guilds[guild.Id].ScheduledEvents);

        Assert.Equal([("create", "Picnic"), ("update", "Dinner"), ("delete", "Dinner")], events.Select(e => (e.Event, e.Item.Name)));
        Assert.All(events, e =>
        {
            Assert.Equal((created.Id, guild.Id, (ulong?)null), (e.Item.Id, e.Item.GuildId, e.Item.ChannelId));
            Assert.Equal((GuildScheduledEventEntityType.External, "Paris"), (e.Item.EntityType, e.Item.Location));
            Assert.Equal((Start.AddHours(1), Start.AddHours(2)), (e.Item.ScheduledStartTime, e.Item.ScheduledEndTime));
            Assert.Equal(GuildScheduledEventStatus.Scheduled, e.Item.Status);
            Assert.Equal(discord.ApplicationId, e.Item.Creator!.Id);
        });
    }

    [Fact]
    [Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [Parity("GUILD_SCHEDULED_EVENT_DELETE")]
    public async Task Event_RawShape_IsTheObjectOfTheRouteWithoutUserCount()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);

        ulong id = 0;
        var frames = await FramesOfAsync(discord, () =>
        {
            id = voice.ScheduledEvent("Games", alice, Start.AddHours(1), description: "Bring dice.");
            guild.SubscribeToScheduledEvent(id, alice);
            guild.StartScheduledEvent(id);
        });
        await client.Rest.GetGuildScheduledEventAsync(guild.Id, id, cancellationToken: Ct);
        var route = discord.Recorded.Requests[^1].ResponseBody!.Value;
        var deleted = Assert.Single(await FramesOfAsync(discord, () => guild.DeleteScheduledEvent(id)));

        Assert.Equal(["GUILD_SCHEDULED_EVENT_CREATE", "GUILD_SCHEDULED_EVENT_USER_ADD", "GUILD_SCHEDULED_EVENT_UPDATE"], Events(frames));

        // Hypothesis (UR-239): user_count is written only for a request that asks for it, even once a user is interested.
        var created = frames[0].Data!.Value;
        Assert.False(created.TryGetProperty("user_count", out _));
        Assert.Equal(Names(route), Names(created));
        Assert.Equal(Id(alice), created.GetProperty("creator").GetProperty("id").GetString());
        Assert.Equal(Id(voice.Id), created.GetProperty("channel_id").GetString());
        Assert.Equal((1, 2), (created.GetProperty("status").GetInt32(), created.GetProperty("entity_type").GetInt32()));
        Assert.All(["entity_id", "entity_metadata", "scheduled_end_time", "image", "recurrence_rule"], name =>
            Assert.Equal(JsonValueKind.Null, created.GetProperty(name).ValueKind)
        );
        Assert.Empty(created.GetProperty("guild_scheduled_event_exceptions").EnumerateArray()); // NetCord does not expose it

        // The update is the event after the change, the deletion the event as it was.
        Assert.True(JsonElement.DeepEquals(route, frames[2].Data!.Value));
        Assert.Equal("GUILD_SCHEDULED_EVENT_DELETE", deleted.EventName);
        Assert.True(JsonElement.DeepEquals(route, deleted.Data!.Value));
    }

    [Fact, Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    public async Task Status_StartEndAndCancel_AreUpdatesAndTheCacheKeepsAFinishedEvent()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        var run = voice.ScheduledEvent("run", alice, Start.AddHours(1));
        var dropped = voice.ScheduledEvent("dropped", alice, Start.AddHours(1));
        using var client = await StartAsync(discord);
        var events = RecordEvents(client);

        var frames = await FramesOfAsync(discord, () =>
        {
            guild.StartScheduledEvent(run);
            guild.EndScheduledEvent(run);
            guild.CancelScheduledEvent(dropped);
        });

        Assert.All(frames, frame => Assert.Equal("GUILD_SCHEDULED_EVENT_UPDATE", frame.EventName));
        Assert.Equal(
            [
                (run, GuildScheduledEventStatus.Active),
                (run, GuildScheduledEventStatus.Completed),
                (dropped, GuildScheduledEventStatus.Canceled),
            ],
            events.Select(e => (e.Item.Id, e.Item.Status))
        );

        // NetCord removes an event from its cache on the deletion only.
        var cached = client.Cache.Guilds[guild.Id].ScheduledEvents;
        Assert.Equal(GuildScheduledEventStatus.Completed, cached[run].Status);
        Assert.Equal(GuildScheduledEventStatus.Canceled, cached[dropped].Status);
    }

    [Fact, Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    public async Task Deadline_ExternalEvent_IsToldByTheNextOperation()
    {
        // Hypothesis, UR-239: an external event starts and completes at its scheduled times.
        var clock = new FakeTimeProvider(Start);
        await using var discord = Create(clock);
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var id = guild.ScheduledEvent("Picnic", alice, "Paris", Start.AddHours(1), Start.AddHours(2));
        using var client = await StartAsync(discord);
        var events = RecordEvents(client);

        Task<RecordedGatewayFrame[]> ReadAsync() =>
            FramesOfAsync(discord, () => client.Rest.GetGuildScheduledEventAsync(guild.Id, id, cancellationToken: Ct));

        clock.Advance(TimeSpan.FromMinutes(61));
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(events); // lazy: the clock alone announces nothing

        Assert.Equal(["GUILD_SCHEDULED_EVENT_UPDATE"], Events(await ReadAsync()));
        Assert.Equal(GuildScheduledEventStatus.Active, client.Cache.Guilds[guild.Id].ScheduledEvents[id].Status);

        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(["GUILD_SCHEDULED_EVENT_UPDATE"], Events(await ReadAsync()));
        Assert.Empty(await ReadAsync());
        Assert.Equal([GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Completed], events.Select(e => e.Item.Status));
    }

    [Fact, Parity("GUILD_SCHEDULED_EVENT_UPDATE"), Parity("GUILD_CREATE")]
    public async Task Start_AfterADeadline_TellsTheConnectedSessionOnly()
    {
        // The projection of a new session runs the due deadlines first: they are part of what it starts from.
        var clock = new FakeTimeProvider(Start);
        await using var discord = Create(clock);
        var guild = discord.Seed.Guild("Test");
        var id = guild.ScheduledEvent("Picnic", guild.Member("alice"), "Paris", Start.AddHours(1), Start.AddHours(2));
        using var connected = await StartAsync(discord);
        clock.Advance(TimeSpan.FromMinutes(61));

        GatewayClient late = null!;
        var frames = await FramesOfAsync(discord, async () => late = await StartAsync(discord));

        using (late)
        {
            Assert.Equal(["GUILD_SCHEDULED_EVENT_UPDATE"], Events(frames.Where(frame => frame.SessionId == connected.SessionId)));
            Assert.Equal(["READY", "GUILD_CREATE"], Events(frames.Where(frame => frame.SessionId == late.SessionId)));
            Assert.Equal(GuildScheduledEventStatus.Active, late.Cache.Guilds[guild.Id].ScheduledEvents[id].Status);
        }
    }

    [Fact, Parity("GUILD_SCHEDULED_EVENT_DELETE"), Parity("CHANNEL_DELETE")]
    public async Task DeleteChannel_WithEvents_DeletesThemFirstInOrder()
    {
        // Hypothesis, UR-239: the events go with their channel, the finished ones too.
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        var first = voice.ScheduledEvent("first", alice, Start.AddHours(1));
        var second = voice.ScheduledEvent("second", alice, Start.AddHours(1));
        guild.CancelScheduledEvent(first);
        using var client = await StartAsync(discord);
        var events = RecordEvents(client);

        var frames = await FramesOfAsync(discord, () => client.Rest.DeleteChannelAsync(voice.Id, cancellationToken: Ct));

        Assert.Equal(["GUILD_SCHEDULED_EVENT_DELETE", "GUILD_SCHEDULED_EVENT_DELETE", "CHANNEL_DELETE"], Events(frames));
        Assert.Equal(
            [(first, GuildScheduledEventStatus.Canceled), (second, GuildScheduledEventStatus.Scheduled)],
            events.Select(e => (e.Item.Id, e.Item.Status))
        );
        Assert.Empty(client.Cache.Guilds[guild.Id].ScheduledEvents);
    }

    // ----- The interested users ---------------------------------------------------------------

    [Fact, Parity("GUILD_SCHEDULED_EVENT_USER_ADD"), Parity("GUILD_SCHEDULED_EVENT_USER_REMOVE")]
    public async Task Subscription_AddedAndRemoved_HasTheDocumentedFields()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var id = guild.ScheduledEvent("Picnic", alice, "Paris", Start.AddHours(1), Start.AddHours(2));
        using var client = await StartAsync(discord);
        var users = new ConcurrentQueue<(string Event, GuildScheduledEventUserEventArgs Args)>();
        client.GuildScheduledEventUserAdd += args =>
        {
            users.Enqueue(("add", args));
            return default;
        };
        client.GuildScheduledEventUserRemove += args =>
        {
            users.Enqueue(("remove", args));
            return default;
        };

        var frames = await FramesOfAsync(discord, () =>
        {
            guild.SubscribeToScheduledEvent(id, bob);
            guild.UnsubscribeFromScheduledEvent(id, bob);
        });

        // No GUILD_SCHEDULED_EVENT_UPDATE: the count is not part of the event that is told.
        Assert.Equal(["GUILD_SCHEDULED_EVENT_USER_ADD", "GUILD_SCHEDULED_EVENT_USER_REMOVE"], Events(frames));
        Assert.Equal(["add", "remove"], users.Select(user => user.Event));
        Assert.All(users, user =>
            Assert.Equal((id, bob, guild.Id), (user.Args.GuildScheduledEventId, user.Args.UserId, user.Args.GuildId))
        );
        Assert.All(frames, frame =>
        {
            var d = frame.Data!.Value;
            Assert.Equal(UserFields, Names(d));
            Assert.Equal([Id(id), Id(bob), Id(guild.Id)], UserFields.Select(field => d.GetProperty(field).GetString()));
        });
    }

    // ----- Who is told ------------------------------------------------------------------------

    [Theory, Parity("intents-filter")]
    [Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [Parity("GUILD_SCHEDULED_EVENT_DELETE")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_ADD")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_REMOVE")]
    [InlineData(GatewayIntents.GuildScheduledEvents, true)]
    [InlineData(GatewayIntents.AllNonPrivileged, true)]
    [InlineData(GatewayIntents.All & ~GatewayIntents.GuildScheduledEvents, false)]
    public async Task Events_FollowTheirIntent(GatewayIntents intents, bool told)
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord, intents);

        var frames = await FramesOfAsync(discord, () =>
        {
            var id = voice.ScheduledEvent("Games", alice, Start.AddHours(1));
            guild.SubscribeToScheduledEvent(id, alice);
            guild.UnsubscribeFromScheduledEvent(id, alice);
            guild.CancelScheduledEvent(id);
            guild.DeleteScheduledEvent(id);
        });

        string[] expected =
        [
            "GUILD_SCHEDULED_EVENT_CREATE",
            "GUILD_SCHEDULED_EVENT_USER_ADD",
            "GUILD_SCHEDULED_EVENT_USER_REMOVE",
            "GUILD_SCHEDULED_EVENT_UPDATE",
            "GUILD_SCHEDULED_EVENT_DELETE",
        ];
        Assert.Equal(told ? expected : [], Events(frames));
    }

    [Fact, Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    public async Task Event_GuildWithoutTheBot_IsNotTold()
    {
        await using var discord = Create();
        discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var alice = elsewhere.Member("alice");
        using var client = await StartAsync(discord);

        Assert.Empty(await FramesOfAsync(discord, () =>
            {
                var id = elsewhere.VoiceChannel("lounge").ScheduledEvent("Games", alice, Start.AddHours(1));
                elsewhere.SubscribeToScheduledEvent(id, alice);
                elsewhere.StartScheduledEvent(id);
                elsewhere.DeleteScheduledEvent(id);
            }));
    }

    [Fact, Parity("GUILD_SCHEDULED_EVENT_CREATE"), Parity("GUILD_SCHEDULED_EVENT_USER_ADD"), Parity("resume-replay"), Parity("RESUME")]
    public async Task ResumeAsync_EventsWhileDetached_AreReplayedInOrder()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        var id = voice.ScheduledEvent("Games", alice, Start.AddHours(1));
        guild.SubscribeToScheduledEvent(id, alice);
        guild.StartScheduledEvent(id);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            ["GUILD_SCHEDULED_EVENT_CREATE", "GUILD_SCHEDULED_EVENT_USER_ADD", "GUILD_SCHEDULED_EVENT_UPDATE"],
            Events(discord.Recorded.GatewayFrames.Where(frame => frame.IsReplay))
        );
        Assert.Equal(GuildScheduledEventStatus.Active, client.Cache.Guilds[guild.Id].ScheduledEvents[id].Status);
    }
}
