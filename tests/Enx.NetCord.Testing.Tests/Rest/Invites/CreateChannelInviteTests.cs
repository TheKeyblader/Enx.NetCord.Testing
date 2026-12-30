using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Invites.InvitesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Invites;

/// <summary><c>POST /channels/{channel_id}/invites</c> (M4-REST-03) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class CreateChannelInviteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_NoProperties_CreatesAnInviteWithTheDefaultsAndPublishesInviteCreated()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var invite = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        Assert.Equal(8, invite.Code.Length);
        Assert.Equal((guild.Id, general.Id, discord.ApplicationId), (invite.Guild!.Id, invite.Channel!.Id, invite.Inviter!.Id));
        Assert.Equal(("Test", "general"), (invite.Guild.Name, ((TextGuildChannel)invite.Channel).Name));
        Assert.Equal((86400, 0, false, 0), (invite.MaxAge, invite.MaxUses, invite.Temporary, invite.Uses));
        Assert.Equal(VirtualTimeProvider.DefaultNow, invite.CreatedAt);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddDays(1), invite.ExpiresAt);
        Assert.Equal(invite.Code, (await rest.GetInviteAsync(invite.Code, cancellationToken: Ct)).Code);
        Assert.Equal([invite.Code], (await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct)).Select(i => i.Code));
        var created = Assert.IsType<InviteCreated>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.InviteCreate)));
        Assert.Equal(
            (invite.Code, guild.Id, general.Id, discord.ApplicationId),
            (created.Invite.Code, created.Invite.GuildId, created.Invite.ChannelId, created.Inviter!.Id)
        );
        discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/invites");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_Settings_AreStoredAndRendered()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties
            {
                MaxAge = 3600,
                MaxUses = 5,
                Temporary = true,
                Unique = true,
            },
            new RestRequestProperties { AuditLogReason = "for the raid" },
            Ct
        );

        Assert.Equal((3600, 5, true), (invite.MaxAge, invite.MaxUses, invite.Temporary));
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(1), invite.ExpiresAt);
        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[^1].StatusCode);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_MaxAgeZero_NeverExpires()
    {
        await using var discord = CreateWithClock(out var clock);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 0 }, cancellationToken: Ct);
        clock.Advance(TimeSpan.FromDays(3650));

        Assert.Null(invite.ExpiresAt);
        Assert.Equal(invite.Code, (await rest.GetInviteAsync(invite.Code, cancellationToken: Ct)).Code);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    // The reuse criteria of a "similar" invite are a hypothesis (UR-088).
    public async Task CreateGuildChannelInviteAsync_SimilarSettingsWithoutUnique_ReusesTheInviteAndPublishesNothing()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var first = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 3 }, cancellationToken: Ct);
        var second = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 3 }, cancellationToken: Ct);
        var other = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 4 }, cancellationToken: Ct);

        Assert.Equal(first.Code, second.Code);
        Assert.NotEqual(first.Code, other.Code);
        Assert.Equal(2, (await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct)).Count);
        Assert.Equal(2, Drain(subscription).OfType<InviteCreated>().Count());
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_Unique_CreatesAnotherInviteEvenWithTheSameSettings()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var random = discord.Seed.Guild("Other").TextChannel("random");
        using var rest = discord.CreateRestClient();

        var first = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { Unique = true }, cancellationToken: Ct);
        var second = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { Unique = true }, cancellationToken: Ct);
        var elsewhere = await rest.CreateGuildChannelInviteAsync(random.Id, cancellationToken: Ct);
        var again = await rest.CreateGuildChannelInviteAsync(random.Id, cancellationToken: Ct);

        Assert.NotEqual(first.Code, second.Code);
        Assert.NotEqual(first.Code, elsewhere.Code);
        Assert.Equal(elsewhere.Code, again.Code);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_AfterTheSimilarInviteExpired_CreatesANewOne()
    {
        await using var discord = CreateWithClock(out var clock);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var first = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 60 }, cancellationToken: Ct);
        clock.Advance(TimeSpan.FromSeconds(60));
        var second = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 60 }, cancellationToken: Ct);

        Assert.NotEqual(first.Code, second.Code);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddSeconds(60), second.CreatedAt);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_TwoIdenticalFakes_ProduceTheSameCodes()
    {
        static async Task<string[]> CodesAsync()
        {
            await using var discord = CreateWithClock(out _);
            var general = discord.Seed.Guild("Test").TextChannel("general");
            using var rest = discord.CreateRestClient();
            var first = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { Unique = true }, cancellationToken: Ct);
            var second = await rest.CreateGuildChannelInviteAsync(
                general.Id,
                new InviteProperties { Unique = true },
                cancellationToken: Ct
            );
            return [first.Code, second.Code];
        }

        var first = await CodesAsync();
        var second = await CodesAsync();

        Assert.Equal(first, second);
        Assert.NotEqual(first[0], first[1]);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    // An absent body meaning the defaults is a hypothesis (UR-088).
    public async Task CreateGuildChannelInviteAsync_EmptyObjectAndNullFields_UseTheDefaults()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.SendRequestAsync(HttpMethod.Post, Json("{}"), $"/channels/{general.Id}/invites", cancellationToken: Ct);
        await rest.SendRequestAsync(
            HttpMethod.Post,
            Json(
                """{"max_age":null,"max_uses":null,"temporary":null,"unique":null,"target_type":null,"target_user_id":null,"role_ids":null,"target_user_ids":null}"""
            ),
            $"/channels/{general.Id}/invites",
            cancellationToken: Ct
        );

        var invites = await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct);
        var invite = Assert.Single(invites);
        Assert.Equal((86400, 0, false), (invite.MaxAge, invite.MaxUses, invite.Temporary));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    // Max_age up to 5184000 (spec) rather than 604800 (docs) is a hypothesis (UR-088).
    public async Task CreateGuildChannelInviteAsync_BoundsOfMaxAgeAndMaxUses_AreAccepted()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var longest = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties
            {
                MaxAge = 5184000,
                MaxUses = 100,
                Unique = true,
            },
            cancellationToken: Ct
        );
        var overADocumentedWeek = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { MaxAge = 604801, Unique = true },
            cancellationToken: Ct
        );

        Assert.Equal((5184000, 100), (longest.MaxAge, longest.MaxUses));
        Assert.Equal(604801, overADocumentedWeek.MaxAge);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("50035")]
    [InlineData("""{"max_age":5184001}""", "max_age", "NUMBER_TYPE_MAX")]
    [InlineData("""{"max_age":-1}""", "max_age", "NUMBER_TYPE_MIN")]
    [InlineData("""{"max_age":"x"}""", "max_age", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"max_uses":101}""", "max_uses", "NUMBER_TYPE_MAX")]
    [InlineData("""{"max_uses":-1}""", "max_uses", "NUMBER_TYPE_MIN")]
    [InlineData("""{"temporary":"maybe"}""", "temporary", "BOOLEAN_TYPE_CONVERT")]
    [InlineData("""{"unique":[]}""", "unique", "BOOLEAN_TYPE_CONVERT")]
    [InlineData("""{"target_type":99}""", "target_type", "ENUM_TYPE_COERCE")]
    [InlineData("""{"target_type":1}""", "target_user_id", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"target_type":2}""", "target_application_id", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"target_user_id":"x"}""", "target_user_id", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"role_ids":{}}""", "role_ids", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"role_ids":["1","1"]}""", "role_ids", "BASE_TYPE_ARRAY_UNIQUE")]
    [InlineData("""{"target_user_ids":["x"]}""", "target_user_ids.0", "NUMBER_TYPE_COERCE")]
    public async Task CreateGuildChannelInviteAsync_InvalidBody_Returns50035(string body, string path, string code)
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json(body), $"/channels/{general.Id}/invites", cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, path.Split('.')));
        Assert.Equal(code, error.Code);
        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("50035")]
    [Parity("50109")]
    public async Task CreateGuildChannelInviteAsync_BodyThatIsNotAnObject_Returns50035Or50109()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var array = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("[]"), $"/channels/{general.Id}/invites", cancellationToken: Ct)
        );
        var malformed = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("{"), $"/channels/{general.Id}/invites", cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (array.StatusCode, array.Error!.Code));
        Assert.Contains("MODEL_TYPE_CONVERT", discord.Recorded.Requests[^2].ResponseBody!.Value.GetRawText());
        Assert.Equal((HttpStatusCode.BadRequest, 50109), (malformed.StatusCode, malformed.Error!.Code));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("50109")]
    // Multipart bodies are not served yet (M4-REST-03B); the error is a hypothesis (UR-088).
    public async Task CreateGuildChannelInviteAsync_MultipartBodyWithATargetUsersFile_IsNotServedYet()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var content = new MultipartFormDataContent
        {
            { new StringContent("""{"max_uses":2}""", System.Text.Encoding.UTF8, "application/json"), "payload_json" },
            { new StringContent("1\n2\n"), "target_users_file", "target_users_file" },
        };

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, content, $"/channels/{general.Id}/invites", cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50109), (exception.StatusCode, exception.Error!.Code));
        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("10003")]
    [Parity("50001")]
    public async Task CreateGuildChannelInviteAsync_UnknownChannelAndChannelOfAGuildWithoutTheBot_Return10003And50001BeforeTheBodyIsRead()
    {
        await using var discord = CreateWithClock(out _);
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.CreateGuildChannelInviteAsync(424242, cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.CreateGuildChannelInviteAsync(elsewhere.Id, cancellationToken: Ct));
        var invalidBodyOnUnknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"max_age":"x"}"""), $"/channels/424242/invites", cancellationToken: Ct)
        );
        var invalidBodyOnDenied = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"max_age":"x"}"""), $"/channels/{elsewhere.Id}/invites", cancellationToken: Ct)
        );

        AssertError(unknown, HttpStatusCode.NotFound, 10003);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        AssertError(invalidBodyOnUnknown, HttpStatusCode.NotFound, 10003);
        AssertError(invalidBodyOnDenied, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("50003")]
    [Parity("50024")]
    // The codes for a DM and a category are hypotheses (UR-088).
    public async Task CreateGuildChannelInviteAsync_DmAndCategory_Return50003And50024()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("Info");
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        var inDm = await Assert.ThrowsAsync<RestException>(() => rest.CreateGuildChannelInviteAsync(dm.Id, cancellationToken: Ct));
        var inCategory = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelInviteAsync(category.Id, cancellationToken: Ct)
        );

        AssertError(inDm, HttpStatusCode.Forbidden, 50003);
        AssertError(inCategory, HttpStatusCode.BadRequest, 50024);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("10013")]
    [Parity("50024")]
    // The refusals of a target are hypotheses (UR-088).
    public async Task CreateGuildChannelInviteAsync_StreamTarget_NeedsAVoiceChannelAndAKnownUser()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge");
        var text = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            voice.Id,
            new InviteProperties { TargetType = InviteTargetType.Stream, TargetUserId = alice },
            cancellationToken: Ct
        );
        var onText = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelInviteAsync(
                text.Id,
                new InviteProperties { TargetType = InviteTargetType.Stream, TargetUserId = alice },
                cancellationToken: Ct
            )
        );
        var unknownUser = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelInviteAsync(
                voice.Id,
                new InviteProperties { TargetType = InviteTargetType.Stream, TargetUserId = 424242 },
                cancellationToken: Ct
            )
        );

        Assert.Equal((InviteTargetType.Stream, alice), (invite.TargetType, invite.TargetUser!.Id));
        AssertError(onText, HttpStatusCode.BadRequest, 50024);
        AssertError(unknownUser, HttpStatusCode.NotFound, 10013);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_EveryInvitableChannelType_Works()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        ulong[] channels =
        [
            guild.TextChannel("t").Id,
            guild.AnnouncementChannel("a").Id,
            guild.VoiceChannel("v").Id,
            guild.StageChannel("s").Id,
            guild.ForumChannel("f").Id,
        ];
        using var rest = discord.CreateRestClient();

        foreach (var channel in channels)
        {
            var invite = await rest.CreateGuildChannelInviteAsync(channel, cancellationToken: Ct);
            Assert.Equal(channel, invite.Channel!.Id);
        }
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_RefusedRequests_PublishNothing()
    {
        await using var discord = CreateWithClock(out _);
        var category = discord.Seed.Guild("Test").Category("Info");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await Assert.ThrowsAsync<RestException>(() => rest.CreateGuildChannelInviteAsync(category.Id, cancellationToken: Ct));
        await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"max_uses":500}"""), $"/channels/{category.Id}/invites", cancellationToken: Ct)
        );

        Assert.Empty(Drain(subscription));
    }
}
