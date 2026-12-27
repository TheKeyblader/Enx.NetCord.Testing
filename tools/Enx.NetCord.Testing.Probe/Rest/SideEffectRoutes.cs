using System.Text.Json;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>
/// The routes and body fields that do more than their name says: they kick, ban, notify or write a message by a side effect
/// (docs/technical/probe.md, "Routes à effet de bord"). No scenario needs them, so they are never sent and no named exception opens
/// them. What a scenario does need, and depends on the run, is judged by <see cref="TargetPolicy"/>. A <c>GET</c> changes nothing and
/// is not judged here.
/// </summary>
internal static class SideEffectRoutes
{
    /// <summary>Why the request must not be sent, or <see langword="null"/>.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="segments">The percent-decoded segments of the path (<see cref="MessageRoutes.Segments"/>).</param>
    /// <param name="payload">The body as it leaves.</param>
    public static string? Refusal(HttpMethod method, string[] segments, GuardPayload payload) =>
        method == HttpMethod.Get ? null : Route(method, segments) ?? Field(method, segments, payload);

    private static string? Route(HttpMethod method, string[] segments) =>
        segments switch
        {
            ["webhooks", _, _, "slack" or "github"] =>
                "A Slack or GitHub webhook has no allowed_mentions: its text could mention everyone.",
            ["guilds", _] when method == HttpMethod.Delete => "Deleting a guild removes every member.",
            ["guilds", _, "integrations", _] => "Removing an integration also kicks its bot.",
            ["guilds", _, "prune"] => "A prune kicks members nobody named.",
            ["guilds", _, "incident-actions"] => "Incident actions turn off invites and direct messages for every member.",
            ["guilds", _, "requests", _] => "Answering a join request admits or rejects a user.",
            ["guilds", _, "scheduled-events", ..] => "A scheduled event may notify the members interested in it.",
            ["guilds", _, "auto-moderation", ..] => "An auto moderation rule writes alerts and times members out.",
            ["guilds", _, "voice-states", _] => "A voice state moves a member to another channel or to the speakers.",
            ["channels", _, "followers"] => "Following a channel writes a system message and relays the messages of another one.",
            ["channels", _, "recipients", _] => "A recipient added to a group DM is notified, a recipient removed is expelled.",
            ["channels", _, "thread-members", not "@me"] => "A user added to a thread is notified, a user removed is expelled from it.",
            ["channels", _, "polls", _, "expire"] => "Ending a poll posts a message that mentions its author.",
            ["lobbies", ..] => "Lobby routes add and remove members and write into linked channels.",
            ["partner-sdk", ..] => "Partner SDK routes act on user accounts.",
            _ => null,
        };

    private static string? Field(HttpMethod method, string[] segments, GuardPayload payload) =>
        segments switch
        {
            ["guilds", _] when method == HttpMethod.Patch => Holds(
                payload,
                "owner_id",
                "owner_id",
                _ => true,
                "owner_id gives the guild to another user."
            ),
            ["channels", _, "invites"] when method == HttpMethod.Post => Holds(
                payload,
                "temporary",
                "temporary",
                value => value.ValueKind != JsonValueKind.False,
                "A temporary invite kicks who joined by it once disconnected."
            ),
            // The docs do not say whether the callback posts a message, as the entry point handled by Discord does.
            ["interactions", _, _, "callback"] when method == HttpMethod.Post => Holds(
                payload,
                "type",
                "12",
                value => value.ToString() == "12",
                "Launching an activity may post a message in the channel."
            ),
            _ => null,
        };

    // Every occurrence of the field is read. An unreadable body is refused when its raw text may hide it.
    private static string? Holds(GuardPayload payload, string name, string searched, Func<JsonElement, bool> opens, string reason)
    {
        if (payload.IsAbsent)
        {
            return null;
        }

        if (payload.Root is not { ValueKind: JsonValueKind.Object } root)
        {
            return payload.MayHide(searched) ? $"The body cannot be read and may hold {name}." : null;
        }

        return root.EnumerateObject().Any(p => p.NameEquals(name) && opens(p.Value)) ? reason : null;
    }
}
