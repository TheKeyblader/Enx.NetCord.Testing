namespace Enx.NetCord.Testing.Rest.Routes.Pins;

/// <summary>The validated query of <c>GET /channels/{channel_id}/messages/pins</c>.</summary>
/// <param name="Before">The exclusive upper bound on the pin time, or <see langword="null"/>.</param>
/// <param name="Limit">The number of pins, 1 to 50 (default 50).</param>
internal sealed record PinWindow(DateTimeOffset? Before, int Limit);

/// <summary>The validated route and query of <c>GET /channels/{channel_id}/messages/pins</c>.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="Before">The exclusive upper bound on the pin time, or <see langword="null"/>.</param>
/// <param name="Limit">The number of pins, 1 to 50 (default 50).</param>
internal sealed record PinListQuery(ulong ChannelId, DateTimeOffset? Before, int Limit);

/// <summary>The validated route of a request on one pinned message.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
internal sealed record PinRoute(ulong ChannelId, ulong MessageId);

/// <summary>
/// Structural validators of the pin routes (ADR 0005, step 3): no state is read. The routes declare a scope, so the pipeline has parsed
/// their IDs and query and resolved their channel before these run (amendments 05C and 05I).
/// </summary>
internal static class PinValidators
{
    internal const int DefaultLimit = 50;
    internal const int MaxLimit = 50;

    /// <summary>Assembles the route of <c>PUT</c> and <c>DELETE …/messages/pins/{message_id}</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="PinRoute"/> payload.</returns>
    public static RestValidation ValidatePinRoute(FakeRestRequest request)
        => RestValidation.Valid(new PinRoute(request.Scope.Id, request.GetRouteId("message_id")));

    /// <summary>Assembles the request of <c>GET …/messages/pins</c> from its channel and the query <see cref="ReadWindow"/> parsed.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="PinListQuery"/> payload.</returns>
    public static RestValidation ValidateList(FakeRestRequest request)
    {
        var window = request.GetQueryPayload<PinWindow>();
        return RestValidation.Valid(new PinListQuery(request.Scope.Id, window.Before, window.Limit));
    }

    /// <summary>Reads the query (<c>before</c>, <c>limit</c>) of <c>GET …/messages/pins</c>, judged before the channel.</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>A <see cref="PinWindow"/>.</returns>
    public static object ReadWindow(FakeRestRequest request, FormErrors errors)
    {
        var before = ReadQueryTimestamp(request, "before", errors);
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        return new PinWindow(before, limit ?? DefaultLimit);
    }

    // An ISO 8601 date-time. NetCord writes the bound with the "s" format (no offset): it is read as UTC. The error code is a hypothesis.
    private static DateTimeOffset? ReadQueryTimestamp(FakeRestRequest request, string name, FormErrors errors)
    {
        if (request.GetQuery(name) is not { } raw)
        {
            return null;
        }

        return FormValidation.TryReadDateTime(raw, name, errors, out var value) ? value : null;
    }
}
