using System.Collections.Immutable;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Invites;

/// <summary>The validated request of <c>GET /invites/{code}</c>.</summary>
/// <param name="Code">The invite code of the route.</param>
/// <param name="WithCounts">Whether the approximate member and presence counts are requested.</param>
internal sealed record GetInviteRequest(string Code, bool WithCounts);

/// <summary>
/// Structural validators of the invite routes (ADR 0005, step 3): no state is read. Whether the channel accepts invites, the target user
/// exists and the code is live is decided by the state. The channel and guild routes declare a scope (amendment 05C); the ID of a channel
/// route is read from <see cref="FakeRestRequest.Scope"/>, resolved, access included, before these validators run.
/// </summary>
internal static class InviteValidators
{
    private const int MaxRoleIds = 250;
    private const int MaxTargetUserIds = 1000;

    private static readonly int[] TargetTypes = [1, 2];

    /// <summary>Validates <c>GET /channels/{channel_id}/invites</c>, which only carries the ID of its scope.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The scope ID as payload.</returns>
    public static RestValidation ValidateScopeId(FakeRestRequest request) => RestValidation.Valid(request.Scope.Id);

    /// <summary>
    /// Validates <c>POST /channels/{channel_id}/invites</c> with the spec's <c>CreateGuildInviteRequest</c>: <c>max_age</c> (0-5184000, default
    /// 86400), <c>max_uses</c> (0-100), <c>temporary</c>, <c>unique</c>, <c>target_type</c> (1 or 2), <c>target_user_id</c>,
    /// <c>target_application_id</c>, <c>role_ids</c> (at most 250) and <c>target_user_ids</c> (at most 1000), all optional and nullable. The docs
    /// say the body is required, but NetCord sends none when it has no properties, so an absent body means the defaults (hypothesis). The
    /// target user list is validated and ignored (no list of target users yet); the roles are validated and passed to the state, which
    /// checks that the bot may give them and then drops them (no role assignment on use). A <c>target_type</c> of 1
    /// needs <c>target_user_id</c> and 2 needs <c>target_application_id</c> (hypothesis: <c>BASE_TYPE_REQUIRED</c>). The inviter is the caller.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateInviteInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateCreateInvite(FakeRestRequest request)
    {
        var channelId = request.Scope.Id;
        if (request.Body is null or { Content.IsEmpty: true })
        {
            return RestValidation.Valid(new CreateInviteInput(channelId, request.Caller.UserId));
        }

        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            var maxAge = FormValidation.ReadOptionalInteger(root, "max_age", 0, FakeDiscordState.MaxInviteMaxAge, errors);
            var maxUses = FormValidation.ReadOptionalInteger(root, "max_uses", 0, FakeDiscordState.MaxInviteMaxUses, errors);
            var temporary = FormValidation.ReadOptionalBoolean(root, "temporary", errors);
            var unique = FormValidation.ReadOptionalBoolean(root, "unique", errors);
            var targetType = FormValidation.ReadEnumeration(root, "target_type", TargetTypes, errors);
            var targetUserId = ReadOptionalSnowflake(root, "target_user_id", errors);
            var targetApplicationId = ReadOptionalSnowflake(root, "target_application_id", errors);
            var roleIds = ReadIdList(root, "role_ids", MaxRoleIds, errors);
            _ = ReadIdList(root, "target_user_ids", MaxTargetUserIds, errors);

            // When the ID was sent but is not a snowflake, its conversion error cuts this one (UR-074).
            if (targetType == 1 && targetUserId is null)
            {
                FormValidation.AddRequired(errors, "target_user_id");
            }

            if (targetType == 2 && targetApplicationId is null)
            {
                FormValidation.AddRequired(errors, "target_application_id");
            }

            return errors.IsEmpty
                ? RestValidation.Valid(
                    new CreateInviteInput(
                        channelId,
                        request.Caller.UserId,
                        maxAge ?? FakeDiscordState.DefaultInviteMaxAge,
                        maxUses ?? 0,
                        temporary ?? false,
                        unique ?? false,
                        targetType,
                        targetUserId,
                        targetApplicationId,
                        roleIds
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>GET /invites/{code}</c>: <c>with_counts</c>, <c>guild_scheduled_event_id</c>, <c>target_channel_id</c> and
    /// <c>target_message_id</c> (the last three are validated and ignored: no scheduled events, no target channel or message yet).
    /// <c>with_expiration</c>, which NetCord always sends, is not in the spec and is ignored: the expiration is always written.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="GetInviteRequest"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateGetInvite(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var withCounts = FormValidation.ReadQueryBoolean(request, "with_counts", errors);
        FormValidation.ReadQuerySnowflake(request, "guild_scheduled_event_id", errors);
        FormValidation.ReadQuerySnowflake(request, "target_channel_id", errors);
        FormValidation.ReadQuerySnowflake(request, "target_message_id", errors);
        return errors.IsEmpty
            ? RestValidation.Valid(new GetInviteRequest(request.RouteParameters["code"], withCounts ?? false))
            : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>Validates <c>DELETE /invites/{code}</c>: the code is any string, so there is nothing to validate. The payload is the code.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The code as payload.</returns>
    public static RestValidation ValidateDeleteInvite(FakeRestRequest request) => RestValidation.Valid(request.RouteParameters["code"]);

    // A nullable snowflake of the body: absent and null are both "not sent".
    private static ulong? ReadOptionalSnowflake(JsonElement root, string name, FormErrors errors) =>
        root.TryGetProperty(name, out var element)
        && element.ValueKind != JsonValueKind.Null
        && FormValidation.TryReadSnowflake(element, name, errors, out var id)
            ? id
            : null;

    // The spec types these as a string, an array of unique snowflakes or null; an array is checked and returned, a string and null pass
    // and give nothing, anything else is a bad type.
    private static ImmutableArray<ulong> ReadIdList(JsonElement root, string name, int maxItems, FormErrors errors)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.String)
        {
            return [];
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            return FormValidation.ReadSnowflakeArray(root, name, 0, maxItems, unique: true, errors) is { } ids ? [.. ids] : [];
        }

        FormValidation.AddBadType(errors, name, "array");
        return [];
    }
}
