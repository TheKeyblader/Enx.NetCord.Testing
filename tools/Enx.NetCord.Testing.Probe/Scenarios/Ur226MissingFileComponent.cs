using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-226: a file component (type 13) whose <c>attachment://name</c> names no file of the message. The fake accepts it and renders
/// <c>name</c> and <c>size</c> as <c>null</c>.
/// </summary>
internal sealed class Ur226MissingFileComponent : IProbeScenario
{
    private const string Missing = "attachment://absent.txt";

    /// <inheritdoc />
    public string Id => "UR-226";

    /// <inheritdoc />
    public string Title => "File component whose attachment does not exist";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var channel = scenario.TempTextChannel(g1, "ur226");
        scenario.Costs(
            Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has (by its role or @everyone) View Channels, Manage Channels, Send Messages and Attach Files"
            )
        );

        // Without it, a refusal of 1 or 2 could be one of the message itself.
        scenario
            .Step("0.w", "witness: a file component that names its file")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(Body("attachment://present.txt"))
            .Files(ProbeFile.Text("present.txt", "probe"))
            .Expect(Expect.Status(200).WithBody("components[0].name", Json.Is("present.txt")).WithBody("components[0].size", Json.Is(5)))
            .Observe("component", "components[0]")
            .Precondition("1", "2");

        scenario
            .Step("1", "a file component without any file")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(Body(Missing))
            .Expect(Accepted())
            .Observe("component", "components[0]")
            .Observe("errors tree", "errors");
        scenario
            .Step("2", "a file component with a file of another name")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(Body(Missing))
            .Files(ProbeFile.Text("other.txt", "probe"))
            .Expect(Accepted())
            .Observe("component", "components[0]")
            .Observe("attachments", "attachments")
            .Observe("errors tree", "errors");
    }

    private static ProbeJson Body(string url) =>
        ProbeJson.FromLiteral($$$"""{"flags": 32768, "components": [{"type": 13, "file": {"url": "{{{url}}}"}}]}""");

    private static RestExpectation Accepted() =>
        Expect
            .Status(200)
            .WithBody("components[0].name", Json.Null)
            .WithBody("components[0].size", Json.Null)
            .WithBody("components[0].file.url", Json.Is(Missing))
            .Or(
                "name and size are left out",
                Expect.Status(200).WithBody("components[0].name", Json.Absent).WithBody("components[0].size", Json.Absent)
            )
            .Or("refused as an invalid form body", Expect.Status(400).Code(50035));
}
