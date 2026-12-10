using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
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
    string? IconHash = null);

/// <summary>
/// Structural validators of the channel routes (ADR 0005, step 3): no state is read. The generic parts live in
/// <see cref="FormValidation"/>; only what is specific to channels stays here.
/// </summary>
internal static class ChannelValidators
{
    internal const int NameMaxLength = 100;

    /// <summary>The largest topic of any channel type (forum and media); the bound of the type is checked by the state.</summary>
    internal const int TopicMaxLength = 4096;
    internal const int MaxRateLimitPerUser = 21600;
    internal const int MinBitrate = 8000;
    internal const int MaxAvailableTags = 20;
    internal const int TagNameMaxLength = 50;
    internal const int EmojiNameMaxLength = 100;

    /// <summary>
    /// The enumeration of the <c>type</c> of a channel (the <c>ChannelTypes</c> schema Discord checks, UR-004): the thirteen types of the docs
    /// (<c>channel.mdx</c>, "Channel Types") plus <c>6</c> and <c>21</c>, which the third run showed to be inside it (7.f, 7.g). A value outside it is
    /// <c>ENUM_TYPE_COERCE</c>. It is neither the list Discord prints (<see cref="GuildChannelTypes"/>) nor what the fake creates or converts to.
    /// </summary>
    internal static readonly int[] ChannelTypes = [0, 1, 2, 3, 4, 5, 6, 10, 11, 12, 13, 14, 15, 16, 21];

    /// <summary>
    /// The types a guild channel request restricts <c>type</c> to, in the order Discord prints them (UR-004, third run, 7.d, 7.e, 12.g):
    /// <c>BASE_TYPE_CHOICES</c> "Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16, 21)." for a type of <see cref="ChannelTypes"/> that is not in it
    /// (1, 3, 10, 11, 12), at the update and at the creation, in phase 1. A type inside it that the fake cannot honour is refused in phase 2.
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
    /// <c>BASE_TYPE_BAD_LENGTH</c> then <c>CHANNEL_NAME_INVALID</c> (observed for <c>PATCH /channels/{channel_id}</c>, UR-004 § 5; assumed at
    /// creation, E12 of ADR 0005, amendment 05C); a name of more than 100 code points receives the first only. The fake does not normalize names,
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
    /// validators. The value is read as an <c>int32</c> by <see cref="FormValidation.ReadEnumeration"/> against <see cref="ChannelTypes"/>:
    /// not an <c>int32</c> (<c>"x"</c>, a boolean, an array, <c>99.0</c>) is <c>NUMBER_TYPE_COERCE</c> "… is not int32.", an <c>int32</c> outside the
    /// enumeration (<c>99</c>, <c>-1</c>, <c>7</c>) is <c>ENUM_TYPE_COERCE</c>, and the text of a string is read tolerantly (<c>"0"</c>,
    /// <c>"00"</c>, <c>"+0"</c>, <c>" 0"</c> are <c>0</c>). A type of the enumeration that is not in <see cref="GuildChannelTypes"/> (1, 3, 10, 11, 12) is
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
        var type = FormValidation.ReadEnumeration(root, "type", ChannelTypes, errors);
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
    /// <c>name</c> is 1-100 (<see cref="CheckGuildChannelName"/>). The bounds that depend on the type
    /// of the channel (a topic of 1024 outside forum and media, a bitrate or user limit above the type's maximum) are checked by the state. Fields that do not apply
    /// to the channel's type are validated like any other and ignored by the state; <c>available_tags</c>, <c>default_reaction_emoji</c>, <c>default_tag_setting</c> and <c>flags</c> are validated
    /// and ignored for every type (ADR 0013, § 1); <c>permission_overwrites</c> is neither validated nor applied yet (M4-REST-05).</description></item>
    /// <item><description><c>Dm</c> (<c>UpdateDMRequestPartial</c>): only <c>name</c> (a nullable string of 0-100) is read, and the state ignores it; every other key is ignored without being validated (UR-064).</description></item>
    /// <item><description><c>GroupDm</c> (<c>UpdateGroupDMRequestPartial</c>): <c>name</c> (a nullable string of 0-100; <c>""</c> clears it) and <c>icon</c> (<c>null</c> or an image data URI; a string that is no image is <c>IMAGE_INVALID</c>, a value that is not a string <c>BASE_TYPE_BAD_TYPE</c>); every other key is ignored without being validated.</description></item>
    /// </list>
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ChannelPatch"/> payload, or <c>50035</c>/<c>50109</c>.</returns>
    public static RestValidation ValidateChannelPatch(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = request.Scope;
        var schema = scope.ChannelSchema ?? throw new InvalidOperationException("PATCH /channels/{channel_id} must declare a channel scope.");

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
                FormValidation.CheckLength(topic, "topic", 0, TopicMaxLength, errors);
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
            var autoArchive = ReadChoice(root, "default_auto_archive_duration", AutoArchiveDurations, errors);
            var threadRateLimit = FormValidation.ReadOptionalInteger(root, "default_thread_rate_limit_per_user", 0, MaxRateLimitPerUser, errors);
            var sortOrder = ReadChoice(root, "default_sort_order", SortOrders, errors);
            var changeSortOrder = sortOrder is not null || (root.TryGetProperty("default_sort_order", out var sortElement) && sortElement.ValueKind == JsonValueKind.Null);
            var forumLayout = ReadChoice(root, "default_forum_layout", ForumLayouts, errors);

            // Validated, then ignored for every type (ADR 0013, § 1): posts, tags and flags wait for M4-REST-01.
            _ = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, errors);
            ValidateTagSetting(root, errors);
            ValidateDefaultReactionEmoji(root, errors);
            ValidateAvailableTags(root, errors);

            return errors.IsEmpty
                ? RestValidation.Valid(new ChannelPatch(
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
                    forumLayout))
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

    // An integer enumeration of the spec that is not a `$ref` to a named enumeration (or not observed as one): a value outside it is
    // BASE_TYPE_CHOICES; absent and null give null. The fields observed as `$ref` enumerations use FormValidation.ReadEnumeration
    // (`type`, `video_quality_mode`); the others wait for MP-UR004E.
    internal static int? ReadChoice(JsonElement root, string name, int[] choices, FormErrors errors)
    {
        var value = FormValidation.ReadOptionalInteger(root, name, int.MinValue, int.MaxValue, errors);
        if (value is { } chosen && !choices.Contains(chosen))
        {
            FormValidation.AddChoices(errors, name, choices);
            return null;
        }

        return value;
    }

    internal static void ValidateTagSetting(JsonElement root, FormErrors errors)
    {
        var setting = FormValidation.ReadNullableString(root, "default_tag_setting", errors, out _);
        if (setting is not null && !TagSettings.Contains(setting, StringComparer.Ordinal))
        {
            FormValidation.AddChoices(errors, "default_tag_setting", TagSettings);
        }
    }

    internal static void ValidateDefaultReactionEmoji(JsonElement root, FormErrors errors)
    {
        if (FormValidation.TryReadObject(root, "default_reaction_emoji", errors, out var emoji))
        {
            ValidateEmoji(emoji, errors.Scope("default_reaction_emoji"));
        }
    }

    internal static void ValidateAvailableTags(JsonElement root, FormErrors errors)
    {
        if (!FormValidation.TryReadArray(root, "available_tags", errors, out var tags))
        {
            return;
        }

        if (!FormValidation.CheckMaxCount(tags.GetArrayLength(), "available_tags", MaxAvailableTags, errors))
        {
            return;
        }

        var index = 0;
        foreach (var tag in tags.EnumerateArray())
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
                FormValidation.CheckLength(tagName, "name", 0, TagNameMaxLength, scope);
            }

            _ = FormValidation.ReadOptionalBoolean(tag, "moderated", scope);
            ValidateOptionalSnowflake(tag, "id", scope);
            ValidateEmoji(tag, scope);
        }
    }

    // `emoji_id` (snowflake or null) and `emoji_name` (string of at most 100 or null), shared by tags and the default reaction.
    private static void ValidateEmoji(JsonElement emoji, FormErrors errors)
    {
        ValidateOptionalSnowflake(emoji, "emoji_id", errors);
        var emojiName = FormValidation.ReadNullableString(emoji, "emoji_name", errors, out _);
        if (emojiName is not null)
        {
            FormValidation.CheckMaxLength(emojiName, "emoji_name", EmojiNameMaxLength, errors);
        }
    }

    private static void ValidateOptionalSnowflake(JsonElement root, string name, FormErrors errors)
    {
        if (root.TryGetProperty(name, out var element) && element.ValueKind != JsonValueKind.Null)
        {
            FormValidation.TryReadSnowflake(element, name, errors, out _);
        }
    }
}
