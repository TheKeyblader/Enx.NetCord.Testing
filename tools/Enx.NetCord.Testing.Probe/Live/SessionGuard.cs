using Enx.NetCord.Testing.Probe.Cli;

namespace Enx.NetCord.Testing.Probe.Live;

/// <summary>
/// The environment checks that stop a real launch from an agent shell or a pipe (ADR 0015 section 7.6). The live-session file
/// calls <see cref="Require"/> before anything else; the decision itself is pure so that it can be tested offline.
/// </summary>
internal static class SessionGuard
{
    /// <summary>The variable the shell of an OpenCode agent defines.</summary>
    internal const string OpenCodeVariable = "OPENCODE_SESSION_ID";

    /// <summary>Returns why a real launch must be refused, or <see langword="null"/> when it may go on.</summary>
    /// <param name="getEnvironmentVariable">Reads an environment variable.</param>
    /// <param name="inputRedirected">True when the standard input is not a terminal.</param>
    public static string? Evaluate(Func<string, string?> getEnvironmentVariable, bool inputRedirected)
    {
        if (!string.IsNullOrEmpty(getEnvironmentVariable(OpenCodeVariable)))
        {
            return $"{OpenCodeVariable} is defined: this looks like an OpenCode agent shell. Run the tool yourself, in a terminal outside OpenCode.";
        }

        if (inputRedirected)
        {
            return "the standard input is redirected: the tool needs an interactive terminal to ask for the token and the confirmation.";
        }

        return null;
    }

    /// <summary>Throws <see cref="ProbeRefusalException"/> (exit code 2) when a real launch must be refused.</summary>
    public static void Require(Func<string, string?> getEnvironmentVariable, bool inputRedirected)
    {
        if (Evaluate(getEnvironmentVariable, inputRedirected) is { } reason)
        {
            throw new ProbeRefusalException(reason);
        }
    }
}
