namespace Enx.NetCord.Testing.State;

/// <summary>
/// What grants the bot access to a guild that exists, its membership or the application's installation, and what it sees without it
/// (ADR 0004, amendments 04B, § 2, and 04L, § 2).
/// </summary>
internal enum GuildAccessProfile
{
    /// <summary>
    /// The guild itself (<c>/guilds/{guild_id}</c>) and the sub-resources observed to answer like it (UR-001, UR-019: reading, updating,
    /// adding and searching members, giving a member a role, listing roles): the bot cannot tell the guild from one that does not exist
    /// (<see cref="StateFailureKind.UnknownGuild"/>, 404 <c>10004</c>).
    /// </summary>
    Hidden,

    /// <summary>
    /// Anything else under the guild (channels, the member list, bans…): the resource exists but access is missing
    /// (<see cref="StateFailureKind.MissingAccess"/>, 403 <c>50001</c>).
    /// </summary>
    Denied,

    /// <summary>
    /// The guild's application commands: what counts is the application's installation, not the bot's membership (ADR 0004, amendment 04L, § 2).
    /// A guild where it is not installed answers <see cref="StateFailureKind.MissingAccess"/> (403 <c>50001</c>), and so does a guild that
    /// does not exist (observed, UR-001).
    /// </summary>
    Installation,
}

/// <summary>
/// The single place that decides whether a caller may see a guild or a channel. It resolves the guild, or the channel
/// then its guild, and applies the visibility profile of the amendment. It must be called under the state lock, with
/// the state's own dictionaries, and returns mutable entities that never leave the lock.
/// </summary>
/// <remarks>
/// Correcting a row of the visibility table means changing the profile a family passes here, not its handlers.
/// A private channel belongs to no guild: the bot reaches it exactly when it is part of it, which is fixed when the channel is created
/// (ADR 0014, amendment 14B). A channel of a guild the bot is in must also be accessible to it (ADR 0019, § 2), which the permission
/// computation of the state answers.
/// </remarks>
internal sealed class GuildAccess(
    Dictionary<ulong, GuildEntity> guilds,
    Dictionary<ulong, ChannelEntity> channels,
    Dictionary<(ulong GuildId, ulong UserId), MemberEntity> members,
    Func<ulong?> botId,
    Func<ChannelEntity, bool> isAccessibleToBot
)
{
    /// <summary>Resolves a guild for a caller.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID given by the caller.</param>
    /// <param name="profile">What grants access, and what to answer when it is missing.</param>
    /// <returns>The guild, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<GuildEntity> ResolveGuild(StateCaller caller, ulong guildId, GuildAccessProfile profile)
    {
        Validate(caller);
        if (!guilds.TryGetValue(guildId, out var guild))
        {
            // The command routes do not tell an unknown guild from one the application is not installed in (observed, UR-001).
            return new StateFailure(
                caller == StateCaller.Bot && profile == GuildAccessProfile.Installation
                    ? StateFailureKind.MissingAccess
                    : StateFailureKind.UnknownGuild,
                guildId
            );
        }

        if (
            caller == StateCaller.Bot
            && !(profile == GuildAccessProfile.Installation ? IsApplicationInstalled(guild) : BotIsMember(guildId))
        )
        {
            return profile == GuildAccessProfile.Hidden
                ? new StateFailure(StateFailureKind.UnknownGuild, guildId)
                : new StateFailure(StateFailureKind.MissingAccess, guildId);
        }

        return guild;
    }

    /// <summary>Resolves a channel for a caller.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">The channel ID given by the caller.</param>
    /// <returns>
    /// The channel, <see cref="StateFailureKind.UnknownChannel"/>, or <see cref="StateFailureKind.MissingAccess"/> when it
    /// belongs to a guild the bot is not a member of, is not accessible to it there, or is a private channel the bot is not part of.
    /// </returns>
    internal StateResult<ChannelEntity> ResolveChannel(StateCaller caller, ulong channelId)
    {
        Validate(caller);
        if (!channels.TryGetValue(channelId, out var channel))
        {
            return new StateFailure(StateFailureKind.UnknownChannel, channelId);
        }

        if (
            caller == StateCaller.Bot
            && (channel.GuildId is { } guildId ? !BotIsMember(guildId) || !isAccessibleToBot(channel) : channel.BotAbsent)
        )
        {
            return new StateFailure(StateFailureKind.MissingAccess, channelId);
        }

        return channel;
    }

    /// <summary>Whether the application is installed in a guild: its bot user is a member, or an administrator authorized it without the bot (ADR 0004, amendment 04L, § 1).</summary>
    internal bool IsApplicationInstalled(GuildEntity guild) => guild.ApplicationAuthorized || BotIsMember(guild.Id);

    private bool BotIsMember(ulong guildId) => botId() is { } id && members.ContainsKey((guildId, id));

    private static void Validate(StateCaller caller)
    {
        if (caller is not (StateCaller.Fixture or StateCaller.Bot))
        {
            throw new ArgumentOutOfRangeException(nameof(caller), caller, "The state caller must be Fixture or Bot.");
        }
    }
}
