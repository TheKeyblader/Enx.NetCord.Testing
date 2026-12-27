using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The edit of a reply to someone else (ADR 0015, amendment 15G, section 3): the answers of Discord are judged, whatever their route
/// and their shape, and only an inert edit leaves.
/// </summary>
public sealed partial class GuardExceptionTests
{
    // A message that cites a message the run did not create: $Message is the one that is edited.
    private static string ReplyToAnother =>
        $$$"""{"id":"{{{Message}}}","message_reference":{"message_id":"{{{Outsider}}}","channel_id":"{{{Temp}}}"}}""";

    private const string PlainEdit = """{"content":"x"}""";

    private static string InertEdit => $$$"""{"content":"x",{{{Inert}}}}""";

    private static async Task<Rig> AnsweredAsync(string method, string route, string answer, string? body = null)
    {
        var rig = new Rig { Reply = answer };
        var path = route
            .Replace("{g}", Ids.G1, StringComparison.Ordinal)
            .Replace("{c}", Temp, StringComparison.Ordinal)
            .Replace("{m}", Message, StringComparison.Ordinal)
            .Replace("{a}", Ids.App, StringComparison.Ordinal)
            .Replace("{t}", Token, StringComparison.Ordinal);
        await rig.SentAsync(HttpMethod.Parse(method), path, body);
        rig.Reply = "{}";
        return rig;
    }

    private static async Task AssertOnlyAnInertEditLeavesAsync(Rig rig)
    {
        var refusal = await rig.RefusedAsync(HttpMethod.Patch, Edit, PlainEdit);
        Assert.Contains("of a reply to someone else", refusal, StringComparison.Ordinal);

        await rig.SentAsync(HttpMethod.Patch, Edit, InertEdit);
    }

    // The message itself: a root.
    [Fact]
    public async Task Reply_AsTheRootOfAnAnswer_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(await AnsweredAsync("GET", "/channels/{c}/messages/{m}", ReplyToAnother));

    [Fact]
    public async Task Reply_AsAnEntryOfAList_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync("GET", "/channels/{c}/messages", $$$"""[{"id":"1"},{{{ReplyToAnother}}}]""")
        );

    [Fact]
    public async Task Reply_InAListOfPins_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync("GET", "/channels/{c}/messages/pins", $$$"""{"items":[{"pinned_at":"x","message":{{{ReplyToAnother}}}}]}""")
        );

    // The initial response to a message command: Discord itself puts the reference, towards the message of the command.
    [Fact]
    public async Task Reply_AsTheMessageOfACallbackResponse_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync(
                "POST",
                "/interactions/{a}/{t}/callback",
                $$$"""{"interaction":{"id":"1"},"resource":{"type":4,"message":{{{ReplyToAnother}}}}}""",
                """{"type":4,"data":{"content":"x","allowed_mentions":{"parse":[]}}}"""
            )
        );

    [Fact]
    public async Task Reply_AsTheMessageOfAForumPost_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync("POST", "/channels/{c}/threads", $$$"""{"id":"1","message":{{{ReplyToAnother}}}}""")
        );

    // The message that holds it cites a message of nobody: only the referenced one is a reply.
    [Fact]
    public async Task Reply_AsAReferencedMessage_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync("GET", "/channels/{c}/messages", $$$"""[{"id":"1","referenced_message":{{{ReplyToAnother}}}}]""")
        );

    [Fact]
    public async Task Reply_InTheResultOfASearch_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync("GET", "/guilds/{g}/messages/search", $$$"""{"total_results":1,"messages":[[{{{ReplyToAnother}}}]]}""")
        );

    [Fact]
    public async Task Reply_DeeperThanAnyKnownShape_IsKept() =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync("GET", "/channels/{c}", $$$"""{"a":{"b":[[{"c":{"d":{{{ReplyToAnother}}}}}]]}}""")
        );

    [Theory]
    [InlineData("""{"id":"{m}","message_reference":null}""")]
    [InlineData("""{"id":"{m}","message_reference":{}}""")]
    [InlineData("""{"id":"{m}","message_reference":{"message_id":"{own}","channel_id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","message_reference":{"type":1,"message_id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","message_reference":{"message_id":"{own}"},"message_reference":{"message_id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","message_reference":{"message_id":"{own}","message_id":"{o}"}}""")]
    public async Task Reply_InAnyFormThatDoesNotTargetAMessageOfTheBot_IsKept(string answer)
    {
        const string Own = "700000000000000005";
        var rig = await WithAMessageOfTheBotAsync($$$"""{"id":"{{{Own}}}","author":{"id":"{{{Ids.Bot}}}"}}""");
        rig.Reply = answer
            .Replace("{m}", Message, StringComparison.Ordinal)
            .Replace("{own}", Own, StringComparison.Ordinal)
            .Replace("{o}", Outsider, StringComparison.Ordinal);
        await rig.SentAsync(HttpMethod.Get, Edit);
        rig.Reply = "{}";

        await AssertOnlyAnInertEditLeavesAsync(rig);
    }

    // Through the handler, journal included: a string that cannot be decoded stops neither the guard nor the entry.
    [Theory]
    [InlineData("""{"id":"{m}","content":"\ud800","message_reference":{"message_id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","\ud800":1,"message_reference":{"message_id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","message_reference":{"message_id":"\ud800"}}""")]
    public async Task Reply_InAnAnswerWithAStringThatCannotBeDecoded_IsKept(string answer) =>
        await AssertOnlyAnInertEditLeavesAsync(
            await AnsweredAsync(
                "GET",
                "/channels/{c}/messages/{m}",
                answer.Replace("{m}", Message, StringComparison.Ordinal).Replace("{o}", Outsider, StringComparison.Ordinal)
            )
        );

    [Fact]
    public async Task Reply_UnderAToken_KeepsTheTokenToo()
    {
        var rig = await AnsweredAsync("GET", "/webhooks/{a}/{t}/messages/@original", ReplyToAnother);

        await rig.RefusedAsync(HttpMethod.Patch, Original, PlainEdit);
        await rig.RefusedAsync(HttpMethod.Patch, Edit, PlainEdit);
        await rig.SentAsync(HttpMethod.Patch, Original, InertEdit);
        AssertHoldsNowhere(rig.Policy, Token);
    }

    // A callback that updates a message does not name it.
    [Fact]
    public async Task Reply_OnceRead_MakesALiveUpdateOfAComponentRefused()
    {
        var rig = await AnsweredAsync("GET", "/channels/{c}/messages/{m}", ReplyToAnother);

        await rig.RefusedAsync(HttpMethod.Post, Callback, """{"type":7,"data":{"content":"x","allowed_mentions":{"parse":["users"]}}}""");
    }

    [Fact]
    public async Task Reply_IsKeptForTheWholeLaunch()
    {
        var rig = await AnsweredAsync("GET", "/channels/{c}/messages/{m}", ReplyToAnother);

        rig.Policy.BeginScenario();

        await AssertOnlyAnInertEditLeavesAsync(rig);
    }

    // The reply of the bot to its own message is not kept: its edit leaves as it is written (row 12).
    [Theory]
    [InlineData("""{"id":"{r}","message_reference":{"message_id":"{m}"}}""")]
    [InlineData("""{"id":"{r}","message_reference":{"type":0,"message_id":"{m}","channel_id":"{c}"},"referenced_message":{"id":"{m}"}}""")]
    public async Task Reply_ToItself_IsEditedAsItIsWritten(string answer)
    {
        const string Reply = "700000000000000006";
        var rig = await WithAMessageOfTheBotAsync();
        rig.Policy.AllowCaptured(Reply);
        rig.Reply = answer
            .Replace("{r}", Reply, StringComparison.Ordinal)
            .Replace("{m}", Message, StringComparison.Ordinal)
            .Replace("{c}", Temp, StringComparison.Ordinal);
        await rig.PostAsync(Cites, SelfReply);
        rig.Reply = "{}";

        var path = $"/channels/{Temp}/messages/{Reply}";
        await rig.SentAsync(HttpMethod.Patch, path, PlainEdit);
        await rig.SentAsync(HttpMethod.Patch, path, """{"content":"x","allowed_mentions":{"parse":["users"]}}""");
        await rig.RefusedAsync(HttpMethod.Patch, path, $$"""{"content":"{{Mention}}"}""");
    }

    // Row 11 still holds for a reply to itself whose sent text had a mention, which only an inert, ordinary reply can have.
    [Fact]
    public async Task Reply_ToItselfWithAMentionInItsText_NeedsAnInertEdit()
    {
        var rig = await WithAMessageOfTheBotAsync();
        rig.Reply = $$$"""{"id":"{{{Outsider}}}","message_reference":{"message_id":"{{{Message}}}"}}""";
        await rig.PostAsync($$$"""{"content":"{{{Mention}}}","message_reference":{"message_id":"{{{Message}}}"},{{{Inert}}}}""");

        await rig.RefusedAsync(HttpMethod.Patch, $"/channels/{Temp}/messages/{Outsider}", PlainEdit);
        await rig.SentAsync(HttpMethod.Patch, $"/channels/{Temp}/messages/{Outsider}", InertEdit);
    }
}
