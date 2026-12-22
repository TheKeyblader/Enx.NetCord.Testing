using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The interaction dispatch (<c>gateway-events.mdx</c>, « Interaction Create »: the inner payload is an interaction), without intent. Its
/// <c>d</c> is the single payload of the three delivery paths (<see cref="InteractionWire"/>; ADR 0007, § 2), never a second projection.
/// </summary>
internal static class InteractionDispatches
{
    /// <summary>The event of a used interaction.</summary>
    public const string InteractionCreate = "INTERACTION_CREATE";

    /// <summary>
    /// Translates a created interaction. Only one delivered through the Gateway is dispatched: the test runs the handler of a direct one itself,
    /// and an HTTP one is posted to the bot's endpoint (<c>receiving-and-responding.mdx</c>: the two methods are mutually exclusive).
    /// </summary>
    /// <remarks>
    /// The event is addressed to the application, not to a member of the guild: it also reaches the bot in a guild it is not a member of (user
    /// installation; ADR 0007, amendment 07D, § 4; to be confirmed, UR-127). It goes to the shard of its guild, or to shard 0 in a DM or a group DM.
    /// </remarks>
    /// <param name="created">The fact.</param>
    /// <param name="applicationId">The ID of the application, which is the bot's user ID.</param>
    /// <returns>The dispatch, or nothing for another delivery path.</returns>
    public static IReadOnlyList<GatewayDispatch> CreateOf(InteractionCreated created, ulong applicationId)
        => created.Creation.Interaction.Delivery == InteractionDelivery.Gateway
            ?
            [
                new(InteractionCreate, created.Creation.Interaction.GuildId, InteractionWire.Serialize(created.Creation, applicationId))
                {
                    IgnoresMembership = true,
                    InteractionId = created.Creation.Interaction.Id,
                },
            ]
            : [];
}
