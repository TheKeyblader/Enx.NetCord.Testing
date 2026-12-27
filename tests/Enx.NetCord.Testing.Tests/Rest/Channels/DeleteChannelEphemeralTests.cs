using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// <c>DELETE /channels/{channel_id}</c> when interactions answered in the channel (M2-16, ADR 0007, amendment 07B, § 3): an ephemeral
/// response leaves with its channel like any message, and the state no longer reads it.
/// </summary>
public sealed class DeleteChannelEphemeralTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("rule:ephemeral")]
    public async Task DeleteChannelAsync_ChannelWithAnEphemeralResponse_PurgesTheResponseAndKeepsTheInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var ticket = guild.TextChannel("ticket-42");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var closing = await discord
            .Interactions.SlashCommand("close", alice, ticket.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "Closing...", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        Assert.True(closing.Callback!.IsEphemeral);
        var responseId = closing.Response!.Id;

        // Before: unknown to the channel routes (10008). After: the channel itself is gone (10003), and the state no longer reads the message.
        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(ticket.Id, responseId, cancellationToken: Ct));
        AssertError(hidden, HttpStatusCode.NotFound, 10008);

        await rest.DeleteChannelAsync(ticket.Id, cancellationToken: Ct);

        var gone = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(ticket.Id, responseId, cancellationToken: Ct));
        AssertError(gone, HttpStatusCode.NotFound, 10003);
        var after = discord.State.GetInteractionOutcome(closing.InteractionId)!;
        Assert.Null(after.Response);
        Assert.NotNull(after.Callback);
        Assert.Equal(ticket.Id, after.Interaction.ChannelId);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("rule:ephemeral")]
    public async Task DeleteChannelAsync_ChannelWithAPublicResponse_PurgesItToo()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var ticket = guild.TextChannel("ticket-42");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var answered = await discord
            .Interactions.SlashCommand("close", alice, ticket.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message("Closing..."), cancellationToken: Ct),
                cancellationToken: Ct
            );
        Assert.NotNull(answered.Response);

        await rest.DeleteChannelAsync(ticket.Id, cancellationToken: Ct);

        Assert.Null(discord.State.GetInteractionOutcome(answered.InteractionId)!.Response);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("rule:ephemeral")]
    public async Task DeleteChannelAsync_DirectMessageWithAnEphemeralResponse_OnlyClosesItAndKeepsTheResponse()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();
        var answered = await discord
            .Interactions.SlashCommand("ping", alice, dm.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        await rest.DeleteChannelAsync(dm.Id, cancellationToken: Ct);

        Assert.NotNull(discord.State.GetInteractionOutcome(answered.InteractionId)!.Response);
        Assert.Equal(dm.Id, (await rest.GetChannelAsync(dm.Id, cancellationToken: Ct)).Id);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    public async Task GroupDMChannelDeleteUserAsync_TheBot_PurgesTheGroupMessages()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        var message = group.Message("hello", alice);
        using var rest = discord.CreateRestClient();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, discord.ApplicationId, cancellationToken: Ct);

        Assert.Null(discord.State.FindChannel(group.Id));
        Assert.Null(discord.State.FindMessage(group.Id, message));
    }
}
