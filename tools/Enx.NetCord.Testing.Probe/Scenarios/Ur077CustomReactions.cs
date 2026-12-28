using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-077: reactions with a custom emoji. The run creates its own emojis in <c>$G1</c> and in the application, reacts with them,
/// reads the three reaction events for a still, an animated and a deleted emoji, and fills a message to tell <c>10014</c> from
/// <c>30010</c>. The expectations are what the fake does (M4-REST-04A, M3-03E), none of them observed yet.
/// </summary>
internal sealed class Ur077CustomReactions : IProbeScenario
{
    private const string Add = "MESSAGE_REACTION_ADD";
    private const string Remove = "MESSAGE_REACTION_REMOVE";
    private const string RemoveEmoji = "MESSAGE_REACTION_REMOVE_EMOJI";

    // The twenty distinct emoji that fill the message of step 7, then the 21st of the control.
    private static readonly string[] Fillers =
    [
        "\U0001F600",
        "\U0001F602",
        "\U0001F60D",
        "\U0001F60E",
        "\U0001F62D",
        "\U0001F621",
        "\U0001F914",
        "\U0001F64F",
        "\U0001F44D",
        "\U0001F44E",
        "\U0001F44F",
        "\U0001F389",
        "\U0001F525",
        "\U0001F4AF",
        "✅",
        "❌",
        "⭐",
        "\U0001F680",
        "\U0001F308",
        "\U0001F355",
        "\U0001F3B5",
    ];

    /// <inheritdoc />
    public string Id => "UR-077";

    /// <inheritdoc />
    public string Title => "Reactions with a custom emoji";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var unknown = scenario.Unknown;
        var application = scenario.Application;

        var channel = scenario.TempTextChannel(g1, "ur077");
        var main = scenario.TempMessage(channel, "probe ur077 main");
        var renamedMessage = scenario.TempMessage(channel, "probe ur077 rename");
        var humanMessage = scenario.TempMessage(channel, "probe ur077 human");
        var full = scenario.TempMessage(channel, "probe ur077 full");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessageReactions);

        scenario.CostsOf(
            Cost.Quota(
                "guild emoji creates",
                1,
                "50 still and 50 animated slots per guild without boost, and a quota of its own per guild"
            ),
            "0.a",
            "0.b"
        );
        scenario.CostsOf(Cost.Quota("application emoji creates", 1, "2000 per application"), "0.c");
        scenario.Costs(
            Cost.Note(
                "the bot needs Create Expressions and Manage Expressions in $G1; the run deletes the emojis it created only; a partial rerun (--steps) must include 0, which connects the bot and creates the emojis"
            )
        );
        scenario.Deviation(
            "3: not automated, so the point's \"an emoji of a guild without the bot is refused\" stays open; UR-014 9.l covers an emoji of another guild the bot is in"
        );
        scenario.Deviation(
            "4: the human reacts on a message of its own, where the bot has not reacted: else the second PUT of the bot would be a repeat, which proves nothing"
        );
        scenario.Deviation(
            "8 is run before 5 and 4 (the events of a still then of an animated emoji); the events of the deleted one are steps 4.c, 4.e and 4.f"
        );
        scenario.Deviation(
            "7: the message is filled with 20 unicode emoji, and 7.v puts a 21st unicode one: without its 403 30010, the 10014 of 7.u says nothing of the order"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGE_REACTIONS)").Connect(bot);

        scenario
            .Step("0.a", "create the still emoji $E in $G1")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(Emoji("probe_ur077_<run>", EmojiImages.Png))
            .Capture("id", out var still)
            .Capture("name", out var stillName)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{still}")
            .Expect(Expect.Status(201).WithBody("animated", Json.Is(false)));

        scenario
            .Step("0.b", "create an animated emoji in $G1")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/emojis")
            .Json(Emoji("probe_ur077a_<run>", EmojiImages.AnimatedGif))
            .Capture("id", out var animated)
            .Capture("name", out var animatedName)
            .Cleanup(HttpMethod.Delete, $"/guilds/{g1}/emojis/{animated}")
            .Expect(Expect.Status(201).WithBody("animated", Json.Is(true)));

        scenario
            .Step("0.c", "create an application emoji $AE")
            .Rest(HttpMethod.Post, $"/applications/{application}/emojis")
            .Json(Emoji("probe_ur077app_<run>", EmojiImages.Png))
            .Capture("id", out var applicationEmoji)
            .Cleanup(HttpMethod.Delete, $"/applications/{application}/emojis/{applicationEmoji}")
            .Expect(Expect.Status(201).WithBody("id", Json.Present));

        // Step 1: the name of the path is not the emoji's.
        scenario
            .Step("1.a", "react with x:$E")
            .Rest(HttpMethod.Put, Own(channel, main, "x", still))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w => Event(w, channel, Add, main, still, stillName, false));

        scenario
            .Step("1.b", "read the message: the reaction carries the real name")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{main}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("reactions[0].emoji.id", Json.Is(still))
                    .WithBody("reactions[0].emoji.name", Json.Is(stillName))
                    .WithBody("reactions[0].emoji.animated", Json.Absent)
                    .Or("the name of the path is kept", Expect.Status(200).WithBody("reactions[0].emoji.name", Json.Is("x")))
                    .Or("animated written false", Expect.Status(200).WithBody("reactions[0].emoji.animated", Json.Is(false)))
            )
            .Observe("reactions", "reactions");

        scenario
            .Step("2", "react with the application emoji")
            .Rest(HttpMethod.Put, Own(channel, main, "x", applicationEmoji))
            .Expect(Expect.Status(204).Or("refused as unknown", Expect.Status(400).Code(10014)))
            .ExpectDispatches(bot, w =>
                w.Scope(channel)
                    .InOrder(Reaction(Add, main, applicationEmoji).Observing("emoji"))
                    .Or("no event", other => other.Never(Reaction(Add, main, applicationEmoji)))
            );

        scenario
            .Step("3", "react with an emoji of a guild without the bot")
            .NotAutomated("needs the ID of an emoji of $G2: the bot is not in that guild, cannot read its emojis, and no key names one");

        // Step 8: the three events, for the still emoji then for the animated one.
        ReactionEvents(scenario, bot, channel, main, still, stillName, false, ["8.a", "8.b", "8.c"]);

        scenario
            .Step("8.d", "react with the animated emoji")
            .Rest(HttpMethod.Put, Own(channel, main, "x", animated))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w => Event(w, channel, Add, main, animated, animatedName, true));

        ReactionEvents(scenario, bot, channel, main, animated, animatedName, true, ["8.e", "8.f", "8.g"]);

        // Step 5: rename an emoji already used.
        scenario
            .Step("5.a", "react with $E on a message of its own")
            .Rest(HttpMethod.Put, Own(channel, renamedMessage, "x", still))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w => Event(w, channel, Add, renamedMessage, still, stillName, false));

        scenario
            .Step("5.b", "rename $E")
            .Rest(HttpMethod.Patch, $"/guilds/{g1}/emojis/{still}")
            .Json($$"""{"name": "probe_ur077_new_<run>"}""")
            .Capture("name", out var newName)
            .Expect(Expect.Status(200).WithBody("name", Json.Present));

        scenario
            .Step("5.c", "read the message: the reaction keeps the former name")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{renamedMessage}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("reactions[0].emoji.id", Json.Is(still))
                    .WithBody("reactions[0].emoji.name", Json.Is(stillName))
                    .Or("the new name", Expect.Status(200).WithBody("reactions[0].emoji.name", Json.Is(newName)))
            )
            .Observe("reactions", "reactions");

        // Step 4: a human reacts, the emoji is deleted, then the bot reacts, then both reactions go.
        scenario
            .Step("4.a", "a human reacts with $E")
            .Human(
                $"react to the message \"probe ur077 human\" of {channel} with the still emoji of this run: its name starts with probe_ur077_ (not probe_ur077a_). If step 0.a was not a match, there is no such emoji: type skip + Enter",
                HumanCompletion.Event(Reaction(Add, humanMessage, still)).In(channel)
            )
            .Capture("emoji.id", out var reacted)
            .Capture("emoji.name", out var reactedName)
            .Observe("emoji of the human reaction", "emoji");

        scenario
            .Step("4.b", "delete $E, which the human used")
            .Rest(HttpMethod.Delete, $"/guilds/{g1}/emojis/{reacted}")
            .Expect(Expect.Status(204));

        scenario
            .Step("4.c", "react with the deleted emoji where a reaction of it exists")
            .Rest(HttpMethod.Put, Own(channel, humanMessage, "x", reacted))
            .Expect(Expect.Status(204).Or("unknown emoji", Expect.Status(400).Code(10014)))
            .ExpectDispatches(bot, w => Deleted(w, channel, Add, humanMessage, reacted, reactedName));

        scenario
            .Step("4.d", "read the message of the deleted emoji")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{humanMessage}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("reactions[0].count", Json.Is(2))
                    .WithBody("reactions[0].emoji.id", Json.Is(reacted))
                    .Or("one reaction only", Expect.Status(200).WithBody("reactions[0].count", Json.Is(1)))
            )
            .Observe("reactions", "reactions");

        scenario
            .Step("4.e", "remove the reaction of the bot with the deleted emoji")
            .Rest(HttpMethod.Delete, Own(channel, humanMessage, "x", reacted))
            .Expect(Expect.Status(204).Or("unknown emoji", Expect.Status(404).Code(10014)))
            .ExpectDispatches(bot, w => Deleted(w, channel, Remove, humanMessage, reacted, reactedName));

        scenario
            .Step("4.f", "remove every reaction of the deleted emoji")
            .Rest(HttpMethod.Delete, All(channel, humanMessage, reacted))
            .Expect(Expect.Status(204).Or("unknown emoji", Expect.Status(404).Code(10014)))
            .ExpectDispatches(bot, w => DeletedRemoveEmoji(w, channel, humanMessage, reacted, reactedName));

        // Step 6: the routes that do not look the emoji up.
        scenario
            .Step("6.a", "list the users of x:1, which does not exist")
            .Rest(HttpMethod.Get, All(channel, main, unknown))
            .Expect(Ignored(Expect.Status(200).WithBody("[0]", Json.Absent)));

        scenario
            .Step("6.b", "remove the reaction of the bot with x:1")
            .Rest(HttpMethod.Delete, Own(channel, main, "x", unknown))
            .Expect(Ignored(Expect.Status(204)));

        scenario
            .Step("6.c", "remove the reaction of a user with x:1")
            .Rest(
                HttpMethod.Delete,
                ProbeRoute.From("/channels/", channel, "/messages/", main, "/reactions/x:", unknown, "/", operatorUser)
            )
            .Expect(Ignored(Expect.Status(204)));

        scenario
            .Step("6.d", "remove every reaction of x:1")
            .Rest(HttpMethod.Delete, All(channel, main, unknown))
            .Expect(Ignored(Expect.Status(204)));

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);

        // Step 7, last: its preconditions stop only what follows them.
        for (var i = 0; i < 20; i++)
        {
            var number = "7." + (char)('a' + i);
            scenario
                .Step(number, $"react with the distinct emoji number {i + 1}")
                .Rest(HttpMethod.Put, Unicode(channel, full, Fillers[i]))
                .Precondition()
                .Expect(Expect.Status(204));
        }

        scenario
            .Step("7.u", "react with an emoji that does not exist on the full message")
            .Rest(HttpMethod.Put, Own(channel, full, "x", unknown))
            .Expect(
                Expect
                    .Status(400)
                    .Code(10014)
                    .Or("the limit is checked first", Expect.Status(403).Code(30010))
                    .Or("the limit is checked first, status 400", Expect.Status(400).Code(30010))
            );

        scenario
            .Step("7.v", "control: the message is full, a 21st emoji is refused")
            .Rest(HttpMethod.Put, Unicode(channel, full, Fillers[20]))
            .Expect(Expect.Status(403).Code(30010));
    }

    // Removes the reaction of the bot, puts it back, then removes every reaction of the emoji: the three events.
    private static void ReactionEvents(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref channel,
        Ref message,
        Ref emoji,
        Ref name,
        bool animated,
        string[] numbers
    )
    {
        var kind = animated ? "animated" : "still";
        scenario
            .Step(numbers[0], $"remove the reaction of the bot ({kind} emoji)")
            .Rest(HttpMethod.Delete, Own(channel, message, "x", emoji))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w => Event(w, channel, Remove, message, emoji, name, animated));

        scenario
            .Step(numbers[1], $"react again ({kind} emoji)")
            .Rest(HttpMethod.Put, Own(channel, message, "x", emoji))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w => Event(w, channel, Add, message, emoji, name, animated));

        scenario
            .Step(numbers[2], $"remove every reaction of the emoji ({kind})")
            .Rest(HttpMethod.Delete, All(channel, message, emoji))
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, w => Event(w, channel, RemoveEmoji, message, emoji, name, animated));
    }

    private static DispatchMatcher Reaction(string name, Ref message, Ref emoji) =>
        Dispatch.Named(name).Where("message_id", Json.Is(message)).Where("emoji.id", Json.Is(emoji));

    // animated is written only when it is true (the fake, hypothesis of UR-077).
    private static void Event(DispatchWindowBuilder window, Ref channel, string type, Ref message, Ref emoji, Ref name, bool animated) =>
        window
            .Scope(channel)
            .InOrder(
                Reaction(type, message, emoji)
                    .Where("emoji.name", Json.Is(name))
                    .Where("emoji.animated", animated ? Json.Is(true) : Json.Absent)
                    .Observing("emoji")
            )
            .Or("another shape of the emoji", other => other.InOrder(Reaction(type, message, emoji).Observing("emoji")))
            .Or("no event", other => other.Never(Reaction(type, message, emoji)));

    // The emoji no longer exists: emoji.mdx says its name can be null in _ADD and _REMOVE, which the fake writes since M3-03E.
    private static void Deleted(DispatchWindowBuilder window, Ref channel, string type, Ref message, Ref emoji, Ref name) =>
        window
            .Scope(channel)
            .InOrder(Reaction(type, message, emoji).Where("emoji.name", Json.Null).Observing("emoji"))
            .Or(ScenarioLabels.FormerFake("the name is kept", "M3-03E"), other =>
                other.InOrder(Reaction(type, message, emoji).Where("emoji.name", Json.Is(name)).Observing("emoji"))
            )
            .Or("another shape of the emoji", other => other.InOrder(Reaction(type, message, emoji).Observing("emoji")))
            .Or("no event", other => other.Never(Reaction(type, message, emoji)));

    // emoji.mdx says nothing of the null name for _REMOVE_EMOJI: the fake keeps it.
    private static void DeletedRemoveEmoji(DispatchWindowBuilder window, Ref channel, Ref message, Ref emoji, Ref name) =>
        window
            .Scope(channel)
            .InOrder(Reaction(RemoveEmoji, message, emoji).Where("emoji.name", Json.Is(name)).Observing("emoji"))
            .Or("name null", other => other.InOrder(Reaction(RemoveEmoji, message, emoji).Where("emoji.name", Json.Null)))
            .Or("another shape of the emoji", other => other.InOrder(Reaction(RemoveEmoji, message, emoji).Observing("emoji")))
            .Or("no event", other => other.Never(Reaction(RemoveEmoji, message, emoji)));

    private static RestExpectation Ignored(RestExpectation success) =>
        success
            .Or("unknown emoji", Expect.Status(404).Code(10014))
            .Or("unknown emoji, status 400 as on the PUT", Expect.Status(400).Code(10014));

    private static ProbeJson Emoji(string name, string image) => ProbeJson.FromLiteral($$"""{"name":"{{name}}","image":"{{image}}"}""");

    // …/reactions/{name}:{emoji}/@me
    private static ProbeRoute Own(Ref channel, Ref message, string name, Ref emoji) =>
        ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/" + name + ":", emoji, "/@me");

    // …/reactions/x:{emoji}
    private static ProbeRoute All(Ref channel, Ref message, Ref emoji) =>
        ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/x:", emoji);

    private static ProbeRoute Unicode(Ref channel, Ref message, string emoji) =>
        ProbeRoute.From("/channels/", channel, "/messages/", message, "/reactions/", Uri.EscapeDataString(emoji), "/@me");
}
