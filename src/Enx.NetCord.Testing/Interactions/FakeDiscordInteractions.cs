using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Rest.Routes.Interactions;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.JsonModels;
using NetCord.Rest;
using NetCord.Rest.JsonModels;

namespace Enx.NetCord.Testing;

/// <summary>Creates user interactions against one fake and reads their outcome.</summary>
/// <remarks>
/// A request describes the gesture of a user with IDs of the fake (the action, the user, the place, then the chosen values). On
/// execution the interaction becomes a resource of the fake's state, with its own ID and token, and the fake serializes it once,
/// as Discord sends it; the bot code receives the object NetCord reads from these bytes.
/// </remarks>
public sealed class FakeDiscordInteractions
{
    /// <summary>The template of the REST callback route, as the journal records it.</summary>
    private const string CallbackTemplate = "/interactions/{interaction_id}/{interaction_token}/callback";

    private readonly FakeDiscord _fake;
    private readonly Lock _clientGate = new();
    private readonly Lock _inlineGate = new();

    // Refused inline bodies (an observation, ADR 0007, § 6), with the journal length when they were refused, to order them among the REST attempts.
    private readonly List<(ulong InteractionId, int Position, long Sequence, RejectedInteractionCallback Value)> _inlineRejections = [];

    // The elapsed time of a refused REST attempt the state did not decide (validation, interception), read when first observed.
    private readonly ConditionalWeakTable<RestAttempt, StrongBox<TimeSpan>> _observedElapsed = [];
    private RestClient? _client;
    private bool _closed;

    internal FakeDiscordInteractions(FakeDiscord fake)
    {
        _fake = fake;
    }

    /// <summary>Gets NetCord's metadata for the interaction object, the type <c>Interaction.CreateFromJson</c> takes (ADR 0006).</summary>
    private static JsonTypeInfo<JsonInteraction> JsonInteractionInfo { get; } =
        (JsonTypeInfo<JsonInteraction>)Discord.SerializerOptions.GetTypeInfo(typeof(JsonInteraction));

    /// <summary>Gets NetCord's metadata for the message object, which <see cref="RestMessage"/> is built from (ADR 0007, § 4).</summary>
    private static JsonTypeInfo<JsonMessage> JsonMessageInfo { get; } =
        (JsonTypeInfo<JsonMessage>)Discord.SerializerOptions.GetTypeInfo(typeof(JsonMessage));

    /// <summary>Describes a slash command; separate command, group and subcommand names with one space.</summary>
    /// <remarks>
    /// The channel gives the context: a guild channel sends <c>guild_id</c>, <c>guild</c> and <c>member</c>, a DM with the bot sends
    /// <c>user</c>. At execution the user must be a member of the guild (or the DM's recipient), the bot a member of the guild, and the
    /// channel one where messages can be sent. Until application commands are registered in the fake, every command is accepted as
    /// is, and its <c>data.id</c> is allocated at first use and then stays the same for the same name.
    /// </remarks>
    /// <param name="name">The command name, or <c>"command subcommand"</c>, or <c>"command group subcommand"</c>.</param>
    /// <param name="user">The ID of the invoking user.</param>
    /// <param name="channel">The ID of the channel the command is invoked in.</param>
    /// <returns>A request to complete with options and execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A name is not a valid Discord command name, or an ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public SlashCommandRequest SlashCommand(string name, ulong user, ulong channel)
    {
        _fake.ThrowIfDisposed();
        return new SlashCommandRequest(this, name, user, channel);
    }

    /// <summary>Creates the interaction of a request in the state and serializes its payload (the bytes of the three delivery paths).</summary>
    /// <param name="request">The request.</param>
    /// <param name="delivery">How the interaction reaches the bot.</param>
    /// <returns>The creation and the UTF-8 JSON payload.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the state; nothing was created.</exception>
    internal (InteractionCreation Creation, byte[] Payload) Materialize(InteractionRequest request, InteractionDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ReferenceEquals(request.Owner, this))
        {
            throw new ArgumentException("The request belongs to another fake.", nameof(request));
        }

        _fake.ThrowIfDisposed();
        var creation = request.Create(_fake.State, delivery);
        return (creation, InteractionWire.Serialize(creation, _fake.ApplicationId));
    }

    /// <summary>Runs the direct path of ADR 0007: materialize, read back with NetCord, run the handler.</summary>
    internal async Task<InteractionResult> ExecuteAsync(
        InteractionRequest request, Func<Interaction, Task> handler, InteractionExecutionOptions? options, CancellationToken cancellationToken)
    {
        var transport = options?.Transport ?? InteractionTransport.Gateway;
        if (!Enum.IsDefined(transport))
        {
            throw new ArgumentOutOfRangeException(nameof(options), transport, "The interaction transport is not a defined value.");
        }

        _fake.ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var client = options?.Client ?? OwnedClient();
        var (creation, payload) = Materialize(request, InteractionDelivery.Direct);
        var json = JsonSerializer.Deserialize(payload, JsonInteractionInfo)
            ?? throw new InvalidOperationException("NetCord read no interaction from the fake's payload.");

        var interaction = Interaction.CreateFromJson(json, guild: null, CreateResponder(transport, client), client);

        // The handler is neither interrupted nor informed by the token: only the wait is abandoned (ADR 0007, § 4).
        var running = handler(interaction)
            ?? throw new InvalidOperationException("The interaction handler returned a null task; return Task.CompletedTask when there is nothing to await.");
        await running.WaitAsync(cancellationToken).ConfigureAwait(false);
        return TakeResult(creation.Interaction.Id, client);
    }

    /// <summary>
    /// The inline entry of ADR 0007, § 3: the body an HTTP bot writes into its HTTP response becomes the initial response of the interaction,
    /// through the same reader and the same state mutation as the REST callback route. It knows neither authentication nor interception and
    /// writes nothing into <c>Recorded.Requests</c>; a refusal is never reported to the bot, only kept for <see cref="InteractionResult.RejectedCallbacks"/>.
    /// </summary>
    /// <param name="interactionId">The interaction the HTTP request delivered.</param>
    /// <param name="contentType">The media type of the body, such as <c>application/json</c> or <c>multipart/form-data</c>.</param>
    /// <param name="body">The body.</param>
    internal void RespondInline(ulong interactionId, string? contentType, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        _fake.ThrowIfDisposed();

        var position = _fake.Journal.Snapshot().Count;
        if (!InteractionCallbackValidators.TryRead(
            new RestRequestBody(body, contentType), interactionId, token: null, InteractionCallbackEntry.Inline, attemptKey: null, out var input, out var error))
        {
            var created = _fake.State.FindInteraction(interactionId)?.CreatedAt;
            var elapsed = created is { } at ? _fake.State.Clock.GetUtcNow() - at : TimeSpan.Zero;
            var type = InteractionCallbackValidators.PeekType(ReadCallbackJson(body, contentType));
            RecordInline(interactionId, position, new RejectedInteractionCallback(
                (InteractionCallbackType?)type, error.Status, error.Code, InteractionCallbackEntry.Inline, elapsed));
            return;
        }

        var outcome = _fake.State.RespondToInteraction(input);
        if (outcome.Refusal is { } refusal)
        {
            var (status, code) = InteractionCallbackRefusals.StatusOf(refusal);
            RecordInline(interactionId, position, new RejectedInteractionCallback(
                (InteractionCallbackType)input.Type, status, code, InteractionCallbackEntry.Inline, outcome.Elapsed));
        }
    }

    /// <summary>Takes a detached snapshot of an interaction of this fake (ADR 0007, § 4).</summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <param name="client">The client the messages of the snapshot keep.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="InvalidOperationException">No interaction of this fake has this ID.</exception>
    internal InteractionResult TakeResult(ulong interactionId, RestClient client)
    {
        var outcome = _fake.State.GetInteractionOutcome(interactionId)
            ?? throw new InvalidOperationException($"No interaction of this fake has the ID {interactionId}.");

        var callback = outcome.Callback is { } accepted
            ? new InteractionCallbackSnapshot((InteractionCallbackType)accepted.Type, accepted.Data, accepted.IsDeferred, accepted.IsEphemeral, accepted.Entry)
            : null;
        var response = outcome.Response is { } message ? ToRestMessage(message, client) : null;
        var modal = outcome.Modal is { } shown ? new InteractionModal(shown.CustomId, shown.Title, shown.Components) : null;
        IReadOnlyList<ApplicationCommandOptionChoice>? choices = outcome.Choices is { } values
            ? Array.AsReadOnly(values.Select(ToChoice).ToArray())
            : null;
        return new InteractionResult(interactionId, callback, response, modal, choices, CollectRejections(outcome));
    }

    /// <summary>
    /// Merges the refused attempts of both entries in the order they happened: the REST attempts on the callback route for this interaction
    /// ID that received an error (journal order), and the refused inline bodies, placed after the REST attempts recorded before them.
    /// </summary>
    private ReadOnlyCollection<RejectedInteractionCallback> CollectRejections(InteractionOutcomeSnapshot outcome)
    {
        var id = outcome.Interaction.Id.ToString(CultureInfo.InvariantCulture);
        var ordered = new List<(int Position, int Kind, long Sequence, RejectedInteractionCallback Value)>();
        var journal = _fake.Journal.Snapshot();
        for (var index = 0; index < journal.Count; index++)
        {
            var attempt = journal[index];
            if (attempt.StatusCode is not { } status
                || (int)status < 400
                || attempt.Method != "POST"
                || attempt.RouteTemplate != CallbackTemplate
                || !attempt.RouteParameters.TryGetValue("interaction_id", out var routeId)
                || routeId != id)
            {
                continue;
            }

            var recorded = RecordedRestRequest.From(attempt);
            var type = InteractionCallbackValidators.PeekType(recorded.RequestBody);
            var code = recorded.ResponseBody is { ValueKind: JsonValueKind.Object } error
                && error.TryGetProperty("code", out var codeElement)
                && codeElement.TryGetInt32(out var value)
                    ? value
                    : 0;

            // A refusal of the state carries the elapsed time its rule compared; any other is timed when first observed.
            var decided = outcome.Refusals.FirstOrDefault(r => r.AttemptKey is not null && ReferenceEquals(r.AttemptKey, attempt.RequestBody));
            var elapsed = decided?.Elapsed
                ?? _observedElapsed.GetValue(attempt, _ => new StrongBox<TimeSpan>(_fake.State.Clock.GetUtcNow() - outcome.Interaction.CreatedAt)).Value;
            ordered.Add((index, 1, 0, new RejectedInteractionCallback((InteractionCallbackType?)type, status, code, InteractionCallbackEntry.Rest, elapsed)));
        }

        lock (_inlineGate)
        {
            foreach (var (interactionId, position, sequence, rejected) in _inlineRejections)
            {
                if (interactionId == outcome.Interaction.Id)
                {
                    ordered.Add((position, 0, sequence, rejected));
                }
            }
        }

        return ordered.OrderBy(item => item.Position).ThenBy(item => item.Kind).ThenBy(item => item.Sequence).Select(item => item.Value).ToList().AsReadOnly();
    }

    private void RecordInline(ulong interactionId, int position, RejectedInteractionCallback rejected)
    {
        lock (_inlineGate)
        {
            _inlineRejections.Add((interactionId, position, _inlineRejections.Count, rejected));
        }
    }

    // The JSON of a body, or the payload_json of a multipart one, read leniently to name the type of a refused attempt.
    private static JsonElement? ReadCallbackJson(byte[] body, string? contentType)
    {
        ReadOnlyMemory<byte> json = body;
        if (string.Equals(contentType, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            json = default;
            if (RestMultipart.TryParse(body, lenient: true, out var parts))
            {
                json = parts.FirstOrDefault(part => part.Name == RestMultipart.PayloadJsonName)?.Content ?? default;
            }
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private RestMessage ToRestMessage(State.MessageSnapshot message, RestClient client)
    {
        // The JSON the fake would answer, read back by NetCord: no mirror of NetCord's message model (ADR 0007, § 4).
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            MessageWire.ToResponse(message, _fake.State.FindUser), FakeDiscordJsonContext.Default.MessageResponse);
        var json = JsonSerializer.Deserialize(bytes, JsonMessageInfo)
            ?? throw new InvalidOperationException("NetCord read no message from the fake's payload.");
        return new RestMessage(json, client);
    }

    private static ApplicationCommandOptionChoice ToChoice(AutocompleteChoiceValue choice)
        => new(new JsonApplicationCommandOptionChoice
        {
            Name = choice.Name,
            NameLocalizations = choice.NameLocalizations,
            Value = choice.Value,
        });

    /// <summary>Disposes the client the fake lent to interactions; called once by <see cref="FakeDiscord.DisposeAsync"/>.</summary>
    internal void Close()
    {
        RestClient? client;
        lock (_clientGate)
        {
            _closed = true;
            client = _client;
            _client = null;
        }

        client?.Dispose();
    }

    /// <summary>
    /// Builds the response delegate of a transport. Gateway: <c>RestClient.SendInteractionResponseAsync</c>, as NetCord's Gateway
    /// overload of <c>Interaction.CreateFromJson</c> does. HTTP: as NetCord.Hosting.AspNetCore, the callback is serialized for the body of
    /// the HTTP response, the delegate returns <see langword="null"/> even when a response is requested and never raises a REST
    /// error, and a second response throws <see cref="InvalidOperationException"/> (the response has started).
    /// </summary>
    /// <remarks>
    /// The HTTP body goes to <see cref="RespondInline"/>: the same reader and the same mutation as the REST callback route. A refused inline
    /// response is not reported to the bot (Discord does not tell an HTTP bot); it is kept for <see cref="InteractionResult.RejectedCallbacks"/>.
    /// </remarks>
    private Func<IInteraction, InteractionCallbackProperties, bool, RestRequestProperties?, CancellationToken, Task<InteractionCallbackResponse?>> CreateResponder(
        InteractionTransport transport, RestClient client)
    {
        if (transport == InteractionTransport.Gateway)
        {
            return (interaction, callback, withResponse, properties, cancellationToken)
                => client.SendInteractionResponseAsync(interaction.Id, interaction.Token, callback, withResponse, properties, cancellationToken);
        }

        var responded = 0;
        return async (interaction, callback, _, _, cancellationToken) =>
        {
            ArgumentNullException.ThrowIfNull(interaction);
            ArgumentNullException.ThrowIfNull(callback);
            if (Interlocked.Exchange(ref responded, 1) != 0)
            {
                throw new InvalidOperationException(
                    "The initial response of an HTTP interaction has already been written to the HTTP response; it can be sent only once.");
            }

            using var body = callback.Serialize();
            var bytes = await body.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            RespondInline(interaction.Id, body.Headers.ContentType?.MediaType, bytes);
            return null;
        };
    }

    private RestClient OwnedClient()
    {
        lock (_clientGate)
        {
            // Closed only by the fake's disposal: report it as the fake's.
            _fake.ThrowIfDisposed();
            ObjectDisposedException.ThrowIf(_closed, this);
            return _client ??= _fake.CreateRestClient();
        }
    }
}
