using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Emojis.EmojisTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Emojis;

/// <summary>The permissions of the guild emoji and sticker routes (M4-REST-05D, ADR 0019), through the real NetCord
/// <see cref="RestClient"/>.</summary>
public sealed class ExpressionPermissionTests
{
    private const Permissions Creator = Permissions.CreateGuildExpressions;
    private const Permissions Manager = Permissions.ManageGuildExpressions;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<GuildEmoji> CreateEmoji(Fixture f, string name) =>
        f.Rest.CreateGuildEmojiAsync(f.Guild.Id, new(name, PngImage), cancellationToken: Ct);

    private static Task<GuildSticker> CreateSticker(Fixture f, string name) =>
        f.Rest.CreateGuildStickerAsync(
            f.Guild.Id,
            new(new AttachmentProperties(name, new MemoryStream(Png)), StickerFormat.Png, ["hello"]),
            cancellationToken: Ct
        );

    // An emoji and a sticker of the bot (created while it may), then those of the owner of the guild.
    private static async Task<(ulong Emoji, ulong Sticker)> OwnAsync(Fixture f, Permissions then)
    {
        f.Grant(Creator);
        var emoji = await CreateEmoji(f, "mine");
        var sticker = await CreateSticker(f, "mine");
        f.Grant(then);
        return (emoji.Id, sticker.Id);
    }

    [Theory]
    [InlineData(Permissions.ViewChannel)]
    [InlineData(Manager)] // managing is not creating
    [Parity("POST /guilds/{guild_id}/emojis")]
    [Parity("POST /guilds/{guild_id}/stickers")]
    [Parity("50013")]
    public async Task Create_WithoutCreateGuildExpressions_Returns50013AndCreatesNothing(Permissions granted)
    {
        await using var f = Plain(granted);

        await Missing(() => CreateEmoji(f, "wave"));
        await Missing(() => CreateSticker(f, "wave"));

        f.Grant(Creator);
        Assert.Empty(await f.Rest.GetGuildEmojisAsync(f.Guild.Id, cancellationToken: Ct));
        Assert.Empty(await f.Rest.GetGuildStickersAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/emojis")]
    [Parity("POST /guilds/{guild_id}/stickers")]
    public async Task Create_InvalidBodyWithoutThePermission_Returns50035()
    {
        await using var f = Plain(Permissions.ViewChannel);

        // H1: a sub-resource of a guild judges the body before the permission.
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50035, () => CreateEmoji(f, "a"));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50035, () => CreateSticker(f, "a"));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/emojis")]
    [Parity("POST /guilds/{guild_id}/stickers")]
    public async Task Create_BotInTimeout_Returns50013()
    {
        await using var f = Plain(Creator);
        f.Guild.SetMemberTimeout(f.Discord.ApplicationId, TimeSpan.FromHours(1));

        await Missing(() => CreateEmoji(f, "wave")); // H8
        await Missing(() => CreateSticker(f, "wave"));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/emojis")]
    [Parity("DELETE /guilds/{guild_id}/emojis/{emoji_id}")]
    public async Task ExpressionRoutes_BotOwnerOfTheGuild_NeedsNoPermission()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0);
        guild.SetRolePermissions(guild.Id, 0);
        var theirs = guild.Emoji("theirs", options: new() { CreatorId = discord.Seed.User("alice") });
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildEmojiAsync(guild.Id, new("mine", PngImage), cancellationToken: Ct);
        await rest.DeleteGuildEmojiAsync(guild.Id, theirs, cancellationToken: Ct);

        Assert.NotNull((await rest.GetGuildEmojiAsync(guild.Id, created.Id, cancellationToken: Ct)).Creator);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    [Parity("GET /guilds/{guild_id}/stickers")]
    [Parity("50001")]
    public async Task Expressions_GuildWithoutTheBot_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        await NoAccess(() => rest.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct));
        await NoAccess(() => rest.GetGuildStickersAsync(guild.Id, cancellationToken: Ct));
        await NoAccess(() => rest.CreateGuildEmojiAsync(guild.Id, new("wave", PngImage), cancellationToken: Ct));
    }

    [Theory]
    [InlineData(Creator)]
    [InlineData(Manager)]
    [Parity("PATCH /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("DELETE /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("PATCH /guilds/{guild_id}/stickers/{sticker_id}")]
    [Parity("DELETE /guilds/{guild_id}/stickers/{sticker_id}")]
    public async Task ChangeAndDelete_OwnExpression_TakesEitherPermission(Permissions granted)
    {
        await using var f = Plain(Creator);
        var (emoji, sticker) = await OwnAsync(f, granted);

        await f.Rest.ModifyGuildEmojiAsync(f.Guild.Id, emoji, options => options.Name = "renamed", cancellationToken: Ct);
        await f.Rest.ModifyGuildStickerAsync(f.Guild.Id, sticker, options => options.Name = "renamed", cancellationToken: Ct);
        await f.Rest.DeleteGuildEmojiAsync(f.Guild.Id, emoji, cancellationToken: Ct);
        await f.Rest.DeleteGuildStickerAsync(f.Guild.Id, sticker, cancellationToken: Ct);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("DELETE /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("PATCH /guilds/{guild_id}/stickers/{sticker_id}")]
    [Parity("DELETE /guilds/{guild_id}/stickers/{sticker_id}")]
    public async Task ChangeAndDelete_OwnExpressionWithoutEitherPermission_Returns50013()
    {
        await using var f = Plain(Creator);
        var (emoji, sticker) = await OwnAsync(f, Permissions.ManageGuild);

        await Missing(() => f.Rest.ModifyGuildEmojiAsync(f.Guild.Id, emoji, options => options.Name = "renamed", cancellationToken: Ct));
        await Missing(() =>
            f.Rest.ModifyGuildStickerAsync(f.Guild.Id, sticker, options => options.Name = "renamed", cancellationToken: Ct)
        );
        await Missing(() => f.Rest.DeleteGuildEmojiAsync(f.Guild.Id, emoji, cancellationToken: Ct));
        await Missing(() => f.Rest.DeleteGuildStickerAsync(f.Guild.Id, sticker, cancellationToken: Ct));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("DELETE /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("PATCH /guilds/{guild_id}/stickers/{sticker_id}")]
    [Parity("DELETE /guilds/{guild_id}/stickers/{sticker_id}")]
    public async Task ChangeAndDelete_ExpressionOfSomebodyElse_TakesManageGuildExpressions()
    {
        await using var f = Plain(Creator);
        var emoji = f.Guild.Emoji("theirs");
        var sticker = f.Guild.Sticker("theirs");

        await Missing(() => f.Rest.ModifyGuildEmojiAsync(f.Guild.Id, emoji, options => options.Name = "renamed", cancellationToken: Ct));
        await Missing(() =>
            f.Rest.ModifyGuildStickerAsync(f.Guild.Id, sticker, options => options.Name = "renamed", cancellationToken: Ct)
        );
        await Missing(() => f.Rest.DeleteGuildEmojiAsync(f.Guild.Id, emoji, cancellationToken: Ct));
        await Missing(() => f.Rest.DeleteGuildStickerAsync(f.Guild.Id, sticker, cancellationToken: Ct));

        f.Grant(Manager);
        await f.Rest.ModifyGuildEmojiAsync(f.Guild.Id, emoji, options => options.Name = "renamed", cancellationToken: Ct);
        await f.Rest.ModifyGuildStickerAsync(f.Guild.Id, sticker, options => options.Name = "renamed", cancellationToken: Ct);
        await f.Rest.DeleteGuildEmojiAsync(f.Guild.Id, emoji, cancellationToken: Ct);
        await f.Rest.DeleteGuildStickerAsync(f.Guild.Id, sticker, cancellationToken: Ct);
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("DELETE /guilds/{guild_id}/stickers/{sticker_id}")]
    public async Task Delete_UnknownExpressionWithoutAnyPermission_ReturnsUnknown()
    {
        await using var f = Plain(0);

        // H2: the target is looked up before the permission that depends on its creator.
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10014, () => f.Rest.DeleteGuildEmojiAsync(f.Guild.Id, 1, cancellationToken: Ct));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10060, () =>
            f.Rest.DeleteGuildStickerAsync(f.Guild.Id, 1, cancellationToken: Ct)
        );
    }

    // Who the bot sees as the creator of an expression: of one it created, then of one of somebody else.
    [Theory]
    [InlineData(Permissions.ViewChannel, false, false, false)]
    [InlineData(Creator, true, false, true)]
    [InlineData(Manager, true, true, true)]
    [Parity("GET /guilds/{guild_id}/emojis")]
    [Parity("GET /guilds/{guild_id}/emojis/{emoji_id}")]
    [Parity("GET /guilds/{guild_id}/stickers")]
    [Parity("GET /guilds/{guild_id}/stickers/{sticker_id}")]
    public async Task Get_Expressions_ShowTheCreatorAccordingToThePermissions(Permissions granted, bool own, bool other, bool listed)
    {
        await using var f = Plain(Creator);
        var theirEmoji = f.Guild.Emoji("theirs");
        var theirSticker = f.Guild.Sticker("theirs");
        var (emoji, sticker) = await OwnAsync(f, granted);

        var ownEmoji = await f.Rest.GetGuildEmojiAsync(f.Guild.Id, emoji, cancellationToken: Ct);
        var otherEmoji = await f.Rest.GetGuildEmojiAsync(f.Guild.Id, theirEmoji, cancellationToken: Ct);
        var emojis = await f.Rest.GetGuildEmojisAsync(f.Guild.Id, cancellationToken: Ct);
        var ownSticker = await f.Rest.GetGuildStickerAsync(f.Guild.Id, sticker, cancellationToken: Ct);
        var otherSticker = await f.Rest.GetGuildStickerAsync(f.Guild.Id, theirSticker, cancellationToken: Ct);
        var stickers = await f.Rest.GetGuildStickersAsync(f.Guild.Id, cancellationToken: Ct);

        Assert.Equal(own, ownEmoji.Creator is not null);
        Assert.Equal(other, otherEmoji.Creator is not null);
        Assert.All(emojis, listedEmoji => Assert.Equal(listed, listedEmoji.Creator is not null));
        // The two sticker reads and the emoji list take either permission, whoever created it (sticker.mdx, emoji.mdx).
        Assert.Equal(listed, ownSticker.Creator is not null);
        Assert.Equal(listed, otherSticker.Creator is not null);
        Assert.All(stickers, listedSticker => Assert.Equal(listed, listedSticker.Creator is not null));
    }
}
