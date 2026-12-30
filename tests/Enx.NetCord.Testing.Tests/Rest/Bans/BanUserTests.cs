using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Bans;

/// <summary><c>PUT /guilds/{guild_id}/bans/{user_id}</c> (M1-REST-09) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class BanUserTests
{
    private static readonly DateTimeOffset Now = VirtualTimeProvider.DefaultNow;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_Member_RemovesTheMembershipRecordsTheReasonAndPublishesTheFactsInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.BanGuildUserAsync(
            guild.Id,
            alice,
            properties: new RestRequestProperties { AuditLogReason = "spam & ads é" },
            cancellationToken: Ct
        );

        var ban = await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct);
        Assert.Equal((alice, "spam & ads é"), (ban.User.Id, ban.Reason));
        var gone = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct));
        AssertError(gone, HttpStatusCode.NotFound, 10007);
        Assert.NotNull(discord.State.FindUser(alice)); // the user stays, only the membership goes
        var facts = Drain(subscription);
        var removed = Assert.IsType<MemberRemoved>(facts[0]);
        var added = Assert.IsType<BanAdded>(facts[1]);
        Assert.IsType<AuditLogEntryCreated>(facts[2]);
        Assert.Equal(3, facts.Count);
        Assert.Equal((alice, guild.Id), (removed.Member.UserId, removed.Member.GuildId));
        Assert.Equal(
            (guild.Id, alice, "spam & ads é", "alice"),
            (added.Ban.GuildId, added.Ban.UserId, added.Ban.Reason, added.User.Username)
        );
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[0].StatusCode);
        Assert.True(removed.Number < added.Number);
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_UserWhoIsNotAMember_BansThemAndPublishesOnlyBanAdded()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stranger = discord.Seed.User("stranger");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.BanGuildUserAsync(guild.Id, stranger, cancellationToken: Ct);

        var ban = await rest.GetGuildBanAsync(guild.Id, stranger, cancellationToken: Ct);
        Assert.Null(ban.Reason);
        Assert.Equal([typeof(BanAdded), typeof(AuditLogEntryCreated)], Drain(subscription).Select(fact => fact.GetType()));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_DeleteMessageSeconds_DeletesTheRecentMessagesOfTheUserInTheGuildOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var random = guild.TextChannel("random");
        var elsewhere = discord.Seed.Guild("Elsewhere").TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var old = general.Message("old", alice, IdAt(Now - TimeSpan.FromHours(2), 1));
        var edge = general.Message("edge", alice, IdAt(Now - TimeSpan.FromHours(1), 2));
        var recent = general.Message("recent", alice, IdAt(Now - TimeSpan.FromMinutes(30), 3));
        var inRandom = random.Message("random", alice, IdAt(Now - TimeSpan.FromMinutes(10), 4));
        var bobs = general.Message("bob", bob, IdAt(Now - TimeSpan.FromMinutes(10), 5));
        var inAnotherGuild = elsewhere.Message("other guild", alice, IdAt(Now - TimeSpan.FromMinutes(10), 6));
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.BanGuildUserAsync(guild.Id, alice, 3600, cancellationToken: Ct);

        var remainingInGeneral = await rest.GetMessagesAsync(general.Id).Select(m => m.Id).ToListAsync(Ct);
        Assert.Equal([bobs, old], remainingInGeneral); // newest first; the message sent exactly delete_message_seconds ago is deleted
        Assert.Empty(await rest.GetMessagesAsync(random.Id).ToListAsync(Ct));
        Assert.NotNull(discord.State.FindMessage(elsewhere.Id, inAnotherGuild));
        var facts = Drain(subscription);
        Assert.IsType<MemberRemoved>(facts[0]);
        Assert.IsType<BanAdded>(facts[1]);
        Assert.IsType<AuditLogEntryCreated>(facts[4]); // the entry of the ban, after the purge; the purge has none
        Assert.Equal(5, facts.Count);
        var bulk = Assert.IsType<MessagesBulkDeleted>(facts[2]); // two messages in #general: MESSAGE_DELETE_BULK (UR-027)
        Assert.Equal((guild.Id, general.Id), (bulk.GuildId, bulk.ChannelId));
        Assert.Equal([edge, recent], bulk.MessageIds.AsEnumerable());
        var single = Assert.IsType<MessageDeleted>(facts[3]); // one message in #random: MESSAGE_DELETE
        Assert.Equal((random.Id, inRandom), (single.ChannelId, single.MessageId));
        Assert.Equal(3600, discord.Recorded.Requests[0].RequestBody!.Value.GetProperty("delete_message_seconds").GetInt32());
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_WithoutDeleteMessageSeconds_KeepsTheMessages()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("kept", alice, IdAt(Now - TimeSpan.FromMinutes(1), 1));
        using var rest = discord.CreateRestClient();

        await rest.BanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        Assert.Equal(message, Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Id);
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task SendRequest_DeprecatedDeleteMessageDays_CountsDaysOfSeconds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var yesterday = general.Message("yesterday", alice, IdAt(Now - TimeSpan.FromHours(20), 1));
        var lastWeek = general.Message("last week", alice, IdAt(Now - TimeSpan.FromDays(3), 2));
        using var rest = discord.CreateRestClient();

        await rest.SendRequestAsync(
            HttpMethod.Put,
            Json("""{"delete_message_days":1}"""),
            $"/guilds/{guild.Id}/bans/{alice}",
            cancellationToken: Ct
        );

        Assert.Equal(lastWeek, Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Id);
        Assert.Null(discord.State.FindMessage(general.Id, yesterday));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task SendRequest_BothDeleteFieldsAndNulls_SecondsWinAndNullsAreIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var oldAlice = general.Message("a", alice, IdAt(Now - TimeSpan.FromHours(5), 1));
        var oldBob = general.Message("b", bob, IdAt(Now - TimeSpan.FromHours(5), 2));
        using var rest = discord.CreateRestClient();

        await rest.SendRequestAsync(
            HttpMethod.Put,
            Json("""{"delete_message_seconds":60,"delete_message_days":7}"""),
            $"/guilds/{guild.Id}/bans/{alice}",
            cancellationToken: Ct
        );
        await rest.SendRequestAsync(
            HttpMethod.Put,
            Json("""{"delete_message_seconds":null,"delete_message_days":null}"""),
            $"/guilds/{guild.Id}/bans/{bob}",
            cancellationToken: Ct
        );

        Assert.NotNull(discord.State.FindMessage(general.Id, oldAlice)); // 60 seconds, not 7 days
        Assert.NotNull(discord.State.FindMessage(general.Id, oldBob));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_MaximumDeleteMessageSeconds_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        await rest.BanGuildUserAsync(guild.Id, alice, 604800, cancellationToken: Ct);

        Assert.NotNull(discord.State.FindBan(guild.Id, alice));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_UserAlreadyBannedWithANewReason_ReplacesItAndPublishesBanUpdatedNotBanAdded()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        await rest.BanGuildUserAsync(
            guild.Id,
            alice,
            properties: new RestRequestProperties { AuditLogReason = "first" },
            cancellationToken: Ct
        );
        using var subscription = discord.State.SubscribeGateway();

        await rest.BanGuildUserAsync(
            guild.Id,
            alice,
            properties: new RestRequestProperties { AuditLogReason = "second" },
            cancellationToken: Ct
        );

        Assert.Equal("second", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
        var updated = Assert.IsType<BanUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal((alice, "second"), (updated.Ban.UserId, updated.Ban.Reason));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_UserAlreadyBannedWithTheSameReasonAndNothingToPurge_PublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var same = new RestRequestProperties { AuditLogReason = "same" };
        await rest.BanGuildUserAsync(guild.Id, alice, properties: same, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.BanGuildUserAsync(guild.Id, alice, 3600, same, Ct);

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_UserAlreadyBannedWithTheSameReasonButMessagesToPurge_PublishesBanUpdatedThenTheDeletion()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("late", alice, IdAt(Now - TimeSpan.FromMinutes(5), 1));
        using var rest = discord.CreateRestClient();
        var same = new RestRequestProperties { AuditLogReason = "same" };
        await rest.BanGuildUserAsync(guild.Id, alice, properties: same, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.BanGuildUserAsync(guild.Id, alice, 3600, same, Ct);

        var facts = Drain(subscription);
        Assert.IsType<BanUpdated>(facts[0]);
        Assert.Equal(message, Assert.IsType<MessageDeleted>(facts[1]).MessageId);
        Assert.Equal(2, facts.Count);
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("10013")]
    public async Task BanGuildUserAsync_UserThatDoesNotExist_Returns10013()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUserAsync(guild.Id, 424242, cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10013);
        Assert.Null(discord.State.FindBan(guild.Id, 424242));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("50013")]
    public async Task BanGuildUserAsync_TheBotItselfOrTheGuildOwner_Returns50013AndBansNobody()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = discord.Seed.User("alice");
        var owned = discord.Seed.Guild("Owned", ownerId: alice);
        using var rest = discord.CreateRestClient();

        var itself = await Assert.ThrowsAsync<RestException>(() =>
            rest.BanGuildUserAsync(guild.Id, discord.ApplicationId, cancellationToken: Ct)
        );
        var owner = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUserAsync(owned.Id, alice, cancellationToken: Ct));
        var defaultOwner = await Assert.ThrowsAsync<RestException>(() =>
            rest.BanGuildUserAsync(guild.Id, guild.OwnerId, cancellationToken: Ct)
        );

        AssertError(itself, HttpStatusCode.Forbidden, 50013);
        AssertError(owner, HttpStatusCode.Forbidden, 50013);
        AssertError(defaultOwner, HttpStatusCode.Forbidden, 50013);
        Assert.Null(discord.State.FindBan(guild.Id, guild.OwnerId));
        Assert.Null(discord.State.FindBan(guild.Id, discord.ApplicationId));
        Assert.Null(discord.State.FindBan(owned.Id, alice));
        Assert.NotNull(discord.State.FindMember(owned.Id, alice));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task BanGuildUserAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUserAsync(424242, carol, cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUserAsync(elsewhere.Id, carol, cancellationToken: Ct));

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.NotNull(discord.State.FindMember(elsewhere.Id, carol));
        Assert.Null(discord.State.FindBan(elsewhere.Id, carol));
    }

    [Theory]
    [InlineData("""{"delete_message_seconds":604801}""", "delete_message_seconds", "NUMBER_TYPE_MAX")]
    [InlineData("""{"delete_message_seconds":-1}""", "delete_message_seconds", "NUMBER_TYPE_MIN")]
    [InlineData("""{"delete_message_seconds":"soon"}""", "delete_message_seconds", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"delete_message_days":8}""", "delete_message_days", "NUMBER_TYPE_MAX")]
    [InlineData("""{"delete_message_days":-1}""", "delete_message_days", "NUMBER_TYPE_MIN")]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("50035")]
    public async Task SendRequest_PutWithInvalidBody_Returns50035AndBansNobody(string body, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json(body), $"/guilds/{guild.Id}/bans/{alice}", cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
        Assert.Null(discord.State.FindBan(guild.Id, alice));
        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("50035")]
    [Parity("50109")]
    public async Task SendRequest_PutWithNoBodyOrNotAnObjectOrBadUserId_ReturnsTheStructuralErrors()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var noBody = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, $"/guilds/{guild.Id}/bans/{alice}", cancellationToken: Ct)
        );
        var array = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json("[]"), $"/guilds/{guild.Id}/bans/{alice}", cancellationToken: Ct)
        );
        var badId = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json("{}"), $"/guilds/{guild.Id}/bans/{"abc"}", cancellationToken: Ct)
        );

        AssertError(noBody, HttpStatusCode.BadRequest, 50109);
        Assert.Equal("MODEL_TYPE_CONVERT", Assert.Single(FieldErrors(array)).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(badId, "user_id")).Code);
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}")]
    [Parity("40007")]
    public async Task AddGuildUserAsync_BannedUser_Returns40007()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stranger = discord.Seed.User("stranger");
        using var rest = discord.CreateRestClient();
        await rest.BanGuildUserAsync(guild.Id, stranger, cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddGuildUserAsync(guild.Id, stranger, new GuildUserProperties("token"), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 40007);
        Assert.Null(discord.State.FindMember(guild.Id, stranger));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task Seed_MemberAlreadyBanned_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        await rest.BanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        Assert.Throws<InvalidOperationException>(() => guild.Member(alice));

        Assert.Null(discord.State.FindMember(guild.Id, alice));
    }
}
