using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Auto moderation driven through the real NetCord <see cref="RestClient"/> (<c>developers/resources/auto-moderation.mdx</c>), with every
/// response checked against the OpenAPI contract.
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
}
