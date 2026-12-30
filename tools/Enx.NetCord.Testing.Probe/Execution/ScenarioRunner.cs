using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Commands;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>What a launch decided about one scenario run.</summary>
/// <param name="RunId">Short identifier put in the names of the temporary resources.</param>
/// <param name="Steps">The <c>--steps</c> selection, or <see langword="null"/> for all.</param>
/// <param name="ToolVersion">The version of the tool, with its commit.</param>
/// <param name="AcceptedCosts">The cost line the user accepted.</param>
/// <param name="Bot">The bot identity read by the pre-flight checks.</param>
/// <param name="BotId">The bot user ID.</param>
/// <param name="Preflight">The pre-flight entries, replayed into the journal after <c>run.start</c>.</param>
/// <param name="BotGuildIds">The guilds the bot is a member of, which <c>GuildOnShard</c> chooses among (all the whitelist when unknown).</param>
internal sealed record RunSettings(
    string RunId,
    IReadOnlyList<string>? Steps,
    string ToolVersion,
    string AcceptedCosts,
    JsonObject? Bot = null,
    string? BotId = null,
    BufferedJournal? Preflight = null,
    IReadOnlyList<string>? BotGuildIds = null
);

/// <summary>How a run ended.</summary>
/// <param name="Completed"><see langword="true"/> when the run went to the end, deviations included.</param>
/// <param name="AbortReason">Why it stopped, otherwise.</param>
/// <param name="Counts">Step verdicts, by name.</param>
/// <param name="CleanupFailures">Resources that could not be removed, with the manual gesture.</param>
internal sealed record RunOutcome(
    bool Completed,
    string? AbortReason,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<string> CleanupFailures
)
{
    /// <summary>What was listed to be undone by hand when the run stopped, before the cleanup.</summary>
    public IReadOnlyList<UndoEntry> UndosAtStop { get; init; } = [];

    /// <summary>What is left to undo by hand once the cleanup has run.</summary>
    public IReadOnlyList<UndoEntry> Undos { get; init; } = [];
}

/// <summary>Runs the plan of a scenario: setup, steps, then the cleanup registry in a <c>finally</c>.</summary>
internal sealed class ScenarioRunner(
    IProbeRestTransport rest,
    IJournal journal,
    ProbeConfiguration configuration,
    TargetPolicy policy,
    Redactor redactor,
    InvalidResponseBudget budget,
    TimeProvider time,
    Action<string> progress,
    GatewaySession? gateway = null,
    IProbeConsole? input = null,
    IProbeNetCordRest? netCord = null,
    Action<string>? notice = null
)
{
    // Where the windows opened at an earlier step begin, by that step and handle; null until it has run.
    private readonly Dictionary<(string Step, GatewayHandle Handle), CaptureMark?> _origins = [];

    /// <summary>Runs the scenario. Cancellation and aborts end the run; the cleanup always runs.</summary>
    public async Task<RunOutcome> RunAsync(ProbePlan plan, RunSettings settings, CancellationToken cancellationToken)
    {
        var state = new RunState(configuration, settings.RunId)
        {
            BotId = settings.BotId,
            MemberGuilds = settings.BotGuildIds,
            Time = time,
        };
        var cleanup = new List<CleanupItem>();
        var lost = new List<LostEffect>();
        var verdicts = new List<Verdict>();
        string? abort = null;
        IReadOnlyList<string> failures = [];
        var ledger = new UndoLedger(plan, journal);
        IReadOnlyList<UndoEntry> atStop = [];

        // What a previous scenario of the launch was allowed to write is not allowed to this one.
        policy.BeginScenario();
        // What was done before the run is listed before anything that can fail.
        ledger.Start();
        _origins.Clear();
        foreach (var window in plan.Steps.Select(step => step.Dispatches))
        {
            if (window is { Since: { } origin })
            {
                _origins[(origin, window.Handle)] = null;
            }
        }

        try
        {
            journal.Write("run.start", null, StartFields(plan, settings));
            settings.Preflight?.ReplayTo(journal);
            ledger.JournalPreparation();
            await SetupAsync(plan, state, cleanup, lost, cancellationToken).ConfigureAwait(false);
            var selected = plan.Select(settings.Steps);
            var index = 0;
            string? blocked = null;
            foreach (var step in selected)
            {
                index++;
                progress($"[{plan.Id} · step {index} of {selected.Count}] {step.Number} {step.Title}");
                var verdict = await RunStepAsync(step, blocked, state, cleanup, lost, ledger, cancellationToken).ConfigureAwait(false);
                verdicts.Add(verdict);
                gateway?.Runtime.ThrowIfFailed();
                if (step.Precondition && verdict != Verdict.Match)
                {
                    blocked ??= $"not sent: the precondition step {step.Number} did not hold";
                }
            }
        }
        catch (OperationCanceledException)
        {
            abort = "interrupted by the user";
        }
        catch (ProbeAbortException exception)
        {
            abort = exception.Message;
        }
        catch (RedactionFailureException exception)
        {
            abort = exception.Message;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Whatever the failure (journal I/O, a malformed value, a bug), the cleanup below still runs and the run is aborted.
            abort = $"unexpected {exception.GetType().Name}: {exception.Message}";
        }
        finally
        {
            // Shown first, whatever stopped the run: nothing on the network comes between the stop and this list.
            atStop = ledger.Pending;
            ShowUndos(atStop);

            if (gateway is not null)
            {
                gateway.Runtime.CurrentStep = "cleanup";
                try
                {
                    await gateway.ShutdownAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // A journal that cannot take the last frames must not keep the cleanup from running.
                    abort ??= $"unexpected {exception.GetType().Name} while closing the Gateway: {exception.Message}";
                }
            }

            (failures, var leaked) = await UnwindAsync(cleanup, state, ledger).ConfigureAwait(false);
            // The fuse during the cleanup lets it finish, then ends the run as any other trip does.
            abort ??= leaked;
        }

        // A doubtful effect that a registered cleanup undoes anyway is not a leftover, and the same one is listed once. The cleanups
        // run after every step, so one that restores the same target comes later than the doubt (its own failure lists its gesture).
        failures =
        [
            .. failures,
            .. lost.Where(effect => !cleanup.Any(item => Covers(item.Request, effect.Undo)))
                .DistinctBy(effect => UndoKey(effect.Undo))
                .Select(effect => effect.Gesture),
        ];

        var counts = new Dictionary<string, int>
        {
            ["match"] = verdicts.Count(v => v == Verdict.Match),
            ["mismatch"] = verdicts.Count(v => v == Verdict.Mismatch),
            ["inconclusive"] = verdicts.Count(v => v == Verdict.Inconclusive),
            ["observed"] = verdicts.Count(v => v == Verdict.Observed),
        };
        var end = new JsonObject
        {
            ["outcome"] = abort is null ? "completed" : "aborted",
            ["verdicts"] = CountsObject(counts),
            ["invalid_responses"] = budget.Count,
            ["identify"] = gateway?.Runtime.IdentifyCount ?? 0,
            ["identify_refused"] = gateway?.Runtime.IdentifyRefused ?? 0,
            ["quotas"] = Strings(
                CostAnalyzer
                    .Analyze(plan, plan.Select(settings.Steps))
                    .Declared.OfType<QuotaCost>()
                    .Select(q => $"{q.Name}: {q.Amount} ({q.Limit})")
            ),
            ["leftovers"] = Strings(failures),
            [UndoList.Kind] = new JsonArray([
                .. ledger.Pending.Select(u => new JsonObject { ["gesture"] = u.Gesture, ["first"] = u.First }),
            ]),
        };
        if (abort is not null)
        {
            end["reason"] = abort;
        }

        try
        {
            journal.Write("run.end", null, end);
        }
        catch (Exception journalFailure) when (journalFailure is not OutOfMemoryException)
        {
            abort ??= $"the journal could not be completed ({journalFailure.GetType().Name})";
        }

        return new RunOutcome(abort is null, abort, counts, failures) { UndosAtStop = atStop, Undos = ledger.Pending };
    }

    // Through the console that does not stop the run: a line the fuse withholds, or a console that fails, costs that line only.
    private void ShowUndos(IReadOnlyList<UndoEntry> entries)
    {
        foreach (var line in UndoList.Lines(entries))
        {
            try
            {
                (notice ?? progress)(line);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The next lines are still shown; the journal and the summary hold the whole list.
            }
        }
    }

    private JsonObject StartFields(ProbePlan plan, RunSettings settings)
    {
        var aliases = new JsonObject();
        foreach (var (alias, id) in configuration.Aliases)
        {
            aliases[alias] = id;
        }

        var fields = new JsonObject
        {
            ["scenario"] = plan.Id,
            ["title"] = plan.Title,
            ["tool_version"] = settings.ToolVersion,
            ["plan_hash"] = PlanRenderer.Hash(plan),
            ["run_id"] = settings.RunId,
            ["steps"] = Strings(plan.Select(settings.Steps).Select(s => s.Number)),
            ["aliases"] = aliases,
            ["bot"] = settings.Bot?.DeepClone(),
            ["costs"] = settings.AcceptedCosts,
            ["deviations"] = Strings(plan.Deviations),
            ["replaces"] = Strings(plan.Replaces.Select(r => $"${r.Placeholder} -> {r.Target.Label}")),
        };
        return fields;
    }

    private static JsonArray Strings(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }

    private static JsonObject CountsObject(Dictionary<string, int> counts)
    {
        var result = new JsonObject();
        foreach (var (name, count) in counts)
        {
            result[name] = count;
        }

        return result;
    }

    private async Task SetupAsync(
        ProbePlan plan,
        RunState state,
        List<CleanupItem> cleanup,
        List<LostEffect> lost,
        CancellationToken cancellationToken
    )
    {
        foreach (var resource in plan.Setup)
        {
            ProbeRestRequest request;
            try
            {
                request = RequestFactory.Build(resource.Create, "setup", state, redactor, Expect.Status(201));
            }
            catch (UnresolvedException exception)
            {
                journal.Write("setup", "setup", SetupFields(resource, "failed", exception.Message));
                continue;
            }

            // Define the ID and register the deletion as soon as the response is known: the transport calls this before it journals
            // the response, so that neither the redaction fuse nor a journal failure loses the resource.
            string? id = null;
            void Record(ProbeRestResponse created)
            {
                if (
                    id is not null
                    || !JsonPath.TryGet(created.Json, resource.IdPath, out var node)
                    || node?.ToString() is not { Length: > 0 } value
                )
                {
                    return;
                }

                id = value;
                state.Define(resource.Reference, value);
                if (resource.Display is { } display)
                {
                    state.Name(resource.Reference, display.Replace("<run>", state.RunId, StringComparison.Ordinal));
                }

                policy.AllowCreated(value);
                if (resource.Kind == "channel")
                {
                    policy.TrustTemporaryChannel(value);
                    // A channel the run created in a guild of the whitelist is never a third party's private channel.
                    gateway?.Runtime.Privacy.TrustChannel(value);
                }

                cleanup.Add(
                    new CleanupItem(
                        resource.Reference.Label,
                        resource.Cleanup,
                        $"delete the {resource.Kind} {resource.Reference.Label} (named probe-…-{state.RunId}) in the server settings, or run `sweep`",
                        []
                    )
                );
            }

            ProbeRestResponse response;
            var trace = new SendTrace();
            try
            {
                response = await rest.SendAsync(request with { OnSuccess = Record, Trace = trace }, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The request may have reached Discord before the response was read (an interruption): the ID is lost, so say
                // how to find the resource.
                if (id is null && trace.MayHaveTakenEffect(exception))
                {
                    lost.Add(CreationCutShort(resource, state, exception.GetType().Name));
                }

                throw;
            }

            if (response.Failure == RestFailure.None && response.Status is >= 200 and < 300)
            {
                Record(response);
            }

            // A timeout, a network error or a server error comes back as a response: the creation may have succeeded.
            if (Doubt(response, null) is { } doubt)
            {
                lost.Add(CreationCutShort(resource, state, doubt));
            }

            if (id is null)
            {
                var reason = response.FailureReason ?? $"status {response.Status}";
                journal.Write("setup", "setup", SetupFields(resource, "failed", reason));
                continue;
            }

            journal.Write(
                "resource",
                "setup",
                new JsonObject
                {
                    ["alias"] = resource.Reference.Label,
                    ["id"] = id,
                    ["created"] = true,
                }
            );
            journal.Write("setup", "setup", SetupFields(resource, "created", null));
        }
    }

    private static JsonObject SetupFields(SetupResource resource, string outcome, string? reason) =>
        new()
        {
            ["resource"] = resource.Reference.Label,
            ["resource_kind"] = resource.Kind,
            ["outcome"] = outcome,
            ["reason"] = reason,
        };

    private async Task<Verdict> RunStepAsync(
        ProbeStep step,
        string? blocked,
        RunState state,
        List<CleanupItem> cleanup,
        List<LostEffect> lost,
        UndoLedger ledger,
        CancellationToken cancellationToken
    )
    {
        journal.Write(
            "step.start",
            step.Number,
            new JsonObject { ["title"] = step.Title, ["trigger"] = step.Trigger.ToString().ToLowerInvariant() }
        );
        Verdict verdict;
        string? reason = null;
        var ran = true;
        if (gateway is not null)
        {
            gateway.Runtime.CurrentStep = step.Number;
        }

        // The window of dispatches opens before the trigger: what the request provokes can arrive before its response.
        var mark = step.Dispatches is { Since: null } spec ? gateway?.MarkOf(spec.Handle) : null;
        // Where a later step opens its window.
        foreach (var origin in _origins.Keys.Where(origin => origin.Step == step.Number).ToList())
        {
            _origins[origin] = blocked is null ? gateway?.MarkOf(origin.Handle) : null;
        }

        var gestureMark = step.Human?.Completion.Handle is { } watched ? gateway?.MarkOf(watched) : null;

        switch (step.Trigger)
        {
            // A step a human performs keeps its own reason.
            case var trigger when blocked is not null && trigger != StepTrigger.NotAutomated:
                WriteInconclusive(step, blocked);
                verdict = Verdict.Inconclusive;
                reason = blocked;
                ran = false;
                break;
            case StepTrigger.Rest
            or StepTrigger.Raw
            or StepTrigger.Wait when step.Needs?.FirstOrDefault(n => state.TryResolve(n) is null) is { } missing:
                reason = $"not sent: {missing.Label} has no value: the step that captures it failed or was not selected";
                WriteInconclusive(step, reason);
                verdict = Verdict.Inconclusive;
                ran = false;
                break;
            case StepTrigger.Connect or StepTrigger.Disconnect or StepTrigger.Raw when gateway is null:
                verdict = Verdict.Inconclusive;
                reason = "this run has no Gateway transport";
                ran = false;
                break;
            case StepTrigger.Connect:
                (verdict, reason) = await gateway!.ConnectAsync(step, cancellationToken).ConfigureAwait(false);
                ran = verdict != Verdict.Inconclusive;
                mark = step.Dispatches is { } connecting && connecting.Handle == step.Handle ? new CaptureMark(0, 0) : mark;
                break;
            case StepTrigger.Disconnect:
                (verdict, reason) = await gateway!.DisconnectAsync(step, cancellationToken).ConfigureAwait(false);
                break;
            case StepTrigger.Raw:
                (verdict, reason) = await gateway!.RunExchangeAsync(step, state, cancellationToken).ConfigureAwait(false);
                break;
            case StepTrigger.Wait when step.WaitSince is { } origin && state.ReceivedAt(origin) is null:
                reason = $"not waited: there is no interaction behind {origin.Label}, so the steps that use it are not run";
                WriteInconclusive(step, reason);
                verdict = Verdict.Inconclusive;
                ran = false;
                break;
            case StepTrigger.Wait:
                var duration = step.WaitDuration;
                if (step.WaitSince is { } since)
                {
                    var left = duration - time.GetElapsedTime(state.ReceivedAt(since)!.Value);
                    duration = left > TimeSpan.Zero ? left : TimeSpan.Zero;
                }

                journal.Write(
                    "rest.wait",
                    step.Number,
                    new JsonObject
                    {
                        ["cause"] = "scenario",
                        ["wait_ms"] = (long)duration.TotalMilliseconds,
                        ["global"] = false,
                        ["scope"] = step.Reason,
                    }
                );
                await Task.Delay(duration, time, cancellationToken).ConfigureAwait(false);
                verdict = Verdict.Observed;
                break;
            case StepTrigger.NotAutomated:
                verdict = Verdict.Inconclusive;
                reason = "not automated: " + step.Reason;
                break;
            case StepTrigger.Human:
                (verdict, reason, ran) = await RunHumanStepAsync(step, gestureMark, state, ledger, cancellationToken).ConfigureAwait(false);
                break;
            case StepTrigger.Rest when step.Series is not null:
                (verdict, reason, ran) = await RunSeriesStepAsync(step, state, cleanup, lost, cancellationToken).ConfigureAwait(false);
                break;
            default:
                (verdict, reason, ran) = await RunRestStepAsync(step, state, cleanup, lost, cancellationToken).ConfigureAwait(false);
                break;
        }

        // A step that did not run opens no window: a skipped gesture proves nothing about what it would have brought.
        if (!ran)
        {
            foreach (var origin in _origins.Keys.Where(origin => origin.Step == step.Number).ToList())
            {
                _origins[origin] = null;
            }
        }

        if (step.Dispatches is { Since: { } openedAt } late)
        {
            mark = _origins.GetValueOrDefault((openedAt, late.Handle));
        }

        if (step.Dispatches is not null && step.Trigger != StepTrigger.NotAutomated && gateway is not null && blocked is null)
        {
            if (ran)
            {
                var (dispatchVerdict, dispatchReason) = await gateway
                    .EvaluateDispatchesAsync(step, mark, state, cancellationToken)
                    .ConfigureAwait(false);
                verdict = VerdictExtensions.Worst([verdict, dispatchVerdict]);
                reason ??= dispatchReason;
            }
            else
            {
                WriteInconclusive(step, "the trigger of the step did not run, so the window of dispatches was not opened");
            }
        }

        if (gateway is not null)
        {
            gateway.Runtime.CurrentStep = null;
        }

        // A request shows its entries undone by what it got; a gesture did it when it came (RunHumanStepAsync).
        if (step.Trigger == StepTrigger.Rest && verdict == Verdict.Match)
        {
            ledger.Undone(step);
        }

        journal.Write("step.end", step.Number, new JsonObject { ["verdict"] = verdict.ToJournal(), ["reason"] = reason });
        progress($"  -> {verdict.ToJournal()}{(reason is null ? string.Empty : ": " + reason)}");
        return verdict;
    }

    private async Task<(Verdict Verdict, string? Reason, bool Ran)> RunHumanStepAsync(
        ProbeStep step,
        CaptureMark? mark,
        RunState state,
        UndoLedger ledger,
        CancellationToken cancellationToken
    )
    {
        var runner = new HumanStepRunner(journal, gateway, configuration, time, progress, input);
        var result = await runner.RunAsync(step, mark, state, () => ledger.Asked(step), cancellationToken).ConfigureAwait(false);
        if (!result.Done)
        {
            WriteInconclusive(step, result.Reason!);
            return (Verdict.Inconclusive, result.Reason, false);
        }

        // Removed as soon as the gesture is made: a stop in what follows does not undo the undoing.
        ledger.Undone(step);
        if (step.Confirms is { } confirmed)
        {
            state.Define(confirmed, TargetPolicy.Sentinel);
        }

        if (result.Frame is not { } frame)
        {
            return (Verdict.Observed, null, true);
        }

        // The captures of a human step read the payload of the dispatch that ended it, as those of a request read its response.
        var data = frame.Frame.Data;
        var payload = new ProbeRestResponse(200, new Dictionary<string, string>(), string.Empty, data, 0, 0, JournalSeq: frame.JournalSeq);
        var pending = new List<(string Kind, JsonObject Fields)>();
        string? reason = null;
        foreach (var capture in step.Captures)
        {
            reason ??= Capture(capture, payload, state, pending);
            if (capture.Secret is { } token && frame.Frame.Type == "INTERACTION_CREATE")
            {
                state.Received(token, frame.ReceivedAt);
            }
        }

        foreach (var (kind, fields) in pending)
        {
            journal.Write(kind, step.Number, fields);
        }

        WriteObservations(step, data);
        return (reason is null ? Verdict.Observed : Verdict.Inconclusive, reason, true);
    }

    // What may be written of a body: a value quoted out of its object is read from this, never from the answer itself.
    private JsonNode? Shown(JsonNode? body) =>
        PathMasks.Masked(journal.ThirdParties is { } thirdParties ? thirdParties.Filter(body) : body);

    private void WriteObservations(ProbeStep step, JsonNode? body)
    {
        var shown = Shown(body);
        foreach (var observe in step.Observes)
        {
            journal.Write(
                "observation",
                step.Number,
                new JsonObject
                {
                    ["name"] = observe.Name,
                    ["path"] = observe.Path,
                    ["value"] = Observed(observe, body, shown),
                }
            );
        }
    }

    // A shape is read from the answer itself and written as words; a value is read from what may be written of it.
    private static JsonNode? Observed(ObserveSpec observe, JsonNode? body, JsonNode? shown)
    {
        var found = JsonPath.TryGet(observe.ShapeOnly ? body : shown, observe.Path, out var value);
        return observe.ShapeOnly ? ContentShape.Fields(found, value)
            : found ? BodySanitizer.Body(value?.ToJsonString())
            : "absent";
    }

    // The direct message the run just opened with a configured account is not a third party's: its dispatches are kept.
    private void TrustDirectMessage(ProbeRestRequest sent, ProbeRestResponse received)
    {
        if (
            sent.Method == HttpMethod.Post
            && sent.Path == "/users/@me/channels"
            && received.Status is >= 200 and < 300
            && JsonNode.Parse(sent.Body ?? "{}") is JsonObject body
            && body["recipient_id"]?.ToString() is { } recipient
            && configuration.ConfiguredUsers.Contains(recipient)
            && (received.Json as JsonObject)?["id"]?.ToString() is { Length: > 0 } channel
        )
        {
            gateway?.Runtime.Privacy.TrustChannel(channel);
        }
    }

    // The request of a step leaves through the transport, or through NetCord's own method over the same transport.
    private Task<ProbeRestResponse> SendStepAsync(
        ProbeStep step,
        ProbeRestRequest request,
        RunState state,
        CancellationToken cancellationToken
    )
    {
        if (step.NetCord is not { } call)
        {
            return rest.SendAsync(request, cancellationToken);
        }

        if (netCord is null)
        {
            return Task.FromResult(ProbeRestResponse.Failed(RestFailure.Refused, "this run has no NetCord REST client"));
        }

        return NetCordStep.SendAsync(
            netCord,
            rest,
            call,
            request,
            state,
            redactor,
            outcome =>
                journal.Write(
                    "observation",
                    step.Number,
                    new JsonObject
                    {
                        ["name"] = "NetCord",
                        ["path"] = "$",
                        ["value"] = outcome,
                    }
                ),
            exception =>
                journal.Write(
                    "netcord.log",
                    step.Number,
                    new JsonObject
                    {
                        ["level"] = "Error",
                        ["message"] = "NetCord could not read the response",
                        ["exception"] = exception.GetType().Name,
                    }
                ),
            cancellationToken
        );
    }

    private async Task<(Verdict Verdict, string? Reason, bool Ran)> RunRestStepAsync(
        ProbeStep step,
        RunState state,
        List<CleanupItem> cleanup,
        List<LostEffect> lost,
        CancellationToken cancellationToken
    )
    {
        ProbeRestRequest request;
        try
        {
            request = RequestFactory.Build(step.Request!, step.Number, state, redactor, step.Expectation);
        }
        catch (UnresolvedException exception)
        {
            WriteInconclusive(step, exception.Message);
            return (Verdict.Inconclusive, exception.Message, false);
        }

        // Define the captures and register the step cleanup as soon as the response is known: the transport calls this before it
        // journals a 2xx, so that nothing that can fail comes between the creation of a resource and the registration of its removal.
        var pending = new List<(string Kind, JsonObject Fields)>();
        var captureFailures = new List<string>();
        var recorded = false;
        var registered = false;
        void Record(ProbeRestResponse received)
        {
            if (recorded)
            {
                return;
            }

            recorded = true;
            TrustDirectMessage(request, received);
            foreach (var capture in step.Captures)
            {
                if (
                    capture.OnlyIfMatched
                    && ExpectationEvaluator.Evaluate(step.Expectation!, received, reference => state.TryResolve(reference)).Verdict
                        != Verdict.Match
                )
                {
                    continue;
                }

                if (Capture(capture, received, state, pending) is { } failure)
                {
                    captureFailures.Add(failure);
                }
            }

            if (step.Cleanup is { } stepCleanup && captureFailures.Count == 0 && received.Status is >= 200 and < 300)
            {
                registered = true;
                cleanup.Add(
                    new CleanupItem(
                        stepCleanup.Route.Render(),
                        stepCleanup,
                        stepCleanup.Method == HttpMethod.Delete
                            ? $"undo step {step.Number} by hand: send {stepCleanup.Method.Method} {stepCleanup.Route.Render()} (close the direct message or delete the resource)"
                            : $"undo step {step.Number} by hand: put back what it changed ({stepCleanup.Method.Method} {stepCleanup.Route.Render()}{CleanupBody(stepCleanup, state)})",
                        step.Undos?.CleanupUndoes ?? []
                    )
                );
            }
        }

        // What would have to be undone by hand if the request took effect without the tool knowing.
        var undoable = step.Request!.Method == HttpMethod.Get ? null : step.Cleanup;
        var trace = new SendTrace();
        ProbeRestResponse response;
        try
        {
            response = await SendStepAsync(step, request with { OnSuccess = Record, Trace = trace }, state, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!registered && undoable is not null && trace.MayHaveTakenEffect(exception))
            {
                lost.Add(CutShort(step, step.Request, undoable, exception.GetType().Name, state));
            }

            throw;
        }

        if (undoable is not null && Doubt(response, step.Expectation) is { } doubt)
        {
            lost.Add(CutShort(step, step.Request, undoable, doubt, state));
        }

        var verdicts = new List<Verdict>();
        string? reason = null;

        if (response.Failure != RestFailure.None)
        {
            reason = response.FailureReason ?? response.Failure.ToString();
            WriteInconclusive(step, reason);
            return (Verdict.Inconclusive, reason, false);
        }

        Record(response);

        if (step.Expectation is { } expectation)
        {
            if (response.Status >= 500 && !expectation.AllStatuses().Contains(response.Status))
            {
                reason = $"server error {response.Status}, not an anticipated result";
                WriteInconclusive(step, reason, response.JournalSeq);
                verdicts.Add(Verdict.Inconclusive);
            }
            else
            {
                var result = ExpectationEvaluator.Evaluate(expectation, response, reference => state.TryResolve(reference), Shown);
                var entry = new JsonObject
                {
                    ["subject"] = "rest",
                    ["expected"] = result.Expected,
                    ["observed"] = result.Observed,
                    ["expected_text"] = result.ExpectedText,
                    ["observed_text"] = result.ObservedText,
                    ["verdict"] = result.Verdict.ToJournal(),
                    ["alternative"] = result.Alternative,
                    ["reason"] = result.Reason,
                    ["evidence"] = new JsonArray(JsonValue.Create(response.JournalSeq)),
                };
                journal.Write("expectation", step.Number, entry);
                verdicts.Add(result.Verdict);
                reason = result.Reason;
            }
        }

        foreach (var failure in captureFailures)
        {
            verdicts.Add(Verdict.Inconclusive);
            reason ??= failure;
        }

        foreach (var (kind, fields) in pending)
        {
            journal.Write(kind, step.Number, fields);
        }

        WriteObservations(step, response.Json);
        verdicts.AddRange(step.Observes.Select(_ => Verdict.Observed));

        return (VerdictExtensions.Worst(verdicts), reason, true);
    }

    /// <summary>
    /// Runs a series (a request repeated, or sent for each item of a list): every iteration is journaled as a <c>rest</c> entry, and the
    /// step has one <c>expectation</c> entry, the first iteration that differs (with how many do) or "all as expected".
    /// </summary>
    private async Task<(Verdict Verdict, string? Reason, bool Ran)> RunSeriesStepAsync(
        ProbeStep step,
        RunState state,
        List<CleanupItem> cleanup,
        List<LostEffect> lost,
        CancellationToken cancellationToken
    )
    {
        var series = step.Series!;
        var firstSeq = 0L;
        var lastSeq = 0L;
        var sent = 0;
        var differences = 0;
        var differenceIndex = 0;
        var differenceSeq = 0L;
        EvaluationResult? firstDifference = null;
        var unresolved = new List<string>();
        string? failure = null;
        var refused = false;

        for (var i = 0; i < series.Count && !refused; i++)
        {
            var spec = series.PerItem is { } perItem ? perItem[i] : step.Request!;
            var expectation = i == series.Count - 1 && series.LastExpectation is { } last ? last : step.Expectation;
            ProbeRestRequest request;
            try
            {
                request = RequestFactory.Build(spec, step.Number, state, redactor, expectation);
            }
            catch (UnresolvedException exception)
            {
                unresolved.Add($"iteration {i + 1}: {exception.Message}");
                continue;
            }

            // Define the capture and register the cleanup of this item as soon as the response is known (the transport calls this
            // before it journals a 2xx): nothing that can fail comes between the creation and the registration of its removal.
            var item = i;
            var recorded = false;
            JsonObject? resource = null;
            void Record(ProbeRestResponse received)
            {
                if (recorded)
                {
                    return;
                }

                recorded = true;
                if (
                    series.Captured is not { } list
                    || received.Status is < 200 or >= 300
                    || !JsonPath.TryGet(received.Json, series.CapturePath!, out var node)
                    || node is not JsonValue value
                    || !value.TryGetValue<string>(out var text)
                    || text.Length == 0
                )
                {
                    return;
                }

                state.Define(list.Items[item], text);
                policy.AllowCaptured(text);
                if (item < series.CleanupEach.Count)
                {
                    var undo = series.CleanupEach[item];
                    cleanup.Add(
                        new CleanupItem(
                            undo.Route.Render(),
                            undo,
                            $"undo step {step.Number} by hand: send {undo.Method.Method} {undo.Route.Render()} (delete what the series created)",
                            []
                        )
                    );
                }

                resource = new JsonObject
                {
                    ["alias"] = list.Items[item].Label,
                    ["id"] = text,
                    ["created"] = false,
                };
            }

            var undoable = item < series.CleanupEach.Count && spec.Method != HttpMethod.Get ? series.CleanupEach[item] : null;
            var trace = new SendTrace();
            ProbeRestResponse response;
            try
            {
                response = await rest.SendAsync(request with { OnSuccess = Record, Trace = trace }, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A resource entry means that the cleanup of this item is registered.
                if (resource is null && undoable is not null && trace.MayHaveTakenEffect(exception))
                {
                    lost.Add(CutShort(step, spec, undoable, exception.GetType().Name, state));
                }

                throw;
            }

            if (undoable is not null && Doubt(response, expectation) is { } doubt)
            {
                lost.Add(CutShort(step, spec, undoable, doubt, state));
            }

            if (response.Failure != RestFailure.None)
            {
                failure = $"iteration {i + 1} of {series.Count}: {response.FailureReason ?? response.Failure.ToString()}";
                break;
            }

            sent++;
            firstSeq = firstSeq == 0 ? response.JournalSeq : firstSeq;
            lastSeq = response.JournalSeq;

            Record(response);
            if (resource is not null)
            {
                journal.Write("resource", step.Number, resource);
            }

            // The first refusal ends a series that watches for one: the next ones would only spend the quota.
            if (series.Refusal is { } refusal && response.Status is >= 400 and < 500)
            {
                refused = true;
                expectation = refusal;
                journal.Write(
                    "observation",
                    step.Number,
                    new JsonObject
                    {
                        ["name"] = "requests accepted before the first refusal",
                        ["path"] = "$",
                        ["value"] = i,
                    }
                );
            }

            if (expectation is not null)
            {
                if (response.Status >= 500 && !expectation.AllStatuses().Contains(response.Status))
                {
                    unresolved.Add($"iteration {i + 1}: server error {response.Status}, not an anticipated result");
                    continue;
                }

                var result = ExpectationEvaluator.Evaluate(expectation, response, reference => state.TryResolve(reference), Shown);
                if (result.Verdict != Verdict.Match)
                {
                    differences++;
                    if (firstDifference is null)
                    {
                        firstDifference = result;
                        differenceIndex = i + 1;
                        differenceSeq = response.JournalSeq;
                    }
                }
            }

            foreach (var observe in step.Observes)
            {
                journal.Write(
                    "observation",
                    step.Number,
                    new JsonObject
                    {
                        ["name"] = $"{observe.Name}[{i + 1}]",
                        ["path"] = observe.Path,
                        ["value"] = Observed(observe, response.Json, Shown(response.Json)),
                    }
                );
            }
        }

        var verdicts = new List<Verdict>();
        string? reason = null;
        if (failure is not null)
        {
            WriteInconclusive(step, failure);
            verdicts.Add(Verdict.Inconclusive);
            reason = failure;
        }

        if (unresolved.Count > 0)
        {
            reason ??= $"{unresolved.Count} iteration(s) did not run or could not be judged (first: {unresolved[0]})";
            WriteInconclusive(step, reason);
            verdicts.Add(Verdict.Inconclusive);
        }

        if (series.Refusal is { } expectedRefusal && !refused && failure is null && unresolved.Count == 0 && firstDifference is null)
        {
            var none = $"no refusal in {sent} requests";
            journal.Write(
                "expectation",
                step.Number,
                new JsonObject
                {
                    ["subject"] = "rest",
                    ["expected_text"] = ExpectationEvaluator.Text(expectedRefusal),
                    ["observed_text"] = none,
                    ["verdict"] = "mismatch",
                    ["reason"] = none,
                    ["evidence"] = new JsonArray(JsonValue.Create(firstSeq), JsonValue.Create(lastSeq)),
                }
            );
            return (Verdict.Mismatch, none, sent > 0);
        }

        if (firstDifference is { } difference)
        {
            journal.Write(
                "expectation",
                step.Number,
                new JsonObject
                {
                    ["subject"] = "rest",
                    ["expected"] = difference.Expected,
                    ["observed"] = difference.Observed,
                    ["expected_text"] = difference.ExpectedText,
                    ["observed_text"] =
                        $"{difference.ObservedText} (iteration {differenceIndex} of {series.Count}; {differences} iteration(s) differ)",
                    ["verdict"] = difference.Verdict.ToJournal(),
                    ["alternative"] = difference.Alternative,
                    ["reason"] = difference.Reason,
                    ["evidence"] = new JsonArray(JsonValue.Create(differenceSeq)),
                }
            );
            verdicts.Add(difference.Verdict);
            reason ??= difference.Reason;
        }
        else if (step.Expectation is { } expected && failure is null && unresolved.Count == 0 && sent > 0)
        {
            // A series that stopped at a refusal matched on it: what was expected of it, and which request got it.
            var expectedText =
                ExpectationEvaluator.Text(expected)
                + (series.LastExpectation is { } lastExpectation ? $"; last: {ExpectationEvaluator.Text(lastExpectation)}" : string.Empty)
                + (refused ? $"; first refusal: {ExpectationEvaluator.Text(series.Refusal!)}" : string.Empty);
            journal.Write(
                "expectation",
                step.Number,
                new JsonObject
                {
                    ["subject"] = "rest",
                    ["expected_text"] = expectedText,
                    ["observed_text"] = refused
                        ? $"request {sent} of {series.Count} refused as expected, the {sent - 1} before it accepted"
                        : $"all {sent} iterations as expected",
                    ["verdict"] = "match",
                    ["evidence"] = new JsonArray(JsonValue.Create(firstSeq), JsonValue.Create(lastSeq)),
                }
            );
            verdicts.Add(Verdict.Match);
        }
        else if (step.Expectation is null && sent > 0)
        {
            verdicts.Add(Verdict.Observed);
        }

        return (VerdictExtensions.Worst(verdicts), reason, sent > 0);
    }

    /// <summary>Defines a capture. The journal entries it implies are returned in <paramref name="pending"/>, to be written by the caller.</summary>
    private string? Capture(CaptureSpec capture, ProbeRestResponse response, RunState state, List<(string Kind, JsonObject Fields)> pending)
    {
        if (capture.OnlyIfCreated && response.Status is < 200 or >= 300)
        {
            // The step expects a refusal: nothing was created, so there is nothing to keep and nothing failed.
            return null;
        }

        if (capture.RolePositions is { } roles)
        {
            if (response.Status is >= 200 and < 300 && response.Json is JsonArray listed && capture.Reference is { } target)
            {
                state.Define(target, Positions(listed, state.TryResolve(roles.Guild), state.TryResolve(roles.Bot)));
                return null;
            }

            var unread = $"the positions of the roles were not read (status {response.Status}): nothing changes them";
            pending.Add(("observation", new JsonObject { ["name"] = "capture failed", ["value"] = unread }));
            return unread;
        }

        if (capture.PositionOf is { } role && capture.Reference is { } place)
        {
            if (
                response.Status is >= 200 and < 300
                && ExpectationEvaluator.ElementOf(response.Json as JsonArray, state.TryResolve(role))?["position"] is JsonValue number
                && number.TryGetValue<long>(out var position)
            )
            {
                // Not an ID: neither allowed as a target nor journaled as a resource.
                state.Define(place, position.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return null;
            }

            var unplaced = $"the position of {role.Label} was not read (status {response.Status}): the steps that use it are inconclusive";
            pending.Add(("observation", new JsonObject { ["name"] = "capture failed", ["value"] = unplaced }));
            return unplaced;
        }

        string? captured = null;
        if (
            response.Status is >= 200 and < 300
            && JsonPath.TryGet(response.Json, capture.Path, out var node)
            && node is JsonValue value
            && value.TryGetValue<string>(out var text)
            && text.Length > 0
        )
        {
            captured = text;
        }

        if (captured is null)
        {
            var reason = $"capture '{capture.Path}' failed (status {response.Status}): the steps that use it are inconclusive";
            pending.Add(("observation", new JsonObject { ["name"] = "capture failed", ["value"] = reason }));
            return reason;
        }

        if (capture.Reference is { } reference)
        {
            state.Define(reference, captured);
            policy.AllowCaptured(captured);
            pending.Add(
                (
                    "resource",
                    new JsonObject
                    {
                        ["alias"] = reference.Label,
                        ["id"] = captured,
                        ["created"] = false,
                    }
                )
            );
        }
        else if (capture.Secret is { } secret)
        {
            // A short invite code is masked where it sits (PathMasks), not by the registry, which would throw.
            if (secret.Kind != "invite" || captured.Length >= Redactor.MinimumSecretLength)
            {
                redactor.Register(captured, secret.Kind);
            }

            state.Define(secret, captured);
        }

        return null;
    }

    // The batch that puts positions back: what the bot can move, which is every role below its own, @everyone left out.
    private static string Positions(JsonArray roles, string? everyone, string? bot)
    {
        var listed = roles.OfType<JsonObject>().ToList();
        var own = listed.FirstOrDefault(role => role["tags"]?["bot_id"]?.ToString() == bot);
        var ceiling = own?["position"]?.GetValue<int>() ?? int.MaxValue;
        return new JsonArray([
            .. listed
                .Where(role => role["id"]?.ToString() != everyone && role["position"]?.GetValue<int>() < ceiling)
                .Select(role => new JsonObject { ["id"] = role["id"]!.DeepClone(), ["position"] = role["position"]!.DeepClone() }),
        ]).ToJsonString();
    }

    private void WriteInconclusive(ProbeStep step, string reason, long evidence = 0)
    {
        var entry = new JsonObject
        {
            ["subject"] = "rest",
            ["expected_text"] = step.Expectation is null ? null : ExpectationEvaluator.Text(step.Expectation),
            ["observed_text"] = null,
            ["verdict"] = "inconclusive",
            ["reason"] = reason,
            ["evidence"] = evidence == 0 ? new JsonArray() : new JsonArray(JsonValue.Create(evidence)),
        };
        journal.Write("expectation", step.Number, entry);
    }

    private async Task<(IReadOnlyList<string> Failures, string? Redaction)> UnwindAsync(
        List<CleanupItem> cleanup,
        RunState state,
        UndoLedger ledger
    )
    {
        var failures = new List<string>();
        string? redaction = null;
        for (var i = cleanup.Count - 1; i >= 0; i--)
        {
            var item = cleanup[i];
            var done = item.Request.Method == HttpMethod.Delete ? "deleted" : "restored";
            var succeeded = false;
            string? quota = null;
            string outcome;
            long evidence = 0;
            try
            {
                var request = RequestFactory.Build(item.Request, "cleanup", state, redactor, Expect.Status(200), isCleanup: true);
                // A 2xx is known before its entry is written: a fuse on the body does not turn a success into a failure.
                var response = await rest.SendAsync(request with { OnSuccess = _ => succeeded = true }, CancellationToken.None)
                    .ConfigureAwait(false);
                evidence = response.JournalSeq;
                quota = response.Failure == RestFailure.RateLimited ? $" [{response.FailureReason}]" : null;
                outcome =
                    response.Failure == RestFailure.None && response.Status is >= 200 and < 300 ? done
                    : response.Failure == RestFailure.None && response.Status == 404 ? "already-gone"
                    : "failed";
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                redaction ??= (exception as RedactionFailureException)?.Message;
                outcome = succeeded ? done : "failed";
            }

            if (outcome == "failed")
            {
                failures.Add(item.ManualGesture + quota);
            }

            try
            {
                journal.Write(
                    "cleanup",
                    "cleanup",
                    new JsonObject
                    {
                        ["resource"] = item.Label,
                        ["outcome"] = outcome,
                        ["manual"] = outcome == "failed" ? item.ManualGesture : null,
                        ["evidence"] = evidence == 0 ? new JsonArray() : new JsonArray(JsonValue.Create(evidence)),
                    }
                );
            }
            catch (Exception journalFailure) when (journalFailure is not OutOfMemoryException)
            {
                // A journal that cannot be written (redaction failure, disk): the cleanup of the other resources goes on.
                redaction ??= (journalFailure as RedactionFailureException)?.Message;
            }

            if (outcome != "failed")
            {
                try
                {
                    ledger.Undone(item.Undos);
                }
                catch (Exception journalFailure) when (journalFailure is not OutOfMemoryException)
                {
                    redaction ??= (journalFailure as RedactionFailureException)?.Message;
                }
            }
        }

        return (failures, redaction);
    }

    /// <summary>A change the run cannot be sure of: the request that would undo it, and what to tell the user.</summary>
    private sealed record LostEffect(ProbeRequestSpec Undo, string Gesture);

    private static string UndoKey(ProbeRequestSpec undo) => $"{undo.Method.Method} {undo.Route.Render()} {undo.Body?.RenderForPlan()}";

    // The same request, or one on the same route that writes every field the undo writes: the text of a description given back
    // covers "set it to null", but a name given back says nothing about a description.
    private static bool Covers(ProbeRequestSpec restore, ProbeRequestSpec undo) =>
        UndoKey(restore) == UndoKey(undo)
        || restore.Method == undo.Method
            && restore.Route.Render() == undo.Route.Render()
            && restore.Body?.ParseForPlan() is JsonObject written
            && undo.Body?.ParseForPlan() is JsonObject { Count: > 0 } wanted
            && wanted.All(field => written.ContainsKey(field.Key));

    /// <summary>
    /// Why a response leaves a doubt about what its request did, or <see langword="null"/>: no response at all, or a server
    /// error that the expectation does not name (a step that names it knows that answer).
    /// </summary>
    private static string? Doubt(ProbeRestResponse response, RestExpectation? expectation) =>
        response.Failure == RestFailure.Network ? "no response: timeout or network error"
        : response is { Failure: RestFailure.None, Status: >= 500 } && expectation?.AllStatuses().Contains(response.Status) != true
            ? $"server error {response.Status}"
        : null;

    /// <summary>
    /// Whether <c>sweep</c> finds what the request creates: a channel, a role, a command, an emoji or a sticker with a probe name.
    /// </summary>
    private static bool SweepCanFind(ProbeRequestSpec sent)
    {
        var kind =
            sent.Method != HttpMethod.Post
                ? null
                : sent.Route.Template switch
                {
                    "/guilds/{}/channels" => "channel",
                    "/guilds/{}/roles" => "role",
                    "/applications/{}/commands" or "/applications/{}/guilds/{}/commands" => "command",
                    "/guilds/{}/emojis" => "emoji",
                    "/applications/{}/emojis" => "application emoji",
                    "/guilds/{}/stickers" => "sticker",
                    _ => null,
                };
        if (kind is null)
        {
            return false;
        }

        // A sticker is named by a field of its form, the rest by their JSON body.
        var name = sent.Form?.Fields.FirstOrDefault(field => field.Key == "name").Value
            ?? (sent.Body?.ParseForPlan() as JsonObject)?["name"]?.ToString();
        return name is not null && SweepCommand.IsOfARun(kind, name);
    }

    /// <summary>The leftover of a setup creation whose ID never came back.</summary>
    private static LostEffect CreationCutShort(SetupResource resource, RunState state, string cause)
    {
        var sweepable = SweepCanFind(resource.Create);
        var what = $"the creation of the {resource.Kind} {resource.Reference.Label}";
        var name = sweepable ? $" (named probe-…-{state.RunId})" : string.Empty;
        var gesture = sweepable
            ? "run `sweep` to remove it"
            : $"`sweep` cannot find it: check by hand what POST {resource.Create.Route.Render()} created and delete it "
                + "(nothing to do if the run deleted that channel)";
        return new(resource.Cleanup, $"{what}{name} was cut short ({cause}) and may have succeeded: {gesture}");
    }

    /// <summary>The leftover of a request that may have changed something without the run knowing: what to check by hand.</summary>
    private static LostEffect CutShort(ProbeStep step, ProbeRequestSpec sent, ProbeRequestSpec undo, string cause, RunState state)
    {
        var gesture = SweepCanFind(sent)
            ? "run `sweep` to remove what it created (a channel, role, command, emoji or sticker with a probe name)"
            : $"`sweep` cannot find it: check by hand what \"{step.Title}\" did, and undo it "
                + $"({undo.Method.Method} {undo.Route.Render()}{CleanupBody(undo, state)})";
        return new(undo, $"step {step.Number} was cut short ({cause}) and may have taken effect: {gesture}");
    }

    /// <summary>The body of a restoring cleanup for the manual gesture, with its references resolved (they hold IDs only, never a secret).</summary>
    private static string CleanupBody(ProbeRequestSpec cleanup, RunState state)
    {
        if (cleanup.Body is not { } body)
        {
            return string.Empty;
        }

        var text = body.Render(reference => state.TryResolve(reference) ?? reference.Label);
        try
        {
            text = JsonNode.Parse(text)?.ToJsonString() ?? text; // the compact form the request will have
        }
        catch (System.Text.Json.JsonException)
        {
            // A body that is not JSON cannot come from ProbeJson; keep the rendered text.
        }

        return " with " + text;
    }

    private sealed record CleanupItem(string Label, ProbeRequestSpec Request, string ManualGesture, IReadOnlyList<ManualUndo> Undos);
}
