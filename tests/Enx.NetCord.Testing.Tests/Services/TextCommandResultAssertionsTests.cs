using Enx.NetCord.Testing.Services;
using NetCord.Services;
using NetCord.Services.Commands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// The assertions on <see cref="TextCommandResult"/> (M3-09; ADR 0008, amendment 08B): the rules of
/// <see cref="ServiceExecutionResultAssertionsTests"/>, on a text command. Every result comes from the real harness.
/// </summary>
public sealed class TextCommandResultAssertionsTests
{
    private const string Key = "services:text-commands";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Name<T>() => typeof(T).ToString();

    // The results outlive the harness and the fake: the assertions read nothing else.
    private static async Task<TextCommandResult> RunAsync(string content)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var service = new CommandService<CommandContext>();
        service.AddModule<TextModule>();
        await using var bot = await discord.Services().AddCommands(service, "!").BuildAsync(Ct);
        return await bot.WaitForCommandAsync(general.Message(content, guild.Member("alice")), Ct);
    }

    [Theory, InlineData("!ping"), InlineData("!silent")]
    [Parity(Key)]
    public async Task ShouldHaveSucceeded_CommandSucceeded_Passes(string content)
    {
        var result = await RunAsync(content);

        result.ShouldHaveSucceeded();
    }

    [Fact, Parity(Key)]
    public async Task ShouldHaveFailed_CommandSucceeded_FailsCitingSuccess()
    {
        var result = await RunAsync("!ping");

        var any = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed());
        var typed = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed<NotFoundResult>());

        Assert.Equal(
            $"Expected the command of message {result.MessageId} to have failed, but it succeeded.\n\nExecution: success",
            any.Message
        );
        Assert.Equal(
            $"Expected the command of message {result.MessageId} to have failed with {Name<NotFoundResult>()}, but it succeeded.\n\nExecution: success",
            typed.Message
        );
        Assert.Null(any.InnerException);
    }

    [Fact, Parity(Key)]
    public async Task ShouldHaveFailed_PreconditionRefuses_ReturnsTheFailureInstance()
    {
        var result = await RunAsync("!guarded");

        Assert.Same(result.Execution, result.ShouldHaveFailed());
        Assert.Same(result.Execution, result.ShouldHaveFailed<PreconditionFailResult>());
        Assert.Same(result.Execution, result.ShouldHaveFailed<IFailResult>());
        Assert.Equal(RefusingTextPreconditionAttribute.Reason, result.ShouldHaveFailed().Message);
    }

    [Fact, Parity(Key)]
    public async Task ShouldHaveFailed_UnknownCommand_ReturnsNotFound()
    {
        var result = await RunAsync("!nothing");

        Assert.Same(result.Execution, result.ShouldHaveFailed<NotFoundResult>());
    }

    [Fact, Parity(Key)]
    public async Task ShouldHaveFailed_AnotherFailureType_FailsCitingBothTypes()
    {
        var result = await RunAsync("!guarded");

        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed<NotFoundResult>());

        Assert.Equal(
            $"Expected the command of message {result.MessageId} to have failed with {Name<NotFoundResult>()}, but it failed with {Name<PreconditionFailResult>()}.\n"
                + $"\nExecution: {Name<PreconditionFailResult>()}\n  Message: {RefusingTextPreconditionAttribute.Reason}",
            failure.Message
        );
        Assert.Null(failure.InnerException);
    }

    [Fact, Parity(Key)]
    public async Task ShouldHaveSucceeded_TypeReaderThrows_CarriesTheExceptionOfTheTypeReader()
    {
        var result = await RunAsync("!parse x");
        var carried = Assert.IsType<CommandTypeReaderExceptionResult>(result.Execution).Exception;

        var succeeded = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSucceeded());
        var otherType = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed<NotFoundResult>());

        Assert.Same(carried, succeeded.InnerException);
        Assert.Same(carried, otherType.InnerException);
        Assert.Equal(
            $"Expected the command of message {result.MessageId} to have succeeded, but it failed with {Name<CommandTypeReaderExceptionResult>()}.\n"
                + $"\nExecution: {Name<CommandTypeReaderExceptionResult>()}\n  Message: {ThrowingCommandTypeReader.Failure}"
                + $"\n  Exception: System.FormatException: {ThrowingCommandTypeReader.Failure}",
            succeeded.Message
        );
        Assert.Same(result.Execution, result.ShouldHaveFailed<CommandTypeReaderFailResult>());
    }

    [Theory, InlineData("!ping"), InlineData("!guarded")]
    [Parity(Key)]
    public async Task ShouldHaveFailed_ExceptionResultType_FailsWithTheNote(string content)
    {
        var result = await RunAsync(content);

        var failure = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFailed<ExecutionExceptionResult>());

        Assert.EndsWith(
            "\n\nThe harness rethrows the exception of an IExceptionResult from WaitForCommandAsync, so Execution never holds one: assert that exception with the test library.",
            failure.Message
        );
    }

    [Fact, Parity(Key)]
    public async Task ShouldHaveSucceeded_LongOrEmptyFailureMessage_IsShortenedOrWrittenAsEmpty()
    {
        var verbose = await RunAsync("!verbose");
        var mute = await RunAsync("!mute");

        var longFailure = Assert.Throws<FakeDiscordAssertionException>(() => verbose.ShouldHaveSucceeded());
        var emptyFailure = Assert.Throws<FakeDiscordAssertionException>(() => mute.ShouldHaveSucceeded());

        Assert.EndsWith($"\n  Message: {AssertionModule.LongReason.Replace('\n', ' ')[..200]}…", longFailure.Message);
        Assert.EndsWith("\n  Message: (empty)", emptyFailure.Message);
    }

    [Fact, Parity(Key)]
    public void Assertions_NullResult_ThrowArgumentNullException()
    {
        TextCommandResult result = null!;

        Assert.Throws<ArgumentNullException>("result", () => result.ShouldHaveSucceeded());
        Assert.Throws<ArgumentNullException>("result", () => result.ShouldHaveFailed());
        Assert.Throws<ArgumentNullException>("result", () => result.ShouldHaveFailed<NotFoundResult>());
    }
}
