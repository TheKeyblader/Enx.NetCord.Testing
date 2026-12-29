using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>Whose gesture ends a human step: nobody else's counts (ADR 0015 section 4).</summary>
internal enum HumanActor
{
    /// <summary><c>Users:Operator</c> (default).</summary>
    Operator,

    /// <summary><c>Users:Second</c>, when the instruction says so.</summary>
    Second,
}

/// <summary>
/// The instruction of a human step: literal English and <see cref="Ref"/> holes, rendered by label in the plan and by the name of the
/// resource at run time. There is no overload for <see cref="SecretRef"/> or for a string: neither a token nor an ID can be written in it.
/// </summary>
[InterpolatedStringHandler]
internal sealed partial class ProbeText
{
    private readonly List<(string? Text, Ref? Reference)> _parts = new();

    /// <summary>Creates the handler (called by the compiler).</summary>
    public ProbeText(int literalLength, int formattedCount) { }

    /// <summary>Appends literal text (called by the compiler).</summary>
    public void AppendLiteral(string value)
    {
        if (LongDigits().IsMatch(value))
        {
            throw new ScenarioException("An instruction has a literal ID (15 digits or more): use a Ref.");
        }

        _parts.Add((value, null));
    }

    /// <summary>Appends a reference (called by the compiler).</summary>
    public void AppendFormatted(Ref value) => _parts.Add((null, value));

    /// <summary>The references the instruction uses.</summary>
    public IEnumerable<Ref> References => _parts.Where(p => p.Reference is not null).Select(p => p.Reference!);

    /// <summary>The text with every reference rendered by <paramref name="name"/>.</summary>
    public string Render(Func<Ref, string> name)
    {
        var builder = new StringBuilder();
        foreach (var (text, reference) in _parts)
        {
            builder.Append(reference is null ? text : name(reference));
        }

        return builder.ToString();
    }

    /// <summary>The text as the plan shows it.</summary>
    public string RenderForPlan() => Render(reference => reference.Label);

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LongDigits();
}

/// <summary>
/// The observable fact that ends a human step. <c>On(handle)</c> and <c>By(actor)</c> keep the derived type, so that what is specific to a
/// kind of completion stays reachable after them.
/// </summary>
internal abstract record HumanCompletion
{
    /// <summary>The connected handle the fact is read on; <see langword="null"/> for the only one connected at that point of the plan.</summary>
    public GatewayHandle? Handle { get; init; }

    /// <summary>Whose gesture counts.</summary>
    public HumanActor Actor { get; init; }

    /// <summary>The channel the gesture must be made in; <see langword="null"/> for any.</summary>
    public Ref? Channel { get; init; }

    /// <summary>A dispatch: <c>HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE"))</c>. A dispatch that names no account counts.</summary>
    public static EventCompletion Event(DispatchMatcher matcher) => new(matcher);

    /// <summary>No observable fact: the user presses Enter.</summary>
    public static EnterCompletion Enter() => new();

    /// <summary>A slash command (or a context command) used: the <c>INTERACTION_CREATE</c> of that command.</summary>
    public static InteractionCompletion Command(Ref command) => new(InteractionKind.Command, command, null);

    /// <summary>A letter typed in an autocompleted option of that command.</summary>
    public static InteractionCompletion Autocomplete(Ref command) => new(InteractionKind.Autocomplete, command, null);

    /// <summary>A button or a menu with this <c>custom_id</c> used.</summary>
    public static InteractionCompletion Component(string customId) => new(InteractionKind.Component, null, customId);

    /// <summary>A modal with this <c>custom_id</c> submitted.</summary>
    public static InteractionCompletion ModalSubmit(string customId) => new(InteractionKind.ModalSubmit, null, customId);

    /// <summary>What the plan and the journal show.</summary>
    public abstract string Describe();

    /// <summary>The references the completion compares.</summary>
    public virtual IEnumerable<Ref> References() => Channel is null ? [] : [Channel];
}

/// <summary>Ends on a matching dispatch of the actor (<c>MESSAGE_CREATE</c> of the operator, a <c>GUILD_DELETE</c>).</summary>
/// <param name="Matcher">The dispatch.</param>
internal sealed record EventCompletion(DispatchMatcher Matcher) : HumanCompletion
{
    /// <summary>True when the account of the dispatch is the bot, acted upon (<c>AboutTheBot</c>).</summary>
    public bool OnTheBot { get; init; }

    /// <summary>The account of the dispatch when it is another one, acted upon (<c>AboutAccount</c>).</summary>
    public Ref? Subject { get; init; }

    /// <inheritdoc />
    public override string Describe() => Subject is null ? Matcher.Describe() : $"{Matcher.Describe()} about {Subject.Label}";

    /// <inheritdoc />
    public override IEnumerable<Ref> References()
    {
        var references = base.References().Concat(Matcher.Conditions.SelectMany(c => c.Value.References));
        return Subject is null ? references : references.Append(Subject);
    }
}

/// <summary>The interaction types Discord sends for a gesture (the values of <c>d.type</c>).</summary>
internal enum InteractionKind
{
    /// <summary><c>APPLICATION_COMMAND</c>.</summary>
    Command = 2,

    /// <summary><c>MESSAGE_COMPONENT</c>.</summary>
    Component = 3,

    /// <summary><c>APPLICATION_COMMAND_AUTOCOMPLETE</c>.</summary>
    Autocomplete = 4,

    /// <summary><c>MODAL_SUBMIT</c>.</summary>
    ModalSubmit = 5,
}

/// <summary>
/// Ends on an <c>INTERACTION_CREATE</c> of the actor. The captures of the step read its <c>d</c>: <c>id</c>, <c>channel_id</c>, and
/// <c>token</c> with <c>CaptureSecret</c> (registered for masking when the frame was received, before anything of it was written).
/// </summary>
/// <param name="Kind">The interaction type.</param>
/// <param name="CommandRef">The command, for a command or an autocomplete.</param>
/// <param name="CustomId">The <c>custom_id</c>, for a component or a modal.</param>
internal sealed record InteractionCompletion(InteractionKind Kind, Ref? CommandRef, string? CustomId) : HumanCompletion
{
    /// <inheritdoc />
    public override string Describe() =>
        Kind switch
        {
            InteractionKind.Command => $"slash command {CommandRef!.Label}",
            InteractionKind.Autocomplete => $"autocomplete of {CommandRef!.Label}",
            InteractionKind.Component => $"component {CustomId}",
            _ => $"modal {CustomId}",
        };

    /// <inheritdoc />
    public override IEnumerable<Ref> References() => CommandRef is null ? base.References() : base.References().Append(CommandRef);
}

/// <summary>Ends when the user presses Enter: only for a gesture Discord shows nothing of.</summary>
internal sealed record EnterCompletion : HumanCompletion
{
    /// <inheritdoc />
    public override string Describe() => "Enter";
}

/// <summary>The fluent parts of a <see cref="HumanCompletion"/> that keep its derived type.</summary>
internal static class HumanCompletionExtensions
{
    /// <summary>Reads the fact on this connected handle.</summary>
    public static T On<T>(this T completion, GatewayHandle handle)
        where T : HumanCompletion => (T)(completion with { Handle = handle });

    /// <summary>Counts only a gesture made in this channel: one made elsewhere is told to the user and journaled as ignored.</summary>
    public static T In<T>(this T completion, Ref channel)
        where T : HumanCompletion => (T)(completion with { Channel = channel });

    /// <summary>Counts the gesture of this account.</summary>
    public static T By<T>(this T completion, HumanActor actor)
        where T : HumanCompletion => (T)(completion with { Actor = actor });

    /// <summary>
    /// Counts a fact about the bot: what a moderator does to it (move it in voice, disconnect it) reaches the Gateway with the ID
    /// of the bot and no word of who did it. The dispatch must still match.
    /// </summary>
    public static EventCompletion AboutTheBot(this EventCompletion completion) => completion with { OnTheBot = true };

    /// <summary>
    /// Counts a fact about this account: what a moderator does to it (ban it) reaches the Gateway with its ID and no word of who
    /// did it. Only an account of <c>Users:*</c> counts, and the dispatch must still match.
    /// </summary>
    public static EventCompletion AboutAccount(this EventCompletion completion, Ref account) => completion with { Subject = account };
}

/// <summary>A human step.</summary>
/// <param name="Instruction">What the user is asked to do.</param>
/// <param name="Completion">What ends it.</param>
/// <param name="Timeout">How long it is waited for.</param>
internal sealed record HumanSpec(ProbeText Instruction, HumanCompletion Completion, TimeSpan Timeout)
{
    /// <summary>The 5 minutes of ADR 0015 section 4.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);
}
