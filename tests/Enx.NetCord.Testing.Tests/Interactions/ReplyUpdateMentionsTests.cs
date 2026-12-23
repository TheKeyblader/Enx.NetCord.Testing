using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// M3-04D: a component on a reply of the bot makes that reply the message of the interaction, so the callback 7 and the edit of <c>@original</c>
/// rebuild its mentions like the channel route: from the author the reply cites and the ping it asked for (hypothesis, UR-159).
/// </summary>
public sealed class ReplyUpdateMentionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [Parity("callback:7")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    public async Task UpdateMessage_OfAReplyOfTheBot_KeepsItsPingChoice(bool ping, bool targetDeleted)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);
        var reply = general.Message("pick one", discord.ApplicationId, options: new()
        {
            ReplyTo = question,
            MentionRepliedUser = ping,
            Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
        });
        if (targetDeleted)
        {
            general.DeleteMessage(question);
        }

        using var rest = discord.CreateRestClient();
        RestMessage? updated = null;
        RestMessage? edited = null;

        await discord.Interactions.Button("go", alice, reply).ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "picked"), cancellationToken: Ct);
                updated = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);
                edited = await i.ModifyResponseAsync(m => m.Content = "confirmed", cancellationToken: Ct);
            },
            cancellationToken: Ct);

        ulong[] expected = ping ? [alice] : [];
        Assert.Equal("picked", updated!.Content);
        Assert.Equal(expected, updated.MentionedUsers.Select(user => user.Id));
        Assert.Equal("confirmed", edited!.Content);
        Assert.Equal(expected, edited.MentionedUsers.Select(user => user.Id));
    }
}
