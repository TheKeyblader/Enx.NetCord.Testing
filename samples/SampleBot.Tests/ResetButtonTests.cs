using Enx.NetCord.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace SampleBot.Tests;

/// <summary>The confirmation button of <c>/reset</c>: the command shows it, the click edits the message that carries it.</summary>
public sealed class ResetButtonTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reset_Executed_AsksForConfirmationWithAButton()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("reset", harness.Alice, harness.General), Ct);

        var message = result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Reset every counter?");
        var row = Assert.IsType<ActionRow>(Assert.Single(message.Components));
        var button = Assert.IsType<Button>(Assert.Single(row.Components));
        Assert.Equal(CommandModule.ConfirmButtonId, button.CustomId);
    }

    [Fact]
    public async Task Confirm_ButtonClicked_EditsTheMessageTheButtonIsOn()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);
        var asked = await bot.ExecuteAsync(discord.Interactions.SlashCommand("reset", harness.Alice, harness.General), Ct);
        var question = asked.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage();

        var clicked = await bot.ExecuteAsync(discord.Interactions.Button(CommandModule.ConfirmButtonId, harness.Bob, question.Id), Ct);

        var interaction = clicked.ShouldHaveSucceeded();
        interaction.ShouldHaveResponded(InteractionCallbackType.ModifyMessage);
        var edited = interaction.ShouldHaveRespondedWithMessage(m => m.Content == "Counters reset by bob.");
        Assert.Equal(question.Id, edited.Id);
        Assert.Empty(edited.Components);
    }
}
