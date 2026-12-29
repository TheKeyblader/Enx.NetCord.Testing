using Microsoft.Extensions.Options;
using NetCord;
using NetCord.Gateway;
using NetCord.Hosting;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Rest;

namespace Enx.NetCord.Testing.Hosting;

/// <summary>
/// Wires the options of the NetCord.Hosting clients of one host to one fake (ADR 0010, § 1). It knows no rule of its own: it asks the core for a
/// wired configuration, copies it into the options, and remembers what it wrote.
/// </summary>
/// <remarks>
/// Post-configuration runs in registration order, so what the bot registered before is kept or replaced by the rules of the core, and what is
/// registered later may undo the wiring. Validation runs after all of them: options that lost the transport of the fake are never handed to a
/// client.
/// </remarks>
/// <param name="discord">The fake.</param>
internal sealed class HostWiring(FakeDiscord discord)
    : ITokenFactory,
        IPostConfigureOptions<GatewayClientOptions>,
        IPostConfigureOptions<ShardedGatewayClientOptions>,
        IPostConfigureOptions<RestClientOptions>,
        IValidateOptions<GatewayClientOptions>,
        IValidateOptions<ShardedGatewayClientOptions>,
        IValidateOptions<RestClientOptions>
{
    private readonly OptionsSeal<GatewayClientOptions> _gateway = new(
        (nameof(GatewayClientOptions.WebSocketConnectionProvider), options => options.WebSocketConnectionProvider),
        (nameof(GatewayClientOptions.Compression), options => options.Compression),
        (nameof(GatewayClientOptions.Hostname), options => options.Hostname),
        (nameof(GatewayClientOptions.RestClientConfiguration), options => options.RestClientConfiguration),
        (nameof(GatewayClientOptions.Token), options => options.Token),
        (nameof(GatewayClientOptions.PublicKey), options => options.PublicKey)
    );

    private readonly OptionsSeal<ShardedGatewayClientOptions> _sharded = new(
        (nameof(ShardedGatewayClientOptions.WebSocketConnectionProviderFactory), options => options.WebSocketConnectionProviderFactory),
        (nameof(ShardedGatewayClientOptions.WebSocketConnectionProvider), options => options.WebSocketConnectionProvider),
        (nameof(ShardedGatewayClientOptions.CompressionFactory), options => options.CompressionFactory),
        (nameof(ShardedGatewayClientOptions.Compression), options => options.Compression),
        (nameof(ShardedGatewayClientOptions.Hostname), options => options.Hostname),
        (nameof(ShardedGatewayClientOptions.RestClientConfiguration), options => options.RestClientConfiguration),
        (nameof(ShardedGatewayClientOptions.Token), options => options.Token),
        (nameof(ShardedGatewayClientOptions.PublicKey), options => options.PublicKey),
        // Not the transport, but computed from what the bot had set: changed later, a time seam would meet the factory of the fake, which NetCord
        // refuses with an error that hides the cause, and the shard count would leave a MaxConcurrency that costs five real seconds per bucket.
        (nameof(ShardedGatewayClientOptions.ReconnectStrategyFactory), options => options.ReconnectStrategyFactory),
        (nameof(ShardedGatewayClientOptions.ReconnectStrategy), options => options.ReconnectStrategy),
        (nameof(ShardedGatewayClientOptions.RateLimiterProviderFactory), options => options.RateLimiterProviderFactory),
        (nameof(ShardedGatewayClientOptions.RateLimiterProvider), options => options.RateLimiterProvider),
        (nameof(ShardedGatewayClientOptions.LatencyTimerFactory), options => options.LatencyTimerFactory),
        (nameof(ShardedGatewayClientOptions.LatencyTimer), options => options.LatencyTimer),
        (nameof(ShardedGatewayClientOptions.TotalShardCount), options => options.TotalShardCount),
        (nameof(ShardedGatewayClientOptions.ShardRange), options => options.ShardRange),
        (nameof(ShardedGatewayClientOptions.MaxConcurrency), options => options.MaxConcurrency)
    );

    private readonly OptionsSeal<RestClientOptions> _rest = new(
        (nameof(RestClientOptions.RequestHandler), options => options.RequestHandler),
        (nameof(RestClientOptions.Hostname), options => options.Hostname),
        (nameof(RestClientOptions.RateLimitManager), options => options.RateLimitManager),
        (nameof(RestClientOptions.Token), options => options.Token),
        (nameof(RestClientOptions.PublicKey), options => options.PublicKey)
    );

    /// <summary>Gets the fake this host is wired to.</summary>
    public FakeDiscord Discord => discord;

    /// <summary>Describes options or services that do not lead to the fake anymore.</summary>
    /// <param name="culprit">What was replaced: a property of the options, or a service.</param>
    /// <returns>The exception to throw.</returns>
    public static InvalidOperationException NoLongerWired(string culprit) =>
        new(
            $"The NetCord options of the host no longer carry the wiring of the fake ({culprit}): something configured them after "
                + "AddFakeDiscord. Call AddFakeDiscord last."
        );

    /// <summary>Returns the token instance of the fake whatever the text, so that its barriers and commands recognize the client of the host.</summary>
    public IToken CreateToken(string token) => discord.Token;

    /// <inheritdoc/>
    public void PostConfigure(string? name, GatewayClientOptions options)
    {
        if (!IsDefault(name))
        {
            return;
        }

        var wired = discord.CreateGatewayClientConfiguration(
            new()
            {
                ReconnectStrategy = options.ReconnectStrategy,
                RateLimiterProvider = options.RateLimiterProvider,
                LatencyTimer = options.LatencyTimer,
                RestClientConfiguration = options.RestClientConfiguration,
            }
        );
        options.WebSocketConnectionProvider = wired.WebSocketConnectionProvider;
        options.Compression = wired.Compression;
        options.Hostname = wired.Hostname;
        options.RestClientConfiguration = wired.RestClientConfiguration;
        options.ReconnectStrategy = wired.ReconnectStrategy;
        options.RateLimiterProvider = wired.RateLimiterProvider;
        options.LatencyTimer = wired.LatencyTimer;
        SetIdentity(options);
        _gateway.Seal(options);
    }

    /// <inheritdoc/>
    public void PostConfigure(string? name, ShardedGatewayClientOptions options)
    {
        if (!IsDefault(name))
        {
            return;
        }

        // The factories of one configuration go together: the reconnect strategy of a shard needs the provider made for that shard.
        var wired = discord.CreateShardedGatewayClientConfiguration(
            new()
            {
                ReconnectStrategyFactory = ToFactory(options.ReconnectStrategy, options.ReconnectStrategyFactory),
                RateLimiterProviderFactory = ToFactory(options.RateLimiterProvider, options.RateLimiterProviderFactory),
                LatencyTimerFactory = ToFactory(options.LatencyTimer, options.LatencyTimerFactory),
                RestClientConfiguration = options.RestClientConfiguration,
                MaxConcurrency = options.MaxConcurrency,
                ShardRange = options.ShardRange,
                TotalShardCount = options.TotalShardCount,
            }
        );
        (options.WebSocketConnectionProvider, options.WebSocketConnectionProviderFactory) = Rewire(
            options.WebSocketConnectionProvider,
            options.WebSocketConnectionProviderFactory,
            wired.WebSocketConnectionProviderFactory
        );
        (options.Compression, options.CompressionFactory) = Rewire(
            options.Compression,
            options.CompressionFactory,
            wired.CompressionFactory
        );
        (options.ReconnectStrategy, options.ReconnectStrategyFactory) = Rewire(
            options.ReconnectStrategy,
            options.ReconnectStrategyFactory,
            wired.ReconnectStrategyFactory
        );
        (options.RateLimiterProvider, options.RateLimiterProviderFactory) = Rewire(
            options.RateLimiterProvider,
            options.RateLimiterProviderFactory,
            wired.RateLimiterProviderFactory
        );
        (options.LatencyTimer, options.LatencyTimerFactory) = Rewire(
            options.LatencyTimer,
            options.LatencyTimerFactory,
            wired.LatencyTimerFactory
        );
        options.Hostname = wired.Hostname;
        options.RestClientConfiguration = wired.RestClientConfiguration;
        options.MaxConcurrency = wired.MaxConcurrency;
        options.TotalShardCount = wired.TotalShardCount;
        SetIdentity(options);
        _sharded.Seal(options);
    }

    /// <inheritdoc/>
    public void PostConfigure(string? name, RestClientOptions options)
    {
        if (!IsDefault(name))
        {
            return;
        }

        var wired = discord.CreateRestClientConfiguration();
        options.Hostname = wired.Hostname;
        options.RequestHandler = wired.RequestHandler;
        options.RateLimitManager = wired.RateLimitManager;
        SetIdentity(options);
        _rest.Seal(options);
    }

    /// <inheritdoc/>
    public ValidateOptionsResult Validate(string? name, GatewayClientOptions options) => Validate(name, options, _gateway);

    /// <inheritdoc/>
    public ValidateOptionsResult Validate(string? name, ShardedGatewayClientOptions options) => Validate(name, options, _sharded);

    /// <inheritdoc/>
    public ValidateOptionsResult Validate(string? name, RestClientOptions options) => Validate(name, options, _rest);

    /// <summary>Throws when options resolved by the host do not carry the transport of the fake; options of an unknown type are not judged.</summary>
    /// <param name="options">The final options.</param>
    /// <exception cref="InvalidOperationException">The options do not carry the transport of the fake.</exception>
    public void Verify(IDiscordOptions options)
    {
        switch (options)
        {
            case GatewayClientOptions gateway:
                _gateway.Verify(gateway);
                break;
            case ShardedGatewayClientOptions sharded:
                _sharded.Verify(sharded);
                break;
            case RestClientOptions rest:
                _rest.Verify(rest);
                break;
        }
    }

    /// <summary>Throws instead of returning a failure, which would reach the developer wrapped in an <c>OptionsValidationException</c>.</summary>
    private static ValidateOptionsResult Validate<TOptions>(string? name, TOptions options, OptionsSeal<TOptions> seal)
        where TOptions : class
    {
        if (!IsDefault(name))
        {
            return ValidateOptionsResult.Skip;
        }

        seal.Verify(options);
        return ValidateOptionsResult.Success;
    }

    /// <summary>NetCord.Hosting only reads the unnamed options.</summary>
    private static bool IsDefault(string? name) => name == Options.DefaultName;

    private void SetIdentity(IDiscordOptions options)
    {
        options.Token = discord.Token.RawToken; // read back by CreateToken, which ignores the text
        options.PublicKey = discord.PublicKey;
    }

    private static Func<Shard, T?>? ToFactory<T>(T? value, Func<Shard, T?>? factory)
        where T : class => value is null ? factory : _ => value;

    /// <summary>
    /// Replaces a seam by the factory of the fake. NetCord refuses a value and a factory together: a bot that set both keeps both, so that it gets
    /// the error it would get in production.
    /// </summary>
    private static (T? Value, Func<Shard, T?>? Factory) Rewire<T>(T? value, Func<Shard, T?>? factory, Func<Shard, T?>? wired)
        where T : class => value is not null && factory is not null ? (value, factory) : (null, wired);
}
