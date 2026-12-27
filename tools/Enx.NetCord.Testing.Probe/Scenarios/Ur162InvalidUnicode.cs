using System.Text;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-162: a REST body whose strings are not Unicode text. The expectation is what the fake does (hypothesis E20): the whole body is
/// refused with 400 <c>50109</c>. The bytes that are not UTF-8 (1, 2, 5) and the surrogate without its pair (3, 4) are judged apart.
/// </summary>
internal sealed class Ur162InvalidUnicode : IProbeScenario
{
    private const string Replacement = "a\uFFFD";

    private const string OtherCode = "400 with another code";

    private const string MessageRoute =
        "the guard of the mentions cannot read a body with a lone surrogate and never sends an unreadable body holding \\u; send it by curl as the procedure says";

    /// <inheritdoc />
    public string Id => "UR-162";

    /// <inheritdoc />
    public string Title => "REST bodies whose strings are not Unicode text";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var channel = scenario.TempTextChannel(scenario.Guild("G1"), "ur162", replaces: "CH1");

        scenario.Deviation(
            "3.a and 4.a send the lone surrogate to the topic and to an unknown field of the channel, a route without mentions, and prove nothing about the content of a message; the messages of the procedure are 3.b and 4.b, not automated"
        );
        scenario.Deviation("7 is not in the procedure: it reads that only the control 6 created a message");

        // Latin-1 maps a char below U+0100 to the byte of the same value: \u00ff is the byte FF.
        scenario
            .Step("1", "a message whose content holds the byte FF")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .RawBytes(Latin1("{\"content\":\"a\u00ff\"}"))
            .Expect(
                Refused()
                    .Or("accepted, the byte removed", Content("a"))
                    .Or("accepted, the byte replaced", Content(Replacement))
                    .Or(OtherCode, Expect.Status(400))
            )
            .Observe("content", "content")
            .Observe("code", "code");

        scenario
            .Step("2", "a message with a property name that is the byte FF")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .RawBytes(Latin1("{\"content\":\"x\",\"\u00ff\":1}"))
            .Expect(Refused().Or("accepted, the property ignored", Content("x")).Or(OtherCode, Expect.Status(400)))
            .Observe("content", "content")
            .Observe("code", "code");

        scenario
            .Step("3.a", "a topic with a lone surrogate")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .RawBody("""{"topic":"a\ud800b"}""")
            .Expect(
                Refused()
                    .Or("accepted, the surrogate removed", Expect.Status(200).WithBody("topic", Json.Is("ab")))
                    .Or("accepted, the surrogate replaced", Expect.Status(200).WithBody("topic", Json.Is("a\uFFFDb")))
                    .Or("accepted, the surrogate kept", Expect.Status(200).WithBody("topic", Json.Is("""a\ud800b""")))
                    .Or(OtherCode, Expect.Status(400))
            )
            .Observe("topic", "topic")
            .Observe("code", "code");

        scenario.Step("3.b", "a message with a lone surrogate").NotAutomated(MessageRoute);

        scenario
            .Step("4.a", "a lone surrogate in a field no route reads")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .RawBody("""{"nsfw":false,"ignored":"\ud800"}""")
            .Expect(Refused().Or("accepted", Expect.Status(200)).Or(OtherCode, Expect.Status(400)))
            .Observe("code", "code");

        scenario.Step("4.b", "a message with a lone surrogate in a field no route reads").NotAutomated(MessageRoute);

        scenario
            .Step("5", "the body of 1 as the payload_json of a multipart body")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .RawBytes(Latin1("{\"content\":\"a\u00ff\"}"), asPayloadJson: true)
            .Expect(
                Refused()
                    .Or("accepted, the byte removed", Content("a"))
                    .Or("accepted, the byte replaced", Content(Replacement))
                    .Or(OtherCode, Expect.Status(400))
            )
            .Observe("content", "content")
            .Observe("code", "code");

        scenario
            .Step("6", "control: an emoji as a surrogate pair")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .RawBody("""{"content":"\ud83d\ude00"}""")
            .Expect(Content("\U0001F600"))
            .Observe("content", "content");

        scenario
            .Step("7", "the messages of the channel: only the control")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Expect(Expect.Status(200).WithBody("[0].content", Json.Is("\U0001F600")).WithBody("[1]", Json.Absent))
            .Observe("messages", "$");
    }

    private static byte[] Latin1(string body) => Encoding.Latin1.GetBytes(body);

    private static RestExpectation Refused() => Expect.Status(400).Code(50109);

    private static RestExpectation Content(string content) => Expect.Status(200).WithBody("content", Json.Is(content));
}
