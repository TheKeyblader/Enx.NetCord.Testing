using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    /// <summary>The most users a group DM holds besides the bot: ten participants with the bot (ADR 0014, § 2, invariant 3).</summary>
    internal const int MaxGroupDmRecipients = 9;

    /// <summary>The most users a group DM without the bot holds: ten participants (ADR 0014, amendment 14B, § 1).</summary>
    internal const int MaxGroupDmParticipants = MaxGroupDmRecipients + 1;

    /// <summary>The most group DMs the bot belongs to at once (ADR 0014, § 2, invariant 4).</summary>
    internal const int MaxGroupDmChannels = 10;

    /// <summary>
    /// Returns the DM channel between two users, creating it if none exists, under one lock: two users never have two DM channels,
    /// in either order. The bot is not part of it (ADR 0014, amendment 14B), so it is distinct from the bot's DM with either of them.
    /// An existing channel allocates and publishes nothing, and an explicit ID is ignored. Used by the seed only.
    /// </summary>
    /// <param name="input">The two users.</param>
    /// <returns>The channel and whether it was created, or <see cref="StateFailureKind.UnknownUser"/> (<see cref="CreateUserDmChannelInput.UserId"/> first).</returns>
    /// <exception cref="ArgumentException">Both IDs name the same user, or one names the bot.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The explicit ID is zero.</exception>
    /// <exception cref="InvalidOperationException">The state has no bot identity, or the explicit ID was already assigned.</exception>
    internal StateResult<(ChannelSnapshot Channel, bool Created)> GetOrCreateUserDmChannel(CreateUserDmChannelInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateExplicitId(input.Id, nameof(input));
        if (input.UserId == input.OtherUserId)
        {
            throw new ArgumentException("A DM is between two different users.", nameof(input));
        }

        lock (_gate)
        {
            if (_botId is not { } botId)
            {
                throw new InvalidOperationException("The DM cannot be created: the bot identity does not exist yet.");
            }

            if (input.UserId == botId || input.OtherUserId == botId)
            {
                throw new ArgumentException(
                    "The bot is not part of a DM between two users: open its own DM with GetOrCreateDmChannel.",
                    nameof(input)
                );
            }

            if (!_users.ContainsKey(input.UserId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.UserId);
            }

            if (!_users.ContainsKey(input.OtherUserId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.OtherUserId);
            }

            // The channel returned shows its last message: what is due happens first.
            DateTimeOffset? instant = null;
            RunDeadlinesUnderLock(guild: null, ref instant);
            var existing = _channels.Values.FirstOrDefault(channel =>
                channel.Kind == ChannelKind.Dm
                && channel.BotAbsent
                && channel.RecipientIds.Contains(input.UserId)
                && channel.RecipientIds.Contains(input.OtherUserId)
            );
            if (existing is not null)
            {
                return (existing.ToSnapshot(), false);
            }

            var now = instant ?? ReadClock();
            var id = ResolveNewId(input.Id, now);
            _assigned.Add(id);

            var channel = new ChannelEntity(id, ChannelKind.Dm, NextOrdinal()) { BotAbsent = true };
            channel.RecipientIds.Add(input.UserId);
            channel.RecipientIds.Add(input.OtherUserId);
            _channels.Add(id, channel);

            var snapshot = channel.ToSnapshot();
            Publish(new ChannelCreated(NextChangeNumber(), snapshot));
            return (snapshot, true);
        }
    }

    /// <summary>
    /// Creates a group DM, in one commit (<see cref="ChannelCreated"/>). Used by the seed only: the REST route that creates a group DM
    /// stops at <c>50025</c> because the fake has no OAuth2 grant (ADR 0014, § 3 and § 4). With <see cref="CreateGroupDmChannelInput.WithBot"/>
    /// the bot is the owner and a participant, and the group is <c>managed</c> by the bot's application (hypothesis, UR-022); without it,
    /// the first recipient owns the group, which has no application and is not managed, and it does not count against the bot's ten
    /// (amendment 14B). <c>recipients</c> never lists the bot. A list that does not describe a group, or a bad name, is a fault of the
    /// argument and is thrown before anything is written; a refusal of the state allocates no ID.
    /// </summary>
    /// <param name="input">The group.</param>
    /// <returns>
    /// The channel, <see cref="StateFailureKind.UnknownUser"/> (the first unknown recipient) or <see cref="StateFailureKind.MaxGroupDms"/>.
    /// </returns>
    /// <exception cref="ArgumentException">The list is empty, holds more than nine users (ten without the bot), repeats one, or names the bot.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The explicit ID is zero, or the name is empty or longer than 100 code points.</exception>
    /// <exception cref="InvalidOperationException">The state has no bot identity, or the explicit ID was already assigned.</exception>
    internal StateResult<ChannelSnapshot> CreateGroupDmChannel(CreateGroupDmChannelInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateExplicitId(input.Id, nameof(input));
        if (input.RecipientIds.IsDefault)
        {
            throw new ArgumentException("A group DM needs a list of recipients.", nameof(input));
        }

        if (input.RecipientIds.IsEmpty || input.RecipientIds.Length > (input.WithBot ? MaxGroupDmRecipients : MaxGroupDmParticipants))
        {
            throw new ArgumentException(
                input.WithBot
                    ? $"A group DM has between 1 and {MaxGroupDmRecipients} recipients besides the bot."
                    : $"A group DM without the bot has between 1 and {MaxGroupDmParticipants} participants.",
                nameof(input)
            );
        }

        if (input.RecipientIds.Distinct().Count() != input.RecipientIds.Length)
        {
            throw new ArgumentException("A group DM cannot list a recipient twice.", nameof(input));
        }

        if (input.Name is { } name && !IsValidChannelName(name))
        {
            throw new ArgumentOutOfRangeException(
                nameof(input),
                name,
                $"A group DM name is between 1 and {MaxChannelNameLength} characters long."
            );
        }

        lock (_gate)
        {
            if (_botId is not { } botId)
            {
                throw new InvalidOperationException("The group DM cannot be created: the bot identity does not exist yet.");
            }

            if (input.RecipientIds.Contains(botId))
            {
                throw new ArgumentException(
                    input.WithBot
                        ? "The bot is a participant of every group DM, not one of its recipients."
                        : "The bot is not part of this group DM: it cannot be one of its recipients.",
                    nameof(input)
                );
            }

            foreach (var recipientId in input.RecipientIds)
            {
                if (!_users.ContainsKey(recipientId))
                {
                    return new StateFailure(StateFailureKind.UnknownUser, recipientId);
                }
            }

            if (
                input.WithBot
                && _channels.Values.Count(channel => channel.Kind == ChannelKind.GroupDm && !channel.BotAbsent) >= MaxGroupDmChannels
            )
            {
                return new StateFailure(StateFailureKind.MaxGroupDms, botId);
            }

            var now = ReadClock();
            var id = ResolveNewId(input.Id, now);
            _assigned.Add(id);

            var channel = new ChannelEntity(id, ChannelKind.GroupDm, NextOrdinal())
            {
                Name = input.Name,
                BotAbsent = !input.WithBot,
                Group = input.WithBot
                    ? new GroupDmSettings(botId, null, botId, Managed: true)
                    : new GroupDmSettings(input.RecipientIds[0], null, null, Managed: false),
            };
            channel.RecipientIds.AddRange(input.RecipientIds);
            _channels.Add(id, channel);

            var snapshot = channel.ToSnapshot();
            Publish(new ChannelCreated(NextChangeNumber(), snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Runs the checks of <c>PUT /channels/{channel_id}/recipients/{user_id}</c> that depend on the state, in order (ADR 0014, § 4): the
    /// channel and its visibility, a group DM, a user the fake knows. Nothing is written: the fake has no OAuth2 grant, so the access token the
    /// route needs can never be valid and the caller answers <c>50025</c> when every check passes.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">The channel ID of the route.</param>
    /// <param name="userId">The ID of the user to add.</param>
    /// <returns>
    /// The group DM, <see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.CannotExecuteOnChannelType"/> (the channel is not a group DM) or <see cref="StateFailureKind.UnknownUser"/>.
    /// </returns>
    internal StateResult<ChannelSnapshot> CheckGroupDmRecipientAdd(StateCaller caller, ulong channelId, ulong userId)
    {
        lock (_gate)
        {
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (channel.Kind != ChannelKind.GroupDm)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channelId);
            }

            return _users.ContainsKey(userId) ? channel.ToSnapshot() : new StateFailure(StateFailureKind.UnknownUser, userId);
        }
    }

    /// <summary>
    /// Removes a user from a group DM (<c>DELETE /channels/{channel_id}/recipients/{user_id}</c>; ADR 0014, § 4 and § 5). A user who is not a
    /// recipient, one the fake does not know included, changes nothing and is not an error. The bot is a participant, not a recipient: removing
    /// it is leaving the group, as <see cref="DeleteChannel"/> does (one <see cref="ChannelDeleted"/>, the channel and its messages are gone).
    /// Any other recipient is removed (one <see cref="ChannelRecipientRemoved"/>); their messages stay.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">The channel ID of the route.</param>
    /// <param name="userId">The ID of the user to remove.</param>
    /// <returns>
    /// The channel as it is after the call (as it was when the bot left), <see cref="StateFailureKind.UnknownChannel"/>,
    /// <see cref="StateFailureKind.MissingAccess"/> or <see cref="StateFailureKind.CannotExecuteOnChannelType"/> (the channel is not a group DM).
    /// </returns>
    internal StateResult<ChannelSnapshot> RemoveGroupDmRecipient(StateCaller caller, ulong channelId, ulong userId)
    {
        lock (_gate)
        {
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (channel.Kind != ChannelKind.GroupDm)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channelId);
            }

            if (userId == _botId)
            {
                var left = channel.ToSnapshot();
                LeaveGroupDmUnderLock(channel, left);
                return left;
            }

            if (!channel.RecipientIds.Remove(userId))
            {
                return channel.ToSnapshot();
            }

            var snapshot = channel.ToSnapshot();
            Publish(new ChannelRecipientRemoved(NextChangeNumber(), snapshot, _users[userId].ToSnapshot()));
            return snapshot;
        }
    }

    /// <summary>
    /// The bot leaves a group DM for good: the channel and its messages leave the state, and its ID is never reused (<see cref="_assigned"/>
    /// keeps it). One <see cref="ChannelDeleted"/> carries the channel as it was. Call only under the lock.
    /// </summary>
    private void LeaveGroupDmUnderLock(ChannelEntity channel, ChannelSnapshot asItWas)
    {
        RemoveChannelUnderLock(channel);
        Publish(new ChannelDeleted(NextChangeNumber(), asItWas));
    }

    /// <summary>
    /// Gets whether a user may write in, or react in, a channel (ADR 0014, § 2, invariant 6): any user in a guild channel, only a current
    /// recipient, or the bot where it is part of the channel, in a private one. The messages of an interaction do not go through it: the bot
    /// writes its response in a channel it is not part of (amendment 14B, § 1). Call only under the lock.
    /// </summary>
    private bool MayActIn(ChannelEntity channel, ulong userId) =>
        ChannelTraits.Of(channel.Kind).Family != ChannelFamily.Private
        || (userId == _botId && !channel.BotAbsent)
        || channel.RecipientIds.Contains(userId);

    /// <summary>Whether a channel is the DM between the bot and a user: a 1:1 DM the bot is part of (ADR 0014, amendment 14B).</summary>
    private static bool IsBotDm(ChannelEntity channel) => channel.Kind == ChannelKind.Dm && !channel.BotAbsent;
}
