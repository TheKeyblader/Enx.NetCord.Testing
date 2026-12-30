using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The bot writes to a user who does not accept its direct messages (amendment 04S of ADR 0004): the DM opens, the send is refused with 403
/// and <c>50007</c>. The place and the status of the refusal, its rank among the others and what stays allowed are hypotheses (UR-230).
/// </summary>
public sealed class DirectMessageRefusalTests
{
    private const string SendRoute = "POST /channels/{channel_id}/messages";

    [Fact]
    [Parity(SendRoute)]
    [Parity("POST /users/@me/channels")]
    [Parity("50007")]
    public async Task SendMessageAsync_ToAUserWhoRefusesDirectMessages_Returns403_50007AndWritesNothing()
    {
        var ids = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var alice = discord.Seed.Guild("Test").Member("alice");
        discord.Seed.SetAcceptsDirectMessages(alice, false);
        using var rest = discord.CreateRestClient();

        var dm = await rest.GetDMChannelAsync(alice, cancellationToken: Ct);
        var allocated = ids.Calls;
        var refused = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(dm.Id, "welcome", cancellationToken: Ct));

        AssertError(refused, HttpStatusCode.Forbidden, 50007);
        Assert.Equal("Cannot send messages to this user", refused.Error!.Message);
        Assert.Equal(allocated, ids.Calls);
        Assert.Empty(await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct));
        discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{dm.Id}/messages");
    }

    [Fact]
    [Parity(SendRoute)]
    [Parity("50007")]
    public async Task SendMessageAsync_ReplyForwardAndNonceDuplicateToAUserWhoRefuses_AreRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var source = general.Message("news", alice);
        var dm = discord.Seed.DMChannel(alice);
        var hello = dm.Message("hello", alice);
        using var rest = discord.CreateRestClient();
        await rest.SendMessageAsync(dm.Id, Nonced("first"), cancellationToken: Ct);
        discord.Seed.SetAcceptsDirectMessages(alice, false);

        MessageProperties[] sends =
        [
            new() { Content = "reply", MessageReference = MessageReferenceProperties.Reply(hello) },
            new() { MessageReference = MessageReferenceProperties.Forward(general.Id, source) },
            // The refusal comes before the enforced nonce (the earlier message is not given back) and before the reference.
            Nonced("first"),
            new() { Content = "reply", MessageReference = MessageReferenceProperties.Reply(999) },
        ];
        foreach (var send in sends)
        {
            var refused = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(dm.Id, send, cancellationToken: Ct));
            AssertError(refused, HttpStatusCode.Forbidden, 50007);
        }

        Assert.Equal(2, (await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct)).Count);

        static MessageProperties Nonced(string content) =>
            new()
            {
                Content = content,
                Nonce = new NonceProperties("n") { Unique = true },
            };
    }

    [Fact]
    [Parity(SendRoute)]
    [Parity("50035")]
    [Parity("50006")]
    public async Task SendMessageAsync_InvalidBodyToAUserWhoRefuses_IsJudgedBeforeTheRefusal()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        discord.Seed.SetAcceptsDirectMessages(alice, false);
        using var rest = discord.CreateRestClient();

        var tooLong = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(dm.Id, new string('a', 2001), cancellationToken: Ct)
        );
        var empty = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(dm.Id, new MessageProperties(), cancellationToken: Ct)
        );

        AssertError(tooLong, HttpStatusCode.BadRequest, 50035);
        AssertError(empty, HttpStatusCode.BadRequest, 50006);
    }

    [Fact]
    [Parity(SendRoute)]
    public async Task SendMessageAsync_UserWhoRefuses_LeavesTheOtherWritesInTheDm()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var hello = dm.Message("hello", alice);
        using var rest = discord.CreateRestClient();
        var mine = await rest.SendMessageAsync(dm.Id, "mine", cancellationToken: Ct);
        discord.Seed.SetAcceptsDirectMessages(alice, false);

        var edited = await rest.ModifyMessageAsync(dm.Id, mine.Id, m => m.Content = "edited", cancellationToken: Ct);
        await rest.AddMessageReactionAsync(dm.Id, hello, "👍", cancellationToken: Ct);
        await rest.PinMessageAsync(dm.Id, hello, cancellationToken: Ct);
        await rest.TriggerTypingAsync(dm.Id, cancellationToken: Ct);
        Assert.Equal("hello", (await rest.GetMessageAsync(dm.Id, hello, cancellationToken: Ct)).Content);
        await rest.DeleteMessageAsync(dm.Id, mine.Id, cancellationToken: Ct);

        Assert.Equal("edited", edited.Content);
        Assert.Equal(dm.Id, (await rest.GetDMChannelAsync(alice, cancellationToken: Ct)).Id);
    }

    [Fact]
    [Parity(SendRoute)]
    public async Task SendMessageAsync_AfterTheUserAcceptsAgain_GoesThroughTheSameChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.DirectMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        using var rest = discord.CreateRestClient();
        discord.Seed.SetAcceptsDirectMessages(alice, false);
        var dm = await rest.GetDMChannelAsync(alice, cancellationToken: Ct);

        await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(dm.Id, "welcome", cancellationToken: Ct));
        await discord.Gateway.FlushAsync(Ct);
        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("MESSAGE_CREATE");

        // The setting is the user's: another one is not concerned.
        await rest.SendMessageAsync((await rest.GetDMChannelAsync(bob, cancellationToken: Ct)).Id, "welcome", cancellationToken: Ct);
        discord.Seed.SetAcceptsDirectMessages(alice, true);
        var sent = await rest.SendMessageAsync(dm.Id, "welcome", cancellationToken: Ct);

        Assert.Equal(sent.Id, Assert.Single(await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct)).Id);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(2, discord.Recorded.GatewayFrames.Count(frame => frame.EventName == "MESSAGE_CREATE"));
    }
}
