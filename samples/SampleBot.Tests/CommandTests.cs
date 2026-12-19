using Enx.NetCord.Testing;
using NetCord.Services;
using Xunit;

namespace SampleBot.Tests;

/// <summary>The slash commands of the sample bot, run through the NetCord.Services harness.</summary>
public sealed class CommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ping_RepliesPong()
    {
        await using var fixture = await BotFixture.CreateAsync();
        var (discord, bot) = (fixture.Discord, fixture.Bot);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", fixture.Alice, fixture.General), Ct);

        Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
        result.Interaction.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    [Fact]
    public async Task Greet_MentionsTheUserItIsGiven()
    {
        await using var fixture = await BotFixture.CreateAsync();
        var (discord, bot) = (fixture.Discord, fixture.Bot);

        var request = discord.Interactions.SlashCommand("greet", fixture.Alice, fixture.General).WithUser("user", fixture.Bob);
        var result = await bot.ExecuteAsync(request, Ct);

        result.Interaction.ShouldHaveRespondedWithMessage(m => m.Content == $"Hello <@{fixture.Bob}>! — alice");
    }

    [Fact]
    public async Task Bot_RegistersItsCommandsAtStartup()
    {
        await using var fixture = await BotFixture.CreateAsync();

        fixture.Discord.Recorded.ShouldHaveRequestedOnce(
            "PUT /applications/{application_id}/commands",
            request => request.RequestBody?.GetRawText().Contains("\"greet\"") == true);
    }

    [Fact]
    public async Task Ping_AnswersThroughTheInteractionCallbackRoute()
    {
        await using var fixture = await BotFixture.CreateAsync();
        var (discord, bot) = (fixture.Discord, fixture.Bot);

        await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", fixture.Alice, fixture.General), Ct);

        discord.Recorded.ShouldHaveRequestedOnce("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }
}
