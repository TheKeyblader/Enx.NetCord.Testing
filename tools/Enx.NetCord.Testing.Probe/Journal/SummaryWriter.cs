using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>
/// Produces the Markdown summary from a JSONL journal (ADR 0015 section 5). Known IDs are replaced by their alias
/// (<c>$G1</c>, <c>{channel}</c>) and any other long number by <c>&lt;id&gt;</c>, and a user object (an account's profile) by its
/// alias alone (<see cref="UserScrubber"/>), so the summary can be pasted in a conversation.
/// Offline: the <c>report</c> command regenerates it from the file alone.
/// </summary>
internal static partial class SummaryWriter
{
    /// <summary>Builds the summary of a journal given as its lines.</summary>
    public static string Build(IEnumerable<string> lines)
    {
        var entries = Parse(lines);

        // Aliases first, from the entries as written; then the accounts' personal data is removed from a copy of each entry
        // (the JSONL file keeps the objects of the accounts of the run). The summary is made to be pasted in a conversation.
        var aliases = Aliases(entries);
        var scrubber = new UserScrubber(aliases);
        entries = [.. entries.Select(e => scrubber.Scrub(MaskObservation(e.DeepClone().AsObject())) as JsonObject ?? new JsonObject())];

        // The accounts the configuration does not name keep their {user#n} wherever their ID appears in plain text.
        foreach (var (id, alias) in scrubber.Anonymous)
        {
            aliases[id] = alias;
        }

        var text = Compose(entries);
        return Alias(text, aliases);
    }

    /// <summary>The entries of a journal; a damaged line is skipped, the journal is still readable.</summary>
    public static List<JsonObject> Parse(IEnumerable<string> lines)
    {
        var entries = new List<JsonObject>();
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            try
            {
                if (JsonNode.Parse(line) is JsonObject obj)
                {
                    entries.Add(obj);
                }
            }
            catch (JsonException)
            {
                // Skipped.
            }
        }

        return entries;
    }

    /// <summary>An observation carries its path beside a bare value, which the text scrubbing cannot connect: done here.</summary>
    private static JsonObject MaskObservation(JsonObject entry)
    {
        if (Kind(entry) == "observation" && Str(entry, "path") is { } path && UserScrubber.ProfileMask(path, entry["value"]) is { } mask)
        {
            entry["value"] = mask;
        }

        return entry;
    }

    private static string Compose(List<JsonObject> entries)
    {
        var start = entries.FirstOrDefault(e => Kind(e) == "run.start");
        var end = entries.LastOrDefault(e => Kind(e) == "run.end");
        var builder = new StringBuilder();
        var scenario = Str(start, "scenario") ?? "(unknown scenario)";
        builder.AppendLine($"# {scenario} — {Str(start, "title")}");
        builder.AppendLine();
        builder.AppendLine($"- **Date**: {Str(start, "at") ?? "?"}");
        builder.AppendLine($"- **Tool**: {Str(start, "tool_version") ?? "?"}");
        builder.AppendLine($"- **plan_hash**: {Str(start, "plan_hash") ?? "?"}");
        builder.AppendLine($"- **Costs accepted**: {Str(start, "costs") ?? "?"}");
        builder.AppendLine($"- **Steps run**: {string.Join(" ", Array(start, "steps"))}");
        foreach (var replace in Array(start, "replaces"))
        {
            builder.AppendLine($"- **Substitution**: {replace}");
        }

        foreach (var deviation in Array(start, "deviations"))
        {
            builder.AppendLine($"- **Deviation**: {deviation}");
        }

        builder.AppendLine(
            $"- **Outcome**: {Str(end, "outcome") ?? "no run.end (the run was cut)"}{(Str(end, "reason") is { } reason ? " — " + reason : string.Empty)}"
        );
        builder.AppendLine();

        AppendUndos(builder, entries);
        AppendTable(builder, entries);
        AppendGaps(builder, entries);
        AppendObservations(builder, entries);
        AppendThirdParties(builder, entries);
        AppendUnreadable(builder, entries);
        AppendCleanup(builder, entries, end);
        return builder.ToString();
    }

    // Above the results: the summary of a run that stopped early is read for this first.
    private static void AppendUndos(StringBuilder builder, List<JsonObject> entries)
    {
        var undos = UndoList.Read(entries);
        if (undos.Count == 0)
        {
            return;
        }

        builder.AppendLine($"## {UndoList.Title}");
        builder.AppendLine();
        builder.AppendLine("Asked or prepared for this run, and not confirmed undone.");
        builder.AppendLine();
        foreach (var undo in undos)
        {
            builder.AppendLine(undo.First ? $"- [ ] **FIRST: {undo.Gesture}**" : $"- [ ] {undo.Gesture}");
        }

        builder.AppendLine();
    }

    private static void AppendTable(StringBuilder builder, List<JsonObject> entries)
    {
        builder.AppendLine("## Steps");
        builder.AppendLine();
        builder.AppendLine("| Step | Title | Expected | Observed | Verdict |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var begin in entries.Where(e => Kind(e) == "step.start"))
        {
            var step = Str(begin, "step") ?? "?";
            var expectations = entries.Where(e => Kind(e) == "expectation" && Str(e, "step") == step).ToList();
            var finish = entries.FirstOrDefault(e => Kind(e) == "step.end" && Str(e, "step") == step);
            if (expectations.Count == 0)
            {
                builder.AppendLine(
                    $"| {step} | {Cell(Str(begin, "title"))} | — | {Cell(Str(finish, "reason"))} | {Str(finish, "verdict") ?? "interrupted"} |"
                );
                continue;
            }

            foreach (var expectation in expectations)
            {
                var observed = Str(expectation, "observed_text") ?? Str(expectation, "reason") ?? "—";
                var verdict = Str(expectation, "verdict") ?? "?";
                if (Str(expectation, "alternative") is { } alternative)
                {
                    verdict += $" (alternative \"{alternative}\")";
                }

                builder.AppendLine(
                    $"| {step} | {Cell(Str(begin, "title"))} | {Cell(Str(expectation, "expected_text"))} | {Cell(observed)} | {verdict} |"
                );
            }
        }

        builder.AppendLine();
    }

    private static void AppendGaps(StringBuilder builder, List<JsonObject> entries)
    {
        var gaps = entries.Where(e => Kind(e) == "expectation" && Str(e, "verdict") is "mismatch" or "inconclusive").ToList();
        if (gaps.Count == 0)
        {
            return;
        }

        builder.AppendLine("## Differences and inconclusive steps");
        builder.AppendLine();
        foreach (var gap in gaps)
        {
            var evidence =
                gap["evidence"] is JsonArray array && array.Count > 0
                    ? $" (evidence: seq {string.Join(", ", array.Select(n => n?.ToString()))})"
                    : string.Empty;
            builder.AppendLine($"- **{Str(gap, "step")}** — {Str(gap, "verdict")}: {Str(gap, "reason") ?? "no reason recorded"}{evidence}");
            builder.AppendLine($"  - expected: {Str(gap, "expected_text") ?? "—"}");
            builder.AppendLine($"  - observed: {Str(gap, "observed_text") ?? "—"}");
        }

        foreach (
            var step in entries.Where(e =>
                Kind(e) == "step.end" && Str(e, "verdict") == "inconclusive" && !gaps.Any(g => Str(g, "step") == Str(e, "step"))
            )
        )
        {
            builder.AppendLine($"- **{Str(step, "step")}** — inconclusive: {Str(step, "reason") ?? "no reason recorded"}");
        }

        builder.AppendLine();
    }

    private static void AppendObservations(StringBuilder builder, List<JsonObject> entries)
    {
        var observations = entries.Where(e => Kind(e) == "observation").ToList();
        if (observations.Count == 0)
        {
            return;
        }

        builder.AppendLine("## Observations");
        builder.AppendLine();
        foreach (var observation in observations)
        {
            builder.AppendLine(
                $"- **{Str(observation, "step")}** {Str(observation, "name")}: `{observation["value"]?.ToJsonString() ?? "null"}`"
            );
        }

        builder.AppendLine();
    }

    // What the screening of the frames left out, as counts per step and event: "absent" and "left out" must not be confused.
    private static void AppendThirdParties(StringBuilder builder, List<JsonObject> entries)
    {
        var counts = new List<(string Step, string What, int Count)>();
        foreach (var entry in entries.Where(e => Kind(e) == "gateway.frame"))
        {
            var step = Str(entry, "step") ?? "?";
            var type = Str(entry, "t") ?? "?";
            if (Str(entry, "dropped") == "third-party")
            {
                counts.Add((step, type, 1));
            }

            if (entry["filtered"] is JsonObject filtered)
            {
                foreach (var (list, count) in filtered)
                {
                    counts.Add((step, $"{type}.{list}", int.TryParse(count?.ToString(), out var number) ? number : 0));
                }
            }
        }

        // And what the journal itself replaced in an entry: objects and references of accounts the configuration does not name.
        foreach (var entry in entries)
        {
            if (int.TryParse(Str(entry, "third_party"), out var number))
            {
                counts.Add((Str(entry, "step") ?? "?", $"{Str(entry, "t") ?? Str(entry, "route") ?? Kind(entry)} objects", number));
            }
        }

        if (counts.Count == 0)
        {
            return;
        }

        builder.AppendLine("## Left out (third parties)");
        builder.AppendLine();
        foreach (var step in counts.GroupBy(c => c.Step))
        {
            var parts = step.GroupBy(c => c.What).Select(what => $"{what.Key} ×{what.Sum(c => c.Count)}");
            builder.AppendLine($"- **{step.Key}**: {string.Join(", ", parts)}");
        }

        builder.AppendLine();
    }

    // A frame that cannot be read says neither what it is nor whom it names: an absence in its step proves nothing.
    private static void AppendUnreadable(StringBuilder builder, List<JsonObject> entries)
    {
        var steps = entries
            .Where(e => Kind(e) == "gateway.frame" && Str(e, "dropped") == "unreadable")
            .GroupBy(e => Str(e, "step") ?? "?")
            .ToList();
        if (steps.Count == 0)
        {
            return;
        }

        builder.AppendLine("## Unreadable frames");
        builder.AppendLine();
        foreach (var step in steps)
        {
            builder.AppendLine($"- **{step.Key}**: ×{step.Count()}");
        }

        builder.AppendLine();
    }

    private static void AppendCleanup(StringBuilder builder, List<JsonObject> entries, JsonObject? end)
    {
        builder.AppendLine("## Cleanup and quotas");
        builder.AppendLine();
        foreach (var cleanup in entries.Where(e => Kind(e) == "cleanup"))
        {
            builder.AppendLine(
                $"- {Str(cleanup, "resource")}: {Str(cleanup, "outcome")}{(Str(cleanup, "manual") is { } manual ? " — to do by hand: " + manual : string.Empty)}"
            );
        }

        foreach (var setup in entries.Where(e => Kind(e) == "setup" && Str(e, "outcome") == "failed"))
        {
            builder.AppendLine($"- setup of {Str(setup, "resource")} failed: {Str(setup, "reason")}");
        }

        builder.AppendLine($"- invalid responses (401/403/429): {end?["invalid_responses"]?.ToString() ?? "?"}");
        builder.AppendLine($"- IDENTIFY consumed: {end?["identify"]?.ToString() ?? "?"}");
        foreach (var quota in Array(end, "quotas"))
        {
            builder.AppendLine($"- quota: {quota}");
        }

        foreach (var leftover in Array(end, "leftovers"))
        {
            builder.AppendLine($"- NOT cleaned: {leftover}");
        }
    }

    private static Dictionary<string, string> Aliases(List<JsonObject> entries)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var resource in entries.Where(e => Kind(e) == "resource"))
        {
            if (Str(resource, "id") is { } id && Str(resource, "alias") is { } alias)
            {
                map[id] = alias;
            }
        }

        // Read after the resources: a capture of a configured ID (a guild taken from a dispatch) keeps the configured alias.
        if (entries.FirstOrDefault(e => Kind(e) == "run.start")?["aliases"] is JsonObject configured)
        {
            foreach (var (alias, id) in configured)
            {
                if (id?.ToString() is { Length: > 0 } value)
                {
                    map[value] = alias;
                }
            }
        }

        if (entries.FirstOrDefault(e => Kind(e) == "run.start")?["bot"] is JsonObject bot && Str(bot, "id") is { } botId)
        {
            map[botId] = "$BOT";
        }

        return map;
    }

    private static string Alias(string text, Dictionary<string, string> aliases)
    {
        foreach (var (id, alias) in aliases.OrderByDescending(p => p.Key.Length))
        {
            text = text.Replace(id, alias, StringComparison.Ordinal);
        }

        return LongNumber().Replace(text, "<id>");
    }

    private static string Kind(JsonObject entry) => Str(entry, "kind") ?? string.Empty;

    private static string? Str(JsonObject? entry, string name)
    {
        if (entry?[name] is not JsonValue value)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToString(),
            _ => null,
        };
    }

    private static IEnumerable<string> Array(JsonObject? entry, string name) =>
        entry?[name] is JsonArray array ? array.Select(n => n?.ToString() ?? string.Empty) : [];

    private static string Cell(string? text) =>
        (text ?? "—").Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    [GeneratedRegex(@"(?<![\d.])\d{17,20}(?![\d.])")]
    private static partial Regex LongNumber();
}
