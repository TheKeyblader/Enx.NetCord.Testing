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
    /// <summary>Gets the catalog error of a refusal: the body of the REST route's answer.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <param name="allowedTypes">The callback types the interaction type allows, for <see cref="InteractionCallbackRefusal.CallbackTypeNotAllowed"/>.</param>
    /// <returns>The error.</returns>
    public static DiscordError ToError(InteractionCallbackRefusal refusal, ImmutableArray<int> allowedTypes) => refusal switch
    {
        InteractionCallbackRefusal.UnknownInteraction or InteractionCallbackRefusal.Expired => DiscordError.UnknownInteraction(),
        InteractionCallbackRefusal.AlreadyAcknowledged => DiscordError.InteractionAlreadyAcknowledged(),
        InteractionCallbackRefusal.CallbackTypeNotAllowed => DiscordError.InvalidInteractionCallbackType(allowedTypes.IsDefault ? [] : allowedTypes),
        InteractionCallbackRefusal.UnknownMessage => DiscordError.UnknownMessage(),
        InteractionCallbackRefusal.UnknownChannel => DiscordError.UnknownChannel(),
        InteractionCallbackRefusal.EmptyMessage => DiscordError.EmptyMessage(),
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown refusal."),
    };

    /// <summary>Gets the HTTP status and Discord code of a refusal.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <returns>The status and code.</returns>
    public static (HttpStatusCode Status, int Code) StatusOf(InteractionCallbackRefusal refusal)
    {
        var error = ToError(refusal, []);
        return (error.Status, error.Code);
    }
}
