using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.StageInstances;

/// <summary>The handlers of <c>/stage-instances</c> (M4-REST-07B, ADR 0022).</summary>
/// <remarks>
/// The routes are under neither <c>/channels</c> nor <c>/guilds</c>, so they have no scope: the state judges the access to the channel
/// (<c>50001</c>), then, except to read, the stage moderator (<c>50013</c>), then the stage. It publishes the facts
/// (<see cref="StageInstanceCreated"/>, <see cref="StageInstanceUpdated"/>, <see cref="StageInstanceDeleted"/>, and
/// <see cref="ScheduledEventUpdated"/> when the event of the stage moves with it).
/// </remarks>
internal static class StageInstanceRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("POST /stage-instances", Create, StageInstanceValidators.ValidateCreate),
        RouteBinding.Of("GET /stage-instances/{channel_id}", Get, StageInstanceValidators.ValidateChannelId),
        RouteBinding.Of("PATCH /stage-instances/{channel_id}", Modify, StageInstanceValidators.ValidateUpdate),
        RouteBinding.Of("DELETE /stage-instances/{channel_id}", Delete, StageInstanceValidators.ValidateChannelId),
    ];

    private static RestResult Create(FakeRestRequest request) =>
        Stage(request.State.CreateStageInstance(StateCaller.Bot, request.GetPayload<StageInstanceInput>()));

    private static RestResult Get(FakeRestRequest request) =>
        Stage(request.State.GetStageInstance(StateCaller.Bot, request.GetPayload<ulong>()));

    private static RestResult Modify(FakeRestRequest request)
    {
        var patch = request.GetPayload<StageInstancePatch>();
        return Stage(request.State.UpdateStageInstance(StateCaller.Bot, patch.ChannelId, patch.Topic, patch.PrivacyLevel));
    }

    private static RestResult Delete(FakeRestRequest request)
    {
        var result = request.State.DeleteStageInstance(StateCaller.Bot, request.GetPayload<ulong>());
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Stage(StateResult<StageInstanceSnapshot> result) =>
        result.TryGetValue(out var stage)
            ? RestResult.Ok(StageInstanceWire.ToStageInstance(stage), FakeDiscordJsonContext.Default.StageInstanceResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
