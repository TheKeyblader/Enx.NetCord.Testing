using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>The entries of the member routes, actions 24 to 27 (M4-REST-08B, ADR 0023), read through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class MemberAuditLogTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";
    private const string Patch = "PATCH /guilds/{guild_id}/members/{user_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildUserAsync_NicknameThenTimeout_WritesMemberUpdatesWithTheChangedKeys()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var until = VirtualTimeProvider.DefaultNow.AddHours(1);

        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Nickname = "Ali", Reason("rules"), Ct);
        await rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Nickname = string.Empty;
                o.TimeOutUntil = until;
            },
            cancellationToken: Ct
        );
        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.TimeOutUntil = default(DateTimeOffset), cancellationToken: Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(3, entries.Length);
        Assert.All(entries, entry =>
        {
            Assert.Equal(AuditLogEvent.GuildUserUpdate, entry.ActionType);
            Assert.Equal((discord.ApplicationId, alice), (entry.UserId!.Value, entry.TargetId!.Value));
            Assert.Null(entry.Options);
        });
        Assert.Equal(["rules", null, null], entries.Select(entry => entry.Reason));
        Assert.Equal(["nick: none -> \"Ali\""], ChangesOf(entries[0]));
        var timeout = "\"2020-01-01T01:00:00.0000000\\u002B00:00\"";
        Assert.Equal(["nick: \"Ali\" -> none", $"communication_disabled_until: none -> {timeout}"], ChangesOf(entries[1]));
        Assert.Equal([$"communication_disabled_until: {timeout} -> none"], ChangesOf(entries[2]));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildUserAsync_MuteAndDeafen_WritesOnlyTheFlagThatChanges()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.VoiceChannel("voice").Join(alice);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Muted = true;
                o.Deafened = true;
            },
            cancellationToken: Ct
        );
        await rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Muted = true;
                o.Deafened = false;
            },
            cancellationToken: Ct
        );

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(2, entries.Length);
        Assert.Equal(["mute: false -> true", "deaf: false -> true"], ChangesOf(entries[0]));
        Assert.Equal(["deaf: true -> false"], ChangesOf(entries[1]));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildUserAsync_RolesGivenAndTaken_WritesOneEntryWithAddThenRemove()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("First");
        var second = guild.Role("Second");
        var third = guild.Role("Third");
        var fourth = guild.Role("Fourth");
        var alice = guild.Member("alice", options: new() { RoleIds = [second, first] });
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.RoleIds = [fourth, third], cancellationToken: Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((AuditLogEvent.GuildUserRoleUpdate, alice), (entry.ActionType, entry.TargetId!.Value));
        Assert.Null(entry.Options);
        Assert.Equal(
            [
                $$"""$add: none -> [{"id":"{{third}}","name":"Third"},{"id":"{{fourth}}","name":"Fourth"}]""",
                $$"""$remove: none -> [{"id":"{{first}}","name":"First"},{"id":"{{second}}","name":"Second"}]""",
            ],
            ChangesOf(entry)
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    public async Task AddAndRemoveGuildUserRoleAsync_EachChange_WritesAnEntryWithItsRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        await rest.AddGuildUserRoleAsync(guild.Id, alice, role, Reason("in"), Ct);
        await rest.AddGuildUserRoleAsync(guild.Id, alice, role, cancellationToken: Ct); // already given
        await rest.RemoveGuildUserRoleAsync(guild.Id, alice, role, Reason("out"), Ct);
        await rest.RemoveGuildUserRoleAsync(guild.Id, alice, role, cancellationToken: Ct); // already taken

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [(AuditLogEvent.GuildUserRoleUpdate, alice, "in"), (AuditLogEvent.GuildUserRoleUpdate, alice, "out")],
            entries.Select(entry => (entry.ActionType, entry.TargetId!.Value, entry.Reason!))
        );
        var value = $$"""[{"id":"{{role}}","name":"VIPs"}]""";
        Assert.Equal([$"$add: none -> {value}"], ChangesOf(entries[0]));
        Assert.Equal([$"$remove: none -> {value}"], ChangesOf(entries[1]));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildUserAsync_MoveThenDisconnect_WritesMoveAndDisconnectWithoutATarget()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var lobby = guild.VoiceChannel("lobby");
        var afk = guild.VoiceChannel("afk");
        lobby.Join(alice);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.ChannelId = lobby.Id, cancellationToken: Ct); // already there
        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.ChannelId = afk.Id, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();
        await DisconnectAsync(rest, guild.Id, alice);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.GuildUserMove, AuditLogEvent.GuildUserDisconnect], entries.Select(entry => entry.ActionType));
        Assert.All(entries, entry =>
        {
            Assert.Null(entry.TargetId);
            Assert.Empty(entry.Changes);
            Assert.Equal(1, entry.Options!.Count);
        });
        Assert.Equal([afk.Id, null], entries.Select(entry => entry.Options!.ChannelId));
        Assert.Null(Assert.Single(Drain(subscription).OfType<VoiceStateUpdated>()).VoiceState.ChannelId);
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildUserAsync_UpdateRolesAndMoveAtOnce_WritesThreeEntriesInThatOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        var alice = guild.Member("alice");
        var lobby = guild.VoiceChannel("lobby");
        var afk = guild.VoiceChannel("afk");
        lobby.Join(alice);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.ChannelId = afk.Id;
                o.RoleIds = [role];
                o.Nickname = "Ali";
            },
            Reason("all"),
            Ct
        );

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [AuditLogEvent.GuildUserUpdate, AuditLogEvent.GuildUserRoleUpdate, AuditLogEvent.GuildUserMove],
            entries.Select(entry => entry.ActionType)
        );
        Assert.All(entries, entry => Assert.Equal("all", entry.Reason));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildUserAsync_NothingThatIsLogged_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        var alice = guild.Member("alice", options: new() { RoleIds = [role], Nickname = "Ali" });
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Nickname = "Ali";
                o.RoleIds = [role];
                o.GuildFlags = GuildUserFlags.BypassesVerification; // a change of a field the log does not carry
            },
            cancellationToken: Ct
        );

        Assert.Equal(
            GuildUserFlags.BypassesVerification,
            (await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct)).GuildFlags
        );
        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildUserAsync_Refused_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildUserAsync(
                guild.Id,
                alice,
                o =>
                {
                    o.Nickname = "Ali";
                    o.Muted = true; // not in voice
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal(40032, exception.Error!.Code);
        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(Route)]
    [Parity("PATCH /guilds/{guild_id}/members/@me")]
    public async Task ModifyCurrentGuildUserAsync_Nickname_WritesAnEntryWhoseAuthorIsItsTarget()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.ModifyCurrentGuildUserAsync(guild.Id, o => o.Nickname = "Helper", Reason("me"), Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.GuildUserUpdate, discord.ApplicationId, discord.ApplicationId, "me"),
            (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason!)
        );
        Assert.Equal(["nick: none -> \"Helper\""], ChangesOf(entry));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ModifyGuildUserAsync_IdGeneratorFailsOnAnEntry_WritesNothing(int allowedEntries)
    {
        var ids = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at => allowed-- > 0 ? ids.Next(at) : throw new InvalidOperationException("No more IDs."));
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        var alice = guild.Member("alice");
        var lobby = guild.VoiceChannel("lobby");
        var afk = guild.VoiceChannel("afk");
        lobby.Join(alice);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        allowed = allowedEntries;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rest.ModifyGuildUserAsync(
                guild.Id,
                alice,
                o =>
                {
                    o.Nickname = "Ali";
                    o.RoleIds = [role];
                    o.ChannelId = afk.Id;
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal("No more IDs.", exception.Message);
        var member = discord.State.FindMember(guild.Id, alice)!;
        Assert.Null(member.Nick);
        Assert.Empty(member.RoleIds.AsEnumerable());
        Assert.Empty(Drain(subscription));
        allowed = int.MaxValue;
        Assert.Empty(await ReadLogAsync(rest, guild.Id));

        // Still in the lobby: moving there changes nothing.
        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.ChannelId = lobby.Id, cancellationToken: Ct);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task AddGuildUserRoleAsync_IdGeneratorFailsOnTheEntry_GivesNoRole()
    {
        var ids = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at => allowed-- > 0 ? ids.Next(at) : throw new InvalidOperationException("No more IDs."));
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        allowed = 0;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rest.AddGuildUserRoleAsync(guild.Id, alice, role, cancellationToken: Ct)
        );

        Assert.Equal("No more IDs.", exception.Message);
        Assert.Empty(discord.State.FindMember(guild.Id, alice)!.RoleIds.AsEnumerable());
        Assert.Empty(Drain(subscription));
    }
}
