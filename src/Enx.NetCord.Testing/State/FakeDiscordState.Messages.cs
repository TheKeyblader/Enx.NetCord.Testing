using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetCord;

namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    /// <summary>The oldest a message may be to be bulk deleted: Discord refuses messages older than two weeks.</summary>
    internal static readonly TimeSpan BulkDeleteMaxAge = TimeSpan.FromDays(14);

    /// <summary>The most stickers a message takes (<c>message.mdx</c>, Create Message), shared by the route and the seed.</summary>
    internal const int MaxMessageStickers = 3;

    private const int CrosspostedFlag = 1 << 0;

    /// <summary><c>IS_CROSSPOST</c>: the message is the copy a follower webhook received. Only the state sets it.</summary>
    internal const int IsCrosspostFlag = 1 << 1;

    private const int SuppressEmbedsFlag = 1 << 2;
    private const int VoiceMessageFlag = 1 << 13;

    private const int ChannelFollowAddMessageType = 12;
    private const int ReplyMessageType = 19;

    /// <summary>The <c>message_reference.type</c> of a forward (<c>FORWARD</c>); <c>0</c> is a reply.</summary>
    internal const int ForwardReferenceType = 1;

    // HAS_SNAPSHOT: the message is a forward and carries a message snapshot. Only the state sets it.
    private const int HasSnapshotFlag = 1 << 14;

    /// <summary>
    /// Whether a message of this type may be deleted. The types the docs mark <c>Deletable = false</c> in the "Message Types" table
    /// (<c>discord-api-docs</c>, <c>developers/resources/message.mdx</c> lines 82-120: <c>RECIPIENT_ADD</c> 1, <c>RECIPIENT_REMOVE</c> 2,
    /// <c>CALL</c> 3, <c>CHANNEL_NAME_CHANGE</c> 4, <c>CHANNEL_ICON_CHANGE</c> 5, <c>THREAD_STARTER_MESSAGE</c> 21) are refused; every other
    /// type, including <c>CHANNEL_PINNED_MESSAGE</c> 6, is deletable. <c>AUTO_MODERATION_ACTION</c> 24 is <c>true*</c> (line 122: needs
    /// <c>MANAGE_MESSAGES</c>), which the deletion of another author's message requires anyway.
    /// </summary>
    internal static bool IsDeletableMessageType(int type) => type is not (1 or 2 or 3 or 4 or 5 or 21);

    private static readonly TimeSpan NonceWindow = TimeSpan.FromMinutes(5);

    // enforce_nonce: the message created by an author with a nonce, for the "past few minutes" window.
    private readonly Dictionary<(ulong AuthorId, string Nonce), (ulong MessageId, DateTimeOffset At)> _nonces = [];

    [GeneratedRegex(@"<@!?(?<user>\d+)>|<@&(?<role>\d+)>|(?<everyone>@everyone|@here)", RegexOptions.CultureInvariant)]
    private static partial Regex MentionPattern();

    [GeneratedRegex(@"<#(?<channel>\d+)>", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelMentionPattern();

    // ----- Messages -------------------------------------------------------------------------

    /// <summary>
    /// Whether a message of this type is one a user or an application wrote (default, reply, chat input and context menu responses), as
    /// opposed to a system message.
    /// </summary>
    private static bool IsUserMessageType(int type) => type is 0 or ReplyMessageType or 20 or 23;

    /// <summary>
    /// Creates a message. The mentions are built from its text (<see cref="MentionTextsOf"/>) and <see cref="CreateMessageInput.AllowedMentions"/>; a
    /// <see cref="CreateMessageInput.Reference"/> makes it a reply (type <c>19</c>) when the target is in the same channel, and fails with
    /// <see cref="StateFailureKind.UnknownMessageReference"/> when it is not and the reply must fail; a system message cannot be replied to
    /// (<see cref="StateFailureKind.CannotReplyToSystemMessage"/>). <see cref="CreateMessageInput.StickerIds"/> are judged after the reference
    /// (<see cref="StateFailureKind.InvalidStickerSent"/>, see <c>ResolveMessageStickers</c>). With
    /// <see cref="CreateMessageInput.EnforceNonce"/>, a message the same author created with the same nonce in the last five minutes
    /// is returned and nothing is committed. A message created with <see cref="CreateMessageInput.Pinned"/> gets a pin time (the rule of
    /// <c>NextPinTime</c>), sets the channel's <c>last_pin_timestamp</c> and commits a <see cref="MessageCreated"/> then a
    /// <see cref="ChannelPinsUpdated"/>, with no system message; the 250-pin limit applies (<see cref="StateFailureKind.MaxPins"/>).
    /// <see cref="CreateMessageInput.Components"/> are stored as given, their media completed (the route and the seed send them normalized);
    /// a message created without any (the input's <see langword="null"/>) stores <c>[]</c>: no message has unknown components.
    /// <para>
    /// Permissions of the <see cref="StateCaller.Bot"/> caller in a guild (ADR 0019, § 2), each refusal writing nothing:
    /// <c>SEND_MESSAGES</c> right after the channel access, and what the body carries (<see cref="ContentPermissions"/>) after the author
    /// (<see cref="StateFailureKind.MissingPermissions"/>), then <c>SEND_VOICE_MESSAGES</c> for a voice message
    /// (<see cref="StateFailureKind.CannotSendVoiceMessages"/>); <c>READ_MESSAGE_HISTORY</c> for a reply, once the replied-to message is found
    /// (<see cref="StateFailureKind.CannotReplyWithoutReadingHistory"/>). Without <c>SEND_TTS_MESSAGES</c> the message is created with
    /// <c>tts</c> false, and without <c>MENTION_EVERYONE</c> its mentions are filtered: neither is a refusal.
    /// </para>
    /// <para>
    /// In the DM with a user who does not accept its direct messages (<see cref="SetAcceptsDirectMessages"/>), the
    /// <see cref="StateCaller.Bot"/> caller is refused (<see cref="StateFailureKind.CannotSendMessagesToUser"/>, the resource being that
    /// user), after the channel access, the channel type and the author, and before the nonce and the reference; nothing is written.
    /// </para>
    /// <para>
    /// In a thread, a locked one refuses the <see cref="StateCaller.Bot"/> caller without <c>MANAGE_THREADS</c>
    /// (<see cref="StateFailureKind.ThreadLocked"/>), and a message reopens an archived one, with a <see cref="ThreadUpdated"/> before the
    /// arrival of its author and the message (ADR 0020, § 5).
    /// </para>
    /// </summary>
    internal StateResult<MessageSnapshot> CreateMessage(StateCaller caller, CreateMessageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Content);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var access = ResolveOperationChannelUnderLock(caller, input.ChannelId, ref instant);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.SendMessage) is { } cannotSend)
            {
                return cannotSend;
            }

            // An archived thread is unarchived by the message below, unless it is also locked for the caller.
            if (CheckThreadNotLockedUnderLock(caller, channel) is { } locked)
            {
                return locked;
            }

            if (!ChannelTraits.Of(channel.Kind).IsMessageable)
            {
                // A category has no chat and a forum or media channel takes posts, which are threads: 50008 for the three, whoever asks, seed
                // included. Observed for the category and the forum (UR-011, steps 9.e and 9.f); the media channel is treated as the forum (UR-108).
                return new StateFailure(StateFailureKind.CannotSendInNonTextChannel, channel.Id);
            }

            if (!_users.TryGetValue(input.AuthorId, out var author))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.AuthorId);
            }

            if (!MayActIn(channel, author.Id))
            {
                return new StateFailure(StateFailureKind.NotChannelRecipient, channel.Id);
            }

            // The user who refuses the bot's direct messages: judged at each send, on the value of the moment, before the nonce and
            // the reference. Only this operation: an interaction's messages are written through its token (ADR 0004, amendment 04S).
            if (
                caller == StateCaller.Bot
                && IsBotDm(channel)
                && channel.RecipientIds is [var recipientId]
                && _users[recipientId].RefusesBotDirectMessages
            )
            {
                return new StateFailure(StateFailureKind.CannotSendMessagesToUser, recipientId);
            }

            var required = ContentPermissions(
                embeds: input.Embeds is { Count: > 0 },
                files: input.Attachments is { Count: > 0 },
                poll: input.Poll is not null
            );
            if (CheckChannelPermissionsUnderLock(caller, channel, required) is { } cannotSendContent)
            {
                return cannotSendContent;
            }

            // After the other contents: a voice message without ATTACH_FILES either is a plain 50013 (hypothesis).
            if (
                (input.Flags & VoiceMessageFlag) != 0
                && CheckChannelPermissionsUnderLock(caller, channel, SendVoiceMessagesPermission) is not null
            )
            {
                return new StateFailure(StateFailureKind.CannotSendVoiceMessages, channel.Id);
            }

            var now = instant ?? ReadClock();
            if (
                input is { EnforceNonce: true, Nonce: { } nonce }
                && _nonces.TryGetValue((author.Id, nonce), out var prior)
                && now - prior.At <= NonceWindow
                && _messages.TryGetValue(prior.MessageId, out var duplicate)
            )
            {
                // The nonce is per author, not per channel: the duplicate may live in another channel (or a DM). Discord gives it back
                // with the nonce as sent this time, so 456 then "456" answers "456" (observed, UR-129); the stored one does not change.
                return Snapshot(
                    duplicate,
                    _channels.TryGetValue(duplicate.ChannelId, out var duplicateChannel) ? duplicateChannel.GuildId : null
                ) with
                {
                    Nonce = input.Nonce,
                    NumericNonce = input.NumericNonce,
                };
            }

            MessageEntity? referenced = null;
            MessageReferenceValue? reference = null;
            ForwardedMessageValue? forwarded = null;
            if (input.Reference is { Type: ForwardReferenceType } forward)
            {
                var forwardResult = ResolveForward(caller, forward, now);
                if (!forwardResult.TryGetValue(out var copy))
                {
                    return forwardResult.Failure;
                }

                (reference, forwarded) = copy;
            }
            else if (input.Reference is { } requested)
            {
                var sameChannel = requested.ChannelId is null || requested.ChannelId == channel.Id;
                if (sameChannel && _messages.TryGetValue(requested.MessageId, out referenced) && referenced.ChannelId == channel.Id)
                {
                    // The target exists: fail_if_not_exists does not apply (hypothesis). A reference dropped below makes no reply and
                    // needs no permission.
                    if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ReadHistory) is not null)
                    {
                        return new StateFailure(StateFailureKind.CannotReplyWithoutReadingHistory, referenced.Id);
                    }

                    if (!IsUserMessageType(referenced.Type))
                    {
                        return new StateFailure(StateFailureKind.CannotReplyToSystemMessage, referenced.Id);
                    }

                    reference = new MessageReferenceValue(referenced.Id, channel.Id, channel.GuildId);
                }
                else if (sameChannel && IsStarterMessage(channel, requested.MessageId))
                {
                    return new StateFailure(StateFailureKind.CannotReplyToSystemMessage, requested.MessageId);
                }
                else if (requested.FailIfNotExists)
                {
                    return new StateFailure(StateFailureKind.UnknownMessageReference, requested.MessageId);
                }
                else
                {
                    referenced = null;
                }
            }

            var stickerResult = ResolveMessageStickers(channel, input.StickerIds, caller == StateCaller.Bot || author.Id == _botId);
            if (!stickerResult.TryGetValue(out var stickers))
            {
                return stickerResult.Failure;
            }

            if (input.Pinned && CountPins(channel.Id) >= MaxPinsPerChannel)
            {
                // A seeded message cannot exceed the limit either, whoever asks.
                return new StateFailure(StateFailureKind.MaxPins, channel.Id);
            }

            var id = ResolveNewId(input.Id, now);
            _assigned.Add(id);
            var message = BuildMessageUnderLock(
                caller,
                id,
                channel,
                permissionChannel: channel,
                input,
                new MessageLinks(referenced, reference, forwarded, stickers),
                now
            );
            if (input is { EnforceNonce: true, Nonce: { } enforcedNonce })
            {
                _nonces[(author.Id, enforcedNonce)] = (id, now);
            }

            return SendMessageUnderLock(channel, message, author, now);
        }
    }

    // Stores a message a user sends, with what sending it does to its channel (an archived thread reopens, its author joins it), and
    // announces it. Call only under the lock, once nothing can refuse it any more.
    private MessageSnapshot SendMessageUnderLock(ChannelEntity channel, MessageEntity message, UserEntity author, DateTimeOffset now)
    {
        UnarchiveForNewMessageUnderLock(channel, now);
        if (message.PinnedAt is { } pinnedAt)
        {
            channel.LastPinTimestamp = pinnedAt;
        }

        JoinAsAuthorUnderLock(channel, author.Id, now);
        StoreMessageUnderLock(channel, message, now);
        var snapshot = Snapshot(message, channel.GuildId);
        Publish(new MessageCreated(NextChangeNumber(), snapshot, author.ToSnapshot(), AuthorMemberOf(channel, author.Id)));
        if (message.PinnedAt is { } createdPinnedAt)
        {
            // A message created pinned changes last_pin_timestamp: the cached channel of a client would be stale without this
            // (M1-REST-05C). No MessageEdited: the message never existed unpinned.
            Publish(new ChannelPinsUpdated(NextChangeNumber(), channel.GuildId, channel.Id, createdPinnedAt));
        }

        return snapshot;
    }

    // What a new message points to, resolved and judged by the operation that creates it.
    private readonly record struct MessageLinks(
        MessageEntity? Referenced,
        MessageReferenceValue? Reference,
        ForwardedMessageValue? Forwarded,
        ImmutableArray<MessageStickerValue> Stickers
    );

    // Builds a new message of a channel once nothing can refuse it any more: it allocates the IDs of the attachments, of the media of the
    // components and of the poll, and writes nothing else. `permissionChannel` is where the permissions of the bot for tts, mentions and
    // external emojis are read: the channel itself, or the forum of a post that is not stored yet. Call only under the lock.
    private MessageEntity BuildMessageUnderLock(
        StateCaller caller,
        ulong id,
        ChannelEntity channel,
        ChannelEntity permissionChannel,
        CreateMessageInput input,
        MessageLinks links,
        DateTimeOffset now
    )
    {
        var (referenced, reference, forwarded, stickers) = links;
        var attachments = AllocateAttachments(input.Attachments, now);

        var type = reference is { Type: 0 } && input.Type == 0 ? ReplyMessageType : input.Type;
        // A webhook is no user: a reply to its message pings nobody (hypothesis, UR-187).
        var repliedAuthorId = type == ReplyMessageType && referenced?.Webhook is null ? referenced?.AuthorId : null;
        var message = new MessageEntity(id, channel.Id, input.AuthorId, NextOrdinal())
        {
            Content = input.Content,
            Tts = input.Tts && CheckChannelPermissionsUnderLock(caller, permissionChannel, SendTtsPermission) is null,
            PinnedAt = input.Pinned ? NextPinTime(channel, now) : null,
            Type = type,
            RepliedAuthorId = repliedAuthorId,
            PingsRepliedAuthor = repliedAuthorId is not null && (input.AllowedMentions is null || input.AllowedMentions.RepliedUser),
            Flags = forwarded is null ? input.Flags : input.Flags | HasSnapshotFlag,
            Reference = reference,

            // Only an interaction of the bot creates a message with an Interaction value. A forward leaves `referenced` null.
            RepliesToInteractionResponse = referenced?.Interaction is not null,
            Forwarded = forwarded,
            Stickers = stickers,
            Nonce = input.Nonce,
            NumericNonce = input.NumericNonce,
            Components = CompleteComponents(input.Components, channel.Id, attachments, now) ?? MessageComponents.Empty,
            Poll = input.Poll is { } poll ? CreatePoll(poll, now) : null,
        };
        if (input.Embeds is not null)
        {
            message.Embeds.AddRange(AttachmentLinks.Rewrite(input.Embeds, channel.Id, attachments));
        }

        message.Attachments.AddRange(attachments);
        ApplyMentions(
            message,
            channel.GuildId,
            input.AllowedMentions,
            referenced?.Webhook is null ? referenced?.AuthorId : null,
            ChannelWritePermissionsUnderLock(caller, permissionChannel)
        );
        return message;
    }

    // Stores a new message in its channel: its index, the last message ID, its poll and, for a thread, the activity. Call only under the lock.
    private void StoreMessageUnderLock(ChannelEntity channel, MessageEntity message, DateTimeOffset now)
    {
        IndexMessageUnderLock(channel, message);
        TrackPollUnderLock(message);
        channel.Thread?.LastActivityAt = now;
    }

    // A message of the fake and of its channel, and nothing that a user writing it would add. Call only under the lock.
    private void IndexMessageUnderLock(ChannelEntity channel, MessageEntity message)
    {
        _messages.Add(message.Id, message);
        channel.MessageIds.Add(message.Id);
        if (channel.LastMessageId is not { } lastId || message.Id > lastId)
        {
            channel.LastMessageId = message.Id;
        }
    }

    /// <summary>
    /// Projects a message as the application reads it over REST (<see cref="MessageContentAccess"/>): unchanged when the application has the
    /// <c>MESSAGE_CONTENT</c> intent, without the protected fields it may not read otherwise. The state itself is never changed.
    /// </summary>
    /// <param name="message">A detached message.</param>
    /// <returns>What the application receives.</returns>
    internal MessageSnapshot AsReadByApplication(MessageSnapshot message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_messageContentIntent)
        {
            return message;
        }

        lock (_gate)
        {
            return MessageContentAccess.WithoutIntent(message, _botId ?? 0);
        }
    }

    /// <summary>
    /// Resolves the source of a forward, under the lock: the source channel (<see cref="StateFailureKind.UnknownChannel"/> or
    /// <see cref="StateFailureKind.MissingAccess"/> as for any channel), then the message in it (<see cref="StateFailureKind.UnknownMessageReference"/>,
    /// whatever <c>fail_if_not_exists</c>: a forward without a message would be empty), then its type. Only a basic message is forwarded
    /// (<c>message.mdx</c>: types <c>0</c>, <c>19</c>, <c>20</c> and <c>23</c>, no poll); another is refused with
    /// <see cref="StateFailureKind.CannotExecuteOnSystemMessage"/> (hypothesis). Last, the bot without the <c>MESSAGE_CONTENT</c> intent only
    /// forwards a message it can read (<see cref="StateFailureKind.CannotForwardUnreadableMessage"/>; the order is a hypothesis). The copy is the
    /// minimal subset of fields of a snapshot; a forward that is itself forwarded copies its own fields only (the nesting depth is 1).
    /// </summary>
    private StateResult<(MessageReferenceValue Reference, ForwardedMessageValue Snapshot)> ResolveForward(
        StateCaller caller,
        MessageReferenceInput request,
        DateTimeOffset now
    )
    {
        // The instant of the creation: a later reading could end a poll and allocate an ID the new message could not follow.
        DateTimeOffset? instant = now;
        var access = ResolveOperationChannelUnderLock(caller, request.ChannelId ?? 0, ref instant);
        if (!access.TryGetValue(out var source))
        {
            return access.Failure;
        }

        if (!_messages.TryGetValue(request.MessageId, out var original) || original.ChannelId != source.Id)
        {
            var kind = IsStarterMessage(source, request.MessageId)
                ? StateFailureKind.CannotExecuteOnSystemMessage
                : StateFailureKind.UnknownMessageReference;
            return new StateFailure(kind, request.MessageId);
        }

        if (!IsUserMessageType(original.Type) || original.Poll is not null)
        {
            return new StateFailure(StateFailureKind.CannotExecuteOnSystemMessage, original.Id);
        }

        if (
            caller == StateCaller.Bot
            && !_messageContentIntent
            && !MessageContentAccess.CanRead(Snapshot(original, source.GuildId), _botId ?? 0)
        )
        {
            return new StateFailure(StateFailureKind.CannotForwardUnreadableMessage, original.Id);
        }

        return (
            new MessageReferenceValue(original.Id, source.Id, source.GuildId, ForwardReferenceType),
            new ForwardedMessageValue(
                original.Type,
                original.Content,
                [.. original.Embeds],
                [.. original.Attachments],
                Snowflake.CreatedAt(original.Id),
                original.EditedTimestamp,
                // A snapshot has no thread of its own, so HAS_THREAD does not follow (hypothesis).
                original.Flags & ~(HasSnapshotFlag | HasThreadFlag),
                [.. original.MentionUserIds.Where(_users.ContainsKey).Select(id => _users[id].ToSnapshot())],
                [.. original.MentionRoleIds],
                original.Components,
                original.Stickers,
                original.AttachmentSourceChannelId ?? source.Id
            )
        );
    }

    /// <summary>
    /// Resolves the <c>sticker_ids</c> of a message being created, under the lock, to the values the message keeps, in the order sent and as
    /// sent (a repeated ID stays repeated). A message takes available stickers of the fake; with <paramref name="ownGuildOnly"/> (a message of
    /// the bot), only those of the guild of its channel, so none in a private channel, which has no guild. Any other ID is
    /// <see cref="StateFailureKind.InvalidStickerSent"/>.
    /// </summary>
    private StateResult<ImmutableArray<MessageStickerValue>> ResolveMessageStickers(
        ChannelEntity channel,
        IReadOnlyList<ulong>? stickerIds,
        bool ownGuildOnly
    )
    {
        var stickers = ImmutableArray.CreateBuilder<MessageStickerValue>(stickerIds?.Count ?? 0);
        foreach (var id in stickerIds ?? [])
        {
            if (!_stickers.TryGetValue(id, out var sticker) || !sticker.Available || (ownGuildOnly && sticker.GuildId != channel.GuildId))
            {
                return new StateFailure(StateFailureKind.InvalidStickerSent, id);
            }

            stickers.Add(new MessageStickerValue(sticker.Id, sticker.Name, sticker.Format));
        }

        return stickers.ToImmutable();
    }

    // The poll a message is created with: the answer IDs start at 1 and go up (poll.mdx), the expiry is the creation instant plus the duration.
    private static PollValue CreatePoll(PollInput poll, DateTimeOffset now) =>
        new(
            poll.Question,
            [.. poll.Answers.Select((answer, index) => new PollAnswerValue(index + 1, answer.Text, answer.Emoji))],
            now.AddHours(poll.DurationHours),
            poll.AllowMultiselect,
            poll.LayoutType
        );

    /// <summary>
    /// Looks a message up without any access control: for tests, seed and inspection, never for a handler of <c>Rest/</c>. A pure read: it
    /// runs no deadline pass.
    /// </summary>
    internal MessageSnapshot? FindMessage(ulong channelId, ulong messageId)
    {
        lock (_gate)
        {
            return _messages.TryGetValue(messageId, out var message) && message.ChannelId == channelId
                ? Snapshot(message, _channels[channelId].GuildId)
                : null;
        }
    }

    /// <summary>
    /// Reads a message for a caller: channel access first, then <c>READ_MESSAGE_HISTORY</c> for the bot, then
    /// <see cref="StateFailureKind.UnknownMessage"/>.
    /// </summary>
    internal StateResult<MessageSnapshot> GetMessage(StateCaller caller, ulong channelId, ulong messageId)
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
                    RoutePermissions.ReadHistory
                )
            )
            {
                return failure.Kind == StateFailureKind.CannotExecuteOnSystemMessage && IsStarterMessage(channel, messageId)
                    ? StarterMessageUnderLock(channel)
                    : failure;
            }

            return Snapshot(message, channel.GuildId);
        }
    }

    /// <summary>
    /// Lists messages of a channel, newest first (ordered by ID, as Discord does). With <paramref name="after"/>
    /// the <paramref name="limit"/> messages immediately following it are returned (still newest first).
    /// <paramref name="before"/> and <paramref name="after"/> are exclusive. With <paramref name="around"/> the result is centered
    /// on that ID: the <c>limit / 2</c> messages before it, then it and the following ones up to <paramref name="limit"/>. At most one cursor may be set.
    /// For the bot without <c>READ_MESSAGE_HISTORY</c> the list is empty, not a refusal (<c>message.mdx</c>, Get Channel Messages).
    /// </summary>
    internal StateResult<ImmutableArray<MessageSnapshot>> ListMessages(
        StateCaller caller,
        ulong channelId,
        int limit,
        ulong? before = null,
        ulong? after = null,
        ulong? around = null
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        if ((before is not null ? 1 : 0) + (after is not null ? 1 : 0) + (around is not null ? 1 : 0) > 1)
        {
            throw new ArgumentException("Specify at most one of before, after and around.");
        }

        lock (_gate)
        {
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ReadHistory) is not null)
            {
                return ImmutableArray<MessageSnapshot>.Empty;
            }

            // A category or a forum holds no message and lists [] (observed, UR-011, steps 9.h and 9.i; extrapolated to the media channel).
            // A thread started from a message also lists its starter message, which has the ID of the thread and is not stored.
            var starter = channel.Thread is { StartedFromMessage: true };
            var index = starter ? channel.MessageIds.With(channel.Id) : channel.MessageIds.All;
            IEnumerable<ulong> ids;
            if (around is { } aroundId)
            {
                List<ulong> older = aroundId == 0 ? [] : index.GetViewBetween(0, aroundId - 1).Reverse().Take(limit / 2).ToList();
                var newer = index.GetViewBetween(aroundId, ulong.MaxValue).Take(limit - older.Count);
                ids = newer.Reverse().Concat(older);
            }
            else if (after is { } afterId)
            {
                ids = afterId == ulong.MaxValue ? [] : index.GetViewBetween(afterId + 1, ulong.MaxValue).Take(limit).Reverse();
            }
            else if (before is { } beforeId)
            {
                ids = beforeId == 0 ? [] : index.GetViewBetween(0, beforeId - 1).Reverse().Take(limit);
            }
            else
            {
                ids = index.Reverse().Take(limit);
            }

            return ids.Select(id =>
                    starter && id == channel.Id ? StarterMessageUnderLock(channel) : Snapshot(_messages[id], channel.GuildId)
                )
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Replaces the content of a message. Like Discord, any edit counts: <c>edited_timestamp</c> is set to the
    /// clock and a change is committed even when the content is identical.
    /// </summary>
    internal StateResult<MessageSnapshot> EditMessageContent(StateCaller caller, ulong channelId, ulong messageId, string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            if (!TryGetMessage(caller, channelId, messageId, ref instant, out var channel, out var message, out var failure))
            {
                return failure;
            }

            if (message.Poll is not null)
            {
                return new StateFailure(StateFailureKind.CannotEditPollMessage, message.Id);
            }

            if (CheckThreadMessagesWritableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            message.Content = content;
            message.EditedTimestamp = instant ?? ReadClock();
            var snapshot = Snapshot(message, channel.GuildId);
            Publish(new MessageEdited(NextChangeNumber(), snapshot, AuthorOf(message), AuthorMemberOf(channel, message.AuthorId)));
            return snapshot;
        }
    }

    /// <summary>
    /// Applies a partial edit. Like Discord, any edit counts: <c>edited_timestamp</c> is set and a change is committed even when
    /// nothing differs. An edit of the text rebuilds the mentions (<see cref="RebuildEditedMentions"/>). Only the author edits the
    /// content, embeds, stickers and attachments (<see cref="StateFailureKind.CannotEditOtherAuthor"/>); another user may only change the flags,
    /// and the bot needs <c>MANAGE_MESSAGES</c> for that in a guild, whatever the request changes. An edit of its own message that sends embeds
    /// or new files needs <c>EMBED_LINKS</c> or <c>ATTACH_FILES</c> (<see cref="StateFailureKind.MissingPermissions"/>), and its mentions are
    /// filtered without <c>MENTION_EVERYONE</c>. An edit that asks to keep an attachment the message does not have fails with
    /// <see cref="StateFailureKind.UnknownAttachment"/>, and one that would leave the message without content, embed, attachment, component or
    /// sticker with <see cref="StateFailureKind.EmptyMessage"/>, before anything is written.
    /// <see cref="EditMessageInput.Components"/> replaces the stored components when set (an edit that sends them is an author-only edit).
    /// An empty <see cref="EditMessageInput.StickerIds"/> removes the stickers; a non-empty one is accepted without effect when it is the list
    /// the message has (same IDs, same order) and otherwise fails with <see cref="StateFailureKind.CannotEditStickers"/>, after the author check
    /// (UR-180). Sending the field at all is an author-only edit.
    /// An archived thread takes no edit (<see cref="StateFailureKind.ThreadArchived"/>), nor a locked one from the bot without
    /// <c>MANAGE_THREADS</c> (<see cref="StateFailureKind.ThreadLocked"/>).
    /// </summary>
    internal StateResult<MessageSnapshot> EditMessage(StateCaller caller, EditMessageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            if (!TryGetMessage(caller, input.ChannelId, input.MessageId, ref instant, out var channel, out var message, out var failure))
            {
                return failure;
            }

            // Before the state of the thread, the author and the permissions: the refusal is that of the message (ADR 0021, § 3).
            if (message.Poll is not null)
            {
                return new StateFailure(StateFailureKind.CannotEditPollMessage, message.Id);
            }

            if (CheckThreadMessagesWritableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            var removesStickers = input.StickerIds is { Count: 0 };
            var editsContent =
                input.ChangeContent
                || input.Embeds is not null
                || input.RetainedAttachments is not null
                || input.NewAttachments is { Count: > 0 }
                || input.Components is not null
                || input.StickerIds is not null;
            // Turning a message into a Components V2 one rewrites what it shows (its legacy fields must be reset to empty): that is the author's
            // edit, whatever else the request changes (hypothesis: 50005, the M2-06 user point; MANAGE_MESSAGES does not allow it).
            var setsComponentsV2 =
                input.Flags is { } requestedFlags
                && (requestedFlags & MessageComponents.ComponentsV2Flag) != 0
                && (message.Flags & MessageComponents.ComponentsV2Flag) == 0;
            if ((editsContent || setsComponentsV2) && caller == StateCaller.Bot && message.AuthorId != _botId)
            {
                return new StateFailure(StateFailureKind.CannotEditOtherAuthor, message.Id);
            }

            var required =
                caller == StateCaller.Bot && message.AuthorId != _botId
                    ? RoutePermissions.ManageMessages
                    : ContentPermissions(
                        embeds: input.Embeds is { Count: > 0 },
                        files: input.NewAttachments is { Count: > 0 },
                        poll: false
                    );
            if (CheckChannelPermissionsUnderLock(caller, channel, required) is { } refused)
            {
                return refused;
            }

            // An edit adds or replaces no sticker: it may only send none or the ones the message has.
            if (
                input.StickerIds is { Count: > 0 } sentStickers
                && !sentStickers.SequenceEqual(message.Stickers.Select(sticker => sticker.Id))
            )
            {
                return new StateFailure(StateFailureKind.CannotEditStickers, message.Id);
            }

            if (UnknownAttachmentIndex(message, input.RetainedAttachments) is { } unknown)
            {
                return new StateFailure(StateFailureKind.UnknownAttachment, message.Id, Index: unknown);
            }

            // The message after the edit: the top level of the components it sends, and, for a Components V2 message, no legacy field left.
            var contentAfterEdit = input.ChangeContent ? input.Content ?? string.Empty : message.Content;
            var embedsAfterEdit = input.Embeds?.Count ?? message.Embeds.Count;
            var stickersAfterEdit = removesStickers ? 0 : message.Stickers.Length;
            if (
                MessageComponents.CheckEdited(
                    EditedFlags(message, input.Flags),
                    input.Components,
                    contentAfterEdit,
                    embedsAfterEdit,
                    stickersAfterEdit > 0
                ) is
                { } refusal
            )
            {
                return new StateFailure(StateFailureKind.InvalidMessageComponents, message.Id, Components: refusal);
            }

            if (editsContent)
            {
                var content = input.ChangeContent ? input.Content ?? string.Empty : message.Content;
                var embedCount = input.Embeds?.Count ?? message.Embeds.Count;
                var keptCount = KeptAttachmentCount(message, input.RetainedAttachments);
                var components = input.Components ?? message.Components;

                // A forwarded message is content of its own (message.mdx): no edit removes it.
                if (
                    content.Length == 0
                    && embedCount == 0
                    && keptCount + (input.NewAttachments?.Count ?? 0) == 0
                    && !MessageComponents.HasAny(components)
                    && stickersAfterEdit == 0
                    && message.Forwarded is null
                )
                {
                    return new StateFailure(StateFailureKind.EmptyMessage, message.Id);
                }
            }

            var now = instant ?? ReadClock();
            var media = PrepareEditedMediaUnderLock(message, input.RetainedAttachments, input.NewAttachments, input.Components, now);
            if (input.ChangeContent)
            {
                message.Content = input.Content ?? string.Empty;
            }

            if (removesStickers)
            {
                message.Stickers = [];
            }

            ApplyEditedMedia(message, media, input.Embeds);
            message.Flags = EditedFlags(message, input.Flags);

            // Once the content, the components and the flags are settled: the mentions are read from the message as it now is.
            RebuildEditedMentions(
                message,
                channel.GuildId,
                input.AllowedMentions,
                input.ChangeContent,
                input.Components is not null,
                ChannelWritePermissionsUnderLock(caller, channel)
            );
            message.EditedTimestamp = now;
            var snapshot = Snapshot(message, channel.GuildId);
            Publish(new MessageEdited(NextChangeNumber(), snapshot, AuthorOf(message), AuthorMemberOf(channel, message.AuthorId)));
            return snapshot;
        }
    }

    // The attachments of an edit, shared by the edit of a message, the callback 7 and the edits through a token. An attachment an edit asks to
    // keep must be one the message has (observed on the edit of a message, UR-011, step 4.d: 400 ATTACHMENT_NOT_FOUND).
    private static int? UnknownAttachmentIndex(MessageEntity message, IReadOnlyList<RetainedAttachment>? retained)
    {
        foreach (var kept in retained ?? [])
        {
            if (!message.Attachments.Exists(attachment => attachment.Id == kept.Id))
            {
                return kept.Index;
            }
        }

        return null;
    }

    private static int KeptAttachmentCount(MessageEntity message, IReadOnlyList<RetainedAttachment>? retained) =>
        retained is null
            ? message.Attachments.Count
            : message.Attachments.Count(attachment => retained.Any(kept => kept.Id == attachment.Id));

    /// <summary>
    /// The attachments a message has after an edit, those it keeps (all of them when <paramref name="retained"/> is <see langword="null"/>)
    /// then its new files, and the components to store, <see langword="null"/> when the edit sends none. A file component names an attachment
    /// the message has once the edit is applied. Every ID the edit needs is allocated here, those of the files before those of the media of the
    /// components, and the message is not touched: when the generator fails, it is as it was. Call only under the lock, after every check and
    /// before anything is written.
    /// </summary>
    private (List<AttachmentValue> Attachments, JsonElement? Components) PrepareEditedMediaUnderLock(
        MessageEntity message,
        IReadOnlyList<RetainedAttachment>? retained,
        IReadOnlyList<NewAttachment>? files,
        JsonElement? components,
        DateTimeOffset now
    )
    {
        List<AttachmentValue> attachments =
        [
            .. message.Attachments.Where(attachment => retained is null || retained.Any(kept => kept.Id == attachment.Id)),
            .. AllocateAttachments(files, now),
        ];
        return (attachments, CompleteComponents(components, message.ChannelId, attachments, now));
    }

    /// <summary>
    /// Writes what <see cref="PrepareEditedMediaUnderLock"/> prepared, and the embeds of the edit when it sends some: an <c>attachment://</c>
    /// URL names a file the message has once the edit is applied (UR-107). Allocates nothing.
    /// </summary>
    private static void ApplyEditedMedia(
        MessageEntity message,
        (List<AttachmentValue> Attachments, JsonElement? Components) media,
        IReadOnlyList<EmbedValue>? embeds
    )
    {
        message.Attachments.Clear();
        message.Attachments.AddRange(media.Attachments);
        if (embeds is not null)
        {
            message.Embeds.Clear();
            message.Embeds.AddRange(AttachmentLinks.Rewrite(embeds, message.ChannelId, message.Attachments));
        }

        if (media.Components is { } components)
        {
            message.Components = components;
        }
    }

    /// <summary>
    /// The flags a message has after an edit that sent <paramref name="requested"/> (<see langword="null"/> when it sent none). An edit changes only
    /// <c>SUPPRESS_EMBEDS</c>, which it can set and clear, and <c>IS_COMPONENTS_V2</c>, which it can only set: a message that has the flag keeps it
    /// whatever the edit sends (<c>developers/resources/message.mdx</c>, Edit Message, <c>flags</c>; <c>components/reference.mdx</c>). Shared by the
    /// edit of a message, the callback 7 and the edits through a token.
    /// </summary>
    private static int EditedFlags(MessageEntity message, int? requested) =>
        requested is { } flags
            ? (message.Flags & ~SuppressEmbedsFlag) | (flags & (SuppressEmbedsFlag | MessageComponents.ComponentsV2Flag))
            : message.Flags;

    /// <summary>The author of a message: the synthetic one of a webhook message, otherwise the user. Call only under the lock.</summary>
    private UserSnapshot AuthorOf(MessageEntity message) => message.Webhook?.Author ?? _users[message.AuthorId].ToSnapshot();

    /// <summary>The author's membership in the channel's guild as of now, or null (DM, or not a member).</summary>
    private MemberSnapshot? AuthorMemberOf(ChannelEntity channel, ulong authorId) =>
        channel.GuildId is { } guildId && _members.TryGetValue((guildId, authorId), out var member) ? member.ToSnapshot() : null;

    /// <summary>
    /// Deletes a message and returns what it was. Its ID is never reused in this fake. Refusals, in order: channel (<c>10003</c>/<c>50001</c>),
    /// message (<c>10008</c>), another party's message without <c>MANAGE_MESSAGES</c> in a guild (<c>50013</c>) or in a DM (<c>50003</c>),
    /// then a non-deletable system message (<see cref="StateFailureKind.CannotExecuteOnSystemMessage"/>, <c>50021</c>; see
    /// <see cref="IsDeletableMessageType"/>). A thread both archived and locked refuses the bot without <c>MANAGE_THREADS</c>
    /// (<see cref="StateFailureKind.ThreadLocked"/>), after the message; no deletion reopens an archived thread.
    /// </summary>
    internal StateResult<MessageSnapshot> DeleteMessage(StateCaller caller, ulong channelId, ulong messageId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            if (!TryGetMessage(caller, channelId, messageId, ref instant, out var channel, out var message, out var failure))
            {
                return failure;
            }

            if (CheckThreadMessagesRemovableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            // In a guild another author's message takes MANAGE_MESSAGES (message.mdx, Delete Message); in a DM nobody may delete the
            // other party's messages (hypothesis, docs/parity/errors.md: 50003).
            if (
                message.AuthorId != _botId
                && CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageMessages) is { } refused
            )
            {
                return refused;
            }

            if (caller == StateCaller.Bot && channel.GuildId is null && message.AuthorId != _botId)
            {
                return new StateFailure(StateFailureKind.CannotExecuteInDm, message.Id);
            }

            // A system message the docs mark non-deletable is refused after the caller-based refusal above (hypothesis: the order is not
            // documented, docs/parity/errors.md; the route answers 403, UR-023); nothing is committed or published.
            if (!IsDeletableMessageType(message.Type))
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnSystemMessage, message.Id);
            }

            // Who deletes their own message signs nothing, and a DM has no audit log. The target is the author (hypothesis, UR-244).
            var entry =
                channel.GuildId is { } guildId && !IsAuditAuthor(message.AuthorId)
                    ? PrepareAuditUnderLock(
                        _guilds[guildId],
                        AuditLogAction.MessageDelete,
                        message.AuthorId,
                        instant,
                        new(ChannelId: channel.Id, Count: 1)
                    )
                    : null;

            var snapshot = Snapshot(message, channel.GuildId);
            ForgetMessageUnderLock(messageId);
            channel.MessageIds.Remove(messageId);
            Publish(new MessageDeleted(NextChangeNumber(), channel.GuildId, channelId, messageId));
            RecordAuditUnderLock(entry);
            return snapshot;
        }
    }

    /// <summary>
    /// Deletes several messages of a guild channel in one commit, with <c>MANAGE_MESSAGES</c> for the bot, whoever wrote them.
    /// The age of each requested ID is read from its snowflake, whether or not the message exists, and one ID older than
    /// <see cref="BulkDeleteMaxAge"/> refuses the whole request before anything is deleted. IDs that name no message of the
    /// channel are ignored, as Discord does: a category, forum or media channel, which holds none, accepts the request and
    /// deletes nothing (observed on a category, UR-011, step 9.j; extrapolated to the others). A system message that cannot
    /// be deleted (<see cref="IsDeletableMessageType"/>) is kept without refusing the request (observed on the starter
    /// message of a thread, UR-023; the other types are extrapolated). A thread both archived and locked refuses the whole request to the bot
    /// without <c>MANAGE_THREADS</c> (<see cref="StateFailureKind.ThreadLocked"/>).
    /// </summary>
    /// <returns>The IDs actually deleted, in request order; a DM is refused with <see cref="StateFailureKind.CannotExecuteInDm"/>.</returns>
    internal StateResult<ImmutableArray<ulong>> BulkDeleteMessages(StateCaller caller, ulong channelId, IReadOnlyList<ulong> messageIds)
    {
        ArgumentNullException.ThrowIfNull(messageIds);

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var access = ResolveOperationChannelUnderLock(caller, channelId, ref instant);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (channel.GuildId is null)
            {
                return new StateFailure(StateFailureKind.CannotExecuteInDm, channel.Id);
            }

            if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageMessages) is { } refused)
            {
                return refused;
            }

            if (CheckThreadMessagesRemovableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            var now = instant ?? ReadClock();
            foreach (var id in messageIds)
            {
                if (now - Snowflake.CreatedAt(id) > BulkDeleteMaxAge)
                {
                    return new StateFailure(StateFailureKind.MessageTooOldForBulkDelete, id);
                }
            }

            var deleted = messageIds
                .Distinct()
                .Where(id =>
                    _messages.TryGetValue(id, out var message) && message.ChannelId == channel.Id && IsDeletableMessageType(message.Type)
                )
                .ToImmutableArray();
            // The target is the channel (hypothesis, UR-244).
            var entry = deleted.IsEmpty
                ? null
                : PrepareAuditUnderLock(
                    _guilds[channel.GuildId.Value],
                    AuditLogAction.MessageBulkDelete,
                    channel.Id,
                    now,
                    new(Count: deleted.Length)
                );
            foreach (var id in deleted)
            {
                ForgetMessageUnderLock(id);
                channel.MessageIds.Remove(id);
            }

            if (!deleted.IsEmpty)
            {
                Publish(new MessagesBulkDeleted(NextChangeNumber(), channel.GuildId, channel.Id, deleted));
            }

            RecordAuditUnderLock(entry);

            return deleted;
        }
    }

    /// <summary>
    /// Publishes a message of an announcement channel: sets <c>CROSSPOSTED</c> and commits a <see cref="MessageEdited"/> (Discord fires
    /// <c>MESSAGE_UPDATE</c>), then copies the message to each channel that follows this one, with a <see cref="MessageCreated"/> each
    /// (<see cref="RelayMessageUnderLock"/>). Any other guild channel type is refused with
    /// <see cref="StateFailureKind.MissingAccess"/> (403 <c>50001</c>, observed on a text channel, UR-011), a DM with
    /// <see cref="StateFailureKind.CannotExecuteInDm"/>, and so is a second crosspost of the same message
    /// (<see cref="StateFailureKind.MessageAlreadyCrossposted"/>, nothing committed). The bot needs <c>SEND_MESSAGES</c>, judged before the
    /// message, and <c>MANAGE_MESSAGES</c> too for another author's message, judged before the channel type (<c>message.mdx</c>).
    /// </summary>
    internal StateResult<MessageSnapshot> CrosspostMessage(StateCaller caller, ulong channelId, ulong messageId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            if (
                !TryGetMessage(
                    caller,
                    channelId,
                    messageId,
                    ref instant,
                    out var channel,
                    out var message,
                    out var failure,
                    RoutePermissions.SendMessage
                )
            )
            {
                return failure;
            }

            if (
                message.AuthorId != _botId
                && CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageMessages) is { } refused
            )
            {
                return refused;
            }

            if (channel.GuildId is null)
            {
                return new StateFailure(StateFailureKind.CannotExecuteInDm, channel.Id);
            }

            if (channel.Kind != ChannelKind.GuildAnnouncement)
            {
                // The channel type is the cause: the same bot crossposts in an announcement channel of the same guild.
                return new StateFailure(StateFailureKind.MissingAccess, channel.Id);
            }

            if ((message.Flags & CrosspostedFlag) != 0)
            {
                // Nothing is committed: no second MESSAGE_UPDATE.
                return new StateFailure(StateFailureKind.MessageAlreadyCrossposted, message.Id);
            }

            // The IDs of the copies are allocated before the first write.
            var followers = FollowersToRelayToUnderLock(channel, message);
            var copyIds = new ulong[followers.Length];
            var now = instant ?? ReadClock();
            for (var i = 0; i < followers.Length; i++)
            {
                copyIds[i] = ResolveNewId(null, now);
                _assigned.Add(copyIds[i]);
            }

            message.Flags |= CrosspostedFlag;
            var snapshot = Snapshot(message, channel.GuildId);
            Publish(new MessageEdited(NextChangeNumber(), snapshot, AuthorOf(message), AuthorMemberOf(channel, message.AuthorId)));
            for (var i = 0; i < followers.Length; i++)
            {
                RelayMessageUnderLock(followers[i], channel, message, copyIds[i], now);
            }

            return snapshot;
        }
    }

    /// <summary>
    /// Projects a message with the message it replies to or that a message command ran on (one level), if that one still exists
    /// (<see cref="MessageReferenceValue.IsResolvedFor"/>). Call only under the lock.
    /// </summary>
    private MessageSnapshot Snapshot(MessageEntity message, ulong? guildId) =>
        message.ToSnapshot(
            guildId,
            message.Reference is { MessageId: { } referencedId } reference
            && reference.IsResolvedFor(message.Type)
            && _messages.TryGetValue(referencedId, out var referenced)
                ? referenced.ToSnapshot(guildId, viewerId: _botId)
                : null,
            _botId
        ) with
        {
            Thread = ThreadOfMessageUnderLock(message),
        };

    // The components to store: a custom emoji gets its name and animated (MessageComponents.CompleteEmojis), and the media items of
    // Components V2 get their IDs and resolved attachments (MessageComponents.ResolveMedia). Components that need neither, or none, are stored as
    // given and consume no ID. Call only under the lock.
    private JsonElement? CompleteComponents(
        JsonElement? sent,
        ulong channelId,
        IReadOnlyList<AttachmentValue> attachments,
        DateTimeOffset now
    )
    {
        if (sent is not { } components)
        {
            return null;
        }

        if (MessageComponents.HasCustomEmoji(components))
        {
            components = MessageComponents.CompleteEmojis(components, id =>
                _emojis.TryGetValue(id, out var emoji) ? (emoji.Name, emoji.Animated) : null
            );
        }

        if (!MessageComponents.HasMedia(components))
        {
            return components;
        }

        return MessageComponents.ResolveMedia(components, channelId, attachments, () =>
        {
            var id = ResolveNewId(null, now);
            _assigned.Add(id);
            return id;
        });
    }

    private List<AttachmentValue> AllocateAttachments(IReadOnlyList<NewAttachment>? files, DateTimeOffset now)
    {
        var result = new List<AttachmentValue>();
        foreach (var file in files ?? [])
        {
            var id = ResolveNewId(null, now);
            _assigned.Add(id);
            result.Add(new AttachmentValue(id, file.FileName, file.Size, file.ContentType, file.Title, file.Description));
        }

        return result;
    }

    /// <summary>
    /// What a message mentions when the request that writes its content has no <c>allowed_mentions</c> (<c>message.mdx</c>, « Default Settings
    /// for Allowed Mentions »): users only for a message of an application webhook (type 3), which is what an interaction creates (response,
    /// deferred response, followup); everything for any other. The target message decides, never the route that writes it.
    /// </summary>
    private static AllowedMentionsValue DefaultAllowedMentions(MessageEntity message) =>
        message.Interaction is null ? AllowedMentionsValue.Everything : AllowedMentionsValue.UsersOnly;

    /// <summary>
    /// The texts the mentions of a message are read from, in document order: its content, or, for a Components V2 message, the content of each of
    /// its text displays, at any depth (<c>message.mdx</c>, « Edit Message » and « Allowed Mentions Object »; <c>components/reference.mdx</c>,
    /// « Text Display »). The other texts of components (button labels, placeholders, descriptions) mention nobody (hypothesis: only the text display
    /// is documented to ping). Each text is read on its own, so a mention never spans two components.
    /// </summary>
    private static IEnumerable<string> MentionTextsOf(MessageEntity message) =>
        IsComponentsV2(message) ? MessageComponents.TextDisplayContents(message.Components) : [message.Content];

    private static bool IsComponentsV2(MessageEntity message) => (message.Flags & MessageComponents.ComponentsV2Flag) != 0;

    private static readonly RequiredPermissions SendTtsPermission = RequiredPermissions.All(Permissions.SendTtsMessages);

    private static readonly RequiredPermissions SendVoiceMessagesPermission = RequiredPermissions.All(Permissions.SendVoiceMessages);

    // What the body of a message needs beyond SEND_MESSAGES: nothing (no bit) for a plain text. The permissions are those the docs name
    // (permissions.mdx); that each one refuses with 50013 is a hypothesis, and so is EMBED_LINKS for an embed of the request. A voice
    // message has its own code (SendVoiceMessagesPermission).
    private static RequiredPermissions ContentPermissions(bool embeds, bool files, bool poll) =>
        RequiredPermissions.All(
            (embeds ? Permissions.EmbedLinks : 0) | (files ? Permissions.AttachFiles : 0) | (poll ? Permissions.SendPolls : 0)
        );

    /// <summary>
    /// The one step every write of the text of a message goes through, once its content, components and flags are set and before anything
    /// reads them. First, without <see cref="MessageWritePermissions.ExternalEmojis"/>, the custom emojis of another guild are reduced to
    /// their name (<see cref="ReduceExternalEmojis"/>). Then the mentions are rebuilt from that text (<see cref="MentionTextsOf"/>): users
    /// that exist, roles of the channel's guild, and <c>@everyone</c>/<c>@here</c>, each only if <paramref name="requested"/> lets it
    /// through, or the default of the message when it is null (<see cref="DefaultAllowedMentions"/>). A reply also mentions the replied-to
    /// author unless <c>replied_user</c> is false. Without <see cref="MessageWritePermissions.MentionEveryone"/>, <c>@everyone</c>,
    /// <c>@here</c> and the roles that are not mentionable mention nobody, whatever <paramref name="requested"/> says.
    /// </summary>
    private void ApplyMentions(
        MessageEntity message,
        ulong? guildId,
        AllowedMentionsValue? requested,
        ulong? repliedAuthorId,
        MessageWritePermissions permissions
    )
    {
        if (!permissions.ExternalEmojis)
        {
            ReduceExternalEmojis(message, guildId);
        }

        var allowed = requested ?? DefaultAllowedMentions(message);
        message.MentionUserIds.Clear();
        message.MentionRoleIds.Clear();
        message.MentionEveryone = false;

        foreach (Match match in MentionTextsOf(message).SelectMany(text => MentionPattern().Matches(text)))
        {
            if (match.Groups["user"].Success)
            {
                if (
                    ulong.TryParse(match.Groups["user"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
                    && _users.ContainsKey(userId)
                    && (allowed.ParseUsers || allowed.Users.Contains(userId))
                    && !message.MentionUserIds.Contains(userId)
                )
                {
                    message.MentionUserIds.Add(userId);
                }
            }
            else if (match.Groups["role"].Success)
            {
                if (
                    ulong.TryParse(match.Groups["role"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var roleId)
                    && _roles.TryGetValue(roleId, out var role)
                    && role.GuildId == guildId
                    && (permissions.MentionEveryone || role.Mentionable)
                    && (allowed.ParseRoles || allowed.Roles.Contains(roleId))
                    && !message.MentionRoleIds.Contains(roleId)
                )
                {
                    message.MentionRoleIds.Add(roleId);
                }
            }
            else if (permissions.MentionEveryone && allowed.ParseEveryone)
            {
                message.MentionEveryone = true;
            }
        }

        if (repliedAuthorId is { } replied && allowed.RepliedUser && !message.MentionUserIds.Contains(replied))
        {
            message.MentionUserIds.Add(replied);
        }
    }

    // Writes `:name:` in place of `<:name:id>` and `<a:name:id>` for an emoji the fake has that belongs to another guild than the channel's,
    // any guild in a private channel (amendment 19B of ADR 0019). The name kept is the one written. An emoji of the application and an ID
    // the fake does not have stay as they are. It reads the texts of MentionTextsOf, code blocks included (hypothesis). Call only under the
    // lock.
    private void ReduceExternalEmojis(MessageEntity message, ulong? guildId)
    {
        if (IsComponentsV2(message))
        {
            message.Components = MessageComponents.RewriteTextDisplays(message.Components, Reduce);
        }
        else
        {
            message.Content = Reduce(message.Content);
        }

        string Reduce(string text) =>
            EmojiRules
                .TextPattern()
                .Replace(text, match =>
                    ulong.TryParse(match.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    && _emojis.TryGetValue(id, out var emoji)
                    && emoji.GuildId is { } owner
                    && owner != guildId
                        ? $":{match.Groups["name"].Value}:"
                        : match.Value
                );
    }

    /// <summary>
    /// Rebuilds the mentions of an edited message from the text it now has (<see cref="MentionTextsOf"/>), when the edit rewrites it: it sends the
    /// content, or it sends the components of a message that is Components V2 once edited. Any other edit leaves the mentions as they are, whatever
    /// its <c>allowed_mentions</c>. The external emojis are only reduced in a text the edit sends: a stored one is not judged again, even when
    /// its mentions are (the <c>content</c> sent alone to a Components V2 message). Without <paramref name="allowed"/>, the default of that message applies, whatever its creation allowed and
    /// whichever route edits it (<see cref="DefaultAllowedMentions"/>). A reply also concerns the author it cited when it was created, even once the
    /// replied-to message is deleted: with <paramref name="allowed"/>, <c>replied_user</c> decides whether they are mentioned; without it, they are
    /// mentioned if the reply asked to ping them when it was created (hypothesis, UR-161). Every edit that may rewrite the text goes through here,
    /// after its content, components and flags are written, except <see cref="EditMessageContent"/>, which leaves the mentions as they are.
    /// <paramref name="permissions"/> are those of the operation that edits, not of the one that created the message.
    /// </summary>
    private void RebuildEditedMentions(
        MessageEntity message,
        ulong? guildId,
        AllowedMentionsValue? allowed,
        bool sendsContent,
        bool sendsComponents,
        MessageWritePermissions permissions
    )
    {
        if (!sendsContent && !(sendsComponents && IsComponentsV2(message)))
        {
            return;
        }

        var replied = allowed is null && !message.PingsRepliedAuthor ? null : message.RepliedAuthorId;
        var sendsText = IsComponentsV2(message) ? sendsComponents : sendsContent;
        ApplyMentions(message, guildId, allowed, replied, sendsText ? permissions : permissions with { ExternalEmojis = true });
    }

    /// <summary>
    /// Channel access first, then the permission of the route when it has one (ADR 0019, § 2), then the existence of the message
    /// (ADR 0004, amendment 04B: access before <c>10008</c>).
    /// </summary>
    private bool TryGetMessage(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        out ChannelEntity channel,
        out MessageEntity message,
        out StateFailure failure,
        RequiredPermissions required = default
    )
    {
        DateTimeOffset? now = null;
        return TryGetMessage(caller, channelId, messageId, ref now, out channel, out message, out failure, required);
    }

    /// <summary>The lookup for an operation that also writes with the instant of its resolution (<c>ResolveOperationChannelUnderLock</c>).</summary>
    private bool TryGetMessage(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        ref DateTimeOffset? now,
        out ChannelEntity channel,
        out MessageEntity message,
        out StateFailure failure,
        RequiredPermissions required = default
    )
    {
        message = null!;
        var access = ResolveOperationChannelUnderLock(caller, channelId, ref now);
        if (!access.TryGetValue(out channel!))
        {
            failure = access.Failure;
            return false;
        }

        if (CheckChannelPermissionsUnderLock(caller, channel, required) is { } refusal)
        {
            failure = refusal;
            return false;
        }

        if (!_messages.TryGetValue(messageId, out message!) || message.ChannelId != channelId)
        {
            // The starter message of a thread is projected, never stored: it can be read (GetMessage, ListReactionUsers) and nothing else.
            var kind = IsStarterMessage(channel, messageId)
                ? StateFailureKind.CannotExecuteOnSystemMessage
                : StateFailureKind.UnknownMessage;
            failure = new StateFailure(kind, messageId);
            return false;
        }

        failure = default;
        return true;
    }
}
