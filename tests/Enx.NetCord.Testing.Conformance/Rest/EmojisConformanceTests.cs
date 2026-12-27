using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Emoji routes (M4-REST-04A) driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI
/// contract in strict mode, and the guild objects that carry emojis.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class EmojisConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    public async Task GetGuildEmojisAsync_SeededEmojis_ConformsToEmojiResponseList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Moderators");
        guild.Emoji("wave");
        guild.Emoji("party", options: new() { Animated = true, Roles = [role] });
        using var rest = discord.CreateRestClient();

        var emojis = await rest.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal(2, emojis.Count);
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/emojis");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    [Parity("50001")]
    public async Task GetGuildEmojisAsync_GuildWithoutTheBot_Returns50001WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildEmojisAsync(elsewhere.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/emojis");
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/emojis")]
    [Parity("GET /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("PATCH /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("DELETE /guilds/{guild_id}/emojis/{emoji_id}")]
    public async Task GuildEmojiLifecycle_CreateGetModifyDelete_Conforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildEmojiAsync(
            guild.Id,
            new GuildEmojiProperties("wave", new ImageProperties(ImageFormat.Gif, "GIF89a"u8.ToArray())),
            cancellationToken: Ct
        );
        var read = await rest.GetGuildEmojiAsync(guild.Id, created.Id, cancellationToken: Ct);
        var modified = await rest.ModifyGuildEmojiAsync(guild.Id, created.Id, o => o.AllowedRoles = [role], cancellationToken: Ct);
        await rest.DeleteGuildEmojiAsync(guild.Id, created.Id, cancellationToken: Ct);
        await Assert.ThrowsAsync<RestException>(() => rest.GetGuildEmojiAsync(guild.Id, created.Id, cancellationToken: Ct));

        Assert.True(read.Animated);
        Assert.Equal([role], modified.AllowedRoles!);
        ContractAssert.Conforms(discord, "POST /guilds/{guild_id}/emojis");
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/emojis/{emoji_id}");
        ContractAssert.Conforms(discord, "PATCH /guilds/{guild_id}/emojis/{emoji_id}");
        ContractAssert.Conforms(discord, "DELETE /guilds/{guild_id}/emojis/{emoji_id}");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/emojis")]
    [Parity("POST /applications/{application_id}/emojis")]
    [Parity("GET /applications/{application_id}/emojis/{emoji_id}")]
    [Parity("PATCH /applications/{application_id}/emojis/{emoji_id}")]
    [Parity("DELETE /applications/{application_id}/emojis/{emoji_id}")]
    public async Task ApplicationEmojiLifecycle_CreateListGetModifyDelete_Conforms()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateApplicationEmojiAsync(
            discord.ApplicationId,
            new ApplicationEmojiProperties("wave", new ImageProperties(ImageFormat.Png, "PNG"u8.ToArray())),
            cancellationToken: Ct
        );
        var list = await rest.GetApplicationEmojisAsync(discord.ApplicationId, cancellationToken: Ct);
        await rest.GetApplicationEmojiAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        var modified = await rest.ModifyApplicationEmojiAsync(
            discord.ApplicationId,
            created.Id,
            o => o.Name = "party",
            cancellationToken: Ct
        );
        await rest.DeleteApplicationEmojiAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        await Assert.ThrowsAsync<RestException>(() => rest.GetApplicationEmojisAsync(1, cancellationToken: Ct));

        Assert.Single(list);
        Assert.Equal("party", modified.Name);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/emojis");
        ContractAssert.Conforms(discord, "POST /applications/{application_id}/emojis");
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/emojis/{emoji_id}");
        ContractAssert.Conforms(discord, "PATCH /applications/{application_id}/emojis/{emoji_id}");
        ContractAssert.Conforms(discord, "DELETE /applications/{application_id}/emojis/{emoji_id}");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/stickers")]
    [Parity("POST /guilds/{guild_id}/stickers")]
    [Parity("GET /guilds/{guild_id}/stickers/{sticker_id}")]
    [Parity("PATCH /guilds/{guild_id}/stickers/{sticker_id}")]
    [Parity("DELETE /guilds/{guild_id}/stickers/{sticker_id}")]
    [Parity("GET /stickers/{sticker_id}")]
    [Parity("GET /sticker-packs")]
    [Parity("GET /sticker-packs/{pack_id}")]
    public async Task GuildStickerLifecycle_CreateListGetModifyDelete_Conforms()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var sticker = new GuildStickerProperties(
            new AttachmentProperties("wave", new MemoryStream([1, 2, 3])),
            StickerFormat.Png,
            ["hello"]
        );

        var created = await rest.CreateGuildStickerAsync(guild.Id, sticker, cancellationToken: Ct);
        await rest.GetGuildStickersAsync(guild.Id, cancellationToken: Ct);
        await rest.GetGuildStickerAsync(guild.Id, created.Id, cancellationToken: Ct);
        await rest.GetStickerAsync(created.Id, cancellationToken: Ct);
        await rest.ModifyGuildStickerAsync(guild.Id, created.Id, o => o.Name = "party", cancellationToken: Ct);
        await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        await rest.DeleteGuildStickerAsync(guild.Id, created.Id, cancellationToken: Ct);
        await rest.GetStickerPacksAsync(cancellationToken: Ct);
        await Assert.ThrowsAsync<RestException>(() => rest.GetStickerPackAsync(1, cancellationToken: Ct));

        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/stickers");
        ContractAssert.Conforms(discord, "POST /guilds/{guild_id}/stickers");
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/stickers/{sticker_id}");
        ContractAssert.Conforms(discord, "PATCH /guilds/{guild_id}/stickers/{sticker_id}");
        ContractAssert.Conforms(discord, "DELETE /guilds/{guild_id}/stickers/{sticker_id}");
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}");
        ContractAssert.Conforms(discord, "GET /sticker-packs");
    }

    [Fact]
    [Parity("GET /stickers/{sticker_id}")]
    public async Task GetSticker_GuildSticker_Conforms()
    {
        await using var discord = FakeDiscord.Create();
        var sticker = discord.Seed.Guild("Test").Sticker("wave");
        using var rest = discord.CreateRestClient();

        await rest.GetStickerAsync(sticker, cancellationToken: Ct);

        ContractAssert.Conforms(discord, "GET /stickers/{sticker_id}");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("GET /guilds/{guild_id}/preview")]
    public async Task GetGuildAndPreview_GuildWithEmojis_Conform()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Emoji("wave");
        using var rest = discord.CreateRestClient();

        await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        await rest.GetGuildPreviewAsync(guild.Id, cancellationToken: Ct);

        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}");
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/preview");
    }
}
