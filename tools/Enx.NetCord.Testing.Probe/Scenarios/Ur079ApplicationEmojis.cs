using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-079: the application emojis. Every expectation is what the run of 2026-12-27 observed, and what the point supposed before it
/// (ADR 0017, <c>docs/technical/state.md</c>) is a named alternative. The fake follows them (M4-REST-04) except 3.b: it has a single
/// application and answers "unknown application" for any other. 4.a2 (<c>user</c> on an accepted rename) was not observed: its
/// expectation is the fake's.
/// </summary>
internal sealed class Ur079ApplicationEmojis : IProbeScenario
{
    private const string NameTaken = "APPLICATION_EMOJI_NAME_ALREADY_TAKEN";
    private const string Observed = "2026-12-27";

    /// <inheritdoc />
    public string Id => "UR-079";

    /// <inheritdoc />
    public string Title => "Application emojis";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var application = scenario.Application;
        var bot = scenario.Bot;
        var unknown = scenario.Unknown;
        var otherBot = scenario.OptionalUser("OtherBot");

        scenario.CostsOf(Cost.Quota("application emoji creates", 1, "2000 per application"), "1.a", "1.c");
        scenario.Costs(
            Cost.Note(
                "every emoji created is deleted at the end; a partial rerun (--steps) must include 1, which creates the emojis of steps 4"
            )
        );
        scenario.Deviation("1.c: the other case is probe_UR079_, so that the name still starts with probe for `sweep`");
        scenario.Deviation("3.b: the other application is taken to have the ID of its bot user ($OtherBot, optional key)");
        scenario.Deviation("4 (rename to a taken name, get, delete) is not in the procedure: the point is about the five routes");
        scenario.Deviation("5: the 2001st emoji and its 30008 are not automated");
        scenario.Deviation(
            "4.a2 is added: the run of 2026-12-27 read no accepted rename, so whether its answer carries user is what the fake extrapolates from the creation"
        );

        scenario
            .Step("0", "list the application emojis before the run")
            .Rest(HttpMethod.Get, $"/applications/{application}/emojis")
            .Expect(Expect.Status(200).WithBody("items", Json.Present))
            .Observe("emojis before", "$");

        scenario
            .Step("1.a", "create an application emoji")
            .Rest(HttpMethod.Post, $"/applications/{application}/emojis")
            .Json(Emoji("probe_ur079_<run>"))
            .Capture("id", out var first)
            .Cleanup(HttpMethod.Delete, $"/applications/{application}/emojis/{first}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("animated", Json.Is(false))
                    .WithBody("user", Json.Absent)
                    .Or(FormerHypothesis("user is sent", Observed), Expect.Status(201).WithBody("user.id", Json.Is(bot)))
            );

        scenario
            .Step("1.b", "create a second emoji of the same name")
            .Rest(HttpMethod.Post, $"/applications/{application}/emojis")
            .Json(Emoji("probe_ur079_<run>"))
            .CaptureIfCreated("id", out var twin)
            .Cleanup(HttpMethod.Delete, $"/applications/{application}/emojis/{twin}")
            .Expect(Expect.Status(400).Code(50035).FieldError("name", NameTaken).Or("accepted", Expect.Status(201)))
            .Observe("errors tree", "errors");

        scenario
            .Step("1.c", "create the same name in another case")
            .Rest(HttpMethod.Post, $"/applications/{application}/emojis")
            .Json(Emoji("probe_UR079_<run>"))
            .CaptureIfCreated("id", out var otherCase)
            .Cleanup(HttpMethod.Delete, $"/applications/{application}/emojis/{otherCase}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("id", Json.Present)
                    .Or("case is ignored", Expect.Status(400).Code(50035).FieldErrorPresent("name"))
            );

        scenario
            .Step("2", "list the application emojis")
            .Rest(HttpMethod.Get, $"/applications/{application}/emojis")
            .Expect(Expect.Status(200).WithBody("items[0].id", Json.Present).WithBody("items[0].user.id", Json.Present))
            .Observe("emojis", "$");

        scenario
            .Step("3.a", "list the emojis of an application that does not exist")
            .Rest(HttpMethod.Get, $"/applications/{unknown}/emojis")
            .Expect(Expect.Status(404).Code(10002).Or(FormerHypothesis("missing access", Observed), Expect.Status(403).Code(50001)));

        scenario
            .Step("3.b", "list the emojis of another application")
            .Rest(HttpMethod.Get, $"/applications/{otherBot}/emojis")
            .Expect(
                Expect
                    .Status(403)
                    .Code(20012)
                    .Or(FormerHypothesis("missing access", Observed), Expect.Status(403).Code(50001))
                    .Or("unknown application", Expect.Status(404).Code(10002))
            );

        scenario
            .Step("4.a", "rename the emoji of 1.c to the name of the first")
            .Rest(HttpMethod.Patch, $"/applications/{application}/emojis/{otherCase}")
            .Json($$"""{"name": "probe_ur079_<run>"}""")
            .Expect(Expect.Status(400).Code(50035).FieldError("name", NameTaken).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("4.a2", "rename the first emoji to a free name: is user sent?")
            .Rest(HttpMethod.Patch, $"/applications/{application}/emojis/{first}")
            .Json($$"""{"name": "probe_ur079p_<run>"}""")
            .Expect(
                Expect.Status(200).WithBody("user", Json.Absent).Or("user is sent", Expect.Status(200).WithBody("user.id", Json.Is(bot)))
            )
            .Observe("renamed emoji", "$");

        scenario
            .Step("4.b", "get an application emoji")
            .Rest(HttpMethod.Get, $"/applications/{application}/emojis/{first}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(bot)));

        scenario.Step("4.c", "delete it").Rest(HttpMethod.Delete, $"/applications/{application}/emojis/{first}").Expect(Expect.Status(204));

        scenario
            .Step("4.d", "get the deleted emoji")
            .Rest(HttpMethod.Get, $"/applications/{application}/emojis/{first}")
            .Expect(Expect.Status(404).Code(10014));

        scenario
            .Step("5", "create the 2001st application emoji")
            .NotAutomated("needs 2000 creations: the limit is not the purpose of a run");
    }

    private static ProbeJson Emoji(string name) => ProbeJson.FromLiteral($$"""{"name":"{{name}}","image":"{{EmojiImages.Png}}"}""");
}
