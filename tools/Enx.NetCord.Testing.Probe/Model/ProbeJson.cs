using System.Runtime.CompilerServices;
using System.Text;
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
    private readonly List<(string? Text, Ref? Reference)> _parts = new();

    /// <summary>Creates the handler (called by the compiler).</summary>
    public ProbeJson(int literalLength, int formattedCount)
    {
    }

    /// <summary>Appends literal JSON (called by the compiler).</summary>
    public void AppendLiteral(string value) => _parts.Add((value, null));

    /// <summary>Appends a reference, rendered as a quoted string (called by the compiler).</summary>
    public void AppendFormatted(Ref value) => _parts.Add((null, value));

    /// <summary>The references the body uses.</summary>
    public IEnumerable<Ref> References => _parts.Where(p => p.Reference is not null).Select(p => p.Reference!);

    /// <summary>Builds a body from literal JSON, for the tool's own requests.</summary>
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
        foreach (var (text, reference) in _parts)
        {
            if (reference is null)
            {
                builder.Append(text);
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
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException exception)
        {
            throw new ScenarioException($"The JSON body '{text}' is not valid JSON: {exception.Message}");
        }
    }
}
