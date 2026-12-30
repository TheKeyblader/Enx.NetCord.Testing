using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// The auto moderation gestures of the seed (M4-REST-07C, ADR 0022), read back by the real NetCord client. What a trigger writes and what
/// the fixture is refused are hypotheses, to confirm with UR-241.
/// </summary>
public sealed class SeedAutoModerationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Context(FakeDiscord Discord, SeededGuild Guild, SeededTextChannel General, SeededTextChannel Alerts, ulong Alice);

    private static Context NewContext(FakeDiscord discord)
    {
        var guild = discord.Seed.Guild("Test");
        return new Context(discord, guild, guild.TextChannel("general"), guild.TextChannel("mod-log"), guild.Member("alice"));
    }

    private static AutoModerationRuleProperties Rule(params AutoModerationActionProperties[] actions) =>
        new("No spoilers", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Keyword, actions)
        {
            Enabled = true,
            TriggerMetadata = new() { KeywordFilter = ["*spoiler*"] },
        };

    private static AutoModerationActionProperties Block() => new(AutoModerationActionType.BlockMessage);

    private static AutoModerationActionProperties Alert(ulong channelId) =>
        new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = channelId } };

    private static AutoModerationActionProperties Timeout() =>
        new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } };

    [Fact]
    public async Task AutoModerationRule_IsReadByTheBotAndRecordsNoRequest()
    {
        await using var discord = FakeDiscord.Create();
        var c = NewContext(discord);

        var id = c.Guild.AutoModerationRule(Rule(Block()), c.Alice, 42);
        var owned = c.Guild.AutoModerationRule(
            new("Spam", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Spam, [Block()])
        );

        Assert.Equal(42UL, id);
        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        var read = await rest.GetAutoModerationRuleAsync(c.Guild.Id, id, cancellationToken: Ct);
        Assert.Equal((c.Alice, "*spoiler*", true), (read.CreatorId, read.TriggerMetadata.KeywordFilter![0], read.Enabled));
        var other = await rest.GetAutoModerationRuleAsync(c.Guild.Id, owned, cancellationToken: Ct);
        Assert.Equal((c.Guild.OwnerId, false), (other.CreatorId, other.Enabled));
    }

    [Fact]
    public async Task AutoModerationRule_WhatTheRouteOrTheStateRefuses_ThrowsAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var c = NewContext(discord);
        var stranger = discord.Seed.User("stranger");

        Assert.Throws<ArgumentNullException>(() => c.Guild.AutoModerationRule(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => c.Guild.AutoModerationRule(Rule(Block()), id: 0));
        Assert.Equal("rule", Assert.Throws<ArgumentException>(() => c.Guild.AutoModerationRule(Rule())).ParamName);
        Assert.Throws<ArgumentException>(() => c.Guild.AutoModerationRule(Rule([null!])));
        Assert.Throws<ArgumentException>(() =>
            c.Guild.AutoModerationRule(new("x", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Spam, [Timeout()]))
        );
        foreach (var type in new[] { AutoModerationRuleTriggerType.KeywordPreset, AutoModerationRuleTriggerType.UserProfile })
        {
            var profile = type == AutoModerationRuleTriggerType.UserProfile;
            var refused = Assert.Throws<ArgumentException>(() =>
                c.Guild.AutoModerationRule(
                    new(
                        "x",
                        profile ? AutoModerationRuleEventType.UserUpdate : AutoModerationRuleEventType.MessageSend,
                        type,
                        [new(profile ? AutoModerationActionType.BlockUserInteraction : AutoModerationActionType.BlockMessage)]
                    )
                )
            );
            Assert.Contains("trigger_metadata: BASE_TYPE_REQUIRED", refused.Message, StringComparison.Ordinal);
        }

        Assert.Throws<InvalidOperationException>(() => c.Guild.AutoModerationRule(Rule(Block()), stranger));
        Assert.Throws<InvalidOperationException>(() => c.Guild.AutoModerationRule(Rule(Block()), id: c.General.Id));
        Assert.Equal(
            $"Channel 1 is not a channel of guild {c.Guild.Id} that holds messages: it cannot receive the alerts of a rule.",
            Assert.Throws<InvalidOperationException>(() => c.Guild.AutoModerationRule(Rule(Alert(1)))).Message
        );
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetAutoModerationRulesAsync(c.Guild.Id, cancellationToken: Ct));

        c.Guild.AutoModerationRule(new("a", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Spam, [Block()]));
        Assert.Equal(
            $"Guild {c.Guild.Id} already has 1 auto moderation rules of trigger type Spam: the maximum is 1.",
            Assert
                .Throws<InvalidOperationException>(() =>
                    c.Guild.AutoModerationRule(
                        new("b", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Spam, [Block()])
                    )
                )
                .Message
        );
    }

    [Fact]
    public async Task TriggerAutoModeration_BlockAlertAndTimeout_LeaveNoMessageAndAlertTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Block(), Alert(c.Alerts.Id), Timeout()));

        var message = c.General.TriggerAutoModeration(rule, "a big spoiler", c.Alice, "*spoiler*", "spoiler");

        Assert.Null(message);
        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetMessagesAsync(c.General.Id).ToListAsync(Ct));
        var alert = Assert.Single(await rest.GetMessagesAsync(c.Alerts.Id).ToListAsync(Ct));
        Assert.Equal((MessageType.AutoModerationAction, c.Alice, ""), (alert.Type, alert.Author.Id, alert.Content));
        var embed = Assert.Single(alert.Embeds);
        Assert.Equal("a big spoiler", embed.Description);
        Assert.Equal(
            [
                ("rule_name", "No spoilers"),
                ("channel_id", $"{c.General.Id}"),
                ("keyword", "*spoiler*"),
                ("keyword_matched_content", "spoiler"),
            ],
            embed.Fields.Select(field => (field.Name, field.Value))
        );
        Assert.NotNull((await rest.GetGuildUserAsync(c.Guild.Id, c.Alice, cancellationToken: Ct)).TimeOutUntil);
    }

    [Fact]
    public async Task TriggerAutoModeration_WithoutABlock_CreatesTheMessageTheAlertNames()
    {
        await using var discord = FakeDiscord.Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Alert(c.Alerts.Id)));

        var message = c.General.TriggerAutoModeration(rule, "a spoiler", c.Alice);

        using var rest = discord.CreateRestClient();
        var written = await rest.GetMessageAsync(c.General.Id, message!.Value, cancellationToken: Ct);
        Assert.Equal(("a spoiler", c.Alice), (written.Content, written.Author.Id));
        var alert = Assert.Single(await rest.GetMessagesAsync(c.Alerts.Id).ToListAsync(Ct));
        Assert.Equal(
            [("rule_name", "No spoilers"), ("channel_id", $"{c.General.Id}"), ("flagged_message_id", $"{message}")],
            Assert.Single(alert.Embeds).Fields.Select(field => (field.Name, field.Value))
        );
    }

    [Fact]
    public async Task TriggerAutoModeration_InAVoiceChatAndAnArchivedThread_WritesThereAsAMessageWould()
    {
        await using var discord = FakeDiscord.Create();
        var c = NewContext(discord);
        var lounge = c.Guild.VoiceChannel("lounge");
        var thread = c.General.Thread("talk", c.Alice);
        thread.Archive();
        var flag = c.Guild.AutoModerationRule(Rule(Alert(c.Alerts.Id)));
        var block = c.Guild.AutoModerationRule(Rule(Block()));
        using var rest = discord.CreateRestClient();

        Assert.NotNull(lounge.TriggerAutoModeration(flag, "a spoiler", c.Alice));

        // A blocked message does not exist: it reopens nothing.
        Assert.Null(thread.TriggerAutoModeration(block, "a spoiler", c.Alice));
        Assert.True(Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(thread.Id, cancellationToken: Ct)).Metadata.Archived);

        Assert.NotNull(thread.TriggerAutoModeration(flag, "a spoiler", c.Alice));
        Assert.False(Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(thread.Id, cancellationToken: Ct)).Metadata.Archived);
    }

    [Fact]
    public async Task TriggerAutoModeration_WhatTheStateRefuses_ThrowsAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var c = NewContext(discord);
        var vip = c.Guild.Role("vip");
        var bob = c.Guild.Member("bob", options: new() { RoleIds = [vip] });
        var robot = discord.ApplicationId;
        var thread = c.General.Thread("talk", c.Alice);
        var disabled = c.Guild.AutoModerationRule(
            new("off", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Spam, [Block()])
        );
        var profile = c.Guild.AutoModerationRule(
            new(
                "profile",
                AutoModerationRuleEventType.UserUpdate,
                AutoModerationRuleTriggerType.UserProfile,
                [new(AutoModerationActionType.BlockUserInteraction)]
            )
            {
                Enabled = true,
                TriggerMetadata = new(),
            }
        );
        var exemptRole = Rule(Block());
        exemptRole.ExemptRoles = [vip];
        var exemptChannel = Rule(Block());
        exemptChannel.ExemptChannels = [c.General.Id];
        var byRole = c.Guild.AutoModerationRule(exemptRole);
        var byChannel = c.Guild.AutoModerationRule(exemptChannel);

        string Refusal(ulong rule, ulong author) =>
            Assert.Throws<InvalidOperationException>(() => c.Alerts.TriggerAutoModeration(rule, "a spoiler", author)).Message;

        Assert.Equal($"Guild {c.Guild.Id} has no auto moderation rule 1.", Refusal(1, c.Alice));
        Assert.Equal($"Auto moderation rule {disabled} is disabled: enable it before triggering it.", Refusal(disabled, c.Alice));
        Assert.Equal($"Auto moderation rule {profile} applies to member profiles, not to messages.", Refusal(profile, c.Alice));
        Assert.Equal($"User {robot} is a bot: only the message of a user triggers an auto moderation rule.", Refusal(byRole, robot));
        Assert.Equal($"Rule {byRole} exempts role {vip} of user {bob}.", Refusal(byRole, bob));
        // A thread is exempt with its parent.
        Assert.Equal(
            $"Rule {byChannel} exempts channel {c.General.Id}.",
            Assert.Throws<InvalidOperationException>(() => thread.TriggerAutoModeration(byChannel, "a spoiler", c.Alice)).Message
        );
        Assert.Throws<ArgumentNullException>(() => c.Alerts.TriggerAutoModeration(byRole, null!, c.Alice));
        Assert.Throws<ArgumentException>(() => c.Alerts.TriggerAutoModeration(byRole, "", c.Alice));
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetMessagesAsync(c.Alerts.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task TriggerAutoModeration_ReachesTheBotAsMessagesAndAMemberUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var c = NewContext(discord);
        var rule = c.Guild.AutoModerationRule(Rule(Alert(c.Alerts.Id), Timeout()));
        using var client = discord.CreateGatewayClient(
            new()
            {
                Intents =
                    global::NetCord.Gateway.GatewayIntents.Guilds
                    | global::NetCord.Gateway.GatewayIntents.GuildMessages
                    | global::NetCord.Gateway.GatewayIntents.GuildUsers,
            }
        );
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        c.General.TriggerAutoModeration(rule, "a spoiler", c.Alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            ["MESSAGE_CREATE", "MESSAGE_CREATE", "GUILD_MEMBER_UPDATE"],
            discord.Recorded.GatewayFrames.Select(frame => frame.EventName).Where(name => name is "MESSAGE_CREATE" or "GUILD_MEMBER_UPDATE")
        );
    }
}
