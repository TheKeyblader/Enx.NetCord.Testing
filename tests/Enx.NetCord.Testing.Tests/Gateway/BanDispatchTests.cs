using System.Collections.Concurrent;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03B: <c>GUILD_BAN_ADD</c> and <c>GUILD_BAN_REMOVE</c> translated from the ban facts of the state, received by the real NetCord
/// <see cref="GatewayClient"/> under <c>GUILD_MODERATION</c>, with the <c>GUILD_MEMBER_REMOVE</c> and the purge that a ban brings (UR-027).
/// </summary>
public sealed class BanDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("GUILD_BAN_ADD"), Parity("GUILD_MEMBER_REMOVE"), Parity("MESSAGE_DELETE_BULK"), Parity("MESSAGE_DELETE")]
    public async Task BanGuildUser_MemberWithMessages_MemberRemoveThenBanAddThenThePurge()
    {
        // The order of the facts: GUILD_MEMBER_REMOVE, GUILD_BAN_ADD, then one MESSAGE_DELETE_BULK or MESSAGE_DELETE per channel (hypothesis,
        // to be confirmed, UR-027).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var random = guild.TextChannel("random");
        var alice = guild.Member("alice");
        var first = general.Message("one", alice);
        var second = general.Message("two", alice);
        var third = random.Message("three", alice);
        using var client = discord.CreateGatewayClient(
            new()
            {
                Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildModeration | GatewayIntents.GuildMessages,
            }
        );
        var events = new ConcurrentQueue<string>();
        client.GuildUserRemove += args =>
        {
            events.Enqueue($"member-remove {args.GuildId} {args.User.Id}");
            return default;
        };
        client.GuildBanAdd += args =>
        {
            events.Enqueue($"ban-add {args.GuildId} {args.User.Id} {args.User.Username}");
            return default;
        };
        client.MessageDeleteBulk += args =>
        {
            events.Enqueue($"delete-bulk {args.ChannelId} {string.Join(',', args.MessageIds)}");
            return default;
        };
        client.MessageDelete += args =>
        {
            events.Enqueue($"delete {args.ChannelId} {args.MessageId}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.BanGuildUserAsync(guild.Id, alice, 3600, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [
                $"member-remove {guild.Id} {alice}",
                $"ban-add {guild.Id} {alice} alice",
                $"delete-bulk {general.Id} {first},{second}",
                $"delete {random.Id} {third}",
            ],
            events
        );
    }

    [Fact, Parity("GUILD_BAN_ADD"), Parity("GUILD_BAN_REMOVE")]
    public async Task BanThenRebanThenUnban_BanAddOnceThenBanRemove()
    {
        // A re-ban with another reason sends no second GUILD_BAN_ADD (BanUpdated is internal; hypothesis, UR-027).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildModeration });
        var events = new ConcurrentQueue<string>();
        client.GuildBanAdd += args =>
        {
            events.Enqueue($"add {args.GuildId} {args.User.Id}");
            return default;
        };
        client.GuildBanRemove += args =>
        {
            events.Enqueue($"remove {args.GuildId} {args.User.Id} {args.User.Username}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.BanGuildUserAsync(
            guild.Id,
            alice,
            properties: new RestRequestProperties { AuditLogReason = "first" },
            cancellationToken: Ct
        );
        await client.Rest.BanGuildUserAsync(
            guild.Id,
            alice,
            properties: new RestRequestProperties { AuditLogReason = "second" },
            cancellationToken: Ct
        );
        await client.Rest.UnbanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"add {guild.Id} {alice}", $"remove {guild.Id} {alice} alice"], events);
    }

    [Fact, Parity("GUILD_BAN_ADD")]
    public async Task SeedBan_RawShape_GuildIdAndUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildModeration);

        guild.Ban(alice, "spam");
        var d = await ReceiveDispatchAsync(connection, "GUILD_BAN_ADD");

        Assert.Equal(["guild_id", "user"], Names(d));
        Assert.Equal(Id(guild.Id), d.GetProperty("guild_id").GetString());
        Assert.Equal(Id(alice), d.GetProperty("user").GetProperty("id").GetString());
    }

    [Fact, Parity("GUILD_BAN_ADD"), Parity("GUILD_BAN_REMOVE"), Parity("intents-filter")]
    public async Task Bans_WithoutGuildModerationIntent_AreNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stranger = discord.Seed.User("stranger");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        await client.Rest.BanGuildUserAsync(guild.Id, stranger, cancellationToken: Ct);
        await client.Rest.UnbanGuildUserAsync(guild.Id, stranger, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, client.SequenceNumber);
    }
}
