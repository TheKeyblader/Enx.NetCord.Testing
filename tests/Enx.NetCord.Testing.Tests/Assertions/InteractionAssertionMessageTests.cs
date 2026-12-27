using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Assertions.InteractionAssertionFixture;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>The exact text is not a contract: these tests check the elements of ADR 0012, amendment 12B.</summary>
public sealed class InteractionAssertionMessageTests
{
    private const string Parity = "harness:interaction-assertions";

    [Fact]
    [Parity(Parity)]
    public async Task Build_AnyFailure_HasTheSentenceThenTheSevenHeadingsInOrder()
    {
        await using var f = Create();
        var result = await f.RunAsync(async i =>
        {
            await i.SendResponseAsync(
                InteractionCallback.Message(new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral }),
                cancellationToken: Ct
            );
            await i.SendFollowupMessageAsync("one", cancellationToken: Ct);
            await i.SendFollowupMessageAsync("two", cancellationToken: Ct);
        });

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveShownModal());

        var lines = exception.Message.Split('\n');
        Assert.Equal($"Expected interaction {result.InteractionId} to have shown a modal, but it responded with Message (4).", lines[0]);
        Assert.Equal(string.Empty, lines[1]);
        string[] headings =
        [
            "Initial response: Message (4), ephemeral, via Rest",
            "Rejected callbacks: none",
            "Response message: ",
            "Followups (2):",
            "Modal: none",
            "Autocomplete choices: none",
            "Requests attached to the interaction (3):",
        ];
        var position = 2;
        foreach (var heading in headings)
        {
            position = Array.FindIndex(lines, position, l => l.StartsWith(heading, StringComparison.Ordinal));
            Assert.True(position >= 0, $"Missing heading '{heading}' in order.");
        }

        Assert.Contains("[ephemeral]  secret", exception.Message, StringComparison.Ordinal);
        Assert.Contains(lines, l => l.StartsWith("  #1 ", StringComparison.Ordinal) && l.Contains("one", StringComparison.Ordinal));
        Assert.Contains(
            $"  #1 POST /interactions/{result.InteractionId}/[redacted]/callback -> 204",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task Build_EphemeralDeferredInlineResponse_ShowsTheFlagsOfTheResponseAndTheEntry()
    {
        await using var f = Create();
        var result = await f.RunAsync(
            i => i.SendResponseAsync(InteractionCallback.DeferredMessage(MessageFlags.Ephemeral), cancellationToken: Ct),
            Http
        );

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveShownModal());

        Assert.Contains(
            "Initial response: DeferredMessage (5), deferred, ephemeral, via Inline",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("Response message: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("[ephemeral] [loading]", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task Build_RefusalsAndAutocompleteChoices_ShowTheirLines()
    {
        await using var f = Create();
        var refused = await f.RunAsync(async i =>
        {
            f.Clock.Advance(TimeSpan.FromSeconds(3));
            await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(InteractionCallback.Message("late"), cancellationToken: Ct));
        });
        var suggested = await f
            .Discord.Interactions.SlashCommand("airhorn", f.Alice, f.Channel)
            .Autocomplete("variant", "h")
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Autocomplete([
                            new ApplicationCommandOptionChoiceProperties("harp", "v1"),
                            new ApplicationCommandOptionChoiceProperties("horn", "v2"),
                        ]),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        var first = Assert.Throws<FakeDiscordAssertionException>(() => refused.ShouldHaveShownModal());
        var second = Assert.Throws<FakeDiscordAssertionException>(() => suggested.ShouldHaveShownModal());

        Assert.Contains("Rejected callbacks (1):", first.Message, StringComparison.Ordinal);
        Assert.Contains("  #1 Message (4) via Rest -> 404 (10062) after 3 s", first.Message, StringComparison.Ordinal);
        Assert.Contains("Autocomplete choices: (2): \"harp\", \"horn\"", second.Message, StringComparison.Ordinal);
        Assert.Contains("Initial response: Autocomplete (8), via Rest", second.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task Build_RequestsAttachedToTheInteraction_ShowTheBodyOfErrorResponsesOnly()
    {
        await using var f = Create();
        var result = await f.RunAsync(async i =>
        {
            await Assert.ThrowsAsync<RestException>(() => i.SendFollowupMessageAsync("too early", cancellationToken: Ct));
            await i.SendResponseAsync(InteractionCallback.Message("visible"), cancellationToken: Ct);
        });

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveShownModal());

        var lines = exception.Message.Split('\n');
        var error = Assert.Single(lines, l => l.Contains("-> 404 (10015)", StringComparison.Ordinal));
        var accepted = Assert.Single(lines, l => l.Contains("/callback -> 204", StringComparison.Ordinal));
        Assert.Contains("too early", error, StringComparison.Ordinal);
        Assert.DoesNotContain("visible", accepted, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task Build_MoreThanTenFollowups_CapsTheLinesAndSaysHowManyAreLeft()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", [.. Enumerable.Range(1, 11).Select(n => $"followup {n}")]);

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveFollowedUp());

        Assert.Contains("to have no followup, but found 11.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Followups (11):", exception.Message, StringComparison.Ordinal);
        var lines = exception.Message.Split('\n');
        Assert.Contains("followup 10", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("followup 11", exception.Message, StringComparison.Ordinal);
        Assert.Contains(lines, l => l == "  … and 1 more");
        Assert.Contains(lines, l => l == "  … and 2 more");
    }

    [Fact]
    [Parity(Parity)]
    public async Task Build_AnyFailure_NeverContainsTheTokenOfTheInteraction()
    {
        await using var f = Create();
        var token = string.Empty;
        var result = await f.RunAsync(async i =>
        {
            token = i.Token;
            await i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct);
            await i.SendFollowupMessageAsync("one", cancellationToken: Ct);
            await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(InteractionCallback.Message("again"), cancellationToken: Ct));
        });

        var messages = new[]
        {
            Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveResponded()).Message,
            Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveShownModal()).Message,
            Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveFollowedUp()).Message,
            Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveRejectedCallback()).Message,
        };

        Assert.NotEmpty(token);
        Assert.All(messages, m => Assert.DoesNotContain(token, m, StringComparison.Ordinal));
        Assert.All(messages, m => Assert.Contains("[redacted]", m, StringComparison.Ordinal));
    }
}
