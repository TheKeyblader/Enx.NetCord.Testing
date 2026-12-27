using NetCord.Rest;
using NetCord.Services.ComponentInteractions;

namespace SampleBot;

/// <summary>The button of <c>/reset</c>: confirming edits the message that carries it.</summary>
public sealed class ButtonModule : ComponentInteractionModule<ButtonInteractionContext>
{
    [ComponentInteraction(CommandModule.ConfirmButtonId)]
    public InteractionCallbackProperties Confirm() =>
        InteractionCallback.ModifyMessage(message =>
        {
            message.Content = $"Counters reset by {Context.User.Username}.";
            message.Components = [];
        });
}
