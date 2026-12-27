using System.Globalization;
using System.Runtime.CompilerServices;
using Enx.NetCord.Testing.Assertions;
using NetCord.Gateway;

namespace Enx.NetCord.Testing;

/// <summary>Asserts on recorded Gateway frames, such as <see cref="DiscordRecording.GatewayFrames"/> or a slice of them.</summary>
/// <remarks>
/// <para>
/// A frame is something the fake wrote or received, not something a client read: a dispatch counts as soon as it is written. Assertions check the
/// sequence they are given at once and never wait: await <see cref="FakeDiscordGateway.FlushAsync"/>, then take the snapshot.
/// </para>
/// <para>
/// A dispatch sent again by a RESUME is one more frame, and each session that receives an event gets its own: filter on
/// <see cref="RecordedGatewayFrame.IsReplay"/> or <see cref="RecordedGatewayFrame.SessionId"/>, in the predicate or on the sequence.
/// </para>
/// </remarks>
public static class RecordedGatewayFrameAssertions
{
    /// <summary>Asserts that at least one dispatch of the event, satisfying the predicate, was written to a client.</summary>
    /// <param name="frames">Recorded frames, such as <see cref="DiscordRecording.GatewayFrames"/> or a slice of them; enumerated once.</param>
    /// <param name="eventName">The event name Discord sends in <c>t</c>, such as <c>MESSAGE_CREATE</c>, compared ordinally.</param>
    /// <param name="predicate">
    /// An optional filter applied to the dispatches of the event. Their <see cref="RecordedGatewayFrame.Data"/> is <see langword="null"/> when a
    /// property name of the payload is not valid Unicode text.
    /// </param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The matching frames in sequence order; never empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> or <paramref name="eventName"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No dispatch matches.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="eventName"/> is not in upper snake case; checked before the sequence is enumerated.
    /// </exception>
    /// <exception cref="ArgumentException">The sequence has a <see langword="null"/> element.</exception>
    public static IReadOnlyList<RecordedGatewayFrame> ShouldHaveDispatched(
        this IEnumerable<RecordedGatewayFrame> frames,
        string eventName,
        Func<RecordedGatewayFrame, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    ) => AtLeastOne(frames, DispatchTarget(frames, eventName), predicate, predicateExpression);

    /// <summary>Asserts that exactly one dispatch of the event, satisfying the predicate, was written to a client.</summary>
    /// <param name="frames">Recorded frames, such as <see cref="DiscordRecording.GatewayFrames"/> or a slice of them; enumerated once.</param>
    /// <param name="eventName">The event name Discord sends in <c>t</c>, such as <c>MESSAGE_CREATE</c>, compared ordinally.</param>
    /// <param name="predicate">
    /// An optional filter applied to the dispatches of the event. Their <see cref="RecordedGatewayFrame.Data"/> is <see langword="null"/> when a
    /// property name of the payload is not valid Unicode text.
    /// </param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The matching frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> or <paramref name="eventName"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No dispatch, or more than one, matches.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="eventName"/> is not in upper snake case; checked before the sequence is enumerated.
    /// </exception>
    /// <exception cref="ArgumentException">The sequence has a <see langword="null"/> element.</exception>
    public static RecordedGatewayFrame ShouldHaveDispatchedOnce(
        this IEnumerable<RecordedGatewayFrame> frames,
        string eventName,
        Func<RecordedGatewayFrame, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    ) => ExactlyOne(frames, DispatchTarget(frames, eventName), predicate, predicateExpression);

    /// <summary>Asserts that no dispatch of the event, satisfying the predicate, was written to a client.</summary>
    /// <param name="frames">Recorded frames, such as <see cref="DiscordRecording.GatewayFrames"/> or a slice of them; enumerated once.</param>
    /// <param name="eventName">
    /// The event name Discord sends in <c>t</c>, such as <c>MESSAGE_CREATE</c>, compared ordinally. A well-formed but misspelled name matches
    /// nothing, so the assertion succeeds.
    /// </param>
    /// <param name="predicate">
    /// An optional filter applied to the dispatches of the event. Their <see cref="RecordedGatewayFrame.Data"/> is <see langword="null"/> when a
    /// property name of the payload is not valid Unicode text.
    /// </param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> or <paramref name="eventName"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">At least one dispatch matches.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="eventName"/> is not in upper snake case; checked before the sequence is enumerated.
    /// </exception>
    /// <exception cref="ArgumentException">The sequence has a <see langword="null"/> element.</exception>
    public static void ShouldNotHaveDispatched(
        this IEnumerable<RecordedGatewayFrame> frames,
        string eventName,
        Func<RecordedGatewayFrame, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    ) => None(frames, DispatchTarget(frames, eventName), predicate, predicateExpression);

    /// <summary>Asserts that a client sent at least one frame of the opcode that satisfies the predicate.</summary>
    /// <param name="frames">Recorded frames, such as <see cref="DiscordRecording.GatewayFrames"/> or a slice of them; enumerated once.</param>
    /// <param name="opcode">An opcode a client can send, such as <see cref="GatewayOpcode.RequestGuildUsers"/>.</param>
    /// <param name="predicate">
    /// An optional filter applied to the frames of the opcode that a client sent. Their <see cref="RecordedGatewayFrame.Data"/> is
    /// <see langword="null"/> for a message without <c>d</c>, or with a property name that is not valid Unicode text. NetCord writes the IDs of
    /// its commands as JSON numbers.
    /// </param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The matching frames in sequence order; never empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No frame matches.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="opcode"/> is one only Discord sends; checked before the sequence is enumerated.
    /// </exception>
    /// <exception cref="ArgumentException">The sequence has a <see langword="null"/> element.</exception>
    public static IReadOnlyList<RecordedGatewayFrame> ShouldHaveSent(
        this IEnumerable<RecordedGatewayFrame> frames,
        GatewayOpcode opcode,
        Func<RecordedGatewayFrame, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    ) => AtLeastOne(frames, SentTarget(frames, opcode), predicate, predicateExpression);

    /// <summary>Asserts that a client sent exactly one frame of the opcode that satisfies the predicate.</summary>
    /// <param name="frames">Recorded frames, such as <see cref="DiscordRecording.GatewayFrames"/> or a slice of them; enumerated once.</param>
    /// <param name="opcode">An opcode a client can send, such as <see cref="GatewayOpcode.RequestGuildUsers"/>.</param>
    /// <param name="predicate">
    /// An optional filter applied to the frames of the opcode that a client sent. Their <see cref="RecordedGatewayFrame.Data"/> is
    /// <see langword="null"/> for a message without <c>d</c>, or with a property name that is not valid Unicode text. NetCord writes the IDs of
    /// its commands as JSON numbers.
    /// </param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The matching frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">No frame, or more than one, matches.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="opcode"/> is one only Discord sends; checked before the sequence is enumerated.
    /// </exception>
    /// <exception cref="ArgumentException">The sequence has a <see langword="null"/> element.</exception>
    public static RecordedGatewayFrame ShouldHaveSentOnce(
        this IEnumerable<RecordedGatewayFrame> frames,
        GatewayOpcode opcode,
        Func<RecordedGatewayFrame, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    ) => ExactlyOne(frames, SentTarget(frames, opcode), predicate, predicateExpression);

    /// <summary>Asserts that a client sent no frame of the opcode that satisfies the predicate.</summary>
    /// <param name="frames">Recorded frames, such as <see cref="DiscordRecording.GatewayFrames"/> or a slice of them; enumerated once.</param>
    /// <param name="opcode">An opcode a client can send, such as <see cref="GatewayOpcode.Resume"/>.</param>
    /// <param name="predicate">
    /// An optional filter applied to the frames of the opcode that a client sent. Their <see cref="RecordedGatewayFrame.Data"/> is
    /// <see langword="null"/> for a message without <c>d</c>, or with a property name that is not valid Unicode text. NetCord writes the IDs of
    /// its commands as JSON numbers.
    /// </param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">At least one frame matches.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="opcode"/> is one only Discord sends; checked before the sequence is enumerated.
    /// </exception>
    /// <exception cref="ArgumentException">The sequence has a <see langword="null"/> element.</exception>
    public static void ShouldNotHaveSent(
        this IEnumerable<RecordedGatewayFrame> frames,
        GatewayOpcode opcode,
        Func<RecordedGatewayFrame, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    ) => None(frames, SentTarget(frames, opcode), predicate, predicateExpression);

    // Order of checks: null arguments, event name or opcode, then enumeration, so that a wrong call consumes nothing.
    private static GatewayFrameTarget DispatchTarget(IEnumerable<RecordedGatewayFrame> frames, string eventName)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(eventName);

        if (!IsEventName(eventName))
        {
            throw new ArgumentException(
                $"The event name '{eventName}' is not valid: write the name Discord sends in the `t` field, in upper snake case, such as MESSAGE_CREATE.",
                nameof(eventName)
            );
        }

        return GatewayFrameTarget.Dispatched(eventName);
    }

    private static GatewayFrameTarget SentTarget(IEnumerable<RecordedGatewayFrame> frames, GatewayOpcode opcode)
    {
        ArgumentNullException.ThrowIfNull(frames);

        var advice = opcode switch
        {
            GatewayOpcode.Dispatch => " To assert on an event the bot was sent, use ShouldHaveDispatched.",
            GatewayOpcode.Reconnect =>
                " To assert that the bot did not reconnect, use ShouldHaveSentOnce(GatewayOpcode.Identify) and ShouldNotHaveSent(GatewayOpcode.Resume).",
            GatewayOpcode.InvalidSession or GatewayOpcode.Hello or GatewayOpcode.HeartbeatACK => string.Empty,
            _ => null,
        };

        if (advice is not null)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The opcode {GatewayFrameAssertionMessage.Name(opcode)} is sent by Discord, never by a client, so no frame from a client can match it.{advice}"
                ),
                nameof(opcode)
            );
        }

        return GatewayFrameTarget.Sent(opcode);
    }

    private static bool IsEventName(string name) =>
        name.Length > 0
        && char.IsAsciiLetterUpper(name[0])
        && name.All(static c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

    private static IReadOnlyList<RecordedGatewayFrame> AtLeastOne(
        IEnumerable<RecordedGatewayFrame> frames,
        GatewayFrameTarget target,
        Func<RecordedGatewayFrame, bool>? predicate,
        string? predicateExpression
    )
    {
        var examination = Examine(frames, target, predicate);
        if (examination.Matches.Count == 0)
        {
            throw Fail(target, RequestExpectation.AtLeastOne, predicate, predicateExpression, examination);
        }

        return examination.Matches;
    }

    private static RecordedGatewayFrame ExactlyOne(
        IEnumerable<RecordedGatewayFrame> frames,
        GatewayFrameTarget target,
        Func<RecordedGatewayFrame, bool>? predicate,
        string? predicateExpression
    )
    {
        var examination = Examine(frames, target, predicate);
        if (examination.Matches.Count != 1)
        {
            throw Fail(target, RequestExpectation.ExactlyOne, predicate, predicateExpression, examination);
        }

        return examination.Matches[0];
    }

    private static void None(
        IEnumerable<RecordedGatewayFrame> frames,
        GatewayFrameTarget target,
        Func<RecordedGatewayFrame, bool>? predicate,
        string? predicateExpression
    )
    {
        var examination = Examine(frames, target, predicate);
        if (examination.Matches.Count != 0)
        {
            throw Fail(target, RequestExpectation.None, predicate, predicateExpression, examination);
        }
    }

    private static Examination Examine(
        IEnumerable<RecordedGatewayFrame> frames,
        GatewayFrameTarget target,
        Func<RecordedGatewayFrame, bool>? predicate
    )
    {
        var examined = new List<RecordedGatewayFrame>();
        var isMatch = new List<bool>();
        var matches = new List<RecordedGatewayFrame>();
        foreach (var frame in frames)
        {
            if (frame is null)
            {
                throw new ArgumentException("The sequence contains a null element.", nameof(frames));
            }

            // The predicate only sees the candidates, once each, in order.
            var matched = target.IsCandidate(frame) && (predicate is null || predicate(frame));
            examined.Add(frame);
            isMatch.Add(matched);
            if (matched)
            {
                matches.Add(frame);
            }
        }

        return new Examination(examined, isMatch, matches);
    }

    private static FakeDiscordAssertionException Fail(
        GatewayFrameTarget target,
        RequestExpectation expectation,
        Func<RecordedGatewayFrame, bool>? predicate,
        string? predicateExpression,
        Examination examination
    )
    {
        var predicateText = predicate is null ? null : predicateExpression ?? "<predicate>";
        return new FakeDiscordAssertionException(
            GatewayFrameAssertionMessage.Build(target, expectation, predicateText, examination.Examined, examination.IsMatch)
        );
    }

    private sealed record Examination(List<RecordedGatewayFrame> Examined, List<bool> IsMatch, List<RecordedGatewayFrame> Matches);
}
