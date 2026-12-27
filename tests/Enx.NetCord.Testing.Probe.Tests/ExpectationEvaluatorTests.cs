using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class ExpectationEvaluatorTests
{
    private static EvaluationResult Evaluate(
        RestExpectation expectation,
        Rest.ProbeRestResponse response,
        Func<Ref, string?>? resolve = null
    ) => ExpectationEvaluator.Evaluate(expectation, response, resolve ?? (_ => null));

    private static RestExpectation Min() =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.");

    [Fact]
    public void Evaluate_ExactMatch_IsMatch()
    {
        var result = Evaluate(
            Min(),
            Replies.FormError("rate_limit_per_user", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.")
        );

        Assert.Equal(Verdict.Match, result.Verdict);
        Assert.Null(result.Alternative);
        Assert.Equal(400, result.Observed["status"]!.GetValue<int>());
    }

    [Fact]
    public void Evaluate_OtherMessage_IsMismatchWithTheObservedMessage()
    {
        var result = Evaluate(Min(), Replies.FormError("rate_limit_per_user", "NUMBER_TYPE_MIN", "Value must be positive."));

        Assert.Equal(Verdict.Mismatch, result.Verdict);
        Assert.Contains("Value must be positive.", result.Reason);
    }

    [Fact]
    public void Evaluate_OtherFieldCode_IsMismatch()
    {
        var result = Evaluate(Min(), Replies.FormError("rate_limit_per_user", "BASE_TYPE_BAD_LENGTH", "x"));

        Assert.Equal(Verdict.Mismatch, result.Verdict);
        Assert.Contains("BASE_TYPE_BAD_LENGTH", result.Reason);
    }

    [Fact]
    public void Evaluate_OtherStatus_IsMismatch()
    {
        var result = Evaluate(Min(), Replies.Json(403, """{"message":"Missing Access","code":50001}"""));

        Assert.Equal(Verdict.Mismatch, result.Verdict);
        Assert.Contains("403 instead of 400", result.Reason);
    }

    [Fact]
    public void Evaluate_AnticipatedAlternative_IsMismatchThatCitesTheAlternative()
    {
        var expectation = Expect.Status(400).Code(50035).Or("access checked first", Expect.Status(403).Code(50001));

        var result = Evaluate(expectation, Replies.Json(403, """{"message":"Missing Access","code":50001}"""));

        Assert.Equal(Verdict.Mismatch, result.Verdict);
        Assert.Equal("access checked first", result.Alternative);
        Assert.Contains("access checked first", result.Reason);
    }

    [Fact]
    public void Evaluate_ErrorCodeOfAnAlternativeWithTheMainStatus_IsNotConfused()
    {
        var expectation = Expect.Status(400).Code(50035).Or("other", Expect.Status(400).Code(30034));

        var result = Evaluate(expectation, Replies.Json(400, """{"message":"x","code":30034}"""));

        Assert.Equal("other", result.Alternative);
    }

    [Fact]
    public void Evaluate_FieldErrorPresent_AcceptsAnyCode_AndMissingFieldIsMismatch()
    {
        var present = Expect.Status(400).FieldErrorPresent("name").FieldErrorPresent("type");
        var both = Replies.Json(
            400,
            """{"code":50035,"errors":{"name":{"_errors":[{"code":"A","message":"m"}]},"type":{"_errors":[{"code":"B","message":"n"}]}}}"""
        );
        var onlyName = Replies.FormError("name", "A", "m");

        Assert.Equal(Verdict.Match, Evaluate(present, both).Verdict);
        var result = Evaluate(present, onlyName);
        Assert.Equal(Verdict.Mismatch, result.Verdict);
        Assert.Contains("no error on errors.type", result.Reason);
    }

    [Fact]
    public void Evaluate_NestedFieldPath_IsFound()
    {
        var expectation = Expect.Status(400).FieldError("data.components.0.label", "BASE_TYPE_REQUIRED");
        var body = Replies.Json(
            400,
            """{"code":50035,"errors":{"data":{"components":{"0":{"label":{"_errors":[{"code":"BASE_TYPE_REQUIRED","message":"Required"}]}}}}}}"""
        );

        Assert.Equal(Verdict.Match, Evaluate(expectation, body).Verdict);
    }

    [Fact]
    public void Evaluate_BodyValues_AreComparedByPath()
    {
        var reference = new Ref(RefKind.Captured, "{dm}");
        var expectation = Expect
            .Status(200)
            .WithBody("id", Json.Is(reference))
            .WithBody("type", Json.Is(1))
            .WithBody("name", Json.AbsentOrNull)
            .WithBody("recipients[0].bot", Json.Is(false))
            .WithBody("last_message_id", Json.Null);
        var body = Replies.Json(200, """{"id":"500000000000000002","type":1,"recipients":[{"bot":false}],"last_message_id":null}""");

        Assert.Equal(Verdict.Match, Evaluate(expectation, body, r => r == reference ? "500000000000000002" : null).Verdict);
        Assert.Equal(Verdict.Mismatch, Evaluate(expectation, body, r => "999").Verdict);
    }

    [Fact]
    public void Evaluate_PresentAndAbsent_Distinguish_NullFromMissing()
    {
        var body = Replies.Json(200, """{"a":null,"b":"x"}""");

        Assert.Equal(Verdict.Mismatch, Evaluate(Expect.Status(200).WithBody("a", Json.Present), body).Verdict);
        Assert.Equal(Verdict.Match, Evaluate(Expect.Status(200).WithBody("b", Json.Present), body).Verdict);
        Assert.Equal(Verdict.Mismatch, Evaluate(Expect.Status(200).WithBody("a", Json.Absent), body).Verdict);
        Assert.Equal(Verdict.Match, Evaluate(Expect.Status(200).WithBody("c", Json.Absent), body).Verdict);
    }

    // MP-01R: data.resolved.channels is keyed by the ID of the channel.
    [Theory]
    [InlineData("""{"resolved":{"100000000000000001":{"type":1}}}""", true)]
    [InlineData("""{"resolved":{"100000000000000001":{"type":0}}}""", false)]
    [InlineData("""{"resolved":{"200000000000000002":{"type":1}}}""", false)]
    [InlineData("""{"resolved":null}""", false)]
    public void Evaluate_EntryKeyedByAReference_ReadsTheEntryOfThatId(string body, bool matches)
    {
        var channel = new Ref(RefKind.Configured, "$CH1", "Channels:CH1");
        var expectation = Expect.Status(200).WithBody("resolved", Json.Entry(channel, "type", Json.Is(1)));

        var result = ExpectationEvaluator.Evaluate(expectation, Replies.Json(200, body), _ => "100000000000000001");

        Assert.Equal(matches ? Verdict.Match : Verdict.Mismatch, result.Verdict);
        Assert.Equal([channel], Json.Entry(channel, "type", Json.Is(1)).References);
    }

    [Fact]
    public void Text_RendersTheExpectationOnOneLine()
    {
        Assert.Equal(
            "400, code 50035, errors.rate_limit_per_user: NUMBER_TYPE_MIN \"int value should be greater than or equal to 0.\"",
            ExpectationEvaluator.Text(Min())
        );
    }

    [Fact]
    public void Worst_OrdersMismatchBeforeInconclusiveBeforeMatchBeforeObserved()
    {
        Assert.Equal(Verdict.Mismatch, VerdictExtensions.Worst([Verdict.Match, Verdict.Inconclusive, Verdict.Mismatch]));
        Assert.Equal(Verdict.Inconclusive, VerdictExtensions.Worst([Verdict.Match, Verdict.Inconclusive, Verdict.Observed]));
        Assert.Equal(Verdict.Match, VerdictExtensions.Worst([Verdict.Observed, Verdict.Match]));
        Assert.Equal(Verdict.Observed, VerdictExtensions.Worst([]));
    }

    [Fact]
    public void JsonPath_ReadsDottedPathsAndIndexes()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse("""{"a":{"b":[{"c":5},{"c":6}]},"n":null}""");

        Assert.True(JsonPath.TryGet(node, "a.b[1].c", out var value));
        Assert.Equal(6, value!.GetValue<int>());
        Assert.True(JsonPath.TryGet(node, "n", out var nothing));
        Assert.Null(nothing);
        Assert.False(JsonPath.TryGet(node, "a.b[5].c", out _));
        Assert.False(JsonPath.TryGet(node, "a.x", out _));
        Assert.True(JsonPath.TryGet(node, "$", out var root));
        Assert.Same(node, root);
    }
}
