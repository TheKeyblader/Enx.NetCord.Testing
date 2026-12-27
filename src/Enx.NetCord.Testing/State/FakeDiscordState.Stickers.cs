using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The guild stickers (ADR 0017): the operations the REST routes and the seed share. Every effective mutation publishes one fact
// with the whole list after the commit.
internal sealed partial class FakeDiscordState
{
    /// <summary>The sticker slots of an unboosted guild, for the bot only (the seed may describe a boosted guild).</summary>
    internal const int MaxStickersPerGuild = 5;

    // Every guild sticker of the fake by ID; a guild keeps the creation order.
    private readonly Dictionary<ulong, StickerEntity> _stickers = [];

    /// <summary>
    /// Creates a sticker of a guild. Every refusal comes before the first write: the guild and its access (profile
    /// <see cref="GuildAccessProfile.Denied"/>), the creator, then, for <see cref="StateCaller.Bot"/> only, a Lottie file (no guild of
    /// the fake is <c>VERIFIED</c> or <c>PARTNERED</c>) and the <see cref="MaxStickersPerGuild"/> slots.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="input">The sticker.</param>
    /// <returns>The sticker, or the refusal.</returns>
    internal StateResult<StickerSnapshot> CreateGuildSticker(StateCaller caller, CreateGuildStickerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ArgumentNullException.ThrowIfNull(input.Tags);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            var access = _access.ResolveGuild(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var creatorId = input.CreatorId ?? guild.OwnerId;
            if (!_users.ContainsKey(creatorId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, creatorId);
            }

            if (caller == StateCaller.Bot)
            {
                if (input.Format == StickerRules.Lottie)
                {
                    return new StateFailure(StateFailureKind.StickerFormatNotAllowed, guild.Id);
                }

                if (guild.StickerIds.Count >= MaxStickersPerGuild)
                {
                    return new StateFailure(StateFailureKind.MaxGuildStickers, guild.Id, Limit: MaxStickersPerGuild);
                }
            }

            var id = ResolveNewId(input.Id, ReadClock());
            _assigned.Add(id);
            var sticker = new StickerEntity(id, guild.Id, creatorId, NextOrdinal())
            {
                Name = input.Name,
                Description = input.Description,
                Tags = input.Tags,
                Format = input.Format,
                Available = input.Available,
            };
            _stickers.Add(id, sticker);
            guild.StickerIds.Add(id);

            PublishGuildStickersUnderLock(guild);
            return SnapshotOfUnderLock(sticker);
        }
    }

    /// <summary>Lists the stickers of a guild by creation order.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>The stickers, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<ImmutableArray<StickerSnapshot>> ListGuildStickers(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = _access.ResolveGuild(caller, guildId, GuildAccessProfile.Denied);
            return access.TryGetValue(out var guild) ? StickersOfUnderLock(guild) : access.Failure;
        }
    }

    /// <summary>Gets one sticker of a guild.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="stickerId">The sticker ID.</param>
    /// <returns>
    /// The sticker, the refusal of the guild, or <see cref="StateFailureKind.UnknownSticker"/> for a sticker that is not of this guild.
    /// </returns>
    internal StateResult<StickerSnapshot> GetGuildSticker(StateCaller caller, ulong guildId, ulong stickerId)
    {
        lock (_gate)
        {
            var resolved = ResolveGuildStickerUnderLock(caller, guildId, stickerId);
            return resolved.TryGetValue(out var found) ? SnapshotOfUnderLock(found.Sticker) : resolved.Failure;
        }
    }

    /// <summary>Gets a guild sticker by its ID alone (<c>GET /stickers/{sticker_id}</c>).</summary>
    /// <param name="caller">The caller, not used: no membership is asked for (hypothesis, UR-080).</param>
    /// <param name="stickerId">The sticker ID.</param>
    /// <returns>The sticker, or <see cref="StateFailureKind.UnknownSticker"/>.</returns>
    internal StateResult<StickerSnapshot> GetSticker(StateCaller caller, ulong stickerId)
    {
        lock (_gate)
        {
            return _stickers.TryGetValue(stickerId, out var sticker)
                ? SnapshotOfUnderLock(sticker)
                : new StateFailure(StateFailureKind.UnknownSticker, stickerId);
        }
    }

    /// <summary>Changes a guild sticker. A request that changes no value publishes nothing.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The change.</param>
    /// <returns>The sticker after the change, or the refusal.</returns>
    internal StateResult<StickerSnapshot> UpdateGuildSticker(StateCaller caller, UpdateGuildStickerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var resolved = ResolveGuildStickerUnderLock(caller, input.GuildId, input.StickerId);
            if (!resolved.TryGetValue(out var found))
            {
                return resolved.Failure;
            }

            var (guild, sticker) = found;
            var changed = false;
            if (input.Name is { } name && !string.Equals(sticker.Name, name, StringComparison.Ordinal))
            {
                sticker.Name = name;
                changed = true;
            }

            if (input.Description.IsSet && !string.Equals(sticker.Description, input.Description.Value, StringComparison.Ordinal))
            {
                sticker.Description = input.Description.Value;
                changed = true;
            }

            if (input.Tags is { } tags && !string.Equals(sticker.Tags, tags, StringComparison.Ordinal))
            {
                sticker.Tags = tags;
                changed = true;
            }

            if (changed)
            {
                PublishGuildStickersUnderLock(guild);
            }

            return SnapshotOfUnderLock(sticker);
        }
    }

    /// <summary>Deletes a guild sticker.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="stickerId">The sticker ID.</param>
    /// <returns>Success, or the refusal.</returns>
    internal StateResult<bool> DeleteGuildSticker(StateCaller caller, ulong guildId, ulong stickerId)
    {
        lock (_gate)
        {
            var resolved = ResolveGuildStickerUnderLock(caller, guildId, stickerId);
            if (!resolved.TryGetValue(out var found))
            {
                return resolved.Failure;
            }

            _stickers.Remove(stickerId);
            found.Guild.StickerIds.Remove(stickerId);
            PublishGuildStickersUnderLock(found.Guild);
            return true;
        }
    }

    // The guild (with its access), then a sticker of that guild: one of another guild is unknown there.
    private StateResult<(GuildEntity Guild, StickerEntity Sticker)> ResolveGuildStickerUnderLock(
        StateCaller caller,
        ulong guildId,
        ulong stickerId
    )
    {
        var access = _access.ResolveGuild(caller, guildId, GuildAccessProfile.Denied);
        if (!access.TryGetValue(out var guild))
        {
            return access.Failure;
        }

        return _stickers.TryGetValue(stickerId, out var sticker) && sticker.GuildId == guild.Id
            ? (guild, sticker)
            : new StateFailure(StateFailureKind.UnknownSticker, stickerId);
    }

    private void PublishGuildStickersUnderLock(GuildEntity guild) =>
        Publish(new GuildStickersUpdated(NextChangeNumber(), guild.Id, new(StickersOfUnderLock(guild))));

    private ImmutableArray<StickerSnapshot> StickersOfUnderLock(GuildEntity guild) =>
        [.. guild.StickerIds.Select(id => SnapshotOfUnderLock(_stickers[id]))];

    private StickerSnapshot SnapshotOfUnderLock(StickerEntity sticker) => sticker.ToSnapshot(_users[sticker.CreatorId].ToSnapshot());
}
