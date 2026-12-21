using System.Text.Json;

namespace Enx.NetCord.Testing.Recording;

/// <summary>The side a Gateway frame comes from.</summary>
internal enum GatewayFrameDirection
{
    /// <summary>Sent by the client, received by the fake.</summary>
    FromClient,

    /// <summary>Sent by the fake: written to the queue of the connection, whether or not the client has read it.</summary>
    ToClient,
}

/// <summary>
/// One frame of the Gateway journal (ADR 0009, § 10): a complete message or a close, in either direction. Immutable, and detached from the
/// state, the session and the connection.
/// </summary>
internal sealed class GatewayFrameEntry
{
    /// <summary>Gets the number of the connection, in creation order within the fake, from 1.</summary>
    public required int ConnectionNumber { get; init; }

    /// <summary>
    /// Gets the ID of the session bound to the connection when the frame was recorded, or <see langword="null"/>: Hello, and the IDENTIFY or
    /// RESUME that binds the session, come before it.
    /// </summary>
    public string? SessionId { get; init; }

    /// <summary>Gets the direction.</summary>
    public required GatewayFrameDirection Direction { get; init; }

    /// <summary>Gets the opcode; <see langword="null"/> for a close, or a client message in which the fake cannot read one.</summary>
    public int? Opcode { get; init; }

    /// <summary>Gets the event name, <c>t</c>; <see langword="null"/> except for a dispatch.</summary>
    public string? EventName { get; init; }

    /// <summary>Gets the sequence number, <c>s</c>; <see langword="null"/> except for a dispatch.</summary>
    public int? Sequence { get; init; }

    /// <summary>
    /// Gets the whole message as UTF-8 JSON, envelope included, with the tokens of a client message masked (<see cref="GatewayFrameRedaction"/>).
    /// <see langword="null"/> for a close, and for a client message that cannot be masked reliably: one the fake does not decode (binary, too
    /// large, invalid JSON), or with a property name that cannot be read (a lone surrogate). The array is never written to again.
    /// </summary>
    public byte[]? Json { get; init; }

    /// <summary>Gets a value indicating whether the frame is a retained dispatch sent again, with its original <c>s</c>, by a RESUME.</summary>
    public bool IsReplay { get; init; }

    /// <summary>Gets the close code; <see langword="null"/> unless the frame is a close.</summary>
    public int? CloseCode { get; init; }

    /// <summary>Gets the close reason, if any.</summary>
    public string? CloseDescription { get; init; }

    /// <summary>Parses <see cref="Json"/>.</summary>
    /// <returns>A new element that shares nothing with the journal, or <see langword="null"/> when there is no payload.</returns>
    public JsonElement? ReadPayload()
    {
        if (Json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(Json);
        return document.RootElement.Clone();
    }
}
