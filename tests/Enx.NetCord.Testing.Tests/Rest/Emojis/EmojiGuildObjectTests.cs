using System.Collections.Concurrent;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Emojis;

/// <summary>The <c>emojis</c> of the guild object: <c>GET /guilds/{guild_id}</c>, its preview, <c>GUILD_CREATE</c> and <c>GUILD_UPDATE</c>.</summary>
public sealed class EmojiGuildObjectTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("GET /guilds/{guild_id}/preview")]
    public async Task GetGuildAndPreview_SeededEmojis_CarryThemWithoutTheirUser()
    {
        // `user` absent from the nested lists: hypothesis (UR-081).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var wave = guild.Emoji("wave");
        var party = guild.Emoji("party", options: new() { Animated = true });
        using var rest = discord.CreateRestClient();

        var read = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        var preview = await rest.GetGuildPreviewAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal([wave, party], read.Emojis.Keys.Order());
        Assert.Equal([wave, party], preview.Emojis.Keys.Order());
        Assert.True(read.Emojis[party].Animated);
        Assert.All(discord.Recorded.Requests, request =>
        {
            var emojis = request.ResponseBody!.Value.GetProperty("emojis");
            Assert.Equal(["wave", "party"], emojis.EnumerateArray().Select(e => e.GetProperty("name").GetString()));
            Assert.All(emojis.EnumerateArray(), e => Assert.False(e.TryGetProperty("user", out _)));
        });
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("GET /guilds/{guild_id}/preview")]
    public async Task GetGuildAndPreview_SeededStickers_CarryThemWithoutTheirUser()
    {
        // `user` absent from the nested lists: hypothesis (UR-081).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var wave = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();

        var read = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        var preview = await rest.GetGuildPreviewAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal([wave], read.Stickers.Keys);
        Assert.Equal([wave], preview.Stickers.Keys);
        Assert.All(discord.Recorded.Requests, request =>
        {
            var sticker = Assert.Single(request.ResponseBody!.Value.GetProperty("stickers").EnumerateArray());
            Assert.False(sticker.TryGetProperty("user", out _));
        });
    }

    [Fact]
    [Parity("GUILD_CREATE")]
    [Parity("GUILD_UPDATE")]
    public async Task GatewayGuild_SeededEmojis_ReachTheNetCordCacheAndSurviveAGuildUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var wave = guild.Emoji("wave");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updates = new ConcurrentQueue<Guild>();
        client.GuildUpdate += updated =>
        {
            updates.Enqueue(updated);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);
        var initial = client.Cache.Guilds[guild.Id].Emojis.Keys.ToArray();

        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([wave], initial);
        Assert.Equal([wave], Assert.Single(updates).Emojis.Keys);
        Assert.Equal([wave], client.Cache.Guilds[guild.Id].Emojis.Keys);
    }

    [Fact]
    public async Task GatewayPump_EmojiFacts_ArePassedOverAndTheFollowingEventsStillArrive()
    {
        // GUILD_EMOJIS_UPDATE is M3-03E: until then the two facts have no dispatch.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var roles = new ConcurrentQueue<ulong>();
        client.RoleCreate += args =>
        {
            roles.Enqueue(args.Id);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.Emoji("wave");
        discord.Seed.ApplicationEmoji("app");
        var role = guild.Role("after");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([role], roles);
    }
}
