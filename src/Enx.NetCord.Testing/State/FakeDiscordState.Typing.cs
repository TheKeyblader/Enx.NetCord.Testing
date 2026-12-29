namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    // ----- Typing ---------------------------------------------------------------------------

    /// <summary>
    /// Records that a user started typing in a channel: nothing is stored, a <see cref="TypingStarted"/> is committed every time (the
    /// indicator lasts 10 seconds on Discord, and a client repeats it). Every channel type is accepted, a category and a forum included
    /// (observed, UR-017; a media channel by extrapolation). A category commits nothing (observed, UR-141); a forum commits the fact as a
    /// text channel does (observed, UR-141; a media channel by extrapolation).
    /// In a private channel only a participant types (<see cref="StateFailureKind.NotChannelRecipient"/>, checked after the user).
    /// In a guild the <see cref="StateCaller.Bot"/> caller needs <see cref="RoutePermissions.TriggerTyping"/>, judged after the access and
    /// before the user.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="userId">The user who types, which must exist and, in a private channel, take part in it.</param>
    /// <returns><see langword="true"/> on success.</returns>
    internal StateResult<bool> TriggerTyping(StateCaller caller, ulong channelId, ulong userId)
    {
        lock (_gate)
        {
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.TriggerTyping) is { } refusal)
            {
                return refusal;
            }

            if (!_users.ContainsKey(userId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, userId);
            }

            if (!MayActIn(channel, userId))
            {
                return new StateFailure(StateFailureKind.NotChannelRecipient, channel.Id);
            }

            if (ChannelTraits.Of(channel.Kind).AnnouncesTyping)
            {
                Publish(
                    new TypingStarted(NextChangeNumber(), channel.GuildId, channel.Id, userId, ReadClock(), AuthorMemberOf(channel, userId))
                );
            }

            return true;
        }
    }
}
