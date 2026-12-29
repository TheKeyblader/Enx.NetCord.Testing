using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// M1-REST-03D: a message with a <c>poll</c> or a forward (<c>message_snapshots</c>) is shown by every projection, the Gateway and the
/// interaction payloads included. The users a snapshot mentions are frozen in it, so no projection has to collect them.
/// </summary>
public sealed class ForwardAndPollProjectionTests
{
    private const GatewayIntents GuildMessages = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent;

    private static MessagePollProperties Poll() =>
        new(
            new MessagePollMediaProperties { Text = "Q" },
            [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" })]
        );

    [Fact, Parity("MESSAGE_CREATE"), Parity("MESSAGE_UPDATE")]
    public async Task ForwardOfAMessageThatMentionsAUser_MessageCreateThenUpdateReachTheGatewayClientWithTheSnapshot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        var alice = guild.Member("alice");
        var original = general.Message($"hello <@{alice}>", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var created = new ConcurrentQueue<Message>();
        var updated = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        client.MessageUpdate += message =>
        {
            updated.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var forward = await client.Rest.SendMessageAsync(
            archive.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );
        await client.Rest.ModifyMessageAsync(archive.Id, forward.Id, o => o.Content = "look", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        foreach (var message in new[] { Assert.Single(created), Assert.Single(updated) })
        {
            Assert.Equal(forward.Id, message.Id);
            Assert.Equal(MessageReferenceType.Forward, message.MessageReference!.Type);
            var snapshot = Assert.Single(message.MessageSnapshots).Message;
            Assert.Equal($"hello <@{alice}>", snapshot.Content);
            Assert.Equal(alice, Assert.Single(snapshot.MentionedUsers).Id);
        }
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("MESSAGE_UPDATE")]
    public async Task PollMessage_RawDispatches_CarryThePoll()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        var create = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");
        // The only update a poll message gets is its end: it is never modified.
        await rest.EndMessagePollAsync(general.Id, sent.Id, cancellationToken: Ct);
        var update = await ReceiveDispatchAsync(connection, "MESSAGE_UPDATE");

        foreach (var (d, ended) in new[] { (create, false), (update, true) })
        {
            var poll = d.GetProperty("poll");
            Assert.Equal("Q", poll.GetProperty("question").GetProperty("text").GetString());
            Assert.Equal(1, Assert.Single(poll.GetProperty("answers").EnumerateArray()).GetProperty("answer_id").GetInt32());
            Assert.Equal(ended, poll.GetProperty("results").GetProperty("is_finalized").GetBoolean());
        }
    }

    [Fact, Parity("MESSAGE_CREATE")]
    public async Task ForwardMessage_RawDispatch_HasSnapshotsAndTheReferenceOfTheForward()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var original = general.Message($"hi <@{alice}>", alice);
        using var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        Assert.Equal(1, d.GetProperty("message_reference").GetProperty("type").GetInt32());
        Assert.False(d.TryGetProperty("referenced_message", out _));
        var snapshot = Assert.Single(d.GetProperty("message_snapshots").EnumerateArray()).GetProperty("message");
        Assert.Equal(Id(alice), Assert.Single(snapshot.GetProperty("mentions").EnumerateArray()).GetProperty("id").GetString());
        Assert.False(snapshot.TryGetProperty("author", out _));
    }

    [Fact, Parity("MESSAGE_CREATE")]
    public async Task ReplyToAForwardOfAMentionedUser_MessageCreateCarriesTheForwardAsReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var original = general.Message($"hi <@{alice}>", alice);
        using var rest = discord.CreateRestClient();
        var forward = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "re", MessageReference = MessageReferenceProperties.Reply(forward.Id) },
            cancellationToken: Ct
        );
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        var referenced = d.GetProperty("referenced_message");
        Assert.Equal(Id(forward.Id), referenced.GetProperty("id").GetString());
        var snapshot = Assert.Single(referenced.GetProperty("message_snapshots").EnumerateArray()).GetProperty("message");
        Assert.Equal(Id(alice), Assert.Single(snapshot.GetProperty("mentions").EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    [Parity("interaction:2/message")]
    [Parity("field:resolved")]
    public async Task MessageCommand_TargetingAForwardOfAMentionedUser_ResolvesTheSnapshot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var original = general.Message($"hi <@{alice}>", alice);
        using var rest = discord.CreateRestClient();
        var forward = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );
        MessageCommandInteraction? received = null;

        await discord
            .Interactions.MessageCommand("Bookmark", alice, forward.Id)
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<MessageCommandInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var target = received!.Data.TargetMessage;
        Assert.Equal(forward.Id, target.Id);
        var snapshot = Assert.Single(target.MessageSnapshots).Message;
        Assert.Equal(alice, Assert.Single(snapshot.MentionedUsers).Id);
    }
}
