using System.Reflection;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Live;
using Enx.NetCord.Testing.Probe.Scenarios;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Ctrl+C stops the run; the cleanup registry still unwinds.
    e.Cancel = true;
    cancellation.Cancel();
};

var services = new ProbeServices
{
    Console = new WriterConsole(Console.Out, Console.ReadLine),
    Time = TimeProvider.System,
    Catalog = ScenarioCatalog.Default,
    ToolVersion = typeof(ProbeApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0",
    LogDirectory = LogLocator.DefaultDirectory,
    OpenSession = LiveSession.OpenAsync,
    ConfigurationStore = new LiveConfigurationStore(),
};

return await ProbeApp.RunAsync(args, services, cancellation.Token);
