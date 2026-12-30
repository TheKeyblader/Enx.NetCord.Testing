namespace Enx.NetCord.Testing;

/// <summary>Names of the guild features that change what the fake accepts from the bot.</summary>
/// <remarks>A guild can be given any other feature name: it is stored and returned, and changes nothing.</remarks>
public static class GuildFeatures
{
    /// <summary>
    /// COMMUNITY: the bot can create stage channels, and cannot delete the rules channel or the community updates channel of the guild.
    /// Give both it and NEWS to describe a typical Community guild.
    /// </summary>
    public const string Community = "COMMUNITY";

    /// <summary>NEWS: the bot can create announcement channels and convert a text channel into one.</summary>
    public const string News = "NEWS";
}
