using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Completes a fact with the users its Gateway dispatch names and the fact alone does not carry, read under the lock of the commit (ADR 0009,
    /// § 5: the translation is a pure function of the fact, it never reads the state). Only the facts queued for the Gateway are completed, in this
    /// single place, so the operations that commit them stay unchanged:
    /// <list type="bullet">
    /// <item><see cref="MessageCreated"/>, <see cref="MessageEdited"/>: <see cref="MessageUsers"/> (mentions, author and mentions of the replied-to
    /// message, and their memberships in the message's guild);</item>
    /// <item><see cref="ChannelCreated"/>, <see cref="ChannelUpdated"/>, <see cref="ChannelDeleted"/> of a group DM: its recipients;</item>
    /// <item><see cref="ReactionAdded"/>, <see cref="TypingStarted"/> with a membership: the user, for the <c>member.user</c> of the dispatch;</item>
    /// <item><see cref="GuildUpdated"/>: the guild's roles, for the guild object of <c>GUILD_UPDATE</c>;</item>
    /// <item><see cref="InviteCreated"/> with a target user: that user, for the <c>target_user</c> of <c>INVITE_CREATE</c>.</item>
    /// </list>
    /// Every other fact is returned as it is. Call only under the lock.
    /// </summary>
    /// <param name="change">The committed fact.</param>
    /// <returns>The fact to queue.</returns>
    private StateChange WithGatewayContextUnderLock(StateChange change) =>
        change switch
        {
            MessageCreated created => created with { Users = MessageUsersUnderLock(created.Message) },
            MessageEdited edited => edited with { Users = MessageUsersUnderLock(edited.Message) },
            ChannelCreated { Channel.Kind: ChannelKind.GroupDm } created => created with
            {
                Recipients = RecipientsUnderLock(created.Channel),
            },
            ChannelUpdated { Channel.Kind: ChannelKind.GroupDm } updated => updated with
            {
                Recipients = RecipientsUnderLock(updated.Channel),
            },
            ChannelDeleted { Channel.Kind: ChannelKind.GroupDm } deleted => deleted with
            {
                Recipients = RecipientsUnderLock(deleted.Channel),
            },
            ReactionAdded { Member: not null } added => added with { User = UserOrNullUnderLock(added.UserId) },
            TypingStarted { Member: not null } typing => typing with { User = UserOrNullUnderLock(typing.UserId) },
            GuildUpdated updated => updated with { Roles = GuildRolesUnderLock(updated.Guild.Id) },
            InviteCreated { Invite.TargetUserId: { } targetId } created => created with { TargetUser = UserOrNullUnderLock(targetId) },
            _ => change,
        };

    /// <summary>
    /// Whether a fact happened in a private channel the bot is not part of and is not one the bot is told about anyway (ADR 0014,
    /// amendment 14B, § 2): such a fact is committed and numbered, but not queued for the Gateway. The bot is told about its interactions
    /// (<see cref="InteractionCreated"/>) and about ephemeral messages. A new fact about the channel itself belongs here, a new fact of what
    /// happens in a channel in <see cref="ContentChannelOf"/>, unless a private channel can never have it (an invite:
    /// <see cref="ResolveInvitableChannel"/> refuses the channel). Call only under the lock.
    /// </summary>
    private bool IsBotAbsentChannelFactUnderLock(StateChange change) =>
        change switch
        {
            // The snapshot of the fact: the channel of a ChannelDeleted is no longer in _channels.
            ChannelCreated created => created.Channel.BotAbsent,
            ChannelUpdated updated => updated.Channel.BotAbsent,
            ChannelDeleted deleted => deleted.Channel.BotAbsent,
            ChannelRecipientRemoved removed => removed.Channel.BotAbsent,
            _ => ContentChannelOf(change) is { } channelId && IsBotAbsentUnderLock(channelId),
        };

    /// <summary>
    /// The channel whose content a fact tells: messages, reactions, poll votes, pins, typing. Only a bot that is part of the private channel, or sees the
    /// guild channel (<see cref="IsUnseenByBotUnderLock"/>), is told about it. <see langword="null"/> for any other fact, and for an ephemeral
    /// message: it is addressed to its interaction, whatever the bot sees of the channel.
    /// </summary>
    private static ulong? ContentChannelOf(StateChange change) =>
        change switch
        {
            MessageCreated created => (created.Message.Flags & EphemeralFlag) == 0 ? created.Message.ChannelId : null,
            MessageEdited edited => (edited.Message.Flags & EphemeralFlag) == 0 ? edited.Message.ChannelId : null,
            MessageDeleted deleted => deleted.IsEphemeral ? null : deleted.ChannelId,
            MessagesBulkDeleted bulk => bulk.ChannelId,
            ReactionAdded added => added.ChannelId,
            ReactionRemoved removed => removed.ChannelId,
            ReactionsCleared cleared => cleared.ChannelId,
            ReactionEmojiCleared cleared => cleared.ChannelId,
            ChannelPinsUpdated pins => pins.ChannelId,
            TypingStarted typing => typing.ChannelId,
            PollVoteAdded vote => vote.ChannelId,
            PollVoteRemoved vote => vote.ChannelId,
            _ => null,
        };

    private bool IsBotAbsentUnderLock(ulong channelId) => _channels.TryGetValue(channelId, out var channel) && channel.BotAbsent;

    // The roles in the order of GET /guilds/{guild_id} (DetailsOf), so GUILD_UPDATE and the REST guild object never differ.
    private ImmutableArray<RoleSnapshot> GuildRolesUnderLock(ulong guildId) =>
        _guilds.TryGetValue(guildId, out var guild) ? DetailsOf(guild).Roles : [];

    private MessageUsers MessageUsersUnderLock(MessageSnapshot message)
    {
        // A list keeps the order of first appearance; the set makes the duplicate check linear.
        var ids = new List<ulong>();
        var seen = new HashSet<ulong> { message.AuthorId };
        void Add(ulong id)
        {
            if (seen.Add(id))
            {
                ids.Add(id);
            }
        }

        foreach (var id in message.MentionUserIds)
        {
            Add(id);
        }

        // The users an interaction message names besides its author (M2-15): who invoked it, the target of a user command, the opener's invoker.
        foreach (var id in message.Interaction?.NamedUserIds() ?? [])
        {
            Add(id);
        }

        if (message.ReferencedMessage is { } referenced)
        {
            // The replied-to author may be the message's author, which the fact already carries: Add skips it.
            Add(referenced.AuthorId);

            foreach (var id in referenced.MentionUserIds.Concat(referenced.Interaction?.NamedUserIds() ?? []))
            {
                Add(id);
            }
        }

        if (ids.Count == 0)
        {
            return MessageUsers.Empty;
        }

        var users = ids.Where(_users.ContainsKey).Select(id => _users[id].ToSnapshot()).ToImmutableArray();
        var members = message.GuildId is { } guildId
            ? ids.Where(id => _members.ContainsKey((guildId, id))).Select(id => _members[(guildId, id)].ToSnapshot()).ToImmutableArray()
            : [];
        return new MessageUsers(users, members);
    }

    private ImmutableArray<UserSnapshot> RecipientsUnderLock(ChannelSnapshot channel) =>
        [.. channel.RecipientIds.Where(_users.ContainsKey).Select(id => _users[id].ToSnapshot())];

    private UserSnapshot? UserOrNullUnderLock(ulong id) => _users.TryGetValue(id, out var user) ? user.ToSnapshot() : null;
}
