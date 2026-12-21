namespace Enx.NetCord.Testing.State;

/// <summary>
/// What a message that an interaction created remembers of it (M2-15): the source of the Discord <c>webhook_id</c>, <c>application_id</c>,
/// <c>interaction_metadata</c> and the deprecated <c>interaction</c> of the message object. Fixed when the message is created (the original
/// response of a callback 4 or 5, a followup) and never written afterwards: an edit, a callback 7 or the deletion of the interaction does not
/// change it. Holds IDs, scalars and the detached membership of the invoker (<see cref="InvokerMember"/>); the users are read when the message is projected.
/// The <c>message_reference</c> of a response is not part of it: it is the message's <see cref="MessageReferenceValue"/> (M2-15B).
/// </summary>
/// <param name="ApplicationId">The ID of the application; the message's <c>webhook_id</c> and <c>application_id</c> (the interaction's webhook is the application).</param>
/// <param name="Metadata">The metadata of the interaction that created the message.</param>
internal sealed record MessageInteractionValue(ulong ApplicationId, InteractionMetadataValue Metadata)
{
    /// <summary>
    /// Gets the name the deprecated <c>interaction</c> object shows (the command with its group and subcommand, space separated), or
    /// <see langword="null"/> when the object is not sent: only a response to an application command has it (<c>receiving-and-responding.mdx</c>,
    /// « Message Interaction Object »: responses to message components do not include it).
    /// </summary>
    internal string? DeprecatedName { get; init; }

    /// <summary>
    /// Gets the membership of the invoker in the guild of the interaction, as it was when the message was created: the <c>member</c> of the
    /// deprecated <c>interaction</c> object, or <see langword="null"/> when that object is not sent, in a DM, or when the invoker was no member.
    /// Frozen with the rest of the value (the user, in contrast, is read when the message is projected): a nickname changed afterwards is not shown.
    /// </summary>
    internal MemberSnapshot? InvokerMember { get; init; }

    /// <summary>Lists the IDs of the users the projection names (the invoker, the target user, the invoker of the triggering interaction), without duplicates.</summary>
    /// <returns>The user IDs, in order of first appearance.</returns>
    internal IEnumerable<ulong> NamedUserIds() => Metadata.NamedUserIds().Distinct();
}

/// <summary>
/// The Discord <c>interaction_metadata</c> of a message, one of its three shapes by <see cref="Type"/>: application command (2), message
/// component (3) or modal submit (5).
/// </summary>
/// <param name="InteractionId">The ID of the interaction.</param>
/// <param name="Type">The interaction type (<see cref="InteractionKind"/>).</param>
/// <param name="UserId">The user who triggered the interaction.</param>
/// <param name="Owners">
/// The installations that authorized the interaction (<c>authorizing_integration_owners</c>), copied from it. The components of the message inherit
/// them (ADR 0007, amendment 07D, § 3).
/// </param>
internal sealed record InteractionMetadataValue(ulong InteractionId, int Type, ulong UserId, InteractionOwners Owners)
{
    /// <summary>
    /// Gets the guild of the guild installation, or <see langword="null"/> when there is none (a DM with the bot, or a user installation alone).
    /// Only the message projection still reads it, which writes the key <c>"0"</c> alone: it is to read <see cref="Owners"/> instead, and this
    /// property to be removed.
    /// </summary>
    internal ulong? GuildId => Owners.GuildInstall is { } guildId and not 0 ? guildId : null;

    /// <summary>Gets the ID of the original response, present only on a followup.</summary>
    internal ulong? OriginalResponseMessageId { get; init; }

    /// <summary>Gets the user a user command ran on.</summary>
    internal ulong? TargetUserId { get; init; }

    /// <summary>Gets the ID of the message a message command ran on.</summary>
    internal ulong? TargetMessageId { get; init; }

    /// <summary>Gets the ID of the message that held the component, for a message component interaction.</summary>
    internal ulong? InteractedMessageId { get; init; }

    /// <summary>Gets the metadata of the interaction that opened the modal, for a modal submit interaction opened by one.</summary>
    internal InteractionMetadataValue? Triggering { get; init; }

    internal IEnumerable<ulong> NamedUserIds()
    {
        yield return UserId;
        if (TargetUserId is { } target)
        {
            yield return target;
        }

        if (Triggering is { } triggering)
        {
            foreach (var id in triggering.NamedUserIds())
            {
                yield return id;
            }
        }
    }
}
