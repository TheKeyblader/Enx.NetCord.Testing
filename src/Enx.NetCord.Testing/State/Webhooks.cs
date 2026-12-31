namespace Enx.NetCord.Testing.State;

// The values of the webhooks of a channel: the incoming ones (M4-REST-02) and those that follow an announcement channel (M4-REST-02C): the
// stored entity, what leaves the state, and the inputs of the operations.

/// <summary>
/// A webhook of a channel of a guild: incoming (type 1), a token that posts messages to it, or channel follower (type 2), which has no token
/// and receives the messages published in the channel it follows. A follower has a <see cref="Follows"/>, and neither
/// <see cref="ApplicationId"/> nor <see cref="Token"/>.
/// </summary>
internal sealed class WebhookEntity(ulong id, ulong guildId, ulong creatorId, long ordinal)
{
    internal ulong Id { get; } = id;
    internal ulong GuildId { get; } = guildId;
    internal ulong CreatorId { get; } = creatorId;
    internal long Ordinal { get; } = ordinal;
    internal ulong? ApplicationId { get; init; }
    internal string? Token { get; init; }
    internal FollowedSourceValue? Follows { get; init; }
    internal required ulong ChannelId { get; set; }
    internal required string Name { get; set; }
    internal string? AvatarHash { get; set; }

    internal WebhookSnapshot ToSnapshot() =>
        new(Id, GuildId, ChannelId, Name, AvatarHash, Token, ApplicationId, CreatorId, Follows, Ordinal);
}

/// <summary>The announcement channel a follower webhook follows, as it was when it was followed.</summary>
/// <param name="GuildId">The guild of the followed channel.</param>
/// <param name="ChannelId">The followed channel.</param>
internal sealed record FollowedSourceValue(ulong GuildId, ulong ChannelId);

/// <summary>A detached webhook.</summary>
/// <param name="Id">The webhook ID, also the ID of the author of its messages.</param>
/// <param name="GuildId">The guild of its channel.</param>
/// <param name="ChannelId">The channel it posts to.</param>
/// <param name="Name">The default name of its messages' author.</param>
/// <param name="AvatarHash">The default avatar hash, or <see langword="null"/>.</param>
/// <param name="Token">The secret token, or <see langword="null"/> for a follower webhook.</param>
/// <param name="ApplicationId">The application that owns an incoming webhook: the bot's, which is the only creator of one in this fake.
/// <see langword="null"/> for a follower webhook.</param>
/// <param name="CreatorId">The user who created it.</param>
/// <param name="Follows">The followed channel of a follower webhook, or <see langword="null"/> for an incoming one.</param>
/// <param name="Ordinal">The creation order.</param>
internal sealed record WebhookSnapshot(
    ulong Id,
    ulong GuildId,
    ulong ChannelId,
    string Name,
    string? AvatarHash,
    string? Token,
    ulong? ApplicationId,
    ulong CreatorId,
    FollowedSourceValue? Follows,
    long Ordinal
);

/// <summary>The followed channel and its guild as a follower webhook shows them (<c>source_guild</c>, <c>source_channel</c>).</summary>
/// <param name="GuildId">The guild of the followed channel.</param>
/// <param name="GuildName">Its name, now.</param>
/// <param name="GuildIconHash">Its icon hash, now, or <see langword="null"/>.</param>
/// <param name="ChannelId">The followed channel.</param>
/// <param name="ChannelName">Its name, now.</param>
internal sealed record WebhookSourceSnapshot(ulong GuildId, string GuildName, string? GuildIconHash, ulong ChannelId, string ChannelName);

/// <summary>A webhook with the user who created it, as the routes render it.</summary>
/// <param name="Webhook">The webhook.</param>
/// <param name="Creator">The creator.</param>
/// <param name="Source">
/// What a follower webhook shows of the channel it follows, or <see langword="null"/>: an incoming webhook, a creator who is no longer a
/// member of the guild of that channel, or a followed channel that no longer exists.
/// </param>
internal sealed record WebhookDetails(WebhookSnapshot Webhook, UserSnapshot Creator, WebhookSourceSnapshot? Source);

/// <summary>
/// What a message keeps of the webhook that sent it (<c>webhook_id</c>, <c>application_id</c>, <c>author</c>). Its author is not a user
/// of the state: it has the webhook's ID, and the name and avatar of that message, fixed when it was sent.
/// </summary>
/// <param name="ApplicationId">The application that owns the webhook, or <see langword="null"/> for a follower webhook.</param>
/// <param name="Author">The synthetic author.</param>
internal sealed record MessageWebhookValue(ulong? ApplicationId, UserSnapshot Author)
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

/// <summary>An announcement channel to follow (<c>POST /channels/{channel_id}/followers</c>), as validated.</summary>
/// <param name="ChannelId">The channel to follow.</param>
/// <param name="TargetChannelId">The <c>webhook_channel_id</c>: the channel that receives its messages.</param>
/// <param name="CreatorId">The user who follows it.</param>
internal sealed record FollowChannelInput(ulong ChannelId, ulong TargetChannelId, ulong CreatorId);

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
/// <param name="ThreadName">The <c>thread_name</c>, which creates a post in a forum or media channel, or <see langword="null"/>.</param>
/// <param name="ThreadId">The <c>thread_id</c> of the query, or <see langword="null"/>.</param>
/// <param name="AppliedTagIds">The <c>applied_tags</c> of the post; without <paramref name="ThreadName"/> they mean nothing.</param>
internal sealed record ExecuteWebhookInput(
    InteractionWebhookMessageInput Message,
    string? Username,
    string? AvatarHash,
    string? ThreadName,
    ulong? ThreadId,
    EquatableArray<ulong> AppliedTagIds = default
);
