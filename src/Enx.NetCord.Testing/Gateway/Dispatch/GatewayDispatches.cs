using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// Translates a committed fact into zero, one or more dispatches (ADR 0009, § 5, step 2): a pure function, which reads only the fact and the
/// bot's ID (fixed for the fake's lifetime). One <c>&lt;Domain&gt;Dispatches.cs</c> file per domain: guilds (<see cref="GuildDispatches"/>),
/// channels, pins and typing (<see cref="ChannelDispatches"/>), threads (<see cref="ThreadDispatches"/>), messages
/// (<see cref="MessageDispatches"/>), reactions (<see cref="ReactionDispatches"/>), poll votes (<see cref="PollDispatches"/>), the current
/// user (<see cref="UserDispatches"/>), members (<see cref="MemberDispatches"/>), voice states (<see cref="VoiceDispatches"/>), presences (<see cref="PresenceDispatches"/>), roles (<see cref="RoleDispatches"/>), bans
/// (<see cref="BanDispatches"/>), command permissions (<see cref="CommandDispatches"/>), invites (<see cref="InviteDispatches"/>), emojis and
/// stickers (<see cref="ExpressionDispatches"/>), webhooks (<see cref="WebhookDispatches"/>), scheduled events
/// (<see cref="ScheduledEventDispatches"/>), stages (<see cref="StageInstanceDispatches"/>), auto moderation
/// (<see cref="AutoModerationDispatches"/>), the audit log (<see cref="AuditLogDispatches"/>) and interactions (<see cref="InteractionDispatches"/>).
/// </summary>
internal static class GatewayDispatches
{
    /// <summary>Translates a fact.</summary>
    /// <param name="change">The committed fact.</param>
    /// <param name="botId">The bot's user ID: a fact about the bot's own membership translates differently, and the bot reads its own messages and those that mention it without <c>MESSAGE_CONTENT</c>. It is also the ID of the application an interaction names.</param>
    /// <returns>The dispatches, in the order they are sent; empty for a fact without Discord event.</returns>
    public static IReadOnlyList<GatewayDispatch> Translate(StateChange change, ulong botId)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change switch
        {
            // The bot joins a guild: created with it, or added later. Its MemberAdded produces nothing (hypothesis, UR-002).
            GuildCreated { Projection: { } guild } => [GuildDispatches.GuildCreateOf(guild)],
            BotJoinedGuild joined => [GuildDispatches.GuildCreateOf(joined.Guild)],
            GuildUpdated updated => [GuildDispatches.GuildUpdateOf(updated)],

            // The bot leaves or is removed: GUILD_DELETE, then its own GUILD_MEMBER_REMOVE (user.mdx, « Leave Guild »; UR-025). Both pass the
            // membership filter, since the bot was a member before the fact; nothing of the guild passes afterwards.
            MemberRemoved removed when removed.Member.UserId == botId =>
            [
                GuildDispatches.GuildDeleteOf(removed.Member.GuildId),
                MemberDispatches.RemoveOf(removed),
            ],
            MemberAdded added when added.Member.UserId == botId => [],
            MemberAdded added => [MemberDispatches.AddOf(added)],
            MemberUpdated updated => [MemberDispatches.UpdateOf(updated, concernsCurrentUser: updated.Member.UserId == botId)],
            MemberRemoved removed => [MemberDispatches.RemoveOf(removed)],

            VoiceStateUpdated updated => [VoiceDispatches.UpdateOf(updated)],

            // One fact per guild of the user. Nothing else tells a presence: a member who joins or leaves online has no PRESENCE_UPDATE
            // (hypothesis, UR-151).
            PresenceUpdated updated => [PresenceDispatches.UpdateOf(updated)],

            RoleCreated created => [RoleDispatches.CreateOf(created)],
            RoleUpdated updated => [RoleDispatches.UpdateOf(updated)],
            RoleDeleted deleted => [RoleDispatches.DeleteOf(deleted)],

            // A re-ban (BanUpdated) is internal: no second GUILD_BAN_ADD (hypothesis, UR-027).
            BanAdded added => [BanDispatches.AddOf(added)],
            BanRemoved removed => [BanDispatches.RemoveOf(removed)],

            // Discord no longer sends APPLICATION_COMMAND_CREATE/UPDATE/DELETE: the command facts are internal.
            CommandPermissionsUpdated permissions => [CommandDispatches.PermissionsUpdateOf(permissions)],

            // Channels: guild channels and group DMs; a 1:1 DM produces nothing, nor does a recipient leaving a group DM (ADR 0014, § 5).
            ChannelCreated created => ChannelDispatches.CreateOf(created),
            ChannelUpdated updated => ChannelDispatches.UpdateOf(updated),
            ChannelDeleted deleted => ChannelDispatches.DeleteOf(deleted),
            ChannelPinsUpdated pins => [ChannelDispatches.PinsUpdateOf(pins)],
            TypingStarted typing => [ChannelDispatches.TypingStartOf(typing)],

            // Threads. The ones a deleted channel takes with it have no fact, nor does a message that changes their counters.
            ThreadCreated created => ThreadDispatches.CreateOf(created),
            ThreadUpdated updated => ThreadDispatches.UpdateOf(updated),
            ThreadDeleted deleted => ThreadDispatches.DeleteOf(deleted),
            ThreadMembersUpdated updated => ThreadDispatches.MembersUpdateOf(updated, botId),
            ThreadAccessGained gained => [ThreadDispatches.ListSyncOf(gained)],

            // Messages, ephemeral ones included (to the bot, without guild).
            MessageCreated created => [MessageDispatches.CreateOf(created, botId)],
            MessageEdited edited => [MessageDispatches.UpdateOf(edited, botId)],
            MessageDeleted deleted => [MessageDispatches.DeleteOf(deleted)],
            MessagesBulkDeleted deleted => [MessageDispatches.DeleteBulkOf(deleted)],

            ReactionAdded added => [ReactionDispatches.AddOf(added)],
            ReactionRemoved removed => [ReactionDispatches.RemoveOf(removed)],
            ReactionsCleared cleared => [ReactionDispatches.RemoveAllOf(cleared)],
            ReactionEmojiCleared cleared => [ReactionDispatches.RemoveEmojiOf(cleared)],

            // A vote is no edit of its message. The end of a poll is one, then a created message: nothing here.
            PollVoteAdded added => [PollDispatches.AddOf(added)],
            PollVoteRemoved removed => [PollDispatches.RemoveOf(removed)],

            UserUpdated updated => [UserDispatches.UpdateOf(updated)],

            // Interactions delivered through the Gateway only. The bot user and its application share one ID (ADR 0004).
            InteractionCreated created => InteractionDispatches.CreateOf(created, applicationId: botId),

            // A reused invite and an expired one publish no fact (UR-088).
            InviteCreated created => [InviteDispatches.CreateOf(created)],
            InviteDeleted deleted => [InviteDispatches.DeleteOf(deleted)],

            GuildEmojisUpdated updated => [ExpressionDispatches.EmojisUpdateOf(updated)],
            GuildStickersUpdated updated => [ExpressionDispatches.StickersUpdateOf(updated)],

            // A webhook that moves publishes two facts; one that goes with its channel publishes none (UR-187).
            WebhooksUpdated updated => [WebhookDispatches.UpdateOf(updated)],

            // A stage and its scheduled event publish one fact each, in the order they are sent. The bot may be told of the stage alone: the state
            // does not queue the event of a channel the bot does not see.
            ScheduledEventCreated created => [ScheduledEventDispatches.CreateOf(created)],
            ScheduledEventUpdated updated => [ScheduledEventDispatches.UpdateOf(updated)],
            ScheduledEventDeleted deleted => [ScheduledEventDispatches.DeleteOf(deleted)],
            ScheduledEventUserAdded added => [ScheduledEventDispatches.UserAddOf(added)],
            ScheduledEventUserRemoved removed => [ScheduledEventDispatches.UserRemoveOf(removed)],
            StageInstanceCreated created => [StageInstanceDispatches.CreateOf(created)],
            StageInstanceUpdated updated => [StageInstanceDispatches.UpdateOf(updated)],
            StageInstanceDeleted deleted => [StageInstanceDispatches.DeleteOf(deleted)],

            // What a triggered rule does (the message, the alert, the timeout) has its own facts, each before the execution it goes with.
            AutoModerationRuleCreated created => [AutoModerationDispatches.CreateOf(created)],
            AutoModerationRuleUpdated updated => [AutoModerationDispatches.UpdateOf(updated)],
            AutoModerationRuleDeleted deleted => [AutoModerationDispatches.DeleteOf(deleted)],
            AutoModerationActionExecuted executed => [AutoModerationDispatches.ExecutionOf(executed, botId)],

            // After the facts of the action it records, and none for an entry that absorbs another action: the state decides both.
            AuditLogEntryCreated created => [AuditLogDispatches.CreateOf(created)],

            // The internal facts, the emojis of the application among them: Discord has no event for those.
            _ => [],
        };
    }
}
