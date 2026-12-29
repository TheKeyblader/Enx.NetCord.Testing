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
        "Content-Type",
        "X-Audit-Log-Reason",
        "X-Discord-Locale",
        "Accept-Language",
    };

    private static readonly HashSet<string> ResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type",
        "Allow",
        "Retry-After",
    };

    /// <summary>Keeps the request headers of the inclusion list. <c>Authorization</c> is never among them.</summary>
    public static JsonObject RequestHeaderObject(IEnumerable<KeyValuePair<string, string>> headers) =>
        HeaderObject(headers, name => RequestHeaders.Contains(name));

    /// <summary>Keeps the response headers of the inclusion list: a few fixed ones and every <c>X-RateLimit-*</c>.</summary>
    public static JsonObject ResponseHeaderObject(IEnumerable<KeyValuePair<string, string>> headers) =>
        HeaderObject(headers, name =>
            ResponseHeaders.Contains(name) || name.StartsWith("X-RateLimit-", StringComparison.OrdinalIgnoreCase)
        );

    // A repeated name would throw far from here, when the object is first read.
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// The body as a journal value: parsed JSON when it is JSON, else the text; images in base64 replaced by their type
    /// and size; a body over 256 KiB truncated. With <paramref name="thirdParties"/>, which every journal of a run has, the
    /// head of a truncated body is cut from the filtered JSON, and what starts like JSON but cannot be read is not written
    /// at all: nothing says whom it names. A body short enough to be kept whole is filtered by the journal.
    /// </summary>
    public static JsonNode? Body(string? text, Redactor? redactor = null, ThirdPartyFilter? thirdParties = null)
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

        // A string that cannot be read would stop the replacement of the images and the filter of the third parties.
        text = LoneSurrogates.Readable(text);

        var truncated = text.Length > MaxBodyBytes;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text, documentOptions: Strict);
        }
        catch (JsonException)
        {
            var looksLikeJson = text.AsSpan().TrimStart(" \t\r\n\uFEFF") is ['{', ..] or ['[', ..];
            return thirdParties is not null && looksLikeJson ? new JsonObject { ["dropped"] = "unreadable", ["length"] = text.Length }
                : truncated ? Truncated(text.Length, Head(text))
                : JsonValue.Create(text);
        }

        // Images first: they are what makes a body long, and a truncated head must not hold the start of one.
        var replaced = Replace(node) | PathMasks.Mask(node);
        if (!truncated)
        {
            return node;
        }

        var written = replaced ? node!.ToJsonString() : text;
        if (written.Length <= MaxBodyBytes)
        {
            return node;
        }

        var filtered = thirdParties is null ? written : thirdParties.Filter(node)?.ToJsonString() ?? "null";
        return Truncated(text.Length, filtered.Length > 1024 ? Head(filtered) : filtered);
    }

    private static JsonObject Truncated(int length, string head) =>
        new()
        {
            ["truncated"] = true,
            ["length"] = length,
            ["head"] = head,
        };

    /// <summary>
    /// The first 1024 characters of a truncated body, cut before the outermost nested object left open: half of a user object
    /// (<c>{"id":"…","username":"op</c>) must not survive as a fragment nothing can scrub.
    /// </summary>
    internal static string Head(string text)
    {
        var head = text[..1024];
        var open = new List<int>();
        var inString = false;
        for (var i = 0; i < head.Length; i++)
        {
            var c = head[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{' or '[':
                    open.Add(i);
                    break;
                case '}' or ']' when open.Count > 0:
                    open.RemoveAt(open.Count - 1);
                    break;
            }
        }

        // The root stays open in any body long enough to be truncated (a root user object is never over 256 KiB); the
        // outermost object opened below it is cut whole, so none of its fields survives as a fragment. An array is kept.
        for (var level = 1; level < open.Count; level++)
        {
            if (head[open[level]] == '{')
            {
                return head[..open[level]];
            }
        }

        return head;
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

    // True when at least one image was replaced.
    private static bool Replace(JsonNode? node)
    {
        var replaced = false;
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && Inline(text) is { } replacement)
                    {
                        obj[key] = replacement;
                        replaced = true;
                    }
                    else
                    {
                        replaced |= Replace(obj[key]);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text) && Inline(text) is { } replacement)
                    {
                        array[i] = replacement;
                        replaced = true;
                    }
                    else
                    {
                        replaced |= Replace(array[i]);
                    }
                }

                break;
        }

        return replaced;
    }

    private static string? Inline(string text)
    {
        var match = DataUri().Match(text);
        return match.Success ? $"<{match.Groups["type"].Value}, {match.Groups["data"].Length} base64 chars>" : null;
    }

    [GeneratedRegex(@"^data:(?<type>[\w/+.-]+);base64,(?<data>.+)$", RegexOptions.Singleline)]
    private static partial Regex DataUri();
}
