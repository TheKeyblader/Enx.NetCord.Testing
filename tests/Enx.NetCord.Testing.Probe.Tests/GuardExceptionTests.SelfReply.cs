using System.Net;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The exception self-reply (ADR 0015, amendment 15G): rows 3.a to 3.e of the table.</summary>
public sealed partial class GuardExceptionTests
{
    private const string OtherTemp = "700000000000000004";

    private static SendExemption SelfReply => new(GuardExceptionKind.SelfReply, new HashSet<string>());

    private static string Cites => $$$"""{"content":"x","message_reference":{"message_id":"{{{Message}}}"}}""";

    private static string OfTheBot => $$$"""{"id":"{{{Message}}}","author":{"id":"{{{Ids.Bot}}}"}}""";

    // The bot writes Message, and the answer of Discord shows it.
    private static async Task<Rig> WithAMessageOfTheBotAsync(string? answer = null, string channel = Temp, bool knowBot = true)
    {
        var rig = new Rig(knowBot: knowBot) { Reply = answer ?? OfTheBot };
        await rig.SentAsync(HttpMethod.Post, $"/channels/{channel}/messages", """{"content":"mine"}""");
        rig.Reply = "{}";
        return rig;
    }

    private static async Task RefusedReplyAsync(Rig rig, string body, string reason, string channel = Temp)
    {
        var refusal = await rig.RefusedAsync(HttpMethod.Post, $"/channels/{channel}/messages", body, SelfReply);

        Assert.Contains(reason, refusal, StringComparison.Ordinal);
    }

    private const string Unproven = "only replies to a message this scenario created as the bot";

    // --- Row 3.e -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"content":"x","message_reference":{"message_id":"{m}"}}""")]
    [InlineData("""{"message_reference":{"message_id":{m},"channel_id":"{c}","type":0,"fail_if_not_exists":false}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}"},"allowed_mentions":{"parse":[],"replied_user":true}}""")]
    [InlineData(
        """{"message_reference":{"message_id":"{m}"},"allowed_mentions":{"parse":[],"users":[],"roles":null,"replied_user":true},"flags":4}"""
    )]
    public async Task Row3e_AReplyToAMessageTheRunCreatedAsTheBot_IsSent(string body)
    {
        var rig = await WithAMessageOfTheBotAsync();

        await rig.PostAsync(
            body.Replace("{m}", Message, StringComparison.Ordinal).Replace("{c}", Temp, StringComparison.Ordinal),
            SelfReply
        );
    }

    // --- Row 3.a: the author is not demonstrated ---------------------------------------------------------------------

    [Theory]
    [InlineData("""{"id":"{m}"}""")]
    [InlineData("""{"id":"{m}","author":null}""")]
    [InlineData("""{"id":"{m}","author":{}}""")]
    [InlineData("""{"id":"{m}","author":{"id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","author":{"id":"{b}","id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","author":{"id":"{b}"},"author":{"id":"{o}"}}""")]
    [InlineData("""{"id":"{m}","author":{"id":"{b}"},"webhook_id":"1"}""")]
    [InlineData("""{"id":"{m}","author":{"id":"{b}"},"webhook_id":null}""")]
    [InlineData("""{"id":"{o}","id":"{m}","author":{"id":"{b}"}}""")]
    [InlineData("""[{"id":"{m}","author":{"id":"{b}"}}]""")]
    [InlineData("""{"message":{"id":"{m}","author":{"id":"{b}"}}}""")]
    [InlineData("not json {m}")]
    public async Task Row3a_AnAnswerThatDoesNotShowTheBotAsTheAuthor_ProvesNothing(string answer)
    {
        var rig = await WithAMessageOfTheBotAsync(
            answer
                .Replace("{m}", Message, StringComparison.Ordinal)
                .Replace("{b}", Ids.Bot, StringComparison.Ordinal)
                .Replace("{o}", Outsider, StringComparison.Ordinal)
        );

        await RefusedReplyAsync(rig, Cites, Unproven);
    }

    [Fact]
    public async Task Row3a_ACreationThatDiscordRefused_ProvesNothing()
    {
        var rig = new Rig { Reply = OfTheBot, Status = HttpStatusCode.BadRequest };
        await rig.SendAsync(HttpMethod.Post, $"/channels/{Temp}/messages", """{"content":"mine"}""");

        await RefusedReplyAsync(rig, Cites, Unproven);
    }

    [Theory]
    [InlineData("GET", "/channels/{c}/messages/{m}")]
    [InlineData("PATCH", "/channels/{c}/messages/{m}")]
    [InlineData("POST", "/webhooks/{a}/{t}")]
    [InlineData("POST", "/channels/{c}/threads")]
    public async Task Row3a_TheAnswerOfAnotherRoute_ProvesNothing(string method, string route)
    {
        var rig = new Rig { Reply = OfTheBot };
        var path = route
            .Replace("{c}", Temp, StringComparison.Ordinal)
            .Replace("{m}", Message, StringComparison.Ordinal)
            .Replace("{a}", Ids.App, StringComparison.Ordinal)
            .Replace("{t}", Token, StringComparison.Ordinal);
        await rig.SentAsync(HttpMethod.Parse(method), path);
        rig.Reply = "{}";

        await RefusedReplyAsync(rig, Cites, Unproven);
    }

    [Fact]
    public async Task Row3a_AMessageOfAScenarioThatRanBefore_IsNoLongerProven()
    {
        var rig = await WithAMessageOfTheBotAsync();

        rig.Policy.BeginScenario();
        rig.Policy.TrustTemporaryChannel(Temp);

        await RefusedReplyAsync(rig, Cites, Unproven);
    }

    [Fact]
    public async Task Row3a_ACreationBeforeTheBotIsKnown_ProvesNothing()
    {
        var rig = await WithAMessageOfTheBotAsync(knowBot: false);

        rig.Policy.KnowBot(Ids.Bot);

        await RefusedReplyAsync(rig, Cites, Unproven);
    }

    [Fact]
    public async Task Row3a_AMessageOfAnotherChannel_IsNotProvenHere()
    {
        var rig = await WithAMessageOfTheBotAsync();
        rig.Policy.AllowCreated(OtherTemp);
        rig.Policy.TrustTemporaryChannel(OtherTemp);

        await RefusedReplyAsync(rig, Cites, Unproven, OtherTemp);
    }

    [Theory]
    [InlineData("""{"content":"x"}""")]
    [InlineData("""{"content":"x","message_reference":null}""")]
    [InlineData("""{"content":"x","message_reference":[{"message_id":"{m}"}]}""")]
    [InlineData("""{"content":"x","message_reference":"{m}"}""")]
    [InlineData("""{"message_reference":{}}""")]
    [InlineData("""{"message_reference":{"channel_id":"{c}"}}""")]
    [InlineData("""{"message_reference":{"message_id":null}}""")]
    [InlineData("""{"message_reference":{"message_id":["{m}"]}}""")]
    [InlineData("""{"message_reference":{"message_id":"{o}"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","message_id":"{o}"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{o}","message_id":"{m}"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","message_id":null}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","channel_id":"{o}"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","channel_id":null}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","channel_id":"{c}","channel_id":"{o}"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","type":1}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","type":null}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","type":"0"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}","type":0,"type":1}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}"},"message_reference":{"message_id":"{o}"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{o}"},"message_reference":{"message_id":"{m}"}}""")]
    [InlineData("""{"message_reference":{"message_id":"{m}"},"message_reference":null}""")]
    [InlineData("{")]
    [InlineData(null)]
    public async Task Row3a_ABodyThatIsNotAReplyToItself_IsRefused(string? body)
    {
        var rig = await WithAMessageOfTheBotAsync();

        await RefusedReplyAsync(
            rig,
            body
                ?.Replace("{m}", Message, StringComparison.Ordinal)
                .Replace("{c}", Temp, StringComparison.Ordinal)
                .Replace("{o}", Outsider, StringComparison.Ordinal)!,
            Unproven
        );
    }

    // --- Rows 3.b to 3.d ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("@everyone")]
    [InlineData("@here")]
    [InlineData("<@" + Ids.Bot + ">")]
    [InlineData("<@&" + Ids.Operator + ">")]
    [InlineData("<@" + Ids.Operator + ">")]
    public async Task Row3b_AMentionInTheText_IsRefused_EvenInert(string text)
    {
        var rig = await WithAMessageOfTheBotAsync();

        await RefusedReplyAsync(
            rig,
            $$$"""{"content":"{{{text}}}","message_reference":{"message_id":"{{{Message}}}"},{{{Inert}}}}""",
            "no mention in its text"
        );
    }

    [Theory]
    [InlineData(""" "allowed_mentions":{"parse":[]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":false} """)]
    [InlineData(""" "allowed_mentions":{"parse":["users"],"replied_user":true} """)]
    [InlineData(""" "allowed_mentions":{"replied_user":true} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":true,"users":["1"]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":true,"roles":["1"]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":true,"other":[]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":true,"replied_user":false} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":true,"parse":["users"]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":true},"allowed_mentions":{"parse":[]} """)]
    [InlineData(""" "allowed_mentions":null """)]
    [InlineData(""" "flags":4096 """)]
    [InlineData(""" "flags":"0" """)]
    [InlineData(""" "flags":0,"flags":4100 """)]
    public async Task Row3c_AnythingButARepliedUserPing_IsRefused(string fields)
    {
        var rig = await WithAMessageOfTheBotAsync();

        await RefusedReplyAsync(
            rig,
            $$$"""{"content":"x","message_reference":{"message_id":"{{{Message}}}"},{{{fields}}}}""",
            "does not suppress the notifications"
        );
    }

    [Fact]
    public async Task Row3d_AChannelTheRunDidNotCreate_IsRefused()
    {
        var rig = await WithAMessageOfTheBotAsync(channel: Ids.CH1);

        await RefusedReplyAsync(rig, Cites, "only writes in a temporary channel", Ids.CH1);
    }

    [Theory]
    [InlineData("PATCH", "/channels/{c}/messages/{m}")]
    [InlineData("POST", "/webhooks/{a}/{t}")]
    [InlineData("POST", "/channels/{c}/threads")]
    [InlineData("POST", "/interactions/{a}/{t}/callback")]
    public async Task SelfReply_OnAnotherRoute_IsRefused(string method, string route)
    {
        var rig = await WithAMessageOfTheBotAsync();
        var path = route
            .Replace("{c}", Temp, StringComparison.Ordinal)
            .Replace("{m}", Message, StringComparison.Ordinal)
            .Replace("{a}", Ids.App, StringComparison.Ordinal)
            .Replace("{t}", Token, StringComparison.Ordinal);

        var refusal = await rig.RefusedAsync(HttpMethod.Parse(method), path, Cites, SelfReply);

        Assert.Contains("does not apply to this route", refusal, StringComparison.Ordinal);
    }

    // --- The plan ----------------------------------------------------------------------------------------------------

    private static void SelfReplyStep(ScenarioBuilder s, string number)
    {
        var channel = s.TempTextChannel(s.Guild("G1"), "m");
        var cited = s.TempMessage(channel, "a");
        s.Step(number, "reply")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"content": "x", "message_reference": {"message_id": {{{cited}}} } }""")
            .KeepAllowedMentions()
            .SelfReply();
    }

    // The hash is that of the rendered plan: the line is part of it.
    [Fact]
    public void Build_SelfReplyOnAStepOfTheList_IsShownByThePlan() =>
        Assert.Contains("exception: self-reply", PlanRenderer.Render(Build("UR-153", s => SelfReplyStep(s, "1.b"))));

    [Theory]
    [InlineData("UR-153", "1.a")]
    [InlineData("UR-904", "1.b")]
    public void Build_SelfReplyOutsideTheList_IsAPlanError(string id, string number) =>
        Assert.Contains("closed list", Refusal(id, s => SelfReplyStep(s, number)));

    [Fact]
    public void Build_SelfReplyOnAnotherRoute_IsAPlanError() =>
        Assert.Contains(
            "self-reply goes on",
            Refusal("UR-153", s =>
                s.Step("1.b", "edit")
                    .Rest(HttpMethod.Patch, $"/channels/{s.Channel("CH1")}/messages/{s.Unknown}")
                    .Json(ProbeJson.FromLiteral("""{"content":"x"}"""))
                    .SelfReply()
            )
        );

    [Theory]
    [InlineData("""{"content":"@everyone","message_reference":{"message_id":"1"}}""")]
    [InlineData("""{"content":"x","message_reference":{"message_id":"1"},"allowed_mentions":{"parse":[]}}""")]
    public void Build_ASelfReplyTheGuardWouldSurelyRefuse_IsAPlanError(string body) =>
        Assert.Contains(
            "the guard would refuse",
            Refusal("UR-153", s =>
                s.Step("1.b", "reply")
                    .Rest(HttpMethod.Post, $"/channels/{s.Channel("CH1")}/messages")
                    .Json(ProbeJson.FromLiteral(body))
                    .KeepAllowedMentions()
                    .SelfReply()
            )
        );
}
