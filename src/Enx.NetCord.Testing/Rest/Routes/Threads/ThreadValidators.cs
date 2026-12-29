using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Channels;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Threads;

/// <summary>
/// Structural validators of the thread routes (ADR 0005, step 3): no state is read. <c>null</c> is the same as absent for every optional
/// field, the spec making them all nullable.
/// </summary>
internal static class ThreadValidators
{
    private const int NameMaxLength = 100;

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
    /// <returns>A <see cref="CreateThreadInput"/> without its owner, which the handler gives.</returns>
    /// <exception cref="NotSupportedException">The channel is a forum or media channel: the fake creates no post yet.</exception>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Scope.IsForumLike)
        {
            // Refused before the body is read: a post is sent as multipart/form-data when it has files.
            throw new NotSupportedException("The fake does not implement the creation of a post in a forum or media channel.");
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
