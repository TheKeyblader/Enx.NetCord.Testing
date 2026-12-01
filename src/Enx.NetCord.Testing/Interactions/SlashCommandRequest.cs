using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.State;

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
    public SlashCommandRequest WithBoolean(string name, bool value)
        => Add(new InteractionOptionInput(Name(name), InteractionOptionType.Boolean) { Boolean = value });

    /// <summary>Adds a user option and resolves the user, and the member in a guild.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="userId">The ID of a user of the fake.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="userId"/> is zero.</exception>
    public SlashCommandRequest WithUser(string name, ulong userId)
        => Add(new InteractionOptionInput(Name(name), InteractionOptionType.User) { Id = InteractionArguments.ValidateId(userId, nameof(userId)) });

    /// <summary>Adds a channel option and resolves the channel.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="channelId">The ID of a channel of the interaction's guild; in a DM, the DM itself.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="channelId"/> is zero.</exception>
    public SlashCommandRequest WithChannel(string name, ulong channelId)
        => Add(new InteractionOptionInput(Name(name), InteractionOptionType.Channel) { Id = InteractionArguments.ValidateId(channelId, nameof(channelId)) });

    /// <summary>Adds a role option and resolves the role.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="roleId">The ID of a role of the interaction's guild.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="roleId"/> is zero.</exception>
    public SlashCommandRequest WithRole(string name, ulong roleId)
        => Add(new InteractionOptionInput(Name(name), InteractionOptionType.Role) { Id = InteractionArguments.ValidateId(roleId, nameof(roleId)) });

    /// <summary>Adds a mentionable option and resolves it as a user or a role.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="id">The ID of a user of the fake or of a role of the interaction's guild.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid option name, or <paramref name="id"/> is zero.</exception>
    public SlashCommandRequest WithMentionable(string name, ulong id)
        => Add(new InteractionOptionInput(Name(name), InteractionOptionType.Mentionable) { Id = InteractionArguments.ValidateId(id, nameof(id)) });

    /// <summary>Adds an attachment option and resolves an attachment holding the content.</summary>
    /// <remarks>
    /// Each execution allocates a new attachment ID. The attachment's URLs are deterministic and fictitious: the fake serves no file.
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

    /// <inheritdoc />
    internal override InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery)
        => state.CreateSlashCommandInteraction(new CreateSlashCommandInput(
            _command, _group, _subcommand, _user, _channel, Locale, [.. _options], delivery));

    private static string Name(string name) => InteractionArguments.ValidateName(name, nameof(name));

    private SlashCommandRequest Add(InteractionOptionInput option)
    {
        _options.Add(option);
        return this;
    }
}
