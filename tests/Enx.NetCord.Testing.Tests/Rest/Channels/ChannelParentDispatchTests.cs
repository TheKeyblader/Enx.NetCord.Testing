using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>What the Gateway of the bot receives after <c>PATCH /channels/{channel_id}</c> moves a channel under a category.</summary>
public sealed class ChannelParentDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_MoveIntoACategory_ChannelUpdateThenCategoryUpdate()
    {
        // UR-009 (observed 2026-12-10, twice): the moved channel, then the category it moved into.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var archive = guild.Category("Archive");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updated = new ConcurrentQueue<IGuildChannel>();
        client.GuildChannelUpdate += channel =>
        {
            updated.Enqueue(channel);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(general.Id, o => o.ParentId = archive.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([general.Id, archive.Id], updated.Select(c => c.Id));
        Assert.Equal(archive.Id, Assert.IsType<TextGuildChannel>(updated.First()).ParentId);
        Assert.IsType<CategoryGuildChannel>(updated.Last());
        var cached = client.Cache.Guilds[guild.Id].Channels[general.Id];
        Assert.Equal(archive.Id, Assert.IsType<TextGuildChannel>(cached).ParentId);
    }
}
