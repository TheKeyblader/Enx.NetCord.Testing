using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-206: archiving, locking and permissions of threads (hypotheses T15 to T20, T30 and T33 of <c>rest-validation.md</c>,
/// "Fils"). The main expectation is what ADR 0020 intends (M4-REST-01C, not delivered). The bot loses a permission by an overwrite
/// for itself on a temporary channel, never from its role, and never takes it back: a channel is used for one side only.
/// </summary>
internal sealed class Ur206ThreadArchiving : IProbeScenario
{
    private static readonly string Thumb = Uri.EscapeDataString("👍");
    private static readonly string Party = Uri.EscapeDataString("🎉");

    /// <inheritdoc />
    public string Id => "UR-206";

    /// <inheritdoc />
    public string Title => "Threads: archiving, locking and permissions";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var channel = scenario.TempTextChannel(g1, "ur206");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);
        var botRole = OwnRole(scenario, "0.r", g1);
        scenario
            .Step("0.guard", "guard: the bot is no administrator, or no denial would bite")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var limited)
            .Expect(
                NotGranted(botRole, g1, Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be refused", Expect.Status(200))
            );

        var thread = PublicThread(scenario, "0.a", "a public thread of the bot", channel, "ur206");
        var archived = Archived(scenario, bot, g1, thread);
        Unarchiving(scenario, bot, g1, thread, archived);
        Renaming(scenario, bot, g1, thread);
        LockedAndArchived(scenario, channel, thread, limited);
        LockedAndActive(scenario, g1, limited);
        WithoutManageThreads(scenario, bot, g1, operatorUser, limited);

        WithoutSendMessages(scenario, g1, limited);
        scenario
            .Step("7", "create a thread that archives after 60 minutes and read it after 61")
            .NotAutomated("the run would sit idle for an hour: create it by hand (auto_archive_duration 60) and read it later");

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 5, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: $G1 has Community (step 5 needs a forum); the bot of $G1 has ONE role, WITHOUT Administrator, and WITH (by its role or @everyone) View Channels, Manage Channels, Manage Roles, Manage Webhooks, Manage Messages, Manage Threads, Send Messages, Send Messages in Threads, Create Public Threads, Create Private Threads, Read Message History, Add Reactions, Attach Files, Embed Links and Send TTS Messages"
            )
        );
        scenario.Deviation("4 is run before 3, while the bot still has Manage Threads in the channel");
        scenario.Deviation(
            "3: the locked active thread is a second one, in a second channel: the denial is never taken back, so no step depends on the bot restoring a permission it denied itself"
        );
        scenario.Deviation(
            "5: the other creator of a forum post is a webhook (thread_name); the other private thread is made by $Operator, by one gesture"
        );
        scenario.Deviation("6: @everyone is written with allowed_mentions {\"parse\": []}: nobody is notified");
    }

    // Step 1: what an archived thread takes.
    private static Ref Archived(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref thread)
    {
        var first = Message(scenario, "1.0a", "a message in the thread", thread, "ur206 first");
        var second = Message(scenario, "1.0b", "another message", thread, "ur206 second");
        scenario
            .Step("1.0c", "react to the first message before the archiving")
            .Rest(HttpMethod.Put, Reaction(thread, first, Thumb))
            .Expect(Expect.Status(204));
        Patch(scenario, "1", "archive the thread", thread, $$"""{"archived": true}""")
            .CaptureIfMatched("id", out var archived)
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)))
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Updated(thread, archived: true)));

        scenario
            .Step("1.a", "edit a message of the archived thread")
            .Rest(HttpMethod.Patch, $"/channels/{thread}/messages/{first}")
            .Needs(archived)
            .Json($$"""{"content": "probe ur206 edited"}""")
            .Expect(ThreadArchived().Or("edited", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("1.b", "react in the archived thread")
            .Rest(HttpMethod.Put, Reaction(thread, first, Party))
            .Needs(archived)
            .Expect(ThreadArchived().Or("added", Expect.Status(204)))
            .Observe("error message", "message");
        scenario
            .Step("1.c", "pin in the archived thread")
            .Rest(HttpMethod.Put, $"/channels/{thread}/messages/pins/{first}")
            .Needs(archived)
            .Expect(ThreadArchived().Or("pinned", Expect.Status(204)))
            .Observe("error message", "message");
        scenario
            .Step("1.d", "remove a reaction in the archived thread")
            .Rest(HttpMethod.Delete, Reaction(thread, first, Thumb))
            .Needs(archived)
            .Expect(Expect.Status(204).Or("refused: thread is archived", ThreadArchived()));
        scenario
            .Step("1.e", "delete a message of the archived thread")
            .Rest(HttpMethod.Delete, $"/channels/{thread}/messages/{second}")
            .Needs(archived)
            .Expect(Expect.Status(204).Or("refused: thread is archived", ThreadArchived()));
        ReadThread(scenario, "1.r", "read the thread: neither unarchived it", thread, archived: true).Needs(archived);
        return archived;
    }

    // Step 2: writing in an archived thread unarchives it, and the order of the events.
    private static void Unarchiving(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref thread, Ref archived)
    {
        var update = Updated(thread, archived: false);
        var member = Dispatch.Named("THREAD_MEMBER_UPDATE").Where("id", Json.Is(thread));
        var created = Created(thread, 0);
        scenario
            .Step("2", "send a message in the archived thread")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Needs(archived)
            .Json($$"""{"content": "probe ur206 unarchives"}""")
            .Expect(Expect.Status(200).Or("refused: thread is archived", ThreadArchived()))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(update, member, created)
                    .Or("another order", other => other.AnyOrder(update, member, created))
                    .Or("no THREAD_MEMBER_UPDATE", other => other.InOrder(update, created).Never("THREAD_MEMBER_UPDATE"))
            );
        ReadThread(scenario, "2.r", "read the thread: unarchived", thread, archived: false).Needs(archived);
    }

    // Step 4: renaming, archived then active.
    private static void Renaming(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref thread)
    {
        Patch(scenario, "4.0", "archive the thread again", thread, $$"""{"archived": true}""")
            .CaptureIfMatched("id", out var archived)
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)));
        Patch(scenario, "4.a", "rename the archived thread without archived: false", thread, $$"""{"name": "probe-ur206-a-<run>"}""")
            .Needs(archived)
            .Expect(ThreadArchived().Or("renamed", Expect.Status(200)))
            .Observe("error message", "message");
        Patch(scenario, "4.b", "unarchive it", thread, $$"""{"archived": false}""")
            .CaptureIfMatched("id", out var active)
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(false)));
        // The new name, which a window cannot write with <run>, tells this THREAD_UPDATE from the one of 4.b.
        var renamed = Dispatch.Named("THREAD_UPDATE").Where("id", Json.Is(thread)).Where("name", Json.Is("probe-ur206-renamed"));
        Patch(scenario, "4.c", "rename the active thread", thread, $$"""{"name": "probe-ur206-renamed"}""")
            .Needs(active)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(renamed, Created(thread, 4))
                    .Or("no message of type 4", other => other.InOrder(renamed).Never(Created(thread, 4)))
            );
    }

    // Step 3, first half: archived and locked, without Manage Threads.
    private static void LockedAndArchived(ScenarioBuilder scenario, Ref channel, Ref thread, Ref limited)
    {
        var deleted = Message(scenario, "3.0a", "a message to delete", thread, "ur206 a");
        var bulk1 = Message(scenario, "3.0b", "a first message of a batch", thread, "ur206 b");
        var bulk2 = Message(scenario, "3.0c", "a second message of the batch", thread, "ur206 c");
        var reacted = Message(scenario, "3.0d", "a message to react to", thread, "ur206 d");
        scenario.Step("3.0e", "react to it").Rest(HttpMethod.Put, Reaction(thread, reacted, Thumb)).Expect(Expect.Status(204));
        Patch(scenario, "3.0f", "archive and lock the thread", thread, $$"""{"archived": true, "locked": true}""")
            .CaptureIfMatched("id", out var locked)
            .Expect(
                Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)).WithBody("thread_metadata.locked", Json.Is(true))
            );
        var denied = Deny(scenario, "3.0g", "deny the bot MANAGE_THREADS in the channel", channel, limited);

        Refused(scenario, "3.b", "delete its own message", HttpMethod.Delete, $"/channels/{thread}/messages/{deleted}")
            .Needs(locked, denied);
        Refused(scenario, "3.c", "delete a batch", HttpMethod.Post, $"/channels/{thread}/messages/bulk-delete")
            .Needs(locked, denied)
            .Json($$$"""{"messages": [{{{bulk1}}}, {{{bulk2}}}]}""");
        Refused(scenario, "3.d", "remove its own reaction", HttpMethod.Delete, Reaction(thread, reacted, Thumb)).Needs(locked, denied);
        // Last: a send that is accepted unarchives the thread, and the three writes above would no longer be in an archived one.
        Refused(scenario, "3.a", "send in the locked archived thread", HttpMethod.Post, $"/channels/{thread}/messages")
            .Needs(locked, denied)
            .Json($$"""{"content": "probe ur206 locked"}""");
    }

    // Step 3, second half: locked and active, the same three writes pass.
    private static void LockedAndActive(ScenarioBuilder scenario, Ref guild, Ref limited)
    {
        var channel = Channel(
            scenario,
            "3.1",
            "a second text channel",
            guild,
            $$"""{"name": "probe-ur206-active-<run>", "type": 0}""",
            limited
        );
        var thread = PublicThread(scenario, "3.1a", "a public thread there", channel, "ur206-active");
        var deleted = Message(scenario, "3.1b", "a message to delete", thread, "ur206 e");
        var bulk1 = Message(scenario, "3.1c", "a first message of a batch", thread, "ur206 f");
        var bulk2 = Message(scenario, "3.1d", "a second message of the batch", thread, "ur206 g");
        var reacted = Message(scenario, "3.1e", "a message to react to", thread, "ur206 h");
        scenario.Step("3.1f", "react to it").Rest(HttpMethod.Put, Reaction(thread, reacted, Thumb)).Expect(Expect.Status(204));
        Patch(scenario, "3.1g", "lock the thread, still active", thread, $$"""{"locked": true}""")
            .CaptureIfMatched("id", out var locked)
            .Expect(Expect.Status(200).WithBody("thread_metadata.locked", Json.Is(true)));
        var denied = Deny(scenario, "3.1h", "deny the bot MANAGE_THREADS in that channel", channel, limited);

        Refused(scenario, "3.e", "witness: sending in the locked thread is refused", HttpMethod.Post, $"/channels/{thread}/messages")
            .Needs(locked, denied)
            .Json($$"""{"content": "probe ur206 locked"}""");
        // A refusal gives nothing to capture: that the thread took no message is what shows the denial bites.
        scenario
            .Step("3.er", "witness: the newest message of the thread is still the last one made before the denial")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "1")
            .Needs(locked, denied)
            .CaptureIfMatched("[0].id", out var refused)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(reacted))
                    .Or("the send went through", Expect.Status(200).WithBody("[0].content", Json.Is("probe ur206 locked")))
            );
        Passes(scenario, "3.f", "delete its own message", HttpMethod.Delete, $"/channels/{thread}/messages/{deleted}")
            .Needs(locked, denied, refused);
        Passes(scenario, "3.g", "delete a batch", HttpMethod.Post, $"/channels/{thread}/messages/bulk-delete")
            .Needs(locked, denied, refused)
            .Json($$$"""{"messages": [{{{bulk1}}}, {{{bulk2}}}]}""");
        Passes(scenario, "3.h", "remove its own reaction", HttpMethod.Delete, Reaction(thread, reacted, Thumb))
            .Needs(locked, denied, refused);
    }

    // Step 5: the fields of a thread without Manage Threads, by the creator of the thread and by another.
    private static void WithoutManageThreads(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref operatorUser, Ref limited)
    {
        var mask = new PermissionMask(UrThreads.ManageThreads);
        scenario
            .Step("5.0", "a forum with a tag, that denies the bot MANAGE_THREADS")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Needs(limited)
            .Json(
                $$$"""{"name": "probe-ur206-forum-<run>", "type": 15, "available_tags": [{"name": "probe"}], "permission_overwrites": [{"id": {{{scenario.Bot}}}, "type": 1, "deny": {{{mask}}}}]}"""
            )
            .Capture("id", out var forum)
            .Capture("available_tags[0].id", out var tag)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)));
        scenario
            .Step("5.0r", "read the overwrite of the forum back")
            .Rest(HttpMethod.Get, $"/channels/{forum}")
            .CaptureIfMatched("permission_overwrites[0].id", out var deniedForum)
            .Expect(Expect.Status(200).WithBody("permission_overwrites[0].id", Json.Is(scenario.Bot)));
        scenario
            .Step("5.1", "a post of the bot")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Json($$"""{"name": "probe-ur206-own-<run>", "message": {"content": "probe ur206 own"} }""")
            .Capture("id", out var own)
            .Expect(Expect.Status(201));
        scenario
            .Step("5.2", "a webhook in the forum")
            .Rest(HttpMethod.Post, $"/channels/{forum}/webhooks")
            .Json($$"""{"name": "probe-ur206-<run>"}""")
            .Capture("id", out var webhook)
            .CaptureSecret("token", "webhook-token", out var token)
            .Cleanup(HttpMethod.Delete, $"/webhooks/{webhook}")
            .Expect(Expect.Status(200));
        scenario
            .Step("5.3", "a post of the webhook: the bot is not its creator")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{token}", ProbeAuth.None)
            .Query("wait", "true")
            .Json($$"""{"content": "probe ur206 theirs", "thread_name": "probe-ur206-theirs-<run>"}""")
            .Capture("channel_id", out var theirs)
            .Expect(Expect.Status(200));

        Patch(scenario, "5.w", "witness: the bot renames its own post", own, $$"""{"name": "probe-ur206-own2-<run>"}""")
            .Expect(Expect.Status(200));
        Field(scenario, "5.c", "witness: locking its own post takes Manage Threads", own, $$"""{"locked": true}""").Needs(deniedForum);
        Field(scenario, "5.a", "flags of its own post", own, $$"""{"flags": 2}""").Needs(deniedForum);
        Patch(scenario, "5.b", "applied_tags of its own post", own, $$$"""{"applied_tags": [{{{tag}}}]}""")
            .Needs(deniedForum)
            .Expect(Expect.Status(200).WithBody("applied_tags[0]", Json.Is(tag)).Or("missing permissions", Expect.Status(403).Code(50013)))
            .Observe("error message", "message");
        Field(scenario, "5.d", "flags of the post of the webhook", theirs, $$"""{"flags": 2}""").Needs(deniedForum);
        Field(scenario, "5.e", "applied_tags of the post of the webhook", theirs, $$$"""{"applied_tags": [{{{tag}}}]}""")
            .Needs(deniedForum);

        var closed = Channel(
            scenario,
            "5.4",
            "a text channel that denies the bot MANAGE_THREADS",
            guild,
            $$$"""{"name": "probe-ur206-invite-<run>", "type": 0, "permission_overwrites": [{"id": {{{scenario.Bot}}}, "type": 1, "deny": {{{mask}}}}]}""",
            limited
        );
        scenario
            .Step("5.5", "a private thread of the bot")
            .Rest(HttpMethod.Post, $"/channels/{closed}/threads")
            .Json($$"""{"name": "probe-ur206-mine-<run>", "type": 12}""")
            .Capture("id", out var mine)
            .Expect(Expect.Status(201).WithBody("type", Json.Is(12)));
        Field(scenario, "5.f", "invitable of its own private thread", mine, $$"""{"invitable": false}""");
        scenario
            .Step("5.6", "$Operator makes a private thread and adds the bot")
            .Human(
                $"with your own account, create a PRIVATE thread in the channel probe-ur206-invite-… of $G1, then add the bot to it (mention it in the thread)",
                HumanCompletion
                    .Event(Dispatch.Named("THREAD_CREATE").Where("parent_id", Json.Is(closed)).Where("owner_id", Json.Is(operatorUser)))
                    .On(bot)
            )
            .Capture("id", out var other);
        Field(scenario, "5.g", "invitable of the private thread of $Operator", other, $$"""{"invitable": false}""");
    }

    // Step 6: in a thread, what a send may hold follows SEND_MESSAGES_IN_THREADS.
    private static void WithoutSendMessages(ScenarioBuilder scenario, Ref guild, Ref limited)
    {
        var channel = Channel(
            scenario,
            "6.0",
            "a text channel that denies the bot SEND_MESSAGES",
            guild,
            $$$"""{"name": "probe-ur206-quiet-<run>", "type": 0, "permission_overwrites": [{"id": {{{scenario.Bot}}}, "type": 1, "deny": {{{new PermissionMask(
                SendMessages
            )}}}}]}""",
            limited
        );
        scenario
            .Step("6.w", "witness: sending in the channel itself is refused")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe ur206 quiet"}""")
            .Expect(Expect.Status(403).Code(50013).Or("sent: the denial does not bite", Expect.Status(200)))
            .Precondition("6");
        var thread = PublicThread(scenario, "6.1", "a public thread there", channel, "ur206-quiet");
        scenario
            .Step("6", "send in the thread a file, an embed, tts and @everyone")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Json($$"""{"content": "probe ur206 @everyone", "tts": true, "embeds": [{"title": "probe"}]}""")
            .Files(ProbeFile.Text("probe.txt", "probe"))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("attachments[0].filename", Json.Is("probe.txt"))
                    .WithBody("embeds[0].title", Json.Is("probe"))
                    .WithBody("tts", Json.Is(true))
                    .Or("missing permissions", Expect.Status(403).Code(50013))
                    .Or("sent without the file", Expect.Status(200).WithBody("attachments[0]", Json.Absent))
                    .Or("sent without tts", Expect.Status(200).WithBody("tts", Json.Is(false)))
            )
            .Observe("message", "$");
    }

    private static StepBuilder Patch(ScenarioBuilder scenario, string number, string title, Ref thread, ProbeJson body) =>
        scenario.Step(number, title).Rest(HttpMethod.Patch, $"/channels/{thread}").Json(body);

    // A field the bot may not change without Manage Threads, as the fake intends.
    private static StepBuilder Field(ScenarioBuilder scenario, string number, string title, Ref thread, ProbeJson body) =>
        Patch(scenario, number, title, thread, body)
            .Expect(Expect.Status(403).Code(50013).Or("changed", Expect.Status(200)).Or("another 400", Expect.Status(400)))
            .Observe("error message", "message");

    // Denies the bot MANAGE_THREADS on a channel, then reads the overwrite back: what rests on the denial needs the value.
    private static Ref Deny(ScenarioBuilder scenario, string number, string title, Ref channel, Ref limited)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{scenario.Bot}")
            .Needs(limited)
            .Json($$$"""{"type": 1, "deny": {{{new PermissionMask(UrThreads.ManageThreads)}}}}""")
            .Expect(Expect.Status(204));
        scenario
            .Step(number + "r", "read the overwrite back")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .CaptureIfMatched("permission_overwrites[0].id", out var denied, Label("denied", number))
            .Expect(Expect.Status(200).WithBody("permission_overwrites[0].id", Json.Is(scenario.Bot)));
        return denied;
    }

    private static StepBuilder Refused(ScenarioBuilder scenario, string number, string title, HttpMethod method, ProbeRoute route) =>
        scenario
            .Step(number, title)
            .Rest(method, route)
            .Expect(
                Expect
                    .Status(403)
                    .Code(160005)
                    .Or("thread is archived", ThreadArchived())
                    .Or("missing permissions", Expect.Status(403).Code(50013))
                    .Or("accepted", Expect.Status(204))
                    .Or("accepted with a body", Expect.Status(200))
            )
            .Observe("error message", "message");

    private static StepBuilder Passes(ScenarioBuilder scenario, string number, string title, HttpMethod method, ProbeRoute route) =>
        scenario
            .Step(number, title)
            .Rest(method, route)
            .Expect(
                Expect
                    .Status(204)
                    .Or("thread is locked", Expect.Status(403).Code(160005))
                    .Or("missing permissions", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message");

    private static StepBuilder ReadThread(ScenarioBuilder scenario, string number, string title, Ref thread, bool archived) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("thread_metadata.archived", Json.Is(archived))
                    .Or(
                        archived ? "unarchived" : "still archived",
                        Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(!archived))
                    )
            )
            .Observe("thread metadata", "thread_metadata");

    private static RestExpectation ThreadArchived() => Expect.Status(400).Code(50083);

    private static ProbeRoute Reaction(Ref thread, Ref message, string emoji) =>
        ProbeRoute.From("/channels/", thread, "/messages/", message, "/reactions/", emoji, "/@me");

    private static DispatchMatcher Updated(Ref thread, bool archived) =>
        Dispatch.Named("THREAD_UPDATE").Where("id", Json.Is(thread)).Where("thread_metadata.archived", Json.Is(archived));

    private static DispatchMatcher Created(Ref thread, int type) =>
        Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(thread)).Where("type", Json.Is(type));
}
