using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The audit log route (M4-REST-08A) driven through the real NetCord <see cref="RestClient"/>, with its response checked against the OpenAPI
/// contract in strict mode (<c>GuildAuditLogResponse</c>).
/// </summary>
[Trait("Category", "Conformance")]
public sealed class AuditLogConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/audit-logs")]
    public async Task GetGuildAuditLogAsync_EntriesWithAndWithoutAReason_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice, "spam", moderator);
        guild.RemoveMember(bob, moderator);

        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(2, entries.Count);
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/audit-logs");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/audit-logs")]
    public async Task GetGuildAuditLogAsync_EntriesWithChangesAndOptions_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var role = guild.Role("VIPs");
        var general = guild.TextChannel("general");
        var message = general.Message("rules", alice);
        using var rest = discord.CreateRestClient();
        guild.SetMemberRoles(alice, [role], moderator);
        guild.SetMemberNickname(alice, "Ali", moderator);
        guild.SetMemberNickname(alice, null, moderator);
        guild.SetMemberTimeout(alice, TimeSpan.FromMinutes(10), moderator);
        general.Pin(message, moderator);
        general.DeleteMessage(message, moderator);

        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(6, entries.Count);
        Assert.Equal((general.Id, 1), (entries[0].Options!.ChannelId!.Value, entries[0].Options!.Count!.Value));
        Assert.Equal(message, entries[1].Options!.MessageId);
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/audit-logs");
    }

    // The entries of the guild, the channels, the overwrites, the roles and the positions (M4-REST-08D): every type of value in
    // `changes`, and the options of an overwrite and of a batch.
    [Fact]
    [Parity("GET /guilds/{guild_id}/audit-logs")]
    public async Task GetGuildAuditLogAsync_EntriesOfTheStructureOfAGuild_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        var forum = await rest.CreateGuildChannelAsync(
            guild.Id,
            new("help", ChannelType.ForumGuildChannel)
            {
                AvailableTags = [new("bug")],
                DefaultReactionEmoji = EmojiProperties.Standard("👍"),
            },
            cancellationToken: Ct
        );
        var role = await rest.CreateGuildRoleAsync(guild.Id, new() { Name = "Muted" }, cancellationToken: Ct);
        await rest.ModifyGuildChannelPermissionsAsync(
            forum.Id,
            new(role.Id, PermissionOverwriteType.Role) { Denied = Permissions.SendMessages },
            cancellationToken: Ct
        );
        await rest.ModifyGuildRoleAsync(guild.Id, role.Id, o => o.Hoist = true, cancellationToken: Ct);
        await rest.ModifyGuildRolePositionsAsync(guild.Id, [new(role.Id) { Position = 7 }], cancellationToken: Ct);
        await rest.ModifyGuildChannelPositionsAsync(guild.Id, [new(forum.Id) { Position = 4 }], cancellationToken: Ct);
        await rest.DeleteChannelAsync(forum.Id, cancellationToken: Ct);
        await rest.DeleteGuildRoleAsync(guild.Id, role.Id, cancellationToken: Ct);

        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal([32, 12, 16, 33, 31, 13, 30, 10, 1], entries.Select(entry => (int)entry.ActionType));
        Assert.Equal((role.Id, "Muted"), (entries[5].Options!.Id!.Value, entries[5].Options!.RoleName!));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/audit-logs");
    }

    // The entries of the invites, the webhooks, the emojis and the threads (M4-REST-08E), with the `webhooks` and `threads` lists of the
    // response filled.
    [Fact]
    [Parity("GET /guilds/{guild_id}/audit-logs")]
    public async Task GetGuildAuditLogAsync_EntriesWithWebhooksAndThreads_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        await rest.CreateWebhookAsync(general.Id, new("hook"), cancellationToken: Ct);
        await rest.CreateGuildEmojiAsync(guild.Id, new("wave", new(ImageFormat.Png, Png)), cancellationToken: Ct);
        await rest.CreateGuildThreadAsync(
            general.Id,
            new GuildThreadProperties("topic") { ChannelType = ChannelType.PublicGuildThread },
            cancellationToken: Ct
        );

        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal([110, 60, 50, 40], entries.Select(entry => (int)entry.ActionType));
        Assert.Single(entries[0].Data.Webhooks);
        Assert.Single(entries[0].Data.Threads);
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/audit-logs");
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
}
