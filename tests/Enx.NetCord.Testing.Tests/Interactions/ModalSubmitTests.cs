using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Modal submissions (<c>MODAL_SUBMIT</c>, M2-05; ADR 0007, § 1): the modal a callback 9 showed, filled and checked against it, or a modal named
/// by the request alone, each field in a <c>Label</c>; read by NetCord's <see cref="ModalInteraction"/>.
/// </summary>
public sealed class ModalSubmitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static async Task<InteractionResult> OpenAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        params IModalComponentProperties[] components
    ) =>
        await discord
            .Interactions.SlashCommand("form", user, channel)
            .WithLocale("fr")
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Modal(new ModalProperties("form", "Form", components)), cancellationToken: Ct),
                cancellationToken: Ct
            );

    private static async Task<ModalInteraction> ReceiveAsync(InteractionRequest request)
    {
        ModalInteraction? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = Assert.IsType<ModalInteraction>(i);
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );
        return received!;
    }

    private static T Field<T>(ModalInteraction modal, int index)
        where T : ILabelComponent => Assert.IsType<T>(Assert.IsType<Label>(modal.Data.Components[index]).Component);

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:18")]
    [Parity("component:4")]
    public async Task ModalSubmit_NamedByTheRequest_SendsEachFieldInALabel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var received = await ReceiveAsync(
            discord.Interactions.ModalSubmit("feedback", alice, general.Id).WithText("comment", "Great bot").WithCheckbox("subscribe", true)
        );

        Assert.Equal("feedback", received.Data.CustomId);
        Assert.Equal(alice, received.User.Id);
        Assert.Equal(general.Id, received.Channel.Id);
        Assert.Null(received.Message);
        Assert.Equal(2, received.Data.Components.Count);
        var comment = Field<TextInput>(received, 0);
        Assert.Equal("comment", comment.CustomId);
        Assert.Equal("Great bot", comment.Value);
        Assert.True(Field<Checkbox>(received, 1).Checked);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:18")]
    public async Task Materialize_ModalNamedByTheRequest_WritesLabelsWithSequentialIds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.ModalSubmit("feedback", alice, general.Id).WithText("comment", "ok").WithRadioGroup("rating", null),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var data = root.GetProperty("data");

        Assert.Equal(5, root.GetProperty("type").GetInt32());
        Assert.False(root.TryGetProperty("message", out _));
        Assert.Equal(["components", "custom_id"], data.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var labels = data.GetProperty("components").EnumerateArray().ToList();
        Assert.Equal("""{"type":18,"id":1,"component":{"type":4,"id":2,"custom_id":"comment","value":"ok"}}""", labels[0].GetRawText());
        Assert.Equal("""{"type":18,"id":3,"component":{"type":21,"id":4,"custom_id":"rating","value":null}}""", labels[1].GetRawText());
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("rule:modal-origin")]
    [Parity("component:3")]
    [Parity("component:10")]
    public async Task ModalSubmit_OpenedModal_IsSubmittedByItsUserInItsChannelWithItsFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new TextDisplayProperties("Tell us"),
            new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short)),
            new LabelProperties("Color", new StringMenuProperties("color", [new("Red", "red"), new("Blue", "blue")]))
        );

        var received = await ReceiveAsync(discord.Interactions.ModalSubmit(opened).WithText("name", "Alice").WithValues("color", "blue"));

        Assert.Equal("form", received.Data.CustomId);
        Assert.Equal(alice, received.User.Id);
        Assert.Equal(general.Id, received.Channel.Id);
        Assert.Equal("fr", received.UserLocale);
        Assert.Equal(3, received.Data.Components.Count);
        Assert.IsType<TextDisplay>(received.Data.Components[0]);
        Assert.Equal("Alice", Field<TextInput>(received, 1).Value);
        Assert.Equal(["blue"], Field<StringMenu>(received, 2).SelectedValues);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:4")]
    public async Task ModalSubmit_FieldLeftOut_KeepsThePrefilledValue()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short) { Value = "Anonymous" })
        );

        var received = await ReceiveAsync(discord.Interactions.ModalSubmit(opened));

        Assert.Equal("Anonymous", Field<TextInput>(received, 0).Value);
    }

    [Fact]
    [Parity("interaction:5")]
    public async Task ModalSubmit_RequiredFieldLeftOut_ThrowsInvalidOperationExceptionAndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))
        );
        using var subscription = discord.State.SubscribeGateway();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.ModalSubmit(opened).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("'name' is required", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("interaction:5")]
    public async Task ModalSubmit_OptionalFieldLeftOut_SendsAnEmptyValue()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Note", new TextInputProperties("note", TextInputStyle.Short) { Required = false })
        );

        var received = await ReceiveAsync(discord.Interactions.ModalSubmit(opened));

        Assert.Equal(string.Empty, Field<TextInput>(received, 0).Value);
    }

    [Fact]
    [Parity("interaction:5")]
    public async Task ModalSubmit_TextLongerThanMaxLength_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Code", new TextInputProperties("code", TextInputStyle.Short) { MaxLength = 4 })
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.ModalSubmit(opened).WithText("code", "12345").ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("takes 0 to 4 characters", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:5")]
    public async Task ModalSubmit_FieldNotInTheModal_ThrowsListingTheFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.ModalSubmit(opened)
                .WithText("name", "a")
                .WithText("age", "3")
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("no field 'age'; its fields are: 'name'", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:5")]
    public async Task ModalSubmit_FieldOfAnotherKind_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.ModalSubmit(opened).WithValues("name", "a").ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("is a text input (WithText)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:5")]
    [Parity("component:6")]
    [Parity("field:resolved")]
    public async Task ModalSubmit_EntitySelects_ResolveTheChosenEntities()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var mods = guild.Role("mods");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Who", new UserMenuProperties("who")),
            new LabelProperties("Role", new RoleMenuProperties("role"))
        );

        var received = await ReceiveAsync(discord.Interactions.ModalSubmit(opened).WithUsers("who", bob).WithRoles("role", mods));

        Assert.Equal(bob, Assert.Single(Field<UserMenu>(received, 0).SelectedValues!).Id);
        Assert.Equal(mods, Assert.Single(Field<RoleMenu>(received, 1).SelectedValues!).Id);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:19")]
    public async Task ModalSubmit_FileUpload_ResolvesTheUploadedFilesAsAttachments()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Files", new FileUploadProperties("files") { MaxValues = 2 })
        );

        var received = await ReceiveAsync(
            discord
                .Interactions.ModalSubmit(opened)
                .WithFile("files", "a.png", new byte[] { 1, 2, 3 }, "image/png")
                .WithFile("files", "b.txt", new byte[] { 4 })
        );

        var upload = Field<FileUpload>(received, 0);
        Assert.Equal("files", upload.CustomId);
        Assert.Collection(
            upload.Attachments,
            first =>
            {
                Assert.Equal("a.png", first.FileName);
                Assert.Equal(3, first.Size);
            },
            second => Assert.Equal("b.txt", second.FileName)
        );
    }

    // PAR-INT-HTTP-03: reference.mdx, "File Type Filtering": only the extension of the file name counts, whatever its case.
    [Theory]
    [Parity("interaction:5")]
    [Parity("component:19")]
    [InlineData(".pdf", "report.pdf")]
    [InlineData(".pdf", "REPORT.PDF")]
    [InlineData(".PDF", "report.pdf")]
    [InlineData("image", "photo.png")]
    [InlineData("image", "photo.JPEG")]
    [InlineData("video", "clip.mov")]
    [InlineData("audio", "voice.opus")]
    [InlineData("image .pdf", "report.pdf")]
    [InlineData("image .pdf", "photo.avif")]
    [InlineData(".tar.gz", "logs.tar.gz")]
    [InlineData("", "anything.exe")]
    public async Task ModalSubmit_FileOfAnAcceptedType_IsSubmitted(string fileTypes, string fileName)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(discord, alice, general.Id, Upload(fileTypes));

        // The declared media type is not read: it contradicts the name on purpose.
        var received = await ReceiveAsync(
            discord.Interactions.ModalSubmit(opened).WithFile("files", fileName, new byte[] { 1 }, "text/plain")
        );

        Assert.Equal(fileName, Assert.Single(Field<FileUpload>(received, 0).Attachments).FileName);
    }

    [Theory]
    [Parity("interaction:5")]
    [Parity("component:19")]
    [InlineData(".pdf", "notes.txt", "'.pdf'", ".pdf")]
    [InlineData(".pdf", "notes", "'.pdf'", ".pdf")]
    [InlineData(".pdf", "pdf", "'.pdf'", ".pdf")]
    [InlineData(".pdf", "report.pdf.exe", "'.pdf'", ".pdf")]
    [InlineData("image", "clip.mp4", "'image'", ".png, .gif, .jpg, .jpeg, .jfif, .webp, .avif", "image")]
    [InlineData("video", "photo.png", "'video'", ".mp4, .mov, .qt, .webm", "video")]
    [InlineData("audio .PDF", "photo.png", "'audio', '.pdf'", ".mp3, .m4a, .wav, .ogg, .opus, .flac, .pdf", "audio")]
    public async Task ModalSubmit_FileOfAnotherType_ThrowsNamingTheExtensionsAndCreatesNothing(
        string fileTypes,
        string fileName,
        string declared,
        string extensions,
        string? group = null
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(discord, alice, general.Id, Upload(fileTypes));
        using var subscription = discord.State.SubscribeGateway();

        // The declared media type is not read: application/pdf or image/png does not make up for the name.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.ModalSubmit(opened)
                .WithFile("files", fileName, new byte[] { 1 }, fileTypes == ".pdf" ? "application/pdf" : "image/png")
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Equal(
            $"The file upload 'files' does not take the file '{fileName}': its file_types ({declared}) accept only names ending with "
                + $"{extensions}, whatever the case. Give WithFile such a file name, or add the extension to the file_types of the component."
                + (
                    group is null
                        ? string.Empty
                        : $" The extensions of '{group}' come from the Discord documentation the fake follows and may lag behind Discord."
                ),
            refused.Message
        );
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:19")]
    public async Task ModalSubmit_OneFileOfAnotherTypeAmongSeveral_ThrowsNamingThatFile()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(discord, alice, general.Id, Upload("image"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.ModalSubmit(opened)
                .WithFile("files", "a.png", new byte[] { 1 })
                .WithFile("files", "b.txt", new byte[] { 2 })
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
        Assert.Contains("does not take the file 'b.txt'", refused.Message, StringComparison.Ordinal);

        // The modal stays displayed: a corrected submission goes through.
        var received = await ReceiveAsync(discord.Interactions.ModalSubmit(opened).WithFile("files", "a.png", new byte[] { 1 }));
        Assert.Single(Field<FileUpload>(received, 0).Attachments);
    }

    [Fact]
    [Parity("component:19")]
    public async Task ModalSubmit_UpperCaseExtensions_AreShownInLowerCase()
    {
        // reference.mdx, "File Type Filtering": "Extensions are case-insensitive and are normalized to lowercase".
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var opened = await OpenAsync(discord, alice, general.Id, Upload(".PDF .Tar.GZ image"));

        var upload = opened.Modal!.Components[0].GetProperty("component");
        Assert.Equal([".pdf", ".tar.gz", "image"], upload.GetProperty("file_types").EnumerateArray().Select(type => type.GetString()));
        Assert.Equal("files", upload.GetProperty("custom_id").GetString());
        Assert.Equal(2, upload.GetProperty("max_values").GetInt32());
    }

    // The request schema allows a null file_types; NetCord does not write it: the callback is raw.
    [Fact]
    [Parity("interaction:5")]
    [Parity("component:19")]
    public async Task ModalSubmit_NullFileTypes_TakesEveryFile()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var opened = await discord
            .Interactions.SlashCommand("form", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    using var content = new StringContent(
                        """
                        {"type":9,"data":{"custom_id":"form","title":"Form","components":[
                          {"type":18,"label":"Files","component":{"type":19,"custom_id":"files","file_types":null}}]}}
                        """,
                        System.Text.Encoding.UTF8,
                        "application/json"
                    );
                    await rest.SendRequestAsync(
                        HttpMethod.Post,
                        content,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        var received = await ReceiveAsync(discord.Interactions.ModalSubmit(opened).WithFile("files", "anything.exe", new byte[] { 1 }));

        Assert.Equal("anything.exe", Assert.Single(Field<FileUpload>(received, 0).Attachments).FileName);
    }

    // At most two files; the file types are separated by spaces, none is an empty list.
    private static LabelProperties Upload(string fileTypes) =>
        new(
            "Files",
            new FileUploadProperties("files") { MaxValues = 2, FileTypes = fileTypes.Split(' ', StringSplitOptions.RemoveEmptyEntries) }
        );

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:21")]
    [Parity("component:22")]
    [Parity("component:23")]
    public async Task ModalSubmit_RadioCheckboxGroupAndCheckbox_SendTheirValues()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Size", new RadioGroupProperties("size", [new("Small", "s"), new("Large", "l")])),
            new LabelProperties("Toppings", new CheckboxGroupProperties("toppings", [new("Cheese", "cheese"), new("Ham", "ham")])),
            new LabelProperties("Gift", new CheckboxProperties("gift"))
        );

        var received = await ReceiveAsync(
            discord
                .Interactions.ModalSubmit(opened)
                .WithRadioGroup("size", "l")
                .WithCheckboxGroup("toppings", "cheese", "ham")
                .WithCheckbox("gift", true)
        );

        Assert.Equal("l", Field<RadioGroup>(received, 0).SelectedValue);
        Assert.Equal(["cheese", "ham"], Field<CheckboxGroup>(received, 1).CheckedValues);
        Assert.True(Field<Checkbox>(received, 2).Checked);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:21")]
    public async Task ModalSubmit_RadioOptionNotOffered_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Size", new RadioGroupProperties("size", [new("Small", "s"), new("Large", "l")]))
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.ModalSubmit(opened)
                .WithRadioGroup("size", "xl")
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("'xl' is not an option", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("component:4")]
    public async Task Materialize_OpenedModalWithALegacyActionRow_AnswersWithTheActionRow()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await discord
            .Interactions.SlashCommand("form", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Modal(
                            new ModalProperties(
                                "form",
                                "Form",
                                [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                            )
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        // A modal written as before labels (an action row holding a text input), sent straight to the fake's state.
        using var legacy = JsonDocument.Parse("""[{"type":1,"components":[{"type":4,"custom_id":"name","style":1,"label":"Name"}]}]""");
        var legacyOpened = discord.State.CreateSlashCommandInteraction(
            new CreateSlashCommandInput("legacy", null, null, alice, general.Id, "en-US", [], InteractionDelivery.Direct)
        );
        discord.State.RespondToInteraction(
            new InteractionCallbackInput(legacyOpened.Interaction.Id, null, 9, null, InteractionCallbackEntry.Inline)
            {
                Modal = new InteractionModalValue("legacy", "Legacy", legacy.RootElement.Clone()),
            }
        );

        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.ModalSubmit(discord.Interactions.GetResult(legacyOpened.Interaction.Id)).WithText("name", "Alice"),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);

        Assert.NotNull(opened.Modal);
        var row = Assert.Single(document.RootElement.GetProperty("data").GetProperty("components").EnumerateArray().ToList());
        Assert.Equal("""{"type":1,"id":1,"components":[{"type":4,"id":2,"custom_id":"name","value":"Alice"}]}""", row.GetRawText());
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("rule:modal-origin")]
    public async Task ModalSubmit_OpenedModalSubmittedTwice_CreatesTwoInteractions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await OpenAsync(
            discord,
            alice,
            general.Id,
            new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))
        );

        var first = await discord
            .Interactions.ModalSubmit(opened)
            .WithText("name", "a")
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
        var second = await discord
            .Interactions.ModalSubmit(opened)
            .WithText("name", "b")
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);

        Assert.NotEqual(first.InteractionId, second.InteractionId);
    }

    [Fact]
    [Parity("rule:modal-origin")]
    public async Task ModalSubmit_ResultWithoutModal_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var answered = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);

        Assert.Throws<ArgumentException>(() => discord.Interactions.ModalSubmit(answered));
    }

    [Fact]
    [Parity("interaction:5")]
    public async Task ModalSubmit_NamedByTheRequestWithAnUnknownUser_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.ModalSubmit("pick", alice, general.Id)
                .WithUsers("who", 987654321)
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("field:resolved")]
    public async Task Materialize_ModalNamedByTheRequestWithEntities_WritesValuesAndResolved()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");

        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.ModalSubmit("pick", alice, general.Id).WithMentionables("who", bob).WithChannels("where", general.Id),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);
        var data = document.RootElement.GetProperty("data");

        var labels = data.GetProperty("components").EnumerateArray().ToList();
        Assert.Equal([Id(bob)], labels[0].GetProperty("component").GetProperty("values").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(7, labels[0].GetProperty("component").GetProperty("type").GetInt32());
        Assert.Equal(8, labels[1].GetProperty("component").GetProperty("type").GetInt32());
        var resolved = data.GetProperty("resolved");
        Assert.True(resolved.GetProperty("users").TryGetProperty(Id(bob), out _));
        Assert.True(resolved.GetProperty("channels").TryGetProperty(Id(general.Id), out _));
    }

    [Fact]
    public async Task ModalSubmit_InvalidArguments_ThrowArgumentExceptions()
    {
        await using var discord = FakeDiscord.Create();
        var request = discord.Interactions.ModalSubmit("form", 1, 2).WithText("a", "x");

        Assert.Throws<ArgumentException>(() => discord.Interactions.ModalSubmit(string.Empty, 1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.ModalSubmit("form", 0, 2));
        Assert.Throws<ArgumentException>(() => request.WithText("a", "y"));
        Assert.Throws<ArgumentException>(() => request.WithText("b", new string('x', 4001)));
        Assert.Throws<ArgumentException>(() => request.WithFile("a", "f.txt", new byte[] { 1 }));
        Assert.Throws<ArgumentException>(() => request.WithValues("c", "v", "v"));
        Assert.Throws<ArgumentOutOfRangeException>(() => request.WithUsers("d", 0));
        Assert.Throws<ArgumentNullException>(() => discord.Interactions.ModalSubmit((InteractionResult)null!));
    }
}
