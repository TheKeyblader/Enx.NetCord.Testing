using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>The moderator and the reason of the gestures of the seed in the audit log (M4-REST-08A and 08B, ADR 0023, § 8).</summary>
public sealed class SeedAuditLogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BanAndRemoveMember_WithAModerator_WriteEntriesSignedByThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, "spam", moderator);
        guild.RemoveMember(bob, discord.ApplicationId);
        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(
            [
                (AuditLogEvent.GuildUserKick, bob, discord.ApplicationId, (string?)null),
                (AuditLogEvent.GuildUserBanAdd, alice, moderator, "spam"),
            ],
            entries.Select(e => (e.ActionType, e.TargetId!.Value, e.UserId!.Value, e.Reason))
        );
        Assert.Equal("moderator", entries[1].User!.Username);
    }

    [Fact]
    public async Task BanAndRemoveMember_WithoutAModerator_WriteNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, "spam");
        guild.RemoveMember(bob);

        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
        Assert.Equal("spam", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }

    [Fact]
    public async Task RemoveMember_ByThemself_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        guild.RemoveMember(alice, alice, "bye");

        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Ban_ByThemself_WritesTheirEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, moderatorId: alice);

        var entry = await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
        Assert.Equal((AuditLogEvent.GuildUserBanAdd, alice, alice), (entry.ActionType, entry.TargetId!.Value, entry.UserId!.Value));
    }

    [Fact]
    public async Task Ban_AlreadyBannedUserWithAModerator_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice);

        guild.Ban(alice, "again", moderator);

        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
        Assert.Equal("again", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }

    [Fact]
    public async Task BanAndRemoveMember_ModeratorWhoIsNotAMember_ThrowAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");

        var ban = Assert.Throws<InvalidOperationException>(() => guild.Ban(alice, moderatorId: stranger));
        var kick = Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(alice, stranger));

        Assert.Equal($"User {stranger} is not a member of guild {guild.Id} and cannot act as a moderator.", ban.Message);
        Assert.Equal(ban.Message, kick.Message);
        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
        Assert.Null(discord.State.FindBan(guild.Id, alice));
    }

    [Fact]
    public async Task BanAndRemoveMember_InvalidReason_ThrowAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var tooLong = new string('a', 513);

        Assert.Equal("reason", Assert.Throws<ArgumentException>(() => guild.Ban(alice, tooLong)).ParamName);
        Assert.Equal("reason", Assert.Throws<ArgumentException>(() => guild.RemoveMember(alice, moderator, tooLong)).ParamName);
        Assert.Equal("reason", Assert.Throws<ArgumentException>(() => guild.RemoveMember(alice, reason: "why")).ParamName);

        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
        Assert.Null(discord.State.FindBan(guild.Id, alice));
    }

    [Fact]
    public async Task Ban_BlankReason_IsNoReason()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, "  ", moderator);

        Assert.Null((await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct)).Reason);
        Assert.Null((await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }

    [Fact]
    public async Task SetMemberGestures_WithAModerator_WriteEntriesSignedByThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var role = guild.Role("VIPs");
        guild.VoiceChannel("voice").Join(alice);
        using var rest = discord.CreateRestClient();

        guild.SetMemberRoles(alice, [role], moderator, "roles");
        guild.SetMemberNickname(alice, "Ali", moderator, "nick");
        guild.SetMemberTimeout(alice, TimeSpan.FromMinutes(10), moderator, "timeout");
        guild.SetMemberMute(alice, true, moderator, "mute");
        guild.SetMemberDeaf(alice, true, moderator, "deaf");

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.All(entries, entry => Assert.Equal((moderator, alice), (entry.UserId!.Value, entry.TargetId!.Value)));
        Assert.Equal(["roles", "nick", "timeout", "mute", "deaf"], entries.Select(entry => entry.Reason));
        Assert.Equal(
            [
                AuditLogEvent.GuildUserRoleUpdate,
                AuditLogEvent.GuildUserUpdate,
                AuditLogEvent.GuildUserUpdate,
                AuditLogEvent.GuildUserUpdate,
                AuditLogEvent.GuildUserUpdate,
            ],
            entries.Select(entry => entry.ActionType)
        );
        Assert.Equal([$$"""$add: none -> [{"id":"{{role}}","name":"VIPs"}]"""], ChangesOf(entries[0]));
        Assert.Equal(["nick: none -> \"Ali\""], ChangesOf(entries[1]));
        Assert.Equal(["communication_disabled_until: none -> \"2020-01-01T00:10:00.0000000\\u002B00:00\""], ChangesOf(entries[2]));
        Assert.Equal(["mute: false -> true"], ChangesOf(entries[3]));
        Assert.Equal(["deaf: false -> true"], ChangesOf(entries[4]));
    }

    [Fact]
    public async Task SetMemberGesturesAndDeleteMessage_ModeratorIsTheTarget_OnlyTheDeletionWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var role = guild.Role("VIPs");
        var general = guild.TextChannel("general");
        var message = general.Message("mine", alice);
        guild.VoiceChannel("voice").Join(alice);
        using var rest = discord.CreateRestClient();

        general.DeleteMessage(message, alice, "regret");
        guild.SetMemberRoles(alice, [role], alice);
        guild.SetMemberNickname(alice, "Ali", alice);
        guild.SetMemberTimeout(alice, TimeSpan.FromMinutes(10), alice);
        guild.SetMemberMute(alice, true, alice);
        guild.SetMemberDeaf(alice, true, alice);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(5, entries.Length);
        Assert.All(entries, entry => Assert.Equal((alice, alice), (entry.UserId!.Value, entry.TargetId!.Value)));
        Assert.DoesNotContain(AuditLogEvent.MessageDelete, entries.Select(entry => entry.ActionType));
        Assert.Null(discord.State.FindMessage(general.Id, message));
    }

    [Fact]
    public async Task Gestures_WithoutAModeratorInsideAnOrigin_WriteNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var outer = guild.Member("outer");
        var alice = guild.Member("alice");
        var role = guild.Role("VIPs");
        var general = guild.TextChannel("general");
        var message = general.Message("hi", alice);
        guild.VoiceChannel("voice").Join(alice);
        using var rest = discord.CreateRestClient();

        using (discord.State.ActAs(new(outer, "not this one")))
        {
            guild.SetMemberRoles(alice, [role]);
            guild.SetMemberNickname(alice, "Ali");
            guild.SetMemberTimeout(alice, TimeSpan.FromMinutes(10));
            guild.SetMemberMute(alice, true);
            guild.SetMemberDeaf(alice, true);
            general.DeleteMessage(message);
        }

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
        Assert.True(discord.State.FindMember(guild.Id, alice)!.Mute);
    }

    [Fact]
    public async Task SetMemberGestures_WithAModeratorButNoChange_WriteNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var role = guild.Role("VIPs");
        var alice = guild.Member("alice", options: new() { RoleIds = [role], Nickname = "Ali" });
        guild.VoiceChannel("voice").Join(alice);
        using var rest = discord.CreateRestClient();

        guild.SetMemberRoles(alice, [role], moderator);
        guild.SetMemberNickname(alice, "Ali", moderator);
        guild.SetMemberTimeout(alice, null, moderator);
        guild.SetMemberMute(alice, false, moderator);
        guild.SetMemberDeaf(alice, false, moderator);

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    public async Task DeleteMessage_ByAModeratorInEveryKindOfChannel_WritesAnEntryNamingIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var voice = guild.VoiceChannel("voice");
        var thread = general.Thread("topic", ownerId: alice);
        using var rest = discord.CreateRestClient();

        general.DeleteMessage(general.Message("a", alice), moderator, "text");
        voice.DeleteMessage(voice.Message("b", alice), moderator, "voice");
        thread.DeleteMessage(thread.Message("c", alice), moderator, "thread");

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [(general.Id, "text"), (voice.Id, "voice"), (thread.Id, "thread")],
            entries.Select(entry => (entry.Options!.ChannelId!.Value, entry.Reason!))
        );
        Assert.All(entries, entry =>
            Assert.Equal(
                (AuditLogEvent.MessageDelete, moderator, alice, 1),
                (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Options!.Count!.Value)
            )
        );
    }

    [Fact]
    public async Task Pin_ByAUser_WritesAnEntrySignedByThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var general = guild.TextChannel("general");
        var message = general.Message("rules", alice);
        using var rest = discord.CreateRestClient();

        general.Pin(message, bob);
        general.Pin(message, bob); // already pinned

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.MessagePin, bob, alice, (string?)null),
            (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason)
        );
        Assert.Equal((general.Id, message), (entry.Options!.ChannelId!.Value, entry.Options.MessageId!.Value));
    }

    [Fact]
    public async Task Pin_ByAUserWhoIsNotAMember_WritesAnEntrySignedByThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");
        var general = guild.TextChannel("general");
        var message = general.Message("rules", alice);
        using var rest = discord.CreateRestClient();

        general.Pin(message, stranger);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((AuditLogEvent.MessagePin, stranger, alice), (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value));
        Assert.Equal("stranger", entry.User!.Username);
    }

    [Theory]
    [InlineData("roles")]
    [InlineData("nickname")]
    [InlineData("timeout")]
    [InlineData("mute")]
    [InlineData("deaf")]
    [InlineData("delete")]
    public async Task ModeratorGestures_InvalidModeratorOrReason_ThrowAndWriteNothing(string gesture)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");
        var role = guild.Role("VIPs");
        var general = guild.TextChannel("general");
        var message = general.Message("hi", alice);
        guild.VoiceChannel("voice").Join(alice);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();
        void Run(ulong? by, string? reason)
        {
            switch (gesture)
            {
                case "roles":
                    guild.SetMemberRoles(alice, [role], by, reason);
                    break;
                case "nickname":
                    guild.SetMemberNickname(alice, "Ali", by, reason);
                    break;
                case "timeout":
                    guild.SetMemberTimeout(alice, TimeSpan.FromMinutes(10), by, reason);
                    break;
                case "mute":
                    guild.SetMemberMute(alice, true, by, reason);
                    break;
                case "deaf":
                    guild.SetMemberDeaf(alice, true, by, reason);
                    break;
                default:
                    general.DeleteMessage(message, by, reason);
                    break;
            }
        }

        var unknown = Assert.Throws<InvalidOperationException>(() => Run(stranger, null));
        var tooLong = Assert.Throws<ArgumentException>(() => Run(moderator, new string('a', 513)));
        var unsigned = Assert.Throws<ArgumentException>(() => Run(null, "why"));

        Assert.Equal($"User {stranger} is not a member of guild {guild.Id} and cannot act as a moderator.", unknown.Message);
        Assert.Equal(("reason", "reason"), (tooLong.ParamName, unsigned.ParamName));
        Assert.Empty(Drain(subscription));
        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Theory]
    [InlineData("nickname")]
    [InlineData("delete")]
    [InlineData("pin")]
    public async Task ModeratorGestures_IdGeneratorFailsOnTheEntry_WriteNothing(string gesture)
    {
        var ids = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at => allowed-- > 0 ? ids.Next(at) : throw new InvalidOperationException("No more IDs."));
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var message = general.Message("hi", alice);
        using var subscription = discord.State.SubscribeGateway();

        allowed = gesture == "pin" ? 1 : 0; // a pin allocates its system message first
        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            switch (gesture)
            {
                case "nickname":
                    guild.SetMemberNickname(alice, "Ali", moderator);
                    break;
                case "delete":
                    general.DeleteMessage(message, moderator);
                    break;
                default:
                    general.Pin(message, moderator);
                    break;
            }
        });

        Assert.Equal("No more IDs.", exception.Message);
        Assert.Null(discord.State.FindMember(guild.Id, alice)!.Nick);
        Assert.False(discord.State.FindMessage(general.Id, message)!.Pinned);
        Assert.Empty(Drain(subscription));
    }
}
