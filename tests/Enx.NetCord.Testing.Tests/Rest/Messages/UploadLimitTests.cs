using System.Net;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>The size limits of an upload (M1-REST-03D): 20 MiB per file and 25 MiB per request, refused with <c>413</c> <c>40005</c> (status, message and order are hypotheses, UR-106).</summary>
public sealed class UploadLimitTests
{
    private static MessageProperties Upload(params int[] sizes) =>
        new()
        {
            Content = "files",
            Attachments = [.. sizes.Select((size, index) => new AttachmentProperties($"f{index}.bin", new MemoryStream(new byte[size])))],
        };

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_FileOfExactlyTheLimit_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, Upload(MessageFormReaders.MaxFileSize), cancellationToken: Ct);

        Assert.Equal(MessageFormReaders.MaxFileSize, Assert.Single(sent.Attachments).Size);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("40005")]
    public async Task SendMessageAsync_FileOneByteOverTheLimit_Returns413RequestEntityTooLargeAndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, Upload(MessageFormReaders.MaxFileSize + 1), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.RequestEntityTooLarge, 40005);
        Assert.Equal("Request entity too large. Try sending something smaller in size", exception.Error!.Message);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
        Assert.Empty(Tests.State.StateTestSupport.Drain(subscription));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, discord.Recorded.Requests[^1].StatusCode);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("40005")]
    public async Task SendMessageAsync_FilesThatTogetherExceedTheRequestLimit_Returns413()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        const int Half = (MessageFormReaders.MaxRequestSize / 2) + 1024;

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, Upload(Half, Half), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.RequestEntityTooLarge, 40005);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("10003")]
    public async Task SendMessageAsync_FileOverTheLimitToAnUnknownChannel_Returns404UnknownChannel()
    {
        // UR-159 (observed 2026-12-27): the channel is resolved before the size is judged, for a JSON body and for a multipart file over the 25 MiB
        // of a request. Extrapolated here to the 20 MiB of one file.
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(1UL, Upload(MessageFormReaders.MaxFileSize + 1), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("40005")]
    public async Task ModifyMessageAsync_FileOverTheLimit_Returns413AndKeepsTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "v1", cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyMessageAsync(
                general.Id,
                sent.Id,
                o =>
                {
                    o.Content = "v2";
                    o.Attachments = [new AttachmentProperties("big.bin", new MemoryStream(new byte[MessageFormReaders.MaxFileSize + 1]))];
                },
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.RequestEntityTooLarge, 40005);
        Assert.Equal("v1", (await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_OversizedFileAndInvalidContent_Returns413BeforeTheFormErrors()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var properties = Upload(MessageFormReaders.MaxFileSize + 1);
        properties.Content = new string('x', 2001);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(general.Id, properties, cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.RequestEntityTooLarge, 40005);
    }
}
