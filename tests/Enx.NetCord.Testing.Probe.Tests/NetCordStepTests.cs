using System.Net;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// Stands for NetCord's REST client: it hands the handler the message NetCord's method would write (NetCord's own serialization of the
/// properties). <c>otherPath</c> makes it send another route than the one asked.
/// </summary>
internal sealed class ScriptedNetCordRest(string? otherPath = null) : IProbeNetCordRest
{
    public List<HttpResponseMessage> Handed { get; } = new();

    public IProbeNetCordCalls Create(IRestRequestHandler handler) => new Calls(handler, this, otherPath);

    private sealed class Calls(IRestRequestHandler handler, ScriptedNetCordRest owner, string? otherPath) : IProbeNetCordCalls
    {
        public async Task<InteractionCallbackResponse?> SendInteractionResponseAsync(
            ulong interactionId,
            string interactionToken,
            InteractionCallbackProperties callback,
            bool withResponse,
            CancellationToken cancellationToken
        )
        {
            var path = otherPath ?? $"/interactions/{interactionId}/{interactionToken}/callback";
            using var content = callback.Serialize();
            using var message = new HttpRequestMessage(
                HttpMethod.Post,
                "https://discord.com/api/v10" + path + (withResponse ? "?with_response=True" : string.Empty)
            )
            {
                Content = content,
            };
            var response = await handler.SendAsync(message, cancellationToken);
            owner.Handed.Add(response);
            response.EnsureSuccessStatusCode();
            return null;
        }

        public void Dispose() => handler.Dispose();
    }
}

/// <summary>
/// The <c>NetCord</c> trigger. The client of the tests writes what NetCord's method writes (NetCord's own serialization of the
/// properties) to the handler it is given; only the one-line call of the real client is left to the factory file.
/// </summary>
public sealed class NetCordStepTests
{
    private const string InteractionId = "1500000000000000777";

    private static readonly string Token = FakeTokens.Interaction("SyntheticNetCordInteractionToken0123456789");

    private static ProbePlan Plan() =>
        GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a click")
                .Human($"Click the button", HumanCompletion.Component("go"))
                .Capture("id", out var interaction)
                .CaptureSecret("token", "interaction-token", out var token);
            s.Step("2", "defer through NetCord")
                .NetCord(
                    NetCordCall.InteractionResponse(
                        interaction,
                        token,
                        NetCordCallback.Deferred(MessageFlags.SuppressNotifications),
                        withResponse: true
                    )
                )
                .Observe("flags", "resource.message.flags")
                .Expect(Expect.Status(200));
        });

    private static async Task<(GatewayFixture Fixture, ScriptedTransport Transport)> RunAsync(
        IProbeNetCordRest netCord,
        ProbeRestResponse answer
    )
    {
        var fixture = new GatewayFixture { NetCordRest = netCord };
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        fixture.Say = text =>
        {
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                server!.Push(
                    Wire.Dispatch(
                        "INTERACTION_CREATE",
                        10,
                        new JsonObject
                        {
                            ["id"] = InteractionId,
                            ["type"] = 3,
                            ["token"] = Token,
                            ["guild_id"] = Ids.G1,
                            ["channel_id"] = Ids.CH1,
                            ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
                            ["data"] = new JsonObject { ["custom_id"] = "go" },
                        }.ToJsonString()
                    )
                );
            }
        };
        var transport = new ScriptedTransport(_ => answer);
        await fixture.RunAsync(Plan(), transport: transport);
        return (fixture, transport);
    }

    [Fact]
    public async Task NetCord_Callback_LeavesThroughTheTransportWithNetCordsBody()
    {
        var netCord = new ScriptedNetCordRest();

        var (fixture, transport) = await RunAsync(netCord, Replies.Json(200, """{"resource":{"message":{"flags":128}}}"""));

        var request = Assert.Single(transport.Requests);
        Assert.Equal("netcord", request.Via);
        Assert.Equal($"/interactions/{InteractionId}/{Token}/callback", request.Path);
        Assert.Equal([new KeyValuePair<string, string>("with_response", "True")], request.Query);
        var body = JsonNode.Parse(request.Body!)!;
        Assert.Equal(5, body["type"]!.GetValue<int>());
        Assert.Equal((int)MessageFlags.SuppressNotifications, body["data"]!["flags"]!.GetValue<int>());
        Assert.Equal("match", fixture.Verdicts()["2"]);
        Assert.Single(netCord.Handed);
        Assert.Contains("returned null", NetCordOutcome(fixture), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, fixture.Journal.Text, StringComparison.Ordinal);
    }

    private static string NetCordOutcome(GatewayFixture fixture) =>
        fixture.Journal.Of("observation").Single(e => e["name"]!.GetValue<string>() == "NetCord")["value"]!.GetValue<string>();

    [Fact]
    public async Task NetCord_DiscordRefuses_IsTheResultOfTheStepNotAFailure()
    {
        var (fixture, _) = await RunAsync(new ScriptedNetCordRest(), Replies.Json(404, """{"code":10062,"message":"x"}"""));

        Assert.Equal("mismatch", fixture.Verdicts()["2"]);
        Assert.Equal("threw HttpRequestException", NetCordOutcome(fixture));
        Assert.Empty(fixture.Journal.Of("netcord.log"));
    }

    [Fact]
    public async Task NetCord_AnotherRouteThanTheStepDeclares_IsNotSent()
    {
        var (fixture, transport) = await RunAsync(new ScriptedNetCordRest("/channels/1"), Replies.Empty(204));

        Assert.Empty(transport.Requests);
        Assert.Equal("inconclusive", fixture.Verdicts()["2"]);
    }

    // The real handler chain over a stub: a REST step gives the interaction, so that no gesture is needed.
    private static async Task<(RunOutcome Outcome, StubHandler Stub, MemoryJournal Journal)> RunThroughTheRealHandlerAsync(
        Func<HttpResponseMessage> callback,
        Func<string, string?, bool>? journalFails = null,
        CancellationToken? interrupt = null
    )
    {
        var time = new FakeTimeProvider();
        var journal = new MemoryJournal(time: time);
        IJournal writer = journalFails is null ? journal.Writer : new FlakyJournal(journal.Writer, journalFails);
        var configuration = Ids.Configuration();
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, FakeTokens.Bot()),
            TargetPolicy.From(configuration),
            "DiscordBot (https://example.com, 1.0.0)"
        )
        {
            Journal = writer,
        };
        var stub = new StubHandler(message =>
            message.RequestUri!.AbsolutePath switch
            {
                var path when path.EndsWith("/callback", StringComparison.Ordinal) => callback(),
                var path when path.EndsWith("/users/@me", StringComparison.Ordinal) => StubHandler.Reply(
                    HttpStatusCode.OK,
                    $$"""{"id":"{{InteractionId}}","token":"{{Token}}"}"""
                ),
                _ => StubHandler.Reply(HttpStatusCode.Created, $$"""{"id":"{{Ids.TempChannel}}"}"""),
            }
        );
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, time)));
        var runner = new ScenarioRunner(
            transport,
            writer,
            configuration,
            runtime.Policy,
            journal.Redactor,
            runtime.Budget,
            time,
            _ => { },
            netCord: new ScriptedNetCordRest()
        );
        var plan = GatewayFixture.Plan(s =>
        {
            s.TempTextChannel(s.Guild("G1"), "netcord");
            s.Step("1", "an interaction")
                .Rest(HttpMethod.Get, $"/users/@me")
                .Capture("id", out var interaction)
                .CaptureSecret("token", "interaction-token", out var token);
            s.Step("2", "defer through NetCord")
                .NetCord(NetCordCall.InteractionResponse(interaction, token, NetCordCallback.Deferred(), withResponse: true))
                .Expect(Expect.Status(200));
            s.Step("3", "after").Rest(HttpMethod.Get, $"/users/@me");
        });

        var token = interrupt ?? TestContext.Current.CancellationToken;
        var outcome = await time.CompleteAsync(runner.RunAsync(plan, ScenarioHarness.Settings(), token));
        return (outcome, stub, journal);
    }

    private static Func<HttpResponseMessage> Answers(string body) => () => StubHandler.Reply(HttpStatusCode.OK, body);

    private static string[] Sent(StubHandler stub) =>
        [.. stub.Seen.Select(r => $"{r.Method} {r.RequestUri!.AbsolutePath["/api/v10".Length..]}")];

    private static void AssertStoppedAfterTheCallbackAndCleanedUp(RunOutcome outcome, StubHandler stub)
    {
        Assert.False(outcome.Completed);
        Assert.Equal(
            [
                $"POST /guilds/{Ids.G1}/channels",
                "GET /users/@me",
                $"POST /interactions/{InteractionId}/{Token}/callback",
                $"DELETE /channels/{Ids.TempChannel}",
            ],
            Sent(stub)
        );
    }

    [Fact]
    public async Task NetCord_CtrlCDuringTheSend_InterruptsTheRunAndStillCleansUp()
    {
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var (outcome, stub, _) = await RunThroughTheRealHandlerAsync(
            () =>
            {
                interrupt.Cancel();
                throw new OperationCanceledException(interrupt.Token);
            },
            interrupt: interrupt.Token
        );

        AssertStoppedAfterTheCallbackAndCleanedUp(outcome, stub);
        Assert.Equal("interrupted by the user", outcome.AbortReason);
    }

    [Fact]
    public async Task NetCord_NetworkError_IsInconclusiveAndTheRunGoesOn()
    {
        var (outcome, stub, journal) = await RunThroughTheRealHandlerAsync(() => throw new HttpRequestException("unreachable"));

        Assert.Null(outcome.AbortReason);
        Assert.Equal(
            [
                $"POST /guilds/{Ids.G1}/channels",
                "GET /users/@me",
                $"POST /interactions/{InteractionId}/{Token}/callback",
                "GET /users/@me",
                $"DELETE /channels/{Ids.TempChannel}",
            ],
            Sent(stub)
        );
        var verdicts = journal.Of("step.end").ToDictionary(e => e["step"]!.GetValue<string>(), e => e["verdict"]!.GetValue<string>());
        Assert.Equal("inconclusive", verdicts["2"]);
    }

    [Fact]
    public async Task NetCord_FuseDuringTheStep_StopsTheRunAndStillCleansUp()
    {
        var leak = FakeTokens.Interaction("AnotherSyntheticTokenNobodyRegistered012345");

        var (outcome, stub, journal) = await RunThroughTheRealHandlerAsync(Answers($$"""{"note":"{{leak}}"}"""));

        AssertStoppedAfterTheCallbackAndCleanedUp(outcome, stub);
        Assert.Contains("token shape", outcome.AbortReason, StringComparison.Ordinal);
        Assert.Single(journal.Of("redaction.failure"));
    }

    [Theory]
    [InlineData("rest")]
    [InlineData("observation")]
    public async Task NetCord_JournalThatFailsDuringTheStep_StopsTheRunAndStillCleansUp(string kind)
    {
        // Once: a second write that succeeds must not hide the first one that did not.
        var failures = 0;

        var (outcome, stub, journal) = await RunThroughTheRealHandlerAsync(Answers("{}"), (k, step) =>
            k == kind && step == "2" && failures++ == 0
        );

        AssertStoppedAfterTheCallbackAndCleanedUp(outcome, stub);
        Assert.Contains("unexpected IOException: disk full", outcome.AbortReason, StringComparison.Ordinal);
        Assert.DoesNotContain(journal.Of("step.end"), e => e["step"]!.GetValue<string>() == "2");
    }

    [Fact]
    public void NetCord_Plan_ShowsTheRouteAndTheCall()
    {
        var text = PlanRenderer.Render(Plan());

        Assert.Contains("POST /interactions/{interaction}/{token}/callback?with_response=True", text, StringComparison.Ordinal);
        Assert.Contains(
            "via NetCord SendInteractionResponseAsync(DeferredMessage(SuppressNotifications), withResponse: true)",
            text,
            StringComparison.Ordinal
        );
    }
}
