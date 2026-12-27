using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary><c>DELETE /channels/{channel_id}</c> on a group DM: the bot leaves for good (ADR 0014, § 4 and § 5).</summary>
public sealed class DeleteGroupDmChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDm_ReturnsTheChannelAsItWasAndItIsGone()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob], "Raid");
        using var rest = discord.CreateRestClient();

        var left = Assert.IsType<GroupDMChannel>(await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct));

        Assert.Equal((group.Id, "Raid"), (left.Id, left.Name));
        Assert.Equal([alice, bob], left.Users.Keys);
        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(group.Id, cancellationToken: Ct));
        AssertError(exception, HttpStatusCode.NotFound, 10003);
        Assert.Null(discord.State.FindChannel(group.Id));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDmWithMessages_DeletesTheirMessagesToo()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        var message = group.Message("hello", alice);
        using var rest = discord.CreateRestClient();

        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        Assert.Null(discord.State.FindMessage(group.Id, message));
        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(group.Id, message, cancellationToken: Ct));
        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDm_PublishesOneChannelDeletedWithTheLastState()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        var change = Assert.IsType<ChannelDeleted>(Assert.Single(Drain(subscription)));
        Assert.Equal(
            (group.Id, "Raid", ChannelKind.GroupDm, (ulong?)null),
            (change.Channel.Id, change.Channel.Name, change.Channel.Kind, change.Channel.GuildId)
        );
        Assert.Equal([alice], change.Channel.RecipientIds.AsEnumerable());
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDm_TheIdIsNeverReusedAndTheHandleIsStale()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([alice], id: group.Id));
        Assert.Throws<InvalidOperationException>(() => group.Message("late", alice));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDmTwice_Returns404TheSecondTime()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteChannelAsync(group.Id, cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDm_FreesOneOfTheTenSlots()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var groups = Enumerable.Range(0, FakeDiscordState.MaxGroupDmChannels).Select(_ => discord.Seed.GroupDMChannel([alice])).ToList();
        Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([alice]));
        using var rest = discord.CreateRestClient();

        await rest.DeleteChannelAsync(groups[0].Id, cancellationToken: Ct);

        Assert.NotEqual(0UL, discord.Seed.GroupDMChannel([alice]).Id);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDm_LeavesTheOneToOneDmOfTheSameUserAlone()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();

        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        Assert.IsType<DMChannel>(await rest.GetChannelAsync(dm.Id, cancellationToken: Ct));
    }
}
