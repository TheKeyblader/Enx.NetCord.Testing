using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Commands;

/// <summary>The validated IDs of an application command route.</summary>
/// <param name="ApplicationId">The <c>application_id</c> of the route.</param>
/// <param name="GuildId">The <c>guild_id</c> of a guild route, or <see langword="null"/> for a global one.</param>
/// <param name="CommandId">The <c>command_id</c> of the route, or <c>0</c> when it has none.</param>
internal sealed record CommandRoute(ulong ApplicationId, ulong? GuildId, ulong CommandId);

/// <summary>The validated request of <c>GET …/commands</c>.</summary>
/// <param name="Route">The IDs.</param>
/// <param name="Localization">What to write of the localizations: the dictionaries (<c>with_localizations</c>), or the text of the requester's locale.</param>
internal sealed record CommandListRequest(CommandRoute Route, CommandLocalization Localization);

/// <summary>The validated request of <c>POST …/commands</c>.</summary>
/// <param name="Route">The IDs.</param>
/// <param name="Definition">The command to create or replace.</param>
internal sealed record CommandUpsertRequest(CommandRoute Route, CommandDefinition Definition);

/// <summary>The validated request of <c>PATCH …/commands/{command_id}</c>.</summary>
/// <param name="Route">The IDs.</param>
/// <param name="Patch">The update.</param>
internal sealed record CommandPatchRequest(CommandRoute Route, CommandPatch Patch);

/// <summary>The validated request of <c>PUT …/commands</c>.</summary>
/// <param name="Route">The IDs.</param>
/// <param name="Entries">The new list, in the order received.</param>
internal sealed record CommandOverwriteRequest(CommandRoute Route, ImmutableArray<CommandOverwrite> Entries);

/// <summary>
/// Structural validators of the application command routes (ADR 0005, step 3): no state is read. The spec's request schemas
/// (<c>ApplicationCommandCreateRequest</c>, <c>ApplicationCommandUpdateRequest</c>, <c>ApplicationCommandPatchRequestPartial</c>) and
/// <c>application-commands.mdx</c> give the rules; whether the application, the guild or the command exist, the most commands per type and what
/// depends on the type of a patched command are decided by the state. Codes of field errors Discord does not document are hypotheses
/// (<c>docs/parity/errors.md</c>).
/// </summary>
internal static class CommandValidators
{
    internal const int MaxOptions = 25;
    internal const int MaxChoices = 25;
    internal const int MaxBulkCommands = 130;
    internal const int MaxStringLength = 6000;
    internal const int MaxFileTypes = 10;
    internal const long MaxPermissions = 18014398509481983;

    // Any integer between -2^53+1 and 2^53-1 (INTEGER options); NUMBER options are doubles between -2^53 and 2^53.
    private const long MaxSafeInteger = 9007199254740991;

    private static readonly int[] OptionTypes = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    // The channel types of the spec's `ChannelTypes` (0-5, 10-15) and 16, GUILD_MEDIA (channel.mdx), which the spec's enumeration lacks. Not the
    // enumeration observed for a channel's type (6 and 21 too): the BASE_TYPE_CHOICES refusal of a command option is an older hypothesis, left as is.
    private static ReadOnlySpan<int> ChannelTypeValues => FormValidation.CommandChannelTypes;

    // The locales of reference.mdx#locales: the keys the localization dictionaries accept.
    private static readonly HashSet<string> Locales = new(StringComparer.Ordinal)
    {
        "id",
        "da",
        "de",
        "en-GB",
        "en-US",
        "es-ES",
        "es-419",
        "fr",
        "hr",
        "it",
        "lt",
        "hu",
        "nl",
        "no",
        "pl",
        "pt-BR",
        "ro",
        "fi",
        "sv-SE",
        "vi",
        "tr",
        "cs",
        "el",
        "bg",
        "ru",
        "uk",
        "hi",
        "th",
        "zh-CN",
        "ja",
        "zh-TW",
        "ko",
    };

    /// <summary>Validates the IDs of a route with no body (<c>GET</c> and <c>DELETE</c>, and the permission routes): <see cref="CommandRoute"/> payload.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The route, or <c>50035</c>.</returns>
    public static RestValidation ValidateRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        return errors.IsEmpty ? RestValidation.Valid(route) : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>
    /// Validates <c>GET …/commands</c>: the route IDs and the boolean query <c>with_localizations</c> (default <see langword="false"/>). Without it the
    /// dictionaries are left out and the <c>*_localized</c> fields of the requester's locale
    /// (<see cref="FakeRestRequest.Locale"/>) are written instead. A <see cref="CommandListRequest"/> payload.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The route and the localization, or <c>50035</c>.</returns>
    public static RestValidation ValidateList(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        var withLocalizations = FormValidation.ReadQueryBoolean(request, "with_localizations", errors) ?? false;
        return errors.IsEmpty
            ? RestValidation.Valid(
                new CommandListRequest(route, new CommandLocalization { WithDictionaries = withLocalizations, Locale = request.Locale })
            )
            : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>
    /// Validates <c>POST …/commands</c>: <c>name</c> (1-32, the pattern of the type) and, for a slash or entry point command, <c>description</c>
    /// (1-100) are required; the other fields are optional. A <see cref="CommandUpsertRequest"/> payload.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The definition, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateUpsert(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            var definition = ReadDefinition(document.RootElement, errors, route.GuildId is not null, out _);
            return errors.IsEmpty && definition is not null
                ? RestValidation.Valid(new CommandUpsertRequest(route, definition))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>PATCH …/commands/{command_id}</c> (<c>ApplicationCommandPatchRequestPartial</c>): every field is optional. A field sent as <c>null</c>
    /// clears the ones that can be cleared (localizations, options, <c>default_member_permissions</c>). A <see cref="CommandPatchRequest"/> payload.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The update, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidatePatch(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return errors.IsEmpty ? error : DiscordError.InvalidFormBody(errors);
        }

        using (document)
        {
            var root = document.RootElement;
            string? name = null;
            if (
                FormValidation.ReadNullableString(root, "name", errors, out _) is { } sentName
                && FormValidation.CheckLength(sentName, "name", CommandRules.NameMinLength, CommandRules.NameMaxLength, errors)
            )
            {
                name = sentName;
            }

            var description = FormValidation.ReadNullableString(root, "description", errors, out _);
            if (description is not null)
            {
                FormValidation.CheckMaxLength(description, "description", CommandRules.DescriptionMaxLength, errors);
            }

            var nameLocalizations = ReadLocalizations(
                root,
                "name_localizations",
                CommandRules.NameMaxLength,
                errors,
                out var nameLocalizationsSet
            );
            var descriptionLocalizations = ReadLocalizations(
                root,
                "description_localizations",
                CommandRules.DescriptionMaxLength,
                errors,
                out var descriptionLocalizationsSet
            );

            // `options: null` clears the options; an array replaces them (a value of another type is reported by the reader).
            Change<EquatableArray<CommandOptionValue>?> optionsChange = default;
            if (root.TryGetProperty("options", out var optionsElement))
            {
                optionsChange =
                    optionsElement.ValueKind == JsonValueKind.Null
                        ? Change<EquatableArray<CommandOptionValue>?>.To(null)
                        : Change<EquatableArray<CommandOptionValue>?>.To(ReadOptions(root, errors, OptionContext.Command));
            }

            var permissions = ReadDefaultMemberPermissions(root, errors, out var permissionsSet);
            var handler = ReadHandler(root, errors);

            var patch = new CommandPatch(
                name,
                nameLocalizationsSet ? Change<EquatableArray<LocalizedText>?>.To(nameLocalizations) : default,
                description,
                descriptionLocalizationsSet ? Change<EquatableArray<LocalizedText>?>.To(descriptionLocalizations) : default,
                optionsChange,
                permissionsSet ? Change<ulong?>.To(permissions) : default,
                FormValidation.ReadOptionalBoolean(root, "dm_permission", errors),
                ReadChoiceIntegers(root, "contexts", [0, 1, 2], errors),
                ReadChoiceIntegers(root, "integration_types", [0, 1], errors),
                FormValidation.ReadOptionalBoolean(root, "nsfw", errors),
                handler
            );
            return errors.IsEmpty ? RestValidation.Valid(new CommandPatchRequest(route, patch)) : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>
    /// Validates <c>PUT …/commands</c>: a JSON array of at most 130 <c>ApplicationCommandUpdateRequest</c> (<c>null</c> is an empty list). Each entry is read
    /// like <see cref="ValidateUpsert"/> and may carry the <c>id</c> of the command it replaces; two entries may not share a type and name, nor an
    /// <c>id</c>. Errors are keyed by array index (<c>0.name</c>). A <see cref="CommandOverwriteRequest"/> payload.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The new list, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateOverwrite(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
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
            var root = document.RootElement;
            if (root.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null))
            {
                FormValidation.AddBadType(errors, string.Empty, "array");
                return DiscordError.InvalidFormBody(errors);
            }

            var entries = ImmutableArray.CreateBuilder<CommandOverwrite>();
            if (root.ValueKind == JsonValueKind.Array)
            {
                if (!FormValidation.CheckMaxCount(root.GetArrayLength(), string.Empty, MaxBulkCommands, errors))
                {
                    return DiscordError.InvalidFormBody(errors);
                }

                var names = new HashSet<(int Type, string Name)>();
                var ids = new HashSet<ulong>();
                var index = 0;
                foreach (var element in root.EnumerateArray())
                {
                    var scope = errors.Scope(index.ToString(CultureInfo.InvariantCulture));
                    index++;
                    if (element.ValueKind != JsonValueKind.Object)
                    {
                        scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                        continue;
                    }

                    var definition = ReadDefinition(element, scope, route.GuildId is not null, out var id);
                    if (definition is null)
                    {
                        continue;
                    }

                    if (!names.Add((definition.Type, definition.Name)))
                    {
                        DiscordError.AddDuplicateCommandName(scope, "name");
                    }

                    if (id is { } entryId && !ids.Add(entryId))
                    {
                        scope.Add("id", "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
                    }

                    entries.Add(new CommandOverwrite(definition, id));
                }
            }

            return errors.IsEmpty
                ? RestValidation.Valid(new CommandOverwriteRequest(route, entries.ToImmutable()))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    private static CommandRoute ReadRoute(FakeRestRequest request, FormErrors errors) =>
        new(
            FormValidation.ReadRouteSnowflake(request, "application_id", errors),
            request.RouteParameters.ContainsKey("guild_id") ? FormValidation.ReadRouteSnowflake(request, "guild_id", errors) : null,
            request.RouteParameters.ContainsKey("command_id") ? FormValidation.ReadRouteSnowflake(request, "command_id", errors) : 0
        );

    // ----- the definition of a command --------------------------------------------------------

    // Reads a whole definition (create, replace). Returns null when the type or the name is unusable (an error was added). `id` is the optional
    // `id` of a bulk entry.
    private static CommandDefinition? ReadDefinition(JsonElement root, FormErrors errors, bool isGuildScope, out ulong? id)
    {
        id = null;
        if (
            root.TryGetProperty("id", out var idElement)
            && idElement.ValueKind != JsonValueKind.Null
            && FormValidation.TryReadSnowflake(idElement, "id", errors, out var parsedId)
        )
        {
            id = parsedId;
        }

        var allowedTypes = isGuildScope ? new[] { 1, 2, 3 } : [1, 2, 3, 4];
        var type = FormValidation.ReadOptionalInteger(root, "type", int.MinValue, int.MaxValue, errors) ?? CommandType.ChatInput;
        if (!allowedTypes.Contains(type))
        {
            FormValidation.AddChoices(errors, "type", allowedTypes);
            return null;
        }

        var valid = true;
        string name = string.Empty;
        if (!root.TryGetProperty("name", out var nameElement) || nameElement.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "name");
            valid = false;
        }
        else if (nameElement.ValueKind != JsonValueKind.String)
        {
            FormValidation.AddBadType(errors, "name", "string");
            valid = false;
        }
        else
        {
            name = nameElement.GetString()!;
            if (!FormValidation.CheckLength(name, "name", CommandRules.NameMinLength, CommandRules.NameMaxLength, errors))
            {
                valid = false;
            }
            else if (!CommandRules.IsValidCommandName(type, name))
            {
                DiscordError.AddInvalidCommandName(errors, "name");
                valid = false;
            }
        }

        var nameLocalizations = ReadLocalizations(root, "name_localizations", CommandRules.NameMaxLength, errors, out _);
        var hasDescription = CommandRules.HasDescription(type);
        var description = string.Empty;
        var descriptionText = FormValidation.ReadNullableString(root, "description", errors, out var descriptionSent);
        if (hasDescription)
        {
            if (descriptionText is null)
            {
                // Absent and null both mean "no description", which a slash or entry point command cannot have; a wrong type was reported already.
                if (descriptionSent || !root.TryGetProperty("description", out _))
                {
                    FormValidation.AddRequired(errors, "description");
                    valid = false;
                }
            }
            else if (FormValidation.CheckLength(descriptionText, "description", 1, CommandRules.DescriptionMaxLength, errors))
            {
                description = descriptionText;
            }
            else
            {
                valid = false;
            }
        }

        var descriptionLocalizations = ReadLocalizations(
            root,
            "description_localizations",
            CommandRules.DescriptionMaxLength,
            errors,
            out _
        );
        var options =
            type == CommandType.ChatInput ? ReadOptions(root, errors, OptionContext.Command) : EquatableArray<CommandOptionValue>.Empty;
        var permissions = ReadDefaultMemberPermissions(root, errors, out _);
        var dmPermission = FormValidation.ReadOptionalBoolean(root, "dm_permission", errors);
        var contexts = ReadChoiceIntegers(root, "contexts", [0, 1, 2], errors);
        var integrationTypes = ReadChoiceIntegers(root, "integration_types", [0, 1], errors);
        var nsfw = FormValidation.ReadOptionalBoolean(root, "nsfw", errors);
        var handler = ReadHandler(root, errors);

        if (!valid)
        {
            return null;
        }

        var definition = new CommandDefinition(
            type,
            name,
            nameLocalizations,
            description,
            hasDescription ? descriptionLocalizations : null,
            options,
            permissions,
            dmPermission ?? true,
            contexts ?? new EquatableArray<int>([0, 1, 2]),
            integrationTypes ?? new EquatableArray<int>([0]),
            nsfw ?? false,
            type == CommandType.PrimaryEntryPoint ? handler ?? 1 : null
        );

        // The size is of the whole definition, so it is judged once every part has been read (a part that failed reports its own error).
        if (CommandRules.SizeOf(definition) > CommandRules.MaxSize)
        {
            DiscordError.AddCommandTooLarge(errors, string.Empty);
        }

        return definition;
    }

    private static int? ReadHandler(JsonElement root, FormErrors errors)
    {
        var handler = FormValidation.ReadOptionalInteger(root, "handler", int.MinValue, int.MaxValue, errors);
        if (handler is not null && handler is not (1 or 2))
        {
            FormValidation.AddChoices(errors, "handler", [1, 2]);
            return null;
        }

        return handler;
    }

    // `default_member_permissions`: a stringified bitfield (NetCord, the docs) or an integer (the spec, 0..2^54-1); `null` clears it.
    private static ulong? ReadDefaultMemberPermissions(JsonElement root, FormErrors errors, out bool present)
    {
        present = false;
        if (!root.TryGetProperty("default_member_permissions", out var element))
        {
            return null;
        }

        present = true;
        if (element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var raw = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
        if (raw is null || !long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            errors.Add("default_member_permissions", "BIGINT_TYPE_COERCE", $"Value \"{raw ?? element.GetRawText()}\" is not int64.");
            present = false;
            return null;
        }

        if (value > MaxPermissions)
        {
            errors.Add(
                "default_member_permissions",
                "NUMBER_TYPE_MAX",
                $"int value should be less than or equal to {MaxPermissions.ToString(CultureInfo.InvariantCulture)}."
            );
            present = false;
            return null;
        }

        return (ulong)value;
    }

    // A localization dictionary: at most 34 locales, each a known one, each text within the same length bounds as the field it translates.
    // Absent gives null; `null` gives null with `isSet`, so a patch can clear it. An empty object is the same as none.
    private static EquatableArray<LocalizedText>? ReadLocalizations(
        JsonElement root,
        string name,
        int maxLength,
        FormErrors errors,
        out bool isSet
    )
    {
        isSet = root.TryGetProperty(name, out var element);
        if (!isSet || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add(name, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
            isSet = false;
            return null;
        }

        var entries = new List<LocalizedText>();
        foreach (var property in element.EnumerateObject())
        {
            var path = $"{name}.{property.Name}";
            if (!Locales.Contains(property.Name))
            {
                errors.Add(
                    path,
                    "BASE_TYPE_CHOICES",
                    $"Value must be one of ({string.Join(", ", Locales.Order(StringComparer.Ordinal))})."
                );
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                FormValidation.AddBadType(errors, path, "string");
                continue;
            }

            var text = property.Value.GetString()!;
            if (FormValidation.CheckLength(text, path, 1, maxLength, errors))
            {
                entries.Add(new LocalizedText(property.Name, text));
            }
        }

        // Sorted by locale: two dictionaries with the same entries are the same definition, whatever the order the client wrote them in.
        return entries.Count == 0
            ? null
            : EquatableArray<LocalizedText>.From(entries.OrderBy(entry => entry.Locale, StringComparer.Ordinal));
    }

    // `contexts` and `integration_types`: a non-empty set of integers from a fixed list.
    private static EquatableArray<int>? ReadChoiceIntegers(JsonElement root, string name, int[] allowed, FormErrors errors)
    {
        if (!FormValidation.TryReadArray(root, name, errors, out var array))
        {
            return null;
        }

        if (array.GetArrayLength() == 0)
        {
            errors.Add(
                name,
                "BASE_TYPE_BAD_LENGTH",
                $"Must be between 1 and {allowed.Length.ToString(CultureInfo.InvariantCulture)} in length."
            );
            return null;
        }

        var values = new List<int>();
        var valid = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"{name}.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (!TryReadInteger(item, path, errors, out var value))
            {
                valid = false;
            }
            else if (!allowed.Contains(value))
            {
                FormValidation.AddChoices(errors, path, allowed);
                valid = false;
            }
            else
            {
                values.Add(value);
            }
        }

        if (valid && values.Distinct().Count() != values.Count)
        {
            errors.Add(name, "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
            return null;
        }

        return valid ? EquatableArray<int>.From(values) : null;
    }

    // ----- options ---------------------------------------------------------------------------

    private enum OptionContext
    {
        // The options of a command: every type may appear, but subcommands and groups cannot be mixed with value options.
        Command,

        // The options of a group: subcommands only.
        Group,

        // The options of a subcommand: value options only.
        Subcommand,
    }

    private static EquatableArray<CommandOptionValue> ReadOptions(JsonElement parent, FormErrors errors, OptionContext context)
    {
        if (!FormValidation.TryReadArray(parent, "options", errors, out var array))
        {
            return EquatableArray<CommandOptionValue>.Empty;
        }

        if (!FormValidation.CheckMaxCount(array.GetArrayLength(), "options", MaxOptions, errors))
        {
            return EquatableArray<CommandOptionValue>.Empty;
        }

        var options = new List<CommandOptionValue>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var sawOptional = false;
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var scope = errors.Scope($"options.{index.ToString(CultureInfo.InvariantCulture)}");
            index++;
            if (element.ValueKind != JsonValueKind.Object)
            {
                scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var option = ReadOption(element, scope, context);
            if (option is null)
            {
                continue;
            }

            if (!names.Add(option.Name))
            {
                scope.Add("name", "APPLICATION_COMMAND_OPTIONS_NAME_ALREADY_EXISTS", "Option names must be unique within a command.");
            }

            if (option.Type is not (CommandOptionType.SubCommand or CommandOptionType.SubCommandGroup))
            {
                if (option.Required && sawOptional)
                {
                    scope.Add(
                        "required",
                        "APPLICATION_COMMAND_OPTIONS_REQUIRED_INVALID_ORDER",
                        "Required options must be listed before optional options."
                    );
                }

                sawOptional |= !option.Required;
            }

            options.Add(option);
        }

        if (
            context == OptionContext.Command
            && options.Any(o => o.Type is CommandOptionType.SubCommand or CommandOptionType.SubCommandGroup)
            && options.Any(o => o.Type is not (CommandOptionType.SubCommand or CommandOptionType.SubCommandGroup))
        )
        {
            errors.Add(
                "options",
                "APPLICATION_COMMAND_OPTIONS_TYPE_INVALID",
                "Subcommands and subcommand groups cannot be mixed with other options."
            );
        }

        return EquatableArray<CommandOptionValue>.From(options);
    }

    // Reads one option. Returns null when its type or name is unusable (an error was added). Only the fields of the option's type are kept.
    private static CommandOptionValue? ReadOption(JsonElement element, FormErrors errors, OptionContext context)
    {
        if (!element.TryGetProperty("type", out var typeElement) || typeElement.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "type");
            return null;
        }

        if (!TryReadInteger(typeElement, "type", errors, out var type))
        {
            return null;
        }

        var allowed = context switch
        {
            OptionContext.Group => new[] { CommandOptionType.SubCommand },
            OptionContext.Subcommand => OptionTypes.Where(t => t > CommandOptionType.SubCommandGroup).ToArray(),
            _ => OptionTypes,
        };
        if (!allowed.Contains(type))
        {
            FormValidation.AddChoices(errors, "type", allowed);
            return null;
        }

        var valid = true;
        var name = string.Empty;
        if (!element.TryGetProperty("name", out var nameElement) || nameElement.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "name");
            valid = false;
        }
        else if (nameElement.ValueKind != JsonValueKind.String)
        {
            FormValidation.AddBadType(errors, "name", "string");
            valid = false;
        }
        else
        {
            name = nameElement.GetString()!;
            if (!FormValidation.CheckLength(name, "name", CommandRules.NameMinLength, CommandRules.NameMaxLength, errors))
            {
                valid = false;
            }
            else if (!CommandRules.IsValidSlashName(name))
            {
                DiscordError.AddInvalidCommandName(errors, "name");
                valid = false;
            }
        }

        var description = string.Empty;
        if (!element.TryGetProperty("description", out var descriptionElement) || descriptionElement.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(errors, "description");
        }
        else if (descriptionElement.ValueKind != JsonValueKind.String)
        {
            FormValidation.AddBadType(errors, "description", "string");
        }
        else if (FormValidation.CheckLength(descriptionElement.GetString()!, "description", 1, CommandRules.DescriptionMaxLength, errors))
        {
            description = descriptionElement.GetString()!;
        }

        var nameLocalizations = ReadLocalizations(element, "name_localizations", CommandRules.NameMaxLength, errors, out _);
        var descriptionLocalizations = ReadLocalizations(
            element,
            "description_localizations",
            CommandRules.DescriptionMaxLength,
            errors,
            out _
        );
        var required = FormValidation.ReadOptionalBoolean(element, "required", errors) ?? false;

        var isSub = type is CommandOptionType.SubCommand or CommandOptionType.SubCommandGroup;
        var hasChoices = type is CommandOptionType.String or CommandOptionType.Integer or CommandOptionType.Number;
        var isNumeric = type is CommandOptionType.Integer or CommandOptionType.Number;

        var nested = isSub
            ? ReadOptions(element, errors, type == CommandOptionType.SubCommandGroup ? OptionContext.Group : OptionContext.Subcommand)
            : EquatableArray<CommandOptionValue>.Empty;
        var choices = hasChoices ? ReadChoices(element, type, errors) : EquatableArray<CommandChoiceValue>.Empty;
        var autocomplete = hasChoices && (FormValidation.ReadOptionalBoolean(element, "autocomplete", errors) ?? false);
        if (autocomplete && choices.Count > 0)
        {
            errors.Add(
                "autocomplete",
                "APPLICATION_COMMAND_OPTIONS_AUTOCOMPLETE_CHOICES",
                "Autocomplete may not be enabled on an option that has choices."
            );
        }

        var minValue = isNumeric ? ReadBound(element, "min_value", type, errors) : null;
        var maxValue = isNumeric ? ReadBound(element, "max_value", type, errors) : null;
        var minLength =
            type == CommandOptionType.String ? FormValidation.ReadOptionalInteger(element, "min_length", 0, MaxStringLength, errors) : null;
        var maxLength =
            type == CommandOptionType.String ? FormValidation.ReadOptionalInteger(element, "max_length", 1, MaxStringLength, errors) : null;
        CheckBoundsOrder(minValue, maxValue, "max_value", type, errors);
        if (minLength is { } shortest && maxLength is { } longest && shortest > longest)
        {
            errors.Add(
                "max_length",
                "NUMBER_TYPE_MIN",
                $"int value should be greater than or equal to {shortest.ToString(CultureInfo.InvariantCulture)}."
            );
        }

        var channelTypes = type == CommandOptionType.Channel ? ReadChannelTypes(element, errors) : EquatableArray<int>.Empty;
        var fileTypes = type == CommandOptionType.Attachment ? ReadFileTypes(element, errors) : EquatableArray<string>.Empty;

        return valid
            ? new CommandOptionValue(
                type,
                name,
                nameLocalizations,
                description,
                descriptionLocalizations,
                !isSub && required,
                choices,
                nested,
                channelTypes,
                minValue,
                maxValue,
                minLength,
                maxLength,
                autocomplete,
                fileTypes
            )
            : null;
    }

    private static EquatableArray<CommandChoiceValue> ReadChoices(JsonElement option, int type, FormErrors errors)
    {
        if (
            !FormValidation.TryReadArray(option, "choices", errors, out var array)
            || !FormValidation.CheckMaxCount(array.GetArrayLength(), "choices", MaxChoices, errors)
        )
        {
            return EquatableArray<CommandChoiceValue>.Empty;
        }

        var choices = new List<CommandChoiceValue>();
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var scope = errors.Scope($"choices.{index.ToString(CultureInfo.InvariantCulture)}");
            index++;
            if (element.ValueKind != JsonValueKind.Object)
            {
                scope.Add(string.Empty, "MODEL_TYPE_CONVERT", FormValidation.OnlyDictionariesMessage);
                continue;
            }

            var name = string.Empty;
            var valid = true;
            if (!element.TryGetProperty("name", out var nameElement) || nameElement.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(scope, "name");
                valid = false;
            }
            else if (nameElement.ValueKind != JsonValueKind.String)
            {
                FormValidation.AddBadType(scope, "name", "string");
                valid = false;
            }
            else
            {
                name = nameElement.GetString()!;
                valid = FormValidation.CheckLength(name, "name", 1, 100, scope);
            }

            var localizations = ReadLocalizations(element, "name_localizations", 100, scope, out _);
            string? text = null;
            CommandNumber? number = null;
            if (!element.TryGetProperty("value", out var value) || value.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(scope, "value");
                valid = false;
            }
            else if (type == CommandOptionType.String)
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    FormValidation.AddBadType(scope, "value", "string");
                    valid = false;
                }
                else
                {
                    text = value.GetString()!;
                    valid &= FormValidation.CheckLength(text, "value", 1, 100, scope);
                }
            }
            else if (TryReadNumber(value, "value", type, scope, out var parsed))
            {
                number = parsed;
            }
            else
            {
                valid = false;
            }

            if (valid)
            {
                choices.Add(new CommandChoiceValue(name, localizations, text, number));
            }
        }

        return EquatableArray<CommandChoiceValue>.From(choices);
    }

    // `min_value` / `max_value`: an integer of 53 bits for an INTEGER option, a double for a NUMBER one; `null` and absent are none.
    private static CommandNumber? ReadBound(JsonElement option, string name, int type, FormErrors errors)
    {
        if (!option.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return TryReadNumber(element, name, type, errors, out var number) ? number : null;
    }

    private static bool TryReadNumber(JsonElement element, string path, int type, FormErrors errors, out CommandNumber number)
    {
        number = default;
        var raw = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };
        if (type == CommandOptionType.Integer)
        {
            if (raw is not null && long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
            {
                if (integer is >= -MaxSafeInteger and <= MaxSafeInteger)
                {
                    number = new CommandNumber(integer, true);
                    return true;
                }

                errors.Add(
                    path,
                    "NUMBER_TYPE_MAX",
                    $"int value should be between -{MaxSafeInteger.ToString(CultureInfo.InvariantCulture)} and {MaxSafeInteger.ToString(CultureInfo.InvariantCulture)}."
                );
                return false;
            }

            errors.Add(path, "NUMBER_TYPE_COERCE", $"Value \"{raw ?? element.GetRawText()}\" is not int.");
            return false;
        }

        if (
            raw is not null
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
            && double.IsFinite(real)
        )
        {
            number = new CommandNumber(real, false);
            return true;
        }

        errors.Add(path, "NUMBER_TYPE_COERCE", $"Value \"{raw ?? element.GetRawText()}\" is not float.");
        return false;
    }

    // `min_value` above `max_value` leaves no value to accept. The field error (the code is a hypothesis, docs/parity/errors.md) is on `max_value`: the
    // bound that is too low, reported like any number below its minimum.
    private static void CheckBoundsOrder(CommandNumber? minValue, CommandNumber? maxValue, string path, int type, FormErrors errors)
    {
        if (minValue is not { } min || maxValue is not { } max || min.Value <= max.Value)
        {
            return;
        }

        var kind = type == CommandOptionType.Integer ? "int" : "float";
        // A whole bound is written in full ("R" would use an exponent from 1E+15); a fractional one as the shortest round-trip text.
        var text =
            type == CommandOptionType.Integer || double.IsInteger(min.Value)
                ? min.Value.ToString("F0", CultureInfo.InvariantCulture)
                : min.Value.ToString("R", CultureInfo.InvariantCulture);
        errors.Add(path, "NUMBER_TYPE_MIN", $"{kind} value should be greater than or equal to {text}.");
    }

    // `channel_types`: channel types Discord knows (the spec's `ChannelTypes` plus 16, the media channel of channel.mdx), each once.
    private static EquatableArray<int> ReadChannelTypes(JsonElement option, FormErrors errors)
    {
        if (!FormValidation.TryReadArray(option, "channel_types", errors, out var array))
        {
            return EquatableArray<int>.Empty;
        }

        var values = new List<int>();
        var valid = true;
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            var path = $"channel_types.{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
            if (!TryReadInteger(item, path, errors, out var value))
            {
                valid = false;
            }
            else if (!ChannelTypeValues.Contains(value))
            {
                FormValidation.AddChoices(errors, path, ChannelTypeValues);
                valid = false;
            }
            else
            {
                values.Add(value);
            }
        }

        if (valid && values.Distinct().Count() != values.Count)
        {
            errors.Add("channel_types", "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique.");
            valid = false;
        }

        return valid ? EquatableArray<int>.From(values) : EquatableArray<int>.Empty;
    }

    private static EquatableArray<string> ReadFileTypes(JsonElement option, FormErrors errors)
    {
        if (
            !FormValidation.TryReadArray(option, "file_types", errors, out var array)
            || !FormValidation.CheckMaxCount(array.GetArrayLength(), "file_types", MaxFileTypes, errors)
        )
        {
            return EquatableArray<string>.Empty;
        }

        var values = new List<string>();
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                values.Add(item.GetString()!);
            }
            else
            {
                FormValidation.AddBadType(errors, $"file_types.{index.ToString(CultureInfo.InvariantCulture)}", "string");
            }

            index++;
        }

        return EquatableArray<string>.From(values);
    }

    private static bool TryReadInteger(JsonElement element, string path, FormErrors errors, out int value)
    {
        var raw = element.ValueKind switch
        {
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString(),
            _ => null,
        };
        if (raw is not null && int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        errors.Add(path, "NUMBER_TYPE_COERCE", $"Value \"{raw ?? element.GetRawText()}\" is not int.");
        value = 0;
        return false;
    }
}
