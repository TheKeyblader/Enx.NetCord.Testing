namespace Enx.NetCord.Testing.State;

// The token-scoped routes of an interaction (M2-03; ADR 0007, § 3 and 5; amendment 07B, § 1 to 4): the original response
// (/webhooks/{application_id}/{token}/messages/@original), the followups (POST /webhooks/{application_id}/{token}) and the messages of the
// interaction (/webhooks/{application_id}/{token}/messages/{message_id}). Like the callback, they take no StateCaller: the token gives the
// scope, so neither GuildAccess nor the bot's membership is checked (ADR 0004, amendment 04B). Every rule is checked under the lock, against
// the instant read once, before anything is allocated or written.
internal sealed partial class FakeDiscordState
{
    /// <summary>How long an interaction token is valid (<c>receiving-and-responding.mdx:432</c>); compared, never waited for.</summary>
    internal static readonly TimeSpan InteractionTokenLifetime = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The followups an application may create for an interaction only a user installation authorizes (<c>receiving-and-responding.mdx</c>,
    /// « Create Followup Message »; ADR 0007, amendment 07D, § 4). With a guild installation there is no limit.
    /// </summary>
    internal const int MaxUserInstallFollowups = 5;

    /// <summary>
    /// Reads a message of an interaction through its token: the original response when <paramref name="messageId"/> is <see langword="null"/>
    /// (<c>@original</c>), otherwise the message with this ID if it is the original response or a followup of the interaction.
    /// </summary>
    /// <param name="webhookId">The <c>webhook_id</c> of the route: the application ID for an interaction.</param>
    /// <param name="token">The token of the route.</param>
    /// <param name="messageId">The message ID, or <see langword="null"/> for <c>@original</c>.</param>
    /// <returns>The message, ephemeral or not, or the refusal (see <see cref="InteractionWebhookRefusal"/>).</returns>
    internal InteractionWebhookOutcome GetInteractionWebhookMessage(ulong webhookId, string token, ulong? messageId)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            if (ResolveInteractionTokenUnderLock(webhookId, token, ReadClock(), out var interaction) is { } refusal)
            {
                return InteractionWebhookOutcome.Refused(refusal);
            }

            return FindMessageOfInteractionUnderLock(interaction, messageId) is { } message
                ? InteractionWebhookOutcome.Accepted(InteractionMessageSnapshotUnderLock(message))
                : InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.UnknownMessage);
        }
    }

    /// <summary>
    /// Edits a message of an interaction through its token (<c>Edit Webhook Message</c>): the absent fields stay unchanged, the ephemeral state
    /// never changes (<c>receiving-and-responding.mdx:479</c>), and a message still loading after a callback 5 is completed (<c>LOADING</c>
    /// removed). Like any edit, it sets <c>edited_timestamp</c> and commits a <see cref="MessageEdited"/>. An edit that would leave the message
    /// with nothing to show is refused (<see cref="InteractionWebhookRefusal.EmptyMessage"/>) before anything is written, and so are, first, any
    /// edit of a message with a poll (<see cref="InteractionWebhookRefusal.CannotEditPollMessage"/>), then the edit of a message of an archived
    /// thread (<see cref="InteractionWebhookRefusal.ThreadArchived"/>). A poll is added only when the edit completes the response of a callback 5
    /// (<see cref="AddsPoll"/>), never to an ephemeral one (<see cref="InteractionWebhookRefusal.EphemeralPoll"/>).
    /// </summary>
    /// <param name="webhookId">The <c>webhook_id</c> of the route.</param>
    /// <param name="token">The token of the route.</param>
    /// <param name="messageId">The message ID, or <see langword="null"/> for <c>@original</c>.</param>
    /// <param name="input">The validated edit.</param>
    /// <returns>The message after the edit, or the refusal.</returns>
    internal InteractionWebhookOutcome EditInteractionWebhookMessage(
        ulong webhookId,
        string token,
        ulong? messageId,
        InteractionWebhookMessageInput input
    )
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var now = ReadClock();
            if (ResolveInteractionTokenUnderLock(webhookId, token, now, out var interaction) is { } refusal)
            {
                return InteractionWebhookOutcome.Refused(refusal);
            }

            if (FindMessageOfInteractionUnderLock(interaction, messageId) is not { } message)
            {
                return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.UnknownMessage);
            }

            // Before the state of the thread and every other rule: the refusal is that of the message (ADR 0021, § 3).
            if (message.Poll is not null)
            {
                return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.CannotEditPollMessage);
            }

            if (IsInArchivedThreadUnderLock(message))
            {
                return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.ThreadArchived);
            }

            if (CheckInteractionEdit(message, input) is { } editRefusal)
            {
                return editRefusal;
            }

            var mayMentionEveryone = MayMentionEveryone(interaction.Snapshot);
            return InteractionWebhookOutcome.Accepted(ApplyInteractionEditUnderLock(message, input, now, mayMentionEveryone));
        }
    }

    /// <summary>
    /// Deletes a message of an interaction through its token and commits a <see cref="MessageDeleted"/> that says whether it was ephemeral
    /// (amendment 07B, § 2). The interaction keeps the ID: its original response or followup then designates nothing.
    /// </summary>
    /// <param name="webhookId">The <c>webhook_id</c> of the route.</param>
    /// <param name="token">The token of the route.</param>
    /// <param name="messageId">The message ID, or <see langword="null"/> for <c>@original</c>.</param>
    /// <returns>The message as it was, or the refusal.</returns>
    internal InteractionWebhookOutcome DeleteInteractionWebhookMessage(ulong webhookId, string token, ulong? messageId)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            if (ResolveInteractionTokenUnderLock(webhookId, token, ReadClock(), out var interaction) is { } refusal)
            {
                return InteractionWebhookOutcome.Refused(refusal);
            }

            if (FindMessageOfInteractionUnderLock(interaction, messageId) is not { } message)
            {
                return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.UnknownMessage);
            }

            var channel = _channels[message.ChannelId];
            var snapshot = Snapshot(message, channel.GuildId);
            var ephemeral = _ephemeralMessages.Remove(message.Id);
            if (!ephemeral)
            {
                ForgetMessageUnderLock(message.Id);
                channel.MessageIds.Remove(message.Id);
            }

            Publish(new MessageDeleted(NextChangeNumber(), channel.GuildId, channel.Id, message.Id, ephemeral));
            return InteractionWebhookOutcome.Accepted(snapshot);
        }
    }

    /// <summary>
    /// Sends a followup message (<c>Create Followup Message</c>, <c>receiving-and-responding.mdx:470-481</c>): a message of the bot in the
    /// interaction's channel, with the type of the original response, ephemeral when the flag 64 is set or forced
    /// (<see cref="InteractionSnapshot.ForcesEphemeral"/>; kept apart from the channel, like an ephemeral response). The first followup after a
    /// callback 5, while the response is still loading, edits it instead and creates nothing; its ephemeral flag is then ignored. Unless the
    /// message is ephemeral, either unarchives the thread it is in, even locked (hypothesis T28): <see cref="ThreadUpdated"/> comes first. The
    /// bot does not join the thread (hypothesis T9, UR-221). The channel is checked first: gone with its messages, the followup is refused with
    /// <see cref="InteractionWebhookRefusal.UnknownChannel"/> (amendment 07B, § 4, hypothesis). An interaction only a user installation authorizes
    /// takes <see cref="MaxUserInstallFollowups"/> created followups, deleted ones included, then <see cref="InteractionWebhookRefusal.FollowupLimitReached"/>.
    /// Last, a poll in a message that is ephemeral, created or completed, is refused with <see cref="InteractionWebhookRefusal.EphemeralPoll"/>.
    /// </summary>
    /// <param name="webhookId">The <c>webhook_id</c> of the route.</param>
    /// <param name="token">The token of the route.</param>
    /// <param name="input">The validated message (not empty: the structural validation refuses an empty one).</param>
    /// <returns>The message created, or the loading response it completed, or the refusal.</returns>
    internal InteractionWebhookOutcome CreateInteractionFollowup(ulong webhookId, string token, InteractionWebhookMessageInput input)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var now = ReadClock();
            if (ResolveInteractionTokenUnderLock(webhookId, token, now, out var interaction) is { } refusal)
            {
                return InteractionWebhookOutcome.Refused(refusal);
            }

            if (!_channels.TryGetValue(interaction.Snapshot.ChannelId, out var channel))
            {
                return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.UnknownChannel);
            }

            var mayMentionEveryone = MayMentionEveryone(interaction.Snapshot);
            if (
                interaction.Callback is { Type: InteractionCallbackKind.DeferredChannelMessageWithSource }
                && interaction.ResponseMessageId is { } pendingId
                && FindInteractionMessageUnderLock(pendingId) is { } pending
                && (pending.Flags & LoadingFlag) != 0
            )
            {
                // "Functions as Edit Original Interaction Response" (l. 479): the loading message is completed, its ephemeral state kept.
                // It is sent as a followup all the same, so it unarchives the thread the edit alone could not change.
                var loaded = input with { ChangeContent = true };
                var unarchived = (pending.Flags & EphemeralFlag) == 0 ? channel : null;
                if (CheckInteractionEdit(pending, loaded) is { } editRefusal)
                {
                    return editRefusal;
                }

                return InteractionWebhookOutcome.Accepted(
                    ApplyInteractionEditUnderLock(pending, loaded, now, mayMentionEveryone, unarchived)
                );
            }

            // A deleted followup keeps its ID in FollowupIds, so it still counts; the one that completed a defer never entered it (UR-126).
            if (interaction.Snapshot.Owners.GuildInstall is null && interaction.FollowupIds.Count >= MaxUserInstallFollowups)
            {
                return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.FollowupLimitReached);
            }

            var botId = _botId ?? throw new InvalidOperationException("The fake has no bot identity.");
            var flags = ResponseFlags(interaction.Snapshot, input.Flags);
            var ephemeral = (flags & EphemeralFlag) != 0;
            if (ephemeral && input.Poll is not null)
            {
                // The flag of the body was judged with its form: here it is forced (InteractionSnapshot.ForcesEphemeral).
                return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.EphemeralPoll);
            }

            var id = ResolveNewId(null, now);
            _assigned.Add(id);
            var attachments = AllocateAttachments(input.Attachments, now);
            var message = new MessageEntity(id, channel.Id, botId, NextOrdinal())
            {
                Content = input.Content ?? string.Empty,
                Tts = input.Tts && interaction.Snapshot.MaySendTts,
                Type = ResponseMessageType(interaction.Snapshot),
                Flags = flags,
                Components = CompleteComponents(input.Components, channel.Id, attachments, now) ?? MessageComponents.Empty,
                Poll = input.Poll is { } poll ? CreatePoll(poll, now) : null,
                Interaction = MessageInteractionUnderLock(interaction.Snapshot, botId, interaction.ResponseMessageId),
            };
            if (input.Embeds is { } embeds)
            {
                // An attachment:// URL names a file of this followup (reference.mdx, « Uploading Files »; unknown name kept, UR-107).
                message.Embeds.AddRange(AttachmentLinks.Rewrite(embeds, channel.Id, attachments));
            }

            message.Attachments.AddRange(attachments);
            ApplyMentions(message, channel.GuildId, input.AllowedMentions, repliedAuthorId: null, mayMentionEveryone);

            if (ephemeral)
            {
                _ephemeralMessages.Add(id, message);
            }
            else
            {
                UnarchiveForNewMessageUnderLock(channel, now);
                StoreMessageUnderLock(channel, message, now);
            }

            interaction.FollowupIds.Add(id);
            _interactionMessageIds.Add(id);

            var snapshot = Snapshot(message, channel.GuildId);
            Publish(new MessageCreated(NextChangeNumber(), snapshot, _users[botId].ToSnapshot(), AuthorMemberOf(channel, botId)));
            return InteractionWebhookOutcome.Accepted(snapshot);
        }
    }

    /// <summary>
    /// Names the interaction a REST attempt on a token route of <c>/webhooks/{webhook_id}/{webhook_token}…</c> belongs to, for its journal entry
    /// (M2-03B; ADR 0007, § 4): the interaction this fake issued the token to, when the webhook is the application. Neither the token's age nor the
    /// initial response is checked: an attempt refused with <c>50027</c> or <c>10015</c> for these reasons still belongs to the interaction it
    /// names. Reads only; called by the pipeline at its recording step, outside any other lock of the fake.
    /// </summary>
    /// <param name="webhookId">The <c>webhook_id</c> of the route.</param>
    /// <param name="token">The token of the route.</param>
    /// <returns>The interaction ID, or <see langword="null"/> for another webhook or a token this fake never issued.</returns>
    internal ulong? FindWebhookRouteInteraction(ulong webhookId, string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            return _botId == webhookId && _interactionIdsByToken.TryGetValue(token, out var interactionId) ? interactionId : null;
        }
    }

    /// <summary>
    /// Resolves the interaction of a token route, in this order: the webhook is the application (otherwise it has no interaction:
    /// <c>10015</c>; the routes send an ordinary webhook to <c>ResolveWebhookTokenUnderLock</c> instead), the token was issued by this fake
    /// (<c>50027</c>, hypothesis against fauxcord's <c>10015</c>, ADR 0007, § 5), it is less than 15 minutes old (exclusive bound:
    /// <c>50027</c>), and the interaction has an initial response (<c>10015</c>). Once the token names an interaction, the due threads of its
    /// guild are archived: the route shows its messages or writes one (ADR 0020, § 5). Call only under the lock.
    /// </summary>
    /// <returns>The refusal, or <see langword="null"/> with the interaction.</returns>
    private InteractionWebhookRefusal? ResolveInteractionTokenUnderLock(
        ulong webhookId,
        string token,
        DateTimeOffset now,
        out InteractionEntity interaction
    )
    {
        interaction = null!;
        if (_botId != webhookId)
        {
            return InteractionWebhookRefusal.UnknownWebhook;
        }

        if (!_interactionIdsByToken.TryGetValue(token, out var interactionId))
        {
            return InteractionWebhookRefusal.InvalidToken;
        }

        interaction = _interactions[interactionId];
        if (now - interaction.Snapshot.CreatedAt >= InteractionTokenLifetime)
        {
            return InteractionWebhookRefusal.InvalidToken;
        }

        DateTimeOffset? instant = now;
        RunDeadlinesOfChannelUnderLock(interaction.Snapshot.ChannelId, ref instant);
        return interaction.Callback is null ? InteractionWebhookRefusal.NotAcknowledged : null;
    }

    /// <summary>
    /// Finds a message of an interaction: its original response for <c>@original</c>, otherwise the named message only if it is the original
    /// response or one of its followups (a token reads only the messages of its interaction, amendment 07B, § 2). A message gone, alone or
    /// with its channel, is not found. Call only under the lock.
    /// </summary>
    private MessageEntity? FindMessageOfInteractionUnderLock(InteractionEntity interaction, ulong? messageId)
    {
        var id = messageId ?? interaction.ResponseMessageId;
        if (id is not { } target)
        {
            return null;
        }

        if (messageId is not null && target != interaction.ResponseMessageId && !interaction.FollowupIds.Contains(target))
        {
            return null;
        }

        return FindInteractionMessageUnderLock(target) is { } message && _channels.ContainsKey(message.ChannelId) ? message : null;
    }

    // Whether a message of an interaction, not ephemeral, is in an archived thread, where no message is edited (threads.mdx, "Active &
    // Archived Threads"). An ephemeral one is not in the thread. Call only under the lock, after the archiving pass.
    private bool IsInArchivedThreadUnderLock(MessageEntity message) =>
        (message.Flags & EphemeralFlag) == 0
        && _channels.TryGetValue(message.ChannelId, out var channel)
        && CheckThreadNotArchived(channel) is not null;

    // What the content of an edit through an interaction token is judged on, before anything is written; shared by the edit and by the followup
    // that completes a loading response, which "will function as Edit Original Interaction Response" (receiving-and-responding.mdx).
    private static InteractionWebhookOutcome? CheckInteractionEdit(MessageEntity message, InteractionWebhookMessageInput input)
    {
        var addsPoll = AddsPoll(message, input);
        if (addsPoll && (message.Flags & EphemeralFlag) != 0)
        {
            return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.EphemeralPoll);
        }

        if (UnknownAttachmentIndex(message, input.RetainedAttachments) is { } unknown)
        {
            // As the edit of a channel message (extrapolated from UR-011, step 4.d).
            return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.UnknownAttachment) with { AttachmentIndex = unknown };
        }

        if (
            MessageComponents.CheckEdited(
                EditedFlags(message, input.Flags),
                input.Components,
                input.ChangeContent ? input.Content ?? string.Empty : message.Content,
                input.Embeds?.Count ?? message.Embeds.Count,
                message.Stickers.Length > 0,
                addsPoll
            ) is
            { } componentsRefusal
        )
        {
            // The top level the stored flag allows (M2-05D) and the legacy fields a V2 message no longer has (M2-06): judged before the
            // emptiness, as the field errors of phase 1 are.
            return InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.InvalidComponents) with
            {
                ComponentsRefusal = componentsRefusal,
            };
        }

        return WouldBeEmpty(message, input) ? InteractionWebhookOutcome.Refused(InteractionWebhookRefusal.EmptyMessage) : null;
    }

    /// <summary>
    /// Whether an edit through a token adds the poll it sends: only what completes the response of a callback 5, still loading, does (<c>webhook.mdx</c>,
    /// Edit Webhook Message: "Polls can only be added when editing a deferred interaction response"). An edit through the channel leaves it
    /// loading, so still deferred. Any other edit ignores its poll (hypothesis P4, UR-233), that of an incoming webhook included: its messages
    /// never load.
    /// </summary>
    private static bool AddsPoll(MessageEntity message, InteractionWebhookMessageInput input) =>
        input.Poll is not null && (message.Flags & LoadingFlag) != 0;

    /// <summary>
    /// Whether an edit would leave the message with no content, embed, attachment or component. An edit that sends components or adds a poll, or
    /// that changes none of the three, or a message that keeps its components or has stickers (which an edit through a token cannot remove), is
    /// never refused. A message that has a poll was refused before.
    /// </summary>
    private static bool WouldBeEmpty(MessageEntity message, InteractionWebhookMessageInput input)
    {
        var editsContent =
            input.ChangeContent || input.Embeds is not null || input.RetainedAttachments is not null || input.Attachments.Count > 0;
        if (
            !editsContent
            || AddsPoll(message, input)
            || message.Stickers.Length > 0
            || MessageComponents.HasAny(input.Components ?? message.Components)
        )
        {
            return false;
        }

        var content = input.ChangeContent ? input.Content ?? string.Empty : message.Content;
        var embedCount = input.Embeds?.Count ?? message.Embeds.Count;
        var keptCount = KeptAttachmentCount(message, input.RetainedAttachments);
        return content.Length == 0 && embedCount == 0 && keptCount + input.Attachments.Count == 0;
    }

    /// <summary>
    /// Applies an edit sent through a token to the message where it is (the ephemeral state never changes), completes a loading response, with
    /// its poll if one is sent, sets <c>edited_timestamp</c> and commits a <see cref="MessageEdited"/>. Shared by the messages of an interaction and of an incoming webhook.
    /// Call only under the lock, after every check. The caller of the token judges <paramref name="mayMentionEveryone"/> (ADR 0019, § 2).
    /// <paramref name="unarchived"/> is the thread the edit unarchives, when it is a followup that completes a loading response.
    /// </summary>
    private MessageSnapshot ApplyInteractionEditUnderLock(
        MessageEntity message,
        InteractionWebhookMessageInput input,
        DateTimeOffset now,
        bool mayMentionEveryone,
        ChannelEntity? unarchived = null
    )
    {
        var channel = _channels[message.ChannelId];
        var addsPoll = AddsPoll(message, input);

        // Allocated first: a fault of the generator leaves the message unchanged.
        var added = AllocateAttachments(input.Attachments, now);
        if (input.ChangeContent)
        {
            message.Content = input.Content ?? string.Empty;
        }

        RetainAttachments(message, input.RetainedAttachments);
        message.Attachments.AddRange(added);
        if (input.Embeds is { } embeds)
        {
            // The attachments are settled first: an embed refers to a file the message has once the edit is applied (UR-107).
            message.Embeds.Clear();
            message.Embeds.AddRange(AttachmentLinks.Rewrite(embeds, channel.Id, message.Attachments));
        }

        if (input.Components is { } components)
        {
            message.Components = CompleteComponents(components, channel.Id, message.Attachments, now);
        }

        message.Flags = EditedFlags(message, input.Flags);
        RebuildEditedMentions(
            message,
            channel.GuildId,
            input.AllowedMentions,
            input.ChangeContent,
            input.Components is not null,
            mayMentionEveryone
        );
        message.Flags &= ~LoadingFlag;
        message.EditedTimestamp = now;
        if (addsPoll)
        {
            // The caller refused an ephemeral message, so this one is in _messages, where the deadline pass looks its polls up.
            message.Poll = CreatePoll(input.Poll!, now);
            TrackPollUnderLock(message);
        }

        if (unarchived is not null)
        {
            // The components may have allocated the IDs of their media: only now can nothing fail any more.
            UnarchiveForNewMessageUnderLock(unarchived, now);
        }

        var snapshot = Snapshot(message, channel.GuildId);
        Publish(new MessageEdited(NextChangeNumber(), snapshot, AuthorOf(message), AuthorMemberOf(channel, message.AuthorId)));
        return snapshot;
    }
}
