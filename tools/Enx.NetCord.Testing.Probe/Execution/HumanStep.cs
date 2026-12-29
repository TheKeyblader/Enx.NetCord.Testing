using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>How a human step ended.</summary>
/// <param name="Done">True when the awaited fact (or Enter) came.</param>
/// <param name="Reason">Why the step is inconclusive otherwise.</param>
/// <param name="Frame">The dispatch that ended it, when a dispatch did.</param>
internal sealed record HumanResult(bool Done, string? Reason, CapturedFrame? Frame);

/// <summary>
/// Shows the instruction of a human step and waits for what ends it (ADR 0015 section 4): the awaited dispatch of the right account on a
/// connected handle, or Enter. The user can skip the step; Ctrl+C cancels the run, whose cleanup still runs. Every wait is bounded by the
/// delay of the step, on the clock of the run.
/// </summary>
internal sealed class HumanStepRunner(
    IJournal journal,
    GatewaySession? gateway,
    ProbeConfiguration configuration,
    TimeProvider time,
    Action<string> say,
    IProbeConsole? input
)
{
    private const string Skip = "skip";

    /// <summary>
    /// Runs one human step. <paramref name="mark"/> is the position of the capture before the instruction was shown;
    /// <paramref name="asking"/> runs just before the instruction, when the step is really asked.
    /// </summary>
    public async Task<HumanResult> RunAsync(
        ProbeStep step,
        CaptureMark? mark,
        RunState state,
        Action asking,
        CancellationToken cancellationToken
    )
    {
        var human = step.Human!;
        var completion = human.Completion;
        var capture = completion.Handle is { } handle ? gateway?.CaptureOf(handle) : null;
        if (completion is not EnterCompletion && (capture is null || mark is null))
        {
            var why = gateway is null
                ? "this run has no Gateway transport"
                : $"the gateway '{completion.Handle!.Label}' is not connected: the step that connects it failed or was not selected";
            return new HumanResult(false, why, null);
        }

        // A gesture that names something without a value cannot be told apart from another one, nor be shown: it is not asked. Nor
        // is one whose step declares it needs a value: the gesture would mean something else.
        var needed = human.Instruction.References.Concat(completion.References()).Concat(step.Needs ?? []);
        if (needed.FirstOrDefault(r => state.TryResolve(r) is null) is { } missing)
        {
            return new HumanResult(false, $"not asked: {missing.Label} has no value (its step, setup or key is missing)", null);
        }

        var instruction = human.Instruction.Render(state.Name);
        // A line typed before the instruction shows answers nothing that was asked.
        input?.DiscardTypedLines();
        var started = time.GetTimestamp();
        // From here the gesture may be made: what it leaves is listed even if the run stops at this very line.
        asking();
        say($"ACTION ({completion.Actor} account): {instruction}");
        say(
            completion is EnterCompletion
                ? "  press Enter when it is done (skip + Enter skips this step, Ctrl+C stops the run)"
                : $"  waiting for it, {GatewayRuntime.Seconds(human.Timeout)} s at the most (skip + Enter skips this step, Ctrl+C stops the run)"
        );

        CapturedFrame? found = null;
        var read = 0;
        bool Seen()
        {
            gateway!.Runtime.ThrowIfFailed();
            var frames = capture!.FramesSince(mark!.Value);
            for (; read < frames.Count && found is null; read++)
            {
                var frame = frames[read];
                if (frame.Dropped || !Matches(completion, frame, state))
                {
                    continue;
                }

                if (!IsActor(completion, frame.Frame.Data, state))
                {
                    Write("ignored", "a gesture of an account that is not the one asked for", frame.JournalSeq);
                }
                else if (
                    completion.Channel is { } channel
                    && (frame.Frame.Data as JsonObject)?["channel_id"]?.ToString() != state.TryResolve(channel)
                )
                {
                    Write("ignored", "a gesture made in another channel", frame.JournalSeq);
                    // Never the label of a capture, which the user cannot find, nor the ID of the channel used.
                    var there = state.KnownName(channel) is { } name ? $"in {name}" : "where the instruction says";
                    say($"  that was in another channel: do it {there}");
                }
                else
                {
                    found = frame;
                }
            }

            return found is not null;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<bool> fact =
            completion is EnterCompletion
                ? ElapsedAsync(human.Timeout, stop.Token)
                : capture!.WaitUntilAsync(Seen, human.Timeout, stop.Token);
        try
        {
            var line = input?.WaitLineAsync(stop.Token);
            while (true)
            {
                await Task.WhenAny(line is null ? [fact] : new Task[] { fact, line }).ConfigureAwait(false);

                // The fact wins over a line that came at the same time.
                if (fact.IsCompleted)
                {
                    if (await fact.ConfigureAwait(false))
                    {
                        Write("done", null, found!.JournalSeq);
                        return new HumanResult(true, null, found);
                    }

                    return Failed("timeout", $"nothing came within {GatewayRuntime.Seconds(human.Timeout)} s");
                }

                var text = (await line!.ConfigureAwait(false))?.Trim();
                if (text is null)
                {
                    if (completion is EnterCompletion)
                    {
                        return Failed("input-ended", "the input ended before Enter");
                    }

                    line = null;
                    continue;
                }

                if (text.Equals(Skip, StringComparison.OrdinalIgnoreCase))
                {
                    return Failed("skipped", "skipped by the user");
                }

                if (completion is EnterCompletion && text.Length == 0)
                {
                    Write("done", null, 0);
                    return new HumanResult(true, null, null);
                }

                say($"  still waiting: {(completion is EnterCompletion ? "press Enter" : "do the gesture")}, or type {Skip} + Enter");
                line = input!.WaitLineAsync(stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
            Write("interrupted", "interrupted by the user", 0);
            throw;
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await ((Task)fact).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        HumanResult Failed(string outcome, string reason)
        {
            Write(outcome, reason, 0);
            return new HumanResult(false, reason, null);
        }

        void Write(string outcome, string? reason, long evidence) =>
            journal.Write(
                "human",
                step.Number,
                new JsonObject
                {
                    ["handle"] = completion.Handle?.Label,
                    ["actor"] = completion.Actor.ToString(),
                    ["instruction"] = instruction,
                    ["completion"] = completion.Describe(),
                    ["outcome"] = outcome,
                    ["reason"] = reason,
                    ["waited_ms"] = (long)time.GetElapsedTime(started).TotalMilliseconds,
                    ["evidence"] = evidence == 0 ? new JsonArray() : new JsonArray(JsonValue.Create(evidence)),
                }
            );
    }

    private async Task<bool> ElapsedAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        await Task.Delay(duration, time, cancellationToken).ConfigureAwait(false);
        return false;
    }

    private static bool Matches(HumanCompletion completion, CapturedFrame frame, RunState state) =>
        completion switch
        {
            EventCompletion e => frame.Frame.Op == 0 && DispatchEvaluator.Matches(e.Matcher, frame, state.TryResolve),
            InteractionCompletion i => IsInteraction(i, frame.Frame, state),
            _ => false,
        };

    private static bool IsInteraction(InteractionCompletion wanted, GatewayFrame frame, RunState state)
    {
        if (
            frame is not { Op: 0, Type: "INTERACTION_CREATE", Data: JsonObject data }
            || data["type"]?.ToString() != ((int)wanted.Kind).ToString(CultureInfo.InvariantCulture)
        )
        {
            return false;
        }

        var details = data["data"] as JsonObject;
        return wanted.CommandRef is { } command
            ? details?["id"]?.ToString() == state.TryResolve(command)
            : details?["custom_id"]?.ToString() == wanted.CustomId;
    }

    // A dispatch that names no account (GUILD_DELETE) has nobody to attribute the gesture to: it counts. An interaction always has
    // an author, and its token is used: without one it is refused.
    private bool IsActor(HumanCompletion completion, JsonNode? data, RunState state)
    {
        var id = ActorOf(data);
        if (completion is EventCompletion { OnTheBot: true })
        {
            return id is not null && id == state.BotId;
        }

        if (completion is EventCompletion { Subject: { } subject })
        {
            return id is not null && id == state.TryResolve(subject) && configuration.ConfiguredUsers.Contains(id);
        }

        return id is null ? completion is not InteractionCompletion : id == configuration.Get("Users:" + completion.Actor);
    }

    private static string? ActorOf(JsonNode? data) =>
        data is JsonObject d
            ? ((d["member"] as JsonObject)?["user"] as JsonObject)?["id"]?.ToString()
                ?? (d["user"] as JsonObject)?["id"]?.ToString()
                ?? (d["author"] as JsonObject)?["id"]?.ToString()
                ?? d["user_id"]?.ToString()
            : null;
}
