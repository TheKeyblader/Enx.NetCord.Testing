using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M4-REST-07E (ADR 0022, § 8): the auto moderation facts of the state translated into <c>AUTO_MODERATION_*</c>, received by the real NetCord
/// <see cref="GatewayClient"/>. The rule object, the fields, their omissions, the intents and the need of <c>MESSAGE_CONTENT</c> are
/// documented; the order of the events of a trigger, and the exception of a content that mentions the bot applied to an execution, are to
/// confirm with UR-241.
/// </summary>
public sealed class AutoModerationDispatchTests
{
    private const GatewayIntents Intents =
        GatewayIntents.Guilds
        | GatewayIntents.GuildUsers
        | GatewayIntents.GuildMessages
        | GatewayIntents.MessageContent
        | GatewayIntents.AutoModerationConfiguration
        | GatewayIntents.AutoModerationExecution;

    private const string Execution = "AUTO_MODERATION_ACTION_EXECUTION";

    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Context(SeededGuild Guild, SeededTextChannel General, SeededTextChannel Alerts, ulong Alice);

    private static FakeDiscord Create() => FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });

    private static Context NewContext(FakeDiscord discord)
    {
        var guild = discord.Seed.Guild("Test");
        return new Context(guild, guild.TextChannel("general"), guild.TextChannel("mod-log"), guild.Member("alice"));
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static AutoModerationRuleProperties Rule(params AutoModerationActionProperties[] actions) =>
        new("No spoilers", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Keyword, actions)
        {
            Enabled = true,
            TriggerMetadata = new() { KeywordFilter = ["*spoiler*"] },
        };

    private static AutoModerationActionProperties Block() =>
        new(AutoModerationActionType.BlockMessage) { Metadata = new() { CustomMessage = "No spoilers here." } };

    private static AutoModerationActionProperties Alert(ulong channelId) =>
        new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = channelId } };

    private static AutoModerationActionProperties Timeout() =>
        new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } };

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null)];
    }

    private static Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture) => FramesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    private static string[] Events(IEnumerable<RecordedGatewayFrame> frames) => [.. frames.Select(frame => frame.EventName!)];

    private static ConcurrentQueue<AutoModerationActionExecutionEventArgs> RecordExecutions(GatewayClient client)
    {
        var executions = new ConcurrentQueue<AutoModerationActionExecutionEventArgs>();
        client.AutoModerationActionExecution += args =>
        {
            executions.Enqueue(args);
            return default;
        };
        return executions;
    }

    // ----- The rules --------------------------------------------------------------------------

    [Fact]
    [Parity("AUTO_MODERATION_RULE_CREATE")]
    [Parity("AUTO_MODERATION_RULE_UPDATE")]
    [Parity("AUTO_MODERATION_RULE_DELETE")]
    public async Task RestLifecycle_NetCordReadsEachRule()
    {
        await using var discord = Create();
        var c = NewContext(discord);
        using var client = await StartAsync(discord);
        var rules = new ConcurrentQueue<(string Event, AutoModerationRule Rule)>();
        client.AutoModerationRuleCreate += rule => Add("create", rule);
        client.AutoModerationRuleUpdate += rule => Add("update", rule);
        client.AutoModerationRuleDelete += rule => Add("delete", rule);

        ValueTask Add(string name, AutoModerationRule rule)
        {
            rules.Enqueue((name, rule));
            return default;
        }

        var created = await client.Rest.CreateAutoModerationRuleAsync(
            c.Guild.Id,
            Rule(Alert(c.Alerts.Id), Timeout()),
            cancellationToken: Ct
        );
        await client.Rest.ModifyAutoModerationRuleAsync(c.Guild.Id, created.Id, options => options.Name = "Renamed", cancellationToken: Ct);
        await client.Rest.DeleteAutoModerationRuleAsync(c.Guild.Id, created.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [("create", "No spoilers"), ("update", "Renamed"), ("delete", "Renamed")],
            rules.Select(item => (item.Event, item.Rule.Name))
        );
        Assert.All(rules, item =>
        {
            Assert.Equal((created.Id, c.Guild.Id, discord.ApplicationId), (item.Rule.Id, item.Rule.GuildId, item.Rule.CreatorId));
            Assert.Equal(["*spoiler*"], item.Rule.TriggerMetadata.KeywordFilter!);
            Assert.Equal(
                [AutoModerationActionType.SendAlertMessage, AutoModerationActionType.Timeout],
                item.Rule.Actions.Select(action => action.Type)
            );
        });
    }

    [Fact]
    [Parity("AUTO_MODERATION_RULE_CREATE")]
    [Parity("AUTO_MODERATION_RULE_UPDATE")]
    [Parity("AUTO_MODERATION_RULE_DELETE")]
    public async Task Rule_RawShape_IsTheObjectOfTheRoute()
    {
        await using var discord = Create();
        var c = NewContext(discord);
        using var client = await StartAsync(discord);

        async Task<JsonElement> RouteAsync(ulong ruleId)
        {
            await client.Rest.GetAutoModerationRuleAsync(c.Guild.Id, ruleId, cancellationToken: Ct);
            return discord.Recorded.Requests[^1].ResponseBody!.Value;
        }

        ulong id = 0;
        var created = Assert.Single(await FramesOfAsync(discord, () => id = c.Guild.AutoModerationRule(Rule(Block()), c.Alice)));
        Assert.Equal("AUTO_MODERATION_RULE_CREATE", created.EventName);
        Assert.True(JsonElement.DeepEquals(await RouteAsync(id), created.Data!.Value));

        var updated = Assert.Single(
            await FramesOfAsync(discord, () =>
                client.Rest.ModifyAutoModerationRuleAsync(c.Guild.Id, id, options => options.Enabled = false, cancellationToken: Ct)
            )
        );
        var route = await RouteAsync(id);
        Assert.Equal("AUTO_MODERATION_RULE_UPDATE", updated.EventName);
        Assert.False(updated.Data!.Value.GetProperty("enabled").GetBoolean());
        Assert.True(JsonElement.DeepEquals(route, updated.Data.Value));

        // The rule as it was.
        var deleted = Assert.Single(
            await FramesOfAsync(discord, () => client.Rest.DeleteAutoModerationRuleAsync(c.Guild.Id, id, cancellationToken: Ct))
        );
        Assert.Equal("AUTO_MODERATION_RULE_DELETE", deleted.EventName);
        Assert.True(JsonElement.DeepEquals(route, deleted.Data!.Value));
    }

    // ----- The executions ---------------------------------------------------------------------

    [Fact]
    [Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    [Parity("MESSAGE_CREATE")]
    [Parity("GUILD_MEMBER_UPDATE")]
    public async Task Trigger_BlockedMessage_TellsEachEffectBeforeItsExecution()
    {
        // The order, by ascending action type whatever the order of the rule, is a hypothesis (UR-241).
        await using var discord = Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Timeout(), Alert(c.Alerts.Id), Block()));
        using var client = await StartAsync(discord);
        var executions = RecordExecutions(client);

        ulong? message = 0;
        var frames = await FramesOfAsync(discord, () =>
            message = c.General.TriggerAutoModeration(rule, "a big spoiler", c.Alice, "*spoiler*", "spoiler")
        );

        Assert.Null(message);
        Assert.Equal([Execution, "MESSAGE_CREATE", Execution, "GUILD_MEMBER_UPDATE", Execution], Events(frames));
        Assert.Equal(
            [AutoModerationActionType.BlockMessage, AutoModerationActionType.SendAlertMessage, AutoModerationActionType.Timeout],
            executions.Select(execution => execution.Action.Type)
        );
        Assert.All(executions, execution =>
        {
            Assert.Equal((c.Guild.Id, rule, c.Alice), (execution.GuildId, execution.RuleId, execution.UserId));
            Assert.Equal(AutoModerationRuleTriggerType.Keyword, execution.RuleTriggerType);
            Assert.Equal((c.General.Id, (ulong?)null), (execution.ChannelId, execution.MessageId));
            Assert.Equal(
                ("a big spoiler", "*spoiler*", "spoiler"),
                (execution.Content, execution.MatchedKeyword, execution.MatchedContent)
            );
        });

        // The alert is the message told just before, in the channel of the action.
        var alert = frames[1].Data!.Value;
        Assert.Equal(
            ((int)MessageType.AutoModerationAction, Id(c.Alerts.Id)),
            (alert.GetProperty("type").GetInt32(), alert.GetProperty("channel_id").GetString())
        );
        Assert.Equal(
            [null, alert.GetProperty("id").GetString(), null],
            executions.Select(execution => execution.AlertSystemMessageId is { } id ? Id(id) : null)
        );
        Assert.Equal(c.Alerts.Id, executions.ElementAt(1).Action.Metadata!.ChannelId);
        Assert.Equal(60, executions.ElementAt(2).Action.Metadata!.DurationSeconds);
        Assert.Equal(Start.AddSeconds(60), frames[3].Data!.Value.GetProperty("communication_disabled_until").GetDateTimeOffset());
    }

    [Fact, Parity("AUTO_MODERATION_ACTION_EXECUTION"), Parity("MESSAGE_CREATE"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task Trigger_MessageNotBlocked_TellsTheMessageFirstAndNamesIt()
    {
        await using var discord = Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Alert(c.Alerts.Id), Timeout()));
        using var client = await StartAsync(discord);
        var executions = RecordExecutions(client);

        ulong? message = null;
        var frames = await FramesOfAsync(discord, () => message = c.General.TriggerAutoModeration(rule, "a spoiler", c.Alice));

        Assert.Equal(["MESSAGE_CREATE", "MESSAGE_CREATE", Execution, "GUILD_MEMBER_UPDATE", Execution], Events(frames));
        Assert.Equal(
            [c.General.Id, c.Alerts.Id],
            frames[..2].Select(frame => ulong.Parse(frame.Data!.Value.GetProperty("channel_id").GetString()!))
        );
        Assert.Equal(Id(message!.Value), frames[0].Data!.Value.GetProperty("id").GetString());
        Assert.All(executions, execution => Assert.Equal(message, execution.MessageId));

        // What the test does not say matched is null.
        Assert.All(executions, execution => Assert.Equal((null, null), (execution.MatchedKeyword, execution.MatchedContent)));
    }

    [Theory, Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execution_RawShape_HasTheDocumentedFields(bool blocked)
    {
        await using var discord = Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(blocked ? Rule(Block(), Alert(c.Alerts.Id)) : Rule(Alert(c.Alerts.Id)));
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () => c.General.TriggerAutoModeration(rule, "a spoiler", c.Alice));
        var executions = frames.Where(frame => frame.EventName == Execution).Select(frame => frame.Data!.Value).ToArray();

        string[] Fields(bool alert) =>
            [
                "guild_id",
                "action",
                "rule_id",
                "rule_trigger_type",
                "user_id",
                "channel_id",
                .. blocked ? Array.Empty<string>() : ["message_id"],
                .. alert ? ["alert_system_message_id"] : Array.Empty<string>(),
                "content",
                "matched_keyword",
                "matched_content",
            ];

        Assert.Equal(blocked ? 2 : 1, executions.Length);
        Assert.Equal(Fields(alert: true), Names(executions[^1]));
        Assert.Equal($$$"""{"type":2,"metadata":{"channel_id":"{{{c.Alerts.Id}}}"}}""", executions[^1].GetProperty("action").GetRawText());
        Assert.Equal(JsonValueKind.String, executions[^1].GetProperty("rule_id").ValueKind);
        Assert.Equal(1, executions[^1].GetProperty("rule_trigger_type").GetInt32());
        Assert.All(["matched_keyword", "matched_content"], name =>
            Assert.Equal(JsonValueKind.Null, executions[^1].GetProperty(name).ValueKind)
        );
        if (blocked)
        {
            Assert.Equal(Fields(alert: false), Names(executions[0]));
            Assert.Equal(
                """{"type":1,"metadata":{"custom_message":"No spoilers here."}}""",
                executions[0].GetProperty("action").GetRawText()
            );
        }
    }

    [Fact, Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    public async Task Trigger_InAThread_NamesTheThread()
    {
        await using var discord = Create();
        var c = NewContext(discord);
        var thread = c.General.Thread("talk", c.Alice);
        var rule = c.Guild.AutoModerationRule(Rule(Block()));
        using var client = await StartAsync(discord);
        var executions = RecordExecutions(client);

        Assert.Equal([Execution], Events(await FramesOfAsync(discord, () => thread.TriggerAutoModeration(rule, "a spoiler", c.Alice))));

        Assert.Equal(thread.Id, Assert.Single(executions).ChannelId);
    }

    [Fact, Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    public async Task Trigger_ActionThatDoesNotRun_HasNoExecution()
    {
        // Hypothesis, UR-241: the owner is not timed out, so nothing ran.
        await using var discord = Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Block(), Timeout()));
        using var client = await StartAsync(discord);
        var executions = RecordExecutions(client);

        Assert.Equal(
            [Execution],
            Events(await FramesOfAsync(discord, () => c.General.TriggerAutoModeration(rule, "a spoiler", c.Guild.OwnerId)))
        );

        Assert.Equal(AutoModerationActionType.BlockMessage, Assert.Single(executions).Action.Type);
    }

    // ----- MESSAGE_CONTENT ----------------------------------------------------------------------

    [Fact, Parity("AUTO_MODERATION_ACTION_EXECUTION"), Parity("message-content")]
    public async Task Execution_WithoutMessageContent_HidesTheContentFromThatSessionOnly()
    {
        // Documented: both fields are empty without the intent. That matched_content is "" where it would be null: hypothesis, UR-241.
        await using var discord = Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Block()));
        using var with = await StartAsync(discord);
        using var without = await StartAsync(discord, Intents & ~GatewayIntents.MessageContent);
        var (read, hidden) = (RecordExecutions(with), RecordExecutions(without));
        var content = $"<@{c.Alice}> a spoiler"; // another user than the bot

        c.General.TriggerAutoModeration(rule, content, c.Alice, "*spoiler*", "spoiler");
        c.General.TriggerAutoModeration(rule, content, c.Alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [(content, "*spoiler*", "spoiler"), (content, null, null)],
            read.Select(execution => (execution.Content, execution.MatchedKeyword, execution.MatchedContent))
        );
        Assert.Equal(
            [("", "*spoiler*", ""), ("", null, "")],
            hidden.Select(execution => (execution.Content, execution.MatchedKeyword, execution.MatchedContent))
        );
    }

    [Theory, Parity("AUTO_MODERATION_ACTION_EXECUTION"), Parity("message-content"), Parity("MESSAGE_CREATE")]
    [InlineData("<@{0}> a spoiler", false)]
    [InlineData("a spoiler <@!{0}>", false)]
    [InlineData("<@{0}> a spoiler", true)]
    public async Task Execution_WithoutMessageContentButMentioningTheBot_KeepsTheContentLikeItsMessage(string format, bool blocked)
    {
        // gateway.mdx, « Message Content Intent »: « Content in which the app is mentioned ». For this event: to confirm, UR-241.
        await using var discord = Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(blocked ? Block() : Timeout()));
        using var client = await StartAsync(discord, Intents & ~GatewayIntents.MessageContent);
        var executions = RecordExecutions(client);
        var content = string.Format(CultureInfo.InvariantCulture, format, discord.ApplicationId);

        var frames = await FramesOfAsync(discord, () => c.General.TriggerAutoModeration(rule, content, c.Alice, "*spoiler*", "spoiler"));

        var execution = Assert.Single(executions);
        Assert.Equal((content, "*spoiler*", "spoiler"), (execution.Content, execution.MatchedKeyword, execution.MatchedContent));

        // A blocked message is never told: the execution alone carries its content.
        var messages = frames.Where(frame => frame.EventName == "MESSAGE_CREATE");
        Assert.Equal(blocked ? [] : [content], messages.Select(frame => frame.Data!.Value.GetProperty("content").GetString()!));
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE")]
    public async Task Alert_WithoutMessageContent_LosesItsEmbeds()
    {
        // The alert is a message of the member: judged like any other.
        await using var discord = Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Block(), Alert(c.Alerts.Id)));
        using var with = await StartAsync(discord);
        using var without = await StartAsync(discord, Intents & ~GatewayIntents.MessageContent);

        var frames = await FramesOfAsync(discord, () => c.General.TriggerAutoModeration(rule, "a spoiler", c.Alice));

        int EmbedsOf(GatewayClient client) =>
            Assert
                .Single(frames, frame => frame.EventName == "MESSAGE_CREATE" && frame.SessionId == client.SessionId)
                .Data!.Value.GetProperty("embeds")
                .GetArrayLength();
        Assert.Equal((1, 0), (EmbedsOf(with), EmbedsOf(without)));
    }

    // ----- Who is told ------------------------------------------------------------------------

    [Theory, Parity("intents-filter")]
    [Parity("AUTO_MODERATION_RULE_CREATE")]
    [Parity("AUTO_MODERATION_RULE_UPDATE")]
    [Parity("AUTO_MODERATION_RULE_DELETE")]
    [Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    [InlineData(GatewayIntents.AutoModerationConfiguration, true, false)]
    [InlineData(GatewayIntents.AutoModerationExecution, false, true)]
    [InlineData(GatewayIntents.AllNonPrivileged, true, true)]
    [InlineData(GatewayIntents.All & ~(GatewayIntents.AutoModerationConfiguration | GatewayIntents.AutoModerationExecution), false, false)]
    public async Task Events_FollowTheirIntent(GatewayIntents intents, bool rules, bool executions)
    {
        await using var discord = Create();
        var c = NewContext(discord);
        using var client = await StartAsync(discord, intents);

        var frames = await FramesOfAsync(discord, async () =>
        {
            var rule = c.Guild.AutoModerationRule(Rule(Block()));
            c.General.TriggerAutoModeration(rule, "a spoiler", c.Alice);
            await client.Rest.ModifyAutoModerationRuleAsync(c.Guild.Id, rule, options => options.Name = "x", cancellationToken: Ct);
            await client.Rest.DeleteAutoModerationRuleAsync(c.Guild.Id, rule, cancellationToken: Ct);
        });

        string[] expected =
        [
            .. rules ? ["AUTO_MODERATION_RULE_CREATE"] : Array.Empty<string>(),
            .. executions ? [Execution] : Array.Empty<string>(),
            .. rules ? ["AUTO_MODERATION_RULE_UPDATE", "AUTO_MODERATION_RULE_DELETE"] : Array.Empty<string>(),
        ];
        Assert.Equal(expected, Events(frames));
    }

    [Fact, Parity("AUTO_MODERATION_RULE_CREATE"), Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    public async Task Events_GuildWithoutTheBot_AreNotTold()
    {
        await using var discord = Create();
        discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var general = elsewhere.TextChannel("general");
        var alice = elsewhere.Member("alice");
        using var client = await StartAsync(discord);

        Assert.Empty(
            await FramesOfAsync(discord, () =>
                general.TriggerAutoModeration(elsewhere.AutoModerationRule(Rule(Block())), "a spoiler", alice)
            )
        );
    }

    [Fact]
    [Parity("AUTO_MODERATION_RULE_CREATE")]
    [Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    [Parity("resume-replay")]
    [Parity("RESUME")]
    public async Task ResumeAsync_TriggerWhileDetached_IsReplayedInTheFormOfTheSession()
    {
        await using var discord = Create();
        var c = NewContext(discord);
        using var client = await StartAsync(discord, Intents & ~GatewayIntents.MessageContent);
        var executions = RecordExecutions(client);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        var rule = c.Guild.AutoModerationRule(Rule(Block(), Alert(c.Alerts.Id)));
        c.General.TriggerAutoModeration(rule, "a spoiler", c.Alice, "*spoiler*", "spoiler");
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            ["AUTO_MODERATION_RULE_CREATE", Execution, "MESSAGE_CREATE", Execution],
            Events(discord.Recorded.GatewayFrames.Where(frame => frame.IsReplay))
        );
        Assert.Equal(2, executions.Count);
        Assert.All(executions, execution =>
            Assert.Equal(("", "*spoiler*", ""), (execution.Content, execution.MatchedKeyword, execution.MatchedContent))
        );
    }
}
