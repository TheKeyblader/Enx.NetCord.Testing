using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Enx.NetCord.Testing.State;

// M2-11: a command invocation is checked against the commands the registry makes visible where it is invoked (ADR 0007, § 1). Every
// mismatch is the test's fault: an InvalidOperationException raised under the lock, before anything is allocated or committed, never a
// Discord error. The rules, their order and the messages are in docs/technical/interactions.md ("Validation contre le registre").
internal sealed partial class FakeDiscordState
{
    /// <summary>The interaction context of a guild (<c>GUILD</c>, <c>receiving-and-responding.mdx</c>).</summary>
    private const int GuildInteractionContext = 0;

    /// <summary>The interaction context of a DM with the bot (<c>BOT_DM</c>).</summary>
    private const int BotDmInteractionContext = 1;

    /// <summary>
    /// Finds the command an invocation names among the commands visible where it is invoked, and checks the invocation against it. Visible:
    /// the commands of the channel's guild, then the global ones a guild (context <c>GUILD</c>) or a DM with the bot (context <c>BOT_DM</c>,
    /// and <c>dm_permission</c> not <see langword="false"/>) can use; of two commands of the same type and name, the guild's wins (UR-049).
    /// Without any visible command, of any type, the command is ad hoc: <see langword="null"/>, only the structural checks apply.
    /// </summary>
    /// <param name="type">The command type (1, 2 or 3).</param>
    /// <param name="name">The command name.</param>
    /// <param name="groupName">The subcommand group the request names, or <see langword="null"/>.</param>
    /// <param name="subcommandName">The subcommand the request names, or <see langword="null"/>.</param>
    /// <param name="options">The leaf options of the request (none for a user or message command).</param>
    /// <param name="isAutocomplete">Whether the invocation is an autocompletion: required options may be missing, and the focused one must enable autocomplete.</param>
    /// <param name="channel">The channel the command is invoked in.</param>
    /// <param name="guild">The channel's guild, or <see langword="null"/> in a DM.</param>
    /// <returns>The registered command, or <see langword="null"/> for an ad hoc command.</returns>
    /// <exception cref="InvalidOperationException">The invocation does not match the visible commands.</exception>
    private CommandEntity? ResolveInvokedCommandUnderLock(
        int type,
        string name,
        string? groupName,
        string? subcommandName,
        ImmutableArray<InteractionOptionInput> options,
        bool isAutocomplete,
        ChannelEntity channel,
        GuildEntity? guild)
    {
        var label = CommandLabel(type, name);
        var registered = FindRegisteredCommandUnderLock(type, name, guild?.Id);
        if (registered is { GuildId: null } && !IsGlobalCommandUsable(registered.Definition, guild is not null))
        {
            throw new InvalidOperationException(guild is null
                ? $"The global {label} cannot be used in the DM channel {channel.Id}: its contexts {FormatContexts(registered.Definition)} do not include BOT_DM (1), or its dm_permission is false."
                : $"The global {label} cannot be used in the guild {guild.Id}: its contexts {FormatContexts(registered.Definition)} do not include GUILD (0).");
        }

        if (registered is null)
        {
            var visible = VisibleCommandsUnderLock(guild);
            if (visible.Count == 0)
            {
                // Ad hoc (ADR 0007, § 1): nothing is registered where the command is invoked.
                return null;
            }

            throw new InvalidOperationException(
                $"The {label} is not one of the commands visible in the channel {channel.Id}: {string.Join(", ", visible.Select(c => CommandLabel(c.Definition.Type, c.Definition.Name)))}. "
                + "Register it (or fix the name and type of the request), or invoke it where no command is registered to use an ad hoc command.");
        }

        if (type == CommandType.ChatInput)
        {
            var leafDefinitions = ResolveCommandPathOrThrow(registered.Definition, groupName, subcommandName, label);
            CheckOptionsAgainstDefinition(leafDefinitions, options, isAutocomplete, InvocationLabel(label, groupName, subcommandName));
        }

        return registered;
    }

    /// <summary>
    /// The commands visible where an interaction is invoked, as a user would see them: the guild's own commands, then the usable global ones
    /// that no guild command of the same type and name hides, ordered by type then list order. Call only under the lock.
    /// </summary>
    private List<CommandEntity> VisibleCommandsUnderLock(GuildEntity? guild)
    {
        List<CommandEntity> own = guild is null ? [] : [.. _commands.Values.Where(command => command.GuildId == guild.Id)];
        var global = _commands.Values.Where(command => command.GuildId is null
            && IsGlobalCommandUsable(command.Definition, guild is not null)
            && !own.Exists(o => o.Definition.Type == command.Definition.Type && string.Equals(o.Definition.Name, command.Definition.Name, StringComparison.Ordinal)));
        return [.. own.Concat(global).OrderBy(command => command.Definition.Type).ThenBy(command => command.GuildId is null).ThenBy(command => command.Ordinal)];
    }

    /// <summary>
    /// Whether a global command can be used in a guild (context <c>GUILD</c>) or in a DM with the bot (context <c>BOT_DM</c> and the deprecated
    /// <c>dm_permission</c>). The installation contexts (<c>integration_types</c>) are not read: the fake models a guild installation only (M2-13).
    /// </summary>
    private static bool IsGlobalCommandUsable(CommandDefinition definition, bool inGuild)
        => inGuild
            ? definition.Contexts.Items.Contains(GuildInteractionContext)
            : definition.Contexts.Items.Contains(BotDmInteractionContext) && definition.DmPermission;

    /// <summary>The options of the leaf a request names: the command, a subcommand, or a subcommand of a group.</summary>
    /// <exception cref="InvalidOperationException">The path names no leaf of the definition.</exception>
    private static EquatableArray<CommandOptionValue> ResolveCommandPathOrThrow(CommandDefinition definition, string? groupName, string? subcommandName, string label)
    {
        var top = definition.Options;
        var branches = top.Where(o => o.Type is CommandOptionType.SubCommand or CommandOptionType.SubCommandGroup).ToList();
        if (subcommandName is null)
        {
            if (branches.Count > 0)
            {
                throw new InvalidOperationException(
                    $"The {label} has subcommands: it cannot be invoked alone. Name one of {FormatPaths(definition.Name, branches)}.");
            }

            return top;
        }

        if (groupName is null)
        {
            var sub = branches.Find(o => string.Equals(o.Name, subcommandName, StringComparison.Ordinal));
            return sub switch
            {
                { Type: CommandOptionType.SubCommand } => sub.Options,
                { Type: CommandOptionType.SubCommandGroup } => throw new InvalidOperationException(
                    $"'{subcommandName}' is a subcommand group of the {label}, not a subcommand. Name one of {FormatPaths(definition.Name, [sub])}."),
                _ => throw new InvalidOperationException(branches.Count == 0
                    ? $"The {label} has no subcommand: invoke it as '{definition.Name}'."
                    : $"The {label} has no subcommand '{subcommandName}'. Name one of {FormatPaths(definition.Name, branches)}."),
            };
        }

        var group = branches.Find(o => o.Type == CommandOptionType.SubCommandGroup && string.Equals(o.Name, groupName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(branches.Count == 0
                ? $"The {label} has no subcommand group: invoke it as '{definition.Name}'."
                : $"The {label} has no subcommand group '{groupName}'. Name one of {FormatPaths(definition.Name, branches)}.");
        var leaf = group.Options.FirstOrDefault(o => o.Type == CommandOptionType.SubCommand && string.Equals(o.Name, subcommandName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                $"The subcommand group '{groupName}' of the {label} has no subcommand '{subcommandName}'. Name one of {FormatPaths(definition.Name, [group])}.");
        return leaf.Options;
    }

    /// <summary>
    /// Checks the leaf options of a request against their definitions, in this order: each option is defined, with the same type (the
    /// <c>With…</c> method matching it); required options are all given (not for an autocompletion); the focused option enables autocomplete;
    /// every other value is one of the choices and within the bounds (<c>min_value</c>/<c>max_value</c>, <c>min_length</c>/<c>max_length</c>);
    /// a channel is of one of the <c>channel_types</c>. The focused option's partial input is checked by nothing but its type.
    /// </summary>
    private void CheckOptionsAgainstDefinition(
        EquatableArray<CommandOptionValue> definitions, ImmutableArray<InteractionOptionInput> options, bool isAutocomplete, string label)
    {
        foreach (var option in options)
        {
            var definition = definitions.FirstOrDefault(d => string.Equals(d.Name, option.Name, StringComparison.Ordinal))
                ?? throw new InvalidOperationException(definitions.Count == 0
                    ? $"The {label} has no option, but the request gives '{option.Name}'."
                    : $"The {label} has no option '{option.Name}'. Its options are {FormatOptionNames(definitions)}.");
            if (definition.Type != option.Type)
            {
                throw new InvalidOperationException(
                    $"The option '{option.Name}' of the {label} is {OptionTypeName(definition.Type)}, but the request gives {OptionTypeName(option.Type)}"
                    + (MethodOf(definition.Type) is { } method ? $": fill it with {method}." : "."));
            }
        }

        if (!isAutocomplete)
        {
            var missing = definitions.Where(d => d.Required && !options.Any(o => string.Equals(o.Name, d.Name, StringComparison.Ordinal))).ToList();
            if (missing.Count > 0)
            {
                throw new InvalidOperationException(
                    $"The {label} requires {FormatOptionNames(missing)}, which the request does not give.");
            }
        }

        foreach (var option in options)
        {
            var definition = definitions.First(d => string.Equals(d.Name, option.Name, StringComparison.Ordinal));
            if (option.Focused)
            {
                if (!definition.Autocomplete)
                {
                    throw new InvalidOperationException(
                        $"The option '{option.Name}' of the {label} does not enable autocomplete: Discord sends no autocompletion for it.");
                }

                continue;
            }

            CheckOptionValue(definition, option, label);
        }
    }

    /// <summary>Checks one filled value against its definition: choices, bounds, channel types.</summary>
    private void CheckOptionValue(CommandOptionValue definition, InteractionOptionInput option, string label)
    {
        var where = $"the option '{option.Name}' of the {label}";
        if (definition.Choices.Count > 0)
        {
            var offered = option.Type switch
            {
                CommandOptionType.String => definition.Choices.Any(c => string.Equals(c.Text, option.String, StringComparison.Ordinal)),
                CommandOptionType.Integer => definition.Choices.Any(c => c.Number is { } n && n.Value == option.Integer),
                CommandOptionType.Number => definition.Choices.Any(c => c.Number is { } n && n.Value == option.Number),
                _ => true,
            };
            if (!offered)
            {
                throw new InvalidOperationException(
                    $"The value {FormatValue(option)} of {where} is not one of its choices: {FormatChoices(definition.Choices)}.");
            }
        }

        switch (option.Type)
        {
            case CommandOptionType.Integer or CommandOptionType.Number:
                var value = option.Type == CommandOptionType.Integer ? option.Integer : option.Number;
                if (definition.MinValue is { } min && value < min.Value)
                {
                    throw new InvalidOperationException($"The value {FormatValue(option)} of {where} is below its min_value {min}.");
                }

                if (definition.MaxValue is { } max && value > max.Value)
                {
                    throw new InvalidOperationException($"The value {FormatValue(option)} of {where} is above its max_value {max}.");
                }

                break;

            case CommandOptionType.String:
                var length = option.String?.Length ?? 0;
                if (definition.MinLength is { } minLength && length < minLength)
                {
                    throw new InvalidOperationException($"The value of {where} has {length} characters, fewer than its min_length {minLength}.");
                }

                if (definition.MaxLength is { } maxLength && length > maxLength)
                {
                    throw new InvalidOperationException($"The value of {where} has {length} characters, more than its max_length {maxLength}.");
                }

                break;

            case CommandOptionType.Channel when definition.ChannelTypes.Count > 0 && _channels.TryGetValue(option.Id, out var chosen):
                // A channel that does not exist is reported by the resolution of the options, with the other entities.
                if (!definition.ChannelTypes.Items.Contains((int)chosen.Kind))
                {
                    throw new InvalidOperationException(
                        $"The channel {option.Id} of {where} is of type {(int)chosen.Kind} ({chosen.Kind}), not one of its channel_types [{string.Join(", ", definition.ChannelTypes)}].");
                }

                break;
        }
    }

    private static string CommandLabel(int type, string name) => type switch
    {
        CommandType.ChatInput => $"slash command '/{name}'",
        CommandType.User => $"user command '{name}'",
        CommandType.Message => $"message command '{name}'",
        CommandType.PrimaryEntryPoint => $"entry point command '{name}'",
        _ => $"command '{name}' of type {type}",
    };

    private static string InvocationLabel(string label, string? groupName, string? subcommandName)
        => subcommandName is null ? label : $"{label} ({string.Join(' ', new[] { groupName, subcommandName }.OfType<string>())})";

    private static string FormatContexts(CommandDefinition definition) => $"[{string.Join(", ", definition.Contexts)}]";

    private static string FormatPaths(string commandName, IEnumerable<CommandOptionValue> branches)
    {
        var paths = new List<string>();
        foreach (var branch in branches)
        {
            if (branch.Type == CommandOptionType.SubCommand)
            {
                paths.Add($"'{commandName} {branch.Name}'");
                continue;
            }

            paths.AddRange(branch.Options.Where(o => o.Type == CommandOptionType.SubCommand).Select(o => $"'{commandName} {branch.Name} {o.Name}'"));
        }

        return string.Join(", ", paths);
    }

    private static string FormatOptionNames(IEnumerable<CommandOptionValue> definitions)
        => string.Join(", ", definitions.Select(d => $"'{d.Name}' ({OptionTypeName(d.Type)}{(d.Required ? ", required" : string.Empty)})"));

    private static string FormatChoices(EquatableArray<CommandChoiceValue> choices)
    {
        var builder = new StringBuilder();
        foreach (var choice in choices)
        {
            if (builder.Length > 0)
            {
                builder.Append(", ");
            }

            builder.Append(choice.Text is { } text ? $"\"{text}\"" : choice.Number?.ToString()).Append(" (").Append(choice.Name).Append(')');
        }

        return builder.ToString();
    }

    private static string FormatValue(InteractionOptionInput option) => option.Type switch
    {
        CommandOptionType.String => $"\"{option.String}\"",
        CommandOptionType.Integer => option.Integer.ToString(CultureInfo.InvariantCulture),
        CommandOptionType.Number => option.Number.ToString("R", CultureInfo.InvariantCulture),
        _ => option.Id.ToString(CultureInfo.InvariantCulture),
    };

    private static string OptionTypeName(int type) => type switch
    {
        CommandOptionType.SubCommand => "a SUB_COMMAND",
        CommandOptionType.SubCommandGroup => "a SUB_COMMAND_GROUP",
        CommandOptionType.String => "a STRING",
        CommandOptionType.Integer => "an INTEGER",
        CommandOptionType.Boolean => "a BOOLEAN",
        CommandOptionType.User => "a USER",
        CommandOptionType.Channel => "a CHANNEL",
        CommandOptionType.Role => "a ROLE",
        CommandOptionType.Mentionable => "a MENTIONABLE",
        CommandOptionType.Number => "a NUMBER",
        CommandOptionType.Attachment => "an ATTACHMENT",
        _ => $"an option of type {type}",
    };

    private static string? MethodOf(int type) => type switch
    {
        CommandOptionType.String => "WithString",
        CommandOptionType.Integer => "WithInteger",
        CommandOptionType.Boolean => "WithBoolean",
        CommandOptionType.User => "WithUser",
        CommandOptionType.Channel => "WithChannel",
        CommandOptionType.Role => "WithRole",
        CommandOptionType.Mentionable => "WithMentionable",
        CommandOptionType.Number => "WithNumber",
        CommandOptionType.Attachment => "WithAttachment",
        _ => null,
    };
}
