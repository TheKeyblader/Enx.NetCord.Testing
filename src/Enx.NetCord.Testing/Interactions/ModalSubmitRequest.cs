using System.Collections.Immutable;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>Describes the submission of a modal and the values the user entered.</summary>
/// <remarks>
/// <para>
/// A modal opened by a previous interaction (<see cref="FakeDiscordInteractions.ModalSubmit(InteractionResult)"/>) is submitted by the user who
/// opened it, in the same channel; each <c>With…</c> must name a field of that modal, of the matching kind, and the values are checked as the
/// Discord client checks them (required fields, text lengths, numbers of values, options, file types). A field left out keeps what the modal
/// shows: its pre-filled text, its default options or values, unchecked. When a component opened the modal, its message is sent too, and the bot may
/// update it (<c>InteractionCallback.ModifyMessage</c>).
/// </para>
/// <para>
/// A modal named by the request alone (<see cref="FakeDiscordInteractions.ModalSubmit(string, ulong, ulong)"/>) sends exactly the fields of the
/// request, in order, each wrapped in a <c>Label</c>; only the entities they name are checked against the fake's state.
/// </para>
/// </remarks>
public sealed class ModalSubmitRequest : InteractionRequest
{
    private readonly string _customId;
    private readonly ulong _user;
    private readonly ulong _channel;
    private readonly ulong? _opened;
    private readonly List<ModalFieldInput> _fields = [];

    internal ModalSubmitRequest(FakeDiscordInteractions owner, string customId, ulong user, ulong channel)
        : base(owner)
    {
        _customId = InteractionArguments.ValidateCustomId(customId, nameof(customId));
        _user = InteractionArguments.ValidateId(user, nameof(user));
        _channel = InteractionArguments.ValidateId(channel, nameof(channel));
    }

    internal ModalSubmitRequest(FakeDiscordInteractions owner, InteractionResult opened)
        : base(owner)
    {
        ArgumentNullException.ThrowIfNull(opened);
        var modal = opened.Modal
            ?? throw new ArgumentException(
                $"The interaction {opened.InteractionId} did not answer with a modal (InteractionCallback.Modal): there is no modal to submit.",
                nameof(opened)
            );
        _customId = modal.CustomId;
        _opened = opened.InteractionId;
    }

    /// <summary>Sets the user's locale; defaults to en-US, or to the locale of the interaction that opened the modal.</summary>
    /// <param name="locale">A Discord locale, such as <c>en-US</c>, <c>fr</c> or <c>pt-BR</c>.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="locale"/> is not a Discord locale.</exception>
    public new ModalSubmitRequest WithLocale(string locale)
    {
        base.WithLocale(locale);
        return this;
    }

    /// <summary>
    /// States that the submitting user installed the application to their account: that user installation authorizes the interaction, with the guild
    /// installation where the application is installed (<c>guild.Member(discord.ApplicationId)</c>, or <c>guild.InstallApplication()</c> without the
    /// bot). Required in a guild where the application is not installed, in a group DM and in a DM between two users
    /// (<see cref="DiscordSeed.DMChannelBetween"/>). Only for a modal named by the request alone
    /// (<see cref="FakeDiscordInteractions.ModalSubmit(string, ulong, ulong)"/>).
    /// </summary>
    /// <returns>This request.</returns>
    /// <exception cref="InvalidOperationException">The modal was opened by a previous interaction: its submission is authorized like that interaction.</exception>
    public new ModalSubmitRequest WithUserInstall()
    {
        base.WithUserInstall();
        return this;
    }

    /// <summary>Fills a text input.</summary>
    /// <param name="customId">The custom ID of the text input.</param>
    /// <param name="value">The text, at most 4000 characters.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled, or <paramref name="value"/> is too long.</exception>
    public ModalSubmitRequest WithText(string customId, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > InteractionArguments.MaxTextInputLength)
        {
            throw new ArgumentException($"A text input has at most {InteractionArguments.MaxTextInputLength} characters.", nameof(value));
        }

        return Add(new ModalFieldInput(Field(customId), MessageComponents.TextInput) { Text = value });
    }

    /// <summary>Chooses options of a string select.</summary>
    /// <param name="customId">The custom ID of the string select.</param>
    /// <param name="values">The values of the chosen options, at most 25, without duplicates.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="values"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled, or the values are invalid.</exception>
    public ModalSubmitRequest WithValues(string customId, params string[] values) =>
        Add(
            new ModalFieldInput(Field(customId), MessageComponents.StringSelect)
            {
                Values = InteractionArguments.ValidateValues(values, nameof(values)),
            }
        );

    /// <summary>Chooses users in a user select; they are resolved in <c>data.resolved</c> (with their membership in a guild).</summary>
    /// <param name="customId">The custom ID of the user select.</param>
    /// <param name="users">The IDs of users of the fake, at most 25, without duplicates.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="users"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled, or the IDs are invalid.</exception>
    public ModalSubmitRequest WithUsers(string customId, params ulong[] users) =>
        Add(
            new ModalFieldInput(Field(customId), MessageComponents.UserSelect)
            {
                Ids = InteractionArguments.ValidateIds(users, nameof(users)),
            }
        );

    /// <summary>Chooses roles in a role select; they are resolved in <c>data.resolved</c>.</summary>
    /// <param name="customId">The custom ID of the role select.</param>
    /// <param name="roles">The IDs of roles of the interaction's guild, at most 25, without duplicates.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="roles"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled, or the IDs are invalid.</exception>
    public ModalSubmitRequest WithRoles(string customId, params ulong[] roles) =>
        Add(
            new ModalFieldInput(Field(customId), MessageComponents.RoleSelect)
            {
                Ids = InteractionArguments.ValidateIds(roles, nameof(roles)),
            }
        );

    /// <summary>Chooses users or roles in a mentionable select; each is resolved as a user, otherwise as a role of the guild.</summary>
    /// <param name="customId">The custom ID of the mentionable select.</param>
    /// <param name="mentionables">The IDs, at most 25, without duplicates.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="mentionables"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled, or the IDs are invalid.</exception>
    public ModalSubmitRequest WithMentionables(string customId, params ulong[] mentionables) =>
        Add(
            new ModalFieldInput(Field(customId), MessageComponents.MentionableSelect)
            {
                Ids = InteractionArguments.ValidateIds(mentionables, nameof(mentionables)),
            }
        );

    /// <summary>Chooses channels in a channel select; they are resolved in <c>data.resolved</c>.</summary>
    /// <param name="customId">The custom ID of the channel select.</param>
    /// <param name="channels">The IDs of channels of the interaction's guild (in a DM, the DM itself), at most 25, without duplicates.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="channels"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled, or the IDs are invalid.</exception>
    public ModalSubmitRequest WithChannels(string customId, params ulong[] channels) =>
        Add(
            new ModalFieldInput(Field(customId), MessageComponents.ChannelSelect)
            {
                Ids = InteractionArguments.ValidateIds(channels, nameof(channels)),
            }
        );

    /// <summary>Uploads a file in a file upload; call it again with the same custom ID to upload several files.</summary>
    /// <remarks>
    /// <para>
    /// Each execution allocates a new attachment ID, resolved in <c>data.resolved.attachments</c>; its URLs are fictitious: the fake serves no file.
    /// </para>
    /// <para>
    /// When the displayed modal restricts the <c>file_types</c> of the file upload, only the extension of <paramref name="fileName"/> is checked,
    /// whatever its case, as Discord does: neither <paramref name="contentType"/> nor <paramref name="content"/> is. The extensions of the groups
    /// <c>image</c>, <c>video</c> and <c>audio</c> are those of the Discord documentation this version follows: Discord may change them, and the
    /// fake may lag behind.
    /// </para>
    /// </remarks>
    /// <param name="customId">The custom ID of the file upload.</param>
    /// <param name="fileName">The file name.</param>
    /// <param name="content">The file content; it is copied.</param>
    /// <param name="contentType">The media type, such as <c>image/png</c>, or <see langword="null"/> when unknown.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="fileName"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or filled by another kind of field, the file name is empty, or the field already has 10 files.</exception>
    public ModalSubmitRequest WithFile(string customId, string fileName, ReadOnlyMemory<byte> content, string? contentType = null)
    {
        InteractionArguments.ValidateCustomId(customId, nameof(customId));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var upload = new InteractionUpload(fileName, [.. content.Span], contentType);
        var index = _fields.FindIndex(field => string.Equals(field.CustomId, customId, StringComparison.Ordinal));
        if (index < 0)
        {
            _fields.Add(new ModalFieldInput(customId, MessageComponents.FileUpload) { Files = [upload] });
            return this;
        }

        var existing = _fields[index];
        if (existing.Type != MessageComponents.FileUpload)
        {
            throw new ArgumentException($"The field '{customId}' is already filled by the request.", nameof(customId));
        }

        // A file upload takes at most 10 files (components/reference.mdx, max_values).
        if (existing.Files.Length >= 10)
        {
            throw new ArgumentException("A file upload takes at most 10 files.", nameof(customId));
        }

        _fields[index] = existing with { Files = existing.Files.Add(upload) };
        return this;
    }

    /// <summary>Chooses the option of a radio group, or none.</summary>
    /// <param name="customId">The custom ID of the radio group.</param>
    /// <param name="value">The value of the chosen option, or <see langword="null"/> to choose none (the group must then not be required).</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled.</exception>
    public ModalSubmitRequest WithRadioGroup(string customId, string? value) =>
        Add(new ModalFieldInput(Field(customId), MessageComponents.RadioGroup) { Text = value });

    /// <summary>Checks options of a checkbox group.</summary>
    /// <param name="customId">The custom ID of the checkbox group.</param>
    /// <param name="values">The values of the checked options, without duplicates.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> or <paramref name="values"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled, or the values are invalid.</exception>
    public ModalSubmitRequest WithCheckboxGroup(string customId, params string[] values) =>
        Add(
            new ModalFieldInput(Field(customId), MessageComponents.CheckboxGroup)
            {
                Values = InteractionArguments.ValidateValues(values, nameof(values)),
            }
        );

    /// <summary>Checks or unchecks a checkbox.</summary>
    /// <param name="customId">The custom ID of the checkbox.</param>
    /// <param name="value">Whether the checkbox is checked.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="customId"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The custom ID is invalid or already filled.</exception>
    public ModalSubmitRequest WithCheckbox(string customId, bool value) =>
        Add(new ModalFieldInput(Field(customId), MessageComponents.Checkbox) { Checked = value });

    /// <inheritdoc />
    internal override ChannelSnapshot? FindTargetChannel(FakeDiscordState state)
    {
        // A displayed modal is submitted in the channel of the interaction that opened it.
        var channelId = _opened is { } opened ? state.FindInteraction(opened)?.ChannelId : _channel;
        return channelId is { } id ? state.FindChannel(id) : null;
    }

    /// <inheritdoc />
    internal override InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery) =>
        state.CreateModalSubmitInteraction(
            new CreateModalSubmitInput(
                _customId,
                _user,
                _channel,
                _opened,
                [.. _fields],
                _opened is null || HasLocale ? Locale : null,
                delivery
            )
            {
                UserInstall = UserInstall,
            }
        );

    /// <inheritdoc />
    private protected override string? UserInstallRefusal =>
        _opened is null
            ? null
            : "The submission of a displayed modal is authorized like the interaction that opened it: WithUserInstall() does not apply.";

    private string Field(string customId)
    {
        InteractionArguments.ValidateCustomId(customId, nameof(customId));
        return _fields.Exists(field => string.Equals(field.CustomId, customId, StringComparison.Ordinal))
            ? throw new ArgumentException($"The field '{customId}' is already filled by the request.", nameof(customId))
            : customId;
    }

    private ModalSubmitRequest Add(ModalFieldInput field)
    {
        _fields.Add(field);
        return this;
    }
}
