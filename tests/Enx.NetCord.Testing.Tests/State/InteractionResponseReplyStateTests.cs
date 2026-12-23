using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using MessageSnapshot = Enx.NetCord.Testing.State.MessageSnapshot;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// M3-04C: the state remembers that a message replies to an interaction response (<see cref="MessageSnapshot.RepliesToInteractionResponse"/>),
/// whatever becomes of the response. What REST shows of it is in <c>Rest/Messages/InteractionResponseReplyContentTests</c>.
/// </summary>
public sealed class InteractionResponseReplyStateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The bot answers a slash command, publicly or not, then sends a public followup.</summary>
    internal static async Task<(ulong Response, ulong Followup)> RespondAsync(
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

    /// <summary>A third party replies with the ping, through the operation: it also takes <c>fail_if_not_exists: false</c>.</summary>
    private static MessageSnapshot Reply(FakeDiscord discord, ulong channelId, ulong userId, ulong target, bool failIfNotExists = true)
        => discord.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(
            channelId, userId, "thanks", Reference: new MessageReferenceInput(target, null, failIfNotExists))).ValueOrThrow();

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
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers });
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
