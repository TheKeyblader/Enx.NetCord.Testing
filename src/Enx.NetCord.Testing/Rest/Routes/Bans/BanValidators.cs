using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Bans;

/// <summary>The query of <c>GET /guilds/{guild_id}/bans</c>.</summary>
/// <param name="Limit">The page size, 1000 when not sent (the documented default).</param>
/// <param name="Before">Only bans of users below this ID, or <see langword="null"/> when not sent.</param>
/// <param name="After">Only bans of users above this ID, or <see langword="null"/> when not sent.</param>
internal sealed record ListBansQuery(int Limit, ulong? Before, ulong? After);

/// <summary>
/// Query reader and structural validators of the ban routes (ADR 0005, steps 2 bis a and 3): no state is read. The IDs of the path are
/// already judged by the pipeline, since every route declares a scope. Whether the guild and the users exist, who may not be banned and who
/// already is, is decided by the state.
/// </summary>
internal static class BanValidators
{
    internal const int MaxLimit = 1000;
    internal const int MaxDeleteMessageDays = 7;
    internal const int SecondsPerDay = 86400;

    /// <summary>Reads the query of <c>GET /guilds/{guild_id}/bans</c>: <c>limit</c> (1-1000, default 1000), <c>before</c> and <c>after</c>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>A <see cref="ListBansQuery"/>.</returns>
    public static object ReadListBansQuery(FakeRestRequest request, FormErrors errors)
    {
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        var before = FormValidation.ReadQuerySnowflake(request, "before", errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        return new ListBansQuery(limit ?? MaxLimit, before, after);
    }

    /// <summary>
    /// Validates <c>PUT /guilds/{guild_id}/bans/{user_id}</c> with the spec's <c>BanUserFromGuildRequest</c>: <c>delete_message_seconds</c>
    /// (0-604800) and the deprecated <c>delete_message_days</c> (0-7), both optional and nullable. Like Discord's documentation says nothing
    /// about both being sent, the seconds win (hypothesis); days count 86400 seconds each. The reason is the <c>X-Audit-Log-Reason</c> header.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="BanUserInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateBanUser(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var seconds = ReadDeleteMessageSeconds(document.RootElement, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(
                    new BanUserInput(request.GetRouteId("guild_id"), request.GetRouteId("user_id"), request.AuditLogReason, seconds)
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>POST /guilds/{guild_id}/bulk-ban</c> with the spec's <c>BulkBanUsersRequest</c>: <c>user_ids</c> (required, at most 200
    /// unique IDs) and <c>delete_message_seconds</c> (0-604800).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="BulkBanInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateBulkBan(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            IReadOnlyList<ulong>? userIds = null;
            if (!root.TryGetProperty("user_ids", out var element) || element.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(errors, "user_ids");
            }
            else
            {
                userIds = FormValidation.ReadSnowflakeArray(root, "user_ids", 0, FakeDiscordState.MaxBulkBanUsers, unique: true, errors);
            }

            var seconds = FormValidation.ReadOptionalInteger(
                root,
                "delete_message_seconds",
                0,
                FakeDiscordState.MaxBanDeleteMessageSeconds,
                errors
            ) ?? 0;
            return errors.IsEmpty
                ? RestValidation.Valid(new BulkBanInput(request.GetRouteId("guild_id"), userIds ?? [], request.AuditLogReason, seconds))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    // `delete_message_seconds` wins over the deprecated `delete_message_days`; both are validated whenever they are sent.
    private static int ReadDeleteMessageSeconds(JsonElement root, FormErrors errors)
    {
        var seconds = FormValidation.ReadOptionalInteger(
            root,
            "delete_message_seconds",
            0,
            FakeDiscordState.MaxBanDeleteMessageSeconds,
            errors
        );
        var days = FormValidation.ReadOptionalInteger(root, "delete_message_days", 0, MaxDeleteMessageDays, errors);
        return seconds ?? (days is { } value ? value * SecondsPerDay : 0);
    }
}
