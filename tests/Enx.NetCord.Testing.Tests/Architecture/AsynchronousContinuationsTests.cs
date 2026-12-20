using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Architecture;

/// <summary>
/// ADR 0007, amendment 07C: the signals of the fake are completed under a lock (the state's, the journal's), and the fake's disposal or the
/// test's cancellation completes relays; none of them may run the code of a waiter. Every <see cref="TaskCompletionSource"/> created in
/// <c>src/</c> is therefore created with <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>: the option is the invariant, and the
/// type system does not enforce it.
/// </summary>
/// <remarks>
/// A text scan, comments and strings blanked, as <see cref="RestIsolationTests"/>. A creation is <c>new TaskCompletionSource(…)</c> (generic or
/// not), or a target-typed <c>new(…)</c> assigned to, initializing or returned by the expression body of a member the same file declares as a
/// <c>TaskCompletionSource</c> (field, local, property, method). A target-typed <c>new(…)</c> after <c>return</c> or passed as an argument is
/// not seen: write those creations explicitly.
/// </remarks>
public sealed partial class AsynchronousContinuationsTests
{
    private const string Option = "RunContinuationsAsynchronously";

    [Fact]
    [Parity("harness:interaction-result")]
    public void Sources_EveryTaskCompletionSource_RunsItsContinuationsAsynchronously()
    {
        var root = RestIsolationScanner.FindRepositoryRoot();
        var src = Path.Combine(root, "src");
        var files = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(src, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => segment is "bin" or "obj"))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(files);

        var creations = new List<Creation>();
        foreach (var path in files)
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            creations.AddRange(Scan(relative, File.ReadAllText(path, Encoding.UTF8)));
        }

        // The scan sees the creations amendment 07C is about: the state's signal and the relay of a wait.
        Assert.Contains(creations, c => c.File.EndsWith("State/FakeDiscordState.Interactions.cs", StringComparison.Ordinal));
        Assert.Contains(creations, c => c.File.EndsWith("Interactions/FakeDiscordInteractions.cs", StringComparison.Ordinal));

        var violations = creations.Where(c => !c.HasOption).Select(c => $"{c.File}:{c.Line}: {c.Text}").ToList();
        Assert.True(
            violations.Count == 0,
            $"Every TaskCompletionSource of src/ is created with TaskCreationOptions.{Option} (ADR 0007, amendment 07C):"
                + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("var t = new TaskCompletionSource();")]
    [InlineData("var t = new TaskCompletionSource<int>(TaskCreationOptions.None);")]
    [InlineData("var t = new System.Threading.Tasks.TaskCompletionSource<Dictionary<int, string>>(state);")]
    [InlineData("private TaskCompletionSource _t = new();")]
    [InlineData("private TaskCompletionSource<int>? _t; void M() { _t ??= new(); }")]
    [InlineData("TaskCompletionSource<int> pending; pending = new(TaskCreationOptions.AttachedToParent);")]
    [InlineData("private static TaskCompletionSource Make() => new(state);")]
    [InlineData("private TaskCompletionSource Current => new();")]
    public void Scan_CreationWithoutTheOption_IsReported(string source)
    {
        var creation = Assert.Single(Scan("Sample.cs", source));

        Assert.False(creation.HasOption);
    }

    [Theory]
    [InlineData("var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);")]
    [InlineData("var t = new TaskCompletionSource<int>(state, TaskCreationOptions.RunContinuationsAsynchronously | TaskCreationOptions.AttachedToParent);")]
    [InlineData("private readonly TaskCompletionSource _t = new(TaskCreationOptions.RunContinuationsAsynchronously);")]
    [InlineData("TaskCompletionSource<int> pending; pending = new(TaskCreationOptions.RunContinuationsAsynchronously);")]
    [InlineData("private static TaskCompletionSource Make() => new(TaskCreationOptions.RunContinuationsAsynchronously);")]
    public void Scan_CreationWithTheOption_IsAccepted(string source)
    {
        var creation = Assert.Single(Scan("Sample.cs", source));

        Assert.True(creation.HasOption);
    }

    [Theory]
    [InlineData("// var t = new TaskCompletionSource();")]
    [InlineData("var text = \"new TaskCompletionSource()\";")]
    [InlineData("var relay = (TaskCompletionSource)state!; relay.TrySetResult();")]
    [InlineData("TaskCompletionSource<int> pending; var other = new();")]
    [InlineData("var source = new ValueTaskCompletionSource();")]
    public void Scan_NoCreationOfATaskCompletionSource_ReportsNothing(string source)
        => Assert.Empty(Scan("Sample.cs", source));

    private static List<Creation> Scan(string file, string source)
    {
        var code = RestIsolationScanner.Sanitize(source);
        var declared = Declarations().Matches(code).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
        var creations = new List<Creation>();
        foreach (Match match in Explicit().Matches(code))
        {
            creations.Add(Read(file, code, match.Index, match.Index + match.Length - 1));
        }

        foreach (Match match in TargetTyped().Matches(code))
        {
            if (declared.Contains(match.Groups["name"].Value))
            {
                creations.Add(Read(file, code, match.Groups["new"].Index, match.Index + match.Length - 1));
            }
        }

        return creations;
    }

    // From the start of the creation to the parenthesis that closes its arguments (strings and comments are already blank).
    private static Creation Read(string file, string code, int start, int openParenthesis)
    {
        var depth = 0;
        var end = openParenthesis;
        for (; end < code.Length; end++)
        {
            depth += code[end] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                break;
            }
        }

        var arguments = code[openParenthesis..Math.Min(end + 1, code.Length)];
        var line = 1 + code.AsSpan(0, start).Count('\n');
        var text = Regex.Replace(code[start..Math.Min(end + 1, code.Length)], @"\s+", " ");
        return new Creation(file, line, text, Regex.IsMatch(arguments, $@"\b{Option}\b"));
    }

    private sealed record Creation(string File, int Line, string Text, bool HasOption);

    // A member, local or parameter typed TaskCompletionSource (generic or not, nullable or not).
    [GeneratedRegex(@"\bTaskCompletionSource\b(?:<[^;{}()=]*>)?\??\s+(?<name>@?\w+)")]
    private static partial Regex Declarations();

    [GeneratedRegex(@"\bnew\s+(?:global::)?(?:System\.Threading\.Tasks\.)?TaskCompletionSource\b(?:<[^;{}()=]*>)?\s*\(")]
    private static partial Regex Explicit();

    // name = new(…), name ??= new(…), Name => new(…), Name(…) => new(…).
    [GeneratedRegex(@"(?<name>@?\b\w+)\s*(?:\([^()]*\))?\s*(?:=|\?\?=|=>)\s*(?<new>\bnew)\s*\(")]
    private static partial Regex TargetTyped();
}
