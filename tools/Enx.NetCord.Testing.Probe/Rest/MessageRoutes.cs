namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>A route that creates or edits a message.</summary>
internal enum MessageRouteKind
{
    /// <summary><c>POST /channels/{c}/messages</c>.</summary>
    ChannelCreate,

    /// <summary><c>PATCH /channels/{c}/messages/{m}</c>.</summary>
    ChannelEdit,

    /// <summary><c>POST /channels/{c}/threads</c>: the post of a forum or media channel carries a message.</summary>
    ForumPost,

    /// <summary><c>POST /webhooks/…</c>.</summary>
    WebhookCreate,

    /// <summary><c>PATCH /webhooks/{id}/{token}/messages/{m}</c>.</summary>
    WebhookEdit,

    /// <summary><c>POST /interactions/{id}/{token}/callback</c>.</summary>
    InteractionCallback,
}

/// <summary>What the guards and the defaults need to know about a message route.</summary>
/// <param name="Kind">The route.</param>
/// <param name="ChannelId">The channel segment, for the channel routes.</param>
/// <param name="MessageId">The message segment, for the edits.</param>
/// <param name="Token">The token segment, for the routes authenticated by a token.</param>
internal sealed record MessageRoute(MessageRouteKind Kind, string? ChannelId = null, string? MessageId = null, string? Token = null)
{
    /// <summary>The key of the object that is the message, or <see langword="null"/> when it is the body itself.</summary>
    public string? ObjectKey =>
        Kind switch
        {
            MessageRouteKind.ForumPost => "message",
            MessageRouteKind.InteractionCallback => "data",
            _ => null,
        };

    /// <summary>Whether the route edits a message (a callback does by its type, which the body holds).</summary>
    public bool IsEdit => Kind is MessageRouteKind.ChannelEdit or MessageRouteKind.WebhookEdit;

    /// <summary>
    /// Whether <c>allowed_mentions: {"parse": []}</c> is added when the step writes none. Not to the edit of a channel message: those of
    /// UR-011 leave as they are written.
    /// </summary>
    public bool TakesDefault => Kind != MessageRouteKind.ChannelEdit;
}

/// <summary>
/// The one classifier of the message routes, for the guard (on the real path) and for the defaults (on the template, where a hole is a
/// segment like any other).
/// </summary>
internal static class MessageRoutes
{
    /// <summary>The segments of a path or a template, percent-decoded.</summary>
    public static string[] Segments(string path) =>
        [.. path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString)];

    /// <summary>The message route of a request, or <see langword="null"/> when it creates and edits no message.</summary>
    public static MessageRoute? Classify(HttpMethod method, string path) => Classify(method, Segments(path));

    /// <summary>The same, from the segments.</summary>
    public static MessageRoute? Classify(HttpMethod method, string[] segments)
    {
        var post = method == HttpMethod.Post;
        var patch = method == HttpMethod.Patch;
        return segments switch
        {
            ["channels", var channel, "messages"] when post => new(MessageRouteKind.ChannelCreate, ChannelId: channel),
            ["channels", var channel, "messages", var message] when patch => new(
                MessageRouteKind.ChannelEdit,
                ChannelId: channel,
                MessageId: message
            ),
            ["channels", var channel, "threads"] when post => new(MessageRouteKind.ForumPost, ChannelId: channel),
            ["webhooks", _, var token, "messages", var message] when patch => new(
                MessageRouteKind.WebhookEdit,
                MessageId: message,
                Token: token
            ),
            ["webhooks", ..] when post => new(MessageRouteKind.WebhookCreate, Token: segments.Length > 2 ? segments[2] : null),
            ["interactions", _, var token, "callback"] when post => new(MessageRouteKind.InteractionCallback, Token: token),
            _ => null,
        };
    }
}
