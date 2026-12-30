using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.ScheduledEvents.ScheduledEventTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.AutoModeration;

/// <summary>
/// The five auto moderation rule routes (M4-REST-07C, ADR 0022) through the real NetCord <see cref="RestClient"/>. The bounds are those of
/// the spec and of the docs; the codes of the field errors, the order of the refusals and the replacement of the metadata are hypotheses,
/// to confirm with UR-241.
/// </summary>
public sealed class AutoModerationRuleRouteTests
{
    private const string List = "GET /guilds/{guild_id}/auto-moderation/rules";
    private const string Create = "POST /guilds/{guild_id}/auto-moderation/rules";
    private const string Get = "GET /guilds/{guild_id}/auto-moderation/rules/{rule_id}";
    private const string Modify = "PATCH /guilds/{guild_id}/auto-moderation/rules/{rule_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/auto-moderation/rules/{rule_id}";

    private sealed record Context(FakeDiscord Discord, RestClient Rest, SeededGuild Guild, SeededTextChannel Alerts) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }

        public Task<AutoModerationRule> CreateAsync(AutoModerationRuleProperties rule) =>
            Rest.CreateAutoModerationRuleAsync(Guild.Id, rule, cancellationToken: Ct);

        public Task<AutoModerationRule> GetAsync(ulong ruleId) => Rest.GetAutoModerationRuleAsync(Guild.Id, ruleId, cancellationToken: Ct);

        public Task<AutoModerationRule> ModifyAsync(ulong ruleId, Action<AutoModerationRuleOptions> action) =>
            Rest.ModifyAutoModerationRuleAsync(Guild.Id, ruleId, action, cancellationToken: Ct);

        public Task DeleteAsync(ulong ruleId) => Rest.DeleteAutoModerationRuleAsync(Guild.Id, ruleId, cancellationToken: Ct);

        public JsonElement LastResponse => Discord.Recorded.Requests[^1].ResponseBody!.Value;

        public async Task<string[]> FieldErrorsAsync(Func<Task> call)
        {
            await RefusedAsync(HttpStatusCode.BadRequest, 50035, call);
            return FieldErrors(LastResponse);
        }

        /// <summary>Sends a body NetCord cannot write, to the rules of the guild or, with a suffix, to one of them.</summary>
        public async Task<JsonElement> SendRawAsync(HttpMethod method, string body, string suffix = "")
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            try
            {
                await using var stream = await Rest.SendRequestAsync(
                    method,
                    content,
                    FormattableStringFactory.Create($"/guilds/{Guild.Id}/auto-moderation/rules{suffix}"),
                    cancellationToken: Ct
                );
            }
            catch (RestException) { }

            return LastResponse;
        }
    }

    private static Context NewContext(Permissions? botPermissions = null)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: botPermissions ?? Permissions.Administrator);
        if (botPermissions is not null)
        {
            guild.SetRolePermissions(guild.Id, default);
        }

        return new Context(discord, discord.CreateRestClient(), guild, guild.TextChannel("mod-log"));
    }

    private static AutoModerationRuleProperties Rule(
        AutoModerationRuleTriggerType type = AutoModerationRuleTriggerType.Keyword,
        AutoModerationRuleTriggerMetadataProperties? metadata = null,
        params AutoModerationActionProperties[] actions
    ) =>
        new(
            "rule",
            AutoModerationRuleEventType.MessageSend,
            type,
            actions.Length == 0 ? [new(AutoModerationActionType.BlockMessage)] : actions
        )
        {
            TriggerMetadata = metadata,
        };

    private static AutoModerationActionProperties Alert(ulong channelId) =>
        new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = channelId } };

    private static AutoModerationActionProperties Timeout(int seconds = 60) =>
        new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = seconds } };

    [Fact]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(List)]
    public async Task CreateRule_WithEveryField_IsReadBack()
    {
        await using var c = NewContext();
        var vip = c.Guild.Role("vip");
        var properties = Rule(
            metadata: new()
            {
                KeywordFilter = ["*spoiler*"],
                RegexPatterns = ["(unclosed"],
                AllowList = ["spoiler alert"],
            },
            actions:
            [
                new(AutoModerationActionType.BlockMessage) { Metadata = new() { CustomMessage = "No spoilers" } },
                Alert(c.Alerts.Id),
                Timeout(),
            ]
        );
        properties.Enabled = true;
        properties.ExemptRoles = [vip];
        properties.ExemptChannels = [c.Alerts.Id];

        var created = await c.CreateAsync(properties);
        var read = await c.GetAsync(created.Id);

        Assert.Equal(c.Discord.ApplicationId, read.CreatorId);
        Assert.Equal(
            (c.Guild.Id, "rule", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Keyword, true),
            (read.GuildId, read.Name, read.EventType, read.TriggerType, read.Enabled)
        );
        // No pattern is compiled: an invalid one is kept as it is (ADR 0022, § 5).
        Assert.Equal("(unclosed", Assert.Single(read.TriggerMetadata.RegexPatterns!));
        Assert.Equal("*spoiler*", Assert.Single(read.TriggerMetadata.KeywordFilter!));
        Assert.Equal("spoiler alert", Assert.Single(read.TriggerMetadata.AllowList!));
        Assert.Equal(
            [("No spoilers", null, null), (null, c.Alerts.Id, null), (null, null, (int?)60)],
            read.Actions.Select(action => (action.Metadata!.CustomMessage, action.Metadata.ChannelId, action.Metadata.DurationSeconds))
        );
        Assert.Equal([vip], read.ExemptRoles);
        Assert.Equal([c.Alerts.Id], read.ExemptChannels);
        var listed = Assert.Single(await c.Rest.GetAutoModerationRulesAsync(c.Guild.Id, cancellationToken: Ct));
        Assert.Equal(created.Id, listed.Id);
    }

    [Theory]
    [Parity(Create)]
    [InlineData(AutoModerationRuleTriggerType.Keyword, "allow_list,keyword_filter,regex_patterns")]
    [InlineData(AutoModerationRuleTriggerType.Spam, "")]
    [InlineData(AutoModerationRuleTriggerType.KeywordPreset, "allow_list,presets")]
    [InlineData(AutoModerationRuleTriggerType.MentionSpam, "mention_raid_protection_enabled,mention_total_limit")]
    public async Task CreateRule_WritesTheKeysOfItsTriggerTypeAndNoOther(AutoModerationRuleTriggerType type, string keys)
    {
        await using var c = NewContext();

        // NetCord writes every key, null included: those of another type are ignored.
        await c.CreateAsync(Rule(type, new()));

        var metadata = c.LastResponse.GetProperty("trigger_metadata");
        Assert.Equal(keys, string.Join(',', metadata.EnumerateObject().Select(key => key.Name).Order(StringComparer.Ordinal)));
        Assert.False(c.LastResponse.GetProperty("enabled").GetBoolean());
        Assert.Equal("{}", c.LastResponse.GetProperty("actions")[0].GetProperty("metadata").GetRawText());
    }

    [Fact]
    [Parity(Create)]
    public async Task CreateRule_ForeignKeys_AreIgnoredWhateverTheirValue()
    {
        await using var c = NewContext();

        var created = await c.SendRawAsync(
            HttpMethod.Post,
            """
            {"name":"x","event_type":1,"trigger_type":3,"trigger_metadata":{"mention_total_limit":"many","keyword_filter":7},
             "actions":[{"type":1,"metadata":{"channel_id":"nope","duration_seconds":-4}}]}
            """
        );

        Assert.Equal("{}", created.GetProperty("trigger_metadata").GetRawText());
        Assert.Equal("{}", created.GetProperty("actions")[0].GetProperty("metadata").GetRawText());
    }

    [Theory]
    [Parity(Create)]
    [Parity("50035")]
    [InlineData("{}", "actions BASE_TYPE_REQUIRED,event_type BASE_TYPE_REQUIRED,name BASE_TYPE_REQUIRED,trigger_type BASE_TYPE_REQUIRED")]
    [InlineData("""{"name":"","event_type":1,"trigger_type":1,"actions":[{"type":1}]}""", "name BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"name":"x","event_type":3,"trigger_type":1,"actions":[{"type":1}]}""", "event_type ENUM_TYPE_COERCE")]
    [InlineData("""{"name":"x","event_type":1,"trigger_type":2,"actions":[{"type":1}]}""", "trigger_type ENUM_TYPE_COERCE")]
    [InlineData("""{"name":"x","event_type":2,"trigger_type":1,"actions":[{"type":1}]}""", "event_type AUTO_MODERATION_INVALID")]
    [InlineData("""{"name":"x","event_type":1,"trigger_type":4,"actions":[{"type":1}]}""", "trigger_metadata BASE_TYPE_REQUIRED")]
    [InlineData(
        """{"name":"x","event_type":2,"trigger_type":6,"actions":[{"type":4}],"trigger_metadata":null}""",
        "trigger_metadata BASE_TYPE_REQUIRED"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":6,"actions":[{"type":1}],"trigger_metadata":{}}""",
        "event_type AUTO_MODERATION_INVALID"
    )]
    [InlineData("""{"name":"x","event_type":1,"trigger_type":1,"actions":[]}""", "actions BASE_TYPE_BAD_LENGTH")]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":1,"actions":[{"type":1},{"type":1},{"type":1},{"type":1},{"type":1},{"type":1}]}""",
        "actions BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData("""{"name":"x","event_type":1,"trigger_type":1,"actions":[{}]}""", "actions.0.type BASE_TYPE_REQUIRED")]
    [InlineData("""{"name":"x","event_type":1,"trigger_type":1,"actions":[{"type":5}]}""", "actions.0.type ENUM_TYPE_COERCE")]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":1,"actions":[{"type":2},{"type":3,"metadata":{"duration_seconds":null}}]}""",
        "actions.0.metadata.channel_id BASE_TYPE_REQUIRED,actions.1.metadata.duration_seconds BASE_TYPE_REQUIRED"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":1,"actions":[{"type":3,"metadata":{"duration_seconds":2419201}}]}""",
        "actions.0.metadata.duration_seconds NUMBER_TYPE_MAX"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":3,"actions":[{"type":3,"metadata":{"duration_seconds":1}}]}""",
        "actions.0.type AUTO_MODERATION_INVALID"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":1,"actions":[{"type":1}],"trigger_metadata":{"keyword_filter":[""]}}""",
        "trigger_metadata.keyword_filter.0 BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":4,"actions":[{"type":1}],"trigger_metadata":{"presets":[1,1]}}""",
        "trigger_metadata.presets BASE_TYPE_ARRAY_UNIQUE"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":4,"actions":[{"type":1}],"trigger_metadata":{"presets":[4]}}""",
        "trigger_metadata.presets.0 ENUM_TYPE_COERCE"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":5,"actions":[{"type":1}],"trigger_metadata":{"mention_total_limit":51}}""",
        "trigger_metadata.mention_total_limit NUMBER_TYPE_MAX"
    )]
    [InlineData(
        """{"name":"x","event_type":1,"trigger_type":1,"actions":[{"type":1}],"exempt_roles":["1","1"]}""",
        "exempt_roles BASE_TYPE_ARRAY_UNIQUE"
    )]
    public async Task CreateRule_InvalidBody_Returns50035AndCreatesNothing(string body, string expected)
    {
        await using var c = NewContext();

        var response = await c.SendRawAsync(HttpMethod.Post, body);

        Assert.Equal(expected.Split(','), FieldErrors(response));
        Assert.Empty(await c.Rest.GetAutoModerationRulesAsync(c.Guild.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity(Create)]
    [InlineData(AutoModerationRuleTriggerType.Keyword, 100, 101, "trigger_metadata.allow_list BASE_TYPE_MAX_LENGTH")]
    [InlineData(AutoModerationRuleTriggerType.KeywordPreset, 1000, 1001, "trigger_metadata.allow_list BASE_TYPE_MAX_LENGTH")]
    public async Task CreateRule_AllowList_IsBoundedByTheTriggerType(
        AutoModerationRuleTriggerType type,
        int most,
        int tooMany,
        string expected
    )
    {
        await using var c = NewContext();
        AutoModerationRuleProperties WithAllowList(int count) =>
            Rule(type, new() { AllowList = [.. Enumerable.Range(0, count).Select(i => $"w{i}")] });

        Assert.Equal([expected], await c.FieldErrorsAsync(() => c.CreateAsync(WithAllowList(tooMany))));
        Assert.Equal(most, (await c.CreateAsync(WithAllowList(most))).TriggerMetadata.AllowList!.Count);
    }

    [Fact]
    [Parity(Create)]
    [Parity("50035")]
    public async Task CreateRule_AlertChannelOrLimit_AreRefusedByTheState()
    {
        await using var c = NewContext();
        var category = c.Guild.Category("category");

        Assert.Equal(
            ["actions.1.metadata.channel_id AUTO_MODERATION_INVALID"],
            await c.FieldErrorsAsync(() => c.CreateAsync(Rule(actions: [new(AutoModerationActionType.BlockMessage), Alert(category.Id)])))
        );
        await c.CreateAsync(Rule(AutoModerationRuleTriggerType.Spam));
        Assert.Equal(
            ["trigger_type AUTO_MODERATION_INVALID"],
            await c.FieldErrorsAsync(() => c.CreateAsync(Rule(AutoModerationRuleTriggerType.Spam)))
        );
        Assert.Single(await c.Rest.GetAutoModerationRulesAsync(c.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyRule_ReplacesWhatIsSentAndKeepsTheRest()
    {
        await using var c = NewContext();
        var created = await c.CreateAsync(
            Rule(metadata: new() { KeywordFilter = ["a"], AllowList = ["b"] }, actions: [Alert(c.Alerts.Id)])
        );

        var renamed = await c.ModifyAsync(created.Id, options => options.Name = "Renamed");
        var replaced = await c.ModifyAsync(created.Id, options =>
        {
            options.Enabled = true;
            options.Actions = [new(AutoModerationActionType.BlockMessage)];
            options.TriggerMetadata = new() { KeywordFilter = ["c"] };
        });

        Assert.Equal(
            ("Renamed", "a", "b"),
            (renamed.Name, renamed.TriggerMetadata.KeywordFilter![0], renamed.TriggerMetadata.AllowList![0])
        );
        Assert.Equal(("Renamed", true, "c"), (replaced.Name, replaced.Enabled, replaced.TriggerMetadata.KeywordFilter![0]));
        // The metadata is replaced as a whole (AM7).
        Assert.Empty(replaced.TriggerMetadata.AllowList!);
        Assert.Equal(AutoModerationActionType.BlockMessage, Assert.Single(replaced.Actions).Type);
    }

    [Fact]
    [Parity(Modify)]
    [Parity("50035")]
    public async Task ModifyRule_JudgesWhatIsSentAgainstTheTriggerTypeOfTheRule()
    {
        await using var c = NewContext();
        var keyword = await c.CreateAsync(Rule());
        var spam = await c.CreateAsync(Rule(AutoModerationRuleTriggerType.Spam));

        Assert.Equal(
            ["trigger_metadata.allow_list BASE_TYPE_MAX_LENGTH"],
            await c.FieldErrorsAsync(() =>
                c.ModifyAsync(keyword.Id, options =>
                    options.TriggerMetadata = new() { AllowList = [.. Enumerable.Range(0, 101).Select(i => $"w{i}")] }
                )
            )
        );
        Assert.Equal(
            ["event_type AUTO_MODERATION_INVALID"],
            await c.FieldErrorsAsync(() => c.ModifyAsync(keyword.Id, o => o.EventType = AutoModerationRuleEventType.UserUpdate))
        );
        Assert.Equal(
            ["actions.0.type AUTO_MODERATION_INVALID"],
            await c.FieldErrorsAsync(() => c.ModifyAsync(spam.Id, o => o.Actions = [Timeout()]))
        );
        Assert.Equal(AutoModerationActionType.BlockMessage, Assert.Single((await c.GetAsync(spam.Id)).Actions).Type);
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyRule_TriggerType_IsIgnored()
    {
        await using var c = NewContext();
        var created = await c.CreateAsync(Rule());

        var response = await c.SendRawAsync(HttpMethod.Patch, """{"trigger_type":5,"enabled":null}""", $"/{created.Id}");

        Assert.Equal(1, response.GetProperty("trigger_type").GetInt32());
    }

    [Fact]
    [Parity(Delete)]
    [Parity(Get)]
    [Parity(Modify)]
    public async Task Rule_UnknownDeletedOrOfAnotherGuild_Returns404WithCode0()
    {
        await using var c = NewContext();
        var other = c.Discord.Seed.Guild("Other");
        var elsewhere = other.AutoModerationRule(Rule());
        var created = await c.CreateAsync(Rule());
        await c.DeleteAsync(created.Id);

        foreach (var ruleId in new[] { created.Id, elsewhere, 1UL })
        {
            await RefusedAsync(HttpStatusCode.NotFound, 0, () => c.GetAsync(ruleId));
            await RefusedAsync(HttpStatusCode.NotFound, 0, () => c.ModifyAsync(ruleId, o => o.Name = "x"));
            await RefusedAsync(HttpStatusCode.NotFound, 0, () => c.DeleteAsync(ruleId));
        }
    }

    [Fact]
    [Parity(List)]
    [Parity(Get)]
    [Parity("50013")]
    public async Task Rules_WithoutManageGuild_Return50013()
    {
        await using var c = NewContext(Permissions.ManageChannels | Permissions.ModerateUsers);
        var rule = c.Guild.AutoModerationRule(Rule());

        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => c.Rest.GetAutoModerationRulesAsync(c.Guild.Id, cancellationToken: Ct));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => c.GetAsync(rule));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => c.CreateAsync(Rule(AutoModerationRuleTriggerType.Spam)));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => c.ModifyAsync(rule, o => o.Name = "x"));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => c.DeleteAsync(rule));
    }

    [Fact]
    [Parity(Create)]
    [Parity(Modify)]
    [Parity("50013")]
    public async Task TimeoutAction_WithoutModerateMembers_Returns50013OnlyWhenSent()
    {
        await using var c = NewContext(Permissions.ManageGuild);
        var seeded = c.Guild.AutoModerationRule(Rule(actions: [Timeout()]));

        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => c.CreateAsync(Rule(actions: [Timeout()])));
        await RefusedAsync(HttpStatusCode.Forbidden, 50013, () => c.ModifyAsync(seeded, o => o.Actions = [Timeout(30)]));

        // The rule keeps its timeout: only the actions of the request are judged (AM5).
        Assert.Equal("x", (await c.ModifyAsync(seeded, o => o.Name = "x")).Name);
        Assert.Single(await c.Rest.GetAutoModerationRulesAsync(c.Guild.Id, cancellationToken: Ct));
    }
}
