using Enx.NetCord.Testing.Probe.Model;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-163: which texts of a Components V2 message mention (PAR-REST-MENTIONS-V2). The expectation of a step is what the fake does:
/// the Text Display components mention, the labels, placeholders and descriptions do not, and an edit that only empties
/// <c>content</c> reads the stored components again. <c>$A</c> of the point is <c>Users:Operator</c> and <c>$B</c> is
/// <c>Users:Second</c>. The messages really mention them, under the named exception of amendment 15F of ADR 0015: in a temporary
/// channel, with <c>SUPPRESS_NOTIFICATIONS</c>.
/// </summary>
internal sealed class Ur163ComponentsMentions : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-163";

    /// <inheritdoc />
    public string Title => "Mentions of a Components V2 message";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var a = scenario.User("Operator");
        var b = scenario.User("Second");
        var channel = scenario.TempTextChannel(g1, "ur163", replaces: "CH1");

        scenario.Costs(
            Cost.Note(
                "1, 2 and 3 send messages that really mention $Operator and $Second, in a temporary channel the run deletes: with SUPPRESS_NOTIFICATIONS each account should only see a badge, without a push notification (from the docs, not observed)"
            )
        );
        scenario.Deviation(
            "the messages carry flags 36864: IS_COMPONENTS_V2 (the point's 32768) and SUPPRESS_NOTIFICATIONS (4096), which amendment 15F, 2 of ADR 0015 requires; the docs do not say that mentions depend on it, step 1 checks it, and there is no fallback without it: if step 1 returns no mention, the run settles nothing"
        );
        scenario.Deviation(
            "2.0 is added: the empty mentions expected at step 2 only prove something once step 1 mentioned somebody, so 2 and 3 are not sent otherwise; select 1 with 2 (--steps 1,2), and read a [] at 3.b with step 1"
        );
        scenario.Deviation("the media of the gallery of step 2 is a default avatar served by Discord");

        scenario
            .Step("0.a", "check that $Operator is a member of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{a}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(a)))
            .Precondition();

        scenario
            .Step("0.b", "check that $Second is a member of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{b}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(b)))
            .Precondition();

        scenario
            .Step("1", "a Text Display that mentions $Operator, and a button whose label mentions $Second")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$"""
                {"flags": 36864, "components": [
                  {"type": 10, "content": "{{a.Mention}}"},
                  {"type": 9, "components": [{"type": 10, "content": "texte"}],
                   "accessory": {"type": 2, "style": 2, "custom_id": "probe-a", "label": "{{b.Mention}}"} }
                ]}
                """
            )
            .RealMentions(a, b)
            // As the point writes it: without allowed_mentions, so that Discord says who the message mentions.
            .KeepAllowedMentions()
            .Capture("id", out var first)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("mentions[0].id", Json.Is(a))
                    .WithBody("mentions[1]", Json.Absent)
                    .Or(
                        FormerFake("only content is read: nobody is mentioned", "PAR-REST-MENTIONS-V2"),
                        Expect.Status(200).WithBody("mentions[0]", Json.Absent)
                    )
                    .Or("the label of the button mentions too", Expect.Status(200).WithBody("mentions[1].id", Json.Present))
            )
            .Observe("mentions", "mentions")
            .Observe("errors tree", "errors");

        scenario
            .Step("2.0", "control: the message of step 1 mentions somebody, else the steps after prove nothing")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{first}")
            .Expect(Expect.Status(200).WithBody("mentions[0].id", Json.Present))
            .Precondition();

        scenario
            .Step("2", "the description of a media, the placeholder and the label of an option that mention $Second")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$"""
                {"flags": 36864, "components": [
                  {"type": 12, "items": [{"media": {"url": "https://cdn.discordapp.com/embed/avatars/0.png"}, "description": "{{b.Mention}}"}]},
                  {"type": 1, "components": [{"type": 3, "custom_id": "probe-b", "placeholder": "{{b.Mention}}",
                    "options": [{"label": "{{b.Mention}}", "value": "b"}]}]}
                ]}
                """
            )
            .RealMentions(b)
            .KeepAllowedMentions()
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("mentions[0]", Json.Absent)
                    .Or("one of these texts mentions", Expect.Status(200).WithBody("mentions[0].id", Json.Is(b)))
            )
            .Observe("mentions", "mentions")
            .Observe("errors tree", "errors");

        scenario
            .Step("3.a", "a Text Display that mentions $Operator, with allowed_mentions that allows nothing")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$"""
                {"flags": 36864, "allowed_mentions": {"parse": []}, "components": [{"type": 10, "content": "{{a.Mention}}"}]}
                """
            )
            .RealMentions(a)
            .Capture("id", out var silent)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("mentions[0]", Json.Absent)
                    .Or("mentioned in spite of parse []", Expect.Status(200).WithBody("mentions[0].id", Json.Is(a)))
            )
            .Observe("mentions", "mentions")
            .Observe("errors tree", "errors");

        scenario
            .Step("3.b", "PATCH this message with content null, without allowed_mentions")
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{silent}")
            .Json($$"""{"content": null}""")
            .RealMentions(a)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("mentions[0].id", Json.Is(a))
                    .WithBody("mentions[1]", Json.Absent)
                    .Or(
                        FormerFake("the stored components are not read again", "PAR-REST-MENTIONS-V2"),
                        Expect.Status(200).WithBody("mentions[0]", Json.Absent)
                    )
            )
            .Observe("mentions", "mentions")
            .Observe("errors tree", "errors");
    }
}
