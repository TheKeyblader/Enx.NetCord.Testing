using System.Text.RegularExpressions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Architecture;

/// <summary>
/// ADR 0021, § 6: nothing runs on a timer, so every operation of the state resolves its guild or its channel through the two resolvers that
/// first apply what is due, and the archival of threads has one caller. A new operation that calls <c>GuildAccess</c> directly would show a
/// poll open after its expiry. Cross-cutting test: it covers no row of <c>docs/parity</c>. Limit: it only sees calls to these members; an
/// operation that reads <c>_guilds</c>, <c>_channels</c> or <c>_messages</c> directly, resolving nothing, passes it.
/// </summary>
public sealed partial class OperationResolverTests
{
    /// <summary>Who may call each guarded member. Adding a name is a decision to review: the operation would skip the deadline pass.</summary>
    private static readonly Dictionary<string, string[]> AllowedCallers = new(StringComparer.Ordinal)
    {
        ["_access.ResolveGuild"] = ["ResolveOperationGuildUnderLock", "ListCurrentUserGuilds"],
        ["_access.ResolveChannel"] = ["ResolveOperationChannelUnderLock"],
        ["ArchiveDueThreadsUnderLock"] = ["RunDeadlinesUnderLock"],
        ["StartAndEndDueScheduledEventsUnderLock"] = ["RunDeadlinesUnderLock"],
    };

    [GeneratedRegex(
        @"_access\s*\.\s*Resolve(?:Guild|Channel)(?=\()|(?<![\w.])(?:ArchiveDueThreads|StartAndEndDueScheduledEvents)UnderLock(?=\()"
    )]
    private static partial Regex GuardedCall();

    // A method declaration of the class: four spaces, an access modifier, and the first identifier that opens a parameter list.
    [GeneratedRegex(@"^    (?:private|internal|public)\b[^\r\n=]*?\b(?<name>\w+)\(", RegexOptions.Multiline)]
    private static partial Regex MethodDeclaration();

    [Fact]
    public void StateSources_GuardedResolvers_AreOnlyCalledThroughTheDeadlinePass()
    {
        var root = RestIsolationScanner.FindRepositoryRoot();
        var files = Directory.GetFiles(Path.Combine(root, "src", "Enx.NetCord.Testing", "State"), "FakeDiscordState*.cs");
        var found = new HashSet<string>(StringComparer.Ordinal);
        var violations = new List<string>();

        foreach (var file in files)
        {
            var code = RestIsolationScanner.Sanitize(File.ReadAllText(file));
            var declarations = MethodDeclaration().Matches(code);
            foreach (Match call in GuardedCall().Matches(code))
            {
                var method = declarations.LastOrDefault(declaration => declaration.Index <= call.Index);
                var name = method?.Groups["name"].Value ?? "?";

                // The declaration of the guarded method itself.
                if (name == call.Value)
                {
                    continue;
                }

                var guarded = call.Value.Replace(" ", string.Empty, StringComparison.Ordinal);
                found.Add(guarded);
                if (!AllowedCallers[guarded].Contains(name))
                {
                    violations.Add($"{Path.GetFileName(file)}: {name} calls {guarded}");
                }
            }
        }

        Assert.Empty(violations);
        Assert.Equal(AllowedCallers.Keys.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }
}
