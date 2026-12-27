using System.Text;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The group DM recipient routes driven through the real NetCord <see cref="RestClient"/>, with every request and response checked against the
/// OpenAPI contract. The fake has no OAuth2 grant, so <c>PUT</c> only ever answers an error.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class RecipientsConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("PUT /channels/{channel_id}/recipients/{user_id}")]
    [Parity("50025")]
    public async Task GroupDMChannelAddUserAsync_AnyToken_Returns50025WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(
                group.Id,
                carol,
                new GroupDMChannelUserAddProperties("token") { Nickname = "Carol" },
                cancellationToken: Ct
            )
        );

        Assert.Equal(50025, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PUT /channels/{channel_id}/recipients/{user_id}");
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/recipients/{user_id}")]
    [Parity("50024")]
    public async Task GroupDMChannelAddUserAsync_GuildChannel_Returns50024WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(general.Id, alice, new GroupDMChannelUserAddProperties("token"), cancellationToken: Ct)
        );

        Assert.Equal(50024, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PUT /channels/{channel_id}/recipients/{user_id}");
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/recipients/{user_id}")]
    [Parity("50109")]
    public async Task SendRequest_PutRecipientWithoutABody_Returns50109WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, $"/channels/{group.Id}/recipients/{carol}", cancellationToken: Ct)
        );

        Assert.Equal(50109, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PUT /channels/{channel_id}/recipients/{user_id}");
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/recipients/{user_id}")]
    [Parity("50035")]
    public async Task SendRequest_PutRecipientWithABadFieldType_Returns50035WithTheFieldErrorTree()
    {
        await using var discord = FakeDiscord.Create();
        var carol = discord.Seed.User("carol");
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Put,
                new StringContent("""{"nick":5}""", Encoding.UTF8, "application/json"),
                $"/channels/{group.Id}/recipients/{carol}",
                cancellationToken: Ct
            )
        );

        Assert.Equal(50035, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PUT /channels/{channel_id}/recipients/{user_id}");
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/recipients/{user_id}")]
    [Parity("10013")]
    public async Task GroupDMChannelAddUserAsync_UnknownUser_Returns10013WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelAddUserAsync(group.Id, 987654321, new GroupDMChannelUserAddProperties("token"), cancellationToken: Ct)
        );

        Assert.Equal(10013, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PUT /channels/{channel_id}/recipients/{user_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    public async Task GroupDMChannelDeleteUserAsync_Recipient_Returns204AndConforms()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob]);
        using var rest = discord.CreateRestClient();

        await rest.GroupDMChannelDeleteUserAsync(group.Id, bob, cancellationToken: Ct);

        Assert.Equal([alice], Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id, cancellationToken: Ct)).Users.Keys);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}/recipients/{user_id}", "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    [Parity("50024")]
    public async Task GroupDMChannelDeleteUserAsync_OneToOneDm_Returns50024WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelDeleteUserAsync(dm.Id, alice, cancellationToken: Ct)
        );

        Assert.Equal(50024, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}/recipients/{user_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    [Parity("10003")]
    public async Task GroupDMChannelDeleteUserAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GroupDMChannelDeleteUserAsync(123456789, alice, cancellationToken: Ct)
        );

        Assert.Equal(10003, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}/recipients/{user_id}");
    }
}
