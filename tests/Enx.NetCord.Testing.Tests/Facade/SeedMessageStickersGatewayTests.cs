using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>What a connected bot receives when the seed sends a message with stickers (M1-06G, amendment 04Q of ADR 0004).</summary>
public sealed class SeedMessageStickersGatewayTests
{
    private const GatewayIntents Intents =
        GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages | GatewayIntents.MessageContent;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(GatewayClient Client, ConcurrentQueue<Message> Created)> ConnectAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = Intents });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return (client, created);
    }

    // Hypothesis (UR-184): the sticker of another guild, and a sticker in a DM, arrive as those of the guild do.
    [Theory]
    [InlineData("guild")]
    [InlineData("other-guild")]
    [InlineData("dm")]
    [Parity("MESSAGE_CREATE")]
    public async Task Message_StickerByAnotherUser_DispatchesMessageCreateWithItsStickerItem(string kind)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var source = kind == "other-guild" ? discord.Seed.Guild("Other", withBot: false) : guild;
        var sticker = source.Sticker("wave", options: new() { Format = StickerFormat.Gif });
        var dm = discord.Seed.DMChannel(alice);
        var (client, created) = await ConnectAsync(discord);
        using var disposable = client;

        var id =
            kind == "dm"
                ? dm.Message(string.Empty, alice, options: new() { StickerIds = [sticker] })
                : general.Message(string.Empty, alice, options: new() { StickerIds = [sticker] });
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal(id, message.Id);
        var item = Assert.Single(message.Stickers);
        Assert.Equal((sticker, "wave", StickerFormat.Gif), (item.Id, item.Name, item.Format));
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("MESSAGE_CREATE")]
    public async Task Message_StickerInAGuildWithoutTheBot_DispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        var (client, created) = await ConnectAsync(discord);
        using var disposable = client;

        general.Message("hi", alice, options: new() { StickerIds = [sticker] });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(created);
        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("MESSAGE_CREATE");
    }

    // The example of amendment 04Q.
    [Fact]
    [Parity("MESSAGE_CREATE")]
    public async Task SeedMessage_WithAStickerOfAnotherUser_ReachesTheBotAsStickerItems()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice, wave) = (guild.TextChannel("general"), guild.Member("alice"), guild.Sticker("wave"));
        var dm = discord.Seed.DMChannel(alice);
        var (client, seen) = await ConnectAsync(discord);
        using var disposable = client;

        general.Message("", alice, options: new() { StickerIds = [wave] }); // a sticker alone, with no content
        dm.Message("hi", alice, options: new() { StickerIds = [wave] }); // a user also sends it in a DM
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(2, seen.Count);
        Assert.All(seen, message => Assert.Equal(wave, Assert.Single(message.Stickers).Id));
        Assert.Throws<InvalidOperationException>(() => // the bot sends only the stickers of the guild of the channel
            dm.Message("hi", discord.ApplicationId, options: new() { StickerIds = [wave] })
        );
    }
}
