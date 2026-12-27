namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>A cost the scenario declares because the tool cannot derive it from the plan.</summary>
internal abstract record Cost
{
    /// <summary>Consumes a Discord quota (<c>Cost.Quota("application-commands-create", 201, "200 per day per scope")</c>).</summary>
    public static Cost Quota(string name, int amount, string limit) => new QuotaCost(name, amount, limit);

    /// <summary>Has a destructive effect (<c>Cost.Destructive("bans $Second from $G1, then unbans")</c>).</summary>
    public static Cost Destructive(string effect) => new DestructiveCost(effect);

    /// <summary>
    /// Something to read before accepting that consumes no quota and loses nothing of the user's, such as how to rerun a part of the
    /// plan (<c>Cost.Note("a partial rerun takes whole gesture groups")</c>). On its own it does not ask for the typed identifier.
    /// </summary>
    public static Cost Note(string text) => new NoteCost(text);

    /// <summary>A short text for the plan.</summary>
    public abstract string Describe();

    /// <summary>
    /// The costs of a run as they are announced: the amounts of the quotas of one name and limit add up, and an effect or a note
    /// declared several times is written once. Quotas and effects come first, then the notes, each in the order of its first
    /// occurrence.
    /// </summary>
    public static IReadOnlyList<Cost> Merge(IEnumerable<Cost> costs)
    {
        var merged = new List<Cost>();
        foreach (var cost in costs)
        {
            if (cost is QuotaCost quota && merged.FindIndex(c => Same(c, quota)) is var at and >= 0)
            {
                merged[at] = quota with { Amount = ((QuotaCost)merged[at]).Amount + quota.Amount };
            }
            else if (!merged.Contains(cost))
            {
                merged.Add(cost);
            }
        }

        return [.. merged.OrderBy(c => c is NoteCost)];

        static bool Same(Cost other, QuotaCost quota) => other is QuotaCost q && q.Name == quota.Name && q.Limit == quota.Limit;
    }
}

/// <summary>A quota consumed.</summary>
internal sealed record QuotaCost(string Name, int Amount, string Limit) : Cost
{
    /// <inheritdoc />
    public override string Describe() => $"quota {Name}: {Amount} ({Limit})";
}

/// <summary>A destructive effect.</summary>
internal sealed record DestructiveCost(string Effect) : Cost
{
    /// <inheritdoc />
    public override string Describe() => $"destructive: {Effect}";
}

/// <summary>A note to read before accepting.</summary>
internal sealed record NoteCost(string Text) : Cost
{
    /// <inheritdoc />
    public override string Describe() => $"note: {Text}";
}

/// <summary>An exception raised while declaring a scenario: a plan error, visible from <c>plan</c>.</summary>
internal sealed class ScenarioException(string message) : Exception(message);
