using Enx.NetCord.Testing;
using NetCord.Rest;
using Xunit;

namespace SampleBot.Tests;

/// <summary>The confirmation button of <c>/reset</c>: the command shows it, the click edits the message that carries it.</summary>
public sealed class ResetButtonTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reset_AsksForAConfirmationWithAButton()
    {
        await using var fixture = await BotFixture.CreateAsync();
        var (discord, bot) = (fixture.Discord, fixture.Bot);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("reset", fixture.Alice, fixture.General), Ct);

        var message = result.Interaction.ShouldHaveRespondedWithMessage(m => m.Content == "Reset every counter?");
        Assert.Single(message.Components);
    }

    [Fact]
    public async Task Confirm_EditsTheMessageTheButtonIsOn()
    {
        await using var fixture = await BotFixture.CreateAsync();
        var (discord, bot) = (fixture.Discord, fixture.Bot);
        var asked = await bot.ExecuteAsync(discord.Interactions.SlashCommand("reset", fixture.Alice, fixture.General), Ct);
        var question = asked.Interaction.ShouldHaveRespondedWithMessage();

        var clicked = await bot.ExecuteAsync(discord.Interactions.Button(CommandModule.ConfirmButtonId, fixture.Bob, question.Id), Ct);

        clicked.Interaction.ShouldHaveResponded(InteractionCallbackType.ModifyMessage);
        var edited = clicked.Interaction.ShouldHaveRespondedWithMessage(m => m.Content == "Counters reset by bob.");
        Assert.Equal(question.Id, edited.Id);
        Assert.Empty(edited.Components);
    }
}
