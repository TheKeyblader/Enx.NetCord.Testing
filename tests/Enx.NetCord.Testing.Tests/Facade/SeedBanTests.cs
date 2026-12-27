using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>SeededGuild.Ban</c> (M1-ADR-04E, amendment 04E of ADR 0004): a ban set up by the seed, read back through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class SeedBanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ban_Member_IsBannedWithTheReasonAndNoLongerAMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var returned = guild.Ban(alice, "raid");

        Assert.Equal(alice, returned);
        var ban = await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct);
        Assert.Equal((alice, "raid"), (ban.User.Id, ban.Reason));
        var gone = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct));
        AssertError(gone, HttpStatusCode.NotFound, 10007);
        Assert.Null(discord.State.FindMember(guild.Id, alice));
        Assert.NotNull(discord.State.FindUser(alice)); // only the membership goes
        Assert.Throws<InvalidOperationException>(() => guild.Member(alice));
    }

    [Fact]
    public async Task Ban_UserWhoIsNotAMember_BansThemWithoutAReason()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var spammer = guild.Ban(discord.Seed.User("spammer"));
        using var rest = discord.CreateRestClient();

        var ban = await rest.GetGuildBanAsync(guild.Id, spammer, cancellationToken: Ct);

        Assert.Equal(spammer, ban.User.Id);
        Assert.Null(ban.Reason);
    }

    [Fact]
    public async Task Ban_MemberThenNonMember_PublishesMemberRemovedThenBanAddedOrBanAddedAlone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");
        using var subscription = discord.State.SubscribeGateway();

        guild.Ban(alice, "raid");
        guild.Ban(stranger);

        var facts = Drain(subscription);
        Assert.Equal(3, facts.Count);
        var removed = Assert.IsType<MemberRemoved>(facts[0]);
        var addedAlice = Assert.IsType<BanAdded>(facts[1]);
        var addedStranger = Assert.IsType<BanAdded>(facts[2]);
        Assert.Equal((guild.Id, alice), (removed.Member.GuildId, removed.Member.UserId));
        Assert.Equal((alice, "raid"), (addedAlice.Ban.UserId, addedAlice.Ban.Reason));
        Assert.Equal(stranger, addedStranger.Ban.UserId);
        Assert.True(removed.Number < addedAlice.Number);
    }

    [Fact]
    public async Task Ban_AlreadyBanned_ReplacesTheReasonAndPublishesBanUpdatedOnlyWhenItChanges()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Ban(discord.Seed.User("alice"), "first");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        guild.Ban(alice, "second");
        guild.Ban(alice, "second");

        var updated = Assert.IsType<BanUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal((alice, "second"), (updated.Ban.UserId, updated.Ban.Reason));
        Assert.Equal("second", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
        Assert.Single(await rest.GetGuildBansAsync(guild.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Ban_ThenBansAreListed_AndNothingIsRecordedAsARestRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = discord.Seed.User("bob");

        guild.Ban(alice, "a");
        guild.Ban(bob, "b");

        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        var bans = await rest.GetGuildBansAsync(guild.Id).ToListAsync(Ct);
        Assert.Equal([(alice, "a"), (bob, "b")], bans.Select(ban => (ban.User.Id, ban.Reason)));
    }

    [Fact]
    public async Task Ban_ThenUnbanThroughRest_AllowsTheMembershipAgainAndBlocksItMeanwhile()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Ban(alice);
        using var rest = discord.CreateRestClient();

        var blocked = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddGuildUserAsync(guild.Id, alice, new GuildUserProperties("token"), cancellationToken: Ct)
        );
        AssertError(blocked, HttpStatusCode.Forbidden, 40007);
        await rest.UnbanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        guild.Member(alice);
        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
    }

    [Fact]
    public async Task Ban_MessagesOfTheBannedUser_AreKept()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);

        guild.Ban(alice, "raid");

        using var rest = discord.CreateRestClient();
        Assert.Equal("hello", (await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Content);
    }

    [Fact]
    public async Task Ban_GuildWithoutTheBot_AcceptsTheBanAndTheBotStaysDeniedByRest()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        elsewhere.Ban(carol, "far away");

        var denied = await Assert.ThrowsAsync<RestException>(() => rest.UnbanGuildUserAsync(elsewhere.Id, carol, cancellationToken: Ct));
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.Equal("far away", discord.State.FindBan(elsewhere.Id, carol)?.Reason);
        Assert.Null(discord.State.FindMember(elsewhere.Id, carol));
    }

    [Fact]
    public async Task Ban_TheBot_ThrowsArgumentExceptionAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var subscription = discord.State.SubscribeGateway();

        Assert.Throws<ArgumentException>(() => guild.Ban(discord.ApplicationId));

        Assert.Null(discord.State.FindBan(guild.Id, discord.ApplicationId));
        Assert.NotNull(discord.State.FindMember(guild.Id, discord.ApplicationId));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Ban_TheBotThatOwnsTheGuild_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId);

        Assert.Throws<ArgumentException>(() => guild.Ban(guild.OwnerId));
    }

    [Fact]
    public async Task Ban_TheGuildOwner_ThrowsInvalidOperationExceptionAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var owned = discord.Seed.Guild("Owned", ownerId: alice);
        using var subscription = discord.State.SubscribeGateway();

        var defaultOwner = Assert.Throws<InvalidOperationException>(() => guild.Ban(guild.OwnerId));
        Assert.Throws<InvalidOperationException>(() => owned.Ban(alice));

        Assert.Contains(guild.OwnerId.ToString(), defaultOwner.Message);
        Assert.Null(discord.State.FindBan(guild.Id, guild.OwnerId));
        Assert.NotNull(discord.State.FindMember(guild.Id, guild.OwnerId));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Ban_UnknownUserOrDisposedFake_Throws()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var subscription = discord.State.SubscribeGateway();

        var unknown = Assert.Throws<InvalidOperationException>(() => guild.Ban(424242));
        Assert.Contains("424242", unknown.Message);
        Assert.Empty(Drain(subscription));
        Assert.Null(discord.State.FindBan(guild.Id, 424242));

        var disposed = FakeDiscord.Create();
        var other = disposed.Seed.Guild("Gone");
        var user = disposed.Seed.User("u");
        await disposed.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => other.Ban(user));
    }
}
