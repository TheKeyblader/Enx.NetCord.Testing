using System.Globalization;
using System.Text.Json;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// Helpers of the dispatches built from a REST resource plus extra fields (<c>GUILD_CREATE</c>, <c>MESSAGE_CREATE</c>…): the REST DTO is
/// serialized once with its generated metadata, then its properties are copied into the dispatch object, so the two shapes never drift apart.
/// </summary>
internal static class DispatchJson
{
    /// <summary>Copies the properties of a serialized JSON object into the object being written, except the excluded names.</summary>
    /// <param name="writer">The writer, inside an object.</param>
    /// <param name="json">The UTF-8 JSON of an object.</param>
    /// <param name="excluded">The property names not to copy.</param>
    public static void CopyProperties(Utf8JsonWriter writer, ReadOnlyMemory<byte> json, params ReadOnlySpan<string> excluded)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!IsExcluded(property.Name, excluded))
            {
                property.WriteTo(writer);
            }
        }
    }

    /// <summary>Writes a snowflake as a JSON string.</summary>
    /// <param name="id">The snowflake.</param>
    /// <returns>The string.</returns>
    public static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Writes an optional snowflake as a JSON string, or <see langword="null"/>.</summary>
    /// <param name="id">The snowflake, or <see langword="null"/>.</param>
    /// <returns>The string, or <see langword="null"/>.</returns>
    public static string? OptionalId(ulong? id) => id is { } value ? Id(value) : null;

    private static bool IsExcluded(string name, ReadOnlySpan<string> excluded)
    {
        foreach (var candidate in excluded)
        {
            if (string.Equals(candidate, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
