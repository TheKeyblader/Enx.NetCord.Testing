using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The structure check of the components of a message (M2-05B, <c>ComponentValidation</c>) on the token-scoped routes: the callbacks that carry a
/// message (<c>4</c>, <c>5</c>, <c>7</c>), the followups and <c>@original</c>. The same reader as the channel routes, so the same refusals at the
/// same paths, under <c>data</c> for a callback; a refused response leaves the interaction answerable.
/// </summary>
public sealed class InteractionComponentValidationTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    private static ButtonProperties Confirm(string customId = "confirm") => new(customId, "Confirm", ButtonStyle.Success);

    private static IMessageComponentProperties[] SixRows() =>
        [.. Enumerable.Range(0, 6).Select(i => (IMessageComponentProperties)Row(Confirm($"b{i}")))];

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static void AssertRefused(RestException exception, string code, params string[] path)
    {
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
        Assert.Equal(code, Assert.Single(FieldErrors(exception, path)).Code);
    }

    private static (FakeDiscord Discord, ulong Channel, ulong Alice) Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        return (discord, general.Id, guild.Member("alice"));
    }

    // Runs a slash command whose handler sends an initial response, and keeps the NetCord interaction for the token routes.
    private static async Task<(InteractionResult Result, Interaction Interaction)> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        string content = "pong"
    )
    {
        Interaction kept = null!;
        var result = await discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(InteractionCallback.Message(content), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        return (result, kept);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_ChannelMessageWithSixActionRows_Is50035AndTheInteractionStaysAnswerable()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.Message(new InteractionMessageProperties { Content = "x", Components = SixRows() }),
                            cancellationToken: Ct
                        )
                    );
                    await i.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "ok", Components = [Row(Confirm())] }),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "BASE_TYPE_MAX_LENGTH", "data", "components");
        Assert.Equal("ok", result.Response!.Content);
        Assert.Single(result.Response.Components);
    }

    /// <summary>A type written as a string, a spelling the reader takes for any integer, is kept as the integer NetCord reads.</summary>
    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:1")]
    [Parity("component:2")]
    public async Task SendRequest_ChannelMessageWithTypesWrittenAsStrings_KeepsThemAsIntegers()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    using var body = Json(
                        """{"type":4,"data":{"components":[{"type":"1","components":[{"type":"2","style":1,"label":"A","custom_id":"a"}]}]}}"""
                    );
                    await rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var row = Assert.IsType<ActionRow>(Assert.Single(result.Response!.Components));
        var button = Assert.IsType<Button>(Assert.Single(row.Components));
        Assert.Equal((1, 2, "a"), (row.Id, button.Id, button.CustomId));
    }

    /// <summary>
    /// Without <c>flags</c> the state judges the top level: it reads a type written as a string as phase 1 does (hypothesis: UR-098).
    /// </summary>
    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("component:1")]
    [Parity("component:2")]
    public async Task SendRequest_PatchWithoutFlagsWithTypesWrittenAsStrings_ReplacesTheComponents()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel);
        using var body = Json("""{"components":[{"type":"1","components":[{"type":"2","style":1,"label":"A","custom_id":"a"}]}]}""");

        await rest.SendRequestAsync(
            HttpMethod.Patch,
            body,
            $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/@original",
            cancellationToken: Ct
        );

        var response = discord.Interactions.GetResult(first.InteractionId).Response!;
        var row = Assert.IsType<ActionRow>(Assert.Single(response.Components));
        Assert.Equal("a", Assert.IsType<Button>(Assert.Single(row.Components)).CustomId);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_ChannelMessageWithDuplicateAndMissingFields_GathersTheErrorsUnderData()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        RestException? refused = null;

        await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    using var body = Json(
                        """{"type":4,"data":{"content":"x","components":[{"type":1,"components":[{"type":2,"style":1,"custom_id":"a"},{"type":2,"style":1,"custom_id":"a"},{"type":2,"style":5}]}]}}"""
                    );
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        Assert.Equal(
            "COMPONENT_CUSTOM_ID_DUPLICATED",
            Assert.Single(FieldErrors(refused!, "data", "components", "0", "components", "1", "custom_id")).Code
        );
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(refused!, "data", "components", "0", "components", "2", "url")).Code);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:5")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_DeferredMessageDataWithInvalidComponents_Is50035()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        RestException? refused = null;

        await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    using var body = Json("""{"type":5,"data":{"components":[{"type":10,"content":"x"}]}}""");
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "UNION_TYPE_CHOICES", "data", "components", "0", "type");
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:validation")]
    public async Task SendResponseAsync_ComponentsV2Message_AcceptsATextDisplayAndAContainer()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Flags = MessageFlags.IsComponentsV2,
                                Components =
                                [
                                    new TextDisplayProperties("title"),
                                    new ComponentContainerProperties([new TextDisplayProperties("inside"), Row(Confirm())]),
                                ],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Equal(2, result.Response!.Components.Count);
        Assert.True(result.Response.Flags.HasFlag(MessageFlags.IsComponentsV2));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_UpdateMessageWithInvalidComponents_Is50035AndTheMessageIsUnchanged()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await Tests.Interactions.ComponentInteractionTests.PanelAsync(discord, alice, channel, Row(Confirm()));
        RestException? refused = null;

        await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.ModifyMessage(m =>
                            {
                                m.Content = "changed";
                                m.Components = [Row(Confirm("same"), Confirm("same"))];
                            }),
                            cancellationToken: Ct
                        )
                    );
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "COMPONENT_CUSTOM_ID_DUPLICATED", "data", "components", "0", "components", "1", "custom_id");
        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.Equal("Panel", read.Content);
        Assert.Equal(
            "confirm",
            Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(Assert.Single(read.Components)).Components)).CustomId
        );
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    [Parity("50035")]
    public async Task SendRequest_UpdateMessageListingAnUnknownAttachmentId_Is50035UnderDataAndTheMessageIsUnchanged()
    {
        // Extrapolated from the edit of a channel message, observed on Discord (UR-011, step 4.d).
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await Tests.Interactions.ComponentInteractionTests.PanelAsync(discord, alice, channel, Row(Confirm()));
        RestException? refused = null;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    using var body = Json("""{"type":7,"data":{"content":"changed","attachments":[{"id":"424242"}]}}""");
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct)
                    );
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "ATTACHMENT_NOT_FOUND", "data", "attachments", "0");
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((400, 50035), ((int)rejected.StatusCode, rejected.ErrorCode));
        Assert.Equal("Panel", (await rest.GetMessageAsync(channel, panel, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendFollowupMessageAsync_SixActionRows_Is50035AndNoFollowupIsCreated()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.SendFollowupMessageAsync(
                new InteractionMessageProperties { Content = "x", Components = SixRows() },
                cancellationToken: Ct
            )
        );

        AssertRefused(exception, "BASE_TYPE_MAX_LENGTH", "components");
        Assert.Empty(discord.Interactions.GetResult(first.InteractionId).Followups);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("component:validation")]
    public async Task SendFollowupMessageAsync_ValidComponentsAndComponentsV2_AreAccepted()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel);

        var legacy = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties
            {
                Content = "panel",
                Components = [Row(Confirm(), new LinkButtonProperties("https://example.com", "Docs"))],
            },
            cancellationToken: Ct
        );
        var v2 = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties("hello")] },
            cancellationToken: Ct
        );

        Assert.Single(legacy.Components);
        Assert.Single(v2.Components);
        Assert.Equal(2, discord.Interactions.GetResult(first.InteractionId).Followups.Count);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task ModifyResponseAsync_InvalidComponents_Is50035AndTheOriginalIsUnchanged()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.ModifyResponseAsync(
                o =>
                {
                    o.Content = "changed";
                    o.Components = [Row(new ButtonProperties(new string('a', 101), "x", ButtonStyle.Primary))];
                },
                cancellationToken: Ct
            )
        );

        AssertRefused(exception, "BASE_TYPE_BAD_LENGTH", "components", "0", "components", "0", "custom_id");
        Assert.Equal("pong", discord.Interactions.GetResult(first.InteractionId).Response!.Content);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("component:validation")]
    public async Task ModifyResponseAsync_ValidComponents_ReplacesTheOnesOfTheOriginal()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel);

        var edited = await interaction.ModifyResponseAsync(o => o.Components = [Row(Confirm())], cancellationToken: Ct);

        Assert.Single(edited.Components);
        Assert.Single(discord.Interactions.GetResult(first.InteractionId).Response!.Components);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithComponentsV2FlagAndAButtonAtTheTopLevel_Is50035OnBothEditRoutes()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel);
        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "more" },
            cancellationToken: Ct
        );
        const string Body = """{"flags":32768,"components":[{"type":2,"style":1,"custom_id":"a"}]}""";

        async Task<RestException> PatchAsync(FormattableString route)
        {
            using var body = Json(Body);
            return await Assert.ThrowsAsync<RestException>(() =>
                rest.SendRequestAsync(HttpMethod.Patch, body, route, cancellationToken: Ct)
            );
        }

        var original = await PatchAsync($"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/@original");
        var message = await PatchAsync($"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/{followup.Id}");

        AssertRefused(original, "UNION_TYPE_CHOICES", "components", "0", "type");
        AssertRefused(message, "UNION_TYPE_CHOICES", "components", "0", "type");
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_FollowupWithATextDisplayAtTheTopLevelOfALegacyMessage_Is50035()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel);
        using var body = Json("""{"content":"x","components":[{"type":10,"content":"hello"}]}""");

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, body, $"/webhooks/{discord.ApplicationId}/{interaction.Token}", cancellationToken: Ct)
        );

        AssertRefused(exception, "UNION_TYPE_CHOICES", "components", "0", "type");
    }

    // ----- The top level an edit without flags is judged on, by the state with the stored flag (M2-05D) -----------------------------

    private static async Task<RestException> RawFailingAsync(RestClient rest, HttpMethod method, string route, string json)
    {
        using var body = Json(json);
        return await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(method, body, FormattableStringFactory.Create(route), cancellationToken: Ct)
        );
    }

    private static async Task<JsonDocument> RawAsync(RestClient rest, HttpMethod method, string route, string json)
    {
        using var body = Json(json);
        var bytes = await rest.SendRequestAsync(method, body, FormattableStringFactory.Create(route), cancellationToken: Ct);
        return JsonDocument.Parse(bytes);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_UpdateMessageOfALegacyMessageWithSixRowsOrATextDisplay_Is50035AndTheMessageIsUnchanged()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await Tests.Interactions.ComponentInteractionTests.PanelAsync(discord, alice, channel, Row(Confirm()));
        RestException? sixRows = null;
        RestException? text = null;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    sixRows = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Components = SixRows()), cancellationToken: Ct)
                    );
                    text = await RawFailingAsync(
                        rest,
                        HttpMethod.Post,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        """{"type":7,"data":{"components":[{"type":10,"content":"hello"}]}}"""
                    );
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertRefused(sixRows!, "BASE_TYPE_MAX_LENGTH", "data", "components");
        AssertRefused(text!, "UNION_TYPE_CHOICES", "data", "components", "0", "type");

        // Both refusals were decided by the state: status and code come from the catalog (InteractionCallbackRefusals.StatusOf).
        Assert.Equal([(400, 50035), (400, 50035)], result.RejectedCallbacks.Select(r => ((int)r.StatusCode, r.ErrorCode)));
        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.Equal(
            "confirm",
            Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(Assert.Single(read.Components)).Components)).CustomId
        );
        Assert.Null(read.EditedAt);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    [Parity("component:validation")]
    public async Task SendResponseAsync_UpdateMessageOfAComponentsV2Message_JudgesTheV2RulesAndKeepsTheFlag()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var created = await discord
            .Interactions.SlashCommand("panel", alice, channel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Flags = MessageFlags.IsComponentsV2,
                                Components = [new ComponentContainerProperties([new TextDisplayProperties("inside"), Row(Confirm())])],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        var panel = created.Response!.Id;

        // No flags in data: a text display is allowed at the top level of a stored Components V2 message, and the flag stays.
        var updated = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    using var body = Json("""{"type":7,"data":{"components":[{"type":10,"content":"updated"}]}}""");
                    await rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.True(read.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.Equal("updated", Assert.IsType<TextDisplay>(Assert.Single(read.Components)).Content);
        Assert.Empty(updated.RejectedCallbacks);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithoutFlagsOfALegacyMessage_JudgesTheLegacyTopLevelOnBothEditRoutes()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel);
        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "more" },
            cancellationToken: Ct
        );
        var sixRows = string.Join(
            ",",
            Enumerable.Range(0, 6).Select(i => $$"""{"type":1,"components":[{"type":2,"style":1,"custom_id":"b{{i}}"}]}""")
        );
        var original = $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/@original";
        var message = $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/{followup.Id}";

        var originalRows = await RawFailingAsync(rest, HttpMethod.Patch, original, $$"""{"components":[{{sixRows}}]}""");
        var originalText = await RawFailingAsync(rest, HttpMethod.Patch, original, """{"components":[{"type":10,"content":"hello"}]}""");
        var messageRows = await RawFailingAsync(rest, HttpMethod.Patch, message, $$"""{"components":[{{sixRows}}]}""");
        var messageText = await RawFailingAsync(rest, HttpMethod.Patch, message, """{"components":[{"type":10,"content":"hello"}]}""");

        AssertRefused(originalRows, "BASE_TYPE_MAX_LENGTH", "components");
        AssertRefused(originalText, "UNION_TYPE_CHOICES", "components", "0", "type");
        AssertRefused(messageRows, "BASE_TYPE_MAX_LENGTH", "components");
        AssertRefused(messageText, "UNION_TYPE_CHOICES", "components", "0", "type");
        var result = discord.Interactions.GetResult(first.InteractionId);
        Assert.Equal("pong", result.Response!.Content);
        Assert.Empty(result.Response.Components);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [Parity("component:validation")]
    [Parity("callback:5")]
    public async Task SendRequest_PatchThatSetsTheComponentsV2Flag_MakesTheMessageV2ForTheNextEdits()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        Interaction kept = null!;
        var first = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        var original = $"/webhooks/{discord.ApplicationId}/{kept.Token}/messages/@original";

        // "You must do that with the edit original response endpoint" (receiving-and-responding.mdx): the flag is set by the edit, then kept.
        using var set = await RawAsync(rest, HttpMethod.Patch, original, """{"flags":32768,"components":[{"type":10,"content":"v2"}]}""");
        using var next = await RawAsync(
            rest,
            HttpMethod.Patch,
            original,
            """{"components":[{"type":10,"content":"still v2"},{"type":10,"content":"two"}]}"""
        );
        var button = await RawFailingAsync(rest, HttpMethod.Patch, original, """{"components":[{"type":2,"style":1,"custom_id":"a"}]}""");

        Assert.Equal(32768, set.RootElement.GetProperty("flags").GetInt32() & 32768);
        Assert.Equal(2, next.RootElement.GetProperty("components").GetArrayLength());
        Assert.Equal(32768, next.RootElement.GetProperty("flags").GetInt32() & 32768);
        AssertRefused(button, "UNION_TYPE_CHOICES", "components", "0", "type");
        Assert.True(discord.Interactions.GetResult(first.InteractionId).Response!.Flags.HasFlag(MessageFlags.IsComponentsV2));
    }

    // ----- Components V2: the legacy fields (M2-06) -------------------------------------------------------------------------------

    private const string LegacyCode = "MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2";

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_ComponentsV2WithContentOrEmbeds_Is50035UnderDataAndAnotherResponseIsAccepted()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        RestException? content = null;
        RestException? embeds = null;

        var result = await discord
            .Interactions.SlashCommand("panel", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    content = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.Message(
                                new InteractionMessageProperties
                                {
                                    Flags = MessageFlags.IsComponentsV2,
                                    Content = "legacy",
                                    Components = [new TextDisplayProperties("v2")],
                                }
                            ),
                            cancellationToken: Ct
                        )
                    );
                    embeds = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.Message(
                                new InteractionMessageProperties
                                {
                                    Flags = MessageFlags.IsComponentsV2,
                                    Embeds = [new EmbedProperties { Title = "legacy" }],
                                    Components = [new TextDisplayProperties("v2")],
                                }
                            ),
                            cancellationToken: Ct
                        )
                    );
                    await i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Flags = MessageFlags.IsComponentsV2,
                                Components =
                                [
                                    new ComponentSectionProperties(new ComponentSectionThumbnailProperties("https://example.com/a.png"))
                                    {
                                        new TextDisplayProperties("v2"),
                                    },
                                ],
                            }
                        ),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        AssertRefused(content!, LegacyCode, "data", "content");
        AssertRefused(embeds!, LegacyCode, "data", "embeds");
        Assert.Equal(2, result.RejectedCallbacks.Count);
        var section = Assert.IsType<ComponentSection>(Assert.Single(result.Response!.Components));
        Assert.Equal("https://example.com/a.png", Assert.IsType<Thumbnail>(section.Accessory).Media.Url);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendFollowupMessageAsync_ComponentsV2WithContent_Is50035AndNothingIsCreated()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.SendFollowupMessageAsync(
                new InteractionMessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Content = "legacy",
                    Components = [new TextDisplayProperties("v2")],
                },
                cancellationToken: Ct
            )
        );

        AssertRefused(exception, LegacyCode, "content");
        Assert.Empty(discord.Interactions.GetResult(first.InteractionId).Followups);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchThatSetsTheFlagOnAMessageWithContent_Is50035UntilTheContentIsReset()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel);
        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "more" },
            cancellationToken: Ct
        );
        var original = $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/@original";
        var message = $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/{followup.Id}";
        const string Components = "\"components\":[{\"type\":10,\"content\":\"v2\"}]";

        var originalRefused = await RawFailingAsync(rest, HttpMethod.Patch, original, "{\"flags\":32768," + Components + "}");
        var messageRefused = await RawFailingAsync(
            rest,
            HttpMethod.Patch,
            message,
            "{\"flags\":32768,\"content\":\"still\"," + Components + "}"
        );
        var flagOnly = await RawFailingAsync(rest, HttpMethod.Patch, original, """{"flags":32768}""");

        AssertRefused(originalRefused, LegacyCode, "content");
        AssertRefused(messageRefused, LegacyCode, "content");
        AssertRefused(flagOnly, LegacyCode, "content");
        var result = discord.Interactions.GetResult(first.InteractionId);
        Assert.Equal("pong", result.Response!.Content);
        Assert.False(result.Response.Flags.HasFlag(MessageFlags.IsComponentsV2));

        using var reset = await RawAsync(rest, HttpMethod.Patch, original, "{\"flags\":32768,\"content\":null," + Components + "}");
        Assert.Equal(32768, reset.RootElement.GetProperty("flags").GetInt32() & 32768);
        Assert.Equal(string.Empty, reset.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    [Parity("component:validation")]
    [Parity("40060")]
    public async Task SendResponseAsync_UpdateMessageAsV2WithContentOnAnAcknowledgedInteraction_Is40060BeforeTheLegacyFields()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await Tests.Interactions.ComponentInteractionTests.PanelAsync(discord, alice, channel, Row(Confirm()));
        RestException? late = null;

        await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                    late = await RawFailingAsync(
                        rest,
                        HttpMethod.Post,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        """{"type":7,"data":{"flags":32768,"content":"legacy","components":[{"type":10,"content":"v2"}]}}"""
                    );
                },
                cancellationToken: Ct
            );

        Assert.Equal(HttpStatusCode.BadRequest, late!.StatusCode);
        Assert.Equal(40060, late.Error!.Code);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [Parity("component:validation")]
    [Parity("10008")]
    [Parity("50027")]
    public async Task SendRequest_PatchAsV2WithContentOnAnUnknownTokenOrMessage_IsTheRouteErrorBeforeTheLegacyFields()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel);
        const string Body = """{"flags":32768,"content":"legacy","components":[{"type":10,"content":"v2"}]}""";

        var badToken = await RawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/webhooks/{discord.ApplicationId}/not-a-token/messages/@original",
            Body
        );
        var unknownMessage = await RawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/{ulong.MaxValue / 2}",
            Body
        );

        Assert.Equal(401, (int)badToken.StatusCode);
        Assert.Equal(50027, badToken.Error!.Code);
        Assert.Equal(HttpStatusCode.NotFound, unknownMessage.StatusCode);
        Assert.Equal(10008, unknownMessage.Error!.Code);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_UpdateMessageThatSetsTheFlagOnAMessageWithContent_Is50035AndTheMessageIsUnchanged()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await Tests.Interactions.ComponentInteractionTests.PanelAsync(discord, alice, channel, Row(Confirm()));
        RestException? refused = null;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await RawFailingAsync(
                        rest,
                        HttpMethod.Post,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        """{"type":7,"data":{"flags":32768,"components":[{"type":10,"content":"v2"}]}}"""
                    );
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, LegacyCode, "data", "content");
        Assert.Single(result.RejectedCallbacks);
        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.False(read.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.Null(read.EditedAt);
    }
}
