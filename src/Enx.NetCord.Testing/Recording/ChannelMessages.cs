using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>The messages a channel held at one instant, as a user would see them.</summary>
/// <remarks>
/// A detached snapshot taken by <see cref="FakeDiscordMessages"/>: later changes of the channel never reach it. A message edited before the
/// snapshot has its current content, a deleted one is absent (the request that wrote it stays in <see cref="DiscordRecording.Requests"/>), and
/// an ephemeral message is in no channel. The content is whole, whatever the intents of the bot. The messages keep a client owned by the fake:
/// their methods act on the fake.
/// </remarks>
public sealed class ChannelMessages
{
    internal ChannelMessages(
        ulong channelId,
        IReadOnlyList<RestMessage> all,
        IReadOnlyList<RestMessage> sent,
        IReadOnlyList<RecordedRestRequest> refusedRequests
    )
    {
        ChannelId = channelId;
        All = all;
        Sent = sent;
        RefusedRequests = refusedRequests;
    }

    /// <summary>Gets the ID of the channel.</summary>
    public ulong ChannelId { get; }

    /// <summary>Gets every message of the channel, from everyone, system messages included, oldest first.</summary>
    public IReadOnlyList<RestMessage> All { get; }

    /// <summary>Gets the messages the bot wrote, oldest first; they are instances of <see cref="All"/>.</summary>
    /// <remarks>
    /// Written by the bot or by a webhook of its application, and of type default, reply, chat input command or context menu command: no system
    /// message. A deferred response still loading is not a message the bot sent yet: it is only in <see cref="All"/>.
    /// </remarks>
    public IReadOnlyList<RestMessage> Sent { get; }

    /// <summary>
    /// Gets the REST attempts of the whole fake without a successful response, as recorded before the snapshot: the failure messages list them.
    /// </summary>
    internal IReadOnlyList<RecordedRestRequest> RefusedRequests { get; }
}
