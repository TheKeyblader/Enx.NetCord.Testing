using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur162ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur162InvalidUnicode());

    private static ProbeRestResponse AsDiscordSends(int status, string json) =>
        new(status, new Dictionary<string, string>(), json, ProbeRestResponse.ParseBody(json), 12, 1, JournalSeq: 7);

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur162AgainstTheHypothesis_EveryAutomatedStepMatches()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.All(new[] { "1", "2", "3.a", "4.a", "5", "6", "7" }, step => Assert.Equal("match", verdicts[step]));
        Assert.Equal(["3.b", "4.b"], Scenario.Steps.Where(s => s.Trigger == StepTrigger.NotAutomated).Select(s => s.Number));
        Assert.False(harness.Request("1").RawBytes!.AsPayloadJson);
        Assert.True(harness.Request("5").RawBytes!.AsPayloadJson);
        Assert.Contains(harness.Transport.Requests, r => r.IsCleanup && r.Method == HttpMethod.Delete);
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur162WithASurrogateKeptInTheAnswer_JudgesItWithoutFailing()
    {
        var replica = new PlanReplica(Scenario, Ids.Configuration());
        replica.Overrides["3.a"] = AsDiscordSends(200, """{"topic":"a\ud800b"}""");
        var harness = ScenarioHarness.Create(replica.Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.NotEqual("match", harness.Verdicts()["3.a"]);
        Assert.Equal("accepted, the surrogate kept", harness.AlternativeOf("3.a"));
    }

    [Theory]
    [InlineData("1", false)]
    [InlineData("5", true)]
    public async Task HandlerTransport_RawBytes_LeaveAsTheyAreAndAreJournaledEscaped(string number, bool multipart)
    {
        var journal = new MemoryJournal();
        var configuration = Ids.Configuration();
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, FakeTokens.Bot()),
            TargetPolicy.From(configuration),
            "DiscordBot (https://example.com, 1.0.0)"
        )
        {
            Journal = journal.Writer,
        };
        runtime.Policy.AllowCreated(Ids.TempChannel);
        var sent = new List<(string ContentType, string Body)>();
        var stub = new StubHandler(message =>
        {
            var bytes = message.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            sent.Add((message.Content.Headers.ContentType!.MediaType!, Encoding.Latin1.GetString(bytes)));
            return StubHandler.Reply(HttpStatusCode.BadRequest, """{"code":50109}""");
        });
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, new FakeTimeProvider())));
        var spec = Scenario.Steps.Single(s => s.Number == number).Request!;
        var request = new ProbeRestRequest(
            spec.Method,
            $"/channels/{Ids.TempChannel}/messages",
            "/channels/{channel}/messages",
            [],
            [],
            null,
            ProbeAuth.Bot,
            number
        )
        {
            RawBytes = spec.RawBytes,
        };

        var response = await transport.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal((400, RestFailure.None, null), (response.Status, response.Failure, response.FailureReason));
        var (contentType, body) = Assert.Single(sent);
        Assert.Equal(multipart ? "multipart/form-data" : "application/json", contentType);
        Assert.Contains("{\"content\":\"a\u00ff\"}", body, StringComparison.Ordinal);
        Assert.Equal(multipart, body.Contains("name=payload_json", StringComparison.Ordinal));
        var journaled = Assert.Single(journal.Of("rest"))["request_body"]!;
        Assert.Equal("""{"content":"a\xff"}""", journaled["bytes"]!.ToString());
        Assert.Equal(16, journaled["length"]!.GetValue<int>());
        Assert.Equal(multipart ? "payload_json" : null, journaled["part"]?.ToString());
    }

    [Theory]
    [InlineData("3.a")]
    [InlineData("4.a")]
    [InlineData("6")]
    public void Guard_TheTextBodies_AreAllowedToLeave(string number)
    {
        var policy = TargetPolicy.From(Ids.Configuration());
        policy.AllowCreated(Ids.TempChannel);
        var spec = Scenario.Steps.Single(s => s.Number == number).Request!;
        var path = $"/channels/{Ids.TempChannel}" + (spec.Method == HttpMethod.Post ? "/messages" : string.Empty);

        policy.Check(spec.Method, path, spec.RawBody);
    }

    [Theory]
    [InlineData("""{"a":"x\ud800y"}""", """{"a":"x\\ud800y"}""")]
    [InlineData("""{"a":"\udc00"}""", """{"a":"\\udc00"}""")]
    [InlineData("""{"a":"\ud800\u0041"}""", """{"a":"\\ud800\u0041"}""")]
    [InlineData("""{"a":"\ud83d\ude00"}""", """{"a":"\ud83d\ude00"}""")]
    [InlineData("""{"a":"\\ud800"}""", """{"a":"\\ud800"}""")]
    [InlineData("""{"a":"\\\ud800"}""", """{"a":"\\\\ud800"}""")]
    public void Readable_EscapesOnlyTheLoneSurrogates(string text, string expected) =>
        Assert.Equal(expected, LoneSurrogates.Readable(text));

    [Fact]
    public void Journal_ABodyWithALoneSurrogate_IsStillFilteredOfThirdParties()
    {
        var journal = new MemoryJournal();

        void Write(string step, string authorId, string name)
        {
            var text = $$$"""{"content":"a\ud800b","author":{"id":"{{{authorId}}}","username":"{{{name}}}"}}""";
            var body = BodySanitizer.Body(text, journal.Redactor, new ThirdPartyFilter(Ids.Configuration()));
            journal.Writer.Write("rest", step, new JsonObject { ["response_body"] = body });
        }

        Write("1", "399999999999999999", "someone");
        Write("2", Ids.Bot, "probe-bot");

        Assert.DoesNotContain("someone", journal.Text, StringComparison.Ordinal);
        Assert.Equal("""a\ud800b""", journal.Of("rest")[1]["response_body"]!["content"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"content\":\"@x\"}")]
    [InlineData("{\"content\":\"\\n\"}")]
    [InlineData("{\"content\":\"123456789012345678\"}")]
    public void RawBytes_WhatTheGuardCouldMiss_IsAPlanError(string body) =>
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var channel = s.Channel("CH1");
                s.Step("1", "raw").Rest(HttpMethod.Post, $"/channels/{channel}/messages").RawBytes(Encoding.UTF8.GetBytes(body));
            })
        );

    [Theory]
    [InlineData((byte)0xC0)]
    [InlineData((byte)0xC1)]
    public void RawBytes_AnOverlongLeadByte_IsAPlanError(byte lead) =>
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var channel = s.Channel("CH1");
                byte[] body = [.. "{\"content\":\""u8, lead, 0x80, .. "\"}"u8];
                s.Step("1", "raw").Rest(HttpMethod.Post, $"/channels/{channel}/messages").RawBytes(body);
            })
        );

    // The plan refuses such bytes: this is the guard at the sending, on a request built without the plan.
    [Theory]
    [InlineData("{\"content\":\"@everyone\"}", false)]
    [InlineData("{\"content\":\"@everyone\"}", true)]
    [InlineData("{\"content\":\"@everyone \u00ff\"}", false)]
    [InlineData("{\"content\":\"@everyone \u00ff\"}", true)]
    public async Task HandlerTransport_RawBytesMentioningEveryone_AreNotSent(string latin1, bool asPayloadJson)
    {
        var journal = new MemoryJournal();
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, FakeTokens.Bot()),
            TargetPolicy.From(Ids.Configuration()),
            "DiscordBot (https://example.com, 1.0.0)"
        )
        {
            Journal = journal.Writer,
        };
        runtime.Policy.AllowCreated(Ids.TempChannel);
        var sent = 0;
        var stub = new StubHandler(_ =>
        {
            sent++;
            return StubHandler.Reply(HttpStatusCode.OK, "{}");
        });
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, new FakeTimeProvider())));
        var request = new ProbeRestRequest(
            HttpMethod.Post,
            $"/channels/{Ids.TempChannel}/messages",
            "/channels/{channel}/messages",
            [],
            [],
            null,
            ProbeAuth.Bot,
            "1"
        )
        {
            RawBytes = new ProbeRawBytes(Encoding.Latin1.GetBytes(latin1), asPayloadJson),
        };

        var response = await transport.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(RestFailure.Refused, response.Failure);
        Assert.Contains("mention", response.FailureReason, StringComparison.Ordinal);
        Assert.Equal(0, sent);
    }

    [Fact]
    public void RawBytes_OnAnotherRoute_IsAPlanError() =>
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var channel = s.Channel("CH1");
                s.Step("1", "raw").Rest(HttpMethod.Patch, $"/channels/{channel}").RawBytes("{}"u8.ToArray());
            })
        );
}
