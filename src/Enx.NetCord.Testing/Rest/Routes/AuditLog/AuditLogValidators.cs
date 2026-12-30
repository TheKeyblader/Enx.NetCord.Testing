using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.AuditLog;

/// <summary>The query reader of the audit log route (ADR 0005, step 2 bis a): no state is read.</summary>
internal static class AuditLogValidators
{
    internal const int DefaultLimit = 50;
    internal const int MaxLimit = 100;

    // The spec's AuditLogActionTypes, those the fake never writes included: an action it does not write gives an empty list.
    private static readonly int[] ActionTypes =
    [
        1,
        10,
        11,
        12,
        13,
        14,
        15,
        16,
        20,
        21,
        22,
        23,
        24,
        25,
        26,
        27,
        28,
        30,
        31,
        32,
        33,
        40,
        41,
        42,
        50,
        51,
        52,
        60,
        61,
        62,
        72,
        73,
        74,
        75,
        80,
        81,
        82,
        83,
        84,
        85,
        90,
        91,
        92,
        100,
        101,
        102,
        110,
        111,
        112,
        121,
        130,
        131,
        132,
        140,
        141,
        142,
        143,
        144,
        145,
        146,
        150,
        151,
        163,
        164,
        165,
        166,
        167,
        171,
        172,
        180,
        190,
        191,
        192,
        193,
        200,
        201,
        202,
        211,
    ];

    /// <summary>
    /// Reads the query of <c>GET /guilds/{guild_id}/audit-logs</c>: <c>user_id</c>, <c>target_id</c>, <c>action_type</c> (a value of the
    /// spec, else <c>BASE_TYPE_CHOICES</c>), <c>before</c>, <c>after</c> and <c>limit</c> (1-100, default 50).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>An <see cref="AuditLogQuery"/>.</returns>
    public static object ReadListQuery(FakeRestRequest request, FormErrors errors)
    {
        var userId = FormValidation.ReadQuerySnowflake(request, "user_id", errors);
        var targetId = FormValidation.ReadQuerySnowflake(request, "target_id", errors);
        var action = FormValidation.ReadQueryInteger(request, "action_type", int.MinValue, int.MaxValue, errors);
        if (action is { } value && !ActionTypes.Contains(value))
        {
            FormValidation.AddChoices(errors, "action_type", ActionTypes);
        }

        var before = FormValidation.ReadQuerySnowflake(request, "before", errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        return new AuditLogQuery(userId, action, targetId, before, after, limit ?? DefaultLimit);
    }
}
