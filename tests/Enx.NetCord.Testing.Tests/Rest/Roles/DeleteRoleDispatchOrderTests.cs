using System.Collections.Concurrent;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Roles;

/// <summary>The dispatches of <c>DELETE /guilds/{guild_id}/roles/{role_id}</c>, received by the real NetCord <see cref="GatewayClient"/>.</summary>
public sealed class DeleteRoleDispatchOrderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    [Parity("GUILD_MEMBER_UPDATE")]
    [Parity("GUILD_ROLE_DELETE")]
    public async Task DeleteGuildRoleAsync_RoleHeldByAMember_SendsGuildMemberUpdateThenGuildRoleDelete()
    {
        // Observed on Discord (UR-024, 5). A member who never had the role gets no update.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        var moderators = guild.Role("Moderators");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.AddGuildUserRoleAsync(guild.Id, alice, moderators, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = new ConcurrentQueue<string>();
        client.GuildUserUpdate += user =>
        {
            events.Enqueue($"member {user.Id} {user.RoleIds.Count}");
            return default;
        };
        client.RoleDelete += args =>
        {
            events.Enqueue($"role {args.RoleId}");
            return default;
        };

        await client.Rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"member {alice} 0", $"role {moderators}"], events);
    }
}
