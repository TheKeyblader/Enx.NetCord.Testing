using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-216: the permissions of invites (M4-REST-03C). What the bot loses it can get back: <c>CREATE_INSTANT_INVITE</c> and the view of
/// a channel are taken by overwrites of the run, which never touch <c>MANAGE_CHANNELS</c> nor <c>MANAGE_ROLES</c> and, for the view,
/// deny only a temporary role the bot gives itself. <c>MANAGE_ROLES</c> and <c>MANAGE_SERVER</c> are changed by the user, and the
/// entry to undo stays listed. Every invite is on a temporary channel; lists keep those channels only.
/// </summary>
internal sealed class Ur216InvitePermissions : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-216";

    /// <inheritdoc />
    public string Title => "Invites: permissions";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);
        var run = new Run(
            scenario,
            bot,
            g1,
            scenario.TempRole(g1, "ur216-veil"),
            scenario.TempRole(g1, "ur216-lower"),
            scenario.TempRole(g1, "ur216-perm"),
            scenario.TempRole(g1, "ur216-above"),
            scenario.UndoByHand(
                "in $G1, Server Settings > Roles: turn Manage Roles back on for the role of the bot, and drag the role probe-ur216-above-… back below it if it is still above, Save Changes, then run sweep twice"
            ),
            scenario.UndoByHand("turn Manage Server back off for the role of the bot in $G1"),
            scenario.UndoByHand("drag the role probe-ur216-above-… back below the role of the bot in $G1, or delete it")
        );

        scenario.Costs(
            Cost.Quota("guild role creations", 4, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 4, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, Manage Server and Priority Speaker, and WITH View Channels, Create Invite, Manage Channels, Manage Roles and View Audit Log; @everyone has no Priority Speaker; $Operator administers $G1"
            ),
            Cost.Note(
                "if the run is killed, BEFORE sweep: in $G1, Server Settings > Roles, turn Manage Roles back on for the role of the bot, drag the role probe-ur216-above-… back below it (sweep cannot delete a role above the bot's) and turn Manage Server off; then run sweep twice (between 3.b and 4.g the bot holds a role of the run that hides a channel: the first pass deletes the role, the second sees and deletes the channel)"
            )
        );
        scenario.Deviation("the order is 3, 4, 1, 2: the list of step 3 then holds the invite of the hidden channel only");
        scenario.Deviation(
            "the role above the bot is a role of the run you drag up, then back down: the bot cannot delete a role above its own"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);
        var botRole = OwnRole(scenario, "0.a", g1);
        Guards(run, botRole);
        var hidden = Channel(
            scenario,
            "0.h",
            "text channel which denies the veil role the view",
            g1,
            $$"""{"name": "probe-ur216-hidden-<run>", "type": 0, "permission_overwrites": [{"id": {{run.Veil}}, "type": 0, "deny": "1024"}]}""",
            Expect.Status(201).WithBody("permission_overwrites", Json.Item(run.Veil, "deny", Json.Is("1024")))
        );
        var closed = Channel(
            scenario,
            "0.i",
            "text channel where the bot loses Create Invite",
            g1,
            $$"""{"name": "probe-ur216-closed-<run>", "type": 0}""",
            Expect.Status(201)
        );
        var category = Channel(
            scenario,
            "0.j",
            "category where it loses it too",
            g1,
            $$"""{"name": "probe-ur216-cat-<run>", "type": 4}""",
            Expect.Status(201)
        );
        var open = Channel(
            scenario,
            "0.k",
            "text channel for the roles of an invite",
            g1,
            $$"""{"name": "probe-ur216-open-<run>", "type": 0}""",
            Expect.Status(201)
        );

        ListAndDelete(run, botRole, hidden);
        Refusals(run, closed, category, open);
        Roles(run, botRole, open);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void Guards(Run run, Ref botRole)
    {
        var (scenario, _, guild, _, _, _, _, _, _, _) = run;
        scenario
            .Step("0.b", "guard: no Administrator, no Manage Server, no Priority Speaker")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .Expect(
                NotGranted(botRole, guild, Administrator | ManageGuild | PrioritySpeaker)
                    .Or("one of them is granted: the refusals would not be judged", Expect.Status(200))
            )
            .Precondition();
    }

    // Steps 3 and 4: one invite exists among the channels of the run, on the channel the bot stops seeing.
    private static void ListAndDelete(Run run, Ref botRole, Ref hidden)
    {
        var (scenario, bot, guild, veil, _, _, _, _, serverOn, _) = run;
        scenario
            .Step("3.a", "an invite to the channel, while the bot sees it")
            .Rest(HttpMethod.Post, $"/channels/{hidden}/invites")
            .Json($$"""{"max_age": 300, "max_uses": 1, "unique": true}""")
            .CaptureSecret("code", "invite", out var code)
            .CaptureIfMatched("channel.id", out var invited)
            .Expect(Expect.Status(200).WithBody("channel.id", Json.Is(hidden)));
        scenario
            .Step("3.b", "give the bot the veil role: it no longer sees the channel")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{scenario.Bot}/roles/{veil}")
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{veil}")
            .Expect(Expect.Status(204));
        scenario
            .Step("3.c", "guard: the bot holds it")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .CaptureIfMatched("user.id", out var veiled)
            .Expect(Expect.Status(200).WithBody("roles", Json.Holds(veil)));
        scenario
            .Step("3.c2", "guard: the bot has VIEW_AUDIT_LOG")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var audits)
            .Expect(Expect.Status(200).WithBody("$", Json.RoleWith(botRole, ViewAuditLog)));
        scenario
            .Step("3.d", "list the invites of the guild, with View Audit Log only of the two")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/invites")
            .Needs(invited, veiled, audits)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].channel.id", Json.Is(hidden))
                    .WithBody("[0].uses", Json.Absent)
                    .WithBody("[0].max_uses", Json.Absent)
                    .Or("listed with its metadata", Expect.Status(200).WithBody("[0].channel.id", Json.Is(hidden)))
                    .Or("the channel the bot does not see is not listed", Expect.Status(200).WithBody("$", Json.CountAtMost(0)))
                    .Or("refused", Expect.Status(403))
            )
            .Observe("invites of the channels of the run", "$");
        scenario
            .Step("4.a", "delete it with Manage Channels only")
            .Rest(HttpMethod.Delete, $"/invites/{code}")
            .Needs(invited, veiled)
            .Expect(Expect.Status(403).Code(50013).Or("missing access", Expect.Status(403).Code(50001)).Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");

        scenario
            .Step("4.b", "you turn Manage Server on for the role of the bot")
            .Human(
                $"in $G1, Server Settings > Roles, open the role of the bot: turn Manage Server ON and click Save Changes (you will turn it off in a moment)",
                RoleUpdate(botRole, "role.permissions", Json.Grants(ManageGuild)).On(bot)
            )
            .Leaves(serverOn);
        scenario
            .Step("4.c", "guard: the bot has MANAGE_GUILD")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var manages)
            .Expect(Expect.Status(200).WithBody("$", Json.RoleWith(botRole, ManageGuild)));
        scenario
            .Step("4.d", "delete the invite with Manage Server")
            .Rest(HttpMethod.Delete, $"/invites/{code}")
            .Needs(invited, veiled, manages)
            .Expect(Expect.Status(200).Or("refused", Expect.Status(403)).Or("already deleted by 4.a", Expect.Status(404).Code(10006)));
        scenario
            .Step("4.e", "you turn Manage Server off again")
            .Human(
                $"in the same role of the bot of $G1: turn Manage Server back OFF and click Save Changes",
                RoleUpdate(botRole, "role.permissions", Json.Withholds(ManageGuild)).On(bot)
            )
            .Needs(manages);
        scenario
            .Step("4.f", "read the roles: MANAGE_GUILD is gone")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .Expect(NotGranted(botRole, guild, ManageGuild))
            .Undoes(serverOn);
        scenario
            .Step("4.g", "take the veil role back")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{veil}")
            .Expect(Expect.Status(204));
    }

    // Step 1.
    private static void Refusals(Run run, Ref closed, Ref category, Ref open)
    {
        var (scenario, _, _, _, _, _, _, _, _, _) = run;
        Deny(scenario, "1.a", closed, out var onText);
        Deny(scenario, "1.b", category, out var onCategory);
        scenario
            .Step("1.w", "witness: the body of 1 is refused where the bot may invite")
            .Rest(HttpMethod.Post, $"/channels/{open}/invites")
            .Json($$"""{"max_uses": 1000}""")
            .Expect(Expect.Status(400).Code(50035));
        scenario
            .Step("1.c", "max_uses 1000 without Create Invite: the permission first")
            .Rest(HttpMethod.Post, $"/channels/{closed}/invites")
            .Needs(onText)
            .Json($$"""{"max_uses": 1000}""")
            .Expect(Expect.Status(403).Code(50013).Or("the body first", Expect.Status(400).Code(50035)))
            .Observe("error message", "message");
        scenario
            .Step("1.d", "a category without Create Invite: the permission before the type")
            .Rest(HttpMethod.Post, $"/channels/{category}/invites")
            .Needs(onCategory)
            .Json($$"""{"max_uses": 1000}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("the type first", Expect.Status(400).Code(50024))
                    .Or("the body first", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");
    }

    private static void Deny(ScenarioBuilder scenario, string number, Ref channel, out Ref denied)
    {
        scenario
            .Step(number, "deny the bot Create Invite there")
            .Rest(HttpMethod.Put, $"/channels/{channel}/permissions/{scenario.Bot}")
            .Json($$"""{"type": 1, "deny": "1"}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/permissions/{scenario.Bot}")
            .Expect(Expect.Status(204));
        scenario
            .Step(number + "r", "read the overwrite back")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .CaptureIfMatched("id", out denied, "denied" + number.Replace(".", "", StringComparison.Ordinal))
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(scenario.Bot, "deny", Json.Is("1"))));
    }

    // Step 2. MANAGE_ROLES of the guild first, then without it, then by an overwrite only.
    private static void Roles(Run run, Ref botRole, Ref open)
    {
        var (scenario, bot, guild, _, lower, withPermission, above, rolesOff, _, aboveOn) = run;

        WithRoles(scenario, "2.a", "a role below the bot, with MANAGE_ROLES", open, lower, Accepted());
        WithRoles(scenario, "2.b", "the own role of the bot", open, botRole, Missing());
        WithRoles(scenario, "2.c", "@everyone", open, guild, Accepted());
        scenario
            .Step("2.d", "an unknown role")
            .Rest(HttpMethod.Post, $"/channels/{open}/invites")
            .Json($$"""{"max_age": 300, "max_uses": 1, "unique": true, "role_ids": [{{scenario.Unknown}}]}""")
            .Expect(Accepted())
            .Observe("error message", "message");

        scenario
            .Step("2.e", "you give the role probe-ur216-perm Priority Speaker")
            .Human(
                $"in $G1, Server Settings > Roles, open the role probe-ur216-perm-…: turn Priority Speaker ON and click Save Changes",
                RoleUpdate(withPermission, "role.permissions", Json.Is("256")).On(bot)
            );
        scenario
            .Step("2.f", "guard: it has a permission the bot lacks")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .CaptureIfMatched("[0].id", out var carries)
            .CaptureRolePosition(botRole, out var botBefore)
            .Expect(Expect.Status(200).WithBody("$", Json.ExactPermissions(withPermission, PrioritySpeaker)));
        WithRoles(scenario, "2.g", "a role below the bot with a permission the bot lacks", open, withPermission, Accepted(), carries);

        scenario
            .Step("2.h", "you drag the role probe-ur216-above above the role of the bot")
            .Human(
                $"in $G1, Server Settings > Roles: drag the role probe-ur216-above-… ABOVE the role of the bot and click Save Changes (you will drag it back in a moment; if it is done and nothing happens, type skip: the next step reads it)",
                RoleUpdate(above, "role.position", Json.AtLeast(botBefore)).On(bot)
            )
            .Needs(botBefore)
            .Leaves(aboveOn);
        scenario
            .Step("2.i", "read the roles: it is above")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var higher)
            .CaptureRolePosition(botRole, out var botUnder, onlyIfMatched: true)
            .Expect(Expect.Status(200).WithBody("$", Json.RoleAbove(above, botRole)));
        WithRoles(scenario, "2.j", "a role above the bot", open, above, Missing(), higher);
        scenario
            .Step("2.k", "you drag it back below")
            .Human(
                $"in the same list of $G1, drag the role probe-ur216-above-… back BELOW the role of the bot and click Save Changes",
                RoleUpdate(above, "role.position", Json.AtMost(botUnder)).On(bot)
            )
            .Needs(botUnder);
        scenario
            .Step("2.l", "read the roles: it is below again")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .Expect(Expect.Status(200).WithBody("$", Json.RoleAbove(botRole, above)))
            .Undoes(aboveOn);

        scenario
            .Step("2.off", "you turn Manage Roles off for the role of the bot")
            .Human(
                $"in $G1, Server Settings > Roles, open the role of the bot: turn Manage Roles OFF and click Save Changes (you will turn it back on in a moment)",
                RoleUpdate(botRole, "role.permissions", Json.Withholds(ManageRoles)).On(bot)
            )
            .Leaves(rolesOff);
        scenario
            .Step("2.m", "guard: the bot has lost MANAGE_ROLES")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var without)
            .Expect(NotGranted(botRole, guild, ManageRoles));
        WithRoles(scenario, "2.n", "a role_ids without MANAGE_ROLES", open, lower, Missing(), without);
        scenario
            .Step("2.o", "an empty role_ids without MANAGE_ROLES")
            .Rest(HttpMethod.Post, $"/channels/{open}/invites")
            .Needs(without)
            .Json($$"""{"max_age": 300, "max_uses": 1, "unique": true, "role_ids": []}""")
            .Expect(Expect.Status(200).Or("refused", Expect.Status(403).Code(50013)));
        scenario
            .Step("2.p", "you allow the bot Manage Permissions on the channel open, by overwrite")
            .Human(
                $"in $G1, edit the channel probe-ur216-open-… > Permissions: add the bot itself as a member, turn Manage Permissions ON (green) for it, leave the rest neutral, and click Save Changes",
                HumanCompletion
                    .Event(
                        Dispatch
                            .Named("CHANNEL_UPDATE")
                            .Where("id", Json.Is(open))
                            .Where("permission_overwrites", Json.Item(scenario.Bot, "allow", Json.Is("268435456")))
                    )
                    .On(bot)
            )
            .Needs(without);
        scenario
            .Step("2.q", "read the overwrite back")
            .Rest(HttpMethod.Get, $"/channels/{open}")
            .CaptureIfMatched("id", out var granted)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(scenario.Bot, "allow", Json.Is("268435456"))));
        WithRoles(scenario, "2.r", "with MANAGE_ROLES by overwrite only", open, lower, Missing(), without, granted);
        scenario
            .Step("2.on", "you give Manage Roles back")
            .Human(
                $"in the role of the bot of $G1: turn Manage Roles back ON and click Save Changes",
                RoleUpdate(botRole, "role.permissions", Json.Grants(ManageRoles)).On(bot)
            )
            .Needs(without);
        scenario
            .Step("2.back", "rename a role of the run: the bot has MANAGE_ROLES again")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles/{lower}")
            .Needs(without)
            .Json($$"""{"name": "probe-ur216-back-<run>"}""")
            .Expect(Expect.Status(200))
            .Undoes(rolesOff);
    }

    private static void WithRoles(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref channel,
        Ref role,
        RestExpectation expectation,
        params Ref[] needs
    )
    {
        var step = scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json($$"""{"max_age": 300, "max_uses": 1, "unique": true, "role_ids": [{{role}}]}""")
            .Expect(expectation)
            .Observe("error message", "message");
        if (needs.Length > 0)
        {
            step.Needs(needs);
        }
    }

    private static RestExpectation Accepted() => Expect.Status(200).Or("refused", Expect.Status(403).Code(50013));

    private static RestExpectation Missing() => Expect.Status(403).Code(50013).Or("accepted", Expect.Status(200));

    // The gesture ends on the state it asks for, not on any change of the role.
    private static HumanCompletion RoleUpdate(Ref role, string path, JsonExpectation state) =>
        HumanCompletion.Event(Dispatch.Named("GUILD_ROLE_UPDATE").Where("role.id", Json.Is(role)).Where(path, state));

    private static Ref Channel(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref guild,
        ProbeJson body,
        RestExpectation expectation
    )
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(body)
            .Capture("id", out var channel, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(expectation);
        return channel;
    }

    // What the parts of the scenario read.
    private sealed record Run(
        ScenarioBuilder Scenario,
        GatewayHandle Bot,
        Ref Guild,
        Ref Veil,
        Ref Lower,
        Ref WithPermission,
        Ref Above,
        ManualUndo ManageRolesOff,
        ManualUndo ManageServerOn,
        ManualUndo AboveOn
    );
}
