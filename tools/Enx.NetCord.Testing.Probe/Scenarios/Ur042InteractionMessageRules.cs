using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-042: <c>allowed_mentions</c> combining <c>parse</c> and a list of the same kind, and an attachment <c>title</c> of 1025
/// characters, on the callback of an interaction, on its followups and on <c>@original</c>. Expected, as the fake does it and as the
/// message routes do: 400 <c>50035</c> everywhere. Two gestures of one command.
/// </summary>
internal sealed class Ur042InteractionMessageRules : IProbeScenario
{
    private const string Exclusive = "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE";
    private const string TooLong = "BASE_TYPE_MAX_LENGTH";

    /// <inheritdoc />
    public string Id => "UR-042";

    /// <inheritdoc />
    public string Title => "Interaction messages: exclusive allowed_mentions and attachment title";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var unknown = scenario.Unknown;
        var room = scenario.TempTextChannel(g1, "ur042");
        var command = scenario.TempGuildCommand(g1, "ur042");

        scenario.Deviation("the point's /ping is a temporary command probe-ur042-… run in a temporary channel");
        scenario.Deviation("the users list holds the ID 1 (nobody) instead of a real ID: the combination is what is judged");
        scenario.Deviation(
            "one gesture per callback case, so that an accepted case does not spoil the other; 3.a to 3.d repeat both cases on a followup and on @original (the arbitration of the point) with the token of gesture B, after 2.b answered that interaction; 4.a and 4.b repeat them on a channel message, the reference of the point"
        );
        scenario.Costs(
            Cost.Note(
                "a partial rerun (--steps) takes 0.connect,1.run,1.a or 0.connect,2.run,2.a,2.b,3.a,3.b,3.c,3.d or 4.a,4.b: a token step without the gesture before it is inconclusive"
            )
        );

        var attachments = $$"""[{"id": 0, "filename": "a.txt", "title": "{{new string('t', 1025)}}"}]""";

        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);
        scenario.Step("0.connect", "connect: the interactions arrive on the Gateway").Connect(bot);

        scenario
            .Step("1.run", "gesture A: the operator runs the command")
            .Human(
                $"In {room}, run {command}. It may say the interaction failed: that is expected.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var a)
            .CaptureSecret("token", "interaction-token", out var tokenA);

        scenario
            .Step("1.a", "callback 4 with parse users and a list of users")
            .Rest(HttpMethod.Post, $"/interactions/{a}/{tokenA}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "x", "allowed_mentions": {"parse": ["users"], "users": [{{{unknown}}} ] } } }""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(400).Code(50035).FieldError("data.allowed_mentions", Exclusive).Or("accepted", Expect.Status(204)))
            .Observe("errors tree", "errors");

        scenario
            .Step("2.run", "gesture B: the operator runs the command again")
            .Human($"Run {command} again in {room}.", HumanCompletion.Command(command).In(room))
            .Capture("id", out var b)
            .CaptureSecret("token", "interaction-token", out var tokenB);

        scenario
            .Step("2.a", "callback 4, multipart, with an attachment title of 1025 characters")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral($$"""{"type": 4, "data": {"content": "x", "attachments": {{attachments}} } }"""))
            .Files(ProbeFile.Text("a.txt", "a"))
            .Expect(Expect.Status(400).Code(50035).FieldError("data.attachments.0.title", TooLong).Or("accepted", Expect.Status(204)))
            .Observe("errors tree", "errors");

        scenario
            .Step("2.b", "answer the interaction, so that its token routes can be used")
            .Rest(HttpMethod.Post, $"/interactions/{b}/{tokenB}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "x"}}""")
            .Expect(Expect.Status(204).Or("2.a was accepted: this is a second response", Expect.Status(400).Code(40060)));

        scenario
            .Step("3.a", "followup with parse users and a list of users")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenB}", ProbeAuth.None)
            .Json($$$"""{"content": "x", "allowed_mentions": {"parse": ["users"], "users": [{{{unknown}}} ] } }""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(400).Code(50035).FieldError("allowed_mentions", Exclusive).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("3.b", "followup, multipart, with an attachment title of 1025 characters")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{tokenB}", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral($$"""{"content": "x", "attachments": {{attachments}} }"""))
            .Files(ProbeFile.Text("a.txt", "a"))
            .Expect(Expect.Status(400).Code(50035).FieldError("attachments.0.title", TooLong).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("3.c", "edit @original with parse users and a list of users")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{tokenB}/messages/@original", ProbeAuth.None)
            .Json($$$"""{"content": "x", "allowed_mentions": {"parse": ["users"], "users": [{{{unknown}}} ] } }""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(400).Code(50035).FieldError("allowed_mentions", Exclusive).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("3.d", "edit @original, multipart, with an attachment title of 1025 characters")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{tokenB}/messages/@original", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral($$"""{"attachments": {{attachments}} }"""))
            .Files(ProbeFile.Text("a.txt", "a"))
            .Expect(Expect.Status(400).Code(50035).FieldError("attachments.0.title", TooLong).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("4.a", "channel message with parse users and a list of users (reference)")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json($$$"""{"content": "x", "allowed_mentions": {"parse": ["users"], "users": [{{{unknown}}} ] } }""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(400).Code(50035).FieldError("allowed_mentions", Exclusive).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("4.b", "channel message, multipart, with an attachment title of 1025 characters (reference)")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json(ProbeJson.FromLiteral($$"""{"content": "x", "attachments": {{attachments}} }"""))
            .Files(ProbeFile.Text("a.txt", "a"))
            .Expect(Expect.Status(400).Code(50035).FieldError("attachments.0.title", TooLong).Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");
    }
}
