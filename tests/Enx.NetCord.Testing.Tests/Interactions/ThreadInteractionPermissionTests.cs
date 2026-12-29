using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// An interaction in a thread reads the permissions of the parent channel (ADR 0020, § 4): its <c>app_permissions</c>, and with them what its
/// messages may mention and whether they keep their <c>tts</c> (PAR-PERM-04).
/// </summary>
public sealed class ThreadInteractionPermissionTests
{
    private const Permissions Filtered = Permissions.MentionEveryone | Permissions.SendTtsMessages;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The role says the opposite of the overwrite of the parent, so that only the parent gives the expected answer.
    [Theory]
    [Parity("callback:4")]
    [Parity("field:app_permissions")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SendResponse_InAThread_MentionsAndTtsFollowTheOverwritesOfTheParent(bool withBot, bool allowed)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", withBot: withBot, botPermissions: 0);
        if (!withBot)
        {
            guild.InstallApplication();
        }

        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = general.Thread("topic", alice);
        const Permissions Everyone =
            Permissions.ViewChannel
            | Permissions.SendMessages
            | Permissions.SendMessagesInThreads
            | Permissions.ReadMessageHistory
            | Permissions.UseApplicationCommands
            | Permissions.UseExternalApplications;
        guild.SetRolePermissions(guild.Id, allowed ? Everyone : Everyone | Filtered);
        general.SetPermissionOverwrite(guild.Id, allow: allowed ? Filtered : 0, deny: allowed ? 0 : Filtered);
        Permissions sent = default;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, thread.Id)
            .ExecuteAsync(
                async i =>
                {
                    sent = i.AppPermissions;
                    var message = new InteractionMessageProperties
                    {
                        Content = "@everyone",
                        Tts = true,
                        AllowedMentions = AllowedMentionsProperties.All,
                    };
                    await i.SendResponseAsync(InteractionCallback.Message(message), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(allowed, sent.HasFlag(Permissions.MentionEveryone));
        Assert.Equal(thread.Id, result.Response!.ChannelId);
        Assert.Equal(allowed, result.Response.MentionEveryone);
        Assert.Equal(allowed, result.Response.IsTts);
    }
}
