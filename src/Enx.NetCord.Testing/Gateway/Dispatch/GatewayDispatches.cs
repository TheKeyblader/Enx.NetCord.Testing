using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// Translates a committed fact into zero, one or more dispatches (ADR 0009, § 5, step 2): a pure function, which reads
/// only the fact. M3-01 puts the pump in place without any translation; M3-02 (<c>GUILD_CREATE</c>) and M3-03 (the
/// other events, one <c>&lt;Domain&gt;Dispatches.cs</c> file per domain) add theirs here.
/// </summary>
internal static class GatewayDispatches
{
    /// <summary>Translates a fact.</summary>
    /// <param name="change">The committed fact.</param>
    /// <returns>The dispatches, in the order they are sent; empty for a fact without Discord event.</returns>
    public static IReadOnlyList<GatewayDispatch> Translate(StateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return [];
    }
}
