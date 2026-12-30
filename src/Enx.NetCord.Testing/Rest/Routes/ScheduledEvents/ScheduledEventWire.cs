using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.ScheduledEvents;

/// <summary>Projects detached scheduled events into the Discord responses.</summary>
internal static class ScheduledEventWire
{
    // guild-scheduled-event.mdx: GUILD_ONLY is the only privacy level, and INTERESTED the only answer an interested user has.
    private const int GuildOnlyPrivacyLevel = 2;
    private const int InterestedResponse = 1;

    public static ScheduledEventResponse ToEvent(ScheduledEventSnapshot snapshot, bool withUserCount) =>
        new()
        {
            Id = UserWire.Id(snapshot.Id),
            GuildId = UserWire.Id(snapshot.GuildId),
            ChannelId = snapshot.ChannelId is { } channelId ? UserWire.Id(channelId) : null,
            CreatorId = UserWire.Id(snapshot.Creator.Id),
            Creator = UserWire.ToUser(snapshot.Creator),
            Name = snapshot.Name,
            Description = snapshot.Description,
            ScheduledStartTime = snapshot.StartsAt.ToString("O", CultureInfo.InvariantCulture),
            ScheduledEndTime = snapshot.EndsAt?.ToString("O", CultureInfo.InvariantCulture),
            PrivacyLevel = GuildOnlyPrivacyLevel,
            Status = (int)snapshot.Status,
            EntityType = (int)snapshot.EntityType,
            EntityId = snapshot.EntityId is { } entityId ? UserWire.Id(entityId) : null,
            EntityMetadata = snapshot.Location is { } location ? new ScheduledEventMetadataResponse { Location = location } : null,
            Image = snapshot.ImageHash,
            Exceptions = [],
            UserCount = withUserCount ? snapshot.UserCount : null,
        };

    public static ScheduledEventUserResponse ToUser(ulong eventId, ScheduledEventSubscriber subscriber, bool withMember) =>
        new()
        {
            EventId = UserWire.Id(eventId),
            UserId = UserWire.Id(subscriber.User.Id),
            User = UserWire.ToUser(subscriber.User),
            Member = withMember && subscriber.Member is { } member ? MemberWire.ToMember(new MemberDetails(member, subscriber.User)) : null,
            Response = InterestedResponse,
        };
}
