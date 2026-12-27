using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Commands;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The command dispatches (<c>gateway-events.mdx</c>, « Application Command Permissions Update »), without intent: the permissions object of
/// <c>GET …/commands/{command_id}/permissions</c> (<see cref="CommandWire"/>), routed by its guild (membership and shard). Discord no longer
/// sends <c>APPLICATION_COMMAND_CREATE</c>, <c>_UPDATE</c> or <c>_DELETE</c>: the command facts produce nothing.
/// </summary>
internal static class CommandDispatches
{
    /// <summary>The event of changed command permissions.</summary>
    public const string ApplicationCommandPermissionsUpdate = "APPLICATION_COMMAND_PERMISSIONS_UPDATE";

    /// <summary>Translates the permissions of a command in a guild after a change.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch PermissionsUpdateOf(CommandPermissionsUpdated updated) =>
        new(
            ApplicationCommandPermissionsUpdate,
            updated.Permissions.GuildId,
            JsonSerializer.SerializeToUtf8Bytes(
                CommandWire.ToResponse(updated.Permissions),
                FakeDiscordJsonContext.Default.CommandPermissionsResponse
            )
        );
}
