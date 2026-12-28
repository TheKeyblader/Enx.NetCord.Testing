using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Rest;
using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The second judgement of the permissions (ADR 0019, § 2): each state operation of the roles, the members, the bans and the channels judges
/// again, under its lock, the permission the pipeline judged at the scope of the route. A REST test cannot see it, the pipeline refusing
/// first.
/// </summary>
public sealed class PermissionRecheckStateTests
{
    [Theory]
    [InlineData("CreateRole")]
    [InlineData("UpdateGuildRole")]
    [InlineData("UpdateRolePositions")]
    [InlineData("DeleteGuildRole")]
    [InlineData("ListGuildBans")]
    [InlineData("GetGuildBan")]
    [InlineData("BanGuildUser")]
    [InlineData("UnbanGuildUser")]
    [InlineData("BulkBanGuildUsers")]
    [InlineData("CheckGuildMemberAdd")]
    [InlineData("UpdateGuildMember nick")]
    [InlineData("UpdateGuildMember current nick")]
    [InlineData("UpdateGuildMember roles")]
    [InlineData("UpdateGuildMember mute")]
    [InlineData("UpdateGuildMember deaf")]
    [InlineData("UpdateGuildMember move")]
    [InlineData("UpdateGuildMember disconnect")]
    [InlineData("UpdateGuildMember timeout")]
    [InlineData("UpdateGuildMember flags")]
    [InlineData("AddMemberRole")]
    [InlineData("RemoveMemberRole")]
    [InlineData("RemoveGuildMember")]
    [InlineData("CreateGuildChannel")]
    [InlineData("UpdateChannel")]
    [InlineData("DeleteChannel")]
    [InlineData("UpdateChannelPositions")]
    [InlineData("SetChannelOverwrite")]
    [InlineData("DeleteChannelOverwrite")]
    [Parity("50013")]
    public async Task Operation_BotWithoutThePermission_FailsAndWritesNothingWhereTheFixtureIsAdmitted(string operation)
    {
        // Every target is below the bot: only the permission stands in its way.
        await using var r = Ranks.Create(default);
        var guild = r.Guild.Id;
        var lower = r.Member("lower", r.Low);
        var plain = r.Member("plain");
        var stranger = r.Discord.Seed.User("stranger");
        var banned = r.Discord.Seed.User("banned");
        r.Guild.Ban(banned);
        r.Guild.VoiceChannel("first").Join(lower);
        var second = r.Guild.VoiceChannel("second").Id;
        var text = r.Guild.TextChannel("text");
        text.SetPermissionOverwrite(r.High, deny: Permissions.SendMessages);
        var channel = text.Id;
        var state = r.Discord.State;
        using var subscription = state.SubscribeGateway();

        StateFailure? Run(StateCaller caller)
        {
            StateFailure? Member(UpdateMemberInput input) => Refusal(state.UpdateGuildMember(caller, input));

            return operation switch
            {
                "CreateRole" => Refusal(state.CreateRole(caller, new CreateRoleInput(guild, "new"))),
                "UpdateGuildRole" => Refusal(state.UpdateGuildRole(caller, new UpdateRoleInput(guild, r.Low, Name: "renamed"))),
                "UpdateRolePositions" => Refusal(state.UpdateRolePositions(caller, guild, [new RolePlacement(r.Low, 1)])),
                "DeleteGuildRole" => Refusal(state.DeleteGuildRole(caller, guild, r.Low)),
                "ListGuildBans" => Refusal(state.ListGuildBans(caller, guild, 10, before: null, after: null)),
                "GetGuildBan" => Refusal(state.GetGuildBan(caller, guild, banned)),
                "BanGuildUser" => Refusal(state.BanGuildUser(caller, new BanUserInput(guild, lower))),
                "UnbanGuildUser" => Refusal(state.UnbanGuildUser(caller, guild, banned)),
                "BulkBanGuildUsers" => Refusal(state.BulkBanGuildUsers(caller, new BulkBanInput(guild, [lower]))),
                "CheckGuildMemberAdd" => Refusal(state.CheckGuildMemberAdd(caller, guild, stranger)),
                "UpdateGuildMember nick" => Member(new(guild, lower, Nick: Change<string>.To("Al"))),
                "UpdateGuildMember current nick" => Member(new(guild, r.Bot, Nick: Change<string>.To("Robot"), CurrentMember: true)),
                "UpdateGuildMember roles" => Member(new(guild, plain, RoleIds: [r.Low])),
                "UpdateGuildMember mute" => Member(new(guild, lower, Mute: true)),
                "UpdateGuildMember deaf" => Member(new(guild, lower, Deaf: true)),
                "UpdateGuildMember move" => Member(new(guild, lower, ChannelId: Change<ulong?>.To(second))),
                "UpdateGuildMember disconnect" => Member(new(guild, lower, ChannelId: Change<ulong?>.To(null))),
                "UpdateGuildMember timeout" => Member(
                    new(guild, lower, CommunicationDisabledUntil: Change<DateTimeOffset?>.To(VirtualTimeProvider.DefaultNow.AddHours(1)))
                ),
                "UpdateGuildMember flags" => Member(new(guild, lower, Flags: (int)GuildUserFlags.BypassesVerification)),
                "AddMemberRole" => Refusal(state.AddMemberRole(caller, guild, plain, r.Low)),
                "RemoveMemberRole" => Refusal(state.RemoveMemberRole(caller, guild, lower, r.Low)),
                "RemoveGuildMember" => Refusal(state.RemoveGuildMember(caller, guild, lower)),
                "CreateGuildChannel" => Refusal(state.CreateGuildChannel(caller, new(guild, ChannelKind.GuildText, "new"))),
                "UpdateChannel" => Refusal(state.UpdateChannel(caller, new(channel, Name: "renamed"))),
                "DeleteChannel" => Refusal(state.DeleteChannel(caller, channel)),
                "UpdateChannelPositions" => Refusal(state.UpdateChannelPositions(caller, guild, [new(channel, 3, default)])),
                "SetChannelOverwrite" => Refusal(state.SetChannelOverwrite(caller, channel, new(r.Low, Kind: null))),
                "DeleteChannelOverwrite" => Refusal(state.DeleteChannelOverwrite(caller, channel, r.High)),
                _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown operation."),
            };
        }

        Assert.Equal(StateFailureKind.MissingPermissions, Run(StateCaller.Bot)?.Kind);
        Assert.Empty(Drain(subscription));
        Assert.Null(Run(StateCaller.Fixture));
    }

    private static StateFailure? Refusal<T>(StateResult<T> result) => result.IsSuccess ? null : result.Failure;
}
