using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-104: the bounds and the field codes of the poll of a message, what a creation renders, and the edit of a poll message. An
/// answer is limited to 55 characters (the docs; the spec says 300), a missing text is <c>BASE_TYPE_REQUIRED</c> and an empty one
/// <c>BASE_TYPE_BAD_LENGTH</c>, and the edit of a poll message is 400 <c>520003</c> (ADR 0021). Every poll lives one hour at the least, in a temporary channel the run deletes.
/// </summary>
internal sealed class Ur104PollBounds : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-104";

    /// <inheritdoc />
    public string Title => "Message polls: bounds, field codes and edit";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var room = scenario.TempTextChannel(g1, "ur104", replaces: "CH1");

        scenario.Costs(
            Cost.Note(
                "before the run: the bot of $G1 has View Channels, Send Messages, Send Polls, Read Message History and Manage Channels"
            )
        );
        scenario.Deviation("the empty emoji object is {\"emoji\": {}} alone in poll_media, without a text");

        Refused(scenario, "1", "an answer of 56 characters", room, "[{\"poll_media\":{\"text\":\"" + new string('a', 56) + "\"}}]")
            .Observe("error", "errors");
        Refused(
                scenario,
                "2",
                "an answer of 300 characters, the bound of the spec",
                room,
                "[{\"poll_media\":{\"text\":\"" + new string('a', 300) + "\"}}]"
            )
            .Observe("error", "errors");

        scenario
            .Step("3.a", "no question at all")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json($$$"""{"poll": {"answers": [{"poll_media": {"text": "a"} }], "duration": 1} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("poll.question", "BASE_TYPE_REQUIRED")
                    .Or("reported on its text", Expect.Status(400).Code(50035).FieldError("poll.question.text", "BASE_TYPE_REQUIRED"))
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error", "errors");

        scenario
            .Step("3", "an empty question")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json($$$"""{"poll": {"question": {"text": ""}, "answers": [{"poll_media": {"text": "a"} }], "duration": 1} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("poll.question.text", "BASE_TYPE_BAD_LENGTH")
                    .Or("reported as missing", Expect.Status(400).Code(50035).FieldError("poll.question.text", "BASE_TYPE_REQUIRED"))
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error", "errors");

        scenario
            .Step("4", "an empty answer text")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json($$$"""{"poll": {"question": {"text": "probe ur104"}, "answers": [{"poll_media": {"text": ""} }], "duration": 1} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("poll.answers.0.poll_media.text", "BASE_TYPE_BAD_LENGTH")
                    .Or(
                        "reported as missing",
                        Expect.Status(400).Code(50035).FieldError("poll.answers.0.poll_media.text", "BASE_TYPE_REQUIRED")
                    )
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error", "errors");

        scenario
            .Step("5", "an answer with neither a text nor an emoji")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json($$$"""{"poll": {"question": {"text": "probe ur104"}, "answers": [{"poll_media": {} }], "duration": 1} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("poll.answers.0.poll_media.text", "BASE_TYPE_REQUIRED")
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error", "errors");

        scenario
            .Step("6", "an answer whose emoji is {}")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json($$$"""{"poll": {"question": {"text": "probe ur104"}, "answers": [{"poll_media": {"emoji": {} } }], "duration": 1} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("poll.answers.0.poll_media.text", "BASE_TYPE_REQUIRED")
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("an empty emoji object counts as an emoji", Expect.Status(200))
            )
            .Observe("error", "errors")
            .Observe("answers", "poll.answers");

        scenario
            .Step("7", "a valid poll with an answer of 55 characters: ids, expiry and results of the creation")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json(
                ProbeJson.FromLiteral(
                    "{\"poll\":{\"question\":{\"text\":\"probe ur104\"},\"answers\":[{\"poll_media\":{\"text\":\""
                        + new string('a', 55)
                        + "\"}},{\"poll_media\":{\"text\":\"b\"}}]}}"
                )
            )
            .Capture("id", out var poll)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("poll.answers[0].answer_id", Json.Is(1))
                    .WithBody("poll.answers[1].answer_id", Json.Is(2))
                    .WithBody("poll.results.answer_counts[0]", Json.Absent)
                    .WithBody("poll.results.is_finalized", Json.Is(false))
                    .Or("no results at the creation", Expect.Status(200).WithBody("poll.results", Json.AbsentOrNull))
                    .Or("another shape of the poll", Expect.Status(200))
            )
            .Observe("created at", "timestamp")
            .Observe("expiry", "poll.expiry")
            .Observe("results", "poll.results");

        scenario
            .Step("8", "edit the poll message with another poll")
            .Rest(HttpMethod.Patch, $"/channels/{room}/messages/{poll}")
            .Json(
                $$$"""{"poll": {"question": {"text": "probe ur104 other"}, "answers": [{"poll_media": {"text": "c"} }], "duration": 1} }"""
            )
            .Expect(
                Expect
                    .Status(400)
                    .Code(520003)
                    .Or("the poll is ignored and the message is edited", Expect.Status(200))
                    .Or("a form error", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message")
            .Observe("poll after the edit", "poll");
    }

    private static StepBuilder Refused(ScenarioBuilder scenario, string number, string title, Ref channel, string answers) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(ProbeJson.FromLiteral("{\"poll\":{\"question\":{\"text\":\"probe ur104\"},\"answers\":" + answers + ",\"duration\":1}}"))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("poll.answers.0.poll_media.text", "BASE_TYPE_BAD_LENGTH")
                    .Or("another form error", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            );
}
