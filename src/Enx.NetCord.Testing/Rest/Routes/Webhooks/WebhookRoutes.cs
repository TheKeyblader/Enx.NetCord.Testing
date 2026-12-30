using System.Globalization;
using System.Net;
using Enx.NetCord.Testing.Rest.Routes.Interactions;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Webhooks;

/// <summary>
/// The handlers of the token-scoped webhook routes that carry a message: the original response of an interaction (<c>GET</c>,
/// <c>PATCH</c>, <c>DELETE …/messages/@original</c>), the followups and the execution of an incoming webhook
/// (<c>POST /webhooks/{webhook_id}/{webhook_token}</c>) and the messages of either (<c>GET</c>, <c>PATCH</c>,
/// <c>DELETE …/messages/{message_id}</c>).
/// </summary>
/// <remarks>
/// One handler per key (ADR 0007): when <c>webhook_id</c> is the application ID, the token is an interaction token (M2-03; amendment 07B,
/// § 4); otherwise it names an incoming webhook (M4-REST-02). The routes are token-scoped (ADR 0004, amendment 04B): the handlers resolve
/// nothing through <c>GuildAccess</c>, pass no <see cref="StateCaller"/>, accept the anonymous caller and do not check the bot's membership.
/// The rules that depend on the state are applied by the state operations, in order: webhook, token (<c>50027</c>), then for an interaction
/// the initial response (<c>10015</c>), then channel (<c>10003</c>) or message (<c>10008</c>).
/// </remarks>
internal static class WebhookRoutes
{
    private const string ExecuteKey = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string OriginalTemplate = "/webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string MessageTemplate = "/webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        Bind(ExecuteKey, Execute, WebhookValidators.ValidateExecute),
        Bind("GET " + OriginalTemplate, GetMessage, WebhookValidators.ValidateMessageRoute),
        Bind("PATCH " + OriginalTemplate, EditMessage, WebhookValidators.ValidateEdit),
        Bind("DELETE " + OriginalTemplate, DeleteMessage, WebhookValidators.ValidateMessageRoute),
        Bind("GET " + MessageTemplate, GetMessage, WebhookValidators.ValidateMessageRoute),
        Bind("PATCH " + MessageTemplate, EditMessage, WebhookValidators.ValidateEdit),
        Bind("DELETE " + MessageTemplate, DeleteMessage, WebhookValidators.ValidateMessageRoute),
    ];

    /// <summary>
    /// Binds a token route: its attempts are attached to their interaction, and one that comes while the HTTP response of the bot is still on
    /// its way waits for it (ADR 0010, § 3).
    /// </summary>
    /// <param name="key">The operation key, also the name of a held request in the diagnostics.</param>
    /// <param name="handler">The handler.</param>
    /// <param name="validator">The structural validator: a malformed request is refused before it could be held.</param>
    /// <returns>The binding.</returns>
    private static RouteBinding Bind(string key, Func<FakeRestRequest, RestResult> handler, RestRequestValidator validator) =>
        new(
            key,
            (request, cancellationToken) =>
                TryReadWebhookId(request, out var webhookId)
                && request.State.HoldInteractionTokenRequest(webhookId, request.RouteParameters["webhook_token"], key) is { } released
                    ? HandleOnceReleasedAsync(released, request, handler, cancellationToken)
                    : ValueTask.FromResult(handler(request)),
            validator,
            InteractionAttacher: AttachToInteraction
        );

    // Outside any lock. Canceling the request of the bot ends its wait. The handler then judges everything again, with a clock read again: a
    // delivery settled without a response gives the ordinary 10015.
    private static async ValueTask<RestResult> HandleOnceReleasedAsync(
        Task released,
        FakeRestRequest request,
        Func<FakeRestRequest, RestResult> handler,
        CancellationToken cancellationToken
    )
    {
        await released.WaitAsync(cancellationToken).ConfigureAwait(false);
        return handler(request);
    }

    // Every answered attempt that names an interaction token of this fake belongs to its interaction (M2-03B; ADR 0007, § 4), refusals included
    // (validation, 50027 for an expired token, 10015 before the initial response, 10008…). Read from the raw route parameters: the attacher runs
    // even when the validator refused the body, and the journal entry masks the token afterwards.
    private static ulong? AttachToInteraction(FakeRestRequest request) =>
        TryReadWebhookId(request, out var webhookId)
            ? request.State.FindWebhookRouteInteraction(webhookId, request.RouteParameters["webhook_token"])
            : null;

    private static bool TryReadWebhookId(FakeRestRequest request, out ulong webhookId) =>
        ulong.TryParse(request.RouteParameters["webhook_id"], NumberStyles.None, CultureInfo.InvariantCulture, out webhookId);

    // A followup: "wait is always true" (receiving-and-responding.mdx:477), so the message is returned whatever the query says. An incoming
    // webhook returns it only when asked to (or with a file), otherwise 204.
    private static RestResult Execute(FakeRestRequest request)
    {
        var payload = request.GetPayload<WebhookMessageRequest>();
        if (payload.Execution is { } execution)
        {
            var sent = request.State.ExecuteWebhook(payload.Route.WebhookId, payload.Route.Token, execution.Input);
            return !sent.TryGetValue(out var message) ? DiscordError.FromStateFailure(sent.Failure)
                : execution.Wait ? ToMessage(request, message)
                : RestResult.NoContent();
        }

        var outcome = request.State.CreateInteractionFollowup(payload.Route.WebhookId, payload.Route.Token, payload.Message);
        return ToMessageResult(request, outcome);
    }

    private static RestResult GetMessage(FakeRestRequest request)
    {
        var route = request.GetPayload<WebhookRoute>();
        return request.State.IsApplicationWebhook(route.WebhookId)
            ? ToMessageResult(request, request.State.GetInteractionWebhookMessage(route.WebhookId, route.Token, route.MessageId))
            : ToMessageResult(request, request.State.GetWebhookMessage(route.WebhookId, route.Token, route.MessageId, route.ThreadId));
    }

    private static RestResult EditMessage(FakeRestRequest request)
    {
        var payload = request.GetPayload<WebhookMessageRequest>();
        var route = payload.Route;
        return request.State.IsApplicationWebhook(route.WebhookId)
            ? ToMessageResult(
                request,
                request.State.EditInteractionWebhookMessage(route.WebhookId, route.Token, route.MessageId, payload.Message)
            )
            : ToMessageResult(
                request,
                request.State.EditWebhookMessage(route.WebhookId, route.Token, route.MessageId, route.ThreadId, payload.Message)
            );
    }

    private static RestResult DeleteMessage(FakeRestRequest request)
    {
        var route = request.GetPayload<WebhookRoute>();
        if (!request.State.IsApplicationWebhook(route.WebhookId))
        {
            var deleted = request.State.DeleteWebhookMessage(route.WebhookId, route.Token, route.MessageId, route.ThreadId);
            return deleted.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(deleted.Failure);
        }

        var outcome = request.State.DeleteInteractionWebhookMessage(route.WebhookId, route.Token, route.MessageId);
        return outcome.Refusal is { } refusal ? ToError(refusal) : RestResult.NoContent();
    }

    private static RestResult ToMessageResult(FakeRestRequest request, StateResult<MessageSnapshot> result) =>
        result.TryGetValue(out var message) ? ToMessage(request, message) : DiscordError.FromStateFailure(result.Failure);

    private static RestResult ToMessage(FakeRestRequest request, MessageSnapshot message) =>
        RestResult.Ok(MessageWire.ToRestResponse(message, request.State), FakeDiscordJsonContext.Default.MessageResponse);

    private static RestResult ToMessageResult(FakeRestRequest request, InteractionWebhookOutcome outcome)
    {
        if (outcome.Refusal is { } refusal)
        {
            return ToError(refusal, outcome.ComponentsRefusal, outcome.AttachmentIndex);
        }

        var message = outcome.Message ?? throw new InvalidOperationException("An accepted token route carries its message.");
        return ToMessage(request, message);
    }

    /// <summary>Gets the catalog error of a refusal of a token-scoped route (statuses and codes: see <c>docs/parity/errors.md</c>).</summary>
    /// <param name="refusal">The refusal.</param>
    /// <param name="components">What the state refused of the components, for <see cref="InteractionWebhookRefusal.InvalidComponents"/>.</param>
    /// <param name="attachmentIndex">The position of the unknown attachment, for <see cref="InteractionWebhookRefusal.UnknownAttachment"/>.</param>
    /// <returns>The error.</returns>
    internal static DiscordError ToError(
        InteractionWebhookRefusal refusal,
        ComponentsRefusal? components = null,
        int attachmentIndex = 0
    ) =>
        refusal switch
        {
            InteractionWebhookRefusal.UnknownAttachment => DiscordError.AttachmentNotFound(attachmentIndex),
            InteractionWebhookRefusal.UnknownWebhook or InteractionWebhookRefusal.NotAcknowledged => DiscordError.UnknownWebhook(),
            InteractionWebhookRefusal.InvalidToken => DiscordError.InvalidWebhookToken(),
            InteractionWebhookRefusal.UnknownChannel => DiscordError.UnknownChannel(),
            InteractionWebhookRefusal.FollowupLimitReached => DiscordError.FollowupLimitReached(),
            InteractionWebhookRefusal.UnknownMessage => DiscordError.UnknownMessage(),
            InteractionWebhookRefusal.ThreadArchived => DiscordError.ThreadArchived(),
            InteractionWebhookRefusal.CannotEditPollMessage => DiscordError.CannotEditPollMessage(),
            InteractionWebhookRefusal.EphemeralPoll => DiscordError.EphemeralPoll(),
            InteractionWebhookRefusal.EmptyMessage => DiscordError.EmptyMessage(),
            InteractionWebhookRefusal.InvalidComponents => DiscordError.InvalidMessageComponents(
                components ?? throw new ArgumentNullException(nameof(components), "An InvalidComponents refusal carries its detail.")
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown refusal."),
        };
}
