using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.StageInstances;

/// <summary>Projects detached stage instances into the Discord responses.</summary>
internal static class StageInstanceWire
{
    public static StageInstanceResponse ToStageInstance(StageInstanceSnapshot snapshot) =>
        new()
        {
            Id = UserWire.Id(snapshot.Id),
            GuildId = UserWire.Id(snapshot.GuildId),
            ChannelId = UserWire.Id(snapshot.ChannelId),
            Topic = snapshot.Topic,
            PrivacyLevel = (int)snapshot.PrivacyLevel,
            DiscoverableDisabled = false,
            GuildScheduledEventId = snapshot.ScheduledEventId is { } eventId ? UserWire.Id(eventId) : null,
        };
}
