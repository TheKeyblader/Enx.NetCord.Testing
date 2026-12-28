using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-004: <c>PATCH /channels/{channel_id}</c>, the messages and the order of the validation errors. Steps 1 to 5 are the
/// procedure of the point; steps 6 to 13 are the questions its first run left open. The expectation of a step is what the fake
/// answers today (after PAR-ERR-03H): what three runs observed, and a hypothesis elsewhere. What the fake answered before stays
/// a named alternative. Since M4-REST-10 (ADR 0018) the fake models the features of a guild: it answers as a guild without
/// <c>NEWS</c> unless a test gives it the feature, and refuses a media channel to a bot (24.g). Steps 14 to 23 close the limits of the third run (MP-UR004E): two conversions in one body, the cut of
/// the constraints, the boolean strings, the list of ten values, the bounds of the enumeration, the values that are no
/// <c>int32</c>, the other <c>$ref</c> enumerations and the creations. Step 24 asks for <c>CHANNEL_TYPE_CHANGE_INVALID</c> on a
/// category, a stage, a forum and a media channel (MP-UR004D), then sends two enumerations of step 21 to the forum. Steps 14
/// and later create what they need, so that <c>--steps 14,15,…</c> runs them alone.
/// </summary>
internal sealed class Ur004PatchChannel : IProbeScenario
{
    private const string EmptyNameLength = "Must be between 1 and 100 in length.";
    private const string EmptyNameInvalid = "Channel name cannot be \"\"";
    private const string MustBeBoolean = "Must be either true or false.";
    private const string TypeNotChangeable = "This channel's type cannot be changed";
    private const string ChoicesTextOnly = "Value must be one of (0,).";
    private const string ChoicesWithNews = "Value must be one of (0, 5).";
    private const string GuildTypeList = "Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16, 21).";
    private const string SpecTypeList = "Value must be one of (0, 2, 4, 5, 13, 14, 15).";

    private static string NotAnEnumValue(string shown) => $"Value \"{shown}\" is not a valid enum value.";

    private static string NotAnInt32(string shown) => $"Value \"{shown}\" is not int32.";

    /// <inheritdoc />
    public string Id => "UR-004";

    /// <inheritdoc />
    public string Title => "PATCH /channels/{channel_id}: messages and order of errors";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var ch2 = scenario.Channel("CH2");
        var operatorUser = scenario.User("Operator");

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1.
        var channel = scenario.TempTextChannel(g1, "ur004", replaces: "CH1");

        // Every POST that creates a channel: most of them are expected to be refused. The one of the preparation stands whatever the steps.
        var created = Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild");
        scenario.Costs(created);
        scenario.CostsOf(
            created,
            "11.a",
            "12.a",
            "12.b",
            "12.d",
            "12.e",
            "12.f",
            "12.g",
            "16.b",
            "16.c",
            "20.a",
            "20.b",
            "20.c",
            "20.d",
            "23",
            "24.a",
            "24.c",
            "24.e",
            "24.g"
        );
        scenario.Deviation(
            "14 to 24 are not in the procedure: they close the limits of the third run (MP-UR004E, MP-UR004D). Each group creates the channels it needs, so --steps 14,15,16,17,18,19,20,21,22,23,24 runs them alone"
        );
        scenario.Deviation(
            "22.b sends an invalid name (one character) with the invalid verification_level, so that PATCH /guilds/$G1 is refused whatever Discord does with the level; nothing is restored: if the guild was changed all the same, put back by hand the name and the verification_level answered to 22.a, kept in the journal"
        );

        // Step 1: the number fields and the boolean field.
        scenario
            .Step("1.a", "rate_limit_per_user below the minimum")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.")
            );

        scenario
            .Step("1.b", "rate_limit_per_user above the maximum")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": 21601}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_MAX", "int value should be less than or equal to 21600.")
            );

        scenario
            .Step("1.c", "rate_limit_per_user is not a number")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": "x"}""")
            .Expect(Expect.Status(400).Code(50035).FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int."));

        scenario
            .Step("1.d", "nsfw is not a boolean")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": "x"}""")
            .Expect(Expect.Status(400).Code(50035).FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean));

        // Step 2: the type and the parent.
        scenario
            .Step("2.a", "type differs from the channel type")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 2}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    .Or("guild with NEWS", Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("2.b", "unknown parent")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            // A Ref hole is rendered as a quoted JSON string: {"parent_id": "1"}.
            .Json($$"""{"parent_id": {{scenario.Unknown}} }""")
            .Expect(Expect.Status(400).Code(50035).FieldError("parent_id", "CHANNEL_PARENT_INVALID"))
            .Observe("parent error message", "errors.parent_id._errors[0].message");

        // Step 3: a structural error on a channel that does not exist, then on one of a guild without the bot.
        scenario
            .Step("3.a", "structural error on a channel that does not exist")
            .Rest(HttpMethod.Patch, $"/channels/{scenario.Unknown}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(404).Code(10003).Or("structure checked first", Expect.Status(400).Code(50035)));

        scenario
            .Step("3.b", "structural error on a channel of a guild without the bot")
            .Rest(HttpMethod.Patch, $"/channels/{ch2}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(403).Code(50001).Or("structure checked first", Expect.Status(400).Code(50035)));

        // Step 4: the bot opens a 1:1 DM with the operator, then patches its name.
        scenario
            .Step("4.a", "open a 1:1 DM with the operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            // The run opened this DM: closing it at the end is part of the cleanup (messages are kept, the DM only leaves the list).
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(1)))
            .Observe("dm channel on creation", "$");

        scenario
            .Step("4.b", "PATCH the name of the DM")
            .Rest(HttpMethod.Patch, $"/channels/{dm}")
            .Json($$"""{"name": "x"}""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(dm)).WithBody("type", Json.Is(1)).WithBody("name", Json.AbsentOrNull))
            .Observe("dm channel after the patch", "$");

        // Step 5: every field wrong at once: one 50035 that gathers the form and the rule of the name, without the type.
        scenario
            .Step("5", "name, rate_limit_per_user and type wrong in one request")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "rate_limit_per_user": -1, "type": 2}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN")
                    .WithBody("errors.type", Json.Absent)
                    .Or(
                        "type gathered with the form",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldErrorPresent("name")
                            .FieldErrorPresent("rate_limit_per_user")
                            .FieldErrorPresent("type")
                    )
            )
            .Observe("errors tree", "errors");

        // Step 6: what step 1 and step 5 left open on the form of the body. A body boolean is true, false, 1, 0, "true" or "false" for
        // the fake ("false" is extrapolated, steps 15 ask it). The channel is the temporary one, deleted at the end.
        scenario
            .Step("6.a", "nsfw is the number 1")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": 1}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nsfw", Json.Is(true))
                    .Or(
                        "a number is refused (the guess before the 2nd run)",
                        Expect.Status(400).Code(50035).FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    )
            );

        scenario
            .Step("6.b", "empty name alone")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": ""}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                    .Or(
                        "only the length is refused",
                        Expect.Status(400).Code(50035).FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    )
            );

        scenario
            .Step("6.c", "empty name and unknown parent in one request")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "parent_id": {{scenario.Unknown}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                    .WithBody("errors.parent_id", Json.Absent)
                    .Or(
                        "parent gathered with the form",
                        Expect.Status(400).Code(50035).FieldErrorPresent("name").FieldError("parent_id", "CHANNEL_PARENT_INVALID")
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.d", "nsfw is the number 0")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": 0}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nsfw", Json.Is(false))
                    .Or("0 is refused", Expect.Status(400).Code(50035).FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean))
            );

        scenario
            .Step("6.e", "nsfw is the number 2")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": 2}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or("any non-zero number is true", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
            );

        scenario
            .Step("6.f", "nsfw is the number -1")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": -1}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or("any non-zero number is true", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
            );

        scenario
            .Step("6.g", "nsfw is the number 1.0")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": 1.0}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or("1.0 is the number 1", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
            );

        scenario
            .Step("6.h", "nsfw is the number 1.5")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": 1.5}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or("any non-zero number is true", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
            );

        scenario
            .Step("6.i", "nsfw is the string \"true\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": "true"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nsfw", Json.Is(true))
                    .Or(
                        "the text is refused (the fake before PAR-ERR-03H)",
                        Expect.Status(400).Code(50035).FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    )
            );

        // A conversion error cuts the constraints of the body (observed, UR-074).
        scenario
            .Step("6.j", "empty name and rate_limit_per_user that is not a number")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "rate_limit_per_user": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                    .WithBody("errors.name", Json.Absent)
                    .Or(
                        "name and conversion gathered (the fake before PAR-ERR-03H)",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldErrorPresent("name")
                            .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                    )
            )
            .Observe("errors tree", "errors");

        // Step 7: the type. Outside the enumeration: ENUM_TYPE_COERCE, alone (observed).
        scenario
            .Step("7.a", "type outside the enumeration")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 99}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    .Or(
                        "the list of the spec (the fake before PAR-ERR-03G)",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", SpecTypeList)
                    )
                    .Or(
                        "the list of what this channel may be",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    )
                    .Or(
                        "the list of what this channel may be, with NEWS",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews)
                    )
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.b", "empty name and type outside the enumeration")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "type": 99}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    .WithBody("errors.name", Json.Absent)
                    .Or(
                        "name and type gathered, the list of the spec (the fake before PAR-ERR-03G)",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                            .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                            .FieldError("type", "BASE_TYPE_CHOICES", SpecTypeList)
                    )
                    .Or(
                        "name and type gathered",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                            .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                            .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    )
                    .Or(
                        "type judged after the form",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                            .WithBody("errors.type", Json.Absent)
                    )
            )
            .Observe("errors tree", "errors");

        // What else the type refuses (third run): a text that is no number, a type of the enumeration that a guild channel cannot have
        // (1, 11: the list of ten values), a type of the list that a text channel cannot become (21, 6: the list of this channel).
        scenario
            .Step("7.c", "type is a string that is no number")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "NUMBER_TYPE_COERCE", NotAnInt32("x"))
                    .Or(
                        "not an enum value (the fake before PAR-ERR-03H)",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("x"))
                    )
                    .Or("another error on type", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.d", "type 1 (DM) on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 1}""")
            .Expect(ListOfTen("1"))
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.e", "type 11 (public thread) on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 11}""")
            .Expect(ListOfTen("11"))
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.f", "type 21 (exposed by NetCord, not in the docs)")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 21}""")
            .Expect(ListOfThisChannel("21"))
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.g", "type 6 (no type of the docs)")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 6}""")
            .Expect(ListOfThisChannel("6"))
            .Observe("type error message", "errors.type._errors[0].message");

        // The spelling of the integer in a string: read tolerantly (observed for "00", "+0" and " 0"). The channel is a text channel,
        // so the type 0 is its own: a 200 that changes nothing.
        scenario
            .Step("7.h", "type is the string \"0\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": "0"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(0))
                    .Or("a string is refused", Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("0")))
            );

        scenario
            .Step("7.i", "type is the string \"00\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": "00"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(0))
                    .Or(
                        "leading zeros are refused",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("00"))
                    )
            );

        scenario
            .Step("7.j", "type is the string \"+0\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": "+0"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(0))
                    .Or(
                        "a sign is refused (the fake before PAR-ERR-03H)",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("+0"))
                    )
            );

        scenario
            .Step("7.k", "type is the string \" 0\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": " 0"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(0))
                    .Or(
                        "a space is refused (the fake before PAR-ERR-03H)",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue(" 0"))
                    )
            );

        // Step 8: a body that is not JSON, on a channel that does not exist (E4: the scope comes before the body).
        scenario
            .Step("8", "malformed body on a channel that does not exist")
            .Rest(HttpMethod.Patch, $"/channels/{scenario.Unknown}")
            .RawBody("{")
            .Expect(Expect.Status(404).Code(10003).Or("body parsed first", Expect.Status(400).Code(50109)))
            .Observe("error message", "message");

        // Step 9: the keys of a guild channel on a DM are ignored without being validated (E8, UR-064).
        scenario
            .Step("9", "rate_limit_per_user below the minimum on the DM of step 4")
            .Rest(HttpMethod.Patch, $"/channels/{dm}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(dm))
                    .WithBody("type", Json.Is(1))
                    .Or(
                        "the guild schema is applied to the DM",
                        Expect.Status(400).Code(50035).FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN")
                    )
            )
            .Observe("dm channel after the patch", "$");

        // Step 10: a boolean query parameter that is not a boolean: the same code and message as a body boolean (observed on the three
        // routes).
        scenario
            .Step("10", "with_counts is not a boolean")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Query("with_counts", "maybe")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("with_counts", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or(
                        "a coercion message (the fake before PAR-ERR-03F)",
                        Expect.Status(400).Code(50035).FieldError("with_counts", "BOOLEAN_TYPE_COERCE", "Value \"maybe\" is not boolean.")
                    )
                    .Or("the query is not validated", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("10.b", "with_counts is not a boolean, on the guilds of the bot")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Query("with_counts", "maybe")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("with_counts", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or(
                        "a coercion message",
                        Expect.Status(400).Code(50035).FieldError("with_counts", "BOOLEAN_TYPE_COERCE", "Value \"maybe\" is not boolean.")
                    )
                    .Or("the query is not validated", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("10.c", "with_localizations is not a boolean, on the commands of the application")
            .Rest(HttpMethod.Get, $"/applications/{scenario.Application}/commands")
            .Query("with_localizations", "maybe")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("with_localizations", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or(
                        "a coercion message",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("with_localizations", "BOOLEAN_TYPE_COERCE", "Value \"maybe\" is not boolean.")
                    )
                    .Or("the query is not validated", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        // Step 11: a voice channel never converts (observed: CHANNEL_TYPE_CHANGE_INVALID). 11.c to 11.f: the phase of the refusal, its
        // own type, another type, another enumeration.
        scenario
            .Step("11.a", "create a temporary voice channel")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-voice-<run>", "type": 2}""")
            .Capture("id", out var voice)
            .Cleanup(HttpMethod.Delete, $"/channels/{voice}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));

        scenario
            .Step("11.b", "turn the voice channel into a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"type": 0}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID", TypeNotChangeable)
                    .Or(
                        "the list of what this channel may be (the fake before PAR-ERR-03G)",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (2,).")
                    )
                    .Or("the channel is converted", Expect.Status(200).WithBody("type", Json.Is(0)))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("11.c", "empty name and another type on the voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"name": "", "type": 0}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                    .WithBody("errors.type", Json.Absent)
                    .Or(
                        "type refused with the form",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                            .FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID", TypeNotChangeable)
                    )
                    .Or(
                        "type refused alone",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID", TypeNotChangeable)
                            .WithBody("errors.name", Json.Absent)
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("11.d", "the type the voice channel already has")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"type": 2}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(2))
                    .Or(
                        "even its own type is refused",
                        Expect.Status(400).Code(50035).FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID", TypeNotChangeable)
                    )
            );

        scenario
            .Step("11.e", "turn the voice channel into a stage channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"type": 13}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID", TypeNotChangeable)
                    .Or(
                        "the list of what this channel may be",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (2,).")
                    )
                    .Or("the channel is converted", Expect.Status(200).WithBody("type", Json.Is(13)))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("11.f", "video_quality_mode outside its enumeration")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"video_quality_mode": 99}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("video_quality_mode", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    .Or(
                        "the restricted list (the fake before PAR-ERR-03H)",
                        Expect.Status(400).Code(50035).FieldError("video_quality_mode", "BASE_TYPE_CHOICES", "Value must be one of (1, 2).")
                    )
                    .Or("another error", Expect.Status(400).Code(50035).FieldErrorPresent("video_quality_mode"))
            )
            .Observe("video_quality_mode error", "errors.video_quality_mode._errors[0].message");

        // Step 12: the creation of a channel (E12 for the name, E10 for the list of the types). If Discord creates the channel
        // after all, the captured ID lets the cleanup delete it.
        scenario
            .Step("12.a", "create a channel with an empty name")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": ""}""")
            .CaptureIfCreated("id", out var emptyName)
            .Cleanup(HttpMethod.Delete, $"/channels/{emptyName}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                    .Or(
                        "only the length is refused",
                        Expect.Status(400).Code(50035).FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    )
                    .Or("the channel is created", Expect.Status(201))
            );

        // Type 14 is a type of the docs the fake does not create: 400 50024 without an errors tree (observed).
        scenario
            .Step("12.b", "create a channel of type 14")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-directory-<run>", "type": 14}""")
            .CaptureIfCreated("id", out var directory)
            .Cleanup(HttpMethod.Delete, $"/channels/{directory}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50024)
                    .WithBody("errors", Json.Absent)
                    .Or(
                        "the list of the types the fake creates (the fake before PAR-ERR-03G)",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 13, 15, 16).")
                    )
                    .Or("another list", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
                    .Or("the channel is created", Expect.Status(201))
            )
            .Observe("error message", "message");

        scenario
            .Step("12.c", "icon that is not an image on a group DM")
            .NotAutomated(
                "a bot cannot create a group DM (that takes an OAuth2 grant), so there is no group DM to send {\"icon\": 5} to; the fake answers BASE_TYPE_BAD_TYPE, not IMAGE_INVALID"
            );

        // The creation of a type outside the enumeration, and the order of 50024 against the form. A channel that Discord creates after
        // all is deleted at the end (the captured ID).
        scenario
            .Step("12.d", "create a channel with a type outside the enumeration")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-unknown-type-<run>", "type": 99}""")
            .CaptureIfCreated("id", out var unknownType)
            .Cleanup(HttpMethod.Delete, $"/channels/{unknownType}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    .Or(
                        "the list of the spec (the fake before PAR-ERR-03G)",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", SpecTypeList)
                    )
                    .Or("the channel cannot be created", Expect.Status(400).Code(50024))
                    .Or("the channel is created", Expect.Status(201))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("12.e", "create a channel with an empty name and a type outside the enumeration")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "", "type": 99}""")
            .CaptureIfCreated("id", out var emptyUnknownType)
            .Cleanup(HttpMethod.Delete, $"/channels/{emptyUnknownType}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    .WithBody("errors.name", Json.Absent)
                    .Or(
                        "name and type gathered",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                            .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                            .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    )
                    .Or(
                        "type judged after the form",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                            .WithBody("errors.type", Json.Absent)
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("12.f", "create a channel with an empty name and a type of the docs that cannot be created")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "", "type": 14}""")
            .CaptureIfCreated("id", out var emptyDirectory)
            .Cleanup(HttpMethod.Delete, $"/channels/{emptyDirectory}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                    .Or("the type is refused before the form", Expect.Status(400).Code(50024).WithBody("errors", Json.Absent))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("12.g", "create a channel of type 1 (DM)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-dm-type-<run>", "type": 1}""")
            .CaptureIfCreated("id", out var dmType)
            .Cleanup(HttpMethod.Delete, $"/channels/{dmType}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", GuildTypeList)
                    .Or("50024 (the fake before PAR-ERR-03H)", Expect.Status(400).Code(50024).WithBody("errors", Json.Absent))
                    .Or(
                        "type 1 is outside the enumeration",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("1"))
                    )
                    .Or("the channel is created", Expect.Status(201))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        // Step 13: last of the earlier questions on the temporary channel: a conversion to an announcement channel. The main
        // expectation is a guild without NEWS (UR-065): "(0,)", what Discord answered and what the fake answers for a guild without
        // the feature. A guild with NEWS converts. Step 13.b brings
        // the channel back to a text channel; it is the current type if 13.a was refused, so the fake answers 200 either way.
        scenario
            .Step("13.a", "turn the text channel into an announcement channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 5}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    .Or("guild with NEWS", Expect.Status(200).WithBody("type", Json.Is(5)))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("13.b", "turn the channel back into a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 0}""")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(0)));

        Conversions(scenario, channel);
        BooleanStrings(scenario, channel);
        ListOfTenValues(scenario, g1, channel);
        EnumerationBounds(scenario, channel);
        NotIntegers(scenario, channel);
        ToleratedStrings(scenario, channel);
        Creations(scenario, g1);
        OtherEnumerations(scenario, channel);
        GuildEnumeration(scenario, g1);
        CreationCut(scenario, g1);
        NeverConverted(scenario, g1);
    }

    // The type of the enumeration that no guild channel may have (1, 3, 10, 12): the list of ten values, for any channel.
    private static RestExpectation ListOfTen(string type) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("type", "BASE_TYPE_CHOICES", GuildTypeList)
            .Or(
                "the list of what this channel may be (the fake before PAR-ERR-03H)",
                Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
            )
            .Or("outside the enumeration", Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue(type)));

    // A type of the list of ten that a text channel cannot become: the list of what this channel may be.
    private static RestExpectation ListOfThisChannel(
        string type,
        string outsideLabel = "outside the enumeration (the fake before PAR-ERR-03H)"
    ) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
            .Or(outsideLabel, Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue(type)))
            .Or("guild with NEWS", Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews));

    // Step 14: two conversion errors in one body, and whether BOOLEAN_TYPE_CONVERT cuts the constraints like NUMBER_TYPE_COERCE.
    private static void Conversions(ScenarioBuilder scenario, Ref channel)
    {
        scenario
            .Step("14.a", "two values that cannot be converted")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": "x", "rate_limit_per_user": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                    .Or(
                        "only the boolean is reported",
                        Expect.Status(400).Code(50035).FieldErrorPresent("nsfw").WithBody("errors.rate_limit_per_user", Json.Absent)
                    )
                    .Or(
                        "only the number is reported",
                        Expect.Status(400).Code(50035).FieldErrorPresent("rate_limit_per_user").WithBody("errors.nsfw", Json.Absent)
                    )
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("14.b", "empty name and nsfw that is not a boolean")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "nsfw": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .WithBody("errors.name", Json.Absent)
                    .Or(
                        "BOOLEAN_TYPE_CONVERT does not cut the constraints",
                        Expect.Status(400).Code(50035).FieldErrorPresent("name").FieldErrorPresent("nsfw")
                    )
            )
            .Observe("errors tree", "errors");
    }

    // Step 15: the strings a boolean field accepts. 15.a sets true first, so that a 200 with false shows "false" was read, not ignored.
    private static void BooleanStrings(ScenarioBuilder scenario, Ref channel)
    {
        scenario
            .Step("15.a", "set nsfw to true, the starting value of the strings")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": true}""")
            .Expect(Expect.Status(200).WithBody("nsfw", Json.Is(true)));

        scenario
            .Step("15.b", "nsfw is the string \"false\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": "false"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nsfw", Json.Is(false))
                    .Or("the text is refused", Expect.Status(400).Code(50035).FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean))
                    .Or("the text is not read", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
            );

        BooleanStringRefused(scenario, channel, "15.c", "15.d", "True");
        BooleanStringRefused(scenario, channel, "15.e", "15.f", "1");
        BooleanStringRefused(scenario, channel, "15.g", "15.h", "yes");
    }

    // nsfw is false before the string, so that a 200 with true shows the string was read as true.
    private static void BooleanStringRefused(ScenarioBuilder scenario, Ref channel, string reset, string number, string text)
    {
        scenario
            .Step(reset, $"set nsfw back to false before the string \"{text}\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": false}""")
            .Expect(Expect.Status(200).WithBody("nsfw", Json.Is(false)));

        scenario
            .Step(number, $"nsfw is the string \"{text}\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral($$"""{"nsfw":"{{text}}"}"""))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or("the text is true", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
                    .Or("the text is accepted as false or ignored", Expect.Status(200).WithBody("nsfw", Json.Is(false)))
            );
    }

    // Step 16: the list of ten values gathered with an error of the form, at the update and at the creation, then on a channel that is
    // not a text channel; and video_quality_mode that is no integer.
    private static void ListOfTenValues(ScenarioBuilder scenario, Ref g1, Ref channel)
    {
        scenario
            .Step("16.a", "empty name and type 1 on the text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "type": 1}""")
            .Expect(NameAndListOfTen())
            .Observe("errors tree", "errors");

        scenario
            .Step("16.b", "create a channel with an empty name and type 1")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "", "type": 1}""")
            .CaptureIfCreated("id", out var emptyDm)
            .Cleanup(HttpMethod.Delete, $"/channels/{emptyDm}")
            .Expect(NameAndListOfTen().Or("the channel is created", Expect.Status(201)))
            .Observe("errors tree", "errors");

        scenario
            .Step("16.c", "create the voice channel of 16.d and 16.e")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-voice-ten-<run>", "type": 2}""")
            .Capture("id", out var voiceOfTen)
            .Cleanup(HttpMethod.Delete, $"/channels/{voiceOfTen}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));

        scenario
            .Step("16.d", "type 1 on the voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voiceOfTen}")
            .Json($$"""{"type": 1}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", GuildTypeList)
                    .Or(
                        "the type cannot be changed (the fake before PAR-ERR-03H)",
                        Expect.Status(400).Code(50035).FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID", TypeNotChangeable)
                    )
                    .Or("another list", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("16.e", "video_quality_mode is not an integer")
            .Rest(HttpMethod.Patch, $"/channels/{voiceOfTen}")
            .Json($$"""{"video_quality_mode": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("video_quality_mode", "NUMBER_TYPE_COERCE", NotAnInt32("x"))
                    .Or(
                        "not an enum value",
                        Expect.Status(400).Code(50035).FieldError("video_quality_mode", "ENUM_TYPE_COERCE", NotAnEnumValue("x"))
                    )
                    .Or("another error", Expect.Status(400).Code(50035).FieldErrorPresent("video_quality_mode"))
            )
            .Observe("video_quality_mode error", "errors.video_quality_mode._errors[0].message");
    }

    // The empty name (two codes) and the list of ten values of the type, in one tree.
    private static RestExpectation NameAndListOfTen() =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
            .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
            .FieldError("type", "BASE_TYPE_CHOICES", GuildTypeList)
            .Or(
                "type judged after the form (the fake before PAR-ERR-03H)",
                Expect.Status(400).Code(50035).FieldErrorPresent("name").WithBody("errors.type", Json.Absent)
            )
            .Or(
                "the list of ten cuts the validation",
                Expect.Status(400).Code(50035).FieldErrorPresent("type").WithBody("errors.name", Json.Absent)
            );

    // Step 17: the bounds of the enumeration (0 to 6, 10 to 16, 21 for the fake) on the text channel.
    private static void EnumerationBounds(ScenarioBuilder scenario, Ref channel)
    {
        TypeStep(scenario, channel, "17.a", 3, ListOfTen("3"));
        TypeStep(scenario, channel, "17.b", 7, OutsideTheEnumeration("7"));
        TypeStep(scenario, channel, "17.c", 10, ListOfTen("10"));
        TypeStep(scenario, channel, "17.d", 12, ListOfTen("12"));
        TypeStep(scenario, channel, "17.e", 16, ListOfThisChannel("16", "outside the enumeration"));
        TypeStep(scenario, channel, "17.f", 17, OutsideTheEnumeration("17"));
        TypeStep(scenario, channel, "17.g", 20, OutsideTheEnumeration("20"));
        TypeStep(scenario, channel, "17.h", 22, OutsideTheEnumeration("22"));
        TypeStep(scenario, channel, "17.i", -1, OutsideTheEnumeration("-1"));
    }

    private static void TypeStep(ScenarioBuilder scenario, Ref channel, string number, int type, RestExpectation expectation) =>
        scenario
            .Step(number, $"type {type} on the text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral($$"""{"type":{{type}} }"""))
            .Expect(expectation)
            .Observe("type error message", "errors.type._errors[0].message");

    private static RestExpectation OutsideTheEnumeration(string type) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue(type))
            .Or(
                "in the enumeration, not a guild channel type",
                Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", GuildTypeList)
            )
            .Or(
                "in the enumeration, refused for this channel",
                Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
            )
            .Or(
                "in the enumeration, refused for this channel, guild with NEWS",
                Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews)
            );

    // Step 18: values of type that are no int32. The value quoted by the message is the text of a string, else the JSON as written.
    private static void NotIntegers(ScenarioBuilder scenario, Ref channel)
    {
        NotAnIntegerStep(scenario, channel, "18.a", "true", "true");
        NotAnIntegerStep(scenario, channel, "18.b", "[]", "[]");
        NotAnIntegerStep(scenario, channel, "18.c", "{}", "{}");
        NotAnIntegerStep(scenario, channel, "18.d", "99.0", "99.0");
        NotAnIntegerStep(scenario, channel, "18.e", "1e3", "1e3");
        NotAnIntegerStep(scenario, channel, "18.f", "4294967296", "4294967296");
        NotAnIntegerStep(scenario, channel, "18.g", "\"\"", "");
    }

    private static void NotAnIntegerStep(ScenarioBuilder scenario, Ref channel, string number, string json, string shown) =>
        scenario
            .Step(number, $"type is {json}")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral($$"""{"type":{{json}} }"""))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "NUMBER_TYPE_COERCE", NotAnInt32(shown))
                    .Or("the value is quoted differently", Expect.Status(400).Code(50035).FieldError("type", "NUMBER_TYPE_COERCE"))
                    .Or("read as a number outside the enumeration", Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE"))
                    .Or("another error on type", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
                    .Or("the value is tolerated or ignored", Expect.Status(200))
            )
            .Observe("type error message", "errors.type._errors[0].message");

    // Step 19: other spellings of 0 in a string. The fake reads them like a .NET int32: sign and surrounding spaces, no separator.
    private static void ToleratedStrings(ScenarioBuilder scenario, Ref channel)
    {
        ToleratedStep(scenario, channel, "19.a", "-0");
        ToleratedStep(scenario, channel, "19.b", " 0 ");
        RefusedStringStep(scenario, channel, "19.c", "0_0");
        RefusedStringStep(scenario, channel, "19.d", "0.0");
    }

    private static void ToleratedStep(ScenarioBuilder scenario, Ref channel, string number, string text) =>
        scenario
            .Step(number, $"type is the string \"{text}\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral($$"""{"type":"{{text}}"}"""))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(0))
                    .Or("not an int32", Expect.Status(400).Code(50035).FieldError("type", "NUMBER_TYPE_COERCE", NotAnInt32(text)))
                    .Or("another error on type", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
            );

    private static void RefusedStringStep(ScenarioBuilder scenario, Ref channel, string number, string text) =>
        scenario
            .Step(number, $"type is the string \"{text}\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral($$"""{"type":"{{text}}"}"""))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "NUMBER_TYPE_COERCE", NotAnInt32(text))
                    .Or("the string is tolerated", Expect.Status(200).WithBody("type", Json.Is(0)))
                    .Or("another error on type", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
            );

    // Step 20: the creation of the types the third run did not create: 3 and 11 (outside the guild list), 6 and 21 (inside, not created).
    private static void Creations(ScenarioBuilder scenario, Ref g1)
    {
        CreationStep(scenario, g1, "20.a", 3, OutOfListCreation("3"));
        CreationStep(scenario, g1, "20.b", 6, NotCreatableCreation("6"));
        CreationStep(scenario, g1, "20.c", 11, OutOfListCreation("11"));
        CreationStep(scenario, g1, "20.d", 21, NotCreatableCreation("21"));
    }

    private static void CreationStep(ScenarioBuilder scenario, Ref g1, string number, int type, RestExpectation expectation) =>
        scenario
            .Step(number, $"create a channel of type {type}")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json(ProbeJson.FromLiteral($$"""{"name":"probe-ur004-type-{{type}}-<run>","type":{{type}} }"""))
            // The name of the reference is given: each creation of the step group has its own.
            .CaptureIfCreated("id", out var created, $"type{type}")
            .Cleanup(HttpMethod.Delete, $"/channels/{created}")
            .Expect(expectation)
            .Observe("errors tree", "errors")
            .Observe("error message", "message");

    private static RestExpectation OutOfListCreation(string type) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("type", "BASE_TYPE_CHOICES", GuildTypeList)
            .Or("50024 (the fake before PAR-ERR-03H)", Expect.Status(400).Code(50024).WithBody("errors", Json.Absent))
            .Or("outside the enumeration", Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue(type)))
            .Or("the channel is created", Expect.Status(201));

    private static RestExpectation NotCreatableCreation(string type) =>
        Expect
            .Status(400)
            .Code(50024)
            .WithBody("errors", Json.Absent)
            .Or(
                "outside the enumeration (the fake before PAR-ERR-03H)",
                Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue(type))
            )
            .Or("not in the list of guild channel types", Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES"))
            .Or("the channel is created", Expect.Status(201));

    // Step 21: the other $ref enumerations of a channel. The fake still answers BASE_TYPE_CHOICES for them.
    private static void OtherEnumerations(ScenarioBuilder scenario, Ref channel)
    {
        EnumerationStep(scenario, channel, "21.a", "default_auto_archive_duration", "Value must be one of (60, 1440, 4320, 10080).");
        EnumerationStep(scenario, channel, "21.b", "default_sort_order", "Value must be one of (0, 1).");
        EnumerationStep(scenario, channel, "21.c", "default_forum_layout", "Value must be one of (0, 1, 2).");
    }

    private static void EnumerationStep(
        ScenarioBuilder scenario,
        Ref channel,
        string number,
        string field,
        string choices,
        string where = ""
    ) =>
        scenario
            .Step(number, $"{field} outside its enumeration{where}")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral($$"""{"{{field}}":99}"""))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError(field, "BASE_TYPE_CHOICES", choices)
                    .Or(
                        "an enumeration like type",
                        Expect.Status(400).Code(50035).FieldError(field, "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                    )
                    .Or("another error", Expect.Status(400).Code(50035).FieldErrorPresent(field))
                    .Or("the value is accepted or ignored", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

    // Step 22: an integer $ref enumeration of the guild. The name of one character makes the request refused on its own.
    private static void GuildEnumeration(ScenarioBuilder scenario, Ref g1)
    {
        const string nameLength = "Must be between 2 and 100 in length.";
        const string choices = "Value must be one of (0, 1, 2, 3, 4).";

        // Both values are invalid, so there is nothing to restore. If Discord took them anyway, the journal of 22.a holds what to put
        // back by hand. The name is neither observed (the summary would show it) nor captured (a captured text becomes an alias).
        scenario
            .Step("22.a", "read the guild before the invalid PATCH")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Expect(Expect.Status(200))
            .Observe("verification_level before", "verification_level");

        scenario
            .Step("22.b", "PATCH the guild with a verification_level outside its enumeration and a name that is too short")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}")
            .Json($$"""{"name": "x", "verification_level": 99}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("verification_level", "BASE_TYPE_CHOICES", choices)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", nameLength)
                    .Or(
                        "an enumeration like type: the conversion error cuts the validation",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("verification_level", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                            .WithBody("errors.name", Json.Absent)
                    )
                    .Or(
                        "an enumeration like type, gathered with the name",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("verification_level", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
                            .FieldErrorPresent("name")
                    )
                    .Or(
                        "only the name is reported (level ignored or judged later)",
                        Expect.Status(400).Code(50035).FieldErrorPresent("name").WithBody("errors.verification_level", Json.Absent)
                    )
                    .Or("the guild was changed: put it back by hand", Expect.Status(200))
            )
            .Observe("errors tree", "errors");
    }

    // Step 23: the cut of the constraints at the creation.
    private static void CreationCut(ScenarioBuilder scenario, Ref g1) =>
        scenario
            .Step("23", "create a channel with an empty name and rate_limit_per_user that is not a number")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "", "rate_limit_per_user": "x"}""")
            .CaptureIfCreated("id", out var cutCreation)
            .Cleanup(HttpMethod.Delete, $"/channels/{cutCreation}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                    .WithBody("errors.name", Json.Absent)
                    .Or(
                        "name and conversion gathered (the fake before PAR-ERR-03H)",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldErrorPresent("name")
                            .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                    )
                    .Or("the channel is created", Expect.Status(201))
            )
            .Observe("errors tree", "errors");

    // Step 24: MP-UR004D, the channels that never convert besides the voice channel (E15). A category can always be created; a stage
    // channel needs a Community guild. A bot could not create a media channel even in one (observed, UR-010), so 24.h is not expected
    // to conclude. 24.i and 24.j are 21.b and 21.c again, on the forum, which has these two fields.
    private static void NeverConverted(ScenarioBuilder scenario, Ref g1)
    {
        scenario
            .Step("24.a", "create a category")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-category-<run>", "type": 4}""")
            .Capture("id", out var category)
            .Cleanup(HttpMethod.Delete, $"/channels/{category}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        NotChangeableStep(scenario, "24.b", "category", category, 4);

        scenario
            .Step("24.c", "create a stage channel")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-stage-<run>", "type": 13}""")
            .CaptureIfCreated("id", out var stage)
            .Cleanup(HttpMethod.Delete, $"/channels/{stage}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(13)).Or("guild without the Community feature", Expect.Status(400)))
            .Observe("error message", "message");

        NotChangeableStep(scenario, "24.d", "stage channel", stage, 13);

        scenario
            .Step("24.e", "create a forum channel")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-forum-<run>", "type": 15}""")
            .CaptureIfCreated("id", out var forum)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)))
            .Observe("error message", "message");

        NotChangeableStep(scenario, "24.f", "forum channel", forum, 15);

        scenario
            .Step("24.g", "create a media channel")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-media-<run>", "type": 16}""")
            .CaptureIfCreated("id", out var media)
            .Cleanup(HttpMethod.Delete, $"/channels/{media}")
            .Expect(
                // Observed (UR-010): a bot cannot create a media channel, and the fake refuses it too (M4-REST-10).
                Expect
                    .Status(400)
                    .Code(50024)
                    .Or(
                        ScenarioLabels.FormerFake("the media channel is created", "M4-REST-10"),
                        Expect.Status(201).WithBody("type", Json.Is(16))
                    )
                    .Or("another refusal", Expect.Status(400))
            )
            .Observe("error message", "message");

        NotChangeableStep(scenario, "24.h", "media channel", media, 16);
        EnumerationStep(scenario, forum, "24.i", "default_sort_order", "Value must be one of (0, 1).", " on the forum");
        EnumerationStep(scenario, forum, "24.j", "default_forum_layout", "Value must be one of (0, 1, 2).", " on the forum");
    }

    private static void NotChangeableStep(ScenarioBuilder scenario, string number, string kind, Ref channel, int ownType) =>
        scenario
            .Step(number, $"turn the {kind} into a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 0}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID", TypeNotChangeable)
                    .Or(
                        "the list of what this channel may be",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", $"Value must be one of ({ownType},).")
                    )
                    .Or("the channel is converted", Expect.Status(200).WithBody("type", Json.Is(0)))
            )
            .Observe("type error message", "errors.type._errors[0].message");
}
