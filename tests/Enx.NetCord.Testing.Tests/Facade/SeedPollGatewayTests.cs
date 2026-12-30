using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>What a connected bot receives when the seed plays a vote or the end of a poll (M4-REST-06A, ADR 0021, § 4 and § 5).</summary>
public sealed class SeedPollGatewayTests
{
    private const GatewayIntents Intents =
        GatewayIntents.Guilds
        | GatewayIntents.MessageContent
        | GatewayIntents.GuildMessages
        | GatewayIntents.GuildMessagePolls
        | GatewayIntents.DirectMessages;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SeededMessageOptions WithPoll() =>
        new()
        {
            Poll = new MessagePollProperties(
                new MessagePollMediaProperties { Text = "Q" },
                [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" })]
            ),
        };

    [Fact]
    [Parity("MESSAGE_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task EndPoll_InAGuildChannel_DispatchesTheEndedPollThenTheResultMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var poll = general.Message(string.Empty, alice, options: WithPoll());
        using var client = discord.CreateGatewayClient(new() { Intents = Intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var messages = new List<Message>();
        client.MessageUpdate += Record;
        client.MessageCreate += Record;

        general.Vote(poll, 1, alice);
        general.EndPoll(poll);
        await discord.Gateway.FlushAsync(Ct);

        // The vote is no edit of the message: only the end is announced.
        Assert.Equal(2, messages.Count);
        Assert.Equal(poll, messages[0].Id);
        Assert.True(messages[0].Poll!.Results!.IsFinalized);
        Assert.Equal(MessageType.PollResult, messages[1].Type);
        Assert.Equal(EmbedType.PollResult, Assert.Single(messages[1].Embeds).Type);
        Assert.Empty(discord.Recorded.Requests);

        ValueTask Record(Message message)
        {
            messages.Add(message);
            return default;
        }
    }

    [Fact]
    [Parity("MESSAGE_CREATE")]
    public async Task EndPoll_GuildWithoutTheBot_DispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var poll = general.Message(string.Empty, alice, options: WithPoll());
        using var client = discord.CreateGatewayClient(new() { Intents = Intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;

        general.Vote(poll, 1, alice);
        general.EndPoll(poll);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, discord.Recorded.GatewayFrames.Count);
    }
}
