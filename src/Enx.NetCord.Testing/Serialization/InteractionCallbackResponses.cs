using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// The Discord <c>InteractionCallbackResponse</c>: the <c>200</c> body of <c>POST /interactions/{interaction_id}/{interaction_token}/callback</c>
/// with <c>with_response</c>. <c>resource</c> is only written for the callbacks the spec gives one (4, 7 and 12).
/// </summary>
internal sealed class InteractionCallbackResponseBody
{
    /// <summary>Gets the interaction the response belongs to.</summary>
    [JsonPropertyName("interaction")]
    public required InteractionCallbackInteractionResponse Interaction { get; init; }

    /// <summary>Gets the resource the response created, or <see langword="null"/> (omitted).</summary>
    [JsonPropertyName("resource")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionCallbackResourceResponse? Resource { get; init; }
}

/// <summary>The Discord <c>InteractionResponse</c> of an <c>InteractionCallbackResponse</c>; the facultative fields are omitted when they do not apply.</summary>
internal sealed class InteractionCallbackInteractionResponse
{
    /// <summary>Gets the interaction ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the interaction type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the activity instance ID of a callback 12.</summary>
    [JsonPropertyName("activity_instance_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActivityInstanceId { get; init; }

    /// <summary>Gets the ID of the message the callback created or updated.</summary>
    [JsonPropertyName("response_message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResponseMessageId { get; init; }

    /// <summary>Gets whether that message is in the loading state.</summary>
    [JsonPropertyName("response_message_loading")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ResponseMessageLoading { get; init; }

    /// <summary>Gets whether that message is ephemeral.</summary>
    [JsonPropertyName("response_message_ephemeral")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ResponseMessageEphemeral { get; init; }
}

/// <summary>
/// One of the <c>CreateMessageInteractionCallbackResponse</c> (4), <c>UpdateMessageInteractionCallbackResponse</c> (7) and
/// <c>LaunchActivityInteractionCallbackResponse</c> (12) of the spec: exactly the member of its type is set.
/// </summary>
internal sealed class InteractionCallbackResourceResponse
{
    /// <summary>Gets the callback type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the message of a callback 4 or 7.</summary>
    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageResponse? Message { get; init; }

    /// <summary>Gets the activity instance of a callback 12.</summary>
    [JsonPropertyName("activity_instance")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActivityInstanceResponse? ActivityInstance { get; init; }
}

/// <summary>The Discord <c>ActivityInstanceCallbackResponse</c>.</summary>
internal sealed class ActivityInstanceResponse
{
    /// <summary>Gets the instance ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}
