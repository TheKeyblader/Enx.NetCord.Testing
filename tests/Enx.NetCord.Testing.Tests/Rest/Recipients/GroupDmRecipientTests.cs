using System.Net;
using System.Text;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Recipients;

/// <summary>
/// <c>PUT</c> and <c>DELETE /channels/{channel_id}/recipients/{user_id}</c> through the real NetCord client (ADR 0014, § 4). The fake has no OAuth2
/// grant: the <c>PUT</c> never adds anyone, and refuses in the order of the ADR (structure, channel, group DM, user, token).
/// </summary>
public sealed class GroupDmRecipientTests
{
    private const string PutKey = "PUT /channels/{channel_id}/recipients/{user_id}";
    private const string DeleteKey = "DELETE /channels/{channel_id}/recipients/{user_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static GroupDMChannelUserAddProperties Token => new("an-access-token");

    // --- PUT ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(PutKey)]
    [Parity("50025")]
    public async Task GroupDMChannelAddUserAsync_KnownUser_Returns403InvalidOAuth2TokenAndAddsNobody()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(group.Id, carol, Token, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50025);
        Assert.Equal([alice], Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).Users.Keys);
        Assert.Empty(Drain(subscription));
        discord.Recorded.ShouldHaveRequestedOnce($"PUT /channels/{group.Id}/recipients/{carol}");
    }

    [Theory]
    [Parity(PutKey)]
    [Parity("50025")]
    [InlineData("{}")]
    [InlineData("""{"access_token":null}""")]
    [InlineData("""{"access_token":"x","nick":null}""")]
    [InlineData("""{"nick":"Carol"}""")]
    public async Task SendRequest_PutRecipientWithAnyWellFormedBody_Returns50025(string body)
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json(body), $"/channels/{group.Id}/recipients/{carol}", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50025);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50025")]
    public async Task GroupDMChannelAddUserAsync_TheBotItselfOrAnExistingRecipient_Returns50025Too()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();

        var forBot = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(group.Id, discord.ApplicationId, Token, cancellationToken: Ct)
        );
        var forRecipient = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(group.Id, alice, Token, cancellationToken: Ct)
        );

        AssertError(forBot, HttpStatusCode.Forbidden, 50025);
        AssertError(forRecipient, HttpStatusCode.Forbidden, 50025);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("10003")]
    public async Task GroupDMChannelAddUserAsync_UnknownChannel_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(123456789, carol, Token, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("10003")]
    public async Task GroupDMChannelAddUserAsync_GroupTheBotLeft_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(group.Id, carol, Token, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50001")]
    public async Task GroupDMChannelAddUserAsync_ChannelOfAGuildWithoutTheBot_Returns403MissingAccess()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(hidden.Id, carol, Token, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50024")]
    public async Task GroupDMChannelAddUserAsync_GuildChannelOrOneToOneDm_Returns400CannotExecuteOnThisChannelType()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();

        var inGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(general.Id, alice, Token, cancellationToken: Ct)
        );
        var inDm = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(dm.Id, alice, Token, cancellationToken: Ct)
        );

        AssertError(inGuild, HttpStatusCode.BadRequest, 50024);
        AssertError(inDm, HttpStatusCode.BadRequest, 50024);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("10013")]
    public async Task GroupDMChannelAddUserAsync_UnknownUser_Returns404UnknownUser()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(group.Id, 987654321, Token, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10013);
    }

    [Fact]
    [Parity(PutKey)]
    public async Task GroupDMChannelAddUserAsync_SeveralFaults_ReturnsTheFirstInAdrOrder()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        // Channel before group DM before user: a bad channel with an unknown user is still the channel's error.
        var unknownChannel = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(123456789, 987654321, Token, cancellationToken: Ct)
        );
        var hiddenChannel = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(hidden.Id, 987654321, Token, cancellationToken: Ct)
        );
        var notAGroup = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(general.Id, 987654321, Token, cancellationToken: Ct)
        );

        AssertError(unknownChannel, HttpStatusCode.NotFound, 10003);
        AssertError(hiddenChannel, HttpStatusCode.Forbidden, 50001);
        AssertError(notAGroup, HttpStatusCode.BadRequest, 50024);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50109")]
    public async Task SendRequest_PutRecipientWithoutABody_Returns400InvalidJson()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, $"/channels/{group.Id}/recipients/{carol}", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50109);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50109")]
    public async Task SendRequest_PutRecipientWithABodyThatIsNotJson_Returns400InvalidJson()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                new StringContent("{nope", Encoding.UTF8, "application/json"),
                $"/channels/{group.Id}/recipients/{carol}",
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50109);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50035")]
    public async Task SendRequest_PutRecipientWithNonSnowflakeIds_ReportsBothRouteParameters()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json("{}"), $"/channels/abc/recipients/def", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "channel_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "user_id")).Code);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50035")]
    public async Task SendRequest_PutRecipientWithABodyThatIsNotAnObject_Returns50035ModelTypeConvert()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json("[]"), $"/channels/{group.Id}/recipients/{carol}", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        var rootError = discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("errors").GetProperty("_errors")[0];
        Assert.Equal("MODEL_TYPE_CONVERT", rootError.GetProperty("code").GetString());
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50035")]
    public async Task SendRequest_PutRecipientWithBadFieldTypesOrLengths_Returns50035PerField()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();
        var tooLong = new string('n', RecipientLimit + 1);

        var types = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                Json("""{"access_token":5,"nick":6}"""),
                $"/channels/{group.Id}/recipients/{carol}",
                cancellationToken: Ct
            )
        );
        var lengths = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                Json($$"""{"access_token":"{{tooLong}}","nick":"{{tooLong}}"}"""),
                $"/channels/{group.Id}/recipients/{carol}",
                cancellationToken: Ct
            )
        );
        var mixed = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                Json($$"""{"access_token":5,"nick":"{{tooLong}}"}"""),
                $"/channels/{group.Id}/recipients/{carol}",
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(types, "access_token")).Code);
        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(types, "nick")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(lengths, "access_token")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(lengths, "nick")).Code);

        // UR-074 (extrapolated outside guild channels and guilds): the wrong type cuts the length of the other field.
        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(mixed, "access_token")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(mixed, "nick"));
    }

    [Fact]
    [Parity(PutKey)]
    public async Task SendRequest_PutRecipientWithTheMaximumLength_IsStillWellFormed()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();
        var longest = new string('n', RecipientLimit);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                Json($$"""{"access_token":"{{longest}}","nick":"{{longest}}"}"""),
                $"/channels/{group.Id}/recipients/{carol}",
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50025);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("10003")]
    public async Task SendRequest_PutRecipientWithABadBodyOnAnUnknownChannel_Returns404UnknownChannelBeforeTheBody()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        // The channel is resolved before the form of the body is read (observed for the 50035 of the body on PATCH /channels/{channel_id},
        // UR-004; extrapolated here).
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                Json("""{"access_token":5}"""),
                $"/channels/123456789/recipients/987654321",
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50001")]
    public async Task SendRequest_PutRecipientWithABadBodyOnAChannelOfAGuildWithoutTheBot_Returns403MissingAccessBeforeTheBody()
    {
        await using var discord = FakeDiscord.Create();
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json("[]"), $"/channels/{hidden.Id}/recipients/987654321", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity(PutKey)]
    [Parity("50035")]
    public async Task SendRequest_PutRecipientWithANonSnowflakeUserIdAndABadBody_ReportsOnlyTheRouteParameter()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        // The IDs of the path are judged before the channel (observed for a message ID, UR-014; extrapolated here): an unknown channel and a
        // bad body change nothing.
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                Json("""{"access_token":5}"""),
                $"/channels/123456789/recipients/def",
                cancellationToken: Ct
            )
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "user_id")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(exception, "access_token"));
    }

    // --- DELETE ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(DeleteKey)]
    public async Task GroupDMChannelDeleteUserAsync_Recipient_RemovesThemAndKeepsTheirMessages()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob], "Raid");
        var message = group.Message("hello", bob);
        using var rest = discord.CreateRestClient();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, bob, cancellationToken: Ct);

        var read = Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct));
        Assert.Equal([alice], read.Users.Keys);
        Assert.Equal("Raid", read.Name);
        Assert.Equal(bob, (await rest.GetMessageAsync(group.Id, message, cancellationToken: Ct)).Author.Id);
        discord.Recorded.ShouldHaveRequestedOnce($"DELETE /channels/{group.Id}/recipients/{bob}");
    }

    [Fact]
    [Parity(DeleteKey)]
    public async Task GroupDMChannelDeleteUserAsync_Recipient_PublishesOneChannelRecipientRemovedAndNothingElse()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob]);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, bob, cancellationToken: Ct);

        var change = Assert.IsType<ChannelRecipientRemoved>(Assert.Single(Drain(subscription)));
        Assert.Equal(group.Id, change.Channel.Id);
        Assert.Equal([alice], change.Channel.RecipientIds.AsEnumerable()); // the channel after the removal
        Assert.Equal((bob, "bob"), (change.User.Id, change.User.Username));
    }

    [Fact]
    [Parity(DeleteKey)]
    public async Task GroupDMChannelDeleteUserAsync_EveryRecipient_LeavesTheBotAloneInTheGroup()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob]);
        using var rest = discord.CreateRestClient();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, alice, cancellationToken: Ct);
        await rest.GroupDMChannelDeleteUserAsync(group.Id, bob, cancellationToken: Ct);

        Assert.Empty(Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).Users);
        Assert.NotEqual(
            0UL,
            (await rest.SendMessageAsync(group.Id, new MessageProperties { Content = "alone" }, cancellationToken: Ct)).Id
        );
    }

    [Fact]
    [Parity(DeleteKey)]
    public async Task GroupDMChannelDeleteUserAsync_RemovedRecipient_CanNoLongerWriteInTheGroup()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob]);
        using var rest = discord.CreateRestClient();
        await rest.GroupDMChannelDeleteUserAsync(group.Id, bob, cancellationToken: Ct);

        Assert.Throws<InvalidOperationException>(() => group.Message("late", bob));
        Assert.NotEqual(0UL, group.Message("still here", alice));
    }

    [Fact]
    [Parity(DeleteKey)]
    public async Task GroupDMChannelDeleteUserAsync_KnownUserWhoIsNotARecipient_Returns204AndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, carol, cancellationToken: Ct);

        Assert.Equal([alice], Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).Users.Keys);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity(DeleteKey)]
    public async Task GroupDMChannelDeleteUserAsync_UnknownUser_Returns204AndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, 987654321, cancellationToken: Ct);
        await rest.GroupDMChannelDeleteUserAsync(group.Id, alice, cancellationToken: Ct);
        await rest.GroupDMChannelDeleteUserAsync(group.Id, alice, cancellationToken: Ct); // already removed

        Assert.Single(Drain(subscription).OfType<ChannelRecipientRemoved>());
    }

    [Fact]
    [Parity(DeleteKey)]
    public async Task GroupDMChannelDeleteUserAsync_TheBotItself_LeavesTheGroupLikeDeleteChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice], "Raid");
        var message = group.Message("hello", alice);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, discord.ApplicationId, cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(group.Id, cancellationToken: Ct));
        AssertError(exception, HttpStatusCode.NotFound, 10003);
        Assert.Null(discord.State.FindMessage(group.Id, message));
        var change = Assert.IsType<ChannelDeleted>(Assert.Single(Drain(subscription)));
        Assert.Equal((group.Id, "Raid"), (change.Channel.Id, change.Channel.Name));
    }

    [Fact]
    [Parity(DeleteKey)]
    [Parity("10003")]
    public async Task GroupDMChannelDeleteUserAsync_UnknownChannelOrGroupTheBotLeft_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);

        var unknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelDeleteUserAsync(123456789, alice, cancellationToken: Ct)
        );
        var left = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelDeleteUserAsync(group.Id, alice, cancellationToken: Ct)
        );

        AssertError(unknown, HttpStatusCode.NotFound, 10003);
        AssertError(left, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity(DeleteKey)]
    [Parity("50001")]
    public async Task GroupDMChannelDeleteUserAsync_ChannelOfAGuildWithoutTheBot_Returns403MissingAccess()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelDeleteUserAsync(hidden.Id, alice, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity(DeleteKey)]
    [Parity("50024")]
    public async Task GroupDMChannelDeleteUserAsync_GuildChannelOrOneToOneDm_Returns400CannotExecuteOnThisChannelType()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();

        var inGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelDeleteUserAsync(general.Id, alice, cancellationToken: Ct)
        );
        var inDm = await Assert.ThrowsAsync<RestException>(() => rest.GroupDMChannelDeleteUserAsync(dm.Id, alice, cancellationToken: Ct));

        AssertError(inGuild, HttpStatusCode.BadRequest, 50024);
        AssertError(inDm, HttpStatusCode.BadRequest, 50024);
        Assert.NotNull(discord.State.FindChannel(dm.Id));
    }

    [Fact]
    [Parity(DeleteKey)]
    [Parity("50035")]
    public async Task SendRequest_DeleteRecipientWithNonSnowflakeIds_ReportsBothRouteParameters()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Delete, $"/channels/abc/recipients/def", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "channel_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "user_id")).Code);
    }

    private const int RecipientLimit = 152133;
}
