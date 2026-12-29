using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>The computed permissions an interaction renders (M4-REST-05A, ADR 0019, § 1).</summary>
public sealed class ComputedPermissionsTests
{
    private const Permissions Everyone = Permissions.ViewChannel | Permissions.SendMessages | Permissions.ReadMessageHistory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Permissions All => (Permissions)FakeDiscordState.AllPermissions;

    private static async Task<SlashCommandInteraction> RunAsync(SlashCommandRequest request)
    {
        SlashCommandInteraction? received = null;
        await request.ExecuteAsync(
            interaction =>
            {
                received = (SlashCommandInteraction)interaction;
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );
        return received!;
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task ExecuteAsync_AdministratorBot_RendersEveryPermissionForTheApplication()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");

        var slash = await RunAsync(discord.Interactions.SlashCommand("ping", guild.OwnerId, general.Id));

        Assert.Equal(All, slash.AppPermissions);
        Assert.Equal(All, ((GuildInteractionUser)slash.User).Permissions); // the owner
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_MemberInTimeout_RendersWhatTheTimeoutLeaves()
    {
        // Not installed in the guild: where it is, a member in timeout can invoke no command (M2-11C).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", withBot: false);
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, Everyone);
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        guild.SetMemberTimeout(alice, TimeSpan.FromHours(1));

        var request = discord.Interactions.SlashCommand("ping", alice, general.Id).WithUser("target", bob);
        request.WithUserInstall();
        var slash = await RunAsync(request);

        var kept = Permissions.ViewChannel | Permissions.ReadMessageHistory;
        Assert.Equal(kept, ((GuildInteractionUser)slash.User).Permissions);
        Assert.Equal(Everyone, ((GuildInteractionUser)slash.Data.ResolvedData!.Users![bob]).Permissions);
    }

    [Fact]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_AdministratorRole_GivesTheResolvedMemberEveryPermission()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var admins = guild.Role("admins", options: new() { Permissions = Permissions.Administrator });
        var alice = guild.Member("alice", options: new() { RoleIds = [admins] });

        var slash = await RunAsync(discord.Interactions.SlashCommand("ping", guild.OwnerId, general.Id).WithUser("target", alice));

        Assert.Equal(All, ((GuildInteractionUser)slash.Data.ResolvedData!.Users![alice]).Permissions);
    }

    [Fact]
    [Parity("field:app_permissions")]
    [Parity("field:guild-context")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_ChannelWithOverwrites_RendersWhatTheyLeaveToEachOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        // The invoking member keeps what any command needs of them (M2-11C): the overwrites take another permission away.
        var everyone = Everyone | Permissions.UseApplicationCommands;
        guild.SetRolePermissions(guild.Id, everyone);
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ReadMessageHistory);
        general.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ReadMessageHistory | Permissions.AddReactions);
        general.SetPermissionOverwrite(bob, allow: Permissions.ManageMessages);

        var slash = await RunAsync(discord.Interactions.SlashCommand("ping", alice, general.Id).WithUser("target", bob));

        var read = everyone & ~Permissions.ReadMessageHistory;
        Assert.Equal(everyone | Permissions.AddReactions, slash.AppPermissions);
        Assert.Equal(read, ((GuildInteractionUser)slash.User).Permissions);
        Assert.Equal(read | Permissions.ManageMessages, ((GuildInteractionUser)slash.Data.ResolvedData!.Users![bob]).Permissions);
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task ExecuteAsync_BotWithoutPermissions_RendersTheEveryonePermissionsWithNoImplicitRule()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        // Without VIEW_CHANNEL nothing applies in the channel, but the computed value, the one shown, keeps the rest.
        guild.SetRolePermissions(guild.Id, Permissions.AttachFiles | Permissions.EmbedLinks);

        var slash = await RunAsync(discord.Interactions.SlashCommand("ping", guild.OwnerId, general.Id));

        Assert.Equal(Permissions.AttachFiles | Permissions.EmbedLinks, slash.AppPermissions);
    }
}
