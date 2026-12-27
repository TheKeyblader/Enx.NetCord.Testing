using Enx.NetCord.Testing;
using Xunit;

namespace SampleBot.Tests;

/// <summary>
/// What happens when a test describes a command invocation Discord would never send: a typo in the
/// command name, or an option that is missing or of the wrong type. The fake checks the request against
/// the commands the bot registered, so the mistake fails the test with a message that says what to fix,
/// instead of reaching the bot with an invocation that cannot exist. The check only applies when at least
/// one command is registered where the command is invoked; otherwise the command is ad hoc and only its
/// structure is checked.
/// </summary>
public sealed class MistakenCommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExecuteAsync_MistypedCommandName_ThrowsListingTheRegisteredCommands()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        // "pign" is a typo for "ping": no such command is registered, and the exception lists the ones that are.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("pign", harness.Alice, harness.General), Ct)
        );

        Assert.Contains("slash command '/pign'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("slash command '/ping'", exception.Message, StringComparison.Ordinal);

        // The request never reached the bot: it answered nothing.
        discord.Recorded.ShouldNotHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    [Fact]
    public async Task ExecuteAsync_RequiredOptionMissing_ThrowsNamingTheOption()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        // "/greet" requires its "user" option: Discord does not let a member submit the command without it.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("greet", harness.Alice, harness.General), Ct)
        );

        Assert.Contains("requires 'user' (a USER, required)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_OptionOfTheWrongType_ThrowsNamingTheRightBuilderMethod()
    {
        await using var harness = await SampleBotHarness.CreateAsync();
        var (discord, bot) = (harness.Discord, harness.Bot);

        // "user" is a USER option: filling it with a string is refused, and the message names the method to use instead.
        var request = discord.Interactions.SlashCommand("greet", harness.Alice, harness.General).WithString("user", "bob");
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.ExecuteAsync(request, Ct));

        Assert.Contains("option 'user'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("fill it with WithUser", exception.Message, StringComparison.Ordinal);
    }
}
