using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Selects how the directly executed interaction reaches the bot and how its reply returns.</summary>
public enum InteractionTransport
{
    /// <summary>As a Gateway bot: the initial response is sent through REST, <c>POST /interactions/{id}/{token}/callback</c>.</summary>
    Gateway = 0,

    /// <summary>
    /// As an HTTP bot: the initial response is returned inline, as NetCord.Hosting.AspNetCore writes it into the HTTP response;
    /// it never raises a REST error, and a second response throws <see cref="InvalidOperationException"/>.
    /// </summary>
    Http = 1,
}

/// <summary>Configures one direct execution.</summary>
public sealed class InteractionExecutionOptions
{
    /// <summary>Gets the emulated transport. Defaults to <see cref="InteractionTransport.Gateway"/>.</summary>
    public InteractionTransport Transport { get; init; }

    /// <summary>Gets the client given to the interaction, or <see langword="null"/> to use one owned by the fake.</summary>
    /// <remarks>The client must target this fake (<see cref="FakeDiscord.CreateRestClient"/>); the fake cannot check it.</remarks>
    public RestClient? Client { get; init; }
}

/// <summary>Provides a detached snapshot of what an interaction produced.</summary>
/// <remarks>
/// This first version identifies the interaction. The initial response, the original response, the followups and the refused
/// responses join it with the capture of the interaction callbacks.
/// </remarks>
public sealed class InteractionResult
{
    internal InteractionResult(ulong interactionId)
    {
        InteractionId = interactionId;
    }

    /// <summary>Gets the interaction ID.</summary>
    public ulong InteractionId { get; }
}
