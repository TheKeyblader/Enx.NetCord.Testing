using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-088: the bounds, the reuse, the codes and the events of invites. Every invite is created on a temporary channel of the run and
/// goes with it; the lists keep those channels only, so no invite that was there before is read. A code is a secret of the journal
/// (<c>&lt;redacted:invite#n&gt;</c>): two identical codes have the same number.
/// </summary>
internal sealed class Ur088InviteBounds : IProbeScenario
{
    private const string Created = "INVITE_CREATE";
    private const string Deleted = "INVITE_DELETE";

    /// <inheritdoc />
    public string Id => "UR-088";

    /// <inheritdoc />
    public string Title => "Invites: bounds, reuse, codes and events";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildInvites | GatewayIntents.GuildVoiceStates);

        scenario.Costs(
            Cost.Quota("channels-create", 7, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has View Channels, Connect, Create Invite, Manage Channels and Manage Server; $Operator is in no voice channel; the run waits about 5 minutes for an invite to expire"
            )
        );
        scenario.CostsOf(
            Cost.Destructive(
                "8 makes channels of the run the system channel, then the AFK channel, of $G1 and deletes them, which replaces the two channels the guild had. BEFORE the run, write both down (Server Settings > Engagement, or Overview on an older client: System Messages Channel and Inactive Channel). The cleanup puts back what 8.a and 8.f read; after a killed run set them there again by hand: sweep restores no guild setting. A setting that was unset leaves 8.a or 8.f inconclusive, with nothing to put back"
            ),
            "8.c",
            "8.e",
            "8.h",
            "8.k"
        );
        scenario.Deviation(
            "8: 8.c and 8.h are sent only once 8.a and 8.f, which read what is put back, are as expected (an unset setting does not hold them); a partial rerun (--steps) takes 8 whole (0,8)"
        );
        scenario.Deviation(
            "4 and 7 read invites of temporary channels only; 5 targets a voice channel, and the text channel for the last case"
        );
        scenario.Deviation(
            "6 is not automated; 3 reads a reuse from created_at and from the silence, the codes are compared in the journal"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_INVITES, GUILD_VOICE_STATES)").Connect(bot);
        var a = Channel(scenario, "0.a", "text channel for the bounds", g1, $$"""{"name": "probe-ur088-a-<run>", "type": 0}""");
        var reuse = Channel(scenario, "0.b", "text channel for the reuse", g1, $$"""{"name": "probe-ur088-r-<run>", "type": 0}""");
        var voice = Channel(scenario, "0.c", "voice channel for the targets", g1, $$"""{"name": "probe-ur088-v-<run>", "type": 2}""");
        var category = Channel(scenario, "0.d", "category", g1, $$"""{"name": "probe-ur088-cat-<run>", "type": 4}""");
        var expiring = Channel(
            scenario,
            "0.e",
            "text channel for the expiry and the deletion",
            g1,
            $$"""{"name": "probe-ur088-x-<run>", "type": 0}"""
        );

        Bounds(scenario, a);
        Reuse(scenario, bot, reuse);
        Targets(scenario, a, voice, category, operatorUser);
        Expiry(scenario, bot, expiring);
        Removal(scenario, bot, g1, operatorUser);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    // Steps 1 and 2.
    private static void Bounds(ScenarioBuilder scenario, Ref channel)
    {
        Max(scenario, "1.a", "max_age 604801, past the 7 days of the docs", channel, $$"""{"max_age": 604801}""", 604801);
        Max(scenario, "1.b", "max_age 5184000, the bound of the spec", channel, $$"""{"max_age": 5184000}""", 5184000);
        scenario
            .Step("1.c", "max_age 5184001")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 5184001}""")
            .Expect(Expect.Status(400).Code(50035).FieldErrorPresent("max_age").Or("accepted", Expect.Status(200)))
            .Observe("max_age", "max_age")
            .Observe("error", "errors");
        scenario
            .Step("2", "no body at all")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("max_age", Json.Is(86400))
                    .Or("another default max_age", Expect.Status(200))
                    .Or("a body is required", Expect.Status(400))
            )
            .Observe("max_age", "max_age")
            .Observe("max_uses", "max_uses");
    }

    private static void Max(ScenarioBuilder scenario, string number, string title, Ref channel, ProbeJson body, int maxAge) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json(body)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("max_age", Json.Is(maxAge))
                    .Or("bounded at 604800, as the docs say", Expect.Status(400).Code(50035))
            )
            .Observe("max_age", "max_age");

    // Steps 3 and 4.
    private static void Reuse(ScenarioBuilder scenario, GatewayHandle bot, Ref channel)
    {
        var created = Dispatch.Named(Created).Where("channel_id", Json.Is(channel));
        scenario
            .Step("3.a", "POST {}: a first invite")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{}""")
            .CaptureSecret("code", "invite", out var first)
            .Capture("created_at", out var since)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(created.Observing("type", "max_age", "uses")));
        Again(scenario, bot, "3.b", "POST {} again: the same invite", channel, $$"""{}""", since);
        scenario
            .Step("3.c", "POST with max_uses 3: a new invite")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_uses": 3}""")
            .Capture("created_at", out var three)
            .Expect(Expect.Status(200).WithBody("max_uses", Json.Is(3)))
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(created));
        Again(scenario, bot, "3.d", "the same again", channel, $$"""{"max_uses": 3}""", three);
        scenario
            .Step("3.e", "POST with unique: a new invite")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"unique": true}""")
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(created).Or("no INVITE_CREATE", other => other.Never(created)));

        scenario
            .Step("4.a", "read the first invite by its code")
            .Rest(HttpMethod.Get, $"/invites/{first}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("uses", Json.Absent)
                    .WithBody("max_uses", Json.Absent)
                    .WithBody("created_at", Json.Absent)
                    .Or("with the metadata", Expect.Status(200).WithBody("uses", Json.Present))
            )
            .Observe("invite", "$");
        scenario
            .Step("4.b", "the same with the counts")
            .Rest(HttpMethod.Get, $"/invites/{first}")
            .Query("with_counts", "true")
            .Expect(
                Expect.Status(200).WithBody("approximate_member_count", Json.Present).WithBody("approximate_presence_count", Json.Present)
            )
            .Observe("presences", "approximate_presence_count")
            .Observe("members", "approximate_member_count");
        scenario
            .Step("4.c", "delete it")
            .Rest(HttpMethod.Delete, $"/invites/{first}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("uses", Json.Present)
                    .Or("without the metadata", Expect.Status(200).WithBody("uses", Json.Absent))
            )
            .Observe("deleted invite", "$")
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(Dispatch.Named(Deleted).Where("channel_id", Json.Is(channel))));
    }

    private static void Again(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        string number,
        string title,
        Ref channel,
        ProbeJson body,
        Ref since
    )
    {
        var created = Dispatch.Named(Created).Where("channel_id", Json.Is(channel));
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json(body)
            .Expect(Expect.Status(200).WithBody("created_at", Json.Is(since)).Or("a new invite", Expect.Status(200)))
            .ExpectDispatches(bot, window =>
                window.Scope(channel).Never(created).Or("INVITE_CREATE again", other => other.InOrder(created))
            );
    }

    // Step 5. Step 6 needs a code the tool is never given.
    private static void Targets(ScenarioBuilder scenario, Ref text, Ref voice, Ref category, Ref operatorUser)
    {
        scenario
            .Step("5.a", "invite to a category")
            .Rest(HttpMethod.Post, $"/channels/{category}/invites")
            .Json($$"""{"max_age": 300}""")
            .Expect(Expect.Status(400).Code(50024).Or("a form error", Expect.Status(400).Code(50035)).Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("5.b0", "open the direct message of the bot with $Operator (nothing is written in it)")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            .Expect(Expect.Status(200));
        scenario
            .Step("5.b", "invite to a direct message")
            .Rest(HttpMethod.Post, $"/channels/{dm}/invites")
            .Json($$"""{"max_age": 300}""")
            .Expect(Expect.Status(403).Code(50003).Or("another refusal", Expect.Status(400)).Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("5.c", "list the invites of a direct message")
            .Rest(HttpMethod.Get, $"/channels/{dm}/invites")
            .Expect(Expect.Status(403).Code(50003).Or("another refusal", Expect.Status(400)).Or("a list", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("5.d", "target_type 1 without target_user_id")
            .Rest(HttpMethod.Post, $"/channels/{voice}/invites")
            .Json($$"""{"max_age": 300, "target_type": 1}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("target_user_id", "BASE_TYPE_REQUIRED")
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error", "errors");
        scenario
            .Step("5.e", "target_type 1 with an unknown user")
            .Rest(HttpMethod.Post, $"/channels/{voice}/invites")
            .Json($$"""{"max_age": 300, "target_type": 1, "target_user_id": {{scenario.Unknown}} }""")
            .Expect(Expect.Status(404).Code(10013).Or("a form error", Expect.Status(400).Code(50035)).Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("5.f", "a target on a text channel")
            .Rest(HttpMethod.Post, $"/channels/{text}/invites")
            .Json($$"""{"max_age": 300, "target_type": 1, "target_user_id": {{operatorUser}} }""")
            .Expect(Expect.Status(400).Code(50024).Or("a form error", Expect.Status(400).Code(50035)).Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("6", "delete an invite of a guild the bot left")
            .NotAutomated(
                "it needs the code of an invite of $G2, which the tool is never given: with the bot gone from $G2, DELETE /invites/{code} by hand"
            );
    }

    // Step 7.
    private static void Expiry(ScenarioBuilder scenario, GatewayHandle bot, Ref channel)
    {
        var deleted = Dispatch.Named(Deleted).Where("channel_id", Json.Is(channel));
        scenario
            .Step("7.a", "an invite of 60 s")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 60}""")
            .CaptureSecret("code", "invite", out var code)
            .CaptureIfMatched("channel.id", out var made)
            .Expect(Expect.Status(200).WithBody("channel.id", Json.Is(channel)));
        scenario.Step("7.w", "past its 60 s").Wait(TimeSpan.FromSeconds(62), "the invite of 7.a expires");
        scenario
            .Step("7.b", "read it after 62 s")
            .Rest(HttpMethod.Get, $"/invites/{code}")
            .Needs(made)
            .Expect(Expect.Status(404).Code(10006).Or("still readable", Expect.Status(200)));
        scenario.Step("7.w2", "a few minutes more").Wait(TimeSpan.FromSeconds(240), "a late INVITE_DELETE would come in");
        scenario
            .Step("7.c", "list the invites of its channel: gone, and no INVITE_DELETE came")
            .Rest(HttpMethod.Get, $"/channels/{channel}/invites")
            .Needs(made)
            .Expect(Expect.Status(200).WithBody("$", Json.CountAtMost(0)).Or("still listed", Expect.Status(200)))
            .ExpectDispatchesSince("7.a", bot, window =>
                window.Scope(channel).Never(deleted).Or("INVITE_DELETE for the expired invite", other => other.InOrder(deleted))
            );

        scenario
            .Step("7.d", "a first invite on it")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .CaptureSecret("code", "invite", out _, "firstOfTwo")
            .CaptureIfMatched("channel.id", out var one)
            .Expect(Expect.Status(200).WithBody("channel.id", Json.Is(channel)));
        scenario
            .Step("7.e", "a second one")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .CaptureSecret("code", "invite", out _, "secondOfTwo")
            .CaptureIfMatched("channel.id", out var two)
            .Expect(Expect.Status(200).WithBody("channel.id", Json.Is(channel)));
        var removed = Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(channel));
        scenario
            .Step("7.f", "delete the channel that holds both")
            .Rest(HttpMethod.Delete, $"/channels/{channel}")
            .Needs(one, two)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(deleted.Observing("code"), deleted.Observing("code"), removed)
                    .Or("CHANNEL_DELETE first", other => other.InOrder(removed, deleted, deleted))
                    .Or("no INVITE_DELETE", other => other.InOrder(removed).Never(Deleted))
            );
    }

    // Step 8.
    private static void Removal(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref operatorUser)
    {
        scenario
            .Step("8.a", "read the system channel of the guild, to put it back")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Capture("system_channel_id", out var originalSystem)
            .CaptureIfMatched("id", out var systemRead)
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"system_channel_id": {{originalSystem}} }""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(guild)))
            .Observe("system_channel_id", "system_channel_id");
        var system = Channel(
            scenario,
            "8.b",
            "text channel the guild designates",
            guild,
            $$"""{"name": "probe-ur088-s-<run>", "type": 0}"""
        );
        scenario
            .Step("8.c", "make it the system channel")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}")
            .Json($$"""{"system_channel_id": {{system}} }""")
            .Needs(systemRead)
            .CaptureIfMatched("system_channel_id", out var designated)
            .Expect(Expect.Status(200).WithBody("system_channel_id", Json.Is(system)));
        Invite(scenario, "8.d", system, out var onSystem);
        var deleted = Dispatch.Named(Deleted).Where("channel_id", Json.Is(system));
        var updated = Dispatch.Named("GUILD_UPDATE").Where("system_channel_id", Json.Null);
        var removed = Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(system));
        scenario
            .Step("8.e", "delete it: INVITE_DELETE, GUILD_UPDATE, CHANNEL_DELETE")
            .Rest(HttpMethod.Delete, $"/channels/{system}")
            .Needs(designated, onSystem)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .InOrder(deleted, updated, removed)
                    .Or("GUILD_UPDATE first", other => other.InOrder(updated, deleted, removed))
                    .Or("CHANNEL_DELETE before GUILD_UPDATE", other => other.InOrder(deleted, removed, updated))
                    .Or("no INVITE_DELETE", other => other.InOrder(updated, removed).Never(Deleted))
            );

        scenario
            .Step("8.f", "read the AFK channel of the guild, to put it back")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Capture("afk_channel_id", out var originalAfk)
            .CaptureIfMatched("id", out var afkRead)
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"afk_channel_id": {{originalAfk}} }""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(guild)))
            .Observe("afk_channel_id", "afk_channel_id");
        var afk = Channel(
            scenario,
            "8.g",
            "voice channel for the AFK channel",
            guild,
            $$"""{"name": "probe-ur088-afk-<run>", "type": 2}"""
        );
        scenario
            .Step("8.h", "make it the AFK channel")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}")
            .Json($$"""{"afk_channel_id": {{afk}} }""")
            .Needs(afkRead)
            .CaptureIfMatched("afk_channel_id", out var idle)
            .Expect(Expect.Status(200).WithBody("afk_channel_id", Json.Is(afk)));
        Invite(scenario, "8.i", afk, out var onAfk);
        scenario
            .Step("8.j", "you join it")
            .Human(
                $"with your own account, join the voice channel probe-ur088-afk-… of $G1 and stay there",
                HumanCompletion
                    .Event(Dispatch.Named("VOICE_STATE_UPDATE").Where("user_id", Json.Is(operatorUser)).Where("channel_id", Json.Is(afk)))
                    .On(bot)
            )
            .Capture("channel_id", out var joined);
        var gone = Dispatch.Named(Deleted).Where("channel_id", Json.Is(afk));
        var unset = Dispatch.Named("GUILD_UPDATE").Where("afk_channel_id", Json.Null);
        var closed = Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(afk));
        var left = Dispatch.Named("VOICE_STATE_UPDATE").Where("user_id", Json.Is(operatorUser)).Where("channel_id", Json.Null);
        scenario
            .Step("8.k", "delete it while you are in it")
            .Rest(HttpMethod.Delete, $"/channels/{afk}")
            .Needs(idle, onAfk, joined)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .InOrder(gone, unset, closed, left)
                    .Or("the voice state first", other => other.InOrder(left, gone, unset, closed))
                    .Or("CHANNEL_DELETE before GUILD_UPDATE", other => other.InOrder(gone, closed, unset, left))
                    .Or("GUILD_UPDATE first", other => other.InOrder(unset, gone, closed, left))
                    .Or("no INVITE_DELETE", other => other.InOrder(unset, closed, left).Never(Deleted))
            );
    }

    private static void Invite(ScenarioBuilder scenario, string number, Ref channel, out Ref made) =>
        scenario
            .Step(number, "an invite on it")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .CaptureSecret("code", "invite", out _, "invite" + number.Replace(".", "", StringComparison.Ordinal))
            .CaptureIfMatched("channel.id", out made)
            .Expect(Expect.Status(200).WithBody("channel.id", Json.Is(channel)));

    private static Ref Channel(ScenarioBuilder scenario, string number, string title, Ref guild, ProbeJson body)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(body)
            .Capture("id", out var channel, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201));
        return channel;
    }
}
