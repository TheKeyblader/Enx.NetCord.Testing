using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-07C: <c>PRESENCE_UPDATE</c> of a user other than the bot, set by the seed (ADR 0004, amendment 04O). The docs only guarantee the <c>id</c> of
/// <c>user</c>: the shape is a hypothesis (UR-150), as is the silence when an online member joins or leaves (UR-151). The opcode 3 of the bot is in
/// <see cref="PresenceUpdateTests"/>.
/// </summary>
public sealed class PresenceDispatchTests
{
    private const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildPresences;

    // The default clock of the fake.
    private static readonly DateTimeOffset FakeEpoch = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory, Parity("PRESENCE_UPDATE")]
    [InlineData((int)UserStatusType.Online, """{"desktop":"online"}""", "online")]
    [InlineData((int)UserStatusType.Idle, """{"desktop":"idle"}""", "idle")]
    [InlineData((int)UserStatusType.DoNotDisturb, """{"desktop":"dnd"}""", "dnd")]
    [InlineData((int)UserStatusType.Offline, "{}", "offline")]
    public async Task SetPresence_EachStatus_HasTheRawForm(int status, string clientStatus, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        if (status == (int)UserStatusType.Offline)
        {
            discord.Seed.SetPresence(alice, UserStatusType.Online); // already offline otherwise: nothing would change
        }

        using var connection = await IdentifyRawAsync(discord, Intents);

        discord.Seed.SetPresence(alice, (UserStatusType)status);
        var presence = await ReceiveDispatchAsync(connection, "PRESENCE_UPDATE");

        AssertJson(
            $$"""{"user":{"id":"{{alice}}"},"guild_id":"{{guild.Id}}","status":"{{expected}}","activities":[],"client_status":{{clientStatus}}}""",
            presence
        );
    }

    [Fact, Parity("PRESENCE_UPDATE")]
    public async Task SetPresence_ActivitiesAndPlatforms_HaveTheRawForm()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var connection = await IdentifyRawAsync(discord, Intents);

        discord.Seed.SetPresence(
            alice,
            UserStatusType.DoNotDisturb,
            new()
            {
                Activities =
                [
                    new("Rocket League"),
                    new("Custom Status", UserActivityType.Custom) { State = "brb" },
                    new("Twitch", UserActivityType.Streaming) { Details = "speedrun", Url = "https://twitch.tv/alice" },
                ],
                Platforms = [Platform.Web, Platform.Mobile, Platform.Desktop],
            }
        );
        var presence = await ReceiveDispatchAsync(connection, "PRESENCE_UPDATE");

        // The optional fields of an activity are omitted, created_at is in Unix milliseconds.
        var createdAt = FakeEpoch.ToUnixTimeMilliseconds();
        AssertJson(
            $$"""
            [
              {"name":"Rocket League","type":0,"created_at":{{createdAt}}},
              {"name":"Custom Status","type":4,"created_at":{{createdAt}},"state":"brb"},
              {"name":"Twitch","type":1,"created_at":{{createdAt}},"details":"speedrun","url":"https://twitch.tv/alice"}
            ]
            """,
            presence.GetProperty("activities")
        );
        AssertJson("""{"desktop":"dnd","mobile":"dnd","web":"dnd"}""", presence.GetProperty("client_status"));
    }

    [Fact, Parity("PRESENCE_UPDATE")]
    public async Task SetPresence_ConnectedClient_RaisesPresenceUpdateAndKeepsTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var seen = Observe(client);

        discord.Seed.SetPresence(
            alice,
            UserStatusType.Idle,
            new() { Activities = [new("chess", UserActivityType.Competing) { Details = "blitz" }], Platforms = [Platform.Web] }
        );

        // The same presence again: nothing changes.
        discord.Seed.SetPresence(
            alice,
            UserStatusType.Idle,
            new() { Activities = [new("chess", UserActivityType.Competing) { Details = "blitz" }], Platforms = [Platform.Web] }
        );
        await discord.Gateway.FlushAsync(Ct);

        var presence = Assert.Single(seen);
        Assert.Equal((alice, guild.Id, UserStatusType.Idle), (presence.User.Id, presence.GuildId, presence.Status));
        Assert.Null(presence.User.Username); // the user is reduced to its ID
        var activity = Assert.Single(presence.Activities);
        Assert.Equal(
            ("chess", UserActivityType.Competing, "blitz", FakeEpoch),
            (activity.Name, activity.Type, activity.Details, activity.CreatedAt)
        );
        Assert.Null(activity.State);
        Assert.Null(activity.Url);
        Assert.Equal([new(Platform.Web, UserStatusType.Idle)], presence.Platform);
        Assert.Same(presence, client.Cache.Guilds[guild.Id].Presences[alice]);

        discord.Seed.SetPresence(alice, UserStatusType.Offline);
        await discord.Gateway.FlushAsync(Ct);

        var offline = seen.Last();
        Assert.Equal((2, UserStatusType.Offline), (seen.Count, offline.Status));
        Assert.Empty(offline.Activities);
        Assert.Empty(offline.Platform);
        Assert.Equal(UserStatusType.Offline, client.Cache.Guilds[guild.Id].Presences[alice].Status);
    }

    [Fact, Parity("PRESENCE_UPDATE"), Parity("intents-filter")]
    public async Task SetPresence_SessionWithoutGuildPresences_ReceivesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var without = await StartAsync(discord, GatewayIntents.All & ~GatewayIntents.GuildPresences);
        using var with = await StartAsync(discord);
        var missed = Observe(without);
        var seen = Observe(with);
        var before = without.SequenceNumber;

        discord.Seed.SetPresence(alice, UserStatusType.Online);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Single(seen);
        Assert.Empty(missed);
        Assert.Equal(before, without.SequenceNumber);
        Assert.Empty(without.Cache.Guilds[guild.Id].Presences);
    }

    [Fact, Parity("PRESENCE_UPDATE"), Parity("privileged-4014"), Parity("4014")]
    public async Task SetPresence_PresencesIntentNotEnabled_NoSessionCanAskForThem()
    {
        await using var discord = FakeDiscord.Create(
            new() { PrivilegedIntents = GatewayIntents.GuildUsers | GatewayIntents.MessageContent }
        );
        var alice = discord.Seed.Guild("Test").Member("alice");
        using var refused = discord.CreateGatewayClient(new() { Intents = Intents });
        var disconnected = GatewayTestSupport.ObserveDisconnect(refused);
        await refused.StartAsync(cancellationToken: Ct);
        await disconnected.Task.WaitAsync(Ct);
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        var seen = Observe(client);
        var refusedSeen = Observe(refused);

        discord.Seed.SetPresence(alice, UserStatusType.Online);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(WebSocketStatus.Disconnected, refused.Status);
        Assert.Empty(seen);
        Assert.Empty(refusedSeen);
    }

    [Fact, Parity("PRESENCE_UPDATE"), Parity("shard-routing")]
    public async Task SetPresence_MemberOfThreeGuilds_ReachesTheShardOfEachGuild()
    {
        await using var discord = FakeDiscord.Create();

        // (id >> 22) % 3 is the shard: 99 999 999 999 is a multiple of 3.
        var alice = discord.Seed.User("alice");
        var guilds = Enumerable
            .Range(0, 3)
            .Select(shard => discord.Seed.Guild($"Shard {shard}", id: (99_999_999_999UL + (ulong)shard) << 22))
            .ToList();
        guilds.ForEach(guild => guild.Member(alice));
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 3, IntentsFactory = _ => Intents });
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);
        var mark = discord.GatewayServer.Frames.Snapshot().Count;

        discord.Seed.SetPresence(alice, UserStatusType.Online);
        await discord.Gateway.FlushAsync(Ct);

        // One dispatch per guild, on its shard only, in the order of the guild IDs.
        var shards = sharded.ToDictionary(shard => shard.SessionId!, shard => shard.Shard!.Value.Id);
        var received = discord
            .GatewayServer.Frames.Snapshot()
            .Skip(mark)
            .Where(frame => frame.EventName is not null)
            .Select(frame =>
                (frame.EventName, shards[frame.SessionId!], frame.ReadPayload()!.Value.GetProperty("d").GetProperty("guild_id").GetString())
            );
        Assert.Equal(guilds.Select((guild, shard) => ((string?)"PRESENCE_UPDATE", shard, (string?)Id(guild.Id))), received);
    }

    [Fact, Parity("PRESENCE_UPDATE"), Parity("membership-filter")]
    public async Task SetPresence_GuildWithoutTheBotOrNoGuild_IsOnlyDispatchedForTheGuildsOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var shared = discord.Seed.Guild("Shared");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var alice = shared.Member("alice");
        elsewhere.Member(alice);
        var bob = elsewhere.Member("bob");
        var stranger = discord.Seed.User("stranger");
        using var client = await StartAsync(discord);
        var seen = Observe(client);
        var before = client.SequenceNumber;

        discord.Seed.SetPresence(bob, UserStatusType.Online);
        discord.Seed.SetPresence(stranger, UserStatusType.Online);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(seen);
        Assert.Equal(before, client.SequenceNumber);

        discord.Seed.SetPresence(alice, UserStatusType.Online);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal((alice, shared.Id), Assert.Single(seen.Select(presence => (presence.User.Id, presence.GuildId))));
    }

    [Fact, Parity("PRESENCE_UPDATE"), Parity("GUILD_MEMBER_ADD"), Parity("GUILD_MEMBER_REMOVE")]
    public async Task OnlineMember_JoinsThenLeaves_HasNoPresenceUpdate()
    {
        // Hypothesis (UR-151). NetCord drops the presence from its cache with the member.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = discord.Seed.User("alice");
        discord.Seed.SetPresence(alice, UserStatusType.Online);
        using var client = await StartAsync(discord, Intents | GatewayIntents.GuildUsers);
        var seen = Observe(client);
        var before = client.SequenceNumber;

        guild.Member(alice);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(seen);
        Assert.Empty(client.Cache.Guilds[guild.Id].Presences);

        discord.Seed.SetPresence(alice, UserStatusType.Idle); // a change is told
        await discord.Gateway.FlushAsync(Ct);
        Assert.Single(seen);
        Assert.Equal([alice], client.Cache.Guilds[guild.Id].Presences.Keys);

        guild.RemoveMember(alice);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Single(seen);
        Assert.Empty(client.Cache.Guilds[guild.Id].Presences);
        Assert.Equal(before + 3, client.SequenceNumber); // GUILD_MEMBER_ADD, PRESENCE_UPDATE, GUILD_MEMBER_REMOVE
    }

    [Fact(Timeout = 30_000), Parity("PRESENCE_UPDATE"), Parity("resume-replay")]
    public async Task SetPresence_DuringADisconnection_IsReplayedInOrderOnResume()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var seen = Observe(client);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: ct);
        discord.Seed.SetPresence(alice, UserStatusType.Online);
        discord.Seed.SetPresence(alice, UserStatusType.DoNotDisturb);
        await client.ResumeAsync(sessionId, sequence, ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);

        Assert.Equal([UserStatusType.Online, UserStatusType.DoNotDisturb], seen.Select(presence => presence.Status));
        Assert.Equal(UserStatusType.DoNotDisturb, client.Cache.Guilds[guild.Id].Presences[alice].Status);
    }

    private static void AssertJson(string expected, JsonElement actual)
    {
        using var document = JsonDocument.Parse(expected);
        Assert.True(JsonElement.DeepEquals(document.RootElement, actual), $"Expected {expected}, got {actual.GetRawText()}.");
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static ConcurrentQueue<Presence> Observe(GatewayClient client)
    {
        var presences = new ConcurrentQueue<Presence>();
        client.PresenceUpdate += presence =>
        {
            presences.Enqueue(presence);
            return default;
        };
        return presences;
    }
}
