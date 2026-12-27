using System.Globalization;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>Sends the request of a step through NetCord's own method, with the response the transport got.</summary>
internal static class NetCordStep
{
    /// <summary>
    /// Calls the NetCord method of <paramref name="call"/>. <paramref name="declared"/> is the request of the step: the handler lets
    /// only that method and path out. <paramref name="outcome"/> is told what the method returned or threw (ADR 0015 section 2), and
    /// <paramref name="unread"/> when NetCord could not read a 2xx, which is a gap of the seam.
    /// </summary>
    public static async Task<ProbeRestResponse> SendAsync(
        IProbeNetCordRest netCord,
        IProbeRestTransport transport,
        NetCordCall call,
        ProbeRestRequest declared,
        RunState state,
        Redactor redactor,
        Action<string> outcome,
        Action<Exception> unread,
        CancellationToken cancellationToken
    )
    {
        var response = (InteractionResponseCall)call;
        if (!ulong.TryParse(state.Resolve(response.Interaction), NumberStyles.None, CultureInfo.InvariantCulture, out var interaction))
        {
            return ProbeRestResponse.Failed(RestFailure.Refused, "the captured interaction ID is not a number: nothing was sent");
        }

        var token = state.Resolve(response.Token, redactor);
        var handler = new NetCordRequestHandler(transport, declared);
        using var calls = netCord.Create(handler);
        string? returned = null;
        Exception? unreadable = null;
        try
        {
            var value = await calls
                .SendInteractionResponseAsync(interaction, token, Properties(response.Callback), response.WithResponse, cancellationToken)
                .ConfigureAwait(false);
            returned = value is null
                ? "returned null"
                : $"returned an InteractionCallbackResponse (resource message: {(value.Resource.Message is null ? "absent" : "present")})";
        }
        catch (Exception) when (handler.TransportFailure is not null)
        {
            // Rethrown below as the transport threw it: a failure of the tool is never a result of the step.
        }
        catch (ProbeGuardException refusal)
        {
            return ProbeRestResponse.Failed(RestFailure.Refused, refusal.Message);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or OperationCanceledException or ProbeAbortException))
        {
            if (handler.Response is null)
            {
                return ProbeRestResponse.Failed(RestFailure.Refused, $"NetCord failed before sending: {exception.GetType().Name}");
            }

            // Only the type: a message could quote the route, which carries the token.
            returned = $"threw {exception.GetType().Name}";

            // NetCord throws on a refusal of Discord, which is a result of the step; on a success it could not read, it is not.
            if (handler.Response is { Failure: RestFailure.None, Status: >= 200 and < 300 })
            {
                unreadable = exception;
            }
        }

        handler.TransportFailure?.Throw();

        // Written outside the try: a journal that fails here is not something NetCord threw.
        if (returned is not null)
        {
            outcome(returned);
        }

        if (unreadable is not null)
        {
            unread(unreadable);
        }

        return handler.Response ?? ProbeRestResponse.Failed(RestFailure.Refused, "NetCord sent no request");
    }

    private static InteractionCallbackProperties Properties(NetCordCallback callback) =>
        callback switch
        {
            DeferredCallback deferred => InteractionCallback.DeferredMessage(deferred.Flags),
            MessageCallback message => InteractionCallback.Message(
                new InteractionMessageProperties
                {
                    Content = message.Content,
                    Flags = message.Flags,
                    AllowedMentions = AllowedMentionsProperties.None,
                }
            ),
            _ => throw new ScenarioException("Unknown NetCord callback."),
        };
}
