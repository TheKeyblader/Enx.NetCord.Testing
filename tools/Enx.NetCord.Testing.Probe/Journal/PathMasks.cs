using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>
/// Secrets recognized by where they sit, not by their value, because they can be too short for the registry of
/// <see cref="Redactor"/>: the <c>vanity_url_code</c> of a guild, the code of an invite of less than
/// <see cref="Redactor.MinimumSecretLength"/> characters (longer ones are registered and numbered), and both values of an audit log
/// change of either. Applied to what is written or quoted only: the expectations judge the answer itself.
/// </summary>
internal static class PathMasks
{
    /// <summary>What stands for the code of an invite too short for the registry.</summary>
    public const string Invite = "<redacted:invite>";

    /// <summary>What stands for the vanity code of a guild.</summary>
    public const string VanityCode = "<redacted:vanity-code>";

    private const string InvitePath = "/invites/";

    /// <summary>Masks <paramref name="node"/> in place; true when something was masked.</summary>
    public static bool Mask(JsonNode? node)
    {
        var masked = false;
        switch (node)
        {
            case JsonObject obj:
                masked |= Replace(obj, "vanity_url_code", VanityCode, static _ => true);
                // A change in an audit log entry names what it changed beside its values. Any length: nothing registered them.
                if (Text(obj["key"]) is { } key && key is "vanity_url_code" or "code")
                {
                    var placeholder = key == "code" ? Invite : VanityCode;
                    masked |= Replace(obj, "old_value", placeholder, static _ => true);
                    masked |= Replace(obj, "new_value", placeholder, static _ => true);
                }

                // An invite lets whoever reads its code into the guild. The code of an error is a number, not a string.
                if (obj.ContainsKey("channel") || obj.ContainsKey("channel_id") || obj.ContainsKey("guild"))
                {
                    masked |= Replace(obj, "code", Invite, IsShort);
                }

                // The route of a request: /invites/{code}.
                if (
                    Text(obj["path"]) is { } path
                    && path.StartsWith(InvitePath, StringComparison.Ordinal)
                    && IsShort(path[InvitePath.Length..])
                )
                {
                    obj["path"] = InvitePath + Invite;
                    masked = true;
                }

                foreach (var (_, value) in obj)
                {
                    masked |= Mask(value);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    masked |= Mask(item);
                }

                break;
        }

        return masked;
    }

    /// <summary>A masked copy of <paramref name="node"/>, or <paramref name="node"/> itself when there is nothing to mask.</summary>
    public static JsonNode? Masked(JsonNode? node)
    {
        var copy = node?.DeepClone();
        return Mask(copy) ? copy : node;
    }

    private static bool IsShort(string code) =>
        code.Length is > 0 and < Redactor.MinimumSecretLength && !code.StartsWith('<') && !code.Contains('/');

    private static bool Replace(JsonObject obj, string name, string placeholder, Func<string, bool> when)
    {
        if (Text(obj[name]) is not { Length: > 0 } text || text == placeholder || !when(text))
        {
            return false;
        }

        obj[name] = placeholder;
        return true;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
