using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// A body whose strings are not Unicode text (bytes that are not UTF-8, or an escaped surrogate without its pair) is refused like any body that
/// is not JSON, and the journal stays usable afterwards (hypothesis, UR-162). The raw bodies go through <c>RestClient.SendRequestAsync</c>.
/// </summary>
public sealed class InvalidUnicodeBodyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Latin-1 maps each char below U+0100 to the byte of the same value, so a literal spells the exact bytes of a body.
    private static byte[] Bytes(string latin1) => Encoding.Latin1.GetBytes(latin1);

    private static ByteArrayContent Content(byte[] bytes, string contentType = "application/json")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return content;
    }

    private static async Task<RestException> SendRefusedAsync(
        RestClient rest,
        HttpMethod method,
        HttpContent content,
        FormattableString route
    )
    {
        using (content)
        {
            return await Assert.ThrowsAsync<RestException>(async () =>
            {
                await using var stream = await rest.SendRequestAsync(method, content, route, cancellationToken: Ct);
            });
        }
    }

    private static void AssertInvalidJson(RestException exception)
    {
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50109, exception.Error!.Code);
    }

    [Theory]
    [Parity("50109")]
    [Parity("POST /channels/{channel_id}/messages")]
    [InlineData("{\"content\":\"a\u00FF\"}")] // a byte that never appears in UTF-8
    [InlineData("{\"content\":\"\u0080\"}")] // a continuation byte without a lead byte
    [InlineData("{\"content\":\"\u00C0\u00AF\"}")] // an overlong encoding
    [InlineData("{\"content\":\"\u00E2\u0082\"}")] // a truncated sequence
    [InlineData("{\"content\":\"\u00ED\u00A0\u0080\"}")] // a surrogate encoded in UTF-8 bytes
    [InlineData("{\"content\":\"hi\",\"ignored\":\"\u00FF\"}")] // in a property no route reads
    [InlineData("{\"\u00FF\":1}")] // in a property name
    [InlineData("{\"content\":\"\\ud800\"}")] // a lone high surrogate, escaped
    [InlineData("{\"content\":\"a\\udc00b\"}")] // a lone low surrogate
    [InlineData("{\"content\":\"\\ud800\\u0041\"}")] // a high surrogate followed by another character
    [InlineData("{\"content\":\"\\ud800\\ud800\"}")] // two high surrogates
    [InlineData("{\"content\":\"\\\\\\ud800\"}")] // an escaped backslash, then a real lone surrogate
    [InlineData("{\"content\":\"\\ud800\\n\"}")] // a high surrogate followed by a two byte escape
    [InlineData("{\"content\":\"hi\",\"embeds\":[{\"title\":\"\\uDFFF\"}]}")] // nested, upper case
    [InlineData("{\"\\ud800\":1}")] // in a property name
    [InlineData("{\"content\":\"hi\",\"\\ud800ontent\":1}")] // a property name that a lookup would have to decode
    public async Task SendMessage_BodyThatIsNotUnicodeText_Returns50109AndCreatesNothing(string latin1)
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRefusedAsync(rest, HttpMethod.Post, Content(Bytes(latin1)), $"/channels/{channel.Id}/messages");

        AssertInvalidJson(exception);
        Assert.Empty(await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity("50109")]
    public async Task Recorded_AfterARefusedInvalidBody_KeepsTheJournalAndTheAssertionsUsable()
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        await SendRefusedAsync(rest, HttpMethod.Post, Content(Bytes("{\"content\":\"a\u00FF\"}")), $"/channels/{channel.Id}/messages");
        await SendRefusedAsync(rest, HttpMethod.Post, Content(Bytes("{\"content\":\"\\ud800\"}")), $"/channels/{channel.Id}/messages");

        Assert.Equal(2, discord.Recorded.Requests.Count);
        Assert.All(discord.Recorded.Requests, request =>
        {
            Assert.Null(request.RequestBody);
            Assert.Equal(HttpStatusCode.BadRequest, request.StatusCode);
            Assert.Equal(50109, request.ResponseBody!.Value.GetProperty("code").GetInt32());
        });
        discord.Recorded.ShouldHaveRequested($"POST /channels/{channel.Id}/messages");
        discord.Recorded.ShouldNotHaveRequested($"GET /channels/{channel.Id}");

        var failure = Assert.Throws<FakeDiscordAssertionException>(() =>
            discord.Recorded.ShouldNotHaveRequested($"POST /channels/{channel.Id}/messages")
        );
        Assert.Contains($"/channels/{channel.Id}/messages", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Parity("50109")]
    [Parity("POST /channels/{channel_id}/messages")]
    [InlineData("{\"content\":\"a\u00FF\"}")]
    [InlineData("{\"content\":\"\\ud800\"}")]
    public async Task SendMessage_MultipartPayloadThatIsNotUnicodeText_Returns50109AndRecordsNoBody(string payload)
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var multipart = Bytes(
            "--b\r\nContent-Disposition: form-data; name=\"payload_json\"\r\nContent-Type: application/json\r\n\r\n"
                + payload
                + "\r\n--b--\r\n"
        );

        var exception = await SendRefusedAsync(
            rest,
            HttpMethod.Post,
            Content(multipart, "multipart/form-data; boundary=b"),
            $"/channels/{channel.Id}/messages"
        );

        AssertInvalidJson(exception);
        Assert.Null(Assert.Single(discord.Recorded.Requests).RequestBody);
        Assert.Empty(await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity("50109")]
    public async Task SendMessage_MultipartFileThatIsNotUtf8_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            channel.Id,
            new MessageProperties { Attachments = [new AttachmentProperties("data.bin", new MemoryStream([0xFF, 0xFE, 0x80]))] },
            cancellationToken: Ct
        );

        Assert.Equal(3, Assert.Single(message.Attachments).Size);
        Assert.NotNull(Assert.Single(discord.Recorded.Requests).RequestBody);
    }

    // A route that reads the body with its own reader, not the message readers: the refusal is decided for every route in the same place.
    [Theory]
    [Parity("50109")]
    [InlineData("{\"name\":\"a\u00FF\"}")]
    [InlineData("{\"name\":\"\\ud800\"}")]
    public async Task CreateGuildRole_BodyThatIsNotUnicodeText_Returns50109(string latin1)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0); // @everyone is the only role
        using var rest = discord.CreateRestClient();

        var exception = await SendRefusedAsync(rest, HttpMethod.Post, Content(Bytes(latin1)), $"/guilds/{guild.Id}/roles");

        AssertInvalidJson(exception);
        // Only @everyone, which has the ID of the guild.
        Assert.Equal(guild.Id, Assert.Single(await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct)).Id);
    }

    // The channel of the route is resolved before the body is read, as for any malformed body.
    [Fact]
    [Parity("10003")]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessage_BodyThatIsNotUnicodeTextToAnUnknownChannel_Returns10003()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await SendRefusedAsync(
            rest,
            HttpMethod.Post,
            Content(Bytes("{\"content\":\"a\u00FF\"}")),
            $"/channels/{1UL}/messages"
        );

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(10003, exception.Error!.Code);
    }

    [Theory]
    [Parity("50109")]
    [Parity("POST /interactions/{interaction_id}/{interaction_token}/callback")]
    [InlineData("{\"type\":4,\"data\":{\"content\":\"a\u00FF\"}}")]
    [InlineData("{\"type\":4,\"data\":{\"content\":\"\\ud800\"}}")]
    [InlineData("{\"\\ud800ype\":1,\"type\":4}")]
    [InlineData("{\"type\":4,\"\u00FF\":1}")]
    public async Task SendInteractionResponse_BodyThatIsNotUnicodeText_Returns50109AndKeepsTheRefusal(string latin1)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async interaction =>
                {
                    var exception = await SendRefusedAsync(
                        rest,
                        HttpMethod.Post,
                        Content(Bytes(latin1)),
                        $"/interactions/{interaction.Id}/{interaction.Token}/callback"
                    );
                    AssertInvalidJson(exception);
                },
                cancellationToken: Ct
            );

        var refused = Assert.Single(result.RejectedCallbacks);
        Assert.Null(refused.Type);
        Assert.Equal(50109, refused.ErrorCode);
        Assert.Null(Assert.Single(result.Requests).RequestBody);
        Assert.Null(result.Response);
    }

    [Theory]
    [Parity("50109")]
    [Parity("POST /channels/{channel_id}/messages")]
    [InlineData("héllo 😀 漢字 \uFFFD")]
    [InlineData("\uD7FF\uE000")] // the code points around the surrogate range
    public async Task SendMessage_MultiByteUtf8_IsAcceptedAndRecorded(string text)
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var content = Content(Encoding.UTF8.GetBytes($$"""{"content":"{{text}}"}"""));

        await using (await rest.SendRequestAsync(HttpMethod.Post, content, $"/channels/{channel.Id}/messages", cancellationToken: Ct)) { }

        var message = Assert.Single(await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct));
        Assert.Equal(text, message.Content);
        Assert.Equal(text, discord.Recorded.Requests[0].RequestBody!.Value.GetProperty("content").GetString());
    }

    [Theory]
    [Parity("50109")]
    [InlineData("""{"content":"\ud83d\ude00"}""", "😀")] // a pair, as NetCord writes an emoji
    [InlineData("""{"content":"\uD83D\uDE00"}""", "😀")]
    [InlineData("""{"content":"\\ud800"}""", "\\ud800")] // an escaped backslash, not a surrogate
    [InlineData("""{"content":"\u00e9\n\"\\"}""", "é\n\"\\")]
    public async Task SendMessage_EscapesThatDecodeToText_AreAccepted(string json, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var content = Content(Encoding.UTF8.GetBytes(json));

        await using (await rest.SendRequestAsync(HttpMethod.Post, content, $"/channels/{channel.Id}/messages", cancellationToken: Ct)) { }

        Assert.Equal(expected, Assert.Single(await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct)).Content);
        Assert.Equal(expected, discord.Recorded.Requests[0].RequestBody!.Value.GetProperty("content").GetString());
    }

    // NetCord's serializer replaces a lone surrogate of a C# string by U+FFFD: a bot that uses it never sends one.
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_LoneSurrogateInAString_IsSentAsTheReplacementCharacter()
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(channel.Id, new MessageProperties { Content = "a\uD800b" }, cancellationToken: Ct);

        Assert.Equal("a\uFFFDb", message.Content);
        Assert.Equal(JsonValueKind.String, discord.Recorded.Requests[0].RequestBody!.Value.GetProperty("content").ValueKind);
    }
}
