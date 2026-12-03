using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Architecture;

/// <summary>
/// ADR 0005, amendment 05C, § 1 and § 2: every route under <c>/channels/{channel_id}</c> or <c>/guilds/{guild_id}</c> declares the scope it
/// resolves before it validates, with the profile of its family (ADR 0004, amendment 04B, § 2). M1-03C ships the mechanism with no route
/// migrated, so every such route is on <see cref="NotYetScoped"/>; PAR-ERR-03B (the three <c>/channels/{channel_id}</c> routes), 03C (the
/// other routes under it) and 03D (the routes under <c>/guilds/{guild_id}</c>) remove their keys as they declare the scope, and 03D leaves the
/// list empty. Cross-cutting test: it covers no row of <c>docs/parity</c>.
/// </summary>
public sealed class RouteScopeArchitectureTests
{
    private const string ChannelPrefix = "/channels/{channel_id}";
    private const string GuildPrefix = "/guilds/{guild_id}";

    /// <summary>
    /// The routes of the two prefixes that do not declare a scope yet. Removing a key is the migration of the route; adding one is a
    /// decision to review, not a way to silence the test.
    /// </summary>
    private static readonly string[] NotYetScoped =
    [
        // PAR-ERR-03B: the three routes of the channel itself.
        "DELETE /channels/{channel_id}",
        "GET /channels/{channel_id}",
        "PATCH /channels/{channel_id}",

        // PAR-ERR-03C: the 19 routes under /channels/{channel_id}/….
        "DELETE /channels/{channel_id}/messages/pins/{message_id}",
        "DELETE /channels/{channel_id}/messages/{message_id}",
        "DELETE /channels/{channel_id}/messages/{message_id}/reactions",
        "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}",
        "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me",
        "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/{user_id}",
        "DELETE /channels/{channel_id}/recipients/{user_id}",
        "GET /channels/{channel_id}/messages",
        "GET /channels/{channel_id}/messages/pins",
        "GET /channels/{channel_id}/messages/{message_id}",
        "GET /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}",
        "PATCH /channels/{channel_id}/messages/{message_id}",
        "POST /channels/{channel_id}/messages",
        "POST /channels/{channel_id}/messages/bulk-delete",
        "POST /channels/{channel_id}/messages/{message_id}/crosspost",
        "POST /channels/{channel_id}/typing",
        "PUT /channels/{channel_id}/messages/pins/{message_id}",
        "PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me",
        "PUT /channels/{channel_id}/recipients/{user_id}",

        // PAR-ERR-03D: the 27 routes under /guilds/{guild_id}.
        "DELETE /guilds/{guild_id}/bans/{user_id}",
        "DELETE /guilds/{guild_id}/members/{user_id}",
        "DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}",
        "DELETE /guilds/{guild_id}/roles/{role_id}",
        "GET /guilds/{guild_id}",
        "GET /guilds/{guild_id}/bans",
        "GET /guilds/{guild_id}/bans/{user_id}",
        "GET /guilds/{guild_id}/channels",
        "GET /guilds/{guild_id}/members",
        "GET /guilds/{guild_id}/members/search",
        "GET /guilds/{guild_id}/members/{user_id}",
        "GET /guilds/{guild_id}/preview",
        "GET /guilds/{guild_id}/roles",
        "GET /guilds/{guild_id}/roles/{role_id}",
        "PATCH /guilds/{guild_id}",
        "PATCH /guilds/{guild_id}/channels",
        "PATCH /guilds/{guild_id}/members/@me",
        "PATCH /guilds/{guild_id}/members/{user_id}",
        "PATCH /guilds/{guild_id}/roles",
        "PATCH /guilds/{guild_id}/roles/{role_id}",
        "POST /guilds/{guild_id}/bulk-ban",
        "POST /guilds/{guild_id}/channels",
        "POST /guilds/{guild_id}/members-search",
        "POST /guilds/{guild_id}/roles",
        "PUT /guilds/{guild_id}/bans/{user_id}",
        "PUT /guilds/{guild_id}/members/{user_id}",
        "PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}",
    ];

    private static string TemplateOf(string key) => key[(key.IndexOf(' ') + 1)..];

    private static bool IsUnder(string template, string prefix)
        => template == prefix || template.StartsWith(prefix + "/", StringComparison.Ordinal);

    private static bool IsInScopedFamily(string key)
    {
        var template = TemplateOf(key);
        return IsUnder(template, ChannelPrefix) || IsUnder(template, GuildPrefix);
    }

    [Fact]
    public void Bindings_UnderAScopedPrefix_DeclareTheirScopeOrAreListedAsNotYetScoped()
    {
        var missing = RestRoutes.Bindings
            .Where(binding => IsInScopedFamily(binding.Key) && binding.Scope is null && !NotYetScoped.Contains(binding.Key))
            .Select(binding => binding.Key)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, "Routes under /channels/{channel_id} or /guilds/{guild_id} with no scope:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void NotYetScoped_EveryKey_IsARealBindingOfAScopedPrefixWithoutAScope()
    {
        var bindings = RestRoutes.Bindings.ToDictionary(binding => binding.Key, StringComparer.Ordinal);

        Assert.Equal(NotYetScoped.Length, NotYetScoped.Distinct(StringComparer.Ordinal).Count());
        foreach (var key in NotYetScoped)
        {
            Assert.True(bindings.TryGetValue(key, out var binding), $"'{key}' is not a binding any more: remove it from the list.");
            Assert.True(IsInScopedFamily(key), $"'{key}' is not under a scoped prefix: remove it from the list.");
            Assert.True(binding!.Scope is null, $"'{key}' declares its scope: remove it from the list.");
        }
    }

    [Fact]
    public void Bindings_WithAScope_AreUnderAScopedPrefixAndNameTheParameterAndProfileOfTheirFamily()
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
                // ADR 0004, amendment 04B, § 2: the guild itself and its preview are Hidden, everything under it is Denied.
                var expected = template is GuildPrefix or GuildPrefix + "/preview" ? GuildAccessProfile.Hidden : GuildAccessProfile.Denied;
                if (scope.Kind != RouteScopeKind.Guild || scope.Parameter != "guild_id" || scope.Profile != expected)
                {
                    problems.Add($"{binding.Key}: a guild route must declare RouteScope.Guild({expected})");
                }
            }
            else
            {
                problems.Add($"{binding.Key}: no route outside the two prefixes declares a scope (token routes, commands and /users keep their order)");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
