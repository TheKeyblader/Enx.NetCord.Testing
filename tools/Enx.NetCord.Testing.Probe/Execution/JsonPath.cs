using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>
/// Reads a value by a simple dotted path (<c>errors.name._errors[0].code</c>, or <c>[0].id</c> for a body that is an array); no
/// JSONPath library.
/// </summary>
internal static partial class JsonPath
{
    /// <summary>
    /// Reads <paramref name="path"/> in <paramref name="root"/>. <c>$</c> (or an empty path) is the root. Returns
    /// <see langword="false"/> when a step of the path does not exist; <paramref name="value"/> is then <see langword="null"/>.
    /// A JSON <c>null</c> found at the path returns <see langword="true"/> with a <see langword="null"/> value.
    /// </summary>
    public static bool TryGet(JsonNode? root, string path, out JsonNode? value)
    {
        value = root;
        if (path is "" or "$")
        {
            return root is not null;
        }

        var current = root;
        var first = true;
        foreach (var token in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Segment().Match(token);
            if (!match.Success)
            {
                value = null;
                return false;
            }

            var name = match.Groups["name"].Value;
            if (name.Length == 0)
            {
                // A leading index (`[0].id`) reads into a root that is an array, as the list routes answer.
                if (!first)
                {
                    value = null;
                    return false;
                }
            }
            else if (current is not JsonObject obj || !obj.TryGetPropertyValue(name, out current))
            {
                value = null;
                return false;
            }

            first = false;

            foreach (Capture index in match.Groups["index"].Captures)
            {
                if (
                    current is not JsonArray array
                    || !int.TryParse(index.Value, out var position)
                    || position < 0
                    || position >= array.Count
                )
                {
                    value = null;
                    return false;
                }

                current = array[position];
            }
        }

        value = current;
        return true;
    }

    [GeneratedRegex(@"^(?<name>[^\[\]]*)(\[(?<index>\d+)\])*$")]
    private static partial Regex Segment();
}
