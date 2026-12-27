using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Roles;

/// <summary>The validated route of a request on one role.</summary>
/// <param name="GuildId">The guild ID of the route.</param>
/// <param name="RoleId">The role ID of the route.</param>
internal sealed record RoleRoute(ulong GuildId, ulong RoleId);

/// <summary>The validated request of <c>PATCH /guilds/{guild_id}/roles</c>.</summary>
/// <param name="GuildId">The guild ID of the route.</param>
/// <param name="Placements">The entries, in order of the array.</param>
internal sealed record RolePositionsRequest(ulong GuildId, IReadOnlyList<RolePlacement> Placements);

/// <summary>
/// Structural validators of the role routes (ADR 0005, step 3): no state is read. Whether the guild and the roles exist, the 250-role limit
/// and what <c>@everyone</c> allows are decided by the state.
/// </summary>
internal static class RoleValidators
{
    internal const int NameMaxLength = 100;
    internal const int UnicodeEmojiMaxLength = 100;
    internal const int MaxColor = 0xFFFFFF;

    // The documented default name of a role created without one (guild.mdx, Create Guild Role).
    internal const string DefaultName = "new role";

    // The documented holographic style: sending a tertiary color forces these three (permissions.mdx, Role Colors Object).
    internal const int HolographicPrimary = 11127295;
    internal const int HolographicSecondary = 16759788;
    internal const int HolographicTertiary = 16761760;

    /// <summary>Validates <c>GET /guilds/{guild_id}/roles</c>: the route parameter must be a snowflake.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The parsed guild ID as payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateGuildId(FakeRestRequest request) => FormValidation.ValidateRouteSnowflake(request, "guild_id");

    /// <summary>Validates <c>GET</c> and <c>DELETE</c> of <c>/guilds/{guild_id}/roles/{role_id}</c>: the two IDs.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="RoleRoute"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateRoleRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoleRoute(request, errors);
        return errors.IsEmpty ? RestValidation.Valid(route) : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>
    /// Validates <c>POST /guilds/{guild_id}/roles</c> with the spec's <c>CreateRoleRequest</c>: every field is optional. <c>name</c> is 1-100
    /// characters (<c>new role</c> by default), <c>permissions</c> a string (or integer) bitfield (the permissions of <c>@everyone</c> by default),
    /// <c>color</c> and the <c>colors</c> object 0-16777215, <c>hoist</c> and <c>mentionable</c> booleans, <c>icon</c> an image and
    /// <c>unicode_emoji</c> at most 100 characters.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateRoleInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateCreateRole(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var guildId = FormValidation.ReadRouteSnowflake(request, "guild_id", errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            var fields = ReadFields(document.RootElement, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(
                    new CreateRoleInput(
                        guildId,
                        fields.Name ?? DefaultName,
                        Permissions: fields.Permissions ?? 0,
                        Color: fields.Color ?? 0,
                        Hoist: fields.Hoist ?? false,
                        Mentionable: fields.Mentionable ?? false,
                        InheritEveryonePermissions: fields.Permissions is null,
                        Colors: fields.Colors,
                        IconHash: fields.Icon.IsSet ? fields.Icon.Value : null,
                        UnicodeEmoji: fields.UnicodeEmoji.IsSet ? fields.UnicodeEmoji.Value : null
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>PATCH /guilds/{guild_id}/roles/{role_id}</c> with the spec's <c>UpdateRoleRequestPartial</c>: the fields of
    /// <see cref="ValidateCreateRole"/>, all optional and nullable; <c>null</c> leaves a field as it is, except <c>icon</c> and
    /// <c>unicode_emoji</c>, which it clears (what NetCord's <c>ImageProperties.Empty</c> sends).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="UpdateRoleInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateModifyRole(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoleRoute(request, errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            var fields = ReadFields(document.RootElement, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(
                    new UpdateRoleInput(
                        route.GuildId,
                        route.RoleId,
                        fields.Name,
                        fields.Permissions,
                        fields.Color,
                        fields.Colors,
                        fields.Hoist,
                        fields.Mentionable,
                        fields.Icon,
                        fields.UnicodeEmoji
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>PATCH /guilds/{guild_id}/roles</c>: a JSON array of <c>{id, position?}</c>. <c>id</c> is required (the spec marks nothing
    /// required, but an entry without a role means nothing); <c>position</c> is at least 0 and <c>null</c> leaves it. Errors are keyed by array
    /// index (<c>0.id</c>).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="RolePositionsRequest"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateRolePositions(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var guildId = FormValidation.ReadRouteSnowflake(request, "guild_id", errors);
        if (request.Body is null)
        {
            return errors.IsEmpty ? DiscordError.InvalidJson() : DiscordError.InvalidFormBody(errors);
        }

        if (!request.Body.TryParseJson(out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                FormValidation.AddBadType(errors, string.Empty, "array");
                return DiscordError.InvalidFormBody(errors);
            }

            var placements = new List<RolePlacement>();
            var index = 0;
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                var scope = errors.Scope(index.ToString(CultureInfo.InvariantCulture));
                index++;
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                    continue;
                }

                ulong roleId = 0;
                if (!entry.TryGetProperty("id", out var id) || id.ValueKind == JsonValueKind.Null)
                {
                    FormValidation.AddRequired(scope, "id");
                }
                else
                {
                    FormValidation.TryReadSnowflake(id, "id", scope, out roleId);
                }

                var position = FormValidation.ReadOptionalInteger(entry, "position", 0, int.MaxValue, scope);
                placements.Add(new RolePlacement(roleId, position));
            }

            return errors.IsEmpty
                ? RestValidation.Valid(new RolePositionsRequest(guildId, placements))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    private static RoleRoute ReadRoleRoute(FakeRestRequest request, FormErrors errors) =>
        new(FormValidation.ReadRouteSnowflake(request, "guild_id", errors), FormValidation.ReadRouteSnowflake(request, "role_id", errors));

    // The fields `CreateRoleRequest` and `UpdateRoleRequestPartial` share, read once.
    private sealed record RoleFields(
        string? Name,
        ulong? Permissions,
        int? Color,
        RoleColorsValue? Colors,
        bool? Hoist,
        bool? Mentionable,
        Change<string> Icon,
        Change<string> UnicodeEmoji
    );

    private static RoleFields ReadFields(JsonElement root, FormErrors errors)
    {
        var name = FormValidation.ReadNullableString(root, "name", errors, out _);
        if (name is not null)
        {
            FormValidation.CheckLength(name, "name", 1, NameMaxLength, errors);
        }

        var permissions = ReadPermissions(root, errors);
        var color = FormValidation.ReadOptionalInteger(root, "color", 0, MaxColor, errors);
        var colors = ReadColors(root, errors);
        var hoist = FormValidation.ReadOptionalBoolean(root, "hoist", errors);
        var mentionable = FormValidation.ReadOptionalBoolean(root, "mentionable", errors);
        var icon = GuildValidators.ReadImage(root, "icon", errors);

        var emoji = FormValidation.ReadNullableString(root, "unicode_emoji", errors, out var emojiPresent);
        if (emoji is not null)
        {
            FormValidation.CheckMaxLength(emoji, "unicode_emoji", UnicodeEmojiMaxLength, errors);
        }

        return new RoleFields(
            name,
            permissions,
            color,
            colors,
            hoist,
            mentionable,
            icon,
            emojiPresent ? Change<string>.To(emoji) : default
        );
    }

    // `permissions`: a stringified bitfield (NetCord, the docs) or an integer (the spec); anything that is not a non-negative 64-bit integer
    // is NUMBER_TYPE_COERCE "is not int." (observed for "abc", UR-024; a negative, too large or non-text value: same, extrapolated). Absent
    // and null leave the field.
    private static ulong? ReadPermissions(JsonElement root, FormErrors errors)
    {
        if (!root.TryGetProperty("permissions", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var raw = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
        if (raw is not null && long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return (ulong)value;
        }

        errors.Add("permissions", "NUMBER_TYPE_COERCE", $"Value \"{raw ?? element.GetRawText()}\" is not int.");
        return null;
    }

    // `colors`: the three colors, each 0-16777215. A tertiary color forces the holographic style (permissions.mdx). `null` and absent leave the role.
    private static RoleColorsValue? ReadColors(JsonElement root, FormErrors errors)
    {
        if (!FormValidation.TryReadObject(root, "colors", errors, out var colors))
        {
            return null;
        }

        var scope = errors.Scope("colors");
        var primary = FormValidation.ReadOptionalInteger(colors, "primary_color", 0, MaxColor, scope);
        var secondary = FormValidation.ReadOptionalInteger(colors, "secondary_color", 0, MaxColor, scope);
        var tertiary = FormValidation.ReadOptionalInteger(colors, "tertiary_color", 0, MaxColor, scope);
        return tertiary is not null
            ? new RoleColorsValue(HolographicPrimary, HolographicSecondary, HolographicTertiary)
            : new RoleColorsValue(primary, secondary, null);
    }
}
