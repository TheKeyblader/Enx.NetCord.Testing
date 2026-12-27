using System.Globalization;
using System.Text;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-051: application commands, size, bounds, daily limit and localized lists (completes UR-048). The expectation of a step is the
/// hypothesis of the point, which the fake follows: more than 8000 characters is 400 <c>50035</c> <c>APPLICATION_COMMAND_TOO_LARGE</c>
/// at the root (under the index in a <c>PUT</c>), numbers as choice values do not count and only the longest localization of a field
/// does; a minimum above its maximum is <c>NUMBER_TYPE_MIN</c> on the maximum; a list without <c>with_localizations</c> writes the
/// texts of the locale of <c>X-Discord-Locale</c>, else of <c>Accept-Language</c>, with no fallback between locales. The daily limit
/// is never reached on purpose. The localized lists (4) run first, while the command of the run is the only one of <c>$G1</c>.
/// </summary>
internal sealed class Ur051CommandLimits : IProbeScenario
{
    // "probe-ur051-x-" and the six digits of the run marker.
    private const int NameLength = 20;
    private const string Description = "probe";
    private const int MaxTextLength = 100;
    private const int MaxChoices = 25;
    private const int NumericChoices = 10;

    // The option "c" and its choices: its name, its description and the ten-character names of the choices; the values are numbers.
    private const int NumericCounted = 2 + (NumericChoices * 10);

    /// <inheritdoc />
    public string Id => "UR-051";

    /// <inheritdoc />
    public string Title => "Application commands: size, bounds, daily limit and localized lists";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var app = scenario.Application;
        var g1 = scenario.Guild("G1");

        // One per step that is expected to create a command: 4 in all.
        scenario.CostsOf(
            Cost.Quota("guild command creations of $G1", 1, "200 per day and guild; up to 9 if Discord accepts what it should refuse"),
            "4.a",
            "1.a",
            "1.c",
            "1.d"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "5 sends a PUT of one command of 8001 characters, expected to be refused: if Discord accepts it, every command of the application in $G1, those made by hand included, is REPLACED with its permissions and not put back. 0.a stops the run when $G1 already holds commands, and is added to a selection with 4 or 5. To keep them, run --steps 1,2,3, which sends neither 0.a nor 5 (4 needs an empty list)"
            ),
            "5"
        );
        scenario.Deviation("every command is a guild command of $G1, named probe-ur051-… (the point's procedure creates global ones)");
        scenario.Deviation("4 runs first and reads [0] of the list: $G1 must hold no command before the run");
        scenario.Deviation("4.g (both headers) is added: which one wins");
        scenario.Deviation("1.c and 1.d fix the count at exactly 8000 characters: numbers as choice values, and a localization per field");
        scenario.Deviation("3: the daily limit is not reached on purpose");

        scenario
            .Step("0.a", "list the commands of $G1: none is expected")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0]", Json.Absent)
                    .Or(
                        "$G1 already has commands, which an accepted PUT (5) would delete",
                        Expect.Status(200).WithBody("[0].id", Json.Present)
                    )
            )
            .Observe("commands that step 5 would delete if accepted", "$")
            .Precondition("4", "5");

        DescribeLists(scenario, app, g1);
        DescribeSize(scenario, app, g1);
        DescribeBounds(scenario, app, g1);

        scenario
            .Step("3", "the 201st creation of a day")
            .NotAutomated(
                "reaching it would use up the daily creations of the application in the guild; intended: 400 30034 (alternative 429 with retry_after), a sliding window of 24 h, edits, deletions and unchanged commands of a PUT not counted"
            );

        scenario
            .Step("5", "PUT a list whose command has 8001 characters")
            .Rest(HttpMethod.Put, $"/applications/{app}/guilds/{g1}/commands")
            .Json(ProbeJson.FromLiteral("[" + Command("p", 8001) + "]"))
            .CaptureIfCreated("[0].id", out var listed)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{listed}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("0", "APPLICATION_COMMAND_TOO_LARGE")
                    .Or(
                        "the error is at the root",
                        Expect.Status(400).Code(50035).FieldError(string.Empty, "APPLICATION_COMMAND_TOO_LARGE")
                    )
                    .Or("another error tree", Expect.Status(400).Code(50035))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");
    }

    private static void DescribeLists(ScenarioBuilder scenario, Ref app, Ref g1)
    {
        scenario
            .Step("4.a", "create a command localized in fr only")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{g1}/commands")
            .Json(
                $$"""{"name": "probe-ur051-l-<run>", "description": "probe", "name_localizations": {"fr": "sonde-ur051-<run>"}, "description_localizations": {"fr": "essai"}, "options": [{"type": 3, "name": "a", "description": "d", "name_localizations": {"fr": "b"} } ] }"""
            )
            .Capture("id", out var localized)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{g1}/commands/{localized}")
            .Expect(Expect.Status(201).Or("the command replaced one of the same name", Expect.Status(200)));

        var french = Expect
            .Status(200)
            .WithBody("[0].name_localized", Json.Present)
            .WithBody("[0].description_localized", Json.Is("essai"))
            .WithBody("[0].options[0].name_localized", Json.Is("b"))
            .WithBody("[0].name_localizations", Json.AbsentOrNull)
            .Or("the dictionaries are written", Expect.Status(200).WithBody("[0].name_localizations.fr", Json.Present))
            .Or("no localized text", Expect.Status(200).WithBody("[0].description_localized", Json.AbsentOrNull));

        scenario
            .Step("4.b", "list with Accept-Language: fr")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Header("Accept-Language", "fr")
            .Expect(french)
            .Observe("command listed", "[0]");

        scenario
            .Step("4.c", "list with X-Discord-Locale: fr")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Header("X-Discord-Locale", "fr")
            .Expect(french)
            .Observe("command listed", "[0]");

        scenario
            .Step("4.d", "list with with_localizations=true and Accept-Language: fr")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Query("with_localizations", "true")
            .Header("Accept-Language", "fr")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].name_localizations.fr", Json.Present)
                    .WithBody("[0].description_localizations.fr", Json.Is("essai"))
                    .WithBody("[0].description_localized", Json.AbsentOrNull)
                    .Or(
                        "the dictionaries and the localized text",
                        Expect
                            .Status(200)
                            .WithBody("[0].description_localizations.fr", Json.Is("essai"))
                            .WithBody("[0].description_localized", Json.Is("essai"))
                    )
            )
            .Observe("command listed", "[0]");

        var none = Expect
            .Status(200)
            .WithBody("[0].id", Json.Present)
            .WithBody("[0].name_localized", Json.AbsentOrNull)
            .WithBody("[0].description_localized", Json.AbsentOrNull)
            .Or("a fr text is written", Expect.Status(200).WithBody("[0].description_localized", Json.Is("essai")));

        scenario
            .Step("4.e", "list with Accept-Language: fr-CA: no fallback to fr")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Header("Accept-Language", "fr-CA")
            .Expect(none)
            .Observe("command listed", "[0]");

        scenario
            .Step("4.f", "list with no locale header")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Expect(none)
            .Observe("command listed", "[0]");

        scenario
            .Step("4.g", "list with X-Discord-Locale: fr and Accept-Language: en-US")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g1}/commands")
            .Header("X-Discord-Locale", "fr")
            .Header("Accept-Language", "en-US")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].description_localized", Json.Is("essai"))
                    .Or("Accept-Language wins", Expect.Status(200).WithBody("[0].description_localized", Json.AbsentOrNull))
            )
            .Observe("command listed", "[0]");
    }

    private static void DescribeSize(ScenarioBuilder scenario, Ref app, Ref g1)
    {
        var accepted = Expect.Status(201);
        var tooLarge = Expect
            .Status(400)
            .Code(50035)
            .FieldError(string.Empty, "APPLICATION_COMMAND_TOO_LARGE")
            .Or("another code at the root", Expect.Status(400).Code(50035).FieldErrorPresent(string.Empty))
            .Or("another error tree", Expect.Status(400).Code(50035))
            .Or("accepted", Expect.Status(201));

        Create(
            scenario,
            "1.a",
            "a command of exactly 8000 characters",
            app,
            g1,
            Command("s", 8000),
            accepted.Or("8000 characters are too many", Expect.Status(400).Code(50035))
        );
        Create(scenario, "1.b", "a command of 8001 characters", app, g1, Command("t", 8001), tooLarge);
        Create(
            scenario,
            "1.c",
            "8000 characters, with number values of choices on top",
            app,
            g1,
            Command("u", 8000, numeric: true),
            accepted.Or("number values count", Expect.Status(400).Code(50035))
        );
        Create(
            scenario,
            "1.d",
            "8000 characters, with localizations no longer than the default texts",
            app,
            g1,
            Command(
                "v",
                8000,
                localizations: """, "name_localizations": {"fr": "sonde-ur051-v-<run>"}, "description_localizations": {"fr": "sonde"}"""
            ),
            accepted.Or("every localization counts", Expect.Status(400).Code(50035))
        );
        Create(
            scenario,
            "1.e",
            "8000 characters, with a description localization one character longer",
            app,
            g1,
            Command("w", 8000, localizations: """, "description_localizations": {"fr": "sondes"}"""),
            tooLarge
        );
    }

    private static void DescribeBounds(ScenarioBuilder scenario, Ref app, Ref g1)
    {
        Create(
            scenario,
            "2.a",
            "an integer option whose min_value is above its max_value",
            app,
            g1,
            """{"name": "probe-ur051-m-<run>", "description": "probe", "options": [{"type": 4, "name": "n", "description": "d", "min_value": 10, "max_value": 5} ] }""",
            Bounds("options.0.max_value")
        );
        Create(
            scenario,
            "2.b",
            "a string option whose min_length is above its max_length",
            app,
            g1,
            """{"name": "probe-ur051-n-<run>", "description": "probe", "options": [{"type": 3, "name": "s", "description": "d", "min_length": 10, "max_length": 5} ] }""",
            Bounds("options.0.max_length")
        );
    }

    private static RestExpectation Bounds(string path) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError(path, "NUMBER_TYPE_MIN")
            .Or("another code on the maximum", Expect.Status(400).Code(50035).FieldErrorPresent(path))
            .Or("another error tree", Expect.Status(400).Code(50035))
            .Or("accepted", Expect.Status(201));

    // A creation whose command, when there is one, is removed.
    private static void Create(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref app,
        Ref guild,
        string body,
        RestExpectation expectation
    )
    {
        var step = scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{guild}/commands")
            .Json(ProbeJson.FromLiteral(body))
            .CaptureIfCreated("id", out var created, "created" + number.Replace('.', '-'))
            .Expect(expectation)
            .Observe("errors tree", "errors");
        step.Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{guild}/commands/{created}");
    }

    // A slash command whose counted characters are exactly `size` (before the localizations): the name, the description, and two string
    // options of one-character names and descriptions whose choices count their names and values.
    private static string Command(string letter, int size, bool numeric = false, string localizations = "")
    {
        var full = string.Join(",", Enumerable.Range(0, MaxChoices).Select(i => Choice(i, MaxTextLength, MaxTextLength)));
        var rest = size - NameLength - Description.Length - 2 - (MaxChoices * 2 * MaxTextLength) - 2 - (numeric ? NumericCounted : 0);
        var whole = rest / (2 * MaxTextLength);
        var last = rest - (whole * 2 * MaxTextLength);
        var second = string.Join(
            ",",
            Enumerable
                .Range(0, whole)
                .Select(i => Choice(i, MaxTextLength, MaxTextLength))
                .Append(Choice(whole, last - (last / 2), last / 2))
        );

        var body = new StringBuilder()
            .Append(
                CultureInfo.InvariantCulture,
                $$"""{"name": "probe-ur051-{{letter}}-<run>", "description": "{{Description}}"{{localizations}}, "options": ["""
            )
            .Append(CultureInfo.InvariantCulture, $$"""{"type": 3, "name": "a", "description": "d", "choices": [{{full}}]},""")
            .Append(CultureInfo.InvariantCulture, $$"""{"type": 3, "name": "b", "description": "d", "choices": [{{second}}]}""");
        if (numeric)
        {
            var numbers = string.Join(
                ",",
                Enumerable
                    .Range(0, NumericChoices)
                    .Select(i =>
                        string.Create(CultureInfo.InvariantCulture, $$"""{"name": "number-00{{i}}", "value": {{1000000000000L + i}}}""")
                    )
            );
            body.Append(CultureInfo.InvariantCulture, $$""",{"type": 4, "name": "c", "description": "d", "choices": [{{numbers}}]}""");
        }

        return body.Append("]}").ToString();
    }

    // A string choice with a unique name and value of the given lengths.
    private static string Choice(int index, int nameLength, int valueLength)
    {
        var prefix = index.ToString("D3", CultureInfo.InvariantCulture);
        var name = prefix + new string('n', nameLength - prefix.Length);
        var value = prefix + new string('v', valueLength - prefix.Length);
        return $$"""{"name": "{{name}}", "value": "{{value}}"}""";
    }
}
