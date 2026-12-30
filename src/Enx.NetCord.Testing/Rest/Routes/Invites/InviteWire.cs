using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Roles;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Invites;

/// <summary>Projects detached invites into the Discord <c>GuildInviteResponse</c>.</summary>
internal static class InviteWire
{
    /// <summary>The invite type of an invite to a guild (<c>InviteTypes</c>).</summary>
    private const int GuildInviteType = 0;

    /// <summary>Projects an invite.</summary>
    /// <param name="details">The invite with its guild, channel and users.</param>
    /// <param name="withMetadata">Whether to write the invite metadata (<c>uses</c>, <c>max_uses</c>, <c>max_age</c>, <c>temporary</c>, <c>created_at</c>).</param>
    /// <param name="withCounts">Whether to write the approximate member and presence counts.</param>
    /// <returns>The DTO.</returns>
    public static GuildInviteResponse ToInvite(InviteDetails details, bool withMetadata, bool withCounts)
    {
        var invite = details.Invite;
        var guild = details.Guild;
        var channel = details.Channel;
        return new GuildInviteResponse
        {
            Type = GuildInviteType,
            Code = invite.Code,
            Inviter = details.Inviter is { } inviter ? UserWire.ToUser(inviter) : null,
            MaxAge = withMetadata ? invite.MaxAge : null,
            CreatedAt = withMetadata ? invite.CreatedAt.ToString("O", CultureInfo.InvariantCulture) : null,
            ExpiresAt = invite.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture),
            Flags = 0,
            Guild = new InviteGuildResponse
            {
                Id = UserWire.Id(guild.Id),
                Name = guild.Name,
                Splash = guild.Settings.SplashHash,
                Banner = guild.Settings.BannerHash,
                Description = guild.Description,
                Icon = guild.IconHash,
                Features = [.. guild.Features],
                VerificationLevel = guild.Settings.VerificationLevel,
                VanityUrlCode = null,
                NsfwLevel = 0,
                Nsfw = false,
                PremiumSubscriptionCount = 0,
            },
            GuildId = UserWire.Id(guild.Id),
            Channel = new InviteChannelResponse
            {
                Id = UserWire.Id(channel.Id),
                Type = (int)channel.Kind,
                Name = channel.Name,
                Nsfw = channel.Nsfw,
            },
            TargetType = invite.TargetType,
            TargetUser = details.TargetUser is { } target ? UserWire.ToUser(target) : null,
            Uses = withMetadata ? invite.Uses : null,
            MaxUses = withMetadata ? invite.MaxUses : null,
            Temporary = withMetadata ? invite.Temporary : null,
            ApproximateMemberCount = withCounts ? details.MemberCount : null,

            ApproximatePresenceCount = withCounts ? details.PresenceCount : null,

            // Not metadata: who reads the invite without MANAGE_GUILD sees them too (hypothesis, UR-230).
            Roles = details.Roles.IsEmpty ? null : [.. details.Roles.Select(ToRole)],
        };
    }

    private static InviteGuildRoleResponse ToRole(RoleSnapshot role)
    {
        var full = RoleWire.ToRole(role);
        return new InviteGuildRoleResponse
        {
            Id = full.Id,
            Name = full.Name,
            Position = full.Position,
            Color = full.Color,
            Colors = full.Colors,
            Icon = full.Icon,
            UnicodeEmoji = full.UnicodeEmoji,
        };
    }
}
