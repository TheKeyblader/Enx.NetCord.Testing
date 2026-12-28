using System.Globalization;

namespace Enx.NetCord.Testing.Conformance.Contract;

/// <summary>
/// Something the fake may send although the pinned OpenAPI spec does not allow it on <see cref="Schema"/>, because Discord documents it
/// elsewhere: an undeclared <see cref="Property"/>; an <see cref="EnumValue"/> an enumeration does not list; or, with both, an
/// <see cref="EnumValue"/> the inline <c>enum</c> of a declared <see cref="Property"/> does not list. Registered in
/// <see cref="ContractExceptions"/>; the strict validator rejects every other undeclared property and unlisted value.
/// </summary>
/// <param name="Schema">
/// The component schema the spec leaves incomplete (for example <c>GuildMemberResponse</c>). For a property, it matches any schema reached
/// through a <c>$ref</c>, <c>allOf</c> or a valid <c>oneOf</c> branch at the node that carries the property. For an enumeration value, it is
/// the enumeration itself (for example <c>MessageReferenceType</c>), reached through its <c>$ref</c>. For the inline <c>enum</c> of a
/// property, it is the component whose own <c>properties</c> list it (for example <c>GuildChannelResponse</c>).
/// </param>
/// <param name="Property">The JSON property name, or <see langword="null"/> for a value of an enumeration component.</param>
/// <param name="Justification">Why it is legitimate and the spec incomplete, in a sentence.</param>
/// <param name="Reference">The official documentation that declares it: <c>discord-api-docs</c> path and line (<c>developers/…/resource.mdx:123</c>).</param>
/// <param name="Operation">A route key (<c>METHOD /template</c>) whose 2xx response carries it in the fake; proves the exception is exercised.</param>
/// <param name="Task">The roadmap task or <c>docs/user-review.md</c> point that tracks the gap (for example <c>PAR-SPEC-01</c>).</param>
/// <param name="EnumValue">The integer value the enumeration does not list, or <see langword="null"/> for an undeclared property.</param>
internal sealed record ContractException(
    string Schema,
    string? Property,
    string Justification,
    string Reference,
    string Operation,
    string Task,
    long? EnumValue = null
)
{
    /// <summary>Gets the short name of the exception in messages: <c>Schema.property</c>, <c>Schema=value</c> or <c>Schema.property=value</c>.</summary>
    public string Label
    {
        get
        {
            var target = Property is null ? Schema : $"{Schema}.{Property}";
            return EnumValue is { } value ? string.Create(CultureInfo.InvariantCulture, $"{target}={value}") : target;
        }
    }
}
