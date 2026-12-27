using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Bans;

/// <summary>The validated request of <c>GET /guilds/{guild_id}/bans</c>.</summary>
/// <param name="GuildId">The guild ID of the route.</param>
/// <param name="Limit">The page size, 1000 when not sent (the documented default).</param>
/// <param name="Before">Only bans of users below this ID, or <see langword="null"/> when not sent.</param>
/// <param name="After">Only bans of users above this ID, or <see langword="null"/> when not sent.</param>
internal sealed record ListBansRequest(ulong GuildId, int Limit, ulong? Before, ulong? After);

/// <summary>The validated route of a request on the ban of one user.</summary>
/// <param name="GuildId">The guild ID of the route.</param>
/// <param name="UserId">The user ID of the route.</param>
internal sealed record BanRoute(ulong GuildId, ulong UserId);

/// <summary>
/// Structural validators of the ban routes (ADR 0005, step 3): no state is read. Whether the guild and the users exist, who may not be
/// banned and who already is, is decided by the state.
/// </summary>
internal static class BanValidators
{
    internal const int MaxLimit = 1000;
    internal const int MaxDeleteMessageDays = 7;
    internal const int SecondsPerDay = 86400;

    /// <summary>Validates <c>GET /guilds/{guild_id}/bans</c>: the guild ID, <c>limit</c> (1-1000, default 1000), <c>before</c> and <c>after</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ListBansRequest"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateListBans(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var guildId = FormValidation.ReadRouteSnowflake(request, "guild_id", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        var before = FormValidation.ReadQuerySnowflake(request, "before", errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);

        return errors.IsEmpty
            ? RestValidation.Valid(new ListBansRequest(guildId, limit ?? MaxLimit, before, after))
            : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>Validates <c>GET</c> and <c>DELETE</c> of <c>/guilds/{guild_id}/bans/{user_id}</c>: the two IDs. The body of the <c>DELETE</c> (an empty object in the spec) is not read.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="BanRoute"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateBanRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadBanRoute(request, errors);
        return errors.IsEmpty ? RestValidation.Valid(route) : DiscordError.InvalidFormBody(errors);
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
        var errors = new FormErrors();
        var route = ReadBanRoute(request, errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            var seconds = ReadDeleteMessageSeconds(document.RootElement, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(new BanUserInput(route.GuildId, route.UserId, request.AuditLogReason, seconds))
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
        var errors = new FormErrors();
        var guildId = FormValidation.ReadRouteSnowflake(request, "guild_id", errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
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
                ? RestValidation.Valid(new BulkBanInput(guildId, userIds ?? [], request.AuditLogReason, seconds))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    private static BanRoute ReadBanRoute(FakeRestRequest request, FormErrors errors) =>
        new(FormValidation.ReadRouteSnowflake(request, "guild_id", errors), FormValidation.ReadRouteSnowflake(request, "user_id", errors));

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
