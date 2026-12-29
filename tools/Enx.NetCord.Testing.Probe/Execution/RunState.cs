using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>A reference or secret that has no value at this point of the run (a capture whose step failed, a missing key).</summary>
internal sealed class UnresolvedException(string message) : Exception(message);

/// <summary>The values a run resolves: configured IDs, created resources, captures and secrets.</summary>
internal sealed class RunState(ProbeConfiguration configuration, string runId)
{
    private const string TokenAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    private readonly Dictionary<Ref, string> _ids = new();
    private readonly Dictionary<SecretRef, string> _secrets = new();
    private readonly Dictionary<Ref, string> _names = new();
    private readonly Dictionary<SecretRef, long> _received = new();

    /// <summary>Remembers when the interaction that carried a token came in (a timestamp of the clock of the run).</summary>
    public void Received(SecretRef token, long at) => _received[token] = at;

    /// <summary>When the interaction of a token (or of the token it alters) came in, or <see langword="null"/>.</summary>
    public long? ReceivedAt(SecretRef token) =>
        _received.TryGetValue(token, out var at) ? at
        : token.AlteredFrom is { } origin ? ReceivedAt(origin)
        : null;

    /// <summary>Remembers the name a user knows a created resource by (<c>#probe-room-101500</c>).</summary>
    public void Name(Ref reference, string name) => _names[reference] = name;

    /// <summary>How an instruction shows a reference: the name of a created resource, else its label (never an ID).</summary>
    public string Name(Ref reference) => _names.GetValueOrDefault(reference) ?? reference.Label;

    /// <summary>
    /// What the user knows a reference by: the name of a created resource or the alias of a configured one, or
    /// <see langword="null"/> (a capture, whose label says nothing to them).
    /// </summary>
    public string? KnownName(Ref reference) =>
        _names.GetValueOrDefault(reference) ?? (reference.Kind == RefKind.Configured ? reference.Label : null);

    /// <summary>The identifier of this run, put in the names of the temporary resources.</summary>
    public string RunId { get; } = runId;

    /// <summary>The clock of the run, which dates the bodies with a <see cref="FromNow"/>.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The bot user ID, read by the pre-flight checks, if known.</summary>
    public string? BotId { get; set; }

    /// <summary>The guilds the bot is a member of, read by the pre-flight checks; <see langword="null"/> when unknown (every whitelisted guild then counts).</summary>
    public IReadOnlyList<string>? MemberGuilds { get; set; }

    /// <summary>Gives a captured or created reference its value.</summary>
    public void Define(Ref reference, string id) => _ids[reference] = id;

    /// <summary>Gives a secret its value (already registered for masking by the caller).</summary>
    public void Define(SecretRef secret, string value) => _secrets[secret] = value;

    /// <summary>The ID of a reference, or <see langword="null"/> when it has none.</summary>
    public string? TryResolve(Ref reference) =>
        reference.Kind switch
        {
            RefKind.Unknown => TargetPolicy.Sentinel,
            RefKind.Bot => BotId,
            RefKind.Temporary or RefKind.Captured => _ids.GetValueOrDefault(reference),
            RefKind.ShardGuild => GuildOnShard(reference),
            _ => reference.ConfigurationKey is { } key ? configuration.Get(key) : null,
        };

    /// <summary>The first whitelisted guild the bot is in whose shard (<c>(id &gt;&gt; 22) % count</c>) is the one asked for.</summary>
    private string? GuildOnShard(Ref reference) =>
        configuration
            .WhitelistedGuilds.Where(id => MemberGuilds is null || MemberGuilds.Contains(id))
            .FirstOrDefault(id =>
                ulong.TryParse(id, out var value) && (int)((value >> 22) % (ulong)reference.ShardCount) == reference.Shard
            );

    /// <summary>The ID of a reference; throws <see cref="UnresolvedException"/> when it has none.</summary>
    public string Resolve(Ref reference) =>
        TryResolve(reference)
        ?? throw new UnresolvedException(
            reference.Kind switch
            {
                RefKind.Captured or RefKind.Temporary =>
                    $"{reference.Label} has no value: the step or setup that defines it failed or was not selected",
                RefKind.Bot => "the bot user ID is not known",
                RefKind.ShardGuild =>
                    $"no configured guild the bot is in maps to shard {reference.Shard} of {reference.ShardCount} (add a guild under Guilds:*)",
                _ => $"{reference.Label} is not configured ({reference.ConfigurationKey})",
            }
        );

    /// <summary>
    /// The value of a secret. An altered token is derived here and registered for masking under its own alias before
    /// any request can carry it.
    /// </summary>
    public string Resolve(SecretRef secret, Redactor redactor)
    {
        if (_secrets.TryGetValue(secret, out var existing))
        {
            return existing;
        }

        if (secret.AlteredFrom is null)
        {
            throw new UnresolvedException($"{secret.Label} has no value: the step that captures it failed or was not selected");
        }

        var origin = Resolve(secret.AlteredFrom, redactor);
        var altered = Alter(origin);
        redactor.RegisterAltered(altered, redactor.Register(origin, secret.Kind));
        _secrets[secret] = altered;
        return altered;
    }

    /// <summary>A copy of the token with its last four characters replaced: plausible, different, same prefix.</summary>
    internal static string Alter(string token)
    {
        var chars = token.ToCharArray();
        for (var i = Math.Max(0, chars.Length - 4); i < chars.Length; i++)
        {
            var index = TokenAlphabet.IndexOf(chars[i], StringComparison.Ordinal);
            chars[i] = index < 0 ? 'x' : TokenAlphabet[(index + 1) % TokenAlphabet.Length];
        }

        return new string(chars);
    }
}

/// <summary>Turns a declared request into the request the transport sends.</summary>
internal static class RequestFactory
{
    /// <summary>Resolves the references, applies the defaults and returns the request.</summary>
    /// <param name="spec">The declared request.</param>
    /// <param name="step">The step number, or <c>setup</c> / <c>cleanup</c>.</param>
    /// <param name="state">The values of the run.</param>
    /// <param name="redactor">The masking registry (secrets of the route are registered before the request is built).</param>
    /// <param name="expectation">The expectation of the step, which decides how a 429 and a 401 are treated.</param>
    /// <param name="isCleanup">True for a cleanup request.</param>
    public static ProbeRestRequest Build(
        ProbeRequestSpec spec,
        string step,
        RunState state,
        Redactor redactor,
        RestExpectation? expectation,
        bool isCleanup = false
    )
    {
        var path = new StringBuilder();
        long? interaction = null;
        foreach (var part in spec.Route.Parts)
        {
            switch (part)
            {
                case RoutePart.Literal literal:
                    path.Append(literal.Text);
                    break;
                case RoutePart.Reference reference:
                    path.Append(state.Resolve(reference.Value));
                    break;
                case RoutePart.Secret secret:
                    path.Append(state.Resolve(secret.Value, redactor));
                    interaction ??= state.ReceivedAt(secret.Value);
                    break;
            }
        }

        string? body = spec.RawBody;
        if (spec.Body is { } json)
        {
            var text = json.Render(
                    reference => state.Resolve(reference),
                    offset => (state.Time.GetUtcNow() + offset).ToString("yyyy-MM-ddTHH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                )
                .Replace("<run>", state.RunId, StringComparison.Ordinal);
            var node = JsonNode.Parse(text);
            node = RequestDefaults.WithAllowedMentions(spec.Method, spec.Route.Template, node, spec.KeepAllowedMentions);
            body = node?.ToJsonString(
                new JsonSerializerOptions
                {
                    WriteIndented = false,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }
            );
        }

        IReadOnlyList<KeyValuePair<string, string>> query = spec.RefQuery is { Count: > 0 } refs
            ? [.. spec.Query, .. refs.Select(pair => KeyValuePair.Create(pair.Key, state.Resolve(pair.Value)))]
            : spec.Query;

        return new ProbeRestRequest(
            spec.Method,
            path.ToString(),
            spec.Route.Render(),
            query,
            spec.Headers,
            body,
            spec.Auth,
            step,
            expectation?.Status == 429,
            expectation is null ? null : expectation.AllStatuses().ToHashSet(),
            isCleanup
        )
        {
            InteractionReceivedAt = interaction,
            Files = spec.Files,
            RawBytes = spec.RawBytes,
            Form = spec.Form is { } form
                ? form with
                {
                    Fields =
                    [
                        .. form.Fields.Select(field =>
                            KeyValuePair.Create(field.Key, field.Value.Replace("<run>", state.RunId, StringComparison.Ordinal))
                        ),
                    ],
                }
                : null,
            Exemption = spec.Exemption is { } declared
                ? new SendExemption(declared.Kind, declared.Accounts.Select(state.Resolve).ToHashSet(StringComparer.Ordinal))
                : null,
        };
    }
}
