using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// Every channel route of a private channel the bot is not part of answers 403 <c>50001</c> and writes nothing (M2-13G, amendment 14B of
/// ADR 0014, § 2; hypothesis, UR-139): the DM between two users and the group DM without the bot, one test per route family.
/// </summary>
public sealed class PrivateChannelWithoutBotRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Place(FakeDiscord Discord, RestClient Rest, ulong Channel, ulong Alice, ulong Bob, ulong Message, ulong Other)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }
    }

    // A channel with two messages of a participant, the first one reacted to and pinned: every route has a target.
    private static Place Create(bool group)
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var channel = group
            ? discord.Seed.GroupDMChannel([alice, bob], "Friends", withBot: false)
            : discord.Seed.DMChannelBetween(alice, bob);
        var message = channel.Message("hello", alice);
        var other = channel.Message("again", bob);
        channel.Reaction(message, "👍", bob);
        channel.Pin(message, bob);
        return new Place(discord, discord.CreateRestClient(), channel.Id, alice, bob, message, other);
    }

    // Every refused call leaves the state as it was: the facts of these channels are not queued, but they are numbered.
    private static async Task AssertRefusedAsync(Place place, params Func<Task>[] calls)
    {
        var before = place.Discord.State.TakeProjection().LastChangeNumber;
        foreach (var call in calls)
        {
            AssertError(await Assert.ThrowsAsync<RestException>(call), HttpStatusCode.Forbidden, 50001);
        }

        Assert.Equal(before, place.Discord.State.TakeProjection().LastChangeNumber);
        Assert.Equal(calls.Length, place.Discord.Recorded.Requests.Count);
    }

    [Theory]
    [Parity("GET /channels/{channel_id}")]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChannelRoutes_PrivateChannelWithoutTheBot_Return403MissingAccess(bool group)
    {
        await using var place = Create(group);
        var (rest, id) = (place.Rest, place.Channel);

        await AssertRefusedAsync(
            place,
            () => rest.GetChannelAsync(id, cancellationToken: Ct),
            () => rest.ModifyGroupDMChannelAsync(id, options => options.Name = "Renamed", cancellationToken: Ct),
            () => rest.DeleteChannelAsync(id, cancellationToken: Ct)
        );

        Assert.NotNull(place.Discord.State.FindChannel(id));
    }

    // A private channel of the bot has no invites (50003); in one it is not part of, the scope refuses first, whatever the body.
    [Theory]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InviteRoutes_PrivateChannelWithoutTheBot_Return403MissingAccess(bool group)
    {
        await using var place = Create(group);
        var (rest, id) = (place.Rest, place.Channel);

        await AssertRefusedAsync(
            place,
            async () => await rest.GetGuildChannelInvitesAsync(id, cancellationToken: Ct),
            () => rest.CreateGuildChannelInviteAsync(id, cancellationToken: Ct)
        );
    }

    [Theory]
    [Parity("GET /channels/{channel_id}/messages")]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MessageRoutes_PrivateChannelWithoutTheBot_Return403MissingAccess(bool group)
    {
        await using var place = Create(group);
        var (rest, id, message) = (place.Rest, place.Channel, place.Message);

        await AssertRefusedAsync(
            place,
            async () => await rest.GetMessagesAsync(id).ToListAsync(Ct),
            () => rest.SendMessageAsync(id, "intruder", cancellationToken: Ct),
            () => rest.GetMessageAsync(id, message, cancellationToken: Ct),
            () => rest.ModifyMessageAsync(id, message, options => options.Content = "edited", cancellationToken: Ct),
            () => rest.DeleteMessageAsync(id, message, cancellationToken: Ct),
            () => rest.DeleteMessagesAsync(id, [message, place.Other], cancellationToken: Ct),
            () => rest.CrosspostMessageAsync(id, message, cancellationToken: Ct)
        );
    }

    [Theory]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetMessageAsync_UnknownMessageOfAChannelWithoutTheBot_Returns50001Not10008(bool group)
    {
        await using var place = Create(group);

        await AssertRefusedAsync(place, () => place.Rest.GetMessageAsync(place.Channel, place.Message + 1_000_000, cancellationToken: Ct));
    }

    [Theory]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/{user_id}")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}/reactions")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReactionRoutes_PrivateChannelWithoutTheBot_Return403MissingAccess(bool group)
    {
        await using var place = Create(group);
        var (rest, id, message) = (place.Rest, place.Channel, place.Message);

        await AssertRefusedAsync(
            place,
            () => rest.AddMessageReactionAsync(id, message, "👍", cancellationToken: Ct),
            () => rest.DeleteCurrentUserMessageReactionAsync(id, message, "👍", cancellationToken: Ct),
            () => rest.DeleteUserMessageReactionAsync(id, message, "👍", place.Bob, cancellationToken: Ct),
            async () => await rest.GetMessageReactionsAsync(id, message, "👍").ToListAsync(Ct),
            () => rest.DeleteAllMessageReactionsForEmojiAsync(id, message, "👍", cancellationToken: Ct),
            () => rest.DeleteAllMessageReactionsAsync(id, message, cancellationToken: Ct)
        );
    }

    [Theory]
    [Parity("GET /channels/{channel_id}/messages/pins")]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("POST /channels/{channel_id}/typing")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinAndTypingRoutes_PrivateChannelWithoutTheBot_Return403MissingAccess(bool group)
    {
        await using var place = Create(group);
        var (rest, id) = (place.Rest, place.Channel);

        await AssertRefusedAsync(
            place,
            async () => await rest.GetChannelPinsAsync(id).ToListAsync(Ct),
            () => rest.PinMessageAsync(id, place.Other, cancellationToken: Ct),
            () => rest.UnpinMessageAsync(id, place.Message, cancellationToken: Ct),
            () => rest.UnpinMessageAsync(id, place.Other, cancellationToken: Ct), // not pinned: publishes elsewhere (UR-017)
            () => rest.TriggerTypingAsync(id, cancellationToken: Ct)
        );

        Assert.True(place.Discord.State.FindMessage(id, place.Message)!.Pinned);
    }

    [Theory]
    [Parity("PUT /channels/{channel_id}/recipients/{user_id}")]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecipientRoutes_PrivateChannelWithoutTheBot_Return403MissingAccessBeforeAnyOtherRefusal(bool group)
    {
        await using var place = Create(group);
        var (rest, id) = (place.Rest, place.Channel);

        // A DM would be 50024, an unknown user 10013 and a known one 50025: access comes first.
        await AssertRefusedAsync(
            place,
            () => rest.GroupDMChannelAddUserAsync(id, place.Alice, new("an-access-token"), cancellationToken: Ct),
            () => rest.GroupDMChannelAddUserAsync(id, 424242, new("an-access-token"), cancellationToken: Ct),
            () => rest.GroupDMChannelDeleteUserAsync(id, place.Bob, cancellationToken: Ct),
            () => rest.GroupDMChannelDeleteUserAsync(id, place.Discord.ApplicationId, cancellationToken: Ct)
        );

        Assert.Equal([place.Alice, place.Bob], place.Discord.State.FindChannel(id)!.RecipientIds);
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    public async Task GetDMChannelAsync_UserWhoHasADmWithAnotherUser_OpensANewDmWithTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var between = discord.Seed.DMChannelBetween(alice, discord.Seed.User("bob"));
        using var rest = discord.CreateRestClient();

        var dm = await rest.GetDMChannelAsync(alice, cancellationToken: Ct);

        Assert.NotEqual(between.Id, dm.Id);
        Assert.Equal([alice], Assert.IsType<DMChannel>(dm).Users.Keys);
        Assert.IsType<DMChannel>(await rest.GetChannelAsync(dm.Id, cancellationToken: Ct));
    }
}
