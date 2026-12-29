using System.Collections.Concurrent;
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
/// M4-REST-06B (ADR 0021, § 8): the poll votes of the state translated into <c>MESSAGE_POLL_VOTE_ADD</c> and <c>MESSAGE_POLL_VOTE_REMOVE</c>,
/// and the end of a poll, received by the real NetCord <see cref="GatewayClient"/>. The fields and the intents are documented; the absence of
/// a <c>MESSAGE_UPDATE</c> for a vote, the votes received without <c>MESSAGE_CONTENT</c>, the silence of an unseen channel and the events of
/// an end are hypotheses, to confirm with UR-233.
/// </summary>
public sealed class PollDispatchTests
{
    private const GatewayIntents Messages = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages;
    private const GatewayIntents Votes = GatewayIntents.GuildMessagePolls | GatewayIntents.DirectMessagePolls;

    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] VoteFields = ["user_id", "channel_id", "message_id", "guild_id", "answer_id"];

    /// <summary>How a poll ends.</summary>
    public enum PollEnd
    {
        /// <summary>The bot calls the route.</summary>
        Route,

        /// <summary>The seed ends it.</summary>
        Seed,

        /// <summary>The clock passes its expiry, then a request consults the channel.</summary>
        Expiry,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MessagePollProperties Poll(bool multiselect = false) =>
        new(new() { Text = "Best?" }, [new(new() { Text = "A" }), new(new() { Text = "B" })])
        {
            DurationInHours = 1,
            AllowMultiselect = multiselect,
        };

    private static SeededMessageOptions WithPoll(bool multiselect = false) => new() { Poll = Poll(multiselect) };

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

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

    private static ConcurrentQueue<(string Event, MessagePollVoteEventArgs Args)> RecordVotes(GatewayClient client)
    {
        var votes = new ConcurrentQueue<(string, MessagePollVoteEventArgs)>();
        client.MessagePollVoteAdd += args =>
        {
            votes.Enqueue(("add", args));
            return default;
        };
        client.MessagePollVoteRemove += args =>
        {
            votes.Enqueue(("remove", args));
            return default;
        };
        return votes;
    }

    // ----- The votes ------------------------------------------------------------------------

    [Fact, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE")]
    public async Task Vote_GuildChannel_NetCordReadsEachVoteAndNoMessageUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var poll = general.Message(string.Empty, alice, options: WithPoll(multiselect: true));
        using var client = await StartAsync(discord, Messages | Votes);
        var votes = RecordVotes(client);

        var frames = await FramesOfAsync(discord, () =>
        {
            general.Vote(poll, 1, bob);
            general.Vote(poll, 2, bob); // documented: one event per answer
            general.RemoveVote(poll, 1, bob);
        });

        Assert.Equal(["MESSAGE_POLL_VOTE_ADD", "MESSAGE_POLL_VOTE_ADD", "MESSAGE_POLL_VOTE_REMOVE"], Events(frames));
        Assert.Equal([("add", 1), ("add", 2), ("remove", 1)], votes.Select(vote => (vote.Event, vote.Args.AnswerId)));
        Assert.All(votes, vote =>
            Assert.Equal(
                (bob, general.Id, poll, (ulong?)guild.Id),
                (vote.Args.UserId, vote.Args.ChannelId, vote.Args.MessageId, vote.Args.GuildId)
            )
        );
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_POLL_VOTE_REMOVE");
    }

    [Fact, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE")]
    public async Task Vote_GuildChannel_RawShapeIsTheDocumentedOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var poll = general.Message(string.Empty, alice, options: WithPoll());
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessagePolls);

        general.Vote(poll, 2, alice);
        var added = await ReceiveDispatchAsync(connection, "MESSAGE_POLL_VOTE_ADD");
        general.RemoveVote(poll, 2, alice);
        var removed = await ReceiveDispatchAsync(connection, "MESSAGE_POLL_VOTE_REMOVE");

        Assert.All([added, removed], d =>
        {
            Assert.Equal(VoteFields, Names(d));
            Assert.Equal(Id(alice), d.GetProperty("user_id").GetString());
            Assert.Equal(Id(general.Id), d.GetProperty("channel_id").GetString());
            Assert.Equal(Id(poll), d.GetProperty("message_id").GetString());
            Assert.Equal(Id(guild.Id), d.GetProperty("guild_id").GetString());
            Assert.Equal(JsonValueKind.Number, d.GetProperty("answer_id").ValueKind);
            Assert.Equal(2, d.GetProperty("answer_id").GetInt32());
        });
    }

    [Fact, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE")]
    public async Task Vote_DmOfTheBot_HasNoGuild()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var client = await StartAsync(discord, GatewayIntents.DirectMessagePolls);
        var votes = RecordVotes(client);
        var poll = await client.Rest.SendMessageAsync(dm.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);

        var frames = await FramesOfAsync(discord, () =>
        {
            dm.Vote(poll.Id, 1, alice);
            dm.RemoveVote(poll.Id, 1, alice);
        });

        Assert.Equal(["add", "remove"], votes.Select(vote => vote.Event));
        Assert.All(votes, vote =>
            Assert.Equal(
                (alice, dm.Id, poll.Id, (ulong?)null),
                (vote.Args.UserId, vote.Args.ChannelId, vote.Args.MessageId, vote.Args.GuildId)
            )
        );
        Assert.All(frames, frame => Assert.Equal(VoteFields.Where(field => field != "guild_id"), Names(frame.Data!.Value)));
    }

    [Fact, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE")]
    public async Task Vote_InAThread_ChannelIdIsTheThread()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").Thread("topic", alice);
        var poll = thread.Message(string.Empty, alice, options: WithPoll());
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessagePolls);
        var votes = RecordVotes(client);

        thread.Vote(poll, 1, alice);
        thread.RemoveVote(poll, 1, alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["add", "remove"], votes.Select(vote => vote.Event));
        Assert.All(votes, vote =>
            Assert.Equal((thread.Id, poll, (ulong?)guild.Id), (vote.Args.ChannelId, vote.Args.MessageId, vote.Args.GuildId))
        );
    }

    [Fact, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE"), Parity("channel-visibility")]
    public async Task Vote_PrivateThread_IsToldOnceTheBotIsInIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").PrivateThread("staff", alice);
        var poll = thread.Message(string.Empty, alice, options: WithPoll());
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessagePolls);

        Assert.Empty(await FramesOfAsync(discord, () =>
            {
                thread.Vote(poll, 1, alice);
                thread.RemoveVote(poll, 1, alice);
            }));

        thread.AddMember(discord.ApplicationId);
        Assert.Equal(["MESSAGE_POLL_VOTE_ADD", "MESSAGE_POLL_VOTE_REMOVE"], Events(await FramesOfAsync(discord, () =>
                {
                    thread.Vote(poll, 1, alice);
                    thread.RemoveVote(poll, 1, alice);
                })));
    }

    [Theory, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE"), Parity("intents-filter")]
    [InlineData(GatewayIntents.GuildMessagePolls, true, false)]
    [InlineData(GatewayIntents.DirectMessagePolls, false, true)]
    [InlineData(Votes, true, true)] // without MESSAGE_CONTENT
    [InlineData(GatewayIntents.All & ~Votes, false, false)]
    public async Task Vote_GuildAndDm_FollowTheirOwnIntent(GatewayIntents intents, bool inGuild, bool inDm)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var dm = discord.Seed.DMChannel(alice);
        var guildPoll = general.Message(string.Empty, alice, options: WithPoll());
        var dmPoll = dm.Message(string.Empty, alice, options: WithPoll());
        using var client = await StartAsync(discord, intents);
        var votes = RecordVotes(client);

        general.Vote(guildPoll, 1, alice);
        general.RemoveVote(guildPoll, 1, alice);
        dm.Vote(dmPoll, 1, alice);
        dm.RemoveVote(dmPoll, 1, alice);
        await discord.Gateway.FlushAsync(Ct);

        List<(string, ulong)> expected = [];
        if (inGuild)
        {
            expected.AddRange([("add", guildPoll), ("remove", guildPoll)]);
        }

        if (inDm)
        {
            expected.AddRange([("add", dmPoll), ("remove", dmPoll)]);
        }

        Assert.Equal(expected, votes.Select(vote => (vote.Event, vote.Args.MessageId)));
    }

    [Fact, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE"), Parity("resume-replay"), Parity("RESUME")]
    public async Task ResumeAsync_VotesWhileDetached_AreReplayedInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var poll = general.Message(string.Empty, alice, options: WithPoll());
        using var client = await StartAsync(discord, Messages | Votes);
        var votes = RecordVotes(client);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        general.Vote(poll, 1, alice);
        general.RemoveVote(poll, 1, alice);
        general.Vote(poll, 2, alice);
        general.EndPoll(poll);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            ["MESSAGE_POLL_VOTE_ADD", "MESSAGE_POLL_VOTE_REMOVE", "MESSAGE_POLL_VOTE_ADD", "MESSAGE_UPDATE", "MESSAGE_CREATE"],
            Events(discord.Recorded.GatewayFrames.Where(frame => frame.IsReplay))
        );
        Assert.Equal([("add", 1), ("remove", 1), ("add", 2)], votes.Select(vote => (vote.Event, vote.Args.AnswerId)));
    }

    // ----- The end --------------------------------------------------------------------------

    [Theory, Parity("MESSAGE_UPDATE"), Parity("MESSAGE_CREATE")]
    [InlineData(PollEnd.Route)]
    [InlineData(PollEnd.Seed)]
    [InlineData(PollEnd.Expiry)]
    public async Task End_OfAPollOfTheBot_IsAnUpdateThenTheResultMessage(PollEnd end)
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord, Messages | Votes);
        var poll = await client.Rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        general.Vote(poll.Id, 2, alice);
        await discord.Gateway.FlushAsync(Ct);
        var messages = new ConcurrentQueue<(string Event, Message Message)>();
        client.MessageUpdate += message =>
        {
            messages.Enqueue(("update", message));
            return default;
        };
        client.MessageCreate += message =>
        {
            messages.Enqueue(("create", message));
            return default;
        };

        var frames = await FramesOfAsync(discord, async () =>
        {
            switch (end)
            {
                case PollEnd.Route:
                    await client.Rest.EndMessagePollAsync(general.Id, poll.Id, cancellationToken: Ct);
                    break;
                case PollEnd.Seed:
                    general.EndPoll(poll.Id);
                    break;
                default:
                    clock.Advance(TimeSpan.FromHours(2));
                    await discord.Gateway.FlushAsync(Ct);
                    Assert.Empty(messages); // lazy: the clock alone announces nothing
                    await client.Rest.GetMessageAsync(general.Id, poll.Id, cancellationToken: Ct);
                    break;
            }
        });

        Assert.Equal(["MESSAGE_UPDATE", "MESSAGE_CREATE"], Events(frames));
        Assert.Equal(["update", "create"], messages.Select(message => message.Event));
        var (ended, result) = (messages.First().Message, messages.Last().Message);
        Assert.Equal(poll.Id, ended.Id);
        Assert.True(ended.Poll!.Results!.IsFinalized);
        var count = Assert.Single(ended.Poll.Results.Answers);
        Assert.Equal((2, 1), (count.AnswerId, count.Count));

        // The result is a message like any other: NetCord finds its guild and its channel in the cache.
        Assert.Equal(MessageType.PollResult, result.Type);
        Assert.Equal(EmbedType.PollResult, Assert.Single(result.Embeds).Type);
        Assert.Equal(poll.Id, result.MessageReference!.MessageId);
        Assert.Same(client.Cache.Guilds[guild.Id], result.Guild);
        Assert.Equal(general.Id, result.Channel!.Id);
    }

    [Fact, Parity("MESSAGE_UPDATE"), Parity("MESSAGE_CREATE"), Parity("message-content")]
    public async Task End_OfThePollOfAUserWithoutMessageContent_KeepsTheTypeButNotTheContent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var poll = general.Message(string.Empty, alice, options: WithPoll());
        using var client = await StartAsync(discord, Messages);

        var frames = await FramesOfAsync(discord, () => general.EndPoll(poll));

        Assert.Equal(["MESSAGE_UPDATE", "MESSAGE_CREATE"], Events(frames));
        Assert.False(frames[0].Data!.Value.TryGetProperty("poll", out _));
        var result = frames[1].Data!.Value;
        Assert.Equal((int)MessageType.PollResult, result.GetProperty("type").GetInt32());
        Assert.Empty(result.GetProperty("embeds").EnumerateArray());
        Assert.Equal(Id(poll), result.GetProperty("message_reference").GetProperty("message_id").GetString());
    }

    [Fact, Parity("MESSAGE_UPDATE"), Parity("MESSAGE_CREATE")]
    public async Task Start_AfterAnExpiry_TellsTheEndToTheConnectedSessionOnly()
    {
        // The projection of a new session ends the due polls first: they are part of what it starts from.
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        general.Message(string.Empty, guild.Member("alice"), options: WithPoll());
        using var connected = await StartAsync(discord, Messages);
        clock.Advance(TimeSpan.FromHours(2));

        GatewayClient late = null!;
        var frames = await FramesOfAsync(discord, async () => late = await StartAsync(discord, Messages));

        using (late)
        {
            Assert.Equal(["MESSAGE_UPDATE", "MESSAGE_CREATE"], Events(frames.Where(frame => frame.SessionId == connected.SessionId)));
            Assert.Equal(["READY", "GUILD_CREATE"], Events(frames.Where(frame => frame.SessionId == late.SessionId)));
        }
    }

    // ----- The example of ADR 0021 ----------------------------------------------------------

    [Fact, Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_CREATE")]
    public async Task Poll_VotesAndExpiry_ReachTheBot()
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.AllNonPrivileged);
        var votes = new List<(ulong User, int Answer)>();
        var results = new List<Message>();
        client.MessagePollVoteAdd += args =>
        {
            votes.Add((args.UserId, args.AnswerId));
            return default;
        };
        client.MessageCreate += message =>
        {
            if (message.Type is MessageType.PollResult)
            {
                results.Add(message);
            }

            return default;
        };

        var poll = await client.Rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        general.Vote(poll.Id, 1, alice);
        general.Vote(poll.Id, 2, bob);
        general.RemoveVote(poll.Id, 2, bob);
        var voters = await client.Rest.GetMessagePollAnswerVotersAsync(general.Id, poll.Id, 1).ToListAsync(Ct);

        clock.Advance(TimeSpan.FromHours(2)); // past the expiry: nothing happens yet
        var ended = await client.Rest.GetMessageAsync(general.Id, poll.Id, cancellationToken: Ct); // the next operation ends the poll first
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([alice], voters.Select(user => user.Id));
        Assert.Equal([(alice, 1), (bob, 2)], votes);
        Assert.True(ended.Poll!.Results!.IsFinalized);
        Assert.Equal(1, Assert.Single(ended.Poll.Results.Answers).Count);
        Assert.Equal(poll.Id, Assert.Single(results).MessageReference!.MessageId);
        Assert.Throws<InvalidOperationException>(() => general.Vote(poll.Id, 2, bob));

        // The poll of another user: the bot cannot end it, the seed can.
        var theirs = general.Message(string.Empty, alice, options: WithPoll());
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            client.Rest.EndMessagePollAsync(general.Id, theirs, cancellationToken: Ct)
        );
        general.EndPoll(theirs);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(50005, refused.Error!.Code);
        Assert.Equal(theirs, results[^1].MessageReference!.MessageId);
    }
}
