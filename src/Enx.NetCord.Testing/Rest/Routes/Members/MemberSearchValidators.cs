using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Members;

/// <summary>
/// Structural validator of <c>POST /guilds/{guild_id}/members-search</c> (ADR 0005, step 3). The route is not in the specification:
/// the body is what NetCord's <c>GuildUsersSearchPaginationProperties</c> writes (<c>or_query</c>, <c>and_query</c>, <c>limit</c> and a
/// <c>before</c> or <c>after</c> cursor), and the rules below are hypotheses (see the parity row).
/// </summary>
internal static class MemberSearchValidators
{
    /// <summary>The page size when the body has no <c>limit</c> (hypothesis: the size Discord's own client asks for).</summary>
    internal const int DefaultLimit = 25;

    /// <summary>The largest page size (NetCord's default, hypothesis for Discord's cap).</summary>
    internal const int MaxLimit = 1000;

    /// <summary>
    /// Validates the guild ID, <c>limit</c> (1-1000, default 25), the two query objects and the cursor. Each side holds terms keyed by
    /// <c>user_id</c> and <c>usernames</c> (<c>or_query</c>), <c>role_ids</c> (<c>or_query</c> and <c>and_query</c>),
    /// <c>guild_joined_at</c> (<c>range</c> with <c>gte</c>/<c>lte</c>, in Unix milliseconds) and <c>safety_signals</c>; a key the fake
    /// does not know is ignored. <c>before</c> wins over <c>after</c> when both are sent.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="SearchMembersInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateSearch(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var guildId = FormValidation.ReadRouteSnowflake(request, "guild_id", errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            var root = document.RootElement;
            var and = ReadTerms(root, "and_query", errors);
            var or = ReadTerms(root, "or_query", errors);
            var limit = FormValidation.ReadOptionalInteger(root, "limit", 1, MaxLimit, errors);
            var before = ReadCursor(root, "before", errors);
            var after = ReadCursor(root, "after", errors);

            if (!errors.IsEmpty)
            {
                return DiscordError.InvalidFormBody(errors);
            }

            var direction = before is null ? MemberSearchDirection.After : MemberSearchDirection.Before;
            return RestValidation.Valid(new SearchMembersInput(guildId, and, or, limit ?? DefaultLimit, before ?? after, direction));
        }
    }

    private static MemberSearchTerms ReadTerms(JsonElement root, string name, FormErrors errors)
    {
        if (!FormValidation.TryReadObject(root, name, errors, out var query))
        {
            return MemberSearchTerms.None;
        }

        var terms = MemberSearchTerms.None;

        if (FormValidation.TryReadObject(query, "user_id", errors.Scope(name), out var userId))
        {
            var ids = FormValidation.ReadSnowflakeArray(
                userId,
                "or_query",
                0,
                int.MaxValue,
                unique: false,
                errors.Scope($"{name}.user_id")
            );
            terms = terms with { UserIds = ids };
        }

        if (FormValidation.TryReadObject(query, "usernames", errors.Scope(name), out var usernames))
        {
            terms = terms with { Usernames = ReadStrings(usernames, "or_query", errors.Scope($"{name}.usernames")) };
        }

        if (FormValidation.TryReadObject(query, "role_ids", errors.Scope(name), out var roleIds))
        {
            var scope = errors.Scope($"{name}.role_ids");
            terms = terms with
            {
                AnyRoleIds = FormValidation.ReadSnowflakeArray(roleIds, "or_query", 0, int.MaxValue, unique: false, scope),
                AllRoleIds = FormValidation.ReadSnowflakeArray(roleIds, "and_query", 0, int.MaxValue, unique: false, scope),
            };
        }

        if (FormValidation.TryReadObject(query, "guild_joined_at", errors.Scope(name), out var joinedAt))
        {
            ReadRangeHolder(joinedAt, errors.Scope($"{name}.guild_joined_at"), out var from, out var to);
            terms = terms with { JoinedAtFrom = from, JoinedAtTo = to };
        }

        if (FormValidation.TryReadObject(query, "safety_signals", errors.Scope(name), out var signals))
        {
            var scope = errors.Scope($"{name}.safety_signals");
            ReadRange(signals, "communication_disabled_until", scope, out var timeout, out _);
            ReadRange(signals, "unusual_dm_activity_until", scope, out var dmActivity, out _);
            terms = terms with
            {
                TimedOutUntilFrom = timeout,
                UnusualDmActivityUntilFrom = dmActivity,
                UnusualAccountActivity = FormValidation.ReadOptionalBoolean(signals, "unusual_account_activity", scope),
                AutoModerationQuarantinedUsername = FormValidation.ReadOptionalBoolean(signals, "automod_quarantined_username", scope),
            };
        }

        return terms;
    }

    // `<name>: { "range": { "gte": ms, "lte": ms } }` under `parent`; either bound may be absent. `errors` is the scope of `parent`, so a
    // bad bound is reported at `<parent path>.<name>.range.gte`.
    private static void ReadRange(JsonElement parent, string name, FormErrors errors, out long? from, out long? to)
    {
        from = null;
        to = null;
        if (FormValidation.TryReadObject(parent, name, errors, out var holder))
        {
            ReadRangeHolder(holder, errors.Scope(name), out from, out to);
        }
    }

    // `holder` is the object that contains `range`; `errors` is the scope of `holder`.
    private static void ReadRangeHolder(JsonElement holder, FormErrors errors, out long? from, out long? to)
    {
        from = null;
        to = null;
        if (FormValidation.TryReadObject(holder, "range", errors, out var range))
        {
            var rangeErrors = errors.Scope("range");
            from = ReadInt64(range, "gte", rangeErrors);
            to = ReadInt64(range, "lte", rangeErrors);
        }
    }

    private static List<string>? ReadStrings(JsonElement root, string name, FormErrors errors)
    {
        if (!FormValidation.TryReadArray(root, name, errors, out var array))
        {
            return null;
        }

        var values = new List<string>(array.GetArrayLength());
        var valid = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                values.Add(item.GetString()!);
            }
            else
            {
                FormValidation.AddBadType(errors, $"{name}.{index.ToString(CultureInfo.InvariantCulture)}", "string");
                valid = false;
            }

            index++;
        }

        return valid ? values : null;
    }

    // A cursor is `{ "guild_joined_at": ms, "user_id": id }` and both are required.
    private static MemberSearchCursor? ReadCursor(JsonElement root, string name, FormErrors errors)
    {
        if (!FormValidation.TryReadObject(root, name, errors, out var cursor))
        {
            return null;
        }

        var scope = errors.Scope(name);
        var joinedAt = ReadInt64(cursor, "guild_joined_at", scope);
        if (joinedAt is null && !HasValue(cursor, "guild_joined_at"))
        {
            FormValidation.AddRequired(scope, "guild_joined_at");
        }

        var userId = 0UL;
        var hasUserId = HasValue(cursor, "user_id");
        if (!hasUserId)
        {
            FormValidation.AddRequired(scope, "user_id");
        }
        else
        {
            FormValidation.TryReadSnowflake(cursor.GetProperty("user_id"), "user_id", scope, out userId);
        }

        return scope.IsEmpty && joinedAt is { } milliseconds ? new MemberSearchCursor(milliseconds, userId) : null;
    }

    private static bool HasValue(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind != JsonValueKind.Null;

    // An integer that does not fit an `int` (Unix milliseconds), sent as a JSON number or, tolerated, as a numeric string. Absent and
    // null give null; anything else is BIGINT_TYPE_COERCE (the code is a hypothesis, as for the permissions of a role).
    private static long? ReadInt64(JsonElement root, string name, FormErrors errors)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var raw = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };
        if (raw is not null && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        errors.Add(name, "BIGINT_TYPE_COERCE", $"Value \"{raw ?? element.GetRawText()}\" is not int64.");
        return null;
    }
}
