using System.Net;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>SeededGuild.RemoveMember</c> (M1-06B, amendment 04F of ADR 0004): a member removed by the seed, read back through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class SeedRemoveMemberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RemoveMember_Member_LeavesTheGuildWithoutARestRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var returned = guild.RemoveMember(alice);

        Assert.Equal(alice, returned);
        Assert.Empty(discord.Recorded.Requests);
        var gone = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct));
        AssertError(gone, HttpStatusCode.NotFound, 10007);
        Assert.Equal("alice", (await rest.GetUserAsync(alice, cancellationToken: Ct)).Username);
        Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(alice));
        Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(guild.OwnerId));
        Assert.Equal(alice, guild.Member(alice));
    }

    [Fact]
    public async Task RemoveMember_MemberWithRolesAndNickname_PublishesOneMemberRemovedCarryingThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Mods");
        var alice = discord.Seed.User("alice");
        discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, alice, "Ally", [role])).ValueOrThrow();
        using var subscription = discord.State.SubscribeGateway();

        guild.RemoveMember(alice);

        var removed = Assert.IsType<MemberRemoved>(Assert.Single(Drain(subscription)));
        Assert.Equal((guild.Id, alice, "Ally"), (removed.Member.GuildId, removed.Member.UserId, removed.Member.Nick));
        Assert.Equal([role], removed.Member.RoleIds.AsEnumerable());
        Assert.Equal(alice, removed.User.Id);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task RemoveMember_ThenMemberAgain_CreatesAFreshMembershipWithoutRolesJoinedNow()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Mods");
        var alice = discord.Seed.User("alice");
        discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, alice, "Ally", [role])).ValueOrThrow();
        guild.RemoveMember(alice);
        clock.Advance(TimeSpan.FromHours(2));

        guild.Member(alice);

        var member = discord.State.FindMember(guild.Id, alice)!;
        Assert.Empty(member.RoleIds);
        Assert.Null(member.Nick);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(2), member.JoinedAt);
    }

    [Fact]
    public async Task RemoveMember_Member_KeepsTheirMessagesAndReactionsAndOpensNoBan()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        general.Reaction(message, "👍", alice);

        guild.RemoveMember(alice);

        using var rest = discord.CreateRestClient();
        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);
        Assert.Equal(("hello", alice), (read.Content, read.Author.Id));
        Assert.Equal(alice, Assert.Single(await rest.GetMessageReactionsAsync(general.Id, message, "👍").ToListAsync(Ct)).Id);
        Assert.Null(discord.State.FindBan(guild.Id, alice));
    }

    [Fact]
    public async Task RemoveMember_MemberOfTwoGuilds_RemovesOnlyTheTargetedMembership()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.Guild("First");
        var second = discord.Seed.Guild("Second");
        var alice = first.Member("alice");
        second.Member(alice);

        first.RemoveMember(alice);

        Assert.Null(discord.State.FindMember(first.Id, alice));
        Assert.NotNull(discord.State.FindMember(second.Id, alice));
    }

    [Fact]
    public async Task RemoveMember_GuildWithoutTheBot_RemovesAMemberButTheBotIsNotAMember()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        elsewhere.RemoveMember(carol);

        Assert.Null(discord.State.FindMember(elsewhere.Id, carol));
        Assert.Throws<InvalidOperationException>(() => elsewhere.RemoveMember(discord.ApplicationId));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(elsewhere.Id, carol, cancellationToken: Ct));
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    public async Task RemoveMember_UnknownUserNeverMemberBannedOrSecondRemoval_ThrowsAndPublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var outsider = discord.Seed.User("outsider");
        var banned = guild.Ban(guild.Member("banned"));
        var gone = guild.RemoveMember(guild.Member("gone"));
        using var subscription = discord.State.SubscribeGateway();

        var unknown = Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(424242));
        Assert.Contains("424242", unknown.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(outsider));
        Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(banned));
        Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(gone));

        Assert.Empty(Drain(subscription));
        Assert.NotNull(discord.State.FindBan(guild.Id, banned));
    }

    [Fact]
    public async Task RemoveMember_UnknownGuild_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var stale = new SeededGuild(discord, 424242, ownerId: 1);

        Assert.Throws<InvalidOperationException>(() => stale.RemoveMember(alice));
    }

    [Fact]
    public async Task RemoveMember_TheGuildOwner_ThrowsInvalidOperationExceptionNamingTheOwnerAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var designated = discord.Seed.Guild("Designated", ownerId: alice);
        var botOwned = discord.Seed.Guild("Mine", ownerId: discord.ApplicationId);
        using var subscription = discord.State.SubscribeGateway();

        var byDefault = Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(guild.OwnerId));
        var byChoice = Assert.Throws<InvalidOperationException>(() => designated.RemoveMember(alice));
        var bot = Assert.Throws<InvalidOperationException>(() => botOwned.RemoveMember(discord.ApplicationId));

        Assert.Contains("owns", byDefault.Message, StringComparison.Ordinal);
        Assert.Contains("owns", byChoice.Message, StringComparison.Ordinal);
        Assert.Contains("owns", bot.Message, StringComparison.Ordinal);
        Assert.Empty(Drain(subscription));
        Assert.NotNull(discord.State.FindMember(guild.Id, guild.OwnerId));
        Assert.NotNull(discord.State.FindMember(designated.Id, alice));
        Assert.NotNull(discord.State.FindMember(botOwned.Id, discord.ApplicationId));
    }

    [Fact]
    public async Task RemoveMember_DisposedFake_ThrowsObjectDisposedException()
    {
        var disposed = FakeDiscord.Create();
        var guild = disposed.Seed.Guild("Gone");
        var user = guild.Member("u");
        await disposed.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.RemoveMember(user));
    }

    [Fact]
    public async Task RemoveMember_Bot_HidesTheGuildUntilItIsAddedBack()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        guild.RemoveMember(discord.ApplicationId);

        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildAsync(guild.Id, cancellationToken: Ct));
        AssertError(hidden, HttpStatusCode.NotFound, 10004);
        var send = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Content = "hello" }, cancellationToken: Ct)
        );
        AssertError(send, HttpStatusCode.Forbidden, 50001);
        var channel = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(general.Id, cancellationToken: Ct));
        AssertError(channel, HttpStatusCode.Forbidden, 50001);
        var roles = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct));
        AssertError(roles, HttpStatusCode.NotFound, 10004); // the role list hides the guild too (observed, UR-001)
        var channels = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
        AssertError(channels, HttpStatusCode.Forbidden, 50001);
        Assert.Empty(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
        var leave = await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct));
        AssertError(leave, HttpStatusCode.NotFound, 10004);

        Assert.Equal(discord.ApplicationId, guild.Member(discord.ApplicationId));
        Assert.Equal("Test", (await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).Name);
        Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
    }

    [Fact]
    public async Task RemoveMember_Bot_PublishesTheSameSingleMemberRemovedAsLeavingByRest()
    {
        await using var discord = FakeDiscord.Create();
        var seeded = discord.Seed.Guild("Seeded");
        var left = discord.Seed.Guild("Left");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        seeded.RemoveMember(discord.ApplicationId);
        await rest.LeaveGuildAsync(left.Id, cancellationToken: Ct);

        var facts = Drain(subscription).OfType<MemberRemoved>().ToList();
        Assert.Equal(2, facts.Count);
        Assert.All(facts, fact => Assert.Equal(discord.ApplicationId, fact.User.Id));
        Assert.Equal([seeded.Id, left.Id], facts.Select(fact => fact.Member.GuildId));
        Assert.Single(discord.Recorded.Requests);
    }

    [Fact]
    public async Task RemoveMember_BotDuringAnInteraction_StillAcceptsItsCallbackAndRefusesANewInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        // The bot is removed while the interaction is in flight: the callback route is scoped by the token, not by the membership (04B, § 2).
        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    guild.RemoveMember(discord.ApplicationId);
                    await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal("pong", result.Response?.Content);
        Assert.Empty(result.RejectedCallbacks);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("ping", alice, general.Id).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
        Assert.Contains("where the application is not installed", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemoveMember_RestKickOfTheBotOrTheOwner_StillReturns50013()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var itself = await Assert.ThrowsAsync<RestException>(() =>
            rest.KickGuildUserAsync(guild.Id, discord.ApplicationId, cancellationToken: Ct)
        );
        var owner = await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(guild.Id, guild.OwnerId, cancellationToken: Ct));

        AssertError(itself, HttpStatusCode.Forbidden, 50013);
        AssertError(owner, HttpStatusCode.Forbidden, 50013);
        Assert.NotNull(discord.State.FindMember(guild.Id, discord.ApplicationId));
    }
}
