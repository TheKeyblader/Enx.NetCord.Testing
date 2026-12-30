using Enx.NetCord.Testing.State;
using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.ScheduledEvents.ScheduledEventTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.ScheduledEvents;

/// <summary>
/// Nothing starts an external event on a timer, yet nothing may show it scheduled once its start has passed, nor active once its end has
/// (ADR 0022, § 2): one test per row of the table "where the pass runs" (<c>docs/technical/state.md</c>). The events of a start and of an
/// end are hypotheses, to confirm with UR-239.
/// </summary>
public sealed class ScheduledEventDeadlineTests
{
    private const string List = "GET /guilds/{guild_id}/scheduled-events";
    private const string Get = "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";

    private static ulong SeedExternal(ScheduledEventTestContext f) =>
        f.Guild.ScheduledEvent("Meetup", f.Alice, "Paris", Start.AddHours(1), Start.AddHours(2));

    [Fact]
    [Parity(Get)]
    [Parity(List)]
    public async Task Reads_ExternalEvent_ShowsItActiveThenCompleted()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);

        f.Clock.Advance(TimeSpan.FromHours(1));
        var active = await f.GetAsync(id);
        var listedActive = Assert.Single(await f.ListAsync());
        f.Clock.Advance(TimeSpan.FromHours(1));
        var completed = await f.GetAsync(id);

        Assert.Equal(GuildScheduledEventStatus.Active, active.Status);
        Assert.Equal(GuildScheduledEventStatus.Active, listedActive.Status);
        Assert.Equal(GuildScheduledEventStatus.Completed, completed.Status);
        Assert.Empty(await f.ListAsync());
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/scheduled-events")]
    [Parity("PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}")]
    [Parity("DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}")]
    [Parity("GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users")]
    [InlineData("create")]
    [InlineData("modify")]
    [InlineData("delete")]
    [InlineData("users")]
    [InlineData("subscribe")]
    [InlineData("channel")]
    [InlineData("leave")]
    public async Task EveryOperationOfAGuild_StartsTheDueEventFirst(string operation)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);
        using var subscription = f.Discord.State.SubscribeGateway();
        f.Clock.Advance(TimeSpan.FromMinutes(90));

        switch (operation)
        {
            case "create":
                var next = External();
                next.ScheduledStartTime = Start.AddHours(3);
                next.ScheduledEndTime = Start.AddHours(4);
                await f.CreateAsync(next);
                break;
            case "modify":
                await f.ModifyAsync(id, options => options.Name = "x");
                break;
            case "delete":
                await f.DeleteAsync(id);
                break;
            case "users":
                await f.Rest.GetGuildScheduledEventUsersAsync(f.Guild.Id, id).ToListAsync(Ct);
                break;
            case "subscribe":
                f.Guild.SubscribeToScheduledEvent(id, f.Alice);
                break;
            case "leave":
                await f.Rest.LeaveGuildAsync(f.Guild.Id, cancellationToken: Ct);
                break;
            default:
                await f.Rest.GetChannelAsync(f.General.Id, cancellationToken: Ct);
                break;
        }

        // The pass publishes before anything of the operation.
        Assert.True(subscription.Reader.TryRead(out var first));
        var update = Assert.IsType<ScheduledEventUpdated>(first);
        Assert.Equal((id, GuildScheduledEventStatus.Active), (update.Event.Id, update.Event.Status));
    }

    [Fact]
    [Parity(Get)]
    public async Task Reads_StartAndEndBothPast_PublishBothUpdatesByDueInstant()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);
        using var subscription = f.Discord.State.SubscribeGateway();
        f.Clock.Advance(TimeSpan.FromDays(1));

        var read = await f.GetAsync(id);

        Assert.Equal(GuildScheduledEventStatus.Completed, read.Status);
        var statuses = new List<GuildScheduledEventStatus>();
        while (subscription.Reader.TryRead(out var change))
        {
            statuses.Add(Assert.IsType<ScheduledEventUpdated>(change).Event.Status);
        }

        Assert.Equal([GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Completed], statuses);
    }

    [Theory]
    [Parity(Get)]
    [InlineData(GuildScheduledEventEntityType.Voice)]
    [InlineData(GuildScheduledEventEntityType.StageInstance)]
    public async Task Reads_EventOfAChannel_NeverStartsByItself(GuildScheduledEventEntityType type)
    {
        await using var f = ScheduledEventTestContext.Create();
        var channel = type == GuildScheduledEventEntityType.Voice ? f.Voice : f.Stage;
        var id = channel.ScheduledEvent("Talk", f.Alice, Start.AddHours(1), Start.AddHours(2));
        f.Clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal(GuildScheduledEventStatus.Scheduled, (await f.GetAsync(id)).Status);
    }

    [Fact]
    [Parity(Get)]
    public async Task Seed_EventStartingInThePast_IsStartedByTheNextOperationWithAFrozenClock()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = f.Guild.ScheduledEvent("Meetup", f.Alice, "Paris", Start.AddHours(-1), Start.AddHours(1));

        // The event is active by then.
        Assert.Throws<InvalidOperationException>(() => f.Guild.StartScheduledEvent(id));
        Assert.Equal(GuildScheduledEventStatus.Active, (await f.GetAsync(id)).Status);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}")]
    public async Task ModifyAsync_MovingTheDatesOfAnExternalEvent_MovesItsDueInstants()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);

        await f.ModifyAsync(id, options =>
        {
            options.ScheduledStartTime = Start.AddHours(5);
            options.ScheduledEndTime = Start.AddHours(6);
        });
        f.Clock.Advance(TimeSpan.FromHours(3));
        var before = await f.GetAsync(id);
        f.Clock.Advance(TimeSpan.FromHours(2));
        var after = await f.GetAsync(id);

        Assert.Equal((GuildScheduledEventStatus.Scheduled, GuildScheduledEventStatus.Active), (before.Status, after.Status));
    }

    [Fact]
    [Parity(Get)]
    public async Task Projection_DueEvent_IsStartedWithoutAnEventAndListedInTheGuild()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = SeedExternal(f);
        f.Clock.Advance(TimeSpan.FromHours(1));

        var projection = f.Discord.State.TakeProjection();

        var guild = Assert.Single(projection.BotGuilds);
        var listed = Assert.Single(guild.ScheduledEvents);
        Assert.Equal((id, GuildScheduledEventStatus.Active), (listed.Id, listed.Status));
    }
}
