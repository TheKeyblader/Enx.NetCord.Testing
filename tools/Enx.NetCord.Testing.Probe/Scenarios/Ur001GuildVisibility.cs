using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-001: what the bot sees of a guild it is not a member of (<c>$G2</c>). The expectation of a step is the hypothesis of the point
/// (ADR 0004, amendment 04B), which the fake follows: the guild itself and the leaving of it are 404 <c>10004</c> (the profile
/// <c>Hidden</c>), the sub-resources, the channels and the guild commands are 403 <c>50001</c> (the profile <c>Denied</c>), and a guild
/// that does not exist is 404 <c>10004</c> everywhere. Steps 9.a to 9.c are the questions that amendment 05C of ADR 0005 added (E2):
/// the access to the guild comes before the form of the body. The routes under <c>/guilds/{guild_id}</c> have no route scope yet
/// (PAR-ERR-03D), so the fake still validates the body first: the expectation is the target of the amendment and the named alternative
/// "(current fake, before PAR-ERR-03D)" is what the fake answers today. Step 6 of the point was answered by UR-004 (step 3.b) and is not
/// repeated; step 7 needs a human.
/// </summary>
internal sealed class Ur001GuildVisibility : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-001";

    /// <inheritdoc />
    public string Title => "Visibility of a guild without the bot";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g2 = scenario.GuildWithoutBot("G2");
        var ch2 = scenario.Channel("CH2");
        var app = scenario.Application;
        var unknown = scenario.Unknown;

        scenario.Costs(
            Cost.Destructive(
                "`run` refuses to start while the bot is a member of $G2; if it joins during the run, 1.b renames $G2 to \"x\" without restoring the name and step 5 makes the bot leave $G2; the other steps write nothing"
            )
        );
        scenario.Deviation(
            "1 and 8: the preview of step 8 is the request of 1.c (GET /guilds/$G2/preview): one request answers both; the alternative \"preview of a guild that is public\" is the question of 8"
        );
        scenario.Deviation("2.b: $APP is the application ID, which is the ID of the bot user");
        scenario.Deviation("6: answered by UR-004 step 3.b (403 50001, observed 2026-12-03): not repeated here");
        scenario.Deviation(
            "9: the form is wrong on purpose and nothing is created or changed, whatever Discord answers: the name is empty and the guild 1 does not exist"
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
            .Expect(Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004)));

        scenario
            .Step("2.c", "GET the roles of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/roles")
            .Expect(Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004)));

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
            .Expect(Expect.Status(404).Code(10004));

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

        // Step 9 (amendment 05C of ADR 0005, E2): the access to the guild comes before the form of the body.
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
                    .Status(403)
                    .Code(50001)
                    .Or(CurrentFakeGuild("structure checked first"), Expect.Status(400).Code(50035))
                    .Or("the guild is hidden", Expect.Status(404).Code(10004))
            )
            .Observe("error message", "message");
    }
}
