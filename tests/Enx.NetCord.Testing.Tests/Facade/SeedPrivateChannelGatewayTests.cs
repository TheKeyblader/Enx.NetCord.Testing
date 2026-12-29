using System.Collections.Concurrent;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// What a connected bot receives of a private channel it is not part of: nothing (M2-13G, amendment 14B of ADR 0014, § 2; hypothesis,
/// UR-139). The same gestures in a group DM of the bot are the witness.
/// </summary>
public sealed class SeedPrivateChannelGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // GUILDS and every DM intent, so that only the filter explains a silence.
    private const GatewayIntents Intents =
        GatewayIntents.Guilds
        | GatewayIntents.DirectMessages
        | GatewayIntents.DirectMessageReactions
        | GatewayIntents.DirectMessageTyping
        | GatewayIntents.DirectMessagePolls;

    private static async Task<(GatewayClient Client, ConcurrentQueue<string> Events)> ConnectAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = Intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var events = new ConcurrentQueue<string>();
        client.GuildChannelCreate += _ => Record("CHANNEL_CREATE");
        client.MessageCreate += _ => Record("MESSAGE_CREATE");
        client.MessageReactionAdd += _ => Record("MESSAGE_REACTION_ADD");
        client.ChannelPinsUpdate += _ => Record("CHANNEL_PINS_UPDATE");
        client.MessageUpdate += _ => Record("MESSAGE_UPDATE");
        client.MessagePollVoteAdd += _ => Record("MESSAGE_POLL_VOTE_ADD");
        client.MessagePollVoteRemove += _ => Record("MESSAGE_POLL_VOTE_REMOVE");
        return (client, events);

        ValueTask Record(string name)
        {
            events.Enqueue(name);
            return default;
        }
    }

    private static void VoteAndRemove(SeededDMChannel channel, ulong author, ulong voter)
    {
        var poll = channel.Message("", author, options: new() { Poll = new(new() { Text = "Q" }, [new(new() { Text = "A" })]) });
        channel.Vote(poll, 1, voter);
        channel.RemoveVote(poll, 1, voter);
    }

    [Theory]
    [Parity("membership-filter")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParticipantGestures_InAChannelWithoutTheBot_AreNotDispatched(bool group)
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;
        var before = client.SequenceNumber;

        var channel = group ? discord.Seed.GroupDMChannel([alice, bob], withBot: false) : discord.Seed.DMChannelBetween(alice, bob);
        var hello = channel.Message("hello", alice);
        channel.Reaction(hello, "👍", bob);
        channel.Pin(hello, bob);
        VoteAndRemove(channel, alice, bob);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("CHANNEL_CREATE"), Parity("MESSAGE_CREATE"), Parity("MESSAGE_REACTION_ADD"), Parity("CHANNEL_PINS_UPDATE")]
    [Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE")]
    public async Task TheSameGestures_InAGroupDmOfTheBot_AreDispatched()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;

        var channel = discord.Seed.GroupDMChannel([alice, bob]);
        var hello = channel.Message("hello", alice);
        channel.Reaction(hello, "👍", bob);
        channel.Pin(hello, bob);
        VoteAndRemove(channel, alice, bob);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Contains("MESSAGE_POLL_VOTE_ADD", events);
        Assert.Contains("MESSAGE_POLL_VOTE_REMOVE", events);
        Assert.Contains("CHANNEL_CREATE", events);
        Assert.Contains("MESSAGE_CREATE", events);
        Assert.Contains("MESSAGE_REACTION_ADD", events);
        Assert.Contains("CHANNEL_PINS_UPDATE", events);
    }
}
