using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary><c>sweep</c>: removes the leftovers named <c>probe-…</c> of an interrupted run. Only the user starts it.</summary>
internal static class SweepCommand
{
    private sealed record Leftover(string Kind, string Name, string DeletePath, string Template);

    /// <summary>Lists the channels, roles and guild commands <c>probe-…</c> of the whitelisted guilds, then deletes them after confirmation.</summary>
    public static async Task<int> RunAsync(ProbeServices services, CancellationToken cancellationToken)
    {
        if (services.OpenSession is null)
        {
            throw new ProbeRefusalException("a live session is not available in this build of the tool");
        }

        await using var session = await services.OpenSession(new SessionRequest(false), cancellationToken).ConfigureAwait(false);
        services.ActiveRedactor = session.Runtime.Redactor;
        void Say(string text) => services.Console.WriteLine(text);
        var directory = services.LogDirectory();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, LogLocator.BaseName("sweep", services.Time.GetUtcNow()) + ".jsonl");
        await using var file = new StreamWriter(path, append: false, new UTF8Encoding(false));
        session.Runtime.Journal = new JournalWriter(file, session.Runtime.Redactor, services.Time);

        var bot = await Preflight.RunAsync(session, requireWhitelist: true, cancellationToken).ConfigureAwait(false);
        session.Runtime.Policy.AllowCaptured(bot.BotId);

        var leftovers = new List<Leftover>();
        foreach (var guild in bot.GuildIds)
        {
            await CollectAsync(session, guild, leftovers, cancellationToken).ConfigureAwait(false);
        }

        if (leftovers.Count == 0)
        {
            Say("nothing to sweep");
            return ExitCodes.Completed;
        }

        foreach (var leftover in leftovers)
        {
            Say($"found {leftover.Kind} {leftover.Name}");
        }

        // Nothing is confirmed blind: a withheld line stops the sweep before the question.
        services.StopOnConsoleLeak();
        var answer = services.Console.ReadLine($"Delete these {leftovers.Count} item(s)? [y/N] ")?.Trim();
        if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProbeRefusalException("the sweep was not confirmed");
        }

        foreach (var leftover in leftovers)
        {
            var request = new ProbeRestRequest(
                HttpMethod.Delete,
                leftover.DeletePath,
                leftover.Template,
                [],
                [],
                null,
                ProbeAuth.Bot,
                "sweep",
                IsCleanup: true
            );
            var response = await session.Rest.SendAsync(request, cancellationToken).ConfigureAwait(false);
            Say(
                $"{(response.Failure == RestFailure.None && response.Status is >= 200 and < 300 ? "deleted" : "FAILED ")} {leftover.Kind} {leftover.Name}"
            );
        }

        Say($"journal: {path}");
        return ExitCodes.Completed;
    }

    private static async Task CollectAsync(
        IProbeSession session,
        string guild,
        List<Leftover> leftovers,
        CancellationToken cancellationToken
    )
    {
        var channels =
            await Preflight.GetAsync(session, $"/guilds/{guild}/channels", cancellationToken, "sweep").ConfigureAwait(false) as JsonArray;
        foreach (var item in channels?.OfType<JsonObject>() ?? [])
        {
            Add(session, leftovers, "channel", item, id => $"/channels/{id}", "/channels/{id}");
        }

        var roles =
            await Preflight.GetAsync(session, $"/guilds/{guild}/roles", cancellationToken, "sweep").ConfigureAwait(false) as JsonArray;
        foreach (var item in roles?.OfType<JsonObject>() ?? [])
        {
            Add(session, leftovers, "role", item, id => $"/guilds/{guild}/roles/{id}", "/guilds/{guild}/roles/{id}");
        }

        if (session.Configuration.ApplicationId is { } application)
        {
            var commands =
                await Preflight
                    .GetAsync(session, $"/applications/{application}/guilds/{guild}/commands", cancellationToken, "sweep")
                    .ConfigureAwait(false) as JsonArray;
            foreach (var item in commands?.OfType<JsonObject>() ?? [])
            {
                Add(
                    session,
                    leftovers,
                    "command",
                    item,
                    id => $"/applications/{application}/guilds/{guild}/commands/{id}",
                    "/applications/{app}/guilds/{guild}/commands/{id}"
                );
            }
        }
    }

    private static void Add(
        IProbeSession session,
        List<Leftover> leftovers,
        string kind,
        JsonObject item,
        Func<string, string> path,
        string template
    )
    {
        var name = item["name"]?.ToString() ?? string.Empty;
        var id = item["id"]?.ToString();
        var prefix = kind == "command" ? "probe" : "probe-";
        if (id is null || !name.StartsWith(prefix, StringComparison.Ordinal))
        {
            return;
        }

        // The ID comes from the response to an authorized request: it may be deleted.
        session.Runtime.Policy.AllowCaptured(id);
        leftovers.Add(new Leftover(kind, name, path(id), template));
    }
}
