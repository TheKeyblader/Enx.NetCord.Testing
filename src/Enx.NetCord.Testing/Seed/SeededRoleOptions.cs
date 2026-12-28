using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded guild role; <see langword="null"/> means a role that grants nothing by itself.</summary>
/// <remarks>
/// The role is born with these settings: the Gateway sends them in <c>GUILD_ROLE_CREATE</c> and no <c>GUILD_ROLE_UPDATE</c> follows. The
/// values are read when <c>SeededGuild.Role</c> is called. To change the permissions of a role that already exists, <c>@everyone</c> included,
/// use <see cref="SeededGuild.SetRolePermissions"/>.
/// </remarks>
public sealed class SeededRoleOptions
{
    /// <summary>Gets what the role grants on top of <c>@everyone</c>; none by default.</summary>
    /// <remarks>Any bit is kept and returned as given, one that NetCord does not name included.</remarks>
    public Permissions Permissions { get; init; }

    /// <summary>Gets the color of the role; the default value means no color.</summary>
    public Color Color { get; init; }

    /// <summary>Gets whether the members of the role are shown apart in the member list.</summary>
    public bool Hoist { get; init; }

    /// <summary>Gets whether anyone may mention the role.</summary>
    public bool Mentionable { get; init; }

    /// <summary>Gets whether the role is placed above the bot's own role; below it by default.</summary>
    /// <remarks>
    /// Without it, a seeded role is below the bot's managed role, which sits at the top of the guild. The role stays above the rank of the
    /// bot in a guild where the bot has no managed role (see the <c>botPermissions</c> of <c>DiscordSeed.Guild</c>). Through REST the bot
    /// can neither edit, move, delete, give nor take away a role above its own, nor kick, ban, time out or rename the members who have it,
    /// whatever its permissions (<c>50013</c>). A bot that owns the guild is not limited by it, and the seed is not judged.
    /// </remarks>
    public bool AboveBot { get; init; }
}
