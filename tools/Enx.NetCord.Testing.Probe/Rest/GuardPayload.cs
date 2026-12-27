using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>
/// The body of a request as the guards read it (ADR 0015, amendment 15F), the same way for the four of them. It is a
/// <see cref="JsonDocument"/> and never a <c>JsonNode</c>, so that every occurrence of a duplicated key is read; names and strings are
/// decoded before they are compared. A body that cannot be read keeps its raw text, which a guard searches before letting it leave.
/// </summary>
internal sealed partial class GuardPayload
{
    private GuardPayload(JsonElement? root, string raw, bool isAbsent)
    {
        Root = root;
        Raw = raw;
        IsAbsent = isAbsent;
    }

    /// <summary>No body: there is nothing to judge.</summary>
    public static GuardPayload Absent { get; } = new(null, string.Empty, true);

    /// <summary>The document, when the body is JSON whose every name and string can be decoded.</summary>
    public JsonElement? Root { get; }

    /// <summary>The text of the body (of a multipart body, of every part that is not a file).</summary>
    public string Raw { get; }

    /// <summary>True when the request has no body.</summary>
    public bool IsAbsent { get; }

    /// <summary>
    /// Whether an unreadable body must not leave: its raw text holds a <c>\u</c> escape, which could hide anything, or one of the texts
    /// the guard looks for.
    /// </summary>
    public bool MayHide(params ReadOnlySpan<string> searched)
    {
        if (Raw.Contains(@"\u", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var text in searched)
        {
            if (Raw.Contains(text, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads a JSON body.</summary>
    public static GuardPayload Of(string? text)
    {
        if (text is null)
        {
            return Absent;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            Decode(document.RootElement);
            return new(document.RootElement.Clone(), text, false);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            // Not JSON, or a name or a string that cannot be decoded (a lone surrogate).
            return Unreadable(text);
        }
    }

    /// <summary>
    /// Reads what actually leaves. A multipart body is the document of its <c>payload_json</c> part; without that part, or with a form
    /// part that is neither <c>payload_json</c> nor <c>files[n]</c>, it is unreadable.
    /// </summary>
    public static async Task<GuardPayload> ReadAsync(HttpContent? content, CancellationToken cancellationToken)
    {
        if (content is null)
        {
            return Absent;
        }

        if (content is not MultipartContent form)
        {
            var bytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var text = Encoding.UTF8.GetString(bytes);
            var multipart = content.Headers.ContentType?.MediaType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) == true;
            return multipart ? Unreadable(text) : Of(text);
        }

        string? payload = null;
        var others = new StringBuilder();
        foreach (var part in form)
        {
            var name = part.Headers.ContentDisposition?.Name?.Trim('"');
            if (name is not null && FilePart().IsMatch(name))
            {
                continue;
            }

            var text = await part.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (name != "payload_json")
            {
                others.Append(text).Append('\n');
            }
            else if (payload is null)
            {
                payload = text;
            }
            else
            {
                throw new ProbeGuardException("A multipart body with two payload_json parts is never sent.");
            }
        }

        if (others.Length > 0)
        {
            return Unreadable(others.Append(payload).ToString());
        }

        return payload is null ? Unreadable(string.Empty) : Of(payload);
    }

    private static GuardPayload Unreadable(string raw) => new(null, raw, false);

    // Every name and string is decoded once: what cannot be decoded makes the whole body unreadable.
    private static void Decode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    _ = property.Name;
                    Decode(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Decode(item);
                }

                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
        }
    }

    [GeneratedRegex(@"^files\[[0-9]+\]$")]
    private static partial Regex FilePart();
}
