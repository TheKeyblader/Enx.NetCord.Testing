using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>
/// The entries of the position batches, actions 16 and 33 (M4-REST-08D, ADR 0023): a count, no change. NetCord's
/// <c>AuditLogEvent</c> has no name for either, so they are read by their wire value.
/// </summary>
public sealed class PositionAuditLogTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";
    private const string Channels = "PATCH /guilds/{guild_id}/channels";
    private const string Roles = "PATCH /guilds/{guild_id}/roles";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity(Channels)]
    public async Task ModifyGuildChannelPositionsAsync_MovedChannels_WritesACountThatMergesForFiveMinutes()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("lobby");
        var a = guild.TextChannel("a");
        var b = guild.TextChannel("b");
        using var rest = discord.CreateRestClient();

        // Nothing moves: no entry.
        await rest.ModifyGuildChannelPositionsAsync(guild.Id, [new(a.Id) { Position = 0 }], cancellationToken: Ct);
        await rest.ModifyGuildChannelPositionsAsync(
            guild.Id,
            [new(a.Id) { Position = 5 }, new(b.Id) { Position = 6 }],
            Reason("order"),
            Ct
        );
        clock.Advance(TimeSpan.FromMinutes(4));
        await rest.ModifyGuildChannelPositionsAsync(guild.Id, [new(a.Id) { ParentId = lobby.Id }], cancellationToken: Ct);
        var merged = Assert.Single(await ReadLogAsync(rest, guild.Id));
        clock.Advance(TimeSpan.FromMinutes(1));
        await rest.ModifyGuildChannelPositionsAsync(guild.Id, [new(b.Id) { Position = 1 }], cancellationToken: Ct);

        Assert.Equal((16, discord.ApplicationId, "order"), ((int)merged.ActionType, merged.UserId!.Value, merged.Reason!));
        Assert.Null(merged.TargetId);
        Assert.Empty(merged.Changes);
        Assert.Equal(3, merged.Options!.Count);
        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([(16, (int?)3), (16, 1)], entries.Select(entry => ((int)entry.ActionType, entry.Options!.Count)));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Channels)]
    public async Task ModifyGuildChannelPositionsAsync_LockPermissions_WritesTheCountAloneForTheCopiedOverwrites()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var muted = guild.Role("Muted");
        var old = guild.Role("Old");
        var lobby = guild.Category("lobby");
        lobby.SetPermissionOverwrite(muted, deny: Permissions.SendMessages);
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(old, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelPositionsAsync(
            guild.Id,
            [new(general.Id) { ParentId = lobby.Id, LockPermissions = true }],
            cancellationToken: Ct
        );

        // The copy removes one overwrite and adds another: neither has an entry.
        var moved = Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(general.Id, cancellationToken: Ct));
        Assert.Equal([muted], moved.PermissionOverwrites.Keys);
        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((16, 1), ((int)entry.ActionType, entry.Options!.Count));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Roles)]
    public async Task ModifyGuildRolePositionsAsync_MovedRoles_WritesACount()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("First");
        var second = guild.Role("Second");
        using var rest = discord.CreateRestClient();
        var positions = (discord.State.FindRole(first)!.Position, discord.State.FindRole(second)!.Position);

        // Nothing moves: the positions they have, and @everyone, which never moves.
        await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new(first) { Position = positions.Item1 }, new(guild.Id) { Position = 4 }],
            cancellationToken: Ct
        );
        await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new(first) { Position = positions.Item2 }, new(second) { Position = positions.Item1 }],
            cancellationToken: Ct
        );

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((33, 2), ((int)entry.ActionType, entry.Options!.Count));
        Assert.Null(entry.TargetId);
        Assert.Empty(entry.Changes);
    }
}
