using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-043: the token routes of an interaction once its channel is deleted, for an ephemeral response (steps 1 and 5), a public one
/// (steps 2 and 6) and a deferred one whose first followup comes after the deletion (steps 3 and 7). Expected, as the fake does it:
/// <c>GET</c>, <c>PATCH</c> and <c>DELETE</c> of a message are 404 <c>10008</c>, a followup is 404 <c>10003</c>. Three gestures of one
/// command, then one deletion.
/// </summary>
internal sealed class Ur043DeletedChannelTokenRoutes : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-043";

    /// <inheritdoc />
    public string Title => "Token routes after the channel is deleted";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var room = scenario.TempTextChannel(g1, "ur043", replaces: "CH");
        var command = scenario.TempGuildCommand(g1, "ur043");

        scenario.Deviation("the point's /probe is a temporary command probe-ur043-…");
        scenario.Deviation(
            "the three passes (ephemeral, public, deferred) use three gestures in one temporary channel, deleted once (step 4), instead of one channel per pass"
        );
        scenario.Deviation(
            "1.c, 1.d, 2.c and 2.d read both messages before the deletion: a 404 after it proves something only for a message that was readable"
        );
        scenario.Costs(
            Cost.Note(
                "4 deletes the temporary channel of this run, never one of yours; a partial rerun (--steps) takes 0.connect,1,4,5 (ephemeral) or 0.connect,2,4,6 (public) or 0.connect,3,4,7 (deferred): the routes after 4 mean nothing without their own gesture"
            )
        );

        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);
        scenario.Step("0.connect", "connect: the interactions arrive on the Gateway").Connect(bot);

        scenario
            .Step("1.run", "gesture A: the operator runs the command (ephemeral pass)")
            .Human(
                $"In {room}, run {command}. It may say the interaction failed: that is expected.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var a)
            .CaptureSecret("token", "interaction-token", out var tokenA);

        scenario
            .Step("1.a", "respond with an ephemeral message")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "ur043 ephemeral", "flags": 64}}""")
            .Expect(Expect.Status(204));

        scenario
            .Step("1.b", "send an ephemeral followup")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenA}", ProbeAuth.None)
            .Json($$"""{"content": "ur043 ephemeral followup", "flags": 64}""")
            .Expect(Expect.Status(200))
            .Capture("id", out var followupA);

        scenario
            .Step("1.c", "control: @original is readable before the deletion")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenA}/messages/@original", ProbeAuth.None)
            .Expect(Expect.Status(200));

        scenario
            .Step("1.d", "control: the followup is readable before the deletion")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenA}/messages/{followupA}", ProbeAuth.None)
            .Expect(Expect.Status(200));

        scenario
            .Step("2.run", "gesture B: the operator runs the command again (public pass)")
            .Human($"Run {command} again in {room}.", HumanCompletion.Command(command).In(room))
            .Capture("id", out var b)
            .CaptureSecret("token", "interaction-token", out var tokenB);

        scenario
            .Step("2.a", "respond with a public message")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "ur043 public"}}""")
            .Expect(Expect.Status(204));

        scenario
            .Step("2.b", "send a public followup")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenB}", ProbeAuth.None)
            .Json($$"""{"content": "ur043 public followup"}""")
            .Expect(Expect.Status(200))
            .Capture("id", out var followupB);

        scenario
            .Step("2.c", "control: @original is readable before the deletion")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenB}/messages/@original", ProbeAuth.None)
            .Expect(Expect.Status(200));

        scenario
            .Step("2.d", "control: the followup is readable before the deletion")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenB}/messages/{followupB}", ProbeAuth.None)
            .Expect(Expect.Status(200));

        scenario
            .Step("3.run", "gesture C: the operator runs the command a third time (deferred pass)")
            .Human(
                $"Run {command} a third time in {room}. It will say it is thinking, and the channel will disappear: leave it.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var c)
            .CaptureSecret("token", "interaction-token", out var tokenC);

        scenario
            .Step("3.a", "defer the response")
            .Rest(HttpMethod.Post, $"/interactions/{c}/{tokenC}/callback", ProbeAuth.None)
            .Json($$"""{"type": 5}""")
            .Expect(Expect.Status(204));

        scenario
            .Step("4", "delete the temporary channel")
            .Rest(HttpMethod.Delete, $"/channels/{room}")
            .Expect(Expect.Status(200))
            .Precondition();

        DeadRoutes(scenario, "5", "ephemeral", app, tokenA, followupA);
        DeadRoutes(scenario, "6", "public", app, tokenB, followupB);

        scenario
            .Step("7.a", "first followup of the deferred response, after the deletion")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenC}", ProbeAuth.None)
            .Json($$"""{"content": "x"}""")
            .Expect(NoFollowup())
            .Observe("error message", "message");
    }

    // GET before PATCH before DELETE: a message that is still there is not removed before it has been read and edited.
    private static void DeadRoutes(ScenarioBuilder scenario, string number, string pass, Ref app, SecretRef token, Ref followup)
    {
        scenario
            .Step($"{number}.a", $"{pass}: read @original")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Expect(NoMessage("still readable", 200));

        scenario
            .Step($"{number}.b", $"{pass}: read the followup")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{token}/messages/{followup}", ProbeAuth.None)
            .Expect(NoMessage("still readable", 200));

        scenario
            .Step($"{number}.c", $"{pass}: edit @original")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Json($$"""{"content": "x"}""")
            .Expect(NoMessage("still editable", 200));

        scenario
            .Step($"{number}.d", $"{pass}: edit the followup")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/{followup}", ProbeAuth.None)
            .Json($$"""{"content": "x"}""")
            .Expect(NoMessage("still editable", 200));

        scenario
            .Step($"{number}.e", $"{pass}: delete @original")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Expect(NoMessage("still deletable", 204));

        scenario
            .Step($"{number}.f", $"{pass}: delete the followup")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{token}/messages/{followup}", ProbeAuth.None)
            .Expect(NoMessage("still deletable", 204));

        scenario
            .Step($"{number}.g", $"{pass}: send a new followup")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Json($$"""{"content": "x"}""")
            .Expect(NoFollowup())
            .Observe("error message", "message");
    }

    private static RestExpectation NoMessage(string label, int accepted) =>
        Expect.Status(404).Code(10008).Or("unknown channel", Expect.Status(404).Code(10003)).Or(label, Expect.Status(accepted));

    private static RestExpectation NoFollowup() =>
        Expect.Status(404).Code(10003).Or("unknown message", Expect.Status(404).Code(10008)).Or("accepted", Expect.Status(200));
}
