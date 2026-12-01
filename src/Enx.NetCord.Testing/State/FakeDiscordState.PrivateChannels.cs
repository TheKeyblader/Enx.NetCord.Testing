using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    /// <summary>The most users a group DM holds besides the bot: ten participants with the bot (ADR 0014, § 2, invariant 3).</summary>
    internal const int MaxGroupDmRecipients = 9;

    /// <summary>The most group DMs that exist at once (ADR 0014, § 2, invariant 4).</summary>
    internal const int MaxGroupDmChannels = 10;

    /// <summary>
    /// Creates a group DM owned by the bot, in one commit (<see cref="ChannelCreated"/>). Used by the seed only: the REST route that
    /// creates a group DM stops at <c>50025</c> because the fake has no OAuth2 grant (ADR 0014, § 3 and § 4). The bot is the owner and
    /// a participant, and the group is <c>managed</c> by the bot's application (hypothesis, UR-022); <c>recipients</c> never lists the bot.
    /// A list that does not describe a group, or a bad name, is a fault of the argument and is thrown before anything is written; a
    /// refusal of the state allocates no ID.
    /// </summary>
    /// <param name="input">The group.</param>
    /// <returns>
    /// The channel, <see cref="StateFailureKind.UnknownUser"/> (the first unknown recipient) or <see cref="StateFailureKind.MaxGroupDms"/>.
    /// </returns>
    /// <exception cref="ArgumentException">The list is empty, holds more than nine users, repeats one, or names the bot.</exception>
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

        if (input.RecipientIds.IsEmpty || input.RecipientIds.Length > MaxGroupDmRecipients)
        {
            throw new ArgumentException($"A group DM has between 1 and {MaxGroupDmRecipients} recipients besides the bot.", nameof(input));
        }

        if (input.RecipientIds.Distinct().Count() != input.RecipientIds.Length)
        {
            throw new ArgumentException("A group DM cannot list a recipient twice.", nameof(input));
        }

        if (input.Name is { } name && !IsValidChannelName(name))
        {
            throw new ArgumentOutOfRangeException(nameof(input), name, $"A group DM name is between 1 and {MaxChannelNameLength} characters long.");
        }

        lock (_gate)
        {
            if (_botId is not { } botId)
            {
                throw new InvalidOperationException("The group DM cannot be created: the bot identity does not exist yet.");
            }

            if (input.RecipientIds.Contains(botId))
            {
                throw new ArgumentException("The bot is a participant of every group DM, not one of its recipients.", nameof(input));
            }

            foreach (var recipientId in input.RecipientIds)
            {
                if (!_users.ContainsKey(recipientId))
                {
                    return new StateFailure(StateFailureKind.UnknownUser, recipientId);
                }
            }

            if (_channels.Values.Count(channel => channel.Kind == ChannelKind.GroupDm) >= MaxGroupDmChannels)
            {
                return new StateFailure(StateFailureKind.MaxGroupDms, botId);
            }

            var now = ReadClock();
            var id = ResolveNewId(input.Id, now);
            _assigned.Add(id);

            var channel = new ChannelEntity(id, ChannelKind.GroupDm, NextOrdinal())
            {
                Name = input.Name,
                Group = new GroupDmSettings(botId, null, botId, Managed: true),
            };
            channel.RecipientIds.AddRange(input.RecipientIds);
            _channels.Add(id, channel);

            var snapshot = channel.ToSnapshot();
            Publish(new ChannelCreated(NextChangeNumber(), snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Gets whether a user may write in, or react in, a channel (ADR 0014, § 2, invariant 6): any user in a guild channel, only the bot or a
    /// current recipient in a private one. Call only under the lock.
    /// </summary>
    private bool MayActIn(ChannelEntity channel, ulong userId)
        => ChannelTraits.Of(channel.Kind).Family != ChannelFamily.Private
            || userId == _botId
            || channel.RecipientIds.Contains(userId);
}
