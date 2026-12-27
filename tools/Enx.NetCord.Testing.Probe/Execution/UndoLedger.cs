using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>
/// What a run leaves for the user to undo by hand. An entry is listed as soon as its gesture may be made (before the instruction
/// shows) and removed only by a confirmed undoing: in doubt it stays. The memory of the list is updated first, then the journal,
/// so that a journal that fails keeps the console list right; each change is a <c>by_hand</c> entry, from which <c>report</c>
/// rebuilds the list of a killed run.
/// </summary>
internal sealed class UndoLedger(ProbePlan plan, IJournal journal)
{
    private readonly HashSet<ManualUndo> _listed = new();

    /// <summary>The listed entries, the first ones on top.</summary>
    public IReadOnlyList<UndoEntry> Pending => [.. plan.Undos.Where(_listed.Contains).Select(u => new UndoEntry(u.Gesture, u.First))];

    private List<ManualUndo> _prepared = [];

    /// <summary>
    /// Lists what undoes the preparation of the run, in memory only: before anything that can fail, so that the list survives
    /// a journal that takes nothing. <see cref="JournalPreparation"/> writes the entries.
    /// </summary>
    public void Start() => _prepared = [.. plan.Undos.Where(u => u.Prepared && _listed.Add(u))];

    /// <summary>Writes the entries of what <see cref="Start"/> listed.</summary>
    public void JournalPreparation() => Write(_prepared, pending: true);

    /// <summary>The instruction of a step is about to show.</summary>
    public void Asked(ProbeStep step) => Set(step.Undos?.Leaves ?? [], pending: true);

    /// <summary>A step showed its entries undone.</summary>
    public void Undone(ProbeStep step) => Set(step.Undos?.Undoes ?? [], pending: false);

    /// <summary>A cleanup undid these.</summary>
    public void Undone(IReadOnlyList<ManualUndo> undos) => Set(undos, pending: false);

    private void Set(IEnumerable<ManualUndo> undos, bool pending) =>
        Write([.. undos.Where(u => pending ? _listed.Add(u) : _listed.Remove(u))], pending);

    private void Write(List<ManualUndo> changed, bool pending)
    {
        foreach (var undo in changed)
        {
            journal.Write(
                UndoList.Kind,
                null,
                new JsonObject
                {
                    ["item"] = undo.Number,
                    ["gesture"] = undo.Gesture,
                    ["first"] = undo.First,
                    ["state"] = pending ? "pending" : "undone",
                }
            );
        }
    }
}
