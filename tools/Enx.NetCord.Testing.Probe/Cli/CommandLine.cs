using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Cli;

/// <summary>The exit codes: 0 went to the end (differences included), 1 interrupted, 2 refused by a guard or a usage error.</summary>
internal static class ExitCodes
{
    /// <summary>The run went to the end, differences included.</summary>
    public const int Completed = 0;

    /// <summary>The run was interrupted (user, budget, redaction failure).</summary>
    public const int Interrupted = 1;

    /// <summary>A guard refused the launch, or the command line is wrong.</summary>
    public const int Refused = 2;
}

/// <summary>A parsed command line.</summary>
internal abstract record ProbeArgs;

/// <summary><c>list</c>.</summary>
internal sealed record ListArgs : ProbeArgs;

/// <summary><c>plan UR-NNN [--steps 1,3]</c>.</summary>
internal sealed record PlanArgs(string ScenarioId, IReadOnlyList<string>? Steps) : ProbeArgs;

/// <summary><c>report &lt;journal.jsonl&gt;</c>.</summary>
internal sealed record ReportArgs(string JournalPath) : ProbeArgs;

/// <summary><c>configure</c>.</summary>
internal sealed record ConfigureArgs : ProbeArgs;

/// <summary><c>doctor</c>.</summary>
internal sealed record DoctorArgs : ProbeArgs;

/// <summary><c>sweep</c>.</summary>
internal sealed record SweepArgs : ProbeArgs;

/// <summary><c>run UR-NNN… [--steps 1,3] [--out dir] [--dry-run]</c>.</summary>
internal sealed record RunArgs(IReadOnlyList<string> ScenarioIds, IReadOnlyList<string>? Steps, string? OutputDirectory, bool DryRun)
    : ProbeArgs;

/// <summary>
/// The strict command line. A command name is compared as typed (<c>Run</c> and <c>DOCTOR</c> are refused), and any unknown or
/// extra argument is an error: a permission rule such as <c>-- plan *</c> lets any suffix through, so the tool itself refuses
/// <c>plan UR-004 run UR-005</c>.
/// </summary>
internal static partial class CommandLine
{
    /// <summary>The usage text.</summary>
    public const string Usage = """
        usage:
          list
          plan <UR-NNN> [--steps 1,3]
          report <journal.jsonl>
          configure
          doctor
          run <UR-NNN>... [--steps 1,3] [--out <directory>] [--dry-run]
          sweep
        """;

    /// <summary>Parses the arguments; returns the command, or an error message.</summary>
    public static (ProbeArgs? Args, string? Error) Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return (null, "no command given");
        }

        var command = args[0];
        var rest = args[1..];
        return command switch
        {
            "list" => NoArguments(command, rest, new ListArgs()),
            "configure" => NoArguments(command, rest, new ConfigureArgs()),
            "doctor" => NoArguments(command, rest, new DoctorArgs()),
            "sweep" => NoArguments(command, rest, new SweepArgs()),
            "plan" => ParsePlan(rest),
            "report" => ParseReport(rest),
            "run" => ParseRun(rest),
            _ => (null, $"unknown command '{command}' (command names are case-sensitive)"),
        };
    }

    private static (ProbeArgs?, string?) NoArguments(string command, string[] rest, ProbeArgs args) =>
        rest.Length == 0 ? (args, null) : (null, $"'{command}' takes no argument, got '{rest[0]}'");

    private static (ProbeArgs?, string?) ParsePlan(string[] rest)
    {
        var (positionals, options, error) = Split(rest, valueOptions: ["--steps"], flagOptions: []);
        if (error is not null)
        {
            return (null, error);
        }

        if (positionals.Count != 1)
        {
            return (null, $"'plan' takes exactly one scenario identifier, got {positionals.Count} arguments");
        }

        if (!ScenarioId().IsMatch(positionals[0]))
        {
            return (null, $"'{positionals[0]}' is not a scenario identifier (UR-NNN)");
        }

        var steps = ParseSteps(options, out var stepsError);
        return stepsError is not null ? (null, stepsError) : (new PlanArgs(positionals[0], steps), null);
    }

    private static (ProbeArgs?, string?) ParseReport(string[] rest)
    {
        var (positionals, _, error) = Split(rest, valueOptions: [], flagOptions: []);
        if (error is not null)
        {
            return (null, error);
        }

        return positionals.Count == 1
            ? (new ReportArgs(positionals[0]), null)
            : (null, $"'report' takes exactly one journal path, got {positionals.Count} arguments");
    }

    private static (ProbeArgs?, string?) ParseRun(string[] rest)
    {
        var (positionals, options, error) = Split(rest, valueOptions: ["--steps", "--out"], flagOptions: ["--dry-run"]);
        if (error is not null)
        {
            return (null, error);
        }

        if (positionals.Count == 0)
        {
            return (null, "'run' needs at least one scenario identifier");
        }

        foreach (var id in positionals)
        {
            if (!ScenarioId().IsMatch(id))
            {
                return (null, $"'{id}' is not a scenario identifier (UR-NNN)");
            }
        }

        if (positionals.Distinct(StringComparer.Ordinal).Count() != positionals.Count)
        {
            return (null, "a scenario identifier is repeated");
        }

        var steps = ParseSteps(options, out var stepsError);
        if (stepsError is not null)
        {
            return (null, stepsError);
        }

        if (steps is not null && positionals.Count > 1)
        {
            return (null, "--steps selects steps of one scenario: give a single identifier");
        }

        return (new RunArgs(positionals, steps, options.GetValueOrDefault("--out"), options.ContainsKey("--dry-run")), null);
    }

    private static (List<string> Positionals, Dictionary<string, string> Options, string? Error) Split(
        string[] rest,
        string[] valueOptions,
        string[] flagOptions
    )
    {
        var positionals = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < rest.Length; i++)
        {
            var arg = rest[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                positionals.Add(arg);
                continue;
            }

            if (options.ContainsKey(arg))
            {
                return Fail($"option '{arg}' is given twice");
            }

            if (flagOptions.Contains(arg))
            {
                options[arg] = string.Empty;
            }
            else if (valueOptions.Contains(arg))
            {
                if (i + 1 >= rest.Length || rest[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return Fail($"option '{arg}' needs a value");
                }

                options[arg] = rest[++i];
            }
            else
            {
                return Fail($"unknown option '{arg}'");
            }
        }

        return (positionals, options, null);
    }

    private static (List<string> Positionals, Dictionary<string, string> Options, string? Error) Fail(string error) =>
        (new List<string>(), new Dictionary<string, string>(StringComparer.Ordinal), error);

    private static IReadOnlyList<string>? ParseSteps(Dictionary<string, string> options, out string? error)
    {
        error = null;
        if (!options.TryGetValue("--steps", out var value))
        {
            return null;
        }

        var tokens = value.Split(',');
        foreach (var token in tokens)
        {
            if (!StepToken().IsMatch(token))
            {
                error = $"'{token}' is not a step number (1, 1.a, 2.connect)";
                return null;
            }
        }

        return tokens;
    }

    [GeneratedRegex(@"^UR-\d{3}$")]
    private static partial Regex ScenarioId();

    [GeneratedRegex(@"^[A-Za-z0-9]+(\.[A-Za-z0-9]+)?$")]
    private static partial Regex StepToken();
}
