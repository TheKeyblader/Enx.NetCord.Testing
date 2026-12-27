using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NetCord.Gateway;
using NetCord.Gateway.Voice;
using NetCord.Gateway.WebSockets;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-07: Update Voice State (opcode 4), its <c>VOICE_STATE_UPDATE</c> and the <c>voice_states</c> of <c>GUILD_CREATE</c>, through NetCord's
/// <c>UpdateVoiceStateAsync</c>. State only: the fake has no voice server. What the docs do not say is marked « hypothesis » (UR-144).
/// </summary>
public sealed class VoiceStateDispatchTests
{
    private const GatewayIntents VoiceIntents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("op 4"), Parity("UPDATE_VOICE_STATE"), Parity("VOICE_STATE_UPDATE")]
    public async Task UpdateVoiceState_JoinMoveAndLeave_DispatchesEachChangeAndKeepsTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var stage = guild.StageChannel("stage");
        using var client = await StartAsync(discord);
        var states = Observe(client);

        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id) { SelfMute = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var joined = Assert.Single(states);
        Assert.Equal(
            (guild.Id, (ulong?)lounge.Id, discord.ApplicationId, client.SessionId),
            (joined.GuildId, joined.ChannelId, joined.UserId, joined.SessionId)
        );
        Assert.Equal((true, false, false), (joined.IsSelfMuted, joined.IsSelfDeafened, joined.Suppressed));
        Assert.Equal(discord.ApplicationId, joined.User!.Id);
        Assert.Equal(lounge.Id, client.Cache.Guilds[guild.Id].VoiceStates[discord.ApplicationId].ChannelId);

        await client.UpdateVoiceStateAsync(new(guild.Id, stage.Id) { SelfDeaf = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var moved = states.Last();
        Assert.Equal((stage.Id, false, true), (moved.ChannelId, moved.IsSelfMuted, moved.IsSelfDeafened));
        Assert.True(moved.Suppressed); // hypothesis: the audience of a stage

        await client.UpdateVoiceStateAsync(new(guild.Id, null), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(3, states.Count);
        Assert.Null(states.Last().ChannelId);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);
    }

    [Fact, Parity("op 4"), Parity("VOICE_STATE_UPDATE")]
    public async Task UpdateVoiceState_NothingChanges_DispatchesNothing()
    {
        // Hypothesis: the same request twice, or a disconnection when not in voice.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        var states = Observe(client);

        await client.UpdateVoiceStateAsync(new(guild.Id, null), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Single(states);
    }

    [Fact, Parity("op 4")]
    public async Task UpdateVoiceState_ChannelTheBotCannotJoin_IsIgnored()
    {
        // Hypothesis: no answer, and the connection stays open.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var text = guild.TextChannel("general");
        var other = discord.Seed.Guild("Other").VoiceChannel("other");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var unreachable = elsewhere.VoiceChannel("unreachable");
        using var client = await StartAsync(discord);
        var states = Observe(client);

        await client.UpdateVoiceStateAsync(new(guild.Id, text.Id), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, other.Id), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, 42), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(elsewhere.Id, unreachable.Id), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(42, null), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(states);
        Assert.Equal(WebSocketStatus.Ready, client.Status);
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("intents-filter")]
    public async Task UpdateVoiceState_WithoutTheVoiceStatesIntent_OnlyTheOtherSessionReceivesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var joining = await StartAsync(discord, GatewayIntents.Guilds);
        using var listening = await StartAsync(discord);
        var own = Observe(joining);
        var seen = Observe(listening);

        await joining.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(own);
        Assert.Equal(joining.SessionId, Assert.Single(seen).SessionId);
    }

    [Fact, Parity("op 4"), Parity("shard-routing")]
    public async Task UpdateVoiceState_Sharded_OnlyTheShardOfTheGuildJoins()
    {
        await using var discord = FakeDiscord.Create();
        var odd = discord.Seed.Guild("Odd", id: 100_000_000_001UL << 22);
        var lounge = odd.VoiceChannel("lounge");
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2, IntentsFactory = _ => VoiceIntents });
        var shards = new ConcurrentQueue<int>();
        sharded.VoiceStateUpdate += (shard, _) =>
        {
            shards.Enqueue(shard.Shard!.Value.Id);
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        await sharded[0].UpdateVoiceStateAsync(new(odd.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(shards);

        await sharded[1].UpdateVoiceStateAsync(new(odd.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([1], shards);
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task GuildCreate_BotInVoice_ListsItsVoiceStateForAnotherSession()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var joined = await StartAsync(discord);
        await joined.UpdateVoiceStateAsync(new(guild.Id, lounge.Id) { SelfDeaf = true }, cancellationToken: Ct);

        using var client = await StartAsync(discord);

        var cached = client.Cache.Guilds[guild.Id];
        var state = Assert.Single(cached.VoiceStates).Value;
        Assert.Equal(
            (guild.Id, (ulong?)lounge.Id, true, joined.SessionId),
            (state.GuildId, state.ChannelId, state.IsSelfDeafened, state.SessionId)
        );
        Assert.Equal([discord.ApplicationId], cached.Users.Keys);
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("GUILD_CREATE")]
    public async Task VoiceState_RawForms_HaveTheDocumentedFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var first = await IdentifyRawAsync(discord, VoiceIntents);

        await SendAsync(first, $$"""{"guild_id":"{{guild.Id}}","channel_id":"{{lounge.Id}}","self_mute":false,"self_deaf":true}""");
        var update = await ReceiveDispatchAsync(first, "VOICE_STATE_UPDATE");
        using var second = await IdentifyRawAsync(discord, VoiceIntents);
        var guildCreate = await ReceiveDispatchAsync(second, "GUILD_CREATE");
        await SendAsync(first, $$"""{"guild_id":"{{guild.Id}}","channel_id":null,"self_mute":false,"self_deaf":false}""");
        var left = await ReceiveDispatchAsync(first, "VOICE_STATE_UPDATE");

        string[] common = ["session_id", "deaf", "mute", "self_deaf", "self_mute", "self_video", "suppress", "request_to_speak_timestamp"];
        Assert.Equal(["guild_id", "channel_id", "user_id", "member", .. common], Names(update));
        Assert.Equal(Id(discord.ApplicationId), update.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, update.GetProperty("request_to_speak_timestamp").ValueKind);

        // « lacks the guild_id key »; the absent member is a hypothesis.
        var partial = Assert.Single(guildCreate.GetProperty("voice_states").EnumerateArray());
        Assert.Equal(["channel_id", "user_id", .. common], Names(partial));
        Assert.Equal(Id(lounge.Id), partial.GetProperty("channel_id").GetString());

        Assert.Equal(Names(update), Names(left));
        Assert.Equal(JsonValueKind.Null, left.GetProperty("channel_id").ValueKind);
    }

    [Fact, Parity("VOICE_STATE_UPDATE")]
    public async Task DeleteChannel_BotInVoiceThere_LeavesAfterTheChannel()
    {
        // Hypothesis: the order.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = new ConcurrentQueue<string>();
        client.GuildChannelDelete += _ => Note("channel");
        client.VoiceStateUpdate += state => Note($"voice {state.ChannelId}");

        await client.Rest.DeleteChannelAsync(lounge.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["channel", "voice "], events);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);

        ValueTask Note(string name)
        {
            events.Enqueue(name);
            return default;
        }
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("GUILD_DELETE")]
    public async Task LeaveGuild_BotInVoice_LeavesTheChannelFirst()
    {
        // Hypothesis: the order. The bot comes back without its voice state.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = new ConcurrentQueue<string>();
        client.GuildDelete += _ => Note("guild");
        client.VoiceStateUpdate += state => Note($"voice {state.ChannelId}");

        await client.Rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        guild.Member(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["voice ", "guild"], events);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);

        ValueTask Note(string name)
        {
            events.Enqueue(name);
            return default;
        }
    }

    [Fact, Parity("VOICE_STATE_UPDATE")]
    public async Task CloseAsync_BotInVoice_LeavesTheChannel()
    {
        // Hypothesis: the voice state ends with the session that joined.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var joining = await StartAsync(discord);
        using var listening = await StartAsync(discord);
        var seen = Observe(listening);
        await joining.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);

        await joining.CloseAsync(cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([lounge.Id, null], seen.Select(state => state.ChannelId));
    }

    [Theory, Parity("VOICE_STATE_UPDATE"), Parity("GUILD_CREATE")]
    [InlineData(DiscordGatewayCloseCode.UnknownError, true)] // resumed
    [InlineData(DiscordGatewayCloseCode.SessionTimedOut, false)] // a new session: hypothesis
    public async Task Disconnect_BotInVoice_StaysOnlyWhenTheSessionIsResumed(DiscordGatewayCloseCode code, bool stays)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        discord.Gateway.Disconnect(code, client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(stays ? 1 : 0, client.Cache.Guilds[guild.Id].VoiceStates.Count);
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("GUILD_CREATE")]
    public async Task StartAsync_ReplacesTheDetachedSessionThatJoined_ReceivesTheVoiceStateThenItsEnd()
    {
        // Hypothesis: the stale session ends once the new one has its projection, so the new one sees both.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct); // the arrival is handled before the close: no barrier covers a closed connection
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct); // detached: the bot stays in voice
        var stale = client.SessionId;
        var events = ObserveGuildAndVoice(client);

        await client.StartAsync(cancellationToken: Ct); // identifies instead of resuming
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.NotEqual(stale, client.SessionId);
        Assert.Equal([$"guild {lounge.Id}", $"voice  {stale}"], events);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("op 9")]
    public async Task InvalidateSession_NotResumableWithTheBotInVoice_LeavesTheChannelBeforeTheNewSession()
    {
        // Hypothesis: the invalidated session ends at once, so the next GUILD_CREATE has no voice state.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        using var listening = await StartAsync(discord);
        var seen = Observe(listening);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = ObserveGuildAndVoice(client);

        discord.Gateway.InvalidateSession(resumable: false, client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([lounge.Id, null], seen.Select(state => state.ChannelId));
        Assert.Equal(["guild "], events);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);
    }

    [Fact, Parity("op 4"), Parity("VOICE_STATE_UPDATE")]
    public async Task JoinVoiceChannelAsync_NoVoiceServer_JoinsThenTimesOut()
    {
        // NetCord also waits for VOICE_SERVER_UPDATE, which the fake never sends (docs/vision.md): its timeout runs on the given clock.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord);
        var time = new FakeTimeProvider();

        var join = client.JoinVoiceChannelAsync(
            guild.Id,
            lounge.Id,
            timeout: TimeSpan.FromSeconds(5),
            timeProvider: time,
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(lounge.Id, client.Cache.Guilds[guild.Id].VoiceStates[discord.ApplicationId].ChannelId);
        Assert.False(join.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<TimeoutException>(() => join);
    }

    [Theory, Parity("op 4"), Parity("4001")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"guild_id":"1"}""")]
    [InlineData("""{"channel_id":null}""")]
    [InlineData("""{"guild_id":null,"channel_id":null}""")]
    [InlineData("""{"guild_id":"1","channel_id":"x"}""")]
    [InlineData("""{"guild_id":"1","channel_id":null,"self_mute":"yes"}""")]
    [InlineData("""{"guild_id":"1","channel_id":null,"self_deaf":1}""")]
    public async Task UpdateVoiceState_Malformed_ClosesWith4001(string data)
    {
        // Hypothesis (UR-144): « an invalid payload for an opcode ».
        await using var discord = FakeDiscord.Create();
        using var connection = await IdentifyRawAsync(discord, VoiceIntents);

        await SendAsync(connection, data);

        Assert.Equal(4001, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    private static ValueTask SendAsync(IWebSocketConnection connection, string data) =>
        GatewayTestSupport.SendTextAsync(connection, $$"""{"op":4,"d":{{data}}}""");

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = VoiceIntents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Notes each guild with the channels of its voice states, and each voice state update with its channel and session, in order.</summary>
    private static ConcurrentQueue<string> ObserveGuildAndVoice(GatewayClient client)
    {
        var events = new ConcurrentQueue<string>();
        client.GuildCreate += args => Note($"guild {string.Join(',', args.Guild!.VoiceStates.Values.Select(state => state.ChannelId))}");
        client.VoiceStateUpdate += state => Note($"voice {state.ChannelId} {state.SessionId}");
        return events;

        ValueTask Note(string text)
        {
            events.Enqueue(text);
            return default;
        }
    }

    private static ConcurrentQueue<VoiceState> Observe(GatewayClient client)
    {
        var states = new ConcurrentQueue<VoiceState>();
        client.VoiceStateUpdate += state =>
        {
            states.Enqueue(state);
            return default;
        };
        return states;
    }
}
