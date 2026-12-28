using System.Net;
using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The types of the components of a modal by position (callback 9, PAR-INT-03): a color picker (28), which the specification takes in a label but
/// NetCord does not have, is refused like any type out of its place, so that no modal is shown that <c>ModalSubmit</c> could not fill (hypothesis:
/// UR-098). NetCord cannot write these modals: the requests are written by hand and sent by its <c>RestClient</c>.
/// </summary>
public sealed class ModalComponentTypesTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private const string LabelTypes = "(3, 4, 5, 6, 7, 8, 19, 21, 22, 23)";
    private const string ColorPicker = """{"type":28,"custom_id":"accent","required":false,"default":5793266}""";
    private const string NameLabel = """{"type":18,"label":"Name","component":{"type":4,"custom_id":"name","style":1}}""";
    private const string ColorLabel = """{"type":18,"label":"Accent color","component":""" + ColorPicker + "}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Modal(string components) =>
        """{"type":9,"data":{"custom_id":"form","title":"Form","components":[""" + components + "]}}";

    // Runs a slash command whose handler first sends the raw callback, refused, then what the test wants.
    private static async Task<(RestException Refused, InteractionResult Result)> RefuseAsync(
        FakeDiscord discord,
        string body,
        Func<Interaction, Task> then
    )
    {
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        RestException? refused = null;
        var result = await discord
            .Interactions.SlashCommand("form", guild.Member("alice"), general.Id)
            .ExecuteAsync(
                async i =>
                {
                    using var content = new StringContent(body, Encoding.UTF8, "application/json");
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendRequestAsync(HttpMethod.Post, content, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct)
                    );
                    await then(i);
                },
                cancellationToken: Ct
            );
        return (refused!, result);
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:18")]
    [Parity("component:28")]
    [Parity("50035")]
    [InlineData(NameLabel + "," + ColorLabel, "1.component.type", LabelTypes)]
    [InlineData("""{"type":18,"label":"More","component":{"type":25,"groups":[]}}""", "0.component.type", LabelTypes)]
    [InlineData(ColorPicker, "0.type", "(1, 10, 18)")]
    [InlineData("""{"type":24,"items":[]}""", "0.type", "(1, 10, 18)")]
    [InlineData("""{"type":1,"components":[""" + ColorPicker + "]}", "0.components.0.type", "(4,)")]
    public async Task SendRequest_ModalWithAComponentNetCordDoesNotHave_Is50035AtItsTypeAndNoModalIsShown(
        string components,
        string path,
        string types
    )
    {
        await using var discord = FakeDiscord.Create();

        var (refused, result) = await RefuseAsync(discord, Modal(components), _ => Task.CompletedTask);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(50035, refused.Error!.Code);
        var error = Assert.Single(FieldErrors(refused, ["data", "components", .. path.Split('.')]));
        Assert.Equal("UNION_TYPE_CHOICES", error.Code);
        Assert.Equal($"Value of field \"type\" must be one of {types}.", error.Message);
        Assert.Null(result.Callback);
        Assert.Null(result.Modal);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((400, 50035), ((int)rejected.StatusCode, rejected.ErrorCode));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:28")]
    [Parity("interaction:5")]
    public async Task SendResponseAsync_ModalAfterARefusedColorPicker_IsShownAndSubmitted()
    {
        await using var discord = FakeDiscord.Create();

        var (_, opened) = await RefuseAsync(discord, Modal(ColorLabel), i =>
            i.SendResponseAsync(
                InteractionCallback.Modal(
                    new ModalProperties(
                        "form",
                        "Form",
                        [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                    )
                ),
                cancellationToken: Ct
            )
        );
        ModalInteraction? received = null;
        await discord
            .Interactions.ModalSubmit(opened)
            .WithText("name", "Alice")
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<ModalInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var label = Assert.IsType<Label>(Assert.Single(received!.Data.Components));
        Assert.Equal("Alice", Assert.IsType<TextInput>(label.Component).Value);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:18")]
    [Parity("50035")]
    public async Task SendRequest_ModalWithItemsThatAreNotComponents_Is50035AtEachOne()
    {
        await using var discord = FakeDiscord.Create();

        var (missing, _) = await RefuseAsync(
            discord,
            Modal("""{"custom_id":"a"},{"type":18,"label":"L","component":{"custom_id":"b"}}"""),
            _ => Task.CompletedTask
        );

        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(missing, "data", "components", "0", "type")).Code);
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(missing, "data", "components", "1", "component", "type")).Code);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:18")]
    public async Task SendResponseAsync_ModalWithEveryLabelComponentOfNetCord_IsShown()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        IModalComponentProperties[] components =
        [
            new TextDisplayProperties("Tell us"),
            new LabelProperties("Text", new TextInputProperties("text", TextInputStyle.Short)),
            new LabelProperties("String", new StringMenuProperties("string", [new("A", "a")])),
            new LabelProperties("User", new UserMenuProperties("user")),
            new LabelProperties("Role", new RoleMenuProperties("role")),
            new LabelProperties("Mentionable", new MentionableMenuProperties("mentionable")),
            new LabelProperties("Channel", new ChannelMenuProperties("channel")),
            new LabelProperties("File", new FileUploadProperties("file")),
            new LabelProperties("Radio", new RadioGroupProperties("radio", [new("A", "a"), new("B", "b")])),
            new LabelProperties("Group", new CheckboxGroupProperties("group", [new("A", "a")])),
            new LabelProperties("Checkbox", new CheckboxProperties("checkbox")),
        ];

        var result = await discord
            .Interactions.SlashCommand("form", guild.Member("alice"), general.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Modal(new ModalProperties("form", "Form", components)), cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal(components.Length, result.Modal!.Components.GetArrayLength());
        Assert.Empty(result.RejectedCallbacks);
    }
}
