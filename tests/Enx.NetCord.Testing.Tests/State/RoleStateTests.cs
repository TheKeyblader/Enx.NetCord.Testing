using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The guild role operations of the state (M1-REST-08), below the REST layer.</summary>
public sealed class RoleStateTests
{
    private static (FakeDiscordState State, GuildSnapshot Guild) NewGuild(ISnowflakeGenerator? ids = null)
    {
        var state = NewState(ids: ids);
        var guild = state.CreateGuild(new CreateGuildInput("guild")).Value.Guild;
        return (state, guild);
    }

    [Fact]
    public void CreateRole_GuildAtTheLimit_IsMaxGuildRolesAndDoesNotConsumeAnId()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        var (state, guild) = NewGuild(generator);
        for (var i = 1; i < FakeDiscordState.MaxRolesPerGuild; i++)
        {
            state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, $"r{i}")).ValueOrThrow();
        }

        var calls = generator.Calls;
        using var subscription = state.SubscribeGateway();
        var result = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "late", Id: 12345));

        Assert.Equal(new StateFailure(StateFailureKind.MaxGuildRoles, guild.Id), result.Failure);
        Assert.Equal(calls, generator.Calls);
        Assert.Empty(Drain(subscription));
        Assert.Equal(FakeDiscordState.MaxRolesPerGuild, state.ListGuildRoles(StateCaller.Fixture, guild.Id).Value.Length);
    }

    [Fact]
    public void CreateRole_InheritEveryonePermissions_TakesThoseOfEveryoneAtThatMoment()
    {
        var (state, guild) = NewGuild();
        state.UpdateGuildRole(StateCaller.Fixture, new UpdateRoleInput(guild.Id, guild.Id, Permissions: 8)).ValueOrThrow();

        var inherited = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "a", InheritEveryonePermissions: true)).Value;
        var explicitNone = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "b")).Value;

        Assert.Equal((8UL, 0UL), (inherited.Permissions, explicitNone.Permissions));
    }

    [Fact]
    public void UpdateGuildRole_ColorsObject_ReplacesTheWholeSetAndKeepsThePrimaryWhenNotNamed()
    {
        var (state, guild) = NewGuild();
        var role = state
            .CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "a", Colors: new RoleColorsValue(10, 20, null)))
            .Value;

        var updated = state
            .UpdateGuildRole(StateCaller.Fixture, new UpdateRoleInput(guild.Id, role.Id, Colors: new RoleColorsValue(null, null, null)))
            .Value;

        Assert.Equal((10, (int?)null, (int?)null), (updated.Color, updated.SecondaryColor, updated.TertiaryColor));
    }

    [Fact]
    public void UpdateGuildRole_NoChange_PublishesNothingAndAChangePublishesOneRoleUpdated()
    {
        var (state, guild) = NewGuild();
        var role = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "a")).Value;
        using var subscription = state.SubscribeGateway();

        state.UpdateGuildRole(StateCaller.Fixture, new UpdateRoleInput(guild.Id, role.Id, Name: "a", Hoist: false)).ValueOrThrow();
        Assert.Empty(Drain(subscription));

        state.UpdateGuildRole(StateCaller.Fixture, new UpdateRoleInput(guild.Id, role.Id, Hoist: true)).ValueOrThrow();
        Assert.Equal("a", Assert.IsType<RoleUpdated>(Assert.Single(Drain(subscription))).Role.Name);
    }

    [Fact]
    public void UpdateGuildRole_FixtureInAGuildWithoutTheBot_PublishesOneRoleUpdatedOnlyOnAChangeEveryoneIncluded()
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var guild = state.CreateGuild(new CreateGuildInput("guild", WithBot: false)).Value.Guild;
        using var subscription = state.SubscribeGateway();

        var input = new UpdateRoleInput(guild.Id, guild.Id, Permissions: 8);
        state.UpdateGuildRole(StateCaller.Fixture, input).ValueOrThrow();
        state.UpdateGuildRole(StateCaller.Fixture, input).ValueOrThrow();

        Assert.Equal(8UL, Assert.IsType<RoleUpdated>(Assert.Single(Drain(subscription))).Role.Permissions);
    }

    [Fact]
    public void UpdateRolePositions_BotCallerOutsideTheGuild_IsMissingAccessAndFixtureIsNotControlled()
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var guild = state.CreateGuild(new CreateGuildInput("guild", WithBot: false)).Value.Guild;
        var role = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "a")).Value;

        var denied = state.UpdateRolePositions(StateCaller.Bot, guild.Id, [new RolePlacement(role.Id, 5)]);
        var allowed = state.UpdateRolePositions(StateCaller.Fixture, guild.Id, [new RolePlacement(role.Id, 5)]);

        Assert.Equal(StateFailureKind.MissingAccess, denied.Failure.Kind);
        Assert.Equal(5, allowed.Value.Single(r => r.Id == role.Id).Position);
    }

    [Fact]
    public void DeleteGuildRole_TheRole_LeavesNoTraceInTheGuildOrItsMembers()
    {
        var (state, guild) = NewGuild();
        var user = state.CreateUser(new CreateUserInput("alice"));
        var role = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "a")).Value;
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, user.Id, RoleIds: [role.Id])).ValueOrThrow();

        state.DeleteGuildRole(StateCaller.Fixture, guild.Id, role.Id).ValueOrThrow();

        Assert.Null(state.FindRole(role.Id));
        Assert.Empty(state.FindMember(guild.Id, user.Id)!.RoleIds);
        Assert.Equal([guild.Id], state.ListGuildRoles(StateCaller.Fixture, guild.Id).Value.Select(r => r.Id));
    }
}
