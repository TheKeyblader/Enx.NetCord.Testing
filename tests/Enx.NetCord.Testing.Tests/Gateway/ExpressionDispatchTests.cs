using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Emojis.EmojisTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03E: <c>GUILD_EMOJIS_UPDATE</c> and <c>GUILD_STICKERS_UPDATE</c> translated from <c>GuildEmojisUpdated</c> and
/// <c>GuildStickersUpdated</c>, received by the real NetCord <see cref="GatewayClient"/> under <c>GUILD_EXPRESSIONS</c>. One event per
/// mutation and the absence of <c>user</c> are hypotheses, to be confirmed (UR-081); the whole list is documented.
/// </summary>
public sealed class ExpressionDispatchTests
{
    private const GatewayIntents Expressions = GatewayIntents.Guilds | GatewayIntents.GuildEmojisAndStickers;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("GUILD_EMOJIS_UPDATE")]
    public async Task EmojiRoutes_CreateRenameDelete_EachSendsTheWholeListAndUpdatesTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var wave = guild.Emoji("wave");
        using var client = discord.CreateGatewayClient(new() { Intents = Expressions });
        var updates = ObserveEmojis(client);
        await StartAsync(discord, client);

        var party = (
            await client.Rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties("party", PngImage), cancellationToken: Ct)
        ).Id;
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([wave, party], client.Cache.Guilds[guild.Id].Emojis.Keys.Order());

        await client.Rest.ModifyGuildEmojiAsync(guild.Id, wave, o => o.Name = "hello", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("hello", client.Cache.Guilds[guild.Id].Emojis[wave].Name);

        await client.Rest.DeleteGuildEmojiAsync(guild.Id, wave, cancellationToken: Ct);
        await client.Rest.DeleteGuildEmojiAsync(guild.Id, party, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        // The list of the last deletion is empty, not absent: the cache is emptied too.
        Assert.Equal(["party wave", "hello party", "party", ""], updates.Select(NamesOf));
        Assert.All(updates, update => Assert.Equal(guild.Id, update.GuildId));
        Assert.Empty(client.Cache.Guilds[guild.Id].Emojis);
    }

    [Fact, Parity("GUILD_STICKERS_UPDATE")]
    public async Task StickerRoutes_CreateRenameDelete_EachSendsTheWholeListAndUpdatesTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var wave = guild.Sticker("wave");
        using var client = discord.CreateGatewayClient(new() { Intents = Expressions });
        var updates = ObserveStickers(client);
        await StartAsync(discord, client);

        var party = (
            await client.Rest.CreateGuildStickerAsync(
                guild.Id,
                new GuildStickerProperties(new AttachmentProperties("party", new MemoryStream(Png)), StickerFormat.Png, ["hello"]),
                cancellationToken: Ct
            )
        ).Id;
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([wave, party], client.Cache.Guilds[guild.Id].Stickers.Keys.Order());

        await client.Rest.ModifyGuildStickerAsync(guild.Id, wave, o => o.Name = "hello", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("hello", client.Cache.Guilds[guild.Id].Stickers[wave].Name);

        await client.Rest.DeleteGuildStickerAsync(guild.Id, wave, cancellationToken: Ct);
        await client.Rest.DeleteGuildStickerAsync(guild.Id, party, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["party wave", "hello party", "party", ""], updates.Select(NamesOf));
        Assert.All(updates, update => Assert.Equal(guild.Id, update.GuildId));
        Assert.Empty(client.Cache.Guilds[guild.Id].Stickers);
    }

    [Fact, Parity("GUILD_EMOJIS_UPDATE"), Parity("GUILD_STICKERS_UPDATE")]
    public async Task Seed_EmojiAndSticker_RawShapesAreThoseOfTheGuildObjectWithoutUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        var wave = guild.Emoji("wave", options: new() { Roles = [mods] });
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildEmojisAndStickers);

        var party = guild.Emoji("party", options: new() { Animated = true, Available = false });
        var emojis = await ReceiveDispatchAsync(connection, "GUILD_EMOJIS_UPDATE");
        var sticker = guild.Sticker("hello", options: new() { Description = "A wave", Tags = "hi" });
        var stickers = await ReceiveDispatchAsync(connection, "GUILD_STICKERS_UPDATE");

        Assert.Equal(
            $$"""{"guild_id":"{{guild.Id}}","emojis":["""
                + $$"""{"id":"{{wave}}","name":"wave","roles":["{{mods}}"],"require_colons":true,"managed":false,"animated":false,"available":true},"""
                + $$"""{"id":"{{party}}","name":"party","roles":[],"require_colons":true,"managed":false,"animated":true,"available":false}]}""",
            emojis.GetRawText()
        );
        Assert.Equal(
            $$"""{"guild_id":"{{guild.Id}}","stickers":["""
                + $$"""{"id":"{{sticker}}","name":"hello","tags":"hi","type":2,"format_type":1,"description":"A wave","available":true,"guild_id":"{{guild.Id}}"}]}""",
            stickers.GetRawText()
        );
    }

    [Fact, Parity("GUILD_EMOJIS_UPDATE"), Parity("GUILD_STICKERS_UPDATE"), Parity("intents-filter")]
    public async Task Seed_WithoutGuildExpressionsIntent_NothingIsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.AllNonPrivileged & ~GatewayIntents.GuildEmojisAndStickers }
        );
        await StartAsync(discord, client);
        var before = client.SequenceNumber;

        guild.Emoji("wave");
        guild.Sticker("hello");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, client.SequenceNumber);
        Assert.Empty(client.Cache.Guilds[guild.Id].Emojis);
        Assert.Empty(client.Cache.Guilds[guild.Id].Stickers);
    }

    [Fact, Parity("GUILD_EMOJIS_UPDATE"), Parity("GUILD_STICKERS_UPDATE"), Parity("membership-filter")]
    public async Task Seed_GuildWithoutTheBotOrApplicationEmoji_NothingIsReceived()
    {
        // Discord has no event for the emojis of an application.
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = discord.CreateGatewayClient(new() { Intents = Expressions });
        await StartAsync(discord, client);
        var before = client.SequenceNumber;

        elsewhere.Emoji("wave");
        elsewhere.Sticker("hello");
        discord.Seed.ApplicationEmoji("app");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("GUILD_EMOJIS_UPDATE"), Parity("GUILD_STICKERS_UPDATE")]
    public async Task Modify_NothingChanges_NothingIsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var emoji = guild.Emoji("wave");
        var sticker = guild.Sticker("hello");
        using var client = discord.CreateGatewayClient(new() { Intents = Expressions });
        await StartAsync(discord, client);
        var before = client.SequenceNumber;

        await client.Rest.ModifyGuildEmojiAsync(guild.Id, emoji, o => o.Name = "wave", cancellationToken: Ct);
        await client.Rest.ModifyGuildStickerAsync(guild.Id, sticker, o => o.Name = "hello", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("GUILD_EMOJIS_UPDATE"), Parity("GUILD_ROLE_DELETE"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task DeleteGuildRole_RestrictingAnEmoji_MemberUpdateThenRoleDeleteAndNoEmojisUpdate()
    {
        // No GUILD_EMOJIS_UPDATE for a deleted role (ADR 0017, § 3): hypothesis, to be confirmed (UR-081). The next one no longer lists it.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var mods = guild.Role("mods");
        guild.SetMemberRoles(alice, [mods]);
        var wave = guild.Emoji("wave", options: new() { Roles = [mods] });
        using var client = discord.CreateGatewayClient(new() { Intents = Expressions | GatewayIntents.GuildUsers });
        await StartAsync(discord, client);
        var mark = discord.Recorded.GatewayFrames.Count;

        await client.Rest.DeleteGuildRoleAsync(guild.Id, mods, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["GUILD_MEMBER_UPDATE", "GUILD_ROLE_DELETE"], EventsAfter(discord, mark));
        Assert.Equal([mods], client.Cache.Guilds[guild.Id].Emojis[wave].AllowedRoles!);

        guild.Emoji("party");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["GUILD_MEMBER_UPDATE", "GUILD_ROLE_DELETE", "GUILD_EMOJIS_UPDATE"], EventsAfter(discord, mark));
        Assert.Empty(client.Cache.Guilds[guild.Id].Emojis[wave].AllowedRoles!);
    }

    private static IEnumerable<string?> EventsAfter(FakeDiscord discord, int mark) =>
        discord.Recorded.GatewayFrames.Skip(mark).Where(frame => frame.EventName is not null).Select(frame => frame.EventName);

    private static async Task StartAsync(FakeDiscord discord, GatewayClient client)
    {
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
    }

    private static ConcurrentQueue<GuildEmojisUpdateEventArgs> ObserveEmojis(GatewayClient client)
    {
        var updates = new ConcurrentQueue<GuildEmojisUpdateEventArgs>();
        client.GuildEmojisUpdate += args =>
        {
            updates.Enqueue(args);
            return default;
        };
        return updates;
    }

    private static ConcurrentQueue<GuildStickersUpdateEventArgs> ObserveStickers(GatewayClient client)
    {
        var updates = new ConcurrentQueue<GuildStickersUpdateEventArgs>();
        client.GuildStickersUpdate += args =>
        {
            updates.Enqueue(args);
            return default;
        };
        return updates;
    }

    // Sorted: NetCord gives a dictionary, whose order is not that of the payload.
    private static string NamesOf(GuildEmojisUpdateEventArgs args) =>
        string.Join(' ', args.Emojis.Values.Select(emoji => emoji.Name).Order(StringComparer.Ordinal));

    private static string NamesOf(GuildStickersUpdateEventArgs args) =>
        string.Join(' ', args.Stickers.Values.Select(sticker => sticker.Name).Order(StringComparer.Ordinal));
}
