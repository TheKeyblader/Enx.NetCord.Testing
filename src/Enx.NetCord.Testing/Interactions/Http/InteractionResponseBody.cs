using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Enx.NetCord.Testing.Interactions.Http;

/// <summary>
/// Reads the body of the response of an interactions endpoint up to the end of the response the bot gave, which may come long before the end of
/// the stream: <c>TestServer</c> ends the stream with the request, not with <c>Response.CompleteAsync()</c> (its pipe writer ignores the
/// completion), whereas the module goes on after its response. Waiting for the stream would make a followup wait for itself.
/// </summary>
internal static class InteractionResponseBody
{
    private static ReadOnlySpan<byte> WhiteSpace => " \t\r\n"u8;

    /// <summary>Reads the body until it is complete (<see cref="IsComplete"/>), or until its stream ends.</summary>
    /// <param name="stream">The stream of the body; not disposed.</param>
    /// <param name="headers">The headers of the body.</param>
    /// <param name="cancellationToken">Abandons the read.</param>
    /// <returns>The bytes read.</returns>
    internal static async Task<byte[]> ReadAsync(Stream stream, HttpContentHeaders headers, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        while (!IsComplete(headers, body.GetBuffer().AsSpan(0, (int)body.Length)))
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            body.Write(buffer, 0, read);
        }

        return body.ToArray();
    }

    /// <summary>
    /// Whether the bytes are a whole response: as many as <c>Content-Length</c> says; without it, up to the closing delimiter for a multipart
    /// body, one whole JSON value otherwise. Bytes that are neither are never complete: the end of the stream decides.
    /// </summary>
    /// <param name="headers">The headers of the body.</param>
    /// <param name="body">The bytes read so far.</param>
    internal static bool IsComplete(HttpContentHeaders headers, ReadOnlySpan<byte> body)
    {
        if (headers.ContentLength is { } length)
        {
            return body.Length >= length;
        }

        var trimmed = body.TrimEnd(WhiteSpace);
        if (trimmed.IsEmpty)
        {
            return false;
        }

        return
            headers.ContentType is { MediaType: { } mediaType } contentType
            && mediaType.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)
            ? EndsWithClosingDelimiter(contentType, trimmed)
            : IsJsonValue(trimmed);
    }

    private static bool EndsWithClosingDelimiter(MediaTypeHeaderValue contentType, ReadOnlySpan<byte> body)
    {
        var boundary = contentType
            .Parameters.FirstOrDefault(parameter => parameter.Name.Equals("boundary", StringComparison.OrdinalIgnoreCase))
            ?.Value?.Trim('"');
        return !string.IsNullOrEmpty(boundary) && body.EndsWith(Encoding.UTF8.GetBytes($"--{boundary}--"));
    }

    private static bool IsJsonValue(ReadOnlySpan<byte> body)
    {
        // A callback is an object: the cheap check spares a parse for each part of a long one.
        if (body[^1] != (byte)'}')
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(body, isFinalBlock: false, state: default);
            return reader.Read() && reader.TrySkip() && reader.BytesConsumed == body.Length;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
