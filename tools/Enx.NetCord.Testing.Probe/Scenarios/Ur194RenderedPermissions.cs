using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-194: the permission values Discord renders (ADR 0019 § 1; hypotheses H8, H11 and H14 of <c>rest-validation.md</c>). The
/// permissions of a member in timeout are read in the <c>resolved.members</c> of a command another account uses on it: a member in
/// timeout may not be able to trigger an interaction of its own.
/// </summary>
internal sealed class Ur194RenderedPermissions : IProbeScenario
{
    private const string ViewAndHistory = "66560";

    // DefaultEveryonePermissions of the fake with USE_EXTERNAL_APPS (ADR 0019 § 3), and the value before it.
    private const ulong EveryoneOfTheFake = 1_126_971_605_503_553UL;
    private const ulong EveryoneBefore = 1_071_698_660_929UL;

    // What ADR 0019 gives an administrator: every permission defined (bits 0 to 52, bit 47 unused).
    private const ulong Every = ((1UL << 53) - 1) & ~(1UL << 47);

    private const string UserOption = """[{"type":6,"name":"member","description":"The member in timeout","required":true}]""";

    /// <inheritdoc />
    public string Id => "UR-194";

    /// <inheritdoc />
    public string Title => "Permissions: the rendered values";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var created = scenario.OptionalGuild("G6");
        var second = scenario.User("Second");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers);

        var channel = scenario.TempTextChannel(g1, "ur194", replaces: "CH1");
        var command = scenario.TempGuildCommand(g1, "ur194-member", UserOption);

        var botTimeout = scenario.UndoByHand(
            "remove the timeout of the bot in $G1 (only needed if you chose more than 60 seconds); if the run stopped during the timeout, wait for its end, then run sweep",
            first: true
        );

        scenario.Costs(
            Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "1 needs Moderate Members for the bot and $Second below the bot, not timed out; 3 needs Send Messages for the bot in $G1 and a bot that is NOT an administrator (Discord times out none); 2 answers the point only for a bot that IS one"
            )
        );
        scenario.CostsOf(Cost.Destructive("1.a times $Second out for 10 minutes; the cleanup lifts it"), "1.a");
        scenario.Deviation(
            "1: the permissions of $Second are read in the resolved.members of a command you use on it, not in the member of an interaction it triggers"
        );
        scenario.Deviation("2: the expected value is that of an administrator; for another bot the step is a mismatch and answers nothing");
        scenario.Deviation("3: you time the bot out for 60 seconds, the run waits for it to end before cleaning up");
        scenario.Deviation(
            "4: create a new server, invite the bot and set Guilds:G6 to its ID (configure); without that key, 4 is inconclusive. Remove the bot afterwards"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS)").Connect(bot);

        scenario
            .Step("0.a", "guard: $Second is a member without a timeout: the cleanup of 1.a would lift it")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/members/{second}")
            .CaptureIfMatched("user.id", out var free)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user.id", Json.Is(second))
                    .WithBody("communication_disabled_until", Json.AbsentOrNull)
                    .Or("$Second has a timeout date: 1 is not run", Expect.Status(200))
            );

        scenario
            .Step("1.a", "time $Second out for 10 minutes")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/members/{second}")
            .Needs(free)
            .Json($$"""{"communication_disabled_until": {{new FromNow(TimeSpan.FromMinutes(10))}} }""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}/members/{second}", $$"""{"communication_disabled_until": null}""")
            .CaptureIfMatched("user.id", out var timedSecond)
            .Expect(Expect.Status(200).Or("the bot may not time it out", Expect.Status(403).Code(50013)));
        // The instruction names the capture of 1.a: without a timeout set, the gesture is not asked.
        scenario
            .Step("1.b", "you use the command on the member in timeout")
            .Human(
                $"in the channel probe-ur194-… of $G1, use the slash command {command} and pick as member $Second, whom 1.a timed out ({timedSecond}); it will fail on screen: that is expected",
                HumanCompletion.Command(command).In(channel).On(bot)
            )
            .Observe("app permissions", "app_permissions")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(Resolved(second, ViewAndHistory))
                    .Or("VIEW_CHANNEL alone", other => other.InOrder(Resolved(second, "1024")))
                    .Or("READ_MESSAGE_HISTORY alone", other => other.InOrder(Resolved(second, "65536")))
                    .Or("no permission at all", other => other.InOrder(Resolved(second, "0")))
                    .Or("other permissions", other => other.InOrder(Dispatch.Named("INTERACTION_CREATE")))
            );

        scenario
            .Step("2", "list the guilds of the bot: permissions")
            .Rest(HttpMethod.Get, $"/users/@me/guilds")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.ExactPermissions(g1, Every))
                    .Or(
                        "another value: the bot is no administrator, or Discord renders other bits",
                        Expect.Status(200).WithBody("$", Json.Item(g1, "permissions", Json.Present))
                    )
            )
            .Observe("guilds of the bot", "$");

        // Without SEND_MESSAGES, 3.b would answer 50013 with or without the timeout.
        scenario
            .Step("3.0", "post a message before the timeout: the bot may send there")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe ur194 before <run>"}""")
            .CaptureIfCreated("id", out var before)
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/messages/{before}")
            .CaptureIfMatched("id", out var canSend)
            .Expect(Expect.Status(200));
        scenario
            .Step("3.a", "you time the bot out")
            .Human(
                $"in $G1, right click the bot, Timeout, choose 60 SECS, confirm (type skip if the bot is an administrator: Discord refuses it). Once this wait is over, do not set the timeout any more",
                HumanCompletion
                    .Event(
                        Dispatch
                            .Named("GUILD_MEMBER_UPDATE")
                            .Where("user.id", Json.Is(scenario.Bot))
                            .Where("communication_disabled_until", Json.Present)
                    )
                    .AboutTheBot()
                    .On(bot)
            )
            .Capture("user.id", out var timedOut)
            .Leaves(botTimeout);
        scenario
            .Step("3.b", "post a message while in timeout")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Needs(timedOut, canSend)
            .Json($$"""{"content": "probe ur194 <run>"}""")
            .CaptureIfCreated("id", out var posted)
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/messages/{posted}")
            .Expect(Expect.Status(403).Code(50013).Or("missing access", Expect.Status(403).Code(50001)).Or("accepted", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("3.c", "read the messages while in timeout (VIEW_CHANNEL and READ_MESSAGE_HISTORY stay)")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Needs(timedOut)
            .Expect(Expect.Status(200).Or("refused", Expect.Status(403)));
        scenario
            .Step("3.d", "wait for the timeout to end")
            .Wait(TimeSpan.FromSeconds(70), "the 60 seconds of the timeout of 3.a")
            .Needs(timedOut);
        scenario
            .Step("3.e", "post a message after the timeout")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Needs(timedOut)
            .Json($$"""{"content": "probe ur194 after <run>"}""")
            .CaptureIfCreated("id", out var after)
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}/messages/{after}")
            .Expect(Expect.Status(200))
            .Undoes(botTimeout);

        scenario
            .Step("4", "read the roles of a guild just created: the permissions of @everyone")
            .Rest(HttpMethod.Get, $"/guilds/{created}/roles")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.ExactPermissions(created, EveryoneOfTheFake))
                    .Or(
                        "the value of the fake before USE_EXTERNAL_APPS",
                        Expect.Status(200).WithBody("$", Json.ExactPermissions(created, EveryoneBefore))
                    )
                    .Or("another value", Expect.Status(200))
            )
            .Observe("roles of the new guild", "$");

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static DispatchMatcher Resolved(Ref member, string permissions) =>
        Dispatch.Named("INTERACTION_CREATE").Where("data.resolved.members", Json.Entry(member, "permissions", Json.Is(permissions)));
}
