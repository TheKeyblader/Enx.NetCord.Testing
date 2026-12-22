using NetCord.Services;

namespace Enx.NetCord.Testing.Services;

/// <summary>Holds NetCord's verdict on the text command of one message, read by <see cref="FakeDiscordServices.WaitForCommandAsync"/>.</summary>
/// <remarks>What the bot answered is not here, since nothing ties a request to an execution: read it in <see cref="FakeDiscord.Recorded"/>.</remarks>
public sealed class TextCommandResult
{
    internal TextCommandResult(ulong messageId, IExecutionResult execution)
    {
        MessageId = messageId;
        Execution = execution;
    }

    /// <summary>Gets the ID of the message that held the command.</summary>
    public ulong MessageId { get; }

    /// <summary>Gets the NetCord execution result; a failure implements <see cref="IFailResult"/>, never <see cref="IExceptionResult"/>.</summary>
    /// <remarks>
    /// A success is any result that is not an <see cref="IFailResult"/> (NetCord's success type is internal). Assert it with
    /// <see cref="TextCommandResultAssertions.ShouldHaveSucceeded"/>, a failure with
    /// <see cref="TextCommandResultAssertions.ShouldHaveFailed{TFailResult}(TextCommandResult)"/>.
    /// </remarks>
    public IExecutionResult Execution { get; }
}
