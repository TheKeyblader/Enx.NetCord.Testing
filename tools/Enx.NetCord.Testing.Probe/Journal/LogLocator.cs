using System.Globalization;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>Finds <c>probe-logs/</c> at the root of the repository and names the files of a run.</summary>
internal static class LogLocator
{
    /// <summary>The solution file that marks the repository root.</summary>
    internal const string SolutionFile = "Enx.NetCord.Testing.slnx";

    /// <summary>Walks up from <paramref name="start"/> to the folder that holds the solution file.</summary>
    public static string FindRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, SolutionFile)))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException($"{SolutionFile} was not found above '{start}': cannot locate probe-logs/.");
    }

    /// <summary>The default log directory: <c>probe-logs/</c> at the repository root (ignored by git).</summary>
    public static string DefaultDirectory() => Path.Combine(FindRoot(AppContext.BaseDirectory), "probe-logs");

    /// <summary>The base file name of a run, <c>UR-004-20261203T101500Z</c>.</summary>
    public static string BaseName(string id, DateTimeOffset at) =>
        $"{id}-{at.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}";
}
