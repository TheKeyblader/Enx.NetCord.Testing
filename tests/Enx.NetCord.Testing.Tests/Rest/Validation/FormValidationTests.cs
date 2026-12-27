using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Validation;

public sealed class FormValidationTests
{
    private static FakeRestRequest Request(string? body = null, params (string Name, string Value)[] routeParameters) =>
        new(
            new RouteOperation("POST", "/x", null, RouteSecurity.Bot),
            routeParameters.ToDictionary(p => p.Name, p => p.Value),
            [],
            body is null ? null : new RestRequestBody(Encoding.UTF8.GetBytes(body), "application/json"),
            RestCaller.Anonymous,
            FakeDiscordState.Create()
        );

    private static JsonElement ErrorTree(DiscordError error)
    {
        using var document = JsonDocument.Parse(error.ToJson());
        return document.RootElement.GetProperty("errors").Clone();
    }

    private static string FirstCode(JsonElement tree, params string[] path)
    {
        var node = tree;
        foreach (var part in path)
        {
            node = node.GetProperty(part);
        }

        return node.GetProperty("_errors")[0].GetProperty("code").GetString()!;
    }

    [Theory]
    [InlineData("0", 0UL)]
    [InlineData("123456789012345678", 123456789012345678UL)]
    [InlineData("18446744073709551615", ulong.MaxValue)]
    public void TryParseSnowflake_Digits_ReturnsTheId(string raw, ulong expected)
    {
        Assert.True(FormValidation.TryParseSnowflake(raw, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData(" 1")]
    [InlineData("1.5")]
    [InlineData("18446744073709551616")]
    public void TryParseSnowflake_NotASnowflake_ReturnsFalse(string raw)
    {
        Assert.False(FormValidation.TryParseSnowflake(raw, out _));
    }

    [Fact]
    public void NotSnowflakeMessage_Value_QuotesTheRawText()
    {
        Assert.Equal("Value \"abc\" is not snowflake.", FormValidation.NotSnowflakeMessage("abc"));
    }

    [Fact]
    public void ValidateRouteSnowflake_ValidParameter_CarriesTheParsedId()
    {
        var validation = FormValidation.ValidateRouteSnowflake(Request(null, ("channel_id", "42")), "channel_id");

        Assert.False(validation.IsInvalid);
        Assert.Equal(42UL, validation.Payload);
    }

    [Fact]
    public void ValidateRouteSnowflake_InvalidParameter_Returns50035AtTheParameterPath()
    {
        var validation = FormValidation.ValidateRouteSnowflake(Request(null, ("channel_id", "abc")), "channel_id");

        Assert.True(validation.IsInvalid);
        Assert.Equal(50035, validation.Error.Code);
        var tree = ErrorTree(validation.Error);
        Assert.Equal("NUMBER_TYPE_COERCE", FirstCode(tree, "channel_id"));
        Assert.Equal(
            "Value \"abc\" is not snowflake.",
            tree.GetProperty("channel_id").GetProperty("_errors")[0].GetProperty("message").GetString()
        );
    }

    [Fact]
    public void TryReadJsonObject_Object_ReturnsTheDocument()
    {
        var ok = FormValidation.TryReadJsonObject(Request("{\"a\":1}"), out var document, out var error);

        Assert.True(ok);
        Assert.Null(error);
        using (document)
        {
            Assert.Equal(1, document!.RootElement.GetProperty("a").GetInt32());
        }
    }

    [Fact]
    public void TryReadJsonObject_NoBody_Returns50109()
    {
        var ok = FormValidation.TryReadJsonObject(Request(), out var document, out var error);

        Assert.False(ok);
        Assert.Null(document);
        Assert.Equal(50109, error!.Code);
    }

    [Fact]
    public void TryReadJsonObject_MalformedJson_Returns50109()
    {
        var ok = FormValidation.TryReadJsonObject(Request("{"), out var document, out var error);

        Assert.False(ok);
        Assert.Null(document);
        Assert.Equal(50109, error!.Code);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("12")]
    [InlineData("null")]
    public void TryReadJsonObject_NonObjectRoot_Returns50035ModelTypeConvertAtTheRoot(string body)
    {
        var ok = FormValidation.TryReadJsonObject(Request(body), out var document, out var error);

        Assert.False(ok);
        Assert.Null(document);
        Assert.Equal(50035, error!.Code);
        Assert.Equal("MODEL_TYPE_CONVERT", ErrorTree(error).GetProperty("_errors")[0].GetProperty("code").GetString());
        Assert.Equal(
            "Only dictionaries may be used in a ModelType",
            ErrorTree(error).GetProperty("_errors")[0].GetProperty("message").GetString()
        );
    }

    [Fact]
    public void ReadOptionalString_AbsentOrString_ReturnsTheValueWithoutErrors()
    {
        using var document = JsonDocument.Parse("{\"name\":\"bob\"}");
        var errors = new FormErrors();

        Assert.Equal("bob", FormValidation.ReadOptionalString(document.RootElement, "name", errors));
        Assert.Null(FormValidation.ReadOptionalString(document.RootElement, "other", errors));
        Assert.True(errors.IsEmpty);
    }

    [Theory]
    [InlineData("{\"name\":1}")]
    [InlineData("{\"name\":null}")]
    [InlineData("{\"name\":[]}")]
    public void ReadOptionalString_WrongType_AddsBaseTypeBadType(string body)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadOptionalString(document.RootElement, "name", errors));

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
        Assert.Equal("BASE_TYPE_BAD_TYPE", FirstCode(tree, "name"));
        Assert.Equal(
            "Value must be of type string.",
            tree.GetProperty("name").GetProperty("_errors")[0].GetProperty("message").GetString()
        );
    }

    [Theory]
    [InlineData("ab", true)]
    [InlineData("a", false)]
    [InlineData("abcd", false)]
    [InlineData("😀😀", true)]
    [InlineData("😀", false)]
    public void CheckLength_ValueAroundBounds_CountsCodePointsInclusively(string value, bool expected)
    {
        var errors = new FormErrors();

        Assert.Equal(expected, FormValidation.CheckLength(value, "name", 2, 3, errors));

        Assert.Equal(expected, errors.IsEmpty);
        if (!expected)
        {
            var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
            Assert.Equal("BASE_TYPE_BAD_LENGTH", FirstCode(tree, "name"));
            Assert.Equal(
                "Must be between 2 and 3 in length.",
                tree.GetProperty("name").GetProperty("_errors")[0].GetProperty("message").GetString()
            );
        }
    }

    [Theory]
    [InlineData("\"123\"", 123UL)]
    [InlineData("123", 123UL)]
    public void TryReadSnowflake_StringOrNumber_ReturnsTheId(string json, ulong expected)
    {
        using var document = JsonDocument.Parse(json);
        var errors = new FormErrors();

        Assert.True(FormValidation.TryReadSnowflake(document.RootElement, "id", errors, out var id));
        Assert.Equal(expected, id);
        Assert.True(errors.IsEmpty);
    }

    [Theory]
    [InlineData("\"abc\"", "Value \"abc\" is not snowflake.")]
    [InlineData("1.5", "Value \"1.5\" is not snowflake.")]
    [InlineData("true", "Value \"true\" is not snowflake.")]
    [InlineData("[]", "Value \"[]\" is not snowflake.")]
    public void TryReadSnowflake_NotASnowflake_AddsNumberTypeCoerce(string json, string message)
    {
        using var document = JsonDocument.Parse(json);
        var errors = new FormErrors();

        Assert.False(FormValidation.TryReadSnowflake(document.RootElement, "id", errors, out _));

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
        Assert.Equal("NUMBER_TYPE_COERCE", FirstCode(tree, "id"));
        Assert.Equal(message, tree.GetProperty("id").GetProperty("_errors")[0].GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("{\"t\":\"x\"}", true, "x")]
    [InlineData("{\"t\":null}", true, null)]
    [InlineData("{}", false, null)]
    public void ReadNullableString_StringNullOrAbsent_DistinguishesClearedFromNotSent(string body, bool expectedPresent, string? expected)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Equal(expected, FormValidation.ReadNullableString(document.RootElement, "t", errors, out var present));

        Assert.Equal(expectedPresent, present);
        Assert.True(errors.IsEmpty);
    }

    [Fact]
    public void ReadNullableString_WrongType_AddsBaseTypeBadType()
    {
        using var document = JsonDocument.Parse("{\"t\":3}");
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadNullableString(document.RootElement, "t", errors, out var present));

        Assert.False(present);
        Assert.Equal("BASE_TYPE_BAD_TYPE", FirstCode(ErrorTree(DiscordError.InvalidFormBody(errors)), "t"));
    }

    [Theory]
    [InlineData("{\"n\":5}", 5)]
    [InlineData("{\"n\":\"7\"}", 7)]
    [InlineData("{\"n\":0}", 0)]
    [InlineData("{\"n\":10}", 10)]
    [InlineData("{\"n\":null}", null)]
    [InlineData("{}", null)]
    public void ReadOptionalInteger_ValidOrAbsent_ReturnsTheValue(string body, int? expected)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Equal(expected, FormValidation.ReadOptionalInteger(document.RootElement, "n", 0, 10, errors));
        Assert.True(errors.IsEmpty);
    }

    [Theory]
    [InlineData("{\"n\":-1}", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.")]
    [InlineData("{\"n\":11}", "NUMBER_TYPE_MAX", "int value should be less than or equal to 10.")]
    [InlineData("{\"n\":99999999999}", "NUMBER_TYPE_MAX", "int value should be less than or equal to 10.")]
    [InlineData("{\"n\":1.5}", "NUMBER_TYPE_COERCE", "Value \"1.5\" is not int.")]
    [InlineData("{\"n\":\"abc\"}", "NUMBER_TYPE_COERCE", "Value \"abc\" is not int.")]
    [InlineData("{\"n\":true}", "NUMBER_TYPE_COERCE", "Value \"true\" is not int.")]
    [InlineData("{\"n\":[]}", "NUMBER_TYPE_COERCE", "Value \"[]\" is not int.")]
    public void ReadOptionalInteger_InvalidValue_AddsTheNumberError(string body, string code, string message)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadOptionalInteger(document.RootElement, "n", 0, 10, errors));

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
        Assert.Equal(code, FirstCode(tree, "n"));
        Assert.Equal(message, tree.GetProperty("n").GetProperty("_errors")[0].GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("{\"b\":true}", true)]
    [InlineData("{\"b\":false}", false)]
    [InlineData("{\"b\":null}", null)]
    [InlineData("{}", null)]
    [InlineData("{\"b\":1}", true)] // Observed on Discord, 2026-12-03 (UR-004, second run, § 6.a): {"nsfw":1} is accepted as true.
    [InlineData("{\"b\":0}", false)] // Observed on Discord, 2026-12-06 (UR-004, third run, 6.a to 6.h).
    [InlineData("{\"b\":\"true\"}", true)] // Observed on Discord, 2026-12-06 (UR-004, third run, 6.i): {"nsfw":"true"} is accepted.
    [InlineData("{\"b\":\"false\"}", false)] // Observed on Discord, 2026-12-27 (UR-004, fourth run), as "True" and "1".
    [InlineData("{\"b\":\"True\"}", true)]
    [InlineData("{\"b\":\"1\"}", true)]
    [InlineData("{\"b\":\"0\"}", false)] // Extrapolated from "1".
    public void ReadOptionalBoolean_ValidOrAbsent_ReturnsTheValue(string body, bool? expected)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Equal(expected, FormValidation.ReadOptionalBoolean(document.RootElement, "b", errors));
        Assert.True(errors.IsEmpty);
    }

    [Theory]
    [InlineData("{\"b\":\"yes\"}")]
    [InlineData("{\"b\":\"x\"}")]
    [InlineData("{\"b\":\"2\"}")] // Extrapolated: only the spellings of true, false, 1 and 0 are read.
    [InlineData("{\"b\":\"\"}")]
    [InlineData("{\"b\":2}")] // Observed on Discord, 2026-12-06 (UR-004, third run, 6.c to 6.h): 2, -1, 1.0 and 1.5 are refused.
    [InlineData("{\"b\":-1}")]
    [InlineData("{\"b\":1.5}")]
    [InlineData("{\"b\":1.0}")]
    [InlineData("{\"b\":{}}")]
    [InlineData("{\"b\":[]}")]
    public void ReadOptionalBoolean_WrongType_AddsBooleanTypeConvert(string body)
    {
        // UR-004 § 1: observed on Discord on 2026-12-03 for {"nsfw":"x"}; the message never echoes the value.
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadOptionalBoolean(document.RootElement, "b", errors));

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
        Assert.Equal("BOOLEAN_TYPE_CONVERT", FirstCode(tree, "b"));
        Assert.Equal("Must be either true or false.", tree.GetProperty("b").GetProperty("_errors")[0].GetProperty("message").GetString());
    }

    [Theory]
    [Parity("50035")]
    [InlineData("{\"e\":1}", 1)]
    [InlineData("{\"e\":\"2\"}", 2)]
    [InlineData("{\"e\":null}", null)]
    [InlineData("{}", null)]
    public void ReadEnumeration_ValueOfTheEnumerationOrAbsent_ReturnsItWithoutAnError(string body, int? expected)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        var value = FormValidation.ReadEnumeration(document.RootElement, "e", [1, 2], errors);

        Assert.Equal(expected, value);
        Assert.True(errors.IsEmpty);
    }

    [Theory]
    [Parity("50035")]
    [InlineData("{\"e\":99}", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")] // UR-004, second run, 7.a.
    [InlineData("{\"e\":-1}", "ENUM_TYPE_COERCE", "Value \"-1\" is not a valid enum value.")]
    [InlineData("{\"e\":\"99\"}", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")]
    [InlineData("{\"e\":\"x\"}", "NUMBER_TYPE_COERCE", "Value \"x\" is not int32.")] // UR-004, third run, 7.c.
    [InlineData("{\"e\":\"\"}", "NUMBER_TYPE_COERCE", "Value \"\" is not int32.")]
    [InlineData("{\"e\":99.0}", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")] // UR-004, fourth run.
    [InlineData("{\"e\":1e3}", "ENUM_TYPE_COERCE", "Value \"1000\" is not a valid enum value.")]
    [InlineData("{\"e\":4294967296}", "ENUM_TYPE_COERCE", "Value \"4294967296\" is not a valid enum value.")]
    [InlineData("{\"e\":[]}", "ENUM_TYPE_COERCE", "Value \"[]\" is not a valid enum value.")]
    [InlineData("{\"e\":{}}", "ENUM_TYPE_COERCE", "Value \"{}\" is not a valid enum value.")]
    [InlineData("{\"e\":\"0.0\"}", "NUMBER_TYPE_COERCE", "Value \"0.0\" is not int32.")]
    [InlineData("{\"e\":false}", "ENUM_TYPE_COERCE", "Value \"0\" is not a valid enum value.")] // Extrapolated: false is 0.
    public void ReadEnumeration_ValueOutsideTheEnumerationOrNotAnInt32_AddsTheObservedError(string body, string code, string message)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadEnumeration(document.RootElement, "e", [1, 2], errors));

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
        Assert.Equal(code, FirstCode(tree, "e"));
        Assert.Equal(message, tree.GetProperty("e").GetProperty("_errors")[0].GetProperty("message").GetString());
    }

    [Theory]
    [Parity("50035")]
    [InlineData("{\"e\":\"+1\"}")] // UR-004, third run, 7.j and 7.k: the text of a string is read tolerantly.
    [InlineData("{\"e\":\" 1\"}")]
    [InlineData("{\"e\":\"01\"}")]
    [InlineData("{\"e\":\" 1 \"}")] // UR-004, fourth run, as the underscore.
    [InlineData("{\"e\":\"0_1\"}")]
    [InlineData("{\"e\":true}")] // UR-004, fourth run: true is read as 1.
    public void ReadEnumeration_TolerantSpellingOfAValue_IsAccepted(string body)
    {
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        Assert.Equal(1, FormValidation.ReadEnumeration(document.RootElement, "e", [1, 2], errors));
        Assert.True(errors.IsEmpty);
    }

    [Fact]
    [Parity("50035")]
    public void FormErrors_ConversionErrorAnywhere_LeavesOutEveryOtherError()
    {
        // UR-074 (observed on PATCH /channels/{channel_id}, UR-004 third run 6.j): the constraints are cut, those added before the conversion
        // and those added after it, whatever their path.
        var errors = new FormErrors();
        errors.Add("name", "BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length.");
        errors.Add("name", "CHANNEL_NAME_INVALID", "Channel name cannot be \"\"");
        errors.Add("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.");
        errors.Add("position", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.");

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));

        Assert.Equal("NUMBER_TYPE_COERCE", FirstCode(tree, "rate_limit_per_user"));
        Assert.False(tree.TryGetProperty("name", out _));
        Assert.False(tree.TryGetProperty("position", out _));
    }

    [Fact]
    [Parity("50035")]
    public void FormErrors_SeveralConversionErrors_KeepsAllOfThemInTheOrderAdded()
    {
        // Two conversions gathered: observed on Discord, 2026-12-27 (UR-004, fourth run).
        var errors = new FormErrors();
        errors.Add("nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false.");
        errors.Add("name", "BASE_TYPE_REQUIRED", "This field is required");
        errors.Add("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.");

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));

        Assert.Equal(["nsfw", "rate_limit_per_user"], tree.EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    [Parity("50035")]
    public void FormErrors_OnlyConstraints_KeepsAllOfThem()
    {
        var errors = new FormErrors();
        errors.Add("name", "BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length.");
        errors.Add("position", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.");

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));

        Assert.Equal(["name", "position"], tree.EnumerateObject().Select(property => property.Name));
    }

    [Theory]
    [Parity("50035")]
    [InlineData("NUMBER_TYPE_COERCE", true)]
    [InlineData("BIGINT_TYPE_COERCE", true)]
    [InlineData("ENUM_TYPE_COERCE", true)]
    [InlineData("BOOLEAN_TYPE_CONVERT", true)]
    [InlineData("STRING_TYPE_CONVERT", true)]
    [InlineData("MODEL_TYPE_CONVERT", true)]
    [InlineData("BASE_TYPE_BAD_TYPE", true)]
    [InlineData("DATE_TIME_TYPE_PARSE", true)]
    [InlineData("NUMBER_TYPE_MIN", false)]
    [InlineData("NUMBER_TYPE_MAX", false)]
    [InlineData("BASE_TYPE_BAD_LENGTH", false)]
    [InlineData("BASE_TYPE_MAX_LENGTH", false)]
    [InlineData("BASE_TYPE_REQUIRED", false)]
    [InlineData("BASE_TYPE_CHOICES", false)]
    [InlineData("BASE_TYPE_ARRAY_UNIQUE", false)]
    [InlineData("IMAGE_INVALID", false)]
    [InlineData("CHANNEL_NAME_INVALID", false)]
    public void FormErrors_IsConversion_ClassifiesTheCodesOfTheFormReaders(string code, bool expected) =>
        Assert.Equal(expected, FormErrors.IsConversion(code));

    [Fact]
    public void FormErrors_Flatten_ListsTheErrorsInOrderAndAppliesTheConversionCutOfTheTree()
    {
        var errors = new FormErrors();
        errors.Scope("components").Add("0.custom_id", "BASE_TYPE_REQUIRED", "required");
        errors.Add(string.Empty, "BASE_TYPE_BAD_LENGTH", "bad length");

        Assert.Equal(
            [("components.0.custom_id", "BASE_TYPE_REQUIRED", "required"), (string.Empty, "BASE_TYPE_BAD_LENGTH", "bad length")],
            errors.Flatten()
        );

        errors.Scope("data").Add("flags", "NUMBER_TYPE_COERCE", "not a number");

        Assert.Equal([("data.flags", "NUMBER_TYPE_COERCE", "not a number")], errors.Scope("data").Flatten());
        Assert.Empty(new FormErrors().Flatten());
    }

    [Fact]
    public void AddBadType_NestedPath_AddsBaseTypeBadType()
    {
        var errors = new FormErrors();
        FormValidation.AddBadType(errors, "tags.0", "array");

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
        Assert.Equal("BASE_TYPE_BAD_TYPE", FirstCode(tree, "tags", "0"));
        Assert.Equal(
            "Value must be of type array.",
            tree.GetProperty("tags").GetProperty("0").GetProperty("_errors")[0].GetProperty("message").GetString()
        );
    }

    [Fact]
    public void AddRequired_Field_AddsBaseTypeRequired()
    {
        var errors = new FormErrors();
        FormValidation.AddRequired(errors, "name");

        var tree = ErrorTree(DiscordError.InvalidFormBody(errors));
        Assert.Equal("BASE_TYPE_REQUIRED", FirstCode(tree, "name"));
        Assert.Equal("This field is required", tree.GetProperty("name").GetProperty("_errors")[0].GetProperty("message").GetString());
    }
}
