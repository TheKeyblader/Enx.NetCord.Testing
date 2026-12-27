using System.Globalization;
using System.Net;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Interactions;

/// <summary>The detached input of the callback route: the validated response and whether the caller asked for it back.</summary>
/// <param name="Input">The response, read by <see cref="InteractionCallbackValidators.TryRead"/>.</param>
/// <param name="WithResponse">The <c>with_response</c> query parameter.</param>
internal sealed record InteractionCallbackRequest(InteractionCallbackInput Input, bool WithResponse);

/// <summary>The handler of <c>POST /interactions/{interaction_id}/{interaction_token}/callback</c> (ADR 0007, § 3 and 5).</summary>
/// <remarks>
/// A token-scoped route (ADR 0004, amendment 04B): the interaction ID and token give the scope, so the handler resolves nothing through
/// <c>GuildAccess</c>, passes no <see cref="StateCaller"/> and does not check the bot's membership. The route does not require a bot
/// <c>Authorization</c> header (the inventory lists it as <c>Bot</c> or anonymous). The structural reader is the one the inline entry of
/// an HTTP interaction uses; the rules that depend on the state (<c>10062</c>, <c>40060</c>, the allowed callback types) are applied by
/// <see cref="FakeDiscordState.RespondToInteraction"/>. The answer is <c>204</c>, or <c>200</c> with an <c>InteractionCallbackResponse</c>
/// when <c>with_response</c> is true; its <c>resource</c> exists only for the callbacks 4, 7 and 12, as in the spec.
/// </remarks>
internal static class InteractionRoutes
{
    /// <summary>The <c>LOADING</c> message flag (<c>1 &lt;&lt; 7</c>, <c>message.mdx</c>).</summary>
    private const int LoadingFlag = 1 << 7;

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "POST /interactions/{interaction_id}/{interaction_token}/callback",
            CreateResponse,
            ValidateCreateResponse,
            RecordRefusal,
            interactionAttacher: AttachToInteraction
        ),
    ];

    // Every answered attempt on the route for an interaction of this fake belongs to it (M2-03B; ADR 0007, § 4), keyed by the ID alone as the
    // refusals are: a callback with a wrong token is refused with 10062 and kept in RejectedCallbacks, so it is in Requests too.
    private static ulong? AttachToInteraction(FakeRestRequest request) =>
        ulong.TryParse(request.RouteParameters["interaction_id"], NumberStyles.None, CultureInfo.InvariantCulture, out var interactionId)
            ? request.State.FindCallbackRouteInteraction(interactionId)
            : null;

    // An attempt the pipeline refused before the handler (structural validation, interception) is kept with its interaction, as the state keeps
    // the refusals of its own rules (ADR 0007, amendment 07B, § 5). The route accepts the anonymous caller, so authentication never refuses here.
    // The type is read with indulgence from the body as sent; an interaction this fake never created keeps nothing.
    private static void RecordRefusal(FakeRestRequest request, HttpStatusCode status, int code, DateTimeOffset at)
    {
        if (
            !ulong.TryParse(
                request.RouteParameters["interaction_id"],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var interactionId
            )
        )
        {
            return;
        }

        request.State.RecordInteractionCallbackRefusal(
            interactionId,
            InteractionCallbackPeek.PeekType(request.Body),
            status,
            code,
            InteractionCallbackEntry.Rest,
            at
        );
    }

    private static RestValidation ValidateCreateResponse(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var interactionId = FormValidation.ReadRouteSnowflake(request, "interaction_id", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        var withResponse = FormValidation.ReadQueryBoolean(request, "with_response", errors) ?? false;
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        return InteractionCallbackValidators.TryRead(
            request.Body,
            interactionId,
            request.RouteParameters["interaction_token"],
            InteractionCallbackEntry.Rest,
            out var input,
            out var error
        )
            ? RestValidation.Valid(new InteractionCallbackRequest(input, withResponse))
            : error;
    }

    private static RestResult CreateResponse(FakeRestRequest request)
    {
        var payload = request.GetPayload<InteractionCallbackRequest>();
        var outcome = request.State.RespondToInteraction(payload.Input);
        if (outcome.Refusal is { } refusal)
        {
            return InteractionCallbackRefusals.ToError(refusal, outcome.AllowedTypes, outcome.ComponentsRefusal, outcome.AttachmentIndex);
        }

        if (!payload.WithResponse)
        {
            return RestResult.NoContent();
        }

        var interaction = outcome.Interaction ?? throw new InvalidOperationException("An accepted callback names its interaction.");
        var callback = outcome.Callback ?? throw new InvalidOperationException("An accepted callback carries its value.");
        // The loading state is the LOADING flag (128) of the stored message: set by a 5, never by a 6, which leaves the component's message as is.
        var loading = outcome.Message is { } current && (current.Flags & LoadingFlag) != 0;
        var body = new InteractionCallbackResponseBody
        {
            Interaction = new InteractionCallbackInteractionResponse
            {
                Id = interaction.Id.ToString(CultureInfo.InvariantCulture),
                Type = interaction.Type,
                ActivityInstanceId = outcome.ActivityInstanceId,
                ResponseMessageId = outcome.ResponseMessageId?.ToString(CultureInfo.InvariantCulture),
                ResponseMessageLoading = outcome.ResponseMessageId is null ? null : loading,
                ResponseMessageEphemeral = outcome.ResponseMessageId is null ? null : callback.IsEphemeral,
            },
            Resource = ResourceOf(request, payload.Input.Type, outcome),
        };
        return RestResult.Json(HttpStatusCode.OK, body, FakeDiscordJsonContext.Default.InteractionCallbackResponseBody);
    }

    private static InteractionCallbackResourceResponse? ResourceOf(FakeRestRequest request, int type, InteractionCallbackOutcome outcome) =>
        type switch
        {
            InteractionCallbackKind.ChannelMessageWithSource or InteractionCallbackKind.UpdateMessage when outcome.Message is { } message =>
                new InteractionCallbackResourceResponse { Type = type, Message = MessageWire.ToRestResponse(message, request.State) },
            InteractionCallbackKind.LaunchActivity when outcome.ActivityInstanceId is { } id => new InteractionCallbackResourceResponse
            {
                Type = type,
                ActivityInstance = new ActivityInstanceResponse { Id = id },
            },
            _ => null,
        };
}
