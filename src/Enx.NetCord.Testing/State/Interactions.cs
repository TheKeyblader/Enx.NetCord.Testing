using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The interaction as a resource of the state (ADR 0007, § 6): created by one mutation, indexed by ID and by token, never purged.

/// <summary>How an interaction reaches the bot (ADR 0007, § 3); carried by <see cref="InteractionCreated"/> so the Gateway dispatches only its own.</summary>
internal enum InteractionDelivery
{
    /// <summary>The direct path: the test runs the handler itself.</summary>
    Direct = 0,

    /// <summary>An <c>INTERACTION_CREATE</c> dispatch to a connected Gateway client (M3-08).</summary>
    Gateway = 1,

    /// <summary>A signed POST to the bot's HTTP endpoint (M5-02).</summary>
    Http = 2,
}

/// <summary>Discord application command option types (<c>ApplicationCommandOptionType</c>), as the state stores them.</summary>
internal static class InteractionOptionType
{
    internal const int SubCommand = 1;
    internal const int SubCommandGroup = 2;
    internal const int String = 3;
    internal const int Integer = 4;
    internal const int Boolean = 5;
    internal const int User = 6;
    internal const int Channel = 7;
    internal const int Role = 8;
    internal const int Mentionable = 9;
    internal const int Number = 10;
    internal const int Attachment = 11;
}

/// <summary>A file the test attaches to an attachment option; the fake keeps the bytes with the interaction.</summary>
/// <param name="FileName">The file name.</param>
/// <param name="Content">A copy of the content.</param>
/// <param name="ContentType">The media type, or <see langword="null"/> when unknown.</param>
internal sealed record InteractionUpload(string FileName, ImmutableArray<byte> Content, string? ContentType);

/// <summary>
/// One value option of a slash command, as the request states it. Exactly the field of its <see cref="Type"/> is meaningful:
/// <see cref="String"/>, <see cref="Integer"/>, <see cref="Number"/>, <see cref="Boolean"/>, <see cref="Id"/> (user, channel, role,
/// mentionable) or <see cref="Upload"/> (attachment, whose <see cref="Id"/> the creation allocates).
/// </summary>
/// <param name="Name">The option name.</param>
/// <param name="Type">The option type, one of <see cref="InteractionOptionType"/>.</param>
internal sealed record InteractionOptionInput(string Name, int Type)
{
    internal string? String { get; init; }

    internal long Integer { get; init; }

    internal double Number { get; init; }

    internal bool Boolean { get; init; }

    internal ulong Id { get; init; }

    internal InteractionUpload? Upload { get; init; }
}

/// <summary>A slash command invocation to materialize (ADR 0007, § 1).</summary>
/// <param name="CommandName">The command name.</param>
/// <param name="GroupName">The subcommand group, or <see langword="null"/>.</param>
/// <param name="SubcommandName">The subcommand, or <see langword="null"/>.</param>
/// <param name="UserId">The invoking user.</param>
/// <param name="ChannelId">The channel the command is invoked in.</param>
/// <param name="Locale">The invoking user's locale.</param>
/// <param name="Options">The value options of the leaf (the subcommand when there is one), in order.</param>
/// <param name="Delivery">How the interaction reaches the bot.</param>
internal sealed record CreateSlashCommandInput(
    string CommandName,
    string? GroupName,
    string? SubcommandName,
    ulong UserId,
    ulong ChannelId,
    string Locale,
    ImmutableArray<InteractionOptionInput> Options,
    InteractionDelivery Delivery);

/// <summary>An attachment of an attachment option, with its allocated ID.</summary>
/// <param name="Id">The attachment ID.</param>
/// <param name="Upload">The file.</param>
internal sealed record InteractionAttachment(ulong Id, InteractionUpload Upload);

/// <summary>A member resolved by an option, with their permissions in the interaction's channel.</summary>
/// <param name="Member">The membership.</param>
/// <param name="Permissions">The permission bits.</param>
internal sealed record ResolvedMember(MemberSnapshot Member, ulong Permissions);

/// <summary>A channel resolved by an option, with the invoking user's and the application's permissions in it.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Permissions">The invoking user's permission bits.</param>
/// <param name="AppPermissions">The application's permission bits (the bot's; channel overwrites wait for M4-REST-05).</param>
internal sealed record ResolvedChannel(ChannelSnapshot Channel, ulong Permissions, ulong AppPermissions);

/// <summary>The entities the options name (<c>data.resolved</c>), each listed once, in order of first mention.</summary>
internal sealed record InteractionResolved(
    ImmutableArray<UserSnapshot> Users,
    ImmutableArray<ResolvedMember> Members,
    ImmutableArray<RoleSnapshot> Roles,
    ImmutableArray<ResolvedChannel> Channels,
    ImmutableArray<InteractionAttachment> Attachments)
{
    internal bool IsEmpty => Users.IsEmpty && Members.IsEmpty && Roles.IsEmpty && Channels.IsEmpty && Attachments.IsEmpty;
}

/// <summary>A detached interaction (ADR 0007, § 6). Its token is never shown to the test: the bot reads it on the NetCord object.</summary>
internal sealed record InteractionSnapshot(
    ulong Id,
    string Token,
    int Type,
    int CommandType,
    ulong CommandId,
    string CommandName,
    string? GroupName,
    string? SubcommandName,
    ulong UserId,
    ulong ChannelId,
    ulong? GuildId,
    string Locale,
    InteractionDelivery Delivery,
    DateTimeOffset CreatedAt,
    long Ordinal);

/// <summary>
/// Everything the interaction payload is projected from, taken under the lock of the creating commit: the interaction, the invoking
/// user and their membership, the channel (and, for a DM, its recipients), the guild, the computed permissions, the leaf options
/// (attachment IDs assigned) and the resolved entities. The three delivery paths project the same bytes from it (ADR 0007, § 2).
/// </summary>
internal sealed record InteractionCreation(
    InteractionSnapshot Interaction,
    UserSnapshot User,
    MemberSnapshot? Member,
    ulong UserPermissions,
    ChannelSnapshot Channel,
    ImmutableArray<UserSnapshot> ChannelRecipients,
    GuildSnapshot? Guild,
    ulong AppPermissions,
    ImmutableArray<InteractionOptionInput> Options,
    InteractionResolved Resolved);

/// <summary>
/// An interaction was created (ADR 0007, § 6). The Gateway turns only those of <see cref="InteractionDelivery.Gateway"/> into
/// <c>INTERACTION_CREATE</c> (M3-08); going through the ordered flow guarantees the bot sees earlier facts first.
/// </summary>
internal sealed record InteractionCreated(long Number, InteractionCreation Creation) : StateChange(Number);

internal sealed class InteractionEntity(InteractionSnapshot snapshot, ImmutableArray<InteractionOptionInput> options, ImmutableArray<InteractionAttachment> attachments)
{
    internal InteractionSnapshot Snapshot { get; } = snapshot;

    internal ulong Id => Snapshot.Id;

    /// <summary>Gets the leaf options as stated, attachment IDs assigned.</summary>
    internal ImmutableArray<InteractionOptionInput> Options { get; } = options;

    /// <summary>Gets the attached files, kept for the life of the fake (a fake CDN would serve them).</summary>
    internal ImmutableArray<InteractionAttachment> Attachments { get; } = attachments;
}
