using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class MemoryJournalTests
{
    [Fact(Timeout = 30_000)]
    public async Task Entries_ReadWhileAnotherThreadWrites_AreWholeLines()
    {
        var journal = new MemoryJournal();
        var writer = Task.Run(
            () =>
            {
                for (var i = 0; i < 2_000; i++)
                {
                    journal.Writer.Write("observation", null, new JsonObject { ["value"] = new string('x', i % 300) });
                }
            },
            TestContext.Current.CancellationToken);

        // Each read parses every line it gets: a line cut in half, or a buffer changed under the read, throws.
        while (!writer.IsCompleted)
        {
            _ = journal.Entries.Count;
        }

        await writer;
        Assert.Equal(2_000, journal.Entries.Count);
    }
}
