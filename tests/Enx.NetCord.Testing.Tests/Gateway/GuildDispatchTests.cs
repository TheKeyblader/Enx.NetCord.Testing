using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03B: <c>GUILD_UPDATE</c> translated from <c>GuildUpdated</c>, and the bot leaving a guild (<c>MemberRemoved</c> of the bot, by
/// <c>DELETE /users/@me/guilds/{guild_id}</c> or <c>guild.RemoveMember</c>): <c>GUILD_DELETE</c> then the bot's <c>GUILD_MEMBER_REMOVE</c>
/// (<c>user.mdx</c>, « Leave Guild »; UR-025), then nothing more of that guild (ADR 0009, § 5), received by the real NetCord
/// <see cref="GatewayClient"/>.
/// </summary>
public sealed class GuildDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("GUILD_UPDATE")]
    public async Task ModifyGuild_Rename_GuildUpdateIsReceivedAndCached()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updates = new ConcurrentQueue<Guild>();
        client.GuildUpdate += updated =>
        {
            updates.Enqueue(updated);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var updated = Assert.Single(updates);
        Assert.Equal((guild.Id, "Renamed", guild.OwnerId), (updated.Id, updated.Name, updated.OwnerId));
        Assert.Equal([guild.Id, guild.BotRoleId!.Value, moderators], updated.Roles.Keys.Order()); // the bot's managed role included
        Assert.Equal("Renamed", client.Cache.Guilds[guild.Id].Name);
    }

    [Fact, Parity("GUILD_UPDATE")]
    public async Task ModifyGuild_RawShape_IsTheGuildObjectOfTheRestRoute()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);

        await rest.ModifyGuildAsync(guild.Id, o => o.Description = "About", cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "GUILD_UPDATE");
        await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);

        // The same object as GET /guilds/{guild_id}: same properties in the same order, no GUILD_CREATE extra field, no approximate count; then
        // guild_id, undocumented but sent by Discord (observed on 2026-12-27, UR-092) and read by NetCord, which drops the event without it.
        var restGuild = discord.Recorded.Requests[^1].ResponseBody!.Value;
        Assert.Equal([.. Names(restGuild), "guild_id"], Names(d));
        Assert.Equal(Id(guild.Id), d.GetProperty("guild_id").GetString());
        Assert.DoesNotContain("joined_at", Names(d));
        Assert.DoesNotContain("approximate_member_count", Names(d));
        Assert.Equal("About", d.GetProperty("description").GetString());
        Assert.Equal(
            [Id(guild.Id), Id(guild.BotRoleId!.Value)], // @everyone, then the bot's managed role
            d.GetProperty("roles").EnumerateArray().Select(role => role.GetProperty("id").GetString())
        );
    }

    [Fact, Parity("GUILD_UPDATE")]
    public async Task ModifyGuild_EmojiSeededAfterReadyWithoutItsIntent_GuildUpdateBringsItToTheCache()
    {
        // Without GUILD_EXPRESSIONS there is no GUILD_EMOJIS_UPDATE: the guild object of the next GUILD_UPDATE is what tells the new emoji.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var wave = guild.Emoji("wave");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        var party = guild.Emoji("party", options: new() { Animated = true });
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(before, client.SequenceNumber);
        Assert.Equal([wave], client.Cache.Guilds[guild.Id].Emojis.Keys);

        await client.Rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before + 1, client.SequenceNumber);
        var emojis = client.Cache.Guilds[guild.Id].Emojis;
        Assert.Equal([wave, party], emojis.Keys.Order());
        Assert.Equal(("party", true, true), (emojis[party].Name, emojis[party].Animated, emojis[party].Available));
    }

    [Fact, Parity("GUILD_CREATE"), Parity("GUILD_UPDATE")]
    public async Task SetFeatures_GuildWithAnAnnouncementChannel_OneGuildUpdateAndNothingElse()
    {
        // ADR 0018, § 2: losing NEWS touches no channel, so there is no CHANNEL_UPDATE either.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.News]);
        guild.AnnouncementChannel("news");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.All });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        guild.SetFeatures([GuildFeatures.Community, "DISCOVERABLE"]);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before + 1, client.SequenceNumber);
        var frames = discord.Recorded.GatewayFrames;
        Assert.Equal(["NEWS"], FeaturesOf(Assert.Single(frames, frame => frame.EventName == "GUILD_CREATE")));
        Assert.Equal(["COMMUNITY", "DISCOVERABLE"], FeaturesOf(Assert.Single(frames, frame => frame.EventName == "GUILD_UPDATE")));

        static IEnumerable<string?> FeaturesOf(RecordedGatewayFrame frame) =>
            frame.Data!.Value.GetProperty("features").EnumerateArray().Select(feature => feature.GetString());
    }

    [Fact, Parity("GUILD_UPDATE"), Parity("CHANNEL_DELETE")]
    public async Task DeleteChannel_DesignatedAsSystemChannel_GuildUpdateWithTheClearedSettingThenChannelDelete()
    {
        // Observed on 2026-12-10 (UR-016): GUILD_UPDATE comes before CHANNEL_DELETE and already carries system_channel_id: null.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var system = guild.TextChannel("system");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.ModifyGuildAsync(guild.Id, o => o.SystemChannelId = system.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(system.Id, client.Cache.Guilds[guild.Id].SystemChannelId);
        var events = new ConcurrentQueue<string>();
        client.GuildUpdate += updated =>
        {
            events.Enqueue($"update {updated.Id} system={updated.SystemChannelId?.ToString() ?? "null"}");
            return default;
        };
        client.GuildChannelDelete += channel =>
        {
            events.Enqueue($"delete {channel.Id}");
            return default;
        };

        await client.Rest.DeleteChannelAsync(system.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"update {guild.Id} system=null", $"delete {system.Id}"], events);
        Assert.Null(client.Cache.Guilds[guild.Id].SystemChannelId);
        Assert.False(client.Cache.Guilds[guild.Id].Channels.ContainsKey(system.Id));
    }

    [Fact, Parity("GUILD_UPDATE"), Parity("intents-filter")]
    public async Task ModifyGuild_WithoutGuildsIntent_GuildUpdateIsNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessages });
        var updates = 0;
        client.GuildUpdate += _ =>
        {
            Interlocked.Increment(ref updates);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        await client.Rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(0, updates);
        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("GUILD_DELETE"), Parity("GUILD_MEMBER_REMOVE"), Parity("membership-filter")]
    public async Task LeaveGuild_Bot_GuildDeleteThenItsOwnMemberRemoveThenNothingOfTheGuild()
    {
        // GUILD_DELETE then GUILD_MEMBER_REMOVE: user.mdx, « Leave Guild »; the order and the GUILD_DELETE shape are to be confirmed (UR-025, UR-002).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var other = discord.Seed.Guild("Other");
        var otherChannel = other.TextChannel("general");
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildMessages }
        );
        var events = new ConcurrentQueue<string>();
        client.GuildDelete += args =>
        {
            events.Enqueue($"delete {args.GuildId} unavailable={args.IsUnavailable}");
            return default;
        };
        client.GuildUserRemove += args =>
        {
            events.Enqueue($"remove {args.GuildId} {args.User.Id}");
            return default;
        };
        client.MessageCreate += message =>
        {
            events.Enqueue($"message {message.GuildId}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        general.Message("after", alice);
        guild.RemoveMember(alice);
        otherChannel.Message("elsewhere", other.Member("bob"));
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"delete {guild.Id} unavailable=False", $"remove {guild.Id} {discord.ApplicationId}", $"message {other.Id}"], events);
        Assert.False(client.Cache.Guilds.ContainsKey(guild.Id));
        Assert.True(client.Cache.Guilds.ContainsKey(other.Id));
    }

    [Fact, Parity("GUILD_DELETE"), Parity("GUILD_MEMBER_REMOVE")]
    public async Task RemoveMember_SeedRemovesTheBot_SameDispatchesAsLeaving()
    {
        // A bot removed by a moderator receives the same events as a bot that leaves: hypothesis (ADR 0004, amendment 04F, § 2; UR-025).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        var events = new ConcurrentQueue<string>();
        client.GuildDelete += args =>
        {
            events.Enqueue($"delete {args.GuildId} unavailable={args.IsUnavailable}");
            return default;
        };
        client.GuildUserRemove += args =>
        {
            events.Enqueue($"remove {args.GuildId} {args.User.Id}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.RemoveMember(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"delete {guild.Id} unavailable=False", $"remove {guild.Id} {discord.ApplicationId}"], events);
        Assert.False(client.Cache.Guilds.ContainsKey(guild.Id));
    }

    [Fact, Parity("GUILD_DELETE")]
    public async Task LeaveGuild_RawShape_GuildDeleteCarriesTheIdOnly()
    {
        // Without unavailable (ADR 0004, amendment 04B, § 3): hypothesis, to be confirmed (UR-002).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);

        await discord.CreateRestClient().LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "GUILD_DELETE");

        Assert.Equal(["id"], Names(d));
        Assert.Equal(Id(guild.Id), d.GetProperty("id").GetString());
    }

    [Fact, Parity("GUILD_DELETE"), Parity("intents-filter")]
    public async Task LeaveGuild_WithoutGuildMembersIntent_OnlyGuildDeleteIsReceived()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = default });
        var guild = discord.Seed.Guild("Test");
        using var guilds = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        using var messagesOnly = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessages });
        var received = new ConcurrentQueue<string>();
        foreach (var (name, client) in new[] { ("guilds", guilds), ("messages", messagesOnly) })
        {
            client.GuildDelete += args =>
            {
                received.Enqueue($"{name} delete {args.GuildId}");
                return default;
            };
            client.GuildUserRemove += args =>
            {
                received.Enqueue($"{name} remove {args.User.Id}");
                return default;
            };
            await client.StartAsync(cancellationToken: Ct);
            await discord.Gateway.WaitForReadyAsync(client, Ct);
        }

        await guilds.Rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"guilds delete {guild.Id}"], received);
    }

    [Fact, Parity("APPLICATION_COMMAND_PERMISSIONS_UPDATE")]
    public async Task SetCommandPermissions_WithoutAnyIntent_ApplicationCommandPermissionsUpdateIsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var moderators = guild.Role("Moderators");
        using var client = discord.CreateGatewayClient(new() { Intents = (GatewayIntents)0 });
        var updates = new ConcurrentQueue<ApplicationCommandGuildPermissions>();
        client.ApplicationCommandPermissionsUpdate += permissions =>
        {
            updates.Enqueue(permissions);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var beforeCommand = client.SequenceNumber;

        // Discord no longer sends APPLICATION_COMMAND_CREATE: creating the command sends nothing.
        var command = await client.Rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(beforeCommand, client.SequenceNumber);

        guild.SetCommandPermissions(
            command.Id,
            [
                new ApplicationCommandGuildPermissionProperties(alice, ApplicationCommandGuildPermissionType.User, true),
                new ApplicationCommandGuildPermissionProperties(moderators, ApplicationCommandGuildPermissionType.Role, false),
            ]
        );
        await discord.Gateway.FlushAsync(Ct);

        // The permissions sent one dispatch.
        Assert.Equal(beforeCommand + 1, client.SequenceNumber);
        var update = Assert.Single(updates);
        Assert.Equal((command.Id, discord.ApplicationId, guild.Id), (update.CommandId, update.ApplicationId, update.GuildId));
        Assert.Equal(
            [(moderators, ApplicationCommandGuildPermissionType.Role, false), (alice, ApplicationCommandGuildPermissionType.User, true)],
            update.Permissions.Values.Select(p => (p.Id, p.Type, p.Permission)).OrderBy(p => p.Type)
        );
    }
}
