using NetCord.Gateway;

namespace Enx.NetCord.Testing;

/// <summary>An activity of a seeded presence: a game, a stream, a custom status.</summary>
/// <remarks>
/// The creation instant of the activity (<c>created_at</c>) comes from the clock of the fake. The Rich Presence fields (assets, party,
/// timestamps, buttons, emoji) are not modeled.
/// </remarks>
public sealed class SeededActivity
{
    /// <summary>Initializes a new instance of the <see cref="SeededActivity"/> class.</summary>
    /// <param name="name">The name of the activity; <see cref="DiscordSeed.SetPresence"/> refuses an empty one.</param>
    /// <param name="type">The type of the activity; <see cref="DiscordSeed.SetPresence"/> refuses a value Discord does not define.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public SeededActivity(string name, UserActivityType type = UserActivityType.Playing)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Type = type;
    }

    /// <summary>Gets the name of the activity.</summary>
    public string Name { get; }

    /// <summary>Gets the type of the activity.</summary>
    public UserActivityType Type { get; }

    /// <summary>Gets the party status, or the text of a custom status.</summary>
    public string? State { get; init; }

    /// <summary>Gets what the user is currently doing.</summary>
    public string? Details { get; init; }

    /// <summary>Gets the stream URL of a streaming activity; it is not validated.</summary>
    public string? Url { get; init; }
}
