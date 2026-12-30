using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.ScheduledEvents.ScheduledEventTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.ScheduledEvents;

/// <summary>
/// The list, the read and the subscribers of the scheduled events (ADR 0022). What the bot does not see, what stays readable and the order of
/// the subscribers are hypotheses, to confirm with UR-239.
/// </summary>
public sealed class ReadScheduledEventTests
{
    private const string List = "GET /guilds/{guild_id}/scheduled-events";
    private const string Get = "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}";
    private const string Users = "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users";

    private static ulong External(ScheduledEventTestContext f, string name = "Meetup") =>
        f.Guild.ScheduledEvent(name, f.Alice, "Paris", Start.AddHours(1), Start.AddHours(2));

    [Fact]
    [Parity(List)]
    [Parity(Get)]
    public async Task GetGuildScheduledEventsAsync_ScheduledAndActiveById_LeaveFinishedEventsOut()
    {
        await using var f = ScheduledEventTestContext.Create();
        var scheduled = External(f, "a");
        var active = f.Voice.ScheduledEvent("b", f.Alice, Start.AddHours(1));
        var completed = External(f, "c");
        var canceled = External(f, "d");
        f.Guild.StartScheduledEvent(active);
        f.Guild.StartScheduledEvent(completed);
        f.Guild.EndScheduledEvent(completed);
        f.Guild.CancelScheduledEvent(canceled);

        var listed = await f.ListAsync();

        // SE16: only scheduled and active events are listed; SE2: a finished one is still read by its ID.
        Assert.Equal([scheduled, active], listed.Select(item => item.Id));
        Assert.Equal(GuildScheduledEventStatus.Completed, (await f.GetAsync(completed)).Status);
        Assert.Equal(GuildScheduledEventStatus.Canceled, (await f.GetAsync(canceled)).Status);
    }

    [Theory]
    [Parity(List)]
    [Parity(Get)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetGuildScheduledEventAsync_UserCount_IsWrittenOnlyWhenAsked(bool asked)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = External(f);
        f.Guild.SubscribeToScheduledEvent(id, f.Alice);
        f.Guild.SubscribeToScheduledEvent(id, f.Bob);

        var read = await f.Rest.GetGuildScheduledEventAsync(f.Guild.Id, id, asked, cancellationToken: Ct);
        var readHas = f.LastResponse.TryGetProperty("user_count", out _);
        var listed = Assert.Single(await f.ListAsync(asked));

        Assert.Equal(asked ? 2 : null, read.UserCount);
        Assert.Equal(asked ? 2 : null, listed.UserCount);
        Assert.Equal(asked, readHas);
        Assert.Equal(asked, f.LastResponse[0].TryGetProperty("user_count", out _));
    }

    [Fact]
    [Parity(Get)]
    [Parity(Users)]
    [Parity("10070")]
    public async Task ScheduledEventReads_UnknownOrOfAnotherGuild_Return10070()
    {
        await using var f = ScheduledEventTestContext.Create();
        var other = f.Discord.Seed.Guild("Elsewhere");
        var carol = other.Member("carol");
        var elsewhere = other.ScheduledEvent("x", carol, "here", Start.AddHours(1), Start.AddHours(2));

        foreach (var id in (ulong[])[424242, elsewhere])
        {
            await RefusedAsync(HttpStatusCode.NotFound, 10070, () => f.GetAsync(id));
            await RefusedAsync(HttpStatusCode.NotFound, 10070, async () =>
                await f.Rest.GetGuildScheduledEventUsersAsync(f.Guild.Id, id).ToListAsync(Ct)
            );
        }
    }

    [Fact]
    [Parity(List)]
    [Parity(Get)]
    [Parity(Users)]
    [Parity("50001")]
    public async Task ScheduledEventReads_ChannelTheBotDoesNotSee_AreHidden()
    {
        await using var f = ScheduledEventTestContext.Create(Permissions.ViewChannel | Permissions.Connect);
        var hidden = f.Voice.ScheduledEvent("hidden", f.Alice, Start.AddHours(1));
        var external = External(f);
        f.Voice.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);

        // SE4: left out of the list, 403 by its ID rather than unknown.
        Assert.Equal([external], (await f.ListAsync()).Select(item => item.Id));
        await RefusedAsync(HttpStatusCode.Forbidden, 50001, () => f.GetAsync(hidden));
        await RefusedAsync(HttpStatusCode.Forbidden, 50001, async () =>
            await f.Rest.GetGuildScheduledEventUsersAsync(f.Guild.Id, hidden).ToListAsync(Ct)
        );
    }

    [Fact]
    [Parity(Users)]
    public async Task GetGuildScheduledEventUsersAsync_Subscribers_ByAscendingUserIdAcrossPages()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = External(f);
        ulong[] members = [f.Alice, f.Bob, f.Guild.Member("carol")];
        foreach (var member in members.Reverse())
        {
            f.Guild.SubscribeToScheduledEvent(id, member);
        }

        var users = await f.Rest.GetGuildScheduledEventUsersAsync(f.Guild.Id, id, new() { BatchSize = 2 }).ToListAsync(Ct);
        var before = await f
            .Rest.GetGuildScheduledEventUsersAsync(f.Guild.Id, id, new() { Direction = PaginationDirection.Before, From = members[2] })
            .ToListAsync(Ct);

        Assert.Equal(members, users.Select(user => user.User.Id));
        Assert.All(users, user => Assert.Equal(id, user.ScheduledEventId));
        // NetCord reverses the pages of `before`, which the fake serves ascending.
        Assert.Equal([members[1], members[0]], before.Select(user => user.User.Id));
        var page = f.LastResponse[0];
        Assert.Equal(1, page.GetProperty("response").GetInt32());
        Assert.False(page.TryGetProperty("member", out _));
    }

    [Fact]
    [Parity(Users)]
    public async Task GetGuildScheduledEventUsersAsync_BeforeAndAfter_BeforeWins()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = External(f);
        ulong[] members = [f.Alice, f.Bob, f.Guild.Member("carol")];
        foreach (var member in members)
        {
            f.Guild.SubscribeToScheduledEvent(id, member);
        }

        var (status, body) = await f.SendRawAsync(
            HttpMethod.Get,
            string.Empty,
            $"/{id}/users?limit=1&before={members[2]}&after={members[2]}"
        );

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(members[1].ToString(), Assert.Single(body.EnumerateArray()).GetProperty("user_id").GetString());
    }

    [Fact]
    [Parity(Users)]
    public async Task GetGuildScheduledEventUsersAsync_WithMember_GivesTheMembershipOfThoseStillThere()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = External(f);
        f.Guild.SubscribeToScheduledEvent(id, f.Alice);
        f.Guild.SubscribeToScheduledEvent(id, f.Bob);
        f.Guild.RemoveMember(f.Bob);

        var users = await f.Rest.GetGuildScheduledEventUsersAsync(f.Guild.Id, id, new() { WithGuildUsers = true }).ToListAsync(Ct);

        // SE13: the subscription survives the departure, without a member object.
        Assert.Equal([f.Alice, f.Bob], users.Select(user => user.User.Id));
        var page = f.LastResponse;
        Assert.True(page[0].TryGetProperty("member", out _));
        Assert.False(page[1].TryGetProperty("member", out _));
    }

    [Theory]
    [Parity(Get)]
    [Parity(List)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetGuildScheduledEventAsync_CreatorGoneFromTheGuild_KeepsTheEventAndItsCreator(bool banned)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = External(f);
        if (banned)
        {
            await f.Rest.BanGuildUserAsync(f.Guild.Id, f.Alice, cancellationToken: Ct);
        }
        else
        {
            f.Guild.RemoveMember(f.Alice);
        }

        var read = await f.GetAsync(id);
        var listed = Assert.Single(await f.ListAsync());

        // Hypothesis: the departure of its creator changes nothing of an event.
        Assert.Equal((f.Alice, f.Alice), (read.CreatorId!.Value, read.Creator!.Id));
        Assert.Equal((id, GuildScheduledEventStatus.Scheduled), (listed.Id, listed.Status));
    }

    [Fact]
    [Parity(Users)]
    public async Task GetGuildScheduledEventUsersAsync_BannedSubscriber_IsStillListedWithoutMember()
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = External(f);
        f.Guild.SubscribeToScheduledEvent(id, f.Bob);
        await f.Rest.BanGuildUserAsync(f.Guild.Id, f.Bob, cancellationToken: Ct);

        var users = await f.Rest.GetGuildScheduledEventUsersAsync(f.Guild.Id, id, new() { WithGuildUsers = true }).ToListAsync(Ct);

        // SE13: a ban removes the member, not the subscription.
        Assert.Equal(f.Bob, Assert.Single(users).User.Id);
        Assert.False(f.LastResponse[0].TryGetProperty("member", out _));
    }

    [Fact]
    [Parity(List)]
    [Parity(Get)]
    [Parity(Users)]
    [Parity("POST /guilds/{guild_id}/scheduled-events")]
    [Parity("PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}")]
    [Parity("DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}")]
    [Parity("50001")]
    public async Task EveryRoute_GuildWithoutTheBot_Returns50001AfterTheBodyIsJudged()
    {
        await using var f = ScheduledEventTestContext.Create();
        var elsewhere = f.Discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        var id = elsewhere.ScheduledEvent("x", carol, "here", Start.AddHours(1), Start.AddHours(2));
        var guildId = elsewhere.Id;
        Func<Task>[] calls =
        [
            () => f.Rest.GetGuildScheduledEventsAsync(guildId, cancellationToken: Ct),
            () => f.Rest.CreateGuildScheduledEventAsync(guildId, ScheduledEventTestContext.External(), cancellationToken: Ct),
            () => f.Rest.GetGuildScheduledEventAsync(guildId, id, cancellationToken: Ct),
            () => f.Rest.ModifyGuildScheduledEventAsync(guildId, id, options => options.Name = "y", cancellationToken: Ct),
            () => f.Rest.DeleteGuildScheduledEventAsync(guildId, id, cancellationToken: Ct),
            async () => await f.Rest.GetGuildScheduledEventUsersAsync(guildId, id).ToListAsync(Ct),
        ];

        foreach (var call in calls)
        {
            await RefusedAsync(HttpStatusCode.Forbidden, 50001, call);
        }

        // ADR 0005, amendment 05I: under a sub-resource of a guild, an invalid body is refused before the access.
        await RefusedAsync(HttpStatusCode.BadRequest, 50035, () =>
            f.Rest.ModifyGuildScheduledEventAsync(guildId, id, options => options.Name = "", cancellationToken: Ct)
        );
    }

    [Theory]
    [Parity(Users)]
    [Parity(List)]
    [Parity(Get)]
    [Parity("50035")]
    [InlineData("/{0}/users?limit=0", "limit NUMBER_TYPE_MIN")]
    [InlineData("/{0}/users?limit=101", "limit NUMBER_TYPE_MAX")]
    // A conversion error leaves the other errors out (UR-074).
    [InlineData("/{0}/users?limit=0&before=x&with_member=maybe", "before NUMBER_TYPE_COERCE|with_member BOOLEAN_TYPE_CONVERT")]
    [InlineData("/{0}/users?limit=101&after=x", "after NUMBER_TYPE_COERCE")]
    [InlineData("?with_user_count=maybe", "with_user_count BOOLEAN_TYPE_CONVERT")]
    [InlineData("/{0}?with_user_count=maybe", "with_user_count BOOLEAN_TYPE_CONVERT")]
    public async Task ScheduledEventReads_InvalidQuery_Returns50035(string suffix, string expected)
    {
        await using var f = ScheduledEventTestContext.Create();
        var id = External(f);

        var (status, body) = await f.SendRawAsync(HttpMethod.Get, string.Empty, suffix.Replace("{0}", id.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected.Split('|'), FieldErrors(body));
    }
}
