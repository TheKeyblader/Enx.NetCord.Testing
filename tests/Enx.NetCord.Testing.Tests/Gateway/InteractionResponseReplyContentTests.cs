using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using MessageSnapshot = Enx.NetCord.Testing.State.MessageSnapshot;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-04C: the state remembers that a message replies to an interaction response (<see cref="MessageSnapshot.RepliesToInteractionResponse"/>),
/// so that an application without <c>MESSAGE_CONTENT</c> never reads it through the ping
/// (<c>you-might-not-need-a-privileged-intent.mdx</c>, « Replies to your app's messages »), whatever becomes of the response. The REST side
/// and the fact itself; what a session receives is in <see cref="MessageContentTests"/>.
/// </summary>
public sealed class InteractionResponseReplyContentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDiscord WithoutContentIntent()
        => FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers });

    /// <summary>The bot answers a slash command, publicly or not, then sends a public followup.</summary>
    private static async Task<(ulong Response, ulong Followup)> RespondAsync(
        FakeDiscord discord, ulong channelId, ulong userId, MessageFlags flags = default)
    {
        ulong followup = 0;
        var result = await discord.Interactions.SlashCommand("ping", userId, channelId).ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(
                    InteractionCallback.Message(new InteractionMessageProperties { Content = "pong", Flags = flags }), cancellationToken: Ct);
                followup = (await i.SendFollowupMessageAsync("more", cancellationToken: Ct)).Id;
            },
            cancellationToken: Ct);
        return (result.Response!.Id, followup);
    }

    /// <summary>A third party replies with the ping.</summary>
    private static MessageSnapshot Reply(FakeDiscord discord, ulong channelId, ulong userId, ulong target, bool failIfNotExists = true)
        => discord.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(
            channelId, userId, "thanks", Reference: new MessageReferenceInput(target, null, failIfNotExists))).ValueOrThrow();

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
        var reply = Reply(discord, general.Id, alice, target).Id;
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
    public async Task GetMessage_RepliedToOrdinaryMessageDeleted_StaysReadable()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var mine = general.Message("question", discord.ApplicationId);
        var reply = Reply(discord, general.Id, guild.Member("alice"), mine).Id;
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
        var reply = Reply(discord, general.Id, alice, response).Id;
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "welcome", MessageReference = MessageReferenceProperties.Reply(reply) },
            cancellationToken: Ct);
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
        var reply = Reply(discord, general.Id, alice, response).Id;
        using var rest = discord.CreateRestClient();
        if (responseDeleted)
        {
            await rest.DeleteMessageAsync(general.Id, response, cancellationToken: Ct);
        }

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(
            general.Id, new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, reply) }, cancellationToken: Ct));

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
        var reply = Reply(discord, general.Id, alice, response).Id;

        RestMessage? read = null;
        await discord.Interactions.MessageCommand("Bookmark", alice, reply).ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct);
                read = await i.GetResponseAsync(cancellationToken: Ct);
            },
            cancellationToken: Ct);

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
        var toResponse = Reply(discord, general.Id, alice, response).Id;
        var toOrdinary = Reply(discord, general.Id, alice, general.Message("question", discord.ApplicationId)).Id;
        using var rest = discord.CreateRestClient();

        Assert.Equal(await FieldsAsync(toOrdinary), await FieldsAsync(toResponse));

        async Task<string[]> FieldsAsync(ulong id)
        {
            using var stream = await rest.SendRequestAsync(HttpMethod.Get, $"/channels/{general.Id}/messages/{id}", cancellationToken: Ct);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: Ct);
            return [.. document.RootElement.EnumerateObject().Select(property => property.Name)];
        }
    }

    [Fact]
    public async Task CreateMessage_ReplyToAResponse_RemembersItWhateverHappensNext()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, followup) = await RespondAsync(discord, general.Id, alice);

        var toResponse = Reply(discord, general.Id, alice, response);
        var toFollowup = Reply(discord, general.Id, alice, followup);
        var toReply = Reply(discord, general.Id, alice, toResponse.Id);
        var toOrdinary = Reply(discord, general.Id, alice, general.Message("question", discord.ApplicationId));
        var forward = discord.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(
            general.Id, alice, string.Empty, Reference: new MessageReferenceInput(response, general.Id, true, FakeDiscordState.ForwardReferenceType)))
            .ValueOrThrow();
        discord.State.DeleteMessage(StateCaller.Fixture, general.Id, response).ValueOrThrow();
        discord.State.EditMessage(StateCaller.Fixture, new EditMessageInput(general.Id, toResponse.Id, ChangeContent: true, Content: "edited"))
            .ValueOrThrow();

        Assert.True(toResponse.RepliesToInteractionResponse);
        Assert.True(toFollowup.RepliesToInteractionResponse);
        Assert.True(toReply.ReferencedMessage!.RepliesToInteractionResponse);
        Assert.True(discord.State.FindMessage(general.Id, toResponse.Id)!.RepliesToInteractionResponse);

        // A reply to such a reply, or to an ordinary message, and a forward of the response are not replies to a response.
        Assert.False(toReply.RepliesToInteractionResponse);
        Assert.False(toOrdinary.RepliesToInteractionResponse);
        Assert.False(forward.RepliesToInteractionResponse);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateMessage_ReplyToAResponseNotInTheChannel_IsNoReply(bool ephemeral)
    {
        // An ephemeral response is not a message of the channel, and a deleted one no longer is: there is nothing to reply to, so no ping either.
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (response, _) = await RespondAsync(discord, general.Id, alice, ephemeral ? MessageFlags.Ephemeral : default);
        if (!ephemeral)
        {
            discord.State.DeleteMessage(StateCaller.Fixture, general.Id, response).ValueOrThrow();
        }

        var refused = discord.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(
            general.Id, alice, "thanks", Reference: new MessageReferenceInput(response, null, true)));
        var sent = Reply(discord, general.Id, alice, response, failIfNotExists: false);
        using var rest = discord.CreateRestClient();

        Assert.Equal(StateFailureKind.UnknownMessageReference, refused.Failure.Kind);
        Assert.Null(sent.Reference);
        Assert.False(sent.RepliesToInteractionResponse);
        Assert.Equal(string.Empty, (await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct)).Content);
    }
}
