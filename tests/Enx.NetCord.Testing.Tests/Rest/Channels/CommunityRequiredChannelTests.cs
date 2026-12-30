using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// <c>50074</c> (ADR 0018, § 6), through the real NetCord <see cref="RestClient"/>: the bot cannot delete the rules channel or the community
/// updates channel of a <c>COMMUNITY</c> guild (<c>channel.mdx</c>, "Delete/Close Channel").
/// </summary>
public sealed class CommunityRequiredChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("50074")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task DeleteChannelAsync_RequiredByACommunityGuild_Returns50074AndKeepsTheChannel(bool rules, bool announcement)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community]);
        var channelId = announcement ? guild.AnnouncementChannel("notices").Id : guild.TextChannel("notices").Id;
        using var rest = discord.CreateRestClient();
        await SetRequiredAsync(rest, guild.Id, rules, channelId);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteChannelAsync(channelId, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.BadRequest, 50074), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("Cannot delete a channel required for Community guilds", exception.Error.Message);
        Assert.Equal(channelId, (await rest.GetChannelAsync(channelId, cancellationToken: Ct)).Id);
        var read = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        Assert.Equal(channelId, rules ? read.RulesChannelId : read.PublicUpdatesChannelId);
        await discord.Gateway.FlushAsync(Ct);
        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("CHANNEL_DELETE");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_OtherChannelsOfACommunityGuild_AreDeleted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community]);
        var rules = guild.TextChannel("rules");
        var system = guild.TextChannel("system");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildAsync(
            guild.Id,
            o =>
            {
                o.RulesChannelId = rules.Id;
                o.SystemChannelId = system.Id;
            },
            cancellationToken: Ct
        );

        var deleted = await rest.DeleteChannelAsync(system.Id, cancellationToken: Ct);

        Assert.Equal(system.Id, deleted.Id);
    }

    [Theory]
    [Parity("DELETE /channels/{channel_id}")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteChannelAsync_GuildWithoutCommunity_DeletesTheChannelAndClearsTheSetting(bool rules)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.News]);
        var channel = guild.TextChannel("notices");
        using var rest = discord.CreateRestClient();
        await SetRequiredAsync(rest, guild.Id, rules, channel.Id);

        await rest.DeleteChannelAsync(channel.Id, cancellationToken: Ct);

        var read = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        Assert.Null(rules ? read.RulesChannelId : read.PublicUpdatesChannelId);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_OnceTheSettingMovedOrTheFeatureLeft_DeletesTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community]);
        var first = guild.TextChannel("first");
        var second = guild.TextChannel("second");
        using var rest = discord.CreateRestClient();
        await SetRequiredAsync(rest, guild.Id, rules: true, first.Id);
        await SetRequiredAsync(rest, guild.Id, rules: true, second.Id);

        await rest.DeleteChannelAsync(first.Id, cancellationToken: Ct);
        guild.SetFeatures([]);
        await rest.DeleteChannelAsync(second.Id, cancellationToken: Ct);

        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("50013")]
    public async Task DeleteChannelAsync_RequiredChannelWithoutManageChannels_Returns50013()
    {
        // The rank of 50074 after the permission is a hypothesis.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            features: [GuildFeatures.Community],
            botPermissions: Permissions.ViewChannel | Permissions.ManageGuild
        );
        var rules = guild.TextChannel("rules");
        using var rest = discord.CreateRestClient();
        await SetRequiredAsync(rest, guild.Id, rules: true, rules.Id);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteChannelAsync(rules.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Forbidden, 50013), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("50001")]
    public async Task DeleteChannelAsync_RequiredChannelOfAGuildTheBotLeft_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community]);
        var rules = guild.TextChannel("rules");
        using var rest = discord.CreateRestClient();
        await SetRequiredAsync(rest, guild.Id, rules: true, rules.Id);
        guild.RemoveMember(discord.ApplicationId);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteChannelAsync(rules.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    public async Task DeleteChannel_FixtureCaller_IsNotSubjectToTheRule()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community]);
        var rules = guild.TextChannel("rules");
        using var rest = discord.CreateRestClient();
        await SetRequiredAsync(rest, guild.Id, rules: true, rules.Id);

        var deleted = discord.State.DeleteChannel(StateCaller.Fixture, rules.Id);

        Assert.True(deleted.IsSuccess);
    }

    private static async Task SetRequiredAsync(RestClient rest, ulong guildId, bool rules, ulong channelId) =>
        await rest.ModifyGuildAsync(
            guildId,
            o =>
            {
                if (rules)
                {
                    o.RulesChannelId = channelId;
                }
                else
                {
                    o.PublicUpdatesChannelId = channelId;
                }
            },
            cancellationToken: Ct
        );
}
