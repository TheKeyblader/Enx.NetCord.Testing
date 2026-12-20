using NetCord.Services;

namespace Enx.NetCord.Testing.Services;

/// <summary>Holds both outcomes of one interaction run by <see cref="FakeDiscordServices.ExecuteAsync"/>.</summary>
public sealed class ServiceExecutionResult
{
    internal ServiceExecutionResult(IExecutionResult execution, InteractionResult interaction)
    {
        Execution = execution;
        Interaction = interaction;
    }

    /// <summary>Gets the NetCord execution result; a failure implements <see cref="IFailResult"/>, never <see cref="IExceptionResult"/>.</summary>
    /// <remarks>
    /// A success is any result that is not an <see cref="IFailResult"/> (NetCord's success type is internal). Assert it with
    /// <see cref="ServiceExecutionResultAssertions.ShouldHaveSucceeded"/>, a failure with
    /// <see cref="ServiceExecutionResultAssertions.ShouldHaveFailed{TFailResult}(ServiceExecutionResult)"/>.
    /// </remarks>
    public IExecutionResult Execution { get; }

    /// <summary>Gets the snapshot of the interaction taken when the service returned.</summary>
    /// <remarks>What the bot sent until then: the initial response, the followups, the modal, the choices, the refused attempts.</remarks>
    public InteractionResult Interaction { get; }
}
