using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.AutoModeration;

/// <summary>The handlers of <c>/guilds/{guild_id}/auto-moderation/rules</c> (M4-REST-07C, ADR 0022).</summary>
/// <remarks>
/// A guild the bot is not a member of is <c>50001</c>, and every route judges its body before the access (ADR 0005, amendment 05I). Every
/// route declares <c>MANAGE_GUILD</c>; the state also takes <c>MODERATE_MEMBERS</c> for a timeout action, and publishes the facts
/// (<see cref="AutoModerationRuleCreated"/>, <see cref="AutoModerationRuleUpdated"/>, <see cref="AutoModerationRuleDeleted"/>).
/// </remarks>
internal static class AutoModerationRoutes
{
    private static RouteScope Guild() =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.ManageAutoModeration);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /guilds/{guild_id}/auto-moderation/rules", List, scope: Guild()),
        RouteBinding.Of("POST /guilds/{guild_id}/auto-moderation/rules", Create, AutoModerationValidators.ValidateCreate, scope: Guild()),
        RouteBinding.Of("GET /guilds/{guild_id}/auto-moderation/rules/{rule_id}", Get, scope: Guild()),
        RouteBinding.Of(
            "PATCH /guilds/{guild_id}/auto-moderation/rules/{rule_id}",
            Modify,
            AutoModerationValidators.ValidateUpdate,
            scope: Guild()
        ),
        RouteBinding.Of("DELETE /guilds/{guild_id}/auto-moderation/rules/{rule_id}", Delete, scope: Guild()),
    ];

    private static RestResult List(FakeRestRequest request)
    {
        var result = request.State.ListAutoModerationRules(StateCaller.Bot, request.GetRouteId("guild_id"));
        return result.TryGetValue(out var rules)
            ? RestResult.Ok([.. rules.Select(AutoModerationWire.ToRule)], FakeDiscordJsonContext.Default.ListAutoModerationRuleResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Create(FakeRestRequest request) =>
        Rule(
            request.State.CreateAutoModerationRule(
                StateCaller.Bot,
                request.GetRouteId("guild_id"),
                request.GetPayload<AutoModerationRuleInput>()
            )
        );

    private static RestResult Get(FakeRestRequest request) =>
        Rule(request.State.GetAutoModerationRule(StateCaller.Bot, request.GetRouteId("guild_id"), request.GetRouteId("rule_id")));

    private static RestResult Modify(FakeRestRequest request)
    {
        var patch = request.GetPayload<AutoModerationRulePatch>();
        return Rule(request.State.UpdateAutoModerationRule(StateCaller.Bot, request.GetRouteId("guild_id"), patch.RuleId, patch.Update));
    }

    private static RestResult Delete(FakeRestRequest request)
    {
        var result = request.State.DeleteAutoModerationRule(StateCaller.Bot, request.GetRouteId("guild_id"), request.GetRouteId("rule_id"));
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Rule(StateResult<AutoModerationRuleSnapshot> result) =>
        result.TryGetValue(out var rule)
            ? RestResult.Ok(AutoModerationWire.ToRule(rule), FakeDiscordJsonContext.Default.AutoModerationRuleResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
