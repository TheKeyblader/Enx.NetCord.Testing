using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>Declares fixtures, costs and steps of one scenario. It never reads the configuration or the network.</summary>
internal sealed partial class ScenarioBuilder
{
    private readonly List<SetupResource> _setup = new();
    private readonly List<Substitution> _replaces = new();
    private readonly List<Cost> _costs = new();
    private readonly List<string> _deviations = new();
    private readonly List<StepBuilder> _builders = new();
    private readonly Dictionary<string, int> _labelCounts = new(StringComparer.Ordinal);

    /// <summary>Plain references the plan was given (kept to compute the requirements).</summary>
    private readonly Dictionary<string, Ref> _configured = new(StringComparer.Ordinal);

    /// <summary>A configured guild, by its alias (<c>G1</c>).</summary>
    public Ref Guild(string alias) => Configured("Guilds", alias, "$" + alias);

    /// <summary>A configured channel, by its alias (<c>CH1</c>).</summary>
    public Ref Channel(string alias) => Configured("Channels", alias, "$" + alias);

    /// <summary>A configured user (<c>Operator</c>, <c>Second</c>, <c>OtherBot</c>).</summary>
    public Ref User(string alias) => Configured("Users", alias, "$" + alias);

    /// <summary>The application (<c>$APP</c>).</summary>
    public Ref Application { get; } = new(RefKind.Application, "$APP", "ApplicationId");

    /// <summary>The bot user; the pre-flight checks read its ID.</summary>
    public Ref Bot { get; } = new(RefKind.Bot, "$BOT");

    /// <summary>The snowflake <c>1</c>: a resource that does not exist.</summary>
    public Ref Unknown { get; } = new(RefKind.Unknown, "1");

    /// <summary>
    /// Creates a text channel named <c>probe-…</c> before step 1 and registers its deletion. <paramref name="replaces"/>
    /// names the placeholder of the procedure it stands for (<c>CH1</c>): that is the general substitution, not a deviation.
    /// </summary>
    public Ref TempTextChannel(Ref guild, string purpose, string? replaces = null)
    {
        EnsureGuildAlias(guild);
        if (!Purpose().IsMatch(purpose))
        {
            throw new ScenarioException($"Purpose '{purpose}' must be lowercase letters, digits and hyphens.");
        }

        var reference = new Ref(RefKind.Temporary, NextLabel("channel"));
        var create = new ProbeRequestSpec(
            HttpMethod.Post,
            ProbeRoute.From("/guilds/", guild, "/channels"),
            ProbeJson.FromLiteral($$"""{"name":"probe-{{purpose}}-<run>","type":0}"""),
            ProbeAuth.Bot,
            [],
            [],
            false);
        var cleanup = new ProbeRequestSpec(
            HttpMethod.Delete,
            ProbeRoute.From("/channels/", reference),
            null,
            ProbeAuth.Bot,
            [],
            [],
            false);
        create.Route.Validate();
        cleanup.Route.Validate();
        _setup.Add(new SetupResource("channel", reference, create, "id", cleanup));
        if (replaces is not null)
        {
            _replaces.Add(new Substitution(replaces, reference));
        }

        return reference;
    }

    /// <summary>Declares what the tool cannot derive from the plan: quotas and destructive effects.</summary>
    public void Costs(params Cost[] costs) => _costs.AddRange(costs);

    /// <summary>Records how the scenario departs from the procedure of the point.</summary>
    public void Deviation(string note) => _deviations.Add(note);

    /// <summary>Adds a step numbered like the procedure (<c>"3"</c>, <c>"1.a"</c>).</summary>
    public StepBuilder Step(string number, string title)
    {
        if (!StepNumber().IsMatch(number))
        {
            throw new ScenarioException($"Step number '{number}' must look like '3', '1.a' or '2.connect'.");
        }

        if (_builders.Any(b => b.Number == number))
        {
            throw new ScenarioException($"Step '{number}' is declared twice.");
        }

        var builder = new StepBuilder(this, number, title, _builders.Count);
        _builders.Add(builder);
        return builder;
    }

    /// <summary>Builds the immutable plan.</summary>
    internal ProbePlan Build(string id, string title)
    {
        var steps = _builders.Select(b => b.Build()).ToList();
        var requires = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var reference in AllReferences(steps))
        {
            if (reference.ConfigurationKey is { } key)
            {
                requires.Add(key);
            }
        }

        foreach (var setup in _setup)
        {
            foreach (var reference in setup.Create.Route.Parts.OfType<RoutePart.Reference>().Select(r => r.Value))
            {
                if (reference.ConfigurationKey is { } key)
                {
                    requires.Add(key);
                }
            }
        }

        return new ProbePlan(id, title, [.. requires], [.. _replaces], [.. _costs], [.. _deviations], [.. _setup], steps);
    }

    internal string NextLabel(string kind)
    {
        _labelCounts[kind] = _labelCounts.GetValueOrDefault(kind) + 1;
        var count = _labelCounts[kind];
        return count == 1 ? "{" + kind + "}" : "{" + kind + count + "}";
    }

    private Ref Configured(string section, string alias, string label)
    {
        if (!Alias().IsMatch(alias))
        {
            throw new ScenarioException($"Alias '{alias}' must be letters and digits.");
        }

        var key = section + ":" + alias;
        if (!_configured.TryGetValue(key, out var reference))
        {
            reference = new Ref(RefKind.Configured, label, key);
            _configured[key] = reference;
        }

        return reference;
    }

    private static void EnsureGuildAlias(Ref guild)
    {
        if (guild.Kind != RefKind.Configured || guild.ConfigurationKey?.StartsWith("Guilds:", StringComparison.Ordinal) != true)
        {
            throw new ScenarioException($"A temporary channel needs a configured guild, not {guild.Label}.");
        }
    }

    private static IEnumerable<Ref> AllReferences(IEnumerable<ProbeStep> steps)
    {
        foreach (var step in steps)
        {
            if (step.Request is { } request)
            {
                foreach (var reference in request.Route.Parts.OfType<RoutePart.Reference>().Select(r => r.Value))
                {
                    yield return reference;
                }

                if (request.Body is { } body)
                {
                    foreach (var reference in body.References)
                    {
                        yield return reference;
                    }
                }

                foreach (var (_, reference) in request.RefQuery ?? [])
                {
                    yield return reference;
                }
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9]+(\.[A-Za-z0-9]+)?$")]
    private static partial Regex StepNumber();

    [GeneratedRegex(@"^[A-Za-z0-9]+$")]
    private static partial Regex Alias();

    [GeneratedRegex(@"^[a-z0-9-]+$")]
    private static partial Regex Purpose();
}

/// <summary>Builds one step.</summary>
internal sealed partial class StepBuilder
{
    private readonly ScenarioBuilder _scenario;
    private readonly int _index;
    private readonly List<CaptureSpec> _captures = new();
    private readonly List<ObserveSpec> _observes = new();
    private readonly List<KeyValuePair<string, string>> _query = new();
    private readonly List<KeyValuePair<string, Ref>> _refQuery = new();
    private readonly List<KeyValuePair<string, string>> _headers = new();
    private StepTrigger? _trigger;
    private HttpMethod? _method;
    private ProbeRoute? _route;
    private ProbeJson? _body;
    private string? _rawBody;
    private ProbeAuth _auth = ProbeAuth.Bot;
    private RestExpectation? _expectation;
    private TimeSpan _wait;
    private string? _reason;
    private bool _keepAllowedMentions;
    private ProbeRequestSpec? _cleanup;

    internal StepBuilder(ScenarioBuilder scenario, string number, string title, int index)
    {
        _scenario = scenario;
        Number = number;
        Title = title;
        _index = index;
    }

    /// <summary>The number of the step, as in the procedure.</summary>
    public string Number { get; }

    /// <summary>The short title shown by <c>plan</c>.</summary>
    public string Title { get; }

    /// <summary>A raw REST request.</summary>
    public StepBuilder Rest(HttpMethod method, ProbeRoute route, ProbeAuth auth = ProbeAuth.Bot)
    {
        SetTrigger(StepTrigger.Rest);
        route.Validate();
        CheckDefined(route.Parts.OfType<RoutePart.Reference>().Select(r => r.Value));
        foreach (var secret in route.Parts.OfType<RoutePart.Secret>().Select(s => s.Value))
        {
            if (secret.DefinedAt >= _index)
            {
                throw new ScenarioException($"Step {Number} uses the secret {secret.Label} before the step that captures it.");
            }
        }

        _method = method;
        _route = route;
        _auth = auth;
        return this;
    }

    /// <summary>A real, announced wait.</summary>
    public StepBuilder Wait(TimeSpan duration, string reason)
    {
        SetTrigger(StepTrigger.Wait);
        if (duration <= TimeSpan.Zero)
        {
            throw new ScenarioException($"Step {Number}: a wait must be positive.");
        }

        _wait = duration;
        _reason = reason;
        return this;
    }

    /// <summary>A step of the procedure the tool does not perform, with the reason.</summary>
    public StepBuilder NotAutomated(string reason)
    {
        SetTrigger(StepTrigger.NotAutomated);
        _reason = reason;
        return this;
    }

    /// <summary>The JSON body of the request.</summary>
    public StepBuilder Json(ProbeJson body)
    {
        body.ParseForPlan();
        CheckDefined(body.References);
        _body = body;
        return this;
    }

    /// <summary>
    /// A body sent exactly as written, which need not be JSON (<c>{</c>): for the step whose point is a malformed body. It
    /// takes no reference and no run placeholder, and nothing is added to it (no <c>allowed_mentions</c>).
    /// </summary>
    public StepBuilder RawBody(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (LongDigits().IsMatch(text))
        {
            throw new ScenarioException($"Step {Number}: a raw body has a literal ID (15 digits or more).");
        }

        _rawBody = text;
        return this;
    }

    /// <summary>A query parameter.</summary>
    public StepBuilder Query(string name, string value)
    {
        if (LooksLikeSnowflake().IsMatch(value))
        {
            throw new ScenarioException($"Step {Number}: query value '{value}' looks like an ID; IDs come from references only.");
        }

        _query.Add(new(name, value));
        return this;
    }

    /// <summary>A query parameter whose value is an identifier (<c>around</c>, <c>before</c>): a reference, never a literal ID.</summary>
    public StepBuilder Query(string name, Ref value)
    {
        CheckDefined([value]);
        _refQuery.Add(new(name, value));
        return this;
    }

    /// <summary>A request header from the inclusion list (<c>X-Audit-Log-Reason</c>, <c>X-Discord-Locale</c>…).</summary>
    public StepBuilder Header(string name, string value)
    {
        if (name is not ("X-Audit-Log-Reason" or "X-Discord-Locale" or "Accept-Language"))
        {
            throw new ScenarioException($"Step {Number}: header '{name}' is not allowed; the tool sends X-Audit-Log-Reason, X-Discord-Locale and Accept-Language only.");
        }

        _headers.Add(new(name, value));
        return this;
    }

    /// <summary>Does not add the default <c>allowed_mentions: {"parse": []}</c> (only for the step that tests mentions).</summary>
    public StepBuilder KeepAllowedMentions()
    {
        _keepAllowedMentions = true;
        return this;
    }

    /// <summary>
    /// Registers a request for the cleanup, run (in reverse order, in a <c>finally</c>) once this step has succeeded and its
    /// captures are known. The route may use a reference this very step captures.
    /// </summary>
    public StepBuilder Cleanup(HttpMethod method, ProbeRoute route)
    {
        route.Validate();
        foreach (var reference in route.Parts.OfType<RoutePart.Reference>().Select(r => r.Value))
        {
            if (reference.Kind == RefKind.Captured && reference.DefinedAt > _index)
            {
                throw new ScenarioException($"Step {Number}: the cleanup uses {reference.Label} before the step that captures it.");
            }
        }

        _cleanup = new ProbeRequestSpec(method, route, null, ProbeAuth.Bot, [], [], false);
        return this;
    }

    /// <summary>Keeps the string at <paramref name="path"/> of the response as an identifier.</summary>
    public StepBuilder Capture(string path, out Ref value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        value = new Ref(RefKind.Captured, "{" + CleanName(name) + "}", definedAt: _index);
        _captures.Add(new CaptureSpec(path, value, null));
        return this;
    }

    /// <summary>
    /// Keeps the string at <paramref name="path"/> of the response as an identifier, <b>only when the request created
    /// something</b> (a 2xx). A refusal is the expected result of such a step, not a failed capture: the reference exists so
    /// that <see cref="Cleanup"/> can remove the resource if Discord created it after all.
    /// </summary>
    public StepBuilder CaptureIfCreated(string path, out Ref value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        value = new Ref(RefKind.Captured, "{" + CleanName(name) + "}", definedAt: _index);
        _captures.Add(new CaptureSpec(path, value, null, OnlyIfCreated: true));
        return this;
    }

    /// <summary>Keeps the string at <paramref name="path"/> of the response as a secret (registered for redaction before it is journaled).</summary>
    public StepBuilder CaptureSecret(string path, string kind, out SecretRef value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        value = new SecretRef(kind, "{" + CleanName(name) + "}", definedAt: _index);
        _captures.Add(new CaptureSpec(path, null, value));
        return this;
    }

    /// <summary>Records the value at <paramref name="path"/> without expecting anything (<c>$</c> is the whole body).</summary>
    public StepBuilder Observe(string name, string path)
    {
        _observes.Add(new ObserveSpec(name, path));
        return this;
    }

    /// <summary>The expected result of the request.</summary>
    public StepBuilder Expect(RestExpectation expectation)
    {
        _expectation = expectation;
        foreach (var reference in expectation.Body.Select(b => b.Value).OfType<JsonExpectation.IsReference>().Select(r => r.Reference))
        {
            CheckDefined([reference]);
        }

        return this;
    }

    internal ProbeStep Build()
    {
        if (_trigger is null)
        {
            throw new ScenarioException($"Step {Number} has no trigger (Rest, Wait or NotAutomated).");
        }

        if (_trigger != StepTrigger.Rest && (_expectation is not null || _captures.Count > 0 || _observes.Count > 0 || _body is not null || _rawBody is not null))
        {
            throw new ScenarioException($"Step {Number}: only a Rest step takes a body, captures, observations or an expectation.");
        }

        if (_body is not null && _rawBody is not null)
        {
            throw new ScenarioException($"Step {Number}: a step has a JSON body or a raw body, not both.");
        }

        ProbeRequestSpec? request = null;
        if (_trigger == StepTrigger.Rest)
        {
            request = new ProbeRequestSpec(_method!, _route!, _body, _auth, [.. _query], [.. _headers], _keepAllowedMentions, _rawBody, [.. _refQuery]);
        }

        if (_cleanup is not null && _trigger != StepTrigger.Rest)
        {
            throw new ScenarioException($"Step {Number}: only a Rest step registers a cleanup.");
        }

        return new ProbeStep(Number, Title, _trigger.Value, request, _expectation, [.. _captures], [.. _observes], _wait, _reason, _cleanup);
    }

    private void SetTrigger(StepTrigger trigger)
    {
        if (_trigger is not null)
        {
            throw new ScenarioException($"Step {Number} has two triggers ({_trigger} and {trigger}); a step has at most one.");
        }

        _trigger = trigger;
    }

    private void CheckDefined(IEnumerable<Ref> references)
    {
        foreach (var reference in references)
        {
            if (reference.Kind == RefKind.Captured && reference.DefinedAt >= _index)
            {
                throw new ScenarioException($"Step {Number} uses {reference.Label} before the step that captures it.");
            }
        }
    }

    private static string CleanName(string? expression)
    {
        var text = expression ?? "value";
        var last = text.Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "value";
        return last;
    }

    [GeneratedRegex(@"^\d{15,}$")]
    private static partial Regex LooksLikeSnowflake();

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LongDigits();
}
