using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-078: the rules of the guild emoji routes. The expectations are what the run of 2026-12-27 observed, which the fake follows
/// (M4-REST-04), and what the point supposed before it (ADR 0017, <c>docs/technical/state.md</c>) is a named alternative. Still
/// open, and expected as the point supposes and the fake does: 4 (the size limit), 5.b (a still WebP), 6.b (the emoji of another
/// guild) and 7.b (an unknown role on a modification, expected as the creation observed it).
/// </summary>
internal sealed class Ur078GuildEmojis : IProbeScenario
{
    private const string Observed = "2026-12-27";

    /// <inheritdoc />
    public string Id => "UR-078";

    /// <inheritdoc />
    public string Title => "Guild emojis by REST";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g5 = scenario.OptionalGuild("G5");
        var bot = scenario.Bot;
        var unknown = scenario.Unknown;

        scenario.CostsOf(
            Cost.Quota(
                "guild emoji creates",
                1,
                "50 still and 50 animated slots per guild without boost, and a quota of its own per guild"
            ),
            "1.a",
            "1.b",
            "3",
            "5",
            "5.b"
        );
        scenario.Costs(
            Cost.Note(
                "1.a, 1.b, 3, 5 and 5.b create an emoji each; 4 only if Discord takes an image over 256 KiB, and 2.a and 2.b only if it accepts a name it refused on 2026-12-27 (up to 3 more); every emoji created is deleted at the end. The bot needs Create Expressions and Manage Expressions in $G1; a partial rerun (--steps) must include 1, which creates the emoji of steps 6.c, 7, 8 and 9"
            )
        );
        scenario.Deviation(
            "4: the image is a PNG of 320 x 320 pixels of noise, about 300 KiB that cannot be compressed (the procedure says an image of 300 KiB); the run of 2026-12-27 sent a small image padded with zeros, which Discord accepted and which proved nothing"
        );
        scenario.Deviation("5.b (a still WebP) and 7.b (an unknown role on a modification) are not in the procedure");
        scenario.Deviation(
            "1: the order of the list and the two equal names are read from the observations: $G1 may hold other emojis, so no index is expected"
        );
        scenario.Deviation("6: the emoji of another guild is the first one $G5 lists, a guild the bot is in (optional key), not $G2");
        scenario.Deviation("6.c to 9 (get, modify, delete) are not in the procedure: the point is about the five routes");
        scenario.Deviation("10: the 51st emoji and its 30008 are not automated");

        scenario
            .Step("0", "list the emojis of $G1 before the run")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/emojis")
            .Expect(Expect.Status(200))
            .Observe("emojis before", "$");

        scenario
            .Step("1.a", "create an emoji")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(Emoji("probe_ur078_<run>", EmojiImages.Png))
            .Capture("id", out var first)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{first}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("animated", Json.Is(false))
                    .WithBody("available", Json.Is(true))
                    .WithBody("user", Json.Absent)
                    .Or(FormerHypothesis("user is sent", Observed), Expect.Status(201).WithBody("user.id", Json.Is(bot)))
            );

        scenario
            .Step("1.b", "create a second emoji of the same name")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(Emoji("probe_ur078_<run>", EmojiImages.Png))
            .CaptureIfCreated("id", out var twin)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{twin}")
            .Expect(Expect.Status(201).WithBody("id", Json.Present).Or("a name is unique", Expect.Status(400).Code(50035)));

        scenario
            .Step("1.c", "list the emojis: their order")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/emojis")
            .Expect(Expect.Status(200))
            .Observe("emojis after two creations", "$");

        Refused(scenario, g1, "2.a", "create an emoji whose name has a hyphen", "probe_ur078-<run>");
        Refused(scenario, g1, "2.b", "create an emoji whose name has an accented letter", "probe_ur078_é<run>");

        scenario
            .Step("3", "create an emoji restricted to a role that does not exist")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(ProbeJson.FromLiteral($$"""{"name":"probe_ur078r_<run>","image":"{{EmojiImages.Png}}","roles":["1"]}"""))
            .CaptureIfCreated("id", out var withRole)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{withRole}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("roles", Json.Present)
                    .WithBody("roles[0]", Json.Absent)
                    .Or(FormerHypothesis("unknown role", Observed), Expect.Status(404).Code(10011))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("the unknown role is kept", Expect.Status(201).WithBody("roles[0]", Json.Is("1")))
            )
            .Observe("roles", "roles");

        scenario
            .Step("4", "create an emoji from an incompressible image of 300 KiB")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(Emoji("probe_ur078b_<run>", EmojiImages.IncompressiblePng))
            .CaptureIfCreated("id", out var big)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{big}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("image", "BINARY_TYPE_MAX_SIZE")
                    .Or("400 with another code", Expect.Status(400))
                    .Or("accepted", Expect.Status(201))
            )
            .Observe("errors tree", "errors")
            .Observe("code", "code");

        scenario
            .Step("5", "create an emoji from an animated WebP")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(Emoji("probe_ur078w_<run>", EmojiImages.AnimatedWebp))
            .CaptureIfCreated("id", out var webp)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{webp}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("animated", Json.Is(true))
                    .Or(FormerHypothesis("not recognised as animated", Observed), Expect.Status(201).WithBody("animated", Json.Is(false)))
                    .Or("refused", Expect.Status(400).Code(50035))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("5.b", "create an emoji from a still WebP")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(Emoji("probe_ur078s_<run>", EmojiImages.StillWebp))
            .CaptureIfCreated("id", out var still)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{still}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("animated", Json.Is(false))
                    .Or("taken for an animated one", Expect.Status(201).WithBody("animated", Json.Is(true)))
                    .Or("refused", Expect.Status(400).Code(50035))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.a", "read the emojis of $G5, to take the first one")
            .Rest(HttpMethod.Get, $"/guilds/{g5}/emojis")
            .Capture("[0].id", out var foreign)
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Present));

        scenario
            .Step("6.b", "get on $G1 the emoji of another guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/emojis/{foreign}")
            .Expect(Expect.Status(404).Code(10014).Or("found across guilds", Expect.Status(200)));

        scenario
            .Step("6.c", "control: get the emoji of the run")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/emojis/{first}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(bot))
                    .Or(FormerHypothesis("without user", Observed), Expect.Status(200).WithBody("user", Json.Absent))
            );

        scenario
            .Step("6.d", "get an emoji that does not exist")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/emojis/{unknown}")
            .Expect(Expect.Status(404).Code(10014));

        scenario
            .Step("7", "rename the emoji of the run")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/emojis/{first}")
            .Json($$"""{"name": "probe_ur078p_<run>"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user", Json.Absent)
                    .Or(FormerHypothesis("user is sent", Observed), Expect.Status(200).WithBody("user.id", Json.Is(bot)))
            );

        scenario
            .Step("7.b", "restrict the emoji of the run to a role that does not exist")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/emojis/{first}")
            .Json(ProbeJson.FromLiteral("""{"roles":["1"]}"""))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles", Json.Present)
                    .WithBody("roles[0]", Json.Absent)
                    .Or("unknown role", Expect.Status(404).Code(10011))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("the unknown role is kept", Expect.Status(200).WithBody("roles[0]", Json.Is("1")))
            )
            .Observe("roles", "roles");

        scenario
            .Step("8", "delete the emoji of the run")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/emojis/{first}")
            .Expect(Expect.Status(204));

        scenario
            .Step("9", "get the deleted emoji")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/emojis/{first}")
            .Expect(Expect.Status(404).Code(10014));

        scenario
            .Step("10", "create a 51st still emoji")
            .NotAutomated(
                "needs 50 creations on a route with a quota of its own per guild that no document gives: it could block the emojis of $G1 for hours; by hand, if $G1 is already near the limit"
            );
    }

    private static void Refused(ScenarioBuilder scenario, Ref guild, string number, string title, string name)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/emojis")
            .Json(Emoji(name, EmojiImages.Png))
            .CaptureIfCreated("id", out var created)
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/emojis/{created}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "STRING_TYPE_REGEX", "String value did not match validation regex.")
                    .Or("another error on name", Expect.Status(400).Code(50035).FieldErrorPresent("name"))
                    .Or("accepted", Expect.Status(201))
            )
            .Observe("errors tree", "errors")
            .Observe("name", "name");
    }

    private static ProbeJson Emoji(string name, string image) => ProbeJson.FromLiteral($$"""{"name":"{{name}}","image":"{{image}}"}""");
}
