using Enx.NetCord.Testing.State;
using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The auto moderation of the state (M4-REST-07C, ADR 0022): the rules and their limits, and what a trigger of the seed writes and publishes.
/// The limits are documented; the order of the facts, the shape of the alert and the refusals are hypotheses, to confirm with UR-241.
/// </summary>
public sealed class AutoModerationStateTests
{
    private sealed record Fixture(FakeDiscordState State, ulong GuildId, ulong ChannelId, ulong AlertId, ulong UserId);

    private static Fixture Create(ISnowflakeGenerator? ids = null)
    {
        var state = NewState(ids: ids);
        var (guild, channel, user) = Seed(state);
        var alerts = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "mod-log"))
            .ValueOrThrow();
        return new Fixture(state, guild.Id, channel.Id, alerts.Id, user.Id);
    }

    private static AutoModerationRuleInput Input(
        AutoModerationRuleTriggerType type = AutoModerationRuleTriggerType.Keyword,
        params AutoModerationActionValue[] actions
    ) =>
        new(
            "rule",
            type == AutoModerationRuleTriggerType.UserProfile
                ? AutoModerationRuleEventType.UserUpdate
                : AutoModerationRuleEventType.MessageSend,
            type,
            EquatableArray<AutoModerationActionValue>.From(actions.Length == 0 ? [new(AutoModerationActionType.BlockMessage)] : actions)
        )
        {
            Enabled = true,
        };

    private static ulong Rule(Fixture f, AutoModerationRuleInput input) =>
        f.State.CreateAutoModerationRule(StateCaller.Fixture, f.GuildId, input).ValueOrThrow().Id;

    private static StateResult<ulong?> Trigger(Fixture f, ulong ruleId, ulong? authorId = null, ulong? channelId = null) =>
        f.State.TriggerAutoModerationRule(
            StateCaller.Fixture,
            channelId ?? f.ChannelId,
            new AutoModerationTrigger(ruleId, authorId ?? f.UserId, "a spoiler", "*spoiler*", "spoiler")
        );

    private static AutoModerationActionValue Alert(Fixture f) => new(AutoModerationActionType.SendAlertMessage, ChannelId: f.AlertId);

    private static AutoModerationActionValue Timeout(int seconds = 60) => new(AutoModerationActionType.Timeout, DurationSeconds: seconds);

    [Fact]
    public void Trigger_EveryAction_RunsByAscendingTypeWithOneFactEach()
    {
        var f = Create();
        var rule = Rule(f, Input(actions: [Timeout(), Alert(f), new(AutoModerationActionType.BlockMessage)]));
        using var subscription = f.State.SubscribeGateway();

        var message = Trigger(f, rule).ValueOrThrow();

        Assert.Null(message);
        var changes = Drain(subscription);
        Assert.Equal(
            [
                typeof(AutoModerationActionExecuted),
                typeof(MessageCreated),
                typeof(AutoModerationActionExecuted),
                typeof(MemberUpdated),
                typeof(AutoModerationActionExecuted),
            ],
            changes.Select(change => change.GetType())
        );
        var alert = ((MessageCreated)changes[1]).Message;
        var executed = changes.OfType<AutoModerationActionExecuted>().ToArray();
        Assert.Equal(
            [AutoModerationActionType.BlockMessage, AutoModerationActionType.SendAlertMessage, AutoModerationActionType.Timeout],
            executed.Select(fact => fact.Action.Type)
        );
        Assert.Equal([null, alert.Id, null], executed.Select(fact => fact.AlertSystemMessageId));
        Assert.All(executed, fact =>
        {
            Assert.Null(fact.MessageId);
            Assert.Equal(
                (f.GuildId, rule, f.UserId, f.ChannelId, "a spoiler", "*spoiler*", "spoiler"),
                (fact.GuildId, fact.RuleId, fact.UserId, fact.ChannelId, fact.Content, fact.MatchedKeyword, fact.MatchedContent)
            );
            Assert.Equal(AutoModerationRuleTriggerType.Keyword, fact.RuleTriggerType);
        });
        Assert.Equal((f.AlertId, f.UserId, 24, string.Empty), (alert.ChannelId, alert.AuthorId, alert.Type, alert.Content));
        var member = ((MemberUpdated)changes[3]).Member;
        Assert.Equal(Start.AddSeconds(60), member.CommunicationDisabledUntil);
    }

    [Fact]
    public void Trigger_WithoutABlock_CreatesTheMessageBeforeTheActions()
    {
        var f = Create();
        var rule = Rule(f, Input(actions: [Alert(f)]));
        using var subscription = f.State.SubscribeGateway();

        var message = Trigger(f, rule).ValueOrThrow();

        var changes = Drain(subscription);
        Assert.Equal(
            [typeof(MessageCreated), typeof(MessageCreated), typeof(AutoModerationActionExecuted)],
            changes.Select(change => change.GetType())
        );
        var written = ((MessageCreated)changes[0]).Message;
        Assert.Equal((message, "a spoiler", 0), (written.Id, written.Content, written.Type));
        Assert.Equal(message, ((AutoModerationActionExecuted)changes[2]).MessageId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trigger_ADeletedAlertChannelOrATimeoutOfTheOwnerOrAnAdministrator_PublishNoFactForTheAction(bool administrator)
    {
        var f = Create();
        var rule = Rule(f, Input(actions: [new(AutoModerationActionType.BlockMessage), Alert(f), Timeout()]));
        f.State.DeleteChannel(StateCaller.Fixture, f.AlertId).ValueOrThrow();
        var author = f.State.GetGuild(StateCaller.Fixture, f.GuildId).ValueOrThrow().OwnerId;
        if (administrator)
        {
            var admin = new CreateRoleInput(f.GuildId, "admin", Permissions: (ulong)Permissions.Administrator);
            var role = f.State.CreateRole(StateCaller.Fixture, admin).ValueOrThrow().Id;
            f.State.AddMemberRole(StateCaller.Fixture, f.GuildId, f.UserId, role).ValueOrThrow();
            Assert.NotEqual(f.UserId, author);
            author = f.UserId;
        }

        using var subscription = f.State.SubscribeGateway();

        Trigger(f, rule, authorId: author).ValueOrThrow();

        var executed = Assert.IsType<AutoModerationActionExecuted>(Assert.Single(Drain(subscription)));
        Assert.Equal(AutoModerationActionType.BlockMessage, executed.Action.Type);
    }

    [Fact]
    public void Trigger_Refused_WritesNothingAndCallsNoGenerator()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        var f = Create(generator);
        var role = f.State.CreateRole(StateCaller.Fixture, new CreateRoleInput(f.GuildId, "vip")).ValueOrThrow().Id;
        f.State.AddMemberRole(StateCaller.Fixture, f.GuildId, f.UserId, role).ValueOrThrow();
        var robot = f.State.CreateUser(new CreateUserInput("robot", IsBot: true)).Id;
        f.State.AddMember(StateCaller.Fixture, new AddMemberInput(f.GuildId, robot)).ValueOrThrow();
        var stranger = f.State.CreateUser(new CreateUserInput("stranger")).Id;
        var disabled = Rule(f, Input() with { Enabled = false });
        var profile = Rule(f, Input(AutoModerationRuleTriggerType.UserProfile));
        var exemptRole = Rule(f, Input(AutoModerationRuleTriggerType.Spam) with { ExemptRoles = EquatableArray<ulong>.From([role]) });
        var exemptChannel = Rule(
            f,
            Input(AutoModerationRuleTriggerType.KeywordPreset) with
            {
                ExemptChannels = EquatableArray<ulong>.From([f.ChannelId]),
            }
        );
        var rule = Rule(f, Input(AutoModerationRuleTriggerType.MentionSpam, Alert(f)));
        var calls = generator.Calls;
        using var subscription = f.State.SubscribeGateway();

        StateFailureKind Refusal(ulong ruleId, ulong? authorId = null)
        {
            var result = Trigger(f, ruleId, authorId);
            Assert.False(result.TryGetValue(out _));
            return result.Failure.Kind;
        }

        Assert.Equal(StateFailureKind.UnknownAutoModerationRule, Refusal(1));
        Assert.Equal(StateFailureKind.AutoModerationRuleDisabled, Refusal(disabled));
        Assert.Equal(StateFailureKind.AutoModerationRuleNotForMessages, Refusal(profile));
        Assert.Equal(StateFailureKind.UnknownUser, Refusal(rule, 1));
        Assert.Equal(StateFailureKind.UnknownMember, Refusal(rule, stranger));
        Assert.Equal(StateFailureKind.AutoModerationAuthorIsBot, Refusal(rule, robot));
        Assert.Equal(StateFailureKind.AutoModerationExemptRole, Refusal(exemptRole));
        Assert.Equal(StateFailureKind.AutoModerationExemptChannel, Refusal(exemptChannel));

        Assert.Equal(calls, generator.Calls);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Trigger_WithAFailingGenerator_WritesNeitherTheMessageNorTheAlertNorTheTimeout(int allowed)
    {
        int? remaining = null;
        var ids = new DefaultSnowflakeGenerator();
        var f = Create(
            new ScriptedGenerator(at =>
            {
                if (remaining == 0)
                {
                    throw new InvalidOperationException("no more IDs");
                }

                remaining--;
                return ids.Next(at);
            })
        );
        var rule = Rule(f, Input(actions: [Alert(f), Timeout()]));
        using var subscription = f.State.SubscribeGateway();
        remaining = allowed;

        Assert.Throws<InvalidOperationException>(() => Trigger(f, rule));

        Assert.Empty(Drain(subscription));
        Assert.Null(f.State.GetGuildMember(StateCaller.Fixture, f.GuildId, f.UserId).ValueOrThrow().Member.CommunicationDisabledUntil);
    }

    [Fact]
    public void Create_PastTheLimitOfATriggerType_IsRefusedForEveryCallerWithoutAnId()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        var f = Create(generator);
        for (var i = 0; i < AutoModerationRules.MaxKeywordRules; i++)
        {
            Rule(f, Input());
        }

        Rule(f, Input(AutoModerationRuleTriggerType.Spam));
        var calls = generator.Calls;

        var keyword = f.State.CreateAutoModerationRule(StateCaller.Fixture, f.GuildId, Input());
        var spam = f.State.CreateAutoModerationRule(StateCaller.Fixture, f.GuildId, Input(AutoModerationRuleTriggerType.Spam));

        Assert.False(keyword.TryGetValue(out _));
        Assert.Equal((StateFailureKind.TooManyAutoModerationRules, 6), (keyword.Failure.Kind, keyword.Failure.Limit));
        Assert.False(spam.TryGetValue(out _));
        Assert.Equal((StateFailureKind.TooManyAutoModerationRules, 1), (spam.Failure.Kind, spam.Failure.Limit));
        Assert.Equal(calls, generator.Calls);
    }

    [Fact]
    public void Rules_PublishOneFactPerWrite_AndKeepOnlyTheKeysOfTheirType()
    {
        var f = Create();
        using var subscription = f.State.SubscribeGateway();
        var sent = AutoModerationTriggerMetadata.Empty with { KeywordFilter = EquatableArray<string>.From(["a"]), MentionTotalLimit = 5 };

        var id = Rule(f, Input() with { TriggerMetadata = sent });
        var updated = f.State.UpdateAutoModerationRule(StateCaller.Fixture, f.GuildId, id, new AutoModerationRuleUpdate()).ValueOrThrow();
        f.State.DeleteAutoModerationRule(StateCaller.Fixture, f.GuildId, id).ValueOrThrow();

        Assert.Equal((0, "a"), (updated.TriggerMetadata.MentionTotalLimit, Assert.Single(updated.TriggerMetadata.KeywordFilter)));
        Assert.Equal(
            [typeof(AutoModerationRuleCreated), typeof(AutoModerationRuleUpdated), typeof(AutoModerationRuleDeleted)],
            Drain(subscription).Select(change => change.GetType())
        );
        Assert.Empty(f.State.ListAutoModerationRules(StateCaller.Fixture, f.GuildId).ValueOrThrow());
    }

    [Theory]
    [InlineData(Permissions.ManageGuild, true)]
    [InlineData(Permissions.Administrator, true)]
    [InlineData(Permissions.ManageChannels, false)]
    public void Facts_AreToldOnlyToABotThatManagesTheGuild(Permissions botPermissions, bool told)
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var guild = state.CreateGuild(new CreateGuildInput("guild", WithBot: true, BotPermissions: (ulong)botPermissions)).Value.Guild;
        var channel = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "general"))
            .ValueOrThrow();
        var user = state.CreateUser(new CreateUserInput("alice"));
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, user.Id)).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        var rule = state.CreateAutoModerationRule(StateCaller.Fixture, guild.Id, Input()).ValueOrThrow();
        state
            .TriggerAutoModerationRule(
                StateCaller.Fixture,
                channel.Id,
                new AutoModerationTrigger(rule.Id, user.Id, "a spoiler", null, null)
            )
            .ValueOrThrow();

        Assert.Equal(
            told ? [typeof(AutoModerationRuleCreated), typeof(AutoModerationActionExecuted)] : Array.Empty<Type>(),
            Drain(subscription).Select(change => change.GetType())
        );
    }
}
