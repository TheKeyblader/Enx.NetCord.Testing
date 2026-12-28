using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Interactions;

/// <summary>
/// The structural reader of an interaction response (<c>create_interaction_response</c>), shared by both entries of ADR 0007, § 3: the REST
/// callback route (step 3 of the pipeline) and the inline body of an HTTP interaction. It reads no state: a malformed response to an unknown
/// interaction is refused with <c>50035</c> or <c>50109</c>, not <c>10062</c>.
/// </summary>
/// <remarks>
/// The body is JSON, or multipart with a <c>payload_json</c> part and <c>files[n]</c> parts, as for a message, under the same size limits
/// (<c>40005</c>, before anything else is read). <c>type</c> is required and
/// must be a callback type of the spec. <c>data</c> is read for the types that have one: a message for 4, 5 and 7 (4 must not be empty:
/// <c>50006</c>), choices for 8 (at most 25), a modal for 9; it is ignored for 1, 6, 12 and 13. Message components are judged by
/// <see cref="ComponentValidation"/> (the structure rules of every route that sends a message) and kept as normalized JSON
/// (<see cref="MessageComponents"/>); those of a modal are only judged on their types (<see cref="ModalComponentTypes"/>), and kept as sent;
/// polls are accepted but not modeled. The message readers are the ones of the message routes (<see cref="MessageFormReaders"/>, embeds
/// through <see cref="EmbedValidation"/>), with the same rules as the followups and <c>@original</c> since M2-03: <c>allowed_mentions</c>
/// <c>parse</c> exclusive with its lists, and the <c>title</c> of an attachment bounded (hypothesis UR-042).
/// </remarks>
internal static class InteractionCallbackValidators
{
    /// <summary>The maximum number of autocomplete choices (<c>receiving-and-responding.mdx</c>, "Autocomplete").</summary>
    internal const int MaxChoices = 25;

    private const int MaxContentLength = 2000;
    private const int MaxModalComponents = 40;
    private const int MaxChoiceValueLength = 6000;

    private static readonly int[] CallbackTypes = [1, 4, 5, 6, 7, 8, 9, 12, 13];

    /// <summary>Reads an interaction response body into a state input.</summary>
    /// <param name="body">The body, or <see langword="null"/> when there is none.</param>
    /// <param name="interactionId">The interaction ID (the route parameter, or the interaction of the inline entry).</param>
    /// <param name="token">The route token, or <see langword="null"/> for the inline entry.</param>
    /// <param name="entry">The entry that received the response.</param>
    /// <param name="input">The input when the body is valid.</param>
    /// <param name="error">
    /// Otherwise: <c>40005</c> (413) when the body is larger than 25 MiB or a <c>files[n]</c> part larger than 20 MiB, judged by
    /// <see cref="MessageFormReaders.TryReadBody"/> before the JSON is read (so before every other refusal of this reader and of the state,
    /// <c>10062</c> and <c>40060</c> included; after the route's <c>interaction_id</c> and <c>with_response</c>: hypothesis, UR-106); then
    /// <c>50109</c>, <c>50035</c> or <c>50006</c>.
    /// </param>
    /// <returns><see langword="true"/> when the body is valid.</returns>
    public static bool TryRead(
        RestRequestBody? body,
        ulong interactionId,
        string? token,
        InteractionCallbackEntry entry,
        [NotNullWhen(true)] out InteractionCallbackInput? input,
        [NotNullWhen(false)] out DiscordError? error
    )
    {
        input = null;
        if (!MessageFormReaders.TryReadBody(body, out var document, out var files, out error))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();
            var type = ReadType(root, errors);
            if (type is not { } callbackType)
            {
                error = DiscordError.InvalidFormBody(errors);
                return false;
            }

            JsonElement? data =
                root.TryGetProperty("data", out var dataElement) && dataElement.ValueKind != JsonValueKind.Null ? dataElement : null;
            if (data is { ValueKind: not JsonValueKind.Object } && callbackType is not (1 or 6 or 12 or 13))
            {
                errors.Add("data", "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                error = DiscordError.InvalidFormBody(errors);
                return false;
            }

            var scope = errors.Scope("data");
            InteractionMessageData? message = null;
            ImmutableArray<AutocompleteChoiceValue>? choices = null;
            InteractionModalValue? modal = null;
            switch (callbackType)
            {
                case InteractionCallbackKind.ChannelMessageWithSource:
                case InteractionCallbackKind.DeferredChannelMessageWithSource:
                case InteractionCallbackKind.UpdateMessage:
                    message = ReadMessage(data, files, callbackType != InteractionCallbackKind.UpdateMessage, scope, out var hasOtherParts);
                    if (
                        errors.IsEmpty
                        && callbackType == InteractionCallbackKind.ChannelMessageWithSource
                        && IsEmpty(message, hasOtherParts)
                    )
                    {
                        error = DiscordError.EmptyMessage();
                        return false;
                    }

                    break;

                case InteractionCallbackKind.AutocompleteResult:
                    choices = ReadChoices(data, errors, scope);
                    break;

                case InteractionCallbackKind.Modal:
                    modal = ReadModal(data, errors, scope);
                    break;
            }

            if (!errors.IsEmpty)
            {
                error = DiscordError.InvalidFormBody(errors);
                return false;
            }

            input = new InteractionCallbackInput(interactionId, token, callbackType, data?.Clone(), entry)
            {
                Message = message,
                Choices = choices,
                Modal = modal,
            };
            error = null;
            return true;
        }
    }

    private static int? ReadType(JsonElement root, FormErrors errors)
    {
        if (!root.TryGetProperty("type", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "type");
            return null;
        }

        var type = FormValidation.ReadOptionalInteger(root, "type", int.MinValue, int.MaxValue, errors);
        if (type is { } value && Array.IndexOf(CallbackTypes, value) < 0)
        {
            FormValidation.AddChoices(errors, "type", CallbackTypes);
            return null;
        }

        return type;
    }

    private static bool IsEmpty(InteractionMessageData message, bool hasOtherParts) =>
        string.IsNullOrEmpty(message.Content) && message.Embeds is not { Count: > 0 } && message.Attachments.Count == 0 && !hasOtherParts;

    private static InteractionMessageData ReadMessage(
        JsonElement? data,
        IReadOnlyDictionary<int, MultipartPart> files,
        bool creating,
        FormErrors scope,
        out bool hasOtherParts
    )
    {
        hasOtherParts = false;
        if (data is not { } root)
        {
            return new InteractionMessageData(
                null,
                false,
                false,
                null,
                null,
                null,
                MessageFormReaders.ReadFiles(files, new Dictionary<int, (string?, string?, string?)>(), scope),
                null
            );
        }

        var content = MessageFormReaders.ReadContent(root, scope, out var changeContent);
        if (content is not null)
        {
            FormValidation.CheckMaxLength(content, "content", MaxContentLength, scope);
        }

        var tts = FormValidation.ReadOptionalBoolean(root, "tts", scope) ?? false;
        var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, scope);
        var embeds = EmbedValidation.ReadEmbeds(root, scope, out var embedsPresent);
        // The rules of the message routes, as for the followups and @original (hypothesis UR-042, M2-03).
        var allowedMentions = MessageFormReaders.ReadAllowedMentions(root, scope, rejectParseWithList: true);
        var (metadata, retained) = MessageFormReaders.ReadAttachmentMetadata(root, files, scope, checkTitleLength: true, out _);

        // Judged by the structure rules shared with the message routes and the webhooks (M2-05B; type 7 edits a message, 4 and 5 create one), then kept
        // with the message (M2-05): a component interaction is checked against them, and they are shown as Discord answers them.
        var mode = ComponentValidation.ModeOf(flags, creating);
        var normalized = ComponentValidation.ReadMessageComponents(root, "components", mode, scope, out var components);
        if (normalized is not null)
        {
            hasOtherParts = components.GetArrayLength() > 0;
        }

        var hasPoll = root.TryGetProperty("poll", out var poll) && poll.ValueKind == JsonValueKind.Object;
        hasOtherParts |= hasPoll;

        // A response created as Components V2 shows its components only. An update (type 7) is judged by the state with the stored message
        // (MessageComponents.CheckEdited, phase 2), after the interaction itself has been resolved: nothing is judged here for it.
        if (creating)
        {
            ComponentValidation.CheckLegacyFields(
                scope,
                mode,
                !string.IsNullOrEmpty(content),
                embedsPresent && embeds.Count > 0,
                hasStickers: false,
                hasPoll
            );
        }

        return new InteractionMessageData(
            content,
            changeContent,
            tts,
            flags,
            embedsPresent ? embeds : null,
            allowedMentions,
            MessageFormReaders.ReadFiles(files, metadata, scope),
            retained
        )
        {
            Components = normalized,
        };
    }

    private static ImmutableArray<AutocompleteChoiceValue> ReadChoices(JsonElement? data, FormErrors errors, FormErrors scope)
    {
        if (data is not { } root)
        {
            FormValidation.AddRequired(errors, "data");
            return [];
        }

        if (!FormValidation.TryReadArray(root, "choices", scope, out var array))
        {
            return [];
        }

        if (!FormValidation.CheckMaxCount(array.GetArrayLength(), "choices", MaxChoices, scope))
        {
            return [];
        }

        var choices = ImmutableArray.CreateBuilder<AutocompleteChoiceValue>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"choices.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                scope.Add(path, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var choice = scope.Scope(path);
            var name = FormValidation.ReadOptionalString(item, "name", choice);
            if (name is null && !item.TryGetProperty("name", out _))
            {
                FormValidation.AddRequired(choice, "name");
            }
            else if (name is not null)
            {
                FormValidation.CheckLength(name, "name", 1, 100, choice);
            }

            ImmutableDictionary<string, string>? localizations = null;
            if (FormValidation.TryReadObject(item, "name_localizations", choice, out var localized))
            {
                var builder = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
                foreach (var property in localized.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        builder[property.Name] = property.Value.GetString()!;
                    }
                    else
                    {
                        FormValidation.AddBadType(choice.Scope("name_localizations"), property.Name, "string");
                    }
                }

                localizations = builder.ToImmutable();
            }

            JsonElement value = default;
            if (!item.TryGetProperty("value", out var valueElement) || valueElement.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(choice, "value");
            }
            else if (valueElement.ValueKind == JsonValueKind.String)
            {
                FormValidation.CheckMaxLength(valueElement.GetString()!, "value", MaxChoiceValueLength, choice);
                value = valueElement.Clone();
            }
            else if (valueElement.ValueKind == JsonValueKind.Number)
            {
                value = valueElement.Clone();
            }
            else
            {
                FormValidation.AddBadType(choice, "value", "string");
            }

            if (choice.IsEmpty)
            {
                choices.Add(new AutocompleteChoiceValue(name!, localizations, value));
            }
        }

        return choices.ToImmutable();
    }

    private static InteractionModalValue? ReadModal(JsonElement? data, FormErrors errors, FormErrors scope)
    {
        if (data is not { } root)
        {
            FormValidation.AddRequired(errors, "data");
            return null;
        }

        var customId = ReadRequiredString(root, "custom_id", 1, 100, scope);
        var title = ReadRequiredString(root, "title", 1, 45, scope);
        JsonElement components = default;
        if (!FormValidation.TryReadArray(root, "components", scope, out components))
        {
            if (!root.TryGetProperty("components", out var present) || present.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(scope, "components");
            }
        }
        else
        {
            var count = components.GetArrayLength();
            if (count is < 1 or > MaxModalComponents)
            {
                scope.Add(
                    "components",
                    "BASE_TYPE_BAD_LENGTH",
                    $"Must be between 1 and {MaxModalComponents.ToString(CultureInfo.InvariantCulture)} in length."
                );
            }
            else
            {
                ModalComponentTypes.Check(components, "components", scope);
            }
        }

        return scope.IsEmpty && customId is not null && title is not null
            ? new InteractionModalValue(customId, title, components.Clone())
            : null;
    }

    private static string? ReadRequiredString(JsonElement root, string name, int minLength, int maxLength, FormErrors errors)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, name);
            return null;
        }

        var value = FormValidation.ReadOptionalString(root, name, errors);
        return value is not null && FormValidation.CheckLength(value, name, minLength, maxLength, errors) ? value : null;
    }
}
