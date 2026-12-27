using Enx.NetCord.Testing.Services;
using Enx.NetCord.Testing.Tests.Interactions;
using NetCord;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// The assertions on <see cref="ServiceExecutionResult"/> (M2-14E, ADR 0012, amendment 12C): <c>ShouldHaveSucceeded</c> returns the interaction,
/// <c>ShouldHaveFailed</c> returns the failure, typed; a failed assertion is a <see cref="FakeDiscordAssertionException"/> carrying the exception of a
/// type reader. Every result comes from the real harness.
/// </summary>
public sealed class ServiceExecutionResultAssertionsTests
{
    private const string Key = "services:execution-result";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Disposing the fixture disposes its fake.
    private sealed record Fixture(FakeDiscord Discord, ulong Guild, ulong General, ulong Alice) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static Fixture Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        return new Fixture(discord, guild.Id, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    private static ApplicationCommandService<SlashCommandContext> Slash()
    {
        var service = new ApplicationCommandService<SlashCommandContext>();
        service.AddModule<SlashModule>();
        service.AddModule<AssertionModule>();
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
        fixture.Discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

    private static Task<ServiceExecutionResult> RunAsync(FakeDiscordServices bot, Fixture fixture, string command) =>
        bot.ExecuteAsync(fixture.Discord.Interactions.SlashCommand(command, fixture.Alice, fixture.General), Ct);

    private static Task<ulong> ButtonsAsync(Fixture fixture, params string[] customIds) =>
        ComponentInteractionTests.PanelAsync(
            fixture.Discord,
            fixture.Alice,
            fixture.General,
            new ActionRowProperties([.. customIds.Select(id => new ButtonProperties(id, id, ButtonStyle.Primary))])
        );

    private static string Name<T>() => typeof(T).ToString();

    // --- Success ---

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_ModuleResponds_ReturnsTheInteractionToChainItsAssertions()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "ping");

        var interaction = result.ShouldHaveSucceeded();

        Assert.Same(result.Interaction, interaction);
        interaction.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
        Assert.Equal("Pong!", result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage().Content);
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_ModuleDoesNotRespond_Succeeds()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "silent");

        var interaction = result.ShouldHaveSucceeded();

        Assert.Null(interaction.Callback);
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_HttpTransport_Succeeds()
    {
        await using var fixture = Seed();
        var commands = new ApplicationCommandService<HttpSlashCommandContext>();
        commands.AddModule<HttpSlashModule>();
        await using var bot = await fixture.Discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);
        var result = await RunAsync(bot, fixture, "ping");

        var interaction = result.ShouldHaveSucceeded();

        Assert.Equal(InteractionCallbackEntry.Inline, interaction.ShouldHaveResponded(InteractionCallbackType.Message).Entry);
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_ButtonThenModal_EachSucceeds()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ButtonsAsync(fixture, "feedback");
        await using var bot = await discord
            .Services()
            .AddComponentInteractions(Components<ButtonInteractionContext, ButtonModule>())
            .AddComponentInteractions(Components<ModalInteractionContext, ModalModule>())
            .BuildAsync(Ct);

        var opened = (await bot.ExecuteAsync(discord.Interactions.Button("feedback", fixture.Alice, panel), Ct)).ShouldHaveSucceeded();
        var submitted = await bot.ExecuteAsync(discord.Interactions.ModalSubmit(opened).WithText("comment", "great bot"), Ct);

        opened.ShouldHaveShownModal("feedback");
        submitted.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "thanks alice: great bot");
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_ModuleSwallowsRefusedCallbacks_SucceedsAndAFailedAssertionCountsThem()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await bot.ExecuteAsync(
            fixture.Discord.Interactions.SlashCommand("retry", fixture.Alice, fixture.General).WithInteger("again", 2),
            Ct
        );

        var interaction = result.ShouldHaveSucceeded();
        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed());

        Assert.Equal(2, interaction.RejectedCallbacks.Count);
        Assert.Contains("\nInteraction: initial response Message (4), 2 rejected callbacks", failure.Message);
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveFailed_ExecutionSucceeded_FailsCitingSuccessAndTheInitialResponse()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "ping");

        var any = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed());
        var typed = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed<NotFoundResult>());

        Assert.StartsWith(
            $"Expected the execution of interaction {result.Interaction.InteractionId} to have failed, but it succeeded.\n",
            any.Message
        );
        Assert.StartsWith(
            $"Expected the execution of interaction {result.Interaction.InteractionId} to have failed with {Name<NotFoundResult>()}, but it succeeded.\n",
            typed.Message
        );
        foreach (var failure in new[] { any, typed })
        {
            Assert.Contains("\n\nExecution: success\nInteraction: initial response Message (4)", failure.Message);
            Assert.DoesNotContain("Message:", failure.Message);
            Assert.Null(failure.InnerException);
        }
    }

    // --- Failure ---

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveFailed_PreconditionRefuses_ReturnsTheFailureInstance()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "guarded");

        var failure = result.ShouldHaveFailed();
        var typed = result.ShouldHaveFailed<PreconditionFailResult>();

        Assert.Same(result.Execution, failure);
        Assert.Same(result.Execution, typed);
        Assert.Equal(RefusingPreconditionAttribute.Reason, failure.Message);
        result.Interaction.ShouldNotHaveResponded();
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveFailed_CommandTheServiceDoesNotKnow_ReturnsNotFound()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        using var rest = fixture.Discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(
            fixture.Discord.ApplicationId,
            fixture.Guild,
            new SlashCommandProperties("unknown", "Unknown"),
            cancellationToken: Ct
        );
        var result = await RunAsync(bot, fixture, "unknown");

        Assert.Same(result.Execution, result.ShouldHaveFailed<NotFoundResult>());
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveFailed_CustomIdTheServiceDoesNotKnow_ReturnsNotFound()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "mystery");
        await using var bot = await fixture
            .Discord.Services()
            .AddComponentInteractions(Components<ButtonInteractionContext, ButtonModule>())
            .BuildAsync(Ct);
        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("mystery", fixture.Alice, panel), Ct);

        Assert.Same(result.Execution, result.ShouldHaveFailed<NotFoundResult>());
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveFailed_BaseTypeOrInterfaceOfTheFailure_Matches()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await bot.ExecuteAsync(
            fixture.Discord.Interactions.SlashCommand("parse", fixture.Alice, fixture.General).WithString("value", "x"),
            Ct
        );

        var baseType = result.ShouldHaveFailed<SlashCommandTypeReaderFailResult>();
        var exact = result.ShouldHaveFailed<SlashCommandTypeReaderExceptionResult>();
        var anyFailure = result.ShouldHaveFailed<IFailResult>();

        Assert.Same(result.Execution, baseType);
        Assert.Same(result.Execution, exact);
        Assert.Same(result.Execution, anyFailure);
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveFailed_AnotherFailureType_FailsCitingBothTypes()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "guarded");

        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed<NotFoundResult>());

        Assert.StartsWith(
            $"Expected the execution of interaction {result.Interaction.InteractionId} to have failed with {Name<NotFoundResult>()}, but it failed with {Name<PreconditionFailResult>()}.\n",
            failure.Message
        );
        Assert.Contains(
            $"\n\nExecution: {Name<PreconditionFailResult>()}\n  Message: {RefusingPreconditionAttribute.Reason}\nInteraction: no initial response",
            failure.Message
        );
        Assert.Null(failure.InnerException);
    }

    // --- ShouldHaveSucceeded on a failure ---

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_PreconditionRefuses_FailsCitingTheFailureWithoutInnerException()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "guarded");

        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSucceeded());

        Assert.Equal(
            $"Expected the execution of interaction {result.Interaction.InteractionId} to have succeeded, but it failed with {Name<PreconditionFailResult>()}.\n"
                + $"\nExecution: {Name<PreconditionFailResult>()}\n  Message: {RefusingPreconditionAttribute.Reason}\nInteraction: no initial response",
            failure.Message
        );
        Assert.Null(failure.InnerException);
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_SlashTypeReaderThrows_CarriesTheExceptionOfTheTypeReader()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await bot.ExecuteAsync(
            fixture.Discord.Interactions.SlashCommand("parse", fixture.Alice, fixture.General).WithString("value", "x"),
            Ct
        );
        var carried = Assert.IsType<SlashCommandTypeReaderExceptionResult>(result.Execution).Exception;

        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSucceeded());

        Assert.Same(carried, failure.InnerException);
        Assert.Contains(
            $"\nExecution: {Name<SlashCommandTypeReaderExceptionResult>()}\n  Message: {ThrowingTypeReader.Failure}\n  Exception: System.FormatException: {ThrowingTypeReader.Failure}\nInteraction: no initial response",
            failure.Message
        );
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_ComponentTypeReaderThrows_CarriesTheExceptionOfTheTypeReader()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "tally:x");
        await using var bot = await fixture
            .Discord.Services()
            .AddComponentInteractions(Components<ButtonInteractionContext, TallyButtonModule>())
            .BuildAsync(Ct);
        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("tally:x", fixture.Alice, panel), Ct);
        var carried = Assert.IsType<ComponentInteractionTypeReaderExceptionResult>(result.Execution).Exception;

        var succeeded = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSucceeded());
        var otherType = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed<NotFoundResult>());

        Assert.Same(carried, succeeded.InnerException);
        Assert.Same(carried, otherType.InnerException);
        Assert.Contains($"\n  Exception: System.FormatException: {ThrowingComponentTypeReader.Failure}\n", succeeded.Message);
        Assert.Same(result.Execution, result.ShouldHaveFailed<ComponentInteractionTypeReaderFailResult>());
    }

    // --- IExceptionResult ---

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveFailed_ExceptionResultType_FailsWithTheNoteOnASuccessAndOnAFailure()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var succeeded = await RunAsync(bot, fixture, "ping");
        var refused = await RunAsync(bot, fixture, "guarded");

        var onSuccess = Assert.Throws<FakeDiscordAssertionException>(() => succeeded.ShouldHaveFailed<ExecutionExceptionResult>());
        var onFailure = Assert.Throws<FakeDiscordAssertionException>(() => refused.ShouldHaveFailed<IExceptionResult>());

        Assert.Contains($"to have failed with {Name<ExecutionExceptionResult>()}, but it succeeded.", onSuccess.Message);
        Assert.Contains(
            $"to have failed with {Name<IExceptionResult>()}, but it failed with {Name<PreconditionFailResult>()}.",
            onFailure.Message
        );
        foreach (var failure in new[] { onSuccess, onFailure })
        {
            Assert.EndsWith(
                "\n\nThe harness rethrows the exception of an IExceptionResult from ExecuteAsync, so Execution never holds one: assert that exception with the test library.",
                failure.Message
            );
        }
    }

    // --- Common ---

    [Fact]
    [Parity(Key)]
    public void Assertions_NullResult_ThrowArgumentNullException()
    {
        ServiceExecutionResult result = null!;

        Assert.Throws<ArgumentNullException>("result", () => result.ShouldHaveSucceeded());
        Assert.Throws<ArgumentNullException>("result", () => result.ShouldHaveFailed());
        Assert.Throws<ArgumentNullException>("result", () => result.ShouldHaveFailed<NotFoundResult>());
    }

    [Fact]
    [Parity(Key)]
    public async Task Assertions_AfterTheHarnessAndTheFakeAreDisposed_StillHold()
    {
        ServiceExecutionResult succeeded;
        ServiceExecutionResult refused;
        await using (var fixture = Seed())
        {
            await using var bot = await SlashBotAsync(fixture);
            succeeded = await RunAsync(bot, fixture, "ping");
            refused = await RunAsync(bot, fixture, "guarded");
        }

        Assert.Same(succeeded.Interaction, succeeded.ShouldHaveSucceeded());
        Assert.Same(refused.Execution, refused.ShouldHaveFailed<PreconditionFailResult>());
        Assert.IsAssignableFrom<IAssertionException>(Assert.Throws<FakeDiscordAssertionException>(() => refused.ShouldHaveSucceeded()));
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_LongFailureMessage_IsShortenedOnOneLine()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "verbose");

        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSucceeded());

        var shortened = AssertionModule.LongReason.Replace('\n', ' ')[..200] + "…";
        Assert.Contains($"\n  Message: {shortened}\nInteraction: ", failure.Message);
    }

    [Fact]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_EmptyFailureMessage_IsWrittenAsEmpty()
    {
        await using var fixture = Seed();
        await using var bot = await SlashBotAsync(fixture);
        var result = await RunAsync(bot, fixture, "mute");

        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSucceeded());

        Assert.Contains("\n  Message: (empty)\n", failure.Message);
    }
}
