using System.Text.Json;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>
/// The guard of what a raw frame targets (ADR 0015 sections 7.3 and 7.9). A frame a scenario writes as text holds no ID at all
/// (<see cref="HoldsLiteralId"/>, checked at plan time); only a frame of op 4 or op 8 cites some, and its <c>d</c> is judged when it
/// is sent: <c>guild_id</c> is a guild of the whitelist, <c>user_ids</c> are configured accounts or the bot, <c>channel_id</c> is one
/// ID or <c>null</c>, and nothing else holds an ID. A cited value is an ID or nothing, so no frame can carry a token.
/// <para>Pure: the caller says which guilds and accounts are allowed. The file is reviewed line by line, like <c>TargetPolicy</c>.</para>
/// </summary>
internal static partial class FrameTargets
{
    // Update Voice State and Request Guild Members: the two commands whose point needs an ID.
    private static bool MayCite(int op) => op is 4 or 8;

    /// <summary>True for a text that may be the value of a reference in a frame: an ID, or the sentinel.</summary>
    public static bool IsSnowflake(string value) => value.Length is > 0 and <= 20 && value.All(char.IsAsciiDigit);

    /// <summary>
    /// True when a text written by a scenario holds an ID: 15 digits in a row, in the text itself or, when it is JSON, in one of
    /// its strings once unescaped.
    /// </summary>
    public static bool HoldsLiteralId(string text)
    {
        if (LongDigits().IsMatch(text))
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return HoldsId(document.RootElement);
        }
        catch (JsonException)
        {
            // Not JSON: a malformed frame is the point of some steps, and its text holds no run of digits.
            return false;
        }
    }

    /// <summary>Why a frame that cites IDs is not sent, or <see langword="null"/> when it may be. No ID is quoted.</summary>
    /// <param name="op">The opcode.</param>
    /// <param name="data">The <c>d</c> as it would leave.</param>
    /// <param name="guild">True for a guild the frame may name.</param>
    /// <param name="account">True for an account the frame may name.</param>
    public static string? Refusal(int op, string data, Func<string, bool> guild, Func<string, bool> account)
    {
        if (!MayCite(op))
        {
            return "Only op 4 and op 8 cite IDs in a frame.";
        }

        using var document = JsonDocument.Parse(data);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return "The d of a frame that cites IDs must be an object.";
        }

        // Every property is judged, a name written twice included.
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var value = property.Value;
            switch (property.Name)
            {
                case "guild_id":
                    if (!IsNamed(value, guild))
                    {
                        return "The guild_id of a frame is neither a guild of the whitelist (Guilds:*) nor the sentinel 1.";
                    }

                    break;
                case "user_ids":
                    var allowed =
                        value.ValueKind == JsonValueKind.Array
                            ? value.EnumerateArray().All(entry => IsNamed(entry, account))
                            : IsNamed(value, account);
                    if (!allowed)
                    {
                        return "The user_ids of a frame name something else than the accounts of Users:*, the bot and the sentinel 1.";
                    }

                    break;
                case "channel_id":
                    if (value.ValueKind != JsonValueKind.Null && !IsNamed(value, IsSnowflake))
                    {
                        return "The channel_id of a frame must be one ID or null.";
                    }

                    break;
                default:
                    if (LongDigits().IsMatch(property.Name) || HoldsId(value))
                    {
                        return $"A frame only cites IDs as guild_id, channel_id and user_ids, not as '{property.Name}'.";
                    }

                    break;
            }
        }

        return null;
    }

    // A string only: a number would be read by Discord as well, and no reference renders one.
    private static bool IsNamed(JsonElement value, Func<string, bool> allowed) =>
        value.ValueKind == JsonValueKind.String
        && value.GetString() is { } id
        && IsSnowflake(id)
        && (id == TargetPolicy.Sentinel || allowed(id));

    private static bool HoldsId(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Any(p => LongDigits().IsMatch(p.Name) || HoldsId(p.Value)),
            JsonValueKind.Array => element.EnumerateArray().Any(HoldsId),
            JsonValueKind.String => LongDigits().IsMatch(element.GetString()!),
            JsonValueKind.Number => LongDigits().IsMatch(element.GetRawText()),
            _ => false,
        };

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LongDigits();
}
