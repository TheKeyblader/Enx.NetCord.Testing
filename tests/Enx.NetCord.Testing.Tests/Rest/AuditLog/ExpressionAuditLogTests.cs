using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Emojis.EmojisTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>
/// The entries of the guild emojis (actions 60 to 62) and stickers (90 to 92) (M4-REST-08E); an application emoji has none.
/// </summary>
public sealed class ExpressionAuditLogTests
{
    private const string CreateEmoji = "POST /guilds/{guild_id}/emojis";
    private const string ModifyEmoji = "PATCH /guilds/{guild_id}/emojis/{emoji_id}";
    private const string DeleteEmoji = "DELETE /guilds/{guild_id}/emojis/{emoji_id}";
    private const string CreateSticker = "POST /guilds/{guild_id}/stickers";
    private const string ModifySticker = "PATCH /guilds/{guild_id}/stickers/{sticker_id}";
    private const string DeleteSticker = "DELETE /guilds/{guild_id}/stickers/{sticker_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static GuildStickerProperties Sticker(string name) =>
        new(new AttachmentProperties(name, new MemoryStream(Png)), StickerFormat.Png, ["hello"]);

    [Fact]
    [Parity(CreateEmoji)]
    [Parity(ModifyEmoji)]
    [Parity(DeleteEmoji)]
    public async Task CreateModifyDeleteEmoji_Bot_WritesEntriesWithItsFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        using var rest = discord.CreateRestClient();

        var emoji = await rest.CreateGuildEmojiAsync(guild.Id, new("wave", PngImage), Reason("new"), Ct);
        await rest.ModifyGuildEmojiAsync(
            guild.Id,
            emoji.Id,
            o =>
            {
                o.Name = "bye";
                o.AllowedRoles = [role];
            },
            Reason("renamed"),
            Ct
        );
        await rest.DeleteGuildEmojiAsync(guild.Id, emoji.Id, Reason("gone"), Ct);

        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.EmojiCreate, AuditLogEvent.EmojiUpdate, AuditLogEvent.EmojiDelete], log.Select(e => e.ActionType));
        Assert.All(log, entry => Assert.Equal((discord.ApplicationId, emoji.Id), (entry.UserId!.Value, entry.TargetId!.Value)));
        Assert.Equal(["new", "renamed", "gone"], log.Select(entry => entry.Reason));
        Assert.Equal(
            ["name: none -> \"wave\"", "roles: none -> []", "animated: none -> false", "available: none -> true"],
            ChangesOf(log[0])
        );
        Assert.Equal(["name: \"wave\" -> \"bye\"", $"roles: [] -> [\"{role}\"]"], ChangesOf(log[1]));
        Assert.Equal(
            ["name: \"bye\" -> none", $"roles: [\"{role}\"] -> none", "animated: false -> none", "available: true -> none"],
            ChangesOf(log[2])
        );
    }

    [Fact]
    [Parity(ModifyEmoji)]
    public async Task ModifyEmoji_SameValuesAndRestrictionLeftByADeletedRole_WritesNoEmojiEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        using var rest = discord.CreateRestClient();
        var emoji = await rest.CreateGuildEmojiAsync(guild.Id, new("wave", PngImage) { AllowedRoles = [role] }, cancellationToken: Ct);

        await rest.ModifyGuildEmojiAsync(
            guild.Id,
            emoji.Id,
            o =>
            {
                o.Name = "wave";
                o.AllowedRoles = [role];
            },
            cancellationToken: Ct
        );
        await rest.DeleteGuildRoleAsync(guild.Id, role, cancellationToken: Ct);

        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.EmojiCreate, AuditLogEvent.RoleDelete], log.Select(entry => entry.ActionType));
    }

    [Fact]
    [Parity("POST /applications/{application_id}/emojis")]
    [Parity("PATCH /applications/{application_id}/emojis/{emoji_id}")]
    [Parity("DELETE /applications/{application_id}/emojis/{emoji_id}")]
    public async Task ApplicationEmoji_CreatedModifiedDeleted_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var emoji = await rest.CreateApplicationEmojiAsync(discord.ApplicationId, new("app", PngImage), cancellationToken: Ct);
        await rest.ModifyApplicationEmojiAsync(discord.ApplicationId, emoji.Id, o => o.Name = "renamed", cancellationToken: Ct);
        await rest.DeleteApplicationEmojiAsync(discord.ApplicationId, emoji.Id, cancellationToken: Ct);

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(CreateSticker)]
    [Parity(ModifySticker)]
    [Parity(DeleteSticker)]
    public async Task CreateModifyDeleteSticker_Bot_WritesEntriesWithItsFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var sticker = await rest.CreateGuildStickerAsync(guild.Id, Sticker("wave"), Reason("new"), Ct);
        await rest.ModifyGuildStickerAsync(
            guild.Id,
            sticker.Id,
            o =>
            {
                o.Name = "bye";
                o.Tags = "bye";
                o.Description = "waves";
            },
            Reason("renamed"),
            Ct
        );
        await rest.DeleteGuildStickerAsync(guild.Id, sticker.Id, Reason("gone"), Ct);

        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [AuditLogEvent.StickerCreate, AuditLogEvent.StickerUpdate, AuditLogEvent.StickerDelete],
            log.Select(entry => entry.ActionType)
        );
        Assert.All(log, entry => Assert.Equal((discord.ApplicationId, sticker.Id), (entry.UserId!.Value, entry.TargetId!.Value)));
        Assert.Equal(["new", "renamed", "gone"], log.Select(entry => entry.Reason));
        // NetCord sends an empty description when the test gives none, and the sticker keeps it as sent.
        Assert.Equal(
            [
                "name: none -> \"wave\"",
                "tags: none -> \"hello\"",
                "format_type: none -> 1",
                "description: none -> \"\"",
                "available: none -> true",
            ],
            ChangesOf(log[0])
        );
        Assert.Equal(["name: \"wave\" -> \"bye\"", "tags: \"hello\" -> \"bye\"", "description: \"\" -> \"waves\""], ChangesOf(log[1]));
        Assert.Equal(
            [
                "name: \"bye\" -> none",
                "tags: \"bye\" -> none",
                "format_type: 1 -> none",
                "description: \"waves\" -> none",
                "available: true -> none",
            ],
            ChangesOf(log[2])
        );
    }

    [Fact]
    [Parity(ModifySticker)]
    public async Task ModifySticker_SameValues_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var sticker = await rest.CreateGuildStickerAsync(guild.Id, Sticker("wave"), cancellationToken: Ct);

        await rest.ModifyGuildStickerAsync(guild.Id, sticker.Id, o => o.Name = "wave", cancellationToken: Ct);

        Assert.Single(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    public async Task SeedBuilders_EmojiAndSticker_WriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        guild.Emoji("wave");
        guild.Sticker("hello");

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }
}
