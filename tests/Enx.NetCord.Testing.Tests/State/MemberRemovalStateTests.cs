using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The two protections of <c>RemoveGuildMember</c> (ADR 0004, amendments 04D and 04F): the owner is refused to every caller, "a bot does not
/// kick itself" belongs to the <see cref="StateCaller.Bot"/> caller only. The other moderation rules keep their single provisional rule.
/// </summary>
public sealed class MemberRemovalStateTests
{
    [Fact]
    public async Task RemoveGuildMember_FixtureCallerOnTheBot_RemovesItsMembershipAsOneMemberRemoved()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var subscription = discord.State.SubscribeGateway();

        var removed = discord.State.RemoveGuildMember(StateCaller.Fixture, guild.Id, discord.ApplicationId);

        Assert.True(removed.Value);
        Assert.Null(discord.State.FindMember(guild.Id, discord.ApplicationId));
        var fact = Assert.IsType<MemberRemoved>(Assert.Single(Drain(subscription)));
        Assert.Equal(discord.ApplicationId, fact.User.Id);
    }

    [Fact]
    public async Task RemoveGuildMember_BotCallerOnItself_FailsWithMissingPermissionsAndKeepsTheMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var subscription = discord.State.SubscribeGateway();

        var refused = discord.State.RemoveGuildMember(StateCaller.Bot, guild.Id, discord.ApplicationId);

        Assert.Equal(StateFailureKind.MissingPermissions, refused.Failure.Kind);
        Assert.NotNull(discord.State.FindMember(guild.Id, discord.ApplicationId));
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveGuildMember_TheGuildOwner_FailsWithMissingPermissionsForEveryCaller(bool botOwnsTheGuild)
    {
        await using var discord = FakeDiscord.Create();
        var guild = botOwnsTheGuild
            ? discord.Seed.Guild("Test", ownerId: discord.ApplicationId)
            : discord.Seed.Guild("Test");
        using var subscription = discord.State.SubscribeGateway();

        var byBot = discord.State.RemoveGuildMember(StateCaller.Bot, guild.Id, guild.OwnerId);
        var byFixture = discord.State.RemoveGuildMember(StateCaller.Fixture, guild.Id, guild.OwnerId);

        Assert.Equal(StateFailureKind.MissingPermissions, byBot.Failure.Kind);
        Assert.Equal(StateFailureKind.MissingPermissions, byFixture.Failure.Kind);
        Assert.NotNull(discord.State.FindMember(guild.Id, guild.OwnerId));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task RemoveGuildMember_OrdinaryMember_RemovesItForBothCallers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");

        Assert.True(discord.State.RemoveGuildMember(StateCaller.Bot, guild.Id, alice).Value);
        Assert.True(discord.State.RemoveGuildMember(StateCaller.Fixture, guild.Id, bob).Value);

        Assert.Null(discord.State.FindMember(guild.Id, alice));
        Assert.Null(discord.State.FindMember(guild.Id, bob));
    }

    [Fact]
    public async Task BanGuildUser_FixtureCallerOnTheBot_StillFailsWithMissingPermissions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var refused = discord.State.BanGuildUser(StateCaller.Fixture, new BanUserInput(guild.Id, discord.ApplicationId, null));

        Assert.Equal(StateFailureKind.MissingPermissions, refused.Failure.Kind);
        Assert.NotNull(discord.State.FindMember(guild.Id, discord.ApplicationId));
        Assert.Null(discord.State.FindBan(guild.Id, discord.ApplicationId));
    }
}
