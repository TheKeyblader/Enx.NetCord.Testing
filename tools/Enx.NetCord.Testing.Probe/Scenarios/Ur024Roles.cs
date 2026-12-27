using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-024: guild roles, codes, positions and dispatches (M1-REST-08). The expectation of a step is what the fake does since
/// PAR-REST-15, which follows the partial answer of the point: <c>@everyone</c> cannot be deleted (400 <c>50028</c>) and moving
/// it is accepted without effect; a new role takes position 1 and no other role is renumbered; a guild holds 250 roles,
/// <c>@everyone</c> included, and the next one is 400 <c>30005</c>; deleting a role that a member carries dispatches
/// <c>GUILD_MEMBER_UPDATE</c> then <c>GUILD_ROLE_DELETE</c>; unreadable permissions are <c>NUMBER_TYPE_COERCE</c>, judged before
/// the role is looked up. Still open: an unknown ID in a batch of positions (404 <c>10011</c>, nothing applied), which needs
/// the own role of the bot above the roles the run moves. The 250 roles of step 3 are only created when <c>--steps</c> names
/// them: Discord gives about 250 role creations per 48 h and guild, refusals included.
/// </summary>
internal sealed class Ur024Roles : IProbeScenario
{
    private const int RoleLimit = 250;

    /// <inheritdoc />
    public string Id => "UR-024";

    /// <inheritdoc />
    public string Title => "Guild roles: codes, positions and dispatches";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var second = scenario.User("Second");
        var unknown = scenario.Unknown;
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers);

        scenario.CostsOf(
            Cost.Quota(
                "guild role creations",
                1,
                "about 250 role creations per 48 h and guild, refusals included; 2.a, 2.b, 7.a and 6.a if Discord accepts it"
            ),
            "2.a",
            "2.b",
            "6.a",
            "7.a"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "1.a and 1.b ask to delete and to move @everyone of $G1; 1.b has renumbered the other roles of $G1 (observed once): the positions of the roles below the bot's, read at 0.b, are put back by the cleanup, not by sweep if the run is killed; 5.a gives $Second a role of the run, which 5.b deletes"
            ),
            "1.a",
            "1.b",
            "4.b",
            "5.a",
            "5.b",
            "7.b"
        );
        scenario.Costs(
            Cost.Note(
                "put the own role of the bot at the top of the roles of $G1, at position 3 or higher: 0.b checks it, and without it 1.b, 4 and 7 are not sent"
            )
        );
        scenario.Deviation(
            "the roles of the run are named probe-ur024-…, so that sweep removes what an interrupted run leaves (the point's POST {} leaves the name new role)"
        );
        scenario.Deviation(
            "2: $G1 is not a guild of 3 roles: the positions are observed (2.a, 2.b, 2.c) and read against the list, not compared with a number of roles"
        );
        scenario.Deviation(
            "3 runs last and only with --steps 3 (its point is answered): 3.a creates roles until Discord refuses one, so it spends the role creations of two days; 3.b counts the roles of the full guild"
        );
        scenario.Deviation(
            "4: the role that is moved is one of the run, the unknown ID is the snowflake 1; its position is read before (4.a) and after (4.c)"
        );
        scenario.Deviation(
            "5: the role is carried by Users:Second (a member of $G1 with no role that matters: 5.c expects no role left); 0.a checks that the account is a member"
        );
        scenario.Deviation(
            "7: the positions that do not follow the IDs are made by the run: a third role, then a batch that puts the older role above the newer one"
        );
        scenario.Deviation("8 of the point needs no manual test and is not asked");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS)").Connect(bot);

        scenario
            .Step("0.a", "read the member $Second of the guild: the member that carries the role of step 5")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)))
            .Observe("roles of the member before the run", "roles");

        scenario
            .Step("0.b", "read the roles: the positions to put back, and the own role of the bot high enough to move roles")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .CaptureRolePositions(g1, scenario.Bot, out var positions)
            .CaptureIfMatched("[0].id", out var botAbove)
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Is(g1)).WithBody("$", Json.BotRoleAtLeast(scenario.Bot, 3)))
            .Observe("roles before the run", "$");

        // Step 1: @everyone.
        scenario
            .Step("1.a", "delete @everyone")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/roles/{g1}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50028)
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
                    .Or("unknown role", Expect.Status(404).Code(10011))
                    .Or("accepted", Expect.Status(204))
            )
            .Observe("error message", "message");

        scenario
            .Step("1.b", "move @everyone to position 3")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/roles")
            .Json($$"""[{"id": {{g1}}, "position": 3}]""")
            .Needs(positions, botAbove)
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/roles", $$"""{{new CapturedArray(positions)}}""")
            .Expect(
                Expect
                    .Status(200)
                    .Or("refused as for its deletion", Expect.Status(400).Code(50028))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("refused for lack of a permission", Expect.Status(400).Code(50013))
            )
            .Observe("error message", "message")
            // Its own window: a move Discord accepts dispatches updates that would otherwise fall into the window of 2.a.
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .Never("GUILD_ROLE_UPDATE")
                    .Or("the other roles are renumbered", other => other.InOrder(Dispatch.Named("GUILD_ROLE_UPDATE")))
            );

        scenario
            .Step("1.c", "read the roles: @everyone stays at position 0")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Is(g1)).WithBody("[0].position", Json.Is(0)))
            .Observe("roles after the move", "$");

        // Step 2: the position of a new role.
        scenario
            .Step("2.a", "create a role")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur024-a-<run>"}""")
            .Capture("id", out var older)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/roles/{older}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("position", Json.Is(1))
                    .Or("another position", Expect.Status(200).WithBody("position", Json.Present))
            )
            .Observe("position of the first role", "position")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(Dispatch.Named("GUILD_ROLE_CREATE"))
                    .Never("GUILD_ROLE_UPDATE")
                    .Or("other roles are renumbered", other =>
                        other.InOrder(Dispatch.Named("GUILD_ROLE_CREATE"), Dispatch.Named("GUILD_ROLE_UPDATE"))
                    )
            );

        scenario
            .Step("2.b", "create a second role")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur024-b-<run>"}""")
            .Capture("id", out var carried)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/roles/{carried}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("position", Json.Is(1))
                    .Or("another position", Expect.Status(200).WithBody("position", Json.Present))
            )
            .Observe("position of the second role", "position")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(Dispatch.Named("GUILD_ROLE_CREATE"))
                    .Never("GUILD_ROLE_UPDATE")
                    .Or("other roles are renumbered", other =>
                        other.InOrder(Dispatch.Named("GUILD_ROLE_CREATE"), Dispatch.Named("GUILD_ROLE_UPDATE"))
                    )
            );

        scenario
            .Step("2.c", "read the roles and their positions")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Is(g1)))
            .Observe("roles after the two creations", "$");

        // Step 4: an unknown role in a batch of positions.
        scenario
            .Step("4.a", "read the first role of the run before the batch")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles/{older}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(older)))
            .Observe("position before the batch", "position");

        scenario
            .Step("4.b", "move a role that exists and one that does not, in one batch")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/roles")
            .Json($$"""[{"id": {{older}}, "position": 2}, {"id": {{unknown}}, "position": 1}]""")
            .Needs(botAbove)
            .Expect(
                Expect
                    .Status(404)
                    .Code(10011)
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("the unknown role is ignored", Expect.Status(200))
                    .Or("the role of the bot is too low", Expect.Status(400).Code(50013))
            )
            .Observe("error message", "message")
            .Observe("errors tree", "errors");

        scenario
            .Step("4.c", "read the role again: nothing is applied when the batch is refused")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles/{older}")
            .Needs(botAbove)
            .Expect(Expect.Status(200).WithBody("id", Json.Is(older)))
            .Observe("position after the batch", "position");

        // Step 5: deleting a role that a member carries.
        scenario
            .Step("5.a", "give the second role to the member")
            .Rest(HttpMethod.Put, $"/guilds/{g1}/members/{second}/roles/{carried}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => window.Scope(g1).InOrder(Dispatch.Named("GUILD_MEMBER_UPDATE")));

        scenario
            .Step("5.b", "delete the role the member carries")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/roles/{carried}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(
                        Dispatch.Named("GUILD_MEMBER_UPDATE").Where("user.id", Json.Is(second)),
                        Dispatch.Named("GUILD_ROLE_DELETE").Where("role_id", Json.Is(carried))
                    )
                    .Or("GUILD_ROLE_DELETE alone", other => other.InOrder(Dispatch.Named("GUILD_ROLE_DELETE")).Never("GUILD_MEMBER_UPDATE"))
                    .Or("the GUILD_MEMBER_UPDATE follows the deletion", other =>
                        other.InOrder(Dispatch.Named("GUILD_ROLE_DELETE"), Dispatch.Named("GUILD_MEMBER_UPDATE"))
                    )
            );

        scenario
            .Step("5.c", "read the member: the deleted role is gone from its roles")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(second))
                    .WithBody("roles[0]", Json.Absent)
                    .Or("the member carries other roles (read them)", Expect.Status(200).WithBody("roles[0]", Json.Present))
            )
            .Observe("roles after the deletion", "roles");

        scenario.Step("5.disconnect", "close the Gateway connection").Disconnect(bot);

        // Step 6: unreadable permissions.
        scenario
            .Step("6.a", "create a role whose permissions are a word")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur024-p-<run>", "permissions": "abc"}""")
            .CaptureIfCreated("id", out var unexpected)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/roles/{unexpected}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("permissions", "NUMBER_TYPE_COERCE", "Value \"abc\" is not int.")
                    .Or("same code, another message", Expect.Status(400).Code(50035).FieldError("permissions", "NUMBER_TYPE_COERCE"))
                    .Or("another code on the permissions", Expect.Status(400).Code(50035).FieldErrorPresent("permissions"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.b", "patch a role that does not exist with permissions that are a word")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/roles/{unknown}")
            .Json($$"""{"permissions": "abc"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("permissions", "NUMBER_TYPE_COERCE")
                    .Or("the role is looked up first", Expect.Status(404).Code(10011))
                    .Or("a form error with another code", Expect.Status(400).Code(50035).FieldErrorPresent("permissions"))
            )
            .Observe("errors tree", "errors");

        // Step 7: the order of the list when the positions do not follow the IDs.
        scenario
            .Step("7.a", "create a third role")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur024-c-<run>"}""")
            .Capture("id", out var newer)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/roles/{newer}")
            .Expect(Expect.Status(200).WithBody("position", Json.Present))
            .Observe("position of the third role", "position");

        scenario
            .Step("7.b", "put the older role above the newer one")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/roles")
            .Json($$"""[{"id": {{older}}, "position": 2}, {"id": {{newer}}, "position": 1}]""")
            .Needs(positions, botAbove)
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/roles", $$"""{{new CapturedArray(positions)}}""")
            .Expect(Expect.Status(200))
            .Observe("answer of the batch", "$");

        scenario
            .Step("7.c", "list the roles: the order is read from the answer (the fake: the order of the IDs, @everyone first)")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Needs(botAbove)
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Is(g1)))
            .Observe("roles whose positions do not follow the IDs", "$");

        // Step 3, last and on request: the limit of roles.
        scenario
            .Step("3.a", "create roles until Discord refuses one")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur024-n-<run>"}""")
            .Times(RoleLimit)
            .CaptureEach("id", out var filled)
            .CleanupEach(HttpMethod.Delete, role => $"/guilds/{g1}/roles/{role}")
            .Expect(Expect.Status(200))
            .UntilRefused(
                Expect
                    .Status(400)
                    .Code(30005)
                    .WithBody("message", Json.Is("Maximum number of server roles reached (250)"))
                    .Or("same code, another message", Expect.Status(400).Code(30005))
            )
            .OnRequest()
            .Costs(
                Cost.Quota("guild role creations", RoleLimit, "up to the 250 roles of $G1: the creations of about 48 h, refusals included"),
                Cost.Destructive("3.a fills $G1 up to its 250 roles with roles named probe-ur024-n-…, all deleted by the cleanup")
            );

        scenario
            .Step("3.b", "count the roles of the full guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .OnRequest()
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[249].id", Json.Present)
                    .WithBody("[250]", Json.Absent)
                    .Or("@everyone does not count: 251 roles", Expect.Status(200).WithBody("[250].id", Json.Present))
            );
    }
}
