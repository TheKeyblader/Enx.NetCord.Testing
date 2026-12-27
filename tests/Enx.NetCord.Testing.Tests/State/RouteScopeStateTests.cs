using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The scope resolutions of ADR 0005, amendment 05C, § 2: reads that go through <see cref="GuildAccess"/> and write nothing.</summary>
public sealed class RouteScopeStateTests
{
    [Fact]
    public async Task ResolveChannelScope_OfEveryNature_ReturnsItsSchema()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var voice = discord.Seed.Guild("Other").VoiceChannel("talk");
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var group = discord.Seed.GroupDMChannel([alice]);
        var forum = discord.Seed.Guild("Third").ForumChannel("help");

        Assert.Equal(
            new ChannelScope(forum.Id, ChannelSchema.Guild, IsForumLike: true),
            discord.State.ResolveChannelScope(StateCaller.Bot, forum.Id).Value
        );
        Assert.Equal(
            new ChannelScope(general.Id, ChannelSchema.Guild),
            discord.State.ResolveChannelScope(StateCaller.Bot, general.Id).Value
        );
        Assert.Equal(new ChannelScope(voice.Id, ChannelSchema.Guild), discord.State.ResolveChannelScope(StateCaller.Bot, voice.Id).Value);
        Assert.Equal(new ChannelScope(dm.Id, ChannelSchema.Dm), discord.State.ResolveChannelScope(StateCaller.Bot, dm.Id).Value);
        Assert.Equal(new ChannelScope(group.Id, ChannelSchema.GroupDm), discord.State.ResolveChannelScope(StateCaller.Bot, group.Id).Value);
    }

    [Fact]
    public async Task ResolveChannelScope_UnknownOrOutsideTheBot_FailsLikeEveryChannelOperation()
    {
        await using var discord = FakeDiscord.Create();
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("hidden");

        Assert.Equal(StateFailureKind.UnknownChannel, discord.State.ResolveChannelScope(StateCaller.Bot, 1).Failure.Kind);
        Assert.Equal(StateFailureKind.MissingAccess, discord.State.ResolveChannelScope(StateCaller.Bot, hidden.Id).Failure.Kind);
        Assert.Equal(hidden.Id, discord.State.ResolveChannelScope(StateCaller.Fixture, hidden.Id).Value.ChannelId);
    }

    [Fact]
    public async Task ResolveGuildScope_WithEachProfile_AppliesTheProfileOfTheFamily()
    {
        await using var discord = FakeDiscord.Create();
        var mine = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);

        Assert.Equal(mine.Id, discord.State.ResolveGuildScope(StateCaller.Bot, mine.Id, GuildAccessProfile.Hidden).Value);
        Assert.Equal(mine.Id, discord.State.ResolveGuildScope(StateCaller.Bot, mine.Id, GuildAccessProfile.Denied).Value);
        Assert.Equal(
            StateFailureKind.UnknownGuild,
            discord.State.ResolveGuildScope(StateCaller.Bot, 1, GuildAccessProfile.Denied).Failure.Kind
        );
        Assert.Equal(
            StateFailureKind.UnknownGuild,
            discord.State.ResolveGuildScope(StateCaller.Bot, elsewhere.Id, GuildAccessProfile.Hidden).Failure.Kind
        );
        Assert.Equal(
            StateFailureKind.MissingAccess,
            discord.State.ResolveGuildScope(StateCaller.Bot, elsewhere.Id, GuildAccessProfile.Denied).Failure.Kind
        );
        Assert.Equal(elsewhere.Id, discord.State.ResolveGuildScope(StateCaller.Fixture, elsewhere.Id, GuildAccessProfile.Denied).Value);
    }

    [Fact]
    public async Task Resolve_AnyScope_PublishesNoFact()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var subscription = discord.State.SubscribeGateway();

        _ = discord.State.ResolveChannelScope(StateCaller.Bot, general.Id);
        _ = discord.State.ResolveChannelScope(StateCaller.Bot, 1);
        _ = discord.State.ResolveGuildScope(StateCaller.Bot, guild.Id, GuildAccessProfile.Denied);

        Assert.Empty(StateTestSupport.Drain(subscription));
    }

    [Fact]
    public void StateFailure_WithChoices_ComparesThemByValue()
    {
        var first = new StateFailure(StateFailureKind.InvalidChannelType, 1, Choices: EquatableArray<int>.From([0, 5]));
        var same = new StateFailure(StateFailureKind.InvalidChannelType, 1, Choices: EquatableArray<int>.From([0, 5]));

        Assert.Equal(first, same);
        Assert.NotEqual(first, new StateFailure(StateFailureKind.InvalidChannelType, 1, Choices: EquatableArray<int>.From([0])));
        Assert.Equal(
            new StateFailure(StateFailureKind.InvalidChannelType, 1),
            new StateFailure(StateFailureKind.InvalidChannelType, 1, Choices: default)
        );
    }
}
