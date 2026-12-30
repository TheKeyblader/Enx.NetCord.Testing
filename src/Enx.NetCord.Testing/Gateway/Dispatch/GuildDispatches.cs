using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.StageInstances;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The guild dispatches (ADR 0009, § 5), under <c>GUILDS</c>. <c>GUILD_CREATE</c> has one shape, written from a <see cref="GuildProjection"/>,
/// for the initial guilds of a session and for a guild the bot joins: the guild object of <c>GET /guilds/{guild_id}</c> followed by the
/// documented extra fields (<c>gateway-events.mdx</c>, « Guild Create Extra Fields »), as observed on 2026-12-06 (UR-002). <c>GUILD_UPDATE</c>
/// is the same guild object, alone; <c>GUILD_DELETE</c> of a guild the bot left carries its <c>id</c> only (ADR 0004, amendment 04B, § 3).
/// </summary>
internal static class GuildDispatches
{
    /// <summary>The event name of a guild that becomes available or that the bot joins.</summary>
    public const string GuildCreate = "GUILD_CREATE";

    /// <summary>The event name of a changed guild.</summary>
    public const string GuildUpdate = "GUILD_UPDATE";

    /// <summary>The event name of a guild the bot left or was removed from.</summary>
    public const string GuildDelete = "GUILD_DELETE";

    /// <summary>
    /// The member count above which even a session with <c>GUILD_PRESENCES</c> receives only the bot and the members in voice
    /// (<c>gateway-events.mdx</c>: 75k).
    /// </summary>
    public const int MaxMembersWithPresences = 75_000;

    /// <summary>Creates the <c>GUILD_CREATE</c> of a complete guild, shaped for each session.</summary>
    /// <param name="guild">The complete guild.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch GuildCreateOf(GuildProjection guild) =>
        GatewayDispatch.Shaped(GuildCreate, guild.Guild.Id, shape => WriteGuildCreate(guild, shape));

    /// <summary>
    /// Translates a changed guild: the guild object of <c>GET /guilds/{guild_id}</c> (<c>gateway-events.mdx</c>, « Guild Update »), with the
    /// roles the state attached, without the approximate counts, followed by <c>guild_id</c>. The docs do not list <c>guild_id</c>, but Discord
    /// sends it (observed on 2026-12-27, UR-092) and NetCord reads the guild of the event from it (<c>GatewayClient</c>, <c>GetGuildId</c>).
    /// </summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch GuildUpdateOf(GuildUpdated updated)
    {
        // The member count is only read with the counts, which the guild object of a dispatch never has.
        var guild = JsonSerializer.SerializeToUtf8Bytes(
            GuildWire.ToGuild(new GuildDetails(updated.Guild, updated.Roles, MemberCount: 0), withCounts: false),
            FakeDiscordJsonContext.Default.GuildResponse
        );
        var buffer = new ArrayBufferWriter<byte>(guild.Length + 64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            DispatchJson.CopyProperties(writer, guild);
            writer.WriteString("guild_id", DispatchJson.Id(updated.Guild.Id));
            writer.WriteEndObject();
        }

        return new(GuildUpdate, updated.Guild.Id, buffer.WrittenSpan.ToArray());
    }

    /// <summary>
    /// Translates the bot leaving a guild, or being removed from it: an unavailable guild object with the <c>id</c> only, without
    /// <c>unavailable</c> (« Guild Delete »: the field is <c>true</c> only for an outage, which the fake does not simulate; hypothesis, UR-002).
    /// </summary>
    /// <param name="guildId">The guild.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch GuildDeleteOf(ulong guildId) =>
        new(
            GuildDelete,
            guildId,
            GatewayFrames.Serialize(new GuildDeletePayload { Id = DispatchJson.Id(guildId) }, GatewayJsonContext.Default.GuildDeletePayload)
        );

    /// <summary>
    /// Writes the <c>d</c> of a <c>GUILD_CREATE</c> for one session: the guild object, then <c>joined_at</c> (the bot's), <c>large</c>
    /// (more members than the session's <c>large_threshold</c>), <c>unavailable: false</c>, <c>member_count</c> (every member),
    /// <c>voice_states</c> (whatever the intents: hypothesis, UR-144), <c>members</c> (<see cref="MembersFor"/>), <c>channels</c>, <c>threads</c>
    /// (the active ones the bot sees, already chosen by the projection), <c>presences</c>
    /// (those of the listed members who are not offline, even in a small guild: hypothesis, UR-150), <c>stage_instances</c> (every open stage),
    /// <c>guild_scheduled_events</c> (the scheduled and active ones the bot sees, already chosen by the projection), and an empty
    /// <c>soundboard_sounds</c> (not modeled).
    /// Called for the initial <c>GUILD_CREATE</c> of a session (<see cref="FakeGatewayServer"/>), for a guild created with the bot
    /// or the bot joining a guild (<see cref="GuildCreateOf"/>), and outside any session by <see cref="Interactions.InteractionGuildCache"/>, which writes it for
    /// NetCord's default intents and reads it back through NetCord's cache to build <c>Interaction.Guild</c> on the direct path: the
    /// one shape of a complete guild (ADR 0009, § 5).
    /// </summary>
    /// <param name="guild">The complete guild.</param>
    /// <param name="shape">The session's parameters.</param>
    /// <returns>The UTF-8 JSON.</returns>
    public static byte[] WriteGuildCreate(GuildProjection guild, GatewaySessionShape shape)
    {
        var guildObject = JsonSerializer.SerializeToUtf8Bytes(
            GuildWire.ToGuild(guild.Details, withCounts: false),
            FakeDiscordJsonContext.Default.GuildResponse
        );

        var buffer = new ArrayBufferWriter<byte>(guildObject.Length * 2);
        using (var document = JsonDocument.Parse(guildObject))
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                property.WriteTo(writer);
            }

            writer.WriteString("joined_at", guild.BotMember.Member.JoinedAt.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteBoolean("large", guild.MemberCount > shape.LargeThreshold);
            writer.WriteBoolean("unavailable", false);
            writer.WriteNumber("member_count", guild.MemberCount);

            writer.WriteStartArray("voice_states");
            foreach (var voiceState in guild.VoiceStates)
            {
                JsonSerializer.Serialize(writer, VoiceDispatches.PartialOf(voiceState), GatewayJsonContext.Default.VoiceStatePayload);
            }

            writer.WriteEndArray();

            writer.WritePropertyName("members");
            writer.WriteStartArray();
            var listed = new HashSet<ulong>();
            foreach (var member in MembersFor(guild, shape))
            {
                listed.Add(member.Member.UserId);
                JsonSerializer.Serialize(writer, MemberWire.ToMember(member), FakeDiscordJsonContext.Default.GuildMemberResponse);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("channels");
            foreach (var channel in guild.Channels)
            {
                WriteChannel(writer, channel);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("threads");
            foreach (var thread in guild.Threads)
            {
                ThreadDispatches.WriteInGuildCreate(writer, thread);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("presences");
            foreach (var presence in guild.Presences.Where(presence => listed.Contains(presence.UserId)))
            {
                JsonSerializer.Serialize(writer, PresenceDispatches.PartialOf(presence), GatewayJsonContext.Default.PresencePayload);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("stage_instances");
            foreach (var stage in guild.StageInstances)
            {
                JsonSerializer.Serialize(
                    writer,
                    StageInstanceWire.ToStageInstance(stage),
                    FakeDiscordJsonContext.Default.StageInstanceResponse
                );
            }

            writer.WriteEndArray();

            writer.WriteStartArray("guild_scheduled_events");
            foreach (var scheduledEvent in guild.ScheduledEvents)
            {
                JsonSerializer.Serialize(
                    writer,
                    ScheduledEventDispatches.ObjectOf(scheduledEvent),
                    FakeDiscordJsonContext.Default.ScheduledEventResponse
                );
            }

            writer.WriteEndArray();

            writer.WriteStartArray("soundboard_sounds");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// The members a session receives in <c>GUILD_CREATE</c> (<c>gateway-events.mdx</c>, « Guild Create » and « Request Guild Members »).
    /// Without <c>GUILD_PRESENCES</c>, or above 75k members: the bot (observed, UR-002) and the members in voice. With it: every member up to
    /// <c>large_threshold</c>; above it, the members who are online, have a role or a nickname or are in voice, and the bot.
    /// </summary>
    /// <param name="guild">The complete guild.</param>
    /// <param name="shape">The session's parameters.</param>
    /// <returns>The members, in membership order.</returns>
    internal static IEnumerable<MemberDetails> MembersFor(GuildProjection guild, GatewaySessionShape shape)
    {
        var always = guild.VoiceStates.Select(voiceState => voiceState.UserId).Append(guild.BotMember.Member.UserId).ToHashSet();
        if ((shape.Intents & GatewayIntents.GuildPresences) == 0 || guild.MemberCount > MaxMembersWithPresences)
        {
            return guild.Members.Where(m => always.Contains(m.Member.UserId));
        }

        if (guild.MemberCount <= shape.LargeThreshold)
        {
            return guild.Members;
        }

        always.UnionWith(guild.Presences.Select(presence => presence.UserId));
        return guild.Members.Where(m => always.Contains(m.Member.UserId) || m.Member.Nick is not null || !m.Member.RoleIds.IsEmpty);
    }

    // The channel object of the REST routes, except that a channel whose pins are all gone has a null last_pin_timestamp here, and here only: it
    // is absent from a channel that was never pinned, from CHANNEL_UPDATE and from GET /channels/{channel_id} (observed on 2026-12-27 on a text
    // channel, UR-142; the other types of channel and the GUILD_CREATE of a guild the bot joins by extrapolation).
    private static void WriteChannel(Utf8JsonWriter writer, ChannelSnapshot channel)
    {
        var union = GuildWire.ToChannelUnion(channel);
        if (channel is not { WasEverPinned: true, LastPinTimestamp: null })
        {
            JsonSerializer.Serialize(writer, union, FakeDiscordJsonContext.Default.GuildChannelUnion);
            return;
        }

        writer.WriteStartObject();
        DispatchJson.CopyProperties(writer, JsonSerializer.SerializeToUtf8Bytes(union, FakeDiscordJsonContext.Default.GuildChannelUnion));
        writer.WriteNull("last_pin_timestamp");
        writer.WriteEndObject();
    }
}
