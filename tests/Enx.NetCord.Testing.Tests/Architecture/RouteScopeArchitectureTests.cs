using System.Text.RegularExpressions;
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

    /// <summary>
    /// ADR 0019, § 2: what each route with a scope requires with it (<c>permissions.mdx</c> and the page of the
    /// resource in the docs; a row that departs from them cites its point of <c>docs/user-review.md</c> or says it is a hypothesis).
    /// </summary>
    private static readonly Dictionary<string, RequiredPermissions> DeclaredRoutePermissions = new(StringComparer.Ordinal)
    {
        // Reading a guild, its preview, channels, members and roles requires nothing; the channel list omits what the bot does not see.
        ["GET /guilds/{guild_id}"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/preview"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/channels"] = RoutePermissions.None,
        ["GET /channels/{channel_id}"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/members"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/members/search"] = RoutePermissions.None,
        ["POST /guilds/{guild_id}/members-search"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/members/{user_id}"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/roles"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/roles/{role_id}"] = RoutePermissions.None,
        ["POST /guilds/{guild_id}/roles"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        ["PATCH /guilds/{guild_id}/roles"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        ["PATCH /guilds/{guild_id}/roles/{role_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        ["DELETE /guilds/{guild_id}/roles/{role_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        ["PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        ["DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        // Permissions by field, judged by the operation.
        ["PATCH /guilds/{guild_id}/members/@me"] = RoutePermissions.None,
        ["PATCH /guilds/{guild_id}/members/{user_id}"] = RoutePermissions.None,
        // Hypothesis: the place of the refusal of this route, which no token ever passes (ADR 0019).
        ["PUT /guilds/{guild_id}/members/{user_id}"] = RequiredPermissions.All(global::NetCord.Permissions.CreateInstantInvite),
        ["DELETE /guilds/{guild_id}/members/{user_id}"] = RequiredPermissions.All(global::NetCord.Permissions.KickUsers),
        ["GET /guilds/{guild_id}/bans"] = RequiredPermissions.Any(
            global::NetCord.Permissions.BanUsers | global::NetCord.Permissions.ViewAuditLog
        ),
        ["GET /guilds/{guild_id}/bans/{user_id}"] = RequiredPermissions.Any(
            global::NetCord.Permissions.BanUsers | global::NetCord.Permissions.ViewAuditLog
        ),
        ["PUT /guilds/{guild_id}/bans/{user_id}"] = RequiredPermissions.All(global::NetCord.Permissions.BanUsers),
        ["DELETE /guilds/{guild_id}/bans/{user_id}"] = RequiredPermissions.All(global::NetCord.Permissions.BanUsers),
        ["POST /guilds/{guild_id}/bulk-ban"] = RequiredPermissions.All(
            global::NetCord.Permissions.BanUsers | global::NetCord.Permissions.ManageGuild
        ),
        ["GET /guilds/{guild_id}/audit-logs"] = RequiredPermissions.All(global::NetCord.Permissions.ViewAuditLog),
        ["GET /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}"] = RoutePermissions.None,
        ["DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me"] = RoutePermissions.None,
        // ADD_REACTIONS and USE_EXTERNAL_EMOJIS, for a first reaction only, are judged by the operation (message.mdx).
        ["PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me"] = RequiredPermissions.All(
            global::NetCord.Permissions.ReadMessageHistory
        ),
        ["DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/{user_id}"] = RequiredPermissions.All(
            global::NetCord.Permissions.ManageMessages
        ),
        ["DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}"] = RequiredPermissions.All(
            global::NetCord.Permissions.ManageMessages
        ),
        ["DELETE /channels/{channel_id}/messages/{message_id}/reactions"] = RequiredPermissions.All(
            global::NetCord.Permissions.ManageMessages
        ),
        ["PATCH /guilds/{guild_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageGuild),
        // Reading emojis and stickers requires nothing (the creator is hidden instead); changing and deleting one depend on who created
        // it, judged by the operation (emoji.mdx, sticker.mdx).
        ["GET /guilds/{guild_id}/emojis"] = RoutePermissions.None,
        ["POST /guilds/{guild_id}/emojis"] = RequiredPermissions.All(global::NetCord.Permissions.CreateGuildExpressions),
        ["GET /guilds/{guild_id}/emojis/{emoji_id}"] = RoutePermissions.None,
        ["PATCH /guilds/{guild_id}/emojis/{emoji_id}"] = RoutePermissions.None,
        ["DELETE /guilds/{guild_id}/emojis/{emoji_id}"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/stickers"] = RoutePermissions.None,
        ["POST /guilds/{guild_id}/stickers"] = RequiredPermissions.All(global::NetCord.Permissions.CreateGuildExpressions),
        ["GET /guilds/{guild_id}/stickers/{sticker_id}"] = RoutePermissions.None,
        ["PATCH /guilds/{guild_id}/stickers/{sticker_id}"] = RoutePermissions.None,
        ["DELETE /guilds/{guild_id}/stickers/{sticker_id}"] = RoutePermissions.None,
        ["GET /channels/{channel_id}/webhooks"] = RequiredPermissions.All(global::NetCord.Permissions.ManageWebhooks),
        ["POST /channels/{channel_id}/webhooks"] = RequiredPermissions.All(global::NetCord.Permissions.ManageWebhooks),
        ["GET /guilds/{guild_id}/webhooks"] = RequiredPermissions.All(global::NetCord.Permissions.ManageWebhooks),
        // MANAGE_WEBHOOKS is that of the target channel the body names, judged by the operation (channel.mdx).
        ["POST /channels/{channel_id}/followers"] = RoutePermissions.None,
        // Group DM only: a private channel has no permission.
        ["PUT /channels/{channel_id}/recipients/{user_id}"] = RoutePermissions.None,
        ["DELETE /channels/{channel_id}/recipients/{user_id}"] = RoutePermissions.None,
        // Without READ_MESSAGE_HISTORY the list is empty (message.mdx): a rule of the operation, not a refusal.
        ["GET /channels/{channel_id}/messages"] = RoutePermissions.None,
        ["GET /channels/{channel_id}/messages/{message_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ReadMessageHistory),
        ["POST /channels/{channel_id}/messages"] = RequiredPermissions.All(global::NetCord.Permissions.SendMessages),
        ["POST /channels/{channel_id}/messages/bulk-delete"] = RequiredPermissions.All(global::NetCord.Permissions.ManageMessages),
        // Editing and deleting depend on the author of the message, judged by the operation (message.mdx).
        ["PATCH /channels/{channel_id}/messages/{message_id}"] = RoutePermissions.None,
        ["DELETE /channels/{channel_id}/messages/{message_id}"] = RoutePermissions.None,
        // MANAGE_MESSAGES too for another author's message, judged by the operation (message.mdx).
        ["POST /channels/{channel_id}/messages/{message_id}/crosspost"] = RequiredPermissions.All(global::NetCord.Permissions.SendMessages),
        ["GET /channels/{channel_id}/messages/pins"] = RoutePermissions.None,
        ["PUT /channels/{channel_id}/messages/pins/{message_id}"] = RequiredPermissions.All(global::NetCord.Permissions.PinMessages),
        ["DELETE /channels/{channel_id}/messages/pins/{message_id}"] = RequiredPermissions.All(global::NetCord.Permissions.PinMessages),
        // Ending a poll takes nothing but being its author (ADR 0021, § 5), and reading its voters nothing (§ 7) (hypotheses, UR-233).
        ["GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}"] = RoutePermissions.None,
        ["POST /channels/{channel_id}/polls/{message_id}/expire"] = RoutePermissions.None,
        // Hypothesis: the docs cite no permission for the typing indicator (ADR 0019).
        ["POST /channels/{channel_id}/typing"] = RequiredPermissions.All(global::NetCord.Permissions.SendMessages),
        // MANAGE_ROLES for `permission_overwrites`, and the bits of each overwrite, are judged by the operation (channel.mdx, guild.mdx).
        ["PATCH /channels/{channel_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageChannels),
        ["DELETE /channels/{channel_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageChannels),
        ["POST /guilds/{guild_id}/channels"] = RequiredPermissions.All(global::NetCord.Permissions.ManageChannels),
        // Each entry of the batch has its own rights, judged by the operation (guild.mdx, Modify Guild Channel Positions).
        ["PATCH /guilds/{guild_id}/channels"] = RoutePermissions.None,
        ["PUT /channels/{channel_id}/permissions/{overwrite_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        ["DELETE /channels/{channel_id}/permissions/{overwrite_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageRoles),
        ["POST /channels/{channel_id}/messages/{message_id}/threads"] = RequiredPermissions.All(
            global::NetCord.Permissions.CreatePublicThreads
        ),
        // The permission depends on the thread the body asks for: judged by the operation (ADR 0020, § 2).
        ["POST /channels/{channel_id}/threads"] = RoutePermissions.None,
        // Seeing the thread is enough to join, leave and read its members (hypothesis, docs/technical/rest-validation.md, "Fils").
        ["PUT /channels/{channel_id}/thread-members/@me"] = RoutePermissions.None,
        ["DELETE /channels/{channel_id}/thread-members/@me"] = RoutePermissions.None,
        ["GET /channels/{channel_id}/thread-members/{user_id}"] = RoutePermissions.None,
        ["GET /channels/{channel_id}/thread-members"] = RoutePermissions.None,
        // Read as SEND_MESSAGES_IN_THREADS in a thread (topics/threads.mdx).
        ["PUT /channels/{channel_id}/thread-members/{user_id}"] = RequiredPermissions.All(global::NetCord.Permissions.SendMessages),
        // MANAGE_THREADS or the creator of a private thread: judged by the operation.
        ["DELETE /channels/{channel_id}/thread-members/{user_id}"] = RoutePermissions.None,
        // The list leaves out the threads the bot does not see (hypothesis).
        ["GET /guilds/{guild_id}/threads/active"] = RoutePermissions.None,
        ["GET /channels/{channel_id}/threads/archived/public"] = RequiredPermissions.All(global::NetCord.Permissions.ReadMessageHistory),
        ["GET /channels/{channel_id}/threads/archived/private"] = RequiredPermissions.All(
            global::NetCord.Permissions.ReadMessageHistory | global::NetCord.Permissions.ManageThreads
        ),
        // What a scheduled event takes depends on its type, its channel and its creator, and is judged after the event is found and seen: by
        // the operation (guild-scheduled-event.mdx, "Permissions Requirements").
        ["GET /guilds/{guild_id}/scheduled-events"] = RoutePermissions.None,
        ["POST /guilds/{guild_id}/scheduled-events"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}"] = RoutePermissions.None,
        ["PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}"] = RoutePermissions.None,
        ["DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}"] = RoutePermissions.None,
        ["GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users"] = RoutePermissions.None,
        // MODERATE_MEMBERS for a timeout action is judged by the operation (auto-moderation.mdx).
        ["GET /guilds/{guild_id}/auto-moderation/rules"] = RequiredPermissions.All(global::NetCord.Permissions.ManageGuild),
        ["POST /guilds/{guild_id}/auto-moderation/rules"] = RequiredPermissions.All(global::NetCord.Permissions.ManageGuild),
        ["GET /guilds/{guild_id}/auto-moderation/rules/{rule_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageGuild),
        ["PATCH /guilds/{guild_id}/auto-moderation/rules/{rule_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageGuild),
        ["DELETE /guilds/{guild_id}/auto-moderation/rules/{rule_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageGuild),
        // MANAGE_ROLES and the hierarchy for `role_ids` are judged by the operation (channel.mdx).
        ["GET /channels/{channel_id}/invites"] = RequiredPermissions.All(global::NetCord.Permissions.ManageChannels),
        ["POST /channels/{channel_id}/invites"] = RequiredPermissions.All(global::NetCord.Permissions.CreateInstantInvite),
        ["GET /guilds/{guild_id}/invites"] = RequiredPermissions.Any(
            global::NetCord.Permissions.ManageGuild | global::NetCord.Permissions.ViewAuditLog
        ),
    };

    /// <summary>What a route requires instead when its channel is a thread (ADR 0020, § 4); every other route requires the same.</summary>
    private static readonly Dictionary<string, RequiredPermissions> DeclaredThreadPermissions = new(StringComparer.Ordinal)
    {
        // The rights depend on the fields sent and on who created the thread: judged by the operation.
        ["PATCH /channels/{channel_id}"] = RoutePermissions.None,
        ["DELETE /channels/{channel_id}"] = RequiredPermissions.All(global::NetCord.Permissions.ManageThreads),
    };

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
                    problems.Add($"{binding.Key}: a channel route must declare RouteScope.Channel(permissions)");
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
                    problems.Add($"{binding.Key}: a guild route must declare RouteScope.Guild({profile}, {order}, permissions)");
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
    public void Bindings_WithAScope_DeclareTheDocumentedPermissions()
    {
        var problems = new List<string>();
        foreach (var binding in RestRoutes.Bindings.Where(binding => binding.Scope is not null))
        {
            var permissions = binding.Scope!.Permissions;
            if (!DeclaredRoutePermissions.TryGetValue(binding.Key, out var expected))
            {
                problems.Add($"{binding.Key}: add the documented permissions of this route to the table of this test");
            }
            else if (permissions != expected)
            {
                problems.Add($"{binding.Key}: declares {permissions}, the table of this test says {expected}");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Bindings_WithAScope_DeclareWhatAThreadRequiresInstead()
    {
        var declared = RestRoutes
            .Bindings.Where(binding => binding.Scope?.ThreadPermissions is not null)
            .ToDictionary(binding => binding.Key, binding => binding.Scope!.ThreadPermissions!.Value, StringComparer.Ordinal);

        Assert.Equal(
            DeclaredThreadPermissions.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            declared.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        );
    }

    [Fact]
    public void PermissionTable_EveryKey_IsARealBindingWithAScope()
    {
        var scoped = RestRoutes.Bindings.Where(binding => binding.Scope is not null).Select(binding => binding.Key).ToHashSet();

        Assert.All(DeclaredRoutePermissions.Keys, key => Assert.Contains(key, scoped));
    }

    [Fact]
    public void RestSources_ScannedForPermissionBits_ReadNone()
    {
        // ADR 0019, § 2: the state computes every permission; a handler of Rest/ never reads a bit. A binding names a RoutePermissions constant.
        var rest = Path.Combine(RestIsolationScanner.FindRepositoryRoot(), "src", "Enx.NetCord.Testing", "Rest");
        var names = string.Join('|', Enum.GetNames<global::NetCord.Permissions>());
        var bit = new Regex($@"\bPermissions\.({names})\b|\bAllPermissions\b|PermissionsUnderLock", RegexOptions.CultureInvariant);
        var files = Directory.GetFiles(rest, "*.cs", SearchOption.AllDirectories);

        Assert.NotEmpty(files);
        Assert.Empty(files.Where(file => bit.IsMatch(File.ReadAllText(file))).Select(Path.GetFileName));
    }

    [Fact]
    public void Bindings_WithAPrecondition_AreOnlyThoseAnObservationOrdersBeforeTheAccess()
    {
        // ADR 0005, amendment 05I, point 5: a lookup before the access is reserved for an observed order. UR-019: the user of these two.
        string[] observed = ["GET /guilds/{guild_id}/members/{user_id}", "PATCH /guilds/{guild_id}/members/{user_id}"];

        var declared = RestRoutes.Bindings.Where(binding => binding.Precondition is not null).Select(binding => binding.Key);

        Assert.Equal(observed, declared.Order(StringComparer.Ordinal));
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
