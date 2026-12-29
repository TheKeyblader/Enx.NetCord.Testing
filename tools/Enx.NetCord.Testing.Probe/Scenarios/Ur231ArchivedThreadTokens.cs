using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-231: interactions and edits in an archived thread, and <c>applied_tags</c> of a post in an interaction (ADR 0020). The bot
/// loses <c>MANAGE_THREADS</c> before the followup of step 1, so that what passes is passed by the token and not by the permission.
/// </summary>
internal sealed class Ur231ArchivedThreadTokens : IProbeScenario
{
    private const string Button = "probe-ur231";
    private const string PostOption = """[{"type":7,"name":"post","description":"A forum post","required":false,"channel_types":[11]}]""";

    /// <inheritdoc />
    public string Id => "UR-231";

    /// <inheritdoc />
    public string Title => "Threads: tokens and edits in an archived thread, applied_tags of a post";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var channel = scenario.TempTextChannel(g1, "ur231");
        var command = scenario.TempGuildCommand(g1, "ur231", PostOption);

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);
        var limited = NotAdministrator(scenario, "0.guard", g1, OwnRole(scenario, "0.r", g1));

        Interaction(scenario, bot, g1, channel, command, limited);
        var other = Channel(scenario, "3.0", "a second text channel", g1, $$"""{"name": "probe-ur231-other-<run>", "type": 0}""", limited);
        Click(scenario, bot, g1, other);
        WebhookMessage(scenario, other);
        PostInAnInteraction(scenario, bot, g1, command);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 3, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: $G1 has Community (step 5 needs a forum); the bot of $G1 has ONE role, WITHOUT Administrator, and WITH View Channels, Manage Channels, Manage Roles, Manage Threads, Manage Webhooks, Send Messages, Send Messages in Threads, Create Public Threads and Read Message History; $Operator sees the channels of $G1 and may use its commands"
            )
        );
        scenario.Deviation(
            "2 is run before 1, on a followup sent before the archiving: the thread is not archived a second time, which the bot could not do without MANAGE_THREADS"
        );
        scenario.Deviation("1: the bot is denied MANAGE_THREADS in the channel before the followup, and the denial is never taken back");
        scenario.Deviation("3: the button is on a message of the bot in another thread, archived and not locked");
        scenario.Deviation(
            "3: the tool cannot see the client: no INTERACTION_CREATE is only read with what you noted of the button, which the journal does not hold"
        );
    }

    // Steps 1 and 2: the token of a command, in a thread that is then archived and locked.
    private static void Interaction(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref command, Ref limited)
    {
        var app = scenario.Application;
        var thread = PublicThread(scenario, "1.a", "a public thread of the bot", channel, "ur231");
        scenario
            .Step("1.h", "$Operator runs the command in the thread")
            .Human(
                $"in $G1, open the thread probe-ur231-… of {channel} and run {command} there, without choosing any option",
                HumanCompletion.Command(command).In(thread).On(bot)
            )
            .Capture("id", out var id)
            .CaptureSecret("token", "interaction-token", out var token);
        scenario
            .Step("1.b", "respond with a message")
            .Rest(HttpMethod.Post, $"/interactions/{id}/{token}/callback", ProbeAuth.None)
            .Needs(id)
            .Json($$$"""{"type": 4, "data": {"content": "probe ur231 response"}}""")
            .Expect(Expect.Status(204));
        scenario
            .Step("1.f", "a first followup, which step 2 deletes")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Needs(id)
            .Json($$"""{"content": "probe ur231 first followup"}""")
            .Capture("id", out var first)
            .Expect(Expect.Status(200));
        Patch(scenario, "1.l", "archive and lock the thread", thread, $$"""{"archived": true, "locked": true}""")
            .Needs(id)
            .CaptureIfMatched("id", out var closed)
            .Expect(Closed(archived: true));

        scenario
            .Step("2", "edit the response in the archived thread")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Needs(closed)
            .Json($$"""{"content": "probe ur231 edited"}""")
            .Expect(ThreadArchived().Or("edited", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("2.b", "delete the first followup")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{token}/messages/{first}", ProbeAuth.None)
            .Needs(closed)
            .Expect(Expect.Status(204).Or("refused: thread is archived", ThreadArchived()))
            .Observe("error message", "message");
        ReadThread(scenario, "2.r", "read the thread: still archived", thread, archived: true).Needs(closed);

        var denied = DenyManageThreads(scenario, "1.d", "deny the bot MANAGE_THREADS in the channel", channel, limited);
        var unarchived = Dispatch.Named("THREAD_UPDATE").Where("id", Json.Is(thread)).Where("thread_metadata.archived", Json.Is(false));
        var written = Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(thread));
        scenario
            .Step("1", "send a followup in the archived and locked thread")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Needs(closed, denied)
            .Json($$"""{"content": "probe ur231 followup"}""")
            .CaptureIfMatched("id", out var followed)
            .Expect(
                Expect
                    .Status(200)
                    .Or("refused: thread is archived", ThreadArchived())
                    .Or("refused: thread is locked", Expect.Status(403).Code(160005))
            )
            .Observe("error message", "message")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(unarchived, written)
                    .Or("the message comes first", other => other.InOrder(written, unarchived))
                    .Or("no THREAD_UPDATE", other => other.InOrder(written).Never("THREAD_UPDATE"))
            );
        scenario
            .Step("1.r", "read the thread: unarchived, still locked")
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .Needs(followed)
            .Expect(Closed(archived: false).Or("unlocked too", Expect.Status(200).WithBody("thread_metadata.locked", Json.Is(false))))
            .Observe("thread metadata", "thread_metadata");
    }

    // Step 3: a click on a button of an archived thread.
    private static void Click(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel)
    {
        var thread = PublicThread(scenario, "3.a", "a public thread of the bot", channel, "ur231-click");
        scenario
            .Step("3.b", "a message with a button there")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Json(
                ProbeJson.FromLiteral(
                    $$$"""{"content": "probe ur231 click", "components": [{"type": 1, "components": [{"type": 2, "style": 1, "label": "probe", "custom_id": "{{{Button}}}"}]}]}"""
                )
            )
            .Expect(Expect.Status(200));
        Patch(scenario, "3.c", "archive the thread, not locked", thread, $$"""{"archived": true}""")
            .CaptureIfMatched("id", out var archived, "clickArchived")
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)));
        scenario
            .Step("3", "$Operator tries to click the button")
            .Human(
                $"in $G1, open the archived thread probe-ur231-click-… of the channel probe-ur231-other-… and try to click the button \"probe\"; write nothing there; note what the client showed (button greyed out, clickable, error on click), then press Enter, whether it let you click or not",
                HumanCompletion.Enter()
            )
            .Needs(archived);
        var click = Dispatch.Named("INTERACTION_CREATE").Where("data.custom_id", Json.Is(Button));
        // Enter proves nothing: an absent click is only read with what the user says of the button.
        ReadThread(scenario, "3.r", "read the thread: still archived, and no interaction came", thread, archived: true)
            .Needs(archived)
            .ExpectDispatchesSince("3", bot, window =>
                window.Scope(guild).Never(click).Or("the click reaches the bot", other => other.InOrder(click))
            );
    }

    // Step 4: a message of a webhook in an archived thread.
    private static void WebhookMessage(ScenarioBuilder scenario, Ref channel)
    {
        var (webhook, token) = Webhook(scenario, "4.w", "a webhook in that channel", channel, "ur231");
        var thread = PublicThread(scenario, "4.a", "another public thread", channel, "ur231-webhook");
        scenario
            .Step("4.b", "a message of the webhook in the thread")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{token}", ProbeAuth.None)
            .Query("wait", "true")
            .Query("thread_id", thread)
            .Json($$"""{"content": "probe ur231 webhook"}""")
            .Capture("id", out var message)
            .Expect(Expect.Status(200));
        Patch(scenario, "4.c", "archive the thread", thread, $$"""{"archived": true}""")
            .CaptureIfMatched("id", out var archived, "webhookArchived")
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)));
        scenario
            .Step("4", "edit the message of the webhook")
            .Rest(HttpMethod.Patch, $"/webhooks/{webhook}/{token}/messages/{message}", ProbeAuth.None)
            .Query("thread_id", thread)
            .Needs(archived)
            .Json($$"""{"content": "probe ur231 webhook edited"}""")
            .Expect(ThreadArchived().Or("edited", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("4.d", "delete it")
            .Rest(HttpMethod.Delete, $"/webhooks/{webhook}/{token}/messages/{message}", ProbeAuth.None)
            .Query("thread_id", thread)
            .Needs(archived)
            .Expect(Expect.Status(204).Or("refused: thread is archived", ThreadArchived()))
            .Observe("error message", "message");
        ReadThread(scenario, "4.r", "read the thread: still archived", thread, archived: true).Needs(archived);
    }

    // Step 5: applied_tags in the channel of an interaction and in its resolved channels.
    private static void PostInAnInteraction(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref command)
    {
        scenario
            .Step("5.0", "a forum with one tag")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur231-forum-<run>", "type": 15, "available_tags": [{"name": "probe"}]}""")
            .Capture("id", out var forum)
            .Capture("available_tags[0].id", out var tag)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)));
        scenario
            .Step("5.a", "a post with the tag")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Json($$$"""{"name": "probe-ur231-post-<run>", "message": {"content": "probe ur231 post"}, "applied_tags": [{{{tag}}}]}""")
            .Capture("id", out var post)
            .Expect(Expect.Status(201).WithBody("applied_tags[0]", Json.Is(tag)));
        scenario
            .Step("5.h", "$Operator runs the command in the post, with the post as option")
            .Human(
                $"in $G1, open the post probe-ur231-post-… of the forum probe-ur231-forum-… and run {command} there, choosing that same post in the option \"post\"",
                HumanCompletion.Command(command).In(post).On(bot)
            )
            .Capture("id", out var postInteraction)
            .CaptureSecret("token", "interaction-token", out var postToken);
        var used = Dispatch.Named("INTERACTION_CREATE").Where("channel_id", Json.Is(post)).Observing("channel", "data.resolved");
        var expected = used.Where("channel.applied_tags[0]", Json.Is(tag))
            .Where("data.resolved.channels", Json.Entry(post, "applied_tags", Json.Absent));
        scenario
            .Step("5", "respond, and read what the interaction carried")
            .Rest(HttpMethod.Post, $"/interactions/{postInteraction}/{postToken}/callback", ProbeAuth.None)
            .Needs(postInteraction)
            .Json($$$"""{"type": 4, "data": {"content": "probe ur231 post response"}}""")
            .Expect(Expect.Status(204))
            .ExpectDispatchesSince("5.h", bot, window =>
                window
                    .Scope(guild)
                    .InOrder(expected)
                    .Or("applied_tags is in resolved.channels too", other =>
                        other.InOrder(used.Where("data.resolved.channels", Json.Entry(post, "applied_tags", Json.Present)))
                    )
                    .Or("no applied_tags in channel", other => other.InOrder(used.Where("channel.applied_tags", Json.Absent)))
            );
    }

    private static RestExpectation Closed(bool archived) =>
        Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(archived)).WithBody("thread_metadata.locked", Json.Is(true));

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
}
