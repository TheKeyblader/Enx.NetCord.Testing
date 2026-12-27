using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Assertions.InteractionAssertionFixture;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>
/// The assertions on <see cref="InteractionResult"/> (M2-14B; ADR 0012, amendment 12B), driven by real interactions executed against the
/// fake and answered by the real NetCord client. The exact text of the messages is not a contract: these tests check its elements.
/// </summary>
public sealed class InteractionResultAssertionsTests
{
    private const string Parity = "harness:interaction-assertions";

    private static ModalProperties Modal(string customId) =>
        new(customId, "Why?", [new LabelProperties("Reason", new TextInputProperties("reason", TextInputStyle.Paragraph))]);

    private static InteractionMessageProperties Ephemeral(string content) => new() { Content = content, Flags = MessageFlags.Ephemeral };

    // --- ShouldHaveResponded --------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_AcceptedResponse_ReturnsTheCallbackOfTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var callback = result.ShouldHaveResponded();

        Assert.Same(result.Callback, callback);
        Assert.Equal(InteractionCallbackType.Message, callback.Type);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_SameType_ReturnsTheCallback()
    {
        await using var f = Create();
        var result = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct));

        Assert.Same(result.Callback, result.ShouldHaveResponded(InteractionCallbackType.DeferredMessage));
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_OtherType_FailsNamingBothTypes()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveResponded(InteractionCallbackType.Modal));

        Assert.Contains(
            $"Expected interaction {result.InteractionId} to have responded with Modal (9), but it responded with Message (4).",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_NoResponse_FailsAndAddsTheNoteOnTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveResponded());

        Assert.Contains("to have responded, but it has no initial response.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_ResponseAfterTheDeadline_CitesTheRefusalTheElapsedTimeAndTheAttachedRequest()
    {
        await using var f = Create();
        var token = string.Empty;
        var result = await f.RunAsync(async i =>
        {
            token = i.Token;
            f.Clock.Advance(TimeSpan.FromMilliseconds(3200));
            await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(InteractionCallback.Message("Pong!"), cancellationToken: Ct));
        });

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveResponded());

        Assert.Contains("but every attempt was refused (1).", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Message (4) via Rest -> 404 (10062) after 3.2 s", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            $"POST /interactions/{result.InteractionId}/[redacted]/callback -> 404 (10062)",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(token, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_AcceptedAfterAFirstRefusal_Succeeds()
    {
        await using var f = Create();
        var result = await f.RunAsync(async i =>
        {
            await Assert.ThrowsAsync<RestException>(() =>
                i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties()), cancellationToken: Ct)
            );
            await i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct);
        });

        Assert.Single(result.RejectedCallbacks);
        Assert.Same(result.Callback, result.ShouldHaveResponded());
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_InlineResponseOfAnHttpBot_ReturnsTheInlineCallback()
    {
        await using var f = Create();
        var result = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.Message("inline"), cancellationToken: Ct), Http);

        Assert.Equal(InteractionCallbackEntry.Inline, result.ShouldHaveResponded().Entry);
    }

    // --- ShouldNotHaveResponded -----------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public async Task ShouldNotHaveResponded_SilentBot_Succeeds()
    {
        await using var f = Create();
        var result = await f.RunAsync();

        result.ShouldNotHaveResponded();
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldNotHaveResponded_AcceptedResponse_Fails()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveResponded());

        Assert.Contains("to have no initial response, but it responded with Message (4).", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldNotHaveResponded_OnlyARefusedAttempt_FailsCitingTheRefusal()
    {
        await using var f = Create();
        var result = await f.RunAsync(i =>
            Assert.ThrowsAsync<RestException>(() =>
                i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties()), cancellationToken: Ct)
            )
        );

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveResponded());

        Assert.Contains("to have no initial response, but 1 attempt was refused.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Message (4) via Rest -> 400 (50006)", exception.Message, StringComparison.Ordinal);
    }

    // --- ShouldHaveRespondedWithMessage ---------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_Message_ReturnsTheResponseOfTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!");

        var message = result.ShouldHaveRespondedWithMessage();

        Assert.Same(result.Response, message);
        Assert.Equal("Pong!", message.Content);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_PredicateOnTheEphemeralFlag_ReturnsTheMessage()
    {
        await using var f = Create();
        var result = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.Message(Ephemeral("secret")), cancellationToken: Ct));

        var message = result.ShouldHaveRespondedWithMessage(m => m.Flags.HasFlag(MessageFlags.Ephemeral));

        Assert.Equal("secret", message.Content);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_PredicateFalse_FailsWithItsTextAndTheContent()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!");

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRespondedWithMessage(m => m.Content == "Nope"));

        Assert.Contains(
            "to have responded with a message where m => m.Content == \"Nope\", but the response message does not satisfy the predicate.",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("Response message: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Pong!", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_NoResponse_FailsWithTheNoteOnTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRespondedWithMessage());

        Assert.Contains("to have responded with a message, but it has no initial response.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_DeferredAndNotCompleted_FailsStillLoading()
    {
        await using var f = Create();
        var result = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct));

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRespondedWithMessage());

        Assert.Contains("but the deferred response is still loading.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("[loading]", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_DeferredThenCompletedByAFollowup_SucceedsAndTheFollowupAssertionExplainsWhy()
    {
        await using var f = Create();
        var result = await f.RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
            await i.SendFollowupMessageAsync("done", cancellationToken: Ct);
        });

        Assert.Equal("done", result.ShouldHaveRespondedWithMessage().Content);
        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFollowedUp());

        Assert.Contains("completes the original response instead of creating a message", exception.Message, StringComparison.Ordinal);
        Assert.Contains("ShouldHaveRespondedWithMessage", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_ModifyMessageOfAComponent_ReturnsTheComponentMessage()
    {
        await using var f = Create();
        var panel = await f.RunAsync(i =>
            i.SendResponseAsync(
                InteractionCallback.Message(
                    new InteractionMessageProperties
                    {
                        Content = "Panel",
                        Components = [new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])],
                    }
                ),
                cancellationToken: Ct
            )
        );
        var panelId = panel.ShouldHaveRespondedWithMessage().Id;

        var result = await f
            .Discord.Interactions.Button("confirm", f.Alice, panelId)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "Confirmed"), cancellationToken: Ct),
                cancellationToken: Ct
            );

        var message = result.ShouldHaveRespondedWithMessage(m => m.Content == "Confirmed");
        Assert.Equal(panelId, message.Id);
        result.ShouldHaveResponded(InteractionCallbackType.ModifyMessage);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_DeferredUpdateOfAComponent_ReturnsTheComponentMessage()
    {
        await using var f = Create();
        var panel = await f.RunAsync(i =>
            i.SendResponseAsync(
                InteractionCallback.Message(
                    new InteractionMessageProperties
                    {
                        Content = "Panel",
                        Components = [new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])],
                    }
                ),
                cancellationToken: Ct
            )
        );
        var panelId = panel.ShouldHaveRespondedWithMessage().Id;

        var result = await f
            .Discord.Interactions.Button("confirm", f.Alice, panelId)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct),
                cancellationToken: Ct
            );

        var message = result.ShouldHaveRespondedWithMessage(m => m.Content == "Panel");
        Assert.Equal(panelId, message.Id);
        Assert.Same(result.Response, message);
        result.ShouldHaveResponded(InteractionCallbackType.DeferredModifyMessage);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_Modal_FailsBecauseItCreatesNoMessage()
    {
        await using var f = Create();
        var result = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.Modal(Modal("why")), cancellationToken: Ct));

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRespondedWithMessage());

        Assert.Contains("but it responded with Modal (9), which creates no message.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_ResponseDeletedThroughTheRoute_FailsNoLongerExists()
    {
        await using var f = Create();
        var result = await f.RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.Message("bye"), cancellationToken: Ct);
            await i.DeleteResponseAsync(cancellationToken: Ct);
        });

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRespondedWithMessage());

        Assert.Contains(
            "the response message no longer exists (deleted, alone or with its channel).",
            exception.Message,
            StringComparison.Ordinal
        );
        result.ShouldHaveResponded();
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_PredicateThrows_PropagatesItsExceptionUntouched()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            result.ShouldHaveRespondedWithMessage(_ => throw new InvalidOperationException("from the test"))
        );

        Assert.Equal("from the test", exception.Message);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRespondedWithMessage_NoReadableMessage_NeverCallsThePredicate()
    {
        await using var f = Create();
        var silent = await f.RunAsync();
        var modal = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.Modal(Modal("why")), cancellationToken: Ct));
        var loading = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct));
        var calls = 0;
        bool Count(RestMessage _)
        {
            calls++;
            return true;
        }

        Assert.Throws<FakeDiscordAssertionException>(() => silent.ShouldHaveRespondedWithMessage(Count));
        Assert.Throws<FakeDiscordAssertionException>(() => modal.ShouldHaveRespondedWithMessage(Count));
        Assert.Throws<FakeDiscordAssertionException>(() => loading.ShouldHaveRespondedWithMessage(Count));

        Assert.Equal(0, calls);
    }

    // --- Followups ------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUp_NoPredicate_ReturnsEveryFollowupInCreationOrder()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", "one", "two", "three");

        var followups = result.ShouldHaveFollowedUp();

        Assert.Equal(["one", "two", "three"], followups.Select(m => m.Content));
        Assert.Same(result.Followups[0], followups[0]);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUp_Predicate_ReturnsTheMatchesInOrderAndCallsItOncePerFollowup()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", "a1", "b", "a2");
        var calls = new List<string>();

        var followups = result.ShouldHaveFollowedUp(m =>
        {
            calls.Add(m.Content);
            return m.Content.StartsWith('a');
        });

        Assert.Equal(["a1", "a2"], followups.Select(m => m.Content));
        Assert.Equal(["a1", "b", "a2"], calls);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUp_NoFollowup_FailsWithTheNoteOnTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFollowedUp());

        Assert.Contains("to have at least one followup, but found none.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Followups: none", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("completes the original response", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUp_PredicateRetainsNone_FailsAndMarksNoFollowup()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", "one", "two");

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFollowedUp(m => m.Content == "three"));

        Assert.Contains(
            "to have at least one followup where m => m.Content == \"three\", but found none.",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("Followups (2; * = match):", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("* #", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUpOnce_OneFollowup_ReturnsIt()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", "one", "two");

        var followup = result.ShouldHaveFollowedUpOnce(m => m.Content == "two");

        Assert.Same(result.Followups[1], followup);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUpOnce_NoFollowup_FailsFoundNone()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFollowedUpOnce());

        Assert.Contains("to have exactly one followup, but found none.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUpOnce_TwoMatches_FailsAndMarksTheMatchesWithAStar()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", "a1", "b", "a2");

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFollowedUpOnce(m => m.Content.StartsWith('a')));

        Assert.Contains("but found 2.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Followups (3; * = match):", exception.Message, StringComparison.Ordinal);
        var lines = exception.Message.Split('\n');
        Assert.Contains(lines, l => l.StartsWith("* #1 ", StringComparison.Ordinal) && l.Contains("a1", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("  #2 ", StringComparison.Ordinal) && l.Contains('b', StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("* #3 ", StringComparison.Ordinal) && l.Contains("a2", StringComparison.Ordinal));
        Assert.DoesNotContain("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldNotHaveFollowedUp_NoFollowupOrNoMatch_Succeeds()
    {
        await using var f = Create();
        var none = await f.RunWithMessageAsync();
        var some = await f.RunWithMessageAsync("Pong!", "one");

        none.ShouldNotHaveFollowedUp();
        some.ShouldNotHaveFollowedUp(m => m.Content == "two");
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldNotHaveFollowedUp_AFollowup_FailsWithTheCount()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", "one", "two");

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveFollowedUp());

        Assert.Contains("to have no followup, but found 2.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveFollowedUp_FollowupRefusedBeforeTheResponse_IsNoFollowupButItsRequestIsListed()
    {
        await using var f = Create();
        var result = await f.RunAsync(async i =>
        {
            await Assert.ThrowsAsync<RestException>(() => i.SendFollowupMessageAsync("too early", cancellationToken: Ct));
            await i.SendResponseAsync(InteractionCallback.Message("Pong!"), cancellationToken: Ct);
        });

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveFollowedUp());

        Assert.Contains("Followups: none", exception.Message, StringComparison.Ordinal);
        Assert.Contains("(10015)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("/[redacted] -> 404 (10015)  ", exception.Message, StringComparison.Ordinal);
        Assert.Contains("too early", exception.Message, StringComparison.Ordinal);
    }

    // --- ShouldHaveShownModal -------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveShownModal_AnyModalOrTheRightCustomId_ReturnsTheModalOfTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.Modal(Modal("why")), cancellationToken: Ct));

        Assert.Same(result.Modal, result.ShouldHaveShownModal());
        Assert.Same(result.Modal, result.ShouldHaveShownModal("why"));
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveShownModal_OtherCustomId_FailsAndCitesTheActualOne()
    {
        await using var f = Create();
        var result = await f.RunAsync(i => i.SendResponseAsync(InteractionCallback.Modal(Modal("why")), cancellationToken: Ct));

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveShownModal("WHY"));

        Assert.Contains(
            "to have shown a modal with custom ID 'WHY', but the modal shown has custom ID 'why'.",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("Modal: 'why' \"Why?\"", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveShownModal_NoModal_FailsWithWhatTheBotDidInstead()
    {
        await using var f = Create();
        var silent = await f.RunAsync();
        var message = await f.RunWithMessageAsync();

        var first = Assert.Throws<FakeDiscordAssertionException>(() => silent.ShouldHaveShownModal());
        var second = Assert.Throws<FakeDiscordAssertionException>(() => message.ShouldHaveShownModal());

        Assert.Contains("to have shown a modal, but it has no initial response.", first.Message, StringComparison.Ordinal);
        Assert.Contains("Interactions.WaitForAsync", first.Message, StringComparison.Ordinal);
        Assert.Contains("to have shown a modal, but it responded with Message (4).", second.Message, StringComparison.Ordinal);
    }

    // --- ShouldHaveSuggestedChoices -------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveSuggestedChoices_Choices_ReturnsThemInOrder()
    {
        await using var f = Create();
        var result = await f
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

        var choices = result.ShouldHaveSuggestedChoices();

        Assert.Equal(["harp", "horn"], choices.Select(c => c.Name));
        Assert.Same(result.AutocompleteChoices, choices);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveSuggestedChoices_EmptyList_Fails()
    {
        await using var f = Create();
        var result = await f
            .Discord.Interactions.SlashCommand("airhorn", f.Alice, f.Channel)
            .Autocomplete("variant", "h")
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Autocomplete([]), cancellationToken: Ct), cancellationToken: Ct);

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSuggestedChoices());

        Assert.Contains("but it responded with an empty list of choices.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Autocomplete choices: (0)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveSuggestedChoices_NotAnAutocompleteResponse_Fails()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveSuggestedChoices());

        Assert.Contains(
            "to have suggested autocomplete choices, but it responded with Message (4).",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    // --- Rejected callbacks ---------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRejectedCallback_AnyRefusalOrItsCode_ReturnsTheRefusalsOfTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunAsync(async i =>
        {
            await Assert.ThrowsAsync<RestException>(() =>
                i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties()), cancellationToken: Ct)
            );
            await i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct);
            await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(InteractionCallback.Message("again"), cancellationToken: Ct));
        });

        var all = result.ShouldHaveRejectedCallback();
        var already = result.ShouldHaveRejectedCallback(40060);

        Assert.Equal([50006, 40060], all.Select(r => r.ErrorCode));
        Assert.Same(result.RejectedCallbacks[0], all[0]);
        Assert.Same(result.RejectedCallbacks[1], Assert.Single(already));
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRejectedCallback_OtherCode_FailsListingTheActualRefusals()
    {
        await using var f = Create();
        var result = await f.RunAsync(i =>
            Assert.ThrowsAsync<RestException>(() =>
                i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties()), cancellationToken: Ct)
            )
        );

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRejectedCallback(10062));

        Assert.Contains("to have a rejected callback with error code 10062, but found none.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Rejected callbacks (1):", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Message (4) via Rest -> 400 (50006)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRejectedCallback_NoRefusal_FailsWithTheNoteOnTheSnapshot()
    {
        await using var f = Create();
        var result = await f.RunWithMessageAsync();

        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRejectedCallback());

        Assert.Contains("to have a rejected callback, but found none.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Rejected callbacks: none", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRejectedCallback_RateLimitWithoutCode_MatchesCodeZero()
    {
        await using var f = Create();
        using var rest = f.Discord.CreateRestClient();
        using var interception = f.Discord.Rest.Intercept(CallbackRoute, RestEffect.RateLimited(3));
        var once = new RestRequestProperties { RateLimitHandling = RestRateLimitHandling.NoRetry };

        var result = await f.RunAsync(i =>
            Assert.ThrowsAsync<RestRateLimitedException>(() =>
                rest.SendInteractionResponseAsync(
                    i.Id,
                    i.Token,
                    InteractionCallback.DeferredMessage(),
                    properties: once,
                    cancellationToken: Ct
                )
            )
        );

        var refused = Assert.Single(result.ShouldHaveRejectedCallback(0));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveRejectedCallback(10062));
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveRejectedCallback_InlineRefusalOfAnHttpBot_IsFoundEvenThoughTheBotWasNeverTold()
    {
        await using var f = Create();
        var result = await f.RunAsync(
            async i =>
                Assert.Null(
                    await i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties()), cancellationToken: Ct)
                ),
            Http
        );

        var refused = Assert.Single(result.ShouldHaveRejectedCallback(50006));

        Assert.Equal(InteractionCallbackEntry.Inline, refused.Entry);
        var exception = Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldNotHaveRejectedCallback());
        Assert.Contains("Message (4) via Inline -> 400 (50006)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldNotHaveRejectedCallback_NoRefusal_SucceedsAndRefusalFailsWithTheCount()
    {
        await using var f = Create();
        var clean = await f.RunWithMessageAsync();
        var refused = await f.RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct);
            await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(InteractionCallback.Message("again"), cancellationToken: Ct));
        });

        clean.ShouldNotHaveRejectedCallback();
        var exception = Assert.Throws<FakeDiscordAssertionException>(() => refused.ShouldNotHaveRejectedCallback());

        Assert.Contains("to have no rejected callback, but found 1.", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Interactions.WaitForAsync", exception.Message, StringComparison.Ordinal);
    }

    // --- Common rules ---------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(Parity)]
    public void EveryAssertion_NullSnapshot_ThrowsArgumentNullException()
    {
        InteractionResult none = null!;
        Action[] calls =
        [
            () => none.ShouldHaveResponded(),
            () => none.ShouldNotHaveResponded(),
            () => none.ShouldHaveRespondedWithMessage(),
            () => none.ShouldHaveFollowedUp(),
            () => none.ShouldHaveFollowedUpOnce(),
            () => none.ShouldNotHaveFollowedUp(),
            () => none.ShouldHaveShownModal(),
            () => none.ShouldHaveSuggestedChoices(),
            () => none.ShouldHaveRejectedCallback(),
            () => none.ShouldNotHaveRejectedCallback(),
        ];

        Assert.All(calls, call => Assert.Throws<ArgumentNullException>("result", call));
    }

    [Fact]
    [Parity(Parity)]
    public async Task ShouldHaveResponded_OlderSnapshotAfterALaterResponse_KeepsFailingWhileTheNextOneSucceeds()
    {
        await using var f = Create();
        Interaction kept = null!;
        var first = await f.RunAsync(i =>
        {
            kept = i;
            return Task.CompletedTask;
        });

        await kept.SendResponseAsync(InteractionCallback.Message("late"), cancellationToken: Ct);
        var next = f.Discord.Interactions.GetResult(first.InteractionId);

        Assert.Throws<FakeDiscordAssertionException>(() => first.ShouldHaveResponded());
        first.ShouldNotHaveResponded();
        Assert.Equal("late", next.ShouldHaveRespondedWithMessage().Content);
    }

    [Fact]
    [Parity(Parity)]
    public async Task EveryAssertion_AfterTheFakeIsDisposed_StillReadsTheSnapshot()
    {
        var f = Create();
        var result = await f.RunWithMessageAsync("Pong!", "one");

        await f.DisposeAsync();

        Assert.Equal("Pong!", result.ShouldHaveRespondedWithMessage().Content);
        Assert.Single(result.ShouldHaveFollowedUp());
        result.ShouldNotHaveRejectedCallback();
        Assert.Throws<FakeDiscordAssertionException>(() => result.ShouldHaveShownModal());
    }
}
