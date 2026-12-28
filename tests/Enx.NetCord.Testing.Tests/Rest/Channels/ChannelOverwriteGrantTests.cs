using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// What the bot may write in a channel overwrite (M4-REST-05C, ADR 0019, § 5; <c>channel.mdx</c>, "Edit Channel Permissions";
/// <c>guild.mdx</c>, "Create Guild Channel"; <c>change-log.mdx</c>, 2021-01-22), through the real NetCord <see cref="RestClient"/>.
/// The cases the docs do not settle are hypotheses (UR-192, UR-209).
/// </summary>
public sealed class ChannelOverwriteGrantTests
{
    private const string Put = "PUT /channels/{channel_id}/permissions/{overwrite_id}";
    private const string Remove = "DELETE /channels/{channel_id}/permissions/{overwrite_id}";
    private const string Patch = "PATCH /channels/{channel_id}";
    private const string Create = "POST /guilds/{guild_id}/channels";

    private const Permissions Granter =
        Permissions.ViewChannel | Permissions.SendMessages | Permissions.ManageRoles | Permissions.ManageChannels;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PermissionOverwriteProperties Overwrite(ulong roleId, Permissions allow = default, Permissions deny = default) =>
        new(roleId, PermissionOverwriteType.Role) { Allowed = allow, Denied = deny };

    private static Task Set(Fixture f, ulong channelId, PermissionOverwriteProperties overwrite) =>
        f.Rest.ModifyGuildChannelPermissionsAsync(channelId, overwrite, cancellationToken: Ct);

    private static Task Replace(Fixture f, ulong channelId, params PermissionOverwriteProperties[] overwrites) =>
        f.Rest.ModifyGuildChannelAsync(channelId, options => options.PermissionOverwrites = overwrites, cancellationToken: Ct);

    private static Task<IGuildChannel> CreateWith(Fixture f, ulong? parentId, params PermissionOverwriteProperties[] overwrites) =>
        f.Rest.CreateGuildChannelAsync(
            f.Guild.Id,
            new GuildChannelProperties("new", ChannelType.TextGuildChannel) { ParentId = parentId, PermissionOverwrites = overwrites },
            cancellationToken: Ct
        );

    [Fact]
    [Parity(Put)]
    [Parity("50013")]
    public async Task Put_WithoutAnOverwriteOfItsOwn_TheBotGrantsOnlyWhatItHasAndNeverManageRoles()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");

        await Set(f, f.General.Id, Overwrite(role, allow: Permissions.SendMessages));
        await Missing(() => Set(f, f.General.Id, Overwrite(role, allow: Permissions.ManageMessages)));
        await Missing(() => Set(f, f.General.Id, Overwrite(role, deny: Permissions.ManageMessages)));
        await Missing(() => Set(f, f.General.Id, Overwrite(role, allow: Permissions.ManageRoles))); // H17
        await Missing(() => Set(f, f.General.Id, Overwrite(role, deny: Permissions.ManageRoles))); // H17

        var channel = (IGuildChannel)await f.Rest.GetChannelAsync(f.General.Id, cancellationToken: Ct);
        Assert.Equal((Permissions.SendMessages, default(Permissions)), Bits(channel, role)); // nothing of a refused write is kept
    }

    [Fact]
    [Parity(Put)]
    [Parity(Remove)]
    public async Task Put_BitsAlreadyInTheOverwriteOrMadeNeutral_AreNotJudged()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");
        f.General.SetPermissionOverwrite(role, deny: Permissions.ManageMessages);

        await Set(f, f.General.Id, Overwrite(role, allow: Permissions.SendMessages, deny: Permissions.ManageMessages));
        await Set(f, f.General.Id, Overwrite(role, allow: Permissions.SendMessages)); // neutral again: nothing is added
        await Missing(() => Set(f, f.General.Id, Overwrite(role, deny: Permissions.ManageMessages)));

        f.General.SetPermissionOverwrite(role, deny: Permissions.ManageMessages);
        await f.Rest.DeleteGuildChannelPermissionAsync(f.General.Id, role, cancellationToken: Ct);
    }

    [Fact]
    [Parity(Put)]
    public async Task Put_BitTheParentCategoryGivesTheBot_IsGrantedButNotOneTheChannelAloneGives()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");
        var category = f.Guild.Category("category");
        var child = category.TextChannel("child");
        category.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageMessages);
        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageMessages);

        await Set(f, child.Id, Overwrite(role, allow: Permissions.ManageMessages));
        await Missing(() => Set(f, f.General.Id, Overwrite(role, allow: Permissions.ManageMessages))); // HO2
    }

    [Fact]
    [Parity(Put)]
    public async Task Put_BitTheCategoryTakesFromTheBot_IsStillGrantedFromTheGuild()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");
        var category = f.Guild.Category("category");
        var child = category.TextChannel("child");
        category.SetPermissionOverwrite(f.Discord.ApplicationId, deny: Permissions.SendMessages);
        child.RemovePermissionOverwrite(f.Discord.ApplicationId);

        await Set(f, child.Id, Overwrite(role, allow: Permissions.SendMessages)); // HO2: guild or parent
    }

    [Theory]
    [InlineData("member")]
    [InlineData("role")]
    [InlineData("everyone")]
    [Parity(Put)]
    public async Task Put_BotWithAManageRolesOverwriteInTheChannel_GrantsAnything(string target)
    {
        await using var f = Plain(Permissions.ViewChannel);
        var own = f.Guild.Role("own");
        var role = f.Guild.Role("role");
        f.Guild.SetMemberRoles(f.Discord.ApplicationId, [own]);
        var targetId = target switch
        {
            "member" => f.Discord.ApplicationId,
            "role" => own,
            _ => f.Guild.Id,
        };
        f.General.SetPermissionOverwrite(targetId, allow: Permissions.ManageRoles);

        await Set(f, f.General.Id, Overwrite(role, allow: Permissions.ManageMessages | Permissions.ManageRoles)); // HO3
    }

    [Fact]
    [Parity(Put)]
    public async Task Put_Administrator_GrantsAnything()
    {
        await using var f = Plain(Permissions.Administrator);
        var role = f.Guild.Role("role");

        await Set(f, f.General.Id, Overwrite(role, allow: Permissions.ManageRoles | Permissions.ManageGuild));
    }

    [Fact]
    [Parity(Put)]
    [Parity(Remove)]
    public async Task PutAndDelete_WithoutManageRolesInTheChannel_Returns50013()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ManageRoles);
        f.General.SetPermissionOverwrite(role, allow: Permissions.SendMessages);

        await Missing(() => Set(f, f.General.Id, Overwrite(role)));
        await Missing(() => f.Rest.DeleteGuildChannelPermissionAsync(f.General.Id, role, cancellationToken: Ct));
        await Missing(() => Replace(f, f.General.Id));
    }

    [Fact]
    [Parity(Patch)]
    [Parity("50013")]
    public async Task Patch_EachEntryIsJudgedAgainstTheStoredOneAndNothingIsWrittenOnARefusal()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");
        var other = f.Guild.Role("other");
        f.General.SetPermissionOverwrite(role, deny: Permissions.ManageMessages);
        f.General.SetPermissionOverwrite(other, allow: Permissions.ManageGuild);

        // The stored refusal is sent again, the other overwrite is removed: nothing new is granted.
        await Replace(f, f.General.Id, Overwrite(role, allow: Permissions.SendMessages, deny: Permissions.ManageMessages));
        await Missing(() => Replace(f, f.General.Id, Overwrite(other, allow: Permissions.ManageGuild)));

        var channel = (IGuildChannel)await f.Rest.GetChannelAsync(f.General.Id, cancellationToken: Ct);
        Assert.Equal([role], channel.PermissionOverwrites.Keys);
    }

    [Fact]
    [Parity(Patch)]
    public async Task Patch_WithAParent_TheCategoryOfArrivalIsTheBase()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");
        var category = f.Guild.Category("category");
        category.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageMessages);
        Task Move() =>
            f.Rest.ModifyGuildChannelAsync(
                f.General.Id,
                options =>
                {
                    options.ParentId = category.Id;
                    options.PermissionOverwrites = [Overwrite(role, allow: Permissions.ManageMessages)];
                },
                cancellationToken: Ct
            );

        await Missing(() => Replace(f, f.General.Id, Overwrite(role, allow: Permissions.ManageMessages)));
        await Move(); // HO4
    }

    [Fact]
    [Parity(Create)]
    [Parity("50013")]
    public async Task Create_OnlyTheGuildPermissionsCountAndThereIsNoException()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");
        var category = f.Guild.Category("category");
        category.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageMessages | Permissions.ManageRoles);

        await Missing(() => CreateWith(f, category.Id, Overwrite(role, allow: Permissions.ManageMessages)));
        await Missing(() => CreateWith(f, category.Id, Overwrite(role, allow: Permissions.ManageRoles)));
        await CreateWith(f, category.Id, Overwrite(role, allow: Permissions.SendMessages));
        // The copy of the category, which gives the bot what it does not have, is not judged.
        await f.Rest.CreateGuildChannelAsync(
            f.Guild.Id,
            new GuildChannelProperties("copy", ChannelType.TextGuildChannel) { ParentId = category.Id },
            cancellationToken: Ct
        );

        f.Grant(Permissions.Administrator);
        await CreateWith(f, parentId: null, Overwrite(role, allow: Permissions.ManageRoles));
    }

    [Fact]
    [Parity(Put)]
    [Parity(Patch)]
    public async Task RepeatedTarget_EveryOccurrenceIsJudgedAndTheLastOneIsWritten()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");

        await Missing(() =>
            Replace(f, f.General.Id, Overwrite(role, allow: Permissions.ManageMessages), Overwrite(role)) // HO5
        );
        await Replace(f, f.General.Id, Overwrite(role, allow: Permissions.SendMessages), Overwrite(role, deny: Permissions.SendMessages));

        var channel = (IGuildChannel)await f.Rest.GetChannelAsync(f.General.Id, cancellationToken: Ct);
        Assert.Equal((default(Permissions), Permissions.SendMessages), Bits(channel, role));
    }

    [Fact]
    [Parity(Patch)]
    [Parity("10011")]
    public async Task Patch_TheFirstRefusedEntryIsTheOneAnswered()
    {
        await using var f = Plain(Granter);
        var role = f.Guild.Role("role");

        await Missing(() => Replace(f, f.General.Id, Overwrite(role, allow: Permissions.ManageMessages), Overwrite(1)));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10011, () =>
            Replace(f, f.General.Id, Overwrite(1), Overwrite(role, allow: Permissions.ManageMessages))
        );
    }

    private static (Permissions Allowed, Permissions Denied) Bits(IGuildChannel channel, ulong targetId) =>
        (channel.PermissionOverwrites[targetId].Allowed, channel.PermissionOverwrites[targetId].Denied);
}
