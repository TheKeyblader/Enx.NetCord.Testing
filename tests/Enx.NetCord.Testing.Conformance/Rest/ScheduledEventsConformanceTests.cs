using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Conformance.GuildFeatureShapes;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Guild scheduled events driven through the real NetCord <see cref="RestClient"/>
/// (<c>developers/resources/guild-scheduled-event.mdx</c>), with every response checked against the OpenAPI contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ScheduledEventsConformanceTests
{
    private const string List = "GET /guilds/{guild_id}/scheduled-events";
    private const string Create = "POST /guilds/{guild_id}/scheduled-events";
    private const string Get = "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Modify = "PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Users = "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users";

    private static readonly DateTimeOffset Start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(List)]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [InlineData(GuildScheduledEventEntityType.External)]
    [InlineData(GuildScheduledEventEntityType.Voice)]
    [InlineData(GuildScheduledEventEntityType.StageInstance)]
    public async Task ScheduledEvent_Lifecycle_ConformsToTheContract(GuildScheduledEventEntityType type)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge");
        var stage = guild.StageChannel("stage");
        using var rest = discord.CreateRestClient();
        var properties = new GuildScheduledEventProperties("Meetup", GuildScheduledEventPrivacyLevel.GuildOnly, Start.AddHours(1), type)
        {
            Description = "Bring snacks.",
        };
        if (type == GuildScheduledEventEntityType.External)
        {
            properties.Metadata = new GuildScheduledEventMetadataProperties("Paris");
            properties.ScheduledEndTime = Start.AddHours(2);
        }
        else
        {
            properties.ChannelId = type == GuildScheduledEventEntityType.Voice ? voice.Id : stage.Id;
        }

        var created = await rest.CreateGuildScheduledEventAsync(guild.Id, properties, cancellationToken: Ct);
        var listed = await rest.GetGuildScheduledEventsAsync(guild.Id, true, cancellationToken: Ct);
        var read = await rest.GetGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);
        var active = await rest.ModifyGuildScheduledEventAsync(
            guild.Id,
            created.Id,
            options => options.Status = GuildScheduledEventStatus.Active,
            cancellationToken: Ct
        );
        await rest.DeleteGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);

        Assert.Equal(created.Id, Assert.Single(listed).Id);
        Assert.Equal((created.Id, type), (read.Id, read.EntityType));
        Assert.Equal(GuildScheduledEventStatus.Active, active.Status);
        ContractAssert.Conforms(discord, List, Create, Get, Modify, Delete);
    }

    [Theory]
    [Parity(Users)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScheduledEventUsers_WithAndWithoutMember_ConformToTheContract(bool withMember)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var id = guild.ScheduledEvent("Meetup", alice, "Paris", Start.AddHours(1), Start.AddHours(2));
        guild.SubscribeToScheduledEvent(id, alice);
        guild.SubscribeToScheduledEvent(id, bob);
        guild.RemoveMember(bob);
        using var rest = discord.CreateRestClient();

        var users = await rest.GetGuildScheduledEventUsersAsync(guild.Id, id, new() { WithGuildUsers = withMember }).ToListAsync(Ct);

        Assert.Equal([alice, bob], users.Select(user => user.User.Id));
        Assert.Equal(withMember, users[0].User is GuildUser);
        ContractAssert.Conforms(discord, Users);
    }

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(List)]
    [InlineData(GuildScheduledEventEntityType.External, false)]
    [InlineData(GuildScheduledEventEntityType.External, true)]
    [InlineData(GuildScheduledEventEntityType.Voice, false)]
    [InlineData(GuildScheduledEventEntityType.Voice, true)]
    [InlineData(GuildScheduledEventEntityType.StageInstance, false)]
    [InlineData(GuildScheduledEventEntityType.StageInstance, true)]
    public async Task CreateGuildScheduledEventAsync_WithAndWithoutOptionalFields_IsReadBackWithTheSameValues(
        GuildScheduledEventEntityType type,
        bool optionalFields
    )
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var channelId = ChannelOf(guild, type);
        using var rest = discord.CreateRestClient();
        var bot = await rest.GetCurrentUserAsync(cancellationToken: Ct);
        var external = type == GuildScheduledEventEntityType.External;
        var properties = Properties(type, channelId);
        DateTimeOffset? end = external || optionalFields ? Start.AddHours(2) : null;
        properties.ScheduledEndTime = end;
        if (optionalFields)
        {
            properties.Description = "Bring snacks.";
            properties.Image = new ImageProperties(ImageFormat.Png, new byte[] { 137, 80, 78, 71 });
        }

        var created = await rest.CreateGuildScheduledEventAsync(guild.Id, properties, cancellationToken: Ct);
        var createdWire = LastBody(discord);
        var read = await rest.GetGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);
        var readWire = LastBody(discord);
        var counted = await rest.GetGuildScheduledEventAsync(guild.Id, created.Id, withUserCount: true, cancellationToken: Ct);
        var countedWire = LastBody(discord);
        var listed = Assert.Single(await rest.GetGuildScheduledEventsAsync(guild.Id, cancellationToken: Ct));
        var listedWire = Assert.Single(LastBody(discord).EnumerateArray());
        var listedWithCount = Assert.Single(await rest.GetGuildScheduledEventsAsync(guild.Id, true, cancellationToken: Ct));

        var expected = new GuildFeatureShapes.EventValues(
            created.Id,
            guild.Id,
            channelId,
            bot.Id,
            bot.Id,
            bot.Username,
            "Meetup",
            optionalFields ? "Bring snacks." : null,
            Start.AddHours(1),
            end,
            GuildScheduledEventPrivacyLevel.GuildOnly,
            GuildScheduledEventStatus.Scheduled,
            type,
            EntityId: null,
            Location: external ? "Paris" : null,
            read.CoverImageHash,
            Recurs: false
        );
        Assert.All([created, read, counted, listed, listedWithCount], e => Assert.Equal(expected, GuildFeatureShapes.Values(e)));
        Assert.Equal(optionalFields, read.HasCoverImage);

        // guild-scheduled-event.mdx: user_count is only there when with_user_count asks for it.
        Assert.Equal(
            (null, null, 0, null, 0),
            (created.UserCount, read.UserCount, counted.UserCount, listed.UserCount, listedWithCount.UserCount)
        );
        Same(createdWire, readWire);
        Same(createdWire, listedWire);
        Assert.False(createdWire.TryGetProperty("user_count", out _));
        Assert.Equal(0, countedWire.GetProperty("user_count").GetInt32());

        // Each entity type has a schema of its own.
        ThreadShape.Conforms(createdWire, SchemaOf(type));
        ContractAssert.Conforms(discord, Create, Get, List);
    }

    [Theory]
    [Parity(Modify)]
    [Parity(Get)]
    [Parity(List)]
    [InlineData(GuildScheduledEventEntityType.External, false)]
    [InlineData(GuildScheduledEventEntityType.External, true)]
    [InlineData(GuildScheduledEventEntityType.Voice, false)]
    [InlineData(GuildScheduledEventEntityType.Voice, true)]
    [InlineData(GuildScheduledEventEntityType.StageInstance, false)]
    [InlineData(GuildScheduledEventEntityType.StageInstance, true)]
    public async Task ModifyGuildScheduledEventAsync_EveryStatus_KeepsItsShapeAndLeavesTheListOnceOver(
        GuildScheduledEventEntityType type,
        bool canceled
    )
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var channelId = ChannelOf(guild, type);
        using var rest = discord.CreateRestClient();
        var properties = Properties(type, channelId);
        if (type == GuildScheduledEventEntityType.External)
        {
            properties.ScheduledEndTime = Start.AddHours(2);
        }

        var created = await rest.CreateGuildScheduledEventAsync(guild.Id, properties, cancellationToken: Ct);

        GuildScheduledEventStatus[] path = canceled
            ? [GuildScheduledEventStatus.Canceled]
            : [GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Completed];
        foreach (var status in path)
        {
            var modified = await rest.ModifyGuildScheduledEventAsync(
                guild.Id,
                created.Id,
                options => options.Status = status,
                cancellationToken: Ct
            );
            var modifiedWire = LastBody(discord);
            var read = await rest.GetGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);
            var readWire = LastBody(discord);
            var listed = await rest.GetGuildScheduledEventsAsync(guild.Id, cancellationToken: Ct);

            Assert.Equal(
                GuildFeatureShapes.Values(created) with
                {
                    Status = status,
                    EntityId = modified.EntityId,
                },
                GuildFeatureShapes.Values(modified)
            );
            Assert.Equal(GuildFeatureShapes.Values(modified), GuildFeatureShapes.Values(read));
            Same(modifiedWire, readWire);
            ThreadShape.Conforms(readWire, SchemaOf(type));
            Assert.Equal(status == GuildScheduledEventStatus.Active ? [created.Id] : [], listed.Select(e => e.Id));

            // entity_id: the stage instance of an active stage event, nothing for the others (UR-240).
            if (type == GuildScheduledEventEntityType.StageInstance && status == GuildScheduledEventStatus.Active)
            {
                var stage = await rest.GetStageInstanceAsync(channelId!.Value, cancellationToken: Ct);
                Assert.Equal(stage.Id, read.EntityId);
            }
            else
            {
                Assert.Null(read.EntityId);
            }
        }

        ContractAssert.Conforms(discord, Create, Modify, Get, List);
    }

    [Theory]
    [Parity(Modify)]
    [Parity(Get)]
    [InlineData(GuildScheduledEventEntityType.Voice, GuildScheduledEventEntityType.StageInstance)]
    [InlineData(GuildScheduledEventEntityType.External, GuildScheduledEventEntityType.Voice)]
    public async Task ModifyGuildScheduledEventAsync_EveryField_IsReadBackWithTheSameValues(
        GuildScheduledEventEntityType from,
        GuildScheduledEventEntityType to
    )
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var origin = ChannelOf(guild, from);
        var destination = ChannelOf(guild, to);
        using var rest = discord.CreateRestClient();
        var properties = Properties(from, origin);
        if (from == GuildScheduledEventEntityType.External)
        {
            properties.ScheduledEndTime = Start.AddHours(2);
        }

        var created = await rest.CreateGuildScheduledEventAsync(guild.Id, properties, cancellationToken: Ct);

        var modified = await rest.ModifyGuildScheduledEventAsync(
            guild.Id,
            created.Id,
            options =>
            {
                options.EntityType = to;
                options.ChannelId = destination;
                options.Name = "Renamed";
                options.Description = "New description.";
                options.ScheduledStartTime = Start.AddHours(3);
                options.ScheduledEndTime = Start.AddHours(4);
                options.PrivacyLevel = GuildScheduledEventPrivacyLevel.GuildOnly;
                options.Image = new ImageProperties(ImageFormat.Png, new byte[] { 137, 80, 78, 71 });
            },
            cancellationToken: Ct
        );
        var modifiedWire = LastBody(discord);
        var read = await rest.GetGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);
        var readWire = LastBody(discord);

        var expected = GuildFeatureShapes.Values(created) with
        {
            EntityType = to,
            ChannelId = destination,
            Name = "Renamed",
            Description = "New description.",
            Start = Start.AddHours(3),
            End = Start.AddHours(4),
            Location = null,
            ImageHash = modified.CoverImageHash,
        };
        Assert.NotNull(modified.CoverImageHash);
        Assert.Equal(expected, GuildFeatureShapes.Values(modified));
        Assert.Equal(expected, GuildFeatureShapes.Values(read));
        Same(modifiedWire, readWire);
        ThreadShape.Conforms(readWire, SchemaOf(to));
        ContractAssert.Conforms(discord, Create, Modify, Get);
    }

    [Fact]
    [Parity(Users)]
    [Parity(Get)]
    public async Task GetGuildScheduledEventUsersAsync_WithMember_GivesTheSeededValuesAcrossPagesAndTheCountFollows()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("fan");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        guild.SetMemberNickname(alice, "Ally");
        guild.SetMemberRoles(alice, [role]);
        var id = guild.ScheduledEvent("Meetup", alice, "Paris", Start.AddHours(1), Start.AddHours(2));
        guild.SubscribeToScheduledEvent(id, bob);
        guild.SubscribeToScheduledEvent(id, alice);
        using var rest = discord.CreateRestClient();

        var users = await rest.GetGuildScheduledEventUsersAsync(guild.Id, id, new() { WithGuildUsers = true, BatchSize = 1 })
            .ToListAsync(Ct);
        var pages = discord.Recorded.Requests.Count;
        var two = await rest.GetGuildScheduledEventAsync(guild.Id, id, withUserCount: true, cancellationToken: Ct);
        guild.UnsubscribeFromScheduledEvent(id, bob);
        var one = await rest.GetGuildScheduledEventAsync(guild.Id, id, withUserCount: true, cancellationToken: Ct);

        Assert.True(pages > 1, "The users were expected across several pages.");
        Assert.All(users, user => Assert.Equal(id, user.ScheduledEventId));
        Assert.Equal([(alice, "alice"), (bob, "bob")], users.Select(user => (user.User.Id, user.User.Username)));
        var member = Assert.IsType<GuildUser>(users[0].User);
        Assert.Equal((guild.Id, "Ally"), (member.GuildId, member.Nickname));
        Assert.Equal([role], member.RoleIds);
        Assert.Equal((2, 1), (two.UserCount, one.UserCount));
        ContractAssert.Conforms(discord, Users, Get);
    }

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity(Users)]
    [Parity("10003")]
    [Parity("10070")]
    [Parity("30038")]
    [Parity("50001")]
    [Parity("50013")]
    [Parity("50024")]
    [Parity("50035")]
    [Parity("180000")]
    [InlineData("get unknown event", HttpStatusCode.NotFound, 10070, Get)]
    [InlineData("modify unknown event", HttpStatusCode.NotFound, 10070, Modify)]
    [InlineData("delete unknown event", HttpStatusCode.NotFound, 10070, Delete)]
    [InlineData("users of unknown event", HttpStatusCode.NotFound, 10070, Users)]
    [InlineData("unknown channel", HttpStatusCode.NotFound, 10003, Create)]
    [InlineData("wrong channel type", HttpStatusCode.BadRequest, 50024, Create)]
    [InlineData("external without its fields", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData("start in the past", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData("end before start", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData("forbidden transition", HttpStatusCode.BadRequest, 50035, Modify)]
    [InlineData("finished event", HttpStatusCode.BadRequest, 180000, Modify)]
    [InlineData("hundred events", HttpStatusCode.BadRequest, 30038, Create)]
    [InlineData("missing permission", HttpStatusCode.Forbidden, 50013, Create)]
    [InlineData("guild without the bot", HttpStatusCode.Forbidden, 50001, Get)]
    public async Task ScheduledEventRequest_Refused_AnswersTheErrorEnvelopeOfTheSpec(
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
            botPermissions: refusal == "missing permission" ? Permissions.ViewChannel : Permissions.Administrator
        );
        var alice = guild.Member("alice");
        var text = guild.TextChannel("general");
        var id = guild.ScheduledEvent("Meetup", alice, "Paris", Start.AddHours(1), Start.AddHours(2));
        if (refusal == "finished event")
        {
            guild.CancelScheduledEvent(id);
        }

        if (refusal == "hundred events")
        {
            for (var i = 1; i < 100; i++)
            {
                guild.ScheduledEvent($"Meetup {i}", alice, "Paris", Start.AddHours(1), Start.AddHours(2));
            }
        }

        using var rest = discord.CreateRestClient();
        var external = Properties(GuildScheduledEventEntityType.External, channelId: null);
        external.ScheduledEndTime = Start.AddHours(2);

        Task Request() =>
            refusal switch
            {
                "get unknown event" or "guild without the bot" => rest.GetGuildScheduledEventAsync(
                    guild.Id,
                    refusal == "guild without the bot" ? id : 424242,
                    cancellationToken: Ct
                ),
                "modify unknown event" => rest.ModifyGuildScheduledEventAsync(guild.Id, 424242, o => o.Name = "x", cancellationToken: Ct),
                "delete unknown event" => rest.DeleteGuildScheduledEventAsync(guild.Id, 424242, cancellationToken: Ct),
                "users of unknown event" => rest.GetGuildScheduledEventUsersAsync(guild.Id, 424242).ToListAsync(Ct).AsTask(),
                "unknown channel" => CreateAsync(Properties(GuildScheduledEventEntityType.Voice, 424242)),
                "wrong channel type" => CreateAsync(Properties(GuildScheduledEventEntityType.Voice, text.Id)),
                "external without its fields" => CreateAsync(Properties(GuildScheduledEventEntityType.External, null, location: null)),
                "start in the past" => CreateAsync(Dated(Start.AddHours(-1), Start.AddHours(2))),
                "end before start" => CreateAsync(Dated(Start.AddHours(2), Start.AddHours(1))),
                "forbidden transition" => rest.ModifyGuildScheduledEventAsync(
                    guild.Id,
                    id,
                    o => o.Status = GuildScheduledEventStatus.Completed,
                    cancellationToken: Ct
                ),
                "finished event" => rest.ModifyGuildScheduledEventAsync(guild.Id, id, o => o.Name = "x", cancellationToken: Ct),
                "hundred events" or "missing permission" => CreateAsync(external),
                _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown case."),
            };

        Task CreateAsync(GuildScheduledEventProperties properties) =>
            rest.CreateGuildScheduledEventAsync(guild.Id, properties, cancellationToken: Ct);

        GuildScheduledEventProperties Dated(DateTimeOffset start, DateTimeOffset end) =>
            new("Meetup", GuildScheduledEventPrivacyLevel.GuildOnly, start, GuildScheduledEventEntityType.External)
            {
                Metadata = new("Paris"),
                ScheduledEndTime = end,
            };

        var body = await GuildFeatureShapes.RefusedAsync(discord, Request, status, code);

        string[] fields = refusal switch
        {
            "external without its fields" => ["entity_metadata.location"],
            "start in the past" => ["scheduled_start_time"],
            "end before start" => ["scheduled_end_time"],
            "forbidden transition" => ["status"],
            _ => [],
        };
        if (code == 50035)
        {
            Assert.Equal(fields, GuildFeatureShapes.ErrorFields(body));
        }

        ContractAssert.Conforms(discord, operation);
    }

    private static ulong? ChannelOf(SeededGuild guild, GuildScheduledEventEntityType type) =>
        type switch
        {
            GuildScheduledEventEntityType.Voice => guild.VoiceChannel("lounge").Id,
            GuildScheduledEventEntityType.StageInstance => guild.StageChannel("stage").Id,
            _ => null,
        };

    private static GuildScheduledEventProperties Properties(
        GuildScheduledEventEntityType type,
        ulong? channelId,
        string? location = "Paris"
    ) =>
        new("Meetup", GuildScheduledEventPrivacyLevel.GuildOnly, Start.AddHours(1), type)
        {
            ChannelId = channelId,
            Metadata =
                type == GuildScheduledEventEntityType.External && location is not null
                    ? new GuildScheduledEventMetadataProperties(location)
                    : null,
        };

    private static string SchemaOf(GuildScheduledEventEntityType type) =>
        type switch
        {
            GuildScheduledEventEntityType.External => "ExternalScheduledEventResponse",
            GuildScheduledEventEntityType.Voice => "VoiceScheduledEventResponse",
            _ => "StageScheduledEventResponse",
        };
}
