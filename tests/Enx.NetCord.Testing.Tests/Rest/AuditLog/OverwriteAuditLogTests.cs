using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>The entries of the permission overwrites, actions 13 to 15 (M4-REST-08D, ADR 0023), read through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class OverwriteAuditLogTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";
    private const string Put = "PUT /channels/{channel_id}/permissions/{overwrite_id}";
    private const string Delete = "DELETE /channels/{channel_id}/permissions/{overwrite_id}";
    private const string Patch = "PATCH /channels/{channel_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity(Put)]
    [Parity(Delete)]
    public async Task ChannelPermissions_AddedModifiedAndRemoved_WriteOneEntryEach()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var role = guild.Role("Muted");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelPermissionsAsync(general.Id, ForRole(role, deny: Permissions.SendMessages), Reason("quiet"), Ct);
        await rest.ModifyGuildChannelPermissionsAsync(
            general.Id,
            ForRole(role, Permissions.AddReactions, Permissions.SendMessages),
            cancellationToken: Ct
        );
        // Written back as it is: nothing.
        await rest.ModifyGuildChannelPermissionsAsync(
            general.Id,
            ForRole(role, Permissions.AddReactions, Permissions.SendMessages),
            cancellationToken: Ct
        );
        await rest.DeleteGuildChannelPermissionAsync(general.Id, role, cancellationToken: Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [AuditLogEvent.ChannelOverwriteCreate, AuditLogEvent.ChannelOverwriteUpdate, AuditLogEvent.ChannelOverwriteDelete],
            entries.Select(entry => entry.ActionType)
        );
        Assert.All(entries, entry =>
        {
            Assert.Equal((discord.ApplicationId, general.Id), (entry.UserId!.Value, entry.TargetId!.Value));
            var options = entry.Options!;
            Assert.Equal((role, PermissionOverwriteType.Role, "Muted"), (options.Id!.Value, options.Type!.Value, options.RoleName!));
        });
        Assert.Equal(["quiet", null, null], entries.Select(entry => entry.Reason));
        var deny = (ulong)Permissions.SendMessages;
        var allow = (ulong)Permissions.AddReactions;
        Assert.Equal(
            [$"id: none -> \"{role}\"", "type: none -> 0", "allow: none -> \"0\"", $"deny: none -> \"{deny}\""],
            ChangesOf(entries[0])
        );
        Assert.Equal([$"allow: \"0\" -> \"{allow}\""], ChangesOf(entries[1]));
        Assert.Equal(
            [$"id: \"{role}\" -> none", "type: 0 -> none", $"allow: \"{allow}\" -> none", $"deny: \"{deny}\" -> none"],
            ChangesOf(entries[2])
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity(Put)]
    public async Task ModifyGuildChannelPermissionsAsync_MemberOverwrite_HasNoRoleName()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelPermissionsAsync(
            general.Id,
            new(alice, PermissionOverwriteType.User) { Allowed = Permissions.SendMessages },
            cancellationToken: Ct
        );

        var options = Assert.Single(await ReadLogAsync(rest, guild.Id)).Options!;
        Assert.Equal((alice, PermissionOverwriteType.User), (options.Id!.Value, options.Type!.Value));
        Assert.Null(options.RoleName);
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildChannelAsync_NameAndOverwrites_WritesTheUpdateThenOneEntryForEachOverwrite()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var kept = guild.Role("Kept");
        var changed = guild.Role("Changed");
        var removed = guild.Role("Removed");
        var added = guild.Role("Added");
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(kept, deny: Permissions.SendMessages);
        general.SetPermissionOverwrite(removed, deny: Permissions.SendMessages);
        general.SetPermissionOverwrite(changed, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(
            general.Id,
            o =>
            {
                o.Name = "main";
                o.PermissionOverwrites =
                [
                    ForRole(added, Permissions.AddReactions),
                    ForRole(kept, deny: Permissions.SendMessages),
                    ForRole(changed, deny: Permissions.AddReactions),
                ];
            },
            Reason("audit"),
            Ct
        );

        var entries = await ReadLogAsync(rest, guild.Id);
        // The channel, then the overwrites added or modified in the order of the new list, then those removed (hypothesis, UR-244).
        Assert.Equal(
            [
                (AuditLogEvent.ChannelUpdate, null),
                (AuditLogEvent.ChannelOverwriteCreate, (ulong?)added),
                (AuditLogEvent.ChannelOverwriteUpdate, changed),
                (AuditLogEvent.ChannelOverwriteDelete, removed),
            ],
            entries.Select(entry => (entry.ActionType, entry.Options?.Id))
        );
        Assert.All(entries, entry => Assert.Equal((general.Id, "audit"), (entry.TargetId!.Value, entry.Reason!)));
        Assert.Equal(["name: \"general\" -> \"main\""], ChangesOf(entries[0]));
        var send = (ulong)Permissions.SendMessages;
        var react = (ulong)Permissions.AddReactions;
        Assert.Equal([$"deny: \"{send}\" -> \"{react}\""], ChangesOf(entries[2]));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildChannelAsync_SameOverwrites_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Muted");
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(role, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(
            general.Id,
            o => o.PermissionOverwrites = [ForRole(role, deny: Permissions.SendMessages)],
            cancellationToken: Ct
        );

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Put)]
    public async Task ModifyGuildChannelPermissionsAsync_Category_WritesNothingForTheSynchronisedChildren()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Muted");
        var lobby = guild.Category("lobby");
        lobby.TextChannel("synced");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelPermissionsAsync(lobby.Id, ForRole(role, deny: Permissions.SendMessages), cancellationToken: Ct);

        Assert.Equal(lobby.Id, Assert.Single(await ReadLogAsync(rest, guild.Id)).TargetId!.Value);
    }

    private static PermissionOverwriteProperties ForRole(ulong roleId, Permissions allow = default, Permissions deny = default) =>
        new(roleId, PermissionOverwriteType.Role) { Allowed = allow, Denied = deny };
}
