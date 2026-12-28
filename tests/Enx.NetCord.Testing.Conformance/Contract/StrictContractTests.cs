using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Contract;

/// <summary>
/// Guards the strict mode of the validator: a property the spec does not declare is rejected through <c>$ref</c>, <c>allOf</c>,
/// <c>oneOf</c>/<c>anyOf</c>, nested objects and arrays, unless <c>additionalProperties</c> or a registered exception accepts it.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class StrictContractTests
{
    private const string Components = """
        {
          "Base": {"type":"object","properties":{"id":{"type":"string"}},"required":["id"]},
          "Extra": {"type":"object","properties":{"extra":{"type":"integer"}}},
          "Widget": {"allOf":[{"$ref":"#/components/schemas/Base"},{"$ref":"#/components/schemas/Extra"},{"type":"object","properties":{"own":{"type":"boolean"}}}]},
          "Box": {"type":"object","properties":{"widget":{"$ref":"#/components/schemas/Widget"},"widgets":{"type":"array","items":{"$ref":"#/components/schemas/Widget"}}}},
          "Cat": {"type":"object","properties":{"kind":{"const":"cat"},"purrs":{"type":"boolean"}},"required":["kind"]},
          "Dog": {"type":"object","properties":{"kind":{"const":"dog"},"barks":{"type":"boolean"}},"required":["kind"]},
          "Pet": {"oneOf":[{"$ref":"#/components/schemas/Cat"},{"$ref":"#/components/schemas/Dog"}]},
          "Either": {"anyOf":[{"type":"object","properties":{"a":{"type":"integer"}}},{"type":"object","properties":{"b":{"type":"integer"}}}]},
          "Nullable": {"oneOf":[{"type":"null"},{"$ref":"#/components/schemas/Base"}]},
          "NullableObject": {"type":["object","null"],"properties":{"a":{"type":"integer"}}},
          "Holder": {"type":"object","properties":{"any":{},"described":{"description":"annotations only"}}},
          "ClosedEmpty": {"type":"object","properties":{}},
          "Child": {"type":"object","properties":{"a":{"type":"integer"}}},
          "First": {"type":"object","properties":{"kind":{"const":1},"child":{"$ref":"#/components/schemas/Child"}},"required":["kind"]},
          "Second": {"type":"object","properties":{"kind":{"const":2}},"required":["kind"]},
          "Choice": {"oneOf":[{"$ref":"#/components/schemas/First"},{"$ref":"#/components/schemas/Second"}]},
          "Annotated": {"allOf":[{"$ref":"#/components/schemas/Base"},{"description":"annotations only"}]},
          "AnnotatedAny": {"anyOf":[{"$ref":"#/components/schemas/Cat"},{"description":"annotations only"}]},
          "Anything": {"description":"the true schema"},
          "ViaRef": {"$ref":"#/components/schemas/Anything"},
          "Free": {"type":"object","additionalProperties":true},
          "Tags": {"type":"object","additionalProperties":{"type":"string"}},
          "Level": {"type":"integer","format":"int32","oneOf":[{"const":0,"title":"LOW"}]},
          "Rank": {"type":"integer","format":"int32","oneOf":[{"const":0,"title":"FIRST"}]},
          "AnyLevel": {"type":"integer","anyOf":[{"const":0}]},
          "Color": {"type":"string","enum":["red"]},
          "Capped": {"type":"integer","oneOf":[{"const":0}],"allOf":[{"maximum":5}]},
          "Digit": {"type":"integer","enum":[0],"maximum":5},
          "Levelled": {"type":"object","properties":{"level":{"$ref":"#/components/schemas/Level"},"levels":{"type":"array","items":{"$ref":"#/components/schemas/Level"}},"maybe":{"oneOf":[{"type":"null"},{"$ref":"#/components/schemas/Level"}]},"rank":{"$ref":"#/components/schemas/Rank"},"inline":{"type":"integer","enum":[0],"maximum":5},"other":{"type":"integer","enum":[0]}}},
          "Tiered": {"type":"object","properties":{"inline":{"type":"integer","enum":[0]}}}
        }
        """;

    [Theory]
    [InlineData("Base", """{"id":"1"}""")]
    [InlineData("Widget", """{"id":"1","extra":2,"own":true}""")] // allOf: the union of the branches
    [InlineData("Box", """{"widget":{"id":"1","extra":2},"widgets":[{"id":"2","own":false}]}""")]
    [InlineData("Pet", """{"kind":"cat","purrs":true}""")]
    [InlineData("Pet", """{"kind":"dog","barks":true}""")]
    [InlineData("Either", """{"a":1,"b":2}""")] // anyOf: every valid branch declares
    [InlineData("Nullable", "null")]
    [InlineData("Nullable", """{"id":"1"}""")]
    [InlineData("NullableObject", "null")]
    [InlineData("NullableObject", """{"a":1}""")]
    [InlineData("Holder", """{"any":{"x":1,"y":[1]},"described":{"z":1}}""")] // {} and annotation-only schemas are the true schema
    [InlineData("Holder", """{"any":5,"described":"text"}""")]
    [InlineData("Choice", """{"kind":1,"child":{"a":1}}""")]
    [InlineData("Anything", """{"whatever":1}""")] // the schema of the node itself is the true schema
    [InlineData("ViaRef", """{"whatever":1}""")] // a bare $ref to it as well
    [InlineData("Free", """{"whatever":[1,2],"nested":{"x":1}}""")] // additionalProperties: true
    [InlineData("Tags", """{"x":"1","y":"2"}""")] // additionalProperties: schema
    public void Validate_OnlyDeclaredProperties_IsAccepted(string schema, string json)
    {
        Assert.Empty(Validate(schema, json));
    }

    [Theory]
    [InlineData("Base", """{"id":"1","surprise":true}""", "$: undeclared property 'surprise'", "Base")]
    [InlineData("Widget", """{"id":"1","surprise":true}""", "$: undeclared property 'surprise'", "Widget")] // $ref + allOf
    [InlineData("Widget", """{"id":"1","purrs":true}""", "$: undeclared property 'purrs'", "Extra")]
    [InlineData("Box", """{"widget":{"id":"1","surprise":1}}""", "$.widget: undeclared property 'surprise'", "Widget")] // nested
    [InlineData("Box", """{"widgets":[{"id":"1"},{"id":"2","surprise":1}]}""", "$.widgets[1]: undeclared property 'surprise'", "Widget")] // array item
    [InlineData("Pet", """{"kind":"cat","barks":true}""", "$: undeclared property 'barks'", "Cat")] // oneOf: only the branch that validates declares
    [InlineData("Pet", """{"kind":"dog","purrs":true}""", "$: undeclared property 'purrs'", "Dog")]
    [InlineData("Either", """{"a":1,"c":2}""", "$: undeclared property 'c'", "Either")]
    [InlineData("Annotated", """{"id":"1","zzz":1}""", "$: undeclared property 'zzz'", "Base")] // allOf with an annotations-only branch does not open the node
    [InlineData("AnnotatedAny", """{"kind":"cat","zzz":1}""", "$: undeclared property 'zzz'", "Cat")] // nor does an anyOf branch
    [InlineData("Nullable", """{"id":"1","x":1}""", "$: undeclared property 'x'", "Base")] // oneOf [null, $ref]
    [InlineData("NullableObject", """{"a":1,"x":1}""", "$: undeclared property 'x'", "NullableObject")] // type: [object, null]
    [InlineData("ClosedEmpty", """{"x":1}""", "$: undeclared property 'x'", "ClosedEmpty")] // properties: {} stays closed
    [InlineData("Holder", """{"any":1,"x":1}""", "$: undeclared property 'x'", "Holder")] // only the {} property is open, not its parent
    public void Validate_UndeclaredProperty_IsRejectedWithPathPropertyAndSchema(
        string schema,
        string json,
        string expected,
        string schemaInMessage
    )
    {
        var errors = Validate(schema, json);

        var error = Assert.Single(errors, e => e.Contains(expected, StringComparison.Ordinal));
        Assert.Contains(schemaInMessage, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_AdditionalPropertiesSchema_StillChecksTheValues()
    {
        Assert.Contains(Validate("Tags", """{"x":1}"""), e => e.Contains("$.x: expected string", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_UndeclaredPropertyOnAnInlineSchema_NamesNoComponent()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"a":{"type":"integer"}}}""");
        using var instance = JsonDocument.Parse("""{"a":1,"b":2}""");

        var errors = new JsonSchemaValidator(new Dictionary<string, JsonElement>()).Validate(instance.RootElement, schema.RootElement);

        Assert.Contains(errors, e => e.Contains("$: undeclared property 'b' (the spec schema an inline schema", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AdditionalPropertiesFalse_ReportsThePropertyOnce()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"a":{"type":"integer"}},"additionalProperties":false}""");
        using var instance = JsonDocument.Parse("""{"a":1,"b":2}""");

        var errors = new JsonSchemaValidator(new Dictionary<string, JsonElement>()).Validate(instance.RootElement, schema.RootElement);

        Assert.Single(errors);
    }

    [Fact]
    public void Validate_OneOfWithNoValidBranch_ReportsTheBranchMismatch()
    {
        // purrs has the wrong type, so the Cat branch fails and Dog fails on the kind: the failure is the oneOf one.
        var errors = Validate("Pet", """{"kind":"cat","purrs":"yes"}""");

        Assert.Contains(errors, e => e.Contains("matches none of the oneOf branches", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RecordedResponseWithAnUndeclaredProperty_IsRejected()
    {
        var attempt = Attempt(
            """{"id":"1","username":"a","discriminator":"0","avatar":null,"global_name":null,"public_flags":0,"flags":0,"primary_guild":null,"leaked":1}"""
        );

        var errors = OpenApiContract.Current.Validate(attempt);

        Assert.Contains(errors, e => e.Contains("GET /users/{user_id} $: undeclared property 'leaked'", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_NestedUndeclaredObjectInAOneOfBranch_FailsTheSelectionWithTheNestedMessage()
    {
        // The undeclared property sits in a nested object of the only branch whose kind matches: that branch no longer validates.
        var errors = Validate("Choice", """{"kind":1,"child":{"a":1,"zzz":2}}""");

        var error = Assert.Single(errors);
        Assert.Contains("$: matches none of the oneOf branches", error, StringComparison.Ordinal);
        Assert.Contains("$.child: undeclared property 'zzz'", error, StringComparison.Ordinal);
        Assert.Contains("Child", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_FormBodyErrorTreeWithAnUndeclaredProperty_IsRejectedWithItsPath()
    {
        using var body = JsonDocument.Parse(
            """{"code":50035,"message":"Invalid Form Body","errors":{"name":{"_errors":[{"code":"BASE_TYPE_REQUIRED","message":"This field is required","extra":1}]}}}"""
        );

        var errors = OpenApiContract.Current.Validator.ValidateNamed(body.RootElement, "ErrorResponse");

        Assert.Contains(errors, e => e.Contains("$.errors.name._errors[0]: undeclared property 'extra'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Validate_EveryChannelFamilyOfTheFakeWithAnInjectedProperty_IsRejectedThroughTheOneOf()
    {
        // Mutation check on real output: a oneOf schema (GuildChannelResponse) must not hide an undeclared property.
        await using var discord = FakeDiscord.Create();
        var lobby = discord.Seed.Guild("Test").Category("Lobby");
        using var rest = discord.CreateRestClient();
        foreach (var id in new[] { lobby.Id, lobby.TextChannel("a").Id, lobby.VoiceChannel("b").Id, lobby.ForumChannel("c").Id })
        {
            _ = await rest.GetChannelAsync(id, cancellationToken: TestContext.Current.CancellationToken);
        }

        var attempts = discord
            .Recorded.Requests.Where(static r => r.Method == "GET" && r.RouteTemplate == "/channels/{channel_id}")
            .ToList();

        Assert.Equal(4, attempts.Count);
        foreach (var attempt in attempts)
        {
            Assert.Empty(OpenApiContract.Current.Validate(attempt)); // the untouched response of each family conforms

            var node = JsonNode.Parse(attempt.ResponseBody!.Value.GetRawText())!.AsObject();
            node["injected"] = 1;
            using var mutated = JsonDocument.Parse(node.ToJsonString());

            var errors = OpenApiContract.Current.Validator.ValidateNamed(mutated.RootElement, "GuildChannelResponse");

            Assert.Contains(errors, e => e.Contains("$: undeclared property 'injected'", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Validate_ErrorEnvelopeWithAnUndeclaredProperty_IsRejected()
    {
        using var body = JsonDocument.Parse("""{"code":10003,"message":"Unknown Channel","stack":"…"}""");

        var errors = OpenApiContract.Current.Validator.ValidateNamed(body.RootElement, "ErrorResponse");

        Assert.Contains(errors, e => e.Contains("undeclared property 'stack'", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_PropertyWithARegisteredException_IsAcceptedAndRecordedAsUsed()
    {
        var exception = Registered("Base", "legacy");
        var validator = Validator(exception);

        var errors = Validate(validator, "Base", """{"id":"1","legacy":1}""");

        Assert.Empty(errors);
        Assert.Equal([exception], validator.UsedExceptions);
    }

    [Fact]
    public void Validate_ExceptionRegisteredOnAnotherSchema_DoesNotApply()
    {
        var validator = Validator(Registered("Cat", "legacy"));

        var errors = Validate(validator, "Base", """{"id":"1","legacy":1}""");

        Assert.Contains(errors, e => e.Contains("undeclared property 'legacy'", StringComparison.Ordinal));
        Assert.Empty(validator.UsedExceptions);
    }

    [Fact]
    public void Validate_ExceptionOnAnAllOfBranch_AppliesToTheWholeSchema()
    {
        var validator = Validator(Registered("Extra", "legacy"));

        Assert.Empty(Validate(validator, "Widget", """{"id":"1","legacy":1}"""));
    }

    [Fact]
    public void Validate_ExceptionAndAnotherUndeclaredProperty_RejectsOnlyTheOther()
    {
        var validator = Validator(Registered("Base", "legacy"));

        var errors = Validate(validator, "Base", """{"id":"1","legacy":1,"other":2}""");

        Assert.Single(errors);
        Assert.Contains("'other'", errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Level", "Level", "1")] // oneOf of const, the form of the Discord spec
    [InlineData("AnyLevel", "AnyLevel", "1")]
    [InlineData("Levelled", "Level", """{"level":1}""")] // through a property
    [InlineData("Levelled", "Level", """{"levels":[0,1]}""")] // an array item
    [InlineData("Levelled", "Level", """{"maybe":1}""")] // through oneOf [null, $ref]
    public void Validate_UnlistedValueWithARegisteredException_IsAcceptedAndRecordedAsUsed(string schema, string enumeration, string json)
    {
        var exception = RegisteredValue(enumeration, 1);
        var validator = Validator(exception);

        var errors = Validate(validator, schema, json);

        Assert.Empty(errors);
        Assert.Equal([exception], validator.UsedExceptions);
    }

    [Theory]
    [InlineData("Level", "2", "matches none of the oneOf branches")] // another value of the same enumeration
    [InlineData("Level", "\"1\"", "expected integer")] // the same digits, but not the value
    [InlineData("Levelled", """{"levels":[1,2]}""", "$.levels[1]: matches none of the oneOf branches")]
    [InlineData("Levelled", """{"rank":1}""", "$.rank: matches none of the oneOf branches")] // another enumeration
    [InlineData("Levelled", """{"inline":1}""", "$.inline: 1 is not one of")] // an inline enumeration needs its own entry (Property and EnumValue)
    public void Validate_ValueTheExceptionDoesNotCover_IsRejected(string schema, string json, string expected)
    {
        var validator = Validator(RegisteredValue("Level", 1));

        var errors = Validate(validator, schema, json);

        Assert.Contains(errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_UnlistedValueWithoutAnException_IsRejected()
    {
        Assert.Contains(Validate("Levelled", """{"level":1}"""), e =>
            e.Contains("$.level: matches none of the oneOf branches", StringComparison.Ordinal)
        );
        Assert.Contains(Validate("Color", "\"blue\""), e => e.Contains("is not one of", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ExceptedValueOutsideTheFormatOfTheEnumeration_IsStillRejected()
    {
        var validator = Validator(RegisteredValue("Level", 2147483648));

        var errors = Validate(validator, "Level", "2147483648");

        Assert.Contains("does not fit in an int32", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Capped")] // the list is a oneOf, the bound sits in an allOf
    [InlineData("Digit")] // the list is an enum, the bound beside it
    public void Validate_ExceptedValue_StillFacesTheOtherConstraintsOfTheEnumeration(string enumeration)
    {
        Assert.Empty(Validate(Validator(RegisteredValue(enumeration, 1)), enumeration, "1"));

        var errors = Validate(Validator(RegisteredValue(enumeration, 10)), enumeration, "10");

        Assert.Contains("above the maximum", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)] // no entry matches the value
    [InlineData(0)] // an entry matches, but the enumeration already lists the value
    public void Validate_ListedValueOfAnExceptedEnumeration_DoesNotUseTheException(long registered)
    {
        var validator = Validator(RegisteredValue("Level", registered));

        Assert.Empty(Validate(validator, "Level", "0"));

        Assert.Empty(validator.UsedExceptions);
    }

    [Theory]
    [InlineData("Level", true)]
    [InlineData("AnyLevel", true)]
    [InlineData("Color", true)]
    [InlineData("Base", false)]
    [InlineData("Pet", false)] // oneOf of objects, not of constants
    [InlineData("Nullable", false)]
    public void IsEnumeration_ComponentSchema_TellsWhetherItListsItsValues(string schema, bool expected)
    {
        Assert.Equal(expected, Validator().IsEnumeration(schema));
    }

    [Fact]
    public void Validate_UnlistedInlineValueWithARegisteredException_IsAcceptedAndRecordedAsUsed()
    {
        var exception = RegisteredInlineValue("Levelled", "inline", 1);
        var validator = Validator(exception);

        var errors = Validate(validator, "Levelled", """{"inline":1}""");

        Assert.Empty(errors);
        Assert.Equal([exception], validator.UsedExceptions);
    }

    [Theory]
    [InlineData("Levelled", """{"inline":2}""", "$.inline: 2 is not one of")] // another value of the same property
    [InlineData("Levelled", """{"other":1}""", "$.other: 1 is not one of")] // another property of the same component
    [InlineData("Tiered", """{"inline":1}""", "$.inline: 1 is not one of")] // the same property of another component
    public void Validate_ValueTheInlineExceptionDoesNotCover_IsRejected(string schema, string json, string expected)
    {
        var validator = Validator(RegisteredInlineValue("Levelled", "inline", 1));

        var errors = Validate(validator, schema, json);

        Assert.Contains(expected, Assert.Single(errors), StringComparison.Ordinal);
        Assert.Empty(validator.UsedExceptions);
    }

    [Fact]
    public void Validate_ExceptedInlineValueAboveTheMaximum_IsStillRejected()
    {
        var validator = Validator(RegisteredInlineValue("Levelled", "inline", 10));

        var errors = Validate(validator, "Levelled", """{"inline":10}""");

        Assert.Contains("above the maximum", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)] // no entry matches the value
    [InlineData(0)] // an entry matches, but the property already lists the value
    public void Validate_ListedInlineValueOfAnExceptedProperty_DoesNotUseTheException(long registered)
    {
        var validator = Validator(RegisteredInlineValue("Levelled", "inline", registered));

        Assert.Empty(Validate(validator, "Levelled", """{"inline":0}"""));

        Assert.Empty(validator.UsedExceptions);
    }

    private static ContractException RegisteredValue(string enumeration, long value) =>
        new(enumeration, null, "The spec forgot it.", "developers/resources/user.mdx:10", "GET /users/{user_id}", "PAR-SPEC-01", value);

    private static ContractException RegisteredInlineValue(string schema, string property, long value) =>
        Registered(schema, property) with
        {
            EnumValue = value,
        };

    private static IReadOnlyList<string> Validate(string schema, string json) => Validate(Validator(), schema, json);

    private static IReadOnlyList<string> Validate(JsonSchemaValidator validator, string schema, string json)
    {
        using var instance = JsonDocument.Parse(json);
        return validator.ValidateNamed(instance.RootElement, schema);
    }

    private static JsonSchemaValidator Validator(params ContractException[] exceptions)
    {
        var schemas = JsonDocument
            .Parse(Components)
            .RootElement.EnumerateObject()
            .ToDictionary(static p => p.Name, static p => p.Value, StringComparer.Ordinal);
        return new JsonSchemaValidator(schemas, exceptions);
    }

    private static ContractException Registered(string schema, string property) =>
        new(schema, property, "The spec forgot it.", "developers/resources/user.mdx:10", "GET /users/{user_id}", "PAR-SPEC-01");

    private static RecordedRestRequest Attempt(string responseJson) =>
        RecordedRestRequest.From(
            new RestAttempt
            {
                Method = "GET",
                RouteTemplate = "/users/{user_id}",
                StatusCode = HttpStatusCode.OK,
                ResponseBody = System.Text.Encoding.UTF8.GetBytes(responseJson),
            }
        );
}
