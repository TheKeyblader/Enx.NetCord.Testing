using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Conformance.GuildFeatureShapes;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Auto moderation driven through the real NetCord <see cref="RestClient"/> (<c>developers/resources/auto-moderation.mdx</c>), with every
/// response checked against the OpenAPI contract. The statuses of the refusals, the answer for an unknown rule, what a sent trigger
/// metadata replaces and the keys a rule is rendered with are hypotheses, to confirm with UR-241.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class AutoModerationConformanceTests
{
    private const string List = "GET /guilds/{guild_id}/auto-moderation/rules";
    private const string Create = "POST /guilds/{guild_id}/auto-moderation/rules";
    private const string Get = "GET /guilds/{guild_id}/auto-moderation/rules/{rule_id}";
    private const string Modify = "PATCH /guilds/{guild_id}/auto-moderation/rules/{rule_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/auto-moderation/rules/{rule_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(List)]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [InlineData(AutoModerationRuleTriggerType.Keyword)]
    [InlineData(AutoModerationRuleTriggerType.Spam)]
    [InlineData(AutoModerationRuleTriggerType.KeywordPreset)]
    [InlineData(AutoModerationRuleTriggerType.MentionSpam)]
    [InlineData(AutoModerationRuleTriggerType.UserProfile)]
    public async Task RuleLifecycle_OfEveryTriggerType_ConformsToTheContract(AutoModerationRuleTriggerType type)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alerts = guild.TextChannel("mod-log");
        var profile = type == AutoModerationRuleTriggerType.UserProfile;
        List<AutoModerationActionProperties> actions = profile
            ? [new(AutoModerationActionType.BlockUserInteraction)]
            :
            [
                new(AutoModerationActionType.BlockMessage) { Metadata = new() { CustomMessage = "No" } },
                new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = alerts.Id } },
            ];
        if (type is AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.MentionSpam)
        {
            actions.Add(new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } });
        }

        using var rest = discord.CreateRestClient();

        var created = await rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new AutoModerationRuleProperties(
                "rule",
                profile ? AutoModerationRuleEventType.UserUpdate : AutoModerationRuleEventType.MessageSend,
                type,
                actions
            )
            {
                TriggerMetadata = new() { Presets = [AutoModerationRuleKeywordPresetType.Slurs], KeywordFilter = ["a"] },
                ExemptChannels = [alerts.Id],
            },
            cancellationToken: Ct
        );
        await rest.ModifyAutoModerationRuleAsync(guild.Id, created.Id, options => options.Enabled = true, cancellationToken: Ct);
        var read = await rest.GetAutoModerationRuleAsync(guild.Id, created.Id, cancellationToken: Ct);
        var listed = await rest.GetAutoModerationRulesAsync(guild.Id, cancellationToken: Ct);
        await rest.DeleteAutoModerationRuleAsync(guild.Id, created.Id, cancellationToken: Ct);

        Assert.True(read.Enabled);
        Assert.Equal(created.Id, Assert.Single(listed).Id);
        ContractAssert.Conforms(discord, List, Create, Get, Modify, Delete);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task AlertMessage_OfATriggeredRule_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alerts = guild.TextChannel("mod-log");
        var alice = guild.Member("alice");
        var rule = guild.AutoModerationRule(
            new AutoModerationRuleProperties(
                "rule",
                AutoModerationRuleEventType.MessageSend,
                AutoModerationRuleTriggerType.Keyword,
                [new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = alerts.Id } }]
            )
            {
                Enabled = true,
            }
        );
        general.TriggerAutoModeration(rule, "a spoiler", alice, "*spoiler*", "spoiler");
        using var rest = discord.CreateRestClient();

        var sent = Assert.Single(await rest.GetMessagesAsync(alerts.Id).ToListAsync(Ct));
        var alert = await rest.GetMessageAsync(alerts.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal((MessageType.AutoModerationAction, alice), (alert.Type, alert.Author.Id));
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(List)]
    [InlineData(AutoModerationRuleTriggerType.Keyword, "KeywordRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.Spam, "MLSpamRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.KeywordPreset, "DefaultKeywordRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.MentionSpam, "MentionSpamRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.UserProfile, "UserProfileRuleResponse")]
    public async Task CreateAutoModerationRuleAsync_EveryTriggerAndActionType_IsReadBackWithTheSameValues(
        AutoModerationRuleTriggerType type,
        string schema
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alerts = guild.TextChannel("mod-log");
        var role = guild.Role("trusted");
        using var rest = discord.CreateRestClient();
        var bot = await rest.GetCurrentUserAsync(cancellationToken: Ct);
        var profile = type == AutoModerationRuleTriggerType.UserProfile;

        List<AutoModerationActionProperties> actions = [Alert(alerts.Id)];
        List<string> expectedActions = [$"SendAlertMessage({alerts.Id}||)"];
        if (profile)
        {
            actions.Add(new(AutoModerationActionType.BlockUserInteraction));
            expectedActions.Add("BlockUserInteraction(||)");
        }
        else
        {
            actions.Add(new(AutoModerationActionType.BlockMessage) { Metadata = new() { CustomMessage = "No" } });
            expectedActions.Add("BlockMessage(||No)");
        }

        // auto-moderation.mdx: a TIMEOUT action is only for KEYWORD and MENTION_SPAM rules.
        if (type is AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.MentionSpam)
        {
            actions.Add(new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } });
            expectedActions.Add("Timeout(|60|)");
        }

        // auto-moderation.mdx, « Trigger Metadata »: every key of the trigger type, filled.
        AutoModerationRuleTriggerMetadataProperties? metadata = type switch
        {
            AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.UserProfile => new()
            {
                KeywordFilter = ["cat*", "*dog"],
                RegexPatterns = ["(b|c)at"],
                AllowList = ["catalog"],
            },
            AutoModerationRuleTriggerType.KeywordPreset => new()
            {
                Presets =
                [
                    AutoModerationRuleKeywordPresetType.Profanity,
                    AutoModerationRuleKeywordPresetType.SexualContent,
                    AutoModerationRuleKeywordPresetType.Slurs,
                ],
                AllowList = ["catalog"],
            },
            AutoModerationRuleTriggerType.MentionSpam => new() { MentionTotalLimit = 7, MentionRaidProtectionEnabled = true },
            _ => null,
        };

        var created = await rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new AutoModerationRuleProperties(
                "rule",
                profile ? AutoModerationRuleEventType.UserUpdate : AutoModerationRuleEventType.MessageSend,
                type,
                actions
            )
            {
                TriggerMetadata = metadata,
                Enabled = true,
                ExemptRoles = [role],
                ExemptChannels = [alerts.Id],
            },
            cancellationToken: Ct
        );
        var createdWire = LastBody(discord);
        var read = await rest.GetAutoModerationRuleAsync(guild.Id, created.Id, cancellationToken: Ct);
        var readWire = LastBody(discord);
        var listed = Assert.Single(await rest.GetAutoModerationRulesAsync(guild.Id, cancellationToken: Ct));
        var listedWire = Assert.Single(LastBody(discord).EnumerateArray());

        var keyword = type is AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.UserProfile;
        var preset = type == AutoModerationRuleTriggerType.KeywordPreset;
        var mentions = type == AutoModerationRuleTriggerType.MentionSpam;
        var expected = new RuleValues(
            created.Id,
            guild.Id,
            bot.Id,
            "rule",
            profile ? AutoModerationRuleEventType.UserUpdate : AutoModerationRuleEventType.MessageSend,
            type,
            Enabled: true,
            KeywordFilter: keyword ? "[cat*,*dog]" : null,
            RegexPatterns: keyword ? "[(b|c)at]" : null,
            AllowList: keyword || preset ? "[catalog]" : null,
            Presets: preset ? "[Profanity,SexualContent,Slurs]" : null,
            MentionTotalLimit: mentions ? 7 : null,
            MentionRaidProtection: mentions,
            string.Join(" ", expectedActions),
            $"[{role}]",
            $"[{alerts.Id}]"
        );
        Assert.All([created, read, listed], rule => Assert.Equal(expected, Values(rule)));
        Same(createdWire, readWire);
        Same(createdWire, listedWire);
        ThreadShape.Conforms(createdWire, schema);
        ContractAssert.Conforms(discord, Create, Get, List);
    }

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [InlineData(AutoModerationRuleTriggerType.Keyword, "KeywordRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.Spam, "MLSpamRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.MentionSpam, "MentionSpamRuleResponse")]
    public async Task CreateAutoModerationRuleAsync_WithoutOptionalFields_ReturnsTheDefaults(
        AutoModerationRuleTriggerType type,
        string schema
    )
    {
        // Types 4 and 6 require trigger_metadata (spec), so they have no such form.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new AutoModerationRuleProperties(
                "rule",
                AutoModerationRuleEventType.MessageSend,
                type,
                [new(AutoModerationActionType.BlockMessage)]
            ),
            cancellationToken: Ct
        );
        var createdWire = LastBody(discord);
        var read = await rest.GetAutoModerationRuleAsync(guild.Id, created.Id, cancellationToken: Ct);

        // Without a value, the keys of the trigger type are there, empty or zero (AM8, UR-241).
        var keyword = type == AutoModerationRuleTriggerType.Keyword;
        Assert.False(read.Enabled);
        Assert.Empty(read.ExemptRoles);
        Assert.Empty(read.ExemptChannels);
        Assert.Equal("BlockMessage(||)", Value(Assert.Single(read.Actions)));
        Assert.Equal(
            (keyword ? 0 : null, keyword ? 0 : null),
            (read.TriggerMetadata.KeywordFilter?.Count, read.TriggerMetadata.RegexPatterns?.Count)
        );
        Assert.Equal(type == AutoModerationRuleTriggerType.MentionSpam ? 0 : null, read.TriggerMetadata.MentionTotalLimit);
        Assert.False(read.TriggerMetadata.MentionRaidProtectionEnabled);
        Assert.Equal(Values(created), Values(read));
        Same(createdWire, LastBody(discord));
        ThreadShape.Conforms(createdWire, schema);
        ContractAssert.Conforms(discord, Create, Get);
    }

    [Fact]
    [Parity(Modify)]
    [Parity(Get)]
    public async Task ModifyAutoModerationRuleAsync_EveryField_IsReadBackWithTheSameValues()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alerts = guild.TextChannel("mod-log");
        var role = guild.Role("trusted");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new AutoModerationRuleProperties(
                "rule",
                AutoModerationRuleEventType.MessageSend,
                AutoModerationRuleTriggerType.Keyword,
                [new(AutoModerationActionType.BlockMessage)]
            )
            {
                TriggerMetadata = new() { KeywordFilter = ["a"] },
            },
            cancellationToken: Ct
        );

        var modified = await rest.ModifyAutoModerationRuleAsync(
            guild.Id,
            created.Id,
            options =>
            {
                options.Name = "Renamed";
                options.EventType = AutoModerationRuleEventType.MessageSend;
                options.TriggerMetadata = new() { RegexPatterns = ["b+"], AllowList = ["bb"] };
                options.Actions = [Alert(alerts.Id)];
                options.Enabled = true;
                options.ExemptRoles = [role];
                options.ExemptChannels = [alerts.Id];
            },
            cancellationToken: Ct
        );
        var modifiedWire = LastBody(discord);
        var read = await rest.GetAutoModerationRuleAsync(guild.Id, created.Id, cancellationToken: Ct);

        // The metadata sent replaces the whole of it (AM7, UR-241).
        var expected = Values(created) with
        {
            Name = "Renamed",
            Enabled = true,
            KeywordFilter = "[]",
            RegexPatterns = "[b+]",
            AllowList = "[bb]",
            Actions = $"SendAlertMessage({alerts.Id}||)",
            ExemptRoles = $"[{role}]",
            ExemptChannels = $"[{alerts.Id}]",
        };
        Assert.Equal(expected, Values(modified));
        Assert.Equal(expected, Values(read));
        Same(modifiedWire, LastBody(discord));
        ContractAssert.Conforms(discord, Create, Modify, Get);
    }

    [Theory]
    [Parity(List)]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity("http:404")]
    [Parity("50001")]
    [Parity("50013")]
    [Parity("50035")]
    [InlineData("get unknown rule", HttpStatusCode.NotFound, 0, Get)]
    [InlineData("modify unknown rule", HttpStatusCode.NotFound, 0, Modify)]
    [InlineData("delete unknown rule", HttpStatusCode.NotFound, 0, Delete)]
    [InlineData("without manage guild", HttpStatusCode.Forbidden, 50013, List)]
    [InlineData("timeout without moderate members", HttpStatusCode.Forbidden, 50013, Create)]
    [InlineData("guild without the bot", HttpStatusCode.Forbidden, 50001, List)]
    [InlineData("seventh keyword rule", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData("unknown alert channel", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData("timeout on a spam rule", HttpStatusCode.BadRequest, 50035, Create)]
    [InlineData("name too long", HttpStatusCode.BadRequest, 50035, Create)]
    // The spec gives the error envelope, not the status nor the choice of the code. The 404 with code 0 of an unknown rule (AM1), the limit
    // per trigger type (AM2), TIMEOUT on a trigger that takes none (AM4) or without MODERATE_MEMBERS (AM5) and an unusable alert channel
    // (AM6) are hypotheses, UR-241.
    public async Task AutoModerationRequest_Refused_AnswersTheErrorEnvelopeOfTheSpec(
        string refusal,
        HttpStatusCode status,
        int code,
        string operation
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            withBot: refusal != "guild without the bot",
            botPermissions: refusal switch
            {
                "without manage guild" => Permissions.ViewChannel,
                "timeout without moderate members" => Permissions.ManageGuild,
                _ => Permissions.Administrator,
            }
        );
        if (refusal == "seventh keyword rule")
        {
            for (var i = 0; i < 6; i++)
            {
                guild.AutoModerationRule(Rule(AutoModerationRuleTriggerType.Keyword, new(AutoModerationActionType.BlockMessage)));
            }
        }

        using var rest = discord.CreateRestClient();

        Task Request() =>
            refusal switch
            {
                "get unknown rule" => rest.GetAutoModerationRuleAsync(guild.Id, 424242, cancellationToken: Ct),
                "modify unknown rule" => rest.ModifyAutoModerationRuleAsync(guild.Id, 424242, o => o.Name = "x", cancellationToken: Ct),
                "delete unknown rule" => rest.DeleteAutoModerationRuleAsync(guild.Id, 424242, cancellationToken: Ct),
                "without manage guild" or "guild without the bot" => rest.GetAutoModerationRulesAsync(guild.Id, cancellationToken: Ct),
                "timeout without moderate members" => CreateAsync(
                    Rule(
                        AutoModerationRuleTriggerType.Keyword,
                        new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } }
                    )
                ),
                "seventh keyword rule" => CreateAsync(
                    Rule(AutoModerationRuleTriggerType.Keyword, new(AutoModerationActionType.BlockMessage))
                ),
                "unknown alert channel" => CreateAsync(Rule(AutoModerationRuleTriggerType.Keyword, Alert(424242))),
                "timeout on a spam rule" => CreateAsync(
                    Rule(
                        AutoModerationRuleTriggerType.Spam,
                        new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } }
                    )
                ),
                "name too long" => CreateAsync(
                    new(
                        new string('x', 101),
                        AutoModerationRuleEventType.MessageSend,
                        AutoModerationRuleTriggerType.Keyword,
                        [new(AutoModerationActionType.BlockMessage)]
                    )
                ),
                _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Unknown case."),
            };

        Task CreateAsync(AutoModerationRuleProperties rule) => rest.CreateAutoModerationRuleAsync(guild.Id, rule, cancellationToken: Ct);

        var body = await RefusedAsync(discord, Request, status, code);

        if (code == 50035)
        {
            var field = refusal switch
            {
                "seventh keyword rule" => "trigger_type",
                "unknown alert channel" => "actions.0.metadata.channel_id",
                "timeout on a spam rule" => "actions.0.type",
                _ => "name",
            };
            Assert.Equal([field], ErrorFields(body));
        }

        ContractAssert.Conforms(discord, operation);
    }

    private static AutoModerationActionProperties Alert(ulong channelId) =>
        new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = channelId } };

    private static AutoModerationRuleProperties Rule(AutoModerationRuleTriggerType type, AutoModerationActionProperties action) =>
        new("rule", AutoModerationRuleEventType.MessageSend, type, [action]);
}
