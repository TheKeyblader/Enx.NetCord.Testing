using System.Collections.Concurrent;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03A: <c>CHANNEL_CREATE</c>, <c>CHANNEL_UPDATE</c>, <c>CHANNEL_DELETE</c>, <c>CHANNEL_PINS_UPDATE</c> and <c>TYPING_START</c> translated
/// from the facts of the state, received by the real NetCord <see cref="GatewayClient"/> (ADR 0009, § 5).
/// </summary>
public sealed class ChannelDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("CHANNEL_CREATE")]
    public async Task CreateGuildChannel_WithGuildsIntent_GuildChannelCreateIsReceivedAndCached()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var created = new ConcurrentQueue<IGuildChannel>();
        client.GuildChannelCreate += channel =>
        {
            created.Enqueue(channel);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var channel = await client.Rest.CreateGuildChannelAsync(
            guild.Id,
            new("general", ChannelType.TextGuildChannel),
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        var received = Assert.IsType<TextGuildChannel>(Assert.Single(created));
        Assert.Equal(channel.Id, received.Id);
        Assert.Equal(guild.Id, received.GuildId);
        Assert.Equal("general", received.Name);
        Assert.Equal("general", client.Cache.Guilds[guild.Id].Channels[channel.Id].Name);
    }

    [Fact, Parity("CHANNEL_UPDATE")]
    public async Task ModifyGuildChannel_Renamed_GuildChannelUpdateUpdatesTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updated = new ConcurrentQueue<IGuildChannel>();
        client.GuildChannelUpdate += channel =>
        {
            updated.Enqueue(channel);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal("renamed", Assert.Single(updated).Name);
        Assert.Equal("renamed", client.Cache.Guilds[guild.Id].Channels[general.Id].Name);
    }

    [Fact, Parity("CHANNEL_DELETE")]
    public async Task DeleteChannel_GuildChannel_GuildChannelDeleteRemovesItFromTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var deleted = new ConcurrentQueue<IGuildChannel>();
        client.GuildChannelDelete += channel =>
        {
            deleted.Enqueue(channel);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.True(client.Cache.Guilds[guild.Id].Channels.ContainsKey(general.Id));

        await client.Rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(general.Id, Assert.Single(deleted).Id);
        Assert.False(client.Cache.Guilds[guild.Id].Channels.ContainsKey(general.Id));
    }

    [Fact, Parity("CHANNEL_UPDATE"), Parity("CHANNEL_DELETE")]
    public async Task DeleteCategory_WithAChild_ChildUpdateThenCategoryDelete()
    {
        // ADR 0013, § 3: the child loses its parent (CHANNEL_UPDATE) in the same commit, before the category's CHANNEL_DELETE.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("archive");
        var child = category.TextChannel("old");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var events = new ConcurrentQueue<(string Event, ulong Id)>();
        client.GuildChannelUpdate += channel =>
        {
            events.Enqueue(("update", channel.Id));
            return default;
        };
        client.GuildChannelDelete += channel =>
        {
            events.Enqueue(("delete", channel.Id));
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.DeleteChannelAsync(category.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([("update", child.Id), ("delete", category.Id)], events);
        Assert.Null(((TextGuildChannel)client.Cache.Guilds[guild.Id].Channels[child.Id]).ParentId);
    }

    [Fact, Parity("CHANNEL_CREATE"), Parity("intents-filter")]
    public async Task ChannelEvents_WithoutGuildsIntent_AreNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessages });
        var received = 0;
        client.GuildChannelCreate += _ =>
        {
            Interlocked.Increment(ref received);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var start = client.SequenceNumber;

        var channel = await client.Rest.CreateGuildChannelAsync(
            guild.Id,
            new("general", ChannelType.TextGuildChannel),
            cancellationToken: Ct
        );
        await client.Rest.ModifyGuildChannelAsync(channel.Id, o => o.Name = "renamed", cancellationToken: Ct);
        await client.Rest.DeleteChannelAsync(channel.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(0, Volatile.Read(ref received));
        Assert.Equal(start, client.SequenceNumber);
    }

    [Fact, Parity("CHANNEL_CREATE"), Parity("membership-filter")]
    public async Task CreateChannel_InAGuildWithoutTheBot_IsNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var start = client.SequenceNumber;

        elsewhere.TextChannel("hidden");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(start, client.SequenceNumber);
    }

    [Fact, Parity("CHANNEL_CREATE"), Parity("CHANNEL_UPDATE"), Parity("CHANNEL_DELETE"), Parity("shard-routing")]
    public async Task GroupDm_CreateRenameLeave_ChannelEventsWithoutGuildUnderGuilds()
    {
        // ADR 0014, § 5 (UR-022, to be confirmed): CHANNEL_* of a group DM, without guild_id, under GUILDS, on shard 0.
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);
        var rest = discord.CreateRestClient();

        var group = discord.Seed.GroupDMChannel([alice, bob], "raid");
        var created = await ReceiveDispatchAsync(connection, "CHANNEL_CREATE");
        await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "raid night", cancellationToken: Ct);
        var updated = await ReceiveDispatchAsync(connection, "CHANNEL_UPDATE");
        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);
        var deleted = await ReceiveDispatchAsync(connection, "CHANNEL_DELETE");

        foreach (var d in new[] { created, updated, deleted })
        {
            Assert.Equal(Id(group.Id), d.GetProperty("id").GetString());
            Assert.Equal(3, d.GetProperty("type").GetInt32());
            Assert.False(d.TryGetProperty("guild_id", out _));
            Assert.Equal([Id(alice), Id(bob)], d.GetProperty("recipients").EnumerateArray().Select(u => u.GetProperty("id").GetString()));
        }

        Assert.Equal("raid", created.GetProperty("name").GetString());
        Assert.Equal("raid night", updated.GetProperty("name").GetString());
    }

    [Fact, Parity("CHANNEL_CREATE"), Parity("intents-filter")]
    public async Task GroupDm_WithoutGuildsIntent_IsNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.DirectMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var start = client.SequenceNumber;

        discord.Seed.GroupDMChannel([alice]);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(start, client.SequenceNumber);
    }

    [Fact, Parity("CHANNEL_CREATE")]
    public async Task DmChannelAndRecipientRemoval_DispatchNothing()
    {
        // Discord sends CHANNEL_CREATE for a guild channel only; a recipient leaving a group DM has no documented event (ADR 0014, § 5).
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob]);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.DirectMessages });
        var created = 0;
        client.GuildChannelCreate += _ =>
        {
            Interlocked.Increment(ref created);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var start = client.SequenceNumber;

        await client.Rest.GetDMChannelAsync(discord.Seed.User("carol"), cancellationToken: Ct);
        discord.Seed.DMChannel(alice);
        await client.Rest.GroupDMChannelDeleteUserAsync(group.Id, bob, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(0, Volatile.Read(ref created));
        Assert.Equal(start, client.SequenceNumber);
    }

    [Fact, Parity("CHANNEL_PINS_UPDATE")]
    public async Task PinAndUnpin_GuildChannel_ChannelPinsUpdateIsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("rules", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updates = new ConcurrentQueue<ChannelPinsUpdateEventArgs>();
        client.ChannelPinsUpdate += args =>
        {
            updates.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.PinMessageAsync(general.Id, message, cancellationToken: Ct);
        await client.Rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var all = updates.ToArray();
        Assert.Equal(2, all.Length);
        Assert.All(all, u => Assert.Equal((guild.Id, general.Id), (u.GuildId!.Value, u.ChannelId)));
        Assert.Equal(discord.State.Clock.GetUtcNow().ToUnixTimeSeconds(), all[0].LastPinTimestamp!.Value.ToUnixTimeSeconds());
        Assert.Null(all[1].LastPinTimestamp);
    }

    [Fact, Parity("CHANNEL_PINS_UPDATE")]
    public async Task PinAndUnpin_RawShape_LastPinTimestampAlwaysPresentWithSixDecimals()
    {
        // UR-017 (observed 2026-12-06): last_pin_timestamp always present, null without pin, six decimals and +00:00.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("rules", guild.Member("alice"));
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);
        var rest = discord.CreateRestClient();

        await rest.PinMessageAsync(general.Id, message, cancellationToken: Ct);
        var pinned = await ReceiveDispatchAsync(connection, "CHANNEL_PINS_UPDATE");
        await rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct);
        var unpinned = await ReceiveDispatchAsync(connection, "CHANNEL_PINS_UPDATE");

        Assert.Equal(["guild_id", "channel_id", "last_pin_timestamp"], Names(pinned));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{6}\+00:00$", pinned.GetProperty("last_pin_timestamp").GetString());
        Assert.Equal(Id(general.Id), unpinned.GetProperty("channel_id").GetString());
        Assert.Equal(JsonValueKind.Null, unpinned.GetProperty("last_pin_timestamp").ValueKind);
    }

    [Fact, Parity("CHANNEL_PINS_UPDATE"), Parity("intents-filter")]
    public async Task PinInDm_ReceivedUnderDirectMessagesNotGuilds()
    {
        // gateway.mdx, « List of Intents »: CHANNEL_PINS_UPDATE is under GUILDS in a guild and DIRECT_MESSAGES in a DM.
        await using var discord = FakeDiscord.Create();
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var guildsOnly = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        using var dms = discord.CreateGatewayClient(new() { Intents = GatewayIntents.DirectMessages });
        var received = new ConcurrentQueue<ChannelPinsUpdateEventArgs>();
        guildsOnly.ChannelPinsUpdate += args =>
        {
            received.Enqueue(args);
            return default;
        };
        dms.ChannelPinsUpdate += args =>
        {
            received.Enqueue(args);
            return default;
        };
        await guildsOnly.StartAsync(cancellationToken: Ct);
        await dms.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(guildsOnly, Ct);
        await discord.Gateway.WaitForReadyAsync(dms, Ct);

        var message = await dms.Rest.SendMessageAsync(dm.Id, "hello", cancellationToken: Ct);
        await dms.Rest.PinMessageAsync(dm.Id, message.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(received);
        Assert.Null(args.GuildId);
        Assert.Equal(dm.Id, args.ChannelId);
    }

    [Fact, Parity("TYPING_START")]
    public async Task TriggerTyping_GuildChannel_TypingStartCarriesTheMemberAndTheTime()
    {
        // The bot receives its own typing, with member (observed on 2026-12-27, UR-089).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageTyping });
        var typing = new ConcurrentQueue<TypingStartEventArgs>();
        client.TypingStart += args =>
        {
            typing.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.TriggerTypingAsync(general.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(typing);
        Assert.Equal((general.Id, guild.Id, discord.ApplicationId), (args.ChannelId, args.GuildId!.Value, args.UserId));
        Assert.Equal(discord.State.Clock.GetUtcNow().ToUnixTimeSeconds(), args.Timestamp.ToUnixTimeSeconds());
        Assert.Equal(discord.ApplicationId, args.User!.Id);
        Assert.Equal(guild.Id, args.User.GuildId);
    }

    [Fact, Parity("TYPING_START")]
    public async Task TriggerTyping_RawShape_TimestampInUnixSeconds()
    {
        // The bot receives its own typing, with member (observed on 2026-12-27, UR-089).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessageTyping);

        await discord.CreateRestClient().TriggerTypingAsync(general.Id, cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "TYPING_START");

        Assert.Equal(["channel_id", "guild_id", "user_id", "timestamp", "member"], Names(d));
        Assert.Equal(JsonValueKind.Number, d.GetProperty("timestamp").ValueKind);
        Assert.Equal(discord.State.Clock.GetUtcNow().ToUnixTimeSeconds(), d.GetProperty("timestamp").GetInt64());
        Assert.Equal(Id(discord.ApplicationId), d.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
    }

    [Fact, Parity("TYPING_START")]
    public async Task TriggerTyping_CategoryThenForum_OnlyTheForumIsAnnounced()
    {
        // UR-141 (observed 2026-12-27): nothing for a category, a TYPING_START with member for a forum.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("quiet");
        var forum = guild.ForumChannel("ideas");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageTyping });
        var typing = new ConcurrentQueue<TypingStartEventArgs>();
        client.TypingStart += args =>
        {
            typing.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.TriggerTypingAsync(category.Id, cancellationToken: Ct);
        await client.Rest.TriggerTypingAsync(forum.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(typing);
        Assert.Equal((forum.Id, discord.ApplicationId), (args.ChannelId, args.User!.Id));
    }

    [Fact, Parity("TYPING_START"), Parity("intents-filter")]
    public async Task TriggerTyping_InADm_RequiresDirectMessageTyping()
    {
        // The bot receives its own typing: observed in a guild on 2026-12-27 (UR-089), a DM by extrapolation.
        await using var discord = FakeDiscord.Create();
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var guildTyping = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessageTyping });
        using var dmTyping = discord.CreateGatewayClient(new() { Intents = GatewayIntents.DirectMessageTyping });
        var received = new ConcurrentQueue<(string Client, TypingStartEventArgs Args)>();
        guildTyping.TypingStart += args =>
        {
            received.Enqueue(("guild", args));
            return default;
        };
        dmTyping.TypingStart += args =>
        {
            received.Enqueue(("dm", args));
            return default;
        };
        await guildTyping.StartAsync(cancellationToken: Ct);
        await dmTyping.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(guildTyping, Ct);
        await discord.Gateway.WaitForReadyAsync(dmTyping, Ct);

        await dmTyping.Rest.TriggerTypingAsync(dm.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var (client, args) = Assert.Single(received);
        Assert.Equal("dm", client);
        Assert.Null(args.GuildId);
        Assert.Null(args.User);
    }
}
