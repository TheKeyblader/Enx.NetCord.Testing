using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// What the thread points (UR-204 to UR-208 and UR-215, ADR 0020) share: the permission bits of threads and the resources they are
/// made in. A thread is never given a cleanup of its own: it lives in a channel the run creates and deletes, which takes its
/// threads with it (and <c>sweep</c> finds that channel by its name after an interrupted run; it cannot list the threads).
/// </summary>
internal static class UrThreads
{
    public const ulong ManageThreads = 1UL << 34;
    public const ulong CreatePublicThreads = 1UL << 35;
    public const ulong CreatePrivateThreads = 1UL << 36;
    public const ulong SendMessagesInThreads = 1UL << 38;

    /// <summary>Creates a channel of <paramref name="guild"/>, deleted at the end with its threads.</summary>
    public static Ref Channel(ScenarioBuilder scenario, string number, string title, Ref guild, ProbeJson body, params Ref[] needs)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Needs(needs)
            .Json(body)
            .Capture("id", out var channel, Label("channel", number))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201));
        return channel;
    }

    /// <summary>Sends a message of the bot in <paramref name="channel"/> and keeps its ID.</summary>
    public static Ref Message(ScenarioBuilder scenario, string number, string title, Ref channel, string content, params Ref[] needs)
    {
        MessageStep(scenario, number, title, channel, content, out var message).Needs(needs);
        return message;
    }

    /// <summary>The same, for a step that also waits for its own dispatch before the next window opens.</summary>
    public static StepBuilder MessageStep(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref channel,
        string content,
        out Ref message
    ) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(ProbeJson.FromLiteral($$"""{"content": "probe {{content}}"}"""))
            .Capture("id", out message, Label("message", number))
            .Expect(Expect.Status(200));

    /// <summary>Creates a thread from a message: the fake gives it the ID of the message.</summary>
    public static StepBuilder FromMessage(ScenarioBuilder scenario, string number, string title, Ref channel, Ref message, string name) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages/{message}/threads")
            .Json(ProbeJson.FromLiteral($$"""{"name": "probe-{{name}}-<run>"}"""));

    /// <summary>A public thread without a message (type 11), kept by its ID.</summary>
    public static Ref PublicThread(ScenarioBuilder scenario, string number, string title, Ref channel, string name)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json(ProbeJson.FromLiteral($$"""{"name": "probe-{{name}}-<run>", "type": 11}"""))
            .Capture("id", out var thread, Label("thread", number))
            .Expect(Expect.Status(201).WithBody("type", Json.Is(11)));
        return thread;
    }

    /// <summary>The label of a capture of a step: two captures of one helper must not share one.</summary>
    public static string Label(string kind, string number) => kind + number.Replace(".", "", StringComparison.Ordinal);
}
