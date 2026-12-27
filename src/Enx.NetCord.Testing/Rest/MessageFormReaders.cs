using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// The structural readers of a message payload shared by every route that creates or edits a message: the message routes, the
/// interaction callback (message data) and the token routes (original response and follow-ups, <c>WebhookValidators</c>). They read no state
/// and produce the <c>50035</c> codes of <see cref="FormValidation"/>. Kept apart from <see cref="FormValidation"/> because they produce state
/// inputs (<see cref="AllowedMentionsValue"/>, <see cref="NewAttachment"/>), which the generic helpers do not know.
/// </summary>
/// <remarks>
/// Where two callers historically differed, the difference is an explicit parameter, never a silent behavior:
/// <c>rejectParseWithList</c> of <see cref="ReadAllowedMentions"/>, <c>checkTitleLength</c> of <see cref="ReadAttachmentMetadata"/>. Every
/// current caller passes <see langword="true"/> for both: the message routes, the interaction callback and the token routes apply the same
/// rules (UR-042, a hypothesis for the callback and the token routes), so the parameters keep the choice of a future caller explicit.
/// </remarks>
internal static class MessageFormReaders
{
    /// <summary>The maximum number of attachments of a message, uploaded or retained.</summary>
    internal const int MaxAttachments = 10;

    /// <summary>The maximum number of IDs in each of <c>allowed_mentions.users</c> and <c>allowed_mentions.roles</c>.</summary>
    internal const int MaxAllowedMentionIds = 100;

    /// <summary>
    /// The size, in bytes, an uploaded file may not exceed: the default upload limit of <c>developers/reference.mdx</c> (« Uploading Files »),
    /// <c>20 MiB</c> for every user. Discord raises it for Nitro and boosted guilds; the fake does not model either.
    /// </summary>
    internal const int MaxFileSize = 20 * 1024 * 1024;

    /// <summary>The size, in bytes, a request that creates a message may not exceed: <c>25 MiB</c> (<c>message.mdx</c>, « Create Message », Limitations).</summary>
    internal const int MaxRequestSize = 25 * 1024 * 1024;

    private const int MaxAttachmentText = 1024;

    /// <summary>
    /// Reads the content of a message request: the JSON body itself, or the <c>payload_json</c> part of a multipart body (an absent
    /// part is an empty object) and its <c>files[n]</c> parts.
    /// </summary>
    /// <param name="body">The body, or <see langword="null"/> when there is none.</param>
    /// <param name="document">The payload when valid; the caller disposes it.</param>
    /// <param name="files">The uploaded parts by <c>files[n]</c> index (empty for a JSON body).</param>
    /// <param name="error">
    /// <c>40005</c> when the body is larger than <see cref="MaxRequestSize"/> or a file is larger than <see cref="MaxFileSize"/> (checked before
    /// anything is read, so before every <c>50035</c>); <c>50109</c> or <c>50035</c> (<c>MODEL_TYPE_CONVERT</c> at the root) otherwise.
    /// </param>
    /// <returns><see langword="true"/> when the payload is a JSON object.</returns>
    public static bool TryReadBody(
        RestRequestBody? body,
        [NotNullWhen(true)] out JsonDocument? document,
        out IReadOnlyDictionary<int, MultipartPart> files,
        [NotNullWhen(false)] out DiscordError? error
    )
    {
        files = new Dictionary<int, MultipartPart>();
        if (body is { Content.Length: > MaxRequestSize })
        {
            document = null;
            error = DiscordError.RequestEntityTooLarge();
            return false;
        }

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
                if (part.Length > MaxFileSize)
                {
                    document = null;
                    error = DiscordError.RequestEntityTooLarge();
                    return false;
                }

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

    /// <summary>
    /// Reads the <c>content</c> of a message (<c>?string</c>). Discord converts a number to its text and refuses an array with
    /// <c>STRING_TYPE_CONVERT</c> "Could not interpret "[]" as string." (both observed on the edit of a channel message, UR-011).
    /// Extrapolated: the same on every route that writes a message; a number keeps the text it was sent with (<c>1.50</c>, <c>1e3</c>);
    /// a non-empty array is quoted as sent. A boolean or an object is not observed and stays <c>BASE_TYPE_BAD_TYPE</c>.
    /// </summary>
    /// <param name="root">The message object.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="present">Whether the property was sent (including as <c>null</c>) with a value that can be read.</param>
    /// <returns>The content, or <see langword="null"/> when absent, <c>null</c> or refused (an error was then added).</returns>
    public static string? ReadContent(JsonElement root, FormErrors errors, out bool present)
    {
        if (root.TryGetProperty("content", out var element))
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Number:
                    present = true;
                    return element.GetRawText();

                case JsonValueKind.Array:
                    present = false;
                    errors.Add("content", "STRING_TYPE_CONVERT", $"Could not interpret \"{element.GetRawText()}\" as string.");
                    return null;
            }
        }

        return FormValidation.ReadNullableString(root, "content", errors, out present);
    }

    /// <summary>Reads <c>allowed_mentions</c>.</summary>
    /// <param name="root">The message object.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="rejectParseWithList">
    /// Whether <c>parse</c> is exclusive with the explicit list of the same kind (<c>MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE</c> on
    /// <c>allowed_mentions</c>, observed on a created message, UR-011). Every current caller enforces it.
    /// </param>
    /// <returns>The value, or <see langword="null"/> when absent, <see langword="null"/> or not an object (an error is then added).</returns>
    public static AllowedMentionsValue? ReadAllowedMentions(JsonElement root, FormErrors errors, bool rejectParseWithList)
    {
        if (!FormValidation.TryReadObject(root, "allowed_mentions", errors, out var allowed))
        {
            return null;
        }

        var scope = errors.Scope("allowed_mentions");
        bool parseUsers = false,
            parseRoles = false,
            parseEveryone = false;
        if (FormValidation.TryReadArray(allowed, "parse", scope, out var parse))
        {
            var index = 0;
            foreach (var item in parse.EnumerateArray())
            {
                var kind = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                switch (kind)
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
                        // Observed on Discord (UR-011, step 1.d): an enumeration, not a list of choices.
                        FormValidation.AddEnumCoerce(
                            scope,
                            $"parse.{index.ToString(CultureInfo.InvariantCulture)}",
                            kind ?? item.GetRawText()
                        );
                        break;
                }

                index++;
            }
        }

        var users = FormValidation.ReadSnowflakeArray(allowed, "users", 0, MaxAllowedMentionIds, true, scope) ?? [];
        var roles = FormValidation.ReadSnowflakeArray(allowed, "roles", 0, MaxAllowedMentionIds, true, scope) ?? [];
        var repliedUser = FormValidation.ReadOptionalBoolean(allowed, "replied_user", scope) ?? false;

        if (rejectParseWithList)
        {
            // The errors are on allowed_mentions itself. Observed on Discord for users (UR-011, step 1.c); the roles variant is extrapolated.
            if (parseUsers && users.Count > 0)
            {
                scope.Add(
                    string.Empty,
                    "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE",
                    "parse:[\"users\"] and users: [ids...] are mutually exclusive."
                );
            }

            if (parseRoles && roles.Count > 0)
            {
                scope.Add(
                    string.Empty,
                    "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE",
                    "parse:[\"roles\"] and roles: [ids...] are mutually exclusive."
                );
            }
        }

        return new AllowedMentionsValue(parseUsers, parseRoles, parseEveryone, [.. users], [.. roles], repliedUser);
    }

    /// <summary>
    /// Reads <c>attachments</c>: the metadata of the uploaded files (an <c>id</c> that is the index of an uploaded file) and, for every
    /// other <c>id</c>, an existing attachment to retain.
    /// </summary>
    /// <param name="root">The message object.</param>
    /// <param name="files">The uploaded parts by index.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="checkTitleLength">
    /// Whether <c>title</c> is bounded to 1024 characters. The message routes bound it; the interaction callback historically does not.
    /// </param>
    /// <param name="exceeded">Whether the array had more than ten items (an error was added and nothing was read).</param>
    /// <returns>The metadata by file index and the attachments to retain (with their position), <see langword="null"/> when <c>attachments</c> is absent or invalid.</returns>
    public static (
        Dictionary<int, (string? FileName, string? Title, string? Description)> Metadata,
        IReadOnlyList<RetainedAttachment>? Retained
    ) ReadAttachmentMetadata(
        JsonElement root,
        IReadOnlyDictionary<int, MultipartPart> files,
        FormErrors errors,
        bool checkTitleLength,
        out bool exceeded
    )
    {
        exceeded = false;
        var metadata = new Dictionary<int, (string? FileName, string? Title, string? Description)>();
        if (!FormValidation.TryReadArray(root, "attachments", errors, out var array))
        {
            return (metadata, null);
        }

        if (!FormValidation.CheckMaxCount(array.GetArrayLength(), "attachments", MaxAttachments, errors))
        {
            exceeded = true;
            return (metadata, null);
        }

        var keep = new List<RetainedAttachment>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var position = index++;
            var path = $"attachments.{position.ToString(CultureInfo.InvariantCulture)}";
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
            if (checkTitleLength && title is not null)
            {
                FormValidation.CheckMaxLength(title, "title", MaxAttachmentText, scope);
            }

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
                keep.Add(new RetainedAttachment(id, position));
            }
        }

        return (metadata, keep);
    }

    /// <summary>Pairs the uploaded files with their metadata, in index order.</summary>
    /// <param name="files">The uploaded parts by index.</param>
    /// <param name="metadata">The metadata by index.</param>
    /// <param name="errors">The collector (more than ten files is a <c>BASE_TYPE_MAX_LENGTH</c> on <c>attachments</c>).</param>
    /// <returns>The new attachments, empty when there are too many files.</returns>
    public static IReadOnlyList<NewAttachment> ReadFiles(
        IReadOnlyDictionary<int, MultipartPart> files,
        IReadOnlyDictionary<int, (string? FileName, string? Title, string? Description)> metadata,
        FormErrors errors
    )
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
            result.Add(
                new NewAttachment(meta.FileName ?? part.FileName ?? "file", part.Length, part.ContentType, meta.Title, meta.Description)
            );
        }

        return result;
    }

    /// <summary>
    /// Reads <c>attachments</c> and pairs it with the uploaded files, the way the message routes do: when the array itself is refused
    /// (more than ten items), the files are not read.
    /// </summary>
    /// <param name="root">The message object.</param>
    /// <param name="files">The uploaded parts by index.</param>
    /// <param name="errors">The collector.</param>
    /// <param name="retained">The attachments to keep, <see langword="null"/> when <c>attachments</c> is absent or invalid.</param>
    /// <returns>The new attachments.</returns>
    public static IReadOnlyList<NewAttachment> ReadNewAttachments(
        JsonElement root,
        IReadOnlyDictionary<int, MultipartPart> files,
        FormErrors errors,
        out IReadOnlyList<RetainedAttachment>? retained
    )
    {
        var (metadata, keep) = ReadAttachmentMetadata(root, files, errors, checkTitleLength: true, out var exceeded);
        retained = keep;
        return exceeded ? [] : ReadFiles(files, metadata, errors);
    }

    private static bool TryReadFileIndex(string name, out int index)
    {
        index = 0;
        return name.StartsWith("files[", StringComparison.Ordinal)
            && name.EndsWith(']')
            && int.TryParse(name.AsSpan(6, name.Length - 7), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }
}
