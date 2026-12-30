using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Channels;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// The catalog of Discord errors the fake can produce: an HTTP status and a JSON body.
/// Handlers never write error JSON by hand (see <c>docs/parity/errors.md</c>).
/// </summary>
internal sealed class DiscordError
{
    private readonly FormErrors? _formErrors;

    private DiscordError(HttpStatusCode status, int code, string message, FormErrors? formErrors = null)
    {
        Status = status;
        Code = code;
        Message = message;
        _formErrors = formErrors;
    }

    /// <summary>Gets the HTTP status.</summary>
    public HttpStatusCode Status { get; }

    /// <summary>Gets the Discord JSON error code.</summary>
    public int Code { get; }

    /// <summary>Gets the message.</summary>
    public string Message { get; }

    /// <summary>401 with code 0: required authentication is missing or unknown.</summary>
    /// <returns>The error.</returns>
    public static DiscordError Unauthorized() => new(HttpStatusCode.Unauthorized, 0, "401: Unauthorized");

    /// <summary>404 with code 0: the route (or operation, in lenient mode) does not exist.</summary>
    /// <returns>The error.</returns>
    public static DiscordError NotFound() => new(HttpStatusCode.NotFound, 0, "404: Not Found");

    /// <summary>405 with code 0: the method is not allowed on a known path.</summary>
    /// <returns>The error.</returns>
    public static DiscordError MethodNotAllowed() => new(HttpStatusCode.MethodNotAllowed, 0, "405: Method Not Allowed");

    /// <summary>404 with code 10003.</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownChannel() => new(HttpStatusCode.NotFound, 10003, "Unknown Channel");

    /// <summary>404 with code 10004: the guild does not exist, or exists but the bot is not a member of it.</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownGuild() => new(HttpStatusCode.NotFound, 10004, "Unknown Guild");

    /// <summary>403 with code 50001: the resource exists but the bot cannot see it.</summary>
    /// <returns>The error.</returns>
    public static DiscordError MissingAccess() => new(HttpStatusCode.Forbidden, 50001, "Missing Access");

    /// <summary>
    /// 400 with code 50055: the guild is invalid for the action; the fake answers it when the bot leaves a guild it owns. The code and
    /// message are documented; the status and the use are hypotheses (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidGuild() => new(HttpStatusCode.BadRequest, 50055, "Invalid Guild");

    /// <summary>
    /// 400 with code 50074: the bot deletes a channel a Community guild requires. The code and message are documented; the status is a
    /// hypothesis (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError ChannelRequiredForCommunity() =>
        new(HttpStatusCode.BadRequest, 50074, "Cannot delete a channel required for Community guilds");

    /// <summary>404 with code 10008.</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownMessage() => new(HttpStatusCode.NotFound, 10008, "Unknown Message");

    /// <summary>404 with code 10013.</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownUser() => new(HttpStatusCode.NotFound, 10013, "Unknown User");

    /// <summary>
    /// 404 with code 10062: no interaction has this ID and token, or its 3-second deadline for the initial response has passed. The code and
    /// message are documented (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is a hypothesis corroborated by fauxcord
    /// (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownInteraction() => new(HttpStatusCode.NotFound, 10062, "Unknown interaction");

    /// <summary>
    /// 400 with code 40060: the interaction already has an initial response. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is a hypothesis corroborated by fauxcord (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InteractionAlreadyAcknowledged() =>
        new(HttpStatusCode.BadRequest, 40060, "Interaction has already been acknowledged.");

    /// <summary>
    /// 400 with code 40094: a sixth followup for an interaction only a user installation authorizes (ADR 0007, amendment 07D, § 4). The code and
    /// message are documented (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is a hypothesis (UR-126, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError FollowupLimitReached() =>
        new(HttpStatusCode.BadRequest, 40094, "This interaction has hit the maximum number of follow up messages");

    /// <summary>
    /// 404 with code 10015: no webhook has this ID, or the interaction of the token has no initial response yet (ADR 0007, § 5). The code and
    /// message are documented (<c>opcodes-and-status-codes.mdx:156</c>); the status and the use for an unacknowledged interaction are
    /// hypotheses (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownWebhook() => new(HttpStatusCode.NotFound, 10015, "Unknown Webhook");

    /// <summary>
    /// 401 with code 50027: the interaction token was never issued, or is older than 15 minutes (ADR 0007, § 5). The code and message are
    /// documented (<c>opcodes-and-status-codes.mdx:286</c>); the status and the use for a token never issued are hypotheses (see
    /// <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidWebhookToken() => new(HttpStatusCode.Unauthorized, 50027, "Invalid Webhook Token");

    /// <summary>400 with code 30007: the channel already holds 15 webhooks. The code and message are documented; the status is a hypothesis.</summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxWebhooksReached() => new(HttpStatusCode.BadRequest, 30007, "Maximum number of webhooks reached (15)");

    /// <summary>
    /// 400 with code 220001: a webhook execution in a forum or media channel names no thread. The code and message are documented; the status
    /// is a hypothesis.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError WebhookThreadRequired() =>
        new(HttpStatusCode.BadRequest, 220001, "Webhooks posted to forum channels must have a thread_name or thread_id");

    /// <summary>400 with code 220002: a webhook execution names both a thread and a thread to create (status is a hypothesis).</summary>
    /// <returns>The error.</returns>
    public static DiscordError WebhookThreadConflict() =>
        new(HttpStatusCode.BadRequest, 220002, "Webhooks posted to forum channels cannot have both a thread_name and thread_id");

    /// <summary>400 with code 220003: a webhook execution names a thread to create outside a forum or media channel (status is a hypothesis).</summary>
    /// <returns>The error.</returns>
    public static DiscordError WebhookThreadNameOutsideForum() =>
        new(HttpStatusCode.BadRequest, 220003, "Webhooks can only create threads in forum channels");

    /// <summary>
    /// 400 <c>50035</c> on <c>type</c>: the callback type is not one the interaction type allows. The field code reuses
    /// <c>BASE_TYPE_CHOICES</c>; the whole error is a hypothesis (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <param name="allowed">The callback types the interaction type allows.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidInteractionCallbackType(IEnumerable<int> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var errors = new FormErrors();
        FormValidation.AddChoices(errors, "type", allowed.ToArray());
        return InvalidFormBody(errors);
    }

    /// <summary>
    /// 404 with code 10014: the emoji is unknown. It is the error of the emoji resources (hypothesis, see <c>docs/parity/errors.md</c>);
    /// the reaction routes use <see cref="UnknownReactionEmoji"/> instead.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownEmoji() => new(HttpStatusCode.NotFound, 10014, "Unknown Emoji");

    /// <summary>
    /// 400 with code 10014: the <c>emoji_name</c> of a reaction route cannot be used. Observed on Discord (UR-014) for a segment that is no
    /// emoji, on the addition, the listing and the three removals, and for the addition of a custom emoji that does not exist. The fake also
    /// answers it for a custom emoji the bot cannot use in a new reaction: unavailable, or of a guild it is not in (hypothesis, UR-077).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownReactionEmoji() => new(HttpStatusCode.BadRequest, 10014, "Unknown Emoji");

    /// <summary>404 with code 10002: no application has this ID (observed on the emoji routes, UR-079).</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownApplication() => new(HttpStatusCode.NotFound, 10002, "Unknown Application");

    /// <summary>
    /// 403 with code 20012: the application belongs to another bot (observed on the emoji routes, UR-079). The fake holds one application,
    /// so no request produces it: a test injects it.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnauthorizedForApplication() =>
        new(HttpStatusCode.Forbidden, 20012, "You are not authorized to perform this action on this application");

    /// <summary>
    /// 400 <c>50035</c> on <c>name</c>, <c>APPLICATION_EMOJI_NAME_ALREADY_TAKEN</c>: another emoji of the application has the name. Code and
    /// message are observed (UR-079).
    /// </summary>
    /// <param name="name">The name sent.</param>
    /// <returns>The error.</returns>
    public static DiscordError ApplicationEmojiNameTaken(string name) =>
        InvalidFormBody(
            new FormErrors().Add(
                "name",
                "APPLICATION_EMOJI_NAME_ALREADY_TAKEN",
                $"An emoji named {name} already exists for this application. Applications can not have duplicate emoji names."
            )
        );

    /// <summary>
    /// 400 with code 30008: the 50 static emoji slots of the guild are full. The code is documented; the status and the message are
    /// hypotheses (UR-078).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxEmojisReached() => MaxEmojisReached(FakeDiscordState.MaxStaticEmojisPerGuild);

    /// <summary>
    /// <see cref="MaxEmojisReached()"/> with the number of slots in the message: 2000 for the application (a hypothesis, UR-079).
    /// </summary>
    /// <param name="limit">The number of slots.</param>
    /// <returns>The error.</returns>
    public static DiscordError MaxEmojisReached(int limit) =>
        new(HttpStatusCode.BadRequest, 30008, $"Maximum number of emojis reached ({limit.ToString(CultureInfo.InvariantCulture)})");

    /// <summary>
    /// 400 with code 30018: the 50 animated emoji slots of the guild are full. The code is documented; the status and the message are
    /// hypotheses (UR-078).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxAnimatedEmojisReached() =>
        new(
            HttpStatusCode.BadRequest,
            30018,
            $"Maximum number of animated emojis reached ({FakeDiscordState.MaxAnimatedEmojisPerGuild.ToString(CultureInfo.InvariantCulture)})"
        );

    /// <summary>404 with code 10060: no such sticker (observed, UR-080).</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownSticker() => new(HttpStatusCode.NotFound, 10060, "Unknown sticker");

    /// <summary>404 with code 10061: no such sticker pack. The fake has no pack; the message is the documented one.</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownStickerPack() => new(HttpStatusCode.NotFound, 10061, "Unknown sticker pack");

    /// <summary>
    /// 400 with code 30039: the 5 sticker slots of the guild are full. The code is documented; the status and the message are hypotheses
    /// (UR-080).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxStickersReached() =>
        new(
            HttpStatusCode.BadRequest,
            30039,
            $"Maximum number of stickers reached ({FakeDiscordState.MaxStickersPerGuild.ToString(CultureInfo.InvariantCulture)})"
        );

    /// <summary>
    /// 400 with code 50046: the uploaded file is refused (a sticker of a type that is none of PNG, GIF and Lottie, or a Lottie in a guild
    /// that may not have one). The code is documented; its use here is a hypothesis (UR-080).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidFileUploaded() => new(HttpStatusCode.BadRequest, 50046, "Invalid file uploaded");

    /// <summary>
    /// 403 with code 30010: the message already has 20 distinct reactions. The code is documented; the status and the message are observed
    /// on Discord (UR-014).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxReactionsReached() => new(HttpStatusCode.Forbidden, 30010, "Maximum number of reactions reached (20)");

    /// <summary>
    /// 400 with code 30003: the channel already has 250 pinned messages. The code is documented; the status and the message are observed
    /// on Discord (UR-017), and the message differs from the one of <c>opcodes-and-status-codes.mdx</c>.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxPinsReached() => new(HttpStatusCode.BadRequest, 30003, "Maximum number of pins reached (250)");

    /// <summary>
    /// 400 with code 50021: the action does not apply to a system message. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is observed on the pin of the system message of a pin (UR-017), a
    /// hypothesis elsewhere (see <c>docs/parity/errors.md</c>). Deleting one answers <see cref="CannotDeleteSystemMessage"/>.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotExecuteOnSystemMessage() =>
        new(HttpStatusCode.BadRequest, 50021, "Cannot execute action on a system message");

    /// <summary>
    /// 403 with code 50021: a system message that cannot be deleted. The status was observed on the deletion of the starter message of a
    /// thread (UR-023); the other non-deletable types are extrapolated.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotDeleteSystemMessage() =>
        new(HttpStatusCode.Forbidden, 50021, "Cannot execute action on a system message");

    /// <summary>
    /// 403 with code 160014: an application without the <c>MESSAGE_CONTENT</c> intent forwards a message whose content it cannot read. The code
    /// and message are documented (<c>message.mdx</c>, <c>opcodes-and-status-codes.mdx</c>); the HTTP status is not (hypothesis, see
    /// <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotForwardUnreadableMessage() =>
        new(HttpStatusCode.Forbidden, 160014, "You cannot forward a message whose content you cannot read");

    /// <summary>
    /// 403 with code 160002: a reply without <c>READ_MESSAGE_HISTORY</c>. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is not (hypothesis, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotReplyWithoutReadingHistory() =>
        new(HttpStatusCode.Forbidden, 160002, "Cannot reply without permission to read message history");

    /// <summary>
    /// 403 with code 50173: a voice message without <c>SEND_VOICE_MESSAGES</c>. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); that they answer this refusal, and the HTTP status, are not (hypotheses, see
    /// <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotSendVoiceMessages() =>
        new(HttpStatusCode.Forbidden, 50173, "You cannot send voice messages in this channel.");

    /// <summary>
    /// 403 with code 50025: an OAuth2 access token (guild member add, group DM) is not one the fake knows. Status and message are
    /// observed on <c>PUT /guilds/{guild_id}/members/{user_id}</c> (UR-019, 2026-12-11; the documented table of codes adds
    /// "provided"); both are assumed for the group DM routes (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidOAuth2AccessToken() => new(HttpStatusCode.Forbidden, 50025, "Invalid OAuth2 access token");

    /// <summary>
    /// 400 with code 50007: the bot cannot open a DM with this user, here another bot (status, code and message observed, UR-003) or the
    /// bot itself (by analogy, a hypothesis, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotMessageUser() => new(HttpStatusCode.BadRequest, 50007, "Cannot send messages to this user");

    /// <summary>
    /// 403 with code 50007: the bot sends a message to a user who does not accept its direct messages
    /// (<c>Seed.SetAcceptsDirectMessages</c>, ADR 0004 amendment 04S). The status is a hypothesis, unlike the 400 of
    /// <see cref="CannotMessageUser"/> on the opening of a DM.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotSendMessagesToUser() => new(HttpStatusCode.Forbidden, 50007, "Cannot send messages to this user");

    /// <summary>
    /// 400 with code 50033: <c>POST /users/@me/channels</c> names a recipient Discord cannot use, an unknown <c>recipient_id</c> or access
    /// tokens that are not valid (status, code and message observed, UR-003).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidRecipients() => new(HttpStatusCode.BadRequest, 50033, "Invalid Recipient(s)");

    /// <summary>403 with code 50003: the action is not available in a DM channel.</summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotExecuteOnDm() => new(HttpStatusCode.Forbidden, 50003, "Cannot execute action on a DM channel");

    /// <summary>403 with code 50005: the bot edits the content of a message another user wrote.</summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotEditOtherAuthor() =>
        new(HttpStatusCode.Forbidden, 50005, "Cannot edit a message authored by another user");

    /// <summary>400 with code 50006: the message would have neither content, embed nor attachment.</summary>
    /// <returns>The error.</returns>
    public static DiscordError EmptyMessage() => new(HttpStatusCode.BadRequest, 50006, "Cannot send an empty message");

    /// <summary>
    /// 400 with code 50080: an edit sends a <c>sticker_ids</c> that adds or replaces stickers. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); the HTTP status and the cases are hypotheses (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotEditStickers() => new(HttpStatusCode.BadRequest, 50080, "Cannot edit stickers within a message");

    /// <summary>
    /// 400 with code 50081: a message is sent with a sticker it cannot take (<c>message.mdx</c>: stickers "in the server"). The code and message
    /// are documented (<c>opcodes-and-status-codes.mdx</c>); the HTTP status and the cases are hypotheses (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidStickerSent() => new(HttpStatusCode.BadRequest, 50081, "Invalid sticker sent");

    /// <summary>400 with code 50024: the action does not apply to this type of channel.</summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotExecuteOnChannelType() =>
        new(HttpStatusCode.BadRequest, 50024, "Cannot execute action on this channel type");

    /// <summary>
    /// 400 with code 160004: a thread was already created from the message, even if it was deleted since. The code and message are documented;
    /// the status and the case of a deleted thread are hypotheses.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError ThreadAlreadyCreated() =>
        new(HttpStatusCode.BadRequest, 160004, "A thread has already been created for this message");

    /// <summary>400 with code 520001: the poll has ended. The code and message are documented; the status is a hypothesis (UR-233).</summary>
    /// <returns>The error.</returns>
    public static DiscordError PollExpired() => new(HttpStatusCode.BadRequest, 520001, "Poll expired");

    /// <summary>
    /// 400 with code 520003: a message with a poll is never modified. The code and message are documented; the status and the scope of the
    /// refusal are hypotheses (UR-233).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotEditPollMessage() => new(HttpStatusCode.BadRequest, 520003, "Cannot edit a poll message");

    /// <summary>
    /// 400 <c>50035</c> on <c>poll</c> (<c>data.poll</c> for a callback): an ephemeral message has no poll. The refusal is reported by third
    /// parties only; its field code and text are made up (hypothesis P5, UR-233).
    /// </summary>
    /// <param name="inData">Whether the message is the <c>data</c> of an interaction callback, which prefixes the path.</param>
    /// <returns>The error.</returns>
    public static DiscordError EphemeralPoll(bool inData = false)
    {
        var errors = new FormErrors();
        AddEphemeralPoll(inData ? errors.Scope("data") : errors);
        return InvalidFormBody(errors);
    }

    /// <summary>Adds the error of <see cref="EphemeralPoll"/>: for a body that sends both the poll and the <c>EPHEMERAL</c> flag. The only writer of its code.</summary>
    /// <param name="errors">The collector, scoped to the message.</param>
    public static void AddEphemeralPoll(FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        errors.Add("poll", "POLL_EPHEMERAL_NOT_ALLOWED", "Polls cannot be sent in ephemeral messages.");
    }

    /// <summary>
    /// 400 with code 520006: only a poll can be ended. The code and message are documented; the status is a hypothesis (UR-233).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotExpireNonPollMessage() => new(HttpStatusCode.BadRequest, 520006, "Cannot expire a non-poll message");

    /// <summary>
    /// 404 with code 10070: the guild has no such scheduled event. The code and message are documented; the status is a hypothesis (UR-239).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownGuildScheduledEvent() => new(HttpStatusCode.NotFound, 10070, "Unknown Guild Scheduled Event");

    /// <summary>
    /// 400 with code 30038: the guild already has 100 scheduled or active events. The code and message are documented; the status is a
    /// hypothesis (UR-239).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaximumGuildScheduledEvents() =>
        new(HttpStatusCode.BadRequest, 30038, "Maximum number of uncompleted guild scheduled events reached (100)");

    /// <summary>
    /// 400 with code 180000: a completed or canceled scheduled event is not updated. The code and message are documented; the status is a
    /// hypothesis (UR-239).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotUpdateFinishedEvent() => new(HttpStatusCode.BadRequest, 180000, "Cannot update a finished event");

    /// <summary>
    /// 404 with code 10067: the channel has no open stage. The code and message are documented; the status is a hypothesis (UR-240).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownStageInstance() => new(HttpStatusCode.NotFound, 10067, "Unknown Stage Instance");

    /// <summary>
    /// 400 with code 150006: the channel already has an open stage. The code and message are documented; the status is a hypothesis
    /// (UR-240).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError StageAlreadyOpen() => new(HttpStatusCode.BadRequest, 150006, "The Stage is already open");

    /// <summary>
    /// 400 with code 180002: a stage event could not open its stage. The code and message are documented; the status and the case, an open
    /// stage in the channel, are hypotheses (UR-240).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError FailedToCreateStageForEvent() =>
        new(HttpStatusCode.BadRequest, 180002, "Failed to create stage needed for stage event");

    /// <summary>
    /// 400 with code 200000: an auto moderation rule blocked the message. The code and message are documented; the status is a hypothesis
    /// (UR-241). The fake judges no content: a test injects this error (ADR 0022, § 6).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MessageBlockedByAutoModeration() =>
        new(HttpStatusCode.BadRequest, 200000, "Message was blocked by automatic moderation");

    /// <summary>
    /// 400 with code 200001: an auto moderation rule blocked the title of a post. The code and message are documented; the status is a
    /// hypothesis (UR-241). The fake judges no content: a test injects this error (ADR 0022, § 6).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError TitleBlockedByAutoModeration() =>
        new(HttpStatusCode.BadRequest, 200001, "Title was blocked by automatic moderation");

    /// <summary>
    /// 404 with code 0: the guild has no such auto moderation rule. Discord documents no code for it, so this is the plain 404 (UR-241).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownAutoModerationRule() => NotFound();

    // The field errors of the auto moderation rules (ADR 0022): AUTO_MODERATION_INVALID and its messages are invented (UR-241). The two that
    // the form can already tell are written here for the validator and the state alike.
    private const string AutoModerationCode = "AUTO_MODERATION_INVALID";

    internal static void AddInvalidAutoModerationEventType(FormErrors errors) =>
        errors.Add("event_type", AutoModerationCode, "This event type does not go with the trigger type of the rule.");

    internal static void AddInvalidAutoModerationTimeout(FormErrors errors, int index) =>
        errors.Add(
            $"actions.{index.ToString(CultureInfo.InvariantCulture)}.type",
            AutoModerationCode,
            "Only keyword and mention spam rules can time members out."
        );

    private static DiscordError InvalidAutoModerationEventType()
    {
        var errors = new FormErrors();
        AddInvalidAutoModerationEventType(errors);
        return InvalidFormBody(errors);
    }

    private static DiscordError InvalidAutoModerationTimeout(int index)
    {
        var errors = new FormErrors();
        AddInvalidAutoModerationTimeout(errors, index);
        return InvalidFormBody(errors);
    }

    private static DiscordError TooManyAutoModerationRules(int limit) =>
        InvalidFormBody(
            new FormErrors().Add(
                "trigger_type",
                AutoModerationCode,
                $"Maximum number of rules of this trigger type reached ({limit.ToString(CultureInfo.InvariantCulture)})."
            )
        );

    private static DiscordError InvalidAutoModerationAlertChannel(int index) =>
        InvalidFormBody(
            new FormErrors().Add(
                $"actions.{index.ToString(CultureInfo.InvariantCulture)}.metadata.channel_id",
                AutoModerationCode,
                "This is not a channel of the guild that holds messages."
            )
        );

    private static DiscordError TooManyAutoModerationAllowListEntries(int limit)
    {
        var errors = new FormErrors();
        FormValidation.CheckMaxCount(limit + 1, "trigger_metadata.allow_list", limit, errors);
        return InvalidFormBody(errors);
    }

    private static DiscordError ScheduledEventFieldRequired(string field)
    {
        var errors = new FormErrors();
        FormValidation.AddRequired(errors, field);
        return InvalidFormBody(errors);
    }

    // The field errors of the scheduled events (ADR 0022). The codes of the two dates are reported by third parties; GUILD_SCHEDULED_EVENT_INVALID
    // and its messages are invented (UR-239).
    private static DiscordError InvalidScheduledEventField(string field, string message) =>
        InvalidFormBody(new FormErrors().Add(field, "GUILD_SCHEDULED_EVENT_INVALID", message));

    /// <summary>
    /// 400 with code 50068: a thread cannot be started from a message of this type. The code and message are documented; the status and the
    /// types concerned are hypotheses.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidMessageType() => new(HttpStatusCode.BadRequest, 50068, "Invalid message type");

    /// <summary>
    /// 400 with code 30033: the thread already has 1000 members. The code and message are documented; the status is a hypothesis.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxThreadMembersReached() =>
        new(HttpStatusCode.BadRequest, 30033, "Maximum number of thread participants has been reached (1000)");

    /// <summary>
    /// 400 with code 50083: the thread is archived and takes no new content nor edit. The code is documented; the status and the short message
    /// are hypotheses.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError ThreadArchived() => new(HttpStatusCode.BadRequest, 50083, "Thread is archived");

    /// <summary>
    /// 403 with code 160005: the thread is locked and the caller lacks <c>MANAGE_THREADS</c>. The code and message are documented; the status is
    /// a hypothesis.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError ThreadLocked() => new(HttpStatusCode.Forbidden, 160005, "Thread is locked");

    /// <summary>400 with code 10087: a tag is none of the forum or media channel's. The code is documented; the status is a hypothesis.</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownTag() => new(HttpStatusCode.BadRequest, 10087, "Unknown Tag");

    /// <summary>
    /// 400 with code 40067: the channel requires a tag on every post. The code and message are documented; the status is a hypothesis.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError TagRequired() =>
        new(HttpStatusCode.BadRequest, 40067, "A tag is required to create a forum post in this channel");

    /// <summary>
    /// 400 with code 40066: the channel requires a tag and only moderators can set those it has. The code and message are documented;
    /// the status and the case are hypotheses (UR-225).
    /// </summary>
    public static DiscordError NoTagForNonModerators() =>
        new(HttpStatusCode.BadRequest, 40066, "There are no tags available that can be set by non-moderators");

    /// <summary>400 with code 40061: two tags have one name. The code and message are documented; the status is a hypothesis.</summary>
    /// <returns>The error.</returns>
    public static DiscordError DuplicateTagName() => new(HttpStatusCode.BadRequest, 40061, "Tag names must be unique");

    /// <summary>
    /// 400 with code 30047: the forum or media channel already has a pinned post. The code and message are documented; the status is a
    /// hypothesis.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxPinnedThreadsReached() =>
        new(HttpStatusCode.BadRequest, 30047, "Maximum number of pinned threads in a forum channel has been reached");

    /// <summary>
    /// 400 with code 50008: a message is sent to a channel that takes none (a category, a forum or a media channel). Status observed on a
    /// category and a forum (UR-011); a media channel is treated as a forum (UR-108).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError CannotSendInNonTextChannel() =>
        new(HttpStatusCode.BadRequest, 50008, "Cannot send messages in a non-text channel");

    /// <summary>400 with code 40033: the message was already crossposted. Status and text observed (UR-011, step 9.m).</summary>
    /// <returns>The error.</returns>
    public static DiscordError MessageAlreadyCrossposted() =>
        new(HttpStatusCode.BadRequest, 40033, "This message has already been crossposted.");

    /// <summary>
    /// 400 with code 50035, <c>ATTACHMENT_NOT_FOUND</c> on <c>attachments.N</c>: an edit asks to keep an attachment the message does not have
    /// (UR-011, step 4.d).
    /// </summary>
    /// <param name="index">The position of the entry in <c>attachments</c>.</param>
    /// <param name="inData">Whether the message is the <c>data</c> of an interaction callback, which prefixes the path.</param>
    /// <returns>The error.</returns>
    public static DiscordError AttachmentNotFound(int index, bool inData = false)
    {
        var path = $"{(inData ? "data." : string.Empty)}attachments.{index.ToString(CultureInfo.InvariantCulture)}";
        return InvalidFormBody(new FormErrors().Add(path, "ATTACHMENT_NOT_FOUND", "Attachment data not found"));
    }

    /// <summary>400 with code 50034: a message named by a bulk delete is older than two weeks.</summary>
    /// <returns>The error.</returns>
    public static DiscordError MessageTooOldToBulkDelete() =>
        new(HttpStatusCode.BadRequest, 50034, "You can only bulk delete messages that are under 14 days old.");

    /// <summary>
    /// 400 with code 30052, "Bitrate is too high for channel of this type". The code and message are documented; the HTTP status is not.
    /// No route of the fake produces it (a bitrate above the maximum is <see cref="InvalidChannelBitrate"/>, observed, UR-010): a test
    /// can inject it.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError BitrateTooHigh() => new(HttpStatusCode.BadRequest, 30052, "Bitrate is too high for channel of this type");

    /// <summary>
    /// 400 with code 30013: the guild already has 500 channels. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is not (hypothesis, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxGuildChannels() =>
        new(HttpStatusCode.BadRequest, 30013, "Maximum number of guild channels reached (500)");

    /// <summary>
    /// 400 with code 40009: more than one entry of a <c>PATCH /guilds/{guild_id}/channels</c> carries a <c>parent_id</c>. The code, the
    /// message and the status are documented (<c>guild.mdx</c>: "fails with a <c>400</c> response and error code <c>40009</c>"); that an
    /// entry counts even when it names its current parent was observed on Discord (UR-009).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError OnlyOneParentChange() =>
        new(HttpStatusCode.BadRequest, 40009, "Only one channel can have a parent_id modified at a time");

    /// <summary>
    /// 400 <c>50035</c> on a guild setting that names a channel: it is not a channel of the guild, or of the wrong type. The field code and
    /// message were observed on Discord for a wrong type on the AFK and system channel settings (UR-016); the other settings and a channel of
    /// another guild are extrapolated.
    /// </summary>
    /// <param name="field">The wire field, such as <c>afk_channel_id</c>.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidGuildChannelReference(string field)
    {
        ArgumentException.ThrowIfNullOrEmpty(field);
        return InvalidFormBody(new FormErrors().Add(field, "INVALID_CHANNEL", "Channel is invalid."));
    }

    /// <summary>
    /// 400 <c>50035</c> on <c>type</c>, <c>BASE_TYPE_CHOICES</c> "Value must be one of (0,).": a text or announcement channel cannot become the requested type
    /// (only text and announcement convert, and the bot turns a channel into an announcement channel only in a guild with <c>NEWS</c>). The list is
    /// the type of the channel plus the conversions the caller may make (ADR 0005, amendment 05C; ADR 0018): <c>(0,)</c> for a text channel of a
    /// guild without <c>NEWS</c> (observed, UR-004 § 2 and second run, 2.a and 13.a), <c>(0, 5)</c> for a text channel of a guild with it (observed,
    /// UR-010) and for an announcement channel (observed with <c>NEWS</c>, UR-010; a choice of the fake without it). Used by
    /// <c>PATCH /channels/{channel_id}</c> only.
    /// </summary>
    /// <param name="choices">The values the field may take, ascending.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidChannelType(EquatableArray<int> choices)
    {
        var errors = new FormErrors();
        FormValidation.AddChoices(errors, "type", choices.Items.AsSpan());
        return InvalidFormBody(errors);
    }

    /// <summary>
    /// 400 <c>50035</c> on <c>type</c>, <c>CHANNEL_TYPE_CHANGE_INVALID</c> "This channel's type cannot be changed" (no final period): the channel is of a
    /// type that never converts and the request asks for another type. Observed on Discord for a voice channel (UR-004, second run, 11.b), then for a
    /// stage channel, a category and a forum (fourth run); a media channel is extrapolated.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError ChannelTypeChangeInvalid() =>
        InvalidFormBody(new FormErrors().Add("type", "CHANNEL_TYPE_CHANGE_INVALID", "This channel's type cannot be changed"));

    /// <summary>
    /// 400 <c>50035</c> on <c>type</c>, <c>BASE_TYPE_CHOICES</c> "Value must be one of {0, 2, 4, 6, 13, 14, 15, 16, 21}.": an announcement channel
    /// (type 5) is created in a guild without <c>NEWS</c>. The list is the channel types of a guild without 5, between braces. Observed on
    /// Discord (UR-010).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError AnnouncementChannelRequiresNews()
    {
        var errors = new FormErrors();
        var choices = ChannelValidators.GuildChannelTypes.Where(type => type != (int)ChannelKind.GuildAnnouncement).ToArray();
        FormValidation.AddChoiceSet(errors, "type", choices);
        return InvalidFormBody(errors);
    }

    /// <summary>
    /// 400 <c>50035</c> on <c>sku_id</c>, <c>CHANNEL_STORE_SKU_INVALID</c>: a store channel (type 6) is created without an SKU. Observed on Discord
    /// (UR-004, fourth run).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError StoreChannelRequiresSku() =>
        InvalidFormBody(new FormErrors().Add("sku_id", "CHANNEL_STORE_SKU_INVALID", "Store (and only) channels need an associated SKU"));

    /// <summary>
    /// 400 <c>50035</c> on <c>application_id</c>, <c>APP_CHANNEL_REQUIRES_APPLICATION</c>: an app channel (type 21) is created without an
    /// application. Observed on Discord (UR-004, fourth run).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError AppChannelRequiresApplication() =>
        InvalidFormBody(
            new FormErrors().Add("application_id", "APP_CHANNEL_REQUIRES_APPLICATION", "App channels need an associated application")
        );

    /// <summary>
    /// Adds the errors of an empty guild channel name: <c>BASE_TYPE_BAD_LENGTH</c> "Must be between 1 and 100 in length." then
    /// <c>CHANNEL_NAME_INVALID</c> "Channel name cannot be \"\"" (observed on Discord for <c>PATCH /channels/{channel_id}</c>, UR-004 § 5, and at
    /// creation, UR-004, 12.a). The only writer of the second code.
    /// </summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the name.</param>
    /// <returns><paramref name="errors"/>.</returns>
    public static FormErrors AddEmptyChannelName(FormErrors errors, string path)
    {
        ArgumentNullException.ThrowIfNull(errors);
        FormValidation.CheckLength(string.Empty, path, 1, 100, errors);
        return errors.Add(path, "CHANNEL_NAME_INVALID", "Channel name cannot be \"\"");
    }

    /// <summary>
    /// 400 <c>50035</c> on <c>components</c> (<c>data.components</c> for a callback): an edit sends a top level the stored message does not allow, a sixth
    /// action row or a component that is not an action row on a message that is not Components V2, more than 40 components on one that is; and, for a
    /// message that is Components V2 after the edit, one error per legacy field it has (<c>content</c>, <c>embeds</c>, <c>sticker_ids</c>, an added <c>poll</c>,
    /// <see cref="ComponentsRefusal.LegacyFields"/>, written at the field itself rather than under <c>components</c>). The codes and messages are those of
    /// phase 1 (<see cref="ComponentValidation"/>, hypotheses: UR-098).
    /// </summary>
    /// <param name="refusal">The refusal, <see cref="MessageComponents.CheckEdited"/>.</param>
    /// <param name="inData">Whether the components are the <c>data</c> of a callback rather than the body.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidMessageComponents(ComponentsRefusal refusal, bool inData = false)
    {
        var errors = new FormErrors();
        ComponentValidation.AddTopLevelRefusal(inData ? errors.Scope("data") : errors, "components", refusal);
        return InvalidFormBody(errors);
    }

    /// <summary>
    /// 400 <c>50035</c> on <c>parent_id</c>: the parent does not exist in the guild. Observed on Discord for <c>PATCH /channels/{channel_id}</c>
    /// (UR-004, UR-008); at the creation under a parent and in the positions batch, extrapolated.
    /// </summary>
    /// <param name="index">The index of the offending entry of a batch (<c>PATCH /guilds/{guild_id}/channels</c>), or <see langword="null"/> for a single channel.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidChannelParent(int? index = null) =>
        InvalidFormBody(new FormErrors().Add(ParentPath(index), "CHANNEL_PARENT_INVALID", "Category does not exist"));

    /// <summary>400 <c>50035</c> on <c>parent_id</c>: the parent exists but is not a category. Observed on Discord (UR-008).</summary>
    /// <param name="index">The index of the offending entry of a batch, or <see langword="null"/> for a single channel.</param>
    /// <returns>The error.</returns>
    public static DiscordError ChannelParentNotCategory(int? index = null) =>
        InvalidFormBody(new FormErrors().Add(ParentPath(index), "CHANNEL_PARENT_INVALID_TYPE", "Not a category"));

    /// <summary>400 <c>50035</c> on <c>parent_id</c>: the channel is a category, which cannot have a parent. Observed on Discord (UR-008).</summary>
    /// <param name="index">The index of the offending entry of a batch, or <see langword="null"/> for a single channel.</param>
    /// <returns>The error.</returns>
    public static DiscordError ChannelCannotHaveParent(int? index = null) =>
        InvalidFormBody(new FormErrors().Add(ParentPath(index), "CHANNEL_PARENT_INVALID_PARENT", "Categories cannot have subcategories"));

    /// <summary>400 <c>50035</c> on <c>parent_id</c>: the category already holds 50 channels. Observed on Discord (UR-008).</summary>
    /// <param name="index">The index of the offending entry of a batch, or <see langword="null"/> for a single channel.</param>
    /// <returns>The error.</returns>
    public static DiscordError ChannelParentFull(int? index = null) =>
        InvalidFormBody(
            new FormErrors().Add(ParentPath(index), "CHANNEL_PARENT_MAX_CHANNELS", "Maximum number of channels in category reached (50)")
        );

    // `parent_id`, or `N.parent_id` for entry N of a batch body (the path the structural validator uses for `N.id`).
    private static string ParentPath(int? index) =>
        index is { } entry ? $"{entry.ToString(CultureInfo.InvariantCulture)}.parent_id" : "parent_id";

    /// <summary>
    /// 400 <c>50035</c> on <c>topic</c>: longer than the channel type allows, the answer the structural validator of a route gives first
    /// (1024 outside forum and media channels: observed, UR-010).
    /// </summary>
    /// <param name="limit">The maximum of the channel type.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidChannelTopic(int limit) =>
        InvalidFormBody(
            new FormErrors().Add(
                "topic",
                "BASE_TYPE_MAX_LENGTH",
                $"Must be {limit.ToString(CultureInfo.InvariantCulture)} or fewer in length."
            )
        );

    /// <summary>400 <c>50035</c> on <c>topic</c>: a text given to a voice channel. Observed with one value (UR-010); the rule is a hypothesis.</summary>
    /// <returns>The error.</returns>
    public static DiscordError ChannelTopicNotAllowed() =>
        InvalidFormBody(new FormErrors().Add("topic", "CHANNEL_TOPIC_INVALID", "Field contains at least one word that is not allowed."));

    /// <summary>
    /// 400 <c>50035</c> on <c>bitrate</c>: above what the voice (96000) or stage (64000) channel allows. Observed on a voice channel
    /// (UR-010); the stage channel and the creation are extrapolated.
    /// </summary>
    /// <param name="limit">The maximum of the channel type.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidChannelBitrate(int limit) =>
        InvalidFormBody(
            new FormErrors().Add(
                "bitrate",
                "NUMBER_TYPE_MAX",
                $"int32 value should be less than or equal to {limit.ToString(CultureInfo.InvariantCulture)}."
            )
        );

    /// <summary>400 <c>50035</c> on <c>user_limit</c>: above what the voice (99) or stage (10000) channel allows. Observed on a voice channel (UR-010).</summary>
    /// <param name="limit">The maximum of the channel type.</param>
    /// <returns>The error.</returns>
    public static DiscordError InvalidChannelUserLimit(int limit) =>
        InvalidFormBody(
            new FormErrors().Add(
                "user_limit",
                "NUMBER_TYPE_MAX",
                $"int value should be less than or equal to {limit.ToString(CultureInfo.InvariantCulture)}."
            )
        );

    /// <summary>
    /// 404 with code 10063: the scope (global, or the guild) has no application command with this ID. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is the one of every <c>10xxx</c> code.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownApplicationCommand() => new(HttpStatusCode.NotFound, 10063, "Unknown application command");

    /// <summary>
    /// 400 with code 30032: a scope already holds the most commands of a type (100 slash, 15 user, 15 message commands, 1 entry point).
    /// The code and message are documented; the HTTP status is not (hypothesis, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxApplicationCommands() =>
        new(HttpStatusCode.BadRequest, 30032, "Maximum number of application commands reached");

    /// <summary>
    /// 400 with code 30034: a scope (global, or one guild) already took 200 command creates in the last day. The code and message are documented;
    /// the HTTP status, and the window, are not (hypotheses, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <remarks>
    /// The docs call it "a global rate limit", so Discord may answer a 429 with <c>retry_after</c> instead. 400 is kept: NetCord retries a 429 by
    /// default (a real <c>Task.Delay</c>, outside the virtual clock) or throws <c>RestRateLimitedException</c> when retrying is off, whereas a 400 is a
    /// <c>RestException</c> carrying the <c>30034</c> code, which the code table lists.
    /// </remarks>
    /// <returns>The error.</returns>
    public static DiscordError MaxDailyApplicationCommandCreates() =>
        new(HttpStatusCode.BadRequest, 30034, "Maximum number of daily application command creates has been reached (200)");

    /// <summary>400 <c>50035</c> on the command itself: it exceeds 8000 characters. The field code is the one bot developers report; its use here is a hypothesis.</summary>
    /// <returns>The error.</returns>
    public static DiscordError CommandTooLarge() => InvalidFormBody(AddCommandTooLarge(new FormErrors(), string.Empty));

    /// <summary>Adds the field error of a command over 8000 characters, for a validator that collects several (the path is <c>N</c> for entry N of a bulk body, empty for the command itself).</summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the command; empty for the root.</param>
    /// <returns><paramref name="errors"/>.</returns>
    public static FormErrors AddCommandTooLarge(FormErrors errors, string path) =>
        errors.Add(path, "APPLICATION_COMMAND_TOO_LARGE", "Command exceeds maximum size (8000)");

    /// <summary>
    /// 403 with code 20001: the route cannot be used with a bot token. Discord documents that editing command permissions needs a Bearer token and
    /// that "authenticating with a bot token will result in an error"; the code <c>20001</c> and its message are documented, their use here and
    /// the HTTP status are hypotheses (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError BotsCannotUseThisEndpoint() => new(HttpStatusCode.Forbidden, 20001, "Bots cannot use this endpoint");

    /// <summary>
    /// 400 <c>50035</c> on <c>name</c> of a command: it does not fit the pattern of its type. The field code <c>STRING_TYPE_REGEX</c> is the one
    /// bot developers report for a rejected command name; its use for this case is a hypothesis (see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidCommandName() => InvalidFormBody(AddInvalidCommandName(new FormErrors(), "name"));

    /// <summary>Adds the field error of a command or option name that does not fit its pattern, for a validator that collects several.</summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the name, such as <c>name</c> or <c>3.options.0.name</c>.</param>
    /// <returns><paramref name="errors"/>.</returns>
    public static FormErrors AddInvalidCommandName(FormErrors errors, string path) => AddStringRegex(errors, path);

    /// <summary>
    /// Adds the field error of a string that does not fit its pattern, <c>STRING_TYPE_REGEX</c>. Code and message are observed for the name
    /// of an emoji (UR-078). The only writer of the message.
    /// </summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the field.</param>
    /// <returns><paramref name="errors"/>.</returns>
    public static FormErrors AddStringRegex(FormErrors errors, string path) =>
        errors.Add(path, "STRING_TYPE_REGEX", "String value did not match validation regex.");

    /// <summary>400 <c>50035</c> on <c>name</c> of a command: another command of the scope has this type and name. The field code is a hypothesis (reported by fauxcord).</summary>
    /// <returns>The error.</returns>
    public static DiscordError DuplicateCommandName() => InvalidFormBody(AddDuplicateCommandName(new FormErrors(), "name"));

    /// <summary>Adds the field error of a command name another command of the scope already has, for a validator that collects several.</summary>
    /// <param name="errors">The collector.</param>
    /// <param name="path">The path of the name, such as <c>name</c> or <c>3.name</c>.</param>
    /// <returns><paramref name="errors"/>.</returns>
    public static FormErrors AddDuplicateCommandName(FormErrors errors, string path) =>
        errors.Add(path, "APPLICATION_COMMAND_NAME_ALREADY_EXISTS", "A command with that name already exists.");

    /// <summary>400 <c>50035</c> on <c>description</c> of a command whose type has one: not 1-100 characters.</summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidCommandDescription() =>
        InvalidFormBody(new FormErrors().Add("description", "BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."));

    /// <summary>404 with code 10006: no live invite has this code, or it expired.</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownInvite() => new(HttpStatusCode.NotFound, 10006, "Unknown Invite");

    /// <summary>404 with code 10007: the user exists but is not a member of the guild (an unknown user is 10013).</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownMember() => new(HttpStatusCode.NotFound, 10007, "Unknown Member");

    /// <summary>
    /// 404 with code 10009: the channel has no permission overwrite for the role or user. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); its use when a deleted overwrite is absent, and the status, are hypotheses.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownOverwrite() => new(HttpStatusCode.NotFound, 10009, "Unknown permission overwrite");

    /// <summary>
    /// 400 with code 30060: the channel already has 1000 permission overwrites. The code and message are documented; the status is a
    /// hypothesis.
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxChannelOverwrites() =>
        new(HttpStatusCode.BadRequest, 30060, "Maximum number of channel permission overwrites reached (1000)");

    /// <summary>404 with code 10011: the role does not exist in the guild, or the route does not know it (<c>@everyone</c> on a member's roles).</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownRole() => new(HttpStatusCode.NotFound, 10011, "Unknown Role");

    /// <summary>
    /// 400 with code 50028: the role cannot be deleted (<c>@everyone</c>). The code and message are documented; the status is observed
    /// (UR-024).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidRole() => new(HttpStatusCode.BadRequest, 50028, "Invalid Role");

    /// <summary>
    /// 400 with code 30005: the guild already has 250 roles. The code is documented (<c>opcodes-and-status-codes.mdx</c>); the status and the
    /// message, which says "server roles" where the docs say "guild roles", are observed (UR-024).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError MaxGuildRoles() => new(HttpStatusCode.BadRequest, 30005, "Maximum number of server roles reached (250)");

    /// <summary>404 with code 10026: the user is not banned from the guild. The code is documented; the use for a user who is not banned is the documented "404 not found if the ban cannot be found".</summary>
    /// <returns>The error.</returns>
    public static DiscordError UnknownBan() => new(HttpStatusCode.NotFound, 10026, "Unknown Ban");

    /// <summary>
    /// 403 with code 40007: the user is banned from the guild and cannot be added to it. The code and message are documented
    /// (<c>opcodes-and-status-codes.mdx</c>); the HTTP status is not (hypothesis, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError UserBanned() => new(HttpStatusCode.Forbidden, 40007, "The user is banned from this guild");

    /// <summary>
    /// 500 with code 500000: a bulk ban banned nobody. The code and message are documented (<c>guild.mdx</c>: "an error response code
    /// <c>500000: Failed to ban users</c> is returned instead"); the HTTP status is not (hypothesis, see <c>docs/parity/errors.md</c>).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError BanFailed() => new(HttpStatusCode.InternalServerError, 500000, "Failed to ban users");

    /// <summary>400 <c>50035</c> on <c>communication_disabled_until</c>: the timeout ends more than 28 days from now (observed, UR-019).</summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidMemberTimeout() => InvalidFormBody(AddInvalidMemberTimeout(new FormErrors()));

    /// <summary>Adds the field error of a timeout that ends more than 28 days from now, the one of the validator and of the state.</summary>
    /// <param name="errors">The errors of the request.</param>
    /// <returns><paramref name="errors"/>.</returns>
    public static FormErrors AddInvalidMemberTimeout(FormErrors errors) =>
        errors.Add("communication_disabled_until", "INVALID_COMMUNICATION_DISABLED_TIMESTAMP", "Invalid communication disabled timestamp");

    /// <summary>400 with code 40032: the update needs the member to be in a voice channel (status and message observed, UR-019).</summary>
    /// <returns>The error.</returns>
    public static DiscordError UserNotConnectedToVoice() => new(HttpStatusCode.BadRequest, 40032, "Target user is not connected to voice.");

    /// <summary>403 with code 50013.</summary>
    /// <returns>The error.</returns>
    public static DiscordError MissingPermissions() => new(HttpStatusCode.Forbidden, 50013, "Missing Permissions");

    /// <summary>400 with code 50013: the role position batch names a role the bot may not sort (status observed, UR-024).</summary>
    /// <returns>The error.</returns>
    public static DiscordError RolePositionForbidden() => new(HttpStatusCode.BadRequest, 50013, "Missing Permissions");

    /// <summary>400 with code 50109: the body is not syntactically valid JSON.</summary>
    /// <returns>The error.</returns>
    public static DiscordError InvalidJson() => new(HttpStatusCode.BadRequest, 50109, "The request body contains invalid JSON.");

    /// <summary>
    /// 413 with code 40005: an uploaded file is larger than 20 MiB, or the whole request larger than 25 MiB. The code and its text are documented
    /// (<c>opcodes-and-status-codes.mdx</c>, 40005: « Request entity too large. Try sending something smaller in size »), the HTTP status
    /// is not (hypothesis, <c>docs/parity/errors.md</c>, UR-106).
    /// </summary>
    /// <returns>The error.</returns>
    public static DiscordError RequestEntityTooLarge() =>
        new(HttpStatusCode.RequestEntityTooLarge, 40005, "Request entity too large. Try sending something smaller in size");

    /// <summary>500 with code 0.</summary>
    /// <returns>The error.</returns>
    public static DiscordError InternalServerError() => new(HttpStatusCode.InternalServerError, 0, "500: Internal Server Error");

    /// <summary>502 with code 0.</summary>
    /// <returns>The error.</returns>
    public static DiscordError BadGateway() => new(HttpStatusCode.BadGateway, 0, "502: Bad Gateway");

    /// <summary>400 with code 50035 and the field error tree.</summary>
    /// <param name="errors">The collected field errors; must not be empty.</param>
    /// <returns>The error.</returns>
    /// <exception cref="ArgumentException"><paramref name="errors"/> is empty.</exception>
    public static DiscordError InvalidFormBody(FormErrors errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.IsEmpty)
        {
            throw new ArgumentException("An Invalid Form Body error needs at least one field error.", nameof(errors));
        }

        return new DiscordError(HttpStatusCode.BadRequest, 50035, "Invalid Form Body", errors);
    }

    /// <summary>
    /// Translates a business refusal of the state into its catalog error, once for every route
    /// (ADR 0004, amendment 04B, § 2). A kind without a catalog entry yet is a programming error, not a silent 500.
    /// </summary>
    /// <param name="failure">The refusal.</param>
    /// <returns>The error.</returns>
    /// <exception cref="NotSupportedException">The kind has no catalog error yet.</exception>
    public static DiscordError FromStateFailure(StateFailure failure) =>
        failure.Kind switch
        {
            StateFailureKind.UnknownGuild => UnknownGuild(),
            StateFailureKind.UnknownChannel => UnknownChannel(),
            StateFailureKind.UnknownWebhook => UnknownWebhook(),
            StateFailureKind.InvalidWebhookToken => InvalidWebhookToken(),
            StateFailureKind.MaxWebhooks => MaxWebhooksReached(),
            StateFailureKind.WebhookThreadRequired => WebhookThreadRequired(),
            StateFailureKind.WebhookThreadConflict => WebhookThreadConflict(),
            StateFailureKind.WebhookThreadNameOutsideForum => WebhookThreadNameOutsideForum(),
            StateFailureKind.UnknownMessage => UnknownMessage(),
            StateFailureKind.UnknownUser => UnknownUser(),
            StateFailureKind.UnknownInvite => UnknownInvite(),
            StateFailureKind.UnknownMember => UnknownMember(),
            StateFailureKind.UnknownRole => UnknownRole(),
            StateFailureKind.InvalidRole => InvalidRole(),
            StateFailureKind.MaxGuildRoles => MaxGuildRoles(),
            StateFailureKind.UnknownOverwrite => UnknownOverwrite(),
            StateFailureKind.MaxChannelOverwrites => MaxChannelOverwrites(),
            StateFailureKind.UnknownBan => UnknownBan(),
            StateFailureKind.UserBanned => UserBanned(),
            StateFailureKind.BanFailed => BanFailed(),
            StateFailureKind.MissingPermissions => MissingPermissions(),
            StateFailureKind.ManagedRole => MissingPermissions(),
            StateFailureKind.RolePositionForbidden => RolePositionForbidden(),
            StateFailureKind.InvalidMemberTimeout => InvalidMemberTimeout(),
            StateFailureKind.UserNotConnectedToVoice => UserNotConnectedToVoice(),
            StateFailureKind.MissingAccess => MissingAccess(),
            StateFailureKind.CannotEditOtherAuthor => CannotEditOtherAuthor(),
            StateFailureKind.EmptyMessage => EmptyMessage(),
            StateFailureKind.MessageTooOldForBulkDelete => MessageTooOldToBulkDelete(),
            StateFailureKind.CannotExecuteInDm => CannotExecuteOnDm(),
            StateFailureKind.CannotMessageUser => CannotMessageUser(),
            StateFailureKind.CannotSendMessagesToUser => CannotSendMessagesToUser(),
            StateFailureKind.CannotExecuteOnChannelType => CannotExecuteOnChannelType(),
            StateFailureKind.AnnouncementChannelRequiresNews => AnnouncementChannelRequiresNews(),
            StateFailureKind.StoreChannelRequiresSku => StoreChannelRequiresSku(),
            StateFailureKind.AppChannelRequiresApplication => AppChannelRequiresApplication(),
            StateFailureKind.UnknownEmoji => UnknownEmoji(),
            StateFailureKind.MaxGuildEmojis or StateFailureKind.MaxApplicationEmojis => MaxEmojisReached(failure.Limit),
            StateFailureKind.MaxGuildAnimatedEmojis => MaxAnimatedEmojisReached(),
            StateFailureKind.UnknownApplication => UnknownApplication(),
            StateFailureKind.DuplicateEmojiName => ApplicationEmojiNameTaken(
                failure.Name ?? throw new InvalidOperationException("A DuplicateEmojiName failure carries its name.")
            ),
            StateFailureKind.UnknownSticker => UnknownSticker(),
            StateFailureKind.MaxGuildStickers => MaxStickersReached(),
            StateFailureKind.StickerFormatNotAllowed => InvalidFileUploaded(),
            StateFailureKind.InvalidStickerSent => InvalidStickerSent(),
            StateFailureKind.CannotEditStickers => CannotEditStickers(),
            StateFailureKind.MaxReactions => MaxReactionsReached(),
            StateFailureKind.MaxPins => MaxPinsReached(),
            StateFailureKind.CannotExecuteOnSystemMessage => CannotExecuteOnSystemMessage(),
            StateFailureKind.CannotSendInNonTextChannel => CannotSendInNonTextChannel(),
            StateFailureKind.CannotForwardUnreadableMessage => CannotForwardUnreadableMessage(),
            StateFailureKind.CannotReplyWithoutReadingHistory => CannotReplyWithoutReadingHistory(),
            StateFailureKind.CannotSendVoiceMessages => CannotSendVoiceMessages(),
            StateFailureKind.UnknownAttachment => AttachmentNotFound(
                failure.Index ?? throw new InvalidOperationException("An UnknownAttachment failure carries its index.")
            ),
            StateFailureKind.MessageAlreadyCrossposted => MessageAlreadyCrossposted(),
            StateFailureKind.CannotLeaveOwnedGuild => InvalidGuild(),
            StateFailureKind.ChannelRequiredForCommunity => ChannelRequiredForCommunity(),
            StateFailureKind.UnknownApplicationCommand => UnknownApplicationCommand(),
            StateFailureKind.MaxApplicationCommands => MaxApplicationCommands(),
            StateFailureKind.InvalidCommandName => InvalidCommandName(),
            StateFailureKind.DuplicateCommandName => DuplicateCommandName(),
            StateFailureKind.InvalidCommandDescription => InvalidCommandDescription(),
            StateFailureKind.CommandTooLarge => CommandTooLarge(),
            StateFailureKind.MaxDailyApplicationCommandCreates => MaxDailyApplicationCommandCreates(),
            StateFailureKind.InvalidMessageComponents => InvalidMessageComponents(
                failure.Components ?? throw new InvalidOperationException("An InvalidMessageComponents failure carries its refusal.")
            ),

            StateFailureKind.ThreadAlreadyCreated => ThreadAlreadyCreated(),
            StateFailureKind.InvalidMessageType => InvalidMessageType(),
            StateFailureKind.MaxThreadMembers => MaxThreadMembersReached(),
            StateFailureKind.ThreadArchived => ThreadArchived(),
            StateFailureKind.ThreadLocked => ThreadLocked(),
            StateFailureKind.UnknownTag => UnknownTag(),
            StateFailureKind.TagRequired => TagRequired(),
            StateFailureKind.NoTagForNonModerators => NoTagForNonModerators(),
            StateFailureKind.DuplicateTagName => DuplicateTagName(),
            StateFailureKind.MaxPinnedThreads => MaxPinnedThreadsReached(),
            StateFailureKind.UnknownForumEmoji => UnknownReactionEmoji(),
            StateFailureKind.PollExpired => PollExpired(),
            StateFailureKind.CannotEditPollMessage => CannotEditPollMessage(),
            StateFailureKind.NotAPollMessage => CannotExpireNonPollMessage(),
            StateFailureKind.UnknownScheduledEvent => UnknownGuildScheduledEvent(),
            StateFailureKind.TooManyScheduledEvents => MaximumGuildScheduledEvents(),
            StateFailureKind.ScheduledEventFinished => CannotUpdateFinishedEvent(),
            StateFailureKind.UnknownAutoModerationRule => UnknownAutoModerationRule(),
            StateFailureKind.TooManyAutoModerationRules => TooManyAutoModerationRules(failure.Limit),
            StateFailureKind.InvalidAutoModerationAlertChannel => InvalidAutoModerationAlertChannel(failure.Index ?? 0),
            StateFailureKind.InvalidAutoModerationEventType => InvalidAutoModerationEventType(),
            StateFailureKind.InvalidAutoModerationTimeout => InvalidAutoModerationTimeout(failure.Index ?? 0),
            StateFailureKind.TooManyAutoModerationAllowListEntries => TooManyAutoModerationAllowListEntries(failure.Limit),
            StateFailureKind.UnknownStageInstance => UnknownStageInstance(),
            StateFailureKind.StageAlreadyOpen => StageAlreadyOpen(),
            StateFailureKind.StageCreationFailed => FailedToCreateStageForEvent(),
            StateFailureKind.InvalidStageScheduledEvent => InvalidScheduledEventField(
                "guild_scheduled_event_id",
                "This is not the scheduled stage event of this channel."
            ),
            StateFailureKind.ScheduledEventFieldRequired => ScheduledEventFieldRequired(
                failure.Field ?? throw new InvalidOperationException("A ScheduledEventFieldRequired failure carries its field.")
            ),
            StateFailureKind.ScheduledEventChannelNotAllowed => InvalidScheduledEventField(
                "channel_id",
                "An external event has no channel."
            ),
            StateFailureKind.ScheduledEventStartInPast => InvalidFormBody(
                new FormErrors().Add("scheduled_start_time", "GUILD_SCHEDULED_EVENT_SCHEDULE_PAST", "Cannot schedule event in the past.")
            ),
            StateFailureKind.ScheduledEventEndBeforeStart => InvalidFormBody(
                new FormErrors().Add(
                    "scheduled_end_time",
                    "GUILD_SCHEDULED_EVENT_SCHEDULE_INVALID",
                    "Cannot schedule event to end before it starts."
                )
            ),
            StateFailureKind.InvalidScheduledEventTransition => InvalidScheduledEventField("status", "This status change is not allowed."),
            StateFailureKind.ScheduledEventFieldFrozen => InvalidScheduledEventField(
                failure.Field ?? throw new InvalidOperationException("A ScheduledEventFieldFrozen failure carries its field."),
                "This field cannot be changed once the event is active."
            ),

            // Hypotheses, see docs/parity/errors.md: the codes of these field errors are not documented by Discord.
            StateFailureKind.InvalidChannelType => InvalidChannelType(failure.Choices),
            // Same field error: BASE_TYPE_CHOICES on type, with the thread types the parent takes.
            StateFailureKind.InvalidThreadType => InvalidChannelType(failure.Choices),
            StateFailureKind.ChannelTypeNotChangeable => ChannelTypeChangeInvalid(),
            StateFailureKind.InvalidChannelParent => InvalidChannelParent(failure.Index),
            StateFailureKind.ChannelParentNotCategory => ChannelParentNotCategory(failure.Index),
            StateFailureKind.ChannelCannotHaveParent => ChannelCannotHaveParent(failure.Index),
            StateFailureKind.ChannelParentFull => ChannelParentFull(failure.Index),
            StateFailureKind.InvalidChannelName => InvalidFormBody(AddEmptyChannelName(new FormErrors(), "name")),
            StateFailureKind.InvalidChannelTopic => InvalidChannelTopic(failure.Limit),
            StateFailureKind.ChannelTopicNotAllowed => ChannelTopicNotAllowed(),
            StateFailureKind.InvalidChannelUserLimit => InvalidChannelUserLimit(failure.Limit),
            StateFailureKind.ChannelBitrateTooHigh => InvalidChannelBitrate(failure.Limit),
            StateFailureKind.MaxGuildChannels => MaxGuildChannels(),
            StateFailureKind.TooManyParentChanges => OnlyOneParentChange(),
            StateFailureKind.InvalidGuildChannelReference => InvalidGuildChannelReference(
                failure.Field ?? throw new InvalidOperationException("An InvalidGuildChannelReference failure carries its field.")
            ),

            // Observed for the system message of a pin (UR-153).
            StateFailureKind.CannotReplyToSystemMessage => InvalidFormBody(
                new FormErrors().Add("message_reference", "REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE", "Cannot reply to a system message")
            ),

            // Hypothesis (docs/parity/errors.md): the code of the field error of a reply to a message that does not exist.
            StateFailureKind.UnknownMessageReference => InvalidFormBody(
                new FormErrors().Add("message_reference", "MESSAGE_REFERENCE_UNKNOWN_MESSAGE", "Unknown message")
            ),
            _ => throw new NotSupportedException($"The state failure {failure.Kind} has no catalog error yet."),
        };

    /// <summary>Tries to create one of the simple (detail-free) catalog errors for a status/code pair.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="code">The Discord JSON code.</param>
    /// <param name="error">The error when the pair is in the catalog.</param>
    /// <returns><see langword="true"/> when the pair is supported.</returns>
    public static bool TryCreateSimple(HttpStatusCode status, int code, [NotNullWhen(true)] out DiscordError? error)
    {
        error = (status, code) switch
        {
            (HttpStatusCode.Unauthorized, 0) => Unauthorized(),
            (HttpStatusCode.Forbidden, 50013) => MissingPermissions(),
            (HttpStatusCode.BadRequest, 50013) => RolePositionForbidden(),
            (HttpStatusCode.NotFound, 0) => NotFound(),
            (HttpStatusCode.NotFound, 10003) => UnknownChannel(),
            (HttpStatusCode.NotFound, 10004) => UnknownGuild(),
            (HttpStatusCode.Forbidden, 50001) => MissingAccess(),
            (HttpStatusCode.NotFound, 10006) => UnknownInvite(),
            (HttpStatusCode.NotFound, 10007) => UnknownMember(),
            (HttpStatusCode.NotFound, 10009) => UnknownOverwrite(),
            (HttpStatusCode.BadRequest, 30060) => MaxChannelOverwrites(),
            (HttpStatusCode.NotFound, 10011) => UnknownRole(),
            (HttpStatusCode.BadRequest, 50028) => InvalidRole(),
            (HttpStatusCode.BadRequest, 30005) => MaxGuildRoles(),
            (HttpStatusCode.NotFound, 10026) => UnknownBan(),
            (HttpStatusCode.Forbidden, 40007) => UserBanned(),
            (HttpStatusCode.BadRequest, 40032) => UserNotConnectedToVoice(),
            (HttpStatusCode.InternalServerError, 500000) => BanFailed(),
            (HttpStatusCode.NotFound, 10008) => UnknownMessage(),
            (HttpStatusCode.Forbidden, 50003) => CannotExecuteOnDm(),
            (HttpStatusCode.BadRequest, 50007) => CannotMessageUser(),
            (HttpStatusCode.Forbidden, 50007) => CannotSendMessagesToUser(),
            (HttpStatusCode.BadRequest, 50033) => InvalidRecipients(),
            (HttpStatusCode.Forbidden, 50005) => CannotEditOtherAuthor(),
            (HttpStatusCode.BadRequest, 50006) => EmptyMessage(),
            (HttpStatusCode.BadRequest, 160004) => ThreadAlreadyCreated(),
            (HttpStatusCode.BadRequest, 50068) => InvalidMessageType(),
            (HttpStatusCode.BadRequest, 50024) => CannotExecuteOnChannelType(),
            (HttpStatusCode.BadRequest, 50034) => MessageTooOldToBulkDelete(),
            (HttpStatusCode.BadRequest, 50008) => CannotSendInNonTextChannel(),
            (HttpStatusCode.BadRequest, 40033) => MessageAlreadyCrossposted(),
            (HttpStatusCode.BadRequest, 30052) => BitrateTooHigh(),
            (HttpStatusCode.BadRequest, 30013) => MaxGuildChannels(),
            (HttpStatusCode.BadRequest, 40009) => OnlyOneParentChange(),
            (HttpStatusCode.NotFound, 10014) => UnknownEmoji(),
            (HttpStatusCode.BadRequest, 10014) => UnknownReactionEmoji(),
            (HttpStatusCode.NotFound, 10002) => UnknownApplication(),
            (HttpStatusCode.NotFound, 10060) => UnknownSticker(),
            (HttpStatusCode.NotFound, 10061) => UnknownStickerPack(),
            (HttpStatusCode.BadRequest, 30039) => MaxStickersReached(),
            (HttpStatusCode.BadRequest, 50046) => InvalidFileUploaded(),
            (HttpStatusCode.BadRequest, 50080) => CannotEditStickers(),
            (HttpStatusCode.BadRequest, 50081) => InvalidStickerSent(),
            (HttpStatusCode.Forbidden, 20012) => UnauthorizedForApplication(),
            (HttpStatusCode.BadRequest, 30008) => MaxEmojisReached(),
            (HttpStatusCode.BadRequest, 30018) => MaxAnimatedEmojisReached(),
            (HttpStatusCode.Forbidden, 30010) => MaxReactionsReached(),
            (HttpStatusCode.BadRequest, 30003) => MaxPinsReached(),
            (HttpStatusCode.BadRequest, 30033) => MaxThreadMembersReached(),
            (HttpStatusCode.BadRequest, 50083) => ThreadArchived(),
            (HttpStatusCode.Forbidden, 160005) => ThreadLocked(),
            (HttpStatusCode.BadRequest, 10087) => UnknownTag(),
            (HttpStatusCode.BadRequest, 40067) => TagRequired(),
            (HttpStatusCode.BadRequest, 40066) => NoTagForNonModerators(),
            (HttpStatusCode.BadRequest, 40061) => DuplicateTagName(),
            (HttpStatusCode.BadRequest, 30047) => MaxPinnedThreadsReached(),
            (HttpStatusCode.BadRequest, 520001) => PollExpired(),
            (HttpStatusCode.BadRequest, 520003) => CannotEditPollMessage(),
            (HttpStatusCode.BadRequest, 520006) => CannotExpireNonPollMessage(),
            (HttpStatusCode.NotFound, 10067) => UnknownStageInstance(),
            (HttpStatusCode.NotFound, 10070) => UnknownGuildScheduledEvent(),
            (HttpStatusCode.BadRequest, 150006) => StageAlreadyOpen(),
            (HttpStatusCode.BadRequest, 180002) => FailedToCreateStageForEvent(),
            (HttpStatusCode.BadRequest, 30038) => MaximumGuildScheduledEvents(),
            (HttpStatusCode.BadRequest, 180000) => CannotUpdateFinishedEvent(),
            (HttpStatusCode.BadRequest, 200000) => MessageBlockedByAutoModeration(),
            (HttpStatusCode.BadRequest, 200001) => TitleBlockedByAutoModeration(),
            (HttpStatusCode.BadRequest, 50021) => CannotExecuteOnSystemMessage(),
            (HttpStatusCode.Forbidden, 50021) => CannotDeleteSystemMessage(),
            (HttpStatusCode.NotFound, 10013) => UnknownUser(),
            (HttpStatusCode.NotFound, 10062) => UnknownInteraction(),
            (HttpStatusCode.BadRequest, 40060) => InteractionAlreadyAcknowledged(),
            (HttpStatusCode.BadRequest, 40094) => FollowupLimitReached(),
            (HttpStatusCode.NotFound, 10015) => UnknownWebhook(),
            (HttpStatusCode.Unauthorized, 50027) => InvalidWebhookToken(),
            (HttpStatusCode.BadRequest, 30007) => MaxWebhooksReached(),
            (HttpStatusCode.BadRequest, 220001) => WebhookThreadRequired(),
            (HttpStatusCode.BadRequest, 220002) => WebhookThreadConflict(),
            (HttpStatusCode.BadRequest, 220003) => WebhookThreadNameOutsideForum(),
            (HttpStatusCode.Forbidden, 50025) => InvalidOAuth2AccessToken(),
            (HttpStatusCode.Forbidden, 160014) => CannotForwardUnreadableMessage(),
            (HttpStatusCode.Forbidden, 160002) => CannotReplyWithoutReadingHistory(),
            (HttpStatusCode.Forbidden, 50173) => CannotSendVoiceMessages(),
            (HttpStatusCode.BadRequest, 50055) => InvalidGuild(),
            (HttpStatusCode.BadRequest, 50074) => ChannelRequiredForCommunity(),
            (HttpStatusCode.NotFound, 10063) => UnknownApplicationCommand(),
            (HttpStatusCode.BadRequest, 30032) => MaxApplicationCommands(),
            (HttpStatusCode.BadRequest, 30034) => MaxDailyApplicationCommandCreates(),
            (HttpStatusCode.Forbidden, 20001) => BotsCannotUseThisEndpoint(),
            (HttpStatusCode.BadRequest, 50109) => InvalidJson(),
            (HttpStatusCode.RequestEntityTooLarge, 40005) => RequestEntityTooLarge(),
            (HttpStatusCode.InternalServerError, 0) => InternalServerError(),
            (HttpStatusCode.BadGateway, 0) => BadGateway(),
            _ => null,
        };
        return error is not null;
    }

    /// <summary>Serializes the Discord JSON body.</summary>
    /// <returns>UTF-8 JSON bytes.</returns>
    public byte[] ToJson() =>
        JsonSerializer.SerializeToUtf8Bytes(
            new ErrorResponse
            {
                Message = Message,
                Code = Code,
                Errors = _formErrors?.Root,
            },
            FakeDiscordJsonContext.Default.ErrorResponse
        );
}
