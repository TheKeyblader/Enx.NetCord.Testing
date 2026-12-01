using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.JsonModels;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Creates user interactions against one fake and reads their outcome.</summary>
/// <remarks>
/// A request describes the gesture of a user with IDs of the fake (the action, the user, the place, then the chosen values). On
/// execution the interaction becomes a resource of the fake's state, with its own ID and token, and the fake serializes it once,
/// as Discord sends it; the bot code receives the object NetCord reads from these bytes.
/// </remarks>
public sealed class FakeDiscordInteractions
{
    private readonly FakeDiscord _fake;
    private readonly Lock _clientGate = new();
    private RestClient? _client;
    private bool _closed;

    internal FakeDiscordInteractions(FakeDiscord fake)
    {
        _fake = fake;
    }

    /// <summary>Gets NetCord's metadata for the interaction object, the type <c>Interaction.CreateFromJson</c> takes (ADR 0006).</summary>
    private static JsonTypeInfo<JsonInteraction> JsonInteractionInfo { get; } =
        (JsonTypeInfo<JsonInteraction>)Discord.SerializerOptions.GetTypeInfo(typeof(JsonInteraction));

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
        return new InteractionResult(creation.Interaction.Id);
    }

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
    /// The fake does not capture the inline body yet: the entry that turns it into the initial response of the interaction comes with
    /// the capture of the callbacks (ADR 0007, § 3). Until then the Gateway transport reaches a route the fake does not implement.
    /// </remarks>
    private static Func<IInteraction, InteractionCallbackProperties, bool, RestRequestProperties?, CancellationToken, Task<InteractionCallbackResponse?>> CreateResponder(
        InteractionTransport transport, RestClient client)
    {
        if (transport == InteractionTransport.Gateway)
        {
            return (interaction, callback, withResponse, properties, cancellationToken)
                => client.SendInteractionResponseAsync(interaction.Id, interaction.Token, callback, withResponse, properties, cancellationToken);
        }

        var responded = 0;
        return (_, callback, _, _, _) =>
        {
            ArgumentNullException.ThrowIfNull(callback);
            if (Interlocked.Exchange(ref responded, 1) != 0)
            {
                throw new InvalidOperationException(
                    "The initial response of an HTTP interaction has already been written to the HTTP response; it can be sent only once.");
            }

            using var body = callback.Serialize();
            return Task.FromResult<InteractionCallbackResponse?>(null);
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
