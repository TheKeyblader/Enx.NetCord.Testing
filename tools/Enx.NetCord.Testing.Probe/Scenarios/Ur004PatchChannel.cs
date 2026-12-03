using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-004: <c>PATCH /channels/{channel_id}</c>, the messages and the order of the validation errors. Steps 1 to 5 are the
/// procedure of the point, already settled by the run of 2026-12-03: their expectation is now what the fake answers (it follows
/// what was observed), the observed alternatives that stay plausible are named. Steps 6 to 13 are the questions that run left
/// open (MP-UR004B, § 6 of amendment 05C of ADR 0005, PAR-ERR-03B): each expectation is the answer of the fake, which is a
/// hypothesis there.
/// </summary>
internal sealed class Ur004PatchChannel : IProbeScenario
{
    private const string EmptyNameLength = "Must be between 1 and 100 in length.";
    private const string EmptyNameInvalid = "Channel name cannot be \"\"";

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
        scenario.Step("1.a", "rate_limit_per_user below the minimum")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0."));

        scenario.Step("1.b", "rate_limit_per_user above the maximum")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": 21601}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("rate_limit_per_user", "NUMBER_TYPE_MAX", "int value should be less than or equal to 21600."));

        scenario.Step("1.c", "rate_limit_per_user is not a number")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": "x"}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int."));

        scenario.Step("1.d", "nsfw is not a boolean")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": "x"}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false."));

        // Step 2: the type and the parent.
        scenario.Step("2.a", "type differs from the channel type")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 2}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 5).")
                .Or("guild without NEWS (UR-065)", Expect.Status(400).Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0,).")))
            .Observe("type error message", "errors.type._errors[0].message");

        scenario.Step("2.b", "unknown parent")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            // A Ref hole is rendered as a quoted JSON string: {"parent_id": "1"}.
            .Json($$"""{"parent_id": {{scenario.Unknown}} }""")
            .Expect(Expect.Status(400).Code(50035).FieldError("parent_id", "CHANNEL_PARENT_INVALID"))
            .Observe("parent error message", "errors.parent_id._errors[0].message");

        // Step 3: a structural error on a channel that does not exist, then on one of a guild without the bot.
        scenario.Step("3.a", "structural error on a channel that does not exist")
            .Rest(HttpMethod.Patch, $"/channels/{scenario.Unknown}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(404).Code(10003)
                .Or("structure checked first", Expect.Status(400).Code(50035)));

        scenario.Step("3.b", "structural error on a channel of a guild without the bot")
            .Rest(HttpMethod.Patch, $"/channels/{ch2}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(403).Code(50001)
                .Or("structure checked first", Expect.Status(400).Code(50035)));

        // Step 4: the bot opens a 1:1 DM with the operator, then patches its name.
        scenario.Step("4.a", "open a 1:1 DM with the operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            // The run opened this DM: closing it at the end is part of the cleanup (messages are kept, the DM only leaves the list).
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(1)))
            .Observe("dm channel on creation", "$");

        scenario.Step("4.b", "PATCH the name of the DM")
            .Rest(HttpMethod.Patch, $"/channels/{dm}")
            .Json($$"""{"name": "x"}""")
            .Expect(Expect.Status(200)
                .WithBody("id", Json.Is(dm))
                .WithBody("type", Json.Is(1))
                .WithBody("name", Json.AbsentOrNull))
            .Observe("dm channel after the patch", "$");

        // Step 5: every field wrong at once: one 50035 that gathers the form and the rule of the name, without the type.
        scenario.Step("5", "name, rate_limit_per_user and type wrong in one request")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "rate_limit_per_user": -1, "type": 2}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN")
                .WithBody("errors.type", Json.Absent)
                .Or("type gathered with the form", Expect.Status(400).Code(50035)
                    .FieldErrorPresent("name")
                    .FieldErrorPresent("rate_limit_per_user")
                    .FieldErrorPresent("type")))
            .Observe("errors tree", "errors");

        // Step 6: what step 1 and step 5 left open on the form of the body. Extrapolations E9 and O2 of amendment 05C.
        scenario.Step("6.a", "nsfw is a number, not a string")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"nsfw": 1}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false.")
                .Or("a number is a boolean", Expect.Status(200)));

        scenario.Step("6.b", "empty name alone")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": ""}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                .Or("only the length is refused", Expect.Status(400).Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)));

        scenario.Step("6.c", "empty name and unknown parent in one request")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "parent_id": {{scenario.Unknown}} }""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                .WithBody("errors.parent_id", Json.Absent)
                .Or("parent gathered with the form", Expect.Status(400).Code(50035)
                    .FieldErrorPresent("name")
                    .FieldError("parent_id", "CHANNEL_PARENT_INVALID")))
            .Observe("errors tree", "errors");

        // Step 7: a type that is not a channel type at all (E11: the list of the spec, in the first phase).
        scenario.Step("7.a", "type outside the enumeration")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 99}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 13, 14, 15).")
                .Or("the list of what this channel may be", Expect.Status(400).Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0,)."))
                .Or("the list of what this channel may be, with NEWS", Expect.Status(400).Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 5).")))
            .Observe("type error message", "errors.type._errors[0].message");

        scenario.Step("7.b", "empty name and type outside the enumeration")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "type": 99}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 13, 14, 15).")
                .Or("type judged after the form", Expect.Status(400).Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                    .WithBody("errors.type", Json.Absent)))
            .Observe("errors tree", "errors");

        // Step 8: a body that is not JSON, on a channel that does not exist (E4: the scope comes before the body).
        scenario.Step("8", "malformed body on a channel that does not exist")
            .Rest(HttpMethod.Patch, $"/channels/{scenario.Unknown}")
            .RawBody("{")
            .Expect(Expect.Status(404).Code(10003)
                .Or("body parsed first", Expect.Status(400).Code(50109)))
            .Observe("error message", "message");

        // Step 9: the keys of a guild channel on a DM are ignored without being validated (E8, UR-064).
        scenario.Step("9", "rate_limit_per_user below the minimum on the DM of step 4")
            .Rest(HttpMethod.Patch, $"/channels/{dm}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(200)
                .WithBody("id", Json.Is(dm))
                .WithBody("type", Json.Is(1))
                .Or("the guild schema is applied to the DM", Expect.Status(400).Code(50035)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN")))
            .Observe("dm channel after the patch", "$");

        // Step 10: a boolean query parameter that is not a boolean (the query is not the body: the fake guesses COERCE).
        scenario.Step("10", "with_counts is not a boolean")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Query("with_counts", "maybe")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("with_counts", "BOOLEAN_TYPE_COERCE", "Value \"maybe\" is not boolean.")
                .Or("same message as the body", Expect.Status(400).Code(50035)
                    .FieldError("with_counts", "BOOLEAN_TYPE_CONVERT", "Must be either true or false."))
                .Or("the query is not validated", Expect.Status(200)))
            .Observe("errors tree", "errors");

        // Step 11: a voice channel can only stay a voice channel (E10: the list holds its own type).
        scenario.Step("11.a", "create a temporary voice channel")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-voice-<run>", "type": 2}""")
            .Capture("id", out var voice)
            .Cleanup(HttpMethod.Delete, $"/channels/{voice}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));

        scenario.Step("11.b", "turn the voice channel into a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"type": 0}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (2,).")
                .Or("the channel is converted", Expect.Status(200).WithBody("type", Json.Is(0))))
            .Observe("type error message", "errors.type._errors[0].message");

        // Step 12: the creation of a channel (E12 for the name, E10 for the list of the types). If Discord creates the channel
        // after all, the captured ID lets the cleanup delete it.
        scenario.Step("12.a", "create a channel with an empty name")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": ""}""")
            .CaptureIfCreated("id", out var emptyName)
            .Cleanup(HttpMethod.Delete, $"/channels/{emptyName}")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength)
                .FieldError("name", "CHANNEL_NAME_INVALID", EmptyNameInvalid)
                .Or("only the length is refused", Expect.Status(400).Code(50035)
                    .FieldError("name", "BASE_TYPE_BAD_LENGTH", EmptyNameLength))
                .Or("the channel is created", Expect.Status(201)));

        scenario.Step("12.b", "create a channel of type 14")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur004-directory-<run>", "type": 14}""")
            .CaptureIfCreated("id", out var directory)
            .Cleanup(HttpMethod.Delete, $"/channels/{directory}")
            .Expect(Expect.Status(400).Code(50035)
                .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 13, 15, 16).")
                .Or("another list", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
                .Or("the channel is created", Expect.Status(201)))
            .Observe("type error message", "errors.type._errors[0].message");

        scenario.Step("12.c", "icon that is not an image on a group DM")
            .NotAutomated("a bot cannot create a group DM (that takes an OAuth2 grant), so there is no group DM to send {\"icon\": 5} to; the fake answers BASE_TYPE_BAD_TYPE, not IMAGE_INVALID");

        // Step 13: last on the temporary channel: a conversion to an announcement channel. The fake converts in every guild;
        // Discord, in a guild without NEWS, refused it (UR-065). Step 13.b brings the channel back to a text channel; it is
        // the current type if 13.a was refused, so the fake answers 200 either way.
        scenario.Step("13.a", "turn the text channel into an announcement channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 5}""")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(5))
                .Or("guild without NEWS (UR-065)", Expect.Status(400).Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", "Value must be one of (0,).")))
            .Observe("type error message", "errors.type._errors[0].message");

        scenario.Step("13.b", "turn the channel back into a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 0}""")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(0)));
    }
}
