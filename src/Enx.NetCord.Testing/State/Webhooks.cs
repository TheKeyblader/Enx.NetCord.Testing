namespace Enx.NetCord.Testing.State;

// The values of the incoming webhooks (M4-REST-02): the stored entity, what leaves the state, and the inputs of the operations.

/// <summary>An incoming webhook (type 1): a token that posts messages to one channel of a guild.</summary>
internal sealed class WebhookEntity(ulong id, ulong guildId, ulong applicationId, ulong creatorId, string token, long ordinal)
{
    internal ulong Id { get; } = id;
    internal ulong GuildId { get; } = guildId;
    internal ulong ApplicationId { get; } = applicationId;
    internal ulong CreatorId { get; } = creatorId;
    internal string Token { get; } = token;
    internal long Ordinal { get; } = ordinal;
    internal required ulong ChannelId { get; set; }
    internal required string Name { get; set; }
    internal string? AvatarHash { get; set; }

    internal WebhookSnapshot ToSnapshot() => new(Id, GuildId, ChannelId, Name, AvatarHash, Token, ApplicationId, CreatorId, Ordinal);
}

/// <summary>A detached webhook.</summary>
/// <param name="Id">The webhook ID, also the ID of the author of its messages.</param>
/// <param name="GuildId">The guild of its channel.</param>
/// <param name="ChannelId">The channel it posts to.</param>
/// <param name="Name">The default name of its messages' author.</param>
/// <param name="AvatarHash">The default avatar hash, or <see langword="null"/>.</param>
/// <param name="Token">The secret token.</param>
/// <param name="ApplicationId">The application that owns it: the bot's, which is the only creator in this fake.</param>
/// <param name="CreatorId">The user who created it.</param>
/// <param name="Ordinal">The creation order.</param>
internal sealed record WebhookSnapshot(
    ulong Id,
    ulong GuildId,
    ulong ChannelId,
    string Name,
    string? AvatarHash,
    string Token,
    ulong ApplicationId,
    ulong CreatorId,
    long Ordinal
);

/// <summary>A webhook with the user who created it, as the routes render it.</summary>
/// <param name="Webhook">The webhook.</param>
/// <param name="Creator">The creator.</param>
internal sealed record WebhookDetails(WebhookSnapshot Webhook, UserSnapshot Creator);

/// <summary>
/// What a message keeps of the incoming webhook that sent it (<c>webhook_id</c>, <c>application_id</c>, <c>author</c>). Its author is not a user
/// of the state: it has the webhook's ID, and the name and avatar of that message, fixed when it was sent.
/// </summary>
/// <param name="ApplicationId">The application that owns the webhook.</param>
/// <param name="Author">The synthetic author.</param>
internal sealed record MessageWebhookValue(ulong ApplicationId, UserSnapshot Author)
{
    /// <summary>Gets the webhook ID.</summary>
    internal ulong WebhookId => Author.Id;
}

/// <summary>A webhook to create (<c>POST /channels/{channel_id}/webhooks</c>), as validated.</summary>
/// <param name="ChannelId">The channel.</param>
/// <param name="CreatorId">The user who creates it.</param>
/// <param name="Name">The name.</param>
/// <param name="AvatarHash">The avatar hash, or <see langword="null"/>.</param>
internal sealed record CreateWebhookInput(ulong ChannelId, ulong CreatorId, string Name, string? AvatarHash);

/// <summary>A partial change of a webhook; what is not sent stays unchanged.</summary>
/// <param name="Name">The new name, or <see langword="null"/>.</param>
/// <param name="ChangeAvatar">Whether <c>avatar</c> was sent.</param>
/// <param name="AvatarHash">The new avatar hash; <see langword="null"/> removes it.</param>
/// <param name="ChannelId">The channel to move the webhook to, or <see langword="null"/>; never sent through the token.</param>
internal sealed record ModifyWebhookInput(string? Name, bool ChangeAvatar, string? AvatarHash, ulong? ChannelId);

/// <summary>The message an incoming webhook sends (<c>POST /webhooks/{webhook_id}/{webhook_token}</c>), as validated.</summary>
/// <param name="Message">The part shared with the followups of an interaction.</param>
/// <param name="Username">The name that replaces the webhook's one for this message, or <see langword="null"/>.</param>
/// <param name="AvatarHash">The avatar hash that replaces the webhook's one for this message, or <see langword="null"/>.</param>
/// <param name="Poll">The poll, or <see langword="null"/>.</param>
/// <param name="ThreadName">The <c>thread_name</c>, which creates a post in a forum or media channel, or <see langword="null"/>.</param>
/// <param name="ThreadId">The <c>thread_id</c> of the query, or <see langword="null"/>.</param>
/// <param name="AppliedTagIds">The <c>applied_tags</c> of the post; without <paramref name="ThreadName"/> they mean nothing.</param>
internal sealed record ExecuteWebhookInput(
    InteractionWebhookMessageInput Message,
    string? Username,
    string? AvatarHash,
    PollInput? Poll,
    string? ThreadName,
    ulong? ThreadId,
    EquatableArray<ulong> AppliedTagIds = default
);
