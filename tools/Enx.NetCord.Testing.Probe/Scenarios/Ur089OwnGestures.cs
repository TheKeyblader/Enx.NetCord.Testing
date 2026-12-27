using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-089: does the bot receive the dispatches of its own reactions and typing? The fake dispatches them like any other fact. The
/// reactions are read here; the typing is read by step 4.0 of UR-017, which is not replayed. A first step shows that the handle
/// receives a fact of the bot in this channel, so that a silence afterwards is about reactions.
/// </summary>
internal sealed class Ur089OwnGestures : IProbeScenario
{
    private const string Emoji = "👍";
    private const string Content = "probe ur089 M";

    /// <inheritdoc />
    public string Id => "UR-089";

    /// <inheritdoc />
    public string Title => "Own gestures: does the bot receive its reactions";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var channel = scenario.TempTextChannel(scenario.Guild("G1"), "ur089", replaces: "CH1");
        var bot = scenario.Gateway(
            "bot",
            GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessageReactions | GatewayIntents.GuildMessageTyping
        );
        var encoded = Uri.EscapeDataString(Emoji);

        scenario.Deviation(
            "0.a: $M is sent after the connection (GUILD_MESSAGES added): its MESSAGE_CREATE is the control; unless 0.a is a match, a missing reaction dispatch in 2 or 3 proves nothing"
        );
        scenario.Deviation(
            "1: the typing is not replayed, UR-017 step 4.0 does it (run UR-017 --steps 0,4); it does not check member, which the analysis reads in the TYPING_START frame of that step"
        );
        scenario.Deviation(
            "1: UR-017 step 4.0 judges a silence after 2 s, not the 10 s of the point: before concluding that TYPING_START is absent, read the frames that follow in the JSONL"
        );
        scenario.Deviation("2 and 3: a silence is judged after 10 s, the time the point gives");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES, reactions and typing)").Connect(bot);

        scenario
            .Step("0.a", "send $M: control, the bot receives its own message")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe ur089 M"}""")
            .Capture("id", out var message)
            .Expect(Expect.Status(200).WithBody("id", Json.Present))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(Dispatch.Named("MESSAGE_CREATE").Where("author.id", Json.Is(scenario.Bot)).Where("content", Json.Is(Content)))
            );

        scenario
            .Step("1", "trigger typing in $CH1")
            .NotAutomated("already a step of UR-017 (4.0): run UR-017 --steps 0,4 and read TYPING_START and its member there");

        scenario
            .Step("2", "add the bot's own reaction to $M")
            .Rest(HttpMethod.Put, ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", encoded, "/@me"))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .Window(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15))
                    .InOrder(
                        Added(scenario, message)
                            .Where("member.user.id", Json.Is(scenario.Bot))
                            .Where("burst_colors", Json.Absent)
                            .Observing("message_author_id", "burst", "type")
                    )
                    .Or(ScenarioLabels.FormerFake("burst_colors is sent", "PAR-GW-09"), other =>
                        other.InOrder(
                            Added(scenario, message).Where("member.user.id", Json.Is(scenario.Bot)).Where("burst_colors", Json.Present)
                        )
                    )
                    .Or("received without member", other => other.InOrder(Added(scenario, message).Where("member", Json.Absent)))
                    .Or("no MESSAGE_REACTION_ADD for the bot's own reaction", other => other.Never("MESSAGE_REACTION_ADD"))
            );

        scenario
            .Step("3", "remove the bot's own reaction")
            .Rest(HttpMethod.Delete, ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", encoded, "/@me"))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .Window(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15))
                    .InOrder(Reaction("MESSAGE_REACTION_REMOVE", scenario, message))
                    .Or("no MESSAGE_REACTION_REMOVE for the bot's own reaction", other => other.Never("MESSAGE_REACTION_REMOVE"))
            );

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static DispatchMatcher Added(ScenarioBuilder scenario, Ref message) => Reaction("MESSAGE_REACTION_ADD", scenario, message);

    private static DispatchMatcher Reaction(string name, ScenarioBuilder scenario, Ref message) =>
        Dispatch
            .Named(name)
            .Where("message_id", Json.Is(message))
            .Where("user_id", Json.Is(scenario.Bot))
            .Where("emoji.name", Json.Is(Emoji));
}
