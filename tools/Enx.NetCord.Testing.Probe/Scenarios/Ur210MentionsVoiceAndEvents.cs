using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-210: mentions without <c>MENTION_EVERYONE</c>, op 4 and the reserved events (hypotheses HM1 to HM4 and HG1 to HG4 of
/// <c>rest-validation.md</c>). The tool never sends a live <c>@everyone</c> or role mention (ADR 0015, amendment 15F), so what the
/// point says of mentions stays by hand; <c>tts</c> (webhooks and an interaction), op 4, the events and the move of a member are
/// played.
/// </summary>
internal sealed class Ur210MentionsVoiceAndEvents : IProbeScenario
{
    private const string VoiceUpdate = "VOICE_STATE_UPDATE";

    // GUILDS and GUILD_VOICE_STATES.
    private const long WithVoice = 1 | 128;

    private static readonly TimeSpan NoAnswer = TimeSpan.FromSeconds(5);

    private const string LiveMention =
        "it writes a live @everyone and a role mention, which the tool never sends (ADR 0015, amendment 15F) and an inert form proves nothing: ";

    /// <inheritdoc />
    public string Id => "UR-210";

    /// <inheritdoc />
    public string Title => "Permissions: mentions, op 4 and reserved events";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var second = scenario.User("Second");
        var bot = scenario.Gateway(
            "bot",
            GatewayIntents.Guilds
                | GatewayIntents.GuildUsers
                | GatewayIntents.GuildModeration
                | GatewayIntents.GuildInvites
                | GatewayIntents.GuildVoiceStates
                | GatewayIntents.GuildWebhooks
        );
        var voice = scenario.RawGateway("voice");
        var connect = scenario.TempRole(g1, "ur210");

        DeclareCostsAndDeviations(scenario);
        var unban = scenario.UndoByHand("unban $OtherBot in $G1 (Server Settings > Bans), and invite it again if you need it", first: true);

        scenario.Step("0.connect", "connect the bot").Connect(bot);

        var botRole = OwnRole(scenario, "0.a", g1);
        scenario
            .Step("0.b", "guard: the bot is no administrator")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Needs(botRole)
            .Expect(
                NotGranted(botRole, g1, Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be refused", Expect.Status(200))
            )
            .Precondition();

        Mentions(scenario, bot, g1, operatorUser);
        var full = OpFour(scenario, bot, voice, g1, operatorUser, connect);
        MoveIntoAFullChannel(scenario, bot, g1, second, full);
        Bans(scenario, bot, g1, botRole, unban);
        Invites(scenario, bot, g1);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 1, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 7, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, Ban Members and View Audit Log, and WITH View Channels, Manage Channels, Manage Roles, Manage Webhooks, Create Invite, Send Messages, Send TTS Messages, Connect and Move Members; Server Members intent enabled; $Second and $Operator are in no voice channel, you control $Second's client; optional: Users:OtherBot, a disposable bot of yours that is a member of $G1. Some messages are sent with tts: a client that shows the channel may read them aloud"
            )
        );
        scenario.CostsOf(Cost.Quota("application-command creates", 1, "200 per day per guild"), "3.0");
        scenario.CostsOf(
            Cost.Destructive("$OtherBot is banned from $G1 by you (its managed role goes with it), then unbanned by you"),
            "5.a"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "if the run is killed, the channel probe-ur210-quiet denies the bot Manage Channels and sweep cannot delete it: delete it by hand"
            ),
            "5.c"
        );
        scenario.CostsOf(
            Cost.Note(
                "if the run stopped between 4.d and 4.f, run sweep twice: the role of the run denies the bot the channel it would delete"
            ),
            "4.d"
        );
        scenario.Deviation("1 and the mentions of 2 and 3 stay by hand: the tool never sends a live @everyone or role mention");
        scenario.Deviation(
            "2: only tts is measured (a, with your webhook as the control, and b), one permission at a time, without any mention; c, d and e stay by hand"
        );
        scenario.Deviation(
            "3.a: only tts and app_permissions are measured, on the response and a followup of a command used in a channel that denies the bot SEND_TTS_MESSAGES"
        );
        scenario.Deviation(
            "4: MOVE_MEMBERS is denied to the bot by an overwrite on the full channel, deleted for the second part; CONNECT by a temporary role on another channel; 4.g is added: the control, the same op 4 once the role is taken back"
        );
        scenario.Deviation(
            "5: the invites are created by the bot itself, on a channel that denies it MANAGE_CHANNELS and on one that does not; INVITE_DELETE is not measured (the bot cannot delete an invite it may not manage)"
        );
        scenario.Deviation(
            "4 and 6: you fill the channel of one place with your own account, and $Second is the member moved into it (the tool never moves $Operator)"
        );
        scenario.Deviation(
            "5.a: the dispatch does not tell a ban from a kick: 5.a holds only if $OtherBot is listed in Server Settings > Bans at 5.b"
        );
    }

    // Steps 1 to 3.
    private static void Mentions(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref operatorUser)
    {
        scenario
            .Step("1", "send @everyone and a role that is not mentionable without MENTION_EVERYONE, then add them by an edit")
            .NotAutomated(
                LiveMention + "the intended result is 200, mention_everyone false and the role absent of mention_roles; do it by hand"
            );
        var app = scenario.Application;
        var channel = Channel(
            scenario,
            "0.c",
            "text channel that denies the bot SEND_TTS_MESSAGES",
            guild,
            $$"""{"name": "probe-ur210-tts-<run>", "type": 0, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": "4096"}]}"""
        );
        WebhookTts(scenario, bot, guild, channel);

        scenario
            .Step("3.0", "create the guild command of the run")
            .Rest(HttpMethod.Post, $"/applications/{app}/guilds/{guild}/commands")
            .Json($$"""{"name": "probe-ur210-say-<run>", "description": "Temporary command of the probe", "type": 1}""")
            .Capture("id", out var command)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/guilds/{guild}/commands/{command}")
            .Expect(Expect.Status(201));
        scenario
            .Step("3.a", "you use the command where the bot has no SEND_TTS_MESSAGES")
            .Human(
                $"in the channel probe-ur210-tts-… of $G1, use the command /probe-ur210-say-…",
                HumanCompletion
                    .Event(
                        Dispatch
                            .Named("INTERACTION_CREATE")
                            .Where("data.id", Json.Is(command))
                            .Where("channel_id", Json.Is(channel))
                            .Where("member.user.id", Json.Is(operatorUser))
                    )
                    .On(bot)
            )
            .Capture("id", out var interaction)
            .CaptureSecret("token", "interaction-token", out var token)
            .Observe("app_permissions (bit 12, Send TTS Messages, absent)", "app_permissions");
        scenario
            .Step("3.a1", "answer with tts true")
            .Rest(HttpMethod.Post, $"/interactions/{interaction}/{token}/callback", ProbeAuth.None)
            .Query("with_response", "true")
            .Json($$"""{"type": 4, "data": {"content": "probe ur210 tts", "tts": true} }""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("resource.message.tts", Json.Is(false))
                    .Or("sent as TTS", Expect.Status(200).WithBody("resource.message.tts", Json.Is(true)))
            );
        scenario
            .Step("3.a2", "a followup with tts true")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Json($$"""{"content": "probe ur210 followup tts", "tts": true}""")
            .Expect(
                Expect.Status(200).WithBody("tts", Json.Is(false)).Or("sent as TTS", Expect.Status(200).WithBody("tts", Json.Is(true)))
            );

        foreach (
            var (number, what) in new[]
            {
                ("3.b", "a button (callback 7) on a panel posted when the bot had the permission"),
                ("3.c", "the permission granted between the interaction and a followup"),
                ("3.d", "a DM of the bot, then a group DM"),
                ("3.e", "an application installed by the user only, invoker with then without MENTION_EVERYONE"),
                ("3.f", "an application installed without its bot user, @everyone holding both permissions"),
            }
        )
        {
            scenario.Step(number, what).NotAutomated(LiveMention + "the intended result is mention_everyone false; do it by hand");
        }
    }

    // Step 2, the tts part only: it needs no mention. The webhook of the operator goes first, while it is the only one of the channel.
    private static void WebhookTts(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel)
    {
        scenario
            .Step("2.0", "you create a webhook in the channel that denies the bot SEND_TTS_MESSAGES")
            .Human(
                $"in $G1, right-click the channel probe-ur210-tts-… > Edit Channel > Integrations > Webhooks > New Webhook (one only)",
                HumanCompletion.Event(Dispatch.Named("WEBHOOKS_UPDATE").Where("channel_id", Json.Is(channel))).On(bot)
            );
        scenario
            .Step("2.1", "read it")
            .Rest(HttpMethod.Get, $"/channels/{channel}/webhooks")
            .Capture("[0].id", out var theirs)
            .CaptureSecret("[0].token", "webhook-token", out var theirToken)
            .Expect(Expect.Status(200).WithBody("$", Json.CountAtMost(1)));
        var (own, ownToken) = Webhook(scenario, "2.2", "the bot creates a webhook there", channel);
        Execute(scenario, "2.a", "with tts true by the webhook of the bot, which has no SEND_TTS_MESSAGES", own, ownToken)
            .Expect(Tts(false).Or("sent as TTS", Tts(true)));
        Execute(scenario, "2.a1", "the same by your webhook", theirs, theirToken)
            .Expect(Tts(true).Or("filtered like the webhook of the bot", Tts(false)));

        var muted = Channel(
            scenario,
            "0.i",
            "text channel that denies the bot SEND_MESSAGES only",
            guild,
            $$"""{"name": "probe-ur210-muted-<run>", "type": 0, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": "2048"}]}"""
        );
        var (mute, muteToken) = Webhook(scenario, "2.3", "the bot creates a webhook there", muted);
        // 0.c succeeded only if the bot has SEND_TTS_MESSAGES (it denies it there): without it, a false here would say nothing.
        Execute(scenario, "2.b", "with tts true, SEND_TTS_MESSAGES granted and SEND_MESSAGES denied", mute, muteToken)
            .Needs(channel)
            .Expect(Tts(true).Or("filtered without SEND_MESSAGES", Tts(false)));

        scenario
            .Step("2.m", "the mentions of 2 (a, b, c), then d (bot kicked) and e (bot in timeout)")
            .NotAutomated(
                LiveMention
                    + "do the mentions by hand, and d and e with them: they cost a kick and a new authorization of the bot, or its timeout"
            );
    }

    private static (Ref Id, SecretRef Token) Webhook(ScenarioBuilder scenario, string number, string title, Ref channel)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/webhooks")
            .Json($$"""{"name": "probe-ur210-<run>"}""")
            .Capture("id", out var id, "webhook" + number.Replace(".", "", StringComparison.Ordinal))
            .CaptureSecret("token", "webhook-token", out var token, "token" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/webhooks/{id}")
            .Expect(Expect.Status(200));
        return (id, token);
    }

    private static StepBuilder Execute(ScenarioBuilder scenario, string number, string title, Ref webhook, SecretRef token) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{token}", ProbeAuth.None)
            .Query("wait", "true")
            .Json($$"""{"content": "probe ur210 webhook tts", "tts": true}""")
            .Observe("tts", "tts");

    private static RestExpectation Tts(bool value) => Expect.Status(200).WithBody("tts", Json.Is(value));

    // Step 4: op 4 into a full channel and without CONNECT. Returns the full channel, once $Operator sits in it.
    private static Ref OpFour(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        RawGatewayHandle connection,
        Ref guild,
        Ref operatorUser,
        Ref connect
    )
    {
        var full = Channel(
            scenario,
            "0.d",
            "voice channel of one place that denies the bot MOVE_MEMBERS",
            guild,
            $$"""{"name": "probe-ur210-full-<run>", "type": 2, "user_limit": 1, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": "16777216"}]}"""
        );
        var closed = Channel(
            scenario,
            "0.e",
            "voice channel where the role of the run denies CONNECT",
            guild,
            $$"""{"name": "probe-ur210-closed-<run>", "type": 2, "permission_overwrites": [{"id": {{connect}}, "type": 0, "deny": "1048576"}]}"""
        );
        scenario
            .Step("4.join", "you join the channel of one place")
            .Human(
                $"join the voice channel probe-ur210-full-… of $G1 with your own account, and stay until the run ends",
                HumanCompletion
                    .Event(Dispatch.Named(VoiceUpdate).Where("user_id", Json.Is(operatorUser)).Where("channel_id", Json.Is(full)))
                    .On(bot)
            )
            .Capture("channel_id", out var filled);
        scenario
            .Step("4.0", "identify a raw connection of the bot (GUILDS, GUILD_VOICE_STATES)")
            .Raw(connection, e => e.Open().ExpectOp(10).Send(Frames.Identify(TokenKind.Bot, WithVoice)).ExpectDispatch("READY"));

        var joinFull = Join(guild, full);
        scenario
            .Step("4.a", "op 4 into the full channel without MOVE_MEMBERS")
            .Needs(filled)
            .Raw(connection, e =>
                e.Send(joinFull).Expect(Frame.NoDispatch(VoiceUpdate, NoAnswer).Or("the bot joins anyway", Joined(scenario.Bot, full)))
            );
        Leave(scenario, "4.l1", connection, guild);
        scenario
            .Step("4.b", "delete the overwrite: the bot has MOVE_MEMBERS in the full channel")
            .Rest(HttpMethod.Delete, $"/channels/{full}/permissions/{scenario.Bot}")
            .Expect(Expect.Status(204));
        scenario
            .Step("4.c", "op 4 into the full channel with MOVE_MEMBERS")
            .Needs(filled)
            .Raw(connection, e => e.Send(Join(guild, full)).Expect(Joined(scenario.Bot, full)));
        Leave(scenario, "4.l2", connection, guild);

        scenario
            .Step("4.d", "give the bot the role that denies CONNECT (its cleanup, run first, takes it back)")
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{scenario.Bot}/roles/{connect}")
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{connect}")
            .Expect(Expect.Status(204));
        scenario
            .Step("4.e", "op 4 into a channel without CONNECT")
            .Raw(connection, e =>
                e.Send(Join(guild, closed))
                    .Expect(Frame.NoDispatch(VoiceUpdate, NoAnswer).Or("the bot joins anyway", Joined(scenario.Bot, closed)))
                    // The connection is still open: the request was ignored, not refused by a closing.
                    .Send(Frames.Heartbeat(null))
                    .ExpectOp(11)
            );
        Leave(scenario, "4.l3", connection, guild);
        scenario
            .Step("4.f", "take the role back")
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{connect}")
            .Expect(Expect.Status(204));
        scenario
            .Step("4.g", "control: the same op 4 with CONNECT")
            .Raw(connection, e => e.Send(Join(guild, closed)).Expect(Joined(scenario.Bot, closed)));
        Leave(scenario, "4.l4", connection, guild);
        // Read from the gesture: without the member who fills it, step 6 would move into an empty channel.
        return filled;
    }

    // Leaves voice; nothing comes back when the bot was in none.
    private static void Leave(ScenarioBuilder scenario, string number, RawGatewayHandle connection, Ref guild) =>
        scenario
            .Step(number, "leave voice (nothing happens if the bot is in none)")
            .Raw(connection, e =>
                e.Send(Frames.Targeting(4, $$"""{"guild_id": {{guild}}, "channel_id": null, "self_mute": false, "self_deaf": false}"""))
                    .Send(Frames.Heartbeat(null))
                    .ExpectOp(11)
            );

    // Step 6.
    private static void MoveIntoAFullChannel(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref second, Ref full)
    {
        var other = Channel(
            scenario,
            "0.f",
            "voice channel $Second waits in",
            guild,
            $$"""{"name": "probe-ur210-wait-<run>", "type": 2}"""
        );
        var there = Dispatch.Named(VoiceUpdate).Where("user_id", Json.Is(second));
        scenario
            .Step("6.join", "$Second joins another voice channel")
            .Human(
                $"with the account $Second, join the voice channel probe-ur210-wait-… of $G1",
                HumanCompletion.Event(there.Where("channel_id", Json.Is(other))).By(HumanActor.Second).On(bot)
            )
            .Capture("guild_id", out var waiting);
        scenario
            .Step("6", "move $Second into the full channel, the bot having MOVE_MEMBERS and CONNECT")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(waiting)
            .Json($$"""{"channel_id": {{full}} }""")
            .Expect(Expect.Status(200).Or("the channel is full", Expect.Status(403)).Or("refused", Expect.Status(400)))
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(there.Where("channel_id", Json.Is(full))));
    }

    // Step 5, bans.
    private static void Bans(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref botRole, ManualUndo unban)
    {
        var target = scenario.OptionalUser("OtherBot");
        scenario
            .Step("5.g", "guard: the bot has neither BAN_MEMBERS nor VIEW_AUDIT_LOG")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var blind)
            .Expect(NotGranted(botRole, guild, BanMembers | ViewAuditLog).Or("granted: the ban is not asked", Expect.Status(200)));
        scenario
            .Step("5.0", "guard: $OtherBot is a member of $G1")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{target}")
            .Needs(blind)
            .CaptureIfMatched("user.id", out var banned)
            .Expect(Expect.Status(200));
        scenario
            .Step("5.a", "you ban $OtherBot")
            .Human(
                $"in $G1, right-click the member $OtherBot > Ban, and confirm (Ban, not Kick)",
                HumanCompletion.Event(Dispatch.Named("GUILD_MEMBER_REMOVE").Where("user.id", Json.Is(banned))).AboutAccount(banned).On(bot)
            )
            .Capture("guild_id", out var removed)
            .Leaves(unban)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .Never("GUILD_BAN_ADD")
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("GUILD_BAN_ADD sent anyway", other => other.InOrder(Dispatch.Named("GUILD_BAN_ADD")))
            );
        scenario
            .Step("5.b", "you unban it")
            .Human(
                $"unban $OtherBot (Server Settings > Bans > Revoke Ban), then press Enter (type skip if you did not ban it)",
                HumanCompletion.Enter()
            )
            // Enter proves nothing: the entry to undo by hand stays listed. The scope is the guild read from the ban, so that the
            // window judges nothing when there was none.
            .ExpectDispatches(bot, window =>
                window
                    .Scope(removed)
                    .Never("GUILD_BAN_REMOVE")
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("GUILD_BAN_REMOVE sent anyway", other => other.InOrder(Dispatch.Named("GUILD_BAN_REMOVE")))
            );
        scenario
            .Step("5.t", "the bot in timeout while someone bans")
            .NotAutomated(
                "it needs Ban Members on the role of the bot, then its timeout and a second ban: three more gestures for one event; do it by hand"
            );
    }

    // Step 5, invites.
    private static void Invites(ScenarioBuilder scenario, GatewayHandle bot, Ref guild)
    {
        var quiet = Channel(
            scenario,
            "0.g",
            "text channel for an invite the bot may not manage",
            guild,
            $$"""{"name": "probe-ur210-quiet-<run>", "type": 0}"""
        );
        var managed = Channel(
            scenario,
            "0.h",
            "text channel for the control invite",
            guild,
            $$"""{"name": "probe-ur210-seen-<run>", "type": 0}"""
        );
        scenario
            .Step("5.c", "deny the bot MANAGE_CHANNELS in the first (its cleanup gives it back)")
            .Rest(HttpMethod.Put, $"/channels/{quiet}/permissions/{scenario.Bot}")
            .Json($$"""{"type": 1, "deny": "16"}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{quiet}/permissions/{scenario.Bot}")
            .Expect(Expect.Status(204));
        var unseen = Dispatch.Named("INVITE_CREATE").Where("channel_id", Json.Is(quiet));
        scenario
            .Step("5.d", "create an invite where the bot has no MANAGE_CHANNELS: no INVITE_CREATE")
            .Rest(HttpMethod.Post, $"/channels/{quiet}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .Never(unseen)
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
                    .Or("INVITE_CREATE sent anyway", other => other.InOrder(unseen))
            );
        scenario
            .Step("5.e", "control: create an invite where it has it")
            .Rest(HttpMethod.Post, $"/channels/{managed}/invites")
            .Json($$"""{"max_age": 300, "unique": true}""")
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window.Scope(guild).InOrder(Dispatch.Named("INVITE_CREATE").Where("channel_id", Json.Is(managed)))
            );
    }

    private static TargetingFrame Join(Ref guild, Ref channel) =>
        Frames.Targeting(4, $$"""{"guild_id": {{guild}}, "channel_id": {{channel}}, "self_mute": false, "self_deaf": false}""");

    private static FrameExpectation Joined(Ref bot, Ref channel) =>
        Frame.Dispatch(VoiceUpdate).Where("d.user_id", Json.Is(bot)).Where("d.channel_id", Json.Is(channel));

    private static Ref Channel(ScenarioBuilder scenario, string number, string title, Ref guild, ProbeJson body)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(body)
            .Capture("id", out var channel, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201));
        return channel;
    }
}
