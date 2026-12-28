using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Validation;

/// <summary>
/// The structure check of the components of a modal (<see cref="ComponentValidation.ReadModalComponents"/>, PAR-INT-05A): which rule refuses
/// which shape, at which path under <c>data</c> and with which code. The callback 9 that calls it is covered by <c>Rest/Interactions/ModalComponentValidationTests</c>.
/// </summary>
public sealed partial class ComponentValidationTests
{
    private const string Input = """{"type":4,"custom_id":"t","style":1}""";

    private const string TwoOptions = """[{"label":"A","value":"a"},{"label":"B","value":"b"}]""";

    private static string Labelled(string component) => $$"""{"type":18,"label":"L","component":{{component}}}""";

    private static string InputRow(int count) =>
        RowOf([
            .. Enumerable
                .Range(0, count)
                .Select(i => Input.Replace("\"t\"", $"\"t{i.ToString(CultureInfo.InvariantCulture)}\"", StringComparison.Ordinal)),
        ]);

    private static string Options(int count) =>
        Array([
            .. Enumerable
                .Range(0, count)
                .Select(i =>
                    $$"""{"label":"L{{i.ToString(CultureInfo.InvariantCulture)}}","value":"v{{i.ToString(CultureInfo.InvariantCulture)}}"}"""
                ),
        ]);

    // Reads data.components and flattens the errors to path=CODE (the path without "data."), sorted.
    private static (string[] Errors, FormErrors Collector, JsonValueKind? Returned) ReadModal(string data)
    {
        using var document = JsonDocument.Parse(data);
        var errors = new FormErrors();
        var returned = ComponentValidation.ReadModalComponents(document.RootElement, "components", errors.Scope("data"));
        var flat = new List<string>();
        Flatten(errors.Root, string.Empty, flat);
        flat.Sort(StringComparer.Ordinal);
        return ([.. flat.Select(error => error["data.".Length..])], errors, returned?.ValueKind);
    }

    private static string[] ModalErrors(params string[] components) => ReadModal($$"""{"components":{{Array(components)}}}""").Errors;

    private static string[] InLabel(string component) => ModalErrors(Labelled(component));

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{}""", "components=BASE_TYPE_REQUIRED")]
    [InlineData("""{"components":null}""", "components=BASE_TYPE_REQUIRED")]
    [InlineData("""{"components":"x"}""", "components=BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"components":[]}""", "components=BASE_TYPE_BAD_LENGTH")]
    public void ReadModalComponents_NoUsableArray_ReturnsNullWithItsError(string data, string expected)
    {
        var (errors, _, returned) = ReadModal(data);

        Assert.Equal([expected], errors);
        Assert.Null(returned);
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_FortyComponentsAtMost_AndAnInvalidArrayIsStillReturned()
    {
        var text = Text();
        var forty = ReadModal($$"""{"components":{{Array([.. Enumerable.Repeat(text, 40)])}}}""");
        var fortyOne = ReadModal($$"""{"components":{{Array([.. Enumerable.Repeat(text, 41)])}}}""");
        var invalid = ReadModal("""{"components":[{"type":99}]}""");

        Assert.Empty(forty.Errors);
        Assert.Equal(JsonValueKind.Array, forty.Returned);
        Assert.Equal(["components=BASE_TYPE_BAD_LENGTH"], fortyOne.Errors);
        Assert.Null(fortyOne.Returned);
        Assert.Equal(["components.0.type=UNION_TYPE_CHOICES"], invalid.Errors);
        Assert.Equal(JsonValueKind.Array, invalid.Returned);
    }

    [Fact]
    [Parity("component:validation")]
    public void ReadModalComponents_ReturnedArray_IsTheOneSentNotNormalized()
    {
        const string Components = """[{"type":"18","label":"L","component":{"type":"4","custom_id":"t","style":"1","unknown":1}}]""";
        using var document = JsonDocument.Parse($$"""{"components":{{Components}}}""");
        var errors = new FormErrors();

        var returned = ComponentValidation.ReadModalComponents(document.RootElement, "components", errors.Scope("data"));

        Assert.True(errors.IsEmpty);
        Assert.Equal(Components, Assert.NotNull(returned).GetRawText());
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{"type":2,"style":1,"custom_id":"a"}""", "components.0.type=UNION_TYPE_CHOICES")]
    [InlineData("""{"type":4,"custom_id":"a","style":1}""", "components.0.type=UNION_TYPE_CHOICES")]
    [InlineData("""{"type":3,"custom_id":"a","options":[{"label":"A","value":"a"}]}""", "components.0.type=UNION_TYPE_CHOICES")]
    [InlineData("""{"label":"L"}""", "components.0.type=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":"x"}""", "components.0.type=NUMBER_TYPE_COERCE")]
    [InlineData("5", "components.0=MODEL_TYPE_CONVERT")]
    [InlineData("""{"type":18,"label":"L","component":"x"}""", "components.0.component=MODEL_TYPE_CONVERT")]
    [InlineData("""{"type":18,"label":"L","component":{"type":28,"custom_id":"a"}}""", "components.0.component.type=UNION_TYPE_CHOICES")]
    [InlineData("""{"type":18,"label":"L","component":{"type":10,"content":"x"}}""", "components.0.component.type=UNION_TYPE_CHOICES")]
    [InlineData("""{"type":1,"components":[{"type":2,"style":1,"custom_id":"a"}]}""", "components.0.components.0.type=UNION_TYPE_CHOICES")]
    public void ReadModalComponents_TypeOutOfItsPosition_IsRefused(string component, string expected)
    {
        Assert.Equal([expected], ModalErrors(component));
    }

    [Theory]
    [Parity("component:validation")]
    [InlineData("""{"type":99}""", "components.0.type", "(1, 10, 18)")]
    [InlineData("""{"type":18,"label":"L","component":{"type":2}}""", "components.0.component.type", "(3, 4, 5, 6, 7, 8, 19, 21, 22, 23)")]
    [InlineData("""{"type":1,"components":[{"type":2}]}""", "components.0.components.0.type", "(4,)")]
    public void ReadModalComponents_TypeChoicesMessage_ListsTheTypesOfThePosition(string component, string path, string types)
    {
        var (_, collector, _) = ReadModal($$"""{"components":[{{component}}]}""");
        var node = collector.Root.GetOrAddChild("data");
        foreach (var part in path.Split('.'))
        {
            node = node.GetOrAddChild(part);
        }

        Assert.Equal($"Value of field \"type\" must be one of {types}.", Assert.Single(node.Errors).Message);
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{"type":18,"component":{"type":23,"custom_id":"c"}}""", "components.0.label=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":18,"label":null,"component":{"type":23,"custom_id":"c"}}""", "components.0.label=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":18,"label":"","component":{"type":23,"custom_id":"c"}}""", "components.0.label=BASE_TYPE_BAD_LENGTH")]
    [InlineData(
        """{"type":18,"label":"L","description":"","component":{"type":23,"custom_id":"c"}}""",
        "components.0.description=BASE_TYPE_BAD_LENGTH"
    )]
    [InlineData("""{"type":18,"label":"L"}""", "components.0.component=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":18,"label":"L","component":null}""", "components.0.component=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":10}""", "components.0.content=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":10,"content":""}""", "components.0.content=BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"type":1}""", "components.0.components=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":10,"content":"x","id":-1}""", "components.0.id=NUMBER_TYPE_MIN")]
    public void ReadModalComponents_LayoutAndTextFields_AreJudged(string component, string expected)
    {
        Assert.Equal([expected], ModalErrors(component));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_LabelTexts_AreBoundedAt45And100()
    {
        string Label(int label, int description) =>
            $$$"""{"type":18,"label":"{{{Chars('l', label)}}}","description":"{{{Chars('d', description)}}}","component":{"type":23,"custom_id":"c"}}""";

        Assert.Empty(ModalErrors(Label(45, 100)));
        Assert.Equal(
            ["components.0.description=BASE_TYPE_BAD_LENGTH", "components.0.label=BASE_TYPE_BAD_LENGTH"],
            ModalErrors(Label(46, 101))
        );
        Assert.Empty(ModalErrors("""{"type":18,"label":"L","description":null,"component":{"type":23,"custom_id":"c"}}"""));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(0, "components.0.components=BASE_TYPE_BAD_LENGTH")]
    [InlineData(2, null)]
    [InlineData(5, null)]
    [InlineData(6, "components.0.components=BASE_TYPE_BAD_LENGTH")]
    public void ReadModalComponents_TextInputsOfARow_AreOneToFiveWithoutAWidthRule(int count, string? expected)
    {
        Assert.Equal(expected is null ? [] : [expected], ModalErrors(InputRow(count)));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{"type":4,"style":1}""", "components.0.component.custom_id=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":4,"custom_id":"","style":1}""", "components.0.component.custom_id=BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"type":4,"custom_id":"t"}""", "components.0.component.style=BASE_TYPE_REQUIRED")]
    [InlineData("""{"type":4,"custom_id":"t","style":3}""", "components.0.component.style=ENUM_TYPE_COERCE")]
    [InlineData(
        """{"type":4,"custom_id":"t","style":1,"label":"x"}""",
        "components.0.component.label=TEXT_INPUT_COMPONENT_LABEL_NOT_ALLOWED"
    )]
    [InlineData("""{"type":4,"custom_id":"t","style":1,"min_length":4001}""", "components.0.component.min_length=NUMBER_TYPE_MAX")]
    [InlineData("""{"type":4,"custom_id":"t","style":1,"max_length":0}""", "components.0.component.max_length=NUMBER_TYPE_MIN")]
    [InlineData("""{"type":4,"custom_id":"t","style":1,"required":"x"}""", "components.0.component.required=BOOLEAN_TYPE_CONVERT")]
    public void ReadModalComponents_TextInputInALabel_IsJudged(string input, string expected)
    {
        Assert.Equal([expected], InLabel(input));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_TextInputOfARow_KeepsItsLabelAndItsBounds()
    {
        string WithLabel(string label) =>
            RowOf($$"""{"type":4,"custom_id":"t","style":2,"label":{{label}},"min_length":10,"max_length":5}""");
        string Longest(int value, int placeholder) =>
            Labelled(
                $$"""{"type":4,"custom_id":"t","style":2,"value":"{{Chars('v', value)}}","placeholder":"{{Chars('p', placeholder)}}"}"""
            );

        // min_length greater than max_length is accepted.
        Assert.Empty(ModalErrors(WithLabel("\"Name\"")));
        Assert.Empty(ModalErrors(WithLabel("null")));
        Assert.Equal(["components.0.components.0.label=BASE_TYPE_BAD_LENGTH"], ModalErrors(WithLabel($"\"{Chars('l', 46)}\"")));
        Assert.Empty(ModalErrors(Longest(4000, 100)));
        Assert.Equal(
            ["components.0.component.placeholder=BASE_TYPE_MAX_LENGTH", "components.0.component.value=BASE_TYPE_MAX_LENGTH"],
            ModalErrors(Longest(4001, 101))
        );
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_CustomIdsAndIds_AreUniqueInTheModalExceptIdZero()
    {
        var duplicatedCustomIds = ModalErrors(Labelled(Input), InputRow(1).Replace("t0", "t", StringComparison.Ordinal));
        var duplicatedIds = ModalErrors(
            """{"type":10,"id":7,"content":"a"}""",
            """{"type":18,"id":7,"label":"L","component":{"type":23,"custom_id":"c"}}"""
        );
        var zeros = ModalErrors("""{"type":10,"id":0,"content":"a"}""", """{"type":10,"id":0,"content":"b"}""");

        Assert.Equal(["components.1.components.0.custom_id=COMPONENT_CUSTOM_ID_DUPLICATED"], duplicatedCustomIds);
        Assert.Equal(["components.1.id=COMPONENT_ID_DUPLICATED"], duplicatedIds);
        Assert.Empty(zeros);
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_TextDisplays_TotalAtMost4000Characters()
    {
        Assert.Empty(ModalErrors(Text(Chars('a', 3000)), Text(Chars('b', 1000))));
        Assert.Equal(["components=BASE_TYPE_MAX_LENGTH"], ModalErrors(Text(Chars('a', 3000)), Text(Chars('b', 1001))));

        // A text refused for its own length is not counted again in the total.
        Assert.Equal(["components.0.content=BASE_TYPE_BAD_LENGTH"], ModalErrors(Text(Chars('a', 4001))));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void ReadModalComponents_Menu_TakesNoDisabledAndItsBounds(int type)
    {
        string Menu(string extra) =>
            $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m","options":[{"label":"A","value":"a"}]{{extra}}}""";

        Assert.Empty(InLabel(Menu(""","disabled":false,"required":true,"min_values":1""")));
        Assert.Empty(InLabel(Menu(""","disabled":null""")));
        Assert.Equal(["components.0.component.disabled=SELECT_COMPONENT_DISABLED_NOT_ALLOWED"], InLabel(Menu(""","disabled":true""")));
        Assert.Equal(["components.0.component.placeholder=BASE_TYPE_MAX_LENGTH"], InLabel(Menu($",\"placeholder\":\"{Chars('p', 151)}\"")));
        Assert.Equal(["components.0.component.max_values=NUMBER_TYPE_MAX"], InLabel(Menu(""","max_values":26""")));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(19)]
    [InlineData(22)]
    public void ReadModalComponents_MinValuesZero_NeedsRequiredFalse(int type)
    {
        const string Code = "components.0.component.min_values=NUMBER_TYPE_MIN";
        string Component(string required) =>
            $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m","options":[{"label":"A","value":"a"}],"min_values":0{{required}}}""";

        Assert.Equal([Code], InLabel(Component(string.Empty)));
        Assert.Equal([Code], InLabel(Component(""","required":null""")));
        Assert.Equal([Code], InLabel(Component(""","required":true""")));
        Assert.Empty(InLabel(Component(""","required":false""")));
        Assert.Equal(["components.0.component.required=BOOLEAN_TYPE_CONVERT"], InLabel(Component(""","required":"x" """)));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_StringSelect_KeepsTheRulesOfAMessage()
    {
        string Menu(string options, string extra = "") => $$"""{"type":3,"custom_id":"m","options":{{options}}{{extra}}}""";

        Assert.Equal(["components.0.component.options=BASE_TYPE_BAD_LENGTH"], InLabel(Menu("[]")));
        Assert.Empty(InLabel(Menu(Options(25))));
        Assert.Equal(["components.0.component.options=BASE_TYPE_BAD_LENGTH"], InLabel(Menu(Options(26))));
        Assert.Equal(
            ["components.0.component.max_values=SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS"],
            InLabel(Menu(TwoOptions, ""","max_values":3"""))
        );
        Assert.Equal(
            ["components.0.component.min_values=SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES"],
            InLabel(Menu(TwoOptions, ""","min_values":2,"max_values":1"""))
        );
        Assert.Equal(
            ["components.0.component.options=SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE"],
            InLabel(Menu("""[{"label":"A","value":"a","default":true},{"label":"B","value":"b","default":true}]"""))
        );
        Assert.Equal(
            ["components.0.component.options.0.emoji.name=BASE_TYPE_REQUIRED"],
            InLabel(Menu("""[{"label":"A","value":"a","emoji":{}}]"""))
        );
        Assert.Equal(
            ["components.0.component.options.1.value=SELECT_COMPONENT_OPTION_VALUE_DUPLICATED"],
            InLabel(Menu("""[{"label":"A","value":"a"},{"label":"B","value":"a"}]"""))
        );
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(21, 1, false)]
    [InlineData(21, 2, true)]
    [InlineData(21, 10, true)]
    [InlineData(21, 11, false)]
    [InlineData(22, 0, false)]
    [InlineData(22, 1, true)]
    [InlineData(22, 10, true)]
    [InlineData(22, 11, false)]
    public void ReadModalComponents_GroupOptions_AreCounted(int type, int count, bool accepted)
    {
        var group = $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"g","options":{{Options(count)}}}""";

        Assert.Equal(accepted ? [] : ["components.0.component.options=BASE_TYPE_BAD_LENGTH"], InLabel(group));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(21)]
    [InlineData(22)]
    public void ReadModalComponents_GroupOption_IsJudgedWithoutItsEmoji(int type)
    {
        string Group(string second) =>
            $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"g","options":[{"label":"A","value":"a"},{{second}}]}""";

        Assert.Equal(["components.0.component.options.1.label=BASE_TYPE_REQUIRED"], InLabel(Group("""{"value":"b"}""")));
        Assert.Equal(
            ["components.0.component.options.1.value=SELECT_COMPONENT_OPTION_VALUE_DUPLICATED"],
            InLabel(Group("""{"label":"B","value":"a"}"""))
        );
        Assert.Equal(
            ["components.0.component.options.1.description=BASE_TYPE_MAX_LENGTH"],
            InLabel(Group($$"""{"label":"B","value":"b","description":"{{Chars('d', 101)}}"}"""))
        );
        Assert.Equal(
            ["components.0.component.options.1.default=BOOLEAN_TYPE_CONVERT"],
            InLabel(Group("""{"label":"B","value":"b","default":"x"}"""))
        );

        // A group has no emoji: the field is unknown, so ignored.
        Assert.Empty(InLabel(Group("""{"label":"B","value":"b","emoji":{}}""")));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_ContradictionsNoSourceRefuses_AreAccepted()
    {
        const string Defaults = """[{"label":"A","value":"a","default":true},{"label":"B","value":"b","default":true}]""";

        Assert.Empty(InLabel($$"""{"type":21,"custom_id":"r","options":{{Defaults}}}"""));
        Assert.Empty(InLabel($$"""{"type":22,"custom_id":"g","min_values":5,"max_values":1,"options":{{Defaults}}}"""));
        Assert.Empty(InLabel($$"""{"type":22,"custom_id":"g","max_values":10,"options":{{Defaults}}}"""));
        Assert.Empty(InLabel("""{"type":19,"custom_id":"f","min_values":5,"max_values":1}"""));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(""","min_values":11""", "components.0.component.min_values=NUMBER_TYPE_MAX")]
    [InlineData(""","max_values":0""", "components.0.component.max_values=NUMBER_TYPE_MIN")]
    [InlineData(""","max_values":11""", "components.0.component.max_values=NUMBER_TYPE_MAX")]
    [InlineData(""","file_types":"image" """, "components.0.component.file_types=BASE_TYPE_BAD_TYPE")]
    [InlineData(""","file_types":[5]""", "components.0.component.file_types.0=BASE_TYPE_BAD_TYPE")]
    [InlineData(""","file_types":[""]""", "components.0.component.file_types.0=BASE_TYPE_BAD_LENGTH")]
    [InlineData(""","file_types":[".abcdefghijklmnop"]""", "components.0.component.file_types.0=BASE_TYPE_BAD_LENGTH")]
    [InlineData(""","file_types":["image","pdf"]""", "components.0.component.file_types.1=FILE_TYPE_INVALID")]
    [InlineData(""","file_types":["."]""", "components.0.component.file_types.0=FILE_TYPE_INVALID")]
    [InlineData(""","file_types":["Image"]""", "components.0.component.file_types.0=FILE_TYPE_INVALID")]
    [InlineData(""","file_types":[".pdf",".PDF"]""", "components.0.component.file_types=BASE_TYPE_ARRAY_UNIQUE")]
    public void ReadModalComponents_FileUpload_IsJudged(string extra, string expected)
    {
        Assert.Equal([expected], InLabel($$"""{"type":19,"custom_id":"f"{{extra}}}"""));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_FileTypes_TakeTenGroupsOrExtensions()
    {
        string Upload(params string[] types) =>
            $$"""{"type":19,"custom_id":"f","file_types":[{{string.Join(",", types.Select(type => $"\"{type}\""))}}]}""";
        var ten = Enumerable.Range(0, 10).Select(i => $".e{i.ToString(CultureInfo.InvariantCulture)}").ToArray();

        Assert.Empty(InLabel(Upload("image", "video", "audio", ".PDF", ".abcdefghijklmno")));
        Assert.Empty(InLabel(Upload(ten)));
        Assert.Equal(["components.0.component.file_types=BASE_TYPE_MAX_LENGTH"], InLabel(Upload([.. ten, ".more"])));
    }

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
    [InlineData(
        5,
        """[{"id":"1","type":"user"},{"id":"2","type":"user"}]""",
        "default_values=SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE"
    )]
    public void ReadModalComponents_DefaultValues_AreJudged(int type, string defaults, string expected)
    {
        var menu = $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m","default_values":{{defaults}}}""";

        Assert.Equal([$"components.0.component.{expected}"], InLabel(menu));
    }

    [Theory]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void ReadModalComponents_MinValuesAboveTheDefaultMaxValues_IsRefused(int type)
    {
        var options = type == 3 ? ""","options":[{"label":"A","value":"a"},{"label":"B","value":"b"},{"label":"C","value":"c"}]""" : "";
        var menu = $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m"{{options}}""";
        string[] expected = ["components.0.component.min_values=SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES"];

        Assert.Equal(expected, InLabel(menu + ""","min_values":3}"""));
        Assert.Equal(expected, InLabel(menu + ""","min_values":2,"max_values":null}"""));
        Assert.Empty(InLabel(menu + ""","min_values":1}"""));
        Assert.Empty(InLabel(menu + ""","min_values":3,"max_values":3}"""));
    }

    [Theory]
    [Parity("component:validation")]
    [InlineData("""{"id":"1"}""")]
    [InlineData("""{"id":"1","name":null}""")]
    public void ReadModalComponents_OptionEmojiNamedByItsId_IsAccepted(string emoji)
    {
        var menu = $$"""{"type":3,"custom_id":"m","options":[{"label":"A","value":"a","emoji":{{emoji}}}]}""";

        Assert.Empty(InLabel(menu));
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_OptionEmojiWithNeitherIdNorName_IsRefused()
    {
        var menu = """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a","emoji":{}}]}""";

        Assert.Equal(["components.0.component.options.0.emoji.name=BASE_TYPE_REQUIRED"], InLabel(menu));
    }

    [Theory]
    [Parity("component:validation")]
    [InlineData(5, "('user',)")]
    [InlineData(6, "('role',)")]
    [InlineData(7, "('user', 'role')")]
    [InlineData(8, "('channel',)")]
    public void ReadModalComponents_DefaultValueTypeMessage_ListsTheTypesOfTheMenu(int type, string types)
    {
        var menu =
            $$"""{"type":{{type.ToString(CultureInfo.InvariantCulture)}},"custom_id":"m","default_values":[{"id":"1","type":"x"}]}""";

        var (_, collector, _) = ReadModal($$"""{"components":[{{Labelled(menu)}}]}""");

        var node = collector.Root;
        foreach (var part in "data.components.0.component.default_values.0.type".Split('.'))
        {
            node = node.GetOrAddChild(part);
        }

        Assert.Equal($"Value must be one of {types}.", Assert.Single(node.Errors).Message);
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_ChannelTypes_AreJudgedAsInAMessage()
    {
        Assert.Equal(
            ["components.0.component.channel_types.0=ENUM_TYPE_COERCE"],
            InLabel("""{"type":8,"custom_id":"c","channel_types":[7]}""")
        );
    }

    [Fact]
    [Parity("component:validation")]
    [Parity("50035")]
    public void ReadModalComponents_ConversionError_CutsTheConstraints()
    {
        // UR-074: the label allowed nowhere and the bound are left out as soon as a value is not of the type.
        var errors = ModalErrors(
            Labelled("""{"type":4,"custom_id":"t","style":1,"label":"x","max_length":0}"""),
            """{"type":10,"content":5}"""
        );

        Assert.Equal(["components.1.content=BASE_TYPE_BAD_TYPE"], errors);
    }

    [Fact]
    [Parity("component:validation")]
    public async Task ReadModalComponents_EveryComponentNetCordWritesInALabel_IsAccepted()
    {
        IModalComponentProperties[] components =
        [
            new TextDisplayProperties("Tell us"),
            new LabelProperties("Text", new TextInputProperties("text", TextInputStyle.Short)),
            new LabelProperties(
                "Full text",
                new TextInputProperties("full-text", TextInputStyle.Paragraph)
                {
                    Id = 100,
                    MinLength = 0,
                    MaxLength = 4000,
                    Required = false,
                    Value = "v",
                    Placeholder = "p",
                }
            )
            {
                Description = "About",
            },
            new LabelProperties("String", new StringMenuProperties("string", [new("A", "a")])),
            new LabelProperties(
                "Full string",
                new StringMenuProperties(
                    "full-string",
                    [
                        new("A", "a")
                        {
                            Default = true,
                            Description = "d",
                            Emoji = EmojiProperties.Standard("👍"),
                        },
                    ]
                )
                {
                    Placeholder = "p",
                    MinValues = 0,
                    MaxValues = 1,
                    Required = false,
                }
            ),
            new LabelProperties("User", new UserMenuProperties("user")),
            new LabelProperties("Default user", new UserMenuProperties("default-user") { DefaultValues = [1] }),
            new LabelProperties("Role", new RoleMenuProperties("role")),
            new LabelProperties("Default role", new RoleMenuProperties("default-role") { DefaultValues = [2] }),
            new LabelProperties("Mentionable", new MentionableMenuProperties("mentionable")),
            new LabelProperties(
                "Default mentionable",
                new MentionableMenuProperties("default-mentionable")
                {
                    MaxValues = 2,
                    DefaultValues =
                    [
                        new MentionableValueProperties(1, MentionableValueType.User),
                        new MentionableValueProperties(2, MentionableValueType.Role),
                    ],
                }
            ),
            new LabelProperties("Channel", new ChannelMenuProperties("channel")),
            new LabelProperties(
                "Default channel",
                new ChannelMenuProperties("default-channel") { DefaultValues = [3], ChannelTypes = [ChannelType.TextGuildChannel] }
            ),
            new LabelProperties("File", new FileUploadProperties("file")),
            new LabelProperties(
                "Full file",
                new FileUploadProperties("full-file")
                {
                    MinValues = 0,
                    MaxValues = 10,
                    Required = false,
                    FileTypes = ["image", ".pdf"],
                }
            ),
            new LabelProperties("Radio", new RadioGroupProperties("radio", [new("A", "a"), new("B", "b")])),
            new LabelProperties(
                "Full radio",
                new RadioGroupProperties("full-radio", [new("A", "a") { Default = true, Description = "d" }, new("B", "b")])
                {
                    Required = false,
                }
            ),
            new LabelProperties("Group", new CheckboxGroupProperties("group", [new("A", "a")])),
            new LabelProperties(
                "Full group",
                new CheckboxGroupProperties("full-group", [new("A", "a") { Default = true, Description = "d" }])
                {
                    MinValues = 1,
                    MaxValues = 1,
                    Required = false,
                }
            ),
            new LabelProperties("Checkbox", new CheckboxProperties("checkbox")),
            new LabelProperties("Checked", new CheckboxProperties("checked") { Default = true }),
        ];
        using var content = InteractionCallback.Modal(new ModalProperties("form", "Form", components)).Serialize();
        var body = await content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(body);
        var errors = new FormErrors();

        var returned = ComponentValidation.ReadModalComponents(
            document.RootElement.GetProperty("data"),
            "components",
            errors.Scope("data")
        );

        Assert.Empty(errors.Flatten());
        Assert.Equal(components.Length, Assert.NotNull(returned).GetArrayLength());

        // The shapes the reader has to take: NetCord writes a null description, and the id of a default value as a number.
        Assert.Contains("\"description\":null", body, StringComparison.Ordinal);
        Assert.Contains("\"id\":1,\"type\":\"user\"", body, StringComparison.Ordinal);
    }
}
