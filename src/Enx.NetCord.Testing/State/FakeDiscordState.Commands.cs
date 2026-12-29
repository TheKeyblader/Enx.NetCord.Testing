using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The application command registry of M2-07: one global scope and one scope per guild, for the single application of the fake (the
// bot's). Names are unique per (type, scope). Deleting a command (or dropping it by an overwrite) deletes its permissions too, and so does
// renaming it (application-commands.mdx: "Deleting or renaming a command will permanently delete all permissions for the command").
// Discord sends no Gateway event for a command change; the facts below exist because an effective mutation commits at least one (ADR 0003).
internal sealed partial class FakeDiscordState
{
    /// <summary>The most permission overwrites one command has in a guild (<c>application-commands.mdx</c>).</summary>
    internal const int MaxCommandPermissions = 100;

    private readonly Dictionary<ulong, CommandEntity> _commands = [];

    // The permission overwrites set for a command in a guild; a command with none has no entry.
    private readonly Dictionary<(ulong GuildId, ulong CommandId), CommandPermissionsSnapshot> _commandPermissions = [];

    // The instants of the command creates of the last day, by scope (key 0: the global scope, else the guild ID); older ones are dropped when read.
    // A delete does not give a create back: the limit counts creates, not commands held.
    private readonly Dictionary<ulong, Queue<DateTimeOffset>> _commandCreates = [];

    /// <summary>The span the daily limit of command creates looks back over (a sliding window, hypothesis: docs/parity/rest.md).</summary>
    internal static readonly TimeSpan CommandCreateWindow = TimeSpan.FromDays(1);

    /// <summary>Lists the commands of a scope in list order (<c>GET …/commands</c>).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route; it must be the bot's.</param>
    /// <param name="guildId">The guild of a guild scope, or <see langword="null"/> for the global one.</param>
    /// <returns>The commands, or the refusal (<see cref="StateFailureKind.MissingAccess"/>, <see cref="StateFailureKind.UnknownGuild"/>).</returns>
    internal StateResult<ImmutableArray<CommandSnapshot>> ListApplicationCommands(StateCaller caller, ulong applicationId, ulong? guildId)
    {
        lock (_gate)
        {
            return CheckCommandScope(caller, applicationId, guildId) is { } failure ? failure : CommandsOfScope(guildId);
        }
    }

    /// <summary>Reads one command of a scope (<c>GET …/commands/{command_id}</c>).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route.</param>
    /// <param name="guildId">The guild of a guild scope, or <see langword="null"/> for the global one.</param>
    /// <param name="commandId">The command ID.</param>
    /// <returns>The command, or the refusal (<see cref="StateFailureKind.UnknownApplicationCommand"/> when this scope has none with this ID).</returns>
    internal StateResult<CommandSnapshot> GetApplicationCommand(StateCaller caller, ulong applicationId, ulong? guildId, ulong commandId)
    {
        lock (_gate)
        {
            var resolved = ResolveCommand(caller, applicationId, guildId, commandId);
            return resolved.TryGetValue(out var command) ? command.ToSnapshot() : resolved.Failure;
        }
    }

    /// <summary>
    /// Creates a command, or replaces the one of the same type and name of the scope (<c>POST …/commands</c>, the documented upsert). A
    /// replaced command keeps its <c>id</c> and gets a new <c>version</c> only when its definition really changes; a new one is refused
    /// when the scope already holds the most commands of its type.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route.</param>
    /// <param name="guildId">The guild of a guild scope, or <see langword="null"/> for the global one.</param>
    /// <param name="definition">The validated definition.</param>
    /// <returns>The command and whether it is new, or the refusal.</returns>
    internal StateResult<CommandUpsertResult> UpsertApplicationCommand(
        StateCaller caller,
        ulong applicationId,
        ulong? guildId,
        CommandDefinition definition
    )
    {
        ArgumentNullException.ThrowIfNull(definition);

        lock (_gate)
        {
            if (CheckCommandScope(caller, applicationId, guildId) is { } failure)
            {
                return failure;
            }

            var existing = FindCommandByName(guildId, definition.Type, definition.Name, except: null);
            if (existing is not null)
            {
                var changed = existing.Definition != definition;
                var version = changed ? ResolveNewId(null, ReadClock()) : existing.Version;
                if (changed)
                {
                    _assigned.Add(version);
                    DropPermissionsOfRenamed(existing, definition.Name);
                    existing.Definition = definition;
                    existing.Version = version;
                    Publish(new ApplicationCommandUpdated(NextChangeNumber(), existing.ToSnapshot()));
                }

                return new CommandUpsertResult(existing.ToSnapshot(), false);
            }

            if (CountOfType(guildId, definition.Type) >= CommandType.LimitOf(definition.Type, guildId is not null))
            {
                return new StateFailure(StateFailureKind.MaxApplicationCommands, applicationId);
            }

            var now = ReadClock();
            if (RecentCommandCreates(guildId, now) >= CommandRules.MaxDailyCreates)
            {
                return new StateFailure(StateFailureKind.MaxDailyApplicationCommandCreates, applicationId);
            }

            var id = ResolveNewId(null, now);
            _assigned.Add(id);
            var newVersion = ResolveNewId(null, now);
            _assigned.Add(newVersion);
            var created = new CommandEntity(id, applicationId, guildId, newVersion, definition, NextOrdinal());
            _commands.Add(id, created);
            RecordCommandCreate(guildId, now);
            Publish(new ApplicationCommandCreated(NextChangeNumber(), created.ToSnapshot()));
            return new CommandUpsertResult(created.ToSnapshot(), true);
        }
    }

    /// <summary>
    /// Applies a partial update to a command (<c>PATCH …/commands/{command_id}</c>): a field that was sent replaces the stored one entirely.
    /// What depends on the command's type is judged here: a new name must fit the type's pattern and be free in the scope, a new description
    /// must be 1-100 characters for a type that has one (and is ignored for the others), options only apply to a slash command.
    /// A change gives a new <c>version</c> and one <see cref="ApplicationCommandUpdated"/>; renaming drops the permissions.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route.</param>
    /// <param name="guildId">The guild of a guild scope, or <see langword="null"/> for the global one.</param>
    /// <param name="commandId">The command ID.</param>
    /// <param name="patch">The validated update.</param>
    /// <returns>The command after the update, or the refusal.</returns>
    internal StateResult<CommandSnapshot> UpdateApplicationCommand(
        StateCaller caller,
        ulong applicationId,
        ulong? guildId,
        ulong commandId,
        CommandPatch patch
    )
    {
        ArgumentNullException.ThrowIfNull(patch);

        lock (_gate)
        {
            var resolved = ResolveCommand(caller, applicationId, guildId, commandId);
            if (!resolved.TryGetValue(out var command))
            {
                return resolved.Failure;
            }

            var current = command.Definition;
            var type = current.Type;
            var name = patch.Name ?? current.Name;
            if (patch.Name is not null)
            {
                if (!CommandRules.IsValidCommandName(type, name))
                {
                    return new StateFailure(StateFailureKind.InvalidCommandName, commandId);
                }

                if (FindCommandByName(guildId, type, name, except: command) is not null)
                {
                    return new StateFailure(StateFailureKind.DuplicateCommandName, commandId);
                }
            }

            var description = current.Description;
            if (patch.Description is not null && CommandRules.HasDescription(type))
            {
                var length = patch.Description.EnumerateRunes().Count();
                if (length < 1 || length > CommandRules.DescriptionMaxLength)
                {
                    return new StateFailure(StateFailureKind.InvalidCommandDescription, commandId);
                }

                description = patch.Description;
            }

            var updated = current with
            {
                Name = name,
                NameLocalizations = patch.NameLocalizations.IsSet ? patch.NameLocalizations.Value : current.NameLocalizations,
                Description = description,
                DescriptionLocalizations =
                    patch.DescriptionLocalizations.IsSet && CommandRules.HasDescription(type)
                        ? patch.DescriptionLocalizations.Value
                        : current.DescriptionLocalizations,
                Options =
                    patch.Options.IsSet && type == CommandType.ChatInput
                        ? patch.Options.Value ?? EquatableArray<CommandOptionValue>.Empty
                        : current.Options,
                DefaultMemberPermissions = patch.DefaultMemberPermissions.IsSet
                    ? patch.DefaultMemberPermissions.Value
                    : current.DefaultMemberPermissions,
                DmPermission = patch.DmPermission ?? current.DmPermission,
                Contexts = patch.Contexts ?? current.Contexts,
                IntegrationTypes = patch.IntegrationTypes ?? current.IntegrationTypes,
                Nsfw = patch.Nsfw ?? current.Nsfw,
                Handler = type == CommandType.PrimaryEntryPoint ? patch.Handler ?? current.Handler : current.Handler,
            };

            if (updated != current)
            {
                // The fields a patch leaves are counted too: the command as it would be must fit (a part of it was judged when it was sent).
                if (CommandRules.SizeOf(updated) > CommandRules.MaxSize)
                {
                    return new StateFailure(StateFailureKind.CommandTooLarge, commandId);
                }

                var version = ResolveNewId(null, ReadClock());
                _assigned.Add(version);
                DropPermissionsOfRenamed(command, name);
                command.Definition = updated;
                command.Version = version;
                Publish(new ApplicationCommandUpdated(NextChangeNumber(), command.ToSnapshot()));
            }

            return command.ToSnapshot();
        }
    }

    /// <summary>Deletes a command and its permissions (<c>DELETE …/commands/{command_id}</c>).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route.</param>
    /// <param name="guildId">The guild of a guild scope, or <see langword="null"/> for the global one.</param>
    /// <param name="commandId">The command ID.</param>
    /// <returns>Success, or the refusal.</returns>
    internal StateResult<bool> DeleteApplicationCommand(StateCaller caller, ulong applicationId, ulong? guildId, ulong commandId)
    {
        lock (_gate)
        {
            var resolved = ResolveCommand(caller, applicationId, guildId, commandId);
            if (!resolved.TryGetValue(out var command))
            {
                return resolved.Failure;
            }

            RemoveCommandUnderLock(command);
            return true;
        }
    }

    /// <summary>
    /// Replaces the whole list of a scope (<c>PUT …/commands</c>). Entries are matched in two passes, so the result does not depend on their order:
    /// first by <c>id</c> (a command never changes type: an <c>id</c> that names a command of another type matches nothing), then by type and name
    /// among the commands no entry has claimed. A matched entry keeps the <c>id</c>; the others are new, and a command no entry names is deleted.
    /// A kept command whose definition changes, or whose rank among the kept commands changes (a pure reorder), publishes one
    /// <see cref="ApplicationCommandUpdated"/>. The list is checked as a whole before the
    /// first write (the most commands per type, nothing written when it is refused) and rendered in the order received, which also becomes the
    /// order of later reads. A kept command gets a new <c>version</c> only when its definition changes.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route.</param>
    /// <param name="guildId">The guild of a guild scope, or <see langword="null"/> for the global one.</param>
    /// <param name="entries">The validated entries: no two share a type and name, no two share an <c>id</c>.</param>
    /// <returns>The new list in the order received, or the refusal.</returns>
    internal StateResult<ImmutableArray<CommandSnapshot>> OverwriteApplicationCommands(
        StateCaller caller,
        ulong applicationId,
        ulong? guildId,
        ImmutableArray<CommandOverwrite> entries
    )
    {
        if (entries.IsDefault)
        {
            throw new ArgumentException("The entries must not be a default array.", nameof(entries));
        }

        lock (_gate)
        {
            if (CheckCommandScope(caller, applicationId, guildId) is { } failure)
            {
                return failure;
            }

            foreach (var group in entries.GroupBy(entry => entry.Definition.Type))
            {
                if (group.Count() > CommandType.LimitOf(group.Key, guildId is not null))
                {
                    return new StateFailure(StateFailureKind.MaxApplicationCommands, applicationId);
                }
            }

            // Plan first (which command each entry replaces, which IDs to allocate), so a generator fault leaves the registry untouched.
            var scope = CommandsOfScope(guildId);
            var now = ReadClock();
            // Matching is done in two passes so it never depends on the order of the entries: first by ID (only a command of the same type, a
            // command never changes type), then by (type, name) among the commands no entry has claimed.
            var matched = new CommandEntity?[entries.Length];
            var taken = new HashSet<ulong>();
            for (var i = 0; i < entries.Length; i++)
            {
                if (
                    entries[i].Id is { } id
                    && _commands.TryGetValue(id, out var byId)
                    && byId.GuildId == guildId
                    && byId.Definition.Type == entries[i].Definition.Type
                    && taken.Add(id)
                )
                {
                    matched[i] = byId;
                }
            }

            for (var i = 0; i < entries.Length; i++)
            {
                if (matched[i] is not null)
                {
                    continue;
                }

                var definition = entries[i].Definition;
                var byName = scope.FirstOrDefault(c =>
                    !taken.Contains(c.Id)
                    && c.Definition.Type == definition.Type
                    && string.Equals(c.Definition.Name, definition.Name, StringComparison.Ordinal)
                );
                if (byName is not null)
                {
                    taken.Add(byName.Id);
                    matched[i] = _commands[byName.Id];
                }
            }

            // The entries no existing command matches are creates, and only creates count towards the daily limit (an edit or an unchanged
            // command does not: application-commands.mdx, "Commands that do not already exist will count"). Refused whole, before any ID is allocated.
            var creates = matched.Count(entry => entry is null);
            if (creates > 0 && RecentCommandCreates(guildId, now) + creates > CommandRules.MaxDailyCreates)
            {
                return new StateFailure(StateFailureKind.MaxDailyApplicationCommandCreates, applicationId);
            }

            var plan = new List<(CommandOverwrite Entry, CommandEntity? Existing, ulong NewId, ulong NewVersion)>(entries.Length);
            for (var i = 0; i < entries.Length; i++)
            {
                if (matched[i] is { } existing)
                {
                    var changed = existing.Definition != entries[i].Definition;
                    plan.Add((entries[i], existing, 0, changed ? ResolveNewId(null, now) : existing.Version));
                    continue;
                }

                var newId = ResolveNewId(null, now);
                var newVersion = ResolveNewId(null, now);
                plan.Add((entries[i], null, newId, newVersion));
            }

            // The rank of a kept command among the kept commands, before and after: a pure reorder changes what a read returns, so it is a fact.
            var rankBefore = scope
                .Where(c => taken.Contains(c.Id))
                .Select((c, rank) => (c.Id, rank))
                .ToDictionary(pair => pair.Id, pair => pair.rank);
            var rankAfter = plan.Where(p => p.Existing is not null)
                .Select((p, rank) => (p.Existing!.Id, rank))
                .ToDictionary(pair => pair.Id, pair => pair.rank);

            foreach (var gone in scope.Where(c => !taken.Contains(c.Id)))
            {
                RemoveCommandUnderLock(_commands[gone.Id]);
            }

            var result = ImmutableArray.CreateBuilder<CommandSnapshot>(plan.Count);
            foreach (var (entry, existing, newId, newVersion) in plan)
            {
                if (existing is null)
                {
                    _assigned.Add(newId);
                    _assigned.Add(newVersion);
                    var created = new CommandEntity(newId, applicationId, guildId, newVersion, entry.Definition, NextOrdinal());
                    _commands.Add(newId, created);
                    RecordCommandCreate(guildId, now);
                    Publish(new ApplicationCommandCreated(NextChangeNumber(), created.ToSnapshot()));
                    result.Add(created.ToSnapshot());
                    continue;
                }

                existing.Ordinal = NextOrdinal();
                var definitionChanged = existing.Definition != entry.Definition;
                if (definitionChanged)
                {
                    _assigned.Add(newVersion);
                    DropPermissionsOfRenamed(existing, entry.Definition.Name);
                    existing.Definition = entry.Definition;
                    existing.Version = newVersion;
                }

                if (definitionChanged || rankBefore[existing.Id] != rankAfter[existing.Id])
                {
                    Publish(new ApplicationCommandUpdated(NextChangeNumber(), existing.ToSnapshot()));
                }

                result.Add(existing.ToSnapshot());
            }

            return result.ToImmutable();
        }
    }

    /// <summary>Lists the permission overwrites set in a guild (<c>GET …/guilds/{guild_id}/commands/permissions</c>): one entry per command that has some, by command ID.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>The permissions, or the refusal.</returns>
    internal StateResult<ImmutableArray<CommandPermissionsSnapshot>> ListCommandPermissions(
        StateCaller caller,
        ulong applicationId,
        ulong guildId
    )
    {
        lock (_gate)
        {
            return CheckCommandScope(caller, applicationId, guildId) is { } failure
                ? failure
                : _commandPermissions
                    .Where(pair => pair.Key.GuildId == guildId)
                    .OrderBy(pair => pair.Key.CommandId)
                    .Select(pair => pair.Value)
                    .ToImmutableArray();
        }
    }

    /// <summary>
    /// Reads the permission overwrites of one command in a guild (<c>GET …/commands/{command_id}/permissions</c>). The command is one of the guild's
    /// or a global one, or the application itself (its ID stands for every command without explicit overwrites). A command that has none has an empty list.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID of the route.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="commandId">The command ID.</param>
    /// <returns>The permissions, or the refusal.</returns>
    internal StateResult<CommandPermissionsSnapshot> GetCommandPermissions(
        StateCaller caller,
        ulong applicationId,
        ulong guildId,
        ulong commandId
    )
    {
        lock (_gate)
        {
            var resolved = ResolvePermissionTarget(caller, applicationId, guildId, commandId);
            if (resolved is { } failure)
            {
                return failure;
            }

            return _commandPermissions.TryGetValue((guildId, commandId), out var stored)
                ? stored
                : new CommandPermissionsSnapshot(commandId, applicationId, guildId, EquatableArray<CommandPermissionEntry>.Empty);
        }
    }

    /// <summary>
    /// Sets the permission overwrites of a command in a guild, replacing the previous ones, and publishes <see cref="CommandPermissionsUpdated"/> when they
    /// change. Not reachable from the REST route (Discord needs a Bearer token there, which the fake has none of): the seed
    /// (<c>SeededGuild.SetCommandPermissions</c>) is the way a test arranges them. Every overwrite must name something of the guild: a role of the guild
    /// (the guild ID is <c>@everyone</c>), a user of the fake, or a channel of the guild (the guild ID minus one stands for all channels); the first
    /// that does not is refused with <see cref="StateFailureKind.UnknownRole"/>, <see cref="StateFailureKind.UnknownUser"/> or <see cref="StateFailureKind.UnknownChannel"/>.
    /// A thread, which follows the overwrites of its parent channel, is refused with <see cref="StateFailureKind.CannotExecuteOnChannelType"/>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="applicationId">The application ID.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="commandId">The command ID (or the application ID).</param>
    /// <param name="permissions">The overwrites, at most <see cref="MaxCommandPermissions"/>.</param>
    /// <returns>The permissions after the call, or the refusal.</returns>
    /// <exception cref="ArgumentException">There are more than <see cref="MaxCommandPermissions"/> overwrites.</exception>
    internal StateResult<CommandPermissionsSnapshot> SetCommandPermissions(
        StateCaller caller,
        ulong applicationId,
        ulong guildId,
        ulong commandId,
        ImmutableArray<CommandPermissionEntry> permissions
    )
    {
        if (permissions.IsDefault || permissions.Length > MaxCommandPermissions)
        {
            throw new ArgumentException($"A command has at most {MaxCommandPermissions} permission overwrites.", nameof(permissions));
        }

        lock (_gate)
        {
            if (ResolvePermissionTarget(caller, applicationId, guildId, commandId) is { } failure)
            {
                return failure;
            }

            if (CheckPermissionEntriesUnderLock(guildId, permissions) is { } missing)
            {
                return missing;
            }

            var value = new CommandPermissionsSnapshot(
                commandId,
                applicationId,
                guildId,
                new EquatableArray<CommandPermissionEntry>(permissions)
            );
            var before = _commandPermissions.GetValueOrDefault((guildId, commandId));
            if (permissions.IsEmpty)
            {
                _commandPermissions.Remove((guildId, commandId));
            }
            else
            {
                _commandPermissions[(guildId, commandId)] = value;
            }

            if ((before?.Permissions ?? EquatableArray<CommandPermissionEntry>.Empty) != value.Permissions)
            {
                Publish(new CommandPermissionsUpdated(NextChangeNumber(), value));
            }

            return value;
        }
    }

    /// <summary>
    /// Finds the command an interaction invokes: the guild's own command of this type and name wins over the global one, as in the client.
    /// For a test and the interaction builders; never for a handler of <c>Rest/</c>. Call only under the lock.
    /// </summary>
    private CommandEntity? FindRegisteredCommandUnderLock(int type, string name, ulong? guildId) =>
        (guildId is { } guild ? FindCommandByName(guild, type, name, except: null) : null)
        ?? FindCommandByName(null, type, name, except: null);

    // ----- helpers (under the lock) ---------------------------------------------------------

    // The application of the route must be the bot's (the fake has one application), and a guild scope needs the application to be
    // installed in the guild, with or without the bot (ADR 0004, amendments 04B and 04L: not installed 50001; an unknown guild is 50001
    // too for the bot, observed on the list, UR-001).
    // Rendered as a failure, null when the scope is fine.
    private StateFailure? CheckCommandScope(StateCaller caller, ulong applicationId, ulong? guildId)
    {
        if (caller is not (StateCaller.Fixture or StateCaller.Bot))
        {
            throw new ArgumentOutOfRangeException(nameof(caller), caller, "The state caller must be Fixture or Bot.");
        }

        if (_botId != applicationId)
        {
            return new StateFailure(StateFailureKind.MissingAccess, applicationId);
        }

        if (guildId is { } id)
        {
            var access = ResolveOperationGuildUnderLock(caller, id, GuildAccessProfile.Installation);
            if (!access.IsSuccess)
            {
                return access.Failure;
            }
        }

        return null;
    }

    private StateResult<CommandEntity> ResolveCommand(StateCaller caller, ulong applicationId, ulong? guildId, ulong commandId)
    {
        if (CheckCommandScope(caller, applicationId, guildId) is { } failure)
        {
            return failure;
        }

        return _commands.TryGetValue(commandId, out var command) && command.GuildId == guildId
            ? command
            : new StateFailure(StateFailureKind.UnknownApplicationCommand, commandId);
    }

    // The target of a permission route: the guild's commands, the global ones, or the application itself.
    private StateFailure? ResolvePermissionTarget(StateCaller caller, ulong applicationId, ulong guildId, ulong commandId)
    {
        if (CheckCommandScope(caller, applicationId, guildId) is { } failure)
        {
            return failure;
        }

        return
            commandId == applicationId
            || (_commands.TryGetValue(commandId, out var command) && (command.GuildId == guildId || command.GuildId is null))
            ? null
            : new StateFailure(StateFailureKind.UnknownApplicationCommand, commandId);
    }

    // Null when every overwrite names something of the guild; else UnknownRole, UnknownUser or UnknownChannel, with the ID of the first one that does not.
    // Type 1 is a role of the guild (the guild ID is @everyone), type 2 any user of the fake, type 3 a channel of the guild or guildId - 1 (all channels).
    private StateFailure? CheckPermissionEntriesUnderLock(ulong guildId, ImmutableArray<CommandPermissionEntry> permissions)
    {
        foreach (var entry in permissions)
        {
            switch (entry.Type)
            {
                case 1 when !(_roles.TryGetValue(entry.Id, out var role) && role.GuildId == guildId):
                    return new StateFailure(StateFailureKind.UnknownRole, entry.Id);
                case 2 when !_users.ContainsKey(entry.Id):
                    return new StateFailure(StateFailureKind.UnknownUser, entry.Id);
                // A thread follows the entries of its parent channel: one naming it would never be read (hypothesis).
                // guildId - 1 stands for all channels, even should a channel or a thread have that ID.
                case 3 when entry.Id != guildId - 1 && _channels.TryGetValue(entry.Id, out var named) && named.GuildId == guildId:
                    if (named.Thread is not null)
                    {
                        return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, entry.Id);
                    }

                    break;
                case 3 when entry.Id != guildId - 1:
                    return new StateFailure(StateFailureKind.UnknownChannel, entry.Id);
            }
        }

        return null;
    }

    // How many commands the scope created within the window ending now; drops the older instants.
    private int RecentCommandCreates(ulong? guildId, DateTimeOffset now)
    {
        if (!_commandCreates.TryGetValue(guildId ?? 0, out var instants))
        {
            return 0;
        }

        while (instants.Count > 0 && instants.Peek() <= now - CommandCreateWindow)
        {
            instants.Dequeue();
        }

        return instants.Count;
    }

    private void RecordCommandCreate(ulong? guildId, DateTimeOffset now)
    {
        if (!_commandCreates.TryGetValue(guildId ?? 0, out var instants))
        {
            instants = new Queue<DateTimeOffset>();
            _commandCreates.Add(guildId ?? 0, instants);
        }

        instants.Enqueue(now);
    }

    private ImmutableArray<CommandSnapshot> CommandsOfScope(ulong? guildId) =>
        [
            .. _commands
                .Values.Where(command => command.GuildId == guildId)
                .OrderBy(command => command.Ordinal)
                .Select(command => command.ToSnapshot()),
        ];

    private int CountOfType(ulong? guildId, int type) =>
        _commands.Values.Count(command => command.GuildId == guildId && command.Definition.Type == type);

    private CommandEntity? FindCommandByName(ulong? guildId, int type, string name, CommandEntity? except) =>
        _commands.Values.FirstOrDefault(command =>
            command.GuildId == guildId
            && command.Definition.Type == type
            && !ReferenceEquals(command, except)
            && string.Equals(command.Definition.Name, name, StringComparison.Ordinal)
        );

    private void RemoveCommandUnderLock(CommandEntity command)
    {
        var snapshot = command.ToSnapshot();
        _commands.Remove(command.Id);
        foreach (var key in _commandPermissions.Keys.Where(key => key.CommandId == command.Id).ToArray())
        {
            _commandPermissions.Remove(key);
        }

        Publish(new ApplicationCommandDeleted(NextChangeNumber(), snapshot));
    }

    private void DropPermissionsOfRenamed(CommandEntity command, string newName)
    {
        if (string.Equals(command.Definition.Name, newName, StringComparison.Ordinal))
        {
            return;
        }

        foreach (var key in _commandPermissions.Keys.Where(key => key.CommandId == command.Id).ToArray())
        {
            _commandPermissions.Remove(key);
        }
    }
}
