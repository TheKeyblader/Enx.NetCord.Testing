using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-001: what the bot sees of a guild it is not a member of (<c>$G2</c>). The main expectation of a step is what Discord answered on
/// 2026-12-10 (the "Réponse" of the point): the guild itself, its member and its roles are 404 <c>10004</c>, the channels and the guild
/// commands (of a guild that does not exist too) are 403 <c>50001</c>, and a channel is created with its form judged before the access.
/// The named alternative "(current fake, before …)" is what the fake answers until PAR-ERR-02A (profile of the sub-resources) and
/// PAR-ERR-03D (order under <c>/guilds/{guild_id}</c>). The member search (2.f) is 404 <c>10004</c> too, observed by UR-019 (step 8);
/// the member list and the bans (2.d, 2.e) were not observed, nor were one role, the invites, the emojis and the stickers (2.g to
/// 2.j): 2.d, 2.e and 2.g to 2.j are the step 10 of the point. The steps numbered 10 and 11 here are the cases 1 to 7 of
/// UR-132 (amendment 05I of ADR 0005): the form of a sub-resource is judged before the access, the form of the path and of the query
/// before the access everywhere. Cases 8 and 9 of UR-132 belong to UR-019. Step 6 of the point was answered by UR-004 (step 3.b) and is
/// not repeated; step 7 needs a human.
/// </summary>
internal sealed class Ur001GuildVisibility : IProbeScenario
{
    private const string AccessFirst = "the access is judged before the form";
    private const string HiddenFirst = "the access is judged before the form, the guild hidden";

    /// <inheritdoc />
    public string Id => "UR-001";

    /// <inheritdoc />
    public string Title => "Visibility of a guild without the bot";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g2 = scenario.GuildWithoutBot("G2");
        var ch2 = scenario.Channel("CH2");
        var second = scenario.OptionalUser("Second");
        var app = scenario.Application;
        var unknown = scenario.Unknown;

        // Every write of the plan: each is expected to be refused, the bot not being in $G2.
        scenario.CostsOf(
            Cost.Destructive(
                "`run` refuses to start while the bot is a member of $G2; if it joins during the run, 1.b renames $G2 to \"x\" without restoring the name, step 5 makes the bot leave $G2 and 10.1 creates a role (removed at the end); 11 is only sent when 11.0 has just read that the bot is not in $G2, so no earlier ban of $Second is overwritten or lifted; the other steps write nothing"
            ),
            "1.b",
            "5",
            "9.a",
            "9.b",
            "9.c",
            "10.1",
            "10.2",
            "10.3",
            "10.4",
            "10.7",
            "11"
        );
        scenario.Deviation(
            "1 and 8: the preview of step 8 is the request of 1.c (GET /guilds/$G2/preview): one request answers both; the alternative \"preview of a guild that is public\" is the question of 8"
        );
        scenario.Deviation("2.b: $APP is the application ID, which is the ID of the bot user");
        scenario.Deviation(
            "2.d to 2.f (member list, bans, search) are added to the step 2 of the point, which stops at the channels, the member and the roles. The member list needs the privileged intent GUILD_MEMBERS to be enabled: without it a 403 50001 does not tell the guild from the intent"
        );
        scenario.Deviation("6: answered by UR-004 step 3.b (403 50001, observed 2026-12-03): not repeated here");
        scenario.Deviation(
            "the step 10 of the point (sub-resources not observed yet) is 2.d, 2.e and 2.g to 2.j here, the steps 10.x being the cases of UR-132; rerun it with --steps 2.d,2.e,2.g,2.h,2.i,2.j"
        );
        scenario.Deviation(
            "9 and 10: the form is wrong on purpose and nothing is created or changed, whatever Discord answers, as long as the bot is not a member of $G2"
        );
        scenario.Deviation(
            "10.x is the case x of UR-132 (10.6a and 10.6b are the two requests of the case 6; the case 5 is step 11); 10.7 is in $G1, where the bot is, with a role_id that is no ID"
        );
        scenario.Deviation(
            "11: the case names bans/1; the guard of ADR 0015 (7) lets the tool ban an account of Users:* only, so the target is Users:Second (optional for this scenario: without it 11 is inconclusive and the rest runs); the body is not valid, so nobody is banned. It is sent last, after 11.0: not if the bot joined $G2 during the run"
        );

        // Step 1: the guild itself.
        scenario
            .Step("1.a", "GET the guild the bot is not a member of")
            .Rest(HttpMethod.Get, $"/guilds/{g2}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10004)
                    .Or("access refused like a sub-resource", Expect.Status(403).Code(50001))
                    .Or("the guild is served", Expect.Status(200))
            );

        scenario
            .Step("1.b", "PATCH the name of the guild the bot is not a member of")
            .Rest(HttpMethod.Patch, $"/guilds/{g2}")
            .Json($$"""{"name": "x"}""")
            .Expect(Expect.Status(404).Code(10004).Or("access refused like a sub-resource", Expect.Status(403).Code(50001)));

        scenario
            .Step("1.c", "GET the preview of the guild (and 8: a public guild)")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/preview")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10004)
                    .Or("access refused like a sub-resource", Expect.Status(403).Code(50001))
                    .Or("the preview of a guild that is public (discovery)", Expect.Status(200).WithBody("id", Json.Is(g2)))
            );

        scenario
            .Step("1.d", "GET a guild that does not exist")
            .Rest(HttpMethod.Get, $"/guilds/{unknown}")
            .Expect(Expect.Status(404).Code(10004));

        // Step 2: the sub-resources of the guild.
        scenario
            .Step("2.a", "GET the channels of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/channels")
            .Expect(Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004)));

        scenario
            .Step("2.b", "GET the member that is the application")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/members/{app}")
            .Expect(HiddenSubResource());

        scenario.Step("2.c", "GET the roles of the guild").Rest(HttpMethod.Get, $"/guilds/{g2}/roles").Expect(HiddenSubResource());

        scenario
            .Step("2.d", "GET the member list of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/members")
            .Expect(Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004)));

        scenario
            .Step("2.e", "GET the bans of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/bans")
            .Expect(Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004)));

        scenario
            .Step("2.f", "search the members of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/members/search")
            .Query("query", "probe")
            .Expect(HiddenSubResource());

        // Step 10 of the point: reads only. $G2 is also the ID of its @everyone role.
        scenario
            .Step("2.g", "GET one role of the guild (@everyone)")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/roles/{g2}")
            .Expect(RefusedSubResource());

        scenario.Step("2.h", "GET the invites of the guild").Rest(HttpMethod.Get, $"/guilds/{g2}/invites").Expect(RefusedSubResource());

        scenario.Step("2.i", "GET the emojis of the guild").Rest(HttpMethod.Get, $"/guilds/{g2}/emojis").Expect(RefusedSubResource());

        scenario.Step("2.j", "GET the stickers of the guild").Rest(HttpMethod.Get, $"/guilds/{g2}/stickers").Expect(RefusedSubResource());

        // Step 3: a channel of that guild.
        scenario
            .Step("3.a", "GET a channel of the guild")
            .Rest(HttpMethod.Get, $"/channels/{ch2}")
            .Expect(Expect.Status(403).Code(50001).Or("the channel is hidden", Expect.Status(404).Code(10003)));

        scenario
            .Step("3.b", "GET the messages of a channel of the guild")
            .Rest(HttpMethod.Get, $"/channels/{ch2}/messages")
            .Expect(Expect.Status(403).Code(50001).Or("the channel is hidden", Expect.Status(404).Code(10003)));

        // Step 4: the commands of the application in that guild, then in a guild that does not exist.
        scenario
            .Step("4.a", "GET the commands of the application in the guild")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands")
            .Expect(Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004)));

        scenario
            .Step("4.b", "GET the commands of the application in a guild that does not exist")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{unknown}/commands")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or(CurrentFakeUntil("the unknown guild is 404", "PAR-ERR-02A"), Expect.Status(404).Code(10004))
            );

        // Step 5: leaving a guild the bot is not in.
        scenario
            .Step("5", "leave a guild the bot is not a member of")
            .Rest(HttpMethod.Delete, $"/users/@me/guilds/{g2}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10004)
                    .Or("access refused like a sub-resource", Expect.Status(403).Code(50001))
                    .Or("accepted", Expect.Status(204))
            );

        // Step 7: a human step.
        scenario
            .Step("7", "receive an interaction in $G1, remove the bot from $G1, and POST a followup within 15 minutes")
            .NotAutomated(
                "the interaction is a slash command run by a human in $G1 and the removal of the bot is a kick by a human (MP-04B); the intended result is a followup accepted (204 or 200) after the bot left, because the token of the interaction still lives"
            );

        // Step 9 (amendments 05C and 05I of ADR 0005): /guilds/{guild_id} judges the access first, its sub-resources the form first.
        scenario
            .Step("9.a", "PATCH a guild that does not exist with a name that is empty")
            .Rest(HttpMethod.Patch, $"/guilds/{unknown}")
            .Json($$"""{"name": ""}""")
            .Expect(Expect.Status(404).Code(10004).Or(CurrentFakeGuild("structure checked first"), Expect.Status(400).Code(50035)))
            .Observe("error message", "message");

        scenario
            .Step("9.b", "PATCH the guild the bot is not a member of with a name that is empty")
            .Rest(HttpMethod.Patch, $"/guilds/{g2}")
            .Json($$"""{"name": ""}""")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10004)
                    .Or(CurrentFakeGuild("structure checked first"), Expect.Status(400).Code(50035))
                    .Or("access refused like a sub-resource", Expect.Status(403).Code(50001))
            )
            .Observe("error message", "message");

        scenario
            .Step("9.c", "create a channel with a name that is empty in the guild the bot is not a member of")
            .Rest(HttpMethod.Post, $"/guilds/{g2}/channels")
            .Json($$"""{"name": ""}""")
            .CaptureIfCreated("id", out var created)
            .Cleanup(HttpMethod.Delete, $"/channels/{created}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH")
                    .FieldError("name", "CHANNEL_NAME_INVALID")
                    .Or(AccessFirst, Expect.Status(403).Code(50001))
                    .Or(HiddenFirst, Expect.Status(404).Code(10004))
            )
            .Observe("errors tree", "errors");

        // Steps 10 and 11: UR-132, cases 1 to 7.
        scenario
            .Step("10.1", "create a role with a color that is no number in the guild without the bot")
            .Rest(HttpMethod.Post, $"/guilds/{g2}/roles")
            .Json($$"""{"color": "x"}""")
            .CaptureIfCreated("id", out var role)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g2}/roles/{role}")
            .Expect(FormFirst("color"))
            .Observe("errors tree", "errors");

        scenario
            .Step("10.2", "bulk ban with an empty body")
            .Rest(HttpMethod.Post, $"/guilds/{g2}/bulk-ban")
            .Json($$"""{}""")
            .Expect(FormFirst("user_ids"))
            .Observe("errors tree", "errors");

        scenario
            .Step("10.3", "move a channel whose id is no ID")
            .Rest(HttpMethod.Patch, $"/guilds/{g2}/channels")
            .Json($$"""[{"id": "x"}]""")
            .Expect(FormFirst("0.id"))
            .Observe("errors tree", "errors");

        scenario
            .Step("10.4", "PATCH a role with a color that is no number")
            .Rest(HttpMethod.Patch, $"/guilds/{g2}/roles/{unknown}")
            .Json($$"""{"color": "x"}""")
            .Expect(FormFirst("color"))
            .Observe("errors tree", "errors");

        scenario
            .Step("10.6a", "list the members with a limit that is no number")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/members")
            .Query("limit", "abc")
            .Expect(FormFirst("limit"))
            .Observe("errors tree", "errors");

        scenario
            .Step("10.6b", "GET the guild with a with_counts that is no boolean")
            .Rest(HttpMethod.Get, $"/guilds/{g2}")
            .Query("with_counts", "x")
            .Expect(FormFirst("with_counts"))
            .Observe("errors tree", "errors");

        scenario
            .Step("10.7", "PATCH a role whose role_id is no ID, with a color that is no number, in $G1")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/roles/abc")
            .Json($$"""{"color": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldErrorPresent("role_id")
                    .WithBody("errors.color", Json.Absent)
                    .Or(
                        CurrentFakeGuild("the errors of the body are gathered with those of the path"),
                        Expect.Status(400).Code(50035).FieldErrorPresent("role_id").FieldErrorPresent("color")
                    )
            )
            .Observe("errors tree", "errors");

        // Case 5 is step 11, last, so that its guard holds nothing else back; selecting 11 selects 11.0 too. The ban and its cleanup
        // would overwrite and lift a ban that predates the run if Discord accepted it, which needs the bot in $G2 (ADR 0015 (7)).
        scenario
            .Step("11.0", "check that the bot is still not a member of the guild, before the ban of 11")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/members/{app}")
            .Expect(HiddenSubResource().Or("the bot is a member of the guild", Expect.Status(200)))
            .Precondition();

        scenario
            .Step("11", "ban with delete_message_seconds below the minimum")
            .Rest(HttpMethod.Put, $"/guilds/{g2}/bans/{second}")
            .Json($$"""{"delete_message_seconds": -1}""")
            .Cleanup(HttpMethod.Delete, $"/guilds/{g2}/bans/{second}")
            .Expect(FormFirst("delete_message_seconds"))
            .Observe("errors tree", "errors");
    }

    // The member, the roles (UR-001) and the member search (UR-019) were observed as hidden (404); the fake refuses them like the other sub-resources until PAR-ERR-02A.
    private static RestExpectation HiddenSubResource() =>
        Expect
            .Status(404)
            .Code(10004)
            .Or(CurrentFakeUntil("access refused like the other sub-resources", "PAR-ERR-02A"), Expect.Status(403).Code(50001));

    // What the fake answers for the sub-resources nobody has observed yet: refused, not hidden.
    private static RestExpectation RefusedSubResource() =>
        Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004));

    // A wrong form that is judged before the access to the guild (UR-132).
    private static RestExpectation FormFirst(string field) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldErrorPresent(field)
            .Or(AccessFirst, Expect.Status(403).Code(50001))
            .Or(HiddenFirst, Expect.Status(404).Code(10004));
}
