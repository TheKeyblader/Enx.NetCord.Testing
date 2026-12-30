using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The invite dispatches (<c>gateway-events.mdx</c>, « Invites »), under <c>GUILD_INVITES</c>. The docs send them only to a bot with
/// <c>MANAGE_CHANNELS</c> on the channel: without it the state does not queue the fact (ADR 0019, § 7), so nothing is judged here. A reused
/// invite is not a fact, and neither is an expiry (hypothesis, UR-088): they send nothing. A deleted channel sends one <c>INVITE_DELETE</c> per
/// live invite before its <c>CHANNEL_DELETE</c>, in the order of the facts (hypothesis, UR-088); a member who takes the last use of an invite,
/// one <c>INVITE_DELETE</c> before their <c>GUILD_MEMBER_ADD</c> (hypothesis, UR-230).
/// </summary>
internal static class InviteDispatches
{
    /// <summary>The event of a created invite.</summary>
    public const string InviteCreate = "INVITE_CREATE";

    /// <summary>The event of a deleted invite.</summary>
    public const string InviteDelete = "INVITE_DELETE";

    /// <summary>
    /// Translates a new invite. <c>target_application</c> is not written: the state knows no more than the ID of the application, which the
    /// REST invite object does not give either (M4-REST-03B). <c>role_ids</c> is optional: omitted for an invite that gives no role, like
    /// <c>target_user</c> without a target (hypothesis, UR-230). <c>uses</c> « always will be 0 » (docs), even for a
    /// seeded invite that was already used: only the REST lists give its real count.
    /// </summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch CreateOf(InviteCreated created)
    {
        var invite = created.Invite;
        var payload = new InviteCreatePayload
        {
            ChannelId = DispatchJson.Id(invite.ChannelId),
            Code = invite.Code,
            CreatedAt = invite.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
            GuildId = DispatchJson.Id(invite.GuildId),
            Inviter = created.Inviter is { } inviter ? UserWire.ToUser(inviter) : null,
            MaxAge = invite.MaxAge,
            MaxUses = invite.MaxUses,
            TargetType = invite.TargetType,
            TargetUser = created.TargetUser is { } target ? UserWire.ToUser(target) : null,
            Temporary = invite.Temporary,
            Uses = 0,
            ExpiresAt = invite.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture),
            RoleIds = invite.RoleIds.IsEmpty ? null : [.. invite.RoleIds.Select(DispatchJson.Id)],
        };
        return new(InviteCreate, invite.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.InviteCreatePayload));
    }

    /// <summary>Translates a deleted invite: its channel, its guild and its code.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch DeleteOf(InviteDeleted deleted)
    {
        var invite = deleted.Invite;
        var payload = new InviteDeletePayload
        {
            ChannelId = DispatchJson.Id(invite.ChannelId),
            GuildId = DispatchJson.Id(invite.GuildId),
            Code = invite.Code,
        };
        return new(InviteDelete, invite.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.InviteDeletePayload));
    }
}
