using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>M3-03A: <c>USER_UPDATE</c>, the current user after <c>PATCH /users/@me</c>, without intent, received by the real NetCord client.</summary>
public sealed class UserDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("USER_UPDATE")]
    public async Task ModifyCurrentUser_WithoutAnyIntent_CurrentUserUpdateRefreshesTheCache()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Intents = default });
        var updated = new ConcurrentQueue<CurrentUser>();
        client.CurrentUserUpdate += user =>
        {
            updated.Enqueue(user);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.ModifyCurrentUserAsync(o => o.Username = "RenamedBot", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var user = Assert.Single(updated);
        Assert.Equal((discord.ApplicationId, "RenamedBot"), (user.Id, user.Username));
        Assert.Equal("RenamedBot", client.Cache.User!.Username);
    }

    [Fact, Parity("USER_UPDATE")]
    public async Task ModifyCurrentUser_RawShape_IsTheCurrentUserObject()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await IdentifyRawAsync(discord, default);

        await discord.CreateRestClient().ModifyCurrentUserAsync(o => o.Username = "RenamedBot", cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "USER_UPDATE");

        Assert.Equal(Id(discord.ApplicationId), d.GetProperty("id").GetString());
        Assert.Equal("RenamedBot", d.GetProperty("username").GetString());
        Assert.True(d.GetProperty("bot").GetBoolean());
        Assert.True(d.TryGetProperty("verified", out _));
    }

    [Fact, Parity("USER_UPDATE")]
    public async Task ModifyCurrentUser_SameUsername_DispatchesNothing()
    {
        // The state commits a UserUpdated only when a value differs (FakeDiscordState.UpdateUser).
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Intents = default });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var start = client.SequenceNumber;

        await client.Rest.ModifyCurrentUserAsync(o => o.Username = client.Cache.User!.Username, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(start, client.SequenceNumber);
    }
}
