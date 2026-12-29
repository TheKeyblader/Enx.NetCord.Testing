using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The presences, voice states and members of third parties in a guild of the whitelist (MP-01P, a reinforcement of amendment 15E): left
/// out of the frame when it is received, so that nothing of them reaches the journal, the expectations, the summary or the console.
/// </summary>
public sealed class GatewayThirdPartyTests
{
    private const string Stranger = "777777777777777777";
    private const string Secret = "zzz-secret-of-a-third-party";
    private const string Thread = "888888888888888888";

    private static readonly Uri GatewayUri = new("wss://gateway.discord.gg/?v=10&encoding=json&compress=uncompressed");

    public static TheoryData<string> SingleDispatches =>
        [
            "PRESENCE_UPDATE",
            "VOICE_STATE_UPDATE",
            "VOICE_CHANNEL_EFFECT_SEND",
            "GUILD_MEMBER_ADD",
            "GUILD_MEMBER_UPDATE",
            "GUILD_MEMBER_REMOVE",
        ];

    public static TheoryData<string> ListDispatches => ["GUILD_CREATE", "GUILD_MEMBERS_CHUNK", "THREAD_MEMBERS_UPDATE", "THREAD_LIST_SYNC"];

    [Theory]
    [MemberData(nameof(SingleDispatches))]
    public void Screen_ADispatchAboutAThirdParty_DropsTheWholePayload(string type)
    {
        var screened = Privacy().Screen(GatewayFrame.Parse(Wire.Dispatch(type, 5, Single(type, Stranger, Secret).ToJsonString())));

        Assert.Equal("third-party", screened.DropReason);
        Assert.Null(screened.Frame.Data);
        Assert.Equal(type, screened.Frame.Type);
        Assert.Equal(5, screened.Frame.Sequence);
        AssertNoStrangerIn(screened.Frame.Text);
    }

    [Theory]
    [MemberData(nameof(SingleDispatches))]
    public void Screen_ADispatchAboutAConfiguredAccountOrTheBot_IsKeptAsReceived(string type)
    {
        foreach (var account in new[] { Ids.Second, Ids.Operator, Ids.Bot })
        {
            var frame = GatewayFrame.Parse(Wire.Dispatch(type, 5, Single(type, account, "known").ToJsonString()));

            var screened = Privacy().Screen(frame);

            Assert.Null(screened.DropReason);
            Assert.Null(screened.Filtered);
            Assert.Same(frame, screened.Frame);
        }
    }

    [Theory]
    [MemberData(nameof(ListDispatches))]
    public void Screen_AList_LeavesOutTheThirdParties_KeepsTheKnown_AndCounts(string type)
    {
        var screened = Privacy().Screen(GatewayFrame.Parse(Wire.Dispatch(type, 5, Lists(type).ToJsonString())));

        Assert.Null(screened.DropReason);
        AssertNoStrangerIn(screened.Frame.Text);
        var data = screened.Frame.Data!.AsObject();
        var expected = type switch
        {
            "GUILD_CREATE" => new[] { ("members", 2, 1), ("presences", 1, 1), ("voice_states", 1, 1) },
            "GUILD_MEMBERS_CHUNK" => [("members", 1, 1), ("presences", 0, 1)],
            "THREAD_LIST_SYNC" => [("members", 1, 1)],
            _ => [("added_members", 1, 1), ("removed_member_ids", 2, 1)],
        };
        Assert.All(expected, list =>
        {
            // A list emptied stays a list: "absent" and "left out" differ.
            Assert.Equal(list.Item2, data[list.Item1]!.AsArray().Count);
            Assert.Equal(list.Item3, screened.Filtered![list.Item1]!.GetValue<int>());
        });
    }

    [Theory]
    [InlineData("GUILD_CREATE", """{"id":"100000000000000001","members":{"777777777777777777":1}}""", "members")]
    [InlineData("GUILD_CREATE", """{"id":"100000000000000001","presences":"zzz-secret-of-a-third-party"}""", "presences")]
    [InlineData("GUILD_CREATE", """{"id":"100000000000000001","voice_states":["777777777777777777"]}""", "voice_states")]
    [InlineData("GUILD_CREATE", """{"id":"100000000000000001","members":[{"nick":"zzz-secret-of-a-third-party"}]}""", "members")]
    [InlineData("GUILD_CREATE", """{"id":"100000000000000001","presences":[{"user":{"id":300000000000000002}}]}""", "presences")]
    [InlineData(
        "GUILD_CREATE",
        """{"id":"100000000000000001","voice_states":[{"user_id":"300000000000000002","member":{"user":{"id":"777777777777777777"}}}]}""",
        "voice_states"
    )]
    public void Screen_AListOfAnUnexpectedShape_IsLeftOut(string type, string data, string list)
    {
        var screened = Privacy().Screen(GatewayFrame.Parse(Wire.Dispatch(type, 5, data)));

        Assert.Equal(1, screened.Filtered![list]!.GetValue<int>());
        AssertNoStrangerIn(screened.Frame.Text);
        Assert.DoesNotContain(Ids.Second, screened.Frame.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PRESENCE_UPDATE", """{"guild_id":"100000000000000001","status":"zzz-secret-of-a-third-party"}""")]
    [InlineData("PRESENCE_UPDATE", """["zzz-secret-of-a-third-party"]""")]
    [InlineData("VOICE_STATE_UPDATE", """{"guild_id":"100000000000000001","session_id":"zzz-secret-of-a-third-party"}""")]
    [InlineData("GUILD_MEMBER_UPDATE", """{"guild_id":"100000000000000001","user":"777777777777777777"}""")]
    [InlineData("GUILD_MEMBERS_CHUNK", """["zzz-secret-of-a-third-party"]""")]
    public void Screen_ADispatchOfAnUnexpectedShape_IsDropped(string type, string data)
    {
        var screened = Privacy().Screen(GatewayFrame.Parse(Wire.Dispatch(type, 5, data)));

        Assert.Equal("third-party", screened.DropReason);
        AssertNoStrangerIn(screened.Frame.Text);
    }

    // A name written with \u escapes is the same name: the screening reads the decoded one.
    [Theory]
    [InlineData(
        """{"op":0,"t":"PRESENCE_UPD\u0041TE","s":5,"d":{"guild_id":"100000000000000001","us\u0065r":{"i\u0064":"777777777777777777"},"status":"zzz-secret-of-a-third-party"}}"""
    )]
    [InlineData(
        """{"op":0,"t":"GUILD_CREATE","s":5,"d":{"id":"100000000000000001","memb\u0065rs":[{"us\u0065r":{"id":"777777777777777777"},"nick":"zzz-secret-of-a-third-party"}]}}"""
    )]
    public void Screen_EscapedNames_AreReadAsTheNamesTheySpell(string text)
    {
        var screened = Privacy().Screen(GatewayFrame.Parse(text));

        Assert.True(screened.DropReason == "third-party" || screened.Filtered!["members"]!.GetValue<int>() == 1);
        AssertNoStrangerIn(screened.Frame.Text);
    }

    // Of two values under one name, nothing says which one counts: the frame cannot be read, and nothing of it is kept.
    [Theory]
    [InlineData(
        """{"op":0,"t":"PRESENCE_UPDATE","s":5,"d":{"guild_id":"100000000000000001","user":{"id":"300000000000000002"},"user":{"id":"777777777777777777"}}}"""
    )]
    [InlineData(
        """{"op":0,"t":"VOICE_STATE_UPDATE","s":5,"d":{"guild_id":"100000000000000001","user_id":"300000000000000002","us\u0065r_id":"777777777777777777"}}"""
    )]
    [InlineData(
        """{"op":0,"t":"GUILD_CREATE","s":5,"d":{"id":"100000000000000001","members":[{"user":{"id":"300000000000000002","id":"777777777777777777"},"nick":"zzz-secret-of-a-third-party"}]}}"""
    )]
    [InlineData(
        """{"op":0,"t":"GUILD_CREATE","s":5,"d":{"id":"100000000000000001","members":[]},"d":{"nick":"zzz-secret-of-a-third-party"}}"""
    )]
    public void Screen_DuplicatedNames_MakeTheFrameUnreadable(string text)
    {
        var screened = Privacy().Screen(GatewayFrame.Parse(text));

        Assert.Equal("unreadable", screened.DropReason);
        Assert.Null(screened.Frame.Data);
    }

    [Fact(Timeout = 30_000)]
    public async Task NetCordRoute_DuplicatedNames_JournalsNothingOfTheFrame()
    {
        var fixture = new GatewayFixture(spacing: TimeSpan.Zero);
        var capture = new HandleCapture("bot", fixture.Runtime);
        var server = new ScriptedWebSocketConnection();
        var connection = new CapturingWebSocketConnectionProvider(
            new ScriptedWebSocketProvider(() => server),
            capture,
            0
        ).CreateConnection();
        await connection.OpenAsync(GatewayUri, TestContext.Current.CancellationToken);
        server.Push(
            """{"op":0,"t":"GUILD_CREATE","s":5,"d":{"id":"100000000000000001","members":[{"user":{"id":"777777777777777777","username":"zzz-secret-of-a-third-party","username":"x"}}]}}"""
        );
        var buffer = new byte[16384];
        while (!(await connection.ReceiveAsync(buffer, TestContext.Current.CancellationToken)).EndOfMessage) { }

        Assert.Equal("unreadable", Assert.Single(fixture.Journal.Of("gateway.frame"))["dropped"]!.GetValue<string>());
        Assert.True(Assert.Single(capture.FramesSince(default)).Dropped);
        AssertNoStrangerIn(fixture.Journal.Text);
    }

    [Fact]
    public void Screen_BeforeTheBotIsKnown_LeavesTheBotOutToo()
    {
        var privacy = new GatewayFramePrivacy(Ids.Configuration());

        var screened = privacy.Screen(
            GatewayFrame.Parse(Wire.Dispatch("GUILD_MEMBER_UPDATE", 5, Single("GUILD_MEMBER_UPDATE", Ids.Bot, "bot").ToJsonString()))
        );

        Assert.Equal("third-party", screened.DropReason);
    }

    [Fact(Timeout = 30_000)]
    public async Task NetCordRoute_EveryPayload_JournalsAndCapturesNothingOfAThirdParty()
    {
        var fixture = new GatewayFixture(spacing: TimeSpan.Zero);
        var capture = new HandleCapture("bot", fixture.Runtime);
        var server = new ScriptedWebSocketConnection();
        var connection = new CapturingWebSocketConnectionProvider(
            new ScriptedWebSocketProvider(() => server),
            capture,
            0
        ).CreateConnection();
        await connection.OpenAsync(GatewayUri, TestContext.Current.CancellationToken);
        var frames = AllPayloads().ToArray();
        var buffer = new byte[16384];
        foreach (var frame in frames)
        {
            server.Push(frame);
            while (!(await connection.ReceiveAsync(buffer, TestContext.Current.CancellationToken)).EndOfMessage) { }
        }

        var entries = fixture.Journal.Of("gateway.frame");
        var captured = capture.FramesSince(default);
        Assert.Equal(frames.Length, entries.Count);
        Assert.Equal(frames.Length, captured.Count);
        Assert.Equal(SingleDispatches.Count, entries.Count(e => e["dropped"]?.GetValue<string>() == "third-party"));
        Assert.Equal(SingleDispatches.Count, captured.Count(f => f.Dropped));
        Assert.Equal(ListDispatches.Count, entries.Count(e => e["filtered"] is not null));
        AssertNoStrangerIn(fixture.Journal.Text);
        Assert.All(captured, f => AssertNoStrangerIn(f.Frame.Text + f.Frame.Data?.ToJsonString()));
    }

    [Fact(Timeout = 30_000)]
    public async Task RawRoute_EveryPayload_JournalsAndComparesNothingOfAThirdParty()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.WhenSent(1, () =>
            {
                socket.Push(Wire.Ready("session-9", 1));
                foreach (var frame in AllPayloads())
                {
                    socket.Push(frame);
                }
            });
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "the lists")
                .Raw(a, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Identify())
                        .ExpectDispatch("READY")
                        .Expect(Frame.Dispatch("GUILD_CREATE").Where("d.members[2]", Json.Absent))
                        .Expect(Frame.Dispatch("GUILD_MEMBERS_CHUNK").Where("d.presences[0]", Json.Absent))
                        .Expect(Frame.Dispatch("THREAD_MEMBERS_UPDATE").Where("d.added_members[1]", Json.Absent))
                );
        });

        await fixture.RunAsync(plan);

        Assert.False(TestContext.Current.CancellationToken.IsCancellationRequested);
        Assert.Equal("match", fixture.Verdicts()["1"]);
        AssertNoStrangerIn(fixture.Journal.Text);
        AssertNoStrangerIn(Summary(fixture));
    }

    [Fact(Timeout = 30_000)]
    public async Task Run_Expectations_Observations_HumanSteps_SummaryAndConsole_SeeNothingOfAThirdParty()
    {
        var fixture = new GatewayFixture(spacing: TimeSpan.Zero);
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.Client(
            (socket, _) =>
            {
                server = socket;
                socket.Push(Wire.Hello());
                socket.WhenSent(1, () =>
                {
                    socket.Push(Wire.Ready("session-1", 1, Ids.G1));
                    socket.Push(Wire.Dispatch("GUILD_CREATE", 2, Lists("GUILD_CREATE").ToJsonString()));
                });
            }
        );
        var said = new List<string>();
        fixture.Say = text =>
        {
            said.Add(text);
            if (text.Contains("join the channel", StringComparison.Ordinal))
            {
                Push("VOICE_STATE_UPDATE", 20, Stranger, Secret);
                Push("VOICE_STATE_UPDATE", 21, Ids.Second, "second");
            }
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway(
                "bot",
                GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.GuildVoiceStates,
                shards: 1
            );
            var guild = s.Guild("G1");
            var second = s.User("Second");
            s.Step("0.connect", "connect")
                .Connect(bot)
                .ExpectDispatches(bot, w =>
                    w.Scope(guild)
                        .InOrder(
                            Dispatch
                                .Named("GUILD_CREATE")
                                .Where("members[2]", Json.Absent)
                                .Observing("members[0].user.id", "members[1].user.id", "presences[0]", "voice_states[0]")
                        )
                );
            s.Step("1", "a stranger and $Second")
                .Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}")
                .ExpectDispatches(bot, w =>
                    w.Scope(guild).InOrder(Dispatch.Named("PRESENCE_UPDATE").Where("user.id", Json.Is(second))).Never("GUILD_MEMBER_ADD")
                );
            s.Step("2", "a gesture")
                .Human($"join the channel", HumanCompletion.Event(Dispatch.Named("VOICE_STATE_UPDATE")).By(HumanActor.Second).On(bot))
                .ExpectDispatches(bot, w => w.Scope(guild).InOrder(Dispatch.Named("VOICE_STATE_UPDATE")));
            s.Step("3", "only a stranger leaves")
                .Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}")
                .ExpectDispatches(bot, w => w.Scope(guild).InOrder(Dispatch.Named("GUILD_MEMBER_REMOVE")));
        });
        var requests = 0;

        await fixture.RunAsync(plan, _ =>
        {
            if (requests++ == 0)
            {
                Push("GUILD_MEMBER_ADD", 10, Stranger, Secret);
                Push("PRESENCE_UPDATE", 11, Stranger, Secret);
                Push("PRESENCE_UPDATE", 12, Ids.Second, "second");
            }
            else
            {
                Push("GUILD_MEMBER_REMOVE", 30, Stranger, Secret);
            }

            return Replies.Json(200, "{}");
        });

        Assert.False(TestContext.Current.CancellationToken.IsCancellationRequested);
        var verdicts = fixture.Verdicts();
        Assert.Equal("match", verdicts["0.connect"]);
        Assert.Equal("match", verdicts["1"]);
        Assert.Equal("mismatch", verdicts["3"]);
        Assert.DoesNotContain(fixture.Journal.Of("human"), e => e["outcome"]!.GetValue<string>() == "ignored");
        Assert.NotEmpty(fixture.Journal.Of("observation"));
        AssertNoStrangerIn(fixture.Journal.Text);
        var summary = Summary(fixture);
        AssertNoStrangerIn(summary);
        Assert.Contains("## Left out (third parties)", summary, StringComparison.Ordinal);
        Assert.Contains("GUILD_CREATE.members ×1", summary, StringComparison.Ordinal);
        Assert.Contains("- **1**: GUILD_MEMBER_ADD ×1, PRESENCE_UPDATE ×1", summary, StringComparison.Ordinal);
        AssertNoStrangerIn(string.Join('\n', said));

        void Push(string type, int sequence, string account, string name) =>
            server!.Push(Wire.Dispatch(type, sequence, Single(type, account, name).ToJsonString()));
    }

    private static string Summary(GatewayFixture fixture) =>
        SummaryWriter.Build(fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries));

    private static GatewayFramePrivacy Privacy() => new(Ids.Configuration()) { BotId = Ids.Bot };

    private static void AssertNoStrangerIn(string text)
    {
        Assert.DoesNotContain(Stranger, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
    }

    // Each payload of the point, every one with a third party in it.
    private static IEnumerable<string> AllPayloads()
    {
        var sequence = 2;
        foreach (var row in ListDispatches)
        {
            yield return Wire.Dispatch(row.Data, sequence++, Lists(row.Data).ToJsonString());
        }

        foreach (var row in SingleDispatches)
        {
            yield return Wire.Dispatch(row.Data, sequence++, Single(row.Data, Stranger, Secret).ToJsonString());
        }
    }

    private static JsonObject Single(string type, string account, string name)
    {
        var data = type switch
        {
            "PRESENCE_UPDATE" => Presence(account, name),
            "VOICE_STATE_UPDATE" => Voice(account, name),
            "VOICE_CHANNEL_EFFECT_SEND" => new JsonObject
            {
                ["user_id"] = account,
                ["channel_id"] = Ids.VoiceChannel,
                ["emoji"] = new JsonObject { ["name"] = name },
            },
            _ => Member(account, name),
        };
        data["guild_id"] = Ids.G1;
        return data;
    }

    private static JsonObject Lists(string type) =>
        type switch
        {
            "GUILD_CREATE" => new JsonObject
            {
                ["id"] = Ids.G1,
                ["member_count"] = 3,
                ["members"] = new JsonArray(Member(Ids.Operator, "operator"), Member(Stranger, Secret), Member(Ids.Bot, "bot")),
                ["presences"] = new JsonArray(Presence(Stranger, Secret), Presence(Ids.Second, "second")),
                ["voice_states"] = new JsonArray(Voice(Stranger, Secret), Voice(Ids.Second, "second")),
            },
            "GUILD_MEMBERS_CHUNK" => new JsonObject
            {
                ["guild_id"] = Ids.G1,
                ["chunk_index"] = 0,
                ["chunk_count"] = 1,
                ["members"] = new JsonArray(Member(Stranger, Secret), Member(Ids.Second, "second")),
                ["presences"] = new JsonArray(Presence(Stranger, Secret)),
            },
            "THREAD_LIST_SYNC" => new JsonObject
            {
                ["guild_id"] = Ids.G1,
                ["threads"] = new JsonArray(),
                ["members"] = new JsonArray(ThreadMember(Stranger, Secret), ThreadMember(Ids.Bot, "bot")),
            },
            _ => new JsonObject
            {
                ["id"] = Thread,
                ["guild_id"] = Ids.G1,
                ["added_members"] = new JsonArray(ThreadMember(Stranger, Secret), ThreadMember(Ids.Second, "second")),
                ["removed_member_ids"] = new JsonArray(Stranger, Ids.Second, Ids.Bot),
            },
        };

    private static JsonObject User(string id, string name) => new() { ["id"] = id, ["username"] = name };

    private static JsonObject Member(string id, string name) =>
        new()
        {
            ["user"] = User(id, name),
            ["nick"] = name,
            ["roles"] = new JsonArray(),
        };

    private static JsonObject Presence(string id, string name) =>
        new()
        {
            ["user"] = new JsonObject { ["id"] = id },
            ["status"] = "online",
            ["activities"] = new JsonArray(new JsonObject { ["name"] = name, ["type"] = 0 }),
            ["client_status"] = new JsonObject { ["web"] = "online" },
        };

    private static JsonObject Voice(string id, string name) =>
        new()
        {
            ["user_id"] = id,
            ["channel_id"] = Ids.VoiceChannel,
            ["session_id"] = name,
            ["member"] = Member(id, name),
        };

    private static JsonObject ThreadMember(string id, string name) =>
        new()
        {
            ["id"] = Thread,
            ["user_id"] = id,
            ["member"] = Member(id, name),
            ["presence"] = Presence(id, name),
        };
}
