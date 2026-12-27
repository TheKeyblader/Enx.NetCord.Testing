using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The presences of the state (M3-07C, amendment 04O of ADR 0004): <c>SetPresence</c>, its fact, and the reads that carry them. A join or a
/// departure that publishes no presence is a hypothesis (UR-151). What a session receives is the Gateway's.
/// </summary>
public sealed class PresenceStateTests
{
    [Fact]
    public void SetPresence_UnknownUser_IsRefusedAndWritesNothing()
    {
        var state = NewState();
        Seed(state);
        using var subscription = state.SubscribeGateway();

        var result = state.SetPresence(StateCaller.Fixture, new SetPresenceInput(424242, Online()));

        Assert.False(result.TryGetValue(out _));
        Assert.Equal((StateFailureKind.UnknownUser, 424242UL), (result.Failure.Kind, result.Failure.ResourceId));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void SetPresence_MemberOfSeveralGuilds_PublishesOneFactPerGuildByAscendingGuildId()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var user = state.CreateUser(new CreateUserInput("alice"));

        // Created from the highest ID to the lowest: the order of the facts is the IDs', not the creation's.
        var guilds = new[] { IdAt(Start, 30), IdAt(Start, 20), IdAt(Start, 10) };
        foreach (var guildId in guilds)
        {
            state.CreateGuild(new CreateGuildInput("guild", guildId));
            state.AddMember(StateCaller.Fixture, new AddMemberInput(guildId, user.Id)).ValueOrThrow();
        }

        state.CreateGuild(new CreateGuildInput("elsewhere"));
        using var subscription = state.SubscribeGateway();

        Assert.True(state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, Online())).ValueOrThrow());

        var facts = Drain(subscription).Cast<PresenceUpdated>().ToList();
        Assert.Equal(guilds.Order(), facts.Select(fact => fact.GuildId));
        Assert.Equal(facts.Select(fact => fact.Number).Order(), facts.Select(fact => fact.Number));
        Assert.All(facts, fact => Assert.Equal((user.Id, PresenceStatus.Online), (fact.Presence.UserId, fact.Presence.Presence!.Status)));
    }

    [Fact]
    public void SetPresence_UserOfNoGuild_KeepsThePresenceWithoutAFactAndAJoinReadsIt()
    {
        var state = NewState();
        var (guild, _, _) = Seed(state);
        var bob = state.CreateUser(new CreateUserInput("bob"));
        using var subscription = state.SubscribeGateway();

        Assert.True(state.SetPresence(StateCaller.Fixture, new SetPresenceInput(bob.Id, Online())).ValueOrThrow());
        Assert.Empty(Drain(subscription));

        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, bob.Id)).ValueOrThrow();

        Assert.IsType<MemberAdded>(Assert.Single(Drain(subscription)));
        Assert.Equal(PresenceStatus.Online, Read(state, guild.Id, bob.Id)!.Status);
    }

    [Fact]
    public void SetPresence_LeaveThenJoinAgain_KeepsThePresenceAndPublishesNoPresenceFact()
    {
        var state = NewState();
        var (guild, _, user) = Seed(state);
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, Online())).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        state.RemoveGuildMember(StateCaller.Fixture, guild.Id, user.Id).ValueOrThrow();
        Assert.Null(Read(state, guild.Id, user.Id));
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, user.Id)).ValueOrThrow();

        Assert.DoesNotContain(Drain(subscription), change => change is PresenceUpdated);
        Assert.Equal(PresenceStatus.Online, Read(state, guild.Id, user.Id)!.Status);
    }

    [Fact]
    public void SetPresence_SamePresenceExceptTheCreationInstants_ChangesNothing()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var (guild, _, user) = Seed(state);
        var presence = Online([Activity("chess"), Activity("go")], PresencePlatform.Desktop, PresencePlatform.Web);
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, presence)).ValueOrThrow();
        using var subscription = state.SubscribeGateway();
        clock.Advance(TimeSpan.FromMinutes(1));

        var changed = state
            .SetPresence(
                StateCaller.Fixture,
                new SetPresenceInput(
                    user.Id,
                    Online(
                        [Activity("chess") with { CreatedAt = clock.GetUtcNow() }, Activity("go")],
                        PresencePlatform.Desktop,
                        PresencePlatform.Web
                    )
                )
            )
            .ValueOrThrow();

        Assert.False(changed);
        Assert.Empty(Drain(subscription));
        Assert.All(Read(state, guild.Id, user.Id)!.Activities, activity => Assert.Equal(Start, activity.CreatedAt));
    }

    public static TheoryData<string> Differences => ["status", "order", "name", "type", "state", "details", "url", "platforms"];

    [Theory]
    [MemberData(nameof(Differences))]
    public void SetPresence_AnyOtherDifference_ReplacesThePresence(string difference)
    {
        var state = NewState();
        var (_, _, user) = Seed(state);
        var chess = Activity("chess");
        var go = Activity("go");
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, Online([chess, go], PresencePlatform.Desktop))).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        var next = difference switch
        {
            "status" => Online([chess, go], PresencePlatform.Desktop) with { Status = PresenceStatus.Idle },
            "order" => Online([go, chess], PresencePlatform.Desktop),
            "name" => Online([chess, go with { Name = "shogi" }], PresencePlatform.Desktop),
            "type" => Online([chess, go with { Type = 3 }], PresencePlatform.Desktop),
            "state" => Online([chess, go with { State = "in a party" }], PresencePlatform.Desktop),
            "details" => Online([chess, go with { Details = "level 2" }], PresencePlatform.Desktop),
            "url" => Online([chess, go with { Url = "https://twitch.tv/alice" }], PresencePlatform.Desktop),
            _ => Online([chess, go], PresencePlatform.Mobile),
        };

        Assert.True(state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, next)).ValueOrThrow());
        Assert.IsType<PresenceUpdated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    public void SetPresence_ActivityKeptOrAdded_KeepsItsCreationInstantOrGetsTheMutationInstant()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var (guild, _, user) = Seed(state);
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, Online([Activity("chess")]))).ValueOrThrow();

        clock.Advance(TimeSpan.FromMinutes(1));
        state
            .SetPresence(
                StateCaller.Fixture,
                new SetPresenceInput(user.Id, Online([Activity("go"), Activity("chess")]) with { Status = PresenceStatus.DoNotDisturb })
            )
            .ValueOrThrow();

        Assert.Equal(
            [("go", Start.AddMinutes(1)), ("chess", Start)],
            Read(state, guild.Id, user.Id)!.Activities.Select(activity => (activity.Name, activity.CreatedAt))
        );
    }

    [Fact]
    public void SetPresence_OfflineThenOnlineAgain_RemovesTheRowAndReadsTheInstantAgain()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var (guild, _, user) = Seed(state);
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, Online([Activity("chess")]))).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        Assert.True(state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, null)).ValueOrThrow());
        Assert.Null(Assert.IsType<PresenceUpdated>(Assert.Single(Drain(subscription))).Presence.Presence);
        Assert.Null(Read(state, guild.Id, user.Id));
        Assert.False(state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, null)).ValueOrThrow());
        Assert.Empty(Drain(subscription));

        clock.Advance(TimeSpan.FromMinutes(1));
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(user.Id, Online([Activity("chess")]))).ValueOrThrow();

        Assert.Equal(Start.AddMinutes(1), Assert.Single(Read(state, guild.Id, user.Id)!.Activities).CreatedAt);
    }

    [Fact]
    public void FindAndRequestGuildMembers_ReturnThePresencesOfTheFoundMembersOnlyByAscendingUserId()
    {
        var (state, guild, alice, bob, carol) = SeedThree();

        var all = state.RequestGuildMembers(StateCaller.Bot, guild, string.Empty, 100).ValueOrThrow();
        var first = state.RequestGuildMembers(StateCaller.Bot, guild, "al", 100).ValueOrThrow();
        var byId = state.FindGuildMembers(StateCaller.Bot, guild, [carol, 424242, bob, alice]).ValueOrThrow();

        Assert.Equal([alice, carol], all.Presences.Select(presence => presence.UserId));
        Assert.Empty(all.NotFound);
        Assert.Equal([alice], first.Presences.Select(presence => presence.UserId));
        Assert.Equal([alice, bob, carol], byId.Found.Select(member => member.User.Id));
        Assert.Equal([alice, carol], byId.Presences.Select(presence => presence.UserId));
        Assert.Equal([424242UL], byId.NotFound);
        Assert.Empty(state.RequestGuildMembers(StateCaller.Bot, guild, "bob", 100).ValueOrThrow().Presences);
    }

    [Fact]
    public void RequestGuildMembers_AnyPrefixAndLimit_ReturnsTheMembersOfTheRestSearch()
    {
        var (state, guild, _, _, _) = SeedThree();

        var requested = state.RequestGuildMembers(StateCaller.Bot, guild, string.Empty, 2).ValueOrThrow();
        var searched = state.SearchGuildMembers(StateCaller.Bot, guild, string.Empty, 2).ValueOrThrow();

        Assert.Equal(searched.Select(member => member.User.Id), requested.Found.Select(member => member.User.Id));
    }

    [Fact]
    public void RequestGuildMembers_UnknownGuild_IsRefused()
    {
        var (state, _, _, _, _) = SeedThree();

        var result = state.RequestGuildMembers(StateCaller.Bot, 424242, string.Empty, 100);

        Assert.False(result.TryGetValue(out _));
        Assert.Equal(StateFailureKind.UnknownGuild, result.Failure.Kind);
    }

    [Fact]
    public void Reads_PresentTheMembersWhoAreNotOfflineAndNeverCountTheBot()
    {
        var (state, guild, alice, _, carol) = SeedThree(out var bot);

        // The seed refuses the bot: the state does not, and the count never takes it.
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(bot, Online())).ValueOrThrow();

        var projection = state.ProjectInteractionGuild(guild)!;
        var details = state.GetGuildDetails(StateCaller.Bot, guild).ValueOrThrow();
        var listed = Assert.Single(state.ListCurrentUserGuilds(StateCaller.Bot, before: null, after: null, limit: 200));

        Assert.Equal([bot, alice, carol], projection.Presences.Select(presence => presence.UserId));
        Assert.Equal((2, 2, 2), (details.PresenceCount, listed.PresenceCount, projection.Details.PresenceCount));
    }

    private static (FakeDiscordState State, ulong Guild, ulong Alice, ulong Bob, ulong Carol) SeedThree() => SeedThree(out _);

    // The bot, then alice (online), bob (offline) and carol (online), members of one guild with their owner (offline).
    private static (FakeDiscordState State, ulong Guild, ulong Alice, ulong Bob, ulong Carol) SeedThree(out ulong bot)
    {
        var state = NewState();
        bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var guild = state.CreateGuild(new CreateGuildInput("guild", WithBot: true)).Value.Guild.Id;
        var users = new[] { "alice", "bob", "carol" }.Select(name => state.CreateUser(new CreateUserInput(name)).Id).ToArray();
        foreach (var userId in users)
        {
            state.AddMember(StateCaller.Fixture, new AddMemberInput(guild, userId)).ValueOrThrow();
        }

        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(users[2], Online())).ValueOrThrow();
        state.SetPresence(StateCaller.Fixture, new SetPresenceInput(users[0], Online())).ValueOrThrow();
        return (state, guild, users[0], users[1], users[2]);
    }

    private static PresenceValue? Read(FakeDiscordState state, ulong guildId, ulong userId) =>
        state.FindGuildMembers(StateCaller.Fixture, guildId, [userId]).ValueOrThrow().Presences.SingleOrDefault()?.Presence;

    private static ActivityValue Activity(string name) => new(name, 0, State: null, Details: null, Url: null, CreatedAt: default);

    private static PresenceValue Online(ActivityValue[]? activities = null, params PresencePlatform[] platforms) =>
        new(
            PresenceStatus.Online,
            EquatableArray<ActivityValue>.From(activities ?? []),
            EquatableArray<PresencePlatform>.From(platforms.Length == 0 ? [PresencePlatform.Desktop] : platforms)
        );
}
