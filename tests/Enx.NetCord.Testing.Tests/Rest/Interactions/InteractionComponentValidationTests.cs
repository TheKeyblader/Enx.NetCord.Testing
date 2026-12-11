using System.Net;
using System.Text;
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

    private static IMessageComponentProperties[] SixRows() => [.. Enumerable.Range(0, 6).Select(i => (IMessageComponentProperties)Row(Confirm($"b{i}")))];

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
    private static async Task<(InteractionResult Result, Interaction Interaction)> RespondAsync(FakeDiscord discord, ulong user, ulong channel, string content = "pong")
    {
        Interaction kept = null!;
        var result = await discord.Interactions.SlashCommand("ping", user, channel).ExecuteAsync(i =>
        {
            kept = i;
            return i.SendResponseAsync(InteractionCallback.Message(content), cancellationToken: Ct);
        }, cancellationToken: Ct);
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

        var result = await discord.Interactions.SlashCommand("ping", alice, channel).ExecuteAsync(
            async i =>
            {
                refused = await Assert.ThrowsAsync<RestException>(
                    () => i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties { Content = "x", Components = SixRows() }), cancellationToken: Ct));
                await i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties { Content = "ok", Components = [Row(Confirm())] }), cancellationToken: Ct);
            },
            cancellationToken: Ct);

        AssertRefused(refused!, "BASE_TYPE_MAX_LENGTH", "data", "components");
        Assert.Equal("ok", result.Response!.Content);
        Assert.Single(result.Response.Components);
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

        await discord.Interactions.SlashCommand("ping", alice, channel).ExecuteAsync(
            async i =>
            {
                using var body = Json("""{"type":4,"data":{"content":"x","components":[{"type":1,"components":[{"type":2,"style":1,"custom_id":"a"},{"type":2,"style":1,"custom_id":"a"},{"type":2,"style":5}]}]}}""");
                refused = await Assert.ThrowsAsync<RestException>(
                    () => rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct));
            },
            cancellationToken: Ct);

        Assert.Equal("COMPONENT_CUSTOM_ID_DUPLICATED", Assert.Single(FieldErrors(refused!, "data", "components", "0", "components", "1", "custom_id")).Code);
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

        await discord.Interactions.SlashCommand("ping", alice, channel).ExecuteAsync(
            async i =>
            {
                using var body = Json("""{"type":5,"data":{"components":[{"type":10,"content":"x"}]}}""");
                refused = await Assert.ThrowsAsync<RestException>(
                    () => rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct));
            },
            cancellationToken: Ct);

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

        var result = await discord.Interactions.SlashCommand("ping", alice, channel).ExecuteAsync(
            i => i.SendResponseAsync(
                InteractionCallback.Message(new InteractionMessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Components = [new TextDisplayProperties("title"), new ComponentContainerProperties([new TextDisplayProperties("inside"), Row(Confirm())])],
                }),
                cancellationToken: Ct),
            cancellationToken: Ct);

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

        await discord.Interactions.Button("confirm", alice, panel).ExecuteAsync(
            async i =>
            {
                refused = await Assert.ThrowsAsync<RestException>(
                    () => i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                        {
                            m.Content = "changed";
                            m.Components = [Row(Confirm("same"), Confirm("same"))];
                        }),
                        cancellationToken: Ct));
                await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
            },
            cancellationToken: Ct);

        AssertRefused(refused!, "COMPONENT_CUSTOM_ID_DUPLICATED", "data", "components", "0", "components", "1", "custom_id");
        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.Equal("Panel", read.Content);
        Assert.Equal("confirm", Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(Assert.Single(read.Components)).Components)).CustomId);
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

        var exception = await Assert.ThrowsAsync<RestException>(
            () => interaction.SendFollowupMessageAsync(new InteractionMessageProperties { Content = "x", Components = SixRows() }, cancellationToken: Ct));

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
            new InteractionMessageProperties { Content = "panel", Components = [Row(Confirm(), new LinkButtonProperties("https://example.com", "Docs"))] }, cancellationToken: Ct);
        var v2 = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties("hello")] }, cancellationToken: Ct);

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

        var exception = await Assert.ThrowsAsync<RestException>(
            () => interaction.ModifyResponseAsync(
                o =>
                {
                    o.Content = "changed";
                    o.Components = [Row(new ButtonProperties(new string('a', 101), "x", ButtonStyle.Primary))];
                },
                cancellationToken: Ct));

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
        var followup = await interaction.SendFollowupMessageAsync(new InteractionMessageProperties { Content = "more" }, cancellationToken: Ct);
        const string Body = """{"flags":32768,"components":[{"type":2,"style":1,"custom_id":"a"}]}""";

        async Task<RestException> PatchAsync(FormattableString route)
        {
            using var body = Json(Body);
            return await Assert.ThrowsAsync<RestException>(() => rest.SendRequestAsync(HttpMethod.Patch, body, route, cancellationToken: Ct));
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

        var exception = await Assert.ThrowsAsync<RestException>(
            () => rest.SendRequestAsync(HttpMethod.Post, body, $"/webhooks/{discord.ApplicationId}/{interaction.Token}", cancellationToken: Ct));

        AssertRefused(exception, "UNION_TYPE_CHOICES", "components", "0", "type");
    }
}
