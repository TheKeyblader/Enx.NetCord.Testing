using NetCord;

namespace Enx.NetCord.Testing.State;

// The single place where the state computes permissions (ADR 0019, § 1; ADR 0007, § 2): every value the fake shows and every refusal it
// makes reads these functions. Two readings: the computed value is the one shown, the effective value (with the implicit permissions) is
// the one applied. The overwrites of a channel are read by ChannelPermissionsUnderLock; they are written in FakeDiscordState.Overwrites.cs.
internal sealed partial class FakeDiscordState
{
    /// <summary>Every permission Discord defines (bits 0 to 52, bit 47 unused): what an owner or an administrator holds.</summary>
    internal const ulong AllPermissions = ((1UL << 53) - 1) & ~(1UL << 47);

    private const ulong AdministratorPermission = (ulong)Permissions.Administrator;
    private const ulong ViewChannelPermission = (ulong)Permissions.ViewChannel;
    private const ulong ConnectPermission = (ulong)Permissions.Connect;

    /// <summary>What a member in timeout keeps of their permissions (<c>permissions.mdx</c>, "Permissions For Timed Out Members").</summary>
    private const ulong TimedOutPermissions = ViewChannelPermission | (ulong)Permissions.ReadMessageHistory;

    /// <summary>What a member who cannot send messages in a channel loses with it (<c>permissions.mdx</c>, "Implicit Permissions").</summary>
    private const ulong PermissionsImpliedBySendMessages = (ulong)(
        Permissions.MentionEveryone | Permissions.SendTtsMessages | Permissions.AttachFiles | Permissions.EmbedLinks
    );

    /// <summary>
    /// The <c>app_permissions</c> of an interaction in a DM with the bot: <c>EMBED_LINKS | ATTACH_FILES | MENTION_EVERYONE |
    /// USE_EXTERNAL_EMOJIS</c> (<c>receiving-and-responding.mdx</c>, interaction structure, note ***).
    /// </summary>
    internal const ulong BotDmPermissions = (1UL << 14) | (1UL << 15) | (1UL << 17) | (1UL << 18);

    /// <summary>
    /// The permissions of an interaction in a private channel other than the DM with the bot (a group DM, a DM between two users):
    /// <c>EMBED_LINKS | ATTACH_FILES | MENTION_EVERYONE</c> (<c>receiving-and-responding.mdx</c>, interaction structure, note ***).
    /// </summary>
    internal const ulong PrivateChannelPermissions = (1UL << 14) | (1UL << 15) | (1UL << 17);

    /// <summary>
    /// The permissions a response uses in a guild: <c>EMBED_LINKS | ATTACH_FILES | MENTION_EVERYONE | USE_EXTERNAL_EMOJIS</c>. They limit the
    /// <c>app_permissions</c> that do not come from the bot user: the invoking user's when only their installation authorizes the interaction
    /// (ADR 0007, amendment 07D, § 2; hypothesis, UR-125), those of <c>@everyone</c> where the application is installed without its bot user
    /// (ADR 0004, amendment 04L, § 3).
    /// </summary>
    internal const ulong ResponsePermissions = (1UL << 14) | (1UL << 15) | (1UL << 17) | (1UL << 18);

    /// <summary>
    /// Computes the permissions an interaction carries, all computed values of its channel (no implicit permission). <c>User</c>: the invoking
    /// user's. <c>App</c>, the root <c>app_permissions</c>, follows the installations written in the interaction (ADR 0007, amendment 07D, § 2;
    /// ADR 0004, amendment 04L, § 3): in a guild, with a guild installation, the bot user's when it is a member, otherwise
    /// <see cref="InstalledApplicationPermissionsUnderLock"/>; with the user installation alone, the invoking user's; those two are limited to
    /// <see cref="ResponsePermissions"/>. <c>ChannelApp</c>, the <c>app_permissions</c> of a partial channel: the bot user's permissions,
    /// <see langword="null"/> when it is not a member (<c>change-log.mdx</c>, 2026-07-16) and outside a guild; it never depends on the
    /// installations. In a private channel the first two are fixed: the DM with the bot has its own value (<see cref="IsBotDm"/>). Call only
    /// under the lock.
    /// </summary>
    private (ulong User, ulong App, ulong? ChannelApp) InvocationPermissionsUnderLock(
        ChannelEntity channel,
        GuildEntity? guild,
        MemberEntity? member,
        InteractionOwners owners
    )
    {
        if (guild is null || member is null)
        {
            var bits = IsBotDm(channel) ? BotDmPermissions : PrivateChannelPermissions;
            return (bits, bits, null);
        }

        var user = ChannelPermissionsUnderLock(guild, channel, member);
        var bot = BotChannelPermissionsUnderLock(guild, channel);
        var app = owners.GuildInstall is null
            ? user & ResponsePermissions
            : bot ?? (InstalledApplicationPermissionsUnderLock(guild, channel) & ResponsePermissions);
        return (user, app, bot);
    }

    /// <summary>
    /// Whether the messages an interaction creates keep their <c>tts</c> (<see cref="InteractionSnapshot.MaySendTts"/>): the
    /// <c>SEND_TTS_MESSAGES</c>, in the channel, of whoever the <c>App</c> of <see cref="InvocationPermissionsUnderLock"/> comes from, read
    /// before it is cut to <see cref="ResponsePermissions"/>, which do not include it. That is the bot user, or <c>@everyone</c> where the
    /// application is installed without it (<c>change-log.mdx</c>, 2022-06-29), or the invoking user, whose <c>User</c> is
    /// <paramref name="userPermissions"/>, when only their installation authorizes the interaction (hypothesis). A private channel keeps the
    /// <c>tts</c> (hypothesis), as a channel route does. Call only under the lock.
    /// </summary>
    private bool MaySendTtsUnderLock(ChannelEntity channel, GuildEntity? guild, InteractionOwners owners, ulong userPermissions)
    {
        if (guild is null)
        {
            return true;
        }

        var bits = owners.GuildInstall is null
            ? userPermissions
            : BotChannelPermissionsUnderLock(guild, channel) ?? InstalledApplicationPermissionsUnderLock(guild, channel);
        return (bits & (ulong)Permissions.SendTtsMessages) != 0;
    }

    /// <summary>
    /// The computed permissions of the bot user in a channel, or <see langword="null"/> when it is not a member of the guild. Call only under
    /// the lock.
    /// </summary>
    private ulong? BotChannelPermissionsUnderLock(GuildEntity guild, ChannelEntity channel) =>
        _botId is { } botId && _members.TryGetValue((guild.Id, botId), out var bot)
            ? ChannelPermissionsUnderLock(guild, channel, bot)
            : null;

    /// <summary>
    /// Computes the permissions of an application installed in a guild without its bot user: those of <c>@everyone</c> in the channel (every
    /// one for an administrator, otherwise the role then its overwrite), before they are cut to <see cref="ResponsePermissions"/>
    /// (<c>change-log.mdx</c>, 2022-06-29; ADR 0004, amendment 04L, § 3; ADR 0019, § 5). The owner of the guild plays no part. Call only under
    /// the lock.
    /// </summary>
    private ulong InstalledApplicationPermissionsUnderLock(GuildEntity guild, ChannelEntity channel)
    {
        var everyone = _roles[guild.Id].Permissions;
        return (everyone & AdministratorPermission) != 0
            ? AllPermissions
            : ApplyEveryoneOverwrite(everyone, guild, OverwrittenChannelUnderLock(channel));
    }

    // The channel whose overwrites apply: a thread has none of its own, those of its parent apply to it (ADR 0020, § 4).
    private ChannelEntity OverwrittenChannelUnderLock(ChannelEntity channel) =>
        channel.Thread is null ? channel : _channels[channel.ParentId!.Value];

    /// <summary>
    /// The computed permissions of a member in a guild: every permission for the stored owner or an administrator, otherwise the OR of
    /// <c>@everyone</c> and of their roles, cut to what a timeout leaves. Call only under the lock.
    /// </summary>
    private ulong GuildPermissionsUnderLock(GuildEntity guild, MemberEntity member)
    {
        if (guild.OwnerId == member.UserId)
        {
            return AllPermissions;
        }

        var bits = RolePermissionsUnderLock(guild, member.RoleIds);
        return (bits & AdministratorPermission) != 0 ? AllPermissions : CutByTimeout(member, bits);
    }

    /// <summary>
    /// The computed permissions of a member in a channel of the guild (<c>permissions.mdx</c>, "Permission Overwrites"): every permission
    /// for the stored owner or an administrator; otherwise the permissions of the roles, then the overwrites of the channel (that of
    /// <c>@everyone</c>, the union of those of the member's roles, that of the member, each denying before allowing), cut to what a timeout
    /// leaves. The list of the category is never read (ADR 0019, § 5). A thread has the value of its parent channel, unchanged: this is the
    /// value shown. Call only under the lock.
    /// </summary>
    private ulong ChannelPermissionsUnderLock(GuildEntity guild, ChannelEntity channel, MemberEntity member)
    {
        var bits = RolePermissionsUnderLock(guild, member.RoleIds);
        if (guild.OwnerId == member.UserId || (bits & AdministratorPermission) != 0)
        {
            return AllPermissions;
        }

        ulong roleAllow = 0;
        ulong roleDeny = 0;
        PermissionOverwriteValue? own = null;
        var overwritten = OverwrittenChannelUnderLock(channel);
        foreach (var overwrite in overwritten.Overwrites)
        {
            if (!AppliesTo(overwrite, guild, member))
            {
                continue;
            }

            if (overwrite.Kind == PermissionOverwriteKind.Member)
            {
                own = overwrite;
            }
            else if (overwrite.TargetId != guild.Id)
            {
                roleAllow |= overwrite.Allow;
                roleDeny |= overwrite.Deny;
            }
        }

        bits = ApplyEveryoneOverwrite(bits, guild, overwritten);
        bits = (bits & ~roleDeny) | roleAllow;
        if (own is { } mine)
        {
            bits = (bits & ~mine.Deny) | mine.Allow;
        }

        return CutByTimeout(member, bits);
    }

    // Whether an overwrite is one of those a member is under: that of @everyone, of one of their roles, or their own.
    private static bool AppliesTo(PermissionOverwriteValue overwrite, GuildEntity guild, MemberEntity member) =>
        overwrite.Kind == PermissionOverwriteKind.Member
            ? overwrite.TargetId == member.UserId
            : overwrite.TargetId == guild.Id || member.RoleIds.Contains(overwrite.TargetId);

    // The overwrite of @everyone, the first one Discord applies: its refusals, then its grants.
    private static ulong ApplyEveryoneOverwrite(ulong bits, GuildEntity guild, ChannelEntity channel)
    {
        foreach (var overwrite in channel.Overwrites)
        {
            if (overwrite.TargetId == guild.Id && overwrite.Kind == PermissionOverwriteKind.Role)
            {
                return (bits & ~overwrite.Deny) | overwrite.Allow;
            }
        }

        return bits;
    }

    private ulong CutByTimeout(MemberEntity member, ulong bits) =>
        member.CommunicationDisabledUntil is { } until && until > ReadClock() ? bits & TimedOutPermissions : bits;

    /// <summary>
    /// The permissions applied to a member: the computed ones of the channel (of the guild when <paramref name="channel"/> is
    /// <see langword="null"/>), then, in a channel, the implicit permissions. In a thread, <c>SEND_MESSAGES</c> first takes the value of
    /// <c>SEND_MESSAGES_IN_THREADS</c> (<c>threads.mdx</c>, "Permissions"), so whoever asks for it in a thread asks for the right one. Call
    /// only under the lock.
    /// </summary>
    private ulong EffectivePermissionsUnderLock(GuildEntity guild, ChannelEntity? channel, MemberEntity member)
    {
        if (channel is null)
        {
            return GuildPermissionsUnderLock(guild, member);
        }

        var bits = ChannelPermissionsUnderLock(guild, channel, member);
        if ((bits & ViewChannelPermission) == 0)
        {
            return 0;
        }

        if (ChannelTraits.Of(channel.Kind).Family == ChannelFamily.Voice && (bits & ConnectPermission) == 0)
        {
            return ViewChannelPermission;
        }

        if (channel.Thread is not null)
        {
            bits =
                (bits & (ulong)Permissions.SendMessagesInThreads) != 0
                    ? bits | (ulong)Permissions.SendMessages
                    : bits & ~(ulong)Permissions.SendMessages;
        }

        return (bits & (ulong)Permissions.SendMessages) == 0 ? bits & ~PermissionsImpliedBySendMessages : bits;
    }

    /// <summary>
    /// Whether a member sees a channel (<c>permissions.mdx</c>, "Channel Visibility"): with <c>VIEW_CHANNEL</c>, connected to it, or, for a
    /// category, seeing one of its channels. A thread is seen with its parent; a private one also takes being in it or
    /// <c>MANAGE_THREADS</c>. Call only under the lock.
    /// </summary>
    private bool IsViewedUnderLock(GuildEntity guild, ChannelEntity channel, MemberEntity member) =>
        channel.Thread is not null
            ? IsThreadViewedUnderLock(guild, channel, member)
            : (ChannelPermissionsUnderLock(guild, channel, member) & ViewChannelPermission) != 0
                || IsConnectedUnderLock(member, channel)
                || (
                    ChannelTraits.Of(channel.Kind).Family == ChannelFamily.Category
                    && guild.ChannelIds.Any(id =>
                        _channels[id] is var child && child.ParentId == channel.Id && IsViewedUnderLock(guild, child, member)
                    )
                );

    /// <summary>
    /// Whether the bot may reach a channel of a guild it is a member of: it sees it and, for a voice or stage channel, holds <c>CONNECT</c> or
    /// is connected to it (ADR 0019, § 2). Call only under the lock.
    /// </summary>
    private bool IsAccessibleToBotUnderLock(ChannelEntity channel)
    {
        var guild = _guilds[channel.GuildId!.Value];
        var bot = _members[(guild.Id, _botId!.Value)];
        return IsViewedUnderLock(guild, channel, bot)
            && (
                ChannelTraits.Of(channel.Kind).Family != ChannelFamily.Voice
                || (ChannelPermissionsUnderLock(guild, channel, bot) & ConnectPermission) != 0
                || IsConnectedUnderLock(bot, channel)
            );
    }

    private bool IsConnectedUnderLock(MemberEntity member, ChannelEntity channel) =>
        _voiceStates.TryGetValue((member.GuildId, member.UserId), out var voice) && voice.ChannelId == channel.Id;

    /// <summary>
    /// The one refusal of a missing permission of the bot, in a guild it is a member of (ADR 0019, § 2): <see cref="StateCaller.Fixture"/> is
    /// never judged. <paramref name="channel"/> is <see langword="null"/> for a permission of the guild. Call only under the lock.
    /// </summary>
    private StateFailure? CheckPermissionsUnderLock(
        StateCaller caller,
        GuildEntity guild,
        ChannelEntity? channel,
        RequiredPermissions required
    ) =>
        caller == StateCaller.Fixture
        || required.Bits == 0
        || required.IsMetBy(EffectivePermissionsUnderLock(guild, channel, BotMemberUnderLock(guild)))
            ? null
            : new StateFailure(StateFailureKind.MissingPermissions, channel?.Id ?? guild.Id);

    /// <summary>
    /// <see cref="CheckPermissionsUnderLock"/> for a resolved channel: a private channel has no permission. Call only under the lock.
    /// </summary>
    private StateFailure? CheckChannelPermissionsUnderLock(StateCaller caller, ChannelEntity channel, RequiredPermissions required) =>
        channel.GuildId is { } guildId ? CheckPermissionsUnderLock(caller, _guilds[guildId], channel, required) : null;

    /// <summary>
    /// What the text <paramref name="caller"/> writes in a channel through a channel route may hold (ADR 0019, § 2 and amendment 19B): the
    /// bot needs <c>MENTION_EVERYONE</c> and <c>USE_EXTERNAL_EMOJIS</c> in its computed value of the channel.
    /// <see cref="StateCaller.Fixture"/> and a private channel are exempt. A filter, never a refusal. Call only under the lock.
    /// </summary>
    private MessageWritePermissions ChannelWritePermissionsUnderLock(StateCaller caller, ChannelEntity channel)
    {
        if (caller == StateCaller.Fixture || channel.GuildId is not { } guildId)
        {
            return MessageWritePermissions.All;
        }

        var guild = _guilds[guildId];
        return MessageWritePermissions.From(ChannelPermissionsUnderLock(guild, channel, BotMemberUnderLock(guild)));
    }

    /// <summary>
    /// The rank of a role (ADR 0019, § 4): the greater position is higher, then, at the same position, the smaller ID. <c>@everyone</c> is
    /// under every other role, whatever their position.
    /// </summary>
    private static (int Position, bool IsRole, ulong Age) RankOf(GuildEntity guild, RoleEntity role, int? position = null) =>
        (position ?? role.Position, role.Id != guild.Id, ulong.MaxValue - role.Id);

    /// <summary>The rank of the highest role of a member, that of <c>@everyone</c> for a member with no role. Call only under the lock.</summary>
    private (int Position, bool IsRole, ulong Age) HighestRoleUnderLock(GuildEntity guild, MemberEntity member) =>
        member.RoleIds.Append(guild.Id).Max(roleId => RankOf(guild, _roles[roleId]));

    /// <summary>
    /// Whether a rank is out of the way of <paramref name="actor"/> (ADR 0019, § 4): strictly below their highest role, any rank for the
    /// owner of the guild. <c>ADMINISTRATOR</c> plays no part. Call only under the lock.
    /// </summary>
    private bool IsBelowUnderLock(GuildEntity guild, MemberEntity actor, (int Position, bool IsRole, ulong Age) rank) =>
        actor.UserId == guild.OwnerId || rank.CompareTo(HighestRoleUnderLock(guild, actor)) < 0;

    /// <summary>
    /// The refusal of the <see cref="StateCaller.Bot"/> caller that acts on a role which is not below its highest one; <paramref
    /// name="position"/> judges the role as if it were moved there. Call only under the lock.
    /// </summary>
    private StateFailure? CheckRoleBelowBotUnderLock(StateCaller caller, GuildEntity guild, RoleEntity role, int? position = null) =>
        caller == StateCaller.Fixture || IsBelowUnderLock(guild, BotMemberUnderLock(guild), RankOf(guild, role, position))
            ? null
            : new StateFailure(StateFailureKind.MissingPermissions, role.Id);

    /// <summary>
    /// The refusal of the <see cref="StateCaller.Bot"/> caller that acts on a member whose highest role is not below its own: the bot itself
    /// among them, and the owner of the guild, who is below nobody. Call only under the lock.
    /// </summary>
    private StateFailure? CheckMemberBelowBotUnderLock(StateCaller caller, GuildEntity guild, MemberEntity member) =>
        caller == StateCaller.Fixture
        || (member.UserId != guild.OwnerId && IsBelowUnderLock(guild, BotMemberUnderLock(guild), HighestRoleUnderLock(guild, member)))
            ? null
            : new StateFailure(StateFailureKind.MissingPermissions, member.UserId);

    /// <summary>
    /// The one "grant only what you have" rule (ADR 0019, § 4 and § 5): the bits an operation of the <see cref="StateCaller.Bot"/> caller
    /// adds to a role, or allows and denies in an overwrite, are bits of <paramref name="held"/>. The operation chooses that base: the
    /// permissions of the bot in the guild for a role; those in the guild or in the parent category, never in the channel itself, for an
    /// overwrite. A base with <c>ADMINISTRATOR</c> grants any bit.
    /// </summary>
    private static StateFailure? CheckGrantedBits(StateCaller caller, ulong granted, ulong held, ulong resourceId) =>
        caller == StateCaller.Fixture || (held & AdministratorPermission) != 0 || (granted & ~held) == 0
            ? null
            : new StateFailure(StateFailureKind.MissingPermissions, resourceId);

    /// <summary>The membership of the bot in a guild it is a member of. Call only under the lock.</summary>
    private MemberEntity BotMemberUnderLock(GuildEntity guild) => _members[(guild.Id, _botId!.Value)];

    /// <summary>Whether <c>@everyone</c> or one of the given roles of the guild has the <c>ADMINISTRATOR</c> permission. Call only under the lock.</summary>
    private bool HasAdministratorUnderLock(GuildEntity guild, IEnumerable<ulong> roleIds) =>
        (RolePermissionsUnderLock(guild, roleIds) & AdministratorPermission) != 0;

    private ulong RolePermissionsUnderLock(GuildEntity guild, IEnumerable<ulong> roleIds) =>
        roleIds
            .Append(guild.Id)
            .Aggregate(0UL, (bits, roleId) => _roles.TryGetValue(roleId, out var role) ? bits | role.Permissions : bits);
}
