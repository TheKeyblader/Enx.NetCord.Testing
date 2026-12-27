using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Members;

/// <summary>Projects detached members into the Discord <c>GuildMemberResponse</c>.</summary>
internal static class MemberWire
{
    public static GuildMemberResponse ToMember(MemberDetails details)
    {
        // The values of a member are computed once, by ToPartialMember: the full member is the partial one plus its user.
        var partial = ToPartialMember(details.Member);
        return new GuildMemberResponse
        {
            User = UserWire.ToUser(details.User),
            Nick = partial.Nick,
            Avatar = partial.Avatar,
            Banner = partial.Banner,
            Roles = partial.Roles,
            JoinedAt = partial.JoinedAt,
            PremiumSince = partial.PremiumSince,
            Deaf = partial.Deaf,
            Mute = partial.Mute,
            Flags = partial.Flags,
            Pending = partial.Pending,
            CommunicationDisabledUntil = partial.CommunicationDisabledUntil,
        };
    }

    /// <summary>Projects a membership as a partial member: the member object without its <c>user</c>.</summary>
    /// <param name="member">The detached membership.</param>
    /// <returns>The DTO.</returns>
    public static PartialMemberResponse ToPartialMember(MemberSnapshot member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return new PartialMemberResponse
        {
            Nick = member.Nick,
            Avatar = member.AvatarHash,
            Banner = member.BannerHash,
            Roles = [.. member.RoleIds.Select(UserWire.Id)],
            JoinedAt = member.JoinedAt.ToString("O", CultureInfo.InvariantCulture),
            PremiumSince = null,
            Deaf = member.Deaf,
            Mute = member.Mute,
            Flags = member.Flags,
            Pending = false,
            CommunicationDisabledUntil = member.CommunicationDisabledUntil?.ToString("O", CultureInfo.InvariantCulture),
        };
    }

    public static GuildMembersSearchResponse ToSearchResponse(ulong guildId, MemberSearchPage page) =>
        new()
        {
            GuildId = UserWire.Id(guildId),
            Members =
            [
                .. page.Members.Select(details => new GuildMemberSearchEntryResponse { Member = ToMember(details), JoinSourceType = 0 }),
            ],
            PageResultCount = page.Members.Length,
            TotalResultCount = page.TotalCount,
        };
}
