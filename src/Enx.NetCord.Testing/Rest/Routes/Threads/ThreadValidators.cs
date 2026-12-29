using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Channels;
using Enx.NetCord.Testing.Rest.Routes.Messages;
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

/// <summary>The query of the lists of archived threads.</summary>
/// <param name="Before">The exclusive upper bound on <c>archive_timestamp</c>, or <see langword="null"/>.</param>
/// <param name="Limit">The page size, 2 to 100 (default 50).</param>
internal sealed record ArchivedThreadsQuery(DateTimeOffset? Before, int Limit);

/// <summary>
/// Query readers and structural validators of the thread routes (ADR 0005, steps 2 bis a and 3): no state is read. <c>null</c> is the same as
/// absent for every optional field of a body, the spec making them all nullable.
/// </summary>
internal static class ThreadValidators
{
    private const int NameMaxLength = 100;
    private const int MaxMembersLimit = 100;
    private const int MinArchivedLimit = 2;
    private const int MaxArchivedLimit = 100;
    private const int DefaultArchivedLimit = 50;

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
    /// Reads the query of <c>GET /channels/{channel_id}/threads/archived/public</c> and <c>/private</c>: <c>before</c> (an ISO 8601 date-time,
    /// read as UTC without an offset, as NetCord writes it) and <c>limit</c> (2-100, default 50).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>An <see cref="ArchivedThreadsQuery"/>.</returns>
    public static object ReadArchivedQuery(FakeRestRequest request, FormErrors errors)
    {
        DateTimeOffset? before = null;
        if (request.GetQuery("before") is { } raw && FormValidation.TryReadDateTime(raw, "before", errors, out var value))
        {
            before = value;
        }

        var limit = FormValidation.ReadQueryInteger(request, "limit", MinArchivedLimit, MaxArchivedLimit, errors);
        return new ArchivedThreadsQuery(before, limit ?? DefaultArchivedLimit);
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
    /// Validates <c>POST /channels/{channel_id}/threads</c>: in a text or announcement channel (<c>CreateTextThreadWithoutMessageRequest</c>),
    /// the fields of a thread started from a message, plus <c>type</c> (a channel type; the types the parent takes are judged by the state) and
    /// <c>invitable</c>; in a forum or media channel (<c>CreateForumThreadRequest</c>), a post: see <see cref="ValidatePost"/>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateThreadInput"/> or a <see cref="CreatePostInput"/>, without its owner, which the handler gives.</returns>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Scope.IsForumLike)
        {
            return ValidatePost(request);
        }

        return Validate(request, messageId: null, static (root, input, errors) =>
            input with
            {
                Type = FormValidation.ReadEnumeration(root, "type", FormValidation.ChannelTypeEnumeration, errors),
                Invitable = FormValidation.ReadOptionalBoolean(root, "invitable", errors) ?? true,
            }
        );
    }

    /// <summary>
    /// Validates <c>PATCH /channels/{channel_id}</c> on a thread (<c>UpdateThreadRequestPartial</c>): <c>name</c> (1-100), <c>archived</c>,
    /// <c>locked</c> and <c>invitable</c> (booleans), <c>auto_archive_duration</c> (60, 1440, 4320 or 10080), <c>rate_limit_per_user</c>
    /// (0-21600), <c>flags</c> and <c>applied_tags</c> (5 IDs at most). Every field is optional and <c>null</c> is the same as absent; the other
    /// keys, <c>type</c> included, are ignored.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="UpdateThreadInput"/> payload, or the refusal of the body.</returns>
    public static RestValidation ValidatePatch(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();

            var name = FormValidation.ReadNullableString(root, "name", errors, out _);
            if (name is not null)
            {
                FormValidation.CheckLength(name, "name", 1, NameMaxLength, errors);
            }

            var input = new UpdateThreadInput(request.Scope.Id)
            {
                Name = name,
                Archived = FormValidation.ReadOptionalBoolean(root, "archived", errors),
                Locked = FormValidation.ReadOptionalBoolean(root, "locked", errors),
                Invitable = FormValidation.ReadOptionalBoolean(root, "invitable", errors),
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
                Flags = FormValidation.ReadOptionalInteger(root, "flags", 0, int.MaxValue, errors),
                AppliedTagIds = FormValidation.ReadSnowflakeArray(root, "applied_tags", 0, FakeDiscordState.MaxAppliedTags, false, errors)
                    is { } tags
                    ? EquatableArray<ulong>.From(tags)
                    : null,
            };

            return errors.IsEmpty ? RestValidation.Valid(input) : DiscordError.InvalidFormBody(errors);
        }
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
            var input = readMore(root, ReadCreation(root, request.Scope.Id, messageId, errors), errors);

            return errors.IsEmpty ? RestValidation.Valid(input) : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates a post of a forum or media channel (<c>CreateForumThreadRequest</c>), sent as JSON or as <c>multipart/form-data</c> with its
    /// files: <c>name</c>, <c>auto_archive_duration</c> and <c>rate_limit_per_user</c> as for any thread, <c>applied_tags</c> (5 IDs at most)
    /// and <c>message</c>, required, read as a message sent to a channel is. A message with nothing to show is <c>50006</c> once the form is
    /// valid.
    /// </summary>
    private static RestValidation ValidatePost(FakeRestRequest request)
    {
        if (!MessageFormReaders.TryReadBody(request.Body, out var document, out var files, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();

            var thread = ReadCreation(root, request.Scope.Id, messageId: null, errors);
            var tags = FormValidation.ReadSnowflakeArray(root, "applied_tags", 0, FakeDiscordState.MaxAppliedTags, false, errors);
            CreateMessageInput? message = null;
            var isEmpty = false;
            if (FormValidation.TryReadObject(root, "message", errors, out var element))
            {
                (message, isEmpty) = MessageValidators.ReadNewMessage(
                    element,
                    request.Scope.Id,
                    files,
                    errors.Scope("message"),
                    ofPost: true
                );
            }
            else if (!root.TryGetProperty("message", out var sent) || sent.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(errors, "message");
            }

            if (!errors.IsEmpty)
            {
                return DiscordError.InvalidFormBody(errors);
            }

            return isEmpty
                ? DiscordError.EmptyMessage()
                : RestValidation.Valid(new CreatePostInput(thread, message!, EquatableArray<ulong>.From(tags ?? [])));
        }
    }

    // The fields every creation of a thread has.
    private static CreateThreadInput ReadCreation(JsonElement root, ulong channelId, ulong? messageId, FormErrors errors)
    {
        var name = FormValidation.ReadOptionalString(root, "name", errors);
        if (name is not null)
        {
            FormValidation.CheckLength(name, "name", 1, NameMaxLength, errors);
        }
        else if (!root.TryGetProperty("name", out _))
        {
            FormValidation.AddRequired(errors, "name");
        }

        return new CreateThreadInput(channelId, name ?? string.Empty, OwnerId: 0, MessageId: messageId)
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
    }
}
