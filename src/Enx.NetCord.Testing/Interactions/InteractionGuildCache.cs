using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Gateway.Dispatch;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.JsonModels;
using NetCord.JsonModels;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Interactions;

/// <summary>
/// The guild object NetCord passes to <c>Interaction.Guild</c> on the direct path, transport <see cref="InteractionTransport.Gateway"/> (M2-10).
/// NetCord's Gateway overload of <c>Interaction.CreateFromJson</c> reads it from the client's cache, which <c>GUILD_CREATE</c> filled; the fake
/// builds the same object from the same bytes: the <see cref="GuildProjection"/> of the state, written by
/// <see cref="GuildDispatches.WriteGuildCreate"/> for a default session, read back by NetCord as a <see cref="JsonGuild"/> and turned into a
/// <see cref="Guild"/> by NetCord's own immutable cache. No second projection of a guild (ADR 0009, § 5).
/// </summary>
internal static class InteractionGuildCache
{
    /// <summary>
    /// The session the guild is shaped for: NetCord's default intents (<c>GatewayIntents.AllNonPrivileged</c>, without
    /// <c>GUILD_PRESENCES</c>) and the default <c>large_threshold</c>; its <c>members</c> are therefore the bot and the members in voice, as
    /// for a real bot that keeps NetCord's defaults. The direct path knows no session: a <see cref="RestClient"/> is all it is given.
    /// </summary>
    internal static GatewaySessionShape DefaultSession { get; } =
        GatewaySessionShape.Of(GatewayIntents.AllNonPrivileged, FakeGatewayServer.DefaultLargeThreshold);

    /// <summary>Gets NetCord's metadata for the guild object of <c>GUILD_CREATE</c> (ADR 0006: the NetCord model the API requires).</summary>
    private static JsonTypeInfo<JsonGuild> JsonGuildInfo { get; } =
        (JsonTypeInfo<JsonGuild>)Discord.SerializerOptions.GetTypeInfo(typeof(JsonGuild));

    /// <summary>Builds the cached guild of a complete guild, as a Gateway client would hold it after its <c>GUILD_CREATE</c>.</summary>
    /// <param name="guild">The complete guild, taken under the state lock.</param>
    /// <param name="client">The client the guild's entities keep: their methods act on the fake.</param>
    /// <returns>The guild.</returns>
    internal static Guild Create(GuildProjection guild, RestClient client)
    {
        var bytes = GuildDispatches.WriteGuildCreate(guild, DefaultSession);
        var json = JsonSerializer.Deserialize(bytes, JsonGuildInfo)
            ?? throw new InvalidOperationException("NetCord read no guild from the fake's GUILD_CREATE.");

        // NetCord's cache, built from JSON as NetCord builds it: the guild's dictionaries are those of a real Gateway client.
        var cache = ImmutableGatewayClientCacheProvider
            .FromJson(new JsonGatewayClientCache { Guilds = [json] })
            .Create(guild.BotMember.Member.UserId, client);
        return cache.Guilds[guild.Guild.Id];
    }
}
