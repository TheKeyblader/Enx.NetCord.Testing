using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary><c>doctor</c>: read-only checks against Discord. Only the user starts it, outside OpenCode.</summary>
internal static class DoctorCommand
{
    private const long PresenceFlags = (1L << 12) | (1L << 13);
    private const long GuildMembersFlags = (1L << 14) | (1L << 15);
    private const long MessageContentFlags = (1L << 18) | (1L << 19);

    /// <summary>Runs the checks and prints one line per check; nothing is modified.</summary>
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
        var config = session.Configuration;

        var directory = services.LogDirectory();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, LogLocator.BaseName("doctor", services.Time.GetUtcNow()) + ".jsonl");
        await using var file = new StreamWriter(path, append: false, new UTF8Encoding(false));
        session.Runtime.Journal = new JournalWriter(file, session.Runtime.Redactor, services.Time, new ThirdPartyFilter(config));

        PreflightResult bot;
        try
        {
            bot = await Preflight.RunAsync(session, requireWhitelist: false, cancellationToken).ConfigureAwait(false);
        }
        catch (ProbeRefusalException refusal)
        {
            Say($"FAIL  the token or the application: {refusal.Message}");
            return ExitCodes.Refused;
        }

        Say($"ok    the token is the bot {bot.Username} of the configured application");

        var outside = bot.GuildIds.Count(id => !config.WhitelistedGuilds.Contains(id));
        Say(
            outside == 0
                ? $"ok    the bot is only in the {bot.GuildIds.Count} whitelisted guild(s)"
                : $"FAIL  the bot is a member of {outside} guild(s) outside the whitelist: `run` and `sweep` will refuse"
        );

        if (config.Get("Guilds:G2") is { } g2)
        {
            Say(bot.GuildIds.Contains(g2) ? "FAIL  the bot is a member of $G2 (it must not be)" : "ok    the bot is not a member of $G2");
        }

        await CheckChannelAsync(session, config, Say, cancellationToken).ConfigureAwait(false);
        await CheckOperatorAsync(session, config, Say, cancellationToken).ConfigureAwait(false);
        await CheckOwnersAsync(session, config, bot, Say, cancellationToken).ConfigureAwait(false);

        Say(
            $"info  privileged intents enabled in the portal: members {Flag(bot.ApplicationFlags, GuildMembersFlags)}, "
                + $"message content {Flag(bot.ApplicationFlags, MessageContentFlags)}, presence {Flag(bot.ApplicationFlags, PresenceFlags)}"
        );
        await CheckGatewayAsync(session, Say, cancellationToken).ConfigureAwait(false);

        foreach (var key in config.Pairs.Where(p => p.Key.StartsWith("Guilds:", StringComparison.OrdinalIgnoreCase)))
        {
            var shard = (ulong.Parse(key.Value, CultureInfo.InvariantCulture) >> 22) % 2;
            Say($"info  ${key.Key["Guilds:".Length..]} falls on shard {shard} of 2");
        }

        foreach (var scenario in services.Catalog.All)
        {
            var plan = ScenarioPlans.Build(scenario);
            var missing = config.Missing(plan.Requires);
            Say(
                missing.Count > 0 ? $"warn  {plan.Id} lacks {string.Join(", ", missing)}"
                : Preflight.GuildProblem(config, plan, bot) is { } problem ? $"warn  {problem}"
                : $"ok    {plan.Id} can run"
            );
        }

        Say($"journal: {path}");
        return ExitCodes.Completed;
    }

    private static string Flag(long flags, long mask) => (flags & mask) != 0 ? "on" : "off";

    private static async Task CheckChannelAsync(
        IProbeSession session,
        Configuration.ProbeConfiguration config,
        Action<string> say,
        CancellationToken cancellationToken
    )
    {
        if (config.Get("Channels:CH1") is not { } channel || config.Get("Guilds:G1") is not { } guild)
        {
            say("warn  Channels:CH1 or Guilds:G1 is not configured: the channel check is skipped");
            return;
        }

        try
        {
            var body = await Preflight.GetAsync(session, $"/channels/{channel}", cancellationToken, "doctor").ConfigureAwait(false);
            say(body?["guild_id"]?.ToString() == guild ? "ok    $CH1 belongs to $G1" : "FAIL  $CH1 does not belong to $G1");
        }
        catch (ProbeRefusalException refusal)
        {
            say($"FAIL  $CH1 cannot be read: {refusal.Message}");
        }
    }

    private static async Task CheckOperatorAsync(
        IProbeSession session,
        Configuration.ProbeConfiguration config,
        Action<string> say,
        CancellationToken cancellationToken
    )
    {
        if (config.Get("Users:Operator") is not { } user || config.Get("Guilds:G1") is not { } guild)
        {
            say("warn  Users:Operator or Guilds:G1 is not configured: the operator check is skipped");
            return;
        }

        try
        {
            _ = await Preflight.GetAsync(session, $"/guilds/{guild}/members/{user}", cancellationToken, "doctor").ConfigureAwait(false);
            say("ok    the operator is a member of $G1");
        }
        catch (ProbeRefusalException refusal)
        {
            say($"FAIL  the operator is not readable in $G1: {refusal.Message}");
        }
    }

    // The guard does not know the owner of a guild: a ban or a kick of a Users:* account that owns one would target the owner
    // (ADR 0015, amendment 15F, section 4, assumes no Users:* account other than the operator owns a guild).
    private static async Task CheckOwnersAsync(
        IProbeSession session,
        Configuration.ProbeConfiguration config,
        PreflightResult bot,
        Action<string> say,
        CancellationToken cancellationToken
    )
    {
        foreach (var (key, guild) in config.Pairs.Where(p => p.Key.StartsWith("Guilds:", StringComparison.OrdinalIgnoreCase)))
        {
            if (!bot.GuildIds.Contains(guild))
            {
                continue;
            }

            var guildAlias = "$" + key["Guilds:".Length..];
            try
            {
                var body = await Preflight.GetAsync(session, $"/guilds/{guild}", cancellationToken, "doctor").ConfigureAwait(false);
                var owner = body?["owner_id"]?.ToString();
                if (owner is null || owner == config.Operator)
                {
                    continue;
                }

                foreach (var (account, id) in config.Pairs.Where(p => p.Key.StartsWith("Users:", StringComparison.OrdinalIgnoreCase)))
                {
                    if (id == owner)
                    {
                        say(
                            $"warn  ${account["Users:".Length..]} owns {guildAlias}: a ban or kick of that account there would target the "
                                + "owner, which the guard cannot see"
                        );
                    }
                }
            }
            catch (ProbeRefusalException refusal)
            {
                say($"warn  the owner of {guildAlias} was not checked: {refusal.Message}");
            }
        }
    }

    private static async Task CheckGatewayAsync(IProbeSession session, Action<string> say, CancellationToken cancellationToken)
    {
        try
        {
            var body = await Preflight.GetAsync(session, "/gateway/bot", cancellationToken, "doctor").ConfigureAwait(false);
            var limit = body?["session_start_limit"] as JsonObject;
            say($"info  IDENTIFY remaining: {limit?["remaining"]} of {limit?["total"]}, max_concurrency {limit?["max_concurrency"]}");
        }
        catch (ProbeRefusalException refusal)
        {
            say($"warn  GET /gateway/bot failed: {refusal.Message}");
        }
    }
}
