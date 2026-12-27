using System.Globalization;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-048: application commands, codes, permissions and <c>PUT</c> (M2-07). The expectation of a step is the hypothesis of the point,
/// which the fake follows: another application is 403 <c>50001</c>; a bot token on the permission <c>PUT</c> is 403 <c>20001</c>; a
/// command with no overwrite answers an empty list; the field codes of hypothesis 4; 30032 (status 400) past 15 message commands;
/// <c>description</c> and <c>options</c> of a user command are ignored and type 4 is not one of a guild route; an entry of a
/// <c>PUT</c> whose <c>id</c> names a command of another type is a new command; names are unique in exact case and <c>null</c> in a
/// <c>PATCH</c> leaves a value alone except for localizations, options and <c>default_member_permissions</c>; the form of a body is
/// judged before the guild (E5 of amendment 05C of ADR 0005). Only guild commands of <c>$G1</c> are written. The steps of the
/// <c>PUT</c> of the list (7) come last: they delete every command of <c>$G1</c>.
/// </summary>
internal sealed class Ur048ApplicationCommands : IProbeScenario
{
    // The most message commands a scope holds (application-commands.mdx): one more is the refusal of step 5.
    private const int MessageCommandLimit = 15;

    /// <inheritdoc />
    public string Id => "UR-048";

    /// <inheritdoc />
    public string Title => "Application commands: codes, permissions and PUT";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var app = scenario.Application;
        var g1 = scenario.Guild("G1");
        var g2 = scenario.GuildWithoutBot("G2");
        var otherBot = scenario.User("OtherBot");
        var unknown = scenario.Unknown;

        // One per step that is expected to create a command: 24 in all.
        scenario.CostsOf(
            Cost.Quota("guild command creations of $G1", 1, "200 per day and guild; up to 32 if Discord accepts what it should refuse"),
            [
                "0.b",
                "4.b",
                .. Enumerable.Range(1, MessageCommandLimit).Select(number => $"5.{number}"),
                "6.a",
                "6.b",
                "7.b",
                "7.c",
                "8.a",
                "8.b",
                "8.d",
            ]
        );
        scenario.CostsOf(
            Cost.Destructive(
                "7.c REPLACES the whole list of commands of $G1 by one command (PUT): every command of the application in $G1 that the run did not create, those made by hand included, is deleted with its permissions and not put back. 0.a stops the run when $G1 already holds commands, and is added to a selection with 7. To keep them, run --steps 0.b,1,2,3,4,5,6,8,9, which sends neither 0.a nor the PUTs of 7"
            ),
            "7.a",
            "7.c"
        );
        scenario.Deviation("every command is a guild command of $G1, named probe-ur048-… (the point allows either scope)");
        scenario.Deviation("1.a names the application of Users:OtherBot, 1.b an application that does not exist");
        scenario.Deviation(
            "5: the refusal is reached with message commands (15 at most), not with 101 slash commands: fewer creations of the daily limit"
        );
        scenario.Deviation(
            "7: every PUT of the list is under step 7, run last (the duplicate name of hypothesis 4 included: 7.a), so that --steps can leave the replacement out"
        );
        scenario.Deviation("8: the overwrites a rename would delete cannot be set with a bot token (20001): 8.g is a human step");
        scenario.Deviation("9 is the addition of M1-ADR-05C (E5): the form of the body before the access to the guild");

        scenario
            .Step("0.a", "list the commands of $G1: the ones step 7 would delete")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0]", Json.Absent)
                    .Or("$G1 already has commands, which step 7 would delete", Expect.Status(200).WithBody("[0].id", Json.Present))
            )
            .Observe("commands that step 7 would delete", "$")
            .Precondition("7");

        scenario
            .Step("0.b", "create the slash command the next steps use")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""{"name": "probe-ur048-a-<run>", "description": "probe"}""")
            .Capture("id", out var command)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{command}")
            .Expect(Expect.Status(201).Or("the command replaced one of the same name", Expect.Status(200)));

        // Step 1: another application.
        scenario
            .Step("1.a", "list the commands of another application")
            .Rest(HttpMethod.Get, $"/applications/{otherBot}/guilds/{g1}/commands")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or("another bot's application, as on its emojis (UR-079)", Expect.Status(403).Code(20012))
                    .Or("unknown application", Expect.Status(404).Code(10002))
            )
            .Observe("error message", "message");

        scenario
            .Step("1.b", "list the commands of an application that does not exist")
            .Rest(HttpMethod.Get, $"/applications/{unknown}/commands")
            .Expect(Expect.Status(403).Code(50001).Or("unknown application", Expect.Status(404).Code(10002)))
            .Observe("error message", "message");

        // Steps 2 and 3: the permissions.
        scenario
            .Step("2", "set the permissions of a command with the bot token")
            .Rest(HttpMethod.Put, $"/applications/{app}/guilds/{g1}/commands/{command}/permissions")
            .Json($$"""{"permissions": []}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(20001)
                    .Or("another refusal", Expect.Status(403).Code(50001))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error message", "message");

        scenario
            .Step("3", "read the permissions of a new command")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands/{command}/permissions")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("permissions[0]", Json.Absent)
                    .Or("no permissions for this command", Expect.Status(404).Code(10066))
            )
            .Observe("answer", "$");

        // Step 4: the field codes. A command Discord accepts after all is removed.
        Refused(
            scenario,
            "4.a",
            "a name with a capital letter and a space",
            app,
            g1,
            """{"name": "probe-ur048 Bad", "description": "probe"}""",
            "name",
            "STRING_TYPE_REGEX"
        );
        scenario
            .Step("4.b", "create a second slash command")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""{"name": "probe-ur048-b-<run>", "description": "probe"}""")
            .Capture("id", out var second)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{second}")
            .Expect(Expect.Status(201).Or("the command replaced one of the same name", Expect.Status(200)));
        scenario
            .Step("4.c", "rename it to the name of the first")
            .Rest(HttpMethod.Patch, $"/applications/{app}/guilds/{g1}/commands/{second}")
            .Json($$"""{"name": "probe-ur048-a-<run>"}""")
            .Expect(FormError("name", "APPLICATION_COMMAND_NAME_ALREADY_EXISTS").Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");
        Refused(
            scenario,
            "4.d",
            "a required option after an optional one",
            app,
            g1,
            """{"name": "probe-ur048-d-<run>", "description": "probe", "options": [{"type": 3, "name": "a", "description": "d"}, {"type": 3, "name": "b", "description": "d", "required": true} ] }""",
            "options.1.required",
            "APPLICATION_COMMAND_OPTIONS_REQUIRED_INVALID_ORDER"
        );
        Refused(
            scenario,
            "4.e",
            "two options of the same name",
            app,
            g1,
            """{"name": "probe-ur048-e-<run>", "description": "probe", "options": [{"type": 3, "name": "a", "description": "d"}, {"type": 3, "name": "a", "description": "d"} ] }""",
            "options.1.name",
            "APPLICATION_COMMAND_OPTIONS_NAME_ALREADY_EXISTS"
        );
        Refused(
            scenario,
            "4.f",
            "a subcommand beside a value option",
            app,
            g1,
            """{"name": "probe-ur048-f-<run>", "description": "probe", "options": [{"type": 1, "name": "s", "description": "d"}, {"type": 3, "name": "a", "description": "d"} ] }""",
            "options",
            "APPLICATION_COMMAND_OPTIONS_TYPE_INVALID"
        );
        Refused(
            scenario,
            "4.g",
            "autocomplete on an option with choices",
            app,
            g1,
            """{"name": "probe-ur048-g-<run>", "description": "probe", "options": [{"type": 3, "name": "a", "description": "d", "autocomplete": true, "choices": [{"name": "c", "value": "v"} ] } ] }""",
            "options.0.autocomplete",
            "APPLICATION_COMMAND_OPTIONS_AUTOCOMPLETE_CHOICES"
        );

        // Step 6: user commands, and the type of an entry point on a guild route.
        scenario
            .Step("6.a", "a user command with a description and an option")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json(
                $$"""{"type": 2, "name": "probe-ur048-u1-<run>", "description": "y", "options": [{"type": 3, "name": "a", "description": "d"} ] }"""
            )
            .CaptureIfCreated("id", out var userCommand)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{userCommand}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("description", Json.Is(string.Empty))
                    .WithBody("options", Json.Absent)
                    .Or("a form error", Expect.Status(400).Code(50035))
            )
            .Observe("description", "description")
            .Observe("options", "options");

        scenario
            .Step("6.b", "a user command with an option that is not valid")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""{"type": 2, "name": "probe-ur048-u2-<run>", "options": [{"type": 3, "name": "Bad Name"} ] }""")
            .CaptureIfCreated("id", out var userWithBadOption)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{userWithBadOption}")
            .Expect(Expect.Status(201).Or("the option is validated", Expect.Status(400).Code(50035)))
            .Observe("errors tree", "errors");

        Refused(
            scenario,
            "6.c",
            "a command of type 4 (entry point) on a guild route",
            app,
            g1,
            """{"type": 4, "name": "probe-ur048-ep-<run>", "description": "probe", "handler": 1}""",
            "type",
            "BASE_TYPE_CHOICES"
        );

        // Step 8: names, the fields of a guild route and null in a PATCH.
        scenario
            .Step("8.a", "a user command with capital letters")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""{"type": 2, "name": "probe-ur048-Case-<run>"}""")
            .CaptureIfCreated("id", out var upper)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{upper}")
            .Expect(Expect.Status(201));

        scenario
            .Step("8.b", "the same name in lower case: another command")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""{"type": 2, "name": "probe-ur048-case-<run>"}""")
            .CaptureIfCreated("id", out var lower)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{lower}")
            .Expect(
                Expect
                    .Status(201)
                    .Or("the same command, replaced", Expect.Status(200))
                    .Or("the name is taken", Expect.Status(400).Code(50035))
            );

        scenario
            .Step("8.c", "dm_permission, contexts and integration_types on a guild command")
            .Rest(HttpMethod.Patch, $"/applications/{app}/guilds/{g1}/commands/{command}")
            .Json($$"""{"dm_permission": false, "contexts": [0], "integration_types": [0]}""")
            .Expect(Expect.Status(200).Or("refused on a guild route", Expect.Status(400).Code(50035)))
            .Observe("errors tree", "errors");

        scenario
            .Step("8.d", "a slash command with localizations, an option and default permissions")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json(
                $$"""{"name": "probe-ur048-n-<run>", "description": "probe", "name_localizations": {"fr": "sonde-ur048-<run>"}, "default_member_permissions": "8", "options": [{"type": 3, "name": "a", "description": "d"} ] }"""
            )
            .Capture("id", out var cleared)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{cleared}")
            .Expect(Expect.Status(201).Or("the command replaced one of the same name", Expect.Status(200)));

        scenario
            .Step("8.e", "null on the name and the description: unchanged")
            .Rest(HttpMethod.Patch, $"/applications/{app}/guilds/{g1}/commands/{cleared}")
            .Json($$"""{"name": null, "description": null}""")
            .Expect(Expect.Status(200).WithBody("description", Json.Is("probe")).Or("a form error", Expect.Status(400).Code(50035)))
            .Observe("name", "name");

        scenario
            .Step("8.f", "null on the localizations, the options and the default permissions: cleared")
            .Rest(HttpMethod.Patch, $"/applications/{app}/guilds/{g1}/commands/{cleared}")
            .Json($$"""{"name_localizations": null, "options": null, "default_member_permissions": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("name_localizations", Json.AbsentOrNull)
                    .WithBody("options[0]", Json.Absent)
                    .WithBody("default_member_permissions", Json.Null)
                    .Or("a form error", Expect.Status(400).Code(50035))
            )
            .Observe("command", "$");

        scenario
            .Step("8.g", "renaming a command drops its permission overwrites")
            .NotAutomated(
                "the overwrites are set by a person in the settings of the guild (a bot token answers 20001); intended: after a rename, the permissions of the command are empty (or 404 10066)"
            );

        // Step 5: the limit of message commands.
        for (var i = 1; i <= MessageCommandLimit + 1; i++)
        {
            var number = i.ToString(CultureInfo.InvariantCulture);
            var last = i > MessageCommandLimit;
            var expectation = last
                ? Expect.Status(400).Code(30032).Or("accepted", Expect.Status(201))
                : Expect.Status(201).Or("the limit is met sooner", Expect.Status(400).Code(30032));
            var step = scenario
                .Step("5." + number, last ? "the 16th message command: the refusal" : $"message command {number} of {MessageCommandLimit}")
                .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
                .Json(ProbeJson.FromLiteral($$"""{"type": 3, "name": "probe-ur048-m{{number}}-<run>"}"""))
                .CaptureIfCreated("id", out var message, "message" + number)
                .Expect(expectation);
            step.Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{message}");
        }

        // Step 9: the form before the access.
        scenario
            .Step("9", "PUT an object instead of a list on a guild the bot is not in")
            .Rest(HttpMethod.Put, $"/applications/{app}/guilds/{g2}/commands")
            .Json($$"""{}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .Or("the access is judged first", Expect.Status(403).Code(50001))
                    .Or("the guild is hidden", Expect.Status(404).Code(10004))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        // Step 7, last: the PUT of the list.
        scenario
            .Step("7.a", "PUT two commands of the same name: refused whole")
            .Rest(HttpMethod.Put, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""[{"name": "probe-ur048-p-<run>", "description": "d"}, {"name": "probe-ur048-p-<run>", "description": "d"}]""")
            .CaptureIfCreated("[0].id", out var duplicate)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{duplicate}")
            .Expect(FormError("1.name", "APPLICATION_COMMAND_NAME_ALREADY_EXISTS").Or("accepted", Expect.Status(200)))
            .Observe("errors tree", "errors");

        scenario
            .Step("7.b", "create a user command")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""{"type": 2, "name": "probe-ur048-put-<run>"}""")
            .Capture("id", out var replaced)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{replaced}")
            .Expect(Expect.Status(201).Or("the command replaced one of the same name", Expect.Status(200)));

        scenario
            .Step("7.c", "PUT a slash command that carries the id of the user command")
            .Rest(HttpMethod.Put, $"/applications/{app}/guilds/{g1}/commands")
            .Json($$"""[{"id": {{replaced}}, "type": 1, "name": "probe-ur048-z-<run>", "description": "d"}]""")
            .CaptureIfCreated("[0].id", out var written)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{written}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(1))
                    .WithBody("[0].name", Json.Present)
                    .WithBody("[1]", Json.Absent)
                    .Or("refused", Expect.Status(400).Code(50035))
            )
            .Observe("command written", "[0]");

        scenario
            .Step("7.d", "read the user command: nobody claimed it, so it is gone")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands/{replaced}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10063)
                    .Or("the id was kept by the new command", Expect.Status(200).WithBody("type", Json.Is(1)))
                    .Or("the user command is kept", Expect.Status(200).WithBody("type", Json.Is(2)))
            );
    }

    private static RestExpectation FormError(string path, string code) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError(path, code)
            .Or("another code on the field", Expect.Status(400).Code(50035).FieldErrorPresent(path))
            .Or("another error tree", Expect.Status(400).Code(50035));

    // A creation that Discord is expected to refuse; the command it would create after all is removed.
    private static void Refused(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref app,
        Ref guild,
        string body,
        string path,
        string code
    )
    {
        var step = scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{guild}/commands")
            .Json(ProbeJson.FromLiteral(body))
            .CaptureIfCreated("id", out var created, "unexpected" + number.Replace('.', '-'))
            .Expect(FormError(path, code).Or("accepted", Expect.Status(201)))
            .Observe("errors tree", "errors");
        step.Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{guild}/commands/{created}");
    }
}
