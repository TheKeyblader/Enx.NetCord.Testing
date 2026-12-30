using NetCord;

namespace Enx.NetCord.Testing.State;

// The auto moderation rules of M4-REST-07C (ADR 0022): the values, the entity, its detached value, the facts and the inputs. The operations
// are in FakeDiscordState.AutoModeration.cs. No content is ever matched against a rule: no Regex is built and no wildcard is read.

/// <summary>
/// The trigger metadata of a rule. Only the keys of its trigger type have a value (<see cref="AutoModerationRules.MetadataOf"/>); the
/// others are empty.
/// </summary>
internal sealed record AutoModerationTriggerMetadata(
    EquatableArray<string> KeywordFilter,
    EquatableArray<string> RegexPatterns,
    EquatableArray<string> AllowList,
    EquatableArray<AutoModerationRuleKeywordPresetType> Presets,
    int MentionTotalLimit,
    bool MentionRaidProtectionEnabled
)
{
    /// <summary>Gets a metadata with no value.</summary>
    internal static AutoModerationTriggerMetadata Empty { get; } = new(default, default, default, default, 0, false);
}

/// <summary>An action of a rule. Only the fields of its type have a value.</summary>
/// <param name="Type">The action type.</param>
/// <param name="ChannelId">The alert channel of <see cref="AutoModerationActionType.SendAlertMessage"/>.</param>
/// <param name="DurationSeconds">The duration of <see cref="AutoModerationActionType.Timeout"/>.</param>
/// <param name="CustomMessage">The explanation of <see cref="AutoModerationActionType.BlockMessage"/>, or <see langword="null"/>.</param>
internal sealed record AutoModerationActionValue(
    AutoModerationActionType Type,
    ulong? ChannelId = null,
    int? DurationSeconds = null,
    string? CustomMessage = null
);

/// <summary>What the routes and the state judge alike about a rule (ADR 0022, § 5).</summary>
internal static class AutoModerationRules
{
    /// <summary>The most rules of the <see cref="AutoModerationRuleTriggerType.Keyword"/> type a guild holds.</summary>
    internal const int MaxKeywordRules = 6;

    /// <summary>The most rules of each other trigger type a guild holds.</summary>
    internal const int MaxRulesPerOtherType = 1;

    /// <summary>The largest <c>allow_list</c> of any trigger type, that of the keyword presets.</summary>
    internal const int MaxPresetAllowList = 1000;

    /// <summary>The largest <c>allow_list</c> of a keyword or member profile rule.</summary>
    internal const int MaxKeywordAllowList = 100;

    /// <summary>The most rules of a trigger type a guild holds.</summary>
    internal static int MaxRulesOf(AutoModerationRuleTriggerType type) =>
        type == AutoModerationRuleTriggerType.Keyword ? MaxKeywordRules : MaxRulesPerOtherType;

    /// <summary>The bound of <c>allow_list</c> for a trigger type.</summary>
    internal static int MaxAllowListOf(AutoModerationRuleTriggerType type) =>
        type == AutoModerationRuleTriggerType.KeywordPreset ? MaxPresetAllowList : MaxKeywordAllowList;

    /// <summary>Whether a trigger type goes with an event type: the member profile rules, and only they, watch member updates.</summary>
    internal static bool Goes(AutoModerationRuleTriggerType trigger, AutoModerationRuleEventType eventType) =>
        (trigger == AutoModerationRuleTriggerType.UserProfile) == (eventType == AutoModerationRuleEventType.UserUpdate);

    /// <summary>Whether the rules of a trigger type may time a member out.</summary>
    internal static bool AllowsTimeout(AutoModerationRuleTriggerType type) =>
        type is AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.MentionSpam;

    /// <summary>The metadata a rule of a trigger type keeps: the keys of another type are dropped.</summary>
    internal static AutoModerationTriggerMetadata MetadataOf(AutoModerationRuleTriggerType type, AutoModerationTriggerMetadata sent)
    {
        var empty = AutoModerationTriggerMetadata.Empty;
        return type switch
        {
            AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.UserProfile => empty with
            {
                KeywordFilter = sent.KeywordFilter,
                RegexPatterns = sent.RegexPatterns,
                AllowList = sent.AllowList,
            },
            AutoModerationRuleTriggerType.KeywordPreset => empty with { Presets = sent.Presets, AllowList = sent.AllowList },
            AutoModerationRuleTriggerType.MentionSpam => empty with
            {
                MentionTotalLimit = sent.MentionTotalLimit,
                MentionRaidProtectionEnabled = sent.MentionRaidProtectionEnabled,
            },
            _ => empty,
        };
    }
}

/// <summary>An auto moderation rule of a guild (ADR 0022, § 5). Its trigger type never changes.</summary>
internal sealed class AutoModerationRuleEntity(ulong id, ulong guildId, ulong creatorId, AutoModerationRuleTriggerType triggerType)
{
    internal ulong Id { get; } = id;
    internal ulong GuildId { get; } = guildId;
    internal ulong CreatorId { get; } = creatorId;
    internal AutoModerationRuleTriggerType TriggerType { get; } = triggerType;
    internal required string Name { get; set; }
    internal required AutoModerationRuleEventType EventType { get; set; }
    internal required AutoModerationTriggerMetadata TriggerMetadata { get; set; }
    internal required EquatableArray<AutoModerationActionValue> Actions { get; set; }
    internal required bool Enabled { get; set; }

    // Kept as sent: nothing looks them up, and nothing removes one whose role or channel is deleted.
    internal required EquatableArray<ulong> ExemptRoles { get; set; }
    internal required EquatableArray<ulong> ExemptChannels { get; set; }
}

/// <summary>A detached auto moderation rule.</summary>
internal sealed record AutoModerationRuleSnapshot(
    ulong Id,
    ulong GuildId,
    ulong CreatorId,
    string Name,
    AutoModerationRuleEventType EventType,
    AutoModerationRuleTriggerType TriggerType,
    AutoModerationTriggerMetadata TriggerMetadata,
    EquatableArray<AutoModerationActionValue> Actions,
    bool Enabled,
    EquatableArray<ulong> ExemptRoles,
    EquatableArray<ulong> ExemptChannels
);

/// <summary>A rule was created (the Gateway will turn it into <c>AUTO_MODERATION_RULE_CREATE</c>, M4-REST-07E).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Rule">The rule.</param>
internal sealed record AutoModerationRuleCreated(long Number, ulong GuildId, AutoModerationRuleSnapshot Rule) : StateChange(Number);

/// <summary>
/// A rule was modified (<c>AUTO_MODERATION_RULE_UPDATE</c>, M4-REST-07E). Every accepted modification publishes one, even without a change.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Rule">The rule after the change.</param>
internal sealed record AutoModerationRuleUpdated(long Number, ulong GuildId, AutoModerationRuleSnapshot Rule) : StateChange(Number);

/// <summary>A rule was deleted (<c>AUTO_MODERATION_RULE_DELETE</c>, M4-REST-07E).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Rule">The rule as it was.</param>
internal sealed record AutoModerationRuleDeleted(long Number, ulong GuildId, AutoModerationRuleSnapshot Rule) : StateChange(Number);

/// <summary>An action of a triggered rule ran (<c>AUTO_MODERATION_ACTION_EXECUTION</c>, M4-REST-07E): one fact per action that runs.</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Action">The action.</param>
/// <param name="RuleId">The rule.</param>
/// <param name="RuleTriggerType">The trigger type of the rule.</param>
/// <param name="UserId">The member whose content triggered the rule.</param>
/// <param name="ChannelId">The channel the content was written in, the thread itself for a thread.</param>
/// <param name="MessageId">The message, or <see langword="null"/> when the rule blocked it.</param>
/// <param name="AlertSystemMessageId">The alert message of this action, for <see cref="AutoModerationActionType.SendAlertMessage"/>.</param>
/// <param name="Content">The content, whatever the intents: the dispatch decides who reads it.</param>
/// <param name="MatchedKeyword">The word of the rule the test says matched, or <see langword="null"/>.</param>
/// <param name="MatchedContent">The part of the content the test says matched, or <see langword="null"/>.</param>
internal sealed record AutoModerationActionExecuted(
    long Number,
    ulong GuildId,
    AutoModerationActionValue Action,
    ulong RuleId,
    AutoModerationRuleTriggerType RuleTriggerType,
    ulong UserId,
    ulong ChannelId,
    ulong? MessageId,
    ulong? AlertSystemMessageId,
    string Content,
    string? MatchedKeyword,
    string? MatchedContent
) : StateChange(Number);

/// <summary>A request to create a rule, its form already judged.</summary>
internal sealed record AutoModerationRuleInput(
    string Name,
    AutoModerationRuleEventType EventType,
    AutoModerationRuleTriggerType TriggerType,
    EquatableArray<AutoModerationActionValue> Actions
)
{
    /// <summary>Gets the metadata as sent; the keys of another trigger type are dropped by the state.</summary>
    internal AutoModerationTriggerMetadata TriggerMetadata { get; init; } = AutoModerationTriggerMetadata.Empty;

    /// <summary>Gets whether the rule is enabled.</summary>
    internal bool Enabled { get; init; }

    /// <summary>Gets the exempt roles.</summary>
    internal EquatableArray<ulong> ExemptRoles { get; init; }

    /// <summary>Gets the exempt channels.</summary>
    internal EquatableArray<ulong> ExemptChannels { get; init; }

    /// <summary>Gets the creator; seed only, the guild owner when <see langword="null"/>.</summary>
    internal ulong? CreatorId { get; init; }

    /// <summary>Gets an explicit ID; seed only.</summary>
    internal ulong? Id { get; init; }
}

/// <summary>A request to modify a rule: what is <see langword="null"/> does not change.</summary>
internal sealed record AutoModerationRuleUpdate
{
    internal string? Name { get; init; }
    internal AutoModerationRuleEventType? EventType { get; init; }

    /// <summary>Gets the metadata that replaces that of the rule.</summary>
    internal AutoModerationTriggerMetadata? TriggerMetadata { get; init; }

    internal EquatableArray<AutoModerationActionValue>? Actions { get; init; }
    internal bool? Enabled { get; init; }
    internal EquatableArray<ulong>? ExemptRoles { get; init; }
    internal EquatableArray<ulong>? ExemptChannels { get; init; }
}

/// <summary>A member writes something that triggers a rule, as the test says (ADR 0022, § 6).</summary>
internal sealed record AutoModerationTrigger(ulong RuleId, ulong AuthorId, string Content, string? MatchedKeyword, string? MatchedContent);
