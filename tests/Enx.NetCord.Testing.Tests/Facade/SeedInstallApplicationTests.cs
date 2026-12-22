using System.Collections.Concurrent;
using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <c>SeededGuild.InstallApplication()</c> (M2-13F, amendment 04L of ADR 0004): the application is installed in a guild without its bot user,
/// which changes nothing the bot sees of the guild. What it opens (the guild command routes) is proved by <c>GuildCommandRouteTests</c>.
/// </summary>
public sealed class SeedInstallApplicationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task InstallApplication_GuildWithoutTheBot_RecordsNoRequestAndAllocatesNoId()
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var calls = ids.Calls;

        elsewhere.InstallApplication();

        Assert.Equal(calls, ids.Calls);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task InstallApplication_CalledTwice_PublishesTheFactOnce()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var subscription = discord.State.SubscribeGateway();

        elsewhere.InstallApplication();
        elsewhere.InstallApplication();

        Assert.Equal(elsewhere.Id, Assert.IsType<ApplicationInstalled>(Assert.Single(Drain(subscription))).GuildId);
    }

    [Fact]
    public async Task InstallApplication_GuildOfTheBot_DoesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var subscription = discord.State.SubscribeGateway();

        guild.InstallApplication();

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task InstallApplication_UnknownGuild_ThrowsAndPublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var stale = new SeededGuild(discord, 424242, ownerId: 1);
        using var subscription = discord.State.SubscribeGateway();

        var exception = Assert.Throws<InvalidOperationException>(stale.InstallApplication);

        Assert.Equal("Guild 424242 does not exist in this fake.", exception.Message);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task InstallApplication_DisposedFake_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(elsewhere.InstallApplication);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("GET /guilds/{guild_id}/channels")]
    [Parity("GET /channels/{channel_id}")]
    [Parity("GET /users/@me/guilds")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task InstallApplication_TheBotStillSeesTheGuildAsOneItIsNotIn()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var lobby = elsewhere.TextChannel("lobby");
        elsewhere.InstallApplication();
        using var rest = discord.CreateRestClient();

        // Hypothesis, to confirm (UR-135): outside its commands, the guild is seen as one without the bot.
        var guild = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildAsync(elsewhere.Id, cancellationToken: Ct));
        var channels = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelsAsync(elsewhere.Id, cancellationToken: Ct));
        var channel = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(lobby.Id, cancellationToken: Ct));

        AssertError(guild, HttpStatusCode.NotFound, 10004);
        AssertError(channels, HttpStatusCode.Forbidden, 50001);
        AssertError(channel, HttpStatusCode.Forbidden, 50001);
        Assert.Empty(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
    }

    [Fact]
    [Parity("READY")]
    [Parity("GUILD_CREATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task InstallApplication_GatewayClient_ReceivesNeitherTheGuildNorItsEvents()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var lobby = elsewhere.TextChannel("lobby");
        var alice = elsewhere.Member("alice");
        elsewhere.InstallApplication();
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        ReadyEventArgs? ready = null;
        var guilds = new ConcurrentQueue<GuildCreateEventArgs>();
        var messages = new ConcurrentQueue<Message>();
        client.Ready += args =>
        {
            ready = args;
            return default;
        };
        client.GuildCreate += args =>
        {
            guilds.Enqueue(args);
            return default;
        };
        client.MessageCreate += message =>
        {
            messages.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);
        var before = client.SequenceNumber;

        lobby.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(ready!.GuildIds);
        Assert.Empty(guilds);
        Assert.Empty(messages);
        Assert.Equal(before, client.SequenceNumber);
    }
}
