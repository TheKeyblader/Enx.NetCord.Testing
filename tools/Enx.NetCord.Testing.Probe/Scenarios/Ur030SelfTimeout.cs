using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-030: the bot times itself out (M1-ADR-04D § 3, completes UR-019). The hypothesis of the point, which the fake follows, is that
/// it cannot: 403 <c>50013</c>, as for kicking or banning itself. A plan cannot write a date relative to the run, so the run creates
/// an invite of five minutes on a temporary channel and uses the <c>expires_at</c> of the answer as the end of the timeout: if Discord
/// accepts it, the timeout ends by itself within five minutes. A refusal proves the point only when nothing else explains it, so the
/// run reads the permissions of the bot (0.a, 0.c) and, after the point's own steps, times <c>Users:Second</c> out as a witness (3).
/// </summary>
internal sealed class Ur030SelfTimeout : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-030";

    /// <inheritdoc />
    public string Title => "Timeout of the bot by itself";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var second = scenario.User("Second");
        var channel = scenario.TempTextChannel(g1, "ur030");

        scenario.Costs(
            Cost.Destructive(
                "1 asks to time the bot out in $G1 for five minutes, which Discord is expected to refuse; if it accepts, the bot may be unable to lift it (a member in timeout has no permission) and the deletion of the temporary channel then fails: it ends by itself within five minutes, after which sweep removes the channel. 0.a stops the run when the bot has a timeout date, a past one included; without 0.a (--steps) that guard does not play, and a timeout someone placed on the bot can be replaced or lifted"
            ),
            Cost.Destructive(
                "3.b puts $Second in timeout for five minutes and the cleanup lifts it: 3.a stops it when $Second has a timeout date. Without 3.a (--steps) that guard does not play, and a timeout someone placed is lifted and not put back"
            )
        );
        scenario.Deviation(
            "the end of the timeout is the expires_at of a five-minute invite created on a temporary channel (0.b), not now plus one hour: a plan cannot write a date relative to the run; the invite goes with the channel"
        );
        scenario.Deviation(
            "the answer of 1 proves something only if the bot has MODERATE_MEMBERS and no ADMINISTRATOR (Discord refuses the timeout of an administrator): read the roles of the bot (0.a) and their permissions, those of @everyone included (0.c), in the JSONL journal: the summary writes <id> for the role IDs, so it cannot link the two (jq command in docs/technical/probe.md); 3 is added as a witness that the bot can time a member out"
        );

        scenario
            .Step("0.a", "read the member of the bot: its roles, and no timeout before the run")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{app}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("communication_disabled_until", Json.AbsentOrNull)
                    .Or(
                        "a timeout date: the bot is in timeout, or Discord keeps a past one (read it below)",
                        Expect.Status(200).WithBody("communication_disabled_until", Json.Present)
                    )
            )
            .Observe("timeout date before the run", "communication_disabled_until")
            .Observe("roles of the bot", "roles")
            // A bot already in timeout would make 2 unreadable, and the cleanup of 1 would lift a timeout someone placed.
            .Precondition();

        scenario
            .Step("0.b", "create an invite of five minutes: its expiry is the end of the timeout")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .CaptureSecret("code", "invite", out var code)
            .Capture("expires_at", out var until)
            .Cleanup(HttpMethod.Delete, $"/invites/{code}")
            .Expect(Expect.Status(200));

        scenario
            .Step("0.c", "read the roles of $G1: the permissions of the bot")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Expect(Expect.Status(200).WithBody("[0].permissions", Json.Present))
            .Observe("roles of the guild", "$");

        scenario
            .Step("1", "the bot times itself out")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{app}")
            .Json($$"""{"communication_disabled_until": {{until}} }""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{app}", $$"""{"communication_disabled_until": null}""")
            .Expect(Expect.Status(403).Code(50013).Or("accepted", Expect.Status(200)).Or("a form error", Expect.Status(400).Code(50035)))
            .Observe("error message", "message");

        scenario
            .Step("2", "read the member of the bot again")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{app}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("communication_disabled_until", Json.AbsentOrNull)
                    .Or(
                        "a timeout date is written: the bot is in timeout if it is later than the run",
                        Expect.Status(200).WithBody("communication_disabled_until", Json.Present)
                    )
            )
            .Observe("end of the timeout", "communication_disabled_until");

        // Step 3, after the point's own steps: a timeout of $Second on the way does not keep 1 and 2 from running.
        scenario
            .Step("3.a", "check that $Second has no timeout")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(second))
                    .WithBody("communication_disabled_until", Json.AbsentOrNull)
                    .Or(
                        "$Second has a timeout date (Discord may keep a past one: read it below)",
                        Expect.Status(200).WithBody("user.id", Json.Is(second))
                    )
            )
            .Observe("timeout date of $Second before the run", "communication_disabled_until")
            .Precondition();

        scenario
            .Step("3.b", "witness: the bot times $Second out")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"communication_disabled_until": {{until}} }""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .Or(
                        "refused: the bot lacks MODERATE_MEMBERS or a higher role, $Second is an administrator, or the bot is in timeout (1 accepted)",
                        Expect.Status(403).Code(50013)
                    )
            )
            .Observe("error message", "message");
    }
}
