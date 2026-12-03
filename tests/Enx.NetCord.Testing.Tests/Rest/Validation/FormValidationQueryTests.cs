using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Validation;

/// <summary>The query-string helpers of <see cref="FormValidation"/>: <c>ReadQueryInteger</c>, <c>ReadQuerySnowflake</c> and <c>ReadQueryBoolean</c>.</summary>
public sealed class FormValidationQueryTests
{
    private static FakeRestRequest Request(params (string Name, string Value)[] query)
        => new(
            new RouteOperation("GET", "/x", null, RouteSecurity.Bot),
            new Dictionary<string, string>(),
            [.. query.Select(q => new KeyValuePair<string, string>(q.Name, q.Value))],
            null,
            RestCaller.Anonymous,
            FakeDiscordState.Create());

    private static JsonElement Tree(FormErrors errors)
    {
        using var document = JsonDocument.Parse(DiscordError.InvalidFormBody(errors).ToJson());
        return document.RootElement.GetProperty("errors").Clone();
    }

    private static JsonElement FirstError(JsonElement tree, string name)
        => tree.GetProperty(name).GetProperty("_errors")[0];

    private static string CodeAt(JsonElement tree, string name)
        => FirstError(tree, name).GetProperty("code").GetString()!;

    [Fact]
    public void ReadQueryInteger_AbsentValidAndInvalid_FollowTheBodyCoercionRules()
    {
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadQueryInteger(Request(), "limit", 1, 100, errors));
        Assert.Equal(25, FormValidation.ReadQueryInteger(Request(("limit", "25")), "limit", 1, 100, errors));
        Assert.True(errors.IsEmpty);

        Assert.Null(FormValidation.ReadQueryInteger(Request(("limit", "0")), "limit", 1, 100, errors));
        Assert.Equal("NUMBER_TYPE_MIN", CodeAt(Tree(errors), "limit"));
        var coerce = new FormErrors();
        Assert.Null(FormValidation.ReadQueryInteger(Request(("limit", "")), "limit", 1, 100, coerce));
        Assert.Equal("NUMBER_TYPE_COERCE", CodeAt(Tree(coerce), "limit"));
    }

    [Fact]
    public void ReadQuerySnowflake_AbsentValidAndInvalid_ReturnTheIdNullOrAnError()
    {
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadQuerySnowflake(Request(), "before", errors));
        Assert.Equal(123UL, FormValidation.ReadQuerySnowflake(Request(("before", "123")), "before", errors));
        Assert.True(errors.IsEmpty);

        Assert.Null(FormValidation.ReadQuerySnowflake(Request(("before", "-1")), "before", errors));
        Assert.Equal("NUMBER_TYPE_COERCE", CodeAt(Tree(errors), "before"));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("TRUE", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("0", false)]
    public void ReadQueryBoolean_AcceptedSpellings_ReturnTheValue(string raw, bool expected)
    {
        var errors = new FormErrors();

        Assert.Equal(expected, FormValidation.ReadQueryBoolean(Request(("with_counts", raw)), "with_counts", errors));
        Assert.True(errors.IsEmpty);
    }

    [Fact]
    public void ReadQueryBoolean_Absent_ReturnsNullWithoutError()
    {
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadQueryBoolean(Request(), "with_counts", errors));
        Assert.True(errors.IsEmpty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("yes")]
    [InlineData("2")]
    [InlineData(" true")]
    [InlineData("maybe")] // Observed on Discord, 2026-12-03 (UR-004, second run): GET /guilds/{id}?with_counts=maybe.
    public void ReadQueryBoolean_InvalidValue_AddsBooleanTypeConvertAtTheParameter(string raw)
    {
        var errors = new FormErrors();

        Assert.Null(FormValidation.ReadQueryBoolean(Request(("with_counts", raw)), "with_counts", errors));

        var error = FirstError(Tree(errors), "with_counts");
        Assert.Equal("BOOLEAN_TYPE_CONVERT", error.GetProperty("code").GetString());
        Assert.Equal("Must be either true or false.", error.GetProperty("message").GetString());
    }
}
