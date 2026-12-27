using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class MultipartTests
{
    private static ProbePlan Plan() =>
        GatewayFixture.Plan(s =>
        {
            var channel = s.Channel("CH1");
            s.Step("1", "upload")
                .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
                .Json($$$"""{"content":"probe"}""")
                .Files(ProbeFile.Text("note.txt", "file-content-marker"), ProbeFile.Generated("big.bin", 3 * 1024 * 1024))
                .Expect(Expect.Status(200));
        });

    [Fact]
    public async Task Files_Sent_GoAsPayloadJsonAndFilesAndTheJournalKeepsNameTypeAndSize()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero));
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
        var sent = new List<(string? MediaType, byte[] Body)>();
        var stub = new StubHandler(message =>
        {
            sent.Add((message.Content!.Headers.ContentType!.MediaType, message.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, time)));
        var request = RequestFactory.Build(
            Plan().Steps[0].Request!,
            "1",
            new Execution.RunState(configuration, "101500"),
            journal.Redactor,
            Expect.Status(200)
        );

        await transport.SendAsync(request, TestContext.Current.CancellationToken);

        var (mediaType, body) = Assert.Single(sent);
        var text = Encoding.UTF8.GetString(body);
        Assert.Equal("multipart/form-data", mediaType);
        Assert.Contains("name=payload_json", text, StringComparison.Ordinal);
        Assert.Contains("\"content\":\"probe\"", text, StringComparison.Ordinal);
        Assert.Contains("name=\"files[0]\"", text, StringComparison.Ordinal);
        Assert.Contains("file-content-marker", text, StringComparison.Ordinal);
        Assert.True(body.Length > 3 * 1024 * 1024);

        Assert.DoesNotContain("file-content-marker", journal.Text, StringComparison.Ordinal);
        Assert.True(journal.Text.Length < 10_000);
        var entry = journal.Of("rest").Single()["request_body"]!;
        Assert.Equal("probe", entry["payload_json"]!["content"]!.GetValue<string>());
        var files = entry["files"]!.AsArray();
        Assert.Equal("note.txt", files[0]!["filename"]!.GetValue<string>());
        Assert.Equal(3 * 1024 * 1024, files[1]!["size"]!.GetValue<int>());
    }

    [Fact]
    public void Files_Plan_ShowsTheirNameTypeAndSize()
    {
        var text = PlanRenderer.Render(Plan());

        Assert.Contains("[files[0]: note.txt (text/plain, 19 bytes)]", text, StringComparison.Ordinal);
        Assert.Contains("[files[1]: big.bin (application/octet-stream, 3145728 bytes, generated)]", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a b.txt", 1)]
    [InlineData("a.bin", 0)]
    [InlineData("a.bin", ProbeFile.MaxSize + 1)]
    public void Files_BadNameOrSize_IsAPlanError(string name, int size) =>
        Assert.Throws<ScenarioException>(() => ProbeFile.Generated(name, size));
}
