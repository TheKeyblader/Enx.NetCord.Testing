using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Configuration;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>
/// The guard of the targets (ADR 0015 section 7.3, 7.9 and amendments 15F and 15G): a request only names guilds of the whitelist, IDs
/// that are configured, created by the run or captured from an authorized response, or the sentinel <c>1</c>; it bans and kicks nobody
/// outside <c>Users:*</c>, never the operator nor the bot; it writes private messages to configured accounts only; it mentions nobody,
/// unless a named exception (<see cref="GuardExceptions"/>) says so; it never edits, unless inertly, a reply to someone else
/// (<see cref="ReplyReferences"/>); and it never takes a route that does more than its name says (<see cref="SideEffectRoutes"/>).
/// <para>
/// It lives as long as the launch, which may run several scenarios: what <b>allows</b> holds for one scenario
/// (<see cref="BeginScenario"/> forgets it), what <b>refuses</b> holds for the whole launch.
/// </para>
/// </summary>
internal sealed partial class TargetPolicy
{
    /// <summary>The ID that stands for a resource that does not exist.</summary>
    public const string Sentinel = "1";

    private readonly HashSet<string> _guilds;
    private readonly HashSet<string> _users;
    private readonly HashSet<string> _ids;
    private readonly string? _operator;
    private readonly string? _second;
    private readonly string? _application;
    private string? _bot;

    // Allows: one scenario.
    private readonly HashSet<string> _temporaryChannels = new(StringComparer.Ordinal);
    private readonly HashSet<string> _createdChannels = new(StringComparer.Ordinal);
    private readonly HashSet<string> _exemptedMessages = new(StringComparer.Ordinal);

    // The messages a POST of the run showed as written by the bot, with their channel.
    private readonly HashSet<(string Channel, string Message)> _botMessages = [];

    // Refuses: the whole launch. A token is never kept, only its SHA-256.
    private readonly HashSet<string> _mentionMessages = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mentionTokens = new(StringComparer.Ordinal);
    private readonly HashSet<string> _selfDirectMessages = new(StringComparer.Ordinal);

    /// <summary>Creates a policy.</summary>
    public TargetPolicy(
        IEnumerable<string> guilds,
        IEnumerable<string> otherConfiguredIds,
        IEnumerable<string> users,
        string? operatorId,
        string? secondId,
        string? applicationId
    )
    {
        _guilds = new HashSet<string>(guilds, StringComparer.Ordinal);
        _users = new HashSet<string>(users, StringComparer.Ordinal);
        _ids = new HashSet<string>(otherConfiguredIds, StringComparer.Ordinal);
        _operator = operatorId;
        _second = secondId;
        _application = applicationId;
    }

    /// <summary>The policy of a configuration.</summary>
    public static TargetPolicy From(ProbeConfiguration configuration) =>
        new(
            configuration.WhitelistedGuilds,
            configuration.NonGuildIds,
            configuration.ConfiguredUsers,
            configuration.Operator,
            configuration.Get("Users:Second"),
            configuration.ApplicationId
        );

    /// <summary>The bot of the run, as <c>GET /users/@me</c> says it, never as the configuration does.</summary>
    public void KnowBot(string id)
    {
        _bot = id;
        _ids.Add(id);
    }

    /// <summary>Forgets what only allowed something to the scenario that ran before.</summary>
    public void BeginScenario()
    {
        _temporaryChannels.Clear();
        _createdChannels.Clear();
        _exemptedMessages.Clear();
        _botMessages.Clear();
    }

    /// <summary>Allows an ID of a resource this run created.</summary>
    public void AllowCreated(string id) => _ids.Add(id);

    /// <summary>Allows an ID read in the response to an authorized request.</summary>
    public void AllowCaptured(string id) => _ids.Add(id);

    /// <summary>Remembers a channel the scenario created before its first step: real mentions may be written there.</summary>
    public void TrustTemporaryChannel(string id) => _temporaryChannels.Add(id);

    /// <summary>Throws <see cref="ProbeGuardException"/> when the request must not be sent.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path after <c>/api/v10</c>, with a leading <c>/</c> and no query.</param>
    /// <param name="body">The JSON body text, if any.</param>
    /// <param name="exemption">The named exception of the step, if it has one.</param>
    public void Check(HttpMethod method, string path, string? body, SendExemption? exemption = null) =>
        Check(method, path, GuardPayload.Of(body), exemption);

    /// <summary>The same, with the body already read (<see cref="GuardPayload.ReadAsync"/>).</summary>
    public void Check(HttpMethod method, string path, GuardPayload payload, SendExemption? exemption)
    {
        var segments = MessageRoutes.Segments(path);
        // %2F and %5C: Discord could read two segments where every check below reads one.
        if (segments.Any(s => s.Contains('/') || s.Contains('\\')))
        {
            throw new ProbeGuardException("A path segment that holds an encoded slash or backslash is never sent.");
        }

        CheckIds(segments);
        CheckSelfDirectMessageChannel(method, segments);
        if (SideEffectRoutes.Refusal(method, segments, payload) is { } sideEffect)
        {
            throw new ProbeGuardException(sideEffect);
        }

        var route = MessageRoutes.Classify(method, segments);
        var opensDirectMessage = method == HttpMethod.Post && segments is ["users", _, "channels"];
        CheckExemption(exemption, route, opensDirectMessage);
        CheckModeration(method, segments, payload);
        CheckCrosspost(method, segments);
        if (opensDirectMessage)
        {
            CheckDirectMessage(payload, exemption?.Kind == GuardExceptionKind.SelfDirectMessage);
        }

        CheckStageNotification(method, segments, payload);
        if (route is not null)
        {
            CheckMentions(route, payload, exemption);
        }
    }

    /// <summary>
    /// What may be read of a 2xx answer to a list of invites (<c>GET /guilds/{id}/invites</c>, <c>GET /channels/{id}/invites</c>): the
    /// invites of the channels the run created, and nothing of those that were there before, not even how many. <see langword="null"/>
    /// for any other request. An answer that is not a list is replaced by an empty one.
    /// </summary>
    public string? OwnInvites(HttpMethod method, string path, string responseBody)
    {
        if (method != HttpMethod.Get || MessageRoutes.Segments(path) is not ["guilds" or "channels", _, "invites"])
        {
            return null;
        }

        var own = new JsonArray();
        try
        {
            foreach (var invite in (JsonNode.Parse(responseBody) as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                var channel = (invite["channel"] as JsonObject)?["id"] ?? invite["channel_id"];
                if (channel is JsonValue value && value.TryGetValue<string>(out var id) && _createdChannels.Contains(id))
                {
                    own.Add(invite.DeepClone());
                }
            }
        }
        catch (JsonException)
        {
            // Unreadable: nothing of it is kept.
        }

        return own.ToJsonString();
    }

    /// <summary>Keeps what a 2xx response says about what the guard must refuse, or may allow, afterwards.</summary>
    public void Record(HttpMethod method, string path, GuardPayload payload, SendExemption? exemption, string responseBody)
    {
        var segments = MessageRoutes.Segments(path);
        var route = MessageRoutes.Classify(method, segments);
        var token = segments is ["webhooks" or "interactions", _, var segment, ..] ? Fingerprint(segment) : null;
        var (id, others) = ResponseIds(responseBody);
        IEnumerable<string> ids = id is null ? others : [id, .. others];

        if (route is not null && MessageGuard.CarriesMention(route, payload))
        {
            _mentionMessages.UnionWith(ids);
            if (token is not null)
            {
                _mentionTokens.Add(token);
            }
        }

        RecordReplies(route, segments, token, responseBody);

        // Under a retained token, @original has no ID: whatever a response under it names is a message with a mention.
        if (token is not null && _mentionTokens.Contains(token))
        {
            _mentionMessages.UnionWith(ids);
        }

        if (id is not null && method == HttpMethod.Post && segments is ["guilds", _, "channels"])
        {
            _createdChannels.Add(id);
        }

        if (id is null || exemption is null)
        {
            return;
        }

        if (exemption.Kind == GuardExceptionKind.SelfDirectMessage)
        {
            _selfDirectMessages.Add(id);
        }
        else if (exemption.Kind == GuardExceptionKind.RealMentions && route?.Kind == MessageRouteKind.ChannelCreate)
        {
            _exemptedMessages.Add(id);
        }
    }

    // What the answer says about replies (amendment 15G): the message the run just created as the bot, then every message that
    // replies to someone else, which counts as one with a mention for the whole launch.
    private void RecordReplies(MessageRoute? route, string[] segments, string? token, string responseBody)
    {
        if (ReplyReferences.Read(responseBody) is not { } answer)
        {
            return;
        }

        if (
            route is { Kind: MessageRouteKind.ChannelCreate, ChannelId: { } created }
            && _bot is not null
            && ReplyReferences.MessageOfTheBot(answer, _bot) is { } own
        )
        {
            _botMessages.Add((created, own));
        }

        var channel = segments is ["channels", var segment, ..] ? segment : null;
        var replies = ReplyReferences.RepliesToOthers(answer, channel, (c, m) => _botMessages.Contains((c, m)));
        if (replies.Count == 0)
        {
            return;
        }

        _mentionMessages.UnionWith(replies);
        if (token is not null)
        {
            _mentionTokens.Add(token);
        }
    }

    private void CheckIds(string[] segments)
    {
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (!DigitsOnly().IsMatch(segment) || segment == Sentinel)
            {
                continue;
            }

            if (i > 0 && segments[i - 1] == "guilds")
            {
                if (!_guilds.Contains(segment))
                {
                    throw new ProbeGuardException($"The guild at '{Describe(segments, i)}' is not in the whitelist (Guilds:*).");
                }
            }
            else if (!_ids.Contains(segment) && !_guilds.Contains(segment))
            {
                throw new ProbeGuardException(
                    $"The ID at '{Describe(segments, i)}' is neither configured, created by this run nor captured from a response."
                );
            }
        }
    }

    // Nothing but its closing reaches the direct message of the bot with itself.
    private void CheckSelfDirectMessageChannel(HttpMethod method, string[] segments)
    {
        if (!segments.Any(_selfDirectMessages.Contains))
        {
            return;
        }

        if (method != HttpMethod.Delete || segments is not ["channels", _])
        {
            throw new ProbeGuardException("The direct message of the bot with itself only takes DELETE /channels/{id}.");
        }
    }

    private static void CheckExemption(SendExemption? exemption, MessageRoute? route, bool opensDirectMessage)
    {
        var fits = exemption?.Kind switch
        {
            null => true,
            GuardExceptionKind.RealMentions => route?.Kind is MessageRouteKind.ChannelCreate or MessageRouteKind.ChannelEdit,
            GuardExceptionKind.SelfDirectMessage => opensDirectMessage,
            GuardExceptionKind.SelfReply => route?.Kind == MessageRouteKind.ChannelCreate,
            _ => false,
        };
        if (!fits)
        {
            throw new ProbeGuardException("The named exception of the step does not apply to this route.");
        }
    }

    private void CheckModeration(HttpMethod method, string[] segments, GuardPayload payload)
    {
        switch (segments)
        {
            case ["guilds", _, "bans", var user] when method == HttpMethod.Put || method == HttpMethod.Delete:
                CheckTarget(user);
                break;
            case ["guilds", _, "members", var user] when method == HttpMethod.Delete:
                CheckTarget(user);
                break;
            case ["guilds", _, "bulk-ban"] when method == HttpMethod.Post:
                CheckBulkBan(payload);
                break;
            case ["guilds", _, "members", var member] when method == HttpMethod.Patch:
                CheckMemberChange(member, payload);
                break;
        }
    }

    // "Modify member" can also time a member out, mute it, or disconnect it from voice.
    private void CheckMemberChange(string member, GuardPayload payload)
    {
        if (payload.IsAbsent)
        {
            return;
        }

        if (payload.Root is not { ValueKind: JsonValueKind.Object } root)
        {
            if (payload.MayHide("channel_id", "communication_disabled_until", "mute", "deaf"))
            {
                throw new ProbeGuardException("The body of the member change cannot be read and may sanction the member.");
            }

            return;
        }

        foreach (var property in root.EnumerateObject())
        {
            // channel_id moves the member to another voice channel, or disconnects it (null): judged whatever its value.
            var sanctions =
                property.NameEquals("channel_id")
                || (
                    property.NameEquals("communication_disabled_until")
                        ? property.Value.ValueKind != JsonValueKind.Null
                        : (property.NameEquals("mute") || property.NameEquals("deaf"))
                            && property.Value.ValueKind is not (JsonValueKind.False or JsonValueKind.Null)
                );
            if (sanctions)
            {
                CheckSanctionTarget(member);
            }
        }
    }

    private void CheckSanctionTarget(string target)
    {
        if (target is Sentinel or "@me")
        {
            return;
        }

        // The bot itself may be named by the application ID (UR-030): Discord refuses its own timeout.
        if (_bot is not null && (target == _bot || target == _application || (target != _operator && _users.Contains(target))))
        {
            return;
        }

        throw new ProbeGuardException(
            "A timeout, a mute, a deafening or a voice move only targets the bot or an account of Users:* other than the operator."
        );
    }

    // A published message is copied into every channel that follows: only a channel this run created has no follower to surprise.
    private void CheckCrosspost(HttpMethod method, string[] segments)
    {
        if (
            method == HttpMethod.Post
            && segments is ["channels", var channel, "messages", _, "crosspost"]
            && channel != Sentinel
            && !_temporaryChannels.Contains(channel)
            && !_createdChannels.Contains(channel)
        )
        {
            throw new ProbeGuardException("A crosspost is only sent in a channel this run created.");
        }
    }

    private void CheckTarget(string target)
    {
        if (target == Sentinel)
        {
            return;
        }

        if (_bot is null || target == _bot)
        {
            throw new ProbeGuardException("A ban or kick never targets the bot (and is not sent before the bot is known).");
        }

        if (target == _operator)
        {
            throw new ProbeGuardException("A ban or kick never targets the operator account.");
        }

        if (!_users.Contains(target))
        {
            throw new ProbeGuardException("A ban or kick only targets an account configured under Users:*.");
        }
    }

    private void CheckBulkBan(GuardPayload payload)
    {
        if (payload.IsAbsent)
        {
            return;
        }

        if (payload.Root is not { ValueKind: JsonValueKind.Object } root)
        {
            if (payload.MayHide("user_ids"))
            {
                throw new ProbeGuardException("The body of the bulk ban cannot be read and may name users.");
            }

            return;
        }

        foreach (var property in root.EnumerateObject().Where(p => p.NameEquals("user_ids")))
        {
            if (property.Value.ValueKind != JsonValueKind.Array)
            {
                throw new ProbeGuardException("The user_ids of a bulk ban must be a list.");
            }

            foreach (var entry in property.Value.EnumerateArray())
            {
                CheckTarget(
                    IdText(entry)
                        ?? throw new ProbeGuardException("An entry of the user_ids of a bulk ban is neither a string nor a number.")
                );
            }
        }
    }

    private void CheckDirectMessage(GuardPayload payload, bool self)
    {
        var recipients = 0;
        if (payload.Root is { ValueKind: JsonValueKind.Object } root)
        {
            foreach (var property in root.EnumerateObject().Where(p => p.NameEquals("recipient_id")))
            {
                recipients++;
                CheckRecipient(
                    IdText(property.Value) ?? throw new ProbeGuardException("A recipient_id is neither a string nor a number."),
                    self
                );
            }
        }
        else if (!payload.IsAbsent && payload.MayHide("recipient_id"))
        {
            throw new ProbeGuardException("The body cannot be read and may name the recipient of a direct message.");
        }

        if (self && recipients == 0)
        {
            throw new ProbeGuardException("The exception self-dm only opens the direct message of the bot: no recipient was read.");
        }
    }

    private void CheckRecipient(string recipient, bool self)
    {
        if (_bot is not null && recipient == _bot)
        {
            if (!self)
            {
                throw new ProbeGuardException("A direct message with the bot itself needs the named exception self-dm.");
            }

            return;
        }

        if (self)
        {
            throw new ProbeGuardException("The exception self-dm only opens the direct message of the bot with itself.");
        }

        if (recipient != Sentinel && (_bot is null || !_users.Contains(recipient)))
        {
            throw new ProbeGuardException("A direct message is only opened with an account configured under Users:*.");
        }
    }

    // A stage instance can notify @everyone without any text. No exception opens it.
    private static void CheckStageNotification(HttpMethod method, string[] segments, GuardPayload payload)
    {
        if (method != HttpMethod.Post || segments is not ["stage-instances"] || payload.IsAbsent)
        {
            return;
        }

        if (
            payload.Root is not { ValueKind: JsonValueKind.Object } root
            || root.EnumerateObject().Any(p => p.NameEquals("send_start_notification") && p.Value.ValueKind != JsonValueKind.False)
        )
        {
            throw new ProbeGuardException("A stage instance that may notify @everyone (send_start_notification) is never sent.");
        }
    }

    private void CheckMentions(MessageRoute route, GuardPayload payload, SendExemption? exemption)
    {
        var token = route.Token is { } segment ? Fingerprint(segment) : null;
        var update = MessageGuard.UpdatesMessage(route, payload);

        // A callback that updates a message does not name it: it counts as one with a mention as soon as there is one. A callback
        // without with_response gives no message ID: only its token tells.
        var hasMention =
            (route.MessageId is { } message && _mentionMessages.Contains(message))
            || (token is not null && _mentionTokens.Contains(token))
            || (update && (_mentionMessages.Count > 0 || _mentionTokens.Count > 0));

        IReadOnlySet<string>? mentionable =
            exemption?.Kind == GuardExceptionKind.RealMentions
                ? exemption.AccountIds.Where(id => id == _operator || id == _second).ToHashSet(StringComparer.Ordinal)
                : null;
        var selfReply = exemption?.Kind == GuardExceptionKind.SelfReply;
        var facts = new MessageFacts(
            route.ChannelId is { } channel && _temporaryChannels.Contains(channel),
            route.MessageId is { } edited && _exemptedMessages.Contains(edited),
            hasMention,
            selfReply
                && route.ChannelId is { } cited
                && MessageGuard.RepliesToItself(payload, cited, message => _botMessages.Contains((cited, message)))
        );
        if (MessageGuard.Refusal(route, payload, mentionable, facts, selfReply) is { } refusal)
        {
            throw new ProbeGuardException(refusal);
        }

        // Kept when the request leaves as well as when it is answered: a lost response may hide a message that was edited.
        if (MessageGuard.CarriesMention(route, payload))
        {
            if ((route.IsEdit || update) && route.MessageId is { } target && target != "@original")
            {
                _mentionMessages.Add(target);
            }

            if (token is not null)
            {
                _mentionTokens.Add(token);
            }
        }
    }

    private static string Fingerprint(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // A string or a number, by its decimal text.
    private static string? IdText(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };

    // The ID of what a response describes, and the other message IDs it may hold (a forum post, a callback response).
    private static (string? Id, List<string> Others) ResponseIds(string body)
    {
        var others = new List<string>();
        if (GuardPayload.Of(body).Root is not { ValueKind: JsonValueKind.Object } root)
        {
            return (null, others);
        }

        foreach (
            var path in (ReadOnlySpan<string[]>)
                [
                    ["message", "id"],
                    ["resource", "message", "id"],
                    ["interaction", "response_message_id"],
                ]
        )
        {
            if (Text(root, path) is { } other)
            {
                others.Add(other);
            }
        }

        return (Text(root, "id"), others);
    }

    private static string? Text(JsonElement element, params ReadOnlySpan<string> path)
    {
        foreach (var name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
            {
                return null;
            }
        }

        return IdText(element);
    }

    private static string Describe(string[] segments, int index) =>
        string.Join(
            '/',
            segments.Select(
                (s, i) =>
                    i == index ? "<id>"
                    : DigitsOnly().IsMatch(s) ? "<id>"
                    : s
            )
        );

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex DigitsOnly();
}
