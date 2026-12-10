using Enx.NetCord.Testing.State;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01: the fact pump reads every kind of <see cref="StateChange"/> without throwing, including the facts it does not translate
/// yet (commands of M2-07, seed removal and pin of M1-06B): their dispatches come with M3-03. No row of <c>docs/parity</c>.
/// </summary>
public sealed class GatewayPumpTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pump_UntranslatedFacts_AreReadWithoutBreakingTheSession()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var afterHandshake = client.SequenceNumber; // READY and the initial GUILD_CREATE (M3-02)

        // ApplicationCommandCreated, ApplicationCommandUpdated, CommandPermissionsUpdated, ApplicationCommandDeleted.
        var command = await client.Rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId, new SlashCommandProperties("greet", "Say hello"), cancellationToken: Ct);
        await client.Rest.ModifyGlobalApplicationCommandAsync(discord.ApplicationId, command.Id, o => o.Description = "Say hi", cancellationToken: Ct);
        var permissions = discord.State.SetCommandPermissions(
            StateCaller.Fixture, discord.ApplicationId, guild.Id, command.Id, [new CommandPermissionEntry(alice, 2, true)]);
        Assert.True(permissions.TryGetValue(out _));
        await client.Rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, command.Id, cancellationToken: Ct);

        // MessageCreated, ChannelPinsUpdated and the pin system message, MemberRemoved (seed gestures of M1-06B).
        var message = general.Message("rules", alice);
        general.Pin(message, alice);
        guild.RemoveMember(alice);

        // MemberRemoved of the bot: the pump updates its guild set.
        guild.RemoveMember(discord.ApplicationId);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(WebSocketStatus.Ready, client.Status);
        Assert.Equal(2, afterHandshake);
        Assert.Equal(afterHandshake, client.SequenceNumber); // none of these facts is translated yet (M3-03)
    }
}
