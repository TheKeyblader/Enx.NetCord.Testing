using System.Globalization;
using System.Net;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>Reading a group DM seeded by <c>Seed.GroupDMChannel</c> through the real NetCord client (ADR 0014, § 1, § 3 and § 6).</summary>
public sealed class GetGroupDmChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_SeededGroupDm_ReturnsAGroupDMChannelOwnedByTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob], "Raid night");
        using var rest = discord.CreateRestClient();

        var channel = await rest.GetChannelAsync(group.Id, cancellationToken: Ct);

        var read = Assert.IsType<GroupDMChannel>(channel);
        Assert.Equal(group.Id, read.Id);
        Assert.Equal("Raid night", read.Name);
        Assert.Equal((discord.ApplicationId, discord.ApplicationId, true), (read.OwnerId, read.ApplicationId, read.Managed));
        Assert.Null(read.IconHash);
        Assert.Equal([alice, bob], read.Users.Values.Select(user => user.Id));
        Assert.Equal(["alice", "bob"], read.Users.Values.Select(user => user.Username));
        Assert.Null(read.LastMessageId);
        discord.Recorded.ShouldHaveRequestedOnce($"GET /channels/{group.Id}");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_UnnamedGroupDm_ReadsWithoutANameAndTheRawBodyWritesNull()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();

        Assert.Null(Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).Name);
        using var json = await ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Get, $"/channels/{group.Id}", cancellationToken: Ct), Ct);

        var root = json.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("icon").ValueKind);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task SendRequest_GetGroupDm_HasTheShapeOfPrivateGroupChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([bob, alice], "Raid night");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Get, $"/channels/{group.Id}", cancellationToken: Ct), Ct);

        var root = json.RootElement;
        Assert.Equal(Id(group.Id), root.GetProperty("id").GetString());
        Assert.Equal(3, root.GetProperty("type").GetInt32());
        Assert.Equal(0, root.GetProperty("flags").GetInt32());
        Assert.Equal("Raid night", root.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("icon").ValueKind);
        Assert.Equal(Id(discord.ApplicationId), root.GetProperty("owner_id").GetString());
        Assert.Equal(Id(discord.ApplicationId), root.GetProperty("application_id").GetString());
        Assert.True(root.GetProperty("managed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("last_message_id").ValueKind);
        Assert.Equal([Id(bob), Id(alice)], root.GetProperty("recipients").EnumerateArray().Select(r => r.GetProperty("id").GetString()!));
        Assert.False(root.TryGetProperty("guild_id", out _));
        Assert.False(root.TryGetProperty("position", out _));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_GroupDmWithMessages_ReportsTheLastMessageId()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        var first = group.Message("one", alice);
        var last = group.Message("two", discord.ApplicationId);
        using var rest = discord.CreateRestClient();

        var read = Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct));

        Assert.Equal(last, read.LastMessageId);
        Assert.NotEqual(first, last);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    [Parity("10003")]
    public async Task GetChannelAsync_UnknownIdNextToAGroupDm_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(group.Id + 1_000_000, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10003), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_GetChannelWithANonSnowflakeId_Returns50035OnChannelId()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(
            () => rest.SendRequestAsync(HttpMethod.Get, $"/channels/abc", cancellationToken: Ct));

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "channel_id")).Code);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_DmAndGroupDmSideBySide_EachKeepsItsType()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();

        Assert.IsType<DMChannel>(await rest.GetChannelAsync(dm.Id, cancellationToken: Ct));
        Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_GroupDm_CreatesAndRereadsAMessageByTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(group.Id, new MessageProperties { Content = "hi" }, cancellationToken: Ct);

        Assert.Equal(discord.ApplicationId, sent.Author.Id);
        Assert.Equal("hi", (await rest.GetMessageAsync(group.Id, sent.Id, cancellationToken: Ct)).Content);
        Assert.Equal(sent.Id, Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).LastMessageId);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("50003")]
    public async Task DeleteMessageAsync_MessageOfARecipientInAGroupDm_Returns403CannotExecuteOnDm()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        var theirs = group.Message("hello", alice);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteMessageAsync(group.Id, theirs, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Forbidden, 50003), (exception.StatusCode, exception.Error!.Code));
    }
}
