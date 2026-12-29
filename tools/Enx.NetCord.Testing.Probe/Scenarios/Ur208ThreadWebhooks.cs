using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-208: webhooks and threads (hypotheses T27 and T28 of <c>rest-validation.md</c>, "Fils"). The main expectation is what ADR
/// 0020 intends (M4-REST-01D, not delivered: <c>thread_id</c> and <c>thread_name</c> are refused by the fake today).
/// </summary>
internal sealed class Ur208ThreadWebhooks : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-208";

    /// <inheritdoc />
    public string Title => "Threads: webhooks";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var channel = scenario.TempTextChannel(g1, "ur208");

        scenario.Costs(
            Cost.Quota("channels-create", 2, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: $G1 has Community (steps 3 and 4 need a forum); the bot of $G1 has (by its role or @everyone) View Channels, Manage Channels, Manage Webhooks, Manage Threads, Send Messages, Send Messages in Threads, Create Public Threads and Read Message History"
            )
        );
        scenario.Deviation("2 is read with thread_id too (2.w), which shows the message is there");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);
        ArchivedThread(scenario, bot, g1, channel);
        ForumPosts(scenario, g1);
        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    // Steps 1 and 2: execute into an archived and locked thread, then read the message without thread_id.
    private static void ArchivedThread(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel)
    {
        var thread = PublicThread(scenario, "1.0a", "a public thread of the bot", channel, "ur208");
        var (webhook, token) = Webhook(scenario, "1.0b", "a webhook in the text channel", channel);
        scenario
            .Step("1.0c", "archive and lock the thread")
            .Rest(HttpMethod.Patch, $"/channels/{thread}")
            .Json($$"""{"archived": true, "locked": true}""")
            .CaptureIfMatched("id", out var locked)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("thread_metadata.archived", Json.Is(true))
                    .WithBody("thread_metadata.locked", Json.Is(true))
            );
        var unarchived = Dispatch
            .Named("THREAD_UPDATE")
            .Where("id", Json.Is(thread))
            .Where("thread_metadata.archived", Json.Is(false));
        var written = Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(thread));
        scenario
            .Step("1", "execute the webhook with the thread_id of the archived, locked thread")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{token}", ProbeAuth.None)
            .Needs(locked)
            .Query("wait", "true")
            .Query("thread_id", thread)
            .Json($$"""{"content": "probe ur208 archived"}""")
            .CaptureIfMatched("id", out var message)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("channel_id", Json.Is(thread))
                    .Or("refused: archived", Expect.Status(400).Code(50083))
                    .Or("refused: locked", Expect.Status(403).Code(160005))
            )
            .Observe("error message", "message")
            .ExpectDispatches(
                bot,
                window =>
                    window
                        .Scope(guild)
                        .InOrder(unarchived, written)
                        .Or("the message comes first", other => other.InOrder(written, unarchived))
                        .Or("written without unarchiving", other => other.InOrder(written).Never("THREAD_UPDATE"))
            );
        scenario
            .Step("1.r", "read the thread: unarchived, still locked")
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .Needs(message)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("thread_metadata.archived", Json.Is(false))
                    .WithBody("thread_metadata.locked", Json.Is(true))
                    .Or("still archived", Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)))
                    .Or("unlocked", Expect.Status(200).WithBody("thread_metadata.locked", Json.Is(false)))
            )
            .Observe("thread metadata", "thread_metadata");
        scenario
            .Step("2.w", "witness: read the message with thread_id")
            .Rest(HttpMethod.Get, $"/webhooks/{webhook}/{token}/messages/{message}", ProbeAuth.None)
            .Query("thread_id", thread)
            .Needs(message)
            .CaptureIfMatched("id", out var found)
            .Expect(Expect.Status(200).WithBody("id", Json.Is(message)));
        scenario
            .Step("2", "read the same message without thread_id")
            .Rest(HttpMethod.Get, $"/webhooks/{webhook}/{token}/messages/{message}", ProbeAuth.None)
            .Needs(found)
            .Expect(Expect.Status(404).Code(10008).Or("read", Expect.Status(200)))
            .Observe("error message", "message");
    }

    // Steps 3 and 4: thread_name in a forum, with and without tags.
    private static void ForumPosts(ScenarioBuilder scenario, Ref guild)
    {
        scenario
            .Step("3.0a", "a forum with a tag and a moderated tag")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(
                $$"""{"name": "probe-ur208-forum-<run>", "type": 15, "available_tags": [{"name": "probe"}, {"name": "mods", "moderated": true}]}"""
            )
            .Capture("id", out var forum)
            .Capture("available_tags[1].id", out var moderated)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)));
        var (webhook, token) = Webhook(scenario, "3.0b", "a webhook in the forum", forum);
        scenario
            .Step("3", "execute with thread_name in the forum")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{token}", ProbeAuth.None)
            .Query("wait", "true")
            .Json($$"""{"content": "probe ur208 post", "thread_name": "probe-ur208-post-<run>"}""")
            .Capture("channel_id", out var post)
            .Expect(Expect.Status(200));
        scenario
            .Step("3.r", "read the post: its owner is the webhook")
            .Rest(HttpMethod.Get, $"/channels/{post}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("owner_id", Json.Is(webhook))
                    .Or("another owner", Expect.Status(200).WithBody("owner_id", Json.Present))
            )
            .Observe("post", "$");

        scenario
            .Step("4.0", "require a tag on the forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"flags": 16}""")
            .CaptureIfMatched("id", out var required)
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(16)));
        Post(scenario, "4.a", "thread_name without applied_tags", webhook, token, $$"""{"content": "probe ur208 none", "thread_name": "probe-ur208-none-<run>"}""")
            .Needs(required)
            .Expect(
                Expect
                    .Status(400)
                    .Code(40067)
                    .Or("invalid form body", Expect.Status(400).Code(50035))
                    .Or("posted", Expect.Status(200))
            );
        Post(
                scenario,
                "4.b",
                "with an unknown tag",
                webhook,
                token,
                $$$"""{"content": "probe ur208 unknown", "thread_name": "probe-ur208-unknown-<run>", "applied_tags": [{{{scenario.Unknown}}}]}"""
            )
            .Needs(required)
            .Expect(
                Expect
                    .Status(400)
                    .Code(10087)
                    .Or("invalid form body", Expect.Status(400).Code(50035))
                    .Or("posted", Expect.Status(200))
            );
        Post(
                scenario,
                "4.c",
                "with the moderated tag",
                webhook,
                token,
                $$$"""{"content": "probe ur208 mods", "thread_name": "probe-ur208-mods-<run>", "applied_tags": [{{{moderated}}}]}"""
            )
            .Needs(required)
            .Capture("channel_id", out var tagged)
            .Expect(Expect.Status(200).Or("missing permissions", Expect.Status(403).Code(50013)).Or("another 400", Expect.Status(400)));
        scenario
            .Step("4.r", "read that post: the tag is applied")
            .Rest(HttpMethod.Get, $"/channels/{tagged}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("applied_tags[0]", Json.Is(moderated))
                    .Or("without the tag", Expect.Status(200).WithBody("applied_tags[0]", Json.Absent))
            )
            .Observe("applied tags", "applied_tags");
    }

    private static StepBuilder Post(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref webhook,
        SecretRef token,
        ProbeJson body
    ) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{token}", ProbeAuth.None)
            .Query("wait", "true")
            .Json(body)
            .Observe("error message", "message");

    private static (Ref Id, SecretRef Token) Webhook(ScenarioBuilder scenario, string number, string title, Ref channel)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/webhooks")
            .Json($$"""{"name": "probe-ur208-<run>"}""")
            .Capture("id", out var id, Label("webhook", number))
            .CaptureSecret("token", "webhook-token", out var token, Label("token", number))
            .Cleanup(HttpMethod.Delete, $"/webhooks/{id}")
            .Expect(Expect.Status(200));
        return (id, token);
    }
}
