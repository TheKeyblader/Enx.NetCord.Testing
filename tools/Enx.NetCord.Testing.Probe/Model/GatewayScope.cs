namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// Checks, without any network, that every Gateway step is placed where the handle it uses exists: a step that observes a
/// handle that is not connected at that point of the plan is a plan error (ADR 0015 section 3), visible from <c>plan</c>.
/// </summary>
internal static class GatewayScope
{
    /// <summary>
    /// Walks the steps in order; throws <see cref="ScenarioException"/> on the first misplaced one. Returns the steps with the handle of
    /// every human step filled in (the one it names, or the only one connected there).
    /// </summary>
    public static IReadOnlyList<ProbeStep> Validate(IReadOnlyList<ProbeStep> steps)
    {
        var connected = new HashSet<GatewayHandle>();
        var everConnected = new HashSet<GatewayHandle>();
        var open = new HashSet<RawGatewayHandle>();
        var everOpened = new HashSet<RawGatewayHandle>();
        var resolved = new List<ProbeStep>(steps.Count);
        // The handles connected while each step ran, for a window opened at an earlier step.
        var connectedAt = new Dictionary<string, (ProbeStep Step, HashSet<GatewayHandle> Connected)>(StringComparer.Ordinal);

        foreach (var step in steps)
        {
            var kept = step;
            switch (step.Trigger)
            {
                case StepTrigger.Connect:
                    if (!everConnected.Add(step.Handle!))
                    {
                        throw new ScenarioException(
                            $"Step {step.Number}: the gateway '{step.Handle!.Label}' connects once; declare another handle for another pass."
                        );
                    }

                    connected.Add(step.Handle!);
                    break;
                case StepTrigger.Disconnect:
                    if (!connected.Remove(step.Handle!))
                    {
                        throw new ScenarioException(
                            $"Step {step.Number}: the gateway '{step.Handle!.Label}' is not connected at this point of the plan."
                        );
                    }

                    break;
                case StepTrigger.Raw:
                    ValidateExchange(step, open, everOpened);
                    break;
                case StepTrigger.Human when step.Human!.Completion is not EnterCompletion:
                    var human = step.Human;
                    var handle = human.Completion.Handle ?? (connected.Count == 1 ? connected.First() : null);
                    if (handle is null)
                    {
                        throw new ScenarioException(
                            $"Step {step.Number}: a human step reads its fact on a connected handle; {connected.Count} are connected here: name one with On(handle)."
                        );
                    }

                    if (!connected.Contains(handle))
                    {
                        throw new ScenarioException(
                            $"Step {step.Number} waits for a gesture on '{handle.Label}', which is not connected at this point of the plan."
                        );
                    }

                    kept = step with { Human = human with { Completion = human.Completion with { Handle = handle } } };
                    break;
            }

            if (step.Dispatches is { } dispatches && !connected.Contains(dispatches.Handle))
            {
                throw new ScenarioException(
                    $"Step {step.Number} expects dispatches on '{dispatches.Handle.Label}', which is not connected at this point of the plan."
                );
            }

            if (step.Dispatches is { Since: { } since } late)
            {
                if (!connectedAt.TryGetValue(since, out var origin))
                {
                    throw new ScenarioException(
                        $"Step {step.Number}: its window opens at step '{since}', which is not declared before it."
                    );
                }

                if (origin.Step.Trigger is StepTrigger.NotAutomated or StepTrigger.Connect or StepTrigger.Disconnect)
                {
                    throw new ScenarioException(
                        $"Step {step.Number}: a window cannot open at step '{since}', which does nothing to watch."
                    );
                }

                if (!origin.Connected.Contains(late.Handle))
                {
                    throw new ScenarioException(
                        $"Step {step.Number}: '{late.Handle.Label}' is not connected at step '{since}', where its window opens."
                    );
                }
            }

            connectedAt[step.Number] = (step, [.. connected]);
            resolved.Add(kept);
        }

        return resolved;
    }

    private static void ValidateExchange(ProbeStep step, HashSet<RawGatewayHandle> open, HashSet<RawGatewayHandle> everOpened)
    {
        var handle = step.Exchange!.Handle;
        foreach (var action in step.Exchange.Actions)
        {
            switch (action)
            {
                case RawAction.Open:
                    if (open.Contains(handle))
                    {
                        throw new ScenarioException($"Step {step.Number}: the raw connection '{handle.Label}' is already open.");
                    }

                    open.Add(handle);
                    everOpened.Add(handle);
                    break;
                case RawAction.Abort or RawAction.CloseClient:
                    RequireOpen(step, handle, open);
                    open.Remove(handle);
                    break;
                case RawAction.Expect { Expectation.Kind: FrameKind.Close }:
                    RequireOpen(step, handle, open);
                    open.Remove(handle);
                    break;
                case RawAction.Send send:
                    RequireOpen(step, handle, open);
                    foreach (var seq in Seqs(send.Frame))
                    {
                        if (!everOpened.Contains(seq.Handle))
                        {
                            throw new ScenarioException(
                                $"Step {step.Number}: the seq of '{seq.Handle.Label}' is read before that connection was opened."
                            );
                        }
                    }

                    break;
                default:
                    RequireOpen(step, handle, open);
                    break;
            }
        }
    }

    private static IEnumerable<SeqSpec.LastSeq> Seqs(RawFrame frame) =>
        frame switch
        {
            ResumeFrame { Seq: SeqSpec.LastSeq last } resume when !resume.Omitted.Contains("seq") => [last],
            HeartbeatFrame { Seq: SeqSpec.LastSeq last } => [last],
            _ => [],
        };

    private static void RequireOpen(ProbeStep step, RawGatewayHandle handle, HashSet<RawGatewayHandle> open)
    {
        if (!open.Contains(handle))
        {
            throw new ScenarioException(
                $"Step {step.Number}: the raw connection '{handle.Label}' is not open at this point of the exchange (Open it first)."
            );
        }
    }
}
