using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The one removal of a channel from the state (M2-16, ADR 0007, amendment 07B, § 3): its messages leave from both dictionaries, public and
/// ephemeral, in the same commit; no fact is published for a message; the interactions stay.
/// </summary>
public sealed class ChannelRemovalStateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<InteractionResult> AnswerAsync(FakeDiscord discord, ulong user, ulong channel, bool ephemeral) =>
        discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = ephemeral ? "secret" : "hello",
                                Flags = ephemeral ? MessageFlags.Ephemeral : null,
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

    // Only GUILD_UPDATE before CHANNEL_DELETE is observed (UR-016). The places of the invite and voice facts are hypotheses (UR-088,
    // UR-144).
    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannel_AfkVoiceChannelWithAnInviteAndAMember_PublishesTheFactsInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var afk = guild.VoiceChannel("afk");
        var alice = guild.Member("alice");
        discord.State.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(guild.Id, AfkChannel: Change<ulong?>.To(afk.Id))).ValueOrThrow();
        discord.State.CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(afk.Id, alice)).ValueOrThrow();
        discord
            .State.JoinVoiceChannel(StateCaller.Fixture, afk.Id, alice, new VoiceSelfFlags(SelfMute: false, SelfDeaf: false))
            .ValueOrThrow();
        using var subscription = discord.State.SubscribeGateway();

        discord.State.DeleteChannel(StateCaller.Bot, afk.Id).ValueOrThrow();

        Assert.Equal(
            [typeof(InviteDeleted), typeof(GuildUpdated), typeof(ChannelDeleted), typeof(VoiceStateUpdated)],
            Drain(subscription).Select(change => change.GetType())
        );
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("rule:ephemeral")]
    public async Task DeleteChannel_PublicAndEphemeralResponses_BothLeaveWithTheChannelAndTheInteractionsStay()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var ticket = guild.TextChannel("ticket-42");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var secret = await AnswerAsync(discord, alice, ticket.Id, ephemeral: true);
        var shown = await AnswerAsync(discord, alice, ticket.Id, ephemeral: false);
        var elsewhere = await AnswerAsync(discord, alice, general.Id, ephemeral: true);
        Assert.NotNull(discord.State.GetInteractionOutcome(secret.InteractionId)!.Response);
        using var subscription = discord.State.SubscribeGateway();

        discord.State.DeleteChannel(StateCaller.Bot, ticket.Id).ValueOrThrow();

        foreach (var removed in new[] { secret, shown })
        {
            var after = discord.State.GetInteractionOutcome(removed.InteractionId)!;
            Assert.Null(after.Response);
            Assert.NotNull(after.Callback);
        }

        Assert.NotNull(discord.State.GetInteractionOutcome(elsewhere.InteractionId)!.Response);
        var deleted = Assert.IsType<ChannelDeleted>(Assert.Single(Drain(subscription)));
        Assert.Equal(ticket.Id, deleted.Channel.Id);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("rule:ephemeral")]
    public async Task DeleteChannel_CategoryWithAChildHoldingAnEphemeral_LeavesTheChildAndItsEphemeral()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        var child = lobby.TextChannel("general");
        var alice = guild.Member("alice");
        var secret = await AnswerAsync(discord, alice, child.Id, ephemeral: true);
        using var subscription = discord.State.SubscribeGateway();

        discord.State.DeleteChannel(StateCaller.Bot, lobby.Id).ValueOrThrow();

        Assert.NotNull(discord.State.GetInteractionOutcome(secret.InteractionId)!.Response);
        Assert.Equal([typeof(ChannelUpdated), typeof(ChannelDeleted)], Drain(subscription).Select(c => c.GetType()));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("rule:ephemeral")]
    public async Task DeleteChannel_DirectMessageIsOnlyClosed_PurgesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var secret = await AnswerAsync(discord, alice, dm.Id, ephemeral: true);
        var shown = await AnswerAsync(discord, alice, dm.Id, ephemeral: false);
        using var subscription = discord.State.SubscribeGateway();

        discord.State.DeleteChannel(StateCaller.Bot, dm.Id).ValueOrThrow();

        Assert.NotNull(discord.State.GetInteractionOutcome(secret.InteractionId)!.Response);
        Assert.NotNull(discord.State.GetInteractionOutcome(shown.InteractionId)!.Response);
        Assert.NotNull(discord.State.FindChannel(dm.Id));
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeaveGroupDm_ByEitherPath_RemovesItsMessagesWithOneChannelDeletedAndNoMessageFact(bool throughTheRecipientsRoute)
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        var first = group.Message("one", alice);
        var second = group.Message("two", discord.ApplicationId);
        using var subscription = discord.State.SubscribeGateway();

        if (throughTheRecipientsRoute)
        {
            discord.State.RemoveGroupDmRecipient(StateCaller.Bot, group.Id, discord.ApplicationId).ValueOrThrow();
        }
        else
        {
            discord.State.DeleteChannel(StateCaller.Bot, group.Id).ValueOrThrow();
        }

        Assert.Null(discord.State.FindChannel(group.Id));
        Assert.Null(discord.State.FindMessage(group.Id, first));
        Assert.Null(discord.State.FindMessage(group.Id, second));
        var changes = Drain(subscription);
        Assert.Equal(group.Id, Assert.IsType<ChannelDeleted>(Assert.Single(changes)).Channel.Id);
    }

    [Theory]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    [Parity("rule:ephemeral")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeaveGroupDm_ByEitherPath_LeavesTheEphemeralResponsesOfOtherChannelsAlone(bool throughTheRecipientsRoute)
    {
        // The purge of a group takes the ephemeral responses of that group only (those are covered by UserInstallInteractionTests): the ones of
        // the other channels where the bot answered stay.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var dm = discord.Seed.DMChannel(alice);
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        group.Message("bye", alice);
        var inGuild = await AnswerAsync(discord, alice, general.Id, ephemeral: true);
        var inDm = await AnswerAsync(discord, alice, dm.Id, ephemeral: true);

        if (throughTheRecipientsRoute)
        {
            discord.State.RemoveGroupDmRecipient(StateCaller.Bot, group.Id, discord.ApplicationId).ValueOrThrow();
        }
        else
        {
            discord.State.DeleteChannel(StateCaller.Bot, group.Id).ValueOrThrow();
        }

        Assert.Null(discord.State.FindChannel(group.Id));
        Assert.NotNull(discord.State.GetInteractionOutcome(inGuild.InteractionId)!.Response);
        Assert.NotNull(discord.State.GetInteractionOutcome(inDm.InteractionId)!.Response);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannel_ManyMessages_PublishesNoFactPerMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var busy = guild.TextChannel("busy");
        var alice = guild.Member("alice");
        var messages = Enumerable.Range(0, 5).Select(n => busy.Message($"m{n}", alice)).ToList();
        using var subscription = discord.State.SubscribeGateway();

        discord.State.DeleteChannel(StateCaller.Bot, busy.Id).ValueOrThrow();

        Assert.All(messages, id => Assert.Null(discord.State.FindMessage(busy.Id, id)));
        var changes = Drain(subscription);
        Assert.DoesNotContain(changes, c => c is MessageDeleted or MessagesBulkDeleted);
        Assert.IsType<ChannelDeleted>(Assert.Single(changes));
    }
}
