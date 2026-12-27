using System.Text;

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
        var query =
            request.Query.Count == 0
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

            if (request.Files.Count > 0)
            {
                message.Content = Multipart(request);
            }
            else if (request.Body is not null)
            {
                message.Content = new StringContent(request.Body, Encoding.UTF8, "application/json");
            }

            using var response = await invoker.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (ProbeGuardException refusal)
        {
            return ProbeRestResponse.Failed(RestFailure.Refused, refusal.Message);
        }
        catch (ProbeQuotaException quota)
        {
            return ProbeRestResponse.Failed(RestFailure.RateLimited, quota.Message, outcome.Attempts, outcome.Status);
        }
        catch (HttpRequestException exception)
        {
            return ProbeRestResponse.Failed(RestFailure.Network, $"network error: {exception.Message}", outcome.Attempts);
        }
        catch (TimeoutException timeout)
        {
            return ProbeRestResponse.Failed(RestFailure.Network, $"timeout: {timeout.Message}", outcome.Attempts);
        }

        return new ProbeRestResponse(
            outcome.Status,
            outcome.Headers,
            outcome.BodyText,
            ProbeRestResponse.ParseBody(outcome.BodyText),
            outcome.ElapsedMs,
            outcome.Attempts,
            outcome.RateLimitExhausted ? RestFailure.RateLimited : RestFailure.None,
            outcome.RateLimitExhausted ? outcome.RateLimitReason : null,
            outcome.JournalSeq
        );
    }

    // payload_json, then files[n]: the form Discord documents and NetCord sends.
    private static MultipartFormDataContent Multipart(ProbeRestRequest request)
    {
        var form = new MultipartFormDataContent();
        if (request.Body is not null)
        {
            form.Add(new StringContent(request.Body, Encoding.UTF8, "application/json"), "payload_json");
        }

        for (var i = 0; i < request.Files.Count; i++)
        {
            var file = request.Files[i];
            var part = new ByteArrayContent(file.Bytes());
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType);
            form.Add(part, $"files[{i}]", file.Name);
        }

        return form;
    }
}
