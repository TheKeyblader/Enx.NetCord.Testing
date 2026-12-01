using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The bytes of the single interaction payload (ADR 0007, § 2; ADR 0006): what NetCord tolerates is not enough, the JSON follows
/// <c>receiving-and-responding.mdx</c> (snowflakes as strings, partial members, optional fields of the context).
/// </summary>
public sealed class InteractionPayloadTests
{
    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static JsonElement Materialize(FakeDiscord discord, InteractionRequest request)
    {
        var (_, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:guild-context")]
    [Parity("field:channel")]
    [Parity("field:authorizing_integration_owners")]
    public async Task Materialize_GuildCommand_WritesTheGuildFieldsAndNoUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general", options: new SeededChannelOptions { Topic = "hello", Slowmode = 5 });
        var alice = guild.Member("alice");

        var json = Materialize(discord, discord.Interactions.SlashCommand("ping", alice, general.Id));

        Assert.Equal(
            ["app_permissions", "application_id", "attachment_size_limit", "authorizing_integration_owners", "channel", "channel_id", "context",
             "data", "entitlements", "guild", "guild_id", "guild_locale", "id", "locale", "member", "token", "type", "version"],
            Names(json));
        Assert.Equal(JsonValueKind.String, json.GetProperty("id").ValueKind);
        Assert.Equal(Id(discord.ApplicationId), json.GetProperty("application_id").GetString());
        Assert.Equal(2, json.GetProperty("type").GetInt32());
        Assert.Equal(1, json.GetProperty("version").GetInt32());
        Assert.Equal(Id(guild.Id), json.GetProperty("guild_id").GetString());
        Assert.Equal(["features", "id", "locale"], Names(json.GetProperty("guild")));
        Assert.Equal(Id(general.Id), json.GetProperty("channel_id").GetString());
        Assert.Equal(Id(FakeDiscordState.DefaultEveryonePermissions), json.GetProperty("app_permissions").GetString());
        Assert.Equal(Id(guild.Id), json.GetProperty("authorizing_integration_owners").GetProperty("0").GetString());
        Assert.Equal(0, json.GetProperty("context").GetInt32());
        Assert.Equal(0, json.GetProperty("entitlements").GetArrayLength());

        var channel = json.GetProperty("channel");
        Assert.Equal(0, channel.GetProperty("type").GetInt32());
        Assert.Equal("hello", channel.GetProperty("topic").GetString());
        Assert.Equal(5, channel.GetProperty("rate_limit_per_user").GetInt32());
        Assert.Equal(Id(FakeDiscordState.DefaultEveryonePermissions), channel.GetProperty("permissions").GetString());
        Assert.False(channel.TryGetProperty("recipients", out _));

        var member = json.GetProperty("member");
        Assert.Equal(Id(alice), member.GetProperty("user").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.String, member.GetProperty("permissions").ValueKind);
        Assert.Equal(JsonValueKind.Null, member.GetProperty("nick").ValueKind);

        var data = json.GetProperty("data");
        Assert.Equal(["id", "name", "type"], Names(data));
        Assert.Equal(JsonValueKind.String, data.GetProperty("id").ValueKind);
    }

    [Fact]
    [Parity("field:dm-context")]
    public async Task Materialize_DMCommand_WritesTheUserAndNoGuildField()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);

        var json = Materialize(discord, discord.Interactions.SlashCommand("ping", alice, dm.Id));

        Assert.Equal(Id(alice), json.GetProperty("user").GetProperty("id").GetString());
        foreach (var absent in new[] { "member", "guild", "guild_id", "guild_locale" })
        {
            Assert.False(json.TryGetProperty(absent, out _), absent);
        }

        Assert.Equal(1, json.GetProperty("context").GetInt32());
        Assert.Equal("0", json.GetProperty("authorizing_integration_owners").GetProperty("0").GetString());
        Assert.Equal(Id(FakeDiscordState.BotDmPermissions), json.GetProperty("app_permissions").GetString());
        Assert.Equal(["flags", "id", "recipients", "type"], Names(json.GetProperty("channel")));
    }

    [Fact]
    [Parity("field:resolved")]
    [Parity("option:4")]
    [Parity("option:5")]
    [Parity("option:6")]
    public async Task Materialize_Options_WritesJsonKindsAndPartialResolvedMembers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");

        var json = Materialize(discord, discord.Interactions.SlashCommand("x", alice, general.Id)
            .WithInteger("n", 42).WithNumber("d", 1.5).WithBoolean("b", false).WithUser("u", bob).WithChannel("c", general.Id));

        var options = json.GetProperty("data").GetProperty("options").EnumerateArray().ToArray();
        Assert.Equal(JsonValueKind.Number, options[0].GetProperty("value").ValueKind);
        Assert.Equal(42, options[0].GetProperty("value").GetInt64());
        Assert.Equal(1.5, options[1].GetProperty("value").GetDouble());
        Assert.Equal(JsonValueKind.False, options[2].GetProperty("value").ValueKind);
        Assert.Equal(Id(bob), options[3].GetProperty("value").GetString());
        Assert.All(options, o => Assert.False(o.TryGetProperty("options", out _)));

        var resolved = json.GetProperty("data").GetProperty("resolved");
        Assert.Equal(["channels", "members", "users"], Names(resolved));
        var member = resolved.GetProperty("members").GetProperty(Id(bob));
        foreach (var absent in new[] { "user", "deaf", "mute" })
        {
            Assert.False(member.TryGetProperty(absent, out _), absent);
        }

        Assert.Equal(JsonValueKind.String, member.GetProperty("permissions").ValueKind);
        Assert.Equal("bob", resolved.GetProperty("users").GetProperty(Id(bob)).GetProperty("username").GetString());
        Assert.Equal("general", resolved.GetProperty("channels").GetProperty(Id(general.Id)).GetProperty("name").GetString());
    }
}
