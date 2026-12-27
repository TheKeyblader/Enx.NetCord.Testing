using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary>The limits of the bot's sessions, read by <c>GET /gateway/bot</c>.</summary>
/// <param name="Remaining"><c>session_start_limit.remaining</c>: the <c>IDENTIFY</c> Discord still allows today.</param>
/// <param name="MaxConcurrency"><c>session_start_limit.max_concurrency</c>.</param>
internal sealed record GatewayLimits(int Remaining, int MaxConcurrency);

/// <summary>
/// The checks a scenario with a Gateway step needs before it connects (ADR 0015 section 3): the budget of <c>IDENTIFY</c> (at
/// 1 000 in 24 h Discord closes the sessions and resets the token, so the tool starts only with 50 more than the plan) and the
/// privileged intents that the application has activated.
/// </summary>
internal static class GatewayPreflight
{
    /// <summary>How many <c>IDENTIFY</c> must remain once the plan has run.</summary>
    public const int Reserve = 50;

    private const long GuildMembers = (1L << 14) | (1L << 15);
    private const long GuildPresences = (1L << 12) | (1L << 13);
    private const long MessageContent = (1L << 18) | (1L << 19);

    /// <summary>The <c>IDENTIFY</c> the plans send, all together, for the <c>--steps</c> selection of the launch.</summary>
    public static int PlannedIdentify(IEnumerable<ProbePlan> plans, IReadOnlyList<string>? steps = null) =>
        plans.Sum(plan => CostAnalyzer.Analyze(plan, plan.Select(steps)).Identify);

    /// <summary>
    /// The privileged intents the plans ask for that the application flags do not enable, with the setting to activate in the
    /// developer portal.
    /// </summary>
    public static IReadOnlyList<string> MissingIntents(long applicationFlags, IEnumerable<ProbePlan> plans)
    {
        var intents = plans.SelectMany(plan => plan.Gateways).Aggregate(default(GatewayIntents), (all, handle) => all | handle.Intents);
        var missing = new List<string>();
        if (intents.HasFlag(GatewayIntents.GuildUsers) && (applicationFlags & GuildMembers) == 0)
        {
            missing.Add("Server Members Intent (GUILD_MEMBERS)");
        }

        if (intents.HasFlag(GatewayIntents.GuildPresences) && (applicationFlags & GuildPresences) == 0)
        {
            missing.Add("Presence Intent (GUILD_PRESENCES)");
        }

        if (intents.HasFlag(GatewayIntents.MessageContent) && (applicationFlags & MessageContent) == 0)
        {
            missing.Add("Message Content Intent (MESSAGE_CONTENT)");
        }

        return missing;
    }

    /// <summary>Reads <c>GET /gateway/bot</c> and refuses when the budget or the intents do not allow the plans.</summary>
    public static async Task<GatewayLimits> RunAsync(
        IProbeSession session,
        IReadOnlyList<ProbePlan> plans,
        long applicationFlags,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? steps = null
    )
    {
        if (session.Gateway is null)
        {
            throw new ProbeRefusalException("this session has no Gateway transport: a scenario with a Gateway step cannot run.");
        }

        if (MissingIntents(applicationFlags, plans) is { Count: > 0 } missing)
        {
            throw new ProbeRefusalException(
                $"the application has not activated: {string.Join(", ", missing)}. Turn them on in the developer portal (Bot > Privileged Gateway Intents), or the connection would end with the close code 4014."
            );
        }

        var info =
            await Preflight.GetAsync(session, "/gateway/bot", cancellationToken).ConfigureAwait(false) as JsonObject
            ?? throw new ProbeRefusalException("GET /gateway/bot did not return an object.");
        var limit =
            info["session_start_limit"] as JsonObject ?? throw new ProbeRefusalException("GET /gateway/bot has no session_start_limit.");
        var remaining = Number(limit["remaining"]);
        var concurrency = Math.Max(1, Number(limit["max_concurrency"]));
        var planned = PlannedIdentify(plans, steps);
        if (remaining < planned + Reserve)
        {
            throw new ProbeRefusalException(
                $"the bot has {remaining.ToString(CultureInfo.InvariantCulture)} IDENTIFY left today and the plan sends {planned.ToString(CultureInfo.InvariantCulture)}: the tool keeps {Reserve} in reserve "
                    + "(at 1 000 in 24 h Discord closes the sessions and resets the bot token). Wait, or run fewer scenarios."
            );
        }

        return new GatewayLimits(remaining, concurrency);
    }

    private static int Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
}
