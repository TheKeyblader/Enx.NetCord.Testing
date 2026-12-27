namespace Enx.NetCord.Testing.Probe.Model;

internal sealed partial class ScenarioBuilder
{
    /// <summary>
    /// A configured guild the run does <b>not</b> require, like <see cref="OptionalChannel"/>: without its key, the steps that send
    /// it are inconclusive and the rest of the scenario runs. A key that is set is part of the whitelist like any <c>Guilds:*</c>.
    /// </summary>
    public Ref OptionalGuild(string alias) => Optional(Guild(alias));
}
