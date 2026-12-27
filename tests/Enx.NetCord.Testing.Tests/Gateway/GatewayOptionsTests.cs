using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>M3-01: validation of the Gateway options by <c>FakeDiscord.Create</c> (ADR 0009, API publique).</summary>
public sealed class GatewayOptionsTests
{
    [Fact]
    public void Defaults_AllPrivilegedIntentsAndA45SecondHeartbeat()
    {
        var options = new FakeDiscordOptions();

        Assert.Equal(GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.MessageContent, options.PrivilegedIntents);
        Assert.Equal(TimeSpan.FromSeconds(45), options.GatewayHeartbeatInterval);
    }

    [Theory]
    [InlineData(GatewayIntents.Guilds)]
    [InlineData(GatewayIntents.MessageContent | GatewayIntents.GuildMessages)]
    public void Create_PrivilegedIntentsWithANonPrivilegedBit_ThrowsArgumentException(GatewayIntents intents)
    {
        Assert.Throws<ArgumentException>(() => FakeDiscord.Create(new() { PrivilegedIntents = intents }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.5)]
    [InlineData(-1)]
    [InlineData(4_294_967_295)]
    public void Create_HeartbeatIntervalOutOfRange_ThrowsArgumentOutOfRangeException(double milliseconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FakeDiscord.Create(new() { GatewayHeartbeatInterval = TimeSpan.FromMilliseconds(milliseconds) })
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4_294_967_294)]
    public async Task Create_HeartbeatIntervalAtTheBounds_IsAccepted(double milliseconds)
    {
        await using var discord = FakeDiscord.Create(new() { GatewayHeartbeatInterval = TimeSpan.FromMilliseconds(milliseconds) });

        Assert.NotNull(discord.Gateway);
    }

    [Fact]
    public async Task Create_NoPrivilegedIntent_IsAccepted()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = default });

        Assert.NotNull(discord.Gateway);
    }
}
