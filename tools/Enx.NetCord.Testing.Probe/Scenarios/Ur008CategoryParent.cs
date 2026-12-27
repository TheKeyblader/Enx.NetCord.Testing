using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-008, lot A: the parent of a channel and the deletion of a category. The expectation of a step is the hypothesis of the point
/// (ADR 0013), which the fake follows: the error codes of <c>parent_id</c>, then the dispatches of the deletion of a category (a
/// <c>CHANNEL_UPDATE</c> per child, then the <c>CHANNEL_DELETE</c>) and of a channel that holds messages (no <c>MESSAGE_DELETE</c>).
/// Step 2.c expects what was observed (2026-12-06), which the fake answers since PAR-REST-02A.
/// </summary>
internal sealed class Ur008CategoryParent : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-008";

    /// <inheritdoc />
    public string Title => "Lot A: parent of a channel and deletion of a category";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1; the "other text channel" of 1.b is another one.
        var channel = scenario.TempTextChannel(g1, "ur008", replaces: "CH1");
        var other = scenario.TempTextChannel(g1, "ur008-other");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        const string createLimit = "no documented limit: Discord may rate-limit the creation of channels in a guild";

        // The two temporary channels of the preparation; each step counts what it creates.
        scenario.Costs(Cost.Quota("channels-create", 2, createLimit));
        scenario.CostsOf(Cost.Quota("channels-create", 1, createLimit), "2.a", "2.b", "3.a", "4.a", "5.a");
        scenario.CostsOf(Cost.Quota("channels-create", 51, createLimit), "3.b");
        scenario.CostsOf(Cost.Quota("channels-create", 3, createLimit), "4.b");
        scenario.CostsOf(
            Cost.Destructive(
                "creates, then deletes, about 60 channels of $G1: two categories, the 50 children of a third and a 51st attempt, a fourth category and its three children, one channel with messages"
            ),
            "2.a",
            "2.b",
            "3.a",
            "3.b",
            "4.a",
            "4.b",
            "5.a"
        );
        scenario.Deviation(
            "0.connect: the bot connects with GUILDS and GUILD_MESSAGES, not GUILDS alone: step 5 must be able to see a MESSAGE_DELETE for its absence to mean something"
        );
        scenario.Deviation("2: the category that gets a parent and the one that would be its parent are two categories created by the run");
        scenario.Deviation(
            "3: the 50 channels and the 51st are text channels of one category created by the run, sent as one series (3.b); the 51st attempt is the last iteration"
        );
        scenario.Deviation(
            "4: the category of three channels is created by the run; the position of each child is observed when it is created (4.b) and in its CHANNEL_UPDATE (4.c)"
        );
        scenario.Deviation("5: the channel that holds messages is created by the run (5.a) and receives two messages of the bot (5.b)");

        scenario.Deviation(
            "4.c reads the dispatches of the three children and of the category only (the window is scoped to their IDs), whatever the order of the three CHANNEL_UPDATE"
        );
        scenario.Deviation(
            "a partial rerun (--steps) must include 0, which connects the bot: --steps 0,4 and not --steps 4, or the windows of dispatches are inconclusive"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);

        // Step 1: a parent that does not exist, then one that is not a category.
        scenario
            .Step("1.a", "PATCH the channel with a parent that does not exist")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"parent_id": {{scenario.Unknown}} }""")
            .Expect(Expect.Status(400).Code(50035).FieldError("parent_id", "CHANNEL_PARENT_INVALID"))
            .Observe("parent error message", "errors.parent_id._errors[0].message");

        scenario
            .Step("1.b", "PATCH the channel with the ID of another text channel as its parent")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"parent_id": {{other}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("parent_id", "CHANNEL_PARENT_INVALID_TYPE")
                    .Or(
                        "the same code as for a parent that does not exist",
                        Expect.Status(400).Code(50035).FieldError("parent_id", "CHANNEL_PARENT_INVALID")
                    )
            )
            .Observe("parent error message", "errors.parent_id._errors[0].message");

        // Step 2: a category cannot have a parent.
        scenario
            .Step("2.a", "create the category that will get a parent")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur008-category-a-<run>", "type": 4}""")
            .Capture("id", out var categoryA)
            .Cleanup(HttpMethod.Delete, $"/channels/{categoryA}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        scenario
            .Step("2.b", "create the category that would be its parent")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur008-category-b-<run>", "type": 4}""")
            .Capture("id", out var categoryB)
            .Cleanup(HttpMethod.Delete, $"/channels/{categoryB}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        scenario
            .Step("2.c", "PATCH a category with another category as its parent")
            .Rest(HttpMethod.Patch, $"/channels/{categoryA}")
            .Json($$"""{"parent_id": {{categoryB}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("parent_id", "CHANNEL_PARENT_INVALID_PARENT")
                    .Or(
                        FormerFake("CHANNEL_PARENT_INVALID", "PAR-REST-02A"),
                        Expect.Status(400).Code(50035).FieldError("parent_id", "CHANNEL_PARENT_INVALID")
                    )
                    .Or("a category with a parent is accepted", Expect.Status(200))
            )
            .Observe("parent error message", "errors.parent_id._errors[0].message");

        // Step 3: the limit of 50 channels in a category.
        scenario
            .Step("3.a", "create the category that gets 50 channels")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur008-category-c-<run>", "type": 4}""")
            .Capture("id", out var categoryC)
            .Cleanup(HttpMethod.Delete, $"/channels/{categoryC}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        scenario
            .Step("3.b", "create 50 channels in the category, then a 51st")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur008-child-<run>", "type": 0, "parent_id": {{categoryC}} }""")
            .Times(51)
            .CaptureEach("id", out var crowd)
            .CleanupEach(HttpMethod.Delete, item => ProbeRoute.From("/channels/", item))
            .Expect(Expect.Status(201).WithBody("parent_id", Json.Is(categoryC)))
            .ExpectLast(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("parent_id", "CHANNEL_PARENT_MAX_CHANNELS")
                    .Or("50035 with another code", Expect.Status(400).Code(50035))
                    .Or("created: the category takes more than 50", Expect.Status(201))
            );

        // Step 4: deleting a category of three channels.
        scenario
            .Step("4.a", "create the category of three channels")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur008-category-d-<run>", "type": 4}""")
            .Capture("id", out var categoryD)
            .Cleanup(HttpMethod.Delete, $"/channels/{categoryD}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        scenario
            .Step("4.b", "create three channels in the category")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur008-kid-<run>", "type": 0, "parent_id": {{categoryD}} }""")
            .Times(3)
            .CaptureEach("id", out var kids)
            .CleanupEach(HttpMethod.Delete, item => ProbeRoute.From("/channels/", item))
            .Expect(Expect.Status(201).WithBody("parent_id", Json.Is(categoryD)))
            .Observe("position", "position");

        scenario
            .Step("4.c", "delete the category: the dispatches and the positions")
            .Rest(HttpMethod.Delete, $"/channels/{categoryD}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(categoryD)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(kids.Items[0], kids.Items[1], kids.Items[2], categoryD)
                    .InOrder(Detached(), Detached(), Detached(), Deleted(categoryD))
                    .Or("CHANNEL_DELETE comes first", other2 => other2.InOrder(Deleted(categoryD), Detached(), Detached(), Detached()))
                    .Or("no CHANNEL_UPDATE for the children", other2 => other2.InOrder(Deleted(categoryD)).Never("CHANNEL_UPDATE"))
                    .Or("parent_id absent in the CHANNEL_UPDATE", other2 =>
                        other2.InOrder(
                            Dispatch.Named("CHANNEL_UPDATE").Where("parent_id", Json.Absent),
                            Dispatch.Named("CHANNEL_UPDATE").Where("parent_id", Json.Absent),
                            Dispatch.Named("CHANNEL_UPDATE").Where("parent_id", Json.Absent),
                            Deleted(categoryD)
                        )
                    )
            );

        // Step 5: deleting a channel that holds messages.
        scenario
            .Step("5.a", "create a channel that will hold messages")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur008-messages-<run>", "type": 0}""")
            .Capture("id", out var withMessages)
            .Cleanup(HttpMethod.Delete, $"/channels/{withMessages}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(0)));

        scenario
            .Step("5.b", "send two messages in it")
            .Rest(HttpMethod.Post, $"/channels/{withMessages}/messages")
            .Json($$"""{"content": "probe message"}""")
            .Times(2)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("5.c", "delete the channel: CHANNEL_DELETE alone")
            .Rest(HttpMethod.Delete, $"/channels/{withMessages}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(withMessages)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(Deleted(withMessages))
                    .Never("MESSAGE_DELETE", "MESSAGE_DELETE_BULK")
                    .Or("a MESSAGE_DELETE_BULK for the messages", other2 =>
                        other2.InOrder(Dispatch.Named("MESSAGE_DELETE_BULK"), Deleted(withMessages))
                    )
                    .Or("a MESSAGE_DELETE per message", other2 =>
                        other2.InOrder(Dispatch.Named("MESSAGE_DELETE"), Dispatch.Named("MESSAGE_DELETE"), Deleted(withMessages))
                    )
            );

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static DispatchMatcher Detached() => Dispatch.Named("CHANNEL_UPDATE").Where("parent_id", Json.Null).Observing("position", "id");

    private static DispatchMatcher Deleted(Ref channel) => Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(channel));
}
