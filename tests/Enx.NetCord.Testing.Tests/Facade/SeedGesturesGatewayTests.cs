using System.Collections.Concurrent;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>What a connected bot receives when the seed plays the gesture of another user in a channel (M1-06C, amendment 04G of ADR 0004).</summary>
public sealed class SeedGesturesGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const GatewayIntents Intents =
        GatewayIntents.Guilds
        | GatewayIntents.MessageContent
        | GatewayIntents.GuildMessages
        | GatewayIntents.GuildMessageReactions
        | GatewayIntents.GuildMessageTyping
        | GatewayIntents.DirectMessages
        | GatewayIntents.DirectMessageReactions
        | GatewayIntents.DirectMessageTyping;

    private static async Task<(GatewayClient Client, ConcurrentQueue<string> Events)> ConnectAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = Intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var events = new ConcurrentQueue<string>();
        client.TypingStart += args => Record($"TYPING_START {args.GuildId} {args.ChannelId} {args.UserId} {args.User?.Username}");
        client.MessageUpdate += message => Record($"MESSAGE_UPDATE {message.GuildId} {message.ChannelId} {message.Id} {message.Content}");
        client.MessageDelete += args => Record($"MESSAGE_DELETE {args.GuildId} {args.ChannelId} {args.MessageId}");
        client.MessageReactionRemove += args =>
            Record(
                $"MESSAGE_REACTION_REMOVE {args.GuildId} {args.ChannelId} {args.MessageId} {args.UserId} {args.Emoji.Name} {args.Burst}"
            );
        return (client, events);

        ValueTask Record(string entry)
        {
            events.Enqueue(entry);
            return default;
        }
    }

    [Fact]
    [Parity("TYPING_START")]
    [Parity("MESSAGE_UPDATE")]
    [Parity("MESSAGE_DELETE")]
    [Parity("MESSAGE_REACTION_REMOVE")]
    public async Task Gestures_InAGuildChannel_AreDispatchedToTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("helo", alice);
        general.Reaction(message, "👍", alice);
        general.Reaction(message, "👍", alice, burst: true);
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;

        general.Typing(alice);
        general.EditMessage(message, "hello");
        general.RemoveReaction(message, "👍", alice);
        general.RemoveReaction(message, "👍", alice, burst: true);
        general.DeleteMessage(message);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [
                $"TYPING_START {guild.Id} {general.Id} {alice} alice",
                $"MESSAGE_UPDATE {guild.Id} {general.Id} {message} hello",
                $"MESSAGE_REACTION_REMOVE {guild.Id} {general.Id} {message} {alice} 👍 False",
                $"MESSAGE_REACTION_REMOVE {guild.Id} {general.Id} {message} {alice} 👍 True",
                $"MESSAGE_DELETE {guild.Id} {general.Id} {message}",
            ],
            events
        );
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("TYPING_START")]
    [Parity("MESSAGE_UPDATE")]
    [Parity("MESSAGE_DELETE")]
    [Parity("MESSAGE_REACTION_REMOVE")]
    public async Task Gestures_InADmOfTheBot_AreDispatchedWithNoGuild()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var message = dm.Message("helo", alice);
        dm.Reaction(message, "👍", alice);
        dm.Reaction(message, "👍", alice, burst: true);
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;

        dm.Typing(alice);
        dm.EditMessage(message, "hello");
        dm.RemoveReaction(message, "👍", alice);
        dm.RemoveReaction(message, "👍", alice, burst: true);
        dm.DeleteMessage(message);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [
                $"TYPING_START  {dm.Id} {alice} ",
                $"MESSAGE_UPDATE  {dm.Id} {message} hello",
                $"MESSAGE_REACTION_REMOVE  {dm.Id} {message} {alice} 👍 False",
                $"MESSAGE_REACTION_REMOVE  {dm.Id} {message} {alice} 👍 True",
                $"MESSAGE_DELETE  {dm.Id} {message}",
            ],
            events
        );
    }

    [Fact, Parity("membership-filter")]
    public async Task Gestures_InAGuildOrAChannelWithoutTheBot_AreNotDispatched()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var secret = guild.TextChannel("secret");
        var alice = guild.Member("alice");
        var bob = discord.Seed.User("bob");
        var between = discord.Seed.DMChannelBetween(alice, bob);
        var message = secret.Message("helo", alice);
        secret.Reaction(message, "👍", alice);
        var whisper = between.Message("helo", alice);
        between.Reaction(whisper, "👍", bob);
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;
        var before = client.SequenceNumber;

        secret.Typing(alice);
        secret.EditMessage(message, "hello");
        secret.RemoveReaction(message, "👍", alice);
        secret.DeleteMessage(message);
        between.Typing(bob);
        between.EditMessage(whisper, "hello");
        between.RemoveReaction(whisper, "👍", bob);
        between.DeleteMessage(whisper);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }
}
