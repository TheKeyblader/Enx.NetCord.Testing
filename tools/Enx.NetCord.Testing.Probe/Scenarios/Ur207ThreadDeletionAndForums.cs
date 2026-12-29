using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-207: deleting threads, and the tags and pins of forums (hypotheses T21 and T24 to T26 of <c>rest-validation.md</c>, "Fils").
/// The main expectation is what ADR 0020 intends (the deletion, M4-REST-01C, and the forums, M4-REST-01D, are not delivered).
/// </summary>
internal sealed class Ur207ThreadDeletionAndForums : IProbeScenario
{
    private const long HasThread = 32;
    private const long Pinned = 2;

    /// <inheritdoc />
    public string Id => "UR-207";

    /// <inheritdoc />
    public string Title => "Threads: deletion and forums";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var channel = scenario.TempTextChannel(g1, "ur207");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);
        DeleteAThread(scenario, bot, g1, channel);
        DeleteTheParent(scenario, bot, g1);
        var (forum, tag) = Forum(scenario, g1);
        var (post, starter) = Posts(scenario, forum, tag);
        Tags(scenario, forum);
        FirstMessageOfAPost(scenario, post, starter);
        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 3, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: $G1 has Community (steps 3 to 5 need a forum); the bot of $G1 has (by its role or @everyone) View Channels, Manage Channels, Manage Threads, Send Messages, Send Messages in Threads, Create Public Threads and Read Message History"
            )
        );
        scenario.Deviation("3 is run after 4 and the pins of 5: an accepted list of tags would replace the tag they use");
        scenario.Deviation(
            "5: the post whose first message is deleted is the pinned one; that is done last (5.c, 5.r), since reading the post proves nothing unless the deletion is accepted"
        );
    }

    // Step 1: delete the thread of a message.
    private static void DeleteAThread(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel)
    {
        var origin = Message(scenario, "1.0a", "a message of the bot", channel, "ur207 origin");
        var edited = Dispatch.Named("MESSAGE_UPDATE").Where("id", Json.Is(origin));
        // Its own window: the MESSAGE_UPDATE of the creation, late, would otherwise fall in the window of step 1.
        FromMessage(scenario, "1.0b", "create a thread from it", channel, origin, "ur207")
            .CaptureIfMatched("id", out var thread)
            .Expect(Expect.Status(201))
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(edited).Or("no MESSAGE_UPDATE", other => other.Never(edited)));
        scenario
            .Step("1.0c", "witness: the message has its thread")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{origin}")
            .Needs(thread)
            .CaptureIfMatched("thread.id", out var shown)
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(HasThread)).WithBody("thread.id", Json.Is(thread)));
        var deleted = Dispatch.Named("THREAD_DELETE").Where("id", Json.Is(thread));
        scenario
            .Step("1", "delete the thread")
            .Rest(HttpMethod.Delete, $"/channels/{thread}")
            .Needs(shown)
            .CaptureIfMatched("id", out var gone)
            .Expect(Expect.Status(200).WithBody("id", Json.Is(thread)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(deleted)
                    .Never(edited)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("the message is updated too", other => other.AnyOrder(deleted, edited))
            );
        scenario
            .Step("1.r", "read the message again: it keeps HAS_THREAD and loses thread")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{origin}")
            .Needs(gone)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("flags", Json.AnyBit(HasThread))
                    .WithBody("thread", Json.Absent)
                    .Or("the flag goes with the thread", Expect.Status(200).WithBody("flags", Json.NoBit(HasThread)))
                    .Or("the thread stays", Expect.Status(200).WithBody("thread", Json.Present))
            )
            .Observe("message", "$");
    }

    // Step 2: delete a channel with two active threads.
    private static void DeleteTheParent(ScenarioBuilder scenario, GatewayHandle bot, Ref guild)
    {
        var channel = Channel(scenario, "2.0", "a second text channel", guild, $$"""{"name": "probe-ur207-parent-<run>", "type": 0}""");
        var first = PublicThread(scenario, "2.0a", "a first thread there", channel, "ur207-one");
        var second = PublicThread(scenario, "2.0b", "a second thread there", channel, "ur207-two");
        var deleted = Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(channel));
        scenario
            .Step("2", "delete the channel and its two active threads")
            .Rest(HttpMethod.Delete, $"/channels/{channel}")
            .Needs(first, second)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(deleted)
                    .Never("THREAD_DELETE")
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("THREAD_DELETE sent for a thread", other => other.InOrder(Dispatch.Named("THREAD_DELETE")))
            );
    }

    private static (Ref Forum, Ref Tag) Forum(ScenarioBuilder scenario, Ref guild)
    {
        scenario
            .Step("4.0", "a forum with one tag")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur207-forum-<run>", "type": 15, "available_tags": [{"name": "probe"}]}""")
            .Capture("id", out var forum)
            .Capture("available_tags[0].id", out var tag)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)));
        return (forum, tag);
    }

    // Steps 4 and 5: tags of posts, then pinned posts.
    private static (Ref Post, Ref Starter) Posts(ScenarioBuilder scenario, Ref forum, Ref tag)
    {
        scenario
            .Step("4.w", "witness: a post without a tag")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Json($$"""{"name": "probe-ur207-first-<run>", "message": {"content": "probe ur207 first"} }""")
            .Capture("id", out var first)
            .Capture("message.id", out var starter)
            .Expect(Expect.Status(201));
        scenario
            .Step("4.a", "a post with an unknown tag")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Needs(first)
            .Json(
                $$$"""{"name": "probe-ur207-unknown-<run>", "message": {"content": "probe ur207 unknown"}, "applied_tags": [{{{scenario.Unknown}}}]}"""
            )
            .Expect(Expect.Status(400).Code(10087).Or("invalid form body", Expect.Status(400).Code(50035)).Or("posted", Expect.Status(201)))
            .Observe("error message", "message");
        scenario
            .Step("4.b0", "require a tag on the forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"flags": 16}""")
            .CaptureIfMatched("id", out var required)
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(16)));
        scenario
            .Step("4.b", "a post without a tag on a forum that requires one")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Needs(required)
            .Json($$"""{"name": "probe-ur207-notag-<run>", "message": {"content": "probe ur207 no tag"} }""")
            .Expect(Expect.Status(400).Code(40067).Or("invalid form body", Expect.Status(400).Code(50035)).Or("posted", Expect.Status(201)))
            .Observe("error message", "message");
        scenario
            .Step("4.w2", "witness: a post with the tag of the forum")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Needs(required)
            .Json($$$"""{"name": "probe-ur207-second-<run>", "message": {"content": "probe ur207 second"}, "applied_tags": [{{{tag}}}]}""")
            .Capture("id", out var second)
            .Expect(Expect.Status(201));

        scenario
            .Step("5.a", "pin the first post")
            .Rest(HttpMethod.Patch, $"/channels/{first}")
            .Json($$"""{"flags": 2}""")
            .CaptureIfMatched("id", out var pinned)
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(Pinned)));
        scenario
            .Step("5.b", "pin the second post")
            .Rest(HttpMethod.Patch, $"/channels/{second}")
            .Needs(pinned)
            .Json($$"""{"flags": 2}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(30047)
                    .Or("pinned too", Expect.Status(200).WithBody("flags", Json.AnyBit(Pinned)))
                    .Or("another 400", Expect.Status(400))
            )
            .Observe("error message", "message");
        return (first, starter);
    }

    // The end of step 5: nothing but the read depends on the deletion, and nothing follows it but the disconnection.
    private static void FirstMessageOfAPost(ScenarioBuilder scenario, Ref post, Ref starter)
    {
        scenario
            .Step("5.c", "delete the first message of a post")
            .Rest(HttpMethod.Delete, $"/channels/{post}/messages/{starter}")
            .Expect(Expect.Status(204).Or("refused as a system message", Expect.Status(403).Code(50021)))
            .Precondition("5.r");
        scenario
            .Step("5.r", "read the post: it remains")
            .Rest(HttpMethod.Get, $"/channels/{post}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(post)).Or("the post is deleted", Expect.Status(404).Code(10003)))
            .Observe("post", "$");
    }

    // Step 3: the bounds of the tags of a forum.
    private static void Tags(ScenarioBuilder scenario, Ref forum)
    {
        Tags(
                scenario,
                "3.a",
                "two tags of the same name",
                forum,
                ProbeJson.FromLiteral("""{"available_tags": [{"name": "twice"}, {"name": "twice"}]}""")
            )
            .Expect(
                Expect.Status(400).Code(40061).Or("invalid form body", Expect.Status(400).Code(50035)).Or("accepted", Expect.Status(200))
            );
        Tags(
                scenario,
                "3.b",
                "a tag name of 21 characters",
                forum,
                ProbeJson.FromLiteral("""{"available_tags": [{"name": "abcdefghijklmnopqrstu"}]}""")
            )
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldErrorPresent("available_tags")
                    .Or("another 400", Expect.Status(400))
                    .Or("accepted", Expect.Status(200))
            );
        var many = string.Join(", ", Enumerable.Range(1, 21).Select(index => $$"""{"name": "t{{index}}"}"""));
        Tags(scenario, "3.c", "21 tags", forum, ProbeJson.FromLiteral($$"""{"available_tags": [{{many}}]}"""))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("available_tags", "BASE_TYPE_MAX_LENGTH")
                    .Or("maximum number of tags reached", Expect.Status(400).Code(30048))
                    .Or("another 400", Expect.Status(400))
                    .Or("accepted", Expect.Status(200))
            );
    }

    private static StepBuilder Tags(ScenarioBuilder scenario, string number, string title, Ref forum, ProbeJson body) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json(body)
            .Observe("errors tree", "errors")
            .Observe("error message", "message");
}
