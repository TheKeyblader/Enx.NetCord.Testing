using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur011ScenarioTests
{
    private static string Sf(int n) => (600000000000000000L + n).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string Theirs = Sf(1);
    private static readonly string Message = Sf(2);
    private static readonly string Throwaway = Sf(3);
    private static readonly string[] Pagination = [Sf(11), Sf(12), Sf(13), Sf(14), Sf(15), Sf(16), Sf(17)];
    private static readonly string Category = Sf(21);
    private static readonly string Forum = Sf(22);
    private static readonly string News = Sf(23);
    private static readonly string Media = Sf(24);
    private static readonly string Announcement = Sf(25);

    private static ProbeRestResponse Error(int status, int code, string message) =>
        Replies.Json(status, new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString());

    /// <summary>A 400 <c>50035</c> whose field is a dotted path, written as the nested tree Discord sends.</summary>
    private static ProbeRestResponse Form(string path, string code, string message)
    {
        JsonObject leaf = new() { ["_errors"] = new JsonArray(new JsonObject { ["code"] = code, ["message"] = message }) };
        var node = leaf;
        foreach (var part in path.Split('.').Reverse())
        {
            node = new JsonObject { [part] = node };
        }

        return Replies.Json(
            400,
            new JsonObject
            {
                ["code"] = 50035,
                ["message"] = "Invalid Form Body",
                ["errors"] = node,
            }.ToJsonString()
        );
    }

    private static ProbeRestResponse Messages(params string[] ids) =>
        Replies.Json(200, new JsonArray([.. ids.Select(id => (JsonNode)new JsonObject { ["id"] = id })]).ToJsonString());

    /// <summary>The answers the scenario expects: the fake's, with the order of the checks of amendment 05C.</summary>
    private static ProbeRestResponse Conforming(ProbeRestRequest request)
    {
        if (request.Method == HttpMethod.Delete && request.IsCleanup)
        {
            return Replies.Json(200, "{}");
        }

        return request.Step switch
        {
            "setup" => Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}","type":0}"""),
            "0.a" => Replies.Json(200, $$"""{"id":"{{Ids.Dm}}","type":1}"""),
            "0.b" => Replies.Json(200, $$"""[{"id":"{{Theirs}}","author":{"id":"{{Ids.Operator}}"} }]"""),
            "0.c" => Replies.Json(200, $$"""{"id":"{{Message}}"}"""),
            "0.d" => Replies.Json(200, $$"""{"id":"{{Throwaway}}"}"""),
            "1.a" => Form("message_reference", "MESSAGE_REFERENCE_UNKNOWN_MESSAGE", "Unknown message"),
            "1.b" => Form("embeds", "MAX_EMBED_SIZE_EXCEEDED", "Embed size exceeds maximum size of 6000"),
            "1.c" => Form(
                "allowed_mentions.users",
                "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE",
                "Parse users and allowed users cannot both be specified."
            ),
            "1.d" => Form("allowed_mentions.parse.0", "BASE_TYPE_CHOICES", "Value must be one of ('users', 'roles', 'everyone')."),
            "1.e" => Form("embeds.0.url", "URL_TYPE_INVALID_URL", "Not a well formed URL."),
            "2.a" => Form("messages", "BASE_TYPE_ARRAY_UNIQUE", "Array values must be unique."),
            "2.b" => Error(400, 50034, "You can only bulk delete messages that are under 14 days old."),
            "2.c" => Error(403, 50003, "Cannot execute action on a DM channel"),
            "3" or "9.h" or "9.i" or "9.j" => Error(400, 50024, "Cannot execute action on this channel type"),
            "4.a" => Error(403, 50005, "Cannot edit a message authored by another user"),
            "4.b" => Error(400, 50006, "Cannot send an empty message"),
            "4.d" => Replies.Json(200, $$"""{"id":"{{Message}}"}"""),
            "5" or "10.b" => Error(404, 10003, "Unknown Channel"),
            "6" => Error(403, 50003, "Cannot execute action on a DM channel"),
            "7.a" or "7.b" or "7.c" or "7.d" or "7.e" or "7.f" or "7.g" => Replies.Json(
                200,
                $$"""{"id":"{{Pagination[request.Step[2] - 'a']}}"}"""
            ),
            "7.h" => Messages(Pagination[5], Pagination[4], Pagination[3], Pagination[2], Pagination[1]),
            "7.i" => Messages(Pagination[4], Pagination[3], Pagination[2], Pagination[1], Pagination[0], Throwaway, Message),
            "8" => Replies.Json(200, $$"""{"id":"{{Sf(9)}}","nonce":"123"}"""),
            "9.a" => Replies.Json(201, $$"""{"id":"{{Category}}","type":4}"""),
            "9.b" => Replies.Json(201, $$"""{"id":"{{Forum}}","type":15}"""),
            "9.c" => Replies.Json(201, $$"""{"id":"{{News}}","type":5}"""),
            "9.d" => Replies.Json(201, $$"""{"id":"{{Media}}","type":16}"""),
            "9.e" => Error(400, 50008, "Cannot send messages in a non-text channel"),
            "9.f" or "9.g" => Error(400, 40058, "Cannot send a message in a forum channel"),
            "9.k" => Replies.Json(200, $$"""{"id":"{{Announcement}}"}"""),
            "9.l" => Replies.Json(200, $$"""{"id":"{{Announcement}}","flags":1}"""),
            "9.m" => Error(400, 40033, "This message has already been crossposted"),
            "9.n" => Error(404, 10008, "Unknown Message"),
            "10.a" => Error(403, 50001, "Missing Access"),
            "10.c" => Form("content", "BASE_TYPE_BAD_TYPE", "Not a well formed string."),
            _ => Error(500, 0, "the replica has no answer for step " + request.Step),
        };
    }

    [Fact]
    public async Task RunAsync_Ur011AgainstAConformingDiscord_EveryStepMatchesButTheOneNotAutomated()
    {
        var harness = ScenarioHarness.Create(Conforming);
        var plan = ScenarioPlans.Build(new Ur011Messages());

        var outcome = await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.Equal("inconclusive", verdicts["4.c"]);
        Assert.All(verdicts.Where(v => v.Key != "4.c"), v => Assert.True(v.Value == "match", $"step {v.Key}: {v.Value}"));
        Assert.Equal(plan.Steps.Count, verdicts.Count);
        Assert.Empty(outcome.CleanupFailures);

        // Reverse order of creation; the temporary channel goes last.
        Assert.Equal(
            ["/channels/{media}", "/channels/{news}", "/channels/{forum}", "/channels/{category}", "/channels/{dm}", "{channel}"],
            harness.Journal.Of("cleanup").Select(c => c["resource"]!.GetValue<string>())
        );
        Assert.Equal($"/channels/{Ids.TempChannel}", harness.Transport.Requests[^1].Path);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.Contains(Ids.CH1, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_Ur011_ReadsAroundAndBeforeWithTheCapturedMessages()
    {
        var harness = ScenarioHarness.Create(Conforming);

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur011Messages()),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(
            [new KeyValuePair<string, string>("limit", "5"), new KeyValuePair<string, string>("around", Pagination[3])],
            harness.Request("7.h").Query
        );
        Assert.Equal(
            [new KeyValuePair<string, string>("before", Pagination[5]), new KeyValuePair<string, string>("after", Pagination[1])],
            harness.Request("7.i").Query
        );
    }

    [Fact]
    public async Task RunAsync_Ur011_SendsTheOversizedEmbedWithEveryPieceWithinItsOwnLimit()
    {
        var harness = ScenarioHarness.Create(Conforming);

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur011Messages()),
            ScenarioHarness.Settings(["0", "1.b"]),
            TestContext.Current.CancellationToken
        );

        var embed = JsonNode.Parse(harness.Request("1.b").Body!)!["embeds"]![0]!;
        var fields = embed["fields"]!.AsArray();
        var total =
            embed["title"]!.GetValue<string>().Length
            + embed["description"]!.GetValue<string>().Length
            + fields.Sum(f => f!["name"]!.GetValue<string>().Length + f["value"]!.GetValue<string>().Length);
        Assert.True(total > 6000, $"{total} characters");
        Assert.True(embed["title"]!.GetValue<string>().Length <= 256);
        Assert.True(embed["description"]!.GetValue<string>().Length <= 4096);
        Assert.All(fields, f =>
        {
            Assert.True(f!["name"]!.GetValue<string>().Length <= 256);
            Assert.True(f["value"]!.GetValue<string>().Length <= 1024);
        });
    }

    [Fact]
    public async Task RunAsync_Ur011WithoutAMessageOfTheOperatorInTheDm_TheStepsThatNeedItAreInconclusive()
    {
        var harness = ScenarioHarness.Create(request => request.Step == "0.b" ? Replies.Json(200, "[]") : Conforming(request));

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur011Messages()),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        var verdicts = harness.Verdicts();
        Assert.Equal("mismatch", verdicts["0.b"]);
        Assert.All(["2.c", "4.a", "6", "4.c"], step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.All(verdicts.Where(v => v.Key is not ("0.b" or "2.c" or "4.a" or "6" or "4.c")), v =>
            Assert.True(v.Value == "match", $"step {v.Key}: {v.Value}")
        );
        Assert.DoesNotContain(harness.Transport.Requests, r =>
            r.Path.Contains("/messages/bulk-delete", StringComparison.Ordinal) && r.Path.Contains(Ids.Dm, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task RunAsync_Ur011InAGuildWithoutCommunity_TheChannelsItRefusesLeaveTheirStepsInconclusiveAndNothingToDelete()
    {
        var harness = ScenarioHarness.Create(request =>
            request.Step is "9.b" or "9.c" or "9.d" ? Error(400, 50035, "Invalid Form Body") : Conforming(request)
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur011Messages()),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.All(["9.b", "9.c", "9.d"], step =>
        {
            Assert.Equal("mismatch", verdicts[step]);
            Assert.Equal("guild without the Community feature", harness.AlternativeOf(step));
        });
        Assert.All(["9.f", "9.g", "9.i", "9.k", "9.l", "9.m"], step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.All(["9.a", "9.e", "9.h", "9.j", "9.n"], step => Assert.Equal("match", verdicts[step]));
        Assert.Equal(
            ["/channels/{category}", "/channels/{dm}", "{channel}"],
            harness.Journal.Of("cleanup").Select(c => c["resource"]!.GetValue<string>())
        );
    }

    [Fact]
    public void Plan_Ur011_AsksForTheOperatorAndG1ButNoOptionalKey_AndHasNoLiteralId()
    {
        var plan = ScenarioPlans.Build(new Ur011Messages());

        Assert.Equal(["Channels:CH2", "Guilds:G1", "Users:Operator"], plan.Requires);
        Assert.Contains(plan.DeclaredCosts, c => c is DestructiveCost);
        Assert.Equal("4.c", plan.Steps.Single(s => s.Trigger == StepTrigger.NotAutomated).Number);
        Assert.DoesNotMatch(@"\d{15,}", PlanRenderer.Render(plan));
    }

    [Fact]
    public void Plan_Ur011_TheBulkDeleteOfTheDmNamesTheForeignMessageAndThePartialRerunIsRecalled()
    {
        var plan = ScenarioPlans.Build(new Ur011Messages());

        Assert.Contains(plan.Steps.Single(s => s.Number == "2.c").Expectation!.Alternatives, a =>
            a.Label == "foreign message refused" && a.Expectation.Status == 400
        );
        Assert.Contains(plan.Deviations, d =>
            d.Contains("2.c", StringComparison.Ordinal) && d.Contains("throwaway", StringComparison.Ordinal)
        );
        Assert.Contains(plan.Deviations, d => d.Contains("--steps 0,3", StringComparison.Ordinal));
        Assert.Contains("deviation a partial rerun (--steps) must include 0", PlanRenderer.Render(plan));
    }

    [Fact]
    public async Task RunAsync_Ur011_WhenTheFakeAnswersAsToday_Step5IsAMismatchThatNamesTheCurrentFake()
    {
        var harness = ScenarioHarness.Create(request =>
            request.Step == "5" ? Error(400, 50006, "Cannot send an empty message") : Conforming(request)
        );

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur011Messages()),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("mismatch", harness.Verdicts()["5"]);
        Assert.Equal("structure checked first (current fake, before PAR-ERR-03C)", harness.AlternativeOf("5"));
    }

    [Fact]
    public void Plan_Ur011_OrdersTheChecksOfAmendment05C()
    {
        var plan = ScenarioPlans.Build(new Ur011Messages());

        RestExpectation Of(string step) => plan.Steps.Single(s => s.Number == step).Expectation!;

        // E1: the channel before the form of the body; the old order is the named alternative.
        Assert.Equal((404, 10003), (Of("5").Status, Of("5").ErrorCode));
        // The routes have no route scope yet: the alternative is what the fake answers today (PAR-ERR-03C).
        var current = Assert.Single(Of("5").Alternatives);
        Assert.Equal("structure checked first (current fake, before PAR-ERR-03C)", current.Label);
        Assert.Equal((400, 50006), (current.Expectation.Status, current.Expectation.ErrorCode));
        Assert.Equal((403, 50001), (Of("10.a").Status, Of("10.a").ErrorCode));
        Assert.Contains(Of("10.a").Alternatives, a =>
            a.Label == "structure checked first (current fake, before PAR-ERR-03C)" && a.Expectation.ErrorCode == 50006
        );
        // E4: the query after the scope. E3: the message after the form.
        Assert.Equal((404, 10003), (Of("10.b").Status, Of("10.b").ErrorCode));
        Assert.Contains(Of("10.b").Alternatives, a =>
            a.Label == "query checked first (current fake, before PAR-ERR-03C)" && a.Expectation.Status == 400
        );
        Assert.Equal((400, 50035), (Of("10.c").Status, Of("10.c").ErrorCode));
        Assert.Contains(Of("10.c").Alternatives, a => a.Label == "message looked up first" && a.Expectation.ErrorCode == 10008);
    }
}
