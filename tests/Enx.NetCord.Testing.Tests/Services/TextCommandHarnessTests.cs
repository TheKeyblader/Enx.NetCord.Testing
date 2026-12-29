using Enx.NetCord.Testing.Services;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.Commands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// Text commands in the harness (M3-09; ADR 0008, amendment 08B): <c>AddCommands</c> runs NetCord's <see cref="CommandService{TContext}"/> for each
/// <c>MESSAGE_CREATE</c> of the harness's connected client, and <c>WaitForCommandAsync</c> reads the outcome of one message.
/// </summary>
public sealed class TextCommandHarnessTests
{
    private const string Key = "services:text-commands";
    private const string SendMessage = "POST /channels/{channel_id}/messages";
    private const string EmptyContent =
        " The content reached the harness empty: its gateway client did not request GatewayIntents.MessageContent (intents: ";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Disposing the fixture disposes its fake.
    private sealed record Fixture(FakeDiscord Discord, SeededGuild Guild, SeededTextChannel General, ulong Alice) : IAsyncDisposable
    {
        public ulong Say(string content) => General.Message(content, Alice);

        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static Fixture Seed(FakeDiscordOptions? options = null)
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test");
        return new Fixture(discord, guild, guild.TextChannel("general"), guild.Member("alice"));
    }

    private static CommandService<TContext> Service<TContext, TModule>()
        where TContext : ICommandContext
        where TModule : BaseCommandModule<TContext>
    {
        var service = new CommandService<TContext>();
        service.AddModule<TModule>();
        return service;
    }

    private static CommandService<CommandContext> Commands() => Service<CommandContext, TextModule>();

    private static Task<FakeDiscordServices> BotAsync(Fixture fixture) =>
        fixture.Discord.Services().AddCommands(Commands(), "!").BuildAsync(Ct);

    private static IEnumerable<string?> Answers(FakeDiscord discord) =>
        discord
            .Recorded.Requests.Where(r => $"{r.Method} {r.RouteTemplate}" == SendMessage)
            .Select(r => r.RequestBody!.Value.GetProperty("content").GetString());

    // --- Nominal ---

    [Fact, Parity(Key), Parity("MESSAGE_CREATE")]
    public async Task WaitForCommandAsync_MessageWithThePrefix_RunsTheModuleWhichAnswersInTheChannel()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);

        var message = fixture.Say("!ping");
        var result = await bot.WaitForCommandAsync(message, Ct);

        Assert.Equal(message, result.MessageId);
        Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
        fixture.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{fixture.General.Id}/messages");
        Assert.Equal(["Pong!"], Answers(fixture.Discord));
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_GuildMessage_TheContextReadsTheClientCache()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);

        (await bot.WaitForCommandAsync(fixture.Say("!where"), Ct)).ShouldHaveSucceeded();

        Assert.Equal(["Test, #general, cached: True, by alice"], Answers(fixture.Discord));
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_DMWithTheBot_RunsTheCommandWithoutGuild()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);

        var message = fixture.Discord.Seed.DMChannel(fixture.Alice).Message("!where", fixture.Alice);
        (await bot.WaitForCommandAsync(message, Ct)).ShouldHaveSucceeded();

        Assert.Equal([$"{GuildDescription.None}, 1 cached, by alice"], Answers(fixture.Discord));
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_TypedParameters_AreRead()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);

        (await bot.WaitForCommandAsync(fixture.Say("!add 40 2"), Ct)).ShouldHaveSucceeded();

        Assert.Equal(["42"], Answers(fixture.Discord));
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_SeveralMessages_EachHasItsOutcomeInAnyOrderAndAsOftenAsRead()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);

        var ping = fixture.Say("!ping");
        var unknown = fixture.Say("!nothing");

        (await bot.WaitForCommandAsync(unknown, Ct)).ShouldHaveFailed<NotFoundResult>();
        var first = await bot.WaitForCommandAsync(ping, Ct);
        var second = await bot.WaitForCommandAsync(ping, Ct);
        Assert.Same(first.Execution, second.Execution);
        Assert.Equal(["Pong!"], Answers(fixture.Discord));
    }

    // --- Failures and exceptions ---

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_FailuresNetCordReports_AreReturnedWithoutAnyAnswer()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);

        var unknown = await bot.WaitForCommandAsync(fixture.Say("!nothing"), Ct);
        var guarded = await bot.WaitForCommandAsync(fixture.Say("!guarded"), Ct);
        var unreadable = await bot.WaitForCommandAsync(fixture.Say("!add one 2"), Ct);
        var throwing = await bot.WaitForCommandAsync(fixture.Say("!parse x"), Ct);

        Assert.IsType<NotFoundResult>(unknown.Execution);
        Assert.Equal(RefusingTextPreconditionAttribute.Reason, Assert.IsType<PreconditionFailResult>(guarded.Execution).Message);
        Assert.IsAssignableFrom<IFailResult>(unreadable.Execution);
        Assert.Equal(
            ThrowingCommandTypeReader.Failure,
            Assert.IsType<CommandTypeReaderExceptionResult>(throwing.Execution).Exception.Message
        );
        Assert.Empty(Answers(fixture.Discord));
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_ModuleThrows_RethrowsTheOriginalExceptionEachTime()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);
        var message = fixture.Say("!boom");

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(message, Ct));
        var second = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(message, Ct));

        Assert.Same(first, second);
        Assert.Equal(TextModule.ModuleFailure, first.Message);
        Assert.Contains(nameof(TextModule.Boom), first.StackTrace, StringComparison.Ordinal);
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_PrefixFunctionOrContextFactoryThrows_RethrowsTheOriginalException()
    {
        await using var fixture = Seed();
        await using var prefix = await fixture.Discord.Services().AddCommands(Commands(), ThrowingPrefix).BuildAsync(Ct);
        await using var factory = await fixture
            .Discord.Services()
            .AddCommands(Service<TextBotContext, TextBotContextModule>(), "!", ThrowingFactory)
            .BuildAsync(Ct);
        var message = fixture.Say("!probe");

        var fromPrefix = await Assert.ThrowsAsync<FormatException>(() => prefix.WaitForCommandAsync(message, Ct));
        var fromPrefixAgain = await Assert.ThrowsAsync<FormatException>(() => prefix.WaitForCommandAsync(message, Ct));
        var fromFactory = await Assert.ThrowsAsync<FormatException>(() => factory.WaitForCommandAsync(message, Ct));
        var fromFactoryAgain = await Assert.ThrowsAsync<FormatException>(() => factory.WaitForCommandAsync(message, Ct));

        Assert.Same(fromPrefix, fromPrefixAgain);
        Assert.Equal("boom from the prefix", fromPrefix.Message);
        Assert.Contains(nameof(ThrowingPrefix), fromPrefix.StackTrace, StringComparison.Ordinal);
        Assert.Same(fromFactory, fromFactoryAgain);
        Assert.Equal("boom from the factory", fromFactory.Message);
        Assert.Contains(nameof(ThrowingFactory), fromFactory.StackTrace, StringComparison.Ordinal);

        static ValueTask<int> ThrowingPrefix(Message message, GatewayClient client, IServiceProvider? services) =>
            throw new FormatException("boom from the prefix");

        static TextBotContext ThrowingFactory(Message message, GatewayClient client, IServiceProvider? services) =>
            throw new FormatException("boom from the factory");
    }

    // --- Messages that are not commands ---

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_ContentWithoutThePrefix_SaysSo()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);
        var message = fixture.Say("ping");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(message, Ct));

        Assert.Equal($"Message {message} was not run as a command: its content does not start with the prefix '!'.", error.Message);
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_BotAuthor_IsIgnoredByAStringPrefixAndAnswersDoNotLoop()
    {
        await using var fixture = Seed();
        await using var bot = await BotAsync(fixture);

        (await bot.WaitForCommandAsync(fixture.Say("!loop"), Ct)).ShouldHaveSucceeded();

        Assert.Equal(["!loop"], Answers(fixture.Discord));
        var answer = ulong.Parse(
            fixture.Discord.Recorded.ShouldHaveRequestedOnce(SendMessage).ResponseBody!.Value.GetProperty("id").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture
        );
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(answer, Ct));
        Assert.Equal(
            $"Message {answer} was not run as a command: its author is a bot, and a string prefix ignores bots as NetCord.Hosting.Services does. "
                + "Use a prefix function to decide otherwise.",
            error.Message
        );
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_PrefixFunction_DecidesForEveryMessage()
    {
        await using var fixture = Seed();
        GatewayClient? received = null;
        await using var bot = await fixture
            .Discord.Services()
            .AddCommands(Commands(), (message, client, services) =>
            {
                received = client;
                Assert.Null(services); // no UseServices
                return new(message.Content.StartsWith("bot, ", StringComparison.Ordinal) ? 5 : -3);
            })
            .BuildAsync(Ct);
        var ignored = fixture.Say("!ping");

        (await bot.WaitForCommandAsync(fixture.Say("bot, ping"), Ct)).ShouldHaveSucceeded();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(ignored, Ct));

        Assert.Equal($"Message {ignored} was not run as a command: the prefix function returned -3.", error.Message);
        Assert.Equal(["Pong!"], Answers(fixture.Discord));
        Assert.NotNull(received);
        Assert.True(received.Cache.Guilds.ContainsKey(fixture.Guild.Id));
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_PrefixFunctionLongerThanTheContent_Throws()
    {
        await using var fixture = Seed();
        await using var bot = await fixture.Discord.Services().AddCommands(Commands(), (_, _, _) => new(9)).BuildAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(fixture.Say("!ping"), Ct));

        Assert.Equal("The prefix function returned 9 for a content of 5 characters.", error.Message);
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_MessageTheClientDidNotReceive_NamesTheIntentsAndTheConditions()
    {
        await using var fixture = Seed();
        var early = fixture.Say("!ping");
        await using var bot = await BotAsync(fixture);
        var elsewhere = fixture.Discord.Seed.Guild("Elsewhere", withBot: false);
        var foreign = elsewhere.TextChannel("lobby").Message("!ping", elsewhere.Member("bob"));

        foreach (var message in new[] { early, foreign, 123UL })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(message, Ct));
            Assert.Equal(NotReceived(message), error.Message);
        }

        Assert.Empty(Answers(fixture.Discord));
    }

    [Fact, Parity(Key), Parity("MESSAGE_CREATE")]
    public async Task WaitForCommandAsync_ChannelTheBotCannotSee_NamesTheCauseUntilTheBotSeesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var staff = guild.TextChannel("staff");
        staff.SetPermissionOverwrite(discord.ApplicationId, deny: Permissions.ViewChannel);
        var alice = guild.Member("alice");
        await using var bot = await discord.Services().AddCommands(Commands(), "!").BuildAsync(Ct);

        var hidden = staff.Message("!ping", alice);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(hidden, Ct));
        Assert.Equal(NotReceived(hidden), error.Message);
        Assert.Contains("in a channel the bot can see", error.Message, StringComparison.Ordinal);
        Assert.Empty(Answers(discord));

        staff.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ViewChannel);
        (await bot.WaitForCommandAsync(staff.Message("!ping", alice), Ct)).ShouldHaveSucceeded();
        Assert.Equal(["Pong!"], Answers(discord));
    }

    private static string NotReceived(ulong message) =>
        $"No MESSAGE_CREATE for message {message} reached the harness's gateway client (intents: "
        + $"{GatewayIntents.AllNonPrivileged | GatewayIntents.MessageContent}). The message must be created after BuildAsync, in a channel the bot "
        + "can see (ViewChannel) of a guild it is a member of (GuildMessages), or in a DM with the bot (DirectMessages).";

    // --- MESSAGE_CONTENT ---

    [Fact, Parity(Key), Parity("message-content")]
    public async Task WaitForCommandAsync_ConfigurationWithoutMessageContent_ExplainsTheEmptyContentOfAGuildMessage()
    {
        await using var fixture = Seed();
        await using var bot = await fixture.Discord.Services().ConnectGateway(new()).AddCommands(Commands(), "!").BuildAsync(Ct);
        await using var function = await fixture
            .Discord.Services()
            .ConnectGateway(new())
            .AddCommands(Commands(), (message, _, _) => new(message.Content.StartsWith('!') ? 1 : -1))
            .BuildAsync(Ct);
        var message = fixture.Say("!ping");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(message, Ct));
        var functionError = await Assert.ThrowsAsync<InvalidOperationException>(() => function.WaitForCommandAsync(message, Ct));

        var suffix = $"{EmptyContent}{GatewayIntents.AllNonPrivileged}). Pass a configuration that requests it to ConnectGateway.";
        Assert.Equal($"Message {message} was not run as a command: its content does not start with the prefix '!'.{suffix}", error.Message);
        Assert.Equal($"Message {message} was not run as a command: the prefix function returned -1.{suffix}", functionError.Message);
    }

    [Fact, Parity(Key), Parity("message-content")]
    public async Task WaitForCommandAsync_ConfigurationWithoutMessageContent_StillRunsDMsAndMentionsOfTheBot()
    {
        await using var fixture = Seed();
        var mention = $"<@{fixture.Discord.ApplicationId}> ";
        await using var bot = await fixture
            .Discord.Services()
            .ConnectGateway(new() { Intents = GatewayIntents.AllNonPrivileged })
            .AddCommands(Commands(), (message, _, _) =>
                new(
                    message.Content.StartsWith(mention, StringComparison.Ordinal) ? mention.Length
                    : message.Content.StartsWith('!') ? 1
                    : -1
                )
            )
            .BuildAsync(Ct);
        var dm = fixture.Discord.Seed.DMChannel(fixture.Alice);

        (await bot.WaitForCommandAsync(dm.Message("!add 1 2", fixture.Alice), Ct)).ShouldHaveSucceeded();
        (await bot.WaitForCommandAsync(fixture.Say($"{mention}add 3 4"), Ct)).ShouldHaveSucceeded();

        Assert.Equal(["3", "7"], Answers(fixture.Discord));
    }

    [Fact, Parity(Key), Parity("4014")]
    public async Task BuildAsync_MessageContentNotAllowed_FailsWithTheCloseCodeAndRegistersNothing()
    {
        await using var fixture = Seed(new() { PrivilegedIntents = GatewayIntents.GuildUsers });
        var slash = new ApplicationCommandService<SlashCommandContext>();
        slash.AddModule<SlashModule>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Discord.Services().AddApplicationCommands(slash).AddCommands(Commands(), "!").BuildAsync(Ct)
        );

        Assert.Contains("4014", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Discord.Recorded.Requests);
    }

    [Fact, Parity(Key)]
    public async Task BuildAsync_NoMessageIntent_ThrowsBeforeAnyConnectionAndTheBuilderCanBeCorrected()
    {
        await using var fixture = Seed();
        var builder = fixture.Discord.Services().AddCommands(Commands(), "!").ConnectGateway(new() { Intents = GatewayIntents.Guilds });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildAsync(Ct));

        Assert.Equal(
            "Text commands are run from MESSAGE_CREATE, but the gateway configuration requests neither GuildMessages nor DirectMessages (intents: Guilds).",
            error.Message
        );
        Assert.Empty(fixture.Discord.GatewayServer.Frames.Snapshot());
        await using var bot = await builder.ConnectGateway().BuildAsync(Ct);
        (await bot.WaitForCommandAsync(fixture.Say("!ping"), Ct)).ShouldHaveSucceeded();
    }

    // --- Suspended modules ---

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_ModuleSuspends_WaitsForItsEndAndItsLateRequests()
    {
        await using var fixture = Seed();
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddCommands(Service<CommandContext, GatedTextModule>(), "!")
            .BuildAsync(Ct);
        using var observer = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var observed = 0;
        observer.MessageCreate += _ =>
        {
            observed++;
            return default;
        };
        await observer.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(observer, Ct);
        var message = fixture.Say("!wait");

        var waiting = bot.WaitForCommandAsync(message, Ct);
        await gate.Entered.WaitAsync(Ct);
        await fixture.Discord.Gateway.FlushAsync(Ct); // idle, and the module still holds the command
        Assert.False(waiting.IsCompleted);
        Assert.Empty(Answers(fixture.Discord));
        gate.Release();

        (await waiting).ShouldHaveSucceeded();
        Assert.Equal(["waited"], Answers(fixture.Discord));
        Assert.Equal(2, observed); // the late answer too was delivered before the wait ended
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_SuspendedModuleThrows_RethrowsTheOriginalException()
    {
        await using var fixture = Seed();
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddCommands(Service<CommandContext, GatedTextModule>(), "!")
            .BuildAsync(Ct);

        var waiting = bot.WaitForCommandAsync(fixture.Say("!waitboom"), Ct);
        await gate.Entered.WaitAsync(Ct);
        gate.Release();

        Assert.Equal(TextModule.ModuleFailure, (await Assert.ThrowsAsync<InvalidOperationException>(() => waiting)).Message);
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_CanceledWhileTheModuleIsSuspended_AbandonsOnlyTheWait()
    {
        await using var fixture = Seed();
        var gate = new TestGate();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(new GateServiceProvider(gate))
            .AddCommands(Service<CommandContext, GatedTextModule>(), "!")
            .BuildAsync(Ct);
        var message = fixture.Say("!wait");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var waiting = bot.WaitForCommandAsync(message, cancellation.Token);
        await gate.Entered.WaitAsync(Ct);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        gate.Release();
        (await bot.WaitForCommandAsync(message, Ct)).ShouldHaveSucceeded();
        Assert.Equal(["waited"], Answers(fixture.Discord));
    }

    [Fact, Parity(Key), Parity("resume-replay"), Parity("MESSAGE_CREATE")]
    public async Task WaitForCommandAsync_MessageReplayedByAResume_RunsTheCommandOnce()
    {
        await using var fixture = Seed();
        GatewayClient? client = null; // the harness's own client, which only its callbacks receive
        var prefixed = new List<ulong>();
        await using var bot = await fixture
            .Discord.Services()
            .AddCommands(Commands(), (message, gateway, _) =>
            {
                client = gateway;
                prefixed.Add(message.Id);
                return new(message.Content.StartsWith('!') ? 1 : -1);
            })
            .BuildAsync(Ct);
        var hello = fixture.Say("hello");
        await fixture.Discord.Gateway.FlushAsync(Ct);
        Assert.NotNull(client);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        var command = fixture.Say("!ping");
        var first = await bot.WaitForCommandAsync(command, Ct);
        var replayed = new List<ulong>();
        client.MessageCreate += message =>
        {
            replayed.Add(message.Id);
            return default;
        };

        // The client lost its connection before it noted the command: it resumes from the sequence number that precedes it.
        await client.CloseAsync((System.Net.WebSockets.WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(client, Ct);
        var second = await bot.WaitForCommandAsync(command, Ct);

        Assert.Equal(2, replayed.Count); // the command and the bot's answer reached NetCord again
        Assert.Equal(command, replayed[0]);
        Assert.Equal([hello, command, replayed[1]], prefixed); // each message was handled once
        Assert.Same(first.Execution, second.Execution);
        Assert.Equal(["Pong!"], Answers(fixture.Discord));

        // The resumed session still feeds the harness.
        (await bot.WaitForCommandAsync(fixture.Say("!add 1 1"), Ct)).ShouldHaveSucceeded();
        Assert.Equal(["Pong!", "2"], Answers(fixture.Discord));
    }

    // Guard (PAR-SEAM-*): the harness enters the execution in the first instruction of its handler. If NetCord stopped calling its handlers before
    // it reads the next frame, the Gateway could be idle without that entry, and WaitForCommandAsync would say that no message arrived.
    [Fact, Parity(Key), Parity("MESSAGE_CREATE")]
    public async Task FlushAsync_GatewayIdle_NetCordHasCalledItsHandlersSynchronously()
    {
        await using var fixture = Seed();
        using var client = fixture.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var called = 0;
        client.MessageCreate += async _ =>
        {
            called++;
            await release.Task;
        };
        await client.StartAsync(cancellationToken: Ct);
        await fixture.Discord.Gateway.WaitForReadyAsync(client, Ct);

        for (var expected = 1; expected <= 20; expected++)
        {
            fixture.Say("hello");
            await fixture.Discord.Gateway.FlushAsync(Ct);
            Assert.True(
                expected == called,
                "NetCord no longer calls its handlers before reading the next frame: see PAR-SEAM-* in docs/roadmap.md."
            );
        }

        release.SetResult();
    }

    // --- Scope and context ---

    [Fact, Parity(Key), Parity("services:scoped-services")]
    public async Task WaitForCommandAsync_ProviderWithScopeFactory_RunsEachMessageInANewScopeDisposedBeforeReturning()
    {
        await using var fixture = Seed();
        var services = new ScopingServiceProvider();
        await using var bot = await fixture
            .Discord.Services()
            .UseServices(services)
            .AddCommands(Service<CommandContext, ProbeTextModule>(), "!")
            .BuildAsync(Ct);

        (await bot.WaitForCommandAsync(fixture.Say("!probe"), Ct)).ShouldHaveSucceeded();

        // One scope for the command, one for the bot's own answer, received too and ignored.
        Assert.Equal(2, services.Scopes.Count);
        Assert.All(services.Scopes, s => Assert.True(s.IsDisposed));
        Assert.Equal([$"probe {services.Scopes[0].Probe.Id}"], Answers(fixture.Discord));
    }

    [Theory, InlineData(true), InlineData(false)]
    [Parity(Key), Parity("services:custom-context")]
    public async Task WaitForCommandAsync_CustomContext_IsBuiltByTheFactoryWithTheScopeProvider(bool prefixFunction)
    {
        await using var fixture = Seed();
        var services = new ScopingServiceProvider();
        var prefixProviders = new List<IServiceProvider?>();
        var builder = fixture.Discord.Services().UseServices(services);
        var commands = Service<TextBotContext, TextBotContextModule>();
        await using var bot = await (
            prefixFunction
                ? builder.AddCommands(
                    commands,
                    (message, _, provider) =>
                    {
                        prefixProviders.Add(provider);
                        return new(message.Author.IsBot ? -1 : 1);
                    },
                    (message, client, provider) => new TextBotContext(message, client, provider)
                )
                : builder.AddCommands(commands, "!", (message, client, provider) => new TextBotContext(message, client, provider))
        ).BuildAsync(Ct);

        (await bot.WaitForCommandAsync(fixture.Say("!probe"), Ct)).ShouldHaveSucceeded();

        Assert.Equal([$"probe {services.Scopes[0].Probe.Id}"], Answers(fixture.Discord));
        Assert.Equal(prefixFunction ? services.Scopes.Select(s => s.ServiceProvider) : [], prefixProviders);
    }

    // --- Builder ---

    [Fact, Parity(Key), Parity("services:custom-context")]
    public async Task AddCommands_ContextNetCordDoesNotProvide_ThrowsNotSupportedExceptionNamingTheFactoryOverloads()
    {
        await using var discord = FakeDiscord.Create();

        var error = Assert.Throws<NotSupportedException>(() => discord.Services().AddCommands(new CommandService<TextBotContext>(), "!"));
        Assert.Throws<NotSupportedException>(() =>
            discord.Services().AddCommands(new CommandService<TextBotContext>(), (_, _, _) => new(1))
        );

        Assert.Contains("AddCommands(service, prefix, createContext)", error.Message, StringComparison.Ordinal);
        Assert.Contains("AddCommands(service, getPrefixLength, createContext)", error.Message, StringComparison.Ordinal);
    }

    [Fact, Parity(Key)]
    public async Task AddCommands_SecondService_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var builder = discord.Services().AddCommands(Commands(), "!");

        var error = Assert.Throws<InvalidOperationException>(() => builder.AddCommands(Commands(), "?"));

        Assert.Equal(
            "The harness already has a text command service (CommandService<CommandContext>); a harness runs one. Create another harness for another service.",
            error.Message
        );
    }

    [Fact, Parity(Key)]
    public async Task AddCommands_InvalidArguments_Throw()
    {
        await using var discord = FakeDiscord.Create();
        var builder = discord.Services();
        Func<Message, GatewayClient, IServiceProvider?, ValueTask<int>> prefix = (_, _, _) => new(1);
        Func<Message, GatewayClient, IServiceProvider?, TextBotContext> create = (m, c, s) => new TextBotContext(m, c, s);
        var custom = new CommandService<TextBotContext>();

        Assert.Throws<ArgumentNullException>("service", () => builder.AddCommands<CommandContext>(null!, "!"));
        Assert.Throws<ArgumentNullException>("prefix", () => builder.AddCommands(Commands(), (string)null!));
        Assert.Throws<ArgumentException>("prefix", () => builder.AddCommands(Commands(), ""));
        Assert.Throws<ArgumentNullException>("service", () => builder.AddCommands<CommandContext>(null!, prefix));
        Assert.Throws<ArgumentNullException>("getPrefixLength", () =>
            builder.AddCommands(Commands(), (Func<Message, GatewayClient, IServiceProvider?, ValueTask<int>>)null!)
        );
        Assert.Throws<ArgumentNullException>("service", () => builder.AddCommands(null!, "!", create));
        Assert.Throws<ArgumentException>("prefix", () => builder.AddCommands(custom, "", create));
        Assert.Throws<ArgumentNullException>("createContext", () => builder.AddCommands(custom, "!", null!));
        Assert.Throws<ArgumentNullException>("service", () => builder.AddCommands(null!, prefix, create));
        Assert.Throws<ArgumentNullException>("createContext", () => builder.AddCommands(custom, prefix, null!));

        // Nothing was added by the refused calls.
        await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildAsync(Ct));
    }

    [Fact, Parity(Key), Parity("services:routing")]
    public async Task AddCommands_WithAnHttpService_ThrowsInvalidOperationExceptionInBothOrders()
    {
        await using var discord = FakeDiscord.Create();

        var after = Assert.Throws<InvalidOperationException>(() =>
            discord.Services().AddApplicationCommands(new ApplicationCommandService<HttpSlashCommandContext>()).AddCommands(Commands(), "!")
        );
        var before = Assert.Throws<InvalidOperationException>(() =>
            discord.Services().AddCommands(Commands(), "!").AddApplicationCommands(new ApplicationCommandService<HttpSlashCommandContext>())
        );

        Assert.All([after, before], e => Assert.Contains("one harness per transport", e.Message, StringComparison.Ordinal));
        Assert.Contains("CommandService<CommandContext> runs as a Gateway bot", after.Message, StringComparison.Ordinal);
    }

    [Fact, Parity(Key), Parity("services:register-commands")]
    public async Task BuildAsync_TextCommandsOnly_SendsNoRequest()
    {
        await using var fixture = Seed();

        await using var bot = await BotAsync(fixture);

        Assert.Empty(fixture.Discord.Recorded.Requests);
    }

    [Fact, Parity(Key)]
    public async Task WaitForCommandAsync_NoTextCommandService_ThrowsInvalidOperationException()
    {
        await using var fixture = Seed();
        var slash = new ApplicationCommandService<SlashCommandContext>();
        slash.AddModule<SlashModule>();
        await using var bot = await fixture.Discord.Services().AddApplicationCommands(slash).ConnectGateway().BuildAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(fixture.Say("!ping"), Ct));

        Assert.Equal("The harness has no text command service; add one with AddCommands.", error.Message);
    }

    [Theory, InlineData(true), InlineData(false)]
    [Parity(Key)]
    public async Task AddCommands_BeforeOrAfterConnectGateway_KeepsTheGivenConfiguration(bool commandsFirst)
    {
        await using var fixture = Seed();
        const GatewayIntents intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent;
        var configuration = new GatewayClientConfiguration { Intents = intents };
        var builder = fixture.Discord.Services();

        await using var bot = await (
            commandsFirst
                ? builder.AddCommands(Commands(), "!").ConnectGateway(configuration)
                : builder.ConnectGateway(configuration).AddCommands(Commands(), "!")
        ).BuildAsync(Ct);

        var identify = Assert.Single(fixture.Discord.GatewayServer.Frames.Snapshot(), f =>
            f is { Opcode: 2, Direction: GatewayFrameDirection.FromClient }
        );
        Assert.Equal((int)intents, identify.ReadPayload()!.Value.GetProperty("d").GetProperty("intents").GetInt32());
        (await bot.WaitForCommandAsync(fixture.Say("!ping"), Ct)).ShouldHaveSucceeded();
    }

    // --- Lifetime ---

    [Fact, Parity(Key), Parity("services:lifecycle")]
    public async Task DisposeAsync_ThenWaitForCommandAsync_ThrowsObjectDisposedExceptionAndRunsNothingMore()
    {
        await using var fixture = Seed();
        var bot = await BotAsync(fixture);
        var message = fixture.Say("!ping");
        (await bot.WaitForCommandAsync(message, Ct)).ShouldHaveSucceeded();

        await bot.DisposeAsync();
        await bot.DisposeAsync();
        fixture.Say("!ping");
        await fixture.Discord.Gateway.FlushAsync(Ct);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => bot.WaitForCommandAsync(message, Ct));
        Assert.Equal(["Pong!"], Answers(fixture.Discord));
    }
}
