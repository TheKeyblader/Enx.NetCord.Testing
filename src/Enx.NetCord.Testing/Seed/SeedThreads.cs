using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>Creates seeded threads for every handle that can, through the operation of the REST routes, as the fixture caller.</summary>
internal static class SeedThreads
{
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

        if (options is { Invitable: false } && input.Type != (int)ChannelKind.PrivateThread)
        {
            throw new ArgumentException("Only a private thread can be closed to invitations.", nameof(options));
        }

        fake.ThrowIfDisposed();
        var result = fake.State.CreateThread(
            StateCaller.Fixture,
            input with
            {
                AutoArchiveDuration = options?.AutoArchiveDuration,
                RateLimitPerUser = options?.Slowmode,
                Invitable = options?.Invitable ?? true,
            }
        );
        if (!result.TryGetValue(out var thread))
        {
            throw Describe(input, result.Failure);
        }

        return new SeededThread(fake, thread.Id);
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
