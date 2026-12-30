namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded invite; <see langword="null"/> means the defaults of the route: 24 hours, unlimited uses.</summary>
/// <remarks>
/// The values are read when the invite is created (see <see cref="SeededTextChannel.Invite"/>) and stay within the bounds of
/// <c>POST /channels/{channel_id}/invites</c>. An invite that would be born used up or already expired is refused.
/// </remarks>
public sealed class SeededInviteOptions
{
    /// <summary>Gets how long the invite works, counted from <see cref="CreatedAt"/>.</summary>
    /// <remarks>
    /// Whole seconds, at most 60 days (5184000 seconds); <see langword="null"/> for 24 hours and <see cref="TimeSpan.Zero"/> for an
    /// invite that never expires. An expired invite is unknown to every operation and no event announces it: advance the fake's clock to
    /// reach it.
    /// </remarks>
    public TimeSpan? MaxAge { get; init; }

    /// <summary>Gets how many members can join through the invite, at most 100; <c>0</c> for unlimited.</summary>
    /// <remarks>The member whose arrival reaches it deletes the invite.</remarks>
    public int MaxUses { get; init; }

    /// <summary>Gets how many times the invite was already used: zero or more, and below a nonzero <see cref="MaxUses"/>.</summary>
    /// <remarks>Read back by the invite lists. <c>INVITE_CREATE</c> is documented to always carry zero.</remarks>
    public int Uses { get; init; }

    /// <summary>Gets whether the invite grants temporary membership. It is returned as it is and never enforced.</summary>
    public bool Temporary { get; init; }

    /// <summary>Gets when the invite was created; <see langword="null"/> for the fake's clock.</summary>
    /// <remarks>
    /// The lifetime counts from it. It is not compared with the clock: a future instant is accepted. Returned as the same instant in UTC.
    /// </remarks>
    public DateTimeOffset? CreatedAt { get; init; }
}
