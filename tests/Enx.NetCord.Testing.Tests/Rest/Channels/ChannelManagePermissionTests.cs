using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// <c>MANAGE_CHANNELS</c> on the channel routes and the rights of each entry of the position batch (M4-REST-05C, ADR 0019, § 2;
/// <c>guild.mdx</c>, "Modify Guild Channel Positions"), through the real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class ChannelManagePermissionTests
{
    private const string Patch = "PATCH /channels/{channel_id}";
    private const string Delete = "DELETE /channels/{channel_id}";
    private const string Create = "POST /guilds/{guild_id}/channels";
    private const string Positions = "PATCH /guilds/{guild_id}/channels";

    private const Permissions Manager = Permissions.ViewChannel | Permissions.ManageChannels;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task Move(Fixture f, params GuildChannelPositionProperties[] entries) =>
        f.Rest.ModifyGuildChannelPositionsAsync(f.Guild.Id, entries, cancellationToken: Ct);

    private static Task Rename(Fixture f, ulong channelId) =>
        f.Rest.ModifyGuildChannelAsync(channelId, options => options.Name = "renamed", cancellationToken: Ct);

    [Fact]
    [Parity(Patch)]
    [Parity(Delete)]
    [Parity(Create)]
    [Parity("50013")]
    public async Task ChannelRoutes_WithoutManageChannels_Returns50013AndChangeNothing()
    {
        await using var f = Plain(Permissions.ViewChannel);
        using var subscription = f.Discord.State.SubscribeGateway();
        var properties = new GuildChannelProperties("new", ChannelType.TextGuildChannel);

        await Missing(() => Rename(f, f.General.Id));
        await Missing(() => f.Rest.DeleteChannelAsync(f.General.Id, cancellationToken: Ct));
        await Missing(() => f.Rest.CreateGuildChannelAsync(f.Guild.Id, properties, cancellationToken: Ct));
        Assert.Empty(Drain(subscription));

        f.Grant(Manager);
        await Rename(f, f.General.Id);
        await f.Rest.DeleteChannelAsync(f.General.Id, cancellationToken: Ct);
        await f.Rest.CreateGuildChannelAsync(f.Guild.Id, properties, cancellationToken: Ct);
    }

    [Fact]
    [Parity(Patch)]
    [Parity(Delete)]
    [Parity(Create)]
    public async Task ChannelRoutes_AreJudgedInTheChannelAndTheCreationInTheGuild()
    {
        await using var f = Plain(Permissions.ViewChannel);
        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageChannels);

        await Rename(f, f.General.Id);
        await Missing(() =>
            f.Rest.CreateGuildChannelAsync(
                f.Guild.Id,
                new GuildChannelProperties("new", ChannelType.TextGuildChannel),
                cancellationToken: Ct
            )
        );
        await f.Rest.DeleteChannelAsync(f.General.Id, cancellationToken: Ct);
    }

    [Fact]
    [Parity(Positions)]
    public async Task Positions_APositionAlone_TakesManageChannelsInTheGuildOrOnTheCategory()
    {
        await using var f = Plain(Permissions.ViewChannel);
        var category = f.Guild.Category("category");
        var child = category.TextChannel("child");
        category.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageChannels);

        await Move(f, new GuildChannelPositionProperties(child.Id) { Position = 3 });
        await Missing(() => Move(f, new GuildChannelPositionProperties(f.General.Id) { Position = 3 }));
        f.Grant(Manager);
        await Move(f, new GuildChannelPositionProperties(f.General.Id) { Position = 3 });
    }

    [Fact]
    [Parity(Positions)]
    [Parity("50001")]
    public async Task Positions_ChannelTheBotDoesNotSee_TakesAPositionAloneButNoParent()
    {
        await using var f = Plain(Manager);
        var category = f.Guild.Category("category");
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);

        // MANAGE_CHANNELS of the guild moves a channel, seen or not; a parent takes the channel seen (guild.mdx).
        await Move(f, new GuildChannelPositionProperties(f.General.Id) { Position = 3 });
        await NoAccess(() => Move(f, new GuildChannelPositionProperties(f.General.Id) { ParentId = category.Id }));

        var stored = f.Discord.State.FindChannel(f.General.Id)!;
        Assert.Equal((3, (ulong?)null), (stored.Position, stored.ParentId));
    }

    [Fact]
    [Parity(Positions)]
    [Parity("50001")]
    public async Task Positions_AParent_TakesManageChannelsOnTheChannelAndOnTheDestination()
    {
        await using var f = Plain(Manager);
        var category = f.Guild.Category("category");
        GuildChannelPositionProperties Into(ulong channelId) => new(channelId) { ParentId = category.Id };

        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ManageChannels);
        await NoAccess(() => Move(f, Into(f.General.Id)));
        f.General.RemovePermissionOverwrite(f.Guild.Id);

        category.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ManageChannels);
        await NoAccess(() => Move(f, Into(f.General.Id)));
        category.RemovePermissionOverwrite(f.Guild.Id);

        await Move(f, Into(f.General.Id));
        Assert.Equal(category.Id, f.Discord.State.FindChannel(f.General.Id)!.ParentId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity(Positions)]
    public async Task Positions_LockPermissions_CopiesTheOverwritesOfTheNewCategory(bool lockPermissions)
    {
        await using var f = Plain(Manager | Permissions.ManageRoles);
        var category = f.Guild.Category("category");
        category.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.AddReactions);
        using var subscription = f.Discord.State.SubscribeGateway();

        await Move(f, new GuildChannelPositionProperties(f.General.Id) { ParentId = category.Id, LockPermissions = lockPermissions });

        var expected = lockPermissions ? Permissions.SendMessages : Permissions.AddReactions;
        var overwrite = Assert.Single(f.Discord.State.FindChannel(f.General.Id)!.Overwrites);
        Assert.Equal(expected, (Permissions)overwrite.Deny);
        var change = Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal(f.General.Id, change.Channel.Id);
    }

    [Fact]
    [Parity(Positions)]
    public async Task Positions_LockPermissionsWithoutMoving_KeepsTheOverwrites()
    {
        await using var f = Plain(Manager | Permissions.ManageRoles);
        var category = f.Guild.Category("category");
        var child = category.TextChannel("child");
        child.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.AddReactions);
        using var subscription = f.Discord.State.SubscribeGateway();

        await Move(f, new GuildChannelPositionProperties(child.Id) { ParentId = category.Id, LockPermissions = true });

        Assert.Equal((ulong)Permissions.AddReactions, Assert.Single(f.Discord.State.FindChannel(child.Id)!.Overwrites).Deny);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity(Positions)]
    [Parity("50013")]
    public async Task Positions_LockPermissionsWithoutManageRoles_Returns50013AndMovesNothing()
    {
        await using var f = Plain(Manager);
        var category = f.Guild.Category("category");

        await Missing(() => Move(f, new GuildChannelPositionProperties(f.General.Id) { ParentId = category.Id, LockPermissions = true }));

        Assert.Null(f.Discord.State.FindChannel(f.General.Id)!.ParentId);
    }
}
