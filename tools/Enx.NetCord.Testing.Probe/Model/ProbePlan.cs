namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>Who authenticates a request.</summary>
internal enum ProbeAuth
{
    /// <summary>The bot of the run (default).</summary>
    Bot,

    /// <summary>The optional second bot.</summary>
    SecondBot,

    /// <summary>No credentials: routes authenticated by an interaction or webhook token.</summary>
    None,
}

/// <summary>What a step does. At most one trigger per step.</summary>
internal enum StepTrigger
{
    /// <summary>A raw REST request.</summary>
    Rest,

    /// <summary>A real, announced wait.</summary>
    Wait,

    /// <summary>A step of the procedure the tool does not perform.</summary>
    NotAutomated,

    /// <summary>Starts the NetCord client of a Gateway handle and waits for <c>READY</c>.</summary>
    Connect,

    /// <summary>Closes the NetCord client of a Gateway handle.</summary>
    Disconnect,

    /// <summary>An exchange on a raw Gateway connection.</summary>
    Raw,

    /// <summary>An instruction to the user, ended by an observable fact.</summary>
    Human,
}

/// <summary>A request described as data: method, route, query, headers and body.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Route">The route, with references for every identifier.</param>
/// <param name="Body">The JSON body, if any.</param>
/// <param name="Auth">Who authenticates the request.</param>
/// <param name="Query">Query parameters, in order.</param>
/// <param name="Headers">Extra request headers, in order.</param>
/// <param name="KeepAllowedMentions">When <see langword="true"/>, the default <c>allowed_mentions</c> is not added.</param>
/// <param name="RawBody">A body sent as is, which may not be JSON (a request whose malformed body is the point); never together with <paramref name="Body"/>.</param>
/// <param name="RefQuery">Query parameters whose value is an identifier (a message to read around), resolved at run time and sent after <paramref name="Query"/>.</param>
internal sealed record ProbeRequestSpec(
    HttpMethod Method,
    ProbeRoute Route,
    ProbeJson? Body,
    ProbeAuth Auth,
    IReadOnlyList<KeyValuePair<string, string>> Query,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    bool KeepAllowedMentions,
    string? RawBody = null,
    IReadOnlyList<KeyValuePair<string, Ref>>? RefQuery = null
)
{
    /// <summary>Files sent with the request: it is then <c>multipart/form-data</c>, <see cref="Body"/> being <c>payload_json</c>.</summary>
    public IReadOnlyList<ProbeFile> Files { get; init; } = [];

    /// <summary>A body given as bytes, instead of <see cref="Body"/> and <see cref="RawBody"/>: only a message creation has one.</summary>
    public ProbeRawBytes? RawBytes { get; init; }

    /// <summary>A form of named fields and one file, instead of a body: only a sticker creation has one.</summary>
    public ProbeForm? Form { get; init; }

    /// <summary>The named exception to the guards this request declares; only a step of the closed table has one.</summary>
    public Rest.GuardExemption? Exemption { get; init; }
}

/// <summary>A value kept from a response.</summary>
/// <param name="Path">Dotted path in the response body.</param>
/// <param name="Reference">The identifier it defines, or <see langword="null"/>.</param>
/// <param name="Secret">The secret it defines, or <see langword="null"/>.</param>
/// <param name="OnlyIfCreated">
/// When <see langword="true"/>, a response that is not a 2xx is not a failed capture: the step expects a refusal, and the
/// capture only exists to remove what Discord would create if it did not refuse.
/// </param>
/// <param name="OnlyIfMatched">
/// When <see langword="true"/>, nothing is kept (and nothing failed) unless the response is what the step expects: the reference
/// stands for a state the response proves.
/// </param>
internal sealed record CaptureSpec(string Path, Ref? Reference, SecretRef? Secret, bool OnlyIfCreated = false, bool OnlyIfMatched = false)
{
    /// <summary>
    /// The bot, when the capture is the positions of the roles of a guild (<c>[{id, position}]</c>, a JSON array) the bot can move:
    /// every role below its own, <c>@everyone</c> (the ID of the guild) left out.
    /// </summary>
    public (Ref Guild, Ref Bot)? RolePositions { get; init; }

    /// <summary>The role whose <c>position</c> the capture keeps, from the list of the roles of a guild.</summary>
    public Ref? PositionOf { get; init; }
}

/// <summary>A value recorded without any expectation.</summary>
/// <param name="Name">Name shown in the journal.</param>
/// <param name="Path">Dotted path in the response body (<c>$</c> for the whole body).</param>
/// <param name="ShapeOnly">
/// When <see langword="true"/>, only the names of the fields and <c>empty</c>, <c>non-empty</c>, <c>null</c> or <c>absent</c> are
/// written, never a value.
/// </param>
internal sealed record ObserveSpec(string Name, string Path, bool ShapeOnly = false);

/// <summary>The steps of a run.</summary>
/// <param name="Steps">The steps to run, in the order of the plan.</param>
/// <param name="Added">Those the selection did not name and the named ones depend on.</param>
/// <param name="LeftOut">Those the named ones depend on that are not sent all the same, each with why.</param>
internal sealed record StepSelection(
    IReadOnlyList<ProbeStep> Steps,
    IReadOnlyList<ProbeStep> Added,
    IReadOnlyList<(ProbeStep Step, string Why)> LeftOut
)
{
    /// <summary><c>left out: 2.0 (needs 1)</c>, or <see langword="null"/> when nothing is.</summary>
    public string? LeftOutLine =>
        LeftOut.Count == 0 ? null : "left out: " + string.Join(", ", LeftOut.Select(left => $"{left.Step.Number} ({left.Why})"));
}

/// <summary>One numbered step of the procedure.</summary>
/// <remarks>
/// <see cref="Cleanup"/> is a request registered for the cleanup once the step has succeeded and defined every reference it
/// uses (closing the DM the step opened, for instance). <see cref="Handle"/> is the client of a <c>Connect</c> or
/// <c>Disconnect</c> step, <see cref="Exchange"/> the work of a <c>Raw</c> step, and <see cref="Dispatches"/> the window of
/// dispatches the step expects on a connected handle (a not automated step keeps it as the intended result).
/// </remarks>
internal sealed record ProbeStep(
    string Number,
    string Title,
    StepTrigger Trigger,
    ProbeRequestSpec? Request,
    RestExpectation? Expectation,
    IReadOnlyList<CaptureSpec> Captures,
    IReadOnlyList<ObserveSpec> Observes,
    TimeSpan WaitDuration,
    string? Reason,
    ProbeRequestSpec? Cleanup = null,
    GatewayHandle? Handle = null,
    RawExchange? Exchange = null,
    DispatchSpec? Dispatches = null,
    SeriesSpec? Series = null,
    bool Precondition = false,
    HumanSpec? Human = null,
    SecretRef? WaitSince = null,
    NetCordCall? NetCord = null,
    IReadOnlyList<Ref>? Needs = null,
    StepUndos? Undos = null
)
{
    /// <summary>True for a step a run without <c>--steps</c> leaves out: only a selection that names it sends it.</summary>
    public bool OnRequest { get; init; }

    /// <summary>What this step costs on top of what the scenario declares, counted only when the step is part of the run.</summary>
    public IReadOnlyList<Cost> Costs { get; init; } = [];

    /// <summary>
    /// The reference a gesture ended by Enter gives a value once the user confirmed it, for the steps that <c>Needs</c> it: a
    /// skipped gesture leaves it without one.
    /// </summary>
    public Ref? Confirms { get; init; }

    /// <summary>
    /// For a precondition, the steps (numbers or groups) a selection must name to have it added; empty: any step after it.
    /// </summary>
    public IReadOnlyList<string> Guards { get; init; } = [];
}

/// <summary>A resource the run creates before step 1, and how it is removed.</summary>
/// <param name="Kind">The kind (<c>channel</c>).</param>
/// <param name="Reference">The identifier of the created resource.</param>
/// <param name="Create">The creation request.</param>
/// <param name="IdPath">Path of the new ID in the creation response.</param>
/// <param name="Cleanup">The deletion request.</param>
/// <param name="Display">The name a user finds it by, <c>&lt;run&gt;</c> included (<c>#probe-room-&lt;run&gt;</c>), for the instructions.</param>
internal sealed record SetupResource(
    string Kind,
    Ref Reference,
    ProbeRequestSpec Create,
    string IdPath,
    ProbeRequestSpec Cleanup,
    string? Display = null
);

/// <summary>The general substitution of the procedure: what <c>$CH1</c> stands for.</summary>
/// <param name="Placeholder">The name used in the procedure, without <c>$</c>.</param>
/// <param name="Target">What replaces it.</param>
internal sealed record Substitution(string Placeholder, Ref Target);

/// <summary>A scenario as a declarative plan: nothing here touches the configuration or the network.</summary>
internal sealed record ProbePlan(
    string Id,
    string Title,
    IReadOnlyList<string> Requires,
    IReadOnlyList<Substitution> Replaces,
    IReadOnlyList<Cost> DeclaredCosts,
    IReadOnlyList<string> Deviations,
    IReadOnlyList<SetupResource> Setup,
    IReadOnlyList<ProbeStep> Steps,
    IReadOnlyList<GatewayHandle>? DeclaredGateways = null,
    IReadOnlyList<RawGatewayHandle>? DeclaredRawGateways = null,
    IReadOnlyList<string>? DeclaredGuildsWithoutBot = null,
    IReadOnlyList<ManualUndo>? DeclaredUndos = null
)
{
    /// <summary>What the scenario says is to be undone by hand, in the order of the list: the first ones on top.</summary>
    public IReadOnlyList<ManualUndo> Undos => [.. (DeclaredUndos ?? []).OrderByDescending(u => u.First).ThenBy(u => u.Number)];

    /// <summary>The configured guilds (<c>Guilds:G2</c>) the bot must not be a member of when the run starts.</summary>
    public IReadOnlyList<string> GuildsWithoutBot => DeclaredGuildsWithoutBot ?? [];

    /// <summary>The configured guilds the plan requires and the bot must be a member of: all the others.</summary>
    public IEnumerable<string> GuildsWithBot =>
        Requires.Where(key => key.StartsWith("Guilds:", StringComparison.Ordinal) && !GuildsWithoutBot.Contains(key));

    /// <summary>The guilds the plan uses that a run does not require (<c>Guilds:G5</c>).</summary>
    public IReadOnlyList<string> OptionalGuilds { get; init; } = [];

    /// <summary>The guilds chosen at run time by the shard they are on.</summary>
    public IReadOnlyList<Ref> ShardGuilds { get; init; } = [];

    /// <summary>The NetCord Gateway clients the scenario declares.</summary>
    public IReadOnlyList<GatewayHandle> Gateways => DeclaredGateways ?? [];

    /// <summary>The raw WebSocket connections the scenario declares.</summary>
    public IReadOnlyList<RawGatewayHandle> RawGateways => DeclaredRawGateways ?? [];

    /// <summary>The steps of a run: see <see cref="Selection"/>.</summary>
    public IReadOnlyList<ProbeStep> Select(IReadOnlyList<string>? selection) => Selection(selection).Steps;

    /// <summary>
    /// Without <c>--steps</c>, every step but those sent on request. With <c>--steps 1,3</c> (a number selects its sub-steps), the
    /// named steps and what they depend on, among the steps before the last of them: the preconditions, the connection of the
    /// clients they watch, and the reads that give their <c>Needs</c>. A step sent on request is never added.
    /// </summary>
    public StepSelection Selection(IReadOnlyList<string>? selection)
    {
        if (selection is null || selection.Count == 0)
        {
            return new([.. Steps.Where(step => !step.OnRequest)], [], []);
        }

        var named = Enumerable.Range(0, Steps.Count).Where(i => selection.Any(token => Matches(Steps[i].Number, token))).ToHashSet();
        var chosen = new HashSet<int>(named);
        var last = chosen.Count == 0 ? -1 : chosen.Max();
        var watched = named.SelectMany(i => Watched(Steps[i])).ToHashSet();
        var leftOut = new SortedDictionary<int, string>();
        for (var i = 0; i < last; i++)
        {
            var step = Steps[i];
            var guards =
                step.Precondition
                && (step.Guards.Count == 0 || named.Any(j => j > i && step.Guards.Any(token => Matches(Steps[j].Number, token))));
            var needed = guards || (step.Trigger == StepTrigger.Connect && watched.Contains(step.Handle!));
            // A precondition that reads what an unselected step captures could not be sent, and would hold back every step after it.
            if (needed && !chosen.Contains(i))
            {
                Add(i);
            }
        }

        // The reads that guard a step (Needs): only a GET is added, since nothing else is harmless to send unasked.
        foreach (var i in chosen.ToList())
        {
            foreach (var reference in Steps[i].Needs ?? [])
            {
                var producer = reference.DefinedAt;
                if (producer < 0 || chosen.Contains(producer))
                {
                    continue;
                }

                if (Steps[producer].Request?.Method == HttpMethod.Get)
                {
                    Add(producer);
                }
                else
                {
                    leftOut[producer] = "not a read";
                }
            }
        }

        var ordered = chosen.Order().ToList();
        return new(
            [.. ordered.Select(i => Steps[i])],
            [.. ordered.Where(i => !named.Contains(i)).Select(i => Steps[i])],
            [.. leftOut.Where(left => !chosen.Contains(left.Key)).Select(left => (Steps[left.Key], left.Value))]
        );

        // Adds a dependency, unless it is sent on request or reads what a step that is not chosen captures.
        void Add(int index)
        {
            var missing = Uses(Steps[index]).Where(used => !chosen.Contains(used)).Distinct().Order().ToList();
            if (Steps[index].OnRequest)
            {
                leftOut[index] = "on request";
            }
            else if (missing.Count > 0)
            {
                leftOut[index] = "needs " + string.Join(" ", missing.Select(used => Steps[used].Number));
            }
            else
            {
                chosen.Add(index);
            }
        }
    }

    private static IEnumerable<GatewayHandle> Watched(ProbeStep step)
    {
        if (step.Dispatches is { } dispatches)
        {
            yield return dispatches.Handle;
        }

        if (step.Human?.Completion.Handle is { } handle)
        {
            yield return handle;
        }
    }

    // The steps whose captures a request reads.
    private static IEnumerable<int> Uses(ProbeStep step)
    {
        if (step.Request is not { } request)
        {
            return [];
        }

        var references = request
            .Route.Parts.OfType<RoutePart.Reference>()
            .Select(part => part.Value)
            .Concat(request.Body?.References ?? [])
            .Concat((request.RefQuery ?? []).Select(pair => pair.Value))
            .Concat(step.Needs ?? []);
        return references
            .Where(reference => reference.Kind == RefKind.Captured)
            .Select(reference => reference.DefinedAt)
            .Concat(request.Route.Parts.OfType<RoutePart.Secret>().Select(part => part.Value.DefinedAt))
            .Where(index => index >= 0);
    }

    /// <summary>The selection tokens that match no step.</summary>
    public IReadOnlyList<string> UnknownSteps(IReadOnlyList<string>? selection) =>
        selection is null ? [] : [.. selection.Where(token => !Steps.Any(step => Matches(step.Number, token)))];

    private static bool Matches(string number, string token) =>
        string.Equals(number, token, StringComparison.Ordinal) || number.StartsWith(token + ".", StringComparison.Ordinal);
}
