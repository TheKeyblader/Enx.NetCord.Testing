using System.Globalization;
using System.Text;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.Commands;
using NetCord.Services.ComponentInteractions;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>
/// Builds the failure message of the assertions on a <see cref="ServiceExecutionResult"/> (ADR 0012, amendment 12C) or on a
/// <see cref="TextCommandResult"/> (ADR 0008, amendment 08B).
/// </summary>
/// <remarks>The text is not a compatibility contract: it is written for the person reading a failing test.</remarks>
internal static class ServiceExecutionAssertionMessage
{
    internal const int MaxTextLength = 200;

    /// <summary>Finds the exception a fail result carries without being an <see cref="IExceptionResult"/>: the one of a type reader.</summary>
    /// <param name="execution">The execution result.</param>
    /// <returns>The carried exception, or <see langword="null"/>.</returns>
    internal static Exception? CarriedException(IExecutionResult execution) =>
        execution switch
        {
            SlashCommandTypeReaderExceptionResult slash => slash.Exception,
            ComponentInteractionTypeReaderExceptionResult component => component.Exception,
            CommandTypeReaderExceptionResult text => text.Exception,
            _ => null,
        };

    /// <summary>Builds the message: the sentence, the execution block with the interaction if any, then the note if any.</summary>
    /// <param name="verdict">The judged result.</param>
    /// <param name="expectation">What was expected, after "Expected &lt;subject&gt; to ".</param>
    /// <param name="carried">The exception carried by the execution, or <see langword="null"/>.</param>
    /// <param name="exceptionResultNote">Whether to add the note on <see cref="IExceptionResult"/>.</param>
    /// <returns>The message, with lines separated by <c>\n</c>.</returns>
    internal static string Build(ExecutionVerdict verdict, string expectation, Exception? carried, bool exceptionResultNote)
    {
        var builder = new StringBuilder();
        builder.Append("Expected ").Append(verdict.Subject).Append(" to ").Append(expectation).Append('\n');

        builder.Append("\nExecution: ");
        if (verdict.Execution is IFailResult failure)
        {
            builder.Append(TypeName(failure));
            builder.Append("\n  Message: ").Append(string.IsNullOrEmpty(failure.Message) ? "(empty)" : Shorten(failure.Message));
            if (carried is not null)
            {
                builder.Append("\n  Exception: ").Append(carried.GetType().ToString()).Append(": ").Append(Shorten(carried.Message));
            }
        }
        else
        {
            builder.Append("success");
        }

        if (verdict.Interaction is { } interaction)
        {
            builder.Append("\nInteraction: ").Append(InteractionLine(interaction));
        }

        if (exceptionResultNote)
        {
            builder
                .Append("\n\nThe harness rethrows the exception of an IExceptionResult from ")
                .Append(verdict.RethrownBy)
                .Append(", so Execution never holds one: assert that exception with the test library.");
        }

        return builder.ToString();
    }

    /// <summary>Writes the full name of the type of an execution result.</summary>
    /// <param name="execution">The execution result.</param>
    /// <returns>The name, as <see cref="Type.ToString"/> writes it.</returns>
    internal static string TypeName(IExecutionResult execution) => execution.GetType().ToString();

    /// <summary>Puts a text on one line and cuts it to <see cref="MaxTextLength"/> characters, followed by an ellipsis.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The shortened text.</returns>
    /// <remarks>The rule of the core's request assertions, written again here since the core keeps it internal.</remarks>
    internal static string Shorten(string text)
    {
        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ');
        return singleLine.Length <= MaxTextLength ? singleLine : singleLine[..MaxTextLength] + "…";
    }

    private static string InteractionLine(InteractionResult interaction)
    {
        var builder = new StringBuilder();
        if (interaction.Callback is { } callback)
        {
            var type = callback.Type;
            builder
                .Append("initial response ")
                .Append(
                    Enum.IsDefined(type)
                        ? string.Create(CultureInfo.InvariantCulture, $"{type} ({(int)type})")
                        : ((int)type).ToString(CultureInfo.InvariantCulture)
                );
        }
        else
        {
            builder.Append("no initial response");
        }

        var rejected = interaction.RejectedCallbacks.Count;
        if (rejected > 0)
        {
            builder.Append(
                rejected == 1 ? ", 1 rejected callback" : string.Create(CultureInfo.InvariantCulture, $", {rejected} rejected callbacks")
            );
        }

        return builder.ToString();
    }
}
