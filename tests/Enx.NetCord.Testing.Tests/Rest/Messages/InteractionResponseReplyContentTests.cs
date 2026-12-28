using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.InteractionReplyTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// M3-04C: an application without <c>MESSAGE_CONTENT</c> never reads a reply to one of its interaction responses through the ping
/// (<c>you-might-not-need-a-privileged-intent.mdx</c>, « Replies to your app's messages »), whatever becomes of the response. The REST side;
/// the fact kept by the state is in <c>State/InteractionResponseReplyStateTests</c>, and what a session receives is in
/// <c>Gateway/MessageContentTests</c>.
/// </summary>
public sealed class InteractionResponseReplyContentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDiscord WithoutContentIntent() =>
        FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages")]
    public async Task GetMessage_RepliedToResponseDeleted_StaysHidden(bool toFollowup)
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, followup) = await RespondAsync(discord, general.Id, alice);
        var target = toFollowup ? followup : response;
        var reply = general.Message("thanks", alice, options: new() { ReplyTo = target });
        using var rest = discord.CreateRestClient();

        var before = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);
        await rest.DeleteMessageAsync(general.Id, target, cancellationToken: Ct);
        var after = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);
        var listed = Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct), message => message.Id == reply);

        Assert.NotNull(before.ReferencedMessage);
        Assert.Null(after.ReferencedMessage);
        Assert.All(new[] { before, after, listed }, message => Assert.Equal(string.Empty, message.Content));
        Assert.Equal("thanks", discord.State.FindMessage(general.Id, reply)!.Content);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_ComponentsV2ReplyToAResponse_ReadableOnlyWhenATextDisplayNamesTheBot()
    {
        // The text of a Components V2 message is that of its text displays.
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, _) = await RespondAsync(discord, general.Id, alice);
        // Neither the seed nor a route lets a third party send components: the state operation writes such a reply.
        ulong Reply(string text)
        {
            using var components = JsonDocument.Parse($$"""[{"type":10,"id":1,"content":"{{text}}"}]""");
            var input = new CreateMessageInput(
                general.Id,
                alice,
                string.Empty,
                Flags: (int)MessageFlags.IsComponentsV2,
                Reference: new MessageReferenceInput(response, null, true),
                Components: components.RootElement.Clone()
            );
            return discord.State.CreateMessage(StateCaller.Fixture, input).ValueOrThrow().Id;
        }

        var silent = Reply("thanks");
        var naming = Reply($"thanks <@{discord.ApplicationId}>");
        using var rest = discord.CreateRestClient();

        Assert.Empty((await rest.GetMessageAsync(general.Id, silent, cancellationToken: Ct)).Components);
        Assert.Single((await rest.GetMessageAsync(general.Id, naming, cancellationToken: Ct)).Components);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_RepliedToOrdinaryMessageDeleted_StaysReadable()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var mine = general.Message("question", discord.ApplicationId);
        var reply = general.Message("thanks", guild.Member("alice"), options: new() { ReplyTo = mine });
        using var rest = discord.CreateRestClient();

        await rest.DeleteMessageAsync(general.Id, mine, cancellationToken: Ct);

        Assert.Equal("thanks", (await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_ReplyToAReplyToAResponse_HidesTheReferencedMessage()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, _) = await RespondAsync(discord, general.Id, alice);
        var reply = general.Message("thanks", alice, options: new() { ReplyTo = response });
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "welcome", MessageReference = MessageReferenceProperties.Reply(reply) },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        foreach (var message in new[] { sent, read })
        {
            Assert.Equal("welcome", message.Content);
            Assert.Equal((reply, string.Empty), (message.ReferencedMessage!.Id, message.ReferencedMessage.Content));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("160014")]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardOfAReplyToAResponse_Returns160014(bool responseDeleted)
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, _) = await RespondAsync(discord, general.Id, alice);
        var reply = general.Message("thanks", alice, options: new() { ReplyTo = response });
        using var rest = discord.CreateRestClient();
        if (responseDeleted)
        {
            await rest.DeleteMessageAsync(general.Id, response, cancellationToken: Ct);
        }

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, reply) },
                cancellationToken: Ct
            )
        );

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Equal(160014, (int)exception.Error!.Code);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    public async Task GetResponseAsync_MessageCommandOnAReplyToAResponse_KeepsTheTargetReadable()
    {
        // The exception of the target of a message command goes before the exclusion of the replies to a response.
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, _) = await RespondAsync(discord, general.Id, alice);
        var reply = general.Message("thanks", alice, options: new() { ReplyTo = response });

        RestMessage? read = null;
        await discord
            .Interactions.MessageCommand("Bookmark", alice, reply)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct);
                    read = await i.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal((reply, "thanks"), (read!.ReferencedMessage!.Id, read.ReferencedMessage.Content));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_ReplyToAResponse_WritesTheFieldsOfAnyReply()
    {
        // The fact stays in the state: nothing on the wire tells the two replies apart.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, _) = await RespondAsync(discord, general.Id, alice);
        var toResponse = general.Message("thanks", alice, options: new() { ReplyTo = response });
        var question = general.Message("question", discord.ApplicationId);
        var toOrdinary = general.Message("thanks", alice, options: new() { ReplyTo = question });
        using var rest = discord.CreateRestClient();

        Assert.Equal(await FieldsAsync(toOrdinary), await FieldsAsync(toResponse));

        async Task<string[]> FieldsAsync(ulong id)
        {
            using var stream = await rest.SendRequestAsync(HttpMethod.Get, $"/channels/{general.Id}/messages/{id}", cancellationToken: Ct);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: Ct);
            return [.. document.RootElement.EnumerateObject().Select(property => property.Name)];
        }
    }
}
