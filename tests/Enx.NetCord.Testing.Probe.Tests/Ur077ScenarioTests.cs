using System.IO.Compression;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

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
        // The journal keeps the type and the length of an image, not its content.
        Assert.DoesNotContain(
            "iVBORw0KGgo",
            harness.Journal.Of("request").Aggregate("", (all, e) => all + e.ToJsonString()),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Images_AreValidFiles()
    {
        var png = Decode(EmojiImages.Png);
        // IHDR: 1 x 1, then an IDAT that inflates to one filter byte and one RGBA pixel.
        Assert.Equal([0, 0, 0, 1, 0, 0, 0, 1], png[16..24]);
        var length = (png[33] << 24) | (png[34] << 16) | (png[35] << 8) | png[36];
        Assert.Equal("IDAT"u8.ToArray(), png[37..41]);
        using var data = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
        var pixels = new MemoryStream();
        data.CopyTo(pixels);
        Assert.Equal(5, pixels.Length);

        var gif = Decode(EmojiImages.AnimatedGif);
        Assert.Equal("GIF89a"u8.ToArray(), gif[..6]);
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

        var oversized = Decode(EmojiImages.OversizedPng);
        Assert.Equal(300 * 1024, oversized.Length);
        Assert.Equal(png, oversized[..png.Length]);
    }
}
