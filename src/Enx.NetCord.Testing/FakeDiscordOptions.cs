using NetCord.Gateway;

namespace Enx.NetCord.Testing;

/// <summary>Configures an isolated in-memory Discord instance.</summary>
public sealed class FakeDiscordOptions
{
    /// <summary>Gets the clock to use, or null to use the fake's fixed virtual clock.</summary>
    /// <remarks>
    /// The IDs of the fake encode the instant it reads, so it must not read a date before 2015-01-01, the start of the snowflake timestamps:
    /// give a <c>FakeTimeProvider</c> a recent start date, its default is in 2000.
    /// </remarks>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>Gets the ID source, or null to create a deterministic generator for this fake.</summary>
    public ISnowflakeGenerator? SnowflakeGenerator { get; init; }

    /// <summary>Gets the raw test bot token, or null to synthesize one.</summary>
    /// <remarks>
    /// A token must be accepted by the <c>NetCord.BotToken</c> constructor; the nonzero ID it encodes is the ID of the
    /// bot user and of the application. When <see cref="ApplicationId"/> is also set, both must be equal.
    /// </remarks>
    public string? BotToken { get; init; }

    /// <summary>Gets the bot and application ID, or null to derive it from the token or allocate it.</summary>
    public ulong? ApplicationId { get; init; }

    /// <summary>Gets the policy for unimplemented REST routes. Defaults to <see cref="UnimplementedRouteMode.Lenient"/>.</summary>
    public UnimplementedRouteMode UnimplementedRoutes { get; init; }

    /// <summary>Gets the privileged intents enabled for the application, as in the Developer Portal. Defaults to all three.</summary>
    /// <remarks>
    /// <para>
    /// Identifying with a privileged intent that is not listed closes the connection with 4014.
    /// </para>
    /// <para>
    /// Without <see cref="GatewayIntents.MessageContent"/>, the REST responses answered to the bot also hide the <c>content</c>,
    /// <c>embeds</c>, <c>attachments</c>, <c>components</c> and <c>poll</c> of a guild message it may not read (one it did not send and that
    /// does not mention it), and forwarding such a message is refused with <c>160014</c>. The stored messages do not change. A Gateway
    /// session is filtered on the intents it identifies with.
    /// </para>
    /// <para>
    /// <see cref="FakeDiscord.Create(FakeDiscordOptions?)"/> throws <see cref="ArgumentException"/> when the value contains a bit
    /// that is not a privileged intent (<see cref="GatewayIntents.GuildUsers"/>, <see cref="GatewayIntents.GuildPresences"/>,
    /// <see cref="GatewayIntents.MessageContent"/>).
    /// </para>
    /// </remarks>
    public GatewayIntents PrivilegedIntents { get; init; } =
        GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.MessageContent;

    /// <summary>Gets the heartbeat interval announced in Hello. Defaults to 45 seconds.</summary>
    /// <remarks>
    /// NetCord heartbeats on a real timer: with the default, no heartbeat is sent during a test. Lower it only to exercise
    /// heartbeats; this is the one setting that involves real time. The interval is sent in whole milliseconds.
    /// <see cref="FakeDiscord.Create(FakeDiscordOptions?)"/> throws <see cref="ArgumentOutOfRangeException"/> outside 1 ms to
    /// 4 294 967 294 ms, the range a .NET periodic timer accepts.
    /// </remarks>
    public TimeSpan GatewayHeartbeatInterval { get; init; } = TimeSpan.FromSeconds(45);
}
