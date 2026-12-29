using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>Thread routes driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI contract.</summary>
[Trait("Category", "Conformance")]
public sealed class ThreadsConformanceTests
{
    private const string CreateKey = "POST /channels/{channel_id}/threads";
    private const string CreateFromMessageKey = "POST /channels/{channel_id}/messages/{message_id}/threads";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(CreateKey)]
    [InlineData(ChannelType.PublicGuildThread)]
    [InlineData(ChannelType.PrivateGuildThread)]
    public async Task CreateGuildThreadAsync_Thread_Returns201AndConformsToTheContract(ChannelType type)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var thread = await rest.CreateGuildThreadAsync(
            general.Id,
            new GuildThreadProperties("t") { ChannelType = type },
            cancellationToken: Ct
        );

        ContractAssert.Conforms(discord, CreateKey);
        await rest.GetChannelAsync(thread.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
        await rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}");
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    public async Task CreateGuildThreadAsync_FromAMessage_ConformsWithTheMessagesThatShowIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var origin = general.Message("look", alice);
        general.Message("later", alice);
        using var rest = discord.CreateRestClient();

        var thread = await rest.CreateGuildThreadAsync(
            general.Id,
            origin,
            new GuildThreadFromMessageProperties("t"),
            cancellationToken: Ct
        );
        ContractAssert.Conforms(discord, CreateFromMessageKey);

        // The THREAD_CREATED message of the parent and the message with its thread, then the starter message of the thread.
        foreach (var channelId in new[] { general.Id, thread.Id })
        {
            await foreach (var _ in rest.GetMessagesAsync(channelId).WithCancellation(Ct)) { }

            ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages");
        }

        await rest.GetMessageAsync(thread.Id, origin, cancellationToken: Ct);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    [Parity("160004")]
    public async Task CreateGuildThreadAsync_Twice_Returns160004WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var origin = general.Message("look", guild.Member("alice"));
        general.ThreadFromMessage(origin, "once", guild.Member("bob"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildThreadAsync(general.Id, origin, new GuildThreadFromMessageProperties("t"), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 160004), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, CreateFromMessageKey);
    }
}
