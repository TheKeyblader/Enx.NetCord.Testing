using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Emojis;

/// <summary>The IDs of an application emoji route.</summary>
/// <param name="ApplicationId">The application.</param>
/// <param name="EmojiId">The emoji.</param>
internal sealed record ApplicationEmojiRoute(ulong ApplicationId, ulong EmojiId);

/// <summary>
/// The structural validators of the emoji routes (M4-REST-04): they read no state. A guild route declares a scope, so its guild and
/// emoji IDs are already judged; an application route reads its own.
/// </summary>
internal static class EmojiValidators
{
    private const int MaxRoles = 1521; // maxItems of `roles` in the spec

    /// <summary><c>POST /guilds/{guild_id}/emojis</c>: <c>name</c> and <c>image</c> required, <c>roles</c> optional.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateGuildEmojiInput"/> without its creator, or the error.</returns>
    public static RestValidation ValidateCreateGuildEmoji(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();
            var name = ReadRequiredName(root, errors);
            var animated = ReadRequiredImage(root, errors);
            var roles = FormValidation.ReadSnowflakeArray(root, "roles", 0, MaxRoles, unique: true, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(new CreateGuildEmojiInput(request.GetRouteId("guild_id"), name!, RoleIds: roles, Animated: animated))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary><c>PATCH /guilds/{guild_id}/emojis/{emoji_id}</c>: <c>name</c> and <c>roles</c>, both optional.</summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="UpdateGuildEmojiInput"/>, or the error.</returns>
    public static RestValidation ValidateModifyGuildEmoji(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();
            var name = ReadOptionalName(root, errors);
            var roles = FormValidation.ReadSnowflakeArray(root, "roles", 0, MaxRoles, unique: true, errors);
            var input = new UpdateGuildEmojiInput(
                request.GetRouteId("guild_id"),
                request.GetRouteId("emoji_id"),
                name,
                // `roles` sent as null removes the restriction (`emoji.mdx`: ?array).
                root.TryGetProperty("roles", out _)
                    ? Change<IReadOnlyList<ulong>>.To(roles)
                    : default
            );
            return errors.IsEmpty ? RestValidation.Valid(input) : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary><c>GET /applications/{application_id}/emojis</c>: the application ID.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The application ID, or the error.</returns>
    public static RestValidation ValidateApplicationRoute(FakeRestRequest request) =>
        FormValidation.ValidateRouteSnowflake(request, "application_id");

    /// <summary><c>GET</c> and <c>DELETE /applications/{application_id}/emojis/{emoji_id}</c>: both IDs, reported together.</summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="ApplicationEmojiRoute"/>, or the error.</returns>
    public static RestValidation ValidateApplicationEmojiRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadApplicationEmojiRoute(request, errors);
        return errors.IsEmpty ? RestValidation.Valid(route) : DiscordError.InvalidFormBody(errors);
    }

    /// <summary><c>POST /applications/{application_id}/emojis</c>: <c>name</c> and <c>image</c> required.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateApplicationEmojiInput"/> without its creator, or the error.</returns>
    public static RestValidation ValidateCreateApplicationEmoji(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var applicationId = FormValidation.ReadRouteSnowflake(request, "application_id", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var name = ReadRequiredName(document.RootElement, errors);
            var animated = ReadRequiredImage(document.RootElement, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(new CreateApplicationEmojiInput(applicationId, name!, Animated: animated))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary><c>PATCH /applications/{application_id}/emojis/{emoji_id}</c>: <c>name</c>, optional.</summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="UpdateApplicationEmojiInput"/>, or the error.</returns>
    public static RestValidation ValidateModifyApplicationEmoji(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadApplicationEmojiRoute(request, errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var name = ReadOptionalName(document.RootElement, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(new UpdateApplicationEmojiInput(route.ApplicationId, route.EmojiId, name))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    private static ApplicationEmojiRoute ReadApplicationEmojiRoute(FakeRestRequest request, FormErrors errors) =>
        new(
            FormValidation.ReadRouteSnowflake(request, "application_id", errors),
            FormValidation.ReadRouteSnowflake(request, "emoji_id", errors)
        );

    private static string? ReadRequiredName(JsonElement root, FormErrors errors)
    {
        if (!root.TryGetProperty("name", out _))
        {
            FormValidation.AddRequired(errors, "name");
            return null;
        }

        return ReadOptionalName(root, errors);
    }

    // The length is the spec's; the character set is a hypothesis, refused with the code observed for `-` and `é` (UR-078).
    private static string? ReadOptionalName(JsonElement root, FormErrors errors)
    {
        if (FormValidation.ReadOptionalString(root, "name", errors) is not { } name)
        {
            return null;
        }

        FormValidation.CheckLength(name, "name", EmojiRules.MinNameLength, EmojiRules.MaxNameLength, errors);
        if (!name.All(EmojiRules.IsNameCharacter))
        {
            DiscordError.AddStringRegex(errors, "name");
        }

        return name;
    }

    // Returns whether the emoji is animated; the image itself is not kept (ADR 0017, § 1).
    private static bool ReadRequiredImage(JsonElement root, FormErrors errors)
    {
        const string name = "image";
        if (!root.TryGetProperty(name, out var element))
        {
            FormValidation.AddRequired(errors, name);
            return false;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            FormValidation.AddBadType(errors, name, "string");
            return false;
        }

        if (!ImageData.TryDecode(element.GetString()!, allowAvif: true, out var image))
        {
            errors.Add(name, "IMAGE_INVALID", "Invalid image data");
            return false;
        }

        if (image.Bytes.Length > EmojiRules.MaxImageSize)
        {
            // Hypothesis (UR-078): the docs announce a 400 without a JSON code.
            errors.Add(name, "BINARY_TYPE_MAX_SIZE", "File cannot be larger than 256.0 kb.");
        }

        return image.IsAnimated;
    }
}
