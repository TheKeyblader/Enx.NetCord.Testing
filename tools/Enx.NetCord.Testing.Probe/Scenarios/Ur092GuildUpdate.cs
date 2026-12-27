using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-092: does the raw <c>GUILD_UPDATE</c> carry <c>guild_id</c>? The fake adds it, equal to <c>id</c>, because NetCord reads it and
/// drops the event without it. The run changes the description of <c>$G1</c> and puts back what it read: the text, or nothing.
/// </summary>
internal sealed class Ur092GuildUpdate : IProbeScenario
{
    private const string Description = "probe ur092";

    /// <inheritdoc />
    public string Id => "UR-092";

    /// <inheritdoc />
    public string Title => "GUILD_UPDATE: is guild_id in the raw payload";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

        scenario.Costs(
            Cost.Destructive(
                "sets the description of $G1 to \"probe ur092\", then puts back what 0.a read (no description, or its text); a partial rerun (--steps) must include 0, or step 1 sends nothing"
            )
        );
        scenario.Deviation(
            "0.a reads $G1 before the run changes it: its description is restored from there. Without a description, the capture fails and 0.a is inconclusive, as expected: the cleanup of step 1 alone empties it again"
        );
        scenario.Deviation(
            "1: the request is sent to the guild ID that 0.a read, so that it is not sent when 0.a was not selected or failed; the value is \"probe ur092\" rather than the point's \"x\""
        );

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);

        // The cleanups run in reverse order: step 1 empties the description, then this one gives the text back.
        scenario
            .Step("0.a", "read the guild, to put its description back")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Capture("id", out var guildAsRead)
            .Capture("description", out var originalDescription)
            .Cleanup(HttpMethod.Patch, $"/guilds/{guildAsRead}", $$"""{"description": {{originalDescription}} }""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(g1)))
            .Observe("description before the run", "description");

        scenario
            .Step("1", "change the description of the guild and read the raw GUILD_UPDATE")
            .Rest(HttpMethod.Patch, $"/guilds/{guildAsRead}")
            .Json($$"""{"description": "probe ur092"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guildAsRead}", $$"""{"description": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("description", Json.Is(Description))
                    .Or("description ignored by the guild", Expect.Status(200).WithBody("description", Json.Null))
            )
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .InOrder(GuildUpdate(g1).Where("guild_id", Json.Is(g1)).Observing("guild_id", "description"))
                    .Or("GUILD_UPDATE without guild_id", other => other.InOrder(GuildUpdate(g1).Where("guild_id", Json.Absent)))
                    .Or("guild_id differs from id", other =>
                        other.InOrder(GuildUpdate(g1).Where("guild_id", Json.Present).Observing("guild_id"))
                    )
                    .Or("no GUILD_UPDATE", other => other.Never("GUILD_UPDATE"))
            );

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static DispatchMatcher GuildUpdate(Ref guild) => Dispatch.Named("GUILD_UPDATE").Where("id", Json.Is(guild));
}
