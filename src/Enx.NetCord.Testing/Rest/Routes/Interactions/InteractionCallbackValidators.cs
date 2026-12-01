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
/// The body is JSON, or multipart with a <c>payload_json</c> part and <c>files[n]</c> parts, as for a message. <c>type</c> is required and
/// must be a callback type of the spec. <c>data</c> is read for the types that have one: a message for 4, 5 and 7 (4 must not be empty:
/// <c>50006</c>), choices for 8 (at most 25), a modal for 9; it is ignored for 1, 6, 12 and 13. Components and polls are accepted but not
/// modeled. The message readers repeat the rules of the message routes (content, flags, embeds through <see cref="EmbedValidation"/>,
/// <c>allowed_mentions</c>, <c>attachments</c>): moving the shared part into <see cref="FormValidation"/> is a follow-up task.
/// </remarks>
internal static class InteractionCallbackValidators
{
    /// <summary>The maximum number of autocomplete choices (<c>receiving-and-responding.mdx</c>, "Autocomplete").</summary>
    internal const int MaxChoices = 25;

    private const int MaxContentLength = 2000;
    private const int MaxAttachments = 10;
    private const int MaxAllowedMentionIds = 100;
    private const int MaxAttachmentText = 1024;
    private const int MaxModalComponents = 40;
    private const int MaxChoiceValueLength = 6000;

    private static readonly int[] CallbackTypes = [1, 4, 5, 6, 7, 8, 9, 12, 13];

    /// <summary>Reads an interaction response body into a state input.</summary>
    /// <param name="body">The body, or <see langword="null"/> when there is none.</param>
    /// <param name="interactionId">The interaction ID (the route parameter, or the interaction of the inline entry).</param>
    /// <param name="token">The route token, or <see langword="null"/> for the inline entry.</param>
    /// <param name="entry">The entry that received the response.</param>
    /// <param name="attemptKey">The opaque key of the attempt, or <see langword="null"/>.</param>
    /// <param name="input">The input when the body is valid.</param>
    /// <param name="error"><c>50109</c>, <c>50035</c> or <c>50006</c> otherwise.</param>
    /// <returns><see langword="true"/> when the body is valid.</returns>
    public static bool TryRead(
        RestRequestBody? body,
        ulong interactionId,
        string? token,
        InteractionCallbackEntry entry,
        object? attemptKey,
        [NotNullWhen(true)] out InteractionCallbackInput? input,
        [NotNullWhen(false)] out DiscordError? error)
    {
        input = null;
        if (!TryReadBody(body, out var document, out var files, out error))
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

            JsonElement? data = root.TryGetProperty("data", out var dataElement) && dataElement.ValueKind != JsonValueKind.Null
                ? dataElement
                : null;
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
                    message = ReadMessage(data, files, scope, out var hasOtherParts);
                    if (errors.IsEmpty && callbackType == InteractionCallbackKind.ChannelMessageWithSource && IsEmpty(message, hasOtherParts))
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

            input = new InteractionCallbackInput(interactionId, token, callbackType, data?.Clone(), entry, attemptKey)
            {
                Message = message,
                Choices = choices,
                Modal = modal,
            };
            error = null;
            return true;
        }
    }

    /// <summary>Reads the attempted callback type of a body without validating the rest, for a refused attempt.</summary>
    /// <param name="request">The JSON body (or <c>payload_json</c>) of the attempt, as the journal keeps it.</param>
    /// <returns>The type, or <see langword="null"/> when it cannot be read.</returns>
    public static int? PeekType(JsonElement? request)
        => request is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.Number
            && type.TryGetInt32(out var value)
                ? value
                : null;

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
            var choices = string.Join(", ", CallbackTypes.Select(t => t.ToString(CultureInfo.InvariantCulture)));
            errors.Add("type", "BASE_TYPE_CHOICES", $"Value must be one of ({choices}).");
            return null;
        }

        return type;
    }

    private static bool IsEmpty(InteractionMessageData message, bool hasOtherParts)
        => string.IsNullOrEmpty(message.Content) && message.Embeds is not { Count: > 0 } && message.Attachments.Count == 0 && !hasOtherParts;

    private static InteractionMessageData ReadMessage(
        JsonElement? data, IReadOnlyDictionary<int, MultipartPart> files, FormErrors scope, out bool hasOtherParts)
    {
        hasOtherParts = false;
        if (data is not { } root)
        {
            return new InteractionMessageData(null, false, false, null, null, null, ReadFiles(files, new(), scope), null);
        }

        var content = FormValidation.ReadNullableString(root, "content", scope, out var changeContent);
        if (content is not null)
        {
            FormValidation.CheckMaxLength(content, "content", MaxContentLength, scope);
        }

        var tts = FormValidation.ReadOptionalBoolean(root, "tts", scope) ?? false;
        var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, scope);
        var embeds = EmbedValidation.ReadEmbeds(root, scope, out var embedsPresent);
        var allowedMentions = ReadAllowedMentions(root, scope);
        var (metadata, retained) = ReadAttachmentMetadata(root, files, scope);
        if (FormValidation.TryReadArray(root, "components", scope, out var components))
        {
            FormValidation.CheckMaxCount(components.GetArrayLength(), "components", 40, scope);
            hasOtherParts = components.GetArrayLength() > 0;
        }

        hasOtherParts |= root.TryGetProperty("poll", out var poll) && poll.ValueKind == JsonValueKind.Object;
        return new InteractionMessageData(
            content,
            changeContent,
            tts,
            flags,
            embedsPresent ? embeds : null,
            allowedMentions,
            ReadFiles(files, metadata, scope),
            retained);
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
                    $"Must be between 1 and {MaxModalComponents.ToString(CultureInfo.InvariantCulture)} in length.");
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

    /// <summary>Reads a JSON body, or a multipart one (<c>payload_json</c>, an empty object when absent, and its <c>files[n]</c> parts).</summary>
    private static bool TryReadBody(
        RestRequestBody? body,
        [NotNullWhen(true)] out JsonDocument? document,
        out IReadOnlyDictionary<int, MultipartPart> files,
        [NotNullWhen(false)] out DiscordError? error)
    {
        files = new Dictionary<int, MultipartPart>();
        if (body is null || !RestMultipart.IsMultipart(body))
        {
            return FormValidation.TryReadJsonObject(body, out document, out error);
        }

        if (!RestMultipart.TryParse(body, out var parts))
        {
            document = null;
            error = DiscordError.InvalidJson();
            return false;
        }

        var uploaded = new Dictionary<int, MultipartPart>();
        MultipartPart? payload = null;
        foreach (var part in parts)
        {
            if (part.Name == RestMultipart.PayloadJsonName)
            {
                payload = part;
            }
            else if (TryReadFileIndex(part.Name, out var index))
            {
                uploaded[index] = part;
            }
        }

        files = uploaded;
        if (payload is null)
        {
            document = JsonDocument.Parse("{}");
            error = null;
            return true;
        }

        return FormValidation.TryReadJsonObject(new RestRequestBody(payload.Content, "application/json"), out document, out error);
    }

    private static bool TryReadFileIndex(string name, out int index)
    {
        index = 0;
        return name.StartsWith("files[", StringComparison.Ordinal)
            && name.EndsWith(']')
            && int.TryParse(name.AsSpan(6, name.Length - 7), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private static (Dictionary<int, (string? FileName, string? Title, string? Description)> Metadata, IReadOnlyList<ulong>? Retained) ReadAttachmentMetadata(
        JsonElement root, IReadOnlyDictionary<int, MultipartPart> files, FormErrors errors)
    {
        var metadata = new Dictionary<int, (string? FileName, string? Title, string? Description)>();
        if (!FormValidation.TryReadArray(root, "attachments", errors, out var array)
            || !FormValidation.CheckMaxCount(array.GetArrayLength(), "attachments", MaxAttachments, errors))
        {
            return (metadata, null);
        }

        var keep = new List<ulong>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"attachments.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add(path, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var scope = errors.Scope(path);
            if (!item.TryGetProperty("id", out var idElement))
            {
                FormValidation.AddRequired(scope, "id");
                continue;
            }

            if (!FormValidation.TryReadSnowflake(idElement, "id", scope, out var id))
            {
                continue;
            }

            var fileName = FormValidation.ReadNullableString(item, "filename", scope, out _);
            if (fileName is not null)
            {
                FormValidation.CheckLength(fileName, "filename", 1, MaxAttachmentText, scope);
            }

            var title = FormValidation.ReadNullableString(item, "title", scope, out _);
            var description = FormValidation.ReadNullableString(item, "description", scope, out _);
            if (description is not null)
            {
                FormValidation.CheckMaxLength(description, "description", MaxAttachmentText, scope);
            }

            if (id <= int.MaxValue && files.ContainsKey((int)id))
            {
                metadata[(int)id] = (fileName, title, description);
            }
            else
            {
                keep.Add(id);
            }
        }

        return (metadata, keep);
    }

    private static IReadOnlyList<NewAttachment> ReadFiles(
        IReadOnlyDictionary<int, MultipartPart> files,
        Dictionary<int, (string? FileName, string? Title, string? Description)> metadata,
        FormErrors errors)
    {
        if (files.Count > MaxAttachments)
        {
            FormValidation.CheckMaxCount(files.Count, "attachments", MaxAttachments, errors);
            return [];
        }

        var result = new List<NewAttachment>();
        foreach (var (index, part) in files.OrderBy(pair => pair.Key))
        {
            metadata.TryGetValue(index, out var meta);
            result.Add(new NewAttachment(meta.FileName ?? part.FileName ?? "file", part.Length, part.ContentType, meta.Title, meta.Description));
        }

        return result;
    }

    private static AllowedMentionsValue? ReadAllowedMentions(JsonElement root, FormErrors errors)
    {
        if (!FormValidation.TryReadObject(root, "allowed_mentions", errors, out var allowed))
        {
            return null;
        }

        var scope = errors.Scope("allowed_mentions");
        bool parseUsers = false, parseRoles = false, parseEveryone = false;
        if (FormValidation.TryReadArray(allowed, "parse", scope, out var parse))
        {
            var index = 0;
            foreach (var item in parse.EnumerateArray())
            {
                switch (item.ValueKind == JsonValueKind.String ? item.GetString() : null)
                {
                    case "users":
                        parseUsers = true;
                        break;
                    case "roles":
                        parseRoles = true;
                        break;
                    case "everyone":
                        parseEveryone = true;
                        break;
                    default:
                        scope.Add($"parse.{index.ToString(CultureInfo.InvariantCulture)}", "BASE_TYPE_CHOICES", "Value must be one of ('roles', 'users', 'everyone').");
                        break;
                }

                index++;
            }
        }

        var users = FormValidation.ReadSnowflakeArray(allowed, "users", 0, MaxAllowedMentionIds, true, scope) ?? [];
        var roles = FormValidation.ReadSnowflakeArray(allowed, "roles", 0, MaxAllowedMentionIds, true, scope) ?? [];
        var repliedUser = FormValidation.ReadOptionalBoolean(allowed, "replied_user", scope) ?? false;
        return new AllowedMentionsValue(parseUsers, parseRoles, parseEveryone, [.. users], [.. roles], repliedUser);
    }
}
