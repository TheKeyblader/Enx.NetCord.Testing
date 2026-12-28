using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Commands;

/// <summary>The handlers of the application command registry, global and per guild (M2-07).</summary>
/// <remarks>
/// Every operation goes through the access-controlled state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B): the
/// application of the route must be the bot's (<c>50001</c> otherwise, as fauxcord does), and a guild route follows the visibility table
/// (<c>50001</c> for a guild where the application is not installed, with or without the bot: amendment 04L; an unknown guild answers
/// <c>50001</c> too, observed on the list, UR-001). The permission routes work on the guild's commands, the global ones, and the application
/// ID itself.
/// <para>
/// <c>PUT …/commands/{command_id}/permissions</c> has no success path: Discord needs a Bearer token there and "authenticating with a bot token will
/// result in an error" (<c>application-commands.mdx</c>), while the fake has no OAuth2. It answers <c>403</c> <c>20001</c> after the route IDs are
/// validated (a hypothesis, see <c>docs/parity/rest.md</c>). Permissions are arranged by a test with <c>SeededGuild.SetCommandPermissions</c>.
/// </para>
/// </remarks>
internal static class CommandRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /applications/{application_id}/commands", List, CommandValidators.ValidateList),
        RouteBinding.Of("POST /applications/{application_id}/commands", Upsert, CommandValidators.ValidateUpsert),
        RouteBinding.Of("PUT /applications/{application_id}/commands", Overwrite, CommandValidators.ValidateOverwrite),
        RouteBinding.Of("GET /applications/{application_id}/commands/{command_id}", Get, CommandValidators.ValidateRoute),
        RouteBinding.Of("PATCH /applications/{application_id}/commands/{command_id}", Patch, CommandValidators.ValidatePatch),
        RouteBinding.Of("DELETE /applications/{application_id}/commands/{command_id}", Delete, CommandValidators.ValidateRoute),
        RouteBinding.Of("GET /applications/{application_id}/guilds/{guild_id}/commands", List, CommandValidators.ValidateList),
        RouteBinding.Of("POST /applications/{application_id}/guilds/{guild_id}/commands", Upsert, CommandValidators.ValidateUpsert),
        RouteBinding.Of("PUT /applications/{application_id}/guilds/{guild_id}/commands", Overwrite, CommandValidators.ValidateOverwrite),
        RouteBinding.Of(
            "GET /applications/{application_id}/guilds/{guild_id}/commands/permissions",
            ListPermissions,
            CommandValidators.ValidateRoute
        ),
        RouteBinding.Of("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}", Get, CommandValidators.ValidateRoute),
        RouteBinding.Of(
            "PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}",
            Patch,
            CommandValidators.ValidatePatch
        ),
        RouteBinding.Of(
            "DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}",
            Delete,
            CommandValidators.ValidateRoute
        ),
        RouteBinding.Of(
            "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions",
            GetPermissions,
            CommandValidators.ValidateRoute
        ),
        RouteBinding.Of(
            "PUT /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions",
            SetPermissions,
            CommandValidators.ValidateRoute
        ),
    ];

    // The two list routes are the ones that localize (application-commands.mdx): the full dictionaries with `with_localizations`, else the
    // `*_localized` text of the requester's locale. The other routes always write the dictionaries.
    private static RestResult List(FakeRestRequest request)
    {
        var payload = request.GetPayload<CommandListRequest>();
        var route = payload.Route;
        var result = request.State.ListApplicationCommands(StateCaller.Bot, route.ApplicationId, route.GuildId);
        return result.TryGetValue(out var commands)
            ? RestResult.Ok(
                [.. commands.Select(command => CommandWire.ToResponse(command, payload.Localization))],
                FakeDiscordJsonContext.Default.ListApplicationCommandResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Get(FakeRestRequest request)
    {
        var route = request.GetPayload<CommandRoute>();
        return Render(request.State.GetApplicationCommand(StateCaller.Bot, route.ApplicationId, route.GuildId, route.CommandId));
    }

    // 201 for a new command, 200 when the command of the same type and name was replaced (the documented upsert).
    private static RestResult Upsert(FakeRestRequest request)
    {
        var payload = request.GetPayload<CommandUpsertRequest>();
        var route = payload.Route;
        var result = request.State.UpsertApplicationCommand(StateCaller.Bot, route.ApplicationId, route.GuildId, payload.Definition);
        return result.TryGetValue(out var upsert)
            ? RestResult.Json(
                upsert.Created ? HttpStatusCode.Created : HttpStatusCode.OK,
                CommandWire.ToResponse(upsert.Command),
                FakeDiscordJsonContext.Default.ApplicationCommandResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Patch(FakeRestRequest request)
    {
        var payload = request.GetPayload<CommandPatchRequest>();
        var route = payload.Route;
        return Render(
            request.State.UpdateApplicationCommand(StateCaller.Bot, route.ApplicationId, route.GuildId, route.CommandId, payload.Patch)
        );
    }

    private static RestResult Delete(FakeRestRequest request)
    {
        var route = request.GetPayload<CommandRoute>();
        var result = request.State.DeleteApplicationCommand(StateCaller.Bot, route.ApplicationId, route.GuildId, route.CommandId);
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Overwrite(FakeRestRequest request)
    {
        var payload = request.GetPayload<CommandOverwriteRequest>();
        var route = payload.Route;
        var result = request.State.OverwriteApplicationCommands(StateCaller.Bot, route.ApplicationId, route.GuildId, payload.Entries);
        return result.TryGetValue(out var commands)
            ? RestResult.Ok([.. commands.Select(CommandWire.ToResponse)], FakeDiscordJsonContext.Default.ListApplicationCommandResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult ListPermissions(FakeRestRequest request)
    {
        var route = request.GetPayload<CommandRoute>();
        var result = request.State.ListCommandPermissions(StateCaller.Bot, route.ApplicationId, route.GuildId!.Value);
        return result.TryGetValue(out var permissions)
            ? RestResult.Ok([.. permissions.Select(CommandWire.ToResponse)], FakeDiscordJsonContext.Default.ListCommandPermissionsResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult GetPermissions(FakeRestRequest request)
    {
        var route = request.GetPayload<CommandRoute>();
        var result = request.State.GetCommandPermissions(StateCaller.Bot, route.ApplicationId, route.GuildId!.Value, route.CommandId);
        return result.TryGetValue(out var permissions)
            ? RestResult.Json(
                HttpStatusCode.OK,
                CommandWire.ToResponse(permissions),
                FakeDiscordJsonContext.Default.CommandPermissionsResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    // See the remarks: a bot token is refused whatever the body says.
    private static RestResult SetPermissions(FakeRestRequest request) => DiscordError.BotsCannotUseThisEndpoint();

    private static RestResult Render(StateResult<CommandSnapshot> result) =>
        result.TryGetValue(out var command)
            ? RestResult.Json(HttpStatusCode.OK, CommandWire.ToResponse(command), FakeDiscordJsonContext.Default.ApplicationCommandResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
