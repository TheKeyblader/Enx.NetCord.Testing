namespace SampleBot;

/// <summary>
/// The die <c>!roll</c> throws. Chance is behind an interface so that a test can hand the bot a die whose result it knows.
/// </summary>
public interface IDice
{
    /// <summary>Returns a number from 1 to <paramref name="sides"/>.</summary>
    int Roll(int sides);
}

/// <summary>The die of the real bot.</summary>
public sealed class RandomDice : IDice
{
    /// <inheritdoc />
    public int Roll(int sides) => Random.Shared.Next(1, sides + 1);
}
