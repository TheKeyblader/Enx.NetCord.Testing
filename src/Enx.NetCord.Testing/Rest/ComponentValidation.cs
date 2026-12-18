using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// How strictly the top level of a message's <c>components</c> is judged: whether the message uses Components V2 (the <c>IS_COMPONENTS_V2</c> flag).
/// </summary>
internal enum ComponentMode
{
    /// <summary>A message without the flag: only action rows at the top level, five at most.</summary>
    Legacy,

    /// <summary>A message with <c>IS_COMPONENTS_V2</c>: the top-level types of V2, and 40 components in total.</summary>
    V2,
}

/// <summary>
/// The structure check of the <c>components</c> of a message, shared by every route that sends or edits one (message create and edit, the
/// callback types 4, 5 and 7, the followups and <c>@original</c>): a single reader, so the routes cannot drift apart (M2-05B). It reads no state
/// and adds field errors to a <see cref="FormErrors"/> at <c>components.N.components.M.custom_id</c> and the like; the caller then answers
/// <c>50035</c> as for any other field.
/// </summary>
/// <remarks>
/// <para>
/// Judged: the top level (legacy: action rows only, five at most; V2: the types of the spec, 40 components in all), the content of an action row
/// (one to five buttons, or one select menu), the fields of types 1 to 8 (bounds, required fields by button style, <c>custom_id</c> unique in the
/// message) and, without detail, the nesting of V2 containers and sections. The codes of the bounds are the ones Discord uses for strings,
/// integers and arrays (<c>BASE_TYPE_BAD_LENGTH</c>, <c>BASE_TYPE_MAX_LENGTH</c>, <c>NUMBER_TYPE_MIN</c>…); the codes that no source gives
/// (<c>UNION_TYPE_CHOICES</c>, <c>COMPONENT_LAYOUT_WIDTH_EXCEEDED</c>…) are hypotheses listed in <c>docs/technical/rest-validation.md</c>.
/// </para>
/// <para>
/// Not judged (M2-06): the fields of the V2 types 11 to 14 and 17 beyond their <c>id</c> and nesting, <c>content</c> and <c>embeds</c> next to
/// <c>IS_COMPONENTS_V2</c>, the options of a string select against <c>min_values</c> and <c>max_values</c>, duplicate option values.
/// </para>
/// </remarks>
internal static class ComponentValidation
{
    /// <summary>The <c>IS_COMPONENTS_V2</c> message flag, <c>1 &lt;&lt; 15</c>.</summary>
    internal const int ComponentsV2Flag = MessageComponents.ComponentsV2Flag;

    /// <summary>The maximum number of top-level components, and of components in all for a V2 message.</summary>
    internal const int MaxComponents = MessageComponents.MaxComponents;

    /// <summary>The maximum number of action rows of a legacy message.</summary>
    internal const int MaxActionRows = MessageComponents.MaxActionRows;

    private const int MaxChildrenOfRow = 5;
    private const int MaxIdLength = 100;
    private const int MaxLabelLength = 80;
    private const int MaxUrlLength = 512;
    private const int MaxPlaceholderLength = 150;
    private const int MaxSelectValues = 25;
    private const int MaxOptionTextLength = 100;
    private const int MaxEmojiNameLength = 32;
    private const int MaxTextDisplayLength = 4000;
    private const int MaxSectionTexts = 3;

    private const int ActionRow = 1;
    private const int Button = 2;
    private const int StringSelect = 3;
    private const int Section = 9;
    private const int TextDisplay = 10;
    private const int Thumbnail = 11;
    private const int Container = 17;

    private static readonly int[] LegacyTopLevel = MessageComponents.LegacyTopLevel;
    private static readonly int[] V2TopLevel = MessageComponents.V2TopLevel;
    private static readonly int[] RowChildren = [2, 3, 5, 6, 7, 8];
    private static readonly int[] ContainerChildren = [1, 9, 10, 12, 13, 14];
    private static readonly int[] SectionChildren = [TextDisplay];
    private static readonly int[] SectionAccessories = [Button, Thumbnail];
    private static readonly int[] ButtonStyles = [1, 2, 3, 4, 5, 6];

    /// <summary>Gets the mode of a message from the <c>flags</c> a request sent.</summary>
    /// <param name="flags">The <c>flags</c> of the request, or <see langword="null"/> when absent.</param>
    /// <param name="creating">Whether the request creates the message (create, callback 4 and 5, followup) rather than edits it.</param>
    /// <returns><see cref="ComponentMode.V2"/> with the flag; otherwise <see cref="ComponentMode.Legacy"/> for a new message, and
    /// <see langword="null"/> for an edit: the stored flag, which cannot be removed, decides, phase 1 does not read the state, and the state
    /// judges the top level (<see cref="MessageComponents.CheckTopLevel"/>, <see cref="AddTopLevelRefusal"/>).</returns>
    internal static ComponentMode? ModeOf(int? flags, bool creating)
        => flags is { } value && (value & ComponentsV2Flag) != 0
            ? ComponentMode.V2
            : creating ? ComponentMode.Legacy : null;

    /// <summary>
    /// Adds the errors of a top level the state refused (<see cref="MessageComponents.CheckTopLevel"/>): the same ones, at the same paths, as phase 1
    /// adds for the mode the message turned out to have.
    /// </summary>
    /// <param name="errors">The collector, already scoped to the object that holds <paramref name="name"/> (<c>data</c> for a callback).</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="refusal">The refusal.</param>
    internal static void AddTopLevelRefusal(FormErrors errors, string name, ComponentsRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (refusal.Count > 0)
        {
            FormValidation.CheckMaxCount(refusal.Count, name, refusal.Max, errors);
        }

        foreach (var index in refusal.NotAllowedIndexes)
        {
            AddNotAllowedType(errors.Scope($"{name}.{index.ToString(CultureInfo.InvariantCulture)}"), refusal.IsV2 ? V2TopLevel : LegacyTopLevel);
        }
    }

    private static void AddNotAllowedType(FormErrors scope, int[] allowed)
        => scope.Add("type", "UNION_TYPE_CHOICES", $"Value of field \"type\" must be one of {FormValidation.FormatChoices(allowed)}.");

    /// <summary>
    /// Reads the <c>components</c> property of a message body: it must be an array of at most 40 items (<c>BASE_TYPE_BAD_TYPE</c>,
    /// <c>BASE_TYPE_MAX_LENGTH</c>), each judged by the structure rules, then returns it normalized as Discord answers it
    /// (<see cref="MessageComponents.Normalize"/>).
    /// </summary>
    /// <param name="root">The message object (the body, or <c>data</c> of a callback).</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="mode">
    /// How the top level is judged; <see langword="null"/> for an edit that does not send <c>flags</c>: the structure of every component is read,
    /// but neither the size nor the type of the top level is judged (a top-level component of a type the V2 list does not name is not read);
    /// the state does, with the stored flag and the list of the real mode.
    /// </param>
    /// <param name="errors">The collector.</param>
    /// <param name="array">The array as sent when it is one; it belongs to the caller's document.</param>
    /// <returns>The normalized components, or <see langword="null"/> when the property is absent, <c>null</c> or not an array (an error was then added).</returns>
    internal static JsonElement? ReadMessageComponents(JsonElement root, string name, ComponentMode? mode, FormErrors errors, out JsonElement array)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!FormValidation.TryReadArray(root, name, errors, out array))
        {
            return null;
        }

        var count = array.GetArrayLength();
        if (!FormValidation.CheckMaxCount(count, name, MaxComponents, errors))
        {
            return MessageComponents.Normalize(array);
        }

        if (mode == ComponentMode.Legacy)
        {
            FormValidation.CheckMaxCount(count, name, MaxActionRows, errors);
        }

        var state = new Walk(mode == ComponentMode.Legacy ? LegacyTopLevel : V2TopLevel);
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            // Without a mode the type of a top-level component is the state's to judge, with the list of the message's real mode: a type
            // that no mode allows there is left unread here rather than refused with the list of the wrong one.
            Read(item, errors.Scope($"{name}.{index.ToString(CultureInfo.InvariantCulture)}"), state.TopLevel, state, reportDisallowedType: mode is not null);
            index++;
        }

        if (mode == ComponentMode.V2)
        {
            FormValidation.CheckMaxCount(state.Total, name, MaxComponents, errors);
        }

        return MessageComponents.Normalize(array);
    }

    // The state of one walk over the components of a message.
    private sealed class Walk(int[] topLevel)
    {
        public int[] TopLevel { get; } = topLevel;

        public int Total { get; set; }

        public HashSet<string> CustomIds { get; } = new(StringComparer.Ordinal);
    }

    // Reads one component of a position that accepts the types in allowed. Returns its type, or null when it could not be read or is not allowed there.
    private static int? Read(JsonElement item, FormErrors scope, int[] allowed, Walk walk, bool reportDisallowedType = true)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
            return null;
        }

        var type = ReadType(item, scope, allowed, reportDisallowedType);
        if (type is not { } known)
        {
            return null;
        }

        walk.Total++;
        _ = FormValidation.ReadOptionalInteger(item, "id", 0, int.MaxValue, scope);
        switch (known)
        {
            case ActionRow:
                ReadRow(item, scope, walk);
                break;
            case Button:
                ReadButton(item, scope, walk);
                break;
            case Section:
                ReadSection(item, scope, walk);
                break;
            case TextDisplay:
                ReadTextDisplay(item, scope);
                break;
            case Container:
                ReadContainer(item, scope, walk);
                break;
            case StringSelect or 5 or 6 or 7 or 8:
                ReadSelect(item, scope, known, walk);
                break;
        }

        return known;
    }

    private static int? ReadType(JsonElement item, FormErrors scope, int[] allowed, bool reportDisallowedType)
    {
        if (!item.TryGetProperty("type", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(scope, "type");
            return null;
        }

        var type = FormValidation.ReadOptionalInteger(item, "type", int.MinValue, int.MaxValue, scope);
        if (type is not { } value)
        {
            return null;
        }

        if (Array.IndexOf(allowed, value) < 0)
        {
            if (reportDisallowedType)
            {
                AddNotAllowedType(scope, allowed);
            }

            return null;
        }

        return value;
    }

    private static void ReadRow(JsonElement row, FormErrors scope, Walk walk)
    {
        if (!TryReadChildren(row, "components", 1, MaxChildrenOfRow, scope, out var children))
        {
            return;
        }

        var width = 0;
        var checkWidth = children.GetArrayLength() <= MaxChildrenOfRow;
        var index = 0;
        foreach (var child in children.EnumerateArray())
        {
            var childScope = scope.Scope($"components.{index.ToString(CultureInfo.InvariantCulture)}");
            var type = Read(child, childScope, RowChildren, walk);

            // A select menu is as wide as the whole row, a button a fifth of it.
            if (checkWidth && type is { } read)
            {
                width += read == Button ? 1 : MaxChildrenOfRow;
                if (width > MaxChildrenOfRow)
                {
                    childScope.Add(string.Empty, "COMPONENT_LAYOUT_WIDTH_EXCEEDED", "The specified component exceeds the maximum width");
                    width -= read == Button ? 1 : MaxChildrenOfRow;
                }
            }

            index++;
        }
    }

    private static void ReadButton(JsonElement button, FormErrors scope, Walk walk)
    {
        var style = ReadStyle(button, scope);
        var customId = FormValidation.ReadNullableString(button, "custom_id", scope, out _);
        var label = FormValidation.ReadNullableString(button, "label", scope, out _);
        var url = FormValidation.ReadNullableString(button, "url", scope, out _);
        var hasSku = Has(button, "sku_id");
        if (hasSku)
        {
            _ = FormValidation.TryReadSnowflake(button.GetProperty("sku_id"), "sku_id", scope, out _);
        }

        _ = FormValidation.ReadOptionalBoolean(button, "disabled", scope);
        var hasEmoji = Has(button, "emoji");
        ReadEmoji(button, scope);

        if (customId is not null)
        {
            ReadCustomId(customId, scope, walk);
        }

        if (label is not null)
        {
            FormValidation.CheckMaxLength(label, "label", MaxLabelLength, scope);
        }

        if (url is not null)
        {
            ReadUrl(url, scope);
        }

        switch (style)
        {
            case 1 or 2 or 3 or 4:
                RequireCustomId(customId, scope);
                Forbid(scope, "url", url is not null);
                Forbid(scope, "sku_id", hasSku);
                break;
            case 5:
                if (url is null && !Has(button, "url"))
                {
                    FormValidation.AddRequired(scope, "url");
                }

                Forbid(scope, "custom_id", customId is not null);
                Forbid(scope, "sku_id", hasSku);
                break;
            case 6:
                if (!hasSku)
                {
                    FormValidation.AddRequired(scope, "sku_id");
                }

                Forbid(scope, "custom_id", customId is not null);
                Forbid(scope, "label", label is not null);
                Forbid(scope, "url", url is not null);
                Forbid(scope, "emoji", hasEmoji);
                break;
        }
    }

    private static int? ReadStyle(JsonElement button, FormErrors scope)
    {
        if (!Has(button, "style"))
        {
            FormValidation.AddRequired(scope, "style");
            return null;
        }

        return FormValidation.ReadEnumeration(button, "style", ButtonStyles, scope);
    }

    private static void ReadSelect(JsonElement select, FormErrors scope, int type, Walk walk)
    {
        var customId = FormValidation.ReadNullableString(select, "custom_id", scope, out _);
        if (customId is null)
        {
            if (!Has(select, "custom_id"))
            {
                FormValidation.AddRequired(scope, "custom_id");
            }
        }
        else
        {
            ReadCustomId(customId, scope, walk);
        }

        var placeholder = FormValidation.ReadNullableString(select, "placeholder", scope, out _);
        if (placeholder is not null)
        {
            FormValidation.CheckMaxLength(placeholder, "placeholder", MaxPlaceholderLength, scope);
        }

        var min = FormValidation.ReadOptionalInteger(select, "min_values", 0, MaxSelectValues, scope);
        var max = FormValidation.ReadOptionalInteger(select, "max_values", 1, MaxSelectValues, scope);
        if (min is { } low && max is { } high && low > high)
        {
            scope.Add("min_values", "SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES", "min_values cannot be greater than max_values");
        }

        _ = FormValidation.ReadOptionalBoolean(select, "disabled", scope);
        _ = FormValidation.ReadOptionalBoolean(select, "required", scope);

        if (type == StringSelect)
        {
            ReadOptions(select, scope);
            return;
        }

        if (FormValidation.TryReadArray(select, "default_values", scope, out var defaults))
        {
            FormValidation.CheckMaxCount(defaults.GetArrayLength(), "default_values", MaxSelectValues, scope);
        }

        if (type == 8)
        {
            _ = FormValidation.TryReadArray(select, "channel_types", scope, out _);
        }
    }

    private static void ReadOptions(JsonElement select, FormErrors scope)
    {
        if (!Has(select, "options"))
        {
            FormValidation.AddRequired(scope, "options");
            return;
        }

        if (!TryReadChildren(select, "options", 1, MaxSelectValues, scope, out var options))
        {
            return;
        }

        var index = 0;
        foreach (var option in options.EnumerateArray())
        {
            var path = $"options.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (option.ValueKind != JsonValueKind.Object)
            {
                scope.Add(path, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var optionScope = scope.Scope(path);
            ReadRequiredText(option, "label", MaxOptionTextLength, optionScope);
            ReadRequiredText(option, "value", MaxOptionTextLength, optionScope);
            var description = FormValidation.ReadNullableString(option, "description", optionScope, out _);
            if (description is not null)
            {
                FormValidation.CheckMaxLength(description, "description", MaxOptionTextLength, optionScope);
            }

            _ = FormValidation.ReadOptionalBoolean(option, "default", optionScope);
            ReadEmoji(option, optionScope);
        }
    }

    private static void ReadSection(JsonElement section, FormErrors scope, Walk walk)
    {
        if (TryReadChildren(section, "components", 1, MaxSectionTexts, scope, out var children))
        {
            ReadChildren(children, scope, SectionChildren, walk);
        }

        if (!Has(section, "accessory"))
        {
            FormValidation.AddRequired(scope, "accessory");
        }
        else
        {
            Read(section.GetProperty("accessory"), scope.Scope("accessory"), SectionAccessories, walk);
        }
    }

    private static void ReadContainer(JsonElement container, FormErrors scope, Walk walk)
    {
        if (TryReadChildren(container, "components", 1, MaxComponents, scope, out var children))
        {
            ReadChildren(children, scope, ContainerChildren, walk);
        }

        _ = FormValidation.ReadOptionalInteger(container, "accent_color", 0, 0xFFFFFF, scope);
        _ = FormValidation.ReadOptionalBoolean(container, "spoiler", scope);
    }

    private static void ReadTextDisplay(JsonElement text, FormErrors scope)
    {
        if (!Has(text, "content"))
        {
            FormValidation.AddRequired(scope, "content");
            return;
        }

        var content = FormValidation.ReadOptionalString(text, "content", scope);
        if (content is not null)
        {
            FormValidation.CheckLength(content, "content", 1, MaxTextDisplayLength, scope);
        }
    }

    private static void ReadChildren(JsonElement children, FormErrors scope, int[] allowed, Walk walk)
    {
        var index = 0;
        foreach (var child in children.EnumerateArray())
        {
            Read(child, scope.Scope($"components.{index.ToString(CultureInfo.InvariantCulture)}"), allowed, walk);
            index++;
        }
    }

    // A required array of a component (children, options): absent or null is required, not an array is a bad type, and a count out of range is a bad length.
    private static bool TryReadChildren(JsonElement parent, string name, int min, int max, FormErrors scope, out JsonElement array)
    {
        if (!FormValidation.TryReadArray(parent, name, scope, out array))
        {
            if (!Has(parent, name))
            {
                FormValidation.AddRequired(scope, name);
            }

            return false;
        }

        var count = array.GetArrayLength();
        if (count < min || count > max)
        {
            scope.Add(name, "BASE_TYPE_BAD_LENGTH", $"Must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)} in length.");
            return false;
        }

        return true;
    }

    private static void ReadRequiredText(JsonElement parent, string name, int max, FormErrors scope)
    {
        if (!Has(parent, name))
        {
            FormValidation.AddRequired(scope, name);
            return;
        }

        var text = FormValidation.ReadOptionalString(parent, name, scope);
        if (text is not null)
        {
            FormValidation.CheckLength(text, name, 1, max, scope);
        }
    }

    // custom_id of a component that has one: 1 to 100 characters, and unique in the message (every depth, V2 containers and sections included).
    private static void ReadCustomId(string customId, FormErrors scope, Walk walk)
    {
        if (!FormValidation.CheckLength(customId, "custom_id", 1, MaxIdLength, scope))
        {
            return;
        }

        if (!walk.CustomIds.Add(customId))
        {
            scope.Add("custom_id", "COMPONENT_CUSTOM_ID_DUPLICATED", "Component custom id cannot be duplicated");
        }
    }

    private static void RequireCustomId(string? customId, FormErrors scope)
    {
        if (customId is null)
        {
            FormValidation.AddRequired(scope, "custom_id");
        }
    }

    private static void Forbid(FormErrors scope, string field, bool present)
    {
        if (present)
        {
            scope.Add(field, "BUTTON_COMPONENT_FIELD_NOT_ALLOWED", "This field is not allowed for this style of button");
        }
    }

    private static void ReadUrl(string url, FormErrors scope)
    {
        if (!FormValidation.CheckMaxLength(url, "url", MaxUrlLength, scope))
        {
            return;
        }

        // A path such as "/path" is an absolute file URI on Linux: only a URL that spells its scheme is well formed, on every platform.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !url.StartsWith(uri.Scheme + ":", StringComparison.OrdinalIgnoreCase))
        {
            scope.Add("url", "URL_TYPE_INVALID_URL", "Not a well formed URL.");
        }
        else if (uri.Scheme is not ("http" or "https" or "discord"))
        {
            scope.Add("url", "BUTTON_COMPONENT_INVALID_URL", $"Scheme \"{uri.Scheme}\" is not supported. Scheme must be one of ('http', 'https', 'discord').");
        }
    }

    private static void ReadEmoji(JsonElement parent, FormErrors scope)
    {
        if (!FormValidation.TryReadObject(parent, "emoji", scope, out var emoji))
        {
            return;
        }

        var emojiScope = scope.Scope("emoji");
        if (!Has(emoji, "name"))
        {
            FormValidation.AddRequired(emojiScope, "name");
        }
        else if (FormValidation.ReadOptionalString(emoji, "name", emojiScope) is { } name)
        {
            FormValidation.CheckMaxLength(name, "name", MaxEmojiNameLength, emojiScope);
        }

        if (Has(emoji, "id"))
        {
            _ = FormValidation.TryReadSnowflake(emoji.GetProperty("id"), "id", emojiScope, out _);
        }
    }

    // Whether a property is present and not null.
    private static bool Has(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
}
