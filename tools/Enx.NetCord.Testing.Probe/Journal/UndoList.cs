using System.Text.Json;
using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>One thing left for the user to undo.</summary>
/// <param name="Gesture">What to do, in aliases only.</param>
/// <param name="First">Listed before the others.</param>
internal sealed record UndoEntry(string Gesture, bool First);

/// <summary>The list of what is to be undone by hand: its console lines, and its reading back from a journal.</summary>
internal static class UndoList
{
    /// <summary>The kind of the journal entries that record the changes of the list.</summary>
    public const string Kind = "by_hand";

    /// <summary>The title of the list, in the console and in the summary.</summary>
    public const string Title = "TO UNDO BY HAND";

    /// <summary>The lines shown in the console; none when there is nothing to undo.</summary>
    public static IEnumerable<string> Lines(IReadOnlyList<UndoEntry> entries)
    {
        if (entries.Count == 0)
        {
            yield break;
        }

        yield return $"=== {Title} (asked or prepared for this run, and not confirmed undone) ===";
        foreach (var entry in entries)
        {
            yield return entry.First ? $"  !! FIRST: {entry.Gesture}" : $"  - {entry.Gesture}";
        }
    }

    /// <summary>
    /// The list of a journal: the one its <c>run.end</c> carries, else (the process was killed) the changes replayed in order.
    /// </summary>
    public static IReadOnlyList<UndoEntry> Read(IReadOnlyList<JsonObject> entries)
    {
        var end = entries.LastOrDefault(e => Is(e, "run.end"));
        if (end?[Kind] is JsonArray final)
        {
            return [.. final.OfType<JsonObject>().Select(Entry)];
        }

        var listed = new SortedDictionary<int, JsonObject>();
        foreach (var change in entries.Where(e => Is(e, Kind)))
        {
            var item = int.TryParse(change["item"]?.ToString(), out var number) ? number : 0;
            if (change["state"]?.ToString() == "undone")
            {
                listed.Remove(item);
            }
            else
            {
                listed[item] = change;
            }
        }

        return [.. listed.Values.Select(Entry).OrderByDescending(e => e.First)];
    }

    private static bool Is(JsonObject entry, string kind) => entry["kind"]?.ToString() == kind;

    private static UndoEntry Entry(JsonObject entry) =>
        new(entry["gesture"]?.ToString() ?? "?", entry["first"] is JsonValue first && first.GetValueKind() == JsonValueKind.True);
}
