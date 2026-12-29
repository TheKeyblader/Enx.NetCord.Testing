using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The review of MP-PERM-02: what is masked by where it sits on the Gateway, the destructive part of UR-088, and the gestures of
/// UR-216 that end on the state they ask for only.
/// </summary>
public sealed class PathMaskTests
{
    [Theory]
    [InlineData("INVITE_CREATE", """{"channel_id":"1","code":"abc1234"}""")]
    [InlineData("INVITE_DELETE", """{"channel_id":"1","code":"abc1234"}""")]
    [InlineData("GUILD_UPDATE", """{"id":"1","vanity_url_code":"abc1234"}""")]
    public void Frame_AShortCodeOrAVanityCode_IsNeitherRegisteredNorWritten(string type, string data)
    {
        var fixture = new GatewayFixture();
        var journal = new MemoryJournal();
        var frame = GatewayFrame.Parse(Wire.Dispatch(type, 3, data));

        fixture.Runtime.RegisterSecrets(frame);
        GatewayJournal.Frame(journal.Writer, "1", null, "bot", 1, 0, "netcord", "in", frame);

        Assert.DoesNotContain("abc1234", journal.Text, StringComparison.Ordinal);
        Assert.Contains("<redacted:", journal.Text, StringComparison.Ordinal);
    }

    // A change of an audit log entry: whatever its length, the code is one of its two values.
    [Fact]
    public void Frame_AnAuditLogChangeOfACode_WritesNeitherValue()
    {
        var journal = new MemoryJournal();
        var frame = GatewayFrame.Parse(
            Wire.Dispatch(
                "GUILD_AUDIT_LOG_ENTRY_CREATE",
                3,
                """
                {"changes":[{"key":"code","old_value":"abc1234","new_value":"abcdefgh12"},
                {"key":"vanity_url_code","old_value":"old-server","new_value":"new-server"},
                {"key":"name","new_value":"kept"}]}
                """
            )
        );

        GatewayJournal.Frame(journal.Writer, "1", null, "bot", 1, 0, "netcord", "in", frame);

        Assert.All(["abc1234", "abcdefgh12", "old-server", "new-server"], secret =>
            Assert.DoesNotContain(secret, journal.Text, StringComparison.Ordinal)
        );
        Assert.Contains("kept", journal.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_Ur088Step8_IsDestructive_AndReadsWhatItReplaces()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-088")!);

        Assert.Equal(
            ["8.c", "8.e", "8.h", "8.k"],
            plan.Steps.Where(step => step.Costs.Any(cost => cost is DestructiveCost)).Select(step => step.Number)
        );
        Assert.True(CostAnalyzer.Analyze(plan).RequiresTypedConfirmation);
        Assert.Equal("system_channel_id", Assert.Single(plan.Steps.Single(s => s.Number == "8.a").Observes).Path);
        Assert.Equal("afk_channel_id", Assert.Single(plan.Steps.Single(s => s.Number == "8.f").Observes).Path);
    }

    // The bot's role is read at position 5 before the drag, and at 5 again once the other role is above it.
    [Theory]
    [InlineData("4.b", "permissions", "\"32\"", "\"0\"")]
    [InlineData("4.e", "permissions", "\"0\"", "\"32\"")]
    [InlineData("2.e", "permissions", "\"256\"", "\"0\"")]
    [InlineData("2.h", "position", "5", "1")]
    [InlineData("2.k", "position", "5", "6")]
    [InlineData("2.off", "permissions", "\"0\"", "\"268435456\"")]
    [InlineData("2.on", "permissions", "\"268435456\"", "\"0\"")]
    public void Gesture_Ur216_EndsOnTheStateItAsksFor(string step, string field, string wanted, string other)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-216")!);
        var completion = Assert.IsType<EventCompletion>(plan.Steps.Single(s => s.Number == step).Human!.Completion);
        bool Ends(string value) =>
            completion.Matcher.Conditions.All(condition =>
                ExpectationEvaluator.CheckBody(
                    condition,
                    JsonNode.Parse($$$"""{"role":{"id":"7","{{{field}}}":{{{value}}}}}"""),
                    reference => reference.Label is "{botBefore}" or "{botUnder}" ? "5" : "7"
                )
                    is null
            );

        Assert.True(Ends(wanted));
        Assert.False(Ends(other));
    }
}
