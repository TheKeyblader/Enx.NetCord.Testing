using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-192: the order and the codes of the permission refusals (ADR 0019 § 2 and § 4; hypotheses H1 to H4, H9 and H16 to H20 of
/// <c>rest-validation.md</c>). The expectation of a step is what the ADR has the fake do; no permission refusal but the batch of role
/// positions has been observed.
/// <para>
/// The bot takes nothing from itself that it could not give back. A permission of a channel is denied by overwrites on temporary
/// channels for a temporary role the run gives to the bot and takes back first: a denied <c>CONNECT</c> implicitly denies
/// <c>MANAGE_CHANNELS</c> on a voice channel, so only the removal of the role makes it deletable again. A permission of the guild is
/// removed and given back by the user, who edits the role of the bot.
/// </para>
/// </summary>
internal sealed class Ur192PermissionRefusals : IProbeScenario
{
    private const string Lot05B = "M4-REST-05B";

    // The fake does not read the overwrites yet: where the run denies by overwrite, it answers as if nothing were denied.
    private const string Lot05C = "M4-REST-05C";

    /// <inheritdoc />
    public string Id => "UR-192";

    /// <inheritdoc />
    public string Title => "Permissions: order and codes of the refusals";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var second = scenario.User("Second");
        var unknown = scenario.Unknown;
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

        var open = scenario.TempTextChannel(g1, "ur192", replaces: "CH1");
        var deny = scenario.TempRole(g1, "ur192-deny");
        var plain = scenario.TempRole(g1, "ur192-plain");
        var above = scenario.TempRole(g1, "ur192-above");

        var rolesOff = scenario.UndoByHand(
            "turn Manage Roles back on for the role of the bot in $G1, and Save Changes; if the run stopped before its end, then run sweep twice",
            first: true
        );
        var channelsOff = scenario.UndoByHand(
            "turn Manage Channels back on for the role of the bot in $G1, and Save Changes; if the run stopped before its end, then run sweep twice",
            first: true
        );
        var aboveRole = scenario.UndoByHand(
            "drag the role probe-ur192-above-… back below the role of the bot in $G1, or delete it: the bot cannot remove a role above its own",
            first: true
        );
        scenario.UndoPreparationByHand("give the role of the bot and @everyone of $G1 back what you removed from them for UR-192");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);

        var botRole = OwnRole(scenario, "0.a", g1);

        scenario
            .Step("0.b", "guard: the bot is no administrator and its role is at position 2 or higher")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .CaptureRolePositions(g1, scenario.Bot, out var positions)
            .Needs(botRole)
            .Expect(
                NotGranted(botRole, g1, Administrator)
                    .WithBody("$", Json.BotRoleAtLeast(scenario.Bot, 2))
                    .Or("the bot or @everyone has Administrator: nothing would be refused", Expect.Status(200))
            )
            .Precondition()
            .Observe("roles before the run", "$");

        var noKick = Lacking(scenario, "0.c", "KICK_MEMBERS (step 3)", g1, botRole, KickMembers);
        var noInvite = Lacking(scenario, "0.d", "CREATE_INSTANT_INVITE (step 10)", g1, botRole, CreateInstantInvite);
        var noMute = Lacking(scenario, "0.e", "MUTE_MEMBERS (step 9.a)", g1, botRole, MuteMembers);

        var denied = Prepare(scenario, g1, open, deny, out var channels);

        WithoutGesture(scenario, g1, second, unknown, channels, plain, denied, noKick, noInvite, noMute);
        WithoutGuildPermissions(scenario, bot, g1, botRole, positions, plain, channels, denied, rolesOff, channelsOff);
        AboveTheBot(scenario, bot, g1, second, unknown, botRole, plain, above, positions, aboveRole);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 3, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 5, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role (its managed one) at position 2 or higher, WITHOUT Administrator, Kick Members, Create Invite or Mute Members, and WITH View Channels, Manage Channels, Manage Roles, Manage Webhooks, Send Messages, Connect and Read Message History; @everyone of $G1 has none of Administrator, Create Invite, Kick Members, Mute Members, Manage Roles, Manage Channels; $Second is a member of $G1"
            )
        );
        scenario.CostsOf(Cost.Quota("guild role creations", 1, "about 250 per 48 h; only if Discord accepts it"), "2");
        scenario.CostsOf(
            Cost.Destructive(
                "if Discord accepted a batch of role positions, the roles of $G1 below the bot's would be renumbered: their positions, read at 0.b, are put back by the cleanup, not by sweep if the run is killed"
            ),
            "6.a",
            "6.b",
            "6.c",
            "7"
        );
        scenario.Deviation(
            "1, 5, 11, 12, 13: the permission is not removed from the role of the bot but denied on temporary channels (the run's $CH1 and others) for a temporary role the run gives to the bot and takes back before deleting any channel or webhook"
        );
        scenario.Deviation(
            "2, 7, 8: the permission of the guild is removed by you from the role of the bot, then given back (gestures A.1, B.1 and C.1); --steps of one of these needs its groups too: --steps 0,A,2,7,8.c,8.d,C or --steps 0,A,B,8.b,C"
        );
        scenario.Deviation(
            "4: kicks stay by hand (UR-167, amendment 15F of ADR 0015); 4.a to 4.c measure the hierarchy (H4) on a temporary role you drag above the bot's, which changes no member"
        );
        scenario.Deviation("6.c is added: an unknown role with a position above the bot's (existence before hierarchy inside one entry)");
        scenario.Deviation("8: the position sent is 50, on a temporary channel that is already last: no other channel moves");
        scenario.Deviation("8.d is added: the request of 8.c without lock_permissions, the control that shows it is the field refused");
        scenario.Deviation(
            "9: MUTE_MEMBERS is the bit the bot does not have; the role that receives it is temporary and carried by nobody"
        );
        scenario.Deviation("10: the member is $Second and the access_token is not one: nothing can be added");
    }

    private static Ref Lacking(ScenarioBuilder scenario, string number, string what, Ref guild, Ref botRole, ulong bits)
    {
        scenario
            .Step(number, $"guard: neither the bot nor @everyone has {what}")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var lacking, "lacking" + number.Replace(".", "", StringComparison.Ordinal))
            .Expect(NotGranted(botRole, guild, bits).Or("granted: the step that needs it is not sent", Expect.Status(200)));
        return lacking;
    }

    private sealed record Channels(Ref Open, Ref Deny, Ref Voice, Ref Hidden, Ref Category, Ref WebhookOfDeny, Ref WebhookOfOpen);

    // Every resource is created first; the role that denies is given to the bot last, so that its removal runs before any channel or
    // webhook is deleted.
    private static Ref Prepare(ScenarioBuilder scenario, Ref guild, Ref open, Ref deny, out Channels channels)
    {
        var closed = Channel(
            scenario,
            "0.f",
            "text channel where the role of the run denies MANAGE_CHANNELS, SEND_MESSAGES and MANAGE_WEBHOOKS",
            guild,
            $$"""{"name": "probe-ur192-deny-<run>", "type": 0, "permission_overwrites": [{"id": {{deny}}, "type": 0, "deny": "536872976"}]}"""
        );
        var voice = Channel(
            scenario,
            "0.g",
            "voice channel where the role of the run denies CONNECT",
            guild,
            $$"""{"name": "probe-ur192-voice-<run>", "type": 2, "permission_overwrites": [{"id": {{deny}}, "type": 0, "deny": "1048576"}]}"""
        );
        var hidden = Channel(
            scenario,
            "0.h",
            "text channel where the role of the run denies VIEW_CHANNEL",
            guild,
            $$"""{"name": "probe-ur192-hidden-<run>", "type": 0, "permission_overwrites": [{"id": {{deny}}, "type": 0, "deny": "1024"}]}"""
        );
        var category = Channel(
            scenario,
            "0.i",
            "category, the destination of 8.c",
            guild,
            $$"""{"name": "probe-ur192-category-<run>", "type": 4}"""
        );

        scenario
            .Step("0.j", "webhook of the bot in the channel that denies MANAGE_WEBHOOKS")
            .Rest(HttpMethod.Post, $"/channels/{closed}/webhooks")
            .Json($$"""{"name": "probe-ur192-one-<run>"}""")
            .Capture("id", out var first)
            .Cleanup(HttpMethod.Delete, $"/webhooks/{first}")
            .Expect(Expect.Status(200));
        scenario
            .Step("0.k", "webhook of the bot in a channel that denies nothing")
            .Rest(HttpMethod.Post, $"/channels/{open}/webhooks")
            .Json($$"""{"name": "probe-ur192-two-<run>"}""")
            .Capture("id", out var other)
            .Cleanup(HttpMethod.Delete, $"/webhooks/{other}")
            .Expect(Expect.Status(200));

        scenario
            .Step("0.l", "give the bot the role that denies (its cleanup, run first, takes it back)")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{scenario.Bot}/roles/{deny}")
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{deny}")
            .Expect(Expect.Status(204));
        scenario
            .Step("0.m", "read the member of the bot: it carries the role that denies")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .CaptureIfMatched("user.id", out var denied)
            .Expect(Expect.Status(200).WithBody("roles", Json.Holds(deny)));

        channels = new Channels(open, closed, voice, hidden, category, first, other);
        return denied;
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

    private static void WithoutGesture(
        ScenarioBuilder scenario,
        Ref guild,
        Ref second,
        Ref unknown,
        Channels channels,
        Ref plain,
        Ref denied,
        Ref noKick,
        Ref noInvite,
        Ref noMute
    )
    {
        scenario
            .Step("1", "PATCH a bad slowmode on a channel without MANAGE_CHANNELS")
            .Rest(HttpMethod.Patch, $"/channels/{channels.Deny}")
            .Needs(denied)
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or(CurrentFakeUntil("the form is judged, no permission", Lot05C), Expect.Status(400).Code(50035))
            );

        scenario
            .Step("5", "typing without SEND_MESSAGES")
            .Rest(HttpMethod.Post, $"/channels/{channels.Deny}/typing")
            .Needs(denied)
            .Expect(Expect.Status(403).Code(50013).Or(CurrentFakeUntil("accepted", Lot05C), Expect.Status(204)));

        scenario
            .Step("9.b", "an overwrite that allows MANAGE_ROLES, by a bot that is no administrator")
            .Rest(HttpMethod.Put, $"/channels/{channels.Open}/permissions/{plain}")
            .Json($$"""{"type": 0, "allow": "268435456"}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{channels.Open}/permissions/{plain}")
            .Expect(Expect.Status(403).Code(50013).Or("accepted", Expect.Status(204)))
            .Observe("error message", "message");

        scenario
            .Step("11.a", "list the channels: the voice channel seen without CONNECT is listed")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/channels")
            .Needs(denied)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.Item(channels.Voice, "id", Json.Is(channels.Voice)))
                    .Or("the voice channel is left out", Expect.Status(200))
            );
        scenario
            .Step("11.b", "GET the voice channel without CONNECT")
            .Rest(HttpMethod.Get, $"/channels/{channels.Voice}")
            .Needs(denied)
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or(CurrentFakeUntil("readable", Lot05C), Expect.Status(200))
                    .Or("missing permission instead of access", Expect.Status(403).Code(50013))
            );
        scenario
            .Step("11.c", "GET the messages of the voice channel without CONNECT")
            .Rest(HttpMethod.Get, $"/channels/{channels.Voice}/messages")
            .Needs(denied)
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or(CurrentFakeUntil("readable", Lot05C), Expect.Status(200))
                    .Or("missing permission instead of access", Expect.Status(403).Code(50013))
            );

        scenario
            .Step("12.a", "PATCH a webhook of the bot without MANAGE_WEBHOOKS in its channel")
            .Rest(HttpMethod.Patch, $"/webhooks/{channels.WebhookOfDeny}")
            .Needs(denied)
            .Json($$"""{"name": "probe-ur192-renamed-<run>"}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or(CurrentFakeUntil("accepted", Lot05C), Expect.Status(200))
                    .Or("missing access instead", Expect.Status(403).Code(50001))
            )
            .Observe("error message", "message");
        scenario
            .Step("12.b", "DELETE it without MANAGE_WEBHOOKS")
            .Rest(HttpMethod.Delete, $"/webhooks/{channels.WebhookOfDeny}")
            .Needs(denied)
            .Expect(Expect.Status(403).Code(50013).Or(CurrentFakeUntil("deleted", Lot05C), Expect.Status(204)));
        scenario
            .Step("12.c", "GET it without MANAGE_WEBHOOKS: the application owns it")
            .Rest(HttpMethod.Get, $"/webhooks/{channels.WebhookOfDeny}")
            .Needs(denied)
            .Expect(Expect.Status(200).Or("refused like the writes", Expect.Status(403).Code(50013)));

        scenario
            .Step("13", "move a webhook into a channel without MANAGE_WEBHOOKS")
            .Rest(HttpMethod.Patch, $"/webhooks/{channels.WebhookOfOpen}")
            .Needs(denied)
            .Json($$"""{"channel_id": {{channels.Deny}} }""")
            .Expect(Expect.Status(403).Code(50013).Or(CurrentFakeUntil("moved", Lot05C), Expect.Status(200)));

        scenario
            .Step("3", "kick a member that does not exist without KICK_MEMBERS")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{unknown}")
            .Needs(noKick)
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("the member is looked up first", Expect.Status(404).Code(10007))
                    .Or("the user is looked up first", Expect.Status(404).Code(10013))
            );

        scenario
            .Step("10", "add a member without CREATE_INSTANT_INVITE and with an access token that is not one")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{second}")
            .Needs(noInvite)
            .Json($$"""{"access_token": "x"}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("the token is judged first", Expect.Status(403).Code(50025))
                    .Or("already a member is answered first", Expect.Status(204))
                    .Or("a form error", Expect.Status(400).Code(50035))
            )
            .Observe("error message", "message");

        scenario
            .Step("9.a", "add to a role a bit the bot does not have (MUTE_MEMBERS)")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles/{plain}")
            .Needs(noMute)
            .Json($$"""{"permissions": "4194304"}""")
            .Expect(Expect.Status(403).Code(50013).Or(CurrentFakeUntil("accepted", Lot05B), Expect.Status(200)))
            .Observe("error message", "message");

        scenario
            .Step("8.a", "position alone, on a channel the bot does not see, with MANAGE_CHANNELS in the guild")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/channels")
            .Needs(denied)
            .Json($$"""[{"id": {{channels.Hidden}}, "position": 50}]""")
            .Expect(
                Expect
                    .Status(204)
                    .Or("missing access: the channel must be seen", Expect.Status(403).Code(50001))
                    .Or("missing permission", Expect.Status(403).Code(50013))
            );
    }

    private static void WithoutGuildPermissions(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref botRole,
        Ref positions,
        Ref plain,
        Channels channels,
        Ref denied,
        ManualUndo rolesOff,
        ManualUndo channelsOff
    )
    {
        scenario
            .Step("A.1", "you turn Manage Roles off for the role of the bot")
            .Human(
                $"in $G1, Server Settings > Roles, open the role of the bot: turn Manage Roles OFF and click Save Changes (you will turn it back on in a moment)",
                RoleUpdate(botRole).On(bot)
            )
            .Leaves(rolesOff);
        scenario
            .Step("A.2", "read the roles: the bot has lost MANAGE_ROLES")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var noRoles)
            .Expect(NotGranted(botRole, guild, ManageRoles));

        scenario
            .Step("2", "create a role with a bad colour without MANAGE_ROLES")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/roles")
            .Needs(noRoles)
            .Json($$"""{"name": "probe-ur192-bad-<run>", "color": -1}""")
            .CaptureIfCreated("id", out var unexpected)
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/roles/{unexpected}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldErrorPresent("color")
                    .Or("the permission is judged before the form", Expect.Status(403).Code(50013))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");
        scenario
            .Step("7", "a batch of role positions with one known role, without MANAGE_ROLES")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles")
            .Needs(noRoles, positions)
            .Json($$"""[{"id": {{plain}}, "position": 1}]""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/roles", $$"""{{new CapturedArray(positions)}}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("400 like the hierarchy of the batch", Expect.Status(400).Code(50013))
                    .Or(CurrentFakeUntil("accepted", Lot05B), Expect.Status(200))
            );
        scenario
            .Step("8.c", "lock_permissions without MANAGE_ROLES")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/channels")
            .Needs(noRoles)
            .Json($$"""[{"id": {{channels.Open}}, "parent_id": {{channels.Category}}, "lock_permissions": true}]""")
            .Expect(Expect.Status(403).Code(50013).Or("accepted", Expect.Status(204)).Or("missing access", Expect.Status(403).Code(50001)));
        scenario
            .Step("8.d", "the same move without lock_permissions (control)")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/channels")
            .Needs(noRoles)
            .Json($$"""[{"id": {{channels.Open}}, "parent_id": {{channels.Category}} }]""")
            .Expect(Expect.Status(204));

        scenario
            .Step("B.1", "you turn Manage Channels off too")
            .Human(
                $"in the same role of the bot of $G1: turn Manage Channels OFF too (leave Manage Roles as it is) and click Save Changes",
                RoleUpdate(botRole).On(bot)
            )
            .Leaves(channelsOff);
        scenario
            .Step("B.2", "read the roles: the bot has lost MANAGE_CHANNELS")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var noChannels)
            .Expect(NotGranted(botRole, guild, ManageChannels));
        scenario
            .Step("8.b", "position alone, on a channel the bot does not see, without MANAGE_CHANNELS")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/channels")
            .Needs(noChannels, denied)
            .Json($$"""[{"id": {{channels.Hidden}}, "position": 50}]""")
            .Expect(Expect.Status(403).Code(50013).Or("accepted", Expect.Status(204)).Or("missing access", Expect.Status(403).Code(50001)));

        scenario
            .Step("C.1", "you give both back")
            .Human(
                $"in the same role of the bot of $G1: turn Manage Roles AND Manage Channels back ON and click Save Changes",
                RoleUpdate(botRole).On(bot)
            );
        scenario
            .Step("C.2", "rename a role of the run: the bot has MANAGE_ROLES again")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles/{plain}")
            .Json($$"""{"name": "probe-ur192-plain-back-<run>"}""")
            .Expect(Expect.Status(200))
            .Undoes(rolesOff);
        scenario
            .Step("C.3", "rename a channel of the run: the bot has MANAGE_CHANNELS again")
            .Rest(HttpMethod.Patch, $"/channels/{channels.Open}")
            .Json($$"""{"topic": "probe"}""")
            .Expect(Expect.Status(200))
            .Undoes(channelsOff);
    }

    private static void AboveTheBot(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref second,
        Ref unknown,
        Ref botRole,
        Ref plain,
        Ref above,
        Ref positions,
        ManualUndo aboveRole
    )
    {
        scenario
            .Step("D.1", "you drag a role of the run above the role of the bot")
            .Human(
                $"in $G1, Server Settings > Roles: drag the role probe-ur192-above-… ABOVE the role of the bot and click Save Changes",
                RoleUpdate(above).On(bot)
            )
            .Capture("role.id", out var moved)
            .Leaves(aboveRole);
        scenario
            .Step("D.2", "read the roles: the role of the run is above the bot's")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(moved)
            .CaptureIfMatched("[0].id", out var higher)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.RoleAbove(above, botRole))
                    .Or("the role is not above the bot's: 4 and 6 are not sent", Expect.Status(200))
            )
            .Observe("roles with one above the bot", "$");
        // Without MANAGE_ROLES (not given back at C.1), every step of 4 would answer 50013 whatever the hierarchy.
        scenario
            .Step("D.3", "rename a role of the run below the bot: the bot has MANAGE_ROLES")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles/{plain}")
            .Json($$"""{"name": "probe-ur192-plain-check-<run>"}""")
            .CaptureIfMatched("id", out var manages)
            .Expect(Expect.Status(200));

        scenario
            .Step("6.a", "a batch of positions: an unknown role, then a role above the bot")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles")
            .Needs(higher, manages, positions)
            .Json($$"""[{"id": {{unknown}}, "position": 1}, {"id": {{above}}, "position": 2}]""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/roles", $$"""{{new CapturedArray(positions)}}""")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10011)
                    .Or("the hierarchy of every entry comes first", Expect.Status(400).Code(50013))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error message", "message");
        scenario
            .Step("6.b", "the same entries in the other order")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles")
            .Needs(higher, manages, positions)
            .Json($$"""[{"id": {{above}}, "position": 2}, {"id": {{unknown}}, "position": 1}]""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/roles", $$"""{{new CapturedArray(positions)}}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50013)
                    .Or("the existence of every entry comes first", Expect.Status(404).Code(10011))
                    .Or("403 instead of 400", Expect.Status(403).Code(50013))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error message", "message");
        scenario
            .Step("6.c", "an unknown role alone with a position above the bot's")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles")
            .Needs(higher, manages, positions)
            .Json($$"""[{"id": {{unknown}}, "position": 50}]""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/roles", $$"""{{new CapturedArray(positions)}}""")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10011)
                    .Or("the hierarchy of the position comes first", Expect.Status(400).Code(50013))
                    .Or("accepted", Expect.Status(200))
            );

        scenario
            .Step("4.k", "kick a member with a higher role, the owner, then the bot")
            .NotAutomated(
                "kicks stay by hand (UR-167): if Discord accepted one of the bot, no cleanup would pass any more, and the run never removes a member; the intended result is 403 50013 three times"
            );
        scenario
            .Step("4.a", "rename a role above the bot")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles/{above}")
            .Needs(higher, manages)
            .Json($$"""{"name": "probe-ur192-above-x-<run>"}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("400 like the batch of positions", Expect.Status(400).Code(50013))
                    .Or("accepted: the role is not above the bot, or no hierarchy here", Expect.Status(200))
            )
            .Observe("error message", "message");
        scenario
            .Step("4.b", "give a role above the bot to a member")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{second}/roles/{above}")
            .Needs(higher, manages)
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{second}/roles/{above}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("400 like the batch of positions", Expect.Status(400).Code(50013))
                    .Or("accepted", Expect.Status(204))
            );
        scenario
            .Step("4.c", "delete a role above the bot")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/roles/{above}")
            .Needs(higher, manages)
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("400 like the batch of positions", Expect.Status(400).Code(50013))
                    .Or("deleted", Expect.Status(204))
            );

        scenario
            .Step("E.1", "you drag the role back below the bot")
            .Human(
                $"in $G1, Server Settings > Roles: drag probe-ur192-above-… back BELOW the role of the bot and click Save Changes (type skip if it was deleted)",
                RoleUpdate(above).On(bot)
            );
        scenario
            .Step("E.2", "rename it: it is below the bot again")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/roles/{above}")
            .Needs(moved)
            .Json($$"""{"name": "probe-ur192-above-back-<run>"}""")
            .Expect(Expect.Status(200))
            .Undoes(aboveRole);
    }

    private static EventCompletion RoleUpdate(Ref role) =>
        HumanCompletion.Event(Dispatch.Named("GUILD_ROLE_UPDATE").Where("role.id", Json.Is(role)));
}
