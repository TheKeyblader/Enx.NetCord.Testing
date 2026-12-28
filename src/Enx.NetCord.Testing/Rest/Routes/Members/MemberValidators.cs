using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Members;

/// <summary>The query of <c>GET /guilds/{guild_id}/members</c>.</summary>
/// <param name="Limit">The page size, 1 when not sent (the documented default).</param>
/// <param name="After">The highest user ID of the previous page, 0 when not sent.</param>
internal sealed record ListMembersQuery(int Limit, ulong After);

/// <summary>The query of <c>GET /guilds/{guild_id}/members/search</c>.</summary>
/// <param name="Query">The prefix to look for, 1-100 characters.</param>
/// <param name="Limit">The maximum number of members, 1 when not sent (the documented default).</param>
internal sealed record SearchMembersQuery(string Query, int Limit);

/// <summary>
/// Query readers and structural validators of the member routes (ADR 0005, steps 2 bis a and 3): no state is read. The IDs of the path are
/// already judged by the pipeline, since every route declares a scope. Whether the guild, the member and the roles exist, and what the bot
/// may do to them, is decided by the state.
/// </summary>
internal static class MemberValidators
{
    internal const int NickMaxLength = FakeDiscordState.MaxMemberNickLength;
    internal const int BioMaxLength = 300;
    internal const int QueryMaxLength = 100;
    internal const int MaxLimit = 1000;
    internal const int MaxModifyRoles = 350;
    internal const int MaxAddRoles = 250;
    internal const int AccessTokenMaxLength = 10240;

    /// <summary>Reads the query of <c>GET /guilds/{guild_id}/members</c>: <c>limit</c> (1-1000, default 1) and <c>after</c>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>A <see cref="ListMembersQuery"/>.</returns>
    public static object ReadListMembersQuery(FakeRestRequest request, FormErrors errors)
    {
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        return new ListMembersQuery(limit ?? 1, after ?? 0);
    }

    /// <summary>Reads the query of <c>GET /guilds/{guild_id}/members/search</c>: <c>query</c> (required, 1-100 characters) and <c>limit</c> (1-1000, default 1).</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>A <see cref="SearchMembersQuery"/>; ignored by the pipeline when <paramref name="errors"/> is not empty.</returns>
    public static object ReadSearchMembersQuery(FakeRestRequest request, FormErrors errors)
    {
        var query = request.GetQuery("query");
        if (query is null)
        {
            FormValidation.AddRequired(errors, "query");
        }
        else
        {
            FormValidation.CheckLength(query, "query", 1, QueryMaxLength, errors);
        }

        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        return new SearchMembersQuery(query ?? string.Empty, limit ?? 1);
    }

    /// <summary>
    /// Validates <c>PATCH /guilds/{guild_id}/members/{user_id}</c> with the spec's <c>update_guild_member</c> body: every field is
    /// optional and nullable. <c>nick</c> (at most 32 characters, <c>null</c> or empty clears it), <c>roles</c> (at most 350 unique IDs),
    /// <c>mute</c>, <c>deaf</c>, <c>channel_id</c> (<c>null</c> disconnects from voice), <c>communication_disabled_until</c> (an ISO 8601
    /// date-time at most 28 days from now, <c>null</c> clears it) and <c>flags</c> are handed to the state.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="UpdateMemberInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateModifyMember(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            var nick = ReadNick(root, errors);
            var roles = FormValidation.ReadSnowflakeArray(root, "roles", 0, MaxModifyRoles, unique: true, errors);
            var mute = FormValidation.ReadOptionalBoolean(root, "mute", errors);
            var deaf = FormValidation.ReadOptionalBoolean(root, "deaf", errors);
            var channelId = ReadChannel(root, errors);
            var timeout = ReadTimeout(root, request.TimeProvider.GetUtcNow(), errors);
            var flags = FormValidation.ReadOptionalInteger(root, "flags", 0, int.MaxValue, errors);

            return errors.IsEmpty
                ? RestValidation.Valid(
                    new UpdateMemberInput(
                        request.GetRouteId("guild_id"),
                        request.GetRouteId("user_id"),
                        nick,
                        roles,
                        mute,
                        deaf,
                        timeout,
                        flags,
                        ChannelId: channelId
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>PATCH /guilds/{guild_id}/members/@me</c> with the spec's <c>update_my_guild_member</c> body: <c>nick</c> (at most 32
    /// characters), <c>avatar</c> and <c>banner</c> (image data, <c>null</c> removes them) and <c>bio</c> (at most 300 characters,
    /// validated and ignored: a bio is not part of a member object). The member is the caller.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="UpdateMemberInput"/> payload for the caller, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateModifyCurrentMember(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            var nick = ReadNick(root, errors);
            var avatar = GuildValidators.ReadImage(root, "avatar", errors);
            var banner = GuildValidators.ReadImage(root, "banner", errors);
            var bio = FormValidation.ReadNullableString(root, "bio", errors, out _);
            if (bio is not null)
            {
                FormValidation.CheckMaxLength(bio, "bio", BioMaxLength, errors);
            }

            return errors.IsEmpty
                ? RestValidation.Valid(
                    new UpdateMemberInput(
                        request.GetRouteId("guild_id"),
                        request.Caller.UserId,
                        nick,
                        Avatar: avatar,
                        Banner: banner,
                        CurrentMember: true
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>PUT /guilds/{guild_id}/members/{user_id}</c> with the spec's <c>BotAddGuildMemberRequest</c>: <c>access_token</c> is
    /// required (at most 10240 characters); <c>nick</c>, <c>roles</c> (at most 250 unique IDs), <c>mute</c>, <c>deaf</c> and <c>flags</c> are
    /// checked for their type. Whether the token is valid is decided by the handler.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>No payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateAddMember(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            var token = FormValidation.ReadOptionalString(root, "access_token", errors);
            if (token is null)
            {
                if (!root.TryGetProperty("access_token", out _))
                {
                    FormValidation.AddRequired(errors, "access_token");
                }
            }
            else
            {
                FormValidation.CheckMaxLength(token, "access_token", AccessTokenMaxLength, errors);
            }

            _ = ReadNick(root, errors);
            _ = FormValidation.ReadSnowflakeArray(root, "roles", 0, MaxAddRoles, unique: true, errors);
            _ = FormValidation.ReadOptionalBoolean(root, "mute", errors);
            _ = FormValidation.ReadOptionalBoolean(root, "deaf", errors);
            _ = FormValidation.ReadOptionalInteger(root, "flags", 0, int.MaxValue, errors);

            return errors.IsEmpty ? RestValidation.Valid(null) : DiscordError.InvalidFormBody(errors);
        }
    }

    // `nick`: absent leaves it, null and the empty string clear it (NetCord sends "" to remove a nickname).
    private static Change<string> ReadNick(JsonElement root, FormErrors errors)
    {
        var nick = FormValidation.ReadNullableString(root, "nick", errors, out var present);
        if (nick is not null)
        {
            FormValidation.CheckMaxLength(nick, "nick", NickMaxLength, errors);
        }

        return present ? Change<string>.To(nick) : default;
    }

    // `channel_id`: absent leaves the member where they are, null disconnects them, an ID moves them.
    private static Change<ulong?> ReadChannel(JsonElement root, FormErrors errors)
    {
        if (!root.TryGetProperty("channel_id", out var element))
        {
            return default;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return Change<ulong?>.To(null);
        }

        return FormValidation.TryReadSnowflake(element, "channel_id", errors, out var channelId) ? Change<ulong?>.To(channelId) : default;
    }

    // `communication_disabled_until`: absent leaves it, null clears it, an ISO 8601 date-time sets it. The 28 days are judged here, before
    // the guild is looked at (observed, UR-019); the state judges them again for the seed.
    private static Change<DateTimeOffset?> ReadTimeout(JsonElement root, DateTimeOffset now, FormErrors errors)
    {
        if (!root.TryGetProperty("communication_disabled_until", out var element))
        {
            return default;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                return Change<DateTimeOffset?>.To(null);

            case JsonValueKind.String:
                if (!FormValidation.TryReadDateTime(element.GetString()!, "communication_disabled_until", errors, out var parsed))
                {
                    return default;
                }

                if (FakeDiscordState.IsTimeoutTooFar(parsed, now))
                {
                    DiscordError.AddInvalidMemberTimeout(errors);
                }

                return Change<DateTimeOffset?>.To(parsed);

            default:
                FormValidation.AddBadType(errors, "communication_disabled_until", "string");
                return default;
        }
    }
}
