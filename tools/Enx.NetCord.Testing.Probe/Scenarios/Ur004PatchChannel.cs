using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-004: <c>PATCH /channels/{channel_id}</c>, the messages and the order of the validation errors. Steps 1 to 5 are the
/// procedure of the point, already settled by the run of 2026-12-03: their expectation is now what the fake answers (it follows
/// what was observed), the observed alternatives that stay plausible are named. Steps 6 to 13 are the questions that run left
/// open (MP-UR004B, § 6 of amendment 05C of ADR 0005, PAR-ERR-03B): each expectation is the answer of the fake, which is a
/// hypothesis there. MP-UR004C realigns them on the fake as PAR-ERR-03F (booleans) and PAR-ERR-03G (<c>type</c>) left it, the
/// former answer staying a named alternative, and adds the questions those two tasks settled by hypothesis (E14 to E17).
/// </summary>
internal sealed class Ur004PatchChannel : IProbeScenario
{
    private const string EmptyNameLength = "Must be between 1 and 100 in length.";
    private const string EmptyNameInvalid = "Channel name cannot be \"\"";
    private const string MustBeBoolean = "Must be either true or false.";
    private const string TypeNotChangeable = "This channel's type cannot be changed";
    private const string ChoicesTextOnly = "Value must be one of (0,).";
    private const string ChoicesWithNews = "Value must be one of (0, 5).";
    private const string SpecTypeList = "Value must be one of (0, 2, 4, 5, 13, 14, 15).";

    private static string NotAnEnumValue(string shown) => $"Value \"{shown}\" is not a valid enum value.";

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
            .Expect(Expect.Status(400).Code(50035).FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false."));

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

        // Step 6: what step 1 and step 5 left open on the form of the body. Extrapolations E9 and O2 of amendment 05C.
        // The number 1 is a boolean (observed 2026-12-03, PAR-ERR-03F): the fake reads 1 as true and 0 as false and refuses every other
        // number. Steps 6.d to 6.i probe those two hypotheses, one request each; the channel is the temporary one, deleted at the end.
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
                    .Status(400)
                    .Code(50035)
                    .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean)
                    .Or("the text is a boolean", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
            );

        // E17: only `type` cuts the first phase; any other conversion error stays gathered with the constraints (the fake's hypothesis).
        scenario
            .Step("6.j", "empty name and rate_limit_per_user that is not a number")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "rate_limit_per_user": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                    .Or(
                        "the conversion error cuts the validation",
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                            .WithBody("errors.name", Json.Absent)
                    )
                    .Or(
                        "only the constraints are judged",
                        Expect.Status(400).Code(50035).FieldErrorPresent("name").WithBody("errors.rate_limit_per_user", Json.Absent)
                    )
            )
            .Observe("errors tree", "errors");

        // Step 7: a type that is not a channel type of the docs (PAR-ERR-03G: ENUM_TYPE_COERCE, alone, in the first phase; observed).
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

        // E14: what else the enumeration refuses, and how the value is quoted. 6 and 21 are no type of the docs (21 is exposed by NetCord);
        // 1 and 11 are, and the fake refuses them in the second phase, like any type a text channel cannot become.
        scenario
            .Step("7.c", "type is a string that is no number")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("x"))
                    .Or(
                        "a number is expected",
                        Expect.Status(400).Code(50035).FieldError("type", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.")
                    )
                    .Or("another error on type", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.d", "type 1 (DM) on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 1}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    .Or(
                        "type 1 is outside the enumeration",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("1"))
                    )
                    .Or("guild with NEWS", Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.e", "type 11 (public thread) on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 11}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    .Or(
                        "type 11 is outside the enumeration",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("11"))
                    )
                    .Or("guild with NEWS", Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.f", "type 21 (exposed by NetCord, not in the docs)")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 21}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("21"))
                    .Or(
                        "type 21 is in the enumeration",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    )
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.g", "type 6 (no type of the docs)")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 6}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("6"))
                    .Or(
                        "type 6 is in the enumeration",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    )
            )
            .Observe("type error message", "errors.type._errors[0].message");

        // The spelling of the integer in a string (hypotheses of TryReadChannelType): digits only, so "0" and "00" are the type 0 and
        // "+0" and " 0" are refused. The channel is a text channel, so the type 0 is its own: a 200 that changes nothing.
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
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("+0"))
                    .Or("a sign is tolerated", Expect.Status(200).WithBody("type", Json.Is(0)))
            );

        scenario
            .Step("7.k", "type is the string \" 0\"")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": " 0"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue(" 0"))
                    .Or("a space is tolerated", Expect.Status(200).WithBody("type", Json.Is(0)))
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

        // Step 10: a boolean query parameter that is not a boolean. Observed on GET /guilds/{id} (2026-12-03): the same code and message as
        // a body boolean. 10.b and 10.c ask whether other routes do the same (PAR-ERR-03F extrapolates it to every boolean query).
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

        // Step 11: a voice channel never converts (observed: CHANNEL_TYPE_CHANGE_INVALID, PAR-ERR-03G). 11.c to 11.f ask what E15 and
        // the bounds of the fake leave open on that channel: the phase of the refusal, its own type, another type, another enumeration.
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
                    .FieldError("video_quality_mode", "BASE_TYPE_CHOICES", "Value must be one of (1, 2).")
                    .Or(
                        "an enumeration like type",
                        Expect.Status(400).Code(50035).FieldError("video_quality_mode", "ENUM_TYPE_COERCE", NotAnEnumValue("99"))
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

        // Type 14 is a type of the docs the fake does not create: 400 50024 without an errors tree (observed, PAR-ERR-03G).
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

        // E14 and E16: the creation of a type outside the enumeration, and the order of 50024 against the form. A channel that Discord
        // creates after all is deleted at the end (the captured ID).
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
                    .Code(50024)
                    .WithBody("errors", Json.Absent)
                    .Or(
                        "type 1 is outside the enumeration",
                        Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE", NotAnEnumValue("1"))
                    )
                    .Or("the channel is created", Expect.Status(201))
            )
            .Observe("error message", "message");

        // Step 13: last on the temporary channel: a conversion to an announcement channel. The fake behaves like a guild without
        // NEWS (UR-065, PAR-ERR-03G): it refuses with "(0,)", what Discord answered. A guild with NEWS converts. Step 13.b brings the
        // channel back to a text channel; it is the current type if 13.a was refused, so the fake answers 200 either way.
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
    }
}
