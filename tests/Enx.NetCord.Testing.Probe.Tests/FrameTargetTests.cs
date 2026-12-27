using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The raw frames that name an ID (op 4 and op 8): nothing but a reference names one, and no frame reaches an account or a guild
/// outside the configuration.
/// </summary>
public sealed class FrameTargetTests
{
    private const string Guild = "100000000000000001";
    private const string Account = "300000000000000002";
    private const string Stranger = "999999999999999999";

    private static string? Refusal(int op, string data) => FrameTargets.Refusal(op, data, id => id == Guild, id => id == Account);

    [Theory]
    [InlineData(8, """{"guild_id":"100000000000000001","query":"","limit":0}""")]
    [InlineData(8, """{"guild_id":"1","user_ids":["300000000000000002","1"]}""")]
    [InlineData(8, """{"guild_id":"100000000000000001","user_ids":"300000000000000002"}""")]
    [InlineData(4, """{"guild_id":"100000000000000001","channel_id":"200000000000000009","self_mute":false}""")]
    [InlineData(4, """{"guild_id":"100000000000000001","channel_id":null}""")]
    public void Refusal_AllowedTargets_IsNull(int op, string data)
    {
        Assert.Null(Refusal(op, data));
    }

    [Theory]
    [InlineData(3, """{"guild_id":"100000000000000001"}""", "Only op 4 and op 8")]
    [InlineData(8, """["100000000000000001"]""", "must be an object")]
    [InlineData(8, """{"guild_id":"999999999999999999"}""", "guild_id")]
    [InlineData(8, """{"guild_id":100000000000000001}""", "guild_id")]
    [InlineData(8, """{"guild_id":["100000000000000001"]}""", "guild_id")]
    // A name written twice: both values are judged.
    [InlineData(8, """{"guild_id":"100000000000000001","guild_id":"999999999999999999"}""", "guild_id")]
    [InlineData(8, """{"user_ids":["300000000000000002","999999999999999999"]}""", "user_ids")]
    [InlineData(4, """{"channel_id":"not-an-id"}""", "channel_id")]
    [InlineData(4, """{"channel_id":200000000000000009}""", "channel_id")]
    [InlineData(8, """{"query":"999999999999999999"}""", "not as 'query'")]
    [InlineData(8, """{"nonce":999999999999999999}""", "not as 'nonce'")]
    [InlineData(8, """{"other":{"user_id":"999999999999999999"}}""", "not as 'other'")]
    [InlineData(8, """{"999999999999999999":true}""", "not as")]
    public void Refusal_AnythingElse_SaysWhy_WithoutQuotingTheValue(int op, string data, string why)
    {
        var refusal = Refusal(op, data);

        Assert.NotNull(refusal);
        Assert.Contains(why, refusal, StringComparison.Ordinal);
        if (why != "not as")
        {
            Assert.DoesNotContain(Stranger, refusal, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("""{"guild_id":"999999999999999999"}""", true)]
    [InlineData("""{"guild_id":999999999999999999}""", true)]
    [InlineData("""{"guild_id":"\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039\u0039"}""", true)]
    [InlineData("not json 999999999999999999", true)]
    [InlineData("""{"since":1700000000000,"status":"dnd"}""", false)]
    [InlineData("{", false)]
    public void HoldsLiteralId_ReadsTheTextAndItsUnescapedStrings(string text, bool holds)
    {
        Assert.Equal(holds, FrameTargets.HoldsLiteralId(text));
    }

    [Theory]
    [InlineData("op")]
    [InlineData("text")]
    [InlineData("identify")]
    public void Builder_ALiteralIdInAWrittenFrame_IsAPlanError(string kind)
    {
        RawFrame frame = kind switch
        {
            "op" => Frames.Op(8, """{"guild_id":"999999999999999999"}"""),
            "text" => Frames.Text("""{"op":8,"d":{"guild_id":"999999999999999999"}}"""),
            _ => Frames.Identify().With("presence", """{"user_id":"999999999999999999"}"""),
        };

        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s => s.Step("1", "send").Raw(s.RawGateway("a"), e => e.Open().Send(frame)))
        );

        Assert.Contains("literal ID", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, "guild_id", "Only op 4 and op 8")]
    [InlineData(8, "query", "not as 'query'")]
    public void Builder_AReferenceWhereItCannotBe_IsAPlanError(int op, string field, string why)
    {
        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var guild = s.Guild("G1");
                var frame =
                    field == "query"
                        ? Frames.Targeting(op, $$"""{"query":{{guild}}}""")
                        : Frames.Targeting(op, $$"""{"guild_id":{{guild}}}""");
                s.Step("1", "send").Raw(s.RawGateway("a"), e => e.Open().Send(frame));
            })
        );

        Assert.Contains(why, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exchange_ATargetingFrame_IsSentWithTheValuesAndShownWithTheAliases()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server();
        var plan = GatewayFixture.Plan(s =>
        {
            var guild = s.Guild("G1");
            var second = s.User("Second");
            s.Step("1", "ask")
                .Raw(s.RawGateway("a"), e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Targeting(8, $$"""{"guild_id":{{guild}},"user_ids":[{{second}},{{s.Bot}},{{s.Unknown}}]}"""))
                );
        });

        await fixture.RunAsync(plan);

        var sent = JsonNode.Parse(Assert.Single(fixture.Transports.Sockets[0].Sent))!;
        Assert.Equal(8, sent["op"]!.GetValue<int>());
        Assert.Equal(Ids.G1, sent["d"]!["guild_id"]!.GetValue<string>());
        Assert.Equal([Ids.Second, Ids.Bot, "1"], sent["d"]!["user_ids"]!.AsArray().Select(id => id!.GetValue<string>()).ToArray());
        var shown = PlanRenderer.Render(plan);
        Assert.Contains("$Second", shown, StringComparison.Ordinal);
        Assert.DoesNotContain(Ids.Second, shown, StringComparison.Ordinal);
    }

    // The plan cannot tell what a reference holds: the value is judged when the frame leaves.
    [Theory]
    [InlineData("a guild that is an account", "guild_id")]
    [InlineData("an account nobody configured", "user_ids")]
    [InlineData("a channel that is not an ID", "not an ID")]
    public async Task Exchange_ARefusedValue_SendsNothingAndIsInconclusive(string what, string why)
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(ready: $$"""{"session_id":"raw-session","user":{"id":"{{Stranger}}"},"guilds":[]}""");
        var plan = GatewayFixture.Plan(s =>
        {
            var second = s.User("Second");
            var connection = s.RawGateway("a");
            Ref user = null!;
            Ref session = null!;
            s.Step("1", "identify")
                .Raw(connection, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Identify())
                        .ExpectDispatch("READY")
                        .Capture("d.user.id", out user)
                        .Capture("d.session_id", out session)
                );
            var frame = what switch
            {
                "a guild that is an account" => Frames.Targeting(8, $$"""{"guild_id":{{second}}}"""),
                "an account nobody configured" => Frames.Targeting(8, $$"""{"user_ids":[{{user}}]}"""),
                _ => Frames.Targeting(4, $$"""{"channel_id":{{session}}}"""),
            };
            s.Step("2", "send").Raw(connection, e => e.Send(frame));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("inconclusive", fixture.Verdicts()["2"]);
        // Only the IDENTIFY left.
        Assert.Single(fixture.Transports.Sockets[0].Sent);
        var expectation = Assert.Single(fixture.Expectations("2"));
        Assert.Contains(why, expectation["reason"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TYPING_START", "match")]
    [InlineData("GUILD_MEMBERS_CHUNK", "mismatch")]
    public async Task Exchange_NoDispatch_OnlyTheNamedDispatchBreaksTheSilence(string received, string verdict)
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello(41250));
            socket.WhenSent(1, () => socket.Push(Wire.Dispatch(received, 1, "{}")));
        };
        var plan = GatewayFixture.Plan(s =>
            s.Step("1", "silence")
                .Raw(s.RawGateway("a"), e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Heartbeat(null))
                        .Expect(Frame.NoDispatch("GUILD_MEMBERS_CHUNK", TimeSpan.FromSeconds(5)))
                )
        );

        await fixture.RunAsync(plan);

        Assert.Equal(verdict, fixture.Verdicts()["1"]);
    }

    [Fact]
    public async Task Exchange_NeedsWithoutAValue_OpensNothing()
    {
        var fixture = new GatewayFixture();
        var plan = GatewayFixture.Plan(s =>
        {
            s.Step("1", "read")
                .Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}")
                .CaptureIfMatched("id", out var channel)
                .Expect(Expect.Status(200));
            s.Step("2", "send").Raw(s.RawGateway("a"), e => e.Open().ExpectOp(10)).Needs(channel);
        });

        await fixture.RunAsync(plan, _ => Replies.Json(404, """{"code":10003,"message":"Unknown Channel"}"""));

        Assert.Equal("inconclusive", fixture.Verdicts()["2"]);
        Assert.Empty(fixture.Transports.Sockets);
    }

    // A server that says HELLO and answers the first frame with a READY.
    private static Action<int, ScriptedRawSocket> Server(string ready = """{"session_id":"raw-session","guilds":[]}""") =>
        (_, socket) =>
        {
            socket.Push(Wire.Hello(41250));
            socket.WhenSent(1, () => socket.Push(Wire.Dispatch("READY", 1, ready)));
        };
}
