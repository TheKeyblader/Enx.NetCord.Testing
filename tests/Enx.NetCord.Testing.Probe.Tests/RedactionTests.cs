using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class RedactionTests
{
    [Fact]
    public void Sweep_RegisteredValue_IsReplacedEverywhere()
    {
        var redactor = new Redactor();
        var token = FakeTokens.Interaction();
        var alias = redactor.Register(token, "interaction-token");

        var line = redactor.Sweep($"{{\"path\":\"/interactions/1/{token}/callback\",\"again\":\"{token}\"}}");

        Assert.DoesNotContain(token, line);
        Assert.Equal("<redacted:interaction-token#1>", alias);
        Assert.Equal(2, line.Split(alias).Length - 1);
    }

    [Fact]
    public void Register_SameValueTwice_ReturnsTheSameAliasAndNumbersByKind()
    {
        var redactor = new Redactor();

        var first = redactor.Register(FakeTokens.Interaction("AAAAAAAA"), "interaction-token");
        var again = redactor.Register(FakeTokens.Interaction("AAAAAAAA"), "interaction-token");
        var second = redactor.Register(FakeTokens.Interaction("BBBBBBBB"), "interaction-token");

        Assert.Equal(first, again);
        Assert.Equal("<redacted:interaction-token#2>", second);
    }

    [Fact]
    public void Register_ShortValue_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => new Redactor().Register("short", "x"));
    }

    [Fact]
    public void Altered_Token_KeepsThePrefixDiffersAndIsMaskedUnderItsOwnAlias()
    {
        var redactor = new Redactor();
        var state = new Probe.Execution.RunState(Ids.Configuration(), "run");
        var token = new SecretRef("interaction-token", "{token}");
        var original = FakeTokens.Interaction();
        state.Define(token, original);

        var altered = state.Resolve(token.Altered(), redactor);
        var line = redactor.Sweep($"{original} then {altered}");

        Assert.NotEqual(original, altered);
        Assert.StartsWith("aW50ZXJhY3Rpb246", altered);
        Assert.Equal(original.Length, altered.Length);
        Assert.Equal("<redacted:interaction-token#1> then <redacted:interaction-token#1~altered>", line);
    }

    [Fact]
    public void Fuse_BotTokenShape_IsFound()
    {
        Assert.True(Redactor.TryFindLeak($"{{\"x\":\"{FakeTokens.Bot()}\"}}", out var family));
        Assert.Equal(TokenFamily.Bot, family);
    }

    [Fact]
    public void Fuse_TruncatedBotToken_IsStillFound()
    {
        var token = FakeTokens.Bot();

        Assert.True(Redactor.TryFindLeak(token[..^4], out _));
    }

    [Fact]
    public void Fuse_BotTokenWithLongerSegments_IsStillFound()
    {
        var token = FakeTokens.Bot(
            "14450011223344556671445001122334455667",
            "Gh3kQa-ZxyW1mN8pRt5uVb2cD9eFg1hJ4kLGh3kQa-ZxyW1mN8pRt5uVb2cD9eFg1hJ4kL"
        );

        Assert.True(Redactor.TryFindLeak(token, out _));
    }

    [Fact]
    public void Fuse_BotTokenWhoseSegmentsAreOnlyLetters_IsFoundBecauseTheFirstSegmentDecodesToDigits()
    {
        var first = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("1445001122334455667")).TrimEnd('=');
        var letters = $"{first}.abcdef.{new string('q', 30)}";

        Assert.True(Redactor.TryFindLeak(letters, out _));
    }

    [Fact]
    public void Fuse_InteractionPrefix_IsFound()
    {
        Assert.True(Redactor.TryFindLeak($"\"token\":\"{FakeTokens.Interaction()}\"", out var family));
        Assert.Equal(TokenFamily.Interaction, family);
    }

    [Fact]
    public void Fuse_WebhookPathWithAToken_IsFound()
    {
        Assert.True(Redactor.TryFindLeak("\"path\":\"/webhooks/100000000000000001/abcDEF123_-xyz789\"", out var family));
        Assert.Equal(TokenFamily.Webhook, family);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("\"tool_version\":\"1.0.0+3f9a1c2-dirty\"")]
    [InlineData("errors.rate_limit_per_user._errors")]
    [InlineData("errors.rate_limit_per_user._errors[0].code")]
    [InlineData("<redacted:interaction-token#2>")]
    [InlineData("<redacted:interaction-token#2~altered>")]
    [InlineData("/webhooks/100000000000000001/<redacted:webhook-token#1>/messages/@original")]
    [InlineData("/webhooks/{application}/{token}")]
    [InlineData("webhooks/{id}/{token}")]
    [InlineData("2026-12-03T10:15:02.412Z")]
    [InlineData("Enx.NetCord.Testing.Probe.Rest.ProbeHttpHandler.SendWithRetriesAsync")]
    [InlineData("at Enx.NetCord.Testing.Probe.Journal.JournalWriter.Write(String kind, String step)")]
    public void Fuse_HarmlessText_IsNotMistakenForAToken(string text)
    {
        Assert.False(Redactor.TryFindLeak(text, out _), text);
    }

    [Fact]
    public void Fuse_StackTraceNameMadeOfThreeLongIdentifiers_IsNotMistakenForABotToken()
    {
        // 28 letters, a dot, 12 letters, a dot, 31 letters: the bare three-segment shape matches, a bot token never looks like this.
        const string Name = "IWebSocketConnectionProvider.ConnectAsync.MoveNextHelperAsyncStateMachine";

        Assert.False(Redactor.TryFindLeak($"at Enx.NetCord.{Name}()", out _));
        Assert.False(Redactor.TryFindLeak($"\"message\":\"{Name}\"", out _));
    }

    [Fact]
    public void Fuse_LongIdentifiersWithADigit_AreRefusedByDesign()
    {
        // A false positive that stops the run is the safe side: an identifier with a digit has a segment outside [A-Za-z].
        Assert.True(Redactor.TryFindLeak("IWebSocketConnectionProvider.ConnectAsync.MoveNextHelperAsyncStateMachine2", out _));
    }

    [Theory]
    [InlineData("MTQ0NTAwMTEyMjMzNDQ1NTY2Nw", true)]
    [InlineData("SWFtQUxvbmdJZGVudGlmaWVyV2l0aG91dERpZ2l0cw", false)]
    [InlineData("abc", false)]
    public void DecodesToDigits_ReadsWholeGroupsOfFourCharacters(string segment, bool expected)
    {
        Assert.Equal(expected, Redactor.DecodesToDigits(segment));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Fuse_RealTokenPrefixedByLetters_IsFoundEvenWhenEverySegmentIsLetters(int prefix)
    {
        // The base64 of 100000000000000000 is made of letters only, and "x" + token shifts the alignment of the first segment.
        var first = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("100000000000000000")).TrimEnd('=');
        Assert.All(first, c => Assert.True(char.IsAsciiLetter(c)));
        var token = $"{new string('x', prefix)}{first}.abcdef.{new string('q', 30)}";

        Assert.True(Redactor.TryFindLeak(token, out var family));
        Assert.Equal(TokenFamily.Bot, family);
        Assert.True(Redactor.TryFindLeak($"\"note\":\"seen {token}\"", out _));
    }

    [Theory]
    [InlineData("10000000000000000")]
    [InlineData("100000000000000000")]
    [InlineData("1445001122334455667")]
    [InlineData("14450011223344556677")]
    public void Fuse_RealTokenAfterALongRunOfLetters_IsFoundForEveryIdLength(string id)
    {
        var first = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(id)).TrimEnd('=');
        var token = $"{new string('x', 100_000)}{first}.abcdef.{new string('q', 30)}";

        Assert.InRange(first.Length, 23, 27);
        Assert.True(Redactor.TryFindLeak(token, out _));
    }

    [Fact]
    public void AnySuffixDecodesToDigits_LongRunOfLetters_IsAnswered_AndOnlyTheLastSuffixesCount()
    {
        var letters = new string('Q', 1_000_000);

        Assert.False(Redactor.AnySuffixDecodesToDigits(letters));
        Assert.False(Redactor.AnySuffixDecodesToDigits("MTQ0NTAwMTEyMjMzNDQ1NTY2Nw" + new string('Q', 10)));
    }

    [Fact]
    public void AnySuffixDecodesToDigits_ReadsEverySuffixOfAtLeast23Characters()
    {
        var first = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("1445001122334455667")).TrimEnd('=');

        Assert.True(Redactor.AnySuffixDecodesToDigits("abc" + first));
        Assert.True(Redactor.AnySuffixDecodesToDigits(first));
        Assert.False(Redactor.AnySuffixDecodesToDigits("IWebSocketConnectionProviderHelper"));
        Assert.False(Redactor.AnySuffixDecodesToDigits(first[..22]));
    }

    [Fact]
    public void BodySanitizer_SecretCutByTheTruncation_IsSweptBeforeTheCut()
    {
        var redactor = new Redactor();
        var token = FakeTokens.Bot();
        redactor.Register(token, "bot-token");
        var body = new string('a', 1000) + token + new string('b', BodySanitizer.MaxBodyBytes);

        var node = BodySanitizer.Body(body, redactor);

        var head = node!["head"]!.GetValue<string>();
        Assert.True(node["truncated"]!.GetValue<bool>());
        Assert.DoesNotContain(token[..12], head);
        Assert.Contains("<redacted:bot-token#1>", head);
    }

    [Fact]
    public void JournalWriter_WritesSweptLines()
    {
        var journal = new MemoryJournal();
        var token = FakeTokens.Bot();
        journal.Redactor.Register(token, "bot-token");

        journal.Writer.Write("rest", "1.a", new JsonObject { ["note"] = $"seen {token}" });

        var entry = Assert.Single(journal.Entries);
        Assert.Equal("seen <redacted:bot-token#1>", entry["note"]!.GetValue<string>());
        Assert.Equal(1, entry["seq"]!.GetValue<int>());
        Assert.Equal("2026-12-03T10:15:00.000Z", entry["at"]!.GetValue<string>());
        Assert.DoesNotContain(token, journal.Text);
    }

    [Fact]
    public void JournalWriter_UnregisteredTokenShape_WritesAFailureEntryAndStops()
    {
        var journal = new MemoryJournal();
        var token = FakeTokens.Interaction();

        Assert.Throws<RedactionFailureException>(() =>
            journal.Writer.Write("rest", "1", new JsonObject { ["response_body"] = new JsonObject { ["token"] = token } })
        );

        var entry = Assert.Single(journal.Entries);
        Assert.Equal("redaction.failure", entry["kind"]!.GetValue<string>());
        Assert.DoesNotContain(token, journal.Text);
    }

    [Fact]
    public void JournalWriter_NumbersTheEntriesInOrder()
    {
        var journal = new MemoryJournal();

        journal.Writer.Write("a", null);
        journal.Writer.Write("b", "1");

        Assert.Equal([1, 2], journal.Entries.Select(e => e["seq"]!.GetValue<int>()));
    }

    [Fact]
    public void BodySanitizer_ImageInBase64_IsReplacedByItsTypeAndSize()
    {
        var node = BodySanitizer.Body("""{"avatar":"data:image/webp;base64,AAAABBBBCCCC","name":"x"}""");

        Assert.Equal("<image/webp, 12 base64 chars>", node!["avatar"]!.GetValue<string>());
        Assert.Equal("x", node["name"]!.GetValue<string>());
    }

    // MP-01O: the image is what makes the body long, so it is replaced before the body is judged and cut.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BodySanitizer_ImageInALongBody_LeavesNoBase64(bool filtered)
    {
        var image = new string('Q', BodySanitizer.MaxBodyBytes);
        var body = $$"""{"name":"x","image":"data:image/png;base64,{{image}}"}""";

        var node = BodySanitizer.Body(body, thirdParties: filtered ? new MemoryJournal().Writer.ThirdParties : null);

        Assert.Equal($"<image/png, {image.Length} base64 chars>", node!["image"]!.GetValue<string>());
        Assert.DoesNotContain("QQQQ", node.ToJsonString());
    }

    [Fact]
    public void BodySanitizer_BodyOver256Kib_IsTruncatedAndMarked()
    {
        var node = BodySanitizer.Body(new string('a', BodySanitizer.MaxBodyBytes + 1));

        Assert.True(node!["truncated"]!.GetValue<bool>());
    }

    [Fact]
    public void BodySanitizer_Headers_KeepOnlyTheInclusionList()
    {
        var request = BodySanitizer.RequestHeaderObject([
            new("Authorization", "Bot x"),
            new("Content-Type", "application/json"),
            new("X-Audit-Log-Reason", "why"),
            new("Cookie", "c"),
        ]);
        var response = BodySanitizer.ResponseHeaderObject([
            new("Set-Cookie", "c"),
            new("Retry-After", "2"),
            new("X-RateLimit-Remaining", "0"),
            new("Date", "now"),
        ]);

        Assert.Equal(["content-type", "x-audit-log-reason"], request.Select(p => p.Key));
        Assert.Equal(["retry-after", "x-ratelimit-remaining"], response.Select(p => p.Key));
    }
}
