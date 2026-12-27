using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Guilds;

/// <summary>
/// The <c>features</c> of a guild (M4-REST-10, ADR 0018, § 1 and 2): given by the seed, replaced by <c>SetFeatures</c>, and returned by every
/// projection of the guild through the real NetCord clients.
/// </summary>
public sealed class GuildFeaturesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A name the fake does not interpret, to prove the set is open.
    private static readonly string[] Given = [GuildFeatures.News, "SOMETHING_NEW_2", GuildFeatures.Community];

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("PATCH /guilds/{guild_id}")]
    [Parity("GET /guilds/{guild_id}/preview")]
    [Parity("GET /users/@me/guilds")]
    public async Task GuildRoutes_SeededFeatures_ReturnThemInTheOrderGivenOnce()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [.. Given, GuildFeatures.News]);
        using var rest = discord.CreateRestClient();

        var read = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        var preview = await rest.GetGuildPreviewAsync(guild.Id, cancellationToken: Ct);
        var modified = await rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        var mine = await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct);

        Assert.Equal(Given, read.Features);
        Assert.Equal(Given, preview.Features);
        Assert.Equal(Given, modified.Features);
        Assert.Equal(Given, Assert.Single(mine).Features);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    public async Task GetGuildAsync_GuildWithoutFeatures_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        Assert.Empty((await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).Features);
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task GetInviteAsync_GuildWithFeatures_TheInviteGuildCarriesThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: Given);
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        var read = await rest.GetInviteAsync(created.Code, cancellationToken: Ct);

        Assert.Equal(Given, created.Guild!.Features);
        Assert.Equal(Given, read.Guild!.Features);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("GUILD_CREATE")]
    [Parity("GUILD_UPDATE")]
    public async Task SetFeatures_AnotherSet_ReplacesItAndSendsOneGuildUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.News]);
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
        var initial = client.Cache.Guilds[guild.Id].Features;
        var requests = discord.Recorded.Requests.Count;

        guild.SetFeatures([GuildFeatures.Community, "DISCOVERABLE", GuildFeatures.Community]);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([GuildFeatures.News], initial);
        Assert.Equal([GuildFeatures.Community, "DISCOVERABLE"], Assert.Single(updates).Features);
        Assert.Equal([GuildFeatures.Community, "DISCOVERABLE"], client.Cache.Guilds[guild.Id].Features);
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("GUILD_UPDATE");
        Assert.Equal(requests, discord.Recorded.Requests.Count);
        using var rest = discord.CreateRestClient();
        Assert.Equal([GuildFeatures.Community, "DISCOVERABLE"], (await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).Features);
    }

    [Fact]
    [Parity("GUILD_UPDATE")]
    public async Task SetFeatures_TheSameSetInAnotherOrderOrTwice_SendsNothingAndKeepsTheOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: Given);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.SetFeatures([.. Given.Reverse()]);
        guild.SetFeatures([.. Given, .. Given]);
        await discord.Gateway.FlushAsync(Ct);

        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("GUILD_UPDATE");
        using var rest = discord.CreateRestClient();
        Assert.Equal(Given, (await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).Features);
    }

    [Fact]
    [Parity("GUILD_UPDATE")]
    public async Task SetFeatures_EmptyList_RemovesThemAll()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: Given);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.SetFeatures([]);
        await discord.Gateway.FlushAsync(Ct);

        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("GUILD_UPDATE");
        Assert.Empty(client.Cache.Guilds[guild.Id].Features);
    }

    [Fact]
    [Parity("GUILD_UPDATE")]
    [Parity("GUILD_CREATE")]
    public async Task SetFeatures_GuildWithoutTheBot_SendsNothingUntilTheBotJoinsWithThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.SetFeatures(Given);
        await discord.Gateway.FlushAsync(Ct);
        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("GUILD_UPDATE");

        guild.Member(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(Given, client.Cache.Guilds[guild.Id].Features);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("field:guild-context")]
    public async Task InteractionGuild_GatewayTransport_CarriesTheFeaturesAtExecution(bool connected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        if (connected)
        {
            await client.StartAsync(cancellationToken: Ct);
            await discord.Gateway.WaitForReadyAsync(client, Ct);
        }

        guild.SetFeatures(Given);
        Interaction? received = null;
        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                interaction =>
                {
                    received = interaction;
                    return Task.CompletedTask;
                },
                new InteractionExecutionOptions { Transport = InteractionTransport.Gateway },
                Ct
            );

        Assert.Equal(Given, received!.Guild!.Features);
    }

    [Theory]
    [InlineData("")]
    [InlineData("community")]
    [InlineData("COMMUNITY ")]
    [InlineData("NEWS-2")]
    [InlineData("É")]
    [InlineData(null)]
    public async Task Features_MalformedName_ThrowArgumentExceptionAndWriteNothing(string? name)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.News]);

        var seeded = Assert.Throws<ArgumentException>(() => discord.Seed.Guild("Other", features: [GuildFeatures.Community, name!]));
        var replaced = Assert.Throws<ArgumentException>(() => guild.SetFeatures([name!]));

        Assert.Equal("features", seeded.ParamName);
        Assert.Equal("features", replaced.ParamName);
        Assert.StartsWith($"'{name}' is not a guild feature name", replaced.Message, StringComparison.Ordinal);
        using var rest = discord.CreateRestClient();
        Assert.Equal([GuildFeatures.News], (await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).Features);
        Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
    }

    [Fact]
    public async Task SetFeatures_NullList_ThrowsArgumentNullException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        Assert.Throws<ArgumentNullException>(() => guild.SetFeatures(null!));
    }

    [Fact]
    public async Task SetFeatures_DisposedFake_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.SetFeatures([GuildFeatures.News]));
    }

    [Fact]
    public async Task SetFeatures_GuildThatDoesNotExist_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var orphan = new SeededGuild(discord, 999, 1000);

        Assert.Throws<InvalidOperationException>(() => orphan.SetFeatures([GuildFeatures.News]));
    }
}
