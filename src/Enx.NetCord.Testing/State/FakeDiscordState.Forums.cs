using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// Forum and media channels (ADR 0020, § 7): their tags and flags, the creation of a post, the tags of a post and its pin. A post is a public
// thread whose first message has its ID; a media channel is treated as a forum.
internal sealed partial class FakeDiscordState
{
    /// <summary>The most tags a forum or media channel holds.</summary>
    internal const int MaxForumTags = 20;

    /// <summary>The longest name of a forum tag, in code points (<c>channel.mdx</c>, "Forum Tag Object"; the spec allows 50).</summary>
    internal const int MaxForumTagNameLength = 20;

    /// <summary>The most tags a post carries.</summary>
    internal const int MaxAppliedTags = 5;

    private const int RequireTagFlag = 1 << 4;
    private const int HideMediaDownloadOptionsFlag = 1 << 15;

    // The channel flags an update of a forum or media channel writes; the others are not the application's to set.
    private static int ForumFlagsMask(ChannelKind kind) =>
        kind == ChannelKind.GuildMedia ? RequireTagFlag | HideMediaDownloadOptionsFlag : RequireTagFlag;

    /// <summary>
    /// Creates a post in a forum or media channel: a public thread and its first message, which share one ID (ADR 0020, § 7). The route and
    /// the seed both come here. Refusals, in order, before anything is allocated or written: the channel (access), its family
    /// (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>), <c>SEND_MESSAGES</c> for the bot (<c>CREATE_PUBLIC_THREADS</c> is not
    /// asked), the name, the author, who must be a member of the guild, the tags (<see cref="StateFailureKind.UnknownTag"/>,
    /// <see cref="StateFailureKind.TagRequired"/> or <see cref="StateFailureKind.NoTagForNonModerators"/> for the bot under
    /// <c>REQUIRE_TAG</c>, <see cref="StateFailureKind.MissingPermissions"/> for a moderated tag), then what the message carries, as a
    /// message sent to a channel, its permissions read in the forum.
    /// <para>
    /// One commit, with these facts in this order: <see cref="ThreadCreated"/>, <see cref="ThreadMembersUpdated"/> for the author, who owns
    /// the post, and <see cref="MessageCreated"/> for the first message. The <c>last_message_id</c> of the forum becomes the ID of the post.
    /// </para>
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The post to create.</param>
    /// <returns>The thread and its first message.</returns>
    internal StateResult<PostSnapshot> CreatePost(StateCaller caller, CreatePostInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Thread.Name);
        ArgumentNullException.ThrowIfNull(input.Message.Content);
        ValidateExplicitId(input.Thread.Id, nameof(input));

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var access = ResolveOperationChannelUnderLock(caller, input.Thread.ParentId, ref instant);
            if (!access.TryGetValue(out var forum))
            {
                return access.Failure;
            }

            if (ChannelTraits.Of(forum.Kind).Family != ChannelFamily.Forum)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, forum.Id);
            }

            if (CheckChannelPermissionsUnderLock(caller, forum, RoutePermissions.SendMessage) is { } cannotSend)
            {
                return cannotSend;
            }

            var guild = _guilds[forum.GuildId!.Value];
            if (!IsValidChannelName(input.Thread.Name))
            {
                return new StateFailure(StateFailureKind.InvalidChannelName, forum.Id);
            }

            if (!_users.TryGetValue(input.Thread.OwnerId, out var owner))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.Thread.OwnerId);
            }

            if (!_members.TryGetValue((guild.Id, owner.Id), out var ownerMember))
            {
                return new StateFailure(StateFailureKind.UnknownMember, owner.Id);
            }

            // A tag sent twice is applied once (hypothesis).
            ImmutableArray<ulong> tags = [.. input.AppliedTagIds.Distinct()];
            if (CheckPostTagsUnderLock(caller, forum, [], tags) is { } refusedTags)
            {
                return refusedTags;
            }

            var content = input.Message;
            var required = ContentPermissions(
                embeds: content.Embeds is { Count: > 0 },
                files: content.Attachments is { Count: > 0 },
                poll: content.Poll is not null
            );
            if (CheckChannelPermissionsUnderLock(caller, forum, required) is { } cannotSendContent)
            {
                return cannotSendContent;
            }

            var stickerResult = ResolveMessageStickers(forum, content.StickerIds, caller == StateCaller.Bot || owner.Id == _botId);
            if (!stickerResult.TryGetValue(out var stickers))
            {
                return stickerResult.Failure;
            }

            // Every ID is allocated before the first write: a generator that throws leaves no post behind.
            var now = instant ?? ReadClock();
            var id = ResolveNewId(input.Thread.Id, now);
            _assigned.Add(id);
            var thread = new ChannelEntity(id, ChannelKind.PublicThread, NextOrdinal())
            {
                GuildId = guild.Id,
                Name = input.Thread.Name,
                ParentId = forum.Id,
                RateLimitPerUser = input.Thread.RateLimitPerUser ?? forum.DefaultThreadRateLimitPerUser ?? 0,
                Thread = new ThreadSettings(owner.Id, now)
                {
                    AutoArchiveDuration = input.Thread.AutoArchiveDuration
                        ?? forum.DefaultAutoArchiveDuration
                        ?? DefaultThreadAutoArchiveDuration,
                    AppliedTagIds = tags,
                },
            };
            var first = BuildMessageUnderLock(
                caller,
                id,
                thread,
                permissionChannel: forum,
                content with
                {
                    ChannelId = id,
                    AuthorId = owner.Id,
                },
                new MessageLinks(null, null, null, stickers),
                now
            );

            var membership = new ThreadMembership(now);
            thread.Thread.Members.Add(owner.Id, membership);
            _channels.Add(id, thread);
            guild.ThreadIds.Add(id);
            forum.ThreadIds.Add(id);
            if (forum.LastMessageId is not { } lastPost || id > lastPost)
            {
                forum.LastMessageId = id;
            }

            StoreMessageUnderLock(thread, first, now);

            var snapshot = SnapshotOfChannelUnderLock(thread);
            var message = Snapshot(first, guild.Id);
            Publish(new ThreadCreated(NextChangeNumber(), snapshot));
            Publish(
                new ThreadMembersUpdated(
                    NextChangeNumber(),
                    snapshot,
                    [ThreadMemberDetailsUnderLock(thread, owner.Id, membership)],
                    [],
                    IsCreation: true
                )
            );
            Publish(new MessageCreated(NextChangeNumber(), message, owner.ToSnapshot(), ownerMember.ToSnapshot()));

            // A post seeded archived or locked: created as any other, then updated, in the same commit.
            if (input.Thread.Archived || input.Thread.Locked)
            {
                SetThreadMetadataUnderLock(thread, input.Thread.Archived, input.Thread.Locked, autoArchiveDuration: null, now);
                snapshot = SnapshotOfChannelUnderLock(thread);
                Publish(new ThreadUpdated(NextChangeNumber(), snapshot, Unarchived: false));
            }

            return new PostSnapshot(snapshot, message);
        }
    }

    /// <summary>
    /// The gesture of the seed that adds a tag after those of a forum or media channel, with a <see cref="ChannelUpdated"/>. Refusals, before
    /// anything is allocated or written: the channel, its family (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>),
    /// <see cref="StateFailureKind.MaxForumTags"/> and <see cref="StateFailureKind.DuplicateTagName"/>.
    /// </summary>
    /// <param name="channelId">The forum or media channel.</param>
    /// <param name="name">The name.</param>
    /// <param name="moderated">Whether adding the tag to a post takes <c>MANAGE_THREADS</c>.</param>
    /// <param name="id">An explicit ID, or <see langword="null"/>.</param>
    /// <returns>The ID of the tag.</returns>
    internal StateResult<ulong> AddForumTag(ulong channelId, string name, bool moderated, ulong? id)
    {
        ArgumentNullException.ThrowIfNull(name);
        ValidateExplicitId(id, nameof(id));

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var access = ResolveOperationChannelUnderLock(StateCaller.Fixture, channelId, ref instant);
            if (!access.TryGetValue(out var forum))
            {
                return access.Failure;
            }

            if (forum.Forum is not { } settings)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, forum.Id);
            }

            if (settings.AvailableTags.Count >= MaxForumTags)
            {
                return new StateFailure(StateFailureKind.MaxForumTags, forum.Id);
            }

            if (settings.AvailableTags.Any(tag => string.Equals(tag.Name, name, StringComparison.Ordinal)))
            {
                return new StateFailure(StateFailureKind.DuplicateTagName, forum.Id);
            }

            var tagId = ResolveNewId(id, instant ?? ReadClock());
            _assigned.Add(tagId);
            forum.Forum = settings with
            {
                AvailableTags = EquatableArray<ForumTag>.From([
                    .. settings.AvailableTags,
                    new ForumTag(tagId, name, moderated, null, null),
                ]),
            };
            Publish(new ChannelUpdated(NextChangeNumber(), forum.ToSnapshot()));
            return tagId;
        }
    }

    // The tags of a forum or media channel as written, judged before anything is allocated (hypothesis T24): names are unique, an ID is one
    // of a tag the channel has, once, and a custom emoji is one of the guild. A kept tag may send back the emoji it already has, deleted
    // from the guild since: a client that rewrites the list it read is not refused for it (hypothesis, UR-225).
    private StateFailure? CheckForumTagsUnderLock(GuildEntity guild, EquatableArray<ForumTag> stored, IReadOnlyList<ForumTagInput> sent)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var kept = new HashSet<ulong>();
        foreach (var tag in sent)
        {
            if (!names.Add(tag.Name))
            {
                return new StateFailure(StateFailureKind.DuplicateTagName, guild.Id);
            }

            if (tag.Id is { } id && (!stored.Any(known => known.Id == id) || !kept.Add(id)))
            {
                return new StateFailure(StateFailureKind.UnknownTag, id);
            }

            var unchanged = tag.Id is { } keptId && stored.Any(known => known.Id == keptId && known.EmojiId == tag.EmojiId);
            if (!unchanged && CheckForumEmoji(guild, tag.EmojiId) is { } unknownEmoji)
            {
                return unknownEmoji;
            }
        }

        return null;
    }

    private static StateFailure? CheckForumEmoji(GuildEntity guild, ulong? emojiId) =>
        emojiId is { } id && !guild.EmojiIds.Contains(id) ? new StateFailure(StateFailureKind.UnknownForumEmoji, id) : null;

    // The tags to store, once judged: a tag without an ID takes a new one. Call only under the lock, before the channel is written.
    private EquatableArray<ForumTag> AllocateForumTagsUnderLock(IReadOnlyList<ForumTagInput> sent, DateTimeOffset now)
    {
        var tags = new List<ForumTag>(sent.Count);
        foreach (var tag in sent)
        {
            var id = tag.Id ?? ResolveNewId(null, now);
            _assigned.Add(id);
            tags.Add(new ForumTag(id, tag.Name, tag.Moderated, tag.EmojiId, tag.EmojiName));
        }

        return EquatableArray<ForumTag>.From(tags);
    }

    // The tags a post has after a change, judged in this order (hypothesis T25): each is one of the forum; one at least under REQUIRE_TAG
    // (the seed is not held to it), refused with 40066 when every tag of the forum is moderated and the caller has no MANAGE_THREADS
    // (documented code, the exact case is a hypothesis, UR-225), else with 40067; and adding or removing a moderated tag takes
    // MANAGE_THREADS (documented, channel.mdx, "Forum Tag Object"; the code of that refusal is a hypothesis). Call only under the lock.
    private StateFailure? CheckPostTagsUnderLock(
        StateCaller caller,
        ChannelEntity forum,
        ImmutableArray<ulong> current,
        ImmutableArray<ulong> wanted
    )
    {
        var available = forum.Forum!.AvailableTags;
        foreach (var id in wanted)
        {
            if (!available.Any(tag => tag.Id == id))
            {
                return new StateFailure(StateFailureKind.UnknownTag, id);
            }
        }

        if (caller != StateCaller.Fixture && wanted.IsEmpty && (forum.Flags & RequireTagFlag) != 0)
        {
            // With no tag at all, nothing sets the moderators apart: the plain refusal.
            var onlyModerated = available.Count > 0 && available.All(tag => tag.Moderated);
            var kind =
                onlyModerated && CheckChannelPermissionsUnderLock(caller, forum, RoutePermissions.ManageThreads) is not null
                    ? StateFailureKind.NoTagForNonModerators
                    : StateFailureKind.TagRequired;
            return new StateFailure(kind, forum.Id);
        }

        return available.Any(tag => tag.Moderated && current.Contains(tag.Id) != wanted.Contains(tag.Id))
            ? CheckChannelPermissionsUnderLock(caller, forum, RoutePermissions.ManageThreads)
            : null;
    }

    // A tag removed from a forum leaves its posts, archived ones included, with no fact for them (hypothesis T24). Call only under the lock.
    private void RemoveMissingTagsFromPostsUnderLock(ChannelEntity forum)
    {
        var available = forum.Forum!.AvailableTags.Select(tag => tag.Id).ToHashSet();
        foreach (var threadId in forum.ThreadIds)
        {
            var thread = _channels[threadId].Thread!;
            if (thread.AppliedTagIds is { } applied)
            {
                thread.AppliedTagIds = [.. applied.Where(available.Contains)];
            }
        }
    }

    // A forum holds one pinned post (hypothesis T26). Call only under the lock, for a post.
    private StateFailure? CheckPostPinUnderLock(ChannelEntity post)
    {
        var forum = _channels[post.ParentId!.Value];
        return forum.ThreadIds.Any(id => id != post.Id && (_channels[id].Flags & PinnedThreadFlag) != 0)
            ? new StateFailure(StateFailureKind.MaxPinnedThreads, forum.Id)
            : null;
    }
}
