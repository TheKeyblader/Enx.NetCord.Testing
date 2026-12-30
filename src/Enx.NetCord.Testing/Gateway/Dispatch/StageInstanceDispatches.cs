using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.StageInstances;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The stage dispatches (<c>gateway-events.mdx</c>, « Stage Instances »), under <c>GUILDS</c>: the object of the route. They are told whatever
/// the bot sees of the channel, like the voice states (hypothesis, UR-240), unlike the scheduled event the stage may go with
/// (<see cref="ScheduledEventDispatches"/>): the two do not always come in pairs. When one brings the other, the stage is told first, except
/// when their channel is deleted (hypotheses, UR-239 and UR-240): the order of the facts.
/// </summary>
internal static class StageInstanceDispatches
{
    /// <summary>The event of an opened stage.</summary>
    public const string StageInstanceCreate = "STAGE_INSTANCE_CREATE";

    /// <summary>The event of a modified stage.</summary>
    public const string StageInstanceUpdate = "STAGE_INSTANCE_UPDATE";

    /// <summary>The event of a closed stage.</summary>
    public const string StageInstanceDelete = "STAGE_INSTANCE_DELETE";

    /// <summary>Translates an opened stage.</summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch CreateOf(StageInstanceCreated created) => StageOf(StageInstanceCreate, created.GuildId, created.Stage);

    /// <summary>Translates a modified stage.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(StageInstanceUpdated updated) => StageOf(StageInstanceUpdate, updated.GuildId, updated.Stage);

    /// <summary>Translates a closed stage: the stage as it was.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch DeleteOf(StageInstanceDeleted deleted) => StageOf(StageInstanceDelete, deleted.GuildId, deleted.Stage);

    private static GatewayDispatch StageOf(string eventName, ulong guildId, StageInstanceSnapshot stage) =>
        new(
            eventName,
            guildId,
            JsonSerializer.SerializeToUtf8Bytes(
                StageInstanceWire.ToStageInstance(stage),
                FakeDiscordJsonContext.Default.StageInstanceResponse
            )
        );
}
