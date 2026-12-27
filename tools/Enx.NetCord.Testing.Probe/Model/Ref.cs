namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>Where a symbolic snowflake comes from.</summary>
internal enum RefKind
{
    /// <summary>Read from the configuration (<c>Guilds:G1</c>).</summary>
    Configured,

    /// <summary>The application (<c>$APP</c>).</summary>
    Application,

    /// <summary>The bot user, read by the pre-flight checks.</summary>
    Bot,

    /// <summary>The snowflake <c>1</c>: a resource that does not exist.</summary>
    Unknown,

    /// <summary>A resource created by the run (<c>probe-…</c>).</summary>
    Temporary,

    /// <summary>A value captured from an earlier response.</summary>
    Captured,

    /// <summary>A configured guild the bot is in and that maps to a given shard: chosen at run time among the whitelist.</summary>
    ShardGuild,
}

/// <summary>
/// A symbolic snowflake. A route or a body never holds a literal ID, only a <see cref="Ref"/>: the real value is
/// resolved at run time, and the plan shows <see cref="Label"/>.
/// </summary>
internal sealed class Ref
{
    internal Ref(RefKind kind, string label, string? configurationKey = null, int definedAt = -1, int shard = -1, int shardCount = 0)
    {
        Kind = kind;
        Label = label;
        ConfigurationKey = configurationKey;
        DefinedAt = definedAt;
        Shard = shard;
        ShardCount = shardCount;
    }

    /// <summary>The shard a <see cref="RefKind.ShardGuild"/> must map to.</summary>
    public int Shard { get; }

    /// <summary>The number of shards a <see cref="RefKind.ShardGuild"/> is counted in.</summary>
    public int ShardCount { get; }

    /// <summary>Where the value comes from.</summary>
    public RefKind Kind { get; }

    /// <summary>How the plan and the summary show it: <c>$G1</c>, <c>{channel}</c>, <c>1</c>.</summary>
    public string Label { get; }

    /// <summary>The configuration key, for a configured reference.</summary>
    public string? ConfigurationKey { get; }

    /// <summary>
    /// Index of the step that defines the value (a capture), <c>-1</c> for what exists before step 1.
    /// Using a captured value in an earlier step is a plan error.
    /// </summary>
    public int DefinedAt { get; }

    /// <summary>
    /// The mention of this account, written inside a JSON string: <c>"hello {{account.Mention}}"</c>. Only a step that declares
    /// real mentions for the account accepts it.
    /// </summary>
    public UserMention Mention => new(this);

    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>The mention <c>&lt;@id&gt;</c> of a symbolic account, inside a string of a JSON body.</summary>
internal sealed record UserMention(Ref Account);

/// <summary>
/// A symbolic secret (an interaction or webhook token): usable in a route, masked everywhere else. It is refused in a
/// body and in an instruction, and nothing in a scenario can read its value.
/// </summary>
internal sealed class SecretRef
{
    internal SecretRef(string kind, string label, SecretRef? alteredFrom = null, int definedAt = -1)
    {
        Kind = kind;
        Label = label;
        AlteredFrom = alteredFrom;
        DefinedAt = definedAt;
    }

    /// <summary>The family used in the alias, for example <c>interaction-token</c>.</summary>
    public string Kind { get; }

    /// <summary>How the plan shows it, for example <c>{token}</c> or <c>{token~altered}</c>.</summary>
    public string Label { get; }

    /// <summary>The token this one is a copy of, for an altered token.</summary>
    public SecretRef? AlteredFrom { get; }

    /// <summary>Index of the step that captures it, <c>-1</c> for none.</summary>
    public int DefinedAt { get; }

    /// <summary>
    /// A plausible but wrong copy of this token. Its value is derived at run time, keeps the token prefix and is
    /// registered for redaction under its own alias before any request uses it.
    /// </summary>
    public SecretRef Altered() => new(Kind, Label.TrimEnd('}') + "~altered}", this, DefinedAt);

    /// <inheritdoc />
    public override string ToString() => Label;
}
