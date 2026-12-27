using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Configuration;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>
/// The guard of the targets (ADR 0015 section 7.3, 7.9): a request only names guilds of the whitelist, IDs that are
/// configured, created by the run or captured from an authorized response, or the sentinel <c>1</c>; it bans nobody
/// outside <c>Users:*</c>, never the operator, and writes private messages to configured accounts only.
/// </summary>
internal sealed partial class TargetPolicy
{
    /// <summary>The ID that stands for a resource that does not exist.</summary>
    public const string Sentinel = "1";

    private readonly HashSet<string> _guilds;
    private readonly HashSet<string> _users;
    private readonly HashSet<string> _ids;
    private readonly string? _operator;

    /// <summary>Creates a policy.</summary>
    public TargetPolicy(IEnumerable<string> guilds, IEnumerable<string> otherConfiguredIds, IEnumerable<string> users, string? operatorId)
    {
        _guilds = new HashSet<string>(guilds, StringComparer.Ordinal);
        _users = new HashSet<string>(users, StringComparer.Ordinal);
        _ids = new HashSet<string>(otherConfiguredIds, StringComparer.Ordinal);
        _operator = operatorId;
    }

    /// <summary>The policy of a configuration.</summary>
    public static TargetPolicy From(ProbeConfiguration configuration) =>
        new(configuration.WhitelistedGuilds, configuration.NonGuildIds, configuration.ConfiguredUsers, configuration.Operator);

    /// <summary>Allows an ID of a resource this run created.</summary>
    public void AllowCreated(string id) => _ids.Add(id);

    /// <summary>Allows an ID read in the response to an authorized request.</summary>
    public void AllowCaptured(string id) => _ids.Add(id);

    /// <summary>Throws <see cref="ProbeGuardException"/> when the request must not be sent.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path after <c>/api/v10</c>, with a leading <c>/</c> and no query.</param>
    /// <param name="body">The JSON body text, if any.</param>
    public void Check(HttpMethod method, string path, string? body)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (!DigitsOnly().IsMatch(segment) || segment == Sentinel)
            {
                continue;
            }

            if (i > 0 && segments[i - 1] == "guilds")
            {
                if (!_guilds.Contains(segment))
                {
                    throw new ProbeGuardException($"The guild at '{Describe(segments, i)}' is not in the whitelist (Guilds:*).");
                }
            }
            else if (!_ids.Contains(segment) && !_guilds.Contains(segment))
            {
                throw new ProbeGuardException(
                    $"The ID at '{Describe(segments, i)}' is neither configured, created by this run nor captured from a response."
                );
            }
        }

        CheckModeration(method, segments);
        CheckDirectMessage(method, path, body);
    }

    private void CheckModeration(HttpMethod method, string[] segments)
    {
        // PUT/DELETE /guilds/{g}/bans/{u} and DELETE /guilds/{g}/members/{u}.
        if (segments.Length != 4 || segments[0] != "guilds")
        {
            return;
        }

        var moderates =
            (segments[2] == "bans" && (method == HttpMethod.Put || method == HttpMethod.Delete))
            || (segments[2] == "members" && method == HttpMethod.Delete);
        if (!moderates)
        {
            return;
        }

        var target = segments[3];
        if (target == _operator)
        {
            throw new ProbeGuardException("A ban or kick never targets the operator account.");
        }

        if (!_users.Contains(target))
        {
            throw new ProbeGuardException("A ban or kick only targets an account configured under Users:*.");
        }
    }

    private void CheckDirectMessage(HttpMethod method, string path, string? body)
    {
        if (method != HttpMethod.Post || path != "/users/@me/channels" || body is null)
        {
            return;
        }

        try
        {
            if (JsonNode.Parse(body) is JsonObject obj && obj["recipient_id"] is { } recipient)
            {
                var id = recipient.ToString().Trim('"');
                if (id != Sentinel && !_users.Contains(id))
                {
                    throw new ProbeGuardException("A direct message is only opened with an account configured under Users:*.");
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: nothing to read; Discord will refuse it.
        }
    }

    private static string Describe(string[] segments, int index) =>
        string.Join(
            '/',
            segments.Select(
                (s, i) =>
                    i == index ? "<id>"
                    : DigitsOnly().IsMatch(s) ? "<id>"
                    : s
            )
        );

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex DigitsOnly();
}
