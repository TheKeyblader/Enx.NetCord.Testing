using System.Buffers;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;

namespace Enx.NetCord.Testing.Recording;

/// <summary>
/// Masks the tokens of a Gateway message: in what a client sent, before it reaches the journal; in both directions, when the journal is projected
/// (<see cref="RecordedGatewayFrame"/>), where the token may also be that of an interaction or of a voice server.
/// </summary>
internal static class GatewayFrameRedaction
{
    private static readonly byte[] MaskJson = [.. "\""u8, .. System.Text.Encoding.UTF8.GetBytes(RestRedaction.Mask), .. "\""u8];

    /// <summary>
    /// Replaces the value of every <c>token</c> property, at any depth and whatever its type or the opcode, with the mask of the REST journal: a
    /// malformed IDENTIFY or RESUME must not leak it either. A <c>null</c> token is kept, since it tells why the message was refused. The other
    /// bytes are kept as sent.
    /// </summary>
    /// <param name="json">A valid JSON message, not modified.</param>
    /// <returns>
    /// The masked message, <paramref name="json"/> itself when there is nothing to mask, or <see langword="null"/> when a property name cannot be
    /// read (a lone surrogate, which the JSON parser accepts): the message then cannot be masked reliably.
    /// </returns>
    public static byte[]? MaskTokens(byte[] json)
    {
        try
        {
            return MaskTokensCore(json);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static byte[] MaskTokensCore(byte[] json)
    {
        ArrayBufferWriter<byte>? masked = null;
        var copied = 0;
        var reader = new Utf8JsonReader(json);
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("token"u8))
            {
                continue;
            }

            reader.Read();
            if (reader.TokenType == JsonTokenType.Null)
            {
                continue;
            }

            var start = (int)reader.TokenStartIndex;
            reader.Skip(); // to the end of an object or an array; stays on any other value
            masked ??= new ArrayBufferWriter<byte>(json.Length + MaskJson.Length);
            masked.Write(json.AsSpan(copied, start - copied));
            masked.Write(MaskJson);
            copied = (int)reader.BytesConsumed;
        }

        if (masked is null)
        {
            return json;
        }

        masked.Write(json.AsSpan(copied));
        return masked.WrittenSpan.ToArray();
    }
}
