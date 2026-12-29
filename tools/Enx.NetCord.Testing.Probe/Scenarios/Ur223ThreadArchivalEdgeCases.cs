using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-223: edge cases of the archiving and the locking of threads (ADR 0020, § 5; "Fils" of <c>state.md</c>). The writes that name
/// another member are never sent. Step 4 makes 51 threads: it is sent on request only (<c>--steps 4</c>). Step 5 sends the very
/// requests of NetCord's <c>GetJoinedPrivateArchivedGuildThreadsAsync</c>.
/// </summary>
internal sealed class Ur223ThreadArchivalEdgeCases : IProbeScenario
{
    private const int Many = 51;

    private const string ByHand =
        "PUT and DELETE …/thread-members/{user_id} are never sent, whoever the ID names: they notify and expel; do it by hand";

    /// <inheritdoc />
    public string Id => "UR-223";

    /// <inheritdoc />
    public string Title => "Threads: archiving, edge cases";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var channel = scenario.TempTextChannel(g1, "ur223");

        DeclareCostsAndDeviations(scenario);

        PinAndTyping(scenario, channel);
        LockedMembers(scenario, g1);
        Renaming(scenario, channel);
        ManyArchived(scenario, g1);
        PrivateArchived(scenario, g1);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, and WITH View Channels, Manage Channels, Manage Roles, Manage Threads, Pin Messages, Send Messages, Send Messages in Threads, Create Public Threads, Create Private Threads and Read Message History"
            )
        );
        const string channels = "no documented limit: Discord may rate-limit the creation of channels in a guild";
        const string threads = "no documented limit: Discord may rate-limit the creation of threads";
        scenario.CostsOf(Cost.Quota("channels-create", 1, channels), "1.a", "2.0", "4.0", "5.0");
        scenario.CostsOf(Cost.Quota("thread creations", 1, threads), "1.0", "2.a", "3.a", "5.a", "5.b", "5.c");
        scenario.CostsOf(Cost.Quota("thread creations", Many, threads), "4.a");
        scenario.CostsOf(
            Cost.Note($"step 4 is sent on request only (--steps 4): it creates {Many} threads and archives them, one by one"),
            "4.a"
        );
        scenario.Deviation("2: adding and removing another member are left to the user; join and leave are those of @me");
        scenario.Deviation("5: the two requests of NetCord are written by the tool; 5.d is a control with a date as cursor");
    }

    // Step 1: remove a pin, then type, in an archived thread.
    private static void PinAndTyping(ScenarioBuilder scenario, Ref channel)
    {
        var thread = PublicThread(scenario, "1.0", "a public thread of the bot", channel, "ur223");
        var message = Message(scenario, "1.a", "a message there", thread, "ur223 pinned");
        scenario.Step("1.b", "pin it").Rest(HttpMethod.Put, $"/channels/{thread}/messages/pins/{message}").Expect(Expect.Status(204));
        Patch(scenario, "1.c", "archive the thread", thread, $$"""{"archived": true}""")
            .CaptureIfMatched("id", out var archived)
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)));
        scenario
            .Step("1", "remove the pin in the archived thread")
            .Rest(HttpMethod.Delete, $"/channels/{thread}/messages/pins/{message}")
            .Needs(archived)
            .Expect(ThreadArchived().Or("unpinned", Expect.Status(204)))
            .Observe("error message", "message");
        scenario
            .Step("1.t", "start typing in the archived thread")
            .Rest(HttpMethod.Post, $"/channels/{thread}/typing")
            .Needs(archived)
            .Expect(Expect.Status(204).Or("refused: thread is archived", ThreadArchived()))
            .Observe("error message", "message");
        scenario
            .Step("1.r", "read the thread: still archived")
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .Needs(archived)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("thread_metadata.archived", Json.Is(true))
                    .Or("unarchived", Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(false)))
            )
            .Observe("thread metadata", "thread_metadata");
    }

    // Step 2: a locked thread, without Manage Threads. The denial is never taken back: the step has its own channel.
    private static void LockedMembers(ScenarioBuilder scenario, Ref guild)
    {
        var limited = NotAdministrator(scenario, "0.guard", guild, OwnRole(scenario, "0.r", guild));
        var channel = Channel(
            scenario,
            "2.0",
            "a second text channel",
            guild,
            $$"""{"name": "probe-ur223-locked-<run>", "type": 0}""",
            limited
        );
        var thread = PublicThread(scenario, "2.a", "a public thread there", channel, "ur223-locked");
        Patch(scenario, "2.b", "lock it, still active", thread, $$"""{"locked": true}""")
            .CaptureIfMatched("id", out var locked)
            .Expect(Expect.Status(200).WithBody("thread_metadata.locked", Json.Is(true)));
        var denied = DenyManageThreads(scenario, "2.c", "deny the bot MANAGE_THREADS in that channel", channel, limited);
        scenario
            .Step("2.w", "witness: sending in the locked thread is refused")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Needs(locked, denied)
            .Json($$"""{"content": "probe ur223 locked"}""")
            .Expect(Expect.Status(403).Code(160005).Or("sent: the denial does not bite", Expect.Status(200)));
        scenario.Step("2.x", "add another member to the locked thread").NotAutomated(ByHand);
        Member(scenario, "2.d", "leave the locked thread", HttpMethod.Delete, thread).Needs(locked, denied);
        Member(scenario, "2.e", "join it", HttpMethod.Put, thread).Needs(locked, denied);
        scenario
            .Step("2.r", "read the bot as a member: it is one")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{scenario.Bot}")
            .Needs(locked, denied)
            .Expect(Expect.Status(200).Or("not a member", Expect.Status(404).Code(10007)));
        Member(scenario, "2.f", "leave again", HttpMethod.Delete, thread).Needs(locked, denied);
        scenario.Step("2.y", "remove another member from the locked thread").NotAutomated(ByHand);
    }

    // Step 3: renaming a thread the bot is not in.
    private static void Renaming(ScenarioBuilder scenario, Ref channel)
    {
        var thread = PublicThread(scenario, "3.a", "a public thread of the bot", channel, "ur223-renamed");
        Member(scenario, "3.b", "leave it", HttpMethod.Delete, thread);
        scenario
            .Step("3.w", "witness: the bot is not a member")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{scenario.Bot}")
            .Expect(Expect.Status(404).Code(10007).Or("still a member", Expect.Status(200)));
        Patch(scenario, "3.c", "rename it", thread, $$"""{"name": "probe-ur223-renamed2-<run>"}""")
            .CaptureIfMatched("id", out var renamed)
            .Expect(Expect.Status(200));
        scenario
            .Step("3.m", "read the newest message: the renaming one (type 4)")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "1")
            .Needs(renamed)
            .Expect(Expect.Status(200).WithBody("[0].type", Json.Is(4)).WithBody("[0].author.id", Json.Is(scenario.Bot)))
            .Observe("newest message", "[0]");
        scenario
            .Step("3", "read the bot as a member: still none")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{scenario.Bot}")
            .Needs(renamed)
            .Expect(Expect.Status(404).Code(10007).Or("the author of the renaming message is in the thread", Expect.Status(200)));
    }

    // Step 4, on request: the public archived threads of a channel without limit.
    private static void ManyArchived(ScenarioBuilder scenario, Ref guild)
    {
        scenario
            .Step("4.0", "a text channel")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur223-many-<run>", "type": 0}""")
            .Capture("id", out var channel, "channel40")
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201))
            .OnRequest();
        scenario
            .Step("4.a", $"create {Many} public threads")
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json($$"""{"name": "probe-ur223-many-<run>", "type": 11}""")
            .Times(Many)
            .CaptureEach("id", out var threads)
            .Expect(Expect.Status(201))
            .OnRequest();
        scenario
            .Step("4.b", "archive them")
            .ForEach(HttpMethod.Patch, threads, thread => ProbeRoute.From("/channels/", thread))
            .Json($$"""{"archived": true}""")
            .Expect(Expect.Status(200))
            .OnRequest();
        scenario
            .Step("4", "list the public archived threads without limit")
            .Rest(HttpMethod.Get, $"/channels/{channel}/threads/archived/public")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("threads[49]", Json.Present)
                    .WithBody("threads[50]", Json.Absent)
                    .WithBody("has_more", Json.Is(true))
                    .Or("all of them", Expect.Status(200).WithBody("threads[50]", Json.Present).WithBody("has_more", Json.Is(false)))
            )
            .Observe("has more", "has_more")
            .OnRequest();
    }

    // Step 5: NetCord pages the private archived list with a thread ID as cursor.
    private static void PrivateArchived(ScenarioBuilder scenario, Ref guild)
    {
        var channel = Channel(scenario, "5.0", "a third text channel", guild, $$"""{"name": "probe-ur223-private-<run>", "type": 0}""");
        Ref last = null!;
        foreach (var letter in (string[])["a", "b", "c"])
        {
            var number = "5." + letter;
            scenario
                .Step(number, "a private thread, then archived")
                .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
                .Json(ProbeJson.FromLiteral($$"""{"name": "probe-ur223-private-{{letter}}-<run>", "type": 12}"""))
                .Capture("id", out var thread, Label("thread", number))
                .Expect(Expect.Status(201));
            Patch(scenario, number + "r", "archive it", thread, $$"""{"archived": true}""")
                .CaptureIfMatched("id", out last, Label("archived", number))
                .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)));
        }

        scenario
            .Step("5.1", "the first page of NetCord with BatchSize = 2")
            .Rest(HttpMethod.Get, $"/channels/{channel}/threads/archived/private")
            .Query("limit", "2")
            .Needs(last)
            .Capture("threads[1].id", out var cursor)
            .Expect(Expect.Status(200).WithBody("has_more", Json.Is(true)).WithBody("threads[2]", Json.Absent))
            .Observe("threads", "threads");
        scenario
            .Step("5", "its second page: the cursor is the ID of the last thread")
            .Rest(HttpMethod.Get, $"/channels/{channel}/threads/archived/private")
            .Query("limit", "2")
            .Query("before", cursor)
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldErrorPresent("before")
                    .Or("the ID is taken as a cursor", Expect.Status(200))
                    .Or("another 400", Expect.Status(400))
            )
            .Observe("errors tree", "errors")
            .Observe("threads", "threads");
        scenario
            .Step("5.d", "control: a date as cursor is taken")
            .Rest(HttpMethod.Get, $"/channels/{channel}/threads/archived/private")
            .Query("limit", "2")
            .Query("before", "2100-01-01T00:00:00")
            .Needs(last)
            .Expect(Expect.Status(200).WithBody("threads[1]", Json.Present))
            .Observe("threads", "threads");
    }

    private static StepBuilder Member(ScenarioBuilder scenario, string number, string title, HttpMethod method, Ref thread) =>
        scenario
            .Step(number, title)
            .Rest(method, $"/channels/{thread}/thread-members/@me")
            .Expect(Expect.Status(204).Or("refused: thread is locked", Expect.Status(403).Code(160005)))
            .Observe("error message", "message");
}
