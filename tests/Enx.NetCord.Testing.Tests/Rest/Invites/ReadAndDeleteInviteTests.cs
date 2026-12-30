using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Invites.InvitesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Invites;

/// <summary>The invite lists, <c>GET /invites/{code}</c> and <c>DELETE /invites/{code}</c> (M4-REST-03) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class ReadAndDeleteInviteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("GET /guilds/{guild_id}/invites")]
    // The content and order of the lists are hypotheses (UR-088).
    public async Task GetGuildChannelInvitesAsync_AndGetGuildInvitesAsync_ListTheInvitesWithTheirMetadataInCreationOrder()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var random = guild.TextChannel("random");
        var elsewhere = discord.Seed.Guild("Elsewhere").TextChannel("other");
        using var rest = discord.CreateRestClient();
        var a = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 1 }, cancellationToken: Ct);
        var b = await rest.CreateGuildChannelInviteAsync(random.Id, new InviteProperties { MaxUses = 2 }, cancellationToken: Ct);
        var c = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 3 }, cancellationToken: Ct);
        await rest.CreateGuildChannelInviteAsync(elsewhere.Id, cancellationToken: Ct);

        var ofChannel = await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct);
        var ofGuild = (await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).ToList();

        Assert.Equal([a.Code, c.Code], ofChannel.Select(i => i.Code));
        Assert.Equal([a.Code, b.Code, c.Code], ofGuild.Select(i => i.Code));
        Assert.Equal([1, 3], ofChannel.Select(i => i.MaxUses!.Value));
        Assert.All(ofGuild, invite => Assert.Equal((0, 86400, false), (invite.Uses!.Value, invite.MaxAge!.Value, invite.Temporary!.Value)));
        Assert.All(ofGuild, invite => Assert.Equal(VirtualTimeProvider.DefaultNow, invite.CreatedAt));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("GET /guilds/{guild_id}/invites")]
    public async Task GetGuildChannelInvitesAsync_NoInvite_ReturnsAnEmptyList()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        Assert.Empty(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("GET /guilds/{guild_id}/invites")]
    [Parity("10003")]
    [Parity("10004")]
    [Parity("50001")]
    [Parity("50003")]
    [Parity("50024")]
    // The codes for a DM and a category are hypotheses (UR-088).
    public async Task ListInvites_UnknownResourcesAndAccessAndUnsuitableChannels_ReturnTheDiscordErrors()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("Info");
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var secret = elsewhere.TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var unknownChannel = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelInvitesAsync(424242, cancellationToken: Ct));
        var deniedChannel = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildChannelInvitesAsync(secret.Id, cancellationToken: Ct)
        );
        var unknownGuild = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildInvitesAsync(424242, cancellationToken: Ct));
        var deniedGuild = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildInvitesAsync(elsewhere.Id, cancellationToken: Ct));
        var inDm = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelInvitesAsync(dm.Id, cancellationToken: Ct));
        var inCategory = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildChannelInvitesAsync(category.Id, cancellationToken: Ct)
        );

        AssertError(unknownChannel, HttpStatusCode.NotFound, 10003);
        AssertError(deniedChannel, HttpStatusCode.Forbidden, 50001);
        AssertError(unknownGuild, HttpStatusCode.NotFound, 10004);
        AssertError(deniedGuild, HttpStatusCode.Forbidden, 50001);
        AssertError(inDm, HttpStatusCode.Forbidden, 50003);
        AssertError(inCategory, HttpStatusCode.BadRequest, 50024);
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    // A read without metadata is a hypothesis (UR-088).
    public async Task GetInviteAsync_Code_ReturnsTheInviteWithoutMetadataAndWithoutCounts()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 7 }, cancellationToken: Ct);

        var invite = await rest.GetInviteAsync(created.Code, cancellationToken: Ct);

        Assert.Equal(
            (created.Code, guild.Id, general.Id, discord.ApplicationId),
            (invite.Code, invite.Guild!.Id, invite.Channel!.Id, invite.Inviter!.Id)
        );
        Assert.Equal(created.ExpiresAt, invite.ExpiresAt);
        Assert.Equal((null, null, null, null), (invite.Uses, invite.MaxUses, invite.Temporary, invite.CreatedAt));
        Assert.Equal((null, null), (invite.ApproximateUserCount, invite.ApproximatePresenceCount));
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    // The counts are a hypothesis, presence is not modeled (UR-088).
    public async Task GetInviteAsync_WithCounts_ReturnsTheMemberCountAndNoPresence()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        var invite = await rest.GetInviteAsync(created.Code, withCounts: true, withExpiration: true, cancellationToken: Ct);

        // The bot, the owner of the guild and alice.
        Assert.Equal((3, 0), (invite.ApproximateUserCount, invite.ApproximatePresenceCount));
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    public async Task GetInviteAsync_ScheduledEventIdAndAnonymousCaller_AreAccepted()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var anonymous = discord.CreateAnonymousRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        var withEvent = await rest.GetInviteAsync(created.Code, guildScheduledEventId: 12345, cancellationToken: Ct);
        var seenAnonymously = await anonymous.GetInviteAsync(created.Code, cancellationToken: Ct);

        Assert.Equal(created.Code, withEvent.Code);
        Assert.Equal(created.Code, seenAnonymously.Code);
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    [Parity("10006")]
    public async Task GetInviteAsync_UnknownCode_Returns10006()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync("nope", cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10006);
    }

    [Theory]
    [Parity("GET /invites/{code}")]
    [Parity("50035")]
    [InlineData("?with_counts=maybe", "with_counts", "BOOLEAN_TYPE_CONVERT")]
    [InlineData("?guild_scheduled_event_id=x", "guild_scheduled_event_id", "NUMBER_TYPE_COERCE")]
    [InlineData("?target_channel_id=x", "target_channel_id", "NUMBER_TYPE_COERCE")]
    [InlineData("?target_message_id=x", "target_message_id", "NUMBER_TYPE_COERCE")]
    public async Task GetInviteAsync_InvalidQuery_Returns50035BeforeTheCodeIsLookedUp(string query, string field, string code)
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/invites/nope", query, cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("GET /guilds/{guild_id}/invites")]
    [Parity("DELETE /invites/{code}")]
    [Parity("10006")]
    // 10006 on expiry and no event for it are hypotheses (UR-088).
    public async Task Invite_AfterItsMaxAgeElapsed_IsUnknownAndLeavesTheLists()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var invite = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 60 }, cancellationToken: Ct);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(invite.Code, (await rest.GetInviteAsync(invite.Code, cancellationToken: Ct)).Code);
        Assert.Single(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        using var subscription = discord.State.SubscribeGateway();

        clock.Advance(TimeSpan.FromSeconds(1));

        var read = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync(invite.Code, cancellationToken: Ct));
        var delete = await Assert.ThrowsAsync<RestException>(() => rest.DeleteInviteAsync(invite.Code, cancellationToken: Ct));
        AssertError(read, HttpStatusCode.NotFound, 10006);
        AssertError(delete, HttpStatusCode.NotFound, 10006);
        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        Assert.Empty(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
        Assert.Empty(Drain(subscription)); // an expiry is not an event
    }

    [Fact]
    [Parity("DELETE /invites/{code}")]
    // The metadata of the deleted invite are a hypothesis (UR-088).
    public async Task DeleteInviteAsync_Code_ReturnsTheInviteRemovesItAndPublishesInviteDeleted()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 9 }, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        var deleted = await rest.DeleteInviteAsync(created.Code, new RestRequestProperties { AuditLogReason = "cleanup" }, Ct);

        Assert.Equal((created.Code, general.Id, 9), (deleted.Code, deleted.Channel!.Id, deleted.MaxUses));
        var read = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync(created.Code, cancellationToken: Ct));
        AssertError(read, HttpStatusCode.NotFound, 10006);
        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        var fact = Assert.IsType<InviteDeleted>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.InviteDelete)));
        Assert.Equal((created.Code, guild.Id, general.Id), (fact.Invite.Code, fact.Invite.GuildId, fact.Invite.ChannelId));
        discord.Recorded.ShouldHaveRequestedOnce($"DELETE /invites/{created.Code}");
    }

    [Fact]
    [Parity("DELETE /invites/{code}")]
    [Parity("10006")]
    public async Task DeleteInviteAsync_UnknownCodeAndSecondDeletion_Return10006AndPublishNothing()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        await rest.DeleteInviteAsync(created.Code, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        var again = await Assert.ThrowsAsync<RestException>(() => rest.DeleteInviteAsync(created.Code, cancellationToken: Ct));
        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.DeleteInviteAsync("nope", cancellationToken: Ct));

        AssertError(again, HttpStatusCode.NotFound, 10006);
        AssertError(unknown, HttpStatusCode.NotFound, 10006);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("DELETE /invites/{code}")]
    [Parity("GET /invites/{code}")]
    [Parity("50001")]
    // 50001 for a bot that left the guild is a hypothesis (UR-088).
    public async Task DeleteInviteAsync_InviteOfAGuildTheBotLeft_Returns50001ButTheInviteStaysReadable()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        guild.RemoveMember(discord.ApplicationId);

        var delete = await Assert.ThrowsAsync<RestException>(() => rest.DeleteInviteAsync(created.Code, cancellationToken: Ct));
        var read = await rest.GetInviteAsync(created.Code, cancellationToken: Ct);

        AssertError(delete, HttpStatusCode.Forbidden, 50001);
        Assert.Equal(created.Code, read.Code);
        Assert.NotNull(discord.State.FindInvite(created.Code));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("GET /invites/{code}")]
    [Parity("10006")]
    // One InviteDeleted per invite, before the ChannelDeleted, is a hypothesis (UR-088).
    public async Task DeleteChannelAsync_ChannelWithInvites_DeletesItsInvitesBeforeTheChannel()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var doomed = guild.TextChannel("doomed");
        var kept = guild.TextChannel("kept");
        using var rest = discord.CreateRestClient();
        var gone = await rest.CreateGuildChannelInviteAsync(doomed.Id, cancellationToken: Ct);
        var stays = await rest.CreateGuildChannelInviteAsync(kept.Id, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.DeleteChannelAsync(doomed.Id, cancellationToken: Ct);

        var read = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync(gone.Code, cancellationToken: Ct));
        AssertError(read, HttpStatusCode.NotFound, 10006);
        Assert.Equal([stays.Code], (await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).Select(i => i.Code));
        // The invites that go with the channel have no audit log entry of their own.
        Assert.Collection(
            Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelDelete),
            change => Assert.Equal(gone.Code, Assert.IsType<InviteDeleted>(change).Invite.Code),
            change => Assert.Equal(doomed.Id, Assert.IsType<ChannelDeleted>(change).Channel.Id)
        );
    }
}
