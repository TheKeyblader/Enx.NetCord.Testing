using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    /// <summary>The maximum number of channels a guild holds (threads excluded; ADR 0013, § 1).</summary>
    internal const int MaxChannelsPerGuild = 500;

    /// <summary>The maximum number of channels a category holds (ADR 0013, § 2).</summary>
    internal const int MaxChannelsPerCategory = 50;

    /// <summary>
    /// Creates a guild channel of any modeled type (ADR 0013). Seed and <c>POST /guilds/{guild_id}/channels</c> both come here, so the
    /// invariants hold for every caller. Checks, in order, before anything is allocated or written: the guild (and, for the bot,
    /// membership), <c>MANAGE_CHANNELS</c> in the guild for the bot, the 500-channel limit, the type (including, for the bot, what the
    /// features of the guild let it create: <c>CanCreate</c>, ADR 0018), then the parent (it exists in the same guild, is a category,
    /// the channel is not itself a category, the category holds fewer than 50 channels), the name (1-100 code points), the topic and
    /// the voice bounds of the type (M1-REST-06), for a forum or media channel the tags (names are unique, a custom emoji is one of
    /// the guild) then the reaction emoji, and last the overwrites sent, entry by entry (the target, then, for the bot, what the
    /// entry grants against its permissions in the guild alone), then their number (ADR 0019, § 5). Without a list, the channel
    /// copies that of its category. Settings that do not apply to the type are not stored; the IDs sent with the tags of a new channel
    /// are ignored. The position defaults to one more than the highest of the sorting group, or 0.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The channel to create.</param>
    /// <returns>
    /// The channel, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/>, <see cref="StateFailureKind.UnknownRole"/>,
    /// <see cref="StateFailureKind.UnknownUser"/>, <see cref="StateFailureKind.MaxChannelOverwrites"/>,
    /// <see cref="StateFailureKind.MaxGuildChannels"/>, <see cref="StateFailureKind.StoreChannelRequiresSku"/> (type 6),
    /// <see cref="StateFailureKind.AppChannelRequiresApplication"/> (type 21), <see cref="StateFailureKind.CannotExecuteOnChannelType"/> (a private
    /// channel, or another value that is no guild channel the fake models, such as 14; for the bot, a stage channel in a guild without
    /// <c>COMMUNITY</c> and a media channel anywhere), <see cref="StateFailureKind.AnnouncementChannelRequiresNews"/> (for the bot, an
    /// announcement channel in a guild without <c>NEWS</c>), <see cref="StateFailureKind.InvalidChannelParent"/>,
    /// <see cref="StateFailureKind.ChannelParentNotCategory"/>,
    /// <see cref="StateFailureKind.ChannelCannotHaveParent"/>, <see cref="StateFailureKind.ChannelParentFull"/>,
    /// <see cref="StateFailureKind.InvalidChannelName"/>, <see cref="StateFailureKind.InvalidChannelTopic"/>,
    /// <see cref="StateFailureKind.ChannelBitrateTooHigh"/>, <see cref="StateFailureKind.InvalidChannelUserLimit"/>,
    /// <see cref="StateFailureKind.DuplicateTagName"/> or <see cref="StateFailureKind.UnknownForumEmoji"/>.
    /// </returns>
    internal StateResult<ChannelSnapshot> CreateGuildChannel(StateCaller caller, CreateGuildChannelInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            using var view = TrackBotViewUnderLock(input.GuildId);
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageChannels) is { } missing)
            {
                return missing;
            }

            if (guild.ChannelIds.Count >= MaxChannelsPerGuild)
            {
                return new StateFailure(StateFailureKind.MaxGuildChannels, guild.Id);
            }

            // Store and app channels name what they miss, as a field error (observed, UR-004, fourth run).
            if ((int)input.Kind is 6 or 21)
            {
                return new StateFailure(
                    (int)input.Kind == 6 ? StateFailureKind.StoreChannelRequiresSku : StateFailureKind.AppChannelRequiresApplication,
                    guild.Id
                );
            }

            if (!Enum.IsDefined(input.Kind) || ChannelTraits.Of(input.Kind).Family is ChannelFamily.Private or ChannelFamily.Thread)
            {
                // A type of the guild channel list that the fake does not model (14, observed): 400 50024, without an errors tree
                // (UR-004, second run, 12.b). The structural validator already refused the types outside that list (BASE_TYPE_CHOICES).
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, guild.Id);
            }

            // What the guild lets the bot create (ADR 0018, § 3), at the rank of the refusals of a type, before the parent.
            if (!CanCreate(caller, guild, input.Kind))
            {
                return new StateFailure(
                    input.Kind == ChannelKind.GuildAnnouncement
                        ? StateFailureKind.AnnouncementChannelRequiresNews
                        : StateFailureKind.CannotExecuteOnChannelType,
                    guild.Id
                );
            }

            var traits = ChannelTraits.Of(input.Kind);
            if (input.ParentId is { } parentId)
            {
                var parentFailure = CheckParent(guild, input.Kind, parentId);
                if (parentFailure is { } failure)
                {
                    return failure;
                }
            }

            // The bounds of the type, in the order of ADR 0013, § 1 (type, parent, name, topic, bitrate, user limit): the structural
            // validator of the route only knows the widest bounds of the spec. A refusal happens before an ID is allocated.
            if (!IsValidChannelName(input.Name))
            {
                return new StateFailure(StateFailureKind.InvalidChannelName, guild.Id);
            }

            if (traits.TopicMaxLength > 0 && input.Topic is { } newTopic && newTopic.EnumerateRunes().Count() > traits.TopicMaxLength)
            {
                return new StateFailure(StateFailureKind.InvalidChannelTopic, guild.Id, traits.TopicMaxLength);
            }

            if (traits.Family == ChannelFamily.Voice && input.Voice is { } newVoice)
            {
                if (newVoice.Bitrate > traits.BitrateMax)
                {
                    return new StateFailure(StateFailureKind.ChannelBitrateTooHigh, guild.Id, traits.BitrateMax);
                }

                if (newVoice.UserLimit > traits.UserLimitMax)
                {
                    return new StateFailure(StateFailureKind.InvalidChannelUserLimit, guild.Id, traits.UserLimitMax);
                }
            }

            // The tags and the reaction emoji of a forum, at the same rank as in an update. A new channel has no tag, so the IDs sent with
            // them mean nothing (the creation schema of the spec has none).
            var forumLike = traits.Family == ChannelFamily.Forum;
            var newTags = forumLike ? input.AvailableTags?.Items.Select(tag => tag with { Id = null }).ToArray() : null;
            var reaction = forumLike ? input.DefaultReactionEmoji : null;
            if (newTags is not null && CheckForumTagsUnderLock(guild, default, newTags) is { } refusedTags)
            {
                return refusedTags;
            }

            if (CheckForumEmoji(guild, reaction?.EmojiId) is { } unknownEmoji)
            {
                return unknownEmoji;
            }

            // The overwrites are judged last, against the permissions of the bot in the guild alone (ADR 0019, § 5); without them the channel
            // copies those of its category, which nothing judges.
            var overwrites = InheritedOverwritesUnderLock(input.ParentId);
            if (input.Overwrites is { } sent)
            {
                var read = ReadOverwritesUnderLock(caller, guild, parent: null, stored: null, sent, guild.Id);
                if (!read.TryGetValue(out overwrites))
                {
                    return read.Failure;
                }
            }

            var now = ReadClock();
            var id = ResolveNewId(input.Id, now);
            _assigned.Add(id);

            var channel = new ChannelEntity(id, input.Kind, NextOrdinal())
            {
                GuildId = guild.Id,
                Name = input.Name,
                ParentId = input.ParentId,
                Position = input.Position ?? DefaultPosition(guild, traits.SortGroup),
                Topic = traits.TopicMaxLength > 0 ? input.Topic : null,
                Nsfw = traits.HasNsfw && input.Nsfw,
                RateLimitPerUser = traits.HasSlowmode ? input.RateLimitPerUser : 0,
                DefaultAutoArchiveDuration = traits.HasThreadDefaults ? input.DefaultAutoArchiveDuration : null,
                DefaultThreadRateLimitPerUser = traits.HasThreadDefaults ? input.DefaultThreadRateLimitPerUser : null,
            };
            channel.Voice = traits.Family == ChannelFamily.Voice ? input.Voice ?? VoiceSettings.Default : null;
            channel.Forum = forumLike
                ? (input.Forum ?? ForumSettings.Default) with
                {
                    AvailableTags = newTags is null ? default : AllocateForumTagsUnderLock(newTags, now),
                    DefaultReactionEmoji = reaction,
                }
                : null;
            channel.Overwrites = overwrites;

            // After the IDs of the channel and of its tags, before the channel is stored.
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.ChannelCreate, id, now);
            _channels.Add(id, channel);
            guild.ChannelIds.Add(id);

            var snapshot = channel.ToSnapshot();
            Publish(new ChannelCreated(NextChangeNumber(), snapshot));
            RecordAuditUnderLock(audit, AuditChanges.Channel(null, snapshot));
            return snapshot;
        }
    }

    /// <summary>The longest name of a guild channel (code points).</summary>
    internal const int MaxChannelNameLength = 100;

    /// <summary>Gets whether a guild channel name has the 1-100 code points Discord requires (M1-DEBT-06).</summary>
    private static bool IsValidChannelName(string name)
    {
        var length = name.EnumerateRunes().Count();
        return length is >= 1 and <= MaxChannelNameLength;
    }

    /// <summary>Checks the parent invariants of ADR 0013, § 2, in their order. Call only under the lock.</summary>
    private StateFailure? CheckParent(GuildEntity guild, ChannelKind kind, ulong parentId)
    {
        if (!_channels.TryGetValue(parentId, out var parent) || parent.GuildId != guild.Id)
        {
            return new StateFailure(StateFailureKind.InvalidChannelParent, parentId);
        }

        if (parent.Kind != ChannelKind.GuildCategory)
        {
            return new StateFailure(StateFailureKind.ChannelParentNotCategory, parentId);
        }

        if (!ChannelTraits.Of(kind).CanHaveParent)
        {
            return new StateFailure(StateFailureKind.ChannelCannotHaveParent, parentId);
        }

        var children = guild.ChannelIds.Count(childId => _channels[childId].ParentId == parentId);
        return children >= MaxChannelsPerCategory ? new StateFailure(StateFailureKind.ChannelParentFull, parentId) : null;
    }

    /// <summary>The default position: one more than the highest of the sorting group (all categories of the guild together), or 0.</summary>
    private int DefaultPosition(GuildEntity guild, ChannelSortGroup group)
    {
        var positions = guild
            .ChannelIds.Select(id => _channels[id])
            .Where(channel => ChannelTraits.Of(channel.Kind).SortGroup == group)
            .Select(channel => channel.Position)
            .ToList();
        return positions.Count == 0 ? 0 : positions.Max() + 1;
    }

    /// <summary>
    /// Applies a partial update to a guild channel (ADR 0013). Every accepted update of a guild channel publishes one
    /// <see cref="ChannelUpdated"/>, even when no value differs (observed, UR-010); a group DM publishes one only when its name or icon
    /// changes, and a DM channel has nothing to update: it is returned as it is, with no change.
    /// An update that moves a channel into a category (another one than its current parent) publishes, in the same commit and right after
    /// the <see cref="ChannelUpdated"/> of the channel, a second one for that category, unchanged (observed, UR-009). Nothing is published
    /// for the category the channel leaves, when it leaves its category for none, or when the current parent is sent again (not observed, UR-178).
    /// The <see cref="StateCaller.Bot"/> caller needs <c>MANAGE_CHANNELS</c> in the channel and, when overwrites are sent to a guild channel,
    /// <c>MANAGE_ROLES</c> there too. The list sent replaces that of the channel; a category passes it on to its synchronised children
    /// (ADR 0019, § 5).
    /// For a guild channel every refusal comes before the first write, in this order: the type (only text &lt;-&gt; announcement converts, and the
    /// <paramref name="caller"/> decides too: the bot converts to an announcement channel only in a guild with <c>NEWS</c>, ADR 0018; a channel that
    /// never converts refuses any other type),
    /// the parent (the four invariants of § 2; the current parent, or no parent for a channel without one, changes nothing and is
    /// not checked), the name (not empty), the topic (its length, then a non-empty topic on a voice channel), the bitrate, the user
    /// limit, for a forum or media channel the tags (tag by tag: a name sent twice, an ID that is not of the channel or sent twice, a
    /// custom emoji that is not of the guild, unless the kept tag already has it) then the reaction emoji, and last the overwrites,
    /// entry by entry (the target, then, for the bot, what the entry grants beyond the stored one, judged with the category the channel
    /// is in once written), then their number. The tags sent replace the list; the posts lose those removed. Of <c>flags</c>, only the
    /// bits of a forum or media channel are written. The conversion applies first, keeping the slowmode, so the other fields are checked
    /// and applied against the new type; a field the type has no use for is ignored. A group DM takes only <c>name</c> (empty clears
    /// it) and <c>icon</c> (<c>null</c> removes it; ADR 0014, § 4). A refused <c>type</c> of a channel that converts carries the values
    /// the channel may take in
    /// <see cref="StateFailure.Choices"/> (its own type and the conversions the caller may make, ascending).
    /// </summary>
    /// <param name="caller">The caller; the bot is refused a channel of a guild it is not a member of.</param>
    /// <param name="input">The update.</param>
    /// <returns>
    /// The channel after the update, <see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/>, <see cref="StateFailureKind.UnknownRole"/>,
    /// <see cref="StateFailureKind.UnknownUser"/>, <see cref="StateFailureKind.MaxChannelOverwrites"/>,
    /// <see cref="StateFailureKind.InvalidChannelType"/>, <see cref="StateFailureKind.ChannelTypeNotChangeable"/>, <see cref="StateFailureKind.InvalidChannelParent"/>,
    /// <see cref="StateFailureKind.ChannelParentNotCategory"/>, <see cref="StateFailureKind.ChannelCannotHaveParent"/>,
    /// <see cref="StateFailureKind.ChannelParentFull"/>, <see cref="StateFailureKind.InvalidChannelName"/>,
    /// <see cref="StateFailureKind.InvalidChannelTopic"/>, <see cref="StateFailureKind.ChannelTopicNotAllowed"/>,
    /// <see cref="StateFailureKind.ChannelBitrateTooHigh"/>, <see cref="StateFailureKind.InvalidChannelUserLimit"/>,
    /// <see cref="StateFailureKind.DuplicateTagName"/>, <see cref="StateFailureKind.UnknownTag"/> or
    /// <see cref="StateFailureKind.UnknownForumEmoji"/>.
    /// </returns>
    internal StateResult<ChannelSnapshot> UpdateChannel(StateCaller caller, UpdateChannelInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            using var view = TrackBotViewOfChannelUnderLock(input.ChannelId);
            DateTimeOffset? instant = null;
            var access = ResolveOperationChannelUnderLock(caller, input.ChannelId, ref instant);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageChannels) is { } missing)
            {
                return missing;
            }

            var publish = false;
            ChannelEntity? joinedCategory = null;
            List<ChannelEntity> synced = [];
            // The entries of a guild channel: what changes of the channel, then one for each overwrite that differs. A group DM has none.
            ChannelSnapshot? unchanged = null;
            AuditDraft? audit = null;
            List<AuditDraft?> overwriteAudits = [];
            if (channel.GuildId is { } guildId)
            {
                var guild = _guilds[guildId];

                if (
                    input.Overwrites is not null
                    && CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageRoles) is { } roles
                )
                {
                    return roles;
                }

                // Every refusal comes before the first write: a refused update changes nothing. The kind the channel will have after
                // the conversion decides what the other fields mean.
                var kind = channel.Kind;
                if (input.Type is { } type && type != (int)kind)
                {
                    // A channel that never converts (voice, stage, category, forum, media) refuses any other type (UR-004, second and fourth runs).
                    if (ChannelTraits.ConvertibleTo(kind).IsEmpty)
                    {
                        return new StateFailure(StateFailureKind.ChannelTypeNotChangeable, channel.Id);
                    }

                    // A channel that converts: BASE_TYPE_CHOICES lists what this channel may be, its own type and the conversions the guild
                    // lets the caller make, ascending (UR-004 § 2, UR-065).
                    var allowed = AllowedConversions(caller, guild, kind);
                    if (!TryConvertKind(kind, type, allowed, out kind))
                    {
                        return new StateFailure(
                            StateFailureKind.InvalidChannelType,
                            channel.Id,
                            Choices: ChannelTraits.TypeChoicesOf(kind, allowed)
                        );
                    }
                }

                var traits = ChannelTraits.Of(kind);
                var moveParent = input.ChangeParent && input.ParentId != channel.ParentId;
                if (moveParent && input.ParentId is { } parentId && CheckParent(guild, kind, parentId) is { } parentFailure)
                {
                    return parentFailure;
                }

                if (input.Name is { } newName && !IsValidChannelName(newName))
                {
                    return new StateFailure(StateFailureKind.InvalidChannelName, channel.Id);
                }

                if (
                    traits.TopicMaxLength > 0
                    && input.ChangeTopic
                    && input.Topic is { } topic
                    && topic.EnumerateRunes().Count() > traits.TopicMaxLength
                )
                {
                    return new StateFailure(StateFailureKind.InvalidChannelTopic, channel.Id, traits.TopicMaxLength);
                }

                // A voice channel refuses a text as its topic, with the answer of a word filter (observed with one value only, UR-010).
                if (kind == ChannelKind.GuildVoice && input.ChangeTopic && !string.IsNullOrEmpty(input.Topic))
                {
                    return new StateFailure(StateFailureKind.ChannelTopicNotAllowed, channel.Id);
                }

                if (traits.Family == ChannelFamily.Voice)
                {
                    if (input.Bitrate > traits.BitrateMax)
                    {
                        return new StateFailure(StateFailureKind.ChannelBitrateTooHigh, channel.Id, traits.BitrateMax);
                    }

                    if (input.UserLimit > traits.UserLimitMax)
                    {
                        return new StateFailure(StateFailureKind.InvalidChannelUserLimit, channel.Id, traits.UserLimitMax);
                    }
                }

                var sentTags = traits.Family == ChannelFamily.Forum ? input.AvailableTags : null;
                if (traits.Family == ChannelFamily.Forum && channel.Forum is { } before)
                {
                    if (sentTags is { } written && CheckForumTagsUnderLock(guild, before.AvailableTags, written) is { } refusedTags)
                    {
                        return refusedTags;
                    }

                    if (input.ChangeDefaultReactionEmoji && CheckForumEmoji(guild, input.DefaultReactionEmoji?.EmojiId) is { } unknownEmoji)
                    {
                        return unknownEmoji;
                    }
                }

                // The overwrites are judged after the parent: with both sent, the category whose permissions count is the one the channel
                // moves into (ADR 0019, § 5; hypothesis).
                ImmutableArray<PermissionOverwriteValue>? overwrites = null;
                if (input.Overwrites is { } sent)
                {
                    var parentAfter = input.ChangeParent ? input.ParentId : channel.ParentId;
                    var parent = parentAfter is { } after ? _channels[after] : null;
                    var read = ReadOverwritesUnderLock(caller, guild, parent, channel.Overwrites, sent, channel.Id);
                    if (!read.TryGetValue(out var list))
                    {
                        return read.Failure;
                    }

                    overwrites = list;
                }

                // The IDs of the new tags, before the first write.
                EquatableArray<ForumTag>? tags = sentTags is { } toStore
                    ? AllocateForumTagsUnderLock(toStore, instant ?? ReadClock())
                    : null;

                unchanged = channel.ToSnapshot();
                audit = PrepareAuditUnderLock(guild, AuditLogAction.ChannelUpdate, channel.Id, instant);
                if (overwrites is { } next)
                {
                    overwriteAudits = PrepareOverwriteListAuditUnderLock(guild, channel.Id, channel.Overwrites, next);
                }

                // Writes. A field the type has no use for is validated upstream and ignored here (ADR 0013, § 1). The conversion keeps the
                // slowmode (observed, UR-010).
                if (overwrites is { } replacement)
                {
                    synced = SyncedChildrenUnderLock(guild, channel);
                    channel.Overwrites = replacement;
                }

                channel.Kind = kind;
                if (moveParent)
                {
                    channel.ParentId = input.ParentId;
                    joinedCategory = input.ParentId is { } categoryId ? _channels[categoryId] : null;
                }

                if (input.Name is { } name)
                {
                    channel.Name = name;
                }

                if (traits.TopicMaxLength > 0 && input.ChangeTopic)
                {
                    channel.Topic = input.Topic;
                }

                if (traits.HasNsfw && input.Nsfw is { } nsfw)
                {
                    channel.Nsfw = nsfw;
                }

                if (traits.HasSlowmode && input.RateLimitPerUser is { } slowmode)
                {
                    channel.RateLimitPerUser = slowmode;
                }

                if (input.Position is { } position)
                {
                    channel.Position = position;
                }

                if (traits.HasThreadDefaults)
                {
                    channel.DefaultAutoArchiveDuration = input.DefaultAutoArchiveDuration ?? channel.DefaultAutoArchiveDuration;
                    channel.DefaultThreadRateLimitPerUser = input.DefaultThreadRateLimitPerUser ?? channel.DefaultThreadRateLimitPerUser;
                }

                if (traits.Family == ChannelFamily.Voice && channel.Voice is { } voice)
                {
                    channel.Voice = voice with
                    {
                        Bitrate = input.Bitrate ?? voice.Bitrate,
                        UserLimit = input.UserLimit ?? voice.UserLimit,
                        RtcRegion = input.ChangeRtcRegion ? input.RtcRegion : voice.RtcRegion,
                        VideoQualityMode = input.VideoQualityMode ?? voice.VideoQualityMode,
                    };
                }

                if (traits.Family == ChannelFamily.Forum && channel.Forum is { } forum)
                {
                    channel.Forum = forum with
                    {
                        DefaultSortOrder = input.ChangeDefaultSortOrder ? input.DefaultSortOrder : forum.DefaultSortOrder,
                        DefaultForumLayout =
                            kind == ChannelKind.GuildForum
                                ? input.DefaultForumLayout ?? forum.DefaultForumLayout
                                : forum.DefaultForumLayout,
                        AvailableTags = tags ?? forum.AvailableTags,
                        DefaultReactionEmoji = input.ChangeDefaultReactionEmoji ? input.DefaultReactionEmoji : forum.DefaultReactionEmoji,
                    };
                    if (tags is not null)
                    {
                        RemoveMissingTagsFromPostsUnderLock(channel);
                    }

                    if (input.Flags is { } flags)
                    {
                        var mask = ForumFlagsMask(kind);
                        channel.Flags = (channel.Flags & ~mask) | (flags & mask);
                    }
                }

                publish = true; // every accepted update of a guild channel is announced, a change or not (observed, UR-010)
            }
            else if (channel.Kind == ChannelKind.GroupDm && channel.Group is { } group)
            {
                // A group DM only has a name and an icon (ADR 0014, § 4); the guild fields are ignored. An icon that is no image was refused by the
                // validator (phase 1). `name: ""` clears the name (the validator keeps the empty string, null means unchanged).
                if (input.Name is { } groupName)
                {
                    var newName = groupName.Length == 0 ? null : groupName;
                    if (!string.Equals(channel.Name, newName, StringComparison.Ordinal))
                    {
                        channel.Name = newName;
                        publish = true;
                    }
                }

                if (input.ChangeIcon && !string.Equals(group.IconHash, input.IconHash, StringComparison.Ordinal))
                {
                    channel.Group = group with { IconHash = input.IconHash };
                    publish = true;
                }
            }

            var snapshot = channel.ToSnapshot();
            if (publish)
            {
                Publish(new ChannelUpdated(NextChangeNumber(), snapshot));
            }

            PublishSyncedChildrenUnderLock(synced, channel.Overwrites);

            // Discord announces the category a channel moves into, after the channel (observed, UR-009).
            if (joinedCategory is not null)
            {
                Publish(new ChannelUpdated(NextChangeNumber(), joinedCategory.ToSnapshot()));
            }

            if (unchanged is not null)
            {
                RecordAuditUnderLock(audit, AuditChanges.Channel(unchanged, snapshot));
                overwriteAudits.ForEach(RecordAuditUnderLock);
            }

            return snapshot;
        }
    }

    /// <summary>
    /// The conversions of <see cref="ChannelTraits.ConvertibleTo"/> (the reading by kind) that <see cref="CanBecome"/> lets the caller make in the
    /// guild (the reading by guild), in the order of <see cref="ChannelTraits.ConvertibleTo"/>.
    /// </summary>
    private static ChannelKind[] AllowedConversions(StateCaller caller, GuildEntity guild, ChannelKind kind)
    {
        var allowed = new List<ChannelKind>();
        foreach (var target in ChannelTraits.ConvertibleTo(kind))
        {
            if (CanBecome(caller, guild, target))
            {
                allowed.Add(target);
            }
        }

        return [.. allowed];
    }

    /// <summary>
    /// Whether a caller may turn a channel of the guild into the kind (ADR 0005, amendment 05C; ADR 0018, § 3). The bot turns a channel
    /// into an announcement channel only in a guild with the <c>NEWS</c> feature; a <see cref="StateCaller.Fixture"/> caller (seed, test commands) is
    /// not checked, like the visibility of a guild (amendment 04B of ADR 0004): this is a control on what the bot asks, not an invariant of the state.
    /// The single place where a conversion depends on the guild.
    /// </summary>
    private static bool CanBecome(StateCaller caller, GuildEntity guild, ChannelKind target) =>
        caller == StateCaller.Fixture || target != ChannelKind.GuildAnnouncement || HasFeature(guild, GuildFeatures.News);

    /// <summary>
    /// Whether a caller may create a channel of the kind in the guild (ADR 0018, § 3): the single place where a creation depends on the
    /// guild. The bot creates an announcement channel only with <c>NEWS</c>, a stage channel only with <c>COMMUNITY</c>, and a media channel
    /// in no guild (observed, UR-010; that each feature opens its own type is a hypothesis, UR-176). <see cref="StateCaller.Fixture"/> is not
    /// checked, as in <see cref="CanBecome"/>.
    /// </summary>
    private static bool CanCreate(StateCaller caller, GuildEntity guild, ChannelKind kind) =>
        caller == StateCaller.Fixture
        || kind switch
        {
            ChannelKind.GuildAnnouncement => HasFeature(guild, GuildFeatures.News),
            ChannelKind.GuildStageVoice => HasFeature(guild, GuildFeatures.Community),
            ChannelKind.GuildMedia => false,
            _ => true,
        };

    /// <summary>
    /// Converts a channel kind to the requested type when it is one of the allowed conversions (text &lt;-&gt; announcement, ADR 0013, § 5);
    /// any other target is refused and <paramref name="to"/> stays the current kind.
    /// </summary>
    private static bool TryConvertKind(ChannelKind from, int requested, ReadOnlySpan<ChannelKind> allowed, out ChannelKind to)
    {
        foreach (var target in allowed)
        {
            if ((int)target == requested)
            {
                to = target;
                return true;
            }
        }

        to = from;
        return false;
    }

    /// <summary>
    /// Deletes a guild channel and its messages, and returns what the channel was. Its ID is never reused in this fake. Like
    /// Discord, "deleting" a 1:1 DM channel only closes it: the channel stays, nothing is committed, and it is returned as it is. The bot
    /// leaving a group DM removes the channel and its messages from the state (one <see cref="ChannelDeleted"/>; ADR 0014, § 4).
    /// Deleting a category does not delete its children (ADR 0013, § 3): in the same commit each of them, by ascending ID, loses
    /// its parent and publishes a <see cref="ChannelUpdated"/> carrying it after the change, then the category publishes its
    /// <see cref="ChannelDeleted"/>. The live invites of the channel are deleted with it: one <see cref="InviteDeleted"/> each, in creation order,
    /// before the <see cref="ChannelDeleted"/> (hypothesis, UR-088), and so are its scheduled events, finished ones included (SE11), then its
    /// open stage, after those events (SI9, UR-240). A guild setting that named the channel is cleared, and the
    /// <see cref="GuildUpdated"/> comes before the <see cref="ChannelDeleted"/> (observed, UR-016).
    /// </summary>
    /// <param name="caller">The caller; the bot is refused a channel of a guild it is not a member of.</param>
    /// <param name="channelId">The channel ID.</param>
    /// <returns>
    /// The channel, <see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/> (the <see cref="StateCaller.Bot"/> caller without <c>MANAGE_CHANNELS</c>) or
    /// <see cref="StateFailureKind.ChannelRequiredForCommunity"/> (the bot, on the rules or community updates channel of a
    /// <c>COMMUNITY</c> guild; ADR 0018).
    /// </returns>
    internal StateResult<ChannelSnapshot> DeleteChannel(StateCaller caller, ulong channelId)
    {
        lock (_gate)
        {
            using var view = TrackBotViewOfChannelUnderLock(channelId);
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            var required = channel.Thread is null ? RoutePermissions.ManageChannels : RoutePermissions.ManageThreads;
            if (CheckChannelPermissionsUnderLock(caller, channel, required) is { } missing)
            {
                return missing;
            }

            // A control on what the bot asks, like CanCreate: the seed and the test commands are not subject to it.
            if (caller == StateCaller.Bot && channel.GuildId is { } owner && IsRequiredForCommunity(_guilds[owner], channel.Id))
            {
                return new StateFailure(StateFailureKind.ChannelRequiredForCommunity, channel.Id);
            }

            var snapshot = SnapshotOfChannelUnderLock(channel);

            // A thread has its own fact, and nothing points to it: no invite, no guild setting, no voice state. The message it was started
            // from keeps HAS_THREAD. The fact comes before the removal, in the same commit: whether the bot sees the thread is judged on it.
            if (channel.Thread is not null)
            {
                var threadAudit = PrepareAuditUnderLock(
                    _guilds[channel.GuildId!.Value],
                    AuditLogAction.ThreadDelete,
                    channel.Id,
                    instant: null
                );
                Publish(new ThreadDeleted(NextChangeNumber(), snapshot));
                RemoveChannelUnderLock(channel);
                RecordAuditUnderLock(threadAudit, AuditChanges.Thread(snapshot, after: null));
                return snapshot;
            }

            if (channel.GuildId is not { } guildId)
            {
                // A group DM is left for good (ADR 0014, § 4); a 1:1 DM is only closed.
                if (channel.Kind == ChannelKind.GroupDm)
                {
                    LeaveGroupDmUnderLock(channel, snapshot);
                }

                return snapshot;
            }

            var guild = _guilds[guildId];

            // One entry for the channel: what it takes with it (messages, overwrites, threads, webhooks, invites, events) has none.
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.ChannelDelete, channel.Id, instant: null);
            if (channel.Kind == ChannelKind.GuildCategory)
            {
                foreach (var childId in guild.ChannelIds.Order())
                {
                    var child = _channels[childId];
                    if (child.ParentId == channelId)
                    {
                        child.ParentId = null;
                        Publish(new ChannelUpdated(NextChangeNumber(), child.ToSnapshot()));
                    }
                }
            }

            DeleteInvitesOfChannelUnderLock(channelId);
            DeleteScheduledEventsOfChannelUnderLock(guild, channelId);
            DeleteStageInstanceOfChannelUnderLock(channelId);
            RemoveThreadsOfChannelUnderLock(channel);
            RemoveChannelUnderLock(channel);

            // A guild setting never points to a channel that is gone: the reference is cleared in the same commit, and the guild is
            // published as updated before the channel's own fact (observed for the system channel, UR-016).
            if (ClearChannelReferences(guild.Settings, channelId) is { } cleared)
            {
                guild.Settings = cleared;
                Publish(new GuildUpdated(NextChangeNumber(), SnapshotOf(guild)));
            }

            Publish(new ChannelDeleted(NextChangeNumber(), snapshot));
            EndVoiceStatesOfChannelUnderLock(channelId);
            RecordAuditUnderLock(audit, AuditChanges.Channel(snapshot, null));

            return snapshot;
        }
    }

    /// <summary>
    /// Whether the channel is one a <c>COMMUNITY</c> guild cannot lose: its rules channel or its community updates channel
    /// (<c>channel.mdx</c>, "Delete/Close Channel").
    /// </summary>
    private static bool IsRequiredForCommunity(GuildEntity guild, ulong channelId) =>
        HasFeature(guild, GuildFeatures.Community)
        && (guild.Settings.RulesChannelId == channelId || guild.Settings.PublicUpdatesChannelId == channelId);

    /// <summary>
    /// Removes a channel from the state with all its messages, the ephemeral responses of interactions included, and its webhooks, in the
    /// same commit (ADR 0007, amendment 07B, § 3). It is the only place a channel leaves the state: every path that deletes one (a guild
    /// channel, a category, a thread, a group DM the bot leaves, and later a deleted guild, channel by channel) goes through it, so that
    /// every message, in either dictionary, always has its channel in the state. The function publishes no fact, for the channel or for a
    /// message: the caller publishes what it needs (a <see cref="ChannelDeleted"/> for a deleted channel or a group DM left), and Discord
    /// sends no event per message. A guild channel may have invites, which never outlive it and are announced: its caller deletes them
    /// first (<see cref="DeleteInvitesOfChannelUnderLock"/>); a private channel has none. The IDs stay in <see cref="_assigned"/>, so they
    /// are never reused. The interactions that answered in the channel are kept; their message IDs just designate nothing any more.
    /// Call only under the lock.
    /// </summary>
    /// <param name="channel">The channel to remove.</param>
    private void RemoveChannelUnderLock(ChannelEntity channel)
    {
        foreach (var messageId in channel.MessageIds)
        {
            ForgetMessageUnderLock(messageId);
        }

        // An ephemeral response is not in the channel's index (it is kept apart): it is found through the channel it was created in.
        List<ulong>? ephemeralIds = null;
        foreach (var (messageId, message) in _ephemeralMessages)
        {
            if (message.ChannelId == channel.Id)
            {
                (ephemeralIds ??= []).Add(messageId);
            }
        }

        if (ephemeralIds is not null)
        {
            foreach (var messageId in ephemeralIds)
            {
                _ephemeralMessages.Remove(messageId);
            }
        }

        RemoveWebhooksOfChannelUnderLock(channel.Id);

        _channels.Remove(channel.Id);
        if (channel.GuildId is { } guildId && _guilds.TryGetValue(guildId, out var guild))
        {
            guild.ChannelIds.Remove(channel.Id);
            guild.ThreadIds.Remove(channel.Id);
        }

        if (channel.Thread is not null && _channels.TryGetValue(channel.ParentId!.Value, out var parent))
        {
            parent.ThreadIds.Remove(channel.Id);
        }

        // The responses of the interactions of this channel left with it: their waiters re-read them (ADR 0007, amendment 07B, § 3).
        SignalInteractionsObservedUnderLock();
    }
}
