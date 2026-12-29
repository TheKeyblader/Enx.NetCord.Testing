using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Enx.NetCord.Testing.Interactions.Http;

/// <summary>
/// Delivers an interaction to the HTTP endpoint of the bot (ADR 0010, § 3), a request signed as Discord signs it: the shared path of
/// <see cref="InteractionRequest.PostAsync"/> and <see cref="FakeDiscordInteractions.PingAsync"/>, once their arguments are checked.
/// </summary>
/// <param name="fake">The fake.</param>
internal sealed class HttpInteractionSender(FakeDiscord fake)
{
    private const string SignatureHeader = "X-Signature-Ed25519";
    private const string TimestampHeader = "X-Signature-Timestamp";

    /// <summary>The <c>User-Agent</c> of the requests of Discord (hypothesis, UR-220).</summary>
    private const string UserAgent = "Discord-Interactions/1.0 (+https://discord.com)";

    /// <summary>
    /// Sends the interaction and settles its delivery, whatever happens: the endpoint's status is kept with the interaction, and the body of a
    /// 2xx answer to a valid signature goes to the inline entry.
    /// </summary>
    /// <param name="client">The client of the test, which reaches the bot.</param>
    /// <param name="request">The request, with its method and URI only.</param>
    /// <param name="interactionId">The interaction, created with <see cref="State.InteractionDelivery.Http"/>.</param>
    /// <param name="payload">The bytes of the interaction.</param>
    /// <param name="signature">What the signature headers carry.</param>
    /// <param name="disposal">Canceled by the disposal of the fake: it ends the exchange, and the caller reports it.</param>
    /// <param name="cancellationToken">The token of the test.</param>
    /// <exception cref="InvalidOperationException">
    /// The endpoint refused a validly signed interaction, or never answered while the bot waited on a token route.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    internal async Task SendAsync(
        HttpClient client,
        HttpRequestMessage request,
        ulong interactionId,
        byte[] payload,
        HttpInteractionSignature signature,
        CancellationToken disposal,
        CancellationToken cancellationToken
    )
    {
        HttpStatusCode status;
        try
        {
            Write(request, payload, signature);
            (status, var contentType, var body) = await ExchangeOrExplainAsync().ConfigureAwait(false);
            fake.State.RecordInteractionEndpointStatus(interactionId, status);
            if (body.Length > 0)
            {
                fake.Interactions.RespondInline(interactionId, contentType, body);
            }
        }
        finally
        {
            // Without effect when the failure of the request already settled it.
            fake.State.SettleInteractionDelivery(interactionId);
        }

        if (signature == HttpInteractionSignature.Valid && (int)status is < 200 or > 299)
        {
            throw new InvalidOperationException(
                $"The interactions endpoint answered {(int)status} to the validly signed interaction {interactionId}."
                    + (
                        status == HttpStatusCode.Unauthorized
                            ? " The host does not verify signatures with the public key of this fake: call AddFakeDiscord(discord), or give the bot discord.PublicKey."
                            : string.Empty
                    )
            );
        }

        // A failure is reported as it is, unless the bot waited on a token route: it is then most likely the reason of the failure.
        async Task<(HttpStatusCode Status, string? ContentType, byte[] Body)> ExchangeOrExplainAsync()
        {
            try
            {
                return await ExchangeAsync(client, request, signature, disposal, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                var held = fake.State.SettleInteractionDelivery(interactionId);
                if (!held.IsEmpty)
                {
                    ThrowUnanswered(interactionId, held, failure, cancellationToken);
                }

                throw;
            }
        }
    }

    /// <summary>
    /// Sends the request and reads the response of the bot, without waiting for the end of the request when the handler goes on after it
    /// (<see cref="InteractionResponseBody"/>). The body is only read, and returned, for a 2xx answer to a valid signature.
    /// </summary>
    private static async Task<(HttpStatusCode Status, string? ContentType, byte[] Body)> ExchangeAsync(
        HttpClient client,
        HttpRequestMessage request,
        HttpInteractionSignature signature,
        CancellationToken disposal,
        CancellationToken cancellationToken
    )
    {
        // The timeout of the client of the test, for the whole exchange: HttpClient only applies it to the headers here.
        using var abandon = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        abandon.CancelAfter(client.Timeout);

        // Through the pool: neither the application (RequestAborted) nor the test awaiting the exchange runs inside the disposal of the fake.
        using var relay = disposal.UnsafeRegister(static source => _ = ((CancellationTokenSource)source!).CancelAsync(), abandon);
        var sending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, abandon.Token);
        try
        {
            // The wait ends with the token by itself: TestServer only reports a cancellation to the application (RequestAborted) and goes on
            // waiting for its first write, which a handler waiting on a held route never makes.
            var response = await sending.WaitAsync(abandon.Token).ConfigureAwait(false);
            var stream = await response.Content.ReadAsStreamAsync(abandon.Token).ConfigureAwait(false);
            byte[] body =
                signature == HttpInteractionSignature.Valid && response.IsSuccessStatusCode
                    ? await InteractionResponseBody.ReadAsync(stream, response.Content.Headers, abandon.Token).ConfigureAwait(false)
                    : [];
            var answer = (response.StatusCode, response.Content.Headers.ContentType?.MediaType, body);
            _ = DrainAsync(response, stream);
            return answer;
        }
        catch (Exception failure)
        {
            // As HttpClient does when a response fails: the server sees the request aborted.
            _ = DisposeLateAsync(sending);
            ThrowIfAbandoned(failure);
            throw;
        }

        void ThrowIfAbandoned(Exception failure)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(failure.Message, failure, cancellationToken);
            }

            if (abandon.IsCancellationRequested && !disposal.IsCancellationRequested)
            {
                var message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"The response was not complete within the HttpClient.Timeout of {client.Timeout.TotalSeconds} seconds."
                );
                throw new TaskCanceledException(message, new TimeoutException(message, failure));
            }
        }
    }

    /// <summary>
    /// Releases the response of an exchange that failed, at once when it is already there, and observes the failure of a request without one.
    /// </summary>
    private static async Task DisposeLateAsync(Task<HttpResponseMessage> sending)
    {
        try
        {
            (await sending.ConfigureAwait(false)).Dispose();
        }
        catch (Exception)
        {
            // Already reported when the request itself failed; the abandonment is the outcome otherwise.
        }
    }

    /// <summary>
    /// Releases the response at the end of the request, which the test does not wait for. Disposing it earlier would cancel
    /// <c>HttpContext.RequestAborted</c> under a handler that goes on, which a client that has its whole response never does.
    /// </summary>
    private static async Task DrainAsync(HttpResponseMessage response, Stream stream)
    {
        using (response)
        {
            try
            {
                await stream.CopyToAsync(Stream.Null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The application failed once its response was read: as in production, only its own log knows. A failure right after the
                // response is a race: TestServer aborts the stream, so the exchange fails with it when it comes before the end of the read.
            }
        }
    }

    private void Write(HttpRequestMessage request, byte[] payload, HttpInteractionSignature signature)
    {
        request.Content = new ByteArrayContent(payload);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Content.Headers.ContentLength = payload.Length;
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (signature == HttpInteractionSignature.Missing)
        {
            return;
        }

        var timestamp = fake.State.Clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var key = signature == HttpInteractionSignature.Invalid ? InteractionSigningKey.ForeignTo(fake.ApplicationId) : fake.SigningKey;
        request.Headers.TryAddWithoutValidation(SignatureHeader, key.Sign(timestamp, payload));
        request.Headers.TryAddWithoutValidation(TimestampHeader, timestamp);
    }

    [DoesNotReturn]
    private static void ThrowUnanswered(
        ulong interactionId,
        ImmutableArray<string> held,
        Exception failure,
        CancellationToken cancellationToken
    )
    {
        var message =
            $"The interactions endpoint did not answer the interaction {interactionId}, and {held.Length} request(s) of the bot waited for its "
            + $"inline response during the delivery: {string.Join(", ", held)}. The handler called a token route before responding, or before "
            + "completing its response; Discord answers 404 10015 Unknown Webhook there. "
            + $"discord.Interactions.GetResult({interactionId}) reads the outcome.";
        throw failure is OperationCanceledException && cancellationToken.IsCancellationRequested
            ? new OperationCanceledException(message, failure, cancellationToken)
            : new InvalidOperationException(message, failure);
    }
}
