using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-225: edge cases of forums (ADR 0020; "Fils" of <c>state.md</c> and <c>rest-validation.md</c>). Step 1 waits two real hours:
/// it is sent on request only (<c>--steps 1</c>). The bot loses <c>MANAGE_THREADS</c> by an overwrite for itself on a forum of the
/// run, never from its role.
/// </summary>
internal sealed class Ur225ForumEdgeCases : IProbeScenario
{
    private const long Pinned = 2;
    private const long RequireTag = 16;

    private static readonly TimeSpan PinnedWait = TimeSpan.FromMinutes(62);
    private static readonly TimeSpan UnpinnedWait = TimeSpan.FromMinutes(65);

    /// <inheritdoc />
    public string Id => "UR-225";

    /// <inheritdoc />
    public string Title => "Forums: edge cases";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g5 = scenario.OptionalGuild("G5");

        DeclareCostsAndDeviations(scenario);

        UnpinningIsActivity(scenario, g1);
        var limited = NotAdministrator(scenario, "0.guard", g1, OwnRole(scenario, "0.r", g1));
        EmojiCodes(scenario, g1, g5);
        ModeratedTag(scenario, g1, limited);
        FlagsAtCreation(scenario, g1);
        RequiredModeratedTag(scenario, g1, limited);
        DeletedEmoji(scenario, g1);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Note(
                "before the run: $G1 has Community (every step needs a forum); the bot of $G1 has ONE role, WITHOUT Administrator, and WITH View Channels, Manage Channels, Manage Roles, Manage Threads, Send Messages, Send Messages in Threads, Read Message History, Create Expressions and Manage Expressions; steps 2.c and 2.d need the optional $G5 (a guild of the bot with at least one emoji)"
            )
        );
        scenario.CostsOf(
            Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            "1.a",
            "2.0",
            "3.0",
            "4",
            "5.0",
            "6.a"
        );
        scenario.CostsOf(Cost.Quota("guild emoji creations", 1, "Discord limits the emoji creations of a guild"), "2.0e", "6.0");
        scenario.CostsOf(
            Cost.Note("step 1 is sent on request only (--steps 1): it waits 62 minutes, then 65 minutes, about 2 h 10 min in all"),
            "1.c",
            "1.f"
        );
        scenario.Deviation("1: the post is read just before it is unpinned (1.w), so that a pinned post that archived is told apart");
        scenario.Deviation("2: the emoji of another guild is the first one $G5 lists, and the bot is a member of that guild");
        scenario.Deviation(
            "6: the tool cannot send back a list it read: 6.d writes the tag with the ID, the name and the emoji 6.c showed, and one more"
        );
    }

    // Step 1, on request: does unpinning a post count as an activity?
    private static void UnpinningIsActivity(ScenarioBuilder scenario, Ref guild)
    {
        var (created, making) = Forum(scenario, "1.a", "a forum", guild, """{"name": "probe-ur225-pin-<run>", "type": 15}""");
        making.OnRequest();
        scenario
            .Step("1.b", "a post that archives after 60 minutes")
            .Rest(HttpMethod.Post, $"/channels/{created}/threads")
            .Json($$"""{"name": "probe-ur225-pinned-<run>", "auto_archive_duration": 60, "message": {"content": "probe ur225 pinned"} }""")
            .Capture("id", out var post)
            .Expect(Expect.Status(201).WithBody("thread_metadata.auto_archive_duration", Json.Is(60)))
            .OnRequest();
        Patch(scenario, "1.p", "pin it", post, $$"""{"flags": 2}""")
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(Pinned)))
            .OnRequest();
        scenario.Step("1.c", "wait 62 minutes").Wait(PinnedWait, "longer than the archiving delay of the post").OnRequest();
        scenario
            .Step("1.w", "read the post, still pinned: active")
            .Rest(HttpMethod.Get, $"/channels/{post}")
            .Expect(Archived(false).Or("a pinned post archives too", Archived(true)))
            .Observe("thread metadata", "thread_metadata")
            .OnRequest();
        Patch(scenario, "1", "unpin it", post, $$"""{"flags": 0}""")
            .CaptureIfMatched("id", out var unpinned)
            .Expect(Expect.Status(200).WithBody("flags", Json.NoBit(Pinned)).Or("refused: thread is archived", ThreadArchived()))
            .OnRequest();
        scenario
            .Step("1.e", "read it at once: active")
            .Rest(HttpMethod.Get, $"/channels/{post}")
            .Needs(unpinned)
            .CaptureIfMatched("id", out var active)
            .Expect(Archived(false).Or("archived at once: unpinning is no activity", Archived(true)))
            .Observe("thread metadata", "thread_metadata")
            .OnRequest();
        scenario.Step("1.f", "wait 65 minutes").Wait(UnpinnedWait, "one archiving delay after the unpinning").OnRequest();
        scenario
            .Step("1.g", "read it an hour later: archived")
            .Rest(HttpMethod.Get, $"/channels/{post}")
            .Needs(active)
            .Expect(Archived(true).Or("still active", Archived(false)))
            .Observe("thread metadata", "thread_metadata")
            .OnRequest();
    }

    // Step 2: the codes of the refusals of an emoji of a tag or of the default reaction.
    private static void EmojiCodes(ScenarioBuilder scenario, Ref guild, Ref other)
    {
        var forum = Forum(scenario, "2.0", "a forum", guild, """{"name": "probe-ur225-codes-<run>", "type": 15}""").Channel;
        var emoji = Emoji(scenario, "2.0e", guild, "codes");
        scenario
            .Step("2.f", "read the first emoji of the guild $G5")
            .Rest(HttpMethod.Get, $"/guilds/{other}/emojis")
            .CaptureIfMatched("[0].id", out var far)
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Present));

        Refused(
            scenario,
            "2.a",
            "a tag with emoji_id and emoji_name",
            forum,
            $$$"""{"available_tags": [{"name": "both", "emoji_id": {{{emoji}}}, "emoji_name": "👍"}]}""",
            50035
        );
        Refused(scenario, "2.b", "default_reaction_emoji {}", forum, $$"""{"default_reaction_emoji": {} }""", 50035);
        Refused(
            scenario,
            "2.c",
            "a tag with the emoji of another guild",
            forum,
            $$$"""{"available_tags": [{"name": "far", "emoji_id": {{{far}}}}]}""",
            10014
        );
        Refused(
            scenario,
            "2.d",
            "the emoji of another guild as default reaction",
            forum,
            $$$"""{"default_reaction_emoji": {"emoji_id": {{{far}}}}}""",
            10014
        );
    }

    // Step 3: the bot removes a moderated tag from its own post without Manage Threads.
    private static void ModeratedTag(ScenarioBuilder scenario, Ref guild, Ref limited)
    {
        scenario
            .Step("3.0", "a forum with a moderated tag and a free one")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(
                $$"""{"name": "probe-ur225-moderated-<run>", "type": 15, "available_tags": [{"name": "mod", "moderated": true}, {"name": "free"}]}"""
            )
            .Capture("id", out var forum)
            .Capture("available_tags[0].id", out var tag)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("available_tags[0].moderated", Json.Is(true)));
        scenario
            .Step("3.a", "a post of the bot with the moderated tag, while it has Manage Threads")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Json($$$"""{"name": "probe-ur225-own-<run>", "message": {"content": "probe ur225 own"}, "applied_tags": [{{{tag}}}]}""")
            .Capture("id", out var post)
            .Expect(Expect.Status(201).WithBody("applied_tags[0]", Json.Is(tag)));
        var denied = DenyManageThreads(scenario, "3.b", "deny the bot MANAGE_THREADS in the forum", forum, limited);
        Patch(scenario, "3.w", "witness: the bot still renames its post", post, $$"""{"name": "probe-ur225-own2-<run>"}""")
            .Needs(denied)
            .Expect(Expect.Status(200));
        Patch(scenario, "3", "the bot removes the moderated tag", post, $$"""{"applied_tags": []}""")
            .Needs(denied)
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("the tag is removed", Expect.Status(200).WithBody("applied_tags[0]", Json.Absent))
                    .Or("another 400", Expect.Status(400))
            )
            .Observe("error message", "message");
    }

    // Step 4: flags at the creation of a channel.
    private static void FlagsAtCreation(ScenarioBuilder scenario, Ref guild)
    {
        scenario
            .Step("4", "create a forum with flags: 16")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur225-flags-<run>", "type": 15, "flags": 16, "available_tags": [{"name": "probe"}]}""")
            .Capture("id", out var forum)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).Or("invalid form body", Expect.Status(400).Code(50035)))
            .Observe("flags", "flags");
        scenario
            .Step("4.r", "read it: REQUIRE_TAG is not set")
            .Rest(HttpMethod.Get, $"/channels/{forum}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("flags", Json.NoBit(RequireTag))
                    .Or("flags is read at creation", Expect.Status(200).WithBody("flags", Json.AnyBit(RequireTag)))
            )
            .Observe("flags", "flags");
    }

    // Step 5: a forum that requires a tag and has only moderated ones.
    private static void RequiredModeratedTag(ScenarioBuilder scenario, Ref guild, Ref limited)
    {
        var mask = new PermissionMask(UrThreads.ManageThreads);
        scenario
            .Step("5.0", "a forum with one moderated tag, that denies the bot MANAGE_THREADS")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Needs(limited)
            .Json(
                $$$"""{"name": "probe-ur225-required-<run>", "type": 15, "available_tags": [{"name": "mod", "moderated": true}], "permission_overwrites": [{"id": {{{scenario.Bot}}}, "type": 1, "deny": {{{mask}}}}]}"""
            )
            .Capture("id", out var forum)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("available_tags[0].moderated", Json.Is(true)));
        Patch(scenario, "5.1", "require a tag", forum, $$"""{"flags": 16}""")
            .CaptureIfMatched("id", out var required)
            .Expect(
                Expect.Status(200).WithBody("flags", Json.AnyBit(RequireTag)).WithBody("permission_overwrites[0].id", Json.Is(scenario.Bot))
            );
        scenario
            .Step("5", "a post without a tag")
            .Rest(HttpMethod.Post, $"/channels/{forum}/threads")
            .Needs(required)
            .Json($$"""{"name": "probe-ur225-notag-<run>", "message": {"content": "probe ur225 no tag"} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(40066)
                    .Or("a tag is required", Expect.Status(400).Code(40067))
                    .Or("posted", Expect.Status(201))
                    .Or("missing permissions", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message");
    }

    // Step 6: a tag whose emoji was deleted.
    private static void DeletedEmoji(ScenarioBuilder scenario, Ref guild)
    {
        var emoji = Emoji(scenario, "6.0", guild, "deleted");
        scenario
            .Step("6.a", "a forum with a tag that holds it")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$$"""{"name": "probe-ur225-deleted-<run>", "type": 15, "available_tags": [{"name": "emo", "emoji_id": {{{emoji}}}}]}""")
            .Capture("id", out var forum)
            .Capture("available_tags[0].id", out var tag)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("available_tags[0].emoji_id", Json.Is(emoji)));
        scenario.Step("6.b", "delete the emoji").Rest(HttpMethod.Delete, $"/guilds/{guild}/emojis/{emoji}").Expect(Expect.Status(204));
        scenario
            .Step("6.c", "read the forum: the tag keeps the ID of the emoji")
            .Rest(HttpMethod.Get, $"/channels/{forum}")
            .CaptureIfMatched("id", out var kept)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("available_tags[0].emoji_id", Json.Is(emoji))
                    .Or("the emoji is taken off the tag", Expect.Status(200).WithBody("available_tags[0].emoji_id", Json.AbsentOrNull))
            )
            .Observe("tags", "available_tags");
        Patch(
                scenario,
                "6",
                "write the tags as read, and one more",
                forum,
                $$$"""{"available_tags": [{"id": {{{tag}}}, "name": "emo", "emoji_id": {{{emoji}}}, "emoji_name": null}, {"name": "more"}]}"""
            )
            .Needs(kept)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("available_tags[1].name", Json.Is("more"))
                    .Or("unknown emoji", Expect.Status(400).Code(10014))
                    .Or("invalid form body", Expect.Status(400).Code(50035))
            )
            .Observe("errors tree", "errors")
            .Observe("tags", "available_tags");
    }

    private static (Ref Channel, StepBuilder Step) Forum(ScenarioBuilder scenario, string number, string title, Ref guild, string body)
    {
        var step = scenario.Step(number, title).Rest(HttpMethod.Post, $"/guilds/{guild}/channels").Json(ProbeJson.FromLiteral(body));
        step.Capture("id", out var channel, Label("channel", number))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)));
        return (channel, step);
    }

    private static Ref Emoji(ScenarioBuilder scenario, string number, Ref guild, string name)
    {
        scenario
            .Step(number, "a temporary emoji of the guild")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/emojis")
            .Json(ProbeJson.FromLiteral($$"""{"name": "probe_ur225_{{name}}_<run>", "image": "{{EmojiImages.Png}}"}"""))
            .Capture("id", out var emoji, Label("emoji", number))
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/emojis/{emoji}")
            .Expect(Expect.Status(201).WithBody("id", Json.Present));
        return emoji;
    }

    private static StepBuilder Refused(ScenarioBuilder scenario, string number, string title, Ref forum, ProbeJson body, int code) =>
        Patch(scenario, number, title, forum, body)
            .Expect(Expect.Status(400).Code(code).Or("another code", Expect.Status(400)).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors")
            .Observe("error message", "message");

    private static RestExpectation Archived(bool archived) => Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(archived));
}
