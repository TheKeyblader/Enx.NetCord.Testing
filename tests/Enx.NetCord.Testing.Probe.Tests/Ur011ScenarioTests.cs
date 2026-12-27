using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Journal;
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
    private static readonly string Announcement = Sf(25);
    private static readonly string Enforced = Sf(31);

    private static readonly string Attached = Sf(4);
    private static readonly string Kept = Sf(5);
    private static readonly string Removed = Sf(6);

    private static readonly string[] NotAutomated = ["9.g"];

    private const string Scheme = "Scheme \"x\" is not supported. Scheme must be one of ('http', 'https').";

    private static ProbeRestResponse Error(int status, int code, string message) =>
        Replies.Json(status, new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString());

    /// <summary>A 400 <c>50035</c> whose fields are dotted paths, written as the nested tree Discord sends.</summary>
    internal static ProbeRestResponse Form(params (string Path, string Code, string Message)[] errors)
    {
        var tree = new JsonObject();
        foreach (var (path, code, message) in errors)
        {
            var node = tree;
            foreach (var part in path.Split('.'))
            {
                if (node[part] is not JsonObject child)
                {
                    child = new JsonObject();
                    node[part] = child;
                }

                node = child;
            }

            if (node["_errors"] is not JsonArray list)
            {
                list = new JsonArray();
                node["_errors"] = list;
            }

            list.Add((JsonNode)new JsonObject { ["code"] = code, ["message"] = message });
        }

        return Replies.Json(
            400,
            new JsonObject
            {
                ["code"] = 50035,
                ["message"] = "Invalid Form Body",
                ["errors"] = tree,
            }.ToJsonString()
        );
    }

    private static ProbeRestResponse Messages(params string[] ids) =>
        Replies.Json(200, new JsonArray([.. ids.Select(id => (JsonNode)new JsonObject { ["id"] = id })]).ToJsonString());

    /// <summary>The answers the scenario expects: the fake's, and the observations the fake does not follow yet.</summary>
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
            "0.e" => Replies.Json(200, $$"""{"id":"{{Attached}}","attachments":[{"id":"{{Kept}}"},{"id":"{{Removed}}"}]}"""),
            "4.c" => Replies.Json(200, $$"""{"id":"{{Attached}}","attachments":[{"id":"{{Kept}}","filename":"probe-kept.txt"}]}"""),
            "1.a" => Form(("message_reference", "MESSAGE_REFERENCE_UNKNOWN_MESSAGE", "Unknown message")),
            "1.b" => Form(("embeds", "MAX_EMBED_SIZE_EXCEEDED", "Embed size exceeds maximum size of 6000")),
            "1.c" => Form(
                (
                    "allowed_mentions",
                    "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE",
                    "parse:[\"users\"] and users: [ids...] are mutually exclusive."
                )
            ),
            "1.d" => Form(("allowed_mentions.parse.0", "ENUM_TYPE_COERCE", "Value \"x\" is not a valid enum value.")),
            "1.e" => Form(
                ("embeds.0.url", "URL_TYPE_INVALID_SCHEME", Scheme),
                ("embeds.0.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")
            ),
            "2.a" => Form(("messages.1", "SET_TYPE_ALREADY_CONTAINS_VALUE", "The set already contains this value")),
            "2.b" => Error(400, 50034, "You can only bulk delete messages that are under 14 days old."),
            "2.c" or "6" => Error(403, 50003, "Cannot execute action on a DM channel"),
            "3" or "10.a" => Error(403, 50001, "Missing Access"),
            "4.a" => Error(403, 50005, "Cannot edit a message authored by another user"),
            "4.b" => Error(400, 50006, "Cannot send an empty message"),
            "4.d" => Form(("attachments.0", "ATTACHMENT_NOT_FOUND", "Attachment data not found")),
            "5" or "12.a" or "12.b" => Error(404, 10003, "Unknown Channel"),
            "7.a" or "7.b" or "7.c" or "7.d" or "7.e" or "7.f" or "7.g" => Replies.Json(
                200,
                $$"""{"id":"{{Pagination[request.Step[2] - 'a']}}"}"""
            ),
            "7.h" => Messages(Pagination[5], Pagination[4], Pagination[3], Pagination[2], Pagination[1]),
            "7.i" => Messages(Pagination[6], Pagination[5], Pagination[4], Pagination[3], Pagination[2]),
            "7.j" or "7.k" => Messages(Pagination[3], Pagination[2], Pagination[1]),
            "8" => Replies.Json(200, $$"""{"id":"{{Sf(9)}}","nonce":123}"""),
            "9.a" => Replies.Json(201, $$"""{"id":"{{Category}}","type":4}"""),
            "9.b" => Replies.Json(201, $$"""{"id":"{{Forum}}","type":15}"""),
            "9.c" => Replies.Json(201, $$"""{"id":"{{News}}","type":5}"""),
            "9.d" => Error(400, 50024, "Cannot execute action on this channel type"),
            "9.e" or "9.f" => Error(400, 50008, "Cannot send messages in a non-text channel"),
            "9.h" or "9.i" => Replies.Json(200, "[]"),
            "9.j" => Replies.Empty(204),
            "9.k" => Replies.Json(200, $$"""{"id":"{{Announcement}}","flags":0}"""),
            "9.l" => Replies.Json(200, $$"""{"id":"{{Announcement}}","flags":1}"""),
            "9.m" => Error(400, 40033, "This message has already been crossposted."),
            "9.n" => Error(404, 10008, "Unknown Message"),
            "10.b" => Form(("limit", "NUMBER_TYPE_COERCE", "Value \"abc\" is not int.")),
            "10.c" or "10.e" => Form(("content", "STRING_TYPE_CONVERT", "Could not interpret \"[]\" as string.")),
            "10.d" => Replies.Json(200, $$"""{"id":"{{Message}}","content":"123"}"""),
            "10.f" => Form(("content", "BASE_TYPE_BAD_TYPE", "Value must be of type string.")),
            "11.a" => Form(
                ("embeds.0.url", "URL_TYPE_INVALID_SCHEME", "Scheme \"ftp\" is not supported."),
                ("embeds.0.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")
            ),
            "11.b" => Form(("embeds.0.image.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")),
            "11.c" => Replies.Json(200, $$"""{"id":"{{Sf(30)}}","nonce":"123"}"""),
            "11.d" => Replies.Json(200, $$"""{"id":"{{Enforced}}","nonce":456}"""),
            "11.e" => Replies.Json(200, $$"""{"id":"{{Enforced}}","nonce":"456"}"""),
            _ => Error(500, 0, "the replica has no answer for step " + request.Step),
        };
    }

    // Step 12 sends bodies over 25 MiB, which every build of the plan and every run (its hash) pay for, whatever the steps selected: the
    // plan is built once, and the tests that are not about step 12 play it without that step.
    private static readonly ProbePlan Whole = ScenarioPlans.Build(new Ur011Messages());

    // The REST harness has no Gateway: the connection of step 11 and its windows are left out, and played by their own tests.
    private static readonly ProbePlan RestOnly = Whole with
    {
        Steps =
        [
            .. Whole
                .Steps.Where(s => s.Trigger is not (StepTrigger.Connect or StepTrigger.Disconnect))
                .Select(s => s with { Dispatches = null }),
        ],
    };

    private static readonly ProbePlan WithoutStep12 = RestOnly with
    {
        Steps = [.. RestOnly.Steps.Where(s => !s.Number.StartsWith("12.", StringComparison.Ordinal))],
    };

    private static Task<ScenarioHarness> RunAsync(Func<ProbeRestRequest, ProbeRestResponse> script, params string[] steps) =>
        RunAsync(WithoutStep12, script, steps);

    private static async Task<ScenarioHarness> RunAsync(
        ProbePlan plan,
        Func<ProbeRestRequest, ProbeRestResponse> script,
        params string[] steps
    )
    {
        var harness = ScenarioHarness.Create(script);
        var outcome = await harness.Runner.RunAsync(
            plan,
            ScenarioHarness.Settings(steps.Length == 0 ? null : steps),
            TestContext.Current.CancellationToken
        );
        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        return harness;
    }

    private static string? ReasonOf(ScenarioHarness harness, string step) =>
        harness.Journal.Of("step.end").Single(e => e["step"]!.GetValue<string>() == step)["reason"]?.GetValue<string>();

    [Fact]
    public async Task RunAsync_Ur011AgainstAConformingDiscord_EveryStepMatchesButTheOnesNotAutomated()
    {
        var harness = await RunAsync(RestOnly, Conforming);

        var verdicts = harness.Verdicts();
        Assert.All(NotAutomated, step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.All(verdicts.Where(v => !NotAutomated.Contains(v.Key)), v => Assert.True(v.Value == "match", $"step {v.Key}: {v.Value}"));
        Assert.Equal(RestOnly.Steps.Count, verdicts.Count);

        // Reverse order of creation; the temporary channel goes last, and the refused media channel leaves nothing to delete.
        Assert.Equal(
            ["/channels/{news}", "/channels/{forum}", "/channels/{category}", "/channels/{dm}", "{channel}"],
            harness.Journal.Of("cleanup").Select(c => c["resource"]!.GetValue<string>())
        );
        Assert.Equal($"/channels/{Ids.TempChannel}", harness.Transport.Requests[^1].Path);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.Contains(Ids.CH1, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_Ur011_PaginatesWithTheCapturedMessages()
    {
        var harness = await RunAsync(Conforming);

        static KeyValuePair<string, string> Pair(string name, string value) => new(name, value);

        Assert.Equal([Pair("limit", "5"), Pair("around", Pagination[3])], harness.Request("7.h").Query);
        Assert.Equal([Pair("before", Pagination[5]), Pair("after", Pagination[1])], harness.Request("7.i").Query);
        Assert.Equal([Pair("limit", "3"), Pair("after", Pagination[0])], harness.Request("7.j").Query);
        Assert.Equal([Pair("limit", "3"), Pair("before", Pagination[6]), Pair("after", Pagination[0])], harness.Request("7.k").Query);
    }

    [Theory]
    [InlineData("7.i", 4, 0, "before wins over after (the fake before PAR-ERR-04A)")]
    [InlineData("7.j", 6, 4, "the newest messages after the cursor")]
    [InlineData("7.k", 5, 3, "the window hangs from before")]
    [InlineData("7.k", 6, 4, "after alone, the newest messages")]
    public async Task RunAsync_Ur011_AnotherWindowIsNamed(string step, int newest, int oldest, string alternative)
    {
        var ids = Enumerable.Range(oldest, newest - oldest + 1).Reverse().Select(i => Pagination[i]).ToArray();

        var harness = await RunAsync(request => request.Step == step ? Messages(ids) : Conforming(request), "7");

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(alternative, harness.AlternativeOf(step));
    }

    [Fact]
    public async Task RunAsync_Ur011Step10_SendsTheContentOfEachVariantInItsOwnType()
    {
        var harness = await RunAsync(Conforming, "0", "10");

        Assert.Equal("""{"content":[]}""", harness.Request("10.c").Body);
        Assert.Equal("""{"content":123}""", harness.Request("10.d").Body);
        Assert.Equal("""{"content":[]}""", harness.Request("10.e").Body);
        Assert.Equal("""{"content":{}}""", harness.Request("10.f").Body);
        Assert.EndsWith("/messages/1", harness.Request("10.c").Path, StringComparison.Ordinal);
        Assert.All(["10.d", "10.e", "10.f"], step =>
            Assert.EndsWith($"/messages/{Message}", harness.Request(step).Path, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task RunAsync_Ur011_SendsTheOversizedEmbedWithEveryPieceWithinItsOwnLimit()
    {
        var harness = await RunAsync(Conforming, "0", "1.b");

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
    public async Task RunAsync_Ur011Step12_SendsMoreThan25MiBThatThePlanAbbreviatesAndTheJournalTruncates()
    {
        var harness = await RunAsync(Whole, Conforming, "12");

        var body = harness.Request("12.a").Body!;
        Assert.Equal(26_214_446, System.Text.Encoding.UTF8.GetByteCount(body));
        Assert.Equal("/channels/1/messages", harness.Request("12.a").Path);

        var journaled = BodySanitizer.Body(body)!;
        Assert.True(journaled["truncated"]!.GetValue<bool>());
        Assert.Equal(body.Length, journaled["length"]!.GetValue<int>());
        Assert.Equal(1024, journaled["head"]!.GetValue<string>().Length);

        var rendered = PlanRenderer.Render(Whole);
        Assert.Contains("<'a' x 26214400>", rendered);
        Assert.True(rendered.Length < 40_000, $"{rendered.Length} characters");
    }

    [Theory]
    [InlineData("12.a")]
    [InlineData("12.b")]
    public async Task RunAsync_Ur011_WhenDiscordJudgesTheSizeFirst_Step12IsAMismatchThatNamesIt(string step)
    {
        var harness = await RunAsync(
            Whole,
            request => request.Step == step ? Error(413, 40005, "Request entity too large") : Conforming(request),
            "12"
        );

        Assert.Equal("size judged before the channel", harness.AlternativeOf(step));
    }

    [Fact]
    public async Task RunAsync_Ur011Step4c_ListsTheFirstAttachmentOnly()
    {
        var harness = await RunAsync(Conforming, "0", "4.c");

        Assert.Equal(["probe-kept.txt", "probe-removed.txt"], harness.Request("0.e").Files.Select(f => f.Name));
        Assert.Equal($$"""{"attachments":[{"id":"{{Kept}}"}]}""", harness.Request("4.c").Body);
        Assert.EndsWith($"/messages/{Attached}", harness.Request("4.c").Path, StringComparison.Ordinal);
        Assert.Equal("match", harness.Verdicts()["4.c"]);
    }

    [Fact]
    public async Task RunAsync_Ur011Step4c_WhenTheOmittedAttachmentStays_IsAMismatchThatNamesIt()
    {
        var harness = await RunAsync(
            request =>
                request.Step == "4.c"
                    ? Replies.Json(200, $$"""{"attachments":[{"id":"{{Kept}}"},{"id":"{{Removed}}"}]}""")
                    : Conforming(request),
            "0",
            "4.c"
        );

        Assert.Equal("the attachment the list omits is kept too", harness.AlternativeOf("4.c"));
    }

    [Fact]
    public async Task Ur011Step12b_ThroughTheRealHandler_SendsTheWholeFileAndJournalsOnlyItsNameAndSize()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var journal = new MemoryJournal(time: time);
        var configuration = Ids.Configuration();
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, FakeTokens.Bot()),
            TargetPolicy.From(configuration),
            "DiscordBot (https://example.com, 1.0.0)"
        )
        {
            Journal = journal.Writer,
        };
        long sent = 0;
        var stub = new StubHandler(message =>
        {
            sent = message.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult().LongLength;
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
            {
                Content = new StringContent("""{"code":10003,"message":"Unknown Channel"}"""),
            };
        });
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, time)));
        var step = Whole.Steps.Single(s => s.Number == "12.b");
        var request = Execution.RequestFactory.Build(
            step.Request!,
            step.Number,
            new Execution.RunState(configuration, "101500"),
            journal.Redactor,
            step.Expectation
        );

        var response = await transport.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(404, response.Status);
        Assert.True(sent > 25 * 1024 * 1024 + 1, $"{sent} bytes sent");
        Assert.True(journal.Text.Length < 10_000, $"{journal.Text.Length} characters journaled");
        var file = journal.Of("rest").Single()["request_body"]!["files"]![0]!;
        Assert.Equal(25 * 1024 * 1024 + 1, file["size"]!.GetValue<int>());
    }

    [Fact]
    public async Task RunAsync_Ur011WithAnEmptyDm_0bSaysSoAndTheStepsThatNeedItRepeatIt()
    {
        var harness = await RunAsync(request => request.Step == "0.b" ? Replies.Json(200, "[]") : Conforming(request));

        var verdicts = harness.Verdicts();
        Assert.Equal("mismatch", verdicts["0.b"]);
        Assert.Equal("empty DM: write to the bot from the operator account", harness.AlternativeOf("0.b"));
        Assert.All(["2.c", "4.a", "6"], step =>
        {
            Assert.Equal("inconclusive", verdicts[step]);
            Assert.Contains("if-none:write-to-the-bot-from-the-operator-account", ReasonOf(harness, step));
        });
        Assert.All(verdicts.Where(v => v.Key is not ("0.b" or "2.c" or "4.a" or "6") && !NotAutomated.Contains(v.Key)), v =>
            Assert.True(v.Value == "match", $"step {v.Key}: {v.Value}")
        );
        Assert.DoesNotContain(harness.Transport.Requests, r =>
            r.Path.Contains("/messages/bulk-delete", StringComparison.Ordinal) && r.Path.Contains(Ids.Dm, StringComparison.Ordinal)
        );
    }

    // 2.c, 4.a and 6 bulk delete, edit and delete "the message of the other party": on a message of the bot they would really act.
    [Fact]
    public async Task RunAsync_Ur011WhenTheNewestDmMessageIsNotTheOperators_NothingDestructiveIsSentOnIt()
    {
        var harness = await RunAsync(request =>
            request.Step == "0.b" ? Replies.Json(200, $$"""[{"id":"{{Theirs}}","author":{"id":"{{Ids.Bot}}"} }]""") : Conforming(request)
        );

        var verdicts = harness.Verdicts();
        Assert.Equal("the newest message is the bot's: write to the bot from the operator account", harness.AlternativeOf("0.b"));
        Assert.All(["2.c", "4.a", "6"], step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "2.c" or "4.a" or "6");
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.Contains(Theirs, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, "match", null)]
    [InlineData(true, "mismatch", "a second MESSAGE_CREATE")]
    public async Task RunAsync_Ur011Step11_ExpectsOneMessageCreateForTheEnforcedNonce(bool duplicated, string verdict, string? alternative)
    {
        var fixture = new GatewayFixture();
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        var sequence = 10;

        var outcome = await fixture.RunAsync(
            Whole,
            request =>
            {
                if (request.Step == "11.d" || (duplicated && request.Step == "11.e"))
                {
                    server!.Push(
                        Wire.Dispatch(
                            "MESSAGE_CREATE",
                            sequence++,
                            $$"""{"id":"{{Enforced}}","channel_id":"{{Ids.TempChannel}}","guild_id":"{{Ids.G1}}","type":0,"content":"probe enforce nonce","author":{"id":"{{Ids.Bot}}"} }"""
                        )
                    );
                }

                return Conforming(request);
            },
            steps: ["11"]
        );

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Equal("match", fixture.Verdicts()["11.d"]);
        Assert.Equal(verdict, fixture.Verdicts()["11.e"]);
        var expectation = fixture.Expectations("11.e").SingleOrDefault(x => x["verdict"]!.GetValue<string>() == "mismatch");
        Assert.Equal(alternative, expectation?["alternative"]?.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_Ur011InAGuildWithoutCommunityNorNews_TheChannelsItRefusesLeaveTheirStepsInconclusiveAndNothingToDelete()
    {
        var harness = await RunAsync(request =>
            request.Step is "9.b" or "9.c" ? Error(400, 50035, "Invalid Form Body") : Conforming(request)
        );

        var verdicts = harness.Verdicts();
        Assert.All(["9.b", "9.c"], step => Assert.Equal("mismatch", verdicts[step]));
        Assert.Equal("guild without the Community feature", harness.AlternativeOf("9.b"));
        Assert.Equal("guild without the NEWS feature", harness.AlternativeOf("9.c"));
        Assert.All(["9.f", "9.g", "9.i", "9.k", "9.l", "9.m"], step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.All(["9.a", "9.d", "9.e", "9.h", "9.j", "9.n"], step => Assert.Equal("match", verdicts[step]));
        Assert.Equal(
            ["/channels/{category}", "/channels/{dm}", "{channel}"],
            harness.Journal.Of("cleanup").Select(c => c["resource"]!.GetValue<string>())
        );
    }

    [Fact]
    public async Task RunAsync_Ur011_WhenDiscordCreatesTheMediaChannel_9dNamesItAndTheChannelIsDeleted()
    {
        var harness = await RunAsync(request =>
            request.Step == "9.d" && !request.IsCleanup ? Replies.Json(201, $$"""{"id":"{{Sf(24)}}","type":16}""") : Conforming(request)
        );

        Assert.Equal("the media channel is created (the fake creates it in any guild)", harness.AlternativeOf("9.d"));
        Assert.Contains("/channels/{media}", harness.Journal.Of("cleanup").Select(c => c["resource"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("1.c", "error on allowed_mentions.users (the fake before PAR-ERR-04A)")]
    [InlineData("3", "refused as a channel type (the fake before PAR-ERR-04B)")]
    [InlineData("5", "structure checked first (the fake before PAR-ERR-03C)")]
    [InlineData("9.f", "the forum code of the docs (the fake before PAR-ERR-04A)")]
    [InlineData("10.b", "channel looked up first (the fake before PAR-ERR-03C)")]
    [InlineData("10.c", "the type error of an array (the fake before PAR-ERR-04D)")]
    [InlineData("10.d", "the number is refused (the fake before PAR-ERR-04D)")]
    [InlineData("10.e", "the type error of an array (the fake before PAR-ERR-04D)")]
    [InlineData("11.a", "the scheme error alone (the fake before PAR-ERR-04D)")]
    [InlineData("11.b", "the scheme error then the URL error (the fake before PAR-ERR-04D)")]
    [InlineData("11.e", "the nonce of the first send comes back (the fake before PAR-ERR-04D)")]
    public async Task RunAsync_Ur011_AnOldAnswerIsAMismatchThatNamesItsFake(string step, string alternative)
    {
        var old = step switch
        {
            "1.c" => Form(("allowed_mentions.users", "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE", "x")),
            "3" => Error(400, 50024, "Cannot execute action on this channel type"),
            "5" => Error(400, 50006, "Cannot send an empty message"),
            "9.f" => Error(400, 40058, "Cannot send a message in a forum channel"),
            "10.c" or "10.d" or "10.e" => Form(("content", "BASE_TYPE_BAD_TYPE", "Value must be of type string.")),
            "11.a" => Form(("embeds.0.url", "URL_TYPE_INVALID_SCHEME", "Scheme \"ftp\" is not supported.")),
            "11.b" => Form(
                ("embeds.0.image.url", "URL_TYPE_INVALID_SCHEME", Scheme),
                ("embeds.0.image.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")
            ),
            "11.e" => Replies.Json(200, $$"""{"id":"{{Enforced}}","nonce":456}"""),
            _ => Error(404, 10003, "Unknown Channel"),
        };

        var harness = await RunAsync(request => request.Step == step ? old : Conforming(request));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(alternative, harness.AlternativeOf(step));
    }

    [Fact]
    public async Task RunAsync_Ur011Step11_SendsTheTwoNoncesInTheTypesOfThePointAndExpectsTheFirstMessageAgain()
    {
        var harness = await RunAsync(Conforming, "11");

        Assert.Equal("123", JsonNode.Parse(harness.Request("11.c").Body!)!["nonce"]!.GetValue<string>());
        Assert.Equal(456, JsonNode.Parse(harness.Request("11.d").Body!)!["nonce"]!.GetValue<int>());
        Assert.Equal("456", JsonNode.Parse(harness.Request("11.e").Body!)!["nonce"]!.GetValue<string>());
        Assert.True(JsonNode.Parse(harness.Request("11.e").Body!)!["enforce_nonce"]!.GetValue<bool>());
        Assert.All(["11.a", "11.b", "11.c", "11.d", "11.e"], step => Assert.Equal("match", harness.Verdicts()[step]));
    }

    [Fact]
    public void Plan_Ur011_AsksForTheOperatorAndG1ButNoOptionalKey_AndHasNoLiteralId()
    {
        Assert.Equal(["Channels:CH2", "Guilds:G1", "Users:Operator"], Whole.Requires);
        Assert.Contains(Whole.DeclaredCosts, c => c is DestructiveCost);
        Assert.Equal(NotAutomated, Whole.Steps.Where(s => s.Trigger == StepTrigger.NotAutomated).Select(s => s.Number));
        Assert.DoesNotMatch(@"\d{15,}", PlanRenderer.Render(Whole));
    }

    [Fact]
    public void Plan_Ur011_TheBulkDeleteOfTheDmNamesTheForeignMessageAndThePartialRerunIsRecalled()
    {
        var plan = WithoutStep12;

        Assert.Contains(plan.Steps.Single(s => s.Number == "2.c").Expectation!.Alternatives, a =>
            a.Label == "foreign message refused" && a.Expectation.Status == 400
        );
        Assert.Contains(plan.Deviations, d =>
            d.Contains("2.c", StringComparison.Ordinal) && d.Contains("throwaway", StringComparison.Ordinal)
        );
        Assert.Contains(plan.Deviations, d => d.Contains("--steps 0,3", StringComparison.Ordinal));
        Assert.Contains("deviation a partial rerun (--steps) must include 0", PlanRenderer.Render(plan));
    }
}
