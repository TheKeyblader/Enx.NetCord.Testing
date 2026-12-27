using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-033: the shape of the interaction payload. Expected, as the fake writes it: a partial channel without category, topic or
/// message omits <c>parent_id</c>, <c>topic</c> and <c>last_message_id</c>; a subcommand without options carries <c>"options": []</c>;
/// <c>app_permissions</c> in the DM with the bot is <c>"442368"</c>; a channel option used there names the DM. Three gestures.
/// </summary>
internal sealed class Ur033InteractionPayload : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-033";

    /// <inheritdoc />
    public string Title => "Interaction payload: optional channel fields, empty subcommand, DM permissions";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var app = scenario.Application;
        var operatorUser = scenario.User("Operator");
        var room = scenario.TempTextChannel(g1, "ur033");
        var picker = scenario.TempGuildCommand(
            g1,
            "ur033",
            """[{"type":7,"name":"where","description":"Pick the channel you are in","required":true}]"""
        );
        var parent = scenario.TempGuildCommand(g1, "ur033sub", """[{"type":1,"name":"list","description":"Nothing to fill"}]""");

        scenario.Deviation("the point's /ping and /tag list are temporary commands probe-ur033-… and probe-ur033sub-… list");
        scenario.Deviation("the text channel without category, topic or message is the temporary one of the run");
        scenario.Deviation("1 is one gesture for the point's /ping and its CHANNEL option: the command requires the option");
        scenario.Deviation(
            "3 and 4 are one gesture of one temporary global command probe-ur033dm-… with an optional channel option, run in the DM with the bot"
        );
        scenario.Deviation(
            "the resolved channels are keyed by ID: 1 and 3.run judge the entry of the chosen channel, and record data.resolved (parent_id, topic, last_message_id in 1, recipients in 3.run)"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "3.global creates a global command probe-ur033dm-…, visible everywhere until the cleanup deletes it; after a killed run, `sweep` removes it"
            ),
            "3.global"
        );
        scenario.CostsOf(Cost.Quota("global application-command creates", 1, "200 per day"), "3.global");
        scenario.Costs(
            Cost.Note(
                "a partial rerun (--steps) takes 0,1 (channel fields) or 0,2 (subcommand) or 0,3 (DM: app_permissions and channel option)"
            )
        );

        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);
        scenario.Step("0.connect", "connect: the interactions arrive on the Gateway").Connect(bot);

        var chosen = Dispatch.Named("INTERACTION_CREATE").Where("data.options[0].value", Json.Is(room));
        scenario
            .Step("1", "a channel option naming a channel without category, topic or message")
            .Human(
                $"In {room}, run {picker} and pick {room} itself for 'where'. It may say the interaction failed: that is expected.",
                HumanCompletion.Command(picker).In(room)
            )
            .Observe("channel", "channel")
            .Observe("data.resolved", "data.resolved")
            .ExpectDispatches(bot, window =>
            {
                var omitted = chosen
                    .Where("channel.parent_id", Json.Absent)
                    .Where("channel.topic", Json.Absent)
                    .Where("channel.last_message_id", Json.Absent);

                // The resolved channel is the same partial channel, keyed by its ID, with the permissions of the invoker.
                var resolved = omitted
                    .Where("data.resolved.channels", Json.Entry(room, "type", Json.Is(0)))
                    .Where("data.resolved.channels", Json.Entry(room, "parent_id", Json.Absent))
                    .Where("data.resolved.channels", Json.Entry(room, "topic", Json.Absent))
                    .Where("data.resolved.channels", Json.Entry(room, "last_message_id", Json.Absent))
                    .Where("data.resolved.channels", Json.Entry(room, "permissions", Json.Present));
                window
                    .Scope(room)
                    .InOrder(resolved)
                    .Or("the three fields are written as null", other =>
                        other.InOrder(
                            chosen
                                .Where("channel.parent_id", Json.Null)
                                .Where("channel.topic", Json.Null)
                                .Where("channel.last_message_id", Json.Null)
                        )
                    )
                    .Or("the resolved channel differs (see data.resolved)", other => other.InOrder(omitted))
                    .Or("another form of those fields (see the observed channel)", other => other.InOrder(chosen));
            });

        var list = Dispatch
            .Named("INTERACTION_CREATE")
            .Where("data.options[0].name", Json.Is("list"))
            .Where("data.options[0].type", Json.Is(1));
        scenario
            .Step("2", "a subcommand without options")
            .Human($"In {room}, run {parent} list. It will fail on screen: that is expected.", HumanCompletion.Command(parent).In(room))
            .Observe("data.options", "data.options")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(room)
                    .InOrder(list.Where("data.options[0].options", Json.Present).Where("data.options[0].options[0]", Json.Absent))
                    .Or("options is omitted", other => other.InOrder(list.Where("data.options[0].options", Json.Absent)))
            );

        scenario
            .Step("3.dm", "open the DM with the operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Expect(Expect.Status(200))
            .Capture("id", out var dm)
            // Every step after it is about that DM: without it, the gesture would be waited for until it expires.
            .Precondition();

        scenario
            .Step("3.global", "create a global command with a channel option")
            .Rest(HttpMethod.Post, $"/applications/{app}/commands")
            .Json(
                $$"""{"name": "probe-ur033dm-<run>", "description": "probe: DM command", "type": 1, "options": [{"type": 7, "name": "where", "description": "Pick your DM with the bot", "required": false}]}"""
            )
            .Capture("id", out var global)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/commands/{global}")
            .Expect(Expect.Status(201))
            .Precondition();

        var inDm = Dispatch.Named("INTERACTION_CREATE").Where("data.options[0].value", Json.Is(dm));
        scenario
            .Step("3.run", "the global command in the DM with the bot: app_permissions and the channel chosen")
            .Human(
                $"Open your DM with the bot and run /probe-ur033dm there. Note which channels the list of 'where' offers, pick the DM itself and send (if it offers none, send without it). It will fail on screen: that is expected.",
                HumanCompletion.Command(global).In(dm)
            )
            .Observe("app_permissions", "app_permissions")
            .Observe("channel", "channel")
            .Observe("data.resolved", "data.resolved")
            .ExpectDispatches(bot, window =>
            {
                // The DM is resolved without recipients nor permissions.
                var resolved = inDm.Where("data.resolved.channels", Json.Entry(dm, "type", Json.Is(1)))
                    .Where("data.resolved.channels", Json.Entry(dm, "recipients", Json.Absent))
                    .Where("data.resolved.channels", Json.Entry(dm, "permissions", Json.Absent));
                window
                    .Scope(dm)
                    .InOrder(resolved.Where("app_permissions", Json.Is("442368")))
                    .Or("the resolved DM differs (see data.resolved)", other =>
                        other.InOrder(inDm.Where("app_permissions", Json.Is("442368")))
                    )
                    .Or("app_permissions is another value", other => other.InOrder(resolved))
                    .Or("app_permissions and the resolved DM differ", other => other.InOrder(inDm))
                    .Or("the DM was not chosen", other =>
                        other.InOrder(Dispatch.Named("INTERACTION_CREATE").Where("app_permissions", Json.Is("442368")))
                    )
                    .Or("the DM was not chosen and app_permissions is another value", other =>
                        other.InOrder(Dispatch.Named("INTERACTION_CREATE"))
                    );
            });

        scenario
            .Step("4.list", "the channels the client offers in the DM")
            .NotAutomated("what the client offers in the channel picker is not sent to the bot: note it by hand during 3.run");
    }
}
