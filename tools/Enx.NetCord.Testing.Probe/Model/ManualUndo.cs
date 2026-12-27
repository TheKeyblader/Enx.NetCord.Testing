namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// Something a human has to undo once a run stops, declared by a scenario. The tool shows the ones the run left (ADR 0015,
/// section 5: the summary): those of a gesture it asked and was not shown undone.
/// </summary>
/// <param name="Number">Its position in the declarations of the plan, from 1.</param>
/// <param name="Gesture">What the user has to do, in aliases only.</param>
/// <param name="First">Listed before the others: what harms most when it is forgotten.</param>
/// <param name="Prepared">Done by the user before the run: listed from its start.</param>
internal sealed record ManualUndo(int Number, string Gesture, bool First, bool Prepared);

/// <summary>What a step does to the list of what is to be undone by hand.</summary>
/// <param name="Leaves">Listed as soon as the instruction of the step shows: skipped or timed out, the gesture may have been made.</param>
/// <param name="Undoes">Removed once the gesture of the step is made, or once the request of the step matches.</param>
/// <param name="CleanupUndoes">Removed once the cleanup registered by the step succeeds.</param>
internal sealed record StepUndos(
    IReadOnlyList<ManualUndo> Leaves,
    IReadOnlyList<ManualUndo> Undoes,
    IReadOnlyList<ManualUndo> CleanupUndoes
);
