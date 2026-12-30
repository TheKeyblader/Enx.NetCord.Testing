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
/// not), or a target-typed <c>new(…)</c> assigned to, initializing or returned by the expression body of a member declared as a
/// <c>TaskCompletionSource</c> (field, local, property, method) by the same type in any file of <c>src/</c> (the declarations are gathered
/// first, keyed by their innermost enclosing type: a partial class may declare a field in one file and create it in another, and a member of
/// another type with the same name is not confused with it). A target-typed <c>new(…)</c> after <c>return</c>, passed as an argument
/// or in a branch of a conditional expression (<c>_t = ready ? new() : null</c>) is not seen: write those creations explicitly.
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
        var files = Directory
            .EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
                !Path.GetRelativePath(src, path)
                    .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(segment => segment is "bin" or "obj")
            )
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(files);

        var sources = files
            .Select(path =>
                (
                    File: Path.GetRelativePath(root, path).Replace('\\', '/'),
                    Code: RestIsolationScanner.Sanitize(File.ReadAllText(path, Encoding.UTF8))
                )
            )
            .ToList();
        var declared = DeclaredNames(sources.Select(s => s.Code));
        var creations = sources.SelectMany(s => Scan(s.File, s.Code, declared)).ToList();

        // The scan sees the known creations: the state's signal and the relay of a wait (amendment 07C), the journal's signal, the virtual
        // delay of the pipeline, the pending receive of the fake WebSocket and the waiter of a Gateway flush.
        foreach (
            var expected in new[]
            {
                "State/FakeDiscordState.Interactions.cs",
                "State/FakeDiscordState.ChannelMessages.cs",
                "Recording/SignalWait.cs",
                "Rest/RestJournal.cs",
                "Rest/RestPipeline.cs",
                "Gateway/FakeWebSocketConnection.cs",
                "Gateway/FakeGatewayServer.cs",
            }
        )
        {
            Assert.Contains(creations, c => c.File.EndsWith(expected, StringComparison.Ordinal));
        }

        var violations = creations.Where(c => !c.HasOption).Select(c => $"{c.File}:{c.Line}: {c.Text}").ToList();
        Assert.True(
            violations.Count == 0,
            $"Every TaskCompletionSource of src/ is created with TaskCreationOptions.{Option} (ADR 0007, amendment 07C):"
                + Environment.NewLine
                + string.Join(Environment.NewLine, violations)
        );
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
    [InlineData(
        "var t = new TaskCompletionSource<int>(state, TaskCreationOptions.RunContinuationsAsynchronously | TaskCreationOptions.AttachedToParent);"
    )]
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
    public void Scan_NoCreationOfATaskCompletionSource_ReportsNothing(string source) => Assert.Empty(Scan("Sample.cs", source));

    [Fact]
    public void Scan_FieldDeclaredInAnotherFileOfAPartialClass_IsReported()
    {
        var declaring = RestIsolationScanner.Sanitize("partial class State { private TaskCompletionSource _signal = Make(); }");
        var creating = RestIsolationScanner.Sanitize("partial class State { void Reset() { _signal = new(); } }");

        var creation = Assert.Single(Scan("Creating.cs", creating, DeclaredNames([declaring, creating])));

        Assert.False(creation.HasOption);
    }

    [Fact]
    public void Scan_SameNameDeclaredAsTaskCompletionSourceInAnotherType_ReportsNothing()
    {
        var journal = RestIsolationScanner.Sanitize("sealed class Journal { private TaskCompletionSource _attached = Make(); }");
        var recording = RestIsolationScanner.Sanitize(
            "sealed class Recording { private readonly Dictionary<int, int> _attached = new(comparer); }"
        );

        Assert.Empty(Scan("Recording.cs", recording, DeclaredNames([journal, recording])));
    }

    // One file alone: its own declarations.
    private static List<Creation> Scan(string file, string source)
    {
        var code = RestIsolationScanner.Sanitize(source);
        return Scan(file, code, DeclaredNames([code]));
    }

    // "Type.name" for the members, locals and parameters declared as TaskCompletionSource in these sanitized sources, keyed by the innermost
    // enclosing type: the parts of a partial type share their declarations, two types never do.
    private static HashSet<string> DeclaredNames(IEnumerable<string> codes)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            var owners = Owners(code);
            foreach (Match match in Declarations().Matches(code))
            {
                declared.Add($"{owners[match.Index]}.{match.Groups["name"].Value}");
            }
        }

        return declared;
    }

    private static List<Creation> Scan(string file, string code, IReadOnlySet<string> declared)
    {
        var creations = new List<Creation>();
        foreach (Match match in Explicit().Matches(code))
        {
            creations.Add(Read(file, code, match.Index, match.Index + match.Length - 1));
        }

        var owners = Owners(code);
        foreach (Match match in TargetTyped().Matches(code))
        {
            if (declared.Contains($"{owners[match.Index]}.{match.Groups["name"].Value}"))
            {
                creations.Add(Read(file, code, match.Groups["new"].Index, match.Index + match.Length - 1));
            }
        }

        return creations;
    }

    // The innermost type declared around each position of a sanitized source (empty outside any type): a type's name applies to the next
    // brace, unless a semicolon comes first (a record without body). A type is known by its simple name: two nested types with the same name
    // under two different types would share their declarations, an error on the cautious side (more creations checked, never fewer).
    private static string[] Owners(string code)
    {
        var starts = TypeDeclarations().Matches(code).ToDictionary(m => m.Index, m => m.Groups["name"].Value);
        var owners = new string[code.Length + 1];
        var scopes = new Stack<string>();
        string? pending = null;
        for (var i = 0; i < code.Length; i++)
        {
            if (starts.TryGetValue(i, out var name))
            {
                pending = name;
            }

            switch (code[i])
            {
                case '{':
                    scopes.Push(pending ?? (scopes.Count > 0 ? scopes.Peek() : string.Empty));
                    pending = null;
                    break;

                case '}' when scopes.Count > 0:
                    scopes.Pop();
                    break;

                case ';':
                    pending = null;
                    break;
            }

            owners[i] = scopes.Count > 0 ? scopes.Peek() : string.Empty;
        }

        owners[code.Length] = scopes.Count > 0 ? scopes.Peek() : string.Empty;
        return owners;
    }

    // From the start of the creation to the parenthesis that closes its arguments (strings and comments are already blank).
    private static Creation Read(string file, string code, int start, int openParenthesis)
    {
        var depth = 0;
        var end = openParenthesis;
        for (; end < code.Length; end++)
        {
            depth += code[end] switch
            {
                '(' => 1,
                ')' => -1,
                _ => 0,
            };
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

    // class X, struct X, record X, record struct X, interface X; not the constraint "where T : class".
    [GeneratedRegex(@"\b(?:class|struct|record|interface)\s+(?!(?:class|struct|where)\b)(?<name>\w+)")]
    private static partial Regex TypeDeclarations();

    [GeneratedRegex(@"\bnew\s+(?:global::)?(?:System\.Threading\.Tasks\.)?TaskCompletionSource\b(?:<[^;{}()=]*>)?\s*\(")]
    private static partial Regex Explicit();

    // name = new(…), name ??= new(…), Name => new(…), Name(…) => new(…).
    [GeneratedRegex(@"(?<name>@?\b\w+)\s*(?:\([^()]*\))?\s*(?:=|\?\?=|=>)\s*(?<new>\bnew)\s*\(")]
    private static partial Regex TargetTyped();
}
