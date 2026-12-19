using NetCord;
using NetCord.Services.ComponentInteractions;

namespace SampleBot;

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
