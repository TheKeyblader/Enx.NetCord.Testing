using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UserInstallProbe;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-125, UR-126, UR-127 and UR-139: the interactions of an application installed by a user, in a guild without the bot
/// (<c>$G2</c>), in a guild with it, in the DM with the bot and in private channels without it, with the limit of five followups.
/// Expected, as the fake does it: the keys of <c>authorizing_integration_owners</c> follow the place and the installations,
/// <c>app_permissions</c> is that of the invoker outside a guild of the bot, and the sixth followup is 400 <c>40094</c> without
/// the key <c>"0"</c>. In the DM of two users, only the interaction and the ephemeral message reach the bot. Eight gestures.
/// UR-125 (7), the click after the bot is expelled, is step 8.click of UR-135.
/// </summary>
internal sealed class Ur125UserInstall : IProbeScenario
{
    private const string Button = "probe-ur125-go";
    private const string PairButton = "probe-ur125-pair";

    // What the preparation and the gestures leave behind: printed in the confirmation and in the summary, also of a run that stopped early.
    private const string Undo =
        "TO UNDO BY HAND once UR-125 and UR-135 are done: give @everyone of $G2 \"Mention @everyone, @here and All Roles\" back, leave the group DM, remove the application from $Operator (Authorized Apps) and disable User Install if it should not stay";
    private const string PrivateChannel =
        "REST routes of a private channel without the bot: left to MP-UR139B, on the group DM of the configuration (MP-UR022A)";

    /// <inheritdoc />
    public string Id => "UR-125";

    /// <inheritdoc />
    public string Title => "User-installed application: payloads, followup limit, private channels (with UR-126, UR-127, UR-139)";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var g2 = scenario.GuildWithoutBot("G2");
        var ch2 = scenario.Channel("CH2");
        var operatorUser = scenario.User("Operator");
        var second = scenario.User("Second");
        var app = scenario.Application;
        var bot = scenario.Bot;
        var room = scenario.TempTextChannel(g1, "ur125");
        var local = scenario.TempGuildCommand(g1, "ur125g");

        scenario.Deviation(
            "one temporary global command probe-ur125-… stands for /probe: the tool answers public or ephemeral by itself, so there is no /probe-eph"
        );
        scenario.Deviation(
            "UR-126 (1) runs on the interaction of UR-125 (1) (type 5), (2) on the DM between $Operator and $Second (type 4, also UR-139 (5)), (3) on the guild interaction of UR-125 (2), with six followups"
        );
        scenario.Deviation(
            "UR-127 (1) is UR-125 (1); UR-127 (2) is the response to the click of $Second in the same channel; UR-127 (3) is the group DM, the gateway having two shards"
        );
        scenario.Deviation("UR-125 (4) and UR-139 (1) are one gesture in the DM between $Operator and $Second");
        scenario.Deviation("UR-125 (7) (expulsion of the bot) is in UR-135, which invites and expels the bot in $G2 rather than in $G1");
        scenario.Deviation(
            "the group DM holds $Operator and $Second only (a third friend is removed after the creation): a payload that names an account the configuration does not is dropped, and the point's $U3 is not needed to read the shape"
        );
        scenario.Deviation(
            "data.resolved and the group DM fields of the resolved channel are keyed by ID: they are observed, the analysis reads them"
        );
        scenario.Deviation(
            "6.run: the silence about $Second has no witness (a click without the message and the reaction also matches): confirm by hand that both were made"
        );

        scenario.Costs(
            Cost.Destructive(
                "0.global creates a global command probe-ur125-…, visible everywhere until the cleanup deletes it; `sweep` does not list global commands: after a killed run, delete it by hand. The messages sent in $CH2, in your DM with $Second, in the group DM and in your DM with the bot stay there"
            ),
            Cost.Note(Undo),
            Cost.Quota("global application-command creates", 1, "200 per day"),
            Cost.Note(
                "before the run (docs/technical/probe.md, \"Application installée par l'utilisateur\"): User Install enabled and the application installed on $Operator only; no authorization of the application at all in $G2; in $G2, $Operator is the owner, $Second a member without any role and @everyone has NOT \"Mention @everyone, @here and All Roles\" (put it back after); $Operator and $Second share a DM and a group DM that holds them only"
            ),
            Cost.Note(
                "a partial rerun (--steps) takes 0 and whole gesture groups: 0,1 (guild without the bot) 0,1,2 (click) 0,3 (guild of the bot) 0,4 (bot DM) 0,5 (user DM) 0,5,6 0,7 (group DM) 0,8 (guild command); a payload naming a third account is not seen (the step waits until it expires)"
            )
        );

        var handle = scenario.Gateway(
            "bot",
            GatewayIntents.Guilds
                | GatewayIntents.GuildMessages
                | GatewayIntents.DirectMessages
                | GatewayIntents.DirectMessageReactions
                | GatewayIntents.DirectMessageTyping,
            shards: 2
        );

        RequireUserInstall(scenario);

        scenario
            .Step("0.g2", "the application is not authorized in $G2 (guild without the bot)")
            .Rest(HttpMethod.Get, $"/applications/{app}/guilds/{g2}/commands")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or(
                        "the application is authorized in $G2: remove it (Server Settings > Integrations) before running UR-125",
                        Expect.Status(200)
                    )
            )
            .Precondition();

        scenario
            .Step("0.global", "create the global command (user and guild installation, every context)")
            .Rest(HttpMethod.Post, $"/applications/{app}/commands")
            .Json(
                $$"""{"name": "probe-ur125-<run>", "description": "probe: user install", "type": 1, "integration_types": [0, 1], "contexts": [0, 1, 2], "options": [{"type": 7, "name": "where", "description": "Pick the channel you are in", "required": false}]}"""
            )
            .Capture("id", out var global)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/commands/{global}")
            .Expect(Expect.Status(201))
            .Precondition();

        scenario
            .Step("0.dm", "open the DM with the operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var botDm)
            .Expect(Expect.Status(200))
            .Precondition();

        scenario.Step("0.connect", "connect two shards: the interactions arrive on the Gateway").Connect(handle);

        var command = Interaction().Where("data.id", Json.Is(global));

        // Gesture 1: guild without the bot (UR-125 1, UR-127 1, UR-126 1).
        var inG2 = command
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("authorizing_integration_owners.0", Json.Absent)
            .Where("context", Json.Is(0));
        scenario
            .Step("1.run", "UR-125 1, UR-127 1: run /probe in a guild without the bot")
            .Human(
                $"As $Operator, in {ch2} of $G2 (where the bot is not), run /probe-ur125 and pick {ch2} itself for 'where'. Reload the client (Ctrl+R) if the command is not offered.",
                HumanCompletion.Command(global).In(ch2)
            )
            .Capture("id", out var first)
            .CaptureSecret("token", "interaction-token", out var firstToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(ch2),
                    inG2.Where("member.user.id", Json.Is(operatorUser))
                        .Where("member.permissions", Json.Present)
                        .Where("guild", Json.Present)
                        .Where("app_permissions", Json.Is(ResponseBits))
                        .Where("channel.permissions", Json.Present)
                        .Where("channel.app_permissions", Json.Absent),
                    alternatives:
                    [
                        (
                            "the key \"0\" is written although the application is not authorized there",
                            command.Where("authorizing_integration_owners.0", Json.Present)
                        ),
                        ("keys and context as expected, another field differs (see the observations)", inG2),
                    ]
                )
            );

        var fromBot = Dispatch.Named("MESSAGE_CREATE").Where("author.id", Json.Is(bot));
        var editedByBot = Dispatch.Named("MESSAGE_UPDATE").Where("author.id", Json.Is(bot));

        scenario
            .Step("1.a", "UR-126 1: defer the response (type 5)")
            .Respond(first, firstToken, $$"""{"type": 5}""")
            .ExpectDispatches(handle, window => NoPublicMessage(window.Scope(ch2), fromBot));

        scenario
            .Step("1.b", "UR-126 1, UR-127 1: first followup (edits the pending message), with a button")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{firstToken}", ProbeAuth.None)
            .Json(Followup("ur125 g2 followup 1", Button))
            .Capture("id", out var pending)
            .Expect(Expect.Status(200))
            .ExpectDispatches(handle, window => NoPublicMessage(window.Scope(ch2), fromBot, editedByBot));

        scenario
            .Step("1.c", "UR-127 1: read @original by the token")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{firstToken}/messages/@original", ProbeAuth.None)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(pending))
                    .WithBody("interaction_metadata.authorizing_integration_owners.1", Json.Is(operatorUser))
                    .WithBody("interaction_metadata.authorizing_integration_owners.0", Json.Absent)
                    .Or("another message or other keys (the first followup did not edit the pending one?)", Expect.Status(200))
            )
            .Observe("flags of the public followup (64 = forced ephemeral)", "flags");

        scenario
            .Step("1.d", "UR-127 1: the bot reads the public message by the channel route")
            .Rest(HttpMethod.Get, $"/channels/{ch2}/messages/{pending}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50001)
                    .Or("the message is unknown to the channel route", Expect.Status(404).Code(10008))
                    .Or("readable without being a member", Expect.Status(200))
            );

        scenario
            .Step("1.e", "UR-126 1: followups 2 to 5")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{firstToken}", ProbeAuth.None)
            .Json(Followup("ur125 g2 followup"))
            .Times(4)
            .Expect(Expect.Status(200).Or("the limit is below six messages", LimitReached()))
            .ExpectDispatches(handle, window => NoPublicMessage(window.Scope(ch2), fromBot));

        scenario
            .Step("1.f", "UR-126 1: followup 6 (the fifth after the deferred one)")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{firstToken}", ProbeAuth.None)
            .Json(Followup("ur125 g2 followup 6"))
            .Expect(Expect.Status(200).Or("the first followup of a deferred response counts in the five", LimitReached()));

        scenario
            .Step("1.g", "UR-126 1: the seventh followup")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{firstToken}", ProbeAuth.None)
            .Json(Followup("ur125 g2 followup 7"))
            .Expect(
                LimitReached()
                    .Or("accepted: no limit of five", Expect.Status(200))
                    .Or("40094 with status 403", Expect.Status(403).Code(40094))
            )
            .Observe("error message", "message");

        // Gesture 2: a click of an account that did not install the application (UR-125 5, UR-127 2).
        var click = Interaction()
            .Where("data.custom_id", Json.Is(Button))
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("authorizing_integration_owners.0", Json.Absent)
            .Where("member.user.id", Json.Is(second));
        scenario
            .Step("2.run", "UR-125 5: $Second clicks the button of step 1")
            .Human(
                $"As $Second (who has NOT installed the application; second client or browser), in {ch2}, click the button 'Probe: click me'.",
                HumanCompletion.Component(Button).By(HumanActor.Second).In(ch2)
            )
            .Capture("id", out var clicked)
            .CaptureSecret("token", "interaction-token", out var clickedToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(ch2),
                    click.Where("app_permissions", Json.Is(ResponseBitsWithoutMention)),
                    alternatives:
                    [
                        (
                            "app_permissions are the four bits of the authorizing user (or @everyone of $G2 still has Mention everyone: see member.permissions)",
                            click.Where("app_permissions", Json.Is(ResponseBits))
                        ),
                        ("another app_permissions value", click),
                    ]
                )
            );

        scenario
            .Step("2.a", "UR-127 2: answer the click with an ephemeral message")
            .Respond(clicked, clickedToken, Message("ur125 ephemeral click", ephemeral: true))
            .ExpectDispatches(handle, window => EphemeralToTheBot(window.Scope(ch2), "ur125 ephemeral click"));

        // Gesture 3: guild of the bot (UR-125 2, UR-126 3).
        var inG1 = command
            .Where("authorizing_integration_owners.0", Json.Is(g1))
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("context", Json.Is(0));
        scenario
            .Step("3.run", "UR-125 2: run /probe in the guild of the bot")
            .Human(
                $"As $Operator, in {room}, run /probe-ur125 (not /probe-ur125g) without 'where'.",
                HumanCompletion.Command(global).In(room)
            )
            .Capture("id", out var third)
            .CaptureSecret("token", "interaction-token", out var thirdToken)
            .ObservePayload()
            // Both are those of the bot: at analysis, channel.app_permissions equals app_permissions.
            .ExpectDispatches(handle, window =>
            {
                Payload(
                    window.Scope(room),
                    inG1.Where("app_permissions", Json.Present).Where("channel.app_permissions", Json.Present),
                    Interaction().Where("app_permissions", Json.Is(ResponseBits)),
                    (
                        "app_permissions are the four response bits, not those of the bot",
                        inG1.Where("app_permissions", Json.Is(ResponseBits))
                    ),
                    (
                        "channel.app_permissions are the four response bits, not those of the bot",
                        inG1.Where("channel.app_permissions", Json.Is(ResponseBits))
                    )
                );
                window.Never(Interaction().Where("channel.app_permissions", Json.Is(ResponseBits)));
            });

        scenario.Step("3.a", "answer in the guild of the bot").Respond(third, thirdToken, Message("ur125 g1"));

        scenario
            .Step("3.b", "UR-126 3: six followups with the key \"0\"")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{thirdToken}", ProbeAuth.None)
            .Json(Followup("ur125 g1 followup"))
            .Times(6)
            .Expect(Expect.Status(200).Or("the limit applies with the key \"0\" too", LimitReached()));

        // Gesture 4: the DM with the bot (UR-125 3).
        var inBotDm = command
            .Where("authorizing_integration_owners.0", Json.Is("0"))
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("context", Json.Is(1))
            .Where("user.id", Json.Is(operatorUser));
        scenario
            .Step("4.run", "UR-125 3: run /probe in the DM with the bot")
            .Human($"As $Operator, in your DM with the bot, run /probe-ur125 without 'where'.", HumanCompletion.Command(global).In(botDm))
            .Capture("id", out var fourth)
            .CaptureSecret("token", "interaction-token", out var fourthToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(botDm),
                    inBotDm.Where("app_permissions", Json.Is(ResponseBits)),
                    alternatives: [("another app_permissions value", inBotDm)]
                )
            );

        scenario.Step("4.a", "answer in the DM with the bot").Respond(fourth, fourthToken, Message("ur125 bot dm"));

        // Gesture 5: a DM between two users (UR-125 4, UR-139 1, 2, 5, UR-126 2).
        var inPair = command
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("authorizing_integration_owners.0", Json.Absent)
            .Where("context", Json.Is(2))
            .Where("user.id", Json.Is(operatorUser));
        var pairPayload = inPair
            .Where("member", Json.Absent)
            .Where("guild_id", Json.Absent)
            .Where("channel.type", Json.Is(1))
            .Where("app_permissions", Json.Is("180224"));
        scenario
            .Step("5.run", "UR-125 4, UR-139 1: run /probe in the DM between $Operator and $Second")
            .Human(
                $"As $Operator, open your DM with $Second (not with the bot), run /probe-ur125 there without 'where'.",
                HumanCompletion.Command(global)
            )
            .Capture("id", out var fifth)
            .Capture("channel_id", out var pair)
            .CaptureSecret("token", "interaction-token", out var fifthToken)
            .ObservePayload()
            .Observe("user", "user")
            .ExpectDispatches(handle, window =>
                Payload(
                    window,
                    pairPayload.Where("channel.recipients[1]", Json.Present),
                    alternatives:
                    [
                        ("channel.recipients has one account only", pairPayload.Where("channel.recipients[1]", Json.Absent)),
                        ("keys and context as expected, another field differs (see the observations)", inPair),
                    ]
                )
            );

        scenario
            .Step("5.a", "UR-139 1: answer with a public message and a button")
            .Respond(fifth, fifthToken, Message("ur125 user dm", PairButton))
            .ExpectDispatches(handle, window => NoPublicMessage(window.Scope(pair), fromBot));

        scenario
            .Step("5.b", "UR-139 2: read @original by the token")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{fifthToken}/messages/@original", ProbeAuth.None)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("interaction_metadata.authorizing_integration_owners.1", Json.Is(operatorUser))
                    .WithBody("interaction_metadata.authorizing_integration_owners.0", Json.Absent)
            )
            .Observe("flags of the response", "flags");

        scenario
            .Step("5.routes", "UR-139 2: GET the channel, its messages and the response, POST a message and typing")
            .NotAutomated(PrivateChannel);

        scenario
            .Step("5.c", "UR-126 2, UR-139 5: first followup of a type 4 response")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{fifthToken}", ProbeAuth.None)
            .Json(Followup("ur125 dm followup 1"))
            .Capture("id", out var removed)
            .Expect(Expect.Status(200));

        scenario
            .Step("5.d", "followups 2 to 5")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{fifthToken}", ProbeAuth.None)
            .Json(Followup("ur125 dm followup"))
            .Times(4)
            .Expect(Expect.Status(200).Or("the limit is below five followups", LimitReached()));

        scenario
            .Step("5.e", "UR-126 2: delete the first followup")
            .Rest(HttpMethod.Delete, $"/webhooks/{app}/{fifthToken}/messages/{removed}", ProbeAuth.None)
            .Expect(Expect.Status(204));

        scenario
            .Step("5.f", "UR-126 2, UR-139 5: the sixth followup after a deletion")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{fifthToken}", ProbeAuth.None)
            .Json(Followup("ur125 dm followup 6"))
            .Expect(
                LimitReached()
                    .Or("accepted: a deleted followup no longer counts, or there is no limit", Expect.Status(200))
                    .Or("40094 with status 403", Expect.Status(403).Code(40094))
            )
            .Observe("error message", "message");

        // Gesture 6: the other participant, who did not install the application (UR-139 3, 7).
        var pairClick = Interaction()
            .Where("data.custom_id", Json.Is(PairButton))
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("authorizing_integration_owners.0", Json.Absent)
            .Where("context", Json.Is(2))
            .Where("user.id", Json.Is(second));
        // UR-139 3: nothing of what $Second does in that DM reaches the bot but the interaction.
        var written = Dispatch.Named("MESSAGE_CREATE").Where("author.id", Json.Is(second));
        var reacted = Dispatch.Named("MESSAGE_REACTION_ADD").Where("user_id", Json.Is(second));
        var typed = Dispatch.Named("TYPING_START").Where("user_id", Json.Is(second));
        scenario
            .Step("6.run", "UR-139 3, 7: $Second writes, reacts and clicks in that DM")
            .Human(
                $"As $Second, in the DM with $Operator: write any message, add a reaction to the message of the bot, check whether typing / offers /probe-ur125 to you (note it: UR-139 7), then click 'Probe: click me'. Note that you did write and react: nothing tells the tool.",
                HumanCompletion.Component(PairButton).By(HumanActor.Second).In(pair)
            )
            .Capture("id", out var sixth)
            .CaptureSecret("token", "interaction-token", out var sixthToken)
            .ObservePayload()
            .Observe("user", "user")
            .ExpectDispatches(handle, window =>
            {
                Payload(
                    window.Scope(pair),
                    pairClick.Where("channel.type", Json.Is(1)),
                    alternatives:
                    [
                        ("the message of $Second reaches the bot", written),
                        ("the reaction of $Second reaches the bot", reacted),
                        ("the typing of $Second reaches the bot", typed),
                        ("another channel.type", pairClick),
                    ]
                );
                window.Never(written, reacted, typed);
            });

        scenario
            .Step("6.a", "UR-139 4: answer the click with an ephemeral message")
            .Respond(sixth, sixthToken, Message("ur125 ephemeral user dm", ephemeral: true))
            .ExpectDispatches(handle, window => EphemeralToTheBot(window.Scope(pair), "ur125 ephemeral user dm"));

        scenario
            .Step("6.commands", "UR-139 7: the command is not offered to $Second")
            .NotAutomated("what the client offers is not sent to the bot: note it by hand during 6.run");

        // Gesture 7: a group DM without the bot (UR-125 4, UR-127 3, UR-139 6).
        var inGroup = command
            .Where("authorizing_integration_owners.1", Json.Is(operatorUser))
            .Where("authorizing_integration_owners.0", Json.Absent)
            .Where("context", Json.Is(2))
            .Where("channel.type", Json.Is(3));
        var groupPayload = inGroup
            .Where("app_permissions", Json.Is("180224"))
            .Where("channel.owner_id", Json.Is(second))
            .Where("channel.managed", Json.Is(false))
            .Where("channel.application_id", Json.Absent);
        // UR-139 6: both participants, the invoker included; the friend who was removed is not listed.
        var listed = groupPayload.Where("channel.recipients[1]", Json.Present).Where("channel.recipients[2]", Json.Absent);
        var unnamed = listed.Where("channel.name", Json.Absent).Where("channel.icon", Json.Absent);
        scenario
            .Step("7.run", "UR-125 4, UR-127 3, UR-139 6: run /probe in a group DM without the bot")
            .Human(
                $"As $Operator, in the group DM created by $Second that holds $Second and you only, run /probe-ur125 and pick that group DM for 'where' if it is offered.",
                HumanCompletion.Command(global)
            )
            .Capture("id", out var seventh)
            .CaptureSecret("token", "interaction-token", out var seventhToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window,
                    unnamed.OnShard(0),
                    alternatives:
                    [
                        ("delivered on another shard than 0", unnamed),
                        ("name and icon are written as null", listed.Where("channel.name", Json.Null).Where("channel.icon", Json.Null)),
                        ("channel.recipients does not list both participants", groupPayload.Where("channel.recipients[1]", Json.Absent)),
                        ("keys, context and type as expected, another field differs (see the observations)", inGroup),
                    ]
                )
            );

        scenario.Step("7.a", "answer in the group DM").Respond(seventh, seventhToken, Message("ur125 group dm"));

        scenario
            .Step("7.b", "UR-139 6: read @original by the token")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{seventhToken}/messages/@original", ProbeAuth.None)
            .Expect(Expect.Status(200).WithBody("interaction_metadata.authorizing_integration_owners.1", Json.Is(operatorUser)))
            .Observe("flags of the response", "flags");

        scenario
            .Step("7.channel", "UR-139 6: CHANNEL_CREATE at the creation, GET, PATCH and DELETE of the group DM")
            .NotAutomated($"the group DM is created before the run; {PrivateChannel}");

        // Gesture 8: a guild command (UR-125 6).
        var own = Interaction()
            .Where("data.id", Json.Is(local))
            .Where("authorizing_integration_owners.0", Json.Is(g1))
            .Where("context", Json.Is(0));
        scenario
            .Step("8.run", "UR-125 6: run a command of the guild of the bot")
            .Human($"As $Operator, in {room}, run {local}.", HumanCompletion.Command(local).In(room))
            .Capture("id", out var eighth)
            .CaptureSecret("token", "interaction-token", out var eighthToken)
            .ObservePayload()
            .ExpectDispatches(handle, window =>
                Payload(
                    window.Scope(room),
                    own.Where("authorizing_integration_owners.1", Json.Absent),
                    alternatives:
                    [
                        ("the key \"1\" is written for a guild command", own.Where("authorizing_integration_owners.1", Json.Present)),
                    ]
                )
            );

        scenario.Step("8.a", "answer the guild command").Respond(eighth, eighthToken, Message("ur125 guild command"));

        // Declared last and numbered 0 so that every partial rerun ends on it.
        scenario
            .Step("0.undo", "what to undo by hand")
            .Human(
                $"TO UNDO once UR-125 and UR-135 are done (keep it for UR-135): give @everyone of $G2 'Mention @everyone, @here and All Roles' back, leave the group DM, remove the application from your account (Authorized Apps). Press Enter.",
                HumanCompletion.Enter()
            );
    }

    // Nothing public reaches a bot that is not in the channel's guild or DM: 5 s of silence, longer than a window.
    private static void NoPublicMessage(DispatchWindowBuilder window, params DispatchMatcher[] messages)
    {
        window.Never(messages).Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
        foreach (var message in messages)
        {
            window.Or($"the public message reaches the bot ({message.Name})", other => other.InOrder(message));
        }
    }

    // An ephemeral message reaches the bot, without guild, on shard 0.
    private static void EphemeralToTheBot(DispatchWindowBuilder window, string content)
    {
        var message = Dispatch.Named("MESSAGE_CREATE").Where("content", Json.Is(content));
        window
            .InOrder(message.Where("guild_id", Json.Absent).OnShard(0).Observing("flags"))
            .Or("received with guild_id, or on another shard", other => other.InOrder(message))
            .Or("not sent to the bot", other => other.Never(message));
    }
}
