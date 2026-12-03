using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>
/// Sends the tool's REST requests through a message invoker whose handler chain ends with <see cref="ProbeHttpHandler"/>.
/// The invoker is built by the single live-session factory; tests give it a stub handler.
/// </summary>
internal sealed class HandlerRestTransport(HttpMessageInvoker invoker) : IProbeRestTransport
{
    /// <inheritdoc />
    public async Task<ProbeRestResponse> SendAsync(ProbeRestRequest request, CancellationToken cancellationToken)
    {
        var query = request.Query.Count == 0
            ? string.Empty
            : "?" + string.Join('&', request.Query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        var outcome = new ProbeRequestOutcome();

        try
        {
            using var message = new HttpRequestMessage(request.Method, new Uri(ProbeHttpHandler.ApiBase + request.Path + query));
            message.Options.Set(ProbeHttpHandler.RequestKey, request);
            message.Options.Set(ProbeHttpHandler.OutcomeKey, outcome);
            foreach (var (name, value) in request.Headers)
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }

            if (request.Body is not null)
            {
                message.Content = new StringContent(request.Body, Encoding.UTF8, "application/json");
            }

            using var response = await invoker.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (ProbeGuardException refusal)
        {
            return ProbeRestResponse.Failed(RestFailure.Refused, refusal.Message);
        }
        catch (HttpRequestException exception)
        {
            return ProbeRestResponse.Failed(RestFailure.Network, $"network error: {exception.Message}", outcome.Attempts);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ProbeRestResponse.Failed(RestFailure.Network, "the request timed out", outcome.Attempts);
        }

        JsonNode? json = null;
        try
        {
            json = outcome.BodyText.Length == 0 ? null : JsonNode.Parse(outcome.BodyText);
        }
        catch (JsonException)
        {
            // Not JSON: the raw text stays available.
        }

        return new ProbeRestResponse(
            outcome.Status,
            outcome.Headers,
            outcome.BodyText,
            json,
            outcome.ElapsedMs,
            outcome.Attempts,
            outcome.RateLimitExhausted ? RestFailure.RateLimited : RestFailure.None,
            outcome.RateLimitExhausted ? $"still a 429 after {outcome.Attempts} attempts" : null,
            outcome.JournalSeq);
    }
}
