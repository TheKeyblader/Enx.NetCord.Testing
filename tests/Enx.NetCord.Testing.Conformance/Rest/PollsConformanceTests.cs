using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>Poll routes driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI contract.</summary>
[Trait("Category", "Conformance")]
public sealed class PollsConformanceTests
{
    private const string Voters = "GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}";
    private const string Expire = "POST /channels/{channel_id}/polls/{message_id}/expire";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MessagePollProperties Poll() =>
        new(
            new MessagePollMediaProperties { Text = "Best?" },
            [
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "B" }),
            ]
        );

    [Fact]
    [Parity(Voters)]
    public async Task GetMessagePollAnswerVotersAsync_SeededVotes_ReturnsThemAndConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        general.Vote(sent.Id, 1, bob);
        general.Vote(sent.Id, 1, alice);

        var voters = await rest.GetMessagePollAnswerVotersAsync(general.Id, sent.Id, 1).ToListAsync(Ct);

        Assert.Equal([alice, bob], voters.Select(voter => voter.Id));
        ContractAssert.Conforms(discord, Voters);
    }

    [Fact]
    [Parity(Voters)]
    [Parity("10008")]
    public async Task GetMessagePollAnswerVotersAsync_UnknownMessage_Returns10008WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.GetMessagePollAnswerVotersAsync(general.Id, 424242, 1).ToListAsync(Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10008), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, Voters);
    }

    [Fact]
    [Parity(Expire)]
    public async Task EndMessagePollAsync_PollOfTheBot_ReturnsTheEndedMessageAndConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        general.Vote(sent.Id, 2, alice);

        var ended = await rest.EndMessagePollAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.True(ended.Poll!.Results!.IsFinalized);
        ContractAssert.Conforms(discord, Expire);
    }

    [Fact]
    [Parity(Expire)]
    [Parity("520006")]
    public async Task EndMessagePollAsync_MessageWithoutAPoll_Returns520006WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("no poll", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.EndMessagePollAsync(general.Id, message, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.BadRequest, 520006), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, Expire);
    }
}
