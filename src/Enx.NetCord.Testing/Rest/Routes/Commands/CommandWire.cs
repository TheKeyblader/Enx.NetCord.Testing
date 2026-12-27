using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Commands;

/// <summary>Projects detached commands and their permissions into the Discord <c>ApplicationCommandResponse</c> and <c>CommandPermissionsResponse</c>.</summary>
internal static class CommandWire
{
    /// <summary>Projects a command with its full localization dictionaries (every route but the list ones); the <c>*_localized</c> fields stay absent.</summary>
    /// <param name="command">The command.</param>
    /// <returns>The DTO.</returns>
    public static ApplicationCommandResponse ToResponse(CommandSnapshot command) => ToResponse(command, CommandLocalization.Full);

    /// <summary>Projects a command for a read of the list routes (<c>GET …/commands</c>).</summary>
    /// <param name="command">The command.</param>
    /// <param name="localization">What to write of the localizations.</param>
    /// <returns>The DTO.</returns>
    public static ApplicationCommandResponse ToResponse(CommandSnapshot command, CommandLocalization localization)
    {
        var definition = command.Definition;
        return new ApplicationCommandResponse
        {
            Id = Text(command.Id),
            ApplicationId = Text(command.ApplicationId),
            Version = Text(command.Version),
            DefaultMemberPermissions = definition.DefaultMemberPermissions?.ToString(CultureInfo.InvariantCulture),
            Type = definition.Type,
            Name = definition.Name,
            NameLocalized = localization.Localized(definition.NameLocalizations),
            NameLocalizations = localization.DictionaryOf(definition.NameLocalizations),
            Description = definition.Description,
            DescriptionLocalized = localization.Localized(definition.DescriptionLocalizations),
            DescriptionLocalizations = localization.DictionaryOf(definition.DescriptionLocalizations),
            GuildId = command.GuildId is { } guildId ? Text(guildId) : null,
            DmPermission = definition.DmPermission,
            Contexts = [.. definition.Contexts],
            IntegrationTypes = [.. definition.IntegrationTypes],
            Options = definition.Options.Count == 0 ? null : [.. definition.Options.Select(option => ToOption(option, localization))],
            Nsfw = definition.Nsfw,
            Handler = definition.Handler,
        };
    }

    /// <summary>Projects the permission overwrites of a command in a guild.</summary>
    /// <param name="permissions">The overwrites.</param>
    /// <returns>The DTO.</returns>
    public static CommandPermissionsResponse ToResponse(CommandPermissionsSnapshot permissions) =>
        new()
        {
            Id = Text(permissions.CommandId),
            ApplicationId = Text(permissions.ApplicationId),
            GuildId = Text(permissions.GuildId),
            Permissions =
            [
                .. permissions.Permissions.Select(entry => new CommandPermissionResponse
                {
                    Id = Text(entry.Id),
                    Type = entry.Type,
                    Permission = entry.Permission,
                }),
            ],
        };

    private static ApplicationCommandOptionResponse ToOption(CommandOptionValue option, CommandLocalization localization) =>
        new()
        {
            Type = option.Type,
            Name = option.Name,
            NameLocalized = localization.Localized(option.NameLocalizations),
            NameLocalizations = localization.DictionaryOf(option.NameLocalizations),
            Description = option.Description,
            DescriptionLocalized = localization.Localized(option.DescriptionLocalizations),
            DescriptionLocalizations = localization.DictionaryOf(option.DescriptionLocalizations),
            Required = option.Required ? true : null,
            Choices = option.Choices.Count == 0 ? null : [.. option.Choices.Select(choice => ToChoice(choice, localization))],
            Options = option.Options.Count == 0 ? null : [.. option.Options.Select(nested => ToOption(nested, localization))],
            ChannelTypes = option.ChannelTypes.Count == 0 ? null : [.. option.ChannelTypes],
            MinValue = ToNode(option.MinValue),
            MaxValue = ToNode(option.MaxValue),
            MinLength = option.MinLength,
            MaxLength = option.MaxLength,
            Autocomplete = option.Autocomplete ? true : null,
            FileTypes = option.FileTypes.Count == 0 ? null : [.. option.FileTypes],
        };

    private static ApplicationCommandChoiceResponse ToChoice(CommandChoiceValue choice, CommandLocalization localization) =>
        new()
        {
            Name = choice.Name,
            NameLocalized = localization.Localized(choice.NameLocalizations),
            NameLocalizations = localization.DictionaryOf(choice.NameLocalizations),
            Value = choice.Text is { } text
                ? JsonValue.Create(text)
                : ToNode(choice.Number) ?? throw new InvalidOperationException("A choice has a text or a number."),
        };

    // An integer option's bound is a JSON integer, a number option's a JSON number: the contract tells them apart.
    private static JsonNode? ToNode(CommandNumber? number) =>
        number is { } value ? (value.IsInteger ? JsonValue.Create(value.AsInteger) : JsonValue.Create(value.Value)) : null;

    private static string Text(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
