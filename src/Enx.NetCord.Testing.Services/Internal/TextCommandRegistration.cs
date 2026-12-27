using System.Globalization;
using System.Runtime.ExceptionServices;
using NetCord.Gateway;
using NetCord.Services;
using NetCord.Services.Commands;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>Finds the length of the command prefix of a message; negative when the message is not a command.</summary>
/// <param name="message">The received message.</param>
/// <param name="client">The harness's gateway client.</param>
/// <param name="services">The provider of the execution's scope, or <see langword="null"/>.</param>
/// <returns>The length of the prefix, or the reason why the message is not a command.</returns>
internal delegate ValueTask<(int Length, ExecutionOutcome.Ignored? Ignored)> TextCommandPrefix(
    Message message,
    GatewayClient client,
    IServiceProvider? services
);

/// <summary>The one text command service of a harness: its prefix, its context and its execution (ADR 0008, amendment 08B).</summary>
internal sealed class TextCommandRegistration
{
    private readonly TextCommandPrefix _prefix;
    private readonly Func<Message, GatewayClient, IServiceProvider?, ReadOnlyMemory<char>, ValueTask<IExecutionResult>> _execute;

    private TextCommandRegistration(
        string description,
        TextCommandPrefix prefix,
        Func<Message, GatewayClient, IServiceProvider?, ReadOnlyMemory<char>, ValueTask<IExecutionResult>> execute
    )
    {
        Description = description;
        _prefix = prefix;
        _execute = execute;
    }

    /// <summary>Gets a readable name of the service, for the messages of the harness.</summary>
    public string Description { get; }

    /// <summary>Names a text command service.</summary>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <returns>The name.</returns>
    public static string Describe<TContext>() => $"CommandService<{typeof(TContext).Name}>";

    /// <summary>Registers a text command service.</summary>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service.</param>
    /// <param name="prefix">The prefix, from <see cref="PrefixOf(string)"/> or <see cref="PrefixOf(Func{Message, GatewayClient, IServiceProvider?, ValueTask{int}})"/>.</param>
    /// <param name="createContext">Builds the context.</param>
    /// <returns>The registration.</returns>
    public static TextCommandRegistration For<TContext>(
        CommandService<TContext> service,
        TextCommandPrefix prefix,
        Func<Message, GatewayClient, IServiceProvider?, TContext> createContext
    )
        where TContext : ICommandContext =>
        new(Describe<TContext>(), prefix, (message, client, services, command) =>
            service.ExecuteAsync(command, createContext(message, client, services), services)
        );

    /// <summary>Gets the constructor of the context NetCord provides, recognized by its exact type, without reflection.</summary>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <returns>The constructor, or <see langword="null"/> when <typeparamref name="TContext"/> is not <see cref="CommandContext"/>.</returns>
    public static Func<Message, GatewayClient, IServiceProvider?, TContext>? KnownContext<TContext>()
        where TContext : ICommandContext =>
        typeof(TContext) == typeof(CommandContext)
            ? static (message, client, _) => (TContext)(object)new CommandContext(message, client)
            : null;

    /// <summary>The string prefix of NetCord.Hosting.Services: a bot's message is never a command. Compared by ordinal, not by the current culture.</summary>
    /// <param name="prefix">The prefix, not empty.</param>
    /// <returns>The prefix.</returns>
    public static TextCommandPrefix PrefixOf(string prefix) =>
        (message, _, _) =>
        {
            if (message.Author.IsBot)
            {
                return new(
                    (
                        -1,
                        new ExecutionOutcome.Ignored(
                            "its author is a bot, and a string prefix ignores bots as NetCord.Hosting.Services does. Use a prefix function to decide otherwise.",
                            ContentMissing: false
                        )
                    )
                );
            }

            return message.Content.StartsWith(prefix, StringComparison.Ordinal)
                ? new((prefix.Length, null))
                : new(
                    (
                        -1,
                        new ExecutionOutcome.Ignored(
                            $"its content does not start with the prefix '{prefix}'.",
                            ContentMissing: message.Content.Length == 0
                        )
                    )
                );
        };

    /// <summary>The bot's prefix function, the <c>GetPrefixLengthAsync</c> of NetCord.Hosting.Services.</summary>
    /// <param name="getPrefixLength">The function.</param>
    /// <returns>The prefix.</returns>
    public static TextCommandPrefix PrefixOf(Func<Message, GatewayClient, IServiceProvider?, ValueTask<int>> getPrefixLength) =>
        async (message, client, services) =>
        {
            var length = await getPrefixLength(message, client, services).ConfigureAwait(false);
            if (length < 0)
            {
                return (
                    length,
                    new ExecutionOutcome.Ignored(
                        string.Create(CultureInfo.InvariantCulture, $"the prefix function returned {length}."),
                        ContentMissing: message.Content.Length == 0
                    )
                );
            }

            return length <= message.Content.Length
                ? (length, null)
                : throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The prefix function returned {length} for a content of {message.Content.Length} characters."
                    )
                );
        };

    /// <summary>Runs a received message: the prefix, then the context and the service if it is a command.</summary>
    /// <param name="message">The received message.</param>
    /// <param name="client">The harness's gateway client.</param>
    /// <param name="services">The provider of the execution's scope, or <see langword="null"/>.</param>
    /// <returns>The outcome; an exception of the prefix function or of the context factory is thrown.</returns>
    public async ValueTask<ExecutionOutcome> RunAsync(Message message, GatewayClient client, IServiceProvider? services)
    {
        var (length, ignored) = await _prefix(message, client, services).ConfigureAwait(false);
        if (ignored is not null)
        {
            return ignored;
        }

        var result = await _execute(message, client, services, message.Content.AsMemory(length)).ConfigureAwait(false);
        return result is IExceptionResult failure
            ? new ExecutionOutcome.Threw(ExceptionDispatchInfo.Capture(failure.Exception))
            : new ExecutionOutcome.Completed(result);
    }
}
