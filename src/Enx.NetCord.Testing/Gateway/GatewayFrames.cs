using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// Writes the Gateway envelope <c>{"t", "s", "op", "d"}</c> as UTF-8 JSON text (ADR 0009, § 1): <c>s</c> and <c>t</c> are
/// <c>null</c> except for a dispatch (opcode 0).
/// </summary>
internal static class GatewayFrames
{
    /// <summary>Opcode 0, Dispatch.</summary>
    public const int Dispatch = 0;

    /// <summary>Opcode 1, Heartbeat.</summary>
    public const int Heartbeat = 1;

    /// <summary>Opcode 2, Identify.</summary>
    public const int Identify = 2;

    /// <summary>Opcode 3, Presence Update.</summary>
    public const int PresenceUpdate = 3;

    /// <summary>Opcode 4, Voice State Update.</summary>
    public const int VoiceStateUpdate = 4;

    /// <summary>Opcode 6, Resume.</summary>
    public const int Resume = 6;

    /// <summary>Opcode 7, Reconnect.</summary>
    public const int Reconnect = 7;

    /// <summary>Opcode 8, Request Guild Members.</summary>
    public const int RequestGuildMembers = 8;

    /// <summary>Opcode 9, Invalid Session.</summary>
    public const int InvalidSession = 9;

    /// <summary>Opcode 10, Hello.</summary>
    public const int Hello = 10;

    /// <summary>Opcode 11, Heartbeat ACK.</summary>
    public const int HeartbeatAck = 11;

    /// <summary>Opcode 31, Request Soundboard Sounds (absent from NetCord).</summary>
    public const int RequestSoundboardSounds = 31;

    /// <summary>Opcode 43, Request Channel Info (absent from NetCord).</summary>
    public const int RequestChannelInfo = 43;

    private static readonly byte[] JsonNull = "null"u8.ToArray();

    /// <summary>Writes a Hello.</summary>
    /// <param name="heartbeatInterval">The interval, in whole milliseconds.</param>
    /// <returns>The frame.</returns>
    public static GatewayFrame WriteHello(long heartbeatInterval) =>
        Write(
            Hello,
            Serialize(new HelloPayload { HeartbeatInterval = heartbeatInterval }, GatewayJsonContext.Default.HelloPayload),
            null,
            null
        );

    /// <summary>Writes a Heartbeat ACK.</summary>
    /// <returns>The frame.</returns>
    public static GatewayFrame WriteHeartbeatAck() => Write(HeartbeatAck, JsonNull, null, null);

    /// <summary>Writes a Reconnect, whose <c>d</c> is <c>null</c>.</summary>
    /// <returns>The frame.</returns>
    public static GatewayFrame WriteReconnect() => Write(Reconnect, JsonNull, null, null);

    /// <summary>Writes an Invalid Session.</summary>
    /// <param name="resumable">The value of <c>d</c>.</param>
    /// <returns>The frame.</returns>
    public static GatewayFrame WriteInvalidSession(bool resumable) => Write(InvalidSession, resumable ? "true"u8 : "false"u8, null, null);

    /// <summary>Writes a dispatch.</summary>
    /// <param name="eventName">The event name, <c>t</c>.</param>
    /// <param name="sequence">The sequence number, <c>s</c>.</param>
    /// <param name="data">The serialized <c>d</c>.</param>
    /// <returns>The frame.</returns>
    public static GatewayFrame WriteDispatch(string eventName, int sequence, ReadOnlySpan<byte> data) =>
        Write(Dispatch, data, sequence, eventName);

    /// <summary>Serializes a payload with generated metadata.</summary>
    /// <typeparam name="T">The payload type.</typeparam>
    /// <param name="value">The payload.</param>
    /// <param name="typeInfo">Its generated metadata.</param>
    /// <returns>The UTF-8 JSON.</returns>
    public static byte[] Serialize<T>(T value, JsonTypeInfo<T> typeInfo) => JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);

    private static GatewayFrame Write(int opcode, ReadOnlySpan<byte> data, int? sequence, string? eventName)
    {
        var buffer = new ArrayBufferWriter<byte>(data.Length + 64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (eventName is null)
            {
                writer.WriteNull("t");
            }
            else
            {
                writer.WriteString("t", eventName);
            }

            if (sequence is { } s)
            {
                writer.WriteNumber("s", s);
            }
            else
            {
                writer.WriteNull("s");
            }

            writer.WriteNumber("op", opcode);
            writer.WritePropertyName("d");
            writer.WriteRawValue(data, skipInputValidation: true);
            writer.WriteEndObject();
        }

        return new GatewayFrame(buffer.WrittenSpan.ToArray(), opcode, eventName, sequence);
    }
}

/// <summary>A frame of the fake, serialized once, with the envelope fields the session and the journal need without parsing it again.</summary>
/// <param name="Json">The UTF-8 JSON text, shared by the queue, the session and the journal: never written to again.</param>
/// <param name="Opcode">The opcode, <c>op</c>.</param>
/// <param name="EventName">The event name, <c>t</c>; <see langword="null"/> except for a dispatch.</param>
/// <param name="Sequence">The sequence number, <c>s</c>; <see langword="null"/> except for a dispatch.</param>
internal sealed record GatewayFrame(byte[] Json, int Opcode, string? EventName, int? Sequence)
{
    /// <summary>
    /// Gets the interaction the frame delivers, or <see langword="null"/> for any other frame, a <c>discord.Gateway.Dispatch("INTERACTION_CREATE")</c>
    /// included (ADR 0009, amendment 09D). Retained with the frame, so a replay carries it too.
    /// </summary>
    public ulong? InteractionId { get; init; }

    /// <summary>Gets the order of the session an interaction was dispatched to; set exactly when <see cref="InteractionId"/> is.</summary>
    public long? SessionNumber { get; init; }
}
