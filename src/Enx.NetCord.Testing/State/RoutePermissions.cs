using NetCord;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// The permissions an operation requires of the bot (ADR 0019, § 2): all the bits of <see cref="Bits"/>, or any one of them. The default
/// value requires nothing.
/// </summary>
/// <param name="Bits">The permission bits.</param>
/// <param name="AnyOf">Whether holding one of the bits is enough.</param>
internal readonly record struct RequiredPermissions(ulong Bits, bool AnyOf = false)
{
    /// <summary>Requires every one of the permissions.</summary>
    public static RequiredPermissions All(Permissions permissions) => new((ulong)permissions);

    /// <summary>Requires at least one of the permissions.</summary>
    public static RequiredPermissions Any(Permissions permissions) => new((ulong)permissions, AnyOf: true);

    /// <summary>Whether a member holding <paramref name="held"/> meets the requirement.</summary>
    public bool IsMetBy(ulong held) => Bits == 0 || (AnyOf ? (held & Bits) != 0 : (held & Bits) == Bits);
}

/// <summary>
/// The permissions of the routes, one definition for the binding that declares them and for the state operation that judges them again
/// under its lock (ADR 0019, § 2). A permission that depends on the body or on the target is not here: the operation judges it.
/// </summary>
internal static class RoutePermissions
{
    /// <summary>The route requires nothing when its scope is resolved.</summary>
    public static readonly RequiredPermissions None;

    /// <summary>
    /// What reading the messages of a channel takes. <c>GET /channels/{channel_id}/messages/{message_id}</c> declares it; the lists (messages,
    /// pins) do not, since without it they are empty rather than refused (<c>message.mdx</c>).
    /// </summary>
    public static readonly RequiredPermissions ReadHistory = RequiredPermissions.All(Permissions.ReadMessageHistory);

    /// <summary><c>POST /channels/{channel_id}/messages</c> and <c>…/messages/{message_id}/crosspost</c>.</summary>
    public static readonly RequiredPermissions SendMessage = RequiredPermissions.All(Permissions.SendMessages);

    /// <summary>
    /// <c>POST /channels/{channel_id}/messages/bulk-delete</c>; also judged by the operation for the message of another author (delete, edit of
    /// the flags, crosspost).
    /// </summary>
    public static readonly RequiredPermissions ManageMessages = RequiredPermissions.All(Permissions.ManageMessages);

    /// <summary><c>PUT</c> and <c>DELETE /channels/{channel_id}/messages/pins/{message_id}</c>.</summary>
    public static readonly RequiredPermissions PinMessage = RequiredPermissions.All(Permissions.PinMessages);

    /// <summary><c>POST /channels/{channel_id}/typing</c> (the docs cite none: a hypothesis, ADR 0019).</summary>
    public static readonly RequiredPermissions TriggerTyping = RequiredPermissions.All(Permissions.SendMessages);

    /// <summary>Creating, editing, moving and deleting a role, giving a member a role or taking it away, and writing a channel overwrite.</summary>
    public static readonly RequiredPermissions ManageRoles = RequiredPermissions.All(Permissions.ManageRoles);

    /// <summary><c>PUT /guilds/{guild_id}/members/{user_id}</c> (the place of the refusal is a hypothesis, ADR 0019).</summary>
    public static readonly RequiredPermissions AddMember = RequiredPermissions.All(Permissions.CreateInstantInvite);

    /// <summary><c>DELETE /guilds/{guild_id}/members/{user_id}</c>.</summary>
    public static readonly RequiredPermissions KickMember = RequiredPermissions.All(Permissions.KickUsers);

    /// <summary>Listing the bans and reading one: either permission is enough.</summary>
    public static readonly RequiredPermissions ReadBans = RequiredPermissions.Any(Permissions.BanUsers | Permissions.ViewAuditLog);

    /// <summary>Banning and unbanning one user.</summary>
    public static readonly RequiredPermissions BanMember = RequiredPermissions.All(Permissions.BanUsers);

    /// <summary><c>POST /guilds/{guild_id}/bulk-ban</c>.</summary>
    public static readonly RequiredPermissions BulkBan = RequiredPermissions.All(Permissions.BanUsers | Permissions.ManageGuild);

    /// <summary><c>GET /guilds/{guild_id}/audit-logs</c>; its Gateway event takes the same permission.</summary>
    public static readonly RequiredPermissions ViewAuditLog = RequiredPermissions.All(Permissions.ViewAuditLog);

    /// <summary><c>PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me</c>.</summary>
    public static readonly RequiredPermissions AddReaction = RequiredPermissions.All(Permissions.ReadMessageHistory);

    /// <summary>Removing the reaction of another user, every reaction of a message or every reaction of one emoji.</summary>
    public static readonly RequiredPermissions ModerateReactions = RequiredPermissions.All(Permissions.ManageMessages);

    /// <summary><c>PATCH /guilds/{guild_id}</c>.</summary>
    public static readonly RequiredPermissions ModifyGuild = RequiredPermissions.All(Permissions.ManageGuild);

    /// <summary>The auto moderation rule routes; an action that times members out also takes <c>MODERATE_MEMBERS</c>, judged by the operation.</summary>
    public static readonly RequiredPermissions ManageAutoModeration = RequiredPermissions.All(Permissions.ManageGuild);

    /// <summary><c>POST /guilds/{guild_id}/emojis</c> and <c>/stickers</c>.</summary>
    public static readonly RequiredPermissions CreateExpression = RequiredPermissions.All(Permissions.CreateGuildExpressions);

    /// <summary><c>POST /channels/{channel_id}/invites</c>.</summary>
    public static readonly RequiredPermissions CreateInvite = RequiredPermissions.All(Permissions.CreateInstantInvite);

    /// <summary><c>GET /guilds/{guild_id}/invites</c>: either permission is enough.</summary>
    public static readonly RequiredPermissions ListGuildInvites = RequiredPermissions.Any(
        Permissions.ManageGuild | Permissions.ViewAuditLog
    );

    /// <summary>
    /// Creating, editing and deleting a channel: in the guild for a creation, in the channel otherwise. Also
    /// <c>GET /channels/{channel_id}/invites</c>.
    /// </summary>
    public static readonly RequiredPermissions ManageChannels = RequiredPermissions.All(Permissions.ManageChannels);

    /// <summary>The webhook routes of the bot: in the channel, or in the guild for the list of a guild.</summary>
    public static readonly RequiredPermissions ManageWebhooks = RequiredPermissions.All(Permissions.ManageWebhooks);

    /// <summary>Creating a public thread, started from a message or not.</summary>
    public static readonly RequiredPermissions CreatePublicThreads = RequiredPermissions.All(Permissions.CreatePublicThreads);

    /// <summary>Creating a private thread: judged by the operation, since it depends on the body.</summary>
    public static readonly RequiredPermissions CreatePrivateThreads = RequiredPermissions.All(Permissions.CreatePrivateThreads);

    /// <summary>Deleting a thread.</summary>
    public static readonly RequiredPermissions ManageThreads = RequiredPermissions.All(Permissions.ManageThreads);

    /// <summary>The list of the private archived threads of a channel.</summary>
    public static readonly RequiredPermissions ListPrivateArchivedThreads = RequiredPermissions.All(
        Permissions.ReadMessageHistory | Permissions.ManageThreads
    );
}
