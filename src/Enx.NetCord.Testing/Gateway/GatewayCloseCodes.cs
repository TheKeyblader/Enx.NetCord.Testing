namespace Enx.NetCord.Testing.Gateway;

/// <summary>What happens to the session bound to a connection the fake closes (ADR 0009, § 3).</summary>
internal enum SessionFate
{
    /// <summary>The session stays resumable: it is detached and keeps retaining its dispatches.</summary>
    Detach,

    /// <summary>The session is over: a later RESUME receives an Invalid Session.</summary>
    End,
}

/// <summary>Descriptions and rules of the Gateway close codes, in one place (ADR 0009, § 3).</summary>
internal static class GatewayCloseCodes
{
    /// <summary>Gets Discord's description of a close code (<c>opcodes-and-status-codes.mdx</c>), or <see langword="null"/> for another code.</summary>
    /// <param name="code">The close code.</param>
    /// <returns>The description sent as the close reason.</returns>
    public static string? Describe(int code) =>
        code switch
        {
            4000 => "Unknown error",
            4001 => "Unknown opcode",
            4002 => "Decode error",
            4003 => "Not authenticated",
            4004 => "Authentication failed",
            4005 => "Already authenticated",
            4007 => "Invalid seq",
            4008 => "Rate limited",
            4009 => "Session timed out",
            4010 => "Invalid shard",
            4011 => "Sharding required",
            4012 => "Invalid API version",
            4013 => "Invalid intent(s)",
            4014 => "Disallowed intent(s)",
            _ => null,
        };

    /// <summary>Formats a close code with its description, such as <c>4014 Disallowed intent(s)</c>.</summary>
    /// <param name="code">The close code.</param>
    /// <returns>The label used in diagnostics.</returns>
    public static string Label(int code) =>
        Describe(code) is { } description ? $"{code} {description}" : code.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Tells whether NetCord reconnects after this close code: it does for every code except 4004 and 4010 to 4014
    /// (<c>GatewayClient.Reconnect</c> at NetCord <c>670c3a8</c>).
    /// </summary>
    /// <param name="code">The close code.</param>
    /// <returns>
    /// <see langword="true"/> when NetCord opens a new connection and sends RESUME; if the session is over, the Invalid Session it receives makes
    /// it identify again.
    /// </returns>
    public static bool NetCordReconnects(int code) => code is not (4004 or 4010 or 4011 or 4012 or 4013 or 4014);

    /// <summary>Gets the fate of the bound session when the fake closes a connection with this code.</summary>
    /// <param name="code">The close code.</param>
    /// <returns>
    /// <see cref="SessionFate.End"/> for 4004, 4005 (observed, UR-039), 4007, 4009 and 4010 to 4014; otherwise <see cref="SessionFate.Detach"/>.
    /// </returns>
    public static SessionFate FateOf(int code) =>
        code is 4004 or 4005 or 4007 or 4009 or (>= 4010 and <= 4014) ? SessionFate.End : SessionFate.Detach;
}
