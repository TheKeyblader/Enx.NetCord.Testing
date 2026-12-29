using System.Collections.Immutable;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Describes a slash command invocation and its options.</summary>
/// <remarks>
/// Options are sent in the order they are added, under the subcommand when the command path names one. Users, members, roles and
/// channels named by options are resolved from the fake's state at execution (<c>data.resolved</c>); an ID the state does not know,
/// or does not place in the interaction's guild, makes the execution throw <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class SlashCommandRequest : InteractionRequest
{
    private readonly string _command;
    private readonly string? _group;
    private readonly string? _subcommand;
    private readonly ulong _user;
    private readonly ulong _channel;
    private readonly List<InteractionOptionInput> _options = [];

    internal SlashCommandRequest(FakeDiscordInteractions owner, string name, ulong user, ulong channel)
        : base(owner)
    {
        (_command, _group, _subcommand) = InteractionArguments.ParseCommandPath(name, nameof(name));
        _user = InteractionArguments.ValidateId(user, nameof(user));
        _channel = InteractionArguments.ValidateId(channel, nameof(channel));
    }

    /// <summary>Sets the invoking user's locale; defaults to en-US.</summary>
    /// <param name="locale">A Discord locale, such as <c>en-US</c>, <c>fr</c> or <c>pt-BR</c>.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="locale"/> is not a Discord locale.</exception>
    public new SlashCommandRequest WithLocale(string locale)
    {
        base.WithLocale(locale);
        return this;
    }

    /// <summary>
    /// States that the invoking user installed the application to their account: that user installation authorizes the interaction, with the guild
    /// installation where the application is installed (<c>guild.Member(discord.ApplicationId)</c>, or <c>guild.InstallApplication()</c> without the
    /// bot). Required in a guild where the application is not installed, in a group DM and in a DM between two users
    /// (<see cref="DiscordSeed.DMChannelBetween"/>).
    /// </summary>
    /// <remarks>
    /// A registered global command must allow the user installation in its <c>integration_types</c>. With the user installation alone, the
    /// application's permissions derive from the invoking user's and at most five followup messages can be created. An autocompletion described
    /// afterwards by <see cref="Autocomplete"/> keeps it.
    /// </remarks>
    /// <returns>This request.</returns>
    public new SlashCommandRequest WithUserInstall()
    {
        base.WithUserInstall();
        return this;
    }

    /// <summary>Adds a string option.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="value">The value, at most 6000 characters.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="value"/> is too long.</exception>
    public SlashCommandRequest WithString(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > InteractionArguments.MaxStringLength)
        {
            throw new ArgumentException($"A string option has at most {InteractionArguments.MaxStringLength} characters.", nameof(value));
        }

        return Add(new InteractionOptionInput(Name(name), InteractionOptionType.String) { String = value });
    }

    /// <summary>Adds an integer option.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="value">The value, between -2^53+1 and 2^53-1.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is outside the range Discord accepts.</exception>
    public SlashCommandRequest WithInteger(string name, long value)
    {
        if (value is > InteractionArguments.MaxSafeInteger or < -InteractionArguments.MaxSafeInteger)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "An integer option is between -2^53+1 and 2^53-1.");
        }

        return Add(new InteractionOptionInput(Name(name), InteractionOptionType.Integer) { Integer = value });
    }

    /// <summary>Adds a number option.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="value">The value, a finite double between -2^53 and 2^53.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite or outside the range Discord accepts.</exception>
    public SlashCommandRequest WithNumber(string name, double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > InteractionArguments.MaxNumber)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A number option is a finite double between -2^53 and 2^53.");
        }

        return Add(new InteractionOptionInput(Name(name), InteractionOptionType.Number) { Number = value });
    }

    /// <summary>Adds a boolean option.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="value">The value.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name.</exception>
    public SlashCommandRequest WithBoolean(string name, bool value) =>
        Add(new InteractionOptionInput(Name(name), InteractionOptionType.Boolean) { Boolean = value });

    /// <summary>Adds a user option and resolves the user, and the member in a guild.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="userId">The ID of a user of the fake.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="userId"/> is zero.</exception>
    public SlashCommandRequest WithUser(string name, ulong userId) =>
        Add(
            new InteractionOptionInput(Name(name), InteractionOptionType.User)
            {
                Id = InteractionArguments.ValidateId(userId, nameof(userId)),
            }
        );

    /// <summary>Adds a channel option and resolves the channel.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="channelId">The ID of a channel of the interaction's guild; in a DM, the DM itself.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="channelId"/> is zero.</exception>
    public SlashCommandRequest WithChannel(string name, ulong channelId) =>
        Add(
            new InteractionOptionInput(Name(name), InteractionOptionType.Channel)
            {
                Id = InteractionArguments.ValidateId(channelId, nameof(channelId)),
            }
        );

    /// <summary>Adds a role option and resolves the role.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="roleId">The ID of a role of the interaction's guild.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="roleId"/> is zero.</exception>
    public SlashCommandRequest WithRole(string name, ulong roleId) =>
        Add(
            new InteractionOptionInput(Name(name), InteractionOptionType.Role)
            {
                Id = InteractionArguments.ValidateId(roleId, nameof(roleId)),
            }
        );

    /// <summary>Adds a mentionable option and resolves it as a user or a role.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="id">The ID of a user of the fake or of a role of the interaction's guild.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="id"/> is zero.</exception>
    public SlashCommandRequest WithMentionable(string name, ulong id) =>
        Add(
            new InteractionOptionInput(Name(name), InteractionOptionType.Mentionable)
            {
                Id = InteractionArguments.ValidateId(id, nameof(id)),
            }
        );

    /// <summary>Adds an attachment option and resolves an attachment holding the content.</summary>
    /// <remarks>
    /// <para>
    /// Each execution allocates a new attachment ID. The attachment's URLs are deterministic and fictitious: the fake serves no file.
    /// </para>
    /// <para>
    /// When the registered command restricts the <c>file_types</c> of the option, only the extension of <paramref name="fileName"/> is checked,
    /// whatever its case, as Discord does: neither <paramref name="contentType"/> nor <paramref name="content"/> is. The extensions of the groups
    /// <c>image</c>, <c>video</c> and <c>audio</c> are those of the Discord documentation this version follows: Discord may change them, and the
    /// fake may lag behind.
    /// </para>
    /// </remarks>
    /// <param name="name">The option name.</param>
    /// <param name="fileName">The file name.</param>
    /// <param name="content">The file content; it is copied.</param>
    /// <param name="contentType">The media type, such as <c>image/png</c>, or <see langword="null"/> when unknown.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="fileName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="fileName"/> is empty or white space.</exception>
    public SlashCommandRequest WithAttachment(string name, string fileName, ReadOnlyMemory<byte> content, string? contentType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var upload = new InteractionUpload(fileName, [.. content.Span], contentType);
        return Add(new InteractionOptionInput(Name(name), InteractionOptionType.Attachment) { Upload = upload });
    }

    /// <summary>
    /// Describes the autocompletion of this command while the user types in an option (<c>APPLICATION_COMMAND_AUTOCOMPLETE</c>): the options
    /// added so far are sent as filled, then the focused option with the partial input. The bot answers with choices
    /// (<c>InteractionCallback.Autocomplete</c>), read in <see cref="InteractionResult.AutocompleteChoices"/>.
    /// </summary>
    /// <remarks>
    /// The options are copied now: adding options to this request afterwards does not change the autocompletion. The partial input is sent as
    /// a JSON string whatever the option type; NetCord reads it in <c>ApplicationCommandInteractionDataOption.Value</c>.
    /// </remarks>
    /// <param name="focusedOption">The name of the option the user is typing in.</param>
    /// <param name="input">The partial input: at most 6000 characters for a string; for an integer or a number, empty or a valid number in invariant notation (the client sends no invalid number).</param>
    /// <param name="type">The option type: <see cref="ApplicationCommandOptionType.String"/>, <see cref="ApplicationCommandOptionType.Integer"/> or <see cref="ApplicationCommandOptionType.Double"/>, the types that allow autocompletion.</param>
    /// <returns>A request to execute.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="focusedOption"/> or <paramref name="input"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="focusedOption"/> is not a valid option name, or <paramref name="input"/> does not suit <paramref name="type"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not a type that allows autocompletion.</exception>
    public InteractionRequest Autocomplete(
        string focusedOption,
        string input,
        ApplicationCommandOptionType type = ApplicationCommandOptionType.String
    )
    {
        var name = Name(focusedOption);
        var optionType = type switch
        {
            ApplicationCommandOptionType.String => InteractionOptionType.String,
            ApplicationCommandOptionType.Integer => InteractionOptionType.Integer,
            ApplicationCommandOptionType.Double => InteractionOptionType.Number,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Only string, integer and number options allow autocompletion."),
        };
        var partial = InteractionArguments.ValidateAutocompleteInput(input, optionType, nameof(input));
        var focused = new InteractionOptionInput(name, optionType) { Focused = true, String = partial };
        return new AutocompleteRequest(
            Owner,
            Locale,
            ToInput([.. _options, focused], InteractionDelivery.Direct) with
            {
                IsAutocomplete = true,
            }
        );
    }

    /// <inheritdoc />
    internal override ChannelSnapshot? FindTargetChannel(FakeDiscordState state) => state.FindChannel(_channel);

    /// <inheritdoc />
    internal override InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery) =>
        state.CreateSlashCommandInteraction(ToInput([.. _options], delivery));

    private CreateSlashCommandInput ToInput(ImmutableArray<InteractionOptionInput> options, InteractionDelivery delivery) =>
        new(_command, _group, _subcommand, _user, _channel, Locale, options, delivery) { UserInstall = UserInstall };

    private static string Name(string name) => InteractionArguments.ValidateName(name, nameof(name));

    private SlashCommandRequest Add(InteractionOptionInput option)
    {
        _options.Add(option);
        return this;
    }
}
