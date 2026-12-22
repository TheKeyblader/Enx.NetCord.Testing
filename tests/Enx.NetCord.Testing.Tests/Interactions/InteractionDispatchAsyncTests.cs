using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Logging;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The Gateway path from the test's side (M3-08; ADR 0009, § 11): <c>request.DispatchAsync()</c> commits, waits for the Gateway to be idle and
/// returns the snapshot; nothing is created without a ready session. The dispatch itself is covered by <c>Gateway/InteractionDispatchTests</c>.
/// </summary>
public sealed class InteractionDispatchAsyncTests
{
    // Explicit guild ID whose millisecond puts it on shard 1 of 2: (id >> 22) % 2.
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>One request of each family, and the NetCord type the bot receives.</summary>
    public static TheoryData<string, Type> Families => new()
    {
        { "slash", typeof(SlashCommandInteraction) },
        { "autocomplete", typeof(AutocompleteInteraction) },
        { "user", typeof(UserCommandInteraction) },
        { "message", typeof(MessageCommandInteraction) },
        { "button", typeof(ButtonInteraction) },
        { "string menu", typeof(StringMenuInteraction) },
        { "user menu", typeof(UserMenuInteraction) },
        { "role menu", typeof(RoleMenuInteraction) },
        { "mentionable menu", typeof(MentionableMenuInteraction) },
        { "channel menu", typeof(ChannelMenuInteraction) },
        { "displayed modal", typeof(ModalInteraction) },
        { "test modal", typeof(ModalInteraction) },
    };

    /// <summary>The names of <see cref="Families"/>, for a test that receives nothing.</summary>
    public static TheoryData<string> FamilyNames => [.. Families.Select(row => row.Data.Item1)];

    /// <summary>A guild with a panel and a displayed modal, both created by the direct path, and a count of the IDs the fake allocates.</summary>
    private sealed class World : IAsyncDisposable
    {
        private int _allocated;

        private World()
        {
            var ids = new DefaultSnowflakeGenerator();
            Discord = FakeDiscord.Create(new FakeDiscordOptions
            {
                SnowflakeGenerator = new ScriptedGenerator(timestamp =>
                {
                    Interlocked.Increment(ref _allocated);
                    return ids.Next(timestamp);
                }),
            });
            Guild = Discord.Seed.Guild("Test", id: OddGuildId);
            General = Guild.TextChannel("general");
            Alice = Guild.Member("alice");
            Mods = Guild.Role("mods");
        }

        public FakeDiscord Discord { get; }

        public SeededGuild Guild { get; }

        public SeededTextChannel General { get; }

        public ulong Alice { get; }

        public ulong Mods { get; }

        /// <summary>Gets the message with the button and the string menu.</summary>
        public ulong Panel { get; private set; }

        /// <summary>Gets the message with the four entity menus: six rows do not fit in one message.</summary>
        public ulong EntityPanel { get; private set; }

        public InteractionResult Form { get; private set; } = null!;

        /// <summary>Gets what any creation would change: the IDs allocated and the facts committed.</summary>
        public (int Allocated, long LastChange) Mark => (Volatile.Read(ref _allocated), Discord.State.TakeProjection().LastChangeNumber);

        public static async Task<World> CreateAsync()
        {
            var world = new World();
            world.Panel = await ComponentInteractionTests.PanelAsync(
                world.Discord,
                world.Alice,
                world.General.Id,
                new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)]),
                new StringMenuProperties("color", [new("Red", "red"), new("Blue", "blue")]));
            world.EntityPanel = await ComponentInteractionTests.PanelAsync(
                world.Discord,
                world.Alice,
                world.General.Id,
                new UserMenuProperties("who"),
                new RoleMenuProperties("role"),
                new MentionableMenuProperties("mention"),
                new ChannelMenuProperties("where"));
            world.Form = await world.Ping().ExecuteAsync(
                i => i.SendResponseAsync(
                    InteractionCallback.Modal(new ModalProperties("form", "Form", [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))])),
                    cancellationToken: Ct),
                cancellationToken: Ct);
            return world;
        }

        public SlashCommandRequest Ping() => Discord.Interactions.SlashCommand("ping", Alice, General.Id);

        public InteractionRequest Request(string family) => family switch
        {
            "slash" => Ping().WithUser("who", Alice).WithString("text", "é <hello>"),
            "autocomplete" => Ping().WithInteger("count", 3).Autocomplete("text", "hel"),
            "user" => Discord.Interactions.UserCommand("Inspect", Alice, General.Id, Alice),
            "message" => Discord.Interactions.MessageCommand("Quote", Alice, Panel),
            "button" => Discord.Interactions.Button("confirm", Alice, Panel),
            "string menu" => Discord.Interactions.StringMenu("color", Alice, Panel, "blue"),
            "user menu" => Discord.Interactions.UserMenu("who", Alice, EntityPanel, Alice),
            "role menu" => Discord.Interactions.RoleMenu("role", Alice, EntityPanel, Mods),
            "mentionable menu" => Discord.Interactions.MentionableMenu("mention", Alice, EntityPanel, Mods),
            "channel menu" => Discord.Interactions.ChannelMenu("where", Alice, EntityPanel, General.Id),
            "displayed modal" => Discord.Interactions.ModalSubmit(Form).WithText("name", "Alice"),
            "test modal" => Discord.Interactions.ModalSubmit("feedback", Alice, General.Id).WithText("comment", "Great bot"),
            _ => throw new ArgumentOutOfRangeException(nameof(family), family, "Unknown family."),
        };

        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static async Task<GatewayClient> StartAsync(
        FakeDiscord discord, Func<Interaction, ValueTask>? handler = null, Shard? shard = null, IGatewayLogger? logger = null)
    {
        var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds, Shard = shard, Logger = logger });
        if (handler is not null)
        {
            client.InteractionCreate += handler;
        }

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static async ValueTask PongAsync(Interaction interaction)
        => await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);

    [Theory, MemberData(nameof(Families))]
    [Parity("harness:gateway-dispatch"), Parity("INTERACTION_CREATE")]
    [Parity("interaction:2/chat_input"), Parity("interaction:2/user"), Parity("interaction:2/message")]
    [Parity("interaction:3/button"), Parity("interaction:3/string_select"), Parity("interaction:3/user_select")]
    [Parity("interaction:3/role_select"), Parity("interaction:3/mentionable_select"), Parity("interaction:3/channel_select"), Parity("interaction:4"), Parity("interaction:5")]
    public async Task DispatchAsync_EachFamily_IsReceivedWithThePayloadOfTheDirectPath(string family, Type expected)
    {
        await using var world = await World.CreateAsync();
        var received = new ConcurrentQueue<Interaction>();
        using var client = await StartAsync(world.Discord, interaction =>
        {
            received.Enqueue(interaction);
            return default;
        });

        var result = await world.Request(family).DispatchAsync(Ct);

        var interaction = Assert.Single(received);
        Assert.IsType(expected, interaction);
        Assert.Equal((result.InteractionId, world.Alice, world.General.Id), (interaction.Id, interaction.User.Id, interaction.Channel.Id));
        Assert.Same(client.Cache.Guilds[world.Guild.Id], interaction.Guild);
        Assert.Null(result.Callback);

        // Only the ID and the token distinguish it from a direct execution of the same gesture.
        var frame = Assert.Single(world.Discord.GatewayServer.Frames.Snapshot(), frame => frame.EventName == "INTERACTION_CREATE");
        var (_, direct) = world.Discord.Interactions.Materialize(world.Request(family), InteractionDelivery.Direct);
        Assert.True(JsonNode.DeepEquals(
            WithoutIdentity(Encoding.UTF8.GetString(direct)), WithoutIdentity(frame.ReadPayload()!.Value.GetProperty("d").GetRawText())));

        static JsonObject WithoutIdentity(string payload)
        {
            var node = JsonNode.Parse(payload)!.AsObject();
            Assert.True(node.Remove("id"));
            Assert.True(node.Remove("token"));
            return node;
        }
    }

    // The guild is on shard 1: a family that looked its target up wrongly would pass as a private channel, on the ready shard 0.
    [Theory, MemberData(nameof(FamilyNames)), Parity("harness:gateway-dispatch"), Parity("shard-routing")]
    public async Task DispatchAsync_OnlyAnotherShardReady_ThrowsAndCreatesNothing(string family)
    {
        await using var world = await World.CreateAsync();
        var received = new ConcurrentQueue<Interaction>();
        using var client = await StartAsync(
            world.Discord,
            interaction =>
            {
                received.Enqueue(interaction);
                return default;
            },
            new Shard(0, 2));
        var request = world.Request(family);
        var before = world.Mark;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => request.DispatchAsync(Ct));

        Assert.Contains($"the shard of the guild {world.Guild.Id}", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, world.Mark);
        await world.Discord.Gateway.FlushAsync(Ct);
        Assert.Empty(received);
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_NoReadyClient_ThrowsAndCreatesNothingThenTheSameRequestWorks()
    {
        await using var world = await World.CreateAsync();
        var request = world.Ping();
        var before = world.Mark;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => request.DispatchAsync(Ct));

        Assert.StartsWith("No gateway client is ready to receive the interaction.", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, world.Mark);

        using var client = await StartAsync(world.Discord, PongAsync);
        var first = await request.DispatchAsync(Ct);
        var second = await request.DispatchAsync(Ct);

        Assert.NotEqual(first.InteractionId, second.InteractionId);
        Assert.Equal(("pong", "pong"), (first.Response!.Content, second.Response!.Content));
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_UnknownTargetAndNoClient_ReportsTheTarget()
    {
        await using var world = await World.CreateAsync();
        var interactions = world.Discord.Interactions;

        await RefusedAsync(interactions.SlashCommand("ping", world.Alice, 123456789), "123456789");
        await RefusedAsync(interactions.Button("confirm", world.Alice, 987654321), "987654321");
        await RefusedAsync(interactions.MessageCommand("Quote", world.Alice, 987654321), "987654321");

        using var rest = world.Discord.CreateRestClient();
        await rest.DeleteChannelAsync(world.General.Id, cancellationToken: Ct);
        await RefusedAsync(interactions.ModalSubmit(world.Form).WithText("name", "Alice"), $"{world.General.Id}");

        async Task RefusedAsync(InteractionRequest request, string target)
        {
            var before = world.Mark;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => request.DispatchAsync(Ct));
            Assert.Contains(target, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("gateway client", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, world.Mark);
        }
    }

    [Fact, Parity("harness:gateway-dispatch"), Parity("callback:4")]
    public async Task DispatchAsync_BotAnswersAndFollowsUp_TheResultHoldsBoth()
    {
        await using var world = await World.CreateAsync();
        using var client = await StartAsync(world.Discord, async interaction =>
        {
            await PongAsync(interaction);
            await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);
        });

        var result = await world.Ping().DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(message => message.Content == "pong");
        Assert.Equal(InteractionCallbackEntry.Rest, result.Callback!.Entry);
        Assert.Equal("more", Assert.Single(result.Followups).Content);
        Assert.Equal(2, result.Requests.Count);
        Assert.Empty(result.RejectedCallbacks);
    }

    [Fact, Parity("harness:gateway-dispatch"), Parity("rule:rejected-callbacks"), Parity("40060")]
    public async Task DispatchAsync_TwoReadyClientsAnswer_TheFirstWinsAndTheOtherIsRejected()
    {
        await using var world = await World.CreateAsync();
        var refusals = new ConcurrentQueue<HttpStatusCode>();
        using var first = await StartAsync(world.Discord, AnswerAsync);
        using var second = await StartAsync(world.Discord, AnswerAsync);

        var result = await world.Ping().DispatchAsync(Ct);

        Assert.Equal("pong", result.Response!.Content);
        Assert.Equal(40060, Assert.Single(result.RejectedCallbacks).ErrorCode);
        Assert.Equal(HttpStatusCode.BadRequest, Assert.Single(refusals));

        async ValueTask AnswerAsync(Interaction interaction)
        {
            try
            {
                await PongAsync(interaction);
            }
            catch (RestException exception)
            {
                refusals.Enqueue(exception.StatusCode);
            }
        }
    }

    [Fact, Parity("harness:gateway-dispatch"), Parity("callback:8"), Parity("callback:9")]
    public async Task DispatchAsync_ChoicesThenModalThenSubmission_FollowEachOther()
    {
        await using var world = await World.CreateAsync();
        using var client = await StartAsync(world.Discord, async interaction =>
        {
            InteractionCallbackProperties callback = interaction switch
            {
                AutocompleteInteraction => InteractionCallback.Autocomplete([new("Hello", "hello")]),
                ModalInteraction modal => InteractionCallback.Message($"thanks for {modal.Data.CustomId}"),
                _ => InteractionCallback.Modal(new ModalProperties("survey", "Survey", [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))])),
            };
            await interaction.SendResponseAsync(callback, cancellationToken: Ct);
        });

        var typed = await world.Request("autocomplete").DispatchAsync(Ct);
        var opened = await world.Request("button").DispatchAsync(Ct);
        var submitted = await world.Discord.Interactions.ModalSubmit(opened).WithText("name", "Alice").DispatchAsync(Ct);

        Assert.Equal("hello", Assert.Single(typed.AutocompleteChoices!).ValueString);
        Assert.Equal("survey", opened.Modal!.CustomId);
        Assert.Equal("thanks for survey", submitted.Response!.Content);
    }

    // UR-127 (to be confirmed): delivered on the shard of a guild the bot is not a member of.
    [Fact, Parity("harness:gateway-dispatch"), Parity("INTERACTION_CREATE"), Parity("membership-filter")]
    public async Task DispatchAsync_UserInstallInAGuildWithoutTheBot_IsAnswered()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var lobby = guild.TextChannel("lobby");
        var alice = guild.Member("alice");
        var received = new ConcurrentQueue<Interaction>();
        using var client = await StartAsync(discord, async interaction =>
        {
            received.Enqueue(interaction);
            await PongAsync(interaction);
        });

        var result = await discord.Interactions.SlashCommand("ping", alice, lobby.Id).WithUserInstall().DispatchAsync(Ct);

        var interaction = Assert.Single(received);
        Assert.Equal(guild.Id, interaction.GuildId);
        Assert.Null(interaction.Guild);
        Assert.Equal("pong", result.Response!.Content);
    }

    [Fact, Parity("harness:gateway-dispatch"), Parity("INTERACTION_CREATE")]
    public async Task DispatchAsync_DMWithTheBot_IsAnsweredWithoutGuild()
    {
        await using var world = await World.CreateAsync();
        var dm = world.Discord.Seed.DMChannel(world.Alice);
        var received = new ConcurrentQueue<Interaction>();
        using var client = await StartAsync(
            world.Discord,
            async interaction =>
            {
                received.Enqueue(interaction);
                await PongAsync(interaction);
            },
            new Shard(0, 2));

        var result = await world.Discord.Interactions.SlashCommand("ping", world.Alice, dm.Id).DispatchAsync(Ct);

        var interaction = Assert.Single(received);
        Assert.Equal((dm.Id, (ulong?)null), (interaction.Channel.Id, interaction.GuildId));
        Assert.Equal("pong", result.Response!.Content);
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_HandlerSuspends_TheResultShowsWhatItDidSoFar()
    {
        await using var world = await World.CreateAsync();
        var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = await StartAsync(world.Discord, async interaction =>
        {
            await interaction.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
            await work.Task;
            await interaction.ModifyResponseAsync(message => message.Content = "done", cancellationToken: Ct);
        });

        var result = await world.Ping().DispatchAsync(Ct);

        Assert.True(result.Callback!.IsDeferred);
        Assert.Empty(result.Response!.Content);
        work.SetResult();
        var completed = await world.Discord.Interactions.WaitForAsync(result.InteractionId, r => r.Response?.Content == "done", Ct);
        Assert.Equal(result.InteractionId, completed.InteractionId);
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_HandlerThrows_TheClientLogsItAndTheResultHasNoResponse()
    {
        await using var world = await World.CreateAsync();
        var logger = new ExceptionLogger();
        using var client = await StartAsync(world.Discord, _ => throw new NotSupportedException("boom"), logger: logger);

        var result = await world.Ping().DispatchAsync(Ct);

        result.ShouldNotHaveResponded();
        Assert.Equal("boom", Assert.IsType<NotSupportedException>(Assert.Single(logger.Exceptions)).Message);
    }

    // Not supported, but it does not hang: the awaiting handler gives the read loop back, and the outer dispatch stops waiting for it.
    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_AwaitedInAHandler_TheOuterDispatchDoesNotWaitForIt()
    {
        await using var world = await World.CreateAsync();
        var nested = new TaskCompletionSource<InteractionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = await StartAsync(world.Discord, async interaction =>
        {
            if (interaction is ButtonInteraction)
            {
                await PongAsync(interaction);
                return;
            }

            nested.SetResult(await world.Request("button").DispatchAsync(Ct));
        });

        var outer = await world.Ping().DispatchAsync(Ct);

        Assert.Null(outer.Callback);
        Assert.Equal("pong", (await nested.Task.WaitAsync(Ct)).Response!.Content);
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_AlreadyCanceled_CreatesNothing()
    {
        await using var world = await World.CreateAsync();
        using var client = await StartAsync(world.Discord, PongAsync);
        var before = world.Mark;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => world.Ping().DispatchAsync(new CancellationToken(canceled: true)));

        Assert.Equal(before, world.Mark);
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_CanceledWhileWaiting_TheMessageGivesTheCreatedInteraction()
    {
        await using var world = await World.CreateAsync();
        using var connection = await IdentifyRawAsync(world.Discord, GatewayIntents.Guilds); // never read: the Gateway stays busy
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var dispatch = world.Ping().DispatchAsync(cancellation.Token);
        Assert.False(dispatch.IsCompleted);
        await cancellation.CancelAsync();
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatch);

        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        Assert.Contains("frame(s) not read", canceled.Message, StringComparison.Ordinal);
        var received = await ReceiveDispatchAsync(connection, "INTERACTION_CREATE");
        var id = ulong.Parse(received.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"GetResult({id})", canceled.Message, StringComparison.Ordinal);
        Assert.Null(world.Discord.Interactions.GetResult(id).Callback);
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_GatewayDoesNotSettle_TheMessageGivesTheCreatedInteraction()
    {
        await using var world = await World.CreateAsync();
        using var connection = await IdentifyRawAsync(world.Discord, GatewayIntents.Guilds); // never read: the Gateway stays busy

        var dispatch = world.Ping().DispatchAsync(Ct);
        for (var i = 0; i <= FakeGatewayServer.MaxFactsPerFlush; i++)
        {
            world.General.Message("more", world.Alice); // not dispatched to this session: no GUILD_MESSAGES
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => dispatch);

        var received = await ReceiveDispatchAsync(connection, "INTERACTION_CREATE");
        Assert.Contains($"GetResult({received.GetProperty("id").GetString()})", error.Message, StringComparison.Ordinal);
        Assert.Contains("does not settle", Assert.IsType<InvalidOperationException>(error.InnerException).Message, StringComparison.Ordinal);
    }

    [Fact, Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_FakeDisposed_ThrowsObjectDisposedException()
    {
        var world = await World.CreateAsync();
        await using var lifetime = world;
        using var connection = await IdentifyRawAsync(world.Discord, GatewayIntents.Guilds);
        var request = world.Ping();

        var waiting = request.DispatchAsync(Ct);
        await world.Discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => request.DispatchAsync(Ct));
    }

    private sealed class ExceptionLogger : IGatewayLogger
    {
        public ConcurrentQueue<Exception> Exceptions { get; } = new();

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                Exceptions.Enqueue(exception);
            }
        }
    }
}
