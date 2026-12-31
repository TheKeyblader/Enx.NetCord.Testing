using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using NetCord;

namespace Enx.NetCord.Testing.State;

// The webhooks of a channel: the incoming ones (M4-REST-02) and the followers of an announcement channel (M4-REST-02C). A webhook belongs
// to one channel of a guild and lives and dies with it. The routes that carry the bot token take a StateCaller; the ones that carry the
// webhook token take none, like the token routes of an interaction: the token gives the scope, so neither GuildAccess nor the bot's
// membership is checked, and no permission refuses them; those of the bot that created the webhook only filter what they write. A follower
// webhook has no token, so the token routes never find it. The routes of the bot take MANAGE_WEBHOOKS (ADR 0019), except the read of one
// webhook, which the application that owns it is excused from (webhook.mdx, "Get Webhook"): a follower webhook has no owner.
internal sealed partial class FakeDiscordState
{
    /// <summary>The most webhooks a channel holds (<c>opcodes-and-status-codes.mdx</c>, <c>30007</c>).</summary>
    internal const int MaxWebhooksPerChannel = 15;

    // SUPPRESS_EMBEDS, SUPPRESS_NOTIFICATIONS and IS_COMPONENTS_V2: the only flags an execution sets (webhook.mdx, Execute Webhook).
    private const int WebhookMessageFlags = (1 << 2) | (1 << 12) | (1 << 15);

    private const int WebhookTokenLength = 68;

    private readonly Dictionary<ulong, WebhookEntity> _webhooks = [];

    /// <summary>
    /// Tells whether a <c>webhook_id</c> is the application's own, whose tokens are those of interactions, not of webhooks (ADR 0007). The
    /// identity is fixed for the life of the fake.
    /// </summary>
    /// <param name="webhookId">The <c>webhook_id</c> of a route.</param>
    /// <returns><see langword="true"/> for the application ID.</returns>
    internal bool IsApplicationWebhook(ulong webhookId)
    {
        lock (_gate)
        {
            return _botId == webhookId;
        }
    }

    // ----- Routes of the bot ------------------------------------------------------------------

    /// <summary>
    /// Lists the webhooks of a channel in creation order. Refusals, in order: the channel (<see cref="StateFailureKind.UnknownChannel"/>,
    /// <see cref="StateFailureKind.MissingAccess"/>), <see cref="RoutePermissions.ManageWebhooks"/>
    /// (<see cref="StateFailureKind.MissingPermissions"/>), a private channel (<see cref="StateFailureKind.CannotExecuteInDm"/>) and a
    /// category (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>).
    /// </summary>
    internal StateResult<ImmutableArray<WebhookDetails>> ListChannelWebhooks(StateCaller caller, ulong channelId)
    {
        lock (_gate)
        {
            var access = ResolveWebhookChannel(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            return _webhooks
                .Values.Where(webhook => webhook.ChannelId == channel.Id)
                .OrderBy(webhook => webhook.Ordinal)
                .Select(DetailsOf)
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Lists the webhooks of every channel of a guild, in creation order; the bot needs <see cref="RoutePermissions.ManageWebhooks"/> in
    /// the guild.
    /// </summary>
    internal StateResult<ImmutableArray<WebhookDetails>> ListGuildWebhooks(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageWebhooks) is { } missing)
            {
                return missing;
            }

            return _webhooks
                .Values.Where(webhook => webhook.GuildId == guild.Id)
                .OrderBy(webhook => webhook.Ordinal)
                .Select(DetailsOf)
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Creates an incoming webhook owned by the application. Refusals, in order: the channel, the permission and the type as
    /// <see cref="ListChannelWebhooks"/>, then the 15 webhooks of the channel (<see cref="StateFailureKind.MaxWebhooks"/>). Its token derives
    /// from its ID, so a deterministic generator gives a deterministic token. Publishes <see cref="WebhooksUpdated"/>.
    /// </summary>
    internal StateResult<WebhookDetails> CreateWebhook(StateCaller caller, CreateWebhookInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var access = ResolveWebhookChannel(caller, input.ChannelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (CountWebhooksUnderLock(channel.Id) >= MaxWebhooksPerChannel)
            {
                return new StateFailure(StateFailureKind.MaxWebhooks, channel.Id);
            }

            var botId = _botId ?? throw new InvalidOperationException("The fake has no bot identity.");
            var now = ReadClock();
            var id = ResolveNewId(null, now);
            var audit = PrepareAuditUnderLock(_guilds[channel.GuildId!.Value], AuditLogAction.WebhookCreate, id, now);
            _assigned.Add(id);
            var webhook = new WebhookEntity(id, channel.GuildId!.Value, input.CreatorId, NextOrdinal())
            {
                ApplicationId = botId,
                Token = WebhookTokenOf(id),
                ChannelId = channel.Id,
                Name = input.Name,
                AvatarHash = input.AvatarHash,
            };
            _webhooks.Add(id, webhook);
            Publish(new WebhooksUpdated(NextChangeNumber(), webhook.GuildId, webhook.ChannelId));
            RecordAuditUnderLock(audit, AuditChanges.Webhook(before: null, webhook.ToSnapshot()));
            return DetailsOf(webhook);
        }
    }

    /// <summary>
    /// Follows an announcement channel: creates a follower webhook (type 2) in the target channel, named after the guild of the followed
    /// channel with its icon (the example of <c>webhook.mdx</c>), and posts the <c>CHANNEL_FOLLOW_ADD</c> system message there. Refusals, in
    /// order: the followed channel (<see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/>), its type
    /// (<see cref="StateFailureKind.CannotExecuteInDm"/>, <see cref="StateFailureKind.CannotExecuteOnChannelType"/> for any other channel
    /// than an announcement one), then the target channel: its existence and access, <see cref="RoutePermissions.ManageWebhooks"/> there
    /// (<c>channel.mdx</c>), its type (a text channel only), its 15 webhooks (<see cref="StateFailureKind.MaxWebhooks"/>). Following twice
    /// creates two webhooks. Publishes <see cref="WebhooksUpdated"/> for the target channel, then <see cref="MessageCreated"/>.
    /// </summary>
    internal StateResult<WebhookDetails> FollowChannel(StateCaller caller, FollowChannelInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var sourceAccess = ResolveOperationChannelUnderLock(caller, input.ChannelId, ref instant);
            if (!sourceAccess.TryGetValue(out var source))
            {
                return sourceAccess.Failure;
            }

            if (ChannelTraits.Of(source.Kind).Family == ChannelFamily.Private)
            {
                return new StateFailure(StateFailureKind.CannotExecuteInDm, source.Id);
            }

            if (source.Kind != ChannelKind.GuildAnnouncement)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, source.Id);
            }

            var targetAccess = ResolveWebhookChannel(caller, input.TargetChannelId, ref instant);
            if (!targetAccess.TryGetValue(out var target))
            {
                return targetAccess.Failure;
            }

            if (target.Kind != ChannelKind.GuildText)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, target.Id);
            }

            if (CountWebhooksUnderLock(target.Id) >= MaxWebhooksPerChannel)
            {
                return new StateFailure(StateFailureKind.MaxWebhooks, target.Id);
            }

            var sourceGuild = _guilds[source.GuildId!.Value];
            var targetGuild = _guilds[target.GuildId!.Value];
            var creator = _users[input.CreatorId];
            var now = instant ?? ReadClock();

            // Every ID is allocated before the first write.
            var id = ResolveNewId(null, now);
            _assigned.Add(id);
            var messageId = ResolveNewId(null, now);
            _assigned.Add(messageId);
            var audit = PrepareAuditUnderLock(targetGuild, AuditLogAction.WebhookCreate, id, now);

            var webhook = new WebhookEntity(id, targetGuild.Id, input.CreatorId, NextOrdinal())
            {
                Follows = new FollowedSourceValue(sourceGuild.Id, source.Id),
                ChannelId = target.Id,
                Name = sourceGuild.Name,
                AvatarHash = sourceGuild.IconHash,
            };
            _webhooks.Add(id, webhook);
            Publish(new WebhooksUpdated(NextChangeNumber(), webhook.GuildId, webhook.ChannelId));

            // message.mdx, « Channel Follow Add messages »: channel_id and guild_id of the followed channel, no message_id.
            var system = new MessageEntity(messageId, target.Id, creator.Id, NextOrdinal())
            {
                Type = ChannelFollowAddMessageType,
                Content = webhook.Name,
                Reference = new MessageReferenceValue(MessageId: null, source.Id, sourceGuild.Id),
            };
            StoreMessageUnderLock(target, system, now);
            Publish(
                new MessageCreated(
                    NextChangeNumber(),
                    Snapshot(system, target.GuildId),
                    creator.ToSnapshot(),
                    AuthorMemberOf(target, creator.Id)
                )
            );
            RecordAuditUnderLock(audit, AuditChanges.Webhook(before: null, webhook.ToSnapshot()));
            return DetailsOf(webhook);
        }
    }

    /// <summary>
    /// Reads a webhook by its ID: <see cref="StateFailureKind.UnknownWebhook"/>, the guild of the webhook, then, for a webhook the
    /// application does not own (a follower), <see cref="RoutePermissions.ManageWebhooks"/> in its channel (<c>webhook.mdx</c>).
    /// </summary>
    internal StateResult<WebhookDetails> GetWebhook(StateCaller caller, ulong webhookId)
    {
        lock (_gate)
        {
            var found = ResolveWebhookUnderLock(caller, webhookId);
            if (!found.TryGetValue(out var webhook))
            {
                return found.Failure;
            }

            if (
                webhook.ApplicationId != _botId
                && CheckChannelPermissionsUnderLock(caller, _channels[webhook.ChannelId], RoutePermissions.ManageWebhooks) is { } missing
            )
            {
                return missing;
            }

            return DetailsOf(webhook);
        }
    }

    /// <summary>
    /// Changes a webhook of the bot. Refusals, in order: as <see cref="GetWebhook"/>, <see cref="RoutePermissions.ManageWebhooks"/> in the
    /// channel of the webhook (<see cref="StateFailureKind.MissingPermissions"/>), then the channel to move it to: unknown, its access,
    /// the same permission there, its type (a text channel only for a follower), of another guild
    /// (<see cref="StateFailureKind.UnknownChannel"/>) and its 15 webhooks.
    /// Publishes <see cref="WebhooksUpdated"/>, for the channel left first when the webhook moves.
    /// </summary>
    internal StateResult<WebhookDetails> ModifyWebhook(StateCaller caller, ulong webhookId, ModifyWebhookInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var found = ResolveManagedWebhookUnderLock(caller, webhookId);
            if (!found.TryGetValue(out var webhook))
            {
                return found.Failure;
            }

            if (input.ChannelId is { } targetId && targetId != webhook.ChannelId)
            {
                var access = ResolveWebhookChannel(caller, targetId);
                if (!access.TryGetValue(out var target))
                {
                    return access.Failure;
                }

                if (webhook.Follows is not null && target.Kind != ChannelKind.GuildText)
                {
                    return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, target.Id);
                }

                if (target.GuildId != webhook.GuildId)
                {
                    return new StateFailure(StateFailureKind.UnknownChannel, target.Id);
                }

                if (CountWebhooksUnderLock(target.Id) >= MaxWebhooksPerChannel)
                {
                    return new StateFailure(StateFailureKind.MaxWebhooks, target.Id);
                }
            }

            return ApplyWebhookChangeUnderLock(webhook, input);
        }
    }

    /// <summary>
    /// Deletes a webhook of the bot; the messages it sent stay. Refusals as <see cref="GetWebhook"/>, then
    /// <see cref="RoutePermissions.ManageWebhooks"/> in the channel of the webhook.
    /// </summary>
    internal StateResult<WebhookDetails> DeleteWebhook(StateCaller caller, ulong webhookId)
    {
        lock (_gate)
        {
            var found = ResolveManagedWebhookUnderLock(caller, webhookId);
            return found.TryGetValue(out var webhook) ? RemoveWebhookUnderLock(webhook) : found.Failure;
        }
    }

    // ----- Routes of the webhook token ---------------------------------------------------------

    /// <summary>
    /// Reads a webhook through its token: <see cref="StateFailureKind.UnknownWebhook"/>, then
    /// <see cref="StateFailureKind.InvalidWebhookToken"/>.
    /// </summary>
    internal StateResult<WebhookDetails> GetWebhookByToken(ulong webhookId, string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            var found = ResolveWebhookTokenUnderLock(webhookId, token);
            return found.TryGetValue(out var webhook) ? DetailsOf(webhook) : found.Failure;
        }
    }

    /// <summary>Changes the name and avatar of a webhook through its token (no <c>channel_id</c> this way).</summary>
    internal StateResult<WebhookDetails> ModifyWebhookByToken(ulong webhookId, string token, ModifyWebhookInput input)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var found = ResolveWebhookTokenUnderLock(webhookId, token);
            return found.TryGetValue(out var webhook)
                ? ApplyWebhookChangeUnderLock(webhook, input with { ChannelId = null })
                : found.Failure;
        }
    }

    /// <summary>Deletes a webhook through its token.</summary>
    internal StateResult<WebhookDetails> DeleteWebhookByToken(ulong webhookId, string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            var found = ResolveWebhookTokenUnderLock(webhookId, token);
            return found.TryGetValue(out var webhook) ? RemoveWebhookUnderLock(webhook) : found.Failure;
        }
    }

    /// <summary>
    /// Sends a message as a webhook (<c>Execute Webhook</c>). Its author is synthetic (the webhook's ID, the name and avatar given or the
    /// webhook's ones), it has no member and every mention it writes counts unless <c>allowed_mentions</c> says otherwise
    /// (<c>message.mdx</c>, « Default Settings for Allowed Mentions »). The bot that created the webhook limits what it writes, without
    /// refusing (<see cref="WebhookPermissionsUnderLock"/>): its mentions, its external emojis and its <c>tts</c>. Refusals, in order: the webhook and token,
    /// both <c>thread_id</c> and <c>thread_name</c>, a <c>thread_id</c> that is not a thread of the webhook's channel
    /// (<see cref="StateFailureKind.UnknownChannel"/>), then the forum or media channel without a thread
    /// (<see cref="StateFailureKind.WebhookThreadRequired"/>) or a <c>thread_name</c> elsewhere
    /// (<see cref="StateFailureKind.WebhookThreadNameOutsideForum"/>), and for a new post its name
    /// (<see cref="StateFailureKind.InvalidChannelName"/>), then its tags (<see cref="StateFailureKind.UnknownTag"/>,
    /// <see cref="StateFailureKind.TagRequired"/>).
    /// <para>
    /// With <c>thread_id</c> the message goes to the thread, which it unarchives, even locked (hypothesis T27, UR-208): <see cref="ThreadUpdated"/>
    /// then precedes <see cref="MessageCreated"/>. With <c>thread_name</c> it is the first message of a new post, whose <c>owner_id</c> is the
    /// ID of the webhook (hypothesis T27): <see cref="ThreadCreated"/>, then <see cref="MessageCreated"/>. A webhook is no user: it joins
    /// neither, and none of its permissions is judged.
    /// </para>
    /// </summary>
    internal StateResult<MessageSnapshot> ExecuteWebhook(ulong webhookId, string token, ExecuteWebhookInput input)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var found = ResolveWebhookTokenUnderLock(webhookId, token);
            if (!found.TryGetValue(out var webhook))
            {
                return found.Failure;
            }

            DateTimeOffset? instant = null;
            RunDeadlinesOfChannelUnderLock(webhook.ChannelId, ref instant);

            var channel = _channels[webhook.ChannelId];
            var target = channel;
            if (input.ThreadId is { } threadId)
            {
                if (input.ThreadName is not null)
                {
                    return new StateFailure(StateFailureKind.WebhookThreadConflict, webhook.Id);
                }

                if (!channel.ThreadIds.Contains(threadId))
                {
                    return new StateFailure(StateFailureKind.UnknownChannel, threadId);
                }

                target = _channels[threadId];
            }
            else if (ChannelTraits.Of(channel.Kind).Family == ChannelFamily.Forum)
            {
                return input.ThreadName is { } name
                    ? CreateWebhookPostUnderLock(webhook, channel, name, input, instant)
                    : new StateFailure(StateFailureKind.WebhookThreadRequired, channel.Id);
            }
            else if (input.ThreadName is not null)
            {
                return new StateFailure(StateFailureKind.WebhookThreadNameOutsideForum, channel.Id);
            }

            // Every ID is allocated before the first write: a generator that throws leaves the thread archived and the channel as it was.
            var now = instant ?? ReadClock();
            var id = ResolveNewId(null, now);
            _assigned.Add(id);
            var message = BuildWebhookMessageUnderLock(webhook, id, target, input, now);
            UnarchiveForNewMessageUnderLock(target, now);
            StoreMessageUnderLock(target, message, now);

            var snapshot = Snapshot(message, target.GuildId);
            Publish(new MessageCreated(NextChangeNumber(), snapshot, message.Webhook!.Author, AuthorMember: null));
            return snapshot;
        }
    }

    // The post of a thread_name: the tags are judged as the bot's are, but no permission is, so a moderated tag is accepted (hypothesis T27,
    // UR-208). Call only under the lock.
    private StateResult<MessageSnapshot> CreateWebhookPostUnderLock(
        WebhookEntity webhook,
        ChannelEntity forum,
        string name,
        ExecuteWebhookInput input,
        DateTimeOffset? instant
    )
    {
        if (!IsValidChannelName(name))
        {
            return new StateFailure(StateFailureKind.InvalidChannelName, forum.Id);
        }

        ImmutableArray<ulong> tags = [.. input.AppliedTagIds.Distinct()];
        if (CheckPostTags(forum, [], tags, requiresTag: true, mayModerate: true) is { } refusedTags)
        {
            return refusedTags;
        }

        var now = instant ?? ReadClock();
        var id = ResolveNewId(null, now);
        _assigned.Add(id);
        var post = NewPost(id, forum, new CreateThreadInput(forum.Id, name, webhook.Id), tags, now);
        var first = BuildWebhookMessageUnderLock(webhook, id, post, input, now);
        return StorePostUnderLock(_guilds[webhook.GuildId], forum, post, first, first.Webhook!.Author, authorMember: null, now).Message;
    }

    // Builds a new message of a webhook once nothing can refuse it any more: it allocates the IDs the message contains and writes nothing
    // else. The channel may be a post that is not stored yet: its permissions are those of its parent. Call only under the lock.
    private MessageEntity BuildWebhookMessageUnderLock(
        WebhookEntity webhook,
        ulong id,
        ChannelEntity channel,
        ExecuteWebhookInput input,
        DateTimeOffset now
    )
    {
        var sent = input.Message;
        var attachments = AllocateAttachments(sent.Attachments, now);
        var author = WebhookAuthor(webhook.Id, input.Username ?? webhook.Name, input.AvatarHash ?? webhook.AvatarHash);
        var permissions = WebhookPermissionsUnderLock(webhook, channel);
        var message = new MessageEntity(id, channel.Id, webhook.Id, NextOrdinal())
        {
            Content = sent.Content ?? string.Empty,
            Tts = sent.Tts && (permissions & (ulong)Permissions.SendTtsMessages) != 0,
            Flags = (sent.Flags ?? 0) & WebhookMessageFlags,
            Components = CompleteComponents(sent.Components, channel.Id, attachments, now) ?? MessageComponents.Empty,
            Poll = sent.Poll is { } poll ? CreatePoll(poll, now) : null,
            Webhook = new MessageWebhookValue(webhook.ApplicationId, author),
        };
        if (sent.Embeds is { } embeds)
        {
            message.Embeds.AddRange(AttachmentLinks.Rewrite(embeds, channel.Id, attachments));
        }

        message.Attachments.AddRange(attachments);
        var writes = MessageWritePermissions.From(permissions);
        ApplyMentions(message, channel.GuildId, sent.AllowedMentions, repliedAuthorId: null, writes);
        return message;
    }

    /// <summary>
    /// Reads a message the webhook sent. Refusals, in order: the webhook and token, a <c>thread_id</c> that is no thread of the webhook's
    /// channel (<see cref="StateFailureKind.UnknownChannel"/>), then <see cref="StateFailureKind.UnknownMessage"/>. A message of a thread is
    /// only found with the <c>thread_id</c> of that thread, a message of a channel only without one (hypothesis T27, UR-208). A message sent
    /// to a channel before the webhook moved is still read.
    /// </summary>
    internal StateResult<MessageSnapshot> GetWebhookMessage(ulong webhookId, string token, ulong? messageId, ulong? threadId)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveWebhookMessageUnderLock(webhookId, token, messageId, threadId, ref now);
            return found.TryGetValue(out var message) ? Snapshot(message, _channels[message.ChannelId].GuildId) : found.Failure;
        }
    }

    /// <summary>
    /// Edits a message the webhook sent: the absent fields stay unchanged, the author too. The text it rewrites (mentions and external
    /// emojis) is limited by the bot that created the webhook, as it is now, in the channel of the message (<see cref="WebhookPermissionsUnderLock"/>). Refusals as
    /// <see cref="GetWebhookMessage"/>, then a message with a poll (<see cref="StateFailureKind.CannotEditPollMessage"/>), an archived thread
    /// (<see cref="StateFailureKind.ThreadArchived"/>; a locked one is not refused: the token judges no permission, hypothesis), an unknown
    /// retained attachment, the components the flags do not allow and a message left empty. Publishes <see cref="MessageEdited"/>.
    /// </summary>
    internal StateResult<MessageSnapshot> EditWebhookMessage(
        ulong webhookId,
        string token,
        ulong? messageId,
        ulong? threadId,
        InteractionWebhookMessageInput input
    )
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveWebhookMessageUnderLock(webhookId, token, messageId, threadId, ref now);
            if (!found.TryGetValue(out var message))
            {
                return found.Failure;
            }

            if (message.Poll is not null)
            {
                return new StateFailure(StateFailureKind.CannotEditPollMessage, message.Id);
            }

            if (CheckThreadNotArchived(_channels[message.ChannelId]) is { } archived)
            {
                return archived;
            }

            if (UnknownAttachmentIndex(message, input.RetainedAttachments) is { } unknown)
            {
                return new StateFailure(StateFailureKind.UnknownAttachment, message.Id, Index: unknown);
            }

            if (
                MessageComponents.CheckEdited(
                    EditedFlags(message, input.Flags),
                    input.Components,
                    input.ChangeContent ? input.Content ?? string.Empty : message.Content,
                    input.Embeds?.Count ?? message.Embeds.Count,
                    message.Stickers.Length > 0
                ) is
                { } refusal
            )
            {
                return new StateFailure(StateFailureKind.InvalidMessageComponents, message.Id, Components: refusal);
            }

            if (WouldBeEmpty(message, input))
            {
                return new StateFailure(StateFailureKind.EmptyMessage, message.Id);
            }

            var permissions = WebhookPermissionsUnderLock(_webhooks[webhookId], _channels[message.ChannelId]);
            return ApplyInteractionEditUnderLock(message, input, now ?? ReadClock(), MessageWritePermissions.From(permissions));
        }
    }

    /// <summary>
    /// Deletes a message the webhook sent and publishes <see cref="MessageDeleted"/>. Refusals as <see cref="GetWebhookMessage"/>: a message
    /// of an archived thread is deleted (<c>threads.mdx</c>), locked too (hypothesis, the token judges no permission).
    /// </summary>
    internal StateResult<MessageSnapshot> DeleteWebhookMessage(ulong webhookId, string token, ulong? messageId, ulong? threadId)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveWebhookMessageUnderLock(webhookId, token, messageId, threadId, ref now);
            if (!found.TryGetValue(out var message))
            {
                return found.Failure;
            }

            var channel = _channels[message.ChannelId];
            var snapshot = Snapshot(message, channel.GuildId);
            ForgetMessageUnderLock(message.Id);
            channel.MessageIds.Remove(message.Id);
            Publish(new MessageDeleted(NextChangeNumber(), channel.GuildId, channel.Id, message.Id));
            return snapshot;
        }
    }

    // ----- Helpers (call only under the lock) ----------------------------------------------------

    // A channel that takes webhooks: a text, announcement, voice, stage, forum or media channel of a guild, never a thread. The bot needs
    // MANAGE_WEBHOOKS there, judged after the access and before the type; a private channel has no permission.
    private StateResult<ChannelEntity> ResolveWebhookChannel(StateCaller caller, ulong channelId)
    {
        DateTimeOffset? now = null;
        return ResolveWebhookChannel(caller, channelId, ref now);
    }

    // The same, for an operation that also writes with the instant of its resolution (ResolveOperationChannelUnderLock).
    private StateResult<ChannelEntity> ResolveWebhookChannel(StateCaller caller, ulong channelId, ref DateTimeOffset? now)
    {
        var access = ResolveOperationChannelUnderLock(caller, channelId, ref now);
        if (!access.TryGetValue(out var channel))
        {
            return access.Failure;
        }

        if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageWebhooks) is { } missing)
        {
            return missing;
        }

        return ChannelTraits.Of(channel.Kind).Family switch
        {
            ChannelFamily.Private => new StateFailure(StateFailureKind.CannotExecuteInDm, channel.Id),
            ChannelFamily.Category or ChannelFamily.Thread => new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channel.Id),
            _ => channel,
        };
    }

    private StateResult<WebhookEntity> ResolveWebhookUnderLock(StateCaller caller, ulong webhookId)
    {
        if (!_webhooks.TryGetValue(webhookId, out var webhook))
        {
            return new StateFailure(StateFailureKind.UnknownWebhook, webhookId);
        }

        var access = ResolveOperationGuildUnderLock(caller, webhook.GuildId, GuildAccessProfile.Denied);
        return access.IsSuccess ? webhook : access.Failure;
    }

    // A webhook the caller may change or delete: these routes have no scope, so the permission is judged here alone, in the channel of the
    // webhook, after its existence and the access to its guild.
    private StateResult<WebhookEntity> ResolveManagedWebhookUnderLock(StateCaller caller, ulong webhookId)
    {
        var found = ResolveWebhookUnderLock(caller, webhookId);
        if (!found.TryGetValue(out var webhook))
        {
            return found.Failure;
        }

        return CheckChannelPermissionsUnderLock(caller, _channels[webhook.ChannelId], RoutePermissions.ManageWebhooks) is { } missing
            ? missing
            : webhook;
    }

    // What limits the writes made with the token of an incoming webhook (ADR 0019, § 2): when a bot created it, that bot's permissions in
    // the channel of the message, overwrites included (message.mdx, "Allowed Mentions Object"; change-log.mdx, 2022-06-29), computed and
    // read at each call, and none once it has left the guild (hypothesis, UR-210). A webhook a user created is not limited. It filters what
    // is written and never refuses.
    private ulong WebhookPermissionsUnderLock(WebhookEntity webhook, ChannelEntity channel)
    {
        if (!_users[webhook.CreatorId].IsBot)
        {
            return AllPermissions;
        }

        var guild = _guilds[webhook.GuildId];
        return _members.TryGetValue((guild.Id, webhook.CreatorId), out var creator)
            ? ChannelPermissionsUnderLock(guild, channel, creator)
            : 0;
    }

    // A follower webhook has no token: these routes do not know it (hypothesis).
    private StateResult<WebhookEntity> ResolveWebhookTokenUnderLock(ulong webhookId, string token)
    {
        if (!_webhooks.TryGetValue(webhookId, out var webhook) || webhook.Token is null)
        {
            return new StateFailure(StateFailureKind.UnknownWebhook, webhookId);
        }

        return string.Equals(webhook.Token, token, StringComparison.Ordinal)
            ? webhook
            : new StateFailure(StateFailureKind.InvalidWebhookToken, webhookId);
    }

    // A null message ID is @original, which names the response to an interaction: an incoming webhook has none (hypothesis). The message
    // found may show a poll or a thread: what is due happens first, and `now` is the instant of the operation if the clock was read.
    private StateResult<MessageEntity> ResolveWebhookMessageUnderLock(
        ulong webhookId,
        string token,
        ulong? messageId,
        ulong? threadId,
        ref DateTimeOffset? now
    )
    {
        var found = ResolveWebhookTokenUnderLock(webhookId, token);
        if (!found.TryGetValue(out var webhook))
        {
            return found.Failure;
        }

        // The webhook never leaves its guild: its channel gives the threads of every message it sent.
        RunDeadlinesOfChannelUnderLock(webhook.ChannelId, ref now);
        if (threadId is { } thread && !_channels[webhook.ChannelId].ThreadIds.Contains(thread))
        {
            return new StateFailure(StateFailureKind.UnknownChannel, thread);
        }

        if (
            messageId is not { } id
            || !_messages.TryGetValue(id, out var message)
            || message.Webhook?.WebhookId != webhookId
            || (_channels[message.ChannelId] is { Thread: not null } place ? place.Id != threadId : threadId is not null)
        )
        {
            return new StateFailure(StateFailureKind.UnknownMessage, messageId ?? 0);
        }

        return message;
    }

    // Both route families write the audit log entry here: the token routes have no author (ADR 0023, § 1), so theirs records nothing.
    private WebhookDetails ApplyWebhookChangeUnderLock(WebhookEntity webhook, ModifyWebhookInput input)
    {
        var before = webhook.ToSnapshot();
        var audit = PrepareAuditUnderLock(_guilds[webhook.GuildId], AuditLogAction.WebhookUpdate, webhook.Id, instant: null);
        webhook.Name = input.Name ?? webhook.Name;
        if (input.ChangeAvatar)
        {
            webhook.AvatarHash = input.AvatarHash;
        }

        if (input.ChannelId is { } target && target != webhook.ChannelId)
        {
            Publish(new WebhooksUpdated(NextChangeNumber(), webhook.GuildId, webhook.ChannelId));
            webhook.ChannelId = target;
        }

        Publish(new WebhooksUpdated(NextChangeNumber(), webhook.GuildId, webhook.ChannelId));
        RecordAuditUnderLock(audit, AuditChanges.Webhook(before, webhook.ToSnapshot()));
        return DetailsOf(webhook);
    }

    private WebhookDetails RemoveWebhookUnderLock(WebhookEntity webhook)
    {
        var details = DetailsOf(webhook);
        var audit = PrepareAuditUnderLock(_guilds[webhook.GuildId], AuditLogAction.WebhookDelete, webhook.Id, instant: null);
        _webhooks.Remove(webhook.Id);
        Publish(new WebhooksUpdated(NextChangeNumber(), webhook.GuildId, webhook.ChannelId));
        RecordAuditUnderLock(audit, AuditChanges.Webhook(details.Webhook, after: null));
        return details;
    }

    // The webhooks of a channel leave the state with it, without a fact of their own.
    private void RemoveWebhooksOfChannelUnderLock(ulong channelId)
    {
        foreach (var id in _webhooks.Values.Where(webhook => webhook.ChannelId == channelId).Select(webhook => webhook.Id).ToArray())
        {
            _webhooks.Remove(id);
        }
    }

    private int CountWebhooksUnderLock(ulong channelId) => _webhooks.Values.Count(webhook => webhook.ChannelId == channelId);

    // The source of a follower is read at each call: "absent if the webhook creator has since lost access to the guild where the followed
    // channel resides" (webhook.mdx), lost access meaning here no longer a member, and absent too once the followed channel is deleted
    // (hypothesis). Call only under the lock.
    private WebhookDetails DetailsOf(WebhookEntity webhook)
    {
        WebhookSourceSnapshot? source = null;
        if (
            webhook.Follows is { } follows
            && _channels.TryGetValue(follows.ChannelId, out var channel)
            && _members.ContainsKey((follows.GuildId, webhook.CreatorId))
        )
        {
            var guild = _guilds[follows.GuildId];
            source = new(guild.Id, guild.Name, guild.IconHash, channel.Id, channel.Name ?? string.Empty);
        }

        return new(webhook.ToSnapshot(), _users[webhook.CreatorId].ToSnapshot(), source);
    }

    private static UserSnapshot WebhookAuthor(ulong webhookId, string name, string? avatarHash) =>
        new(webhookId, name, GlobalName: null, avatarHash, BannerHash: null, IsBot: true, Snowflake.CreatedAt(webhookId), Ordinal: 0);

    // The followers a published message is copied to, in the order they followed: those of the channel, when a user wrote the message. A
    // poll, a forward and a system message are not copied (hypothesis). Call only under the lock.
    private WebhookEntity[] FollowersToRelayToUnderLock(ChannelEntity source, MessageEntity message) =>
        !IsUserMessageType(message.Type) || message.Poll is not null || message.Forwarded is not null
            ? []
            : [.. _webhooks.Values.Where(webhook => webhook.Follows?.ChannelId == source.Id).OrderBy(webhook => webhook.Ordinal)];

    // Copies a published message to the channel of a follower: a message of the webhook, flagged IS_CROSSPOST, whose reference names the
    // original (message.mdx, « Crosspost messages »). Its type is 0 whatever the original's (the documented example), its mentions,
    // mention_roles and mention_everyone are empty, it keeps the text as written and the attachments of the original, URLs included
    // (hypotheses), and it names the channels of the text in mention_channels, as they are now. A copy published again keeps the channels and
    // the attachment URLs of the first original. The copy is not edited or deleted with the original. Call only under the lock, once nothing
    // can refuse it any more.
    private void RelayMessageUnderLock(WebhookEntity follower, ChannelEntity source, MessageEntity original, ulong id, DateTimeOffset now)
    {
        var target = _channels[follower.ChannelId];
        var author = WebhookAuthor(follower.Id, follower.Name, follower.AvatarHash);
        var copy = new MessageEntity(id, target.Id, follower.Id, NextOrdinal())
        {
            Content = original.Content,
            Flags = IsCrosspostFlag | (original.Flags & (SuppressEmbedsFlag | VoiceMessageFlag | MessageComponents.ComponentsV2Flag)),
            Components = original.Components,
            Stickers = original.Stickers,
            Reference = new MessageReferenceValue(original.Id, source.Id, source.GuildId),
            Webhook = new MessageWebhookValue(ApplicationId: null, author),
            AttachmentSourceChannelId = original.AttachmentSourceChannelId ?? source.Id,
            ChannelMentions =
                (original.Flags & IsCrosspostFlag) != 0
                    ? original.ChannelMentions
                    : PublicChannelMentionsUnderLock(original, source.GuildId!.Value),
        };
        copy.Embeds.AddRange(original.Embeds);
        copy.Attachments.AddRange(original.Attachments);
        StoreMessageUnderLock(target, copy, now);
        Publish(new MessageCreated(NextChangeNumber(), Snapshot(copy, target.GuildId), author, AuthorMember: null));
    }

    // The mention_channels of a copy (message.mdx, note 3 of the message object: « Only textual channels that are visible to everyone in a
    // public guild will ever be included »): the channels of the followed channel's guild its text names, once each, in order, that take
    // messages and that @everyone sees. A private thread is not one. That voice channels, stages and public threads are « textual channels »
    // is a hypothesis, as is not judging whether the guild is « lurkable » (UR-249).
    private ImmutableArray<ChannelMentionValue> PublicChannelMentionsUnderLock(MessageEntity message, ulong guildId)
    {
        var guild = _guilds[guildId];
        var mentions = ImmutableArray.CreateBuilder<ChannelMentionValue>();
        foreach (Match match in MentionTextsOf(message).SelectMany(text => ChannelMentionPattern().Matches(text)))
        {
            if (
                ulong.TryParse(match.Groups["channel"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var channelId)
                && _channels.TryGetValue(channelId, out var channel)
                && channel.GuildId == guildId
                && channel.Kind != ChannelKind.PrivateThread
                && ChannelTraits.Of(channel.Kind).IsMessageable
                // What @everyone alone may do in the channel.
                && (InstalledApplicationPermissionsUnderLock(guild, channel) & ViewChannelPermission) != 0
                && mentions.All(mention => mention.Id != channelId)
            )
            {
                mentions.Add(new(channelId, guildId, channel.Name ?? string.Empty, channel.Kind));
            }
        }

        return mentions.ToImmutable();
    }

    // 68 characters of the URL-safe base 64 alphabet, the shape of a Discord webhook token, derived from the webhook's ID.
    private static string WebhookTokenOf(ulong webhookId)
    {
        Span<byte> seed = stackalloc byte[sizeof(ulong) + 1];
        BinaryPrimitives.WriteUInt64LittleEndian(seed, webhookId);
        Span<byte> bytes = stackalloc byte[2 * SHA256.HashSizeInBytes];
        SHA256.HashData(seed, bytes);
        seed[^1] = 1;
        SHA256.HashData(seed, bytes[SHA256.HashSizeInBytes..]);
        return Base64Url.EncodeToString(bytes)[..WebhookTokenLength];
    }
}
