using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-010, lot C: the conversion of a channel and the bounds by type (ADR 0013, § 1 and § 5). The main expectation of a step is what
/// Discord answered on 2026-12-10 (the "Réponse" of the point) in a guild that is Community and has <c>NEWS</c>, which <c>$G1</c> has
/// been since: a bot creates an announcement, a stage and a forum channel but no media channel (50024), a conversion keeps the
/// slowmode, a slowmode is applied to an announcement channel, the bounds are form errors and every accepted <c>PATCH</c> publishes a
/// <c>CHANNEL_UPDATE</c>. The named alternative "(current fake, before PAR-REST-02C)" is what the fake answers until it is aligned;
/// "guild without NEWS" is the answer of such a guild, observed by the first run and followed by the fake, which has no other.
/// Never observed: the message in a media channel (4, a channel the run cannot create: <c>Channels:Media</c>, optional) and the second
/// topic of a voice channel (6.d). What UR-004 already settles on <c>PATCH /channels/{channel_id}</c> (the type of a text channel, the
/// empty name, the creation of a type 14) is not asked again: steps 8.b and 8.c of the point are UR-004 12.a and 12.b, and 9.f is
/// UR-004 2.a. A channel whose creation can be refused is created with <c>CaptureIfCreated</c>: the steps that use it are then
/// inconclusive.
/// </summary>
internal sealed class Ur010ChannelBounds : IProbeScenario
{
    private const string TopicTooLong = "Must be 1024 or fewer in length.";
    private const string TopicOutOfRange = "Must be between 0 and 1024 in length.";
    private const string ChoicesTextOnly = "Value must be one of (0,).";
    private const string ChoicesWithNews = "Value must be one of (0, 5).";
    private const string WithoutNews = "guild without NEWS (the fake has no other)";

    /// <inheritdoc />
    public string Id => "UR-010";

    /// <inheritdoc />
    public string Title => "Lot C: conversion and bounds by type of channel";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var mediaChannel = scenario.OptionalChannel("Media");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds);

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1.
        var channel = scenario.TempTextChannel(g1, "ur010", replaces: "CH1");

        var longTopic = new string('t', 1025);

        scenario.Costs(
            Cost.Destructive(
                "creates, then deletes, up to seven channels of $G1: an announcement channel, a stage channel, a voice channel, a forum, a media channel (Discord refuses it) and a category, plus the temporary text channel; step 4 posts one message in $Media, your own channel, and deletes it if Discord accepts it; if Discord accepted it as a new post (a thread), that deletion would not reach it and would read as already gone: delete the post \"probe message <run>\" by hand (channel_id of the answer is observed); a partial rerun (--steps) needs 0: --steps 0,4,6 and not --steps 4,6"
            ),
            Cost.Quota("channels-create", 7, "no documented limit: Discord may rate-limit the creation of channels in a guild")
        );
        scenario.Deviation(
            "0.a and 0.b are the creations of § 9 (type 5, then type 13), made first because the steps 5, 6 and 9 need the channels: a guild without the NEWS and Community features refuses them, and the steps that use them are then inconclusive (named alternatives \"guild without …\")"
        );
        scenario.Deviation("0.c is the creation of the voice channel of 3, without a bitrate: its answer is the point's 3.c (64000)");
        scenario.Deviation(
            "0.d creates the forum that 2 and 7 use: it needs a Community guild, otherwise the steps that use it are inconclusive. 0.e asks for a media channel, which Discord refuses to a bot (50024)"
        );
        scenario.Deviation(
            "4: since a bot cannot create a media channel, the message goes to $Media, a media channel of $G1 created by hand (Channels:Media, optional: without it 4 is inconclusive and the rest runs); 4.0 is added: if $Media is not of type 16, the analysis discards 4"
        );
        scenario.Deviation(
            "1: $G1 is one guild, not two: the main expectation is the Community guild with NEWS it has been since 2026-12-10; a guild without NEWS is the named alternative"
        );
        scenario.Deviation(
            "1.a sets the slowmode first (the point starts from a channel in slowmode 30), 1.c reads it back, 1.d brings the channel back to a text channel whatever 1.b did"
        );
        scenario.Deviation("2.b: the topic of 1025 characters on a forum is sent on the forum of 0.d (4096 at most)");
        scenario.Deviation(
            "6.d is added: a second topic on the voice channel, because the one value observed at 6.b (\"x\") may have been refused for itself (\"a word that is not allowed\")"
        );
        scenario.Deviation(
            "8.b and 8.c of the point (an empty name, then a type 14, at the creation) are UR-004 12.a and 12.b: not repeated; 9.f (type 2 on a text channel) is UR-004 2.a"
        );
        scenario.Deviation(
            "9.c to 9.e are run last on the announcement channel of 0.a: 9.d turns it into a text channel; they are the cases the point puts in a Community guild"
        );
        scenario.Deviation("5.b: the point only says \"then PATCH this field\": the value sent is 5");
        scenario.Deviation(
            "7: the region of the voice channel is set to us-east before the null (7.d), as the point says \"after having set it\"; 7.f to 7.j and 7.m use the forum of 0.d"
        );
        scenario.Deviation("5.b and 6 read CHANNEL_UPDATE on the channel of the step only (scope), with the intent GUILDS");

        scenario.Step("0.connect", "connect the bot (GUILDS)").Connect(bot);

        // Step 0: the channels the other steps need.
        scenario
            .Step("0.a", "create an announcement channel (type 5), which needs NEWS (9, first creation)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur010-news-<run>", "type": 5}""")
            .CaptureIfCreated("id", out var news)
            .Cleanup(HttpMethod.Delete, $"/channels/{news}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(5)).Or("guild without the NEWS feature", Expect.Status(400)))
            .Observe("errors tree", "errors")
            .Observe("error message", "message");

        scenario
            .Step("0.b", "create a stage channel (type 13), which needs a Community guild (9, second creation)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur010-stage-<run>", "type": 13}""")
            .CaptureIfCreated("id", out var stage)
            .Cleanup(HttpMethod.Delete, $"/channels/{stage}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(13)).Or("guild without the Community feature", Expect.Status(400)))
            .Observe("errors tree", "errors")
            .Observe("error message", "message");

        scenario
            .Step("0.c", "create a voice channel without a bitrate (3.c): the default bitrate")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur010-voice-<run>", "type": 2}""")
            .Capture("id", out var voice)
            .Cleanup(HttpMethod.Delete, $"/channels/{voice}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)).WithBody("bitrate", Json.Is(64000)))
            .Observe("bitrate", "bitrate")
            .Observe("user_limit", "user_limit");

        scenario
            .Step("0.d", "create a forum channel (type 15, Community guild)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur010-forum-<run>", "type": 15}""")
            .CaptureIfCreated("id", out var forum)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)));

        scenario
            .Step("0.e", "create a media channel (type 16; refused to a bot even in a Community guild with NEWS)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur010-media-<run>", "type": 16}""")
            .CaptureIfCreated("id", out var createdMedia)
            .Cleanup(HttpMethod.Delete, $"/channels/{createdMedia}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50024)
                    .Or("the media channel is created (the fake creates it in any guild)", Expect.Status(201).WithBody("type", Json.Is(16)))
                    .Or("another refusal", Expect.Status(400))
            )
            .Observe("error message", "message");

        scenario
            .Step("0.f", "create a category")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur010-category-<run>", "type": 4}""")
            .Capture("id", out var category)
            .Cleanup(HttpMethod.Delete, $"/channels/{category}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        // Step 1: the conversion of a text channel in slowmode to an announcement channel (UR-004 13.a settles the type alone).
        scenario
            .Step("1.a", "put the text channel in slowmode 30")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"rate_limit_per_user": 30}""")
            .Expect(Expect.Status(200).WithBody("rate_limit_per_user", Json.Is(30)));

        scenario
            .Step("1.b", "turn the text channel in slowmode into an announcement channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 5}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(5))
                    .WithBody("rate_limit_per_user", Json.Is(30))
                    .Or(WithoutNews, Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly))
                    .Or(
                        CurrentFakeUntil("converted, the slowmode dropped", "PAR-REST-02C"),
                        Expect.Status(200).WithBody("type", Json.Is(5)).WithBody("rate_limit_per_user", Json.Is(0))
                    )
                    .Or(
                        "converted, the slowmode absent",
                        Expect.Status(200).WithBody("type", Json.Is(5)).WithBody("rate_limit_per_user", Json.Absent)
                    )
            )
            .Observe("channel after the request", "$");

        scenario
            .Step("1.c", "read the channel: the conversion kept the slowmode")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(5))
                    .WithBody("rate_limit_per_user", Json.Is(30))
                    .Or(WithoutNews, Expect.Status(200).WithBody("type", Json.Is(0)).WithBody("rate_limit_per_user", Json.Is(30)))
                    .Or("converted: the slowmode was reset", Expect.Status(200).WithBody("type", Json.Is(5)))
            );

        scenario
            .Step("1.d", "turn the channel back into a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 0}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(0))
                    .WithBody("rate_limit_per_user", Json.Is(30))
                    .Or("the slowmode is gone", Expect.Status(200).WithBody("type", Json.Is(0)))
            );

        // Step 2: the topic of 1025 characters.
        scenario
            .Step("2.a", "topic of 1025 characters on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral(new JsonObject { ["topic"] = longTopic }.ToJsonString()))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("topic", "BASE_TYPE_MAX_LENGTH", TopicTooLong)
                    .Or(
                        CurrentFakeUntil("a length out of range", "PAR-REST-02C"),
                        Expect.Status(400).Code(50035).FieldError("topic", "BASE_TYPE_BAD_LENGTH", TopicOutOfRange)
                    )
                    .Or("another error on topic", Expect.Status(400).Code(50035).FieldErrorPresent("topic"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("2.b", "topic of 1025 characters on a forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json(ProbeJson.FromLiteral(new JsonObject { ["topic"] = longTopic }.ToJsonString()))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(forum))
                    .Or("refused like a text channel", Expect.Status(400).Code(50035).FieldErrorPresent("topic"))
            )
            .Observe("errors tree", "errors");

        // Step 3: the bounds of a voice channel.
        scenario
            .Step("3.a", "user_limit of 100 on a voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"user_limit": 100}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("user_limit", "NUMBER_TYPE_MAX", "int value should be less than or equal to 99.")
                    .Or("same code, another message", Expect.Status(400).Code(50035).FieldError("user_limit", "NUMBER_TYPE_MAX"))
                    .Or("another code on user_limit", Expect.Status(400).Code(50035).FieldErrorPresent("user_limit"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("3.b", "bitrate of 500000 on a voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"bitrate": 500000}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("bitrate", "NUMBER_TYPE_MAX", "int32 value should be less than or equal to 96000.")
                    .Or(CurrentFakeUntil("the bitrate has its own code", "PAR-REST-02C"), Expect.Status(400).Code(30052))
                    .Or("another error on bitrate", Expect.Status(400).Code(50035).FieldErrorPresent("bitrate"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error message", "message")
            .Observe("errors tree", "errors");

        // Step 4: a message in a media channel, which a human creates (never observed, UR-108).
        // A forum configured by mistake answers 50008 too: 4.0 says what $Media is. No precondition: the steps after 4 do not depend on $Media.
        scenario
            .Step("4.0", "read $Media: a media channel (type 16), otherwise 4 says nothing")
            .Rest(HttpMethod.Get, $"/channels/{mediaChannel}")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(16)).Or("$Media is not a media channel", Expect.Status(200)))
            .Observe("type of $Media", "type");

        scenario
            .Step("4", "send a message in the media channel $Media (inconclusive without Channels:Media)")
            .Rest(HttpMethod.Post, $"/channels/{mediaChannel}/messages")
            .Json($$"""{"content": "probe message <run>"}""")
            .CaptureIfCreated("id", out var message)
            .Cleanup(HttpMethod.Delete, $"/channels/{mediaChannel}/messages/{message}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50008)
                    .Or("a post needs a thread (the text of the point)", Expect.Status(400).Code(40058))
                    .Or("another code for a channel that takes no message", Expect.Status(400).Code(50024))
                    .Or("accepted", Expect.Status(200))
            )
            // A message accepted as a new post lives in a thread, not in $Media: its channel_id tells.
            .Observe("channel of the message", "channel_id")
            .Observe("error message", "message");

        // Step 5: the thread defaults of an announcement channel.
        scenario
            .Step("5.a", "read the announcement channel: default_thread_rate_limit_per_user")
            .Rest(HttpMethod.Get, $"/channels/{news}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("default_thread_rate_limit_per_user", Json.Absent)
                    .Or(
                        CurrentFakeUntil("the field is present", "PAR-REST-02C"),
                        Expect.Status(200).WithBody("default_thread_rate_limit_per_user", Json.Present)
                    )
            )
            .Observe("default_thread_rate_limit_per_user", "default_thread_rate_limit_per_user");

        scenario
            .Step("5.b", "PATCH default_thread_rate_limit_per_user of the announcement channel")
            .Rest(HttpMethod.Patch, $"/channels/{news}")
            .Json($$"""{"default_thread_rate_limit_per_user": 5}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("default_thread_rate_limit_per_user", Json.Is(5))
                    .Or("the field is ignored", Expect.Status(200).WithBody("default_thread_rate_limit_per_user", Json.Is(0)))
                    .Or("the field is refused", Expect.Status(400).Code(50035))
            )
            .ExpectDispatches(bot, window =>
                window.Scope(news).InOrder(Updated(news)).Or("no CHANNEL_UPDATE", other => other.Never("CHANNEL_UPDATE"))
            )
            .Observe("default_thread_rate_limit_per_user", "default_thread_rate_limit_per_user");

        // Step 6: fields the type has no use for, or had none for the fake.
        scenario
            .Step("6.a", "rate_limit_per_user on an announcement channel")
            .Rest(HttpMethod.Patch, $"/channels/{news}")
            .Json($$"""{"rate_limit_per_user": 5}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("rate_limit_per_user", Json.Is(5))
                    .Or(
                        CurrentFakeUntil("the field is ignored", "PAR-REST-02C"),
                        Expect.Status(200).WithBody("rate_limit_per_user", Json.Is(0))
                    )
                    .Or("refused", Expect.Status(400).Code(50035))
            )
            .ExpectDispatches(bot, window =>
                window
                    .Scope(news)
                    .InOrder(Updated(news).Where("rate_limit_per_user", Json.Is(5)))
                    .Or(CurrentFakeUntil("no CHANNEL_UPDATE", "PAR-REST-02C"), other => other.Never("CHANNEL_UPDATE"))
            );

        scenario
            .Step("6.b", "topic on a voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"topic": "x"}""")
            .Expect(VoiceTopic("x"))
            .ExpectDispatches(bot, window =>
                window.Scope(voice).Never("CHANNEL_UPDATE").Or("an update is published", other => other.InOrder(Updated(voice)))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("6.c", "nsfw on a category")
            .Rest(HttpMethod.Patch, $"/channels/{category}")
            .Json($$"""{"nsfw": true}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("nsfw", Json.AbsentOrNull)
                    .Or("nsfw false", Expect.Status(200).WithBody("nsfw", Json.Is(false)))
                    .Or("the flag is applied", Expect.Status(200).WithBody("nsfw", Json.Is(true)))
                    .Or("refused", Expect.Status(400).Code(50035))
            )
            .ExpectDispatches(bot, window =>
                window
                    .Scope(category)
                    .InOrder(Updated(category))
                    .Or(CurrentFakeUntil("no CHANNEL_UPDATE without a change", "PAR-REST-02C"), other => other.Never("CHANNEL_UPDATE"))
            );

        scenario
            .Step("6.d", "a second topic on the voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"topic": "weekly meeting"}""")
            .Expect(VoiceTopic("weekly meeting"))
            .ExpectDispatches(bot, window =>
                window.Scope(voice).Never("CHANNEL_UPDATE").Or("an update is published", other => other.InOrder(Updated(voice)))
            )
            .Observe("errors tree", "errors");

        // Step 7: null, and the refusals the first steps did not cover.
        scenario
            .Step("7.a", "bitrate null on a voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"bitrate": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("bitrate", Json.Is(64000))
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("bitrate"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("7.b", "user_limit null on a voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"user_limit": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user_limit", Json.Is(0))
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("user_limit"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("7.c", "video_quality_mode null on a voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"video_quality_mode": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(voice))
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("video_quality_mode"))
            )
            .Observe("video_quality_mode", "video_quality_mode")
            .Observe("errors tree", "errors");

        scenario
            .Step("7.d", "set the region of the voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"rtc_region": "us-east"}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("rtc_region", Json.Is("us-east"))
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("rtc_region"))
            );

        scenario
            .Step("7.e", "rtc_region null on a voice channel")
            .Rest(HttpMethod.Patch, $"/channels/{voice}")
            .Json($$"""{"rtc_region": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("rtc_region", Json.Null)
                    .Or("the region is kept", Expect.Status(200).WithBody("rtc_region", Json.Is("us-east")))
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("rtc_region"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("7.f", "default_sort_order null on a forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"default_sort_order": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("default_sort_order", Json.Null)
                    .Or("the field is dropped", Expect.Status(200).WithBody("default_sort_order", Json.Absent))
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("default_sort_order"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("7.g", "default_forum_layout null on a forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"default_forum_layout": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("default_forum_layout", Json.Is(0))
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("default_forum_layout"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("7.h", "default_tag_setting that is not a setting, on a forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"default_tag_setting": "x"}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("default_tag_setting", "ENUM_TYPE_COERCE")
                    .Or(
                        CurrentFakeUntil("a list of choices", "PAR-REST-02C"),
                        Expect.Status(400).Code(50035).FieldError("default_tag_setting", "BASE_TYPE_CHOICES")
                    )
                    .Or("another code on default_tag_setting", Expect.Status(400).Code(50035).FieldErrorPresent("default_tag_setting"))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("7.i", "available_tags with a tag, on a forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"available_tags": [{"name": "t"}]}""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(forum)).Or("refused", Expect.Status(400).Code(50035)))
            .Observe("available_tags", "available_tags[0].name")
            .Observe("errors tree", "errors");

        scenario
            .Step("7.j", "flags 2 on a forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"flags": 2}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("flags", Json.Is(0))
                    .Or("the flag is applied", Expect.Status(200).WithBody("flags", Json.Is(2)))
                    .Or("refused", Expect.Status(400).Code(50035))
            )
            .Observe("flags", "flags")
            .Observe("errors tree", "errors");

        scenario
            .Step("7.k", "type 14 on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"type": 14}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews)
                    .Or(WithoutNews, Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly))
                    .Or("the type is outside the enumeration", Expect.Status(400).Code(50035).FieldError("type", "ENUM_TYPE_COERCE"))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("7.l", "default_thread_rate_limit_per_user null on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json($$"""{"default_thread_rate_limit_per_user": null}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("default_thread_rate_limit_per_user", Json.Absent)
                    .Or(
                        CurrentFakeUntil("the field is present", "PAR-REST-02C"),
                        Expect.Status(200).WithBody("default_thread_rate_limit_per_user", Json.Present)
                    )
                    .Or("refused", Expect.Status(400).Code(50035).FieldErrorPresent("default_thread_rate_limit_per_user"))
            )
            .Observe("errors tree", "errors");

        scenario
            .Step("7.m", "type 16 on a forum")
            .Rest(HttpMethod.Patch, $"/channels/{forum}")
            .Json($$"""{"type": 16}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "CHANNEL_TYPE_CHANGE_INVALID")
                    .Or("the list of what the forum may be", Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES"))
                    .Or("the forum is converted", Expect.Status(200).WithBody("type", Json.Is(16)))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        // Step 8: the order of the checks (amendment 05C, E9): Discord judges the length of the topic with the form.
        scenario
            .Step("8.a", "topic of 1025 characters and slowmode -1 on a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(ProbeJson.FromLiteral(new JsonObject { ["topic"] = longTopic, ["rate_limit_per_user"] = -1 }.ToJsonString()))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN")
                    .FieldError("topic", "BASE_TYPE_MAX_LENGTH")
                    .Or(
                        CurrentFakeUntil("the topic is judged after the form", "PAR-REST-02C"),
                        Expect
                            .Status(400)
                            .Code(50035)
                            .FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN")
                            .WithBody("errors.topic", Json.Absent)
                    )
                    .Or(
                        "another error on the topic, gathered with the form",
                        Expect.Status(400).Code(50035).FieldError("rate_limit_per_user", "NUMBER_TYPE_MIN").FieldErrorPresent("topic")
                    )
            )
            .Observe("errors tree", "errors");

        // Step 9: the announcement channel in a guild with NEWS (E18, UR-067); the creation is 0.a.
        scenario
            .Step("9.c", "type 2 on an announcement channel")
            .Rest(HttpMethod.Patch, $"/channels/{news}")
            .Json($$"""{"type": 2}""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("type", "BASE_TYPE_CHOICES", ChoicesWithNews)
                    .Or(
                        "the list without the conversion",
                        Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly)
                    )
                    .Or("another code on type", Expect.Status(400).Code(50035).FieldErrorPresent("type"))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario
            .Step("9.d", "turn the announcement channel into a text channel")
            .Rest(HttpMethod.Patch, $"/channels/{news}")
            .Json($$"""{"type": 0}""")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(0)));

        scenario
            .Step("9.e", "turn it back into an announcement channel")
            .Rest(HttpMethod.Patch, $"/channels/{news}")
            .Json($$"""{"type": 5}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(5))
                    .Or(WithoutNews, Expect.Status(400).Code(50035).FieldError("type", "BASE_TYPE_CHOICES", ChoicesTextOnly))
            )
            .Observe("type error message", "errors.type._errors[0].message");

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    // Observed with one value only ("x"): the fake ignores a topic on a voice channel.
    private static RestExpectation VoiceTopic(string topic) =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldError("topic", "CHANNEL_TOPIC_INVALID")
            .Or(CurrentFakeUntil("the topic is ignored", "PAR-REST-02C"), Expect.Status(200).WithBody("topic", Json.AbsentOrNull))
            .Or("the topic is applied", Expect.Status(200).WithBody("topic", Json.Is(topic)))
            .Or("another error on topic", Expect.Status(400).Code(50035).FieldErrorPresent("topic"));

    private static DispatchMatcher Updated(Ref channel) => Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(channel));
}
