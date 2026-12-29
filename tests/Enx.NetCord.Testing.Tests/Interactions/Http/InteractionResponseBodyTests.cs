using System.Net.Http.Headers;
using System.Text;
using Enx.NetCord.Testing.Interactions.Http;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions.Http;

/// <summary>Where the response of a bot ends, whatever the parts it comes in: the stream of <c>TestServer</c> only ends with the request.</summary>
public sealed class InteractionResponseBodyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("""{"type":5}""", true)]
    [InlineData("{\"type\":5}\r\n", true)]
    [InlineData("""{"type":4,"data":{"content":"}"}}""", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("""{"type":5""", false)]
    [InlineData("""{"type":4,"data":{"content":"a"}""", false)]
    [InlineData("""{"type":4,"data":{"content":"}""", false)]
    [InlineData("""{"type":5}{"type":5}""", false)]
    [InlineData("not json}", false)]
    public void IsComplete_JsonWithoutALength_IsOneWholeValue(string body, bool expected) =>
        Assert.Equal(expected, InteractionResponseBody.IsComplete(Headers("application/json"), Encoding.UTF8.GetBytes(body)));

    [Theory]
    [InlineData(0, "", true)]
    [InlineData(10, """{"type":5""", false)]
    [InlineData(10, """{"type":5}""", true)]
    [InlineData(12, """{"type":5}""", false)]
    public void IsComplete_ContentLength_Decides(long length, string body, bool expected)
    {
        var headers = Headers("application/json");
        headers.ContentLength = length;

        Assert.Equal(expected, InteractionResponseBody.IsComplete(headers, Encoding.UTF8.GetBytes(body)));
    }

    [Fact]
    public async Task IsComplete_MultipartOfNetCord_OnlyAtItsClosingDelimiter()
    {
        var message = new InteractionMessageProperties
        {
            Content = "Panel",
            Attachments = [new AttachmentProperties("notes.json", new MemoryStream("""{"type":5}"""u8.ToArray()))],
        };
        using var content = InteractionCallback.Message(message).Serialize();
        var body = await content.ReadAsByteArrayAsync(Ct);
        var headers = Headers(content.Headers.ContentType!.ToString());
        var end = body.AsSpan().TrimEnd("\r\n"u8).Length;

        Assert.True(InteractionResponseBody.IsComplete(headers, body));
        Assert.All(Enumerable.Range(0, end), length => Assert.False(InteractionResponseBody.IsComplete(headers, body.AsSpan(0, length))));
    }

    private static HttpContentHeaders Headers(string contentType)
    {
        // A stream that cannot seek has no computed length, as the body of a TestServer.
        var headers = new StreamContent(new UnseekableStream()).Headers;
        headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return headers;
    }

    private sealed class UnseekableStream : MemoryStream
    {
        public override bool CanSeek => false;
    }
}
