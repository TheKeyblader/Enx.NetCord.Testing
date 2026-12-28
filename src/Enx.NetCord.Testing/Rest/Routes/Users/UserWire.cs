using System.Globalization;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Users;

/// <summary>Projects detached state values into the wire DTOs of the users routes.</summary>
internal static class UserWire
{
    /// <summary>The locale of every fake account (Discord's default).</summary>
    private const string DefaultLocale = "en-US";

    public static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Projects a guild of the bot to a <c>MyGuildResponse</c>; the approximate counts are present only with <paramref name="withCounts"/>.</summary>
    /// <param name="entry">The guild, with what the bot is in it.</param>
    /// <param name="withCounts">Whether the approximate member and presence counts are requested.</param>
    /// <returns>The DTO.</returns>
    public static MyGuildResponse ToMyGuild(CurrentUserGuild entry, bool withCounts) =>
        new()
        {
            Id = Id(entry.Guild.Id),
            Name = entry.Guild.Name,
            Icon = entry.Guild.IconHash,
            Banner = entry.Guild.Settings.BannerHash,
            Owner = entry.Owner,
            Permissions = Id(entry.Permissions),
            Features = [.. entry.Guild.Features],
            ApproximateMemberCount = withCounts ? entry.MemberCount : null,

            ApproximatePresenceCount = withCounts ? entry.PresenceCount : null,
        };

    public static UserResponse ToUser(UserSnapshot user) =>
        new()
        {
            Id = Id(user.Id),
            Username = user.Username,
            Avatar = user.AvatarHash,
            Discriminator = "0",
            PublicFlags = 0,
            Flags = 0,
            Bot = user.IsBot,
            Banner = user.BannerHash,
            GlobalName = user.GlobalName,
        };

    /// <summary>Projects the synthetic author of a webhook message, whose discriminator is <c>0000</c> (hypothesis).</summary>
    /// <param name="author">The author the message keeps.</param>
    /// <returns>The DTO.</returns>
    public static UserResponse ToWebhookAuthor(UserSnapshot author) =>
        new()
        {
            Id = Id(author.Id),
            Username = author.Username,
            Avatar = author.AvatarHash,
            Discriminator = "0000",
            PublicFlags = 0,
            Flags = 0,
            Bot = true,
            GlobalName = null,
        };

    public static CurrentUserResponse ToCurrentUser(UserSnapshot user) =>
        new()
        {
            Id = Id(user.Id),
            Username = user.Username,
            Avatar = user.AvatarHash,
            Discriminator = "0",
            PublicFlags = 0,
            Flags = 0,
            Bot = user.IsBot,
            Banner = user.BannerHash,
            GlobalName = user.GlobalName,
            MfaEnabled = false,
            Locale = DefaultLocale,
            Verified = true,
        };

    public static PrivateChannelResponse ToDmChannel(ChannelSnapshot channel, IEnumerable<UserSnapshot> recipients) =>
        new()
        {
            Id = Id(channel.Id),
            Type = (int)channel.Kind,
            LastMessageId = channel.LastMessageId is { } last ? Id(last) : null,
            LastPinTimestamp = channel.LastPinTimestamp?.ToString("O", CultureInfo.InvariantCulture),
            Flags = 0,
            Recipients = [.. recipients.Select(ToUser)],
        };

    public static PrivateGroupChannelResponse ToGroupDmChannel(ChannelSnapshot channel, IEnumerable<UserSnapshot> recipients)
    {
        var group = channel.Group ?? throw new ArgumentException("The channel is not a group DM.", nameof(channel));
        return new PrivateGroupChannelResponse
        {
            Id = Id(channel.Id),
            Type = (int)channel.Kind,
            LastMessageId = channel.LastMessageId is { } last ? Id(last) : null,
            LastPinTimestamp = channel.LastPinTimestamp?.ToString("O", CultureInfo.InvariantCulture),
            Flags = 0,
            Recipients = [.. recipients.Select(ToUser)],
            Name = channel.Name,
            Icon = group.IconHash,
            OwnerId = Id(group.OwnerId),
            Managed = group.Managed,
            ApplicationId = group.ApplicationId is { } application ? Id(application) : null,
        };
    }
}
