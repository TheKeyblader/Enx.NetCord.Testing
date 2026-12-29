using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Channels;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Threads;

/// <summary>The query of <c>GET /channels/{channel_id}/thread-members/{user_id}</c>.</summary>
/// <param name="WithMember">Whether to include the membership of the guild.</param>
internal sealed record ThreadMemberQuery(bool WithMember);

/// <summary>The query of <c>GET /channels/{channel_id}/thread-members</c>.</summary>
/// <param name="WithMember">Whether to include the membership of the guild.</param>
/// <param name="After">The highest user ID of the previous page, or <see langword="null"/>.</param>
/// <param name="Limit">The page size: 100 when not sent (the documented default), or a whole thread when the list is not paginated.</param>
internal sealed record ThreadMembersQuery(bool WithMember, ulong? After, int Limit);

/// <summary>
/// Query readers and structural validators of the thread routes (ADR 0005, steps 2 bis a and 3): no state is read. <c>null</c> is the same as
/// absent for every optional field of a body, the spec making them all nullable.
/// </summary>
internal static class ThreadValidators
{
    private const int NameMaxLength = 100;
    private const int MaxMembersLimit = 100;

    /// <summary>Reads the query of <c>GET /channels/{channel_id}/thread-members/{user_id}</c>: <c>with_member</c>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>A <see cref="ThreadMemberQuery"/>.</returns>
    public static object ReadMemberQuery(FakeRestRequest request, FormErrors errors) =>
        new ThreadMemberQuery(FormValidation.ReadQueryBoolean(request, "with_member", errors) ?? false);

    /// <summary>
    /// Reads the query of <c>GET /channels/{channel_id}/thread-members</c>: <c>with_member</c>, <c>after</c> and <c>limit</c> (1-100,
    /// default 100). Before API v11 only <c>with_member=true</c> paginates (<c>channel.mdx</c>): without it <c>after</c> and <c>limit</c>
    /// are validated and then ignored (hypothesis).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>A <see cref="ThreadMembersQuery"/>.</returns>
    public static object ReadListMembersQuery(FakeRestRequest request, FormErrors errors)
    {
        var withMember = FormValidation.ReadQueryBoolean(request, "with_member", errors) ?? false;
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxMembersLimit, errors);
        return withMember
            ? new ThreadMembersQuery(true, after, limit ?? MaxMembersLimit)
            : new ThreadMembersQuery(false, null, FakeDiscordState.MaxThreadMembers);
    }

    /// <summary>
    /// Validates <c>POST /channels/{channel_id}/messages/{message_id}/threads</c> (<c>CreateTextThreadWithMessageRequest</c>): <c>name</c>
    /// (required, 1-100), <c>auto_archive_duration</c> (60, 1440, 4320 or 10080) and <c>rate_limit_per_user</c> (0-21600).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateThreadInput"/> without its owner, which the handler gives.</returns>
    public static RestValidation ValidateCreateFromMessage(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var messageId = request.GetRouteId("message_id");
        return Validate(request, messageId, static (_, input, _) => input);
    }

    /// <summary>
    /// Validates <c>POST /channels/{channel_id}/threads</c> in a text or announcement channel (<c>CreateTextThreadWithoutMessageRequest</c>):
    /// the fields of a thread started from a message, plus <c>type</c> (a channel type; the types the parent takes are judged by the state) and
    /// <c>invitable</c>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>
    /// A <see cref="CreateThreadInput"/> without its owner, which the handler gives; nothing for a forum or media channel, which the handler
    /// says is not supported.
    /// </returns>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Scope.IsForumLike)
        {
            // The body is not read: a post is sent as multipart/form-data when it has files.
            return RestValidation.Valid();
        }

        return Validate(request, messageId: null, static (root, input, errors) =>
            input with
            {
                Type = FormValidation.ReadEnumeration(root, "type", FormValidation.ChannelTypeEnumeration, errors),
                Invitable = FormValidation.ReadOptionalBoolean(root, "invitable", errors) ?? true,
            }
        );
    }

    private static RestValidation Validate(
        FakeRestRequest request,
        ulong? messageId,
        Func<JsonElement, CreateThreadInput, FormErrors, CreateThreadInput> readMore
    )
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();

            var name = FormValidation.ReadOptionalString(root, "name", errors);
            if (name is not null)
            {
                FormValidation.CheckLength(name, "name", 1, NameMaxLength, errors);
            }
            else if (!root.TryGetProperty("name", out _))
            {
                FormValidation.AddRequired(errors, "name");
            }

            var input = new CreateThreadInput(request.Scope.Id, name ?? string.Empty, OwnerId: 0, MessageId: messageId)
            {
                AutoArchiveDuration = FormValidation.ReadEnumeration(
                    root,
                    "auto_archive_duration",
                    ChannelValidators.AutoArchiveDurations,
                    errors
                ),
                RateLimitPerUser = FormValidation.ReadOptionalInteger(
                    root,
                    "rate_limit_per_user",
                    0,
                    ChannelValidators.MaxRateLimitPerUser,
                    errors
                ),
            };
            input = readMore(root, input, errors);

            return errors.IsEmpty ? RestValidation.Valid(input) : DiscordError.InvalidFormBody(errors);
        }
    }
}
