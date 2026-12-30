using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Whole runs of UR-230 against a replica of a Discord, behind the guard of a real run.</summary>
public sealed class DirectMessageInviteEmojiRunTests
{
    private const string OtherGuild = "100000000000000005";
    private const string RolesToCheck =
        "check the nickname and every role of $Second in $G1 against what 0.m read, and give back what is missing";

    private static ProbeConfiguration WithOtherGuild() =>
        ProbeConfiguration.FromPairs([
            .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Guilds:G5", OtherGuild),
        ]);

    [Fact]
    public async Task Run_Ur230_EveryAnswerAsExpected_EveryRequestAndWindowMatches()
    {
        var run = await ThreadRun.PlayAsync("UR-230", configuration: WithOtherGuild());

        var requests = run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest).ToList();
        Assert.Equal([], requests.Select(step => step.Number).Where(number => run.RestVerdict(number) != "match"));
        Assert.Equal(
            [],
            run.Plan.Steps.Where(step => step.Dispatches is not null)
                .Select(step => step.Number)
                .Where(number => run.WindowVerdict(number) != "match")
        );
        Assert.Equal([], run.Plan.Steps.Where(step => step.Human is not null).Select(step => step.Number).Except(run.Asked));
        Assert.Equal([RolesToCheck], run.Pending);
    }

    // Coming back gives nothing back by itself: the roles stay to be checked, whichever join was made.
    [Theory]
    [InlineData("2.a")]
    [InlineData("2.f")]
    public async Task Run_Ur230_AJoinIsSkipped_TheRolesStayToBeChecked(string skipped)
    {
        var run = await ThreadRun.PlayAsync("UR-230", skipped);

        Assert.Contains(RolesToCheck, run.Pending);
    }

    // The two roles are on the invite $Second uses the second time: no gesture is added for them.
    [Fact]
    public async Task Run_Ur230_TheSecondInvite_GivesTwoRolesOfTheRun_OneDeletedBeforeTheArrival()
    {
        var run = await ThreadRun.PlayAsync("UR-230");

        var invite = run.Requests.Single(request => request.Step == "2.e").Body!;
        var deleted = run.Requests.Single(request => request.Step == "2.ed").Path;
        var roles = JsonNode.Parse(invite)!["role_ids"]!.AsArray().Select(role => role!.GetValue<string>()).ToList();
        Assert.Equal(2, roles.Count);
        Assert.EndsWith("/roles/" + roles[1], deleted, StringComparison.Ordinal);
        var sent = run.Done.ToList();
        Assert.True(sent.IndexOf("2.ed") < sent.IndexOf("2.f"));
        Assert.Equal(["1.close", "1.j", "1.leave", "1.t", "2.a", "2.f", "2.h", "3.k"], run.Asked.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Run_Ur230_TheSecondArrivalIsSkipped_ItsRolesAreNotRead_AndTheInvitesStillAre()
    {
        var run = await ThreadRun.PlayAsync("UR-230", "2.f");

        Assert.DoesNotContain("2.fm", run.Sent);
        Assert.All("2.ga,2.gc,2.gd,2.ge,2.gf".Split(','), step => Assert.Contains(step, run.Sent));
        Assert.Contains(RolesToCheck, run.Pending);
    }

    // What the invite gives is judged without Manage Server: nothing authenticates that read.
    [Fact]
    public void Plan_Ur230_TheRolesOfTheInvite_AreReadWithoutAuthentication()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-230")!);

        Assert.Equal(ProbeAuth.None, plan.Steps.Single(step => step.Number == "2.ga").Request!.Auth);
        Assert.Equal(StepTrigger.NotAutomated, plan.Steps.Single(step => step.Number == "2.gb").Trigger);
    }

    // The same code returned for both: said by the answer, and nothing is counted on it.
    [Fact]
    public async Task Run_Ur230_TheInviteWithTheRoleIsReturnedAgain_TheCodesAreNotCounted()
    {
        var run = await ThreadRun.PlayAsync("UR-230", arrange: replica =>
            replica.Rewrites["2.gd"] = answer => answer["roles"] = new JsonArray(new JsonObject { ["id"] = replica.IdOf("{role}") })
        );

        Assert.Equal("mismatch", run.RestVerdict("2.gd"));
        Assert.DoesNotContain("2.ge", run.Sent);
    }

    // A reduced followup says something only once the permission is shown to be back.
    [Fact]
    public async Task Run_Ur230_ThePermissionIsNotShownBack_NothingIsReadAsDecidedAtTheCommand()
    {
        var run = await ThreadRun.PlayAsync("UR-230", configuration: WithOtherGuild(), arrange: replica =>
            replica.Rewrites["3.v"] = answer => answer["content"] = "probe :probe_ext:"
        );

        Assert.Contains("3.u", run.Sent);
        Assert.All("3.x,3.y".Split(','), step => Assert.DoesNotContain(step, run.Sent));
    }

    // Both writes of the token come after every step that needs the denial.
    [Fact]
    public async Task Run_Ur230_ThePermissionIsGivenBack_AfterEveryStepUnderTheDenial_WithoutAnyGesture()
    {
        var run = await ThreadRun.PlayAsync("UR-230", configuration: WithOtherGuild());

        var sent = run.Done.ToList();
        Assert.All("3.a,3.p,3.q,3.s".Split(','), step => Assert.True(sent.IndexOf(step) < sent.IndexOf("3.u")));
        Assert.Equal("3.k", run.Asked[^1]);
    }

    // The point gives two cases for the managed role; the run plays the one of a bot that has no higher role: refused.
    [Fact]
    public async Task Run_Ur230_TheManagedRoleIsAccepted_IsTheNamedAlternative()
    {
        var run = await ThreadRun.PlayAsync("UR-230", arrange: replica => replica.Overrides["2.gf"] = Replies.Json(200, "{}"));

        Assert.Equal("accepted, the managed role left out", run.Fixture.Expectations("2.gf").Single()["alternative"]!.GetValue<string>());
    }

    // --steps 2 adds the read of the bot's role that 2.gf names.
    [Fact]
    public void Selection_Ur230_Step2_ReadsTheRoleOfTheBot()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-230")!);

        var steps = plan.Selection(["0.connect", "1", "2"]).Steps.Select(step => step.Number).ToList();

        Assert.Contains("0.o", steps);
    }

    // What the leave loses is recorded even when --steps does not take the reads that give it back.
    [Theory]
    [InlineData("1.leave")]
    [InlineData("2.f")]
    public void Selection_Ur230_ALeave_RecordsTheMemberFirst(string leave)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-230")!);

        var steps = plan.Selection(["0.connect", leave]).Steps.Select(step => step.Number).ToList();

        Assert.True(steps.IndexOf("0.m") >= 0 && steps.IndexOf("0.m") < steps.IndexOf(leave));
    }

    // An administrator keeps the emoji whatever the overwrite says: nothing is judged under it.
    [Fact]
    public async Task Run_Ur230_TheBotIsAdministrator_NothingUnderTheOverwriteIsSent()
    {
        var run = await ThreadRun.PlayAsync("UR-230", configuration: WithOtherGuild(), arrange: replica =>
            replica.Overrides["3.0b"] = Replies.Json(200, "[]")
        );

        Assert.All("3.d,3.dr,3.a,3.e,3.h,3.l,3.n,3.p,3.q,3.s".Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.DoesNotContain("3.k", run.Asked);
    }

    // The answers of the command and the followup do not stay in the direct message of $Second.
    [Fact]
    public async Task Run_Ur230_WhatTheBotWroteInTheDirectMessage_IsDeleted()
    {
        var run = await ThreadRun.PlayAsync("UR-230");

        var messages = run.Requests.Single(request => request.Step == "1.b").Path + "/";
        var deleted = run.Requests.Count(request =>
            request.IsCleanup && request.Method == HttpMethod.Delete && request.Path.StartsWith(messages, StringComparison.Ordinal)
        );
        // The old message, the two answers of the command, the followup and the message of 2.i.
        Assert.Equal(5, deleted);
    }

    // Without Guilds:G5 there is no external emoji: what does not write it still runs.
    [Fact]
    public async Task Run_Ur230WithoutG5_WhatDoesNotWriteTheExternalEmojiIsSent()
    {
        var run = await ThreadRun.PlayAsync("UR-230");

        Assert.All("3.0,3.c,3.a,3.b,3.t,3.e,3.h,3.m".Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.All("2.i,3.d,3.q,3.s".Split(','), step => Assert.Contains(step, run.Sent));
    }

    // With the direct messages still open, a 200 would read as "Discord accepts a closed direct message".
    [Fact]
    public async Task Run_Ur230_TheClosingIsSkipped_ExactlyWhatSupposesClosedDirectMessagesIsHeld()
    {
        var whole = await ThreadRun.PlayAsync("UR-230");

        var run = await ThreadRun.PlayAsync("UR-230", "1.close");

        Assert.Equal("1.d,1.e,1.f,1.g,1.h,1.i,1.j,1.k,1.kr,1.l,1.m".Split(',').Order(), whole.Done.Except(run.Done).Order());
    }

    // The requests of an account without a common guild mean something else while it is still a member.
    [Fact]
    public async Task Run_Ur230_TheLeaveIsSkipped_NothingIsSentAsIfItHadLeft()
    {
        var run = await ThreadRun.PlayAsync("UR-230", "1.leave");

        Assert.All("1.n,1.o,1.p,1.q,1.r,1.s".Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.Contains("2.0", run.Sent);
    }

    // $Second may be left out of $G1: the run says so, whichever gesture was not made.
    [Fact]
    public async Task Run_Ur230_TheLastJoinIsSkipped_TheRejoinIsListed()
    {
        var run = await ThreadRun.PlayAsync("UR-230", "2.f");

        Assert.Contains(run.Pending, gesture => gesture.StartsWith("$Second left $G1", StringComparison.Ordinal));
        Assert.DoesNotContain("2.g", run.Sent);
    }

    // Only the message that goes through proves the direct messages are open again.
    [Fact]
    public void Plan_Ur230_TheDirectMessagesAreShownOpenByAMessageThatGoesThrough()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-230")!);
        var proofs = plan.Steps.Where(step =>
            step.Undos?.Undoes.Any(undo => undo.Gesture.Contains("closed", StringComparison.Ordinal)) == true
        );

        var proof = Assert.Single(proofs);
        Assert.Equal(StepTrigger.Rest, proof.Trigger);
        Assert.Equal(200, proof.Expectation!.Status);
    }

    [Fact]
    public void Render_EmojiOfAText_IsWrittenInsideTheString()
    {
        var emoji = new ScenarioBuilder().Unknown;

        var body = (ProbeJson)$$"""{"content":"a {{new EmojiText(emoji, "wave")}} b"}""";

        Assert.Equal("""{"content":"a <:wave:1> b"}""", body.RenderForPlan());
        Assert.Equal([emoji], body.References);
        Assert.Empty(body.Mentions);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("two words")]
    [InlineData("wave:1>")]
    public void EmojiText_ANameNoEmojiHas_IsRefused(string name)
    {
        Assert.Throws<ScenarioException>(() => new EmojiText(new ScenarioBuilder().Unknown, name));
    }

    // Written by hand, the ID of an emoji is a literal ID like any other.
    [Fact]
    public void Json_ALiteralEmojiId_IsRefused()
    {
        var body = ProbeJson.FromLiteral("""{"content":"<:wave:123456789012345678>"}""");

        var refusal = Assert.Throws<ScenarioException>(() => new ScenarioBuilder().Step("1", "a").Json(body));

        Assert.DoesNotContain("123456789012345678", refusal.Message, StringComparison.Ordinal);
    }
}
