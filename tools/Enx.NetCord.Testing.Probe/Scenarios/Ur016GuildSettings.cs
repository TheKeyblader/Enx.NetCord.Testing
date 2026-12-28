using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-016: the channels a guild designates and the synthetic fields of <c>GET /guilds/{guild_id}</c>. The expectation of a step is
/// what Discord answered on 2026-12-10 (the "Réponse" of the point), which the fake follows since PAR-REST-04A: a setting that
/// designates a channel needs a channel of the guild of the right type, otherwise 400 <c>50035</c> with <c>INVALID_CHANNEL</c> (one
/// refusal at a time); deleting the designated channel clears the setting and publishes <c>GUILD_UPDATE</c>, then
/// <c>CHANNEL_DELETE</c>; the <c>region</c> of the guild is <c>us-east</c>. <c>max_members</c> was observed as 25000000, which the
/// fake does not follow until PAR-REST-04B. The run changes two settings of <c>$G1</c> and puts them back from the values step 0
/// reads.
/// </summary>
internal sealed class Ur016GuildSettings : IProbeScenario
{
    private const string InvalidChannel = "INVALID_CHANNEL";
    private const string InvalidChannelText = "Channel is invalid.";

    private static readonly string FormerCode = FormerFake("GUILD_CHANNEL_INVALID", "PAR-REST-04A");

    /// <inheritdoc />
    public string Id => "UR-016";

    /// <inheritdoc />
    public string Title => "Guild settings: designated channels and synthetic fields";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1.
        var channel = scenario.TempTextChannel(g1, "ur016", replaces: "CH1");

        scenario.CostsOf(
            Cost.Destructive(
                "changes system_channel_id (and afk_channel_id, if Discord accepts a text channel) of $G1, then puts them back from the values 0.a and 0.b read; a setting that was unset is left as the deletion of the channel leaves it (unset)"
            ),
            "1.a",
            "1.b",
            "1.c",
            "2.a",
            "2.b"
        );
        scenario.Deviation(
            "0.a and 0.b read the settings of $G1 before the run changes them, so that the cleanup can restore them (a setting that is null cannot be captured: its step is then inconclusive and nothing is restored)"
        );
        scenario.Deviation("0.c: the voice channel of the point's step 1 is created by the run");
        scenario.Deviation(
            "1: the bot is connected with the intent GUILDS (the point's \"bot connecté\") and the point's step 2 reads the dispatches on that handle: a partial rerun (--steps) must include 0 (the connection, the voice channel and the settings): --steps 0,2 and not --steps 2"
        );
        scenario.Deviation(
            "2.a sets the system channel to the temporary channel, 2.b deletes it (the point's \"supprimer $CH1\": the cleanup then finds it gone), 2.c reads the guild back"
        );
        scenario.Deviation(
            "3: owner_id and the counts are observed; approximate_presence_count is expected present only, a live guild having its own members online (the fake counts the presences its seed gives)"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);

        scenario
            .Step("0.a", "read the system channel of the guild, to put it back")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Capture("system_channel_id", out var originalSystem)
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}", $$"""{"system_channel_id": {{originalSystem}} }""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(g1)))
            .Observe("system_channel_id", "system_channel_id");

        scenario
            .Step("0.b", "read the AFK channel of the guild, to put it back")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Capture("afk_channel_id", out var originalAfk)
            .Cleanup(HttpMethod.Patch, $"/guilds/{g1}", $$"""{"afk_channel_id": {{originalAfk}} }""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(g1)))
            .Observe("afk_channel_id", "afk_channel_id");

        scenario
            .Step("0.c", "create a voice channel")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur016-voice-<run>", "type": 2}""")
            .Capture("id", out var voice)
            .Cleanup(HttpMethod.Delete, $"/channels/{voice}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));

        // Step 1: a channel of the wrong type.
        scenario
            .Step("1.a", "afk_channel_id is a text channel")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}")
            .Json($$"""{"afk_channel_id": {{channel}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("afk_channel_id", InvalidChannel, InvalidChannelText)
                    .Or(FormerCode, Expect.Status(400).Code(50035).FieldError("afk_channel_id", "GUILD_CHANNEL_INVALID"))
                    .Or("another code on afk_channel_id", Expect.Status(400).Code(50035).FieldErrorPresent("afk_channel_id"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("1.b", "system_channel_id is a voice channel")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}")
            .Json($$"""{"system_channel_id": {{voice}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("system_channel_id", InvalidChannel, InvalidChannelText)
                    .Or(FormerCode, Expect.Status(400).Code(50035).FieldError("system_channel_id", "GUILD_CHANNEL_INVALID"))
                    .Or("another code on system_channel_id", Expect.Status(400).Code(50035).FieldErrorPresent("system_channel_id"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("1.c", "both wrong in one request")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}")
            .Json($$"""{"afk_channel_id": {{channel}}, "system_channel_id": {{voice}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("afk_channel_id", InvalidChannel, InvalidChannelText)
                    .WithBody("errors.system_channel_id", Json.Absent)
                    .Or(
                        "both fields are reported",
                        Expect.Status(400).Code(50035).FieldErrorPresent("afk_channel_id").FieldErrorPresent("system_channel_id")
                    )
                    .Or(
                        "only the system channel is reported",
                        Expect.Status(400).Code(50035).FieldErrorPresent("system_channel_id").WithBody("errors.afk_channel_id", Json.Absent)
                    )
                    .Or(
                        FormerCode,
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("afk_channel_id", "GUILD_CHANNEL_INVALID")
                            .WithBody("errors.system_channel_id", Json.Absent)
                    )
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        // Step 2: deleting the designated channel clears the setting.
        scenario
            .Step("2.a", "designate the text channel as the system channel")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}")
            .Json($$"""{"system_channel_id": {{channel}} }""")
            .Expect(Expect.Status(200).WithBody("system_channel_id", Json.Is(channel)));

        scenario
            .Step("2.b", "delete the system channel: the dispatches and their order")
            .Rest(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(channel)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(g1)
                    .InOrder(
                        Dispatch.Named("GUILD_UPDATE").Where("system_channel_id", Json.Null),
                        Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(channel))
                    )
                    .Or(FormerFake("CHANNEL_DELETE comes first", "PAR-REST-04A"), other =>
                        other.InOrder(
                            Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(channel)),
                            Dispatch.Named("GUILD_UPDATE").Where("system_channel_id", Json.Null)
                        )
                    )
                    .Or("no GUILD_UPDATE", other =>
                        other.InOrder(Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(channel))).Never("GUILD_UPDATE")
                    )
            );

        scenario
            .Step("2.c", "read the guild: the system channel is cleared")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("system_channel_id", Json.Null)
                    .Or("the deleted channel stays", Expect.Status(200).WithBody("system_channel_id", Json.Is(channel)))
            )
            .Observe("system_channel_id", "system_channel_id");

        // Step 3: the fields that are not stored.
        scenario
            .Step("3", "read the guild with its counts")
            .Rest(HttpMethod.Get, $"/guilds/{g1}")
            .Query("with_counts", "true")
            .Expect(
                Synthetic("us-east", 25000000)
                    .Or(CurrentFakeUntil("max_members is 500000", "PAR-REST-04B"), Synthetic("us-east", 500000))
                    .Or(FormerFake("region deprecated", "PAR-REST-04A"), Expect.Status(200).WithBody("region", Json.Is("deprecated")))
            )
            .Observe("owner_id", "owner_id")
            .Observe("region", "region")
            .Observe("approximate_member_count", "approximate_member_count")
            .Observe("approximate_presence_count", "approximate_presence_count")
            .Observe("premium_tier", "premium_tier")
            .Observe("max_members", "max_members")
            .Observe("max_video_channel_users", "max_video_channel_users");

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static RestExpectation Synthetic(string region, int maxMembers) =>
        Expect
            .Status(200)
            .WithBody("region", Json.Is(region))
            .WithBody("max_members", Json.Is(maxMembers))
            .WithBody("approximate_member_count", Json.Present)
            .WithBody("approximate_presence_count", Json.Present);
}
