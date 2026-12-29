using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-213: the refusals that depend on what a message carries (hypotheses HM5 to HM9 of <c>rest-validation.md</c>). The bot takes
/// nothing from its roles: each permission is denied to it by an overwrite for the bot itself on a temporary channel, which it can
/// delete whatever these overwrites deny (none of them hides the channel or takes <c>MANAGE_CHANNELS</c> or <c>MANAGE_ROLES</c>).
/// </summary>
internal sealed class Ur213MessagePermissions : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-213";

    /// <inheritdoc />
    public string Title => "Permissions: refusals that depend on the content of a message";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var open = scenario.TempTextChannel(g1, "ur213", replaces: "CH1");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);

        var botRole = OwnRole(scenario, "0.a", g1);
        scenario
            .Step("0.b", "guard: the bot is no administrator")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var limited)
            .Expect(
                NotGranted(botRole, g1, Administrator)
                    .Or("the bot or @everyone has Administrator: nothing would be refused", Expect.Status(200))
            )
            .Precondition();

        // Step 6 of the point is read here, on $G1: see the deviation.
        scenario
            .Step("6", "read @everyone of $G1: its permissions hold neither SEND_POLLS nor SEND_VOICE_MESSAGES in the fake")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.RoleWithout(g1, SendPolls | SendVoiceMessages))
                    .Or("@everyone holds SEND_POLLS or SEND_VOICE_MESSAGES", Expect.Status(200))
            )
            .Observe("roles of $G1 (their permissions)", "$");

        var content = Channel(
            scenario,
            "0.c",
            "text channel that denies the bot EMBED_LINKS, ATTACH_FILES, SEND_POLLS, SEND_VOICE_MESSAGES and SEND_TTS_MESSAGES",
            g1,
            $$"""{"name": "probe-ur213-content-<run>", "type": 0, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": {{new PermissionMask(
                EmbedLinks | AttachFiles | SendPolls | SendVoiceMessages | SendTtsMessages
            )}}}]}""",
            limited
        );
        var voiceOnly = Channel(
            scenario,
            "0.d",
            "text channel that denies the bot SEND_VOICE_MESSAGES only",
            g1,
            $$"""{"name": "probe-ur213-voice-<run>", "type": 0, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": {{new PermissionMask(
                SendVoiceMessages
            )}}}]}""",
            limited
        );

        Contents(scenario, content, voiceOnly, open);
        History(scenario, g1, limited);
        Edits(scenario, bot, g1, content, operatorUser, limited);

        scenario
            .Step("7", "without SEND_MESSAGES but with MENTION_EVERYONE, edit a message of the bot to add @everyone")
            .NotAutomated(
                "it writes a live @everyone, which the tool never sends (ADR 0015, amendment 15F) and an inert form proves nothing: the intended result is 200 with mention_everyone true; do it by hand"
            );

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 5, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, and WITH (by its role or @everyone) View Channels, Manage Channels, Manage Roles, Send Messages, Manage Messages, Embed Links, Attach Files, Read Message History, Send TTS Messages, Send Voice Messages and Create Polls: a bot can only deny in an overwrite what it has; $Operator can write in a new channel of $G1"
            )
        );
        scenario.Deviation(
            "1, 2: every permission is denied by an overwrite for the bot itself on temporary channels, never removed from its role"
        );
        scenario.Deviation(
            "1.0 is added: a voice message where nothing is denied, the control that shows the form of the two refused ones is valid"
        );
        scenario.Deviation("5 is played before 3 and 4; 5.0 is added: the message the reply and the forward cite");
        scenario.Deviation(
            "3.c is added: an embed added where SEND_MESSAGES alone is denied by name, to see whether the implicit denial of EMBED_LINKS holds for an edit"
        );
        scenario.Deviation(
            "6: @everyone is that of $G1, not of a new guild (the bot cannot create one): the result counts only if nobody changed its permissions since $G1 was created; else read a new guild by hand"
        );
    }

    private static Ref Channel(ScenarioBuilder scenario, string number, string title, Ref guild, ProbeJson body, Ref limited)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Needs(limited)
            .Json(body)
            .Capture("id", out var channel, "channel" + number.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201));
        return channel;
    }

    private static void Contents(ScenarioBuilder scenario, Ref content, Ref voiceOnly, Ref open)
    {
        VoiceStep(scenario, "1.0", "control: a voice message where nothing is denied", open)
            .Expect(Expect.Status(200))
            .Observe("flags", "flags");

        scenario
            .Step("1.a", "send an embed without EMBED_LINKS")
            .Rest(HttpMethod.Post, $"/channels/{content}/messages")
            .Json($$"""{"embeds": [{"title": "probe ur213"}]}""")
            .Expect(Refused(50013).Or("sent", Expect.Status(200)));
        scenario
            .Step("1.b", "send a file without ATTACH_FILES")
            .Rest(HttpMethod.Post, $"/channels/{content}/messages")
            .Json($$"""{"content": "probe ur213 file"}""")
            .Files(ProbeFile.Text("probe.txt", "probe"))
            .Expect(Refused(50013).Or("sent", Expect.Status(200)));
        scenario
            .Step("1.c", "send a poll without SEND_POLLS")
            .Rest(HttpMethod.Post, $"/channels/{content}/messages")
            .Json(
                $$$"""{"poll": {"question": {"text": "probe ur213"}, "answers": [{"poll_media": {"text": "a"} }, {"poll_media": {"text": "b"} } ], "duration": 1} }"""
            )
            .Expect(Refused(50013).Or("sent", Expect.Status(200)));
        VoiceStep(scenario, "1.d", "a voice message without SEND_VOICE_MESSAGES, with ATTACH_FILES", voiceOnly)
            .Expect(Refused(50173).Or("the plain missing permission", Refused(50013)).Or("sent", Expect.Status(200)))
            .Observe("error message", "message");
        VoiceStep(scenario, "1.e", "a voice message without SEND_VOICE_MESSAGES nor ATTACH_FILES", content)
            .Expect(Refused(50013).Or("the code of a voice message", Refused(50173)).Or("sent", Expect.Status(200)))
            .Observe("error message", "message");

        scenario
            .Step("2", "send with tts true without SEND_TTS_MESSAGES")
            .Rest(HttpMethod.Post, $"/channels/{content}/messages")
            .Json($$"""{"content": "probe ur213 tts", "tts": true}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("tts", Json.Is(false))
                    .Or("sent as a TTS message", Expect.Status(200).WithBody("tts", Json.Is(true)))
                    .Or("refused", Refused(50013))
            );
    }

    private static StepBuilder VoiceStep(ScenarioBuilder scenario, string number, string title, Ref channel) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$$"""{"flags": 8192, "attachments": [{"id": 0, "filename": "voice-message.ogg", "duration_secs": 1, "waveform": "AAAAAAAA"} ] }"""
            )
            .Files(ProbeFile.Binary("voice-message.ogg", "audio/ogg", GeneratedAudio.SilentOggOpus()));

    // The channel denies READ_MESSAGE_HISTORY from its creation: posting a message there needs no history.
    private static void History(ScenarioBuilder scenario, Ref guild, Ref limited)
    {
        var blind = Channel(
            scenario,
            "0.e",
            "text channel that denies the bot READ_MESSAGE_HISTORY",
            guild,
            $$"""{"name": "probe-ur213-history-<run>", "type": 0, "permission_overwrites": [{"id": {{scenario.Bot}}, "type": 1, "deny": {{new PermissionMask(
                ReadMessageHistory
            )}}}]}""",
            limited
        );
        scenario
            .Step("5.0", "a message of the bot there")
            .Rest(HttpMethod.Post, $"/channels/{blind}/messages")
            .Json($$"""{"content": "probe ur213 cited"}""")
            .Capture("id", out var cited)
            .Expect(Expect.Status(200));
        scenario
            .Step("5.a", "reply to it without READ_MESSAGE_HISTORY")
            .Rest(HttpMethod.Post, $"/channels/{blind}/messages")
            .Json($$$"""{"content": "probe ur213 reply", "message_reference": {"message_id": {{{cited}}} } }""")
            .Expect(
                Refused(160002)
                    .Or("another status", Expect.Status(400).Code(160002))
                    .Or("the plain missing permission", Refused(50013))
                    .Or("sent", Expect.Status(200))
            )
            .Observe("error message", "message");
        scenario
            .Step("5.b", "forward it without READ_MESSAGE_HISTORY")
            .Rest(HttpMethod.Post, $"/channels/{blind}/messages")
            .Json($$$"""{"message_reference": {"type": 1, "message_id": {{{cited}}}, "channel_id": {{{blind}}} } }""")
            .Expect(
                Expect
                    .Status(200)
                    .Or("refused for the history", Refused(160009))
                    .Or("the same code with another status", Expect.Status(400).Code(160009))
                    .Or("the code of the reply", Refused(160002))
                    .Or("the plain missing permission", Refused(50013))
            )
            .Observe("error message", "message");
    }

    // The channel is created open, the message posted, then SEND_MESSAGES and MANAGE_MESSAGES are denied.
    private static void Edits(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref content, Ref operatorUser, Ref limited)
    {
        var muted = Channel(
            scenario,
            "0.f",
            "text channel for the edits",
            guild,
            $$"""{"name": "probe-ur213-edits-<run>", "type": 0}""",
            limited
        );
        scenario
            .Step("0.g", "a message of the bot there, before anything is denied")
            .Rest(HttpMethod.Post, $"/channels/{muted}/messages")
            .Json($$"""{"content": "probe ur213 edit me"}""")
            .Capture("id", out var mine)
            .Expect(Expect.Status(200));
        scenario
            .Step("0.h", "a message of the bot in the channel that denies EMBED_LINKS")
            .Rest(HttpMethod.Post, $"/channels/{content}/messages")
            .Json($$"""{"content": "probe ur213 no embed"}""")
            .Capture("id", out var plain)
            .Expect(Expect.Status(200));
        scenario
            .Step("0.i", "deny the bot SEND_MESSAGES and MANAGE_MESSAGES in the channel of the edits")
            .Rest(HttpMethod.Put, $"/channels/{muted}/permissions/{scenario.Bot}")
            .Needs(limited)
            .Json($$"""{"type": 1, "deny": {{new PermissionMask(SendMessages | ManageMessages)}}}""")
            .Expect(Expect.Status(204));
        scenario
            .Step("0.j", "guard: the channel of the edits holds that overwrite")
            .Rest(HttpMethod.Get, $"/channels/{muted}")
            .CaptureIfMatched("id", out var denied)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(scenario.Bot, "deny", Json.Is("10240"))));

        scenario
            .Step("3.a", "without SEND_MESSAGES, edit the text of a message of the bot")
            .Rest(HttpMethod.Patch, $"/channels/{muted}/messages/{mine}")
            .Needs(denied)
            .Json($$"""{"content": "probe ur213 edited"}""")
            .Expect(Expect.Status(200).Or("refused", Refused(50013)));
        scenario
            .Step("3.b", "without EMBED_LINKS, add an embed to a message of the bot")
            .Rest(HttpMethod.Patch, $"/channels/{content}/messages/{plain}")
            .Json($$"""{"embeds": [{"title": "probe ur213"}]}""")
            .Expect(Refused(50013).Or("added", Expect.Status(200)));
        scenario
            .Step("3.c", "without SEND_MESSAGES (EMBED_LINKS not denied by name), add an embed to a message of the bot")
            .Rest(HttpMethod.Patch, $"/channels/{muted}/messages/{mine}")
            .Needs(denied)
            .Json($$"""{"embeds": [{"title": "probe ur213"}]}""")
            .Expect(Refused(50013).Or("added: no implicit denial on an edit", Expect.Status(200)));

        scenario
            .Step("4.a", "you write a message in the channel of the edits")
            .Human(
                $"in the channel probe-ur213-edits-…, write the message: probe (anything short, without any mention)",
                HumanCompletion
                    .Event(Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(muted)).Where("author.id", Json.Is(operatorUser)))
                    .On(bot)
            )
            .Capture("id", out var theirs);
        scenario
            .Step("4.b", "PATCH your message with {} without MANAGE_MESSAGES")
            .Rest(HttpMethod.Patch, $"/channels/{muted}/messages/{theirs}")
            .Needs(denied)
            .Json($$"""{}""")
            .Expect(Refused(50013).Or("accepted", Expect.Status(200)).Or("the author is judged first", Refused(50005)))
            .Observe("error message", "message");
    }

    private static RestExpectation Refused(int code) => Expect.Status(403).Code(code);
}
