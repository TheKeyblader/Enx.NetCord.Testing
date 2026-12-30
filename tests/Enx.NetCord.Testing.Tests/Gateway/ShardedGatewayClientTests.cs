using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01, M3-06: the real NetCord <see cref="ShardedGatewayClient"/> against the fake; <c>READY.guilds</c> and every dispatch routed by shard, with
/// the shard count of each session (ADR 0009, § 6).
/// </summary>
public sealed class ShardedGatewayClientTests
{
    // Explicit guild IDs whose millisecond decides the shard: (id >> 22) % 2.
    private const ulong EvenGuildId = 100_000_000_000UL << 22;
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A guild ID on a shard: 99 999 999 996 is a multiple of 3, 4 and 6, so the milliseconds after it are the shards in order.</summary>
    private static ulong GuildOn(int shard, int count = 4)
    {
        Assert.Equal(0UL, 99_999_999_996UL % (ulong)count);
        return (99_999_999_996UL + (ulong)shard) << 22;
    }

    private static ulong? GuildIdOf(JsonElement data) =>
        data.TryGetProperty("guild_id", out var id) ? ulong.Parse(id.GetString()!, CultureInfo.InvariantCulture) : null;

    [Fact, Parity("READY"), Parity("shard-routing")]
    public async Task StartAsync_TwoShards_EachReadyListsOnlyTheGuildsOfItsShard()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Even", id: EvenGuildId);
        discord.Seed.Guild("Odd", id: OddGuildId);
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        var readies = new ConcurrentDictionary<int, ReadyEventArgs>();
        sharded.Ready += (shard, args) =>
        {
            readies[shard.Shard!.Value.Id] = args;
            return default;
        };

        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        Assert.Equal(2, sharded.Count);
        Assert.Equal([EvenGuildId], readies[0].GuildIds);
        Assert.Equal([OddGuildId], readies[1].GuildIds);
        Assert.Equal(0, readies[0].Shard!.Value.Id);
        Assert.Equal(2, readies[0].Shard!.Value.Count);
        Assert.Equal(1, readies[1].Shard!.Value.Id);
        Assert.NotEqual(sharded[0].SessionId, sharded[1].SessionId);
    }

    [Fact, Parity("READY")]
    public async Task StartAsync_NoConfiguration_StartsOneShardWithoutAskingGatewayBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var sharded = discord.CreateShardedGatewayClient();

        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        var shard = Assert.Single(sharded);
        Assert.Equal(WebSocketStatus.Ready, shard.Status);
        Assert.Equal(new Shard(0, 1).Count, shard.Shard!.Value.Count);
        discord.Recorded.ShouldNotHaveRequested("GET /gateway/bot");
    }

    [Fact, Parity("shard-routing")]
    public async Task StartAsync_ShardRange_StartsOnlyTheseShardsWithoutAskingGatewayBot()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Shard 0 of 4", id: GuildOn(0));
        var second = discord.Seed.Guild("Shard 1 of 4", id: GuildOn(1));
        var third = discord.Seed.Guild("Shard 2 of 4", id: GuildOn(2));
        discord.Seed.Guild("Shard 3 of 4", id: GuildOn(3));
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 4, ShardRange = 1..3 });

        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        Assert.Equal([(1, 4), (2, 4)], sharded.Select(shard => (shard.Shard!.Value.Id, shard.Shard!.Value.Count)));
        Assert.Equal([second.Id], sharded.GetShard(1).Cache.Guilds.Keys);
        Assert.Equal([third.Id], sharded.GetShardForGuild(third.Id).Cache.Guilds.Keys);
        discord.Recorded.ShouldNotHaveRequested("GET /gateway/bot");
    }

    [Fact]
    public async Task CreateShardedGatewayClient_ShardRangeWithoutTotalShardCount_IsRefusedByNetCord()
    {
        // NetCord never asks GET /gateway/bot for the count of a range: it requires it. The fake does not hide that mistake of a configuration.
        await using var discord = FakeDiscord.Create();

        var error = Assert.Throws<InvalidOperationException>(() => discord.CreateShardedGatewayClient(new() { ShardRange = 0..2 }));

        Assert.Contains(nameof(ShardedGatewayClientConfiguration.TotalShardCount), error.Message, StringComparison.Ordinal);
    }

    [Fact, Parity("shard-routing"), Parity("MESSAGE_POLL_VOTE_ADD"), Parity("MESSAGE_POLL_VOTE_REMOVE")]
    public async Task Dispatches_ThreeShards_ReachTheOneShardOfTheirGuildAndShardZeroWithoutGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guilds = Enumerable.Range(0, 3).Select(shard => discord.Seed.Guild($"Shard {shard}", id: GuildOn(shard, 3))).ToList();
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 3, IntentsFactory = _ => GatewayIntents.All });
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);
        var mark = discord.GatewayServer.Frames.Snapshot().Count;

        // One gesture per domain on each guild: channel, message, reaction, poll vote, role, emoji, sticker, scheduled event, stage, auto
        // moderation, member, ban, invite, webhook; the last three with their audit log entries.
        foreach (var guild in guilds)
        {
            var channel = guild.TextChannel("general");
            var alice = guild.Member("alice");
            var message = channel.Message("hello", alice, options: new() { Poll = new(new() { Text = "Q" }, [new(new() { Text = "A" })]) });
            channel.Reaction(message, "👍", alice);
            channel.Vote(message, 1, alice);
            channel.RemoveVote(message, 1, alice);
            guild.Role("Helper");
            guild.Emoji("wave");
            guild.Sticker("hello");
            var stage = guild.StageChannel("stage");
            var scheduled = stage.ScheduledEvent("Town hall", alice, DateTimeOffset.UnixEpoch.AddYears(100));
            guild.SubscribeToScheduledEvent(scheduled, alice);
            guild.UnsubscribeFromScheduledEvent(scheduled, alice);
            guild.StartScheduledEvent(scheduled);
            await sharded.Rest.ModifyStageInstanceAsync(stage.Id, options => options.Topic = "Questions", cancellationToken: Ct);
            guild.DeleteScheduledEvent(scheduled);
            var rule = guild.AutoModerationRule(
                new(
                    "rule",
                    AutoModerationRuleEventType.MessageSend,
                    AutoModerationRuleTriggerType.Spam,
                    [new(AutoModerationActionType.BlockMessage)]
                )
                {
                    Enabled = true,
                }
            );
            channel.TriggerAutoModeration(rule, "spam", alice);
            await sharded.Rest.ModifyAutoModerationRuleAsync(guild.Id, rule, options => options.Name = "Renamed", cancellationToken: Ct);
            await sharded.Rest.DeleteAutoModerationRuleAsync(guild.Id, rule, cancellationToken: Ct);
            guild.Ban(alice, moderatorId: discord.ApplicationId);
            var invite = await sharded.Rest.CreateGuildChannelInviteAsync(channel.Id, cancellationToken: Ct);
            await sharded.Rest.DeleteInviteAsync(invite.Code, cancellationToken: Ct);
            await sharded.Rest.CreateWebhookAsync(channel.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        }

        var carol = discord.Seed.User("carol");
        discord.Seed.DMChannel(carol).Message("in private", carol);
        await sharded.Rest.ModifyCurrentUserAsync(user => user.Username = "Renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var shards = sharded.ToDictionary(shard => shard.SessionId!, shard => shard.Shard!.Value.Id);
        var received = discord
            .GatewayServer.Frames.Snapshot()
            .Skip(mark)
            .Where(frame => frame.EventName is not null)
            .Select(frame =>
                (Shard: shards[frame.SessionId!], Event: frame.EventName!, Guild: GuildIdOf(frame.ReadPayload()!.Value.GetProperty("d")))
            )
            .ToList();

        // Every dispatch of a guild is on its shard, and only there.
        string[] expected =
        [
            "CHANNEL_CREATE",
            "GUILD_MEMBER_ADD",
            "MESSAGE_CREATE",
            "MESSAGE_REACTION_ADD",
            "MESSAGE_POLL_VOTE_ADD",
            "MESSAGE_POLL_VOTE_REMOVE",
            "GUILD_ROLE_CREATE",
            "GUILD_EMOJIS_UPDATE",
            "GUILD_STICKERS_UPDATE",
            "CHANNEL_CREATE",
            "GUILD_SCHEDULED_EVENT_CREATE",
            "GUILD_SCHEDULED_EVENT_USER_ADD",
            "GUILD_SCHEDULED_EVENT_USER_REMOVE",
            "STAGE_INSTANCE_CREATE",
            "GUILD_SCHEDULED_EVENT_UPDATE",
            "STAGE_INSTANCE_UPDATE",
            "STAGE_INSTANCE_DELETE",
            "GUILD_SCHEDULED_EVENT_DELETE",
            "AUTO_MODERATION_RULE_CREATE",
            "AUTO_MODERATION_ACTION_EXECUTION",
            "AUTO_MODERATION_RULE_UPDATE",
            "AUTO_MODERATION_RULE_DELETE",
            "GUILD_MEMBER_REMOVE",
            "GUILD_BAN_ADD",
            "GUILD_AUDIT_LOG_ENTRY_CREATE",
            "INVITE_CREATE",
            "GUILD_AUDIT_LOG_ENTRY_CREATE",
            "INVITE_DELETE",
            "GUILD_AUDIT_LOG_ENTRY_CREATE",
            "WEBHOOKS_UPDATE",
            "GUILD_AUDIT_LOG_ENTRY_CREATE",
        ];
        for (var shard = 0; shard < guilds.Count; shard++)
        {
            var ofGuild = received.Where(r => r.Guild == guilds[shard].Id).ToList();
            Assert.Equal(expected.Order(StringComparer.Ordinal), ofGuild.Select(r => r.Event).Order(StringComparer.Ordinal));
            Assert.All(ofGuild, r => Assert.Equal(shard, r.Shard));
        }

        // What has no guild is on shard 0 only.
        Assert.Equal([(0, "MESSAGE_CREATE"), (0, "USER_UPDATE")], received.Where(r => r.Guild is null).Select(r => (r.Shard, r.Event)));
    }

    [Fact, Parity("shard-routing")]
    public async Task Dispatches_ClientsWithDifferentShardCounts_EachSessionUsesItsOwnCount()
    {
        // gateway.mdx, « Sharding »: sessions with different num_shards values may coexist, to move from one deployment to a larger one.
        await using var discord = FakeDiscord.Create();
        var guilds = Enumerable.Range(0, 6).Select(n => discord.Seed.Guild($"Guild {n}", id: GuildOn(n, 6))).ToList();
        using var single = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        using var two = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2, IntentsFactory = _ => GatewayIntents.Guilds });
        using var three = discord.CreateShardedGatewayClient(new() { TotalShardCount = 3, IntentsFactory = _ => GatewayIntents.Guilds });
        var received = new ConcurrentQueue<(int Count, int Shard, ulong Guild)>();
        single.GuildChannelCreate += args => Receive(1, 0, args.GuildId);
        two.GuildChannelCreate += (shard, args) => Receive(2, shard.Shard!.Value.Id, args.GuildId);
        three.GuildChannelCreate += (shard, args) => Receive(3, shard.Shard!.Value.Id, args.GuildId);

        await single.StartAsync(cancellationToken: Ct);
        await two.StartAsync(cancellationToken: Ct);
        await three.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(single, Ct);
        await discord.Gateway.WaitForReadyAsync(two, Ct);
        await discord.Gateway.WaitForReadyAsync(three, Ct);
        foreach (var guild in guilds)
        {
            guild.TextChannel("new");
        }

        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(6, single.Cache.Guilds.Count);
        Assert.All(two, shard => Assert.Equal(3, shard.Cache.Guilds.Count));
        Assert.All(three, shard => Assert.Equal(2, shard.Cache.Guilds.Count));
        var expected = guilds.SelectMany((guild, n) => new[] { (1, 0, guild.Id), (2, n % 2, guild.Id), (3, n % 3, guild.Id) });
        Assert.Equal(expected.Order(), received.Order());

        ValueTask Receive(int count, int shard, ulong guild)
        {
            received.Enqueue((count, shard, guild));
            return default;
        }
    }

    [Fact, Parity("shard-routing")]
    public async Task Dispatches_TwoClientsOnTheSameShard_BothReceiveThem()
    {
        // gateway.mdx, « Sharding »: « You can establish multiple sessions with the same [shard_id, num_shards] ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Odd", id: OddGuildId);
        using var first = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds, Shard = new Shard(1, 2) });
        using var second = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds, Shard = new Shard(1, 2) });
        await first.StartAsync(cancellationToken: Ct);
        await second.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(first, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        var channel = guild.TextChannel("new");
        await discord.Gateway.FlushAsync(Ct);

        Assert.True(first.Cache.Guilds[guild.Id].Channels.ContainsKey(channel.Id));
        Assert.True(second.Cache.Guilds[guild.Id].Channels.ContainsKey(channel.Id));
    }

    [Fact]
    public async Task WaitForReadyAsync_ShardedClientNotStarted_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        using var sharded = discord.CreateShardedGatewayClient();

        await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(sharded, Ct));
    }

    [Fact]
    public async Task WaitForReadyAsync_ShardedClientOfAnotherFake_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        await using var other = FakeDiscord.Create();
        using var sharded = other.CreateShardedGatewayClient();

        await Assert.ThrowsAsync<ArgumentException>(() => discord.Gateway.WaitForReadyAsync(sharded, Ct));
    }

    [Fact, Parity("privileged-4014")]
    public async Task WaitForReadyAsync_ShardRefused_ListsTheCloseCode()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = default });
        using var sharded = discord.CreateShardedGatewayClient(
            new()
            {
                TotalShardCount = 2,
                IntentsFactory = shard => shard.Id == 1 ? GatewayIntents.Guilds | GatewayIntents.GuildPresences : GatewayIntents.Guilds,
            }
        );

        await sharded.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(sharded, Ct));

        Assert.Contains("Shard 1 is not ready", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Shard 0", error.Message, StringComparison.Ordinal);
        Assert.Contains("4014", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateShardedGatewayClient_AfterDispose_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.CreateShardedGatewayClient());
    }
}
