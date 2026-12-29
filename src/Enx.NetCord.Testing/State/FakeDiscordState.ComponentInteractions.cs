using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Enx.NetCord.Testing.State;

// Creation of component and modal submit interactions (M2-05; ADR 0007, § 1, 2 and 6). As for the commands, the only caller is the test: every
// mismatch with the state is an InvalidOperationException, raised under the lock before anything is allocated, then
// CommitCommandInteractionUnderLock writes.
internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Creates a message component interaction (a button click or a select menu choice) in one commit and publishes <see cref="InteractionCreated"/>.
    /// The message must exist and be the application's (only its messages carry its components); an ephemeral one only for the user it was shown
    /// to. Its channel is the interaction's, checked with the user as for a command; the installations that authorize it are the message's (ADR 0007,
    /// amendment 07D, § 3), whoever clicks. The component is looked up by <c>custom_id</c> in the
    /// message's components (<c>[]</c> for a message without any, seeded or not): it must exist, be of the requested type and not be disabled,
    /// and a select menu's choice must fit <c>min_values</c>, <c>max_values</c>, its options (string) and <c>channel_types</c> (channel).
    /// The chosen entities are resolved in <c>data.resolved</c> as the options of a command; the message is sent in <c>message</c>.
    /// </summary>
    /// <param name="input">The click or choice.</param>
    /// <returns>Everything the payload is projected from.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the state, or the generator violates its contract; nothing is committed.</exception>
    internal InteractionCreation CreateComponentInteraction(CreateComponentInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.CustomId);
        ArgumentNullException.ThrowIfNull(input.Locale);

        lock (_gate)
        {
            var botId = InteractionBotIdUnderLock();
            var message = FindInteractionMessageUnderLock(input.MessageId)
                ?? throw new InvalidOperationException(
                    $"The message {input.MessageId} of the component '{input.CustomId}' does not exist in this fake."
                );
            // A webhook the application owns sends interactive components too: clicking them interacts with the application.
            if (message.AuthorId != botId && message.Webhook?.ApplicationId != botId)
            {
                throw new InvalidOperationException(
                    $"The message {message.Id} was sent by the user {message.AuthorId}, not by the application: only the application's messages carry its components."
                );
            }

            if (
                _ephemeralMessages.ContainsKey(message.Id)
                && EphemeralRecipientUnderLock(message.Id) is { } recipient
                && recipient != input.UserId
            )
            {
                throw new InvalidOperationException(
                    $"The message {message.Id} is ephemeral: only the user {recipient} sees it and can use its components."
                );
            }

            var (channel, guild) = FindInteractionChannelUnderLock(message.ChannelId);

            // The installations are those the message keeps of the interaction that created it (ADR 0007, amendment 07D, § 3). A message no
            // interaction created (a channel route, the seed) is the bot's: the guild installation of its channel.
            var inherited = message.Interaction?.Metadata.Owners ?? new InteractionOwners(GuildInstallationUnderLock(channel), null);
            var owners = InheritedOwnersUnderLock(inherited, guild);
            if (owners.IsEmpty)
            {
                throw new InvalidOperationException(
                    guild is null
                        ? $"The message {message.Id} is in a group DM, and no user installation authorized it: Discord would not deliver this interaction."
                        : $"The message {message.Id} is in the guild {guild.Id}, where the application is not installed, and no user installation authorized "
                            + "it: Discord would not deliver this interaction."
                );
            }

            CheckTakesInteractions(channel);
            var (user, member) = ResolveInvokerUnderLock(input.UserId, botId, channel, guild);
            var component = FindMessageComponentUnderLock(message, input);
            var (userPermissions, appPermissions, channelAppPermissions) = InvocationPermissionsUnderLock(channel, guild, member, owners);
            var entities = input.EntityValues.Select(id => new ModalEntity(input.CustomId, input.ComponentType, id));
            var resolved = ResolveSelectedEntitiesUnderLock(entities, channel, guild, member, userPermissions, channelAppPermissions);
            if (input.ComponentType == MessageComponents.ChannelSelect)
            {
                CheckChannelTypes(component, input.CustomId, resolved.Channels);
            }

            ImmutableArray<string> values =
                input.ComponentType == MessageComponents.StringSelect
                    ? input.StringValues
                    : [.. input.EntityValues.Select(id => id.ToString(CultureInfo.InvariantCulture))];
            return CommitCommandInteractionUnderLock(
                new CommandInteractionDraft(
                    InteractionKind.MessageComponent,
                    0,
                    string.Empty,
                    null,
                    null,
                    null,
                    user,
                    member,
                    userPermissions,
                    channel,
                    guild,
                    appPermissions,
                    [],
                    resolved,
                    input.Locale,
                    input.Delivery,
                    new InteractionPlace(InteractionContextOf(channel), owners)
                )
                {
                    ChannelAppPermissions = channelAppPermissions,
                    CustomId = input.CustomId,
                    SourceMessage = ResolveMessageUnderLock(message, channel.GuildId),
                    Component = new ComponentInteractionData(
                        input.CustomId,
                        input.ComponentType,
                        MessageComponents.IdOf(component)
                            ?? throw new UnreachableException(
                                $"The component '{input.CustomId}' of the message {message.Id} has no id: every stored component list is normalized."
                            ),
                        input.ComponentType == MessageComponents.Button ? [] : values
                    ),
                }
            );
        }
    }

    /// <summary>
    /// Creates a modal submit interaction in one commit and publishes <see cref="InteractionCreated"/>. For a modal a previous interaction showed
    /// (callback 9 accepted), the user, the channel, the <c>custom_id</c> and the fields are the modal's, and the fields of the request are checked
    /// against it (<see cref="ModalSubmissions.FromModal"/>); a modal opened from a component also sends that component's message, which callbacks
    /// 6 and 7 then act on. Otherwise the modal is the request's alone (<see cref="ModalSubmissions.FromFields"/>), checked like a command for
    /// its channel and user. The entities the fields name are resolved in <c>data.resolved</c>; each uploaded file is an attachment of
    /// <c>data.resolved.attachments</c>.
    /// </summary>
    /// <param name="input">The submission.</param>
    /// <returns>Everything the payload is projected from.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the state or the modal, or the generator violates its contract; nothing is committed.</exception>
    internal InteractionCreation CreateModalSubmitInteraction(CreateModalSubmitInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.CustomId);

        lock (_gate)
        {
            var botId = InteractionBotIdUnderLock();
            var (userId, channelId) = (input.UserId, input.ChannelId);
            var locale = input.Locale;
            ModalSubmission submission;
            MessageEntity? source = null;
            InteractionOwners? openerOwners = null;
            if (input.OpenedInteractionId is { } openedId)
            {
                if (!_interactions.TryGetValue(openedId, out var opened))
                {
                    throw new InvalidOperationException($"No interaction of this fake has the ID {openedId}.");
                }

                var modal = opened.Modal
                    ?? throw new InvalidOperationException(
                        $"The interaction {openedId} did not answer with a modal (InteractionCallback.Modal): there is no modal to submit."
                    );
                (userId, channelId) = (opened.Snapshot.UserId, opened.Snapshot.ChannelId);
                openerOwners = opened.Snapshot.Owners;
                locale ??= opened.Snapshot.Locale;
                submission = ModalSubmissions.FromModal(modal.CustomId, modal.Components, input.Fields);
                source = opened.Snapshot.SourceMessageId is { } sourceId ? FindInteractionMessageUnderLock(sourceId) : null;
            }
            else
            {
                submission = ModalSubmissions.FromFields(input.CustomId, input.Fields);
            }

            var (channel, guild, place) = openerOwners is { } inherited
                ? ResolveModalPlaceUnderLock(channelId, inherited)
                : ResolveInteractionChannelUnderLock(channelId, input.UserInstall ? userId : null);
            var (user, member) = ResolveInvokerUnderLock(userId, botId, channel, guild);
            var (userPermissions, appPermissions, channelAppPermissions) = InvocationPermissionsUnderLock(
                channel,
                guild,
                member,
                place.Owners
            );
            var resolved = ResolveSelectedEntitiesUnderLock(
                submission.Entities,
                channel,
                guild,
                member,
                userPermissions,
                channelAppPermissions
            );

            // One attachment option per file, named by its field: the commit allocates the IDs, the projection reads them back per field.
            ImmutableArray<InteractionOptionInput> files =
            [
                .. submission.Files.Select(file => new InteractionOptionInput(file.CustomId, InteractionOptionType.Attachment)
                {
                    Upload = file.Upload,
                }),
            ];
            return CommitCommandInteractionUnderLock(
                new CommandInteractionDraft(
                    InteractionKind.ModalSubmit,
                    0,
                    string.Empty,
                    null,
                    null,
                    null,
                    user,
                    member,
                    userPermissions,
                    channel,
                    guild,
                    appPermissions,
                    files,
                    resolved,
                    locale ?? throw new ArgumentException("A modal named by the request has a locale.", nameof(input)),
                    input.Delivery,
                    place
                )
                {
                    ChannelAppPermissions = channelAppPermissions,
                    CustomId = submission.Data.CustomId,
                    SourceMessage =
                        source is null || !_channels.ContainsKey(source.ChannelId)
                            ? null
                            : ResolveMessageUnderLock(source, channel.GuildId),
                    ModalSubmit = submission.Data,
                    OpenedInteractionId = input.OpenedInteractionId,
                }
            );
        }
    }

    /// <summary>
    /// Finds the channel of a displayed modal and the place of its submission, authorized like the interaction that opened it (ADR 0007, amendment
    /// 07D, § 3): in a guild, by the guild installation only while the application is still installed there. Call only under the lock.
    /// </summary>
    /// <exception cref="InvalidOperationException">The channel is gone, or nothing authorizes the submission any more.</exception>
    private (ChannelEntity Channel, GuildEntity? Guild, InteractionPlace Place) ResolveModalPlaceUnderLock(
        ulong channelId,
        InteractionOwners inherited
    )
    {
        var (channel, guild) = FindInteractionChannelUnderLock(channelId);
        var owners = InheritedOwnersUnderLock(inherited, guild);
        if (owners.IsEmpty)
        {
            // Only a guild key is ever dropped: the modal was displayed in a guild.
            throw new InvalidOperationException(
                $"The modal was displayed in the guild {guild?.Id}, where the application is no longer installed, and no user installation authorized "
                    + "the interaction that opened it: Discord would not deliver this submission."
            );
        }

        CheckTakesInteractions(channel);
        return (channel, guild, new InteractionPlace(InteractionContextOf(channel), owners));
    }

    /// <summary>
    /// Narrows the installations an interaction inherits to those that still hold: the key of a guild installation is dropped when the application
    /// is not installed in the guild any more, and holds where it is installed without its bot user (ADR 0004, amendment 04L, § 3). The key
    /// <c>"0"</c> of the DM with the bot and the user installation always stay, and none is ever added (hypothesis, UR-125). The value of the
    /// message or of the opener is not rewritten. Call only under the lock.
    /// </summary>
    private InteractionOwners InheritedOwnersUnderLock(InteractionOwners inherited, GuildEntity? guild) =>
        guild is not null && !_access.IsApplicationInstalled(guild) ? inherited with { GuildInstall = null } : inherited;

    /// <summary>The user an ephemeral message of an interaction is shown to: the user of the interaction that created it. Call only under the lock.</summary>
    private ulong? EphemeralRecipientUnderLock(ulong messageId) =>
        _interactions
            .Values.FirstOrDefault(interaction => interaction.ResponseMessageId == messageId || interaction.FollowupIds.Contains(messageId))
            ?.Snapshot.UserId;

    /// <summary>
    /// Looks up, in the components of the message, the component a request names, and checks it: every message has a list of components (empty
    /// for one that has none), so a <c>custom_id</c> the message does not carry is always refused. Call only under the lock.
    /// </summary>
    private static JsonElement FindMessageComponentUnderLock(MessageEntity message, CreateComponentInput input)
    {
        var components = message.Components;
        if (MessageComponents.FindByCustomId(components, input.CustomId) is not { } component)
        {
            var known = MessageComponents
                .Enumerate(components)
                .Select(c => MessageComponents.ReadString(c, "custom_id"))
                .OfType<string>()
                .ToList();
            throw new InvalidOperationException(
                known.Count == 0
                    ? $"The message {message.Id} has no component with the custom ID '{input.CustomId}': it has no component."
                    : $"The message {message.Id} has no component with the custom ID '{input.CustomId}'; its custom IDs are: {string.Join(", ", known.Select(k => $"'{k}'"))}."
            );
        }

        var type = MessageComponents.TypeOf(component);
        if (type != input.ComponentType)
        {
            throw new InvalidOperationException(
                $"The component '{input.CustomId}' of the message {message.Id} is a {ComponentKind(type ?? 0)}, not a {ComponentKind(input.ComponentType)}."
            );
        }

        if (MessageComponents.ReadBool(component, "disabled", false))
        {
            throw new InvalidOperationException(
                $"The component '{input.CustomId}' of the message {message.Id} is disabled: a user cannot use it."
            );
        }

        if (MessageComponents.IsSelect(input.ComponentType))
        {
            var count = input.ComponentType == MessageComponents.StringSelect ? input.StringValues.Length : input.EntityValues.Length;
            var min = MessageComponents.ReadInt(component, "min_values", 1);
            var max = MessageComponents.ReadInt(component, "max_values", 1);
            if (count < min || count > max)
            {
                throw new InvalidOperationException(
                    $"The select menu '{input.CustomId}' of the message {message.Id} takes {min} to {max} values; the request has {count}."
                );
            }

            if (input.ComponentType == MessageComponents.StringSelect)
            {
                var options = MessageComponents.OptionValues(component);
                foreach (var value in input.StringValues)
                {
                    if (!options.Contains(value, StringComparer.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"'{value}' is not an option of the select menu '{input.CustomId}'; its options are: {string.Join(", ", options.Select(o => $"'{o}'"))}."
                        );
                    }
                }
            }
        }

        return component;
    }

    private static void CheckChannelTypes(JsonElement component, string customId, ImmutableArray<ResolvedChannel> channels)
    {
        if (
            !component.TryGetProperty("channel_types", out var types)
            || types.ValueKind != JsonValueKind.Array
            || types.GetArrayLength() == 0
        )
        {
            return;
        }

        var allowed = types.EnumerateArray().Where(t => t.TryGetInt32(out _)).Select(t => t.GetInt32()).ToHashSet();
        foreach (var channel in channels)
        {
            if (!allowed.Contains((int)channel.Channel.Kind))
            {
                throw new InvalidOperationException(
                    $"The channel {channel.Channel.Id} is a {channel.Channel.Kind} channel, which the channel select '{customId}' does not offer (channel_types)."
                );
            }
        }
    }

    /// <summary>
    /// Resolves the entities a select menu (of a message or a modal) names, as the options of a command: a user (and their membership), a role of
    /// the guild, a mentionable as a user then a role, a channel of the guild (in a DM, the DM itself). Call only under the lock.
    /// </summary>
    private InteractionResolved ResolveSelectedEntitiesUnderLock(
        IEnumerable<ModalEntity> entities,
        ChannelEntity channel,
        GuildEntity? guild,
        MemberEntity? invoker,
        ulong userPermissions,
        ulong? channelAppPermissions
    )
    {
        ImmutableArray<InteractionOptionInput> options =
        [
            .. entities.Select(entity => new InteractionOptionInput(
                string.Create(CultureInfo.InvariantCulture, $"{entity.CustomId} (select menu)"),
                entity.Type switch
                {
                    MessageComponents.UserSelect => InteractionOptionType.User,
                    MessageComponents.RoleSelect => InteractionOptionType.Role,
                    MessageComponents.MentionableSelect => InteractionOptionType.Mentionable,
                    _ => InteractionOptionType.Channel,
                }
            )
            {
                Id = entity.Id,
            }),
        ];
        return ResolveOptionsUnderLock(options, channel, guild, invoker, userPermissions, channelAppPermissions);
    }

    private static string ComponentKind(int type) =>
        type switch
        {
            MessageComponents.Button => "button",
            MessageComponents.StringSelect => "string select",
            MessageComponents.UserSelect => "user select",
            MessageComponents.RoleSelect => "role select",
            MessageComponents.MentionableSelect => "mentionable select",
            MessageComponents.ChannelSelect => "channel select",
            _ => ModalSubmissions.KindOf(type),
        };
}
