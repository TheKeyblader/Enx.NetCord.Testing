using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-028: <c>POST /guilds/{guild_id}/members-search</c>, a route NetCord calls that is in neither the specification nor the docs
/// (M1-REST-07B). The expectation of a step is the hypothesis of the point, which the fake follows: members by descending
/// <c>(guild_joined_at, user_id)</c>; <c>after</c> answers the members who joined before the cursor, <c>before</c> the closest who
/// joined after it, and <c>before</c> wins; 25 members by default, 1 to 1000; <c>usernames</c> match the start of the username, the
/// display name or the nickname, whatever the case; every term of <c>and_query</c> and one of <c>or_query</c>; of the safety signals
/// only the end of a timeout matches anyone, apart from <c>unusual_account_activity: false</c>; <c>join_source_type</c> is 0.
/// </summary>
internal sealed class Ur028MembersSearch : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-028";

    /// <inheritdoc />
    public string Title => "Members search: order, cursors, filters and errors";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var second = scenario.User("Second");
        var bot = scenario.Bot;
        var unknown = scenario.Unknown;
        var channel = scenario.TempTextChannel(g1, "ur028");

        scenario.CostsOf(
            Cost.Destructive(
                "3.b gives $Second the nickname probe-nick-… and the cleanup REMOVES the nickname: 0.a stops the run when $Second already has one, and is added to every selection"
            ),
            "3.b"
        );
        scenario.CostsOf(
            Cost.Destructive("3.h creates a role probe-ur028-… and gives it to $Second; the cleanup deletes the role"),
            "3.h",
            "3.i"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "4.timeout puts $Second in timeout for five minutes and the cleanup lifts it: 0.a stops the run when $Second has a timeout date, a past one included, and is added to every selection"
            ),
            "4.timeout"
        );
        scenario.Deviation(
            "the member the run searches for is Users:Second, a member of $G1; $G1 must hold three members at least (the bot, the operator, $Second)"
        );
        scenario.Deviation(
            "1: the cursor of the point is a join date in milliseconds, which the tool cannot compute from the ISO date of an answer: the cursors are 0 (1970) and 2100-01-01, so the direction is tested, not a position in the middle of the list"
        );
        scenario.Deviation("2: the default page of 25 shows only in a guild of more than 25 members");
        scenario.Deviation(
            "3: the exact username and display name are read from $Second (0.b); the prefix and the case are tested on a nickname the run sets, since a prefix of a name read at run time cannot be written"
        );
        scenario.Deviation(
            "4: $Second is put in timeout by the run, until the expires_at of a five-minute invite on a temporary channel (a plan cannot write a date relative to the run); 4.f is added"
        );

        scenario.Deviation(
            "0.b keeps the username and the display name of $Second as identifiers: the summary then replaces every occurrence of these texts by {username} and {globalName}, which can garble it when a name is short or a common word (the JSONL journal keeps the values)"
        );

        // The guard alone, so that --steps can leave it out and still read the names in 0.b.
        scenario
            .Step("0.a", "check that $Second has no nickname and no timeout; read its roles")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(second))
                    .WithBody("nick", Json.AbsentOrNull)
                    .WithBody("communication_disabled_until", Json.AbsentOrNull)
                    .Or(
                        "$Second has a nickname or a timeout date (Discord may keep a past one: read it below)",
                        Expect.Status(200).WithBody("user.id", Json.Is(second))
                    )
            )
            .Observe("nickname before the run", "nick")
            .Observe("timeout date before the run", "communication_disabled_until")
            .Observe("roles before the run", "roles")
            .Precondition();

        scenario
            .Step("0.b", "read the username and the display name of $Second (inconclusive when it has no display name)")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Capture("user.username", out var username)
            .Capture("user.global_name", out var globalName)
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)));

        // Step 1: order and cursors.
        scenario
            .Step("1.a", "search every member (limit 1000): the order of the list")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 1000}""")
            .Capture("members[0].member.user.id", out var first)
            .Capture("members[1].member.user.id", out var next)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("guild_id", Json.Is(g1))
                    .WithBody("members[2].member.joined_at", Json.Present)
                    .WithBody("total_result_count", Json.Present)
            )
            .Observe("answer", "$");

        scenario
            .Step("1.b", "two members per page")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 2}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("members[0].member.user.id", Json.Is(first))
                    .WithBody("members[1].member.user.id", Json.Is(next))
                    .WithBody("members[2]", Json.Absent)
                    .WithBody("page_result_count", Json.Is(2))
            );

        scenario
            .Step("1.c", "after a cursor later than every join date")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 2, "after": {"guild_joined_at": 4102444800000, "user_id": "1"} }""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("members[0].member.user.id", Json.Is(first))
                    .WithBody("members[1].member.user.id", Json.Is(next))
                    .Or("after answers who joined after the cursor", Expect.Status(200).WithBody("page_result_count", Json.Is(0)))
            );

        scenario
            .Step("1.d", "before a cursor earlier than every join date: the two oldest, newest first")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 2, "before": {"guild_joined_at": 0, "user_id": "1"} }""")
            .Capture("members[0].member.user.id", out var oldNewer)
            .Capture("members[1].member.user.id", out var oldest)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("page_result_count", Json.Is(2))
                    .Or("before answers who joined before the cursor", Expect.Status(200).WithBody("page_result_count", Json.Is(0)))
            )
            .Observe("first of the page", "members[0].member.joined_at")
            .Observe("second of the page", "members[1].member.joined_at");

        scenario
            .Step("1.e", "after a cursor earlier than every join date: nobody")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 2, "after": {"guild_joined_at": 0, "user_id": "1"} }""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("page_result_count", Json.Is(0))
                    .Or("after answers who joined after the cursor", Expect.Status(200).WithBody("page_result_count", Json.Is(2)))
            );

        scenario
            .Step("1.f", "both cursors: before wins")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json(
                $$"""{"limit": 2, "before": {"guild_joined_at": 0, "user_id": "1"}, "after": {"guild_joined_at": 4102444800000, "user_id": "1"} }"""
            )
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("members[0].member.user.id", Json.Is(oldNewer))
                    .WithBody("members[1].member.user.id", Json.Is(oldest))
                    .Or("after wins", Expect.Status(200).WithBody("members[0].member.user.id", Json.Is(first)))
                    .Or("both apply", Expect.Status(200).WithBody("page_result_count", Json.Is(0)))
                    .Or("a form error", Expect.Status(400).Code(50035))
            );

        // Step 2: the page size.
        scenario
            .Step("2.a", "no limit: 25 members at most")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{}""")
            .Expect(Expect.Status(200).WithBody("members[25]", Json.Absent))
            .Observe("page size", "page_result_count")
            .Observe("total", "total_result_count");

        scenario
            .Step("2.b", "limit 0")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 0}""")
            .Expect(Expect.Status(400).Code(50035).FieldErrorPresent("limit").Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("2.c", "limit 1000")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 1000}""")
            .Expect(Expect.Status(200).Or("over the largest page", Expect.Status(400).Code(50035)));

        scenario
            .Step("2.d", "limit 1001")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"limit": 1001}""")
            .Expect(Expect.Status(400).Code(50035).FieldErrorPresent("limit").Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        // Step 3: the filters.
        var secondFound = Expect.Status(200).WithBody("members[0].member.user.id", Json.Is(second));
        var nobody = Expect.Status(200).WithBody("total_result_count", Json.Is(0));

        scenario
            .Step("3.a", "the exact username, in and_query")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"usernames": {"or_query": [{{username}}] } } }""")
            .Expect(secondFound.Or("no match", nobody));

        scenario
            .Step("3.b", "give $Second a nickname to search")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"nick": "probe-nick-<run>"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"nick": null}""")
            .Expect(Expect.Status(200));

        scenario
            .Step("3.c", "the exact nickname, in or_query")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"or_query": {"usernames": {"or_query": ["probe-nick-<run>"] } } }""")
            .Expect(secondFound.Or("the nickname is not searched", nobody));

        scenario
            .Step("3.d", "the start of the nickname, in another case")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"or_query": {"usernames": {"or_query": ["PROBE-NI"] } } }""")
            .Expect(secondFound.Or("no match: a prefix or the case is not accepted", nobody));

        scenario
            .Step("3.e", "the exact display name")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"or_query": {"usernames": {"or_query": [{{globalName}}] } } }""")
            .Expect(secondFound.Or("the display name is not searched", nobody));

        scenario
            .Step("3.f", "and_query with two terms: one does not hold")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"usernames": {"or_query": ["probe-nick-<run>"]}, "user_id": {"or_query": [{{unknown}}] } } }""")
            .Expect(nobody.Or("one term is enough", secondFound));

        scenario
            .Step("3.g", "or_query with two terms: one holds")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"or_query": {"usernames": {"or_query": ["probe-nick-<run>"]}, "user_id": {"or_query": [{{unknown}}] } } }""")
            .Expect(secondFound.Or("every term is required", nobody));

        scenario
            .Step("3.h", "create a role and give it to $Second")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur028-<run>"}""")
            .Capture("id", out var role)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/roles/{role}")
            .Expect(Expect.Status(200));

        scenario
            .Step("3.i", "give the role to $Second")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{second}/roles/{role}")
            .Expect(Expect.Status(204));

        scenario
            .Step("3.j", "role_ids in or_query")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"role_ids": {"or_query": [{{role}}] } } }""")
            .Expect(secondFound.WithBody("total_result_count", Json.Is(1)).Or("role_ids is ignored", Expect.Status(200)));

        scenario
            .Step("3.k", "role_ids in and_query, with a role that does not exist")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"role_ids": {"and_query": [{{role}}, {{unknown}}] } } }""")
            .Expect(nobody.Or("one role is enough", secondFound));

        scenario
            .Step("3.l", "a join date range after every join")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"guild_joined_at": {"range": {"gte": 4102444800000} } } }""")
            .Expect(nobody.Or("the range is ignored", Expect.Status(200)));

        // Step 4: the safety signals. A plan cannot write a date relative to the run: the expiry of a short invite is one.
        scenario
            .Step("4.invite", "create an invite of five minutes: its expiry is the end of the timeout")
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .CaptureSecret("code", "invite", out var code)
            .Capture("expires_at", out var until)
            .Cleanup(HttpMethod.Delete, $"/invites/{code}")
            .Expect(Expect.Status(200));

        scenario
            .Step("4.timeout", "put $Second in timeout for five minutes")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Json($$"""{"communication_disabled_until": {{until}} }""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .Expect(Expect.Status(200));

        scenario
            .Step("4.a", "members whose timeout ends after 1970")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"safety_signals": {"communication_disabled_until": {"range": {"gte": 0} } } } }""")
            .Expect(secondFound.Or("the signal matches nobody", nobody))
            .Observe("members in timeout", "$");

        scenario
            .Step("4.f", "members whose timeout ends after 2100: nobody")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"safety_signals": {"communication_disabled_until": {"range": {"gte": 4102444800000} } } } }""")
            .Expect(nobody.Or("the bound is ignored", secondFound));

        scenario
            .Step("4.b", "unusual DM activity: nobody")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"safety_signals": {"unusual_dm_activity_until": {"range": {"gte": 0} } } } }""")
            .Expect(nobody.Or("the signal is ignored", Expect.Status(200)));

        scenario
            .Step("4.c", "unusual account activity: true")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"safety_signals": {"unusual_account_activity": true} } }""")
            .Expect(nobody.Or("the signal is ignored", Expect.Status(200)));

        scenario
            .Step("4.d", "unusual account activity: false, everyone")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"safety_signals": {"unusual_account_activity": false} } }""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("members[2].member.joined_at", Json.Present)
                    .Or("nobody", Expect.Status(200).WithBody("total_result_count", Json.Is(0)))
            )
            .Observe("total", "total_result_count");

        scenario
            .Step("4.e", "quarantined username: nobody")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"safety_signals": {"automod_quarantined_username": true} } }""")
            .Expect(nobody.Or("the signal is ignored", Expect.Status(200)));

        // Step 5: the raw answer for the bot and for a human.
        scenario
            .Step("5.a", "the entry of the bot")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"user_id": {"or_query": [{{bot}}] } } }""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("members[0].member.user.id", Json.Is(bot))
                    .WithBody("members[0].join_source_type", Json.Is(0))
                    .Or("another join source", Expect.Status(200).WithBody("members[0].member.user.id", Json.Is(bot)))
            )
            .Observe("entry of the bot", "members[0]");

        scenario
            .Step("5.b", "the entry of $Second")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"user_id": {"or_query": [{{second}}] } } }""")
            .Expect(secondFound.WithBody("members[0].join_source_type", Json.Is(0)).Or("another join source", secondFound))
            .Observe("entry of the member", "members[0]");

        // Step 6: invalid bodies.
        scenario
            .Step("6.a", "a join date that is a word")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"after": {"guild_joined_at": "abc", "user_id": "1"} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("after.guild_joined_at", "BIGINT_TYPE_COERCE")
                    .Or("another error tree", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.b", "and_query is an array")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": []}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("and_query", "MODEL_TYPE_CONVERT")
                    .Or("another error tree", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.c", "a cursor without a user ID")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"after": {"guild_joined_at": 0} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("after.user_id", "BASE_TYPE_REQUIRED")
                    .Or("another error tree", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.d", "a term the fake does not know")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/members-search")
            .Json($$"""{"and_query": {"probe_unknown_term": {} } }""")
            .Expect(Expect.Status(200).Or("refused", Expect.Status(400).Code(50035)))
            .Observe("errors tree", "errors");
    }
}
