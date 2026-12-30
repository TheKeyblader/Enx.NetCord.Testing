using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Invites.InvitesTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>A member who joins through an invite, <see cref="SeededMemberOptions.InviteCode"/> (amendment 04H of ADR 0004).</summary>
public sealed class SeedInviteJoinTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/invites")]
    // That the last use deletes the invite is a hypothesis (UR-230).
    public async Task Member_ThroughAnInvite_CountsOneUseAndTheLastOneDeletesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var lasting = general.Invite(alice, new() { MaxAge = TimeSpan.Zero, Uses = 41 });
        var single = general.Invite(alice, new() { MaxUses = 1 });
        using var rest = discord.CreateRestClient();

        guild.Member("bob", options: new() { InviteCode = lasting });
        guild.Member("carol", options: new() { InviteCode = single });

        var uses = (await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).ToDictionary(
            invite => invite.Code,
            invite => invite.Uses!.Value
        );
        Assert.Equal(42, uses[lasting]);
        Assert.False(uses.ContainsKey(single));
        var error = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync(single, cancellationToken: Ct));
        AssertError(error, HttpStatusCode.NotFound, 10006);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    // That the last use deletes the invite is a hypothesis (UR-230).
    public async Task Member_ThroughAnInviteCreatedByTheRoute_CountsItsUsesUntilItIsUsedUp()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 2 }, cancellationToken: Ct);

        guild.Member("bob", options: new() { InviteCode = created.Code });

        var invite = Assert.Single(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        Assert.Equal((created.Code, 1), (invite.Code, invite.Uses!.Value));

        guild.Member("carol", options: new() { InviteCode = created.Code });

        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        var error = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync(created.Code, cancellationToken: Ct));
        AssertError(error, HttpStatusCode.NotFound, 10006);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("GET /guilds/{guild_id}/members/{user_id}")]
    public async Task Member_ThroughAnInviteWithRoles_GetsThemOnceAlongWithItsOwn()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var helper = guild.Role("helper");
        var player = guild.Role("player");
        var own = guild.Role("own");
        using var rest = discord.CreateRestClient();
        // @everyone and an unknown ID give nothing.
        var code = (
            await rest.CreateGuildChannelInviteAsync(
                general.Id,
                new InviteProperties { RoleIds = [player, guild.Id, 424242, helper] },
                cancellationToken: Ct
            )
        ).Code;
        var carol = discord.Seed.User("carol");

        var bob = guild.Member("bob", options: new() { RoleIds = [own, helper], InviteCode = code });
        guild.Member(carol, new() { InviteCode = code });

        Assert.Equal([own, helper, player], (await rest.GetGuildUserAsync(guild.Id, bob, cancellationToken: Ct)).RoleIds);
        Assert.Equal([player, helper], (await rest.GetGuildUserAsync(guild.Id, carol, cancellationToken: Ct)).RoleIds);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task Member_ThroughAnInviteWhoseRoleWasDeleted_GetsTheOtherRoles()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var gone = guild.Role("gone");
        var kept = guild.Role("kept");
        using var rest = discord.CreateRestClient();
        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [gone, kept] },
            cancellationToken: Ct
        );
        await rest.DeleteGuildRoleAsync(guild.Id, gone, cancellationToken: Ct);

        var bob = guild.Member("bob", options: new() { InviteCode = invite.Code });

        Assert.Equal([kept], (await rest.GetGuildUserAsync(guild.Id, bob, cancellationToken: Ct)).RoleIds);
        // The invite no longer shows the deleted role; what the state kept at its creation is not rewritten.
        Assert.Equal(
            [kept],
            Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).Roles!.Select(role => role.Id)
        );
        Assert.Equal([gone, kept], discord.State.FindInvite(invite.Code)!.RoleIds.AsEnumerable());
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/invites")]
    public async Task Invite_WithoutRoles_HasNone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var code = general.Invite(discord.ApplicationId);
        using var rest = discord.CreateRestClient();

        var listed = Assert.Single(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));

        Assert.Null(listed.Roles);
        Assert.Empty(discord.State.FindInvite(code)!.RoleIds);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    // That the roles tell two invites apart is a hypothesis (UR-230).
    public async Task CreateInvite_WithOtherRoles_DoesNotReuseTheSimilarInvite()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var first = guild.Role("first");
        var second = guild.Role("second");
        using var rest = discord.CreateRestClient();
        async Task<string> CodeFor(params ulong[] roles) =>
            (await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { RoleIds = roles }, cancellationToken: Ct)).Code;

        var none = await CodeFor();
        var one = await CodeFor(first);
        var both = await CodeFor(first, second);

        Assert.Equal(3, new[] { none, one, both }.Distinct().Count());
        // The order and the IDs that give nothing do not count.
        Assert.Equal((none, one, both), (await CodeFor(guild.Id), await CodeFor(first, 424242), await CodeFor(second, first)));
    }

    // The hierarchy lets the managed role through once the bot has a higher one: it is left out without a refusal (hypothesis, UR-230).
    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateInvite_ManagedRoleBelowTheHighestOfTheBot_IsLeftOut()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var above = guild.Role("above", options: new() { AboveBot = true });
        var kept = guild.Role("kept");
        guild.SetMemberRoles(discord.ApplicationId, [above]);
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [guild.BotRoleId!.Value, kept] },
            cancellationToken: Ct
        );
        var bob = guild.Member("bob", options: new() { InviteCode = invite.Code });

        Assert.Equal([kept], invite.Roles!.Select(role => role.Id));
        Assert.Equal([kept], (await rest.GetGuildUserAsync(guild.Id, bob, cancellationToken: Ct)).RoleIds);
    }

    // As an unknown ID (hypothesis, UR-230).
    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateInvite_RoleOfAnotherGuild_IsIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var kept = guild.Role("kept");
        var foreign = discord.Seed.Guild("Other").Role("foreign");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [foreign, kept] },
            cancellationToken: Ct
        );
        var bob = guild.Member("bob", options: new() { InviteCode = invite.Code });

        Assert.Equal([kept], invite.Roles!.Select(role => role.Id));
        Assert.Equal([kept], (await rest.GetGuildUserAsync(guild.Id, bob, cancellationToken: Ct)).RoleIds);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task Member_TimedOutThroughAnInviteGivingAdministrator_ThrowsAndLeavesTheInviteUnused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var admins = guild.Role("admins", options: new() { Permissions = Permissions.Administrator });
        using var rest = discord.CreateRestClient();
        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [admins], MaxUses = 1 },
            cancellationToken: Ct
        );
        var bob = discord.Seed.User("bob");
        var options = new SeededMemberOptions { InviteCode = invite.Code, TimedOutFor = TimeSpan.FromMinutes(1) };

        var created = Assert.Throws<InvalidOperationException>(() => guild.Member("eve", options: options));
        var added = Assert.Throws<InvalidOperationException>(() => guild.Member(bob, options));

        Assert.All([created, added], exception => Assert.Contains("cannot be timed out", exception.Message));
        Assert.Equal(0, Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).Uses);
    }

    [Fact]
    public async Task Member_ThroughAnInviteAtTheLargestCount_DoesNotWrapAround()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var code = guild.TextChannel("general").Invite(discord.ApplicationId, new() { Uses = int.MaxValue });
        using var rest = discord.CreateRestClient();

        guild.Member("bob", options: new() { InviteCode = code });

        Assert.Equal(int.MaxValue, Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).Uses);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("GET /invites/{code}")]
    public async Task Member_ExistingUserThroughAnInvite_CountsOneUseAndOneMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var bob = discord.Seed.User("bob");
        var carol = discord.Seed.User("carol");
        var code = general.Invite(guild.OwnerId, new() { MaxUses = 3, Uses = 1 });
        using var rest = discord.CreateRestClient();
        var before = (await rest.GetInviteAsync(code, withCounts: true, cancellationToken: Ct)).ApproximateUserCount;

        guild.Member(bob, new() { InviteCode = code });

        var invite = Assert.Single(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        Assert.Equal(2, invite.Uses);
        Assert.Equal(before + 1, (await rest.GetInviteAsync(code, withCounts: true, cancellationToken: Ct)).ApproximateUserCount);

        guild.Member(carol, new() { InviteCode = code });

        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("other-guild")]
    [InlineData("expired")]
    [InlineData("used-up")]
    public async Task Member_InviteThatIsNotLiveInTheGuild_ThrowsAndCreatesNothing(string kind)
    {
        var ids = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock, SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = discord.Seed.Guild("Other").TextChannel("general");
        var code = kind switch
        {
            "other-guild" => other.Invite(discord.ApplicationId),
            "expired" => general.Invite(discord.ApplicationId, new() { MaxAge = TimeSpan.FromSeconds(60) }),
            "used-up" => general.Invite(discord.ApplicationId, new() { MaxUses = 1 }),
            _ => "nosuchcode",
        };
        if (kind == "used-up")
        {
            guild.Member("first", options: new() { InviteCode = code });
        }

        clock.Advance(TimeSpan.FromSeconds(60));
        var bob = discord.Seed.User("bob");
        using var rest = discord.CreateRestClient();
        var members = await rest.GetGuildUsersAsync(guild.Id).Select(user => user.Id).ToListAsync(Ct);
        var calls = ids.Calls;

        var created = Assert.Throws<InvalidOperationException>(() => guild.Member("eve", options: new() { InviteCode = code }));
        var added = Assert.Throws<InvalidOperationException>(() => guild.Member(bob, new() { InviteCode = code }));

        var message =
            $"Invite '{code}' is not a live invite of guild {guild.Id}: it does not exist, belongs to another guild, has expired or was used up.";
        Assert.Equal((message, message), (created.Message, added.Message));
        Assert.Equal(calls, ids.Calls);
        Assert.Equal(members, await rest.GetGuildUsersAsync(guild.Id).Select(user => user.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Member_EmptyInviteCode_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = discord.Seed.User("bob");

        var created = Assert.Throws<ArgumentException>(() => guild.Member("eve", options: new() { InviteCode = "" }));
        var added = Assert.Throws<ArgumentException>(() => guild.Member(bob, new() { InviteCode = "" }));

        Assert.All([created, added], exception =>
        {
            Assert.Equal("options", exception.ParamName);
            Assert.StartsWith(
                "An invite code is not empty: leave InviteCode null for a member who joins without an invite.",
                exception.Message
            );
        });
    }

    [Fact]
    public async Task Member_TheBotThroughAnInvite_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var code = guild.TextChannel("general").Invite(guild.OwnerId);

        var exception = Assert.Throws<ArgumentException>(() => guild.Member(discord.ApplicationId, new() { InviteCode = code }));

        Assert.Equal("options", exception.ParamName);
        Assert.StartsWith("The bot does not join a guild through an invite: leave InviteCode null.", exception.Message);
        Assert.Equal(0, discord.State.FindInvite(code)!.Uses);
        guild.Member(discord.ApplicationId);
    }

    [Theory]
    [InlineData("banned")]
    [InlineData("member")]
    [InlineData("role")]
    public async Task Member_RefusedForAnotherReason_SaysSoAndLeavesTheInviteUnused(string reason)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var code = guild.TextChannel("general").Invite(discord.ApplicationId, new() { MaxUses = 1 });
        var bob = discord.Seed.User("bob");
        if (reason == "banned")
        {
            guild.Ban(bob);
        }

        if (reason == "member")
        {
            guild.Member(bob);
        }

        ulong[] roles = reason == "role" ? [424242] : [];

        // A dead code too: the other refusal comes first.
        var dead = Assert.Throws<InvalidOperationException>(() => guild.Member(bob, new() { RoleIds = roles, InviteCode = "nosuchcode" }));
        var live = Assert.Throws<InvalidOperationException>(() => guild.Member(bob, new() { RoleIds = roles, InviteCode = code }));

        Assert.Equal(dead.Message, live.Message);
        Assert.DoesNotContain("live invite", live.Message);
        using var rest = discord.CreateRestClient();
        Assert.Equal(0, Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).Uses);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/members-search")]
    public async Task Member_ThroughAnInvite_DoesNotKeepTheCode()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var code = guild.TextChannel("general").Invite(discord.ApplicationId);
        var bob = guild.Member("bob", options: new() { InviteCode = code });
        using var rest = discord.CreateRestClient();

        var infos = await rest.SearchGuildUsersAsync(guild.Id).ToListAsync(Ct);

        var info = infos.Single(info => info.User.Id == bob);
        Assert.Null(info.SourceInviteCode);
        Assert.Null(info.InviterId);
    }
}
