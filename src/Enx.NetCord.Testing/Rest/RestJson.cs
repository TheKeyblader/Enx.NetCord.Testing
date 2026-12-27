using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Unicode;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// The only parser of the JSON that crosses the transport: the routes and the refusal notes read the request bodies through it, the journal
/// the request and the response bodies.
/// </summary>
/// <remarks>
/// <see cref="JsonDocument"/> accepts strings it cannot give back: bytes that are not UTF-8, and an escaped surrogate without its pair. Reading
/// one later (<see cref="JsonElement.GetString"/>, a property lookup, <see cref="JsonElement.GetRawText"/>) throws an
/// <see cref="InvalidOperationException"/>. Such a content is refused here as a whole, like any content that is not JSON (hypothesis, UR-162),
/// so that a document obtained from this class can be read without that exception.
/// </remarks>
internal static class RestJson
{
    /// <summary>Parses a content as one JSON document whose every string is Unicode text.</summary>
    /// <param name="utf8">The bytes as sent.</param>
    /// <param name="document">The document when parsing succeeds; the caller disposes it.</param>
    /// <returns><see langword="false"/> when the content is not such a document.</returns>
    public static bool TryParse(ReadOnlyMemory<byte> utf8, [NotNullWhen(true)] out JsonDocument? document)
    {
        document = null;
        if (!Utf8.IsValid(utf8.Span))
        {
            return false;
        }

        try
        {
            document = JsonDocument.Parse(utf8);
        }
        catch (JsonException)
        {
            return false;
        }

        if (HasUnpairedSurrogateEscape(utf8.Span))
        {
            document.Dispose();
            document = null;
            return false;
        }

        return true;
    }

    // Only for a content that parsed: a backslash is then always the start of a well formed escape inside a string (comments are not allowed).
    // Nothing is decoded nor allocated: only the \uXXXX escapes of the surrogate range matter.
    private static bool HasUnpairedSurrogateEscape(ReadOnlySpan<byte> json)
    {
        int backslash;
        while ((backslash = json.IndexOf((byte)'\\')) >= 0)
        {
            json = json[backslash..];
            if (!TryReadEscapedUnit(json, out var unit))
            {
                json = json[2..]; // a two byte escape, such as \n or \\
                continue;
            }

            json = json[6..];
            if (char.IsHighSurrogate(unit))
            {
                if (!TryReadEscapedUnit(json, out var low) || !char.IsLowSurrogate(low))
                {
                    return true;
                }

                json = json[6..];
            }
            else if (char.IsLowSurrogate(unit))
            {
                return true;
            }
        }

        return false;
    }

    // Reads the UTF-16 code unit of a \uXXXX escape at the start of the span.
    private static bool TryReadEscapedUnit(ReadOnlySpan<byte> json, out char unit)
    {
        unit = default;
        if (json is not [(byte)'\\', (byte)'u', _, _, _, _, ..] || !Utf8Parser.TryParse(json.Slice(2, 4), out ushort value, out _, 'x'))
        {
            return false;
        }

        unit = (char)value;
        return true;
    }
}
