using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-049: the same command name registered globally and in a guild. Expected: the client offers both entries, <c>data.id</c> is the
/// ID of the entry the user chose and <c>data.guild_id</c> is there for the guild command only. Two gestures.
/// </summary>
internal sealed class Ur049CommandScope : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-049";

    /// <inheritdoc />
    public string Title => "Same command name, global and guild: data.id of the chosen entry";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var room = scenario.TempTextChannel(g1, "ur049");
        var local = scenario.TempGuildCommand(g1, "ur049");

        scenario.Deviation("the point's /ping is a temporary command probe-ur049-…, registered globally (0.global) and in $G1");
        scenario.CostsOf(
            Cost.Destructive(
                "0.global creates a global command probe-ur049-…, visible everywhere until the cleanup deletes it; after a killed run, `sweep` removes it"
            ),
            "0.global"
        );
        scenario.CostsOf(Cost.Quota("global application-command creates", 1, "200 per day"), "0.global");
        scenario.Costs(Cost.Note("a partial rerun (--steps) takes 0,1 (global entry) or 0,2 (guild entry)"));

        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

        scenario
            .Step("0.global", "create the global command of the same name, next to the guild one")
            .Rest(HttpMethod.Post, $"/applications/{app}/commands")
            .Json($$"""{"name": "probe-ur049-<run>", "description": "probe: the GLOBAL entry", "type": 1}""")
            .Capture("id", out var global)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/commands/{global}")
            .Expect(Expect.Status(201))
            .Precondition();

        scenario.Step("0.connect", "connect: the interactions arrive on the Gateway").Connect(bot);

        Choose(
            scenario,
            "1",
            "the operator chooses the global entry",
            $"In {room}, type /probe-ur049 : two entries have the same name. Send the one described 'probe: the GLOBAL entry'. If only one entry shows, send that one. It will fail on screen: that is expected.",
            bot,
            room,
            window =>
                window
                    .InOrder(Invocation(global).Where("data.guild_id", Json.Absent))
                    .Or("data.id is the guild command", other => other.InOrder(Invocation(local)))
                    .Or("the global command with data.guild_id", other => other.InOrder(Invocation(global)))
        );

        Choose(
            scenario,
            "2",
            "the operator chooses the guild entry",
            $"In {room}, type /probe-ur049 again and send the other one, described 'Temporary command of the probe'. If only one entry shows, send that one. It will fail on screen: that is expected.",
            bot,
            room,
            window =>
                window
                    .InOrder(Invocation(local).Where("data.guild_id", Json.Is(g1)))
                    .Or("data.id is the global command", other => other.InOrder(Invocation(global)))
                    .Or("the guild command without data.guild_id", other => other.InOrder(Invocation(local)))
        );
    }

    private static DispatchMatcher Invocation(Ref command) => Dispatch.Named("INTERACTION_CREATE").Where("data.id", Json.Is(command));

    // The gesture ends on any command of the operator in the channel: ending on an expected ID would turn a wrong ID into a timeout.
    private static void Choose(
        ScenarioBuilder scenario,
        string number,
        string title,
        ProbeText instruction,
        GatewayHandle bot,
        Ref room,
        Action<DispatchWindowBuilder> expected
    ) =>
        scenario
            .Step(number, title)
            .Human(instruction, HumanCompletion.Event(Dispatch.Named("INTERACTION_CREATE").Where("type", Json.Is(2))).In(room))
            .Observe("data.id", "data.id")
            .Observe("data.guild_id", "data.guild_id")
            .Observe("guild_id", "guild_id")
            .ExpectDispatches(bot, window => expected(window.Scope(room)));
}
