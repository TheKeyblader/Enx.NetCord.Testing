using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>Declares fixtures, costs and steps of one scenario. It never reads the configuration or the network.</summary>
internal sealed partial class ScenarioBuilder
{
    private readonly List<SetupResource> _setup = new();
    private readonly List<Substitution> _replaces = new();
    private readonly List<Cost> _costs = new();
    private readonly List<(string Step, Cost Cost)> _stepCosts = new();
    private readonly List<string> _deviations = new();
    private readonly List<StepBuilder> _builders = new();
    private readonly Dictionary<string, int> _labelCounts = new(StringComparer.Ordinal);
    private readonly List<GatewayHandle> _gateways = new();
    private readonly List<RawGatewayHandle> _rawGateways = new();
    private readonly List<ManualUndo> _undos = new();
    private readonly List<Ref> _shardGuilds = new();
    private readonly SortedSet<string> _guildsWithoutBot = new(StringComparer.Ordinal);
    private readonly HashSet<string> _optional = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mandatory = new(StringComparer.Ordinal);

    /// <summary>Plain references the plan was given (kept to compute the requirements).</summary>
    private readonly Dictionary<string, Ref> _configured = new(StringComparer.Ordinal);

    /// <summary>A configured guild, by its alias (<c>G1</c>).</summary>
    public Ref Guild(string alias) => Configured("Guilds", alias, "$" + alias);

    /// <summary>
    /// A configured guild the bot must <b>not</b> be a member of when the run starts (<c>$G2</c>): <c>run</c> refuses the plan
    /// otherwise. Every other guild a plan requires is one the bot must be a member of.
    /// </summary>
    public Ref GuildWithoutBot(string alias)
    {
        var reference = Guild(alias);
        _guildsWithoutBot.Add(reference.ConfigurationKey!);
        return reference;
    }

    /// <summary>A configured channel, by its alias (<c>CH1</c>).</summary>
    public Ref Channel(string alias) => Mandatory(Configured("Channels", alias, "$" + alias));

    /// <summary>A configured user (<c>Operator</c>, <c>Second</c>, <c>OtherBot</c>).</summary>
    public Ref User(string alias) => Mandatory(Configured("Users", alias, "$" + alias));

    /// <summary>
    /// A configured channel the run does <b>not</b> require: without its key, the steps that send it are inconclusive and the
    /// rest of the scenario runs. For a resource that only a human can create (a media channel). A key that is set is
    /// validated and guarded like any other.
    /// </summary>
    public Ref OptionalChannel(string alias) => Optional(Configured("Channels", alias, "$" + alias));

    /// <summary>A configured user the run does <b>not</b> require, like <see cref="OptionalChannel"/>.</summary>
    public Ref OptionalUser(string alias) => Optional(Configured("Users", alias, "$" + alias));

    /// <summary>
    /// A configured sticker the run does <b>not</b> require, like <see cref="OptionalChannel"/>: one a human knows the ID of (a
    /// sticker of a guild without the bot).
    /// </summary>
    public Ref OptionalSticker(string alias) => Optional(Configured("Stickers", alias, "$" + alias));

    private Ref Mandatory(Ref reference) => Declare(reference, _mandatory, other: _optional);

    private Ref Optional(Ref reference) => Declare(reference, _optional, other: _mandatory);

    // A key is one or the other: asked both ways, the plan would not say whether the run refuses to start without it.
    private static Ref Declare(Ref reference, HashSet<string> declared, HashSet<string> other)
    {
        var key = reference.ConfigurationKey!;
        if (other.Contains(key))
        {
            throw new ScenarioException($"'{key}' is asked both as a required key and as an optional one.");
        }

        declared.Add(key);
        return reference;
    }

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
            false
        );
        var cleanup = new ProbeRequestSpec(HttpMethod.Delete, ProbeRoute.From("/channels/", reference), null, ProbeAuth.Bot, [], [], false);
        create.Route.Validate();
        cleanup.Route.Validate();
        _setup.Add(new SetupResource("channel", reference, create, "id", cleanup, $"#probe-{purpose}-<run>"));
        if (replaces is not null)
        {
            _replaces.Add(new Substitution(replaces, reference));
        }

        return reference;
    }

    /// <summary>
    /// A configured guild the bot is in and that maps to <paramref name="shard"/> of <paramref name="of"/> shards
    /// (<c>(guild_id &gt;&gt; 22) % of</c>), chosen among the whitelist at run time. The steps that use it are inconclusive when
    /// none fits.
    /// </summary>
    public Ref GuildOnShard(int shard, int of)
    {
        if (of < 1 || shard < 0 || shard >= of)
        {
            throw new ScenarioException($"Shard {shard} of {of} does not exist.");
        }

        var reference = new Ref(RefKind.ShardGuild, $"$G[shard {shard} of {of}]", shard: shard, shardCount: of);
        _shardGuilds.Add(reference);
        return reference;
    }

    /// <summary>
    /// Creates a message of the bot in <paramref name="channel"/> before step 1 (<c>$M</c> of the procedure) and registers its
    /// deletion. The channel is a temporary or a configured one.
    /// </summary>
    public Ref TempMessage(Ref channel, string content)
    {
        if (
            channel.Kind != RefKind.Temporary
            && !(channel.Kind == RefKind.Configured && channel.ConfigurationKey?.StartsWith("Channels:", StringComparison.Ordinal) == true)
        )
        {
            throw new ScenarioException($"A temporary message needs a temporary or a configured channel, not {channel.Label}.");
        }

        var reference = new Ref(RefKind.Temporary, NextLabel("message"));
        var create = new ProbeRequestSpec(
            HttpMethod.Post,
            ProbeRoute.From("/channels/", channel, "/messages"),
            ProbeJson.FromLiteral(new System.Text.Json.Nodes.JsonObject { ["content"] = content }.ToJsonString()),
            ProbeAuth.Bot,
            [],
            [],
            false
        );
        var cleanup = new ProbeRequestSpec(
            HttpMethod.Delete,
            ProbeRoute.From("/channels/", channel, "/messages/", reference),
            null,
            ProbeAuth.Bot,
            [],
            [],
            false
        );
        create.Route.Validate();
        cleanup.Route.Validate();
        _setup.Add(new SetupResource("message", reference, create, "id", cleanup));
        return reference;
    }

    /// <summary>
    /// Creates a slash command <c>probe-…</c> of a configured guild before step 1, deletes it at cleanup (<c>sweep</c> finds it
    /// otherwise) and declares the quota it consumes. <paramref name="options"/> is the JSON array of its options;
    /// <paramref name="purpose"/> starts with the number of the point (<c>ur005</c>), without which <c>sweep</c> leaves the command,
    /// and tells two commands of a plan apart. A human step names it <c>/probe-…</c> to the user.
    /// </summary>
    public Ref TempGuildCommand(Ref guild, string purpose, string? options = null)
    {
        EnsureGuildAlias(guild);
        if (!Purpose().IsMatch(purpose))
        {
            throw new ScenarioException($"Purpose '{purpose}' must be lowercase letters, digits and hyphens.");
        }

        var name = $"probe-{purpose}-<run>";
        if (_setup.Any(s => s.Display == "/" + name))
        {
            throw new ScenarioException($"Two commands are named {name}: give them different purposes.");
        }

        if (options is not null && (LiteralId().IsMatch(options) || !IsJsonArray(options)))
        {
            throw new ScenarioException("The options of a command are a JSON array without any literal ID.");
        }

        var body = $$"""{"name":"{{name}}","description":"Temporary command of the probe","type":1""";
        body += options is null ? "}" : ",\"options\":" + options + "}";

        var reference = new Ref(RefKind.Temporary, NextLabel("command"));
        var create = new ProbeRequestSpec(
            HttpMethod.Post,
            ProbeRoute.From("/applications/", Application, "/guilds/", guild, "/commands"),
            ProbeJson.FromLiteral(body),
            ProbeAuth.Bot,
            [],
            [],
            false
        );
        var cleanup = new ProbeRequestSpec(
            HttpMethod.Delete,
            ProbeRoute.From("/applications/", Application, "/guilds/", guild, "/commands/", reference),
            null,
            ProbeAuth.Bot,
            [],
            [],
            false
        );
        create.Route.Validate();
        cleanup.Route.Validate();
        _setup.Add(new SetupResource("command", reference, create, "id", cleanup, "/" + name));
        _costs.Add(Cost.Quota("application-command creates", 1, "200 per day per guild"));
        return reference;
    }

    /// <summary>
    /// Creates a message command <c>probe-…</c> (type 3: <c>Apps</c> in the menu of a message) of a configured guild before step 1,
    /// deletes it at cleanup and declares the quota it consumes, like <see cref="TempGuildCommand"/>. A human step names it
    /// <c>probe-…</c>.
    /// </summary>
    public Ref TempMessageCommand(Ref guild, string purpose)
    {
        var name = TemporaryName(guild, purpose);
        var reference = new Ref(RefKind.Temporary, NextLabel("command"));
        AddSetup(
            "command",
            reference,
            ProbeRoute.From("/applications/", Application, "/guilds/", guild, "/commands"),
            $$"""{"name":"{{name}}","type":3}""",
            ProbeRoute.From("/applications/", Application, "/guilds/", guild, "/commands/", reference),
            name
        );
        _costs.Add(Cost.Quota("application-command creates", 1, "200 per day per guild"));
        return reference;
    }

    /// <summary>
    /// Creates a mentionable role <c>probe-…</c> without any permission before step 1 and deletes it at cleanup. A human step names
    /// it <c>@probe-…</c>.
    /// </summary>
    public Ref TempRole(Ref guild, string purpose)
    {
        var name = TemporaryName(guild, purpose);
        var reference = new Ref(RefKind.Temporary, NextLabel("role"));
        AddSetup(
            "role",
            reference,
            ProbeRoute.From("/guilds/", guild, "/roles"),
            $$"""{"name":"{{name}}","permissions":"0","mentionable":true}""",
            ProbeRoute.From("/guilds/", guild, "/roles/", reference),
            "@" + name
        );
        return reference;
    }

    private string TemporaryName(Ref guild, string purpose)
    {
        EnsureGuildAlias(guild);
        if (!Purpose().IsMatch(purpose))
        {
            throw new ScenarioException($"Purpose '{purpose}' must be lowercase letters, digits and hyphens.");
        }

        return $"probe-{purpose}-<run>";
    }

    private void AddSetup(string kind, Ref reference, ProbeRoute createRoute, string body, ProbeRoute deleteRoute, string display)
    {
        if (_setup.Any(s => s.Display == display))
        {
            throw new ScenarioException($"Two resources are named {display}: give them different purposes.");
        }

        var create = new ProbeRequestSpec(HttpMethod.Post, createRoute, ProbeJson.FromLiteral(body), ProbeAuth.Bot, [], [], false);
        var cleanup = new ProbeRequestSpec(HttpMethod.Delete, deleteRoute, null, ProbeAuth.Bot, [], [], false);
        create.Route.Validate();
        cleanup.Route.Validate();
        _setup.Add(new SetupResource(kind, reference, create, "id", cleanup, display));
    }

    private static bool IsJsonArray(string text)
    {
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonArray;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>Declares a NetCord Gateway client behind the capturing transport. Nothing connects until a <c>Connect</c> step.</summary>
    public GatewayHandle Gateway(string label, GatewayIntents intents, int shards = 1)
    {
        CheckLabel(label);
        if (shards < 1 || shards > 16)
        {
            throw new ScenarioException($"Gateway '{label}': {shards} shards is outside 1 to 16.");
        }

        var handle = new GatewayHandle(label, intents, shards);
        _gateways.Add(handle);
        return handle;
    }

    /// <summary>Declares a raw WebSocket connection (the protocol points), opened by the exchange that calls <c>Open</c>.</summary>
    public RawGatewayHandle RawGateway(string label, RawHeartbeat heartbeat = RawHeartbeat.AutomaticBetweenExchanges)
    {
        CheckLabel(label);
        var handle = new RawGatewayHandle(label, heartbeat);
        _rawGateways.Add(handle);
        return handle;
    }

    private void CheckLabel(string label)
    {
        if (!Alias().IsMatch(label))
        {
            throw new ScenarioException($"Gateway label '{label}' must be letters and digits.");
        }

        if (_gateways.Any(g => g.Label == label) || _rawGateways.Any(g => g.Label == label))
        {
            throw new ScenarioException($"Gateway label '{label}' is declared twice.");
        }
    }

    internal bool Declares(GatewayHandle handle) => _gateways.Contains(handle);

    internal bool Declares(RawGatewayHandle handle) => _rawGateways.Contains(handle);

    /// <summary>
    /// Declares something a human gesture of the run leaves behind. It is listed once the run asks for a step that
    /// <see cref="StepBuilder.Leaves"/> it, until a step shows it undone. <paramref name="first"/> puts it on top of the list.
    /// </summary>
    public ManualUndo UndoByHand(string gesture, bool first = false) => Declare(gesture, first, prepared: false);

    /// <summary>
    /// Declares the undoing of a preparation the user makes before the run: the tool cannot know whether it was made, so it is
    /// listed from the start of the run.
    /// </summary>
    public ManualUndo UndoPreparationByHand(string gesture, bool first = false) => Declare(gesture, first, prepared: true);

    private ManualUndo Declare(string gesture, bool first, bool prepared)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gesture);
        if (LiteralId().IsMatch(gesture))
        {
            throw new ScenarioException("What is to be undone by hand names things by alias, without any literal ID.");
        }

        var undo = new ManualUndo(_undos.Count + 1, gesture, first, prepared);
        _undos.Add(undo);
        return undo;
    }

    private IEnumerable<Cost> StepCosts(string number) => _stepCosts.Where(c => c.Step == number).Select(c => c.Cost);

    internal bool Declares(ManualUndo undo) => _undos.Any(declared => ReferenceEquals(declared, undo));

    /// <summary>
    /// Declares what the tool cannot derive from the plan and that stands whatever the selection of steps: what the preparation spends
    /// or loses, and the notes.
    /// </summary>
    public void Costs(params Cost[] costs) => _costs.AddRange(costs);

    /// <summary>
    /// What each of these steps costs, counted only in a run that includes it: the amounts of a quota add up, and a destructive effect
    /// named by several steps is written once. Name every step that can cause the effect.
    /// </summary>
    public void CostsOf(Cost cost, params string[] steps)
    {
        if (steps.Length == 0)
        {
            throw new ScenarioException("CostsOf(…) names the steps that cause the cost.");
        }

        _stepCosts.AddRange(steps.Select(step => (step, cost)));
    }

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
        var steps = GatewayScope.Validate([.. _builders.Select(b => b.Build(StepCosts(b.Number)))]);
        if (_stepCosts.Find(c => _builders.All(b => b.Number != c.Step)) is { Step: { } unknown })
        {
            throw new ScenarioException($"A cost names step '{unknown}', which is not declared.");
        }

        var requires = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            // Only the gesture of a configured account counts, so the account of a human step is a requirement.
            if (step.Human is { Completion: not EnterCompletion } human)
            {
                var actor = "Users:" + human.Completion.Actor;
                // Else the removal of the optional keys below would drop it, and the run would start without the account.
                if (_optional.Contains(actor))
                {
                    throw new ScenarioException($"'{actor}' is asked both by a gesture, which requires it, and as an optional key.");
                }

                requires.Add(actor);
            }
        }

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

        requires.ExceptWith(_optional);
        CheckGuards(id, steps);
        CheckUndos(steps);
        return new ProbePlan(
            id,
            title,
            [.. requires],
            [.. _replaces],
            [.. _costs],
            [.. _deviations],
            [.. _setup],
            steps,
            [.. _gateways],
            [.. _rawGateways],
            [.. _guildsWithoutBot],
            [.. _undos]
        )
        {
            OptionalGuilds = [.. _optional.Where(key => key.StartsWith("Guilds:", StringComparison.Ordinal)).Order(StringComparer.Ordinal)],
            ShardGuilds = [.. _shardGuilds],
        };
    }

    // An entry that no step leaves would never be listed: the scenario believes it is, and it is not.
    private void CheckUndos(IReadOnlyList<ProbeStep> steps)
    {
        var forgotten = _undos.FirstOrDefault(undo => !undo.Prepared && !steps.Any(s => s.Undos?.Leaves.Contains(undo) == true));
        if (forgotten is not null)
        {
            throw new ScenarioException($"No step leaves '{forgotten.Gesture}': declare it with Leaves, or as a preparation.");
        }
    }

    // The guards that do not depend on a run (ADR 0015, amendment 15F): an exception outside the closed list, and a message the guard
    // would surely refuse, are plan errors, seen by `plan`.
    private void CheckGuards(string id, IReadOnlyList<ProbeStep> steps)
    {
        foreach (var setup in _setup)
        {
            CheckMentions($"The setup of {setup.Reference.Label}", setup.Create);
        }

        foreach (var step in steps)
        {
            var where = $"Step {step.Number}";
            if (step.Request?.Exemption is { } exemption && !GuardExceptions.Allows(id, step.Number, exemption.Kind))
            {
                throw new ScenarioException(
                    $"{where}: {id} is not in the closed list of exceptions for {exemption.Kind} (ADR 0015, amendment 15F)."
                );
            }

            ProbeRequestSpec?[] requests = [step.Request, step.Cleanup, .. step.Series?.PerItem ?? []];
            foreach (var request in requests)
            {
                if (request is not null)
                {
                    CheckMentions(where, request);
                }
            }
        }
    }

    private static void CheckMentions(string where, ProbeRequestSpec spec)
    {
        // The mention of an account, even inert, only goes where the exception of that step names it.
        var named = spec.Exemption?.Kind == GuardExceptionKind.RealMentions ? spec.Exemption.Accounts : [];
        if (spec.Body?.Mentions.FirstOrDefault(account => named.All(n => n.ConfigurationKey != account.ConfigurationKey)) is { } stranger)
        {
            throw new ScenarioException($"{where}: the mention of {stranger.Label} needs RealMentions for that account on this request.");
        }

        if (MessageRoutes.Classify(spec.Method, spec.Route.Template) is not { } route)
        {
            return;
        }

        var text = spec.RawBytes is { } bytes ? System.Text.Encoding.UTF8.GetString([.. bytes.Content]) : spec.RawBody;
        if (spec.Body is { } body)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(body.Render(PlanSnowflake));
            text = RequestDefaults
                .WithAllowedMentions(spec.Method, spec.Route.Template, node, spec.KeepAllowedMentions)
                ?.ToJsonString(Unescaped);
        }

        IReadOnlySet<string>? mentionable =
            spec.Exemption?.Kind == GuardExceptionKind.RealMentions
                ? spec.Exemption.Accounts.Select(PlanSnowflake).ToHashSet(StringComparer.Ordinal)
                : null;
        var selfReply = spec.Exemption?.Kind == GuardExceptionKind.SelfReply;
        if (MessageGuard.Refusal(route, GuardPayload.Of(text), mentionable, null, selfReply) is { } refusal)
        {
            throw new ScenarioException($"{where}: the guard would refuse this request: {refusal}.");
        }
    }

    // Stand-ins for the IDs a plan does not know, one per account a mention may name.
    private static string PlanSnowflake(Ref reference) =>
        reference.ConfigurationKey switch
        {
            "Users:Operator" => "900000000000000001",
            "Users:Second" => "900000000000000002",
            _ => "900000000000000000",
        };

    private static readonly System.Text.Json.JsonSerializerOptions Unescaped = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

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
        var configured =
            guild.Kind == RefKind.Configured && guild.ConfigurationKey?.StartsWith("Guilds:", StringComparison.Ordinal) == true;
        if (!configured && guild.Kind != RefKind.ShardGuild)
        {
            throw new ScenarioException($"A temporary channel needs a configured guild, not {guild.Label}.");
        }
    }

    private static IEnumerable<Ref> AllReferences(IEnumerable<ProbeStep> steps)
    {
        foreach (var step in steps)
        {
            if (step.Dispatches is { } dispatches)
            {
                foreach (var reference in dispatches.Expectation.References())
                {
                    yield return reference;
                }
            }

            if (step.Exchange is { } exchange)
            {
                foreach (
                    var reference in exchange
                        .Actions.OfType<RawAction.Send>()
                        .Select(send => send.Frame)
                        .OfType<TargetingFrame>()
                        .SelectMany(frame => frame.Data.References)
                )
                {
                    yield return reference;
                }
            }

            if (step.Human is { } human)
            {
                foreach (var reference in human.Instruction.References.Concat(human.Completion.References()))
                {
                    yield return reference;
                }
            }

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

                foreach (var reference in request.Exemption?.Accounts ?? [])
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

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LiteralId();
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
    private bool _precondition;
    private bool _onRequest;
    private readonly List<Cost> _costs = new();
    private readonly List<string> _guards = new();
    private ProbeRequestSpec? _cleanup;
    private GatewayHandle? _handle;
    private RawExchange? _exchange;
    private DispatchSpec? _dispatches;
    private int _times;
    private List<ProbeRequestSpec>? _perItem;
    private RestExpectation? _last;
    private RestExpectation? _refusal;
    private RefList? _captureList;
    private string? _captureEachPath;
    private List<ProbeRequestSpec>? _cleanupEach;
    private HumanSpec? _human;
    private SecretRef? _waitSince;
    private NetCordCall? _netCord;
    private readonly List<ProbeFile> _files = new();
    private ProbeForm? _form;
    private ProbeRawBytes? _rawBytes;
    private readonly List<Ref> _needs = new();
    private Ref? _confirms;
    private readonly List<ManualUndo> _leaves = new();
    private readonly List<ManualUndo> _undoes = new();
    private readonly List<ManualUndo> _cleanupUndoes = new();
    private GuardExemption? _exemption;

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

    /// <summary>
    /// A request written by NetCord's own client, on a client of its own built over the tool's handler: the route shown by the plan is
    /// enforced, the body is NetCord's. It takes an expectation, captures, observations and a cleanup like <see cref="Rest"/>, but no
    /// body, header or series.
    /// </summary>
    public StepBuilder NetCord(NetCordCall call)
    {
        var response = (InteractionResponseCall)call;
        Rest(HttpMethod.Post, $"/interactions/{response.Interaction}/{response.Token}/callback", ProbeAuth.None);
        if (response.WithResponse)
        {
            Query("with_response", "True");
        }

        _netCord = call;
        return this;
    }

    /// <summary>
    /// A real, announced wait. With <paramref name="since"/>, it ends <paramref name="duration"/> after the interaction that carried that
    /// token came in (the 15 minutes of a token), so that the time the other steps took counts; without that interaction, nothing is
    /// waited.
    /// </summary>
    public StepBuilder Wait(TimeSpan duration, string reason, SecretRef? since = null)
    {
        SetTrigger(StepTrigger.Wait);
        if (duration <= TimeSpan.Zero)
        {
            throw new ScenarioException($"Step {Number}: a wait must be positive.");
        }

        if (since is not null && since.DefinedAt >= _index)
        {
            throw new ScenarioException($"Step {Number} uses the secret {since.Label} before the step that captures it.");
        }

        _wait = duration;
        _reason = reason;
        _waitSince = since;
        return this;
    }

    /// <summary>A step of the procedure the tool does not perform, with the reason.</summary>
    public StepBuilder NotAutomated(string reason)
    {
        SetTrigger(StepTrigger.NotAutomated);
        _reason = reason;
        return this;
    }

    /// <summary>
    /// Asks the user for a gesture and waits for the fact that shows it (ADR 0015 section 4), 5 minutes at the most unless told
    /// otherwise; the user may skip it. The captures and observations of the step read the <c>d</c> of the dispatch that ends it.
    /// A step that only had intended dispatches takes this trigger instead of <see cref="NotAutomated"/> and keeps them.
    /// </summary>
    public StepBuilder Human(ProbeText instruction, HumanCompletion completion, TimeSpan? timeout = null)
    {
        SetTrigger(StepTrigger.Human);
        if (timeout is { } given && given <= TimeSpan.Zero)
        {
            throw new ScenarioException($"Step {Number}: a human step needs a positive delay.");
        }

        CheckDefined(instruction.References.Concat(completion.References()));
        if (completion.Handle is { } handle)
        {
            CheckDeclared(handle);
        }

        _human = new HumanSpec(instruction, completion, timeout ?? HumanSpec.DefaultTimeout);
        return this;
    }

    /// <summary>
    /// Sends the request of the step <paramref name="count"/> times in a row (251 messages): the same route, the same body. The step has
    /// one expectation for the iterations (<see cref="Expect"/>) and may have another for the last (<see cref="ExpectLast"/>).
    /// </summary>
    public StepBuilder Times(int count)
    {
        if (count < 2 || count > 1000)
        {
            throw new ScenarioException($"Step {Number}: a series repeats 2 to 1000 times, not {count}.");
        }

        if (_trigger != StepTrigger.Rest || _times != 0)
        {
            throw new ScenarioException($"Step {Number}: Times follows a single Rest.");
        }

        _times = count;
        return this;
    }

    /// <summary>
    /// Sends a request for each item of a list captured by an earlier step (<c>PUT …/pins/{item}</c> for each message).
    /// <paramref name="route"/> builds the route of one item.
    /// </summary>
    public StepBuilder ForEach(HttpMethod method, RefList items, Func<Ref, ProbeRoute> route, ProbeAuth auth = ProbeAuth.Bot)
    {
        SetTrigger(StepTrigger.Rest);
        _perItem = [];
        foreach (var item in items.Items)
        {
            var itemRoute = route(item);
            itemRoute.Validate();
            CheckDefined(itemRoute.Parts.OfType<RoutePart.Reference>().Select(r => r.Value));
            _perItem.Add(new ProbeRequestSpec(method, itemRoute, null, auth, [], [], false));
        }

        _method = method;
        _route = _perItem[0].Route;
        _auth = auth;
        _times = items.Count;
        return this;
    }

    /// <summary>
    /// Keeps the string at <paramref name="path"/> of each response that created something (a 2xx) in a list, one item per iteration. A
    /// refusal (the 51st channel of a category) is the expected result of the last iteration, not a failed capture.
    /// </summary>
    public StepBuilder CaptureEach(string path, out RefList list, [CallerArgumentExpression(nameof(list))] string? name = null)
    {
        if (_times == 0)
        {
            throw new ScenarioException($"Step {Number}: CaptureEach follows Times(n) or ForEach.");
        }

        var label = CleanName(name);
        var items = new List<Ref>();
        for (var i = 1; i <= _times; i++)
        {
            items.Add(new Ref(RefKind.Captured, $"{{{label}[{i}]}}", definedAt: _index));
        }

        list = new RefList(items);
        _captureList = list;
        _captureEachPath = path;
        return this;
    }

    /// <summary>Registers, for the cleanup, one request per captured item (deleting each channel a series created).</summary>
    public StepBuilder CleanupEach(HttpMethod method, Func<Ref, ProbeRoute> route)
    {
        if (_captureList is null)
        {
            throw new ScenarioException($"Step {Number}: CleanupEach follows CaptureEach.");
        }

        _cleanupEach = [];
        foreach (var item in _captureList.Items)
        {
            var itemRoute = route(item);
            itemRoute.Validate();
            _cleanupEach.Add(new ProbeRequestSpec(method, itemRoute, null, ProbeAuth.Bot, [], [], false));
        }

        return this;
    }

    /// <summary>
    /// Stops the series at the first request Discord refuses, judged by <paramref name="refusal"/>: for a limit whose refusals
    /// count against a quota. A series that ends without a refusal is a <c>mismatch</c>.
    /// </summary>
    public StepBuilder UntilRefused(RestExpectation refusal)
    {
        _refusal = refusal;
        return this;
    }

    /// <summary>The expectation of the last iteration of a series, when it differs from the others (the 251st pin is refused).</summary>
    public StepBuilder ExpectLast(RestExpectation expectation)
    {
        _last = expectation;
        return this;
    }

    /// <summary>Starts the NetCord client of a handle and waits for <c>READY</c> on each shard (and the <c>GUILD_CREATE</c> of its guilds). A handle connects once.</summary>
    public StepBuilder Connect(GatewayHandle gateway)
    {
        SetTrigger(StepTrigger.Connect);
        CheckDeclared(gateway);
        _handle = gateway;
        return this;
    }

    /// <summary>Closes the client of a handle (close 1000) and waits for its connections to end.</summary>
    public StepBuilder Disconnect(GatewayHandle gateway)
    {
        SetTrigger(StepTrigger.Disconnect);
        CheckDeclared(gateway);
        _handle = gateway;
        return this;
    }

    /// <summary>An exchange on a raw connection: what the tool sends and waits for.</summary>
    public StepBuilder Raw(RawGatewayHandle connection, Action<RawExchangeBuilder> exchange)
    {
        SetTrigger(StepTrigger.Raw);
        if (!_scenario.Declares(connection))
        {
            throw new ScenarioException($"Step {Number}: the raw connection '{connection.Label}' was not declared by this scenario.");
        }

        var builder = new RawExchangeBuilder(_index);
        exchange(builder);
        var actions = builder.Build();
        var capturedHere = new HashSet<Ref>();
        foreach (var action in actions)
        {
            switch (action)
            {
                case RawAction.CaptureFromLast capture:
                    capturedHere.Add(capture.Target);
                    break;
                case RawAction.Send send:
                    CheckFrame(send.Frame, capturedHere);
                    break;
            }
        }

        _exchange = new RawExchange(connection, actions);
        return this;
    }

    // A frame names an ID only through the references of a TargetingFrame; what a scenario writes as text holds none.
    private void CheckFrame(RawFrame frame, HashSet<Ref> capturedHere)
    {
        IEnumerable<string> written = [];
        switch (frame)
        {
            case BinaryFrame binary:
                CheckFrame(binary.Inner, capturedHere);
                return;
            case TargetingFrame target:
                target.Data.ParseForPlan();
                if (target.Data.Mentions.Any())
                {
                    throw new ScenarioException($"Step {Number}: a frame mentions nobody.");
                }

                CheckDefined(target.Data.References.Where(reference => !capturedHere.Contains(reference)));
                CheckCitedFields(target);
                break;
            case ResumeFrame resume:
                if (!capturedHere.Contains(resume.Session))
                {
                    CheckDefined([resume.Session]);
                }

                written = resume.Overrides.Select(o => o.Value);
                break;
            case IdentifyFrame identify:
                written = identify.Overrides.Select(o => o.Value);
                break;
            case OpFrame op:
                written = [op.DataJson];
                break;
            case TextFrame text:
                written = [text.Text];
                break;
        }

        if (written.Any(FrameTargets.HoldsLiteralId))
        {
            throw new ScenarioException(
                $"Step {Number}: a frame has a literal ID (15 digits or more): cite a Ref with Frames.Targeting (op 4 and op 8)."
            );
        }
    }

    // The fields are judged at plan time on stand-ins, one ID per reference, so that a misplaced reference is a plan error.
    private void CheckCitedFields(TargetingFrame target)
    {
        var standIns = new HashSet<string>(StringComparer.Ordinal);
        var data = target.Data.Render(reference =>
        {
            var standIn = reference.Kind == RefKind.Unknown ? "1" : (100_000_000_000_000_000L + standIns.Count).ToString("D", null);
            standIns.Add(standIn);
            return standIn;
        });
        if (FrameTargets.Refusal(target.Op, data, standIns.Contains, standIns.Contains) is { } refusal)
        {
            throw new ScenarioException($"Step {Number}: {refusal}");
        }
    }

    /// <summary>
    /// Expects a window of dispatches on a handle connected at this point of the plan. The window opens before the trigger of the
    /// step and closes after 2 s without a dispatch of its scope, 15 s at the most.
    /// </summary>
    public StepBuilder ExpectDispatches(GatewayHandle gateway, Action<DispatchWindowBuilder> window)
    {
        CheckDeclared(gateway);
        if (_dispatches is not null)
        {
            throw new ScenarioException($"Step {Number} expects dispatches twice.");
        }

        var builder = new DispatchWindowBuilder();
        window(builder);
        var expectation = builder.Build();
        CheckDefined(expectation.References());
        _dispatches = new DispatchSpec(gateway, expectation);
        return this;
    }

    /// <summary>
    /// Like <see cref="ExpectDispatches"/>, on a window opened before the trigger of the earlier step <paramref name="step"/> and judged
    /// here: for what a gesture must not (or must) bring, when only a later read proves the gesture was made. The step is
    /// <c>inconclusive</c> when the earlier one did not run.
    /// </summary>
    public StepBuilder ExpectDispatchesSince(string step, GatewayHandle gateway, Action<DispatchWindowBuilder> window)
    {
        ExpectDispatches(gateway, window);
        _dispatches = _dispatches! with { Since = step };
        return this;
    }

    private void CheckDeclared(GatewayHandle gateway)
    {
        if (!_scenario.Declares(gateway))
        {
            throw new ScenarioException($"Step {Number}: the gateway '{gateway.Label}' was not declared by this scenario.");
        }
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

    /// <summary>
    /// A body given as bytes, which need not be UTF-8, sent as <c>application/json</c>, or with <paramref name="asPayloadJson"/> as the
    /// only part of a multipart body. Only <c>POST /channels/{channel}/messages</c> takes one. The guard of the mentions reads each
    /// invalid byte as a replacement character, and Discord could remove it instead, joining what is around it: so the bytes hold no
    /// <c>@</c> and no backslash, whatever is removed from them, and no literal ID. The bytes <c>C0</c> and <c>C1</c> are refused too:
    /// they only start an overlong form of an ASCII character (<c>C1 80</c> for <c>@</c>), which a lax decoder would read.
    /// </summary>
    public StepBuilder RawBytes(byte[] body, bool asPayloadJson = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        var ascii = string.Concat(body.Where(value => value < 0x80).Select(value => (char)value));
        if (
            _rawBytes is not null
            || body.Length == 0
            || body.AsSpan().ContainsAny((byte)0xC0, (byte)0xC1)
            || ascii.Contains('@')
            || ascii.Contains('\\')
            || LongDigits().IsMatch(ascii)
        )
        {
            throw new ScenarioException($"Step {Number}: raw bytes are given once, without '@', backslash, byte C0 or C1, or literal ID.");
        }

        _rawBytes = new ProbeRawBytes([.. body], asPayloadJson);
        return this;
    }

    /// <summary>
    /// Sends files with the request, as <c>multipart/form-data</c>: <c>files[n]</c>, and the <see cref="Json"/> body as
    /// <c>payload_json</c>.
    /// </summary>
    public StepBuilder Files(params ProbeFile[] files)
    {
        if (files.Length is < 1 or > 10 || _files.Count > 0)
        {
            throw new ScenarioException($"Step {Number}: a request takes 1 to 10 files, declared once.");
        }

        _files.AddRange(files);
        return this;
    }

    /// <summary>
    /// Sends a <c>multipart/form-data</c> body of named fields and one file, instead of a JSON body: the form of a sticker creation
    /// (<c>name</c>, <c>description</c>, <c>tags</c>, <c>file</c>). Only <c>POST /guilds/{guild}/stickers</c> takes one: no route that
    /// writes a message does, so the guard of the mentions always reads JSON. A value may hold <c>&lt;run&gt;</c>.
    /// </summary>
    public StepBuilder Form(string fileField, ProbeFile file, params (string Name, string Value)[] fields)
    {
        var names = fields.Select(field => field.Name).Append(fileField).ToList();
        if (
            _form is not null
            || names.Distinct(StringComparer.Ordinal).Count() != names.Count
            || names.Any(name => !FieldName().IsMatch(name) || name == "payload_json")
        )
        {
            throw new ScenarioException($"Step {Number}: a form is declared once, with distinct field names, none of them payload_json.");
        }

        if (fields.Any(field => LongDigits().IsMatch(field.Value)))
        {
            throw new ScenarioException($"Step {Number}: a form field has a literal ID (15 digits or more).");
        }

        _form = new ProbeForm([.. fields.Select(field => KeyValuePair.Create(field.Name, field.Value))], fileField, file);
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
            throw new ScenarioException(
                $"Step {Number}: header '{name}' is not allowed; the tool sends X-Audit-Log-Reason, X-Discord-Locale and Accept-Language only."
            );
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
    /// Declares the named exception that lets the message of this step mention these accounts (ADR 0015, amendment 15F): only
    /// <c>Users:Operator</c> and <c>Users:Second</c>, only on a step of the closed list (<see cref="GuardExceptions"/>).
    /// </summary>
    public StepBuilder RealMentions(params Ref[] accounts)
    {
        if (accounts.Length == 0 || accounts.Any(a => a.ConfigurationKey is not ("Users:Operator" or "Users:Second")))
        {
            throw new ScenarioException($"Step {Number}: real mentions only name Users:Operator and Users:Second.");
        }

        return Exempt(new GuardExemption(GuardExceptionKind.RealMentions, [.. accounts]));
    }

    /// <summary>
    /// Declares the named exception that opens the direct message of the bot with itself (ADR 0015, amendment 15F): the
    /// <c>recipient_id</c> of the body is <see cref="ScenarioBuilder.Bot"/>, on a step of the closed list.
    /// </summary>
    public StepBuilder SelfDirectMessage() => Exempt(new GuardExemption(GuardExceptionKind.SelfDirectMessage, []));

    /// <summary>
    /// Declares the named exception that lets the reply of this step notify the author it cites, the bot itself (ADR 0015,
    /// amendment 15G), on a step of the closed list. The guard sends it only if a <c>POST</c> of this scenario showed the cited
    /// message as written by the bot.
    /// </summary>
    public StepBuilder SelfReply() => Exempt(new GuardExemption(GuardExceptionKind.SelfReply, []));

    private StepBuilder Exempt(GuardExemption exemption)
    {
        if (_exemption is not null)
        {
            throw new ScenarioException($"Step {Number} declares two exceptions.");
        }

        _exemption = exemption;
        return this;
    }

    private void CheckExemption()
    {
        if (_trigger != StepTrigger.Rest || _netCord is not null || _times != 0 || _rawBody is not null || _files.Count != 0)
        {
            throw new ScenarioException(
                $"Step {Number}: a named exception belongs to a single Rest request with a JSON body, not a series."
            );
        }

        var kind = MessageRoutes.Classify(_method!, _route!.Template)?.Kind;
        var (fits, rule) = _exemption!.Kind switch
        {
            GuardExceptionKind.RealMentions => (
                kind is MessageRouteKind.ChannelCreate or MessageRouteKind.ChannelEdit,
                "real mentions go on POST /channels/{c}/messages or PATCH /channels/{c}/messages/{m} only."
            ),
            GuardExceptionKind.SelfReply => (
                kind == MessageRouteKind.ChannelCreate,
                "self-reply goes on POST /channels/{c}/messages only."
            ),
            _ => (
                _method == HttpMethod.Post && _route!.Template == "/users/@me/channels" && NamesTheBot(),
                "self-dm goes on POST /users/@me/channels with the bot as its recipient_id."
            ),
        };
        if (!fits)
        {
            throw new ScenarioException($"Step {Number}: {rule}");
        }
    }

    private bool NamesTheBot()
    {
        if (_body is null)
        {
            return false;
        }

        using var document = System.Text.Json.JsonDocument.Parse(
            _body.Render(reference => ReferenceEquals(reference, _scenario.Bot) ? "bot" : "other")
        );
        var root = document.RootElement;
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return false;
        }

        var recipients = root.EnumerateObject().Where(p => p.NameEquals("recipient_id")).Select(p => p.Value.ToString()).ToList();
        return recipients.Count > 0 && recipients.All(r => r == "bot");
    }

    /// <summary>
    /// Registers a request for the cleanup, run (in reverse order, in a <c>finally</c>) once this step has succeeded and its
    /// captures are known. The route (and the body, when there is one) may use a reference this very step captures. The body is
    /// for a cleanup that restores a value instead of deleting a resource (a guild setting, a timeout).
    /// </summary>
    public StepBuilder Cleanup(HttpMethod method, ProbeRoute route, ProbeJson? body = null)
    {
        route.Validate();
        body?.ParseForPlan();
        var references = route.Parts.OfType<RoutePart.Reference>().Select(r => r.Value).Concat(body?.References ?? []);
        foreach (var reference in references)
        {
            if (reference.Kind == RefKind.Captured && reference.DefinedAt > _index)
            {
                throw new ScenarioException($"Step {Number}: the cleanup uses {reference.Label} before the step that captures it.");
            }
        }

        _cleanup = new ProbeRequestSpec(method, route, body, ProbeAuth.Bot, [], [], false);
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

    /// <summary>
    /// Keeps the string at <paramref name="path"/> of the response as an identifier, <b>only when the response is what the step
    /// expects</b> (<c>match</c>): the reference stands for a state the response proves, and the steps that need it are
    /// inconclusive otherwise. The step needs an expectation.
    /// </summary>
    public StepBuilder CaptureIfMatched(string path, out Ref value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        value = new Ref(RefKind.Captured, "{" + CleanName(name) + "}", definedAt: _index);
        _captures.Add(new CaptureSpec(path, value, null, OnlyIfMatched: true));
        return this;
    }

    /// <summary>
    /// Keeps the positions of the roles the response lists (<c>GET /guilds/{guild}/roles</c>) as the JSON array a
    /// <c>PATCH</c> of positions takes, to put them back (<see cref="CapturedArray"/>): every role below the bot's own, without
    /// <c>@everyone</c>.
    /// </summary>
    public StepBuilder CaptureRolePositions(
        Ref guild,
        Ref bot,
        out Ref positions,
        [CallerArgumentExpression(nameof(positions))] string? name = null
    )
    {
        positions = new Ref(RefKind.Captured, "{" + CleanName(name) + "}", definedAt: _index);
        _captures.Add(new CaptureSpec("$", positions, null) { RolePositions = (guild, bot) });
        return this;
    }

    /// <summary>
    /// Keeps the <c>position</c> of <paramref name="role"/> in the roles the response lists (<c>GET /guilds/{guild}/roles</c>), for
    /// <see cref="Json.AtLeast"/> and <see cref="Json.AtMost"/>. With <paramref name="onlyIfMatched"/>, nothing is kept from a
    /// response that is not the main expectation of the step.
    /// </summary>
    public StepBuilder CaptureRolePosition(
        Ref role,
        out Ref position,
        bool onlyIfMatched = false,
        [CallerArgumentExpression(nameof(position))] string? name = null
    )
    {
        position = new Ref(RefKind.Captured, "{" + CleanName(name) + "}", definedAt: _index);
        _captures.Add(new CaptureSpec("$", position, null, OnlyIfMatched: onlyIfMatched) { PositionOf = role });
        return this;
    }

    /// <summary>Keeps the string at <paramref name="path"/> of the response as a secret (registered for redaction before it is journaled).</summary>
    public StepBuilder CaptureSecret(
        string path,
        string kind,
        out SecretRef value,
        [CallerArgumentExpression(nameof(value))] string? name = null
    )
    {
        value = new SecretRef(kind, "{" + CleanName(name) + "}", definedAt: _index);
        _captures.Add(new CaptureSpec(path, null, value));
        return this;
    }

    /// <summary>
    /// Gives <paramref name="done"/> a value once the user confirmed the gesture of this step by Enter, for the steps that
    /// <see cref="Needs"/> it: what reads the effect of a gesture Discord shows nothing of is not sent when it was skipped. The
    /// value is the sentinel, never an ID.
    /// </summary>
    public StepBuilder Confirm(out Ref done, [CallerArgumentExpression(nameof(done))] string? name = null)
    {
        done = new Ref(RefKind.Captured, "{" + CleanName(name) + "}", definedAt: _index);
        _confirms = done;
        return this;
    }

    /// <summary>Records the value at <paramref name="path"/> without expecting anything (<c>$</c> is the whole body).</summary>
    public StepBuilder Observe(string name, string path)
    {
        _observes.Add(new ObserveSpec(name, path));
        return this;
    }

    /// <summary>
    /// Records what the value at <paramref name="path"/> holds without recording it: the names of the fields of an object, each
    /// <c>empty</c>, <c>non-empty</c> or <c>null</c>. For a step about the content of messages, whose text is never written.
    /// </summary>
    public StepBuilder ObserveShape(string name, string path)
    {
        _observes.Add(new ObserveSpec(name, path, ShapeOnly: true));
        return this;
    }

    /// <summary>
    /// Marks what the following steps assume (the member the run acts on exists): unless this step ends with <c>match</c>,
    /// none of them is sent and each is <c>inconclusive</c>. The step needs an expectation. <c>--steps</c> adds it to a selection
    /// that names a later step; with <paramref name="onlyFor"/>, only one that names one of these steps (a number or a group),
    /// those the state it reads protects.
    /// </summary>
    public StepBuilder Precondition(params string[] onlyFor)
    {
        _precondition = true;
        _guards.AddRange(onlyFor);
        return this;
    }

    /// <summary>
    /// Leaves the step out of a run without <c>--steps</c>: only a selection that names it sends it, and it is never added as a
    /// dependency. For what spends a quota that takes days to come back.
    /// </summary>
    public StepBuilder OnRequest()
    {
        _onRequest = true;
        return this;
    }

    /// <summary>What this step costs, counted only in a run that includes it.</summary>
    public StepBuilder Costs(params Cost[] costs)
    {
        _costs.AddRange(costs);
        return this;
    }

    /// <summary>
    /// Sends the request (or waits, or asks for the gesture) only when each of these captured references has a value: the step would
    /// mean something else after a gesture that was skipped or timed out. A step with a window of dispatches puts the reference in
    /// its scope instead. Unlike <see cref="Precondition"/>, only this step is held back, so that the gestures that restore a state
    /// are still asked for.
    /// </summary>
    public StepBuilder Needs(params Ref[] references)
    {
        CheckDefined(references);
        _needs.AddRange(references);
        return this;
    }

    /// <summary>
    /// The gesture of this <c>Human</c> step leaves something to undo by hand: it is listed as soon as the instruction shows.
    /// </summary>
    public StepBuilder Leaves(params ManualUndo[] undos) => Track(_leaves, undos);

    /// <summary>
    /// This step shows something undone: a <c>Human</c> step once its fact (or Enter) came, a <c>Rest</c> step once it
    /// matches. A skipped, timed out or different step leaves the entry listed.
    /// </summary>
    public StepBuilder Undoes(params ManualUndo[] undos) => Track(_undoes, undos);

    /// <summary>The cleanup registered by this step undoes it, once it succeeds (or finds the thing already gone).</summary>
    public StepBuilder CleanupUndoes(params ManualUndo[] undos) => Track(_cleanupUndoes, undos);

    private StepBuilder Track(List<ManualUndo> list, ManualUndo[] undos)
    {
        if (undos.Any(undo => !_scenario.Declares(undo)))
        {
            throw new ScenarioException($"Step {Number}: an entry to undo by hand was not declared by this scenario.");
        }

        list.AddRange(undos);
        return this;
    }

    private void CheckTracking()
    {
        if (_leaves.Count > 0 && _trigger != StepTrigger.Human)
        {
            throw new ScenarioException($"Step {Number}: only a Human step leaves something to undo by hand.");
        }

        if (_undoes.Count > 0 && _trigger != StepTrigger.Human && (_trigger != StepTrigger.Rest || _expectation is null))
        {
            throw new ScenarioException($"Step {Number}: Undoes belongs to a Human step, or to a Rest step with an expectation.");
        }

        if (_cleanupUndoes.Count > 0 && _cleanup is null)
        {
            throw new ScenarioException($"Step {Number}: CleanupUndoes needs a Cleanup on the same step.");
        }
    }

    /// <summary>The expected result of the request.</summary>
    public StepBuilder Expect(RestExpectation expectation)
    {
        _expectation = expectation;
        foreach (var reference in expectation.Body.SelectMany(b => b.Value.References))
        {
            CheckDefined([reference]);
        }

        return this;
    }

    internal ProbeStep Build(IEnumerable<Cost> attributed)
    {
        if (_trigger is null)
        {
            throw new ScenarioException($"Step {Number} has no trigger (Rest, Wait, Connect, Disconnect, Raw, Human or NotAutomated).");
        }

        if (_dispatches is not null && _trigger == StepTrigger.Raw)
        {
            throw new ScenarioException(
                $"Step {Number}: a raw exchange reads its own frames; dispatches are expected on a NetCord handle."
            );
        }

        if (_dispatches is not null && _trigger == StepTrigger.Disconnect && _dispatches.Handle == _handle)
        {
            throw new ScenarioException($"Step {Number}: a disconnecting step cannot expect dispatches on the handle it closes.");
        }

        if (_trigger != StepTrigger.Rest && (_expectation is not null || _body is not null || _rawBody is not null))
        {
            throw new ScenarioException($"Step {Number}: only a Rest step takes a body or an expectation.");
        }

        if (_trigger is not (StepTrigger.Rest or StepTrigger.Human) && (_captures.Count > 0 || _observes.Count > 0))
        {
            throw new ScenarioException($"Step {Number}: only a Rest or a Human step takes captures or observations.");
        }

        if (_trigger == StepTrigger.Human && _human!.Completion is EnterCompletion && (_captures.Count > 0 || _observes.Count > 0))
        {
            throw new ScenarioException($"Step {Number}: a step ended by Enter has no dispatch to capture or observe.");
        }

        if (_confirms is not null && (_trigger != StepTrigger.Human || _human!.Completion is not EnterCompletion))
        {
            throw new ScenarioException($"Step {Number}: Confirm belongs to a Human step ended by Enter; another one captures.");
        }

        if (_body is not null && _rawBody is not null)
        {
            throw new ScenarioException($"Step {Number}: a step has a JSON body or a raw body, not both.");
        }

        if (_netCord is not null && (_body is not null || _rawBody is not null || _headers.Count > 0 || _times > 0))
        {
            throw new ScenarioException($"Step {Number}: NetCord writes this request: no body, header or series.");
        }

        if (_files.Count > 0 && (_trigger != StepTrigger.Rest || _netCord is not null || _rawBody is not null || _times > 0))
        {
            throw new ScenarioException($"Step {Number}: files go with a single Rest request and its JSON body.");
        }

        if (
            _rawBytes is not null
            && (
                _trigger != StepTrigger.Rest
                || _netCord is not null
                || _body is not null
                || _rawBody is not null
                || _files.Count > 0
                || _form is not null
                || _times > 0
                || _exemption is not null
                || _method != HttpMethod.Post
                || _route!.Template != "/channels/{}/messages"
            )
        )
        {
            throw new ScenarioException(
                $"Step {Number}: raw bytes go alone on one POST /channels/{{channel}}/messages, without a body, files or an exception."
            );
        }

        if (
            _form is not null
            && (
                _trigger != StepTrigger.Rest
                || _netCord is not null
                || _body is not null
                || _rawBody is not null
                || _files.Count > 0
                || _perItem is not null
                || _exemption is not null
                || _method != HttpMethod.Post
                || _route!.Template != "/guilds/{}/stickers"
            )
        )
        {
            throw new ScenarioException(
                $"Step {Number}: a form goes alone on POST /guilds/{{guild}}/stickers, without a body, files or an exception."
            );
        }

        if (_exemption is not null)
        {
            CheckExemption();
        }

        if (
            _needs.Count > 0
            && (_trigger is not (StepTrigger.Rest or StepTrigger.Raw or StepTrigger.Wait or StepTrigger.Human) || _times > 0)
        )
        {
            throw new ScenarioException($"Step {Number}: Needs holds back a single Rest request, raw exchange, wait or gesture.");
        }

        ProbeRequestSpec? request = null;
        SeriesSpec? series = null;
        if (_trigger == StepTrigger.Rest)
        {
            request = new ProbeRequestSpec(
                _method!,
                _route!,
                _body,
                _auth,
                [.. _query],
                [.. _headers],
                _keepAllowedMentions,
                _rawBody,
                [.. _refQuery]
            )
            {
                Files = [.. _files],
                Form = _form,
                RawBytes = _rawBytes,
                Exemption = _exemption,
            };
            if (_times > 0)
            {
                if (_captures.Count > 0 || _cleanup is not null)
                {
                    throw new ScenarioException(
                        $"Step {Number}: a series keeps its captures with CaptureEach and its cleanup with CleanupEach."
                    );
                }

                IReadOnlyList<ProbeRequestSpec>? perItem = _perItem
                    ?.Select(spec =>
                        spec with
                        {
                            Body = _body,
                            Query = [.. _query],
                            Headers = [.. _headers],
                            KeepAllowedMentions = _keepAllowedMentions,
                            RawBody = _rawBody,
                            RefQuery = [.. _refQuery],
                        }
                    )
                    .ToList();
                if (_refusal is not null && (_last is not null || _expectation is null))
                {
                    throw new ScenarioException($"Step {Number}: UntilRefused takes Expect for the others and no ExpectLast.");
                }

                series = new SeriesSpec(_times, perItem, _last, _captureList, _captureEachPath, [.. _cleanupEach ?? []])
                {
                    Refusal = _refusal,
                };
            }
            else if (_last is not null || _captureList is not null || _refusal is not null)
            {
                throw new ScenarioException($"Step {Number}: ExpectLast and CaptureEach belong to a series (Times or ForEach).");
            }
        }

        if (_cleanup is not null && _trigger != StepTrigger.Rest)
        {
            throw new ScenarioException($"Step {Number}: only a Rest step registers a cleanup.");
        }

        if (_precondition && _expectation is null)
        {
            throw new ScenarioException($"Step {Number}: a precondition is a Rest step with an expectation.");
        }

        if (_captures.Any(c => c.OnlyIfMatched) && _expectation is null)
        {
            throw new ScenarioException($"Step {Number}: a capture kept only as expected needs a Rest expectation.");
        }

        CheckTracking();
        var undos =
            _leaves.Count + _undoes.Count + _cleanupUndoes.Count == 0
                ? null
                : new StepUndos([.. _leaves], [.. _undoes], [.. _cleanupUndoes]);
        return new ProbeStep(
            Number,
            Title,
            _trigger.Value,
            request,
            _expectation,
            [.. _captures],
            [.. _observes],
            _wait,
            _reason,
            _cleanup,
            _handle,
            _exchange,
            _dispatches,
            series,
            _precondition,
            _human,
            _waitSince,
            _netCord,
            [.. _needs],
            undos
        )
        {
            OnRequest = _onRequest,
            Confirms = _confirms,
            Costs = [.. _costs, .. attributed],
            Guards = [.. _guards],
        };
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

    [GeneratedRegex(@"^[a-z_]+$")]
    private static partial Regex FieldName();

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LongDigits();
}
