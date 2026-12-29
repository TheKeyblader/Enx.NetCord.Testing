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
/// When the pipeline reads the state to resolve a <see cref="RouteScope"/>, relative to the validation of the body (ADR 0005, amendment
/// 05I, § 2). The form of the path and of the query is judged before the scope in both orders.
/// </summary>
internal enum RouteScopeOrder
{
    /// <summary>The access is judged first: an unreachable guild or channel is answered before anything is said about the body.</summary>
    BeforeValidation,

    /// <summary>The body is judged first: an invalid body is answered even for a guild that is unknown or without the bot.</summary>
    AfterValidation,
}

/// <summary>
/// The guild or channel a route addresses by a path parameter and resolves, access included, before an interception rule is taken and the
/// handler runs (ADR 0005, amendments 05C and 05I). Declared by the <see cref="RouteBinding"/>; a route without one skips step 2 bis.
/// </summary>
internal sealed record RouteScope
{
    private RouteScope(
        RouteScopeKind kind,
        string parameter,
        GuildAccessProfile profile,
        RouteScopeOrder order,
        RequiredPermissions? permissions,
        RequiredPermissions? threadPermissions = null
    )
    {
        Kind = kind;
        Parameter = parameter;
        Profile = profile;
        Order = order;
        Permissions = permissions;
        ThreadPermissions = threadPermissions;
    }

    /// <summary>Gets what the scope addresses.</summary>
    public RouteScopeKind Kind { get; }

    /// <summary>Gets the name of the path parameter that holds the ID, as in the template.</summary>
    public string Parameter { get; }

    /// <summary>Gets the visibility profile of a guild scope (ADR 0004, amendment 04B, § 2); meaningless for a channel scope.</summary>
    public GuildAccessProfile Profile { get; }

    /// <summary>Gets whether the scope is resolved before or after the validation of the body.</summary>
    public RouteScopeOrder Order { get; }

    /// <summary>
    /// Gets what the route requires of the bot, judged with the scope, just after the access (ADR 0019, § 2): a constant of
    /// <see cref="RoutePermissions"/>. <see cref="RoutePermissions.None"/> says the route requires nothing there;
    /// <see langword="null"/> that its permissions are not delivered yet, which the architecture guard lists with the task expected.
    /// </summary>
    public RequiredPermissions? Permissions { get; }

    /// <summary>
    /// Gets what a channel scope requires instead of <see cref="Permissions"/> when the channel is a thread (ADR 0020, § 4);
    /// <see langword="null"/> when a thread takes the same.
    /// </summary>
    public RequiredPermissions? ThreadPermissions { get; }

    /// <summary>
    /// A channel scope: unknown is <c>10003</c>, a channel of a guild without the bot, or that the bot cannot access, is <c>50001</c>. It is
    /// always resolved before the validation, which needs the request schema of the channel (ADR 0005, amendment 05I, § 6).
    /// </summary>
    /// <param name="parameter">The name of the path parameter.</param>
    /// <param name="permissions">What the route requires in the channel (<see cref="Permissions"/>).</param>
    /// <param name="threadPermissions">What it requires instead in a thread (<see cref="ThreadPermissions"/>).</param>
    /// <returns>The scope.</returns>
    public static RouteScope Channel(
        string parameter = "channel_id",
        RequiredPermissions? permissions = null,
        RequiredPermissions? threadPermissions = null
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(parameter);
        return new(
            RouteScopeKind.Channel,
            parameter,
            GuildAccessProfile.Denied,
            RouteScopeOrder.BeforeValidation,
            permissions,
            threadPermissions
        );
    }

    /// <summary>A guild scope with the profile of the operation (ADR 0004, amendment 04B, § 2).</summary>
    /// <param name="profile">What to answer when the guild exists but the bot is not a member.</param>
    /// <param name="order">
    /// Whether the access or the body is judged first: the guild itself keeps the default, its sub-resources take
    /// <see cref="RouteScopeOrder.AfterValidation"/> (ADR 0005, amendment 05I, § 4).
    /// </param>
    /// <param name="parameter">The name of the path parameter.</param>
    /// <param name="permissions">What the route requires in the guild (<see cref="Permissions"/>).</param>
    /// <returns>The scope.</returns>
    public static RouteScope Guild(
        GuildAccessProfile profile,
        RouteScopeOrder order = RouteScopeOrder.BeforeValidation,
        string parameter = "guild_id",
        RequiredPermissions? permissions = null
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(parameter);
        return new(RouteScopeKind.Guild, parameter, profile, order, permissions);
    }
}

/// <summary>The scope the pipeline resolved (step 2 bis or 3 bis): the parsed ID and, for a channel, the request schema it takes.</summary>
/// <param name="Id">The ID of the guild or channel.</param>
/// <param name="ChannelSchema">The request schema of a channel scope; <see langword="null"/> for a guild scope.</param>
/// <param name="IsForumLike">Whether a channel scope is a forum or media channel; <see langword="false"/> for a guild scope.</param>
internal readonly record struct ResolvedRouteScope(ulong Id, ChannelSchema? ChannelSchema, bool IsForumLike = false);
