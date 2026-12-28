using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Channel routes driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI contract.
/// Guild channels are covered per seedable family on <c>GET</c> (category, text, announcement, voice, stage, forum, media), the other
/// verbs on text channels, DMs and, where the channel type matters, media channels.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ChannelsConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_SeededTextChannel_ReturnsItAndConformsToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var channel = await rest.GetChannelAsync(general.Id, cancellationToken: Ct);

        var text = Assert.IsType<TextGuildChannel>(channel);
        Assert.Equal(general.Id, text.Id);
        Assert.Equal(guild.Id, text.GuildId);
        Assert.Equal("general", text.Name);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_EachSeedableGuildChannelFamily_ConformsToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        var text = lobby.TextChannel("general", options: new SeededChannelOptions { Topic = "Hello", Slowmode = 5 });
        var news = lobby.AnnouncementChannel("news");
        var voice = lobby.VoiceChannel("voice");
        var stage = lobby.StageChannel("stage");
        var forum = lobby.ForumChannel("forum");
        using var rest = discord.CreateRestClient();

        Assert.IsType<CategoryGuildChannel>(await rest.GetChannelAsync(lobby.Id, cancellationToken: Ct));
        Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(text.Id, cancellationToken: Ct));
        Assert.IsType<AnnouncementGuildChannel>(await rest.GetChannelAsync(news.Id, cancellationToken: Ct));
        Assert.IsType<VoiceGuildChannel>(await rest.GetChannelAsync(voice.Id, cancellationToken: Ct));
        Assert.IsType<StageGuildChannel>(await rest.GetChannelAsync(stage.Id, cancellationToken: Ct));
        Assert.IsType<ForumGuildChannel>(await rest.GetChannelAsync(forum.Id, cancellationToken: Ct));

        // One journal entry per family: each response must match exactly one branch of the spec's oneOf.
        Assert.Equal(6, discord.Recorded.Requests.Count(r => r.Method == "GET" && r.RouteTemplate == "/channels/{channel_id}"));
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_SeededMediaChannel_ReturnsItAndConformsToGuildChannelResponse()
    {
        // Type 16 (GUILD_MEDIA) is documented but missing from the pinned spec: see ContractExceptions.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        var gallery = lobby.MediaChannel("gallery", options: new SeededChannelOptions { Topic = "Show your work", Slowmode = 5 });
        using var rest = discord.CreateRestClient();

        var channel = await rest.GetChannelAsync(gallery.Id, cancellationToken: Ct);

        var media = Assert.IsType<MediaForumGuildChannel>(channel);
        Assert.Equal((gallery.Id, guild.Id, "gallery"), (media.Id, media.GuildId, media.Name));
        Assert.Equal((lobby.Id, "Show your work", 5), (media.ParentId, media.Topic, media.Slowmode));
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_DirectMessageChannel_ReturnsItAndConformsToPrivateChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();
        var dm = await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct);

        var channel = await rest.GetChannelAsync(dm.Id, cancellationToken: Ct);

        Assert.IsType<DMChannel>(channel);
        Assert.Equal(dm.Id, channel.Id);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}", "POST /users/@me/channels");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    public async Task GetChannelAsync_SeededGroupDm_ReturnsItAndConformsToPrivateGroupChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var named = discord.Seed.GroupDMChannel([alice, bob], "Raid night");
        var unnamed = discord.Seed.GroupDMChannel([alice]);
        discord.Seed.DMChannel(alice); // a one-to-one DM next to the groups: each response matches exactly one branch of the oneOf
        using var rest = discord.CreateRestClient();
        _ = named.Message("hello", bob);

        var channel = Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(named.Id, cancellationToken: Ct));
        Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(unnamed.Id, cancellationToken: Ct));

        Assert.Equal("Raid night", channel.Name);
        Assert.Equal(discord.ApplicationId, channel.OwnerId);
        Assert.True(channel.Managed);
        Assert.Equal([alice, bob], channel.Users.Keys.Order());
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    [Parity("10003")]
    public async Task GetChannelAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(123456789, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(10003, exception.Error!.Code);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_NameAndTopic_ReturnsTheUpdatedChannelAndConformsToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var channel = await rest.ModifyGuildChannelAsync(
            general.Id,
            o =>
            {
                o.Name = "announcements";
                o.Topic = "Read me";
            },
            cancellationToken: Ct
        );

        var text = Assert.IsType<TextGuildChannel>(channel);
        Assert.Equal("announcements", text.Name);
        Assert.Equal("Read me", text.Topic);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_MediaChannel_ReturnsTheUpdatedChannelAndConformsToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var gallery = discord.Seed.Guild("Test").MediaChannel("gallery");
        using var rest = discord.CreateRestClient();

        var channel = await rest.ModifyGuildChannelAsync(
            gallery.Id,
            o =>
            {
                o.Name = "showcase";
                o.Topic = "Read me";
            },
            cancellationToken: Ct
        );

        var media = Assert.IsType<MediaForumGuildChannel>(channel);
        Assert.Equal(("showcase", "Read me"), (media.Name, media.Topic));
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_MoveIntoACategory_ReturnsTheMovedChannelAndConformsToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var archive = guild.Category("Archive");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var channel = await rest.ModifyGuildChannelAsync(general.Id, o => o.ParentId = archive.Id, cancellationToken: Ct);

        Assert.Equal(archive.Id, Assert.IsType<TextGuildChannel>(channel).ParentId);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_AnnouncementToText_ReturnsTheConvertedChannelAndConformsToGuildChannelResponse()
    {
        // A guild without NEWS: the announcement channel comes from the seed, which is not checked, and announcement -> text needs no
        // feature.
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();

        var channel = await rest.ModifyGuildChannelAsync(news.Id, o => o.ChannelType = ChannelType.TextGuildChannel, cancellationToken: Ct);

        Assert.IsType<TextGuildChannel>(channel);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_VoiceSettingsAndNullParent_ConformToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").Category("Lobby").VoiceChannel("voice");
        using var rest = discord.CreateRestClient();

        var channel = await rest.ModifyGuildChannelAsync(
            voice.Id,
            o =>
            {
                o.Bitrate = 96000;
                o.UserLimit = 5;
                o.RtcRegion = "rotterdam";
            },
            cancellationToken: Ct
        );
        using var left = await rest.SendRequestAsync(
            HttpMethod.Patch,
            new StringContent("""{"parent_id":null}""", System.Text.Encoding.UTF8, "application/json"),
            $"/channels/{voice.Id}",
            cancellationToken: Ct
        );

        Assert.Equal((96000, 5), (Assert.IsType<VoiceGuildChannel>(channel).Bitrate, Assert.IsType<VoiceGuildChannel>(channel).UserLimit));
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_ParentThatIsNotACategory_Returns50035OnParentId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var rules = guild.TextChannel("rules");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(general.Id, o => o.ParentId = rules.Id, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
        var fieldError = discord
            .Recorded.Requests[^1]
            .ResponseBody!.Value.GetProperty("errors")
            .GetProperty("parent_id")
            .GetProperty("_errors")[0];
        Assert.Equal("CHANNEL_PARENT_INVALID_TYPE", fieldError.GetProperty("code").GetString()); // Observed, UR-008.
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_CategoryGivenAParent_Returns50035ParentInvalidParent()
    {
        // Observed on Discord, 2026-12-06 (UR-008, step 2).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        var archive = guild.Category("Archive");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(archive.Id, o => o.ParentId = lobby.Id, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
        var fieldError = discord
            .Recorded.Requests[^1]
            .ResponseBody!.Value.GetProperty("errors")
            .GetProperty("parent_id")
            .GetProperty("_errors")[0];
        Assert.Equal("CHANNEL_PARENT_INVALID_PARENT", fieldError.GetProperty("code").GetString());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_BitrateAboveTheMaximum_Returns50035WithTheDiscordErrorEnvelope()
    {
        // Observed on Discord, 2026-12-10 (UR-010, step 3).
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").VoiceChannel("voice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(voice.Id, o => o.Bitrate = 96001, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("10003")]
    public async Task ModifyGuildChannelAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(123456789, o => o.Name = "x", cancellationToken: Ct)
        );

        Assert.Equal(10003, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_InvalidName_Returns50035WithTheFieldErrorTree()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(general.Id, o => o.Name = new string('x', 101), cancellationToken: Ct)
        );

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");

        // The contract only types the tree loosely: check the field error itself (string code under errors.name._errors).
        var body = discord.Recorded.Requests[^1].ResponseBody!.Value;
        var fieldError = body.GetProperty("errors").GetProperty("name").GetProperty("_errors")[0];
        Assert.Equal(JsonValueKind.String, fieldError.GetProperty("code").ValueKind);
        Assert.Equal("BASE_TYPE_BAD_LENGTH", fieldError.GetProperty("code").GetString());
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GuildChannel_ReturnsTheDeletedChannelAndConformsToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var channel = await rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);

        Assert.Equal(general.Id, channel.Id);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_MediaChannel_ReturnsTheDeletedChannelAndConformsToGuildChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var gallery = discord.Seed.Guild("Test").MediaChannel("gallery");
        using var rest = discord.CreateRestClient();

        var channel = await rest.DeleteChannelAsync(gallery.Id, cancellationToken: Ct);

        Assert.Equal(gallery.Id, Assert.IsType<MediaForumGuildChannel>(channel).Id);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_DirectMessageChannel_ReturnsTheClosedChannelAndConformsToPrivateChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();
        var dm = await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct);

        var closed = await rest.DeleteChannelAsync(dm.Id, cancellationToken: Ct);

        Assert.IsType<DMChannel>(closed);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_NameAndIcon_ReturnsTheGroupAndConformsToPrivateGroupChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        discord.Seed.DMChannel(alice); // a one-to-one DM next to the group: each response matches exactly one branch of the oneOf
        using var rest = discord.CreateRestClient();

        var renamed = await rest.ModifyGroupDMChannelAsync(
            group.Id,
            o =>
            {
                o.Name = "Raid night";
                o.Icon = new ImageProperties(ImageFormat.Png, new byte[] { 1, 2, 3 });
            },
            cancellationToken: Ct
        );

        var read = Assert.IsType<GroupDMChannel>(renamed);
        Assert.Equal("Raid night", read.Name);
        Assert.NotNull(read.IconHash);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGroupDMChannelAsync_InvalidIcon_Returns50035WithTheFieldErrorTree()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Patch,
                new StringContent("""{"icon":"not an image"}""", System.Text.Encoding.UTF8, "application/json"),
                $"/channels/{group.Id}",
                cancellationToken: Ct
            )
        );

        Assert.Equal(50035, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}");
        var body = discord.Recorded.Requests[^1].ResponseBody!.Value;
        Assert.Equal(
            "IMAGE_INVALID",
            body.GetProperty("errors").GetProperty("icon").GetProperty("_errors")[0].GetProperty("code").GetString()
        );
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_GroupDm_ReturnsTheGroupTheBotLeftAndConformsToPrivateGroupChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        using var rest = discord.CreateRestClient();

        var left = await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        Assert.Equal("Raid", Assert.IsType<GroupDMChannel>(left).Name);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}");
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/permissions/{overwrite_id}")]
    [Parity("GET /channels/{channel_id}")]
    public async Task ModifyGuildChannelPermissionsAsync_EachFamily_Returns204AndTheChannelConforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        ulong[] channels = [lobby.Id, lobby.TextChannel("general").Id, lobby.VoiceChannel("voice").Id, lobby.ForumChannel("forum").Id];
        using var rest = discord.CreateRestClient();

        foreach (var channelId in channels)
        {
            var overwrite = new PermissionOverwriteProperties(guild.Id, PermissionOverwriteType.Role) { Denied = Permissions.SendMessages };
            await rest.ModifyGuildChannelPermissionsAsync(channelId, overwrite, cancellationToken: Ct);

            var channel = Assert.IsAssignableFrom<IGuildChannel>(await rest.GetChannelAsync(channelId, cancellationToken: Ct));
            Assert.Equal(Permissions.SendMessages, channel.PermissionOverwrites[guild.Id].Denied);
        }

        ContractAssert.Conforms(discord, "PUT /channels/{channel_id}/permissions/{overwrite_id}");
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/permissions/{overwrite_id}")]
    [Parity("10009")]
    public async Task DeleteGuildChannelPermissionAsync_PresentThenAbsent_Returns204Then10009()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        await rest.DeleteGuildChannelPermissionAsync(general.Id, guild.Id, cancellationToken: Ct);
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGuildChannelPermissionAsync(general.Id, guild.Id, cancellationToken: Ct)
        );

        Assert.Equal(10009, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}/permissions/{overwrite_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("10003")]
    public async Task DeleteChannelAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteChannelAsync(123456789, cancellationToken: Ct));

        Assert.Equal(10003, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}");
    }
}
