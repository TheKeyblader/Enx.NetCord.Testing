using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The answers to an interaction the user started in the DM are written through its token and are not refused (amendment 04S of ADR 0004;
/// hypothesis, UR-230).
/// </summary>
public sealed class DirectMessageRefusalInteractionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    public async Task SlashCommand_InTheDmOfAUserWhoRefuses_AcceptsTheResponseAndTheFollowup()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        discord.Seed.SetAcceptsDirectMessages(alice, false);

        await discord
            .Interactions.SlashCommand("ping", alice, dm.Id)
            .ExecuteAsync(
                async interaction =>
                {
                    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    await interaction.SendFollowupMessageAsync("again", cancellationToken: Ct);
                    await interaction.ModifyResponseAsync(message => message.Content = "pong!", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        using var rest = discord.CreateRestClient();
        var messages = await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct);
        Assert.Equal(["again", "pong!"], messages.Select(message => message.Content));
    }
}
