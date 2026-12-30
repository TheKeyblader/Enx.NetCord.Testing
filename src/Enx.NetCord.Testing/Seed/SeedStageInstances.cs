using Enx.NetCord.Testing.Rest.Routes.StageInstances;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>
/// The stage gestures of the seed (ADR 0022): each validates its arguments as the routes do, then runs the operation of the state as the
/// fixture caller and describes its refusal. No REST request is recorded.
/// </summary>
internal static class SeedStageInstances
{
    /// <summary>Opens a stage.</summary>
    public static ulong Open(FakeDiscord fake, ulong channelId, string topic, ulong? id)
    {
        ArgumentNullException.ThrowIfNull(topic);
        // Counted in code points, as the REST routes do.
        var length = topic.EnumerateRunes().Count();
        if (length < 1 || length > StageInstanceValidators.MaxTopicLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(topic),
                length,
                $"A stage topic is between 1 and {StageInstanceValidators.MaxTopicLength} characters long."
            );
        }

        SeedGuard.ValidateId(id);
        fake.ThrowIfDisposed();

        var result = fake.State.CreateStageInstance(StateCaller.Fixture, new StageInstanceInput(channelId, topic) { Id = id });
        if (result.TryGetValue(out var stage))
        {
            return stage.Id;
        }

        throw result.Failure.Kind switch
        {
            StateFailureKind.CannotExecuteOnChannelType => new InvalidOperationException($"Channel {channelId} is not a stage channel."),
            StateFailureKind.StageAlreadyOpen => new InvalidOperationException($"Channel {channelId} already has an open stage."),
            _ => SeedGuard.Describe(result.Failure),
        };
    }

    /// <summary>Closes a stage, completing its scheduled event.</summary>
    public static void Close(FakeDiscord fake, ulong channelId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.DeleteStageInstance(StateCaller.Fixture, channelId);
        if (!result.TryGetValue(out _))
        {
            throw result.Failure.Kind == StateFailureKind.UnknownStageInstance
                ? new InvalidOperationException($"Channel {channelId} has no open stage.")
                : SeedGuard.Describe(result.Failure);
        }
    }
}
