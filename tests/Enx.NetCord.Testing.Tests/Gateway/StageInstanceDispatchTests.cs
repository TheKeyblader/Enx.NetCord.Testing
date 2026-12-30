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
/// M4-REST-07D (ADR 0022, § 8): the stages of the state translated into <c>STAGE_INSTANCE_*</c>, received by the real NetCord
/// <see cref="GatewayClient"/>, alone and with their scheduled event. The object and the intent are documented; the order of the events of a
/// stage and of its scheduled event, and the absence of a message, are hypotheses, to confirm with UR-240.
/// </summary>
public sealed class StageInstanceDispatchTests
{
    private const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents | GatewayIntents.GuildMessages;

    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDiscord Create() => FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });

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

    [Fact, Parity("STAGE_INSTANCE_CREATE"), Parity("STAGE_INSTANCE_UPDATE"), Parity("STAGE_INSTANCE_DELETE")]
    public async Task RestLifecycle_NetCordReadsEachEventAndItsCacheFollows()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        using var client = await StartAsync(discord);
        var stages = new ConcurrentQueue<(string Event, StageInstance Stage)>();
        client.StageInstanceCreate += item => Add("create", item);
        client.StageInstanceUpdate += item => Add("update", item);
        client.StageInstanceDelete += item => Add("delete", item);

        ValueTask Add(string name, StageInstance item)
        {
            stages.Enqueue((name, item));
            return default;
        }

        var opened = await client.Rest.CreateStageInstanceAsync(new StageInstanceProperties(stage.Id, "Town hall"), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("Town hall", client.Cache.Guilds[guild.Id].StageInstances[opened.Id].Topic);

        await client.Rest.ModifyStageInstanceAsync(stage.Id, options => options.Topic = "Questions", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("Questions", client.Cache.Guilds[guild.Id].StageInstances[opened.Id].Topic);

        await client.Rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(client.Cache.Guilds[guild.Id].StageInstances);

        Assert.Equal(
            [("create", "Town hall"), ("update", "Questions"), ("delete", "Questions")],
            stages.Select(item => (item.Event, item.Stage.Topic))
        );
        Assert.All(stages, item =>
            Assert.Equal(
                (opened.Id, guild.Id, stage.Id, StageInstancePrivacyLevel.GuildOnly),
                (item.Stage.Id, item.Stage.GuildId, item.Stage.ChannelId, item.Stage.PrivacyLevel)
            )
        );
    }

    [Theory, Parity("STAGE_INSTANCE_CREATE"), Parity("STAGE_INSTANCE_DELETE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stage_RawShape_IsTheObjectOfTheRoute(bool withEvent)
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        ulong? eventId = withEvent ? stage.ScheduledEvent("Town hall", guild.Member("alice"), Start.AddHours(1)) : null;
        using var client = await StartAsync(discord, GatewayIntents.Guilds);

        var opened = Assert.Single(await FramesOfAsync(discord, () =>
            {
                if (eventId is { } id)
                {
                    guild.StartScheduledEvent(id);
                }
                else
                {
                    stage.OpenStage("Town hall");
                }
            }));
        await client.Rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct);
        var route = discord.Recorded.Requests[^1].ResponseBody!.Value;
        var closed = Assert.Single(await FramesOfAsync(discord, stage.CloseStage));

        Assert.Equal(("STAGE_INSTANCE_CREATE", "STAGE_INSTANCE_DELETE"), (opened.EventName, closed.EventName));
        Assert.All([opened, closed], frame => Assert.True(JsonElement.DeepEquals(route, frame.Data!.Value)));

        // NetCord does not expose the scheduled event of a stage.
        Assert.Equal(eventId is { } value ? Id(value) : null, opened.Data!.Value.GetProperty("guild_scheduled_event_id").GetString());
    }

    // ----- With a scheduled event -------------------------------------------------------------

    [Fact, Parity("STAGE_INSTANCE_CREATE"), Parity("STAGE_INSTANCE_DELETE"), Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    public async Task StageEvent_StartedAndEnded_TellsTheStageFirst()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stage = guild.StageChannel("stage");
        var id = stage.ScheduledEvent("Town hall", alice, Start.AddHours(1));
        using var client = await StartAsync(discord);

        var started = await FramesOfAsync(discord, () => guild.StartScheduledEvent(id));
        Assert.Equal(["STAGE_INSTANCE_CREATE", "GUILD_SCHEDULED_EVENT_UPDATE"], Events(started));

        // Each names the other: the entity of the event is its stage.
        var open = Assert.Single(client.Cache.Guilds[guild.Id].StageInstances).Value;
        var active = client.Cache.Guilds[guild.Id].ScheduledEvents[id];
        Assert.Equal((stage.Id, "Town hall"), (open.ChannelId, open.Topic));
        Assert.Equal((GuildScheduledEventStatus.Active, (ulong?)open.Id), (active.Status, active.EntityId));
        Assert.Equal(Id(id), started[0].Data!.Value.GetProperty("guild_scheduled_event_id").GetString());

        var ended = await FramesOfAsync(discord, () => guild.EndScheduledEvent(id));
        Assert.Equal(["STAGE_INSTANCE_DELETE", "GUILD_SCHEDULED_EVENT_UPDATE"], Events(ended));
        Assert.Empty(client.Cache.Guilds[guild.Id].StageInstances);
        var completed = client.Cache.Guilds[guild.Id].ScheduledEvents[id];
        Assert.Equal((GuildScheduledEventStatus.Completed, (ulong?)null), (completed.Status, completed.EntityId));
    }

    [Fact, Parity("STAGE_INSTANCE_CREATE"), Parity("STAGE_INSTANCE_DELETE"), Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    public async Task Stage_OpenedAndClosedByTheBot_StartsAndCompletesItsEvent()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        var id = stage.ScheduledEvent("Town hall", guild.Member("alice"), Start.AddHours(1));
        using var client = await StartAsync(discord);

        var opened = await FramesOfAsync(discord, () =>
            client.Rest.CreateStageInstanceAsync(
                new StageInstanceProperties(stage.Id, "Live") { GuildScheduledEventId = id },
                cancellationToken: Ct
            )
        );
        var closed = await FramesOfAsync(discord, () => client.Rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct));

        Assert.Equal(["STAGE_INSTANCE_CREATE", "GUILD_SCHEDULED_EVENT_UPDATE"], Events(opened));
        Assert.Equal(["STAGE_INSTANCE_DELETE", "GUILD_SCHEDULED_EVENT_UPDATE"], Events(closed));
        Assert.Equal(GuildScheduledEventStatus.Completed, client.Cache.Guilds[guild.Id].ScheduledEvents[id].Status);
    }

    [Fact, Parity("STAGE_INSTANCE_DELETE"), Parity("GUILD_SCHEDULED_EVENT_DELETE"), Parity("CHANNEL_DELETE")]
    public async Task ActiveStageEvent_DeletedAloneOrWithItsChannel_TheOrderDiffers()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stage = guild.StageChannel("stage");
        using var client = await StartAsync(discord);

        ulong Live()
        {
            var id = stage.ScheduledEvent("Town hall", alice, Start.AddHours(1));
            guild.StartScheduledEvent(id);
            return id;
        }

        var alone = Live();
        var deleted = await FramesOfAsync(discord, () => guild.DeleteScheduledEvent(alone));
        Assert.Equal(["STAGE_INSTANCE_DELETE", "GUILD_SCHEDULED_EVENT_DELETE"], Events(deleted));

        // The event as it was: active, and still naming the stage that closed just before it.
        var stageId = deleted[0].Data!.Value.GetProperty("id").GetString();
        Assert.NotNull(stageId);
        Assert.Equal(stageId, deleted[1].Data!.Value.GetProperty("entity_id").GetString());

        // The channel goes with both: its events first.
        Live();
        Assert.Equal(
            ["GUILD_SCHEDULED_EVENT_DELETE", "STAGE_INSTANCE_DELETE", "CHANNEL_DELETE"],
            Events(await FramesOfAsync(discord, () => client.Rest.DeleteChannelAsync(stage.Id, cancellationToken: Ct)))
        );
        var cached = client.Cache.Guilds[guild.Id];
        Assert.Empty(cached.StageInstances);
        Assert.Empty(cached.ScheduledEvents);
    }

    // ----- Who is told ------------------------------------------------------------------------

    [Theory, Parity("intents-filter")]
    [Parity("STAGE_INSTANCE_CREATE")]
    [Parity("STAGE_INSTANCE_UPDATE")]
    [Parity("STAGE_INSTANCE_DELETE")]
    [InlineData(GatewayIntents.Guilds, true)]
    [InlineData(GatewayIntents.All & ~GatewayIntents.Guilds, false)]
    public async Task Stage_FollowsTheGuildsIntent(GatewayIntents intents, bool told)
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        using var client = await StartAsync(discord, intents);

        var frames = await FramesOfAsync(discord, async () =>
        {
            stage.OpenStage("Town hall");
            await client.Rest.ModifyStageInstanceAsync(stage.Id, options => options.Topic = "Questions", cancellationToken: Ct);
            stage.CloseStage();
        });

        // Nor any message of the types 27 to 31 (hypothesis, UR-240), with GUILD_MESSAGES in the second case.
        Assert.Equal(told ? ["STAGE_INSTANCE_CREATE", "STAGE_INSTANCE_UPDATE", "STAGE_INSTANCE_DELETE"] : [], Events(frames));
    }

    [Fact, Parity("STAGE_INSTANCE_CREATE"), Parity("STAGE_INSTANCE_DELETE"), Parity("resume-replay"), Parity("RESUME")]
    public async Task ResumeAsync_StageWhileDetached_IsReplayedInOrder()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        stage.OpenStage("First");
        stage.CloseStage();
        var second = stage.OpenStage("Second");
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            ["STAGE_INSTANCE_CREATE", "STAGE_INSTANCE_DELETE", "STAGE_INSTANCE_CREATE"],
            Events(discord.Recorded.GatewayFrames.Where(frame => frame.IsReplay))
        );
        Assert.Equal([second], client.Cache.Guilds[guild.Id].StageInstances.Keys);
    }
}
