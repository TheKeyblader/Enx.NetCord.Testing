using System.Collections.Concurrent;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-07: Request Guild Members (opcode 8) and its <c>GUILD_MEMBERS_CHUNK</c>, through NetCord's <c>RequestGuildUsersAsync</c>. The limits and the
/// intents are documented (<c>gateway-events.mdx</c>, « Request Guild Members »); what is not is marked « hypothesis » (UR-144).
/// </summary>
public sealed class RequestGuildMembersTests
{
    private const GatewayIntents MemberIntents = GatewayIntents.Guilds | GatewayIntents.GuildUsers;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("op 8"), Parity("REQUEST_GUILD_MEMBERS"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_EmptyQuery_ReturnsEveryMemberAndFillsTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord, MemberIntents);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "", Nonce = "all" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var chunk = Assert.Single(chunks);
        ulong[] expected = [.. new[] { guild.OwnerId, discord.ApplicationId, alice }.Order()];
        Assert.Equal(expected, chunk.Users.Select(user => user.Id));
        Assert.Equal((guild.Id, 0, 1, "all"), (chunk.GuildId, chunk.ChunkIndex, chunk.ChunkCount, chunk.Nonce));
        Assert.Null(chunk.NotFound);
        Assert.Null(chunk.Presences);
        Assert.Equal(expected, client.Cache.Guilds[guild.Id].Users.Keys.Order());
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_MoreThan1000Members_ReturnsChunksOf1000InOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test"); // the owner and the bot
        for (var i = 0; i < 2_003; i++)
        {
            guild.Member($"user{i}");
        }

        using var client = await StartAsync(discord, MemberIntents);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "", Nonce = "n" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(0, 3, 1_000), (1, 3, 1_000), (2, 3, 5)], chunks.Select(c => (c.ChunkIndex, c.ChunkCount, c.Users.Count)));
        Assert.All(chunks, chunk => Assert.Equal("n", chunk.Nonce));
        Assert.Equal(2_005, chunks.SelectMany(c => c.Users).Select(user => user.Id).Distinct().Count());
        Assert.Equal(2_005, client.Cache.Guilds[guild.Id].Users.Count);
    }

    [Theory, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    [InlineData("", 2, 2)]
    [InlineData("", 150, 150)] // the 100 of a prefix does not bound the member list
    [InlineData("USER", 7, 7)] // the case is ignored (hypothesis)
    [InlineData("user", 0, 100)] // hypothesis: no limit of the client, so the documented maximum
    [InlineData("user", 150, 100)]
    [InlineData("nobody", 10, 0)] // hypothesis: one empty chunk
    public async Task RequestGuildUsers_QueryAndLimit_BoundTheAnswer(string query, int limit, int expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        for (var i = 0; i < 160; i++)
        {
            guild.Member($"user{i}");
        }

        using var client = await StartAsync(discord, MemberIntents);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = query, Limit = limit }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var chunk = Assert.Single(chunks);
        Assert.Equal((expected, 0, 1), (chunk.Users.Count, chunk.ChunkIndex, chunk.ChunkCount));
        Assert.Null(chunk.Nonce);
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_Prefix_MatchesUsernamesAndNicknamesWithoutTheMembersIntent()
    {
        // Documented for the username; the nickname is a hypothesis (UR-144). GUILD_MEMBERS is documented for the whole list only.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob", options: new() { Nickname = "Ali" });
        guild.Member("carol");
        using var client = await StartAsync(discord, GatewayIntents.Guilds);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "ali", Limit = 10 }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([alice, bob], Assert.Single(chunks).Users.Select(user => user.Id));
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_UserIds_ReturnsTheMembersAndTheIdsNotFound()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger"); // known to the fake, not a member
        using var client = await StartAsync(discord, GatewayIntents.Guilds);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { UserIds = [stranger, alice, 42, alice] }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var chunk = Assert.Single(chunks);
        Assert.Equal([alice], chunk.Users.Select(user => user.Id));
        Assert.Equal([stranger, 42UL], chunk.NotFound);
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_MoreThan100UserIds_ReturnsThe100First()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var ids = Enumerable.Range(0, 120).Select(i => guild.Member($"user{i}")).ToList();
        using var client = await StartAsync(discord, GatewayIntents.Guilds);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { UserIds = ids }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(ids.Take(100), Assert.Single(chunks).Users.Select(user => user.Id));
    }

    [Theory, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public async Task RequestGuildUsers_Nonce_IsIgnoredBeyond32Bytes(int bytes, bool echoed)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord, MemberIntents);
        var chunks = Observe(client);
        var nonce = new string('é', bytes / 2) + new string('x', bytes % 2); // é is two bytes

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "", Nonce = nonce }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(echoed ? nonce : null, Assert.Single(chunks).Nonce);
    }

    [Theory, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    [InlineData(MemberIntents | GatewayIntents.GuildPresences, true, true)]
    [InlineData(MemberIntents | GatewayIntents.GuildPresences, false, false)]
    [InlineData(MemberIntents, true, false)] // « Otherwise, it will always be false »
    public async Task RequestGuildUsers_Presences_NeedTheRequestAndThePresencesIntent(GatewayIntents intents, bool asked, bool present)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        discord.Seed.SetPresence(alice, UserStatusType.Online, new() { Activities = [new("chess")], Platforms = [Platform.Mobile] });
        using var client = await StartAsync(discord, intents);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "", Presences = asked }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        // The members who are not offline only (hypothesis, UR-150): not bob, the owner nor the bot.
        var chunk = Assert.Single(chunks);
        Assert.Equal(4, chunk.Users.Count);
        if (!present)
        {
            Assert.Null(chunk.Presences);
            return;
        }

        var presence = Assert.Single(chunk.Presences!);
        Assert.Equal((alice, guild.Id, UserStatusType.Online), (presence.User.Id, presence.GuildId, presence.Status));
        Assert.Equal(("chess", UserStatusType.Online), (Assert.Single(presence.Activities).Name, presence.Platform[Platform.Mobile]));
        Assert.Equal(UserStatusType.Online, client.Cache.Guilds[guild.Id].Presences[alice].Status);
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_PresencesByIdOrPrefix_AreThoseOfTheMembersFound()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var alan = guild.Member("alan");
        var bob = guild.Member("bob");
        var carol = guild.Member("carol");
        var stranger = discord.Seed.User("stranger");
        foreach (var online in new[] { stranger, bob, alan, alice })
        {
            discord.Seed.SetPresence(online, UserStatusType.Online);
        }

        using var client = await StartAsync(discord, MemberIntents | GatewayIntents.GuildPresences);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(
            new(guild.Id) { UserIds = [stranger, carol, bob, alice], Presences = true },
            cancellationToken: Ct
        );
        await client.RequestGuildUsersAsync(
            new(guild.Id)
            {
                Query = "al",
                Limit = 10,
                Presences = true,
            },
            cancellationToken: Ct
        );
        await client.RequestGuildUsersAsync(
            new(guild.Id)
            {
                Query = "carol",
                Limit = 10,
                Presences = true,
            },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        // By ascending user ID; an empty array when nobody found is online.
        Assert.Equal(
            [
                [alice, bob],
                [alice, alan],
                [],
            ],
            chunks.Select(chunk => chunk.Presences!.Select(presence => presence.User.Id).ToArray())
        );
        Assert.Equal([stranger], chunks.First().NotFound);
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_PresencesOfSeveralChunks_AreInTheChunkOfTheirMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test"); // the owner and the bot
        var ids = Enumerable.Range(0, 2_100).Select(i => guild.Member($"user{i}")).ToList();
        ulong[] online = [ids[0], ids[1_500], ids[2_099]];
        foreach (var user in online)
        {
            discord.Seed.SetPresence(user, UserStatusType.Idle);
        }

        using var client = await StartAsync(discord, MemberIntents | GatewayIntents.GuildPresences);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "", Presences = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(online, chunks.Select(chunk => Assert.Single(chunk.Presences!).User.Id));
        Assert.All(chunks, chunk => Assert.Contains(chunk.Presences![0].User.Id, chunk.Users.Select(user => user.Id)));
    }

    [Theory, Parity("op 8"), Parity("REQUEST_GUILD_MEMBERS")]
    [InlineData(0)]
    [InlineData(5)]
    public async Task RequestGuildUsers_MemberListWithoutTheMembersIntent_IsIgnored(int limit)
    {
        // The intent is documented; no answer and an open connection are the hypothesis.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord, GatewayIntents.Guilds);
        var chunks = Observe(client);
        var sequence = client.SequenceNumber;

        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "", Limit = limit }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(chunks);
        Assert.Equal((WebSocketStatus.Ready, sequence), (client.Status, client.SequenceNumber));
    }

    [Fact, Parity("op 8"), Parity("membership-filter")]
    public async Task RequestGuildUsers_GuildWithoutTheBotOrUnknown_IsIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = await StartAsync(discord, MemberIntents);
        var chunks = Observe(client);

        await client.RequestGuildUsersAsync(new(elsewhere.Id) { Query = "" }, cancellationToken: Ct);
        await client.RequestGuildUsersAsync(new(elsewhere.Id) { UserIds = [elsewhere.OwnerId] }, cancellationToken: Ct);
        await client.RequestGuildUsersAsync(new(42) { Query = "" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(chunks);
        Assert.Equal(WebSocketStatus.Ready, client.Status);
    }

    [Fact, Parity("op 8"), Parity("shard-routing")]
    public async Task RequestGuildUsers_Sharded_AnswersOnTheShardOfTheGuildOnly()
    {
        await using var discord = FakeDiscord.Create();
        var odd = discord.Seed.Guild("Odd", id: 100_000_000_001UL << 22);
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2, IntentsFactory = _ => MemberIntents });
        var chunks = new ConcurrentQueue<int>();
        sharded.GuildUserChunk += (shard, _) =>
        {
            chunks.Enqueue(shard.Shard!.Value.Id);
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        await sharded[0].RequestGuildUsersAsync(new(odd.Id) { Query = "" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(chunks);

        await sharded[1].RequestGuildUsersAsync(new(odd.Id) { Query = "" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([1], chunks);
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildUsers_TwoSessions_AnswersTheOneThatAsked()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var asking = await StartAsync(discord, MemberIntents);
        using var other = await StartAsync(discord, MemberIntents);
        var received = Observe(asking);
        var overheard = Observe(other);

        await asking.RequestGuildUsersAsync(new(guild.Id) { Query = "" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Single(received);
        Assert.Empty(overheard);
        Assert.Equal((3, 2), (asking.SequenceNumber, other.SequenceNumber)); // READY, GUILD_CREATE, then the chunk
    }

    [Fact, Parity("GUILD_MEMBERS_CHUNK"), Parity("resume-replay")]
    public async Task RequestGuildUsers_ConnectionLostBeforeTheAnswerIsRead_ReplaysItOnResume()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        string sessionId;
        using (var connection = await IdentifyRawAsync(discord, MemberIntents))
        {
            using var hello = await GatewayTestSupport.ReceiveAsync(connection);
            using var ready = await GatewayTestSupport.ReceiveAsync(connection);
            sessionId = ready!.RootElement.GetProperty("d").GetProperty("session_id").GetString()!;
            await SendAsync(connection, $$"""{"guild_id":"{{guild.Id}}","query":"","limit":0,"nonce":"lost"}""");
            connection.Abort();
        }

        using var client = discord.CreateGatewayClient(new() { Intents = MemberIntents });
        var chunks = Observe(client);
        await client.ResumeAsync(sessionId, 2, cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal("lost", Assert.Single(chunks).Nonce);
    }

    [Fact, Parity("op 8"), Parity("GUILD_MEMBERS_CHUNK"), Parity("GUILD_MEMBER_ADD")]
    public async Task RequestGuildMembers_MemberAddedJustBefore_DispatchesTheMemberFirst()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var connection = await IdentifyRawAsync(discord, MemberIntents);

        // Holding the Gateway lock keeps the background pump away: only the request itself can dispatch the arrival before its answer.
        ulong alice;
        ValueTask sent;
        lock (discord.GatewayServer.Gate)
        {
            alice = guild.Member("alice");
            sent = SendAsync(connection, $$"""{"guild_id":"{{guild.Id}}","query":"","limit":0}""");
        }

        await sent;
        var events = new List<string?>();
        JsonElement last = default;
        while (events is not [.., "GUILD_MEMBERS_CHUNK"])
        {
            using var frame = await GatewayTestSupport.ReceiveAsync(connection);
            last = frame!.RootElement.Clone();
            events.Add(last.GetProperty("t").GetString());
        }

        Assert.Equal([null, "READY", "GUILD_CREATE", "GUILD_MEMBER_ADD", "GUILD_MEMBERS_CHUNK"], events); // null: Hello
        Assert.Contains(
            Id(alice),
            last.GetProperty("d").GetProperty("members").EnumerateArray().Select(m => m.GetProperty("user").GetProperty("id").GetString())
        );
    }

    [Fact, Parity("GUILD_MEMBERS_CHUNK")]
    public async Task RequestGuildMembers_RawAnswer_HasTheDocumentedFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice", options: new() { Nickname = "Al" });
        discord.Seed.SetPresence(alice, UserStatusType.DoNotDisturb);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildPresences);

        // A single snowflake, then an array with an unknown ID, everything else set.
        await SendAsync(connection, $$"""{"guild_id":"{{guild.Id}}","user_ids":"{{alice}}"}""");
        var single = await ReceiveDispatchAsync(connection, "GUILD_MEMBERS_CHUNK");
        await SendAsync(connection, $$"""{"guild_id":{{guild.Id}},"user_ids":["{{alice}}","42"],"presences":true,"nonce":"n"}""");
        var full = await ReceiveDispatchAsync(connection, "GUILD_MEMBERS_CHUNK");

        Assert.Equal(["guild_id", "members", "chunk_index", "chunk_count"], Names(single));
        Assert.Equal(["guild_id", "members", "chunk_index", "chunk_count", "not_found", "presences", "nonce"], Names(full));
        Assert.Equal(Id(guild.Id), full.GetProperty("guild_id").GetString());
        Assert.Equal("42", Assert.Single(full.GetProperty("not_found").EnumerateArray()).GetString());

        // The object of PRESENCE_UPDATE without guild_id (hypothesis, UR-150).
        var presence = Assert.Single(full.GetProperty("presences").EnumerateArray());
        Assert.Equal(["user", "status", "activities", "client_status"], Names(presence));
        Assert.Equal(
            (Id(alice), "dnd"),
            (presence.GetProperty("user").GetProperty("id").GetString(), presence.GetProperty("status").GetString())
        );

        // The member object of GET /guilds/{guild_id}/members/{user_id}, with its user.
        var member = Assert.Single(full.GetProperty("members").EnumerateArray());
        Assert.Equal(("Al", Id(alice)), (member.GetProperty("nick").GetString(), member.GetProperty("user").GetProperty("id").GetString()));
        using var rest = discord.CreateRestClient();
        await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        Assert.True(JsonElement.DeepEquals(discord.Recorded.Requests[^1].ResponseBody!.Value, member));
    }

    [Theory, Parity("op 8"), Parity("4001")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"query":"","limit":0}""")]
    [InlineData("""{"guild_id":["1"],"query":"","limit":0}""")] // « limited to requesting 1 guild_id per request »
    [InlineData("""{"guild_id":"x","query":"","limit":0}""")]
    [InlineData("""{"guild_id":"1"}""")] // « one of query or user_ids »
    [InlineData("""{"guild_id":"1","query":""}""")] // the limit is « true when specifying query »
    [InlineData("""{"guild_id":"1","query":"","limit":-1}""")]
    [InlineData("""{"guild_id":"1","query":1,"limit":0}""")]
    [InlineData("""{"guild_id":"1","query":"","limit":0,"presences":1}""")]
    [InlineData("""{"guild_id":"1","user_ids":["x"]}""")]
    [InlineData("""{"guild_id":"1","user_ids":{} }""")]
    public async Task RequestGuildMembers_Malformed_ClosesWith4001(string data)
    {
        // Hypothesis (UR-144): « an invalid payload for an opcode ».
        await using var discord = FakeDiscord.Create();
        using var connection = await IdentifyRawAsync(discord, MemberIntents);

        await SendAsync(connection, data);

        Assert.Equal(4001, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    private static ValueTask SendAsync(IWebSocketConnection connection, string data) =>
        GatewayTestSupport.SendTextAsync(connection, $$"""{"op":8,"d":{{data}}}""");

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static ConcurrentQueue<GuildUserChunkEventArgs> Observe(GatewayClient client)
    {
        var chunks = new ConcurrentQueue<GuildUserChunkEventArgs>();
        client.GuildUserChunk += chunk =>
        {
            chunks.Enqueue(chunk);
            return default;
        };
        return chunks;
    }
}
