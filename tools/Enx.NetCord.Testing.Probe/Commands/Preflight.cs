using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary>What the pre-flight checks learned about the bot.</summary>
/// <param name="BotId">The bot user ID.</param>
/// <param name="Username">The bot name.</param>
/// <param name="ApplicationId">The application the token belongs to.</param>
/// <param name="ApplicationFlags">The application flags (privileged intents).</param>
/// <param name="GuildIds">The guilds the bot is a member of.</param>
internal sealed record PreflightResult(
    string BotId,
    string Username,
    string ApplicationId,
    long ApplicationFlags,
    IReadOnlyList<string> GuildIds
)
{
    /// <summary>The bot identity as the journal records it.</summary>
    public JsonObject ToJson() =>
        new()
        {
            ["id"] = BotId,
            ["username"] = Username,
            ["application_id"] = ApplicationId,
        };
}

/// <summary>The read-only checks shared by <c>run</c>, <c>sweep</c> and <c>doctor</c> (ADR 0015 sections 6 and 7.2).</summary>
internal static class Preflight
{
    /// <summary>
    /// Reads the bot, its application and its guilds, and refuses when the token is not the bot of the configured application
    /// or when the bot is a member of a guild outside the whitelist.
    /// </summary>
    public static async Task<PreflightResult> RunAsync(IProbeSession session, bool requireWhitelist, CancellationToken cancellationToken)
    {
        var me = await GetAsync(session, "/users/@me", cancellationToken).ConfigureAwait(false);
        if (me is not JsonObject user || user["bot"] is not JsonValue isBot || !isBot.TryGetValue<bool>(out var bot) || !bot)
        {
            throw new ProbeRefusalException("the token is not a bot token (GET /users/@me did not return a bot).");
        }

        // The guard of the targets learns the bot here, and only here: from Discord, never from the configuration.
        if (user["id"]?.ToString() is { Length: > 0 } botId)
        {
            session.Runtime.Policy.KnowBot(botId);
        }

        var application =
            await GetAsync(session, "/applications/@me", cancellationToken).ConfigureAwait(false) as JsonObject
            ?? throw new ProbeRefusalException("GET /applications/@me did not return the application.");
        var applicationId = application["id"]?.ToString() ?? string.Empty;
        if (session.Configuration.ApplicationId is { } configured && configured != applicationId)
        {
            throw new ProbeRefusalException("the token belongs to another application than ApplicationId.");
        }

        var guilds =
            await GetAsync(session, "/users/@me/guilds?limit=200", cancellationToken).ConfigureAwait(false) as JsonArray
            ?? throw new ProbeRefusalException("GET /users/@me/guilds did not return a list.");
        var ids = guilds.OfType<JsonObject>().Select(g => g["id"]?.ToString() ?? string.Empty).ToList();
        if (requireWhitelist && ids.Any(id => !session.Configuration.WhitelistedGuilds.Contains(id)))
        {
            throw new ProbeRefusalException(
                "the bot is a member of a guild outside the whitelist (Guilds:*). The probe needs a dedicated bot: remove it from the other guilds."
            );
        }

        var flags = application["flags"] is JsonValue flagValue && flagValue.TryGetValue<long>(out var f) ? f : 0;
        return new PreflightResult(user["id"]?.ToString() ?? string.Empty, user["username"]?.ToString() ?? "?", applicationId, flags, ids);
    }

    /// <summary>
    /// Refuses the launch when the bot is not where a chosen plan needs it: a guild the plan requires that
    /// <c>GET /users/@me/guilds</c> does not list would turn every step into a wasted request, and a guild the plan needs
    /// without the bot (<c>$G2</c>) that lists it would let the steps written to be refused act on it.
    /// </summary>
    public static void RequireGuilds(ProbeConfiguration configuration, IReadOnlyList<ProbePlan> plans, PreflightResult bot)
    {
        foreach (var plan in plans)
        {
            if (GuildProblem(configuration, plan, bot) is { } problem)
            {
                throw new ProbeRefusalException(problem);
            }
        }
    }

    /// <summary>Why the guilds of the bot do not fit the plan, or <see langword="null"/>; <c>doctor</c> reports it, <c>run</c> refuses it.</summary>
    public static string? GuildProblem(ProbeConfiguration configuration, ProbePlan plan, PreflightResult bot)
    {
        foreach (var key in plan.GuildsWithBot)
        {
            if (configuration.Get(key) is { } id && !bot.GuildIds.Contains(id))
            {
                return $"the bot is not a member of ${key["Guilds:".Length..]}, which {plan.Id} needs: invite it, then run again.";
            }
        }

        foreach (var key in plan.GuildsWithoutBot)
        {
            if (configuration.Get(key) is { } id && bot.GuildIds.Contains(id))
            {
                return $"the bot is a member of ${key["Guilds:".Length..]}, which {plan.Id} needs without the bot: remove it from that guild, then run again.";
            }
        }

        return null;
    }

    /// <summary>Sends a GET as the bot and returns the JSON body; throws a refusal on any failure.</summary>
    public static async Task<JsonNode?> GetAsync(
        IProbeSession session,
        string pathAndQuery,
        CancellationToken cancellationToken,
        string step = "preflight"
    )
    {
        var split = pathAndQuery.Split('?', 2);
        var query =
            split.Length == 2
                ? split[1].Split('&').Select(pair => pair.Split('=', 2)).Select(p => new KeyValuePair<string, string>(p[0], p[1])).ToList()
                : [];
        var template = Regex.Replace(split[0], @"\d{15,}", "<id>");
        var request = new ProbeRestRequest(HttpMethod.Get, split[0], template, query, [], null, ProbeAuth.Bot, step);
        var response = await session.Rest.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.Failure != RestFailure.None || response.Status is < 200 or >= 300)
        {
            throw new ProbeRefusalException($"GET {template} failed ({response.FailureReason ?? "status " + response.Status}).");
        }

        return response.Json;
    }
}
