using System.Collections.Concurrent;
using System.Net;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Members;

/// <summary>
/// The voice fields of <c>PATCH /guilds/{guild_id}/members/{user_id}</c> (<c>mute</c>, <c>deaf</c>, <c>channel_id</c>) through the real
/// NetCord <see cref="RestClient"/> and <see cref="GatewayClient"/>. UR-019 observed <c>40032</c> for <c>mute</c> out of voice; the
/// rest (<c>false</c> and <c>deaf</c> out of voice, order of the events, codes of a bad channel, <c>channel_id</c> out of voice) is a
/// hypothesis (UR-145). The third party in voice is seeded by <see cref="SeededVoiceChannel.Join"/>.
/// </summary>
public sealed class ModifyMemberVoiceTests
{
    private const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates | GatewayIntents.GuildUsers;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("""{"mute":true}""")]
    [InlineData("""{"mute":false}""")]
    [InlineData("""{"deaf":true}""")]
    [InlineData("""{"deaf":false}""")]
    [InlineData("""{"channel_id":null}""")]
    [InlineData("""{"channel_id":"424242"}""")]
    [InlineData("""{"nick":"Ali","mute":true}""")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("40032")]
    public async Task SendRequest_VoiceFieldForAMemberOutOfVoice_Returns40032AndChangesNothing(string body)
    {
        // UR-019 (observed 2026-12-10) for mute: true; hypotheses (UR-145) for false, deaf and channel_id.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/guilds/{guild.Id}/members/{alice}", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 40032);
        Assert.Equal("Target user is not connected to voice.", exception.Error!.Message);
        var member = discord.State.FindMember(guild.Id, alice)!;
        Assert.Equal((false, false, null), (member.Mute, member.Deaf, member.Nick));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task SendRequest_NullMuteAndDeafForAMemberOutOfVoice_AreIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"mute":null,"deaf":null,"nick":"Ali"}"""),
                $"/guilds/{guild.Id}/members/{alice}",
                cancellationToken: Ct
            ),
            Ct
        );

        Assert.Equal("Ali", json.RootElement.GetProperty("nick").GetString());
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("GUILD_MEMBER_UPDATE")]
    [Parity("VOICE_STATE_UPDATE")]
    public async Task ModifyGuildUserAsync_MuteAndDeafInVoice_AreReturnedThenDispatchedToBothEvents()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var lounge = guild.VoiceChannel("lounge");
        lounge.Join(alice);
        using var client = await StartAsync(discord);
        var events = Observe(client);

        var updated = await client.Rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Muted = true;
                o.Deafened = true;
            },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal((true, true), (updated.Muted, updated.Deafened));
        Assert.Equal([$"member {alice} True True", $"voice {alice} {lounge.Id} True True"], events); // the order is a hypothesis (UR-145)
        var cached = client.Cache.Guilds[guild.Id].VoiceStates[alice];
        Assert.Equal((true, true), (cached.IsMuted, cached.IsDeafened));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("VOICE_STATE_UPDATE")]
    public async Task ModifyGuildUserAsync_SameVoiceValuesInVoice_DispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var lounge = guild.VoiceChannel("lounge");
        lounge.Join(alice);
        using var client = await StartAsync(discord);
        var events = Observe(client);

        await client.Rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Muted = false;
                o.ChannelId = lounge.Id;
            },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("VOICE_STATE_UPDATE")]
    public async Task ModifyGuildUserAsync_ChannelIdOfAStage_MovesTheMemberWithoutAMemberUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var lounge = guild.VoiceChannel("lounge");
        var stage = guild.StageChannel("stage").Id;
        lounge.Join(alice);
        using var client = await StartAsync(discord);
        var session = client.Cache.Guilds[guild.Id].VoiceStates[alice].SessionId;
        var events = Observe(client);

        await client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => o.ChannelId = stage, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"voice {alice} {stage} False False"], events);
        var moved = client.Cache.Guilds[guild.Id].VoiceStates[alice];
        Assert.Equal((session, true), (moved.SessionId, moved.Suppressed));

        await client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => o.ChannelId = lounge.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"voice {alice} {stage} False False", $"voice {alice} {lounge.Id} False False"], events);
        var back = client.Cache.Guilds[guild.Id].VoiceStates[alice];
        Assert.Equal((session, false), (back.SessionId, back.Suppressed));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("VOICE_STATE_UPDATE")]
    public async Task ModifyGuildUserAsync_ChannelIdAndMute_DispatchesOneVoiceStateUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var lounge = guild.VoiceChannel("lounge");
        var other = guild.VoiceChannel("other").Id;
        lounge.Join(alice);
        using var client = await StartAsync(discord);
        var events = Observe(client);

        await client.Rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.ChannelId = other;
                o.Muted = true;
            },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"member {alice} True False", $"voice {alice} {other} True False"], events);
    }

    [Theory]
    [InlineData("""{"channel_id":null}""", false)]
    [InlineData("""{"channel_id":null,"mute":true}""", true)]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("VOICE_STATE_UPDATE")]
    public async Task SendRequest_NullChannelIdInVoice_DisconnectsTheMember(string body, bool muted)
    {
        // NetCord never writes `channel_id: null`: the request is built by hand.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.VoiceChannel("lounge").Join(alice);
        using var client = await StartAsync(discord);
        var events = Observe(client);

        await client.Rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/guilds/{guild.Id}/members/{alice}", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        string[] expected = muted ? [$"member {alice} True False", $"voice {alice}  True False"] : [$"voice {alice}  False False"];
        Assert.Equal(expected, events);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);
        var again = await Assert.ThrowsAsync<RestException>(() =>
            client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Muted = false, cancellationToken: Ct)
        );
        AssertError(again, HttpStatusCode.BadRequest, 40032);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("VOICE_STATE_UPDATE")]
    public async Task ModifyGuildUserAsync_BotInVoice_DeafensItselfAndReceivesItWithoutTheMembersIntent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge").Id;
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);

        await client.Rest.ModifyGuildUserAsync(guild.Id, discord.ApplicationId, o => o.Deafened = true, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var bot = discord.ApplicationId;
        Assert.Equal([$"member {bot} False True", $"voice {bot} {lounge} False True"], events);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("10003")]
    [Parity("50024")]
    public async Task ModifyGuildUserAsync_ChannelThatCannotBeJoined_Returns10003Or50024AndChangesNothing()
    {
        // Hypotheses (UR-145): the codes for a channel a member cannot be moved to.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var moderators = guild.Role("Moderators");
        var lounge = guild.VoiceChannel("lounge");
        var text = guild.TextChannel("general").Id;
        var foreign = discord.Seed.Guild("Other").VoiceChannel("foreign").Id;
        lounge.Join(alice);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        Task<GuildUser> Move(ulong channelId) =>
            rest.ModifyGuildUserAsync(
                guild.Id,
                alice,
                o =>
                {
                    o.ChannelId = channelId;
                    o.Muted = true;
                    o.Nickname = "Ali";
                    o.RoleIds = [moderators];
                },
                cancellationToken: Ct
            );
        var unknown = await Assert.ThrowsAsync<RestException>(() => Move(424242));
        var elsewhere = await Assert.ThrowsAsync<RestException>(() => Move(foreign));
        var notVoice = await Assert.ThrowsAsync<RestException>(() => Move(text));

        AssertError(unknown, HttpStatusCode.NotFound, 10003);
        AssertError(elsewhere, HttpStatusCode.NotFound, 10003);
        AssertError(notVoice, HttpStatusCode.BadRequest, 50024);
        var member = discord.State.FindMember(guild.Id, alice)!;
        Assert.Equal((false, null), (member.Mute, member.Nick));
        Assert.Empty(member.RoleIds);
        Assert.Empty(Drain(subscription));
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Notes each member and voice state update, in order, with the server mute and deafen they carry.</summary>
    private static ConcurrentQueue<string> Observe(GatewayClient client)
    {
        var events = new ConcurrentQueue<string>();
        client.GuildUserUpdate += user => Note($"member {user.Id} {user.Muted} {user.Deafened}");
        client.VoiceStateUpdate += state => Note($"voice {state.UserId} {state.ChannelId} {state.IsMuted} {state.IsDeafened}");
        return events;

        ValueTask Note(string text)
        {
            events.Enqueue(text);
            return default;
        }
    }
}
