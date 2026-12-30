using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.AutoModeration;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The auto moderation dispatches (<c>gateway-events.mdx</c>, « Auto Moderation »): the rules under <c>AUTO_MODERATION_CONFIGURATION</c>, the
/// actions that run under <c>AUTO_MODERATION_EXECUTION</c>. All four are sent only to a bot with <c>MANAGE_GUILD</c>: the state does not queue
/// their facts otherwise, so nothing is judged here. The message, the alert and the timeout of a triggered rule have their own facts, told in
/// the order of the state: each before the execution it goes with (hypothesis, UR-241).
/// </summary>
internal static class AutoModerationDispatches
{
    /// <summary>The event of a created rule.</summary>
    public const string RuleCreate = "AUTO_MODERATION_RULE_CREATE";

    /// <summary>The event of a modified rule.</summary>
    public const string RuleUpdate = "AUTO_MODERATION_RULE_UPDATE";

    /// <summary>The event of a deleted rule.</summary>
    public const string RuleDelete = "AUTO_MODERATION_RULE_DELETE";

    /// <summary>The event of an action that a triggered rule ran.</summary>
    public const string ActionExecution = "AUTO_MODERATION_ACTION_EXECUTION";

    /// <summary>Translates a created rule.</summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch CreateOf(AutoModerationRuleCreated created) => RuleOf(RuleCreate, created.GuildId, created.Rule);

    /// <summary>Translates a modified rule.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(AutoModerationRuleUpdated updated) => RuleOf(RuleUpdate, updated.GuildId, updated.Rule);

    /// <summary>Translates a deleted rule: the rule as it was.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch DeleteOf(AutoModerationRuleDeleted deleted) => RuleOf(RuleDelete, deleted.GuildId, deleted.Rule);

    /// <summary>
    /// Translates an action that ran. <c>content</c> and <c>matched_content</c> need <c>MESSAGE_CONTENT</c> (documented): a session without it
    /// receives two empty strings, unless the content mentions the bot, as for a message (<c>gateway.mdx</c>, « Message Content Intent »; that the
    /// exception holds for this event is to confirm, UR-241). <c>matched_keyword</c> is a word of the rule, not of the member: every session
    /// receives it.
    /// </summary>
    /// <param name="executed">The fact.</param>
    /// <param name="botId">The bot's user ID.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch ExecutionOf(AutoModerationActionExecuted executed, ulong botId)
    {
        var full = Serialize(executed, executed.Content, executed.MatchedContent);
        if (MessageContentAccess.NamesInContent(executed.Content, botId))
        {
            return new(ActionExecution, executed.GuildId, full);
        }

        var withoutContent = Serialize(executed, content: "", matchedContent: "");
        return GatewayDispatch.Shaped(ActionExecution, executed.GuildId, shape =>
            (shape.Intents & GatewayIntents.MessageContent) != 0 ? full : withoutContent
        );
    }

    private static GatewayDispatch RuleOf(string eventName, ulong guildId, AutoModerationRuleSnapshot rule) =>
        new(
            eventName,
            guildId,
            JsonSerializer.SerializeToUtf8Bytes(AutoModerationWire.ToRule(rule), FakeDiscordJsonContext.Default.AutoModerationRuleResponse)
        );

    private static ReadOnlyMemory<byte> Serialize(AutoModerationActionExecuted executed, string content, string? matchedContent)
    {
        var payload = new AutoModerationActionExecutionPayload
        {
            GuildId = DispatchJson.Id(executed.GuildId),
            Action = AutoModerationWire.ToAction(executed.Action),
            RuleId = DispatchJson.Id(executed.RuleId),
            RuleTriggerType = (int)executed.RuleTriggerType,
            UserId = DispatchJson.Id(executed.UserId),
            ChannelId = DispatchJson.Id(executed.ChannelId),
            MessageId = executed.MessageId is { } messageId ? DispatchJson.Id(messageId) : null,
            AlertSystemMessageId = executed.AlertSystemMessageId is { } alertId ? DispatchJson.Id(alertId) : null,
            Content = content,
            MatchedKeyword = executed.MatchedKeyword,
            MatchedContent = matchedContent,
        };
        return GatewayFrames.Serialize(payload, GatewayJsonContext.Default.AutoModerationActionExecutionPayload);
    }
}
