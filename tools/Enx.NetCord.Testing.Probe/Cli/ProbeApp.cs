using Enx.NetCord.Testing.Probe.Commands;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Cli;

/// <summary>Dispatches a parsed command line to its command and maps the failures to exit codes.</summary>
internal static class ProbeApp
{
    /// <summary>Runs the tool.</summary>
    public static async Task<int> RunAsync(string[] args, ProbeServices services, CancellationToken cancellationToken)
    {
        var (parsed, error) = CommandLine.Parse(args);
        if (parsed is null)
        {
            services.Console.WriteLine($"error: {error}");
            services.Console.WriteLine(CommandLine.Usage);
            return ExitCodes.Refused;
        }

        try
        {
            var code = parsed switch
            {
                ListArgs => OfflineCommands.List(services),
                PlanArgs plan => OfflineCommands.Plan(plan, services),
                ReportArgs report => OfflineCommands.Report(report, services),
                ConfigureArgs => ConfigureCommand.Run(services),
                DoctorArgs => await DoctorCommand.RunAsync(services, cancellationToken).ConfigureAwait(false),
                SweepArgs => await SweepCommand.RunAsync(services, cancellationToken).ConfigureAwait(false),
                RunArgs run => await RunCommand.RunAsync(run, services, cancellationToken).ConfigureAwait(false),
                _ => ExitCodes.Refused,
            };
            // A withheld line never ends as a success.
            return code == ExitCodes.Completed && services.ConsoleLeak is not null ? ExitCodes.Interrupted : code;
        }
        // Every message below goes through the console guard: swept by the redactor of the open session, then fused.
        catch (ProbeRefusalException refusal)
        {
            services.Report($"refused: {refusal.Message}");
            return ExitCodes.Refused;
        }
        catch (ProbeConfigurationException configuration)
        {
            services.Report($"refused: {configuration.Message}");
            return ExitCodes.Refused;
        }
        catch (ScenarioException scenario)
        {
            services.Report($"refused: plan error: {scenario.Message}");
            return ExitCodes.Refused;
        }
        catch (RedactionFailureException redaction)
        {
            services.Report($"stopped: {redaction.Message}");
            return ExitCodes.Interrupted;
        }
        catch (Rest.ProbeAbortException abort)
        {
            services.Report($"stopped: {abort.Message}");
            return ExitCodes.Interrupted;
        }
        catch (OperationCanceledException)
        {
            services.Report("interrupted.");
            return ExitCodes.Interrupted;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Anything else (journal I/O, a malformed response…) ends the launch as an interruption, never as a crash.
            services.Report($"stopped: unexpected {exception.GetType().Name}: {exception.Message}");
            return ExitCodes.Interrupted;
        }
    }
}
