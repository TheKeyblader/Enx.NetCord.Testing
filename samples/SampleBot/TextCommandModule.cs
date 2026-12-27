using NetCord;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.Commands;

namespace SampleBot;

/// <summary>
/// The text commands of the sample bot: messages that start with <see cref="BotSettings.Prefix"/>. What a command returns is
/// sent as a reply to the message that asked for it.
/// </summary>
/// <param name="dice">The die of <c>!roll</c>, taken from the services of the bot.</param>
public sealed class TextCommandModule(IDice dice) : CommandModule<CommandContext>
{
    private const int MinSides = 2;
    private const int MaxSides = 100;

    // "!roll" or "!roll 20". NetCord reads the number; the default value makes it optional.
    [Command("roll")]
    public string Roll(int sides = 6) =>
        sides is < MinSides or > MaxSides
            ? $"A die has between {MinSides} and {MaxSides} sides."
            : $"You rolled {dice.Roll(sides)} (d{sides}).";

    // "!say Good evening!": the bot repeats the rest of the message, for those who can manage messages.
    [Command("say")]
    [RequireUserPermissions<CommandContext>(Permissions.ManageMessages)]
    public ReplyMessageProperties Say([CommandParameter(Remainder = true)] string text) =>
        new()
        {
            Content = text,
            // Repeating a text must not let its author ping anyone through the bot.
            AllowedMentions = AllowedMentionsProperties.None,
        };
}
