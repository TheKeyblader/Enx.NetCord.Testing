using System.Buffers;
using System.Collections.Immutable;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The message dispatches (<c>gateway-events.mdx</c>, « Messages »). <c>MESSAGE_CREATE</c> and <c>MESSAGE_UPDATE</c> carry the message object of
/// the REST routes (<see cref="MessageWire"/>) with the extra fields <c>guild_id</c>, <c>member</c> (the author's, without <c>user</c>) and
/// <c>mentions</c> whose users carry their partial <c>member</c>; <c>MESSAGE_UPDATE</c> is the complete message (observed, UR-017) with
/// <c>tts</c> always <see langword="false"/>. An ephemeral message (flag 64) goes to the bot without guild: no <c>guild_id</c>, no
/// <c>member</c>, shard 0, intent <c>DIRECT_MESSAGES</c> (the docs' warning; ADR 0007, amendment 07B, § 2; UR-044). A session without
/// <c>MESSAGE_CONTENT</c> receives the message without the fields that intent protects (<see cref="MessageContentAccess"/>).
/// </summary>
internal static class MessageDispatches
{
    /// <summary>The event of a created message.</summary>
    public const string MessageCreate = "MESSAGE_CREATE";

    /// <summary>The event of a changed message.</summary>
    public const string MessageUpdate = "MESSAGE_UPDATE";

    /// <summary>The event of a deleted message.</summary>
    public const string MessageDelete = "MESSAGE_DELETE";

    /// <summary>The event of messages deleted at once.</summary>
    public const string MessageDeleteBulk = "MESSAGE_DELETE_BULK";

    /// <summary>The <c>EPHEMERAL</c> message flag.</summary>
    internal const int EphemeralFlag = 1 << 6;

    /// <summary>Translates a created message.</summary>
    /// <param name="created">The fact.</param>
    /// <param name="botId">The bot's user ID, for the exceptions of <c>MESSAGE_CONTENT</c>.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch CreateOf(MessageCreated created, ulong botId) =>
        Of(MessageCreate, created.Message, created.Author, created.AuthorMember, created.Users, botId, isUpdate: false);

    /// <summary>Translates a changed message (edit, pin, unpin, crosspost…).</summary>
    /// <param name="edited">The fact.</param>
    /// <param name="botId">The bot's user ID, for the exceptions of <c>MESSAGE_CONTENT</c>.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(MessageEdited edited, ulong botId) =>
        Of(MessageUpdate, edited.Message, edited.Author, edited.AuthorMember, edited.Users, botId, isUpdate: true);

    /// <summary>Translates a deleted message; an ephemeral one has no guild.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch DeleteOf(MessageDeleted deleted)
    {
        var guildId = deleted.IsEphemeral ? null : deleted.GuildId;
        var payload = new MessageDeletePayload
        {
            Id = DispatchJson.Id(deleted.MessageId),
            ChannelId = DispatchJson.Id(deleted.ChannelId),
            GuildId = DispatchJson.OptionalId(guildId),
        };
        return new(MessageDelete, guildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.MessageDeletePayload));
    }

    /// <summary>Translates messages deleted at once.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch DeleteBulkOf(MessagesBulkDeleted deleted)
    {
        var payload = new MessageDeleteBulkPayload
        {
            Ids = [.. deleted.MessageIds.Select(DispatchJson.Id)],
            ChannelId = DispatchJson.Id(deleted.ChannelId),
            GuildId = DispatchJson.OptionalId(deleted.GuildId),
        };
        return new(
            MessageDeleteBulk,
            deleted.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.MessageDeleteBulkPayload)
        );
    }

    /// <summary>Tells whether a message is an ephemeral interaction message.</summary>
    /// <param name="message">The message.</param>
    /// <returns><see langword="true"/> for flag 64.</returns>
    internal static bool IsEphemeral(MessageSnapshot message) => (message.Flags & EphemeralFlag) != 0;

    private static GatewayDispatch Of(
        string eventName,
        MessageSnapshot message,
        UserSnapshot author,
        MemberSnapshot? authorMember,
        MessageUsers users,
        ulong botId,
        bool isUpdate
    )
    {
        var guildId = IsEphemeral(message) ? null : message.GuildId;
        var member = guildId is null ? null : authorMember;

        // Judged on the message, not on the dispatch: an ephemeral message has no guild_id here, and the bot reads it because it sent it.
        var withoutIntent = MessageContentAccess.WithoutIntent(message, botId);
        return ReferenceEquals(withoutIntent, message)
            ? new(eventName, guildId, WriteMessage(message, author, member, users, guildId, isUpdate))
            : GatewayDispatch.Shaped(eventName, guildId, shape =>
                WriteMessage(
                    (shape.Intents & GatewayIntents.MessageContent) != 0 ? message : withoutIntent,
                    author,
                    member,
                    users,
                    guildId,
                    isUpdate
                )
            );
    }

    /// <summary>Writes the <c>d</c> of <c>MESSAGE_CREATE</c> or <c>MESSAGE_UPDATE</c>.</summary>
    /// <param name="message">The message, as the session may read it.</param>
    /// <param name="author">Its author.</param>
    /// <param name="authorMember">The author's membership, or <see langword="null"/> (DM, ephemeral, not a member).</param>
    /// <param name="users">The other users the message names, and their memberships.</param>
    /// <param name="guildId">The <c>guild_id</c> to write, or <see langword="null"/> (DM, ephemeral).</param>
    /// <param name="isUpdate">Whether it is a <c>MESSAGE_UPDATE</c> (<c>tts</c> is then <see langword="false"/>).</param>
    /// <returns>The UTF-8 JSON.</returns>
    internal static byte[] WriteMessage(
        MessageSnapshot message,
        UserSnapshot author,
        MemberSnapshot? authorMember,
        MessageUsers users,
        ulong? guildId,
        bool isUpdate
    )
    {
        var byId = users.Users.ToDictionary(u => u.Id);
        byId[author.Id] = author;
        var response = MessageWire.ToResponse(message, id => byId.GetValueOrDefault(id));
        var members = guildId is null
            ? ImmutableDictionary<ulong, MemberSnapshot>.Empty
            : users.Members.ToImmutableDictionary(m => m.UserId);

        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            var json = JsonSerializer.SerializeToUtf8Bytes(response, FakeDiscordJsonContext.Default.MessageResponse);
            DispatchJson.CopyProperties(writer, json, "mentions", "tts");

            // The docs: "The value for tts will always be false in message updates".
            writer.WriteBoolean("tts", !isUpdate && message.Tts);

            writer.WriteStartArray("mentions");
            foreach (var userId in message.MentionUserIds)
            {
                var user = byId.GetValueOrDefault(userId)
                    ?? throw new InvalidOperationException($"The mentioned user {userId} is not attached to the message fact.");
                writer.WriteStartObject();
                DispatchJson.CopyProperties(
                    writer,
                    JsonSerializer.SerializeToUtf8Bytes(UserWire.ToUser(user), FakeDiscordJsonContext.Default.UserResponse)
                );
                if (members.TryGetValue(userId, out var mentioned))
                {
                    WritePartialMember(writer, mentioned);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            if (guildId is { } guild)
            {
                writer.WriteString("guild_id", DispatchJson.Id(guild));
                if (authorMember is not null)
                {
                    WritePartialMember(writer, authorMember);
                }
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Writes a <c>member</c> property: the partial member of the REST routes (<see cref="MemberWire.ToPartialMember"/>).</summary>
    private static void WritePartialMember(Utf8JsonWriter writer, MemberSnapshot member)
    {
        writer.WritePropertyName("member");
        JsonSerializer.Serialize(writer, MemberWire.ToPartialMember(member), FakeDiscordJsonContext.Default.PartialMemberResponse);
    }
}
