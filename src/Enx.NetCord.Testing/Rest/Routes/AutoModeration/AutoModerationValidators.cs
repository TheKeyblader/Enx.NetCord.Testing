using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing.Rest.Routes.AutoModeration;

/// <summary>The fields of a rule body; what is <see langword="null"/> was not sent.</summary>
internal sealed record AutoModerationRuleFields(
    string? Name,
    AutoModerationRuleEventType? EventType,
    AutoModerationRuleTriggerType? TriggerType,
    AutoModerationTriggerMetadata? TriggerMetadata,
    EquatableArray<AutoModerationActionValue>? Actions,
    bool? Enabled,
    EquatableArray<ulong>? ExemptRoles,
    EquatableArray<ulong>? ExemptChannels
);

/// <summary>The validated body of <c>PATCH …/auto-moderation/rules/{rule_id}</c> with the rule it modifies.</summary>
/// <param name="RuleId">The rule ID.</param>
/// <param name="Update">The modification.</param>
internal sealed record AutoModerationRulePatch(ulong RuleId, AutoModerationRuleUpdate Update);

/// <summary>
/// Structural validators of the auto moderation rule routes (ADR 0005, step 3), shared with the seed: no state is read, and no keyword or
/// regex is interpreted. NetCord writes every key of <c>trigger_metadata</c> and of an action <c>metadata</c>, <see langword="null"/>
/// included, so each key is nullable and one of another trigger or action type is ignored.
/// </summary>
internal static class AutoModerationValidators
{
    internal const int MaxNameLength = 100;
    internal const int MaxActions = 5;
    internal const int MaxKeywords = 1000;
    internal const int MaxKeywordLength = 60;
    internal const int MaxRegexPatterns = 10;
    internal const int MaxRegexLength = 260;
    internal const int MaxCustomMessageLength = 300;
    internal const int MaxMentionTotalLimit = 50;
    internal const int MaxTimeoutSeconds = 2_419_200;
    internal const int MaxExemptRoles = 20;
    internal const int MaxExemptChannels = 50;

    private static ReadOnlySpan<int> EventTypes => [1, 2];

    private static ReadOnlySpan<int> TriggerTypes => [1, 3, 4, 5, 6];

    private static ReadOnlySpan<int> ActionTypes => [1, 2, 3, 4];

    private static ReadOnlySpan<int> Presets => [1, 2, 3];

    /// <summary>
    /// Validates <c>POST /guilds/{guild_id}/auto-moderation/rules</c>: <c>name</c>, <c>event_type</c>, <c>trigger_type</c> and
    /// <c>actions</c> are required.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="AutoModerationRuleInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var fields = ReadRule(document.RootElement, create: true, errors);
            return errors.IsEmpty ? RestValidation.Valid(ToInput(fields)) : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>PATCH …/auto-moderation/rules/{rule_id}</c>: every field is optional and <c>trigger_type</c> is ignored. The type of the
    /// rule being unknown here, the metadata is judged with the widest bounds: the state judges those of the type.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="AutoModerationRulePatch"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateUpdate(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var fields = ReadRule(document.RootElement, create: false, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(
                    new AutoModerationRulePatch(
                        request.GetRouteId("rule_id"),
                        new AutoModerationRuleUpdate
                        {
                            Name = fields.Name,
                            EventType = fields.EventType,
                            TriggerMetadata = fields.TriggerMetadata,
                            Actions = fields.Actions,
                            Enabled = fields.Enabled,
                            ExemptRoles = fields.ExemptRoles,
                            ExemptChannels = fields.ExemptChannels,
                        }
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>The input of a creation, from fields read without an error.</summary>
    internal static AutoModerationRuleInput ToInput(AutoModerationRuleFields fields) =>
        new(fields.Name!, fields.EventType!.Value, fields.TriggerType!.Value, fields.Actions!.Value)
        {
            TriggerMetadata = fields.TriggerMetadata ?? AutoModerationTriggerMetadata.Empty,
            Enabled = fields.Enabled ?? false,
            ExemptRoles = fields.ExemptRoles ?? default,
            ExemptChannels = fields.ExemptChannels ?? default,
        };

    /// <summary>Reads the body of a rule, of the route or of the seed.</summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="create">Whether the rule is created: the required fields, and the trigger type.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The fields; meaningful only when <paramref name="errors"/> stays empty.</returns>
    internal static AutoModerationRuleFields ReadRule(JsonElement root, bool create, FormErrors errors)
    {
        if (create)
        {
            foreach (var required in (ReadOnlySpan<string>)["name", "event_type", "trigger_type", "actions"])
            {
                if (!root.TryGetProperty(required, out var element) || element.ValueKind == JsonValueKind.Null)
                {
                    FormValidation.AddRequired(errors, required);
                }
            }
        }

        string? name = null;
        if (root.TryGetProperty("name", out var sentName) && !(create && sentName.ValueKind == JsonValueKind.Null))
        {
            name = FormValidation.ReadOptionalString(root, "name", errors);
            if (name is not null)
            {
                FormValidation.CheckLength(name, "name", 1, MaxNameLength, errors);
            }
        }

        var eventType = (AutoModerationRuleEventType?)FormValidation.ReadEnumeration(root, "event_type", EventTypes, errors);
        var triggerType = create
            ? (AutoModerationRuleTriggerType?)FormValidation.ReadEnumeration(root, "trigger_type", TriggerTypes, errors)
            : null;
        if (triggerType is { } trigger && eventType is { } watched && !AutoModerationRules.Goes(trigger, watched))
        {
            DiscordError.AddInvalidAutoModerationEventType(errors);
        }

        // The spec requires the metadata of the keyword preset and member profile rules at their creation.
        if (
            triggerType is AutoModerationRuleTriggerType.KeywordPreset or AutoModerationRuleTriggerType.UserProfile
            && (!root.TryGetProperty("trigger_metadata", out var toRequire) || toRequire.ValueKind == JsonValueKind.Null)
        )
        {
            FormValidation.AddRequired(errors, "trigger_metadata");
        }

        var metadata = FormValidation.TryReadObject(root, "trigger_metadata", errors, out var sentMetadata)
            ? ReadMetadata(sentMetadata, triggerType, errors.Scope("trigger_metadata"))
            : null;

        return new AutoModerationRuleFields(
            name,
            eventType,
            triggerType,
            metadata,
            ReadActions(root, triggerType, errors),
            FormValidation.ReadOptionalBoolean(root, "enabled", errors),
            ReadIds(root, "exempt_roles", MaxExemptRoles, errors),
            ReadIds(root, "exempt_channels", MaxExemptChannels, errors)
        );
    }

    private static EquatableArray<ulong>? ReadIds(JsonElement root, string name, int max, FormErrors errors) =>
        FormValidation.ReadSnowflakeArray(root, name, 0, max, unique: true, errors) is { } ids ? EquatableArray<ulong>.From(ids) : null;

    // Only the keys of the trigger type are read; all of them when it is unknown.
    private static AutoModerationTriggerMetadata ReadMetadata(JsonElement metadata, AutoModerationRuleTriggerType? type, FormErrors errors)
    {
        var values = AutoModerationTriggerMetadata.Empty;
        if (type is null or AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.UserProfile)
        {
            values = values with
            {
                KeywordFilter = ReadStrings(metadata, "keyword_filter", MaxKeywords, MaxKeywordLength, errors),
                RegexPatterns = ReadStrings(metadata, "regex_patterns", MaxRegexPatterns, MaxRegexLength, errors),
            };
        }

        if (
            type
            is null
                or AutoModerationRuleTriggerType.Keyword
                or AutoModerationRuleTriggerType.UserProfile
                or AutoModerationRuleTriggerType.KeywordPreset
        )
        {
            var max = type is { } known ? AutoModerationRules.MaxAllowListOf(known) : AutoModerationRules.MaxPresetAllowList;
            values = values with { AllowList = ReadStrings(metadata, "allow_list", max, MaxKeywordLength, errors) };
        }

        if (type is null or AutoModerationRuleTriggerType.KeywordPreset)
        {
            values = values with { Presets = ReadPresets(metadata, errors) };
        }

        if (type is null or AutoModerationRuleTriggerType.MentionSpam)
        {
            values = values with
            {
                MentionTotalLimit = FormValidation.ReadOptionalInteger(metadata, "mention_total_limit", 0, MaxMentionTotalLimit, errors)
                    ?? 0,
                MentionRaidProtectionEnabled = FormValidation.ReadOptionalBoolean(metadata, "mention_raid_protection_enabled", errors)
                    ?? false,
            };
        }

        return values;
    }

    private static EquatableArray<string> ReadStrings(JsonElement metadata, string name, int maxItems, int maxLength, FormErrors errors)
    {
        if (
            !FormValidation.TryReadArray(metadata, name, errors, out var array)
            || !FormValidation.CheckMaxCount(array.GetArrayLength(), name, maxItems, errors)
        )
        {
            return default;
        }

        var values = new List<string>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            var path = $"{name}.{values.Count.ToString(CultureInfo.InvariantCulture)}";
            if (item.ValueKind != JsonValueKind.String)
            {
                FormValidation.AddBadType(errors, path, "string");
                values.Add(string.Empty);
                continue;
            }

            var value = item.GetString()!;
            FormValidation.CheckLength(value, path, 1, maxLength, errors);
            values.Add(value);
        }

        return EquatableArray<string>.From(values);
    }

    private static EquatableArray<AutoModerationRuleKeywordPresetType> ReadPresets(JsonElement metadata, FormErrors errors)
    {
        if (!FormValidation.TryReadArray(metadata, "presets", errors, out var array))
        {
            return default;
        }

        var values = new List<AutoModerationRuleKeywordPresetType>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"presets.{index++.ToString(CultureInfo.InvariantCulture)}";
            if (FormValidation.ReadEnumerationValue(item, path, Presets, errors) is { } preset)
            {
                values.Add((AutoModerationRuleKeywordPresetType)preset);
            }
        }

        if (values.Count == index && values.Distinct().Count() != values.Count)
        {
            errors.Add("presets", "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
        }

        return EquatableArray<AutoModerationRuleKeywordPresetType>.From(values);
    }

    private static EquatableArray<AutoModerationActionValue>? ReadActions(
        JsonElement root,
        AutoModerationRuleTriggerType? trigger,
        FormErrors errors
    )
    {
        if (!FormValidation.TryReadArray(root, "actions", errors, out var array))
        {
            return null;
        }

        var count = array.GetArrayLength();
        if (count is < 1 or > MaxActions)
        {
            errors.Add("actions", "BASE_TYPE_BAD_LENGTH", $"Must be between 1 and {MaxActions} in length.");
            return null;
        }

        var actions = new List<AutoModerationActionValue>(count);
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"actions.{index.ToString(CultureInfo.InvariantCulture)}";
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add(path, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
            }
            else if (ReadAction(item, errors.Scope(path)) is { } action)
            {
                if (action.Type == AutoModerationActionType.Timeout && trigger is { } known && !AutoModerationRules.AllowsTimeout(known))
                {
                    DiscordError.AddInvalidAutoModerationTimeout(errors, index);
                }

                actions.Add(action);
            }

            index++;
        }

        return EquatableArray<AutoModerationActionValue>.From(actions);
    }

    // The metadata is judged by the type of the action: a key of another type is ignored, whatever its value.
    private static AutoModerationActionValue? ReadAction(JsonElement element, FormErrors errors)
    {
        if (!element.TryGetProperty("type", out var sentType) || sentType.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "type");
            return null;
        }

        if (FormValidation.ReadEnumeration(element, "type", ActionTypes, errors) is not { } number)
        {
            return null;
        }

        var type = (AutoModerationActionType)number;
        var sent = FormValidation.TryReadObject(element, "metadata", errors, out var metadata);
        var scope = errors.Scope("metadata");
        switch (type)
        {
            case AutoModerationActionType.BlockMessage:
                var custom = sent ? FormValidation.ReadNullableString(metadata, "custom_message", scope, out _) : null;
                if (custom is not null)
                {
                    FormValidation.CheckMaxLength(custom, "custom_message", MaxCustomMessageLength, scope);
                }

                return new AutoModerationActionValue(type, CustomMessage: custom);

            case AutoModerationActionType.SendAlertMessage:
                if (!sent || !metadata.TryGetProperty("channel_id", out var channel) || channel.ValueKind == JsonValueKind.Null)
                {
                    FormValidation.AddRequired(scope, "channel_id");
                    return null;
                }

                return FormValidation.TryReadSnowflake(channel, "channel_id", scope, out var channelId)
                    ? new AutoModerationActionValue(type, ChannelId: channelId)
                    : null;

            case AutoModerationActionType.Timeout:
                if (!sent || !metadata.TryGetProperty("duration_seconds", out var duration) || duration.ValueKind == JsonValueKind.Null)
                {
                    FormValidation.AddRequired(scope, "duration_seconds");
                    return null;
                }

                return FormValidation.ReadOptionalInteger(metadata, "duration_seconds", 0, MaxTimeoutSeconds, scope) is { } seconds
                    ? new AutoModerationActionValue(type, DurationSeconds: seconds)
                    : null;

            default:
                return new AutoModerationActionValue(type);
        }
    }
}
