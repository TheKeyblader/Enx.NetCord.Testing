using System.Collections.Concurrent;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Gateway;

/// <summary>
/// The audit log event received by the real NetCord <see cref="GatewayClient"/>: the entry checked against the schema of the REST resource,
/// which <c>events/gateway-events.mdx</c>, « Guild Audit Log Entry Create », refers to, with its one extra field.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class AuditLogEventConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    [Theory, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    [InlineData("raid")]
    [InlineData(null)]
    public async Task Entries_WithAndWithoutChangesAndOptions_HaveTheShapeOfTheResourceAndTheirGuild(string? reason)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        var general = guild.TextChannel("general");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var message = general.Message("spam", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildModeration });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        var properties = new RestRequestProperties { AuditLogReason = reason };

        await client.Rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Nickname = "Ali";
                o.RoleIds = [role];
            },
            properties,
            Ct
        );
        await client.Rest.DeleteMessageAsync(general.Id, message, properties, Ct);
        await client.Rest.KickGuildUserAsync(guild.Id, alice, properties, Ct);
        await client.Rest.BanGuildUserAsync(guild.Id, bob, properties: properties, cancellationToken: Ct);
        await client.Rest.UnbanGuildUserAsync(guild.Id, bob, properties, Ct);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        AssertEntries(discord, guild.Id, [24, 25, 72, 20, 22, 23]);
    }

    /// <summary>M4-REST-08D: the guild, the channels, the overwrites, the roles and the positions, with every type of value in <c>changes</c>.</summary>
    [Theory, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    [InlineData("tidy")]
    [InlineData(null)]
    public async Task Entries_OfTheStructureOfAGuild_HaveTheShapeOfTheResourceAndTheirGuild(string? reason)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildModeration });
        var received = new ConcurrentQueue<AuditLogEvent>();
        client.GuildAuditLogEntryCreate += entry =>
        {
            received.Enqueue(entry.ActionType);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        var rest = client.Rest;
        var properties = new RestRequestProperties { AuditLogReason = reason };

        await rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", properties, Ct);
        var role = await rest.CreateGuildRoleAsync(guild.Id, new() { Name = "Muted" }, properties, Ct);
        var forum = await rest.CreateGuildChannelAsync(
            guild.Id,
            new("help", ChannelType.ForumGuildChannel)
            {
                AvailableTags = [new("bug")],
                DefaultReactionEmoji = EmojiProperties.Standard("👍"),
            },
            properties,
            Ct
        );
        await rest.ModifyGuildChannelAsync(forum.Id, o => o.Name = "support", properties, Ct);
        var overwrite = new PermissionOverwriteProperties(role.Id, PermissionOverwriteType.Role) { Denied = Permissions.SendMessages };
        await rest.ModifyGuildChannelPermissionsAsync(forum.Id, overwrite, properties, Ct);
        overwrite.Allowed = Permissions.AddReactions;
        await rest.ModifyGuildChannelPermissionsAsync(forum.Id, overwrite, properties, Ct);
        await rest.DeleteGuildChannelPermissionAsync(forum.Id, role.Id, properties, Ct);
        await rest.ModifyGuildRoleAsync(guild.Id, role.Id, o => o.Hoist = true, properties, Ct);
        await rest.ModifyGuildRolePositionsAsync(guild.Id, [new(role.Id) { Position = 7 }], properties, Ct);
        await rest.ModifyGuildChannelPositionsAsync(guild.Id, [new(forum.Id) { Position = 4 }], properties, Ct);
        await rest.DeleteChannelAsync(forum.Id, properties, Ct);
        await rest.DeleteGuildRoleAsync(guild.Id, role.Id, properties, Ct);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        AssertEntries(discord, guild.Id, [1, 30, 10, 11, 13, 14, 15, 31, 33, 16, 12, 32]);

        // NetCord has no name for the two actions on positions: a bot reads their number.
        Assert.Equal([33, 16], received.Where(static action => !Enum.IsDefined(action)).Select(static action => (int)action));
    }

    /// <summary>M4-REST-08E: the invites, the webhooks, the emojis, the stickers and the threads.</summary>
    [Theory, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    [InlineData("tidy")]
    [InlineData(null)]
    public async Task Entries_OfTheResourcesOfAGuild_HaveTheShapeOfTheResourceAndTheirGuild(string? reason)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var forum = guild.ForumChannel("help");
        var tag = forum.Tag("bug");
        var role = guild.Role("VIPs");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildModeration });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        var rest = client.Rest;
        var properties = new RestRequestProperties { AuditLogReason = reason };
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var image = new ImageProperties(ImageFormat.Png, png);

        var invite = await rest.CreateGuildChannelInviteAsync(general.Id, new() { MaxAge = 3600, MaxUses = 5 }, properties, Ct);
        await rest.DeleteInviteAsync(invite.Code, properties, Ct);

        var webhook = await rest.CreateWebhookAsync(general.Id, new("hook") { Avatar = image }, properties, Ct);
        await rest.ModifyWebhookAsync(webhook.Id, o => o.Avatar = ImageProperties.Empty, properties, Ct);
        await rest.DeleteWebhookAsync(webhook.Id, properties, Ct);

        var emoji = await rest.CreateGuildEmojiAsync(guild.Id, new("wave", image), properties, Ct);
        await rest.ModifyGuildEmojiAsync(guild.Id, emoji.Id, o => o.AllowedRoles = [role], properties, Ct);
        await rest.DeleteGuildEmojiAsync(guild.Id, emoji.Id, properties, Ct);

        var file = new AttachmentProperties("wave", new MemoryStream(png));
        var sticker = await rest.CreateGuildStickerAsync(guild.Id, new(file, StickerFormat.Png, ["hello"]), properties, Ct);
        await rest.ModifyGuildStickerAsync(guild.Id, sticker.Id, o => o.Name = "party", properties, Ct);
        await rest.DeleteGuildStickerAsync(guild.Id, sticker.Id, properties, Ct);

        // A private thread has `invitable`, a post has `applied_tags`.
        var secret = new GuildThreadProperties("secret") { ChannelType = ChannelType.PrivateGuildThread };
        var thread = await rest.CreateGuildThreadAsync(general.Id, secret, properties, Ct);
        var content = new ForumGuildThreadProperties("broken", new() { Content = "it broke" }) { AppliedTags = [tag] };
        await rest.CreateForumGuildThreadAsync(forum.Id, content, properties, Ct);
        await rest.ModifyGuildChannelAsync(thread.Id, o => o.Archived = true, properties, Ct);
        await rest.DeleteChannelAsync(thread.Id, properties, Ct);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        AssertEntries(discord, guild.Id, [40, 42, 50, 51, 52, 60, 61, 62, 90, 91, 92, 110, 110, 111, 112]);
    }

    private static void AssertEntries(FakeDiscord discord, ulong guildId, int[] actions)
    {
        var entries = discord
            .Recorded.GatewayFrames.Where(static frame => frame.EventName == "GUILD_AUDIT_LOG_ENTRY_CREATE")
            .Select(static frame => frame.Data!.Value)
            .ToArray();
        Assert.Equal(actions, entries.Select(static entry => entry.GetProperty("action_type").GetInt32()));
        Assert.All(entries, entry =>
        {
            // « Guild Audit Log Entry Create Event Extra Fields »: guild_id, and the rest is the resource.
            Assert.Equal(ThreadShape.Id(guildId), entry.GetProperty("guild_id").GetString());
            ThreadShape.Conforms(WithoutGuild(entry), "AuditLogEntryResponse");
        });
    }

    private static JsonElement WithoutGuild(JsonElement entry) =>
        JsonSerializer.SerializeToElement(
            entry.EnumerateObject().Where(static property => property.Name != "guild_id").ToDictionary(p => p.Name, p => p.Value)
        );
}
