using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Conformance.GuildFeatureShapes;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Stage instances driven through the real NetCord <see cref="RestClient"/> (<c>developers/resources/stage-instance.mdx</c>), with every
/// response checked against the OpenAPI contract. The statuses and the order of the refusals and the link with the stage event are
/// hypotheses, to confirm with UR-240.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class StageInstancesConformanceTests
{
    private const string Create = "POST /stage-instances";
    private const string Get = "GET /stage-instances/{channel_id}";
    private const string Modify = "PATCH /stage-instances/{channel_id}";
    private const string Delete = "DELETE /stage-instances/{channel_id}";

    private static readonly DateTimeOffset Start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageLifecycle_WithAndWithoutAScheduledEvent_ConformsToTheContract(bool withEvent)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        var alice = guild.Member("alice");
        ulong? eventId = withEvent ? stage.ScheduledEvent("Town hall", alice, DateTimeOffset.UnixEpoch.AddYears(100)) : null;
        using var rest = discord.CreateRestClient();

        await rest.CreateStageInstanceAsync(
            new StageInstanceProperties(stage.Id, "Town hall")
            {
                PrivacyLevel = StageInstancePrivacyLevel.GuildOnly,
                SendStartNotification = false,
                GuildScheduledEventId = eventId,
            },
            cancellationToken: Ct
        );
        await rest.ModifyStageInstanceAsync(stage.Id, options => options.Topic = "Questions", cancellationToken: Ct);
        var read = await rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct);
        await rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct);

        Assert.Equal("Questions", read.Topic);
        ContractAssert.Conforms(discord, Create, Get, Modify, Delete);
    }

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity("10067")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateStageInstanceAsync_LinkedOrNot_IsReadBackAndMovesItsScheduledEvent(bool linked)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        ulong? eventId = linked ? stage.ScheduledEvent("Town hall", guild.Member("alice"), Start.AddHours(1)) : null;
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateStageInstanceAsync(
            new StageInstanceProperties(stage.Id, "Questions") { GuildScheduledEventId = eventId },
            cancellationToken: Ct
        );
        var createdWire = LastBody(discord);
        var read = await rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct);
        var readWire = LastBody(discord);

        // stage-instance.mdx: privacy_level defaults to GUILD_ONLY.
        var expected = new StageValues(
            created.Id,
            guild.Id,
            stage.Id,
            "Questions",
            StageInstancePrivacyLevel.GuildOnly,
            DiscoverableDisabled: false
        );
        Assert.Equal(expected, Values(created));
        Assert.Equal(expected, Values(read));
        Same(createdWire, readWire);

        // NetCord does not expose guild_scheduled_event_id: it is read on the wire.
        var link = createdWire.GetProperty("guild_scheduled_event_id");
        Assert.Equal(eventId is { } id ? ThreadShape.Id(id) : null, link.GetString());

        // Opening the stage starts its event, whose entity_id it becomes (SI4, SE14, UR-240).
        await AssertEventAsync(GuildScheduledEventStatus.Active, created.Id);

        var modified = await rest.ModifyStageInstanceAsync(
            stage.Id,
            options =>
            {
                options.Topic = "Answers";
                options.PrivacyLevel = StageInstancePrivacyLevel.Public;
            },
            cancellationToken: Ct
        );
        var modifiedWire = LastBody(discord);
        var reread = await rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct);

        var renamed = expected with { Topic = "Answers", PrivacyLevel = StageInstancePrivacyLevel.Public };
        Assert.Equal(renamed, Values(modified));
        Assert.Equal(renamed, Values(reread));
        Same(modifiedWire, LastBody(discord));

        await rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct);

        // Closing it completes the event (SI6, UR-240).
        await AssertEventAsync(GuildScheduledEventStatus.Completed, entityId: null);
        await RefusedAsync(discord, () => rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct), HttpStatusCode.NotFound, 10067);
        ContractAssert.Conforms(discord, Create, Get, Modify, Delete);

        async Task AssertEventAsync(GuildScheduledEventStatus status, ulong? entityId)
        {
            if (eventId is not { } scheduled)
            {
                return;
            }

            var e = await rest.GetGuildScheduledEventAsync(guild.Id, scheduled, cancellationToken: Ct);
            Assert.Equal((status, entityId), (e.Status, e.EntityId));
        }
    }

    [Fact]
    [Parity(Get)]
    [Parity("PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}")]
    public async Task GetStageInstanceAsync_OpenedByItsStartedEvent_CarriesItsNameAndItsId()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        using var rest = discord.CreateRestClient();
        var e = await rest.CreateGuildScheduledEventAsync(
            guild.Id,
            new GuildScheduledEventProperties(
                "Town hall",
                GuildScheduledEventPrivacyLevel.GuildOnly,
                Start.AddHours(1),
                GuildScheduledEventEntityType.StageInstance
            )
            {
                ChannelId = stage.Id,
            },
            cancellationToken: Ct
        );

        var active = await rest.ModifyGuildScheduledEventAsync(
            guild.Id,
            e.Id,
            options => options.Status = GuildScheduledEventStatus.Active,
            cancellationToken: Ct
        );
        var read = await rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct);

        // The stage opened by its event takes the name of the event (SI5, UR-240).
        Assert.Equal(
            new StageValues(
                active.EntityId!.Value,
                guild.Id,
                stage.Id,
                "Town hall",
                StageInstancePrivacyLevel.GuildOnly,
                DiscoverableDisabled: false
            ),
            Values(read)
        );
        Assert.Equal(ThreadShape.Id(e.Id), LastBody(discord).GetProperty("guild_scheduled_event_id").GetString());
        ContractAssert.Conforms(discord, Get);
    }

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity("PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}")]
    [Parity("10003")]
    [Parity("10067")]
    [Parity("10070")]
    [Parity("50001")]
    [Parity("50013")]
    [Parity("50024")]
    [Parity("50035")]
    [Parity("150006")]
    [Parity("180002")]
    [InlineData("unknown channel", HttpStatusCode.NotFound, 10003, Create)]
    [InlineData("not a stage channel", HttpStatusCode.BadRequest, 50024, Create)]
    [InlineData("already open", HttpStatusCode.BadRequest, 150006, Create)]
    [InlineData("unknown event", HttpStatusCode.NotFound, 10070, Create)]
    [InlineData("event of another channel", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData("topic too long", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData(
        "event start on an open stage",
        HttpStatusCode.BadRequest,
        180002,
        "PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}"
    )]
    [InlineData("not a moderator", HttpStatusCode.Forbidden, 50013, Create)]
    [InlineData("guild without the bot", HttpStatusCode.Forbidden, 50001, Get)]
    [InlineData("read without stage", HttpStatusCode.NotFound, 10067, Get)]
    [InlineData("modify without stage", HttpStatusCode.NotFound, 10067, Modify)]
    [InlineData("delete without stage", HttpStatusCode.NotFound, 10067, Delete)]
    // The spec gives the error envelope, not the status nor the choice of the code. The statuses (SI1), the channel without a stage or of
    // another type (SI2), the order of the checks (SI3), the linked event (SI4) and the start on an open stage (SI5) are hypotheses, UR-240.
    public async Task StageInstanceRequest_Refused_AnswersTheErrorEnvelopeOfTheSpec(
        string refusal,
        HttpStatusCode status,
        int code,
        string operation
    )
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild(
            "Test",
            withBot: refusal != "guild without the bot",
            botPermissions: refusal == "not a moderator" ? Permissions.ViewChannel | Permissions.Connect : Permissions.Administrator
        );
        var text = guild.TextChannel("general");
        var stage = guild.StageChannel("stage");
        var other = guild.StageChannel("other");
        var eventId = other.ScheduledEvent("Elsewhere", guild.Member("alice"), Start.AddHours(1));
        var here = stage.ScheduledEvent("Here", guild.Member("bob"), Start.AddHours(1));
        if (refusal is "already open" or "event start on an open stage")
        {
            stage.OpenStage("Open");
        }

        using var rest = discord.CreateRestClient();

        Task Request() =>
            refusal switch
            {
                "unknown channel" => CreateAsync(424242),
                "not a stage channel" => CreateAsync(text.Id),
                "already open" or "not a moderator" => CreateAsync(stage.Id),
                "unknown event" => CreateAsync(stage.Id, 424242),
                "event of another channel" => CreateAsync(stage.Id, eventId),
                "topic too long" => rest.CreateStageInstanceAsync(
                    new StageInstanceProperties(stage.Id, new string('x', 121)),
                    cancellationToken: Ct
                ),
                "event start on an open stage" => rest.ModifyGuildScheduledEventAsync(
                    guild.Id,
                    here,
                    options => options.Status = GuildScheduledEventStatus.Active,
                    cancellationToken: Ct
                ),
                "guild without the bot" or "read without stage" => rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct),
                "modify without stage" => rest.ModifyStageInstanceAsync(stage.Id, o => o.Topic = "x", cancellationToken: Ct),
                "delete without stage" => rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct),
                _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown case."),
            };

        Task CreateAsync(ulong channelId, ulong? scheduledEventId = null) =>
            rest.CreateStageInstanceAsync(
                new StageInstanceProperties(channelId, "Questions") { GuildScheduledEventId = scheduledEventId },
                cancellationToken: Ct
            );

        var body = await RefusedAsync(discord, Request, status, code);

        if (code == 50035)
        {
            Assert.Equal([refusal == "topic too long" ? "topic" : "guild_scheduled_event_id"], ErrorFields(body));
        }

        ContractAssert.Conforms(discord, operation);
    }
}
