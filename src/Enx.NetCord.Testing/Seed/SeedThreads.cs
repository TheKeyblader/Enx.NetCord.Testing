using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>Creates seeded threads for every handle that can, through the operation of the REST routes, as the fixture caller.</summary>
internal static class SeedThreads
{
    // message.mdx: a content is at most 2000 characters long.
    private const int MaxContentLength = 2000;

    /// <summary>Validates the arguments, then creates the thread through the state and returns its handle.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="input">The thread to create, without its settings, which <paramref name="options"/> give.</param>
    /// <param name="options">The options, or <see langword="null"/>.</param>
    /// <returns>The handle of the thread.</returns>
    /// <exception cref="ArgumentNullException">The name is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An explicit ID is zero, the name is not 1-100 characters long, or an option is out of bounds.</exception>
    /// <exception cref="ArgumentException">An option has no object for this kind of thread.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the thread.</exception>
    public static SeededThread Create(FakeDiscord fake, CreateThreadInput input, SeededThreadOptions? options)
    {
        CheckNameAndOptions(input, options);
        if (options is { Invitable: false } && input.Type != (int)ChannelKind.PrivateThread)
        {
            throw new ArgumentException("Only a private thread can be closed to invitations.", nameof(options));
        }

        if (options?.AppliedTagIds is not null)
        {
            throw new ArgumentException("Only a post of a forum or media channel takes tags.", nameof(options));
        }

        fake.ThrowIfDisposed();
        var result = fake.State.CreateThread(StateCaller.Fixture, WithOptions(input, options));
        if (!result.TryGetValue(out var thread))
        {
            throw Describe(input, result.Failure);
        }

        return new SeededThread(fake, thread.Id);
    }

    /// <summary>Validates the arguments, then creates the post through the state and returns the handle of its thread.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The forum or media channel.</param>
    /// <param name="name">The title.</param>
    /// <param name="content">The content of the first message.</param>
    /// <param name="authorId">The author.</param>
    /// <param name="id">An explicit ID, or <see langword="null"/>.</param>
    /// <param name="options">The options, or <see langword="null"/>.</param>
    /// <returns>The handle of the post.</returns>
    public static SeededThread Post(
        FakeDiscord fake,
        ulong channelId,
        string name,
        string content,
        ulong authorId,
        ulong? id,
        SeededThreadOptions? options
    )
    {
        var thread = new CreateThreadInput(channelId, name, authorId, Id: id);
        CheckNameAndOptions(thread, options);
        ArgumentNullException.ThrowIfNull(content);
        var length = content.EnumerateRunes().Count();
        if (length is < 1 or > MaxContentLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(content),
                length,
                $"The content of a post is between 1 and {MaxContentLength} characters long."
            );
        }

        if (options is { Invitable: false })
        {
            throw new ArgumentException("Only a private thread can be closed to invitations.", nameof(options));
        }

        ulong[] tags = [.. (options?.AppliedTagIds ?? []).Distinct()];
        if (tags.Length > FakeDiscordState.MaxAppliedTags)
        {
            throw new ArgumentException($"A post takes {FakeDiscordState.MaxAppliedTags} tags at most.", nameof(options));
        }

        fake.ThrowIfDisposed();
        var result = fake.State.CreatePost(
            StateCaller.Fixture,
            new CreatePostInput(
                WithOptions(thread, options),
                new CreateMessageInput(channelId, authorId, content),
                EquatableArray<ulong>.From(tags)
            )
        );
        if (!result.TryGetValue(out var post))
        {
            throw result.Failure.Kind switch
            {
                StateFailureKind.UnknownTag => new InvalidOperationException(
                    $"Tag {result.Failure.ResourceId} is not a tag of channel {channelId}."
                ),
                _ => Describe(thread, result.Failure),
            };
        }

        return new SeededThread(fake, post.Thread.Id);
    }

    /// <summary>Adds a tag to a forum or media channel, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="name">The name.</param>
    /// <param name="id">An explicit ID, or <see langword="null"/>.</param>
    /// <param name="moderated">Whether the tag is moderated.</param>
    /// <returns>The tag ID.</returns>
    public static ulong AddTag(FakeDiscord fake, ulong channelId, string name, ulong? id, bool moderated)
    {
        ArgumentNullException.ThrowIfNull(name);
        var length = name.EnumerateRunes().Count();
        if (length is < 1 or > FakeDiscordState.MaxForumTagNameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(name),
                length,
                $"A tag name is between 1 and {FakeDiscordState.MaxForumTagNameLength} characters long."
            );
        }

        SeedGuard.ValidateId(id);
        fake.ThrowIfDisposed();
        var result = fake.State.AddForumTag(channelId, name, moderated, id);
        if (!result.TryGetValue(out var tagId))
        {
            throw result.Failure.Kind switch
            {
                StateFailureKind.MaxForumTags => new InvalidOperationException(
                    $"Channel {channelId} already has {FakeDiscordState.MaxForumTags} tags."
                ),
                StateFailureKind.DuplicateTagName => new InvalidOperationException(
                    $"Channel {channelId} already has a tag named \"{name}\"."
                ),
                _ => SeedGuard.Describe(result.Failure),
            };
        }

        return tagId;
    }

    private static CreateThreadInput WithOptions(CreateThreadInput input, SeededThreadOptions? options) =>
        input with
        {
            AutoArchiveDuration = options?.AutoArchiveDuration,
            RateLimitPerUser = options?.Slowmode,
            Invitable = options?.Invitable ?? true,
            Archived = options?.Archived ?? false,
            Locked = options?.Locked ?? false,
        };

    private static void CheckNameAndOptions(CreateThreadInput input, SeededThreadOptions? options)
    {
        ArgumentNullException.ThrowIfNull(input.Name, "name");
        var length = input.Name.EnumerateRunes().Count();
        if (length is < 1 or > FakeDiscordState.MaxChannelNameLength)
        {
            throw new ArgumentOutOfRangeException(
                "name",
                length,
                $"A thread name is between 1 and {FakeDiscordState.MaxChannelNameLength} characters long."
            );
        }

        SeedGuard.ValidateId(input.Id);
        if (options?.AutoArchiveDuration is { } duration && duration is not (60 or 1440 or 4320 or 10080))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                duration,
                "A thread is archived after 60, 1440, 4320 or 10080 minutes of inactivity."
            );
        }

        if (options?.Slowmode is { } slowmode && slowmode is < 0 or > 21600)
        {
            throw new ArgumentOutOfRangeException(nameof(options), slowmode, "A slowmode is between 0 and 21600 seconds.");
        }
    }

    /// <summary>Makes a member of the guild join a thread on their own, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="userId">The user.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the member, or the user is already in the thread.</exception>
    public static void AddMember(FakeDiscord fake, ulong threadId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.JoinThread(StateCaller.Fixture, threadId, userId);
        if (!result.TryGetValue(out var joined))
        {
            throw result.Failure.Kind switch
            {
                StateFailureKind.UnknownMember => new InvalidOperationException(
                    $"User {userId} is not a member of the guild of thread {threadId}: only a member of the guild joins a thread."
                ),
                StateFailureKind.MaxThreadMembers => new InvalidOperationException(
                    $"Thread {threadId} already has {FakeDiscordState.MaxThreadMembers} members."
                ),
                _ => SeedGuard.Describe(result.Failure),
            };
        }

        if (!joined)
        {
            throw new InvalidOperationException($"User {userId} is already a member of thread {threadId}.");
        }
    }

    /// <summary>Makes a member leave a thread on their own, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="userId">The user.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The thread does not exist, or the user is not in it.</exception>
    public static void RemoveMember(FakeDiscord fake, ulong threadId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.LeaveThread(StateCaller.Fixture, threadId, userId);
        if (!result.TryGetValue(out var left))
        {
            throw SeedGuard.Describe(result.Failure);
        }

        if (!left)
        {
            throw new InvalidOperationException($"User {userId} is not a member of thread {threadId}.");
        }
    }

    /// <summary>Archives or reopens a thread and sets its lock, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="archived">Whether the thread is archived afterwards.</param>
    /// <param name="locked">Whether the thread is locked afterwards.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The thread does not exist, or it already is as asked.</exception>
    public static void SetArchival(FakeDiscord fake, ulong threadId, bool archived, bool locked)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.SetThreadArchival(threadId, archived, locked);
        if (!result.TryGetValue(out var changed))
        {
            throw SeedGuard.Describe(result.Failure);
        }

        if (!changed)
        {
            throw new InvalidOperationException(
                $"Thread {threadId} is already {(archived ? "archived" : "active")} and {(locked ? "locked" : "unlocked")}."
            );
        }
    }

    private static InvalidOperationException Describe(CreateThreadInput input, StateFailure failure) =>
        failure.Kind switch
        {
            StateFailureKind.CannotExecuteOnChannelType => new InvalidOperationException(
                $"Channel {input.ParentId} takes no thread: threads are created in text and announcement channels."
            ),
            StateFailureKind.InvalidThreadType => new InvalidOperationException(
                $"Channel {input.ParentId} is an announcement channel: it has no private thread."
            ),
            StateFailureKind.InvalidMessageType => new InvalidOperationException(
                $"Message {failure.ResourceId} is a system message: no thread starts from it."
            ),
            StateFailureKind.ThreadAlreadyCreated => new InvalidOperationException(
                $"A thread was already created from message {failure.ResourceId}."
            ),
            StateFailureKind.UnknownMember => new InvalidOperationException(
                $"User {failure.ResourceId} is not a member of the guild of channel {input.ParentId}: a thread is owned by a member."
            ),
            _ => SeedGuard.Describe(failure),
        };
}
