using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The token routes of an interaction only a user installation authorizes (M2-13B; ADR 0007, amendment 07D, § 4): five created followups, then
/// <c>40094</c> (UR-126), and a response the bot only reaches through the token (UR-127).
/// </summary>
public sealed class UserInstallWebhookRouteTests
{
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string GetOriginalRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/@original";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, ulong Channel, ulong Alice) Seed(bool withBot)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", withBot: withBot);
        return (discord, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    private static async Task<(ulong Id, Interaction Interaction)> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        InteractionCallbackProperties callback,
        bool userInstall = true
    )
    {
        Interaction kept = null!;
        var request = discord.Interactions.SlashCommand("ping", user, channel);
        var result = await (userInstall ? request.WithUserInstall() : request).ExecuteAsync(
            i =>
            {
                kept = i;
                return i.SendResponseAsync(callback, cancellationToken: Ct);
            },
            cancellationToken: Ct
        );
        return (result.InteractionId, kept);
    }

    private static async Task AssertLimitReachedAsync(Interaction interaction)
    {
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            interaction.SendFollowupMessageAsync("one too many", cancellationToken: Ct)
        );
        Assert.Equal((HttpStatusCode.BadRequest, 40094), (refused.StatusCode, refused.Error!.Code));
        Assert.Equal("This interaction has hit the maximum number of follow up messages", refused.Error.Message);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    [Parity("40094")]
    public async Task SendFollowupMessageAsync_SixthWithAUserInstallationAlone_Returns40094()
    {
        var (discord, channel, alice) = Seed(withBot: false);
        await using var _ = discord;
        var (id, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"));
        for (var n = 1; n <= 5; n++)
        {
            await interaction.SendFollowupMessageAsync($"followup {n}", cancellationToken: Ct);
        }

        await AssertLimitReachedAsync(interaction);

        // The refusal is not one of the initial response; the other routes of the token stay open.
        await interaction.ModifyResponseAsync(m => m.Content = "edited", cancellationToken: Ct);
        var result = discord.Interactions.GetResult(id);
        Assert.Equal(5, result.Followups.Count);
        Assert.Equal("edited", result.Response!.Content);
        Assert.Empty(result.RejectedCallbacks);
        Assert.Single(result.Requests, r => r.StatusCode == HttpStatusCode.BadRequest);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    [Parity("40094")]
    public async Task SendFollowupMessageAsync_DeletedFollowup_StillCounts()
    {
        var (discord, channel, alice) = Seed(withBot: false);
        await using var _ = discord;
        var (_, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"));
        for (var n = 1; n <= 5; n++)
        {
            var followup = await interaction.SendFollowupMessageAsync($"followup {n}", cancellationToken: Ct);
            await interaction.DeleteFollowupMessageAsync(followup.Id, cancellationToken: Ct);
        }

        await AssertLimitReachedAsync(interaction);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followup-after-defer")]
    [Parity("40094")]
    public async Task SendFollowupMessageAsync_FirstAfterADefer_DoesNotCount()
    {
        var (discord, channel, alice) = Seed(withBot: false);
        await using var _ = discord;
        var (id, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.DeferredMessage());
        await interaction.SendFollowupMessageAsync("completes the response", cancellationToken: Ct);
        for (var n = 1; n <= 5; n++)
        {
            await interaction.SendFollowupMessageAsync($"followup {n}", cancellationToken: Ct);
        }

        await AssertLimitReachedAsync(interaction);

        Assert.Equal("completes the response", discord.Interactions.GetResult(id).Response!.Content);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    public async Task SendFollowupMessageAsync_WithTheGuildInstallation_HasNoLimit()
    {
        var (discord, channel, alice) = Seed(withBot: true);
        await using var _ = discord;
        var (id, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"));

        for (var n = 1; n <= 7; n++)
        {
            await interaction.SendFollowupMessageAsync($"followup {n}", cancellationToken: Ct);
        }

        Assert.Equal(7, discord.Interactions.GetResult(id).Followups.Count);
    }

    [Fact]
    [Parity(GetOriginalRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("50001")]
    public async Task GetMessageAsync_ResponseInAGuildWithoutTheBot_IsOnlyReachedThroughTheToken()
    {
        var (discord, channel, alice) = Seed(withBot: false);
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (id, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"));
        var response = discord.Interactions.GetResult(id).Response!;

        var refused = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(channel, response.Id, cancellationToken: Ct));
        var original = await interaction.GetResponseAsync(cancellationToken: Ct);

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (refused.StatusCode, refused.Error!.Code));
        Assert.Equal((response.Id, "pong"), (original.Id, original.Content));
    }

    // ----- private channel without the bot (M2-13G, ADR 0014, amendment 14B; to confirm, UR-139) --------------------------------

    private static (FakeDiscord Discord, ulong Channel, ulong Alice) SeedPrivate(bool group)
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var channel = group ? discord.Seed.GroupDMChannel([alice, bob], withBot: false) : discord.Seed.DMChannelBetween(alice, bob);
        return (discord, channel.Id, alice);
    }

    [Theory]
    [Parity(GetOriginalRoute)]
    [Parity(ExecuteRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("50001")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetMessageAsync_MessagesInAPrivateChannelWithoutTheBot_AreOnlyReachedThroughTheToken(bool group)
    {
        var (discord, channel, alice) = SeedPrivate(group);
        await using var disposal = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"));
        var followup = await interaction.SendFollowupMessageAsync("again", cancellationToken: Ct);

        var original = await interaction.GetResponseAsync(cancellationToken: Ct);
        var read = await interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct);

        Assert.Equal(("pong", "again"), (original.Content, read.Content));
        foreach (var message in new[] { original, read })
        {
            Assert.Equal(discord.ApplicationId, message.Author.Id);
            Assert.Equal(
                new KeyValuePair<ApplicationIntegrationType, ulong>(ApplicationIntegrationType.UserInstall, alice),
                Assert.Single(message.InteractionMetadata!.AuthorizingIntegrationOwners)
            );
            var refused = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(channel, message.Id, cancellationToken: Ct));
            Assert.Equal((HttpStatusCode.Forbidden, 50001), (refused.StatusCode, refused.Error!.Code));
        }

        await interaction.ModifyResponseAsync(m => m.Content = "edited", cancellationToken: Ct);
        await interaction.DeleteFollowupMessageAsync(followup.Id, cancellationToken: Ct);
        Assert.Equal("edited", (await interaction.GetResponseAsync(cancellationToken: Ct)).Content);
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    [Parity("40094")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendFollowupMessageAsync_SixthInAPrivateChannelWithoutTheBot_Returns40094(bool group)
    {
        var (discord, channel, alice) = SeedPrivate(group);
        await using var disposal = discord;
        var (id, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"));
        for (var n = 1; n <= 5; n++)
        {
            await interaction.SendFollowupMessageAsync($"followup {n}", cancellationToken: Ct);
        }

        await AssertLimitReachedAsync(interaction);

        Assert.Equal(5, discord.Interactions.GetResult(id).Followups.Count);
    }

    // ----- application installed without its bot user (M2-13F, ADR 0004, amendment 04L) ----------------------------------------

    private static (FakeDiscord Discord, ulong Guild, ulong Channel, ulong Alice) SeedInstalled()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Installed", withBot: false);
        guild.InstallApplication();
        return (discord, guild.Id, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendFollowupMessageAsync_ApplicationInstalledWithoutTheBot_HasNoLimit(bool userInstall)
    {
        var (discord, _, channel, alice) = SeedInstalled();
        await using var disposal = discord;
        var (id, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"), userInstall);

        for (var n = 1; n <= 6; n++)
        {
            await interaction.SendFollowupMessageAsync($"followup {n}", cancellationToken: Ct);
        }

        Assert.Equal(6, discord.Interactions.GetResult(id).Followups.Count);
    }

    [Fact]
    [Parity(GetOriginalRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("50001")]
    public async Task GetMessageAsync_ResponseWhereTheApplicationIsInstalledWithoutTheBot_IsOnlyReachedThroughTheToken()
    {
        var (discord, guild, channel, alice) = SeedInstalled();
        await using var disposal = discord;
        using var rest = discord.CreateRestClient();
        var (id, interaction) = await RespondAsync(discord, alice, channel, InteractionCallback.Message("pong"), userInstall: false);
        var response = discord.Interactions.GetResult(id).Response!;

        var refused = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(channel, response.Id, cancellationToken: Ct));
        var original = await interaction.GetResponseAsync(cancellationToken: Ct);

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (refused.StatusCode, refused.Error!.Code));
        Assert.Equal(response.Id, original.Id);
        Assert.Equal(
            new KeyValuePair<ApplicationIntegrationType, ulong>(ApplicationIntegrationType.GuildInstall, guild),
            Assert.Single(original.InteractionMetadata!.AuthorizingIntegrationOwners)
        );
    }
}
