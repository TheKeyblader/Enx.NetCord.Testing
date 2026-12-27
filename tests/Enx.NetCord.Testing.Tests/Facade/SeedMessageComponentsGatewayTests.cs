using System.Text.Json;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>The <c>MESSAGE_CREATE</c> of a seeded message carries its components and flags (M2-05E, amendment 04I of ADR 0004).</summary>
public sealed class SeedMessageComponentsGatewayTests
{
    [Fact, Parity("MESSAGE_CREATE")]
    public async Task SeedMessage_WithComponents_MessageCreateCarriesThemAndTheV2Flag()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        general.Message(
            string.Empty,
            discord.ApplicationId,
            options: new SeededMessageOptions { ComponentsV2 = true, Components = [new TextDisplayProperties("hello")] }
        );
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        Assert.Equal(32768, d.GetProperty("flags").GetInt32());
        var component = Assert.Single(d.GetProperty("components").EnumerateArray());
        Assert.Equal(
            (10, 1, "hello"),
            (component.GetProperty("type").GetInt32(), component.GetProperty("id").GetInt32(), component.GetProperty("content").GetString())
        );
    }

    [Fact, Parity("MESSAGE_CREATE")]
    public async Task SeedMessage_WithoutComponents_MessageCreateCarriesAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        general.Message("plain", discord.ApplicationId);
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        Assert.Equal(JsonValueKind.Array, d.GetProperty("components").ValueKind);
        Assert.Equal(0, d.GetProperty("components").GetArrayLength());
    }
}
