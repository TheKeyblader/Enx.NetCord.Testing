using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Validation;

/// <summary>
/// <see cref="FormValidation.FormatChoices(ReadOnlySpan{int})"/>, the single writer of the <c>BASE_TYPE_CHOICES</c> messages (ADR 0005, amendment
/// 05C, § 5): Discord prints a Python tuple, with a trailing comma for a single value (observed for integers, UR-004).
/// </summary>
public sealed class FormatChoicesTests
{
    [Theory]
    [InlineData("()")]
    [InlineData("(0,)", 0)]
    [InlineData("(2,)", 2)]
    [InlineData("(0, 5)", 0, 5)]
    [InlineData("(0, 2, 4, 5, 13, 14, 15)", 0, 2, 4, 5, 13, 14, 15)]
    [InlineData("(60, 300, 900, 1800, 3600)", 60, 300, 900, 1800, 3600)]
    public void FormatChoices_Integers_PrintsATuple(string expected, params int[] choices)
    {
        Assert.Equal(expected, FormValidation.FormatChoices(choices));
    }

    [Theory]
    [InlineData("()")]
    [InlineData("('a',)", "a")]
    [InlineData("('a', 'b')", "a", "b")]
    [InlineData("('roles', 'users', 'everyone')", "roles", "users", "everyone")]
    public void FormatChoices_Strings_PrintsASingleQuotedTuple(string expected, params string[] choices)
    {
        Assert.Equal(expected, FormValidation.FormatChoices(choices));
    }

    [Fact]
    public void FormatChoices_Integers_IgnoresTheCultureOfTheThread()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");

            Assert.Equal("(1, 2)", FormValidation.FormatChoices([1, 2]));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Fact]
    public void AddChoices_Integers_AddsABaseTypeChoicesErrorAtThePath()
    {
        var errors = new FormErrors();

        FormValidation.AddChoices(errors, "type", [0]);

        using var json = JsonDocument.Parse(DiscordError.InvalidFormBody(errors).ToJson());
        var entry = json.RootElement.GetProperty("errors").GetProperty("type").GetProperty("_errors")[0];
        Assert.Equal("BASE_TYPE_CHOICES", entry.GetProperty("code").GetString());
        Assert.Equal("Value must be one of (0,).", entry.GetProperty("message").GetString());
    }

    [Fact]
    public void AddChoices_Strings_AddsABaseTypeChoicesErrorAtThePath()
    {
        var errors = new FormErrors();

        FormValidation.AddChoices(errors, "default_tag_setting", ["match_all", "match_some"]);

        using var json = JsonDocument.Parse(DiscordError.InvalidFormBody(errors).ToJson());
        var entry = json.RootElement.GetProperty("errors").GetProperty("default_tag_setting").GetProperty("_errors")[0];
        Assert.Equal("Value must be one of ('match_all', 'match_some').", entry.GetProperty("message").GetString());
    }
}
