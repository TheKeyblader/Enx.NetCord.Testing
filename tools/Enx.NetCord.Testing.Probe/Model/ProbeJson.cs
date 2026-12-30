using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetCord;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>A date written when the request is built: that instant plus <paramref name="Offset"/>, in ISO 8601 UTC.</summary>
internal sealed record FromNow(TimeSpan Offset)
{
    /// <summary>How a plan shows it: <c>now+27d23h59m</c>.</summary>
    public string Label
    {
        get
        {
            var span = Offset.Duration();
            var sign = Offset < TimeSpan.Zero ? "-" : "+";
            return string.Create(CultureInfo.InvariantCulture, $"now{sign}{(long)span.TotalDays}d{span.Hours}h{span.Minutes}m");
        }
    }
}

/// <summary>A hole for a JSON array a step captured (the positions of roles), written as it is and not as a string.</summary>
internal sealed record CapturedArray(Ref Reference);

/// <summary>
/// A hole for a custom emoji written inside a string of a body: <c>&lt;:name:id&gt;</c>, the ID being a reference. The name is the
/// one of the text, which need not be the one of the emoji.
/// </summary>
internal sealed record EmojiText
{
    /// <summary>Creates the emoji of a text.</summary>
    /// <exception cref="ScenarioException">The name is not one an emoji can have.</exception>
    public EmojiText(Ref emoji, string name)
    {
        if (name.Length is < 2 or > 32 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new ScenarioException($"'{name}' is not the name of an emoji (2 to 32 ASCII letters, digits or underscores).");
        }

        Emoji = emoji;
        Name = name;
    }

    /// <summary>The ID of the emoji.</summary>
    public Ref Emoji { get; }

    /// <summary>The name written in the text.</summary>
    public string Name { get; }
}

/// <summary>
/// A hole for a permission mask, sent as the decimal string Discord takes and shown in hexadecimal by a plan: a mask of fifteen
/// digits or more written in the literal part of a body reads as an ID. The hole is not read by the refusal of literal IDs, so it
/// only takes permissions NetCord knows: a snowflake holds other bits and is refused.
/// </summary>
internal sealed record PermissionMask
{
    private static readonly ulong Known = Enum.GetValues<Permissions>().Aggregate(0UL, (all, permission) => all | (ulong)permission);

    /// <summary>Creates a mask.</summary>
    /// <exception cref="ScenarioException">A bit is no known permission.</exception>
    public PermissionMask(ulong bits)
    {
        if ((bits & ~Known) != 0)
        {
            // The value is not shown: it may be an ID.
            throw new ScenarioException("A permission mask holds a bit NetCord.Permissions does not define (an ID goes through a Ref).");
        }

        Bits = bits;
    }

    /// <summary>The permission bits.</summary>
    public ulong Bits { get; }

    /// <summary>How a plan shows it: <c>0x2000000000000</c>.</summary>
    public string Label => "0x" + Bits.ToString("X", CultureInfo.InvariantCulture);
}

/// <summary>
/// A JSON body: literal JSON and <see cref="Ref"/> holes, each rendered as a quoted JSON string, the way Discord
/// serializes a snowflake (<see cref="CapturedArray"/> apart). There is no overload for <see cref="SecretRef"/>: a token in a
/// body does not compile.
/// </summary>
[InterpolatedStringHandler]
internal sealed class ProbeJson
{
    private readonly List<(string? Text, Ref? Reference, bool Mention, TimeSpan? FromNow, bool Array)> _parts = new();

    // The permission masks, by the index of the part each one fills.
    private readonly Dictionary<int, PermissionMask> _masks = new();

    // The names of the custom emojis, by the index of the part that holds their ID.
    private readonly Dictionary<int, string> _emojis = new();

    /// <summary>Creates the handler (called by the compiler).</summary>
    public ProbeJson(int literalLength, int formattedCount) { }

    /// <summary>Appends literal JSON (called by the compiler).</summary>
    public void AppendLiteral(string value) => _parts.Add((value, null, false, null, false));

    /// <summary>Appends a reference, rendered as a quoted string (called by the compiler).</summary>
    public void AppendFormatted(Ref value) => _parts.Add((null, value, false, null, false));

    /// <summary>Appends a date relative to the instant of the request, rendered as a quoted string (called by the compiler).</summary>
    public void AppendFormatted(FromNow value) => _parts.Add((null, null, false, value.Offset, false));

    /// <summary>Appends a captured JSON array, rendered as it is; a plan shows its label (called by the compiler).</summary>
    public void AppendFormatted(CapturedArray value) => _parts.Add((null, value.Reference, false, null, true));

    /// <summary>
    /// Appends the mention of an account, rendered as <c>&lt;@id&gt;</c> inside the string the literal part opened (called by the
    /// compiler).
    /// </summary>
    public void AppendFormatted(UserMention value) => _parts.Add((null, value.Account, true, null, false));

    /// <summary>
    /// Appends a custom emoji, rendered as <c>&lt;:name:id&gt;</c> inside the string the literal part opened (called by the
    /// compiler).
    /// </summary>
    public void AppendFormatted(EmojiText value)
    {
        _emojis.Add(_parts.Count, value.Name);
        _parts.Add((null, value.Emoji, false, null, false));
    }

    /// <summary>Appends a permission mask, rendered as a quoted decimal string (called by the compiler).</summary>
    public void AppendFormatted(PermissionMask value)
    {
        _masks.Add(_parts.Count, value);
        _parts.Add((null, null, false, null, false));
    }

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

    /// <summary>
    /// Renders the body, giving each reference the text <paramref name="resolve"/> returns and each relative date the text
    /// <paramref name="date"/> returns (without it, the offset is shown: a plan has no instant). With <paramref name="plan"/>, a
    /// permission mask is shown in hexadecimal.
    /// </summary>
    public string Render(Func<Ref, string> resolve, Func<TimeSpan, string>? date = null, bool plan = false)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < _parts.Count; index++)
        {
            var (text, reference, mention, fromNow, array) = _parts[index];
            if (_masks.TryGetValue(index, out var mask))
            {
                builder.Append(JsonSerializer.Serialize(plan ? mask.Label : mask.Bits.ToString(CultureInfo.InvariantCulture)));
            }
            else if (fromNow is { } offset)
            {
                builder.Append(JsonSerializer.Serialize(date is null ? new FromNow(offset).Label : date(offset)));
            }
            else if (reference is null)
            {
                builder.Append(text);
            }
            else if (mention)
            {
                // No quotes of its own: the mention sits in a string. The value is still escaped as string content.
                var value = JsonEncodedText.Encode(resolve(reference), JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
                builder.Append("<@").Append(value).Append('>');
            }
            else if (_emojis.TryGetValue(index, out var name))
            {
                var value = JsonEncodedText.Encode(resolve(reference), JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
                builder.Append("<:").Append(name).Append(':').Append(value).Append('>');
            }
            else
            {
                var value = resolve(reference);
                builder.Append(array && value.StartsWith('[') ? value : JsonSerializer.Serialize(value));
            }
        }

        return builder.ToString();
    }

    /// <summary>The body for the plan: references shown by their label.</summary>
    public string RenderForPlan() => Render(reference => reference.Label, plan: true);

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
        @"<(@[!&]?|#|a?:\w+:)(?<id>\d{15,})>",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant
    );
}
