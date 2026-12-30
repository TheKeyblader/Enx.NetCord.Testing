using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The polls of the state (M4-REST-06A, ADR 0021): votes, their refusals, the end, the deadline pass and the index of open polls. The order
/// of the refusals is a hypothesis, to confirm with UR-233.
/// </summary>
public sealed class PollStateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PollInput Poll(int hours = 1, bool multiselect = false) =>
        new("Q", [new PollAnswerInput("A", null), new PollAnswerInput("B", null)], hours, multiselect, 1);

    private static ulong CreatePoll(FakeDiscordState state, ulong channelId, ulong authorId, int hours = 1, bool multiselect = false) =>
        state
            .CreateMessage(StateCaller.Fixture, new CreateMessageInput(channelId, authorId, string.Empty, Poll: Poll(hours, multiselect)))
            .ValueOrThrow()
            .Id;

    [Fact]
    [Parity("MESSAGE_POLL_VOTE_ADD")]
    [Parity("MESSAGE_POLL_VOTE_REMOVE")]
    public void AddAndRemovePollVote_PublishOneFactEachAndNothingWhenNothingChanges()
    {
        var state = NewState();
        var (guild, channel, user) = Seed(state);
        var poll = CreatePoll(state, channel.Id, user.Id);
        using var subscription = state.SubscribeGateway();

        Assert.True(state.AddPollVote(StateCaller.Fixture, channel.Id, poll, 1, user.Id).ValueOrThrow());
        Assert.False(state.AddPollVote(StateCaller.Fixture, channel.Id, poll, 1, user.Id).ValueOrThrow());
        Assert.True(state.RemovePollVote(StateCaller.Fixture, channel.Id, poll, 1, user.Id).ValueOrThrow());
        Assert.False(state.RemovePollVote(StateCaller.Fixture, channel.Id, poll, 1, user.Id).ValueOrThrow());

        var changes = Drain(subscription);
        Assert.Collection(
            changes,
            change =>
            {
                var added = Assert.IsType<PollVoteAdded>(change);
                Assert.Equal(
                    (channel.Id, guild.Id, poll, user.Id, 1),
                    (added.ChannelId, added.GuildId!.Value, added.MessageId, added.UserId, added.AnswerId)
                );
            },
            change => Assert.Equal(1, Assert.IsType<PollVoteRemoved>(change).AnswerId)
        );
    }

    [Fact]
    public void AddPollVote_SecondAnswer_IsRefusedUnlessThePollAllowsSeveral()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var single = CreatePoll(state, channel.Id, user.Id);
        var several = CreatePoll(state, channel.Id, user.Id, multiselect: true);
        state.AddPollVote(StateCaller.Fixture, channel.Id, single, 2, user.Id).ValueOrThrow();
        state.AddPollVote(StateCaller.Fixture, channel.Id, several, 2, user.Id).ValueOrThrow();

        var refused = state.AddPollVote(StateCaller.Fixture, channel.Id, single, 1, user.Id);
        var accepted = state.AddPollVote(StateCaller.Fixture, channel.Id, several, 1, user.Id);

        Assert.False(refused.TryGetValue(out _));
        Assert.Equal((StateFailureKind.PollSingleAnswer, 2), (refused.Failure.Kind, refused.Failure.Index!.Value));
        Assert.True(accepted.ValueOrThrow());
    }

    [Fact]
    public void AddPollVote_Refusals_AreTheMessageThenThePollThenTheAnswerThenTheUser()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var bot = state.CreateUser(new CreateUserInput("robot", IsBot: true));
        var plain = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "no poll")).ValueOrThrow().Id;
        var poll = CreatePoll(state, channel.Id, user.Id);
        var ended = CreatePoll(state, channel.Id, user.Id);
        state.EndPoll(StateCaller.Fixture, channel.Id, ended).ValueOrThrow();

        StateFailureKind Vote(ulong message, int answer, ulong voter) =>
            state.AddPollVote(StateCaller.Fixture, channel.Id, message, answer, voter).Failure.Kind;

        Assert.Equal(StateFailureKind.UnknownMessage, Vote(1, 3, 1));
        Assert.Equal(StateFailureKind.NotAPollMessage, Vote(plain, 3, 1));
        Assert.Equal(StateFailureKind.PollExpired, Vote(ended, 3, 1));
        Assert.Equal(StateFailureKind.UnknownPollAnswer, Vote(poll, 3, 1));
        Assert.Equal(StateFailureKind.UnknownPollAnswer, Vote(poll, 0, user.Id));
        Assert.Equal(StateFailureKind.UnknownUser, Vote(poll, 1, 1));
        Assert.Equal(StateFailureKind.PollVoterIsBot, Vote(poll, 1, bot.Id));
    }

    [Fact]
    public void DuePolls_EndByExpiryThenById_WithAnUpdateThenAResultEach()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var (guild, channel, user) = Seed(state);
        var later = CreatePoll(state, channel.Id, user.Id, hours: 2);
        var first = CreatePoll(state, channel.Id, user.Id, hours: 1);
        var second = CreatePoll(state, channel.Id, user.Id, hours: 1);
        using var subscription = state.SubscribeGateway();
        clock.Advance(TimeSpan.FromHours(3));

        state.GetGuild(StateCaller.Fixture, guild.Id).ValueOrThrow();

        var changes = Drain(subscription);
        Assert.Equal(6, changes.Count);
        Assert.Equal([first, second, later], changes.OfType<MessageEdited>().Select(edit => edit.Message.Id));
        Assert.Equal(
            [first, second, later],
            changes.OfType<MessageCreated>().Select(created => created.Message.Reference!.MessageId!.Value)
        );
        Assert.Empty(state.FindOpenPolls());
    }

    [Fact]
    public void Operations_WithoutAnOpenPoll_DoNotReadTheClock()
    {
        var clock = new CountingTimeProvider(Start);
        var state = NewState(clock);
        var (guild, channel, user) = Seed(state);
        var poll = CreatePoll(state, channel.Id, user.Id);
        state.EndPoll(StateCaller.Fixture, channel.Id, poll).ValueOrThrow();
        var reads = clock.Reads;

        state.GetGuild(StateCaller.Fixture, guild.Id).ValueOrThrow();

        Assert.Equal(reads, clock.Reads);
    }

    // The clock passes the expiry between two readings: an operation keeps the instant of its first one, so no result message takes an ID
    // that the new message could not follow.
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public void CreateMessage_ForwardWithAClockPassingAnExpiry_CreatesTheMessageWithItsFirstInstant()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var (_, channel, user) = Seed(state);
        var source = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "look")).ValueOrThrow().Id;
        var poll = CreatePoll(state, channel.Id, user.Id);
        clock.Advance(TimeSpan.FromMinutes(59.5));
        clock.AutoAdvanceAmount = TimeSpan.FromMinutes(1);

        var forward = state
            .CreateMessage(
                StateCaller.Fixture,
                new CreateMessageInput(
                    channel.Id,
                    user.Id,
                    string.Empty,
                    Reference: new MessageReferenceInput(source, channel.Id, FailIfNotExists: true, Type: 1)
                )
            )
            .ValueOrThrow();

        Assert.True(forward.Id > poll);
        Assert.Equal([poll], state.FindOpenPolls());
    }

    [Fact]
    public void ListActiveThreads_WithAClockPassingAnExpiry_ReadsTheClockOnce()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var (guild, channel, user) = Seed(state);
        var poll = CreatePoll(state, channel.Id, user.Id);
        clock.Advance(TimeSpan.FromMinutes(59.5));
        clock.AutoAdvanceAmount = TimeSpan.FromMinutes(1);

        state.ListActiveThreads(StateCaller.Fixture, guild.Id).ValueOrThrow();

        Assert.Equal([poll], state.FindOpenPolls());
    }

    // The ID of the result message is allocated before anything is written, by the expire operation and by the deadline pass.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EndOfAPoll_GeneratorThatThrows_WritesNothing(bool early)
    {
        var clock = new FakeTimeProvider(Start);
        var ids = new DefaultSnowflakeGenerator();
        var failing = false;
        var state = NewState(
            clock,
            new ScriptedGenerator(at => failing ? throw new InvalidOperationException("no more IDs") : ids.Next(at))
        );
        var (guild, channel, user) = Seed(state);
        var poll = CreatePoll(state, channel.Id, user.Id);
        using var subscription = state.SubscribeGateway();
        clock.Advance(early ? TimeSpan.FromMinutes(5) : TimeSpan.FromHours(2));
        failing = true;

        void End()
        {
            if (early)
            {
                state.EndPoll(StateCaller.Fixture, channel.Id, poll);
            }
            else
            {
                state.GetGuild(StateCaller.Fixture, guild.Id);
            }
        }

        Assert.Throws<InvalidOperationException>(End);

        var stored = state.FindMessage(channel.Id, poll)!;
        Assert.False(stored.Poll!.Ended);
        Assert.Equal(Start.AddHours(1), stored.Poll.Expiry);
        Assert.Equal(poll, state.FindChannel(channel.Id)!.LastMessageId);
        Assert.Equal([poll], state.FindOpenPolls());
        Assert.Empty(Drain(subscription));

        failing = false;
        End();

        Assert.Empty(state.FindOpenPolls());
    }

    // The index names open polls of present messages only, whatever removed the message. The sixth removal, that of an interaction message
    // through its token, is covered by InteractionPollTests.DeleteThroughTheToken_MessageWithAnOpenPoll_LeavesNothingToEnd.
    [Theory]
    [InlineData("delete")]
    [InlineData("bulk")]
    [InlineData("ban")]
    [InlineData("webhook")]
    [InlineData("channel")]
    [InlineData("thread")]
    public async Task OpenPolls_RemovedMessage_LeavesTheIndex(string way)
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var thread = general.Thread("talk", alice);
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var poll = new MessagePollProperties(
            new MessagePollMediaProperties { Text = "Q" },
            [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" })]
        );
        var channelId = way == "thread" ? thread.Id : general.Id;
        var removed =
            way == "webhook"
                ? (
                    await rest.ExecuteWebhookAsync(
                        webhook.Id,
                        webhook.Token!,
                        new WebhookMessageProperties { Poll = poll },
                        wait: true,
                        cancellationToken: Ct
                    )
                )!.Id
                : CreatePoll(discord.State, channelId, alice);
        Assert.Equal([removed], discord.State.FindOpenPolls());

        switch (way)
        {
            case "delete":
                general.DeleteMessage(removed);
                break;
            case "bulk":
                var other = general.Message("other", alice);
                await rest.DeleteMessagesAsync(general.Id, [removed, other], cancellationToken: Ct);
                break;
            case "ban":
                await rest.BanGuildUserAsync(guild.Id, alice, 3600, cancellationToken: Ct);
                break;
            case "webhook":
                await rest.DeleteWebhookMessageAsync(webhook.Id, webhook.Token!, removed, cancellationToken: Ct);
                break;
            case "channel":
                await rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);
                break;
            default:
                await rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);
                break;
        }

        Assert.Empty(discord.State.FindOpenPolls());
        clock.Advance(TimeSpan.FromDays(2));
        await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct);
    }
}
