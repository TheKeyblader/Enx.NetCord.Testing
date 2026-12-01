using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Bans;

/// <summary>Projects detached bans into the Discord <c>GuildBanResponse</c> and <c>BulkBanUsersResponse</c>.</summary>
internal static class BanWire
{
    public static GuildBanResponse ToBan(BanDetails details) => new()
    {
        User = UserWire.ToUser(details.User),
        Reason = details.Ban.Reason,
    };

    public static BulkBanUsersResponse ToBulkBan(BulkBanResult result) => new()
    {
        BannedUsers = [.. result.BannedUserIds.Select(UserWire.Id)],
        FailedUsers = [.. result.FailedUserIds.Select(UserWire.Id)],
    };
}
