using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-027: guild bans, events, codes and pagination (M1-REST-09). The expectation of a step is the hypothesis of the point, which the
/// fake follows: a ban publishes <c>GUILD_MEMBER_REMOVE</c> then <c>GUILD_BAN_ADD</c>; lifting the ban of a user who is not banned is
/// 404 <c>10026</c>; banning a banned user again is 204 with the new reason and no second <c>GUILD_BAN_ADD</c>; a <c>bulk-ban</c> that
/// bans nobody, an empty list included, is 500 <c>500000</c>; <c>before</c> gives the closest bans under the cursor in ascending order
/// and wins over <c>after</c>; adding a banned user as a member is 403 <c>40007</c> before the token is read. The run bans
/// <c>Users:OtherBot</c> (not a member: the ban is lifted at the end and nothing is left) and, last, <c>Users:Second</c> (a member: the
/// ban is lifted but the account is out of <c>$G1</c>).
/// </summary>
internal sealed class Ur027Bans : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-027";

    /// <inheritdoc />
    public string Title => "Guild bans: events, codes and pagination";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var second = scenario.User("Second");
        var otherBot = scenario.User("OtherBot");
        var unknown = scenario.Unknown;
        var bot = scenario.Gateway(
            "bot",
            GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildModeration | GatewayIntents.GuildMessages
        );

        scenario.CostsOf(
            Cost.Destructive(
                "1.a BANS $Second from $G1 and purges the messages $Second wrote in the last hour in every channel of $G1, which are not restored: the cleanup lifts the ban, but the account is no longer a member and its roles are lost. Invite it again by hand; --steps 0,2,3,4,5,7,8,9 leaves steps 1 and 6 out"
            ),
            "1.a"
        );
        scenario.CostsOf(
            Cost.Destructive("3 and 5 ban $OtherBot (not a member of $G1) and the cleanup lifts the ban"),
            "3.a",
            "3.b",
            "5.a",
            "5.b"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "2 and the cleanups of 1, 3 and 5 lift bans: 0.a and 0.b stop the run when $OtherBot or $Second is already banned, and are added to every selection"
            ),
            "1.a",
            "2",
            "3.a",
            "3.b",
            "5.a",
            "5.b"
        );
        scenario.Deviation(
            "A of the point is Users:Second (a member of $G1) in step 1 and Users:OtherBot (not a member) in steps 3, 5 and 7; D, the user who is not banned, is Users:OtherBot before step 3"
        );
        scenario.Deviation(
            "1 runs after 7 and 6 after 1: banning a member cannot be undone by the tool, so those two come last and can be left out"
        );
        scenario.Deviation(
            "the order of the bans of other accounts than those of the run is not conclusive: the journal writes no ID of a third party"
        );
        scenario.Deviation(
            "1: the messages of $Second that the ban purges cannot be posted by the tool (1.b); 1.a expects the two events of the ban and tolerates the deletions a message posted by hand before the run would cause"
        );
        scenario.Deviation(
            "4: a ban of the bot or of the owner is refused by amendment 15F, 4 of ADR 0015; the guard reads the user_ids of a bulk ban too, and only lets them name the configured test accounts other than the operator, and the sentinel 1"
        );
        scenario.Deviation(
            "6: the tool can only make two bans (the point asks for five), so the ascending order of a page before a cursor shows only if $G1 already holds older bans; 6.d is added"
        );
        scenario.Deviation("7 sends the invalid token only: the tool has no OAuth2 access token (7.b)");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS, GUILD_MODERATION, GUILD_MESSAGES)").Connect(bot);

        // The run lifts every ban of these two accounts, so it only goes on when neither is banned yet (ADR 0015 (7)).
        scenario
            .Step("0.a", "check that $OtherBot is not banned")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans/{otherBot}")
            .Expect(Expect.Status(404).Code(10026).Or("the account is already banned", Expect.Status(200)))
            .Precondition();

        scenario
            .Step("0.b", "check that $Second is not banned")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans/{second}")
            .Expect(Expect.Status(404).Code(10026).Or("the account is already banned", Expect.Status(200)))
            .Precondition();

        scenario
            .Step("0.c", "read the member $Second: its roles, to give them back by hand")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)))
            .Observe("roles before the run", "roles");

        // Step 2: lifting a ban that does not exist.
        scenario
            .Step("2", "lift the ban of a user who is not banned")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/bans/{otherBot}")
            .Expect(Expect.Status(404).Code(10026).Or("answered like a success", Expect.Status(204)))
            .Observe("error message", "message");

        // Step 3: a second ban.
        scenario
            .Step("3.a", "ban a user who is not a member, with a reason")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/bans/{otherBot}")
            .Header("X-Audit-Log-Reason", "test")
            .Json($$"""{}""")
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/bans/{otherBot}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window.Scope(g1).InOrder(Dispatch.Named("GUILD_BAN_ADD").Where("user.id", Json.Is(otherBot))).Never("GUILD_MEMBER_REMOVE")
            );

        scenario
            .Step("3.b", "ban the same user again with another reason")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/bans/{otherBot}")
            .Header("X-Audit-Log-Reason", "other")
            .Json($$"""{}""")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .Never("GUILD_BAN_ADD")
                    .Or("a second GUILD_BAN_ADD", other => other.InOrder(Dispatch.Named("GUILD_BAN_ADD")))
            );

        scenario
            .Step("3.c", "read the ban: the reason of the second one")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans/{otherBot}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(otherBot))
                    .WithBody("reason", Json.Is("other"))
                    .Or("the first reason is kept", Expect.Status(200).WithBody("reason", Json.Is("test")))
            )
            .Observe("reason", "reason");

        // Step 4: the bot and the owner.
        scenario
            .Step("4", "ban the bot and the owner, alone and in a bulk ban")
            .NotAutomated(
                "refused by amendment 15F, 4 of ADR 0015: if Discord accepted a ban of the bot, only a human could lift it and the bot would have to be invited again, and the owner is not a target either; a human sends PUT /guilds/$G1/bans/$APP, then the owner's with another administrator's token, then both in a bulk-ban, with no run in progress; the intended result is 403 50013 twice, then both in failed_users"
            );

        // Step 5: a bulk ban that bans nobody.
        scenario
            .Step("5.a", "bulk ban of an empty list")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/bulk-ban")
            .Json($$"""{"user_ids": []}""")
            .Expect(
                Expect
                    .Status(500)
                    .Code(500000)
                    .Or("an empty success", Expect.Status(200))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("the same code with another status", Expect.Status(400).Code(500000))
            )
            .Observe("answer", "$");

        scenario
            .Step("5.b", "bulk ban of a banned user and of a user that does not exist")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/bulk-ban")
            .Json($$"""{"user_ids": [{{otherBot}}, {{unknown}}]}""")
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/bans/{otherBot}")
            .Expect(
                Expect
                    .Status(500)
                    .Code(500000)
                    .Or("a success that lists them as failed", Expect.Status(200))
                    .Or("the same code with another status", Expect.Status(400).Code(500000))
            )
            .Observe("answer", "$");

        // Step 7: adding a banned user.
        scenario
            .Step("7.a", "add a banned user as a member with an access token that is not valid")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{otherBot}")
            .Json($$"""{"access_token": "x"}""")
            // Only a response that carries the member Discord just added registers the kick (a ban that did not take).
            .CaptureIfCreated("user.id", out var added)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/members/{added}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(40007)
                    .Or("the token is read first", Expect.Status(403).Code(50025))
                    .Or("a form error", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");

        scenario
            .Step("7.b", "add a banned user as a member with a valid access token")
            .NotAutomated("the tool has no OAuth2 access token; the intended result is 403 40007 again");

        // Step 1, after 7: the ban of a member.
        scenario
            .Step("1.a", "ban a member, purging an hour of messages, with a reason")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/bans/{second}")
            .Header("X-Audit-Log-Reason", "test")
            .Json($$"""{"delete_message_seconds": 3600}""")
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/bans/{second}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(
                        Dispatch.Named("GUILD_MEMBER_REMOVE").Where("user.id", Json.Is(second)),
                        Dispatch.Named("GUILD_BAN_ADD").Where("user.id", Json.Is(second))
                    )
                    .Or("GUILD_BAN_ADD comes first", other =>
                        other.InOrder(
                            Dispatch.Named("GUILD_BAN_ADD").Where("user.id", Json.Is(second)),
                            Dispatch.Named("GUILD_MEMBER_REMOVE").Where("user.id", Json.Is(second))
                        )
                    )
            );

        scenario
            .Step("1.b", "the deletion events of the purge")
            .NotAutomated(
                "the messages the point purges are posted by $Second (two in a channel, one in another) and by another member: human gestures (MP-04B); the intended dispatches, after the two of the ban, are MESSAGE_DELETE_BULK for the channel with two messages and MESSAGE_DELETE for the one with a single one"
            )
            .ExpectDispatches(bot, window =>
                window.Scope(g1).InOrder(Dispatch.Named("MESSAGE_DELETE_BULK"), Dispatch.Named("MESSAGE_DELETE"))
            );

        scenario
            .Step("1.c", "read the ban of the member: the reason of the header")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans/{second}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)).WithBody("reason", Json.Is("test")));

        // Step 6: the pages of the list, with the two bans of the run.
        scenario
            .Step("6.a", "list the bans: the cursors of the next steps")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans")
            .Capture("[0].user.id", out var low)
            .Capture("[1].user.id", out var high)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[1].user.username", Json.Present)
                    .Or("less than two bans", Expect.Status(200).WithBody("[1]", Json.Absent))
            )
            .Observe("bans", "$");

        scenario
            .Step("6.b", "bans before the second one, one per page")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans")
            .Query("before", high)
            .Query("limit", "1")
            .Expect(Expect.Status(200).WithBody("[0].user.id", Json.Is(low)).WithBody("[1]", Json.Absent));

        scenario
            .Step("6.c", "bans before the second one and after the first one: before wins")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans")
            .Query("before", high)
            .Query("after", low)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].user.id", Json.Is(low))
                    .Or("both apply: nothing is between", Expect.Status(200).WithBody("[0]", Json.Absent))
                    .Or("after wins", Expect.Status(200).WithBody("[0].user.id", Json.Is(high)))
            );

        scenario
            .Step("6.d", "bans after the first one, one per page")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/bans")
            .Query("after", low)
            .Query("limit", "1")
            .Expect(Expect.Status(200).WithBody("[0].user.id", Json.Is(high)));

        // Step 8: the two delete_message fields.
        scenario
            .Step("8", "both delete_message_seconds and delete_message_days, on messages five hours old")
            .NotAutomated(
                "needs messages of another member posted five hours before the run (MP-04B); a human sends PUT /guilds/$G1/bans/<B> {\"delete_message_seconds\":60,\"delete_message_days\":7}: the intended result is that only the last 60 seconds are deleted"
            );

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }
}
