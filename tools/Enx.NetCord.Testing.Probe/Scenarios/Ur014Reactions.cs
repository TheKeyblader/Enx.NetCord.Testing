using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-014: reactions, the codes and the rules of the emoji, completed by what its first run left open (step 9), by UR-140
/// (step 10) and by UR-160 (step 11). The expectation of a step is what the fake does, which follows the observations of
/// 2026-12-06 and 2026-12-27 (the channel, then the message, then the form of the emoji; the form of an ID of the path before
/// them); the answer the fake gave before is a named alternative, as is what a point says Discord might answer. Only 9.l (the
/// emoji of another guild) has never been observed.
/// </summary>
internal sealed class Ur014Reactions : IProbeScenario
{
    private const string ThumbsUp = "\U0001F44D";
    private const string Fire = "\U0001F525";
    private const string Heart = "❤";
    private const string HeartWithSelector = "❤️";
    private const string EAcute = "é";
    private const string Japan = "日本";
    private const string Information = "ℹ";
    private const string InformationWithSelector = "ℹ️";
    private const string Euro = "€";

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
        var g5 = scenario.OptionalGuild("G5");
        var operatorUser = scenario.User("Operator");
        var unknown = scenario.Unknown;

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1.
        var channel = scenario.TempTextChannel(g1, "ur014", replaces: "CH1");

        scenario.Deviation(
            "steps 0.a to 0.c send three messages of the bot in $CH1: $M for steps 1 to 3, 6.a, 9 and 10, a second one for the 21 emoji of step 4 (so that the reaction of step 3 does not count in the limit), a third one for steps 6.b to 6.d"
        );
        scenario.Deviation("1.b: the user of the reaction is $Operator, who did not react");
        scenario.Deviation("3: the emoji that does not exist is wave:1 (the snowflake 1), not wave:1234");
        scenario.Deviation(
            "4: the 21 emoji are unicode emoji chosen by the scenario (steps 4.a to 4.u), then 4.v puts the first one again"
        );
        scenario.Deviation(
            "a partial rerun (--steps) must include 0, which sends the messages: --steps 0,9 and not --steps 9, or the steps that use them are inconclusive (9.e to 9.h and 11 need nothing from step 0)"
        );
        scenario.Deviation(
            "6: the e acute goes on $M; the heart and the heart with its variation selector go on the third message, which the final GET reads alone"
        );
        scenario.Deviation("9.j and 10.e: the emoji or the user written 1 is the snowflake 1 the tool calls unknown (the same bytes)");
        scenario.Deviation(
            "9.l: the emoji is the first one $G5 lists (optional key: a second guild of the bot, not $G2), and the bot is a member of that guild: it says nothing of a guild without the bot. A mismatch with 400 10014 or 403 50013 means reading \"first emoji of $G5\" first (available false, roles restricted) and the Use External Emojis permission of the bot in $CH1"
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
        var formerRemoval = FormerFake("unknown emoji", "PAR-ERR-05A");

        scenario
            .Step("1.a", "remove the reaction of the bot when it did not react")
            .Rest(HttpMethod.Delete, Reaction(channel, message, ThumbsUp, "/@me"))
            .Expect(Expect.Status(204).Or(formerRemoval, Expect.Status(404).Code(10014)));

        scenario
            .Step("1.b", "remove the reaction of a user who did not react")
            .Rest(
                HttpMethod.Delete,
                ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", Encode(ThumbsUp), "/", operatorUser)
            )
            .Expect(Expect.Status(204).Or(formerRemoval, Expect.Status(404).Code(10014)));

        scenario
            .Step("1.c", "remove every reaction of an emoji nobody used")
            .Rest(HttpMethod.Delete, Reaction(channel, message, ThumbsUp, string.Empty))
            .Expect(Expect.Status(204).Or(formerRemoval, Expect.Status(404).Code(10014)));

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
            .Expect(Expect.Status(400).Code(10014).Or(FormerFake("accepted", "PAR-ERR-05A"), Expect.Status(204)));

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
                step.Expect(Expect.Status(403).Code(30010).Or(FormerFake("status 400", "PAR-ERR-05A"), Expect.Status(400).Code(30010)))
                    .Observe("error message", "message");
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
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 1).")
                    .FieldError("type", "NUMBER_TYPE_MAX", "int32 value should be less than or equal to 1.")
                    .Or(
                        FormerFake("the choices alone", "PAR-ERR-05A"),
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES")
                    )
            )
            .Observe("errors tree", "errors");

        // Step 6: what counts as a unicode emoji.
        scenario
            .Step("6.a", "react with an e acute")
            .Rest(HttpMethod.Put, Reaction(channel, message, EAcute, "/@me"))
            .Expect(Expect.Status(400).Code(10014).Or(FormerFake("accepted", "PAR-ERR-05A"), Expect.Status(204)));

        scenario
            .Step("6.b", "react with the heart")
            .Rest(HttpMethod.Put, Reaction(channel, hearts, Heart, "/@me"))
            .Expect(Expect.Status(204).Or("the form without the variation selector is refused", Expect.Status(400).Code(10014)));

        scenario
            .Step("6.c", "react with the heart and its variation selector")
            .Rest(HttpMethod.Put, Reaction(channel, hearts, HeartWithSelector, "/@me"))
            .Expect(Expect.Status(204).Or("the form with the variation selector is refused", Expect.Status(400).Code(10014)));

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
                    .Or(FormerFake("emoji checked first", "PAR-ERR-03C"), Expect.Status(404).Code(10014))
                    .Or("emoji checked first, status 400 (the point words it so)", Expect.Status(400).Code(10014))
            );

        // Step 8 (M1-ADR-05C): the order of the emoji, the message and the channel.
        scenario
            .Step("8.a", "react with a malformed emoji to a message that does not exist")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", channel, "/messages/", unknown, "/reactions/x/@me"))
            .Expect(
                Expect
                    .Status(404)
                    .Code(10008)
                    .Or(FormerFake("emoji checked first", "PAR-ERR-03C"), Expect.Status(404).Code(10014))
                    .Or("emoji checked first, status 400 (the point words it so)", Expect.Status(400).Code(10014))
            );

        scenario
            .Step("8.b", "react in a channel that does not exist, with a message ID that is not a number")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", unknown, "/messages/abc/reactions/", Encode(ThumbsUp), "/@me"))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("message_id", "NUMBER_TYPE_COERCE", "Value \"abc\" is not snowflake.")
                    .Or("channel looked up first", Expect.Status(404).Code(10003))
            )
            .Observe("errors tree", "errors");

        // Step 9: what the first run left open (UR-072: status and order of 10014 outside the PUT; UR-071: the letters).
        scenario
            .Step("9.a", "list the users of a malformed emoji")
            .Rest(HttpMethod.Get, Reaction(channel, message, "x", string.Empty))
            .Expect(Malformed(Expect.Status(200).WithBody("[0]", Json.Absent), "an empty list"))
            .Observe("error message", "message");

        scenario
            .Step("9.b", "remove the reaction of the bot with a malformed emoji")
            .Rest(HttpMethod.Delete, Reaction(channel, message, "x", "/@me"))
            .Expect(Malformed(Expect.Status(204), "accepted"))
            .Observe("error message", "message");

        scenario
            .Step("9.c", "remove the reaction of a user with a malformed emoji")
            .Rest(HttpMethod.Delete, ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/x/", operatorUser))
            .Expect(Malformed(Expect.Status(204), "accepted"))
            .Observe("error message", "message");

        scenario
            .Step("9.d", "remove every reaction of a malformed emoji")
            .Rest(HttpMethod.Delete, Reaction(channel, message, "x", string.Empty))
            .Expect(Malformed(Expect.Status(204), "accepted"))
            .Observe("error message", "message");

        scenario
            .Step("9.e", "list the users of a malformed emoji on a message that does not exist")
            .Rest(HttpMethod.Get, ProbeRoute.From("/channels/", channel, "/messages/", unknown, "/reactions/x"))
            .Expect(UnknownMessageFirst());

        scenario
            .Step("9.f", "remove the reaction of the bot with a malformed emoji on a message that does not exist")
            .Rest(HttpMethod.Delete, ProbeRoute.From("/channels/", channel, "/messages/", unknown, "/reactions/x/@me"))
            .Expect(UnknownMessageFirst());

        scenario
            .Step("9.g", "remove the reaction of a user with a malformed emoji on a message that does not exist")
            .Rest(HttpMethod.Delete, ProbeRoute.From("/channels/", channel, "/messages/", unknown, "/reactions/x/", operatorUser))
            .Expect(UnknownMessageFirst());

        scenario
            .Step("9.h", "remove every reaction of a malformed emoji on a message that does not exist")
            .Rest(HttpMethod.Delete, ProbeRoute.From("/channels/", channel, "/messages/", unknown, "/reactions/x"))
            .Expect(UnknownMessageFirst());

        scenario
            .Step("9.i", "react with two Japanese characters")
            .Rest(HttpMethod.Put, Reaction(channel, message, Japan, "/@me"))
            .Expect(Expect.Status(400).Code(10014).Or("accepted", Expect.Status(204)));

        scenario
            .Step("9.j", "react with the digit 1 alone")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", unknown, "/@me"))
            .Expect(Expect.Status(400).Code(10014).Or("accepted", Expect.Status(204)));

        scenario
            .Step("9.k", "react with the letter a alone")
            .Rest(HttpMethod.Put, Reaction(channel, message, "a", "/@me"))
            .Expect(Expect.Status(400).Code(10014).Or("accepted", Expect.Status(204)));

        // 9.l: the emoji is read in $G5, the optional second guild of the bot; without the key, both steps are inconclusive.
        scenario
            .Step("9.l0", "read the custom emojis of $G5, to take the first one")
            .Rest(HttpMethod.Get, $"/guilds/{g5}/emojis")
            .Capture("[0].id", out var foreignEmoji)
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Present))
            .Observe("first emoji of $G5", "[0]");

        scenario
            .Step("9.l", "react with an existing custom emoji of another guild")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/x:", foreignEmoji, "/@me"))
            .Expect(
                Expect
                    .Status(204)
                    .Or("unknown emoji", Expect.Status(400).Code(10014))
                    .Or("missing permission to use an external emoji", Expect.Status(403).Code(50013))
            );

        scenario
            .Step("9.m", "list the users of an emoji with the type -1")
            .Rest(HttpMethod.Get, Reaction(channel, crowded, ThumbsUp, string.Empty))
            .Query("type", "-1")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", "Value \"-1\" is not a valid enum value.")
                    .WithBody("errors.type._errors[1]", Json.Absent)
                    .Or(
                        FormerFake("the choices and the bound", "PAR-ERR-05B"),
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES").FieldError("type", "NUMBER_TYPE_MIN")
                    )
                    .Or("the choices alone", Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        // Step 10 (UR-140): the only letter that is an emoji, a symbol that is not one, an unknown user, super reactions.
        scenario
            .Step("10.a", "UR-140 (1): react with the information sign and its variation selector")
            .Rest(HttpMethod.Put, Reaction(channel, message, InformationWithSelector, "/@me"))
            .Expect(Expect.Status(204).Or("refused as a letter", Expect.Status(400).Code(10014)));

        scenario
            .Step("10.b", "UR-140 (1): react with the information sign alone")
            .Rest(HttpMethod.Put, Reaction(channel, message, Information, "/@me"))
            .Expect(Expect.Status(204).Or("refused without the variation selector", Expect.Status(400).Code(10014)));

        scenario
            .Step("10.c", "UR-140 (2): react with the euro sign, a symbol that is no emoji")
            .Rest(HttpMethod.Put, Reaction(channel, message, Euro, "/@me"))
            .Expect(Expect.Status(400).Code(10014).Or(FormerFake("accepted", "PAR-ERR-05B"), Expect.Status(204)));

        scenario
            .Step("10.d", "UR-140 (3): react with the thumbs up")
            .Rest(HttpMethod.Put, Reaction(channel, message, ThumbsUp, "/@me"))
            .Expect(Expect.Status(204));

        scenario
            .Step("10.e", "UR-140 (3): remove the thumbs up of a user who does not exist")
            .Rest(
                HttpMethod.Delete,
                ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", Encode(ThumbsUp), "/", unknown)
            )
            .Expect(Expect.Status(204).Or("unknown user", Expect.Status(404).Code(10013)));

        scenario
            .Step("10.f", "UR-140 (4): a 21st emoji on a message whose 20 emoji include a super reaction")
            .NotAutomated("needs a Nitro account that puts a super reaction by hand: no bot can add one (the point marks it optional)");

        // Step 11 (UR-160): several errors of the path and of the query in one request.
        scenario
            .Step("11.a", "UR-160: a message ID and a limit that are not numbers")
            .Rest(HttpMethod.Get, MalformedIdRoute(channel))
            .Query("limit", "abc")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("message_id", "NUMBER_TYPE_COERCE")
                    .WithBody("errors.limit", Json.Absent)
                    .Or(
                        FormerFake("the path and the query are both reported", "PAR-ERR-03J"),
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("message_id", "NUMBER_TYPE_COERCE")
                            .FieldError("limit", "NUMBER_TYPE_COERCE")
                    )
                    .Or("the query alone", Expect.Status(400).Code(50035).FieldError("limit", "NUMBER_TYPE_COERCE"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("11.b", "UR-160: the same message ID with a limit of 0, a bound and not a conversion")
            .Rest(HttpMethod.Get, MalformedIdRoute(channel))
            .Query("limit", "0")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("message_id", "NUMBER_TYPE_COERCE")
                    .WithBody("errors.limit", Json.Absent)
                    .Or(
                        FormerFake("the conversion and the bound are both reported", "PAR-ERR-03J"),
                        Expect.Status(400).Code(50035).FieldError("message_id", "NUMBER_TYPE_COERCE").FieldErrorPresent("limit")
                    )
                    .Or("the query alone", Expect.Status(400).Code(50035).FieldErrorPresent("limit"))
            )
            .Observe("errors tree", "errors");
    }

    // A malformed emoji on the GET and the DELETEs: 400, as on the PUT (observed on 2026-12-27, UR-072).
    private static RestExpectation Malformed(RestExpectation success, string successLabel) =>
        Expect
            .Status(400)
            .Code(10014)
            .Or(FormerFake("status 404", "PAR-ERR-05B"), Expect.Status(404).Code(10014))
            .Or(successLabel, success);

    // The message is looked up before the form of the emoji (observed on the PUT, extrapolated to the GET and the DELETEs).
    private static RestExpectation UnknownMessageFirst() =>
        Expect
            .Status(404)
            .Code(10008)
            .Or("emoji checked first", Expect.Status(404).Code(10014))
            .Or("emoji checked first, status 400 as on the PUT", Expect.Status(400).Code(10014));

    // …/channels/{channel}/messages/abc/reactions/👍
    private static ProbeRoute MalformedIdRoute(Ref channel) =>
        ProbeRoute.From("/channels/", channel, "/messages/abc/reactions/", Encode(ThumbsUp));

    // The percent-encoding of the UTF-8 bytes of a unicode emoji, as the route takes it.
    private static string Encode(string emoji) => Uri.EscapeDataString(emoji);

    // …/channels/{channel}/messages/{message}/reactions/{emoji}{tail}
    private static ProbeRoute Reaction(Ref channel, Ref message, string emoji, string tail) =>
        ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", Encode(emoji), tail);
}
