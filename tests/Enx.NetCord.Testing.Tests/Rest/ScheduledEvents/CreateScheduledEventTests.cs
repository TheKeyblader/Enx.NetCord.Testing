using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.ScheduledEvents.ScheduledEventTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.ScheduledEvents;

/// <summary>
/// <c>POST /guilds/{guild_id}/scheduled-events</c> (ADR 0022). The statuses, the order of the refusals and the invented field codes are
/// hypotheses, to confirm with UR-239.
/// </summary>
public sealed class CreateScheduledEventTests
{
    private const string Key = "POST /guilds/{guild_id}/scheduled-events";

    private const Permissions ManageStage = Permissions.ManageChannels | Permissions.MuteUsers | Permissions.MoveUsers;

    [Fact]
    [Parity(Key)]
    public async Task CreateGuildScheduledEventAsync_External_ReturnsTheEventAndReadsItBack()
    {
        await using var f = ScheduledEventTestContext.Create();
        var properties = External();
        properties.Description = "Bring snacks.";

        var created = await f.CreateAsync(properties);
        var body = f.LastResponse;

        Assert.Equal((f.Guild.Id, "Meetup", "Bring snacks."), (created.GuildId, created.Name, created.Description));
        Assert.Equal((GuildScheduledEventEntityType.External, GuildScheduledEventStatus.Scheduled), (created.EntityType, created.Status));
        Assert.Equal((Start.AddHours(1), Start.AddHours(2)), (created.ScheduledStartTime, created.ScheduledEndTime!.Value));
        Assert.Null(created.ChannelId);
        Assert.Equal("Paris", created.Location);
        Assert.Equal(f.Discord.ApplicationId, created.CreatorId);
        Assert.Equal(f.Discord.ApplicationId, created.Creator!.Id);
        // SE14: no user_count unless asked for; no recurrence, entity nor exception.
        Assert.False(body.TryGetProperty("user_count", out _));
        Assert.Equal(2, body.GetProperty("privacy_level").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("entity_id").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("recurrence_rule").ValueKind);
        Assert.Equal(0, body.GetProperty("guild_scheduled_event_exceptions").GetArrayLength());

        var read = await f.GetAsync(created.Id);
        Assert.Equal((created.Id, "Meetup", "Paris"), (read.Id, read.Name, read.Location));
    }

    [Theory]
    [Parity(Key)]
    [InlineData(GuildScheduledEventEntityType.Voice)]
    [InlineData(GuildScheduledEventEntityType.StageInstance)]
    public async Task CreateGuildScheduledEventAsync_InAChannel_ReturnsTheEventOfThatChannel(GuildScheduledEventEntityType type)
    {
        await using var f = ScheduledEventTestContext.Create();
        var channel = type == GuildScheduledEventEntityType.Voice ? f.Voice.Id : f.Stage.Id;

        var created = await f.CreateAsync(InChannel(channel, type));
        var body = f.LastResponse;

        Assert.Equal((type, (ulong?)channel), (created.EntityType, created.ChannelId));
        Assert.Null(created.ScheduledEndTime);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("entity_metadata").ValueKind);
    }

    [Fact]
    [Parity(Key)]
    public async Task CreateGuildScheduledEventAsync_WithAnImageAndARecurrence_KeepsTheHashAndIgnoresTheRule()
    {
        await using var f = ScheduledEventTestContext.Create();

        // `recurrence_rule` is not read, however malformed (ADR 0022, § 1).
        var (status, body) = await f.SendRawAsync(
            HttpMethod.Post,
            """
            {"name":"n","privacy_level":2,"entity_type":3,"scheduled_start_time":"2026-04-01T10:00:00Z",
             "scheduled_end_time":"2026-04-01T11:00:00Z","entity_metadata":{"location":"here"},
             "image":"data:image/png;base64,iVBORw0KGgo=","recurrence_rule":"nonsense"}
            """
        );

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEmpty(body.GetProperty("image").GetString()!);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("recurrence_rule").ValueKind);
    }

    [Theory]
    [Parity(Key)]
    [Parity("50035")]
    [InlineData(
        "{}",
        "entity_type BASE_TYPE_REQUIRED|name BASE_TYPE_REQUIRED|privacy_level BASE_TYPE_REQUIRED|scheduled_start_time BASE_TYPE_REQUIRED"
    )]
    [InlineData(
        """{"name":null,"privacy_level":null,"entity_type":null,"scheduled_start_time":null}""",
        "entity_type BASE_TYPE_REQUIRED|name BASE_TYPE_REQUIRED|privacy_level BASE_TYPE_REQUIRED|scheduled_start_time BASE_TYPE_REQUIRED"
    )]
    [InlineData(
        """{"name":"","privacy_level":1,"entity_type":4,"scheduled_start_time":"tomorrow","channel_id":"x","description":""}""",
        // A conversion error leaves the other errors out (UR-074).
        "channel_id NUMBER_TYPE_COERCE|entity_type ENUM_TYPE_COERCE|privacy_level ENUM_TYPE_COERCE|scheduled_start_time DATE_TIME_TYPE_PARSE"
    )]
    [InlineData(
        """{"name":"","privacy_level":2,"entity_type":3,"scheduled_start_time":"2026-04-01T10:00:00Z","description":""}""",
        "description BASE_TYPE_BAD_LENGTH|name BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData(
        """{"name":1,"privacy_level":2,"entity_type":3,"scheduled_start_time":1,"scheduled_end_time":"x","entity_metadata":[]}""",
        "entity_metadata MODEL_TYPE_CONVERT|name BASE_TYPE_BAD_TYPE|scheduled_end_time DATE_TIME_TYPE_PARSE|"
            + "scheduled_start_time BASE_TYPE_BAD_TYPE"
    )]
    [InlineData(
        """{"name":"n","privacy_level":2,"entity_type":3,"scheduled_start_time":"2026-04-01T10:00:00Z","entity_metadata":{"location":""},"image":"x"}""",
        "entity_metadata.location BASE_TYPE_BAD_LENGTH|image IMAGE_INVALID"
    )]
    public async Task CreateGuildScheduledEventAsync_InvalidBody_Returns50035(string body, string expected)
    {
        await using var f = ScheduledEventTestContext.Create();

        var (status, response) = await f.SendRawAsync(HttpMethod.Post, body);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected.Split('|'), FieldErrors(response));
        Assert.Empty(await f.ListAsync());
    }

    [Fact]
    [Parity(Key)]
    [Parity("50035")]
    public async Task CreateGuildScheduledEventAsync_WhatTheTypeRequiresOrRefuses_Returns50035()
    {
        await using var f = ScheduledEventTestContext.Create();
        var noLocation = External();
        noLocation.Metadata = null;
        var noEnd = External();
        noEnd.ScheduledEndTime = null;
        var withChannel = External();
        withChannel.ChannelId = f.Voice.Id;
        var noChannel = InChannel(f.Voice.Id);
        noChannel.ChannelId = null;

        Assert.Equal(["entity_metadata.location BASE_TYPE_REQUIRED"], await f.FieldErrorsAsync(() => f.CreateAsync(noLocation)));
        Assert.Equal(["scheduled_end_time BASE_TYPE_REQUIRED"], await f.FieldErrorsAsync(() => f.CreateAsync(noEnd)));
        Assert.Equal(["channel_id GUILD_SCHEDULED_EVENT_INVALID"], await f.FieldErrorsAsync(() => f.CreateAsync(withChannel)));
        Assert.Equal(["channel_id BASE_TYPE_REQUIRED"], await f.FieldErrorsAsync(() => f.CreateAsync(noChannel)));
        Assert.Empty(await f.ListAsync());
    }

    [Fact]
    [Parity(Key)]
    [Parity("50035")]
    public async Task CreateGuildScheduledEventAsync_DatesOutOfOrder_Returns50035()
    {
        await using var f = ScheduledEventTestContext.Create();
        var past = External();
        past.ScheduledStartTime = Start.AddSeconds(-1);
        var backwards = External();
        backwards.ScheduledEndTime = backwards.ScheduledStartTime;
        var now = External();
        now.ScheduledStartTime = Start;

        // SE6: the codes of the two dates are reported by third parties.
        Assert.Equal(["scheduled_start_time GUILD_SCHEDULED_EVENT_SCHEDULE_PAST"], await f.FieldErrorsAsync(() => f.CreateAsync(past)));
        Assert.Equal(
            ["scheduled_end_time GUILD_SCHEDULED_EVENT_SCHEDULE_INVALID"],
            await f.FieldErrorsAsync(() => f.CreateAsync(backwards))
        );
        // The current instant is not the past.
        Assert.Equal(Start, (await f.CreateAsync(now)).ScheduledStartTime);
    }

    [Theory]
    [Parity(Key)]
    [Parity("10003")]
    [Parity("50024")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateGuildScheduledEventAsync_ChannelOfArrival_IsResolvedBeforeAnyPermission(bool allowed)
    {
        // Without CREATE_EVENTS the channel still answers first (SE3).
        await using var f = ScheduledEventTestContext.Create(allowed ? null : Permissions.ViewChannel | Permissions.Connect | ManageStage);
        var elsewhere = f.Discord.Seed.Guild("Elsewhere").VoiceChannel("other");

        await RefusedAsync(HttpStatusCode.NotFound, 10003, () => f.CreateAsync(InChannel(424242)));
        await RefusedAsync(HttpStatusCode.NotFound, 10003, () => f.CreateAsync(InChannel(elsewhere.Id)));
        await RefusedAsync(HttpStatusCode.BadRequest, 50024, () => f.CreateAsync(InChannel(f.General.Id)));
        await RefusedAsync(HttpStatusCode.BadRequest, 50024, () => f.CreateAsync(InChannel(f.Stage.Id)));
        await RefusedAsync(HttpStatusCode.BadRequest, 50024, () =>
            f.CreateAsync(InChannel(f.Voice.Id, GuildScheduledEventEntityType.StageInstance))
        );
    }

    [Theory]
    [Parity(Key)]
    [Parity("50013")]
    // An external event takes CREATE_EVENTS in the guild; a voice one VIEW_CHANNEL and CONNECT too; a stage one the three of a moderator.
    [InlineData(GuildScheduledEventEntityType.External, Permissions.CreateEvents)]
    [InlineData(GuildScheduledEventEntityType.Voice, Permissions.CreateEvents | Permissions.ViewChannel | Permissions.Connect)]
    [InlineData(
        GuildScheduledEventEntityType.StageInstance,
        Permissions.CreateEvents
            | Permissions.ViewChannel
            | Permissions.Connect
            | Permissions.ManageChannels
            | Permissions.MuteUsers
            | Permissions.MoveUsers
    )]
    public async Task CreateGuildScheduledEventAsync_EveryPermissionOfTheTypeAndNoMore(
        GuildScheduledEventEntityType type,
        Permissions required
    )
    {
        var bits = Enum.GetValues<Permissions>().Where(bit => bit != 0 && (required & bit) == bit).ToArray();
        foreach (var missing in bits)
        {
            await using var without = ScheduledEventTestContext.Create(required & ~missing);
            await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => without.CreateAsync(Properties(without, type)));
        }

        await using var f = ScheduledEventTestContext.Create(required);
        Assert.Equal(type, (await f.CreateAsync(Properties(f, type))).EntityType);

        static GuildScheduledEventProperties Properties(ScheduledEventTestContext context, GuildScheduledEventEntityType type) =>
            type switch
            {
                GuildScheduledEventEntityType.External => External(),
                GuildScheduledEventEntityType.Voice => InChannel(context.Voice.Id),
                _ => InChannel(context.Stage.Id, type),
            };
    }

    [Fact]
    [Parity(Key)]
    [Parity("50013")]
    public async Task CreateGuildScheduledEventAsync_CreateEventsReadInTheChannel_FollowsItsOverwrites()
    {
        await using var f = ScheduledEventTestContext.Create(Permissions.ViewChannel | Permissions.Connect | Permissions.CreateEvents);
        f.Voice.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.CreateEvents);

        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => f.CreateAsync(InChannel(f.Voice.Id)));
        // The external event reads it in the guild, where it is granted.
        await f.CreateAsync(External());
    }

    [Fact]
    [Parity(Key)]
    [Parity("30038")]
    public async Task CreateGuildScheduledEventAsync_OverOneHundredUncompletedEvents_Returns30038()
    {
        await using var f = ScheduledEventTestContext.Create();
        var seeded = new List<ulong>();
        for (var i = 0; i < 100; i++)
        {
            seeded.Add(f.Guild.ScheduledEvent($"event {i}", f.Alice, "Paris", Start.AddHours(1), Start.AddHours(2)));
        }

        await RefusedAsync(HttpStatusCode.BadRequest, 30038, () => f.CreateAsync(External()));

        // A canceled event is no longer counted.
        f.Guild.CancelScheduledEvent(seeded[0]);
        await f.CreateAsync(External());
        await RefusedAsync(HttpStatusCode.BadRequest, 30038, () => f.CreateAsync(External()));
    }

    [Fact]
    [Parity(Key)]
    [Parity("50001")]
    [Parity("10004")]
    [Parity("http:401")]
    public async Task CreateGuildScheduledEventAsync_WithoutAccess_IsRefused()
    {
        await using var f = ScheduledEventTestContext.Create();
        var elsewhere = f.Discord.Seed.Guild("Elsewhere", withBot: false);

        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () =>
            f.Rest.CreateGuildScheduledEventAsync(elsewhere.Id, External(), cancellationToken: Ct)
        );
        await RefusedAsync(HttpStatusCode.NotFound, 10004, () =>
            f.Rest.CreateGuildScheduledEventAsync(1, External(), cancellationToken: Ct)
        );
        using var intruder = new RestClient(new BotToken("MQ.wrong.token"), f.Discord.CreateRestClientConfiguration());
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            intruder.CreateGuildScheduledEventAsync(f.Guild.Id, External(), cancellationToken: Ct)
        );
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    [Parity(Key)]
    public async Task CreateGuildScheduledEventAsync_WhenTheGeneratorFails_WritesNothing()
    {
        var generator = new FailingGenerator();
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock, SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();
        generator.Fail = true;

        await Assert.ThrowsAnyAsync<Exception>(() => rest.CreateGuildScheduledEventAsync(guild.Id, External(), cancellationToken: Ct));

        generator.Fail = false;
        Assert.Empty(await rest.GetGuildScheduledEventsAsync(guild.Id, cancellationToken: Ct));
        Assert.Empty(discord.State.FindDueScheduledEvents());
        Assert.False(subscription.Reader.TryRead(out _));
    }

    private sealed class FailingGenerator : ISnowflakeGenerator
    {
        private readonly DefaultSnowflakeGenerator _inner = new();

        public bool Fail { get; set; }

        public ulong Next(DateTimeOffset timestamp) =>
            Fail ? throw new InvalidOperationException("The generator failed.") : _inner.Next(timestamp);
    }
}
