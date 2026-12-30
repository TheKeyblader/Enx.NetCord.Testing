using System.Globalization;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// What an app without the privileged <c>MESSAGE_CONTENT</c> intent sees of a message: <c>content</c>, <c>embeds</c>, <c>attachments</c> and
/// <c>components</c> empty, <c>poll</c> omitted (<c>message.mdx</c>, « Message Object »), except where <c>gateway.mdx</c>, « Message Content
/// Intent », exempts the message (<see cref="CanRead"/>). A pure function of the detached message and the bot's ID, so that every path that
/// shows a message applies one rule: the Gateway dispatches by session, the REST responses (and the forwards) by application.
/// </summary>
internal static class MessageContentAccess
{
    /// <summary>
    /// Hides what an app without the intent does not receive. The replied-to message is judged on its own (its author, its mentions), except the
    /// target of a message command shown by the response to that command, which stays readable; the snapshot of a forward has neither author nor
    /// mention rule of its own and follows the message that carries it. Everything else (author, mentions, flags, references…) stays.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="botId">The bot's user ID.</param>
    /// <returns>The message without its hidden fields, or the same instance when the app may read all of it.</returns>
    public static MessageSnapshot WithoutIntent(MessageSnapshot message, ulong botId)
    {
        ArgumentNullException.ThrowIfNull(message);

        var visible = CanRead(message, botId) ? message : Hide(message);
        if (message.ReferencedMessage is { } referenced && message.Interaction?.Metadata.TargetMessageId != referenced.Id)
        {
            var visibleReferenced = WithoutIntent(referenced, botId);
            if (!ReferenceEquals(visibleReferenced, referenced))
            {
                visible = visible with { ReferencedMessage = visibleReferenced };
            }
        }

        return visible;
    }

    /// <summary>
    /// Tells whether an app without the intent reads the content of a message: one it sent (itself or through a webhook it owns, hypothesis,
    /// UR-187), one of a DM, or one that mentions it. A reply that
    /// pings the bot mentions it, but not a reply to an interaction response (<c>you-might-not-need-a-privileged-intent.mdx</c>), a fact the
    /// message keeps when that response is deleted (<see cref="MessageSnapshot.RepliesToInteractionResponse"/>). Not documented, to confirm
    /// (UR-128): a group DM counts as a DM (hypothesis); a reply to an interaction response is readable again when its content names the bot
    /// itself (hypothesis); a role mention or <c>@everyone</c> is not a mention of the app (hypothesis). The absence of a guild also covers a
    /// private channel the bot is not part of, although the docs speak of DMs with the app: no path that applies this rule reaches another
    /// user's message there today.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="botId">The bot's user ID.</param>
    /// <returns><see langword="true"/> when the content is readable without the intent.</returns>
    public static bool CanRead(MessageSnapshot message, ulong botId)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.GuildId is null
            || IsAuthoredBy(message, botId)
            || (message.MentionUserIds.Contains(botId) && (!message.RepliesToInteractionResponse || NamesInContent(message, botId)));
    }

    /// <summary>Tells whether the app sent a message: the bot itself, or a webhook its application owns.</summary>
    /// <param name="message">The message.</param>
    /// <param name="botId">The bot's user ID, which is also the application's.</param>
    /// <returns><see langword="true"/> for a message of the app.</returns>
    public static bool IsAuthoredBy(MessageSnapshot message, ulong botId)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.AuthorId == botId || message.Webhook?.ApplicationId == botId;
    }

    // The text of a message is its content, or the content of its text displays when it is Components V2.
    private static bool NamesInContent(MessageSnapshot message, ulong botId)
    {
        var texts =
            (message.Flags & MessageComponents.ComponentsV2Flag) != 0
                ? MessageComponents.TextDisplayContents(message.Components)
                : [message.Content];
        return texts.Any(text => NamesInContent(text, botId));
    }

    /// <summary>Tells whether a text names the bot (<c>&lt;@id&gt;</c>, <c>&lt;@!id&gt;</c>), for a content that is not that of a message.</summary>
    /// <param name="text">The text.</param>
    /// <param name="botId">The bot's user ID.</param>
    /// <returns><see langword="true"/> when the text mentions the bot itself.</returns>
    public static bool NamesInContent(string text, ulong botId)
    {
        ArgumentNullException.ThrowIfNull(text);
        var id = botId.ToString(CultureInfo.InvariantCulture);
        return text.Contains($"<@{id}>", StringComparison.Ordinal) || text.Contains($"<@!{id}>", StringComparison.Ordinal);
    }

    private static MessageSnapshot Hide(MessageSnapshot message) =>
        message with
        {
            Content = string.Empty,
            Embeds = [],
            Attachments = [],
            Components = MessageComponents.Empty,
            Poll = null,
            Forwarded = message.Forwarded is { } forwarded
                ? forwarded with
                {
                    Content = string.Empty,
                    Embeds = [],
                    Attachments = [],
                    Components = MessageComponents.Empty,
                }
                : null,
        };
}
