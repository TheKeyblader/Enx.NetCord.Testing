using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The reaction dispatches (<c>gateway-events.mdx</c>, « Message Reaction Add / Remove / Remove All / Remove Emoji »), under
/// <c>GUILD_MESSAGE_REACTIONS</c> in a guild and <c>DIRECT_MESSAGE_REACTIONS</c> in a DM (<see cref="EventIntents"/>).
/// </summary>
internal static class ReactionDispatches
{
    /// <summary>The event of an added reaction.</summary>
    public const string MessageReactionAdd = "MESSAGE_REACTION_ADD";

    /// <summary>The event of a removed reaction.</summary>
    public const string MessageReactionRemove = "MESSAGE_REACTION_REMOVE";

    /// <summary>The event of every reaction removed from a message.</summary>
    public const string MessageReactionRemoveAll = "MESSAGE_REACTION_REMOVE_ALL";

    /// <summary>The event of every reaction of one emoji removed from a message.</summary>
    public const string MessageReactionRemoveEmoji = "MESSAGE_REACTION_REMOVE_EMOJI";

    /// <summary>
    /// Translates an added reaction: <c>member</c> (with its user) in a guild, <c>message_author_id</c> unless an incoming webhook sent the
    /// message (hypothesis, UR-187), and <c>burst_colors</c> for a super reaction only (absent from a normal one: observed on 2026-12-27,
    /// UR-089), empty because the fake models no color.
    /// </summary>
    /// <param name="added">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch AddOf(ReactionAdded added)
    {
        var payload = new MessageReactionAddPayload
        {
            UserId = DispatchJson.Id(added.UserId),
            ChannelId = DispatchJson.Id(added.ChannelId),
            MessageId = DispatchJson.Id(added.MessageId),
            GuildId = DispatchJson.OptionalId(added.GuildId),
            Member = DispatchJson.FullMember(added.GuildId, added.Member, added.User),
            Emoji = Emoji(added.Emoji, added.EmojiDeleted),
            MessageAuthorId = DispatchJson.OptionalId(added.MessageAuthorId),
            Burst = added.Burst,
            BurstColors = added.Burst ? [] : null,
            Type = added.Burst ? 1 : 0,
        };
        return new(
            MessageReactionAdd,
            added.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.MessageReactionAddPayload)
        );
    }

    /// <summary>Translates a removed reaction.</summary>
    /// <param name="removed">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch RemoveOf(ReactionRemoved removed)
    {
        var payload = new MessageReactionRemovePayload
        {
            UserId = DispatchJson.Id(removed.UserId),
            ChannelId = DispatchJson.Id(removed.ChannelId),
            MessageId = DispatchJson.Id(removed.MessageId),
            GuildId = DispatchJson.OptionalId(removed.GuildId),
            Emoji = Emoji(removed.Emoji, removed.EmojiDeleted),
            Burst = removed.Burst,
            Type = removed.Burst ? 1 : 0,
        };
        return new(
            MessageReactionRemove,
            removed.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.MessageReactionRemovePayload)
        );
    }

    /// <summary>Translates every reaction removed from a message.</summary>
    /// <param name="cleared">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch RemoveAllOf(ReactionsCleared cleared)
    {
        var payload = new MessageReactionRemoveAllPayload
        {
            ChannelId = DispatchJson.Id(cleared.ChannelId),
            MessageId = DispatchJson.Id(cleared.MessageId),
            GuildId = DispatchJson.OptionalId(cleared.GuildId),
        };
        return new(
            MessageReactionRemoveAll,
            cleared.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.MessageReactionRemoveAllPayload)
        );
    }

    /// <summary>Translates every reaction of one emoji removed from a message.</summary>
    /// <param name="cleared">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch RemoveEmojiOf(ReactionEmojiCleared cleared)
    {
        var payload = new MessageReactionRemoveEmojiPayload
        {
            ChannelId = DispatchJson.Id(cleared.ChannelId),
            GuildId = DispatchJson.OptionalId(cleared.GuildId),
            MessageId = DispatchJson.Id(cleared.MessageId),
            Emoji = Emoji(cleared.Emoji),
        };
        return new(
            MessageReactionRemoveEmoji,
            cleared.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.MessageReactionRemoveEmojiPayload)
        );
    }

    // The facts carry the emoji the reaction stored when it was created, not the one a route named: its real name and animated. The name of a
    // deleted custom emoji « may be null » in _ADD and _REMOVE (emoji.mdx, « Custom Emoji Examples »): always null here, while animated stays
    // (hypothesis, UR-077). The docs do not say so of _REMOVE_EMOJI, which keeps the name.
    private static PartialEmojiPayload Emoji(ReactionEmoji emoji, bool deleted = false) =>
        new()
        {
            Id = DispatchJson.OptionalId(emoji.Id),
            Name = deleted ? null : emoji.Name,
            Animated = emoji.Animated,
        };
}
