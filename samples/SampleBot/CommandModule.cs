using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace SampleBot;

/// <summary>The slash commands of the sample bot.</summary>
public sealed class CommandModule : ApplicationCommandModule<ApplicationCommandContext>
{
    /// <summary>The custom ID of the confirmation button <c>/reset</c> shows.</summary>
    public const string ConfirmButtonId = "confirm-reset";

    /// <summary>The custom ID of the modal <c>/feedback</c> opens.</summary>
    public const string FeedbackModalId = "feedback";

    /// <summary>The custom ID of the text input of the feedback modal.</summary>
    public const string FeedbackInputId = "comment";

    [SlashCommand("ping", "Checks that the bot is alive")]
    public string Ping() => "Pong!";

    [SlashCommand("greet", "Greets a user")]
    public string Greet([SlashCommandParameter(Description = "Who to greet")] User user) => $"Hello {user}! — {Context.User.Username}";

    [SlashCommand("reset", "Asks for a confirmation before resetting the counters")]
    public InteractionMessageProperties Reset() =>
        new()
        {
            Content = "Reset every counter?",
            Components = [new ActionRowProperties([new ButtonProperties(ConfirmButtonId, "Confirm", ButtonStyle.Danger)])],
        };

    [SlashCommand("feedback", "Opens the feedback form")]
    public InteractionCallbackProperties Feedback() =>
        InteractionCallback.Modal(
            new ModalProperties(
                FeedbackModalId,
                "Feedback",
                [new LabelProperties("Your comment", new TextInputProperties(FeedbackInputId, TextInputStyle.Paragraph))]
            )
        );
}
