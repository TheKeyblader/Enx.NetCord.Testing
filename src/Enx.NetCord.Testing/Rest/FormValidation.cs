using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// Shared building blocks for the structural validators of every route family (ADR 0005, step 3). They read no state
/// and only produce the errors Discord produces: <c>50109</c> for a body that is not JSON and <c>50035</c> with the
/// field-level codes of the <c>errors</c> tree (<c>MODEL_TYPE_CONVERT</c>, <c>BASE_TYPE_BAD_TYPE</c>,
/// <c>BASE_TYPE_REQUIRED</c>, <c>BASE_TYPE_BAD_LENGTH</c>, <c>NUMBER_TYPE_COERCE</c>, <c>NUMBER_TYPE_MIN</c>, <c>NUMBER_TYPE_MAX</c>,
/// <c>BOOLEAN_TYPE_CONVERT</c> for a body or a query boolean).
/// </summary>
/// <remarks>
/// Typical validator: <see cref="TryReadJsonObject(FakeRestRequest, out JsonDocument?, out DiscordError?)"/> (disposing the document), read each field with the
/// <c>Read*</c>/<c>TryRead*</c> helpers while collecting errors in one <see cref="FormErrors"/>, then return
/// <see cref="RestValidation.Valid(object?)"/> with a detached record, or
/// <see cref="DiscordError.InvalidFormBody(FormErrors)"/> when <see cref="FormErrors.IsEmpty"/> is false.
/// A route that only needs a snowflake in its path uses <see cref="ValidateRouteSnowflake"/>.
/// </remarks>
internal static class FormValidation
{
    /// <summary>The Discord message of a root that is not a JSON object.</summary>
    internal const string OnlyDictionariesMessage = "Only dictionaries may be used in a ModelType";

    private const int MaxFileTypes = 10;
    private const int MaxFileTypeLength = 16;

    /// <summary>
    /// The enumeration of the <c>ChannelTypes</c> schema Discord checks (UR-004): the thirteen types of the docs (<c>channel.mdx</c>, "Channel Types") plus
    /// <c>6</c>, <c>17</c>, <c>20</c> and <c>21</c>, which the third and fourth runs showed to be inside it. Observed for the <c>type</c> of a channel
    /// (<c>ChannelValidators</c>); the same <c>$ref</c> types the <c>channel_types</c> of a channel select (M2-06B), so the same list, extrapolated.
    /// </summary>
    internal static ReadOnlySpan<int> ChannelTypeEnumeration => [0, 1, 2, 3, 4, 5, 6, 10, 11, 12, 13, 14, 15, 16, 17, 20, 21];

    /// <summary>
    /// The channel types the <c>channel_types</c> of a command option accepts: the spec's <c>ChannelTypes</c> (0-5, 10-15) plus 16 (<c>channel.mdx</c>), refused
    /// otherwise with <c>BASE_TYPE_CHOICES</c> (an older hypothesis, kept as is: it is not <see cref="ChannelTypeEnumeration"/>, which also holds 6, 17, 20 and 21).
    /// </summary>
    internal static ReadOnlySpan<int> CommandChannelTypes => [0, 1, 2, 3, 4, 5, 10, 11, 12, 13, 14, 15, 16];

    /// <summary>Parses a snowflake: decimal digits only, no sign, no whitespace, within 64 bits.</summary>
    /// <param name="raw">The raw text.</param>
    /// <param name="id">The parsed ID on success.</param>
    /// <returns><see langword="true"/> when <paramref name="raw"/> is a snowflake.</returns>
    public static bool TryParseSnowflake(string raw, out ulong id)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    /// <summary>Gets the Discord message for a value that is not a snowflake.</summary>
    /// <param name="raw">The offending value, as sent.</param>
    /// <returns>The message, <c>Value "{raw}" is not snowflake.</c>.</returns>
    public static string NotSnowflakeMessage(string raw) => $"Value \"{raw}\" is not snowflake.";

    /// <summary>Formats integer choices as Discord prints a tuple: <c>(0,)</c> for one value, <c>(0, 5)</c> for several, <c>()</c> for none.</summary>
    /// <param name="choices">The values the field may take, in the order to print.</param>
    /// <returns>The tuple text, without the sentence around it.</returns>
    public static string FormatChoices(ReadOnlySpan<int> choices)
    {
        var builder = new System.Text.StringBuilder("(");
        for (var i = 0; i < choices.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append(choices[i].ToString(CultureInfo.InvariantCulture));
        }

        if (choices.Length == 1)
        {
            builder.Append(',');
        }

        return builder.Append(')').ToString();
    }

    /// <summary>Formats string choices the same way, each in single quotes: <c>('a',)</c> for one value, <c>('a', 'b')</c> for several.</summary>
    /// <param name="choices">The values the field may take, in the order to print.</param>
    /// <returns>The tuple text, without the sentence around it.</returns>
    public static string FormatChoices(ReadOnlySpan<string> choices)
    {
        var builder = new System.Text.StringBuilder("(");
        for (var i = 0; i < choices.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append('\'').Append(choices[i]).Append('\'');
        }

        if (choices.Length == 1)
        {
            builder.Append(',');
        }

        return builder.Append(')').ToString();
    }

    /// <summary>Adds a <c>BASE_TYPE_CHOICES</c> error, <c>Value must be one of (…).</c>, at a path. The only writer of that message for integers.</summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="choices">The values the field may take.</param>
    public static void AddChoices(FormErrors errors, string path, ReadOnlySpan<int> choices)
    {
        ArgumentNullException.ThrowIfNull(errors);
        errors.Add(path, "BASE_TYPE_CHOICES", $"Value must be one of {FormatChoices(choices)}.");
    }

    /// <summary>
    /// Adds a <c>BASE_TYPE_CHOICES</c> error whose values are printed between braces, <c>Value must be one of {0, 2}.</c>, not as the tuple
    /// of <see cref="AddChoices(FormErrors, string, ReadOnlySpan{int})"/>: the form Discord prints for an announcement channel created in a
    /// guild without <c>NEWS</c> (observed, UR-010).
    /// </summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="choices">The values the field may take, in the order to print.</param>
    public static void AddChoiceSet(FormErrors errors, string path, ReadOnlySpan<int> choices)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var values = string.Join(", ", choices.ToArray().Select(choice => choice.ToString(CultureInfo.InvariantCulture)));
        errors.Add(path, "BASE_TYPE_CHOICES", $"Value must be one of {{{values}}}.");
    }

    /// <summary>
    /// Adds an <c>ENUM_TYPE_COERCE</c> error, <c>Value "{shown}" is not a valid enum value.</c>, at a path: the value is not one of the enumeration
    /// of the field. Observed on Discord for the <c>type</c> of a channel (UR-004, second run, steps 7.a and 7.b). The only writer of the message.
    /// </summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="shown">The value as it is quoted: the text of a string, the raw JSON of anything else.</param>
    public static void AddEnumCoerce(FormErrors errors, string path, string shown)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(shown);
        errors.Add(path, "ENUM_TYPE_COERCE", $"Value \"{shown}\" is not a valid enum value.");
    }

    /// <summary>
    /// Reads an optional, nullable integer field that is a <c>$ref</c> to an enumeration of the spec: the value must be one of
    /// <paramref name="enumeration"/>. Absent and <c>null</c> give <see langword="null"/>. Observed on Discord for the <c>type</c> of a channel
    /// (UR-004, runs two to four):
    /// <list type="bullet">
    /// <item><description>a string is read as an integer with surrounding spaces, a sign and <c>_</c> between digits (<c>"00"</c>, <c>"+0"</c>,
    /// <c>"-0"</c>, <c>" 0 "</c>, <c>"0_0"</c> are <c>0</c>); any other string (<c>"x"</c>, <c>""</c>, <c>"0.0"</c>) is
    /// <c>NUMBER_TYPE_COERCE</c> "Value "x" is not int32.";</description></item>
    /// <item><description><c>true</c> is read as <c>1</c>;</description></item>
    /// <item><description>everything else that is not a value of the enumeration (<c>99</c>, <c>99.0</c>, <c>1e3</c>, <c>4294967296</c>, <c>[]</c>,
    /// <c>{}</c>) is <c>ENUM_TYPE_COERCE</c>, a whole number with a fraction or an exponent being quoted as an integer ("99", "1000").</description></item>
    /// </list>
    /// Extrapolated: <c>false</c> is <c>0</c>, a number with a fraction or an exponent is refused even when its value is in the enumeration, a
    /// numeric string beyond <c>int32</c> is <c>ENUM_TYPE_COERCE</c>, and the other enumerations read the same way (their <c>99</c> and
    /// <c>"x"</c> are observed).
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="enumeration">The values of the enumeration.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when absent, <c>null</c> or invalid (an error was then added).</returns>
    public static int? ReadEnumeration(JsonElement root, string name, ReadOnlySpan<int> enumeration, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return ReadEnumerationValue(element, name, enumeration, errors);
    }

    /// <summary>
    /// Reads one value that is a <c>$ref</c> to an enumeration of the spec, the way <see cref="ReadEnumeration"/> reads a property: an item of an array
    /// of enumeration values (<c>channel_types.0</c>) has no property name to look up, only a path.
    /// </summary>
    /// <param name="element">The value; <c>null</c> is not an <c>int32</c> (an array item is not optional).</param>
    /// <param name="path">The path of the value, where the error is added.</param>
    /// <param name="enumeration">The values of the enumeration.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when invalid (an error was then added).</returns>
    public static int? ReadEnumerationValue(JsonElement element, string path, ReadOnlySpan<int> enumeration, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        int? value = null;
        string shown;
        switch (element.ValueKind)
        {
            case JsonValueKind.True or JsonValueKind.False:
                value = element.ValueKind == JsonValueKind.True ? 1 : 0;
                shown = value.Value.ToString(CultureInfo.InvariantCulture);
                break;

            case JsonValueKind.Number:
                shown = element.GetRawText();
                if (element.TryGetInt32(out var number))
                {
                    value = number;
                }
                else if (element.TryGetDouble(out var real) && double.IsInteger(real) && Math.Abs(real) < 1e15)
                {
                    shown = ((long)real).ToString(CultureInfo.InvariantCulture);
                }

                break;

            case JsonValueKind.String:
                shown = element.GetString()!;
                if (!TryNormalizeIntegerText(shown, out var digits))
                {
                    errors.Add(path, "NUMBER_TYPE_COERCE", $"Value \"{shown}\" is not int32.");
                    return null;
                }

                if (int.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                }

                break;

            case JsonValueKind.Array
            or JsonValueKind.Object:
                shown = element.GetRawText();
                break;

            default:
                errors.Add(path, "NUMBER_TYPE_COERCE", $"Value \"{element.GetRawText()}\" is not int32.");
                return null;
        }

        if (value is not { } read || !enumeration.Contains(read))
        {
            AddEnumCoerce(errors, path, shown);
            return null;
        }

        return read;
    }

    // The integer a string spells, as Discord reads it: surrounding spaces, a sign, digits with single underscores between them.
    private static bool TryNormalizeIntegerText(string text, out string normalized)
    {
        normalized = string.Empty;
        var body = text.AsSpan().Trim();
        var start = body.Length > 0 && body[0] is '+' or '-' ? 1 : 0;
        var digits = body[start..];
        if (digits.IsEmpty || digits[0] == '_' || digits[^1] == '_' || digits.IndexOf("__", StringComparison.Ordinal) >= 0)
        {
            return false;
        }

        foreach (var character in digits)
        {
            if (character != '_' && !char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        normalized = string.Concat(body[..start], digits.ToString().Replace("_", string.Empty, StringComparison.Ordinal));
        return true;
    }

    /// <summary>Adds a <c>BASE_TYPE_CHOICES</c> error at a path for a field that takes strings (single-quoted, a hypothesis of form: only the integer tuple is observed).</summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the field.</param>
    /// <param name="choices">The values the field may take.</param>
    public static void AddChoices(FormErrors errors, string path, ReadOnlySpan<string> choices)
    {
        ArgumentNullException.ThrowIfNull(errors);
        errors.Add(path, "BASE_TYPE_CHOICES", $"Value must be one of {FormatChoices(choices)}.");
    }

    /// <summary>Validates that a route parameter is a snowflake.</summary>
    /// <param name="request">The request.</param>
    /// <param name="parameterName">The template parameter name, such as <c>user_id</c>; it is the path of the error.</param>
    /// <returns>The parsed <see cref="ulong"/> as payload, or <c>50035</c> (<c>NUMBER_TYPE_COERCE</c>).</returns>
    public static RestValidation ValidateRouteSnowflake(FakeRestRequest request, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(request);
        var raw = request.RouteParameters[parameterName];
        return TryParseSnowflake(raw, out var id)
            ? RestValidation.Valid(id)
            : DiscordError.InvalidFormBody(new FormErrors().Add(parameterName, "NUMBER_TYPE_COERCE", NotSnowflakeMessage(raw)));
    }

    /// <summary>
    /// Reads a route parameter that must be a snowflake and collects the error instead of returning it, so a route with several IDs
    /// reports them all in one <c>50035</c>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="parameterName">The template parameter name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The ID, or zero when the value is not a snowflake (an error was then added).</returns>
    public static ulong ReadRouteSnowflake(FakeRestRequest request, string parameterName, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(errors);
        var raw = request.RouteParameters[parameterName];
        if (TryParseSnowflake(raw, out var id))
        {
            return id;
        }

        errors.Add(parameterName, "NUMBER_TYPE_COERCE", NotSnowflakeMessage(raw));
        return 0;
    }

    /// <summary>Reads the request body as a JSON object.</summary>
    /// <param name="request">The request.</param>
    /// <param name="document">The document when the body is an object; the caller disposes it and reads <see cref="JsonDocument.RootElement"/>.</param>
    /// <param name="error"><c>50109</c> when there is no body or it is not JSON, or <c>50035</c> <c>MODEL_TYPE_CONVERT</c> at the root when it is not an object.</param>
    /// <returns><see langword="true"/> when the body is a JSON object.</returns>
    public static bool TryReadJsonObject(
        FakeRestRequest request,
        [NotNullWhen(true)] out JsonDocument? document,
        [NotNullWhen(false)] out DiscordError? error
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        return TryReadJsonObject(request.Body, out document, out error);
    }

    /// <summary>Reads a body, or a part of one such as the <c>payload_json</c> of a multipart request, as a JSON object.</summary>
    /// <param name="body">The body, or <see langword="null"/> when the request had none.</param>
    /// <param name="document">The document when the body is an object; the caller disposes it and reads <see cref="JsonDocument.RootElement"/>.</param>
    /// <param name="error"><c>50109</c> when there is no body or it is not JSON, or <c>50035</c> <c>MODEL_TYPE_CONVERT</c> at the root when it is not an object.</param>
    /// <returns><see langword="true"/> when the body is a JSON object.</returns>
    public static bool TryReadJsonObject(
        RestRequestBody? body,
        [NotNullWhen(true)] out JsonDocument? document,
        [NotNullWhen(false)] out DiscordError? error
    )
    {
        if (body is null)
        {
            document = null;
            error = DiscordError.InvalidJson();
            return false;
        }

        if (!body.TryParseJson(out document, out error))
        {
            return false;
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            document = null;
            error = DiscordError.InvalidFormBody(new FormErrors().Add(string.Empty, "MODEL_TYPE_CONVERT", OnlyDictionariesMessage));
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Adds a <c>BASE_TYPE_BAD_TYPE</c> error.</summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The error path.</param>
    /// <param name="expectedType">The expected JSON type, such as <c>string</c>, <c>array</c> or <c>object</c>.</param>
    public static void AddBadType(FormErrors errors, string path, string expectedType)
    {
        ArgumentNullException.ThrowIfNull(errors);
        errors.Add(path, "BASE_TYPE_BAD_TYPE", $"Value must be of type {expectedType}.");
    }

    /// <summary>
    /// Reads an optional permission bitfield: a stringified integer (NetCord, the docs) or an integer (the spec). Anything that is not a
    /// non-negative 64-bit integer is <c>NUMBER_TYPE_COERCE</c> "is not int." (observed for <c>"abc"</c> on the permissions of a role,
    /// UR-024; a negative, too large or non-text value: same, extrapolated). Absent and <c>null</c> give <see langword="null"/>.
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The bits, or <see langword="null"/> when absent, <c>null</c> or invalid (an error was then added).</returns>
    public static ulong? ReadPermissionBits(JsonElement root, string name, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var raw = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
        if (raw is not null && long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return (ulong)value;
        }

        errors.Add(name, "NUMBER_TYPE_COERCE", $"Value \"{raw ?? element.GetRawText()}\" is not int.");
        return null;
    }

    /// <summary>Adds a <c>BASE_TYPE_REQUIRED</c> error.</summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The error path.</param>
    public static void AddRequired(FormErrors errors, string path)
    {
        ArgumentNullException.ThrowIfNull(errors);
        errors.Add(path, "BASE_TYPE_REQUIRED", "This field is required");
    }

    /// <summary>Reads an optional string property: absent gives <see langword="null"/>; any non-string value (including <c>null</c>) is a bad type.</summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when absent or of the wrong type (an error was then added).</returns>
    public static string? ReadOptionalString(JsonElement root, string name, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!root.TryGetProperty(name, out var element))
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            AddBadType(errors, name, "string");
            return null;
        }

        return element.GetString()!;
    }

    /// <summary>
    /// Reads an optional, nullable string property (<c>?string</c>): absent or <c>null</c> are both reported by <paramref name="present"/>
    /// so a caller can tell "not sent" from "cleared"; any other non-string value is a bad type.
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="present">Whether the property was sent (including as <c>null</c>) with a valid type.</param>
    /// <returns>The value, or <see langword="null"/> when absent, <c>null</c> or of the wrong type (an error was then added).</returns>
    public static string? ReadNullableString(JsonElement root, string name, FormErrors errors, out bool present)
    {
        ArgumentNullException.ThrowIfNull(errors);
        present = false;
        if (!root.TryGetProperty(name, out var element))
        {
            return null;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                present = true;
                return null;

            case JsonValueKind.String:
                present = true;
                return element.GetString()!;

            default:
                AddBadType(errors, name, "string");
                return null;
        }
    }

    /// <summary>
    /// Reads an optional, nullable integer property (<c>?integer</c>) and checks its bounds. Like Discord it accepts a JSON integer or a
    /// numeric string; anything else is <c>NUMBER_TYPE_COERCE</c>, a value out of range <c>NUMBER_TYPE_MIN</c>/<c>NUMBER_TYPE_MAX</c>.
    /// Absent and <c>null</c> both give <see langword="null"/> (the field is left as it is).
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="minimum">The inclusive lower bound.</param>
    /// <param name="maximum">The inclusive upper bound.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when absent, <c>null</c> or invalid (an error was then added).</returns>
    public static int? ReadOptionalInteger(JsonElement root, string name, int minimum, int maximum, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        string? raw = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };
        return CoerceInteger(raw, element.GetRawText(), name, minimum, maximum, errors);
    }

    /// <summary>
    /// Reads an optional integer query parameter with the same coercion and bounds as <see cref="ReadOptionalInteger"/>: absent gives
    /// <see langword="null"/>; text that is not an integer is <c>NUMBER_TYPE_COERCE</c>, a value out of range <c>NUMBER_TYPE_MIN</c>/<c>NUMBER_TYPE_MAX</c>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The query parameter name, also the error path.</param>
    /// <param name="minimum">The inclusive lower bound.</param>
    /// <param name="maximum">The inclusive upper bound.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when absent or invalid (an error was then added).</returns>
    public static int? ReadQueryInteger(FakeRestRequest request, string name, int minimum, int maximum, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(errors);
        return request.GetQuery(name) is { } raw ? CoerceInteger(raw, raw, name, minimum, maximum, errors) : null;
    }

    /// <summary>
    /// Reads a route parameter the specification types as an integer (<c>answer_id</c>; the pipeline only reads the snowflakes) with the
    /// coercion and bounds of <see cref="ReadQueryInteger"/>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The template parameter name, also the error path.</param>
    /// <param name="minimum">The inclusive lower bound.</param>
    /// <param name="maximum">The inclusive upper bound.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when invalid (an error was then added).</returns>
    public static int? ReadRouteInteger(FakeRestRequest request, string name, int minimum, int maximum, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(errors);
        var raw = request.RouteParameters[name];
        return CoerceInteger(raw, raw, name, minimum, maximum, errors);
    }

    /// <summary>Reads an optional snowflake query parameter: absent gives <see langword="null"/>; anything else that is not a snowflake is <c>NUMBER_TYPE_COERCE</c>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The query parameter name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The ID, or <see langword="null"/> when absent or invalid (an error was then added).</returns>
    public static ulong? ReadQuerySnowflake(FakeRestRequest request, string name, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(errors);
        if (request.GetQuery(name) is not { } raw)
        {
            return null;
        }

        if (TryParseSnowflake(raw, out var id))
        {
            return id;
        }

        errors.Add(name, "NUMBER_TYPE_COERCE", NotSnowflakeMessage(raw));
        return null;
    }

    /// <summary>
    /// Reads an optional boolean query parameter. NetCord writes the .NET text of a <see cref="bool"/> (<c>True</c>/<c>False</c>), so the match
    /// ignores case; <c>1</c> and <c>0</c> are accepted too. Absent gives <see langword="null"/>; anything else is
    /// <c>BOOLEAN_TYPE_CONVERT</c> "Must be either true or false." at the parameter, the same code and message as a body boolean.
    /// Observed on Discord for <c>GET /guilds/{id}?with_counts=maybe</c> (2026-12-03, UR-004, second run); extrapolated to every
    /// boolean query parameter (<c>with_localizations</c>, <c>with_response</c>, <c>wait</c>, <c>with_components</c>…).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The query parameter name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when absent or invalid (an error was then added).</returns>
    public static bool? ReadQueryBoolean(FakeRestRequest request, string name, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(errors);
        if (request.GetQuery(name) is not { } raw)
        {
            return null;
        }

        if (ReadBooleanText(raw) is { } value)
        {
            return value;
        }

        errors.Add(name, "BOOLEAN_TYPE_CONVERT", "Must be either true or false.");
        return null;
    }

    // The strings read as a boolean, in a query as in a body: true and false whatever their case, 1 and 0.
    private static bool? ReadBooleanText(string text)
    {
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1")
        {
            return true;
        }

        return text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0" ? false : null;
    }

    private static int? CoerceInteger(string? raw, string shown, string name, int minimum, int maximum, FormErrors errors)
    {
        if (raw is null || !long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            errors.Add(name, "NUMBER_TYPE_COERCE", $"Value \"{raw ?? shown}\" is not int.");
            return null;
        }

        if (value < minimum)
        {
            errors.Add(
                name,
                "NUMBER_TYPE_MIN",
                $"int value should be greater than or equal to {minimum.ToString(CultureInfo.InvariantCulture)}."
            );
            return null;
        }

        if (value > maximum)
        {
            errors.Add(
                name,
                "NUMBER_TYPE_MAX",
                $"int value should be less than or equal to {maximum.ToString(CultureInfo.InvariantCulture)}."
            );
            return null;
        }

        return (int)value;
    }

    /// <summary>
    /// Reads an optional, nullable boolean property (<c>?boolean</c>): a JSON boolean, the JSON number <c>1</c> (<see langword="true"/>)
    /// or <c>0</c> (<see langword="false"/>), or one of the strings <c>"true"</c>, <c>"false"</c> (whatever their case), <c>"1"</c> and
    /// <c>"0"</c>. Anything else is <c>BOOLEAN_TYPE_CONVERT</c> "Must be either true or false.".
    /// <para>
    /// Observed on Discord (UR-004): <c>{"nsfw":1}</c> is accepted as <see langword="true"/> (2026-12-03), <c>0</c> as <see langword="false"/>,
    /// <c>2</c>, <c>-1</c>, <c>1.0</c> and <c>1.5</c> are refused, and <c>"x"</c> is <c>BOOLEAN_TYPE_CONVERT</c> (2026-12-06);
    /// <c>"true"</c>, then <c>"false"</c>, <c>"True"</c> and <c>"1"</c> are accepted and <c>"yes"</c> refused (2026-12-27). Extrapolated:
    /// <c>"0"</c> and the other cases of <c>"true"</c> and <c>"false"</c> are accepted, an object and an array are refused.
    /// </para>
    /// Absent and <c>null</c> both give <see langword="null"/> (the field is left as it is).
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The value, or <see langword="null"/> when absent, <c>null</c> or of the wrong type (an error was then added).</returns>
    public static bool? ReadOptionalBoolean(JsonElement root, string name, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number when element.TryGetInt64(out var number) && number is 0 or 1:
                return number == 1;
            case JsonValueKind.String when ReadBooleanText(element.GetString()!) is { } spelled:
                return spelled;
            default:
                errors.Add(name, "BOOLEAN_TYPE_CONVERT", "Must be either true or false.");
                return null;
        }
    }

    // ISO 8601 date-times only, with or without a zone (K: Z or ±hh:mm) and fractional seconds; "O" is what the fake writes, "s" what NetCord sends.
    private static readonly string[] Iso8601Formats =
    [
        "O",
        "s",
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    /// <summary>
    /// Reads an ISO 8601 date-time (a value without an offset is UTC) or adds <c>DATE_TIME_TYPE_PARSE</c>, the code and message observed
    /// on the <c>before</c> of the list of pins (UR-017) and on <c>communication_disabled_until</c> (UR-019). Which other spellings
    /// Discord accepts is not observed: those that are not ISO 8601, such as <c>12/25/2026</c>, are refused.
    /// </summary>
    /// <param name="raw">The text sent.</param>
    /// <param name="path">The error path.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="value">The instant, in UTC, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="raw"/> is an ISO 8601 date-time.</returns>
    public static bool TryReadDateTime(string raw, string path, FormErrors errors, out DateTimeOffset value)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(errors);
        if (
            DateTimeOffset.TryParseExact(
                raw,
                Iso8601Formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out value
            )
        )
        {
            return true;
        }

        errors.Add(path, "DATE_TIME_TYPE_PARSE", $"Could not parse {raw}. Should be ISO8601.");
        return false;
    }

    /// <summary>Checks the length of a string in Unicode code points, as Discord does, and adds <c>BASE_TYPE_BAD_LENGTH</c> when out of range.</summary>
    /// <param name="value">The value.</param>
    /// <param name="path">The error path.</param>
    /// <param name="minLength">The inclusive minimum.</param>
    /// <param name="maxLength">The inclusive maximum.</param>
    /// <param name="errors">The collector.</param>
    /// <returns><see langword="true"/> when the length is in range.</returns>
    public static bool CheckLength(string value, string path, int minLength, int maxLength, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(errors);
        var length = value.EnumerateRunes().Count();
        if (length >= minLength && length <= maxLength)
        {
            return true;
        }

        errors.Add(path, "BASE_TYPE_BAD_LENGTH", $"Must be between {minLength} and {maxLength} in length.");
        return false;
    }

    /// <summary>Checks the length of a string in Unicode code points against an upper bound, and adds <c>BASE_TYPE_MAX_LENGTH</c> when it is longer.</summary>
    /// <param name="value">The value.</param>
    /// <param name="path">The error path.</param>
    /// <param name="maxLength">The inclusive maximum.</param>
    /// <param name="errors">The collector.</param>
    /// <returns><see langword="true"/> when the length is in range.</returns>
    public static bool CheckMaxLength(string value, string path, int maxLength, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(errors);
        return CheckMaxCount(value.EnumerateRunes().Count(), path, maxLength, errors);
    }

    /// <summary>Checks the number of items of an array (or any length) against an upper bound, and adds <c>BASE_TYPE_MAX_LENGTH</c> when it is greater.</summary>
    /// <param name="count">The length.</param>
    /// <param name="path">The error path.</param>
    /// <param name="maxLength">The inclusive maximum.</param>
    /// <param name="errors">The collector.</param>
    /// <returns><see langword="true"/> when the length is in range.</returns>
    public static bool CheckMaxCount(int count, string path, int maxLength, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (count <= maxLength)
        {
            return true;
        }

        errors.Add(path, "BASE_TYPE_MAX_LENGTH", $"Must be {maxLength.ToString(CultureInfo.InvariantCulture)} or fewer in length.");
        return false;
    }

    /// <summary>
    /// Reads an optional array property (<c>?array</c>): absent and <c>null</c> give <see langword="false"/> with no error; any other
    /// value that is not an array is <c>BASE_TYPE_BAD_TYPE</c>.
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="array">The array element on success; it belongs to the caller's document.</param>
    /// <returns><see langword="true"/> when the property is an array.</returns>
    public static bool TryReadArray(JsonElement root, string name, FormErrors errors, out JsonElement array)
    {
        ArgumentNullException.ThrowIfNull(errors);
        array = default;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            AddBadType(errors, name, "array");
            return false;
        }

        array = element;
        return true;
    }

    /// <summary>
    /// Reads the optional <c>file_types</c> of a file upload component or of an <c>ATTACHMENT</c> command option (<c>reference.mdx</c>,
    /// "File Type Filtering"): at most 10 strings of 1 to 16 characters, each a group name or a dot-prefixed extension. Extensions are
    /// normalised to lower case (documented), so each value is judged unique after that; a group name is only taken in lower case. A repeated
    /// value is judged only when every item is valid. The codes are hypotheses.
    /// </summary>
    /// <param name="root">The object that declares <c>file_types</c>; the errors are written under that name.</param>
    /// <param name="errors">The collector, scoped to <paramref name="root"/>.</param>
    /// <returns>The valid values, normalised, in order: empty when absent, <c>null</c>, not an array or too long.</returns>
    public static IReadOnlyList<string> ReadFileTypes(JsonElement root, FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (
            !TryReadArray(root, "file_types", errors, out var array)
            || !CheckMaxCount(array.GetArrayLength(), "file_types", MaxFileTypes, errors)
        )
        {
            return [];
        }

        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var valid = true;
        var unique = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"file_types.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (item.ValueKind != JsonValueKind.String)
            {
                AddBadType(errors, path, "string");
                valid = false;
                continue;
            }

            var fileType = item.GetString()!;
            if (!CheckLength(fileType, path, 1, MaxFileTypeLength, errors))
            {
                valid = false;
            }
            else if (!FileTypeFilter.IsDeclarable(fileType))
            {
                errors.Add(path, "FILE_TYPE_INVALID", "Value must be one of ('image', 'video', 'audio') or a dot-prefixed extension.");
                valid = false;
            }
            else
            {
                var normalized = FileTypeFilter.Normalize(fileType);
                unique &= seen.Add(normalized);
                values.Add(normalized);
            }
        }

        if (valid && !unique)
        {
            errors.Add("file_types", "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
        }

        return values;
    }

    /// <summary>
    /// Reads an optional object property (<c>?object</c>): absent and <c>null</c> give <see langword="false"/> with no error; any other
    /// value that is not an object is <c>MODEL_TYPE_CONVERT</c> at the property.
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="value">The object element on success; it belongs to the caller's document.</param>
    /// <returns><see langword="true"/> when the property is an object.</returns>
    public static bool TryReadObject(JsonElement root, string name, FormErrors errors, out JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(errors);
        value = default;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add(name, "MODEL_TYPE_CONVERT", OnlyDictionariesMessage);
            return false;
        }

        value = element;
        return true;
    }

    /// <summary>
    /// Reads an optional array of snowflakes (<c>?array&lt;snowflake&gt;</c>), strings or numbers, and checks its size and uniqueness. An absent or
    /// <c>null</c> property gives <see langword="null"/>. Each item that is not a snowflake is <c>NUMBER_TYPE_COERCE</c> at <c>name.index</c>;
    /// a size out of range is <c>BASE_TYPE_BAD_LENGTH</c> (with a minimum) or <c>BASE_TYPE_MAX_LENGTH</c>; a repeated ID is <c>BASE_TYPE_ARRAY_UNIQUE</c>
    /// (the code is a hypothesis, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <param name="root">The JSON object.</param>
    /// <param name="name">The property name, also the error path.</param>
    /// <param name="minItems">The inclusive minimum number of items (0 for none).</param>
    /// <param name="maxItems">The inclusive maximum number of items.</param>
    /// <param name="unique">Whether the same ID may not appear twice.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The IDs in order, or <see langword="null"/> when absent, <c>null</c> or invalid (an error was then added).</returns>
    public static IReadOnlyList<ulong>? ReadSnowflakeArray(
        JsonElement root,
        string name,
        int minItems,
        int maxItems,
        bool unique,
        FormErrors errors
    )
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!TryReadArray(root, name, errors, out var array))
        {
            return null;
        }

        var count = array.GetArrayLength();
        if (count < minItems || count > maxItems)
        {
            if (minItems > 0)
            {
                errors.Add(
                    name,
                    "BASE_TYPE_BAD_LENGTH",
                    $"Must be between {minItems.ToString(CultureInfo.InvariantCulture)} and {maxItems.ToString(CultureInfo.InvariantCulture)} in length."
                );
            }
            else
            {
                CheckMaxCount(count, name, maxItems, errors);
            }

            return null;
        }

        var ids = new List<ulong>(count);
        var valid = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (TryReadSnowflake(item, $"{name}.{index.ToString(CultureInfo.InvariantCulture)}", errors, out var id))
            {
                ids.Add(id);
            }
            else
            {
                valid = false;
            }

            index++;
        }

        if (valid && unique && ids.Distinct().Count() != ids.Count)
        {
            errors.Add(name, "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
            return null;
        }

        return valid ? ids : null;
    }

    /// <summary>
    /// Reads a snowflake sent as a JSON string or, like NetCord does for some fields, as a JSON number; anything else,
    /// or text that is not a snowflake, is a <c>NUMBER_TYPE_COERCE</c> error.
    /// </summary>
    /// <param name="element">The value.</param>
    /// <param name="path">The error path.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="id">The parsed ID on success.</param>
    /// <returns><see langword="true"/> when the value is a snowflake.</returns>
    public static bool TryReadSnowflake(JsonElement element, string path, FormErrors errors, out ulong id)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var raw = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString()!,
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
        if (raw is not null && TryParseSnowflake(raw, out id))
        {
            return true;
        }

        errors.Add(path, "NUMBER_TYPE_COERCE", NotSnowflakeMessage(raw ?? element.GetRawText()));
        id = 0;
        return false;
    }
}
