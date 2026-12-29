using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-215: what a thread refuses, and its starter message (hypotheses T36 to T39 of <c>rest-validation.md</c>, "Fils"). The main
/// expectation is what the fake intends (ADR 0020); each refusal has a witness, the same request where it must pass, so that a
/// missing permission is not read as a refusal of the thread.
/// </summary>
internal sealed class Ur215ThreadRefusals : IProbeScenario
{
    private const long HasThread = 32;

    /// <inheritdoc />
    public string Id => "UR-215";

    /// <inheritdoc />
    public string Title => "Threads: refusals and the starter message";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var channel = scenario.TempTextChannel(g1, "ur215");

        DeclareCostsAndDeviations(scenario);

        var origin = Message(scenario, "0.a", "a message of the bot, which will have the thread", channel, "ur215 origin");
        FromMessage(scenario, "0.b", "create a thread from it", channel, origin, "ur215")
            .Capture("id", out var thread)
            .Expect(Expect.Status(201).WithBody("type", Json.Is(11)));
        scenario
            .Step("0.c", "read the starter message of the thread")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "10")
            .CaptureIfMatched("[0].id", out var starter)
            .Expect(Expect.Status(200).WithBody("[0].type", Json.Is(21)).WithBody("[1]", Json.Absent))
            .Observe("starter message", "[0]");
        var ordinary = Message(scenario, "0.d", "an ordinary message in the thread, for the witnesses", thread, "ur215 ordinary");

        ChannelRoutes(scenario, channel, thread);
        Starter(scenario, channel, thread, starter, ordinary);

        scenario
            .Step("4", "look for a thread in the channel selector of the permissions of a command")
            .NotAutomated(
                "Server Settings > Integrations > a command is a screen of the client: no route reads what its selector offers, and a press of Enter would prove nothing; look by hand"
            );

        Forward(scenario, channel, origin);
        Positions(scenario, g1, thread);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has (by its role or @everyone) View Channels, Manage Channels, Manage Roles, Manage Webhooks, Create Invite, Send Messages, Send TTS Messages, Send Messages in Threads, Create Public Threads and Read Message History"
            )
        );
        scenario.Deviation("the thread is made from a message of a temporary channel; the threads are deleted with it");
        scenario.Deviation(
            "witnesses are added (1.w*, 2.w*, 5.r): the same request on the text channel, or about an ordinary message, must pass"
        );
        scenario.Deviation(
            "1: the overwrite names the bot and only denies Send TTS Messages, which the run never uses; the invite lasts 300 seconds"
        );
        scenario.Deviation("3 is run last: a thread has no position anyway, so reading it proves nothing unless the batch is accepted");
    }

    // Step 1: the four routes that want a guild channel.
    private static void ChannelRoutes(ScenarioBuilder scenario, Ref channel, Ref thread)
    {
        // It denies what the run never uses, so that the read back shows something without changing what the bot can do.
        var noTts = new PermissionMask(UrPermissions.SendTtsMessages);
        scenario
            .Step("1.w1", "witness: put an overwrite on the text channel")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{scenario.Bot}")
            .Json($$"""{"type": 1, "allow": "0", "deny": {{noTts}}}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/permissions/{scenario.Bot}")
            .Expect(Expect.Status(204));
        scenario
            .Step("1.w1r", "witness: read the overwrite back")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .CaptureIfMatched("permission_overwrites[0].id", out var mayOverwrite)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("permission_overwrites[0].id", Json.Is(scenario.Bot))
                    .WithBody("permission_overwrites[0].deny", Json.Is("4096"))
            );
        scenario
            .Step("1.a", "put the same overwrite on the thread")
            .Rest(HttpMethod.Put, $"/channels/{thread}/permissions/{scenario.Bot}")
            .Needs(mayOverwrite)
            .Json($$"""{"type": 1, "allow": "0", "deny": {{noTts}}}""")
            .Expect(NotOnAThread().Or("accepted", Expect.Status(204)))
            .Observe("error message", "message");

        scenario
            .Step("1.w2", "witness: create an invite to the text channel")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .CaptureSecret("code", "invite", out var code)
            .CaptureIfMatched("channel.id", out var mayInvite)
            .Cleanup(HttpMethod.Delete, $"/invites/{code}")
            .Expect(Expect.Status(200));
        scenario
            .Step("1.b", "create an invite to the thread")
            .Rest(HttpMethod.Post, $"/channels/{thread}/invites")
            .Needs(mayInvite)
            .Json($$"""{"max_age": 300, "unique": true}""")
            .Expect(NotOnAThread().Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");

        scenario
            .Step("1.w3", "witness: create a webhook in the text channel")
            .Rest(HttpMethod.Post, $"/channels/{channel}/webhooks")
            .Json($$"""{"name": "probe-ur215-<run>"}""")
            .Capture("id", out var webhook)
            .CaptureSecret("token", "webhook-token", out _, "webhookToken")
            .Cleanup(HttpMethod.Delete, $"/webhooks/{webhook}")
            .CaptureIfMatched("channel_id", out var mayHook)
            .Expect(Expect.Status(200));
        scenario
            .Step("1.c", "create a webhook in the thread")
            .Rest(HttpMethod.Post, $"/channels/{thread}/webhooks")
            .Needs(mayHook)
            .Json($$"""{"name": "probe-ur215-<run>"}""")
            .Expect(NotOnAThread().Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");

        scenario
            .Step("1.w4", "witness: create a thread without a message in the text channel")
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json($$"""{"name": "probe-ur215-witness-<run>", "type": 11}""")
            .CaptureIfMatched("parent_id", out var mayThread)
            .Expect(Expect.Status(201));
        scenario
            .Step("1.d", "create a thread in the thread")
            .Rest(HttpMethod.Post, $"/channels/{thread}/threads")
            .Needs(mayThread)
            .Json($$"""{"name": "probe-ur215-inner-<run>", "type": 11}""")
            .Expect(NotOnAThread().Or("accepted", Expect.Status(201)))
            .Observe("error message", "message");
    }

    private static RestExpectation NotOnAThread() =>
        Expect
            .Status(400)
            .Code(50024)
            .Or("missing permissions", Expect.Status(403).Code(50013))
            .Or("invalid form body", Expect.Status(400).Code(50035))
            .Or("unknown channel", Expect.Status(404).Code(10003));

    // Step 2: reply to the starter message, then forward it.
    private static void Starter(ScenarioBuilder scenario, Ref channel, Ref thread, Ref starter, Ref ordinary)
    {
        scenario
            .Step("2.w1", "witness: reply to the ordinary message of the thread")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Json($$$"""{"content": "probe ur215 reply", "message_reference": {"message_id": {{{ordinary}}}}}""")
            .CaptureIfMatched("id", out var replies)
            .Expect(Expect.Status(200).WithBody("type", Json.Is(19)));
        scenario
            .Step("2.a", "reply to the starter message")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Needs(starter, replies)
            .Json($$$"""{"content": "probe ur215 reply", "message_reference": {"message_id": {{{starter}}}}}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldErrorPresent("message_reference")
                    .Or("cannot execute on a system message", Expect.Status(400).Code(50021))
                    .Or("another 400", Expect.Status(400))
                    .Or("sent", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("2.w2", "witness: forward the ordinary message to the text channel")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"message_reference": {"type": 1, "message_id": {{{ordinary}}}, "channel_id": {{{thread}}}}}""")
            .CaptureIfMatched("id", out var forwards)
            .Expect(Expect.Status(200).WithBody("message_reference.type", Json.Is(1)));
        scenario
            .Step("2.b", "forward the starter message")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Needs(starter, forwards)
            .Json($$$"""{"message_reference": {"type": 1, "message_id": {{{starter}}}, "channel_id": {{{thread}}}}}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50021)
                    .Or("invalid form body", Expect.Status(400).Code(50035))
                    .Or("another 400", Expect.Status(400))
                    .Or("forwarded", Expect.Status(200))
            )
            .Observe("error message", "message");
    }

    // Step 3: the batch of positions with the ID of a thread.
    private static void Positions(ScenarioBuilder scenario, Ref guild, Ref thread)
    {
        scenario
            .Step("3", "give the thread a position in the batch of the channels of the guild")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/channels")
            .Json($$"""[{"id": {{thread}}, "position": 1}]""")
            .Expect(
                Expect
                    .Status(204)
                    .Or("cannot execute on this channel type", Expect.Status(400).Code(50024))
                    .Or("invalid form body", Expect.Status(400).Code(50035))
                    .Or("unknown channel", Expect.Status(404).Code(10003))
            )
            .Observe("error message", "message")
            .Precondition("3.r");
        scenario
            .Step("3.r", "read the thread: no position")
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("position", Json.Absent)
                    .Or("the thread holds a position", Expect.Status(200).WithBody("position", Json.Present))
            )
            .Observe("thread", "$");
    }

    // Step 5: the snapshot of a message that has a thread.
    private static void Forward(ScenarioBuilder scenario, Ref channel, Ref origin)
    {
        scenario
            .Step("5.r", "witness: the message of the thread has HAS_THREAD")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{origin}")
            .CaptureIfMatched("id", out var flagged)
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(HasThread)));
        scenario
            .Step("5", "forward it and read the flags of the snapshot")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Needs(flagged)
            .Json($$$"""{"message_reference": {"type": 1, "message_id": {{{origin}}}, "channel_id": {{{channel}}}}}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("message_snapshots[0].message.flags", Json.NoBit(HasThread))
                    .Or(
                        "the snapshot keeps HAS_THREAD",
                        Expect.Status(200).WithBody("message_snapshots[0].message.flags", Json.AnyBit(HasThread))
                    )
                    .Or("the snapshot has no flags at all", Expect.Status(200).WithBody("message_snapshots[0].message", Json.Present))
            )
            .Observe("snapshot", "message_snapshots[0].message");
    }
}
