using System.Buffers;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>
/// Reads the components of a seeded message (<see cref="SeededMessageOptions.Components"/>): NetCord writes them with its own
/// <c>WriteTo</c>, then the reader every REST route uses judges and normalizes them, so a seeded message holds only a structure the bot could
/// have sent.
/// </summary>
internal static class SeedComponents
{
    /// <summary>
    /// Reads the components and the flags of a seeded message. Every refusal is an <see cref="ArgumentException"/> named <c>options</c>, raised
    /// before anything is written; nothing is read from the state.
    /// </summary>
    /// <param name="fake">The fake, for the ID of the bot.</param>
    /// <param name="content">The content of the message.</param>
    /// <param name="authorId">The author of the message.</param>
    /// <param name="options">The options, or <see langword="null"/>.</param>
    /// <returns>The normalized components (<c>[]</c> when none) and the message flags (<c>IS_COMPONENTS_V2</c> or <c>0</c>).</returns>
    /// <exception cref="ArgumentException">
    /// A component is <see langword="null"/>, NetCord cannot write the components, <see cref="SeededMessageOptions.ComponentsV2"/> is set with a
    /// content or without components, the author is not the bot, or the structure is not one Discord accepts.
    /// </exception>
    internal static (JsonElement Components, int Flags) Read(
        FakeDiscord fake,
        string content,
        ulong authorId,
        SeededMessageOptions? options
    )
    {
        if (options is null || (options.Components is null && !options.ComponentsV2))
        {
            return (MessageComponents.Empty, 0);
        }

        var components = new List<IMessageComponentProperties>();
        foreach (var component in options.Components ?? [])
        {
            components.Add(component ?? throw Refuse("The components of a seeded message cannot contain null."));
        }

        if (options.ComponentsV2)
        {
            if (components.Count == 0)
            {
                throw Refuse("A Components V2 message shows only its components: ComponentsV2 needs at least one component.");
            }

            if (content.Length > 0)
            {
                throw Refuse("A Components V2 message has no content: pass an empty content and use a text display component.");
            }
        }

        if (components.Count == 0)
        {
            return (MessageComponents.Empty, 0);
        }

        if (authorId != fake.ApplicationId)
        {
            throw Refuse(
                $"Only the bot ({fake.ApplicationId}) sends components: user {authorId} cannot author a seeded message that has some."
            );
        }

        var flags = options.ComponentsV2 ? MessageComponents.ComponentsV2Flag : 0;
        var root = Write(components);
        var errors = new FormErrors();
        var normalized = ComponentValidation.ReadMessageComponents(
            root,
            "components",
            ComponentValidation.ModeOf(flags, creating: true),
            errors,
            out _
        );
        var refusals = errors.Flatten();
        if (refusals.Count > 0 || normalized is not { } result)
        {
            throw Refuse(
                "The components are not a structure Discord accepts: "
                    + string.Join("; ", refusals.Select(error => $"{error.Path}: {error.Code} ({error.Message})"))
            );
        }

        return (result, flags);
    }

    // Writes {"components":[…]} with the WriteTo of each component (NetCord's own source-generated context) and reads it back as a detached value.
    private static JsonElement Write(List<IMessageComponentProperties> components)
    {
        try
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteStartArray("components");
                foreach (var component in components)
                {
                    component.WriteTo(writer);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            var reader = new Utf8JsonReader(buffer.WrittenSpan);
            return JsonElement.ParseValue(ref reader);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new ArgumentException(
                $"The components could not be written by NetCord: {exception.Message.TrimEnd('.')}.",
                "options",
                exception
            );
        }
    }

    private static ArgumentException Refuse(string message) => new(message, "options");
}
