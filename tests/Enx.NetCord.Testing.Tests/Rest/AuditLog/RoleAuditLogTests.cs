using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>The entries of the roles, actions 30 to 32 (M4-REST-08D, ADR 0023), read through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class RoleAuditLogTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";
    private const string Create = "POST /guilds/{guild_id}/roles";
    private const string Patch = "PATCH /guilds/{guild_id}/roles/{role_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/roles/{role_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity(Create)]
    public async Task CreateGuildRoleAsync_Role_WritesEveryStoredFieldAsANewValue()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new()
            {
                Name = "VIPs",
                Permissions = Permissions.SendMessages,
                Hoist = true,
            },
            Reason("perk"),
            Ct
        );

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.RoleCreate, discord.ApplicationId, role.Id, "perk"),
            (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason!)
        );
        Assert.Null(entry.Options);
        Assert.Equal(
            [
                "name: none -> \"VIPs\"",
                $"permissions: none -> \"{(ulong)Permissions.SendMessages}\"",
                "color: none -> 0",
                "colors: none -> {\"primary_color\":0,\"secondary_color\":null,\"tertiary_color\":null}",
                "hoist: none -> true",
                "managed: none -> false",
                "mentionable: none -> false",
            ],
            ChangesOf(entry)
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildRoleAsync_ChangedFields_WritesOnlyThoseAndNothingWithoutEffect()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildRoleAsync(guild.Id, role, o => o.Name = "VIPs", cancellationToken: Ct);
        await rest.ModifyGuildRoleAsync(
            guild.Id,
            role,
            o =>
            {
                o.Name = "Regulars";
                o.Colors = new(new Color(0xFF0000));
                o.Mentionable = true;
            },
            Reason("rename"),
            Ct
        );

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((AuditLogEvent.RoleUpdate, role, "rename"), (entry.ActionType, entry.TargetId!.Value, entry.Reason!));
        Assert.Equal(
            [
                "name: \"VIPs\" -> \"Regulars\"",
                "color: 0 -> 16711680",
                "colors: {\"primary_color\":0,\"secondary_color\":null,\"tertiary_color\":null} -> "
                    + "{\"primary_color\":16711680,\"secondary_color\":null,\"tertiary_color\":null}",
                "mentionable: false -> true",
            ],
            ChangesOf(entry)
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity(Delete)]
    public async Task DeleteGuildRoleAsync_RoleInUse_WritesOneEntryAndNothingForWhatItTakes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        guild.Member("alice", options: new() { RoleIds = [role] });
        guild.TextChannel("general").SetPermissionOverwrite(role, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        await rest.DeleteGuildRoleAsync(guild.Id, role, Reason("gone"), Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.RoleDelete, discord.ApplicationId, role, "gone"),
            (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason!)
        );
        Assert.Contains("name: \"VIPs\" -> none", ChangesOf(entry));
        Assert.All(ChangesOf(entry), change => Assert.EndsWith(" -> none", change, StringComparison.Ordinal));
    }
}
