namespace Enx.NetCord.Testing.State;

/// <summary>
/// Which request schema a channel takes: the member of the spec's union for the operations that have one per channel nature
/// (<c>PATCH /channels/{channel_id}</c>). Fixed for the life of the channel (ADR 0005, amendment 05C, § 2).
/// </summary>
internal enum ChannelSchema
{
    /// <summary>A channel of a guild, whatever its type.</summary>
    Guild,

    /// <summary>A direct message channel (type 1).</summary>
    Dm,

    /// <summary>A group direct message channel (type 3).</summary>
    GroupDm,

    /// <summary>A thread of a guild channel (types 10 to 12, ADR 0020).</summary>
    Thread,
}

/// <summary>
/// The facts of a resolved channel that never change while it exists. Nothing mutable leaves a scope resolution: no type, no name, no parent
/// (those belong to phase 2 of the validation, under the lock of the operation).
/// </summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="Schema">The request schema the channel takes.</param>
/// <param name="IsForumLike">Whether the channel is a forum or media channel, which never converts: its topic may be longer.</param>
internal readonly record struct ChannelScope(ulong ChannelId, ChannelSchema Schema, bool IsForumLike = false);

// The scope resolutions of ADR 0005, amendment 05C, § 2: reads that run before or after the validation of the body (amendments 05C and
// 05I), always before the handler, and write nothing.
internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Resolves a channel for a caller, as every channel operation does (<see cref="GuildAccess.ResolveChannel"/>), then judges the permission
    /// of the route (ADR 0019, § 2), and returns its immutable facts. Writes nothing and publishes nothing; the operation that handles the
    /// request resolves the channel again under its own lock.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">The channel ID given by the caller.</param>
    /// <param name="required">What the route requires of the bot in a channel of a guild.</param>
    /// <param name="requiredInThread">What it requires instead when the channel is a thread; <see langword="null"/> for the same.</param>
    /// <returns>
    /// The scope, <see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/> or
    /// <see cref="StateFailureKind.MissingPermissions"/>.
    /// </returns>
    internal StateResult<ChannelScope> ResolveChannelScope(
        StateCaller caller,
        ulong channelId,
        RequiredPermissions required = default,
        RequiredPermissions? requiredInThread = null
    )
    {
        lock (_gate)
        {
            var access = _access.ResolveChannel(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (channel.Thread is not null)
            {
                required = requiredInThread ?? required;
            }

            return CheckChannelPermissionsUnderLock(caller, channel, required) is { } refusal
                ? refusal
                : new ChannelScope(channel.Id, SchemaOf(channel), ChannelTraits.Of(channel.Kind).Family == ChannelFamily.Forum);
        }
    }

    /// <summary>
    /// Resolves a guild for a caller with the visibility profile of the route family (ADR 0004, amendment 04B, § 2), then judges the
    /// permission of the route (ADR 0019, § 2). Writes nothing and publishes nothing; the operation that handles the request resolves the guild
    /// again under its own lock.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID given by the caller.</param>
    /// <param name="profile">What to answer when the guild exists but the bot is not a member.</param>
    /// <param name="required">
    /// What the route requires of the bot in the guild. Only for a profile that requires its membership: an installation gives no permission.
    /// </param>
    /// <returns>
    /// The guild ID, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/> or
    /// <see cref="StateFailureKind.MissingPermissions"/>.
    /// </returns>
    internal StateResult<ulong> ResolveGuildScope(
        StateCaller caller,
        ulong guildId,
        GuildAccessProfile profile,
        RequiredPermissions required = default
    )
    {
        lock (_gate)
        {
            var access = _access.ResolveGuild(caller, guildId, profile);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return CheckPermissionsUnderLock(caller, guild, channel: null, required) is { } refusal ? refusal : guild.Id;
        }
    }

    private static ChannelSchema SchemaOf(ChannelEntity channel) =>
        channel.Kind switch
        {
            ChannelKind.Dm => ChannelSchema.Dm,
            ChannelKind.GroupDm => ChannelSchema.GroupDm,
            ChannelKind.AnnouncementThread or ChannelKind.PublicThread or ChannelKind.PrivateThread => ChannelSchema.Thread,
            _ => ChannelSchema.Guild,
        };
}
