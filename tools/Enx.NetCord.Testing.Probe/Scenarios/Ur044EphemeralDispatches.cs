using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-044: the Gateway dispatches of ephemeral messages, on two shards, for a guild of shard 1. Expected, as the fake does it:
/// <c>MESSAGE_CREATE</c>, <c>MESSAGE_UPDATE</c> and <c>MESSAGE_DELETE</c> come under <c>DIRECT_MESSAGES</c>, on shard 0, without
/// <c>guild_id</c>, and none of them under <c>GUILD_MESSAGES</c> alone. One gesture, three passes of intents.
/// </summary>
internal sealed class Ur044EphemeralDispatches : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-044";

    /// <inheritdoc />
    public string Title => "Gateway dispatches of ephemeral messages";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var guild = scenario.GuildOnShard(1, 2);
        var app = scenario.Application;
        var room = scenario.TempTextChannel(guild, "ur044");
        var command = scenario.TempGuildCommand(guild, "ur044");

        scenario.Deviation("the guild of shard 1 is chosen among the whitelist at run time; the command and the channel are temporary");
        scenario.Deviation(
            "one gesture: pass 1 is the point's sequence on @original; passes 2 and 3 send ephemeral followups of the same interaction, and pass 3, which receives both intents, is the control of the absences of pass 2"
        );
        scenario.Costs(
            Cost.Note(
                "needs a guild of the whitelist on shard 1 of 2, where the bot is: without one 0.guild is inconclusive, nothing is sent and no IDENTIFY is used; a partial rerun (--steps) takes 0,1 (pass 1), 0,1.run,1.a,1.d,2,3 (passes 2 and 3: 3 is the control of 2) or 0,1.run,1.a,1.d,3 (pass 3), within the 15 minutes of the token"
            )
        );

        var direct = scenario.Gateway("direct", GatewayIntents.DirectMessages, shards: 2);
        var guildOnly = scenario.Gateway("guild", GatewayIntents.GuildMessages, shards: 2);
        var both = scenario.Gateway("both", GatewayIntents.GuildMessages | GatewayIntents.DirectMessages, shards: 2);

        // Without a guild of shard 1 the run stops here: no IDENTIFY, and no instruction that names a resource it could not create.
        scenario
            .Step("0.guild", "a guild of the whitelist is on shard 1 of 2")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Expect(Expect.Status(200))
            .Precondition();

        scenario.Step("0.connect", "connect two shards with DIRECT_MESSAGES only").Connect(direct);

        scenario
            .Step("1.run", "the operator runs the command")
            .Human(
                $"In {room}, run {command}. It may say the interaction failed: that is expected.",
                HumanCompletion.Command(command).In(room)
            )
            .Capture("id", out var id)
            .CaptureSecret("token", "interaction-token", out var token);

        scenario
            .Step("1.a", "DIRECT_MESSAGES: respond with an ephemeral message")
            .Rest(HttpMethod.Post, $"/interactions/{id}/{token}/callback", ProbeAuth.None)
            .Json($$$"""{"type": 4, "data": {"content": "ur044 direct", "flags": 64}}""")
            .Expect(Expect.Status(204))
            .ExpectDispatches(direct, window => Received(window.Scope(room), "MESSAGE_CREATE", "ur044 direct"));

        scenario
            .Step("1.b", "DIRECT_MESSAGES: edit @original")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Json($$"""{"content": "ur044 direct edited"}""")
            .Expect(Expect.Status(200))
            .Capture("id", out var original)
            .ExpectDispatches(direct, window => Received(window.Scope(room), "MESSAGE_UPDATE", "ur044 direct edited"));

        scenario
            .Step("1.c", "DIRECT_MESSAGES: delete @original")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Expect(Expect.Status(204))
            .ExpectDispatches(direct, window => Deleted(window.Scope(room), original));

        scenario.Step("1.d", "end of pass 1").Disconnect(direct);

        Pass(scenario, "2", "GUILD_MESSAGES", guildOnly, app, token, room, received: false);
        Pass(scenario, "3", "both intents", both, app, token, room, received: true);
    }

    // A followup is created, edited and deleted: the three dispatches arrive (received) or none does.
    private static void Pass(
        ScenarioBuilder scenario,
        string number,
        string intents,
        GatewayHandle handle,
        Ref app,
        SecretRef token,
        Ref room,
        bool received
    )
    {
        var content = "ur044 pass " + number;
        var edited = content + " edited";
        scenario.Step($"{number}.connect", $"connect two shards with {intents}").Connect(handle);

        scenario
            .Step($"{number}.a", $"{intents}: send an ephemeral followup")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral($$"""{"content": "{{content}}", "flags": 64}"""))
            .Expect(Expect.Status(200))
            .Capture("id", out var followup, "followup" + number)
            .ExpectDispatches(handle, window =>
            {
                if (received)
                {
                    Received(window.Scope(room), "MESSAGE_CREATE", content);
                }
                else
                {
                    Silent(window.Scope(room), "MESSAGE_CREATE");
                }
            });

        scenario
            .Step($"{number}.b", $"{intents}: edit the followup")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/{followup}", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral($$"""{"content": "{{edited}}"}"""))
            .Expect(Expect.Status(200))
            .ExpectDispatches(handle, window =>
            {
                if (received)
                {
                    Received(window.Scope(room), "MESSAGE_UPDATE", edited);
                }
                else
                {
                    Silent(window.Scope(room), "MESSAGE_UPDATE");
                }
            });

        scenario
            .Step($"{number}.c", $"{intents}: delete the followup")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{token}/messages/{followup}", ProbeAuth.None)
            .Expect(Expect.Status(204))
            .ExpectDispatches(handle, window =>
            {
                if (received)
                {
                    Deleted(window.Scope(room), followup);
                }
                else
                {
                    Silent(window.Scope(room), "MESSAGE_DELETE");
                }
            });

        scenario.Step($"{number}.d", $"end of pass {number}").Disconnect(handle);
    }

    private static void Received(DispatchWindowBuilder window, string name, string content)
    {
        var any = Dispatch.Named(name).Where("content", Json.Is(content));
        window
            .InOrder(any.Where("guild_id", Json.Absent).Where("member", Json.Absent).OnShard(0).Observing("flags"))
            .Or("received with guild_id or member, or on shard 1", other => other.InOrder(any))
            .Or("not received", other => other.Never(any));
    }

    private static void Deleted(DispatchWindowBuilder window, Ref message)
    {
        var any = Dispatch.Named("MESSAGE_DELETE").Where("id", Json.Is(message));
        window
            .InOrder(any.Where("guild_id", Json.Absent).OnShard(0))
            .Or("received with guild_id, or on shard 1", other => other.InOrder(any))
            .Or("not sent", other => other.Never(any));
    }

    // 5 s of silence: longer than the 2 s of a window, so that an absence is not a late dispatch.
    private static void Silent(DispatchWindowBuilder window, string name) =>
        window
            .Never(name)
            .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
            .Or("received under GUILD_MESSAGES", other => other.InOrder(Dispatch.Named(name)));
}
