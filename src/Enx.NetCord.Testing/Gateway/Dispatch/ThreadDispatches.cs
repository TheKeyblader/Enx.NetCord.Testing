using System.Buffers;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.Threads;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The thread dispatches (ADR 0020, § 8; <c>gateway-events.mdx</c>, « Threads »): <c>THREAD_CREATE</c>, <c>THREAD_UPDATE</c>,
/// <c>THREAD_DELETE</c>, <c>THREAD_LIST_SYNC</c> and <c>THREAD_MEMBER_UPDATE</c> under <c>GUILDS</c>, <c>THREAD_MEMBERS_UPDATE</c> under
/// <c>GUILD_MEMBERS</c>, or <c>GUILDS</c> when the bot itself is added or removed. A thread is written as <c>GET /channels/{channel_id}</c>
/// renders it, with the bot's <c>member</c> when it is in the thread. The messages of a thread have their own dispatches: no thread event
/// tells their counters. The threads a deleted channel takes with it have no fact, so no <c>THREAD_DELETE</c> (hypothesis, UR-207).
/// </summary>
/// <remarks>
/// Whether the bot sees the thread is not judged here: the state does not queue the fact of a thread the bot does not see
/// (<c>IsUnseenThreadFactUnderLock</c>).
/// </remarks>
internal static class ThreadDispatches
{
    /// <summary>The event of a created thread, and of an existing one the bot enters.</summary>
    public const string ThreadCreate = "THREAD_CREATE";

    /// <summary>The event of a changed thread.</summary>
    public const string ThreadUpdate = "THREAD_UPDATE";

    /// <summary>The event of a deleted thread.</summary>
    public const string ThreadDelete = "THREAD_DELETE";

    /// <summary>The event of the bot's own membership of a thread.</summary>
    public const string ThreadMemberUpdate = "THREAD_MEMBER_UPDATE";

    /// <summary>The event of the members who join or leave a thread.</summary>
    public const string ThreadMembersUpdate = "THREAD_MEMBERS_UPDATE";

    /// <summary>The event of the active threads of the channels the bot gains access to.</summary>
    public const string ThreadListSync = "THREAD_LIST_SYNC";

    /// <summary>Translates a created thread: the thread and <c>newly_created</c>.</summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatches.</returns>
    public static IReadOnlyList<GatewayDispatch> CreateOf(ThreadCreated created) => [ThreadCreateOf(created.Thread, newlyCreated: true)];

    /// <summary>
    /// Translates a changed thread. A thread that leaves the archive is followed by <c>THREAD_MEMBER_UPDATE</c> when the bot is in it
    /// (<c>threads.mdx</c>, « Unarchiving a Thread »).
    /// </summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatches.</returns>
    public static IReadOnlyList<GatewayDispatch> UpdateOf(ThreadUpdated updated)
    {
        var update = new GatewayDispatch(ThreadUpdate, updated.Thread.GuildId, SerializeThread(updated.Thread));
        return updated.Unarchived && updated.Thread.Thread!.BotMember is { } member
            ? [update, MemberUpdateOf(updated.Thread.GuildId!.Value, member)]
            : [update];
    }

    /// <summary>Translates a deleted thread: <c>id</c>, <c>guild_id</c>, <c>parent_id</c> and <c>type</c> only.</summary>
    /// <param name="deleted">The fact, with the thread as it was.</param>
    /// <returns>The dispatches.</returns>
    public static IReadOnlyList<GatewayDispatch> DeleteOf(ThreadDeleted deleted)
    {
        var thread = deleted.Thread;
        var payload = new ThreadDeletePayload
        {
            Id = DispatchJson.Id(thread.Id),
            GuildId = DispatchJson.Id(thread.GuildId!.Value),
            ParentId = DispatchJson.Id(thread.ParentId!.Value),
            Type = (int)thread.Kind,
        };
        return [new(ThreadDelete, thread.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.ThreadDeletePayload))];
    }

    /// <summary>
    /// Translates the members who join or leave a thread. The bot that enters a thread that existed gets its <c>THREAD_CREATE</c> first,
    /// without <c>newly_created</c> (« Thread Create »; the order is a hypothesis, UR-205).
    /// </summary>
    /// <param name="updated">The fact.</param>
    /// <param name="botId">The bot's user ID.</param>
    /// <returns>The dispatches.</returns>
    public static IReadOnlyList<GatewayDispatch> MembersUpdateOf(ThreadMembersUpdated updated, ulong botId)
    {
        var isBotAdded = updated.Added.Any(member => member.Thread.UserId == botId);
        var isBotRemoved = updated.RemovedIds.Contains(botId);

        // Without GUILD_MEMBERS, a session receives the event for the bot only, and learns nothing of the others.
        var guildId = updated.Thread.GuildId;
        var members =
            isBotAdded || isBotRemoved
                ? GatewayDispatch.Shaped(ThreadMembersUpdate, guildId, shape =>
                    WriteMembersUpdate(updated, (shape.Intents & GatewayIntents.GuildUsers) != 0 ? null : botId)
                ) with
                {
                    ConcernsCurrentUser = true,
                }
                : new GatewayDispatch(ThreadMembersUpdate, guildId, WriteMembersUpdate(updated, onlyUserId: null));
        return isBotAdded && !updated.IsCreation ? [ThreadCreateOf(updated.Thread, newlyCreated: false), members] : [members];
    }

    /// <summary>
    /// Writes a thread of <c>GUILD_CREATE.threads</c>: the thread object, whose <c>member</c> has neither <c>id</c> nor <c>user_id</c>
    /// (<c>channel.mdx</c>, « Thread Member Structure »).
    /// </summary>
    /// <param name="writer">The writer, inside the array.</param>
    /// <param name="thread">The thread, with the bot's membership of it.</param>
    public static void WriteInGuildCreate(Utf8JsonWriter writer, ChannelSnapshot thread)
    {
        writer.WriteStartObject();
        DispatchJson.CopyProperties(writer, SerializeThread(thread), "member");
        if (thread.Thread!.BotMember is { } member)
        {
            writer.WriteStartObject("member");
            DispatchJson.CopyProperties(writer, SerializeMember(ThreadWire.ToMember(member)), "id", "user_id");
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Translates the access gained to channels: <c>guild_id</c>, <c>channel_ids</c>, <c>threads</c> and <c>members</c> (« Thread List Sync »).
    /// The bot's membership is written in <c>members</c> only, not in each thread (hypothesis, UR-228).
    /// </summary>
    /// <param name="gained">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch ListSyncOf(ThreadAccessGained gained) =>
        new(
            ThreadListSync,
            gained.GuildId,
            WriteObject(writer =>
            {
                writer.WriteString("guild_id", DispatchJson.Id(gained.GuildId));

                writer.WriteStartArray("channel_ids");
                foreach (var id in gained.ChannelIds)
                {
                    writer.WriteStringValue(DispatchJson.Id(id));
                }

                writer.WriteEndArray();

                writer.WriteStartArray("threads");
                foreach (var thread in gained.Threads)
                {
                    writer.WriteStartObject();
                    DispatchJson.CopyProperties(writer, SerializeThread(thread), "member");
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                writer.WriteStartArray("members");
                foreach (var member in gained.Threads.Select(thread => thread.Thread!.BotMember).OfType<ThreadMemberSnapshot>())
                {
                    writer.WriteStartObject();
                    DispatchJson.CopyProperties(writer, SerializeMember(ThreadWire.ToMember(member)));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            })
        );

    private static GatewayDispatch ThreadCreateOf(ChannelSnapshot thread, bool newlyCreated)
    {
        var data = SerializeThread(thread);
        return new(
            ThreadCreate,
            thread.GuildId,
            newlyCreated
                ? WriteObject(writer =>
                {
                    DispatchJson.CopyProperties(writer, data);
                    writer.WriteBoolean("newly_created", true);
                })
                : data
        );
    }

    private static GatewayDispatch MemberUpdateOf(ulong guildId, ThreadMemberSnapshot member) =>
        new(
            ThreadMemberUpdate,
            guildId,
            WriteObject(writer =>
            {
                DispatchJson.CopyProperties(writer, SerializeMember(ThreadWire.ToMember(member)));
                writer.WriteString("guild_id", DispatchJson.Id(guildId));
            })
        );

    // `onlyUserId`: the only user the lists may name, or null for all. A list left empty is omitted (both are optional; hypothesis, UR-205).
    private static byte[] WriteMembersUpdate(ThreadMembersUpdated updated, ulong? onlyUserId) =>
        WriteObject(writer =>
        {
            var thread = ThreadWire.ToThread(updated.Thread);
            writer.WriteString("id", thread.Id);
            writer.WriteString("guild_id", thread.GuildId);
            writer.WriteNumber("member_count", thread.MemberCount);

            var added = updated.Added.Where(member => onlyUserId is null || member.Thread.UserId == onlyUserId).ToList();
            if (added.Count > 0)
            {
                writer.WriteStartArray("added_members");
                foreach (var member in added)
                {
                    writer.WriteStartObject();
                    DispatchJson.CopyProperties(
                        writer,
                        SerializeMember(ThreadWire.ToMember(member.Thread, MemberWire.ToMember(member.Guild)))
                    );

                    // Nullable, and always written: the fact does not carry the presence (hypothesis, UR-205).
                    writer.WriteNull("presence");
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            var removed = updated.RemovedIds.Where(id => onlyUserId is null || id == onlyUserId).ToList();
            if (removed.Count > 0)
            {
                writer.WriteStartArray("removed_member_ids");
                foreach (var id in removed)
                {
                    writer.WriteStringValue(DispatchJson.Id(id));
                }

                writer.WriteEndArray();
            }
        });

    private static byte[] SerializeThread(ChannelSnapshot thread) =>
        JsonSerializer.SerializeToUtf8Bytes(ThreadWire.ToThread(thread), FakeDiscordJsonContext.Default.ThreadResponse);

    private static byte[] SerializeMember(ThreadMemberResponse member) =>
        JsonSerializer.SerializeToUtf8Bytes(member, FakeDiscordJsonContext.Default.ThreadMemberResponse);

    private static byte[] WriteObject(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
