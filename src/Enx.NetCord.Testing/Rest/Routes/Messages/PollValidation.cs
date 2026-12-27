using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Messages;

/// <summary>
/// Structural validation of the <c>poll</c> of a new message (<c>PollCreateRequest</c> in the spec): the question, 1 to 10 answers, the duration
/// in hours and the layout. No state is read; the state gives the answers their IDs and the poll its expiry.
/// </summary>
internal static class PollValidation
{
    internal const int MaxAnswers = 10;
    internal const int MaxQuestionLength = 300;

    /// <summary>The longest answer text: the docs (<c>poll.mdx</c>) say 55 where the spec's shared <c>PollMedia</c> schema says 300; the docs are followed.</summary>
    internal const int MaxAnswerLength = 55;

    internal const int MinDurationHours = 1;
    internal const int MaxDurationHours = 768;
    internal const int DefaultDurationHours = 24;
    internal const int DefaultLayout = 1;
    internal const int MaxEmojiNameLength = 32;

    private static readonly int[] Layouts = [DefaultLayout];

    /// <summary>Reads the <c>poll</c> property of a message being created.</summary>
    /// <param name="root">The message object.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The poll, or <see langword="null"/> when absent, <c>null</c> or invalid (an error was then added).</returns>
    public static PollInput? ReadPoll(JsonElement root, FormErrors errors)
    {
        if (!FormValidation.TryReadObject(root, "poll", errors, out var poll))
        {
            return null;
        }

        var scope = errors.Scope("poll");
        var question = ReadQuestion(poll, scope);
        var answers = ReadAnswers(poll, scope);
        var duration = FormValidation.ReadOptionalInteger(poll, "duration", MinDurationHours, MaxDurationHours, scope);
        var multiselect = FormValidation.ReadOptionalBoolean(poll, "allow_multiselect", scope);
        var layout = FormValidation.ReadEnumeration(poll, "layout_type", Layouts, scope);

        if (!scope.IsEmpty || question is null || answers is null)
        {
            return null;
        }

        return new PollInput(question, answers, duration ?? DefaultDurationHours, multiselect ?? false, layout ?? DefaultLayout);
    }

    private static string? ReadQuestion(JsonElement poll, FormErrors errors)
    {
        if (!poll.TryGetProperty("question", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "question");
            return null;
        }

        if (!FormValidation.TryReadObject(poll, "question", errors, out var question))
        {
            return null;
        }

        // Only the text is supported (poll.mdx): an emoji of the question is read and ignored.
        var scope = errors.Scope("question");
        var text = FormValidation.ReadNullableString(question, "text", scope, out _);
        if (text is null)
        {
            if (scope.IsEmpty)
            {
                FormValidation.AddRequired(scope, "text");
            }

            return null;
        }

        return FormValidation.CheckLength(text, "text", 1, MaxQuestionLength, scope) ? text : null;
    }

    private static List<PollAnswerInput>? ReadAnswers(JsonElement poll, FormErrors errors)
    {
        if (!poll.TryGetProperty("answers", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "answers");
            return null;
        }

        if (!FormValidation.TryReadArray(poll, "answers", errors, out var array))
        {
            return null;
        }

        var count = array.GetArrayLength();
        if (count is < 1 or > MaxAnswers)
        {
            errors.Add(
                "answers",
                "BASE_TYPE_BAD_LENGTH",
                $"Must be between 1 and {MaxAnswers.ToString(CultureInfo.InvariantCulture)} in length."
            );
            return null;
        }

        var answers = new List<PollAnswerInput>(count);
        var valid = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"answers.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            var answer = ReadAnswer(item, path, errors);
            if (answer is null)
            {
                valid = false;
            }
            else
            {
                answers.Add(answer);
            }
        }

        return valid ? answers : null;
    }

    private static PollAnswerInput? ReadAnswer(JsonElement item, string path, FormErrors errors)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            errors.Add(path, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
            return null;
        }

        var scope = errors.Scope(path);
        if (!item.TryGetProperty("poll_media", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(scope, "poll_media");
            return null;
        }

        if (!FormValidation.TryReadObject(item, "poll_media", scope, out var media))
        {
            return null;
        }

        var mediaScope = scope.Scope("poll_media");
        var text = FormValidation.ReadNullableString(media, "text", mediaScope, out _);
        if (text is not null)
        {
            FormValidation.CheckLength(text, "text", 1, MaxAnswerLength, mediaScope);
        }

        var emoji = ReadEmoji(media, mediaScope);
        if (!mediaScope.IsEmpty)
        {
            return null;
        }

        if (text is null && emoji is null)
        {
            // An answer shows a text, an emoji or both; one with neither (an empty emoji object included) shows nothing (hypothesis, UR-104).
            FormValidation.AddRequired(mediaScope, "text");
            return null;
        }

        return new PollAnswerInput(text, emoji);
    }

    // `id` for a custom emoji, `name` for a default one; neither is looked up (emojis of a guild are not modeled before M4-REST-04).
    // An object with neither (`{}`, or both null) is no emoji: the caller then judges the answer as one without an emoji.
    private static PollEmojiValue? ReadEmoji(JsonElement media, FormErrors errors)
    {
        if (!FormValidation.TryReadObject(media, "emoji", errors, out var emoji))
        {
            return null;
        }

        var scope = errors.Scope("emoji");
        ulong? id = null;
        if (
            emoji.TryGetProperty("id", out var idElement)
            && idElement.ValueKind != JsonValueKind.Null
            && FormValidation.TryReadSnowflake(idElement, "id", scope, out var parsed)
        )
        {
            id = parsed;
        }

        var name = FormValidation.ReadNullableString(emoji, "name", scope, out _);
        if (name is not null)
        {
            FormValidation.CheckMaxLength(name, "name", MaxEmojiNameLength, scope);
        }

        var animated = FormValidation.ReadOptionalBoolean(emoji, "animated", scope) ?? false;
        return scope.IsEmpty && (id is not null || name is not null) ? new PollEmojiValue(id, name, animated) : null;
    }
}
