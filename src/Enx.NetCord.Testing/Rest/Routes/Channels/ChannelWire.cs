using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Threads;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Channels;

/// <summary>
/// Projects detached channel snapshots into the wire DTOs of the channel routes: one DTO per channel family, chosen by the kind
/// (ADR 0013, § 1).
/// </summary>
internal static class ChannelWire
{
    /// <summary>Renders a guild channel, or a thread, as a 200 response with the DTO of its family.</summary>
    /// <param name="channel">A guild channel or thread (not a DM).</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The channel is not a guild channel.</exception>
    public static RestResult RenderGuildChannel(ChannelSnapshot channel) =>
        channel.Traits.Family switch
        {
            ChannelFamily.Text => RestResult.Ok(ToText(channel), FakeDiscordJsonContext.Default.TextChannelResponse),
            ChannelFamily.Voice => RestResult.Ok(ToVoice(channel), FakeDiscordJsonContext.Default.VoiceChannelResponse),
            ChannelFamily.Category => RestResult.Ok(ToCategory(channel), FakeDiscordJsonContext.Default.CategoryChannelResponse),
            ChannelFamily.Forum => RestResult.Ok(ToForum(channel), FakeDiscordJsonContext.Default.ForumChannelResponse),
            ChannelFamily.Thread => RestResult.Ok(ThreadWire.ToThread(channel), FakeDiscordJsonContext.Default.ThreadResponse),
            _ => throw new ArgumentOutOfRangeException(nameof(channel), channel.Kind, "Not a guild channel."),
        };

    public static TextChannelResponse ToText(ChannelSnapshot channel) =>
        new()
        {
            Id = Id(channel.Id),
            Type = (int)channel.Kind,
            LastMessageId = OptionalId(channel.LastMessageId),
            LastPinTimestamp = channel.LastPinTimestamp?.ToString("O", CultureInfo.InvariantCulture),
            Flags = channel.Flags,
            GuildId = Id(channel.GuildId!.Value),
            Name = channel.Name ?? string.Empty,
            ParentId = OptionalId(channel.ParentId),
            RateLimitPerUser = channel.RateLimitPerUser,
            Topic = channel.Topic,
            Position = channel.Position,
            PermissionOverwrites = ToOverwrites(channel.Overwrites),
            Nsfw = channel.Nsfw,
            DefaultAutoArchiveDuration = channel.DefaultAutoArchiveDuration,
            DefaultThreadRateLimitPerUser = channel.DefaultThreadRateLimitPerUser,
        };

    public static VoiceChannelResponse ToVoice(ChannelSnapshot channel)
    {
        var voice = channel.Voice ?? VoiceSettings.Default;
        return new()
        {
            Id = Id(channel.Id),
            Type = (int)channel.Kind,
            LastMessageId = OptionalId(channel.LastMessageId),
            LastPinTimestamp = channel.LastPinTimestamp?.ToString("O", CultureInfo.InvariantCulture),
            Flags = channel.Flags,
            GuildId = Id(channel.GuildId!.Value),
            Name = channel.Name ?? string.Empty,
            ParentId = OptionalId(channel.ParentId),
            RateLimitPerUser = channel.RateLimitPerUser,
            Bitrate = voice.Bitrate,
            UserLimit = voice.UserLimit,
            RtcRegion = voice.RtcRegion,
            Position = channel.Position,
            PermissionOverwrites = ToOverwrites(channel.Overwrites),
            Nsfw = channel.Nsfw,
            VideoQualityMode = voice.VideoQualityMode,
        };
    }

    public static CategoryChannelResponse ToCategory(ChannelSnapshot channel) =>
        new()
        {
            Id = Id(channel.Id),
            Type = (int)channel.Kind,
            Flags = channel.Flags,
            GuildId = Id(channel.GuildId!.Value),
            Name = channel.Name ?? string.Empty,
            ParentId = null,
            Position = channel.Position,
            PermissionOverwrites = ToOverwrites(channel.Overwrites),
        };

    public static ForumChannelResponse ToForum(ChannelSnapshot channel)
    {
        var forum = channel.Forum ?? ForumSettings.Default;
        return new()
        {
            Id = Id(channel.Id),
            Type = (int)channel.Kind,
            LastMessageId = OptionalId(channel.LastMessageId),
            Flags = channel.Flags,
            GuildId = Id(channel.GuildId!.Value),
            Name = channel.Name ?? string.Empty,
            ParentId = OptionalId(channel.ParentId),
            RateLimitPerUser = channel.RateLimitPerUser,
            Topic = channel.Topic,
            Position = channel.Position,
            PermissionOverwrites = ToOverwrites(channel.Overwrites),
            Nsfw = channel.Nsfw,
            DefaultAutoArchiveDuration = channel.DefaultAutoArchiveDuration,
            DefaultThreadRateLimitPerUser = channel.DefaultThreadRateLimitPerUser ?? 0,
            AvailableTags = ToTags(forum.AvailableTags),
            DefaultReactionEmoji = forum.DefaultReactionEmoji is { } emoji ? ToReactionEmoji(emoji) : null,
            DefaultSortOrder = forum.DefaultSortOrder,
            DefaultForumLayout = channel.Kind == ChannelKind.GuildForum ? forum.DefaultForumLayout : null,
        };
    }

    /// <summary>Projects the <c>available_tags</c> of a forum or media channel.</summary>
    public static List<ForumTagResponse> ToTags(EquatableArray<ForumTag> tags) =>
        [
            .. tags.Select(tag => new ForumTagResponse
            {
                Id = Id(tag.Id),
                Name = tag.Name,
                Moderated = tag.Moderated,
                EmojiId = OptionalId(tag.EmojiId),
                EmojiName = tag.EmojiName,
            }),
        ];

    /// <summary>Projects the <c>default_reaction_emoji</c> of a forum or media channel.</summary>
    public static ForumReactionEmojiResponse ToReactionEmoji(ForumEmoji emoji) =>
        new() { EmojiId = OptionalId(emoji.EmojiId), EmojiName = emoji.EmojiName };

    /// <summary>Projects the <c>permission_overwrites</c> of a guild channel.</summary>
    public static List<PermissionOverwriteResponse> ToOverwrites(EquatableArray<PermissionOverwriteValue> overwrites) =>
        [
            .. overwrites.Select(overwrite => new PermissionOverwriteResponse
            {
                Id = Id(overwrite.TargetId),
                Type = (int)overwrite.Kind,
                Allow = Id(overwrite.Allow),
                Deny = Id(overwrite.Deny),
            }),
        ];

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static string? OptionalId(ulong? id) => id is { } value ? Id(value) : null;
}
