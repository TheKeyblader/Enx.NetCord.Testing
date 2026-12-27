using NetCord;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// The example of amendment 04O of ADR 0004: what a connected bot sees of the presence the seed sets. The gesture itself is in
/// <see cref="SeedPresenceTests"/>, each rule of the dispatch in <c>Gateway/PresenceDispatchTests</c>.
/// </summary>
public sealed class SeedPresenceGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("PRESENCE_UPDATE"), Parity("GUILD_CREATE")]
    public async Task SeedPresence_AliceStartsPlaying_ReachesTheBotUnderGuildPresences()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        discord.Seed.SetPresence(alice, UserStatusType.Idle); // before the bot connects: in the presences of GUILD_CREATE
        using var client = await ConnectAsync(discord);
        Assert.Equal(UserStatusType.Idle, client.Cache.Guilds[guild.Id].Presences[alice].Status);
        var seen = new List<Presence>();
        client.PresenceUpdate += presence =>
        {
            seen.Add(presence);
            return default;
        };

        discord.Seed.SetPresence(
            alice,
            UserStatusType.Online,
            new() { Activities = [new("Rocket League")], Platforms = [Platform.Mobile] }
        );
        discord.Seed.SetPresence(alice, UserStatusType.Offline);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(2, seen.Count);
        Assert.Equal(("Rocket League", UserStatusType.Online), (seen[0].Activities[0].Name, seen[0].Platform[Platform.Mobile]));
        Assert.Equal(UserStatusType.Offline, seen[^1].Status);
    }

    private static async Task<GatewayClient> ConnectAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildPresences });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }
}
