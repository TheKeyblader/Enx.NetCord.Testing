using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// A declared Gateway client of the NetCord route (ADR 0015 section 3). Declaring it connects nothing: a <c>Connect</c> step
/// does, a <c>Disconnect</c> step (or the end of the run) closes it. A handle connects once.
/// </summary>
internal sealed class GatewayHandle
{
    internal GatewayHandle(string label, GatewayIntents intents, int shards)
    {
        Label = label;
        Intents = intents;
        Shards = shards;
    }

    /// <summary>The name shown by the plan and the journal.</summary>
    public string Label { get; }

    /// <summary>The intents of the <c>IDENTIFY</c>.</summary>
    public GatewayIntents Intents { get; }

    /// <summary>How many shards (one <c>IDENTIFY</c> each).</summary>
    public int Shards { get; }

    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>Who sends the heartbeats of a raw connection between two exchanges.</summary>
internal enum RawHeartbeat
{
    /// <summary>The tool beats at the interval of <c>HELLO</c> and answers an op 1 of the server (frames marked <c>auto</c>).</summary>
    AutomaticBetweenExchanges,

    /// <summary>Nothing beats: the point observes a closing for lack of heartbeat.</summary>
    Manual,
}

/// <summary>A declared raw WebSocket connection (the protocol points). Opened by the exchange that calls <c>Open</c>.</summary>
internal sealed class RawGatewayHandle
{
    internal RawGatewayHandle(string label, RawHeartbeat heartbeat)
    {
        Label = label;
        Heartbeat = heartbeat;
    }

    /// <summary>The name shown by the plan and the journal.</summary>
    public string Label { get; }

    /// <summary>Who beats between two exchanges.</summary>
    public RawHeartbeat Heartbeat { get; }

    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>One dispatch a window expects: an event name, values by path in <c>d</c>, optionally a shard.</summary>
/// <param name="Name">The event name (<c>MESSAGE_UPDATE</c>).</param>
internal sealed record DispatchMatcher(string Name)
{
    /// <summary>Values the payload (<c>d</c>) must hold, by dotted path.</summary>
    public ImmutableList<BodyExpectation> Conditions { get; init; } = [];

    /// <summary>The shard that must have delivered it, or <see langword="null"/> for any.</summary>
    public int? ShardIndex { get; init; }

    /// <summary>Paths of <c>d</c> recorded as observations when the dispatch is matched.</summary>
    public ImmutableList<string> ObservedPaths { get; init; } = [];

    /// <summary>Requires a value of the payload, by dotted path (<c>pinned</c>, <c>author.id</c>).</summary>
    public DispatchMatcher Where(string path, JsonExpectation value) =>
        this with
        {
            Conditions = Conditions.Add(new BodyExpectation(path, value)),
        };

    /// <summary>Requires the dispatch to come from this shard.</summary>
    public DispatchMatcher OnShard(int shard) => this with { ShardIndex = shard };

    /// <summary>Records these paths of the payload when the dispatch is matched (<c>position</c>).</summary>
    public DispatchMatcher Observing(params string[] paths) => this with { ObservedPaths = ObservedPaths.AddRange(paths) };

    /// <summary>Paths of <c>d</c> of which only the shape is recorded (<c>empty</c>, <c>non-empty</c>…), never the value.</summary>
    public ImmutableList<string> ShapePaths { get; init; } = [];

    /// <summary>Records the shape of these paths when the dispatch is matched, never their value (<c>content</c>).</summary>
    public DispatchMatcher ObservingShape(params string[] paths) => this with { ShapePaths = ShapePaths.AddRange(paths) };

    /// <summary>A short text for the plan.</summary>
    public string Describe()
    {
        var text = Name;
        var clauses = Conditions.Select(c => $"{c.Path} = {c.Value.Describe()}").ToList();
        if (ShardIndex is { } shard)
        {
            clauses.Add($"shard {shard}");
        }

        return clauses.Count == 0 ? text : $"{text} where {string.Join(", ", clauses)}";
    }
}

/// <summary>Entry point of the dispatches a window expects.</summary>
internal static class Dispatch
{
    /// <summary>A dispatch by its event name.</summary>
    public static DispatchMatcher Named(string name) => new(name);
}

/// <summary>An expected window of dispatches already anticipated by the point: matching it is still a mismatch.</summary>
internal sealed record NamedDispatchAlternative(string Label, DispatchExpectation Expectation);

/// <summary>
/// What a window of dispatches must hold (ADR 0015 section 3): the dispatches that must arrive, in this order (other
/// dispatches of the scope may come between), and those that must not arrive. A group of consecutive dispatches may be declared
/// as arriving in any order between them. The window closes after <see cref="Quiet"/> without a dispatch of the scope,
/// <see cref="Max"/> at the most.
/// </summary>
internal sealed record DispatchExpectation
{
    /// <summary>The 2 s of silence that close a window.</summary>
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromSeconds(2);

    /// <summary>The 15 s a window lasts at the most.</summary>
    public static readonly TimeSpan DefaultMax = TimeSpan.FromSeconds(15);

    /// <summary>The guilds and channels the window looks at; a dispatch outside is ignored. Empty: every dispatch.</summary>
    public ImmutableList<Ref> Scope { get; init; } = [];

    /// <summary>The dispatches that must arrive, in order.</summary>
    public ImmutableList<DispatchMatcher> Ordered { get; init; } = [];

    /// <summary>The runs of <see cref="Ordered"/> whose dispatches arrive in any order between them.</summary>
    public ImmutableList<(int Start, int Count)> Unordered { get; init; } = [];

    /// <summary><see cref="Ordered"/> cut into its successive groups: one dispatch, or a run that arrives in any order.</summary>
    public IEnumerable<IReadOnlyList<DispatchMatcher>> Groups()
    {
        for (var i = 0; i < Ordered.Count; )
        {
            var count = Unordered.FirstOrDefault(run => run.Start == i).Count;
            count = Math.Max(count, 1);
            yield return Ordered.GetRange(i, count);
            i += count;
        }
    }

    /// <summary>The groups as the plan and the journal write them.</summary>
    public IEnumerable<string> GroupTexts() =>
        Groups()
            .Select(group =>
                group.Count == 1 ? group[0].Describe() : $"({string.Join(" and ", group.Select(m => m.Describe()))}, in any order)"
            );

    /// <summary>The dispatches that must not arrive in the window.</summary>
    public ImmutableList<DispatchMatcher> Forbidden { get; init; } = [];

    /// <summary>The dispatches that may arrive once in the window, not twice (<c>one THREAD_LIST_SYNC per gesture</c>).</summary>
    public ImmutableList<DispatchMatcher> Single { get; init; } = [];

    /// <summary>The windows the point already anticipates.</summary>
    public ImmutableList<NamedDispatchAlternative> Alternatives { get; init; } = [];

    /// <summary>Silence that closes the window.</summary>
    public TimeSpan Quiet { get; init; } = DefaultQuiet;

    /// <summary>Longest window.</summary>
    public TimeSpan Max { get; init; } = DefaultMax;

    /// <summary>Every reference the expectation uses.</summary>
    public IEnumerable<Ref> References() =>
        Scope
            .Concat(Ordered.Concat(Forbidden).Concat(Single).SelectMany(m => m.Conditions).SelectMany(c => c.Value.References))
            .Concat(Alternatives.SelectMany(a => a.Expectation.References()));
}

/// <summary>Builds a <see cref="DispatchExpectation"/>.</summary>
internal sealed class DispatchWindowBuilder
{
    private DispatchExpectation _value = new();

    /// <summary>Looks only at the dispatches of these guilds and channels (<c>guild_id</c>, <c>channel_id</c>, or the <c>id</c> of a guild or channel event).</summary>
    public DispatchWindowBuilder Scope(params Ref[] references)
    {
        _value = _value with { Scope = _value.Scope.AddRange(references) };
        return this;
    }

    /// <summary>These dispatches arrive, in this order.</summary>
    public DispatchWindowBuilder InOrder(params DispatchMatcher[] dispatches)
    {
        _value = _value with { Ordered = _value.Ordered.AddRange(dispatches) };
        return this;
    }

    /// <summary>
    /// These dispatches arrive, in any order between them: after those declared before, and before those declared after. Their
    /// event names differ, so that none can take the frame of another.
    /// </summary>
    public DispatchWindowBuilder AnyOrder(params DispatchMatcher[] dispatches)
    {
        if (dispatches.Length < 2 || dispatches.Select(d => d.Name).Distinct().Count() != dispatches.Length)
        {
            throw new ScenarioException("AnyOrder(…) takes at least two dispatches of different events.");
        }

        _value = _value with
        {
            Unordered = _value.Unordered.Add((_value.Ordered.Count, dispatches.Length)),
            Ordered = _value.Ordered.AddRange(dispatches),
        };
        return this;
    }

    /// <summary>These dispatches do not arrive in the window.</summary>
    public DispatchWindowBuilder Never(params DispatchMatcher[] dispatches)
    {
        _value = _value with { Forbidden = _value.Forbidden.AddRange(dispatches) };
        return this;
    }

    /// <summary>
    /// Each of these dispatches arrives once at the most. It says nothing of its arrival: <see cref="InOrder"/> does that.
    /// </summary>
    public DispatchWindowBuilder AtMostOnce(params DispatchMatcher[] dispatches)
    {
        _value = _value with { Single = _value.Single.AddRange(dispatches) };
        return this;
    }

    /// <summary>These event names do not arrive in the window.</summary>
    public DispatchWindowBuilder Never(params string[] names) => Never(names.Select(Dispatch.Named).ToArray());

    /// <summary>Names another window the point anticipates; matching it is still a mismatch.</summary>
    public DispatchWindowBuilder Or(string label, Action<DispatchWindowBuilder> alternative)
    {
        var inner = new DispatchWindowBuilder();
        alternative(inner);
        _value = _value with
        {
            Alternatives = _value.Alternatives.Add(
                new NamedDispatchAlternative(label, inner.Build() with { Alternatives = [], Scope = _value.Scope })
            ),
        };
        return this;
    }

    /// <summary>Sets the silence that closes the window and its longest duration.</summary>
    public DispatchWindowBuilder Window(TimeSpan quiet, TimeSpan max)
    {
        _value = _value with { Quiet = quiet, Max = max };
        return this;
    }

    internal DispatchExpectation Build()
    {
        if (_value.Ordered.Count == 0 && _value.Forbidden.Count == 0)
        {
            throw new ScenarioException("A dispatch window expects something: InOrder(…) or Never(…).");
        }

        // Alone, AtMostOnce would match a window that received nothing: it only bounds what InOrder waits for.
        if (_value.Single.Count > 0 && _value.Ordered.Count == 0)
        {
            throw new ScenarioException("AtMostOnce(…) bounds a dispatch the window waits for: add InOrder(…).");
        }

        if (_value.Quiet <= TimeSpan.Zero || _value.Max < _value.Quiet)
        {
            throw new ScenarioException("A dispatch window needs a positive silence no longer than its maximum.");
        }

        return _value;
    }
}

/// <summary>The dispatch expectation of a step, with the handle that reads the frames.</summary>
/// <param name="Handle">The connected handle.</param>
/// <param name="Expectation">What the window must hold.</param>
/// <param name="Since">
/// The number of the earlier step the window opens at, or <see langword="null"/> for the step itself: an absence during a gesture is
/// judged on the step that reads what the gesture did, so that nothing done cannot pass for nothing sent.
/// </param>
internal sealed record DispatchSpec(GatewayHandle Handle, DispatchExpectation Expectation, string? Since = null);

/// <summary>Which token a frame carries. The scenario never sees the value.</summary>
internal enum TokenKind
{
    /// <summary>The bot token typed at launch.</summary>
    Bot,

    /// <summary>A constant of the tool that is not a token of any account (UR-039 step 1).</summary>
    Invalid,
}

/// <summary>The <c>seq</c> of a <c>HEARTBEAT</c> or a <c>RESUME</c>.</summary>
internal abstract record SeqSpec
{
    /// <summary>A fixed number.</summary>
    public static SeqSpec Literal(long value) => new LiteralSeq(value);

    /// <summary>The last <c>s</c> received on a raw connection, plus an offset (<c>seq + 1000</c> for an invalid <c>seq</c>).</summary>
    public static SeqSpec LastOf(RawGatewayHandle handle, long plus = 0) => new LastSeq(handle, plus);

    /// <summary>A short text for the plan.</summary>
    public abstract string Describe();

    /// <summary>A fixed <c>seq</c>.</summary>
    internal sealed record LiteralSeq(long Value) : SeqSpec
    {
        /// <inheritdoc />
        public override string Describe() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The last <c>s</c> of a connection, plus an offset.</summary>
    internal sealed record LastSeq(RawGatewayHandle Handle, long Plus) : SeqSpec
    {
        /// <inheritdoc />
        public override string Describe() =>
            Plus == 0 ? $"last s of {Handle.Label}" : $"last s of {Handle.Label} {(Plus > 0 ? "+" : "-")} {Math.Abs(Plus)}";
    }
}

/// <summary>A frame a raw exchange sends.</summary>
internal abstract record RawFrame
{
    /// <summary>A short text for the plan.</summary>
    public abstract string Describe();

    /// <summary>True for an <c>IDENTIFY</c>, which the budget counts.</summary>
    public virtual bool IsIdentify => false;
}

/// <summary>An <c>IDENTIFY</c> (op 2). A field can be replaced by raw JSON, for the points about a badly typed field.</summary>
/// <param name="Token">Which token it carries.</param>
/// <param name="Intents">The intents, or <see langword="null"/> to leave the field out.</param>
/// <param name="Shard">The shard <c>[index, total]</c>, or <see langword="null"/> to leave the field out.</param>
internal sealed record IdentifyFrame(TokenKind Token, long? Intents, (int Index, int Total)? Shard) : RawFrame
{
    /// <summary>Fields of <c>d</c> replaced by raw JSON text (<c>token</c>, <c>shard</c>).</summary>
    public ImmutableList<KeyValuePair<string, string>> Overrides { get; init; } = [];

    /// <summary>Fields of <c>d</c> left out (<c>token</c>).</summary>
    public ImmutableList<string> Omitted { get; init; } = [];

    /// <inheritdoc />
    public override bool IsIdentify => true;

    /// <summary>Replaces (or adds) a field of <c>d</c> by this raw JSON (<c>With("token", "1")</c>, <c>With("large_threshold", "1")</c>).</summary>
    public IdentifyFrame With(string field, string rawJson) => this with { Overrides = Overrides.Add(new(field, rawJson)) };

    /// <summary>Leaves a field of <c>d</c> out (<c>Without("token")</c>).</summary>
    public IdentifyFrame Without(string field) => this with { Omitted = Omitted.Add(field) };

    /// <inheritdoc />
    public override string Describe()
    {
        var token = Omitted.Contains("token") ? "no token" : $"token {Token.ToString().ToLowerInvariant()}";
        var parts = new List<string> { token, Intents is { } i ? $"intents {i}" : "no intents" };
        parts.Add(Shard is { } s ? $"shard [{s.Index}, {s.Total}]" : "no shard");
        parts.AddRange(Overrides.Select(o => $"{o.Key} := {o.Value}"));
        parts.AddRange(Omitted.Where(field => field != "token").Select(field => $"no {field}"));
        return $"IDENTIFY({string.Join(", ", parts)})";
    }
}

/// <summary>A <c>RESUME</c> (op 6).</summary>
/// <param name="Token">Which token it carries.</param>
/// <param name="Session">The session to resume (a capture, or <c>scenario.Unknown</c>).</param>
/// <param name="Seq">The <c>seq</c> to resume from.</param>
internal sealed record ResumeFrame(TokenKind Token, Ref Session, SeqSpec Seq) : RawFrame
{
    /// <summary>Fields of <c>d</c> replaced by raw JSON text (<c>seq</c>), for the points about a badly typed field.</summary>
    public ImmutableList<KeyValuePair<string, string>> Overrides { get; init; } = [];

    /// <summary>Fields of <c>d</c> left out (<c>seq</c>).</summary>
    public ImmutableList<string> Omitted { get; init; } = [];

    /// <summary>Replaces a field of <c>d</c> by this raw JSON (<c>With("seq", "1.5")</c>).</summary>
    public ResumeFrame With(string field, string rawJson) => this with { Overrides = Overrides.Add(new(field, rawJson)) };

    /// <summary>Leaves a field of <c>d</c> out (<c>Without("seq")</c>). A left out <c>seq</c> or token is not read.</summary>
    public ResumeFrame Without(string field) => this with { Omitted = Omitted.Add(field) };

    /// <inheritdoc />
    public override string Describe()
    {
        var token = Omitted.Contains("token") ? "no token" : $"token {Token.ToString().ToLowerInvariant()}";
        var seq = Omitted.Contains("seq") ? "no seq" : $"seq {Seq.Describe()}";
        var overrides = string.Concat(Overrides.Select(o => $", {o.Key} := {o.Value}"));
        var left = string.Concat(Omitted.Where(field => field is not ("token" or "seq")).Select(field => $", no {field}"));
        return $"RESUME({token}, session {Session.Label}, {seq}{overrides}{left})";
    }
}

/// <summary>
/// Another frame sent in a binary WebSocket message instead of a text one (UR-133). Its text is the one the frame would have had, so
/// the journal writes it, and masks it, as it does a text frame.
/// </summary>
/// <param name="Inner">The frame.</param>
internal sealed record BinaryFrame(RawFrame Inner) : RawFrame
{
    /// <inheritdoc />
    public override bool IsIdentify => Inner.IsIdentify;

    /// <inheritdoc />
    public override string Describe() => $"binary {Inner.Describe()}";
}

/// <summary>A <c>HEARTBEAT</c> (op 1).</summary>
/// <param name="Seq">The <c>seq</c>, or <see langword="null"/> for <c>"d": null</c>.</param>
internal sealed record HeartbeatFrame(SeqSpec? Seq) : RawFrame
{
    /// <inheritdoc />
    public override string Describe() => $"HEARTBEAT({Seq?.Describe() ?? "null"})";
}

/// <summary>A frame of any op with a JSON <c>d</c>.</summary>
/// <param name="Op">The opcode.</param>
/// <param name="DataJson">The JSON of <c>d</c>.</param>
internal sealed record OpFrame(int Op, string DataJson) : RawFrame
{
    /// <summary>True for op 2, whatever its <c>d</c>: the run counts and spaces it, so the plan does too.</summary>
    public override bool IsIdentify => Op == 2;

    /// <inheritdoc />
    public override string Describe() => $"op {Op} {DataJson}";
}

/// <summary>
/// A frame of op 4 or op 8 whose <c>d</c> cites references (<c>{"guild_id": {{guild}}}</c>): the only way a frame names an ID.
/// Its values are judged when it is sent (<c>FrameTargets</c>).
/// </summary>
/// <param name="Op">The opcode.</param>
/// <param name="Data">The <c>d</c>.</param>
internal sealed record TargetingFrame(int Op, ProbeJson Data) : RawFrame
{
    /// <inheritdoc />
    public override string Describe() => $"op {Op} {Data.RenderForPlan()}";
}

/// <summary>A text sent as is (<c>{"d":null}</c>, <c>{"op":"x"}</c>): the point is a frame that is not a valid one.</summary>
/// <param name="Text">The text.</param>
internal sealed record TextFrame(string Text) : RawFrame
{
    /// <inheritdoc />
    public override string Describe() => $"text {Text}";
}

/// <summary>Builders for the frames a raw exchange sends.</summary>
internal static class Frames
{
    private const long DefaultIntents = 1;

    /// <summary>An <c>IDENTIFY</c> with the intent <c>GUILDS</c> unless told otherwise; <paramref name="intents"/> <see langword="null"/> leaves the field out.</summary>
    public static IdentifyFrame Identify(
        TokenKind token = TokenKind.Bot,
        long? intents = DefaultIntents,
        (int Index, int Total)? shard = null
    ) => new(token, intents, shard);

    /// <summary>A <c>RESUME</c>.</summary>
    public static ResumeFrame Resume(TokenKind token, Ref session, SeqSpec seq) => new(token, session, seq);

    /// <summary>A <c>HEARTBEAT</c> (<see langword="null"/>: <c>"d": null</c>).</summary>
    public static HeartbeatFrame Heartbeat(SeqSpec? seq) => new(seq);

    /// <summary>A frame of any opcode with its JSON <c>d</c>.</summary>
    public static OpFrame Op(int op, string dataJson) => new(op, dataJson);

    /// <summary>A frame of op 4 or op 8 whose <c>d</c> cites references.</summary>
    public static TargetingFrame Targeting(int op, ProbeJson data) => new(op, data);

    /// <summary>A text sent as is.</summary>
    public static TextFrame Text(string text) => new(text);

    /// <summary>
    /// A frame in a binary message. Only a frame that reads nothing of the run: the plan checks the session and the <c>seq</c> of a
    /// <c>RESUME</c> or a <c>HEARTBEAT</c> on the frame itself, not inside a wrapper.
    /// </summary>
    public static BinaryFrame Binary(RawFrame frame) =>
        frame is ResumeFrame or HeartbeatFrame { Seq: SeqSpec.LastSeq } or BinaryFrame or TargetingFrame
            ? throw new ScenarioException($"A binary message cannot carry {frame.Describe()}.")
            : new(frame);
}

/// <summary>The kind of frame an exchange waits for.</summary>
internal enum FrameKind
{
    /// <summary>A frame with this opcode (and event name).</summary>
    Op,

    /// <summary>The closing of the connection with this code.</summary>
    Close,

    /// <summary>Nothing at all (no frame, no closing) for a duration.</summary>
    Quiet,
}

/// <summary>A result already anticipated by the point: matching it is still a mismatch.</summary>
internal sealed record NamedFrameAlternative(string Label, FrameExpectation Expectation);

/// <summary>What an exchange expects next on a raw connection: a frame, a closing, or silence.</summary>
/// <param name="Kind">What is expected.</param>
/// <param name="Code">The opcode, or the close code.</param>
internal sealed record FrameExpectation(FrameKind Kind, int Code)
{
    /// <summary>The event name, for an op 0.</summary>
    public string? Type { get; init; }

    /// <summary>The duration of silence, for <see cref="FrameKind.Quiet"/>.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Values of the frame (<c>{"op","d","t","s"}</c>) by dotted path.</summary>
    public ImmutableList<BodyExpectation> Conditions { get; init; } = [];

    /// <summary>The results the point already anticipates.</summary>
    public ImmutableList<NamedFrameAlternative> Alternatives { get; init; } = [];

    /// <summary>Requires a value of the frame by dotted path (<c>d</c> is false, <c>s</c> is present).</summary>
    public FrameExpectation Where(string path, JsonExpectation value) =>
        this with
        {
            Conditions = Conditions.Add(new BodyExpectation(path, value)),
        };

    /// <summary>Names another result that the point anticipates; matching it is still a mismatch.</summary>
    public FrameExpectation Or(string label, FrameExpectation alternative) =>
        this with
        {
            Alternatives = Alternatives.Add(new NamedFrameAlternative(label, alternative with { Alternatives = [] })),
        };

    /// <summary>A short text for the plan.</summary>
    public string Describe()
    {
        var text = Kind switch
        {
            FrameKind.Close => $"close {Code}",
            FrameKind.Quiet =>
                $"{(Type is null ? "nothing" : "no " + Type)} for {Duration.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} s",
            _ => Type is null ? $"op {Code}" : $"op {Code} {Type}",
        };
        var clauses = Conditions.Select(c => $"{c.Path} = {c.Value.Describe()}").ToList();
        if (clauses.Count > 0)
        {
            text += " where " + string.Join(", ", clauses);
        }

        return text;
    }
}

/// <summary>Entry point of the frames an exchange expects.</summary>
internal static class Frame
{
    /// <summary>A frame with this opcode.</summary>
    public static FrameExpectation Op(int op) => new(FrameKind.Op, op);

    /// <summary>A dispatch (op 0) with this event name.</summary>
    public static FrameExpectation Dispatch(string name) => new(FrameKind.Op, 0) { Type = name };

    /// <summary>The closing of the connection with this code.</summary>
    public static FrameExpectation Close(int code) => new(FrameKind.Close, code);

    /// <summary>
    /// No control frame and no closing for this long: no <c>READY</c>, no <c>RESUMED</c>, no other opcode, no closing. A dispatch it does not name
    /// (the <c>GUILD_CREATE</c> that follow <c>READY</c>, a replayed event) is skipped, not compared: the <c>expectation</c> lists it in <c>skipped</c>,
    /// which the analysis reads. It is the rule of every expectation of the raw route (ADR 0015, amendment 15C, section 3).
    /// </summary>
    public static FrameExpectation Quiet(TimeSpan duration) => new(FrameKind.Quiet, 0) { Duration = duration };

    /// <summary>
    /// No dispatch of this name for a duration. <see cref="Quiet"/> skips the dispatches like any exchange does, so it cannot say
    /// that one did not come.
    /// </summary>
    public static FrameExpectation NoDispatch(string name, TimeSpan duration) =>
        new(FrameKind.Quiet, 0) { Type = name, Duration = duration };
}

/// <summary>One thing an exchange does on its connection.</summary>
internal abstract record RawAction
{
    /// <summary>Opens the connection (host checked); <see cref="Query"/> replaces the default <c>?v=10&amp;encoding=json</c>.</summary>
    internal sealed record Open(string? Query) : RawAction;

    /// <summary>Sends a frame.</summary>
    internal sealed record Send(RawFrame Frame) : RawAction;

    /// <summary>Waits for the next event of the connection and compares it.</summary>
    internal sealed record Expect(FrameExpectation Expectation) : RawAction;

    /// <summary>Records what arrives for a duration, without expecting anything.</summary>
    internal sealed record Collect(string Name, TimeSpan Duration) : RawAction;

    /// <summary>Keeps a string of the last frame as a reference (<c>d.session_id</c>).</summary>
    internal sealed record CaptureFromLast(string Path, Ref Target) : RawAction;

    /// <summary>Keeps a token of the last frame as a secret (<c>d.token</c>).</summary>
    internal sealed record CaptureSecretFromLast(string Path, SecretRef Target) : RawAction;

    /// <summary>Drops the connection without a closing handshake (a session that stays resumable).</summary>
    internal sealed record Abort : RawAction;

    /// <summary>Closes the connection from the client side with this code.</summary>
    internal sealed record CloseClient(int Code) : RawAction;
}

/// <summary>An exchange on a raw connection: what the tool sends and waits for, in order.</summary>
/// <param name="Handle">The connection.</param>
/// <param name="Actions">The actions, in order.</param>
internal sealed record RawExchange(RawGatewayHandle Handle, IReadOnlyList<RawAction> Actions)
{
    /// <summary>The <c>IDENTIFY</c> frames the exchange sends.</summary>
    public int IdentifyCount => Actions.OfType<RawAction.Send>().Count(a => a.Frame.IsIdentify);
}

/// <summary>Builds an exchange. During an exchange the heartbeat is manual: only the scenario sends.</summary>
internal sealed class RawExchangeBuilder
{
    private readonly List<RawAction> _actions = new();
    private readonly int _stepIndex;

    internal RawExchangeBuilder(int stepIndex) => _stepIndex = stepIndex;

    /// <summary>Opens the connection on <c>wss://gateway.discord.gg/?v=10&amp;encoding=json</c>, or with another query (<c>?v=9&amp;encoding=json</c>).</summary>
    public RawExchangeBuilder Open(string? query = null)
    {
        if (query is not null && (!query.StartsWith('?') || query.Any(char.IsWhiteSpace)))
        {
            throw new ScenarioException($"The query '{query}' must start with '?' and hold no space.");
        }

        _actions.Add(new RawAction.Open(query));
        return this;
    }

    /// <summary>Sends a frame.</summary>
    public RawExchangeBuilder Send(RawFrame frame)
    {
        _actions.Add(new RawAction.Send(frame));
        return this;
    }

    /// <summary>Waits for the next event and compares it.</summary>
    public RawExchangeBuilder Expect(FrameExpectation expectation)
    {
        _actions.Add(new RawAction.Expect(expectation));
        return this;
    }

    /// <summary>Waits for a frame with this opcode.</summary>
    public RawExchangeBuilder ExpectOp(int op) => Expect(Frame.Op(op));

    /// <summary>Waits for this dispatch.</summary>
    public RawExchangeBuilder ExpectDispatch(string name) => Expect(Frame.Dispatch(name));

    /// <summary>Waits for the closing of the connection with this code.</summary>
    public RawExchangeBuilder ExpectClose(int code) => Expect(Frame.Close(code));

    /// <summary>Records what arrives for a duration (closing included), without expecting anything.</summary>
    public RawExchangeBuilder Collect(string name, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ScenarioException("A collection lasts a positive duration.");
        }

        _actions.Add(new RawAction.Collect(name, duration));
        return this;
    }

    /// <summary>Keeps the string at <paramref name="path"/> of the last frame received as a reference.</summary>
    public RawExchangeBuilder Capture(string path, out Ref value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        var text = name ?? "value";
        value = new Ref(
            RefKind.Captured,
            "{" + (text.Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "value") + "}",
            definedAt: _stepIndex
        );
        _actions.Add(new RawAction.CaptureFromLast(path, value));
        return this;
    }

    /// <summary>
    /// Keeps the token at <paramref name="path"/> of the last frame received (<c>d.token</c> of an <c>INTERACTION_CREATE</c>) as a secret:
    /// usable in a route, masked everywhere else.
    /// </summary>
    public RawExchangeBuilder CaptureSecret(
        string path,
        string kind,
        out SecretRef value,
        [CallerArgumentExpression(nameof(value))] string? name = null
    )
    {
        var text = name ?? "value";
        value = new SecretRef(
            kind,
            "{" + (text.Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "value") + "}",
            definedAt: _stepIndex
        );
        _actions.Add(new RawAction.CaptureSecretFromLast(path, value));
        return this;
    }

    /// <summary>Drops the connection without a closing handshake: the session stays resumable.</summary>
    public RawExchangeBuilder Abort()
    {
        _actions.Add(new RawAction.Abort());
        return this;
    }

    /// <summary>Closes the connection from the client side (a 1000 or 1001 ends the session).</summary>
    public RawExchangeBuilder CloseClient(int code = 1000)
    {
        _actions.Add(new RawAction.CloseClient(code));
        return this;
    }

    internal IReadOnlyList<RawAction> Build()
    {
        if (_actions.Count == 0)
        {
            throw new ScenarioException("An exchange does something.");
        }

        return [.. _actions];
    }
}
