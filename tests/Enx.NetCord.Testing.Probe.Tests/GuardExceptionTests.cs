using System.Collections;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The named exceptions and the guard of the mentions (ADR 0015, amendments 15F and 15G; "Exceptions nommées et garde des mentions"
/// of docs/technical/probe.md). Every refusal goes through the real <see cref="ProbeHttpHandler"/>: the stubbed network sees no
/// request.
/// </summary>
public sealed partial class GuardExceptionTests
{
    private const string Temp = Ids.TempChannel;
    private const string Message = "700000000000000001";
    private const string Dm = Ids.Dm;
    private const string Outsider = "700000000000000002";
    private const string Inert = """ "allowed_mentions":{"parse":[]} """;
    private const string Mention = "<@" + Ids.Operator + ">";

    // The token of an interaction, shaped like the real ones.
    private static readonly string Token = FakeTokens.Interaction();

    private static readonly string Callback = $"/interactions/{Ids.App}/{Token}/callback";
    private static readonly string Original = $"/webhooks/{Ids.App}/{Token}/messages/@original";

    private static SendExemption RealMentions => new(GuardExceptionKind.RealMentions, new HashSet<string> { Ids.Operator, Ids.Second });

    private static SendExemption SelfDm => new(GuardExceptionKind.SelfDirectMessage, new HashSet<string>());

    private sealed class Rig
    {
        public Rig(ProbeConfiguration? configuration = null, bool knowBot = true)
        {
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero));
            var journal = new MemoryJournal(time: time);
            journal.Redactor.Register(Token, "interaction-token");
            var runtime = new RestRuntime(
                journal.Redactor,
                new ProbeCredentials(journal.Redactor, FakeTokens.Bot()),
                TargetPolicy.From(configuration ?? Ids.Configuration()),
                "DiscordBot (https://example.com, 1.0.0)"
            )
            {
                Journal = journal.Writer,
                Pacing = TimeSpan.Zero,
            };
            Policy = runtime.Policy;
            if (knowBot)
            {
                Policy.KnowBot(Ids.Bot);
            }

            Policy.AllowCreated(Temp);
            Policy.TrustTemporaryChannel(Temp);
            Policy.AllowCaptured(Message);
            Policy.AllowCaptured(Outsider);
            Stub = new StubHandler(_ => StubHandler.Reply(Status, Reply));
            Transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(Stub, runtime, time)));
        }

        public TargetPolicy Policy { get; }

        public StubHandler Stub { get; }

        public HandlerRestTransport Transport { get; }

        /// <summary>The body every request that leaves is answered with.</summary>
        public string Reply { get; set; } = "{}";

        /// <summary>The status of that answer.</summary>
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public Task<ProbeRestResponse> SendAsync(
            HttpMethod method,
            string path,
            string? body = null,
            SendExemption? exemption = null,
            params ProbeFile[] files
        ) =>
            Transport.SendAsync(
                new ProbeRestRequest(method, path, path, [], [], body, ProbeAuth.Bot, "1") { Exemption = exemption, Files = files },
                TestContext.Current.CancellationToken
            );

        public async Task SentAsync(HttpMethod method, string path, string? body = null, SendExemption? exemption = null)
        {
            var before = Stub.Seen.Count;

            var response = await SendAsync(method, path, body, exemption);

            Assert.True(response.Failure == RestFailure.None, $"{method} {path} {body}: {response.FailureReason}");
            Assert.Equal(before + 1, Stub.Seen.Count);
        }

        public async Task<string?> RefusedAsync(HttpMethod method, string path, string? body = null, SendExemption? exemption = null)
        {
            var before = Stub.Seen.Count;

            var response = await SendAsync(method, path, body, exemption);

            Assert.True(response.Failure == RestFailure.Refused, $"{method} {path} {body} was sent");
            Assert.Equal(before, Stub.Seen.Count);
            return response.FailureReason;
        }

        public Task PostAsync(string body, SendExemption? exemption = null) =>
            SentAsync(HttpMethod.Post, $"/channels/{Temp}/messages", body, exemption);

        public Task RefusedPostAsync(string body, SendExemption? exemption = null) =>
            RefusedAsync(HttpMethod.Post, $"/channels/{Temp}/messages", body, exemption);

        /// <summary>Creates <see cref="Message"/> with this body.</summary>
        public async Task CreateAsync(string body, SendExemption? exemption = null)
        {
            Reply = $$"""{"id":"{{Message}}"}""";
            await PostAsync(body, exemption);
            Reply = "{}";
        }
    }

    private static string Edit => $"/channels/{Temp}/messages/{Message}";

    // --- The closed list ---------------------------------------------------------------------------------------------

    [Fact]
    public void Table_IsExactlyTheOneOfTheAmendment() =>
        Assert.Equal(
            [
                new GuardExceptionEntry("UR-003", "2.b", GuardExceptionKind.SelfDirectMessage),
                new GuardExceptionEntry("UR-163", "1", GuardExceptionKind.RealMentions),
                new GuardExceptionEntry("UR-163", "2", GuardExceptionKind.RealMentions),
                new GuardExceptionEntry("UR-163", "3.a", GuardExceptionKind.RealMentions),
                new GuardExceptionEntry("UR-163", "3.b", GuardExceptionKind.RealMentions),
                new GuardExceptionEntry("UR-153", "1.b", GuardExceptionKind.SelfReply),
                new GuardExceptionEntry("UR-153", "1.c", GuardExceptionKind.SelfReply),
                new GuardExceptionEntry("UR-161", "1", GuardExceptionKind.SelfReply),
                new GuardExceptionEntry("UR-161", "6.a", GuardExceptionKind.SelfReply),
                new GuardExceptionEntry("UR-161", "7.a", GuardExceptionKind.SelfReply),
            ],
            GuardExceptions.Table
        );

    [Fact]
    public void Table_IsExactlyTheStepsOfTheCatalogThatDeclareAnException()
    {
        var declared =
            from scenario in ScenarioCatalog.Default.All
            from step in ScenarioPlans.Build(scenario).Steps
            let exemption = step.Request?.Exemption
            where exemption is not null
            select new GuardExceptionEntry(scenario.Id, step.Number, exemption.Kind);

        Assert.Equal(
            GuardExceptions.Table.OrderBy(e => e.Scenario, StringComparer.Ordinal).ThenBy(e => e.Step, StringComparer.Ordinal),
            declared.OrderBy(e => e.Scenario, StringComparer.Ordinal).ThenBy(e => e.Step, StringComparer.Ordinal)
        );
    }

    // --- Routes and fields that do more than their name says ---------------------------------------------------------

    // {0}: $G1, {1}: a temporary channel, {2}: a known ID, {3}: an interaction token. The reason shows that the request is refused
    // for what it does, not for an ID the guard does not know.
    [Theory]
    [InlineData("POST", "/webhooks/{2}/{3}/slack", """{"text":"@everyone"}""", "allowed_mentions")]
    [InlineData("POST", "/webhooks/{2}/{3}/github", """{"action":"x"}""", "allowed_mentions")]
    [InlineData("POST", "/webhooks/{2}/{3}/%73lack", """{"text":"x"}""", "allowed_mentions")]
    [InlineData("DELETE", "/guilds/{0}", null, "every member")]
    [InlineData("DELETE", "/guilds/{0}/integrations/{2}", null, "kicks its bot")]
    [InlineData("POST", "/guilds/{0}/prune", """{"days":30}""", "kicks members")]
    [InlineData("PUT", "/guilds/{0}/incident-actions", "{}", "every member")]
    [InlineData("PATCH", "/guilds/{0}/requests/{2}", """{"action":"REJECTED"}""", "join request")]
    [InlineData("POST", "/guilds/{0}/scheduled-events", "{}", "notify")]
    [InlineData("PATCH", "/guilds/{0}/scheduled-events/{2}", """{"status":2}""", "notify")]
    [InlineData("POST", "/guilds/{0}/auto-moderation/rules", "{}", "auto moderation")]
    [InlineData("DELETE", "/guilds/{0}/auto-moderation/rules/{2}", null, "auto moderation")]
    [InlineData("PATCH", "/guilds/{0}/voice-states/{2}", """{"suppress":false}""", "voice state")]
    [InlineData("POST", "/channels/{1}/followers", """{"webhook_channel_id":"1"}""", "relays")]
    [InlineData("PUT", "/channels/{1}/recipients/{2}", "{}", "group DM")]
    [InlineData("DELETE", "/channels/{1}/recipients/{2}", null, "group DM")]
    [InlineData("PUT", "/channels/{1}/thread-members/{2}", null, "thread")]
    [InlineData("DELETE", "/channels/{1}/thread-members/{2}", null, "thread")]
    [InlineData("POST", "/channels/{1}/polls/{2}/expire", null, "mentions its author")]
    [InlineData("POST", "/lobbies", "{}", "Lobby")]
    [InlineData("POST", "/partner-sdk/provisional-accounts/unmerge/bot", "{}", "user accounts")]
    [InlineData("PATCH", "/guilds/{0}", """{"owner_id":"1"}""", "owner_id")]
    [InlineData("PATCH", "/guilds/{0}", """{"owner_id":"\ud800"}""", "owner_id")]
    [InlineData("POST", "/channels/{1}/invites", """{"temporary":true}""", "temporary")]
    [InlineData("POST", "/channels/{1}/invites", """{"temporary":false,"temporary":true}""", "temporary")]
    [InlineData("POST", "/interactions/{2}/{3}/callback", """{"type":12}""", "activity")]
    public async Task SideEffect_Route_IsNeverSent(string method, string route, string? body, string reason)
    {
        var path = string.Format(CultureInfo.InvariantCulture, route, Ids.G1, Temp, Message, Token);

        var refusal = await new Rig().RefusedAsync(HttpMethod.Parse(method), path, body);

        Assert.Contains(reason, refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GET", "/guilds/{0}/integrations", null)]
    [InlineData("GET", "/guilds/{0}/scheduled-events", null)]
    [InlineData("PUT", "/channels/{1}/thread-members/@me", null)]
    [InlineData("POST", "/channels/{1}/invites", """{"max_age":300,"temporary":false}""")]
    [InlineData("PATCH", "/guilds/{0}", """{"description":"x"}""")]
    public Task SideEffect_WhatOnlyReadsOrDoesWhatItSays_IsSent(string method, string route, string? body) =>
        new Rig().SentAsync(HttpMethod.Parse(method), string.Format(CultureInfo.InvariantCulture, route, Ids.G1, Temp), body);

    [Theory]
    [InlineData(Outsider, """{"communication_disabled_until":"2026-12-28T00:00:00Z"}""")]
    [InlineData(Ids.Operator, """{"communication_disabled_until":"2026-12-28T00:00:00Z"}""")]
    [InlineData(Outsider, """{"mute":true}""")]
    [InlineData(Outsider, """{"deaf":true}""")]
    [InlineData(Outsider, """{"mute":false,"mute":true}""")]
    [InlineData(Outsider, """{"channel_id":"1"}""")]
    [InlineData(Outsider, """{"channel_id":null}""")]
    [InlineData(Ids.Operator, """{"channel_id":"1"}""")]
    [InlineData(Ids.Operator, """{"channel_id":null}""")]
    public async Task Sanction_OfAnAccountThatIsNotTheBotNorATestAccount_IsRefused(string member, string body)
    {
        var rig = new Rig();
        rig.Policy.AllowCaptured(member);

        var refusal = await rig.RefusedAsync(HttpMethod.Patch, $"/guilds/{Ids.G1}/members/{member}", body);

        Assert.Contains("only targets", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Ids.Second, """{"communication_disabled_until":"2026-12-28T00:00:00Z"}""")]
    [InlineData(Ids.Bot, """{"communication_disabled_until":"2026-12-28T00:00:00Z"}""")]
    [InlineData(Ids.App, """{"communication_disabled_until":"2026-12-28T00:00:00Z"}""")]
    [InlineData(Ids.Second, """{"mute":true}""")]
    [InlineData(Ids.Second, """{"channel_id":"1"}""")]
    [InlineData(Ids.Second, """{"channel_id":null}""")]
    [InlineData(Outsider, """{"communication_disabled_until":null,"mute":false}""")]
    [InlineData(Outsider, """{"nick":"x"}""")]
    public Task Sanction_OfTheBotOrATestAccount_AndALiftedOne_IsSent(string member, string body)
    {
        var rig = new Rig();
        rig.Policy.AllowCaptured(member);
        return rig.SentAsync(HttpMethod.Patch, $"/guilds/{Ids.G1}/members/{member}", body);
    }

    [Fact]
    public async Task Crosspost_IsSentOnlyInAChannelTheRunCreated()
    {
        var rig = new Rig();
        const string Created = "700000000000000003";
        rig.Policy.AllowCaptured(Created);
        var path = $"/channels/{Created}/messages/{Message}/crosspost";

        // Read from a response: not created by the run.
        await rig.RefusedAsync(HttpMethod.Post, path);
        await rig.SentAsync(HttpMethod.Post, $"/channels/{Temp}/messages/{Message}/crosspost");

        rig.Reply = $$"""{"id":"{{Created}}"}""";
        await rig.SentAsync(HttpMethod.Post, $"/guilds/{Ids.G1}/channels", """{"name":"probe-news","type":5}""");
        await rig.SentAsync(HttpMethod.Post, path);

        rig.Policy.BeginScenario();
        await rig.RefusedAsync(HttpMethod.Post, path);
    }

    [Theory]
    [InlineData("/webhooks/{0}/token%2Fslack")]
    [InlineData("/webhooks/{0}/token%5Cslack")]
    [InlineData("/channels/{0}%2Fmessages")]
    public async Task Path_WithAnEncodedSeparator_IsRefused(string route)
    {
        var refusal = await new Rig().RefusedAsync(
            HttpMethod.Post,
            string.Format(CultureInfo.InvariantCulture, route, Temp),
            """{"content":"x"}"""
        );

        Assert.Contains("encoded slash", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Callback_Type7UnderAnotherToken_AfterAMentionWhoseIdIsUnknown_IsRefused()
    {
        var rig = new Rig();
        var update = """{"type":7,"data":{"content":"x","allowed_mentions":{"parse":["users"]}}}""";
        var other = $"/interactions/{Ids.App}/another-token/callback";

        // Before any mention, nothing stored could be read again.
        await rig.SentAsync(HttpMethod.Post, other, update);
        // Answered without with_response: no message ID, only the token.
        await rig.SentAsync(HttpMethod.Post, Callback, $$$"""{"type":4,"data":{"content":"{{{Mention}}}",{{{Inert}}}}}""");

        await rig.RefusedAsync(HttpMethod.Post, other, update);
    }

    private sealed class Inline(string id, Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => id;

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private static ProbePlan Build(string id, Action<ScenarioBuilder> describe) => ScenarioPlans.Build(new Inline(id, describe));

    private static string Refusal(string id, Action<ScenarioBuilder> describe) =>
        Assert.Throws<ScenarioException>(() => Build(id, describe)).Message;

    private static void SelfDmStep(ScenarioBuilder s, string number) =>
        s.Step(number, "dm").Rest(HttpMethod.Post, $"/users/@me/channels").Json($$"""{"recipient_id": {{s.Bot}} }""").SelfDirectMessage();

    [Fact]
    public void Build_AnExceptionOnTheStepOfTheList_IsShownByThePlanAndCounted()
    {
        var with = Build("UR-003", s => SelfDmStep(s, "2.b"));
        var without = Build("UR-003", s =>
            s.Step("2.b", "dm").Rest(HttpMethod.Post, $"/users/@me/channels").Json($$"""{"recipient_id": {{s.Bot}} }""")
        );

        Assert.Contains("exception: self-dm", PlanRenderer.Render(with));
        Assert.NotEqual(PlanRenderer.Hash(without), PlanRenderer.Hash(with));
    }

    [Theory]
    [InlineData("UR-003", "2.c")]
    [InlineData("UR-004", "2.b")]
    public void Build_AnExceptionOutsideTheList_IsAPlanError(string id, string number) =>
        Assert.Contains("closed list", Refusal(id, s => SelfDmStep(s, number)));

    [Fact]
    public void Build_RealMentionsOfAnotherAccount_IsAPlanError() =>
        Assert.Contains(
            "only name Users:Operator and Users:Second",
            Refusal("UR-163", s =>
                s.Step("1", "post")
                    .Rest(HttpMethod.Post, $"/channels/{s.TempTextChannel(s.Guild("G1"), "m")}/messages")
                    .Json($$"""{"content": "x", "flags": 4096}""")
                    .RealMentions(s.User("OtherBot"))
            )
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Build_AnExceptionOnASeries_IsAPlanError(bool times) => Assert.Contains("not a series", Refusal("UR-003", s =>
            {
                s.Step("1", "list").Rest(HttpMethod.Get, $"/users/@me/guilds").Times(2).CaptureEach("[0].id", out var items);
                var step = s.Step("2.b", "dm");
                step = times
                    ? step.Rest(HttpMethod.Post, $"/users/@me/channels").Times(2)
                    : step.ForEach(HttpMethod.Post, items, _ => $"/users/@me/channels");
                step.Json($$"""{"recipient_id": {{s.Bot}} }""").SelfDirectMessage();
            }));

    [Fact]
    public void Build_SelfDmWithAnotherRecipient_OrRealMentionsOnAnotherRoute_IsAPlanError()
    {
        Assert.Contains(
            "bot as its recipient_id",
            Refusal("UR-003", s =>
                s.Step("2.b", "dm")
                    .Rest(HttpMethod.Post, $"/users/@me/channels")
                    .Json($$"""{"recipient_id": {{s.User("Operator")}} }""")
                    .SelfDirectMessage()
            )
        );
        Assert.Contains(
            "real mentions go on",
            Refusal("UR-163", s =>
                s.Step("1", "post")
                    .Rest(HttpMethod.Post, $"/channels/{s.TempTextChannel(s.Guild("G1"), "m")}/threads")
                    .Json($$"""{"name": "x"}""")
                    .RealMentions(s.User("Operator"))
            )
        );
    }

    [Theory]
    [InlineData("""{"content": "@everyone"}""")]
    [InlineData("""{"content": "<@&1>", "allowed_mentions": {"parse": ["roles"]}}""")]
    [InlineData("""{"message_reference": {"message_id": "1"}, "allowed_mentions": {"replied_user": true, "parse": []}}""")]
    public void Build_AMessageTheGuardWouldSurelyRefuse_IsAPlanError(string body) =>
        Assert.Contains(
            "the guard would refuse",
            Refusal("UR-903", s =>
                s.Step("1", "post")
                    .Rest(HttpMethod.Post, $"/channels/{s.Channel("CH1")}/messages")
                    .Json(ProbeJson.FromLiteral(body))
                    .KeepAllowedMentions()
            )
        );

    // --- The mention of a reference (MP-01I) -------------------------------------------------------------------------

    private static void MentionStep(ScenarioBuilder s, string number, Func<ScenarioBuilder, ProbeJson> body, params string[] accounts)
    {
        var channel = s.TempTextChannel(s.Guild("G1"), "m");
        var step = s.Step(number, "post").Rest(HttpMethod.Post, $"/channels/{channel}/messages").Json(body(s));
        if (accounts.Length > 0)
        {
            step.RealMentions([.. accounts.Select(s.User)]);
        }
    }

    [Fact]
    public void Json_AMentionOfAReference_IsWrittenInsideItsString()
    {
        IProbeScenario scenario = new Inline("UR-903", s =>
        {
            var operatorUser = s.User("Operator");
            ProbeJson body = $$"""{"content": "hi {{operatorUser.Mention}}!", "id": {{operatorUser}} }""";

            Assert.Equal("""{"content": "hi <@$Operator>!", "id": "$Operator" }""", body.RenderForPlan());
            // Both forms stay inside their string, whatever the value holds.
            Assert.Equal("""{"content": "hi <@1\"2>!", "id": "1\u00222" }""", body.Render(_ => "1\"2"));
            Assert.Equal([operatorUser], body.Mentions);
        });

        ScenarioPlans.Build(scenario);
    }

    [Fact]
    public void Build_AMentionOfAReferenceWithoutTheExceptionForIt_IsAPlanError()
    {
        var withoutException = Refusal("UR-903", s =>
            MentionStep(s, "1", s => $$"""{"content": "{{s.User("Operator").Mention}}", "allowed_mentions": {"parse": []} }""")
        );
        var notAMessage = Refusal("UR-903", s =>
            s.Step("1", "topic")
                .Rest(HttpMethod.Patch, $"/channels/{s.Channel("CH1")}")
                .Json($$"""{"topic": "{{s.User("Operator").Mention}}"}""")
        );

        var otherAccount = Refusal("UR-163", s =>
            MentionStep(s, "1", s => $$"""{"content": "{{s.User("Second").Mention}}", "flags": 4096}""", "Operator")
        );

        Assert.Contains("needs RealMentions", withoutException);
        Assert.Contains("needs RealMentions", notAMessage);
        Assert.Contains("needs RealMentions", otherAccount);
    }

    [Theory]
    [InlineData("""{"content": "<@123456789012345678>"}""")]
    [InlineData("""{"content": "see <#123456789012345678> now"}""")]
    [InlineData("""{"content": "<@&123456789012345678>"}""")]
    public void Build_ALiteralIdInAMention_IsAPlanError(string body)
    {
        var message = Refusal("UR-903", s =>
            s.Step("1", "post").Rest(HttpMethod.Post, $"/channels/{s.Channel("CH1")}/messages").Json(ProbeJson.FromLiteral(body))
        );

        Assert.Contains("literal ID", message);
        Assert.DoesNotContain("123456789012345678", message);
    }

    // --- Routes ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("POST", "/channels/{}/messages", "ChannelCreate")]
    [InlineData("PATCH", "/channels/{}/messages/{}", "ChannelEdit")]
    [InlineData("POST", "/channels/{}/threads", "ForumPost")]
    [InlineData("POST", "/webhooks/{}/{}", "WebhookCreate")]
    [InlineData("PATCH", "/webhooks/{}/{}/messages/{}", "WebhookEdit")]
    [InlineData("PATCH", "/webhooks/{}/{}/messages/@original", "WebhookEdit")]
    [InlineData("POST", "/interactions/{}/{}/callback", "InteractionCallback")]
    [InlineData("GET", "/channels/{}/messages", null)]
    [InlineData("POST", "/channels/{}/messages/{}/crosspost", null)]
    public void Classify_TheTemplateAndTheRealPath_GiveTheSameRoute(string method, string template, string? kind)
    {
        var path = template.Replace("{}", Ids.CH1, StringComparison.Ordinal);

        Assert.Equal(kind, MessageRoutes.Classify(HttpMethod.Parse(method), template)?.Kind.ToString());
        Assert.Equal(kind, MessageRoutes.Classify(HttpMethod.Parse(method), path)?.Kind.ToString());
    }

    [Fact]
    public async Task ForumPost_TheMessageIsJudgedAndTakesTheDefault()
    {
        var rig = new Rig();
        var path = $"/channels/{Temp}/threads";

        await rig.RefusedAsync(HttpMethod.Post, path, """{"name":"x","message":{"content":"@everyone"}}""");
        await rig.RefusedAsync(HttpMethod.Post, path, $$$"""{"name":"x","message":{"content":"@here"},{{{Inert}}}}""");
        await rig.SentAsync(HttpMethod.Post, path, $$$"""{"name":"x","message":{"content":"@here",{{{Inert}}}}}""");
        await rig.SentAsync(HttpMethod.Post, path, """{"name":"@everyone"}""");

        var plan = Build("UR-903", s =>
            s.Step("1", "post")
                .Rest(HttpMethod.Post, $"/channels/{s.Channel("CH1")}/threads")
                .Json(ProbeJson.FromLiteral("""{"name":"x","message":{"content":"y"}}"""))
        );
        Assert.Contains("""{"name":"x","message":{"content":"y","allowed_mentions":{"parse":[]}}}""", PlanRenderer.Render(plan));
    }

    // --- The decision table of the mentions --------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"content":"\u0041""")]
    [InlineData("not json @everyone")]
    [InlineData("not json @here")]
    [InlineData("{ <@")]
    public Task Row1_AnUnreadableBodyThatMayHoldAMention_IsRefused(string body) => new Rig().RefusedPostAsync(body);

    [Fact]
    public Task Row2_AnUnreadableBodyWithoutOne_IsSent() => new Rig().PostAsync("{");

    [Fact]
    public async Task Row3_AReply_NeedsInertAllowedMentions()
    {
        var rig = new Rig();

        await rig.RefusedPostAsync("""{"content":"x","message_reference":{"message_id":"1"}}""");
        await rig.RefusedPostAsync("""{"content":"x","message_reference":null}""");
        await rig.PostAsync($$$"""{"content":"x","message_reference":{"message_id":"1"},{{{Inert}}}}""");
    }

    [Theory]
    [InlineData("@everyone")]
    [InlineData("@here")]
    [InlineData("<@&" + Ids.Operator + ">")]
    [InlineData("<@" + Ids.OtherBot + ">")]
    [InlineData("<@!" + Ids.OtherBot + ">")]
    public async Task Row4_UnderTheException_AnyOtherMentionIsRefused_EvenInert(string text)
    {
        var rig = new Rig();

        await rig.RefusedPostAsync($$$"""{"content":"{{{text}}}","flags":4096}""", RealMentions);
        await rig.RefusedPostAsync($$$"""{"content":"{{{text}}}","flags":4096,{{{Inert}}}}""", RealMentions);
    }

    [Fact]
    public Task Row4_AnAccountThatIsNeitherTheOperatorNorTheSecond_IsRefusedEvenWhenTheExceptionNamesIt() =>
        new Rig().RefusedPostAsync(
            $$$"""{"content":"<@{{{Outsider}}}>","flags":4096}""",
            new SendExemption(GuardExceptionKind.RealMentions, new HashSet<string> { Outsider })
        );

    [Fact]
    public Task Row5_UnderTheException_LiveAllowedMentionsAreRefused() =>
        new Rig().RefusedPostAsync("""{"content":"x","flags":4096,"allowed_mentions":{"parse":["users"]}}""", RealMentions);

    [Fact]
    public Task Row6_UnderTheException_AChannelTheRunDidNotCreateIsRefused() =>
        new Rig().RefusedAsync(
            HttpMethod.Post,
            $"/channels/{Ids.CH1}/messages",
            $$"""{"content":"{{Mention}}","flags":4096}""",
            RealMentions
        );

    [Theory]
    [InlineData("""{"content":"x"}""")]
    [InlineData("""{"content":"x","flags":0}""")]
    [InlineData("""{"content":"x","flags":"4096"}""")]
    [InlineData("""{"content":"x","flags":4096,"flags":0}""")]
    [InlineData("""{"content":"x","flags":0,"flags":4096}""")]
    [InlineData("{")]
    public Task Row7_UnderTheException_ACreationWithoutSuppressNotifications_IsRefused(string body) =>
        new Rig().RefusedPostAsync(body, RealMentions);

    [Fact]
    public Task Row8_UnderTheException_TheEditOfAMessageItDidNotCreate_IsRefused() =>
        new Rig().RefusedAsync(HttpMethod.Patch, Edit, """{"content":null}""", RealMentions);

    [Fact]
    public async Task Row9_UnderTheException_TheRestIsSent_TheEditWithoutAMentionIncluded()
    {
        var rig = new Rig();

        await rig.CreateAsync($$"""{"content":"<@{{Ids.Operator}}> <@!{{Ids.Second}}>","flags":4100}""", RealMentions);

        await rig.SentAsync(HttpMethod.Patch, Edit, """{"content":null}""", RealMentions);
    }

    [Theory]
    [InlineData("POST", "channel")]
    [InlineData("PATCH", "channel-edit")]
    [InlineData("POST", "webhook")]
    [InlineData("PATCH", "webhook-edit")]
    [InlineData("POST", "callback")]
    public async Task Row10_WithoutAnException_ALiveMentionIsRefused(string method, string route)
    {
        var rig = new Rig();
        var (path, body) = route switch
        {
            "channel" => ($"/channels/{Temp}/messages", $$"""{"content":"{{Mention}}"}"""),
            "channel-edit" => (Edit, $$"""{"content":"{{Mention}}"}"""),
            "webhook" => ($"/webhooks/{Ids.App}/{Token}", $$"""{"embeds":[{"description":"{{Mention}}"}]}"""),
            "webhook-edit" => (Original, $$"""{"content":"{{Mention}}"}"""),
            _ => (Callback, $$$"""{"type":4,"data":{"content":"{{{Mention}}}"}}"""),
        };

        await rig.RefusedAsync(HttpMethod.Parse(method), path, body);
    }

    [Fact]
    public async Task Row11_TheEditOfAMessageWhoseSentTextHadAMention_NeedsInertAllowedMentions()
    {
        var rig = new Rig();
        await rig.CreateAsync($$$"""{"content":"{{{Mention}}}",{{{Inert}}}}""");

        await rig.RefusedAsync(HttpMethod.Patch, Edit, """{"content":null}""");
        await rig.RefusedAsync(HttpMethod.Patch, Edit);
        await rig.RefusedAsync(HttpMethod.Patch, Edit, "{");
        await rig.SentAsync(HttpMethod.Patch, Edit, $$$"""{"content":null,{{{Inert}}}}""");
    }

    [Fact]
    public async Task Row11_ACallbackThatUpdatesAMessage_CountsOnceAMessageHasAMention()
    {
        var rig = new Rig();
        await rig.SentAsync(HttpMethod.Post, Callback, """{"type":7,"data":{"content":null}}""");
        await rig.CreateAsync($$$"""{"content":"{{{Mention}}}",{{{Inert}}}}""");

        await rig.RefusedAsync(HttpMethod.Post, Callback, """{"type":7,"data":{"content":null}}""");
    }

    [Fact]
    public async Task Row12_TheRestIsSent()
    {
        var rig = new Rig();

        await rig.CreateAsync("""{"content":"hello"}""");

        await rig.SentAsync(HttpMethod.Patch, Edit, """{"content":null}""");
        await rig.SentAsync(HttpMethod.Patch, Edit, """{"content":"x","allowed_mentions":{"parse":["users"]}}""");
    }

    // --- Reading a body ----------------------------------------------------------------------------------------------

    [Fact]
    public Task Body_AnEscapedMentionOfAReadableBody_IsFound() => new Rig().RefusedPostAsync("""{"content":"\u0040everyone"}""");

    [Theory]
    [InlineData(""" "allowed_mentions":{"parse":[]},"allowed_mentions":{"parse":["everyone"]} """)]
    [InlineData(""" "allowed_mentions":{"parse":["everyone"]},"allowed_mentions":{"parse":[]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"parse":["users"]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"users":["1"]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"roles":["1"]} """)]
    [InlineData(""" "allowed_mentions":{"parse":[],"replied_user":true} """)]
    [InlineData(""" "allowed_mentions":{} """)]
    [InlineData(""" "allowed_mentions":null """)]
    public Task Body_AllowedMentionsIsInertOnlyWhenEveryOccurrenceIs(string allowed) =>
        new Rig().RefusedPostAsync($$$"""{"content":"@everyone",{{{allowed}}}}""");

    [Fact]
    public Task Body_EmptyListsAndAFalseRepliedUser_AreInert() =>
        new Rig().PostAsync("""{"content":"@everyone","allowed_mentions":{"parse":[],"users":[],"roles":null,"replied_user":false}}""");

    [Fact]
    public void Body_ALoneSurrogateOrADuplicatedRootThatIsNoObject_IsUnreadableOrRead()
    {
        Assert.Null(GuardPayload.Of("""{"a":"\ud800"}""").Root);
        Assert.Null(GuardPayload.Of("""{"\ud800":1}""").Root);
        Assert.NotNull(GuardPayload.Of("""{"a":"b"}""").Root);
        Assert.True(GuardPayload.Of(null).IsAbsent);
    }

    [Fact]
    public Task Body_UserIdsDuplicated_EveryOccurrenceIsJudged() =>
        new Rig().RefusedAsync(
            HttpMethod.Post,
            $"/guilds/{Ids.G1}/bulk-ban",
            $$"""{"user_ids":["{{Ids.Second}}"],"user_ids":["{{Outsider}}"]}"""
        );

    [Fact]
    public async Task Body_AMultipartWithoutPayloadJson_OrWithAnotherPart_IsUnreadable()
    {
        static ByteArrayContent Bytes(string text) => new(Encoding.UTF8.GetBytes(text));
        var cancellation = TestContext.Current.CancellationToken;
        using var noPayload = new MultipartFormDataContent { { Bytes("@everyone"), "files[0]", "a.txt" } };
        using var extra = new MultipartFormDataContent { { Bytes("{}"), "payload_json" }, { Bytes("@everyone"), "content" } };
        using var twice = new MultipartFormDataContent { { Bytes("{}"), "payload_json" }, { Bytes("{}"), "payload_json" } };

        var files = await GuardPayload.ReadAsync(noPayload, cancellation);
        var other = await GuardPayload.ReadAsync(extra, cancellation);

        Assert.Null(files.Root);
        Assert.False(files.MayHide("@everyone"));
        Assert.Null(other.Root);
        Assert.True(other.MayHide("@everyone"));
        await Assert.ThrowsAsync<ProbeGuardException>(() => GuardPayload.ReadAsync(twice, cancellation));
    }

    [Fact]
    public async Task Body_OfAMultipartRequest_IsItsPayloadJson()
    {
        var rig = new Rig();

        var response = await rig.SendAsync(
            HttpMethod.Post,
            $"/channels/{Temp}/messages",
            """{"content":"@everyone"}""",
            null,
            ProbeFile.Text("a.txt", "a")
        );

        Assert.Equal(RestFailure.Refused, response.Failure);
        Assert.Empty(rig.Stub.Seen);
    }

    // --- What is kept ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Token_AfterACallbackWithAMention_WhateverAResponseUnderItNamesIsKept()
    {
        var rig = new Rig();
        await rig.SentAsync(HttpMethod.Post, Callback, $$$"""{"type":4,"data":{"content":"{{{Mention}}}",{{{Inert}}}}}""");
        await rig.RefusedAsync(HttpMethod.Patch, Original, """{"content":null}""");
        rig.Reply = $$"""{"id":"{{Message}}"}""";
        await rig.SentAsync(HttpMethod.Get, Original);

        await rig.RefusedAsync(HttpMethod.Patch, Edit, """{"content":null}""");
        AssertHoldsNowhere(rig.Policy, Token);
    }

    [Fact]
    public async Task Token_TheMessageOfAFollowup_IsKeptToo()
    {
        var rig = new Rig { Reply = $$"""{"id":"{{Message}}"}""" };
        await rig.SentAsync(HttpMethod.Post, $"/webhooks/{Ids.App}/{Token}", $$$"""{"content":"{{{Mention}}}",{{{Inert}}}}""");

        await rig.RefusedAsync(HttpMethod.Patch, Edit, """{"content":null}""");
    }

    private static void AssertHoldsNowhere(TargetPolicy policy, string secret)
    {
        var values = typeof(TargetPolicy)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Select(field => field.GetValue(policy))
            .SelectMany(value => value is IEnumerable<string> set ? set : [value as string ?? string.Empty])
            .ToList();

        Assert.NotEmpty(values);
        Assert.DoesNotContain(values, value => value.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Records_WhatAllowsIsForgottenByTheNextScenario_WhatRefusesIsNot()
    {
        var rig = new Rig();
        await rig.CreateAsync($$"""{"content":"{{Mention}}","flags":4096}""", RealMentions);
        await rig.SentAsync(HttpMethod.Patch, Edit, """{"content":null}""", RealMentions);

        rig.Policy.BeginScenario();

        await rig.RefusedPostAsync("""{"content":"x","flags":4096}""", RealMentions);
        rig.Policy.TrustTemporaryChannel(Temp);
        await rig.RefusedAsync(HttpMethod.Patch, Edit, """{"content":null}""", RealMentions);
        await rig.RefusedAsync(HttpMethod.Patch, Edit, """{"content":null}""");
    }

    [Fact]
    public async Task Records_TheRunnerForgetsTheTemporaryChannelsAtTheStartOfEachScenario_AndTrustsTheOnesItCreates()
    {
        var rig = new Rig();
        var configuration = Ids.Configuration();
        var journal = new MemoryJournal();
        var replies = new ScriptedTransport(_ => Replies.Json(201, $$"""{"id":"{{Temp}}"}"""));
        var runner = new ScenarioRunner(
            replies,
            journal.Writer,
            configuration,
            rig.Policy,
            journal.Redactor,
            new InvalidResponseBudget(),
            new FakeTimeProvider(),
            _ => { }
        );

        rig.Policy.BeginScenario();
        await rig.RefusedPostAsync("""{"content":"x","flags":4096}""", RealMentions);
        await runner.RunAsync(
            Build("UR-903", s => s.TempTextChannel(s.Guild("G1"), "a")),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );
        await rig.PostAsync("""{"content":"x","flags":4096}""", RealMentions);
        await runner.RunAsync(Build("UR-904", _ => { }), ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        await rig.RefusedPostAsync("""{"content":"x","flags":4096}""", RealMentions);
    }

    // --- Stage instances ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"send_start_notification":true}""")]
    [InlineData("""{"send_start_notification":1}""")]
    [InlineData("""{"send_start_notification":"false"}""")]
    [InlineData("""{"send_start_notification":null}""")]
    [InlineData("""{"send_start_notification":false,"send_start_notification":true}""")]
    [InlineData("{")]
    [InlineData("[]")]
    public Task Stage_ThatMayNotify_IsRefused(string body) => new Rig().RefusedAsync(HttpMethod.Post, "/stage-instances", body);

    [Theory]
    [InlineData("""{"topic":"x"}""")]
    [InlineData("""{"topic":"x","send_start_notification":false}""")]
    public Task Stage_ThatDoesNotNotify_IsSent(string body) => new Rig().SentAsync(HttpMethod.Post, "/stage-instances", body);

    // --- The direct message of the bot -------------------------------------------------------------------------------

    private const string Channels = "/users/@me/channels";
    private const string ToBot = $$"""{"recipient_id":"{{Ids.Bot}}"}""";

    [Fact]
    public async Task SelfDm_OpensOnlyUnderTheException_AndItsChannelOnlyTakesItsClosing()
    {
        var rig = new Rig();
        rig.Policy.AllowCaptured(Dm);
        await rig.RefusedAsync(HttpMethod.Post, Channels, ToBot);
        rig.Reply = $$"""{"id":"{{Dm}}","type":1}""";

        await rig.SentAsync(HttpMethod.Post, Channels, ToBot, SelfDm);

        await rig.RefusedAsync(HttpMethod.Post, $"/channels/{Dm}/messages", """{"content":"x"}""");
        await rig.RefusedAsync(HttpMethod.Get, $"/channels/{Dm}");
        await rig.RefusedAsync(HttpMethod.Delete, $"/channels/{Dm}/messages/{Message}");
        rig.Policy.BeginScenario();
        await rig.RefusedAsync(HttpMethod.Get, $"/channels/{Dm}/messages");
        await rig.SentAsync(HttpMethod.Delete, $"/channels/{Dm}");
    }

    [Theory]
    [InlineData($$"""{"recipient_id":"{{Ids.Operator}}"}""")]
    [InlineData("""{"recipient_id":"1"}""")]
    [InlineData($$"""{"recipient_id":"{{Ids.Bot}}","recipient_id":"{{Ids.Operator}}"}""")]
    [InlineData("{}")]
    [InlineData("{")]
    [InlineData(null)]
    public Task SelfDm_WithAnythingButTheBot_IsRefused(string? body) => new Rig().RefusedAsync(HttpMethod.Post, Channels, body, SelfDm);

    [Theory]
    [InlineData($$"""{"recipient_id":{{Ids.Bot}}}""")]
    [InlineData($$"""{"recipient_id":"{{Ids.Operator}}","recipient_id":"{{Outsider}}"}""")]
    [InlineData("""{"recipient_id":null}""")]
    [InlineData("""{"recipient_id":["1"]}""")]
    [InlineData("""{"recipient_id":"\u0031" """)]
    public Task DirectMessage_OtherThanAConfiguredAccount_IsRefused(string body) => new Rig().RefusedAsync(HttpMethod.Post, Channels, body);

    [Fact]
    public Task DirectMessage_BeforeTheBotIsKnown_IsRefused() =>
        new Rig(knowBot: false).RefusedAsync(HttpMethod.Post, Channels, $$"""{"recipient_id":"{{Ids.Operator}}"}""");

    [Fact]
    public Task DirectMessage_OfAGroupWithAccessTokens_IsSent() =>
        new Rig().SentAsync(HttpMethod.Post, Channels, """{"access_tokens":["x"]}""");

    // --- Bans and kicks ----------------------------------------------------------------------------------------------

    private static ProbeConfiguration BotAmongUsers() =>
        ProbeConfiguration.FromPairs([
            .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Users:Bot", Ids.Bot),
        ]);

    public static TheoryData<string, bool> Targets =>
        new()
        {
            { "1", true },
            { Ids.Bot, false },
            { Ids.Operator, false },
            { Outsider, false },
            { Ids.Second, true },
        };

    [Theory]
    [MemberData(nameof(Targets))]
    public async Task Moderation_EveryTarget_InAPathAndInUserIds(string target, bool passes)
    {
        var requests = new (HttpMethod Method, string Path, string? Body)[]
        {
            (HttpMethod.Put, $"/guilds/{Ids.G1}/bans/{target}", "{}"),
            (HttpMethod.Delete, $"/guilds/{Ids.G1}/bans/{target}", null),
            (HttpMethod.Delete, $"/guilds/{Ids.G1}/members/{target}", null),
            (HttpMethod.Post, $"/guilds/{Ids.G1}/bulk-ban", $$"""{"user_ids":["{{target}}"]}"""),
            (HttpMethod.Post, $"/guilds/{Ids.G1}/bulk-ban", $$"""{"user_ids":[{{target}}]}"""),
        };
        var rig = new Rig(BotAmongUsers());

        foreach (var (method, path, body) in requests)
        {
            await (passes ? rig.SentAsync(method, path, body) : rig.RefusedAsync(method, path, body));
        }
    }

    [Fact]
    public async Task Moderation_BeforeTheBotIsKnown_OnlyTheSentinelPasses()
    {
        var rig = new Rig(knowBot: false);

        await rig.RefusedAsync(HttpMethod.Put, $"/guilds/{Ids.G1}/bans/{Ids.Second}", "{}");
        await rig.SentAsync(HttpMethod.Put, $"/guilds/{Ids.G1}/bans/1", "{}");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"user_ids":[]}""")]
    [InlineData($$"""{"user_ids":["{{Ids.Second}}",1]}""")]
    [InlineData($$"""{"user_ids":[{{Ids.Second}},"1"]}""")]
    [InlineData("{")]
    public Task BulkBan_ThatNamesNobodyElse_IsSent(string body) => new Rig().SentAsync(HttpMethod.Post, $"/guilds/{Ids.G1}/bulk-ban", body);

    [Theory]
    [InlineData("""{"user_ids":"1"}""")]
    [InlineData("""{"user_ids":null}""")]
    [InlineData("""{"user_ids":[null]}""")]
    [InlineData("""{"user_ids":[true]}""")]
    [InlineData("""{"user_ids":[{}]}""")]
    [InlineData("""{"user_ids":[["1"]]}""")]
    [InlineData("""{"user_ids":["\ud800"]}""")]
    [InlineData("""{"user_ids":[""")]
    public Task BulkBan_WithAnythingElse_IsRefused(string body) =>
        new Rig().RefusedAsync(HttpMethod.Post, $"/guilds/{Ids.G1}/bulk-ban", body);

    [Fact]
    public Task Prune_IsRefused() => new Rig().RefusedAsync(HttpMethod.Post, $"/guilds/{Ids.G1}/prune", """{"days":30}""");

    [Theory]
    [InlineData("POST", "/channels/{0}/messages", true)]
    [InlineData("DELETE", "/channels/{0}/messages", false)]
    public Task Exception_OnARouteItDoesNotBelongTo_IsRefused(string method, string route, bool selfDm) =>
        new Rig().RefusedAsync(
            HttpMethod.Parse(method),
            string.Format(CultureInfo.InvariantCulture, route, Temp),
            """{"flags":4096}""",
            selfDm ? SelfDm : RealMentions
        );

    // --- Every delivered scenario passes the guard -------------------------------------------------------------------

    public static TheoryData<string> Catalog => [.. ScenarioCatalog.Default.All.Select(s => s.Id)];

    // Every key a delivered scenario names, the optional ones included; G3 is on shard 1 of two, which UR-044 asks for.
    private static ProbeConfiguration CatalogConfiguration() =>
        ProbeConfiguration.FromPairs([
            .. Ids.ConfigurationWithOtherBot().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Guilds:G3", (ulong.Parse(Ids.G1, CultureInfo.InvariantCulture) + (1UL << 22)).ToString(CultureInfo.InvariantCulture)),
            new("Guilds:G4", "100000000000000004"),
            new("Guilds:G5", "100000000000000005"),
            new("Guilds:G6", "100000000000000006"),
            new("Channels:Media", "500000000000000009"),
            new("Channels:Join", "500000000000000010"),
            new("Stickers:G2Sticker", "600000000000000020"),
        ]);

    // Every request a scenario declares (setup, steps, series, cleanups), whether or not a run without a user would reach it: a gesture
    // is played by giving its captures a value. What the runner allows is allowed here in the same order. A reference without a value
    // fails the test, so no request is skipped. The guard reads the content the transport would send, forms and raw bytes included.
    [Theory]
    [MemberData(nameof(Catalog))]
    public async Task Catalog_EveryDeclaredRequest_PassesTheGuard(string id)
    {
        var configuration = CatalogConfiguration();
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var policy = TargetPolicy.From(configuration);
        policy.KnowBot(Ids.Bot);
        var state = new RunState(configuration, "101500") { BotId = Ids.Bot };
        var redactor = new MemoryJournal().Redactor;
        var cleanups = new List<ProbeRequestSpec>();
        var refusals = new List<string>();
        var next = 800000000000000000L;
        string NewId() => (next++).ToString(CultureInfo.InvariantCulture);

        async Task<ProbeRestRequest> Send(ProbeRequestSpec spec, string step, string responseId)
        {
            var request = RequestFactory.Build(spec, step, state, redactor, expectation: null);
            using var content = HandlerRestTransport.ContentOf(request);
            var payload = await GuardPayload.ReadAsync(content, TestContext.Current.CancellationToken);
            try
            {
                policy.Check(request.Method, request.Path, payload, request.Exemption);
                // Discord names the author of a message it creates: the bot (amendment 15G).
                var author =
                    MessageRoutes.Classify(request.Method, request.Path)?.Kind == MessageRouteKind.ChannelCreate
                        ? $$""","author":{"id":"{{Ids.Bot}}"}"""
                        : string.Empty;
                policy.Record(request.Method, request.Path, payload, request.Exemption, $$"""{"id":"{{responseId}}"{{author}}}""");
            }
            catch (ProbeGuardException refusal)
            {
                refusals.Add($"{step} {request.Method} {request.RouteTemplate}: {refusal.Message}");
            }

            return request;
        }

        // What Discord would answer: the reference the step expects at this path (the guild it read) or the awaited dispatch of its
        // gesture names (the guild the bot joined), the user the request added (user.id of PUT …/members/{user}), the ID of what it
        // created (which the guard records), else an ID nothing else names.
        string Captured(ProbeStep step, CaptureSpec capture, ProbeRestRequest? request, string responseId) =>
            (step.Expectation?.Body ?? (step.Human?.Completion as EventCompletion)?.Matcher.Conditions)
                ?.FirstOrDefault(b => b.Path == capture.Path)
                ?.Value
                is JsonExpectation.IsReference expected
                ? state.Resolve(expected.Reference)
            : capture.Path == "user.id" && request?.Path.Split('/')[^1] is { } user && user.All(char.IsAsciiDigit) ? user
            : capture.Path == "id" ? responseId
            : NewId();

        foreach (var resource in plan.Setup)
        {
            var created = NewId();
            await Send(resource.Create, "setup", created);
            state.Define(resource.Reference, created);
            policy.AllowCreated(created);
            if (resource.Kind == "channel")
            {
                policy.TrustTemporaryChannel(created);
            }

            cleanups.Add(resource.Cleanup);
        }

        foreach (var step in plan.Steps)
        {
            var response = NewId();
            ProbeRestRequest? request = null;
            if (step.Series is { } series)
            {
                for (var i = 0; i < series.Count; i++)
                {
                    var item = NewId();
                    await Send(series.PerItem is { } perItem ? perItem[i] : step.Request!, step.Number, item);
                    if (series.Captured is { } list)
                    {
                        state.Define(list.Items[i], item);
                        policy.AllowCaptured(item);
                    }
                }

                cleanups.AddRange(series.CleanupEach);
            }
            else if (step.Request is { } spec)
            {
                request = await Send(spec, step.Number, response);
            }

            foreach (var capture in step.Captures)
            {
                if (capture.Reference is { } reference)
                {
                    var value = Captured(step, capture, request, response);
                    state.Define(reference, value);
                    policy.AllowCaptured(value);
                }
                else if (capture.Secret is { } secret)
                {
                    state.Define(secret, FakeTokens.Interaction($"SyntheticCatalogToken{NewId()}"));
                }
            }

            if (step.Cleanup is { } cleanup)
            {
                cleanups.Add(cleanup);
            }
        }

        foreach (var cleanup in Enumerable.Reverse(cleanups))
        {
            await Send(cleanup, "cleanup", NewId());
        }

        Assert.Empty(refusals);
    }

    // The same through the runner itself, which covers what a run reaches without a Gateway nor a user: its order, and what it allows.
    [Theory]
    [MemberData(nameof(Catalog))]
    public async Task Catalog_ARunWithoutGatewayNorUser_IsNotStoppedByTheGuard(string id)
    {
        var configuration = CatalogConfiguration();
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var time = new DelayClock(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero));
        var journal = new MemoryJournal(time: time);
        var policy = TargetPolicy.From(configuration);
        policy.KnowBot(Ids.Bot);
        var replica = new PlanReplica(plan, configuration);
        var next = 800000000000000000L;
        var refusals = new List<string>();
        var scripted = new ScriptedTransport(request =>
        {
            try
            {
                return replica.Answer(request);
            }
            catch (Exception exception) when (exception is NotSupportedException or KeyNotFoundException)
            {
                // A series, which the replica does not answer, or a step that compares with a capture this run never made.
                return Replies.Json(200, $$"""{"id":"{{next++}}"}""");
            }
        });
        var transport = new GuardedTransport(scripted, policy, refusals);
        var runner = new ScenarioRunner(
            transport,
            journal.Writer,
            configuration,
            policy,
            journal.Redactor,
            new InvalidResponseBudget(int.MaxValue),
            time,
            _ => { }
        );

        var outcome = await time.CompleteAsync(runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken));

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Empty(refusals);
    }

    // --- doctor ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Ids.Second, true)]
    [InlineData(Ids.Operator, false)]
    [InlineData(Outsider, false)]
    public async Task Doctor_WarnsWhenATestAccountOtherThanTheOperatorOwnsAGuild(string owner, bool warns)
    {
        using var directory = new TempDirectory();
        var console = new ScriptedConsole([]);
        var session = new FakeSession(
            new ScriptedTransport(request =>
                request.Path switch
                {
                    "/users/@me" => Replies.Json(200, $$"""{"id":"{{Ids.Bot}}","username":"probe-bot","bot":true}"""),
                    "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":0}"""),
                    "/users/@me/guilds" => Replies.Json(200, $$"""[{"id":"{{Ids.G1}}"}]"""),
                    var path when path == $"/guilds/{Ids.G1}" => Replies.Json(200, $$"""{"owner_id":"{{owner}}"}"""),
                    _ => Replies.Json(200, "{}"),
                }
            )
        );
        var services = TestServices.Create(console, open: (_, _) => Task.FromResult<IProbeSession>(session), logDirectory: directory.Path);

        var code = await ProbeApp.RunAsync(["doctor"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Equal(warns, console.Text.Contains("warn  $Second owns $G1", StringComparison.Ordinal));
        Assert.Equal(warns, console.Text.Contains(" owns ", StringComparison.Ordinal));
    }
}
