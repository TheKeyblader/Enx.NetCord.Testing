using System.Net;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.ScheduledEvents.ScheduledEventTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.ScheduledEvents;

/// <summary>
/// <c>PATCH</c> and <c>DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}</c> (ADR 0022). The order of the refusals, the
/// frozen fields of an active event, the passage to external and the invented codes are hypotheses, to confirm with UR-239.
/// </summary>
public sealed class ModifyScheduledEventTests
{
    private const string Patch = "PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";

    private const Permissions VoiceEvent = Permissions.ViewChannel | Permissions.Connect;

    private static ulong SeedExternal(ScheduledEventTestContext f) =>
        f.Guild.ScheduledEvent("Meetup", f.Alice, "Paris", Start.AddHours(1), Start.AddHours(2));

    [Fact]
    [Parity(Patch)]
    public async Task ModifyGuildScheduledEventAsync_Fields_ReplacesThemAndKeepsTheOthers()
    {
        await using var f = ScheduledEventTestContext.Create();
        var created = await f.CreateAsync(External());

        var modified = await f.ModifyAsync(created.Id, options =>
        {
            options.Name = "Party";
            options.Description = "Bring snacks.";
            options.ScheduledEndTime = Start.AddHours(3);
        });

        Assert.Equal(("Party", "Bring snacks.", "Paris"), (modified.Name, modified.Description, modified.Location));
        Assert.Equal((Start.AddHours(1), Start.AddHours(3)), (modified.ScheduledStartTime, modified.ScheduledEndTime!.Value));
        var (_, cleared) = await f.SendRawAsync(HttpMethod.Patch, """{"description":null}""", $"/{created.Id}");
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("description").ValueKind);
        Assert.Equal("Party", cleared.GetProperty("name").GetString());
    }

    [Theory]
    [Parity(Patch)]
    [Parity("50035")]
    [InlineData(
        """{"name":null,"scheduled_start_time":null,"status":5,"entity_type":0,"privacy_level":1}""",
        "entity_type ENUM_TYPE_COERCE|name BASE_TYPE_BAD_TYPE|privacy_level ENUM_TYPE_COERCE|"
            + "scheduled_start_time BASE_TYPE_BAD_TYPE|status ENUM_TYPE_COERCE"
    )]
    [InlineData("""{"entity_metadata":{"location":1}}""", "entity_metadata.location BASE_TYPE_BAD_TYPE")]
    public async Task ModifyGuildScheduledEventAsync_InvalidBody_Returns50035(string body, string expected)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);

        var (status, response) = await f.SendRawAsync(HttpMethod.Patch, body, $"/{id}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected.Split('|'), FieldErrors(response));
    }

    [Theory]
    [Parity(Patch)]
    [InlineData(GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Completed)]
    [InlineData(GuildScheduledEventStatus.Canceled, null)]
    public async Task ModifyGuildScheduledEventAsync_Status_FollowsTheAllowedTransitions(
        GuildScheduledEventStatus first,
        GuildScheduledEventStatus? second
    )
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = f.Voice.ScheduledEvent("Talk", f.Alice, Start.AddHours(1));

        Assert.Equal(first, (await f.ModifyAsync(id, options => options.Status = first)).Status);
        // SE7: the status the event already has is accepted from the bot, unless the event is finished (SE2).
        if (second is { } next)
        {
            Assert.Equal(first, (await f.ModifyAsync(id, options => options.Status = first)).Status);
            Assert.Equal(next, (await f.ModifyAsync(id, options => options.Status = next)).Status);
        }

        await RefusedAsync(HttpStatusCode.BadRequest, 180000, () => f.ModifyAsync(id, options => options.Name = "again"));
    }

    [Theory]
    [Parity(Patch)]
    [Parity("50035")]
    [InlineData(false, GuildScheduledEventStatus.Completed)]
    [InlineData(true, GuildScheduledEventStatus.Scheduled)]
    [InlineData(true, GuildScheduledEventStatus.Canceled)]
    public async Task ModifyGuildScheduledEventAsync_ForbiddenTransition_Returns50035(bool active, GuildScheduledEventStatus status)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = f.Voice.ScheduledEvent("Talk", f.Alice, Start.AddHours(1));
        if (active)
        {
            f.Guild.StartScheduledEvent(id);
        }

        var errors = await f.FieldErrorsAsync(() => f.ModifyAsync(id, options => options.Status = status));

        Assert.Equal(["status GUILD_SCHEDULED_EVENT_INVALID"], errors);
    }

    [Theory]
    [Parity(Patch)]
    [Parity("180000")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ModifyGuildScheduledEventAsync_FinishedEvent_Returns180000EvenForAnEmptyBody(bool completed)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);
        if (completed)
        {
            f.Guild.StartScheduledEvent(id);
            f.Guild.EndScheduledEvent(id);
        }
        else
        {
            f.Guild.CancelScheduledEvent(id);
        }

        var (status, body) = await f.SendRawAsync(HttpMethod.Patch, "{}", $"/{id}");

        Assert.Equal((HttpStatusCode.BadRequest, 180000), (status, body.GetProperty("code").GetInt32()));
    }

    [Fact]
    [Parity(Patch)]
    [Parity("50035")]
    public async Task ModifyGuildScheduledEventAsync_ActiveEvent_FreezesTypeChannelAndStart()
    {
        await using var f = ScheduledEventTestContext.Create();
        var other = f.Guild.VoiceChannel("other");
        var id = f.Voice.ScheduledEvent("Talk", f.Alice, Start.AddHours(1));
        f.Guild.StartScheduledEvent(id);

        // SE9.
        Assert.Equal(
            ["scheduled_start_time GUILD_SCHEDULED_EVENT_INVALID"],
            await f.FieldErrorsAsync(() => f.ModifyAsync(id, options => options.ScheduledStartTime = Start.AddHours(2)))
        );
        Assert.Equal(
            ["channel_id GUILD_SCHEDULED_EVENT_INVALID"],
            await f.FieldErrorsAsync(() => f.ModifyAsync(id, options => options.ChannelId = other.Id))
        );
        Assert.Equal(["entity_type GUILD_SCHEDULED_EVENT_INVALID"], await f.FieldErrorsAsync(() => f.ModifyAsync(id, options =>
                {
                    options.EntityType = GuildScheduledEventEntityType.StageInstance;
                    options.ChannelId = f.Stage.Id;
                })));
        // The same values, and every other field, are accepted.
        var modified = await f.ModifyAsync(id, options =>
        {
            options.Name = "Renamed";
            options.ChannelId = f.Voice.Id;
            options.ScheduledStartTime = Start.AddHours(1);
            options.EntityType = GuildScheduledEventEntityType.Voice;
        });
        Assert.Equal("Renamed", modified.Name);
    }

    [Fact]
    [Parity(Patch)]
    [Parity("50035")]
    public async Task ModifyGuildScheduledEventAsync_ToExternal_TakesAnExplicitNullChannel()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = f.Voice.ScheduledEvent("Talk", f.Alice, Start.AddHours(1), Start.AddHours(2));
        const string Without = """{"entity_type":3,"entity_metadata":{"location":"Paris"}}""";
        const string With = """{"entity_type":3,"entity_metadata":{"location":"Paris"},"channel_id":null}""";

        // SE17: NetCord cannot write the null, so its conversion fails.
        Assert.Equal(["channel_id BASE_TYPE_REQUIRED"], await f.FieldErrorsAsync(() => f.ModifyAsync(id, options =>
                {
                    options.EntityType = GuildScheduledEventEntityType.External;
                    options.Metadata = new GuildScheduledEventMetadataProperties("Paris");
                })));
        var (refused, body) = await f.SendRawAsync(HttpMethod.Patch, Without, $"/{id}");
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Equal(["channel_id BASE_TYPE_REQUIRED"], FieldErrors(body));

        var (status, converted) = await f.SendRawAsync(HttpMethod.Patch, With, $"/{id}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(3, converted.GetProperty("entity_type").GetInt32());
        Assert.Equal(JsonValueKind.Null, converted.GetProperty("channel_id").ValueKind);
        Assert.Equal("Paris", converted.GetProperty("entity_metadata").GetProperty("location").GetString());
    }

    [Theory]
    [Parity(Patch)]
    [Parity("50035")]
    [InlineData("""{"entity_type":3,"channel_id":null}""", "entity_metadata.location BASE_TYPE_REQUIRED")]
    [InlineData("""{"entity_type":3,"channel_id":null,"entity_metadata":{"location":"Paris"}}""", "scheduled_end_time BASE_TYPE_REQUIRED")]
    public async Task ModifyGuildScheduledEventAsync_ToExternalWithoutItsFields_Returns50035(string body, string expected)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = f.Voice.ScheduledEvent("Talk", f.Alice, Start.AddHours(1));

        var (_, response) = await f.SendRawAsync(HttpMethod.Patch, body, $"/{id}");

        Assert.Equal([expected], FieldErrors(response));
    }

    [Fact]
    [Parity(Patch)]
    public async Task ModifyGuildScheduledEventAsync_FromExternalToVoice_DropsTheLocation()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);

        var missing = await f.FieldErrorsAsync(() =>
            f.ModifyAsync(id, options => options.EntityType = GuildScheduledEventEntityType.Voice)
        );
        var moved = await f.ModifyAsync(id, options =>
        {
            options.EntityType = GuildScheduledEventEntityType.Voice;
            options.ChannelId = f.Voice.Id;
        });

        Assert.Equal(["channel_id BASE_TYPE_REQUIRED"], missing);
        Assert.Equal((f.Voice.Id, null), (moved.ChannelId!.Value, moved.Location));
    }

    [Fact]
    [Parity(Patch)]
    [Parity("50035")]
    public async Task ModifyGuildScheduledEventAsync_DatesOutOfOrder_Returns50035()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);

        Assert.Equal(
            ["scheduled_start_time GUILD_SCHEDULED_EVENT_SCHEDULE_PAST"],
            await f.FieldErrorsAsync(() => f.ModifyAsync(id, options => options.ScheduledStartTime = Start.AddHours(-1)))
        );
        Assert.Equal(
            ["scheduled_end_time GUILD_SCHEDULED_EVENT_SCHEDULE_INVALID"],
            await f.FieldErrorsAsync(() => f.ModifyAsync(id, options => options.ScheduledStartTime = Start.AddHours(2)))
        );
        var (_, noEnd) = await f.SendRawAsync(HttpMethod.Patch, """{"scheduled_end_time":null}""", $"/{id}");
        Assert.Equal(["scheduled_end_time BASE_TYPE_REQUIRED"], FieldErrors(noEnd));
    }

    [Theory]
    [Parity(Patch)]
    [Parity(Delete)]
    [Parity("50013")]
    // The creator may do with CREATE_EVENTS what takes MANAGE_EVENTS on the event of another one (SE5).
    [InlineData(true, VoiceEvent | Permissions.CreateEvents, true)]
    [InlineData(true, VoiceEvent | Permissions.ManageEvents, true)]
    [InlineData(true, VoiceEvent, false)]
    [InlineData(false, VoiceEvent | Permissions.CreateEvents, false)]
    [InlineData(false, VoiceEvent | Permissions.ManageEvents, true)]
    [InlineData(false, Permissions.ViewChannel | Permissions.ManageEvents, false)]
    public async Task ModifyAndDelete_Permissions_DependOnTheCreator(bool own, Permissions permissions, bool allowed)
    {
        await using var f = ScheduledEventTestContext.Create(permissions);
        var id = own
            ? f.Voice.ScheduledEvent("Mine", f.Discord.ApplicationId, Start.AddHours(1))
            : f.Voice.ScheduledEvent("Theirs", f.Alice, Start.AddHours(1));

        if (allowed)
        {
            await f.ModifyAsync(id, options => options.Name = "x");
            await f.DeleteAsync(id);
        }
        else
        {
            await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => f.ModifyAsync(id, options => options.Name = "x"));
            await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => f.DeleteAsync(id));
        }
    }

    [Fact]
    [Parity(Patch)]
    [Parity("10003")]
    [Parity("50013")]
    public async Task ModifyGuildScheduledEventAsync_ChangingTheChannel_ResolvesItThenJudgesTheArrival()
    {
        await using var f = ScheduledEventTestContext.Create(VoiceEvent | Permissions.ManageEvents);
        var closed = f.Guild.VoiceChannel("closed");
        closed.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.Connect);
        var hidden = f.Guild.VoiceChannel("hidden");
        hidden.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);
        var id = f.Voice.ScheduledEvent("Talk", f.Alice, Start.AddHours(1));

        await RefusedAsync(HttpStatusCode.NotFound, 10003, () => f.ModifyAsync(id, options => options.ChannelId = 424242));
        await RefusedAsync(HttpStatusCode.BadRequest, 50024, () => f.ModifyAsync(id, options => options.ChannelId = f.General.Id));
        // SE3: a channel of arrival the bot does not see or enter is not 50001.
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => f.ModifyAsync(id, options => options.ChannelId = closed.Id));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => f.ModifyAsync(id, options => options.ChannelId = hidden.Id));
        Assert.Equal(f.Voice.Id, (await f.GetAsync(id)).ChannelId);
    }

    [Fact]
    [Parity(Patch)]
    [Parity("50001")]
    [Parity("10070")]
    public async Task ModifyAndDelete_UnseenOrUnknownEvent_AreRefusedBeforeAnything()
    {
        await using var f = ScheduledEventTestContext.Create(VoiceEvent);
        var hidden = f.Voice.ScheduledEvent("hidden", f.Alice, Start.AddHours(1));
        f.Guild.CancelScheduledEvent(hidden);
        f.Voice.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);

        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () => f.ModifyAsync(hidden, options => options.Name = "x"));
        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () => f.DeleteAsync(hidden));
        await RefusedAsync(HttpStatusCode.NotFound, 10070, () => f.ModifyAsync(424242, options => options.Name = "x"));
        await RefusedAsync(HttpStatusCode.NotFound, 10070, () => f.DeleteAsync(424242));
    }

    [Theory]
    [Parity(Delete)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteGuildScheduledEventAsync_AnyStatus_RemovesTheEvent(bool finished)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);
        if (finished)
        {
            f.Guild.CancelScheduledEvent(id);
        }

        await f.DeleteAsync(id);

        Assert.Equal(HttpStatusCode.NoContent, f.Discord.Recorded.Requests[^1].StatusCode);
        await RefusedAsync(HttpStatusCode.NotFound, 10070, () => f.GetAsync(id));
        Assert.Empty(await f.ListAsync());
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("10070")]
    public async Task DeleteChannelAsync_RemovesItsEventsFinishedOnesToo()
    {
        await using var f = ScheduledEventTestContext.Create();
        var scheduled = f.Voice.ScheduledEvent("a", f.Alice, Start.AddHours(1));
        var finished = f.Voice.ScheduledEvent("b", f.Alice, Start.AddHours(1));
        f.Guild.CancelScheduledEvent(finished);
        var external = SeedExternal(f);

        await f.Rest.DeleteChannelAsync(f.Voice.Id, cancellationToken: Ct);

        await RefusedAsync(HttpStatusCode.NotFound, 10070, () => f.GetAsync(scheduled));
        await RefusedAsync(HttpStatusCode.NotFound, 10070, () => f.GetAsync(finished));
        Assert.Equal([external], (await f.ListAsync()).Select(item => item.Id));
    }
}
