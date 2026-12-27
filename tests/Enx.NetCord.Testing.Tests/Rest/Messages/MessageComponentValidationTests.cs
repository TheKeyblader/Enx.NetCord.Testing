using System.Net;
using System.Runtime.CompilerServices;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The structure check of the components of a message sent or edited through the channel routes (M2-05B, <c>ComponentValidation</c>): rows, bounds,
/// required fields by button style, unique <c>custom_id</c>, Components V2. A refused message is not created, a refused edit changes nothing.
/// </summary>
public sealed class MessageComponentValidationTests
{
    private const string CreateRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const string TextItem = """{"type":10,"content":"x"}""";

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    private static ButtonProperties Confirm(string customId = "confirm") => new(customId, "Confirm", ButtonStyle.Success);

    private static int MessageCount(FakeDiscord discord, ulong channel) =>
        discord.State.ListMessages(StateCaller.Fixture, channel, limit: 100).Value.Length;

    private static void AssertRefused(RestException exception, string code, params string[] path)
    {
        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal(code, Assert.Single(FieldErrors(exception, path)).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("component:validation")]
    public async Task SendMessageAsync_EveryKindOfComponentWithinTheLimits_IsAcceptedAndReadBackIdentical()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var longest = new string('c', 100);

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "Panel",
                Components =
                [
                    Row(
                        Confirm(),
                        new ButtonProperties("cancel", "Cancel", ButtonStyle.Danger),
                        new LinkButtonProperties("https://example.com", "Docs")
                    ),
                    new StringMenuProperties(longest, [new("A", "a"), new("B", "b") { Description = "second" }])
                    {
                        Placeholder = "pick",
                        MinValues = 0,
                        MaxValues = 2,
                    },
                    new UserMenuProperties("users"),
                    new RoleMenuProperties("roles"),
                    new MentionableMenuProperties("mentionables"),
                ],
            },
            cancellationToken: Ct
        );

        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal(5, read.Components.Count);
        var buttons = Assert.IsType<ActionRow>(read.Components[0]).Components;
        Assert.Equal(["confirm", "cancel"], buttons.OfType<Button>().Select(b => b.CustomId));

        // NetCord reads a row that holds one menu as the menu.
        Assert.Equal(longest, Assert.IsType<StringMenu>(read.Components[1]).CustomId);
        Assert.Equal(1, MessageCount(discord, general.Id));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_SixActionRows_Is50035AndNothingIsCreated()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var rows = Enumerable.Range(0, 6).Select(i => Row(Confirm($"b{i}"))).ToArray();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Content = "x", Components = rows }, cancellationToken: Ct)
        );

        AssertRefused(exception, "BASE_TYPE_MAX_LENGTH", "components");
        Assert.Equal(0, MessageCount(discord, general.Id));
        discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages");
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_DuplicateCustomId_Is50035AtTheSecondComponent()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { Content = "x", Components = [Row(Confirm("same")), new UserMenuProperties("same")] },
                cancellationToken: Ct
            )
        );

        AssertRefused(exception, "COMPONENT_CUSTOM_ID_DUPLICATED", "components", "1", "components", "0", "custom_id");
        Assert.Equal(0, MessageCount(discord, general.Id));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_ButtonAndMenuInTheSameRow_Is50035WidthExceeded()
    {
        // NetCord cannot build the row (a menu is not an action row child): the request is written by hand.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"x","components":[{"type":1,"components":[{"type":2,"style":1,"custom_id":"a"},{"type":5,"custom_id":"users"}]}]}"""
        );

        AssertRefused(exception, "COMPONENT_LAYOUT_WIDTH_EXCEEDED", "components", "0", "components", "1");
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_BoundsOfTheFieldsOfNetCordComponents_AreRefusedAtTheirPath()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        async Task<RestException> SendAsync(params IMessageComponentProperties[] components) =>
            await Assert.ThrowsAsync<RestException>(() =>
                rest.SendMessageAsync(general.Id, new MessageProperties { Content = "x", Components = components }, cancellationToken: Ct)
            );

        var label = await SendAsync(Row(new ButtonProperties("a", new string('l', 81), ButtonStyle.Primary)));
        var customId = await SendAsync(Row(new ButtonProperties(new string('a', 101), "ok", ButtonStyle.Primary)));
        var noOptions = await SendAsync(new StringMenuProperties("menu"));
        var placeholder = await SendAsync(new UserMenuProperties("users") { Placeholder = new string('p', 151) });
        var minMax = await SendAsync(new UserMenuProperties("users") { MinValues = 3, MaxValues = 2 });
        var maxValues = await SendAsync(new UserMenuProperties("users") { MaxValues = 26 });
        var scheme = await SendAsync(Row(new LinkButtonProperties("ftp://example.com", "Docs")));
        var tooManyOptions = await SendAsync(
            new StringMenuProperties("menu", Enumerable.Range(0, 26).Select(i => new StringMenuSelectOptionProperties($"L{i}", $"v{i}")))
        );

        AssertRefused(label, "BASE_TYPE_MAX_LENGTH", "components", "0", "components", "0", "label");
        AssertRefused(customId, "BASE_TYPE_BAD_LENGTH", "components", "0", "components", "0", "custom_id");
        AssertRefused(noOptions, "BASE_TYPE_BAD_LENGTH", "components", "0", "components", "0", "options");
        AssertRefused(placeholder, "BASE_TYPE_MAX_LENGTH", "components", "0", "components", "0", "placeholder");
        AssertRefused(minMax, "SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES", "components", "0", "components", "0", "min_values");
        AssertRefused(maxValues, "NUMBER_TYPE_MAX", "components", "0", "components", "0", "max_values");
        AssertRefused(scheme, "BUTTON_COMPONENT_INVALID_URL", "components", "0", "components", "0", "url");
        AssertRefused(tooManyOptions, "BASE_TYPE_BAD_LENGTH", "components", "0", "components", "0", "options");
        Assert.Equal(0, MessageCount(discord, general.Id));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_ButtonStyleRules_AreRefusedAtTheField()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        async Task<RestException> SendAsync(string button) =>
            await SendRawFailingAsync(
                rest,
                HttpMethod.Post,
                $"/channels/{general.Id}/messages",
                $$"""{"content":"x","components":[{"type":1,"components":[{{button}}]}]}"""
            );

        var noCustomId = await SendAsync("""{"type":2,"style":1,"label":"x"}""");
        var linkWithCustomId = await SendAsync("""{"type":2,"style":5,"url":"https://example.com","custom_id":"a"}""");
        var linkWithoutUrl = await SendAsync("""{"type":2,"style":5,"label":"x"}""");
        var premiumWithLabel = await SendAsync("""{"type":2,"style":6,"sku_id":"1","label":"x"}""");
        var premiumWithoutSku = await SendAsync("""{"type":2,"style":6}""");
        var unknownStyle = await SendAsync("""{"type":2,"style":9,"custom_id":"a"}""");
        var textInput = await SendAsync("""{"type":4,"style":1,"custom_id":"a"}""");

        AssertRefused(noCustomId, "BASE_TYPE_REQUIRED", "components", "0", "components", "0", "custom_id");
        AssertRefused(linkWithCustomId, "BUTTON_COMPONENT_FIELD_NOT_ALLOWED", "components", "0", "components", "0", "custom_id");
        AssertRefused(linkWithoutUrl, "BASE_TYPE_REQUIRED", "components", "0", "components", "0", "url");
        AssertRefused(premiumWithLabel, "BUTTON_COMPONENT_FIELD_NOT_ALLOWED", "components", "0", "components", "0", "label");
        AssertRefused(premiumWithoutSku, "BASE_TYPE_REQUIRED", "components", "0", "components", "0", "sku_id");
        AssertRefused(unknownStyle, "ENUM_TYPE_COERCE", "components", "0", "components", "0", "style");
        AssertRefused(textInput, "UNION_TYPE_CHOICES", "components", "0", "components", "0", "type");
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_TopLevelThatIsNotAnActionRow_IsRefusedUnlessTheMessageIsComponentsV2()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var legacy = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"x","components":[{"type":10,"content":"hello"}]}"""
        );
        var button = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"components":[{"type":2,"style":1,"custom_id":"a"}]}"""
        );
        using var v2 = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"components":[{"type":10,"content":"hello"}]}"""
        );

        AssertRefused(legacy, "UNION_TYPE_CHOICES", "components", "0", "type");
        AssertRefused(button, "UNION_TYPE_CHOICES", "components", "0", "type");
        Assert.Equal(1, v2.RootElement.GetProperty("components").GetArrayLength());
        Assert.Equal(1, MessageCount(discord, general.Id));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_ComponentsV2Message_AcceptsContainersAndRefusesMoreThanFortyComponents()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var tooMany = new ComponentContainerProperties(
            Enumerable.Range(0, 40).Select(i => (IComponentContainerComponentProperties)new TextDisplayProperties($"t{i}"))
        );

        var valid = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Flags = MessageFlags.IsComponentsV2,
                Components =
                [
                    new TextDisplayProperties("title"),
                    new ComponentContainerProperties([new TextDisplayProperties("inside"), Row(Confirm())]),
                ],
            },
            cancellationToken: Ct
        );
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Components = [tooMany, new TextDisplayProperties("one more")],
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal(2, valid.Components.Count);
        AssertRefused(exception, "BASE_TYPE_MAX_LENGTH", "components");
        Assert.Equal(1, MessageCount(discord, general.Id));
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task ModifyMessageAsync_InvalidComponents_Is50035AndTheMessageIsUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyMessageAsync(
                general.Id,
                sent.Id,
                o =>
                {
                    o.Content = "changed";
                    o.Components = [Row(Confirm("same"), Confirm("same"))];
                },
                cancellationToken: Ct
            )
        );

        AssertRefused(exception, "COMPONENT_CUSTOM_ID_DUPLICATED", "components", "0", "components", "1", "custom_id");
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal("Panel", read.Content);
        Assert.Equal(
            "confirm",
            Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(Assert.Single(read.Components)).Components)).CustomId
        );
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithoutFlagsOfALegacyMessage_JudgesTheLegacyTopLevelInTheState()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );
        var route = $"/channels/{general.Id}/messages/{sent.Id}";
        var sixRows = string.Join(
            ",",
            Enumerable.Range(0, 6).Select(i => $$"""{"type":1,"components":[{"type":2,"style":1,"custom_id":"b{{i}}"}]}""")
        );

        // The fields are still judged by phase 1, the top level by the state with the stored flag: the message is not Components V2.
        var button = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            FormattableStringFactory.Create(route),
            """{"components":[{"type":1,"components":[{"type":2,"style":1}]}]}"""
        );
        var text = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            FormattableStringFactory.Create(route),
            """{"components":[{"type":10,"content":"hello"}]}"""
        );
        var rows = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            FormattableStringFactory.Create(route),
            $$"""{"components":[{{sixRows}}]}"""
        );
        var topButton = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            FormattableStringFactory.Create(route),
            """{"components":[{"type":2,"style":1,"custom_id":"a"}]}"""
        );

        AssertRefused(button, "BASE_TYPE_REQUIRED", "components", "0", "components", "0", "custom_id");
        AssertRefused(text, "UNION_TYPE_CHOICES", "components", "0", "type");
        AssertRefused(rows, "BASE_TYPE_MAX_LENGTH", "components");

        // A type that no mode takes at the top level is named with the list of the message's real mode: action rows for this classic message.
        AssertRefused(topButton, "UNION_TYPE_CHOICES", "components", "0", "type");
        Assert.Equal(
            """Value of field "type" must be one of (1,).""",
            Assert.Single(FieldErrors(topButton, "components", "0", "type")).Message
        );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal(
            "confirm",
            Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(Assert.Single(read.Components)).Components)).CustomId
        );
        Assert.Null(read.EditedAt);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithTheStateDecidedErrors_GathersThemInOneBody()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );
        var items = string.Join(
            ",",
            Enumerable
                .Range(0, 6)
                .Select(i => i == 5 ? TextItem : $$"""{"type":1,"components":[{"type":2,"style":1,"custom_id":"b{{i}}"}]}""")
        );

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            FormattableStringFactory.Create($"/channels/{general.Id}/messages/{sent.Id}"),
            $$"""{"components":[{{items}}]}"""
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);

        // "components" holds both its own error and the one of its sixth item: read the body, FieldErrors reads leaves of the tree.
        var components = discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("errors").GetProperty("components");
        Assert.Equal("BASE_TYPE_MAX_LENGTH", components.GetProperty("_errors")[0].GetProperty("code").GetString());
        Assert.Equal(
            "UNION_TYPE_CHOICES",
            components.GetProperty("5").GetProperty("type").GetProperty("_errors")[0].GetProperty("code").GetString()
        );
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithoutFlagsOfAComponentsV2Message_JudgesTheV2RulesAndKeepsTheFlag()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties("title")] },
            cancellationToken: Ct
        );
        var route = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{sent.Id}");
        var sixRows = string.Join(
            ",",
            Enumerable.Range(0, 6).Select(i => $$"""{"type":1,"components":[{"type":2,"style":1,"custom_id":"b{{i}}"}]}""")
        );
        var texts = string.Join(",", Enumerable.Repeat(TextItem, 40));
        var total = $$"""{"type":17,"components":[{{texts}}]}""";

        // Without flags, a text display and six rows are allowed (a Components V2 message has no top-level limit but 40 components in all).
        using var text = await SendRawAsync(rest, HttpMethod.Patch, route, """{"components":[{"type":10,"content":"edited"}]}""");
        using var rows = await SendRawAsync(rest, HttpMethod.Patch, route, $$"""{"components":[{{sixRows}}]}""");
        var tooMany = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            route,
            $$"""{"components":[{{total}},{"type":10,"content":"41st"}]}"""
        );
        var button = await SendRawFailingAsync(rest, HttpMethod.Patch, route, """{"components":[{"type":2,"style":1,"custom_id":"a"}]}""");

        // flags: 0 cannot take the flag away: the message is still judged by the V2 rules and still has it.
        using var cleared = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":0,"components":[{"type":10,"content":"again"}]}"""
        );

        Assert.Equal(10, text.RootElement.GetProperty("components")[0].GetProperty("type").GetInt32());
        Assert.Equal(6, rows.RootElement.GetProperty("components").GetArrayLength());
        AssertRefused(tooMany, "BASE_TYPE_MAX_LENGTH", "components");
        AssertRefused(button, "UNION_TYPE_CHOICES", "components", "0", "type");
        Assert.Equal(
            """Value of field "type" must be one of (1, 9, 10, 12, 13, 14, 17).""",
            Assert.Single(FieldErrors(button, "components", "0", "type")).Message
        );
        Assert.Equal(32768, cleared.RootElement.GetProperty("flags").GetInt32() & 32768);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.True(read.Flags.HasFlag(MessageFlags.IsComponentsV2));
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    public async Task SendRequest_PatchThatSetsTheComponentsV2Flag_MakesTheMessageV2ForTheNextEdits()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );
        var route = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{sent.Id}");

        // IS_COMPONENTS_V2 can be set by an edit, never removed (message.mdx, Edit Message). Not judged here (M2-06): the content next to it.
        using var set = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":32768,"content":null,"components":[{"type":10,"content":"v2"}]}"""
        );
        using var next = await SendRawAsync(rest, HttpMethod.Patch, route, """{"components":[{"type":10,"content":"still v2"}]}""");

        Assert.Equal(32768, set.RootElement.GetProperty("flags").GetInt32() & 32768);
        Assert.Equal("still v2", next.RootElement.GetProperty("components")[0].GetProperty("content").GetString());
        Assert.Equal(32768, next.RootElement.GetProperty("flags").GetInt32() & 32768);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithComponentsV2Flag_JudgesTheV2TopLevel()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );

        var button = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{sent.Id}",
            """{"flags":32768,"components":[{"type":2,"style":1,"custom_id":"a"}]}"""
        );

        AssertRefused(button, "UNION_TYPE_CHOICES", "components", "0", "type");
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_ErrorsOfSeveralComponents_AreGatheredInOneBody()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"","components":[{"type":1,"components":[{"type":2,"style":1},{"type":2,"style":5}]},{"type":1,"components":[]}]}"""
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, "components", "0", "components", "0", "custom_id")).Code);
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, "components", "0", "components", "1", "url")).Code);
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "components", "1", "components")).Code);
    }
}
