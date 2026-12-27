using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>
/// Says what a value holds without saying the value: <c>absent</c>, <c>null</c>, <c>empty</c> or <c>non-empty</c>, and for an object
/// the names of its fields with the same words. It is what a scenario about the content of messages records, so that no text reaches
/// an expectation, an observation, a summary or the console. It reads the answer itself: a shape names nobody.
/// </summary>
internal static class ContentShape
{
    private const string Absent = "absent";

    /// <summary>The word for one value.</summary>
    public static string Word(bool exists, JsonNode? value) =>
        !exists
            ? Absent
            : value switch
            {
                null => "null",
                JsonArray { Count: 0 } => "empty",
                JsonObject { Count: 0 } => "empty",
                JsonValue text when text.TryGetValue<string>(out var s) && s.Length == 0 => "empty",
                _ => "non-empty",
            };

    /// <summary>The names of the fields of an object, each with its word; the word of the value itself otherwise.</summary>
    public static JsonNode Fields(bool exists, JsonNode? value)
    {
        if (value is not JsonObject { Count: > 0 } fields)
        {
            return JsonValue.Create(Word(exists, value));
        }

        var shape = new JsonObject();
        foreach (var (name, field) in fields)
        {
            shape[name] = Word(true, field);
        }

        return shape;
    }

    /// <summary>
    /// The word for what a shape expectation reads in <paramref name="json"/> at <paramref name="path"/>: the value there, or the one
    /// of the element or entry it looks for.
    /// </summary>
    public static string Read(JsonExpectation expectation, JsonNode? json, string path, Func<Ref, string?> resolve)
    {
        var exists = JsonPath.TryGet(json, path, out var value);
        switch (expectation)
        {
            case JsonExpectation.Item item:
                var element = ExpectationEvaluator.ElementOf(value as JsonArray, resolve(item.Id));
                return element is null ? Absent : Read(item.Value, element, item.Path, resolve);
            case JsonExpectation.Entry entry:
                return value is JsonObject keyed && resolve(entry.Key) is { } key && keyed.TryGetPropertyValue(key, out var held)
                    ? Read(entry.Value, held, entry.Path, resolve)
                    : Absent;
            default:
                return Word(exists, value);
        }
    }
}
