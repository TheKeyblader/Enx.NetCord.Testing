using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Recording;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Interactions;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-08: an interaction delivered through the Gateway becomes <c>INTERACTION_CREATE</c> (ADR 0009, § 11), received by the real NetCord client.
/// The interaction is created by the internal operation of the delivery paths, and the check made before it by
/// <c>FakeGatewayServer.EnsureInteractionReceiver</c>.
/// </summary>
public sealed class InteractionDispatchTests
{
    private const GatewayIntents NoIntent = 0;

    // Explicit guild IDs whose millisecond decides the shard: (id >> 22) % 2.
    private const ulong EvenGuildId = 100_000_000_000UL << 22;
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Creates the interaction of a request for the Gateway path, and returns its ID and its payload.</summary>
    private static (ulong Id, byte[] Payload) Dispatch(FakeDiscord discord, InteractionRequest request)
    {
        var (creation, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Gateway);
        return (creation.Interaction.Id, payload);
    }

    private static async Task<(GatewayClient Client, ConcurrentQueue<Interaction> Received)> StartAsync(
        FakeDiscord discord,
        GatewayIntents intents = GatewayIntents.Guilds,
        Func<Interaction, ValueTask>? handler = null
    )
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        var received = new ConcurrentQueue<Interaction>();
        client.InteractionCreate += interaction =>
        {
            received.Enqueue(interaction);
            return handler?.Invoke(interaction) ?? default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return (client, received);
    }

    private static List<GatewayFrameEntry> InteractionFrames(FakeDiscord discord) =>
        [.. discord.GatewayServer.Frames.Snapshot().Where(frame => frame.EventName == "INTERACTION_CREATE")];

    [Fact, Parity("INTERACTION_CREATE"), Parity("interaction:2/chat_input")]
    public async Task InteractionCreate_SlashCommandInAGuild_IsReceivedWithTheCachedGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, received) = await StartAsync(discord);
        using var owned = client;

        var (id, _) = Dispatch(discord, discord.Interactions.SlashCommand("echo", alice, general.Id).WithString("text", "hello"));
        await discord.Gateway.FlushAsync(Ct);

        var command = Assert.IsType<SlashCommandInteraction>(Assert.Single(received));
        Assert.Equal((id, discord.ApplicationId, alice), (command.Id, command.ApplicationId, command.User.Id));
        Assert.Equal((guild.Id, general.Id), (command.GuildId, command.Channel.Id));
        Assert.Equal("echo", command.Data.Name);
        Assert.Equal("hello", Assert.Single(command.Data.Options).Value);
        Assert.Same(client.Cache.Guilds[guild.Id], command.Guild);
    }

    [Fact, Parity("INTERACTION_CREATE"), Parity("interaction:3/button")]
    public async Task InteractionCreate_Button_IsReceivedWithItsMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            alice,
            general.Id,
            new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])
        );
        var (client, received) = await StartAsync(discord);
        using var owned = client;

        Dispatch(discord, discord.Interactions.Button("confirm", alice, panel));
        await discord.Gateway.FlushAsync(Ct);

        var click = Assert.IsType<ButtonInteraction>(Assert.Single(received));
        Assert.Equal(("confirm", panel), (click.Data.CustomId, click.Message.Id));
    }

    [Fact, Parity("INTERACTION_CREATE")]
    public async Task InteractionCreate_RawPayload_IsTheOneOfTheDirectPath()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, _) = await StartAsync(discord);
        using var owned = client;
        var request = discord.Interactions.SlashCommand("echo", alice, general.Id).WithUser("who", alice).WithString("text", "é <hello>");

        var (_, direct) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        var (_, dispatched) = Dispatch(discord, request);
        await discord.Gateway.FlushAsync(Ct);

        // The very bytes of the serializer of the three paths...
        var frame = Assert.Single(InteractionFrames(discord));
        Assert.Equal(Encoding.UTF8.GetString(dispatched), frame.ReadPayload()!.Value.GetProperty("d").GetRawText());

        // ... which only the ID and the token distinguish from those of a direct execution of the same gesture.
        Assert.True(JsonNode.DeepEquals(WithoutIdentity(direct), WithoutIdentity(dispatched)));

        static JsonObject WithoutIdentity(byte[] payload)
        {
            var node = JsonNode.Parse(payload)!.AsObject();
            Assert.True(node.Remove("id"));
            Assert.True(node.Remove("token"));
            return node;
        }
    }

    [Fact, Parity("INTERACTION_CREATE"), Parity("callback:4")]
    public async Task InteractionCreate_BotAnswers_TheResponseReachesTheFake()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, _) = await StartAsync(discord, handler: async interaction =>
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct)
        );
        using var owned = client;

        var (id, _) = Dispatch(discord, discord.Interactions.SlashCommand("ping", alice, general.Id));
        await discord.Gateway.FlushAsync(Ct);

        var result = discord.Interactions.GetResult(id);
        Assert.Equal("pong", result.Response!.Content);
        Assert.Empty(result.RejectedCallbacks);
        discord.Recorded.ShouldHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    [Fact, Parity("INTERACTION_CREATE"), Parity("intents-filter")]
    public async Task InteractionCreate_SessionWithoutAnyIntent_IsReceivedWithoutGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, received) = await StartAsync(discord, NoIntent);
        using var owned = client;

        Dispatch(discord, discord.Interactions.SlashCommand("ping", alice, general.Id));
        await discord.Gateway.FlushAsync(Ct);

        // No GUILDS, no GUILD_CREATE: NetCord's cache has no guild to give, the payload still names it.
        var interaction = Assert.Single(received);
        Assert.Null(interaction.Guild);
        Assert.Equal(guild.Id, interaction.GuildId);
    }

    [Fact, Parity("INTERACTION_CREATE"), Parity("shard-routing")]
    public async Task InteractionCreate_TwoShards_GoesToTheShardOfItsGuildOrToShardZero()
    {
        await using var discord = FakeDiscord.Create();
        var even = discord.Seed.Guild("Even", id: EvenGuildId);
        var odd = discord.Seed.Guild("Odd", id: OddGuildId);
        var (evenChannel, oddChannel) = (even.TextChannel("general"), odd.TextChannel("general"));
        var (alice, bob) = (even.Member("alice"), odd.Member("bob"));
        var dm = discord.Seed.DMChannel(bob);
        var group = discord.Seed.GroupDMChannel([bob]);
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        var received = new ConcurrentQueue<(int Shard, ulong Id)>();
        sharded.InteractionCreate += (shard, interaction) =>
        {
            received.Enqueue((shard.Shard!.Value.Id, interaction.Id));
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        var (onEven, _) = Dispatch(discord, discord.Interactions.SlashCommand("ping", alice, evenChannel.Id));
        var (onOdd, _) = Dispatch(discord, discord.Interactions.SlashCommand("ping", bob, oddChannel.Id));
        var (inDm, _) = Dispatch(discord, discord.Interactions.SlashCommand("ping", bob, dm.Id));
        var (inGroup, _) = Dispatch(discord, discord.Interactions.SlashCommand("ping", bob, group.Id).WithUserInstall());
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(0, onEven), (0, inDm), (0, inGroup), (1, onOdd)], received.OrderBy(r => r.Shard).ThenBy(r => r.Id));
    }

    // UR-127 (to be confirmed): the event is addressed to the application, whether or not the bot is a member of the guild.
    [Fact, Parity("INTERACTION_CREATE"), Parity("membership-filter")]
    public async Task InteractionCreate_GuildWithoutTheBot_IsReceivedOnTheShardOfTheGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", id: OddGuildId, withBot: false);
        var lobby = guild.TextChannel("lobby");
        var alice = guild.Member("alice");
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        var received = new ConcurrentQueue<(int Shard, Interaction Interaction)>();
        sharded.InteractionCreate += (shard, interaction) =>
        {
            received.Enqueue((shard.Shard!.Value.Id, interaction));
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        Dispatch(discord, discord.Interactions.SlashCommand("ping", alice, lobby.Id).WithUserInstall());
        guild.TextChannel("unseen"); // a fact of the guild itself stays filtered
        await discord.Gateway.FlushAsync(Ct);

        var (shard, interaction) = Assert.Single(received);
        Assert.Equal((1, (ulong?)guild.Id), (shard, interaction.GuildId));
        Assert.Null(interaction.Guild);
        Assert.DoesNotContain(discord.GatewayServer.Frames.Snapshot(), frame => frame.EventName == "CHANNEL_CREATE");
    }

    [Theory, Parity("INTERACTION_CREATE")]
    [InlineData(InteractionTransport.Gateway)]
    [InlineData(InteractionTransport.Http)]
    public async Task ExecuteAsync_DirectPath_DispatchesNoInteraction(InteractionTransport transport)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, received) = await StartAsync(discord);
        using var owned = client;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                interaction => interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct),
                new() { Transport = transport },
                Ct
            );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(received);
        Assert.Empty(InteractionFrames(discord));
    }

    [Fact, Parity("INTERACTION_CREATE")]
    public async Task Materialize_HttpDelivery_DispatchesNoInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, received) = await StartAsync(discord);
        using var owned = client;

        discord.Interactions.Materialize(discord.Interactions.SlashCommand("ping", alice, general.Id), InteractionDelivery.Http);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(received);
        Assert.Empty(InteractionFrames(discord));
    }

    [Fact, Parity("INTERACTION_CREATE"), Parity("resume-replay")]
    public async Task ResumeAsync_InteractionMissedWhileDetached_IsReplayedInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, received) = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        using var owned = client;
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);

        general.Message("before", alice);
        var (id, _) = Dispatch(discord, discord.Interactions.SlashCommand("ping", alice, general.Id));
        general.Message("after", alice);
        Assert.Empty(InteractionFrames(discord));
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(id, Assert.Single(received).Id);
        var replayed = discord.GatewayServer.Frames.Snapshot().Where(frame => frame.IsReplay).ToList();
        Assert.Equal(["MESSAGE_CREATE", "INTERACTION_CREATE", "MESSAGE_CREATE"], replayed.Select(frame => frame.EventName));
        Assert.Equal([sequence + 1, sequence + 2, sequence + 3], replayed.Select(frame => frame.Sequence!.Value));
    }

    [Fact, Parity("INTERACTION_CREATE")]
    public async Task InteractionCreate_AfterAnEarlierFact_KeepsTheOrderOfTheState()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);

        var fresh = guild.TextChannel("fresh");
        Dispatch(discord, discord.Interactions.SlashCommand("ping", alice, fresh.Id));

        Assert.Equal(Id(fresh.Id), (await ReceiveDispatchAsync(connection, "CHANNEL_CREATE")).GetProperty("id").GetString());
        var interaction = await ReceiveDispatchAsync(connection, "INTERACTION_CREATE");
        Assert.Equal(JsonValueKind.String, interaction.GetProperty("token").ValueKind);
        Assert.Equal(Id(fresh.Id), interaction.GetProperty("channel_id").GetString());
    }

    // ----- The check before the commit --------------------------------------------------------------------------------

    [Fact]
    public async Task EnsureInteractionReceiver_NoClient_ThrowsWithTheStepsToConnectOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var neverStarted = discord.CreateGatewayClient();

        var error = Assert.Throws<InvalidOperationException>(() => discord.GatewayServer.EnsureInteractionReceiver(guild.Id));

        Assert.StartsWith("No gateway client is ready to receive the interaction.", error.Message, StringComparison.Ordinal);
        Assert.Contains("CreateGatewayClient()", error.Message, StringComparison.Ordinal);
        Assert.Contains("WaitForReadyAsync", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureInteractionReceiver_ReadyThenDetachedThenResumed_FollowsTheSession()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var (client, _) = await StartAsync(discord, NoIntent);
        using var owned = client;

        // Neither an intent nor the bot's membership is needed.
        discord.GatewayServer.EnsureInteractionReceiver(guild.Id);
        discord.GatewayServer.EnsureInteractionReceiver(elsewhere.Id);
        discord.GatewayServer.EnsureInteractionReceiver(null);

        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        Assert.Throws<InvalidOperationException>(() => discord.GatewayServer.EnsureInteractionReceiver(guild.Id));

        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        discord.GatewayServer.EnsureInteractionReceiver(guild.Id);
    }

    [Fact]
    public async Task EnsureInteractionReceiver_OtherShardReady_NamesTheMissingShard()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Shard = new Shard(1, 2) });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        discord.GatewayServer.EnsureInteractionReceiver(OddGuildId);
        var guild = Assert.Throws<InvalidOperationException>(() => discord.GatewayServer.EnsureInteractionReceiver(EvenGuildId));
        var privateChannel = Assert.Throws<InvalidOperationException>(() => discord.GatewayServer.EnsureInteractionReceiver(null));

        Assert.Contains($"the shard of the guild {EvenGuildId}", guild.Message, StringComparison.Ordinal);
        Assert.Contains("the ready shards are 1 of 2", guild.Message, StringComparison.Ordinal);
        Assert.Contains("shard 0", privateChannel.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureInteractionReceiver_AfterDispose_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.GatewayServer.EnsureInteractionReceiver(null));
    }

    [Fact]
    public async Task FindInteractionMessageChannel_PublicEphemeralAndUnknownMessages_GivesTheChannelOfTheGesture()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        var secret = await discord
            .Interactions.SlashCommand("secret", alice, general.Id)
            .ExecuteAsync(
                interaction =>
                    interaction.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "psst", Flags = MessageFlags.Ephemeral }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Equal((general.Id, (ulong?)guild.Id), Place(message));
        Assert.Equal((general.Id, (ulong?)guild.Id), Place(secret.Response!.Id));
        Assert.Null(discord.State.FindInteractionMessageChannel(general.Id));

        (ulong, ulong?) Place(ulong messageId)
        {
            var channel = discord.State.FindInteractionMessageChannel(messageId)!;
            return (channel.Id, channel.GuildId);
        }
    }
}
