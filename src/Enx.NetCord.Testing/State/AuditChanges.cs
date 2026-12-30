using System.Collections.Immutable;
using System.Globalization;

namespace Enx.NetCord.Testing.State;

// The `changes` of the audit log entries that compare an object before and after (ADR 0023): one key for each stored field of the object,
// named as in its response. Left out: `id`, `guild_id`, `position` (the position actions count it), and what is derived or only read.
// "Any field on the changed object" (audit-log.mdx): none of these keys is guaranteed (hypothesis, UR-245).
//
// Pure functions of detached snapshots: they never throw, so they can run after the writes of an operation. A side is null for an object
// that does not exist on it, and a field without a value on a side has no value there.
internal static class AuditChanges
{
    private static readonly Field<GuildSnapshot>[] GuildFields =
    [
        new("name", guild => Text(guild.Name)),
        new("icon", guild => Text(guild.IconHash)),
        new("description", guild => Text(guild.Description)),
        new("home_header", guild => Text(guild.Settings.HomeHeaderHash)),
        new("splash", guild => Text(guild.Settings.SplashHash)),
        new("discovery_splash", guild => Text(guild.Settings.DiscoverySplashHash)),
        new("features", guild => new AuditTexts(guild.Features)),
        new("banner", guild => Text(guild.Settings.BannerHash)),
        new("owner_id", guild => Id(guild.OwnerId)),
        new("afk_channel_id", guild => Id(guild.Settings.AfkChannelId)),
        new("afk_timeout", guild => Integer(guild.Settings.AfkTimeout)),
        new("system_channel_id", guild => Id(guild.Settings.SystemChannelId)),
        new("system_channel_flags", guild => Integer(guild.Settings.SystemChannelFlags)),
        new("verification_level", guild => Integer(guild.Settings.VerificationLevel)),
        new("default_message_notifications", guild => Integer(guild.Settings.DefaultMessageNotifications)),
        new("explicit_content_filter", guild => Integer(guild.Settings.ExplicitContentFilter)),
        new("preferred_locale", guild => Text(guild.Settings.PreferredLocale)),
        new("rules_channel_id", guild => Id(guild.Settings.RulesChannelId)),
        new("safety_alerts_channel_id", guild => Id(guild.Settings.SafetyAlertsChannelId)),
        new("public_updates_channel_id", guild => Id(guild.Settings.PublicUpdatesChannelId)),
        new("premium_progress_bar_enabled", guild => Boolean(guild.Settings.PremiumProgressBarEnabled)),
    ];

    // A field a family of channels does not have has no value, as in the DTO of that family.
    private static readonly Field<ChannelSnapshot>[] ChannelFields =
    [
        new("type", channel => Integer((int)channel.Kind)),
        new("flags", channel => Integer(channel.Flags)),
        new("name", channel => Text(channel.Name ?? string.Empty)),
        new("parent_id", channel => Id(channel.ParentId)),
        new("rate_limit_per_user", channel => channel.Traits.Family == ChannelFamily.Category ? null : Integer(channel.RateLimitPerUser)),
        new("topic", channel => channel.Traits.Family is ChannelFamily.Text or ChannelFamily.Forum ? Text(channel.Topic) : null),
        new("bitrate", channel => Integer(channel.Voice?.Bitrate)),
        new("user_limit", channel => Integer(channel.Voice?.UserLimit)),
        new("rtc_region", channel => Text(channel.Voice?.RtcRegion)),
        new("nsfw", channel => channel.Traits.Family == ChannelFamily.Category ? null : Boolean(channel.Nsfw)),
        new("video_quality_mode", channel => Integer(channel.Voice?.VideoQualityMode)),
        new("default_auto_archive_duration", channel => Integer(channel.DefaultAutoArchiveDuration)),
        new("default_thread_rate_limit_per_user", channel =>
            Integer(
                channel.Traits.Family == ChannelFamily.Forum
                    ? channel.DefaultThreadRateLimitPerUser ?? 0
                    : channel.DefaultThreadRateLimitPerUser
            )
        ),
        new("available_tags", channel => channel.Forum is { } forum ? new AuditForumTags(forum.AvailableTags) : null),
        new("default_reaction_emoji", channel =>
            channel.Forum?.DefaultReactionEmoji is { } emoji ? new AuditForumReactionEmoji(emoji) : null
        ),
        new("default_sort_order", channel => Integer(channel.Forum?.DefaultSortOrder)),
        new("default_forum_layout", channel => channel.Kind == ChannelKind.GuildForum ? Integer(channel.Forum?.DefaultForumLayout) : null),
    ];

    // The overwrites are a field of a channel that is created or deleted only: a write of the list of a channel that exists has entries of
    // its own, one for each overwrite (actions 13 to 15).
    private static readonly Field<ChannelSnapshot>[] ChannelLifetimeFields =
    [
        .. ChannelFields,
        new("permission_overwrites", channel => new AuditOverwrites(channel.Overwrites)),
    ];

    private static readonly Field<PermissionOverwriteValue>[] OverwriteFields =
    [
        new("id", overwrite => Id(overwrite.TargetId)),
        new("type", overwrite => Integer((int)overwrite.Kind)),
        new("allow", overwrite => new AuditUInt64(overwrite.Allow)),
        new("deny", overwrite => new AuditUInt64(overwrite.Deny)),
    ];

    private static readonly Field<RoleSnapshot>[] RoleFields =
    [
        new("name", role => Text(role.Name)),
        new("permissions", role => new AuditUInt64(role.Permissions)),
        new("color", role => Integer(role.Color)),
        new("colors", role => new AuditRoleColors(role.Color, role.SecondaryColor, role.TertiaryColor)),
        new("hoist", role => Boolean(role.Hoist)),
        new("managed", role => Boolean(role.Managed)),
        new("mentionable", role => Boolean(role.Mentionable)),
        new("icon", role => Text(role.IconHash)),
        new("unicode_emoji", role => Text(role.UnicodeEmoji)),
    ];

    private static readonly Field<InviteSnapshot>[] InviteFields =
    [
        new("code", invite => Text(invite.Code)),
        new("channel_id", invite => Id(invite.ChannelId)),
        new("inviter_id", invite => Id(invite.InviterId)),
        new("max_uses", invite => Integer(invite.MaxUses)),
        new("uses", invite => Integer(invite.Uses)),
        new("max_age", invite => Integer(invite.MaxAge)),
        new("temporary", invite => Boolean(invite.Temporary)),
        // Named as in the invite object, with IDs for the objects (hypothesis, UR-245). An invite without roles has no `roles` there.
        new("target_type", invite => Integer(invite.TargetType)),
        new("target_user", invite => Id(invite.TargetUserId)),
        new("target_application", invite => Id(invite.TargetApplicationId)),
        new("roles", invite => invite.RoleIds.IsEmpty ? null : Ids(invite.RoleIds)),
    ];

    // The token is a secret: it is never a change.
    private static readonly Field<WebhookSnapshot>[] WebhookFields =
    [
        new("name", webhook => Text(webhook.Name)),
        new("channel_id", webhook => Id(webhook.ChannelId)),
        new("avatar_hash", webhook => Text(webhook.AvatarHash)),
        new("application_id", webhook => Id(webhook.ApplicationId)),
    ];

    private static readonly Field<EmojiSnapshot>[] EmojiFields =
    [
        new("name", emoji => Text(emoji.Name)),
        new("roles", emoji => Ids(emoji.RoleIds)),
        new("animated", emoji => Boolean(emoji.Animated)),
        new("available", emoji => Boolean(emoji.Available)),
    ];

    private static readonly Field<StickerSnapshot>[] StickerFields =
    [
        new("name", sticker => Text(sticker.Name)),
        new("tags", sticker => Text(sticker.Tags)),
        new("format_type", sticker => Integer(sticker.Format)),
        new("description", sticker => Text(sticker.Description)),
        new("available", sticker => Boolean(sticker.Available)),
    ];

    // The fields of `thread_metadata` are keys of their own. The timestamps and the counters are written by the server, not by who acts.
    private static readonly Field<ChannelSnapshot>[] ThreadFields =
    [
        new("type", thread => Integer((int)thread.Kind)),
        new("flags", thread => Integer(thread.Flags)),
        new("name", thread => Text(thread.Name ?? string.Empty)),
        new("parent_id", thread => Id(thread.ParentId)),
        new("rate_limit_per_user", thread => Integer(thread.RateLimitPerUser)),
        new("owner_id", thread => Id(thread.Thread!.OwnerId)),
        new("archived", thread => Boolean(thread.Thread!.Archived)),
        new("auto_archive_duration", thread => Integer(thread.Thread!.AutoArchiveDuration)),
        new("locked", thread => Boolean(thread.Thread!.Locked)),
        new("invitable", thread => thread.Kind == ChannelKind.PrivateThread ? Boolean(thread.Thread!.Invitable) : null),
        new("applied_tags", thread => thread.Thread!.AppliedTagIds is { } tags ? Ids(tags) : null),
    ];

    /// <summary>The changes of the creation or the deletion of an invite (actions 40 and 42).</summary>
    public static ImmutableArray<AuditChange> Invite(InviteSnapshot? before, InviteSnapshot? after) => Compare(InviteFields, before, after);

    /// <summary>The changes of the creation, the update or the deletion of a webhook (actions 50 to 52).</summary>
    public static ImmutableArray<AuditChange> Webhook(WebhookSnapshot? before, WebhookSnapshot? after) =>
        Compare(WebhookFields, before, after);

    /// <summary>The changes of the creation, the update or the deletion of a guild emoji (actions 60 to 62).</summary>
    public static ImmutableArray<AuditChange> Emoji(EmojiSnapshot? before, EmojiSnapshot? after) => Compare(EmojiFields, before, after);

    /// <summary>The changes of the creation, the update or the deletion of a guild sticker (actions 90 to 92).</summary>
    public static ImmutableArray<AuditChange> Sticker(StickerSnapshot? before, StickerSnapshot? after) =>
        Compare(StickerFields, before, after);

    /// <summary>The changes of the creation, the update or the deletion of a thread (actions 110 to 112).</summary>
    public static ImmutableArray<AuditChange> Thread(ChannelSnapshot? before, ChannelSnapshot? after) =>
        Compare(ThreadFields, before, after);

    /// <summary>The changes of a guild update (action 1).</summary>
    public static ImmutableArray<AuditChange> Guild(GuildSnapshot before, GuildSnapshot after) => Compare(GuildFields, before, after);

    /// <summary>The changes of the creation, the update or the deletion of a guild channel (actions 10 to 12).</summary>
    public static ImmutableArray<AuditChange> Channel(ChannelSnapshot? before, ChannelSnapshot? after) =>
        Compare(before is null || after is null ? ChannelLifetimeFields : ChannelFields, before, after);

    /// <summary>The changes of one permission overwrite that is added, modified or removed (actions 13 to 15).</summary>
    public static ImmutableArray<AuditChange> Overwrite(PermissionOverwriteValue? before, PermissionOverwriteValue? after) =>
        Compare(OverwriteFields, before, after);

    /// <summary>The changes of the creation, the update or the deletion of a role (actions 30 to 32).</summary>
    public static ImmutableArray<AuditChange> Role(RoleSnapshot? before, RoleSnapshot? after) => Compare(RoleFields, before, after);

    private static ImmutableArray<AuditChange> Compare<T>(Field<T>[] fields, T? before, T? after)
        where T : class
    {
        var changes = ImmutableArray.CreateBuilder<AuditChange>();
        foreach (var (key, read) in fields)
        {
            var old = before is null ? null : read(before);
            var value = after is null ? null : read(after);
            if (!Equals(old, value))
            {
                changes.Add(new(key, old, value));
            }
        }

        return changes.ToImmutable();
    }

    private static AuditText? Text(string? value) => value is null ? null : new(value);

    private static AuditInteger? Integer(int? value) => value is { } number ? new(number) : null;

    private static AuditUInt64? Id(ulong? value) => value is { } id ? new(id) : null;

    private static AuditBoolean Boolean(bool value) => new(value);

    // A list of snowflakes, which the wire writes as strings, in the stored order.
    private static AuditTexts Ids(IEnumerable<ulong> ids) =>
        new(EquatableArray<string>.From(ids.Select(id => id.ToString(CultureInfo.InvariantCulture))));

    private readonly record struct Field<T>(string Key, Func<T, AuditValue?> Read);
}
