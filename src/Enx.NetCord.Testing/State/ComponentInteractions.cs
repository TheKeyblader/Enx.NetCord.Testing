using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// Component and modal submit interactions (M2-05; ADR 0007, § 1 and 2): the inputs the requests give the state, and the data the payload is
// projected from.

/// <summary>A click on a button or a choice in a select menu of a message, to materialize (<c>MESSAGE_COMPONENT</c>, ADR 0007, § 1).</summary>
/// <param name="CustomId">The <c>custom_id</c> of the component.</param>
/// <param name="ComponentType">The component type the request names (button or one of the five select menus, <see cref="MessageComponents"/>).</param>
/// <param name="UserId">The user who clicks.</param>
/// <param name="MessageId">The message that holds the component; the channel is its own.</param>
/// <param name="StringValues">The chosen values of a string select, in order.</param>
/// <param name="EntityValues">The chosen users, roles, mentionables or channels of an entity select, in order.</param>
/// <param name="Locale">The user's locale.</param>
/// <param name="Delivery">How the interaction reaches the bot.</param>
internal sealed record CreateComponentInput(
    string CustomId,
    int ComponentType,
    ulong UserId,
    ulong MessageId,
    ImmutableArray<string> StringValues,
    ImmutableArray<ulong> EntityValues,
    string Locale,
    InteractionDelivery Delivery
);

/// <summary>One field of a submitted modal, as the request fills it: exactly the members of its <see cref="Type"/> are meaningful.</summary>
/// <param name="CustomId">The <c>custom_id</c> of the field.</param>
/// <param name="Type">The component type of the field (<see cref="MessageComponents"/>): text input, a select menu, file upload, radio group, checkbox group or checkbox.</param>
internal sealed record ModalFieldInput(string CustomId, int Type)
{
    /// <summary>Gets the text of a text input, or the chosen option of a radio group (<see langword="null"/>: none).</summary>
    internal string? Text { get; init; }

    /// <summary>Gets the chosen values of a string select or a checkbox group.</summary>
    internal ImmutableArray<string> Values { get; init; } = [];

    /// <summary>Gets the chosen users, roles, mentionables or channels of an entity select.</summary>
    internal ImmutableArray<ulong> Ids { get; init; } = [];

    /// <summary>Gets the uploaded files of a file upload.</summary>
    internal ImmutableArray<InteractionUpload> Files { get; init; } = [];

    /// <summary>Gets whether a checkbox is checked.</summary>
    internal bool Checked { get; init; }
}

/// <summary>
/// A modal submission to materialize (<c>MODAL_SUBMIT</c>, ADR 0007, § 1): the modal a previous interaction showed
/// (<see cref="OpenedInteractionId"/>: its user, channel, <c>custom_id</c> and fields are the modal's), or a modal named by the request alone
/// (its fields are the request's, each in a <c>Label</c>).
/// </summary>
/// <param name="CustomId">The <c>custom_id</c> of a modal named by the request; ignored for an opened modal.</param>
/// <param name="UserId">The user who submits a modal named by the request; ignored for an opened modal.</param>
/// <param name="ChannelId">The channel of a modal named by the request; ignored for an opened modal.</param>
/// <param name="OpenedInteractionId">The interaction that answered with the modal (callback 9), or <see langword="null"/>.</param>
/// <param name="Fields">The fields the request fills, in order.</param>
/// <param name="Locale">The user's locale, or <see langword="null"/> for the locale of the interaction that opened the modal.</param>
/// <param name="Delivery">How the interaction reaches the bot.</param>
internal sealed record CreateModalSubmitInput(
    string CustomId,
    ulong UserId,
    ulong ChannelId,
    ulong? OpenedInteractionId,
    ImmutableArray<ModalFieldInput> Fields,
    string? Locale,
    InteractionDelivery Delivery
)
{
    /// <summary>
    /// Gets whether the submitting user installed the application (<c>WithUserInstall()</c>, ADR 0007, amendment 07D); ignored for an opened modal,
    /// authorized like the interaction that opened it.
    /// </summary>
    internal bool UserInstall { get; init; }
}

/// <summary>The <c>data</c> of a message component interaction.</summary>
/// <param name="CustomId">The <c>custom_id</c> of the component.</param>
/// <param name="ComponentType">The component type.</param>
/// <param name="ComponentId">
/// The <c>id</c> of the component in the message, never zero: the state refuses a component the message does not carry, and every component list
/// it stores is normalized (<see cref="MessageComponents.Normalize"/> gives each component an <c>id</c>), whichever way the message was written.
/// </param>
/// <param name="Values">The chosen values of a select menu (snowflake strings for an entity select), empty for a button.</param>
internal sealed record ComponentInteractionData(string CustomId, int ComponentType, int ComponentId, ImmutableArray<string> Values);

/// <summary>
/// A component of a submitted modal (<c>components/reference.mdx</c>, "Interaction Response Structure" of each component): a label and its
/// child, a legacy action row and its text inputs, a text display, or a field with its value.
/// </summary>
/// <param name="Type">The component type.</param>
/// <param name="Id">The component <c>id</c>.</param>
internal sealed record SubmittedModalComponent(int Type, int Id)
{
    /// <summary>Gets the <c>custom_id</c> of a field.</summary>
    internal string? CustomId { get; init; }

    /// <summary>Gets the child of a label.</summary>
    internal SubmittedModalComponent? Child { get; init; }

    /// <summary>Gets the children of a legacy action row.</summary>
    internal ImmutableArray<SubmittedModalComponent> Children { get; init; } = [];

    /// <summary>Gets the text of a text input, or the chosen option of a radio group (<see langword="null"/>: none).</summary>
    internal string? Value { get; init; }

    /// <summary>Gets the chosen values of a select menu or a checkbox group (snowflake strings for an entity select).</summary>
    internal ImmutableArray<string> Values { get; init; } = [];

    /// <summary>Gets whether a checkbox is checked.</summary>
    internal bool Checked { get; init; }
}

/// <summary>The <c>data</c> of a modal submit interaction.</summary>
/// <param name="CustomId">The <c>custom_id</c> of the modal.</param>
/// <param name="Components">The submitted components, in the modal's order.</param>
internal sealed record ModalSubmitData(string CustomId, ImmutableArray<SubmittedModalComponent> Components);
