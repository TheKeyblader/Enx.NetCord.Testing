namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>A cost the scenario declares because the tool cannot derive it from the plan.</summary>
internal abstract record Cost
{
    /// <summary>Consumes a Discord quota (<c>Cost.Quota("application-commands-create", 201, "200 per day per scope")</c>).</summary>
    public static Cost Quota(string name, int amount, string limit) => new QuotaCost(name, amount, limit);

    /// <summary>Has a destructive effect (<c>Cost.Destructive("bans $Second from $G1, then unbans")</c>).</summary>
    public static Cost Destructive(string effect) => new DestructiveCost(effect);

    /// <summary>A short text for the plan.</summary>
    public abstract string Describe();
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

/// <summary>An exception raised while declaring a scenario: a plan error, visible from <c>plan</c>.</summary>
internal sealed class ScenarioException(string message) : Exception(message);
