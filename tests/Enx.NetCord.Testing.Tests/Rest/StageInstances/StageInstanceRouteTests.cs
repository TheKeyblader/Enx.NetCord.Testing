using System.Net;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Tests.Rest.ScheduledEvents;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.ScheduledEvents.ScheduledEventTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.StageInstances;

/// <summary>
/// The four <c>/stage-instances</c> routes through the real <see cref="RestClient"/> (M4-REST-07B, ADR 0022): the order of the refusals, the
/// link with the stage event, the permissions and the body validation. The order of the refusals, their statuses, the link and the access a
/// stage asks for are hypotheses, to confirm with UR-240.
/// </summary>
public sealed class StageInstanceRouteTests
{
    private const Permissions Moderator = Permissions.ManageChannels | Permissions.MuteUsers | Permissions.MoveUsers;
    private const string CreateKey = "POST /stage-instances";
    private const string GetKey = "GET /stage-instances/{channel_id}";
    private const string ModifyKey = "PATCH /stage-instances/{channel_id}";
    private const string DeleteKey = "DELETE /stage-instances/{channel_id}";

    private static Task<StageInstance> OpenAsync(ScheduledEventTestContext c, ulong? channelId = null, string topic = "Town hall") =>
        c.Rest.CreateStageInstanceAsync(new StageInstanceProperties(channelId ?? c.Stage.Id, topic), cancellationToken: Ct);

    private static Task<StageInstance> ReadAsync(ScheduledEventTestContext c, ulong? channelId = null) =>
        c.Rest.GetStageInstanceAsync(channelId ?? c.Stage.Id, cancellationToken: Ct);

    private static Task<StageInstance> ModifyAsync(ScheduledEventTestContext c, Action<StageInstanceOptions> action) =>
        c.Rest.ModifyStageInstanceAsync(c.Stage.Id, action, cancellationToken: Ct);

    private static Task CloseAsync(ScheduledEventTestContext c, ulong? channelId = null) =>
        c.Rest.DeleteStageInstanceAsync(channelId ?? c.Stage.Id, cancellationToken: Ct);

    private static Task<GuildScheduledEvent> StageEventAsync(ScheduledEventTestContext c, ulong? channelId = null) =>
        c.CreateAsync(InChannel(channelId ?? c.Stage.Id, GuildScheduledEventEntityType.StageInstance, "Keynote"));

    // Bodies NetCord cannot write; the suffix is what follows /stage-instances.
    private static async Task<JsonElement> SendRawAsync(ScheduledEventTestContext c, HttpMethod method, string suffix, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await c.Rest.SendRequestAsync(method, content, $"/stage-instances{suffix}", cancellationToken: Ct);
        });
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        return c.LastResponse;
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity(GetKey)]
    [Parity(ModifyKey)]
    [Parity(DeleteKey)]
    public async Task Create_ThenGetModifyAndDelete_RoundTrips()
    {
        await using var c = ScheduledEventTestContext.Create();

        var created = await OpenAsync(c);

        Assert.Equal(
            (c.Stage.Id, c.Guild.Id, "Town hall", StageInstancePrivacyLevel.GuildOnly, false),
            (created.ChannelId, created.GuildId, created.Topic, created.PrivacyLevel, created.DiscoverableDisabled)
        );
        Assert.Equal(JsonValueKind.Null, c.LastResponse.GetProperty("guild_scheduled_event_id").ValueKind);
        Assert.Equal(created.Id, (await ReadAsync(c)).Id);

        var modified = await ModifyAsync(c, options => options.Topic = "Questions");
        Assert.Equal((created.Id, "Questions", StageInstancePrivacyLevel.GuildOnly), (modified.Id, modified.Topic, modified.PrivacyLevel));
        modified = await ModifyAsync(c, options => options.PrivacyLevel = StageInstancePrivacyLevel.Public);
        Assert.Equal(("Questions", StageInstancePrivacyLevel.Public), (modified.Topic, modified.PrivacyLevel));
        Assert.Equal(StageInstancePrivacyLevel.Public, (await ReadAsync(c)).PrivacyLevel);

        await CloseAsync(c);
        Assert.Equal(HttpStatusCode.NoContent, c.Discord.Recorded.Requests[^1].StatusCode);
        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ReadAsync(c));
    }

    [Fact]
    public async Task Create_WithPrivacyLevelAndStartNotification_IsAccepted()
    {
        await using var c = ScheduledEventTestContext.Create();

        var created = await c.Rest.CreateStageInstanceAsync(
            new StageInstanceProperties(c.Stage.Id, "Town hall")
            {
                PrivacyLevel = StageInstancePrivacyLevel.Public,
                SendStartNotification = true,
            },
            cancellationToken: Ct
        );

        Assert.Equal(StageInstancePrivacyLevel.Public, created.PrivacyLevel);
        Assert.Empty(await c.Rest.GetMessagesAsync(c.Stage.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Create_NamingTheScheduledEvent_StartsIt_AndDeleteCompletesIt()
    {
        await using var c = ScheduledEventTestContext.Create();
        var scheduled = await StageEventAsync(c);

        await c.Rest.CreateStageInstanceAsync(
            new StageInstanceProperties(c.Stage.Id, "Town hall") { GuildScheduledEventId = scheduled.Id },
            cancellationToken: Ct
        );

        Assert.Equal($"{scheduled.Id}", c.LastResponse.GetProperty("guild_scheduled_event_id").GetString());
        Assert.Equal(GuildScheduledEventStatus.Active, (await c.GetAsync(scheduled.Id)).Status);
        await CloseAsync(c);
        Assert.Equal(GuildScheduledEventStatus.Completed, (await c.GetAsync(scheduled.Id)).Status);
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("delete")]
    public async Task StageEvent_StartedThenEnded_OpensAndClosesTheStage(string end)
    {
        await using var c = ScheduledEventTestContext.Create();
        var scheduled = await StageEventAsync(c);
        Assert.Null(scheduled.EntityId);

        var started = await c.ModifyAsync(scheduled.Id, options => options.Status = GuildScheduledEventStatus.Active);

        var stage = await ReadAsync(c);
        Assert.Equal($"{scheduled.Id}", c.LastResponse.GetProperty("guild_scheduled_event_id").GetString());
        // SE14, a hypothesis (UR-240): the entity of an active stage event is its stage instance.
        Assert.Equal(stage.Id, started.EntityId);
        Assert.Equal(stage.Id, (await c.GetAsync(scheduled.Id)).EntityId);
        Assert.Equal(stage.Id, Assert.Single(await c.ListAsync()).EntityId);
        Assert.Equal(("Keynote", StageInstancePrivacyLevel.GuildOnly), (stage.Topic, stage.PrivacyLevel));

        // Renaming the active event leaves the topic as it is.
        await c.ModifyAsync(scheduled.Id, options => options.Name = "Renamed");
        Assert.Equal("Keynote", (await ReadAsync(c)).Topic);

        if (end == "delete")
        {
            await c.DeleteAsync(scheduled.Id);
        }
        else
        {
            var completed = await c.ModifyAsync(scheduled.Id, options => options.Status = GuildScheduledEventStatus.Completed);
            Assert.Null(completed.EntityId);
        }

        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ReadAsync(c));
    }

    [Fact]
    [Parity("180002")]
    public async Task StartingAStageEvent_WithAnOpenStage_Is180002()
    {
        await using var c = ScheduledEventTestContext.Create();
        var scheduled = await StageEventAsync(c);
        await OpenAsync(c);

        await RefusedAsync(HttpStatusCode.BadRequest, 180002, () =>
            c.ModifyAsync(scheduled.Id, options => options.Status = GuildScheduledEventStatus.Active)
        );

        Assert.Equal(GuildScheduledEventStatus.Scheduled, (await c.GetAsync(scheduled.Id)).Status);
    }

    [Fact]
    public async Task Create_NamingAnEventThatIsNotTheScheduledEventOfTheStage_IsRefused()
    {
        await using var c = ScheduledEventTestContext.Create();
        var otherStage = c.Guild.StageChannel("other").Id;
        var voice = await c.CreateAsync(InChannel(c.Voice.Id));
        var elsewhere = await StageEventAsync(c, otherStage);
        var canceled = await StageEventAsync(c);
        await c.ModifyAsync(canceled.Id, options => options.Status = GuildScheduledEventStatus.Canceled);

        Task<StageInstance> Name(ulong eventId) =>
            c.Rest.CreateStageInstanceAsync(
                new StageInstanceProperties(c.Stage.Id, "Town hall") { GuildScheduledEventId = eventId },
                cancellationToken: Ct
            );

        foreach (var eventId in new[] { voice.Id, elsewhere.Id, canceled.Id })
        {
            Assert.Equal(["guild_scheduled_event_id GUILD_SCHEDULED_EVENT_INVALID"], await c.FieldErrorsAsync(() => Name(eventId)));
        }

        await RefusedAsync(HttpStatusCode.NotFound, 10070, () => Name(1));
        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ReadAsync(c));
    }

    [Fact]
    public async Task Routes_OfAnUnknownChannel_Are10003()
    {
        await using var c = ScheduledEventTestContext.Create();

        await RefusedAsync(HttpStatusCode.NotFound, 10003, () => OpenAsync(c, 1));
        await RefusedAsync(HttpStatusCode.NotFound, 10003, () => ReadAsync(c, 1));
        await RefusedAsync(HttpStatusCode.NotFound, 10003, () =>
            c.Rest.ModifyStageInstanceAsync(1, options => options.Topic = "x", cancellationToken: Ct)
        );
        await RefusedAsync(HttpStatusCode.NotFound, 10003, () => CloseAsync(c, 1));
    }

    [Fact]
    [Parity("10067")]
    [Parity("150006")]
    public async Task Routes_WithoutAStage_Are10067_AndAChannelThatIsNoStageCannotHaveOne()
    {
        await using var c = ScheduledEventTestContext.Create();

        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ReadAsync(c));
        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ModifyAsync(c, options => options.Topic = "x"));
        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => CloseAsync(c));
        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ReadAsync(c, c.General.Id));
        await RefusedAsync(HttpStatusCode.BadRequest, 50024, () => OpenAsync(c, c.Voice.Id));
        await RefusedAsync(HttpStatusCode.BadRequest, 50024, () => OpenAsync(c, c.General.Id));

        await OpenAsync(c);
        await RefusedAsync(HttpStatusCode.BadRequest, 150006, () => OpenAsync(c));
    }

    [Theory]
    [InlineData(Permissions.ManageChannels)]
    [InlineData(Permissions.MuteUsers)]
    [InlineData(Permissions.MoveUsers)]
    public async Task Writes_WithoutOneOfTheModeratorPermissions_Are50013BeforeAnyLookForTheStage(Permissions missing)
    {
        await using var c = ScheduledEventTestContext.Create(Permissions.ViewChannel | Permissions.Connect | (Moderator & ~missing));

        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => OpenAsync(c));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => ModifyAsync(c, options => options.Topic = "x"));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => CloseAsync(c));
        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ReadAsync(c));

        c.Stage.OpenStage("Town hall");
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => OpenAsync(c));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => CloseAsync(c));
        Assert.Equal("Town hall", (await ReadAsync(c)).Topic);
    }

    [Fact]
    public async Task Writes_OfAStageModerator_NeedNoOtherPermission()
    {
        await using var c = ScheduledEventTestContext.Create(Permissions.ViewChannel | Permissions.Connect | Moderator);

        await OpenAsync(c);
        await ModifyAsync(c, options => options.Topic = "x");
        await CloseAsync(c);

        // Nor an event permission to start and end the event of another user through its stage (SI4, SI6, UR-240).
        var scheduled = c.Stage.ScheduledEvent("Keynote", c.Alice, Start.AddHours(1));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () =>
            c.ModifyAsync(scheduled, options => options.Status = GuildScheduledEventStatus.Active)
        );

        await c.Rest.CreateStageInstanceAsync(
            new StageInstanceProperties(c.Stage.Id, "Town hall") { GuildScheduledEventId = scheduled },
            cancellationToken: Ct
        );
        Assert.Equal(GuildScheduledEventStatus.Active, (await c.GetAsync(scheduled)).Status);
        await CloseAsync(c);
        Assert.Equal(GuildScheduledEventStatus.Completed, (await c.GetAsync(scheduled)).Status);
    }

    [Theory]
    [InlineData(Permissions.ViewChannel)]
    [InlineData(Permissions.Connect)]
    public async Task Routes_OfAChannelTheBotCannotAccess_Are50001(Permissions denied)
    {
        await using var c = ScheduledEventTestContext.Create(Permissions.ViewChannel | Permissions.Connect | Moderator);
        c.Stage.OpenStage("Town hall");
        c.Stage.SetPermissionOverwrite(c.Guild.Id, deny: denied);

        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () => OpenAsync(c));
        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () => ReadAsync(c));
        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () => ModifyAsync(c, options => options.Topic = "x"));
        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () => CloseAsync(c));
    }

    [Fact]
    [Parity("http:401")]
    public async Task Routes_WithAnotherToken_Are401()
    {
        await using var c = ScheduledEventTestContext.Create();
        using var other = new RestClient(new BotToken("MQ.wrong.token"), c.Discord.CreateRestClientConfiguration());

        Func<Task>[] calls =
        [
            () => other.CreateStageInstanceAsync(new StageInstanceProperties(c.Stage.Id, "x"), cancellationToken: Ct),
            () => other.GetStageInstanceAsync(c.Stage.Id, cancellationToken: Ct),
            () => other.ModifyStageInstanceAsync(c.Stage.Id, options => options.Topic = "x", cancellationToken: Ct),
            () => other.DeleteStageInstanceAsync(c.Stage.Id, cancellationToken: Ct),
        ];
        foreach (var call in calls)
        {
            var refused = await Assert.ThrowsAsync<RestException>(call);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        }
    }

    [Theory]
    [InlineData("""{}""", "channel_id BASE_TYPE_REQUIRED", "topic BASE_TYPE_REQUIRED")]
    [InlineData("""{"channel_id":null,"topic":null}""", "channel_id BASE_TYPE_REQUIRED", "topic BASE_TYPE_REQUIRED")]
    [InlineData("""{"channel_id":"{stage}","topic":""}""", "topic BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"channel_id":"{stage}","topic":"{long}"}""", "topic BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"channel_id":"{stage}","topic":"x","privacy_level":3}""", "privacy_level ENUM_TYPE_COERCE")]
    [InlineData("""{"channel_id":"{stage}","topic":"x","send_start_notification":"yes"}""", "send_start_notification BOOLEAN_TYPE_CONVERT")]
    [InlineData("""{"channel_id":"nope","topic":"x"}""", "channel_id NUMBER_TYPE_COERCE")]
    [InlineData(
        """{"channel_id":"{stage}","topic":"x","guild_scheduled_event_id":"nope"}""",
        "guild_scheduled_event_id NUMBER_TYPE_COERCE"
    )]
    public async Task Create_WithAnInvalidBody_Is50035(string body, params string[] expected)
    {
        await using var c = ScheduledEventTestContext.Create();
        body = body.Replace("{stage}", $"{c.Stage.Id}", StringComparison.Ordinal)
            .Replace("{long}", new string('a', 121), StringComparison.Ordinal);

        var response = await SendRawAsync(c, HttpMethod.Post, "", body);

        Assert.Equal(expected, FieldErrors(response));
        await RefusedAsync(HttpStatusCode.NotFound, 10067, () => ReadAsync(c));
    }

    [Fact]
    public async Task Create_WithATopicOf120CodePoints_IsAccepted()
    {
        await using var c = ScheduledEventTestContext.Create();
        var topic = string.Concat(Enumerable.Repeat("😀", 120));

        Assert.Equal(topic, (await OpenAsync(c, topic: topic)).Topic);
    }

    [Theory]
    [InlineData("""{"topic":null}""", "topic BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"topic":""}""", "topic BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"privacy_level":0}""", "privacy_level ENUM_TYPE_COERCE")]
    public async Task Modify_WithAnInvalidBody_Is50035AndChangesNothing(string body, string expected)
    {
        await using var c = ScheduledEventTestContext.Create();
        await OpenAsync(c);

        var response = await SendRawAsync(c, HttpMethod.Patch, $"/{c.Stage.Id}", body);

        Assert.Equal([expected], FieldErrors(response));
        Assert.Equal("Town hall", (await ReadAsync(c)).Topic);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Routes_WithAChannelThatIsNoSnowflake_Are50035(string method)
    {
        await using var c = ScheduledEventTestContext.Create();

        var response = await SendRawAsync(c, new HttpMethod(method), "/nope", "{}");

        Assert.Equal(["channel_id NUMBER_TYPE_COERCE"], FieldErrors(response));
    }

    [Theory]
    [InlineData("POST", "")]
    [InlineData("PATCH", "/1")]
    public async Task Writes_WithABodyThatIsNotAnObject_Are50109(string method, string suffix)
    {
        await using var c = ScheduledEventTestContext.Create();

        var response = await SendRawAsync(c, new HttpMethod(method), suffix, "[");

        Assert.Equal(50109, response.GetProperty("code").GetInt32());
    }
}
