using System.Buffers;
using System.Text.Json;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// The refusal of the top level of the components of a message the structure check of phase 1 could not judge because it depends on the stored
/// message (M2-05D): an edit that does not send <c>flags</c> reaches a message whose <c>IS_COMPONENTS_V2</c> flag only the state knows.
/// </summary>
/// <param name="Count">
/// The number of top-level components of a message that is not Components V2 (action rows), or of all the components of one that is, when it is above
/// <paramref name="Max"/>; otherwise zero.
/// </param>
/// <param name="Max">The bound <paramref name="Count"/> exceeds: <see cref="MessageComponents.MaxActionRows"/> or <see cref="MessageComponents.MaxComponents"/>.</param>
/// <param name="NotAllowedIndexes">
/// The indexes of the top-level components whose type the message does not take, ascending: not an action row for a message that is not Components V2,
/// not one of <see cref="MessageComponents.V2TopLevel"/> for one that is.
/// </param>
/// <param name="IsV2">Whether the message is Components V2: it chooses the list of types the error names.</param>
/// <param name="LegacyFields">
/// The names (<c>content</c>, <c>embeds</c>, <c>sticker_ids</c>, <c>poll</c>) of the legacy fields a Components V2 message still has after the edit
/// (<c>message.mdx</c>, Edit Message: "must have their values reset to empty"), in that order; empty when none (M2-06).
/// </param>
/// <param name="TextLength">
/// The number of characters of all the text displays of a Components V2 message, when it is above <see cref="MessageComponents.MaxTextLength"/>;
/// otherwise zero (M2-06B).
/// </param>
internal readonly record struct ComponentsRefusal(
    int Count,
    int Max,
    EquatableArray<int> NotAllowedIndexes,
    bool IsV2,
    EquatableArray<string> LegacyFields = default,
    int TextLength = 0
);

/// <summary>
/// The components of a message, as the state keeps them (M2-05): a detached JSON array, the one the bot sent, normalized as Discord answers
/// it (<c>components/reference.mdx</c>, "Anatomy of a Component"): every component gets an <c>id</c>, generated in document order (a parent
/// before its children) when it is absent or <c>0</c>, never reusing an <c>id</c> the message already has; a select menu without
/// <c>min_values</c> or <c>max_values</c>, or with <see langword="null"/> ones, gets their default, 1; an action row, a button, a text input or a
/// select menu keeps only the fields of its response schema; the Components V2 types get the fields and defaults of theirs, and their media
/// items are completed by <see cref="ResolveMedia"/> when the state writes them (M2-06). The structure rules live in
/// <c>ComponentValidation</c>; the fake reads a component by its <c>custom_id</c> to check a component interaction against the message.
/// </summary>
internal static class MessageComponents
{
    /// <summary>The <c>IS_COMPONENTS_V2</c> message flag, <c>1 &lt;&lt; 15</c>: once a message has it, no edit removes it.</summary>
    internal const int ComponentsV2Flag = 1 << 15;

    /// <summary>The maximum number of action rows of a message that is not Components V2.</summary>
    internal const int MaxActionRows = 5;

    /// <summary>The maximum number of components of a Components V2 message, nested ones included.</summary>
    internal const int MaxComponents = 40;

    /// <summary>The maximum number of characters of all the text displays of a Components V2 message together (<c>components/reference.mdx</c>, "Text Display").</summary>
    internal const int MaxTextLength = 4000;

    /// <summary>The top-level types of a message that is not Components V2: action rows.</summary>
    internal static readonly int[] LegacyTopLevel = [1];

    /// <summary>
    /// The top-level types of a Components V2 message: the list of the spec without the collapsible (24), which NetCord does not have and the fake
    /// therefore refuses (PAR-INT-03).
    /// </summary>
    internal static readonly int[] V2TopLevel = [1, 9, 10, 12, 13, 14, 17];

    internal const int ActionRow = 1;
    internal const int Button = 2;
    internal const int StringSelect = 3;
    internal const int TextInput = 4;
    internal const int UserSelect = 5;
    internal const int RoleSelect = 6;
    internal const int MentionableSelect = 7;
    internal const int ChannelSelect = 8;
    internal const int Section = 9;
    internal const int TextDisplay = 10;
    internal const int Thumbnail = 11;
    internal const int MediaGallery = 12;
    internal const int File = 13;
    internal const int Separator = 14;
    internal const int Container = 17;
    internal const int Label = 18;
    internal const int FileUpload = 19;
    internal const int RadioGroup = 21;
    internal const int CheckboxGroup = 22;
    internal const int Checkbox = 23;

    // The properties under which a component nests others: action rows and containers (components), labels (component), sections (accessory).
    private static readonly string[] ChildProperties = ["components", "component", "accessory"];

    // The integer fields of a component besides its type and id: the same name is an integer in every type that has it.
    private static readonly string[] IntegerFields =
    [
        "style",
        "min_values",
        "max_values",
        "min_length",
        "max_length",
        "spacing",
        "accent_color",
    ];

    // The boolean fields of a component: the same name is a boolean in every type that has it.
    private static readonly string[] BooleanFields = ["disabled", "required", "default", "spoiler", "divider"];

    // The fields Discord answers for the components of a message (the *ComponentResponse schemas of the spec): it rebuilds the components it
    // receives, so a field it does not know is not echoed (NetCord sends, for instance, a stray "ComponentType" on its entity menus). The
    // thumbnail "size" is a request field the response schema does not have, and a file's "name" and "size" are given by the API (reference.mdx).
    private static readonly Dictionary<int, string[]> ResponseFields = new()
    {
        [Section] = ["type", "id", "components", "accessory"],
        [TextDisplay] = ["type", "id", "content"],
        [Thumbnail] = ["type", "id", "media", "description", "spoiler"],
        [MediaGallery] = ["type", "id", "items"],
        [File] = ["type", "id", "file", "spoiler"],
        [Separator] = ["type", "id", "spacing", "divider"],
        [Container] = ["type", "id", "components", "accent_color", "spoiler"],
        [ActionRow] = ["type", "id", "components"],
        [Button] = ["type", "id", "custom_id", "style", "label", "disabled", "emoji", "url", "sku_id"],
        [StringSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "options"],
        [TextInput] = ["type", "id", "custom_id", "style", "label", "value", "placeholder", "required", "min_length", "max_length"],
        [UserSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "default_values"],
        [RoleSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "default_values"],
        [MentionableSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "default_values"],
        [ChannelSelect] =
        [
            "type",
            "id",
            "custom_id",
            "placeholder",
            "min_values",
            "max_values",
            "disabled",
            "channel_types",
            "default_values",
        ],
    };

    // The fields the response schemas require that a request may omit, with the value Discord gives them (reference.mdx: a separator's divider
    // and spacing, "spoiler" false, an absent accent color or description null). A file's name and size are given by the API: null until the
    // state finds its attachment.
    private static readonly Dictionary<int, (string Name, string Raw)[]> Defaults = new()
    {
        [Thumbnail] = [("description", "null"), ("spoiler", "false")],
        [File] = [("spoiler", "false"), ("name", "null"), ("size", "null")],
        [Separator] = [("spacing", "1"), ("divider", "true")],
        [Container] = [("accent_color", "null"), ("spoiler", "false")],
    };

    /// <summary>Gets the empty array: a message whose components are known to be none.</summary>
    internal static JsonElement Empty { get; } = Parse("[]"u8);

    /// <summary>Whether a component type is a select menu.</summary>
    /// <param name="type">The component type.</param>
    /// <returns><see langword="true"/> for the five select menus.</returns>
    internal static bool IsSelect(int type) => type is StringSelect or UserSelect or RoleSelect or MentionableSelect or ChannelSelect;

    /// <summary>Whether a component array holds at least one component.</summary>
    /// <param name="components">The array, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when it is a non-empty array.</returns>
    internal static bool HasAny(JsonElement? components) =>
        components is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() > 0;

    /// <summary>
    /// Judges the top level of the components an edit sends against the flags the message will have (M2-05D): a message that is not Components V2
    /// takes action rows only, five at most; a Components V2 message takes 40 components in all. The same rule, with the same bounds, as the
    /// structure check of phase 1 (<c>ComponentValidation</c>) applies when the request itself sends <c>IS_COMPONENTS_V2</c>.
    /// </summary>
    /// <param name="flags">The flags of the message after the edit: the stored ones plus the <c>IS_COMPONENTS_V2</c> bit the edit sets.</param>
    /// <param name="components">The normalized components the edit sends.</param>
    /// <returns>The refusal, or <see langword="null"/> when the top level is allowed.</returns>
    internal static ComponentsRefusal? CheckTopLevel(int flags, JsonElement components)
    {
        if (components.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var isV2 = (flags & ComponentsV2Flag) != 0;
        var allowed = isV2 ? V2TopLevel : LegacyTopLevel;
        var notAllowed = new List<int>();
        var index = 0;
        foreach (var component in components.EnumerateArray())
        {
            if (TypeOf(component) is not { } type || Array.IndexOf(allowed, type) < 0)
            {
                notAllowed.Add(index);
            }

            index++;
        }

        // Legacy: the action rows are the top level; V2: every component counts, nested ones included.
        var size = isV2 ? Enumerate(components).Count() : components.GetArrayLength();
        var max = isV2 ? MaxComponents : MaxActionRows;
        var count = size > max ? size : 0;

        // Only a Components V2 message shows text displays; the total of their characters is bounded as a whole (M2-06B).
        var text = isV2 ? TextLengthOf(components) : 0;
        var textLength = text > MaxTextLength ? text : 0;
        return count == 0 && notAllowed.Count == 0 && textLength == 0
            ? null
            : new ComponentsRefusal(count, max, EquatableArray<int>.From(notAllowed), isV2, TextLength: textLength);
    }

    /// <summary>
    /// Counts the characters (Unicode code points, as Discord counts them) of the <c>content</c> of every text display of a component array, nested ones
    /// included. The one count of the 4000-character total: phase 1 uses it for a request that sets <c>IS_COMPONENTS_V2</c>, the state for an edit.
    /// </summary>
    /// <param name="components">The array as sent or as normalized.</param>
    /// <returns>The total number of characters; a text display whose <c>content</c> is not a string counts for none.</returns>
    internal static int TextLengthOf(JsonElement components) =>
        TextDisplayContents(components).Sum(content => content.EnumerateRunes().Count());

    /// <summary>
    /// Reads the <c>content</c> of every text display of a component array, at any depth (containers, sections), in document order. A text
    /// display whose <c>content</c> is not a string is left out.
    /// </summary>
    /// <param name="components">The array as sent or as normalized.</param>
    /// <returns>One string per text display.</returns>
    internal static IEnumerable<string> TextDisplayContents(JsonElement components) =>
        Enumerate(components)
            .Where(component => TypeOf(component) == TextDisplay)
            .Select(component => ReadString(component, "content"))
            .OfType<string>();

    /// <summary>
    /// Rewrites the <c>content</c> of every text display of a component array, the ones <see cref="TextDisplayContents"/> reads.
    /// </summary>
    /// <param name="components">The array as sent or as normalized.</param>
    /// <param name="rewrite">Gives the new content of a text display, or the one it was given when nothing changes.</param>
    /// <returns><paramref name="components"/> itself when no content changes, otherwise a detached copy.</returns>
    internal static JsonElement RewriteTextDisplays(JsonElement components, Func<string, string> rewrite)
    {
        ArgumentNullException.ThrowIfNull(rewrite);
        if (components.ValueKind != JsonValueKind.Array)
        {
            return components;
        }

        var changed = false;
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteRewrittenTexts(writer, components, Track);
        }

        return changed ? Parse(buffer.WrittenSpan) : components;

        string Track(string content)
        {
            var rewritten = rewrite(content);
            changed |= !string.Equals(content, rewritten, StringComparison.Ordinal);
            return rewritten;
        }
    }

    // Walks as Enumerate does: the items of an array, then the child properties of a component. Every `content` of a text display is
    // rewritten: a raw body may repeat the key.
    private static void WriteRewrittenTexts(Utf8JsonWriter writer, JsonElement element, Func<string, string> rewrite)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray())
            {
                WriteRewrittenTexts(writer, item, rewrite);
            }

            writer.WriteEndArray();
            return;
        }

        if (TypeOf(element) is not { } type)
        {
            element.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in element.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (type == TextDisplay && property.NameEquals("content") && property.Value.ValueKind == JsonValueKind.String)
            {
                writer.WriteStringValue(rewrite(property.Value.GetString()!));
            }
            else if (ChildProperties.Contains(property.Name))
            {
                WriteRewrittenTexts(writer, property.Value, rewrite);
            }
            else
            {
                property.Value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Judges what an edit leaves a message (M2-05D, M2-06): the top level of the components it sends against the flags the message will have
    /// (<see cref="CheckTopLevel"/>), and, for a message that is Components V2 once edited, the legacy fields it still has: Discord answers
    /// <c>400</c> unless <c>content</c>, <c>embeds</c> and <c>sticker_ids</c> are reset to empty (<c>message.mdx</c>, Edit Message, <c>flags</c>).
    /// A message with a poll never gets here: every edit of it was refused before (ADR 0021, § 3).
    /// </summary>
    /// <param name="flagsAfter">The flags of the message after the edit (<c>EditedFlags</c>).</param>
    /// <param name="sentComponents">The normalized components the edit sends, or <see langword="null"/> when it sends none.</param>
    /// <param name="contentAfter">The content of the message after the edit.</param>
    /// <param name="embedCountAfter">The number of embeds of the message after the edit.</param>
    /// <param name="hasStickers">Whether the message has a sticker after the edit.</param>
    /// <param name="addsPoll">Whether the edit adds a poll: only what completes a deferred interaction response does.</param>
    /// <returns>The refusal, or <see langword="null"/> when the edit is allowed.</returns>
    internal static ComponentsRefusal? CheckEdited(
        int flagsAfter,
        JsonElement? sentComponents,
        string contentAfter,
        int embedCountAfter,
        bool hasStickers,
        bool addsPoll = false
    )
    {
        var topLevel = sentComponents is { } components ? CheckTopLevel(flagsAfter, components) : null;
        var isV2 = (flagsAfter & ComponentsV2Flag) != 0;
        var legacy = new List<string>(4);
        if (isV2)
        {
            if (contentAfter.Length > 0)
            {
                legacy.Add("content");
            }

            if (embedCountAfter > 0)
            {
                legacy.Add("embeds");
            }

            if (hasStickers)
            {
                legacy.Add("sticker_ids");
            }

            if (addsPoll)
            {
                legacy.Add("poll");
            }
        }

        if (topLevel is null && legacy.Count == 0)
        {
            return null;
        }

        return (topLevel ?? new ComponentsRefusal(0, 0, default, isV2)) with
        {
            LegacyFields = EquatableArray<string>.From(legacy),
        };
    }

    /// <summary>
    /// Normalizes a component array as Discord answers it: an <c>id</c> for every component (document order, skipping the IDs already used),
    /// its <c>type</c>, <c>id</c>, <c>style</c>, <c>min_values</c>, <c>max_values</c> and other integers as integers, whatever the spelling the form
    /// validation accepted, its booleans (<c>disabled</c>, <c>spoiler</c>, <c>divider</c>, <c>required</c>, the <c>default</c> of an option or a
    /// checkbox) as booleans likewise, and the default <c>min_values</c> and <c>max_values</c> of a select menu that leaves them out or sends
    /// <see langword="null"/>. Its snowflakes (<c>sku_id</c>, the <c>id</c> of an emoji and of a default value) are strings, whereas NetCord sends
    /// numbers, and an emoji keeps only its <c>id</c> and <c>name</c>. A field of a component or of an option sent as <see langword="null"/> is
    /// left out, unless its response schema allows <see langword="null"/>. Also rewritten: the <c>channel_types</c> of a channel select, the media items
    /// and the fields a Components V2 type must have. Every other property that is kept is written as sent.
    /// </summary>
    /// <param name="components">The array the bot sent.</param>
    /// <param name="keepAllFields">
    /// Whether every field is kept (the components of a modal, read for their <c>required</c>, <c>value</c>, options…), rather than only the
    /// fields of the response schema (the components of a message, as Discord answers them).
    /// </param>
    /// <returns>A detached normalized copy.</returns>
    internal static JsonElement Normalize(JsonElement components, bool keepAllFields = false)
    {
        var used = new HashSet<int>();
        CollectIds(components, used);
        var next = 0;
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, components, used, keepAllFields, ref next);
        }

        return Parse(buffer.WrittenSpan);
    }

    /// <summary>Finds the component with this <c>custom_id</c>, at any depth (action rows, containers, sections, labels).</summary>
    /// <param name="components">The component array.</param>
    /// <param name="customId">The custom ID.</param>
    /// <returns>The component, or <see langword="null"/>.</returns>
    internal static JsonElement? FindByCustomId(JsonElement components, string customId)
    {
        foreach (var component in Enumerate(components))
        {
            if (component.TryGetProperty("custom_id", out var id) && id.ValueKind == JsonValueKind.String && id.ValueEquals(customId))
            {
                return component;
            }
        }

        return null;
    }

    /// <summary>Enumerates every component object of an array, in document order (a parent before its children).</summary>
    /// <param name="components">The array, a component, or anything else (nothing is enumerated).</param>
    /// <returns>The components.</returns>
    internal static IEnumerable<JsonElement> Enumerate(JsonElement components)
    {
        if (components.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in components.EnumerateArray())
            {
                foreach (var nested in Enumerate(item))
                {
                    yield return nested;
                }
            }

            yield break;
        }

        if (TypeOf(components) is null)
        {
            yield break;
        }

        yield return components;
        foreach (var name in ChildProperties)
        {
            if (components.TryGetProperty(name, out var child))
            {
                foreach (var nested in Enumerate(child))
                {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>
    /// Reads the <c>type</c> of a component object: an integer, or the numeric string the form validation also accepts, which
    /// <see cref="Normalize"/> writes as an integer. Spaces around the number are read here too, but never reach the state from a request: the
    /// form validation refuses them first.
    /// </summary>
    /// <param name="component">The element.</param>
    /// <returns>The type, or <see langword="null"/> when the element is not a component object.</returns>
    internal static int? TypeOf(JsonElement component) =>
        component.ValueKind == JsonValueKind.Object
        && component.TryGetProperty("type", out var type)
        && TryCoerceInteger(type, out var value)
            ? value
            : null;

    /// <summary>
    /// Reads the non-zero <c>id</c> of a component object: an integer, or the numeric string the form validation also accepts, which
    /// <see cref="Normalize"/> writes as an integer.
    /// </summary>
    /// <param name="component">The component.</param>
    /// <returns>The ID, or <see langword="null"/> when absent or zero.</returns>
    internal static int? IdOf(JsonElement component) =>
        component.ValueKind == JsonValueKind.Object
        && component.TryGetProperty("id", out var id)
        && TryCoerceInteger(id, out var value)
        && value != 0
            ? value
            : null;

    /// <summary>Reads an integer property, or its default when absent or not an integer.</summary>
    internal static int ReadInt(JsonElement component, string name, int defaultValue) =>
        component.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : defaultValue;

    /// <summary>
    /// Reads a boolean property, in any spelling the form validation accepts, or its default when absent or not a boolean: the <c>required</c> of a
    /// modal field, the <c>disabled</c> of a button or a select menu, the <c>default</c> of an option or a checkbox.
    /// </summary>
    internal static bool ReadBool(JsonElement component, string name, bool defaultValue) =>
        component.TryGetProperty(name, out var value) && TryCoerceBoolean(value, out var flag) ? flag : defaultValue;

    // The spellings of a boolean that the form validation accepts: true, false, 1, 0, "true" and "false" whatever their case, "1", "0".
    private static bool TryCoerceBoolean(JsonElement value, out bool result)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.True or JsonValueKind.False:
                result = value.GetBoolean();
                return true;
            case JsonValueKind.Number when value.TryGetInt64(out var number) && number is 0 or 1:
                result = number == 1;
                return true;
            case JsonValueKind.String when IsText(value, "true", "1"):
                result = true;
                return true;
            case JsonValueKind.String when IsText(value, "false", "0"):
                result = false;
                return true;
            default:
                result = false;
                return false;
        }

        static bool IsText(JsonElement value, string word, string digit) =>
            string.Equals(value.GetString(), word, StringComparison.OrdinalIgnoreCase) || value.ValueEquals(digit);
    }

    // An integer field in any spelling the form validation accepts for one, enumerations included: they also take true (1), false (0) and "_"
    // between digits.
    private static bool TryCoerceIntegerField(JsonElement value, out int result)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.True or JsonValueKind.False:
                result = value.GetBoolean() ? 1 : 0;
                return true;
            case JsonValueKind.String:
                return int.TryParse(
                    value.GetString()!.Trim().Replace("_", string.Empty, StringComparison.Ordinal),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out result
                );
            default:
                return TryCoerceInteger(value, out result);
        }
    }

    // An integer sent as a number or as a string (the spelling of an enumeration the form validation accepts).
    private static bool TryCoerceInteger(JsonElement value, out int result)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number when value.TryGetInt32(out result):
                return true;
            case JsonValueKind.String
                when int.TryParse(
                    value.GetString(),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out result
                ):
                return true;
            default:
                result = 0;
                return false;
        }
    }

    /// <summary>Reads a string property, or <see langword="null"/> when absent or not a string.</summary>
    internal static string? ReadString(JsonElement component, string name) =>
        component.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads the <c>value</c> of every option of a string select, radio group or checkbox group, in order.</summary>
    internal static List<string> OptionValues(JsonElement component) =>
        component.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
            ? [.. options.EnumerateArray().Select(option => ReadString(option, "value")).OfType<string>()]
            : [];

    /// <summary>Reads the <c>value</c> of the options marked <c>default</c>, in order.</summary>
    internal static List<string> DefaultOptionValues(JsonElement component) =>
        component.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
            ?
            [
                .. options
                    .EnumerateArray()
                    .Where(option => ReadBool(option, "default", false))
                    .Select(option => ReadString(option, "value"))
                    .OfType<string>(),
            ]
            : [];

    /// <summary>Reads the IDs of the <c>default_values</c> of an entity select, in order.</summary>
    internal static List<ulong> DefaultEntityValues(JsonElement component)
    {
        List<ulong> ids = [];
        if (component.TryGetProperty("default_values", out var defaults) && defaults.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in defaults.EnumerateArray())
            {
                if (
                    value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("id", out var id)
                    && (id.ValueKind == JsonValueKind.String ? ulong.TryParse(id.GetString(), out var parsed) : id.TryGetUInt64(out parsed))
                )
                {
                    ids.Add(parsed);
                }
            }
        }

        return ids;
    }

    private static void CollectIds(JsonElement element, HashSet<int> used)
    {
        foreach (var component in Enumerate(element))
        {
            if (IdOf(component) is { } id)
            {
                used.Add(id);
            }
        }
    }

    private static void Write(Utf8JsonWriter writer, JsonElement element, HashSet<int> used, bool keepAllFields, ref int next)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray())
            {
                Write(writer, item, used, keepAllFields, ref next);
            }

            writer.WriteEndArray();
            return;
        }

        if (TypeOf(element) is not { } type)
        {
            element.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();

        // The parent's ID is generated before its children's: document order.
        if (IdOf(element) is null)
        {
            do
            {
                next++;
            } while (used.Contains(next));

            used.Add(next);
            writer.WriteNumber("id", next);
        }

        var fields = keepAllFields ? null : ResponseFields.GetValueOrDefault(type);
        var defaults = Defaults.GetValueOrDefault(type);
        foreach (var property in element.EnumerateObject())
        {
            if ((property.NameEquals("id") && IdOf(element) is null) || (fields is not null && Array.IndexOf(fields, property.Name) < 0))
            {
                continue;
            }

            // Phase 1 accepts an integer sent as a string ("18"); Discord answers an integer, the only spelling NetCord reads (PAR-INT-06).
            if (property.NameEquals("type"))
            {
                writer.WriteNumber("type", type);
                continue;
            }

            if (property.NameEquals("id") && IdOf(element) is { } id)
            {
                writer.WriteNumber("id", id);
                continue;
            }

            if (Array.IndexOf(IntegerFields, property.Name) >= 0 && TryCoerceIntegerField(property.Value, out var number))
            {
                writer.WriteNumber(property.Name, number);
                continue;
            }

            // A null is the field left out: its default, when the response must have one, is written below. The response schemas allow null only
            // for the fields whose default it is and for the url of a button.
            if (
                property.Value.ValueKind == JsonValueKind.Null
                && !property.NameEquals("url")
                && defaults?.Any(d => property.NameEquals(d.Name) && d.Raw == "null") is not true
            )
            {
                continue;
            }

            // The spellings phase 1 accepts for a boolean (1, "true") are written as the real value, the only one NetCord reads (PAR-INT-08).
            if (Array.IndexOf(BooleanFields, property.Name) >= 0 && TryCoerceBoolean(property.Value, out var flag))
            {
                writer.WriteBoolean(property.Name, flag);
                continue;
            }

            // The snowflakes of a component are answered as strings, whereas NetCord sends its ulongs as numbers.
            if (type == Button && property.NameEquals("sku_id"))
            {
                writer.WritePropertyName(property.Name);
                WriteSnowflake(writer, property.Value);
                continue;
            }

            if (type == Button && property.NameEquals("emoji"))
            {
                writer.WritePropertyName(property.Name);
                WriteEmojiRequest(writer, property.Value);
                continue;
            }

            if (IsSelect(type) && property.NameEquals("default_values") && property.Value.ValueKind == JsonValueKind.Array)
            {
                writer.WritePropertyName(property.Name);
                WriteDefaultValues(writer, property.Value);
                continue;
            }

            if (property.NameEquals("options") && property.Value.ValueKind == JsonValueKind.Array)
            {
                writer.WritePropertyName("options");
                WriteOptions(writer, property.Value);
                continue;
            }

            if (Array.IndexOf(ChildProperties, property.Name) >= 0)
            {
                writer.WritePropertyName(property.Name);
                Write(writer, property.Value, used, keepAllFields, ref next);
                continue;
            }

            if ((type == Thumbnail && property.NameEquals("media")) || (type == File && property.NameEquals("file")))
            {
                writer.WritePropertyName(property.Name);
                WriteMediaRequest(writer, property.Value);
                continue;
            }

            if (type == MediaGallery && property.NameEquals("items") && property.Value.ValueKind == JsonValueKind.Array)
            {
                writer.WritePropertyName("items");
                writer.WriteStartArray();
                foreach (var item in property.Value.EnumerateArray())
                {
                    WriteGalleryItem(writer, item);
                }

                writer.WriteEndArray();
                continue;
            }

            // The channel types phase 1 accepts as strings ("2") are written as the integers Discord answers.
            if (type == ChannelSelect && property.NameEquals("channel_types") && property.Value.ValueKind == JsonValueKind.Array)
            {
                writer.WritePropertyName(property.Name);
                writer.WriteStartArray();
                foreach (var item in property.Value.EnumerateArray())
                {
                    if (TryCoerceIntegerField(item, out var channelType))
                    {
                        writer.WriteNumberValue(channelType);
                    }
                    else
                    {
                        item.WriteTo(writer);
                    }
                }

                writer.WriteEndArray();
                continue;
            }

            property.WriteTo(writer);
        }

        foreach (var (name, raw) in defaults ?? [])
        {
            var written =
                element.TryGetProperty(name, out var sent)
                && (fields is null || Array.IndexOf(fields, name) >= 0)
                && !(sent.ValueKind == JsonValueKind.Null && raw != "null");
            if (!written)
            {
                writer.WritePropertyName(name);
                writer.WriteRawValue(raw);
            }
        }

        if (IsSelect(type))
        {
            if (!IsSent("min_values"))
            {
                writer.WriteNumber("min_values", 1);
            }

            if (!IsSent("max_values"))
            {
                writer.WriteNumber("max_values", 1);
            }
        }

        writer.WriteEndObject();

        bool IsSent(string name) => element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
    }

    // A snowflake as Discord answers it, a string, whichever spelling the form validation accepted; anything else as sent.
    private static void WriteSnowflake(Utf8JsonWriter writer, JsonElement value)
    {
        if (TryReadSnowflake(value, out var id))
        {
            writer.WriteStringValue(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            value.WriteTo(writer);
        }
    }

    // The emoji of a request: only its id and its name are kept, when they are not null; animated is the fake's to say (CompleteEmojis).
    private static void WriteEmojiRequest(Utf8JsonWriter writer, JsonElement emoji)
    {
        if (emoji.ValueKind != JsonValueKind.Object)
        {
            emoji.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in emoji.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (property.NameEquals("id"))
            {
                writer.WritePropertyName(property.Name);
                WriteSnowflake(writer, property.Value);
            }
            else if (property.NameEquals("name"))
            {
                property.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    // The default_values of an entity select: their id as a string, the rest as sent.
    private static void WriteDefaultValues(Utf8JsonWriter writer, JsonElement defaults)
    {
        writer.WriteStartArray();
        foreach (var value in defaults.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                value.WriteTo(writer);
                continue;
            }

            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject())
            {
                if (property.NameEquals("id"))
                {
                    writer.WritePropertyName(property.Name);
                    WriteSnowflake(writer, property.Value);
                }
                else
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    // The options of a string select, a radio group or a checkbox group: no null (their response schema allows none), their default as a boolean,
    // their emoji as WriteEmojiRequest keeps it, the rest as sent.
    private static void WriteOptions(Utf8JsonWriter writer, JsonElement options)
    {
        writer.WriteStartArray();
        foreach (var option in options.EnumerateArray())
        {
            if (option.ValueKind != JsonValueKind.Object)
            {
                option.WriteTo(writer);
                continue;
            }

            writer.WriteStartObject();
            foreach (var property in option.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                if (property.NameEquals("emoji"))
                {
                    writer.WritePropertyName(property.Name);
                    WriteEmojiRequest(writer, property.Value);
                }
                else if (!property.NameEquals("default"))
                {
                    property.WriteTo(writer);
                }
                else if (TryCoerceBoolean(property.Value, out var isDefault))
                {
                    writer.WriteBoolean("default", isDefault);
                }
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// Whether a component array holds a custom emoji, on a button or an option: what <see cref="CompleteEmojis"/> completes.
    /// </summary>
    /// <param name="components">The normalized array.</param>
    /// <returns><see langword="true"/> when an <c>emoji</c> object has an <c>id</c>.</returns>
    internal static bool HasCustomEmoji(JsonElement components) =>
        components.ValueKind switch
        {
            JsonValueKind.Array => components.EnumerateArray().Any(HasCustomEmoji),
            JsonValueKind.Object => components
                .EnumerateObject()
                .Any(property => property.NameEquals("emoji") ? IsCustomEmoji(property.Value) : HasCustomEmoji(property.Value)),
            _ => false,
        };

    /// <summary>
    /// Completes every custom emoji as Discord answers it (<c>ComponentEmojiResponse</c>): a <c>name</c>, which the schema requires, is the one
    /// the request sent, else the one of the emoji the fake has, else empty (an ID the fake does not have is accepted; hypothesis, UR-196);
    /// <c>animated</c> is written for an emoji the fake has and that is animated. The other emojis are written as they are.
    /// </summary>
    /// <param name="components">The normalized components, whose emojis hold only an <c>id</c> and a <c>name</c>.</param>
    /// <param name="find">Gives the name of an emoji and whether it is animated, or <see langword="null"/> for an unknown ID.</param>
    /// <returns>A detached copy.</returns>
    internal static JsonElement CompleteEmojis(JsonElement components, Func<ulong, (string Name, bool Animated)?> find)
    {
        ArgumentNullException.ThrowIfNull(find);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCompletedEmojis(writer, components, find);
        }

        return Parse(buffer.WrittenSpan);
    }

    private static bool IsCustomEmoji(JsonElement emoji) => emoji.ValueKind == JsonValueKind.Object && emoji.TryGetProperty("id", out _);

    private static void WriteCompletedEmojis(Utf8JsonWriter writer, JsonElement element, Func<ulong, (string Name, bool Animated)?> find)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray())
            {
                WriteCompletedEmojis(writer, item, find);
            }

            writer.WriteEndArray();
            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            element.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (var property in element.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            if (property.NameEquals("emoji") && IsCustomEmoji(property.Value))
            {
                WriteCompletedEmoji(writer, property.Value, find);
            }
            else
            {
                WriteCompletedEmojis(writer, property.Value, find);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteCompletedEmoji(Utf8JsonWriter writer, JsonElement emoji, Func<ulong, (string Name, bool Animated)?> find)
    {
        var known = TryReadSnowflake(emoji.GetProperty("id"), out var id) ? find(id) : null;

        writer.WriteStartObject();
        foreach (var property in emoji.EnumerateObject())
        {
            property.WriteTo(writer);
        }

        if (!emoji.TryGetProperty("name", out _))
        {
            writer.WriteString("name", known?.Name ?? string.Empty);
        }

        if (known is { Animated: true })
        {
            writer.WriteBoolean("animated", true);
        }

        writer.WriteEndObject();
    }

    // A snowflake sent as a string or as a number, the two spellings the form validation accepts.
    private static bool TryReadSnowflake(JsonElement value, out ulong result)
    {
        result = 0;
        return value.ValueKind switch
        {
            JsonValueKind.String => ulong.TryParse(
                value.GetString(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out result
            ),
            JsonValueKind.Number => value.TryGetUInt64(out result),
            _ => false,
        };
    }

    /// <summary>Whether a component array holds a component that carries an unfurled media item (thumbnail, media gallery, file).</summary>
    /// <param name="components">The normalized array.</param>
    /// <returns><see langword="true"/> when <see cref="ResolveMedia"/> has something to give an ID to.</returns>
    internal static bool HasMedia(JsonElement components) =>
        Enumerate(components).Any(component => TypeOf(component) is Thumbnail or MediaGallery or File);

    /// <summary>
    /// Completes the unfurled media items of normalized components as Discord answers them (<c>reference.mdx</c>, "Unfurled Media Item": only
    /// <c>url</c> is settable, the rest is given by the API): an <c>id</c> from the state's generator, <c>proxy_url</c>, <c>width</c>, <c>height</c> and
    /// <c>flags</c>; an <c>attachment://filename</c> that names an attachment of the message resolves to its CDN URL, <c>attachment_id</c> and
    /// content type, and a file component gets that attachment's <c>name</c> and <c>size</c>. A name that matches no attachment stays as sent
    /// (hypothesis, as for the embeds: UR-107).
    /// </summary>
    /// <param name="components">The normalized components (<see cref="Normalize"/>), whose media items hold only a <c>url</c>.</param>
    /// <param name="channelId">The channel of the message, which the CDN URL names.</param>
    /// <param name="attachments">The attachments the message has once the request is applied.</param>
    /// <param name="nextId">Gives the next ID of the state's generator; called once per media item.</param>
    /// <returns>A detached copy with the media items completed.</returns>
    internal static JsonElement ResolveMedia(
        JsonElement components,
        ulong channelId,
        IReadOnlyList<AttachmentValue> attachments,
        Func<ulong> nextId
    )
    {
        ArgumentNullException.ThrowIfNull(attachments);
        ArgumentNullException.ThrowIfNull(nextId);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteResolved(writer, components, channelId, attachments, nextId);
        }

        return Parse(buffer.WrittenSpan);
    }

    private static void WriteResolved(
        Utf8JsonWriter writer,
        JsonElement element,
        ulong channelId,
        IReadOnlyList<AttachmentValue> attachments,
        Func<ulong> nextId
    )
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray())
            {
                WriteResolved(writer, item, channelId, attachments, nextId);
            }

            writer.WriteEndArray();
            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            element.WriteTo(writer);
            return;
        }

        var type = TypeOf(element);
        var isGalleryItem =
            type is null && element.TryGetProperty("media", out var itemMedia) && itemMedia.ValueKind == JsonValueKind.Object;
        AttachmentValue? file =
            type == File && element.TryGetProperty("file", out var fileMedia)
                ? AttachmentLinks.Find(ReadString(fileMedia, "url"), attachments)
                : null;

        writer.WriteStartObject();
        foreach (var property in element.EnumerateObject())
        {
            if (type == File && (property.NameEquals("name") || property.NameEquals("size")))
            {
                continue;
            }

            writer.WritePropertyName(property.Name);
            if (
                ((type == Thumbnail || isGalleryItem) && property.NameEquals("media") || type == File && property.NameEquals("file"))
                && property.Value.ValueKind == JsonValueKind.Object
            )
            {
                WriteMedia(writer, property.Value, channelId, attachments, nextId);
            }
            else
            {
                WriteResolved(writer, property.Value, channelId, attachments, nextId);
            }
        }

        if (type == File)
        {
            if (file is { } matched)
            {
                writer.WriteString("name", matched.FileName);
                writer.WriteNumber("size", matched.Size);
            }
            else
            {
                writer.WriteNull("name");
                writer.WriteNull("size");
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteMedia(
        Utf8JsonWriter writer,
        JsonElement media,
        ulong channelId,
        IReadOnlyList<AttachmentValue> attachments,
        Func<ulong> nextId
    )
    {
        var url = ReadString(media, "url") ?? string.Empty;
        var attachment = AttachmentLinks.Find(url, attachments);
        writer.WriteStartObject();
        writer.WriteString("id", nextId().ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (attachment is null)
        {
            // An external link: Discord proxies it (images-ext-N.discordapp.net, not reproduced: the fake serves nothing), so the proxy URL is the link.
            writer.WriteString("url", url);
            writer.WriteString("proxy_url", url);
        }
        else
        {
            writer.WriteString("url", AttachmentLinks.CdnHost + AttachmentLinks.PathOf(channelId, attachment));
            writer.WriteString("proxy_url", AttachmentLinks.MediaHost + AttachmentLinks.PathOf(channelId, attachment));
        }

        writer.WriteNull("width");
        writer.WriteNull("height");
        if (attachment?.ContentType is { } contentType)
        {
            writer.WriteString("content_type", contentType);
        }
        else
        {
            writer.WriteNull("content_type");
        }

        writer.WriteNumber("flags", 0);
        if (attachment is not null)
        {
            writer.WriteString("attachment_id", attachment.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        writer.WriteEndObject();
    }

    // The unfurled media item of a request: only the url is settable (reference.mdx), whatever else the bot sent is not echoed.
    private static void WriteMediaRequest(Utf8JsonWriter writer, JsonElement media)
    {
        if (media.ValueKind != JsonValueKind.Object)
        {
            media.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        if (media.TryGetProperty("url", out var url))
        {
            writer.WritePropertyName("url");
            url.WriteTo(writer);
        }

        writer.WriteEndObject();
    }

    // An item of a media gallery, as Discord answers it: media, description (null when absent) and spoiler (false when absent).
    private static void WriteGalleryItem(Utf8JsonWriter writer, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            item.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        writer.WritePropertyName("media");
        if (item.TryGetProperty("media", out var media))
        {
            WriteMediaRequest(writer, media);
        }
        else
        {
            writer.WriteNullValue();
        }

        writer.WritePropertyName("description");
        if (item.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String)
        {
            description.WriteTo(writer);
        }
        else
        {
            writer.WriteNullValue();
        }

        writer.WriteBoolean("spoiler", item.TryGetProperty("spoiler", out var spoiler) && TryCoerceBoolean(spoiler, out var flag) && flag);
        writer.WriteEndObject();
    }

    private static JsonElement Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        return JsonElement.ParseValue(ref reader);
    }
}
