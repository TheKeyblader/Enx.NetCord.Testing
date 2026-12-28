using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur080ScenarioTests
{
    private const string ForeignSticker = "600000000000000020";
    private const string Refusal = """{"code":30039,"message":"Maximum number of stickers reached (5)"}""";

    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur080GuildStickers());

    private static ProbeConfiguration WithForeignSticker() =>
        ProbeConfiguration.FromPairs([
            .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Stickers:G2Sticker", ForeignSticker),
        ]);

    // The replica does not answer a series: two creations are accepted, the third is refused.
    private static Func<ProbeRestRequest, ProbeRestResponse> Script(PlanReplica replica)
    {
        var accepted = 0;
        return request =>
            request is { Step: "5", IsCleanup: false }
                ? ++accepted < 3
                    ? Replies.Json(201, $$"""{"id":"60000000000000003{{accepted}}"}""")
                    : Replies.Json(400, Refusal)
                : replica.Answer(request);
    }

    private static async Task<ScenarioHarness> RunAsync(Action<PlanReplica>? arrange = null, ProbeConfiguration? configuration = null)
    {
        configuration ??= WithForeignSticker();
        var replica = new PlanReplica(Scenario, configuration);
        arrange?.Invoke(replica);
        var harness = ScenarioHarness.Create(Script(replica), configuration);
        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);
        Assert.True(outcome.Completed, outcome.AbortReason);
        return harness;
    }

    [Fact]
    public async Task RunAsync_Ur080AgainstTheHypothesis_MatchesAndDeletesEveryStickerItCreated()
    {
        var harness = await RunAsync();

        Assert.All(harness.Verdicts(), v => Assert.Equal("match", v.Value));
        var deleted = harness.Transport.Requests.Where(r => r.IsCleanup).Select(r => r.Path).ToList();
        // 4.a to 4.c and the two the series created before its refusal; 4.d expects a refusal and creates nothing.
        Assert.Equal(5, deleted.Count);
        Assert.All(deleted, path => Assert.StartsWith($"/guilds/{Ids.G1}/stickers/", path, StringComparison.Ordinal));
        Assert.Equal($"/stickers/{ForeignSticker}", harness.Request("6").Path);
    }

    [Fact]
    public async Task RunAsync_Ur080_SendsTheFieldsAndTheFileOfTheForm()
    {
        var harness = await RunAsync();

        var request = harness.Request("4.a");
        Assert.Null(request.Body);
        Assert.Empty(request.Files);
        var form = request.Form!;
        Assert.Equal(["name", "description", "tags"], form.Fields.Select(f => f.Key));
        Assert.StartsWith("probe_ur080a_", form.Fields[0].Value, StringComparison.Ordinal);
        Assert.DoesNotContain("<run>", form.Fields[0].Value, StringComparison.Ordinal);
        Assert.Equal(string.Empty, form.Fields[1].Value);
        Assert.Equal("file", form.FileField);
    }

    // 4.a to 4.c take three of the five slots and 4.d needs a free one: one sticker already there is the most.
    [Theory]
    [InlineData("""[{}]""", true)]
    [InlineData("""[{},{}]""", false)]
    public async Task RunAsync_Ur080_SendsTheFourCreationsOfStep4OnlyWithRoomForThem(string stickers, bool room)
    {
        var harness = await RunAsync(replica =>
            replica.Overrides["4.0"] = Replies.Json(200, $$"""{"id":"900000000000000009","stickers":{{stickers}}}""")
        );

        var sent = harness.Transport.Requests.Select(r => r.Step).ToHashSet();
        Assert.All(new[] { "4.a", "4.b", "4.c", "4.d" }, step => Assert.Equal(room, sent.Contains(step)));
        Assert.Contains("5", sent);
        Assert.Contains("6", sent);
    }

    [Theory]
    [InlineData("4.a", 201, """{"id":"600000000000000040","format_type":1,"description":""}""", "without user")]
    [InlineData("4.f", 200, """{"id":"600000000000000040"}""", "without user")]
    [InlineData("4.h", 400, """{"code":50046,"message":"Invalid file uploaded"}""", "400 with another code")]
    [InlineData("4.i", 201, """{"id":"600000000000000041"}""", "accepted")]
    [InlineData("7", 400, """{"code":10061,"message":"Unknown sticker pack"}""", "10061 with status 400")]
    public async Task RunAsync_Ur080_NamesTheOtherAnswersOfTheAddedCases(string step, int status, string body, string label)
    {
        var harness = await RunAsync(replica => replica.Overrides[step] = Replies.Json(status, body));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(label, harness.AlternativeOf(step));
    }

    [Fact]
    public async Task RunAsync_Ur080_SendsAnOversizedPngAndAJpeg_AndReadsThePackOfTheSentinel()
    {
        var harness = await RunAsync();

        Assert.Equal("/sticker-packs/1", harness.Request("7").Path);
        Assert.Equal("file", harness.Request("4.h").Form!.FileField);
        Assert.Equal(["4.h", "4.i"], harness.Transport.Requests.Select(r => r.Step).Where(s => s is "4.h" or "4.i"));
    }

    [Fact]
    public void GeneratedImages_TheOversizedPngIsOverTheLimitAtTheSizeOfASticker_AndTheJpegIsWellFormed()
    {
        var png = GeneratedImages.NoisePng(320, depth: 16);
        var header = Chunks(png).Single(c => c.Type == "IHDR").Data;

        Assert.InRange(png.Length, 512 * 1024 + 1, 700 * 1024);
        Assert.Equal([0, 0, 1, 64, 0, 0, 1, 64, 16, 2], header[..10]);
        Assert.Equal(320 * (1 + 6 * 320), Inflate(Chunks(png).Single(c => c.Type == "IDAT").Data).Length);

        var jpeg = GeneratedImages.Jpeg(320);
        var at = 2;
        var markers = new List<byte>();
        while (jpeg[at + 1] != 0xDA)
        {
            markers.Add(jpeg[at + 1]);
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2));
        }

        Assert.Equal([0xFF, 0xD8], jpeg[..2]);
        Assert.Equal([0xE0, 0xDB, 0xC0, 0xC4, 0xC4], markers);
        // 40 x 40 blocks of two zero bits each, between the header of the scan and the end of image.
        var data = jpeg[(at + 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2)))..^2];
        Assert.Equal(new byte[400], data);
        Assert.Equal([0xFF, 0xD9], jpeg[^2..]);
    }

    [Fact]
    public async Task RunAsync_Ur080WithoutTheStickerKey_LeavesOnlyStep6Inconclusive()
    {
        var harness = await RunAsync(configuration: Ids.Configuration());

        Assert.Equal(["6"], harness.Verdicts().Where(v => v.Value == "inconclusive").Select(v => v.Key));
    }

    [Fact]
    public void Plan_Ur080_ShowsTheFormsAndRequiresNeitherG2NorItsSticker()
    {
        var text = PlanRenderer.Render(Scenario);

        Assert.Equal(["Guilds:G1"], Scenario.Requires);
        Assert.DoesNotMatch(@"\d{15,}", text);
        Assert.Contains(
            """[form name: "probe_ur080a_<run>"]  [form description: ""]  [form tags: "probe"]""",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains("[form file: probe.gif (image/gif, ", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Scenario.Steps, s => s.Trigger == StepTrigger.NotAutomated);
    }

    [Fact]
    public async Task HandlerTransport_AStickerForm_SendsNamedPartsAndJournalsNoByteOfTheFile()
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
        var bodies = new List<string>();
        var stub = new StubHandler(sent =>
        {
            bodies.Add(Encoding.Latin1.GetString(sent.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult()));
            return StubHandler.Reply(System.Net.HttpStatusCode.Created, "{}");
        });
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, new FakeTimeProvider())));
        var step = Scenario.Steps.Single(s => s.Number == "4.a");
        var state = new RunState(configuration, "101500");
        var request = RequestFactory.Build(step.Request!, step.Number, state, journal.Redactor, step.Expectation);

        var response = await transport.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(201, response.Status);
        var body = Assert.Single(bodies);
        Assert.Contains("name=name", body, StringComparison.Ordinal);
        Assert.Contains("name=description", body, StringComparison.Ordinal);
        Assert.Contains("name=tags", body, StringComparison.Ordinal);
        Assert.Contains("name=file; filename=probe.png", body, StringComparison.Ordinal);
        Assert.Contains("Content-Type: image/png", body, StringComparison.Ordinal);
        Assert.DoesNotContain("payload_json", body, StringComparison.Ordinal);
        Assert.DoesNotContain("files[", body, StringComparison.Ordinal);
        var journaled = Assert.Single(journal.Of("rest"))["request_body"]!;
        Assert.Equal("probe_ur080a_101500", journaled["form"]!["name"]!.ToString());
        Assert.Equal("probe.png", journaled["files"]![0]!["filename"]!.ToString());
        Assert.DoesNotContain("PNG\r", journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("IHDR", journal.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/guilds/{0}/emojis")]
    [InlineData("/channels/{0}/messages")]
    public void Build_AFormOutsideTheStickerCreation_IsAPlanError(string route) =>
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var channel = s.Channel("CH1");
                var step = s.Step("1", "form");
                if (route.Contains("guilds", StringComparison.Ordinal))
                {
                    step.Rest(HttpMethod.Post, $"/guilds/{channel}/emojis");
                }
                else
                {
                    step.Rest(HttpMethod.Post, $"/channels/{channel}/messages");
                }

                step.Form("file", ProbeFile.Text("a.txt", "a"), ("name", "probe"));
            })
        );

    [Theory]
    [InlineData("payload_json")]
    [InlineData("files[0]")]
    [InlineData("file")]
    public void Form_AFieldNameThatIsNotOneOfItsOwn_IsAPlanError(string name) =>
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var guild = s.Guild("G1");
                s.Step("1", "form")
                    .Rest(HttpMethod.Post, $"/guilds/{guild}/stickers")
                    .Form("file", ProbeFile.Text("a.txt", "a"), (name, "x"));
            })
        );

    [Fact]
    public void GeneratedImages_AreTheSameOnEveryCallAndWellFormed()
    {
        var png = GeneratedImages.Png(320);
        var animated = GeneratedImages.AnimatedPng(320);
        var gif = GeneratedImages.AnimatedGif(320);

        Assert.Equal(png, GeneratedImages.Png(320));
        Assert.Equal(["IHDR", "PLTE", "IDAT", "IEND"], Chunks(png).Select(c => c.Type));
        Assert.Equal(["IHDR", "PLTE", "acTL", "fcTL", "IDAT", "fcTL", "fdAT", "IEND"], Chunks(animated).Select(c => c.Type));
        Assert.Equal(320 * 41, Inflate(Chunks(png).Single(c => c.Type == "IDAT").Data).Length);
        Assert.Equal(320 * 41, Inflate(Chunks(animated).Single(c => c.Type == "fdAT").Data[4..]).Length);
        Assert.StartsWith("GIF89a", Encoding.ASCII.GetString(gif[..6]), StringComparison.Ordinal);
        Assert.Equal(0x3B, gif[^1]);
        // Discord takes 512 KiB at the most.
        Assert.All([png, animated, gif, GeneratedImages.Lottie()], file => Assert.InRange(file.Length, 1, 512 * 1024));
        Assert.NotNull(System.Text.Json.Nodes.JsonNode.Parse(GeneratedImages.Lottie()));
        // The CRC of an empty IEND is a constant of the format.
        Assert.Equal([0xAE, 0x42, 0x60, 0x82], png[^4..]);
    }

    [Fact]
    public void GeneratedGif_HoldsTwoFramesOfEveryPixel()
    {
        var gif = GeneratedImages.AnimatedGif(320);
        // Header (13), palette (6), loop extension (19); then a control extension (8) and a descriptor (10) before each frame.
        var at = 13 + 6 + 19;
        for (var frame = 0; frame < 2; frame++)
        {
            Assert.Equal(0x2C, gif[at + 8]);
            at += 8 + 10;
            Assert.Equal(2, gif[at++]); // minimum code size
            var data = new List<byte>();
            while (gif[at] != 0)
            {
                data.AddRange(gif[(at + 1)..(at + 1 + gif[at])]);
                at += 1 + gif[at];
            }

            at++;
            Assert.Equal(320 * 320, Pixels(data));
        }

        Assert.Equal(0x3B, gif[at]);
        Assert.Equal(gif.Length - 1, at);
    }

    // Reads 3-bit codes: a clear code at least every two pixels keeps them that wide, which the loop checks.
    private static int Pixels(List<byte> data)
    {
        var pixels = 0;
        var sinceClear = 0;
        for (var bit = 0; ; bit += 3)
        {
            var window = data[bit / 8] | (bit / 8 + 1 < data.Count ? data[bit / 8 + 1] << 8 : 0);
            var code = (window >> (bit % 8)) & 7;
            if (code == 5)
            {
                return pixels;
            }

            if (code == 4)
            {
                sinceClear = 0;
                continue;
            }

            Assert.InRange(code, 0, 1);
            Assert.InRange(++sinceClear, 1, 2);
            pixels++;
        }
    }

    internal static List<(string Type, byte[] Data)> Chunks(byte[] png)
    {
        var chunks = new List<(string, byte[])>();
        for (var at = 8; at < png.Length; )
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at));
            chunks.Add((Encoding.ASCII.GetString(png, at + 4, 4), png[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }

        return chunks;
    }

    internal static byte[] Inflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress))
        {
            zlib.CopyTo(output);
        }

        return output.ToArray();
    }
}
