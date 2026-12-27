using NetCord;
using NetCord.Gateway;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-07: Update Presence (opcode 3) and the <c>presence</c> of IDENTIFY: checked, then without effect, because the bot is assumed not to be told
/// about its own presence (hypothesis, UR-144). Opcodes 31 and 43, out of scope, stay ignored.
/// </summary>
public sealed class PresenceUpdateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("op 3"), Parity("UPDATE_PRESENCE")]
    public async Task UpdatePresence_WellFormed_IsAcceptedAndDispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        var presence = new PresenceProperties(UserStatusType.DoNotDisturb)
        {
            Activities = [new UserActivityProperties("tests", UserActivityType.Playing)],
        };
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.All, Presence = presence });
        var updates = 0;
        client.PresenceUpdate += _ =>
        {
            Interlocked.Increment(ref updates);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sequence = client.SequenceNumber;

        await client.UpdatePresenceAsync(presence, cancellationToken: Ct);
        await client.UpdatePresenceAsync(new(UserStatusType.Idle) { Since = DateTimeOffset.UnixEpoch, Afk = true }, cancellationToken: Ct);
        await client.UpdatePresenceAsync(new(UserStatusType.Invisible), cancellationToken: Ct); // since and activities null
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(0, Volatile.Read(ref updates));
        Assert.Equal((WebSocketStatus.Ready, sequence), (client.Status, client.SequenceNumber));
        Assert.Equal(3, discord.GatewayServer.Frames.Snapshot().Count(frame => frame.Opcode == 3)); // seen by the journal
    }

    [Theory, Parity("op 3"), Parity("UPDATE_PRESENCE"), Parity("4001")]
    [MemberData(nameof(MalformedPresences))]
    public async Task UpdatePresence_Malformed_ClosesWith4001(string presence)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);

        await GatewayTestSupport.SendTextAsync(connection, $$"""{"op":3,"d":{{presence}}}""");

        Assert.Equal(4001, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    [Theory, Parity("op 2"), Parity("4001")]
    [MemberData(nameof(MalformedPresences))]
    public async Task Identify_MalformedPresence_ClosesWith4001(string presence)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(
            connection,
            $$"""{"op":2,"d":{"token":"{{discord.Token.RawToken}}","properties":{},"intents":1,"presence":{{presence}} } }"""
        );

        // A null presence of IDENTIFY is an absent one.
        if (presence == "null")
        {
            await ReceiveDispatchAsync(connection, "READY");
            return;
        }

        Assert.Equal(4001, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    /// <summary>Gets presences that break the documented structure.</summary>
    public static TheoryData<string> MalformedPresences =>
        [
            "null",
            "[]",
            "{}",
            """{"status":"away"}""",
            """{"status":1}""",
            """{"status":"online","since":"now"}""",
            """{"status":"online","afk":"no"}""",
            """{"status":"online","activities":{} }""",
            """{"status":"online","activities":["tests"]}""",
            """{"status":"online","activities":[{"name":"tests"}]}""",
            """{"status":"online","activities":[{"type":0}]}""",
        ];

    [Theory]
    [InlineData(31, "null")]
    [InlineData(31, """{"guild_ids":["1"]}""")]
    [InlineData(43, "null")]
    [InlineData(43, """{"guild_id":"1","fields":["status"]}""")]
    public async Task Message_OutOfScopeOpcode_IsIgnored(int opcode, string data)
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sequence = client.SequenceNumber;

        await client.SendMessageAsync(System.Text.Encoding.UTF8.GetBytes($$"""{"op":{{opcode}},"d":{{data}}}"""), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal((WebSocketStatus.Ready, sequence), (client.Status, client.SequenceNumber));
    }
}
