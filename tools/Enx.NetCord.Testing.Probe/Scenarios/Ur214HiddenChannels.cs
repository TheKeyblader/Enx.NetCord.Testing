using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-214: what the Gateway tells a bot about the channels it does not see (ADR 0019, section 7). The bot takes the view from itself,
/// so it must always be able to take it back: <c>VIEW_CHANNEL</c> is only ever denied to temporary roles of the run, below the bot's
/// own, which it gives itself and removes with the guild permission <c>MANAGE_ROLES</c> alone. It is never denied to the bot, to its
/// role or to <c>@everyone</c>: a bot that does not see a channel can neither edit its overwrites nor delete it. The removals run
/// before the deletions of the channels, and deleting the roles (by the cleanup or by <c>sweep</c>) gives the view back too.
/// </summary>
internal sealed class Ur214HiddenChannels : IProbeScenario
{
    private const long Obfuscated = 1L << 17;
    private const long Ephemeral = 1L << 6;
    private const string Hidden = "___hidden___";
    private const string ChannelUpdate = "CHANNEL_UPDATE";
    private const string MessageCreate = "MESSAGE_CREATE";

    /// <inheritdoc />
    public string Id => "UR-214";

    /// <inheritdoc />
    public string Title => "Channels the bot does not see: what the Gateway sends";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway(
            "bot",
            GatewayIntents.Guilds
                | GatewayIntents.GuildMessages
                | GatewayIntents.GuildMessageReactions
                | GatewayIntents.GuildMessageTyping
                | GatewayIntents.GuildVoiceStates
                | GatewayIntents.GuildWebhooks
                | GatewayIntents.DirectMessages
        );
        var late = scenario.Gateway("late", GatewayIntents.Guilds);
        var run = new Run(
            scenario,
            bot,
            g1,
            scenario.User("Operator"),
            scenario.TempRole(g1, "ur214-a"),
            scenario.TempRole(g1, "ur214-b"),
            scenario.TempRole(g1, "ur214-c"),
            scenario.TempGuildCommand(g1, "ur214-say")
        );

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, messages, reactions, typing, voice states, webhooks, DMs)").Connect(bot);
        Guards(run);
        var channels = Channels(run);
        var witnesses = Witnesses(run, channels);

        var hidden = Hide(run, channels);
        ThirdParty(run, channels, witnesses);
        ConnectWhileHidden(run, late, channels);
        VoiceAndWebhook(run, channels, hidden);
        Interaction(run, channels, hidden);
        GiveBack(run, channels, witnesses, hidden);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 3, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 6, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, and WITH View Channels, Manage Channels, Manage Roles, Manage Webhooks, Send Messages, Read Message History, Pin Messages and Connect; $Operator owns or administers $G1, is in no voice channel, and may use its commands"
            )
        );
        scenario.CostsOf(
            Cost.Note(
                "if the run is killed after 1.a, the bot still holds roles of the run that hide its channels: run sweep twice (the first pass deletes the roles, the second sees and deletes the channels)"
            ),
            "1.a",
            "1.c",
            "1.d"
        );
        scenario.Deviation(
            "1 and 3: the bot takes the view from itself through temporary roles only, so the view comes back by removing a role, never by removing an overwrite (a bot cannot edit a channel it does not see): a by an overwrite written for a role it holds, b and the voice channel by giving it a role, the category by an overwrite on the category"
        );
        scenario.Deviation("1: GUILD_MEMBER_UPDATE of the bot is read without GUILD_MEMBERS, as the docs say it is always sent");
        scenario.Deviation("the steps are played in the order 0, 1, 2 (the gestures), 4, 5, 6, then 3 and the reads that prove 2");
        scenario.Deviation(
            "2: the third party is $Operator; what was done is read once the view is back (pins, deleted message), and the silence is judged from 2.act on those reads; a reaction, a pin or an edit sent while the typing is not is named by an alternative"
        );
        scenario.Deviation("5: the webhook is renamed through its token, which needs no permission in the channel");
        scenario.Deviation("6: the command is used in the channel b, so that nothing of 6 reaches the silence judged on the channel a");
    }

    private static void Guards(Run run)
    {
        var (scenario, _, guild, _, roleA, roleB, roleC, _) = run;
        var botRole = OwnRole(scenario, "0.a", guild);
        scenario
            .Step("0.b", "guard: the bot is no administrator")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .Expect(
                NotGranted(botRole, guild, Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be hidden", Expect.Status(200))
            )
            .Precondition();
        // Without this the bot could give itself a role it cannot take back.
        scenario
            .Step("0.c", "guard: the role of the bot is above the three roles of the run")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/roles")
            .Needs(botRole)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.RoleAbove(botRole, roleA))
                    .WithBody("$", Json.RoleAbove(botRole, roleB))
                    .WithBody("$", Json.RoleAbove(botRole, roleC))
            )
            .Precondition();
    }

    private static Hideable Channels(Run run)
    {
        var (scenario, _, guild, _, _, roleB, _, _) = run;
        var a = Channel(
            scenario,
            "0.d",
            "text channel a, with a topic, age restriction and slowmode",
            guild,
            $$"""{"name": "probe-ur214-a-<run>", "type": 0, "topic": "probe ur214 topic", "nsfw": true, "rate_limit_per_user": 30}""",
            Expect.Status(201)
        );
        var b = Channel(
            scenario,
            "0.e",
            "text channel b, which denies the second role of the run the view",
            guild,
            $$"""{"name": "probe-ur214-b-<run>", "type": 0, "permission_overwrites": [{"id": {{roleB}}, "type": 0, "deny": "1024"}]}""",
            Expect.Status(201).WithBody("permission_overwrites", Json.Item(roleB, "deny", Json.Is("1024")))
        );
        var voice = Channel(
            scenario,
            "0.f",
            "voice channel, which denies the second role of the run the view",
            guild,
            $$"""{"name": "probe-ur214-voice-<run>", "type": 2, "user_limit": 5, "permission_overwrites": [{"id": {{roleB}}, "type": 0, "deny": "1024"}]}""",
            Expect.Status(201).WithBody("permission_overwrites", Json.Item(roleB, "deny", Json.Is("1024")))
        );
        // Created first, so that its ID is the lowest: "categories last" and "by ID" then differ.
        var category = Channel(
            scenario,
            "0.g",
            "category",
            guild,
            $$"""{"name": "probe-ur214-cat-<run>", "type": 4}""",
            Expect.Status(201)
        );
        var d = Channel(
            scenario,
            "0.h",
            "channel d, synchronised with the category",
            guild,
            $$"""{"name": "probe-ur214-d-<run>", "type": 0, "parent_id": {{category}} }""",
            Expect.Status(201)
        );
        var e = Channel(
            scenario,
            "0.i",
            "channel e, synchronised with the category",
            guild,
            $$"""{"name": "probe-ur214-e-<run>", "type": 0, "parent_id": {{category}} }""",
            Expect.Status(201)
        );
        scenario
            .Step("0.j", "webhook in the channel b")
            .Rest(HttpMethod.Post, $"/channels/{b}/webhooks")
            .Json($$"""{"name": "probe-ur214-<run>"}""")
            .Capture("id", out var webhook)
            .CaptureSecret("token", "webhook-token", out var webhookToken)
            .Cleanup(HttpMethod.Delete, $"/webhooks/{webhook}")
            .Expect(Expect.Status(200));
        return new Hideable(a, b, voice, category, d, e, webhook, webhookToken);
    }

    // What the silence of step 2 must not be mistaken for: a bot that is not sent these events at all.
    private static Proofs Witnesses(Run run, Hideable channels)
    {
        var (scenario, bot, _, operatorUser, _, _, _, _) = run;
        var a = channels.A;
        scenario
            .Step("0.k", "control: the bot writes in the channel a, and is told")
            .Rest(HttpMethod.Post, $"/channels/{a}/messages")
            .Json($$"""{"content": "probe ur214 pinned by the bot"}""")
            .Capture("id", out var own)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window => window.Scope(a).InOrder(Dispatch.Named(MessageCreate).Where("channel_id", Json.Is(a))));
        scenario
            .Step("0.l", "the bot pins it: the channel gets a last pin and a last message")
            .Rest(HttpMethod.Put, $"/channels/{a}/messages/pins/{own}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => window.Scope(a).InOrder(Dispatch.Named("CHANNEL_PINS_UPDATE")));

        scenario
            .Step("0.m", "control: you start typing in the channel a")
            .Human(
                $"in $G1, open the channel probe-ur214-a-… and type a few words, by hand, WITHOUT sending them yet",
                HumanCompletion
                    .Event(Dispatch.Named("TYPING_START").Where("channel_id", Json.Is(a)).Where("user_id", Json.Is(operatorUser)))
                    .On(bot)
            )
            .Capture("channel_id", out var typing);
        scenario
            .Step("0.n", "control: you send it")
            .Human(
                $"now send that message in probe-ur214-a-… (you will delete it in a moment)",
                HumanCompletion
                    .Event(Dispatch.Named(MessageCreate).Where("channel_id", Json.Is(a)).Where("author.id", Json.Is(operatorUser)))
                    .On(bot)
            )
            .Capture("id", out var witness);
        return new Proofs(typing, witness);
    }

    // Step 1. Returns the proof that the bot holds the role that hides the channel b and the voice channel.
    private static Ref Hide(Run run, Hideable channels)
    {
        var (scenario, bot, guild, _, roleA, roleB, roleC, _) = run;
        var (a, b, voice, category, d, e, _, _) = channels;

        GiveRole(scenario, "1.a", "give the bot the first role of the run (nothing is hidden yet)", guild, roleA);
        scenario
            .Step("1.b", "by overwrite: deny that role the view of the channel a")
            .Rest(HttpMethod.Put, $"/channels/{a}/permissions/{roleA}")
            .Json($$"""{"type": 0, "deny": "1024"}""")
            .Expect(Expect.Status(204).Or("refused: the bot may not lock itself out", Expect.Status(403).Code(50013)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(a)
                    .InOrder(Masked(a))
                    .Never(Clear(a))
                    .Or("a clear update first, then the masked one", other => other.InOrder(Clear(a), Masked(a)))
                    .Or("nothing is sent when the view is lost", other => other.Never(ChannelUpdate))
            );

        GiveRole(scenario, "1.c", "by role: give the bot the role the channel b and the voice channel deny", guild, roleB)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild, b, voice)
                    .InOrder(MemberUpdate(scenario), Masked(b), Masked(voice))
                    .Or("the channels before the member", other => other.InOrder(Masked(b), Masked(voice), MemberUpdate(scenario)))
                    .Or("the voice channel first", other => other.InOrder(MemberUpdate(scenario), Masked(voice), Masked(b)))
                    .Or("nothing for the channels", other => other.InOrder(MemberUpdate(scenario)).Never(ChannelUpdate))
            );
        scenario
            .Step("1.c1", "guard: the bot holds the first two roles")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .CaptureIfMatched("user.id", out var holds)
            .Expect(Expect.Status(200).WithBody("roles", Json.Holds(roleA)).WithBody("roles", Json.Holds(roleB)));

        GiveRole(scenario, "1.d", "give the bot the third role of the run (nothing is hidden yet)", guild, roleC);
        scenario
            .Step("1.e", "on the category: deny that role the view of the category")
            .Rest(HttpMethod.Put, $"/channels/{category}/permissions/{roleC}")
            .Json($$"""{"type": 0, "deny": "1024"}""")
            .Expect(Expect.Status(204).Or("refused: the bot may not lock itself out", Expect.Status(403).Code(50013)))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(category, d, e)
                    .InOrder(Masked(category), Masked(d), Masked(e))
                    .Or("the category last", other => other.InOrder(Masked(d), Masked(e), Masked(category)))
                    .Or("the overwrite is not passed on to the channels of the category", other =>
                        other.InOrder(Clear(category)).Never(Masked(d), Masked(e))
                    )
                    .Or("nothing is sent when the view is lost", other => other.Never(ChannelUpdate))
            );
        return holds;
    }

    // Step 2, the gestures. Nothing is judged here: Enter proves nothing.
    private static void ThirdParty(Run run, Hideable channels, Proofs witnesses)
    {
        run.Scenario.Step("2.act", "you write, edit, react, pin and delete in the channel a, which the bot does not see")
            .Human(
                $"in probe-ur214-a-… of $G1: type by hand and send a NEW message, then edit it, add one 👍 reaction to it, pin it (right-click > Pin Message), and then delete the message you sent there before. Press Enter when all five are done",
                HumanCompletion.Enter()
            )
            .Needs(witnesses.Message);
    }

    // Step 4: the masked channels as GUILD_CREATE lists them.
    private static void ConnectWhileHidden(Run run, GatewayHandle late, Hideable channels)
    {
        var (scenario, _, guild, _, _, _, _, _) = run;
        var (a, b, voice, category, d, e, _, _) = channels;
        var created = Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(guild));
        var documented = created
            .Where("channels", Json.Item(a, "flags", Json.AnyBit(Obfuscated)))
            .Where("channels", Json.Item(a, "name", Json.Is(Hidden)))
            .Where("channels", Json.Item(a, "permission_overwrites[0].id", Json.Is(guild)))
            .Where("channels", Json.Item(a, "permission_overwrites[0].deny", Json.Is("1024")))
            .Where("channels", Json.Item(a, "permission_overwrites[1]", Json.Absent))
            .Where("channels", Json.Item(b, "name", Json.Is(Hidden)))
            .Where("channels", Json.Item(voice, "name", Json.Is(Hidden)))
            .Where("channels", Json.Item(category, "name", Json.Is(Hidden)))
            .Where("channels", Json.Item(d, "name", Json.Is(Hidden)))
            .Where("channels", Json.Item(d, "parent_id", Json.Is(category)))
            .Where("channels", Json.Item(e, "name", Json.Is(Hidden)));
        // What the fake assumes of the fields the docs do not name.
        var reduced = documented
            .Where("channels", Json.Item(a, "flags", Json.Is(Obfuscated)))
            .Where("channels", Json.Item(a, "topic", Json.AbsentOrNull))
            .Where("channels", Json.Item(a, "nsfw", Json.Is(false)))
            .Where("channels", Json.Item(a, "rate_limit_per_user", Json.Is(0)))
            .Where("channels", Json.Item(a, "last_message_id", Json.AbsentOrNull))
            .Where("channels", Json.Item(a, "last_pin_timestamp", Json.AbsentOrNull));
        scenario
            .Step("4", "connect a second client while the channels are hidden: GUILD_CREATE")
            .Connect(late)
            .ExpectDispatches(late, window =>
                window
                    .Scope(guild)
                    .InOrder(reduced)
                    .Or("masked as documented, other fields are not reduced as the fake does", other => other.InOrder(documented))
            );
        scenario.Step("4.disconnect", "close the second client").Disconnect(late);
    }

    // Step 5.
    private static void VoiceAndWebhook(Run run, Hideable channels, Ref hidden)
    {
        var (scenario, bot, guild, operatorUser, _, _, _, _) = run;
        var (_, b, voice, _, _, _, webhook, webhookToken) = channels;
        var joined = Dispatch.Named("VOICE_STATE_UPDATE").Where("user_id", Json.Is(operatorUser)).Where("channel_id", Json.Is(voice));
        scenario
            .Step("5.join", "you join the voice channel the bot does not see")
            .Human(
                $"with your own account, join the voice channel probe-ur214-voice-… of $G1, stay there, and press Enter",
                HumanCompletion.Enter()
            );
        scenario
            .Step("5.v", "read your voice state: you are in that channel")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/voice-states/{operatorUser}")
            .Needs(hidden)
            .CaptureIfMatched("channel_id", out var inVoice)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("channel_id", Json.Is(voice))
                    .Or(
                        "no voice state is read: you are not in the channel, or Discord does not give it for a channel the bot does not see",
                        Expect.Status(404)
                    )
                    .Or("refused for a channel the bot does not see", Expect.Status(403))
            );
        // Sent only once the join is proved: a join that was not made sends nothing either.
        scenario
            .Step("5.v2", "what came while you joined")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/voice-states/{operatorUser}")
            .Needs(hidden, inVoice)
            .Expect(Expect.Status(200))
            .ExpectDispatchesSince("5.join", bot, window =>
                window
                    .Scope(voice)
                    .InOrder(joined)
                    .Or("no VOICE_STATE_UPDATE for a channel the bot does not see", other => other.Never(joined))
            );
        var webhooks = Dispatch.Named("WEBHOOKS_UPDATE").Where("channel_id", Json.Is(b));
        scenario
            .Step("5.w", "rename the webhook of the channel b through its token")
            .Rest(HttpMethod.Patch, $"/webhooks/{webhook}/{webhookToken}", ProbeAuth.None)
            .Json($$"""{"name": "probe-ur214-renamed-<run>"}""")
            .Needs(hidden)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(b)
                    .InOrder(webhooks)
                    .Or("no WEBHOOKS_UPDATE for a channel the bot does not see", other => other.Never(webhooks))
            );
    }

    // Step 6.
    private static void Interaction(Run run, Hideable channels, Ref hidden)
    {
        var (scenario, bot, _, operatorUser, _, _, _, command) = run;
        var b = channels.B;
        var app = scenario.Application;
        var created = Dispatch.Named(MessageCreate).Where("channel_id", Json.Is(b));
        var ephemeral = created.Where("flags", Json.AnyBit(Ephemeral));
        var used = Dispatch.Named("INTERACTION_CREATE").Where("data.id", Json.Is(command)).Where("member.user.id", Json.Is(operatorUser));
        scenario
            .Step("6.a", "you use the command of the run in the channel b, which the bot does not see")
            .Human(
                $"in the channel probe-ur214-b-… of $G1, use the command /probe-ur214-say-…",
                HumanCompletion.Command(command).In(b).On(bot)
            )
            .Capture("id", out var interaction)
            .CaptureSecret("token", "interaction-token", out var token)
            .Observe("app_permissions there", "app_permissions");
        scenario
            .Step("6.b", "answer publicly: no MESSAGE_CREATE")
            .Rest(HttpMethod.Post, $"/interactions/{interaction}/{token}/callback", ProbeAuth.None)
            .Query("with_response", "true")
            .Json($$"""{"type": 4, "data": {"content": "probe ur214 public"} }""")
            .Needs(hidden)
            .Expect(Expect.Status(200).WithBody("resource.message.channel_id", Json.Is(b)))
            .ExpectDispatches(bot, window =>
                window.Scope(b).Never(created).Or("the public answer is sent to the bot", other => other.InOrder(created))
            );
        scenario
            .Step("6.c", "an ephemeral followup: MESSAGE_CREATE")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Json($$"""{"content": "probe ur214 ephemeral", "flags": 64}""")
            .Needs(hidden)
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(Ephemeral)))
            .ExpectDispatches(bot, window =>
                window.Scope(b).InOrder(ephemeral).Or("nothing for the ephemeral message either", other => other.Never(created))
            );
        scenario
            .Step("6.d", "read the answer: INTERACTION_CREATE had the channel in clear")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Needs(hidden)
            .Expect(Expect.Status(200))
            .ExpectDispatchesSince("6.a", bot, window =>
                window
                    .Scope(b)
                    .InOrder(used.Where("channel.flags", Json.NoBit(Obfuscated)).Observing("channel.flags"))
                    .Or("the channel is masked in the interaction", other =>
                        other.InOrder(used.Where("channel.flags", Json.AnyBit(Obfuscated)))
                    )
            );
    }

    // Step 3, and the reads that prove step 2.
    private static void GiveBack(Run run, Hideable channels, Proofs witnesses, Ref hidden)
    {
        var (scenario, bot, guild, operatorUser, roleA, roleB, roleC, _) = run;
        var (a, b, voice, category, d, e, _, _) = channels;

        TakeRole(scenario, "3.a", "give back the view of the channel a: take the first role back", guild, roleA)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild, a)
                    .InOrder(MemberUpdate(scenario), Clear(a))
                    .Or("the channel before the member", other => other.InOrder(Clear(a), MemberUpdate(scenario)))
                    .Or("no update of the channel", other => other.InOrder(MemberUpdate(scenario)).Never(ChannelUpdate))
            );

        scenario
            .Step("2.p", "read the pins of the channel a: your message was written, edited, reacted to and pinned")
            .Rest(HttpMethod.Get, $"/channels/{a}/messages/pins")
            .CaptureIfMatched("items[0].message.id", out var done)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("items[0].message.author.id", Json.Is(operatorUser))
                    .WithBody("items[0].message.edited_timestamp", Json.Present)
                    .WithBody("items[0].message.reactions[0].count", Json.Is(1))
                    .Or(
                        "the newest pin is the one of the bot: the gestures of 2.act were not made, or the pin did not take",
                        Expect.Status(200).WithBody("items[0].message.author.id", Json.Is(scenario.Bot))
                    )
            );
        // The bot could not read the channel while it was hidden: the overwrite that hid it is read now.
        scenario
            .Step("2.o", "read the channel a: the overwrite that hid it was written")
            .Rest(HttpMethod.Get, $"/channels/{a}")
            .CaptureIfMatched("id", out var overwritten)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(roleA, "deny", Json.Is("1024"))));
        var theirs = Dispatch.Named(MessageCreate).Where("channel_id", Json.Is(a)).Where("author.id", Json.Is(operatorUser));
        var edited = Dispatch.Named("MESSAGE_UPDATE").Where("channel_id", Json.Is(a)).Where("author.id", Json.Is(operatorUser));
        var reacted = Dispatch.Named("MESSAGE_REACTION_ADD").Where("channel_id", Json.Is(a)).Where("user_id", Json.Is(operatorUser));
        var deleted = Dispatch.Named("MESSAGE_DELETE").Where("id", Json.Is(witnesses.Message));
        var pinned = Dispatch.Named("CHANNEL_PINS_UPDATE").Where("channel_id", Json.Is(a));
        scenario
            .Step("2.v", "your first message is gone, and nothing of step 2 was sent")
            .Rest(HttpMethod.Get, $"/channels/{a}/messages/{witnesses.Message}")
            .Needs(done, hidden, overwritten)
            .Expect(Expect.Status(404).Code(10008))
            .ExpectDispatchesSince("2.act", bot, window =>
                window
                    .Scope(a)
                    .Never(theirs, edited, reacted, deleted, pinned)
                    .Or("the messages are sent", other => other.InOrder(theirs))
                    .Or("the edit is sent", other => other.InOrder(edited))
                    .Or("the reaction is sent", other => other.InOrder(reacted))
                    .Or("the deletion is sent", other => other.InOrder(deleted))
                    .Or("the pins update is sent", other => other.InOrder(pinned))
            );
        var typed = Dispatch.Named("TYPING_START").Where("channel_id", Json.Is(a)).Where("user_id", Json.Is(operatorUser));
        scenario
            .Step("2.t", "nor was TYPING_START, which 0.m showed for this channel while the bot saw it")
            .Rest(HttpMethod.Get, $"/channels/{a}")
            .Needs(done, hidden, overwritten, witnesses.Typing)
            .Expect(Expect.Status(200))
            .ExpectDispatchesSince("2.act", bot, window =>
                window.Scope(a).Never(typed).Or("TYPING_START is sent", other => other.InOrder(typed))
            );

        TakeRole(scenario, "3.b", "give back the view of the channel b and the voice channel", guild, roleB)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild, b, voice)
                    .InOrder(MemberUpdate(scenario), Clear(b), Clear(voice))
                    .Or("the voice channel first", other => other.InOrder(MemberUpdate(scenario), Clear(voice), Clear(b)))
                    .Or("no update of the channels", other => other.InOrder(MemberUpdate(scenario)).Never(ChannelUpdate))
            );
        TakeRole(scenario, "3.c", "give back the view of the category: the channels by ID, the category last", guild, roleC)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild, category, d, e)
                    .InOrder(MemberUpdate(scenario), Clear(d), Clear(e), Clear(category))
                    .Or("by ID, the category first", other => other.InOrder(MemberUpdate(scenario), Clear(category), Clear(d), Clear(e)))
                    .Or("no update of the category", other =>
                        other.InOrder(MemberUpdate(scenario), Clear(d), Clear(e)).Never(Clear(category))
                    )
                    .Or("no update of the channels", other => other.InOrder(MemberUpdate(scenario)).Never(ChannelUpdate))
            );
    }

    // The removal is registered with the grant, after the channels and the webhook: the cleanup takes the role back before it deletes.
    private static StepBuilder GiveRole(ScenarioBuilder scenario, string number, string title, Ref guild, Ref role) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Put, $"/guilds/{guild}/members/{scenario.Bot}/roles/{role}")
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{role}")
            .Expect(Expect.Status(204));

    private static StepBuilder TakeRole(ScenarioBuilder scenario, string number, string title, Ref guild, Ref role) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Delete, $"/guilds/{guild}/members/{scenario.Bot}/roles/{role}")
            .Expect(Expect.Status(204));

    private static DispatchMatcher Masked(Ref channel) =>
        Dispatch.Named(ChannelUpdate).Where("id", Json.Is(channel)).Where("flags", Json.AnyBit(Obfuscated));

    private static DispatchMatcher Clear(Ref channel) =>
        Dispatch.Named(ChannelUpdate).Where("id", Json.Is(channel)).Where("flags", Json.NoBit(Obfuscated));

    private static DispatchMatcher MemberUpdate(ScenarioBuilder scenario) =>
        Dispatch.Named("GUILD_MEMBER_UPDATE").Where("user.id", Json.Is(scenario.Bot));

    private static Ref Channel(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref guild,
        ProbeJson body,
        RestExpectation expectation
    )
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(body)
            .Capture("id", out var channel, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(expectation);
        return channel;
    }

    // What every part of the scenario reads.
    private sealed record Run(
        ScenarioBuilder Scenario,
        GatewayHandle Bot,
        Ref Guild,
        Ref Operator,
        Ref RoleA,
        Ref RoleB,
        Ref RoleC,
        Ref Command
    );

    private sealed record Hideable(Ref A, Ref B, Ref Voice, Ref Category, Ref D, Ref E, Ref Webhook, SecretRef WebhookToken);

    private sealed record Proofs(Ref Typing, Ref Message);
}
