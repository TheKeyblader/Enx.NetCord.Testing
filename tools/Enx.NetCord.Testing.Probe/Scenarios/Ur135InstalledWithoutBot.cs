using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UserInstallProbe;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-135: a guild where the application is authorized with <c>applications.commands</c> alone, without the bot user. Expected, as
/// the fake does it: guild commands work, the rest of the guild is that of a guild without the bot, <c>app_permissions</c> is what
/// <c>@everyone</c> gives of the response bits, the installation ends when the bot leaves or is expelled. Eleven gestures, plus the
/// prompts that take Administrator back (6.restore) and list what to undo (0.undo). It also plays UR-125 (7): the click on a button
/// after the expulsion of the bot. The point's <c>$G3</c> and <c>$CH3</c> are <c>$G2</c> and
/// <c>$CH2</c>.
/// </summary>
internal sealed class Ur135InstalledWithoutBot : IProbeScenario
{
    private const string Button = "probe-ur135-go";

    // What a human gesture leaves behind: the tool only prints it in the confirmation and in the summary, also of a run that stopped early.
    private const string Undo =
        "TO UNDO BY HAND, also after a run that stopped early: (1) Administrator OFF on @everyone of $G2; (2) kick the bot from $G2 if it is still there; (3) remove the application from $G2 (Server Settings > Integrations), its command permissions with it; (4) give @everyone of $G2 \"Mention @everyone, @here and All Roles\" back; (5) once UR-125 and UR-135 are done, remove the application from $Operator (Authorized Apps) and disable User Install if it should not stay";

    /// <inheritdoc />
    public string Id => "UR-135";

    /// <inheritdoc />
    public string Title => "Application authorized in a guild without its bot user (with UR-125 (7))";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g2 = scenario.GuildWithoutBot("G2");
        var ch2 = scenario.Channel("CH2");
        var operatorUser = scenario.User("Operator");
        var second = scenario.User("Second");
        var app = scenario.Application;
        var bot = scenario.Bot;
        var room = scenario.TempTextChannel(g1, "ur135");

        scenario.Deviation("the point's $G3 and $CH3 are $G2 and $CH2: the same guild without the bot as UR-125, authorized this time");
        scenario.Deviation(
            "1: the guild command is created by POST under a name of the run, not by a bulk PUT, which would delete the commands the guild already has; 9 reads it by its ID"
        );
        scenario.Deviation("10: the [0] command of the control is a temporary guild command of $G1, which has the same CHANNEL option");
        scenario.Deviation("11 runs before 10 (both gestures on the permissions follow 9)");
        scenario.Deviation(
            "UR-125 (7) is played here in $G2 after 8: the message of step 5 ({\"0\": $G2, \"1\": $Operator}) was created before the bot joined, and $Second clicks it after the expulsion"
        );
        scenario.Deviation("data.resolved is keyed by ID: it is observed, the analysis reads it");

        scenario.Costs(
            Cost.Destructive(
                "EVERY MEMBER OF $G2 IS ADMINISTRATOR from 6.run until you do 6.restore: $G2 must hold your test accounts only. The bot joins and leaves $G2 (7, 8), the authorization of $G2 changes, and two global commands probe-ur135… exist until the cleanup (`sweep` does not list global commands: after a killed run, delete them by hand). The messages sent in $CH2 stay there"
            ),
            Cost.Note(Undo),
            Cost.Quota("global application-command creates", 2, "200 per day"),
            Cost.Note(
                "before the run (docs/technical/probe.md, \"Application installée par l'utilisateur\"): User Install enabled and the application installed on $Operator; $G2 authorized with the scope applications.commands ALONE, without the bot; $Operator owns $G2, $Second is a member without any role, @everyone has NOT \"Mention @everyone, @here and All Roles\" and not Administrator"
            ),
            Cost.Note(
                "a partial rerun (--steps) takes 0 and whole groups: 0,2 (reads) 0,1 (guild command routes) 0,1,4 0,5 0,1,6 0,5,7,8 (bot invited, leaving, expelled, then the click) 0,1,8,9 0,1,11 0,10,10c"
            )
        );

        var handle = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        RequireUserInstall(scenario);

        scenario
            .Step("0.g2", "the application is authorized in $G2")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands")
            .Expect(
                Expect
                    .Status(200)
                    .Or(
                        "not authorized: open the install link with the scope applications.commands alone and choose $G2",
                        Expect.Status(403).Code(50001)
                    )
            )
            .Precondition();

        // UR-135 2.
        scenario
            .Step("2.a", "read the guild without the bot")
            .Rest(HttpMethod.Get, $"/guilds/{g2}")
            .Expect(Expect.Status(404).Code(10004).Or("403 like its channels", Expect.Status(403).Code(50001)));

        scenario
            .Step("2.b", "read its channels")
            .Rest(HttpMethod.Get, $"/guilds/{g2}/channels")
            .Expect(Expect.Status(403).Code(50001).Or("the guild is unknown", Expect.Status(404).Code(10004)));

        scenario
            .Step("2.c", "read one channel")
            .Rest(HttpMethod.Get, $"/channels/{ch2}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or("the channel is unknown", Expect.Status(404).Code(10003))
                    .Or("readable without the bot", Expect.Status(200))
            );

        scenario
            .Step("2.d", "read the guilds of the bot: $G2 is not in them (read the body)")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Expect(Expect.Status(200));

        // UR-135 3.
        var joined = Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g2));
        scenario
            .Step("0.connect", "UR-135 3: connect; no GUILD_CREATE for $G2 (read the guilds of READY in the observations)")
            .Connect(handle)
            .ExpectDispatches(handle, window =>
                window
                    .Never(joined)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("a GUILD_CREATE for the guild without the bot", other => other.InOrder(joined))
            );

        // UR-135 1.
        scenario
            .Step("1.a", "create a guild command with a CHANNEL option in $G2")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g2}/commands")
            .Json(CommandBody("probe-ur135g-<run>", null))
            .Capture("id", out var guildCommand)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g2}/commands/{guildCommand}")
            .Expect(Expect.Status(201))
            .Precondition();

        scenario
            .Step("1.b", "list the commands of $G2")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands")
            .Expect(Expect.Status(200));

        scenario
            .Step("1.c", "read the command permissions of $G2")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands/permissions")
            .Expect(Expect.Status(200));

        scenario
            .Step("0.global01", "create the global command installed both ways")
            .Rest(HttpMethod.Post, $"/applications/{app}/commands")
            .Json(CommandBody("probe-ur135a-<run>", "[0, 1]"))
            .Capture("id", out var both)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/commands/{both}")
            .Expect(Expect.Status(201))
            .Precondition();

        scenario
            .Step("0.global1", "create the global command installed by users alone")
            .Rest(HttpMethod.Post, $"/applications/{app}/commands")
            .Json(CommandBody("probe-ur135u-<run>", "[1]"))
            .Capture("id", out var userOnly)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/commands/{userOnly}")
            .Expect(Expect.Status(201))
            .Precondition();

        scenario
            .Step("0.g1cmd", "create the guild command of the control in $G1")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json(CommandBody("probe-ur135c-<run>", null))
            .Capture("id", out var control)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{control}")
            .Expect(Expect.Status(201))
            .Precondition();

        // UR-135 4.
        var guildOnly = Interaction()
            .Where("data.id", Json.Is(guildCommand))
            .Where("authorizing_integration_owners.0", Json.Is(g2))
            .Where("authorizing_integration_owners.1", Json.Absent)
            .Where("context", Json.Is(0));
        var fromGuild = guildOnly
            .Where("member.user.id", Json.Is(operatorUser))
            .Where("member.permissions", Json.Present)
            .Where("guild", Json.Present)
            .Where("channel.permissions", Json.Present)
            .Where("channel.app_permissions", Json.Absent);
        scenario
            .Step("4.run", "UR-135 4: run the guild command in the guild without the bot")
            .Human(
                $"As $Operator, in {ch2} of $G2 (where the bot is not), run the command starting with /probe-ur135g and pick {ch2} for 'where'. Reload the client (Ctrl+R) if it is not offered.",
                HumanCompletion.Command(guildCommand).In(ch2)
            )
            .Capture("id", out var fourth)
            .CaptureSecret("token", "interaction-token", out var fourthToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(ch2),
                    fromGuild.Where("app_permissions", Json.Is(ResponseBitsWithoutMention)),
                    alternatives:
                    [
                        (
                            "app_permissions are the four bits of the invoker, not those of @everyone (or @everyone still has Mention everyone)",
                            fromGuild.Where("app_permissions", Json.Is(ResponseBits))
                        ),
                        ("keys and context as expected, another field differs (see the observations)", guildOnly),
                    ]
                )
            );

        var fromBot = Dispatch.Named("MESSAGE_CREATE").Where("author.id", Json.Is(bot));
        scenario
            .Step("4.a", "answer in public")
            .Respond(fourth, fourthToken, Message("ur135 guild command"))
            .ExpectDispatches(handle, window =>
                window
                    .Scope(ch2)
                    .Never(fromBot)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("the public message reaches the bot", other => other.InOrder(fromBot))
            );

        scenario
            .Step("4.b", "read @original by the token")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{fourthToken}/messages/@original", ProbeAuth.None)
            .Capture("id", out var original)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("interaction_metadata.authorizing_integration_owners.0", Json.Is(g2))
                    .WithBody("interaction_metadata.authorizing_integration_owners.1", Json.Absent)
                    .Or("other keys in the message", Expect.Status(200))
            );

        scenario
            .Step("4.c", "read the public message by the channel route")
            .Rest(HttpMethod.Get, $"/channels/{ch2}/messages/{original}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or("the message is unknown to the channel route", Expect.Status(404).Code(10008))
                    .Or("readable without the bot", Expect.Status(200))
            );

        scenario
            .Step("4.d", "six followups with the key \"0\"")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{fourthToken}", ProbeAuth.None)
            .Json(Followup("ur135 followup"))
            .Times(6)
            .Expect(Expect.Status(200).Or("the limit applies with the key \"0\" alone", LimitReached()));

        // UR-135 5.
        var bothKeys = Interaction()
            .Where("data.id", Json.Is(both))
            .Where("authorizing_integration_owners.0", Json.Is(g2))
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("context", Json.Is(0));
        var fromBoth = bothKeys.Where("channel.permissions", Json.Present).Where("channel.app_permissions", Json.Absent);
        scenario
            .Step("5.run", "UR-135 5: run the global command installed both ways")
            .Human(
                $"As $Operator, in {ch2} of $G2, run the command starting with /probe-ur135a and pick {ch2} for 'where'.",
                HumanCompletion.Command(both).In(ch2)
            )
            .Capture("id", out var fifth)
            .CaptureSecret("token", "interaction-token", out var fifthToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(ch2),
                    fromBoth.Where("app_permissions", Json.Is(ResponseBitsWithoutMention)),
                    alternatives:
                    [
                        ("another app_permissions value once \"1\" is written too", fromBoth.Where("app_permissions", Json.Present)),
                        ("keys and context as expected, another field differs (see the observations)", bothKeys),
                    ]
                )
            );

        scenario.Step("5.a", "answer with a button").Respond(fifth, fifthToken, Message("ur135 both", Button));

        // UR-135 6.
        var asAdministrator = guildOnly.Where("app_permissions", Json.Is(ResponseBits));
        scenario
            .Step("6.run", "UR-135 6: the same guild command with Administrator on @everyone")
            .Human(
                $"ONLY IF $G2 holds your test accounts alone (else type skip): Server Settings > Roles > @everyone, switch Administrator on and save. Every member is administrator until you remove it, right after this step. Then, as $Operator, in {ch2}, run the command starting with /probe-ur135g and pick {ch2} for 'where'.",
                HumanCompletion.Command(guildCommand).In(ch2)
            )
            .Capture("id", out var sixth)
            .CaptureSecret("token", "interaction-token", out var sixthToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(ch2),
                    asAdministrator,
                    alternatives:
                    [
                        (
                            "Administrator adds nothing to the four bits of @everyone",
                            guildOnly.Where("app_permissions", Json.Is(ResponseBitsWithoutMention))
                        ),
                        ("another app_permissions value", guildOnly),
                    ]
                )
            );

        scenario.Step("6.a", "answer").Respond(sixth, sixthToken, Message("ur135 administrator"));

        // Its own step: it is asked even when 6.run was skipped or ran out, after the role may have been changed.
        scenario
            .Step("6.restore", "remove Administrator from @everyone of $G2")
            .Human(
                $"NOW remove Administrator from @everyone of $G2 (Server Settings > Roles) and save, even if you skipped the step before. Then press Enter.",
                HumanCompletion.Enter()
            );

        // UR-135 7.
        var left = Dispatch.Named("GUILD_DELETE").Where("id", Json.Is(g2));
        scenario
            .Step("7.run", "UR-135 7: invite the bot into $G2")
            .Human(
                $"Check that Administrator is off on @everyone of $G2. Then invite the bot into $G2 (install link with the scope bot alone).",
                HumanCompletion.Event(joined)
            );

        scenario
            .Step("7.a", "the bot reads the guild it joined (the cleanup makes it leave again)")
            .Rest(HttpMethod.Get, $"/guilds/{g2}")
            .Cleanup(HttpMethod.Delete, $"/users/@me/guilds/{g2}")
            .Expect(Expect.Status(200));

        scenario
            .Step("7.b", "the bot leaves $G2")
            .Rest(HttpMethod.Delete, $"/users/@me/guilds/{g2}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(handle, window => window.Scope(g2).InOrder(left).Window(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15)));

        scenario
            .Step("7.c", "read the commands of $G2 after the departure")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands")
            .Expect(Expect.Status(403).Code(50001).Or("the authorization survives the departure of the bot", Expect.Status(200)));

        // UR-135 8.
        scenario
            .Step("8.run", "UR-135 8: invite the bot again, then expel it")
            .Human(
                $"Invite the bot into $G2 again (scope bot alone), wait until it is in the member list, then kick it (right click > Kick).",
                HumanCompletion.Event(left)
            );

        scenario
            .Step("8.a", "read the commands of $G2 after the expulsion")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands")
            .Expect(Expect.Status(403).Code(50001).Or("the authorization survives the expulsion of the bot", Expect.Status(200)));

        // UR-125 7.
        var click = Interaction()
            .Where("data.custom_id", Json.Is(Button))
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("member.user.id", Json.Is(second));
        var userKeyOnly = click.Where("authorizing_integration_owners.0", Json.Absent);
        scenario
            .Step("8.click", "UR-125 7: $Second clicks the button of step 5 after the expulsion")
            .Human(
                $"As $Second (who has NOT installed the application), in {ch2} of $G2, click the button 'Probe: click me' of the message of step 5.",
                HumanCompletion.Component(Button).By(HumanActor.Second).In(ch2)
            )
            .Capture("id", out var clicked)
            .CaptureSecret("token", "interaction-token", out var clickedToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(ch2),
                    userKeyOnly.Where("app_permissions", Json.Is(ResponseBitsWithoutMention)),
                    alternatives:
                    [
                        (
                            "the key \"0\" is still written after the expulsion",
                            click.Where("authorizing_integration_owners.0", Json.Present)
                        ),
                        ("\"1\" alone, another app_permissions value", userKeyOnly),
                    ]
                )
            );

        scenario.Step("8.b", "answer the click").Respond(clicked, clickedToken, Message("ur135 click after expulsion"));

        // UR-135 9.
        scenario
            .Step("9.run", "UR-135 9: authorize applications.commands alone again")
            .Human(
                $"Authorize the application in $G2 again with the scope applications.commands alone (install link), then press Enter.",
                HumanCompletion.Enter()
            );

        scenario
            .Step("9.a", "read the guild command by its ID")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands/{guildCommand}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(guildCommand))
                    .Or("the command is gone", Expect.Status(404).Code(10063))
                    .Or("the application is not authorized (was step 9 done?)", Expect.Status(403).Code(50001))
            );

        // UR-135 11.
        var changedInG2 = Dispatch.Named("APPLICATION_COMMAND_PERMISSIONS_UPDATE").Where("guild_id", Json.Is(g2));
        var changedInG1 = Dispatch.Named("APPLICATION_COMMAND_PERMISSIONS_UPDATE").Where("guild_id", Json.Is(g1));
        scenario
            .Step("11.g2", "UR-135 11: an administrator changes the command permissions in the guild without the bot")
            .Human(
                $"In $G2, Server Settings > Integrations > the application > the command starting with /probe-ur135g: switch it off for @everyone, save, then press Enter.",
                HumanCompletion.Enter()
            )
            .ExpectDispatches(handle, window =>
                window
                    .Never(changedInG2)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("the bot receives the event of a guild it is not in", other => other.InOrder(changedInG2))
            );

        scenario
            .Step("11.g1", "UR-135 11 control: the same change in the guild of the bot")
            .Human(
                $"In $G1, Server Settings > Integrations > the application > the command starting with /probe-ur135c: switch it off for @everyone and save.",
                HumanCompletion.Event(changedInG1)
            )
            .ExpectDispatches(handle, window =>
                window
                    .InOrder(changedInG1)
                    .Never(changedInG2)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("the event of $G2 arrives late", other => other.InOrder(changedInG2))
            );

        // UR-135 10.
        var installedByUser = Interaction()
            .Where("data.id", Json.Is(userOnly))
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("authorizing_integration_owners.0", Json.Absent)
            .Where("context", Json.Is(0));
        var userInGuild = installedByUser.Where("channel.permissions", Json.Present).Where("channel.app_permissions", Json.Present);
        scenario
            .Step("10.run", "UR-135 10: a user-installed command in the guild of the bot")
            .Human(
                $"As $Operator, in {room}, run the command starting with /probe-ur135u and pick {room} for 'where'.",
                HumanCompletion.Command(userOnly).In(room)
            )
            .Capture("id", out var tenth)
            .CaptureSecret("token", "interaction-token", out var tenthToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(room),
                    userInGuild.Where("app_permissions", Json.Is(ResponseBits)),
                    alternatives:
                    [
                        (
                            "the root app_permissions are not the four bits of $Operator (compare with their permissions in $G1 and with the command of step 10c)",
                            userInGuild
                        ),
                        ("keys and context as expected, another field differs (see the observations)", installedByUser),
                    ]
                )
            );

        scenario.Step("10.a", "answer").Respond(tenth, tenthToken, Message("ur135 user installed in guild"));

        var installedInGuild = Interaction()
            .Where("data.id", Json.Is(control))
            .Where("authorizing_integration_owners.0", Json.Is(g1))
            .Where("context", Json.Is(0));
        scenario
            .Step("10c.run", "UR-135 10 control: the guild command in the guild of the bot")
            .Human(
                $"As $Operator, in {room}, run the command starting with /probe-ur135c and pick {room} for 'where'. If step 11 hid it from you, remove that override first.",
                HumanCompletion.Command(control).In(room)
            )
            .Capture("id", out var witness)
            .CaptureSecret("token", "interaction-token", out var witnessToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(room),
                    installedInGuild.Where("app_permissions", Json.Present).Where("channel.app_permissions", Json.Present),
                    Interaction().Where("app_permissions", Json.Is(ResponseBits)),
                    (
                        "app_permissions are the four response bits, not those of the bot",
                        installedInGuild.Where("app_permissions", Json.Is(ResponseBits))
                    )
                )
            );

        scenario.Step("10c.a", "answer").Respond(witness, witnessToken, Message("ur135 guild control"));

        // Declared last and numbered 0 so that every partial rerun ends on it.
        scenario
            .Step("0.undo", "what to undo by hand")
            .Human(
                $"TO UNDO: (1) Administrator off on @everyone of $G2; (2) kick the bot from $G2 if it is still there; (3) remove the application from $G2 (Server Settings > Integrations); (4) give @everyone of $G2 'Mention @everyone, @here and All Roles' back; (5) once UR-125 and UR-135 are done, remove the application from your account (Authorized Apps). Then press Enter.",
                HumanCompletion.Enter()
            );
    }

    private static ProbeJson CommandBody(string name, string? integrationTypes)
    {
        var installation = integrationTypes is null
            ? string.Empty
            : $", \"integration_types\": {integrationTypes}, \"contexts\": [0, 1, 2]";
        return ProbeJson.FromLiteral(
            $$"""{"name": "{{name}}", "description": "probe: installation without bot", "type": 1{{installation}}, "options": [{"type": 7, "name": "where", "description": "Pick the channel you are in", "required": false}]}"""
        );
    }
}
