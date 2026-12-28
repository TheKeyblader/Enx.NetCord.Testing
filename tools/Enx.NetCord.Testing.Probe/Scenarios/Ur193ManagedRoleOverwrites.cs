using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-193: the managed role of a bot and the overwrites of a channel (ADR 0019 § 3 to § 5; hypotheses H5, H6, H7, H10, H12 and H15 of
/// <c>rest-validation.md</c>). The expectation of a step is what the ADR has the fake do. The managed role that steps 1 and 2 try to
/// delete is the one of <c>$OtherBot</c>, which the user invites and removes: a deletion of the bot's own, were it accepted, would
/// leave the run unable to clean up.
/// </summary>
internal sealed class Ur193ManagedRoleOverwrites : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-193";

    /// <inheritdoc />
    public string Title => "Permissions: managed role of a bot and overwrites";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var second = scenario.User("Second");
        var otherBot = scenario.User("OtherBot");
        var unknown = scenario.Unknown;
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers);

        var channel = scenario.TempTextChannel(g1, "ur193", replaces: "CH1");
        var target = scenario.TempRole(g1, "ur193-target");

        var invited = scenario.UndoByHand("remove $OtherBot from $G1 (Members, then Kick): the run had you invite it", first: true);

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS)").Connect(bot);

        var botRole = OwnRole(scenario, "0.a", g1);
        scenario
            .Step("0.b", "guard: the role of the bot is at position 2 or higher")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Expect(Expect.Status(200).WithBody("$", Json.BotRoleAtLeast(scenario.Bot, 2)))
            .Precondition()
            .Observe("roles before the run", "$");

        Overwrites(scenario, g1, unknown, channel, target);
        Category(scenario, bot, g1, target);
        DeletedRole(scenario, bot, g1, second, channel);
        NonMember(scenario, g1, otherBot, channel);
        ManagedRole(scenario, bot, g1, second, otherBot, botRole, target, invited);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 1, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has Manage Roles and Manage Channels, one role at position 2 or higher; $Second is a member of $G1 below the bot; $OtherBot (another bot application of yours) is NOT in $G1 and you have the invite link of its application"
            )
        );
        scenario.CostsOf(Cost.Quota("guild role creations", 1, "about 250 per 48 h"), "6.a");
        scenario.CostsOf(Cost.Quota("channels-create", 1, "a category and a channel in it"), "5.a", "5.b");
        scenario.Deviation(
            "1 and 2: the managed role is the one of $OtherBot, invited by you with permissions=1024 (View Channels: any non-zero value makes a managed role) instead of 8, then invited again with permissions=0; the run's bot never tries to delete its own role"
        );
        scenario.Deviation("2.a, 2.b: the role is given to and removed from $Second, who does not carry it at first");
        scenario.Deviation("3.c uses $OtherBot before it is invited, as a user that exists and is not a member");
        scenario.Deviation(
            "the order of the run is 3.a, 3.b and 4 to 6, then 3.0 and 3.c (which need $OtherBot absent), then 1 and 2, which need four gestures: --steps 0,1,2 runs them alone"
        );
    }

    private static void Overwrites(ScenarioBuilder scenario, Ref guild, Ref unknown, Ref channel, Ref target)
    {
        scenario
            .Step("3.a", "overwrite for a role that does not exist")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{unknown}")
            .Json($$"""{"type": 0, "deny": "2048"}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/permissions/{unknown}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10011)
                    .Or("accepted", Expect.Status(204))
                    .Or("unknown overwrite", Expect.Status(404).Code(10009))
                    .Or("a form error", Expect.Status(400).Code(50035))
            );
        scenario
            .Step("3.b", "overwrite for a user that does not exist")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{unknown}")
            .Json($$"""{"type": 1, "deny": "2048"}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/permissions/{unknown}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10013)
                    .Or("accepted", Expect.Status(204))
                    .Or("unknown member", Expect.Status(404).Code(10007))
                    .Or("a form error", Expect.Status(400).Code(50035))
            );
        scenario
            .Step("4", "delete an overwrite that is not there")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/permissions/{target}")
            .Expect(Expect.Status(404).Code(10009).Or("accepted", Expect.Status(204)));
    }

    // A precondition holds back every step after it: these come last before the steps that need $OtherBot absent too.
    private static void NonMember(ScenarioBuilder scenario, Ref guild, Ref otherBot, Ref channel)
    {
        scenario
            .Step("3.0", "$OtherBot is not a member of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{otherBot}")
            .Expect(Expect.Status(404).Code(10007).Or("it is a member", Expect.Status(200)))
            .Precondition("3.c");
        scenario
            .Step("3.c", "overwrite for a user who is not a member")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{otherBot}")
            .Json($$"""{"type": 1, "deny": "2048"}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/permissions/{otherBot}")
            .Expect(
                Expect.Status(204).Or("unknown member", Expect.Status(404).Code(10007)).Or("unknown user", Expect.Status(404).Code(10013))
            );
    }

    private static void Category(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref target)
    {
        scenario
            .Step("5.a", "create a category with an overwrite that denies SEND_MESSAGES to the role of the run")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(
                $$"""{"name": "probe-ur193-category-<run>", "type": 4, "permission_overwrites": [{"id": {{target}}, "type": 0, "deny": "2048"}]}"""
            )
            .Capture("id", out var category)
            .Cleanup(HttpMethod.Delete, $"/channels/{category}")
            .Expect(Expect.Status(201));
        scenario
            .Step("5.b", "create a channel in it without permission_overwrites")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur193-child-<run>", "type": 0, "parent_id": {{category}} }""")
            .Capture("id", out var child)
            .Cleanup(HttpMethod.Delete, $"/channels/{child}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("permission_overwrites[0].id", Json.Is(target))
                    .WithBody("permission_overwrites[0].deny", Json.Is("2048"))
                    .Or("no overwrite is copied", Expect.Status(201).WithBody("permission_overwrites[0]", Json.Absent))
            );
        scenario
            .Step("5.c", "change the overwrite of the category (VIEW_CHANNEL and SEND_MESSAGES)")
            .Rest(HttpMethod.Put, $"/channels/{category}/permissions/{target}")
            .Json($$"""{"type": 0, "deny": "3072"}""")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(
                        Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(category)),
                        Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(child))
                    )
                    .Or("the channel first, then its category", other =>
                        other.InOrder(
                            Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(child)),
                            Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(category))
                        )
                    )
                    .Or("the category alone is updated", other =>
                        other
                            .InOrder(Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(category)))
                            .Never(Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(child)))
                    )
            );
        scenario
            .Step("5.d", "read the channel: it follows the category")
            .Rest(HttpMethod.Get, $"/channels/{child}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("permission_overwrites[0].deny", Json.Is("3072"))
                    .Or("it keeps its own", Expect.Status(200).WithBody("permission_overwrites[0].deny", Json.Is("2048")))
            )
            .Observe("overwrites of the channel", "permission_overwrites");
    }

    private static void DeletedRole(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref second, Ref channel)
    {
        scenario
            .Step("6.a", "create a role")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/roles")
            .Json($$"""{"name": "probe-ur193-carried-<run>", "permissions": "0"}""")
            .Capture("id", out var carried)
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/roles/{carried}")
            .Expect(Expect.Status(200));
        scenario
            .Step("6.b", "give it to $Second")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{second}/roles/{carried}")
            .Expect(Expect.Status(204));
        scenario
            .Step("6.c", "give it an overwrite of the channel")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{carried}")
            .Json($$"""{"type": 0, "deny": "2048"}""")
            .Expect(Expect.Status(204));
        scenario
            .Step("6.d", "delete the role that a member and an overwrite carry")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/roles/{carried}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(
                        Dispatch.Named("GUILD_MEMBER_UPDATE").Where("user.id", Json.Is(second)),
                        Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(channel)),
                        Dispatch.Named("GUILD_ROLE_DELETE").Where("role_id", Json.Is(carried))
                    )
                    .Or("no CHANNEL_UPDATE", other =>
                        other.InOrder(Dispatch.Named("GUILD_MEMBER_UPDATE"), Dispatch.Named("GUILD_ROLE_DELETE")).Never("CHANNEL_UPDATE")
                    )
                    .Or("the CHANNEL_UPDATE comes first", other =>
                        other.InOrder(
                            Dispatch.Named("CHANNEL_UPDATE"),
                            Dispatch.Named("GUILD_MEMBER_UPDATE"),
                            Dispatch.Named("GUILD_ROLE_DELETE")
                        )
                    )
                    .Or("GUILD_ROLE_DELETE comes first", other =>
                        other.InOrder(Dispatch.Named("GUILD_ROLE_DELETE"), Dispatch.Named("CHANNEL_UPDATE"))
                    )
            );
        scenario
            .Step("6.e", "read the channel: the overwrite of the deleted role is gone")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(channel)))
            .Observe("overwrites after the deletion", "permission_overwrites");
    }

    private static void ManagedRole(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref second,
        Ref otherBot,
        Ref botRole,
        Ref target,
        ManualUndo invited
    )
    {
        scenario
            .Step("1.0", "guard: $OtherBot is not a member before you invite it")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{otherBot}")
            .Expect(Expect.Status(404).Code(10007))
            .Precondition("1", "2");
        scenario
            .Step("1.a", "you invite $OtherBot with a permission")
            .Human(
                $"invite the application of $OtherBot into $G1 with the scope bot and permissions=1024 (View Channels), and authorize it",
                HumanCompletion.Event(Dispatch.Named("GUILD_ROLE_CREATE").Where("role.tags.bot_id", Json.Is(otherBot))).On(bot)
            )
            .Capture("role.id", out var managed)
            .Leaves(invited)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(
                        Dispatch
                            .Named("GUILD_ROLE_CREATE")
                            .Where("role.managed", Json.Is(true))
                            .Where("role.tags.bot_id", Json.Is(otherBot))
                            .Observing("role.permissions", "role.position", "role.tags")
                    )
            );
        scenario
            .Step("1.b", "read the roles: the managed role is below the bot's (its name in the journal against the bot's)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(managed)
            .CaptureIfMatched("[0].id", out var below)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.RoleAbove(botRole, managed))
                    .Or("the invited role is not below the bot's: 2 is not sent for it", Expect.Status(200))
            )
            .Observe("roles with the invited bot", "$");

        scenario
            .Step("2.a", "give the managed role to $Second")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{second}/roles/{managed}")
            .Needs(managed, below, target)
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{second}/roles/{managed}")
            .Expect(Expect.Status(403).Code(50013).Or("accepted", Expect.Status(204)))
            .Observe("error message", "message");
        scenario
            .Step("2.b", "remove it from $Second, who does not carry it")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{second}/roles/{managed}")
            .Needs(managed, below, target)
            .Expect(Expect.Status(403).Code(50013).Or("nothing to change is accepted", Expect.Status(204)));
        scenario
            .Step("2.c", "give it to $OtherBot, who carries it already")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{otherBot}/roles/{managed}")
            .Needs(managed, below, target)
            .Expect(Expect.Status(403).Code(50013).Or("nothing to change is accepted", Expect.Status(204)));
        scenario
            .Step("2.d", "remove it from $OtherBot, who carries it")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{otherBot}/roles/{managed}")
            .Needs(managed, below, target)
            .Expect(Expect.Status(403).Code(50013).Or("accepted", Expect.Status(204)));
        scenario
            .Step("2.e", "give the bot its own managed role, which it carries already")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{scenario.Bot}/roles/{botRole}")
            .Needs(botRole, target)
            .Expect(Expect.Status(403).Code(50013).Or("nothing to change is accepted", Expect.Status(204)));
        scenario
            .Step("2.f", "delete the managed role of $OtherBot, below the bot's")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/roles/{managed}")
            .Needs(managed, below, target)
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("another refusal of the managed role", Expect.Status(400))
                    .Or("deleted", Expect.Status(204))
            )
            .Observe("error message", "message");

        scenario
            .Step("1.c", "you remove $OtherBot")
            .Human(
                $"remove $OtherBot from $G1 (Members, then Kick)",
                HumanCompletion.Event(Dispatch.Named("GUILD_ROLE_DELETE").Where("role_id", Json.Is(managed))).On(bot)
            )
            .Capture("role_id", out var removed)
            .Undoes(invited);
        scenario
            .Step("1.d", "you invite $OtherBot with permissions=0")
            .Human(
                $"invite the application of $OtherBot into $G1 again, with the scope bot and permissions=0, authorize it, then press Enter",
                HumanCompletion.Enter()
            )
            .Leaves(invited);
        scenario
            .Step("1.e", "read $OtherBot: no role")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{otherBot}")
            // Still a member from 1.a, it would be read with the role of the first invitation.
            .Needs(removed)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(otherBot))
                    .WithBody("roles[0]", Json.Absent)
                    .Or("it has a managed role all the same", Expect.Status(200).WithBody("roles[0]", Json.Present))
            );
        scenario
            .Step("1.f", "you remove $OtherBot again")
            .Human($"remove $OtherBot from $G1 (Members, then Kick), then press Enter", HumanCompletion.Enter());
        scenario
            .Step("1.g", "check that $OtherBot is gone")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{otherBot}")
            .Expect(Expect.Status(404).Code(10007))
            .Undoes(invited);
    }
}
