using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary><c>PATCH /channels/{channel_id}</c> on a group DM (<c>UpdateGroupDMRequestPartial</c>: <c>name</c> and <c>icon</c>; ADR 0014, § 4) through the real NetCord client.</summary>
public sealed class ModifyGroupDmChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImageProperties Png => new(ImageFormat.Png, new byte[] { 1, 2, 3 });

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_Name_RenamesTheGroupAndItIsReadBack()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        using var rest = discord.CreateRestClient();

        var renamed = Assert.IsType<GroupDMChannel>(await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "Raid night", cancellationToken: Ct));

        Assert.Equal("Raid night", renamed.Name);
        Assert.Equal("Raid night", Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).Name);
        Assert.Equal([alice], renamed.Users.Keys);
        discord.Recorded.ShouldHaveRequestedOnce($"PATCH /channels/{group.Id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_Name_PublishesOneChannelUpdatedWithoutAGuild()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "Raid night", cancellationToken: Ct);

        var change = Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal((group.Id, "Raid night", ChannelKind.GroupDm, (ulong?)null), (change.Channel.Id, change.Channel.Name, change.Channel.Kind, change.Channel.GuildId));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_SameName_PublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var unchanged = Assert.IsType<GroupDMChannel>(await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "Raid", cancellationToken: Ct));

        Assert.Equal("Raid", unchanged.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_EmptyName_ClearsTheName()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();

        var cleared = Assert.IsType<GroupDMChannel>(await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = string.Empty, cancellationToken: Ct));

        Assert.Null(cleared.Name);
        Assert.Null(Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).Name);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_NullName_LeavesTheNameAlone()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        // NetCord never writes null: the body is built by hand (ADR 0014, § 4: null = unchanged, like M1-REST-02B2).
        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"name":null}"""), $"/channels/{group.Id}", cancellationToken: Ct),
            Ct);

        Assert.Equal("Raid", json.RootElement.GetProperty("name").GetString());
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_Icon_SetsAHashThenEmptyRemovesIt()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var set = Assert.IsType<GroupDMChannel>(await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Icon = Png, cancellationToken: Ct));
        var hash = Assert.IsType<string>(set.IconHash);
        Assert.Equal(hash, Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).IconHash);

        var removed = Assert.IsType<GroupDMChannel>(await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Icon = ImageProperties.Empty, cancellationToken: Ct));

        Assert.Null(removed.IconHash);
        Assert.Equal(2, Drain(subscription).OfType<ChannelUpdated>().Count());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_SameIconAgain_PublishesNothingTheSecondTime()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();
        await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Icon = Png, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Icon = Png, cancellationToken: Ct);

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchGroupDmWithNullIcon_RemovesTheIcon()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();
        await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Icon = Png, cancellationToken: Ct);

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"icon":null}"""), $"/channels/{group.Id}", cancellationToken: Ct),
            Ct);

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("icon").ValueKind);
        Assert.Null(Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).IconHash);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchGroupDmWithAnInvalidIcon_Returns50035ImageInvalidAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(
            () => rest.SendRequestAsync(HttpMethod.Patch, Json("""{"name":"Renamed","icon":"not an image"}"""), $"/channels/{group.Id}", cancellationToken: Ct));

        var error = Assert.Single(FieldErrors(exception, "icon"));
        Assert.Equal("IMAGE_INVALID", error.Code);
        Assert.Equal("Raid", discord.State.FindChannel(group.Id)!.Name); // the valid name was not written either
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"icon":5}""")]
    [InlineData("""{"icon":"data:image/bmp;base64,AQID"}""")]
    [InlineData("""{"icon":"data:image/png;base64,***"}""")]
    [InlineData("""{"icon":""}""")]
    public async Task SendRequest_PatchGroupDmWithAnythingButAnImage_Returns50035ImageInvalid(string body)
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(
            () => rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{group.Id}", cancellationToken: Ct));

        Assert.Equal("IMAGE_INVALID", Assert.Single(FieldErrors(exception, "icon")).Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchGuildChannelAndOneToOneDmWithAnInvalidIcon_IgnoresIt()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        using var guildJson = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"icon":"not an image","topic":"hi"}"""), $"/channels/{general.Id}", cancellationToken: Ct),
            Ct);
        using var dmJson = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"icon":"not an image"}"""), $"/channels/{dm.Id}", cancellationToken: Ct),
            Ct);

        Assert.Equal("hi", guildJson.RootElement.GetProperty("topic").GetString());
        Assert.False(guildJson.RootElement.TryGetProperty("icon", out _));
        Assert.Equal(1, dmJson.RootElement.GetProperty("type").GetInt32());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchGroupDmWithGuildFields_IgnoresThemAndAppliesTheName()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"name":"Raid night","topic":"x","position":3,"nsfw":true,"rate_limit_per_user":5}"""),
                $"/channels/{group.Id}",
                cancellationToken: Ct),
            Ct);

        var root = json.RootElement;
        Assert.Equal("Raid night", root.GetProperty("name").GetString());
        Assert.Equal(3, root.GetProperty("type").GetInt32());
        Assert.False(root.TryGetProperty("topic", out _));
        Assert.False(root.TryGetProperty("position", out _));
        Assert.False(root.TryGetProperty("nsfw", out _));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGroupDMChannelAsync_NameOf101CodePoints_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(
            () => rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = new string('x', 101), cancellationToken: Ct));

        Assert.Single(FieldErrors(exception, "name"));
        Assert.Equal("Raid", discord.State.FindChannel(group.Id)!.Name);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("10003")]
    public async Task ModifyGroupDMChannelAsync_UnknownChannel_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.ModifyGroupDMChannelAsync(123456789, o => o.Name = "x", cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("10003")]
    public async Task ModifyGroupDMChannelAsync_GroupTheBotLeft_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "x", cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task UpdateChannel_GroupDmWithAnInvalidIcon_FailsBeforeAnyWrite()
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var alice = state.CreateUser(new CreateUserInput("alice"));
        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice.Id], "Raid")).Value;

        var result = state.UpdateChannel(StateCaller.Bot, new UpdateChannelInput(group.Id, Name: "Renamed", ChangeIcon: true, IconInvalid: true));

        Assert.Equal(StateFailureKind.InvalidChannelIcon, result.Failure.Kind);
        Assert.Equal("Raid", state.FindChannel(group.Id)!.Name);
    }
}
