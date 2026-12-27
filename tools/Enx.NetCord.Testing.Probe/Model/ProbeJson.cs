using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// A JSON body: literal JSON and <see cref="Ref"/> holes, each rendered as a quoted JSON string, the way Discord
/// serializes a snowflake. There is no overload for <see cref="SecretRef"/>: a token in a body does not compile.
/// </summary>
[InterpolatedStringHandler]
internal sealed class ProbeJson
{
    private readonly List<(string? Text, Ref? Reference, bool Mention)> _parts = new();

    /// <summary>Creates the handler (called by the compiler).</summary>
    public ProbeJson(int literalLength, int formattedCount) { }

    /// <summary>Appends literal JSON (called by the compiler).</summary>
    public void AppendLiteral(string value) => _parts.Add((value, null, false));

    /// <summary>Appends a reference, rendered as a quoted string (called by the compiler).</summary>
    public void AppendFormatted(Ref value) => _parts.Add((null, value, false));

    /// <summary>
    /// Appends the mention of an account, rendered as <c>&lt;@id&gt;</c> inside the string the literal part opened (called by the
    /// compiler).
    /// </summary>
    public void AppendFormatted(UserMention value) => _parts.Add((null, value.Account, true));

    /// <summary>The references the body uses, the mentioned accounts included.</summary>
    public IEnumerable<Ref> References => _parts.Where(p => p.Reference is not null).Select(p => p.Reference!);

    /// <summary>The accounts the body mentions.</summary>
    public IEnumerable<Ref> Mentions => _parts.Where(p => p.Mention).Select(p => p.Reference!);

    /// <summary>
    /// Builds a body from literal JSON, without any <see cref="Ref"/>: for the tool's own requests, and for a scenario whose body is
    /// built in code (an oversized embed). A literal ID of 15 digits or more is still refused, by <see cref="ParseForPlan"/>.
    /// </summary>
    internal static ProbeJson FromLiteral(string json)
    {
        var body = new ProbeJson(json.Length, 0);
        body.AppendLiteral(json);
        return body;
    }

    /// <summary>Renders the body, giving each reference the text <paramref name="resolve"/> returns.</summary>
    public string Render(Func<Ref, string> resolve)
    {
        var builder = new StringBuilder();
        foreach (var (text, reference, mention) in _parts)
        {
            if (reference is null)
            {
                builder.Append(text);
            }
            else if (mention)
            {
                // No quotes of its own: the mention sits in a string. The value is still escaped as string content.
                var value = JsonEncodedText.Encode(resolve(reference), JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
                builder.Append("<@").Append(value).Append('>');
            }
            else
            {
                builder.Append(JsonSerializer.Serialize(resolve(reference)));
            }
        }

        return builder.ToString();
    }

    /// <summary>The body for the plan: references shown by their label.</summary>
    public string RenderForPlan() => Render(reference => reference.Label);

    /// <summary>Parses the plan rendering; throws when the body is not valid JSON.</summary>
    internal JsonNode? ParseForPlan()
    {
        var text = RenderForPlan();
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException exception)
        {
            throw new ScenarioException($"The JSON body '{text}' is not valid JSON: {exception.Message}");
        }

        RejectLiteralIds(node, text);
        return node;
    }

    /// <summary>
    /// A hole renders as its label (<c>$Operator</c>, <c>{dm}</c>, <c>1</c>), so a string or a number of 15 digits or more in
    /// the plan rendering is an ID written by hand in the literal part of the body.
    /// </summary>
    private static void RejectLiteralIds(JsonNode? node, string text)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (_, value) in obj)
                {
                    RejectLiteralIds(value, text);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    RejectLiteralIds(item, text);
                }

                break;
            case JsonValue value:
                var raw = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
                if (value.GetValueKind() is JsonValueKind.String && LiteralMention.Match(raw) is { Success: true } literal)
                {
                    throw new ScenarioException(
                        "The JSON body has a literal ID (15 digits or more) in a mention: use the Mention of a Ref. Body: "
                            + text.Replace(literal.Groups["id"].Value, "<id>", StringComparison.Ordinal)
                    );
                }

                if (value.GetValueKind() is JsonValueKind.String or JsonValueKind.Number && LiteralId.IsMatch(raw))
                {
                    throw new ScenarioException(
                        "The JSON body has a literal ID (15 digits or more): use a Ref. Body: "
                            + text.Replace(raw, "<id>", StringComparison.Ordinal)
                    );
                }

                break;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex LiteralId = new(
        @"^\d{15,}$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant
    );

    private static readonly System.Text.RegularExpressions.Regex LiteralMention = new(
        @"<(@[!&]?|#)(?<id>\d{15,})>",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant
    );
}
