using System.Text.Json;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Gateway;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Pins;

/// <summary>What the Gateway of the bot receives after the pin routes, read on a raw connection to see the order and the exact <c>d</c>.</summary>
public sealed class PinDispatchTests
{
    [Fact]
    [Parity("CHANNEL_PINS_UPDATE")]
    [Parity("MESSAGE_UPDATE")]
    public async Task PinUnpinAndUnpinAgain_Dispatches_FollowTheObservedOrder()
    {
        // UR-017 (observed 2026-12-06 and 2026-12-27): the order of MESSAGE_UPDATE and CHANNEL_PINS_UPDATE is not stable on Discord. The
        // fake keeps one order per case, each of them observed: pin = MESSAGE_UPDATE, CHANNEL_PINS_UPDATE, then MESSAGE_CREATE; unpin of a
        // pinned message = CHANNEL_PINS_UPDATE, MESSAGE_UPDATE; unpin of a message that is not pinned = MESSAGE_UPDATE, CHANNEL_PINS_UPDATE.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("rules", guild.Member("alice"));
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        using var rest = discord.CreateRestClient();

        await rest.PinMessageAsync(general.Id, message, cancellationToken: Ct);
        var pin = await NextDispatchesAsync(connection, 3);
        await rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct);
        var unpin = await NextDispatchesAsync(connection, 2);
        await rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct);
        var again = await NextDispatchesAsync(connection, 2);

        Assert.Equal(["MESSAGE_UPDATE", "CHANNEL_PINS_UPDATE", "MESSAGE_CREATE"], pin.Select(d => d.Name));
        Assert.Equal(["CHANNEL_PINS_UPDATE", "MESSAGE_UPDATE"], unpin.Select(d => d.Name));
        Assert.Equal(["MESSAGE_UPDATE", "CHANNEL_PINS_UPDATE"], again.Select(d => d.Name));
        Assert.All(new[] { unpin[1].Data, again[0].Data }, update =>
        {
            Assert.False(update.GetProperty("pinned").GetBoolean());
            Assert.Equal(JsonValueKind.Null, update.GetProperty("edited_timestamp").ValueKind);
        });
        Assert.Equal(JsonValueKind.Null, again[1].Data.GetProperty("last_pin_timestamp").ValueKind);
    }

    [Fact]
    [Parity("CHANNEL_PINS_UPDATE")]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task DeletingTheOnlyPinThenUnpinning_Dispatches_NoPinsUpdateUntilTheUnpinThatReportsNone()
    {
        // UR-143 (observed 2026-12-27): deleting a pinned message dispatches MESSAGE_DELETE alone and keeps its date on the channel; the
        // unpin of a message that was never pinned then reports null, the latest of the pins that remain.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var pinned = general.Message("pinned", alice);
        var other = general.Message("never pinned", alice);
        using var rest = discord.CreateRestClient();
        await rest.PinMessageAsync(general.Id, pinned, cancellationToken: Ct);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        await rest.DeleteMessageAsync(general.Id, pinned, cancellationToken: Ct);
        using var stale = await GetRawAsync(rest, $"/channels/{general.Id}");
        await rest.UnpinMessageAsync(general.Id, other, cancellationToken: Ct);
        var dispatches = await NextDispatchesAsync(connection, 3);
        using var refreshed = await GetRawAsync(rest, $"/channels/{general.Id}");

        Assert.Equal(["MESSAGE_DELETE", "MESSAGE_UPDATE", "CHANNEL_PINS_UPDATE"], dispatches.Select(d => d.Name));
        Assert.Equal(JsonValueKind.Null, dispatches[2].Data.GetProperty("last_pin_timestamp").ValueKind);
        Assert.Equal(VirtualTimeProvider.DefaultNow, stale.RootElement.GetProperty("last_pin_timestamp").GetDateTimeOffset());
        Assert.False(refreshed.RootElement.TryGetProperty("last_pin_timestamp", out _));
    }

    [Fact]
    [Parity("GUILD_CREATE")]
    [Parity("CHANNEL_UPDATE")]
    public async Task ChannelWithoutPin_GuildCreateAndChannelUpdate_OmitLastPinTimestamp()
    {
        // UR-142 (observed 2026-12-27): a channel never pinned has no key in GUILD_CREATE, and CHANNEL_UPDATE has none without a pin date.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);
        using var rest = discord.CreateRestClient();

        var created = await ReceiveDispatchAsync(connection, "GUILD_CREATE");
        await rest.ModifyGuildChannelAsync(general.Id, options => options.Name = "renamed", cancellationToken: Ct);
        var updated = await ReceiveDispatchAsync(connection, "CHANNEL_UPDATE");

        Assert.False(Assert.Single(created.GetProperty("channels").EnumerateArray()).TryGetProperty("last_pin_timestamp", out _));
        Assert.False(updated.TryGetProperty("last_pin_timestamp", out _));
    }

    private static async Task<List<(string Name, JsonElement Data)>> NextDispatchesAsync(IWebSocketConnection connection, int count)
    {
        var dispatches = new List<(string Name, JsonElement Data)>(count);
        while (dispatches.Count < count)
        {
            using var frame = await GatewayTestSupport.ReceiveAsync(connection, bufferSize: 65536)
                ?? throw new InvalidOperationException("The connection closed before the expected dispatches.");
            var root = frame.RootElement;
            if (
                root.GetProperty("t").ValueKind == JsonValueKind.String
                && root.GetProperty("t").GetString() is { } name and not ("READY" or "GUILD_CREATE")
            )
            {
                dispatches.Add((name, root.GetProperty("d").Clone()));
            }
        }

        return dispatches;
    }
}
