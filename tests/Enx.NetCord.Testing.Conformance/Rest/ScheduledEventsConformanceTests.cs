using Enx.NetCord.Testing.Conformance.Contract;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Guild scheduled events driven through the real NetCord <see cref="RestClient"/>
/// (<c>developers/resources/guild-scheduled-event.mdx</c>), with every response checked against the OpenAPI contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ScheduledEventsConformanceTests
{
    private const string List = "GET /guilds/{guild_id}/scheduled-events";
    private const string Create = "POST /guilds/{guild_id}/scheduled-events";
    private const string Get = "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Modify = "PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Users = "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users";

    private static readonly DateTimeOffset Start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(List)]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [InlineData(GuildScheduledEventEntityType.External)]
    [InlineData(GuildScheduledEventEntityType.Voice)]
    [InlineData(GuildScheduledEventEntityType.StageInstance)]
    public async Task ScheduledEvent_Lifecycle_ConformsToTheContract(GuildScheduledEventEntityType type)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge");
        var stage = guild.StageChannel("stage");
        using var rest = discord.CreateRestClient();
        var properties = new GuildScheduledEventProperties("Meetup", GuildScheduledEventPrivacyLevel.GuildOnly, Start.AddHours(1), type)
        {
            Description = "Bring snacks.",
        };
        if (type == GuildScheduledEventEntityType.External)
        {
            properties.Metadata = new GuildScheduledEventMetadataProperties("Paris");
            properties.ScheduledEndTime = Start.AddHours(2);
        }
        else
        {
            properties.ChannelId = type == GuildScheduledEventEntityType.Voice ? voice.Id : stage.Id;
        }

        var created = await rest.CreateGuildScheduledEventAsync(guild.Id, properties, cancellationToken: Ct);
        var listed = await rest.GetGuildScheduledEventsAsync(guild.Id, true, cancellationToken: Ct);
        var read = await rest.GetGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);
        var active = await rest.ModifyGuildScheduledEventAsync(
            guild.Id,
            created.Id,
            options => options.Status = GuildScheduledEventStatus.Active,
            cancellationToken: Ct
        );
        await rest.DeleteGuildScheduledEventAsync(guild.Id, created.Id, cancellationToken: Ct);

        Assert.Equal(created.Id, Assert.Single(listed).Id);
        Assert.Equal((created.Id, type), (read.Id, read.EntityType));
        Assert.Equal(GuildScheduledEventStatus.Active, active.Status);
        ContractAssert.Conforms(discord, List, Create, Get, Modify, Delete);
    }

    [Theory]
    [Parity(Users)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScheduledEventUsers_WithAndWithoutMember_ConformToTheContract(bool withMember)
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var id = guild.ScheduledEvent("Meetup", alice, "Paris", Start.AddHours(1), Start.AddHours(2));
        guild.SubscribeToScheduledEvent(id, alice);
        guild.SubscribeToScheduledEvent(id, bob);
        guild.RemoveMember(bob);
        using var rest = discord.CreateRestClient();

        var users = await rest.GetGuildScheduledEventUsersAsync(guild.Id, id, new() { WithGuildUsers = withMember }).ToListAsync(Ct);

        Assert.Equal([alice, bob], users.Select(user => user.User.Id));
        Assert.Equal(withMember, users[0].User is GuildUser);
        ContractAssert.Conforms(discord, Users);
    }
}
