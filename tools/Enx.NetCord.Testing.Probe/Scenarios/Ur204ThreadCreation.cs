using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-204: creating threads (hypotheses T1 to T8 and T34 of <c>rest-validation.md</c>, "Fils", ADR 0020). The main expectation is
/// what the fake of M4-REST-01A does, and, for the events (M4-REST-01E, not delivered), what the ADR intends.
/// </summary>
internal sealed class Ur204ThreadCreation : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-204";

    /// <inheritdoc />
    public string Title => "Threads: creation";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var channel = scenario.TempTextChannel(g1, "ur204", replaces: "CH1");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);

        var first = Message(scenario, "1.0a", "a first message of the bot", channel, "ur204 first");
        // Its own window: the MESSAGE_CREATE of 1.0a, late, would otherwise fall in the window of step 1, which refuses it.
        MessageStep(scenario, "1.0b", "a second message of the bot, the last one", channel, "ur204 second", out var second)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(
                        Dispatch
                            .Named("MESSAGE_CREATE")
                            .Where("content", Json.Is("probe ur204 second"))
                            .Where("author.id", Json.Is(scenario.Bot))
                    )
            );
        var onFirst = FromAMessage(scenario, bot, g1, channel, first, second);
        LastMessage(scenario, bot, g1, channel, out var last);
        Again(scenario, channel, first, onFirst);
        WithoutMessage(scenario, bot, g1, channel, first, last);
        SystemMessage(scenario, channel, second);
        StarterMessage(scenario, channel, last);
        Refusals(scenario, g1);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 2, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, and WITH (by its role or @everyone) View Channels, Manage Channels, Manage Roles, Send Messages, Send Messages in Threads, Create Public Threads, Create Private Threads, Manage Threads, Read Message History, Add Reactions and Pin Messages"
            )
        );
        scenario.Deviation(
            "1: two messages are sent (1.0a, 1.0b) and the thread is made from the first; 1.r reads the channel to show the new message 18"
        );
        scenario.Deviation(
            "2: a third message is sent (2.0): the message 18 of 1 made the channel's second message no longer its last one"
        );
        scenario.Deviation(
            "7: the permission is denied by an overwrite for the bot itself on a temporary channel, never removed from its role; 7.w is added (the same creation with a valid name), which shows the denial bites; 7.b (the route of a message) is added: it declares its permission, so the fake refuses before it reads the body"
        );
        scenario.Deviation(
            "the threads have no cleanup of their own: they are deleted with their temporary channel (step 3.b deletes one)"
        );
    }

    // Step 1: a thread from a message that is not the last: message 18 in the channel.
    private static Ref FromAMessage(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref first, Ref second)
    {
        FromMessage(scenario, "1", "create a thread from the first message, which is not the last", channel, first, "ur204-from")
            .CaptureIfMatched("id", out var thread)
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("id", Json.Is(first))
                    .WithBody("type", Json.Is(11))
                    .WithBody("parent_id", Json.Is(channel))
                    .WithBody("owner_id", Json.Is(scenario.Bot))
                    .Or("another ID than the message's", Expect.Status(201).WithBody("type", Json.Is(11)))
            )
            .Observe("thread", "$")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(
                        ThreadCreated(channel, 11).Where("id", Json.Is(first)),
                        MembersAdded(scenario.Bot).Where("id", Json.Is(first)),
                        OriginUpdated(first),
                        Message18(channel)
                    )
                    .Never(Dispatch.Named("MESSAGE_CREATE").Where("id", Json.Is(first)))
                    .Or("the four events in another order", other =>
                        other.AnyOrder(
                            ThreadCreated(channel, 11).Where("id", Json.Is(first)),
                            MembersAdded(scenario.Bot).Where("id", Json.Is(first)),
                            OriginUpdated(first),
                            Message18(channel)
                        )
                    )
                    .Or("no THREAD_MEMBERS_UPDATE", other =>
                        other
                            .InOrder(ThreadCreated(channel, 11).Where("id", Json.Is(first)), OriginUpdated(first), Message18(channel))
                            .Never("THREAD_MEMBERS_UPDATE")
                    )
                    .Or("no message 18 although the message is not the last", other =>
                        other
                            .InOrder(
                                ThreadCreated(channel, 11).Where("id", Json.Is(first)),
                                MembersAdded(scenario.Bot).Where("id", Json.Is(first)),
                                OriginUpdated(first)
                            )
                            .Never(Message18(channel))
                    )
            );

        scenario
            .Step("1.r", "read the newest message of the channel: the message 18")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "1")
            .Needs(thread)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(18))
                    .WithBody("[0].message_reference.channel_id", Json.Is(first))
                    .Or("no message 18", Expect.Status(200).WithBody("[0].id", Json.Is(second)))
            )
            .Observe("message 18", "[0]");
        return thread;
    }

    // Step 2: the same from the last message of the channel: no message 18.
    private static void LastMessage(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, out Ref last)
    {
        last = Message(scenario, "2.0", "a third message, now the last of the channel", channel, "ur204 last");
        var message = last;
        FromMessage(scenario, "2", "create a thread from the last message of the channel", channel, message, "ur204-last")
            .CaptureIfMatched("id", out var onLast)
            .Expect(Expect.Status(201).WithBody("id", Json.Is(message)).WithBody("type", Json.Is(11)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(
                        ThreadCreated(channel, 11).Where("id", Json.Is(message)),
                        MembersAdded(scenario.Bot).Where("id", Json.Is(message)),
                        OriginUpdated(message)
                    )
                    .Never(Message18(channel))
                    .Or("a message 18 is written for the last message too", other =>
                        other.InOrder(ThreadCreated(channel, 11).Where("id", Json.Is(message)), Message18(channel))
                    )
            );

        scenario
            .Step("2.r", "read the newest message of the channel: still the message of 2.0")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "1")
            .Needs(onLast)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(message))
                    .Or("a message 18 was written", Expect.Status(200).WithBody("[0].type", Json.Is(18)))
            )
            .Observe("newest message", "[0].type");
    }

    // Step 3: a second thread on the same message, then again once the thread is deleted.
    private static void Again(ScenarioBuilder scenario, Ref channel, Ref first, Ref thread)
    {
        FromMessage(scenario, "3.a", "create a second thread on the first message", channel, first, "ur204-twice")
            .Needs(thread)
            .Expect(Expect.Status(400).Code(160004).Or("created", Expect.Status(201)))
            .Observe("error message", "message");
        scenario
            .Step("3.b", "delete the thread of the first message")
            .Rest(HttpMethod.Delete, $"/channels/{thread}")
            .CaptureIfMatched("id", out var deleted)
            .Expect(Expect.Status(200).WithBody("type", Json.Is(11)));
        FromMessage(scenario, "3.c", "create a thread on the first message again", channel, first, "ur204-again")
            .Needs(deleted)
            .Expect(Expect.Status(400).Code(160004).Or("the message opens a new thread once its thread is deleted", Expect.Status(201)))
            .Observe("error message", "message");
    }

    // Step 4: POST /channels/{channel}/threads without type, with type 11, with type 10.
    private static void WithoutMessage(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref first, Ref last)
    {
        scenario
            .Step("4.a", "create a thread without a type: private")
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json($$"""{"name": "probe-ur204-notype-<run>"}""")
            .CaptureIfMatched("id", out var hidden)
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("type", Json.Is(12))
                    .WithBody("thread_metadata.invitable", Json.Is(true))
                    .Or("public by default", Expect.Status(201).WithBody("type", Json.Is(11)))
                    .Or("a type is required", Expect.Status(400).Code(50035))
            )
            .Observe("thread", "$")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(ThreadCreated(channel, 12), MembersAdded(scenario.Bot))
                    .Never(Message18(channel))
                    .Or("a message 18 for a private thread", other => other.InOrder(ThreadCreated(channel, 12), Message18(channel)))
                    .Or("a public thread", other => other.InOrder(ThreadCreated(channel, 11), MembersAdded(scenario.Bot)))
            );
        scenario
            .Step("4.ar", "read the newest message of the channel: no message 18 for the private thread")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "1")
            .Needs(hidden)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(last))
                    .Or(
                        "a message 18 was written for the private thread",
                        Expect.Status(200).WithBody("[0].message_reference.channel_id", Json.Is(hidden))
                    )
                    // A thread made from a message has its ID: this one is the thread 3.c would have opened again.
                    .Or(
                        "the newest message is the message 18 of 3.c",
                        Expect.Status(200).WithBody("[0].message_reference.channel_id", Json.Is(first))
                    )
            )
            .Observe("newest message", "[0].type");

        scenario
            .Step("4.b", "create a public thread (type 11) without a message")
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json($$"""{"name": "probe-ur204-public-<run>", "type": 11}""")
            .CaptureIfMatched("id", out var open)
            .Expect(Expect.Status(201).WithBody("type", Json.Is(11)).WithBody("parent_id", Json.Is(channel)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(ThreadCreated(channel, 11), MembersAdded(scenario.Bot), Message18(channel))
                    .Or("no message 18", other =>
                        other.InOrder(ThreadCreated(channel, 11), MembersAdded(scenario.Bot)).Never(Message18(channel))
                    )
            );
        scenario
            .Step("4.r", "read the message 18 of 4.b: it has the ID of the thread")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "1")
            .Needs(open)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(18))
                    .WithBody("[0].id", Json.Is(open))
                    .WithBody("[0].flags", Json.AnyBit(32))
                    .Or("message 18 with another ID", Expect.Status(200).WithBody("[0].type", Json.Is(18)))
            )
            .Observe("message 18", "[0]");

        scenario
            .Step("4.c", "a news thread (type 10) in a text channel")
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json($$"""{"name": "probe-ur204-news-<run>", "type": 10}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES")
                    .Or("another code on type", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
                    .Or("cannot execute on this channel type", Expect.Status(400).Code(50024))
                    .Or("created", Expect.Status(201))
            )
            .Observe("errors tree", "errors");
    }

    // Step 5: a thread from a system message (a pin).
    private static void SystemMessage(ScenarioBuilder scenario, Ref channel, Ref second)
    {
        scenario
            .Step("5.a", "pin the second message")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{second}")
            .Expect(Expect.Status(204));
        scenario
            .Step("5.b", "read the newest message of the channel: the message of the pin (type 6)")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "1")
            .CaptureIfMatched("[0].id", out var system)
            .Expect(Expect.Status(200).WithBody("[0].type", Json.Is(6)));
        FromMessage(scenario, "5.c", "create a thread from that system message", channel, system, "ur204-system")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50068)
                    .Or("cannot execute on a system message", Expect.Status(400).Code(50021))
                    .Or("another 400", Expect.Status(400))
                    .Or("created", Expect.Status(201))
            )
            .Observe("error message", "message");
    }

    // Step 6: the starter message of the thread of step 2, which has the ID of the thread.
    private static void StarterMessage(ScenarioBuilder scenario, Ref channel, Ref thread)
    {
        scenario
            .Step("6.0", "read the messages of the thread of step 2: the starter message only")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "10")
            .CaptureIfMatched("[0].id", out var starter)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(21))
                    .WithBody("[0].id", Json.Is(thread))
                    .WithBody("[0].message_reference.message_id", Json.Is(thread))
                    .WithBody("[1]", Json.Absent)
                    .Or("a starter with another ID", Expect.Status(200).WithBody("[0].type", Json.Is(21)))
                    .Or("the thread lists no message", Expect.Status(200).WithBody("[0]", Json.Absent))
            )
            .Observe("starter message", "[0]");
        var ordinary = Message(scenario, "6.w", "an ordinary message in that thread", thread, "ur204 ordinary");
        scenario
            .Step("6.w1", "witness: react to the ordinary message")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", thread, "/messages/", ordinary, "/reactions/", Thumb, "/@me"))
            .Expect(Expect.Status(204));
        scenario
            .Step("6.w2", "witness: pin the ordinary message")
            .Rest(HttpMethod.Put, $"/channels/{thread}/messages/pins/{ordinary}")
            .Expect(Expect.Status(204));

        scenario
            .Step("6.a", "pin the starter message")
            .Rest(HttpMethod.Put, $"/channels/{thread}/messages/pins/{starter}")
            .Expect(StarterRefused().Or("pinned", Expect.Status(204)))
            .Observe("error message", "message");
        scenario
            .Step("6.b", "edit the starter message")
            .Rest(HttpMethod.Patch, $"/channels/{thread}/messages/{starter}")
            // The starter cites a message of the parent channel: the guard may not prove it is one of the bot, so the edit is inert.
            .Json($$$"""{"content": "probe ur204 edited", "allowed_mentions": {"parse": []}}""")
            .Expect(StarterRefused().Or("edited", Expect.Status(200)).Or("the author is judged first", Expect.Status(403).Code(50005)))
            .Observe("error message", "message");
        scenario
            .Step("6.c", "react to the starter message")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", thread, "/messages/", starter, "/reactions/", Thumb, "/@me"))
            .Expect(StarterRefused().Or("added", Expect.Status(204)))
            .Observe("error message", "message");
    }

    private static readonly string Thumb = Uri.EscapeDataString("👍");

    private static RestExpectation StarterRefused() =>
        Expect.Status(400).Code(50021).Or("50021 as a 403, like the deletion", Expect.Status(403).Code(50021));

    // Step 7: an empty name without CREATE_PUBLIC_THREADS.
    private static void Refusals(ScenarioBuilder scenario, Ref guild)
    {
        var botRole = OwnRole(scenario, "7.0", guild);
        scenario
            .Step("7.guard", "guard: the bot is no administrator, or its denial would not bite")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var limited)
            .Expect(
                NotGranted(botRole, guild, Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be refused", Expect.Status(200))
            );

        var denied = Channel(
            scenario,
            "7.c",
            "text channel that denies the bot CREATE_PUBLIC_THREADS",
            guild,
            $$"""{"name": "probe-ur204-deny-<run>", "type": 0, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": {{new PermissionMask(
                CreatePublicThreads
            )}}}]}""",
            limited
        );
        var message = Message(scenario, "7.m", "a message of the bot there", denied, "ur204 denied");
        scenario
            .Step("7.w", "witness: a public thread with a valid name is refused there")
            .Rest(HttpMethod.Post, $"/channels/{denied}/threads")
            .Json($$"""{"name": "probe-ur204-refused-<run>", "type": 11}""")
            .Expect(Expect.Status(403).Code(50013).Or("created: the denial does not bite", Expect.Status(201)))
            .Precondition("7.a", "7.b");
        scenario
            .Step("7.a", "create a thread with an empty name there")
            .Rest(HttpMethod.Post, $"/channels/{denied}/threads")
            .Json($$"""{"name": "", "type": 11}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH")
                    .Or("another code on name", Expect.Status(400).Code(50035).FieldErrorPresent("name"))
                    .Or("the permission is judged first", Expect.Status(403).Code(50013))
            )
            .Observe("errors tree", "errors");
        scenario
            .Step("7.b", "the same from the message")
            .Rest(HttpMethod.Post, $"/channels/{denied}/messages/{message}/threads")
            .Json($$"""{"name": ""}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("the body is judged first", Expect.Status(400).Code(50035).FieldErrorPresent("name"))
                    .Or("created", Expect.Status(201))
            )
            .Observe("errors tree", "errors");
    }

    private static DispatchMatcher ThreadCreated(Ref parent, int type) =>
        Dispatch
            .Named("THREAD_CREATE")
            .Where("parent_id", Json.Is(parent))
            .Where("type", Json.Is(type))
            .Where("newly_created", Json.Is(true));

    private static DispatchMatcher MembersAdded(Ref bot) =>
        Dispatch.Named("THREAD_MEMBERS_UPDATE").Where("added_members[0].user_id", Json.Is(bot));

    private static DispatchMatcher OriginUpdated(Ref message) =>
        Dispatch.Named("MESSAGE_UPDATE").Where("id", Json.Is(message)).Where("flags", Json.AnyBit(32)).Where("thread.id", Json.Is(message));

    private static DispatchMatcher Message18(Ref channel) =>
        Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(channel)).Where("type", Json.Is(18)).Observing("id", "flags");
}
