using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>
/// Reads the poll of a seeded message (<see cref="SeededMessageOptions.Poll"/>) with the reader of the REST routes, so a seeded poll has the
/// bounds of a sent one. NetCord writes a poll with its own serialization context only, which is internal: the public properties are written
/// here.
/// </summary>
internal static class SeedPolls
{
    /// <summary>Reads a poll. Every refusal is an <see cref="ArgumentException"/> named <c>options</c>; nothing is read from the state.</summary>
    /// <param name="poll">The poll, or <see langword="null"/>.</param>
    /// <returns>The validated poll, or <see langword="null"/> when there is none.</returns>
    /// <exception cref="ArgumentException">A part of the poll is <see langword="null"/>, or it is not one Discord accepts.</exception>
    internal static PollInput? Read(MessagePollProperties? poll)
    {
        if (poll is null)
        {
            return null;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            Write(writer, poll);
            writer.WriteEndObject();
        }

        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        var errors = new FormErrors();
        var input = PollValidation.ReadPoll(JsonElement.ParseValue(ref reader), errors);
        var refusals = errors.Flatten();
        if (refusals.Count > 0 || input is null)
        {
            throw Refuse(
                "The poll is not one Discord accepts: "
                    + string.Join("; ", refusals.Select(error => $"{error.Path}: {error.Code} ({error.Message})"))
            );
        }

        return input;
    }

    // The `poll` of a message creation (PollCreateRequest), from the properties the caller reads once here.
    private static void Write(Utf8JsonWriter writer, MessagePollProperties poll)
    {
        writer.WriteStartObject("poll");
        writer.WritePropertyName("question");
        Write(writer, poll.Question ?? throw Refuse("The poll of a seeded message needs a question."));
        writer.WriteStartArray("answers");
        foreach (var answer in poll.Answers ?? throw Refuse("The poll of a seeded message needs answers."))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("poll_media");
            Write(writer, answer?.PollMedia ?? throw Refuse("The answers of a seeded poll cannot contain null."));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (poll.DurationInHours is { } duration)
        {
            writer.WriteNumber("duration", duration);
        }

        writer.WriteBoolean("allow_multiselect", poll.AllowMultiselect);
        if (poll.LayoutType is { } layout)
        {
            writer.WriteNumber("layout_type", (int)layout);
        }

        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, MessagePollMediaProperties media)
    {
        writer.WriteStartObject();
        if (media.Text is { } text)
        {
            writer.WriteString("text", text);
        }

        if (media.Emoji is { } emoji)
        {
            writer.WriteStartObject("emoji");
            if (emoji.Id is { } id)
            {
                writer.WriteString("id", id.ToString(CultureInfo.InvariantCulture));
            }

            if (emoji.Name is { } name)
            {
                writer.WriteString("name", name);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static ArgumentException Refuse(string message) => new(message, "options");
}
