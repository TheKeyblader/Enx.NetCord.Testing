using System.Globalization;
using System.Text.Json;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>Helpers for the dispatch tests of M3-03: a raw session to read the exact <c>d</c> the fake writes.</summary>
internal static class DispatchTestSupport
{
    /// <summary>
    /// Opens a raw connection and identifies with the intents; READY (and the initial GUILD_CREATE) stay in the queue, skipped by
    /// <see cref="ReceiveDispatchAsync"/>. A test that reads a raw connection does not call <c>FlushAsync</c>: unread frames keep the Gateway busy.
    /// </summary>
    /// <param name="discord">The fake.</param>
    /// <param name="intents">The intents of IDENTIFY.</param>
    /// <returns>The identified connection.</returns>
    public static async Task<IWebSocketConnection> IdentifyRawAsync(FakeDiscord discord, GatewayIntents intents)
    {
        var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord, intents);
        return connection;
    }

    /// <summary>Reads frames until a dispatch of the event, and returns its <c>d</c> (detached).</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="eventName">The event name.</param>
    /// <returns>The <c>d</c>.</returns>
    public static async Task<JsonElement> ReceiveDispatchAsync(IWebSocketConnection connection, string eventName)
    {
        while (await GatewayTestSupport.ReceiveAsync(connection, bufferSize: 65536) is { } frame)
        {
            using (frame)
            {
                if (
                    frame.RootElement.GetProperty("t").ValueKind == JsonValueKind.String
                    && frame.RootElement.GetProperty("t").GetString() == eventName
                )
                {
                    return frame.RootElement.GetProperty("d").Clone();
                }
            }
        }

        throw new InvalidOperationException($"The connection closed before a {eventName} dispatch.");
    }

    /// <summary>Writes a snowflake as the fake does.</summary>
    /// <param name="id">The snowflake.</param>
    /// <returns>The string.</returns>
    public static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Gets the property names of an object.</summary>
    /// <param name="element">The object.</param>
    /// <returns>The names, in order.</returns>
    public static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name)];
}
