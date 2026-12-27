using Enx.NetCord.Testing;
using Xunit;

namespace SampleBot.Tests;

/// <summary>The form of <c>/feedback</c>: the command opens a modal, its submission answers with what was typed.</summary>
public sealed class FeedbackModalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Feedback_Executed_OpensTheFeedbackModal()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("feedback", harness.Alice, harness.General), Ct);

        result.ShouldHaveSucceeded().ShouldHaveShownModal(CommandModule.FeedbackModalId);
    }

    [Fact]
    public async Task ModalSubmit_TextTyped_RepliesWithTheText()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);
        var opened = await bot.ExecuteAsync(discord.Interactions.SlashCommand("feedback", harness.Alice, harness.General), Ct);

        var submission = discord
            .Interactions.ModalSubmit(opened.ShouldHaveSucceeded())
            .WithText(CommandModule.FeedbackInputId, "great bot");
        var result = await bot.ExecuteAsync(submission, Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Thanks alice, you said: great bot");
    }
}
