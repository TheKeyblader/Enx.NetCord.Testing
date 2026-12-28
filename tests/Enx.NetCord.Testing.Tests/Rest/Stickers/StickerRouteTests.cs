using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Emojis.EmojisTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Stickers;

/// <summary>The sticker routes (M4-REST-04), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class StickerRouteTests
{
    private const string List = "GET /guilds/{guild_id}/stickers";
    private const string Create = "POST /guilds/{guild_id}/stickers";
    private const string Get = "GET /guilds/{guild_id}/stickers/{sticker_id}";
    private const string Modify = "PATCH /guilds/{guild_id}/stickers/{sticker_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/stickers/{sticker_id}";
    private const string GetById = "GET /stickers/{sticker_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(List)]
    [Parity(GetById)]
    public async Task CreateGuildStickerAsync_Valid_IsReadBackByEveryRoute()
    {
        // An empty description is kept as such (hypothesis, UR-080). NetCord sends the file name as the name of the sticker.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildStickerAsync(guild.Id, Sticker("wave", Png, StickerFormat.Png), cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.Created, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal(("wave", ""), (created.Name, created.Description));
        Assert.Equal(["hello", "hi"], created.Tags);
        Assert.Equal((StickerFormat.Png, true, guild.Id), (created.Format, created.Available, created.GuildId));
        Assert.Equal(discord.ApplicationId, created.Creator!.Id);
        var read = await rest.GetGuildStickerAsync(guild.Id, created.Id, cancellationToken: Ct);
        var listed = Assert.Single(await rest.GetGuildStickersAsync(guild.Id, cancellationToken: Ct));
        var byId = await rest.GetStickerAsync(created.Id, cancellationToken: Ct);
        Assert.Equal((created.Id, created.Id, created.Id), (read.Id, listed.Id, byId.Id));
        Assert.Equal("wave", byId.Name);
    }

    [Theory]
    [Parity(Create)]
    [InlineData("png", StickerFormat.Png)]
    [InlineData("apng", StickerFormat.APng)]
    [InlineData("gif", StickerFormat.Gif)]
    [InlineData("actl-after-idat", StickerFormat.Png)]
    public async Task CreateGuildStickerAsync_File_GivesTheFormat(string file, StickerFormat expected)
    {
        // NetCord sends the same content type for a PNG and an APNG: the file decides (hypothesis, UR-080).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var (bytes, declared) = file switch
        {
            "apng" => (PngOf("IHDR", "acTL", "IDAT"), StickerFormat.Png),
            "gif" => (Gif, StickerFormat.Gif),
            "actl-after-idat" => (PngOf("IHDR", "IDAT", "acTL"), StickerFormat.APng),
            _ => (PngOf("IHDR", "IDAT"), StickerFormat.Png),
        };

        var created = await rest.CreateGuildStickerAsync(guild.Id, Sticker("wave", bytes, declared), cancellationToken: Ct);

        Assert.Equal(expected, created.Format);
    }

    [Fact]
    [Parity(Create)]
    [Parity("50046")]
    public async Task CreateGuildStickerAsync_Lottie_IsRefusedToTheBot()
    {
        // No guild of the fake is VERIFIED or PARTNERED; code and status are hypotheses (UR-080).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildStickerAsync(guild.Id, Sticker("wave", "{}"u8.ToArray(), StickerFormat.Lottie), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50046);
        Assert.Empty(await rest.GetGuildStickersAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Create)]
    [Parity("50046")]
    public async Task SendRequest_FileOfAnotherType_Returns50046()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Post,
                Form("wave", "tag", "image/jpeg", Png),
                $"/guilds/{guild.Id}/stickers",
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50046);
    }

    [Theory]
    [Parity(Create)]
    [Parity("50035")]
    [InlineData("w", "tag", "name")]
    [InlineData("a_name_of_thirty_one_characters", "tag", "name")]
    [InlineData("wave", "", "tags")]
    public async Task SendRequest_FieldOutOfBounds_Returns50035(string name, string tags, string field)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Post,
                Form(name, tags, "image/png", Png),
                $"/guilds/{guild.Id}/stickers",
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, field)).Code);
        Assert.Empty(discord.State.ListGuildStickers(StateCaller.Fixture, guild.Id).Value);
    }

    [Fact]
    [Parity(Create)]
    [Parity("50035")]
    public async Task SendRequest_JsonBody_ReportsTheThreeRequiredFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"name":"wave"}"""), $"/guilds/{guild.Id}/stickers", cancellationToken: Ct)
        );

        Assert.All(["name", "tags", "file"], field =>
            Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, field)).Code)
        );
    }

    [Fact]
    [Parity(Create)]
    [Parity("50035")]
    public async Task CreateGuildStickerAsync_FileOver512KiB_Returns50035()
    {
        // The limit is documented, the field code is a hypothesis (UR-080).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.CreateGuildStickerAsync(guild.Id, Sticker("fits", new byte[512 * 1024], StickerFormat.Png), cancellationToken: Ct);
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildStickerAsync(guild.Id, Sticker("big", new byte[(512 * 1024) + 1], StickerFormat.Png), cancellationToken: Ct)
        );

        Assert.Equal("BINARY_TYPE_MAX_SIZE", Assert.Single(FieldErrors(exception, "file")).Code);
    }

    [Fact]
    [Parity(Create)]
    [Parity("50109")]
    public async Task SendRequest_UnreadableMultipart_Returns50109()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var body = new ByteArrayContent("no delimiter line"u8.ToArray());
        body.Headers.ContentType = new MediaTypeHeaderValue("multipart/form-data");

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, body, $"/guilds/{guild.Id}/stickers", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50109);
        Assert.Empty(discord.State.ListGuildStickers(StateCaller.Fixture, guild.Id).Value);
    }

    [Theory]
    [Parity(Create)]
    [InlineData("signature-cut")]
    [InlineData("chunk-header-cut")]
    [InlineData("chunk-length-past-the-end")]
    [InlineData("chunk-length-maximal")]
    public async Task CreateGuildStickerAsync_PngThatCannotBeRead_IsAStillPng(string file)
    {
        // The `acTL` that follows a broken chunk is never reached.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var bytes = PngOf("IHDR", "acTL");
        bytes = file switch
        {
            "signature-cut" => bytes[..4],
            "chunk-header-cut" => bytes[..14],
            "chunk-length-past-the-end" => WithFirstChunkLength(bytes, 1000),
            _ => WithFirstChunkLength(bytes, uint.MaxValue),
        };

        var created = await rest.CreateGuildStickerAsync(guild.Id, Sticker("wave", bytes, StickerFormat.Png), cancellationToken: Ct);

        Assert.Equal(StickerFormat.Png, created.Format);
    }

    [Theory]
    [Parity(Create)]
    [Parity("50035")]
    [InlineData(1)]
    [InlineData(101)]
    public async Task CreateGuildStickerAsync_DescriptionOutOfBounds_Returns50035(int length)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var attachment = new AttachmentProperties("wave", new MemoryStream(Png)) { Description = new string('a', length) };

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildStickerAsync(guild.Id, new(attachment, StickerFormat.Png, ["hello"]), cancellationToken: Ct)
        );

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "description")).Code);
        Assert.Empty(discord.State.ListGuildStickers(StateCaller.Fixture, guild.Id).Value);
    }

    [Fact]
    [Parity(Create)]
    [Parity("30039")]
    public async Task CreateGuildStickerAsync_FiveStickers_RefusesTheSixthOfTheBot()
    {
        // 5 without boost, status and message: hypotheses (UR-080). The seed is not limited.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        for (var i = 0; i < 6; i++)
        {
            guild.Sticker($"seeded_{i}");
        }

        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildStickerAsync(guild.Id, Sticker("more", Png, StickerFormat.Png), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 30039);
        Assert.Equal("Maximum number of stickers reached (5)", exception.Error!.Message);
        Assert.Equal(6, (await rest.GetGuildStickersAsync(guild.Id, cancellationToken: Ct)).Count);
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyGuildStickerAsync_Fields_ChangesWhatIsSent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var sticker = guild.Sticker("wave", options: new() { Description = "A wave", Tags = "hello" });
        using var rest = discord.CreateRestClient();

        var renamed = await rest.ModifyGuildStickerAsync(guild.Id, sticker, o => o.Name = "party", cancellationToken: Ct);
        var tagged = await rest.ModifyGuildStickerAsync(
            guild.Id,
            sticker,
            o =>
            {
                o.Tags = "fun,party";
                o.Description = "";
            },
            cancellationToken: Ct
        );
        await rest.SendRequestAsync(
            HttpMethod.Patch,
            Json("""{"description":null}"""),
            $"/guilds/{guild.Id}/stickers/{sticker}",
            cancellationToken: Ct
        );

        Assert.Equal(("party", "A wave"), (renamed.Name, renamed.Description));
        Assert.Equal("", tagged.Description);
        Assert.Equal(["fun", "party"], tagged.Tags);
        var read = await rest.GetGuildStickerAsync(guild.Id, sticker, cancellationToken: Ct);
        Assert.Null(read.Description);
        Assert.Equal("party", read.Name);
    }

    [Fact]
    [Parity(Modify)]
    [Parity("50035")]
    public async Task ModifyGuildStickerAsync_DescriptionOfOneCharacter_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildStickerAsync(guild.Id, sticker, o => o.Description = "a", cancellationToken: Ct)
        );

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "description")).Code);
    }

    [Fact]
    [Parity(Delete)]
    [Parity(Get)]
    [Parity(GetById)]
    [Parity("10060")]
    public async Task DeleteGuildStickerAsync_Existing_RemovesItThenReturns10060()
    {
        // 404 10060 "Unknown sticker" on both reads (observed, UR-080).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var sticker = guild.Sticker("wave");
        var elsewhere = discord.Seed.Guild("Other").Sticker("elsewhere");
        using var rest = discord.CreateRestClient();

        await rest.DeleteGuildStickerAsync(guild.Id, sticker, cancellationToken: Ct);
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[^1].StatusCode);

        foreach (var id in new[] { sticker, elsewhere })
        {
            var read = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildStickerAsync(guild.Id, id, cancellationToken: Ct));
            var modify = await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyGuildStickerAsync(guild.Id, id, o => o.Name = "other", cancellationToken: Ct)
            );
            var delete = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildStickerAsync(guild.Id, id, cancellationToken: Ct));
            Assert.All([read, modify, delete], error => AssertError(error, HttpStatusCode.NotFound, 10060));
            Assert.Equal("Unknown sticker", read.Error!.Message);
        }

        var byId = await Assert.ThrowsAsync<RestException>(() => rest.GetStickerAsync(sticker, cancellationToken: Ct));
        AssertError(byId, HttpStatusCode.NotFound, 10060);
        Assert.Empty(await rest.GetGuildStickersAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(GetById)]
    public async Task GetStickerAsync_StickerOfAGuildWithoutTheBot_IsReturned()
    {
        // Hypothesis (UR-080).
        await using var discord = FakeDiscord.Create();
        var sticker = discord.Seed.Guild("Elsewhere", withBot: false).Sticker("wave");
        using var rest = discord.CreateRestClient();

        var read = await rest.GetStickerAsync(sticker, cancellationToken: Ct);

        Assert.Equal("wave", read.Name);
    }

    [Fact]
    [Parity(Create)]
    [Parity(List)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity("10004")]
    [Parity("50001")]
    public async Task GuildStickerRoutes_UnknownGuildOrGuildWithoutTheBot_JudgeTheBodyThenTheAccess()
    {
        // The order of a sub-resource of a guild is extrapolated from the two observed routes (UR-001, UR-019, to confirm in UR-132).
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var sticker = elsewhere.Sticker("wave");
        using var rest = discord.CreateRestClient();

        foreach (var (guildId, status, code) in new[] { (424242UL, 404, 10004), (elsewhere.Id, 403, 50001) })
        {
            var list = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildStickersAsync(guildId, cancellationToken: Ct));
            var create = await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGuildStickerAsync(guildId, Sticker("wave", Png, StickerFormat.Png), cancellationToken: Ct)
            );
            var read = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildStickerAsync(guildId, sticker, cancellationToken: Ct));
            var modify = await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyGuildStickerAsync(guildId, sticker, o => o.Name = "new name", cancellationToken: Ct)
            );
            var delete = await Assert.ThrowsAsync<RestException>(() =>
                rest.DeleteGuildStickerAsync(guildId, sticker, cancellationToken: Ct)
            );
            var invalidCreate = await Assert.ThrowsAsync<RestException>(() =>
                rest.SendRequestAsync(HttpMethod.Post, Json("{}"), $"/guilds/{guildId}/stickers", cancellationToken: Ct)
            );
            var invalidModify = await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyGuildStickerAsync(guildId, sticker, o => o.Name = "x", cancellationToken: Ct)
            );

            Assert.All([list, create, read, modify, delete], error => AssertError(error, (HttpStatusCode)status, code));
            Assert.All([invalidCreate, invalidModify], error => AssertError(error, HttpStatusCode.BadRequest, 50035));
        }
    }

    [Fact]
    [Parity("GET /sticker-packs")]
    [Parity("GET /sticker-packs/{pack_id}")]
    [Parity("10061")]
    public async Task StickerPacks_TheFakeHasNone()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var packs = await rest.GetStickerPacksAsync(cancellationToken: Ct);
        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetStickerPackAsync(1, cancellationToken: Ct));

        Assert.Empty(packs);
        AssertError(exception, HttpStatusCode.NotFound, 10061);
    }

    [Fact]
    [Parity(Create)]
    [Parity(GetById)]
    [Parity("GET /sticker-packs")]
    [Parity("http:401")]
    public async Task StickerRoutes_WithoutCredentials_Return401()
    {
        using var harness = CreateRealRoutesHarness();
        using var anonymous = harness.CreateClient(rawToken: null);

        var create = await Assert.ThrowsAsync<RestException>(() =>
            anonymous.CreateGuildStickerAsync(1, Sticker("wave", Png, StickerFormat.Png), cancellationToken: Ct)
        );
        var read = await Assert.ThrowsAsync<RestException>(() => anonymous.GetStickerAsync(1, cancellationToken: Ct));
        var pack = await Assert.ThrowsAsync<RestException>(() => anonymous.GetStickerPackAsync(1, cancellationToken: Ct));

        Assert.All([create, read, pack], error => AssertError(error, HttpStatusCode.Unauthorized, 0));
        // The list of the packs is public in the spec.
        Assert.Empty(await anonymous.GetStickerPacksAsync(cancellationToken: Ct));
    }

    private static GuildStickerProperties Sticker(string name, byte[] file, StickerFormat format) =>
        new(new AttachmentProperties(name, new MemoryStream(file)), format, ["hello", "hi"]);

    // A PNG signature followed by empty chunks of the given types.
    private static byte[] PngOf(params string[] chunks)
    {
        var bytes = new byte[8 + (chunks.Length * 12)];
        Png.AsSpan(0, 8).CopyTo(bytes);
        for (var i = 0; i < chunks.Length; i++)
        {
            var chunk = bytes.AsSpan(8 + (i * 12), 12);
            BinaryPrimitives.WriteUInt32BigEndian(chunk, 0);
            System.Text.Encoding.ASCII.GetBytes(chunks[i], chunk[4..]);
        }

        return bytes;
    }

    private static byte[] WithFirstChunkLength(byte[] png, uint length)
    {
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(8), length);
        return png;
    }

    private static MultipartFormDataContent Form(string name, string tags, string contentType, byte[] file)
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new MultipartFormDataContent
        {
            { new StringContent(name), "name" },
            { new StringContent(tags), "tags" },
            { content, "file", "f" },
        };
    }

    private static StringContent Json(string body) => new(body, System.Text.Encoding.UTF8, "application/json");
}
