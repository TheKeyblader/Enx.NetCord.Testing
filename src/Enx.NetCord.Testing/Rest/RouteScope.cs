using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <summary>What a <see cref="RouteScope"/> addresses.</summary>
internal enum RouteScopeKind
{
    /// <summary>A channel: unknown is <c>10003</c>, a channel of a guild without the bot is <c>50001</c>.</summary>
    Channel,

    /// <summary>A guild, with the visibility profile of the route family.</summary>
    Guild,
}

/// <summary>
/// The guild or channel a route addresses by a path parameter and resolves, access included, before it validates the request
/// (ADR 0005, amendment 05C, § 1 and § 2). Declared by the <see cref="RouteBinding"/>; a route without one skips step 2 bis.
/// </summary>
internal sealed record RouteScope
{
    private RouteScope(RouteScopeKind kind, string parameter, GuildAccessProfile profile)
    {
        Kind = kind;
        Parameter = parameter;
        Profile = profile;
    }

    /// <summary>Gets what the scope addresses.</summary>
    public RouteScopeKind Kind { get; }

    /// <summary>Gets the name of the path parameter that holds the ID, as in the template.</summary>
    public string Parameter { get; }

    /// <summary>Gets the visibility profile of a guild scope (ADR 0004, amendment 04B, § 2); meaningless for a channel scope.</summary>
    public GuildAccessProfile Profile { get; }

    /// <summary>A channel scope: unknown is <c>10003</c>, a channel of a guild without the bot is <c>50001</c>.</summary>
    /// <param name="parameter">The name of the path parameter.</param>
    /// <returns>The scope.</returns>
    public static RouteScope Channel(string parameter = "channel_id")
    {
        ArgumentException.ThrowIfNullOrEmpty(parameter);
        return new(RouteScopeKind.Channel, parameter, GuildAccessProfile.Denied);
    }

    /// <summary>A guild scope with the profile of the route family (ADR 0004, amendment 04B, § 2).</summary>
    /// <param name="profile">What to answer when the guild exists but the bot is not a member.</param>
    /// <param name="parameter">The name of the path parameter.</param>
    /// <returns>The scope.</returns>
    public static RouteScope Guild(GuildAccessProfile profile, string parameter = "guild_id")
    {
        ArgumentException.ThrowIfNullOrEmpty(parameter);
        return new(RouteScopeKind.Guild, parameter, profile);
    }
}

/// <summary>What step 2 bis resolved: the parsed ID and, for a channel, the request schema it takes.</summary>
/// <param name="Id">The ID of the guild or channel.</param>
/// <param name="ChannelSchema">The request schema of a channel scope; <see langword="null"/> for a guild scope.</param>
/// <param name="IsForumLike">Whether a channel scope is a forum or media channel; <see langword="false"/> for a guild scope.</param>
internal readonly record struct ResolvedRouteScope(ulong Id, ChannelSchema? ChannelSchema, bool IsForumLike = false);
