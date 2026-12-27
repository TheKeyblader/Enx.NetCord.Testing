using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-030: the bot times itself out (M1-ADR-04D § 3, completes UR-019). The hypothesis of the point, which the fake follows, is that
/// it cannot: 403 <c>50013</c>, as for kicking or banning itself. A plan cannot write a date relative to the run, so the run creates
/// an invite of five minutes on a temporary channel and uses the <c>expires_at</c> of the answer as the end of the timeout: if Discord
/// accepts it, the timeout ends by itself within five minutes.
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
        var channel = scenario.TempTextChannel(g1, "ur030");

        scenario.Costs(
            Cost.Destructive(
                "1 asks to time the bot out in $G1 for five minutes, which Discord is expected to refuse; if it accepts, the bot may be unable to lift it (a member in timeout has no permission) and the deletion of the temporary channel then fails: it ends by itself within five minutes, after which sweep removes the channel"
            )
        );
        scenario.Deviation(
            "the end of the timeout is the expires_at of a five-minute invite created on a temporary channel (0.b), not now plus one hour: a plan cannot write a date relative to the run; the invite goes with the channel"
        );

        scenario
            .Step("0.a", "read the member of the bot: no timeout before the run")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{app}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("communication_disabled_until", Json.AbsentOrNull)
                    .Or("the bot is already in timeout", Expect.Status(200).WithBody("communication_disabled_until", Json.Present))
            )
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
                    .Or("the bot is in timeout", Expect.Status(200).WithBody("communication_disabled_until", Json.Present))
            )
            .Observe("end of the timeout", "communication_disabled_until");
    }
}
