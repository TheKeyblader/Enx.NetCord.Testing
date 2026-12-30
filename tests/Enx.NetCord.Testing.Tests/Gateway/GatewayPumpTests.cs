using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01: the fact pump reads every kind of <see cref="StateChange"/> without throwing, including the facts that translate to nothing (the
/// commands of M2-07). The message and pin facts are translated since M3-03A, the command permissions and the seed removal of M1-06B since
/// M3-03B. No row of <c>docs/parity</c>.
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
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );
        await client.Rest.ModifyGlobalApplicationCommandAsync(
            discord.ApplicationId,
            command.Id,
            o => o.Description = "Say hi",
            cancellationToken: Ct
        );
        guild.SetCommandPermissions(
            command.Id,
            [new ApplicationCommandGuildPermissionProperties(alice, ApplicationCommandGuildPermissionType.User, true)]
        );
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

        // Translated since M3-03A: MESSAGE_CREATE of the message, then the pin's MESSAGE_UPDATE, CHANNEL_PINS_UPDATE and the system message's
        // MESSAGE_CREATE (their order is not asserted here). Since M3-03B: APPLICATION_COMMAND_PERMISSIONS_UPDATE and the bot's GUILD_DELETE;
        // the command facts translate to nothing, and the GUILD_MEMBER_REMOVE of alice and of the bot need GUILD_MEMBERS, which NetCord's
        // default intents leave out. Since M4-REST-08B: the audit log entry of the pin, the only gesture here that names who acts.
        Assert.Equal(afterHandshake + 7, client.SequenceNumber);
        Assert.Single(discord.Recorded.GatewayFrames, frame => frame.EventName == "GUILD_AUDIT_LOG_ENTRY_CREATE");
    }
}
