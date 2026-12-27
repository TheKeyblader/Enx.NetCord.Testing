using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-153: replying to one's own message, and replying to a system message. REST only, and no gesture: the <c>mentions</c> are
/// those of the response. A reply goes out with an inert <c>allowed_mentions</c> (ADR 0015, amendment 15F), which leaves
/// <c>replied_user</c> false: the self-mention of a reply that pings cannot be asked.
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
        var channel = scenario.TempTextChannel(scenario.Guild("G1"), "ur153", replaces: "CH1");
        var first = scenario.TempMessage(channel, "probe ur153 a");

        scenario.Deviation("1: $M1 is sent before step 1, so that --steps 1 and --steps 2 are each complete");
        scenario.Deviation(
            "1.a: the reply carries allowed_mentions {\"parse\": []}, which the mention guard requires (ADR 0015, 15F) and which leaves replied_user false: the step shows whether the author is listed without the ping, not the case of the point's hypothesis (1.b)"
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
            .Step("1.b", "reply to the bot's own message with a ping (replied_user true)")
            .NotAutomated(
                "the mention guard refuses a reply whose allowed_mentions is not inert: waiting for the decision of task MP-ADR-15G; the hypothesis of the point is that the mentions of such a reply hold the bot"
            );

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
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(19))
                    .WithBody("message_reference.message_id", Json.Is(system))
                    .Or("refused on message_reference", Expect.Status(400).Code(50035).FieldErrorPresent("message_reference"))
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("refused with another code", Expect.Status(400))
                    .Or("refused as forbidden", Expect.Status(403))
            )
            .Observe("error code", "code")
            .Observe("error message", "message")
            .Observe("errors tree", "errors")
            .Observe("referenced message type", "referenced_message.type");
    }
}
