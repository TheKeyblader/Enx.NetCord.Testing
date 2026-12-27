using System.Globalization;
using System.Runtime.CompilerServices;
using Enx.NetCord.Testing.Assertions;
using NetCord;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Asserts on the snapshot of an interaction; nothing is read again from the fake.</summary>
/// <remarks>
/// An assertion reads the <see cref="InteractionResult"/> it receives at once and never waits: for work the handler does not await, take a
/// later snapshot first, with <see cref="FakeDiscordInteractions.WaitForAsync"/> or <see cref="FakeDiscordInteractions.GetResult"/>.
/// A successful assertion returns the observed value, which is the instance held by the snapshot, so that the test can go on with the
/// library of its choice. A failure is a <see cref="FakeDiscordAssertionException"/> that lists what the interaction did instead. A
/// predicate is a delegate called at most once per readable message; an exception it throws is the test's own and is not wrapped.
/// </remarks>
public static class InteractionResultAssertions
{
    /// <summary>Asserts that an initial response was accepted, of the given callback type if any.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <param name="type">The expected callback type, or <see langword="null"/> for any.</param>
    /// <returns>The accepted initial response.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No initial response was accepted, or it has another type.</exception>
    public static InteractionCallbackSnapshot ShouldHaveResponded(this InteractionResult result, InteractionCallbackType? type = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var callback = result.Callback;
        if (callback is not null && (type is null || callback.Type == type))
        {
            return callback;
        }

        var wanted = type is { } t ? $" with {InteractionAssertionMessage.TypeName(t)}" : string.Empty;
        throw Fail(result, $"have responded{wanted}, but {InteractionAssertionMessage.Absent(result)}.", NotesWhenNoResponse(result));
    }

    /// <summary>Asserts that no initial response was attempted: none accepted, none refused.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">An initial response was accepted or refused.</exception>
    public static void ShouldNotHaveResponded(this InteractionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Callback is { } callback)
        {
            throw Fail(result, $"have no initial response, but it responded with {InteractionAssertionMessage.TypeName(callback.Type)}.");
        }

        if (result.RejectedCallbacks.Count > 0)
        {
            var count = result.RejectedCallbacks.Count;
            var refused =
                count == 1 ? "1 attempt was refused" : string.Create(CultureInfo.InvariantCulture, $"{count} attempts were refused");
            throw Fail(result, $"have no initial response, but {refused}.");
        }
    }

    /// <summary>Asserts that the original response exists, is no longer loading and satisfies the predicate.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <param name="predicate">An optional condition on the message, called once; it is not called when there is no readable message.</param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The original response.</returns>
    /// <remarks>
    /// The type of the initial response is not checked: after a callback 6 or 7 the message is the one of the component, which Discord calls
    /// the original response. A test that cares about the type calls <see cref="ShouldHaveResponded"/> first.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">There is no original response, it is still loading, or it does not satisfy the predicate.</exception>
    public static RestMessage ShouldHaveRespondedWithMessage(
        this InteractionResult result,
        Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    )
    {
        ArgumentNullException.ThrowIfNull(result);

        var callback = result.Callback;
        var response = result.Response;
        var expected = $"have responded with a message{Where(predicate, predicateExpression)}, but ";

        if (callback is null)
        {
            throw Fail(result, $"{expected}{InteractionAssertionMessage.Absent(result)}.", InteractionNotes.Snapshot);
        }

        if (response is null)
        {
            var existed =
                callback.Type
                is InteractionCallbackType.Message
                    or InteractionCallbackType.DeferredMessage
                    or InteractionCallbackType.DeferredModifyMessage
                    or InteractionCallbackType.ModifyMessage;
            var reason = existed
                ? "the response message no longer exists (deleted, alone or with its channel)."
                : $"it responded with {InteractionAssertionMessage.TypeName(callback.Type)}, which creates no message.";
            throw Fail(result, expected + reason);
        }

        if (response.Flags.HasFlag(MessageFlags.Loading))
        {
            throw Fail(result, expected + "the deferred response is still loading.", InteractionNotes.Snapshot);
        }

        if (predicate is not null && !predicate(response))
        {
            throw Fail(result, expected + "the response message does not satisfy the predicate.");
        }

        return response;
    }

    /// <summary>Asserts that at least one followup satisfies the predicate.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <param name="predicate">An optional condition on each followup, called once per followup in creation order.</param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The followups that satisfy the predicate, in creation order; never empty.</returns>
    /// <remarks>
    /// The first followup after a deferred message response completes the original response instead of creating a message, as Discord does:
    /// it is not a followup here, and <see cref="ShouldHaveRespondedWithMessage"/> reads it.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No followup satisfies the predicate.</exception>
    public static IReadOnlyList<RestMessage> ShouldHaveFollowedUp(
        this InteractionResult result,
        Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    )
    {
        ArgumentNullException.ThrowIfNull(result);

        var (matches, marks) = ExamineFollowups(result, predicate);
        if (matches.Count == 0)
        {
            throw Fail(
                result,
                $"have at least one followup{Where(predicate, predicateExpression)}, but found none.",
                MissingFollowupNotes(result),
                predicate is null ? null : marks
            );
        }

        return matches;
    }

    /// <summary>Asserts that exactly one followup satisfies the predicate.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <param name="predicate">An optional condition on each followup, called once per followup in creation order.</param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The followup that satisfies the predicate.</returns>
    /// <remarks>See <see cref="ShouldHaveFollowedUp"/> for what is not a followup.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No followup, or more than one, satisfies the predicate.</exception>
    public static RestMessage ShouldHaveFollowedUpOnce(
        this InteractionResult result,
        Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    )
    {
        ArgumentNullException.ThrowIfNull(result);

        var (matches, marks) = ExamineFollowups(result, predicate);
        if (matches.Count == 1)
        {
            return matches[0];
        }

        var found = matches.Count == 0 ? "none" : matches.Count.ToString(CultureInfo.InvariantCulture);
        throw Fail(
            result,
            $"have exactly one followup{Where(predicate, predicateExpression)}, but found {found}.",
            matches.Count == 0 ? MissingFollowupNotes(result) : InteractionNotes.None,
            predicate is null ? null : marks
        );
    }

    /// <summary>Asserts that no followup satisfies the predicate.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <param name="predicate">An optional condition on each followup, called once per followup in creation order.</param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <remarks>See <see cref="ShouldHaveFollowedUp"/> for what is not a followup.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">At least one followup satisfies the predicate.</exception>
    public static void ShouldNotHaveFollowedUp(
        this InteractionResult result,
        Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    )
    {
        ArgumentNullException.ThrowIfNull(result);

        var (matches, marks) = ExamineFollowups(result, predicate);
        if (matches.Count != 0)
        {
            throw Fail(
                result,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"have no followup{Where(predicate, predicateExpression)}, but found {matches.Count}."
                ),
                InteractionNotes.None,
                predicate is null ? null : marks
            );
        }
    }

    /// <summary>Asserts that the initial response showed a modal, with the given custom ID if any.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <param name="customId">The expected custom ID, compared ordinally, or <see langword="null"/> for any modal.</param>
    /// <returns>The modal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No modal was shown, or its custom ID differs.</exception>
    public static InteractionModal ShouldHaveShownModal(this InteractionResult result, string? customId = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var expected = $"have shown a modal{(customId is null ? string.Empty : $" with custom ID '{customId}'")}, but ";
        if (result.Modal is not { } modal)
        {
            throw Fail(result, $"{expected}{InteractionAssertionMessage.Absent(result)}.", NotesWhenNoResponse(result));
        }

        if (customId is not null && !string.Equals(modal.CustomId, customId, StringComparison.Ordinal))
        {
            throw Fail(result, $"{expected}the modal shown has custom ID '{modal.CustomId}'.");
        }

        return modal;
    }

    /// <summary>Asserts that the initial response suggested at least one autocomplete choice.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <returns>The suggested choices; never empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The initial response is not an autocomplete response, or it has no choice.</exception>
    public static IReadOnlyList<ApplicationCommandOptionChoice> ShouldHaveSuggestedChoices(this InteractionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        const string Expected = "have suggested autocomplete choices, but ";
        if (result.AutocompleteChoices is not { } choices)
        {
            throw Fail(result, $"{Expected}{InteractionAssertionMessage.Absent(result)}.", NotesWhenNoResponse(result));
        }

        if (choices.Count == 0)
        {
            throw Fail(result, Expected + "it responded with an empty list of choices.");
        }

        return choices;
    }

    /// <summary>Asserts that at least one initial response attempt was refused, with the given Discord JSON error code if any.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <param name="errorCode">
    /// The expected Discord JSON error code, such as <c>10062</c>, or <see langword="null"/> for any refusal; <c>0</c> matches a refusal
    /// that carries no code, such as a rate limit.
    /// </param>
    /// <returns>The refused attempts that match, in the order the fake refused them; never empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No attempt was refused, or none with this code.</exception>
    public static IReadOnlyList<RejectedInteractionCallback> ShouldHaveRejectedCallback(
        this InteractionResult result,
        int? errorCode = null
    )
    {
        ArgumentNullException.ThrowIfNull(result);

        var matches = result.RejectedCallbacks.Where(r => errorCode is null || r.ErrorCode == errorCode).ToList();
        if (matches.Count == 0)
        {
            var wanted = errorCode is { } code ? string.Create(CultureInfo.InvariantCulture, $" with error code {code}") : string.Empty;
            throw Fail(result, $"have a rejected callback{wanted}, but found none.", InteractionNotes.Snapshot);
        }

        return matches;
    }

    /// <summary>Asserts that no initial response attempt was refused.</summary>
    /// <param name="result">The snapshot of the interaction.</param>
    /// <remarks>An HTTP bot is never told that an inline response was refused, so this assertion is how a test finds out.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">At least one attempt was refused.</exception>
    public static void ShouldNotHaveRejectedCallback(this InteractionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.RejectedCallbacks.Count > 0)
        {
            throw Fail(
                result,
                string.Create(CultureInfo.InvariantCulture, $"have no rejected callback, but found {result.RejectedCallbacks.Count}.")
            );
        }
    }

    private static string Where(Delegate? predicate, string? predicateExpression) =>
        predicate is null ? string.Empty : $" where {predicateExpression ?? "<predicate>"}";

    private static (List<RestMessage> Matches, FollowupMarks Marks) ExamineFollowups(
        InteractionResult result,
        Func<RestMessage, bool>? predicate
    )
    {
        var followups = result.Followups;
        var matches = new List<RestMessage>();
        var flags = new bool[followups.Count];
        for (var i = 0; i < followups.Count; i++)
        {
            if (predicate is null || predicate(followups[i]))
            {
                flags[i] = true;
                matches.Add(followups[i]);
            }
        }

        return (matches, new FollowupMarks(flags));
    }

    // The snapshot note, and the one on `defer` when the followup the test looks for may be the original response.
    private static InteractionNotes MissingFollowupNotes(InteractionResult result) =>
        result.Callback is { Type: InteractionCallbackType.DeferredMessage }
        && result.Response is { } response
        && !response.Flags.HasFlag(MessageFlags.Loading)
            ? InteractionNotes.Defer | InteractionNotes.Snapshot
            : InteractionNotes.Snapshot;

    private static InteractionNotes NotesWhenNoResponse(InteractionResult result) =>
        result.Callback is null ? InteractionNotes.Snapshot : InteractionNotes.None;

    private static FakeDiscordAssertionException Fail(
        InteractionResult result,
        string expectation,
        InteractionNotes notes = InteractionNotes.None,
        FollowupMarks? marks = null
    ) => new(InteractionAssertionMessage.Build(result, expectation, notes, marks));
}
