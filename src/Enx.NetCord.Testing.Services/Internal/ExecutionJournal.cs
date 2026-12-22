using System.Runtime.ExceptionServices;
using NetCord.Services;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>How the execution of a received event ended (ADR 0008, amendment 08B).</summary>
internal abstract record ExecutionOutcome
{
    private ExecutionOutcome()
    {
    }

    /// <summary>The service ran: a success or an <see cref="IFailResult"/>, never an <see cref="IExceptionResult"/>.</summary>
    /// <param name="Execution">NetCord's result.</param>
    public sealed record Completed(IExecutionResult Execution) : ExecutionOutcome;

    /// <summary>The bot's code threw; the test gets the exception when it reads the outcome.</summary>
    /// <param name="Exception">The exception with its stack.</param>
    public sealed record Threw(ExceptionDispatchInfo Exception) : ExecutionOutcome;

    /// <summary>The message is not a command: the service did not run.</summary>
    /// <param name="Reason">Why, as the end of a sentence.</param>
    /// <param name="ContentMissing">Whether the prefix was looked for in an empty content, which the missing <c>MessageContent</c> intent may explain.</param>
    public sealed record Ignored(string Reason, bool ContentMissing) : ExecutionOutcome;
}

/// <summary>
/// The executions the gateway handlers of a harness started, by the ID of the message or of the interaction. An execution is entered by the first
/// instruction of the handler, before any suspension: it is there when the Gateway is idle, completed or still running
/// (<c>services.md</c>, « Courses »).
/// </summary>
/// <remarks>The lock is a leaf: nothing is called under it, and an execution is completed outside it.</remarks>
internal sealed class ExecutionJournal
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ulong, TaskCompletionSource<ExecutionOutcome>> _executions = [];

    /// <summary>Enters a running execution.</summary>
    /// <param name="id">The ID of the message or of the interaction.</param>
    /// <returns>The source the handler completes with the outcome, or <see langword="null"/> when the event was already received (replayed after a RESUME).</returns>
    public TaskCompletionSource<ExecutionOutcome>? TryBegin(ulong id)
    {
        var execution = new TaskCompletionSource<ExecutionOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            return _executions.TryAdd(id, execution) ? execution : null;
        }
    }

    /// <summary>Finds an execution.</summary>
    /// <param name="id">The ID of the message or of the interaction.</param>
    /// <returns>The task of its outcome, which never faults, or <see langword="null"/> when the event was not received.</returns>
    public Task<ExecutionOutcome>? Find(ulong id)
    {
        lock (_gate)
        {
            return _executions.TryGetValue(id, out var execution) ? execution.Task : null;
        }
    }

    /// <summary>Forgets an execution whose outcome was read.</summary>
    /// <param name="id">The ID of the message or of the interaction.</param>
    public void Remove(ulong id)
    {
        lock (_gate)
        {
            _executions.Remove(id);
        }
    }
}
