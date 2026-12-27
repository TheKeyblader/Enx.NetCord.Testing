using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The limits of the components of a message that depend on the values of several fields (M2-06B): the channel types of a channel select, the options a
/// string select shows as selected, the 4000 characters all the text displays of a Components V2 message share, and <c>shared_client_theme</c> next to
/// <c>IS_COMPONENTS_V2</c>. The codes and paths of these refusals are hypotheses (<c>docs/technical/rest-validation.md</c>).
/// </summary>
public sealed class ComponentLimitsTests
{
    private const string CreateRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const string LegacyCode = "MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2";

    private static string Text(int length) => $$"""{"type":10,"content":"{{new string('a', length)}}"}""";

    // The errors written at a path of the 50035 tree; none when the tree has no branch there or the node only has children.
    private static IReadOnlyList<RestErrorDetail> ErrorsAt(RestException exception, params string[] path)
    {
        IRestErrorGroup? node = exception.Error!.Error;
        foreach (var name in path)
        {
            if (node is not RestErrorGroup group || !group.Errors.TryGetValue(name, out node))
            {
                return [];
            }
        }

        return node is RestErrorDetailGroup details ? details.Errors : [];
    }

    private static string ChannelMenu(string channelTypes) =>
        $$"""[{"type":1,"components":[{"type":8,"custom_id":"c","channel_types":{{channelTypes}}}]}]""";

    [Fact]
    [Parity(CreateRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("component:8")]
    [Parity("component:validation")]
    public async Task SendMessageAsync_ChannelMenuWithKnownChannelTypes_IsAcceptedAndReadBackAsIntegers()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "x",
                Components =
                [
                    new ChannelMenuProperties("typed") { ChannelTypes = [ChannelType.TextGuildChannel, ChannelType.VoiceGuildChannel] },
                ],
            },
            cancellationToken: Ct
        );
        using var spelled = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"content":"x","components":{{ChannelMenu("""["0","5",16,6,"21"]""")}}}"""
        );

        var menu = Assert.IsType<ChannelMenu>(Assert.Single(sent.Components));
        Assert.Equal([ChannelType.TextGuildChannel, ChannelType.VoiceGuildChannel], menu.ChannelTypes);
        var stored = spelled.RootElement.GetProperty("components")[0].GetProperty("components")[0].GetProperty("channel_types");
        Assert.Equal([0, 5, 16, 6, 21], stored.EnumerateArray().Select(type => type.GetInt32()));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:8")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_ChannelMenuWithABadOrRepeatedChannelType_Is50035AtTheItem()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        async Task<RestException> SendAsync(string channelTypes) =>
            await SendRawFailingAsync(
                rest,
                HttpMethod.Post,
                $"/channels/{general.Id}/messages",
                $$"""{"content":"x","components":{{ChannelMenu(channelTypes)}}}"""
            );

        var unknown = await SendAsync("[0,99]");
        var unknownNearTheEnumeration = await SendAsync("[0,7]");
        var notAnInteger = await SendAsync("""["text"]""");
        var notAnArray = await SendAsync("2");
        var repeated = await SendAsync("[0,2,0]");
        var conversionAndRepeat = await SendAsync("""[0,0,"text"]""");

        string[] path = ["components", "0", "components", "0"];
        Assert.Equal("ENUM_TYPE_COERCE", Assert.Single(FieldErrors(unknown, [.. path, "channel_types", "1"])).Code);
        Assert.Equal("ENUM_TYPE_COERCE", Assert.Single(FieldErrors(unknownNearTheEnumeration, [.. path, "channel_types", "1"])).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(notAnInteger, [.. path, "channel_types", "0"])).Code);
        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(notAnArray, [.. path, "channel_types"])).Code);
        Assert.Equal("BASE_TYPE_ARRAY_UNIQUE", Assert.Single(FieldErrors(repeated, [.. path, "channel_types"])).Code);

        // A conversion error cuts the constraints (UR-074): the repeat is not reported next to it.
        Assert.Empty(ErrorsAt(conversionAndRepeat, [.. path, "channel_types"]));
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(conversionAndRepeat, [.. path, "channel_types", "2"])).Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, limit: 100).Value);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:3")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_StringMenuWithMoreDefaultOptionsThanMaxValues_Is50035AtTheOptions()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        static StringMenuProperties Menu(int? maxValues, int defaults) =>
            new(
                "menu",
                [
                    new("A", "a") { Default = defaults > 0 },
                    new("B", "b") { Default = defaults > 1 },
                    new("C", "c") { Default = defaults > 2 },
                ]
            )
            {
                MaxValues = maxValues,
            };

        // max_values defaults to 1.
        var implicitMax = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Content = "x", Components = [Menu(null, 2)] }, cancellationToken: Ct)
        );
        var explicitMax = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Content = "x", Components = [Menu(2, 3)] }, cancellationToken: Ct)
        );
        var one = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "x", Components = [Menu(null, 1)] },
            cancellationToken: Ct
        );
        var two = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "x", Components = [Menu(2, 2)] },
            cancellationToken: Ct
        );
        var none = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "x", Components = [Menu(null, 0)] },
            cancellationToken: Ct
        );

        string[] options = ["components", "0", "components", "0", "options"];
        Assert.Equal("SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE", Assert.Single(FieldErrors(implicitMax, options)).Code);
        Assert.Equal("SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE", Assert.Single(FieldErrors(explicitMax, options)).Code);
        Assert.Equal(2, Assert.IsType<StringMenu>(Assert.Single(two.Components)).Options.Count(option => option.Default));
        Assert.Single(one.Components);
        Assert.Single(none.Components);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:3")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_StringMenuWithADefaultCountAndARefusedMaxValues_IsNotJudgedTwice()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"x","components":[{"type":1,"components":[{"type":3,"custom_id":"m","max_values":99,"options":[{"label":"A","value":"a","default":true},{"label":"B","value":"b","default":true}]}]}]}"""
        );

        string[] menu = ["components", "0", "components", "0"];
        Assert.Equal("NUMBER_TYPE_MAX", Assert.Single(FieldErrors(exception, [.. menu, "max_values"])).Code);
        Assert.Empty(ErrorsAt(exception, [.. menu, "options"]));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:10")]
    [Parity("component:validation")]
    public async Task SendMessageAsync_TextDisplaysTotalingExactly4000Characters_AreAcceptedWhateverTheirNesting()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        // 1000 + 1000 in a section, 1000 in a container, 1000 at the top level.
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Flags = MessageFlags.IsComponentsV2,
                Components =
                [
                    new ComponentContainerProperties([new TextDisplayProperties(new string('a', 1000))]),
                    new ComponentSectionProperties(new ComponentSectionThumbnailProperties("https://example.com/a.png"))
                    {
                        new TextDisplayProperties(new string('b', 1000)),
                        new TextDisplayProperties(new string('c', 1000)),
                    },
                    new TextDisplayProperties(new string('d', 1000)),
                ],
            },
            cancellationToken: Ct
        );

        Assert.Equal(3, sent.Components.Count);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:10")]
    [Parity("component:validation")]
    public async Task SendMessageAsync_FourThousandEmoji_CountAsCodePointsNotAsUtf16Units()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var emoji = string.Concat(Enumerable.Repeat("\U0001F600", 4000));

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties(emoji)] },
            cancellationToken: Ct
        );

        Assert.Equal(emoji, Assert.IsType<TextDisplay>(Assert.Single(sent.Components)).Content);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:10")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_TextDisplaysTotalingMoreThan4000Characters_Is50035AtComponentsAndNothingIsCreated()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        // Each text is within its own 4000; the 2000 + 2001 of a section and a top-level text are not.
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Components =
                    [
                        new ComponentSectionProperties(new ComponentSectionThumbnailProperties("https://example.com/a.png"))
                        {
                            new TextDisplayProperties(new string('a', 2000)),
                        },
                        new TextDisplayProperties(new string('b', 2001)),
                    ],
                },
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        var error = Assert.Single(FieldErrors(exception, "components"));
        Assert.Equal("BASE_TYPE_MAX_LENGTH", error.Code);
        Assert.Equal("Must be 4000 or fewer in length.", error.Message);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, limit: 100).Value);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    public async Task SendMessageAsync_LongTextsOfALegacyMessageWithoutTextDisplays_AreNotCounted()
    {
        // Without IS_COMPONENTS_V2 the text display is not allowed (UNION_TYPE_CHOICES); the 4000 total is the V2 message's only.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"content":"x","components":[{{Text(3000)}},{{Text(3000)}}]}"""
        );

        Assert.Equal("UNION_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "components", "0", "type")).Code);
        Assert.Empty(ErrorsAt(exception, "components"));
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:10")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithoutFlagsOnAV2Message_JudgesTheTextTotalWithTheStoredFlag()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties("first")] },
            cancellationToken: Ct
        );
        var route = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{sent.Id}");

        var tooLong = await SendRawFailingAsync(rest, HttpMethod.Patch, route, $$"""{"components":[{{Text(2500)}},{{Text(2500)}}]}""");
        using var exact = await SendRawAsync(rest, HttpMethod.Patch, route, $$"""{"components":[{{Text(2000)}},{{Text(2000)}}]}""");

        AssertError(tooLong, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(tooLong, "components")).Code);
        Assert.Equal(2, exact.RootElement.GetProperty("components").GetArrayLength());
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal(2, read.Components.Count);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:10")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchThatSetsTheFlagWithTooMuchText_Is50035AndTheMessageIsUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Content = "plain" }, cancellationToken: Ct);
        var route = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{sent.Id}");

        var tooLong = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            route,
            $$"""{"flags":32768,"content":null,"components":[{{Text(3000)}},{{Text(1001)}}]}"""
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(tooLong, "components")).Code);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal("plain", read.Content);
        Assert.False(read.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.Null(read.EditedAt);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_SharedClientThemeNextToComponentsV2_Is50035AtTheField()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        const string Theme = """{"colors":["5865F2"],"gradient_angle":0,"base_mix":50,"base_theme":1}""";

        var refused = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"flags":32768,"shared_client_theme":{{Theme}},"components":[{"type":10,"content":"v2"}]}"""
        );
        var withContent = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"flags":32768,"content":"x","shared_client_theme":{{Theme}},"components":[{"type":10,"content":"v2"}]}"""
        );

        AssertError(refused, HttpStatusCode.BadRequest, 50035);
        var error = Assert.Single(FieldErrors(refused, "shared_client_theme"));
        Assert.Equal(LegacyCode, error.Code);
        Assert.Equal("The field \"shared_client_theme\" cannot be used in a message with the IS_COMPONENTS_V2 flag.", error.Message);
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(withContent, "content")).Code);
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(withContent, "shared_client_theme")).Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, limit: 100).Value);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    public async Task SendRequest_SharedClientThemeNullOrOnALegacyMessage_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var nullTheme = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"shared_client_theme":null,"components":[{"type":10,"content":"v2"}]}"""
        );
        using var legacy = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"hi","shared_client_theme":{"colors":["5865F2"],"gradient_angle":0,"base_mix":50}}"""
        );

        Assert.Equal(JsonValueKind.Array, nullTheme.RootElement.GetProperty("components").ValueKind);
        Assert.Equal("hi", legacy.RootElement.GetProperty("content").GetString());
    }
}
