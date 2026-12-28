using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Serialization;
using Xunit;
using ComponentsRefusal = Enx.NetCord.Testing.State.ComponentsRefusal;
using StateComponents = Enx.NetCord.Testing.State.MessageComponents;

namespace Enx.NetCord.Testing.Tests.Rest.Validation;

/// <summary>
/// The structure check of the components of a message, shared by the channel routes, the callback, the followups and <c>@original</c>
/// (<see cref="ComponentValidation"/>, M2-05B): which rule refuses which shape, at which path and with which code. The routes themselves are
/// tested through NetCord's <c>RestClient</c> (<c>MessageComponentValidationTests</c>, <c>InteractionComponentValidationTests</c>).
/// </summary>
public sealed partial class ComponentValidationTests
{
    private const string Row = """{"type":1,"components":[ROW]}""";

    private static string Button(string customId) => $$"""{"type":2,"style":1,"label":"x","custom_id":"{{customId}}"}""";

    private static string RowOf(params string[] children) => Row.Replace("ROW", string.Join(",", children), StringComparison.Ordinal);

    private static string Array(params string[] items) => "[" + string.Join(",", items) + "]";

    private static string Text(string content = "hello") => $$"""{"type":10,"content":"{{content}}"}""";

    private static string Select(string extra = "") => $$"""{"type":3,"custom_id":"menu","options":[{"label":"A","value":"a"}]{{extra}}}""";

    private static string Chars(char value, int count) => new(value, count);

    /// <summary>Reads <c>components</c> with the rules and flattens the errors to <c>path=CODE</c>, sorted.</summary>
    private static (string[] Errors, FormErrors Collector) Read(string components, ComponentMode? mode = ComponentMode.Legacy)
    {
        using var document = JsonDocument.Parse($$"""{"components":{{components}}}""");
        var errors = new FormErrors();
        ComponentValidation.ReadMessageComponents(document.RootElement, "components", mode, errors, out _);
        var flat = new List<string>();
        Flatten(errors.Root, string.Empty, flat);
        flat.Sort(StringComparer.Ordinal);
        return ([.. flat], errors);
    }

    private static string[] Errors(string components, ComponentMode? mode = ComponentMode.Legacy) => Read(components, mode).Errors;

    private static void Flatten(FormErrorNode node, string path, List<string> into)
    {
        foreach (var error in node.Errors)
        {
            into.Add($"{path}={error.Code}");
        }

        foreach (var (name, child) in node.Children)
        {
            Flatten(child, path.Length == 0 ? name : $"{path}.{name}", into);
        }
    }

    [Fact]
    [Parity("component:validation")]
    public void ReadMessageComponents_ValidRowsAndMenu_NoError()
    {
        var components = Array(
            RowOf(Button("a"), Button("b"), """{"type":2,"style":5,"label":"docs","url":"https://example.com"}"""),
            RowOf(Select())
        );

        Assert.Empty(Errors(components));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void ReadMessageComponents_MoreThanFortyTopLevelItems_OnlyTheCountIsRefused(int mode)
    {
        var components = Array([.. Enumerable.Repeat("""{"type":1,"components":[]}""", 41)]);

        Assert.Equal(["components=BASE_TYPE_MAX_LENGTH"], Errors(components, mode < 0 ? null : (ComponentMode)mode));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_SixActionRows_Legacy_RefusesTheCountButNoModeAndV2DoNot()
    {
        var rows = Array([.. Enumerable.Range(0, 6).Select(i => RowOf(Button($"b{i.ToString(CultureInfo.InvariantCulture)}")))]);

        Assert.Equal(["components=BASE_TYPE_MAX_LENGTH"], Errors(rows));
        Assert.Empty(Errors(rows, mode: null));
        Assert.Empty(Errors(rows, ComponentMode.V2));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""[{"type":2,"style":1,"custom_id":"a"}]""", "components.0.type=UNION_TYPE_CHOICES")]
    [InlineData("""[{"type":10,"content":"x"}]""", "components.0.type=UNION_TYPE_CHOICES")]
    [InlineData("""[{"type":99}]""", "components.0.type=UNION_TYPE_CHOICES")]
    [InlineData("""[{"components":[]}]""", "components.0.type=BASE_TYPE_REQUIRED")]
    [InlineData("""[{"type":"x"}]""", "components.0.type=NUMBER_TYPE_COERCE")]
    [InlineData("""["x"]""", "components.0=MODEL_TYPE_CONVERT")]
    public void ReadMessageComponents_LegacyTopLevelThatIsNotAnActionRow_IsRefused(string components, string expected)
    {
        Assert.Equal([expected], Errors(components));
    }

    [Fact]
    [Parity("component:validation")]
    public void ReadMessageComponents_TypeChoicesMessage_ListsTheTypesOfThePosition()
    {
        var (_, collector) = Read("""[{"type":2,"style":1,"custom_id":"a"}]""");
        var legacy = Assert.Single(collector.Root.GetOrAddChild("components").GetOrAddChild("0").GetOrAddChild("type").Errors);
        var (_, v2) = Read("""[{"type":4}]""", ComponentMode.V2);
        var top = Assert.Single(v2.Root.GetOrAddChild("components").GetOrAddChild("0").GetOrAddChild("type").Errors);

        Assert.Equal("""Value of field "type" must be one of (1,).""", legacy.Message);
        Assert.Equal("""Value of field "type" must be one of (1, 9, 10, 12, 13, 14, 17).""", top.Message);
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""[{"type":1,"components":[{"type":1,"components":[]}]}]""", "components.0.components.0.type=UNION_TYPE_CHOICES")]
    [InlineData(
        """[{"type":1,"components":[{"type":4,"custom_id":"t","style":1}]}]""",
        "components.0.components.0.type=UNION_TYPE_CHOICES"
    )]
    [InlineData("""[{"type":1,"components":[{"type":10,"content":"x"}]}]""", "components.0.components.0.type=UNION_TYPE_CHOICES")]
    [InlineData("""[{"type":1,"components":[]}]""", "components.0.components=BASE_TYPE_BAD_LENGTH")]
    [InlineData("""[{"type":1}]""", "components.0.components=BASE_TYPE_REQUIRED")]
    [InlineData("""[{"type":1,"components":"x"}]""", "components.0.components=BASE_TYPE_BAD_TYPE")]
    public void ReadMessageComponents_ActionRowContent_IsJudged(string components, string expected)
    {
        Assert.Equal([expected], Errors(components));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_SixButtonsInARow_RefusesTheCountWithoutAWidthError()
    {
        var buttons = Enumerable.Range(0, 6).Select(i => Button($"b{i.ToString(CultureInfo.InvariantCulture)}")).ToArray();

        Assert.Equal(["components.0.components=BASE_TYPE_BAD_LENGTH"], Errors(Array(RowOf(buttons))));
        Assert.Empty(Errors(Array(RowOf(buttons[..5]))));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_SelectMenuMixedInARow_ExceedsTheWidthAtTheSecondComponent()
    {
        var button = Button("b");
        var menu = Select();
        var other = Select().Replace("\"menu\"", "\"other\"", StringComparison.Ordinal);
        const string Expected = "components.0.components.1=COMPONENT_LAYOUT_WIDTH_EXCEEDED";

        Assert.Equal([Expected], Errors(Array(RowOf(button, menu))));
        Assert.Equal([Expected], Errors(Array(RowOf(menu, button))));
        Assert.Equal([Expected], Errors(Array(RowOf(menu, other))));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{"type":2,"label":"x","custom_id":"a"}""", "components.0.components.0.style=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":2,"style":9,"custom_id":"a"}""", "components.0.components.0.style=ENUM_TYPE_COERCE")]
    [InlineData("""{"type":2,"style":1}""", "components.0.components.0.custom_id=BASE_TYPE_REQUIRED")]
    [InlineData(
        """{"type":2,"style":3,"custom_id":"a","url":"https://example.com"}""",
        "components.0.components.0.url=BUTTON_COMPONENT_FIELD_NOT_ALLOWED"
    )]
    [InlineData("""{"type":2,"style":5,"label":"x"}""", "components.0.components.0.url=BASE_TYPE_REQUIRED")]
    [InlineData(
        """{"type":2,"style":5,"url":"https://example.com","custom_id":"a"}""",
        "components.0.components.0.custom_id=BUTTON_COMPONENT_FIELD_NOT_ALLOWED"
    )]
    [InlineData("""{"type":2,"style":5,"url":"ftp://example.com"}""", "components.0.components.0.url=BUTTON_COMPONENT_INVALID_URL")]
    [InlineData("""{"type":2,"style":5,"url":"not a url"}""", "components.0.components.0.url=URL_TYPE_INVALID_URL")]
    [InlineData("""{"type":2,"style":5,"url":"/path"}""", "components.0.components.0.url=URL_TYPE_INVALID_URL")]
    [InlineData("""{"type":2,"style":5,"url":"file:///path"}""", "components.0.components.0.url=BUTTON_COMPONENT_INVALID_URL")]
    [InlineData("""{"type":2,"style":6}""", "components.0.components.0.sku_id=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":2,"style":6,"sku_id":"1","label":"x"}""", "components.0.components.0.label=BUTTON_COMPONENT_FIELD_NOT_ALLOWED")]
    [InlineData(
        """{"type":2,"style":6,"sku_id":"1","custom_id":"a"}""",
        "components.0.components.0.custom_id=BUTTON_COMPONENT_FIELD_NOT_ALLOWED"
    )]
    [InlineData(
        """{"type":2,"style":6,"sku_id":"1","emoji":{"name":"x"}}""",
        "components.0.components.0.emoji=BUTTON_COMPONENT_FIELD_NOT_ALLOWED"
    )]
    [InlineData(
        """{"type":2,"style":1,"custom_id":"a","sku_id":"1"}""",
        "components.0.components.0.sku_id=BUTTON_COMPONENT_FIELD_NOT_ALLOWED"
    )]
    [InlineData(
        """{"type":2,"style":1,"custom_id":"a","emoji":{"id":"x","name":"y"}}""",
        "components.0.components.0.emoji.id=NUMBER_TYPE_COERCE"
    )]
    // UR-196: a name is only required of an emoji that has no id.
    [InlineData("""{"type":2,"style":1,"custom_id":"a","emoji":{}}""", "components.0.components.0.emoji.name=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":2,"style":1,"custom_id":"a","emoji":{"id":null}}""", "components.0.components.0.emoji.name=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":2,"style":1,"custom_id":"a","emoji":{"id":"x"}}""", "components.0.components.0.emoji.id=NUMBER_TYPE_COERCE")]
    [InlineData("""{"type":2,"style":1,"custom_id":"a","disabled":"x"}""", "components.0.components.0.disabled=BOOLEAN_TYPE_CONVERT")]
    public void ReadMessageComponents_Button_IsJudgedByItsStyle(string button, string expected)
    {
        Assert.Equal([expected], Errors(Array(RowOf(button))));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_ValidLinkAndPremiumButtons_NoError()
    {
        var link = """{"type":2,"style":5,"label":"docs","url":"discord://channels/1/2"}""";
        var premium = """{"type":2,"style":6,"sku_id":"123"}""";

        Assert.Empty(Errors(Array(RowOf(link, premium))));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_BoundsOfAButton_AreJudged()
    {
        var empty = Errors(Array(RowOf("""{"type":2,"style":1,"custom_id":""}""")));
        var tooLong = Errors(Array(RowOf($$"""{"type":2,"style":1,"custom_id":"{{Chars('a', 101)}}"}""")));
        var longest = Errors(Array(RowOf($$"""{"type":2,"style":1,"custom_id":"{{Chars('a', 100)}}","label":"{{Chars('b', 80)}}"}""")));
        var label = Errors(Array(RowOf($$"""{"type":2,"style":1,"custom_id":"a","label":"{{Chars('b', 81)}}"}""")));
        var url = Errors(Array(RowOf($$"""{"type":2,"style":5,"url":"https://example.com/{{Chars('u', 500)}}"}""")));

        Assert.Equal(["components.0.components.0.custom_id=BASE_TYPE_BAD_LENGTH"], empty);
        Assert.Equal(["components.0.components.0.custom_id=BASE_TYPE_BAD_LENGTH"], tooLong);
        Assert.Empty(longest);
        Assert.Equal(["components.0.components.0.label=BASE_TYPE_MAX_LENGTH"], label);
        Assert.Equal(["components.0.components.0.url=BASE_TYPE_MAX_LENGTH"], url);
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_DuplicateCustomId_IsRefusedAtTheSecondOne()
    {
        var sameRow = Array(RowOf(Button("x"), Button("x")));
        var otherRows = Array(RowOf(Button("x")), RowOf(Select().Replace("menu", "x", StringComparison.Ordinal)));

        Assert.Equal(["components.0.components.1.custom_id=COMPONENT_CUSTOM_ID_DUPLICATED"], Errors(sameRow));
        Assert.Equal(["components.1.components.0.custom_id=COMPONENT_CUSTOM_ID_DUPLICATED"], Errors(otherRows));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_ConversionError_CutsTheConstraints()
    {
        // UR-074: a value that is not of the type cuts the lengths and the required fields of the whole body.
        var components = Array(RowOf($$"""{"type":2,"style":1,"custom_id":5,"label":"{{Chars('b', 81)}}"}"""));

        Assert.Equal(["components.0.components.0.custom_id=BASE_TYPE_BAD_TYPE"], Errors(components));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{"type":3,"options":[{"label":"A","value":"a"}]}""", "components.0.components.0.custom_id=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":3,"custom_id":"m"}""", "components.0.components.0.options=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":3,"custom_id":"m","options":[]}""", "components.0.components.0.options=BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"type":3,"custom_id":"m","options":"x"}""", "components.0.components.0.options=BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"type":3,"custom_id":"m","options":["x"]}""", "components.0.components.0.options.0=MODEL_TYPE_CONVERT")]
    [InlineData("""{"type":3,"custom_id":"m","options":[{"value":"a"}]}""", "components.0.components.0.options.0.label=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":3,"custom_id":"m","options":[{"label":"A"}]}""", "components.0.components.0.options.0.value=BASE_TYPE_REQUIRED")]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"","value":"a"}]}""",
        "components.0.components.0.options.0.label=BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a","emoji":{"name":"x"},"default":"x"}]}""",
        "components.0.components.0.options.0.default=BOOLEAN_TYPE_CONVERT"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"}],"min_values":26}""",
        "components.0.components.0.min_values=NUMBER_TYPE_MAX"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"}],"min_values":-1}""",
        "components.0.components.0.min_values=NUMBER_TYPE_MIN"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"}],"max_values":0}""",
        "components.0.components.0.max_values=NUMBER_TYPE_MIN"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"}],"max_values":26}""",
        "components.0.components.0.max_values=NUMBER_TYPE_MAX"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"},{"label":"B","value":"b"},{"label":"C","value":"c"}],"min_values":3,"max_values":2}""",
        "components.0.components.0.min_values=SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"},{"label":"B","value":"b"}],"max_values":3}""",
        "components.0.components.0.max_values=SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS"
    )]
    [InlineData(
        """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"},{"label":"B","value":"a"}]}""",
        "components.0.components.0.options.1.value=SELECT_COMPONENT_OPTION_VALUE_DUPLICATED"
    )]
    [InlineData(
        """{"type":5,"custom_id":"m","default_values":[{"id":"1","type":"user"},{"id":"2","type":"user"}]}""",
        "components.0.components.0.default_values=SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE"
    )]
    [InlineData(
        """{"type":5,"custom_id":"m","min_values":2,"max_values":3,"default_values":[{"id":"1","type":"user"}]}""",
        "components.0.components.0.default_values=SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE"
    )]
    [InlineData("""{"type":5,"custom_id":"m","default_values":"x"}""", "components.0.components.0.default_values=BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"type":8,"custom_id":"m","channel_types":"x"}""", "components.0.components.0.channel_types=BASE_TYPE_BAD_TYPE")]
    public void ReadMessageComponents_SelectMenu_IsJudged(string menu, string expected)
    {
        Assert.Equal([expected], Errors(Array(RowOf(menu))));
    }

    // PAR-INT-07: the items of default_values are judged in a message as in a modal.
    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(5, """["x"]""", "default_values.0=MODEL_TYPE_CONVERT")]
    [InlineData(5, """[{"type":"user"}]""", "default_values.0.id=BASE_TYPE_REQUIRED")]
    [InlineData(5, """[{"id":"x","type":"user"}]""", "default_values.0.id=NUMBER_TYPE_COERCE")]
    [InlineData(5, """[{"id":"1"}]""", "default_values.0.type=BASE_TYPE_REQUIRED")]
    [InlineData(5, """[{"id":"1","type":1}]""", "default_values.0.type=BASE_TYPE_BAD_TYPE")]
    [InlineData(5, """[{"id":"1","type":"role"}]""", "default_values.0.type=BASE_TYPE_CHOICES")]
    [InlineData(6, """[{"id":"1","type":"user"}]""", "default_values.0.type=BASE_TYPE_CHOICES")]
    [InlineData(7, """[{"id":"1","type":"channel"}]""", "default_values.0.type=BASE_TYPE_CHOICES")]
    [InlineData(8, """[{"id":"1","type":"user"}]""", "default_values.0.type=BASE_TYPE_CHOICES")]
    public void ReadMessageComponents_DefaultValueItems_AreJudged(int type, string defaults, string expected)
    {
        var menu = $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m","default_values":{{defaults}}}""";

        Assert.Equal([$"components.0.components.0.{expected}"], Errors(Array(RowOf(menu))));
    }

    // PAR-INT-09: max_values defaults to 1 (reference.mdx), so a min_values above it contradicts an absent or null max_values.
    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void ReadMessageComponents_MinValuesAboveTheDefaultMaxValues_IsRefused(int type)
    {
        var options = type == 3 ? ""","options":[{"label":"A","value":"a"},{"label":"B","value":"b"},{"label":"C","value":"c"}]""" : "";
        var menu = $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m"{{options}}""";
        string[] expected = ["components.0.components.0.min_values=SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES"];

        Assert.Equal(expected, Errors(Array(RowOf(menu + ""","min_values":3}"""))));
        Assert.Equal(expected, Errors(Array(RowOf(menu + ""","min_values":2,"max_values":null}"""))));
        Assert.Empty(Errors(Array(RowOf(menu + ""","min_values":1}"""))));
        Assert.Empty(Errors(Array(RowOf(menu + ""","min_values":0}"""))));
        Assert.Empty(Errors(Array(RowOf(menu + ""","min_values":null,"max_values":null}"""))));
        Assert.Empty(Errors(Array(RowOf(menu + ""","min_values":3,"max_values":3}"""))));
        Assert.Equal(
            ["components.0.components.0.max_values=NUMBER_TYPE_MIN"],
            Errors(Array(RowOf(menu + ""","min_values":3,"max_values":0}""")))
        );
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_BoundsOfASelectMenu_AreJudged()
    {
        var options = string.Join(
            ",",
            Enumerable
                .Range(0, 26)
                .Select(i =>
                    $$"""{"label":"L{{i.ToString(CultureInfo.InvariantCulture)}}","value":"v{{i.ToString(CultureInfo.InvariantCulture)}}"}"""
                )
        );
        var tooMany = Errors(Array(RowOf($$"""{"type":3,"custom_id":"m","options":[{{options}}]}""")));
        var longest = Errors(
            Array(
                RowOf(
                    $$"""{"type":3,"custom_id":"m","placeholder":"{{Chars('p', 150)}}","min_values":0,"max_values":1,"options":[{"label":"{{Chars('l', 100)}}","value":"{{Chars('v', 100)}}","description":"{{Chars('d', 100)}}"}]}"""
                )
            )
        );
        var maxOptions = string.Join(
            ",",
            Enumerable
                .Range(0, 25)
                .Select(i =>
                    $$"""{"label":"L{{i.ToString(CultureInfo.InvariantCulture)}}","value":"v{{i.ToString(CultureInfo.InvariantCulture)}}"}"""
                )
        );
        var maxValuesAtTheOptionCount = Errors(
            Array(RowOf($$"""{"type":3,"custom_id":"m","min_values":0,"max_values":25,"options":[{{maxOptions}}]}"""))
        );
        var placeholder = Errors(
            Array(RowOf($$"""{"type":3,"custom_id":"m","placeholder":"{{Chars('p', 151)}}","options":[{"label":"A","value":"a"}]}"""))
        );
        var option = Errors(
            Array(
                RowOf(
                    $$"""{"type":3,"custom_id":"m","options":[{"label":"{{Chars('l', 101)}}","value":"{{Chars('v', 101)}}","description":"{{Chars('d', 101)}}"}]}"""
                )
            )
        );
        var defaults = Errors(
            Array(
                RowOf(
                    $$"""{"type":6,"custom_id":"m","default_values":[{{string.Join(",", Enumerable.Repeat("""{"id":"1","type":"role"}""", 26))}}]}"""
                )
            )
        );

        Assert.Equal(["components.0.components.0.options=BASE_TYPE_BAD_LENGTH"], tooMany);
        Assert.Empty(longest);
        Assert.Empty(maxValuesAtTheOptionCount);
        Assert.Equal(["components.0.components.0.placeholder=BASE_TYPE_MAX_LENGTH"], placeholder);
        Assert.Equal(
            [
                "components.0.components.0.options.0.description=BASE_TYPE_MAX_LENGTH",
                "components.0.components.0.options.0.label=BASE_TYPE_BAD_LENGTH",
                "components.0.components.0.options.0.value=BASE_TYPE_BAD_LENGTH",
            ],
            option
        );
        Assert.Equal(["components.0.components.0.default_values=BASE_TYPE_MAX_LENGTH"], defaults);
    }

    [Fact]
    [Parity("component:validation")]
    public void ReadMessageComponents_AllFiveEntityMenus_NoError()
    {
        // "ComponentType" is the stray field NetCord writes on its entity menus: it is ignored, not refused.
        var menus = new[] { 5, 6, 7, 8 }
            .Select(type =>
                $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m{{type.ToString(CultureInfo.InvariantCulture)}}","min_values":0,"max_values":3,"placeholder":"p","disabled":true,"ComponentType":{{type.ToString(CultureInfo.InvariantCulture)}}}"""
            )
            .ToArray();
        var rows = Array([.. menus.Select(menu => RowOf(menu)), RowOf(Select())]);

        // Five rows: one per menu kind (the string menu included).
        Assert.Empty(Errors(rows));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_NegativeIdAndEmojiNameTooLong_AreRefused()
    {
        var negativeId = Array($$"""{"type":1,"id":-1,"components":[{{Button("a")}}]}""");
        var emoji = Array(RowOf($$$"""{"type":2,"style":1,"custom_id":"a","emoji":{"name":"{{{Chars('e', 33)}}}"}}"""));
        var emojiLongest = Array(RowOf($$$"""{"type":2,"style":1,"custom_id":"a","emoji":{"name":"{{{Chars('e', 32)}}}"}}"""));

        Assert.Equal(["components.0.id=NUMBER_TYPE_MIN"], Errors(negativeId));
        Assert.Equal(["components.0.components.0.emoji.name=BASE_TYPE_MAX_LENGTH"], Errors(emoji));
        Assert.Empty(Errors(emojiLongest));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_AccentColorOutOfBounds_IsRefused()
    {
        string Container(string accent) => $$"""{"type":17,"accent_color":{{accent}},"components":[{{Text()}}]}""";

        Assert.Equal(["components.0.accent_color=NUMBER_TYPE_MAX"], Errors(Array(Container("16777216")), ComponentMode.V2));
        Assert.Equal(["components.0.accent_color=NUMBER_TYPE_MIN"], Errors(Array(Container("-1")), ComponentMode.V2));
        Assert.Empty(Errors(Array(Container("16777215")), ComponentMode.V2));
    }

    [Fact]
    [Parity("component:validation")]
    public void ReadMessageComponents_NoMode_AcceptsEitherTopLevel()
    {
        var components = Array(RowOf(Button("a")), Text());

        Assert.Empty(Errors(components, mode: null));
        Assert.Equal(["components.1.type=UNION_TYPE_CHOICES"], Errors(components));
        Assert.Empty(Errors(components, ComponentMode.V2));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_V2TopLevel_RefusesInteractiveComponents()
    {
        Assert.Equal(["components.0.type=UNION_TYPE_CHOICES"], Errors(Array(Button("a")), ComponentMode.V2));
        Assert.Equal(["components.0.type=UNION_TYPE_CHOICES"], Errors(Array(Select()), ComponentMode.V2));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_V2Total_CountsEveryNestedComponent()
    {
        var forty = Array([.. Enumerable.Repeat(Text(), 40)]);
        var inContainer = $$"""{"type":17,"components":[{{string.Join(",", Enumerable.Repeat(Text(), 39))}}]}""";
        var rowInContainer = $$"""{"type":17,"components":[{{RowOf(Button("a"), Button("b"))}}]}""";

        Assert.Empty(Errors(forty, ComponentMode.V2));
        Assert.Empty(Errors(Array(inContainer), ComponentMode.V2));
        Assert.Equal(["components=BASE_TYPE_MAX_LENGTH"], Errors(Array(inContainer, Text(), Text()), ComponentMode.V2));
        Assert.Empty(Errors(Array(rowInContainer), ComponentMode.V2));

        // An edit without flags leaves the size to the state, which counts the nested components of a stored Components V2 message.
        Assert.Empty(Errors(Array(inContainer, Text(), Text()), mode: null));
        using var tooMany = JsonDocument.Parse(Array(inContainer, Text(), Text()));
        Assert.NotNull(StateComponents.CheckTopLevel(StateComponents.ComponentsV2Flag, tooMany.RootElement));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_V2Layouts_AreJudgedByTheirNesting()
    {
        var section = $$"""{"type":9,"components":[{{Text()}}],"accessory":{{Button("a")}}}""";
        var noAccessory = $$"""{"type":9,"components":[{{Text()}}]}""";
        var fourTexts = $$"""{"type":9,"components":[{{string.Join(",", Enumerable.Repeat(Text(), 4))}}],"accessory":{{Button("b")}}}""";
        var buttonInSection = $$"""{"type":9,"components":[{{Button("c")}}],"accessory":{{Button("d")}}}""";
        var containerInContainer = """{"type":17,"components":[{"type":17,"components":[{"type":10,"content":"x"}]}]}""";
        var emptyContainer = """{"type":17,"components":[]}""";

        Assert.Empty(Errors(Array(section), ComponentMode.V2));
        Assert.Equal(["components.0.accessory=BASE_TYPE_REQUIRED"], Errors(Array(noAccessory), ComponentMode.V2));
        Assert.Equal(["components.0.components=BASE_TYPE_BAD_LENGTH"], Errors(Array(fourTexts), ComponentMode.V2));
        Assert.Equal(["components.0.components.0.type=UNION_TYPE_CHOICES"], Errors(Array(buttonInSection), ComponentMode.V2));
        Assert.Equal(["components.0.components.0.type=UNION_TYPE_CHOICES"], Errors(Array(containerInContainer), ComponentMode.V2));
        Assert.Equal(["components.0.components=BASE_TYPE_BAD_LENGTH"], Errors(Array(emptyContainer), ComponentMode.V2));
        Assert.Equal(["components.0.content=BASE_TYPE_REQUIRED"], Errors(Array("""{"type":10}"""), ComponentMode.V2));
        Assert.Equal(["components.0.content=BASE_TYPE_BAD_LENGTH"], Errors(Array(Text(string.Empty)), ComponentMode.V2));
        Assert.Empty(Errors(Array(Text(Chars('t', 4000))), ComponentMode.V2));
        Assert.Equal(["components.0.content=BASE_TYPE_BAD_LENGTH"], Errors(Array(Text(Chars('t', 4001))), ComponentMode.V2));
    }

    [Fact]
    [Parity("component:validation")]
    public void ReadMessageComponents_V2ContentComponents_AreAcceptedWithTheirOptionalFields()
    {
        var section =
            $$$"""{"type":9,"components":[{{{Text()}}}],"accessory":{"type":11,"media":{"url":"https://example.com/a.png"},"description":"alt","spoiler":true,"size":4}}""";
        var gallery =
            """{"type":12,"items":[{"media":{"url":"attachment://a.png"},"description":"alt","spoiler":false},{"media":{"url":"https://example.com/b.gif"}}]}""";
        var file = """{"type":13,"file":{"url":"attachment://a.txt"},"spoiler":true,"name":"ignored","size":3}""";
        var separator = """{"type":14,"divider":false,"spacing":2}""";
        var container = $$"""{"type":17,"accent_color":0,"spoiler":true,"components":[{{gallery}},{{file}},{{separator}}]}""";

        Assert.Empty(Errors(Array(section, gallery, file, separator, """{"type":14}""", container), ComponentMode.V2));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{"type":12}""", "components.0.items=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":12,"items":[]}""", "components.0.items=BASE_TYPE_BAD_LENGTH")]
    [InlineData(
        """{"type":12,"items":[{"media":{"url":"https://a.b/c"},"spoiler":"x"}]}""",
        "components.0.items.0.spoiler=BOOLEAN_TYPE_CONVERT"
    )]
    [InlineData("""{"type":12,"items":["x"]}""", "components.0.items.0=MODEL_TYPE_CONVERT")]
    [InlineData("""{"type":12,"items":[{"description":"d"}]}""", "components.0.items.0.media=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":12,"items":[{"media":{}}]}""", "components.0.items.0.media.url=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":12,"items":[{"media":"x"}]}""", "components.0.items.0.media=MODEL_TYPE_CONVERT")]
    [InlineData("""{"type":12,"items":[{"media":{"url":"not a url"}}]}""", "components.0.items.0.media.url=URL_TYPE_INVALID_URL")]
    [InlineData(
        """{"type":12,"items":[{"media":{"url":"https://a.b/c"},"description":""}]}""",
        "components.0.items.0.description=BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData("""{"type":13}""", "components.0.file=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":13,"file":{"url":"https://a.b/c.zip"}}""", "components.0.file.url=FILE_COMPONENT_ATTACHMENT_REFERENCE_REQUIRED")]
    [InlineData("""{"type":14,"spacing":3}""", "components.0.spacing=ENUM_TYPE_COERCE")]
    [InlineData("""{"type":14,"spacing":0}""", "components.0.spacing=ENUM_TYPE_COERCE")]
    [InlineData("""{"type":14,"divider":"x"}""", "components.0.divider=BOOLEAN_TYPE_CONVERT")]
    [InlineData("""{"type":17,"components":[{"type":10,"content":"x"}],"spoiler":"x"}""", "components.0.spoiler=BOOLEAN_TYPE_CONVERT")]
    public void ReadMessageComponents_V2ContentComponents_AreJudged(string component, string expected)
    {
        Assert.Equal([expected], Errors(Array(component), ComponentMode.V2));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_ThumbnailInASection_IsJudged()
    {
        string Section(string accessory) => $$"""{"type":9,"components":[{{Text()}}],"accessory":{{accessory}}}""";

        Assert.Equal(["components.0.accessory.media=BASE_TYPE_REQUIRED"], Errors(Array(Section("""{"type":11}""")), ComponentMode.V2));
        Assert.Equal(
            ["components.0.accessory.description=BASE_TYPE_BAD_LENGTH"],
            Errors(
                Array(
                    Section(
                        """{"type":11,"media":{"url":"https://a.b/c"},"description":"%s"}""".Replace(
                            "%s",
                            Chars('d', 1025),
                            StringComparison.Ordinal
                        )
                    )
                ),
                ComponentMode.V2
            )
        );
        Assert.Equal(
            ["components.0.accessory.size=ENUM_TYPE_COERCE"],
            Errors(Array(Section("""{"type":11,"media":{"url":"https://a.b/c"},"size":5}""")), ComponentMode.V2)
        );
        Assert.Equal(
            ["components.0.accessory.media.url=BASE_TYPE_MAX_LENGTH"],
            Errors(Array(Section($$$"""{"type":11,"media":{"url":"https://a.b/{{{Chars('x', 2040)}}}"}}""")), ComponentMode.V2)
        );
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_ComponentIds_AreUniqueInTheMessageExceptZero()
    {
        var duplicated = Array(
            """{"type":10,"id":7,"content":"a"}""",
            $$"""{"type":9,"id":8,"components":[{"type":10,"id":7,"content":"b"}],"accessory":{{Button("a")}}}"""
        );
        var zeros = Array("""{"type":10,"id":0,"content":"a"}""", """{"type":10,"id":0,"content":"b"}""", """{"type":10,"content":"c"}""");

        Assert.Equal(["components.1.components.0.id=COMPONENT_ID_DUPLICATED"], Errors(duplicated, ComponentMode.V2));
        Assert.Empty(Errors(zeros, ComponentMode.V2));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void CheckLegacyFields_OnlyAComponentsV2Message_RefusesContentEmbedsStickersAndPoll()
    {
        var errors = new FormErrors();
        ComponentValidation.CheckLegacyFields(
            errors,
            ComponentMode.V2,
            hasContent: true,
            hasEmbeds: true,
            hasStickers: true,
            hasPoll: true
        );
        var legacy = new FormErrors();
        ComponentValidation.CheckLegacyFields(legacy, ComponentMode.Legacy, true, true, true, true);
        ComponentValidation.CheckLegacyFields(legacy, mode: null, true, true, true, true);
        var none = new FormErrors();
        ComponentValidation.CheckLegacyFields(none, ComponentMode.V2, false, false, false, false);

        var flat = new List<string>();
        Flatten(errors.Root, string.Empty, flat);
        flat.Sort(StringComparer.Ordinal);
        Assert.Equal(
            [
                "content=MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2",
                "embeds=MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2",
                "poll=MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2",
                "sticker_ids=MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2",
            ],
            flat
        );
        Assert.True(legacy.IsEmpty);
        Assert.True(none.IsEmpty);
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void CheckLegacyFields_SharedClientTheme_IsRefusedOnlyForAComponentsV2Message()
    {
        var errors = new FormErrors();
        ComponentValidation.CheckLegacyFields(errors, ComponentMode.V2, false, false, false, false, hasSharedTheme: true);
        var legacy = new FormErrors();
        ComponentValidation.CheckLegacyFields(legacy, ComponentMode.Legacy, false, false, false, false, hasSharedTheme: true);

        var flat = new List<string>();
        Flatten(errors.Root, string.Empty, flat);
        Assert.Equal(["shared_client_theme=MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2"], flat);
        Assert.True(legacy.IsEmpty);
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_TextDisplays_TotalAtMost4000CharactersOnlyForAV2Message()
    {
        static string Section(params string[] texts) =>
            """{"type":9,"components":[TEXTS],"accessory":{"type":11,"media":{"url":"https://a.b/c"}}}""".Replace(
                "TEXTS",
                string.Join(",", texts),
                StringComparison.Ordinal
            );

        var atTheLimit = Array(Text(Chars('a', 2000)), Section(Text(Chars('b', 1000)), Text(Chars('c', 1000))));
        var over = Array(Text(Chars('a', 2000)), Section(Text(Chars('b', 1000)), Text(Chars('c', 1001))));
        var emoji = Array(Text(string.Concat(Enumerable.Repeat("\U0001F600", 4000))));

        Assert.Empty(Errors(atTheLimit, ComponentMode.V2));
        Assert.Equal(["components=BASE_TYPE_MAX_LENGTH"], Errors(over, ComponentMode.V2));
        Assert.Empty(Errors(emoji, ComponentMode.V2));

        // A text refused for its own length is not counted again in the total.
        Assert.Equal(["components.0.content=BASE_TYPE_BAD_LENGTH"], Errors(Array(Text(Chars('a', 4001))), ComponentMode.V2));

        // Without a mode (an edit that does not send flags) the state judges, with the stored flag.
        Assert.Empty(Errors(over, mode: null));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void CheckTopLevel_TextDisplays_AreCountedForAV2MessageOnly()
    {
        using var document = JsonDocument.Parse(Array(Text(Chars('a', 3000)), Text(Chars('b', 1001))));

        var v2 = StateComponents.CheckTopLevel(32768, document.RootElement);
        var legacy = StateComponents.CheckTopLevel(0, document.RootElement);

        Assert.Equal(4001, Assert.NotNull(v2).TextLength);
        Assert.Equal(0, Assert.NotNull(legacy).TextLength);
        var errors = new FormErrors();
        ComponentValidation.AddTopLevelRefusal(errors, "components", v2.Value);
        var flat = new List<string>();
        Flatten(errors.Root, string.Empty, flat);
        Assert.Equal(["components=BASE_TYPE_MAX_LENGTH"], flat);
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_ChannelTypesAndDefaultOptions_AreJudgedAtTheirPaths()
    {
        const string Channel = """{"type":8,"custom_id":"c","channel_types":CHANNEL_TYPES}""";
        string ChannelSelect(string types) => Channel.Replace("CHANNEL_TYPES", types, StringComparison.Ordinal);
        string Options(string max, params bool[] defaults) =>
            $$"""{"type":3,"custom_id":"m"{{max}},"options":[{{string.Join(",", defaults.Select((d, i) => $$"""{"label":"L{{i.ToString(CultureInfo.InvariantCulture)}}","value":"v{{i.ToString(CultureInfo.InvariantCulture)}}","default":{{(d ? "true" : "false")}}}"""))}}]}""";

        Assert.Empty(Errors(Array(RowOf(ChannelSelect("[0,2,16]")))));

        // 6, 17, 20 and 21 are inside the ChannelTypes enumeration (observed for a channel's type, UR-004, third run 7.f and 7.g for 6 and 21,
        // fourth run for 17 and 20); 7 is not.
        Assert.Empty(Errors(Array(RowOf(ChannelSelect("[6,17,20,21]")))));
        Assert.Equal(["components.0.components.0.channel_types.1=ENUM_TYPE_COERCE"], Errors(Array(RowOf(ChannelSelect("[0,7]")))));
        Assert.Equal(["components.0.components.0.channel_types.0=NUMBER_TYPE_COERCE"], Errors(Array(RowOf(ChannelSelect("[null]")))));
        Assert.Equal(["components.0.components.0.channel_types=BASE_TYPE_ARRAY_UNIQUE"], Errors(Array(RowOf(ChannelSelect("[4,4]")))));
        Assert.Empty(Errors(Array(RowOf(ChannelSelect("[]")))));

        const string Code = "SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE";
        Assert.Empty(Errors(Array(RowOf(Options(string.Empty, true, false)))));
        Assert.Equal([$"components.0.components.0.options={Code}"], Errors(Array(RowOf(Options(string.Empty, true, true)))));
        Assert.Empty(Errors(Array(RowOf(Options(""","max_values":2""", true, true)))));
        Assert.Equal([$"components.0.components.0.options={Code}"], Errors(Array(RowOf(Options(""","max_values":2""", true, true, true)))));
        Assert.Empty(Errors(Array(RowOf(Options(string.Empty, false, false)))));
    }

    [Theory]
    [Parity("component:validation")]
    [InlineData(null, true, 0)]
    [InlineData(null, false, -1)]
    [InlineData(4, true, 0)]
    [InlineData(4, false, -1)]
    [InlineData(32768, true, 1)]
    [InlineData(32768 | 4, false, 1)]
    public void ModeOf_Flags_ChoosesTheTopLevelRulesOrLeavesThemToTheState(int? flags, bool creating, int expected)
    {
        // -1: an edit without the flag, which the stored message decides (M2-05D).
        ComponentMode? expectedMode = expected < 0 ? null : (ComponentMode)expected;

        Assert.Equal(expectedMode, ComponentValidation.ModeOf(flags, creating));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void AddTopLevelRefusal_RowsAndTypes_AddsTheErrorsOfPhaseOneAtTheSamePaths()
    {
        var sevenItems = Array([
            .. Enumerable.Range(0, 6).Select(i => RowOf(Button($"b{i.ToString(CultureInfo.InvariantCulture)}"))),
            Text(),
        ]);
        using var document = JsonDocument.Parse(sevenItems);
        var refusal = StateComponents.CheckTopLevel(0, document.RootElement);
        var errors = new FormErrors();

        ComponentValidation.AddTopLevelRefusal(errors.Scope("data"), "components", Assert.NotNull(refusal));

        var flat = new List<string>();
        Flatten(errors.Root, string.Empty, flat);
        flat.Sort(StringComparer.Ordinal);
        Assert.Equal(["data.components.6.type=UNION_TYPE_CHOICES", "data.components=BASE_TYPE_MAX_LENGTH"], flat);
    }

    [Fact]
    [Parity("component:validation")]
    public void CheckTopLevel_LegacyAndV2_FollowTheStoredFlag()
    {
        using var document = JsonDocument.Parse(Array(RowOf(Button("a")), Text(), $$"""{"type":17,"components":[{{Text()}}]}"""));
        var components = document.RootElement;

        Assert.Equal(new[] { 1, 2 }, StateComponents.CheckTopLevel(0, components)!.Value.NotAllowedIndexes);
        Assert.False(StateComponents.CheckTopLevel(0, components)!.Value.IsV2);
        Assert.Null(StateComponents.CheckTopLevel(StateComponents.ComponentsV2Flag, components));
        Assert.Null(StateComponents.CheckTopLevel(0, JsonDocument.Parse("[]").RootElement));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadMessageComponents_NoModeAndATypeNoModeAllowsAtTheTopLevel_IsLeftToTheState()
    {
        // A button or an unknown type at the top level: neither mode takes it, so the list of the error depends on the stored message (M2-05D).
        var components = Array(Button("a"), """{"type":99}""", RowOf(Button("b")));

        Assert.Empty(Errors(components, mode: null));
        Assert.Equal(["components.0.type=UNION_TYPE_CHOICES", "components.1.type=UNION_TYPE_CHOICES"], Errors(components));

        using var document = JsonDocument.Parse(components);
        var legacy = Assert.NotNull(StateComponents.CheckTopLevel(0, document.RootElement));
        var v2 = Assert.NotNull(StateComponents.CheckTopLevel(StateComponents.ComponentsV2Flag, document.RootElement));
        Assert.Equal(new[] { 0, 1 }, legacy.NotAllowedIndexes);
        Assert.Equal(new[] { 0, 1 }, v2.NotAllowedIndexes);
        Assert.True(v2.IsV2);

        string Message(ComponentsRefusal refusal)
        {
            var errors = new FormErrors();
            ComponentValidation.AddTopLevelRefusal(errors, "components", refusal);
            return errors.Root.GetOrAddChild("components").GetOrAddChild("0").GetOrAddChild("type").Errors[0].Message;
        }

        Assert.Equal("""Value of field "type" must be one of (1,).""", Message(legacy));
        Assert.Equal("""Value of field "type" must be one of (1, 9, 10, 12, 13, 14, 17).""", Message(v2));
    }
}
