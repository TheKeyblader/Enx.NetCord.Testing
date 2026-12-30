using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Whole runs of the poll points (UR-104, UR-233) against a replica of a Discord, behind the guard of a real run.</summary>
public sealed class PollRunTests
{
    [Theory]
    [InlineData("UR-104")]
    [InlineData("UR-233")]
    public async Task Run_EveryAnswerAsExpected_EveryRequestAndWindowMatches(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        var requests = run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest && !step.OnRequest).ToList();
        Assert.NotEmpty(requests);
        Assert.Equal([], requests.Select(step => step.Number).Where(number => run.RestVerdict(number) != "match"));
        Assert.Equal(
            [],
            run.Plan.Steps.Where(step => step.Dispatches is not null && !step.OnRequest)
                .Select(step => step.Number)
                .Where(number => run.WindowVerdict(number) != "match")
        );
        Assert.Equal([], run.Plan.Steps.Where(step => step.Human is not null && !step.OnRequest).Select(s => s.Number).Except(run.Asked));
    }

    // Ending a poll and reading the voters of an answer other than 1 are refused by the guard: no step may try.
    [Theory]
    [InlineData("UR-104")]
    [InlineData("UR-233")]
    public async Task Run_APollScenario_NeverEndsAPoll(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        Assert.DoesNotContain(run.Requests, request => request.Path.EndsWith("/expire", StringComparison.Ordinal));
    }

    // The hour of a natural end is only spent when --steps names it.
    [Fact]
    public void Plan_Ur233_TheNaturalEnd_IsSentOnRequestOnly()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-233")!);

        Assert.DoesNotContain(plan.Select(null), step => step.OnRequest);
        var selection = plan.Selection(["0.connect", "3", "4"]);
        Assert.Equal(
            ["3.0", "3.a", "4.0", "4.w", "4.c", "3.e", "3.b0", "3.b", "3.v", "3.w", "3", "3.t", "3.f", "4"],
            selection.Steps.Where(step => step.OnRequest).Select(step => step.Number)
        );
    }

    private static readonly string[] NaturalEndSelection = ["0.connect", "3", "4"];

    // The fake writes six fields: the emoji ID is the last one.
    [Fact]
    public async Task Run_Ur233_TheNaturalEndWithSixFields_EveryRequestMatches()
    {
        var run = await ThreadRun.PlayAsync("UR-233", steps: NaturalEndSelection);

        Assert.Equal(["3.v"], run.Asked);
        Assert.Equal(
            [],
            run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest && step.OnRequest)
                .Select(step => step.Number)
                .Where(number => run.RestVerdict(number) != "match")
        );
        Assert.Equal("match", run.WindowVerdict("3"));
    }

    [Fact]
    public async Task Run_Ur233_TheNaturalEndWithEightFields_TheAlternativeIsNamed()
    {
        PlanReplica? seen = null;
        var run = await ThreadRun.PlayAsync("UR-233", steps: NaturalEndSelection, arrange: replica =>
        {
            seen = replica;
            replica.Rewrites["3.f"] = body =>
            {
                var fields = body[0]!["embeds"]![0]!["fields"]!.AsArray();
                fields.Add(new JsonObject { ["name"] = "victor_answer_emoji_name", ["value"] = seen.IdOf("{emojiName3e}") });
                fields.Add(new JsonObject { ["name"] = "victor_answer_emoji_animated", ["value"] = "true" });
            };
        });

        Assert.Equal("the name and the animation are written", (string?)run.Fixture.Expectations("3.f").Single()["alternative"]);
    }

    // Without the emoji, only the vote and the fields of the emoji are lost: the plain poll ends and is read all the same.
    [Fact]
    public async Task Run_Ur233_TheNaturalEndWithoutTheEmoji_ThePlainPollIsStillRead()
    {
        var run = await ThreadRun.PlayAsync("UR-233", steps: NaturalEndSelection, arrange: replica =>
            replica.Overrides["3.e"] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
        );

        Assert.Empty(run.Asked);
        Assert.All("3.b0,3.b,3.f".Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.All("3.a,3,3.t,4".Split(','), step => Assert.Equal("match", run.RestVerdict(step)));
        Assert.Equal("match", run.WindowVerdict("3"));
    }

    // Without Create Expressions the emoji is not created: nothing that carries it is sent, the unknown ID still is.
    [Fact]
    public async Task Run_Ur233_TheEmojiIsNotCreated_WhatCarriesItIsNotSent()
    {
        var run = await ThreadRun.PlayAsync("UR-233", arrange: replica =>
            replica.Overrides["12.0"] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
        );

        Assert.All("12,12.r,12.w".Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.Contains("12.u", run.Sent);
    }

    // The fake echoes the emoji it was given; a Discord that completes it is the alternative the point names, not a mismatch.
    [Fact]
    public async Task Run_Ur233_DiscordCompletesTheEmojiOfAnAnswer_TheAlternativeIsNamed()
    {
        PlanReplica? seen = null;
        var run = await ThreadRun.PlayAsync("UR-233", arrange: replica =>
        {
            seen = replica;
            replica.Rewrites["12"] = body =>
            {
                var emoji = body["poll"]!["answers"]![0]!["poll_media"]!["emoji"]!;
                emoji["name"] = seen.IdOf("{emojiName120}");
                emoji["animated"] = true;
            };
        });

        Assert.Equal("Discord completes name and animated", (string?)run.Fixture.Expectations("12").Single()["alternative"]);
    }

    // The conversion to components V2 would take the poll away: it is the last edit of its message.
    [Theory]
    [InlineData("1.a", "1")]
    [InlineData("1.d", "1")]
    [InlineData("1.m", "1.n")]
    public void Plan_Ur233_TheConversion_IsTheLastEditOfItsMessage(string edit, string conversion)
    {
        var numbers = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-233")!).Steps.Select(step => step.Number).ToList();

        Assert.True(numbers.IndexOf(edit) < numbers.IndexOf(conversion));
    }

    // One case for each gesture of a run without --steps: a gesture that was skipped holds back exactly what reads its effect, so
    // that nothing of it matches without it, and no window that opens at it judges anything.
    [Theory]
    [InlineData("5.run", "5,1.i,1.j,1.k,1.l,1.m,1.n,11.a", "")]
    [InlineData("11.run", "11.f0,11.f,11.e0,11.e,11.g0,11.g1,11.g", "")]
    [InlineData("11.run2", "11.d0,11.d", "")]
    [InlineData("1.o0", "1.o,11.b0,11.b", "")]
    [InlineData("2.h", "2.p,2.b,2.e,2.r,2.t", "")]
    [InlineData("2.e", "2.r,2.t", "2.e")]
    [InlineData("8.a", "8.r,7.o,8.b,8.s,8.c,7,7.l,7.p,8", "8.a")]
    [InlineData("7.v", "7.o,8.s,7,7.l,7.p,8", "7.v")]
    [InlineData("8.b", "8.s,8.c,7,7.l,7.p,8", "8.b")]
    [InlineData("8.c", "7,7.l,7.p,8", "8.c")]
    [InlineData("8.h3", "8.h", "8.h")]
    [InlineData("9.v", "9.1,9.a,9,9.r,9.b,9.c", "")]
    [InlineData("9.a", "9,9.r", "9")]
    [InlineData("9.b", "9.c", "9.c")]
    public async Task Run_Ur233_AGestureSkipped_ExactlyWhatRestsOnItIsNotSent(string skipped, string held, string unjudged)
    {
        var whole = await ThreadRun.PlayAsync("UR-233");

        var run = await ThreadRun.PlayAsync("UR-233", skipped);

        Assert.Equal(held.Split(',').Order(), whole.Done.Except(run.Done).Order());
        Assert.DoesNotContain(unjudged.Split(',', StringSplitOptions.RemoveEmptyEntries), step =>
            run.WindowVerdict(step) is not ("inconclusive" or "not sent")
        );
    }

    // Every gesture of a run without --steps has its case above.
    [Fact]
    public void Plan_Ur233_EveryGesture_HasItsSkippedCase()
    {
        var gestures = ScenarioPlans
            .Build(ScenarioCatalog.Default.Find("UR-233")!)
            .Select(null)
            .Where(step => step.Human is not null)
            .Select(step => step.Number);
        var cases = typeof(PollRunTests)
            .GetMethod(nameof(Run_Ur233_AGestureSkipped_ExactlyWhatRestsOnItIsNotSent))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(attribute => (string)attribute.Data[0]!);

        Assert.Equal(gestures.Order(), cases.Order());
    }

    // A message of $Operator that is not a poll ends the gesture: it is read back before anything is done to it.
    [Fact]
    public async Task Run_Ur233_TheMessageOfTheOperatorIsNoPoll_NothingIsDoneToIt()
    {
        var run = await ThreadRun.PlayAsync("UR-233", arrange: replica => replica.Overrides["2.p"] = Replies.Json(200, "{}"));

        Assert.All("2.b,2.r,2.t".Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.DoesNotContain("2.e", run.Asked);
    }

    // The reads before 11.e and 11.g1 hold back what only means something on a response still pending.
    [Theory]
    [InlineData("11.e0", "11.e")]
    [InlineData("11.g0", "11.g1,11.g")]
    public async Task Run_Ur233_TheResponseIsNoLongerPending_WhatCompletesItIsNotSent(string read, string held)
    {
        var run = await ThreadRun.PlayAsync("UR-233", arrange: replica => replica.Overrides[read] = Replies.Json(200, """{"flags":0}"""));

        Assert.All(held.Split(','), step => Assert.DoesNotContain(step, run.Sent));
    }
}
