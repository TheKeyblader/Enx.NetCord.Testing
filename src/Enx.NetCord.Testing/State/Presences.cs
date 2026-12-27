namespace Enx.NetCord.Testing.State;

/// <summary>The status of a user who is not offline: offline is the absence of a presence.</summary>
internal enum PresenceStatus
{
    /// <summary><c>online</c>.</summary>
    Online,

    /// <summary><c>idle</c>.</summary>
    Idle,

    /// <summary><c>dnd</c>.</summary>
    DoNotDisturb,
}

/// <summary>A client a user is active on: the keys of <c>client_status</c>, declared in the order the state keeps them.</summary>
internal enum PresencePlatform
{
    /// <summary><c>desktop</c>.</summary>
    Desktop,

    /// <summary><c>mobile</c>.</summary>
    Mobile,

    /// <summary><c>web</c>.</summary>
    Web,
}

/// <summary>An activity of a presence.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The activity type (0 to 5).</param>
/// <param name="State">The party status, or the text of a custom status.</param>
/// <param name="Details">What the user is doing.</param>
/// <param name="Url">The stream URL.</param>
/// <param name="CreatedAt">When the activity was added to the presence; assigned by the state and ignored on input.</param>
internal sealed record ActivityValue(string Name, int Type, string? State, string? Details, string? Url, DateTimeOffset CreatedAt);

/// <summary>The presence of a user who is not offline.</summary>
/// <param name="Status">The status.</param>
/// <param name="Activities">The activities, in display order.</param>
/// <param name="Platforms">The clients the user is active on, without duplicates, in the order of <see cref="PresencePlatform"/>.</param>
internal sealed record PresenceValue(
    PresenceStatus Status,
    EquatableArray<ActivityValue> Activities,
    EquatableArray<PresencePlatform> Platforms
);

/// <summary>A detached presence of a user.</summary>
/// <param name="UserId">The user.</param>
/// <param name="Presence">The presence, or <see langword="null"/> for an offline user (the fact of a user who goes offline).</param>
internal sealed record PresenceSnapshot(ulong UserId, PresenceValue? Presence);

/// <summary>A request to replace the whole presence of a user (amendment 04O of ADR 0004).</summary>
/// <param name="UserId">The user.</param>
/// <param name="Presence">The presence, or <see langword="null"/> for offline. The creation instants of its activities are ignored.</param>
internal sealed record SetPresenceInput(ulong UserId, PresenceValue? Presence);
