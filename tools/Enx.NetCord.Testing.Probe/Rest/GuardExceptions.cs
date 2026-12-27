using System.Collections.Immutable;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>What a named exception opens in the guards (ADR 0015, amendment 15F).</summary>
internal enum GuardExceptionKind
{
    /// <summary>A message of a temporary channel may mention <c>$Operator</c> and <c>$Second</c>.</summary>
    RealMentions,

    /// <summary>A direct message may be opened with the bot itself.</summary>
    SelfDirectMessage,

    /// <summary>A reply may notify the author it cites, when that author is the bot (amendment 15G).</summary>
    SelfReply,
}

/// <summary>The exception a step declares. The accounts are those of <see cref="GuardExceptionKind.RealMentions"/> only.</summary>
internal sealed record GuardExemption(GuardExceptionKind Kind, IReadOnlyList<Ref> Accounts);

/// <summary>The exception as the guard receives it, the accounts resolved to their IDs.</summary>
internal sealed record SendExemption(GuardExceptionKind Kind, IReadOnlySet<string> AccountIds);

/// <summary>One exception: a step of a scenario, and what it may do.</summary>
internal sealed record GuardExceptionEntry(string Scenario, string Step, GuardExceptionKind Kind);

/// <summary>
/// The closed list of the exceptions to the mention rule and to the guard of the accounts (ADR 0015, amendment 15F, section 1, and
/// amendment 15G, section 1). A step that declares an exception which is not here does not build. Adding an entry takes a new amendment; the file is reviewed line by
/// line, like <see cref="TargetPolicy"/>.
/// </summary>
internal static class GuardExceptions
{
    /// <summary>Every exception there is.</summary>
    public static ImmutableArray<GuardExceptionEntry> Table { get; } =
    [
        new("UR-003", "2.b", GuardExceptionKind.SelfDirectMessage),
        new("UR-163", "1", GuardExceptionKind.RealMentions),
        new("UR-163", "2", GuardExceptionKind.RealMentions),
        new("UR-163", "3.a", GuardExceptionKind.RealMentions),
        new("UR-163", "3.b", GuardExceptionKind.RealMentions),
        new("UR-153", "1.b", GuardExceptionKind.SelfReply),
        new("UR-153", "1.c", GuardExceptionKind.SelfReply),
        new("UR-161", "1", GuardExceptionKind.SelfReply),
        new("UR-161", "6.a", GuardExceptionKind.SelfReply),
        new("UR-161", "7.a", GuardExceptionKind.SelfReply),
    ];

    /// <summary>Whether the step of the scenario may declare this exception.</summary>
    public static bool Allows(string scenario, string step, GuardExceptionKind kind) => Table.Contains(new(scenario, step, kind));
}
