using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Plan;

/// <summary>Renders a plan as text, and computes its hash. Offline: no configuration, no token.</summary>
internal static partial class PlanRenderer
{
    private const string Indent = "     ";

    /// <summary>The first 8 hex digits of the SHA-256 of the full rendered plan (not just the selected steps).</summary>
    public static string Hash(ProbePlan plan)
    {
        var body = string.Join('\n', RenderBody(plan, null));
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{plan.Id}\n{plan.Title}\n{body}"));
        return Convert.ToHexStringLower(bytes)[..8];
    }

    /// <summary>The text printed by <c>plan</c>.</summary>
    public static string Render(ProbePlan plan, IReadOnlyList<string>? selection = null)
    {
        var lines = new List<string> { $"{plan.Id}  {plan.Title}    plan {Hash(plan)}" };
        lines.AddRange(RenderBody(plan, selection));
        return string.Join('\n', lines) + "\n";
    }

    private static List<string> RenderBody(ProbePlan plan, IReadOnlyList<string>? selection)
    {
        var lines = new List<string>();
        lines.Add("requires  " + (plan.Requires.Count == 0 ? "nothing" : string.Join("  ", plan.Requires)));
        if (plan.GuildsWithoutBot.Count > 0)
        {
            var guilds = string.Join(", ", plan.GuildsWithoutBot.Select(k => "$" + k["Guilds:".Length..]));
            lines.Add($"absent    the bot must not be a member of {guilds} when the run starts");
        }

        if (plan.Replaces.Count > 0)
        {
            lines.Add("replaces  " + string.Join(", ", plan.Replaces.Select(r => $"${r.Placeholder} -> {r.Target.Label}")));
        }

        // Without a selection every step is shown (and hashed), and the cost line is that of a run without --steps.
        var selected = selection is { Count: > 0 } ? plan.Selection(selection) : null;
        var steps = selected?.Steps ?? plan.Steps;
        lines.Add("costs     " + CostAnalyzer.Analyze(plan, selected?.Steps ?? plan.Select(null)).Describe());
        if (selected is null && plan.Steps.Where(s => s.OnRequest).Select(s => s.Number).ToList() is { Count: > 0 } onRequest)
        {
            // What these steps add to the line above: their own declarations only, what the scenario declares being there already.
            var added = plan.Select(onRequest);
            var asked = CostAnalyzer.Analyze(plan, added) with { Declared = Cost.Merge(added.SelectMany(s => s.Costs)), Undos = [] };
            lines.Add($"on request {string.Join(" ", onRequest)}, only when --steps names them: {asked.Describe()}");
        }

        foreach (var gateway in plan.Gateways)
        {
            lines.Add(
                $"gateway   {gateway.Label}: NetCord client, intents {gateway.Intents}, {gateway.Shards} shard(s), {gateway.Shards} IDENTIFY"
            );
        }

        foreach (var raw in plan.RawGateways)
        {
            lines.Add(
                $"raw       {raw.Label}: raw WebSocket, heartbeat {(raw.Heartbeat == RawHeartbeat.Manual ? "manual" : "automatic between exchanges")}"
            );
        }

        foreach (var deviation in plan.Deviations)
        {
            lines.Add("deviation " + deviation);
        }

        foreach (var undo in plan.Undos)
        {
            var marks = (undo.First ? "FIRST " : string.Empty) + (undo.Prepared ? "(preparation) " : string.Empty);
            lines.Add($"undo      [{undo.Number.ToString(CultureInfo.InvariantCulture)}] {marks}{undo.Gesture}");
        }

        if (selected is not null)
        {
            lines.Add("steps     " + string.Join(" ", steps.Select(s => s.Number)));
            if (selected.Added.Count > 0)
            {
                lines.Add($"added: {string.Join(" ", selected.Added.Select(s => s.Number))} (what the chosen steps depend on)");
            }

            if (selected.LeftOutLine is { } leftOut)
            {
                lines.Add(leftOut);
            }
        }

        foreach (var setup in plan.Setup)
        {
            lines.Add($"setup     {RenderRequest(setup.Create)}  -> {setup.Reference.Label}");
        }

        foreach (var step in steps)
        {
            RenderStep(lines, step);
        }

        if (plan.Gateways.Count + plan.RawGateways.Count > 0)
        {
            lines.Add("cleanup   close the Gateway connections still open (before the requests below)");
        }

        foreach (var step in steps.Reverse().Where(s => s.Cleanup is not null || s.Series?.CleanupEach.Count > 0))
        {
            if (step.Cleanup is { } single)
            {
                lines.Add($"cleanup   {RenderRequest(single)}  (once {step.Number} succeeded)");
            }

            if (step.Series is { CleanupEach.Count: > 0 } series)
            {
                lines.Add(
                    $"cleanup   {RenderRequest(series.CleanupEach[0])}  … {series.CleanupEach.Count.ToString(CultureInfo.InvariantCulture)} items, each once {step.Number} created it"
                );
            }
        }

        foreach (var setup in Enumerable.Reverse(plan.Setup))
        {
            lines.Add($"cleanup   {RenderRequest(setup.Cleanup)}");
        }

        return lines;
    }

    private static void RenderStep(List<string> lines, ProbeStep step)
    {
        var head = step.Number.PadRight(4);
        switch (step.Trigger)
        {
            case StepTrigger.Rest:
                lines.Add($"{head} {RenderRequest(step.Request!)}{SeriesSuffix(step)}");
                if (step.NetCord is { } call)
                {
                    lines.Add($"{Indent}via NetCord {call.Describe()}");
                }

                if (step.Request!.Exemption is { } exemption)
                {
                    lines.Add($"{Indent}exception: {ExemptionText(exemption)}");
                }

                break;
            case StepTrigger.Wait:
                var length = step.WaitDuration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
                lines.Add(
                    step.WaitSince is { } since
                        ? $"{head} wait until {length} s after the interaction of {since.Label} ({step.Reason})"
                        : $"{head} wait {length} s ({step.Reason})"
                );
                break;
            case StepTrigger.Connect:
                lines.Add($"{head} CONNECT {step.Handle!.Label} ({step.Handle.Shards} shard(s), {step.Handle.Shards} IDENTIFY)");
                break;
            case StepTrigger.Disconnect:
                lines.Add($"{head} DISCONNECT {step.Handle!.Label}");
                break;
            case StepTrigger.Raw:
                lines.Add($"{head} RAW {step.Exchange!.Handle.Label}");
                foreach (var action in step.Exchange.Actions)
                {
                    lines.Add($"{Indent}  {RenderAction(action)}");
                }

                break;
            case StepTrigger.Human:
                lines.Add($"{head} HUMAN \"{step.Human!.Instruction.RenderForPlan()}\"");
                lines.Add($"{Indent}{HumanText(step.Human)}");
                break;
            default:
                lines.Add($"{head} NOT AUTOMATED: {step.Reason}");
                break;
        }

        lines.Add($"{Indent}{step.Title}");
        if (step.OnRequest)
        {
            lines.Add($"{Indent}on request: not part of a run without --steps");
        }

        if (step.Precondition)
        {
            var added = step.Guards.Count == 0 ? string.Empty : $" (--steps adds it with {string.Join(", ", step.Guards)} only)";
            lines.Add($"{Indent}precondition: the steps after it are sent only if it matches{added}");
        }

        if (step.Needs is { Count: > 0 } needs)
        {
            var done = step.Trigger == StepTrigger.Human ? "asked" : "sent";
            lines.Add($"{Indent}{done} only with a value for {string.Join(", ", needs.Select(n => n.Label))}");
        }

        if (step.Undos is { } undos)
        {
            var once = step.Trigger == StepTrigger.Human ? "once the gesture is made" : "once it matches";
            AddUndos(lines, "leaves to undo by hand", undos.Leaves, "once asked");
            AddUndos(lines, "undoes", undos.Undoes, once);
            AddUndos(lines, "its cleanup undoes", undos.CleanupUndoes, "once it succeeds");
        }

        if (step.Dispatches is { } dispatches)
        {
            RenderDispatches(lines, step, dispatches);
        }

        if (step.Confirms is { } confirmed)
        {
            lines.Add($"{Indent}confirms {confirmed.Label} (nothing that needs it follows a skipped gesture)");
        }

        foreach (var capture in step.Captures)
        {
            var positions =
                capture.RolePositions is not null ? " (id and position of the roles below the bot's)"
                : capture.PositionOf is { } role ? $" (position of the role {role.Label})"
                : string.Empty;
            lines.Add(
                $"{Indent}capture {capture.Path} -> {(capture.Reference?.Label ?? capture.Secret?.Label)}{(capture.OnlyIfCreated ? " (only if created)" : string.Empty)}{(capture.OnlyIfMatched ? " (only if as expected)" : string.Empty)}{positions}"
            );
        }

        if (step.Series is { Captured: { } list } captured)
        {
            lines.Add($"{Indent}capture each {captured.CapturePath} -> {list.Items[0].Label} … {list.Items[^1].Label} (only if created)");
        }

        if (step.Expectation is { } expectation)
        {
            RenderExpectation(lines, step.Series is null ? "expect" : "expect each", expectation);
            foreach (var alternative in expectation.Alternatives)
            {
                RenderExpectation(lines, $"or     \"{alternative.Label}\":", alternative.Expectation);
            }
        }

        if (step.Series?.Refusal is { } refusal)
        {
            lines.Add($"{Indent}stops at the first refusal; a series without one is a mismatch");
            RenderExpectation(lines, "expect the refusal", refusal);
            foreach (var alternative in refusal.Alternatives)
            {
                RenderExpectation(lines, $"or     \"{alternative.Label}\":", alternative.Expectation);
            }
        }

        if (step.Series?.LastExpectation is { } lastExpectation)
        {
            RenderExpectation(lines, "expect last", lastExpectation);
            foreach (var alternative in lastExpectation.Alternatives)
            {
                RenderExpectation(lines, $"or     \"{alternative.Label}\":", alternative.Expectation);
            }
        }

        foreach (var observe in step.Observes)
        {
            lines.Add($"{Indent}observe {(observe.ShapeOnly ? "shape of " : string.Empty)}{observe.Name} <- {observe.Path}");
        }
    }

    private static void AddUndos(List<string> lines, string lead, IReadOnlyList<ManualUndo> undos, string when)
    {
        if (undos.Count > 0)
        {
            var numbers = string.Join(", ", undos.Select(u => $"[{u.Number.ToString(CultureInfo.InvariantCulture)}]"));
            lines.Add($"{Indent}{lead} {numbers} ({when})");
        }
    }

    private static string ExemptionText(GuardExemption exemption) =>
        exemption.Kind switch
        {
            GuardExceptionKind.SelfDirectMessage => "self-dm",
            GuardExceptionKind.SelfReply => "self-reply",
            _ => $"real-mentions ({string.Join(", ", exemption.Accounts.Select(account => account.Label))})",
        };

    private static string HumanText(HumanSpec human) =>
        "ends on "
        + (
            human.Completion is EnterCompletion
                ? "Enter"
                : $"{human.Completion.Describe()}{(human.Completion.Channel is { } channel ? $" in {channel.Label}" : string.Empty)} by {human.Completion.Actor} on {human.Completion.Handle!.Label}"
        )
        + $", {human.Timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s at the most (skip: type skip)";

    private static string SeriesSuffix(ProbeStep step) =>
        step.Series is { } series
            ? series.PerItem is { Count: > 0 } per
                ? $"  × {series.Count.ToString(CultureInfo.InvariantCulture)} (each item: first {per[0].Route.Render()}, last {per[^1].Route.Render()})"
                : $"  × {series.Count.ToString(CultureInfo.InvariantCulture)}"
            : string.Empty;

    private static string RenderAction(RawAction action) =>
        action switch
        {
            RawAction.Open open => "open " + (open.Query ?? "?v=10&encoding=json"),
            RawAction.Send send => "send " + send.Frame.Describe(),
            RawAction.Expect expect => "expect " + FrameText(expect.Expectation),
            RawAction.Collect collect =>
                $"collect {collect.Name} for {collect.Duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s",
            RawAction.CaptureFromLast capture => $"capture {capture.Path} -> {capture.Target.Label}",
            RawAction.CaptureSecretFromLast secret => $"capture {secret.Path} -> {secret.Target.Label}",
            RawAction.Abort => "abort (no closing handshake)",
            RawAction.CloseClient close => $"close {close.Code.ToString(CultureInfo.InvariantCulture)} from the client",
            _ => action.GetType().Name,
        };

    private static string FrameText(FrameExpectation expectation)
    {
        var text = expectation.Describe();
        foreach (var alternative in expectation.Alternatives)
        {
            text += $" or \"{alternative.Label}\": {alternative.Expectation.Describe()}";
        }

        return text;
    }

    private static void RenderDispatches(List<string> lines, ProbeStep step, DispatchSpec spec)
    {
        var note = step.Trigger == StepTrigger.NotAutomated ? " (intended: not evaluated until the step is automated)" : string.Empty;
        var scope =
            spec.Expectation.Scope.Count == 0 ? string.Empty : $" scope {string.Join(", ", spec.Expectation.Scope.Select(r => r.Label))}";
        var since = spec.Since is { } origin ? $" since step {origin}" : string.Empty;
        lines.Add($"{Indent}dispatches on {spec.Handle.Label}{scope}{since}, window {WindowText(spec.Expectation)}{note}");
        RenderWindow(lines, spec.Expectation, "  ");
        foreach (var alternative in spec.Expectation.Alternatives)
        {
            lines.Add($"{Indent}  or \"{alternative.Label}\":");
            RenderWindow(lines, alternative.Expectation, "    ");
        }
    }

    private static void RenderWindow(List<string> lines, DispatchExpectation expectation, string pad)
    {
        if (expectation.Ordered.Count > 0)
        {
            lines.Add($"{Indent}{pad}in order {string.Join(", ", expectation.GroupTexts())}");
            foreach (var observed in expectation.Ordered.Where(m => m.ObservedPaths.Count > 0))
            {
                lines.Add($"{Indent}{pad}observe {observed.Name}: {string.Join(", ", observed.ObservedPaths)}");
            }

            foreach (var observed in expectation.Ordered.Where(m => m.ShapePaths.Count > 0))
            {
                lines.Add($"{Indent}{pad}observe shape of {observed.Name}: {string.Join(", ", observed.ShapePaths)}");
            }
        }

        if (expectation.Forbidden.Count > 0)
        {
            lines.Add($"{Indent}{pad}never {string.Join(", ", expectation.Forbidden.Select(m => m.Describe()))}");
        }

        if (expectation.Single.Count > 0)
        {
            lines.Add($"{Indent}{pad}at most once {string.Join(", ", expectation.Single.Select(m => m.Describe()))}");
        }
    }

    private static string WindowText(DispatchExpectation expectation) =>
        $"{expectation.Quiet.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s of silence, {expectation.Max.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s at the most";

    private static void RenderExpectation(List<string> lines, string lead, RestExpectation expectation)
    {
        var first = $"{lead} {expectation.Status}";
        if (expectation.ErrorCode is { } code)
        {
            first += $", code {code}";
        }

        var clauses = new List<string>();
        foreach (var field in expectation.Fields)
        {
            clauses.Add(field.Code is null ? $"errors.{field.Path}: any error" : $"errors.{field.Path}: {field.Code}");
            if (field.Message is not null)
            {
                clauses.Add($"  \"{field.Message.Replace("\"", "\\\"", StringComparison.Ordinal)}\"");
            }
        }

        foreach (var body in expectation.Body)
        {
            clauses.Add($"body {body.Path} = {body.Value.Describe()}");
        }

        lines.Add($"{Indent}{first}");
        var pad = new string(' ', Indent.Length + lead.Split(' ')[0].Length + 1);
        foreach (var clause in clauses)
        {
            lines.Add(pad + clause);
        }
    }

    /// <summary>One request as one line: <c>METHOD route?query  {body}</c>, references shown by their label.</summary>
    internal static string RenderRequest(ProbeRequestSpec request)
    {
        var text = $"{request.Method.Method} {request.Route.Render()}";
        var query = request
            .Query.Select(q => $"{q.Key}={q.Value}")
            .Concat((request.RefQuery ?? []).Select(q => $"{q.Key}={q.Value.Label}"))
            .ToList();
        if (query.Count > 0)
        {
            text += "?" + string.Join('&', query);
        }

        if (request.Body is { } body)
        {
            var node = body.ParseForPlan();
            node = RequestDefaults.WithAllowedMentions(request.Method, request.Route.Template, node, request.KeepAllowedMentions);
            text += "  " + Abbreviate(AbbreviateImages(node?.ToJsonString(CompactOptions) ?? string.Empty));
        }

        if (request.RawBody is { } raw)
        {
            text += "  raw " + Abbreviate(JsonSerializer.Serialize(raw, CompactOptions));
        }

        if (request.RawBytes is { } bytes)
        {
            text +=
                $"  bytes \"{bytes.Escaped()}\"{(bytes.AsPayloadJson ? " as the payload_json part of a multipart body" : string.Empty)}";
        }

        for (var i = 0; i < request.Files.Count; i++)
        {
            text += $"  [files[{i.ToString(CultureInfo.InvariantCulture)}]: {request.Files[i].Describe()}]";
        }

        if (request.Form is { } form)
        {
            foreach (var (name, value) in form.Fields)
            {
                text += $"  [form {name}: {JsonSerializer.Serialize(value, CompactOptions)}]";
            }

            text += $"  [form {form.FileField}: {form.File.Describe()}]";
        }

        if (request.Auth != ProbeAuth.Bot)
        {
            text += $"  [auth {request.Auth.ToString().ToLowerInvariant()}]";
        }

        foreach (var header in request.Headers)
        {
            text += $"  [{header.Key}: {header.Value}]";
        }

        return text;
    }

    /// <summary>
    /// Shortens the long runs of one character a body is padded with (an embed over the 6000-character budget): a run of 64
    /// characters or more shows as <c>&lt;'d' x 4096&gt;</c>. The plan keeps the length, so its hash still follows the body.
    /// </summary>
    internal static string Abbreviate(string text) =>
        Run().Replace(text, match => $"<'{match.Groups["c"].Value}' x {match.Length.ToString(CultureInfo.InvariantCulture)}>");

    [GeneratedRegex(@"(?<c>[^\\])\k<c>{63,}", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Run();

    // An image of 2000 base64 characters or more shows as its length and a digest, so that the plan hash still follows its content.
    private static string AbbreviateImages(string text) =>
        LongImage()
            .Replace(text, match =>
            {
                var data = match.Groups["data"].Value;
                var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(data)))[..8];
                return $"{match.Groups["prefix"].Value}<{data.Length.ToString(CultureInfo.InvariantCulture)} chars, sha256 {digest}>";
            });

    [GeneratedRegex(@"(?<prefix>data:[\w/+.-]+;base64,)(?<data>[A-Za-z0-9+/=]{2000,})")]
    private static partial Regex LongImage();

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>Defaults added to every request the tool sends.</summary>
internal static class RequestDefaults
{
    /// <summary>
    /// Adds <c>allowed_mentions: {"parse": []}</c> to the message of a request that creates or edits one, unless the step opts out
    /// (ADR 0015 section 2): in <c>message</c> for the post of a forum, in <c>data</c> for a callback. The edit of a channel message is
    /// left as written. Returns the body unchanged for any other request.
    /// </summary>
    public static JsonNode? WithAllowedMentions(HttpMethod method, string template, JsonNode? body, bool keep)
    {
        if (keep || body is not JsonObject root || MessageRoutes.Classify(method, template) is not { TakesDefault: true } route)
        {
            return body;
        }

        // Only the callbacks that create or edit a message (4, 7): in a defer, a modal or autocomplete choices, the field would be
        // added to something the step is about.
        if (
            route.Kind == MessageRouteKind.InteractionCallback
            && !(root["type"] is JsonValue kind && kind.TryGetValue<int>(out var type) && type is 4 or 7)
        )
        {
            return body;
        }

        var target = root;
        if (route.ObjectKey is { } key)
        {
            if (root[key] is not JsonObject message)
            {
                return body;
            }

            target = message;
        }

        if (!target.ContainsKey("allowed_mentions"))
        {
            target["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() };
        }

        return root;
    }
}
