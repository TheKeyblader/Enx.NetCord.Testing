using System.Net;
using System.Text.Json;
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

/// <summary>Identifies how an initial response reached the fake.</summary>
public enum InteractionCallbackEntry
{
    /// <summary>Through the REST callback route, <c>POST /interactions/{interaction_id}/{interaction_token}/callback</c>.</summary>
    Rest = 0,

    /// <summary>Inline, as the body of the HTTP response of an HTTP interaction.</summary>
    Inline = 1,
}

/// <summary>Provides a detached snapshot of what an interaction produced, as the invoking user sees it (ephemeral messages included).</summary>
/// <remarks>
/// <see cref="Requests"/> is read in the REST journal first; then <see cref="Callback"/>, <see cref="Response"/>, <see cref="Followups"/>,
/// <see cref="Modal"/>, <see cref="AutocompleteChoices"/> and <see cref="RejectedCallbacks"/> are read in the fake's state in one step, neither
/// in the journal nor on the clock: every request <see cref="Requests"/> lists already has its effect in the other members. A message deleted,
/// alone or with its channel, is no longer listed. Nothing changes once the snapshot is taken.
/// </remarks>
public sealed class InteractionResult
{
    internal InteractionResult(
        ulong interactionId,
        InteractionCallbackSnapshot? callback,
        RestMessage? response,
        IReadOnlyList<RestMessage> followups,
        InteractionModal? modal,
        IReadOnlyList<ApplicationCommandOptionChoice>? autocompleteChoices,
        IReadOnlyList<RejectedInteractionCallback> rejectedCallbacks,
        IReadOnlyList<RecordedRestRequest> requests
    )
    {
        InteractionId = interactionId;
        Callback = callback;
        Response = response;
        Followups = followups;
        Modal = modal;
        AutocompleteChoices = autocompleteChoices;
        RejectedCallbacks = rejectedCallbacks;
        Requests = requests;
    }

    /// <summary>Gets the interaction ID.</summary>
    public ulong InteractionId { get; }

    /// <summary>Gets the accepted initial response, or <see langword="null"/> if the bot has not responded (or every attempt was refused).</summary>
    public InteractionCallbackSnapshot? Callback { get; }

    /// <summary>Gets the original response in its current state, or <see langword="null"/> if none exists.</summary>
    /// <remarks>
    /// The message of a callback 4 or 5 (with the <c>LOADING</c> flag until it is completed), or the message of the component for callbacks
    /// 6 and 7. <see langword="null"/> for callbacks 1, 8, 9 and 12, which create no message, and once the message left with its deleted
    /// channel, ephemeral or not. The message keeps the fake's client: its methods act on the fake.
    /// </remarks>
    public RestMessage? Response { get; }

    /// <summary>Gets the followup messages that still exist, in their current state and in creation order.</summary>
    /// <remarks>
    /// Messages the bot sent with <c>SendFollowupMessageAsync</c>, ephemeral ones included. The first followup after a deferred message response
    /// completes <see cref="Response"/> instead of creating a message, as Discord does, so it is not listed here. A followup deleted, alone or
    /// with its channel, is no longer listed. Each message keeps the fake's client: its methods act on the fake.
    /// </remarks>
    public IReadOnlyList<RestMessage> Followups { get; }

    /// <summary>Gets the modal shown by the initial response, or <see langword="null"/>.</summary>
    public InteractionModal? Modal { get; }

    /// <summary>Gets the autocomplete choices of the initial response, or <see langword="null"/> when the response is not a callback 8.</summary>
    public IReadOnlyList<ApplicationCommandOptionChoice>? AutocompleteChoices { get; }

    /// <summary>Gets the refused initial response attempts, in the order the fake refused them.</summary>
    /// <remarks>
    /// Kept with the interaction for the life of the fake, whichever entry received the attempt, each one once. Through REST: every attempt
    /// on the callback route for this interaction ID that received an error, refusals of validation and <see cref="RestEffect"/>
    /// interceptions included; such an attempt is also in <see cref="DiscordRecording.Requests"/> and <see cref="Requests"/>, and is kept here
    /// before its journal entry is added. Inline: every refused inline body (an HTTP bot is never told). A second inline response, which throws
    /// <see cref="InvalidOperationException"/> locally, is not an attempt. Each attempt carries the elapsed time described by
    /// <see cref="RejectedInteractionCallback.Elapsed"/>, fixed when it was refused.
    /// </remarks>
    public IReadOnlyList<RejectedInteractionCallback> RejectedCallbacks { get; }

    /// <summary>Gets the REST requests attached to the interaction, in recording order, error responses included.</summary>
    /// <remarks>
    /// <para>
    /// The attempts of <see cref="DiscordRecording.Requests"/> that answered on a route of this interaction: the callback route for its ID
    /// (<c>POST /interactions/{interaction_id}/{interaction_token}/callback</c>, whatever the token), and the token routes of its token
    /// (<c>/webhooks/{application_id}/{interaction_token}</c>: followups, original response, messages), whatever the refusal (validation,
    /// interception, <c>50027</c>, <c>10015</c>…). The records are the instances of <see cref="DiscordRecording.Requests"/>: reference equality
    /// places one in the whole journal, and the assertions on a sequence of records apply.
    /// </para>
    /// <para>
    /// Not listed: an inline response of an HTTP interaction, which is not a REST request (see <see cref="RejectedCallbacks"/> and
    /// <see cref="InteractionCallbackSnapshot.Entry"/>); the requests of the channel routes on a message of the interaction; an attempt that got
    /// no response (canceled, local fault, unimplemented route) or that ended before its route was read (authentication).
    /// </para>
    /// </remarks>
    public IReadOnlyList<RecordedRestRequest> Requests { get; }

    /// <summary>Gets the status the bot's endpoint answered with, for an interaction delivered over HTTP; otherwise <see langword="null"/>.</summary>
    /// <remarks>
    /// Set by <see cref="InteractionRequest.PostAsync"/> and <see cref="FakeDiscordInteractions.PingAsync"/>, and <see langword="null"/> too when the
    /// request failed without an answer. An interaction executed with <see cref="InteractionTransport.Http"/> reaches no endpoint: it has none.
    /// </remarks>
    public HttpStatusCode? EndpointStatusCode { get; internal init; }
}

/// <summary>Describes the accepted initial response to an interaction.</summary>
public sealed class InteractionCallbackSnapshot
{
    internal InteractionCallbackSnapshot(
        InteractionCallbackType type,
        JsonElement? data,
        bool isDeferred,
        bool isEphemeral,
        InteractionCallbackEntry entry
    )
    {
        Type = type;
        Data = data;
        IsDeferred = isDeferred;
        IsEphemeral = isEphemeral;
        Entry = entry;
    }

    /// <summary>Gets the callback type.</summary>
    public InteractionCallbackType Type { get; }

    /// <summary>Gets the detached <c>data</c> object the bot sent, or <see langword="null"/> if none was sent.</summary>
    /// <remarks>For a multipart response, the <c>data</c> of its <c>payload_json</c>; the file bytes are not kept.</remarks>
    public JsonElement? Data { get; }

    /// <summary>Gets whether the response acknowledges now and completes later (<see cref="InteractionCallbackType.DeferredMessage"/> or <see cref="InteractionCallbackType.DeferredModifyMessage"/>).</summary>
    public bool IsDeferred { get; }

    /// <summary>Gets whether the response message is visible only to the invoking user.</summary>
    public bool IsEphemeral { get; }

    /// <summary>Gets the entry that received the response: the REST callback route, or the inline body of an HTTP interaction.</summary>
    /// <remarks>
    /// Independent of <see cref="InteractionExecutionOptions.Transport"/>: an interaction delivered as to an HTTP bot may still be answered
    /// through the REST callback route, and is then reported as <see cref="InteractionCallbackEntry.Rest"/>.
    /// </remarks>
    public InteractionCallbackEntry Entry { get; }
}

/// <summary>Describes an initial response attempt that was refused.</summary>
public sealed class RejectedInteractionCallback
{
    internal RejectedInteractionCallback(
        InteractionCallbackType? type,
        HttpStatusCode statusCode,
        int errorCode,
        InteractionCallbackEntry entry,
        TimeSpan elapsed
    )
    {
        Type = type;
        StatusCode = statusCode;
        ErrorCode = errorCode;
        Entry = entry;
        Elapsed = elapsed;
    }

    /// <summary>Gets the attempted callback type, or <see langword="null"/> if it could not be read.</summary>
    public InteractionCallbackType? Type { get; }

    /// <summary>Gets the HTTP status of the Discord error.</summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>Gets the Discord JSON error code, such as 40060, or zero if the error carries none (a 429, for example).</summary>
    public int ErrorCode { get; }

    /// <summary>Gets the entry that received the attempt.</summary>
    public InteractionCallbackEntry Entry { get; }

    /// <summary>
    /// Gets the time elapsed since the interaction was created: the value the refusing rule compared when the refusal depends on the state
    /// (such as the 3-second deadline); otherwise, for a refusal of validation or an interception, the fake's clock when the attempt was
    /// refused (the instant of its REST journal entry, or the one the inline entry read) minus the creation instant.
    /// </summary>
    /// <remarks>Fixed once the attempt is refused: taking another snapshot later, after the clock moved, gives the same value.</remarks>
    public TimeSpan Elapsed { get; }
}

/// <summary>Describes a modal shown to the user.</summary>
public sealed class InteractionModal
{
    internal InteractionModal(string customId, string title, JsonElement components)
    {
        CustomId = customId;
        Title = title;
        Components = components;
    }

    /// <summary>Gets the modal custom ID.</summary>
    public string CustomId { get; }

    /// <summary>Gets the modal title.</summary>
    public string Title { get; }

    /// <summary>
    /// Gets the detached JSON array of the modal components, as the bot sent it, except for the extensions in <c>file_types</c>, which are in
    /// lower case, as Discord normalizes them.
    /// </summary>
    public JsonElement Components { get; }
}
