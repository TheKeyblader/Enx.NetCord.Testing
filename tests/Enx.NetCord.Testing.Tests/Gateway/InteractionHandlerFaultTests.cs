using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Logging;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-08C, Gateway part (ADR 0009, amendment 09D): the exception NetCord logs while a handler handles an interaction is kept with that interaction,
/// and only with it. Read in the state: the interactions are created by the internal operation of the delivery paths, not by <c>DispatchAsync</c>.
/// </summary>
public sealed class InteractionHandlerFaultTests
{
    private const string Key = "harness:gateway-dispatch";

    // Explicit guild ID whose millisecond puts it on shard 1 of 2: (id >> 22) % 2.
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    // Only a regression reaches it: the test then fails instead of hanging.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        public World()
        {
            Guild = Discord.Seed.Guild("Test", id: OddGuildId);
            General = Guild.TextChannel("general");
            Alice = Guild.Member("alice");
        }

        public FakeDiscord Discord { get; } = FakeDiscord.Create();

        public SeededGuild Guild { get; }

        public SeededTextChannel General { get; }

        public ulong Alice { get; }

        /// <summary>Creates a slash command interaction and returns its ID; nothing waits for its handler.</summary>
        public ulong Use(string command = "ping", InteractionDelivery delivery = InteractionDelivery.Gateway) =>
            Discord
                .Interactions.Materialize(Discord.Interactions.SlashCommand(command, Alice, General.Id), delivery)
                .Creation.Interaction.Id;

        public ImmutableArray<InteractionHandlerFault> Faults(ulong interactionId) =>
            Discord.State.GetInteractionOutcome(interactionId, out _)!.HandlerFaults;

        /// <summary>Waits for the faults as <c>WaitForAsync</c> does, by the signal armed with the picture; <see cref="Guard"/> bounds the whole wait.</summary>
        public Task<ImmutableArray<InteractionHandlerFault>> WaitForFaultsAsync(ulong interactionId, int count = 1)
        {
            return WaitCoreAsync().WaitAsync(Guard, Ct);

            async Task<ImmutableArray<InteractionHandlerFault>> WaitCoreAsync()
            {
                while (true)
                {
                    var faults = Discord.State.GetInteractionOutcome(interactionId, out var changed)!.HandlerFaults;
                    if (faults.Length >= count)
                    {
                        return faults;
                    }

                    await changed.WaitAsync(Ct);
                }
            }
        }

        public async Task StartAsync(GatewayClient client)
        {
            await client.StartAsync(cancellationToken: Ct);
            await Discord.Gateway.WaitForReadyAsync(client, Ct);
        }

        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory, Parity(Key), Parity("INTERACTION_CREATE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandlerThrows_BeforeAnySuspension_IsKeptOnceTheGatewayIsIdle(bool asynchronous)
    {
        await using var world = new World();
        var logger = new ExceptionLogger();
        var boom = new NotSupportedException("boom");
        using var client = world.Discord.CreateGatewayClient(new() { Logger = logger });
        client.InteractionCreate += asynchronous ? ThrowAsync : _ => throw boom;
        await world.StartAsync(client);
        var facts = world.Discord.State.TakeProjection().LastChangeNumber;

        var id = world.Use();
        await world.Discord.Gateway.FlushAsync(Ct);

        var fault = Assert.Single(world.Faults(id));
        Assert.Equal(1, fault.SessionNumber);
        Assert.Same(boom, fault.Exception.SourceException);
        Assert.Same(boom, Assert.Single(logger.Exceptions));
        Assert.Equal(facts + 1, world.Discord.State.TakeProjection().LastChangeNumber); // the interaction only: a fault is not a fact
#pragma warning disable CS1998 // the exception must come from an async method that never suspends
        async ValueTask ThrowAsync(Interaction interaction) => throw boom;
#pragma warning restore CS1998
    }

    [Fact, Parity(Key)]
    public async Task HandlerThrows_AfterItsResponse_BothAreKept()
    {
        await using var world = new World();
        using var client = world.Discord.CreateGatewayClient();
        client.InteractionCreate += async interaction =>
        {
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
            throw new NotSupportedException("boom");
        };
        await world.StartAsync(client);

        var id = world.Use();

        Assert.Equal("boom", Assert.Single(await world.WaitForFaultsAsync(id)).Exception.SourceException.Message);
        Assert.Equal("pong", world.Discord.Interactions.GetResult(id).Response!.Content);
    }

    // Guard (PAR-SEAM-04): NetCord logs the failure of a suspended handler in the flow of the frame it handles. If it stopped doing so (a log from
    // another flow, a handler started without its execution context), the fault would be lost, or go to the interaction of another frame.
    [Fact, Parity(Key), Parity("INTERACTION_CREATE")]
    public async Task HandlerThrows_AfterARealSuspension_NetCordLogsItInTheFlowOfItsFrame()
    {
        await using var world = new World();
        var logger = new FlowLogger();
        var (first, second) = (Signal(), Signal());
        using var client = world.Discord.CreateGatewayClient(new() { Logger = logger });
        client.InteractionCreate += async interaction =>
        {
            var isFirst = ((SlashCommandInteraction)interaction).Data.Name == "first";
            await (isFirst ? first : second).Task;
            throw new NotSupportedException(isFirst ? "first" : "second");
        };
        await world.StartAsync(client);
        var (firstId, secondId) = (world.Use("first"), world.Use("second"));
        await world.Discord.Gateway.FlushAsync(Ct); // both suspended, the client reads the next frame

        // The marks first, from the log itself: without them the fault never comes, and waiting for it would hide the drift.
        second.SetResult();
        await AssertMarksAsync("second", ("second", secondId));
        Assert.Equal("second", Assert.Single(await world.WaitForFaultsAsync(secondId)).Exception.SourceException.Message);
        Assert.Empty(world.Faults(firstId));

        first.SetResult();
        await AssertMarksAsync("first", ("second", secondId), ("first", firstId));
        Assert.Equal("first", Assert.Single(await world.WaitForFaultsAsync(firstId)).Exception.SourceException.Message);
        Assert.Single(world.Faults(secondId));

        async Task AssertMarksAsync(string message, params (string Message, ulong? InteractionId)[] expected)
        {
            var logged = await logger.HasLoggedAsync(message);
            var marks = logger.Marks.ToArray();
            Assert.True(
                logged && marks.SequenceEqual(expected),
                "NetCord no longer logs the failure of a handler in the flow of its frame: see PAR-SEAM-04. "
                    + $"Expected: {string.Join(", ", expected)}; logged: {string.Join(", ", marks)}."
            );
        }
    }

    [Fact, Parity(Key)]
    public async Task HandlersThrow_TwoOfTheSameClient_AreKeptInTheOrderOfTheirLog()
    {
        await using var world = new World();
        var suspended = Signal();
        using var client = world.Discord.CreateGatewayClient();
        client.InteractionCreate += async _ =>
        {
            await suspended.Task;
            throw new NotSupportedException("first");
        };
        client.InteractionCreate += _ => ValueTask.FromException(new NotSupportedException("second"));
        await world.StartAsync(client);

        var id = world.Use();
        await world.Discord.Gateway.FlushAsync(Ct);

        // NetCord awaits the tasks of the handlers in order: the second failure is logged once the first handler has resumed.
        Assert.Empty(world.Faults(id));
        suspended.SetResult();
        var faults = await world.WaitForFaultsAsync(id, 2);
        Assert.Equal(["first", "second"], faults.Select(f => f.Exception.SourceException.Message));
        Assert.Equal([1L, 1L], faults.Select(f => f.SessionNumber));
    }

    [Fact, Parity(Key)]
    public async Task HandlersThrow_TwoClients_EachFaultHasItsSession()
    {
        await using var world = new World();
        using var one = world.Discord.CreateGatewayClient();
        using var two = world.Discord.CreateGatewayClient();
        one.InteractionCreate += _ => throw new NotSupportedException("one");
        two.InteractionCreate += _ => throw new NotSupportedException("two");
        await world.StartAsync(one);
        await world.StartAsync(two);

        var id = world.Use();
        await world.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [(1L, "one"), (2L, "two")],
            world.Faults(id).Select(f => (f.SessionNumber, f.Exception.SourceException.Message)).Order()
        );
    }

    [Fact, Parity(Key), Parity("shard-routing")]
    public async Task HandlerThrows_ShardedClient_IsKeptAndTheLoggerOfTheShardReceivesIt()
    {
        await using var world = new World();
        var loggers = new ConcurrentDictionary<int, ExceptionLogger>();
        using var client = world.Discord.CreateShardedGatewayClient(
            new()
            {
                TotalShardCount = 2,
                LoggerFactory = shard => shard is { } s ? loggers.GetOrAdd(s.Id, _ => new ExceptionLogger()) : null,
            }
        );
        client.InteractionCreate += (_, _) => throw new NotSupportedException("boom");
        await client.StartAsync(cancellationToken: Ct);
        await world.Discord.Gateway.WaitForReadyAsync(client, Ct);

        var id = world.Use();
        await world.Discord.Gateway.FlushAsync(Ct);

        var fault = Assert.Single(world.Faults(id));
        Assert.Same(fault.Exception.SourceException, Assert.Single(loggers[1].Exceptions));
        Assert.Empty(loggers[0].Exceptions);
    }

    [Fact, Parity(Key), Parity("MESSAGE_CREATE")]
    public async Task HandlerOfAnotherEvent_Throws_IsLoggedButNotKept()
    {
        await using var world = new World();
        var logger = new ExceptionLogger();
        var release = Signal();
        using var client = world.Discord.CreateGatewayClient(new() { Logger = logger });
        client.InteractionCreate += async _ => await release.Task;
        client.MessageCreate += _ => throw new NotSupportedException("message");
        await world.StartAsync(client);

        // The interaction is still being handled when the message, the next frame of the same connection, fails.
        var id = world.Use();
        world.General.Message("hello", world.Alice);
        await world.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal("message", Assert.Single(logger.Exceptions).Message);
        Assert.Empty(world.Faults(id));
        release.SetResult();
    }

    [Fact, Parity(Key)]
    public async Task CloseHandler_RaisedByTheInteractionHandler_IsKeptWithTheInteraction()
    {
        await using var world = new World();
        using var client = world.Discord.CreateGatewayClient();
        client.InteractionCreate += async _ => await client.CloseAsync(cancellationToken: Ct);
        client.Close += () => throw new NotSupportedException("closing");
        await world.StartAsync(client);

        var id = world.Use();

        Assert.Equal("closing", Assert.Single(await world.WaitForFaultsAsync(id)).Exception.SourceException.Message);
    }

    [Fact, Parity(Key)]
    public async Task CloseHandler_OfAnotherClientClosedByTheHandler_IsNotKept()
    {
        await using var world = new World();
        var logger = new ExceptionLogger();
        using var other = world.Discord.CreateGatewayClient(new() { Shard = new Shard(0, 2), Logger = logger });
        other.Close += () => throw new NotSupportedException("other");
        using var client = world.Discord.CreateGatewayClient(new() { Shard = new Shard(1, 2) });
        var closed = Signal();
        client.InteractionCreate += async _ =>
        {
            await other.CloseAsync(cancellationToken: Ct);
            closed.SetResult();
        };
        await world.StartAsync(other);
        await world.StartAsync(client);

        var id = world.Use();
        await closed.Task.WaitAsync(Guard, Ct);
        await world.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal("other", Assert.Single(logger.Exceptions).Message);
        Assert.Empty(world.Faults(id));
    }

    // The connection has no session any more once the close is queued: the frame carries it.
    [Fact, Parity(Key), Parity("4000")]
    public async Task HandlerThrows_CloseQueuedBeforeTheFrameIsRead_IsKeptWithItsSession()
    {
        await using var world = new World();
        using var release = new ManualResetEventSlim();
        var entered = Signal();
        using var client = world.Discord.CreateGatewayClient();
        client.MessageCreate += _ =>
        {
            entered.SetResult();
            release.Wait(Ct); // holds the read loop: the next frames stay in the queue
            return default;
        };
        client.InteractionCreate += _ => throw new NotSupportedException("boom");
        await world.StartAsync(client);

        world.General.Message("hello", world.Alice);
        await entered.Task.WaitAsync(Guard, Ct);
        var id = world.Use();
        world.Discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
        Assert.Empty(world.Faults(id));
        release.Set();
        await world.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal(1, Assert.Single(world.Faults(id)).SessionNumber);
    }

    [Fact, Parity(Key), Parity("resume-replay")]
    public async Task HandlerThrows_InteractionReplayedByAResume_IsKeptEachTime()
    {
        await using var world = new World();
        using var client = world.Discord.CreateGatewayClient();
        client.InteractionCreate += _ => throw new NotSupportedException("boom");
        await world.StartAsync(client);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        var id = world.Use();
        await world.Discord.Gateway.FlushAsync(Ct);
        Assert.Single(world.Faults(id));

        // The client lost its connection before it noted the interaction: it resumes from the sequence number that precedes it.
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await world.Discord.Gateway.WaitForReadyAsync(client, Ct);
        await world.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal([1L, 1L], world.Faults(id).Select(f => f.SessionNumber));
    }

    // An event written by the test is not an interaction of the fake, even with the payload of one.
    [Fact, Parity(Key)]
    public async Task HandlerThrows_InteractionCreateWrittenByTheTest_IsLoggedButNotKept()
    {
        await using var world = new World();
        var logger = new ExceptionLogger();
        using var client = world.Discord.CreateGatewayClient(new() { Logger = logger });
        client.InteractionCreate += _ => throw new NotSupportedException("boom");
        await world.StartAsync(client);
        var (creation, payload) = world.Discord.Interactions.Materialize(
            world.Discord.Interactions.SlashCommand("ping", world.Alice, world.General.Id),
            InteractionDelivery.Direct
        );

        world.Discord.Gateway.Dispatch("INTERACTION_CREATE", Encoding.UTF8.GetString(payload), world.Guild.Id);
        await world.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal("boom", Assert.Single(logger.Exceptions).Message);
        Assert.Empty(world.Faults(creation.Interaction.Id));
    }

    [Theory, Parity(Key)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandlerThrows_NoLoggerOrOneThatThrows_IsKept(bool throwingLogger)
    {
        await using var world = new World();
        using var client = world.Discord.CreateGatewayClient(new() { Logger = throwingLogger ? new ThrowingLogger() : null });
        client.InteractionCreate += _ => throw new NotSupportedException("boom");
        await world.StartAsync(client);

        var id = world.Use();
        await world.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal("boom", Assert.Single(world.Faults(id)).Exception.SourceException.Message);
    }

    [Fact, Parity(Key)]
    public async Task HandlerThrows_FakeDisposedWhileItWasSuspended_IsOnlyLogged()
    {
        var world = new World();
        await using var lifetime = world;
        var (firstLogged, secondLogged) = (Signal(), Signal());
        var logger = new ExceptionLogger
        {
            // NetCord also logs that it cannot reconnect to a disposed fake, at any moment: only the handlers' exceptions matter.
            Received = exception =>
            {
                if (exception is NotSupportedException)
                {
                    (exception.Message == "first" ? firstLogged : secondLogged).SetResult();
                }
            },
        };
        var release = Signal();
        using var client = world.Discord.CreateGatewayClient(new() { Logger = logger });
        client.InteractionCreate += _ => ThrowLateAsync("first");
        client.InteractionCreate += _ => ThrowLateAsync("second");
        await world.StartAsync(client);
        var id = world.Use();
        await world.Discord.Gateway.FlushAsync(Ct);

        await world.Discord.DisposeAsync();
        release.SetResult();
        await firstLogged.Task.WaitAsync(Guard, Ct);
        await secondLogged.Task.WaitAsync(Guard, Ct);

        // NetCord logs the second failure once the log of the first has returned, so the fake has observed the first one.
        Assert.Equal(["first", "second"], logger.Exceptions.OfType<NotSupportedException>().Select(e => e.Message));
        Assert.Empty(world.Faults(id));

        async ValueTask ThrowLateAsync(string message)
        {
            await release.Task;
            throw new NotSupportedException(message);
        }
    }

    [Theory, Parity(Key)]
    [InlineData(LogLevel.Warning, true, false)]
    [InlineData(LogLevel.Error, true, true)]
    [InlineData(LogLevel.Critical, true, true)]
    [InlineData(LogLevel.Error, false, false)]
    public async Task Log_InTheFlowOfAnInteraction_KeepsOnlyTheExceptionsOfAnError(LogLevel level, bool withException, bool kept)
    {
        await using var world = new World();
        using var harness = new Rest.RestTestHarness();
        var provider = world.Discord.GatewayServer.CreateProvider();
        using var connection = (FakeWebSocketConnection)provider.CreateConnection();
        var id = world.Use(delivery: InteractionDelivery.Direct);
        var context = new RestPipelineContext(harness.Context.Routes, world.Discord.State, harness.Context.Identities);
        var logger = new FakeGatewayLogger(null, context, provider);

        GatewayFlow.Begin(connection).Fill(new GatewayFrame([], 0, "INTERACTION_CREATE", 1) { InteractionId = id, SessionNumber = 7 });
        logger.Log(level, "state", withException ? new NotSupportedException("boom") : null, static (s, _) => s);

        Assert.Equal(kept ? [7L] : [], world.Faults(id).Select(f => f.SessionNumber));
    }

    [Fact, Parity(Key)]
    public async Task ReceiveAsync_FragmentsThenAClose_MarksTheFlowOnlyWithTheLastFragmentOfTheInteraction()
    {
        await using var world = new World();
        using var connection = await IdentifyRawAsync(world.Discord, GatewayIntents.Guilds);
        var id = world.Use();
        world.Discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
        var buffer = new byte[64];
        var marks = new List<(bool End, ulong? InteractionId, long? SessionNumber)>();
        while (true)
        {
            var result = await connection.ReceiveAsync(buffer, Ct);
            var mark = GatewayFlow.Current!;
            Assert.Same(connection, mark.Connection);
            marks.Add((result.EndOfMessage, mark.InteractionId, mark.SessionNumber));
            if (result.MessageType == global::NetCord.Gateway.WebSockets.WebSocketMessageType.Close)
            {
                break;
            }
        }

        Assert.Equal((true, id, 1), Assert.Single(marks, mark => mark.InteractionId is not null || mark.SessionNumber is not null));
        Assert.True(marks.Count(mark => !mark.End) > 1);
        Assert.Equal((true, (ulong?)null, (long?)null), marks[^1]);
    }

    [Fact, Parity(Key)]
    public async Task RecordInteractionHandlerFault_UnknownInteraction_IsIgnored()
    {
        await using var world = new World();
        var id = world.Use(delivery: InteractionDelivery.Direct);

        world.Discord.State.GetInteractionOutcome(id, out var changed);
        world.Discord.State.RecordInteractionHandlerFault(123, 1, new NotSupportedException());

        Assert.False(changed.IsCompleted);
        world.Discord.State.RecordInteractionHandlerFault(id, 1, new NotSupportedException());
        Assert.True(changed.IsCompleted);
        Assert.Single(world.Faults(id));
    }

    /// <summary>Keeps the exceptions it receives, in order.</summary>
    private sealed class ExceptionLogger : IGatewayLogger
    {
        public ConcurrentQueue<Exception> Exceptions { get; } = new();

        public Action<Exception>? Received { get; init; }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                Exceptions.Enqueue(exception);
                Received?.Invoke(exception);
            }
        }
    }

    /// <summary>Notes, for each exception, the interaction the current flow is marked with.</summary>
    private sealed class FlowLogger : IGatewayLogger
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _logged = new(StringComparer.Ordinal);

        public ConcurrentQueue<(string Message, ulong? InteractionId)> Marks { get; } = new();

        /// <summary>Waits for the exception with this message, at most <see cref="Guard"/>.</summary>
        public async Task<bool> HasLoggedAsync(string message)
        {
            try
            {
                await LoggedOf(message).Task.WaitAsync(Guard, Ct);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                Marks.Enqueue((exception.Message, GatewayFlow.Current?.InteractionId));
                LoggedOf(exception.Message).TrySetResult();
            }
        }

        private TaskCompletionSource LoggedOf(string message) => _logged.GetOrAdd(message, _ => Signal());
    }

    private sealed class ThrowingLogger : IGatewayLogger
    {
        public bool IsEnabled(LogLevel logLevel) => throw new InvalidOperationException("logger");

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            throw new InvalidOperationException("logger");
    }
}
