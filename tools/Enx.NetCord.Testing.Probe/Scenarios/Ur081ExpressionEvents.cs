using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-081: <c>GUILD_EMOJIS_UPDATE</c>, <c>GUILD_STICKERS_UPDATE</c> and the emojis and stickers inside the guild object. The run
/// creates a role and an emoji restricted to it; a human uploads and deletes a sticker, which the tool cannot create. The fake
/// writes the guild object and publishes both events (M3-03E): the expectations, none of them observed, are what it does.
/// </summary>
internal sealed class Ur081ExpressionEvents : IProbeScenario
{
    private const string Emojis = "GUILD_EMOJIS_UPDATE";
    private const string Stickers = "GUILD_STICKERS_UPDATE";

    /// <inheritdoc />
    public string Id => "UR-081";

    /// <inheritdoc />
    public string Title => "Gateway events of emojis and stickers";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        scenario.User("Operator");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildEmojisAndStickers);
        var again = scenario.Gateway("again", GatewayIntents.Guilds | GatewayIntents.GuildEmojisAndStickers);

        scenario.CostsOf(Cost.Quota("role creates", 1, "250 roles per guild"), "1");
        scenario.CostsOf(
            Cost.Quota("guild emoji creates", 1, "50 still slots per guild without boost, and a quota of its own per guild"),
            "2"
        );
        scenario.Costs(
            Cost.Note(
                "the bot needs Create Expressions, Manage Expressions and Manage Roles in $G1; the run deletes the role and the emoji it created. The sticker of step 7 is uploaded and deleted by hand (one free slot needed): if 7.d is skipped, delete it yourself. A partial rerun (--steps) must include 0, which connects the bot"
            )
        );
        scenario.Deviation(
            "the procedure replays UR-078 and UR-080: the events are read on one creation, one change and one deletion; the windows cannot count them, so a second event of the same change shows in the journal only"
        );
        scenario.Deviation("7: a human uploads the sticker in the client, the tool cannot create one (see UR-080)");
        scenario.Deviation("7.e is added: only an unknown sticker takes its deletion off the list of what to undo by hand");
        var uploaded = scenario.UndoByHand("delete the sticker probe-ur081 from $G1 (Server Settings > Stickers)");
        scenario.Deviation("4: it says something of the emoji only if 2 matched: without the emoji, no event is expected anyway");
        scenario.Deviation(
            "2, 3 and 7.a check element [0] of the list only, and $G1 may hold other emojis or stickers: find the one of the run (probe_ur081_…, probe-ur081) in the observations \"emojis\" and \"stickers of the event\", or in the frame of the journal when an alternative matched; 7.b reads element [0] too"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_EXPRESSIONS)").Connect(bot);

        scenario
            .Step("1", "create a role")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/roles")
            .Json($$"""{"name": "probe-ur081-<run>"}""")
            .Capture("id", out var role)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/roles/{role}")
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("2", "create an emoji restricted to that role")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(RestrictedEmoji(role))
            .Capture("id", out var emoji)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{emoji}")
            .Expect(Expect.Status(201).WithBody("roles[0]", Json.Is(role)))
            .ExpectDispatches(bot, w => EmojiList(w, g1));

        scenario
            .Step("3", "rename the emoji")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/emojis/{emoji}")
            .Json($$"""{"name": "probe_ur081p_<run>"}""")
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, w => EmojiList(w, g1));

        scenario
            .Step("4", "delete the role the emoji names")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/roles/{role}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w =>
                w.Scope(g1)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    // The role event is the control: without it, the silence on the emojis says nothing.
                    .InOrder(Event("GUILD_ROLE_DELETE", g1))
                    .Never(Event(Emojis, g1))
                    .Or("GUILD_EMOJIS_UPDATE follows", other => other.InOrder(Event(Emojis, g1).Observing("emojis")))
            );

        scenario
            .Step("5", "get the emoji: the role is gone")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/emojis/{emoji}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles[0]", Json.Absent)
                    .Or("the role stays listed", Expect.Status(200).WithBody("roles[0]", Json.Is(role)))
            );

        Nested(scenario, "6.a", "read the guild: its emojis", $"/guilds/{g1}");
        Nested(scenario, "6.b", "read the preview of the guild: its emojis", $"/guilds/{g1}/preview");

        scenario
            .Step("6.c", "connect a second time and read the emojis of GUILD_CREATE")
            .Connect(again)
            .ExpectDispatches(again, w =>
                w.Scope(g1)
                    .InOrder(
                        Dispatch
                            .Named("GUILD_CREATE")
                            .Where("id", Json.Is(g1))
                            .Where("emojis[0].id", Json.Present)
                            .Where("emojis[0].user", Json.Absent)
                            .Observing("emojis", "stickers")
                    )
                    .Or("emojis with their user", other =>
                        other.InOrder(Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(g1)).Where("emojis[0].user", Json.Present))
                    )
            );

        scenario.Step("6.d", "close the second connection").Disconnect(again);

        scenario
            .Step("7.a", "a human uploads a sticker")
            .Human(
                $"in the server settings of the test guild ($G1), upload a sticker named probe-ur081 (any small PNG), with no description",
                HumanCompletion.Event(Event(Stickers, g1)).On(bot)
            )
            .Leaves(uploaded)
            .Capture("stickers[0].id", out var sticker)
            .Observe("stickers of the event", "stickers")
            .ExpectDispatches(bot, w =>
                w.Scope(g1)
                    .InOrder(Event(Stickers, g1).Where("stickers[0].id", Json.Present).Where("stickers[0].user", Json.Absent))
                    .Or("stickers with their user", other => other.InOrder(Event(Stickers, g1).Where("stickers[0].user", Json.Present)))
            );

        scenario
            .Step("7.b", "get a sticker of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/stickers/{sticker}")
            .Expect(Expect.Status(200).WithBody("guild_id", Json.Is(g1)).WithBody("user.id", Json.Present))
            .Observe("sticker", "$");

        scenario
            .Step("7.c", "read the guild: its stickers")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("stickers[0].id", Json.Present)
                    .WithBody("stickers[0].user", Json.Absent)
                    .Or("stickers with their user", Expect.Status(200).WithBody("stickers[0].user", Json.Present))
            )
            .Observe("stickers", "stickers");

        scenario
            .Step("7.d", "a human deletes the sticker")
            .Human(
                $"delete the sticker probe-ur081 you uploaded in the server settings of the test guild (if you uploaded none at step 7.a, type skip + Enter)",
                HumanCompletion.Event(Event(Stickers, g1)).On(bot)
            )
            .Observe("stickers of the event", "stickers");

        scenario
            .Step("7.e", "get the sticker again: it is deleted")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/stickers/{sticker}")
            .Expect(Expect.Status(404).Code(10060).Or("the sticker is still there", Expect.Status(200)))
            .Undoes(uploaded);

        scenario
            .Step("8", "delete the emoji")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/emojis/{emoji}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w =>
                w.Scope(g1)
                    .InOrder(Event(Emojis, g1).Observing("emojis"))
                    .Or(ScenarioLabels.FormerFake("no event", "M3-03E"), other => other.Never(Event(Emojis, g1)))
            );

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    // The image is a string, which a hole of ProbeJson does not take: the body is put together by hand.
    private static ProbeJson RestrictedEmoji(Ref role)
    {
        var body = new ProbeJson(0, 1);
        body.AppendLiteral($$"""{"name":"probe_ur081_<run>","image":"{{EmojiImages.Png}}","roles":[""");
        body.AppendFormatted(role);
        body.AppendLiteral("]}");
        return body;
    }

    private static DispatchMatcher Event(string name, Ref guild) => Dispatch.Named(name).Where("guild_id", Json.Is(guild));

    // The full list of the guild, whose emojis carry no user.
    private static void EmojiList(DispatchWindowBuilder window, Ref guild) =>
        window
            .Scope(guild)
            .InOrder(Event(Emojis, guild).Where("emojis[0].id", Json.Present).Where("emojis[0].user", Json.Absent).Observing("emojis"))
            .Or("emojis with their user", other => other.InOrder(Event(Emojis, guild).Where("emojis[0].user", Json.Present)))
            .Or(ScenarioLabels.FormerFake("no event", "M3-03E"), other => other.Never(Event(Emojis, guild)));

    private static void Nested(ScenarioBuilder scenario, string number, string title, ProbeRoute route) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Get, route)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("emojis[0].id", Json.Present)
                    .WithBody("emojis[0].user", Json.Absent)
                    .Or("emojis with their user", Expect.Status(200).WithBody("emojis[0].user", Json.Present))
            )
            .Observe("emojis", "emojis");
}
