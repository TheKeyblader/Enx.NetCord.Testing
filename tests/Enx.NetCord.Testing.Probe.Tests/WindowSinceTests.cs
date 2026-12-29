using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary><c>ExpectDispatchesSince</c>: a window opened at an earlier step and judged on the step that proves what it did.</summary>
public sealed class WindowSinceTests
{
    private const string Typing = "TYPING_START";

    // "1" provokes, "2" reads and judges what came since "1".
    private static ProbePlan Plan(Action<DispatchWindowBuilder> window) =>
        GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            var channel = s.Channel("CH1");
            s.Step("0.connect", "connect").Connect(bot);
            // With its own window: what it provokes has arrived when "1" starts.
            s.Step("0.a", "before")
                .Rest(HttpMethod.Put, $"/channels/{channel}/typing")
                .Expect(Expect.Status(204))
                .ExpectDispatches(bot, before => before.Never("NOTHING"));
            s.Step("1", "act").Rest(HttpMethod.Put, $"/channels/{channel}/typing").Expect(Expect.Status(204));
            s.Step("2", "prove")
                .Rest(HttpMethod.Get, $"/channels/{channel}")
                .Expect(Expect.Status(200))
                .ExpectDispatchesSince("1", bot, window);
        });

    private static async Task<GatewayFixture> RunAsync(ProbePlan plan, string provoking, Action<ScriptedWebSocketConnection> provoke)
    {
        var fixture = new GatewayFixture();
        ScriptedGatewayClient? created = null;
        var inner = fixture.ScriptedClient(null);
        fixture.Transports.Client = (spec, capture) => created = (ScriptedGatewayClient)inner(spec, capture);
        await fixture.RunAsync(plan, request =>
        {
            if (request.Step == provoking)
            {
                provoke(created!.Servers[0]);
            }

            return request.Method == HttpMethod.Get ? Replies.Json(200, "{}") : Replies.Empty(204);
        });
        return fixture;
    }

    private static string Window(GatewayFixture fixture) =>
        fixture.Expectations("2").Single(e => e["subject"]!.GetValue<string>() == "gateway")["verdict"]!.GetValue<string>();

    [Theory]
    [InlineData("1", "mismatch")]
    // What came before the origin is not in the window.
    [InlineData("0.a", "match")]
    public async Task Since_AForbiddenDispatch_IsSeenFromTheOriginOnward(string provoking, string expected)
    {
        var fixture = await RunAsync(Plan(window => window.Never(Typing)), provoking, server =>
            server.Push(Wire.Dispatch(Typing, 3, "{}"))
        );

        Assert.Equal(expected, Window(fixture));
    }

    // Neither a silence nor the alternative that names one is concluded across a lost connection.
    [Fact]
    public async Task Since_AConnectionEndedSinceTheOrigin_ASilenceIsNotConcluded()
    {
        var fixture = await RunAsync(
            Plan(window => window.InOrder(Dispatch.Named(Typing)).Or("nothing is sent", other => other.Never(Typing))),
            "1",
            server => server.PushClose(4000, "unknown error")
        );

        Assert.Equal("inconclusive", Window(fixture));
    }

    [Fact]
    public async Task Since_TheOriginNotSelected_IsInconclusive()
    {
        var plan = Plan(window => window.Never(Typing));
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.ScriptedClient(null);

        await fixture.RunAsync(plan, _ => Replies.Json(200, "{}"), ["2"]);

        Assert.Equal("inconclusive", Window(fixture));
    }

    [Fact]
    public void Since_ThePlan_NamesTheOrigin()
    {
        var text = PlanRenderer.Render(Plan(window => window.Never(Typing)));

        Assert.Contains("dispatches on bot since step 1, window", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nowhere", "is not declared before it")]
    [InlineData("3", "is not declared before it")]
    [InlineData("0.connect", "does nothing to watch")]
    [InlineData("0.early", "is not connected at step")]
    public void Since_AnOriginThatCannotOpenAWindow_IsRefused(string origin, string why)
    {
        var refused = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var bot = s.Gateway("bot", GatewayIntents.Guilds);
                var channel = s.Channel("CH1");
                s.Step("0.early", "not connected yet").Rest(HttpMethod.Put, $"/channels/{channel}/typing");
                s.Step("0.connect", "connect").Connect(bot);
                s.Step("2", "prove")
                    .Rest(HttpMethod.Get, $"/channels/{channel}")
                    .ExpectDispatchesSince(origin, bot, window => window.Never(Typing));
                s.Step("3", "later").Rest(HttpMethod.Put, $"/channels/{channel}/typing");
            })
        );

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }
}
