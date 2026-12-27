using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-014: reactions, the codes and the rules of the emoji. The expectation of a step is the point's hypotheses (M1-REST-04),
/// which the fake follows, with the order of the checks of amendment 05C of ADR 0005: the channel (E1), then the form of the
/// emoji (E3), then the message, and a malformed message ID under an unknown channel is a <c>10003</c> (E7). The routes of
/// reactions have no route scope yet (PAR-ERR-03D), so the fake still validates the path first: for steps 7 and 8.b the
/// expectation is the target of the amendment and the named alternative "(current fake, before PAR-ERR-03C)" is what the fake
/// answers today. What the point says Discord might answer instead is another named alternative.
/// </summary>
internal sealed class Ur014Reactions : IProbeScenario
{
    private const string ThumbsUp = "\U0001F44D";
    private const string Fire = "\U0001F525";
    private const string Heart = "❤";
    private const string HeartWithSelector = "❤️";
    private const string EAcute = "é";

    // Twenty-one distinct unicode emoji: the twenty the limit allows, then one more. The thumbs up of steps 1 and 5 is the ninth.
    private static readonly string[] Emojis =
    [
        "\U0001F600",
        "\U0001F602",
        "\U0001F60D",
        "\U0001F60E",
        "\U0001F62D",
        "\U0001F621",
        "\U0001F914",
        "\U0001F64F",
        ThumbsUp,
        "\U0001F44E",
        "\U0001F44F",
        "\U0001F389",
        Fire,
        "\U0001F4AF",
        "✅",
        "❌",
        "⭐",
        "\U0001F680",
        "\U0001F308",
        "\U0001F355",
        "\U0001F3B5",
    ];

    /// <inheritdoc />
    public string Id => "UR-014";

    /// <inheritdoc />
    public string Title => "Reactions: codes and the rules of the emoji";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var unknown = scenario.Unknown;

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1.
        var channel = scenario.TempTextChannel(g1, "ur014", replaces: "CH1");

        scenario.Deviation(
            "steps 0.a to 0.c send three messages of the bot in $CH1: $M for steps 1 to 3 and 6.a, a second one for the 21 emoji of step 4 (so that the reaction of step 3 does not count in the limit), a third one for steps 6.b to 6.d"
        );
        scenario.Deviation("1.b: the user of the reaction is $Operator, who did not react");
        scenario.Deviation("3: the emoji that does not exist is wave:1 (the snowflake 1), not wave:1234");
        scenario.Deviation(
            "4: the 21 emoji are unicode emoji chosen by the scenario (steps 4.a to 4.u), then 4.v puts the first one again"
        );
        scenario.Deviation(
            "a partial rerun (--steps) must include 0, which sends the messages: --steps 0,3 and not --steps 3, or the steps that use them are inconclusive"
        );
        scenario.Deviation(
            "6: the e acute goes on $M; the heart and the heart with its variation selector go on the third message, which the final GET reads alone"
        );

        // Step 0: the messages of the bot.
        scenario
            .Step("0.a", "send the message $M in $CH1")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe message M"}""")
            .Capture("id", out var message)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("0.b", "send the message that takes the 21 emoji")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe message for the limit"}""")
            .Capture("id", out var crowded)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("0.c", "send the message that takes the two hearts")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe message for the hearts"}""")
            .Capture("id", out var hearts)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        // Step 1: remove a reaction that is not there.
        scenario
            .Step("1.a", "remove the reaction of the bot when it did not react")
            .Rest(HttpMethod.Delete, Reaction(channel, message, ThumbsUp, "/@me"))
            .Expect(Expect.Status(404).Code(10014).Or("fauxcord: 204", Expect.Status(204)));

        scenario
            .Step("1.b", "remove the reaction of a user who did not react")
            .Rest(
                HttpMethod.Delete,
                ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", Encode(ThumbsUp), "/", operatorUser)
            )
            .Expect(Expect.Status(404).Code(10014).Or("fauxcord: 204", Expect.Status(204)));

        scenario
            .Step("1.c", "remove every reaction of an emoji nobody used")
            .Rest(HttpMethod.Delete, Reaction(channel, message, ThumbsUp, string.Empty))
            .Expect(Expect.Status(404).Code(10014).Or("fauxcord: 204", Expect.Status(204)));

        scenario
            .Step("1.d", "remove every reaction of a message that has none")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/{message}/reactions")
            .Expect(Expect.Status(204));

        // Step 2: the users of an emoji nobody used.
        scenario
            .Step("2", "list the users of an emoji nobody used")
            .Rest(HttpMethod.Get, Reaction(channel, message, Fire, string.Empty))
            .Expect(Expect.Status(200).WithBody("[0]", Json.Absent))
            .Observe("users", "$");

        // Step 3: a custom emoji that exists nowhere.
        scenario
            .Step("3", "react with a custom emoji that does not exist (wave:1)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/{message}/reactions/wave:{unknown}/@me")
            .Expect(Expect.Status(204).Or("unknown emoji", Expect.Status(404).Code(10014)));

        // Step 4: the limit of twenty distinct emoji on one message, then the first one again.
        for (var i = 0; i < Emojis.Length; i++)
        {
            var number = "4." + (char)('a' + i);
            var step = scenario
                .Step(number, i < 20 ? $"react with the distinct emoji number {i + 1}" : "react with the 21st distinct emoji")
                .Rest(HttpMethod.Put, Reaction(channel, crowded, Emojis[i], "/@me"));
            if (i < 20)
            {
                step.Expect(Expect.Status(204));
            }
            else
            {
                step.Expect(Expect.Status(400).Code(30010)).Observe("error message", "message");
            }
        }

        scenario
            .Step("4.v", "react again with the first emoji, which is already there")
            .Rest(HttpMethod.Put, Reaction(channel, crowded, Emojis[0], "/@me"))
            .Expect(Expect.Status(204));

        // Step 5: a reaction type outside {0, 1}.
        scenario
            .Step("5", "list the users of an emoji with the type 2")
            .Rest(HttpMethod.Get, Reaction(channel, crowded, ThumbsUp, string.Empty))
            .Query("type", "2")
            .Expect(Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES"))
            .Observe("errors tree", "errors");

        // Step 6: what counts as a unicode emoji.
        scenario
            .Step("6.a", "react with an e acute")
            .Rest(HttpMethod.Put, Reaction(channel, message, EAcute, "/@me"))
            .Expect(Expect.Status(204).Or("not an emoji", Expect.Status(404).Code(10014)));

        scenario
            .Step("6.b", "react with the heart")
            .Rest(HttpMethod.Put, Reaction(channel, hearts, Heart, "/@me"))
            .Expect(Expect.Status(204).Or("the form without the variation selector is refused", Expect.Status(404).Code(10014)));

        scenario
            .Step("6.c", "react with the heart and its variation selector")
            .Rest(HttpMethod.Put, Reaction(channel, hearts, HeartWithSelector, "/@me"))
            .Expect(Expect.Status(204).Or("the form with the variation selector is refused", Expect.Status(404).Code(10014)));

        scenario
            .Step("6.d", "read the message of the hearts: one reaction or two")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{hearts}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("reactions[0]", Json.Present)
                    .WithBody("reactions[1]", Json.Present)
                    .WithBody("reactions[2]", Json.Absent)
                    .Or(
                        "one reaction: the variation selector is ignored",
                        Expect.Status(200).WithBody("reactions[0]", Json.Present).WithBody("reactions[1]", Json.Absent)
                    )
            )
            .Observe("reactions", "reactions");

        // Step 7: the channel does not exist and the emoji is malformed (E1).
        scenario
            .Step("7", "react in a channel that does not exist, with a malformed emoji")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", unknown, "/messages/", message, "/reactions/x/@me"))
            .Expect(
                Expect
                    .Status(404)
                    .Code(10003)
                    .Or(CurrentFake("emoji checked first"), Expect.Status(404).Code(10014))
                    .Or("emoji checked first, status 400 (the point words it so)", Expect.Status(400).Code(10014))
            );

        // Step 8 (M1-ADR-05C): the order of the emoji, the message and the channel.
        scenario
            .Step("8.a", "react with a malformed emoji to a message that does not exist")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", channel, "/messages/", unknown, "/reactions/x/@me"))
            .Expect(
                Expect
                    .Status(404)
                    .Code(10014)
                    .Or("message looked up first", Expect.Status(404).Code(10008))
                    .Or("status 400 (the point words it so)", Expect.Status(400).Code(10014))
            );

        scenario
            .Step("8.b", "react in a channel that does not exist, with a message ID that is not a number")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", unknown, "/messages/abc/reactions/", Encode(ThumbsUp), "/@me"))
            .Expect(Expect.Status(404).Code(10003).Or(CurrentFake("form of the path first"), Expect.Status(400).Code(50035)));
    }

    // The percent-encoding of the UTF-8 bytes of a unicode emoji, as the route takes it.
    private static string Encode(string emoji) => Uri.EscapeDataString(emoji);

    // …/channels/{channel}/messages/{message}/reactions/{emoji}{tail}
    private static ProbeRoute Reaction(Ref channel, Ref message, string emoji, string tail) =>
        ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", Encode(emoji), tail);
}
