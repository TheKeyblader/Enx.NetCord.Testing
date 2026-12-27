using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using NetCord;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-041: the initial response of an interaction. Expected, as the fake does it: an unknown interaction or a foreign token, or a
/// response after 3 s, is 404 <c>10062</c>, a second response 400 <c>40060</c>; a type the interaction does not allow is 400
/// <c>50035</c> on <c>type</c>; <c>with_response</c> gives no <c>resource</c> for a type 5; the flags of a type 5 other than
/// <c>EPHEMERAL</c> are ignored; a response 4 after the channel is deleted is 404 <c>10003</c>; the limits follow the spec (a choice of
/// 101 characters and a modal of 6 components are accepted), not the docs (100 and 5). Five gestures of one command.
/// </summary>
internal sealed class Ur041InteractionCallback : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-041";

    /// <inheritdoc />
    public string Title => "Initial interaction response: codes, limits, with_response";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var unknown = scenario.Unknown;
        var room = scenario.TempTextChannel(g1, "ur041");
        var command = scenario.TempGuildCommand(
            g1,
            "ur041",
            """[{"type":3,"name":"text","description":"Leave it empty unless asked","required":false,"autocomplete":true}]"""
        );

        scenario.Deviation("the point's /ping is a temporary command probe-… with one optional autocompleted option");
        scenario.Deviation(
            "1: the second response is sent after the deferred one of step 3.a, so that one gesture proves both; 1.a and 1.b are an unknown ID and an altered token; 1.f is the foreign token, that of gesture C (deferred, still valid) sent on the autocomplete of gesture D"
        );
        scenario.Deviation(
            "3 and 4 are one request, written by NetCord (DeferredMessage with SUPPRESS_NOTIFICATIONS, withResponse: true): a NetCord that cannot read the answer leaves a netcord.log entry"
        );
        scenario.Deviation("6: the autocomplete choice has a value of 101 characters; the modal has 6 action rows of one text input");
        scenario.Deviation("5 runs last, because it deletes the temporary channel the other gestures are made in");
        scenario.Costs(
            Cost.Note(
                "5.a deletes the temporary channel of this run, never one of yours; a partial rerun (--steps) takes 0.connect and whole gesture groups (0.connect,1.run,1.a,1.b,1.c,1.d or 0.connect,2,6.a or 0.connect,3,1.e,4 or 0.connect,3,1.f,6.run,6.b or 0.connect,5): a step run without those before it is inconclusive or answers another question"
            )
        );

        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);
        scenario.Step("0.connect", "connect: the interactions arrive on the Gateway").Connect(bot);

        // Gesture A: unknown, foreign and late.
        scenario
            .Step("1.run", "gesture A: the operator runs the command")
            .Human(
                $"In Discord, open {room} and run {command}, leaving its option empty. It will fail on screen: that is expected.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var a)
            .CaptureSecret("token", "interaction-token", out var tokenA);

        scenario
            .Step("1.a", "respond to an unknown interaction ID and token")
            .Rest(HttpMethod.Post, $"/interactions/{unknown}/{tokenA.Altered()}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "x"}}""")
            .Expect(Expect.Status(404).Code(10062).Or("invalid webhook token", Expect.Status(401).Code(50027)));

        scenario
            .Step("1.b", "respond to the real interaction with an altered token")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA.Altered()}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "x"}}""")
            .Expect(Expect.Status(404).Code(10062).Or("invalid webhook token", Expect.Status(401).Code(50027)));

        scenario.Step("1.c", "wait past the 3 s").Wait(TimeSpan.FromSeconds(3.5), "past the 3 s of the initial response", since: tokenA);

        scenario
            .Step("1.d", "respond after more than 3 s")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "x"}}""")
            .Expect(Expect.Status(404).Code(10062).Or("accepted", Expect.Status(204)));

        // Gesture B: the types a slash command does not allow, then the modal limit.
        scenario
            .Step("2.run", "gesture B: the operator runs the command again")
            .Human($"Run {command} again, option empty. If a window opens, just close it.", HumanCompletion.Command(command).In(room))
            .Capture("id", out var b)
            .CaptureSecret("token", "interaction-token", out var tokenB);

        scenario
            .Step("2.a", "callback type 7 on a slash command")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 7, "data": {"content": "x"}}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (4, 5, 9, 12).")
                    .Or("accepted", Expect.Status(204))
            )
            .Observe("errors", "errors");

        scenario
            .Step("2.b", "callback type 1 on a slash command")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json($$"""{"type": 1}""")
            .Expect(Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES").Or("accepted", Expect.Status(204)))
            .Observe("errors", "errors");

        scenario
            .Step("6.a", "respond with a modal of 6 components")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral(Modal(6)))
            .Expect(Expect.Status(204).Or("5 components at the most, as the docs say", Expect.Status(400).Code(50035)))
            .Observe("errors", "errors");

        // Gesture C: the deferred response written by NetCord.
        scenario
            .Step("3.run", "gesture C: the operator runs the command a third time")
            .Human(
                $"Close the window if there is one, then run {command} a third time, option empty. It will say it is thinking: leave it.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var c)
            .CaptureSecret("token", "interaction-token", out var tokenC);

        scenario
            .Step("3.a", "NetCord defers with SUPPRESS_NOTIFICATIONS and with_response")
            .NetCord(
                NetCordCall.InteractionResponse(c, tokenC, NetCordCallback.Deferred(MessageFlags.SuppressNotifications), withResponse: true)
            )
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("resource", Json.Absent)
                    .Or("resource present for a type 5", Expect.Status(200).WithBody("resource", Json.Present))
                    .Or("the flag is refused", Expect.Status(400).Code(50035))
            )
            .Observe("response body", "$");

        scenario
            .Step("1.e", "second initial response")
            .Rest(HttpMethod.Post, $"/interactions/{c}/{tokenC}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "x"}}""")
            .Expect(Expect.Status(400).Code(40060).Or("the deferral was refused, so this is the first response", Expect.Status(204)));

        scenario
            .Step("4.a", "read the flags of the deferred message")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenC}/messages/@original", ProbeAuth.None)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("flags", Json.Is(128))
                    .Or("SUPPRESS_NOTIFICATIONS is kept", Expect.Status(200).WithBody("flags", Json.Is(4224)))
            )
            .Observe("flags", "flags");

        // Gesture D: the choice limit of an autocomplete.
        scenario
            .Step("6.run", "gesture D: the operator fills the option of the command")
            .Human(
                $"In {room}, type {command}, choose its option 'text' and type the letter a. Do not send the command: clear the box once suggestions (or an error) show.",
                HumanCompletion.Autocomplete(command).In(room)
            )
            .Capture("id", out var d)
            .CaptureSecret("token", "interaction-token", out var tokenD);

        // tokenC was deferred, so it is still valid: a refusal here is about a foreign token, not a dead one. Sent first, it leaves
        // interaction D to 6.b, whose answer shows it was still live.
        scenario
            .Step("1.f", "respond to a live interaction with the valid token of another interaction")
            .Rest(HttpMethod.Post, $"/interactions/{d}/{tokenC}/callback", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral(Choices(1)))
            .Expect(Expect.Status(404).Code(10062).Or("invalid webhook token", Expect.Status(401).Code(50027)));

        scenario
            .Step("6.b", "an autocomplete choice whose value has 101 characters")
            .Rest(HttpMethod.Post, $"/interactions/{d}/{tokenD}/callback", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral(Choices(101)))
            .Expect(Expect.Status(204).Or("100 characters at the most, as the docs say", Expect.Status(400).Code(50035)))
            .Observe("errors", "errors");

        // Gesture E: the channel disappears while the interaction waits.
        scenario
            .Step("5.run", "gesture E: the operator runs the command, whose channel is then deleted")
            .Human(
                $"In {room}, run {command} one last time, option empty. The channel will disappear.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var e)
            .CaptureSecret("token", "interaction-token", out var tokenE);

        scenario
            .Step("5.a", "delete the temporary channel while the interaction waits")
            .Rest(HttpMethod.Delete, $"/channels/{room}")
            .Expect(Expect.Status(200));

        scenario
            .Step("5.b", "respond after the channel is gone")
            .Rest(HttpMethod.Post, $"/interactions/{e}/{tokenE}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "x"}}""")
            .Expect(
                Expect.Status(404).Code(10003).Or("unknown interaction", Expect.Status(404).Code(10062)).Or("accepted", Expect.Status(204))
            )
            .Observe("error message", "message");
    }

    private static string Modal(int rows)
    {
        var components = new JsonArray();
        for (var i = 1; i <= rows; i++)
        {
            var input = new JsonObject
            {
                ["type"] = 4,
                ["custom_id"] = "text" + i,
                ["style"] = 1,
                ["label"] = "Nothing " + i,
                ["required"] = false,
            };
            components.Add((JsonNode)new JsonObject { ["type"] = 1, ["components"] = new JsonArray(input) });
        }

        var data = new JsonObject
        {
            ["custom_id"] = "probe-modal",
            ["title"] = "Probe: close me",
            ["components"] = components,
        };
        return new JsonObject { ["type"] = 9, ["data"] = data }.ToJsonString();
    }

    private static string Choices(int length)
    {
        var choice = new JsonObject { ["name"] = "probe", ["value"] = new string('a', length) };
        return new JsonObject
        {
            ["type"] = 8,
            ["data"] = new JsonObject { ["choices"] = new JsonArray(choice) },
        }.ToJsonString();
    }
}
