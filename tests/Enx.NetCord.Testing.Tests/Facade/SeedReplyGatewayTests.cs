using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>What a connected bot receives when the seed sends the reply of another user (M1-06E, amendment 04M of ADR 0004).</summary>
public sealed class SeedReplyGatewayTests
{
    private const GatewayIntents Without = GatewayIntents.Guilds | GatewayIntents.GuildMessages;
    private const GatewayIntents With = Without | GatewayIntents.MessageContent;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(GatewayClient Client, ConcurrentQueue<Message> Created)> ConnectAsync(
        FakeDiscord discord,
        GatewayIntents intents
    )
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return (client, created);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("MESSAGE_CREATE")]
    public async Task Message_Reply_DispatchesMessageCreateWithItsTargetAndTheMentionedMember(bool ping)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice", options: new() { Nickname = "Al" });
        var bob = guild.Member("bob");
        var question = general.Message("question", alice);
        var (client, created) = await ConnectAsync(discord, With);
        using var disposable = client;

        var reply = general.Message("answer", bob, options: new() { ReplyTo = question, MentionRepliedUser = ping });
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal((reply, MessageType.Reply), (message.Id, message.Type));
        Assert.Equal(question, message.MessageReference!.MessageId);
        Assert.Equal((question, "question"), (message.ReferencedMessage!.Id, message.ReferencedMessage.Content));
        if (ping)
        {
            var mentioned = Assert.IsType<GuildUser>(Assert.Single(message.MentionedUsers));
            Assert.Equal((alice, "Al"), (mentioned.Id, mentioned.Nickname));
        }
        else
        {
            Assert.Empty(message.MentionedUsers);
        }

        Assert.Empty(discord.Recorded.Requests);
    }

    // Hypothesis (UR-161): the MESSAGE_UPDATE of an edit still names the replied-to author once their message is gone, so that a bot without
    // MESSAGE_CONTENT, pinged by the reply, still reads it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("MESSAGE_UPDATE")]
    [Parity("message-content")]
    public async Task EditMessage_ReplyWhoseTargetWasDeleted_DispatchesMessageUpdateWithThePingOfTheReply(bool ping)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var question = general.Message("question", discord.ApplicationId);
        var reply = general.Message("answer", guild.Member("alice"), options: new() { ReplyTo = question, MentionRepliedUser = ping });
        general.DeleteMessage(question);
        var (client, _) = await ConnectAsync(discord, Without);
        using var disposable = client;
        var updated = new ConcurrentQueue<Message>();
        client.MessageUpdate += message =>
        {
            updated.Enqueue(message);
            return default;
        };

        general.EditMessage(reply, "edited");
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(updated);
        ulong[] expected = ping ? [discord.ApplicationId] : [];
        Assert.Equal(expected, message.MentionedUsers.Select(user => user.Id));
        Assert.Equal(ping ? "edited" : string.Empty, message.Content);
        Assert.Equal((MessageType.Reply, question), (message.Type, message.MessageReference!.MessageId));
        Assert.Null(message.ReferencedMessage);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, true)]
    [Parity("MESSAGE_CREATE")]
    [Parity("message-content")]
    public async Task Message_ReplyToAnInteractionResponseOrFollowup_IsReadableByContentIntentOrByNameOnly(
        bool contentIntent,
        bool toFollowup,
        bool named,
        bool readable
    )
    {
        // you-might-not-need-a-privileged-intent.mdx: the ping of a reply to a slash command response does not give its content (UR-128).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        ulong followup = 0;
        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    followup = (await i.SendFollowupMessageAsync("more", cancellationToken: Ct)).Id;
                },
                cancellationToken: Ct
            );
        var (client, created) = await ConnectAsync(discord, contentIntent ? With : Without);
        using var disposable = client;
        var content = named ? $"named <@{discord.ApplicationId}>" : "plain";

        general.Message(content, alice, options: new() { ReplyTo = toFollowup ? followup : result.Response!.Id });
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal(readable ? content : string.Empty, message.Content);
        Assert.Contains(message.MentionedUsers, user => user.Id == discord.ApplicationId);
    }
}
