using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Enx.NetCord.Testing.State;

// Creation of interactions (ADR 0007, § 1, 2 and 6; ADR 0004, amendment 04B, § 4). The only caller is the test: the operation takes
// no StateCaller, checks the bot's membership itself and reports every mismatch with the state as an InvalidOperationException,
// before anything is allocated or committed.
internal sealed partial class FakeDiscordState
{
    /// <summary>Every permission Discord defines (bits 0 to 52, bit 47 unused): what an owner or an administrator holds.</summary>
    internal const ulong AllPermissions = ((1UL << 53) - 1) & ~(1UL << 47);

    /// <summary>
    /// The <c>app_permissions</c> of an interaction in a DM with the bot: <c>EMBED_LINKS | ATTACH_FILES | MENTION_EVERYONE |
    /// USE_EXTERNAL_EMOJIS</c> (<c>receiving-and-responding.mdx</c>, interaction structure, note ***).
    /// </summary>
    internal const ulong BotDmPermissions = (1UL << 14) | (1UL << 15) | (1UL << 17) | (1UL << 18);

    /// <summary>The <c>type</c> of an application command interaction.</summary>
    private const int ApplicationCommandInteractionType = 2;

    /// <summary>The <c>type</c> of a <c>CHAT_INPUT</c> command.</summary>
    private const int ChatInputCommandType = 1;

    /// <summary>The maximum number of options of a command or subcommand (<c>application-commands.mdx</c>).</summary>
    private const int MaxOptions = 25;

    private readonly Dictionary<ulong, InteractionEntity> _interactions = [];
    private readonly Dictionary<string, ulong> _interactionIdsByToken = new(StringComparer.Ordinal);

    // The data.id of the commands used without a registered command: allocated at first use, then stable per (name, type) (ADR 0007, § 1).
    private readonly Dictionary<(string Name, int Type), ulong> _adHocCommandIds = [];

    /// <summary>
    /// Creates a slash command interaction in one commit and publishes <see cref="InteractionCreated"/>. The request is checked
    /// against the state first: the channel exists, can hold messages and, in a guild, the bot is a member (ADR 0004, amendment 04B,
    /// § 4); the user exists, is not the bot and is a member of the guild, or a participant of the DM; each option names an entity
    /// of this context once. A group DM is refused: only an application installed by the user receives interactions there (M2-13).
    /// With no command registry yet (M2-07, M2-11), every command is ad hoc: its <c>data.id</c> is allocated at first use and stays
    /// the same for the life of the fake.
    /// </summary>
    /// <param name="input">The invocation.</param>
    /// <returns>Everything the payload is projected from.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the state, or the generator violates its contract; nothing is committed.</exception>
    internal InteractionCreation CreateSlashCommandInteraction(CreateSlashCommandInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.CommandName);
        ArgumentNullException.ThrowIfNull(input.Locale);

        lock (_gate)
        {
            if (_botId is not { } botId)
            {
                throw new InvalidOperationException("The fake has no bot identity: no interaction can be created.");
            }

            var (channel, guild) = ResolveInteractionChannelUnderLock(input.ChannelId, botId);
            var (user, member) = ResolveInvokerUnderLock(input.UserId, botId, channel, guild);
            ValidateOptionNames(input.Options);

            var userPermissions = member is not null && guild is not null ? PermissionsUnderLock(guild, member) : BotDmPermissions;
            var resolved = ResolveOptionsUnderLock(input.Options, channel, guild, userPermissions);

            // Allocate every ID before writing anything: a generator fault leaves no partial interaction.
            var now = ReadClock();
            var commandKey = (input.CommandName, ChatInputCommandType);
            var knownCommand = _adHocCommandIds.TryGetValue(commandKey, out var commandId);
            if (!knownCommand)
            {
                commandId = ResolveNewId(null, now);
            }

            var options = ImmutableArray.CreateBuilder<InteractionOptionInput>(input.Options.Length);
            var attachments = ImmutableArray.CreateBuilder<InteractionAttachment>();
            foreach (var option in input.Options)
            {
                if (option is { Type: InteractionOptionType.Attachment, Upload: { } upload })
                {
                    var attachmentId = ResolveNewId(null, now);
                    attachments.Add(new InteractionAttachment(attachmentId, upload));
                    options.Add(option with { Id = attachmentId });
                }
                else
                {
                    options.Add(option);
                }
            }

            var id = ResolveNewId(null, now);

            if (!knownCommand)
            {
                _assigned.Add(commandId);
                _adHocCommandIds.Add(commandKey, commandId);
            }

            foreach (var attachment in attachments)
            {
                _assigned.Add(attachment.Id);
            }

            _assigned.Add(id);
            var ordinal = NextOrdinal();
            var snapshot = new InteractionSnapshot(
                id,
                CreateInteractionToken(id, ordinal),
                ApplicationCommandInteractionType,
                ChatInputCommandType,
                commandId,
                input.CommandName,
                input.GroupName,
                input.SubcommandName,
                user.Id,
                channel.Id,
                guild?.Id,
                input.Locale,
                input.Delivery,
                Snowflake.CreatedAt(id),
                ordinal);

            var leafOptions = options.ToImmutable();
            var interactionAttachments = attachments.ToImmutable();
            _interactions.Add(id, new InteractionEntity(snapshot, leafOptions, interactionAttachments));
            _interactionIdsByToken.Add(snapshot.Token, id);

            var creation = new InteractionCreation(
                snapshot,
                user.ToSnapshot(),
                member?.ToSnapshot(),
                userPermissions,
                channel.ToSnapshot(),
                [.. channel.RecipientIds.Where(_users.ContainsKey).Select(recipient => _users[recipient].ToSnapshot())],
                guild is null ? null : SnapshotOf(guild),
                guild is null ? BotDmPermissions : PermissionsUnderLock(guild, _members[(guild.Id, botId)]),
                leafOptions,
                resolved with { Attachments = interactionAttachments });

            Publish(new InteractionCreated(NextChangeNumber(), creation));
            return creation;
        }
    }

    /// <summary>Looks an interaction up by ID: for tests and the interaction controls, never for a handler of <c>Rest/</c>.</summary>
    /// <param name="interactionId">The interaction ID.</param>
    /// <returns>The interaction, or <see langword="null"/> when this fake never created it.</returns>
    internal InteractionSnapshot? FindInteraction(ulong interactionId)
    {
        lock (_gate)
        {
            return _interactions.TryGetValue(interactionId, out var interaction) ? interaction.Snapshot : null;
        }
    }

    /// <summary>Looks an interaction up by its token, through the index (the token is never decoded).</summary>
    /// <param name="token">The interaction token.</param>
    /// <returns>The interaction, or <see langword="null"/> when no interaction of this fake has this token.</returns>
    internal InteractionSnapshot? FindInteractionByToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        lock (_gate)
        {
            return _interactionIdsByToken.TryGetValue(token, out var id) ? _interactions[id].Snapshot : null;
        }
    }

    /// <summary>
    /// Computes the permission bits a member holds in a guild: every permission for the stored owner or an administrator, otherwise
    /// the OR of <c>@everyone</c> and of their roles (Discord's base permissions). Channel overwrites wait for M4-REST-05. Call only
    /// under the lock.
    /// </summary>
    private ulong PermissionsUnderLock(GuildEntity guild, MemberEntity member)
    {
        if (guild.OwnerId == member.UserId)
        {
            return AllPermissions;
        }

        var bits = member.RoleIds
            .Append(guild.Id)
            .Aggregate(0UL, (current, roleId) => _roles.TryGetValue(roleId, out var role) ? current | role.Permissions : current);
        return (bits & AdministratorPermission) != 0 ? AllPermissions : bits;
    }

    private (ChannelEntity Channel, GuildEntity? Guild) ResolveInteractionChannelUnderLock(ulong channelId, ulong botId)
    {
        if (!_channels.TryGetValue(channelId, out var channel))
        {
            throw new InvalidOperationException($"The channel {channelId} does not exist in this fake.");
        }

        if (channel.GuildId is { } guildId)
        {
            if (!_members.ContainsKey((guildId, botId)))
            {
                throw new InvalidOperationException(
                    $"The channel {channelId} belongs to the guild {guildId}, which the bot is not a member of: Discord would not deliver this "
                    + "interaction to a guild installation. Seed the guild with the bot, or add it with guild.Member(discord.ApplicationId).");
            }

            if (!ChannelTraits.Of(channel.Kind).IsMessageable)
            {
                throw new InvalidOperationException(
                    $"The channel {channelId} is a {channel.Kind} channel: a command can only be invoked where messages can be sent.");
            }

            return (channel, _guilds[guildId]);
        }

        if (channel.Kind == ChannelKind.GroupDm)
        {
            throw new InvalidOperationException(
                $"The channel {channelId} is a group DM: only an application installed by the user receives interactions there, which this fake does not model yet.");
        }

        return (channel, null);
    }

    private (UserEntity User, MemberEntity? Member) ResolveInvokerUnderLock(ulong userId, ulong botId, ChannelEntity channel, GuildEntity? guild)
    {
        if (!_users.TryGetValue(userId, out var user))
        {
            throw new InvalidOperationException($"The user {userId} does not exist in this fake.");
        }

        if (userId == botId)
        {
            throw new InvalidOperationException("The bot cannot invoke an interaction: it is the recipient of interactions, not their author.");
        }

        if (guild is not null)
        {
            return _members.TryGetValue((guild.Id, userId), out var member)
                ? (user, member)
                : throw new InvalidOperationException($"The user {userId} is not a member of the guild {guild.Id} of the channel {channel.Id}.");
        }

        return channel.RecipientIds.Contains(userId)
            ? (user, null)
            : throw new InvalidOperationException($"The user {userId} is not a participant of the DM channel {channel.Id}.");
    }

    private static void ValidateOptionNames(ImmutableArray<InteractionOptionInput> options)
    {
        if (options.Length > MaxOptions)
        {
            throw new InvalidOperationException($"A command has at most {MaxOptions} options; the request has {options.Length}.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            if (!names.Add(option.Name))
            {
                throw new InvalidOperationException($"The option '{option.Name}' is given more than once.");
            }
        }
    }

    private InteractionResolved ResolveOptionsUnderLock(
        ImmutableArray<InteractionOptionInput> options, ChannelEntity channel, GuildEntity? guild, ulong userPermissions)
    {
        var users = new List<UserSnapshot>();
        var members = new List<ResolvedMember>();
        var roles = new List<RoleSnapshot>();
        var channels = new List<ResolvedChannel>();

        void AddUser(UserEntity user)
        {
            if (users.Any(existing => existing.Id == user.Id))
            {
                return;
            }

            users.Add(user.ToSnapshot());
            if (guild is not null && _members.TryGetValue((guild.Id, user.Id), out var member))
            {
                members.Add(new ResolvedMember(member.ToSnapshot(), PermissionsUnderLock(guild, member)));
            }
        }

        void AddRole(RoleEntity role)
        {
            if (roles.All(existing => existing.Id != role.Id))
            {
                roles.Add(role.ToSnapshot());
            }
        }

        foreach (var option in options)
        {
            switch (option.Type)
            {
                case InteractionOptionType.User:
                    AddUser(_users.TryGetValue(option.Id, out var user)
                        ? user
                        : throw new InvalidOperationException($"The user {option.Id} of the option '{option.Name}' does not exist in this fake."));
                    break;

                case InteractionOptionType.Role:
                    AddRole(FindGuildRoleUnderLock(option, guild)
                        ?? throw new InvalidOperationException(guild is null
                            ? $"The option '{option.Name}' names a role, but a DM has no roles."
                            : $"The role {option.Id} of the option '{option.Name}' is not a role of the guild {guild.Id}."));
                    break;

                case InteractionOptionType.Mentionable:
                    if (_users.TryGetValue(option.Id, out var mentioned))
                    {
                        AddUser(mentioned);
                    }
                    else
                    {
                        AddRole(FindGuildRoleUnderLock(option, guild)
                            ?? throw new InvalidOperationException(
                                $"The mentionable {option.Id} of the option '{option.Name}' is neither a user of this fake nor a role of the interaction's guild."));
                    }

                    break;

                case InteractionOptionType.Channel:
                    var target = _channels.TryGetValue(option.Id, out var found) && (guild is null ? found.Id == channel.Id : found.GuildId == guild.Id)
                        ? found
                        : throw new InvalidOperationException(guild is null
                            ? $"The channel {option.Id} of the option '{option.Name}' cannot be chosen from the DM channel {channel.Id}."
                            : $"The channel {option.Id} of the option '{option.Name}' is not a channel of the guild {guild.Id}.");
                    if (channels.All(existing => existing.Channel.Id != target.Id))
                    {
                        channels.Add(new ResolvedChannel(target.ToSnapshot(), userPermissions));
                    }

                    break;
            }
        }

        return new InteractionResolved([.. users], [.. members], [.. roles], [.. channels], []);
    }

    private RoleEntity? FindGuildRoleUnderLock(InteractionOptionInput option, GuildEntity? guild)
        => guild is not null && _roles.TryGetValue(option.Id, out var role) && role.GuildId == guild.Id ? role : null;

    /// <summary>
    /// Builds a deterministic token, unique in this fake (it embeds the interaction ID) and limited to <c>[A-Za-z0-9_-]</c>: the base64url
    /// form of <c>interaction:{id}:{ordinal}</c>, like the shape of Discord's tokens. The fake finds it through an index, never by decoding it.
    /// </summary>
    private static string CreateInteractionToken(ulong id, long ordinal)
    {
        var raw = string.Create(CultureInfo.InvariantCulture, $"interaction:{id}:{ordinal}");
        return Convert.ToBase64String(Encoding.ASCII.GetBytes(raw)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
