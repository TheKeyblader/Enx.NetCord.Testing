using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Interactions;

/// <summary>
/// Projects a message the way the interaction paths show it (M2-05): the projection of the message routes (<see cref="MessageWire"/>), plus
/// the components the state keeps for the messages an interaction created or edited. The message routes still write <c>components: []</c>
/// until M1-REST-03D makes <see cref="MessageWire"/> write the stored ones; every interaction path (payload <c>message</c>,
/// <c>resolved.messages</c>, callback <c>resource.message</c>, token routes, <c>InteractionResult</c>) goes through this projection.
/// </summary>
internal static class InteractionMessageWire
{
    /// <summary>Projects a message with its stored components.</summary>
    /// <param name="message">The message.</param>
    /// <param name="findUser">Looks a user up (the state's <c>FindUser</c>, or the users read with the message).</param>
    /// <returns>The DTO.</returns>
    internal static MessageResponse ToResponse(MessageSnapshot message, Func<ulong, UserSnapshot?> findUser)
    {
        var response = MessageWire.ToResponse(message, findUser);
        if (message.Components is { ValueKind: JsonValueKind.Array } components)
        {
            response.Components.AddRange(components.EnumerateArray().Select(component => new MessageComponentResponse(component)));
        }

        return response;
    }
}
