using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.JsonModels;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Recording;

/// <summary>
/// The only way from a message of the state to the <see cref="RestMessage"/> a snapshot shows the test: the JSON the fake would answer, read back
/// by NetCord, so no mirror of NetCord's message model exists (ADR 0007, § 4).
/// </summary>
/// <remarks>
/// The snapshot is read by the test, not by the bot: the message is written whole, whatever the <c>MESSAGE_CONTENT</c> intent says. A route
/// answers through <c>MessageWire.ToRestResponse</c> instead.
/// </remarks>
internal static class RestMessageProjection
{
    /// <summary>Gets NetCord's metadata for the message object, which <see cref="RestMessage"/> is built from (ADR 0007, § 4).</summary>
    private static JsonTypeInfo<JsonMessage> JsonMessageInfo { get; } =
        (JsonTypeInfo<JsonMessage>)Discord.SerializerOptions.GetTypeInfo(typeof(JsonMessage));

    /// <summary>Projects a message of the state; called outside its lock, since the projection looks users up.</summary>
    /// <param name="message">The detached message.</param>
    /// <param name="state">The state the message comes from.</param>
    /// <param name="client">The client the message keeps: its methods act through it.</param>
    /// <returns>The message as NetCord reads it.</returns>
    public static RestMessage ToRestMessage(State.MessageSnapshot message, FakeDiscordState state, RestClient client)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            MessageWire.ToResponse(message, state.FindUser),
            FakeDiscordJsonContext.Default.MessageResponse
        );
        var json = JsonSerializer.Deserialize(bytes, JsonMessageInfo)
            ?? throw new InvalidOperationException("NetCord read no message from the fake's payload.");
        return new RestMessage(json, client);
    }
}
