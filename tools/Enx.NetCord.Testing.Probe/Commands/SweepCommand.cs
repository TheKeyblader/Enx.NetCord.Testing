using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary><c>sweep</c>: removes the leftovers of an interrupted run, named after its point. Only the user starts it.</summary>
internal static partial class SweepCommand
{
    private sealed record Leftover(string Kind, string Name, string DeletePath, string Template);

    // A deletion cannot be taken back: "probe-results" or "/probe" can be the user's own, so the number of a point is asked for.
    [GeneratedRegex(@"^probe-ur\d{3}", RegexOptions.CultureInvariant)]
    private static partial Regex NameOfARun();

    [GeneratedRegex(@"^probe_ur\d{3}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmojiOfARun();

    // A sticker takes a hyphen: a human uploads probe-ur081 (UR-081 7.a).
    [GeneratedRegex(@"^probe[-_]ur\d{3}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StickerOfARun();

    /// <summary>
    /// Whether a resource of this kind (<c>channel</c>, <c>role</c>, <c>command</c>, <c>emoji</c>, <c>sticker</c>…) and name is one
    /// <c>sweep</c> removes: it carries the number of a point.
    /// </summary>
    internal static bool IsOfARun(string kind, string name) =>
        kind switch
        {
            // An emoji name takes no hyphen, and the case of UR-079 1.c (probe_UR079_) is kept.
            "emoji" or "application emoji" => EmojiOfARun().IsMatch(name),
            "sticker" => StickerOfARun().IsMatch(name),
            _ => NameOfARun().IsMatch(name),
        };

    /// <summary>
    /// Lists the channels, roles and commands <c>probe-urNNN…</c> and the emojis and stickers <c>probe_urNNN…</c> of the whitelisted
    /// guilds, and the global commands and application emojis of those names, then deletes them after confirmation.
    /// </summary>
    public static async Task<int> RunAsync(ProbeServices services, CancellationToken cancellationToken)
    {
        if (services.OpenSession is null)
        {
            throw new ProbeRefusalException("a live session is not available in this build of the tool");
        }

        await using var session = await services.OpenSession(new SessionRequest(false), cancellationToken).ConfigureAwait(false);
        services.ActiveRedactor = session.Runtime.Redactor;
        void Say(string text) => services.Console.WriteLine(text);
        session.Runtime.Notify = Say;
        var directory = services.LogDirectory();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, LogLocator.BaseName("sweep", services.Time.GetUtcNow()) + ".jsonl");
        await using var file = new StreamWriter(path, append: false, new UTF8Encoding(false));
        var thirdParties = new ThirdPartyFilter(session.Configuration);
        session.Runtime.Journal = new JournalWriter(file, session.Runtime.Redactor, services.Time, thirdParties);

        var bot = await Preflight.RunAsync(session, requireWhitelist: true, cancellationToken).ConfigureAwait(false);
        thirdParties.Trust(bot.BotId);

        var leftovers = new List<Leftover>();
        foreach (var guild in bot.GuildIds)
        {
            await CollectAsync(session, guild, leftovers, cancellationToken).ConfigureAwait(false);
        }

        if (session.Configuration.ApplicationId is { } application)
        {
            // Not of a guild: read once.
            var commands =
                await Preflight.GetAsync(session, $"/applications/{application}/commands", cancellationToken, "sweep").ConfigureAwait(false)
                as JsonArray;
            foreach (var item in commands?.OfType<JsonObject>() ?? [])
            {
                Add(
                    session,
                    leftovers,
                    "global command",
                    item,
                    id => $"/applications/{application}/commands/{id}",
                    "/applications/{app}/commands/{id}"
                );
            }

            var emojis = await Preflight
                .GetAsync(session, $"/applications/{application}/emojis", cancellationToken, "sweep")
                .ConfigureAwait(false);
            foreach (var item in ((emojis as JsonObject)?["items"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                Add(
                    session,
                    leftovers,
                    "application emoji",
                    item,
                    id => $"/applications/{application}/emojis/{id}",
                    "/applications/{app}/emojis/{id}"
                );
            }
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
            var deleted = response.Failure == RestFailure.None && response.Status is >= 200 and < 300;
            var why = response.Failure == RestFailure.RateLimited ? $" ({response.FailureReason})" : string.Empty;
            Say($"{(deleted ? "deleted" : "FAILED ")} {leftover.Kind} {leftover.Name}{why}");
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

        var emojis =
            await Preflight.GetAsync(session, $"/guilds/{guild}/emojis", cancellationToken, "sweep").ConfigureAwait(false) as JsonArray;
        foreach (var item in emojis?.OfType<JsonObject>() ?? [])
        {
            Add(session, leftovers, "emoji", item, id => $"/guilds/{guild}/emojis/{id}", "/guilds/{guild}/emojis/{id}");
        }

        var stickers =
            await Preflight.GetAsync(session, $"/guilds/{guild}/stickers", cancellationToken, "sweep").ConfigureAwait(false) as JsonArray;
        foreach (var item in stickers?.OfType<JsonObject>() ?? [])
        {
            Add(session, leftovers, "sticker", item, id => $"/guilds/{guild}/stickers/{id}", "/guilds/{guild}/stickers/{id}");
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
        if (id is null || !IsOfARun(kind, name))
        {
            return;
        }

        // The ID comes from the response to an authorized request: it may be deleted.
        session.Runtime.Policy.AllowCaptured(id);
        leftovers.Add(new Leftover(kind, name, path(id), template));
    }
}
