using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-025: the guilds of the current user, their pagination, leaving a guild and the current member route (M1-REST-10). The
/// expectation of a step is the hypothesis of the point, which the fake follows: <c>before</c> alone answers the closest guilds under
/// the cursor in <b>descending</b> order (NetCord takes the last item as the next cursor), <c>after</c> and <c>before</c> with
/// <c>after</c> answer in ascending order, the page size is 200 by default and 200 at most; leaving a guild the bot is not in is 404
/// <c>10004</c>; <c>GET /users/@me/guilds/{id}/member</c> with a bot token is 401; leaving dispatches <c>GUILD_DELETE</c> then
/// <c>GUILD_MEMBER_REMOVE</c>. Step 5 makes the bot leave <c>$G3</c>, a guild kept for that, for good: it is the last one, so that
/// <c>--steps</c> can leave it out.
/// </summary>
internal sealed class Ur025CurrentUserGuilds : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-025";

    /// <inheritdoc />
    public string Title => "Current user guilds: pagination, leaving and the current member";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g2 = scenario.GuildWithoutBot("G2");
        var g3 = scenario.Guild("G3");
        var unknown = scenario.Unknown;
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers);

        scenario.CostsOf(
            Cost.Destructive(
                "5.a makes the bot LEAVE $G3: the tool cannot bring it back. Re-invite it by hand before UR-025 is run again; --steps 0,1,2,3,4,6,7 leaves step 5 out"
            ),
            "5.a"
        );
        scenario.Deviation(
            "0.a reads the first three guilds of the bot (the bot must be in three at least); 1 takes its cursors from them"
        );
        scenario.Deviation("1.b and 1.c are added from hypothesis 2: before with after, then after alone");
        scenario.Deviation(
            "2: a bot in less than 200 guilds cannot show the largest page: 2.b adds a limit of 201, which the fake refuses"
        );
        scenario.Deviation(
            "3: an application can no longer create a guild (change log of 2025-07-15), so a guild the bot owns cannot be prepared: a human step, kept when an old bot-owned guild exists"
        );
        scenario.Deviation("4.b is added: a guild that does not exist (the snowflake 1)");
        scenario.Deviation(
            "5: the bot leaves $G3, a guild kept for that, not $G1: nothing in the step needs $G1, where the other scenarios run"
        );
        scenario.Deviation("5 runs last, after 6 and 7: leaving a guild cannot be undone by the tool");
        scenario.Deviation("7: the expulsion is a moderator's gesture in another guild (MP-04B)");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS)").Connect(bot);

        scenario
            .Step("0.a", "list the guilds of the bot: the cursors of step 1")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Query("limit", "3")
            .Capture("[0].id", out var first)
            .Capture("[1].id", out var second)
            .Capture("[2].id", out var third)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[2].name", Json.Present)
                    .Or("the bot is in less than three guilds", Expect.Status(200).WithBody("[2]", Json.Absent))
            );

        // Step 1: the order of the pages.
        scenario
            .Step("1.a", "before the third guild, two per page")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Query("before", third)
            .Query("limit", "2")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(second))
                    .WithBody("[1].id", Json.Is(first))
                    .Or(
                        "ascending pages (NetCord's Before pagination would be wrong on this route)",
                        Expect.Status(200).WithBody("[0].id", Json.Is(first)).WithBody("[1].id", Json.Is(second))
                    )
            )
            .Observe("first of the page", "[0].id")
            .Observe("second of the page", "[1].id");

        scenario
            .Step("1.b", "before the third guild and after the first one")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Query("before", third)
            .Query("after", first)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(second))
                    .WithBody("[1]", Json.Absent)
                    .Or("after is ignored", Expect.Status(200).WithBody("[1].id", Json.Present))
            );

        scenario
            .Step("1.c", "after the first guild, two per page")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Query("after", first)
            .Query("limit", "2")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(second))
                    .WithBody("[1].id", Json.Is(third))
                    .Or("descending", Expect.Status(200).WithBody("[0].id", Json.Is(third)).WithBody("[1].id", Json.Is(second)))
            );

        // Step 2: the largest page.
        scenario
            .Step("2.a", "list the guilds without a limit")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Is(first)).WithBody("[200]", Json.Absent));

        scenario
            .Step("2.b", "list the guilds with a limit of 201")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Query("limit", "201")
            .Expect(Expect.Status(400).Code(50035).FieldErrorPresent("limit").Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        // Step 3: a guild the bot owns.
        scenario
            .Step("3", "leave a guild the bot owns")
            .NotAutomated(
                "an application can no longer create a guild, so the tool has no guild the bot owns to name; with an old one, a human sends DELETE /users/@me/guilds/<it>: the intended result is 400 50055 (Invalid Guild)"
            );

        // Step 4: a guild the bot is not in.
        scenario
            .Step("4.a", "leave a guild the bot is not in")
            .Rest(HttpMethod.Delete, $"/users/@me/guilds/{g2}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10004)
                    .Or("access refused like a sub-resource", Expect.Status(403).Code(50001))
                    .Or("the bot was in the guild and left it", Expect.Status(204))
            )
            .Observe("error message", "message");

        scenario
            .Step("4.b", "leave a guild that does not exist")
            .Rest(HttpMethod.Delete, $"/users/@me/guilds/{unknown}")
            .Expect(Expect.Status(404).Code(10004))
            .Observe("error message", "message");

        // Step 6 (before 5: the bot is still a member of $G1).
        scenario
            .Step("6", "read the current member of the guild with the bot token")
            .Rest(HttpMethod.Get, $"/users/@me/guilds/{g1}/member")
            .Expect(
                Expect
                    .Status(401)
                    .Code(0)
                    .Or("missing access (fauxcord)", Expect.Status(403).Code(50001))
                    .Or("the route answers a bot", Expect.Status(200))
            )
            .Observe("error message", "message");

        // Step 7: a moderator expels the bot from another guild.
        scenario
            .Step("7", "a moderator kicks the bot from another guild")
            .NotAutomated("a human gesture in a third guild (MP-04B); the intended dispatches are the ones of a voluntary leave")
            .ExpectDispatches(bot, window =>
                window.InOrder(
                    Dispatch.Named("GUILD_DELETE").Where("unavailable", Json.Absent),
                    Dispatch.Named("GUILD_MEMBER_REMOVE").Where("user.id", Json.Is(scenario.Bot))
                )
            );

        // Step 5, last: the bot leaves $G3.
        scenario
            .Step("5.a", "leave $G3")
            .Rest(HttpMethod.Delete, $"/users/@me/guilds/{g3}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g3)
                    .InOrder(
                        Dispatch.Named("GUILD_DELETE").Where("id", Json.Is(g3)).Where("unavailable", Json.Absent),
                        Dispatch.Named("GUILD_MEMBER_REMOVE").Where("user.id", Json.Is(scenario.Bot))
                    )
                    .Or("GUILD_MEMBER_REMOVE comes first", other =>
                        other.InOrder(Dispatch.Named("GUILD_MEMBER_REMOVE"), Dispatch.Named("GUILD_DELETE"))
                    )
                    .Or("no GUILD_MEMBER_REMOVE for the bot", other =>
                        other.InOrder(Dispatch.Named("GUILD_DELETE")).Never("GUILD_MEMBER_REMOVE")
                    )
            );

        scenario
            .Step("5.b", "read the guild that was left")
            .Rest(HttpMethod.Get, $"/guilds/{g3}")
            .Expect(Expect.Status(404).Code(10004).Or("access refused like a sub-resource", Expect.Status(403).Code(50001)));

        scenario
            .Step("5.c", "read the channels of the guild that was left")
            .Rest(HttpMethod.Get, $"/guilds/{g3}/channels")
            .Expect(Expect.Status(403).Code(50001).Or("the guild is hidden", Expect.Status(404).Code(10004)));

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }
}
