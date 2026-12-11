using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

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

    /// <summary>
    /// The <c>member</c> of a reaction or typing event: the member object of the REST routes, with its user, in a guild only (shared by
    /// <see cref="ChannelDispatches"/> and <see cref="ReactionDispatches"/>).
    /// </summary>
    /// <param name="guildId">The guild, or <see langword="null"/>.</param>
    /// <param name="member">The membership, or <see langword="null"/>.</param>
    /// <param name="user">The user the state attached, or <see langword="null"/>.</param>
    /// <returns>The DTO, or <see langword="null"/>.</returns>
    public static GuildMemberResponse? FullMember(ulong? guildId, MemberSnapshot? member, UserSnapshot? user)
        => guildId is not null && member is not null && user is not null ? MemberWire.ToMember(new MemberDetails(member, user)) : null;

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
