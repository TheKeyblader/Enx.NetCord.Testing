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
/// <c>50035</c> as for any other field. The components of a modal have their own entry point, <see cref="ReadModalComponents"/>.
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
/// Also judged (M2-06): the fields of the V2 types 11 to 14 and 17 (media items, gallery size, separator spacing, file references), the
/// uniqueness of the component <c>id</c>, the options of a string select against <c>max_values</c> and duplicate option values, the
/// <c>default_values</c> of an entity select (their number against <c>min_values</c>/<c>max_values</c>, and the <c>id</c> and <c>type</c> of each),
/// and, when a message is created as Components V2, the legacy fields next to it (<see cref="CheckLegacyFields"/>).
/// </para>
/// <para>
/// Also judged (M2-06B): the <c>channel_types</c> of a channel select (the channel types, each once), the options of a string select marked
/// <c>default</c> against <c>max_values</c>, the 4000-character total of all the text displays of a Components V2 message (an edit that does not send
/// <c>flags</c> is judged by the state, <see cref="MessageComponents.CheckTopLevel"/>) and <c>shared_client_theme</c> next to <c>IS_COMPONENTS_V2</c>.
/// </para>
/// </remarks>
internal static partial class ComponentValidation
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
    private const int MaxMediaUrlLength = 2048;
    private const int MaxMediaDescriptionLength = 1024;
    private const int MaxGalleryItems = 10;

    private const int ActionRow = 1;
    private const int Button = 2;
    private const int StringSelect = 3;
    private const int Section = 9;
    private const int TextDisplay = 10;
    private const int Thumbnail = 11;
    private const int MediaGallery = 12;
    private const int File = 13;
    private const int Separator = 14;
    private const int Container = 17;

    private static readonly int[] LegacyTopLevel = MessageComponents.LegacyTopLevel;
    private static readonly int[] V2TopLevel = MessageComponents.V2TopLevel;
    private static readonly int[] RowChildren = [2, 3, 5, 6, 7, 8];
    private static readonly int[] ContainerChildren = [1, 9, 10, 12, 13, 14];
    private static readonly int[] SectionChildren = [TextDisplay];
    private static readonly int[] SectionAccessories = [Button, Thumbnail];
    private static readonly int[] ButtonStyles = [1, 2, 3, 4, 5, 6];
    private static readonly int[] ThumbnailSizes = [0, 1, 2, 3, 4];
    private static readonly int[] SeparatorSpacings = [1, 2];

    /// <summary>Gets the mode of a message from the <c>flags</c> a request sent.</summary>
    /// <param name="flags">The <c>flags</c> of the request, or <see langword="null"/> when absent.</param>
    /// <param name="creating">Whether the request creates the message (create, callback 4 and 5, followup) rather than edits it.</param>
    /// <returns><see cref="ComponentMode.V2"/> with the flag; otherwise <see cref="ComponentMode.Legacy"/> for a new message, and
    /// <see langword="null"/> for an edit: the stored flag, which cannot be removed, decides, phase 1 does not read the state, and the state
    /// judges the top level (<see cref="MessageComponents.CheckTopLevel"/>, <see cref="AddTopLevelRefusal"/>).</returns>
    internal static ComponentMode? ModeOf(int? flags, bool creating) =>
        flags is { } value && (value & ComponentsV2Flag) != 0 ? ComponentMode.V2
        : creating ? ComponentMode.Legacy
        : null;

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
            AddNotAllowedType(
                errors.Scope($"{name}.{index.ToString(CultureInfo.InvariantCulture)}"),
                refusal.IsV2 ? V2TopLevel : LegacyTopLevel
            );
        }

        if (refusal.TextLength > 0)
        {
            FormValidation.CheckMaxCount(refusal.TextLength, name, MessageComponents.MaxTextLength, errors);
        }

        foreach (var field in refusal.LegacyFields)
        {
            AddLegacyField(errors, field);
        }
    }

    /// <summary>
    /// Checks that a message created as Components V2 carries none of the legacy fields: <c>content</c>, <c>embeds</c>, <c>sticker_ids</c> and <c>poll</c>
    /// "will fail with a 400 BAD REQUEST response" (<c>message.mdx</c>, Create Message, <c>flags</c>). An edit is judged by the state with the stored
    /// message (<see cref="MessageComponents.CheckEdited"/>), so only two things it sends are judged here: the <c>sticker_ids</c> of an edit through
    /// the channel, which no edit stores, and the <c>poll</c> of an edit through a token, even one that would ignore it.
    /// </summary>
    /// <param name="errors">The collector, scoped to the object that holds the fields (<c>data</c> for a callback).</param>
    /// <param name="mode">The mode <see cref="ModeOf"/> gave; nothing is checked unless it is <see cref="ComponentMode.V2"/>.</param>
    /// <param name="hasContent">Whether <c>content</c> is a non-empty string.</param>
    /// <param name="hasEmbeds">Whether <c>embeds</c> holds at least one embed.</param>
    /// <param name="hasStickers">Whether <c>sticker_ids</c> holds at least one ID.</param>
    /// <param name="hasPoll">Whether <c>poll</c> is an object.</param>
    /// <param name="hasSharedTheme">Whether <c>shared_client_theme</c> is an object (only the route of a channel has it).</param>
    internal static void CheckLegacyFields(
        FormErrors errors,
        ComponentMode? mode,
        bool hasContent,
        bool hasEmbeds,
        bool hasStickers,
        bool hasPoll,
        bool hasSharedTheme = false
    )
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (mode != ComponentMode.V2)
        {
            return;
        }

        if (hasContent)
        {
            AddLegacyField(errors, "content");
        }

        if (hasEmbeds)
        {
            AddLegacyField(errors, "embeds");
        }

        if (hasStickers)
        {
            AddLegacyField(errors, "sticker_ids");
        }

        if (hasPoll)
        {
            AddLegacyField(errors, "poll");
        }

        if (hasSharedTheme)
        {
            AddLegacyField(errors, "shared_client_theme");
        }
    }

    private static void AddLegacyField(FormErrors errors, string field) =>
        errors.Add(
            field,
            "MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2",
            $"The field \"{field}\" cannot be used in a message with the IS_COMPONENTS_V2 flag."
        );

    private static void AddNotAllowedType(FormErrors scope, int[] allowed) =>
        scope.Add("type", "UNION_TYPE_CHOICES", $"Value of field \"type\" must be one of {FormValidation.FormatChoices(allowed)}.");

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
    internal static JsonElement? ReadMessageComponents(
        JsonElement root,
        string name,
        ComponentMode? mode,
        FormErrors errors,
        out JsonElement array
    )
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
            Read(
                item,
                errors.Scope($"{name}.{index.ToString(CultureInfo.InvariantCulture)}"),
                state.TopLevel,
                state,
                reportDisallowedType: mode is not null
            );
            index++;
        }

        if (mode == ComponentMode.V2)
        {
            FormValidation.CheckMaxCount(state.Total, name, MaxComponents, errors);

            CheckTextTotal(array, name, state, errors);
        }

        return MessageComponents.Normalize(array);
    }

    // "The character count of all text display components in a message or modal may total up to 4000 characters" (reference.mdx, Text Display);
    // the one function the state uses for an edit (hypothesis code and path: UR-098). A text refused for its own length is not counted again.
    private static void CheckTextTotal(JsonElement array, string name, Walk walk, FormErrors errors)
    {
        if (!walk.TextRefused)
        {
            FormValidation.CheckMaxCount(MessageComponents.TextLengthOf(array), name, MessageComponents.MaxTextLength, errors);
        }
    }

    // The state of one walk over the components of a message or of a modal.
    private sealed class Walk(int[] topLevel, bool isModal = false)
    {
        public int[] TopLevel { get; } = topLevel;

        // A modal judges a few rules a message does not have, and takes text inputs, not buttons and menus, in an action row.
        public bool IsModal { get; } = isModal;

        public int[] RowTypes => IsModal ? ModalRowChildren : RowChildren;

        public int Total { get; set; }

        // Whether a text display was refused for the length of its own content (1 to 4000).
        public bool TextRefused { get; set; }

        public HashSet<string> CustomIds { get; } = new(StringComparer.Ordinal);

        public HashSet<int> Ids { get; } = [];
    }

    // Reads one component of a position that accepts the types in allowed. Returns its type, or null when it could not be read or is not allowed there.
    private static int? Read(
        JsonElement item,
        FormErrors scope,
        int[] allowed,
        Walk walk,
        bool reportDisallowedType = true,
        bool inLabel = false
    )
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

        // The id is unique within the message (reference.mdx); 0 is "none", which Discord generates (the hypothesis code: UR-098).
        if (FormValidation.ReadOptionalInteger(item, "id", 0, int.MaxValue, scope) is { } id and > 0 && !walk.Ids.Add(id))
        {
            scope.Add("id", "COMPONENT_ID_DUPLICATED", "Component id cannot be duplicated");
        }

        switch (known)
        {
            case Thumbnail:
                ReadThumbnail(item, scope);
                break;
            case MediaGallery:
                ReadMediaGallery(item, scope);
                break;
            case File:
                ReadFile(item, scope);
                break;
            case Separator:
                ReadSeparator(item, scope);
                break;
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
                ReadTextDisplay(item, scope, walk);
                break;
            case Container:
                ReadContainer(item, scope, walk);
                break;
            case StringSelect or 5 or 6 or 7 or 8:
                ReadSelect(item, scope, known, walk);
                break;

            // The types below are only reachable in a modal: no position of a message allows them.
            case MessageComponents.TextInput:
                ReadTextInput(item, scope, walk, inLabel);
                break;
            case MessageComponents.Label:
                ReadLabel(item, scope, walk);
                break;
            case MessageComponents.FileUpload:
                ReadFileUpload(item, scope, walk);
                break;
            case MessageComponents.RadioGroup:
                ReadRadioGroup(item, scope, walk);
                break;
            case MessageComponents.CheckboxGroup:
                ReadCheckboxGroup(item, scope, walk);
                break;
            case MessageComponents.Checkbox:
                ReadCheckbox(item, scope, walk);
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

        // A row of a modal holds one to five text inputs, whatever their width.
        var width = 0;
        var checkWidth = !walk.IsModal && children.GetArrayLength() <= MaxChildrenOfRow;
        var index = 0;
        foreach (var child in children.EnumerateArray())
        {
            var childScope = scope.Scope($"components.{index.ToString(CultureInfo.InvariantCulture)}");
            var type = Read(child, childScope, walk.RowTypes, walk);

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
        var style = ReadStyle(button, scope, ButtonStyles);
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

    // The required style of a button or of a text input.
    private static int? ReadStyle(JsonElement component, FormErrors scope, ReadOnlySpan<int> styles)
    {
        if (!Has(component, "style"))
        {
            FormValidation.AddRequired(scope, "style");
            return null;
        }

        return FormValidation.ReadEnumeration(component, "style", styles, scope);
    }

    // The custom_id of a component that cannot do without one.
    private static void ReadRequiredCustomId(JsonElement component, FormErrors scope, Walk walk)
    {
        var customId = FormValidation.ReadNullableString(component, "custom_id", scope, out _);
        if (customId is not null)
        {
            ReadCustomId(customId, scope, walk);
        }
        else if (!Has(component, "custom_id"))
        {
            FormValidation.AddRequired(scope, "custom_id");
        }
    }

    private static void ReadSelect(JsonElement select, FormErrors scope, int type, Walk walk)
    {
        ReadRequiredCustomId(select, scope, walk);

        var placeholder = FormValidation.ReadNullableString(select, "placeholder", scope, out _);
        if (placeholder is not null)
        {
            FormValidation.CheckMaxLength(placeholder, "placeholder", MaxPlaceholderLength, scope);
        }

        var min = FormValidation.ReadOptionalInteger(select, "min_values", 0, MaxSelectValues, scope);
        var max = FormValidation.ReadOptionalInteger(select, "max_values", 1, MaxSelectValues, scope);

        // Both bounds default to 1 (reference.mdx); a bound that was refused is null here and not judged again.
        var floor = min ?? (Has(select, "min_values") ? null : 1);
        var ceiling = max ?? (Has(select, "max_values") ? null : 1);
        if (floor > ceiling)
        {
            scope.Add("min_values", "SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES", "min_values cannot be greater than max_values");
        }

        var disabled = FormValidation.ReadOptionalBoolean(select, "disabled", scope);
        var required = FormValidation.ReadOptionalBoolean(select, "required", scope);
        if (walk.IsModal)
        {
            // reference.mdx: "Using disabled in a modal will result in an error" (hypothesis code and message).
            if (disabled == true)
            {
                scope.Add("disabled", "SELECT_COMPONENT_DISABLED_NOT_ALLOWED", "A component in a modal cannot be disabled");
            }

            CheckRequiredMinimum(select, scope, min, required);
        }

        if (type == StringSelect)
        {
            var optionCount = ReadOptions(select, scope, 1, MaxSelectValues, withEmoji: true, out var defaultCount);
            if (max is { } most && optionCount is { } available && most > available)
            {
                scope.Add(
                    "max_values",
                    "SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS",
                    "max_values cannot be greater than the number of options"
                );
            }

            // The options shown as selected cannot outnumber what the menu lets a user choose (hypothesis code and path: UR-098).
            if (defaultCount > ceiling)
            {
                scope.Add(
                    "options",
                    "SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE",
                    "Number of default options cannot be greater than max_values"
                );
            }

            return;
        }

        if (
            FormValidation.TryReadArray(select, "default_values", scope, out var defaults)
            && FormValidation.CheckMaxCount(defaults.GetArrayLength(), "default_values", MaxSelectValues, scope)
            && defaults.GetArrayLength() > 0
        )
        {
            // "Number of default values must be in the range defined by min_values and max_values" (reference.mdx).
            var count = defaults.GetArrayLength();
            if (count < floor || count > ceiling)
            {
                scope.Add(
                    "default_values",
                    "SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE",
                    "Number of default values must be in the range defined by min_values and max_values"
                );
            }

            ReadDefaultValues(defaults, type, scope);
        }

        if (type == 8)
        {
            ReadChannelTypes(select, scope);
        }
    }

    // channel_types of a channel select: an array of the ChannelTypes enumeration (a $ref, the one a channel's `type` is checked against, 6, 17, 20 and 21
    // included: FormValidation.ChannelTypeEnumeration; read as int32, then ENUM_TYPE_COERCE), each once (uniqueItems). A repeated value is judged
    // only when every item is valid.
    private static void ReadChannelTypes(JsonElement select, FormErrors scope)
    {
        if (!FormValidation.TryReadArray(select, "channel_types", scope, out var array))
        {
            return;
        }

        var seen = new HashSet<int>();
        var valid = true;
        var unique = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var value = FormValidation.ReadEnumerationValue(
                item,
                $"channel_types.{index.ToString(CultureInfo.InvariantCulture)}",
                FormValidation.ChannelTypeEnumeration,
                scope
            );
            index++;
            if (value is not { } known)
            {
                valid = false;
            }
            else if (!seen.Add(known))
            {
                unique = false;
            }
        }

        if (valid && !unique)
        {
            scope.Add("channel_types", "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
        }
    }

    // Reads the options of a string select, a radio group or a checkbox group, min to max of them (only those of a string select have an emoji);
    // returns their number when the array is valid, otherwise null. defaultCount is the number of options marked default, whether or not the
    // rest of the array is valid.
    private static int? ReadOptions(JsonElement component, FormErrors scope, int min, int max, bool withEmoji, out int defaultCount)
    {
        defaultCount = 0;
        if (!TryReadChildren(component, "options", min, max, scope, out var options))
        {
            return null;
        }

        var values = new HashSet<string>(StringComparer.Ordinal);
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

            // Two options with the same value cannot be told apart in the interaction (hypothesis code, UR-098): the second one is refused.
            if (option.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String && !values.Add(value.GetString()!))
            {
                optionScope.Add("value", "SELECT_COMPONENT_OPTION_VALUE_DUPLICATED", "Select option values must be unique");
            }

            var description = FormValidation.ReadNullableString(option, "description", optionScope, out _);
            if (description is not null)
            {
                FormValidation.CheckMaxLength(description, "description", MaxOptionTextLength, optionScope);
            }

            if (FormValidation.ReadOptionalBoolean(option, "default", optionScope) == true)
            {
                defaultCount++;
            }

            if (withEmoji)
            {
                ReadEmoji(option, optionScope);
            }
        }

        return options.GetArrayLength();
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

    private static void ReadTextDisplay(JsonElement text, FormErrors scope, Walk walk)
    {
        if (!Has(text, "content"))
        {
            FormValidation.AddRequired(scope, "content");
            return;
        }

        var content = FormValidation.ReadOptionalString(text, "content", scope);
        if (content is not null && !FormValidation.CheckLength(content, "content", 1, MaxTextDisplayLength, scope))
        {
            walk.TextRefused = true;
        }
    }

    // Thumbnail (11): media required, description 1-1024 (or null), spoiler, size 0-4 (a request field of the docs; not echoed, the response schema lacks it).
    private static void ReadThumbnail(JsonElement thumbnail, FormErrors scope)
    {
        ReadMedia(thumbnail, "media", scope, attachmentOnly: false);
        ReadMediaDescription(thumbnail, scope);
        _ = FormValidation.ReadOptionalBoolean(thumbnail, "spoiler", scope);
        _ = FormValidation.ReadEnumeration(thumbnail, "size", ThumbnailSizes, scope);
    }

    // Media gallery (12): 1 to 10 items, each a media (required), a description (1-1024 or null) and a spoiler.
    private static void ReadMediaGallery(JsonElement gallery, FormErrors scope)
    {
        if (!TryReadChildren(gallery, "items", 1, MaxGalleryItems, scope, out var items))
        {
            return;
        }

        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            var path = $"items.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                scope.Add(path, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var itemScope = scope.Scope(path);
            ReadMedia(item, "media", itemScope, attachmentOnly: false);
            ReadMediaDescription(item, itemScope);
            _ = FormValidation.ReadOptionalBoolean(item, "spoiler", itemScope);
        }
    }

    // File (13): file required and only an attachment:// reference ("only supports"), spoiler. name and size are given by the API and ignored.
    private static void ReadFile(JsonElement file, FormErrors scope)
    {
        ReadMedia(file, "file", scope, attachmentOnly: true);
        _ = FormValidation.ReadOptionalBoolean(file, "spoiler", scope);
    }

    // Separator (14): divider (boolean) and spacing (1 small, 2 large).
    private static void ReadSeparator(JsonElement separator, FormErrors scope)
    {
        _ = FormValidation.ReadOptionalBoolean(separator, "divider", scope);
        _ = FormValidation.ReadEnumeration(separator, "spacing", SeparatorSpacings, scope);
    }

    // An unfurled media item (UnfurledMediaRequest): an object with a required url of at most 2048 characters, a well-formed URL with a written scheme.
    private static void ReadMedia(JsonElement parent, string name, FormErrors scope, bool attachmentOnly)
    {
        if (!Has(parent, name))
        {
            FormValidation.AddRequired(scope, name);
            return;
        }

        if (!FormValidation.TryReadObject(parent, name, scope, out var media))
        {
            return;
        }

        var mediaScope = scope.Scope(name);
        if (!Has(media, "url"))
        {
            FormValidation.AddRequired(mediaScope, "url");
            return;
        }

        if (
            FormValidation.ReadOptionalString(media, "url", mediaScope) is not { } url
            || !FormValidation.CheckMaxLength(url, "url", MaxMediaUrlLength, mediaScope)
        )
        {
            return;
        }

        if (attachmentOnly && !url.StartsWith("attachment://", StringComparison.Ordinal))
        {
            // reference.mdx: the file component "only supports attachment references using the attachment://<filename> syntax" (hypothesis code, UR-098).
            mediaScope.Add(
                "url",
                "FILE_COMPONENT_ATTACHMENT_REFERENCE_REQUIRED",
                "The file component only supports attachment://<filename> references"
            );
        }
        else if (
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !url.StartsWith(uri.Scheme + ":", StringComparison.OrdinalIgnoreCase)
        )
        {
            mediaScope.Add("url", "URL_TYPE_INVALID_URL", "Not a well formed URL.");
        }
    }

    private static void ReadMediaDescription(JsonElement parent, FormErrors scope)
    {
        if (FormValidation.ReadNullableString(parent, "description", scope, out _) is { } description)
        {
            FormValidation.CheckLength(description, "description", 1, MaxMediaDescriptionLength, scope);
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
            scope.Add(
                name,
                "BASE_TYPE_BAD_LENGTH",
                $"Must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)} in length."
            );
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
            scope.Add(
                "url",
                "BUTTON_COMPONENT_INVALID_URL",
                $"Scheme \"{uri.Scheme}\" is not supported. Scheme must be one of ('http', 'https', 'discord')."
            );
        }
    }

    // A custom emoji may be named by its id alone: that is all NetCord's EmojiProperties.Custom(id) writes, although ComponentEmojiForRequest
    // requires a name (UR-196). The state completes it when it stores a message (MessageComponents.CompleteEmojis).
    private static void ReadEmoji(JsonElement parent, FormErrors scope)
    {
        if (!FormValidation.TryReadObject(parent, "emoji", scope, out var emoji))
        {
            return;
        }

        var emojiScope = scope.Scope("emoji");
        var hasId = Has(emoji, "id");
        if (Has(emoji, "name"))
        {
            if (FormValidation.ReadOptionalString(emoji, "name", emojiScope) is { } name)
            {
                FormValidation.CheckMaxLength(name, "name", MaxEmojiNameLength, emojiScope);
            }
        }
        else if (!hasId)
        {
            FormValidation.AddRequired(emojiScope, "name");
        }

        if (hasId)
        {
            _ = FormValidation.TryReadSnowflake(emoji.GetProperty("id"), "id", emojiScope, out _);
        }
    }

    // Whether a property is present and not null.
    private static bool Has(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
}
