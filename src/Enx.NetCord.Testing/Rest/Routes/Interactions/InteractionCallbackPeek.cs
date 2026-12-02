using System.Text.Json;

namespace Enx.NetCord.Testing.Rest.Routes.Interactions;

/// <summary>
/// Reads, with indulgence, the JSON of an initial response body as it was sent, to name the type of an attempt that was refused
/// (ADR 0007, amendment 07B, § 5): nothing is validated, and a body that cannot be read is not an error but a missing type.
/// </summary>
/// <remarks>
/// Shared by the REST pipeline's refusal note and, from M2-17, by the inline entry.
/// </remarks>
internal static class InteractionCallbackPeek
{
    /// <summary>Reads the JSON of a body: the body itself, or the <c>payload_json</c> part of a multipart one, whose other parts may be malformed.</summary>
    /// <param name="body">The body bytes.</param>
    /// <param name="mediaType">The media type of the body (<c>multipart/form-data</c> selects the multipart reading), or <see langword="null"/>.</param>
    /// <returns>A detached copy of the root element, or <see langword="null"/> when nothing readable was found.</returns>
    public static JsonElement? ReadJson(ReadOnlyMemory<byte> body, string? mediaType)
    {
        var json = body;
        if (string.Equals(mediaType, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            json = default;
            if (RestMultipart.TryParse(body, lenient: true, out var parts))
            {
                json = parts.FirstOrDefault(part => part.Name == RestMultipart.PayloadJsonName)?.Content ?? default;
            }
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads the attempted callback type of a request body with indulgence.</summary>
    /// <param name="body">The body as sent, or <see langword="null"/> when there is none.</param>
    /// <returns>The type, or <see langword="null"/> when the body cannot be read or has no integer <c>type</c>.</returns>
    public static int? PeekType(RestRequestBody? body)
        => body is null ? null : InteractionCallbackValidators.PeekType(ReadJson(body.Content, body.ContentType));
}
