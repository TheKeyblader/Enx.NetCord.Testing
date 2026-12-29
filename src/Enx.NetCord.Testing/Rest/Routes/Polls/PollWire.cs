using System.Globalization;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Polls;

/// <summary>Projects the poll of a message into its wire DTO, for every path that shows a message.</summary>
internal static class PollWire
{
    /// <summary>
    /// Writes a poll: <c>results</c> holds one entry per answer with votes, in the order of the answers, and is final once the poll has ended.
    /// The clock is never read here: the end of a due poll is a commit of the state.
    /// </summary>
    /// <param name="poll">The poll of a message snapshot.</param>
    /// <returns>The DTO.</returns>
    public static PollResponse ToPoll(PollValue poll) =>
        new()
        {
            Question = new PollMediaResponse { Text = poll.Question },
            Answers =
            [
                .. poll.Answers.Select(answer => new PollAnswerResponse
                {
                    AnswerId = answer.AnswerId,
                    PollMedia = new PollMediaResponse
                    {
                        Text = answer.Text,
                        Emoji = answer.Emoji is { } emoji
                            ? new PollEmojiResponse
                            {
                                Id = emoji.Id?.ToString(CultureInfo.InvariantCulture),
                                Name = emoji.Name,
                                Animated = emoji.Animated,
                            }
                            : null,
                    },
                }),
            ],
            Expiry = poll.Expiry.ToString("O", CultureInfo.InvariantCulture),
            AllowMultiselect = poll.AllowMultiselect,
            LayoutType = poll.LayoutType,

            // The reader of a message is the bot, which cannot vote: me_voted is always false.
            Results = new PollResultsResponse
            {
                AnswerCounts =
                [
                    .. poll
                        .Answers.Zip(poll.Counts)
                        .Where(pair => pair.Second > 0)
                        .Select(pair => new PollResultsEntryResponse
                        {
                            Id = pair.First.AnswerId,
                            Count = pair.Second,
                            MeVoted = false,
                        }),
                ],
                IsFinalized = poll.Ended,
            },
        };
}
