using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-212: the edge cases of the channel overwrites (hypotheses HO6 to HO10 of <c>rest-validation.md</c>). The bot denies itself a
/// voice permission by an overwrite on a temporary channel; <c>CONNECT</c> is denied to a temporary role the run gives to the bot
/// and takes back first, since a denied <c>CONNECT</c> also takes the right to delete the channel. The voice steps move and mute
/// <c>$Second</c> only.
/// </summary>
internal sealed class Ur212OverwriteEdgeCases : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-212";

    /// <inheritdoc />
    public string Title => "Permissions: edge cases of the channel overwrites";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var second = scenario.User("Second");
        var operatorUser = scenario.User("Operator");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates);
        var plain = scenario.TempRole(g1, "ur212");
        var mute = scenario.TempRole(g1, "ur212-connect");

        DeclareCostsAndDeviations(scenario);

        var manageRolesOff = scenario.UndoByHand(
            "turn Manage Roles back on for the role of the bot in $G1, Save Changes, then run sweep twice",
            first: true
        );
        var foreignOverwrite = scenario.UndoByHand(
            "remove the @everyone \"Embed Links\" deny you set on a channel of $G2 for UR-212 (Edit Channel > Permissions)"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_VOICE_STATES)").Connect(bot);

        var botRole = OwnRole(scenario, "0.a", g1);
        scenario
            .Step("0.b", "guard: the bot is no administrator")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Needs(botRole)
            .Expect(
                NotGranted(botRole, g1, Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be refused", Expect.Status(200))
            )
            .Precondition();

        Forms(scenario, g1, operatorUser, plain);
        Voice(scenario, bot, g1, second, mute);
        LockPermissions(scenario, bot, g1, botRole, plain, manageRolesOff);
        WithoutBotUser(scenario, bot, operatorUser, foreignOverwrite);
        AdministratorOverwrite(scenario, bot, g1, botRole, second);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 2, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 9, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, and WITH View Channels, Manage Channels, Manage Roles, Send Messages, Connect, Mute Members and Move Members; $Second is a member of $G1 without any role and in no voice channel, and you control its client; you can edit the permissions of the channels of $G1. Step 4 is optional: Guilds:G2, a guild YOU administer where the application is authorized with applications.commands ALONE, without the bot, and where @everyone has Embed Links"
            )
        );
        scenario.CostsOf(Cost.Quota("application-command creates", 1, "200 per day per guild"), "4.a", "8.b", "8.c", "8.d");
        scenario.CostsOf(
            Cost.Destructive(
                "$Second is moved between two voice channels of the run and server muted then unmuted; if the run is killed, it can stay server muted: unmute it in $G1"
            ),
            "5.a",
            "5.0",
            "5.b"
        );
        scenario.CostsOf(
            Cost.Destructive("$Second gets Administrator in one temporary channel of $G1, until that channel is deleted"),
            "8.e"
        );
        scenario.CostsOf(
            Cost.Note("if the run stopped after 5.role, run sweep twice: the role of the run denies the bot the channel it would delete"),
            "5.role"
        );
        scenario.CostsOf(
            Cost.Note(
                "if the run is killed after 4.a, the command probe-ur212-here-… stays in $G2, which sweep does not read without the bot: authorize the bot there, run sweep, then remove it and authorize the application with applications.commands alone again"
            ),
            "4.a"
        );
        scenario.Deviation("the steps are played in the order 1, 2, 3, 5, 6, 7, 4, 8");
        scenario.Deviation("4: that you denied Embed Links to @everyone is not proven, the bot cannot read a channel of $G2");
        scenario.Deviation("8: if probe-ur212-zero is offered and used, nothing is recorded about probe-ur212-eight");
        scenario.Deviation("2.b is added: the control, a channel created in the same category without the field");
        scenario.Deviation(
            "5 and 6: 5.a (MUTE_MEMBERS denied) is played in $V1, then 6 moves $Second to $V2; 5.0 is added there, the control that the bot can mute $Second, before 5.b denies CONNECT"
        );
        scenario.Deviation("7: Manage Roles is removed from the role of the bot by you, as in UR-192, then given back");
        scenario.Deviation(
            "8: a bot without Administrator cannot write it in an overwrite, so you first allow its role Manage Permissions on the channel; the commands are searched by you, and the one you invoke says which are offered"
        );
    }

    // Steps 1 to 3.
    private static void Forms(ScenarioBuilder scenario, Ref guild, Ref operatorUser, Ref plain)
    {
        var channel = Channel(
            scenario,
            "0.c",
            "text channel for the overwrites without a type",
            guild,
            $$"""{"name": "probe-ur212-type-<run>", "type": 0}"""
        );
        scenario
            .Step("1.a", "PUT an overwrite without type for a role")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{plain}")
            .Json($$"""{"allow": "2048"}""")
            .Expect(Expect.Status(204).Or("type is required", Expect.Status(400).Code(50035)));
        scenario
            .Step("1.b", "PUT an overwrite without type for a member (the bot)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{scenario.Bot}")
            .Json($$"""{"allow": "2048"}""")
            .Expect(Expect.Status(204).Or("type is required", Expect.Status(400).Code(50035)));
        scenario
            .Step("1.c", "read the channel: the types that were deduced")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("permission_overwrites", Json.Item(plain, "type", Json.Is(0)))
                    .WithBody("permission_overwrites", Json.Item(scenario.Bot, "type", Json.Is(1)))
            )
            .Observe("overwrites", "permission_overwrites");

        var category = Channel(
            scenario,
            "0.d",
            "category with an overwrite of its own",
            guild,
            $$"""{"name": "probe-ur212-category-<run>", "type": 4, "permission_overwrites": [{"id": {{plain}}, "type": 0, "deny": "2048"}]}"""
        );
        scenario
            .Step("2.a", "create a channel in that category with permission_overwrites []")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur212-empty-<run>", "type": 0, "parent_id": {{category}}, "permission_overwrites": []}""")
            .Capture("id", out var empty)
            .Cleanup(HttpMethod.Delete, $"/channels/{empty}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("permission_overwrites", Json.CountAtMost(0))
                    .Or("the list of the category is copied", Expect.Status(201))
            )
            .Observe("overwrites", "permission_overwrites");
        scenario
            .Step("2.b", "control: create a channel in that category without the field")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur212-copy-<run>", "type": 0, "parent_id": {{category}} }""")
            .Capture("id", out var copy)
            .Cleanup(HttpMethod.Delete, $"/channels/{copy}")
            .Expect(Expect.Status(201).WithBody("permission_overwrites", Json.Item(plain, "deny", Json.Is("2048"))));

        scenario
            .Step("3.0", "open the direct message of the bot with $Operator (nothing is written in it)")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
            .Expect(Expect.Status(200));
        scenario
            .Step("3.a", "PUT an overwrite on a direct message")
            .Rest(HttpMethod.Put, $"/channels/{dm}/permissions/{operatorUser}")
            .Json($$"""{"type": 1, "allow": "2048"}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50003)
                    .Or("missing permission instead", Expect.Status(403).Code(50013))
                    .Or("accepted", Expect.Status(204))
            );
        scenario
            .Step("3.b", "DELETE an overwrite on a direct message")
            .Rest(HttpMethod.Delete, $"/channels/{dm}/permissions/{operatorUser}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50003)
                    .Or("missing permission instead", Expect.Status(403).Code(50013))
                    .Or("the overwrite is looked up", Expect.Status(404).Code(10009))
                    .Or("accepted", Expect.Status(204))
            );
    }

    // Steps 5 and 6: MUTE_MEMBERS and MOVE_MEMBERS denied to the bot in $V1, CONNECT in $V2 by a role given to it afterwards.
    private static void Voice(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref second, Ref connect)
    {
        var first = Channel(
            scenario,
            "0.f",
            "voice channel $V1 that denies the bot MUTE_MEMBERS and MOVE_MEMBERS",
            guild,
            $$"""{"name": "probe-ur212-v1-<run>", "type": 2, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": "20971520"}]}"""
        );
        var other = Channel(
            scenario,
            "0.g",
            "voice channel $V2 where the role of the run denies CONNECT",
            guild,
            $$"""{"name": "probe-ur212-v2-<run>", "type": 2, "permission_overwrites": [{"id": {{connect}}, "type": 0, "deny": "1048576"}]}"""
        );

        scenario
            .Step("5.join", "$Second joins $V1")
            .Human(
                $"with the account $Second, join the voice channel probe-ur212-v1-… of $G1",
                HumanCompletion.Event(VoiceOf(second).Where("channel_id", Json.Is(first))).By(HumanActor.Second).On(bot)
            )
            .Capture("guild_id", out var joined);

        scenario
            .Step("5.a", "server mute $Second, MUTE_MEMBERS being denied to the bot in $V1 only")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joined)
            .Json($$"""{"mute": true}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/members/{second}", $$"""{"mute": false}""")
            .Expect(Expect.Status(403).Code(50013).Or("muted: judged in the guild", Expect.Status(200)));
        scenario
            .Step("6", "move $Second to $V2, MOVE_MEMBERS being denied in $V1, the departure channel, only")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joined)
            .Json($$"""{"channel_id": {{other}} }""")
            .CaptureIfMatched("user.id", out var moved)
            .Expect(Expect.Status(200).Or("judged in the departure channel too", Expect.Status(403).Code(50013)));

        scenario
            .Step("5.0", "control: server mute $Second in $V2, where nothing is denied yet")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(moved)
            .Json($$"""{"mute": true}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/members/{second}", $$"""{"mute": false}""")
            .CaptureIfMatched("user.id", out var mutable)
            .Expect(Expect.Status(200).WithBody("mute", Json.Is(true)));
        scenario
            .Step("5.u", "unmute it")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(mutable)
            .Json($$"""{"mute": false}""")
            .Expect(Expect.Status(200));
        scenario
            .Step("5.role", "give the bot the role that denies CONNECT in $V2 (its cleanup, run first, takes it back)")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{scenario.Bot}/roles/{connect}")
            .Needs(mutable)
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{connect}")
            .Expect(Expect.Status(204));
        scenario
            .Step("5.b", "server mute $Second in $V2: the bot has MUTE_MEMBERS but no CONNECT there")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(mutable)
            .Json($$"""{"mute": true}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/members/{second}", $$"""{"mute": false}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("muted: CONNECT does not take MUTE_MEMBERS", Expect.Status(200))
                    .Or("the channel is not reachable", Expect.Status(403).Code(50001))
            );
        // Before step 7 takes MANAGE_ROLES away: a run stopped there could no longer take this role back, nor delete $V2.
        scenario
            .Step("5.off", "take the role back")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{connect}")
            .Expect(Expect.Status(204));
    }

    // Step 7: lock_permissions with the parent the channel already has.
    private static void LockPermissions(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref botRole,
        Ref plain,
        ManualUndo manageRolesOff
    )
    {
        var category = Channel(
            scenario,
            "0.h",
            "category for lock_permissions",
            guild,
            $$"""{"name": "probe-ur212-lock-<run>", "type": 4, "permission_overwrites": [{"id": {{plain}}, "type": 0, "deny": "2048"}]}"""
        );
        var child = Channel(
            scenario,
            "0.i",
            "channel in it with a list of its own",
            guild,
            $$"""{"name": "probe-ur212-child-<run>", "type": 0, "parent_id": {{category}}, "permission_overwrites": [{"id": {{plain}}, "type": 0, "allow": "2048"}]}"""
        );
        scenario
            .Step("7.off", "you turn Manage Roles off for the role of the bot")
            .Human(
                $"in $G1, Server Settings > Roles, open the role of the bot: turn Manage Roles OFF and click Save Changes (you will turn it back on in a moment)",
                RoleUpdate(botRole).On(bot)
            )
            .Leaves(manageRolesOff);
        scenario
            .Step("7.guard", "read the roles: the bot has lost MANAGE_ROLES")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var without)
            .Expect(NotGranted(botRole, guild, ManageRoles));
        scenario
            .Step("7.a", "lock_permissions with the current parent_id, without MANAGE_ROLES")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/channels")
            .Needs(without)
            .Json($$"""[{"id": {{child}}, "parent_id": {{category}}, "lock_permissions": true}]""")
            .Expect(Expect.Status(403).Code(50013).Or("accepted: nothing moves, nothing is judged", Expect.Status(204)));
        scenario
            .Step("7.on", "you give Manage Roles back")
            .Human($"in the same role of the bot of $G1: turn Manage Roles back ON and click Save Changes", RoleUpdate(botRole).On(bot));
        scenario
            .Step("7.back", "rename a role of the run: the bot has MANAGE_ROLES again")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles/{plain}")
            .Needs(without)
            .Json($$"""{"name": "probe-ur212-back-<run>"}""")
            .CaptureIfMatched("id", out var restored)
            .Expect(Expect.Status(200))
            .Undoes(manageRolesOff);
        scenario
            .Step("7.b", "the same with MANAGE_ROLES")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/channels")
            .Needs(restored)
            .Json($$"""[{"id": {{child}}, "parent_id": {{category}}, "lock_permissions": true}]""")
            .Expect(Expect.Status(204).Or("refused", Expect.Status(403).Code(50013)));
        scenario
            .Step("7.c", "read the channel: its list is unchanged")
            .Rest(HttpMethod.Get, $"/channels/{child}")
            .Needs(restored)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("permission_overwrites", Json.Item(plain, "allow", Json.Is("2048")))
                    .Or(
                        "synchronised with the category",
                        Expect.Status(200).WithBody("permission_overwrites", Json.Item(plain, "deny", Json.Is("2048")))
                    )
            )
            .Observe("overwrites", "permission_overwrites");
    }

    // Step 4: a guild where the application is installed without its bot user. Its channel and overwrite are yours.
    private static void WithoutBotUser(ScenarioBuilder scenario, GatewayHandle bot, Ref operatorUser, ManualUndo foreignOverwrite)
    {
        var g2 = scenario.OptionalGuild("G2");
        var app = scenario.Application;
        scenario
            .Step("4.0", "read the bot's view of $G2: it is not a member")
            .Rest(HttpMethod.Get, $"/guilds/{g2}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10004)
                    .Or("403 like its channels", Expect.Status(403).Code(50001))
                    .Or("the bot is a member of $G2: step 4 says nothing", Expect.Status(200))
            );
        scenario
            .Step("4.a", "create a guild command in $G2")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g2}/commands")
            .Json($$"""{"name": "probe-ur212-here-<run>", "description": "Temporary command of the probe", "type": 1}""")
            .Capture("id", out var command)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g2}/commands/{command}")
            .Expect(Expect.Status(201));
        scenario
            .Step("4.b", "you deny @everyone Embed Links in a channel of $G2 and use the command there")
            .Human(
                $"in $G2, pick a channel > Edit Channel > Permissions: set Embed Links of @everyone to DENY (red cross), Save Changes; then, in that channel, use the command /probe-ur212-here-… (It will fail on screen: that is expected.)",
                HumanCompletion
                    .Event(
                        Dispatch
                            .Named("INTERACTION_CREATE")
                            .Where("data.id", Json.Is(command))
                            .Where("member.user.id", Json.Is(operatorUser))
                    )
                    .On(bot)
            )
            .Leaves(foreignOverwrite)
            .Observe("app_permissions (bit 14, Embed Links, absent in the fake)", "app_permissions");
    }

    // Step 8: an overwrite that allows ADMINISTRATOR.
    private static void AdministratorOverwrite(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref botRole, Ref second)
    {
        var channel = Channel(
            scenario,
            "0.j",
            "text channel for the ADMINISTRATOR overwrite",
            guild,
            $$"""{"name": "probe-ur212-admin-<run>", "type": 0}"""
        );
        var app = scenario.Application;
        scenario
            .Step("8.a", "you allow the role of the bot Manage Permissions on that channel")
            .Human(
                $"in $G1, right-click the channel probe-ur212-admin-… > Edit Channel > Permissions: add the ROLE of the bot, set Manage Permissions to ALLOW (the green check) and Save Changes; leave every other permission on the neutral slash: the step waits for this one alone",
                // Adding the role to the permissions of a channel is an update of its own: only the wanted allow ends the gesture.
                HumanCompletion
                    .Event(
                        Dispatch
                            .Named("CHANNEL_UPDATE")
                            .Where("id", Json.Is(channel))
                            .Where("permission_overwrites", Json.Item(botRole, "allow", Json.Is("268435456")))
                    )
                    .On(bot)
            );
        scenario
            .Step("8.a1", "guard: the channel allows the role of the bot MANAGE_ROLES")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .CaptureIfMatched("id", out var manageable)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(botRole, "allow", Json.Is("268435456"))));
        Command(scenario, "8.b", guild, app, "open", "");
        Command(scenario, "8.c", guild, app, "zero", ", \"default_member_permissions\": \"0\"");
        Command(scenario, "8.d", guild, app, "eight", ", \"default_member_permissions\": \"8\"");
        scenario
            .Step("8.e", "allow $Second ADMINISTRATOR in the channel")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{second}")
            .Needs(manageable)
            .Json($$"""{"type": 1, "allow": "8"}""")
            .Expect(Expect.Status(204).Or("refused", Expect.Status(403).Code(50013)).Or("invalid", Expect.Status(400).Code(50035)))
            .Observe("error message", "message");
        scenario
            .Step("8.f", "guard: the channel holds the overwrite")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .CaptureIfMatched("id", out var given)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(second, "allow", Json.Is("8"))));
        scenario
            .Step("8.g", "$Second uses a restricted command of the channel if one is offered, the open one otherwise")
            .Human(
                $"with the account $Second, in the channel probe-ur212-admin-…, type / and look for probe-ur212: if probe-ur212-zero or probe-ur212-eight is offered, use it (zero first); otherwise use probe-ur212-open. It will fail on screen: that is expected.",
                // Waited for in the channel the guard read: without the overwrite, the gesture shows nothing.
                HumanCompletion
                    .Event(
                        Dispatch.Named("INTERACTION_CREATE").Where("channel_id", Json.Is(given)).Where("member.user.id", Json.Is(second))
                    )
                    .By(HumanActor.Second)
                    .On(bot)
            )
            .Observe("command used (the fake offers probe-ur212-open only)", "data.name")
            .Observe("member.permissions (the fake: bit 8, nothing else added)", "member.permissions");
    }

    private static void Command(ScenarioBuilder scenario, string number, Ref guild, Ref app, string name, string restriction)
    {
        var body =
            "{\"name\": \"probe-ur212-"
            + name
            + "-<run>\", \"description\": \"Temporary command of the probe\", \"type\": 1"
            + restriction
            + "}";
        scenario
            .Step(number, "create the guild command probe-ur212-" + name)
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{guild}/commands")
            .Json(ProbeJson.FromLiteral(body))
            .Capture("id", out var command, "command" + name)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{guild}/commands/{command}")
            .Expect(Expect.Status(201));
    }

    private static Ref Channel(ScenarioBuilder scenario, string number, string title, Ref guild, ProbeJson body)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(body)
            .Capture("id", out var channel, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201));
        return channel;
    }

    private static DispatchMatcher VoiceOf(Ref user) => Dispatch.Named("VOICE_STATE_UPDATE").Where("user_id", Json.Is(user));

    private static EventCompletion RoleUpdate(Ref role) =>
        HumanCompletion.Event(Dispatch.Named("GUILD_ROLE_UPDATE").Where("role.id", Json.Is(role)));
}
