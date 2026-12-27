using System.Globalization;
using Enx.NetCord.Testing.Services;
using Enx.NetCord.Testing.Tests.Interactions;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// The harness with a connected client (M3-09; ADR 0008, amendment 08B): <c>ConnectGateway</c>, then <c>bot.ExecuteAsync</c> sends the interaction by
/// <c>INTERACTION_CREATE</c> and gives the same outcomes as the direct path.
/// </summary>
public sealed class ConnectedHarnessTests
{
    private const string Key = "harness:gateway-dispatch";

    // Explicit guild ID whose millisecond puts it on shard 1 of 2: (id >> 22) % 2.
    private const ulong OddGuildId = 100_000_000_001UL << 22;
    private const string GlobalCommands = "PUT /applications/{application_id}/commands";

    // A wait that is never woken fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Disposing the fixture disposes its fake.
    private sealed record Fixture(FakeDiscord Discord, SeededGuild Guild, ulong General, ulong Alice) : IAsyncDisposable
    {
        public SlashCommandRequest Slash(string name) => Discord.Interactions.SlashCommand(name, Alice, General);

        public int Dispatched => Discord.GatewayServer.Frames.Snapshot().Count(f => f.EventName == "INTERACTION_CREATE");

        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static Fixture Seed(ulong? guildId = null)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", guildId);
        return new Fixture(discord, guild, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    private static ApplicationCommandService<SlashCommandContext> Slash<TModule>()
        where TModule : ApplicationCommandModule<SlashCommandContext>
    {
        var service = new ApplicationCommandService<SlashCommandContext>();
        service.AddModule<TModule>();
        return service;
    }

    private static ComponentInteractionService<TContext> Components<TContext, TModule>()
        where TContext : IComponentInteractionContext
        where TModule : ComponentInteractionModule<TContext>
    {
        var service = new ComponentInteractionService<TContext>();
        service.AddModule<TModule>();
        return service;
    }

    private static Task<FakeDiscordServices> SlashBotAsync(Fixture fixture) =>
        fixture.Discord.Services().AddApplicationCommands(Slash<SlashModule>()).ConnectGateway().BuildAsync(Ct);

    private static Task<ulong> ButtonsAsync(Fixture fixture, params string[] customIds) =>
        ComponentInteractionTests.PanelAsync(
            fixture.Discord,
            fixture.Alice,
            fixture.General,
            new ActionRowProperties([.. customIds.Select(id => new ButtonProperties(id, id, ButtonStyle.Primary))])
        );

    // --- Connection ---

    [Fact, Parity("services:lifecycle"), Parity("services:register-commands")]
    public async Task BuildAsync_ConnectGateway_TheClientIsReadyAndTheCommandsAreRegistered()
    {
        await using var fixture = Seed();

        await using var bot = await SlashBotAsync(fixture);

        var ready = Assert.Single(fixture.Discord.GatewayServer.Frames.Snapshot(), f => f.EventName == "READY");
        Assert.Equal(GatewayFrameDirection.ToClient, ready.Direction);
        fixture.Discord.Recorded.ShouldHaveRequestedOnce(GlobalCommands);
    }

    [Fact, Parity("services:lifecycle")]
    public async Task BuildAsync_ConfigurationOfTheTest_IsUsedAndLeftUnchanged()
    {
        await using var fixture = Seed();
        var configuration = new GatewayClientConfiguration { Intents = GatewayIntents.Guilds };

        await using var bot = await fixture
            .Discord.Services()
            .ConnectGateway(new() { Intents = GatewayIntents.All })
            .ConnectGateway(configuration) // the last call wins
            .AddApplicationCommands(Slash<SlashModule>())
            .BuildAsync(Ct);

        Assert.Equal((int)GatewayIntents.Guilds, IdentifiedIntents(fixture.Discord));
        Assert.Equal(GatewayIntents.Guilds, configuration.Intents);
        Assert.Null(configuration.WebSocketConnectionProvider);
        Assert.Null(configuration.RestClientConfiguration);
    }

    [Fact, Parity("services:lifecycle")]
    public async Task BuildAsync_NoConfiguration_RequestsMessageContentOnlyForTextCommands()
    {
        await using var interactions = Seed();
        await using var text = Seed();

        await using var first = await SlashBotAsync(interactions);
        await using var second = await text
            .Discord.Services()
            .ConnectGateway(new() { Intents = GatewayIntents.Guilds })
            .ConnectGateway() // back to the defaults
            .AddCommands(new global::NetCord.Services.Commands.CommandService<global::NetCord.Services.Commands.CommandContext>(), "!")
            .BuildAsync(Ct);

        Assert.Equal((int)GatewayIntents.AllNonPrivileged, IdentifiedIntents(interactions.Discord));
        Assert.Equal((int)(GatewayIntents.AllNonPrivileged | GatewayIntents.MessageContent), IdentifiedIntents(text.Discord));
    }

    [Fact, Parity("services:routing")]
    public async Task ConnectGateway_HttpHarness_ThrowsInvalidOperationExceptionInBothOrders()
    {
        await using var discord = FakeDiscord.Create();

        var after = Assert.Throws<InvalidOperationException>(() =>
            discord.Services().AddApplicationCommands(new ApplicationCommandService<HttpSlashCommandContext>()).ConnectGateway()
        );
        var before = Assert.Throws<InvalidOperationException>(() =>
            discord.Services().ConnectGateway().AddApplicationCommands(new ApplicationCommandService<HttpSlashCommandContext>())
        );

        Assert.Contains("the gateway connection runs as a Gateway bot", after.Message, StringComparison.Ordinal);
        Assert.All([after, before], e => Assert.Contains("one harness per transport", e.Message, StringComparison.Ordinal));
    }

    [Fact, Parity("services:lifecycle")]
    public async Task ConnectGateway_WithoutServiceOrAfterBuildAsync_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var builder = discord.Services().ConnectGateway();

        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildAsync(Ct));
        await using var bot = await builder.AddApplicationCommands(Slash<SlashModule>()).BuildAsync(Ct);

        Assert.Contains("AddCommands", none.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => builder.ConnectGateway());
    }

    [Fact, Parity("services:lifecycle"), Parity("50001")]
    public async Task BuildAsync_RegistrationRefusedAfterTheConnection_EndsTheSession()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);

        await Assert.ThrowsAsync<RestException>(() =>
            discord
                .Services()
                .ConnectGateway()
                .RegisterCommandsInGuild(elsewhere.Id)
                .AddApplicationCommands(Slash<SlashModule>())
                .BuildAsync(Ct)
        );

        Assert.Equal(1000, Assert.Single(discord.GatewayServer.Frames.Snapshot(), f => f.CloseCode is not null).CloseCode);
    }

    [Fact, Parity("services:lifecycle")]
    public async Task DisposeAsync_ConnectedClient_EndsTheSessionWithClose1000()
    {
        await using var fixture = Seed();
        var bot = await SlashBotAsync(fixture);

        await bot.DisposeAsync();
        await bot.DisposeAsync();

        var close = Assert.Single(fixture.Discord.GatewayServer.Frames.Snapshot(), f => f.CloseCode is not null);
        Assert.Equal((GatewayFrameDirection.FromClient, 1000), (close.Direction, close.CloseCode));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bot.ExecuteAsync(fixture.Slash("ping"), Ct));
    }

    [Fact, Parity("services:lifecycle")]
    public async Task DisposeAsync_AfterTheFake_DoesNotThrow()
    {
        var fixture = Seed();
        var bot = await SlashBotAsync(fixture);

        await fixture.DisposeAsync();

        await bot.DisposeAsync();
    }

    // --- Interactions by dispatch ---

    [Fact, Parity(Key), Parity("services:application-commands"), Parity("INTERACTION_CREATE")]
    public async Task ExecuteAsync_SlashCommand_ArrivesByInteractionCreateAndGivesBothOutcomes()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);

        var result = await bot.ExecuteAsync(fixture.Slash("echo").WithString("text", "hello"), Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "hello");
        Assert.Equal(InteractionCallbackEntry.Rest, result.Interaction.Callback!.Entry);
        Assert.Equal(1, fixture.Dispatched);
    }

    [Fact, Parity("services:application-commands")]
    public async Task ExecuteAsync_HarnessNotConnected_StaysOnTheDirectPath()
    {
        await using var fixture = Seed();
        await using var bot = await fixture.Discord.Services().AddApplicationCommands(Slash<SlashModule>()).BuildAsync(Ct);

        (await bot.ExecuteAsync(fixture.Slash("ping"), Ct)).ShouldHaveSucceeded();

        Assert.Empty(fixture.Discord.GatewayServer.Frames.Snapshot());
    }

    [Fact, Parity(Key), Parity("services:autocomplete")]
    public async Task ExecuteAsync_Autocomplete_ReturnsTheChoices()
    {
        await using var fixture = Seed();
        var commands = new ApplicationCommandService<SlashCommandContext, AutocompleteInteractionContext>();
        commands.AddModule<FruitModule>();
        await using var bot = await fixture.Discord.Services().AddApplicationCommands(commands).ConnectGateway().BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Slash("pick").Autocomplete("fruit", "ap"), Ct);

        result.ShouldHaveSucceeded();
        Assert.Equal(["apple", "apricot"], result.Interaction.AutocompleteChoices!.Select(c => c.Name));
    }

    [Fact, Parity(Key), Parity("services:component-interactions"), Parity("services:modals")]
    public async Task ExecuteAsync_ButtonThenModal_EachReachesItsService()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ButtonsAsync(fixture, "feedback");
        await using var bot = await discord
            .Services()
            .ConnectGateway()
            .AddComponentInteractions(Components<ButtonInteractionContext, ButtonModule>())
            .AddComponentInteractions(Components<ModalInteractionContext, ModalModule>())
            .BuildAsync(Ct);

        var opened = (await bot.ExecuteAsync(discord.Interactions.Button("feedback", fixture.Alice, panel), Ct)).ShouldHaveSucceeded();
        var submitted = await bot.ExecuteAsync(discord.Interactions.ModalSubmit(opened).WithText("comment", "great bot"), Ct);

        submitted.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "thanks alice: great bot");
        Assert.Equal(2, fixture.Dispatched);
    }

    [Fact, Parity(Key), Parity("field:guild-context")]
    public async Task ExecuteAsync_ContextGuild_IsTheInstanceOfTheClientCache()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "cached");
        await using var bot = await fixture
            .Discord.Services()
            .ConnectGateway()
            .AddComponentInteractions(Components<ButtonInteractionContext, CachedGuildButtonModule>())
            .BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("cached", fixture.Alice, panel), Ct);

        Assert.Equal("cached: True", result.ShouldHaveSucceeded().Response!.Content);
    }

    [Fact, Parity(Key), Parity("services:execution-result")]
    public async Task ExecuteAsync_FailuresAndExceptions_AreThoseOfTheDirectPath()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);

        var guarded = await bot.ExecuteAsync(fixture.Slash("guarded"), Ct);
        var parse = await bot.ExecuteAsync(fixture.Slash("parse").WithString("value", "x"), Ct);
        var silent = await bot.ExecuteAsync(fixture.Slash("silent"), Ct);
        var boom = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.ExecuteAsync(fixture.Slash("boom"), Ct));
        var exploding = await Assert.ThrowsAsync<ArgumentException>(() => bot.ExecuteAsync(fixture.Slash("exploding"), Ct));
        var twice = await Assert.ThrowsAsync<RestException>(() => bot.ExecuteAsync(fixture.Slash("twice"), Ct));

        guarded.ShouldHaveFailed<PreconditionFailResult>();
        parse.ShouldHaveFailed<SlashCommandTypeReaderExceptionResult>();
        silent.ShouldHaveSucceeded().ShouldNotHaveResponded();
        Assert.Equal(SlashModule.ModuleFailure, boom.Message);
        Assert.Contains(nameof(SlashModule.Boom), boom.StackTrace, StringComparison.Ordinal);
        Assert.Equal(ThrowingPreconditionAttribute.Failure, exploding.Message);
        Assert.Equal(40060, twice.Error!.Code);
    }

    // --- Exception of the execution (M3-08C; ADR 0009, amendment 09D, point 5): rethrown once by each call, whoever sends the interaction ---

    [Theory, Parity(Key), Parity("services:execution-result")]
    [InlineData("module")]
    [InlineData("precondition")]
    [InlineData("context factory")]
    [InlineData("scope")]
    public async Task ExecuteAsyncAndDispatchAsync_ExecutionThrowsBeforeSuspending_BothRethrowItAndTheLoggerReceivesIt(string origin)
    {
        await using var fixture = Seed();
        var logger = new InteractionDispatchAsyncTests.ExceptionLogger();
        var builder = fixture.Discord.Services().ConnectGateway(new() { Logger = logger });
        _ = origin switch
        {
            "context factory" => builder.AddApplicationCommands(
                Slash<SlashModule>(),
                SlashCommandContext (SlashCommandInteraction _, GatewayClient _, IServiceProvider? _) =>
                    throw new InvalidOperationException(origin)
            ),
            "scope" => builder.AddApplicationCommands(Slash<SlashModule>()).UseServices(new ThrowingScopeProvider(origin)),
            _ => builder.AddApplicationCommands(Slash<SlashModule>()),
        };
        await using var bot = await builder.BuildAsync(Ct);
        var (command, message) = origin switch
        {
            "module" => ("boom", SlashModule.ModuleFailure),
            "precondition" => ("exploding", ThrowingPreconditionAttribute.Failure),
            _ => ("ping", origin),
        };

        var executed = await Assert.ThrowsAnyAsync<Exception>(() => bot.ExecuteAsync(fixture.Slash(command), Ct));
        var dispatched = await Assert.ThrowsAnyAsync<Exception>(() => fixture.Slash(command).DispatchAsync(Ct));

        Assert.Equal([message, message], [executed.Message, dispatched.Message]);
        Assert.Equal([executed, dispatched], logger.Exceptions);
    }

    [Fact, Parity(Key), Parity("services:execution-result")]
    public async Task ExecuteAsync_ModuleThrowsAfterSuspending_RethrowsItAndTheInteractionKeepsIt()
    {
        await using var fixture = Seed();
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddApplicationCommands(Slash<GatedSlashModule>())
            .ConnectGateway()
            .BuildAsync(Ct);

        var execution = bot.ExecuteAsync(fixture.Slash("waitboom"), Ct);
        await gate.Entered.WaitAsync(Guard, Ct);
        await fixture.Discord.Gateway.FlushAsync(Ct);
        Assert.False(execution.IsCompleted);
        gate.Release();
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => execution.WaitAsync(Guard, Ct));

        Assert.Equal(SlashModule.ModuleFailure, thrown.Message);
        var frame = Assert.Single(fixture.Discord.GatewayServer.Frames.Snapshot(), f => f.EventName == "INTERACTION_CREATE");
        var id = ulong.Parse(frame.ReadPayload()!.Value.GetProperty("d").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        var kept = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Discord.Interactions.WaitForAsync(id, _ => false, Ct).WaitAsync(Guard, Ct)
        );
        Assert.Same(thrown, kept);
    }

    [Fact, Parity(Key)]
    public async Task DispatchAsync_ModuleThrowsAfterSuspending_ReturnsTheSnapshotAndWaitForAsyncRethrows()
    {
        await using var fixture = Seed();
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddApplicationCommands(Slash<GatedSlashModule>())
            .ConnectGateway()
            .BuildAsync(Ct);

        var result = await fixture.Slash("waitboom").DispatchAsync(Ct);
        result.ShouldNotHaveResponded();
        gate.Release();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Discord.Interactions.WaitForAsync(result.InteractionId, _ => false, Ct).WaitAsync(Guard, Ct)
        );
        Assert.Equal(SlashModule.ModuleFailure, thrown.Message);
    }

    [Theory, Parity(Key), Parity("services:routing")]
    [InlineData("button")]
    [InlineData("autocomplete")]
    public async Task DispatchAsync_NoServiceTakesTheInteraction_TheRefusalStaysInTheHarness(string family)
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "confirm");
        InteractionRequest Request() =>
            family == "button"
                ? fixture.Discord.Interactions.Button("confirm", fixture.Alice, panel)
                : fixture.Slash("pick").Autocomplete("fruit", "ap");
        using var other = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        other.InteractionCreate += async interaction =>
            await interaction.SendResponseAsync(
                interaction is AutocompleteInteraction
                    ? InteractionCallback.Autocomplete([new("Apple", "apple")])
                    : InteractionCallback.Message("other"),
                cancellationToken: Ct
            );
        await other.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(other, Ct);
        var logger = new InteractionDispatchAsyncTests.ExceptionLogger();
        await using var bot = await fixture
            .Discord.Services()
            .AddComponentInteractions(Components<ModalInteractionContext, ModalModule>())
            .ConnectGateway(new() { Logger = logger })
            .BuildAsync(Ct);

        var result = await Request().DispatchAsync(Ct);
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.ExecuteAsync(Request(), Ct));

        Assert.NotNull(result.Callback);
        Assert.StartsWith("No service of the harness receives", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(logger.Exceptions);
    }

    [Theory, Parity(Key)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_HandlerOfAnotherClientThrows_RethrowsItWithTheFailureOfTheModule(bool moduleThrows)
    {
        await using var fixture = Seed();
        using var other = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        other.InteractionCreate += _ => throw new NotSupportedException("other");
        await other.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(other, Ct);
        await using var bot = await SlashBotAsync(fixture);

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => bot.ExecuteAsync(fixture.Slash(moduleThrows ? "boom" : "ping"), Ct));

        if (moduleThrows)
        {
            Assert.Equal(
                ["other", SlashModule.ModuleFailure],
                Assert.IsType<AggregateException>(thrown).InnerExceptions.Select(e => e.Message)
            );
        }
        else
        {
            Assert.Equal("other", Assert.IsType<NotSupportedException>(thrown).Message);
        }
    }

    [Fact, Parity(Key)]
    public async Task ExecuteAsync_HandlerOfAnotherClientThrowsWhileTheModuleIsSuspended_DoesNotWaitForTheModule()
    {
        await using var fixture = Seed();
        using var other = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        other.InteractionCreate += _ => throw new NotSupportedException("other");
        await other.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(other, Ct);
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddApplicationCommands(Slash<GatedSlashModule>())
            .ConnectGateway()
            .BuildAsync(Ct);

        // The gate is still closed when the call ends.
        var thrown = await Assert.ThrowsAsync<NotSupportedException>(() =>
            bot.ExecuteAsync(fixture.Slash("waitboom"), Ct).WaitAsync(Guard, Ct)
        );

        Assert.Equal("other", thrown.Message);
        Assert.True(gate.Entered.IsCompleted);
        gate.Release();
    }

    [Fact, Parity(Key)]
    public async Task ExecuteAsync_HandlerOfAnotherClientThrowsAfterSuspending_OnlyWaitForAsyncRethrowsIt()
    {
        await using var fixture = Seed();
        var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var other = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        other.InteractionCreate += async _ =>
        {
            await work.Task;
            throw new NotSupportedException("other");
        };
        await other.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(other, Ct);
        await using var bot = await SlashBotAsync(fixture);

        var result = await bot.ExecuteAsync(fixture.Slash("ping"), Ct);
        result.ShouldHaveSucceeded();
        work.SetResult();

        var thrown = await Assert.ThrowsAsync<NotSupportedException>(() =>
            fixture.Discord.Interactions.WaitForAsync(result.Interaction.InteractionId, _ => false, Ct).WaitAsync(Guard, Ct)
        );
        Assert.Equal("other", thrown.Message);
    }

    [Fact, Parity(Key), Parity("services:routing")]
    public async Task ExecuteAsync_NoServiceTakesTheInteraction_ThrowsInvalidOperationException()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "confirm");
        await using var bot = await SlashBotAsync(fixture);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(fixture.Discord.Interactions.Button("confirm", fixture.Alice, panel), Ct)
        );

        Assert.Contains($"No service of the harness receives a {nameof(ButtonInteraction)}", error.Message, StringComparison.Ordinal);
    }

    [Fact, Parity(Key), Parity("services:routing")]
    public async Task ExecuteAsync_RequestTheCoreRefuses_CallsNoService()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);

        await Assert.ThrowsAsync<InvalidOperationException>(() => bot.ExecuteAsync(fixture.Slash("mistyped"), Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            bot.ExecuteAsync(fixture.Slash("ping"), new CancellationToken(canceled: true))
        );

        Assert.Equal(0, fixture.Dispatched);
    }

    [Fact, Parity(Key), Parity("services:scoped-services")]
    public async Task ExecuteAsync_ProviderWithScopeFactory_RunsEachExecutionInANewScope()
    {
        await using var fixture = Seed();
        var services = new ScopingServiceProvider();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(services)
            .AddApplicationCommands(Slash<ProbeModule>())
            .ConnectGateway()
            .BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Slash("probe"), Ct);

        var scope = Assert.Single(services.Scopes);
        Assert.True(scope.IsDisposed);
        Assert.Equal($"probe {scope.Probe.Id}", result.Interaction.Response!.Content);
    }

    [Fact, Parity(Key)]
    public async Task ExecuteAsync_ModuleSuspends_WaitsForItAndReturnsItsLateResponse()
    {
        await using var fixture = Seed();
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddApplicationCommands(Slash<GatedSlashModule>())
            .ConnectGateway()
            .BuildAsync(Ct);

        var execution = bot.ExecuteAsync(fixture.Slash("wait"), Ct);
        await gate.Entered.WaitAsync(Ct);
        await fixture.Discord.Gateway.FlushAsync(Ct);
        Assert.False(execution.IsCompleted);
        gate.Release();

        (await execution).ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "waited");
    }

    [Fact, Parity(Key)]
    public async Task ExecuteAsync_CanceledWhileTheModuleIsSuspended_TheMessageNamesTheInteractionWhichStaysReadable()
    {
        await using var fixture = Seed();
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddApplicationCommands(Slash<GatedSlashModule>())
            .ConnectGateway()
            .BuildAsync(Ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var execution = bot.ExecuteAsync(fixture.Slash("wait"), cancellation.Token);
        await gate.Entered.WaitAsync(Ct);
        await fixture.Discord.Gateway.FlushAsync(Ct);
        await cancellation.CancelAsync();
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);

        var frame = Assert.Single(fixture.Discord.GatewayServer.Frames.Snapshot(), f => f.EventName == "INTERACTION_CREATE");
        var id = ulong.Parse(frame.ReadPayload()!.Value.GetProperty("d").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        Assert.Contains($"{id}", canceled.Message, StringComparison.Ordinal);
        Assert.Null(fixture.Discord.Interactions.GetResult(id).Callback);
        gate.Release();
        var completed = await fixture.Discord.Interactions.WaitForAsync(id, r => r.Callback is not null, Ct);
        Assert.Equal("waited", completed.Response!.Content);
    }

    [Fact, Parity(Key), Parity("rule:rejected-callbacks"), Parity("40060")]
    public async Task ExecuteAsync_AnotherReadyClientAnswersFirst_RethrowsThe40060AndTheRefusalIsReadable()
    {
        await using var fixture = Seed();
        ulong interactionId = 0;
        using var other = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        other.InteractionCreate += async interaction =>
        {
            interactionId = interaction.Id;
            await interaction.SendResponseAsync(InteractionCallback.Message("first"), cancellationToken: Ct);
        };
        await other.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(other, Ct);
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddApplicationCommands(Slash<GatedSlashModule>())
            .ConnectGateway()
            .BuildAsync(Ct);

        // The harness's module is held until the other client has answered: the order does not depend on the scheduling of the two read loops.
        var execution = bot.ExecuteAsync(fixture.Slash("wait"), Ct);
        await gate.Entered.WaitAsync(Ct);
        await fixture.Discord.Gateway.FlushAsync(Ct);
        gate.Release();
        var refused = await Assert.ThrowsAsync<RestException>(() => execution);

        Assert.Equal(40060, refused.Error!.Code);
        var result = fixture.Discord.Interactions.GetResult(interactionId);
        Assert.Equal("first", result.Response!.Content);
        Assert.Equal(40060, Assert.Single(result.RejectedCallbacks).ErrorCode);
    }

    [Fact, Parity(Key), Parity("shard-routing")]
    public async Task ExecuteAsync_InteractionOfTheShardOfAnotherClient_SaysThatTheHarnessDidNotReceiveIt()
    {
        await using var fixture = Seed(OddGuildId);
        ulong received = 0;
        using var other = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds, Shard = new Shard(1, 2) });
        other.InteractionCreate += interaction =>
        {
            received = interaction.Id;
            return default;
        };
        await other.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(other, Ct);
        await using var bot = await fixture
            .Discord.Services()
            .AddApplicationCommands(Slash<SlashModule>())
            .ConnectGateway(new() { Intents = GatewayIntents.Guilds, Shard = new Shard(0, 2) })
            .BuildAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.ExecuteAsync(fixture.Slash("ping"), Ct));

        Assert.NotEqual(0UL, received);
        Assert.Equal($"INTERACTION_CREATE for interaction {received} did not reach the harness's gateway client.", error.Message);
        Assert.Equal(1, fixture.Dispatched);
        Assert.Null(fixture.Discord.Interactions.GetResult(received).Callback); // no module of the harness ran
    }

    private static int IdentifiedIntents(FakeDiscord discord) =>
        Assert
            .Single(discord.GatewayServer.Frames.Snapshot(), f => f is { Opcode: 2, Direction: GatewayFrameDirection.FromClient })
            .ReadPayload()!
            .Value.GetProperty("d")
            .GetProperty("intents")
            .GetInt32();
}
