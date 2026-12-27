using System.Text.Json;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Recording;
using NetCord.Gateway;

namespace Enx.NetCord.Testing;

/// <summary>Describes one frame of the in-memory Gateway: a message or a close, in either direction.</summary>
/// <remarks>
/// <para>
/// An instance is a detached copy: it holds no disposable <see cref="JsonDocument"/> and no reference to the fake's state, session or connection.
/// </para>
/// <para>
/// The value of every <c>token</c> property is masked; the rest of the payload is kept as sent. A token written elsewhere, such as in the content of
/// a message or in a URL, is not. The client receives the frame intact.
/// </para>
/// </remarks>
public sealed class RecordedGatewayFrame
{
    private RecordedGatewayFrame(GatewayFrameEntry entry)
    {
        Direction = entry.Direction;
        Opcode = entry.Opcode is >= byte.MinValue and <= byte.MaxValue ? (GatewayOpcode)entry.Opcode : null;
        EventName = entry.EventName;
        Data = ReadData(entry.Json);
        IsReplay = entry.IsReplay;
        CloseCode = entry.CloseCode;
        ConnectionNumber = entry.ConnectionNumber;
        SessionId = entry.SessionId;
        Sequence = entry.Sequence;
        CloseDescription = entry.CloseDescription;
    }

    /// <summary>Gets the side the frame comes from.</summary>
    public GatewayFrameDirection Direction { get; }

    /// <summary>Gets the opcode, <c>op</c>, or <see langword="null"/> for a close and for a client message in which the fake reads none.</summary>
    /// <remarks>
    /// An opcode that NetCord does not name is kept as a value outside the enumeration, such as <c>(GatewayOpcode)31</c>. It is
    /// <see langword="null"/> for a client message that is too large or not valid JSON, that has no integer <c>op</c>, or whose <c>op</c> is not
    /// between 0 and 255. A binary message is read like a text one.
    /// </remarks>
    public GatewayOpcode? Opcode { get; }

    /// <summary>Gets the event name, <c>t</c>, such as <c>MESSAGE_CREATE</c>; <see langword="null"/> except for a dispatch.</summary>
    public string? EventName { get; }

    /// <summary>Gets the detached JSON data, <c>d</c>, with the value of every <c>token</c> property masked, if available.</summary>
    /// <remarks>
    /// <para>
    /// It is <see langword="null"/> for a close, for a message without <c>d</c>, for a client message the fake does not decode, and for a message
    /// that cannot be masked reliably, because the name of one of its properties is not valid Unicode text. The JSON literal <c>null</c> is a
    /// <see cref="JsonElement"/> whose kind is <see cref="JsonValueKind.Null"/>. A <c>token</c> that is <c>null</c> is kept.
    /// </para>
    /// <para>
    /// The JSON is that of the sender: the fake writes an ID as a string, like Discord, while NetCord writes the IDs of its commands, such as the
    /// <c>guild_id</c> of a Request Guild Members, as numbers.
    /// </para>
    /// </remarks>
    public JsonElement? Data { get; }

    /// <summary>Gets a value indicating whether the frame is a dispatch of the session sent again because the client resumed it.</summary>
    /// <remarks>
    /// Also <see langword="true"/> for an event the client had never received, dispatched while it was disconnected. <c>RESUMED</c>, which ends the
    /// replay, is not one.
    /// </remarks>
    public bool IsReplay { get; }

    /// <summary>Gets the close code; <see langword="null"/> unless the frame is a close.</summary>
    public int? CloseCode { get; }

    /// <summary>Gets the number of the connection within the fake, in creation order, from 1. A client that reconnects gets a new one.</summary>
    public int ConnectionNumber { get; }

    /// <summary>Gets the ID of the session the connection held when the frame was written, or <see langword="null"/> if it held none.</summary>
    /// <remarks>
    /// It is the <see cref="GatewayClient.SessionId"/> of the client, or of the shard of a sharded client, which tells the frames of several clients
    /// apart. It is <see langword="null"/> for Hello, for the Identify or the Resume that binds the session, for what a client sends after a close of
    /// the fake, and on a connection whose session another client has resumed; <see cref="ConnectionNumber"/> then tells where the frame belongs.
    /// </remarks>
    public string? SessionId { get; }

    /// <summary>Gets the sequence number, <c>s</c>; <see langword="null"/> except for a dispatch. For the failure messages.</summary>
    internal int? Sequence { get; }

    /// <summary>Gets the close reason, if any: free text when the client closed. For the failure messages.</summary>
    internal string? CloseDescription { get; }

    /// <summary>Projects an entry of the journal into a detached public record. Never throws, whatever a client sent.</summary>
    /// <param name="entry">The internal entry.</param>
    /// <returns>A new record sharing nothing mutable with <paramref name="entry"/>.</returns>
    internal static RecordedGatewayFrame From(GatewayFrameEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new RecordedGatewayFrame(entry);
    }

    private static JsonElement? ReadData(byte[]? json)
    {
        // Masked whatever the direction: a client message already is, but the public guarantee then depends on no other path.
        if (json is null || GatewayFrameRedaction.MaskTokens(json) is not { } masked)
        {
            return null;
        }

        using var document = JsonDocument.Parse(masked);
        var root = document.RootElement;

        // Clone copies the element out of the pooled document, which is disposed right after.
        return root.ValueKind == JsonValueKind.Object && root.TryGetMember("d", out var data) ? data.Clone() : null;
    }
}
