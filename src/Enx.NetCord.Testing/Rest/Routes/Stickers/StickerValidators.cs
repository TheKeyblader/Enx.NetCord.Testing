using System.Buffers.Binary;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Stickers;

/// <summary>
/// The structural validators of the sticker routes (M4-REST-04): they read no state. A guild route declares a scope, so its guild and
/// sticker IDs are already judged.
/// </summary>
internal static class StickerValidators
{
    /// <summary><c>GET /stickers/{sticker_id}</c>: the sticker ID.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The sticker ID, or the error.</returns>
    public static RestValidation ValidateStickerRoute(FakeRestRequest request) =>
        FormValidation.ValidateRouteSnowflake(request, "sticker_id");

    /// <summary><c>GET /sticker-packs/{pack_id}</c>: the pack ID.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The pack ID, or the error.</returns>
    public static RestValidation ValidatePackRoute(FakeRestRequest request) => FormValidation.ValidateRouteSnowflake(request, "pack_id");

    /// <summary>
    /// <c>POST /guilds/{guild_id}/stickers</c>: a <c>multipart/form-data</c> body with <c>name</c>, <c>tags</c> and <c>file</c> required and
    /// <c>description</c> optional. The format of the sticker is read from the file. A body that is not multipart has none of the fields.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>
    /// A <see cref="CreateGuildStickerInput"/> without its creator, or the error: <c>50109</c> for a multipart body that cannot be read,
    /// <c>50035</c> for its fields, then <c>50046</c> for a file of another type.
    /// </returns>
    public static RestValidation ValidateCreateGuildSticker(FakeRestRequest request)
    {
        IReadOnlyList<MultipartPart> parts = [];
        if (request.Body is { } body && RestMultipart.IsMultipart(body))
        {
            if (!RestMultipart.TryParse(body, out var parsed))
            {
                return DiscordError.InvalidJson();
            }

            parts = parsed;
        }

        var errors = new FormErrors();
        var name = ReadField(parts, "name", errors, required: true);
        if (name is not null)
        {
            CheckName(name, errors);
        }

        var description = ReadField(parts, "description", errors, required: false);
        if (description is { Length: > 0 })
        {
            CheckDescription(description, errors);
        }

        var tags = ReadField(parts, "tags", errors, required: true);
        if (tags is not null)
        {
            CheckTags(tags, errors);
        }

        var file = parts.LastOrDefault(part => part.Name == "file");
        if (file is null)
        {
            FormValidation.AddRequired(errors, "file");
        }
        else if (file.Length > StickerRules.MaxFileSize)
        {
            // Hypothesis (UR-080): the docs give the limit, not the error.
            errors.Add("file", "BINARY_TYPE_MAX_SIZE", "File cannot be larger than 512.0 kb.");
        }

        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        return ReadFormat(file!) is { } format
            ? RestValidation.Valid(new CreateGuildStickerInput(request.GetRouteId("guild_id"), name!, description, tags!, format))
            : DiscordError.InvalidFileUploaded();
    }

    /// <summary><c>PATCH /guilds/{guild_id}/stickers/{sticker_id}</c>: <c>name</c>, <c>description</c> and <c>tags</c>, all optional.</summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="UpdateGuildStickerInput"/>, or the error.</returns>
    public static RestValidation ValidateModifyGuildSticker(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();
            var name = FormValidation.ReadOptionalString(root, "name", errors);
            if (name is not null)
            {
                CheckName(name, errors);
            }

            var description = FormValidation.ReadNullableString(root, "description", errors, out var described);
            if (description is { Length: > 0 })
            {
                CheckDescription(description, errors);
            }

            var tags = FormValidation.ReadOptionalString(root, "tags", errors);
            if (tags is not null)
            {
                CheckTags(tags, errors);
            }

            var input = new UpdateGuildStickerInput(
                request.GetRouteId("guild_id"),
                request.GetRouteId("sticker_id"),
                name,
                described ? Change<string>.To(description) : default,
                tags
            );
            return errors.IsEmpty ? RestValidation.Valid(input) : DiscordError.InvalidFormBody(errors);
        }
    }

    private static void CheckName(string name, FormErrors errors) =>
        FormValidation.CheckLength(name, "name", StickerRules.MinNameLength, StickerRules.MaxNameLength, errors);

    // An empty description is valid ("empty or 2-100 characters"): the callers skip it.
    private static void CheckDescription(string description, FormErrors errors) =>
        FormValidation.CheckLength(
            description,
            "description",
            StickerRules.MinDescriptionLength,
            StickerRules.MaxDescriptionLength,
            errors
        );

    private static void CheckTags(string tags, FormErrors errors) =>
        FormValidation.CheckLength(tags, "tags", StickerRules.MinTagsLength, StickerRules.MaxTagsLength, errors);

    private static string? ReadField(IReadOnlyList<MultipartPart> parts, string name, FormErrors errors, bool required)
    {
        if (parts.LastOrDefault(part => part.Name == name) is { } part)
        {
            return part.Text;
        }

        if (required)
        {
            FormValidation.AddRequired(errors, name);
        }

        return null;
    }

    // NetCord sends no format field: only the content type of the file, the same for a PNG and an APNG.
    private static int? ReadFormat(MultipartPart file) =>
        file.ContentType?.Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "image/png" => IsAnimatedPng(file.Content.Span) ? StickerRules.APng : StickerRules.Png,
            "image/gif" => StickerRules.Gif,
            "application/json" => StickerRules.Lottie,
            _ => null,
        };

    // An APNG is a PNG with an `acTL` chunk before its first `IDAT` (PNG specification). A PNG that cannot be read is a still one.
    private static bool IsAnimatedPng(ReadOnlySpan<byte> bytes)
    {
        const int signatureLength = 8;
        const int headerLength = 8; // length and type
        const int checksumLength = 4;

        var position = signatureLength;
        while (position <= bytes.Length - headerLength)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[position..]);
            var type = bytes.Slice(position + 4, 4);
            if (type.SequenceEqual("acTL"u8))
            {
                return true;
            }

            var next = position + (long)headerLength + length + checksumLength;
            if (type.SequenceEqual("IDAT"u8) || next > bytes.Length)
            {
                return false;
            }

            position = (int)next;
        }

        return false;
    }
}
