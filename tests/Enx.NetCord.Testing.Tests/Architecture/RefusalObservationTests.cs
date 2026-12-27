using System.Text.RegularExpressions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Architecture;

/// <summary>
/// ADR 0007, amendment 07B, § 5: the refused initial responses kept with an interaction are an observation of the test. No handler of
/// <c>Rest/</c> and no part of the Gateway reads them: only the snapshot of <c>Interactions/</c> does. <c>Rest/</c> writes them through
/// <c>RecordInteractionCallbackRefusal</c>, which <see cref="RestIsolationTests"/> allows, and never names the list or its records. The same goes for
/// the handler exceptions (ADR 0009, amendment 09D), which <c>Gateway/</c> writes through <c>RecordInteractionHandlerFault</c>.
/// </summary>
public sealed partial class RefusalObservationTests
{
    [Theory]
    [Parity("rule:rejected-callbacks")]
    [InlineData("Rest")]
    [InlineData("Gateway")]
    public void Sources_OutsideTheSnapshot_NeverReadTheRefusals(string folder)
    {
        var root = RestIsolationScanner.FindRepositoryRoot();
        var directory = Path.Combine(root, "src", "Enx.NetCord.Testing", folder);
        if (!Directory.Exists(directory))
        {
            // The Gateway folder may not exist yet on every branch; Rest always does (asserted below).
            Assert.NotEqual("Rest", folder);
            return;
        }

        var readers = new List<string>();
        var files = Directory
            .EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
            .ToList();
        Assert.NotEmpty(files);
        foreach (var path in files)
        {
            // Comments and strings are blanked: a doc comment may name the list.
            var source = RestIsolationScanner.Sanitize(File.ReadAllText(path));
            foreach (Match match in RefusalReads().Matches(source))
            {
                readers.Add($"{Path.GetRelativePath(root, path)}: {match.Value}");
            }
        }

        Assert.True(
            readers.Count == 0,
            "Only the interaction snapshot reads the kept refusals and handler exceptions:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, readers)
        );
    }

    [GeneratedRegex(@"\b(RefusedAttempts|InteractionCallbackRefusalRecord|HandlerFaults|InteractionHandlerFault|GetInteractionOutcome)\b")]
    private static partial Regex RefusalReads();
}
