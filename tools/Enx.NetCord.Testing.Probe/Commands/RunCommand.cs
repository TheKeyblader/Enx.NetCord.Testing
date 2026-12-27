using System.Globalization;
using System.Text;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary><c>run</c>: the real execution. Only the user starts it, outside OpenCode, with the token typed.</summary>
internal static class RunCommand
{
    /// <summary>Runs the chosen scenarios one after the other, each with its journal and its confirmation.</summary>
    public static async Task<int> RunAsync(RunArgs args, ProbeServices services, CancellationToken cancellationToken)
    {
        if (args.DryRun)
        {
            foreach (var id in args.ScenarioIds)
            {
                _ = OfflineCommands.RenderPlan(id, args.Steps, services);
            }

            return ExitCodes.Completed;
        }

        var plans = new List<ProbePlan>();
        foreach (var id in args.ScenarioIds)
        {
            var scenario = services.Catalog.Find(id)
                ?? throw new ProbeRefusalException($"unknown scenario '{id}'; `list` shows the known ones");
            var plan = ScenarioPlans.Build(scenario);
            if (plan.UnknownSteps(args.Steps) is { Count: > 0 } unknown)
            {
                throw new ProbeRefusalException($"{id} has no step {string.Join(", ", unknown)}");
            }

            plans.Add(plan);
            services.Console.WriteLine($"{plan.Id}  {plan.Title}  (plan {PlanRenderer.Hash(plan)})");
            var selection = plan.Selection(args.Steps);
            if (selection.Added.Count > 0)
            {
                services.Console.WriteLine(
                    $"  added: {string.Join(" ", selection.Added.Select(s => s.Number))} (what the chosen steps depend on)"
                );
            }

            if (selection.LeftOutLine is { } leftOut)
            {
                services.Console.WriteLine($"  {leftOut}");
            }

            services.Console.WriteLine($"  costs: {CostAnalyzer.Analyze(plan, selection.Steps).Describe()}");
        }

        if (services.OpenSession is null)
        {
            throw new ProbeRefusalException("a live session is not available in this build of the tool");
        }

        var needsSecondBot = plans.Any(p => p.Select(args.Steps).Any(s => s.Request?.Auth == ProbeAuth.SecondBot));
        await using var session = await services.OpenSession(new SessionRequest(needsSecondBot), cancellationToken).ConfigureAwait(false);
        services.ActiveRedactor = session.Runtime.Redactor;

        // What the console shows can be copied as the summary can: an account's profile in a mismatch reason is reduced to its alias.
        // Its own scrubber: the {user#n} of an unnamed account are numbered by the order of the console, not of the summary.
        var scrubber = new UserScrubber(session.Configuration.Aliases.Select(p => KeyValuePair.Create(p.Value, p.Key)));
        void Say(string text) => services.Console.WriteLine(scrubber.ScrubText(services.Screen(text)));
        session.Runtime.Notify = Say;

        var missing = session.Configuration.Missing(plans.SelectMany(p => p.Requires).Distinct(StringComparer.Ordinal));
        if (missing.Count > 0)
        {
            throw new ProbeRefusalException($"the configuration lacks {string.Join(", ", missing)}; `configure` asks for them");
        }

        var buffered = new BufferedJournal(new ThirdPartyFilter(session.Configuration));
        session.Runtime.Journal = buffered;
        PreflightResult bot;
        List<(string Alias, string Name)> names;
        GatewayLimits? limits = null;
        try
        {
            bot = await Preflight.RunAsync(session, requireWhitelist: true, cancellationToken).ConfigureAwait(false);
            Preflight.RequireGuilds(session.Configuration, plans, bot);
            names = await GuildNamesAsync(session, plans, bot, cancellationToken).ConfigureAwait(false);
            if (plans.Any(p => p.Gateways.Count + p.RawGateways.Count > 0))
            {
                limits = await GatewayPreflight
                    .RunAsync(session, plans, bot.ApplicationFlags, cancellationToken, args.Steps)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            session.Runtime.Journal = NullJournal.Instance;
        }

        scrubber.Know(bot.BotId, "$BOT");
        Say($"bot: {bot.Username} (application matches the configuration)");
        foreach (var (alias, name) in names)
        {
            Say($"guild {alias}: {name}");
        }

        var directory = args.OutputDirectory ?? services.LogDirectory();

        // One pacer for the launch: the runtime of the Gateway is created per scenario, the last IDENTIFY of one scenario still counts for the next.
        var pacer = new IdentifyPacer(services.Time);
        foreach (var plan in plans)
        {
            var summary = CostAnalyzer.Analyze(plan, plan.Select(args.Steps));
            services.StopOnConsoleLeak();
            if (!Confirm(plan, summary, services))
            {
                throw new ProbeRefusalException($"{plan.Id} was not confirmed");
            }

            var outcome = await RunOneAsync(
                    plan,
                    args,
                    summary,
                    bot,
                    limits,
                    buffered,
                    services,
                    session,
                    directory,
                    pacer,
                    Say,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!outcome.Completed)
            {
                return ExitCodes.Interrupted;
            }
        }

        return ExitCodes.Completed;
    }

    private static async Task<RunOutcome> RunOneAsync(
        ProbePlan plan,
        RunArgs args,
        CostSummary summary,
        PreflightResult bot,
        GatewayLimits? limits,
        BufferedJournal preflight,
        ProbeServices services,
        IProbeSession session,
        string directory,
        IdentifyPacer pacer,
        Action<string> say,
        CancellationToken cancellationToken
    )
    {
        var now = services.Time.GetUtcNow();
        var path = Path.Combine(directory, LogLocator.BaseName(plan.Id, now) + ".jsonl");
        RunOutcome? outcome = null;
        try
        {
            Directory.CreateDirectory(directory);
            await using (var file = new StreamWriter(path, append: false, new UTF8Encoding(false)))
            {
                var thirdParties = new ThirdPartyFilter(session.Configuration);
                thirdParties.Trust(bot.BotId);
                var journal = new JournalWriter(file, session.Runtime.Redactor, services.Time, thirdParties);
                session.Runtime.Journal = journal;
                GatewaySession? gateway = null;
                if (limits is not null && session.Gateway is { } transports)
                {
                    var gatewayRuntime = new GatewayRuntime(
                        transports,
                        journal,
                        session.Configuration,
                        session.Runtime.Credentials,
                        services.Time,
                        new GatewaySettings(summary.Identify, limits.MaxConcurrency),
                        pacer
                    );
                    gatewayRuntime.Privacy.BotId = bot.BotId;
                    gatewayRuntime.Notify = say;
                    gateway = new GatewaySession(gatewayRuntime, journal, session.Runtime.Redactor);
                }

                // A line of progress that the fuse withholds stops the scenario; the runner then cleans up.
                void Progress(string text)
                {
                    say(text);
                    services.StopOnConsoleLeak();
                }

                var runner = new ScenarioRunner(
                    session.Rest,
                    journal,
                    session.Configuration,
                    session.Runtime.Policy,
                    session.Runtime.Redactor,
                    session.Runtime.Budget,
                    services.Time,
                    Progress,
                    gateway,
                    services.Console,
                    session.NetCordRest,
                    say
                );
                var settings = new RunSettings(
                    now.UtcDateTime.ToString("HHmmss", CultureInfo.InvariantCulture),
                    args.Steps,
                    services.ToolVersion,
                    summary.Describe(),
                    bot.ToJson(),
                    bot.BotId,
                    preflight,
                    bot.GuildIds
                );
                try
                {
                    outcome = await runner.RunAsync(plan, settings, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    session.Runtime.Journal = NullJournal.Instance;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (outcome is null)
            {
                throw new ProbeRefusalException($"cannot write the journal under '{directory}': {exception.Message}");
            }

            // The run is over: what it leaves to do is still to be said, and no other scenario starts.
            var reason = $"the journal could not be closed: {exception.Message}";
            outcome = outcome with { Completed = false, AbortReason = outcome.AbortReason is { } first ? $"{first}; {reason}" : reason };
        }

        say($"{plan.Id}: {string.Join(", ", outcome!.Counts.Select(c => $"{c.Key} {c.Value}"))}");
        say($"journal: {path}");
        var markdown = Path.ChangeExtension(path, ".md");
        try
        {
            File.WriteAllText(markdown, SummaryWriter.Build(File.ReadLines(path)));
            say($"summary: {markdown}");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            say($"the summary could not be written ({exception.GetType().Name}): run report on the journal");
        }

        foreach (var failure in outcome.CleanupFailures)
        {
            say($"CLEANUP FAILED: {failure}");
        }

        if (outcome.AbortReason is not null)
        {
            say($"stopped: {outcome.AbortReason}");
        }

        // Last on screen: what the runner showed when the run stopped, less what the cleanup undid since.
        foreach (var line in UndoList.Lines(outcome.Undos))
        {
            say(line);
        }

        if (outcome.Undos.Count == 0 && outcome.UndosAtStop.Count > 0)
        {
            say("Nothing is left to undo by hand: the cleanup undid what was listed above.");
        }

        return outcome;
    }

    private static bool Confirm(ProbePlan plan, CostSummary summary, ProbeServices services)
    {
        services.Console.WriteLine($"{plan.Id}: {summary.Describe()}");
        var typed = summary.RequiresTypedConfirmation;
        var prompt = typed ? $"Type \"{plan.Id}\" to confirm: " : $"Run {plan.Id}? [y/N] ";
        var answer = services.Console.ReadLine(prompt)?.Trim();
        return typed
            ? string.Equals(answer, plan.Id, StringComparison.Ordinal)
            : string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<List<(string Alias, string Name)>> GuildNamesAsync(
        IProbeSession session,
        List<ProbePlan> plans,
        PreflightResult bot,
        CancellationToken cancellationToken
    )
    {
        // What the plans require, what they may use, and what they choose by shard: every guild a run may write in is named.
        var targets = new List<(string Alias, string Id)>();
        foreach (
            var key in plans
                .SelectMany(p => p.Requires.Concat(p.OptionalGuilds))
                .Where(k => k.StartsWith("Guilds:", StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
        )
        {
            if (session.Configuration.Get(key) is { } id && bot.GuildIds.Contains(id))
            {
                targets.Add(("$" + key["Guilds:".Length..], id));
            }
        }

        var state = new RunState(session.Configuration, string.Empty) { MemberGuilds = bot.GuildIds };
        foreach (var shard in plans.SelectMany(p => p.ShardGuilds).DistinctBy(reference => reference.Label))
        {
            if (state.TryResolve(shard) is not { } id)
            {
                continue;
            }

            var alias = session.Configuration.Pairs.First(p => p.Value == id && p.Key.StartsWith("Guilds:", StringComparison.Ordinal)).Key;
            targets.Add(($"{shard.Label} = ${alias["Guilds:".Length..]}", id));
        }

        var result = new List<(string, string)>();
        foreach (var (alias, id) in targets)
        {
            var guild = await Preflight.GetAsync(session, $"/guilds/{id}", cancellationToken).ConfigureAwait(false);
            result.Add((alias, guild?["name"]?.ToString() ?? "?"));
        }

        return result;
    }
}
