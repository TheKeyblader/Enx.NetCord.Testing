using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-153: replying to one's own message, and replying to a system message. REST only, and no gesture: the <c>mentions</c> are
/// those of the response. Step 1 replies to the bot's own message three times: without a ping (1.a, an inert
/// <c>allowed_mentions</c>), with no <c>allowed_mentions</c> at all as the point writes it (1.b) and with
/// <c>replied_user</c> true (1.c), the last two under the exception self-reply (ADR 0015, amendment 15G), which only notifies the
/// bot. Discord refused the reply to the pin message on 2026-12-27; step 2.d (with <c>fail_if_not_exists</c>) and step 3 (a join
/// message) have never been observed.
/// </summary>
internal sealed class Ur153Replies : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-153";

    /// <inheritdoc />
    public string Title => "Replies: to one's own message, and to a system message";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var guild = scenario.Guild("G1");
        var channel = scenario.TempTextChannel(guild, "ur153", replaces: "CH1");
        var first = scenario.TempMessage(channel, "probe ur153 a");
        var joins = scenario.OptionalChannel("Join");

        scenario.Costs(
            Cost.Note(
                "step 3 runs only with the optional key Channels:Join: a channel of $G1 whose newest message is a join message (type 7), usually the system channel just after an account joined; --steps 3 is complete on its own. A reply Discord accepts there is deleted at the end"
            )
        );
        scenario.Deviation(
            "2.d and 3 are not in the procedure: the reply to the pin message with fail_if_not_exists false, and the reply to a join message (the other common system message, which the bot cannot produce)"
        );
        scenario.Deviation("1: $M1 is sent before step 1, so that --steps 1 and --steps 2 are each complete");
        scenario.Deviation(
            "1.a and 1.c are not in the procedure, whose reply is 1.b (no allowed_mentions): 1.a (allowed_mentions {\"parse\": []}) shows whether the author is listed without the ping, 1.c (replied_user true) tells \"Discord never lists the author who cites itself\" from \"an absent allowed_mentions does not ping\""
        );
        scenario.Deviation("1 and 2: the mentions are those of the REST response; the MESSAGE_CREATE of the replies is not read");

        scenario
            .Step("1.a", "reply to the bot's own message $M1, without a ping")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$$"""{"content": "probe ur153 b", "message_reference": {"message_id": {{{first}}} }, "allowed_mentions": {"parse": []} }"""
            )
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(19))
                    .WithBody("message_reference.message_id", Json.Is(first))
                    .WithBody("mentions[0]", Json.Absent)
                    .Or(
                        "the author is listed in mentions without a ping",
                        Expect.Status(200).WithBody("mentions[0].id", Json.Is(scenario.Bot))
                    )
                    .Or("the reply is refused", Expect.Status(400))
            )
            .Observe("mentions of the self-reply", "mentions");

        scenario
            .Step("1.b", "reply to the bot's own message $M1, without any allowed_mentions")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"content": "probe ur153 b2", "message_reference": {"message_id": {{{first}}} } }""")
            .KeepAllowedMentions()
            .SelfReply()
            .Expect(ListsItself(scenario, first))
            .Observe("mentions of the self-reply without allowed_mentions", "mentions");

        scenario
            .Step("1.c", "reply to the bot's own message $M1 with replied_user true")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$$"""{"content": "probe ur153 b3", "message_reference": {"message_id": {{{first}}} }, "allowed_mentions": {"parse": [], "replied_user": true} }"""
            )
            .SelfReply()
            .Expect(ListsItself(scenario, first))
            .Observe("mentions of the self-reply with replied_user true", "mentions");

        scenario
            .Step("2.a", "pin $M1: Discord writes a system message")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{first}")
            .Expect(Expect.Status(204));

        // The reply of 2.c must go to a system message: anything else read here would answer another question.
        scenario
            .Step("2.b", "read the last message: the system message of the pin (type 6)")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "1")
            .Capture("[0].id", out var system)
            .Expect(Expect.Status(200).WithBody("[0].type", Json.Is(6)).WithBody("[0].message_reference.message_id", Json.Is(first)))
            .Precondition();

        scenario
            .Step("2.c", "reply to the system message (type 6)")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$$"""{"content": "probe ur153 c", "message_reference": {"message_id": {{{system}}} }, "allowed_mentions": {"parse": []} }"""
            )
            .Expect(
                Refused()
                    .Or(FormerFake("accepted", "PAR-REST-14"), Accepted(system))
                    .Or("another error on message_reference", Expect.Status(400).Code(50035).FieldErrorPresent("message_reference"))
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("refused with another code", Expect.Status(400))
                    .Or("refused as forbidden", Expect.Status(403))
            )
            .Observe("error code", "code")
            .Observe("error message", "message")
            .Observe("errors tree", "errors")
            .Observe("referenced message type", "referenced_message.type");

        scenario
            .Step("2.d", "reply to the system message with fail_if_not_exists false")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$$"""{"content": "probe ur153 d", "message_reference": {"message_id": {{{system}}}, "fail_if_not_exists": false }, "allowed_mentions": {"parse": []} }"""
            )
            .Expect(
                Refused()
                    .Or("sent as a plain message, the reference dropped", Expect.Status(200).WithBody("type", Json.Is(0)))
                    .Or("accepted as a reply", Accepted(system))
                    .Or("refused otherwise", Expect.Status(400))
            )
            .Observe("errors tree", "errors")
            .Observe("message reference", "message_reference");

        // The reply goes out in a channel that the run did not create: it is shown to be one of $G1 before anything is read there.
        scenario
            .Step("3.0", "read $Join: a channel of $G1")
            .Rest(HttpMethod.Get, $"/channels/{joins}")
            .CaptureIfMatched("id", out var joinsOfG1)
            .Expect(Expect.Status(200).WithBody("id", Json.Is(joins)).WithBody("guild_id", Json.Is(guild)));

        // Captured only when it is a join message: a reply to anything else would be a message under someone's own.
        scenario
            .Step("3.a", "read the newest message of $Join: a join message (type 7)")
            .Rest(HttpMethod.Get, $"/channels/{joinsOfG1}/messages")
            .Query("limit", "1")
            .CaptureIfMatched("[0].id", out var join)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(7))
                    .Or("the newest message of $Join is not a join message: nothing is sent", Expect.Status(200))
            );

        scenario
            .Step("3.b", "reply to the join message (type 7)")
            .Rest(HttpMethod.Post, $"/channels/{joinsOfG1}/messages")
            .Json(
                $$$"""{"content": "probe ur153 e", "message_reference": {"message_id": {{{join}}} }, "allowed_mentions": {"parse": []} }"""
            )
            .CaptureIfCreated("id", out var reply)
            .Cleanup(HttpMethod.Delete, $"/channels/{joinsOfG1}/messages/{reply}")
            .Expect(
                Refused()
                    .Or("accepted", Accepted(join))
                    .Or("refused otherwise", Expect.Status(400))
                    .Or("refused as forbidden", Expect.Status(403))
            )
            .Observe("errors tree", "errors");
    }

    // The hypothesis of the point, and the fake: the author who replies to itself is in its own mentions.
    private static RestExpectation ListsItself(ScenarioBuilder scenario, Ref cited) =>
        Expect
            .Status(200)
            .WithBody("type", Json.Is(19))
            .WithBody("message_reference.message_id", Json.Is(cited))
            .WithBody("mentions[0].id", Json.Is(scenario.Bot))
            .Or("the author who cites itself is not listed", Expect.Status(200).WithBody("mentions[0]", Json.Absent))
            .Or("the reply is refused", Expect.Status(400));

    // What Discord answered to a reply to the pin message on 2026-12-27.
    private static RestExpectation Refused() =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("message_reference", "REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE", "Cannot reply to a system message");

    private static RestExpectation Accepted(Ref target) =>
        Expect.Status(200).WithBody("type", Json.Is(19)).WithBody("message_reference.message_id", Json.Is(target));
}
