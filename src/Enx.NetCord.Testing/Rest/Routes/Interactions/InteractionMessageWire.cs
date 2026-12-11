using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Interactions;

/// <summary>
/// A forwarder to <see cref="MessageWire"/>, the one projection of a message (it writes the stored components on every path). It only
/// remains for its two callers under <c>Interactions/</c> (<c>FakeDiscordInteractions</c>, <c>InteractionWire</c>); delete it once they call
/// <see cref="MessageWire.ToResponse"/> directly.
/// </summary>
internal static class InteractionMessageWire
{
    /// <summary>Projects a message with <see cref="MessageWire.ToResponse"/>.</summary>
    /// <param name="message">The message.</param>
    /// <param name="findUser">Looks a user up.</param>
    /// <returns>The DTO.</returns>
    internal static MessageResponse ToResponse(MessageSnapshot message, Func<ulong, UserSnapshot?> findUser)
        => MessageWire.ToResponse(message, findUser);
}
