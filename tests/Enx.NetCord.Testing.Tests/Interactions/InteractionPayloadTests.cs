using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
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
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general", options: new SeededChannelOptions { Topic = "hello", Slowmode = 5 });
        var alice = guild.Member("alice");

        var json = Materialize(discord, discord.Interactions.SlashCommand("ping", alice, general.Id));

        Assert.Equal(
            [
                "app_permissions",
                "application_id",
                "attachment_size_limit",
                "authorizing_integration_owners",
                "channel",
                "channel_id",
                "context",
                "data",
                "entitlements",
                "guild",
                "guild_id",
                "guild_locale",
                "id",
                "locale",
                "member",
                "token",
                "type",
                "version",
            ],
            Names(json)
        );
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
        Assert.Equal(json.GetProperty("app_permissions").GetString(), channel.GetProperty("app_permissions").GetString());
        Assert.False(channel.TryGetProperty("recipients", out _));

        var member = json.GetProperty("member");
        Assert.Equal(Id(alice), member.GetProperty("user").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.String, member.GetProperty("permissions").ValueKind);
        Assert.Equal(JsonValueKind.Null, member.GetProperty("nick").ValueKind);

        var data = json.GetProperty("data");
        Assert.Equal(["id", "name", "type"], Names(data));
        Assert.Equal(JsonValueKind.String, data.GetProperty("id").ValueKind);
    }

    [Theory]
    [Parity("field:guild-context")]
    [InlineData(InteractionTransport.Gateway)]
    [InlineData(InteractionTransport.Http)]
    public async Task ExecuteAsync_GuildWithFeatures_ThePartialGuildCarriesThemAtExecution(InteractionTransport transport)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.News, "SOMETHING_NEW_2"]);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var seeded = await ReadGuildAsync();
        guild.SetFeatures([GuildFeatures.Community]);
        var replaced = await ReadGuildAsync();
        guild.SetFeatures([]);
        var removed = await ReadGuildAsync();

        Assert.Equal(guild.Id, seeded.Id);
        Assert.Equal([GuildFeatures.News, "SOMETHING_NEW_2"], seeded.Features);
        Assert.Equal([GuildFeatures.Community], replaced.Features);
        Assert.Empty(removed.Features);

        async Task<InteractionGuildReference> ReadGuildAsync()
        {
            InteractionGuildReference? read = null;
            await discord
                .Interactions.SlashCommand("ping", alice, general.Id)
                .ExecuteAsync(
                    interaction =>
                    {
                        read = interaction.GuildReference;
                        return Task.CompletedTask;
                    },
                    new InteractionExecutionOptions { Transport = transport },
                    TestContext.Current.CancellationToken
                );
            return read!;
        }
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

        var json = Materialize(
            discord,
            discord
                .Interactions.SlashCommand("x", alice, general.Id)
                .WithInteger("n", 42)
                .WithNumber("d", 1.5)
                .WithBoolean("b", false)
                .WithUser("u", bob)
                .WithChannel("c", general.Id)
        );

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

    [Fact]
    [Parity("field:channel")]
    [Parity("field:app_permissions")]
    [Parity("field:resolved")]
    public async Task Materialize_ChannelsOfAGuild_CarryTheUserAndTheApplicationPermissions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var talk = guild.VoiceChannel("talk");
        var helper = guild.Role("helper", options: new() { Permissions = Permissions.ManageMessages });
        var erin = discord.Seed.User("erin");
        guild.Member(erin, new() { RoleIds = [helper] });
        var botRole = guild.Role("bot", options: new() { Permissions = Permissions.ManageRoles });
        guild.SetMemberRoles(discord.ApplicationId, [botRole]);

        var json = Materialize(discord, discord.Interactions.SlashCommand("x", erin, general.Id).WithChannel("to", talk.Id));

        var user = Id(FakeDiscordState.DefaultEveryonePermissions | (1UL << 13));
        var app = Id(FakeDiscordState.DefaultEveryonePermissions | (1UL << 28));
        Assert.Equal(app, json.GetProperty("app_permissions").GetString());
        var channel = json.GetProperty("channel");
        Assert.Equal((user, app), (channel.GetProperty("permissions").GetString(), channel.GetProperty("app_permissions").GetString()));
        var resolved = json.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(talk.Id));
        Assert.Equal((user, app), (resolved.GetProperty("permissions").GetString(), resolved.GetProperty("app_permissions").GetString()));
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("field:channel")]
    [Parity("field:resolved")]
    public async Task Materialize_ChannelsWithOverwrites_CarryThePermissionsOfTheirOwnOverwrites()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var lab = guild.TextChannel("lab");
        var erin = guild.Member("erin");
        lab.SetPermissionOverwrite(guild.Id, deny: Permissions.AddReactions);
        lab.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ManageMessages);
        general.SetPermissionOverwrite(erin, allow: Permissions.Administrator);

        var json = Materialize(discord, discord.Interactions.SlashCommand("x", erin, general.Id).WithChannel("to", lab.Id));

        // The value shown keeps the ADMINISTRATOR bit of an overwrite, which implies no other permission (UR-212, step 8).
        const ulong Everyone = FakeDiscordState.DefaultEveryonePermissions;
        var user = Id(Everyone | (ulong)Permissions.Administrator);
        Assert.Equal(user, json.GetProperty("member").GetProperty("permissions").GetString());
        var channel = json.GetProperty("channel");
        Assert.Equal(
            (user, Id(Everyone)),
            (channel.GetProperty("permissions").GetString(), channel.GetProperty("app_permissions").GetString())
        );
        var resolved = json.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(lab.Id));
        const ulong InLab = Everyone & ~(ulong)Permissions.AddReactions;
        Assert.Equal(
            (Id(InLab), Id(InLab | (ulong)Permissions.ManageMessages)),
            (resolved.GetProperty("permissions").GetString(), resolved.GetProperty("app_permissions").GetString())
        );
    }

    [Fact]
    [Parity("field:resolved")]
    [Parity("option:7")]
    public async Task Materialize_ResolvedDMChannel_OmitsRecipientsAndPermissions()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);

        var json = Materialize(discord, discord.Interactions.SlashCommand("here", alice, dm.Id).WithChannel("where", dm.Id));

        Assert.Equal(1, json.GetProperty("channel").GetProperty("recipients").GetArrayLength());
        var resolved = json.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(dm.Id));
        Assert.Equal(["flags", "id", "type"], Names(resolved));
    }

    [Fact]
    [Parity("option:11")]
    public async Task Materialize_AttachmentOption_WritesAnEphemeralAttachment()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var json = Materialize(
            discord,
            discord.Interactions.SlashCommand("upload", alice, general.Id).WithAttachment("file", "a.txt", "hi"u8.ToArray())
        );

        var attachment = json.GetProperty("data").GetProperty("resolved").GetProperty("attachments").EnumerateObject().Single().Value;
        Assert.True(attachment.GetProperty("ephemeral").GetBoolean());
        Assert.False(attachment.TryGetProperty("content_type", out _));
    }

    [Fact]
    public async Task Materialize_SubMillisecondClock_StoresTheInstantReadByTheMutation()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(4_321)
        );
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var (creation, _) = discord.Interactions.Materialize(
            discord.Interactions.SlashCommand("ping", alice, general.Id),
            InteractionDelivery.Direct
        );

        Assert.Equal(clock.GetUtcNow(), creation.Interaction.CreatedAt);
        Assert.Equal(clock.GetUtcNow(), discord.State.FindInteraction(creation.Interaction.Id)!.CreatedAt);
    }
}
