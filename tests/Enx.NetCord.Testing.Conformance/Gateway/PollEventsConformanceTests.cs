using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Gateway;

/// <summary>
/// The poll events received by the real NetCord <see cref="GatewayClient"/>: the <c>d</c> of the vote events checked against
/// <c>events/gateway-events.mdx</c>, and the messages sent at the end of a poll against the <c>MessageResponse</c> schema.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class PollEventsConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(
            new()
            {
                Intents =
                    GatewayIntents.Guilds
                    | GatewayIntents.GuildMessages
                    | GatewayIntents.DirectMessages
                    | GatewayIntents.GuildMessagePolls
                    | GatewayIntents.DirectMessagePolls,
            }
        );
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        return client;
    }

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(static frame => frame.EventName is not null)];
    }

    private static Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture) => FramesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    private static MessagePollProperties Poll() =>
        new(
            new MessagePollMediaProperties { Text = "Best?" },
            [
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "B" }),
            ]
        )
        {
            AllowMultiselect = true,
        };

    [Theory]
    [Parity("MESSAGE_POLL_VOTE_ADD")]
    [Parity("MESSAGE_POLL_VOTE_REMOVE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MessagePollVotes_AddedAndRemoved_HaveTheDocumentedFields(bool direct)
    {
        // gateway-events.mdx, « Message Poll Vote Add / Remove »: user_id, channel_id, message_id, guild_id?, answer_id; one event per answer.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var dm = discord.Seed.DMChannel(alice);
        var channelId = direct ? dm.Id : general.Id;
        using var client = await StartAsync(discord);
        var added = new ConcurrentQueue<MessagePollVoteEventArgs>();
        var removed = new ConcurrentQueue<MessagePollVoteEventArgs>();
        client.MessagePollVoteAdd += args =>
        {
            added.Enqueue(args);
            return default;
        };
        client.MessagePollVoteRemove += args =>
        {
            removed.Enqueue(args);
            return default;
        };
        var sent = await client.Rest.SendMessageAsync(channelId, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);

        var adds = await FramesOfAsync(discord, () =>
        {
            if (direct)
            {
                dm.Vote(sent.Id, 1, alice);
                dm.Vote(sent.Id, 2, alice);
            }
            else
            {
                general.Vote(sent.Id, 1, alice);
                general.Vote(sent.Id, 2, alice);
            }
        });
        var removes = await FramesOfAsync(discord, () =>
        {
            if (direct)
            {
                dm.RemoveVote(sent.Id, 2, alice);
            }
            else
            {
                general.RemoveVote(sent.Id, 2, alice);
            }
        });

        // Hypothesis, UR-233: a vote brings no MESSAGE_UPDATE.
        Assert.Equal(["MESSAGE_POLL_VOTE_ADD", "MESSAGE_POLL_VOTE_ADD"], adds.Select(static frame => frame.EventName));
        Assert.Equal("MESSAGE_POLL_VOTE_REMOVE", Assert.Single(removes).EventName);
        ulong? guildId = direct ? null : guild.Id;
        foreach (var (frame, answerId) in adds.Zip([1, 2]).Append((removes[0], 2)))
        {
            var data = frame.Data!.Value;
            Assert.Equal(
                direct
                    ? ["answer_id", "channel_id", "message_id", "user_id"]
                    : ["answer_id", "channel_id", "guild_id", "message_id", "user_id"],
                data.EnumerateObject().Select(static property => property.Name).Order(StringComparer.Ordinal)
            );
            Assert.Equal(ThreadShape.Id(alice), data.GetProperty("user_id").GetString());
            Assert.Equal(ThreadShape.Id(channelId), data.GetProperty("channel_id").GetString());
            Assert.Equal(ThreadShape.Id(sent.Id), data.GetProperty("message_id").GetString());
            Assert.Equal(JsonValueKind.Number, data.GetProperty("answer_id").ValueKind);
            Assert.Equal(answerId, data.GetProperty("answer_id").GetInt32());
            if (!direct)
            {
                Assert.Equal(ThreadShape.Id(guild.Id), data.GetProperty("guild_id").GetString());
            }
        }

        Assert.Equal(
            [(alice, channelId, sent.Id, guildId, 1), (alice, channelId, sent.Id, guildId, 2)],
            added.Select(args => (args.UserId, args.ChannelId, args.MessageId, args.GuildId, args.AnswerId))
        );
        var gone = Assert.Single(removed);
        Assert.Equal((alice, channelId, sent.Id, guildId, 2), (gone.UserId, gone.ChannelId, gone.MessageId, gone.GuildId, gone.AnswerId));
    }

    [Fact]
    [Parity("MESSAGE_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task EndMessagePoll_SendsTheEndedPollThenItsResultMessage()
    {
        // poll.mdx, « End Poll »: « Fires a Message Update ». message.mdx, « Poll result messages ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var sent = await client.Rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        general.Vote(sent.Id, 1, alice);
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };

        var frames = await FramesOfAsync(discord, () => client.Rest.EndMessagePollAsync(general.Id, sent.Id, cancellationToken: Ct));

        // Hypothesis, UR-233: one update of the poll, then the creation of the result.
        Assert.Equal(["MESSAGE_UPDATE", "MESSAGE_CREATE"], frames.Select(static frame => frame.EventName));
        var update = frames[0].Data!.Value;
        Assert.True(update.GetProperty("poll").GetProperty("results").GetProperty("is_finalized").GetBoolean());
        var create = frames[1].Data!.Value;
        Assert.Equal(46, create.GetProperty("type").GetInt32());
        Assert.Equal("poll_result", create.GetProperty("embeds")[0].GetProperty("type").GetString());
        Assert.Equal(ThreadShape.Id(guild.Id), create.GetProperty("message_reference").GetProperty("guild_id").GetString());
        AssertMessageObject(update);
        AssertMessageObject(create);

        // The creation of the poll itself may reach the handler too.
        var result = Assert.Single(created, static message => message.Type == MessageType.PollResult);
        Assert.Equal(sent.Id, result.MessageReference!.MessageId);
        Assert.Equal(EmbedType.PollResult, Assert.Single(result.Embeds).Type);
    }

    // gateway-events.mdx, « Message Create Extra Fields »: guild_id, member and the member of each mention are Gateway-only.
    private static void AssertMessageObject(JsonElement data)
    {
        var message = JsonObject.Create(data)!;
        message.Remove("guild_id");
        message.Remove("member");
        foreach (var mention in message["mentions"]!.AsArray())
        {
            mention!.AsObject().Remove("member");
        }

        using var document = JsonDocument.Parse(message.ToJsonString());
        ThreadShape.Conforms(document.RootElement, "MessageResponse");
    }
}
