using System.Collections.Concurrent;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Gateway;

/// <summary>
/// The auto moderation events received by the real NetCord <see cref="GatewayClient"/>: the rules and the actions checked against the schemas
/// of the REST resource, which <c>events/gateway-events.mdx</c> refers to, and the executions against their table of fields.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class AutoModerationEventsConformanceTests
{
    // « Auto Moderation Action Execution Event Fields »: those without a question mark, and the three others.
    private static readonly string[] RequiredFields =
    [
        "guild_id",
        "action",
        "rule_id",
        "rule_trigger_type",
        "user_id",
        "content",
        "matched_keyword",
        "matched_content",
    ];

    private static readonly string[] OptionalFields = ["channel_id", "message_id", "alert_system_message_id"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    [Theory]
    [Parity("AUTO_MODERATION_RULE_CREATE")]
    [Parity("AUTO_MODERATION_RULE_UPDATE")]
    [Parity("AUTO_MODERATION_RULE_DELETE")]
    [InlineData(AutoModerationRuleTriggerType.Keyword, "KeywordRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.Spam, "MLSpamRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.KeywordPreset, "DefaultKeywordRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.MentionSpam, "MentionSpamRuleResponse")]
    [InlineData(AutoModerationRuleTriggerType.UserProfile, "UserProfileRuleResponse")]
    public async Task Rules_OfEveryTriggerType_HaveTheShapeOfTheResource(AutoModerationRuleTriggerType type, string schema)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var profile = type == AutoModerationRuleTriggerType.UserProfile;
        using var client = await StartAsync(discord, GatewayIntents.AutoModerationConfiguration);
        var dispatched = new ConcurrentQueue<GuildFeatureShapes.RuleValues>();
        client.AutoModerationRuleCreate += r => Record(dispatched, GuildFeatureShapes.Values(r));
        client.AutoModerationRuleUpdate += r => Record(dispatched, GuildFeatureShapes.Values(r));
        client.AutoModerationRuleDelete += r => Record(dispatched, GuildFeatureShapes.Values(r));

        var rule = await client.Rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new AutoModerationRuleProperties(
                "rule",
                profile ? AutoModerationRuleEventType.UserUpdate : AutoModerationRuleEventType.MessageSend,
                type,
                [new(profile ? AutoModerationActionType.BlockUserInteraction : AutoModerationActionType.BlockMessage)]
            )
            {
                TriggerMetadata = new() { Presets = [AutoModerationRuleKeywordPresetType.Slurs], KeywordFilter = ["a"] },
            },
            cancellationToken: Ct
        );
        var createdWire = GuildFeatureShapes.LastBody(discord);
        var modified = await client.Rest.ModifyAutoModerationRuleAsync(
            guild.Id,
            rule.Id,
            static options => options.Enabled = true,
            cancellationToken: Ct
        );
        var modifiedWire = GuildFeatureShapes.LastBody(discord);
        await client.Rest.DeleteAutoModerationRuleAsync(guild.Id, rule.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        var frames = FramesOf(discord);
        Assert.Equal(
            ["AUTO_MODERATION_RULE_CREATE", "AUTO_MODERATION_RULE_UPDATE", "AUTO_MODERATION_RULE_DELETE"],
            frames.Select(static frame => frame.EventName)
        );
        Assert.All(frames, frame => ThreadShape.Conforms(frame.Data!.Value, schema));

        // The dispatches carry the rule of the responses, and NetCord reads the same values from both.
        GuildFeatureShapes.Same(createdWire, frames[0].Data!.Value);
        GuildFeatureShapes.Same(modifiedWire, frames[1].Data!.Value);
        GuildFeatureShapes.Same(modifiedWire, frames[2].Data!.Value);
        Assert.Equal(
            [GuildFeatureShapes.Values(rule), GuildFeatureShapes.Values(modified), GuildFeatureShapes.Values(modified)],
            dispatched
        );
    }

    [Theory, Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    [Parity("MESSAGE_CREATE")]
    [InlineData(AutoModerationRuleTriggerType.Keyword, true, true, true)]
    [InlineData(AutoModerationRuleTriggerType.Keyword, false, false, true)]
    [InlineData(AutoModerationRuleTriggerType.Spam, true, false, false)]
    [InlineData(AutoModerationRuleTriggerType.KeywordPreset, false, true, true)]
    [InlineData(AutoModerationRuleTriggerType.MentionSpam, true, true, false)]
    [InlineData(AutoModerationRuleTriggerType.MentionSpam, false, true, false)]
    public async Task Executions_AreReadByNetCordWithTheValuesOfTheRuleAndTheTrigger(
        AutoModerationRuleTriggerType type,
        bool blocked,
        bool messageContent,
        bool matched
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alerts = guild.TextChannel("mod-log");
        var alice = guild.Member("alice");
        using var client = await StartAsync(
            discord,
            GatewayIntents.Guilds
                | GatewayIntents.GuildMessages
                | GatewayIntents.AutoModerationExecution
                | (messageContent ? GatewayIntents.MessageContent : default)
        );
        var executions = new ConcurrentQueue<AutoModerationActionExecutionEventArgs>();
        var messages = new ConcurrentQueue<Message>();
        client.AutoModerationActionExecution += e => Record(executions, e);
        client.MessageCreate += m => Record(messages, m);

        // The actions run by ascending type, whatever their order in the rule (UR-241).
        List<AutoModerationActionProperties> actions = [];
        if (type is AutoModerationRuleTriggerType.Keyword or AutoModerationRuleTriggerType.MentionSpam)
        {
            actions.Add(new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } });
        }

        actions.Add(new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = alerts.Id } });
        if (blocked)
        {
            actions.Add(new(AutoModerationActionType.BlockMessage) { Metadata = new() { CustomMessage = "No" } });
        }

        var rule = await client.Rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new AutoModerationRuleProperties("rule", AutoModerationRuleEventType.MessageSend, type, actions)
            {
                TriggerMetadata =
                    type == AutoModerationRuleTriggerType.KeywordPreset
                        ? new() { Presets = [AutoModerationRuleKeywordPresetType.Slurs] }
                        : null,
                Enabled = true,
            },
            cancellationToken: Ct
        );
        var ruleActions = GuildFeatureShapes.LastBody(discord).GetProperty("actions").EnumerateArray().ToArray();
        ulong? messageId = null;

        var frames = await FramesOfAsync(discord, () =>
            messageId = general.TriggerAutoModeration(
                rule.Id,
                "a big spoiler",
                alice,
                matched ? "*spoiler*" : null,
                matched ? "spoiler" : null
            )
        );

        var alert = Assert.Single(messages, static m => m.Type == MessageType.AutoModerationAction);
        Assert.Equal((alerts.Id, alice), (alert.ChannelId, alert.Author.Id));
        Assert.Equal(blocked, messageId is null);
        var expectedActions = rule.Actions.OrderBy(static a => a.Type).ToArray();
        Assert.Equal(expectedActions.Select(GuildFeatureShapes.Value), executions.Select(e => GuildFeatureShapes.Value(e.Action)));
        Assert.All(executions, e =>
        {
            Assert.Equal((guild.Id, rule.Id, type, alice), (e.GuildId, e.RuleId, e.RuleTriggerType, e.UserId));
            Assert.Equal((general.Id, messageId), (e.ChannelId, e.MessageId));
            Assert.Equal(e.Action.Type == AutoModerationActionType.SendAlertMessage ? alert.Id : null, e.AlertSystemMessageId);
            Assert.Equal(messageContent ? "a big spoiler" : string.Empty, e.Content);
            Assert.Equal(matched ? "*spoiler*" : null, e.MatchedKeyword);
            // Without the intent, matched_content is an empty string, even where it would be null (UR-241).
            string? expectedContent = messageContent
                ? matched
                    ? "spoiler"
                    : null
                : string.Empty;
            Assert.Equal(expectedContent, e.MatchedContent);
        });

        // The action of each execution is the one the rule was read with, on the wire too.
        foreach (var frame in frames.Where(static f => f.EventName == "AUTO_MODERATION_ACTION_EXECUTION"))
        {
            var action = frame.Data!.Value.GetProperty("action");
            var actionType = action.GetProperty("type").GetInt32();
            GuildFeatureShapes.Same(ruleActions.Single(a => a.GetProperty("type").GetInt32() == actionType), action);
        }

        // The alert is the message a request reads.
        var read = await client.Rest.GetMessageAsync(alerts.Id, alert.Id, cancellationToken: Ct);
        Assert.Equal((MessageType.AutoModerationAction, alice), (read.Type, read.Author.Id));
    }

    [Theory, Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Executions_OfEveryMessageAction_HaveTheDocumentedFields(bool blocked, bool messageContent)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alerts = guild.TextChannel("mod-log");
        var alice = guild.Member("alice");
        List<AutoModerationActionProperties> actions =
        [
            new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = alerts.Id } },
            new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } },
        ];
        if (blocked)
        {
            actions.Add(new(AutoModerationActionType.BlockMessage) { Metadata = new() { CustomMessage = "No" } });
        }

        var rule = guild.AutoModerationRule(
            new AutoModerationRuleProperties(
                "rule",
                AutoModerationRuleEventType.MessageSend,
                AutoModerationRuleTriggerType.Keyword,
                actions
            )
            {
                Enabled = true,
            }
        );
        using var client = await StartAsync(
            discord,
            GatewayIntents.AutoModerationExecution | (messageContent ? GatewayIntents.MessageContent : default)
        );

        general.TriggerAutoModeration(rule, "a spoiler", alice, "*spoiler*", "spoiler");
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        var frames = FramesOf(discord);
        Assert.Equal(actions.Count, frames.Length);
        Assert.All(frames, frame =>
        {
            Assert.Equal("AUTO_MODERATION_ACTION_EXECUTION", frame.EventName);
            var data = frame.Data!.Value;
            var names = ThreadShape.Names(data);
            Assert.Empty(RequiredFields.Except(names));
            Assert.Empty(names.Except([.. RequiredFields, .. OptionalFields]));

            var action = data.GetProperty("action");
            var type = action.GetProperty("type").GetInt32();
            ThreadShape.Conforms(
                action,
                type switch
                {
                    1 => "BlockMessageActionResponse",
                    2 => "FlagToChannelActionResponse",
                    _ => "UserCommunicationDisabledActionResponse",
                }
            );

            // « message_id will not exist if message was blocked », « alert_system_message_id will not exist if […] »: footnotes * and **.
            Assert.Equal(!blocked, data.TryGetProperty("message_id", out _));
            Assert.Equal(type == 2, data.TryGetProperty("alert_system_message_id", out _));

            // Footnote ***: the intent is required to receive both.
            Assert.All(["content", "matched_content"], name =>
                Assert.Equal(messageContent, data.GetProperty(name).GetString() is { Length: > 0 })
            );
            Assert.Equal(JsonValueKind.String, data.GetProperty("matched_keyword").ValueKind);
        });
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        return client;
    }

    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture)
    {
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        gesture();
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(static frame => frame.EventName is not null)];
    }

    private static ValueTask Record<T>(ConcurrentQueue<T> queue, T item)
    {
        queue.Enqueue(item);
        return default;
    }

    private static RecordedGatewayFrame[] FramesOf(FakeDiscord discord) =>
        [.. discord.Recorded.GatewayFrames.Where(static frame => frame.EventName is not (null or "READY"))];
}
