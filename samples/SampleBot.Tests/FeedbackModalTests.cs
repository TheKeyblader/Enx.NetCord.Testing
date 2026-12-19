using Enx.NetCord.Testing;
using Xunit;

namespace SampleBot.Tests;

/// <summary>The form of <c>/feedback</c>: the command opens a modal, its submission answers with what was typed.</summary>
public sealed class FeedbackModalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Feedback_OpensTheFeedbackModal()
    {
        await using var fixture = await BotFixture.CreateAsync();
        var (discord, bot) = (fixture.Discord, fixture.Bot);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("feedback", fixture.Alice, fixture.General), Ct);

        result.Interaction.ShouldHaveShownModal(CommandModule.FeedbackModalId);
    }

    [Fact]
    public async Task Submit_RepliesWithTheTextThatWasTyped()
    {
        await using var fixture = await BotFixture.CreateAsync();
        var (discord, bot) = (fixture.Discord, fixture.Bot);
        var opened = await bot.ExecuteAsync(discord.Interactions.SlashCommand("feedback", fixture.Alice, fixture.General), Ct);

        var submission = discord.Interactions.ModalSubmit(opened.Interaction).WithText(CommandModule.FeedbackInputId, "great bot");
        var result = await bot.ExecuteAsync(submission, Ct);

        result.Interaction.ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }
}
