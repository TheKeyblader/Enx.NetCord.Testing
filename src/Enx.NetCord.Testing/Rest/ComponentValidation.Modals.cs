using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <content>The components of a modal (callback 9): the same walk as for a message, with the types, positions and rules of a modal.</content>
internal static partial class ComponentValidation
{
    private const int MaxModalComponents = 40;
    private const int MaxLabelTextLength = 45;
    private const int MaxLabelDescriptionLength = 100;
    private const int MaxTextInputValueLength = 4000;
    private const int MaxTextInputPlaceholderLength = 100;
    private const int MinRadioOptions = 2;
    private const int MaxGroupOptions = 10;
    private const int MaxUploads = 10;
    private const int MaxFileTypes = 10;
    private const int MaxFileTypeLength = 16;

    private static readonly int[] ModalTopLevel = [MessageComponents.ActionRow, MessageComponents.TextDisplay, MessageComponents.Label];

    private static readonly int[] ModalRowChildren = [MessageComponents.TextInput];

    // The list of the specification without the color picker (28): NetCord does not have it, so the fake refuses it rather than show a modal it
    // could not submit (PAR-INT-03).
    private static readonly int[] LabelChildren =
    [
        MessageComponents.StringSelect,
        MessageComponents.TextInput,
        MessageComponents.UserSelect,
        MessageComponents.RoleSelect,
        MessageComponents.MentionableSelect,
        MessageComponents.ChannelSelect,
        MessageComponents.FileUpload,
        MessageComponents.RadioGroup,
        MessageComponents.CheckboxGroup,
        MessageComponents.Checkbox,
    ];

    private static readonly int[] TextInputStyles = [1, 2];

    private static readonly string[] FileTypeGroups = ["image", "video", "audio"];

    /// <summary>
    /// Reads the <c>components</c> property of the data of a modal: it is required and holds 1 to 40 action rows, text displays and labels, each
    /// judged with everything it nests. The <c>custom_id</c> and the <c>title</c> of the modal are not read.
    /// </summary>
    /// <param name="root">The <c>data</c> object of the callback.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector, already scoped to <paramref name="root"/> (<c>data</c>).</param>
    /// <returns>
    /// The array as sent, neither normalized nor cloned (it belongs to the caller's document); <see langword="null"/> when the property is absent,
    /// <c>null</c>, not an array or of a size out of bounds (an error was then added). A returned array is not necessarily valid: the caller reads
    /// <see cref="FormErrors.IsEmpty"/>.
    /// </returns>
    internal static JsonElement? ReadModalComponents(JsonElement root, string name, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!TryReadChildren(root, name, 1, MaxModalComponents, errors, out var array))
        {
            return null;
        }

        var walk = new Walk(ModalTopLevel, isModal: true);
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            Read(item, errors.Scope($"{name}.{index.ToString(CultureInfo.InvariantCulture)}"), walk.TopLevel, walk);
            index++;
        }

        CheckTextTotal(array, name, walk, errors);
        return array;
    }

    // Label (18): label 1-45 and component required, description 1-100 or null.
    private static void ReadLabel(JsonElement label, FormErrors scope, Walk walk)
    {
        ReadRequiredText(label, "label", MaxLabelTextLength, scope);
        if (FormValidation.ReadNullableString(label, "description", scope, out _) is { } description)
        {
            FormValidation.CheckLength(description, "description", 1, MaxLabelDescriptionLength, scope);
        }

        if (!Has(label, "component"))
        {
            FormValidation.AddRequired(scope, "component");
        }
        else
        {
            Read(label.GetProperty("component"), scope.Scope("component"), LabelChildren, walk, inLabel: true);
        }
    }

    // Text input (4), in a label or in a legacy action row. min_length greater than max_length is accepted: no source refuses it.
    private static void ReadTextInput(JsonElement input, FormErrors scope, Walk walk, bool inLabel)
    {
        ReadRequiredCustomId(input, scope, walk);
        _ = ReadStyle(input, scope, TextInputStyles);
        if (FormValidation.ReadNullableString(input, "label", scope, out _) is { } label)
        {
            if (inLabel)
            {
                // change-log.mdx, 2025-08-25: "the label field on the Text Input is not allowed" in a label (hypothesis code and message).
                scope.Add("label", "TEXT_INPUT_COMPONENT_LABEL_NOT_ALLOWED", "This field is not allowed for a text input inside a label");
            }
            else
            {
                FormValidation.CheckLength(label, "label", 1, MaxLabelTextLength, scope);
            }
        }

        if (FormValidation.ReadNullableString(input, "value", scope, out _) is { } value)
        {
            FormValidation.CheckMaxLength(value, "value", MaxTextInputValueLength, scope);
        }

        if (FormValidation.ReadNullableString(input, "placeholder", scope, out _) is { } placeholder)
        {
            FormValidation.CheckMaxLength(placeholder, "placeholder", MaxTextInputPlaceholderLength, scope);
        }

        _ = FormValidation.ReadOptionalInteger(input, "min_length", 0, MaxTextInputValueLength, scope);
        _ = FormValidation.ReadOptionalInteger(input, "max_length", 1, MaxTextInputValueLength, scope);
        _ = FormValidation.ReadOptionalBoolean(input, "required", scope);
    }

    // File upload (19). min_values greater than max_values is accepted: no source refuses it.
    private static void ReadFileUpload(JsonElement upload, FormErrors scope, Walk walk)
    {
        ReadRequiredCustomId(upload, scope, walk);
        var min = FormValidation.ReadOptionalInteger(upload, "min_values", 0, MaxUploads, scope);
        _ = FormValidation.ReadOptionalInteger(upload, "max_values", 1, MaxUploads, scope);
        CheckRequiredMinimum(upload, scope, min, FormValidation.ReadOptionalBoolean(upload, "required", scope));
        ReadFileTypes(upload, scope);
    }

    // Radio group (21): 2 to 10 options. Several options marked default are accepted: no source refuses them.
    private static void ReadRadioGroup(JsonElement group, FormErrors scope, Walk walk)
    {
        ReadRequiredCustomId(group, scope, walk);
        _ = FormValidation.ReadOptionalBoolean(group, "required", scope);
        _ = ReadOptions(group, scope, MinRadioOptions, MaxGroupOptions, withEmoji: false, out _);
    }

    // Checkbox group (22): 1 to 10 options. Bounds and defaults that contradict each other are accepted: no source refuses them.
    private static void ReadCheckboxGroup(JsonElement group, FormErrors scope, Walk walk)
    {
        ReadRequiredCustomId(group, scope, walk);
        var min = FormValidation.ReadOptionalInteger(group, "min_values", 0, MaxGroupOptions, scope);
        _ = FormValidation.ReadOptionalInteger(group, "max_values", 1, MaxGroupOptions, scope);
        CheckRequiredMinimum(group, scope, min, FormValidation.ReadOptionalBoolean(group, "required", scope));
        _ = ReadOptions(group, scope, 1, MaxGroupOptions, withEmoji: false, out _);
    }

    private static void ReadCheckbox(JsonElement checkbox, FormErrors scope, Walk walk)
    {
        ReadRequiredCustomId(checkbox, scope, walk);
        _ = FormValidation.ReadOptionalBoolean(checkbox, "default", scope);
    }

    // reference.mdx: "min_values must be either omitted or at least 1 if required is omitted or true" (hypothesis code). A required that cannot
    // be read has its own error and does not add this one.
    private static void CheckRequiredMinimum(JsonElement component, FormErrors scope, int? min, bool? required)
    {
        if (min == 0 && (required ?? !Has(component, "required")))
        {
            scope.Add("min_values", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 1.");
        }
    }

    // default_values.K of an entity select: an object with a snowflake id and the type of entity the menu lists.
    private static void ReadDefaultValues(JsonElement defaults, int menuType, FormErrors scope)
    {
        string[] types = menuType switch
        {
            MessageComponents.UserSelect => ["user"],
            MessageComponents.RoleSelect => ["role"],
            MessageComponents.MentionableSelect => ["user", "role"],
            _ => ["channel"],
        };

        var index = 0;
        foreach (var item in defaults.EnumerateArray())
        {
            var path = $"default_values.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                scope.Add(path, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var itemScope = scope.Scope(path);
            if (!Has(item, "id"))
            {
                FormValidation.AddRequired(itemScope, "id");
            }
            else
            {
                _ = FormValidation.TryReadSnowflake(item.GetProperty("id"), "id", itemScope, out _);
            }

            if (!Has(item, "type"))
            {
                FormValidation.AddRequired(itemScope, "type");
            }
            else if (FormValidation.ReadOptionalString(item, "type", itemScope) is { } type && Array.IndexOf(types, type) < 0)
            {
                FormValidation.AddChoices(itemScope, "type", types);
            }
        }
    }

    // file_types of a file upload: at most 10 of 1 to 16 characters, each a group name or a dot-prefixed extension, each once whatever its case
    // (reference.mdx, "File Type Filtering"; hypothesis codes). A repeated value is judged only when every item is valid.
    private static void ReadFileTypes(JsonElement upload, FormErrors scope)
    {
        if (
            !FormValidation.TryReadArray(upload, "file_types", scope, out var array)
            || !FormValidation.CheckMaxCount(array.GetArrayLength(), "file_types", MaxFileTypes, scope)
        )
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var valid = true;
        var unique = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"file_types.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (item.ValueKind != JsonValueKind.String)
            {
                FormValidation.AddBadType(scope, path, "string");
                valid = false;
                continue;
            }

            var fileType = item.GetString()!;
            if (!FormValidation.CheckLength(fileType, path, 1, MaxFileTypeLength, scope))
            {
                valid = false;
            }
            else if (!IsFileType(fileType))
            {
                scope.Add(path, "FILE_TYPE_INVALID", "Value must be one of ('image', 'video', 'audio') or a dot-prefixed extension.");
                valid = false;
            }
            else if (!seen.Add(fileType))
            {
                unique = false;
            }
        }

        if (valid && !unique)
        {
            scope.Add("file_types", "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
        }
    }

    private static bool IsFileType(string value) =>
        Array.IndexOf(FileTypeGroups, value) >= 0 || (value.Length > 1 && value.StartsWith('.'));
}
