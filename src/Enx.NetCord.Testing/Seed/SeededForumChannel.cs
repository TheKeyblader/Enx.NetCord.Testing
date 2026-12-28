using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded forum or media channel.</summary>
/// <remarks>Forum posts arrive with M4-REST-01.</remarks>
public sealed class SeededForumChannel
{
    private readonly FakeDiscord _fake;

    internal SeededForumChannel(FakeDiscord fake, ulong id)
    {
        ArgumentNullException.ThrowIfNull(fake);
        _fake = fake;
        Id = id;
    }

    /// <summary>Gets the channel ID.</summary>
    public ulong Id { get; }

    /// <inheritdoc cref="SeededTextChannel.SetPermissionOverwrite"/>
    public void SetPermissionOverwrite(ulong targetId, Permissions allow = default, Permissions deny = default) =>
        SeedGuard.SetPermissionOverwrite(_fake, Id, targetId, allow, deny);

    /// <inheritdoc cref="SeededTextChannel.RemovePermissionOverwrite"/>
    public void RemovePermissionOverwrite(ulong targetId) => SeedGuard.RemovePermissionOverwrite(_fake, Id, targetId);
}
