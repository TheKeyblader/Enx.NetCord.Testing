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
    /// <summary>Gets the HTTP status and Discord code of a refusal.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <returns>The status and code.</returns>
    public static (HttpStatusCode Status, int Code) StatusOf(InteractionCallbackRefusal refusal) => refusal switch
    {
        InteractionCallbackRefusal.UnknownInteraction or InteractionCallbackRefusal.Expired => (HttpStatusCode.NotFound, 10062),
        InteractionCallbackRefusal.AlreadyAcknowledged => (HttpStatusCode.BadRequest, 40060),
        InteractionCallbackRefusal.CallbackTypeNotAllowed => (HttpStatusCode.BadRequest, 50035),
        InteractionCallbackRefusal.UnknownMessage => (HttpStatusCode.NotFound, 10008),
        InteractionCallbackRefusal.UnknownChannel => (HttpStatusCode.NotFound, 10003),
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown refusal."),
    };
}
