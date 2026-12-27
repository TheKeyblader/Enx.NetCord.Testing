using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// A category carries no <c>nsfw</c>. Observed on Discord on 2026-12-10 (UR-010, step 6) in the answer to a <c>PATCH</c> of a category;
/// every other surface checked here is extrapolated from it.
/// </summary>
public sealed class CategoryNsfwTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Raw(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static void AssertNoNsfw(JsonElement category, ulong id)
    {
        Assert.Equal(Raw(id), category.GetProperty("id").GetString());
        Assert.False(category.TryGetProperty("nsfw", out _));
    }

    private static JsonElement ById(JsonElement channels, ulong id) =>
        channels.EnumerateArray().Single(c => c.GetProperty("id").GetString() == Raw(id));

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchNsfwOnACategory_AnswersWithoutTheField()
    {
        // Observed (UR-010, step 6): 200, field absent.
        await using var discord = FakeDiscord.Create();
        var lobby = discord.Seed.Guild("Test").Category("Lobby");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"nsfw":true}"""), $"/channels/{lobby.Id}", cancellationToken: Ct),
            Ct
        );

        AssertNoNsfw(json.RootElement, lobby.Id);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("GET /guilds/{guild_id}/channels")]
    [Parity("GET /channels/{channel_id}")]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task SendRequest_EveryOtherRestAnswerWithACategory_HasNoNsfwAndNetCordReadsIt()
    {
        // Extrapolated from the PATCH (UR-010).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        using var created = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Post,
                Json("""{"name":"Lobby","type":4,"nsfw":true}"""),
                $"/guilds/{guild.Id}/channels",
                cancellationToken: Ct
            ),
            Ct
        );
        var id = ulong.Parse(created.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        using var listing = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/channels", cancellationToken: Ct),
            Ct
        );
        var listed = await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct);
        var read = await rest.GetChannelAsync(id, cancellationToken: Ct);
        using var deleted = await ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Delete, $"/channels/{id}", cancellationToken: Ct), Ct);

        AssertNoNsfw(created.RootElement, id);
        AssertNoNsfw(ById(listing.RootElement, id), id);
        AssertNoNsfw(deleted.RootElement, id);
        Assert.Equal("Lobby", Assert.IsType<CategoryGuildChannel>(read).Name);
        Assert.IsType<CategoryGuildChannel>(Assert.Single(listed));
    }

    [Fact]
    [Parity("CHANNEL_CREATE")]
    [Parity("CHANNEL_UPDATE")]
    [Parity("CHANNEL_DELETE")]
    [Parity("GUILD_CREATE")]
    public async Task GatewayDispatches_WithACategory_HaveNoNsfwAndNetCordCachesIt()
    {
        // Extrapolated from the PATCH (UR-010): the dispatches themselves were not inspected for the field.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var seeded = guild.Category("Seeded");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        var created = await client.Rest.CreateGuildChannelAsync(guild.Id, new("Lobby", ChannelType.CategoryChannel), cancellationToken: Ct);
        await client.Rest.ModifyGuildChannelAsync(created.Id, o => o.Name = "Hall", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var cached = client.Cache.Guilds[guild.Id].Channels;
        Assert.Equal("Seeded", Assert.IsType<CategoryGuildChannel>(cached[seeded.Id]).Name);
        Assert.Equal("Hall", Assert.IsType<CategoryGuildChannel>(cached[created.Id]).Name);

        await client.Rest.DeleteChannelAsync(created.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;
        JsonElement Dispatched(string name) => Assert.Single(frames, f => f.EventName == name).Data!.Value;
        AssertNoNsfw(ById(Dispatched("GUILD_CREATE").GetProperty("channels"), seeded.Id), seeded.Id);
        AssertNoNsfw(Dispatched("CHANNEL_CREATE"), created.Id);
        AssertNoNsfw(Dispatched("CHANNEL_UPDATE"), created.Id);
        AssertNoNsfw(Dispatched("CHANNEL_DELETE"), created.Id);
    }

    [Fact]
    [Parity("field:resolved")]
    public async Task Materialize_ACategoryAsAChannelOption_ResolvedChannelHasNoNsfw()
    {
        // Extrapolated from the PATCH (UR-010).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = discord.Seed.User("alice");
        guild.Member(alice);
        var lobby = guild.Category("Lobby");
        var general = guild.TextChannel("general");

        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.SlashCommand("move", alice, general.Id).WithChannel("where", lobby.Id),
            InteractionDelivery.Direct
        );

        using var json = JsonDocument.Parse(payload);
        AssertNoNsfw(
            json.RootElement.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Raw(lobby.Id)),
            lobby.Id
        );
    }
}
