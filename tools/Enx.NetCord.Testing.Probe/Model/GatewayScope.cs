namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// Checks, without any network, that every Gateway step is placed where the handle it uses exists: a step that observes a
/// handle that is not connected at that point of the plan is a plan error (ADR 0015 section 3), visible from <c>plan</c>.
/// </summary>
internal static class GatewayScope
{
    /// <summary>Walks the steps in order; throws <see cref="ScenarioException"/> on the first misplaced one.</summary>
    public static void Validate(IReadOnlyList<ProbeStep> steps)
    {
        var connected = new HashSet<GatewayHandle>();
        var everConnected = new HashSet<GatewayHandle>();
        var open = new HashSet<RawGatewayHandle>();
        var everOpened = new HashSet<RawGatewayHandle>();

        foreach (var step in steps)
        {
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
            }

            if (step.Dispatches is { } dispatches && !connected.Contains(dispatches.Handle))
            {
                throw new ScenarioException(
                    $"Step {step.Number} expects dispatches on '{dispatches.Handle.Label}', which is not connected at this point of the plan."
                );
            }
        }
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
            ResumeFrame { Seq: SeqSpec.LastSeq last } => [last],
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
