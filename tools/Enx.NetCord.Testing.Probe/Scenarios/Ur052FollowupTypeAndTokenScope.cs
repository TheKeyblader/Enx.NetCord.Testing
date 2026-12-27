using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-052 and UR-053, which share the followups of two invocations of one command. UR-052 (steps 1): a followup of a slash command
/// is a message of type 20 without <c>message_reference</c>. UR-053 (steps 4 and 5): a valid token reaches only the messages of its
/// interaction, another message is 404 <c>10008</c> and is left as it was. Three gestures.
/// </summary>
internal sealed class Ur052FollowupTypeAndTokenScope : IProbeScenario
{
    private const string FollowupB = "ur053 followup b";
    private const string Ordinary = "probe: an ordinary message of the bot";

    /// <inheritdoc />
    public string Id => "UR-052";

    /// <inheritdoc />
    public string Title => "Followup message type, and token routes on other messages (with UR-053)";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var room = scenario.TempTextChannel(g1, "ur052", replaces: "CH1");
        var command = scenario.TempGuildCommand(g1, "ur052");
        var ordinary = scenario.TempMessage(room, Ordinary);

        scenario.Deviation(
            "this scenario also runs UR-053 (steps 4.0 to 5.e): its commands A and B are two invocations of one temporary command probe-ur052-…"
        );
        scenario.Deviation("UR-052: the followup is sent by a raw POST, not by NetCord's SendFollowupMessageAsync");
        scenario.Deviation(
            "UR-053: the user's message is only read (5.a); PATCH and DELETE are tried on an ordinary message of the bot, which the run created (ADR 0015 section 7.4)"
        );
        scenario.Costs(
            Cost.Note(
                "a partial rerun (--steps) takes 0.connect,1 for UR-052, or 0.connect,1.run,1.a,1.b,2,3.run,4,5 for UR-053; 4.0 must run before the refusals, which mean nothing if the token does not read its own followup"
            )
        );

        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        scenario.Step("0.connect", "connect: the interactions and the messages arrive on the Gateway").Connect(bot);

        scenario
            .Step("1.run", "gesture A: the operator runs the command (UR-052 and UR-053)")
            .Human(
                $"In {room}, run {command}. It may say the interaction failed: that is expected.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var a)
            .CaptureSecret("token", "interaction-token", out var tokenA);

        scenario
            .Step("1.a", "respond to A with a message")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "ur052 response a"}}""")
            .Expect(Expect.Status(204));

        scenario
            .Step("1.b", "UR-052: send a followup of A and read its type")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenA}", ProbeAuth.None)
            .Json($$"""{"content": "ur052 followup a"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(20))
                    .WithBody("message_reference", Json.Absent)
                    .Or("type 0, as fauxcord creates it", Expect.Status(200).WithBody("type", Json.Is(0)))
                    .Or("type 19, a reply", Expect.Status(200).WithBody("type", Json.Is(19)))
                    .Or(
                        "type 20 with a message_reference",
                        Expect.Status(200).WithBody("type", Json.Is(20)).WithBody("message_reference", Json.Present)
                    )
            )
            .Capture("id", out var followupA)
            .Observe("type", "type")
            .Observe("message_reference", "message_reference")
            .Observe("interaction_metadata", "interaction_metadata");

        scenario
            .Step("1.c", "UR-052: read the followup from the channel")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{followupA}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(20))
                    .WithBody("message_reference", Json.Absent)
                    .Or("type 0, as fauxcord creates it", Expect.Status(200).WithBody("type", Json.Is(0)))
                    .Or("type 19, a reply", Expect.Status(200).WithBody("type", Json.Is(19)))
                    .Or(
                        "type 20 with a message_reference",
                        Expect.Status(200).WithBody("type", Json.Is(20)).WithBody("message_reference", Json.Present)
                    )
            )
            .Observe("type", "type")
            .Observe("interaction_metadata", "interaction_metadata");

        scenario
            .Step("2.run", "gesture B: the operator runs the command again (UR-053)")
            .Human($"Run {command} again in {room}.", HumanCompletion.Command(command).In(room))
            .Capture("id", out var b)
            .CaptureSecret("token", "interaction-token", out var tokenB);

        scenario
            .Step("2.a", "respond to B with a message")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "ur053 response b"}}""")
            .Expect(Expect.Status(204));

        scenario
            .Step("2.b", "send a followup of B")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenB}", ProbeAuth.None)
            .Json($$"""{"content": "ur053 followup b"}""")
            .Expect(Expect.Status(200))
            .Capture("id", out var followupB);

        scenario
            .Step("3.run", "gesture C: the operator posts a message (UR-053)")
            .Human(
                $"In {room}, send a message of your own, for instance: probe",
                HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE").Where("type", Json.Is(0))).In(room)
            )
            .Capture("id", out var userMessage);

        scenario
            .Step("4.0", "control: the token of A reads its own followup")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenA}/messages/{followupA}", ProbeAuth.None)
            .Expect(Expect.Status(200))
            .Precondition();

        scenario
            .Step("4.a", "read the followup of B with the token of A")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenA}/messages/{followupB}", ProbeAuth.None)
            .Expect(Expect.Status(404).Code(10008).Or("another interaction's followup is readable", Expect.Status(200)));

        scenario
            .Step("4.b", "edit the followup of B with the token of A")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{tokenA}/messages/{followupB}", ProbeAuth.None)
            .Json($$"""{"content": "x"}""")
            .Expect(Expect.Status(404).Code(10008).Or("another interaction's followup is editable", Expect.Status(200)));

        scenario
            .Step("4.c", "delete the followup of B with the token of A")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{tokenA}/messages/{followupB}", ProbeAuth.None)
            .Expect(Expect.Status(404).Code(10008).Or("another interaction's followup is deletable", Expect.Status(204)));

        scenario
            .Step("4.d", "the followup of B is as it was")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{followupB}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("content", Json.Is(FollowupB))
                    .Or("it was edited", Expect.Status(200).WithBody("content", Json.Is("x")))
                    .Or("it was deleted", Expect.Status(404).Code(10008))
            );

        scenario
            .Step("5.a", "read the message of the user with the token of A")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenA}/messages/{userMessage}", ProbeAuth.None)
            .Expect(Expect.Status(404).Code(10008).Or("a message of the channel is readable", Expect.Status(200)));

        scenario
            .Step("5.b", "read an ordinary message of the bot with the token of A")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{tokenA}/messages/{ordinary}", ProbeAuth.None)
            .Expect(Expect.Status(404).Code(10008).Or("a message of the bot is readable", Expect.Status(200)));

        scenario
            .Step("5.c", "edit that message of the bot with the token of A")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{tokenA}/messages/{ordinary}", ProbeAuth.None)
            .Json($$"""{"content": "x"}""")
            .Expect(Expect.Status(404).Code(10008).Or("a message of the bot is editable", Expect.Status(200)));

        scenario
            .Step("5.d", "delete that message of the bot with the token of A")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{tokenA}/messages/{ordinary}", ProbeAuth.None)
            .Expect(Expect.Status(404).Code(10008).Or("a message of the bot is deletable", Expect.Status(204)));

        scenario
            .Step("5.e", "the message of the bot is as it was")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{ordinary}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("content", Json.Is(Ordinary))
                    .Or("it was edited", Expect.Status(200).WithBody("content", Json.Is("x")))
                    .Or("it was deleted", Expect.Status(404).Code(10008))
            );
    }
}
