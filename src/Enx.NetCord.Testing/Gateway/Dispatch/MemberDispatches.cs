using System.Buffers;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The guild member dispatches (<c>gateway-events.mdx</c>, « Guild Member Add / Update / Remove »), under the privileged <c>GUILD_MEMBERS</c>
/// intent, except the bot's own <c>GUILD_MEMBER_UPDATE</c>, sent regardless (<c>gateway.mdx</c>, « Caveats »). <c>_ADD</c> and <c>_UPDATE</c>
/// carry the member object of the REST routes (<see cref="MemberWire"/>, with its <c>user</c>) and <c>guild_id</c>; <c>_REMOVE</c> carries
/// <c>guild_id</c> and <c>user</c>. The bot's own arrival produces no <c>GUILD_MEMBER_ADD</c> (<c>GUILD_CREATE</c> instead; hypothesis, UR-002).
/// </summary>
internal static class MemberDispatches
{
    /// <summary>The event of a user who joined a guild.</summary>
    public const string GuildMemberAdd = "GUILD_MEMBER_ADD";

    /// <summary>The event of a changed membership.</summary>
    public const string GuildMemberUpdate = "GUILD_MEMBER_UPDATE";

    /// <summary>The event of a user removed from a guild (leave, kick, ban).</summary>
    public const string GuildMemberRemove = "GUILD_MEMBER_REMOVE";

    /// <summary>The answer to a Request Guild Members (opcode 8).</summary>
    public const string GuildMembersChunk = "GUILD_MEMBERS_CHUNK";

    /// <summary>The most members a chunk carries (<c>gateway-events.mdx</c>, « Request Guild Members »).</summary>
    public const int MaxMembersPerChunk = 1_000;

    /// <summary>Translates a user other than the bot joining a guild.</summary>
    /// <param name="added">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch AddOf(MemberAdded added) =>
        new(GuildMemberAdd, added.Member.GuildId, WriteMember(added.Member, added.User));

    /// <summary>Translates a changed membership.</summary>
    /// <param name="updated">The fact.</param>
    /// <param name="concernsCurrentUser">Whether the member is the bot, whose update needs no intent.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(MemberUpdated updated, bool concernsCurrentUser) =>
        new(GuildMemberUpdate, updated.Member.GuildId, WriteMember(updated.Member, updated.User))
        {
            ConcernsCurrentUser = concernsCurrentUser,
        };

    /// <summary>Translates a removed member, the bot included (after its <c>GUILD_DELETE</c>, UR-025).</summary>
    /// <param name="removed">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch RemoveOf(MemberRemoved removed)
    {
        var payload = new GuildUserEventPayload { GuildId = DispatchJson.Id(removed.Member.GuildId), User = UserWire.ToUser(removed.User) };
        return new(
            GuildMemberRemove,
            removed.Member.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.GuildUserEventPayload)
        );
    }

    /// <summary>
    /// Writes the answer to a Request Guild Members (opcode 8), sent to the session that asked only: chunks of at most
    /// <see cref="MaxMembersPerChunk"/> members, and one empty chunk when nobody matches (hypothesis, UR-144).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="answer">The members with their presences, and the requested IDs that are not members.</param>
    /// <param name="withPresences">Whether the session gets <c>presences</c>: it asked for them and has <c>GUILD_PRESENCES</c>. Each chunk then
    /// carries those of its own members who are not offline (hypothesis, UR-150).</param>
    /// <returns>The <c>d</c> of each <c>GUILD_MEMBERS_CHUNK</c>, in order.</returns>
    public static IEnumerable<byte[]> ChunksOf(GuildMembersRequest request, MembersById answer, bool withPresences)
    {
        var presences = withPresences ? answer.Presences.ToDictionary(presence => presence.UserId) : null;
        MemberDetails[][] chunks = answer.Found.IsEmpty
            ?
            [
                [],
            ]
            : [.. answer.Found.Chunk(MaxMembersPerChunk)];
        for (var index = 0; index < chunks.Length; index++)
        {
            var payload = new GuildMembersChunkPayload
            {
                GuildId = DispatchJson.Id(request.GuildId),
                Members = [.. chunks[index].Select(MemberWire.ToMember)],
                ChunkIndex = index,
                ChunkCount = chunks.Length,

                // Only a request by ID has some, and its answer fits one chunk.
                NotFound = answer.NotFound.IsEmpty ? null : [.. answer.NotFound.Select(DispatchJson.Id)],
                Presences = presences is null
                    ? null
                    :
                    [
                        .. chunks[index]
                            .Where(member => presences.ContainsKey(member.User.Id))
                            .Select(member => PresenceDispatches.PartialOf(presences[member.User.Id])),
                    ],
                Nonce = request.Nonce,
            };
            yield return GatewayFrames.Serialize(payload, GatewayJsonContext.Default.GuildMembersChunkPayload);
        }
    }

    /// <summary>Writes <c>guild_id</c>, then the member object of the REST routes (with its <c>user</c>).</summary>
    private static byte[] WriteMember(MemberSnapshot member, UserSnapshot user)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(
            MemberWire.ToMember(new MemberDetails(member, user)),
            FakeDiscordJsonContext.Default.GuildMemberResponse
        );
        var buffer = new ArrayBufferWriter<byte>(json.Length + 64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("guild_id", DispatchJson.Id(member.GuildId));
            DispatchJson.CopyProperties(writer, json);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
