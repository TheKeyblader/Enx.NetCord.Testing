using Enx.NetCord.Testing.Rest.Routes.AuditLog;
using Enx.NetCord.Testing.Rest.Routes.AutoModeration;
using Enx.NetCord.Testing.Rest.Routes.Bans;
using Enx.NetCord.Testing.Rest.Routes.Channels;
using Enx.NetCord.Testing.Rest.Routes.Commands;
using Enx.NetCord.Testing.Rest.Routes.Emojis;
using Enx.NetCord.Testing.Rest.Routes.Gateway;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.Rest.Routes.Interactions;
using Enx.NetCord.Testing.Rest.Routes.Invites;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Rest.Routes.Pins;
using Enx.NetCord.Testing.Rest.Routes.Polls;
using Enx.NetCord.Testing.Rest.Routes.Reactions;
using Enx.NetCord.Testing.Rest.Routes.Recipients;
using Enx.NetCord.Testing.Rest.Routes.Roles;
using Enx.NetCord.Testing.Rest.Routes.ScheduledEvents;
using Enx.NetCord.Testing.Rest.Routes.StageInstances;
using Enx.NetCord.Testing.Rest.Routes.Stickers;
using Enx.NetCord.Testing.Rest.Routes.Threads;
using Enx.NetCord.Testing.Rest.Routes.Typing;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Rest.Routes.Webhooks;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// The handler bindings of the fake, registered explicitly by key (no discovery by reflection).
/// Each M1-REST family adds its bindings here.
/// </summary>
internal static class RestRoutes
{
    /// <summary>Gets the bindings used by <see cref="RouteTable.Default"/>.</summary>
    internal static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        .. UserRoutes.Bindings,
        .. ChannelRoutes.Bindings,
        .. GuildRoutes.Bindings,
        .. EmojiRoutes.Bindings,
        .. StickerRoutes.Bindings,
        .. MessageRoutes.Bindings,
        .. ThreadRoutes.Bindings,
        .. ReactionRoutes.Bindings,
        .. MemberRoutes.Bindings,
        .. RoleRoutes.Bindings,
        .. PinRoutes.Bindings,
        .. PollRoutes.Bindings,
        .. ScheduledEventRoutes.Bindings,
        .. StageInstanceRoutes.Bindings,
        .. AutoModerationRoutes.Bindings,
        .. TypingRoutes.Bindings,
        .. BanRoutes.Bindings,
        .. AuditLogRoutes.Bindings,
        .. RecipientRoutes.Bindings,
        .. InteractionRoutes.Bindings,
        .. CommandRoutes.Bindings,
        .. WebhookRoutes.Bindings,
        .. WebhookResourceRoutes.Bindings,
        .. InviteRoutes.Bindings,
        .. GatewayRoutes.Bindings,
    ];
}
