using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The interaction responses the tests of a reply to a response reply to.</summary>
internal static class InteractionReplyTestSupport
{
    /// <summary>The bot answers a slash command, publicly or not, then sends a public followup.</summary>
    public static async Task<(ulong Response, ulong Followup)> RespondAsync(
        FakeDiscord discord,
        ulong channelId,
        ulong userId,
        MessageFlags flags = default
    )
    {
        var ct = TestContext.Current.CancellationToken;
        ulong followup = 0;
        var result = await discord
            .Interactions.SlashCommand("ping", userId, channelId)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "pong", Flags = flags }),
                        cancellationToken: ct
                    );
                    followup = (await i.SendFollowupMessageAsync("more", cancellationToken: ct)).Id;
                },
                cancellationToken: ct
            );
        return (result.Response!.Id, followup);
    }
}
