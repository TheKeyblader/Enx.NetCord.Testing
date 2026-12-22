namespace Enx.NetCord.Testing;

/// <summary>Gateway close codes documented by Discord.</summary>
/// <remarks>
/// Named with a <c>Discord</c> prefix so that a test importing both <c>NetCord.Gateway</c> and this namespace never
/// becomes ambiguous if NetCord adds a type of its own (ADR 0009).
/// </remarks>
public enum DiscordGatewayCloseCode
{
    /// <summary>4000: unknown error; the client may resume. Sent by <see cref="FakeDiscordGateway.Disconnect"/> only.</summary>
    UnknownError = 4000,

    /// <summary>4001: unknown opcode or invalid payload for an opcode.</summary>
    UnknownOpcode = 4001,

    /// <summary>4002: the payload could not be decoded.</summary>
    DecodeError = 4002,

    /// <summary>4003: a payload was sent before identifying.</summary>
    NotAuthenticated = 4003,

    /// <summary>4004: the token is incorrect; the client must not reconnect.</summary>
    AuthenticationFailed = 4004,

    /// <summary>4005: more than one identify payload was sent; the session is over.</summary>
    AlreadyAuthenticated = 4005,

    /// <summary>
    /// 4007: the resume sequence was invalid; the session is over. Sent by <see cref="FakeDiscordGateway.Disconnect"/> only: like Discord, the fake
    /// accepts a sequence it has not reached.
    /// </summary>
    InvalidSequence = 4007,

    /// <summary>
    /// 4008: payloads were sent too quickly; the client may resume. Sent by <see cref="FakeDiscordGateway.Disconnect"/> only: the fake does not count
    /// the payloads.
    /// </summary>
    RateLimited = 4008,

    /// <summary>
    /// 4009: the session timed out; the session is over. Sent by <see cref="FakeDiscordGateway.Disconnect"/> only: no session of the fake expires with
    /// time.
    /// </summary>
    SessionTimedOut = 4009,

    /// <summary>4010: the shard is invalid; the client must not reconnect.</summary>
    InvalidShard = 4010,

    /// <summary>4011: sharding is required; the client must not reconnect.</summary>
    ShardingRequired = 4011,

    /// <summary>4012: the API version is invalid; the client must not reconnect.</summary>
    InvalidApiVersion = 4012,

    /// <summary>4013: an intent is invalid; the client must not reconnect.</summary>
    InvalidIntents = 4013,

    /// <summary>4014: an intent is not enabled for the application; the client must not reconnect.</summary>
    DisallowedIntents = 4014,
}
