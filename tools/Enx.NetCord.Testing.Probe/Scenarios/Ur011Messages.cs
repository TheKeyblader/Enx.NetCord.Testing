using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-011: messages, the codes, the statuses and the pagination, completed by UR-129 (step 11: embed URL, string nonce,
/// <c>enforce_nonce</c>) and UR-159 (step 12: a request over 25 MiB to a channel that does not exist). The expectation of a
/// step is what the fake does, which follows the observations of 2026-12-06, 2026-12-19 and 2026-12-27; the answer the fake gave
/// before is a named alternative, as is what the point or another source says Discord might answer. Where the fake cannot create
/// what Discord refuses (step 9.d), the expectation is the observation. Steps 0.x prepare what the procedure assumes (a DM where
/// the operator has written, messages of the bot).
/// </summary>
internal sealed class Ur011Messages : IProbeScenario
{
    // The label of the message of the operator: it is the only text of the scenario that the reason of the steps which depend on
    // it carries when there is none ("{…} has no value: …").
    private const string OperatorMessageLabel = "operator-message(if-none:write-to-the-bot-from-the-operator-account)";

    // One byte over the 25 MiB of a request, with the JSON around it (UR-106, UR-159).
    private const int OversizedContentLength = 25 * 1024 * 1024;

    // A file one byte over the 25 MiB of a request: over the limit of a file too.
    private const int OversizedFileLength = OversizedContentLength + 1;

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
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        scenario.CostsOf(
            Cost.Destructive(
                "steps 2.c, 4.a and 6 try to bulk delete, edit and delete a message of $Operator in the DM: Discord is expected to refuse, and if it does not the message is lost"
            ),
            "2.c",
            "4.a",
            "6"
        );
        scenario.Deviation(
            "steps 0.a to 0.e prepare what the procedure assumes: the DM with $Operator (who must have written to the bot), a message $M, a throwaway message and a message with two attachments in $CH1"
        );
        scenario.Deviation(
            "2.b: the message of more than 14 days is the snowflake 1 (an ID of 2015 that names no message): the tool cannot create an old message; the fake reads the age from the ID alone"
        );
        scenario.Deviation(
            "2.c and 6: the message of the other party is the newest message of the DM, which must be written by $Operator (0.b checks it, and keeps the message only then: otherwise 2.c, 4.a and 6 are inconclusive and nothing destructive is sent); the bulk delete of 2.c also lists the throwaway message of $CH1, which is not a message of the DM (Discord may refuse it as a foreign message: named alternative)"
        );
        scenario.Deviation(
            "a partial rerun (--steps) must include 0, which prepares the DM and the messages: --steps 0,3 and not --steps 3, or the steps that use them are inconclusive (11 and 12 need nothing from step 0)"
        );
        scenario.Deviation(
            "11.connect and 11.disconnect are added: a second MESSAGE_CREATE after 11.e would show that enforce_nonce did not hold back the message on the Gateway"
        );
        scenario.Deviation("4.a: the message of another user is the message of $Operator in the DM, not a message of $CH1");
        scenario.Deviation(
            "4.c: the message of 0.e has two attachments and the edit lists the first only, so that an attachment kept because it is listed is told from a list that is ignored; 4.d is added: keep an attachment the message does not have"
        );
        scenario.Deviation(
            "7.j and 7.k are added: 7.i cannot tell which window `after` gives (only five messages follow its cursor); they ask for three messages far from the newest"
        );
        scenario.Deviation(
            "9: the category, forum, announcement and media channels are created by the run; the forum needs a Community guild and the announcement channel needs NEWS, otherwise their creation is refused and the steps that use them are inconclusive"
        );
        scenario.Deviation(
            "9.d is expected refused (50024, observed even in a Community guild with NEWS), so 9.g, the message in a media channel, is not automated (UR-108)"
        );
        scenario.Deviation(
            "10.c to 10.f replace the edit with a number of the point, which Discord converts: an array, which it cannot convert, on a message that does not exist (10.c: the body or the message first), then a number, an array and an object on $M (10.d to 10.f)"
        );
        scenario.Deviation(
            "12.b is the procedure of UR-159; 12.a is added and sends a JSON body of 25 MiB, which says how such a body is treated but proves nothing about an upload"
        );
        scenario.Deviation(
            "12: the channel does not exist, so nothing can be created. A refusal upstream may cut the connection during the upload: the step is then inconclusive with \"network error\", a hint of that refusal; an upload longer than 30 s plus 1 s per MiB is inconclusive with \"timeout\""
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

        // Captured only when the author is $Operator: 2.c, 4.a and 6 bulk delete, edit and delete it, and prove nothing on another message.
        scenario
            .Step("0.b", "read the newest message of the DM (empty DM: write to the bot from the operator account, then run again)")
            .Rest(HttpMethod.Get, $"/channels/{dm}/messages")
            .Query("limit", "1")
            .CaptureIfMatched("[0].id", out var theirs, OperatorMessageLabel)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].author.id", Json.Is(operatorUser))
                    .Or("empty DM: write to the bot from the operator account", Expect.Status(200).WithBody("[0]", Json.Absent))
                    .Or(
                        "the newest message is the bot's: write to the bot from the operator account",
                        Expect.Status(200).WithBody("[0].author.id", Json.Is(scenario.Bot))
                    )
            );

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

        scenario
            .Step("0.e", "send a message with two attachments in $CH1 (for 4.c)")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe attachments"}""")
            .Files(ProbeFile.Text("probe-kept.txt", "kept"), ProbeFile.Text("probe-removed.txt", "removed"))
            .Capture("id", out var attached)
            .Capture("attachments[0].id", out var kept)
            .Capture("attachments[1].id", out var removed)
            .Expect(Expect.Status(200).WithBody("attachments[0].id", Json.Present).WithBody("attachments[1].id", Json.Present));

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
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError(
                        "allowed_mentions",
                        "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE",
                        "parse:[\"users\"] and users: [ids...] are mutually exclusive."
                    )
                    .Or(
                        FormerFake("error on allowed_mentions.users", "PAR-ERR-04A"),
                        Expect.Status(400).Code(50035).FieldError("allowed_mentions.users", "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE")
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("1.d", "parse holds a value that is not a kind of mention")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "x", "allowed_mentions": {"parse": ["x"] } }""")
            .KeepAllowedMentions()
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("allowed_mentions.parse.0", "ENUM_TYPE_COERCE", "Value \"x\" is not a valid enum value.")
                    .Or(
                        FormerFake("choices error", "PAR-ERR-04A"),
                        Expect.Status(400).Code(50035).FieldError("allowed_mentions.parse.0", "BASE_TYPE_CHOICES")
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("1.e", "embed url that is not a URL")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"embeds": [{"url": "x"}]}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError(
                        "embeds.0.url",
                        "URL_TYPE_INVALID_SCHEME",
                        "Scheme \"x\" is not supported. Scheme must be one of ('http', 'https')."
                    )
                    .FieldError("embeds.0.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")
                    .Or(
                        FormerFake("the URL error alone", "PAR-ERR-04A"),
                        Expect.Status(400).Code(50035).FieldError("embeds.0.url", "URL_TYPE_INVALID_URL")
                    )
            )
            .Observe("errors tree", "errors");

        // Step 2: bulk delete.
        scenario
            .Step("2.a", "bulk delete with the same ID twice")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages/bulk-delete")
            .Json($$"""{"messages": [{{throwaway}}, {{throwaway}}]}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("messages.1", "SET_TYPE_ALREADY_CONTAINS_VALUE", "The set already contains this value")
                    .Or(
                        FormerFake("error on the array", "PAR-ERR-04A"),
                        Expect.Status(400).Code(50035).FieldError("messages", "BASE_TYPE_ARRAY_UNIQUE")
                    )
            )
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
            .Expect(
                Expect.Status(403).Code(50001).Or(FormerFake("refused as a channel type", "PAR-ERR-04B"), Expect.Status(400).Code(50024))
            )
            .Observe("error message", "message");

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
            .Step("4.c", "edit with attachments that lists the first of the two attachments of a message")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{attached}")
            .Json($$"""{"attachments": [{"id": {{kept}} }]}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("attachments[0].id", Json.Is(kept))
                    .WithBody("attachments[1]", Json.Absent)
                    .Or("the attachment the list omits is kept too", Expect.Status(200).WithBody("attachments[1].id", Json.Is(removed)))
                    .Or("the listed attachment is refused", Expect.Status(400).Code(50035))
            )
            .Observe("file name of the attachment left", "attachments[0].filename");

        scenario
            .Step("4.d", "edit with attachments that names an attachment the message does not have")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{message}")
            .Json($$"""{"attachments": [{"id": {{unknown}} }]}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("attachments.0", "ATTACHMENT_NOT_FOUND", "Attachment data not found")
                    .Or(FormerFake("the unknown attachment is ignored", "PAR-ERR-04A"), Expect.Status(200).WithBody("id", Json.Is(message)))
            )
            .Observe("errors tree", "errors");

        // Step 5: the channel does not exist; the order of the checks (E1).
        scenario
            .Step("5", "send {} to a channel that does not exist")
            .Rest(HttpMethod.Post, $"/channels/{unknown}/messages")
            .Json($$"""{}""")
            .KeepAllowedMentions()
            .Expect(
                Expect.Status(404).Code(10003).Or(FormerFake("structure checked first", "PAR-ERR-03C"), Expect.Status(400).Code(50006))
            );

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
                    .WithBody("[0].id", Json.Is(m7))
                    .WithBody("[1].id", Json.Is(m6))
                    .WithBody("[4].id", Json.Is(m3))
                    .WithBody("[5]", Json.Absent)
                    .Or(
                        "the two cursors bound the window",
                        Expect.Status(200).WithBody("[0].id", Json.Is(m5)).WithBody("[2].id", Json.Is(m3)).WithBody("[3]", Json.Absent)
                    )
                    .Or(
                        FormerFake("before wins over after", "PAR-ERR-04A"),
                        Expect.Status(200).WithBody("[0].id", Json.Is(m5)).WithBody("[4].id", Json.Is(m1))
                    )
                    .Or("the two cursors are refused", Expect.Status(400))
            );

        scenario
            .Step("7.j", "after the first message, limit 3: which three of the six that follow")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("after", m1)
            .Query("limit", "3")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(m4))
                    .WithBody("[1].id", Json.Is(m3))
                    .WithBody("[2].id", Json.Is(m2))
                    .WithBody("[3]", Json.Absent)
                    .Or(
                        "the newest messages after the cursor",
                        Expect.Status(200).WithBody("[0].id", Json.Is(m7)).WithBody("[2].id", Json.Is(m5))
                    )
            );

        scenario
            .Step("7.k", "before the seventh message and after the first one, limit 3")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("before", m7)
            .Query("after", m1)
            .Query("limit", "3")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(m4))
                    .WithBody("[1].id", Json.Is(m3))
                    .WithBody("[2].id", Json.Is(m2))
                    .WithBody("[3]", Json.Absent)
                    .Or("the window hangs from before", Expect.Status(200).WithBody("[0].id", Json.Is(m6)).WithBody("[2].id", Json.Is(m4)))
                    .Or(
                        "after alone, the newest messages",
                        Expect.Status(200).WithBody("[0].id", Json.Is(m7)).WithBody("[2].id", Json.Is(m5))
                    )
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
                    .WithBody("nonce", Json.Is(123))
                    .Or(FormerFake("the nonce comes back as a string", "PAR-ERR-04A"), Expect.Status(200).WithBody("nonce", Json.Is("123")))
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
            .Step("9.c", "create an announcement channel (guild with NEWS)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur011-news-<run>", "type": 5}""")
            .CaptureIfCreated("id", out var news)
            .Cleanup(HttpMethod.Delete, $"/channels/{news}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(5)).Or("guild without the NEWS feature", Expect.Status(400)));

        scenario
            .Step("9.d", "create a media channel (refused even in a Community guild with NEWS)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur011-media-<run>", "type": 16}""")
            .CaptureIfCreated("id", out var media)
            .Cleanup(HttpMethod.Delete, $"/channels/{media}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50024)
                    .Or(
                        ScenarioLabels.FormerFake("the media channel is created", "M4-REST-10"),
                        Expect.Status(201).WithBody("type", Json.Is(16))
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("9.e", "send a message in the category")
            .Rest(HttpMethod.Post, $"/channels/{category}/messages")
            .Json($$"""{"content": "x"}""")
            .Expect(Expect.Status(400).Code(50008).Or("refused as a channel type", Expect.Status(400).Code(50024)));

        scenario
            .Step("9.f", "send a message in the forum")
            .Rest(HttpMethod.Post, $"/channels/{forum}/messages")
            .Json($$"""{"content": "x"}""")
            .Expect(
                Expect.Status(400).Code(50008).Or(FormerFake("the forum code of the docs", "PAR-ERR-04A"), Expect.Status(400).Code(40058))
            );

        scenario
            .Step("9.g", "send a message in the media channel")
            .NotAutomated(
                "closed as not observable (UR-108): the bot cannot create a media channel (9.d); the fake answers 400 50008 there, as in a forum"
            );

        scenario
            .Step("9.h", "list the messages of the category")
            .Rest(HttpMethod.Get, $"/channels/{category}/messages")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0]", Json.Absent)
                    .Or(FormerFake("refused as a channel type", "PAR-ERR-04A"), Expect.Status(400).Code(50024))
                    .Or("unknown message", Expect.Status(404).Code(10008))
            );

        scenario
            .Step("9.i", "list the messages of the forum")
            .Rest(HttpMethod.Get, $"/channels/{forum}/messages")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0]", Json.Absent)
                    .Or(FormerFake("refused as a channel type", "PAR-ERR-04A"), Expect.Status(400).Code(50024))
                    .Or("unknown message", Expect.Status(404).Code(10008))
            );

        scenario
            .Step("9.j", "bulk delete in the category with two recent IDs")
            .Rest(HttpMethod.Post, $"/channels/{category}/messages/bulk-delete")
            .Json($$"""{"messages": [{{message}}, {{throwaway}}]}""")
            .Expect(Expect.Status(204).Or(FormerFake("refused as a channel type", "PAR-ERR-04A"), Expect.Status(400).Code(50024)));

        scenario
            .Step("9.k", "send a message in the announcement channel")
            .Rest(HttpMethod.Post, $"/channels/{news}/messages")
            .Json($$"""{"content": "probe announcement"}""")
            .Capture("id", out var announcement)
            .Expect(Expect.Status(200).WithBody("id", Json.Present).WithBody("flags", Json.Is(0)));

        scenario
            .Step("9.l", "crosspost the announcement")
            .Rest(HttpMethod.Post, $"/channels/{news}/messages/{announcement}/crosspost")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(announcement)).WithBody("flags", Json.Is(1)));

        scenario
            .Step("9.m", "crosspost the same announcement again")
            .Rest(HttpMethod.Post, $"/channels/{news}/messages/{announcement}/crosspost")
            .Expect(
                Expect
                    .Status(400)
                    .Code(40033)
                    .WithBody("message", Json.Is("This message has already been crossposted."))
                    .Or(
                        FormerFake("the message without its final period", "PAR-ERR-04A"),
                        Expect.Status(400).Code(40033).WithBody("message", Json.Is("This message has already been crossposted"))
                    )
            );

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
            .Expect(
                Expect.Status(403).Code(50001).Or(FormerFake("structure checked first", "PAR-ERR-03C"), Expect.Status(400).Code(50006))
            );

        // Observed: the query is judged before the channel (the order E4 assumed is wrong for it).
        scenario
            .Step("10.b", "list the messages of a channel that does not exist, with a limit that is not a number")
            .Rest(HttpMethod.Get, $"/channels/{unknown}/messages")
            .Query("limit", "abc")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("limit", "NUMBER_TYPE_COERCE")
                    .Or(FormerFake("channel looked up first", "PAR-ERR-03C"), Expect.Status(404).Code(10003))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("10.c", "edit a message that does not exist with an empty array as content")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{unknown}")
            .Json($$"""{"content": []}""")
            .Expect(
                StringConvert()
                    .Or(
                        FormerFake("the type error of an array", "PAR-ERR-04D"),
                        Expect.Status(400).Code(50035).FieldError("content", "BASE_TYPE_BAD_TYPE")
                    )
                    .Or("message looked up first", Expect.Status(404).Code(10008))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("10.d", "edit $M with a number as content")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{message}")
            .Json($$"""{"content": 123}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("content", Json.Is("123"))
                    .Or(
                        FormerFake("the number is refused", "PAR-ERR-04D"),
                        Expect.Status(400).Code(50035).FieldError("content", "BASE_TYPE_BAD_TYPE")
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("10.e", "edit $M with an empty array as content")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{message}")
            .Json($$"""{"content": []}""")
            .Expect(
                StringConvert()
                    .Or(
                        FormerFake("the type error of an array", "PAR-ERR-04D"),
                        Expect.Status(400).Code(50035).FieldError("content", "BASE_TYPE_BAD_TYPE")
                    )
                    .Or("the array is accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors")
            .Observe("content after the edit", "content");

        scenario
            .Step("10.f", "edit $M with an empty object as content")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{message}")
            .Json($$"""{"content": {} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("content", "BASE_TYPE_BAD_TYPE")
                    .Or("converted like a number or an array", Expect.Status(400).Code(50035).FieldError("content", "STRING_TYPE_CONVERT"))
                    .Or("the object is accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors")
            .Observe("content after the edit", "content");

        // Step 11 (UR-129): embed URLs of another scheme and in another field, a string nonce, enforce_nonce across the types.
        scenario.Step("11.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);

        scenario
            .Step("11.a", "UR-129 (1): embed url of another scheme, well formed")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"embeds": [{"title": "t", "url": "ftp://x.y/a"}]}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("embeds.0.url", "URL_TYPE_INVALID_SCHEME")
                    .FieldError("embeds.0.url", "URL_TYPE_INVALID_URL")
                    .Or(
                        FormerFake("the scheme error alone", "PAR-ERR-04D"),
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("embeds.0.url", "URL_TYPE_INVALID_SCHEME")
                            .WithBody("errors.embeds.0.url._errors[1]", Json.Absent)
                    )
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("11.b", "UR-129 (2): embed image url that is not a URL")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"embeds": [{"title": "t", "image": {"url": "x"} }]}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("embeds.0.image.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")
                    .WithBody("errors.embeds.0.image.url._errors[1]", Json.Absent)
                    .Or(
                        FormerFake("the scheme error then the URL error", "PAR-ERR-04D"),
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("embeds.0.image.url", "URL_TYPE_INVALID_SCHEME")
                            .FieldError("embeds.0.image.url", "URL_TYPE_INVALID_URL")
                    )
                    .Or(
                        "the scheme error alone",
                        Expect.Status(400).Code(50035).FieldError("embeds.0.image.url", "URL_TYPE_INVALID_SCHEME")
                    )
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("11.c", "UR-129 (3): send a message with the nonce \"123\" as a string")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "x", "nonce": "123"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nonce", Json.Is("123"))
                    .Or("the string comes back as a number", Expect.Status(200).WithBody("nonce", Json.Is(123)))
            );

        // The content names the message in the windows: no other message of the run has it.
        scenario
            .Step("11.d", "UR-129 (4): send with the nonce 456 as a number and enforce_nonce")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe enforce nonce", "nonce": 456, "enforce_nonce": true}""")
            .Capture("id", out var enforced)
            .Expect(Expect.Status(200).WithBody("nonce", Json.Is(456)))
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(Enforced(scenario)));

        scenario
            .Step("11.e", "UR-129 (4): the same body with the nonce \"456\" as a string, at once: no second MESSAGE_CREATE")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe enforce nonce", "nonce": "456", "enforce_nonce": true}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(enforced))
                    .WithBody("nonce", Json.Is("456"))
                    .Or(
                        FormerFake("the nonce of the first send comes back", "PAR-ERR-04D"),
                        Expect.Status(200).WithBody("id", Json.Is(enforced)).WithBody("nonce", Json.Is(456))
                    )
                    .Or("a second message: the number and the string are two nonces", Expect.Status(200))
            )
            .Observe("nonce", "nonce")
            .ExpectDispatches(bot, window =>
                window.Scope(channel).Never(Enforced(scenario)).Or("a second MESSAGE_CREATE", other => other.InOrder(Enforced(scenario)))
            );

        scenario.Step("11.disconnect", "close the bot").Disconnect(bot);

        // Step 12 (UR-159): a request over the size limit sent to a channel that does not exist: the channel or the size first?
        scenario
            .Step("12.a", "UR-159: send a JSON body of more than 25 MiB to a channel that does not exist")
            .Rest(HttpMethod.Post, $"/channels/{unknown}/messages")
            .Json(OversizedRequest())
            .Expect(
                Expect
                    .Status(404)
                    .Code(10003)
                    .Or("size judged before the channel", Expect.Status(413).Code(40005))
                    .Or("413 without the code of Discord (refused upstream)", Expect.Status(413))
                    .Or("body judged before the channel", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");

        scenario
            .Step("12.b", "UR-159: send a multipart file of more than 25 MiB to a channel that does not exist")
            .Rest(HttpMethod.Post, $"/channels/{unknown}/messages")
            .Json($$"""{"content": "probe oversized file"}""")
            .Files(ProbeFile.Generated("probe-oversized.bin", OversizedFileLength))
            .Expect(
                Expect
                    .Status(404)
                    .Code(10003)
                    .Or("size judged before the channel", Expect.Status(413).Code(40005))
                    .Or("413 without the code of Discord (refused upstream)", Expect.Status(413))
                    .Or("body judged before the channel", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");

        // A message of the temporary channel: the procedure's "message of $CH1", sent in order so that step 7 can read them back.
        StepBuilder Send(string number, string title) =>
            scenario
                .Step(number, title)
                .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
                .Json($$"""{"content": "probe pagination"}""")
                .Expect(Expect.Status(200).WithBody("id", Json.Present));
    }

    private static RestExpectation StringConvert() =>
        Expect.Status(400).Code(50035).FieldError("content", "STRING_TYPE_CONVERT", "Could not interpret \"[]\" as string.");

    private static DispatchMatcher Enforced(ScenarioBuilder scenario) =>
        Dispatch.Named("MESSAGE_CREATE").Where("content", Json.Is("probe enforce nonce")).Where("author.id", Json.Is(scenario.Bot));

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

    // The plan abbreviates the run of one character and the journal keeps the first 1024 characters of the body only.
    private static ProbeJson OversizedRequest() =>
        ProbeJson.FromLiteral(new JsonObject { ["content"] = new string('a', OversizedContentLength) }.ToJsonString());
}
