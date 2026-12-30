using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Pins.PinsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Pins;

public sealed class UnpinMessageTests
{
    private static readonly DateTimeOffset Now = VirtualTimeProvider.DefaultNow;

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("http:204")]
    public async Task UnpinMessageAsync_PinnedMessage_ClearsTheFlagAndPublishesTheFacts()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("pin me", guild.Member("alice"));
        using var rest = discord.CreateRestClient();
        await rest.PinMessageAsync(general.Id, message, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.False((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).IsPinned);
        Assert.Empty(await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct));
        // UR-017 (observed 2026-12-06): a real unpin dispatches the pins of the channel before the message (seen once).
        var changes = Drain(subscription);
        Assert.Equal(3, changes.Count);
        var pins = Assert.IsType<ChannelPinsUpdated>(changes[0]);
        Assert.Equal((guild.Id, general.Id, null), (pins.GuildId, pins.ChannelId, pins.LastPinTimestamp));
        var edited = Assert.IsType<MessageEdited>(changes[1]);
        Assert.Equal((message, false, null), (edited.Message.Id, edited.Message.Pinned, edited.Message.EditedTimestamp));
        Assert.Equal(AuditLogAction.MessageUnpin, Assert.IsType<AuditLogEntryCreated>(changes[2]).Entry.Action);
        discord.Recorded.ShouldHaveRequestedOnce($"DELETE /channels/{general.Id}/messages/pins/{message}");
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests.First(r => r.Method == "DELETE").StatusCode);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task UnpinMessageAsync_NewestOfTwoPins_ReportsTheRemainingOneAsLastPin()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var older = general.Message("older", alice);
        var newer = general.Message("newer", alice);
        using var rest = discord.CreateRestClient();
        await rest.PinMessageAsync(general.Id, older, cancellationToken: Ct);
        await rest.PinMessageAsync(general.Id, newer, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.UnpinMessageAsync(general.Id, newer, cancellationToken: Ct);

        var pins = Assert.Single(Drain(subscription).OfType<ChannelPinsUpdated>());
        Assert.Equal(Now, pins.LastPinTimestamp);
        Assert.Equal(
            [older],
            (await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct)).Select(pin => pin.Message.Id)
        );
    }

    [Theory]
    [InlineData("text")]
    [InlineData("dm")]
    [InlineData("group")]
    [Parity("GET /channels/{channel_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task UnpinMessageAsync_LastPin_GetChannelOmitsLastPinTimestamp(string kind)
    {
        // UR-017 (observed 2026-12-06): the key is absent, not null, once no message is pinned. DM and group DM by extrapolation.
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var (channelId, message) = kind switch
        {
            "text" => Text(discord, alice),
            "dm" => Dm(discord, alice),
            _ => Group(discord, alice),
        };
        using var rest = discord.CreateRestClient();

        using var neverPinned = await GetRawAsync(rest, $"/channels/{channelId}");
        await rest.PinMessageAsync(channelId, message, cancellationToken: Ct);
        using var pinned = await GetRawAsync(rest, $"/channels/{channelId}");
        await rest.UnpinMessageAsync(channelId, message, cancellationToken: Ct);
        using var unpinned = await GetRawAsync(rest, $"/channels/{channelId}");

        Assert.False(neverPinned.RootElement.TryGetProperty("last_pin_timestamp", out _));
        Assert.Equal(Now, pinned.RootElement.GetProperty("last_pin_timestamp").GetDateTimeOffset());
        Assert.False(unpinned.RootElement.TryGetProperty("last_pin_timestamp", out _));

        static (ulong, ulong) Text(FakeDiscord discord, ulong author)
        {
            var channel = discord.Seed.Guild("Test").TextChannel("general");
            return (channel.Id, channel.Message("rules", author));
        }

        static (ulong, ulong) Dm(FakeDiscord discord, ulong author)
        {
            var channel = discord.Seed.DMChannel(author);
            return (channel.Id, channel.Message("rules", author));
        }

        static (ulong, ulong) Group(FakeDiscord discord, ulong author)
        {
            var channel = discord.Seed.GroupDMChannel([author]);
            return (channel.Id, channel.Message("rules", author));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task UnpinMessageAsync_NotPinned_Returns204AndPublishesTheFactsWithTheCurrentLastPin(bool anotherMessageIsPinned)
    {
        // UR-017 (observed 2026-12-06): unpinning a message that was never pinned dispatches it and the pins of the channel.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("never pinned", alice);
        if (anotherMessageIsPinned)
        {
            general.Message("pinned", alice, options: Pinned);
        }

        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct);

        var changes = Drain(subscription);
        Assert.Equal(2, changes.Count);
        var edited = Assert.IsType<MessageEdited>(changes[0]);
        Assert.Equal((message, false, null), (edited.Message.Id, edited.Message.Pinned, edited.Message.EditedTimestamp));
        var pins = Assert.IsType<ChannelPinsUpdated>(changes[1]);
        Assert.Equal(
            (guild.Id, general.Id, anotherMessageIsPinned ? Now : (DateTimeOffset?)null),
            (pins.GuildId, pins.ChannelId, pins.LastPinTimestamp)
        );
        Assert.Equal(pins.LastPinTimestamp, discord.State.FindChannel(general.Id)?.LastPinTimestamp);
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests.Single().StatusCode);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task UnpinMessageAsync_UnknownChannelMessageOrNotMember_FailsWithTheCatalogErrors()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var secret = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        var hidden = secret.Message("hidden", discord.Seed.User("alice"), options: Pinned);
        using var rest = discord.CreateRestClient();

        var unknownChannel = await Assert.ThrowsAsync<RestException>(() => rest.UnpinMessageAsync(123456789, 1, cancellationToken: Ct));
        var unknownMessage = await Assert.ThrowsAsync<RestException>(() =>
            rest.UnpinMessageAsync(general.Id, 424242, cancellationToken: Ct)
        );
        var forbidden = await Assert.ThrowsAsync<RestException>(() => rest.UnpinMessageAsync(secret.Id, hidden, cancellationToken: Ct));

        AssertError(unknownChannel, HttpStatusCode.NotFound, 10003);
        AssertError(unknownMessage, HttpStatusCode.NotFound, 10008);
        AssertError(forbidden, HttpStatusCode.Forbidden, 50001);
        Assert.True(discord.State.FindMessage(secret.Id, hidden)!.Pinned);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task UnpinMessageAsync_MalformedIds_Fails50035OnEachPathParameter()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Delete,
                $"/channels/{"abc"}/messages/pins/{"def"}",
                cancellationToken: Ct
            );
        });

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "channel_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "message_id")).Code);
    }
}
