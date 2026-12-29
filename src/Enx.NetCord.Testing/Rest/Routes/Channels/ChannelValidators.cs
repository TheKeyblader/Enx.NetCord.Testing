using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.Rest.Routes.Threads;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Channels;

/// <summary>The validated body of <c>PATCH /channels/{channel_id}</c>: which fields were sent, and their new values.</summary>
/// <param name="ChannelId">The channel ID of the route.</param>
/// <param name="Name">The new name, or <see langword="null"/> when not sent.</param>
/// <param name="ChangeTopic">Whether <c>topic</c> was sent (<see langword="null"/> clears it).</param>
/// <param name="Topic">The new topic.</param>
/// <param name="Nsfw">The new age restriction, or <see langword="null"/> when not sent.</param>
/// <param name="RateLimitPerUser">The new slowmode, or <see langword="null"/> when not sent.</param>
/// <param name="Position">The new position, or <see langword="null"/> when not sent.</param>
/// <param name="Type">The requested channel type, or <see langword="null"/> when not sent.</param>
/// <param name="ChangeParent">Whether <c>parent_id</c> was sent (<see langword="null"/> leaves the category).</param>
/// <param name="ParentId">The requested parent category when <paramref name="ChangeParent"/> is set; <see langword="null"/> leaves the category.</param>
/// <param name="Bitrate">The new bitrate (at least 8000), or <see langword="null"/> when not sent.</param>
/// <param name="UserLimit">The new user limit, or <see langword="null"/> when not sent.</param>
/// <param name="ChangeRtcRegion">Whether <c>rtc_region</c> was sent (<see langword="null"/> is automatic).</param>
/// <param name="RtcRegion">The new voice region.</param>
/// <param name="VideoQualityMode">The new video quality mode (1 or 2), or <see langword="null"/> when not sent.</param>
/// <param name="DefaultAutoArchiveDuration">The new default auto-archive duration, or <see langword="null"/> when not sent.</param>
/// <param name="DefaultThreadRateLimitPerUser">The new default thread slowmode, or <see langword="null"/> when not sent.</param>
/// <param name="ChangeDefaultSortOrder">Whether <c>default_sort_order</c> was sent (<see langword="null"/> clears it).</param>
/// <param name="DefaultSortOrder">The new default sort order.</param>
/// <param name="DefaultForumLayout">The new default forum layout, or <see langword="null"/> when not sent.</param>
/// <param name="ChangeIcon">Whether <c>icon</c> was sent (<see langword="null"/> removes it); only a group DM reads it.</param>
/// <param name="IconHash">The hash of the new icon image when <paramref name="ChangeIcon"/> is set, or <see langword="null"/> to remove it.</param>
/// <param name="Overwrites">The list that replaces the permission overwrites, or <see langword="null"/> when not sent.</param>
/// <param name="AvailableTags">The list that replaces the tags of a forum, or <see langword="null"/> when not sent.</param>
/// <param name="ChangeDefaultReactionEmoji">Whether <c>default_reaction_emoji</c> was sent (<see langword="null"/> removes it).</param>
/// <param name="DefaultReactionEmoji">The new default reaction emoji.</param>
/// <param name="Flags">The new channel flags, or <see langword="null"/> when not sent.</param>
internal sealed record ChannelPatch(
    ulong ChannelId,
    string? Name = null,
    bool ChangeTopic = false,
    string? Topic = null,
    bool? Nsfw = null,
    int? RateLimitPerUser = null,
    int? Position = null,
    int? Type = null,
    bool ChangeParent = false,
    ulong? ParentId = null,
    int? Bitrate = null,
    int? UserLimit = null,
    bool ChangeRtcRegion = false,
    string? RtcRegion = null,
    int? VideoQualityMode = null,
    int? DefaultAutoArchiveDuration = null,
    int? DefaultThreadRateLimitPerUser = null,
    bool ChangeDefaultSortOrder = false,
    int? DefaultSortOrder = null,
    int? DefaultForumLayout = null,
    bool ChangeIcon = false,
    string? IconHash = null,
    EquatableArray<PermissionOverwriteInput>? Overwrites = null,
    EquatableArray<ForumTagInput>? AvailableTags = null,
    bool ChangeDefaultReactionEmoji = false,
    ForumEmoji? DefaultReactionEmoji = null,
    int? Flags = null
);

/// <summary>
/// Structural validators of the channel routes (ADR 0005, step 3): no state is read. The generic parts live in
/// <see cref="FormValidation"/>; only what is specific to channels stays here.
/// </summary>
internal static class ChannelValidators
{
    internal const int NameMaxLength = 100;

    /// <summary>The longest topic of a forum or media channel.</summary>
    internal const int ForumTopicMaxLength = 4096;

    /// <summary>The longest topic of any other guild channel (observed on a text channel, UR-010).</summary>
    internal const int TopicMaxLength = 1024;
    internal const int MaxRateLimitPerUser = 21600;
    internal const int MinBitrate = 8000;
    internal const int EmojiNameMaxLength = 100;

    /// <summary>The most overwrites a request body carries (the spec's <c>maxItems</c>); a channel holds up to 1000.</summary>
    internal const int MaxBodyOverwrites = 100;

    private static readonly int[] OverwriteTypes = [0, 1];

    /// <summary>
    /// The types a guild channel request restricts <c>type</c> to, in the order Discord prints them (UR-004, third run, 7.d, 7.e, 12.g):
    /// <c>BASE_TYPE_CHOICES</c> "Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16, 21)." for a type of <see cref="FormValidation.ChannelTypeEnumeration"/> that is not in it
    /// (1, 3, 10, 11, 12, 17, 20), at the update and at the creation, in phase 1. A type inside it that the fake cannot honour is refused in phase 2.
    /// </summary>
    internal static readonly int[] GuildChannelTypes = [0, 2, 4, 5, 6, 13, 14, 15, 16, 21];

    internal static readonly int[] VideoQualityModes = [1, 2];
    internal static readonly int[] AutoArchiveDurations = [60, 1440, 4320, 10080];
    internal static readonly int[] SortOrders = [0, 1];
    internal static readonly int[] ForumLayouts = [0, 1, 2];
    private static readonly string[] TagSettings = ["match_all", "match_some"];

    /// <summary>
    /// Validates <c>GET</c> and <c>DELETE /channels/{channel_id}</c>: the route declares the channel scope, so the pipeline has already parsed the
    /// ID and resolved the channel (ADR 0005, amendment 05C, § 2); nothing else is read.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The channel ID of the scope as payload.</returns>
    public static RestValidation ValidateChannelId(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RestValidation.Valid(request.Scope.Id);
    }

    /// <summary>
    /// Checks the name of a guild channel (phase 1): 1 to 100 code points. An empty name receives, in the same <c>_errors</c> and in this order,
    /// <c>BASE_TYPE_BAD_LENGTH</c> then <c>CHANNEL_NAME_INVALID</c> (observed for <c>PATCH /channels/{channel_id}</c>, UR-004 § 5, and at
    /// creation, UR-004, 12.a); a name of more than 100 code points receives the first only. The fake does not normalize names,
    /// so only the empty string is <c>CHANNEL_NAME_INVALID</c>. The single rule of the update and of the creation of a guild channel.
    /// </summary>
    /// <param name="name">The name sent.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="errors">The collector.</param>
    internal static void CheckGuildChannelName(string name, string path, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
        {
            DiscordError.AddEmptyChannelName(errors, path);
            return;
        }

        FormValidation.CheckLength(name, path, 1, NameMaxLength, errors);
    }

    /// <summary>
    /// Reads the <c>type</c> of a guild channel request (phase 1; UR-004, second and third runs; ADR 0005, amendment 05C), the first field of both
    /// validators. The value is read by <see cref="FormValidation.ReadEnumeration"/> against <see cref="FormValidation.ChannelTypeEnumeration"/>,
    /// which says what is <c>NUMBER_TYPE_COERCE</c>, what is <c>ENUM_TYPE_COERCE</c> and how strings and booleans are read. A type of the
    /// enumeration that is not in <see cref="GuildChannelTypes"/> (1, 3, 10, 11, 12; 17 and 20 by extrapolation) is
    /// <c>BASE_TYPE_CHOICES</c> with that list. These are errors of the collector like any other: the conversion ones cut the constraints of the
    /// body (<see cref="FormErrors"/>, UR-074), which is how <c>{"name":"","type":99}</c> reports <c>type</c> alone. Absent and <c>null</c> leave the
    /// type unchanged (<c>0</c> at creation). It does not reuse <see cref="FormValidation.ReadOptionalInteger"/>, whose messages Discord does
    /// not produce here.
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The type, or <see langword="null"/> when absent, <c>null</c> or refused (an error was then added).</returns>
    internal static int? ReadChannelType(JsonElement root, FormErrors errors)
    {
        var type = FormValidation.ReadEnumeration(root, "type", FormValidation.ChannelTypeEnumeration, errors);
        if (type is { } value && !GuildChannelTypes.Contains(value))
        {
            FormValidation.AddChoices(errors, "type", GuildChannelTypes);
            return null;
        }

        return type;
    }

    /// <summary>
    /// Validates <c>PATCH /channels/{channel_id}</c> structurally (phase 1, ADR 0005, amendment 05C, § 3), with the schema of the channel the scope
    /// resolved (<see cref="ChannelSchema"/>): the form of the body and what the schema of the spec expresses, in one <c>50035</c>; the rules that
    /// read the channel (<c>type</c> against what it may become, <c>parent_id</c>, the bounds of its type) are judged by the state afterwards.
    /// <list type="bullet">
    /// <item><description><c>Guild</c> (<c>UpdateGuildChannelRequestPartial</c>): every field is optional; <c>type</c> is read first (<see cref="ReadChannelType"/>);
    /// <c>name</c> is 1-100 (<see cref="CheckGuildChannelName"/>); <c>topic</c> is at most 1024, 4096 for a forum or media channel
    /// (UR-010). The other bounds that depend on the type of the channel (a bitrate or user limit above the type's maximum, a topic on
    /// a voice channel) are checked by the state. Fields that do not apply
    /// to the channel's type are validated like any other and ignored by the state (<c>available_tags</c>, <c>default_reaction_emoji</c> and
    /// <c>flags</c> belong to forum and media channels); <c>default_tag_setting</c> is validated and ignored for every type;
    /// <c>permission_overwrites</c> replaces the list of the channel (<see cref="ReadPermissionOverwrites"/>).</description></item>
    /// <item><description><c>Dm</c> (<c>UpdateDMRequestPartial</c>): only <c>name</c> (a nullable string of 0-100) is read, and the state ignores it; every other key is ignored without being validated (UR-064).</description></item>
    /// <item><description><c>GroupDm</c> (<c>UpdateGroupDMRequestPartial</c>): <c>name</c> (a nullable string of 0-100; <c>""</c> clears it) and <c>icon</c> (<c>null</c> or an image data URI; a string that is no image is <c>IMAGE_INVALID</c>, a value that is not a string <c>BASE_TYPE_BAD_TYPE</c>); every other key is ignored without being validated.</description></item>
    /// </list>
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ChannelPatch"/> payload, or <c>50035</c>/<c>50109</c>.</returns>
    /// <remarks>A thread has its own body (<see cref="ThreadValidators.ValidatePatch"/>), and an <see cref="UpdateThreadInput"/> payload.</remarks>
    public static RestValidation ValidateChannelPatch(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = request.Scope;
        var schema = scope.ChannelSchema
            ?? throw new InvalidOperationException("PATCH /channels/{channel_id} must declare a channel scope.");
        if (schema == ChannelSchema.Thread)
        {
            return ThreadValidators.ValidatePatch(request);
        }

        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();

            if (schema != ChannelSchema.Guild)
            {
                var privatePatch = ReadPrivatePatch(scope.Id, schema, root, errors);
                return errors.IsEmpty ? RestValidation.Valid(privatePatch) : DiscordError.InvalidFormBody(errors);
            }

            // `type` first; a conversion error (a type outside the enumeration included) cuts the constraints of the rest, FormErrors (UR-074).
            var type = ReadChannelType(root, errors);

            var name = FormValidation.ReadNullableString(root, "name", errors, out _);
            if (name is not null)
            {
                CheckGuildChannelName(name, "name", errors);
            }

            var topic = FormValidation.ReadNullableString(root, "topic", errors, out var changeTopic);
            if (topic is not null)
            {
                FormValidation.CheckMaxLength(topic, "topic", scope.IsForumLike ? ForumTopicMaxLength : TopicMaxLength, errors);
            }

            var nsfw = FormValidation.ReadOptionalBoolean(root, "nsfw", errors);
            var rateLimit = FormValidation.ReadOptionalInteger(root, "rate_limit_per_user", 0, MaxRateLimitPerUser, errors);
            var position = FormValidation.ReadOptionalInteger(root, "position", 0, int.MaxValue, errors);

            // Three states: absent = unchanged, null = leave the category, an ID = move there.
            ulong? parentId = null;
            var changeParent = false;
            if (root.TryGetProperty("parent_id", out var parent))
            {
                if (parent.ValueKind == JsonValueKind.Null)
                {
                    changeParent = true;
                }
                else if (FormValidation.TryReadSnowflake(parent, "parent_id", errors, out var parsedParent))
                {
                    changeParent = true;
                    parentId = parsedParent;
                }
            }

            var bitrate = FormValidation.ReadOptionalInteger(root, "bitrate", MinBitrate, int.MaxValue, errors);
            var userLimit = FormValidation.ReadOptionalInteger(root, "user_limit", 0, int.MaxValue, errors);
            var rtcRegion = FormValidation.ReadNullableString(root, "rtc_region", errors, out var changeRtcRegion);
            var videoQualityMode = FormValidation.ReadEnumeration(root, "video_quality_mode", VideoQualityModes, errors);
            var autoArchive = FormValidation.ReadEnumeration(root, "default_auto_archive_duration", AutoArchiveDurations, errors);
            var threadRateLimit = FormValidation.ReadOptionalInteger(
                root,
                "default_thread_rate_limit_per_user",
                0,
                MaxRateLimitPerUser,
                errors
            );
            var sortOrder = FormValidation.ReadEnumeration(root, "default_sort_order", SortOrders, errors);
            var changeSortOrder =
                sortOrder is not null
                || (root.TryGetProperty("default_sort_order", out var sortElement) && sortElement.ValueKind == JsonValueKind.Null);
            var forumLayout = FormValidation.ReadEnumeration(root, "default_forum_layout", ForumLayouts, errors);
            var overwrites = ReadPermissionOverwrites(root, errors);

            // Read by a forum or media channel only; `default_tag_setting`, which NetCord does not read, is validated and ignored.
            var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, errors);
            ValidateTagSetting(root, errors);
            var reaction = ReadDefaultReactionEmoji(root, errors, out var changeReaction);
            var tags = ReadAvailableTags(root, errors);

            return errors.IsEmpty
                ? RestValidation.Valid(
                    new ChannelPatch(
                        scope.Id,
                        name,
                        changeTopic,
                        topic,
                        nsfw,
                        rateLimit,
                        position,
                        type,
                        changeParent,
                        parentId,
                        bitrate,
                        userLimit,
                        changeRtcRegion,
                        rtcRegion,
                        videoQualityMode,
                        autoArchive,
                        threadRateLimit,
                        changeSortOrder,
                        sortOrder,
                        forumLayout,
                        Overwrites: overwrites,
                        AvailableTags: tags,
                        ChangeDefaultReactionEmoji: changeReaction,
                        DefaultReactionEmoji: reaction,
                        Flags: flags
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    // The schemas of a DM (UpdateDMRequestPartial: name) and of a group DM (UpdateGroupDMRequestPartial: name, icon). Every other key is ignored
    // without being validated (UR-064, E8 of the amendment). `name` is a nullable string of 0-100; `""` clears a group DM name (the state ignores
    // it for a 1:1 DM). `icon`: absent leaves it, null removes it, an image data URI sets it (hash derived like an avatar's), a string that is
    // no image is IMAGE_INVALID and a value that is not a string BASE_TYPE_BAD_TYPE (GuildValidators.ReadImage), in the same 50035 as the other
    // errors of the form.
    private static ChannelPatch ReadPrivatePatch(ulong channelId, ChannelSchema schema, JsonElement root, FormErrors errors)
    {
        var name = FormValidation.ReadNullableString(root, "name", errors, out _);
        if (name is not null)
        {
            FormValidation.CheckLength(name, "name", 0, NameMaxLength, errors);
        }

        if (schema != ChannelSchema.GroupDm)
        {
            return new ChannelPatch(channelId, name);
        }

        var icon = GuildValidators.ReadImage(root, "icon", errors);
        return new ChannelPatch(channelId, name, ChangeIcon: icon.IsSet, IconHash: icon.Value);
    }

    /// <summary>
    /// Reads <c>permission_overwrites</c> of a channel creation or update (<c>ChannelPermissionOverwriteRequest</c>): at most
    /// <see cref="MaxBodyOverwrites"/> objects with <c>id</c> (required), <c>type</c>, <c>allow</c> and <c>deny</c>. Errors are keyed by array
    /// index (<c>permission_overwrites.0.id</c>).
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The entries, or <see langword="null"/> when the property is absent, <c>null</c> or not an array within bounds.</returns>
    internal static EquatableArray<PermissionOverwriteInput>? ReadPermissionOverwrites(JsonElement root, FormErrors errors)
    {
        const string property = "permission_overwrites";
        if (
            !FormValidation.TryReadArray(root, property, errors, out var array)
            || !FormValidation.CheckMaxCount(array.GetArrayLength(), property, MaxBodyOverwrites, errors)
        )
        {
            return null;
        }

        var entries = new List<PermissionOverwriteInput>();
        var index = 0;
        foreach (var entry in array.EnumerateArray())
        {
            var scope = errors.Scope($"{property}.{index.ToString(CultureInfo.InvariantCulture)}");
            index++;
            if (entry.ValueKind != JsonValueKind.Object)
            {
                scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            ulong target = 0;
            if (!entry.TryGetProperty("id", out var id) || id.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(scope, "id");
            }
            else
            {
                FormValidation.TryReadSnowflake(id, "id", scope, out target);
            }

            entries.Add(ReadOverwrite(entry, target, scope));
        }

        return EquatableArray<PermissionOverwriteInput>.From(entries);
    }

    // The fields one overwrite has in every request that writes it: `type` (the spec makes it optional: the target then says it), `allow`
    // and `deny` (no bit when absent, channel.mdx).
    private static PermissionOverwriteInput ReadOverwrite(JsonElement entry, ulong targetId, FormErrors errors)
    {
        var type = FormValidation.ReadEnumeration(entry, "type", OverwriteTypes, errors);
        var allow = FormValidation.ReadPermissionBits(entry, "allow", errors);
        var deny = FormValidation.ReadPermissionBits(entry, "deny", errors);
        return new PermissionOverwriteInput(targetId, (PermissionOverwriteKind?)type, allow ?? 0, deny ?? 0);
    }

    /// <summary>Validates <c>PUT /channels/{channel_id}/permissions/{overwrite_id}</c>: <c>type</c>, <c>allow</c> and <c>deny</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="PermissionOverwriteInput"/> payload for the target of the path, or <c>50035</c>/<c>50109</c>.</returns>
    public static RestValidation ValidateSetOverwrite(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var overwrite = ReadOverwrite(document.RootElement, request.GetRouteId("overwrite_id"), errors);
            return errors.IsEmpty ? RestValidation.Valid(overwrite) : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>Passes on the target of <c>DELETE /channels/{channel_id}/permissions/{overwrite_id}</c>, parsed with the path.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The ID of the role or user as payload.</returns>
    public static RestValidation ValidateOverwriteId(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RestValidation.Valid(request.GetRouteId("overwrite_id"));
    }

    internal static void ValidateTagSetting(JsonElement root, FormErrors errors)
    {
        var setting = FormValidation.ReadNullableString(root, "default_tag_setting", errors, out _);
        if (setting is not null && !TagSettings.Contains(setting, StringComparer.Ordinal))
        {
            FormValidation.AddEnumCoerce(errors, "default_tag_setting", setting); // observed, UR-010
        }
    }

    /// <summary>
    /// Reads <c>default_reaction_emoji</c>: an object with exactly one of <c>emoji_id</c> and <c>emoji_name</c> (<c>channel.mdx</c>, "Default
    /// Reaction Object"), or <c>null</c>, which removes it.
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="sent">Whether the property was sent, as an object or as <c>null</c>.</param>
    /// <returns>The emoji, or <see langword="null"/>.</returns>
    internal static ForumEmoji? ReadDefaultReactionEmoji(JsonElement root, FormErrors errors, out bool sent)
    {
        sent = root.TryGetProperty("default_reaction_emoji", out var element) && element.ValueKind == JsonValueKind.Null;
        if (!FormValidation.TryReadObject(root, "default_reaction_emoji", errors, out var emoji))
        {
            return null;
        }

        sent = true;
        var scope = errors.Scope("default_reaction_emoji");
        var (id, name) = ReadEmoji(emoji, scope);
        if (IsSent(emoji, "emoji_id") == IsSent(emoji, "emoji_name"))
        {
            AddEmojiExclusive(scope, "Exactly one of emoji_id and emoji_name must be set.");
        }

        return new ForumEmoji(id, name);
    }

    /// <summary>
    /// Reads <c>available_tags</c> (20 at most): each with a <c>name</c> of 0 to 20 code points (<c>channel.mdx</c>, "Forum Tag Object"),
    /// <c>moderated</c>, at most one of <c>emoji_id</c> and <c>emoji_name</c>, and, for the update of a channel, the <c>id</c> of a tag it
    /// keeps. Errors are keyed by array index (<c>available_tags.0.name</c>).
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The tags, or <see langword="null"/> when the property is absent, <c>null</c> or not an array within bounds.</returns>
    internal static EquatableArray<ForumTagInput>? ReadAvailableTags(JsonElement root, FormErrors errors)
    {
        if (
            !FormValidation.TryReadArray(root, "available_tags", errors, out var array)
            || !FormValidation.CheckMaxCount(array.GetArrayLength(), "available_tags", FakeDiscordState.MaxForumTags, errors)
        )
        {
            return null;
        }

        var tags = new List<ForumTagInput>();
        var index = 0;
        foreach (var tag in array.EnumerateArray())
        {
            var scope = errors.Scope($"available_tags.{index.ToString(CultureInfo.InvariantCulture)}");
            index++;
            if (tag.ValueKind != JsonValueKind.Object)
            {
                scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var tagName = FormValidation.ReadOptionalString(tag, "name", scope);
            if (tagName is null)
            {
                if (!tag.TryGetProperty("name", out _))
                {
                    FormValidation.AddRequired(scope, "name");
                }
            }
            else
            {
                FormValidation.CheckLength(tagName, "name", 0, FakeDiscordState.MaxForumTagNameLength, scope);
            }

            var moderated = FormValidation.ReadOptionalBoolean(tag, "moderated", scope) ?? false;
            var id = ReadOptionalSnowflake(tag, "id", scope);
            var (emojiId, emojiName) = ReadEmoji(tag, scope);
            if (IsSent(tag, "emoji_id") && IsSent(tag, "emoji_name"))
            {
                AddEmojiExclusive(scope, "At most one of emoji_id and emoji_name may be set.");
            }

            tags.Add(new ForumTagInput(tagName ?? string.Empty, moderated, id, emojiId, emojiName));
        }

        return EquatableArray<ForumTagInput>.From(tags);
    }

    // `emoji_id` (snowflake or null) and `emoji_name` (string of at most 100 or null), shared by tags and the default reaction.
    private static (ulong? Id, string? Name) ReadEmoji(JsonElement emoji, FormErrors errors)
    {
        var id = ReadOptionalSnowflake(emoji, "emoji_id", errors);
        var name = FormValidation.ReadNullableString(emoji, "emoji_name", errors, out _);
        if (name is not null)
        {
            FormValidation.CheckMaxLength(name, "emoji_name", EmojiNameMaxLength, errors);
        }

        return (id, name);
    }

    private static bool IsSent(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind != JsonValueKind.Null;

    // Discord documents the rule, not its refusal: the code is a hypothesis of the fake.
    private static void AddEmojiExclusive(FormErrors errors, string message) => errors.Add(string.Empty, "FORUM_EMOJI_EXCLUSIVE", message);

    private static ulong? ReadOptionalSnowflake(JsonElement root, string name, FormErrors errors) =>
        root.TryGetProperty(name, out var element)
        && element.ValueKind != JsonValueKind.Null
        && FormValidation.TryReadSnowflake(element, name, errors, out var value)
            ? value
            : null;
}
