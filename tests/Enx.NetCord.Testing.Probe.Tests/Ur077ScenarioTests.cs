using System.IO.Compression;
using System.Net;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur077ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur077CustomReactions());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static byte[] Decode(string dataUri) => Convert.FromBase64String(dataUri[(dataUri.IndexOf(',') + 1)..]);

    [Fact]
    public void Catalog_HoldsUr077_WhichNeedsG1AndTheOperator()
    {
        Assert.NotNull(ScenarioCatalog.Default.Find("UR-077"));
        Assert.Equal(["ApplicationId", "Guilds:G1", "Users:Operator"], Scenario.Requires);
        Assert.Equal(["3"], Scenario.Steps.Where(s => s.Trigger == StepTrigger.NotAutomated).Select(s => s.Number));
    }

    [Fact]
    public void Plan_Ur077_DeletesOnlyTheEmojisItCreates()
    {
        var created = Scenario.Steps.Where(s => s.Request is { } r && r.Method == HttpMethod.Post).ToList();
        var deletes = Scenario.Steps.Where(s =>
            s.Request is { } r && r.Method == HttpMethod.Delete && s.Request.Route.Template.EndsWith("/emojis/{}", StringComparison.Ordinal)
        );

        Assert.Equal(["0.a", "0.b", "0.c"], created.Select(s => s.Number));
        Assert.All(created, s => Assert.Equal(HttpMethod.Delete, s.Cleanup!.Method));
        // 4.b deletes the emoji of the human reaction, which the matcher holds equal to the one of 0.a.
        Assert.Equal("4.b", Assert.Single(deletes).Number);
        var matcher = ((EventCompletion)Step("4.a").Human!.Completion).Matcher;
        Assert.Contains(matcher.Conditions, c => c.Path == "emoji.id");
    }

    [Fact]
    public void Plan_Ur077_FillsTheMessageWithTwentyDistinctEmojiBeforeTheUnknownOne()
    {
        var fill = Scenario.Steps.Where(s => s.Precondition).ToList();
        var paths = fill.Select(s => s.Request!.Route.Render()).Append(Step("7.v").Request!.Route.Render()).ToList();

        Assert.Equal(20, fill.Count);
        Assert.Equal(21, paths.Distinct().Count());
        Assert.Equal((400, 10014), (Step("7.u").Expectation!.Status, Step("7.u").Expectation!.ErrorCode));
        Assert.Equal((403, 30010), (Step("7.v").Expectation!.Status, Step("7.v").Expectation!.ErrorCode));
        // The preconditions stop nothing but step 7: it is the last of the plan.
        Assert.Equal("7.v", Scenario.Steps[^1].Number);
    }

    [Fact]
    public void Plan_Ur077_EveryReactionChangeOfTheConnectedBotHasItsOwnWindow()
    {
        var connected = Scenario.Steps.SkipWhile(s => s.Number != "0.connect").TakeWhile(s => s.Number != "9.disconnect");
        var changes = connected.Where(s =>
            s.Request is { } r
            && r.Route.Template.Contains("/reactions/", StringComparison.Ordinal)
            && r.Method != HttpMethod.Get
            && !s.Number.StartsWith("6.", StringComparison.Ordinal)
        );

        Assert.All(changes, s => Assert.True(s.Dispatches is not null, s.Number));
    }

    // Since M3-03E the fake writes a null name for a deleted emoji in _ADD and _REMOVE, and keeps it in _REMOVE_EMOJI.
    [Theory]
    [InlineData("4.c", "MESSAGE_REACTION_ADD", "null", "Match", null)]
    [InlineData("4.c", "MESSAGE_REACTION_ADD", "\"10\"", "Mismatch", "the name is kept (the fake before M3-03E)")]
    [InlineData("4.e", "MESSAGE_REACTION_REMOVE", "null", "Match", null)]
    [InlineData("4.f", "MESSAGE_REACTION_REMOVE_EMOJI", "\"10\"", "Match", null)]
    [InlineData("4.f", "MESSAGE_REACTION_REMOVE_EMOJI", "null", "Mismatch", "name null")]
    public void Evaluate_Ur077_TheNameOfADeletedEmoji(string step, string type, string name, string verdict, string? alternative)
    {
        var expectation = Step(step).Dispatches!.Expectation;
        var data = $$"""{"channel_id":"10","message_id":"10","emoji":{"id":"10","name":{{name}}} }""";
        var frame = new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch(type, 1, data)), 1, Dropped: false);

        var evaluation = DispatchEvaluator.Evaluate(expectation, [frame], DispatchEvaluator.ScopeIds(expectation, _ => "10"), _ => "10");

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Fact]
    public void Plan_Ur077_ShowsNoIdAndShortImages()
    {
        var text = PlanRenderer.Render(Scenario);

        Assert.DoesNotMatch(@"\d{15,}", text);
        Assert.All(text.Split('\n'), line => Assert.InRange(line.Length, 0, 600));
    }

    [Fact]
    public async Task RunAsync_Ur077WithoutGateway_CreatesFillsAndDeletesItsOwnEmojisOnly()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(["0", "7"]), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.All(harness.Verdicts().Where(v => v.Key is not "0.connect"), v =>
            Assert.True(v.Value == "match", $"step {v.Key}: {v.Value}")
        );
        var deleted = harness.Transport.Requests.Where(r => r.IsCleanup && r.Path.Contains("/emojis/", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, deleted.Count);
    }

    // The scripted transport of the harness journals no request: the real handler is what writes the "rest" entries. One handler per
    // request, so that none waits on the frozen clock for the spacing after the previous one.
    [Theory]
    [InlineData("0.a", "iVBORw0KGgo")]
    [InlineData("0.b", "R0lGODlh")]
    [InlineData("0.c", "iVBORw0KGgo")]
    public async Task Journal_Ur077_KeepsTheTypeAndLengthOfAnImageNotItsContent(string number, string firstBase64Characters)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 10, 15, 0, TimeSpan.Zero));
        var journal = new MemoryJournal(time: time);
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
        var stub = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}") });
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, time)));
        var request = RequestFactory.Build(
            Step(number).Request!,
            number,
            new RunState(configuration, "101500"),
            journal.Redactor,
            Step(number).Expectation
        );
        Assert.Contains(firstBase64Characters, request.Body, StringComparison.Ordinal);

        await transport.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.NotNull(Assert.Single(journal.Of("rest"))["request_body"]!["image"]);
        Assert.DoesNotContain(firstBase64Characters, journal.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Images_AreValidFiles()
    {
        var png = Decode(EmojiImages.Png);
        // IHDR: 128 x 128, one bit per pixel into a palette of one colour (no tRNS: opaque), then an IDAT that inflates to 128 lines
        // of one filter byte and 16 bytes.
        Assert.Equal([0, 0, 0, 128, 0, 0, 0, 128, 1, 3], png[16..26]);
        Assert.Equal("PLTE"u8.ToArray(), png[37..41]);
        Assert.Equal("IDAT"u8.ToArray(), png[52..56]);
        var length = (png[48] << 24) | (png[49] << 16) | (png[50] << 8) | png[51];
        using var data = new ZLibStream(new MemoryStream(png, 56, length), CompressionMode.Decompress);
        var pixels = new MemoryStream();
        data.CopyTo(pixels);
        Assert.Equal(128 * 17, pixels.Length);

        var gif = Decode(EmojiImages.AnimatedGif);
        Assert.Equal("GIF89a"u8.ToArray(), gif[..6]);
        Assert.Equal([128, 0, 128, 0], gif[6..10]);
        Assert.Equal(0x3B, gif[^1]);

        var webp = Decode(EmojiImages.AnimatedWebp);
        Assert.Equal("RIFF"u8.ToArray(), webp[..4]);
        Assert.Equal(webp.Length - 8, BitConverter.ToInt32(webp, 4));
        var chunks = new List<string>();
        for (var at = 12; at < webp.Length; at += 8 + BitConverter.ToInt32(webp, at + 4) + (BitConverter.ToInt32(webp, at + 4) & 1))
        {
            chunks.Add(System.Text.Encoding.ASCII.GetString(webp, at, 4));
        }

        Assert.Equal(["VP8X", "ANIM", "ANMF", "ANMF"], chunks);

        var still = Decode(EmojiImages.StillWebp);
        Assert.Equal("RIFF"u8.ToArray(), still[..4]);
        Assert.Equal(still.Length - 8, BitConverter.ToInt32(still, 4));
        Assert.Equal("WEBPVP8L"u8.ToArray(), still[8..16]);
        Assert.Equal(still.Length, 20 + BitConverter.ToInt32(still, 16) + 1);
    }

    [Fact]
    public void IncompressiblePng_StaysOverTheLimitOfAnEmojiOnceDeflatedAgain()
    {
        var png = Decode(EmojiImages.IncompressiblePng);
        var pixels = Ur080ScenarioTests.Inflate(Ur080ScenarioTests.Chunks(png).Single(c => c.Type == "IDAT").Data);
        using var deflated = new MemoryStream();
        using (var zlib = new ZLibStream(deflated, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(pixels);
        }

        Assert.Equal(320 * (1 + 3 * 320), pixels.Length);
        Assert.InRange(deflated.Length, 256 * 1024 + 1, pixels.Length + 1024);
        Assert.Equal(png, GeneratedImages.NoisePng(320));
    }
}
