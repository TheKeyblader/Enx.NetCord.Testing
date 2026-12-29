using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The <c>poll</c> of a new message (M1-REST-03D): validated, stored and written by every path that shows the message, which is never
/// modified afterwards (M4-REST-06A). The 55-character bound, the required fields and the empty emoji are hypotheses, to confirm with
/// UR-104; the refusal of a modification with UR-233.
/// </summary>
public sealed class PollMessageTests
{
    private static MessagePollMediaProperties Text(string text) => new() { Text = text };

    private static MessagePollProperties Poll(string question, params string[] answers) =>
        new(Text(question), answers.Select(answer => new MessagePollAnswerProperties(Text(answer))));

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Poll_StoresItAndEveryReadShowsIt()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var poll = Poll("Best language?", "C#", "F#", "VB");
        poll.DurationInHours = 48;
        poll.AllowMultiselect = true;

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = poll }, cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        var listed = Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));

        foreach (var message in new[] { sent, read, listed })
        {
            var stored = Assert.IsType<MessagePoll>(message.Poll);
            Assert.Equal("Best language?", stored.Question.Text);
            Assert.Equal([1, 2, 3], stored.Answers.Select(answer => answer.AnswerId));
            Assert.Equal(["C#", "F#", "VB"], stored.Answers.Select(answer => answer.PollMedia.Text));
            Assert.True(stored.AllowMultiselect);
            Assert.Equal(MessagePollLayoutType.Default, stored.LayoutType);
            Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(48), stored.ExpiresAt);
            Assert.False(stored.Results!.IsFinalized);
            Assert.Empty(stored.Results.Answers);
        }

        Assert.Equal(string.Empty, sent.Content);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_PollAnswerWithATextAndAnEmptyEmoji_IsATextAnswer()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var sent = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A","emoji":{}}}]}}"""
        );

        var media = sent.RootElement.GetProperty("poll").GetProperty("answers")[0].GetProperty("poll_media");
        Assert.Equal("A", media.GetProperty("text").GetString());
        Assert.False(media.TryGetProperty("emoji", out _));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_PollWithDefaults_LastsADayWithoutMultiselect()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var sent = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A"}}]}}"""
        );

        var poll = sent.RootElement.GetProperty("poll");
        Assert.Equal("Q", poll.GetProperty("question").GetProperty("text").GetString());
        Assert.False(poll.GetProperty("allow_multiselect").GetBoolean());
        Assert.Equal(1, poll.GetProperty("layout_type").GetInt32());
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(24), poll.GetProperty("expiry").GetDateTimeOffset());
        Assert.Equal(0, poll.GetProperty("results").GetProperty("answer_counts").GetArrayLength());
        Assert.False(poll.GetProperty("results").GetProperty("is_finalized").GetBoolean());
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_PollAnswersWithEmojis_WritesThemWithBothIdAndName()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var poll = new MessagePollProperties(
            Text("Pick"),
            [
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "Up", Emoji = EmojiProperties.Standard("👍") }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Emoji = EmojiProperties.Custom(123456789) }),
            ]
        );

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = poll }, cancellationToken: Ct);

        var answers = sent.Poll!.Answers;
        Assert.Equal("👍", answers[0].PollMedia.Emoji!.Name);
        Assert.Null(answers[0].PollMedia.Emoji!.Id);
        Assert.Equal(123456789UL, answers[1].PollMedia.Emoji!.Id);
        Assert.Null(answers[1].PollMedia.Text);
    }

    // Every modification is refused, whatever the body (ADR 0021, § 3; hypothesis, UR-233): a flag alone, an empty body and the
    // conversion to Components V2, which message.mdx describes with `poll: null`, included.
    [Theory]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("520003")]
    [InlineData("""{"content":""}""")]
    [InlineData("""{"content":"hi"}""")]
    [InlineData("""{"flags":4}""")]
    [InlineData("{}")]
    [InlineData("""{"poll":{"question":{"text":"other"},"answers":[{"poll_media":{"text":"X"}}]}}""")]
    [InlineData("""{"flags":32768,"content":null,"poll":null,"components":[{"type":10,"content":"v2"}]}""")]
    public async Task SendRequest_PatchOfAPollMessage_Is520003AndChangesNothing(string body)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Vote!", Poll = Poll("Q", "A", "B") },
            cancellationToken: Ct
        );

        var refused = await Assert.ThrowsAsync<RestException>(async () =>
        {
            using var _ = await SendRawAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}/messages/{sent.Id}", body);
        });

        AssertError(refused, HttpStatusCode.BadRequest, 520003);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal(("Vote!", (DateTimeOffset?)null), (read.Content, read.EditedAt));
        Assert.Equal(2, read.Poll!.Answers.Count);
    }

    // The refusal is that of the message: it comes before the author, the permissions and the state of the thread.
    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("520003")]
    public async Task ModifyMessageAsync_PollOfAnotherUserInAnArchivedLockedThread_Is520003()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("talk", guild.Member("alice"));
        var message = thread.Message("", guild.Member("bob"), options: new() { Poll = Poll("Q", "A") });
        thread.Archive(locked: true);
        using var rest = discord.CreateRestClient();

        var refused = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.ModifyMessageAsync(thread.Id, message, o => o.Content = "x", cancellationToken: Ct)
        );

        AssertError(refused, HttpStatusCode.BadRequest, 520003);
    }

    [Fact]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("520003")]
    public async Task ModifyWebhookMessageAsync_PollOfAnIncomingWebhook_Is520003()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token!,
            new WebhookMessageProperties { Poll = Poll("Q", "A") },
            wait: true,
            cancellationToken: Ct
        );

        var refused = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.ModifyWebhookMessageAsync(webhook.Id, webhook.Token!, sent!.Id, o => o.Content = "x", cancellationToken: Ct)
        );

        AssertError(refused, HttpStatusCode.BadRequest, 520003);
        Assert.Equal(string.Empty, (await rest.GetMessageAsync(general.Id, sent!.Id, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_PollOnAnExpiredClock_ExpiresRelativeToTheFakeClock()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        clock.Advance(TimeSpan.FromHours(5));
        var poll = Poll("Q", "A");
        poll.DurationInHours = 3;

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = poll }, cancellationToken: Ct);

        Assert.Equal(Start.AddHours(8), sent.Poll!.ExpiresAt);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("10003")]
    public async Task SendMessageAsync_PollInAnUnknownChannel_Returns404AndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(123456789, new MessageProperties { Poll = Poll("Q", "A") }, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    [InlineData("""{"poll":5}""", "poll", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"poll":{"answers":[{"poll_media":{"text":"A"}}]}}""", "poll.question", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"poll":{"question":{},"answers":[{"poll_media":{"text":"A"}}]}}""", "poll.question.text", "BASE_TYPE_REQUIRED")]
    [InlineData(
        """{"poll":{"question":{"text":""},"answers":[{"poll_media":{"text":"A"}}]}}""",
        "poll.question.text",
        "BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData("""{"poll":{"question":{"text":5},"answers":[{"poll_media":{"text":"A"}}]}}""", "poll.question.text", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"poll":{"question":"Q","answers":[{"poll_media":{"text":"A"}}]}}""", "poll.question", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"poll":{"question":{"text":"Q"}}}""", "poll.answers", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"poll":{"question":{"text":"Q"},"answers":[]}}""", "poll.answers", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"poll":{"question":{"text":"Q"},"answers":"A"}}""", "poll.answers", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"poll":{"question":{"text":"Q"},"answers":[5]}}""", "poll.answers.0", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"poll":{"question":{"text":"Q"},"answers":[{}]}}""", "poll.answers.0.poll_media", "BASE_TYPE_REQUIRED")]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{}}]}}""",
        "poll.answers.0.poll_media.text",
        "BASE_TYPE_REQUIRED"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A"}},{"poll_media":{"text":""}}]}}""",
        "poll.answers.1.poll_media.text",
        "BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"emoji":{}}}]}}""",
        "poll.answers.0.poll_media.text",
        "BASE_TYPE_REQUIRED"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"emoji":{"id":null,"name":null}}}]}}""",
        "poll.answers.0.poll_media.text",
        "BASE_TYPE_REQUIRED"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A","emoji":{"id":"x"}}}]}}""",
        "poll.answers.0.poll_media.emoji.id",
        "NUMBER_TYPE_COERCE"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A"}}],"duration":0}}""",
        "poll.duration",
        "NUMBER_TYPE_MIN"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A"}}],"duration":769}}""",
        "poll.duration",
        "NUMBER_TYPE_MAX"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A"}}],"allow_multiselect":"maybe"}}""",
        "poll.allow_multiselect",
        "BOOLEAN_TYPE_CONVERT"
    )]
    [InlineData(
        """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A"}}],"layout_type":2}}""",
        "poll.layout_type",
        "ENUM_TYPE_COERCE"
    )]
    public async Task SendRequest_InvalidPoll_Returns50035AtThePathAndCreatesNothing(string body, string path, string code)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", body);

        Assert.Equal(code, FieldErrors(exception, path.Split('.')).First().Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendRequest_PollBounds_AcceptTheLimitsAndRefuseTheNextValue()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        static string Answer(string text) => "{\"poll_media\":{\"text\":\"" + text + "\"}}";
        static string Body(string question, string answers, string extra = "") =>
            "{\"poll\":{\"question\":{\"text\":\"" + question + "\"},\"answers\":[" + answers + "]" + extra + "}}";
        var tenAnswers = string.Join(
            ",",
            Enumerable.Range(0, 10).Select(i => Answer(i.ToString(System.Globalization.CultureInfo.InvariantCulture)))
        );
        var elevenAnswers = tenAnswers + "," + Answer("x");

        using var ok = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            Body(new string('q', 300), tenAnswers, ",\"duration\":768")
        );
        var tooMany = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", Body("Q", elevenAnswers));
        var longQuestion = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            Body(new string('q', 301), tenAnswers)
        );
        var longAnswer = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            Body("Q", Answer(new string('a', 56)))
        );
        using var longestAnswer = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            Body("Q", Answer(new string('a', 55)))
        );

        Assert.Equal(10, ok.RootElement.GetProperty("poll").GetProperty("answers").GetArrayLength());
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(tooMany, "poll", "answers")).Code);
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(longQuestion, "poll", "question", "text")).Code);
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(longAnswer, "poll", "answers", "0", "poll_media", "text")).Code);
        Assert.Equal(
            55,
            longestAnswer
                .RootElement.GetProperty("poll")
                .GetProperty("answers")[0]
                .GetProperty("poll_media")
                .GetProperty("text")
                .GetString()!
                .Length
        );
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_PollWithSeveralErrors_ReportsThemAllInOneResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            "{\"content\":\"" + new string('x', 2001) + "\",\"poll\":{\"question\":{},\"answers\":[],\"duration\":0}}"
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "content")).Code);
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, "poll", "question", "text")).Code);
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "poll", "answers")).Code);
        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(exception, "poll", "duration")).Code);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task CreateMessage_PollMessage_PublishesMessageCreatedWithThePoll()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll("Q", "A") }, cancellationToken: Ct);

        var created = Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal("Q", created.Message.Poll!.Question);
        Assert.Equal(1, Assert.Single(created.Message.Poll.Answers).AnswerId);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_SeededMessage_HasNoPoll()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var seeded = general.Message("plain", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        using var raw = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{seeded}");

        Assert.False(raw.RootElement.TryGetProperty("poll", out _));
        Assert.Equal(JsonValueKind.Object, raw.RootElement.ValueKind);
    }
}
