using NetCord;
using NetCord.Rest;
using NetCord.Services.ComponentInteractions;

namespace SampleBot;

/// <summary>The button of <c>/reset</c>: confirming edits the message that carries it.</summary>
public sealed class ButtonModule : ComponentInteractionModule<ButtonInteractionContext>
{
    [ComponentInteraction(CommandModule.ConfirmButtonId)]
    public InteractionCallbackProperties Confirm() => InteractionCallback.ModifyMessage(message =>
    {
        message.Content = $"Counters reset by {Context.User.Username}.";
        message.Components = [];
    });
}

/// <summary>The modal of <c>/feedback</c>: the submission answers with the text that was typed.</summary>
public sealed class ModalModule : ComponentInteractionModule<ModalInteractionContext>
{
    [ComponentInteraction(CommandModule.FeedbackModalId)]
    public string Submit()
    {
        var input = (TextInput)((Label)Context.Components[0]).Component;
        return $"Thanks {Context.User.Username}, you said: {input.Value}";
    }
}
