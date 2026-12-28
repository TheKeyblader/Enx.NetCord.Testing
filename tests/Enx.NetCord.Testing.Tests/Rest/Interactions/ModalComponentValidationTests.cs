using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The structure of the components of a modal, judged by the callback 9 (PAR-INT-05B): each refusal through the route, on the direct path and by a
/// Gateway dispatch, and everything NetCord writes in a modal accepted, shown and submitted. The rules come from the specification and
/// <c>components/reference.mdx</c>; the codes, paths and messages are hypotheses (UR-098, UR-195). The reader itself is covered by
/// <c>Rest/Validation/ComponentValidationTests.Modals</c>.
/// </summary>
public sealed class ModalComponentValidationTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private const string Options = """[{"label":"A","value":"a"},{"label":"B","value":"b"}]""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Chars(int count) => new('x', count);

    private static string InLabel(string component) => $$"""{"type":18,"label":"L","component":{{component}}}""";

    private static string Input(string fields) => InLabel($$"""{"type":4,"custom_id":"t",{{fields}}}""");

    private static string Row(int inputs) =>
        $$"""{"type":1,"components":[{{string.Join(
            ",",
            Enumerable.Range(0, inputs).Select(i => $$"""{"type":4,"custom_id":"t{{i.ToString(CultureInfo.InvariantCulture)}}","style":1,"label":"T"}""")
        )}}]}""";

    private static string ManyOptions(int count) =>
        "["
        + string.Join(
            ",",
            Enumerable.Range(0, count).Select(i => $$"""{"label":"L","value":"{{i.ToString(CultureInfo.InvariantCulture)}}"}""")
        )
        + "]";

    private static string Modal(string components) => ModalData($$""","components":[{{components}}]""");

    // A modal whose data ends with the fields, each after a comma.
    private static string ModalData(string fields) => $$$"""{"type":9,"data":{"custom_id":"form","title":"Form"{{{fields}}}}}""";

    /// <summary>The components of a modal with one fault, and the only error it gets: its path under <c>data.components</c>, code and message.</summary>
    public static TheoryData<string, string> Refusals =>
        new()
        {
            // Labels, texts and rows.
            { """{"type":18,"component":{"type":23,"custom_id":"c"}}""", "0.label BASE_TYPE_REQUIRED This field is required" },
            {
                $$$"""{"type":18,"label":"{{{Chars(46)}}}","component":{"type":23,"custom_id":"c"}}""",
                "0.label BASE_TYPE_BAD_LENGTH Must be between 1 and 45 in length."
            },
            {
                $$$"""{"type":18,"label":"L","description":"{{{Chars(101)}}}","component":{"type":23,"custom_id":"c"}}""",
                "0.description BASE_TYPE_BAD_LENGTH Must be between 1 and 100 in length."
            },
            { """{"type":18,"label":"L"}""", "0.component BASE_TYPE_REQUIRED This field is required" },
            { """{"type":10}""", "0.content BASE_TYPE_REQUIRED This field is required" },
            { $$"""{"type":10,"content":"{{Chars(4001)}}"}""", "0.content BASE_TYPE_BAD_LENGTH Must be between 1 and 4000 in length." },
            {
                $$"""{"type":10,"content":"{{Chars(4000)}}"},{"type":10,"content":"x"}""",
                " BASE_TYPE_MAX_LENGTH Must be 4000 or fewer in length."
            },
            { Row(0), "0.components BASE_TYPE_BAD_LENGTH Must be between 1 and 5 in length." },
            { Row(6), "0.components BASE_TYPE_BAD_LENGTH Must be between 1 and 5 in length." },
            { """{"type":10,"id":-1,"content":"x"}""", "0.id NUMBER_TYPE_MIN int value should be greater than or equal to 0." },
            {
                """{"type":10,"id":7,"content":"a"},{"type":10,"id":7,"content":"b"}""",
                "1.id COMPONENT_ID_DUPLICATED Component id cannot be duplicated"
            },
            // Custom IDs and text inputs.
            { InLabel("""{"type":23}"""), "0.component.custom_id BASE_TYPE_REQUIRED This field is required" },
            {
                InLabel($$"""{"type":23,"custom_id":"{{Chars(101)}}"}"""),
                "0.component.custom_id BASE_TYPE_BAD_LENGTH Must be between 1 and 100 in length."
            },
            {
                InLabel("""{"type":23,"custom_id":"c"}""") + "," + InLabel("""{"type":4,"custom_id":"c","style":1}"""),
                "1.component.custom_id COMPONENT_CUSTOM_ID_DUPLICATED Component custom id cannot be duplicated"
            },
            { InLabel("""{"type":4,"custom_id":"t"}"""), "0.component.style BASE_TYPE_REQUIRED This field is required" },
            { Input("\"style\":3"), "0.component.style ENUM_TYPE_COERCE Value \"3\" is not a valid enum value." },
            {
                Input("\"style\":1,\"label\":\"Name\""),
                "0.component.label TEXT_INPUT_COMPONENT_LABEL_NOT_ALLOWED This field is not allowed for a text input inside a label"
            },
            {
                Input($"\"style\":1,\"value\":\"{Chars(4001)}\""),
                "0.component.value BASE_TYPE_MAX_LENGTH Must be 4000 or fewer in length."
            },
            {
                Input($"\"style\":1,\"placeholder\":\"{Chars(101)}\""),
                "0.component.placeholder BASE_TYPE_MAX_LENGTH Must be 100 or fewer in length."
            },
            {
                Input("\"style\":1,\"min_length\":4001"),
                "0.component.min_length NUMBER_TYPE_MAX int value should be less than or equal to 4000."
            },
            {
                Input("\"style\":1,\"max_length\":0"),
                "0.component.max_length NUMBER_TYPE_MIN int value should be greater than or equal to 1."
            },
            { Input("\"style\":1,\"required\":\"x\""), "0.component.required BOOLEAN_TYPE_CONVERT Must be either true or false." },
            // Menus.
            {
                InLabel("""{"type":5,"custom_id":"m","disabled":true}"""),
                "0.component.disabled SELECT_COMPONENT_DISABLED_NOT_ALLOWED A component in a modal cannot be disabled"
            },
            {
                InLabel("""{"type":5,"custom_id":"m","min_values":0}"""),
                "0.component.min_values NUMBER_TYPE_MIN int value should be greater than or equal to 1."
            },
            {
                InLabel("""{"type":5,"custom_id":"m","min_values":3}"""),
                "0.component.min_values SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES min_values cannot be greater than max_values"
            },
            { InLabel("""{"type":3,"custom_id":"m"}"""), "0.component.options BASE_TYPE_REQUIRED This field is required" },
            {
                InLabel($$"""{"type":3,"custom_id":"m","options":{{Options}},"max_values":3}"""),
                "0.component.max_values SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS max_values cannot be greater than the number of options"
            },
            {
                InLabel(
                    """{"type":3,"custom_id":"m","options":[{"label":"A","value":"a","default":true},{"label":"B","value":"b","default":true}]}"""
                ),
                "0.component.options SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE Number of default options cannot be greater than max_values"
            },
            {
                InLabel("""{"type":3,"custom_id":"m","options":[{"label":"A","value":"a","emoji":{}}]}"""),
                "0.component.options.0.emoji.name BASE_TYPE_REQUIRED This field is required"
            },
            {
                InLabel("""{"type":5,"custom_id":"m","default_values":[{"id":"1","type":"role"}]}"""),
                "0.component.default_values.0.type BASE_TYPE_CHOICES Value must be one of ('user',)."
            },
            {
                InLabel("""{"type":6,"custom_id":"m","default_values":[{"id":"1","type":"role"},{"id":"2","type":"role"}]}"""),
                "0.component.default_values SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE "
                    + "Number of default values must be in the range defined by min_values and max_values"
            },
            {
                InLabel("""{"type":8,"custom_id":"m","channel_types":[7]}"""),
                "0.component.channel_types.0 ENUM_TYPE_COERCE Value \"7\" is not a valid enum value."
            },
            {
                InLabel($$"""{"type":5,"custom_id":"m","placeholder":"{{Chars(151)}}"}"""),
                "0.component.placeholder BASE_TYPE_MAX_LENGTH Must be 150 or fewer in length."
            },
            {
                InLabel("""{"type":5,"custom_id":"m","max_values":26}"""),
                "0.component.max_values NUMBER_TYPE_MAX int value should be less than or equal to 25."
            },
            {
                InLabel($$"""{"type":3,"custom_id":"m","options":{{ManyOptions(26)}}}"""),
                "0.component.options BASE_TYPE_BAD_LENGTH Must be between 1 and 25 in length."
            },
            {
                InLabel("""{"type":3,"custom_id":"m","options":[{"label":"A","value":"a"},{"label":"B","value":"a"}]}"""),
                "0.component.options.1.value SELECT_COMPONENT_OPTION_VALUE_DUPLICATED Select option values must be unique"
            },
            {
                InLabel("""{"type":7,"custom_id":"m","default_values":["x"]}"""),
                "0.component.default_values.0 MODEL_TYPE_CONVERT Only dictionaries may be used in a ModelType"
            },
            {
                InLabel("""{"type":7,"custom_id":"m","default_values":[{"type":"user"}]}"""),
                "0.component.default_values.0.id BASE_TYPE_REQUIRED This field is required"
            },
            {
                InLabel("""{"type":8,"custom_id":"m","channel_types":[0,0]}"""),
                "0.component.channel_types BASE_TYPE_ARRAY_UNIQUE Array values must be unique."
            },
            // File uploads.
            {
                InLabel("""{"type":19,"custom_id":"f","min_values":11}"""),
                "0.component.min_values NUMBER_TYPE_MAX int value should be less than or equal to 10."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","file_types":[5]}"""),
                "0.component.file_types.0 BASE_TYPE_BAD_TYPE Value must be of type string."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","file_types":[".abcdefghijklmnop"]}"""),
                "0.component.file_types.0 BASE_TYPE_BAD_LENGTH Must be between 1 and 16 in length."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","file_types":[".a",".b",".c",".d",".e",".f",".g",".h",".i",".j",".k"]}"""),
                "0.component.file_types BASE_TYPE_MAX_LENGTH Must be 10 or fewer in length."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","min_values":0}"""),
                "0.component.min_values NUMBER_TYPE_MIN int value should be greater than or equal to 1."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","max_values":11}"""),
                "0.component.max_values NUMBER_TYPE_MAX int value should be less than or equal to 10."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","file_types":["pdf"]}"""),
                "0.component.file_types.0 FILE_TYPE_INVALID Value must be one of ('image', 'video', 'audio') or a dot-prefixed extension."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","file_types":["Image"]}"""),
                "0.component.file_types.0 FILE_TYPE_INVALID Value must be one of ('image', 'video', 'audio') or a dot-prefixed extension."
            },
            {
                InLabel("""{"type":19,"custom_id":"f","file_types":[".pdf",".PDF"]}"""),
                "0.component.file_types BASE_TYPE_ARRAY_UNIQUE Array values must be unique."
            },
            // Groups and checkboxes.
            { InLabel("""{"type":21,"custom_id":"r"}"""), "0.component.options BASE_TYPE_REQUIRED This field is required" },
            {
                InLabel("""{"type":22,"custom_id":"g","options":[{"value":"a"}]}"""),
                "0.component.options.0.label BASE_TYPE_REQUIRED This field is required"
            },
            {
                InLabel($$"""{"type":22,"custom_id":"g","options":[{"label":"A","value":"a","description":"{{Chars(101)}}"}]}"""),
                "0.component.options.0.description BASE_TYPE_MAX_LENGTH Must be 100 or fewer in length."
            },
            {
                InLabel($$"""{"type":22,"custom_id":"g","options":{{Options}},"max_values":11}"""),
                "0.component.max_values NUMBER_TYPE_MAX int value should be less than or equal to 10."
            },
            {
                InLabel("""{"type":21,"custom_id":"r","options":[{"label":"A","value":"a"}]}"""),
                "0.component.options BASE_TYPE_BAD_LENGTH Must be between 2 and 10 in length."
            },
            {
                InLabel($$"""{"type":22,"custom_id":"g","options":{{ManyOptions(11)}}}"""),
                "0.component.options BASE_TYPE_BAD_LENGTH Must be between 1 and 10 in length."
            },
            {
                InLabel($$"""{"type":22,"custom_id":"g","options":{{Options}},"min_values":0}"""),
                "0.component.min_values NUMBER_TYPE_MIN int value should be greater than or equal to 1."
            },
            {
                InLabel("""{"type":21,"custom_id":"r","options":[{"label":"A","value":"a"},{"label":"B","value":"a"}]}"""),
                "0.component.options.1.value SELECT_COMPONENT_OPTION_VALUE_DUPLICATED Select option values must be unique"
            },
            {
                InLabel("""{"type":23,"custom_id":"c","default":"x"}"""),
                "0.component.default BOOLEAN_TYPE_CONVERT Must be either true or false."
            },
        };

    /// <summary>What the bot sees of a refused modal, read inside its handler, then the final result of the interaction.</summary>
    private sealed record Refusal(RestException Exception, InteractionResult AfterRefusal, bool FactPublished, InteractionResult Final);

    private static async Task SendRawAsync(RestClient rest, Interaction interaction, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        await rest.SendRequestAsync(
            HttpMethod.Post,
            content,
            $"/interactions/{interaction.Id}/{interaction.Token}/callback",
            cancellationToken: Ct
        );
    }

    // Runs a handler on a slash command: called directly, or by a connected client that receives INTERACTION_CREATE.
    private static async Task<InteractionResult> RunAsync(
        FakeDiscord discord,
        bool dispatch,
        Func<Interaction, RestClient, Task> handler,
        SeededGuild? where = null,
        InteractionTransport transport = InteractionTransport.Gateway
    )
    {
        var guild = where ?? discord.Seed.Guild("Test");
        var request = discord.Interactions.SlashCommand("form", guild.Member("alice"), guild.TextChannel("general").Id);
        if (!dispatch)
        {
            using var rest = discord.CreateRestClient();
            return await request.ExecuteAsync(i => handler(i, rest), new InteractionExecutionOptions { Transport = transport }, Ct);
        }

        using var client = discord.CreateGatewayClient();
        client.InteractionCreate += async i => await handler(i, client.Rest);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var dispatched = await request.DispatchAsync(Ct);
        return await discord.Interactions.WaitForAsync(dispatched.InteractionId, r => r.Callback is not null, Ct);
    }

    // Sends a modal that is refused, then a message: the interaction must still be waiting for its response.
    private static async Task<Refusal> RefuseAsync(FakeDiscord discord, bool dispatch, string body)
    {
        RestException? exception = null;
        InteractionResult? afterRefusal = null;
        var published = false;
        var final = await RunAsync(discord, dispatch, async (i, rest) =>
        {
            var before = discord.State.TakeProjection().LastChangeNumber;
            exception = await Assert.ThrowsAsync<RestException>(() => SendRawAsync(rest, i, body));
            published = discord.State.TakeProjection().LastChangeNumber != before;
            afterRefusal = discord.Interactions.GetResult(i.Id);
            await i.SendResponseAsync(InteractionCallback.Message("fixed"), cancellationToken: Ct);
        });
        return new Refusal(exception!, afterRefusal!, published, final);
    }

    // The errors of the refused callback, as "path CODE message", with the paths relative to data.components.
    private static List<string> Errors(InteractionResult result)
    {
        var body = result.Requests.First(request => request.StatusCode == HttpStatusCode.BadRequest).ResponseBody!.Value;
        var errors = new List<string>();
        Collect(body.GetProperty("errors"), string.Empty);
        return errors;

        void Collect(JsonElement node, string path)
        {
            foreach (var property in node.EnumerateObject())
            {
                if (property.NameEquals("_errors"))
                {
                    errors.AddRange(
                        property.Value.EnumerateArray().Select(e => $"{path} {e.GetProperty("code")} {e.GetProperty("message")}")
                    );
                }
                else
                {
                    Collect(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}");
                }
            }
        }
    }

    private static string UnderComponents(string expected) =>
        expected[0] == ' ' ? "data.components" + expected : "data.components." + expected;

    private static void AssertRefused(Refusal refusal)
    {
        Assert.Equal(HttpStatusCode.BadRequest, refusal.Exception.StatusCode);
        Assert.Equal(50035, refusal.Exception.Error!.Code);

        // Nothing is written: no fact, no response, no modal, and the interaction takes the next response.
        Assert.False(refusal.FactPublished);
        Assert.Null(refusal.AfterRefusal.Callback);
        Assert.Null(refusal.AfterRefusal.Modal);
        Assert.Equal("fixed", refusal.Final.Response!.Content);
        Assert.Null(refusal.Final.Modal);
        foreach (var result in new[] { refusal.AfterRefusal, refusal.Final })
        {
            var rejected = Assert.Single(result.RejectedCallbacks);
            Assert.Equal(InteractionCallbackType.Modal, rejected.Type);
            Assert.Equal((HttpStatusCode.BadRequest, 50035), (rejected.StatusCode, rejected.ErrorCode));
            Assert.Equal(InteractionCallbackEntry.Rest, rejected.Entry);
        }
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:validation")]
    [Parity("component:4")]
    [Parity("component:10")]
    [Parity("component:18")]
    [Parity("component:19")]
    [Parity("component:21")]
    [Parity("component:22")]
    [Parity("component:23")]
    [Parity("component:1")]
    [Parity("50035")]
    [MemberData(nameof(Refusals))]
    public async Task SendRequest_InvalidModalOnTheDirectPath_IsRefusedAndTheInteractionStaysUnanswered(string components, string expected)
    {
        await using var discord = FakeDiscord.Create();

        var refusal = await RefuseAsync(discord, dispatch: false, Modal(components));

        AssertRefused(refusal);
        Assert.Equal([UnderComponents(expected)], Errors(refusal.Final));
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:validation")]
    [Parity("harness:gateway-dispatch")]
    [Parity("component:1")]
    [Parity("50035")]
    [MemberData(nameof(Refusals))]
    public async Task SendRequest_InvalidModalFromAGatewayDispatch_IsRefusedAndTheInteractionStaysUnanswered(
        string components,
        string expected
    )
    {
        await using var discord = FakeDiscord.Create();

        var refusal = await RefuseAsync(discord, dispatch: true, Modal(components));

        AssertRefused(refusal);
        Assert.Equal([UnderComponents(expected)], Errors(refusal.Final));
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("50035")]
    [InlineData(null, "BASE_TYPE_REQUIRED This field is required")]
    [InlineData("null", "BASE_TYPE_REQUIRED This field is required")]
    [InlineData("\"x\"", "BASE_TYPE_BAD_TYPE Value must be of type array.")]
    [InlineData("[]", "BASE_TYPE_BAD_LENGTH Must be between 1 and 40 in length.")]
    [InlineData("41", "BASE_TYPE_BAD_LENGTH Must be between 1 and 40 in length.")]
    public async Task SendRequest_ModalWithoutAUsableListOfComponents_IsRefusedAtComponents(string? components, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var list = components == "41" ? $"[{string.Join(",", Enumerable.Repeat("""{"type":10,"content":"x"}""", 41))}]" : components;
        var property = list is null ? string.Empty : $",\"components\":{list}";

        var refusal = await RefuseAsync(discord, dispatch: false, ModalData(property));

        AssertRefused(refusal);
        Assert.Equal([$"data.components {expected}"], Errors(refusal.Final));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_FaultsOfTheModalAndOfItsComponents_AreInOneAnswer()
    {
        await using var discord = FakeDiscord.Create();
        var body =
            $$$"""{"type":9,"data":{"title":"{{{Chars(46)}}}","components":[{"type":18,"component":{"type":4,"custom_id":"t"}},{"type":10}]}}""";

        var refusal = await RefuseAsync(discord, dispatch: false, body);

        AssertRefused(refusal);
        Assert.Equal(
            [
                "data.components.0.component.style BASE_TYPE_REQUIRED This field is required",
                "data.components.0.label BASE_TYPE_REQUIRED This field is required",
                "data.components.1.content BASE_TYPE_REQUIRED This field is required",
                "data.custom_id BASE_TYPE_REQUIRED This field is required",
                "data.title BASE_TYPE_BAD_LENGTH Must be between 1 and 45 in length.",
            ],
            Errors(refusal.Final).Order(StringComparer.Ordinal)
        );
    }

    /// <summary>The faults a bot can write with NetCord's own types, and the field each is refused at.</summary>
    public static TheoryData<string, string> NetCordFaults =>
        new()
        {
            { "long label", "0.label BASE_TYPE_BAD_LENGTH" },
            { "same custom id", "1.component.custom_id COMPONENT_CUSTOM_ID_DUPLICATED" },
            { "disabled menu", "0.component.disabled SELECT_COMPONENT_DISABLED_NOT_ALLOWED" },
            { "menu without options", "0.component.options BASE_TYPE_BAD_LENGTH" },
            { "optional without required", "0.component.min_values NUMBER_TYPE_MIN" },
            { "file type without a dot", "0.component.file_types.0 FILE_TYPE_INVALID" },
            { "one radio option", "0.component.options BASE_TYPE_BAD_LENGTH" },
        };

    /// <summary>The names of <see cref="NetCordFaults"/>, for the inline entry, whose refusal has no error tree to read.</summary>
    public static TheoryData<string> NetCordFaultNames => [.. NetCordFaults.Select(row => row.Data.Item1)];

    private static IModalComponentProperties[] FaultOf(string fault) =>
        fault switch
        {
            "long label" => [new LabelProperties(Chars(46), new CheckboxProperties("c"))],
            "same custom id" =>
            [
                new LabelProperties("A", new CheckboxProperties("c")),
                new LabelProperties("B", new CheckboxProperties("c")),
            ],
            "disabled menu" => [new LabelProperties("A", new UserMenuProperties("m") { Disabled = true })],
            "menu without options" => [new LabelProperties("A", new StringMenuProperties("m"))],
            "optional without required" => [new LabelProperties("A", new RoleMenuProperties("m") { MinValues = 0 })],
            "file type without a dot" => [new LabelProperties("A", new FileUploadProperties("f") { FileTypes = ["pdf"] })],
            "one radio option" => [new LabelProperties("A", new RadioGroupProperties("r", [new("A", "a")]))],
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:validation")]
    [Parity("50035")]
    [MemberData(nameof(NetCordFaults))]
    public async Task SendResponseAsync_InvalidModalWrittenByNetCord_ThrowsAndCannotBeSubmitted(string fault, string expected)
    {
        await using var discord = FakeDiscord.Create();
        RestException? exception = null;

        var result = await RunAsync(discord, dispatch: false, async (i, _) =>
            exception = await Assert.ThrowsAsync<RestException>(() =>
                i.SendResponseAsync(InteractionCallback.Modal(new ModalProperties("form", "Form", FaultOf(fault))), cancellationToken: Ct)
            )
        );

        Assert.Equal(50035, exception!.Error!.Code);
        Assert.StartsWith($"data.components.{expected} ", Assert.Single(Errors(result)), StringComparison.Ordinal);
        Assert.Null(result.Callback);
        Assert.Equal(InteractionCallbackType.Modal, Assert.Single(result.RejectedCallbacks).Type);
        Assert.Throws<ArgumentException>(() => discord.Interactions.ModalSubmit(result));
    }

    /// <summary>The body of an HTTP interaction goes through the same reader; the bot is not told, the result says it.</summary>
    [Theory]
    [Parity("callback:9")]
    [Parity("component:validation")]
    [Parity("harness:direct-http-transport")]
    [MemberData(nameof(NetCordFaultNames))]
    public async Task SendResponseAsync_InvalidModalInline_IsARejectedCallback(string fault)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var result = await discord
            .Interactions.SlashCommand("form", guild.Member("alice"), guild.TextChannel("general").Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Modal(new ModalProperties("form", "Form", FaultOf(fault))),
                        cancellationToken: Ct
                    ),
                new InteractionExecutionOptions { Transport = InteractionTransport.Http },
                Ct
            );

        Assert.Null(result.Callback);
        Assert.Null(result.Modal);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((InteractionCallbackEntry.Inline, 50035), (rejected.Entry, rejected.ErrorCode));
    }

    /// <summary>What no source refuses is shown (hypotheses, UR-195, step 8).</summary>
    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:validation")]
    [InlineData(
        """{"type":18,"label":"L","description":null,"component":{"type":4,"custom_id":"t","style":1,"min_length":10,"max_length":5}}"""
    )]
    [InlineData(
        """{"type":18,"label":"L","component":{"type":21,"custom_id":"r","options":[{"label":"A","value":"a","default":true},{"label":"B","value":"b","default":true}]}}"""
    )]
    [InlineData("""{"type":18,"label":"L","component":{"type":19,"custom_id":"f","min_values":5,"max_values":1}}""")]
    [InlineData(
        """{"type":18,"label":"L","component":{"type":22,"custom_id":"g","min_values":5,"max_values":1,"options":[{"label":"A","value":"a"}]}}"""
    )]
    [InlineData("""{"type":10,"id":0,"content":"a"},{"type":10,"id":0,"content":"b"}""")]
    [InlineData("rows")]
    public async Task SendRequest_ModalNoSourceRefuses_IsShown(string components)
    {
        await using var discord = FakeDiscord.Create();
        var sent = components == "rows" ? Row(2) + "," + Row(5).Replace(":\"t", ":\"u", StringComparison.Ordinal) : components;

        var result = await RunAsync(discord, dispatch: false, (i, rest) => SendRawAsync(rest, i, Modal(sent)));

        Assert.Empty(result.RejectedCallbacks);
        using var expected = JsonDocument.Parse($"[{sent}]");
        Assert.True(JsonElement.DeepEquals(expected.RootElement, result.Modal!.Components));
    }

    // Every component NetCord writes in a modal: with its defaults only (required, so filled by the submission), then with every property a
    // modal takes set (a disabled menu is refused).
    private static IModalComponentProperties[] EveryComponent(ulong user, ulong role, ulong channel, ulong emoji) =>
        [
            new TextDisplayProperties("Tell us"),
            new TextDisplayProperties("More") { Id = 90 },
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
                Id = 91,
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
                        new("B", "b") { Emoji = EmojiProperties.Custom(emoji) },
                    ]
                )
                {
                    Id = 101,
                    Placeholder = "p",
                    MinValues = 0,
                    MaxValues = 2,
                    Required = false,
                    Disabled = false,
                }
            ),
            new LabelProperties("User", new UserMenuProperties("user")),
            new LabelProperties(
                "Full user",
                new UserMenuProperties("full-user")
                {
                    Id = 106,
                    Placeholder = "p",
                    MinValues = 0,
                    MaxValues = 25,
                    Required = false,
                    DefaultValues = [user],
                }
            ),
            new LabelProperties("Role", new RoleMenuProperties("role")),
            new LabelProperties(
                "Full role",
                new RoleMenuProperties("full-role")
                {
                    Id = 107,
                    Placeholder = "p",
                    MinValues = 0,
                    MaxValues = 25,
                    Required = false,
                    DefaultValues = [role],
                }
            ),
            new LabelProperties("Mentionable", new MentionableMenuProperties("mentionable")),
            new LabelProperties(
                "Full mentionable",
                new MentionableMenuProperties("full-mentionable")
                {
                    Id = 108,
                    Placeholder = "p",
                    MinValues = 0,
                    MaxValues = 2,
                    Required = false,
                    DefaultValues =
                    [
                        new MentionableValueProperties(user, MentionableValueType.User),
                        new MentionableValueProperties(role, MentionableValueType.Role),
                    ],
                }
            ),
            new LabelProperties("Channel", new ChannelMenuProperties("channel")),
            new LabelProperties(
                "Full channel",
                new ChannelMenuProperties("full-channel")
                {
                    Id = 109,
                    Placeholder = "p",
                    MinValues = 0,
                    MaxValues = 25,
                    Required = false,
                    DefaultValues = [channel],
                    ChannelTypes = [.. Enum.GetValues<ChannelType>()],
                }
            ),
            new LabelProperties("File", new FileUploadProperties("file")),
            new LabelProperties(
                "Full file",
                new FileUploadProperties("full-file")
                {
                    Id = 102,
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
                    Id = 103,
                    Required = false,
                }
            ),
            new LabelProperties("Group", new CheckboxGroupProperties("group", [new("A", "a")])),
            new LabelProperties(
                "Full group",
                new CheckboxGroupProperties("full-group", [new("A", "a") { Default = true, Description = "d" }])
                {
                    Id = 104,
                    MinValues = 1,
                    MaxValues = 1,
                    Required = false,
                }
            ),
            new LabelProperties("Checkbox", new CheckboxProperties("checkbox")),
            new LabelProperties("Checked", new CheckboxProperties("checked") { Id = 105, Default = true }),
        ];

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:validation")]
    [Parity("component:3")]
    [Parity("component:4")]
    [Parity("component:5")]
    [Parity("component:6")]
    [Parity("component:7")]
    [Parity("component:8")]
    [Parity("component:10")]
    [Parity("component:18")]
    [Parity("component:19")]
    [Parity("component:21")]
    [Parity("component:22")]
    [Parity("component:23")]
    [Parity("interaction:5")]
    [Parity("harness:direct-http-transport")]
    [InlineData(false, InteractionTransport.Gateway)]
    [InlineData(false, InteractionTransport.Http)]
    [InlineData(true, InteractionTransport.Gateway)]
    public async Task SendResponseAsync_ModalWithEveryComponentOfNetCord_IsShownAndSubmitted(bool dispatch, InteractionTransport transport)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (user, role, channel) = (guild.Member("bob"), guild.Role("mods"), guild.TextChannel("where").Id);
        var components = EveryComponent(user, role, channel, guild.Emoji("party"));

        var opened = await RunAsync(
            discord,
            dispatch,
            (i, _) =>
                i.SendResponseAsync(InteractionCallback.Modal(new ModalProperties("form", "Form", components)), cancellationToken: Ct),
            guild,
            transport
        );

        Assert.Empty(opened.RejectedCallbacks);
        Assert.Equal(
            transport == InteractionTransport.Http ? InteractionCallbackEntry.Inline : InteractionCallbackEntry.Rest,
            opened.Callback!.Entry
        );
        Assert.Equal(components.Length, opened.Modal!.Components.GetArrayLength());

        // The fields that only have their defaults are required: filled here. The others keep what the modal shows.
        ModalInteraction? received = null;
        await discord
            .Interactions.ModalSubmit(opened)
            .WithText("text", "hello")
            .WithValues("string", "a")
            .WithRadioGroup("radio", "b")
            .WithCheckboxGroup("group", "a")
            .WithFile("file", "a.txt", "a"u8.ToArray())
            .WithUsers("user", user)
            .WithRoles("role", role)
            .WithMentionables("mentionable", role)
            .WithChannels("channel", channel)
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<ModalInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var fields = received!
            .Data.Components.OfType<Label>()
            .Select(label => label.Component)
            .OfType<IInteractiveComponent>()
            .ToDictionary(field => field.CustomId);
        Assert.Equal(components.OfType<LabelProperties>().Count(), fields.Count);
        Assert.Equal("v", Assert.IsType<TextInput>(fields["full-text"]).Value);
        Assert.True(Assert.IsType<Checkbox>(fields["checked"]).Checked);
        Assert.Equal("a", Assert.IsType<RadioGroup>(fields["full-radio"]).SelectedValue);
    }

    /// <summary>A type NetCord gains for a modal must be added to <see cref="EveryComponent"/>, and to the lists of the reader.</summary>
    [Fact]
    [Parity("callback:9")]
    [Parity("component:18")]
    public void EveryComponent_CoversTheModalAndLabelComponentsOfNetCord()
    {
        var exported = typeof(ModalProperties)
            .Assembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .ToList();
        var components = EveryComponent(1, 2, 3, 4);

        Assert.Equal(Names(exported.Where(typeof(IModalComponentProperties).IsAssignableFrom)), Names(components.Select(c => c.GetType())));
        Assert.Equal(
            Names(exported.Where(typeof(ILabelComponentProperties).IsAssignableFrom)),
            Names(components.OfType<LabelProperties>().Select(label => label.Component.GetType()))
        );

        static IEnumerable<string> Names(IEnumerable<Type> types) =>
            types.Select(type => type.Name).Distinct().Order(StringComparer.Ordinal);
    }
}
