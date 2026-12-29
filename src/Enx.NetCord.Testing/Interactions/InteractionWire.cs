using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Rest.Routes.Roles;
using Enx.NetCord.Testing.Rest.Routes.Threads;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Interactions;

/// <summary>
/// Projects an <see cref="InteractionCreation"/> into the interaction object Discord sends, then into its UTF-8 bytes (ADR 0007, § 2):
/// the single payload of the three delivery paths. Runs outside the state lock, on detached values only.
/// </summary>
internal static class InteractionWire
{
    /// <summary>
    /// The <c>attachment_size_limit</c> of every interaction, in bytes: the per-file limit the fake enforces on every upload,
    /// <see cref="MessageFormReaders.MaxFileSize"/> (20 MiB). <c>reference.mdx</c> (« Uploading Files ») computes it as the maximum of the
    /// default limit and the Nitro and boost limits, neither of which the fake models.
    /// </summary>
    internal const long AttachmentSizeLimit = MessageFormReaders.MaxFileSize;

    /// <summary>The key of a guild installation in <c>authorizing_integration_owners</c> (<c>GUILD_INSTALL</c>).</summary>
    private const string GuildInstallKey = "0";

    /// <summary>The key of a user installation in <c>authorizing_integration_owners</c> (<c>USER_INSTALL</c>).</summary>
    private const string UserInstallKey = "1";

    private const string MediaHost = "https://media.discordapp.net";

    /// <summary>Serializes the payload of an interaction.</summary>
    /// <param name="creation">The interaction and what it names.</param>
    /// <param name="applicationId">The ID of the fake's application.</param>
    /// <returns>The UTF-8 JSON bytes.</returns>
    internal static byte[] Serialize(InteractionCreation creation, ulong applicationId) =>
        JsonSerializer.SerializeToUtf8Bytes(ToPayload(creation, applicationId), FakeDiscordJsonContext.Default.InteractionCreatePayload);

    /// <summary>Serializes the payload of a <c>PING</c>, which has neither place nor data (its fields are a hypothesis, UR-220).</summary>
    /// <param name="ping">The interaction.</param>
    /// <param name="applicationId">The ID of the fake's application.</param>
    /// <returns>The UTF-8 JSON bytes.</returns>
    internal static byte[] SerializePing(InteractionSnapshot ping, ulong applicationId)
    {
        ArgumentNullException.ThrowIfNull(ping);

        var payload = new InteractionPingPayload
        {
            Id = Id(ping.Id),
            ApplicationId = Id(applicationId),
            Type = ping.Type,
            User = new SystemUserResponse
            {
                Id = Id(ping.UserId),
                Username = "discord",
                Avatar = null,
                Discriminator = "0000",
                PublicFlags = 1,
                Flags = 0,
                Bot = true,
                GlobalName = "Discord",
                System = true,
            },
            Token = ping.Token,
            Version = 1,
            AppPermissions = Id(ping.AppPermissions),
            Entitlements = [],
            AuthorizingIntegrationOwners = [],
            AttachmentSizeLimit = AttachmentSizeLimit,
        };
        return JsonSerializer.SerializeToUtf8Bytes(payload, FakeDiscordJsonContext.Default.InteractionPingPayload);
    }

    /// <summary>Projects an interaction to its wire DTO.</summary>
    /// <param name="creation">The interaction and what it names.</param>
    /// <param name="applicationId">The ID of the fake's application.</param>
    /// <returns>The DTO.</returns>
    internal static InteractionCreatePayload ToPayload(InteractionCreation creation, ulong applicationId)
    {
        ArgumentNullException.ThrowIfNull(creation);

        var interaction = creation.Interaction;
        var guild = creation.Guild;
        return new InteractionCreatePayload
        {
            Id = Id(interaction.Id),
            ApplicationId = Id(applicationId),
            Type = interaction.Type,
            Data = ToData(creation, applicationId),
            Message = creation.SourceMessage is { } source ? ToMessage(source) : null,
            Guild = guild is null
                ? null
                : new InteractionGuildPayload
                {
                    Id = Id(guild.Id),
                    Features = [.. guild.Features],
                    Locale = guild.Settings.PreferredLocale,
                },
            GuildId = guild is null ? null : Id(guild.Id),
            Channel = ToChannel(creation.Channel, creation.UserPermissions, creation.ChannelAppPermissions, creation.ChannelRecipients),
            ChannelId = Id(creation.Channel.Id),
            Member = creation.Member is { } member ? ToMember(member, creation.User, creation.UserPermissions) : null,
            User = creation.Member is null ? UserWire.ToUser(creation.User) : null,
            Token = interaction.Token,
            Version = 1,
            AppPermissions = Id(creation.Interaction.AppPermissions),
            Locale = interaction.Locale,
            GuildLocale = guild?.Settings.PreferredLocale,
            Entitlements = [],
            AuthorizingIntegrationOwners = ToOwners(interaction.Owners),
            Context = interaction.Context,
            AttachmentSizeLimit = AttachmentSizeLimit,
        };
    }

    /// <summary>
    /// Projects the installations that authorize an interaction (<c>receiving-and-responding.mdx</c>, « Authorizing Integration Owners Object »):
    /// <c>"0"</c> is the guild, or <c>"0"</c> in a DM with the bot; <c>"1"</c> is the user. An absent installation has no key.
    /// </summary>
    /// <param name="owners">The installations.</param>
    /// <returns>The keys to write.</returns>
    internal static Dictionary<string, string> ToOwners(InteractionOwners owners)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        if (owners.GuildInstall is { } guildId)
        {
            keys[GuildInstallKey] = Id(guildId);
        }

        if (owners.UserInstall is { } userId)
        {
            keys[UserInstallKey] = Id(userId);
        }

        return keys;
    }

    private static InteractionDataPayload ToData(InteractionCreation creation, ulong applicationId)
    {
        if (creation.Component is { } component)
        {
            // A button sends no values; a select menu always does, empty when nothing is chosen (receiving-and-responding.mdx, note *).
            return new InteractionDataPayload
            {
                CustomId = component.CustomId,
                ComponentType = component.ComponentType,
                Id = InteractionOptionValue.OfInteger(component.ComponentId),
                Values = component.ComponentType == MessageComponents.Button ? null : [.. component.Values],
                Resolved = ToResolved(creation, applicationId),
            };
        }

        if (creation.ModalSubmit is { } modal)
        {
            return new InteractionDataPayload
            {
                CustomId = modal.CustomId,
                Components = [.. modal.Components.Select(c => ToModalComponent(c, creation.Options))],
                Resolved = ToResolved(creation, applicationId),
            };
        }

        var interaction = creation.Interaction;
        var leaf = creation.Options.Select(ToOption).ToList();

        List<InteractionDataOptionPayload>? options;
        if (interaction.SubcommandName is { } subcommand)
        {
            var sub = new InteractionDataOptionPayload
            {
                Name = subcommand,
                Type = InteractionOptionType.SubCommand,
                Options = leaf,
            };
            options = interaction.GroupName is { } group
                ?
                [
                    new InteractionDataOptionPayload
                    {
                        Name = group,
                        Type = InteractionOptionType.SubCommandGroup,
                        Options = [sub],
                    },
                ]
                : [sub];
        }
        else
        {
            options = leaf.Count == 0 ? null : leaf;
        }

        return new InteractionDataPayload
        {
            Id = InteractionOptionValue.OfString(Id(interaction.CommandId)),
            Name = interaction.CommandName,
            Type = interaction.CommandType,
            Options = options,
            Resolved = ToResolved(creation, applicationId),
            GuildId = interaction.CommandGuildId is { } commandGuild ? Id(commandGuild) : null,
            TargetId = interaction.TargetId is { } target ? Id(target) : null,
        };
    }

    private static InteractionDataOptionPayload ToOption(InteractionOptionInput option) =>
        new()
        {
            Name = option.Name,
            Type = option.Type,

            // The focused option of an autocompletion carries the partial input as typed, a JSON string whatever the option type (to confirm, UR-085;
            // the docs' example only shows a string option; discord-api-types types it as a string).
            Value = option.Focused
                ? InteractionOptionValue.OfString(option.String ?? string.Empty)
                : option.Type switch
                {
                    InteractionOptionType.String => InteractionOptionValue.OfString(option.String ?? string.Empty),
                    InteractionOptionType.Integer => InteractionOptionValue.OfInteger(option.Integer),
                    InteractionOptionType.Number => InteractionOptionValue.OfNumber(option.Number),
                    InteractionOptionType.Boolean => InteractionOptionValue.OfBoolean(option.Boolean),
                    _ => InteractionOptionValue.OfString(Id(option.Id)),
                },
            Focused = option.Focused ? true : null,
        };

    private static InteractionResolvedPayload? ToResolved(InteractionCreation creation, ulong applicationId)
    {
        var resolved = creation.Resolved;
        if (resolved.IsEmpty)
        {
            return null;
        }

        return new InteractionResolvedPayload
        {
            Users = resolved.Users.IsEmpty
                ? null
                : resolved.Users.ToDictionary(user => Id(user.Id), UserWire.ToUser, StringComparer.Ordinal),
            Members = resolved.Members.IsEmpty
                ? null
                : resolved.Members.ToDictionary(
                    m => Id(m.Member.UserId),
                    m => ToResolvedMember(m.Member, m.Permissions),
                    StringComparer.Ordinal
                ),
            Roles = resolved.Roles.IsEmpty
                ? null
                : resolved.Roles.ToDictionary(role => Id(role.Id), RoleWire.ToRole, StringComparer.Ordinal),
            Channels = resolved.Channels.IsEmpty
                ? null
                : resolved.Channels.ToDictionary(
                    c => Id(c.Channel.Id),
                    c => ToChannel(c.Channel, c.Permissions, c.AppPermissions, recipients: null),
                    StringComparer.Ordinal
                ),
            Attachments = resolved.Attachments.IsEmpty
                ? null
                : resolved.Attachments.ToDictionary(a => Id(a.Id), a => ToAttachment(a, applicationId), StringComparer.Ordinal),
            Messages = resolved.Messages.IsEmpty
                ? null
                : resolved.Messages.ToDictionary(m => Id(m.Message.Id), ToMessage, StringComparer.Ordinal),
        };
    }

    // The message as the message routes return it (stored components included), its users read from the creation, never from the state.
    private static MessageResponse ToMessage(ResolvedMessage resolved) =>
        MessageWire.ToResponse(resolved.Message, id => resolved.Users.FirstOrDefault(user => user.Id == id));

    // A file upload sends the IDs of its files, allocated by the commit as attachment options named by the field.
    private static InteractionModalComponentPayload ToModalComponent(
        SubmittedModalComponent component,
        ImmutableArray<InteractionOptionInput> files
    ) =>
        new()
        {
            Type = component.Type,
            Id = component.Id,
            CustomId = component.CustomId,
            Value = component.CustomId is null
                ? null
                : component.Type switch
                {
                    MessageComponents.TextInput => InteractionOptionValue.OfString(component.Value ?? string.Empty),
                    MessageComponents.RadioGroup => component.Value is { } chosen
                        ? InteractionOptionValue.OfString(chosen)
                        : InteractionOptionValue.OfNull(),
                    MessageComponents.Checkbox => InteractionOptionValue.OfBoolean(component.Checked),
                    _ => null,
                },
            Values = component.CustomId is null
                ? null
                : component.Type switch
                {
                    MessageComponents.FileUpload =>
                    [
                        .. files
                            .Where(file => file.Type == InteractionOptionType.Attachment && file.Name == component.CustomId)
                            .Select(file => Id(file.Id)),
                    ],
                    MessageComponents.TextInput or MessageComponents.RadioGroup or MessageComponents.Checkbox => null,
                    _ => [.. component.Values],
                },
            Component = component.Child is { } child ? ToModalComponent(child, files) : null,
            Components =
                component.Type == MessageComponents.ActionRow ? [.. component.Children.Select(c => ToModalComponent(c, files))] : null,
        };

    /// <summary>
    /// Projects a partial channel. <paramref name="recipients"/> is given for the private channel an interaction is invoked in only: the docs
    /// list the fields of a resolved channel, without <c>recipients</c> nor the group DM ones (<c>icon</c>, <c>owner_id</c>,
    /// <c>application_id</c>, <c>managed</c>), so they are omitted there. A private channel, DM or group DM, has neither <c>permissions</c> nor
    /// <c>app_permissions</c>; a guild channel has <c>app_permissions</c>, the bot user's, only when the bot user is a member of the guild
    /// (<paramref name="appPermissions"/> is otherwise <see langword="null"/>). A thread, invoked in or resolved, adds <c>thread_metadata</c>
    /// and has no <c>position</c>; the post an interaction is invoked in also has its <c>applied_tags</c> (hypothesis: the docs list the fields of
    /// a resolved channel, not those of the invoked one).
    /// </summary>
    private static InteractionChannelPayload ToChannel(
        ChannelSnapshot channel,
        ulong permissions,
        ulong? appPermissions,
        IEnumerable<UserSnapshot>? recipients
    )
    {
        if (channel.GuildId is null)
        {
            // Only the group DM of the interaction itself has them, as GET /channels/{channel_id} returns them (hypothesis, UR-125).
            var group = recipients is null ? null : channel.Group;
            return new InteractionChannelPayload
            {
                Id = Id(channel.Id),
                Type = (int)channel.Kind,
                Flags = channel.Flags,
                LastMessageId = channel.LastMessageId is { } last ? Id(last) : null,
                LastPinTimestamp = channel.LastPinTimestamp?.ToString("O", CultureInfo.InvariantCulture),
                Recipients = recipients is null ? null : [.. recipients.Select(UserWire.ToUser)],
                Name = channel.Name,
                Icon = group?.IconHash,
                OwnerId = group is null ? null : Id(group.OwnerId),
                ApplicationId = group?.ApplicationId is { } application ? Id(application) : null,
                Managed = group?.Managed,
            };
        }

        var traits = channel.Traits;
        return new InteractionChannelPayload
        {
            Id = Id(channel.Id),
            Type = (int)channel.Kind,
            Name = channel.Name,
            GuildId = Id(channel.GuildId.Value),
            Position = traits.SortGroup == ChannelSortGroup.None ? null : channel.Position,
            Permissions = Id(permissions),
            AppPermissions = appPermissions is { } bits ? Id(bits) : null,
            Flags = channel.Flags,
            ParentId = channel.ParentId is { } parent ? Id(parent) : null,
            Nsfw = traits.HasNsfw ? channel.Nsfw : null,
            LastMessageId = channel.LastMessageId is { } lastMessage ? Id(lastMessage) : null,
            LastPinTimestamp = channel.LastPinTimestamp?.ToString("O", CultureInfo.InvariantCulture),
            RateLimitPerUser = traits.HasSlowmode ? channel.RateLimitPerUser : null,
            Topic = traits.TopicMaxLength > 0 ? channel.Topic : null,
            ThreadMetadata = channel.Thread is null ? null : ThreadWire.ToThread(channel).ThreadMetadata,

            // No recipients: a resolved channel, whose fields the docs list without this one.
            AppliedTags = recipients is not null && channel.Thread?.AppliedTagIds is { } tags ? [.. tags.Select(Id)] : null,
        };
    }

    private static InteractionMemberPayload ToMember(MemberSnapshot member, UserSnapshot user, ulong permissions) =>
        new()
        {
            User = UserWire.ToUser(user),
            Nick = member.Nick,
            Avatar = member.AvatarHash,
            Banner = member.BannerHash,
            Roles = [.. member.RoleIds.Select(Id)],
            JoinedAt = member.JoinedAt.ToString("O", CultureInfo.InvariantCulture),
            PremiumSince = null,
            Deaf = member.Deaf,
            Mute = member.Mute,
            Flags = member.Flags,
            Pending = false,
            Permissions = Id(permissions),
            CommunicationDisabledUntil = member.CommunicationDisabledUntil?.ToString("O", CultureInfo.InvariantCulture),
        };

    private static InteractionResolvedMemberPayload ToResolvedMember(MemberSnapshot member, ulong permissions) =>
        new()
        {
            Nick = member.Nick,
            Avatar = member.AvatarHash,
            Banner = member.BannerHash,
            Roles = [.. member.RoleIds.Select(Id)],
            JoinedAt = member.JoinedAt.ToString("O", CultureInfo.InvariantCulture),
            PremiumSince = null,
            Flags = member.Flags,
            Pending = false,
            Permissions = Id(permissions),
            CommunicationDisabledUntil = member.CommunicationDisabledUntil?.ToString("O", CultureInfo.InvariantCulture),
        };

    private static MessageAttachmentResponse ToAttachment(InteractionAttachment attachment, ulong applicationId)
    {
        var upload = attachment.Upload;
        var path = $"/ephemeral-attachments/{Id(applicationId)}/{Id(attachment.Id)}/{Uri.EscapeDataString(upload.FileName)}";
        return new MessageAttachmentResponse
        {
            Id = Id(attachment.Id),
            FileName = upload.FileName,
            Size = upload.Content.Length,
            Url = MessageWire.CdnHost + path,
            ProxyUrl = MediaHost + path,
            ContentType = upload.ContentType,

            // An option upload is an ephemeral attachment: it lives with the interaction, not in a message.
            Ephemeral = true,
        };
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
