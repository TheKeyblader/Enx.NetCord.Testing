using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-009, lot B: the positions and the listing of the channels of a guild (ADR 0013, § 4). The expectation of a step is the
/// hypothesis of the point, which the fake follows: no neighbour is renumbered, a move keeps the position, a batch of
/// <c>PATCH /guilds/{guild_id}/channels</c> is validated whole and applied in one commit with a <c>CHANNEL_UPDATE</c> per channel that
/// really changed, and only one channel may change its parent (40009). The procedure assumes a new guild, which <c>$G1</c> is not: the
/// positions the run reads depend on the channels $G1 already has, so the default positions are observed (1, 2, 4), not compared.
/// </summary>
internal sealed class Ur009Positions : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-009";

    /// <inheritdoc />
    public string Title => "Lot B: positions and listing of the channels";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var unknown = scenario.Unknown;
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

        scenario.Costs(
            Cost.Destructive(
                "creates, then deletes, five channels of $G1: two text channels, a voice channel and two categories; the batches of steps 5 and 6 move them between the categories; if Discord renumbers the neighbours of a moved channel (the alternative of 3.a), the positions of the channels $G1 already had stay changed, and the tool cannot put them back"
            ),
            Cost.Quota("channels-create", 5, "no documented limit: Discord may rate-limit the creation of channels in a guild")
        );
        scenario.Deviation(
            "the procedure's guild is new; $G1 is not, so the default positions of 1 (0, 0, 0, 1 in a new guild) are observed in each response and in the listing of 2, not compared: the analysis checks that the second text channel is one after the first and that the voice and category channels count apart"
        );
        scenario.Deviation(
            "1: the channels are created by the run, in this order: a text channel ($T1), a voice channel ($V), the category ($CAT), a second text channel ($T2); a second category ($CAT2) is created for 6.b, which needs a parent that is not $CAT"
        );
        scenario.Deviation(
            "2 and 3: the listing is the whole guild: its order is read by the analysis from the observation; 3.b reads $T1 and the dispatches of the window of 3.a stay on the channels of the run (a neighbour of $G1 that would be renumbered is not looked at)"
        );
        scenario.Deviation("5.d is added: it reads $T1 after the refused batch of 5.b, which must have changed nothing");
        scenario.Deviation(
            "6.b: the point expects 400 40009 (the channel cited twice counts once, with two parents), but the fake counts the channels, not the entries (a channel cited twice with two parents is one change), and applies the last parent: its answer is 204 and the 40009 of the point is the named alternative"
        );
        scenario.Deviation(
            "a partial rerun (--steps) must include 0 (the connection and the four channels): --steps 0,3 and not --steps 3"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);

        // Step 1: the default positions.
        scenario
            .Step("1.a", "create a text channel without a position")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur009-text1-<run>", "type": 0}""")
            .Capture("id", out var t1)
            .Cleanup(HttpMethod.Delete, $"/channels/{t1}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(0)).WithBody("position", Json.Present))
            .Observe("position of the first text channel", "position");

        scenario
            .Step("1.b", "create a voice channel without a position")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur009-voice-<run>", "type": 2}""")
            .Capture("id", out var voice)
            .Cleanup(HttpMethod.Delete, $"/channels/{voice}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)).WithBody("position", Json.Present))
            .Observe("position of the voice channel", "position");

        scenario
            .Step("1.c", "create a category without a position")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur009-category-<run>", "type": 4}""")
            .Capture("id", out var category)
            .Cleanup(HttpMethod.Delete, $"/channels/{category}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)).WithBody("position", Json.Present))
            .Observe("position of the category", "position");

        scenario
            .Step("1.d", "create a second text channel without a position")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur009-text2-<run>", "type": 0}""")
            .Capture("id", out var t2)
            .Cleanup(HttpMethod.Delete, $"/channels/{t2}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(0)).WithBody("position", Json.Present))
            .Observe("position of the second text channel", "position");

        scenario
            .Step("1.e", "create a second category, the parent of 6.b")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur009-category2-<run>", "type": 4}""")
            .Capture("id", out var category2)
            .Cleanup(HttpMethod.Delete, $"/channels/{category2}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)))
            .Observe("position of the second category", "position");

        // Step 2: the order of the listing.
        scenario
            .Step("2", "list the channels of the guild")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/channels")
            .Expect(Expect.Status(200).WithBody("[0].id", Json.Present))
            .Observe("listing of the channels", "$");

        // Step 3: a move to position 0, and what it renumbers.
        scenario
            .Step("3.a", "PATCH the second text channel to position 0")
            .Rest(HttpMethod.Patch, $"/channels/{t2}")
            .Json($$"""{"position": 0}""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(t2)).WithBody("position", Json.Is(0)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(t1, t2, voice, category, category2)
                    .InOrder(Updated(t2).Where("position", Json.Is(0)))
                    .Never(Updated(t1), Updated(voice), Updated(category), Updated(category2))
                    .Or("the first text channel is renumbered", other =>
                        other.InOrder(Updated(t2).Where("position", Json.Is(0)), Updated(t1))
                    )
            );

        scenario
            .Step("3.b", "read the first text channel: unchanged")
            .Rest(HttpMethod.Get, $"/channels/{t1}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(t1)))
            .Observe("position of the first text channel after 3.a", "position");

        // Step 4: a move under a category keeps the position.
        scenario
            .Step("4", "PATCH the first text channel with the category as its parent")
            .Rest(HttpMethod.Patch, $"/channels/{t1}")
            .Json($$"""{"parent_id": {{category}} }""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(t1)).WithBody("parent_id", Json.Is(category)))
            .Observe("position of the first text channel after the move", "position");

        // Step 5: how many channels change their parent in one batch.
        scenario
            .Step("5.a", "batch of two entries, only the second changes its parent")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/channels")
            .Json($$"""[{"id": {{t1}}, "parent_id": {{category}} }, {"id": {{t2}}, "parent_id": {{category}} }]""")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(t1, t2, voice, category, category2)
                    .InOrder(Updated(t2).Where("parent_id", Json.Is(category)))
                    .Never(Updated(t1), Updated(voice))
            );

        scenario
            .Step("5.b", "batch of two entries that both change their parent")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/channels")
            .Json($$"""[{"id": {{voice}}, "parent_id": {{category}} }, {"id": {{t1}}, "parent_id": null}]""")
            .Expect(Expect.Status(400).Code(40009).Or("accepted", Expect.Status(204)))
            .Observe("error message", "message");

        scenario
            .Step("5.c", "batch with a channel that does not exist")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/channels")
            .Json($$"""[{"id": {{unknown}}, "position": 0}]""")
            .Expect(Expect.Status(404).Code(10003).Or("a form error", Expect.Status(400).Code(50035)))
            .Observe("error message", "message");

        scenario
            .Step("5.d", "read the first text channel: the refused batch of 5.b changed nothing")
            .Rest(HttpMethod.Get, $"/channels/{t1}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(t1)).WithBody("parent_id", Json.Is(category)));

        // Step 6: the cases added by M1-REST-06.
        scenario
            .Step("6.a", "batch entry without an id")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/channels")
            .Json($$"""[{"position": 1}]""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("0.id", "BASE_TYPE_REQUIRED")
                    .Or("the entry is another kind of error", Expect.Status(400).Code(50035).FieldErrorPresent("0.id"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.b", "the same channel twice, with two parents that are not its own")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/channels")
            .Json($$"""[{"id": {{t1}}, "parent_id": {{category2}} }, {"id": {{t1}}, "parent_id": null}]""")
            .Expect(Expect.Status(204).Or("two parents count as two changes (the text of the point)", Expect.Status(400).Code(40009)))
            .ExpectDispatches(bot, window =>
                window.Scope(t1, t2, voice, category, category2).InOrder(Updated(t1)).Never(Updated(t2), Updated(voice))
            );

        scenario
            .Step("6.c", "empty batch")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/channels")
            .Json($$"""[]""")
            .Expect(Expect.Status(204).Or("an empty batch is refused", Expect.Status(400).Code(50035)))
            .ExpectDispatches(bot, window => window.Scope(t1, t2, voice, category, category2).Never("CHANNEL_UPDATE"));

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static DispatchMatcher Updated(Ref channel) =>
        Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(channel)).Observing("position", "parent_id");
}
