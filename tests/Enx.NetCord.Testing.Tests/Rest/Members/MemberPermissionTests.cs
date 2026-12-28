using System.Net;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Ranks;

namespace Enx.NetCord.Testing.Tests.Rest.Members;

/// <summary>
/// The permissions and the role hierarchy of the member routes (M4-REST-05B, ADR 0019, §§ 2 and 4) through the real NetCord
/// <see cref="RestClient"/>.
/// </summary>
public sealed class MemberPermissionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task Modify(Ranks r, ulong userId, Action<GuildUserOptions> change) =>
        r.Rest.ModifyGuildUserAsync(r.Guild.Id, userId, change, cancellationToken: Ct);

    private static Task Kick(Ranks r, ulong userId) => r.Rest.KickGuildUserAsync(r.Guild.Id, userId, cancellationToken: Ct);

    private static Task Give(Ranks r, ulong userId, ulong roleId) =>
        r.Rest.AddGuildUserRoleAsync(r.Guild.Id, userId, roleId, cancellationToken: Ct);

    private static Task Take(Ranks r, ulong userId, ulong roleId) =>
        r.Rest.RemoveGuildUserRoleAsync(r.Guild.Id, userId, roleId, cancellationToken: Ct);

    [Theory]
    [InlineData("nick", Permissions.ManageNicknames)]
    [InlineData("roles", Permissions.ManageRoles)]
    [InlineData("mute", Permissions.MuteUsers | Permissions.Connect)]
    [InlineData("deaf", Permissions.DeafenUsers | Permissions.Connect)]
    [InlineData("channel_id", Permissions.MoveUsers | Permissions.Connect)]
    [InlineData("disconnect", Permissions.MoveUsers | Permissions.Connect)]
    [InlineData("communication_disabled_until", Permissions.ModerateUsers)]
    [InlineData("flags", Permissions.ManageGuild)]
    [InlineData("flags", Permissions.ManageRoles)]
    [InlineData("flags", Permissions.ModerateUsers | Permissions.KickUsers | Permissions.BanUsers)]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("50013")]
    public async Task ModifyGuildUserAsync_EachField_NeedsItsPermission(string field, Permissions needed)
    {
        async Task Run(Permissions held, bool allowed)
        {
            await using var r = Ranks.Create(held);
            var alice = r.Member("alice");
            var first = r.Guild.VoiceChannel("first");
            var second = r.Guild.VoiceChannel("second");
            first.Join(alice);
            Action<GuildUserOptions> change = field switch
            {
                "nick" => o => o.Nickname = "Al",
                "roles" => o => o.RoleIds = [r.Low],
                "mute" => o => o.Muted = true,
                "deaf" => o => o.Deafened = true,
                "channel_id" => o => o.ChannelId = second.Id,
                "disconnect" => o => o.ChannelId = null,
                "communication_disabled_until" => o => o.TimeOutUntil = VirtualTimeProvider.DefaultNow.AddHours(1),
                _ => o => o.GuildFlags = GuildUserFlags.BypassesVerification,
            };
            Task Call() =>
                field == "disconnect"
                    ? r.Rest.SendRequestAsync(
                        HttpMethod.Patch,
                        new StringContent("""{"channel_id":null}""", System.Text.Encoding.UTF8, "application/json"),
                        $"/guilds/{r.Guild.Id}/members/{alice}",
                        cancellationToken: Ct
                    )
                    : Modify(r, alice, change);

            if (allowed)
            {
                await Call();
            }
            else
            {
                await Missing(Call);
            }
        }

        // Everything the field needs but one bit, the others being granted by nothing: refused.
        var everything =
            Permissions.ManageNicknames
            | Permissions.ManageRoles
            | Permissions.MuteUsers
            | Permissions.DeafenUsers
            | Permissions.MoveUsers
            | Permissions.Connect
            | Permissions.ModerateUsers
            | Permissions.ManageGuild
            | Permissions.KickUsers
            | Permissions.BanUsers;
        var without = field switch
        {
            "flags" => everything & ~(Permissions.ManageGuild | Permissions.ManageRoles | Permissions.KickUsers),
            _ => everything & ~(needed & ~Permissions.Connect), // CONNECT alone mutes and moves nobody
        };

        await Run(needed, allowed: true);
        await Run(without, allowed: false);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task ModifyGuildUserAsync_MoveToAChannelTheBotCannotJoin_Returns50013()
    {
        await using var r = Ranks.Create(Permissions.MoveUsers);
        var alice = r.Member("alice");
        var first = r.Guild.VoiceChannel("first");
        var second = r.Guild.VoiceChannel("second");
        first.Join(alice);

        await Missing(() => Modify(r, alice, o => o.ChannelId = second.Id)); // MOVE_MEMBERS without CONNECT (hypothesis, UR-201)
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task ModifyGuildUserAsync_MuteAndDeafen_AreJudgedInTheVoiceChannelOfTheMember()
    {
        await using var r = Ranks.Create(Permissions.MuteUsers | Permissions.Connect);
        var alice = r.Member("alice");
        var voice = r.Guild.VoiceChannel("voice");
        voice.Join(alice);
        voice.SetPermissionOverwrite(r.Bot, allow: Permissions.DeafenUsers, deny: Permissions.MuteUsers);

        // The overwrites of the channel the member is in count, both ways (hypothesis).
        await Missing(() => Modify(r, alice, o => o.Muted = true));
        await Modify(r, alice, o => o.Deafened = true);
    }

    [Theory]
    [InlineData(Permissions.ViewChannel)]
    [InlineData(Permissions.Connect)]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("50013")]
    public async Task ModifyGuildUserAsync_VoiceChannelOfTheMemberClosedToTheBot_Returns50013ForMuteDeafenAndDisconnect(Permissions denied)
    {
        await using var r = Ranks.Create(Permissions.MuteUsers | Permissions.DeafenUsers | Permissions.MoveUsers | Permissions.Connect);
        var alice = r.Member("alice");
        var voice = r.Guild.VoiceChannel("voice");
        voice.Join(alice);
        voice.SetPermissionOverwrite(r.Guild.Id, deny: denied);

        // The implicit permissions apply: a bot that cannot view or join the channel has no permission of it (permissions.mdx).
        await Missing(() => Modify(r, alice, o => o.Muted = true));
        await Missing(() => Modify(r, alice, o => o.Deafened = true));
        await Missing(() =>
            r.Rest.SendRequestAsync(
                HttpMethod.Patch,
                new StringContent("""{"channel_id":null}""", System.Text.Encoding.UTF8, "application/json"),
                $"/guilds/{r.Guild.Id}/members/{alice}",
                cancellationToken: Ct
            )
        );
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task ModifyGuildUserAsync_Move_IsJudgedInTheChannelOfArrivalOnly()
    {
        await using var r = Ranks.Create(Permissions.MoveUsers | Permissions.Connect);
        var alice = r.Member("alice");
        var first = r.Guild.VoiceChannel("first");
        var second = r.Guild.VoiceChannel("second");
        var third = r.Guild.VoiceChannel("third");
        first.Join(alice);
        first.SetPermissionOverwrite(r.Bot, deny: Permissions.MoveUsers);
        third.SetPermissionOverwrite(r.Bot, deny: Permissions.Connect);

        // Hypothesis: the channel the member leaves is not judged, the one they join is.
        await Missing(() => Modify(r, alice, o => o.ChannelId = third.Id));
        await Modify(r, alice, o => o.ChannelId = second.Id);
    }

    [Theory]
    [InlineData("higher")]
    [InlineData("equal")]
    [InlineData("owner")]
    [InlineData("bot")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    public async Task RenameTimeoutOrKick_MemberNotBelowTheBot_Returns50013AndChangesNothing(string who)
    {
        await using var r = Ranks.Create(Permissions.ManageNicknames | Permissions.ModerateUsers | Permissions.KickUsers);
        var target = r.Target(who);

        // The nickname of a higher member and the lifting of a timeout are hypotheses (UR-201).
        await Missing(() => Modify(r, target, o => o.Nickname = "Renamed"));
        await Missing(() => Modify(r, target, o => o.TimeOutUntil = VirtualTimeProvider.DefaultNow.AddHours(1)));
        await Missing(() => Modify(r, target, o => o.TimeOutUntil = default(DateTimeOffset))); // lifting a timeout too
        await Missing(() => Kick(r, target));

        var member = r.Discord.State.FindMember(r.Guild.Id, target)!;
        Assert.Equal((null, null), (member.Nick, member.CommunicationDisabledUntil));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    public async Task RenameTimeoutAndKick_MemberBelowTheBot_Succeed()
    {
        await using var r = Ranks.Create(Permissions.ManageNicknames | Permissions.ModerateUsers | Permissions.KickUsers);
        var target = r.Target("lower");

        await Modify(r, target, o => o.Nickname = "Renamed");
        await Modify(r, target, o => o.TimeOutUntil = VirtualTimeProvider.DefaultNow.AddHours(1));
        await Kick(r, target);

        Assert.Null(r.Discord.State.FindMember(r.Guild.Id, target));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    public async Task KickGuildUserAsync_WithoutKickMembers_Returns50013BeforeTheMember()
    {
        await using var r = Ranks.Create(Permissions.BanUsers);
        var alice = r.Member("alice");

        await Missing(() => Kick(r, alice));
        await Missing(() => Kick(r, 1));

        Assert.NotNull(r.Discord.State.FindMember(r.Guild.Id, alice));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    public async Task KickGuildUserAsync_Administrator_ModeratesSeededRolesButNotAnAboveBotOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob", options: new() { RoleIds = [guild.Role("regulars")] });
        var carol = guild.Member("carol", options: new() { RoleIds = [guild.Role("admins", options: new() { AboveBot = true })] });
        using var rest = discord.CreateRestClient();

        await rest.KickGuildUserAsync(guild.Id, bob, cancellationToken: Ct);

        await Missing(() => rest.KickGuildUserAsync(guild.Id, carol, cancellationToken: Ct));
        guild.RemoveMember(carol); // the seed is never judged
    }

    [Theory]
    [InlineData("own")]
    [InlineData("higher")]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task GiveOrTakeRole_RoleNotBelowTheBot_Returns50013EvenWhenNothingWouldChange(string which)
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);
        var role = which == "own" ? r.Own : r.High;
        var without = r.Member("without");
        var holder = r.Member("holder", role);

        // Refusing a request that would change nothing is a hypothesis (UR-201).
        await Missing(() => Give(r, without, role));
        await Missing(() => Give(r, holder, role));
        await Missing(() => Take(r, holder, role));
        await Missing(() => Take(r, without, role));
        await Missing(() => Modify(r, without, o => o.RoleIds = [role]));
        await Missing(() => Modify(r, holder, o => o.RoleIds = []));

        Assert.Empty(r.RolesOf(without));
        Assert.Equal([role], r.RolesOf(holder));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task GiveOrTakeRole_RoleBelowTheBot_SucceedsWhateverTheRankOfTheMember()
    {
        // Only the roles given or taken away are limited by the hierarchy (permissions.mdx, "Permission Hierarchy").
        await using var r = Ranks.Create(Permissions.ManageRoles);
        var boss = r.Member("boss", r.High);

        await Give(r, boss, r.Low);
        await Take(r, boss, r.Low);
        await Modify(r, boss, o => o.RoleIds = [r.High, r.Low]); // the kept role is above the bot
        await Give(r, r.Guild.OwnerId, r.Low);

        Assert.Equal([r.High, r.Low], r.RolesOf(boss));
        Assert.Equal([r.Low], r.RolesOf(r.Guild.OwnerId));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    public async Task GiveOrTakeRole_WithoutManageRoles_Returns50013BeforeTheRoleAndTheMember()
    {
        await using var r = Ranks.Create(Permissions.ManageNicknames);
        var alice = r.Member("alice");

        await Missing(() => Give(r, alice, r.Low));
        await Missing(() => Give(r, 1, 2));
        await Missing(() => Take(r, alice, r.Low));
        await Missing(() => Take(r, 1, 2));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/@me")]
    public async Task ModifyCurrentGuildUserAsync_Nickname_NeedsChangeNickname()
    {
        await using var r = Ranks.Create(Permissions.ManageNicknames);
        Task Rename() => r.Rest.ModifyCurrentGuildUserAsync(r.Guild.Id, o => o.Nickname = "Robot", cancellationToken: Ct);

        await Missing(Rename);
        r.Guild.SetRolePermissions(r.Own, Permissions.ChangeNickname);
        await Rename();

        Assert.Equal("Robot", r.Discord.State.FindMember(r.Guild.Id, r.Bot)!.Nick);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/@me")]
    public async Task ModifyCurrentGuildUserAsync_WithoutANickname_NeedsNoPermission()
    {
        await using var r = Ranks.Create(Permissions.ManageNicknames);

        await r.Rest.SendRequestAsync(
            HttpMethod.Patch,
            new StringContent("""{"bio":"hello"}""", System.Text.Encoding.UTF8, "application/json"),
            $"/guilds/{r.Guild.Id}/members/@me",
            cancellationToken: Ct
        );
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}")]
    public async Task AddGuildUserAsync_NeedsCreateInstantInviteBeforeTheTokenIsRead()
    {
        await using var r = Ranks.Create(Permissions.ManageGuild);
        Task Add() => r.Rest.AddGuildUserAsync(r.Guild.Id, 1, new GuildUserProperties("not a token"), cancellationToken: Ct);

        await Missing(Add);
        r.Guild.SetRolePermissions(r.Own, Permissions.CreateInstantInvite);
        await AssertRefusedAsync(HttpStatusCode.Forbidden, 50025, Add);
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    public async Task KickGuildUserAsync_TimedOutBot_Returns50013UntilTheTimeoutEnds()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var r = Ranks.Create(Permissions.KickUsers, clock);
        var target = r.Target("lower");
        r.Guild.SetMemberTimeout(r.Bot, TimeSpan.FromHours(1));

        await Missing(() => Kick(r, target));
        clock.Advance(TimeSpan.FromHours(2));
        await Kick(r, target);

        Assert.Null(r.Discord.State.FindMember(r.Guild.Id, target));
    }
}
