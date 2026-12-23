namespace Enx.NetCord.Testing;

/// <summary>The side a recorded Gateway frame comes from.</summary>
public enum GatewayFrameDirection
{
    /// <summary>Sent by the client, received by the fake.</summary>
    FromClient,

    /// <summary>Sent by the fake: written to the connection, whether or not the client has read it.</summary>
    ToClient,
}
