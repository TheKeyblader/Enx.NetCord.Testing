using System.Net;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The <c>poll</c> of an edit through the token of an incoming webhook (M4-REST-06C): its form is judged by the reader the edits of an
/// interaction share, then it is ignored, since no message of a webhook is a deferred response (hypothesis P4, UR-233).
/// </summary>
public sealed class WebhookPollEditTests
{
    private const string EditRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string ValidPoll = """{"question":{"text":"Best?"},"answers":[{"poll_media":{"text":"A"}}]}""";

    [Theory]
    [Parity(EditRoute)]
    [Parity("50035")]
    [InlineData("""{"content":"new","poll":{"question":{"text":"Q"},"answers":[]}}""", "poll.answers", "BASE_TYPE_BAD_LENGTH")]
    [InlineData(
        """{"flags":32768,"content":"","components":[{"type":10,"content":"v2"}],"poll":""" + ValidPoll + "}",
        "poll",
        "MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2"
    )]
    [InlineData("""{"content":"new","poll":""" + ValidPoll + "}", null, null)]
    public async Task ModifyWebhookMessage_WithAPoll_IsJudgedThenIgnored(string json, string? path, string? code)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await rest.ExecuteWebhookAsync(webhook.Id, webhook.Token!, "old", wait: true, cancellationToken: Ct);

        if (path is null)
        {
            using var _ = await SendRawAsync(rest, HttpMethod.Patch, $"/webhooks/{webhook.Id}/{webhook.Token}/messages/{sent!.Id}", json);
        }
        else
        {
            var error = await SendRawFailingAsync(
                rest,
                HttpMethod.Patch,
                $"/webhooks/{webhook.Id}/{webhook.Token}/messages/{sent!.Id}",
                json
            );
            AssertError(error, HttpStatusCode.BadRequest, 50035);
            Assert.Equal(code, Assert.Single(FieldErrors(error, path.Split('.'))).Code);
        }

        var message = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal(path is null ? "new" : "old", message.Content);
        Assert.Null(message.Poll);
        Assert.Empty(discord.State.FindOpenPolls());
    }
}
