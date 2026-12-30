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
        await client.Rest.ModifyAutoModerationRuleAsync(guild.Id, rule.Id, static options => options.Enabled = true, cancellationToken: Ct);
        await client.Rest.DeleteAutoModerationRuleAsync(guild.Id, rule.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        var frames = FramesOf(discord);
        Assert.Equal(
            ["AUTO_MODERATION_RULE_CREATE", "AUTO_MODERATION_RULE_UPDATE", "AUTO_MODERATION_RULE_DELETE"],
            frames.Select(static frame => frame.EventName)
        );
        Assert.All(frames, frame => ThreadShape.Conforms(frame.Data!.Value, schema));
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

    private static RecordedGatewayFrame[] FramesOf(FakeDiscord discord) =>
        [.. discord.Recorded.GatewayFrames.Where(static frame => frame.EventName is not (null or "READY"))];
}
