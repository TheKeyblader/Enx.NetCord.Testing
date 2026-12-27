using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary><c>configure</c>: asks for the IDs and writes the user-secrets file. It never asks for a token.</summary>
internal static class ConfigureCommand
{
    /// <summary>Prompts for each known key; an empty answer keeps the current value.</summary>
    public static int Run(ProbeServices services)
    {
        var store = services.ConfigurationStore
            ?? throw new ProbeRefusalException("the IDs store is not available in this build of the tool");
        var current = store.Load();
        var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        services.Console.WriteLine("Enter the IDs of the test application, guilds and accounts. Press Enter to keep the current value.");
        services.Console.WriteLine("Never type a token here: the tool asks for it, hidden, when it needs it.");
        foreach (var (key, meaning, required) in ProbeConfiguration.KnownKeys)
        {
            var state = current.Get(key) is null ? (required ? "required, not set" : "not set") : "set";
            var answer = services.Console.ReadLine($"{key} — {meaning} [{state}]: ")?.Trim();
            if (string.IsNullOrEmpty(answer))
            {
                continue;
            }

            if (ProbeConfiguration.IsTokenKey(key) || LooksLikeToken(answer))
            {
                throw new ProbeRefusalException(
                    "that looks like a token: nothing was saved. Regenerate that token in the developer portal."
                );
            }

            changes[key] = answer;
        }

        if (changes.Count == 0)
        {
            services.Console.WriteLine("nothing changed");
            return ExitCodes.Completed;
        }

        var merged = current.Pairs.ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in changes)
        {
            merged[key] = value;
        }

        // Validates the IDs (and refuses a token key) before anything is written.
        _ = ProbeConfiguration.FromPairs(merged);
        store.Save(changes);
        services.Console.WriteLine($"saved {changes.Count} value(s) to the user-secrets file");
        return ExitCodes.Completed;
    }

    private static bool LooksLikeToken(string text) => Journal.Redactor.TryFindLeak(text, out _);
}
