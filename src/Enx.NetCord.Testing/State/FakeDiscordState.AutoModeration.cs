using System.Collections.Immutable;
using System.Globalization;
using NetCord;

namespace Enx.NetCord.Testing.State;

// Auto moderation (ADR 0022, § 5 and § 6, M4-REST-07C): the rules of a guild, and the one way a rule triggers, a gesture of the test that
// runs its actions. Nothing else reads the rules: no message of the bot, no edition and no member update is judged.
internal sealed partial class FakeDiscordState
{
    private const int AutoModerationAlertMessageType = 24;
    private const string AutoModerationAlertEmbedType = "auto_moderation_message";

    private static readonly RequiredPermissions ModerateMembersPermission = RequiredPermissions.All(Permissions.ModerateUsers);

    // By rule ID, for the whole fake, and the sorted IDs of the rules of each guild.
    private readonly Dictionary<ulong, AutoModerationRuleEntity> _autoModerationRules = [];
    private readonly Dictionary<ulong, SortedSet<ulong>> _autoModerationRuleIds = [];

    /// <summary>
    /// Creates a rule and publishes <see cref="AutoModerationRuleCreated"/>. Refusals, in order: the guild
    /// (<see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/>); for the bot, <c>MANAGE_GUILD</c> then
    /// <c>MODERATE_MEMBERS</c> for a timeout action (<see cref="StateFailureKind.MissingPermissions"/>); a creator the seed names who is not
    /// a member (<see cref="StateFailureKind.UnknownUser"/>, <see cref="StateFailureKind.UnknownMember"/>); what
    /// <see cref="CheckRuleUnderLock"/> refuses; too many rules of the type (<see cref="StateFailureKind.TooManyAutoModerationRules"/>).
    /// </summary>
    internal StateResult<AutoModerationRuleSnapshot> CreateAutoModerationRule(
        StateCaller caller,
        ulong guildId,
        AutoModerationRuleInput input
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied, ref now);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageAutoModeration) is { } cannotManage)
            {
                return cannotManage;
            }

            if (CheckTimeoutActionUnderLock(caller, guild, input.Actions) is { } cannotTimeOut)
            {
                return cannotTimeOut;
            }

            var creatorId = caller == StateCaller.Bot ? _botId!.Value : input.CreatorId ?? guild.OwnerId;
            if (caller == StateCaller.Fixture && input.CreatorId is not null)
            {
                if (!_users.ContainsKey(creatorId))
                {
                    return new StateFailure(StateFailureKind.UnknownUser, creatorId);
                }

                if (!_members.ContainsKey((guild.Id, creatorId)))
                {
                    return new StateFailure(StateFailureKind.UnknownMember, creatorId);
                }
            }

            var metadata = AutoModerationRules.MetadataOf(input.TriggerType, input.TriggerMetadata);
            if (CheckRuleUnderLock(guild, input.TriggerType, input.EventType, metadata, input.Actions) is { } refused)
            {
                return refused;
            }

            var max = AutoModerationRules.MaxRulesOf(input.TriggerType);
            if (RulesOfUnderLock(guild.Id).Count(rule => rule.TriggerType == input.TriggerType) >= max)
            {
                return new StateFailure(StateFailureKind.TooManyAutoModerationRules, guild.Id, Limit: max, Index: (int)input.TriggerType);
            }

            var id = ResolveNewId(input.Id, now ?? ReadClock());
            _assigned.Add(id);
            var entity = new AutoModerationRuleEntity(id, guild.Id, creatorId, input.TriggerType)
            {
                Name = input.Name,
                EventType = input.EventType,
                TriggerMetadata = metadata,
                Actions = input.Actions,
                Enabled = input.Enabled,
                ExemptRoles = input.ExemptRoles,
                ExemptChannels = input.ExemptChannels,
            };
            _autoModerationRules.Add(id, entity);
            if (!_autoModerationRuleIds.TryGetValue(guild.Id, out var ids))
            {
                ids = [];
                _autoModerationRuleIds.Add(guild.Id, ids);
            }

            ids.Add(id);
            var snapshot = SnapshotOf(entity);
            Publish(new AutoModerationRuleCreated(NextChangeNumber(), guild.Id, snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Reads a rule. Refusals, in order: the guild, <c>MANAGE_GUILD</c> for the bot, then
    /// <see cref="StateFailureKind.UnknownAutoModerationRule"/>, that of another guild included.
    /// </summary>
    internal StateResult<AutoModerationRuleSnapshot> GetAutoModerationRule(StateCaller caller, ulong guildId, ulong ruleId)
    {
        lock (_gate)
        {
            var found = ResolveManagedRuleUnderLock(caller, guildId, ruleId);
            return found.TryGetValue(out var entity) ? SnapshotOf(entity) : found.Failure;
        }
    }

    /// <summary>Lists the rules of a guild by ascending ID. Refusals: the guild, then <c>MANAGE_GUILD</c> for the bot.</summary>
    internal StateResult<ImmutableArray<AutoModerationRuleSnapshot>> ListAutoModerationRules(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageAutoModeration) is { } cannotManage
                ? cannotManage
                : ImmutableArray.CreateRange(RulesOfUnderLock(guild.Id).Select(SnapshotOf));
        }
    }

    /// <summary>
    /// Modifies a rule and publishes <see cref="AutoModerationRuleUpdated"/>, even without a change. Refusals, in order: the guild,
    /// <c>MANAGE_GUILD</c>, the rule; for the bot, <c>MODERATE_MEMBERS</c> when the actions sent time members out; then what
    /// <see cref="CheckRuleUnderLock"/> refuses of what is sent, against the trigger type of the rule.
    /// </summary>
    internal StateResult<AutoModerationRuleSnapshot> UpdateAutoModerationRule(
        StateCaller caller,
        ulong guildId,
        ulong ruleId,
        AutoModerationRuleUpdate update
    )
    {
        ArgumentNullException.ThrowIfNull(update);

        lock (_gate)
        {
            var found = ResolveManagedRuleUnderLock(caller, guildId, ruleId);
            if (!found.TryGetValue(out var entity))
            {
                return found.Failure;
            }

            var guild = _guilds[entity.GuildId];
            if (update.Actions is { } sent && CheckTimeoutActionUnderLock(caller, guild, sent) is { } cannotTimeOut)
            {
                return cannotTimeOut;
            }

            var metadata = update.TriggerMetadata is { } replacement
                ? AutoModerationRules.MetadataOf(entity.TriggerType, replacement)
                : null;
            if (CheckRuleUnderLock(guild, entity.TriggerType, update.EventType, metadata, update.Actions) is { } refused)
            {
                return refused;
            }

            entity.Name = update.Name ?? entity.Name;
            entity.EventType = update.EventType ?? entity.EventType;
            entity.TriggerMetadata = metadata ?? entity.TriggerMetadata;
            entity.Actions = update.Actions ?? entity.Actions;
            entity.Enabled = update.Enabled ?? entity.Enabled;
            entity.ExemptRoles = update.ExemptRoles ?? entity.ExemptRoles;
            entity.ExemptChannels = update.ExemptChannels ?? entity.ExemptChannels;
            var snapshot = SnapshotOf(entity);
            Publish(new AutoModerationRuleUpdated(NextChangeNumber(), entity.GuildId, snapshot));
            return snapshot;
        }
    }

    /// <summary>Deletes a rule and publishes <see cref="AutoModerationRuleDeleted"/>. Refusals as <see cref="GetAutoModerationRule"/>.</summary>
    internal StateResult<AutoModerationRuleSnapshot> DeleteAutoModerationRule(StateCaller caller, ulong guildId, ulong ruleId)
    {
        lock (_gate)
        {
            var found = ResolveManagedRuleUnderLock(caller, guildId, ruleId);
            if (!found.TryGetValue(out var entity))
            {
                return found.Failure;
            }

            var snapshot = SnapshotOf(entity);
            _autoModerationRules.Remove(entity.Id);
            _autoModerationRuleIds[entity.GuildId].Remove(entity.Id);
            Publish(new AutoModerationRuleDeleted(NextChangeNumber(), entity.GuildId, snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Makes a member write something that triggers a rule, then runs the actions of the rule by ascending type: the message is created
    /// unless an action blocks it, an alert is posted, the author is timed out. One <see cref="AutoModerationActionExecuted"/> per action
    /// that runs. The content is never compared with the rule. Refusals, in order, each writing nothing: the channel
    /// (<see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.CannotExecuteOnChannelType"/>); the rule, of the guild of
    /// the channel (<see cref="StateFailureKind.UnknownAutoModerationRule"/>), disabled
    /// (<see cref="StateFailureKind.AutoModerationRuleDisabled"/>) or about member profiles
    /// (<see cref="StateFailureKind.AutoModerationRuleNotForMessages"/>); the author (<see cref="StateFailureKind.UnknownUser"/>,
    /// <see cref="StateFailureKind.UnknownMember"/>, <see cref="StateFailureKind.AutoModerationAuthorIsBot"/>); what the rule exempts
    /// (<see cref="StateFailureKind.AutoModerationExemptRole"/>, <see cref="StateFailureKind.AutoModerationExemptChannel"/>). Every ID is
    /// allocated before the first write.
    /// </summary>
    /// <returns>The ID of the message, or <see langword="null"/> when the rule blocks it.</returns>
    internal StateResult<ulong?> TriggerAutoModerationRule(StateCaller caller, ulong channelId, AutoModerationTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var access = ResolveOperationChannelUnderLock(caller, channelId, ref instant);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (channel.GuildId is not { } guildId || !ChannelTraits.Of(channel.Kind).IsMessageable)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channel.Id);
            }

            var guild = _guilds[guildId];
            if (!_autoModerationRules.TryGetValue(trigger.RuleId, out var rule) || rule.GuildId != guildId)
            {
                return new StateFailure(StateFailureKind.UnknownAutoModerationRule, trigger.RuleId);
            }

            if (!rule.Enabled)
            {
                return new StateFailure(StateFailureKind.AutoModerationRuleDisabled, rule.Id);
            }

            if (rule.EventType != AutoModerationRuleEventType.MessageSend)
            {
                return new StateFailure(StateFailureKind.AutoModerationRuleNotForMessages, rule.Id);
            }

            if (!_users.TryGetValue(trigger.AuthorId, out var author))
            {
                return new StateFailure(StateFailureKind.UnknownUser, trigger.AuthorId);
            }

            if (!_members.TryGetValue((guildId, author.Id), out var member))
            {
                return new StateFailure(StateFailureKind.UnknownMember, author.Id);
            }

            if (author.IsBot || author.Id == _botId)
            {
                return new StateFailure(StateFailureKind.AutoModerationAuthorIsBot, author.Id);
            }

            if (CheckExemptionUnderLock(rule, channel, member) is { } exempt)
            {
                return exempt;
            }

            // Everything that can refuse has: the IDs of the message and of the alerts, before the first write.
            var now = instant ?? ReadClock();
            var actions = rule.Actions.OrderBy(action => (int)action.Type).ToArray();
            var blocked = actions.Any(action => action.Type == AutoModerationActionType.BlockMessage);
            ulong? messageId = blocked ? null : ResolveNewId(null, now);
            var alertIds = new ulong?[actions.Length];
            for (var i = 0; i < actions.Length; i++)
            {
                if (actions[i].Type == AutoModerationActionType.SendAlertMessage && _channels.ContainsKey(actions[i].ChannelId!.Value))
                {
                    alertIds[i] = ResolveNewId(null, now);
                }
            }

            if (messageId is { } id)
            {
                _assigned.Add(id);
                var input = new CreateMessageInput(channel.Id, author.Id, trigger.Content);
                var message = BuildMessageUnderLock(
                    StateCaller.Fixture,
                    id,
                    channel,
                    permissionChannel: channel,
                    input,
                    new MessageLinks(null, null, null, []),
                    now
                );
                SendMessageUnderLock(channel, message, author, now);
            }

            for (var i = 0; i < actions.Length; i++)
            {
                var action = actions[i];
                switch (action.Type)
                {
                    case AutoModerationActionType.BlockMessage:
                        break;
                    case AutoModerationActionType.SendAlertMessage when alertIds[i] is { } alertId:
                        PostAutoModerationAlertUnderLock(
                            alertId,
                            _channels[action.ChannelId!.Value],
                            author,
                            rule,
                            channel,
                            trigger,
                            messageId
                        );
                        break;
                    case AutoModerationActionType.Timeout when !IsOwnerOrAdministrator(guild, member):
                        member.CommunicationDisabledUntil = now + TimeSpan.FromSeconds(action.DurationSeconds!.Value);
                        Publish(new MemberUpdated(NextChangeNumber(), member.ToSnapshot(), author.ToSnapshot()));
                        break;
                    default:
                        // An alert channel that is gone, a timeout of the owner or of an administrator, a block of the member: nothing ran.
                        continue;
                }

                Publish(
                    new AutoModerationActionExecuted(
                        NextChangeNumber(),
                        guildId,
                        action,
                        rule.Id,
                        rule.TriggerType,
                        author.Id,
                        channel.Id,
                        messageId,
                        alertIds[i],
                        trigger.Content,
                        trigger.MatchedKeyword,
                        trigger.MatchedContent
                    )
                );
            }

            return messageId;
        }
    }

    // The exemptions of the rule: a role of the author, @everyone included, then the channel, the parent for a thread. Holding MANAGE_GUILD
    // exempts nobody (AM12).
    private static StateFailure? CheckExemptionUnderLock(AutoModerationRuleEntity rule, ChannelEntity channel, MemberEntity member)
    {
        foreach (var roleId in rule.ExemptRoles)
        {
            if (roleId == rule.GuildId || member.RoleIds.Contains(roleId))
            {
                return new StateFailure(StateFailureKind.AutoModerationExemptRole, roleId);
            }
        }

        var judged = channel.Thread is null ? channel.Id : channel.ParentId!.Value;
        return rule.ExemptChannels.Contains(judged) ? new StateFailure(StateFailureKind.AutoModerationExemptChannel, judged) : null;
    }

    // The alert of a triggered rule (AM11, the shape third parties report): a system message of the member whose content it quotes, in an
    // embed. Nobody writes it: it joins no thread, unarchives nothing and is no activity. Call only under the lock.
    private void PostAutoModerationAlertUnderLock(
        ulong alertId,
        ChannelEntity alertChannel,
        UserEntity author,
        AutoModerationRuleEntity rule,
        ChannelEntity source,
        AutoModerationTrigger trigger,
        ulong? messageId
    )
    {
        var fields = ImmutableArray.CreateBuilder<EmbedFieldValue>();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                fields.Add(new EmbedFieldValue(name, value, Inline: false));
            }
        }

        Add("rule_name", rule.Name);
        Add("channel_id", source.Id.ToString(CultureInfo.InvariantCulture));
        Add("keyword", trigger.MatchedKeyword);
        Add("keyword_matched_content", trigger.MatchedContent);
        Add("flagged_message_id", messageId?.ToString(CultureInfo.InvariantCulture));

        _assigned.Add(alertId);
        var alert = new MessageEntity(alertId, alertChannel.Id, author.Id, NextOrdinal()) { Type = AutoModerationAlertMessageType };
        alert.Embeds.Add(
            new EmbedValue(null, trigger.Content, null, null, null, null, null, null, null, fields.ToImmutable())
            {
                Type = AutoModerationAlertEmbedType,
            }
        );
        IndexMessageUnderLock(alertChannel, alert);
        Publish(
            new MessageCreated(
                NextChangeNumber(),
                Snapshot(alert, alertChannel.GuildId),
                author.ToSnapshot(),
                AuthorMemberOf(alertChannel, author.Id)
            )
        );
    }

    // What the routes require beyond MANAGE_GUILD: the bot times members out through a rule only with MODERATE_MEMBERS (AM5).
    private StateFailure? CheckTimeoutActionUnderLock(
        StateCaller caller,
        GuildEntity guild,
        EquatableArray<AutoModerationActionValue> actions
    ) =>
        actions.Any(action => action.Type == AutoModerationActionType.Timeout)
            ? CheckPermissionsUnderLock(caller, guild, channel: null, ModerateMembersPermission)
            : null;

    // What depends on the trigger type of the rule, or on the guild: the event type, the allow list, the timeout, the alert channel. What
    // is null is not sent. Call only under the lock.
    private StateFailure? CheckRuleUnderLock(
        GuildEntity guild,
        AutoModerationRuleTriggerType triggerType,
        AutoModerationRuleEventType? eventType,
        AutoModerationTriggerMetadata? metadata,
        EquatableArray<AutoModerationActionValue>? actions
    )
    {
        if (eventType is { } sent && !AutoModerationRules.Goes(triggerType, sent))
        {
            return new StateFailure(StateFailureKind.InvalidAutoModerationEventType, guild.Id);
        }

        if (metadata?.AllowList.Count > AutoModerationRules.MaxAllowListOf(triggerType))
        {
            return new StateFailure(
                StateFailureKind.TooManyAutoModerationAllowListEntries,
                guild.Id,
                Limit: AutoModerationRules.MaxAllowListOf(triggerType)
            );
        }

        for (var i = 0; i < (actions?.Count ?? 0); i++)
        {
            var action = actions!.Value[i];
            if (action.Type == AutoModerationActionType.Timeout && !AutoModerationRules.AllowsTimeout(triggerType))
            {
                return new StateFailure(StateFailureKind.InvalidAutoModerationTimeout, guild.Id, Index: i);
            }

            if (
                action.Type == AutoModerationActionType.SendAlertMessage
                && !(
                    _channels.TryGetValue(action.ChannelId!.Value, out var channel)
                    && channel.GuildId == guild.Id
                    && ChannelTraits.Of(channel.Kind).IsMessageable
                )
            )
            {
                return new StateFailure(StateFailureKind.InvalidAutoModerationAlertChannel, action.ChannelId.Value, Index: i);
            }
        }

        return null;
    }

    // The rule the caller may read or modify: the guild, the permission, then the rule of that guild. Call only under the lock.
    private StateResult<AutoModerationRuleEntity> ResolveManagedRuleUnderLock(StateCaller caller, ulong guildId, ulong ruleId)
    {
        var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
        if (!access.TryGetValue(out var guild))
        {
            return access.Failure;
        }

        if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageAutoModeration) is { } cannotManage)
        {
            return cannotManage;
        }

        return _autoModerationRules.TryGetValue(ruleId, out var entity) && entity.GuildId == guild.Id
            ? entity
            : new StateFailure(StateFailureKind.UnknownAutoModerationRule, ruleId);
    }

    // By ascending ID. Call only under the lock.
    private IEnumerable<AutoModerationRuleEntity> RulesOfUnderLock(ulong guildId) =>
        _autoModerationRuleIds.TryGetValue(guildId, out var ids) ? ids.Select(id => _autoModerationRules[id]) : [];

    private static AutoModerationRuleSnapshot SnapshotOf(AutoModerationRuleEntity entity) =>
        new(
            entity.Id,
            entity.GuildId,
            entity.CreatorId,
            entity.Name,
            entity.EventType,
            entity.TriggerType,
            entity.TriggerMetadata,
            entity.Actions,
            entity.Enabled,
            entity.ExemptRoles,
            entity.ExemptChannels
        );
}
