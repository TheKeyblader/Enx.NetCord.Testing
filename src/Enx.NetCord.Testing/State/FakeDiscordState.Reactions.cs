using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    /// <summary>The number of distinct emojis Discord allows on one message (<c>30010</c> beyond it).</summary>
    internal const int MaxDistinctReactions = 20;

    // What only a first reaction with an emoji takes, on top of the permission of the route (message.mdx, "Create Reaction").
    private static readonly RequiredPermissions NewReaction = RequiredPermissions.All(Permissions.AddReactions);

    // A custom emoji of another guild than the channel's; an emoji of the application never takes it (emoji.mdx).
    private static readonly RequiredPermissions ExternalEmoji = RequiredPermissions.All(Permissions.UseExternalEmojis);

    // ----- Reactions ------------------------------------------------------------------------

    /// <summary>
    /// Adds a user's reaction to a message. Idempotent like Discord's <c>PUT</c>: a user who already reacted with this emoji (of the same
    /// kind) changes nothing, commits nothing and still succeeds. A reaction that already has this emoji is joined without looking the emoji
    /// up, even one since deleted. A new one needs the custom emoji to exist in this fake
    /// (<see cref="StateFailureKind.UnknownEmoji"/>, <c>ResourceId</c> the emoji ID) and, for <see cref="StateCaller.Bot"/>, to be usable:
    /// an emoji of its application, or an available emoji of a guild it is a member of, with one of the roles the emoji is restricted
    /// to (ADR 0017, § 4). It then carries the real name and <c>animated</c> of the emoji, not the name given. In a channel of a guild the
    /// <see cref="StateCaller.Bot"/> caller needs <see cref="RoutePermissions.AddReaction"/>, judged after its access and before the
    /// message; a first reaction with the emoji also needs <c>ADD_REACTIONS</c> and, for a custom emoji of another guild,
    /// <c>USE_EXTERNAL_EMOJIS</c> (<see cref="StateFailureKind.MissingPermissions"/>, after the emoji). A new emoji on a message that
    /// already has <see cref="MaxDistinctReactions"/> is refused with <see cref="StateFailureKind.MaxReactions"/>. An archived thread takes
    /// no reaction (<see cref="StateFailureKind.ThreadArchived"/>), a locked active one does.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="emoji">The emoji, or <see langword="null"/> when what was named is none: refused after the message (UR-014).</param>
    /// <param name="userId">The reacting user, which must exist.</param>
    /// <param name="burst">Whether it is a super reaction (the REST route only creates normal ones; the seed may create both).</param>
    /// <returns><see langword="true"/> when the reaction is new, <see langword="false"/> when it already existed.</returns>
    internal StateResult<bool> AddReaction(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        ReactionEmoji? emoji,
        ulong userId,
        bool burst = false
    )
    {
        lock (_gate)
        {
            if (
                !TryGetReactionTarget(
                    caller,
                    channelId,
                    messageId,
                    emoji,
                    out var channel,
                    out var message,
                    out var named,
                    out var failure,
                    RoutePermissions.AddReaction
                )
            )
            {
                return failure;
            }

            // A locked thread that is still active takes reactions; an archived one does not.
            if (CheckThreadNotArchived(channel) is { } archived)
            {
                return archived;
            }

            if (!_users.ContainsKey(userId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, userId);
            }

            if (!MayActIn(channel, userId))
            {
                return new StateFailure(StateFailureKind.NotChannelRecipient, channel.Id);
            }

            var reaction = FindReaction(message, named);
            if (reaction is null)
            {
                EmojiEntity? custom = null;
                if (named.Id is { } emojiId)
                {
                    if (!_emojis.TryGetValue(emojiId, out custom) || (caller == StateCaller.Bot && !IsUsableByBotUnderLock(custom)))
                    {
                        return new StateFailure(StateFailureKind.UnknownEmoji, emojiId);
                    }

                    named = new ReactionEmoji(custom.Name, emojiId, custom.Animated);
                }

                if (CheckChannelPermissionsUnderLock(caller, channel, NewReaction) is { } noNewReaction)
                {
                    return noNewReaction;
                }

                if (
                    custom?.GuildId is { } owner
                    && owner != channel.GuildId
                    && CheckChannelPermissionsUnderLock(caller, channel, ExternalEmoji) is { } noExternalEmoji
                )
                {
                    return noExternalEmoji;
                }

                if (message.Reactions.Count >= MaxDistinctReactions)
                {
                    return new StateFailure(StateFailureKind.MaxReactions, message.Id);
                }

                reaction = new ReactionEntity(named);
                message.Reactions.Add(reaction);
            }

            if (!(burst ? reaction.BurstUserIds : reaction.NormalUserIds).Add(userId))
            {
                return false;
            }

            Publish(
                new ReactionAdded(
                    NextChangeNumber(),
                    channel.GuildId,
                    channel.Id,
                    message.Id,
                    message.Webhook is null ? message.AuthorId : null,
                    userId,
                    AuthorMemberOf(channel, userId),
                    reaction.Emoji,
                    burst
                )
                {
                    EmojiDeleted = IsDeletedEmojiUnderLock(reaction.Emoji),
                }
            );
            return true;
        }
    }

    /// <summary>
    /// Removes a user's reaction of one kind, normal unless <paramref name="burst"/> is set. Idempotent, as observed on Discord
    /// (UR-014): when the user has no such reaction nothing is written, nothing is committed and the operation still succeeds. The
    /// user is not looked up, so an unknown one has no reaction either (hypothesis, <c>docs/parity/errors.md</c>). Removing the
    /// reaction of another user than the bot takes <see cref="RoutePermissions.ModerateReactions"/> from the <see cref="StateCaller.Bot"/>
    /// caller, judged after its access and before the message; its own reaction takes nothing, unless it is named like any user's
    /// (<paramref name="byUserId"/>). A thread both archived and locked refuses the bot without <c>MANAGE_THREADS</c>
    /// (<see cref="StateFailureKind.ThreadLocked"/>), here and in the removal of all reactions.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="emoji">The emoji, or <see langword="null"/> when what was named is none: refused after the message (UR-014).</param>
    /// <param name="userId">The user whose reaction is removed (the bot for <c>…/@me</c>).</param>
    /// <param name="burst">Whether to remove the super reaction (the REST routes only remove normal ones; the seed may remove both).</param>
    /// <param name="byUserId">Whether the route names the user (<c>…/{user_id}</c>), the bot included, rather than <c>…/@me</c>.</param>
    /// <returns><see langword="true"/> when a reaction was removed, <see langword="false"/> when the user had none of that kind.</returns>
    internal StateResult<bool> RemoveReaction(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        ReactionEmoji? emoji,
        ulong userId,
        bool burst = false,
        bool byUserId = false
    )
    {
        lock (_gate)
        {
            var required = userId == _botId && !byUserId ? RoutePermissions.None : RoutePermissions.ModerateReactions;
            if (
                !TryGetReactionTarget(
                    caller,
                    channelId,
                    messageId,
                    emoji,
                    out var channel,
                    out var message,
                    out var named,
                    out var failure,
                    required
                )
            )
            {
                return failure;
            }

            if (CheckThreadMessagesRemovableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            var reaction = FindReaction(message, named);
            if (reaction is null || !(burst ? reaction.BurstUserIds : reaction.NormalUserIds).Remove(userId))
            {
                return false;
            }

            if (reaction.IsEmpty)
            {
                message.Reactions.Remove(reaction);
            }

            Publish(
                new ReactionRemoved(NextChangeNumber(), channel.GuildId, channel.Id, message.Id, userId, reaction.Emoji, burst)
                {
                    EmojiDeleted = IsDeletedEmojiUnderLock(reaction.Emoji),
                }
            );
            return true;
        }
    }

    /// <summary>
    /// Lists the users who reacted with an emoji, by ascending user ID. A message nobody reacted to with that emoji gives an empty list,
    /// not an error (observed on Discord, UR-014).
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="emoji">The emoji, or <see langword="null"/> when what was named is none: refused after the message (UR-014).</param>
    /// <param name="burst">Whether to list the super reactions instead of the normal ones.</param>
    /// <param name="after">The exclusive lower bound on the user ID, or <see langword="null"/>.</param>
    /// <param name="limit">The maximum number of users.</param>
    /// <returns>The users.</returns>
    internal StateResult<ImmutableArray<UserSnapshot>> ListReactionUsers(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        ReactionEmoji? emoji,
        bool burst,
        ulong? after,
        int limit
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        lock (_gate)
        {
            if (
                !TryGetReactionTarget(caller, channelId, messageId, emoji, out var channel, out var message, out var named, out var failure)
            )
            {
                // The starter message of a thread takes no reaction, so nobody reacted to it.
                return failure.Kind == StateFailureKind.CannotExecuteOnSystemMessage && IsStarterMessage(channel, messageId)
                    ? ImmutableArray<UserSnapshot>.Empty
                    : failure;
            }

            if (FindReaction(message, named) is not { } reaction)
            {
                return ImmutableArray<UserSnapshot>.Empty;
            }

            var ids = burst ? reaction.BurstUserIds : reaction.NormalUserIds;
            IEnumerable<ulong> page = after is { } lower
                ? lower == ulong.MaxValue
                    ? []
                    : ids.GetViewBetween(lower + 1, ulong.MaxValue)
                : ids;
            return page.Take(limit).Select(id => _users[id].ToSnapshot()).ToImmutableArray();
        }
    }

    /// <summary>
    /// Removes every reaction of a message. A message without reactions succeeds and commits nothing (observed on Discord,
    /// UR-014). The bot needs <see cref="RoutePermissions.ModerateReactions"/>, judged after its access and before the message.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message.</param>
    /// <returns><see langword="true"/> when reactions were removed, <see langword="false"/> when there were none.</returns>
    internal StateResult<bool> ClearReactions(StateCaller caller, ulong channelId, ulong messageId)
    {
        lock (_gate)
        {
            if (
                !TryGetMessage(
                    caller,
                    channelId,
                    messageId,
                    out var channel,
                    out var message,
                    out var failure,
                    RoutePermissions.ModerateReactions
                )
            )
            {
                return failure;
            }

            if (CheckThreadMessagesRemovableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            if (message.Reactions.Count == 0)
            {
                return false;
            }

            message.Reactions.Clear();
            Publish(new ReactionsCleared(NextChangeNumber(), channel.GuildId, channel.Id, message.Id));
            return true;
        }
    }

    /// <summary>
    /// Removes every reaction (normal and super) of one emoji from a message. When nobody reacted with it nothing is committed and the
    /// operation still succeeds, as observed on Discord (UR-014). The bot needs <see cref="RoutePermissions.ModerateReactions"/>,
    /// judged after its access and before the message.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="emoji">The emoji, or <see langword="null"/> when what was named is none: refused after the message (UR-014).</param>
    /// <returns><see langword="true"/> when reactions were removed, <see langword="false"/> when there were none with that emoji.</returns>
    internal StateResult<bool> ClearEmojiReactions(StateCaller caller, ulong channelId, ulong messageId, ReactionEmoji? emoji)
    {
        lock (_gate)
        {
            if (
                !TryGetReactionTarget(
                    caller,
                    channelId,
                    messageId,
                    emoji,
                    out var channel,
                    out var message,
                    out var named,
                    out var failure,
                    RoutePermissions.ModerateReactions
                )
            )
            {
                return failure;
            }

            if (CheckThreadMessagesRemovableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            if (FindReaction(message, named) is not { } reaction)
            {
                return false;
            }

            message.Reactions.Remove(reaction);
            Publish(new ReactionEmojiCleared(NextChangeNumber(), channel.GuildId, channel.Id, message.Id, reaction.Emoji));
            return true;
        }
    }

    // The order of the refusals of a route that names an emoji: the channel and the access, the permission of the route, the message, then
    // the emoji itself (the message before the emoji is observed on the five routes, UR-014).
    private bool TryGetReactionTarget(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        ReactionEmoji? emoji,
        out ChannelEntity channel,
        out MessageEntity message,
        out ReactionEmoji named,
        out StateFailure failure,
        RequiredPermissions required = default
    )
    {
        named = emoji.GetValueOrDefault();
        if (!TryGetMessage(caller, channelId, messageId, out channel, out message, out failure, required))
        {
            return false;
        }

        if (emoji is null)
        {
            failure = new StateFailure(StateFailureKind.UnknownEmoji, message.Id);
            return false;
        }

        return true;
    }

    private bool IsDeletedEmojiUnderLock(ReactionEmoji emoji) => emoji.Id is { } id && !_emojis.ContainsKey(id);

    private static ReactionEntity? FindReaction(MessageEntity message, ReactionEmoji emoji) =>
        message.Reactions.Find(reaction => reaction.Emoji.Equals(emoji));
}
