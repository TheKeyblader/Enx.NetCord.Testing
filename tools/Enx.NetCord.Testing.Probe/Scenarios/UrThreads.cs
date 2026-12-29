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

    /// <summary>What Discord answers to a write an archived thread does not take.</summary>
    public static RestExpectation ThreadArchived() => Expect.Status(400).Code(50083);

    /// <summary>A change of a thread; the caller expects what it judges.</summary>
    public static StepBuilder Patch(ScenarioBuilder scenario, string number, string title, Ref thread, ProbeJson body) =>
        scenario.Step(number, title).Rest(HttpMethod.Patch, $"/channels/{thread}").Json(body);

    /// <summary>
    /// The guard of a denial written for the bot: nothing would be refused to an administrator. Keeps the first role of the guild,
    /// for the steps that <c>Needs</c> it.
    /// </summary>
    public static Ref NotAdministrator(ScenarioBuilder scenario, string number, Ref guild, Ref botRole)
    {
        scenario
            .Step(number, "guard: the bot is no administrator, or no denial would bite")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var limited)
            .Expect(
                UrPermissions
                    .NotGranted(botRole, guild, UrPermissions.Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be refused", Expect.Status(200))
            );
        return limited;
    }

    /// <summary>Denies the bot <c>MANAGE_THREADS</c> on a channel, then reads the overwrite back: what rests on the denial needs the value.</summary>
    public static Ref DenyManageThreads(ScenarioBuilder scenario, string number, string title, Ref channel, Ref limited)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{scenario.Bot}")
            .Needs(limited)
            .Json($$$"""{"type": 1, "deny": {{{new PermissionMask(ManageThreads)}}}}""")
            .Expect(Expect.Status(204));
        scenario
            .Step(number + "r", "read the overwrite back")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .CaptureIfMatched("permission_overwrites[0].id", out var denied, Label("denied", number))
            .Expect(Expect.Status(200).WithBody("permission_overwrites[0].id", Json.Is(scenario.Bot)));
        return denied;
    }

    /// <summary>A webhook of the run in <paramref name="channel"/>, deleted at the end.</summary>
    public static (Ref Id, SecretRef Token) Webhook(ScenarioBuilder scenario, string number, string title, Ref channel, string name)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/webhooks")
            .Json(ProbeJson.FromLiteral($$"""{"name": "probe-{{name}}-<run>"}"""))
            .Capture("id", out var id, Label("webhook", number))
            .CaptureSecret("token", "webhook-token", out var token, Label("token", number))
            .Cleanup(HttpMethod.Delete, $"/webhooks/{id}")
            .Expect(Expect.Status(200));
        return (id, token);
    }

    /// <summary>The label of a capture of a step: two captures of one helper must not share one.</summary>
    public static string Label(string kind, string number) => kind + number.Replace(".", "", StringComparison.Ordinal);
}
