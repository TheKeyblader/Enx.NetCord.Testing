using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>A message with a poll is never emptied by an interaction: the poll cannot be edited, so the message still shows it.</summary>
public sealed class PollMessageInteractionEditTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Empty(MessageOptions options)
    {
        options.Content = string.Empty;
        options.Components = [];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("POST /interactions/{interaction_id}/{interaction_token}/callback")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    [Parity("callback:7")]
    public async Task ModifyMessage_EmptyingAMessageWithAPoll_IsAccepted(bool throughTheToken)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var panel = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "Vote",
                Poll = new MessagePollProperties(new MessagePollMediaProperties { Text = "q?" }, [new(new() { Text = "yes" })]),
                Components = [new ActionRowProperties([new ButtonProperties("close", "Close", ButtonStyle.Primary)])],
            },
            cancellationToken: Ct
        );

        await discord
            .Interactions.Button("close", alice, panel.Id)
            .ExecuteAsync(
                async i =>
                {
                    if (!throughTheToken)
                    {
                        await i.SendResponseAsync(InteractionCallback.ModifyMessage(Empty), cancellationToken: Ct);
                        return;
                    }

                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                    await i.ModifyResponseAsync(Empty, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var updated = await rest.GetMessageAsync(general.Id, panel.Id, cancellationToken: Ct);
        Assert.Equal(string.Empty, updated.Content);
        Assert.Empty(updated.Components);
        Assert.NotNull(updated.Poll);
    }
}
