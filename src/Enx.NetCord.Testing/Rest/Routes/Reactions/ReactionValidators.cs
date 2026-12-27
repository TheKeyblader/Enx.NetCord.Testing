using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Reactions;

/// <summary>The route parameters of a request on every reaction of a message.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
internal sealed record ReactionsRoute(ulong ChannelId, ulong MessageId);

/// <summary>The route parameters of a request on the reactions of one emoji.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
/// <param name="Emoji">The emoji, or <see langword="null"/> when the segment is none: the state refuses it, after the message.</param>
internal sealed record ReactionEmojiRoute(ulong ChannelId, ulong MessageId, ReactionEmoji? Emoji);

/// <summary>The route parameters of a request on the reaction of one user.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
/// <param name="Emoji">The emoji, or <see langword="null"/> when the segment is none.</param>
/// <param name="UserId">The user ID.</param>
internal sealed record ReactionUserRoute(ulong ChannelId, ulong MessageId, ReactionEmoji? Emoji, ulong UserId);

/// <summary>The validated query of <c>GET …/reactions/{emoji_name}</c>.</summary>
/// <param name="Burst">Whether <c>type</c> is <c>1</c> (super reactions).</param>
/// <param name="After">The exclusive lower bound on the user ID, or <see langword="null"/>.</param>
/// <param name="Limit">The number of users, 1 to 100 (default 25).</param>
internal sealed record ReactionWindow(bool Burst, ulong? After, int Limit);

/// <summary>The validated route and query of <c>GET …/reactions/{emoji_name}</c>.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
/// <param name="Emoji">The emoji, or <see langword="null"/> when the segment is none.</param>
/// <param name="Burst">Whether <c>type</c> is <c>1</c> (super reactions).</param>
/// <param name="After">The exclusive lower bound on the user ID, or <see langword="null"/>.</param>
/// <param name="Limit">The number of users, 1 to 100 (default 25).</param>
internal sealed record ReactionListQuery(ulong ChannelId, ulong MessageId, ReactionEmoji? Emoji, bool Burst, ulong? After, int Limit);

/// <summary>
/// Structural validators of the reaction routes (ADR 0005, step 3): no state is read. The routes declare a scope, so the pipeline has parsed
/// their IDs and query and resolved their channel before these run (amendments 05C and 05I). The <c>emoji_name</c> segment is only parsed here:
/// the state judges it after the message (observed, UR-014: the message is checked before the form of the emoji), so <c>10014</c> comes from
/// the operation.
/// </summary>
internal static class ReactionValidators
{
    internal const int DefaultLimit = 25;
    internal const int MaxLimit = 100;

    private static readonly int[] ReactionTypes = [0, 1];

    /// <summary>Assembles the route of <c>DELETE …/reactions</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ReactionsRoute"/> payload.</returns>
    public static RestValidation ValidateMessageRoute(FakeRestRequest request) =>
        RestValidation.Valid(new ReactionsRoute(request.Scope.Id, request.GetRouteId("message_id")));

    /// <summary>Assembles the route of a request on one emoji (the <c>PUT</c> and the <c>DELETE</c>s that name it).</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ReactionEmojiRoute"/> payload.</returns>
    public static RestValidation ValidateEmojiRoute(FakeRestRequest request) =>
        RestValidation.Valid(new ReactionEmojiRoute(request.Scope.Id, request.GetRouteId("message_id"), ReadEmoji(request)));

    /// <summary>Assembles the route of <c>DELETE …/reactions/{emoji_name}/{user_id}</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ReactionUserRoute"/> payload.</returns>
    public static RestValidation ValidateUserRoute(FakeRestRequest request) =>
        RestValidation.Valid(
            new ReactionUserRoute(request.Scope.Id, request.GetRouteId("message_id"), ReadEmoji(request), request.GetRouteId("user_id"))
        );

    /// <summary>Assembles the request of <c>GET …/reactions/{emoji_name}</c> from its route and the query <see cref="ReadWindow"/> parsed.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ReactionListQuery"/> payload.</returns>
    public static RestValidation ValidateList(FakeRestRequest request)
    {
        var window = request.GetQueryPayload<ReactionWindow>();
        return RestValidation.Valid(
            new ReactionListQuery(
                request.Scope.Id,
                request.GetRouteId("message_id"),
                ReadEmoji(request),
                window.Burst,
                window.After,
                window.Limit
            )
        );
    }

    /// <summary>Reads the query (<c>type</c>, <c>after</c>, <c>limit</c>) of <c>GET …/reactions/{emoji_name}</c>, judged before the channel.</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>A <see cref="ReactionWindow"/>.</returns>
    public static object ReadWindow(FakeRestRequest request, FormErrors errors)
    {
        var type = FormValidation.ReadQueryInteger(request, "type", int.MinValue, int.MaxValue, errors);
        if (type is { } value && !ReactionTypes.Contains(value))
        {
            AddReactionTypeErrors(errors, value, request.GetQuery("type")!);
        }

        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        return new ReactionWindow(type == 1, after, limit ?? DefaultLimit);
    }

    private static ReactionEmoji? ReadEmoji(FakeRestRequest request) =>
        ReactionEmoji.TryParse(request.RouteParameters["emoji_name"], out var emoji) ? emoji : null;

    // Discord answers two errors for type=2, the choices then the bound of the enumeration, and a single conversion error for type=-1
    // (observed, UR-014). A conversion error cuts the other constraints of the query (UR-074).
    private static void AddReactionTypeErrors(FormErrors errors, int value, string raw)
    {
        if (value < ReactionTypes[0])
        {
            FormValidation.AddEnumCoerce(errors, "type", raw);
            return;
        }

        FormValidation.AddChoices(errors, "type", ReactionTypes);
        errors.Add("type", "NUMBER_TYPE_MAX", "int32 value should be less than or equal to 1.");
    }
}
