using System.Collections.Immutable;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace Enx.NetCord.Testing.State;

// The interaction as a resource of the state (ADR 0007, § 6): created by one mutation, indexed by ID and by token, never purged.

/// <summary>How an interaction reaches the bot (ADR 0007, § 3); carried by <see cref="InteractionCreated"/> so the Gateway dispatches only its own.</summary>
internal enum InteractionDelivery
{
    /// <summary>The direct path: the test runs the handler itself.</summary>
    Direct = 0,

    /// <summary>An <c>INTERACTION_CREATE</c> dispatch to a connected Gateway client (M3-08).</summary>
    Gateway = 1,

    /// <summary>A signed POST to the bot's HTTP endpoint (M5-02).</summary>
    Http = 2,
}

/// <summary>
/// The installations that authorize an interaction, or a message it created (<c>authorizing_integration_owners</c>; ADR 0007, amendment 07D). At
/// least one of the two is set. The <c>"0"</c> key of a guild is only written when the application is installed there as the interaction is
/// created, with or without its bot user (ADR 0004, amendment 04L).
/// </summary>
/// <param name="GuildInstall">The owner of the guild installation (key <c>"0"</c>): the guild, or zero in a DM with the bot; <see langword="null"/> when the key is absent.</param>
/// <param name="UserInstall">The user whose installation authorizes (key <c>"1"</c>), or <see langword="null"/> when the key is absent.</param>
internal readonly record struct InteractionOwners(ulong? GuildInstall, ulong? UserInstall)
{
    /// <summary>Gets whether no installation is left: nothing would authorize the interaction.</summary>
    internal bool IsEmpty => GuildInstall is null && UserInstall is null;
}

/// <summary>Where an interaction happens, before its command narrows the installations (ADR 0007, amendment 07D, § 1).</summary>
/// <param name="Context">The interaction context: <c>0</c> (<c>GUILD</c>), <c>1</c> (<c>BOT_DM</c>) or <c>2</c> (<c>PRIVATE_CHANNEL</c>).</param>
/// <param name="Owners">The installations this place and the request allow.</param>
internal readonly record struct InteractionPlace(int Context, InteractionOwners Owners);

/// <summary>Discord application command option types (<c>ApplicationCommandOptionType</c>), as the state stores them.</summary>
internal static class InteractionOptionType
{
    internal const int SubCommand = 1;
    internal const int SubCommandGroup = 2;
    internal const int String = 3;
    internal const int Integer = 4;
    internal const int Boolean = 5;
    internal const int User = 6;
    internal const int Channel = 7;
    internal const int Role = 8;
    internal const int Mentionable = 9;
    internal const int Number = 10;
    internal const int Attachment = 11;
}

/// <summary>A file the test attaches to an attachment option; the fake keeps the bytes with the interaction.</summary>
/// <param name="FileName">The file name.</param>
/// <param name="Content">A copy of the content.</param>
/// <param name="ContentType">The media type, or <see langword="null"/> when unknown.</param>
internal sealed record InteractionUpload(string FileName, ImmutableArray<byte> Content, string? ContentType);

/// <summary>
/// One value option of a slash command, as the request states it. Exactly the field of its <see cref="Type"/> is meaningful:
/// <see cref="String"/>, <see cref="Integer"/>, <see cref="Number"/>, <see cref="Boolean"/>, <see cref="Id"/> (user, channel, role,
/// mentionable) or <see cref="Upload"/> (attachment, whose <see cref="Id"/> the creation allocates). The option an autocompletion is
/// typed in is <see cref="Focused"/>: its partial input is in <see cref="String"/>, whatever its <see cref="Type"/>.
/// </summary>
/// <param name="Name">The option name.</param>
/// <param name="Type">The option type, one of <see cref="InteractionOptionType"/>.</param>
internal sealed record InteractionOptionInput(string Name, int Type)
{
    /// <summary>Gets whether the user is typing in this option (<c>focused</c>, autocompletion only); its partial input is <see cref="String"/>.</summary>
    internal bool Focused { get; init; }

    internal string? String { get; init; }

    internal long Integer { get; init; }

    internal double Number { get; init; }

    internal bool Boolean { get; init; }

    internal ulong Id { get; init; }

    internal InteractionUpload? Upload { get; init; }
}

/// <summary>A slash command invocation, or the autocompletion of one, to materialize (ADR 0007, § 1).</summary>
/// <param name="CommandName">The command name.</param>
/// <param name="GroupName">The subcommand group, or <see langword="null"/>.</param>
/// <param name="SubcommandName">The subcommand, or <see langword="null"/>.</param>
/// <param name="UserId">The invoking user.</param>
/// <param name="ChannelId">The channel the command is invoked in.</param>
/// <param name="Locale">The invoking user's locale.</param>
/// <param name="Options">The value options of the leaf (the subcommand when there is one), in order.</param>
/// <param name="Delivery">How the interaction reaches the bot.</param>
internal sealed record CreateSlashCommandInput(
    string CommandName,
    string? GroupName,
    string? SubcommandName,
    ulong UserId,
    ulong ChannelId,
    string Locale,
    ImmutableArray<InteractionOptionInput> Options,
    InteractionDelivery Delivery
)
{
    /// <summary>
    /// Gets whether the command is being typed (<c>APPLICATION_COMMAND_AUTOCOMPLETE</c>, type 4) rather than sent (type 2); exactly one
    /// option is then <see cref="InteractionOptionInput.Focused"/>.
    /// </summary>
    internal bool IsAutocomplete { get; init; }

    /// <summary>Gets whether the invoking user installed the application (<c>WithUserInstall()</c>, ADR 0007, amendment 07D).</summary>
    internal bool UserInstall { get; init; }
}

/// <summary>A user command invocation to materialize (<c>USER</c>, ADR 0007, § 1).</summary>
/// <param name="CommandName">The command name.</param>
/// <param name="UserId">The invoking user.</param>
/// <param name="ChannelId">The channel the command is invoked in.</param>
/// <param name="TargetUserId">The user the command targets (<c>target_id</c>).</param>
/// <param name="Locale">The invoking user's locale.</param>
/// <param name="Delivery">How the interaction reaches the bot.</param>
internal sealed record CreateUserCommandInput(
    string CommandName,
    ulong UserId,
    ulong ChannelId,
    ulong TargetUserId,
    string Locale,
    InteractionDelivery Delivery
)
{
    /// <summary>Gets whether the invoking user installed the application (<c>WithUserInstall()</c>, ADR 0007, amendment 07D).</summary>
    internal bool UserInstall { get; init; }
}

/// <summary>A message command invocation to materialize (<c>MESSAGE</c>, ADR 0007, § 1); the channel is the message's.</summary>
/// <param name="CommandName">The command name.</param>
/// <param name="UserId">The invoking user.</param>
/// <param name="TargetMessageId">The message the command targets (<c>target_id</c>).</param>
/// <param name="Locale">The invoking user's locale.</param>
/// <param name="Delivery">How the interaction reaches the bot.</param>
internal sealed record CreateMessageCommandInput(
    string CommandName,
    ulong UserId,
    ulong TargetMessageId,
    string Locale,
    InteractionDelivery Delivery
)
{
    /// <summary>Gets whether the invoking user installed the application (<c>WithUserInstall()</c>, ADR 0007, amendment 07D).</summary>
    internal bool UserInstall { get; init; }
}

/// <summary>An attachment of an attachment option, with its allocated ID.</summary>
/// <param name="Id">The attachment ID.</param>
/// <param name="Upload">The file.</param>
internal sealed record InteractionAttachment(ulong Id, InteractionUpload Upload);

/// <summary>A member resolved by an option, with their permissions in the interaction's channel.</summary>
/// <param name="Member">The membership.</param>
/// <param name="Permissions">The permission bits.</param>
internal sealed record ResolvedMember(MemberSnapshot Member, ulong Permissions);

/// <summary>A channel resolved by an option, with the invoking user's and the bot user's permissions in it.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Permissions">The invoking user's permission bits.</param>
/// <param name="AppPermissions">
/// The bot user's permission bits, whatever the installations of the interaction (<c>resources/channel.mdx</c>), or <see langword="null"/>
/// when it is not a member of the guild (<c>change-log.mdx</c>, 2026-07-16) and for a private channel.
/// </param>
internal sealed record ResolvedChannel(ChannelSnapshot Channel, ulong Permissions, ulong? AppPermissions);

/// <summary>
/// The message a message command targets, as the message routes would return it, with the users its projection names (author and mentions,
/// of the replied-to message too), read in the same lock: the payload is projected without the state.
/// </summary>
/// <param name="Message">The message.</param>
/// <param name="Users">The users the message names.</param>
internal sealed record ResolvedMessage(MessageSnapshot Message, ImmutableArray<UserSnapshot> Users);

/// <summary>
/// The entities the options or the target name (<c>data.resolved</c>), each listed once, in order of first mention: the users, members, roles,
/// channels and attachments of a slash command's options; the target user (and member) of a user command; the target message of a message
/// command.
/// </summary>
internal sealed record InteractionResolved(
    ImmutableArray<UserSnapshot> Users,
    ImmutableArray<ResolvedMember> Members,
    ImmutableArray<RoleSnapshot> Roles,
    ImmutableArray<ResolvedChannel> Channels,
    ImmutableArray<InteractionAttachment> Attachments
)
{
    /// <summary>Gets the target message of a message command (<c>resolved.messages</c>).</summary>
    internal ImmutableArray<ResolvedMessage> Messages { get; init; } = [];

    internal bool IsEmpty =>
        Users.IsEmpty && Members.IsEmpty && Roles.IsEmpty && Channels.IsEmpty && Attachments.IsEmpty && Messages.IsEmpty;
}

/// <summary>A detached interaction (ADR 0007, § 6). Its token is never shown to the test: the bot reads it on the NetCord object.</summary>
internal sealed record InteractionSnapshot(
    ulong Id,
    string Token,
    int Type,
    int CommandType,
    ulong CommandId,
    string CommandName,
    string? GroupName,
    string? SubcommandName,
    ulong UserId,
    ulong ChannelId,
    ulong? GuildId,
    string Locale,
    InteractionDelivery Delivery,
    DateTimeOffset CreatedAt,
    long Ordinal
)
{
    /// <summary>Gets the interaction context (<c>context</c>): <c>0</c> in a guild, <c>1</c> in the DM with the bot, <c>2</c> in any other private channel.</summary>
    internal required int Context { get; init; }

    /// <summary>
    /// Gets the installations that authorize the interaction, as written in <c>authorizing_integration_owners</c>: those of its place that its
    /// command allows, or those of its message or opener that still hold. Fixed at creation, whatever the bot does afterwards.
    /// </summary>
    internal required InteractionOwners Owners { get; init; }

    /// <summary>
    /// Gets the root <c>app_permissions</c>, the value sent with the interaction. Fixed at creation and never computed again: it judges the
    /// mentions and the external emojis of what the interaction writes, by its callback or its token, as long as the token lives (ADR 0019,
    /// § 2 and amendment 19B).
    /// </summary>
    internal required ulong AppPermissions { get; init; }

    /// <summary>
    /// Gets whether the messages the interaction creates keep their <c>tts</c>. Fixed at creation, as <see cref="AppPermissions"/>, which cannot
    /// say it: without the bot user, that value is cut to bits that do not include <c>SEND_TTS_MESSAGES</c>.
    /// </summary>
    internal required bool MaySendTts { get; init; }

    /// <summary>
    /// Gets whether every message created in response is ephemeral, whatever its flags say (M2-13E): the application is not installed in the
    /// guild and the invoking user may not post publicly with it. Fixed at creation, as <c>app_permissions</c> is.
    /// </summary>
    internal bool ForcesEphemeral { get; init; }

    /// <summary>
    /// Gets the message holding the component of a component interaction, or of the component that opened a submitted modal (callbacks 6 and 7
    /// act on it), or <see langword="null"/>.
    /// </summary>
    internal ulong? SourceMessageId { get; init; }

    /// <summary>Gets the <c>custom_id</c> of a component or of a submitted modal, or <see langword="null"/> for a command.</summary>
    internal string? CustomId { get; init; }

    /// <summary>Gets the user or message a user or message command targets (<c>data.target_id</c>), or <see langword="null"/>.</summary>
    internal ulong? TargetId { get; init; }

    /// <summary>
    /// Gets the guild of the registered guild command the interaction invokes (<c>data.guild_id</c>), or <see langword="null"/> for a global
    /// or ad hoc command, a component or a modal submission.
    /// </summary>
    internal ulong? CommandGuildId { get; init; }

    /// <summary>
    /// Gets the interaction that opened the modal a modal submission submits (the one that answered with a callback 9), or
    /// <see langword="null"/> for any other interaction and for a modal named by the request alone (M2-15).
    /// </summary>
    internal ulong? OpenedInteractionId { get; init; }
}

/// <summary>
/// Everything the interaction payload is projected from, taken under the lock of the creating commit: the interaction, the invoking
/// user and their membership, the channel (and, for a DM, its recipients), the guild, the computed permissions, the leaf options
/// (attachment IDs assigned) and the resolved entities. The three delivery paths project the same bytes from it (ADR 0007, § 2).
/// </summary>
internal sealed record InteractionCreation(
    InteractionSnapshot Interaction,
    UserSnapshot User,
    MemberSnapshot? Member,
    ulong UserPermissions,
    ChannelSnapshot Channel,
    ImmutableArray<UserSnapshot> ChannelRecipients,
    GuildSnapshot? Guild,
    ImmutableArray<InteractionOptionInput> Options,
    InteractionResolved Resolved
)
{
    /// <summary>
    /// Gets the <c>app_permissions</c> of the interaction's partial channel: the bot user's, as for a <see cref="ResolvedChannel"/>, or
    /// <see langword="null"/> when it is not a member of the guild and outside a guild. <see cref="InteractionSnapshot.AppPermissions"/> is the root value.
    /// </summary>
    internal required ulong? ChannelAppPermissions { get; init; }

    /// <summary>
    /// Gets the message of a component, or of the component that opened a submitted modal (<c>message</c>), with the users its projection
    /// names, or <see langword="null"/>.
    /// </summary>
    internal ResolvedMessage? SourceMessage { get; init; }

    /// <summary>Gets the <c>data</c> of a message component interaction, or <see langword="null"/>.</summary>
    internal ComponentInteractionData? Component { get; init; }

    /// <summary>Gets the <c>data</c> of a modal submit interaction, or <see langword="null"/>; its file uploads take their IDs from <see cref="Options"/>.</summary>
    internal ModalSubmitData? ModalSubmit { get; init; }
}

/// <summary>
/// An interaction was created (ADR 0007, § 6). The Gateway turns only those of <see cref="InteractionDelivery.Gateway"/> into
/// <c>INTERACTION_CREATE</c> (M3-08); going through the ordered flow guarantees the bot sees earlier facts first.
/// </summary>
internal sealed record InteractionCreated(long Number, InteractionCreation Creation) : StateChange(Number);

internal sealed class InteractionEntity(
    InteractionSnapshot snapshot,
    ImmutableArray<InteractionOptionInput> options,
    ImmutableArray<InteractionAttachment> attachments
)
{
    internal InteractionSnapshot Snapshot { get; } = snapshot;

    internal ulong Id => Snapshot.Id;

    /// <summary>Gets the leaf options as stated, attachment IDs assigned.</summary>
    internal ImmutableArray<InteractionOptionInput> Options { get; } = options;

    /// <summary>Gets the attached files, kept for the life of the fake (a fake CDN would serve them).</summary>
    internal ImmutableArray<InteractionAttachment> Attachments { get; } = attachments;

    /// <summary>Gets or sets the accepted initial response; <see langword="null"/> until the interaction is acknowledged.</summary>
    internal InteractionCallbackValue? Callback { get; set; }

    /// <summary>Gets or sets the ID of the original response (the message of a callback 4 or 5, the component's message for 6 and 7).</summary>
    internal ulong? ResponseMessageId { get; set; }

    /// <summary>
    /// Gets the IDs of the followup messages, in creation order (M2-03). An ID stays once its message is deleted, with the message or with its
    /// channel: it then designates nothing, and the snapshot lists only the followups that still exist. The first followup after a callback 5
    /// edits the loading message instead of creating one, so it is not listed here.
    /// </summary>
    internal List<ulong> FollowupIds { get; } = [];

    /// <summary>Gets or sets the modal shown by a callback 9.</summary>
    internal InteractionModalValue? Modal { get; set; }

    /// <summary>Gets or sets the choices of a callback 8.</summary>
    internal ImmutableArray<AutocompleteChoiceValue>? Choices { get; set; }

    /// <summary>
    /// Gets every refused initial response, in the order they were refused, whoever decided it: a rule of the state, the REST pipeline
    /// before the state was reached, or the inline entry (ADR 0007, amendment 07B, § 5). It is the only source of
    /// <c>InteractionResult.RejectedCallbacks</c>. An observation of the test, not state: no handler of <c>Rest/</c> and no part of the
    /// Gateway reads it, it decides no rule, it has no bound, and adding to it publishes no change.
    /// </summary>
    internal List<InteractionCallbackRefusalRecord> RefusedAttempts { get; } = [];

    /// <summary>
    /// Gets the exceptions of the handlers that received this interaction through the Gateway, in the order NetCord logged them (ADR 0009,
    /// amendment 09D). An observation of the test like <see cref="RefusedAttempts"/>: no handler of <c>Rest/</c> and no part of the Gateway reads
    /// it, it decides no rule, it has no bound, and adding to it publishes no change.
    /// </summary>
    internal List<InteractionHandlerFault> HandlerFaults { get; } = [];

    /// <summary>
    /// Gets the delivery to the HTTP endpoint of the bot, in progress from the creation (ADR 0010, § 3), or <see langword="null"/> for the other
    /// paths: the direct one, its HTTP transport included, and the Gateway one are never being delivered.
    /// </summary>
    internal HttpInteractionDelivery? HttpDelivery { get; } =
        snapshot.Delivery == InteractionDelivery.Http ? new HttpInteractionDelivery() : null;
}

/// <summary>An exception a handler of a connected client threw while it handled an interaction (ADR 0009, amendment 09D).</summary>
/// <param name="SessionNumber">The order, in the fake, of the Gateway session the interaction was dispatched to.</param>
/// <param name="Exception">The exception, captured when it was recorded: thrown again, it keeps its instance and its stack trace.</param>
internal sealed record InteractionHandlerFault(long SessionNumber, ExceptionDispatchInfo Exception);

// ----- Initial response (ADR 0007, § 3 to 6) ---------------------------------------------------------------------------------

/// <summary>Discord interaction callback types (<c>InteractionCallbackTypes</c> of the spec), as the state stores them.</summary>
internal static class InteractionCallbackKind
{
    internal const int Pong = 1;
    internal const int ChannelMessageWithSource = 4;
    internal const int DeferredChannelMessageWithSource = 5;
    internal const int DeferredUpdateMessage = 6;
    internal const int UpdateMessage = 7;
    internal const int AutocompleteResult = 8;
    internal const int Modal = 9;
    internal const int LaunchActivity = 12;
    internal const int SocialLayerSkuPurchaseEligibility = 13;
}

/// <summary>Discord interaction types (<c>InteractionTypes</c> of the spec).</summary>
internal static class InteractionKind
{
    internal const int Ping = 1;
    internal const int ApplicationCommand = 2;
    internal const int MessageComponent = 3;
    internal const int Autocomplete = 4;
    internal const int ModalSubmit = 5;
}

/// <summary>
/// The message part of a callback 4, 5 or 7 (<c>IncomingWebhookInteractionRequest</c>, <c>IncomingWebhookUpdateForInteractionCallbackRequestPartial</c>),
/// as validated. For a callback 7 the absent fields stay unchanged (<see cref="ChangeContent"/>, <see cref="Embeds"/> <see langword="null"/>,
/// <see cref="RetainedAttachments"/> <see langword="null"/>, <see cref="Components"/> <see langword="null"/>). Components are kept as
/// normalized JSON (<see cref="MessageComponents"/>).
/// </summary>
/// <param name="Content">The content, or <see langword="null"/>.</param>
/// <param name="ChangeContent">Whether <c>content</c> was sent (a callback 7 only changes what is sent).</param>
/// <param name="Tts">Whether the message is text-to-speech.</param>
/// <param name="Flags">The flags sent, or <see langword="null"/>.</param>
/// <param name="Embeds">The embeds, or <see langword="null"/> when <c>embeds</c> was not sent.</param>
/// <param name="AllowedMentions">The allowed mentions, or <see langword="null"/> for the default of the message written (<see cref="AllowedMentionsValue"/>).</param>
/// <param name="Attachments">The uploaded files, in index order.</param>
/// <param name="RetainedAttachments">The existing attachments to keep (callback 7), or <see langword="null"/> when <c>attachments</c> was not sent.</param>
internal sealed record InteractionMessageData(
    string? Content,
    bool ChangeContent,
    bool Tts,
    int? Flags,
    IReadOnlyList<EmbedValue>? Embeds,
    AllowedMentionsValue? AllowedMentions,
    IReadOnlyList<NewAttachment> Attachments,
    IReadOnlyList<RetainedAttachment>? RetainedAttachments
)
{
    /// <summary>Gets the normalized components, or <see langword="null"/> when <c>components</c> was not sent (or was <c>null</c>).</summary>
    internal JsonElement? Components { get; init; }

    /// <summary>Gets the poll of a callback 4, or <see langword="null"/>. A callback 5 has no message yet and a callback 7 never adds a poll.</summary>
    internal PollInput? Poll { get; init; }
}

/// <summary>A choice of a callback 8; <see cref="Value"/> is the detached JSON string or number.</summary>
/// <param name="Name">The name shown to the user.</param>
/// <param name="NameLocalizations">The localized names, or <see langword="null"/>.</param>
/// <param name="Value">The value.</param>
internal sealed record AutocompleteChoiceValue(string Name, ImmutableDictionary<string, string>? NameLocalizations, JsonElement Value);

/// <summary>The modal of a callback 9; <see cref="Components"/> is the detached JSON array, not modeled further.</summary>
/// <param name="CustomId">The modal custom ID.</param>
/// <param name="Title">The title.</param>
/// <param name="Components">The components.</param>
internal sealed record InteractionModalValue(string CustomId, string Title, JsonElement Components);

/// <summary>
/// An initial response to an interaction, after structural validation. Both entries of ADR 0007, § 3 build it: the REST callback route
/// (with the route token, checked against the interaction's) and the inline entry of an HTTP interaction (bound to its interaction,
/// <see cref="Token"/> <see langword="null"/>).
/// </summary>
/// <param name="InteractionId">The interaction ID.</param>
/// <param name="Token">The token of the route, or <see langword="null"/> for the inline entry.</param>
/// <param name="Type">The callback type, one of <see cref="InteractionCallbackKind"/>.</param>
/// <param name="Data">The detached <c>data</c> object, or <see langword="null"/> when none (or <c>null</c>) was sent.</param>
/// <param name="Entry">The entry that received the response.</param>
internal sealed record InteractionCallbackInput(
    ulong InteractionId,
    string? Token,
    int Type,
    JsonElement? Data,
    InteractionCallbackEntry Entry
)
{
    /// <summary>Gets the message of a callback 4, 5 or 7.</summary>
    internal InteractionMessageData? Message { get; init; }

    /// <summary>Gets the choices of a callback 8.</summary>
    internal ImmutableArray<AutocompleteChoiceValue>? Choices { get; init; }

    /// <summary>Gets the modal of a callback 9.</summary>
    internal InteractionModalValue? Modal { get; init; }
}

/// <summary>The accepted initial response, as the interaction keeps it.</summary>
/// <param name="Type">The callback type.</param>
/// <param name="Data">The detached <c>data</c>, or <see langword="null"/>.</param>
/// <param name="At">The instant the mutation read.</param>
/// <param name="IsDeferred">Whether the response acknowledges now and completes later (5 and 6).</param>
/// <param name="IsEphemeral">Whether the response message is visible only to the invoking user.</param>
/// <param name="Entry">The entry that received it.</param>
internal sealed record InteractionCallbackValue(
    int Type,
    JsonElement? Data,
    DateTimeOffset At,
    bool IsDeferred,
    bool IsEphemeral,
    InteractionCallbackEntry Entry
);

/// <summary>Why the state refused an initial response (ADR 0007, § 5, checked in this order).</summary>
internal enum InteractionCallbackRefusal
{
    /// <summary>No interaction has this ID, or the token is not its own: <c>10062</c>.</summary>
    UnknownInteraction,

    /// <summary>The 3-second deadline has passed: <c>10062</c>.</summary>
    Expired,

    /// <summary>The interaction already has an initial response: <c>40060</c>.</summary>
    AlreadyAcknowledged,

    /// <summary>The callback type is not allowed for the interaction type: <c>50035</c>.</summary>
    CallbackTypeNotAllowed,

    /// <summary>The message of the component (callbacks 6 and 7) does not exist (any more): <c>10008</c>.</summary>
    UnknownMessage,

    /// <summary>The channel of the interaction was deleted before the response (callbacks 4 and 5): <c>10003</c> (hypothesis).</summary>
    UnknownChannel,

    /// <summary>A callback 7 would leave the message with no content, embed, attachment or component: <c>50006</c>, as an edit.</summary>
    EmptyMessage,

    /// <summary>
    /// The components of a callback 7 do not fit the top level of the message it updates (a sixth action row, a component that is not an action row,
    /// on a message that is not Components V2; M2-05D): <c>50035</c> on <c>data.components</c>, the detail in
    /// <see cref="InteractionCallbackOutcome.ComponentsRefusal"/>.
    /// </summary>
    InvalidComponents,

    /// <summary>
    /// A callback 7 asks to keep an attachment the message does not have: <c>50035</c> <c>ATTACHMENT_NOT_FOUND</c> on <c>data.attachments.N</c>,
    /// the index in <see cref="InteractionCallbackOutcome.AttachmentIndex"/>.
    /// </summary>
    UnknownAttachment,

    /// <summary>A callback 7 edits a message of a thread archived since the interaction: <c>50083</c>, as any edit (hypothesis T28).</summary>
    ThreadArchived,

    /// <summary>A callback 7 modifies a message with a poll (ADR 0021, § 3): <c>520003</c>, whatever it sends (hypothesis P3, UR-233).</summary>
    CannotEditPollMessage,

    /// <summary>
    /// A callback 4 sends a poll and its message is made ephemeral by the state (<see cref="InteractionSnapshot.ForcesEphemeral"/>): <c>50035</c> on
    /// <c>data.poll</c>, as when the body has the flag (hypothesis P5, UR-233).
    /// </summary>
    EphemeralPoll,
}

/// <summary>
/// A refused initial response, kept with its interaction as a test observation (ADR 0007, amendment 07B, § 5). The refusal of a rule of the
/// state carries its <see cref="Reason"/>, from which status and code are drawn when read (by the table that builds the REST answer, so the
/// result cannot say something else than what the bot was answered); one that never reached the state carries the status and code that were
/// answered.
/// </summary>
/// <param name="Type">The attempted callback type, or <see langword="null"/> when none could be read.</param>
/// <param name="Entry">The entry that received the attempt.</param>
/// <param name="Elapsed">The time elapsed since the interaction was created: the one the refusing rule compared, or the instant of the recording minus the creation.</param>
/// <param name="Reason">The rule of the state that refused, or <see langword="null"/> when the attempt never reached the state.</param>
/// <param name="Status">The HTTP status answered before the state was reached; unused when <paramref name="Reason"/> is set.</param>
/// <param name="Code">The Discord JSON code answered before the state was reached, or zero; unused when <paramref name="Reason"/> is set.</param>
internal sealed record InteractionCallbackRefusalRecord(
    int? Type,
    InteractionCallbackEntry Entry,
    TimeSpan Elapsed,
    InteractionCallbackRefusal? Reason,
    HttpStatusCode Status,
    int Code
);

/// <summary>
/// The outcome of an initial response: accepted (<see cref="Refusal"/> <see langword="null"/>), with what the <c>with_response</c> body needs,
/// or refused, with the reason and the elapsed time the rule compared.
/// </summary>
/// <param name="Interaction">The interaction, or <see langword="null"/> when it is unknown.</param>
/// <param name="Refusal">The reason of a refusal, or <see langword="null"/> when accepted.</param>
/// <param name="Elapsed">The time elapsed since the interaction was created, as read by the mutation (zero for an unknown interaction).</param>
internal sealed record InteractionCallbackOutcome(InteractionSnapshot? Interaction, InteractionCallbackRefusal? Refusal, TimeSpan Elapsed)
{
    /// <summary>Gets the callback types the interaction type allows, for a <see cref="InteractionCallbackRefusal.CallbackTypeNotAllowed"/> refusal.</summary>
    internal ImmutableArray<int> AllowedTypes { get; init; } = [];

    /// <summary>Gets what the state refused of the components, for an <see cref="InteractionCallbackRefusal.InvalidComponents"/> refusal.</summary>
    internal ComponentsRefusal? ComponentsRefusal { get; init; }

    /// <summary>Gets the position of the unknown attachment, for an <see cref="InteractionCallbackRefusal.UnknownAttachment"/> refusal.</summary>
    internal int AttachmentIndex { get; init; }

    /// <summary>Gets the accepted callback.</summary>
    internal InteractionCallbackValue? Callback { get; init; }

    /// <summary>Gets the message the callback created or updated (4, 5, 7) in its new state, or <see langword="null"/>.</summary>
    internal MessageSnapshot? Message { get; init; }

    /// <summary>Gets the ID of the original response after the callback, or <see langword="null"/>.</summary>
    internal ulong? ResponseMessageId { get; init; }

    /// <summary>Gets the activity instance ID of a callback 12, or <see langword="null"/>.</summary>
    internal string? ActivityInstanceId { get; init; }
}

/// <summary>
/// A detached picture of what an interaction produced, read under one lock: the interaction, its accepted response, the original
/// response in its current state, the modal, the choices and every refused initial response, in the order they were refused, whoever
/// decided it (ADR 0007, amendment 07B, § 5).
/// </summary>
/// <param name="Interaction">The interaction.</param>
/// <param name="Callback">The accepted initial response, or <see langword="null"/>.</param>
/// <param name="Response">The original response in its current state, or <see langword="null"/> when none exists (any more).</param>
/// <param name="Modal">The modal of a callback 9, or <see langword="null"/>.</param>
/// <param name="Choices">The choices of a callback 8, or <see langword="null"/>.</param>
/// <param name="RefusedAttempts">The refused initial responses, in order.</param>
internal sealed record InteractionOutcomeSnapshot(
    InteractionSnapshot Interaction,
    InteractionCallbackValue? Callback,
    MessageSnapshot? Response,
    InteractionModalValue? Modal,
    ImmutableArray<AutocompleteChoiceValue>? Choices,
    ImmutableArray<InteractionCallbackRefusalRecord> RefusedAttempts
)
{
    /// <summary>Gets the followup messages that still exist, in their current state and in creation order (M2-03).</summary>
    internal ImmutableArray<MessageSnapshot> Followups { get; init; } = [];

    /// <summary>
    /// Gets the exceptions of the handlers that received the interaction through the Gateway, in the order they were recorded (ADR 0009,
    /// amendment 09D). For the interaction controls only: they do not enter <c>InteractionResult</c>.
    /// </summary>
    internal ImmutableArray<InteractionHandlerFault> HandlerFaults { get; init; } = [];

    /// <summary>
    /// Gets the status the HTTP endpoint of the bot answered with (ADR 0010, § 3), or <see langword="null"/> when it did not, or for another path.
    /// </summary>
    internal HttpStatusCode? EndpointStatusCode { get; init; }
}

// ----- Token-scoped routes: original response and followups (ADR 0007, § 3 and 5; amendment 07B, § 1 to 4) ---------------------------

/// <summary>
/// Why a token-scoped route of an interaction (<c>/webhooks/{webhook_id}/{webhook_token}…</c> with <c>webhook_id</c> = the application) was
/// refused, checked in this order: the webhook, the token, the initial response, then what the route names.
/// </summary>
internal enum InteractionWebhookRefusal
{
    /// <summary>
    /// <c>webhook_id</c> is not the application, so no interaction answers to it: 404 <c>10015</c>. The routes send such a webhook to the
    /// operations of the incoming webhooks instead.
    /// </summary>
    UnknownWebhook,

    /// <summary>No interaction of this fake has the token, or its 15 minutes have passed (ADR 0007, § 5): 401 <c>50027</c>.</summary>
    InvalidToken,

    /// <summary>The interaction has no initial response yet (ADR 0007, § 5): 404 <c>10015</c>.</summary>
    NotAcknowledged,

    /// <summary>A followup is sent after the interaction's channel left the state (amendment 07B, § 4, hypothesis): 404 <c>10003</c>.</summary>
    UnknownChannel,

    /// <summary>
    /// A sixth followup is created for an interaction only a user installation authorizes (ADR 0007, amendment 07D, § 4): 400 <c>40094</c>.
    /// </summary>
    FollowupLimitReached,

    /// <summary>
    /// The message is not one of the interaction (its original response or a followup), does not exist (any more, with its channel too), or the
    /// callback created none (8, 9, 12): 404 <c>10008</c>.
    /// </summary>
    UnknownMessage,

    /// <summary>An edit would leave the message with no content, embed, attachment, component or added poll: 400 <c>50006</c>.</summary>
    EmptyMessage,

    /// <summary>
    /// The components of an edit do not fit the top level of the message (a sixth action row, a component that is not an action row, on a message
    /// that is not Components V2; M2-05D): 400 <c>50035</c> on <c>components</c>, the detail in <see cref="InteractionWebhookOutcome.ComponentsRefusal"/>.
    /// </summary>
    InvalidComponents,

    /// <summary>
    /// An edit asks to keep an attachment the message does not have: 400 <c>50035</c> <c>ATTACHMENT_NOT_FOUND</c> on <c>attachments.N</c>, the
    /// index in <see cref="InteractionWebhookOutcome.AttachmentIndex"/>.
    /// </summary>
    UnknownAttachment,

    /// <summary>An edit of a message, not ephemeral, of a thread archived since the interaction: 400 <c>50083</c> (hypothesis T28).</summary>
    ThreadArchived,

    /// <summary>An edit of a message with a poll (ADR 0021, § 3): 400 <c>520003</c>, whatever it sends (hypothesis P3, UR-233).</summary>
    CannotEditPollMessage,

    /// <summary>
    /// A poll would be part of an ephemeral message: a followup the state makes ephemeral, or what completes an ephemeral callback 5: 400
    /// <c>50035</c> on <c>poll</c> (hypothesis P5, UR-233).
    /// </summary>
    EphemeralPoll,
}

/// <summary>
/// The message part of a followup (<c>IncomingWebhookRequestPartial</c>) or of an edit through the token (<c>IncomingWebhookUpdateRequestPartial</c>),
/// as validated. For an edit the absent fields stay unchanged (<see cref="ChangeContent"/>, <see cref="Embeds"/> and
/// <see cref="RetainedAttachments"/> <see langword="null"/>, <see cref="Components"/> <see langword="null"/>). Components are kept as
/// normalized JSON (<see cref="MessageComponents"/>). The execution of an incoming webhook carries the same part (<see cref="ExecuteWebhookInput"/>).
/// </summary>
/// <param name="Content">The content, or <see langword="null"/>.</param>
/// <param name="ChangeContent">Whether <c>content</c> was sent.</param>
/// <param name="Tts">Whether a followup is text-to-speech (an edit ignores it).</param>
/// <param name="Flags">The flags sent, or <see langword="null"/>.</param>
/// <param name="Embeds">The embeds, or <see langword="null"/> when <c>embeds</c> was not sent (or was <c>null</c> for a followup).</param>
/// <param name="AllowedMentions">The allowed mentions, or <see langword="null"/> for the default of the message written (<see cref="AllowedMentionsValue"/>).</param>
/// <param name="Attachments">The uploaded files, in index order.</param>
/// <param name="RetainedAttachments">The existing attachments to keep (an edit), or <see langword="null"/> when <c>attachments</c> was not sent.</param>
internal sealed record InteractionWebhookMessageInput(
    string? Content,
    bool ChangeContent,
    bool Tts,
    int? Flags,
    IReadOnlyList<EmbedValue>? Embeds,
    AllowedMentionsValue? AllowedMentions,
    IReadOnlyList<NewAttachment> Attachments,
    IReadOnlyList<RetainedAttachment>? RetainedAttachments
)
{
    /// <summary>Gets the normalized components, or <see langword="null"/> when <c>components</c> was not sent (or was <c>null</c>).</summary>
    internal JsonElement? Components { get; init; }

    /// <summary>
    /// Gets the poll, or <see langword="null"/>. An edit only adds it when it completes the response of a callback 5 (<c>webhook.mdx</c>, Edit
    /// Webhook Message); any other edit ignores it (hypothesis P4, UR-233).
    /// </summary>
    internal PollInput? Poll { get; init; }
}

/// <summary>The outcome of a token-scoped route: the message read, created or changed (or deleted, as it was), or the refusal.</summary>
/// <param name="Refusal">The refusal, or <see langword="null"/> when accepted.</param>
/// <param name="Message">The message, or <see langword="null"/> when refused.</param>
internal sealed record InteractionWebhookOutcome(InteractionWebhookRefusal? Refusal, MessageSnapshot? Message)
{
    /// <summary>Gets what the state refused of the components, for an <see cref="InteractionWebhookRefusal.InvalidComponents"/> refusal.</summary>
    internal ComponentsRefusal? ComponentsRefusal { get; init; }

    /// <summary>Gets the position of the unknown attachment, for an <see cref="InteractionWebhookRefusal.UnknownAttachment"/> refusal.</summary>
    internal int AttachmentIndex { get; init; }

    /// <summary>Gets a refused outcome.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <returns>The outcome.</returns>
    internal static InteractionWebhookOutcome Refused(InteractionWebhookRefusal refusal) => new(refusal, null);

    /// <summary>Gets an accepted outcome.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The outcome.</returns>
    internal static InteractionWebhookOutcome Accepted(MessageSnapshot message) => new(null, message);
}
