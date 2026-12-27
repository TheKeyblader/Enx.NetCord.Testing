using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// No data of a third party in anything written (MP-01T): in the journal, the summary and the console, whatever the shape
/// that carries it, while the expectations are still judged on what Discord answered.
/// </summary>
public sealed class ThirdPartyFilterTests
{
    private const string Third = "900000000000000009";
    private const string Login = "zz_third_login";
    private const string GlobalName = "Zz Third Global";
    private const string Nick = "zz third nick";
    private const string Avatar = "a_fedcba9876543210fedcba9876543210";
    private const string Words = "zz words of a third party";

    // The third party's user object, partial user, member without user and message: what the shapes below carry.
    private const string User =
        """{"id":"900000000000000009","username":"zz_third_login","global_name":"Zz Third Global","avatar":"a_fedcba9876543210fedcba9876543210","discriminator":"0"}""";

    private const string Member =
        """{"nick":"zz third nick","avatar":"a_fedcba9876543210fedcba9876543210","roles":["100000000000000005"],"joined_at":"2026-01-01T00:00:00+00:00"}""";

    private const string Message =
        """{"id":"600000000000000001","channel_id":"200000000000000001","type":0,"content":"zz words of a third party","embeds":[{"title":"zz words of a third party"}],"author":USER,"member":MEMBER}""";

    // Name, body, and what must still be read in the journal.
    public static TheoryData<string, string, string[]> Shapes =>
        new()
        {
            { "a member list", """[{"user":USER,"nick":"zz third nick","roles":[],"joined_at":"x"}]""", [] },
            {
                "a member",
                """{"user":USER,"nick":"zz third nick","roles":[],"joined_at":"2026-01-02"}""",
                ["\"joined_at\":\"2026-01-02\""]
            },
            {
                "members-search",
                """{"guild_id":"100000000000000001","members":[{"member":{"user":USER,"nick":"zz third nick","roles":[],"joined_at":"x"},"join_source_type":0}],"total_result_count":1}""",
                ["total_result_count", "join_source_type"]
            },
            { "a ban list", """[{"reason":"zz words of a third party","user":USER}]""", [] },
            { "messages", "[MESSAGE]", ["600000000000000001", "200000000000000001", "\"type\":0"] },
            {
                "a mention in a message of the operator",
                """{"id":"600000000000000002","author":{"id":"300000000000000001","username":"op"},"mentions":[USER],"content":"hello","referenced_message":MESSAGE}""",
                ["hello", "600000000000000002"]
            },
            {
                "a mention with its member",
                """{"author":{"id":"300000000000000001","username":"op"},"mentions":[{"id":"900000000000000009","username":"zz_third_login","member":MEMBER}]}""",
                []
            },
            {
                "an interaction of another",
                """{"author":{"id":"400000000000000002","username":"bot"},"interaction_metadata":{"id":"600000000000000003","type":2,"user":USER},"interaction":{"id":"600000000000000004","type":2,"name":"cmd","user":USER,"member":MEMBER}}""",
                ["cmd"]
            },
            { "the users of a reaction", "[USER,USER]", [] },
            { "an invite", """{"code":"x","inviter":USER,"target_user":USER,"uses":1}""", ["\"uses\":1"] },
            {
                "an emoji and a sticker",
                """{"emojis":[{"id":"600000000000000005","name":"party","user":USER}],"stickers":[{"id":"600000000000000006","name":"glad","user":USER}]}""",
                ["party", "glad", "600000000000000005"]
            },
            {
                "an application team",
                """{"id":"400000000000000001","name":"app","owner":USER,"team":{"owner_user_id":"900000000000000009","members":[{"membership_state":2,"user":USER}]}}""",
                ["app"]
            },
            {
                "thread members",
                """[{"id":"200000000000000009","user_id":"900000000000000009","join_timestamp":"x","member":{"user":USER,"nick":"zz third nick","roles":[]}}]""",
                []
            },
            {
                "event users",
                """[{"guild_scheduled_event_id":"600000000000000007","user":USER,"member":MEMBER}]""",
                ["600000000000000007"]
            },
            {
                "an audit log",
                """{"audit_log_entries":[{"id":"600000000000000008","user_id":"900000000000000009","target_id":"900000000000000009","changes":[{"key":"nick","new_value":"zz third nick"}],"action_type":24}],"users":[USER]}""",
                ["audit_log_entries"]
            },
            {
                "resolved data",
                """{"data":{"resolved":{"users":{"900000000000000009":USER},"members":{"900000000000000009":MEMBER}}}}""",
                ["resolved"]
            },
            {
                "a member without its user next to a user id",
                """{"d":{"user_id":"900000000000000009","member":MEMBER,"guild_id":"100000000000000001","channel_id":"200000000000000001"}}""",
                ["100000000000000001"]
            },
            { "a lone member", """{"member":MEMBER}""", [] },
            { "MESSAGE_CREATE", """{"op":0,"t":"MESSAGE_CREATE","s":2,"d":MESSAGE}""", ["MESSAGE_CREATE"] },
            {
                "TYPING_START",
                """{"op":0,"t":"TYPING_START","d":{"user_id":"900000000000000009","timestamp":1,"member":{"user":USER,"nick":"zz third nick","roles":[]},"channel_id":"200000000000000001"}}""",
                ["TYPING_START", "200000000000000001"]
            },
            {
                "a reaction to the bot",
                """{"op":0,"t":"MESSAGE_REACTION_ADD","d":{"user_id":"900000000000000009","message_author_id":"400000000000000002","message_id":"600000000000000001","emoji":{"name":"x"}}}""",
                ["600000000000000001"]
            },
            {
                "a reaction of the operator to a third party",
                """{"d":{"user_id":"300000000000000001","message_author_id":"900000000000000009","emoji":{"name":"x"}}}""",
                ["300000000000000001"]
            },
            {
                "GUILD_CREATE event creators",
                """{"d":{"id":"100000000000000001","name":"g","roles":[],"joined_at":"x","owner_id":"300000000000000001","guild_scheduled_events":[{"id":"600000000000000009","name":"meet","creator_id":"900000000000000009","creator":USER}]}}""",
                ["meet", "300000000000000001", "joined_at"]
            },
            {
                "removed thread members",
                """{"d":{"id":"200000000000000009","removed_member_ids":["900000000000000009","300000000000000001"]}}""",
                ["300000000000000001"]
            },
            {
                "members not found",
                """{"d":{"guild_id":"100000000000000001","not_found":["900000000000000009"],"chunk_index":0}}""",
                ["chunk_index"]
            },
            {
                "permission overwrites",
                """[{"id":"200000000000000001","permission_overwrites":[{"id":"900000000000000009","type":1,"allow":"0","deny":"1024"},{"id":"100000000000000005","type":0,"allow":"0","deny":"0"}]}]""",
                ["100000000000000005", "1024"]
            },
            {
                "command permissions",
                """{"permissions":[{"id":"900000000000000009","type":2,"permission":false}]}""",
                ["\"permission\":false"]
            },
            {
                "a partial user",
                """{"user":{"id":"900000000000000009"},"status":"online","activities":[{"name":"zz words of a third party"}]}""",
                []
            },
            { "a numeric ID", """{"user_id":900000000000000009,"nick":"zz third nick"}""", [] },
            { "a numeric ID of a user", """{"id":900000000000000009,"username":"zz_third_login"}""", [] },
            { "a user without an ID", """{"author":{"username":"zz_third_login","global_name":"Zz Third Global"}}""", [] },
            {
                "escaped keys and values",
                """{"us\u0065r":{"i\u0064":"\u0039\u0030\u0030000000000000009","userna\u006de":"zz_third_\u006cogin"},"n\u0069ck":"zz third nick","roles":[]}""",
                []
            },
            {
                "the ID elsewhere in the entry",
                """{"users":[USER],"url":"https://discord.com/users/900000000000000009","seen":{"900000000000000009":1},"ids":[900000000000000009]}""",
                ["https://discord.com/users/third-party#1"]
            },
            // The author is under member.user: an interaction of a guild has nothing at its root that says whose it is.
            {
                "a command of a third party with a text option",
                """{"op":0,"t":"INTERACTION_CREATE","d":{"id":"600000000000000010","type":2,"guild_id":"100000000000000001","channel_id":"200000000000000001","locale":"zz third nick","member":{"user":USER,"nick":"zz third nick","roles":[],"joined_at":"2026-01-02"},"data":{"name":"say","type":1,"options":[{"type":3,"name":"text","value":"zz words of a third party"}]}}}""",
                ["INTERACTION_CREATE", "100000000000000001", "200000000000000001", "\"type\":2"]
            },
            {
                "a modal of a third party",
                """{"d":{"type":5,"guild_id":"100000000000000001","member":{"user":USER,"roles":[]},"data":{"custom_id":"m","components":[{"type":18,"component":{"type":4,"custom_id":"t","value":"zz words of a third party"}},{"type":1,"components":[{"type":4,"value":"zz words of a third party"}]}]}}}""",
                ["\"type\":5"]
            },
            {
                "a click of a third party",
                """{"d":{"type":3,"channel_id":"200000000000000001","member":{"user":USER,"roles":[]},"data":{"custom_id":"b","component_type":3,"values":["zz words of a third party"]},"message":{"id":"600000000000000001","author":{"id":"400000000000000002","username":"bot"},"content":"zz words of a third party"}}}""",
                ["\"type\":3", "200000000000000001"]
            },
            {
                "an autocomplete of a third party",
                """{"d":{"type":4,"channel_id":"200000000000000001","member":{"user":USER,"roles":[]},"data":{"name":"say","options":[{"type":3,"name":"text","value":"zz words of a third party","focused":true}]}}}""",
                ["\"type\":4", "200000000000000001"]
            },
            // The known account of the object keeps it whole; the member of a third party in it goes.
            {
                "a known author beside the member of a third party",
                """{"author":{"id":"300000000000000001","username":"op"},"content":"hello","member":{"user":USER,"nick":"zz third nick","roles":[]}}""",
                ["hello", "300000000000000001"]
            },
            {
                "a known user beside the member of a third party",
                """{"user":{"id":"300000000000000001","username":"op"},"status":"online","member":{"user":USER,"nick":"zz third nick","roles":[]}}""",
                ["online", "300000000000000001"]
            },
            // The other way round: the account of the object is the third party, whoever its member is.
            {
                "a third author beside a known member",
                """{"author":USER,"content":"zz words of a third party","member":{"user":{"id":"300000000000000001","username":"op"},"nick":"zz third nick","roles":[]}}""",
                []
            },
            {
                "a third user beside a known member",
                """{"user":USER,"nick":"zz third nick","member":{"user":{"id":"300000000000000001","username":"op"},"roles":[]}}""",
                []
            },
            {
                "the resource of a callback",
                """{"interaction":{"id":"600000000000000004","type":3},"resource":{"type":4,"message":MESSAGE}}""",
                ["600000000000000004", "600000000000000001"]
            },
            {
                "a thread with the membership of the bot",
                """{"id":"200000000000000009","type":11,"owner_id":"900000000000000009","member":{"id":"200000000000000009","user_id":"400000000000000002","join_timestamp":"x"},"message":MESSAGE}""",
                ["join_timestamp", "400000000000000002"]
            },
            {
                "active threads and their members",
                """{"threads":[{"id":"200000000000000009","owner_id":"900000000000000009"}],"members":[{"id":"200000000000000009","user_id":"900000000000000009","member":{"user":USER,"nick":"zz third nick","roles":[]}}]}""",
                ["200000000000000009"]
            },
            { "a webhook with its creator", """{"id":"600000000000000011","type":1,"name":"hook","user":USER}""", ["hook"] },
            {
                "an integration",
                """{"id":"600000000000000012","name":"stream","type":"twitch","user":USER,"account":{"id":"1","name":"zz_third_login"}}""",
                ["stream", "twitch"]
            },
            {
                "the nicknames of a group DM",
                """{"id":"500000000000000002","type":3,"nicks":[{"id":"900000000000000009","nick":"zz third nick"}]}""",
                ["500000000000000002"]
            },
            {
                "the installer of the application",
                """{"d":{"member":{"user":{"id":"300000000000000001","username":"op"},"roles":[]},"authorizing_integration_owners":{"0":"100000000000000001","1":"900000000000000009"}}}""",
                ["authorizing_integration_owners", "100000000000000001"]
            },
            {
                "the role of the bot of a third party",
                """[{"id":"100000000000000005","name":"r","tags":{"bot_id":"900000000000000009"}}]""",
                ["100000000000000005"]
            },
            {
                "an audit entry on a third member",
                """{"audit_log_entries":[{"user_id":"300000000000000001","target_id":"900000000000000009","action_type":24,"reason":"zz words of a third party","changes":[{"key":"nick","new_value":"zz third nick"}]}]}""",
                ["300000000000000001", "\"action_type\":24"]
            },
            {
                "an audit entry on the overwrite of a third member",
                """{"audit_log_entries":[{"user_id":"300000000000000001","target_id":"200000000000000001","action_type":13,"options":{"id":"900000000000000009","type":"1"}}]}""",
                ["200000000000000001"]
            },
            {
                "a forwarded message",
                """{"author":{"id":"300000000000000001","username":"op"},"message_snapshots":[{"message":{"type":0,"content":"zz words of a third party","embeds":[{"title":"zz words of a third party"}],"timestamp":"2026-01-02"}}]}""",
                ["\"message\":{\"dropped\":\"third-party\",\"type\":0,\"timestamp\":\"2026-01-02\"}"]
            },
        };

    // The witness of the cases above: the same interaction by the operator stays whole, and the bot's role and the target of an
    // audit entry that is no account are not touched.
    [Theory]
    [InlineData(
        """{"d":{"type":2,"locale":"fr","member":{"user":{"id":"300000000000000001","username":"op"},"nick":"n","roles":[],"joined_at":"x"},"data":{"name":"say","options":[{"type":3,"name":"text","value":"hello"}]}}}"""
    )]
    [InlineData("""{"d":{"type":2,"user":{"id":"300000000000000001","username":"op"},"data":{"name":"say"}}}""")]
    [InlineData("""[{"id":"100000000000000005","tags":{"bot_id":"400000000000000002"}}]""")]
    [InlineData(
        """{"audit_log_entries":[{"user_id":"300000000000000001","target_id":"200000000000000009","action_type":11,"changes":[1]}]}"""
    )]
    [InlineData("""{"member":{"id":"200000000000000009","join_timestamp":"x","flags":0}}""")]
    [InlineData("""{"users":[{"id":"1234","username":"zz"}],"count":1234}""")]
    public void Journal_KeepsWhatIsNotAThirdPartys(string body)
    {
        var journal = new MemoryJournal();

        journal.Writer.Write("rest", "1", new JsonObject { ["response_body"] = JsonNode.Parse(body) });

        var written = journal.Of("rest")[0]["response_body"]!;
        if (body.Contains("\"count\":1234", StringComparison.Ordinal))
        {
            // A number that is no snowflake names nobody, even when a user object used it as its ID.
            Assert.Equal(1234, written["count"]!.GetValue<int>());
            return;
        }

        Assert.Equal(JsonNode.Parse(body)!.ToJsonString(), written.ToJsonString());
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Journal_WhateverCarriesAThirdParty_WritesNoneOfItsData(string shape, string body, string[] kept)
    {
        var journal = new MemoryJournal();
        var node = Body(body);

        journal.Writer.Write("rest", "1", new JsonObject { ["response_body"] = node });

        AssertNothingOfTheThird(journal.Text, shape);
        AssertNothingOfTheThird(SummaryWriter.Build(journal.Text.Split('\n')), shape);
        foreach (var text in kept)
        {
            Assert.True(journal.Text.Contains(text, StringComparison.Ordinal), $"{shape}: '{text}' is gone from {journal.Text}");
        }

        Assert.Contains("\"third_party\":", journal.Text, StringComparison.Ordinal);
        // What is given to the filter is not touched: the expectations read it.
        Assert.Equal(Body(body).ToJsonString(), node.ToJsonString());
    }

    [Fact]
    public void Journal_KeepsTheLengthAndOrderOfAList_AndOneRefPerAccount()
    {
        var journal = new MemoryJournal();
        const string other = """{"id":"900000000000000010","username":"zz_other"}""";
        var body =
            $$$"""[{"user":{{{User}}}},{"user":{"id":"{{{Ids.Second}}}","username":"second"}},{"user":{{{other}}}},{"user":{{{User}}}}]""";

        journal.Writer.Write("rest", "1", new JsonObject { ["response_body"] = JsonNode.Parse(body) });
        // A later entry names the first third party by its ID alone.
        journal.Writer.Write(
            "rest",
            "2",
            new JsonObject
            {
                ["path"] = $"/guilds/x/bans/{Third}",
                ["query"] = new JsonObject { ["after"] = Third },
            }
        );

        var list = journal.Of("rest")[0]["response_body"]!.AsArray();
        Assert.Equal(4, list.Count);
        Assert.Equal("""{"dropped":"third-party","ref":"third-party#1"}""", list[0]!.ToJsonString());
        Assert.Equal("second", list[1]!["user"]!["username"]!.GetValue<string>());
        Assert.Equal("third-party#2", list[2]!["ref"]!.GetValue<string>());
        Assert.Equal("third-party#1", list[3]!["ref"]!.GetValue<string>());
        Assert.Equal(3, journal.Of("rest")[0]["third_party"]!.GetValue<int>());
        Assert.Equal("/guilds/x/bans/third-party#1", journal.Of("rest")[1]["path"]!.GetValue<string>());
        Assert.Equal("third-party#1", journal.Of("rest")[1]["query"]!["after"]!.GetValue<string>());
        Assert.Contains("## Left out (third parties)", SummaryWriter.Build(journal.Text.Split('\n')), StringComparison.Ordinal);
    }

    [Fact]
    public void Journal_KeepsTheConfiguredAccountsTheBotAndTheMadeUpId()
    {
        var journal = new MemoryJournal();
        var users = new JsonArray([
            .. new[] { Ids.Operator, Ids.Second, Ids.Bot, Ids.App, TargetPolicy.Sentinel }.Select(id =>
                (JsonNode)
                    new JsonObject
                    {
                        ["user"] = new JsonObject { ["id"] = id, ["username"] = "name of " + id },
                        ["nick"] = "kept",
                    }
            ),
        ]);

        journal.Writer.Write(
            "rest",
            "1",
            new JsonObject
            {
                ["response_body"] = users,
                ["request_body"] = new JsonObject { ["user_id"] = "1" },
            }
        );

        Assert.DoesNotContain("third", journal.Text, StringComparison.Ordinal);
        Assert.Equal(users.ToJsonString(), journal.Of("rest")[0]["response_body"]!.ToJsonString());
    }

    [Theory]
    [InlineData("""{"author":{"id":"900000000000000009","username":"zz_third_login"},"author":{}}""")]
    [InlineData("""{"nick":"zz third nick","nick":"zz third nick","user_id":"900000000000000009"}""")]
    [InlineData("""[{"user":{"username":"zz_third_login"}},""")]
    [InlineData("DEEP")]
    public void Body_ThatCannotBeRead_IsNotWritten(string body)
    {
        if (body == "DEEP")
        {
            body = string.Concat(Enumerable.Repeat("[", 70)) + User + string.Concat(Enumerable.Repeat("]", 70));
        }

        var journal = new MemoryJournal();

        var node = BodySanitizer.Body(body, thirdParties: journal.Writer.ThirdParties);

        Assert.Equal("unreadable", node!["dropped"]!.GetValue<string>());
        AssertNothingOfTheThird(node.ToJsonString(), body);
    }

    [Theory]
    [InlineData("<html>bad gateway</html>")]
    [InlineData("plain text")]
    public void Body_ThatIsNotJson_IsKept(string body)
    {
        var node = BodySanitizer.Body(body, thirdParties: new MemoryJournal().Writer.ThirdParties);

        Assert.Equal(body, node!.GetValue<string>());
    }

    [Fact]
    public void Body_TooLongToBeKept_HasItsHeadCutFromTheFilteredJson()
    {
        var body = $$"""[{"user":{{User}},"nick":"zz third nick"},"{{new string('x', BodySanitizer.MaxBodyBytes)}}"]""";

        var node = BodySanitizer.Body(body, thirdParties: new MemoryJournal().Writer.ThirdParties);

        Assert.True(node!["truncated"]!.GetValue<bool>());
        Assert.StartsWith(
            "[{\"dropped\":\"third-party\",\"ref\":\"third-party#1\"},",
            node["head"]!.GetValue<string>(),
            StringComparison.Ordinal
        );
        AssertNothingOfTheThird(node.ToJsonString(), "truncated");
    }

    // The point of the run: the verdicts are judged on the answer, what is written and said comes from the filtered one.
    [Fact]
    public async Task Run_JudgesOnTheAnswer_AndQuotesNothingOfAThirdParty()
    {
        using var directory = new TempDirectory();
        var list =
            $$$"""[{"user":{{{User}}},"reason":"zz words of a third party"},{"user":{"id":"{{{Ids.Second}}}","username":"second"}}]""";
        var scenario = new Inline("UR-960", s =>
        {
            var guild = s.Guild("G1");
            // Holds on the answer, not on what is written.
            s.Step("1", "present")
                .Rest(HttpMethod.Get, $"/guilds/{guild}/bans")
                .Capture("[0].user.id", out var first)
                .Expect(Expect.Status(200).WithBody("[0].user.username", Json.Present).WithBody("[0].user.id", Json.Present));
            // Would hold on what is written: the absence must stay a mismatch.
            s.Step("2", "absent")
                .Rest(HttpMethod.Get, $"/guilds/{guild}/bans")
                .Expect(Expect.Status(200).WithBody("[0].user.username", Json.Absent));
            s.Step("3", "another value")
                .Rest(HttpMethod.Get, $"/guilds/{guild}/bans")
                .Expect(Expect.Status(200).WithBody("[0].user.username", Json.Is("someone else")).WithBody("[0].reason", Json.Absent))
                .Observe("name", "[0].user.username")
                .Observe("id", "[0].user.id")
                .Observe("all", "$");
            s.Step("4", "a query with the captured ID")
                .Rest(HttpMethod.Get, $"/guilds/{guild}/bans")
                .Query("after", first)
                .Expect(Expect.Status(200));
        });
        var console = new ScriptedConsole("y");
        var queries = new List<string>();
        var transport = new ScriptedTransport(request =>
        {
            queries.AddRange(request.Query.Select(q => q.Value));
            return request.Path switch
            {
                "/users/@me" => Replies.Json(200, $$"""{"id":"{{Ids.Bot}}","username":"probe-bot","bot":true}"""),
                "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":0,"owner":{{User}}}"""),
                "/users/@me/guilds" => Replies.Json(200, $$"""[{"id":"{{Ids.G1}}"}]"""),
                var p when p == $"/guilds/{Ids.G1}" => Replies.Json(200, """{"name":"Probe Guild"}"""),
                _ => Replies.Json(200, list),
            };
        });
        var services = TestServices.Create(
            console,
            [scenario],
            (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport)),
            directory.Path
        );

        var code = await ProbeApp.RunAsync(["run", "UR-960"], services, TestContext.Current.CancellationToken);

        Assert.True(code == ExitCodes.Completed, console.Text);
        Assert.Contains(Third, queries);
        var path = Assert.Single(Directory.GetFiles(directory.Path, "*.jsonl"));
        var journal = File.ReadAllText(path);
        AssertNothingOfTheThird(journal, "journal");
        AssertNothingOfTheThird(File.ReadAllText(Path.ChangeExtension(path, ".md")), "summary");
        AssertNothingOfTheThird(console.Text, "console");
        var entries = journal.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
        var verdicts = entries
            .Where(e => e["kind"]!.GetValue<string>() == "step.end")
            .ToDictionary(e => e["step"]!.GetValue<string>(), e => e["verdict"]!.GetValue<string>());
        Assert.Equal("match", verdicts["1"]);
        Assert.Equal("mismatch", verdicts["2"]);
        Assert.Equal("mismatch", verdicts["3"]);
        var reasons = entries
            .Where(e => e["kind"]!.GetValue<string>() == "expectation")
            .ToDictionary(e => e["step"]!.GetValue<string>(), e => e["reason"]?.GetValue<string>());
        Assert.Contains("\"dropped\":\"third-party\"", reasons["2"], StringComparison.Ordinal);
        Assert.Contains("third-party#", reasons["3"], StringComparison.Ordinal);
    }

    // A dispatch of a guild of the whitelist, matched on values of a third party: the verdict holds, no value is written.
    [Fact]
    public void Dispatches_AreMatchedOnTheFrame_AndObservedOnTheFilteredPayload()
    {
        var thirdParties = new MemoryJournal().Writer.ThirdParties;
        var frame = GatewayFrame.Parse(Body("""{"op":0,"t":"MESSAGE_CREATE","s":2,"d":MESSAGE}""").ToJsonString());
        var expectation = new DispatchWindowBuilder()
            .InOrder(Dispatch.Named("MESSAGE_CREATE").Where("content", Json.Is(Words)).Observing("author.username", "content"))
            .Build();

        var result = DispatchEvaluator.Evaluate(
            expectation,
            [new CapturedFrame(1, 0, frame, 1, Dropped: false)],
            [],
            _ => null,
            thirdParties.Filter
        );

        Assert.Equal(Verdict.Match, result.Verdict);
        Assert.All(result.Observations, o => AssertNothingOfTheThird(o.Value!.ToJsonString(), o.Name));
    }

    private static JsonNode Body(string body) =>
        JsonNode.Parse(
            body.Replace("MESSAGE_CREATE", "\u0001", StringComparison.Ordinal)
                .Replace("MESSAGE_REACTION_ADD", "\u0002", StringComparison.Ordinal)
                .Replace("MESSAGE", Message, StringComparison.Ordinal)
                .Replace("USER", User, StringComparison.Ordinal)
                .Replace("MEMBER", Member, StringComparison.Ordinal)
                .Replace("\u0001", "MESSAGE_CREATE", StringComparison.Ordinal)
                .Replace("\u0002", "MESSAGE_REACTION_ADD", StringComparison.Ordinal)
        )!;

    private static void AssertNothingOfTheThird(string text, string what)
    {
        foreach (var value in new[] { Third, Login, GlobalName, Nick, Avatar, Words })
        {
            Assert.False(text.Contains(value, StringComparison.Ordinal), $"{what}: '{value}' is written in {text}");
        }
    }

    private sealed class Inline(string id, Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => id;

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }
}
