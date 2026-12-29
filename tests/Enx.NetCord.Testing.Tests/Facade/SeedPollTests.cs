using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// The seed of a poll, of its votes and of its end (M4-REST-06A, ADR 0021, § 2), read back by the real NetCord client. The refusals of a
/// vote are hypotheses, to confirm with UR-233.
/// </summary>
public sealed class SeedPollTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MessagePollProperties Poll(params string[] answers) =>
        new(
            new MessagePollMediaProperties { Text = "Q" },
            (answers.Length > 0 ? answers : ["A", "B"]).Select(answer => new MessagePollAnswerProperties(
                new MessagePollMediaProperties { Text = answer }
            ))
        );

    private static SeededMessageOptions With(MessagePollProperties poll) => new() { Poll = poll };

    [Fact]
    public async Task Message_WithAPoll_IsReadBackWithItsDefaultDurationAndNoRequestIsRecorded()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var poll = Poll();
        poll.AllowMultiselect = true;
        var message = general.Message(string.Empty, alice, options: With(poll));
        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();

        var read = (await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Poll!;

        Assert.Equal("Q", read.Question.Text);
        Assert.Equal(["A", "B"], read.Answers.Select(answer => answer.PollMedia.Text));
        Assert.True(read.AllowMultiselect);
        Assert.Equal(Start.AddHours(24), read.ExpiresAt);
        Assert.False(read.Results!.IsFinalized);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("voice")]
    [InlineData("dm")]
    [InlineData("thread")]
    public async Task VoteRemoveVoteAndEndPoll_EveryMessageChannel_ShowTheCounts(string kind)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var options = With(Poll());
        ulong channelId;
        ulong message;
        Action<int> vote;
        Action<int> remove;
        Action end;
        switch (kind)
        {
            case "text":
                var text = guild.TextChannel("general");
                channelId = text.Id;
                message = text.Message(string.Empty, alice, options: options);
                (vote, remove, end) = (
                    answer => text.Vote(message, answer, alice),
                    answer => text.RemoveVote(message, answer, alice),
                    () => text.EndPoll(message)
                );
                break;
            case "voice":
                var voice = guild.VoiceChannel("lounge");
                channelId = voice.Id;
                message = voice.Message(string.Empty, alice, options: options);
                (vote, remove, end) = (
                    answer => voice.Vote(message, answer, alice),
                    answer => voice.RemoveVote(message, answer, alice),
                    () => voice.EndPoll(message)
                );
                break;
            case "dm":
                var dm = discord.Seed.DMChannel(alice);
                channelId = dm.Id;
                message = dm.Message(string.Empty, alice, options: options);
                (vote, remove, end) = (
                    answer => dm.Vote(message, answer, alice),
                    answer => dm.RemoveVote(message, answer, alice),
                    () => dm.EndPoll(message)
                );
                break;
            default:
                var thread = guild.TextChannel("general").Thread("talk", alice);
                channelId = thread.Id;
                message = thread.Message(string.Empty, alice, options: options);
                (vote, remove, end) = (
                    answer => thread.Vote(message, answer, alice),
                    answer => thread.RemoveVote(message, answer, alice),
                    () => thread.EndPoll(message)
                );
                break;
        }

        vote(1);
        remove(1);
        vote(2);
        end();
        using var rest = discord.CreateRestClient();

        var read = (await rest.GetMessageAsync(channelId, message, cancellationToken: Ct)).Poll!;

        var count = Assert.Single(read.Results!.Answers);
        Assert.Equal((2, 1), (count.AnswerId, count.Count));
        Assert.True(read.Results.IsFinalized);
    }

    [Fact]
    public async Task Vote_Refusals_SayWhatIsWrongAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var plain = general.Message("no poll", alice);
        var poll = general.Message(string.Empty, alice, options: With(Poll()));
        general.Vote(poll, 1, alice);

        string Refused(Action gesture) => Assert.Throws<InvalidOperationException>(gesture).Message;

        Assert.Equal($"Message {plain} has no poll.", Refused(() => general.Vote(plain, 1, alice)));
        Assert.Equal($"Message {plain} has no poll.", Refused(() => general.EndPoll(plain)));
        Assert.Equal($"The poll of message {poll} has no answer 3: its answers are 1 to 2.", Refused(() => general.Vote(poll, 3, alice)));
        Assert.Equal(
            $"User {discord.ApplicationId} is a bot: apps cannot vote on polls.",
            Refused(() => general.Vote(poll, 1, discord.ApplicationId))
        );
        Assert.Equal($"User {alice} has already voted for answer 1 of message {poll}.", Refused(() => general.Vote(poll, 1, alice)));
        Assert.Equal(
            $"The poll of message {poll} allows one answer per user: remove the vote of user {alice} for answer 1 first.",
            Refused(() => general.Vote(poll, 2, alice))
        );
        Assert.Equal($"User {alice} has no vote for answer 2 of message {poll}.", Refused(() => general.RemoveVote(poll, 2, alice)));
        Assert.Equal($"Message {poll} has a poll: a poll message cannot be edited.", Refused(() => general.EditMessage(poll, "x")));
        general.EndPoll(poll);
        Assert.Equal($"The poll of message {poll} has ended.", Refused(() => general.Vote(poll, 2, alice)));
        Assert.Equal($"The poll of message {poll} has ended.", Refused(() => general.EndPoll(poll)));
        using var rest = discord.CreateRestClient();
        Assert.Equal([alice], (await rest.GetMessagePollAnswerVotersAsync(general.Id, poll, 1).ToListAsync(Ct)).Select(user => user.Id));
    }

    [Fact]
    public async Task Vote_ArchivedThread_IsRefusedWhileTheRemovalOfAVoteIsNot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("talk", alice);
        var poll = thread.Message(string.Empty, alice, options: With(Poll()));
        thread.Vote(poll, 1, alice);
        thread.Archive(locked: true);

        Assert.Throws<InvalidOperationException>(() => thread.Vote(poll, 1, bob));
        thread.RemoveVote(poll, 1, alice);

        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetMessagePollAnswerVotersAsync(thread.Id, poll, 1).ToListAsync(Ct));
        var read = Assert.IsAssignableFrom<GuildThread>(await rest.GetChannelAsync(thread.Id, cancellationToken: Ct));
        Assert.True(read.Metadata.Archived);
    }

    [Fact]
    public async Task Message_InvalidPoll_IsAnArgumentExceptionAndSeedsNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var tooLong = Poll(new string('a', 56));
        var componentsV2 = new SeededMessageOptions
        {
            Poll = Poll(),
            ComponentsV2 = true,
            Components = [new TextDisplayProperties("v2")],
        };

        var bounds = Assert.Throws<ArgumentException>(() => general.Message("x", alice, options: With(tooLong)));
        var v2 = Assert.Throws<ArgumentException>(() => general.Message(string.Empty, discord.ApplicationId, options: componentsV2));

        Assert.Equal(("options", "options"), (bounds.ParamName, v2.ParamName));
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));
    }
}
