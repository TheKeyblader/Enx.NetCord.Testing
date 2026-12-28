using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// How the overwrites of a channel change what the bot may do there (M4-REST-05C, ADR 0019, § 5; <c>permissions.mdx</c>, "Permission
/// Overwrites"), one step at a time, through the real NetCord <see cref="RestClient"/>. The typing indicator takes
/// <c>SEND_MESSAGES</c> and is the probe.
/// </summary>
public sealed class ChannelOverwriteCalculationTests
{
    private const string Typing = "POST /channels/{channel_id}/typing";
    private const string Get = "GET /channels/{channel_id}";
    private const string List = "GET /guilds/{guild_id}/channels";

    private const Permissions Talk = Permissions.ViewChannel | Permissions.SendMessages;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task Type(Fixture f) => f.Rest.TriggerTypingAsync(f.General.Id, cancellationToken: Ct);

    [Fact]
    [Parity(Typing)]
    [Parity("50013")]
    public async Task Typing_EveryoneOverwrite_DeniesThenAllowsOverTheGuildPermissions()
    {
        await using var f = Plain(Talk);

        await Type(f);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);
        await Missing(() => Type(f));
        f.General.SetPermissionOverwrite(f.Guild.Id, allow: Permissions.SendMessages, deny: Permissions.SendMessages);
        await Type(f); // within one overwrite the grant wins

        f.Grant(Permissions.ViewChannel);
        f.General.SetPermissionOverwrite(f.Guild.Id, allow: Permissions.SendMessages);
        await Type(f);
        f.General.RemovePermissionOverwrite(f.Guild.Id);
        await Missing(() => Type(f));
    }

    [Fact]
    [Parity(Typing)]
    public async Task Typing_RoleOverwrites_AreOverEveryoneAndTheGrantsOfTheRolesWinOverTheirRefusals()
    {
        await using var f = Plain(Talk);
        var muted = f.Guild.Role("muted");
        var speakers = f.Guild.Role("speakers");
        var other = f.Guild.Role("other");
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);
        f.General.SetPermissionOverwrite(other, allow: Permissions.SendMessages);
        f.Guild.SetMemberRoles(f.Discord.ApplicationId, [muted]);

        await Missing(() => Type(f)); // the overwrite of a role the bot does not have says nothing

        f.General.SetPermissionOverwrite(muted, deny: Permissions.SendMessages);
        f.General.SetPermissionOverwrite(speakers, allow: Permissions.SendMessages);
        await Missing(() => Type(f));
        f.Guild.SetMemberRoles(f.Discord.ApplicationId, [muted, speakers]);
        await Type(f);
    }

    [Fact]
    [Parity(Typing)]
    public async Task Typing_MemberOverwrite_IsAppliedLast()
    {
        await using var f = Plain(Talk);
        var role = f.Guild.Role("role");
        f.Guild.SetMemberRoles(f.Discord.ApplicationId, [role]);
        var alice = f.Guild.Member("alice");

        f.General.SetPermissionOverwrite(alice, deny: Permissions.SendMessages);
        await Type(f); // the overwrite of another member
        f.General.SetPermissionOverwrite(role, allow: Permissions.SendMessages);
        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, deny: Permissions.SendMessages);
        await Missing(() => Type(f));
        f.General.SetPermissionOverwrite(role, deny: Permissions.SendMessages);
        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.SendMessages);
        await Type(f);
    }

    [Fact]
    [Parity(Typing)]
    public async Task Typing_AdministratorOrOwner_IgnoresTheOverwrites()
    {
        await using var admin = Plain(Permissions.Administrator);
        admin.General.SetPermissionOverwrite(admin.Guild.Id, deny: Talk);
        await Type(admin);

        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0, ownerId: discord.ApplicationId);
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(discord.ApplicationId, deny: Talk);
        using var rest = discord.CreateRestClient();
        await rest.TriggerTypingAsync(general.Id, cancellationToken: Ct);
    }

    [Fact]
    [Parity(Typing)]
    public async Task Typing_BotInTimeout_IsNotGivenBackByAnOverwrite()
    {
        await using var f = Plain(Talk);
        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.SendMessages);
        f.Guild.SetMemberTimeout(f.Discord.ApplicationId, TimeSpan.FromHours(1));

        await Missing(() => Type(f));
    }

    [Fact]
    [Parity(Typing)]
    public async Task Typing_OverwritesOfTheCategory_AreNotReadForAChannelWithItsOwnList()
    {
        await using var f = Plain(Talk);
        var category = f.Guild.Category("category");
        var child = category.TextChannel("child");
        category.SetPermissionOverwrite(f.Guild.Id, deny: Talk);
        child.RemovePermissionOverwrite(f.Guild.Id);

        await f.Rest.TriggerTypingAsync(child.Id, cancellationToken: Ct);
    }

    [Fact]
    [Parity(Get)]
    [Parity(List)]
    [Parity(Typing)]
    [Parity("50001")]
    public async Task ViewDeniedByAnOverwrite_HidesTheChannelFromTheBot()
    {
        await using var f = Plain(Talk);
        var voice = f.Guild.VoiceChannel("voice");
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);
        voice.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.Connect);

        await NoAccess(() => f.Rest.GetChannelAsync(f.General.Id, cancellationToken: Ct));
        await NoAccess(() => Type(f));
        var listed = await f.Rest.GetGuildChannelsAsync(f.Guild.Id, cancellationToken: Ct);
        Assert.Equal([voice.Id], listed.Select(channel => channel.Id)); // seen without CONNECT, so listed

        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ViewChannel);
        await Type(f);
    }
}
