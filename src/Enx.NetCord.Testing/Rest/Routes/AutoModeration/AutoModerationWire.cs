using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing.Rest.Routes.AutoModeration;

/// <summary>Projects detached auto moderation rules into the Discord responses.</summary>
internal static class AutoModerationWire
{
    public static AutoModerationRuleResponse ToRule(AutoModerationRuleSnapshot rule) =>
        new()
        {
            Id = UserWire.Id(rule.Id),
            GuildId = UserWire.Id(rule.GuildId),
            CreatorId = UserWire.Id(rule.CreatorId),
            Name = rule.Name,
            EventType = (int)rule.EventType,
            TriggerType = (int)rule.TriggerType,
            TriggerMetadata = ToTriggerMetadata(rule.TriggerType, rule.TriggerMetadata),
            Actions = [.. rule.Actions.Select(ToAction)],
            Enabled = rule.Enabled,
            ExemptRoles = [.. rule.ExemptRoles.Select(UserWire.Id)],
            ExemptChannels = [.. rule.ExemptChannels.Select(UserWire.Id)],
        };

    public static AutoModerationActionResponse ToAction(AutoModerationActionValue action) =>
        new()
        {
            Type = (int)action.Type,
            Metadata = new AutoModerationActionMetadataResponse
            {
                ChannelId = action.ChannelId is { } channelId ? UserWire.Id(channelId) : null,
                DurationSeconds = action.DurationSeconds,
                CustomMessage = action.CustomMessage,
            },
        };

    // Every key of the trigger type, empty or zero without a value (AM8).
    private static AutoModerationTriggerMetadataResponse ToTriggerMetadata(
        AutoModerationRuleTriggerType type,
        AutoModerationTriggerMetadata metadata
    ) =>
        type switch
        {
            AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.UserProfile => new()
            {
                KeywordFilter = [.. metadata.KeywordFilter],
                RegexPatterns = [.. metadata.RegexPatterns],
                AllowList = [.. metadata.AllowList],
            },
            AutoModerationRuleTriggerType.KeywordPreset => new()
            {
                Presets = [.. metadata.Presets.Select(preset => (int)preset)],
                AllowList = [.. metadata.AllowList],
            },
            AutoModerationRuleTriggerType.MentionSpam => new()
            {
                MentionTotalLimit = metadata.MentionTotalLimit,
                MentionRaidProtectionEnabled = metadata.MentionRaidProtectionEnabled,
            },
            _ => new(),
        };
}
