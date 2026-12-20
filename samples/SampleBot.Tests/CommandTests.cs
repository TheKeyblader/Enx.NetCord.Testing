using Enx.NetCord.Testing;
using Xunit;

namespace SampleBot.Tests;

/// <summary>The slash commands of the sample bot, run through the NetCord.Services harness.</summary>
public sealed class CommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ping_AnyMember_RepliesPong()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", harness.Alice, harness.General), Ct);

        // The command ran to its end (NetCord's verdict), then what the bot answered is asserted on the interaction it hands back.
        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    [Fact]
    public async Task Greet_UserOption_MentionsTheUser()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        var request = discord.Interactions.SlashCommand("greet", harness.Alice, harness.General).WithUser("user", harness.Bob);
        var result = await bot.ExecuteAsync(request, Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == $"Hello <@{harness.Bob}>! — alice");
    }

    [Fact]
    public async Task BuildAsync_Startup_RegistersTheCommands()
    {
        await using var harness = await SampleBotHarness.CreateAsync();

        harness.Discord.Recorded.ShouldHaveRequestedOnce(
            "PUT /applications/{application_id}/commands",
            request => request.RequestBody?.EnumerateArray().Any(c => c.GetProperty("name").GetString() == "greet") == true);
    }

    [Fact]
    public async Task Ping_Executed_AnswersThroughTheCallbackRoute()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", harness.Alice, harness.General), Ct);

        discord.Recorded.ShouldHaveRequestedOnce("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }
}
