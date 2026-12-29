using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>The verdict on one Gateway expectation, with what was expected and observed in data and in words.</summary>
/// <param name="Verdict">The verdict.</param>
/// <param name="Alternative">The label of the anticipated alternative that was observed, if any.</param>
/// <param name="Reason">Why it is a mismatch.</param>
/// <param name="Expected">The expectation as data.</param>
/// <param name="Observed">The observation as data.</param>
/// <param name="ExpectedText">The expectation in one line.</param>
/// <param name="ObservedText">The observation in one line.</param>
/// <param name="Evidence">The <c>seq</c> of the journal entries that prove it.</param>
/// <param name="Observations">Values to record (<c>name</c>, <c>value</c>) for the dispatches that were matched.</param>
internal sealed record GatewayEvaluation(
    Verdict Verdict,
    string? Alternative,
    string? Reason,
    JsonObject Expected,
    JsonObject Observed,
    string ExpectedText,
    string ObservedText,
    IReadOnlyList<long> Evidence,
    IReadOnlyList<(string Name, JsonNode? Value)> Observations
);

/// <summary>Compares the dispatches of a window with the expectation of a step.</summary>
internal static class DispatchEvaluator
{
    /// <summary>The ids that scope a window, resolved from the references the plan declares.</summary>
    public static HashSet<string> ScopeIds(DispatchExpectation expectation, Func<Ref, string> resolve) =>
        [.. expectation.Scope.Select(resolve)];

    /// <summary>Evaluates the main expectation, then each named alternative, on the frames of the window.</summary>
    /// <param name="expectation">What the window must hold.</param>
    /// <param name="frames">The frames received since the step began, in order.</param>
    /// <param name="scope">The ids of the scope (empty: no scope).</param>
    /// <param name="resolve">Gives the ID of a reference, or <see langword="null"/>.</param>
    /// <param name="show">What may be written of a payload: the values observed are read from what it returns.</param>
    public static GatewayEvaluation Evaluate(
        DispatchExpectation expectation,
        IReadOnlyList<CapturedFrame> frames,
        HashSet<string> scope,
        Func<Ref, string?> resolve,
        Func<JsonNode?, JsonNode?>? show = null
    )
    {
        var scoped = frames.Where(f => InScope(f, scope)).ToList();
        var names = scoped.Select(f => f.Frame.Type ?? "?").ToList();
        var observedText = names.Count == 0 ? "no dispatch" : string.Join(", ", names);
        var expected = Describe(expectation);
        var expectedText = Text(expectation);
        var observed = new JsonObject { ["dispatches"] = new JsonArray([.. names.Select(n => (JsonNode?)JsonValue.Create(n))]) };

        var (failures, evidence, observations) = Check(expectation, scoped, resolve, show);
        if (failures.Count == 0)
        {
            return new GatewayEvaluation(Verdict.Match, null, null, expected, observed, expectedText, observedText, evidence, observations);
        }

        foreach (var alternative in expectation.Alternatives)
        {
            var (alternativeFailures, alternativeEvidence, alternativeObservations) = Check(alternative.Expectation, scoped, resolve, show);
            if (alternativeFailures.Count == 0)
            {
                return new GatewayEvaluation(
                    Verdict.Mismatch,
                    alternative.Label,
                    $"observed the anticipated alternative \"{alternative.Label}\" instead of the expected result ({string.Join("; ", failures)})",
                    expected,
                    observed,
                    expectedText,
                    observedText,
                    alternativeEvidence,
                    alternativeObservations
                );
            }
        }

        return new GatewayEvaluation(
            Verdict.Mismatch,
            null,
            string.Join("; ", failures),
            expected,
            observed,
            expectedText,
            observedText,
            evidence,
            observations
        );
    }

    /// <summary>True when the frame is a dispatch of the scope the journal carries (a frame of a third party is never in scope).</summary>
    internal static bool InScope(CapturedFrame captured, HashSet<string> scope)
    {
        if (captured.Dropped || captured.Frame.Op != 0)
        {
            return false;
        }

        if (scope.Count == 0)
        {
            return true;
        }

        var frame = captured.Frame;
        if (frame.GuildId is { } guild && scope.Contains(guild))
        {
            return true;
        }

        if (frame.Data is not JsonObject data)
        {
            return false;
        }

        if (data["channel_id"]?.ToString() is { } channel && scope.Contains(channel))
        {
            return true;
        }

        var ownId =
            frame.Type is not null
            && (frame.Type.StartsWith("CHANNEL_", StringComparison.Ordinal) || frame.Type.StartsWith("GUILD_", StringComparison.Ordinal));
        return ownId && data["id"]?.ToString() is { } id && scope.Contains(id);
    }

    private static (List<string> Failures, List<long> Evidence, List<(string, JsonNode?)> Observations) Check(
        DispatchExpectation expectation,
        List<CapturedFrame> scoped,
        Func<Ref, string?> resolve,
        Func<JsonNode?, JsonNode?>? show
    )
    {
        var failures = new List<string>();
        var evidence = new List<long>();
        var observations = new List<(string, JsonNode?)>();

        // Each dispatch of a group is looked for after the groups before it; the next group starts after the last one found.
        var position = 0;
        foreach (var group in expectation.Groups())
        {
            var next = position;
            foreach (var matcher in group)
            {
                var found = -1;
                for (var i = position; i < scoped.Count; i++)
                {
                    if (Matches(matcher, scoped[i], resolve))
                    {
                        found = i;
                        break;
                    }
                }

                if (found < 0)
                {
                    var anywhere = scoped.FindIndex(f => Matches(matcher, f, resolve));
                    failures.Add(
                        anywhere >= 0 && anywhere < position
                            ? $"{matcher.Describe()} arrived before the dispatch it should follow (seq {scoped[anywhere].JournalSeq})"
                            : $"{matcher.Describe()} was not received{(scoped.Any(f => f.Frame.Type == matcher.Name) ? " with these values" : string.Empty)}"
                    );
                    continue;
                }

                evidence.Add(scoped[found].JournalSeq);
                var data = show is null ? scoped[found].Frame.Data : show(scoped[found].Frame.Data);
                foreach (var path in matcher.ObservedPaths)
                {
                    observations.Add(
                        (
                            $"{matcher.Name}.{path}",
                            JsonPath.TryGet(data, path, out var value) ? value?.DeepClone() : JsonValue.Create("absent")
                        )
                    );
                }

                // A shape is read from the payload itself: it names nobody and holds no value.
                foreach (var path in matcher.ShapePaths)
                {
                    var exists = JsonPath.TryGet(scoped[found].Frame.Data, path, out var held);
                    observations.Add(($"{matcher.Name}.{path}", JsonValue.Create(ContentShape.Word(exists, held))));
                }

                next = Math.Max(next, found + 1);
            }

            position = next;
        }

        foreach (var forbidden in expectation.Forbidden)
        {
            if (scoped.FirstOrDefault(f => Matches(forbidden, f, resolve)) is { } seen)
            {
                failures.Add($"{forbidden.Describe()} was received (seq {seen.JournalSeq}) and must not be");
                evidence.Add(seen.JournalSeq);
            }
        }

        foreach (var single in expectation.Single)
        {
            var seen = scoped.Where(f => Matches(single, f, resolve)).ToList();
            if (seen.Count > 1)
            {
                failures.Add($"{single.Describe()} was received {seen.Count} times, once at the most");
                evidence.AddRange(seen.Skip(1).Select(f => f.JournalSeq));
            }
        }

        return (failures, evidence, observations);
    }

    internal static bool Matches(DispatchMatcher matcher, CapturedFrame captured, Func<Ref, string?> resolve)
    {
        if (captured.Frame.Type != matcher.Name || (matcher.ShardIndex is { } shard && captured.Shard != shard))
        {
            return false;
        }

        return matcher.Conditions.All(condition => ExpectationEvaluator.CheckBody(condition, captured.Frame.Data, resolve) is null);
    }

    private static JsonObject Describe(DispatchExpectation expectation)
    {
        var result = new JsonObject();
        if (expectation.Scope.Count > 0)
        {
            result["scope"] = new JsonArray([.. expectation.Scope.Select(r => (JsonNode?)JsonValue.Create(r.Label))]);
        }

        if (expectation.Ordered.Count > 0)
        {
            result["in_order"] = new JsonArray([.. expectation.GroupTexts().Select(t => (JsonNode?)JsonValue.Create(t))]);
        }

        if (expectation.Forbidden.Count > 0)
        {
            result["never"] = new JsonArray([.. expectation.Forbidden.Select(m => (JsonNode?)JsonValue.Create(m.Describe()))]);
        }

        if (expectation.Single.Count > 0)
        {
            result["at_most_once"] = new JsonArray([.. expectation.Single.Select(m => (JsonNode?)JsonValue.Create(m.Describe()))]);
        }

        if (expectation.Alternatives.Count > 0)
        {
            var alternatives = new JsonObject();
            foreach (var alternative in expectation.Alternatives)
            {
                alternatives[alternative.Label] = Describe(alternative.Expectation);
            }

            result["alternatives"] = alternatives;
        }

        return result;
    }

    /// <summary>One line for the expectation: <c>in order MESSAGE_UPDATE where pinned = true, CHANNEL_PINS_UPDATE; never MESSAGE_DELETE</c>.</summary>
    internal static string Text(DispatchExpectation expectation)
    {
        var parts = new List<string>();
        if (expectation.Ordered.Count > 0)
        {
            parts.Add("in order " + string.Join(", ", expectation.GroupTexts()));
        }

        if (expectation.Forbidden.Count > 0)
        {
            parts.Add("never " + string.Join(", ", expectation.Forbidden.Select(m => m.Describe())));
        }

        if (expectation.Single.Count > 0)
        {
            parts.Add("at most once " + string.Join(", ", expectation.Single.Select(m => m.Describe())));
        }

        var text = string.Join("; ", parts);
        foreach (var alternative in expectation.Alternatives)
        {
            text += $" (or \"{alternative.Label}\": {Text(alternative.Expectation)})";
        }

        return text;
    }

    /// <summary>The window as a duration text for the journal.</summary>
    internal static string Window(TimeSpan elapsed) => elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture);
}

/// <summary>Compares the next event of a raw connection with what an exchange expects.</summary>
internal static class FrameEvaluator
{
    /// <summary>Evaluates the main expectation, then each named alternative, on the event that arrived.</summary>
    public static GatewayEvaluation Evaluate(
        FrameExpectation expectation,
        RawEvent received,
        Func<Ref, string?> resolve,
        Func<JsonNode?, JsonNode?>? show = null
    )
    {
        var observed = Observed(received);
        var observedText = ObservedText(received);
        var expected = new JsonObject { ["expected"] = expectation.Describe() };
        var failures = Check(expectation, received, resolve, show);
        var evidence = new List<long> { received.JournalSeq };
        if (failures.Count == 0)
        {
            return new GatewayEvaluation(Verdict.Match, null, null, expected, observed, Text(expectation), observedText, evidence, []);
        }

        foreach (var alternative in expectation.Alternatives)
        {
            if (Check(alternative.Expectation, received, resolve, show).Count == 0)
            {
                return new GatewayEvaluation(
                    Verdict.Mismatch,
                    alternative.Label,
                    $"observed the anticipated alternative \"{alternative.Label}\" instead of the expected result ({string.Join("; ", failures)})",
                    expected,
                    observed,
                    Text(expectation),
                    observedText,
                    evidence,
                    []
                );
            }
        }

        return new GatewayEvaluation(
            Verdict.Mismatch,
            null,
            string.Join("; ", failures),
            expected,
            observed,
            Text(expectation),
            observedText,
            evidence,
            []
        );
    }

    /// <summary>The expectation in one line, alternatives included.</summary>
    internal static string Text(FrameExpectation expectation)
    {
        var text = expectation.Describe();
        foreach (var alternative in expectation.Alternatives)
        {
            text += $" (or \"{alternative.Label}\": {alternative.Expectation.Describe()})";
        }

        return text;
    }

    private static List<string> Check(
        FrameExpectation expectation,
        RawEvent received,
        Func<Ref, string?> resolve,
        Func<JsonNode?, JsonNode?>? show
    )
    {
        var failures = new List<string>();
        switch (received)
        {
            case RawEvent.Close close:
                if (expectation.Kind != FrameKind.Close)
                {
                    failures.Add($"the connection was closed ({CloseText(close)}) instead of {expectation.Describe()}");
                }
                else if (close.Code != expectation.Code)
                {
                    failures.Add(
                        $"close {close.Code?.ToString(CultureInfo.InvariantCulture) ?? "without a code"} instead of {expectation.Code}"
                    );
                }

                break;
            case RawEvent.Frame frame:
                if (expectation.Kind != FrameKind.Op)
                {
                    failures.Add($"{ObservedText(received)} instead of {expectation.Describe()}");
                    break;
                }

                if (frame.Value.Op != expectation.Code || (expectation.Type is not null && frame.Value.Type != expectation.Type))
                {
                    failures.Add($"{ObservedText(received)} instead of {expectation.Describe()}");
                    break;
                }

                if (frame.Dropped)
                {
                    // The journal does not carry this payload (ADR 0015 section 6): no value of it may reach a reason. An exchange skips such a
                    // frame before it gets here; this is the second guard.
                    failures.Add(
                        $"{ObservedText(received)}: its payload is not compared (a guild outside the whitelist, or data of a third party)"
                    );
                    break;
                }

                var shown = show?.Invoke(frame.Value.Root);
                foreach (var condition in expectation.Conditions)
                {
                    if (ExpectationEvaluator.CheckBody(condition, frame.Value.Root, resolve, shown) is { } failure)
                    {
                        failures.Add(failure);
                    }
                }

                break;
        }

        return failures;
    }

    private static JsonObject Observed(RawEvent received) =>
        received switch
        {
            RawEvent.Close close => new JsonObject { ["close"] = close.Code, ["description"] = close.Description },
            RawEvent.Frame frame => new JsonObject
            {
                ["op"] = frame.Value.Op,
                ["t"] = frame.Value.Type,
                ["s"] = frame.Value.Sequence,
            },
            _ => new JsonObject(),
        };

    private static string ObservedText(RawEvent received) =>
        received switch
        {
            RawEvent.Close close => $"close {close.Code?.ToString(CultureInfo.InvariantCulture) ?? "without a code"}",
            RawEvent.Frame frame => frame.Value.Op is { } op
                ? $"op {op}{(frame.Value.Type is null ? string.Empty : " " + frame.Value.Type)}"
                : "a frame that is not a frame",
            _ => "?",
        };

    private static string CloseText(RawEvent.Close close) => close.Code?.ToString(CultureInfo.InvariantCulture) ?? "without a code";
}
