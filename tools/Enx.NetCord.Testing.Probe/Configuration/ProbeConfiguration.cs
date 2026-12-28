using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Journal;

namespace Enx.NetCord.Testing.Probe.Configuration;

/// <summary>The configuration is not usable: a token key, a malformed ID, a missing key.</summary>
internal sealed class ProbeConfigurationException(string message) : Exception(message);

/// <summary>
/// The IDs of the test guilds, channels and accounts (ADR 0015 section 6). It never holds a token: a <c>Token</c> key in
/// any source makes the tool refuse to start.
/// </summary>
internal sealed partial class ProbeConfiguration
{
    /// <summary>The user-agent URL used when none is configured: neutral, it does not reveal the repository.</summary>
    internal const string DefaultUserAgentUrl = "https://example.com";

    private readonly Dictionary<string, string> _values;

    private ProbeConfiguration(Dictionary<string, string> values) => _values = values;

    /// <summary>An empty configuration.</summary>
    public static ProbeConfiguration Empty { get; } = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Builds a configuration from flat <c>Section:Key</c> pairs. Throws when a key is <c>Token</c> (or ends with
    /// <c>:Token</c>), or when an ID key is not a snowflake.
    /// </summary>
    public static ProbeConfiguration FromPairs(IEnumerable<KeyValuePair<string, string?>> pairs)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in pairs)
        {
            if (IsTokenKey(key))
            {
                throw new ProbeConfigurationException(
                    $"The configuration key '{key}' looks like a token. The tool never reads a token from a configuration source: "
                        + "remove the key (user-secrets or ENX_PROBE_* variables), regenerate the token in the developer portal, and type it when the tool asks."
                );
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (Redactor.TryFindLeak(value, out var family))
            {
                throw new ProbeConfigurationException(
                    $"The value of the configuration key '{key}' has the shape of a {family.ToString().ToLowerInvariant()} token. The tool never reads a token from "
                        + "a configuration source: remove the key, regenerate the token in the developer portal, and type it when the tool asks."
                );
            }

            if (IsIdKey(key) && !Snowflake().IsMatch(value))
            {
                throw new ProbeConfigurationException($"The configuration key '{key}' must be a snowflake (15 to 20 digits).");
            }

            values[key] = value.Trim();
        }

        // UR-025 makes the bot leave $G3: the same guild copied under another key would make it leave a guild that is still needed.
        if (
            values.TryGetValue("Guilds:G3", out var left)
            && values.FirstOrDefault(p =>
                p.Value == left
                && p.Key.StartsWith("Guilds:", StringComparison.OrdinalIgnoreCase)
                && !p.Key.Equals("Guilds:G3", StringComparison.OrdinalIgnoreCase)
            )
                is { Key: { } other }
        )
        {
            throw new ProbeConfigurationException(
                $"The configuration keys 'Guilds:G3' and '{other}' name the same guild: UR-025 makes the bot leave $G3, so give it a guild of its own."
            );
        }

        // $G5 stands for "a guild other than $G1": the same one under both keys would make its steps prove nothing.
        if (values.TryGetValue("Guilds:G5", out var other5) && values.GetValueOrDefault("Guilds:G1") == other5)
        {
            throw new ProbeConfigurationException(
                "The configuration keys 'Guilds:G5' and 'Guilds:G1' name the same guild: $G5 is a second guild of the bot, with a custom emoji."
            );
        }

        return new ProbeConfiguration(values);
    }

    /// <summary>True when the key names a token, whatever its section.</summary>
    internal static bool IsTokenKey(string key)
    {
        var last = key.Split(':', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? key;
        return last.Contains("token", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The value of a key, or <see langword="null"/>.</summary>
    public string? Get(string key) => _values.GetValueOrDefault(key);

    /// <summary>Every configured pair, ordered by key.</summary>
    public IEnumerable<KeyValuePair<string, string>> Pairs => _values.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>The application ID, if configured.</summary>
    public string? ApplicationId => Get("ApplicationId");

    /// <summary>The URL put in the <c>User-Agent</c>.</summary>
    public string UserAgentUrl => Get("UserAgentUrl") ?? DefaultUserAgentUrl;

    /// <summary>Every <c>Guilds:*</c> value: the whitelist.</summary>
    public IReadOnlyList<string> WhitelistedGuilds => [.. Section("Guilds").Select(p => p.Value)];

    /// <summary>Every <c>Users:*</c> value: the accounts the tool may message, and nothing else.</summary>
    public IReadOnlyList<string> ConfiguredUsers => [.. Section("Users").Select(p => p.Value)];

    /// <summary>The channels the configuration names (<c>Channels:*</c>): channels of guilds, never private channels.</summary>
    public IReadOnlyList<string> ConfiguredChannels => [.. Section("Channels").Select(p => p.Value)];

    /// <summary>The operator account, which the tool never bans or kicks.</summary>
    public string? Operator => Get("Users:Operator");

    /// <summary>The IDs of every ID key, with the alias the summary shows (<c>$G1</c>, <c>$APP</c>).</summary>
    public IReadOnlyDictionary<string, string> Aliases
    {
        get
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in _values.Where(p => IsIdKey(p.Key)))
            {
                map[
                    key == "ApplicationId" ? "$APP"
                    : key == "SecondBot:ApplicationId" ? "$SECONDAPP"
                    : "$" + key[(key.IndexOf(':') + 1)..]
                ] = value;
            }

            return map;
        }
    }

    /// <summary>Every configured ID that is not a guild: what a route may name.</summary>
    public IReadOnlyList<string> NonGuildIds =>
        [.. _values.Where(p => IsIdKey(p.Key) && !p.Key.StartsWith("Guilds:", StringComparison.OrdinalIgnoreCase)).Select(p => p.Value)];

    /// <summary>The keys of <paramref name="required"/> that are not configured.</summary>
    public IReadOnlyList<string> Missing(IEnumerable<string> required) => [.. required.Where(key => !_values.ContainsKey(key))];

    /// <summary>The ID keys the <c>configure</c> command asks for, with their meaning.</summary>
    internal static IReadOnlyList<(string Key, string Meaning, bool Required)> KnownKeys { get; } =
    [
        ("ApplicationId", "ID of the test application ($APP)", true),
        ("Guilds:G1", "guild where the bot is a member ($G1)", true),
        ("Channels:CH1", "a text channel of $G1 where the bot can write ($CH1)", true),
        ("Guilds:G2", "guild where the bot is NOT a member ($G2)", false),
        ("Channels:CH2", "a channel of $G2 ($CH2)", false),
        ("Guilds:G3", "guild where the bot is a member and that UR-025 makes it leave ($G3)", false),
        ("Guilds:G4", "another guild of the bot: UR-025 pages through three guilds at least ($G4)", false),
        ("Guilds:G5", "a second guild of the bot with a custom emoji of its own, for UR-014, UR-078 and UR-176 ($G5)", false),
        ("Guilds:G6", "a guild just created, with the bot in it, to read its default permissions (UR-194, $G6)", false),
        ("Users:Operator", "your own account, which does the human gestures", false),
        ("Users:Second", "your second account, target of bans and kicks", false),
        ("Users:OtherBot", "ID of another bot", false),
        ("SecondBot:ApplicationId", "optional second bot application (its token is typed at launch)", false),
        ("UserAgentUrl", "URL put in the User-Agent (default: a neutral one)", false),
        ("Channels:Media", "a media channel of $G1 created by hand, which a bot cannot create ($Media)", false),
        ("Channels:Join", "a channel of $G1 whose newest message is a join message, for UR-153 3 and UR-128 m.2 to m.4 ($Join)", false),
        ("Stickers:G2Sticker", "ID of a sticker of a guild the bot is NOT in, for UR-080 6 ($G2Sticker)", false),
    ];

    private IEnumerable<KeyValuePair<string, string>> Section(string section) =>
        _values
            .Where(p => p.Key.StartsWith(section + ":", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase);

    private static bool IsIdKey(string key) =>
        key.Equals("ApplicationId", StringComparison.OrdinalIgnoreCase)
        || key.Equals("SecondBot:ApplicationId", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("Guilds:", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("Channels:", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("Users:", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("Stickers:", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\d{15,20}$")]
    private static partial Regex Snowflake();
}
