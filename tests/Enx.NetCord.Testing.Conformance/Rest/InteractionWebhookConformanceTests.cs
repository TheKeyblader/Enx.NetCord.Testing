using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The token-scoped routes of an interaction (<c>/webhooks/{webhook_id}/{webhook_token}…</c> with the application ID, M2-03) driven through
/// the real NetCord <see cref="Interaction"/> aliases, after an initial response sent by the <c>Gateway</c> transport (a REST call), with every
/// request and response checked against the OpenAPI contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class InteractionWebhookConformanceTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string GetOriginalRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string DeleteOriginalRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string GetMessageRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string DeleteMessageRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(FakeDiscord Discord, Interaction Interaction)> RespondAsync(InteractionCallbackProperties callback)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        Interaction kept = null!;
        await discord.Interactions.SlashCommand("ping", alice, general.Id).ExecuteAsync(i =>
        {
            kept = i;
            return i.SendResponseAsync(callback, cancellationToken: Ct);
        }, cancellationToken: Ct);
        return (discord, kept);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task SendFollowupMessageAsync_AfterAResponse_ConformsToMessageResponse()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "more", Embeds = [new EmbedProperties { Title = "card" }] }, cancellationToken: Ct);

        Assert.Equal("more", followup.Content);
        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute);
    }

    // M2-05: the followup keeps its components, normalized as Discord answers them, and the edit replaces them; strict schema check.
    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(EditMessageRoute)]
    public async Task SendFollowupMessageAsync_WithComponents_ConformsWithItsComponents()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties
            {
                Content = "pick",
                Components = [new ActionRowProperties([new ButtonProperties("a", "A", ButtonStyle.Primary)]), new UserMenuProperties("who")],
            },
            cancellationToken: Ct);
        var edited = await interaction.ModifyFollowupMessageAsync(
            followup.Id, m => m.Components = [new ActionRowProperties([new ButtonProperties("b", "B", ButtonStyle.Danger) { Disabled = true }])], cancellationToken: Ct);

        Assert.Equal(2, followup.Components.Count);
        Assert.Single(edited.Components);
        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute, EditMessageRoute);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("10015")]
    public async Task SendFollowupMessageAsync_BeforeTheInitialResponse_Returns10015WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        await discord.Interactions.SlashCommand("ping", alice, general.Id).ExecuteAsync(async i =>
        {
            var early = await Assert.ThrowsAsync<RestException>(() => i.SendFollowupMessageAsync("early", cancellationToken: Ct));
            Assert.Equal(10015, early.Error!.Code);
        }, cancellationToken: Ct);

        ContractAssert.Conforms(discord, ExecuteRoute);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50027")]
    public async Task SendInteractionFollowupMessageAsync_TokenNeverIssued_Returns50027WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(
            () => rest.SendInteractionFollowupMessageAsync(discord.ApplicationId, "no-such-token", "hi", cancellationToken: Ct));

        Assert.Equal(50027, exception.Error!.Code);
        ContractAssert.Conforms(discord, ExecuteRoute);
    }

    [Fact]
    [Parity(GetOriginalRoute)]
    public async Task GetResponseAsync_AfterAResponse_ConformsToMessageResponse()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        var response = await interaction.GetResponseAsync(cancellationToken: Ct);

        Assert.Equal("pong", response.Content);
        ContractAssert.Conforms(discord, CallbackRoute, GetOriginalRoute);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    public async Task ModifyResponseAsync_AfterADefer_ConformsToMessageResponse()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.DeferredMessage());
        await using var _ = discord;

        var edited = await interaction.ModifyResponseAsync(m => m.Content = "ready", cancellationToken: Ct);

        Assert.Equal("ready", edited.Content);
        ContractAssert.Conforms(discord, CallbackRoute, EditOriginalRoute);
    }

    [Fact]
    [Parity(DeleteOriginalRoute)]
    [Parity(GetOriginalRoute)]
    [Parity("10008")]
    public async Task DeleteResponseAsync_ThenRead_Returns204Then10008()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        await interaction.DeleteResponseAsync(cancellationToken: Ct);
        var gone = await Assert.ThrowsAsync<RestException>(() => interaction.GetResponseAsync(cancellationToken: Ct));

        Assert.Equal(10008, gone.Error!.Code);
        ContractAssert.Conforms(discord, CallbackRoute, DeleteOriginalRoute, GetOriginalRoute);
    }

    [Fact]
    [Parity(GetMessageRoute)]
    [Parity(EditMessageRoute)]
    [Parity(DeleteMessageRoute)]
    public async Task FollowupMessageRoutes_GetModifyDelete_ConformToTheContract()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;
        var followup = await interaction.SendFollowupMessageAsync("draft", cancellationToken: Ct);

        Assert.Equal("draft", (await interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct)).Content);
        Assert.Equal("final", (await interaction.ModifyFollowupMessageAsync(followup.Id, m => m.Content = "final", cancellationToken: Ct)).Content);
        await interaction.DeleteFollowupMessageAsync(followup.Id, cancellationToken: Ct);

        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute, GetMessageRoute, EditMessageRoute, DeleteMessageRoute);
    }
}
