using System.Globalization;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>The tokens of the run. They exist in memory only, and are registered for masking when they are set.</summary>
internal sealed class ProbeCredentials
{
    private readonly string? _bot;
    private readonly string? _secondBot;

    /// <summary>Registers the tokens with the redactor, so that no entry can carry them.</summary>
    public ProbeCredentials(Redactor redactor, string? bot, string? secondBot = null)
    {
        Redactor = redactor;
        _bot = bot;
        _secondBot = secondBot;
        if (bot is not null)
        {
            redactor.Register(bot, "bot-token");
        }

        if (secondBot is not null)
        {
            redactor.Register(secondBot, "second-bot-token");
        }
    }

    /// <summary>The registry the tokens were registered with.</summary>
    public Redactor Redactor { get; }

    /// <summary>The <c>Authorization</c> header value for a kind of authentication, or <see langword="null"/> for none.</summary>
    internal string? HeaderFor(ProbeAuth auth) =>
        auth switch
        {
            ProbeAuth.Bot => _bot is null ? throw new ProbeGuardException("No bot token is available for this request.") : "Bot " + _bot,
            ProbeAuth.SecondBot => _secondBot is null
                ? throw new ProbeGuardException("This request needs the second bot, whose token was not typed.")
                : "Bot " + _secondBot,
            _ => null,
        };

    /// <summary>
    /// The bare bot token an <c>IDENTIFY</c> or a <c>RESUME</c> of a raw connection carries. Only the Gateway code reads it, when it
    /// renders a frame; a scenario describes the frame (<c>TokenKind.Bot</c>) and never sees the value.
    /// </summary>
    internal string BotTokenForGateway() => _bot ?? throw new ProbeGuardException("No bot token is available for this Gateway frame.");

    /// <inheritdoc />
    public override string ToString() => "ProbeCredentials(<hidden>)";
}

/// <summary>The invalid-response budget: 401, 403 and 429 count, and the run stops at the limit (ADR 0015 section 2).</summary>
internal sealed class InvalidResponseBudget(int limit = InvalidResponseBudget.DefaultLimit)
{
    /// <summary>One hundredth of the threshold at which Discord blocks an IP.</summary>
    public const int DefaultLimit = 100;

    /// <summary>How many 401, 403 and 429 were received.</summary>
    public int Count { get; private set; }

    /// <summary>True once the limit is reached.</summary>
    public bool Exhausted => Count >= limit;

    /// <summary>Counts one invalid response.</summary>
    public void Record() => Count++;
}

/// <summary>What the REST handler shares with the run: credentials, guards, budget and the current journal.</summary>
internal sealed class RestRuntime(Redactor redactor, ProbeCredentials credentials, TargetPolicy policy, string userAgent)
{
    /// <summary>The masking of secrets.</summary>
    public Redactor Redactor { get; } = redactor;

    /// <summary>The tokens.</summary>
    public ProbeCredentials Credentials { get; } = credentials;

    /// <summary>The guard of the targets.</summary>
    public TargetPolicy Policy { get; } = policy;

    /// <summary>The invalid-response budget of the whole launch.</summary>
    public InvalidResponseBudget Budget { get; init; } = new();

    /// <summary>The <c>User-Agent</c> header.</summary>
    public string UserAgent { get; } = userAgent;

    /// <summary>The journal the handler writes <c>rest</c> entries to; swapped for each scenario.</summary>
    public IJournal Journal { get; set; } = NullJournal.Instance;

    /// <summary>Pause between two requests.</summary>
    public TimeSpan Pacing { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// How long one attempt (sending and reading the response) may take. The waits for a 429, a quota bucket or the pacing are
    /// outside it, so the HTTP client has no timeout of its own.
    /// </summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many times a 429 is replayed.</summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>
    /// The longest wait for a 429 or an exhausted quota bucket a request sits through: a longer one is not waited, the request is
    /// not sent and its step is inconclusive with the announced duration. The pacing between two requests is not such a wait.
    /// </summary>
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The same cap for a cleanup request, wider: what it cannot remove is listed as a leftover.</summary>
    public TimeSpan MaxCleanupWait { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Where the waits are announced (duration and route, aliases only): the console of the run.</summary>
    public Action<string> Notify { get; set; } = static _ => { };
}

/// <summary>A wait as the console and the journal say it.</summary>
internal static class WaitText
{
    /// <summary><c>47 h 59 min</c>, <c>5 min 30 s</c> or <c>1.5 s</c>.</summary>
    public static string Of(TimeSpan wait) =>
        wait >= TimeSpan.FromHours(1) ? string.Create(CultureInfo.InvariantCulture, $"{(long)wait.TotalHours} h {wait.Minutes} min")
        : wait >= TimeSpan.FromMinutes(1) ? string.Create(CultureInfo.InvariantCulture, $"{wait.Minutes} min {wait.Seconds} s")
        : string.Create(CultureInfo.InvariantCulture, $"{wait.TotalSeconds:0.#} s");
}
