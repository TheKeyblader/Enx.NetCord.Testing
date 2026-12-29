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
        CancellationToken cancellationToken
    )
    {
        HttpStatusCode status;
        try
        {
            Write(request, payload, signature);
            using var response = await SendOrExplainAsync().ConfigureAwait(false);
            status = response.StatusCode;
            fake.State.RecordInteractionEndpointStatus(interactionId, status);
            if (signature == HttpInteractionSignature.Valid && response.IsSuccessStatusCode)
            {
                // Already received whole; the token no longer has a say in a response the bot has given.
                var body = await response.Content.ReadAsByteArrayAsync(CancellationToken.None).ConfigureAwait(false);
                if (body.Length > 0)
                {
                    fake.Interactions.RespondInline(interactionId, response.Content.Headers.ContentType?.MediaType, body);
                }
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
        async Task<HttpResponseMessage> SendOrExplainAsync()
        {
            try
            {
                return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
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
