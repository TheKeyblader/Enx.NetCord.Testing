using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>UR-004: <c>PATCH /channels/{channel_id}</c>, the messages and the order of the validation errors.</summary>
internal sealed class Ur004PatchChannel : IProbeScenario
{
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
                .FieldError("nsfw", "BOOLEAN_TYPE_COERCE", "Value \"x\" is not boolean."));

        // Step 2: the type and the parent.
        scenario.Step("2.a", "type differs from the channel type")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 2}""")
            .Expect(Expect.Status(400).Code(50035).FieldError("type", "CHANNEL_TYPE_INVALID"))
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
            .Expect(Expect.Status(400).Code(50035)
                .Or("existence checked first", Expect.Status(404).Code(10003)));

        scenario.Step("3.b", "structural error on a channel of a guild without the bot")
            .Rest(HttpMethod.Patch, $"/channels/{ch2}")
            .Json($$"""{"rate_limit_per_user": -1}""")
            .Expect(Expect.Status(400).Code(50035)
                .Or("access checked first", Expect.Status(403).Code(50001)));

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

        // Step 5: every field wrong at once: one 50035 that gathers them all?
        scenario.Step("5", "name, rate_limit_per_user and type wrong in one request")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"name": "", "rate_limit_per_user": -1, "type": 2}""")
            .Expect(Expect.Status(400).Code(50035)
                .FieldErrorPresent("name")
                .FieldErrorPresent("rate_limit_per_user")
                .FieldErrorPresent("type"))
            .Observe("errors tree", "errors");
    }
}
