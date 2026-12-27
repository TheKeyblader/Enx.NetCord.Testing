using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Message commands (<c>MESSAGE</c>, M2-04, ADR 0007, § 1): the target message is named by <c>data.target_id</c>, resolved from the state as the
/// message routes return it, and its channel is the interaction's; NetCord reads it in <see cref="MessageCommandInteractionData.TargetMessage"/>.
/// </summary>
public sealed class MessageCommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static async Task<MessageCommandInteraction> ReceiveAsync(InteractionRequest request)
    {
        MessageCommandInteraction? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = Assert.IsType<MessageCommandInteraction>(i);
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );
        return received!;
    }

    [Fact]
    [Parity("interaction:2/message")]
    [Parity("field:resolved")]
    [Parity("field:target_id")]
    public async Task ExecuteAsync_GuildMessage_HandlerReceivesTheTargetMessageInItsChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var message = general.Message($"hello <@{alice}>", bob);

        var received = await ReceiveAsync(discord.Interactions.MessageCommand("Bookmark", alice, message));

        Assert.Equal("Bookmark", received.Data.Name);
        Assert.Equal(ApplicationCommandType.Message, received.Data.Type);
        Assert.Equal(general.Id, received.Channel.Id);
        Assert.Equal(guild.Id, received.GuildId);
        var target = received.Data.TargetMessage;
        Assert.Equal(message, target.Id);
        Assert.Equal(general.Id, target.ChannelId);
        Assert.Equal($"hello <@{alice}>", target.Content);
        Assert.Equal(bob, target.Author.Id);
        Assert.Equal(alice, Assert.Single(target.MentionedUsers).Id);
    }

    [Fact]
    [Parity("interaction:2/message")]
    [Parity("field:dm-context")]
    public async Task ExecuteAsync_DMMessage_UsesTheDMAsChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var message = dm.Message("note to self", alice);

        var received = await ReceiveAsync(discord.Interactions.MessageCommand("Bookmark", alice, message));

        Assert.Null(received.GuildId);
        Assert.Equal(dm.Id, received.Channel.Id);
        Assert.Equal("note to self", received.Data.TargetMessage.Content);
    }

    [Fact]
    [Parity("interaction:2/message")]
    [Parity("field:resolved")]
    [Parity("field:target_id")]
    public async Task Materialize_MessageCommand_WritesTheMessageAsTheRoutesReturnIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("some message", alice);
        using var rest = discord.CreateRestClient();

        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.MessageCommand("Challenge", alice, message),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);
        var data = document.RootElement.GetProperty("data");

        Assert.Equal(
            ["id", "name", "resolved", "target_id", "type"],
            data.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
        );
        Assert.Equal(3, data.GetProperty("type").GetInt32());
        Assert.Equal(Id(message), data.GetProperty("target_id").GetString());
        var resolved = data.GetProperty("resolved");
        Assert.Equal(["messages"], resolved.EnumerateObject().Select(p => p.Name));
        var resolvedMessage = resolved.GetProperty("messages").GetProperty(Id(message));

        // The same JSON object as GET /channels/{channel_id}/messages/{message_id}.
        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);
        Assert.Equal(read.Content, resolvedMessage.GetProperty("content").GetString());
        var request = Assert.Single(discord.Recorded.Requests);
        Assert.Equal(request.ResponseBody!.Value.GetRawText(), resolvedMessage.GetRawText());
    }

    [Fact]
    [Parity("interaction:2/message")]
    [Parity("callback:4")]
    public async Task ExecuteAsync_EphemeralResponse_IsAContextMenuCommandMessageOutOfTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("some message", alice);

        var result = await discord
            .Interactions.MessageCommand("Bookmark", alice, message)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "Saved.", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.True(result.Callback!.IsEphemeral);
        Assert.Equal(MessageType.ContextMenuCommand, result.Response!.Type);
        Assert.Equal("Saved.", result.Response.Content);
    }

    [Fact]
    [Parity("interaction:2/message")]
    public async Task ExecuteAsync_RegisteredMessageCommand_UsesItsIdAsDataId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("some message", alice);
        using var rest = discord.CreateRestClient();
        var registered = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new MessageCommandProperties("Bookmark"),
            cancellationToken: Ct
        );

        var received = await ReceiveAsync(discord.Interactions.MessageCommand("Bookmark", alice, message));

        Assert.Equal(registered.Id, received.Data.Id);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownMessage_ThrowsInvalidOperationExceptionAndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.MessageCommand("Bookmark", alice, 123456789).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("does not exist", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Drain(subscription));
    }

    // Refusing an ephemeral target is a hypothesis: to confirm (UR-086).
    [Fact]
    [Parity("interaction:2/message")]
    public async Task ExecuteAsync_EphemeralMessage_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "only you", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.MessageCommand("Bookmark", alice, first.Response!.Id)
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("ephemeral", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_InvokerNotMemberOfTheGuild_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var bob = guild.Member("bob");
        var message = general.Message("some message", bob);
        var stranger = discord.Seed.User("stranger");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.MessageCommand("Bookmark", stranger, message).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
    }

    [Fact]
    public async Task MessageCommand_ZeroMessage_ThrowsArgumentOutOfRangeException()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.MessageCommand("Bookmark", 1, 0));
    }
}
