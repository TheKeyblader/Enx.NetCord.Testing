using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using NetCord;

namespace Enx.NetCord.Testing.State;

// Creation of interactions (ADR 0007, § 1, 2 and 6; ADR 0004, amendments 04B, § 4, and 04L, § 3). The only caller is the test: the
// operation takes no StateCaller, checks the application's installation itself and reports every mismatch with the state as an
// InvalidOperationException, before anything is allocated or committed.
internal sealed partial class FakeDiscordState
{
    /// <summary>The <c>type</c> of a <c>CHAT_INPUT</c> command.</summary>
    private const int ChatInputCommandType = 1;

    /// <summary>The <c>type</c> of a <c>USER</c> command.</summary>
    private const int UserCommandType = 2;

    /// <summary>The <c>type</c> of a <c>MESSAGE</c> command.</summary>
    private const int MessageCommandType = 3;

    /// <summary>The maximum number of options of a command or subcommand (<c>application-commands.mdx</c>).</summary>
    private const int MaxOptions = 25;

    /// <summary>The time a bot has to send the initial response (<c>receiving-and-responding.mdx:351</c>); compared, never waited for.</summary>
    internal static readonly TimeSpan InitialResponseDeadline = TimeSpan.FromSeconds(3);

    private const int EphemeralFlag = 1 << 6;
    private const int LoadingFlag = 1 << 7;

    // The flags a callback message may set (receiving-and-responding.mdx:299): SUPPRESS_EMBEDS, EPHEMERAL, SUPPRESS_NOTIFICATIONS,
    // IS_VOICE_MESSAGE, IS_COMPONENTS_V2. The others are dropped, as for a channel message.
    private const int CallbackMessageFlags = (1 << 2) | (1 << 6) | (1 << 12) | (1 << 13) | (1 << 15);

    /// <summary>What the invoking user needs for a public response of an application that is not installed in the guild (M2-13E, M2-11C).</summary>
    private const ulong PublicExternalResponsePermissions = (ulong)(
        Permissions.UseExternalApplications | Permissions.SendMessages | Permissions.UseApplicationCommands
    );

    private readonly Dictionary<ulong, InteractionEntity> _interactions = [];

    // Ephemeral responses: real messages of the state, but unknown to the channel routes (ADR 0007, § 6), hence kept out of _messages.
    private readonly Dictionary<ulong, MessageEntity> _ephemeralMessages = [];
    private readonly Dictionary<string, ulong> _interactionIdsByToken = new(StringComparer.Ordinal);

    // The data.id of the commands used without a registered command: allocated at first use, then stable per (name, type) (ADR 0007, § 1).
    private readonly Dictionary<(string Name, int Type), ulong> _adHocCommandIds = [];

    // Replaced, then completed, by every observable change of an interaction (ADR 0007, amendment 07B, § 5, "WaitForAsync"), under the lock
    // of the change (amendment 07C). Continuations run asynchronously: completing it under the lock never runs a waiter under the lock.
    // Created only by NewInteractionObservation; Architecture/AsynchronousContinuationsTests checks the option on every TaskCompletionSource.
    private TaskCompletionSource _interactionsObserved = NewInteractionObservation();

    // Every message an interaction answered with or acts on: original responses (the component's message for 6 and 7) and followups. A fact
    // about one of them wakes the waiters (Publish). IDs are never reused, so a deleted message may stay here.
    private readonly HashSet<ulong> _interactionMessageIds = [];

    /// <summary>
    /// Creates a slash command interaction, or the autocompletion of one (<see cref="CreateSlashCommandInput.IsAutocomplete"/>), in one
    /// commit and publishes <see cref="InteractionCreated"/>. The request is checked against the state first: the channel exists, can hold
    /// messages and is a place where an installation of the application receives interactions (a guild where it is installed or the bot's DM; with
    /// <see cref="CreateSlashCommandInput.UserInstall"/>, any guild and any private channel too: ADR 0007, amendment 07D); the user exists, is not the bot
    /// and is a member of the guild, or a participant of the DM; each option names an entity of this context once. The invocation is then checked against the commands visible in the channel
    /// (M2-11, <see cref="ResolveInvokedCommandUnderLock"/>): a known name gives its <c>id</c> to <c>data.id</c> and its definition checks the
    /// subcommand path and the options; an unknown name is refused while any command is visible. Without a visible command the command is ad
    /// hoc: its <c>data.id</c> is allocated at first use and stays the same for the life of the fake, an autocompletion sharing the ID of its
    /// command.
    /// </summary>
    /// <param name="input">The invocation.</param>
    /// <returns>Everything the payload is projected from.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the state, or the generator violates its contract; nothing is committed.</exception>
    internal InteractionCreation CreateSlashCommandInteraction(CreateSlashCommandInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.CommandName);
        ArgumentNullException.ThrowIfNull(input.Locale);

        lock (_gate)
        {
            var botId = InteractionBotIdUnderLock();
            var (channel, guild, place) = ResolveInteractionChannelUnderLock(input.ChannelId, input.UserInstall ? input.UserId : null);
            var (user, member) = ResolveInvokerUnderLock(input.UserId, botId, channel, guild);
            ValidateOptionNames(input.Options);
            if (input.IsAutocomplete && input.Options.Count(option => option.Focused) != 1)
            {
                throw new InvalidOperationException("An autocompletion has exactly one focused option.");
            }

            var registered = ResolveInvokedCommandUnderLock(
                ChatInputCommandType,
                input.CommandName,
                input.GroupName,
                input.SubcommandName,
                input.Options,
                input.IsAutocomplete,
                channel,
                guild,
                member,
                place
            );
            var owners = WrittenOwners(place.Owners, registered);
            var (userPermissions, appPermissions, channelAppPermissions) = InvocationPermissionsUnderLock(channel, guild, member, owners);
            var resolved = ResolveOptionsUnderLock(input.Options, channel, guild, member, userPermissions, channelAppPermissions);
            return CommitCommandInteractionUnderLock(
                new CommandInteractionDraft(
                    input.IsAutocomplete ? InteractionKind.Autocomplete : InteractionKind.ApplicationCommand,
                    ChatInputCommandType,
                    input.CommandName,
                    input.GroupName,
                    input.SubcommandName,
                    null,
                    user,
                    member,
                    userPermissions,
                    channel,
                    guild,
                    appPermissions,
                    input.Options,
                    resolved,
                    input.Locale,
                    input.Delivery,
                    place with
                    {
                        Owners = owners,
                    }
                )
                {
                    ChannelAppPermissions = channelAppPermissions,
                    Command = registered,
                }
            );
        }
    }

    /// <summary>
    /// Creates a user command interaction (<c>USER</c>) in one commit and publishes <see cref="InteractionCreated"/>. The channel and the
    /// invoking user are checked as for a slash command; the target is any user of the fake (the bot and the invoking user included), resolved
    /// in <c>resolved.users</c> and, when they are a member of the channel's guild, in <c>resolved.members</c>. The name is checked against
    /// the visible commands and <c>data.id</c> given as for a slash command, keyed by the type <c>USER</c>.
    /// </summary>
    /// <param name="input">The invocation.</param>
    /// <returns>Everything the payload is projected from.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the state, or the generator violates its contract; nothing is committed.</exception>
    internal InteractionCreation CreateUserCommandInteraction(CreateUserCommandInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.CommandName);
        ArgumentNullException.ThrowIfNull(input.Locale);

        lock (_gate)
        {
            var botId = InteractionBotIdUnderLock();
            var (channel, guild, place) = ResolveInteractionChannelUnderLock(input.ChannelId, input.UserInstall ? input.UserId : null);
            var (user, member) = ResolveInvokerUnderLock(input.UserId, botId, channel, guild);
            var registered = ResolveInvokedCommandUnderLock(
                UserCommandType,
                input.CommandName,
                null,
                null,
                [],
                false,
                channel,
                guild,
                member,
                place
            );
            var owners = WrittenOwners(place.Owners, registered);
            if (!_users.TryGetValue(input.TargetUserId, out var target))
            {
                throw new InvalidOperationException(
                    $"The target user {input.TargetUserId} of the user command '{input.CommandName}' does not exist in this fake."
                );
            }

            var (userPermissions, appPermissions, channelAppPermissions) = InvocationPermissionsUnderLock(channel, guild, member, owners);
            ImmutableArray<ResolvedMember> members =
                guild is not null && _members.TryGetValue((guild.Id, target.Id), out var targetMember)
                    ? [new ResolvedMember(targetMember.ToSnapshot(), ChannelPermissionsUnderLock(guild, channel, targetMember))]
                    : [];
            var resolved = new InteractionResolved([target.ToSnapshot()], members, [], [], []);
            return CommitCommandInteractionUnderLock(
                new CommandInteractionDraft(
                    InteractionKind.ApplicationCommand,
                    UserCommandType,
                    input.CommandName,
                    null,
                    null,
                    target.Id,
                    user,
                    member,
                    userPermissions,
                    channel,
                    guild,
                    appPermissions,
                    [],
                    resolved,
                    input.Locale,
                    input.Delivery,
                    place with
                    {
                        Owners = owners,
                    }
                )
                {
                    ChannelAppPermissions = channelAppPermissions,
                    Command = registered,
                }
            );
        }
    }

    /// <summary>
    /// Creates a message command interaction (<c>MESSAGE</c>) in one commit and publishes <see cref="InteractionCreated"/>. The target is a
    /// message of a channel (an ephemeral message is refused: the channel routes do not know it); its channel is the interaction's and is
    /// checked, with the invoking user, as for a slash command. The message is resolved in <c>resolved.messages</c> as the message routes
    /// return it. The name is checked against the visible commands and <c>data.id</c> given as for a slash command, keyed by the type
    /// <c>MESSAGE</c>.
    /// </summary>
    /// <param name="input">The invocation.</param>
    /// <returns>Everything the payload is projected from.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the state, or the generator violates its contract; nothing is committed.</exception>
    internal InteractionCreation CreateMessageCommandInteraction(CreateMessageCommandInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.CommandName);
        ArgumentNullException.ThrowIfNull(input.Locale);

        lock (_gate)
        {
            var botId = InteractionBotIdUnderLock();
            if (!_messages.TryGetValue(input.TargetMessageId, out var message))
            {
                throw new InvalidOperationException(
                    _ephemeralMessages.ContainsKey(input.TargetMessageId)
                        // Hypothesis, to confirm (UR-086): the Apps menu of an ephemeral message offers no message command.
                        ? $"The target message {input.TargetMessageId} of the message command '{input.CommandName}' is ephemeral: it belongs to no "
                            + "channel, and a message command can only target a message of a channel."
                        : $"The target message {input.TargetMessageId} of the message command '{input.CommandName}' does not exist in this fake."
                );
            }

            var (channel, guild, place) = ResolveInteractionChannelUnderLock(message.ChannelId, input.UserInstall ? input.UserId : null);
            var (user, member) = ResolveInvokerUnderLock(input.UserId, botId, channel, guild);
            var registered = ResolveInvokedCommandUnderLock(
                MessageCommandType,
                input.CommandName,
                null,
                null,
                [],
                false,
                channel,
                guild,
                member,
                place
            );
            var owners = WrittenOwners(place.Owners, registered);
            var (userPermissions, appPermissions, channelAppPermissions) = InvocationPermissionsUnderLock(channel, guild, member, owners);
            var resolved = new InteractionResolved([], [], [], [], []) { Messages = [ResolveMessageUnderLock(message, channel.GuildId)] };
            return CommitCommandInteractionUnderLock(
                new CommandInteractionDraft(
                    InteractionKind.ApplicationCommand,
                    MessageCommandType,
                    input.CommandName,
                    null,
                    null,
                    message.Id,
                    user,
                    member,
                    userPermissions,
                    channel,
                    guild,
                    appPermissions,
                    [],
                    resolved,
                    input.Locale,
                    input.Delivery,
                    place with
                    {
                        Owners = owners,
                    }
                )
                {
                    ChannelAppPermissions = channelAppPermissions,
                    Command = registered,
                }
            );
        }
    }

    /// <summary>The bot's ID, which every interaction is for. Call only under the lock.</summary>
    /// <exception cref="InvalidOperationException">The fake has no bot identity.</exception>
    private ulong InteractionBotIdUnderLock() =>
        _botId ?? throw new InvalidOperationException("The fake has no bot identity: no interaction can be created.");

    /// <summary>
    /// Projects the target of a message command as the message routes return it, with the users its projection names (author and mentions,
    /// of the replied-to message too), so the payload is projected without the state. Call only under the lock.
    /// </summary>
    private ResolvedMessage ResolveMessageUnderLock(MessageEntity message, ulong? guildId)
    {
        var snapshot = Snapshot(message, guildId);
        IEnumerable<ulong> named = [snapshot.AuthorId, .. snapshot.MentionUserIds, .. snapshot.Interaction?.NamedUserIds() ?? []];
        if (snapshot.ReferencedMessage is { } referenced)
        {
            named = [.. named, referenced.AuthorId, .. referenced.MentionUserIds, .. referenced.Interaction?.NamedUserIds() ?? []];
        }

        return new ResolvedMessage(snapshot, [.. named.Distinct().Where(_users.ContainsKey).Select(id => _users[id].ToSnapshot())]);
    }

    /// <summary>
    /// The second half of every command creation, once the request matched the state: allocates every ID before writing anything (a generator
    /// fault leaves no partial interaction), then indexes the interaction by ID and token and publishes <see cref="InteractionCreated"/>.
    /// The registered command the creation resolved (<see cref="CommandInteractionDraft.Command"/>, M2-11) gives its ID to <c>data.id</c> and
    /// its guild to <c>data.guild_id</c>; without one the command is ad hoc and keeps the ID allocated at first use, per (name, type). Call
    /// only under the lock.
    /// </summary>
    private InteractionCreation CommitCommandInteractionUnderLock(CommandInteractionDraft draft)
    {
        var now = ReadClock();
        var commandKey = (draft.CommandName, draft.CommandType);

        // A component or a modal submission names no command: no data.id is looked up or allocated. A command was resolved against the visible
        // commands by its creation (ResolveInvokedCommandUnderLock): registered, or ad hoc (null).
        var isCommand = draft.InteractionType is InteractionKind.ApplicationCommand or InteractionKind.Autocomplete;
        var registered = isCommand ? draft.Command : null;
        var commandId = registered?.Id ?? 0;
        var knownCommand = !isCommand || registered is not null || _adHocCommandIds.TryGetValue(commandKey, out commandId);
        if (!knownCommand)
        {
            commandId = ResolveNewId(null, now);
        }

        var options = ImmutableArray.CreateBuilder<InteractionOptionInput>(draft.Options.Length);
        var attachments = ImmutableArray.CreateBuilder<InteractionAttachment>();
        foreach (var option in draft.Options)
        {
            if (option is { Type: InteractionOptionType.Attachment, Focused: false, Upload: { } upload })
            {
                var attachmentId = ResolveNewId(null, now);
                attachments.Add(new InteractionAttachment(attachmentId, upload));
                options.Add(option with { Id = attachmentId });
            }
            else
            {
                options.Add(option);
            }
        }

        var id = ResolveNewId(null, now);

        if (!knownCommand)
        {
            _assigned.Add(commandId);
            _adHocCommandIds.Add(commandKey, commandId);
        }

        foreach (var attachment in attachments)
        {
            _assigned.Add(attachment.Id);
        }

        _assigned.Add(id);
        var ordinal = NextOrdinal();
        var channel = draft.Channel;
        var guild = draft.Guild;
        var snapshot = new InteractionSnapshot(
            id,
            CreateInteractionToken(id, ordinal),
            draft.InteractionType,
            draft.CommandType,
            commandId,
            draft.CommandName,
            draft.GroupName,
            draft.SubcommandName,
            draft.User.Id,
            channel.Id,
            guild?.Id,
            draft.Locale,
            draft.Delivery,
            // The instant read by this mutation, not the millisecond encoded in the ID: the 3 s and 15 min rules compare against it.
            now,
            ordinal
        )
        {
            Context = draft.Place.Context,
            Owners = draft.Place.Owners,
            AppPermissions = draft.AppPermissions,
            MaySendTts = MaySendTtsUnderLock(channel, guild, draft.Place.Owners, draft.UserPermissions),
            ForcesEphemeral = ForcesEphemeralUnderLock(channel, guild, draft.Member),
            TargetId = draft.TargetId,
            SourceMessageId = draft.SourceMessage?.Message.Id,
            CustomId = draft.CustomId,
            CommandGuildId = registered?.GuildId,
            OpenedInteractionId = draft.OpenedInteractionId,
        };

        var leafOptions = options.ToImmutable();
        var interactionAttachments = attachments.ToImmutable();
        _interactions.Add(id, new InteractionEntity(snapshot, leafOptions, interactionAttachments));
        _interactionIdsByToken.Add(snapshot.Token, id);

        var creation = new InteractionCreation(
            snapshot,
            draft.User.ToSnapshot(),
            draft.Member?.ToSnapshot(),
            draft.UserPermissions,
            channel.ToSnapshot(),
            [.. channel.RecipientIds.Where(_users.ContainsKey).Select(recipient => _users[recipient].ToSnapshot())],
            guild is null ? null : SnapshotOf(guild),
            leafOptions,
            draft.Resolved with
            {
                Attachments = interactionAttachments,
            }
        )
        {
            ChannelAppPermissions = draft.ChannelAppPermissions,
            SourceMessage = draft.SourceMessage,
            Component = draft.Component,
            ModalSubmit = draft.ModalSubmit,
        };

        Publish(new InteractionCreated(NextChangeNumber(), creation));
        return creation;
    }

    /// <summary>
    /// Whether the responses to an interaction are ephemeral for want of a permission of the invoking user (M2-13E): in a guild where the
    /// application is not installed, they need <c>USE_EXTERNAL_APPS</c> (<c>permissions.mdx</c>), <c>SEND_MESSAGES</c>
    /// (<c>application.mdx</c>, « User Context ») and <c>USE_APPLICATION_COMMANDS</c> (M2-11C; Discord's help center alone says so: hypothesis,
    /// to confirm) for a public one. The installation is the guild's, not the keys the command wrote: an
    /// installed application is never concerned. Call only under the lock.
    /// </summary>
    private bool ForcesEphemeralUnderLock(ChannelEntity channel, GuildEntity? guild, MemberEntity? member) =>
        guild is not null
        && member is not null
        && GuildInstallationUnderLock(channel) is null
        && (EffectivePermissionsUnderLock(guild, channel, member) & PublicExternalResponsePermissions) != PublicExternalResponsePermissions;

    /// <summary>The flags of a message created in response to an interaction: those of the body it may set, and <c>EPHEMERAL</c> when it is forced.</summary>
    private static int ResponseFlags(InteractionSnapshot interaction, int? requested) =>
        ((requested ?? 0) & CallbackMessageFlags) | (interaction.ForcesEphemeral ? EphemeralFlag : 0);

    /// <summary>
    /// What the text an interaction writes may hold (ADR 0019, § 2 and amendment 19B), whoever created the message: <c>MENTION_EVERYONE</c>
    /// and <c>USE_EXTERNAL_EMOJIS</c> are read from the <c>app_permissions</c> the interaction carries (<c>change-log.mdx</c>, 2022-06-29 and
    /// 2023-11-01), as sent, in a private channel and for a user installation too. Those of a private channel other than the DM with the bot
    /// never hold <c>USE_EXTERNAL_EMOJIS</c> (<see cref="PrivateChannelPermissions"/>). A filter, never a refusal.
    /// </summary>
    private static MessageWritePermissions InteractionWritePermissions(InteractionSnapshot interaction) =>
        MessageWritePermissions.From(interaction.AppPermissions);

    /// <summary>
    /// Whether the messages an interaction creates keep their <c>tts</c> (<see cref="InteractionSnapshot.MaySendTts"/>): the
    /// <c>SEND_TTS_MESSAGES</c>, in the channel, of whoever its <c>app_permissions</c> come from, read before they are cut to
    /// <see cref="ResponsePermissions"/>, which do not include it. That is the bot user, or <c>@everyone</c> where the application is installed
    /// without it (<c>change-log.mdx</c>, 2022-06-29), or the invoking user when only their installation authorizes the interaction (hypothesis).
    /// A private channel keeps the <c>tts</c> (hypothesis), as a channel route does. Call only under the lock.
    /// </summary>
    private bool MaySendTtsUnderLock(ChannelEntity channel, GuildEntity? guild, InteractionOwners owners, ulong userPermissions)
    {
        if (guild is null)
        {
            return true;
        }

        var everyone = _roles[guild.Id].Permissions;
        var bits = owners.GuildInstall is null
            ? userPermissions
            : BotChannelPermissionsUnderLock(guild, channel)
                ?? (
                    (everyone & AdministratorPermission) != 0
                        ? AllPermissions
                        : ApplyEveryoneOverwrite(everyone, guild, OverwrittenChannelUnderLock(channel))
                );
        return (bits & (ulong)Permissions.SendTtsMessages) != 0;
    }

    /// <summary>
    /// An interaction whose request matched the state, ready to be committed by <see cref="CommitCommandInteractionUnderLock"/>: a command (with
    /// its command type and name), or a component or a modal submission (command type 0, no name, <see cref="CustomId"/> and their data). The
    /// <see cref="Options"/> of a modal submission are its uploaded files, an attachment option per file named by its field. The owners of its
    /// <see cref="Place"/> are the ones to write: narrowed by the command, or inherited.
    /// </summary>
    private sealed record CommandInteractionDraft(
        int InteractionType,
        int CommandType,
        string CommandName,
        string? GroupName,
        string? SubcommandName,
        ulong? TargetId,
        UserEntity User,
        MemberEntity? Member,
        ulong UserPermissions,
        ChannelEntity Channel,
        GuildEntity? Guild,
        ulong AppPermissions,
        ImmutableArray<InteractionOptionInput> Options,
        InteractionResolved Resolved,
        string Locale,
        InteractionDelivery Delivery,
        InteractionPlace Place
    )
    {
        /// <summary>Gets the <c>app_permissions</c> of the interaction's partial channel (<see cref="InteractionCreation.ChannelAppPermissions"/>).</summary>
        internal required ulong? ChannelAppPermissions { get; init; }

        /// <summary>
        /// Gets the registered command a command invocation resolved to among the visible commands (M2-11), or <see langword="null"/> for an
        /// ad hoc command, a component or a modal submission.
        /// </summary>
        internal CommandEntity? Command { get; init; }

        internal string? CustomId { get; init; }

        internal ResolvedMessage? SourceMessage { get; init; }

        internal ComponentInteractionData? Component { get; init; }

        internal ModalSubmitData? ModalSubmit { get; init; }

        internal ulong? OpenedInteractionId { get; init; }
    }

    /// <summary>Looks an interaction up by ID: for tests and the interaction controls, never for a handler of <c>Rest/</c>.</summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <returns>The interaction, or <see langword="null"/> when this fake never created it.</returns>
    internal InteractionSnapshot? FindInteraction(ulong interactionId)
    {
        lock (_gate)
        {
            return _interactions.TryGetValue(interactionId, out var interaction) ? interaction.Snapshot : null;
        }
    }

    /// <summary>Looks an interaction up by its token, through the index (the token is never decoded).</summary>
    /// <param name="token">The interaction token.</param>
    /// <returns>The interaction, or <see langword="null"/> when no interaction of this fake has this token.</returns>
    internal InteractionSnapshot? FindInteractionByToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            return _interactionIdsByToken.TryGetValue(token, out var id) ? _interactions[id].Snapshot : null;
        }
    }

    /// <summary>
    /// Applies the initial response to an interaction in one commit (ADR 0007, § 3, 5 and 6), whichever entry received it: the REST callback
    /// route or the inline body of an HTTP interaction. The rules are checked in this order, against the instant read once: existence (and,
    /// for the REST entry, the token), the 3-second deadline, a single initial response, the callback types the interaction type allows,
    /// then what depends on the state (the channel, the component's message). A refusal commits nothing and is kept with the interaction as an
    /// observation, with the elapsed time the rule compared; an acceptance commits the acknowledgement and the message it creates or updates.
    /// </summary>
    /// <remarks>
    /// The operation takes no <see cref="StateCaller"/>: the token gives its scope, and the bot's membership is not checked (ADR 0004, amendment 04B).
    /// A message of a callback 4 or 5 is authored by the bot. An ephemeral one is kept apart from the channel: the channel routes do not know it,
    /// it does not move <c>last_message_id</c>, and its <see cref="MessageCreated"/> fact carries the <c>EPHEMERAL</c> flag for the Gateway to
    /// shape (M3-03, ADR 0007, amendment 07B, § 2). In a thread archived since the interaction, one that is not ephemeral unarchives it first
    /// (<see cref="ThreadUpdated"/>), and a callback 7 is refused. A message with a poll takes no callback 7, wherever it is. Callbacks 1, 6, 8, 9
    /// and 12 acknowledge without a fact: no Discord event matches them.
    /// </remarks>
    /// <param name="input">The validated response.</param>
    /// <returns>The outcome.</returns>
    internal InteractionCallbackOutcome RespondToInteraction(InteractionCallbackInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var now = ReadClock();
            if (!_interactions.TryGetValue(input.InteractionId, out var interaction))
            {
                return new InteractionCallbackOutcome(null, InteractionCallbackRefusal.UnknownInteraction, TimeSpan.Zero);
            }

            // Accepted or refused, the outcome is observable: a commit, or a refusal kept with the interaction. Raised before writing (amendment
            // 07C, § 1): a woken waiter waits for this lock, so its next picture shows the whole commit.
            SignalInteractionsObservedUnderLock();

            // Before the response writes in a due thread, or returns a message that shows one.
            DateTimeOffset? instant = now;
            RunDeadlinesOfChannelUnderLock(interaction.Snapshot.ChannelId, ref instant);

            var snapshot = interaction.Snapshot;
            var elapsed = now - snapshot.CreatedAt;
            if (input.Token is { } token && !string.Equals(token, snapshot.Token, StringComparison.Ordinal))
            {
                return Refuse(interaction, input, InteractionCallbackRefusal.UnknownInteraction, elapsed);
            }

            // The bound is exclusive: a response exactly 3 s after the creation is late (ADR 0007, § 5).
            if (elapsed >= InitialResponseDeadline)
            {
                return Refuse(interaction, input, InteractionCallbackRefusal.Expired, elapsed);
            }

            if (interaction.Callback is not null)
            {
                return Refuse(interaction, input, InteractionCallbackRefusal.AlreadyAcknowledged, elapsed);
            }

            var allowed = AllowedCallbackTypes(snapshot.Type);
            if (!allowed.Contains(input.Type))
            {
                return Refuse(interaction, input, InteractionCallbackRefusal.CallbackTypeNotAllowed, elapsed) with
                {
                    AllowedTypes = allowed,
                };
            }

            var outcome = input.Type switch
            {
                InteractionCallbackKind.ChannelMessageWithSource or InteractionCallbackKind.DeferredChannelMessageWithSource =>
                    CreateResponseUnderLock(interaction, input, now, elapsed),
                InteractionCallbackKind.DeferredUpdateMessage or InteractionCallbackKind.UpdateMessage => UpdateSourceMessageUnderLock(
                    interaction,
                    input,
                    now,
                    elapsed
                ),
                _ => AcknowledgeUnderLock(interaction, input, now, elapsed),
            };
            if (interaction.Callback is not null)
            {
                // The requests an HTTP delivery holds only waited for a response, whichever entry received it (ADR 0010, § 3).
                interaction.HttpDelivery?.Release();
            }

            return outcome;
        }
    }

    /// <summary>
    /// Takes a detached picture of what an interaction produced, in one step: its accepted response, the original response in its current
    /// state (ephemeral included, as the invoking user sees it; <see langword="null"/> once it left with its channel), the modal, the choices
    /// and every refused initial response. For the interaction controls and tests, never for a handler of <c>Rest/</c>.
    /// Not a pure read: the due polls end first, publishing their facts, and in a guild the due threads are archived, which may publish
    /// <see cref="ThreadUpdated"/> facts.
    /// </summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <returns>The picture, or <see langword="null"/> when this fake never created the interaction.</returns>
    internal InteractionOutcomeSnapshot? GetInteractionOutcome(ulong interactionId) => GetInteractionOutcome(interactionId, out _);

    /// <summary>
    /// Takes the picture of <see cref="GetInteractionOutcome(ulong)"/> and, under the same lock, the signal of the next observable change of
    /// an interaction: armed before the picture, so a change committed after it is never missed (ADR 0007, amendment 07B, § 5, and
    /// amendment 07C).
    /// </summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <param name="changed">
    /// A task completed by the next acceptance or refusal of an initial response, kept refusal, kept handler exception or channel removal of any
    /// interaction of this fake: a waiter re-evaluates its condition, so a change of another interaction only wakes it once more.
    /// </param>
    /// <returns>The picture, or <see langword="null"/> when this fake never created the interaction.</returns>
    internal InteractionOutcomeSnapshot? GetInteractionOutcome(ulong interactionId, out Task changed)
    {
        lock (_gate)
        {
            changed = _interactionsObserved.Task;
            if (!_interactions.TryGetValue(interactionId, out var interaction))
            {
                return null;
            }

            // The messages of the picture may show a thread.
            DateTimeOffset? now = null;
            RunDeadlinesOfChannelUnderLock(interaction.Snapshot.ChannelId, ref now);

            MessageSnapshot? response = null;
            if (interaction.ResponseMessageId is { } messageId && FindInteractionMessageUnderLock(messageId) is { } message)
            {
                response = InteractionMessageSnapshotUnderLock(message);
            }

            var followups = ImmutableArray.CreateBuilder<MessageSnapshot>(interaction.FollowupIds.Count);
            foreach (var followupId in interaction.FollowupIds)
            {
                if (FindInteractionMessageUnderLock(followupId) is { } followup)
                {
                    followups.Add(InteractionMessageSnapshotUnderLock(followup));
                }
            }

            return new InteractionOutcomeSnapshot(
                interaction.Snapshot,
                interaction.Callback,
                response,
                interaction.Modal,
                interaction.Choices,
                [.. interaction.RefusedAttempts]
            )
            {
                Followups = followups.ToImmutable(),
                HandlerFaults = [.. interaction.HandlerFaults],
                EndpointStatusCode = interaction.HttpDelivery?.EndpointStatusCode,
            };
        }
    }

    /// <summary>
    /// Looks up the channel of a message an interaction acts on, ephemeral ones included: where a click or a message command on it happens. For
    /// the interaction controls, which need the guild of a request before they create its interaction; never for a handler of <c>Rest/</c>.
    /// </summary>
    /// <param name="messageId">The message ID.</param>
    /// <returns>The channel, or <see langword="null"/> when the message, or its channel, does not exist.</returns>
    internal ChannelSnapshot? FindInteractionMessageChannel(ulong messageId)
    {
        lock (_gate)
        {
            return FindInteractionMessageUnderLock(messageId) is { } message && _channels.TryGetValue(message.ChannelId, out var channel)
                ? channel.ToSnapshot()
                : null;
        }
    }

    /// <summary>Whether this fake created an interaction with this ID: for the interaction controls, never for a handler of <c>Rest/</c>.</summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <returns><see langword="true"/> when the interaction exists.</returns>
    internal bool HasInteraction(ulong interactionId)
    {
        lock (_gate)
        {
            return _interactions.ContainsKey(interactionId);
        }
    }

    /// <summary>
    /// Whether a committed change is about a message of an interaction (an original response or a followup): a waiter of the interactions must
    /// then re-read it. Covers the facts that change what a snapshot shows of a message: created, edited (a pin included), deleted (alone or
    /// in bulk) and its reactions, and the changes of the thread started from it, which has its ID and shows on it. Call only under the lock,
    /// from <see cref="Publish"/>.
    /// </summary>
    private bool ConcernsInteractionMessageUnderLock(StateChange change) =>
        _interactionMessageIds.Count > 0
        && change switch
        {
            MessageCreated created => _interactionMessageIds.Contains(created.Message.Id)
                || _interactionMessageIds.Contains(created.Message.ChannelId), // Counted by the thread started from one.
            MessageEdited edited => _interactionMessageIds.Contains(edited.Message.Id),
            MessageDeleted deleted => _interactionMessageIds.Contains(deleted.MessageId)
                || _interactionMessageIds.Contains(deleted.ChannelId),
            MessagesBulkDeleted bulk => bulk.MessageIds.Any(_interactionMessageIds.Contains)
                || _interactionMessageIds.Contains(bulk.ChannelId),
            ReactionAdded reaction => _interactionMessageIds.Contains(reaction.MessageId),
            ReactionRemoved reaction => _interactionMessageIds.Contains(reaction.MessageId),
            ReactionsCleared cleared => _interactionMessageIds.Contains(cleared.MessageId),
            ReactionEmojiCleared cleared => _interactionMessageIds.Contains(cleared.MessageId),
            ThreadUpdated updated => _interactionMessageIds.Contains(updated.Thread.Id),
            ThreadMembersUpdated members => _interactionMessageIds.Contains(members.Thread.Id),
            ThreadDeleted removed => _interactionMessageIds.Contains(removed.Thread.Id),
            _ => false,
        };

    /// <summary>Projects a message of an interaction, ephemeral or not, with the guild of its channel. Call only under the lock.</summary>
    private MessageSnapshot InteractionMessageSnapshotUnderLock(MessageEntity message) =>
        Snapshot(message, _channels.TryGetValue(message.ChannelId, out var channel) ? channel.GuildId : null);

    /// <summary>
    /// Keeps, with its interaction, an initial response that was refused before the state was reached (ADR 0007, amendment 07B, § 5): through
    /// REST, a body the structural validation rejected or an attempt a <c>RestEffect</c> interception answered, written by the pipeline at its
    /// recording step, before the journal entry, only when the handler was not called; inline, a body the structural validation rejected,
    /// written by the inline entry. The refusals of the rules of the state are written by <see cref="RespondToInteraction"/> itself. The list
    /// is an observation: this publishes no change and changes no rule's outcome, but wakes the waiters of the interactions.
    /// </summary>
    /// <param name="interactionId">The interaction ID of the attempt.</param>
    /// <param name="type">The callback type read from the body with indulgence, or <see langword="null"/> when it cannot be read.</param>
    /// <param name="status">The HTTP status that was answered (inline: the one the REST route would have answered).</param>
    /// <param name="code">The Discord JSON code that was answered, or zero.</param>
    /// <param name="entry">The entry that received the attempt.</param>
    /// <param name="at">The instant the refusing entry read: for the journal entry (REST), or when it refused (inline).</param>
    /// <returns><see langword="false"/> when this fake never created the interaction: nothing is kept.</returns>
    internal bool RecordInteractionCallbackRefusal(
        ulong interactionId,
        int? type,
        HttpStatusCode status,
        int code,
        InteractionCallbackEntry entry,
        DateTimeOffset at
    )
    {
        lock (_gate)
        {
            if (!_interactions.TryGetValue(interactionId, out var interaction))
            {
                return false;
            }

            interaction.RefusedAttempts.Add(
                new InteractionCallbackRefusalRecord(type, entry, at - interaction.Snapshot.CreatedAt, null, status, code)
            );
            SignalInteractionsObservedUnderLock();
            return true;
        }
    }

    /// <summary>
    /// Keeps, with its interaction, an exception NetCord logged in the flow of a handler that received it through the Gateway (ADR 0009, amendment
    /// 09D). The list is an observation, as the refusals are: this publishes no change and changes no rule's outcome, but wakes the waiters of the
    /// interactions. Never throws: it is called from the logger of a client.
    /// </summary>
    /// <param name="interactionId">The interaction the frame carried; an ID this fake never created is ignored.</param>
    /// <param name="sessionNumber">The order of the session the frame was dispatched to.</param>
    /// <param name="exception">The exception, captured here with its stack trace.</param>
    internal void RecordInteractionHandlerFault(ulong interactionId, long sessionNumber, Exception exception)
    {
        var fault = new InteractionHandlerFault(sessionNumber, ExceptionDispatchInfo.Capture(exception));
        lock (_gate)
        {
            if (_interactions.TryGetValue(interactionId, out var interaction))
            {
                interaction.HandlerFaults.Add(fault);
                SignalInteractionsObservedUnderLock();
            }
        }
    }

    /// <summary>
    /// Names the interaction a REST attempt on the callback route belongs to, for its journal entry (M2-03B; ADR 0007, § 4): the interaction
    /// with this ID, whatever the token says, as <see cref="RecordInteractionCallbackRefusal"/> keys its refusals, so that every refused callback
    /// attempt of <c>InteractionResult.RejectedCallbacks</c> is also in <c>InteractionResult.Requests</c>. Reads only; called by the pipeline at
    /// its recording step, outside any other lock of the fake.
    /// </summary>
    /// <param name="interactionId">The <c>interaction_id</c> of the route.</param>
    /// <returns>The ID, or <see langword="null"/> when this fake never created the interaction.</returns>
    internal ulong? FindCallbackRouteInteraction(ulong interactionId)
    {
        lock (_gate)
        {
            return _interactions.ContainsKey(interactionId) ? interactionId : null;
        }
    }

    /// <summary>
    /// Wakes the waiters of the interactions (ADR 0007, amendment 07C): arms the next signal and completes the current one, under the lock. Its
    /// continuations run asynchronously, so no waiter runs under the lock; a woken waiter takes its next picture once the lock is released and
    /// sees the whole commit. Called by
    /// <see cref="RespondToInteraction"/>, <see cref="RecordInteractionCallbackRefusal"/>, <see cref="RecordInteractionHandlerFault"/>,
    /// <see cref="RemoveChannelUnderLock"/> (a channel that leaves takes the messages of its interactions with it) and <see cref="Publish"/> for every fact about a message of an interaction
    /// (the token routes, and the channel routes on these messages: edit, delete, bulk delete, pins, reactions). Call only under the lock.
    /// </summary>
    private void SignalInteractionsObservedUnderLock()
    {
        var observed = _interactionsObserved;
        _interactionsObserved = NewInteractionObservation();
        observed.TrySetResult();
    }

    // The only factory of the signal (amendment 07C): without the option, the lock being reentrant, a waiter resumed by the change would read
    // the state in the middle of the mutation.
    private static TaskCompletionSource NewInteractionObservation() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The callback types an interaction type allows (<c>receiving-and-responding.mdx</c>, "Interaction Callback Type"; ADR 0007, § 5).</summary>
    /// <remarks>
    /// 6 and 7 only for a component or a modal submission; 9 never for a modal submission or a ping; an autocompletion takes 8 only, and 8 is
    /// taken by nothing else (hypothesis); 12 everywhere but an autocompletion (hypothesis); 13 needs an interaction type the fake never creates.
    /// </remarks>
    internal static ImmutableArray<int> AllowedCallbackTypes(int interactionType) =>
        interactionType switch
        {
            InteractionKind.Ping => [InteractionCallbackKind.Pong],
            InteractionKind.ApplicationCommand =>
            [
                InteractionCallbackKind.ChannelMessageWithSource,
                InteractionCallbackKind.DeferredChannelMessageWithSource,
                InteractionCallbackKind.Modal,
                InteractionCallbackKind.LaunchActivity,
            ],
            InteractionKind.MessageComponent =>
            [
                InteractionCallbackKind.ChannelMessageWithSource,
                InteractionCallbackKind.DeferredChannelMessageWithSource,
                InteractionCallbackKind.DeferredUpdateMessage,
                InteractionCallbackKind.UpdateMessage,
                InteractionCallbackKind.Modal,
                InteractionCallbackKind.LaunchActivity,
            ],
            InteractionKind.Autocomplete => [InteractionCallbackKind.AutocompleteResult],
            InteractionKind.ModalSubmit =>
            [
                InteractionCallbackKind.ChannelMessageWithSource,
                InteractionCallbackKind.DeferredChannelMessageWithSource,
                InteractionCallbackKind.DeferredUpdateMessage,
                InteractionCallbackKind.UpdateMessage,
                InteractionCallbackKind.LaunchActivity,
            ],
            _ => [],
        };

    /// <summary>Builds the deterministic activity instance ID of a callback 12 (ADR 0007, § 5): no Activity runs in the fake.</summary>
    internal static string ActivityInstanceIdOf(ulong interactionId) =>
        string.Create(CultureInfo.InvariantCulture, $"i-{interactionId}-activity");

    private static InteractionCallbackOutcome Refuse(
        InteractionEntity interaction,
        InteractionCallbackInput input,
        InteractionCallbackRefusal refusal,
        TimeSpan elapsed
    )
    {
        interaction.RefusedAttempts.Add(new InteractionCallbackRefusalRecord(input.Type, input.Entry, elapsed, refusal, default, 0));
        return new InteractionCallbackOutcome(interaction.Snapshot, refusal, elapsed);
    }

    private InteractionCallbackOutcome CreateResponseUnderLock(
        InteractionEntity interaction,
        InteractionCallbackInput input,
        DateTimeOffset now,
        TimeSpan elapsed
    )
    {
        if (!_channels.TryGetValue(interaction.Snapshot.ChannelId, out var channel))
        {
            return Refuse(interaction, input, InteractionCallbackRefusal.UnknownChannel, elapsed);
        }

        var botId = _botId ?? throw new InvalidOperationException("The fake has no bot identity.");
        var data = input.Message;
        var deferred = input.Type == InteractionCallbackKind.DeferredChannelMessageWithSource;

        // A defer only keeps EPHEMERAL and shows the loading state (receiving-and-responding.mdx:304); its content waits for @original.
        var requested = ResponseFlags(interaction.Snapshot, data?.Flags);
        var flags = deferred ? LoadingFlag | (requested & EphemeralFlag) : requested;
        var ephemeral = (flags & EphemeralFlag) != 0;
        var poll = deferred ? null : data?.Poll;
        if (ephemeral && poll is not null)
        {
            // The flag of the body was judged with its form: here it is forced (InteractionSnapshot.ForcesEphemeral).
            return Refuse(interaction, input, InteractionCallbackRefusal.EphemeralPoll, elapsed);
        }

        var id = ResolveNewId(null, now);
        _assigned.Add(id);
        var attachments = deferred ? [] : AllocateAttachments(data?.Attachments, now);
        var message = new MessageEntity(id, channel.Id, botId, NextOrdinal())
        {
            Content = deferred ? string.Empty : data?.Content ?? string.Empty,
            Tts = !deferred && (data?.Tts ?? false) && interaction.Snapshot.MaySendTts,
            Type = ResponseMessageType(interaction.Snapshot),
            Flags = flags,

            // Known, even when none: a component interaction on this message is checked against them (M2-05).
            Components = deferred
                ? MessageComponents.Empty
                : CompleteComponents(data?.Components, channel.Id, attachments, now) ?? MessageComponents.Empty,
            Poll = poll is null ? null : CreatePoll(poll, now),
            Reference = ResponseReference(interaction.Snapshot, channel),
            Interaction = MessageInteractionUnderLock(interaction.Snapshot, botId, originalResponseMessageId: null),
        };
        if (!deferred && data?.Embeds is { } embeds)
        {
            // An attachment:// URL names a file of this response (reference.mdx, « Uploading Files »; unknown name kept, UR-107).
            message.Embeds.AddRange(AttachmentLinks.Rewrite(embeds, channel.Id, attachments));
        }

        message.Attachments.AddRange(attachments);
        ApplyMentions(
            message,
            channel.GuildId,
            data?.AllowedMentions,
            repliedAuthorId: null,
            InteractionWritePermissions(interaction.Snapshot)
        );

        if (ephemeral)
        {
            _ephemeralMessages.Add(id, message);
        }
        else
        {
            // Archived since the interaction, even locked: a new message unarchives it (hypothesis T28), and the bot does not join (T9).
            UnarchiveForNewMessageUnderLock(channel, now);
            StoreMessageUnderLock(channel, message, now);
        }

        var callback = new InteractionCallbackValue(input.Type, input.Data, now, deferred, ephemeral, input.Entry);
        interaction.Callback = callback;
        interaction.ResponseMessageId = id;
        _interactionMessageIds.Add(id);

        var snapshot = Snapshot(message, channel.GuildId);
        Publish(new MessageCreated(NextChangeNumber(), snapshot, _users[botId].ToSnapshot(), AuthorMemberOf(channel, botId)));
        return new InteractionCallbackOutcome(interaction.Snapshot, null, elapsed)
        {
            Callback = callback,
            Message = snapshot,
            ResponseMessageId = id,
        };
    }

    private InteractionCallbackOutcome UpdateSourceMessageUnderLock(
        InteractionEntity interaction,
        InteractionCallbackInput input,
        DateTimeOffset now,
        TimeSpan elapsed
    )
    {
        if (
            interaction.Snapshot.SourceMessageId is not { } sourceId
            || FindInteractionMessageUnderLock(sourceId) is not { } message
            || !_channels.TryGetValue(message.ChannelId, out var channel)
        )
        {
            // A modal submitted from a command has no message to update (hypothesis: 10008, as for a deleted one).
            return Refuse(interaction, input, InteractionCallbackRefusal.UnknownMessage, elapsed);
        }

        var ephemeral = (message.Flags & EphemeralFlag) != 0;
        var deferred = input.Type == InteractionCallbackKind.DeferredUpdateMessage;
        if (!deferred && message.Poll is not null)
        {
            // Whatever the 7 sends, and before the state of the thread (ADR 0021, § 3). A 6 modifies nothing: the edit that follows is refused.
            return Refuse(interaction, input, InteractionCallbackRefusal.CannotEditPollMessage, elapsed);
        }

        if (!deferred && input.Message is not null && IsInArchivedThreadUnderLock(message))
        {
            // As the edit of a channel message; a 6, or a 7 without data, writes nothing.
            return Refuse(interaction, input, InteractionCallbackRefusal.ThreadArchived, elapsed);
        }

        if (!deferred && input.Message is { } asked && UnknownAttachmentIndex(message, asked.RetainedAttachments) is { } unknown)
        {
            // As the edit of a channel message (extrapolated from UR-011, step 4.d).
            return Refuse(interaction, input, InteractionCallbackRefusal.UnknownAttachment, elapsed) with { AttachmentIndex = unknown };
        }

        if (
            !deferred
            && input.Message is { } sent
            && MessageComponents.CheckEdited(
                EditedFlags(message, sent.Flags),
                sent.Components,
                sent.ChangeContent ? sent.Content ?? string.Empty : message.Content,
                sent.Embeds?.Count ?? message.Embeds.Count,
                message.Stickers.Length > 0
            )
                is { } componentsRefusal
        )
        {
            // The top level the stored flag allows (M2-05D) and the legacy fields a V2 message no longer has (M2-06): judged before the
            // emptiness, as the field errors of phase 1 are.
            return Refuse(interaction, input, InteractionCallbackRefusal.InvalidComponents, elapsed) with
            {
                ComponentsRefusal = componentsRefusal,
            };
        }

        if (!deferred && input.Message is { } update && WouldUpdateBeEmpty(message, update))
        {
            // As an edit through the token or the channel routes: the message would show nothing (ADR 0007, § 5, content after the edit).
            return Refuse(interaction, input, InteractionCallbackRefusal.EmptyMessage, elapsed);
        }

        // Allocated before anything is written: a fault of the generator leaves the interaction unacknowledged and the message as it was.
        List<AttachmentValue> added = deferred || input.Message is not { } toUpload ? [] : AllocateAttachments(toUpload.Attachments, now);
        var callback = new InteractionCallbackValue(input.Type, input.Data, now, deferred, ephemeral, input.Entry);
        interaction.Callback = callback;
        interaction.ResponseMessageId = message.Id;
        _interactionMessageIds.Add(message.Id);
        if (deferred || input.Message is not { } data)
        {
            // Nothing to write (a 6, or a 7 whose data is absent or null), but the message is still returned: the spec requires
            // resource.message for an UpdateMessageInteractionCallbackResponse (7), and the route reads response_message_loading from
            // its stored flags (6 and 7).
            return new InteractionCallbackOutcome(interaction.Snapshot, null, elapsed)
            {
                Callback = callback,
                Message = Snapshot(message, channel.GuildId),
                ResponseMessageId = message.Id,
            };
        }

        if (data.ChangeContent)
        {
            message.Content = data.Content ?? string.Empty;
        }

        RetainAttachments(message, data.RetainedAttachments);
        message.Attachments.AddRange(added);
        if (data.Embeds is { } embeds)
        {
            // The attachments are settled first: an embed refers to a file the message has once the update is applied (UR-107).
            message.Embeds.Clear();
            message.Embeds.AddRange(AttachmentLinks.Rewrite(embeds, channel.Id, message.Attachments));
        }

        if (data.Components is { } components)
        {
            message.Components = CompleteComponents(components, channel.Id, message.Attachments, now);
        }

        message.Flags = EditedFlags(message, data.Flags);
        RebuildEditedMentions(
            message,
            channel.GuildId,
            data.AllowedMentions,
            data.ChangeContent,
            data.Components is not null,
            InteractionWritePermissions(interaction.Snapshot)
        );
        message.EditedTimestamp = now;
        var snapshot = Snapshot(message, channel.GuildId);
        Publish(new MessageEdited(NextChangeNumber(), snapshot, AuthorOf(message), AuthorMemberOf(channel, message.AuthorId)));
        return new InteractionCallbackOutcome(interaction.Snapshot, null, elapsed)
        {
            Callback = callback,
            Message = snapshot,
            ResponseMessageId = message.Id,
        };
    }

    /// <summary>
    /// Whether a callback 7 would leave the message with no content, embed, attachment, component or sticker, as the edits through the token
    /// and the channel routes are refused (<c>50006</c>). An update that changes none of them is never refused, nor is one of a message with
    /// stickers, which a callback cannot remove. The update of a message that has a poll was refused before.
    /// Every message has a list of components (<c>[]</c> when none); an update that sends none keeps the stored ones, as
    /// <see cref="MessageComponents.HasAny"/> reads them.
    /// </summary>
    private static bool WouldUpdateBeEmpty(MessageEntity message, InteractionMessageData update)
    {
        var touches =
            update.ChangeContent
            || update.Embeds is not null
            || update.RetainedAttachments is not null
            || update.Attachments.Count > 0
            || update.Components is not null;
        if (!touches || message.Stickers.Length > 0)
        {
            return false;
        }

        var content = update.ChangeContent ? update.Content ?? string.Empty : message.Content;
        var embedCount = update.Embeds?.Count ?? message.Embeds.Count;
        var keptCount = KeptAttachmentCount(message, update.RetainedAttachments);
        var components = update.Components ?? message.Components;
        return content.Length == 0 && embedCount == 0 && keptCount + update.Attachments.Count == 0 && !MessageComponents.HasAny(components);
    }

    private static InteractionCallbackOutcome AcknowledgeUnderLock(
        InteractionEntity interaction,
        InteractionCallbackInput input,
        DateTimeOffset now,
        TimeSpan elapsed
    )
    {
        var callback = new InteractionCallbackValue(input.Type, input.Data, now, IsDeferred: false, IsEphemeral: false, input.Entry);
        interaction.Callback = callback;
        switch (input.Type)
        {
            case InteractionCallbackKind.AutocompleteResult:
                interaction.Choices = input.Choices ?? [];
                break;

            case InteractionCallbackKind.Modal:
                interaction.Modal = input.Modal;
                break;
        }

        return new InteractionCallbackOutcome(interaction.Snapshot, null, elapsed)
        {
            Callback = callback,
            ActivityInstanceId = input.Type == InteractionCallbackKind.LaunchActivity ? ActivityInstanceIdOf(interaction.Id) : null,
        };
    }

    /// <summary>A message an interaction answers with or acts on: a channel message, or an ephemeral one. Call only under the lock.</summary>
    private MessageEntity? FindInteractionMessageUnderLock(ulong messageId) =>
        _messages.TryGetValue(messageId, out var message) ? message : _ephemeralMessages.GetValueOrDefault(messageId);

    /// <summary>
    /// What a message created as a response of the interaction remembers (M2-15): the application, the interaction's metadata and, for a followup,
    /// the original response it follows. A modal submission also carries the metadata of the interaction that opened the modal when this fake
    /// created it (not for a modal named by the request alone: its opener does not exist). Call only under the lock.
    /// </summary>
    private MessageInteractionValue MessageInteractionUnderLock(
        InteractionSnapshot interaction,
        ulong botId,
        ulong? originalResponseMessageId
    )
    {
        var metadata = InteractionMetadataOf(interaction) with { OriginalResponseMessageId = originalResponseMessageId };
        if (interaction.OpenedInteractionId is { } openedId && _interactions.TryGetValue(openedId, out var opened))
        {
            metadata = metadata with { Triggering = InteractionMetadataOf(opened.Snapshot) };
        }

        var isCommand = interaction.Type == InteractionKind.ApplicationCommand;
        return new MessageInteractionValue(botId, metadata)
        {
            // The command with its group and subcommand, as the deprecated object names it (message.mdx: not sent for a component).
            DeprecatedName = isCommand
                ? string.Join(' ', new[] { interaction.CommandName, interaction.GroupName, interaction.SubcommandName }.OfType<string>())
                : null,

            // The partial member of that object (receiving-and-responding.mdx, « Message Interaction Structure »): the invoker's membership as it
            // is when the message is created, frozen like the rest of the value. Nothing in a DM, or for an invoker who left in the meantime.
            InvokerMember =
                isCommand && interaction.GuildId is { } guildId && _members.TryGetValue((guildId, interaction.UserId), out var member)
                    ? member.ToSnapshot()
                    : null,
        };
    }

    /// <summary>
    /// The <c>message_reference</c> of the message an interaction answers with (M2-15B, <c>message.mdx</c> « Context Menu Command messages »
    /// and <c>receiving-and-responding.mdx</c>, « Message Interaction Object »): the message a message command ran on, or the message that
    /// holds the component a message component interaction came from, in the channel of the response (so the same <c>guild_id</c>). The deprecated
    /// <c>interaction</c> object takes its place for no other interaction: nothing for a slash or user command, nor for a modal submission
    /// (hypothesis, UR to confirm). Call only under the lock.
    /// </summary>
    private static MessageReferenceValue? ResponseReference(InteractionSnapshot interaction, ChannelEntity channel)
    {
        var targetId = interaction switch
        {
            { Type: InteractionKind.ApplicationCommand, CommandType: MessageCommandType } => interaction.TargetId,
            { Type: InteractionKind.MessageComponent } => interaction.SourceMessageId,
            _ => null,
        };
        return targetId is { } id ? new MessageReferenceValue(id, channel.Id, channel.GuildId) : null;
    }

    private static InteractionMetadataValue InteractionMetadataOf(InteractionSnapshot interaction) =>
        new(interaction.Id, interaction.Type, interaction.UserId, interaction.Owners)
        {
            TargetUserId = interaction is { Type: InteractionKind.ApplicationCommand, CommandType: UserCommandType }
                ? interaction.TargetId
                : null,
            TargetMessageId = interaction is { Type: InteractionKind.ApplicationCommand, CommandType: MessageCommandType }
                ? interaction.TargetId
                : null,
            InteractedMessageId = interaction.Type == InteractionKind.MessageComponent ? interaction.SourceMessageId : null,
        };

    // CHAT_INPUT_COMMAND (20) for a slash command, CONTEXT_MENU_COMMAND (23) for a user or message command, DEFAULT otherwise (message.mdx).
    private static int ResponseMessageType(InteractionSnapshot interaction) =>
        interaction.Type switch
        {
            InteractionKind.ApplicationCommand when interaction.CommandType == ChatInputCommandType => 20,
            InteractionKind.ApplicationCommand => 23,
            _ => 0,
        };

    /// <summary>
    /// Finds the channel a command (or a modal named by the request alone) is invoked in, with its guild and the place it is (ADR 0007, amendment
    /// 07D, § 1): the guild installation is read in the state (the application is installed in the guild, with or without its bot user, or it is the
    /// DM with the bot), the user one is what the request says. A place without any installation is refused, and so is a guild channel that holds
    /// no messages. Call only under the lock.
    /// </summary>
    /// <param name="channelId">The channel.</param>
    /// <param name="installer">The invoking user when they installed the application (<c>WithUserInstall()</c>), otherwise <see langword="null"/>.</param>
    /// <exception cref="InvalidOperationException">The channel does not exist, or Discord would deliver no such interaction there.</exception>
    private (ChannelEntity Channel, GuildEntity? Guild, InteractionPlace Place) ResolveInteractionChannelUnderLock(
        ulong channelId,
        ulong? installer
    )
    {
        var (channel, guild) = FindInteractionChannelUnderLock(channelId);
        var owners = new InteractionOwners(GuildInstallationUnderLock(channel), installer);
        if (owners.IsEmpty)
        {
            throw new InvalidOperationException(
                guild is null
                    ? $"The channel {channelId} is {(channel.Kind == ChannelKind.GroupDm ? "a group DM" : "a DM between two users, without the bot")}: "
                        + "only an application the user installed receives interactions there. Call WithUserInstall() on the request."
                    : $"The channel {channelId} belongs to the guild {guild.Id}, where the application is not installed: Discord only delivers this interaction "
                        + "to an application the user installed. Seed the guild with the bot, add it with guild.Member(discord.ApplicationId), install the "
                        + "application with guild.InstallApplication(), or call WithUserInstall() on the request."
            );
        }

        CheckTakesInteractions(channel);
        return (channel, guild, new InteractionPlace(InteractionContextOf(channel), owners));
    }

    // An interaction first runs what is due, like any operation on a channel: its channel, the channels of its options and the messages it
    // resolves may show a poll or a thread.
    private (ChannelEntity Channel, GuildEntity? Guild) FindInteractionChannelUnderLock(ulong channelId)
    {
        if (!_channels.TryGetValue(channelId, out var channel))
        {
            throw new InvalidOperationException($"The channel {channelId} does not exist in this fake.");
        }

        DateTimeOffset? now = null;
        RunDeadlinesOfChannelUnderLock(channelId, ref now);
        return (channel, channel.GuildId is { } guildId ? _guilds[guildId] : null);
    }

    /// <summary>
    /// The guild installation a channel has now: its guild while the application is installed there, with or without its bot user (ADR 0004,
    /// amendment 04L, § 3), zero for the DM with the bot (<see cref="IsBotDm"/>), <see langword="null"/> for a guild where it is not installed, a
    /// group DM and a DM between two users (ADR 0014, amendment 14B). Call only under the lock.
    /// </summary>
    private ulong? GuildInstallationUnderLock(ChannelEntity channel) =>
        channel.GuildId is { } guildId
            ? _access.IsApplicationInstalled(_guilds[guildId])
                ? guildId
                : null
            : IsBotDm(channel)
                ? 0
                : null;

    private static int InteractionContextOf(ChannelEntity channel) =>
        channel.GuildId is not null ? GuildInteractionContext
        : IsBotDm(channel) ? BotDmInteractionContext
        : PrivateChannelInteractionContext;

    // An interaction happens where messages can be sent, and never in an archived thread: documented for the commands (threads.mdx, "Active &
    // Archived Threads"), extended to the components and the modals (hypothesis T28). Call only under the lock, after the archiving pass.
    private static void CheckTakesInteractions(ChannelEntity channel)
    {
        if (channel.Thread is { Archived: true })
        {
            throw new InvalidOperationException(
                $"The thread {channel.Id} is archived: Discord takes no interaction in an archived thread. Unarchive it first, with "
                    + "thread.Unarchive() or by sending a message in it. A thread archives itself after its auto-archive duration without a message."
            );
        }

        if (channel.GuildId is not null && !ChannelTraits.Of(channel.Kind).IsMessageable)
        {
            throw new InvalidOperationException(
                $"The channel {channel.Id} is a {channel.Kind} channel: an interaction can only happen where messages can be sent."
            );
        }
    }

    private (UserEntity User, MemberEntity? Member) ResolveInvokerUnderLock(
        ulong userId,
        ulong botId,
        ChannelEntity channel,
        GuildEntity? guild
    )
    {
        if (!_users.TryGetValue(userId, out var user))
        {
            throw new InvalidOperationException($"The user {userId} does not exist in this fake.");
        }

        if (userId == botId)
        {
            throw new InvalidOperationException(
                "The bot cannot invoke an interaction: it is the recipient of interactions, not their author."
            );
        }

        if (guild is not null)
        {
            return _members.TryGetValue((guild.Id, userId), out var member)
                ? (user, member)
                : throw new InvalidOperationException(
                    $"The user {userId} is not a member of the guild {guild.Id} of the channel {channel.Id}."
                );
        }

        return channel.RecipientIds.Contains(userId)
            ? (user, null)
            : throw new InvalidOperationException($"The user {userId} is not a participant of the DM channel {channel.Id}.");
    }

    private static void ValidateOptionNames(ImmutableArray<InteractionOptionInput> options)
    {
        if (options.Length > MaxOptions)
        {
            throw new InvalidOperationException($"A command has at most {MaxOptions} options; the request has {options.Length}.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            if (!names.Add(option.Name))
            {
                throw new InvalidOperationException($"The option '{option.Name}' is given more than once.");
            }
        }
    }

    private InteractionResolved ResolveOptionsUnderLock(
        ImmutableArray<InteractionOptionInput> options,
        ChannelEntity channel,
        GuildEntity? guild,
        MemberEntity? invoker,
        ulong userPermissions,
        ulong? channelAppPermissions
    )
    {
        var users = new List<UserSnapshot>();
        var members = new List<ResolvedMember>();
        var roles = new List<RoleSnapshot>();
        var channels = new List<ResolvedChannel>();

        void AddUser(UserEntity user)
        {
            if (users.Any(existing => existing.Id == user.Id))
            {
                return;
            }

            users.Add(user.ToSnapshot());
            if (guild is not null && _members.TryGetValue((guild.Id, user.Id), out var member))
            {
                members.Add(new ResolvedMember(member.ToSnapshot(), ChannelPermissionsUnderLock(guild, channel, member)));
            }
        }

        void AddRole(RoleEntity role)
        {
            if (roles.All(existing => existing.Id != role.Id))
            {
                roles.Add(role.ToSnapshot());
            }
        }

        foreach (var option in options)
        {
            switch (option.Type)
            {
                case InteractionOptionType.User:
                    AddUser(
                        _users.TryGetValue(option.Id, out var user)
                            ? user
                            : throw new InvalidOperationException(
                                $"The user {option.Id} of the option '{option.Name}' does not exist in this fake."
                            )
                    );
                    break;

                case InteractionOptionType.Role:
                    AddRole(
                        FindGuildRoleUnderLock(option, guild)
                            ?? throw new InvalidOperationException(
                                guild is null
                                    ? $"The option '{option.Name}' names a role, but a DM has no roles."
                                    : $"The role {option.Id} of the option '{option.Name}' is not a role of the guild {guild.Id}."
                            )
                    );
                    break;

                case InteractionOptionType.Mentionable:
                    if (_users.TryGetValue(option.Id, out var mentioned))
                    {
                        AddUser(mentioned);
                    }
                    else
                    {
                        AddRole(
                            FindGuildRoleUnderLock(option, guild)
                                ?? throw new InvalidOperationException(
                                    $"The mentionable {option.Id} of the option '{option.Name}' is neither a user of this fake nor a role of the interaction's guild."
                                )
                        );
                    }

                    break;

                case InteractionOptionType.Channel:
                    var target =
                        _channels.TryGetValue(option.Id, out var found)
                        && (guild is null ? found.Id == channel.Id : found.GuildId == guild.Id)
                            ? found
                            : throw new InvalidOperationException(
                                guild is null
                                    ? $"The channel {option.Id} of the option '{option.Name}' cannot be chosen from the DM channel {channel.Id}."
                                    : $"The channel {option.Id} of the option '{option.Name}' is not a channel of the guild {guild.Id}."
                            );
                    if (channels.All(existing => existing.Channel.Id != target.Id))
                    {
                        // In a guild, the values are those of the chosen channel; in a DM they are the fixed ones of the invocation.
                        channels.Add(
                            guild is not null && invoker is not null
                                ? new ResolvedChannel(
                                    target.ToSnapshot(),
                                    ChannelPermissionsUnderLock(guild, target, invoker),
                                    BotChannelPermissionsUnderLock(guild, target)
                                )
                                : new ResolvedChannel(target.ToSnapshot(), userPermissions, channelAppPermissions)
                        );
                    }

                    break;
            }
        }

        return new InteractionResolved([.. users], [.. members], [.. roles], [.. channels], []);
    }

    private RoleEntity? FindGuildRoleUnderLock(InteractionOptionInput option, GuildEntity? guild) =>
        guild is not null && _roles.TryGetValue(option.Id, out var role) && role.GuildId == guild.Id ? role : null;

    /// <summary>
    /// Projects the guild of an interaction as the bot's Gateway cache knows it (M2-10): the <see cref="GuildProjection"/> a
    /// <c>GUILD_CREATE</c> of this guild is written from (ADR 0009, § 5), taken in one go under the lock. The direct path calls
    /// it at execution, once the interaction is created, never under the lock of that commit (NetCord's cache is not tied to the payload).
    /// Not a pure read: like every projection it first runs what is due (the end of the polls, the archival of the threads of the guild), and
    /// may publish the facts of both.
    /// </summary>
    /// <param name="guildId">The guild of the interaction.</param>
    /// <returns>The complete guild, or <see langword="null"/> when the guild is gone or the bot is no longer one of its members.</returns>
    internal GuildProjection? ProjectInteractionGuild(ulong guildId)
    {
        lock (_gate)
        {
            if (_botId is not { } botId || !_guilds.TryGetValue(guildId, out var guild) || !_members.ContainsKey((guildId, botId)))
            {
                return null;
            }

            DateTimeOffset? now = null;
            RunDeadlinesUnderLock(guild, ref now);
            return ProjectGuildUnderLock(guild, botId);
        }
    }

    /// <summary>
    /// Builds a deterministic token, unique in this fake (it embeds the interaction ID) and limited to <c>[A-Za-z0-9_-]</c>: the base64url
    /// form of <c>interaction:{id}:{ordinal}</c>, like the shape of Discord's tokens. The fake finds it through an index, never by decoding it.
    /// </summary>
    private static string CreateInteractionToken(ulong id, long ordinal)
    {
        var raw = string.Create(CultureInfo.InvariantCulture, $"interaction:{id}:{ordinal}");
        return Convert.ToBase64String(Encoding.ASCII.GetBytes(raw)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
