using System.Collections.Immutable;
using System.Net;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Interactions;

/// <summary>The Discord error of each refusal of an initial response (ADR 0007, § 5), shared by the REST callback route and the inline entry.</summary>
/// <remarks>
/// Statuses and codes: <c>10062</c> (unknown interaction, foreign token, 3-second deadline) and <c>40060</c> (already acknowledged) are
/// documented codes whose statuses are hypotheses corroborated by fauxcord; <c>50035</c> for a callback type the interaction type does not
/// allow is a hypothesis; <c>10008</c> and <c>10003</c> are the catalog's. All are to be confirmed by PAR-ERR-01 (UR-005).
/// </remarks>
internal static class InteractionCallbackRefusals
{
    // A refusal of the top level, to read the status and code of an InvalidComponents refusal from the catalog.
    private static readonly ComponentsRefusal StatusProbe = new(
        MessageComponents.MaxActionRows + 1,
        MessageComponents.MaxActionRows,
        default,
        false
    );

    /// <summary>Gets the catalog error of a refusal: the body of the REST route's answer.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <param name="allowedTypes">The callback types the interaction type allows, for <see cref="InteractionCallbackRefusal.CallbackTypeNotAllowed"/>.</param>
    /// <param name="components">What the state refused of the components, for <see cref="InteractionCallbackRefusal.InvalidComponents"/>.</param>
    /// <param name="attachmentIndex">The position of the unknown attachment, for <see cref="InteractionCallbackRefusal.UnknownAttachment"/>.</param>
    /// <returns>The error.</returns>
    public static DiscordError ToError(
        InteractionCallbackRefusal refusal,
        ImmutableArray<int> allowedTypes,
        ComponentsRefusal? components = null,
        int attachmentIndex = 0
    ) =>
        refusal switch
        {
            InteractionCallbackRefusal.UnknownAttachment => DiscordError.AttachmentNotFound(attachmentIndex, inData: true),
            InteractionCallbackRefusal.UnknownInteraction or InteractionCallbackRefusal.Expired => DiscordError.UnknownInteraction(),
            InteractionCallbackRefusal.AlreadyAcknowledged => DiscordError.InteractionAlreadyAcknowledged(),
            InteractionCallbackRefusal.CallbackTypeNotAllowed => DiscordError.InvalidInteractionCallbackType(
                allowedTypes.IsDefault ? [] : allowedTypes
            ),
            InteractionCallbackRefusal.UnknownMessage => DiscordError.UnknownMessage(),
            InteractionCallbackRefusal.UnknownChannel => DiscordError.UnknownChannel(),
            InteractionCallbackRefusal.ThreadArchived => DiscordError.ThreadArchived(),
            InteractionCallbackRefusal.CannotEditPollMessage => DiscordError.CannotEditPollMessage(),
            InteractionCallbackRefusal.EphemeralPoll => DiscordError.EphemeralPoll(inData: true),
            InteractionCallbackRefusal.EmptyMessage => DiscordError.EmptyMessage(),
            InteractionCallbackRefusal.InvalidComponents => DiscordError.InvalidMessageComponents(
                components ?? throw new ArgumentNullException(nameof(components), "An InvalidComponents refusal carries its detail."),
                inData: true
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown refusal."),
        };

    /// <summary>Gets the HTTP status and Discord code of a refusal.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <returns>The status and code.</returns>
    public static (HttpStatusCode Status, int Code) StatusOf(InteractionCallbackRefusal refusal)
    {
        // The detail of the components is not kept with the refusal: status and code do not depend on it, any refusal of the catalog's error will do.
        var error = ToError(refusal, [], StatusProbe);
        return (error.Status, error.Code);
    }
}
