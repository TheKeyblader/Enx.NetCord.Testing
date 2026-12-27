using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-019: guild members, codes, statuses and order (M1-REST-07). The expectation of a step is the hypothesis of the point, which
/// the fake follows: an unknown user is 404 <c>10013</c> and an existing user who is not a member is 404 <c>10007</c>; an unknown
/// role is 404 <c>10011</c> (not <c>50035</c>) and the member is not touched; <c>@everyone</c> is 400 <c>50028</c> on the role routes
/// and is ignored in the <c>roles</c> of a <c>PATCH</c>; <c>PUT</c> of an existing member is 204 before the token is read, then 403
/// <c>50025</c>; a timeout over 28 days has the invented code <c>GUILD_MEMBER_TIMEOUT_TOO_LONG</c>, an unreadable date is
/// <c>DATE_TYPE_PARSE</c>; <c>mute</c> is accepted out of a voice channel; the form of the body is judged before the member is looked
/// up (E3 of amendment 05C of ADR 0005, the last step). The member the run acts on is <c>Users:Second</c> (a member of $G1 with no
/// role that matters); the user who exists without being a member is <c>Users:OtherBot</c>.
/// </summary>
internal sealed class Ur019Members : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-019";

    /// <inheritdoc />
    public string Title => "Guild members: codes, statuses and order";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var second = scenario.User("Second");
        var otherBot = scenario.User("OtherBot");
        var unknown = scenario.Unknown;

        scenario.Costs(
            Cost.Destructive(
                "3.b sends {\"roles\": [$G1]} for $Second: every role of $Second in $G1 is removed and the tool cannot put them back (a throwaway account with no role that matters is expected)"
            ),
            Cost.Destructive(
                "6 and 7 ask for a timeout and a mute of $Second that Discord is expected to refuse: if it accepts one, the cleanup lifts it (communication_disabled_until null, mute false)"
            )
        );
        scenario.Deviation(
            "the member of the point's $USER is Users:Second, which must be a member of $G1 (0.a checks it); the user who exists without being a member is Users:OtherBot (a bot that is not in $G1): 1.b, 2.b and 5.b use it. Both keys are optional for the other scenarios and required by this one"
        );
        scenario.Deviation("2.a and 2.b: the unknown role is the snowflake 1 (the point's 424242 is not an ID a plan may write)");
        scenario.Deviation(
            "4: kicking the bot itself and the owner is refused by the guard of ADR 0015 (7: a kick only targets Users:*, never the operator): a human gesture; the intended result is 403 50013 twice"
        );
        scenario.Deviation(
            "6.a: the date is a fixed date far in the future (2099-01-01), which is more than 28 days after any run: the point's now+29 days cannot be written in a static plan"
        );
        scenario.Deviation("6.c is added from the hypothesis (a date that is not ISO 8601, 12/25/2026)");
        scenario.Deviation(
            "8: the order of the members is read by the analysis from the IDs observed at the top of the list (the point asks for several members whose name starts with a)"
        );
        scenario.Deviation(
            "9 is the addition of M1-ADR-05C (E3): the form of the body is judged before the member is looked up, so a nick that is not a string on an unknown user answers 50035"
        );

        // Step 0: what the procedure assumes.
        scenario
            .Step("0.a", "read the member $Second of the guild: the member the run acts on")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)))
            .Precondition()
            // 3.b removes every role of the member and the tool cannot put them back: the IDs are kept here for a restoration by hand.
            .Observe("roles before the run", "roles");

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
                    .Status(404)
                    .Code(10011)
                    .Or("a form error on roles", Expect.Status(400).Code(50035).FieldErrorPresent("roles.0"))
                    .Or("a form error on the roles", Expect.Status(400).Code(50035).FieldErrorPresent("roles"))
            )
            .Observe("error message", "message")
            .Observe("errors tree", "errors");

        scenario
            .Step("2.b", "PUT a role that does not exist on a user who is not a member")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{otherBot}/roles/{unknown}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10007)
                    .Or("the role is looked up first", Expect.Status(404).Code(10011))
                    .Or("unknown user", Expect.Status(404).Code(10013))
            )
            .Observe("error message", "message");

        // Step 3: @everyone.
        scenario
            .Step("3.a", "PUT the role @everyone on a member")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{second}/roles/{g1}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50028)
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
                    .Or("accepted", Expect.Status(204))
            )
            .Observe("error message", "message");

        scenario
            .Step("3.b", "PATCH the roles of a member with @everyone only")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"roles": [{{g1}} ]}""")
            .Expect(
                Expect
                    .Status(200)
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
                "a kick only targets Users:* and never the operator (ADR 0015, 7): the bot and the owner are not targets the tool may send; a human sends DELETE /guilds/$G1/members/$APP and DELETE /guilds/$G1/members/<owner>; the intended result is 403 50013 twice (the fake refuses both)"
            );

        // Step 5: PUT of a member (OAuth2).
        scenario
            .Step("5.a", "PUT a member that is already in the guild, with an access token that is not valid")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"access_token": "x"}""")
            .Expect(
                Expect
                    .Status(204)
                    .Or("the token is read first", Expect.Status(403).Code(50025))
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
                    .FieldError("communication_disabled_until", "GUILD_MEMBER_TIMEOUT_TOO_LONG", "A timeout cannot last more than 28 days.")
                    .Or(
                        "same code, another message",
                        Expect.Status(400).Code(50035).FieldError("communication_disabled_until", "GUILD_MEMBER_TIMEOUT_TOO_LONG")
                    )
                    .Or("another code on the timeout", Expect.Status(400).Code(50035).FieldErrorPresent("communication_disabled_until"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.b", "timeout of a member until a date that is a word")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"communication_disabled_until": "tomorrow"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("communication_disabled_until", "DATE_TYPE_PARSE")
                    .Or("another code on the timeout", Expect.Status(400).Code(50035).FieldErrorPresent("communication_disabled_until"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.c", "timeout of a member until a date that is not ISO 8601")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"communication_disabled_until": "12/25/2026"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("communication_disabled_until", "DATE_TYPE_PARSE")
                    .Or("another code on the timeout", Expect.Status(400).Code(50035).FieldErrorPresent("communication_disabled_until"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        // Step 7: mute out of a voice channel.
        scenario
            .Step("7", "mute a member who is not in a voice channel")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"mute": true}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"mute": false}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("mute", Json.Is(true))
                    .Or("the member is not connected to voice", Expect.Status(400).Code(40032))
                    .Or("refused with another code", Expect.Status(400))
            )
            .Observe("error message", "message");

        // Step 8: the search.
        scenario
            .Step("8", "search the members whose name starts with a")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/search")
            .Query("query", "a")
            .Query("limit", "10")
            .Expect(Expect.Status(200).WithBody("[0].user.id", Json.Present))
            .Observe("ID of the first member", "[0].user.id")
            .Observe("ID of the second member", "[1].user.id")
            .Observe("ID of the third member", "[2].user.id")
            .Observe("ID of the fourth member", "[3].user.id");

        // Addition of M1-ADR-05C (E3): the form of the body before the member.
        scenario
            .Step("9", "PATCH a member that does not exist with a nick that is not a string")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{unknown}")
            .Json($$"""{"nick": 123}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nick", "BASE_TYPE_BAD_TYPE")
                    .Or("the member is looked up first (unknown user)", Expect.Status(404).Code(10013))
                    .Or("the member is looked up first (not a member)", Expect.Status(404).Code(10007))
                    .Or("a form error with another code", Expect.Status(400).Code(50035).FieldErrorPresent("nick"))
            )
            .Observe("errors tree", "errors");
    }
}
