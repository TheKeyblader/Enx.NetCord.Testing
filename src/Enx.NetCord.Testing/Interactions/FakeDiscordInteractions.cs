using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.Interactions.Http;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Rest.Routes.Interactions;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.JsonModels;
using NetCord.Rest;
using NetCord.Rest.JsonModels;
using Guild = NetCord.Gateway.Guild;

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

    // Canceled once by the fake's disposal: the pending waits then fail with ObjectDisposedException (ADR 0007, § 4), on a pool thread, never
    // inside DisposeAsync (WaitForSignalAsync resumes through an asynchronous relay, amendment 07C).
    private readonly CancellationTokenSource _disposal = new();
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
    /// <para>
    /// The channel gives the context: a guild channel sends <c>guild_id</c>, <c>guild</c> and <c>member</c>, a private channel (a DM with the
    /// bot, a DM between two users or a group DM) sends <c>user</c>. At execution the user must be a member of the guild (or a recipient of the
    /// private channel), and the channel one where messages can be sent. The application must be installed in the guild, with its bot
    /// (<c>guild.Member(discord.ApplicationId)</c>) or without it (<c>guild.InstallApplication()</c>), unless the request says the user installed
    /// the application (<see cref="InteractionRequest.WithUserInstall"/>): a guild where it is not installed, a group DM and a DM between two
    /// users (<see cref="DiscordSeed.DMChannelBetween"/>) require it.
    /// </para>
    /// <para>
    /// Where no application command is registered, any name and options are accepted (from a user who has the permissions below), and
    /// <c>data.id</c> is allocated at first use and then stays the same for the same name. Where some are registered, the request must match one the user sees: in a guild, one that neither
    /// its <c>default_member_permissions</c> nor the permissions set by <see cref="SeededGuild.SetCommandPermissions"/> hide from them (the owner
    /// and the administrators see every command) and, for an age-restricted command, in an age-restricted channel.
    /// </para>
    /// <para>
    /// Registered or not, a command in a guild where the application is installed needs the user to have <c>USE_APPLICATION_COMMANDS</c> and
    /// <c>SEND_MESSAGES</c> in the channel (<c>@everyone</c> has both by default; a member in timeout has neither): otherwise the execution throws an
    /// <see cref="InvalidOperationException"/> that names what is missing and the fix. Discord documents <c>SEND_MESSAGES</c> for user commands only;
    /// for slash and message commands it is an assumption, drawn from the answer of a Discord maintainer and not checked against Discord.
    /// </para>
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

    /// <summary>Describes a user command (<c>USER</c>, the Apps menu of a user) invoked on a target user.</summary>
    /// <remarks>
    /// The channel gives the context, as for <see cref="SlashCommand"/>, and is checked in the same way. The target is any user of the fake:
    /// <c>data.target_id</c> names it, <c>data.resolved.users</c> holds it and, when it is a member of the channel's guild,
    /// <c>data.resolved.members</c> holds its membership; NetCord reads it in <c>UserCommandInteraction.Data.TargetUser</c>. A command
    /// registered with this name and the type <c>USER</c> gives its ID to <c>data.id</c>; otherwise the ID is allocated at first use and stays
    /// the same for the same name. A user who cannot send messages in the channel cannot invoke a user command there (Discord answers "Permission
    /// Denied"). The fake applies this to an application only the user installed too, an assumption: other pages of Discord suggest that the
    /// command is then accepted, with an ephemeral response.
    /// </remarks>
    /// <param name="name">The command name: 1 to 32 characters, mixed case and spaces allowed.</param>
    /// <param name="user">The ID of the invoking user.</param>
    /// <param name="channel">The ID of the channel the command is invoked in.</param>
    /// <param name="targetUser">The ID of the user the command targets.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name is not a valid user command name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest UserCommand(string name, ulong user, ulong channel, ulong targetUser)
    {
        _fake.ThrowIfDisposed();
        return new UserCommandRequest(this, name, user, channel, targetUser);
    }

    /// <summary>Describes a message command (<c>MESSAGE</c>, the Apps menu of a message) invoked on a target message.</summary>
    /// <remarks>
    /// The channel is the target message's, checked as for <see cref="SlashCommand"/>; the message must be one of a channel (an ephemeral
    /// response is not). <c>data.target_id</c> names it and <c>data.resolved.messages</c> holds it as the message routes return it; NetCord
    /// reads it in <c>MessageCommandInteraction.Data.TargetMessage</c>. <c>data.id</c> as for <see cref="UserCommand"/>, with the type
    /// <c>MESSAGE</c>.
    /// </remarks>
    /// <param name="name">The command name: 1 to 32 characters, mixed case and spaces allowed.</param>
    /// <param name="user">The ID of the invoking user.</param>
    /// <param name="targetMessage">The ID of the message the command targets.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name is not a valid message command name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest MessageCommand(string name, ulong user, ulong targetMessage)
    {
        _fake.ThrowIfDisposed();
        return new MessageCommandRequest(this, name, user, targetMessage);
    }

    /// <summary>Describes a click on a button of a message.</summary>
    /// <remarks>
    /// <para>
    /// The message must be one the application sent: an interaction response or a followup, a message the bot sent through the channel routes,
    /// or a message seeded with the bot as its author; an ephemeral one only for the user it was shown to. Its channel gives the context, and
    /// the user must be a member of the guild (or a recipient of the private channel); unlike a command, a click needs neither
    /// <c>USE_APPLICATION_COMMANDS</c> nor <c>SEND_MESSAGES</c>. The payload carries the message in <c>message</c>; NetCord reads it in
    /// <c>ButtonInteraction.Message</c>, and the bot may update it (<c>InteractionCallback.ModifyMessage</c>,
    /// <c>InteractionCallback.DeferredModifyMessage</c>).
    /// </para>
    /// <para>
    /// The installations that authorize the click are the message's, whoever clicks: those of the interaction that created it, or the guild
    /// installation of its channel for any other message. The guild installation only counts while the application is installed in the guild (it
    /// ends when the bot leaves); the click is refused when none is left. <see cref="InteractionRequest.WithUserInstall"/> does not apply: call
    /// it on the request that created the message.
    /// </para>
    /// <para>
    /// The fake keeps the components of every message, whichever way it was written (a seeded message gets them from
    /// <see cref="SeededMessageOptions.Components"/>; without them it has none). The button is looked up by its custom ID at any depth (in an action row,
    /// or in a container or as the accessory of a section of a Components V2 message): it must exist, be a button and not be disabled. The
    /// payload's <c>data.id</c> is the <c>id</c> the message gives the button.
    /// </para>
    /// </remarks>
    /// <param name="customId">The custom ID of the button, 1 to 100 characters.</param>
    /// <param name="user">The ID of the user who clicks.</param>
    /// <param name="message">The ID of the message that holds the button.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest Button(string customId, ulong user, ulong message) =>
        Component(customId, MessageComponents.Button, user, message, [], []);

    /// <summary>Describes a choice in a string select of a message.</summary>
    /// <remarks>
    /// The message and the component are checked as for <see cref="Button"/>: the select menu must exist with this custom ID, be a string select
    /// and not be disabled; it must also offer each value, and the number of values must be within its <c>min_values</c> and <c>max_values</c>.
    /// NetCord reads the values in <c>StringMenuInteraction.Data.SelectedValues</c>.
    /// </remarks>
    /// <param name="customId">The custom ID of the select menu, 1 to 100 characters.</param>
    /// <param name="user">The ID of the user who chooses.</param>
    /// <param name="message">The ID of the message that holds the select menu.</param>
    /// <param name="values">The values of the chosen options, at most 25, without duplicates.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="values"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID or the values are invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest StringMenu(string customId, ulong user, ulong message, params string[] values) =>
        Component(customId, MessageComponents.StringSelect, user, message, InteractionArguments.ValidateValues(values, nameof(values)), []);

    /// <summary>Describes a choice of users in a user select of a message.</summary>
    /// <remarks>
    /// Checked as <see cref="StringMenu"/>; each user must exist in the fake and is resolved in <c>data.resolved.users</c> (and
    /// <c>members</c> in a guild). NetCord reads them in <c>UserMenuInteraction.Data.SelectedValues</c>.
    /// </remarks>
    /// <param name="customId">The custom ID of the select menu, 1 to 100 characters.</param>
    /// <param name="user">The ID of the user who chooses.</param>
    /// <param name="message">The ID of the message that holds the select menu.</param>
    /// <param name="users">The IDs of the chosen users, at most 25, without duplicates.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="users"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID or the IDs are invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest UserMenu(string customId, ulong user, ulong message, params ulong[] users) =>
        Component(customId, MessageComponents.UserSelect, user, message, [], InteractionArguments.ValidateIds(users, nameof(users)));

    /// <summary>Describes a choice of roles in a role select of a message.</summary>
    /// <remarks>Checked as <see cref="StringMenu"/>; each role must be a role of the message's guild, resolved in <c>data.resolved.roles</c>.</remarks>
    /// <param name="customId">The custom ID of the select menu, 1 to 100 characters.</param>
    /// <param name="user">The ID of the user who chooses.</param>
    /// <param name="message">The ID of the message that holds the select menu.</param>
    /// <param name="roles">The IDs of the chosen roles, at most 25, without duplicates.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="roles"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID or the IDs are invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest RoleMenu(string customId, ulong user, ulong message, params ulong[] roles) =>
        Component(customId, MessageComponents.RoleSelect, user, message, [], InteractionArguments.ValidateIds(roles, nameof(roles)));

    /// <summary>Describes a choice of users or roles in a mentionable select of a message.</summary>
    /// <remarks>Checked as <see cref="StringMenu"/>; each ID is resolved as a user of the fake, otherwise as a role of the message's guild.</remarks>
    /// <param name="customId">The custom ID of the select menu, 1 to 100 characters.</param>
    /// <param name="user">The ID of the user who chooses.</param>
    /// <param name="message">The ID of the message that holds the select menu.</param>
    /// <param name="mentionables">The IDs of the chosen users or roles, at most 25, without duplicates.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="mentionables"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID or the IDs are invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest MentionableMenu(string customId, ulong user, ulong message, params ulong[] mentionables) =>
        Component(
            customId,
            MessageComponents.MentionableSelect,
            user,
            message,
            [],
            InteractionArguments.ValidateIds(mentionables, nameof(mentionables))
        );

    /// <summary>Describes a choice of channels in a channel select of a message.</summary>
    /// <remarks>
    /// Checked as <see cref="StringMenu"/> (without options); each channel must be a channel of the message's guild (in a DM, the DM itself) and,
    /// when the select menu has <c>channel_types</c>, of one of them; resolved in <c>data.resolved.channels</c>.
    /// </remarks>
    /// <param name="customId">The custom ID of the select menu, 1 to 100 characters.</param>
    /// <param name="user">The ID of the user who chooses.</param>
    /// <param name="message">The ID of the message that holds the select menu.</param>
    /// <param name="channels">The IDs of the chosen channels, at most 25, without duplicates.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="channels"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID or the IDs are invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionRequest ChannelMenu(string customId, ulong user, ulong message, params ulong[] channels) =>
        Component(
            customId,
            MessageComponents.ChannelSelect,
            user,
            message,
            [],
            InteractionArguments.ValidateIds(channels, nameof(channels))
        );

    /// <summary>Describes the submission of a modal not tied to a displayed one, to test a modal handler alone.</summary>
    /// <remarks>
    /// The modal is the request's: its fields are those its <c>With…</c> methods fill, in order, each wrapped in a <c>Label</c>. The channel gives
    /// the context, checked as for <see cref="SlashCommand"/>, except that a submission needs neither <c>USE_APPLICATION_COMMANDS</c> nor
    /// <c>SEND_MESSAGES</c>. No message is sent: the bot cannot update one (callbacks 6 and 7 are refused with
    /// <c>10008</c>).
    /// </remarks>
    /// <param name="customId">The custom ID of the modal, 1 to 100 characters.</param>
    /// <param name="user">The ID of the user who submits.</param>
    /// <param name="channel">The ID of the channel the modal was opened in.</param>
    /// <returns>A request to fill and execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An ID is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public ModalSubmitRequest ModalSubmit(string customId, ulong user, ulong channel)
    {
        _fake.ThrowIfDisposed();
        return new ModalSubmitRequest(this, customId, user, channel);
    }

    /// <summary>Describes the submission of the modal a previous interaction showed (<c>InteractionCallback.Modal</c>).</summary>
    /// <remarks>
    /// The user who opened the modal submits it, in the same channel and with the same locale (unless <see cref="ModalSubmitRequest.WithLocale"/>
    /// says otherwise); the fields are the modal's, checked against the <c>With…</c> calls at execution. When a component opened the modal, its
    /// message is sent too, and the bot may update it. The modal may be submitted again, as a user does after a failed submission. The submission
    /// is authorized by the installations of the interaction that opened the modal; the guild one only counts while the application is installed in
    /// the guild (it ends when the bot leaves). The submission is refused when none is left, and
    /// <see cref="ModalSubmitRequest.WithUserInstall"/> does not apply.
    /// </remarks>
    /// <param name="opened">The result of the interaction that answered with the modal.</param>
    /// <returns>A request to fill and execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="opened"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="opened"/> shows no modal.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public ModalSubmitRequest ModalSubmit(InteractionResult opened)
    {
        _fake.ThrowIfDisposed();
        return new ModalSubmitRequest(this, opened);
    }

    private ComponentRequest Component(
        string customId,
        int componentType,
        ulong user,
        ulong message,
        ImmutableArray<string> strings,
        ImmutableArray<ulong> entities
    )
    {
        _fake.ThrowIfDisposed();
        return new ComponentRequest(this, customId, componentType, user, message, strings, entities);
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
        InteractionRequest request,
        Func<Interaction, Task> handler,
        InteractionExecutionOptions? options,
        CancellationToken cancellationToken
    )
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

        var interaction = Interaction.CreateFromJson(
            json,
            CachedGuild(transport, creation, client),
            CreateResponder(transport, client),
            client
        );

        // The handler is neither interrupted nor informed by the token: only the wait is abandoned (ADR 0007, § 4).
        var running = handler(interaction)
            ?? throw new InvalidOperationException(
                "The interaction handler returned a null task; return Task.CompletedTask when there is nothing to await."
            );
        await running.WaitAsync(cancellationToken).ConfigureAwait(false);
        return TakeResult(creation.Interaction.Id, client);
    }

    /// <summary>
    /// Runs the Gateway path (ADR 0009, § 11): one commit, which the pump of the Gateway turns into <c>INTERACTION_CREATE</c>, then the barrier,
    /// then the exceptions of the handlers (amendment 09D) or the snapshot. Everything that can fail without the interaction is checked before the
    /// commit. A failure of the barrier wins over an exception already kept.
    /// </summary>
    internal async Task<InteractionResult> DispatchAsync(InteractionRequest request, CancellationToken cancellationToken)
    {
        _fake.ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var client = OwnedClient();

        // An unknown target has no shard: Create reports it, more precisely than a missing session, and commits nothing.
        if (request.FindTargetChannel(_fake.State) is { } channel)
        {
            _fake.GatewayServer.EnsureInteractionReceiver(channel.GuildId);
        }

        // Not Materialize: the pump serializes the payload from the committed fact.
        var interactionId = request.Create(_fake.State, InteractionDelivery.Gateway).Interaction.Id;
        try
        {
            await _fake.Gateway.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException canceled) when (cancellationToken.IsCancellationRequested)
        {
            // The interaction exists and only its result would have told its ID.
            throw new OperationCanceledException(
                $"The interaction {interactionId} was dispatched, but the wait was canceled; discord.Interactions.GetResult({interactionId}) reads its outcome. {canceled.Message}",
                canceled,
                cancellationToken
            );
        }
        catch (InvalidOperationException unsettled) when (unsettled is not ObjectDisposedException)
        {
            // The Gateway does not settle or its pump stopped. ObjectDisposedException derives from it and stays as is: nothing can be read any more.
            throw new InvalidOperationException(
                $"The interaction {interactionId} was created, but the Gateway did not become idle; discord.Interactions.GetResult({interactionId}) reads its outcome. {unsettled.Message}",
                unsettled
            );
        }

        var result = TakeResult(interactionId, client, out _, out _, out var faults);
        ThrowHandlerFaults(interactionId, faults);
        return result;
    }

    /// <summary>Sends the signed PING Discord sends to verify an Interactions Endpoint URL; only PONG is an accepted response.</summary>
    /// <remarks>
    /// It is a check of the endpoint, not the gesture of a user: it names no user, channel or guild of the fake. NetCord.Hosting.AspNetCore answers
    /// it by itself. Any other callback type is refused, in <see cref="InteractionResult.RejectedCallbacks"/>. The request, the wait and the
    /// failures are those of <see cref="InteractionRequest.PostAsync"/>. The docs of Discord only show the <c>type</c> of this payload: its
    /// other fields are an assumption.
    /// </remarks>
    /// <example>
    /// <code>
    /// var pong = await discord.Interactions.PingAsync(http, "/interactions", cancellationToken: ct);
    /// Assert.Equal(InteractionCallbackType.Pong, pong.Callback!.Type);
    ///
    /// var options = new HttpInteractionOptions { Signature = HttpInteractionSignature.Invalid };
    /// var forged = await discord.Interactions.PingAsync(http, "/interactions", options, ct);
    /// Assert.Equal(HttpStatusCode.Unauthorized, forged.EndpointStatusCode);
    /// </code>
    /// </example>
    /// <param name="client">The client that reaches the bot; the fake neither configures nor disposes it.</param>
    /// <param name="requestUri">The URI of the interactions endpoint, relative to the base address of <paramref name="client"/> or absolute.</param>
    /// <param name="options">What the signature headers carry, or <see langword="null"/> for a valid signature.</param>
    /// <param name="cancellationToken">Abandons the request; pass the test's token, the fake has no timeout of its own.</param>
    /// <returns>The outcome of the interaction once the response is settled, with <see cref="InteractionResult.EndpointStatusCode"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> or <paramref name="requestUri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="requestUri"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The signature of <paramref name="options"/> is not a defined value.</exception>
    /// <exception cref="InvalidOperationException">
    /// The endpoint answered a validly signed request with a non-success status, or never answered while the bot waited on a token route.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake is disposed, or was disposed while waiting.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="Exception">The request failed: the exception of <paramref name="client"/> is rethrown unchanged.</exception>
    public Task<InteractionResult> PingAsync(
        HttpClient client,
        [StringSyntax(StringSyntaxAttribute.Uri)] string requestUri,
        HttpInteractionOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrEmpty(requestUri);
        return DeliverAsync(
            client,
            requestUri,
            options,
            () =>
            {
                var ping = _fake.State.CreatePingInteraction();
                return (ping.Id, InteractionWire.SerializePing(ping, _fake.ApplicationId));
            },
            cancellationToken
        );
    }

    /// <summary>Runs the HTTP path of ADR 0010, § 3, for a request.</summary>
    internal Task<InteractionResult> PostAsync(
        InteractionRequest request,
        HttpClient client,
        string requestUri,
        HttpInteractionOptions? options,
        CancellationToken cancellationToken
    ) =>
        DeliverAsync(
            client,
            requestUri,
            options,
            () =>
            {
                var (creation, payload) = Materialize(request, InteractionDelivery.Http);
                return (creation.Interaction.Id, payload);
            },
            cancellationToken
        );

    /// <summary>
    /// The path shared by <see cref="InteractionRequest.PostAsync"/> and <see cref="PingAsync"/>: everything that can fail without the interaction
    /// is checked before it is created, then its delivery is always settled (<see cref="HttpInteractionSender"/>).
    /// </summary>
    private async Task<InteractionResult> DeliverAsync(
        HttpClient client,
        string requestUri,
        HttpInteractionOptions? options,
        Func<(ulong InteractionId, byte[] Payload)> create,
        CancellationToken cancellationToken
    )
    {
        var signature = options?.Signature ?? HttpInteractionSignature.Valid;
        if (!Enum.IsDefined(signature))
        {
            throw new ArgumentOutOfRangeException(nameof(options), signature, "The interaction signature is not a defined value.");
        }

        _fake.ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var owned = OwnedClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        var (interactionId, payload) = create();
        try
        {
            await new HttpInteractionSender(_fake)
                .SendAsync(client, request, interactionId, payload, signature, _disposal.Token, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Whatever the disposal made the exchange fail with, such as the 10015 of a released request the endpoint did not handle. The
            // caller's own token comes first, as in WaitForAsync.
            _fake.ThrowIfDisposed();
            throw;
        }

        _fake.ThrowIfDisposed();
        return TakeResult(interactionId, owned);
    }

    /// <summary>
    /// Rethrows what the handlers of the connected clients threw while handling an interaction (ADR 0009, amendment 09D): nothing without any, the
    /// exception itself, with its stack trace, when there is one, otherwise all of them, by session then in the order they were kept.
    /// </summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <param name="faults">The exceptions kept with the interaction, in the order they were kept.</param>
    /// <exception cref="AggregateException">Several handlers threw.</exception>
    private static void ThrowHandlerFaults(ulong interactionId, ImmutableArray<InteractionHandlerFault> faults)
    {
        if (faults.IsEmpty)
        {
            return;
        }

        if (faults is [var single])
        {
            single.Exception.Throw();
        }

        // OrderBy is stable: the order of arrival decides within a session.
        throw new AggregateException(
            $"Several handlers threw while handling the interaction {interactionId}.",
            faults.OrderBy(fault => fault.SessionNumber).Select(fault => fault.Exception.SourceException)
        );
    }

    /// <summary>
    /// The inline entry of ADR 0007, § 3: the body an HTTP bot writes into its HTTP response becomes the initial response of the interaction,
    /// through the same reader and the same state mutation as the REST callback route. It knows neither authentication nor interception and
    /// writes nothing into <c>Recorded.Requests</c>; a refusal is never reported to the bot, only kept with the interaction for
    /// <see cref="InteractionResult.RejectedCallbacks"/> (ADR 0007, amendment 07B, § 5): by the state mutation for a rule of the state, by this
    /// entry, through <see cref="FakeDiscordState.RecordInteractionCallbackRefusal"/>, for a body the structural validation rejected.
    /// </summary>
    /// <param name="interactionId">The interaction the HTTP request delivered.</param>
    /// <param name="contentType">The media type of the body, such as <c>application/json</c> or <c>multipart/form-data</c>.</param>
    /// <param name="body">The body.</param>
    internal void RespondInline(ulong interactionId, string? contentType, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        _fake.ThrowIfDisposed();

        var request = new RestRequestBody(body, contentType);
        if (
            !InteractionCallbackValidators.TryRead(
                request,
                interactionId,
                token: null,
                InteractionCallbackEntry.Inline,
                out var input,
                out var error
            )
        )
        {
            // The status and code the REST route would have answered; the instant this entry refused, as the pipeline reads one for its journal.
            _fake.State.RecordInteractionCallbackRefusal(
                interactionId,
                InteractionCallbackPeek.PeekType(request),
                error.Status,
                error.Code,
                InteractionCallbackEntry.Inline,
                _fake.State.Clock.GetUtcNow()
            );
            return;
        }

        // A refusal of a rule of the state is kept by the mutation itself.
        _fake.State.RespondToInteraction(input);
    }

    /// <summary>Takes a detached snapshot of an interaction of this fake (ADR 0007, § 4, and amendment 07B, § 5).</summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <param name="client">The client the messages of the snapshot keep.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="InvalidOperationException">No interaction of this fake has this ID.</exception>
    internal InteractionResult TakeResult(ulong interactionId, RestClient client) => TakeResult(interactionId, client, out _, out _, out _);

    /// <summary>
    /// Takes a detached snapshot of an interaction of this fake, with the signals of its next observable change, each armed before the source
    /// it guards is read (amendment 07C): the journal's, then the journal, then the state's with the state, under the lock of the snapshot.
    /// </summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <param name="client">The client the messages of the snapshot keep.</param>
    /// <param name="changed">Completed by the next observable change of an interaction (see <see cref="FakeDiscordState.GetInteractionOutcome(ulong, out Task)"/>).</param>
    /// <param name="attached">Completed by the next REST attempt attached to an interaction (see <see cref="RestJournal.ArmAttachedSignal"/>).</param>
    /// <param name="faults">The exceptions of the handlers, read with the state; they are not part of the snapshot (ADR 0009, amendment 09D).</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="InvalidOperationException">No interaction of this fake has this ID.</exception>
    private InteractionResult TakeResult(
        ulong interactionId,
        RestClient client,
        out Task changed,
        out Task attached,
        out ImmutableArray<InteractionHandlerFault> faults
    )
    {
        // The journal first (ADR 0007, amendment 07B, § 5): a request it shows has already left its effect in the state read next. Its signal is
        // armed before it is read (amendment 07C), so an attempt added after the read wakes the wait.
        attached = _fake.Journal.ArmAttachedSignal();
        var requests = _fake.Recorded.AttachedTo(interactionId);

        // Then every other member in the state in one step; the refusals too, never in the journal or on the clock (amendment 07B, § 5).
        var outcome = _fake.State.GetInteractionOutcome(interactionId, out changed)
            ?? throw new InvalidOperationException($"No interaction of this fake has the ID {interactionId}.");
        faults = outcome.HandlerFaults;

        var callback = outcome.Callback is { } accepted
            ? new InteractionCallbackSnapshot(
                (InteractionCallbackType)accepted.Type,
                accepted.Data,
                accepted.IsDeferred,
                accepted.IsEphemeral,
                accepted.Entry
            )
            : null;
        var response = outcome.Response is { } message ? ToRestMessage(message, client) : null;
        var followups = Array.AsReadOnly(outcome.Followups.Select(followup => ToRestMessage(followup, client)).ToArray());
        var modal = outcome.Modal is { } shown ? new InteractionModal(shown.CustomId, shown.Title, shown.Components) : null;
        IReadOnlyList<ApplicationCommandOptionChoice>? choices = outcome.Choices is { } values
            ? Array.AsReadOnly(values.Select(ToChoice).ToArray())
            : null;
        var rejected = Array.AsReadOnly(outcome.RefusedAttempts.Select(ToRejected).ToArray());
        return new InteractionResult(interactionId, callback, response, followups, modal, choices, rejected, requests)
        {
            EndpointStatusCode = outcome.EndpointStatusCode,
        };
    }

    /// <summary>Returns a fresh detached snapshot of an interaction created by this fake.</summary>
    /// <remarks>
    /// The REST requests attached to the interaction are read in the journal first; then, in the fake's state in one step: the accepted initial
    /// response, the original response and the followups in their current state, the modal, the choices and the refused initial responses. The
    /// messages keep a client owned by the fake: their methods act on the fake. Reading is not passive: in a guild, the threads whose auto-archive
    /// delay has elapsed are archived first, as by any operation there.
    /// </remarks>
    /// <param name="interactionId">The ID of an interaction this fake created, such as <see cref="InteractionResult.InteractionId"/>.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="InvalidOperationException">No interaction of this fake has this ID.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionResult GetResult(ulong interactionId)
    {
        _fake.ThrowIfDisposed();
        return TakeResult(interactionId, OwnedClient());
    }

    /// <summary>Completes when the condition holds; it is reevaluated after each observable change of the interaction.</summary>
    /// <remarks>
    /// <para>
    /// The condition is evaluated on a first snapshot (see <see cref="GetResult"/>), then again after every change that can alter one: an
    /// initial response accepted or refused, a message of the interaction created, edited, deleted or reacted to (through its token or through
    /// the channel routes: edit, delete (bulk deletes included), pin), the thread started from such a message changed, joined, left or deleted, or
    /// its messages created or deleted, the deletion of its channel, the status of the HTTP endpoint (see
    /// <see cref="InteractionResult.EndpointStatusCode"/>), and a REST request attached to it (see <see cref="InteractionResult.Requests"/>), even
    /// one that changes nothing else, such as a refused followup. A change of another interaction may wake the wait once more for nothing. No
    /// change is missed: each signal is armed before the source it guards is read for the snapshot it follows. The condition runs outside any lock
    /// of the fake, never on the thread of the change, of the fake's disposal or of the cancellation.
    /// </para>
    /// <para>
    /// An exception thrown by a handler of a connected client while it handles this interaction (see <see cref="InteractionRequest.DispatchAsync"/>)
    /// wakes the wait too, and is rethrown unchanged. It is checked before the condition, at each evaluation: a wait that starts after the handler
    /// threw fails at once, even when the condition holds. Work a handler starts without awaiting it is not seen. <see cref="GetResult"/> never
    /// throws such an exception; one that nothing waits for only goes to the client's logger.
    /// </para>
    /// <para>
    /// No timer guards the wait: pass the test's token. A bot that never answers keeps the wait pending until the token is canceled or the
    /// fake disposed.
    /// </para>
    /// </remarks>
    /// <param name="interactionId">The ID of an interaction this fake created.</param>
    /// <param name="condition">The condition on a snapshot.</param>
    /// <param name="cancellationToken">Abandons the wait; nothing else is interrupted.</param>
    /// <returns>The first snapshot that satisfies the condition.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="condition"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No interaction of this fake has this ID.</exception>
    /// <exception cref="ObjectDisposedException">The fake is disposed, or was disposed while waiting.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="Exception">
    /// A handler of a connected client threw while handling this interaction, before or during the wait; checked before the condition. Its exception
    /// is rethrown unchanged (an <see cref="AggregateException"/> when several did).
    /// </exception>
    public Task<InteractionResult> WaitForAsync(
        ulong interactionId,
        Func<InteractionResult, bool> condition,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(condition);
        _fake.ThrowIfDisposed();
        if (!_fake.State.HasInteraction(interactionId))
        {
            throw new InvalidOperationException($"No interaction of this fake has the ID {interactionId}.");
        }

        return WaitCoreAsync(interactionId, condition, cancellationToken);
    }

    // Two sources, two signals (amendment 07C): the journal's, armed before the journal is read, and the state's, armed under the lock of the
    // snapshot it follows (GetInteractionOutcome); both completed with RunContinuationsAsynchronously. A change committed, or an attached attempt
    // recorded, between the snapshot and the wait completes an armed signal, and no waiter ever runs under the lock of the change or of the
    // journal. Every resumption is forced onto the thread pool, so neither a change, nor the fake's disposal, nor the test's cancellation runs it.
    // The journal's signal is never completed by the disposal: the linked token _disposal abandons the wait.
    private async Task<InteractionResult> WaitCoreAsync(
        ulong interactionId,
        Func<InteractionResult, bool> condition,
        CancellationToken cancellationToken
    )
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposal.Token);
        var client = OwnedClient();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _fake.ThrowIfDisposed();
            var result = TakeResult(interactionId, client, out var changed, out var attached, out var faults);

            // Before the condition: a wait for what a handler would have done must not outlive its failure (ADR 0009, amendment 09D).
            ThrowHandlerFaults(interactionId, faults);
            if (condition(result))
            {
                return result;
            }

            try
            {
                await WaitForSignalAsync(changed, attached, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The relay was canceled through the linked token: report the caller's own token, as OperationCanceledException.CancellationToken.
                throw new OperationCanceledException(cancellationToken);
            }
            catch (OperationCanceledException) when (_disposal.IsCancellationRequested)
            {
                throw new ObjectDisposedException(RestPipelineContext.DisposedObjectName);
            }
        }
    }

    /// <summary>
    /// Waits for one of the signals or the cancellation, then resumes on the thread pool, never on the thread that completed a signal or canceled
    /// the token (amendment 07C). <c>CancellationTokenSource.Cancel</c> runs its callbacks synchronously, and neither the task of
    /// <c>Task.WaitAsync</c> nor <c>ConfigureAwaitOptions.ForceYielding</c> (which only yields on a task already completed) prevents the rest of
    /// the wait, and the test code awaiting it, from running inside the fake's disposal or the test's <c>Cancel()</c>. A relay with
    /// <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/> does.
    /// </summary>
    /// <param name="changed">The signal of the state, armed with the last snapshot.</param>
    /// <param name="attached">The signal of the journal, armed with the last snapshot.</param>
    /// <param name="cancellationToken">The test's token linked with the fake's disposal.</param>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    private static async Task WaitForSignalAsync(Task changed, Task attached, CancellationToken cancellationToken)
    {
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Detaches both continuations from their signals, whichever way the wait ends: canceled with the caller's token (the test's
        // cancellation or the fake's disposal), and canceled here once the wait resumed, so the signal that did not fire keeps no continuation
        // of this round (a signal can stay silent for long: the journal's while the state wakes the wait, and the other way round). Canceling a
        // continuation's token removes it from its antecedent and runs none of this wait's code.
        using var detach = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using (cancellationToken.UnsafeRegister(static relay => ((TaskCompletionSource)relay!).TrySetResult(), resumed))
        {
            Relay(changed, resumed, detach.Token);
            Relay(attached, resumed, detach.Token);
            await resumed.Task.ConfigureAwait(false);
        }

        // On the pool, after the relay resumed: the continuation still attached is removed; the one that ran is already done.
        detach.Cancel();
        cancellationToken.ThrowIfCancellationRequested();

        static void Relay(Task signal, TaskCompletionSource resumed, CancellationToken cancellationToken) =>
            _ = signal.ContinueWith(
                static (_, relay) => ((TaskCompletionSource)relay!).TrySetResult(),
                resumed,
                cancellationToken,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
    }

    // A refusal of a rule of the state is read through the table that built the REST answer: the result says what the bot was answered.
    private static RejectedInteractionCallback ToRejected(InteractionCallbackRefusalRecord refusal)
    {
        var (status, code) = refusal.Reason is { } reason ? InteractionCallbackRefusals.StatusOf(reason) : (refusal.Status, refusal.Code);
        return new RejectedInteractionCallback((InteractionCallbackType?)refusal.Type, status, code, refusal.Entry, refusal.Elapsed);
    }

    private RestMessage ToRestMessage(State.MessageSnapshot message, RestClient client)
    {
        // The JSON the fake would answer, read back by NetCord: no mirror of NetCord's message model (ADR 0007, § 4).
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            MessageWire.ToResponse(message, _fake.State.FindUser),
            FakeDiscordJsonContext.Default.MessageResponse
        );
        var json = JsonSerializer.Deserialize(bytes, JsonMessageInfo)
            ?? throw new InvalidOperationException("NetCord read no message from the fake's payload.");
        return new RestMessage(json, client);
    }

    private static ApplicationCommandOptionChoice ToChoice(AutocompleteChoiceValue choice) =>
        new(
            new JsonApplicationCommandOptionChoice
            {
                Name = choice.Name,
                NameLocalizations = choice.NameLocalizations,
                Value = choice.Value,
            }
        );

    /// <summary>
    /// Releases the bot's requests held by an HTTP delivery, fails the pending waits with <see cref="ObjectDisposedException"/> and disposes the
    /// client the fake lent to interactions; called once by <see cref="FakeDiscord.DisposeAsync"/>, after the fake is marked disposed.
    /// </summary>
    internal void Close()
    {
        RestClient? client;
        lock (_clientGate)
        {
            _closed = true;
            client = _client;
            _client = null;
        }

        _fake.State.CloseInteractionDeliveries();

        // The source is never disposed: a wait still linking to it after the disposal must see it canceled, not throw on a disposed source.
        _disposal.Cancel();
        client?.Dispose();
    }

    /// <summary>
    /// The guild NetCord exposes in <c>Interaction.Guild</c> (M2-10). Gateway: the guild of the interaction as the bot's cache holds it after its
    /// <c>GUILD_CREATE</c>, read in the state at execution (<see cref="InteractionGuildCache"/>). HTTP: <see langword="null"/>, as NetCord.Rest's
    /// <c>HttpInteractionFactory</c> (<c>IInteraction.CreateFromJson</c>, without a cache). A DM has no guild.
    /// </summary>
    private Guild? CachedGuild(InteractionTransport transport, InteractionCreation creation, RestClient client) =>
        transport == InteractionTransport.Gateway
        && creation.Interaction.GuildId is { } guildId
        && _fake.State.ProjectInteractionGuild(guildId) is { } projection
            ? InteractionGuildCache.Create(projection, client)
            : null;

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
    private Func<
        IInteraction,
        InteractionCallbackProperties,
        bool,
        RestRequestProperties?,
        CancellationToken,
        Task<InteractionCallbackResponse?>
    > CreateResponder(InteractionTransport transport, RestClient client)
    {
        if (transport == InteractionTransport.Gateway)
        {
            return (interaction, callback, withResponse, properties, cancellationToken) =>
                client.SendInteractionResponseAsync(
                    interaction.Id,
                    interaction.Token,
                    callback,
                    withResponse,
                    properties,
                    cancellationToken
                );
        }

        var responded = 0;
        return async (interaction, callback, _, _, cancellationToken) =>
        {
            ArgumentNullException.ThrowIfNull(interaction);
            ArgumentNullException.ThrowIfNull(callback);
            if (Interlocked.Exchange(ref responded, 1) != 0)
            {
                throw new InvalidOperationException(
                    "The initial response of an HTTP interaction has already been written to the HTTP response; it can be sent only once."
                );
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
