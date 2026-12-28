using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-176: <c>NEWS</c> and <c>COMMUNITY</c> apart, the rank of the refusals and the media channel (hypotheses F1 to F4 of
/// <c>rest-validation.md</c>, ADR 0018), with the questions of M4-REST-10C (<c>ROLE_ICONS</c>, <c>ENHANCED_ROLE_COLORS</c>: steps
/// 5) and of M4-REST-10D (<c>features</c> of <c>PATCH /guilds/{guild_id}</c>: steps 6).
/// <para>
/// Everything runs in <c>$G5</c>, so that <c>$G1</c> stays Community for the scenarios that rely on it. The features are only
/// written when the guild holds none of the mutable ones, which the last value sent (an empty list) then puts back as they were.
/// </para>
/// </summary>
internal sealed class Ur176GuildFeatures : IProbeScenario
{
    private const string Braces = "Value must be one of {0, 2, 4, 6, 13, 14, 15, 16, 21}.";

    // The mutable features of guild.mdx, "Mutable Guild Features".
    private static readonly string[] Mutable = ["COMMUNITY", "DISCOVERABLE", "INVITES_DISABLED", "RAID_ALERTS_DISABLED"];

    /// <inheritdoc />
    public string Id => "UR-176";

    /// <inheritdoc />
    public string Title => "Guild features: NEWS and COMMUNITY apart, rank of the refusals, role features";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g5 = scenario.Guild("G5");
        var media = scenario.OptionalChannel("Media");
        var unknown = scenario.Unknown;
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

        var channel = scenario.TempTextChannel(g5, "ur176", replaces: "CH1");
        var community = scenario.UndoByHand("set Community of $G5 back to what it was before the run");
        // Disabling Community leaves them: no step shows them gone.
        var communityChannels = scenario.UndoByHand("delete the channels that enabling Community created in $G5, if any remain");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);

        scenario
            .Step("0.a", "guard: $G5 has neither NEWS nor any mutable feature")
            .Rest(HttpMethod.Get, $"/guilds/{g5}")
            .CaptureIfMatched("id", out var plain)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("features", Json.Lacks([.. Mutable, "NEWS"]))
                    .Or("$G5 is Community or has mutable features: 2, 3 and 6 are not sent", Expect.Status(200))
            )
            .Observe("features of $G5 before the run", "features");

        RankOfRefusals(scenario, g5, plain, unknown);
        RoleFeatures(scenario, g5);
        Features(scenario, g5, plain);
        MediaChannel(scenario, g1, media);
        Community(scenario, bot, g5, channel, community, communityChannels);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: $G5 is a second guild of the bot WITHOUT Community, where the bot has Manage Channels, Manage Roles and Manage Server"
            )
        );
        scenario.CostsOf(Cost.Quota("guild role creations", 1, "about 250 role creations per 48 h and guild"), "5.a", "5.b", "5.c", "5.d");
        scenario.CostsOf(Cost.Quota("channels-create", 1, "only if Discord accepts it"), "2.a", "2.b", "3.a", "3.b", "1.d", "1.e");
        scenario.CostsOf(
            Cost.Destructive(
                "writes the features of $G5 (invites paused and raid alerts off for a few seconds): the run only does it when $G5 held none of them, and puts them back with an empty list, not by sweep if the run is killed: then, in the settings of $G5, enable the invites again (Invites) and the activity alerts again (Safety Setup)"
            ),
            "6.a",
            "6.b",
            "6.c",
            "6.d"
        );
        scenario.Deviation("every step but 4 runs in $G5 instead of $G1, which stays Community");
        scenario.Deviation(
            "the order is 2, 3 (a guild without features), 5, 6, 4, then 1, which enables then disables Community by hand (two gestures): --steps 0,1 runs it alone"
        );
        scenario.Deviation("1: enabling Community gives the guild COMMUNITY and, expected, NEWS; COMMUNITY without NEWS cannot be made");
        scenario.Deviation("3.b is added: a stage channel with an unknown parent (the rank of the refusal of type 13, F4)");
        scenario.Deviation(
            "5 is not in the procedure: it asks what M4-REST-10C needs; a sticker in Lottie of a VERIFIED or PARTNERED guild is not asked (5.e)"
        );
        scenario.Deviation(
            "6 is not in the procedure: it asks what M4-REST-10D needs; COMMUNITY and DISCOVERABLE are not written (the first changes settings no request puts back, the second lists the guild publicly)"
        );
    }

    private static void RankOfRefusals(ScenarioBuilder scenario, Ref guild, Ref plain, Ref unknown)
    {
        Refused(scenario, "2.a", "create a type 5 with an empty name in a guild without NEWS", guild, plain, """{"name": "", "type": 5}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldErrorPresent("name")
                    .WithBody("errors.type", Json.Absent)
                    .Or("the type is judged with the name", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
            )
            .Observe("errors tree", "errors");

        var withParent = Creation(scenario, "2.b", "create a type 5 with an unknown parent", guild, plain);
        withParent
            .Json($$"""{"name": "probe-ur176-news-<run>", "type": 5, "parent_id": {{unknown}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", Braces)
                    .WithBody("errors.parent_id", Json.Absent)
                    .Or("the parent is judged with the type", Expect.Status(400).Code(50035).FieldErrorPresent("parent_id"))
            )
            .Observe("errors tree", "errors");

        Refused(
                scenario,
                "3.a",
                "create a type 13 with an empty name in a guild without COMMUNITY",
                guild,
                plain,
                """{"name": "", "type": 13}"""
            )
            .Expect(Expect.Status(400).Code(50035).FieldErrorPresent("name").Or("the type is judged first", Expect.Status(400).Code(50024)))
            .Observe("errors tree", "errors");

        Creation(scenario, "3.b", "create a type 13 with an unknown parent", guild, plain)
            .Json($$"""{"name": "probe-ur176-stage-<run>", "type": 13, "parent_id": {{unknown}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50024)
                    .Or("the parent is judged first", Expect.Status(400).Code(50035).FieldErrorPresent("parent_id"))
            )
            .Observe("error message", "message");
    }

    private static StepBuilder Refused(ScenarioBuilder scenario, string number, string title, Ref guild, Ref plain, string body) =>
        Creation(scenario, number, title, guild, plain).Json(ProbeJson.FromLiteral(body));

    private static StepBuilder Creation(ScenarioBuilder scenario, string number, string title, Ref guild, Ref needed)
    {
        var step = scenario.Step(number, title).Rest(HttpMethod.Post, $"/guilds/{guild}/channels").Needs(needed);
        step.CaptureIfCreated("id", out var created, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{created}");
        return step;
    }

    private static void RoleFeatures(ScenarioBuilder scenario, Ref guild)
    {
        Role(
                scenario,
                "5.a",
                "a role with a unicode_emoji, without ROLE_ICONS",
                guild,
                ProbeJson.FromLiteral("""{"name": "probe-ur176-emoji-<run>", "unicode_emoji": "🔥"}"""),
                Rendered(("unicode_emoji", Json.Is("🔥"))),
                Rendered(("unicode_emoji", Json.AbsentOrNull))
            )
            .Observe("unicode_emoji of the role", "unicode_emoji");
        Role(
                scenario,
                "5.b",
                "a role with an icon, without ROLE_ICONS",
                guild,
                ProbeJson.FromLiteral("""{"name": "probe-ur176-icon-<run>", "icon": """ + $"\"{EmojiImages.Png}\"}}"),
                Rendered(("icon", Json.Present)),
                Rendered(("icon", Json.AbsentOrNull))
            )
            .Observe("icon of the role", "icon");
        Role(
                scenario,
                "5.c",
                "a role with a gradient, without ENHANCED_ROLE_COLORS",
                guild,
                $$"""{"name": "probe-ur176-gradient-<run>", "colors": {"primary_color": 16711680, "secondary_color": 255} }""",
                Rendered(("colors.secondary_color", Json.Is(255))),
                Rendered(("colors.secondary_color", Json.AbsentOrNull))
            )
            .Observe("colours of the role", "colors");
        Role(
                scenario,
                "5.d",
                "a holographic role, without ENHANCED_ROLE_COLORS",
                guild,
                $$"""{"name": "probe-ur176-holo-<run>", "colors": {"primary_color": 11127295, "secondary_color": 16759788, "tertiary_color": 16761760} }""",
                Rendered(("colors.secondary_color", Json.Is(16759788)), ("colors.tertiary_color", Json.Is(16761760))),
                Rendered(("colors.secondary_color", Json.AbsentOrNull), ("colors.tertiary_color", Json.AbsentOrNull))
            )
            .Observe("colours of the role", "colors");
        scenario
            .Step("5.e", "a Lottie sticker in a VERIFIED or PARTNERED guild")
            .NotAutomated(
                "no test guild can be VERIFIED or PARTNERED; the refusal of a Lottie sticker in a guild without them is UR-080's; the intended result in such a guild is a 201"
            );
    }

    // The status alone says nothing: a field Discord ignores answers 200 too.
    private static StepBuilder Role(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref guild,
        ProbeJson body,
        RestExpectation rendered,
        RestExpectation ignored
    )
    {
        var step = scenario.Step(number, title).Rest(HttpMethod.Post, $"/guilds/{guild}/roles").Json(body);
        step.CaptureIfCreated("id", out var role, "role" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/roles/{role}");
        return step.Expect(
            rendered
                .Or("accepted, the field is ignored", ignored)
                .Or("refused for lack of the feature, 400", Expect.Status(400))
                .Or("refused for lack of the feature, 403", Expect.Status(403))
        );
    }

    private static RestExpectation Rendered(params (string Path, JsonExpectation Value)[] values) =>
        values.Aggregate(Expect.Status(200), (expectation, value) => expectation.WithBody(value.Path, value.Value));

    private static void Features(ScenarioBuilder scenario, Ref guild, Ref plain)
    {
        var first = scenario
            .Step("6.a", "PATCH features INVITES_DISABLED")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}")
            .Needs(plain)
            .Json($$"""{"features": ["INVITES_DISABLED"]}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"features": []}""");
        first
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("features", Json.Lacks("INVITES_DISABLED"))
                    .Or("applied", Expect.Status(200).WithBody("features", Json.Includes("INVITES_DISABLED")))
                    .Or("refused", Expect.Status(400))
                    .Or("lack of a permission", Expect.Status(403))
            )
            .Observe("features", "features")
            .Observe("errors tree", "errors");
        scenario
            .Step("6.b", "PATCH features RAID_ALERTS_DISABLED: replaced or added")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}")
            .Needs(plain)
            .Json($$"""{"features": ["RAID_ALERTS_DISABLED"]}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"features": []}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("features", Json.Lacks("RAID_ALERTS_DISABLED"))
                    .Or(
                        "applied, the list replaces the mutable features",
                        Expect
                            .Status(200)
                            .WithBody("features", Json.Includes("RAID_ALERTS_DISABLED"))
                            .WithBody("features", Json.Lacks("INVITES_DISABLED"))
                    )
                    .Or(
                        "applied, the list adds",
                        Expect.Status(200).WithBody("features", Json.Includes("RAID_ALERTS_DISABLED", "INVITES_DISABLED"))
                    )
            )
            .Observe("features", "features");
        scenario
            .Step("6.c", "PATCH features with one that is not mutable")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}")
            .Needs(plain)
            .Json($$"""{"features": ["VERIFIED"]}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("features", Json.Lacks("VERIFIED"))
                    .Or("refused", Expect.Status(400))
                    .Or("lack of a permission", Expect.Status(403))
            )
            .Observe("features", "features")
            .Observe("errors tree", "errors");
        scenario
            .Step("6.d", "PATCH features empty: back to the guild of before")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}")
            .Needs(plain)
            .Json($$"""{"features": []}""")
            .Expect(Expect.Status(200).WithBody("features", Json.Lacks(Mutable)))
            .Observe("features after", "features");
        scenario
            .Step("6.e", "preview of a DISCOVERABLE guild the bot is not in")
            .NotAutomated(
                "the guild would be a public one of somebody else, which the whitelist of the tool does not hold; guild.mdx says the preview of a discoverable guild is open to a non-member"
            );
    }

    private static void MediaChannel(ScenarioBuilder scenario, Ref guild, Ref media)
    {
        scenario
            .Step("4.a", "the media channel of $G1 made by hand (Channels:Media, optional)")
            .Rest(HttpMethod.Get, $"/channels/{media}")
            .CaptureIfMatched("id", out var proven)
            .Expect(Expect.Status(200).WithBody("type", Json.Is(16)).WithBody("guild_id", Json.Is(guild)));
        scenario
            .Step("4.b", "the features of $G1, where a media channel exists")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Needs(proven)
            .Expect(Expect.Status(200))
            .Observe("features of $G1", "features");
    }

    private static void Community(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref channel,
        ManualUndo community,
        ManualUndo communityChannels
    )
    {
        scenario
            .Step("1.a", "you enable Community in $G5")
            .Human(
                $"in $G5, Server Settings > Enable Community, go through the setup (pick the channels Discord asks for). If $G5 is a Community server already, type skip here and at the next step",
                HumanCompletion.Event(Updated(guild, Json.Includes("COMMUNITY"))).On(bot)
            )
            .Capture("id", out var enabled)
            .Leaves(community, communityChannels);
        scenario
            .Step("1.b", "you disable Community again")
            .Human(
                $"in $G5, Server Settings > Community Overview (or Enable Community), Disable Community",
                HumanCompletion.Event(Updated(guild, Json.Lacks("COMMUNITY"))).On(bot)
            )
            .Capture("id", out var disabled)
            .Undoes(community);
        scenario
            .Step("1.c", "read the features left")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Needs(enabled, disabled)
            .CaptureIfMatched("id", out var news)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("features", Json.Includes("NEWS"))
                    .WithBody("features", Json.Lacks("COMMUNITY"))
                    .Or(
                        "NEWS is gone with COMMUNITY: 1.d to 1.f are not sent",
                        Expect.Status(200).WithBody("features", Json.Lacks("NEWS", "COMMUNITY"))
                    )
            )
            .Observe("features after Community was disabled", "features");

        Creation(scenario, "1.d", "create a type 5 with NEWS alone", guild, news)
            .Json($$"""{"name": "probe-ur176-alone-<run>", "type": 5}""")
            .Expect(Expect.Status(201).Or("NEWS alone does not open it", Expect.Status(400).Code(50035)));
        Creation(scenario, "1.e", "create a type 13 with NEWS and without COMMUNITY", guild, news)
            .Json($$"""{"name": "probe-ur176-nostage-<run>", "type": 13}""")
            .Expect(Expect.Status(400).Code(50024).Or("created without COMMUNITY", Expect.Status(201)));
        scenario
            .Step("1.f", "PATCH a text channel to type 5 with NEWS alone")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Needs(news)
            .Json($$"""{"type": 5}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(5))
                    .Or("NEWS alone does not open the conversion", Expect.Status(400).Code(50035))
            )
            .Observe("errors tree", "errors");
    }

    private static DispatchMatcher Updated(Ref guild, JsonExpectation features) =>
        Dispatch.Named("GUILD_UPDATE").Where("id", Json.Is(guild)).Where("features", features);
}
