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
/// Components V2 on the channel routes (M2-06): the fields of the types 9 to 17 that the fake keeps and renders as Discord answers them,
/// the legacy fields a V2 message cannot have, the flag an edit sets, and who may set it.
/// </summary>
public sealed class ComponentsV2Tests
{
    private const string CreateRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const string LegacyCode = "MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2";

    private static void AssertLegacyField(RestException exception, string field)
    {
        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(exception, field)).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("component:9")]
    [Parity("component:10")]
    [Parity("component:11")]
    [Parity("component:12")]
    [Parity("component:13")]
    [Parity("component:14")]
    [Parity("component:17")]
    public async Task SendMessageAsync_ComponentsV2Layout_IsKeptWithTheFieldsDiscordAnswers()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var section = new ComponentSectionProperties(
            new ComponentSectionThumbnailProperties("https://example.com/cover.png") { Description = "cover", Spoiler = true }
        )
        {
            new TextDisplayProperties("# Title"),
            new TextDisplayProperties("body"),
        };
        var gallery = new MediaGalleryProperties([
            new("attachment://game.zip") { Description = "inside", Spoiler = true },
            new("https://example.com/b.png"),
        ]);
        var container = new ComponentContainerProperties([
            section,
            gallery,
            new FileDisplayProperties("attachment://game.zip"),
            new ComponentSeparatorProperties { Divider = false, Spacing = ComponentSeparatorSpacingSize.Large },
        ])
        {
            AccentColor = new Color(0x123456),
            Spoiler = true,
        };

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Flags = MessageFlags.IsComponentsV2,
                Attachments = [new AttachmentProperties("game.zip", new MemoryStream([1, 2, 3, 4]))],
                Components = [container, new ComponentSeparatorProperties(), new TextDisplayProperties("footer")],
            },
            cancellationToken: Ct
        );
        using var read = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{sent.Id}");

        Assert.NotEqual(0, read.RootElement.GetProperty("flags").GetInt32() & 32768);
        var components = read.RootElement.GetProperty("components");
        Assert.Equal(3, components.GetArrayLength());
        var attachment = read.RootElement.GetProperty("attachments")[0];

        // Container: ids in document order (a parent before its children), the optional fields as sent.
        var rendered = components[0];
        Assert.Equal(17, rendered.GetProperty("type").GetInt32());
        Assert.Equal(1, rendered.GetProperty("id").GetInt32());
        Assert.Equal(0x123456, rendered.GetProperty("accent_color").GetInt32());
        Assert.True(rendered.GetProperty("spoiler").GetBoolean());
        var children = rendered.GetProperty("components");
        Assert.Equal([2, 6, 7, 8], children.EnumerateArray().Select(child => child.GetProperty("id").GetInt32()));

        var renderedSection = children[0];
        Assert.Equal(9, renderedSection.GetProperty("type").GetInt32());
        Assert.Equal(
            ["# Title", "body"],
            renderedSection.GetProperty("components").EnumerateArray().Select(text => text.GetProperty("content").GetString())
        );
        var thumbnail = renderedSection.GetProperty("accessory");
        Assert.Equal(11, thumbnail.GetProperty("type").GetInt32());
        Assert.Equal("cover", thumbnail.GetProperty("description").GetString());
        Assert.True(thumbnail.GetProperty("spoiler").GetBoolean());
        var cover = thumbnail.GetProperty("media");
        Assert.Equal("https://example.com/cover.png", cover.GetProperty("url").GetString());
        Assert.Equal("https://example.com/cover.png", cover.GetProperty("proxy_url").GetString());
        Assert.False(string.IsNullOrEmpty(cover.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, cover.GetProperty("width").ValueKind);
        Assert.False(cover.TryGetProperty("attachment_id", out _));

        // Gallery: an attachment:// item resolves to the upload, an external one is kept; description null and spoiler false by default.
        var items = children[1].GetProperty("items");
        var uploaded = items[0].GetProperty("media");
        Assert.Equal(attachment.GetProperty("url").GetString(), uploaded.GetProperty("url").GetString());
        Assert.Equal(attachment.GetProperty("id").GetString(), uploaded.GetProperty("attachment_id").GetString());
        Assert.Equal("inside", items[0].GetProperty("description").GetString());
        Assert.True(items[0].GetProperty("spoiler").GetBoolean());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("description").ValueKind);
        Assert.False(items[1].GetProperty("spoiler").GetBoolean());

        // File: the API gives the name and the size of the attachment it names.
        var file = children[2];
        Assert.Equal(13, file.GetProperty("type").GetInt32());
        Assert.Equal("game.zip", file.GetProperty("name").GetString());
        Assert.Equal(4, file.GetProperty("size").GetInt32());
        Assert.False(file.GetProperty("spoiler").GetBoolean());
        Assert.Equal(attachment.GetProperty("id").GetString(), file.GetProperty("file").GetProperty("attachment_id").GetString());

        // Separator: sent values kept; its defaults are a divider and a small spacing.
        Assert.False(children[3].GetProperty("divider").GetBoolean());
        Assert.Equal(2, children[3].GetProperty("spacing").GetInt32());
        Assert.True(components[1].GetProperty("divider").GetBoolean());
        Assert.Equal(1, components[1].GetProperty("spacing").GetInt32());

        // Every media item has its own ID.
        var ids = new[] { cover, uploaded, items[1].GetProperty("media"), file.GetProperty("file") }
            .Select(media => media.GetProperty("id").GetString())
            .ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:11")]
    [Parity("component:12")]
    [Parity("component:14")]
    [Parity("component:17")]
    public async Task SendMessageAsync_BooleansAndSpacingSentAsOtherSpellings_AreRenderedAsRealBooleansAndIntegers()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"components":[{"type":17,"spoiler":1,"accent_color":"123","components":[{"type":14,"divider":"false","spacing":"2"},{"type":12,"items":[{"media":{"url":"https://example.com/a.png"},"spoiler":"true"}]},{"type":9,"components":[{"type":10,"content":"x"}],"accessory":{"type":11,"spoiler":1,"media":{"url":"https://example.com/a.png"}}}]}]}"""
        );

        var container = created.RootElement.GetProperty("components")[0];
        var children = container.GetProperty("components");
        Assert.Equal(JsonValueKind.True, container.GetProperty("spoiler").ValueKind);
        Assert.Equal(JsonValueKind.Number, container.GetProperty("accent_color").ValueKind);
        Assert.Equal(123, container.GetProperty("accent_color").GetInt32());
        Assert.Equal(JsonValueKind.False, children[0].GetProperty("divider").ValueKind);
        Assert.Equal(JsonValueKind.Number, children[0].GetProperty("spacing").ValueKind);
        Assert.Equal(2, children[0].GetProperty("spacing").GetInt32());
        Assert.Equal(JsonValueKind.True, children[1].GetProperty("items")[0].GetProperty("spoiler").ValueKind);
        Assert.Equal(JsonValueKind.True, children[2].GetProperty("accessory").GetProperty("spoiler").ValueKind);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:11")]
    [Parity("component:13")]
    public async Task SendMessageAsync_ThumbnailWithoutOptionalFieldsAndUnknownAttachment_GetsTheDefaults()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"components":[{"type":9,"components":[{"type":10,"content":"x"}],"accessory":{"type":11,"size":4,"media":{"url":"https://example.com/a.png","width":9}}},{"type":13,"file":{"url":"attachment://nothing.txt"},"name":"x","size":5}]}"""
        );

        var components = created.RootElement.GetProperty("components");
        var thumbnail = components[0].GetProperty("accessory");
        Assert.Equal(JsonValueKind.Null, thumbnail.GetProperty("description").ValueKind);
        Assert.False(thumbnail.GetProperty("spoiler").GetBoolean());

        // Only the url is settable (reference.mdx), and the thumbnail "size" is not in the response schema.
        Assert.False(thumbnail.TryGetProperty("size", out _));
        Assert.Equal(JsonValueKind.Null, thumbnail.GetProperty("media").GetProperty("width").ValueKind);

        // An attachment the message does not have stays as sent (hypothesis, as for the embeds) and the file has no name or size of its own.
        var file = components[1];
        Assert.Equal("attachment://nothing.txt", file.GetProperty("file").GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, file.GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, file.GetProperty("size").ValueKind);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_ComponentsV2WithContentEmbedsAPollOrStickers_Is50035AtEachField()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var text = new TextDisplayProperties("v2");

        var content = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Content = "legacy",
                    Components = [text],
                },
                cancellationToken: Ct
            )
        );
        var embeds = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Embeds = [new EmbedProperties { Title = "legacy" }],
                    Components = [text],
                },
                cancellationToken: Ct
            )
        );
        var poll = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Poll = new MessagePollProperties(
                        new MessagePollMediaProperties { Text = "q" },
                        [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "a" })]
                    ),
                    Components = [text],
                },
                cancellationToken: Ct
            )
        );
        var stickers = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"sticker_ids":["1"],"components":[{"type":10,"content":"v2"}]}"""
        );
        var several = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"content":"a","embeds":[{"title":"b"}],"components":[{"type":10,"content":"v2"}]}"""
        );

        AssertLegacyField(content, "content");
        AssertLegacyField(embeds, "embeds");
        AssertLegacyField(poll, "poll");
        AssertLegacyField(stickers, "sticker_ids");
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(several, "content")).Code);
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(several, "embeds")).Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, limit: 100).Value);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    public async Task SendMessageAsync_EmptyLegacyFieldsNextToComponentsV2_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"flags":32768,"content":"","embeds":[],"sticker_ids":[],"poll":null,"components":[{"type":10,"content":"v2"}]}"""
        );

        Assert.Equal("v2", created.RootElement.GetProperty("components")[0].GetProperty("content").GetString());
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_ComponentsV2Fields_AreRefusedAtTheirPath()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        async Task<RestException> SendAsync(string components) =>
            await SendRawFailingAsync(
                rest,
                HttpMethod.Post,
                $"/channels/{general.Id}/messages",
                $$"""{"flags":32768,"components":{{components}}}"""
            );

        var noMedia = await SendAsync("""[{"type":9,"components":[{"type":10,"content":"x"}],"accessory":{"type":11}}]""");
        var emptyGallery = await SendAsync("""[{"type":12,"items":[]}]""");
        var externalFile = await SendAsync("""[{"type":13,"file":{"url":"https://example.com/a.zip"}}]""");
        var spacing = await SendAsync("""[{"type":14,"spacing":3}]""");
        var sameId = await SendAsync("""[{"type":10,"id":4,"content":"a"},{"type":14,"id":4}]""");

        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(noMedia, "components", "0", "accessory", "media")).Code);
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(emptyGallery, "components", "0", "items")).Code);
        Assert.Equal(
            "FILE_COMPONENT_ATTACHMENT_REFERENCE_REQUIRED",
            Assert.Single(FieldErrors(externalFile, "components", "0", "file", "url")).Code
        );
        Assert.Equal("ENUM_TYPE_COERCE", Assert.Single(FieldErrors(spacing, "components", "0", "spacing")).Code);
        Assert.Equal("COMPONENT_ID_DUPLICATED", Assert.Single(FieldErrors(sameId, "components", "1", "id")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_StringMenuWithDuplicateValuesOrTooManyValues_Is50035()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var duplicated = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Content = "x",
                    Components = [new StringMenuProperties("menu", [new("A", "same"), new("B", "same")])],
                },
                cancellationToken: Ct
            )
        );
        var tooMany = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Content = "x",
                    Components = [new StringMenuProperties("menu", [new("A", "a"), new("B", "b")]) { MaxValues = 3 }],
                },
                cancellationToken: Ct
            )
        );
        var defaults = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { Content = "x", Components = [new UserMenuProperties("users") { DefaultValues = [1, 2] }] },
                cancellationToken: Ct
            )
        );
        var accepted = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "x",
                Components = [new UserMenuProperties("users") { MaxValues = 2, DefaultValues = [1, 2] }],
            },
            cancellationToken: Ct
        );

        Assert.Equal(
            "SELECT_COMPONENT_OPTION_VALUE_DUPLICATED",
            Assert.Single(FieldErrors(duplicated, "components", "0", "components", "0", "options", "1", "value")).Code
        );
        Assert.Equal(
            "SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS",
            Assert.Single(FieldErrors(tooMany, "components", "0", "components", "0", "max_values")).Code
        );
        Assert.Equal(
            "SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE",
            Assert.Single(FieldErrors(defaults, "components", "0", "components", "0", "default_values")).Code
        );
        Assert.Single(accepted.Components);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendMessageAsync_MinValuesWithoutMaxValuesOrABadDefaultValueItem_Is50035()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        // max_values defaults to 1 (PAR-INT-09). NetCord writes neither bound unless the bot sets it.
        foreach (
            IMessageComponentProperties menu in new IMessageComponentProperties[]
            {
                new StringMenuProperties("string", [new("A", "a"), new("B", "b")]) { MinValues = 2 },
                new UserMenuProperties("user") { MinValues = 2 },
                new RoleMenuProperties("role") { MinValues = 2 },
                new MentionableMenuProperties("mentionable") { MinValues = 2 },
                new ChannelMenuProperties("channel") { MinValues = 2 },
            }
        )
        {
            var exception = await Assert.ThrowsAsync<RestException>(() =>
                rest.SendMessageAsync(general.Id, new MessageProperties { Components = [menu] }, cancellationToken: Ct)
            );

            Assert.Equal(
                "SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES",
                Assert.Single(FieldErrors(exception, "components", "0", "components", "0", "min_values")).Code
            );
        }

        // NetCord writes the type of a default value itself: only a raw request can send a wrong one (PAR-INT-07).
        var bad = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"components":[{"type":1,"components":[{"type":5,"custom_id":"m","default_values":[{"id":"1","type":"role"}]}]}]}"""
        );

        Assert.Equal(
            "BASE_TYPE_CHOICES",
            Assert.Single(FieldErrors(bad, "components", "0", "components", "0", "default_values", "0", "type")).Code
        );

        var accepted = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Components =
                [
                    new MentionableMenuProperties("mentionable")
                    {
                        MaxValues = 2,
                        DefaultValues = [new(1, MentionableValueType.User), new(2, MentionableValueType.Role)],
                    },
                ],
            },
            cancellationToken: Ct
        );

        Assert.Single(accepted.Components);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchThatSetsTheFlagWithoutClearingContentEmbedsOrAPoll_Is50035AndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "Panel",
                Embeds = [new EmbedProperties { Title = "t" }],
                Components = [new ActionRowProperties([new ButtonProperties("a", "A", ButtonStyle.Primary)])],
            },
            cancellationToken: Ct
        );
        var poll = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Poll = new MessagePollProperties(
                    new MessagePollMediaProperties { Text = "q" },
                    [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "a" })]
                ),
            },
            cancellationToken: Ct
        );
        var route = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{sent.Id}");
        var pollRoute = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{poll.Id}");

        var flagOnly = await SendRawFailingAsync(rest, HttpMethod.Patch, route, """{"flags":32768}""");
        var contentOnly = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":32768,"content":null,"components":[{"type":10,"content":"v2"}]}"""
        );
        var contentSent = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":32768,"content":"still","embeds":[],"components":[{"type":10,"content":"v2"}]}"""
        );
        var stickers = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":32768,"content":null,"embeds":[],"sticker_ids":["1"],"components":[{"type":10,"content":"v2"}]}"""
        );
        var pollMessage = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            pollRoute,
            """{"flags":32768,"components":[{"type":10,"content":"v2"}]}"""
        );

        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(flagOnly, "content")).Code);
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(flagOnly, "embeds")).Code);
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(contentOnly, "embeds")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(contentOnly, "content"));
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(contentSent, "content")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(contentSent, "embeds"));
        AssertLegacyField(stickers, "sticker_ids");
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(pollMessage, "poll")).Code);

        // Refused edits changed nothing: the message keeps its content, its embed, its row and no V2 flag.
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal("Panel", read.Content);
        Assert.Single(read.Embeds);
        Assert.False(read.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.Null(read.EditedAt);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    public async Task SendRequest_PatchThatSetsTheFlagAndResetsTheLegacyFields_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Embeds = [new EmbedProperties { Title = "t" }] },
            cancellationToken: Ct
        );
        var route = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{sent.Id}");

        using var edited = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":32768,"content":null,"embeds":[],"components":[{"type":10,"content":"v2"}]}"""
        );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(32768, edited.RootElement.GetProperty("flags").GetInt32() & 32768);
        Assert.Equal(string.Empty, read.Content);
        Assert.Empty(read.Embeds);
        Assert.True(read.Flags.HasFlag(MessageFlags.IsComponentsV2));

        // Now a V2 message: its content cannot come back.
        var content = await SendRawFailingAsync(rest, HttpMethod.Patch, route, """{"content":"back"}""");
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(content, "content")).Code);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50005")]
    public async Task SendRequest_PatchThatSetsTheFlagOnAnotherAuthorsMessage_Is50005ButSuppressEmbedsIsStillAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hi", alice);
        using var rest = discord.CreateRestClient();
        var route = FormattableStringFactory.Create($"/channels/{general.Id}/messages/{message}");

        var refused = await SendRawFailingAsync(rest, HttpMethod.Patch, route, """{"flags":32768}""");
        using var suppressed = await SendRawAsync(rest, HttpMethod.Patch, route, """{"flags":4}""");

        AssertError(refused, HttpStatusCode.Forbidden, 50005);
        Assert.Equal(4, suppressed.RootElement.GetProperty("flags").GetInt32() & 4);
        Assert.False(((discord.State.FindMessage(general.Id, message)?.Flags ?? 0) & 32768) != 0);
    }
}
