using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-005: the rules of the interaction responses (ADR 0007). The expectation of a step is the hypothesis of the point, which the fake
/// follows: a followup before the response is 404 <c>10015</c>, a callback of a forbidden type 400 <c>50035</c>, a second response 400
/// <c>40060</c>, a response after 3 s 404 <c>10062</c>, a missing <c>@original</c> 404 <c>10008</c>, an ephemeral message read by the
/// bot 404 <c>10008</c>, a token that was never issued or is older than 15 minutes 401 <c>50027</c>. Its last point (dispatches of an
/// ephemeral message) is corrected by UR-044 and not probed here. Three gestures of one command.
/// </summary>
internal sealed class Ur005InteractionRules : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-005";

    /// <inheritdoc />
    public string Title => "Interaction responses: deadline, single response, followups, ephemeral, token";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var unknown = scenario.Unknown;
        var room = scenario.TempTextChannel(g1, "ur005");
        var command = scenario.TempGuildCommand(g1, "ur005");

        scenario.Deviation(
            "the handler of the point is replaced by raw REST calls on the interaction the gesture creates: the status and the code are read from the response instead of a RestException"
        );
        scenario.Deviation("the button of the point's bot is not created: none of the listed cases uses it");
        scenario.Deviation("the delay of 3.5 s and the 15 minutes are counted from the reception of the interaction");
        scenario.Deviation(
            "the dispatches of the ephemeral message are not probed: that part of the hypothesis is corrected by UR-044, which has its own procedure"
        );
        scenario.Deviation("3.b proves nothing unless 3.a is a match: with no response at all, there is no @original either");
        scenario.Costs(
            Cost.Note(
                "a partial rerun (--steps) takes 0.connect and whole gesture groups (0.connect,1,4 or 0.connect,2 or 0.connect,3): a step run without those before it is inconclusive or answers another question"
            )
        );

        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);
        scenario.Step("0.connect", "connect: the interactions arrive on the Gateway").Connect(bot);

        // Gesture A: everything that needs one live interaction.
        scenario
            .Step("1.run", "gesture A: the operator runs the command")
            .Human(
                $"In Discord, open {room} and run {command}. A reply only you can see will appear.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var a)
            .CaptureSecret("token", "interaction-token", out var tokenA);

        scenario
            .Step("1.a", "followup before the initial response")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenA}", ProbeAuth.None)
            .Json($$"""{"content": "probe followup before the response"}""")
            .Expect(Expect.Status(404).Code(10015).Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");

        scenario
            .Step("1.b", "callback type 6 on a slash command")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA}/callback", ProbeAuth.None)
            .Json($$"""{"type": 6}""")
            .Expect(Expect.Status(400).Code(50035).FieldErrorPresent("type").Or("accepted", Expect.Status(204)))
            .Observe("errors", "errors");

        scenario
            .Step("1.c", "initial response: an ephemeral message")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "probe ephemeral", "flags": 64}}""")
            .Expect(Expect.Status(204));

        scenario
            .Step("1.d", "second initial response")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "probe second response"}}""")
            .Expect(Expect.Status(400).Code(40060).Or("accepted", Expect.Status(204)));

        scenario
            .Step("1.e", "followup with thread_id, username and avatar_url")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenA}", ProbeAuth.None)
            .Query("thread_id", unknown)
            .Json(
                $$"""{"content": "probe followup with webhook fields", "username": "probe-other-name", "avatar_url": "https://cdn.discordapp.com/embed/avatars/0.png"}"""
            )
            .Expect(Expect.Status(200).Or("thread_id is read", Expect.Status(404).Code(10003)))
            .Observe("followup author name", "author.username")
            .Observe("followup author avatar", "author.avatar")
            .Observe("followup channel", "channel_id");

        scenario
            .Step("1.f", "read @original: the ID of the ephemeral message")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenA}/messages/@original", ProbeAuth.None)
            .Expect(Expect.Status(200).WithBody("id", Json.Present))
            .Capture("id", out var ephemeral)
            .Observe("flags of the ephemeral message", "flags");

        scenario
            .Step("1.g", "the bot reads the ephemeral message by the channel route")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{ephemeral}")
            .Expect(Expect.Status(404).Code(10008).Or("readable", Expect.Status(200)));

        scenario
            .Step("1.h", "followup with an altered token (never issued)")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenA.Altered()}", ProbeAuth.None)
            .Json($$"""{"content": "probe altered token"}""")
            .Expect(Expect.Status(401).Code(50027).Or("unknown webhook (fauxcord)", Expect.Status(404).Code(10015)))
            .Observe("error message", "message");

        // Gesture B: the 3 seconds.
        scenario
            .Step("2.run", "gesture B: the operator runs the command again")
            .Human($"In {room}, run {command} again. It will fail on screen: that is expected.", HumanCompletion.Command(command).In(room))
            .Capture("id", out var b)
            .CaptureSecret("token", "interaction-token", out var tokenB);

        scenario.Step("2.a", "wait past the 3 s").Wait(TimeSpan.FromSeconds(3.5), "past the 3 s of the initial response", since: tokenB);

        scenario
            .Step("2.b", "initial response after more than 3 s")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "probe too late"}}""")
            .Expect(Expect.Status(404).Code(10062).Or("accepted", Expect.Status(204)));

        // Gesture C: a response that is not a message.
        scenario
            .Step("3.run", "gesture C: the operator runs the command a third time")
            .Human(
                $"In {room}, run {command} a third time. A small window opens: close it without sending it.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var c)
            .CaptureSecret("token", "interaction-token", out var tokenC);

        scenario
            .Step("3.a", "respond with a modal (type 9)")
            .Rest(HttpMethod.Post, $"/interactions/{c}/{tokenC}/callback", ProbeAuth.None)
            .Json(
                $$$"""{"type": 9, "data": {"custom_id": "probe-modal", "title": "Probe: close me", "components": [{"type": 1, "components": [{"type": 4, "custom_id": "text", "style": 1, "label": "Nothing to write", "required": false}]}]}}"""
            )
            .Expect(Expect.Status(204));

        scenario
            .Step("3.b", "GET @original after a modal response")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenC}/messages/@original", ProbeAuth.None)
            .Expect(Expect.Status(404).Code(10008).Or("there is an original response", Expect.Status(200)))
            .Observe("error message", "message");

        // Last, so that the other gestures count in the 15 minutes; nothing is asked of the user meanwhile.
        scenario
            .Step("4.a", "wait until the token of gesture A is older than 15 minutes")
            .Wait(TimeSpan.FromSeconds(930), "the interaction token expires after 15 minutes", since: tokenA);

        scenario
            .Step("4.b", "followup with the expired token")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenA}", ProbeAuth.None)
            .Json($$"""{"content": "probe after 15 minutes"}""")
            .Expect(
                Expect
                    .Status(401)
                    .Code(50027)
                    .Or("unknown webhook", Expect.Status(404).Code(10015))
                    .Or("still accepted", Expect.Status(200))
            )
            .Observe("error message", "message");
    }
}
