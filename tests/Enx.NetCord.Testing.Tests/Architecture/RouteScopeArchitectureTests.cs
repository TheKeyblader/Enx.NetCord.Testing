using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Architecture;

/// <summary>
/// ADR 0005, amendments 05C and 05I: every route under <c>/channels/{channel_id}</c> or <c>/guilds/{guild_id}</c> declares the scope it
/// resolves, with the profile of its operation (ADR 0004, amendment 04B, § 2) and, under a guild, the order of the access and the body.
/// Cross-cutting test: it covers no row of <c>docs/parity</c>.
/// </summary>
public sealed class RouteScopeArchitectureTests
{
    private const string ChannelPrefix = "/channels/{channel_id}";
    private const string GuildPrefix = "/guilds/{guild_id}";

    /// <summary>
    /// The operations under a guild that answer <c>10004</c> to a bot that is not a member of it: the guild itself and its preview, and the
    /// sub-resources observed to answer like it (UR-001, UR-019). Every other one answers <c>50001</c>. The profile is also the one of the
    /// state operation of the route, which resolves the guild again.
    /// </summary>
    private static readonly string[] HiddenGuildOperations =
    [
        "GET /guilds/{guild_id}",
        "PATCH /guilds/{guild_id}",
        "GET /guilds/{guild_id}/preview",
        "GET /guilds/{guild_id}/members/search",
        "GET /guilds/{guild_id}/members/{user_id}",
        "PATCH /guilds/{guild_id}/members/{user_id}",
        "PUT /guilds/{guild_id}/members/{user_id}",
        "PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}",
        "GET /guilds/{guild_id}/roles",
    ];

    private static string TemplateOf(string key) => key[(key.IndexOf(' ') + 1)..];

    private static bool IsUnder(string template, string prefix) =>
        template == prefix || template.StartsWith(prefix + "/", StringComparison.Ordinal);

    [Fact]
    public void Bindings_UnderAScopedPrefix_DeclareTheirScope()
    {
        var missing = RestRoutes
            .Bindings.Where(binding =>
                (IsUnder(TemplateOf(binding.Key), ChannelPrefix) || IsUnder(TemplateOf(binding.Key), GuildPrefix)) && binding.Scope is null
            )
            .Select(binding => binding.Key)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            missing.Count == 0,
            "Routes under /channels/{channel_id} or /guilds/{guild_id} with no scope:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, missing)
        );
    }

    [Fact]
    public void Bindings_WithAScope_AreUnderAScopedPrefixAndNameTheParameterProfileAndOrderOfTheirOperation()
    {
        var problems = new List<string>();
        foreach (var binding in RestRoutes.Bindings.Where(binding => binding.Scope is not null))
        {
            var scope = binding.Scope!;
            var template = TemplateOf(binding.Key);
            if (IsUnder(template, ChannelPrefix))
            {
                if (scope.Kind != RouteScopeKind.Channel || scope.Parameter != "channel_id")
                {
                    problems.Add($"{binding.Key}: a channel route must declare RouteScope.Channel()");
                }
            }
            else if (IsUnder(template, GuildPrefix))
            {
                var profile = HiddenGuildOperations.Contains(binding.Key) ? GuildAccessProfile.Hidden : GuildAccessProfile.Denied;
                // ADR 0005, amendment 05I, § 4: the guild itself judges the access first, its sub-resources the body first. A binding that an
                // observation makes an exception of is listed here with the point of docs/user-review.md that justifies it; none does yet.
                var order = template == GuildPrefix ? RouteScopeOrder.BeforeValidation : RouteScopeOrder.AfterValidation;
                if (scope.Kind != RouteScopeKind.Guild || scope.Parameter != "guild_id" || scope.Profile != profile || scope.Order != order)
                {
                    problems.Add($"{binding.Key}: a guild route must declare RouteScope.Guild({profile}, {order})");
                }
            }
            else
            {
                problems.Add(
                    $"{binding.Key}: no route outside the two prefixes declares a scope (token routes, commands and /users keep their order)"
                );
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void HiddenGuildOperations_EveryKey_IsARealBindingUnderAGuild()
    {
        var bindings = RestRoutes.Bindings.Select(binding => binding.Key).ToHashSet(StringComparer.Ordinal);

        Assert.All(HiddenGuildOperations, key =>
        {
            Assert.Contains(key, bindings);
            Assert.True(IsUnder(TemplateOf(key), GuildPrefix), $"'{key}' is not under a guild: remove it from the list.");
        });
    }
}
