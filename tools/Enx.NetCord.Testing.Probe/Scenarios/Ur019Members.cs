using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-019: guild members, codes, statuses and order (M1-REST-07), with the automatable steps of UR-146 (steps 11, 13, 14 and 15,
/// and 2.c) and the cases 8 and 9 of UR-132 (steps 18 and 19). The expectation of a step is what was observed against Discord,
/// or else the hypothesis of the fake; where the fake has not caught up with an observation, the expectation is the observed answer
/// and the alternative names what the fake does. The member the run acts on is <c>Users:Second</c>; the user who exists without being a member is
/// <c>Users:OtherBot</c>. The roles <c>Users:Second</c> holds are read first and given back at the end, up to
/// <see cref="RestoredRoles"/> of them.
/// </summary>
internal sealed class Ur019Members : IProbeScenario
{
    /// <summary>How many of the roles of the member the run reads, one by one, to give them back.</summary>
    private const int RestoredRoles = 5;

    /// <summary>What the fake answered before it looked the user up first.</summary>
    private static readonly string BodyFirst = ScenarioLabels.FormerFake("the form of the body is judged first", "PAR-REST-07B");

    /// <inheritdoc />
    public string Id => "UR-019";

    /// <inheritdoc />
    public string Title => "Guild members: codes, statuses and order (with UR-146 and UR-132 cases 8 and 9)";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g2 = scenario.GuildWithoutBot("G2");
        var second = scenario.User("Second");
        var otherBot = scenario.User("OtherBot");
        var unknown = scenario.Unknown;

        scenario.CostsOf(
            Cost.Destructive(
                $"2.a, 3.b and 13 replace the roles of $Second in $G1: ALWAYS select 0 together with 2, 3 or 13 (--steps adds the preconditions alone, not the reads that keep the roles), or no role is given back; the roles read by 0.r1 to 0.r{RestoredRoles} are given back at the end; a role beyond the {RestoredRoles}th is not (nor any if the run is killed)"
            ),
            "2.a",
            "3.b",
            "13"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "8.a and 8.b set the nickname of $Second and of the bot in $G1, and the cleanup clears it: each is sent only if 0.n or 0.d read no nickname before"
            ),
            "8.a",
            "8.b"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "6 and 7 ask for a timeout and a mute of $Second that Discord is expected to refuse: if it accepts one, the cleanup lifts it (communication_disabled_until null, mute false)"
            ),
            "6.a",
            "6.b",
            "6.c",
            "7"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "15.a times $Second out for almost 28 days, for the time of the run (15.0 checks there is no timeout date before): the cleanup lifts it; if the run is killed it stays, to lift by hand"
            ),
            "15.a",
            "15.b"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "14.b bans $OtherBot from $G1 and the cleanup lifts the ban (14.a and 14.a2 check that $OtherBot is neither a member nor already banned, and are added to a selection of 14.b); if the run is killed the ban stays, and `sweep` does not find it"
            ),
            "14.b"
        );
        scenario.Deviation(
            "the member of the point's $USER is Users:Second, which must be a member of $G1 (0.a checks it); the user who exists without being a member is Users:OtherBot (a bot that is not in $G1, 0.b checks it): both keys are optional for the other scenarios and required by this one"
        );
        scenario.Deviation("2.a to 2.c: the unknown role is the snowflake 1 (the point's 424242 is not an ID a plan may write)");
        scenario.Deviation(
            "2.a also removes every role of the member (observed): 3.b and 3.c are preceded by 3.r, which gives $Second a temporary role (0.c) so that there is something to remove"
        );
        scenario.Deviation(
            "4: kicking the bot itself and the owner is refused by amendment 15F, 4 of ADR 0015 (if Discord accepted, the bot would leave the guild in the middle of the run and nothing would be cleaned up): a human gesture, with no run in progress; the intended result is 403 50013 twice"
        );
        scenario.Deviation("19.b and 19.c name the sentinel 1, which is not an account: the guard lets it through (amendment 15F, 5)");
        scenario.Deviation(
            "6.a keeps the fixed date 2099-01-01, more than 28 days after any run, under which the point was observed, instead of its now+29 days"
        );
        scenario.Deviation(
            "15.0 is added to UR-146 (5): 15.a and 15.b are sent only if $Second had no timeout date, which their cleanup would lift"
        );
        scenario.Deviation("6.c is added from the hypothesis (a date that is not ISO 8601, 12/25/2026)");
        scenario.Deviation(
            "8: the search needs several members that share a prefix: 8.a and 8.b give $Second and the bot a nickname in probe-ur019-, and 8.c searches that prefix instead of the point's a; the order is read by the analysis from the two IDs"
        );
        scenario.Deviation(
            "9 is the addition of M1-ADR-05C (E3): a nick that is not a string on an unknown user; observed 404 10013 (the user is looked up before the body)"
        );
        scenario.Deviation(
            "9.b is case 5 of UR-237: a body that is not JSON on the same unknown user; never observed, the fake extrapolates 404 10013 from step 9"
        );
        scenario.Deviation(
            "steps 11, 13, 14 and 15 are the cases 1, 3, 4 and 5 of UR-146 (its case 2 is step 2.c); 13 takes @everyone of $G2 as the role of another guild, since the bot reads no role of a guild it is not in"
        );
        scenario.Deviation(
            "steps 18 and 19 are the cases 8 and 9 of UR-132; 19.a sends a well-formed access_token so that only the access can refuse"
        );
        scenario.Deviation(
            "14 (the ban) is declared last so that its preconditions hold back nothing else; 14.a2 is added to UR-146 (4): a ban that was there before the run must not be lifted by its cleanup"
        );

        // Step 0: what the procedure assumes.
        scenario
            .Step("0.a", "read the member $Second of the guild: the member the run acts on")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)))
            .Precondition()
            .Observe("roles before the run", "roles")
            .Observe("nickname before the run", "nick");

        scenario
            .Step("0.b", "$OtherBot exists and is not a member of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{otherBot}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10007)
                    .Or("the user is a member of the guild", Expect.Status(200))
                    .Or("unknown user", Expect.Status(404).Code(10013))
            )
            .Precondition();

        scenario
            .Step("0.n", "$Second has no nickname: 8.a writes one and its cleanup removes it")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .CaptureIfMatched("user.id", out var noNickOfSecond)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(second))
                    .WithBody("nick", Json.AbsentOrNull)
                    .Or("$Second has a nickname: 8.a and 8.c are not sent", Expect.Status(200).WithBody("nick", Json.Present))
            );

        scenario
            .Step("0.c", "create a temporary role with no permission")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur019-<run>", "permissions": "0"}""")
            .Capture("id", out var role)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/roles/{role}")
            .Expect(Expect.Status(200));

        scenario
            .Step("0.d", "read the member of the bot: no nickname, since 8.b writes one and its cleanup removes it")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{scenario.Bot}")
            .CaptureIfMatched("user.id", out var noNickOfBot)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nick", Json.AbsentOrNull)
                    .Or("the bot has a nickname: 8.b and 8.c are not sent", Expect.Status(200).WithBody("nick", Json.Present))
            )
            .Observe("nickname of the bot before the run", "nick");

        // A capture reads one string, not a list: one step per role. The step past the last role of the member is inconclusive.
        for (var index = 0; index < RestoredRoles; index++)
        {
            var step = scenario
                .Step($"0.r{index + 1}", $"keep role {index + 1} of $Second, to give it back at the end (none: inconclusive)")
                .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
                .Capture($"roles[{index}]", out var held, $"originalRole{index + 1}")
                .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)));
            step.Cleanup(HttpMethod.Put, $"/guilds/{g1}/members/{second}/roles/{held}");
        }

        // Step 1: an unknown user, then a user who is not a member.
        scenario
            .Step("1.a", "GET a user that does not exist")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{unknown}")
            .Expect(Expect.Status(404).Code(10013).Or("unknown member", Expect.Status(404).Code(10007)))
            .Observe("error message", "message");

        scenario
            .Step("1.b", "GET a user that exists and is not a member")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{otherBot}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10007)
                    .Or("unknown user", Expect.Status(404).Code(10013))
                    .Or("the user is a member of the guild", Expect.Status(200))
            )
            .Observe("error message", "message");

        // Step 2: an unknown role.
        scenario
            .Step("2.a", "PATCH the roles of a member with a role that does not exist")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"roles": [{{unknown}} ]}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles[0]", Json.Absent)
                    .Or("the roles are kept", Expect.Status(200).WithBody("roles[0]", Json.Present))
                    .Or(ScenarioLabels.FormerFake("the role is refused", "PAR-REST-07A"), Expect.Status(404).Code(10011))
                    .Or("a form error on the roles", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message")
            .Observe("errors tree", "errors");

        scenario
            .Step("2.b", "PUT a role that does not exist on a user who is not a member")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{otherBot}/roles/{unknown}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10011)
                    .Or(ScenarioLabels.FormerFake("the member is looked up first", "PAR-REST-07A"), Expect.Status(404).Code(10007))
                    .Or("unknown user", Expect.Status(404).Code(10013))
            )
            .Observe("error message", "message");

        scenario
            .Step("2.c", "PUT a role that does not exist on a user that does not exist")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{unknown}/roles/{unknown}")
            .Expect(Expect.Status(404).Code(10011).Or("the user is looked up first", Expect.Status(404).Code(10013)))
            .Observe("error message", "message");

        scenario
            .Step("2.d", "PUT a role that exists on a user who is not a member")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{otherBot}/roles/{role}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10007)
                    .Or("the role is not found", Expect.Status(404).Code(10011))
                    .Or("unknown user", Expect.Status(404).Code(10013))
            )
            .Observe("error message", "message");

        // Step 3: @everyone.
        scenario
            .Step("3.a", "PUT the role @everyone on a member")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{second}/roles/{g1}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10011)
                    .Or(ScenarioLabels.FormerFake("@everyone is refused with 50028", "PAR-REST-07A"), Expect.Status(400).Code(50028))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
                    .Or("accepted", Expect.Status(204))
            )
            .Observe("error message", "message");

        scenario
            .Step("3.r", "give the temporary role to $Second, so that 3.b has a role to remove")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{second}/roles/{role}")
            .Expect(Expect.Status(204))
            .Observe("error message", "message");

        scenario
            .Step("3.b", "PATCH the roles of a member with @everyone only")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"roles": [{{g1}} ]}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles[0]", Json.Absent)
                    .Or("the roles are kept", Expect.Status(200).WithBody("roles[0]", Json.Present))
                    .Or("@everyone is refused", Expect.Status(400).Code(50028))
                    .Or("a form error on roles", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");

        scenario
            .Step("3.c", "read the member: @everyone is ignored, so no other role is left")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(second))
                    .WithBody("roles[0]", Json.Absent)
                    .Or("the roles are kept", Expect.Status(200).WithBody("roles[0]", Json.Present))
            )
            .Observe("first role", "roles[0]");

        // Step 4: a human step.
        scenario
            .Step("4", "kick the bot itself, then the owner of the guild")
            .NotAutomated(
                "refused by amendment 15F, 4 of ADR 0015: if Discord accepted a kick of the bot, no cleanup would pass any more, and the owner is not a target either; a human sends DELETE /guilds/$G1/members/$APP and DELETE /guilds/$G1/members/<owner>, alone, with no run in progress; the intended result is 403 50013 twice (the fake refuses both)"
            );

        // Step 5: PUT of a member (OAuth2).
        scenario
            .Step("5.a", "PUT a member that is already in the guild, with an access token that is not valid")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"access_token": "x"}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50025)
                    .Or(ScenarioLabels.FormerFake("already a member is answered first", "PAR-REST-07A"), Expect.Status(204))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("the token is unauthorized", Expect.Status(401))
            )
            .Observe("error message", "message");

        scenario
            .Step("5.b", "PUT a user that is not a member, with an access token that is not valid")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{otherBot}")
            .Json($$"""{"access_token": "x"}""")
            // Only a response that carries the member Discord just added (a 201 with its user) registers the kick: a 204 means the account
            // was already a member, and the run must not remove it.
            .CaptureIfCreated("user.id", out var added)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/members/{added}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50025)
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("the token is unauthorized", Expect.Status(401))
                    .Or("the user is already a member", Expect.Status(204))
                    .Or("the user is already banned", Expect.Status(403).Code(40007))
                    .Or("another refusal", Expect.Status(400))
            )
            .Observe("error message", "message");

        // Step 6: the timeout.
        scenario
            .Step("6.a", "timeout of a member over 28 days")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"communication_disabled_until": "2099-01-01T00:00:00+00:00"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError(
                        "communication_disabled_until",
                        "INVALID_COMMUNICATION_DISABLED_TIMESTAMP",
                        "Invalid communication disabled timestamp"
                    )
                    .Or(
                        "same code, another message",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("communication_disabled_until", "INVALID_COMMUNICATION_DISABLED_TIMESTAMP")
                    )
                    .Or(
                        ScenarioLabels.FormerFake("GUILD_MEMBER_TIMEOUT_TOO_LONG", "PAR-REST-07A"),
                        Expect.Status(400).Code(50035).FieldError("communication_disabled_until", "GUILD_MEMBER_TIMEOUT_TOO_LONG")
                    )
                    .Or("another code on the timeout", Expect.Status(400).Code(50035).FieldErrorPresent("communication_disabled_until"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        foreach (
            var (number, title, date) in (ReadOnlySpan<(string, string, string)>)
                [
                    ("6.b", "timeout of a member until a date that is a word", "tomorrow"),
                    ("6.c", "timeout of a member until a date that is not ISO 8601", "12/25/2026"),
                ]
        )
        {
            var message = $"Could not parse {date}. Should be ISO8601.";
            scenario
                .Step(number, title)
                .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
                .Json(ProbeJson.FromLiteral($$"""{"communication_disabled_until": "{{date}}"}"""))
                .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
                .Expect(
                    Expect
                        .Status(400)
                        .Code(50035)
                        .FieldError("communication_disabled_until", "DATE_TIME_TYPE_PARSE", message)
                        .Or(
                            "same code, another message",
                            Expect.Status(400).Code(50035).FieldError("communication_disabled_until", "DATE_TIME_TYPE_PARSE")
                        )
                        .Or(
                            ScenarioLabels.FormerFake("DATE_TYPE_PARSE", "PAR-REST-06A"),
                            Expect.Status(400).Code(50035).FieldError("communication_disabled_until", "DATE_TYPE_PARSE")
                        )
                        .Or("another code on the timeout", Expect.Status(400).Code(50035).FieldErrorPresent("communication_disabled_until"))
                        .Or("accepted", Expect.Status(200))
                )
                .Observe("errors tree", "errors");
        }

        // Step 7: mute out of a voice channel.
        scenario
            .Step("7", "mute a member who is not in a voice channel")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"mute": true}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"mute": false}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(40032)
                    .Or(ScenarioLabels.FormerFake("accepted", "PAR-REST-07A"), Expect.Status(200))
                    .Or("refused with another code", Expect.Status(400))
            )
            .Observe("error message", "message");

        // Step 8: the search, on two members given a common prefix.
        scenario
            .Step("8.a", "give $Second a nickname in probe-ur019-")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"nick": "probe-ur019-second"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"nick": null}""")
            .Needs(noNickOfSecond)
            .Expect(Expect.Status(200))
            .Observe("error message", "message");

        scenario
            .Step("8.b", "give the bot a nickname in probe-ur019-")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/@me")
            .Json($$"""{"nick": "probe-ur019-bot"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/@me", $$"""{"nick": null}""")
            .Needs(noNickOfBot)
            .Expect(Expect.Status(200))
            .Observe("error message", "message");

        scenario
            .Step("8.c", "search the members whose name starts with probe-ur019-")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/search")
            .Query("query", "probe-ur019-")
            .Query("limit", "10")
            .Needs(noNickOfSecond, noNickOfBot)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].user.id", Json.Present)
                    .WithBody("[1].user.id", Json.Present)
                    .Or("fewer than two members found", Expect.Status(200))
            )
            .Observe("ID of the first member", "[0].user.id")
            .Observe("ID of the second member", "[1].user.id");

        // Addition of M1-ADR-05C (E3): the form of the body and the lookup of the member.
        scenario
            .Step("9", "PATCH a member that does not exist with a nick that is not a string")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{unknown}")
            .Json($$"""{"nick": 123}""")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10013)
                    .Or(BodyFirst, Expect.Status(400).Code(50035).FieldError("nick", "BASE_TYPE_BAD_TYPE"))
                    .Or("the member is looked up first (not a member)", Expect.Status(404).Code(10007))
                    .Or("a form error with another code", Expect.Status(400).Code(50035).FieldErrorPresent("nick"))
            )
            .Observe("errors tree", "errors");

        // UR-237, case 5: the same user, with a body that cannot be read.
        scenario
            .Step("9.b", "PATCH a member that does not exist with a body that is not JSON")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{unknown}")
            .RawBody("{")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10013)
                    .Or(ScenarioLabels.FormerFake("the body is parsed first", "PAR-REST-07B"), Expect.Status(400).Code(50109))
                    .Or("the member is looked up first (not a member)", Expect.Status(404).Code(10007))
            )
            .Observe("error message", "message");

        // UR-146, cases 1, 3 and 5.
        scenario
            .Step("11", "DELETE a role that does not exist from a user who is not a member")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/members/{otherBot}/roles/{unknown}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10011)
                    .Or("the member is looked up first", Expect.Status(404).Code(10007))
                    .Or("accepted", Expect.Status(204))
            )
            .Observe("error message", "message");

        scenario
            .Step("13", "PATCH the roles of a member with a role of another guild (@everyone of $G2)")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"roles": [{{g2}} ]}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles[0]", Json.Absent)
                    .Or("the roles are kept", Expect.Status(200).WithBody("roles[0]", Json.Present))
                    .Or("the role is refused", Expect.Status(404).Code(10011))
                    .Or("a form error on the roles", Expect.Status(400).Code(50035))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message")
            .Observe("errors tree", "errors");

        scenario
            .Step("15.0", "$Second has no timeout date: the cleanup of 15.a would lift it")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .CaptureIfMatched("user.id", out var noTimeout)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(second))
                    .WithBody("communication_disabled_until", Json.AbsentOrNull)
                    .Or(
                        "$Second has a timeout date (Discord may keep a past one): 15.a and 15.b are not sent",
                        Expect.Status(200).WithBody("communication_disabled_until", Json.Present)
                    )
            );

        scenario
            .Step("15.a", "timeout of 28 days less a minute")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"communication_disabled_until": {{new FromNow(TimeSpan.FromDays(28) - TimeSpan.FromMinutes(1))}} }""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .Needs(noTimeout)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("communication_disabled_until", Json.Present)
                    .Or("refused as too far", Expect.Status(400).Code(50035).FieldErrorPresent("communication_disabled_until"))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message");

        scenario
            .Step("15.b", "timeout of 28 days and a minute")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"communication_disabled_until": {{new FromNow(TimeSpan.FromDays(28) + TimeSpan.FromMinutes(1))}} }""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .Needs(noTimeout)
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("communication_disabled_until", "INVALID_COMMUNICATION_DISABLED_TIMESTAMP")
                    .Or("accepted", Expect.Status(200))
                    .Or("another code on the field", Expect.Status(400).Code(50035).FieldErrorPresent("communication_disabled_until"))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
            )
            .Observe("errors tree", "errors");

        // UR-132, cases 8 and 9.
        scenario
            .Step("18", "PATCH a user who is not a member with a nick that is not a string")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{otherBot}")
            .Json($$"""{"nick": 5}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nick", "BASE_TYPE_BAD_TYPE")
                    .Or("the member is looked up first (not a member)", Expect.Status(404).Code(10007))
                    .Or("a form error with another code", Expect.Status(400).Code(50035).FieldErrorPresent("nick"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("19.a", "PUT a user that does not exist in a guild without the bot")
            .Rest(HttpMethod.Put, $"/guilds/{g2}/members/{unknown}")
            .Json($$"""{"access_token": "x"}""")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10004)
                    .Or(ScenarioLabels.FormerFake("missing access", "PAR-ERR-02A"), Expect.Status(403).Code(50001))
                    .Or("the user is looked up first", Expect.Status(404).Code(10013))
            )
            .Observe("error message", "message");

        scenario
            .Step("19.b", "DELETE a user that does not exist from a guild without the bot")
            .Rest(HttpMethod.Delete, $"/guilds/{g2}/members/{unknown}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or("the guild is hidden", Expect.Status(404).Code(10004))
                    .Or("the user is looked up first", Expect.Status(404).Code(10013))
            )
            .Observe("error message", "message");

        // The bot is not in $G2, so Discord is expected to refuse; the cleanup only runs if it accepts the ban of the sentinel.
        scenario
            .Step("19.c", "ban a user that does not exist in a guild without the bot")
            .Rest(HttpMethod.Put, $"/guilds/{g2}/bans/{unknown}")
            .Json($$"""{}""")
            .Cleanup(HttpMethod.Delete, $"/guilds/{g2}/bans/{unknown}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or("the guild is hidden", Expect.Status(404).Code(10004))
                    .Or("the user is looked up first", Expect.Status(404).Code(10013))
            )
            .Observe("error message", "message");

        // UR-146, case 4: last, so that its preconditions hold back nothing else.
        scenario
            .Step("14.a", "$OtherBot is still not a member: a ban would remove it from the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{otherBot}")
            .Expect(Expect.Status(404).Code(10007).Or("the user is a member of the guild", Expect.Status(200)))
            .Precondition();

        // The cleanup of 14.b only removes a ban the run made (ADR 0015, 7.4): a banned user is not a member either, so 14.a cannot tell.
        scenario
            .Step("14.a2", "$OtherBot is not banned yet: the cleanup would lift a ban the run did not make")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans/{otherBot}")
            .Expect(Expect.Status(404).Code(10026).Or("already banned", Expect.Status(200)))
            .Precondition();

        scenario
            .Step("14.b", "ban $OtherBot, who is not a member")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/bans/{otherBot}")
            .Json($$"""{}""")
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/bans/{otherBot}")
            .Expect(Expect.Status(204).Or("refused for lack of a permission", Expect.Status(403).Code(50013)))
            .Precondition()
            .Observe("error message", "message");

        scenario
            .Step("14.c", "PUT a banned user, with an access token that is not valid")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{otherBot}")
            .Json($$"""{"access_token": "x"}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(40007)
                    .Or("the token is read before the ban", Expect.Status(403).Code(50025))
                    .Or("a form error", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");
    }
}
