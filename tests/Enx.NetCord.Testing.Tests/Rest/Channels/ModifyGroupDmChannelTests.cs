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

        var renamed = Assert.IsType<GroupDMChannel>(
            await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "Raid night", cancellationToken: Ct)
        );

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
        Assert.Equal(
            (group.Id, "Raid night", ChannelKind.GroupDm, (ulong?)null),
            (change.Channel.Id, change.Channel.Name, change.Channel.Kind, change.Channel.GuildId)
        );
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_SameName_PublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var unchanged = Assert.IsType<GroupDMChannel>(
            await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "Raid", cancellationToken: Ct)
        );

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

        var cleared = Assert.IsType<GroupDMChannel>(
            await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = string.Empty, cancellationToken: Ct)
        );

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
            Ct
        );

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

        var removed = Assert.IsType<GroupDMChannel>(
            await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Icon = ImageProperties.Empty, cancellationToken: Ct)
        );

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
            Ct
        );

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

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"name":"Renamed","icon":"not an image"}"""),
                $"/channels/{group.Id}",
                cancellationToken: Ct
            )
        );

        var error = Assert.Single(FieldErrors(exception, "icon"));
        Assert.Equal("IMAGE_INVALID", error.Code);
        Assert.Equal("Raid", discord.State.FindChannel(group.Id)!.Name); // the valid name was not written either
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchGroupDmWithANonStringIcon_Returns50035BaseTypeBadType()
    {
        // PAR-ERR-03B: the icon is read like the other images of the fake (GuildValidators.ReadImage), so a number is a bad type, not IMAGE_INVALID (hypothesis).
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"icon":5}"""), $"/channels/{group.Id}", cancellationToken: Ct)
        );

        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(exception, "icon")).Code);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"icon":"data:image/bmp;base64,AQID"}""")]
    [InlineData("""{"icon":"data:image/png;base64,***"}""")]
    [InlineData("""{"icon":""}""")]
    public async Task SendRequest_PatchGroupDmWithAnythingButAnImage_Returns50035ImageInvalid(string body)
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{group.Id}", cancellationToken: Ct)
        );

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
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"icon":"not an image","topic":"hi"}"""),
                $"/channels/{general.Id}",
                cancellationToken: Ct
            ),
            Ct
        );
        using var dmJson = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"icon":"not an image"}"""), $"/channels/{dm.Id}", cancellationToken: Ct),
            Ct
        );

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
                cancellationToken: Ct
            ),
            Ct
        );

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

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = new string('x', 101), cancellationToken: Ct)
        );

        // The bound is the spec's UpdateGroupDMRequestPartial.name (0-100); the message is deduced from it, to confirm (UR-022).
        var error = Assert.Single(FieldErrors(exception, "name"));
        Assert.Equal(("BASE_TYPE_BAD_LENGTH", "Must be between 0 and 100 in length."), (error.Code, error.Message));
        Assert.Equal("Raid", discord.State.FindChannel(group.Id)!.Name);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchOneToOneDmWithANameOf101CodePoints_Returns50035()
    {
        // UpdateDMRequestPartial.name is 0-100 too; the message is deduced from the spec's bound, to confirm (UR-022).
        await using var discord = FakeDiscord.Create();
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json($$"""{"name":"{{new string('x', 101)}}"}"""),
                $"/channels/{dm.Id}",
                cancellationToken: Ct
            )
        );

        var error = Assert.Single(FieldErrors(exception, "name"));
        Assert.Equal(("BASE_TYPE_BAD_LENGTH", "Must be between 0 and 100 in length."), (error.Code, error.Message));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("10003")]
    public async Task ModifyGroupDMChannelAsync_UnknownChannel_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGroupDMChannelAsync(123456789, o => o.Name = "x", cancellationToken: Ct)
        );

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

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "x", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchGroupDmWithAnInvalidIconAndAnInvalidName_ReportsBothInOne50035()
    {
        // ADR 0005, amendment 05C, § 3: the icon is judged with the form (phase 1), not by the state afterwards.
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();

        var tooLong = new string('n', 101);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json($$"""{"name":"{{tooLong}}","icon":"not an image"}"""),
                $"/channels/{group.Id}",
                cancellationToken: Ct
            )
        );
        var wrongType = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"name":5,"icon":"not an image"}"""),
                $"/channels/{group.Id}",
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "name")).Code);
        Assert.Equal("IMAGE_INVALID", Assert.Single(FieldErrors(exception, "icon")).Code);

        // UR-074: the wrong type of `name` is a conversion error and cuts the image constraint.
        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(wrongType, "name")).Code);
        Assert.False(ChannelsTestSupport.HasFieldError(wrongType, "icon"));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchGroupDmWithInvalidGuildFields_IgnoresThemWithoutValidatingThem()
    {
        // UR-064 (E8 of the amendment 05C of ADR 0005): a group DM reads name and icon only; the other keys are not validated.
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "Raid");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"name":"Raid night","rate_limit_per_user":-1,"nsfw":"x","type":99,"parent_id":"abc"}"""),
                $"/channels/{group.Id}",
                cancellationToken: Ct
            ),
            Ct
        );

        Assert.Equal("Raid night", json.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchOneToOneDmWithInvalidGuildFields_ReturnsTheDmUnchanged()
    {
        // Observed on Discord, 2026-12-03 (UR-004 § 4): the name of a 1:1 DM is ignored; the other keys are not validated (UR-064).
        await using var discord = FakeDiscord.Create();
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"name":"x","rate_limit_per_user":-1,"type":99}"""),
                $"/channels/{dm.Id}",
                cancellationToken: Ct
            ),
            Ct
        );

        Assert.Equal(1, json.RootElement.GetProperty("type").GetInt32());
        Assert.False(json.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task UpdateChannel_GroupDmWithAnIconHash_SetsItWithoutJudgingTheImage()
    {
        // The state no longer judges an icon (it is phase 1 of the group DM schema): it stores the hash it is given.
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var alice = state.CreateUser(new CreateUserInput("alice"));
        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice.Id], "Raid")).Value;

        var result = state.UpdateChannel(StateCaller.Bot, new UpdateChannelInput(group.Id, ChangeIcon: true, IconHash: "abc"));

        Assert.Equal("abc", result.Value.Group!.IconHash);
    }
}
