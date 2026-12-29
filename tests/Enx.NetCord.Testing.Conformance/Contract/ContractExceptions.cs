using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Conformance.Contract;

/// <summary>
/// The single list of properties and enumeration values the fake may send although the pinned spec does not declare them.
/// </summary>
/// <remarks>
/// Rule: an undeclared property or enumeration value is a bug of the fake unless the official documentation (<c>discord-api-docs</c>)
/// declares it, in which case the spec is incomplete and an entry is added here. Each entry needs a verifiable
/// <see cref="ContractException.Reference"/> (file and line in <c>discord-api-docs</c>), the <see cref="ContractException.Operation"/>
/// that exercises it and a <see cref="ContractException.Task"/>. <c>ContractExceptionsTests</c> fails for an entry the spec now
/// declares, one nothing exercises any more, or one without justification: there are no dead exceptions.
/// </remarks>
internal static partial class ContractExceptions
{
    // Type 16 is listed twice by the spec (the ChannelTypes component and the inline enum of the guild channel), hence two entries.
    private const string MediaChannelType =
        "The documented Channel Types include GUILD_MEDIA (16), which the fake sends for a media channel, but the pinned spec enumerations of channel types stop at GUILD_FORUM (15).";

    private const string MediaChannelTypeReference = "developers/resources/channel.mdx:80";

    /// <summary>Gets the exceptions applied to every conformance scenario.</summary>
    public static IReadOnlyList<ContractException> Default { get; } =
    [
        new(
            Schema: "MessageInteractionResponse",
            Property: "member",
            Justification: "The documented Message Interaction Structure of the deprecated 'interaction' object carries 'member?' (partial guild member) for a message sent in a guild, but the pinned spec schema declares only id, type, name, user and name_localized.",
            Reference: "developers/interactions/receiving-and-responding.mdx:219",
            Operation: "GET /channels/{channel_id}/messages/{message_id}",
            Task: "M2-15B"
        ),
        new(
            Schema: "MessageReferenceType",
            Property: null,
            Justification: "The documented Message Reference Types are DEFAULT (0) and FORWARD (1), which the fake sends on a forwarded message, but the pinned spec enumeration lists DEFAULT only.",
            Reference: "developers/resources/message.mdx:348",
            Operation: "GET /channels/{channel_id}/messages/{message_id}",
            Task: "M1-T-06",
            EnumValue: 1
        ),
        new(
            Schema: "ChannelTypes",
            Property: null,
            Justification: MediaChannelType,
            Reference: MediaChannelTypeReference,
            Operation: "GET /channels/{channel_id}",
            Task: "M1-T-07",
            EnumValue: 16
        ),
        new(
            Schema: "GuildChannelResponse",
            Property: "type",
            Justification: MediaChannelType,
            Reference: MediaChannelTypeReference,
            Operation: "GET /channels/{channel_id}",
            Task: "M1-T-07",
            EnumValue: 16
        ),
        new(
            Schema: "CreatedThreadResponse",
            Property: "message",
            Justification: "The documented response of Start Thread in Forum or Media Channel is a channel 'with a nested message object', which NetCord requires, but the pinned spec schema of the only success response of this route declares no 'message'.",
            Reference: "developers/resources/channel.mdx:694",
            Operation: "POST /channels/{channel_id}/threads",
            Task: "M4-T-01D"
        ),
    ];

    /// <summary>
    /// Statically audits a list of exceptions against the contract: every field filled in, the reference pointing at a line of
    /// <c>discord-api-docs</c>, the schema and operation present in the extract, no duplicate, and the property really undeclared by the
    /// spec, or the schema (or its property) really an enumeration that does not list the value.
    /// </summary>
    /// <param name="exceptions">The list to audit.</param>
    /// <param name="contract">The contract the exceptions apply to.</param>
    /// <returns>One line per problem; empty when the list is sound.</returns>
    public static IReadOnlyList<string> Audit(IReadOnlyList<ContractException> exceptions, OpenApiContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return Audit(exceptions, contract.Validator, contract.Covers);
    }

    /// <summary>Audits a list of exceptions against a validator and a predicate telling which operations the contract describes.</summary>
    /// <param name="exceptions">The list to audit.</param>
    /// <param name="validator">The validator over the component schemas.</param>
    /// <param name="coversOperation">Whether an operation key is in the contract.</param>
    /// <returns>One line per problem; empty when the list is sound.</returns>
    public static IReadOnlyList<string> Audit(
        IReadOnlyList<ContractException> exceptions,
        JsonSchemaValidator validator,
        Func<string, bool> coversOperation
    )
    {
        ArgumentNullException.ThrowIfNull(exceptions);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(coversOperation);

        var problems = new List<string>();
        foreach (var exception in exceptions)
        {
            var (schema, property, justification, reference, operation, task, enumValue) = exception;
            var label = exception.Label;
            if (string.IsNullOrWhiteSpace(schema) || (enumValue is null && string.IsNullOrWhiteSpace(property)))
            {
                problems.Add($"{label}: schema and property are required (or an enumeration value instead of the property)");
                continue;
            }

            if (string.IsNullOrWhiteSpace(justification))
            {
                problems.Add($"{label}: a justification is required");
            }

            if (string.IsNullOrWhiteSpace(task))
            {
                problems.Add($"{label}: a task or user-review point is required");
            }

            if (!DocsReference().IsMatch(reference ?? string.Empty))
            {
                problems.Add($"{label}: the reference '{reference}' must be a discord-api-docs file and line (developers/….mdx:123)");
            }

            if (!coversOperation(operation ?? string.Empty))
            {
                problems.Add($"{label}: the operation '{operation}' is not in the contract extract");
            }

            if (!validator.HasSchema(schema))
            {
                problems.Add($"{label}: the spec has no schema '{schema}'");
            }
            else if (enumValue is { } inlineValue && property is not null)
            {
                if (!validator.HasInlineEnumeration(schema, property))
                {
                    problems.Add($"{label}: the spec schema '{schema}' has no inline enumeration on property '{property}'");
                }
                else if (validator.DeclaresValue(schema, property, inlineValue))
                {
                    problems.Add($"{label}: the spec now declares this value, remove the exception");
                }
            }
            else if (enumValue is { } value)
            {
                if (!validator.IsEnumeration(schema))
                {
                    problems.Add($"{label}: the spec schema '{schema}' is not an enumeration");
                }
                else if (validator.DeclaresValue(schema, value))
                {
                    problems.Add($"{label}: the spec now declares this value, remove the exception");
                }
            }
            else if (validator.Declares(schema, property!))
            {
                problems.Add(
                    validator.AcceptsAnyProperty(schema)
                        ? $"{label}: the spec accepts any property on this schema, remove the exception"
                        : $"{label}: the spec now declares this property, remove the exception"
                );
            }
        }

        problems.AddRange(
            exceptions
                .GroupBy(static e => (e.Schema, e.Property, e.EnumValue))
                .Where(static g => g.Count() > 1)
                .Select(static g => $"{g.First().Label}: registered more than once")
        );
        return problems;
    }

    [GeneratedRegex(@"^developers/.+\.mdx?:[1-9][0-9]*$", RegexOptions.CultureInvariant)]
    private static partial Regex DocsReference();
}
