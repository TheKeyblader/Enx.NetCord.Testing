using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Interactions;

/// <summary>
/// The autocompletion of a slash command being typed (<c>APPLICATION_COMMAND_AUTOCOMPLETE</c>): the options already filled, as the slash command
/// request had them when <see cref="SlashCommandRequest.Autocomplete"/> was called, then the focused option with its partial input.
/// </summary>
internal sealed class AutocompleteRequest : InteractionRequest
{
    private readonly CreateSlashCommandInput _input;

    internal AutocompleteRequest(FakeDiscordInteractions owner, string locale, CreateSlashCommandInput input)
        : base(owner)
    {
        _input = input;
        WithLocale(locale);
        if (input.UserInstall)
        {
            WithUserInstall();
        }
    }

    /// <inheritdoc />
    internal override ChannelSnapshot? FindTargetChannel(FakeDiscordState state) => state.FindChannel(_input.ChannelId);

    /// <inheritdoc />
    internal override InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery)
        => state.CreateSlashCommandInteraction(_input with { Locale = Locale, Delivery = delivery, UserInstall = UserInstall });
}
