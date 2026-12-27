using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-011: messages, the codes, the statuses and the pagination. The expectation of a step is the point's hypotheses (M1-REST-03
/// and M1-REST-03B), which the fake follows, with the order of the checks of amendment 05C of ADR 0005 (E1, E3, E4): the channel
/// before the form of the body, the message after it. The routes of messages have no route scope yet (PAR-ERR-03C), so the fake
/// still validates the body first: for steps 5, 10.a and 10.b the expectation is the target of the amendment and the named
/// alternative "(current fake, before PAR-ERR-03C)" is what the fake answers today. What the point or another source says
/// Discord might answer is another named alternative. Steps 0.x prepare what the procedure assumes (a DM where the operator
/// has written, messages of the bot).
/// </summary>
internal sealed class Ur011Messages : IProbeScenario
{
    private const string OperatorMessageHint = "needs a message of $Operator at the top of the DM";

    /// <inheritdoc />
    public string Id => "UR-011";

    /// <inheritdoc />
    public string Title => "Messages: codes, statuses and pagination";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var ch2 = scenario.Channel("CH2");
        var operatorUser = scenario.User("Operator");
        var unknown = scenario.Unknown;

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1.
        var channel = scenario.TempTextChannel(g1, "ur011", replaces: "CH1");

        scenario.Costs(
            Cost.Destructive(
                "steps 2.c, 4.a and 6 try to bulk delete, edit and delete a message of $Operator in the DM: Discord is expected to refuse, and if it does not the message is lost"
            )
        );
        scenario.Deviation(
            "steps 0.a to 0.d prepare what the procedure assumes: the DM with $Operator (who must have written to the bot), a message $M and a throwaway message in $CH1"
        );
        scenario.Deviation(
            "2.b: the message of more than 14 days is the snowflake 1 (an ID of 2015 that names no message): the tool cannot create an old message; the fake reads the age from the ID alone"
        );
        scenario.Deviation(
            "2.c and 6: the message of the other party is the newest message of the DM, which must be written by $Operator (0.b checks it); the bulk delete of 2.c also lists the throwaway message of $CH1, which is not a message of the DM (Discord may refuse it as a foreign message: named alternative)"
        );
        scenario.Deviation(
            "a partial rerun (--steps) must include 0, which prepares the DM and the messages: --steps 0,3 and not --steps 3, or the steps that use them are inconclusive"
        );
        scenario.Deviation("4.a: the message of another user is the message of $Operator in the DM, not a message of $CH1");
        scenario.Deviation(
            "4.c: not automated (an existing attachment needs a multipart upload); 4.d is added: keep an attachment the message does not have"
        );
        scenario.Deviation(
            "9: the category, forum, announcement and media channels are created by the run; the last three need a Community guild, otherwise their creation is refused and the steps that use them are inconclusive"
        );

        // Step 0: what the procedure assumes.
        scenario
            .Step("0.a", "open the 1:1 DM with the operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            // The run opened this DM: closing it at the end is part of the cleanup (messages are kept, the DM only leaves the list).
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(1)));

        scenario
            .Step("0.b", "read the newest message of the DM: " + OperatorMessageHint)
            .Rest(HttpMethod.Get, $"/channels/{dm}/messages")
            .Query("limit", "1")
            .Capture("[0].id", out var theirs)
            .Expect(Expect.Status(200).WithBody("[0].author.id", Json.Is(operatorUser)));

        scenario
            .Step("0.c", "send the message $M in $CH1")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe message M"}""")
            .Capture("id", out var message)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("0.d", "send a throwaway message in $CH1 (the bulk deletes of step 2 may remove it)")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe throwaway"}""")
            .Capture("id", out var throwaway)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        // Step 1: the invalid bodies of the creation, the codes of the fields.
        scenario
            .Step("1.a", "reply to a message that does not exist")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "x", "message_reference": {"message_id": {{unknown}} } }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("message_reference", "MESSAGE_REFERENCE_UNKNOWN_MESSAGE")
                    .Or(
                        "code on message_id",
                        Expect.Status(400).Code(50035).FieldError("message_reference.message_id", "MESSAGE_REFERENCE_UNKNOWN_MESSAGE")
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("1.b", "embed of more than 6000 characters")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(OversizedEmbed())
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("embeds", "MAX_EMBED_SIZE_EXCEEDED")
                    .Or("code on the embed", Expect.Status(400).Code(50035).FieldError("embeds.0", "MAX_EMBED_SIZE_EXCEEDED"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("1.c", "parse users together with a list of users")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "x", "allowed_mentions": {"parse": ["users"], "users": [{{unknown}} ] } }""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(400).Code(50035).FieldError("allowed_mentions.users", "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE"))
            .Observe("errors tree", "errors");

        scenario
            .Step("1.d", "parse holds a value that is not a kind of mention")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "x", "allowed_mentions": {"parse": ["x"] } }""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(400).Code(50035).FieldError("allowed_mentions.parse.0", "BASE_TYPE_CHOICES"))
            .Observe("errors tree", "errors");

        scenario
            .Step("1.e", "embed url that is not a URL")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"embeds": [{"url": "x"}]}""")
            .Expect(Expect.Status(400).Code(50035).FieldError("embeds.0.url", "URL_TYPE_INVALID_URL"))
            .Observe("errors tree", "errors");

        // Step 2: bulk delete.
        scenario
            .Step("2.a", "bulk delete with the same ID twice")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages/bulk-delete")
            .Json($$"""{"messages": [{{throwaway}}, {{throwaway}}]}""")
            .Expect(Expect.Status(400).Code(50035).FieldError("messages", "BASE_TYPE_ARRAY_UNIQUE"))
            .Observe("errors tree", "errors");

        scenario
            .Step("2.b", "bulk delete with a message of more than 14 days (the snowflake 1)")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages/bulk-delete")
            .Json($$"""{"messages": [{{unknown}}, {{throwaway}}]}""")
            .Expect(Expect.Status(400).Code(50034).Or("the old ID that names no message is ignored", Expect.Status(204)))
            .Observe("error message", "message");

        scenario
            .Step("2.c", "bulk delete in the DM")
            .Rest(HttpMethod.Post, $"/channels/{dm}/messages/bulk-delete")
            .Json($$"""{"messages": [{{theirs}}, {{throwaway}}]}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50003)
                    .Or("refused as a channel type", Expect.Status(400).Code(50024))
                    .Or("foreign message refused", Expect.Status(400))
                    .Or("accepted", Expect.Status(204))
            )
            .Observe("error message", "message");

        // Step 3: a crosspost outside an announcement channel.
        scenario
            .Step("3", "crosspost a message of a text channel")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages/{message}/crosspost")
            .Expect(Expect.Status(400).Code(50024));

        // Step 4: edits.
        scenario
            .Step("4.a", "edit the content of a message of another user (the DM message of the operator)")
            .Rest(HttpMethod.Patch, $"/channels/{dm}/messages/{theirs}")
            .Json($$"""{"content": "probe edit"}""")
            .Expect(Expect.Status(403).Code(50005).Or("accepted", Expect.Status(200)));

        scenario
            .Step("4.b", "empty the content of a message that has no embed")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{message}")
            .Json($$"""{"content": ""}""")
            .Expect(Expect.Status(400).Code(50006));

        scenario
            .Step("4.c", "edit with attachments that keeps an existing attachment")
            .NotAutomated(
                "a message with an attachment needs a multipart upload, which the tool cannot send yet (UR-042, MP-04); the fake keeps the attachment whose id is listed and drops the others"
            );

        scenario
            .Step("4.d", "edit with attachments that names an attachment the message does not have")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{message}")
            .Json($$"""{"attachments": [{"id": {{unknown}} }]}""")
            .Expect(
                Expect.Status(200).WithBody("id", Json.Is(message)).Or("the unknown attachment is refused", Expect.Status(400).Code(50035))
            )
            .Observe("message after the edit", "$");

        // Step 5: the channel does not exist; the order of the checks (E1).
        scenario
            .Step("5", "send {} to a channel that does not exist")
            .Rest(HttpMethod.Post, $"/channels/{unknown}/messages")
            .Json($$"""{}""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(404).Code(10003).Or(CurrentFake("structure checked first"), Expect.Status(400).Code(50006)));

        // Step 6: delete the message of the other party in the DM.
        scenario
            .Step("6", "delete the message of the operator in the DM")
            .Rest(HttpMethod.Delete, $"/channels/{dm}/messages/{theirs}")
            .Expect(Expect.Status(403).Code(50003).Or("the message is deleted", Expect.Status(204)));

        // Step 7: pagination, over seven messages sent in order.
        Send("7.a", "send the first of seven messages").Capture("id", out var m1);
        Send("7.b", "send the second of seven messages").Capture("id", out var m2);
        Send("7.c", "send the third of seven messages").Capture("id", out var m3);
        Send("7.d", "send the fourth of seven messages").Capture("id", out var m4);
        Send("7.e", "send the fifth of seven messages").Capture("id", out var m5);
        Send("7.f", "send the sixth of seven messages").Capture("id", out var m6);
        Send("7.g", "send the seventh of seven messages").Capture("id", out var m7);

        scenario
            .Step("7.h", "around the fourth message, limit 5: two older, the target, two newer")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "5")
            .Query("around", m4)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(m6))
                    .WithBody("[1].id", Json.Is(m5))
                    .WithBody("[2].id", Json.Is(m4))
                    .WithBody("[3].id", Json.Is(m3))
                    .WithBody("[4].id", Json.Is(m2))
                    .WithBody("[5]", Json.Absent)
            );

        scenario
            .Step("7.i", "before the sixth message and after the second one")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("before", m6)
            .Query("after", m2)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(m5))
                    .WithBody("[1].id", Json.Is(m4))
                    .WithBody("[4].id", Json.Is(m1))
                    .Or("after wins over before", Expect.Status(200).WithBody("[0].id", Json.Is(m7)).WithBody("[1].id", Json.Is(m6)))
                    .Or("the two cursors are refused", Expect.Status(400))
            );

        // Step 8: a numeric nonce.
        scenario
            .Step("8", "send a message with the nonce 123 as a number")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe nonce", "nonce": 123}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nonce", Json.Is("123"))
                    .Or("the nonce is kept as a number", Expect.Status(200).WithBody("nonce", Json.Is(123)))
            );

        // Step 9 (M1-REST-03B): channels that take no messages. The category is made by the run; the others need a Community guild.
        scenario
            .Step("9.a", "create a category")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur011-category-<run>", "type": 4}""")
            .Capture("id", out var category)
            .Cleanup(HttpMethod.Delete, $"/channels/{category}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        scenario
            .Step("9.b", "create a forum channel (Community guild)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur011-forum-<run>", "type": 15}""")
            .CaptureIfCreated("id", out var forum)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)));

        scenario
            .Step("9.c", "create an announcement channel (Community guild)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur011-news-<run>", "type": 5}""")
            .CaptureIfCreated("id", out var news)
            .Cleanup(HttpMethod.Delete, $"/channels/{news}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(5)).Or("guild without the Community feature", Expect.Status(400)));

        scenario
            .Step("9.d", "create a media channel (Community guild)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur011-media-<run>", "type": 16}""")
            .CaptureIfCreated("id", out var media)
            .Cleanup(HttpMethod.Delete, $"/channels/{media}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(16)).Or("guild without the Community feature", Expect.Status(400)));

        scenario
            .Step("9.e", "send a message in the category")
            .Rest(HttpMethod.Post, $"/channels/{category}/messages")
            .Json($$"""{"content": "x"}""")
            .Expect(Expect.Status(400).Code(50008).Or("refused as a channel type", Expect.Status(400).Code(50024)));

        scenario
            .Step("9.f", "send a message in the forum")
            .Rest(HttpMethod.Post, $"/channels/{forum}/messages")
            .Json($$"""{"content": "x"}""")
            .Expect(Expect.Status(400).Code(40058));

        scenario
            .Step("9.g", "send a message in the media channel (the docs only name the forum)")
            .Rest(HttpMethod.Post, $"/channels/{media}/messages")
            .Json($$"""{"content": "x"}""")
            .Expect(Expect.Status(400).Code(40058).Or("media like a category", Expect.Status(400).Code(50008)));

        scenario
            .Step("9.h", "list the messages of the category")
            .Rest(HttpMethod.Get, $"/channels/{category}/messages")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50024)
                    .Or("an empty list", Expect.Status(200).WithBody("[0]", Json.Absent))
                    .Or("unknown message", Expect.Status(404).Code(10008))
            );

        scenario
            .Step("9.i", "list the messages of the forum")
            .Rest(HttpMethod.Get, $"/channels/{forum}/messages")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50024)
                    .Or("an empty list", Expect.Status(200).WithBody("[0]", Json.Absent))
                    .Or("unknown message", Expect.Status(404).Code(10008))
            );

        scenario
            .Step("9.j", "bulk delete in the category with two recent IDs")
            .Rest(HttpMethod.Post, $"/channels/{category}/messages/bulk-delete")
            .Json($$"""{"messages": [{{message}}, {{throwaway}}]}""")
            .Expect(Expect.Status(400).Code(50024));

        scenario
            .Step("9.k", "send a message in the announcement channel")
            .Rest(HttpMethod.Post, $"/channels/{news}/messages")
            .Json($$"""{"content": "probe announcement"}""")
            .Capture("id", out var announcement)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("9.l", "crosspost the announcement")
            .Rest(HttpMethod.Post, $"/channels/{news}/messages/{announcement}/crosspost")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(announcement)))
            .Observe("flags", "flags");

        scenario
            .Step("9.m", "crosspost the same announcement again")
            .Rest(HttpMethod.Post, $"/channels/{news}/messages/{announcement}/crosspost")
            .Expect(Expect.Status(400).Code(40033));

        scenario
            .Step("9.n", "read a message of the category")
            .Rest(HttpMethod.Get, $"/channels/{category}/messages/{unknown}")
            .Expect(Expect.Status(404).Code(10008));

        // Step 10 (M1-ADR-05C): the order of the checks, on routes whose channel is wrong before the body is.
        scenario
            .Step("10.a", "send {} to a channel of a guild without the bot")
            .Rest(HttpMethod.Post, $"/channels/{ch2}/messages")
            .Json($$"""{}""")
            .KeepAllowedMentions()
            .Expect(Expect.Status(403).Code(50001).Or(CurrentFake("structure checked first"), Expect.Status(400).Code(50006)));

        scenario
            .Step("10.b", "list the messages of a channel that does not exist, with a limit that is not a number")
            .Rest(HttpMethod.Get, $"/channels/{unknown}/messages")
            .Query("limit", "abc")
            .Expect(Expect.Status(404).Code(10003).Or(CurrentFake("query checked first"), Expect.Status(400).Code(50035)));

        scenario
            .Step("10.c", "edit a message that does not exist with a content that is not a string")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{unknown}")
            .Json($$"""{"content": 123}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("content", "BASE_TYPE_BAD_TYPE")
                    .Or("message looked up first", Expect.Status(404).Code(10008))
            )
            .Observe("errors tree", "errors");

        // A message of the temporary channel: the procedure's "message of $CH1", sent in order so that step 7 can read them back.
        StepBuilder Send(string number, string title) =>
            scenario
                .Step(number, title)
                .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
                .Json($$"""{"content": "probe pagination"}""")
                .Expect(Expect.Status(200).WithBody("id", Json.Present));
    }

    // 256 + 4096 characters of text, then two fields of 256 + 1024: 6912 characters in one embed, over the budget of 6000, each
    // piece within its own limit so that only the budget is wrong.
    private static ProbeJson OversizedEmbed()
    {
        var embed = new JsonObject
        {
            ["title"] = new string('t', 256),
            ["description"] = new string('d', 4096),
            ["fields"] = new JsonArray(
                new JsonObject { ["name"] = new string('n', 256), ["value"] = new string('v', 1024) },
                new JsonObject { ["name"] = new string('m', 256), ["value"] = new string('w', 1024) }
            ),
        };
        return ProbeJson.FromLiteral(new JsonObject { ["embeds"] = new JsonArray(embed) }.ToJsonString());
    }
}
