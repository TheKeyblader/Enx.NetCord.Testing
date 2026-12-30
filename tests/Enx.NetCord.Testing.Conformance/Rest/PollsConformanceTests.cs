using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.Conformance.Contract;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Polls driven through the real NetCord <see cref="RestClient"/>: the poll routes, the poll object of a message on the routes that show one,
/// and the poll result message (<c>developers/resources/poll.mdx</c> and <c>message.mdx</c>), with every response checked against the OpenAPI
/// contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class PollsConformanceTests
{
    private const string Voters = "GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}";
    private const string Expire = "POST /channels/{channel_id}/polls/{message_id}/expire";
    private const string Send = "POST /channels/{channel_id}/messages";
    private const string GetOne = "GET /channels/{channel_id}/messages/{message_id}";
    private const string List = "GET /channels/{channel_id}/messages";
    private const string Pins = "GET /channels/{channel_id}/messages/pins";
    private const string Execute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string GetWebhookMessage = "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string Callback = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string GetOriginal = "GET /webhooks/{webhook_id}/{webhook_token}/messages/@original";

    private static readonly DateTimeOffset Start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MessagePollProperties Poll() =>
        new(
            new MessagePollMediaProperties { Text = "Best?" },
            [
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "B" }),
            ]
        );

    private static JsonElement LastResponse(FakeDiscord discord) => discord.Recorded.Requests[^1].ResponseBody!.Value;

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];

    private static (int Id, int Count, bool MeVoted)[] Counts(MessagePoll poll) =>
        [.. poll.Results!.Answers.Select(count => (count.AnswerId, count.Count, count.MeVoted))];

    private static (int Id, int Count, bool MeVoted)[] NoCounts => [];

    [Fact]
    [Parity(Send)]
    [Parity(GetOne)]
    public async Task GetMessageAsync_OpenPollWithoutVotes_HasTheDocumentedPollObject()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var blob = guild.Emoji("blob");
        using var rest = discord.CreateRestClient();
        var poll = new MessagePollProperties(
            new MessagePollMediaProperties { Text = "Best?" },
            [
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "Tea", Emoji = EmojiProperties.Standard("🍵") }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "Blob", Emoji = EmojiProperties.Custom(blob) }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "None" }),
            ]
        );
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = poll }, cancellationToken: Ct);

        var read = (await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct)).Poll!;

        // poll.mdx, « Poll Object Structure »; the duration defaults to 24 hours.
        Assert.Equal("Best?", read.Question.Text);
        Assert.Null(read.Question.Emoji);
        Assert.Equal(Start.AddHours(24), read.ExpiresAt);
        Assert.False(read.AllowMultiselect);
        Assert.Equal(MessagePollLayoutType.Default, read.LayoutType);
        Assert.Equal([1, 2, 3], read.Answers.Select(answer => answer.AnswerId));
        Assert.Equal(["Tea", "Blob", "None"], read.Answers.Select(answer => answer.PollMedia.Text));
        Assert.Equal((null, "🍵"), (read.Answers[0].PollMedia.Emoji!.Id, read.Answers[0].PollMedia.Emoji!.Name));
        // The name of a custom emoji may be missing: the fake does not look it up (UR-233, PAR-POLL-01). "blob" is a static emoji.
        var custom = read.Answers[1].PollMedia.Emoji!;
        Assert.Equal(blob, custom.Id);
        Assert.True(custom.Name is null or "blob", $"Unexpected emoji name '{custom.Name}'.");
        Assert.False(custom.Animated);
        Assert.Null(read.Answers[2].PollMedia.Emoji);
        Assert.False(read.Results!.IsFinalized);
        Assert.Equal(NoCounts, Counts(read));

        var wire = LastResponse(discord).GetProperty("poll");
        Assert.Equal(["allow_multiselect", "answers", "expiry", "layout_type", "question", "results"], Names(wire));
        Assert.Equal(["text"], Names(wire.GetProperty("question")));
        Assert.Equal(["answer_counts", "is_finalized"], Names(wire.GetProperty("results")));
        ContractAssert.Conforms(discord, Send, GetOne);
    }

    [Theory]
    [Parity(GetOne)]
    [Parity(List)]
    [Parity(Pins)]
    [Parity(Expire)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Poll_WithVotesThenEnded_IsTheSameObjectOnEveryRouteThatShowsTheMessage(bool ended)
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var poll = new MessagePollProperties(
            new MessagePollMediaProperties { Text = "Best?" },
            [
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "B" }),
                new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "C" }),
            ]
        )
        {
            AllowMultiselect = true,
            DurationInHours = 2,
        };
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = poll }, cancellationToken: Ct);
        await rest.PinMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        general.Vote(sent.Id, 1, alice);
        general.Vote(sent.Id, 2, alice);
        general.Vote(sent.Id, 2, bob);
        clock.Advance(TimeSpan.FromMinutes(5));
        RestMessage? expired = null;
        string? expiredWire = null;
        if (ended)
        {
            expired = await rest.EndMessagePollAsync(general.Id, sent.Id, cancellationToken: Ct);
            expiredWire = LastResponse(discord).GetProperty("poll").GetRawText();
        }

        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        var wire = LastResponse(discord).GetProperty("poll").GetRawText();
        var listed = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Single(message => message.Id == sent.Id);
        var listedWire = LastResponse(discord)
            .EnumerateArray()
            .Single(message => message.GetProperty("id").GetString() == ThreadShape.Id(sent.Id))
            .GetProperty("poll")
            .GetRawText();
        var pinned = Assert.Single(await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct)).Message;
        var pinnedWire = LastResponse(discord).GetProperty("items")[0].GetProperty("message").GetProperty("poll").GetRawText();

        // poll.mdx, « Poll Results Object »: an answer without a vote has no entry; the final tally is told by is_finalized.
        Assert.Equal([(1, 1, false), (2, 2, false)], Counts(read.Poll!));
        Assert.Equal(ended, read.Poll!.Results!.IsFinalized);
        // Hypothesis, UR-233: ending a poll early moves its expiry to the instant of the request.
        Assert.Equal(ended ? Start.AddMinutes(5) : Start.AddHours(2), read.Poll.ExpiresAt);
        Assert.Null(read.EditedAt);
        Assert.Equal(Counts(read.Poll), Counts(listed.Poll!));
        Assert.Equal(Counts(read.Poll), Counts(pinned.Poll!));
        Assert.Equal(wire, listedWire);
        Assert.Equal(wire, pinnedWire);
        if (ended)
        {
            Assert.Equal(wire, expiredWire);
            Assert.Equal(Counts(read.Poll), Counts(expired!.Poll!));
        }

        ContractAssert.Conforms(discord, ended ? [Send, GetOne, List, Pins, Expire] : [Send, GetOne, List, Pins]);
    }

    [Theory]
    [Parity(Expire)]
    [Parity(List)]
    [Parity(GetOne)]
    [InlineData("winner")]
    [InlineData("custom")]
    [InlineData("tie")]
    [InlineData("none")]
    public async Task EndMessagePollAsync_PostsAPollResultMessageThatReferencesThePoll(string scenario)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var blob = guild.Emoji("blob");
        using var rest = discord.CreateRestClient();
        var emoji = scenario == "custom" ? EmojiProperties.Custom(blob) : EmojiProperties.Standard("🍵");
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Poll = new MessagePollProperties(
                    new MessagePollMediaProperties { Text = "Best?" },
                    [
                        new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "Tea", Emoji = emoji }),
                        new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "Coffee" }),
                    ]
                ),
            },
            cancellationToken: Ct
        );
        if (scenario != "none")
        {
            general.Vote(sent.Id, 1, alice);
            general.Vote(sent.Id, scenario == "tie" ? 2 : 1, bob);
        }

        await rest.EndMessagePollAsync(general.Id, sent.Id, cancellationToken: Ct);

        var newest = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct))[0];
        var result = await rest.GetMessageAsync(general.Id, newest.Id, cancellationToken: Ct);

        // message.mdx, « Poll result messages »: type 46, the author of the poll, mentioned, a reference to the poll with its guild.
        Assert.Equal(MessageType.PollResult, result.Type);
        Assert.Equal(sent.Author.Id, result.Author.Id);
        Assert.Equal([sent.Author.Id], result.MentionedUsers.Select(user => user.Id));
        Assert.Equal(
            (MessageReferenceType.Reply, sent.Id, general.Id, (ulong?)guild.Id),
            (
                result.MessageReference!.Type,
                result.MessageReference.MessageId,
                result.MessageReference.ChannelId,
                result.MessageReference.GuildId
            )
        );
        Assert.Null(result.Poll);
        var embed = Assert.Single(result.Embeds);
        Assert.Equal(EmbedType.PollResult, embed.Type);

        // message.mdx, « Poll Result Embed Fields ». Hypothesis, UR-233: the values as written here, no victor without a sole winner.
        Dictionary<string, string> expected = new()
        {
            ["poll_question_text"] = "Best?",
            ["victor_answer_votes"] = scenario switch
            {
                "tie" => "1",
                "none" => "0",
                _ => "2",
            },
            ["total_votes"] = scenario == "none" ? "0" : "2",
        };
        if (scenario is "winner" or "custom")
        {
            expected["victor_answer_id"] = "1";
            expected["victor_answer_text"] = "Tea";
            if (scenario == "winner")
            {
                expected["victor_answer_emoji_name"] = "🍵";
            }
            else
            {
                expected["victor_answer_emoji_id"] = ThreadShape.Id(blob);
            }
        }

        var fields = embed.Fields.ToDictionary(field => field.Name, field => field.Value);
        if (scenario == "custom")
        {
            // The name and the animation may be missing: the fake does not look them up (UR-233, PAR-POLL-01). "blob" is a static emoji.
            if (fields.Remove("victor_answer_emoji_name", out var name))
            {
                Assert.Equal("blob", name);
            }

            if (fields.Remove("victor_answer_emoji_animated", out var animated))
            {
                Assert.NotEqual("true", animated);
            }
        }

        Assert.Equal(expected, fields);

        var wire = LastResponse(discord);
        Assert.Equal(string.Empty, wire.GetProperty("content").GetString());
        Assert.False(wire.TryGetProperty("referenced_message", out _));
        Assert.Equal(["channel_id", "guild_id", "message_id", "type"], Names(wire.GetProperty("message_reference")));
        Assert.Equal(["fields", "type"], Names(wire.GetProperty("embeds")[0]));
        ContractAssert.Conforms(discord, Send, Expire, List, GetOne);
    }

    [Fact]
    [Parity(Expire)]
    [Parity(GetOne)]
    public async Task EndMessagePollAsync_InADM_PostsAResultWhoseReferenceHasNoGuild()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.Guild("Test").Member("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(dm.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        dm.Vote(sent.Id, 2, alice);

        var ended = await rest.EndMessagePollAsync(dm.Id, sent.Id, cancellationToken: Ct);
        var result = (await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct))[0];

        Assert.Equal([(2, 1, false)], Counts(ended.Poll!));
        Assert.Equal((MessageType.PollResult, sent.Id), (result.Type, result.MessageReference!.MessageId));
        Assert.Null(result.MessageReference.GuildId);
        ContractAssert.Conforms(discord, Send, Expire, List);
    }

    [Fact]
    [Parity(Execute)]
    [Parity(GetWebhookMessage)]
    public async Task GetWebhookMessageAsync_Poll_ShowsItsVotesThenItsEndWithAResultOfTheWebhook()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token!,
            new WebhookMessageProperties { Poll = Poll() },
            wait: true,
            cancellationToken: Ct
        );
        general.Vote(sent!.Id, 1, alice);

        var open = await rest.GetWebhookMessageAsync(webhook.Id, webhook.Token!, sent.Id, cancellationToken: Ct);
        general.EndPoll(sent.Id);
        var ended = await rest.GetWebhookMessageAsync(webhook.Id, webhook.Token!, sent.Id, cancellationToken: Ct);
        var result = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct))[0];

        Assert.Equal([(1, 1, false)], Counts(open.Poll!));
        Assert.False(open.Poll!.Results!.IsFinalized);
        Assert.Equal([(1, 1, false)], Counts(ended.Poll!));
        Assert.True(ended.Poll!.Results!.IsFinalized);
        // Hypothesis, UR-233: the result of the poll of a webhook is a message of that webhook, which mentions nobody.
        Assert.Equal((MessageType.PollResult, (ulong?)webhook.Id), (result.Type, result.WebhookId));
        Assert.Empty(result.MentionedUsers);
        ContractAssert.Conforms(discord, Execute, GetWebhookMessage, List);
    }

    [Fact]
    [Parity(Callback)]
    [Parity(GetOriginal)]
    [Parity(GetWebhookMessage)]
    public async Task GetResponseAsync_AndFollowupWithAPoll_ShowTheirVotesThenTheirEnd()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        Interaction interaction = null!;
        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                {
                    interaction = i;
                    return i.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Poll = Poll() }),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );
        var response = await interaction.GetResponseAsync(cancellationToken: Ct);
        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Poll = Poll() },
            cancellationToken: Ct
        );
        general.Vote(response.Id, 1, alice);
        general.Vote(followup.Id, 2, alice);

        var original = await interaction.GetResponseAsync(cancellationToken: Ct);
        general.EndPoll(followup.Id);
        var ended = await interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct);

        Assert.Equal([(1, 1, false)], Counts(original.Poll!));
        Assert.False(original.Poll!.Results!.IsFinalized);
        Assert.Equal([(2, 1, false)], Counts(ended.Poll!));
        Assert.True(ended.Poll!.Results!.IsFinalized);
        ContractAssert.Conforms(discord, Callback, GetOriginal, Execute, GetWebhookMessage);
    }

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
    public async Task GetMessagePollAnswerVotersAsync_PagesOfAnEndedPollAndAnUnknownAnswer_ConformToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        ulong[] members = [guild.Member("alice"), guild.Member("bob"), guild.Member("carol")];
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Poll = Poll() }, cancellationToken: Ct);
        foreach (var member in members)
        {
            general.Vote(sent.Id, 1, member);
        }

        general.EndPoll(sent.Id);

        var voters = await rest.GetMessagePollAnswerVotersAsync(general.Id, sent.Id, 1, new() { BatchSize = 2 }).ToListAsync(Ct);
        // Hypothesis, UR-233: an answer the poll does not have has no voter.
        var unknown = await rest.GetMessagePollAnswerVotersAsync(general.Id, sent.Id, 9).ToListAsync(Ct);

        // poll.mdx, « Get Answer Voters »: { "users": [...] }, paged by `after` and `limit`.
        Assert.Equal(members, voters.Select(voter => voter.Id));
        Assert.Equal(["alice", "bob", "carol"], voters.Select(voter => voter.Username));
        Assert.Empty(unknown);
        var pages = discord.Recorded.Requests.Where(request => $"{request.Method} {request.RouteTemplate}" == Voters).ToArray();
        Assert.All(pages, page => Assert.Equal(["users"], Names(page.ResponseBody!.Value)));
        Assert.Contains(pages, page => page.Query.Any(pair => pair.Key == "after" && pair.Value == ThreadShape.Id(members[1])));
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
