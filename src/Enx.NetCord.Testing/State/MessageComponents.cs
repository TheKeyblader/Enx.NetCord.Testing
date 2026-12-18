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
internal readonly record struct ComponentsRefusal(int Count, int Max, EquatableArray<int> NotAllowedIndexes, bool IsV2);

/// <summary>
/// The components of a message, as the state keeps them (M2-05): a detached JSON array, the one the bot sent, normalized as Discord answers
/// it (<c>components/reference.mdx</c>, "Anatomy of a Component"): every component gets an <c>id</c>, generated in document order (a parent
/// before its children) when it is absent or <c>0</c>, never reusing an <c>id</c> the message already has; a select menu without
/// <c>min_values</c> or <c>max_values</c> gets their default, 1; an action row, a button, a text input or a select menu keeps only the fields
/// of its response schema. Nothing else is modeled or checked (<c>component:validation</c>, M2-06): the fake reads a component by its
/// <c>custom_id</c> to check a component interaction against the message.
/// </summary>
internal static class MessageComponents
{
    /// <summary>The <c>IS_COMPONENTS_V2</c> message flag, <c>1 &lt;&lt; 15</c>: once a message has it, no edit removes it.</summary>
    internal const int ComponentsV2Flag = 1 << 15;

    /// <summary>The maximum number of action rows of a message that is not Components V2.</summary>
    internal const int MaxActionRows = 5;

    /// <summary>The maximum number of components of a Components V2 message, nested ones included.</summary>
    internal const int MaxComponents = 40;

    /// <summary>The top-level types of a message that is not Components V2: action rows.</summary>
    internal static readonly int[] LegacyTopLevel = [1];

    /// <summary>The top-level types of a Components V2 message (the list of the spec).</summary>
    internal static readonly int[] V2TopLevel = [1, 9, 10, 12, 13, 14, 17];

    internal const int ActionRow = 1;
    internal const int Button = 2;
    internal const int StringSelect = 3;
    internal const int TextInput = 4;
    internal const int UserSelect = 5;
    internal const int RoleSelect = 6;
    internal const int MentionableSelect = 7;
    internal const int ChannelSelect = 8;
    internal const int TextDisplay = 10;
    internal const int Label = 18;
    internal const int FileUpload = 19;
    internal const int RadioGroup = 21;
    internal const int CheckboxGroup = 22;
    internal const int Checkbox = 23;

    // The properties under which a component nests others: action rows and containers (components), labels (component), sections (accessory).
    private static readonly string[] ChildProperties = ["components", "component", "accessory"];

    // The fields Discord answers for the components of a message (the *ComponentResponse schemas of the spec): it rebuilds the components it
    // receives, so a field it does not know is not echoed (NetCord sends, for instance, a stray "ComponentType" on its entity menus). The other
    // types (Components V2) are kept as sent until M2-06.
    private static readonly Dictionary<int, string[]> ResponseFields = new()
    {
        [ActionRow] = ["type", "id", "components"],
        [Button] = ["type", "id", "custom_id", "style", "label", "disabled", "emoji", "url", "sku_id"],
        [StringSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "options"],
        [TextInput] = ["type", "id", "custom_id", "style", "label", "value", "placeholder", "required", "min_length", "max_length"],
        [UserSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "default_values"],
        [RoleSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "default_values"],
        [MentionableSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "default_values"],
        [ChannelSelect] = ["type", "id", "custom_id", "placeholder", "min_values", "max_values", "disabled", "channel_types", "default_values"],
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
    internal static bool HasAny(JsonElement? components) => components is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() > 0;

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
        return count == 0 && notAllowed.Count == 0 ? null : new ComponentsRefusal(count, max, EquatableArray<int>.From(notAllowed), isV2);
    }

    /// <summary>
    /// Normalizes a component array as Discord answers it: an <c>id</c> for every component (document order, skipping the IDs already used),
    /// and the default <c>min_values</c> and <c>max_values</c> of a select menu. Every other property is kept as sent.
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

    /// <summary>Reads the <c>type</c> of a component object.</summary>
    /// <param name="component">The element.</param>
    /// <returns>The type, or <see langword="null"/> when the element is not a component object.</returns>
    internal static int? TypeOf(JsonElement component)
        => component.ValueKind == JsonValueKind.Object
           && component.TryGetProperty("type", out var type)
           && type.ValueKind == JsonValueKind.Number
           && type.TryGetInt32(out var value)
            ? value
            : null;

    /// <summary>Reads the non-zero <c>id</c> of a component object.</summary>
    /// <param name="component">The component.</param>
    /// <returns>The ID, or <see langword="null"/> when absent or zero.</returns>
    internal static int? IdOf(JsonElement component)
        => component.ValueKind == JsonValueKind.Object
           && component.TryGetProperty("id", out var id)
           && id.ValueKind == JsonValueKind.Number
           && id.TryGetInt32(out var value)
           && value != 0
            ? value
            : null;

    /// <summary>Reads an integer property, or its default when absent or not an integer.</summary>
    internal static int ReadInt(JsonElement component, string name, int defaultValue)
        => component.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : defaultValue;

    /// <summary>Reads a boolean property, or its default when absent or not a boolean.</summary>
    internal static bool ReadBool(JsonElement component, string name, bool defaultValue)
        => component.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : defaultValue;

    /// <summary>Reads a string property, or <see langword="null"/> when absent or not a string.</summary>
    internal static string? ReadString(JsonElement component, string name)
        => component.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads the <c>value</c> of every option of a string select, radio group or checkbox group, in order.</summary>
    internal static List<string> OptionValues(JsonElement component)
        => component.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
            ? [.. options.EnumerateArray().Select(option => ReadString(option, "value")).OfType<string>()]
            : [];

    /// <summary>Reads the <c>value</c> of the options marked <c>default</c>, in order.</summary>
    internal static List<string> DefaultOptionValues(JsonElement component)
        => component.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
            ? [.. options.EnumerateArray().Where(option => ReadBool(option, "default", false)).Select(option => ReadString(option, "value")).OfType<string>()]
            : [];

    /// <summary>Reads the IDs of the <c>default_values</c> of an entity select, in order.</summary>
    internal static List<ulong> DefaultEntityValues(JsonElement component)
    {
        List<ulong> ids = [];
        if (component.TryGetProperty("default_values", out var defaults) && defaults.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in defaults.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("id", out var id)
                    && (id.ValueKind == JsonValueKind.String ? ulong.TryParse(id.GetString(), out var parsed) : id.TryGetUInt64(out parsed)))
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
            }
            while (used.Contains(next));

            used.Add(next);
            writer.WriteNumber("id", next);
        }

        var fields = keepAllFields ? null : ResponseFields.GetValueOrDefault(type);
        foreach (var property in element.EnumerateObject())
        {
            if ((property.NameEquals("id") && IdOf(element) is null) || (fields is not null && Array.IndexOf(fields, property.Name) < 0))
            {
                continue;
            }

            if (Array.IndexOf(ChildProperties, property.Name) >= 0)
            {
                writer.WritePropertyName(property.Name);
                Write(writer, property.Value, used, keepAllFields, ref next);
                continue;
            }

            property.WriteTo(writer);
        }

        if (IsSelect(type))
        {
            if (!element.TryGetProperty("min_values", out _))
            {
                writer.WriteNumber("min_values", 1);
            }

            if (!element.TryGetProperty("max_values", out _))
            {
                writer.WriteNumber("max_values", 1);
            }
        }

        writer.WriteEndObject();
    }

    private static JsonElement Parse(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        return JsonElement.ParseValue(ref reader);
    }
}
