using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>The verdict on one expectation, with what was expected and observed in data and in words.</summary>
/// <param name="Verdict">The verdict.</param>
/// <param name="Alternative">The label of the anticipated alternative that was observed, if any.</param>
/// <param name="Reason">Why it is a mismatch or inconclusive.</param>
/// <param name="Expected">The expectation as data.</param>
/// <param name="Observed">The observation as data.</param>
/// <param name="ExpectedText">The expectation in one line.</param>
/// <param name="ObservedText">The observation in one line.</param>
internal sealed record EvaluationResult(
    Verdict Verdict,
    string? Alternative,
    string? Reason,
    JsonObject Expected,
    JsonObject Observed,
    string ExpectedText,
    string ObservedText
);

/// <summary>Compares a REST response with the expectation of a step: statuses, JSON codes, field errors and body values.</summary>
internal static class ExpectationEvaluator
{
    /// <summary>Evaluates the main expectation, then each named alternative.</summary>
    /// <param name="expectation">The expectation.</param>
    /// <param name="response">The response; it must be a real one (<see cref="RestFailure.None"/>).</param>
    /// <param name="resolve">Gives the ID of a reference, or <see langword="null"/> when it is unknown.</param>
    /// <param name="show">
    /// What may be written of the body (the journal's <see cref="Journal.ThirdPartyFilter"/>): the verdict is judged on what
    /// Discord answered, every value quoted is read from what this returns.
    /// </param>
    public static EvaluationResult Evaluate(
        RestExpectation expectation,
        ProbeRestResponse response,
        Func<Ref, string?> resolve,
        Func<JsonNode?, JsonNode?>? show = null
    )
    {
        var shown = show is null ? response : response with { Json = show(response.Json) };
        var shapes = Shapes(expectation, response.Json, resolve);
        var observed = Observe(shown, expectation, shapes);
        var expected = Describe(expectation, resolve);
        var expectedText = Text(expectation);
        var observedText = ObservedText(shown, expectation, shapes);

        var failures = Check(expectation, response, resolve, shown.Json);
        if (failures.Count == 0)
        {
            return new EvaluationResult(Verdict.Match, null, null, expected, observed, expectedText, observedText);
        }

        foreach (var alternative in expectation.Alternatives)
        {
            if (Check(alternative.Expectation, response, resolve, shown.Json).Count == 0)
            {
                return new EvaluationResult(
                    Verdict.Mismatch,
                    alternative.Label,
                    $"observed the anticipated alternative \"{alternative.Label}\" instead of the expected result ({string.Join("; ", failures)})",
                    expected,
                    observed,
                    expectedText,
                    observedText
                );
            }
        }

        return new EvaluationResult(Verdict.Mismatch, null, string.Join("; ", failures), expected, observed, expectedText, observedText);
    }

    private static List<string> Check(RestExpectation expectation, ProbeRestResponse response, Func<Ref, string?> resolve, JsonNode? shown)
    {
        var failures = new List<string>();
        if (response.Status != expectation.Status)
        {
            failures.Add($"status {response.Status} instead of {expectation.Status}");
            return failures;
        }

        if (expectation.ErrorCode is { } code)
        {
            var observedCode = Number(response.Json, "code");
            if (observedCode != code)
            {
                failures.Add($"code {(observedCode?.ToString(CultureInfo.InvariantCulture) ?? "absent")} instead of {code}");
            }
        }

        var errors = FlattenErrors(response.Json);
        foreach (var field in expectation.Fields)
        {
            if (!errors.TryGetValue(field.Path, out var found) || found.Count == 0)
            {
                failures.Add($"no error on errors.{field.Path}");
                continue;
            }

            if (field.Code is null)
            {
                continue;
            }

            var withCode = found.Where(e => e.Code == field.Code).ToList();
            if (withCode.Count == 0)
            {
                failures.Add($"errors.{field.Path}: code {string.Join("/", found.Select(e => e.Code))} instead of {field.Code}");
            }
            else if (field.Message is not null && withCode.All(e => e.Message != field.Message))
            {
                failures.Add($"errors.{field.Path}: message \"{withCode[0].Message}\" instead of \"{field.Message}\"");
            }
        }

        foreach (var body in expectation.Body)
        {
            var failure = CheckBody(body, response.Json, resolve, shown);
            if (failure is not null)
            {
                failures.Add(failure);
            }
        }

        return failures;
    }

    /// <summary>
    /// Compares one value of a JSON document with its expectation; <see langword="null"/> when it holds. The value a difference
    /// quotes is read from <paramref name="shown"/>, the document as it may be written, when given.
    /// </summary>
    internal static string? CheckBody(BodyExpectation body, JsonNode? json, Func<Ref, string?> resolve, JsonNode? shown = null)
    {
        var exists = JsonPath.TryGet(json, body.Path, out var value);
        var isNull = exists && value is null;
        var ok = body.Value switch
        {
            JsonExpectation.PresentValue => exists && !isNull,
            JsonExpectation.AbsentValue => !exists,
            JsonExpectation.AbsentOrNullValue => !exists || isNull,
            JsonExpectation.Null => isNull,
            JsonExpectation.CountAtMost count => value is JsonArray items && items.Count <= count.Value,
            JsonExpectation.Number number => exists && value is JsonValue v && v.TryGetValue<long>(out var l) && l == number.Value,
            JsonExpectation.Text text => exists && value is JsonValue v && v.TryGetValue<string>(out var s) && s == text.Value,
            JsonExpectation.Flag flag => exists && value is JsonValue v && v.TryGetValue<bool>(out var b) && b == flag.Value,
            JsonExpectation.IsReference reference => exists
                && value is JsonValue v
                && v.TryGetValue<string>(out var s)
                && s == resolve(reference.Reference),
            JsonExpectation.EmojiKept kept => value is JsonValue v
                && v.TryGetValue<string>(out var s)
                && s == $"{kept.Prefix}<:{kept.Emoji.Name}:{resolve(kept.Emoji.Emoji)}>",
            JsonExpectation.Holds holds => value is JsonArray held
                && resolve(holds.Reference) is { } wanted
                && held.Any(e => e is JsonValue v && v.TryGetValue<string>(out var s) && s == wanted),
            JsonExpectation.Words words => value is JsonArray listed && HasWords(listed, words),
            JsonExpectation.RoleWithout role => HoldsNone(value as JsonArray, resolve(role.Role), role.Permissions),
            JsonExpectation.RoleWith role => HoldsAll(value as JsonArray, resolve(role.Role), role.Permissions),
            JsonExpectation.ExactPermissions exact => ElementOf(value as JsonArray, resolve(exact.Id))?["permissions"] is JsonValue bits
                && bits.TryGetValue<string>(out var mask)
                && mask == exact.Value.ToString(CultureInfo.InvariantCulture),
            JsonExpectation.RoleAbove above => PositionOf(value as JsonArray, resolve(above.Higher)) is { } higher
                && PositionOf(value as JsonArray, resolve(above.Lower)) is { } lower
                && higher > lower,
            JsonExpectation.BotRoleAtLeast role => BotIsAt(value as JsonArray, resolve(role.Bot), role.Position),
            JsonExpectation.PermissionBits wanted => Mask(value) is { } held
                && (held & wanted.Permissions) == (wanted.Held ? wanted.Permissions : 0),
            JsonExpectation.Against against => value is JsonValue v
                && v.TryGetValue<long>(out var number)
                && long.TryParse(resolve(against.Bound), NumberStyles.None, CultureInfo.InvariantCulture, out var bound)
                && (against.AtLeast ? number >= bound : number <= bound),
            JsonExpectation.Entry entry => value is JsonObject keyed
                && resolve(entry.Key) is { } key
                && keyed.TryGetPropertyValue(key, out var held)
                && CheckBody(new BodyExpectation(entry.Path, entry.Value), held, resolve) is null,
            JsonExpectation.Item item => ElementOf(value as JsonArray, resolve(item.Id)) is { } element
                && CheckBody(new BodyExpectation(item.Path, item.Value), element, resolve) is null,
            JsonExpectation.Shape shape => ContentShape.Word(exists, value)
                == shape.Kind switch
                {
                    ShapeKind.Empty => "empty",
                    ShapeKind.NotEmpty => "non-empty",
                    _ => "absent",
                },
            JsonExpectation.Bits bits => value is JsonValue v && v.TryGetValue<long>(out var held) && ((held & bits.Mask) != 0) == bits.Set,
            _ => false,
        };

        if (ok)
        {
            return null;
        }

        // A shape is read from the answer itself and quoted as a word: the value never is.
        if (body.Value.IsShape)
        {
            return $"body {body.Path}: {ContentShape.Read(body.Value, json, body.Path, resolve)} instead of {body.Value.Describe()}";
        }

        if (shown is not null)
        {
            exists = JsonPath.TryGet(shown, body.Path, out value);
        }

        // A list searched by ID (every channel of a guild) is too long to be quoted: its element alone is.
        if (body.Value is JsonExpectation.Item searched)
        {
            value = ElementOf(value as JsonArray, resolve(searched.Id));
            exists = value is not null;
        }

        return $"body {body.Path}: {(exists ? (value?.ToJsonString() ?? "null") : "absent")} instead of {body.Value.Describe()}";
    }

    // The paths an expectation (or an alternative) judges by their shape, with the words of the answer: they are never quoted.
    private static Dictionary<string, string> Shapes(RestExpectation expectation, JsonNode? json, Func<Ref, string?> resolve)
    {
        var shapes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var body in expectation.Body.Concat(expectation.Alternatives.SelectMany(a => a.Expectation.Body)))
        {
            if (body.Value.IsShape)
            {
                shapes.TryAdd(body.Path, ContentShape.Read(body.Value, json, body.Path, resolve));
            }
        }

        return shapes;
    }

    internal static JsonObject? ElementOf(JsonArray? list, string? id) =>
        id is null
            ? null
            : list?.OfType<JsonObject>().FirstOrDefault(e => e["id"] is JsonValue v && v.TryGetValue<string>(out var s) && s == id);

    private static long? PositionOf(JsonArray? roles, string? id) =>
        ElementOf(roles, id)?["position"] is JsonValue value && value.TryGetValue<long>(out var position) ? position : null;

    private static bool HasWords(JsonArray list, JsonExpectation.Words words)
    {
        var held = list.OfType<JsonValue>().Select(e => e.TryGetValue<string>(out var s) ? s : null).ToHashSet(StringComparer.Ordinal);
        return words.Held ? words.Values.All(held.Contains) : !words.Values.Any(held.Contains);
    }

    // A proof: false unless the role is found and its permissions can be read.
    private static bool HoldsNone(JsonArray? roles, string? id, ulong permissions) =>
        PermissionsOf(roles, id) is { } held && (held & permissions).IsZero;

    private static bool HoldsAll(JsonArray? roles, string? id, ulong permissions) =>
        PermissionsOf(roles, id) is { } held && (held & permissions) == permissions;

    private static System.Numerics.BigInteger? PermissionsOf(JsonArray? roles, string? id) =>
        id is not null
        && roles?.OfType<JsonObject>().FirstOrDefault(r => r["id"] is JsonValue v && v.TryGetValue<string>(out var s) && s == id)
            is { } role
            ? Mask(role["permissions"])
            : null;

    private static System.Numerics.BigInteger? Mask(JsonNode? permissions) =>
        permissions is JsonValue text
        && text.TryGetValue<string>(out var bits)
        && System.Numerics.BigInteger.TryParse(bits, NumberStyles.None, CultureInfo.InvariantCulture, out var held)
            ? held
            : null;

    // A proof too: false unless the role Discord tags with the bot is found, high enough.
    private static bool BotIsAt(JsonArray? roles, string? bot, long position) =>
        bot is not null
        && roles?.OfType<JsonObject>().FirstOrDefault(r => r["tags"]?["bot_id"]?.ToString() == bot) is { } own
        && own["position"] is JsonValue value
        && value.TryGetValue<long>(out var held)
        && held >= position;

    private static int? Number(JsonNode? json, string name) =>
        json is JsonObject obj && obj[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    /// <summary>The <c>errors</c> tree as a flat map: dotted path of a field to its list of errors.</summary>
    internal static Dictionary<string, List<(string Code, string Message)>> FlattenErrors(JsonNode? json)
    {
        var result = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);
        if (json is JsonObject root && root["errors"] is JsonObject errors)
        {
            Walk(errors, string.Empty, result);
        }

        return result;
    }

    private static void Walk(JsonObject node, string path, Dictionary<string, List<(string, string)>> result)
    {
        foreach (var (name, value) in node)
        {
            if (name == "_errors" && value is JsonArray list)
            {
                var items = new List<(string, string)>();
                foreach (var item in list.OfType<JsonObject>())
                {
                    items.Add((item["code"]?.ToString() ?? string.Empty, item["message"]?.ToString() ?? string.Empty));
                }

                result[path] = items;
            }
            else if (value is JsonObject child)
            {
                Walk(child, path.Length == 0 ? name : path + "." + name, result);
            }
        }
    }

    private static JsonObject Describe(RestExpectation expectation, Func<Ref, string?> resolve)
    {
        _ = resolve;
        var result = new JsonObject { ["status"] = expectation.Status };
        if (expectation.ErrorCode is { } code)
        {
            result["code"] = code;
        }

        if (expectation.Fields.Count > 0)
        {
            var errors = new JsonObject();
            foreach (var field in expectation.Fields)
            {
                errors[field.Path] = new JsonObject { ["code"] = field.Code, ["message"] = field.Message };
            }

            result["errors"] = errors;
        }

        if (expectation.Body.Count > 0)
        {
            var body = new JsonObject();
            foreach (var item in expectation.Body)
            {
                body[item.Path] = item.Value.Describe();
            }

            result["body"] = body;
        }

        if (expectation.Alternatives.Count > 0)
        {
            var alternatives = new JsonObject();
            foreach (var alternative in expectation.Alternatives)
            {
                alternatives[alternative.Label] = Describe(alternative.Expectation, resolve);
            }

            result["alternatives"] = alternatives;
        }

        return result;
    }

    private static JsonObject Observe(ProbeRestResponse response, RestExpectation expectation, Dictionary<string, string> shapes)
    {
        var result = new JsonObject { ["status"] = response.Status };
        if (Number(response.Json, "code") is { } code)
        {
            result["code"] = code;
        }

        var errors = FlattenErrors(response.Json);
        if (errors.Count > 0)
        {
            var node = new JsonObject();
            foreach (var (path, items) in errors)
            {
                var array = new JsonArray();
                foreach (var (itemCode, message) in items)
                {
                    array.Add(new JsonObject { ["code"] = itemCode, ["message"] = message });
                }

                node[path] = array;
            }

            result["errors"] = node;
        }

        var paths = expectation
            .Body.Select(b => b.Path)
            .Concat(expectation.Alternatives.SelectMany(a => a.Expectation.Body.Select(b => b.Path)))
            .Distinct();
        var body = new JsonObject();
        foreach (var path in paths)
        {
            body[path] =
                shapes.TryGetValue(path, out var shape) ? shape
                : JsonPath.TryGet(response.Json, path, out var value) ? value?.DeepClone()
                : "absent";
        }

        if (body.Count > 0)
        {
            result["body"] = body;
        }

        return result;
    }

    /// <summary>One line for the expectation: <c>400, code 50035, errors.name: NUMBER_TYPE_MIN</c>.</summary>
    internal static string Text(RestExpectation expectation)
    {
        var parts = new List<string> { expectation.Status.ToString(CultureInfo.InvariantCulture) };
        if (expectation.ErrorCode is { } code)
        {
            parts.Add($"code {code}");
        }

        foreach (var field in expectation.Fields)
        {
            parts.Add(
                field.Code is null
                    ? $"errors.{field.Path}: any"
                    : $"errors.{field.Path}: {field.Code}" + (field.Message is null ? string.Empty : $" \"{field.Message}\"")
            );
        }

        foreach (var body in expectation.Body)
        {
            parts.Add($"{body.Path} = {body.Value.Describe()}");
        }

        var text = string.Join(", ", parts);
        foreach (var alternative in expectation.Alternatives)
        {
            text += $" (or \"{alternative.Label}\": {Text(alternative.Expectation)})";
        }

        return text;
    }

    private static string ObservedText(ProbeRestResponse response, RestExpectation expectation, Dictionary<string, string> shapes)
    {
        var parts = new List<string> { response.Status.ToString(CultureInfo.InvariantCulture) };
        if (Number(response.Json, "code") is { } code)
        {
            parts.Add($"code {code}");
        }

        foreach (var (path, items) in FlattenErrors(response.Json))
        {
            foreach (var (itemCode, message) in items)
            {
                parts.Add($"errors.{path}: {itemCode} \"{message}\"");
            }
        }

        var paths = expectation
            .Body.Select(b => b.Path)
            .Concat(expectation.Alternatives.SelectMany(a => a.Expectation.Body.Select(b => b.Path)))
            .Distinct();
        foreach (var path in paths)
        {
            var observed =
                shapes.TryGetValue(path, out var shape) ? shape
                : JsonPath.TryGet(response.Json, path, out var value) ? (value?.ToJsonString() ?? "null")
                : "absent";
            parts.Add($"{path} = {observed}");
        }

        return string.Join(", ", parts);
    }
}
