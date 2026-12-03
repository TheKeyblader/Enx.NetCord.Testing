using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>Prepares headers and bodies for the journal: inclusion lists, truncation, no image bytes.</summary>
internal static partial class BodySanitizer
{
    /// <summary>A body longer than this is truncated and marked.</summary>
    public const int MaxBodyBytes = 256 * 1024;

    private static readonly HashSet<string> RequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "X-Audit-Log-Reason", "X-Discord-Locale", "Accept-Language",
    };

    private static readonly HashSet<string> ResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Allow", "Retry-After",
    };

    /// <summary>Keeps the request headers of the inclusion list. <c>Authorization</c> is never among them.</summary>
    public static JsonObject RequestHeaderObject(IEnumerable<KeyValuePair<string, string>> headers) =>
        HeaderObject(headers, name => RequestHeaders.Contains(name));

    /// <summary>Keeps the response headers of the inclusion list: a few fixed ones and every <c>X-RateLimit-*</c>.</summary>
    public static JsonObject ResponseHeaderObject(IEnumerable<KeyValuePair<string, string>> headers) =>
        HeaderObject(headers, name => ResponseHeaders.Contains(name) || name.StartsWith("X-RateLimit-", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The body as a journal value: parsed JSON when it is JSON, else the text; images in base64 replaced by their type
    /// and size; a body over 256 KiB truncated.
    /// </summary>
    public static JsonNode? Body(string? text, Redactor? redactor = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // Sweep before truncating: a registered secret cut in half by the truncation would no longer match the registry.
        if (redactor is not null)
        {
            text = redactor.Sweep(text);
        }

        if (text.Length > MaxBodyBytes)
        {
            return new JsonObject { ["truncated"] = true, ["length"] = text.Length, ["head"] = text[..1024] };
        }

        try
        {
            var node = JsonNode.Parse(text);
            Replace(node);
            return node;
        }
        catch (JsonException)
        {
            return JsonValue.Create(text);
        }
    }

    private static JsonObject HeaderObject(IEnumerable<KeyValuePair<string, string>> headers, Func<string, bool> included)
    {
        var result = new JsonObject();
        foreach (var (name, value) in headers)
        {
            if (included(name))
            {
                result[name.ToLowerInvariant()] = value;
            }
        }

        return result;
    }

    private static void Replace(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && Inline(text) is { } replacement)
                    {
                        obj[key] = replacement;
                    }
                    else
                    {
                        Replace(obj[key]);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text) && Inline(text) is { } replacement)
                    {
                        array[i] = replacement;
                    }
                    else
                    {
                        Replace(array[i]);
                    }
                }

                break;
        }
    }

    private static string? Inline(string text)
    {
        var match = DataUri().Match(text);
        return match.Success ? $"<{match.Groups["type"].Value}, {match.Groups["data"].Length} base64 chars>" : null;
    }

    [GeneratedRegex(@"^data:(?<type>[\w/+.-]+);base64,(?<data>.+)$", RegexOptions.Singleline)]
    private static partial Regex DataUri();
}
