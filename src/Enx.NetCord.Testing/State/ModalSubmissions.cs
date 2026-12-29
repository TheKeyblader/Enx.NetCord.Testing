using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Enx.NetCord.Testing.State;

/// <summary>An entity a modal field names: resolved from the state before the commit.</summary>
/// <param name="CustomId">The field.</param>
/// <param name="Type">The entity select type (<see cref="MessageComponents"/>).</param>
/// <param name="Id">The entity ID.</param>
internal sealed record ModalEntity(string CustomId, int Type, ulong Id);

/// <summary>A file a file upload field carries: an attachment ID is allocated by the commit.</summary>
/// <param name="CustomId">The field.</param>
/// <param name="Upload">The file.</param>
internal sealed record ModalFile(string CustomId, InteractionUpload Upload);

/// <summary>What a modal submission sends, before the entities are resolved and the files get their IDs.</summary>
/// <param name="Data">The submitted components (the values of a file upload are filled by the projection, from the allocated attachments).</param>
/// <param name="Entities">The entities the fields name, in order.</param>
/// <param name="Files">The uploaded files, in order.</param>
internal sealed record ModalSubmission(ModalSubmitData Data, ImmutableArray<ModalEntity> Entities, ImmutableArray<ModalFile> Files);

/// <summary>
/// Builds the components of a modal submission (M2-05), without the state: from the modal a callback 9 showed, checked against it, or from the
/// fields of the request alone. A mismatch is the test's fault: <see cref="InvalidOperationException"/>.
/// </summary>
internal static class ModalSubmissions
{
    private const int MaxTextLength = 4000;

    // The preset groups of file_types, as the pinned documentation lists them (reference.mdx, "File Type Filtering"). It asks bots not to hardcode
    // them, as they are "subject to change"; the fake has no other source, so it may lag behind Discord: to compare at each synchronization.
    private static readonly Dictionary<string, string[]> FileTypeGroups = new(StringComparer.Ordinal)
    {
        ["image"] = [".png", ".gif", ".jpg", ".jpeg", ".jfif", ".webp", ".avif"],
        ["video"] = [".mp4", ".mov", ".qt", ".webm"],
        ["audio"] = [".mp3", ".m4a", ".wav", ".ogg", ".opus", ".flac"],
    };

    /// <summary>
    /// Fills the modal a bot showed (its <c>components</c> as sent with the callback 9). Every field of the request must be a field of the modal
    /// of the same kind; a field the request leaves out keeps what the modal shows (pre-filled text, default options or values, unchecked) and
    /// must then not be required. Text lengths, numbers of values, options and file types are checked as the client enforces them; ids are generated as
    /// Discord does for a message (<see cref="MessageComponents.Normalize"/>). Labels, legacy action rows and text displays are answered:
    /// the callback 9 refuses a modal with any other component at its top level.
    /// </summary>
    /// <param name="modalCustomId">The modal custom ID.</param>
    /// <param name="modalComponents">The modal components, as the bot sent them.</param>
    /// <param name="fields">The fields the request fills.</param>
    /// <returns>The submission.</returns>
    /// <exception cref="InvalidOperationException">A field does not match the modal, or a constraint of the modal is not met.</exception>
    internal static ModalSubmission FromModal(string modalCustomId, JsonElement modalComponents, ImmutableArray<ModalFieldInput> fields)
    {
        var byId = new Dictionary<string, ModalFieldInput>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            byId[field.CustomId] = field;
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        var entities = ImmutableArray.CreateBuilder<ModalEntity>();
        var files = ImmutableArray.CreateBuilder<ModalFile>();
        var submitted = ImmutableArray.CreateBuilder<SubmittedModalComponent>();
        var normalized = MessageComponents.Normalize(modalComponents, keepAllFields: true);
        // The reader of the callback 9 only keeps an array.
        foreach (var component in normalized.EnumerateArray())
        {
            var id = MessageComponents.IdOf(component) ?? 0;
            switch (MessageComponents.TypeOf(component))
            {
                case MessageComponents.Label
                    when component.TryGetProperty("component", out var child) && MessageComponents.TypeOf(child) is not null:
                    submitted.Add(
                        new SubmittedModalComponent(MessageComponents.Label, id) { Child = Fill(child, byId, used, entities, files) }
                    );
                    break;

                case MessageComponents.ActionRow
                    when component.TryGetProperty("components", out var children) && children.ValueKind == JsonValueKind.Array:
                    submitted.Add(
                        new SubmittedModalComponent(MessageComponents.ActionRow, id)
                        {
                            Children =
                            [
                                .. children
                                    .EnumerateArray()
                                    .Where(c => MessageComponents.TypeOf(c) is not null)
                                    .Select(c => Fill(c, byId, used, entities, files)),
                            ],
                        }
                    );
                    break;

                case MessageComponents.TextDisplay:
                    submitted.Add(new SubmittedModalComponent(MessageComponents.TextDisplay, id));
                    break;
            }
        }

        var unknown = fields.Select(field => field.CustomId).Where(customId => !used.Contains(customId)).ToList();
        if (unknown.Count > 0)
        {
            var known = MessageComponents.Enumerate(normalized).Select(c => MessageComponents.ReadString(c, "custom_id")).OfType<string>();
            throw new InvalidOperationException(
                $"The modal '{modalCustomId}' has no field '{unknown[0]}'; its fields are: {string.Join(", ", known.Select(k => $"'{k}'"))}."
            );
        }

        return new ModalSubmission(
            new ModalSubmitData(modalCustomId, submitted.ToImmutable()),
            entities.ToImmutable(),
            files.ToImmutable()
        );
    }

    /// <summary>
    /// Builds a submission from the fields of the request alone (a modal not tied to a displayed one): each field in a <c>Label</c>, in order, with
    /// sequential ids (the label, then its field). Nothing is checked but the entities, resolved later from the state.
    /// </summary>
    /// <param name="modalCustomId">The modal custom ID.</param>
    /// <param name="fields">The fields.</param>
    /// <returns>The submission.</returns>
    internal static ModalSubmission FromFields(string modalCustomId, ImmutableArray<ModalFieldInput> fields)
    {
        var entities = ImmutableArray.CreateBuilder<ModalEntity>();
        var files = ImmutableArray.CreateBuilder<ModalFile>();
        var submitted = ImmutableArray.CreateBuilder<SubmittedModalComponent>(fields.Length);
        var nextId = 1;
        foreach (var field in fields)
        {
            var labelId = nextId++;
            var child = new SubmittedModalComponent(field.Type, nextId++) { CustomId = field.CustomId };
            child = field.Type switch
            {
                MessageComponents.TextInput => child with { Value = field.Text ?? string.Empty },
                MessageComponents.RadioGroup => child with { Value = field.Text },
                MessageComponents.Checkbox => child with { Checked = field.Checked },
                MessageComponents.StringSelect or MessageComponents.CheckboxGroup => child with { Values = field.Values },
                MessageComponents.FileUpload => child,
                _ => child with { Values = [.. field.Ids.Select(Id)] },
            };
            entities.AddRange(field.Ids.Select(id => new ModalEntity(field.CustomId, field.Type, id)));
            files.AddRange(field.Files.Select(file => new ModalFile(field.CustomId, file)));
            submitted.Add(new SubmittedModalComponent(MessageComponents.Label, labelId) { Child = child });
        }

        return new ModalSubmission(
            new ModalSubmitData(modalCustomId, submitted.ToImmutable()),
            entities.ToImmutable(),
            files.ToImmutable()
        );
    }

    /// <summary>Names a field kind as the request API does, for the messages.</summary>
    internal static string KindOf(int type) =>
        type switch
        {
            MessageComponents.TextInput => "text input (WithText)",
            MessageComponents.StringSelect => "string select (WithValues)",
            MessageComponents.UserSelect => "user select (WithUsers)",
            MessageComponents.RoleSelect => "role select (WithRoles)",
            MessageComponents.MentionableSelect => "mentionable select (WithMentionables)",
            MessageComponents.ChannelSelect => "channel select (WithChannels)",
            MessageComponents.FileUpload => "file upload (WithFile)",
            MessageComponents.RadioGroup => "radio group (WithRadioGroup)",
            MessageComponents.CheckboxGroup => "checkbox group (WithCheckboxGroup)",
            MessageComponents.Checkbox => "checkbox (WithCheckbox)",
            _ => string.Create(CultureInfo.InvariantCulture, $"component of type {type}"),
        };

    private static SubmittedModalComponent Fill(
        JsonElement component,
        Dictionary<string, ModalFieldInput> fields,
        HashSet<string> used,
        ImmutableArray<ModalEntity>.Builder entities,
        ImmutableArray<ModalFile>.Builder files
    )
    {
        var type = MessageComponents.TypeOf(component) ?? 0;
        var id = MessageComponents.IdOf(component) ?? 0;
        var customId = MessageComponents.ReadString(component, "custom_id");
        if (customId is null)
        {
            // A component without a custom ID: nothing to fill.
            return new SubmittedModalComponent(type, id);
        }

        ModalFieldInput? field = null;
        if (fields.TryGetValue(customId, out var given))
        {
            if (given.Type != type)
            {
                throw new InvalidOperationException(
                    $"The field '{customId}' of the modal is a {KindOf(type)}; the request fills it as a {KindOf(given.Type)}."
                );
            }

            field = given;
            used.Add(customId);
        }

        var required = MessageComponents.ReadBool(component, "required", true);
        var submitted = new SubmittedModalComponent(type, id) { CustomId = customId };
        switch (type)
        {
            case MessageComponents.TextInput:
                var text = field?.Text ?? MessageComponents.ReadString(component, "value") ?? string.Empty;
                var minLength = MessageComponents.ReadInt(component, "min_length", 0);
                var maxLength = MessageComponents.ReadInt(component, "max_length", MaxTextLength);
                if (text.Length == 0 ? required : text.Length < minLength || text.Length > maxLength)
                {
                    throw new InvalidOperationException(
                        text.Length == 0
                            ? $"The text input '{customId}' is required: fill it with WithText."
                            : $"The text input '{customId}' takes {minLength} to {maxLength} characters; the request has {text.Length}."
                    );
                }

                return submitted with
                {
                    Value = text,
                };

            case MessageComponents.StringSelect:
                var chosen = field is null ? MessageComponents.DefaultOptionValues(component) : [.. field.Values];
                CheckCount(component, customId, chosen.Count, required, MessageComponents.ReadInt(component, "max_values", 1));
                CheckOptions(component, customId, chosen);
                return submitted with { Values = [.. chosen] };

            case MessageComponents.UserSelect
            or MessageComponents.RoleSelect
            or MessageComponents.MentionableSelect
            or MessageComponents.ChannelSelect:
                var ids = field is null ? MessageComponents.DefaultEntityValues(component) : [.. field.Ids];
                CheckCount(component, customId, ids.Count, required, MessageComponents.ReadInt(component, "max_values", 1));
                entities.AddRange(ids.Select(entity => new ModalEntity(customId, type, entity)));
                return submitted with { Values = [.. ids.Select(Id)] };

            case MessageComponents.FileUpload:
                var uploads = field?.Files ?? [];
                CheckCount(component, customId, uploads.Length, required, MessageComponents.ReadInt(component, "max_values", 1));
                CheckFileTypes(component, customId, uploads);
                files.AddRange(uploads.Select(upload => new ModalFile(customId, upload)));
                return submitted;

            case MessageComponents.RadioGroup:
                var defaults = MessageComponents.DefaultOptionValues(component);
                var selected = field is null ? defaults.FirstOrDefault() : field.Text;
                if (selected is null && required)
                {
                    throw new InvalidOperationException($"The radio group '{customId}' is required: choose an option with WithRadioGroup.");
                }

                CheckOptions(component, customId, selected is null ? [] : [selected]);
                return submitted with { Value = selected };

            case MessageComponents.CheckboxGroup:
                var checkedValues = field is null ? MessageComponents.DefaultOptionValues(component) : [.. field.Values];
                CheckCount(
                    component,
                    customId,
                    checkedValues.Count,
                    required,
                    MessageComponents.ReadInt(component, "max_values", MessageComponents.OptionValues(component).Count)
                );
                CheckOptions(component, customId, checkedValues);
                return submitted with { Values = [.. checkedValues] };

            case MessageComponents.Checkbox:
                return submitted with { Checked = field?.Checked ?? MessageComponents.ReadBool(component, "default", false) };

            default:
                if (field is not null)
                {
                    throw new InvalidOperationException(
                        $"The field '{customId}' of the modal is a {KindOf(type)}, which a user does not fill."
                    );
                }

                return submitted;
        }
    }

    // A field that is not required may be left empty; otherwise its count is within min_values (default 1) and max_values.
    private static void CheckCount(JsonElement component, string customId, int count, bool required, int max)
    {
        var min = MessageComponents.ReadInt(component, "min_values", 1);
        if (count == 0 && !required)
        {
            return;
        }

        if (count < min || count > max)
        {
            throw new InvalidOperationException(
                count == 0
                    ? $"The field '{customId}' of the modal is required: fill it."
                    : $"The field '{customId}' of the modal takes {min} to {max} values; the request has {count}."
            );
        }
    }

    // file_types of a file upload (reference.mdx, "File Type Filtering"): the end of the file name, whatever its case, is an extension of the list
    // or of a group it names; neither the content nor the media type is read. No file_types, or an empty list, takes every file.
    private static void CheckFileTypes(JsonElement component, string customId, ImmutableArray<InteractionUpload> uploads)
    {
        if (!component.TryGetProperty("file_types", out var types) || types.ValueKind != JsonValueKind.Array || types.GetArrayLength() == 0)
        {
            return;
        }

        List<string> declared = [.. types.EnumerateArray().Select(type => type.GetString()!)];
        List<string> extensions = [.. declared.SelectMany(type => FileTypeGroups.TryGetValue(type, out var group) ? group : [type])];
        var groups = declared.Where(FileTypeGroups.ContainsKey).Select(type => $"'{type}'").ToList();
        var origin =
            groups.Count == 0
                ? string.Empty
                : $" The extensions of {string.Join(", ", groups)} come from the Discord documentation the fake follows and may lag behind Discord.";
        foreach (var upload in uploads)
        {
            if (!extensions.Exists(extension => upload.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"The file upload '{customId}' does not take the file '{upload.FileName}': its file_types "
                        + $"({string.Join(", ", declared.Select(type => $"'{type}'"))}) accept only names ending with "
                        + $"{string.Join(", ", extensions)}, whatever the case. Give WithFile such a file name, or add the extension to the "
                        + $"file_types of the component.{origin}"
                );
            }
        }
    }

    private static void CheckOptions(JsonElement component, string customId, IEnumerable<string> values)
    {
        var options = MessageComponents.OptionValues(component);
        foreach (var value in values)
        {
            if (!options.Contains(value, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"'{value}' is not an option of the field '{customId}'; its options are: {string.Join(", ", options.Select(o => $"'{o}'"))}."
                );
            }
        }
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
