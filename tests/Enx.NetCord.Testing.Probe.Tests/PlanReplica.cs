using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// A Discord that answers every REST step of a plan with what the step expects first (its main expectation), and every setup and
/// cleanup request with a success. It is the replica of a Discord that replies with the main expectation: a run against it must
/// match every REST step, whatever the scenario. <see cref="Overrides"/> replaces the answer of one step, to try a named alternative.
/// </summary>
internal sealed partial class PlanReplica(ProbePlan plan, ProbeConfiguration configuration)
{
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private int _setupCalls;
    private long _next = 700000000000000000L;

    /// <summary>The answer to give to a step instead of its main expectation, by step number.</summary>
    public Dictionary<string, ProbeRestResponse> Overrides { get; } = new(StringComparer.Ordinal);

    /// <summary>What to change in the answer built for a step, by step number: the IDs it holds are those of the run.</summary>
    public Dictionary<string, Action<JsonNode>> Rewrites { get; } = new(StringComparer.Ordinal);

    /// <summary>The value every captured secret gets, instead of a new long one each time.</summary>
    public string? SecretValue { get; set; }

    /// <summary>The text a value expected as non-empty holds.</summary>
    public string NotEmptyText { get; init; } = "replica";

    /// <summary>The ID of a resource or of a capture, by the label of its reference.</summary>
    public string IdOf(string label) => _ids[label];

    /// <summary>The same, or <see langword="null"/> when nothing gave it one (a gesture that was skipped).</summary>
    public string? FindId(string label) => _ids.GetValueOrDefault(label);

    /// <summary>Gives a reference the ID of what a test made itself (the message of a gesture).</summary>
    public void Know(string label, string id) => _ids[label] = id;

    /// <summary>Answers a request of the run.</summary>
    public ProbeRestResponse Answer(ProbeRestRequest request)
    {
        if (request.Step == "setup")
        {
            var resource = plan.Setup[_setupCalls++];
            var id = NewId();
            _ids[resource.Reference.Label] = id;
            var created = new JsonObject { ["id"] = id };
            NameTheAuthor(request, created);
            return Replies.Json(201, created.ToJsonString());
        }

        if (request.IsCleanup)
        {
            return Replies.Json(200, "{}");
        }

        var step = plan.Steps.Single(s => s.Number == request.Step);
        if (Overrides.TryGetValue(step.Number, out var overridden))
        {
            Define(step);
            return overridden;
        }

        if (step.Series is not null)
        {
            throw new NotSupportedException($"The replica does not answer the series of step {step.Number}.");
        }

        Define(step);
        return Build(step.Expectation!, step, request);
    }

    // Discord names the author of a message it creates, and the guard reads it (ADR 0015, amendment 15G).
    private static void NameTheAuthor(ProbeRestRequest request, JsonNode created)
    {
        if (
            created is JsonObject message
            && !message.ContainsKey("author")
            && MessageRoutes.Classify(request.Method, request.Path)?.Kind == MessageRouteKind.ChannelCreate
        )
        {
            message["author"] = new JsonObject { ["id"] = Ids.Bot };
        }
    }

    /// <summary>Gives each reference the step captures an ID, remembered for the steps that compare with it.</summary>
    private void Define(ProbeStep step)
    {
        foreach (var capture in step.Captures)
        {
            if (capture.Reference is { } reference)
            {
                _ids[reference.Label] = NewId();
            }
        }
    }

    private ProbeRestResponse Build(RestExpectation expectation, ProbeStep step, ProbeRestRequest request)
    {
        if (expectation.Status == 204)
        {
            return Replies.Empty(204);
        }

        JsonNode? root = expectation.Body.Any(b => b.Path.StartsWith('[')) ? new JsonArray() : new JsonObject();
        if (expectation.Status >= 400)
        {
            root = new JsonObject { ["message"] = "replica" };
            if (expectation.ErrorCode is { } code)
            {
                root["code"] = code;
            }
        }

        foreach (var onField in expectation.Fields.GroupBy(f => f.Path))
        {
            var index = 0;
            foreach (var field in onField)
            {
                Set(
                    ref root,
                    $"errors.{field.Path}._errors[{index++}]",
                    new JsonObject { ["code"] = field.Code ?? "REPLICA", ["message"] = field.Message ?? "replica" }
                );
            }
        }

        foreach (var body in expectation.Body)
        {
            switch (body.Value)
            {
                case JsonExpectation.Number number:
                    Set(ref root, body.Path, JsonValue.Create(number.Value));
                    break;
                case JsonExpectation.Text text:
                    Set(ref root, body.Path, JsonValue.Create(text.Value));
                    break;
                case JsonExpectation.Flag flag:
                    Set(ref root, body.Path, JsonValue.Create(flag.Value));
                    break;
                case JsonExpectation.Null:
                    Set(ref root, body.Path, null);
                    break;
                case JsonExpectation.CountAtMost when body.Path == "$":
                    root = new JsonArray();
                    break;
                case JsonExpectation.CountAtMost:
                    Set(ref root, body.Path, new JsonArray());
                    break;
                case JsonExpectation.PresentValue:
                    Set(ref root, body.Path, JsonValue.Create("replica"));
                    break;
                case JsonExpectation.IsReference reference:
                    Set(ref root, body.Path, JsonValue.Create(Resolve(reference.Reference)));
                    break;
                case JsonExpectation.EmojiKept kept:
                    Set(ref root, body.Path, JsonValue.Create($"{kept.Prefix}<:{kept.Emoji.Name}:{Resolve(kept.Emoji.Emoji)}>"));
                    break;
                // Several expectations may read one list of IDs: each one adds its own.
                case JsonExpectation.Holds holds:
                    if (JsonPath.TryGet(root, body.Path, out var ids) && ids is JsonArray held1)
                    {
                        held1.Add(JsonValue.Create(Resolve(holds.Reference)));
                    }
                    else
                    {
                        Set(ref root, body.Path, new JsonArray(Resolve(holds.Reference)));
                    }

                    break;
                case JsonExpectation.Shape { Kind: ShapeKind.Empty }:
                    Set(ref root, body.Path, JsonValue.Create(string.Empty));
                    break;
                case JsonExpectation.Shape { Kind: ShapeKind.NotEmpty }:
                    Set(ref root, body.Path, JsonValue.Create(NotEmptyText));
                    break;
                // Several expectations may read the bits of one number: each one adds or clears its own.
                case JsonExpectation.Bits bits:
                    var held = JsonPath.TryGet(root, body.Path, out var written) ? written!.GetValue<long>() : 0;
                    Set(ref root, body.Path, JsonValue.Create(bits.Set ? held | (bits.Mask & -bits.Mask) : held & ~bits.Mask));
                    break;
                case JsonExpectation.Item { Value: JsonExpectation.Shape shape } item when body.Path == "$":
                    var content = shape.Kind == ShapeKind.Empty ? string.Empty : NotEmptyText;
                    root = new JsonArray(new JsonObject { ["id"] = Resolve(item.Id), [item.Path] = content });
                    break;
                // Several expectations may read the elements of one list: each one completes its own.
                case JsonExpectation.Item { Value: JsonExpectation.Text or JsonExpectation.Number or JsonExpectation.IsReference } item
                    when body.Path != "$":
                    var list = JsonPath.TryGet(root, body.Path, out var found) && found is JsonArray array ? array : [];
                    var wanted = Resolve(item.Id);
                    var element = list.OfType<JsonObject>().FirstOrDefault(e => e["id"]?.ToString() == wanted);
                    if (element is null)
                    {
                        element = new JsonObject { ["id"] = wanted };
                        list.Add(element);
                    }

                    element[item.Path] = item.Value switch
                    {
                        JsonExpectation.Text value => JsonValue.Create(value.Value),
                        JsonExpectation.IsReference reference => JsonValue.Create(Resolve(reference.Reference)),
                        _ => JsonValue.Create(((JsonExpectation.Number)item.Value).Value),
                    };
                    if (list.Parent is null)
                    {
                        Set(ref root, body.Path, list);
                    }

                    break;
                // A role listed without any permission holds none of the bits the step excludes.
                case JsonExpectation.RoleWithout without when body.Path == "$":
                    var roles = root as JsonArray ?? new JsonArray();
                    roles.Add(new JsonObject { ["id"] = Resolve(without.Role), ["permissions"] = "0" });
                    root = roles;
                    break;
                case JsonExpectation.RoleWith with when body.Path == "$":
                    var granting = root as JsonArray ?? new JsonArray();
                    granting.Add(
                        new JsonObject
                        {
                            ["id"] = Resolve(with.Role),
                            ["permissions"] = with.Permissions.ToString(CultureInfo.InvariantCulture),
                        }
                    );
                    root = granting;
                    break;
                case JsonExpectation.ExactPermissions exact when body.Path == "$":
                    var masked = root as JsonArray ?? new JsonArray();
                    masked.Add(
                        new JsonObject { ["id"] = Resolve(exact.Id), ["permissions"] = exact.Value.ToString(CultureInfo.InvariantCulture) }
                    );
                    root = masked;
                    break;
                // The two roles are listed with positions in the order asked; a role already listed keeps its own.
                case JsonExpectation.RoleAbove above when body.Path == "$":
                    var ranked = root as JsonArray ?? new JsonArray();
                    Rank(ranked, Resolve(above.Higher), 10);
                    Rank(ranked, Resolve(above.Lower), 1);
                    root = ranked;
                    break;
                case JsonExpectation.BotRoleAtLeast role:
                    var own = new JsonObject
                    {
                        ["id"] = NewId(),
                        ["position"] = role.Position,
                        ["tags"] = new JsonObject { ["bot_id"] = Resolve(role.Bot) },
                    };
                    Set(ref root, "[1]", own);
                    break;
            }
        }

        foreach (var capture in step.Captures)
        {
            // A refusal creates nothing: the error body carries no ID (and writing one could replace the body).
            if (capture.OnlyIfCreated && expectation.Status >= 400)
            {
                continue;
            }

            // The position of one role: it is listed with the others, at 5 unless an expectation already ranked it.
            if (capture.PositionOf is { } role && capture.Reference is { } place)
            {
                var listed = root as JsonArray ?? new JsonArray();
                var id = Resolve(role);
                var element = ExpectationEvaluator.ElementOf(listed, id);
                if (element is null)
                {
                    element = new JsonObject { ["id"] = id };
                    listed.Add(element);
                }

                element["position"] ??= 5;
                _ids[place.Label] = element["position"]!.ToString();
                root = listed;
                continue;
            }

            // The positions of roles are the whole list of the response, not a value to write in it.
            // A value only expected to be there is one too: the steps that compare with the capture read it.
            if (
                capture.RolePositions is null
                && capture.Reference is { } reference
                && !expectation.Body.Any(b => b.Path == capture.Path && b.Value is not JsonExpectation.PresentValue)
            )
            {
                // An ID the expectations already wrote there (an element of a list) is the value captured: it is not overwritten.
                if (JsonPath.TryGet(root, capture.Path, out var held) && held?.ToString() is { } text && text.All(char.IsAsciiDigit))
                {
                    _ids[reference.Label] = text;
                }
                else
                {
                    Set(ref root, capture.Path, JsonValue.Create(_ids[reference.Label]));
                }
            }
            else if (capture.Secret is not null)
            {
                Set(ref root, capture.Path, JsonValue.Create(SecretValue ?? "replica-secret-" + NewId()));
            }
        }

        if (expectation.Status < 400)
        {
            NameTheAuthor(request, root!);
        }

        Rewrites.GetValueOrDefault(step.Number)?.Invoke(root!);
        return Replies.Json(expectation.Status, root!.ToJsonString());
    }

    private static void Rank(JsonArray roles, string id, int position)
    {
        if (ExpectationEvaluator.ElementOf(roles, id) is null)
        {
            roles.Add(new JsonObject { ["id"] = id, ["position"] = position });
        }
    }

    /// <summary>The value the replica gives a reference.</summary>
    public string Resolve(Ref reference) =>
        reference.Kind switch
        {
            RefKind.Configured => configuration.Get(reference.ConfigurationKey!)!,
            RefKind.Application => Ids.App,
            RefKind.Bot => Ids.Bot,
            RefKind.Unknown => "1",
            _ => _ids[reference.Label],
        };

    private string NewId() => (_next++).ToString(CultureInfo.InvariantCulture);

    /// <summary>Writes a value at a dotted path (<c>errors.name._errors[0]</c>, <c>[0].id</c>), creating the objects and arrays on the way.</summary>
    internal static void Set(ref JsonNode? root, string path, JsonNode? value)
    {
        var steps = new List<object>();
        foreach (var token in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Segment().Match(token);
            if (match.Groups["name"].Value is { Length: > 0 } name)
            {
                steps.Add(name);
            }

            foreach (Capture index in match.Groups["index"].Captures)
            {
                steps.Add(int.Parse(index.Value, CultureInfo.InvariantCulture));
            }
        }

        root = Assign(root, steps, 0, value);
    }

    private static JsonNode? Assign(JsonNode? node, List<object> steps, int position, JsonNode? value)
    {
        if (position == steps.Count)
        {
            return value;
        }

        if (steps[position] is string name)
        {
            var obj = node as JsonObject ?? new JsonObject();
            if (position + 1 == steps.Count)
            {
                obj[name] = value; // the last step: a JSON null must be written, not skipped
                return obj;
            }

            var existing = obj[name];
            var updated = Assign(existing, steps, position + 1, value);
            if (!ReferenceEquals(existing, updated))
            {
                obj[name] = updated;
            }

            return obj;
        }

        var index = (int)steps[position];
        var array = node as JsonArray ?? new JsonArray();
        while (array.Count <= index)
        {
            array.Add(null);
        }

        var current = array[index];
        var changed = Assign(current, steps, position + 1, value);
        if (!ReferenceEquals(current, changed))
        {
            array[index] = changed;
        }

        return array;
    }

    [GeneratedRegex(@"^(?<name>[^\[\]]*)(\[(?<index>\d+)\])*$")]
    private static partial Regex Segment();
}
