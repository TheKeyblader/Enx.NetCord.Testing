using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-02: the initial <c>GUILD_CREATE</c> of a session and the one of a guild the bot joins, with the real NetCord
/// <see cref="GatewayClient"/> (ADR 0009, § 5 and § 6). The shape follows the observation of 2026-12-06 (UR-002): <c>READY.guilds</c>
/// is <c>{id, unavailable: true}</c>; the initial <c>GUILD_CREATE</c> carries <c>unavailable: false</c>, <c>joined_at</c>, <c>large</c>,
/// the total <c>member_count</c> and <c>members</c> reduced to the bot without <c>GUILD_PRESENCES</c>.
/// </summary>
public sealed class GuildCreateTests
{
    // Explicit guild IDs whose millisecond decides the shard: (id >> 22) % 2.
    private const ulong EvenGuildId = 100_000_000_000UL << 22;
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private static readonly DateTimeOffset FakeEpoch = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("GUILD_CREATE"), Parity("ready-guild-create")]
    public async Task StartAsync_WithGuildsIntent_InitialGuildCreateFillsTheCache()
    {
        // UR-002 (observed 2026-12-06): members reduced to the bot, member_count the total.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var lounge = guild.VoiceChannel("lounge");
        var mods = guild.Role("mods");
        guild.Member("alice");
        using var client = discord.CreateGatewayClient();
        var created = new ConcurrentQueue<GuildCreateEventArgs>();
        client.GuildCreate += args =>
        {
            created.Enqueue(args);
            return default;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var args = Assert.Single(created);
        Assert.Equal(guild.Id, args.GuildId);
        var cached = client.Cache.Guilds[guild.Id];
        Assert.Same(cached, args.Guild);
        Assert.Equal("Test", cached.Name);
        Assert.False(cached.IsUnavailable);
        Assert.False(cached.IsLarge);
        Assert.Equal(guild.OwnerId, cached.OwnerId);
        Assert.False(cached.IsOwner);
        Assert.Equal(3, cached.UserCount); // the owner, the bot and alice
        Assert.Equal(discord.ApplicationId, Assert.Single(cached.Users).Key);
        Assert.Equal(FakeEpoch, cached.JoinedAt);
        Assert.Equal([general.Id, lounge.Id], cached.Channels.Keys.Order());
        Assert.Equal(guild.Id, cached.Channels[general.Id].GuildId);
        Assert.Equal(new[] { guild.Id, guild.BotRoleId!.Value, mods }.Order(), cached.Roles.Keys.Order());
        Assert.Equal(2, client.SequenceNumber); // READY (1), GUILD_CREATE (2)

        // ADR 0019, § 3: the bot's managed role, at the last rank of a full guild, held by the bot.
        var bot = cached.Users[discord.ApplicationId];
        var botRole = cached.Roles[guild.BotRoleId!.Value];
        Assert.True(botRole.Managed);
        Assert.Equal(discord.ApplicationId, botRole.Tags?.BotId);
        Assert.Equal(bot.Username, botRole.Name);
        Assert.Equal(Permissions.Administrator, botRole.Permissions);
        Assert.Equal(249, botRole.RawPosition);
        Assert.Equal([botRole.Id], bot.RoleIds);
    }

    [Fact, Parity("GUILD_CREATE"), Parity("READY"), Parity("ready-guild-create")]
    public async Task Identify_InitialGuildCreate_HasTheObservedShape()
    {
        // UR-002 (observed 2026-12-06): READY.guilds = {id, unavailable: true}; GUILD_CREATE with the documented extra fields only.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Member("alice");
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.IdentifyAsync(connection, discord);
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);
        using var guildCreate = await GatewayTestSupport.ReceiveAsync(connection);

        var unavailable = Assert.Single(ready!.RootElement.GetProperty("d").GetProperty("guilds").EnumerateArray());
        Assert.Equal(["id", "unavailable"], unavailable.EnumerateObject().Select(p => p.Name));
        Assert.Equal(guild.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), unavailable.GetProperty("id").GetString());
        Assert.True(unavailable.GetProperty("unavailable").GetBoolean());

        var root = guildCreate!.RootElement;
        Assert.Equal("GUILD_CREATE", root.GetProperty("t").GetString());
        Assert.Equal(2, root.GetProperty("s").GetInt32());
        var d = root.GetProperty("d");
        Assert.False(d.GetProperty("unavailable").GetBoolean());
        Assert.False(d.GetProperty("large").GetBoolean());
        Assert.Equal(3, d.GetProperty("member_count").GetInt32());
        Assert.Equal(FakeEpoch, d.GetProperty("joined_at").GetDateTimeOffset());
        Assert.Equal(guild.OwnerId.ToString(System.Globalization.CultureInfo.InvariantCulture), d.GetProperty("owner_id").GetString());
        var member = Assert.Single(d.GetProperty("members").EnumerateArray());
        Assert.Equal(
            discord.ApplicationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            member.GetProperty("user").GetProperty("id").GetString()
        );
        // This guild has none of these; Identify_GuildWithEmojis_…, Identify_GuildWithEventsAndStages_… and EmojiGuildObjectTests have some.
        foreach (
            var empty in new[]
            {
                "emojis",
                "stickers",
                "voice_states",
                "threads",
                "presences",
                "stage_instances",
                "guild_scheduled_events",
                "soundboard_sounds",
            }
        )
        {
            Assert.Equal(0, d.GetProperty(empty).GetArrayLength());
        }

        Assert.False(d.TryGetProperty("approximate_member_count", out _));
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task Identify_GuildWithEmojis_GuildCreateCarriesThemWithoutTheirUser()
    {
        // The whole emojis in creation order, without `user`: hypothesis, to be confirmed (UR-081).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        var wave = guild.Emoji("wave", options: new() { Roles = [mods] });
        var party = guild.Emoji("party", options: new() { Animated = true, Available = false });
        discord.Seed.ApplicationEmoji("app"); // not an emoji of the guild
        using var connection = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds);

        var d = await DispatchTestSupport.ReceiveDispatchAsync(connection, "GUILD_CREATE");

        Assert.Equal(
            [
                $$"""{"id":"{{wave}}","name":"wave","roles":["{{mods}}"],"require_colons":true,"managed":false,"animated":false,"available":true}""",
                $$"""{"id":"{{party}}","name":"party","roles":[],"require_colons":true,"managed":false,"animated":true,"available":false}""",
            ],
            d.GetProperty("emojis").EnumerateArray().Select(emoji => emoji.GetRawText())
        );
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task Identify_GuildWithEventsAndStages_GuildCreateCarriesTheOnesUnderWay()
    {
        // The objects of the dispatches, so without user_count, and no completed or canceled event: hypotheses (UR-239).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stage = guild.StageChannel("stage");
        var voice = guild.VoiceChannel("lounge");
        var start = DateTimeOffset.UnixEpoch.AddYears(100);
        var live = stage.ScheduledEvent("Town hall", alice, start);
        guild.StartScheduledEvent(live);
        var planned = voice.ScheduledEvent("Games", alice, start);
        guild.SubscribeToScheduledEvent(planned, alice);
        var (canceled, completed) = (voice.ScheduledEvent("No", alice, start), voice.ScheduledEvent("Over", alice, start));
        guild.CancelScheduledEvent(canceled);
        guild.StartScheduledEvent(completed);
        guild.EndScheduledEvent(completed);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds }); // no GUILD_SCHEDULED_EVENTS

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var cached = client.Cache.Guilds[guild.Id];
        var open = Assert.Single(cached.StageInstances).Value;
        Assert.Equal((stage.Id, "Town hall"), (open.ChannelId, open.Topic));
        Assert.Equal(new[] { live, planned }.Order(), cached.ScheduledEvents.Keys.Order());
        Assert.Equal(
            (GuildScheduledEventStatus.Active, (ulong?)open.Id),
            (cached.ScheduledEvents[live].Status, cached.ScheduledEvents[live].EntityId)
        );

        var d = Assert.Single(discord.Recorded.GatewayFrames, frame => frame.EventName == "GUILD_CREATE").Data!.Value;
        Assert.Equal(
            DispatchTestSupport.Id(live),
            Assert.Single(d.GetProperty("stage_instances").EnumerateArray()).GetProperty("guild_scheduled_event_id").GetString()
        );
        Assert.All(d.GetProperty("guild_scheduled_events").EnumerateArray(), item =>
            Assert.False(item.TryGetProperty("user_count", out _))
        );

        // Interaction.Guild of a direct execution is read from the same shape.
        Guild? ofInteraction = null;
        await discord
            .Interactions.SlashCommand("ping", alice, guild.TextChannel("general").Id)
            .ExecuteAsync(
                interaction =>
                {
                    ofInteraction = interaction.Guild;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
        Assert.Equal(cached.ScheduledEvents.Keys.Order(), ofInteraction!.ScheduledEvents.Keys.Order());
        Assert.Equal(cached.StageInstances.Keys, ofInteraction.StageInstances.Keys);
    }

    [Fact, Parity("GUILD_CREATE"), Parity("CHANNEL_UPDATE")]
    public async Task StartAsync_ChannelWhosePinsAreAllGone_LastPinTimestampIsNullInGuildCreateOnly()
    {
        // UR-142 (observed 2026-12-27): absent from a channel that was never pinned, null for a text channel pinned then unpinned (a voice
        // channel by extrapolation), and absent from CHANNEL_UPDATE in every case. UR-143: a deleted pin leaves its date.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var never = guild.TextChannel("never");
        var unpinned = guild.TextChannel("unpinned");
        var voice = guild.VoiceChannel("voice");
        var pinned = guild.TextChannel("pinned");
        var deleted = guild.TextChannel("deleted");
        var needless = guild.TextChannel("needless");
        var refreshed = guild.TextChannel("refreshed");
        var inNeedless = needless.Message("rules", alice);
        var inRefreshed = refreshed.Message("rules", alice);
        var otherInRefreshed = refreshed.Message("never pinned", alice);
        var inUnpinned = unpinned.Message("rules", alice);
        var inVoice = voice.Message("rules", alice);
        var inPinned = pinned.Message("rules", alice);
        var inDeleted = deleted.Message("rules", alice);
        never.Message("rules", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.Rest.PinMessageAsync(unpinned.Id, inUnpinned, cancellationToken: Ct);
        await client.Rest.UnpinMessageAsync(unpinned.Id, inUnpinned, cancellationToken: Ct);
        await client.Rest.PinMessageAsync(voice.Id, inVoice, cancellationToken: Ct);
        await client.Rest.UnpinMessageAsync(voice.Id, inVoice, cancellationToken: Ct);
        await client.Rest.PinMessageAsync(pinned.Id, inPinned, cancellationToken: Ct);
        await client.Rest.PinMessageAsync(deleted.Id, inDeleted, cancellationToken: Ct);
        await client.Rest.DeleteMessageAsync(deleted.Id, inDeleted, cancellationToken: Ct);
        await client.Rest.UnpinMessageAsync(needless.Id, inNeedless, cancellationToken: Ct);
        await client.Rest.PinMessageAsync(refreshed.Id, inRefreshed, cancellationToken: Ct);
        await client.Rest.DeleteMessageAsync(refreshed.Id, inRefreshed, cancellationToken: Ct);
        await client.Rest.UnpinMessageAsync(refreshed.Id, otherInRefreshed, cancellationToken: Ct);

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.ModifyGuildChannelAsync(unpinned.Id, options => options.Name = "renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var created = LastDispatch(discord, "GUILD_CREATE");
        Assert.Null(LastPinKind(ChannelIn(created, never.Id)));
        Assert.Equal(JsonValueKind.Null, LastPinKind(ChannelIn(created, unpinned.Id)));
        Assert.Equal(JsonValueKind.Null, LastPinKind(ChannelIn(created, voice.Id)));
        Assert.Equal(JsonValueKind.String, LastPinKind(ChannelIn(created, pinned.Id)));
        Assert.Equal(JsonValueKind.String, LastPinKind(ChannelIn(created, deleted.Id)));
        Assert.Null(LastPinKind(ChannelIn(created, needless.Id))); // unpinned without ever having had a pin (extrapolated)
        Assert.Equal(JsonValueKind.Null, LastPinKind(ChannelIn(created, refreshed.Id))); // the unpin drops the date of the deleted pin
        Assert.Null(LastPinKind(LastDispatch(discord, "CHANNEL_UPDATE")));
        var cached = Assert.IsType<TextGuildChannel>(client.Cache.Guilds[guild.Id].Channels[unpinned.Id]);
        Assert.Equal(("renamed", null), (cached.Name, cached.LastPin));
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task SeedMember_BotRejoinsAGuildWithAnUnpinnedChannel_LastPinTimestampIsNull()
    {
        // The GUILD_CREATE of an arrival has the shape of the initial one: UR-142, by extrapolation.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("rules", guild.Member("alice"));
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.PinMessageAsync(general.Id, message, cancellationToken: Ct);
        await client.Rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct);

        guild.RemoveMember(discord.ApplicationId);
        guild.Member(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(2, discord.Recorded.GatewayFrames.Count(frame => frame.EventName == "GUILD_CREATE"));
        Assert.Equal(JsonValueKind.Null, LastPinKind(ChannelIn(LastDispatch(discord, "GUILD_CREATE"), general.Id)));
    }

    [Fact, Parity("READY"), Parity("GUILD_CREATE"), Parity("intents-filter")]
    public async Task StartAsync_WithoutGuildsIntent_ReadyListsTheGuildAndNoGuildCreateFollows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessages });
        ReadyEventArgs? ready = null;
        client.Ready += args =>
        {
            ready = args;
            return default;
        };
        var created = 0;
        client.GuildCreate += _ =>
        {
            Interlocked.Increment(ref created);
            return default;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        discord.Seed.Guild("Later"); // a guild created with the bot: no GUILD_CREATE either
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([guild.Id], ready!.GuildIds);
        Assert.Equal(0, Volatile.Read(ref created));
        Assert.Equal(1, client.SequenceNumber); // READY only
    }

    [Fact, Parity("GUILD_CREATE"), Parity("membership-filter")]
    public async Task SeedMember_BotJoinsAGuildCreatedWithoutIt_DispatchesTheCompleteGuildOnce()
    {
        // ADR 0009, § 5: nothing of the guild before the join, then GUILD_CREATE complete; no GUILD_MEMBER_ADD for the bot (UR-002).
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = discord.CreateGatewayClient();
        var created = new ConcurrentQueue<GuildCreateEventArgs>();
        client.GuildCreate += args =>
        {
            created.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var general = elsewhere.TextChannel("general"); // before the join: not dispatched
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(created);
        Assert.Equal(1, client.SequenceNumber);

        elsewhere.Member(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(created);
        Assert.Equal(elsewhere.Id, args.GuildId);
        var cached = client.Cache.Guilds[elsewhere.Id];
        Assert.Equal(2, cached.UserCount); // the owner and the bot
        Assert.Equal(discord.ApplicationId, Assert.Single(cached.Users).Key);
        Assert.Equal(general.Id, Assert.Single(cached.Channels).Key);
        Assert.Equal(elsewhere.OwnerId, cached.OwnerId);
        Assert.Equal(2, client.SequenceNumber); // GUILD_CREATE only: the bot's MemberAdded produces nothing
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task SeedGuild_CreatedWithTheBotAfterReady_DispatchesGuildCreate()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        var created = new ConcurrentQueue<GuildCreateEventArgs>();
        client.GuildCreate += args =>
        {
            created.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var guild = discord.Seed.Guild("Fresh");
        var hidden = discord.Seed.Guild("Hidden", withBot: false);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(guild.Id, Assert.Single(created).GuildId);
        Assert.False(client.Cache.Guilds.ContainsKey(hidden.Id));
        Assert.Equal(2, client.Cache.Guilds[guild.Id].UserCount);
        var roles = client.Cache.Guilds[guild.Id].Roles;
        Assert.Equal(new[] { guild.Id, guild.BotRoleId!.Value }.Order(), roles.Keys.Order()); // @everyone and the bot's managed role
        Assert.Equal([guild.BotRoleId!.Value], client.Cache.Guilds[guild.Id].Users[discord.ApplicationId].RoleIds);
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task StartAsync_BotOwnsTheGuild_GuildCreateReportsItAsOwner()
    {
        await using var discord = FakeDiscord.Create();
        var mine = discord.Seed.Guild("Mine", ownerId: discord.ApplicationId);
        using var client = discord.CreateGatewayClient();

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var cached = client.Cache.Guilds[mine.Id];
        Assert.True(cached.IsOwner);
        Assert.Equal(1, cached.UserCount);
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task StartAsync_WithGuildPresences_GuildCreateListsEveryMemberUpToTheLargeThreshold()
    {
        // gateway-events.mdx, « Guild Create »: members beyond the bot only with GUILD_PRESENCES.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildPresences });

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var cached = client.Cache.Guilds[guild.Id];
        Assert.False(cached.IsLarge);
        Assert.Equal(new[] { guild.OwnerId, discord.ApplicationId, alice }.Order(), cached.Users.Keys.Order());
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task StartAsync_MoreMembersThanTheLargeThreshold_GuildIsLargeAndListsOnlyMembersWithARoleOrTheBot()
    {
        // gateway-events.mdx, « Request Guild Members »: above large_threshold, only online members, members with a role, a nickname
        // or in voice; nobody is online here, so only the moderator and the bot.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Big");
        var mods = guild.Role("mods");
        for (var i = 0; i < 49; i++)
        {
            guild.Member($"user{i}");
        }

        var moderator = guild.Member("moderator");
        using var rest = discord.CreateRestClient();
        await rest.AddGuildUserRoleAsync(guild.Id, moderator, mods, cancellationToken: Ct);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildPresences });

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var cached = client.Cache.Guilds[guild.Id];
        Assert.Equal(52, cached.UserCount); // owner, bot, 49 users, moderator: more than 50
        Assert.True(cached.IsLarge);
        Assert.Equal(new[] { discord.ApplicationId, moderator }.Order(), cached.Users.Keys.Order());
    }

    [Theory, Parity("GUILD_CREATE")]
    [InlineData(GatewayIntents.Guilds | GatewayIntents.GuildPresences, false, new[] { "alice", "bob" })] // hypothesis: no offline member (UR-150)
    [InlineData(GatewayIntents.Guilds | GatewayIntents.GuildPresences, true, new[] { "alice", "bob" })] // documented: « only include non-offline members »
    [InlineData(GatewayIntents.Guilds, false, new[] { "bob" })] // documented: « your bot and users in voice channels »
    public async Task StartAsync_MembersOnline_GuildCreateHasThePresencesOfTheListedMembers(
        GatewayIntents intents,
        bool large,
        string[] expected
    )
    {
        // Alice and bob are online, bob and carol in voice; dave went offline, erin is a member without a presence.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var ids = new[] { "alice", "bob", "carol", "dave", "erin" }.ToDictionary(name => name, name => guild.Member(name));
        for (var i = 0; large && i < 50; i++)
        {
            guild.Member($"user{i}");
        }

        var lounge = guild.VoiceChannel("lounge");
        lounge.Join(ids["bob"]);
        lounge.Join(ids["carol"]);
        discord.Seed.SetPresence(ids["bob"], UserStatusType.DoNotDisturb);
        discord.Seed.SetPresence(ids["alice"], UserStatusType.Idle);
        discord.Seed.SetPresence(ids["dave"], UserStatusType.Online);
        discord.Seed.SetPresence(ids["dave"], UserStatusType.Offline);
        discord.Seed.SetPresence(discord.Seed.User("stranger"), UserStatusType.Online);
        using var client = discord.CreateGatewayClient(new() { Intents = intents });

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var cached = client.Cache.Guilds[guild.Id];
        Assert.Equal(large, cached.IsLarge);
        Assert.Equal(expected.Select(name => ids[name]).Order(), cached.Presences.Keys.Order());
        Assert.Equal((guild.Id, UserStatusType.DoNotDisturb), (cached.Presences[ids["bob"]].GuildId, cached.Presences[ids["bob"]].Status));
        if (large)
        {
            // « online, have a role, have a nickname, or are in a voice channel »: alice is there because she is online.
            Assert.Equal(new[] { discord.ApplicationId, ids["alice"], ids["bob"], ids["carol"] }.Order(), cached.Users.Keys.Order());
        }
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task Identify_MembersOnline_PresencesHaveNoGuildIdAndAreOrderedByUserId()
    {
        // Hypothesis (UR-150): the object of PRESENCE_UPDATE without guild_id.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        discord.Seed.SetPresence(bob, UserStatusType.Online, new() { Activities = [new("chess")], Platforms = [Platform.Mobile] });
        discord.Seed.SetPresence(alice, UserStatusType.Idle);
        using var connection = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildPresences);

        var guildCreate = await DispatchTestSupport.ReceiveDispatchAsync(connection, "GUILD_CREATE");

        using var expected = JsonDocument.Parse(
            $$$"""
            [
              {"user":{"id":"{{{alice}}}"},"status":"idle","activities":[],"client_status":{"desktop":"idle"}},
              {"user":{"id":"{{{bob}}}"},"status":"online","activities":[{"name":"chess","type":0,"created_at":{{{FakeEpoch.ToUnixTimeMilliseconds()}}}}],"client_status":{"mobile":"online"}}
            ]
            """
        );
        var presences = guildCreate.GetProperty("presences");
        Assert.True(JsonElement.DeepEquals(expected.RootElement, presences), presences.GetRawText());
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task SeedMember_BotJoinsAGuildWithMembersOnline_EachSessionReceivesThePresencesOfItsIntents()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var alice = elsewhere.Member("alice");
        discord.Seed.SetPresence(alice, UserStatusType.Online);
        using var with = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildPresences });
        using var without = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await with.StartAsync(cancellationToken: Ct);
        await without.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(with, Ct);
        await discord.Gateway.WaitForReadyAsync(without, Ct);

        elsewhere.Member(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([alice], with.Cache.Guilds[elsewhere.Id].Presences.Keys);
        Assert.Empty(without.Cache.Guilds[elsewhere.Id].Presences);
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task StartAsync_LargeThresholdAboveTheMemberCount_GuildIsNotLarge()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Big");
        for (var i = 0; i < 49; i++)
        {
            guild.Member($"user{i}");
        }

        using var client = discord.CreateGatewayClient(new() { LargeThreshold = 250 });

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.False(client.Cache.Guilds[guild.Id].IsLarge);
        Assert.Equal(51, client.Cache.Guilds[guild.Id].UserCount);
    }

    [Fact, Parity("GUILD_CREATE"), Parity("resume-replay")]
    public async Task ResumeAsync_FromBeforeTheInitialGuildCreate_ReplaysIt()
    {
        // UR-039 (8), observed: a valid RESUME replays the GUILD_CREATE, then RESUMED.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient();
        var created = 0;
        client.GuildCreate += _ =>
        {
            Interlocked.Increment(ref created);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sessionId = client.SessionId!;

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, 1, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(2, Volatile.Read(ref created));
        Assert.Equal(3, client.SequenceNumber); // READY (1), GUILD_CREATE (2), RESUMED (3)
        Assert.True(client.Cache.Guilds.ContainsKey(guild.Id));
    }

    [Fact, Parity("GUILD_CREATE"), Parity("shard-routing")]
    public async Task ShardedClient_GuildCreate_ReachesOnlyTheShardOfTheGuild()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Even", id: EvenGuildId);
        var odd = discord.Seed.Guild("Odd", id: OddGuildId, withBot: false);
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        var created = new ConcurrentQueue<(int Shard, ulong GuildId)>();
        sharded.GuildCreate += (shard, args) =>
        {
            created.Enqueue((shard.Shard!.Value.Id, args.GuildId));
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        odd.Member(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(0, EvenGuildId), (1, OddGuildId)], created.Order());
        Assert.Equal([EvenGuildId], sharded[0].Cache.Guilds.Keys);
        Assert.Equal([OddGuildId], sharded[1].Cache.Guilds.Keys);
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task Identify_SecondSessionAfterTheJoin_ReceivesTheGuildOnlyOnce()
    {
        // The initialization barrier (ADR 0009, § 5): a session identified after the join gets the guild in its initial GUILD_CREATE,
        // not a second time from the BotJoinedGuild fact it already reflects.
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var first = discord.CreateGatewayClient();
        await first.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(first, Ct);
        elsewhere.Member(discord.ApplicationId);

        using var second = discord.CreateGatewayClient();
        var created = 0;
        second.GuildCreate += _ =>
        {
            Interlocked.Increment(ref created);
            return default;
        };
        await second.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        Assert.Equal(1, Volatile.Read(ref created));
        Assert.Equal(2, second.SequenceNumber);
        Assert.Equal(2, first.SequenceNumber);
    }

    [Fact, Parity("op 2")]
    public async Task Identify_LargeThresholdBelow50_IsClampedTo50()
    {
        // Observed (UR-083; UR-039, step 15.a): 1 is accepted, and not used as sent.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":2,"d":{"token":"{{{discord.Token.RawToken}}}","properties":{},"intents":1,"large_threshold":1}}"""
        );
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);
        using var guildCreate = await GatewayTestSupport.ReceiveAsync(connection);

        // Two members: large with a threshold of 1, not with the clamped 50.
        Assert.Equal(JsonValueKind.False, guildCreate!.RootElement.GetProperty("d").GetProperty("large").ValueKind);
        Assert.Equal(
            guild.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            guildCreate.RootElement.GetProperty("d").GetProperty("id").GetString()
        );
    }

    [Fact, Parity("op 2")]
    public async Task Identify_LargeThresholdAbove250_IsClampedTo250()
    {
        // Observed (UR-083; UR-039, step 15.b): 300 is accepted. That it counts as 250 is extrapolated.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Big");
        for (var i = 0; i < 249; i++)
        {
            guild.Member($"user{i}");
        }

        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":2,"d":{"token":"{{{discord.Token.RawToken}}}","properties":{},"intents":1,"large_threshold":300}}"""
        );
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);
        using var guildCreate = await GatewayTestSupport.ReceiveAsync(connection);

        // 251 members (owner, bot, 249 users): not large with a threshold of 300, large with the clamped 250.
        var d = guildCreate!.RootElement.GetProperty("d");
        Assert.Equal(251, d.GetProperty("member_count").GetInt32());
        Assert.Equal(JsonValueKind.True, d.GetProperty("large").ValueKind);
    }

    private static JsonElement LastDispatch(FakeDiscord discord, string eventName) =>
        discord.Recorded.GatewayFrames.Last(frame => frame.EventName == eventName).Data!.Value;

    private static JsonElement ChannelIn(JsonElement guildCreate, ulong channelId) =>
        guildCreate
            .GetProperty("channels")
            .EnumerateArray()
            .Single(channel => channel.GetProperty("id").GetString() == DispatchTestSupport.Id(channelId));

    // The kind of last_pin_timestamp in a channel object, or null when the property is absent.
    private static JsonValueKind? LastPinKind(JsonElement channel) =>
        channel.TryGetProperty("last_pin_timestamp", out var lastPin) ? lastPin.ValueKind : null;
}
