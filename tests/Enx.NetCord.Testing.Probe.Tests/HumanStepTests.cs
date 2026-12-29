using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class HumanStepTests
{
    private static string Message(int sequence, string author) =>
        Wire.Dispatch(
            "MESSAGE_CREATE",
            sequence,
            new JsonObject
            {
                ["guild_id"] = Ids.G1,
                ["channel_id"] = Ids.CH1,
                ["author"] = new JsonObject { ["id"] = author, ["username"] = "someone" },
            }.ToJsonString()
        );

    private static ProbePlan Plan(HumanActor actor = HumanActor.Operator) =>
        GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a message")
                .Human($"Write a message in {s.Channel("CH1")}", HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE")).By(actor))
                .Capture("channel_id", out var channel);
            s.Step("2", "read the channel").Rest(HttpMethod.Get, $"/channels/{channel}").Expect(Expect.Status(200));
        });

    /// <summary>A fixture whose scripted user plays <paramref name="gesture"/> when the instruction is shown.</summary>
    private static (GatewayFixture Fixture, List<string> Said) Fixture(params string[] gesture)
    {
        var fixture = new GatewayFixture();
        ScriptedWebSocketConnection? server = null;
        var client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        fixture.Transports.Client = client;
        var said = new List<string>();
        fixture.Say = text =>
        {
            said.Add(text);
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                foreach (var frame in gesture)
                {
                    server!.Push(frame);
                }
            }
        };
        return (fixture, said);
    }

    private static List<JsonObject> Human(GatewayFixture fixture) => [.. fixture.Journal.Of("human")];

    private static string Outcome(JsonObject entry) => entry["outcome"]!.GetValue<string>();

    [Fact]
    public async Task Human_GestureOfTheOperator_EndsTheStepAndItsCapturesReadTheDispatch()
    {
        var (fixture, said) = Fixture(Message(10, Ids.Operator));
        var transport = new ScriptedTransport(_ => Replies.Json(200, "{}"));

        await fixture.RunAsync(Plan(), transport: transport);

        Assert.Equal("observed", fixture.Verdicts()["1"]);
        Assert.Equal("match", fixture.Verdicts()["2"]);
        Assert.Equal($"/channels/{Ids.CH1}", transport.Requests.Single().Path);
        Assert.Equal("done", Outcome(Assert.Single(Human(fixture))));
        Assert.Contains("ACTION (Operator account): Write a message in $CH1", said);
    }

    [Fact]
    public async Task Human_GestureOfAnotherAccount_IsIgnoredAndJournaled()
    {
        var (fixture, _) = Fixture(Message(10, Ids.Second), Message(11, Ids.Operator));

        await fixture.RunAsync(Plan());

        var entries = Human(fixture);
        Assert.Equal(["ignored", "done"], entries.Select(Outcome));
        Assert.NotEqual(entries[0]["evidence"]![0]!.GetValue<long>(), entries[1]["evidence"]![0]!.GetValue<long>());
    }

    [Fact]
    public async Task Human_AskedOfTheSecondAccount_DoesNotCountTheOperator()
    {
        var (fixture, _) = Fixture(Message(10, Ids.Operator), Message(11, Ids.Second));

        await fixture.RunAsync(Plan(HumanActor.Second));

        Assert.Equal(["ignored", "done"], Human(fixture).Select(Outcome));
        Assert.Contains("Users:Second", Plan(HumanActor.Second).Requires);
    }

    // A ban names the banned account and not who banned it: AboutAccount counts that account alone.
    [Fact]
    public async Task Human_AFactAboutAnAccount_CountsThatAccountOnly()
    {
        static string Removed(int sequence, string user) =>
            Wire.Dispatch(
                "GUILD_MEMBER_REMOVE",
                sequence,
                new JsonObject
                {
                    ["guild_id"] = Ids.G1,
                    ["user"] = new JsonObject { ["id"] = user },
                }.ToJsonString()
            );
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers);
            var banned = s.User("Second");
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a ban").Human($"Ban it", HumanCompletion.Event(Dispatch.Named("GUILD_MEMBER_REMOVE")).AboutAccount(banned));
        });
        var (fixture, _) = Fixture(Removed(10, Ids.Operator), Removed(11, Ids.Second));

        await fixture.RunAsync(plan);

        Assert.Equal(["ignored", "done"], Human(fixture).Select(Outcome));
    }

    private static ProbePlan ChannelPlan() =>
        GatewayFixture.Plan(s =>
        {
            var channel = s.Channel("CH1");
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a message").Human($"Write in {channel}", HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE")).In(channel));
        });

    [Fact]
    public async Task Human_GestureInAnotherChannel_IsIgnoredToldAndStillWaitedFor()
    {
        var elsewhere = Message(10, Ids.Operator).Replace(Ids.CH1, Ids.CH2, StringComparison.Ordinal);
        var (fixture, said) = Fixture(elsewhere, Message(11, Ids.Operator));

        await fixture.RunAsync(ChannelPlan());

        Assert.Equal(["ignored", "done"], Human(fixture).Select(Outcome));
        Assert.Contains("  that was in another channel: do it in $CH1", said);
    }

    // The reminder names what the user can find: the name of a created channel, and no label nor ID for a captured one.
    [Theory]
    [InlineData(true, "  that was in another channel: do it in #probe-room-")]
    [InlineData(false, "  that was in another channel: do it where the instruction says")]
    public async Task Human_GestureInAnotherChannel_TheReminderShowsNoRawReference(bool setup, string reminder)
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var guild = s.Guild("G1");
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            var room = setup ? s.TempTextChannel(guild, "room") : null;
            s.Step("0.connect", "connect").Connect(bot);
            if (room is null)
            {
                s.Step("0.a", "a channel")
                    .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
                    .Json($$"""{"name": "probe-room-<run>"}""")
                    .Capture("id", out var made)
                    .Cleanup(HttpMethod.Delete, $"/channels/{made}")
                    .Expect(Expect.Status(201));
                room = made;
            }

            s.Step("1", "a message").Human($"Write in probe-room-…", HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE")).In(room));
        });
        var elsewhere = Message(10, Ids.Operator).Replace(Ids.CH1, Ids.CH2, StringComparison.Ordinal);
        var (fixture, said) = Fixture(elsewhere, Message(11, Ids.Operator).Replace(Ids.CH1, Ids.TempChannel, StringComparison.Ordinal));
        var transport = new ScriptedTransport(request =>
            request.Method == HttpMethod.Post ? Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""") : Replies.Json(200, "{}")
        );

        await fixture.RunAsync(plan, transport: transport);

        var told = Assert.Single(said, line => line.Contains("another channel", StringComparison.Ordinal));
        Assert.StartsWith(reminder, told, StringComparison.Ordinal);
        Assert.DoesNotContain("{", told, StringComparison.Ordinal);
        Assert.DoesNotContain(Ids.CH2, told, StringComparison.Ordinal);
        Assert.Equal(["ignored", "done"], Human(fixture).Select(Outcome));
    }

    // A value the step needs and the instruction does not name holds the gesture back all the same.
    [Theory]
    [InlineData(200, true)]
    [InlineData(403, false)]
    public async Task Human_NeedsAValue_IsAskedOnlyWithIt(int status, bool asked)
    {
        var plan = GatewayFixture.Plan(s =>
        {
            s.Step("1", "read")
                .Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}")
                .CaptureIfMatched("id", out var read)
                .Expect(Expect.Status(200));
            s.Step("2", "look").Human($"Look", HumanCompletion.Enter()).Needs(read);
        });
        var (fixture, said) = Fixture();
        fixture.Typed = _ => Task.FromResult<string?>(string.Empty);
        var transport = new ScriptedTransport(_ => Replies.Json(status, $$"""{"id":"{{Ids.CH1}}"}"""));

        await fixture.RunAsync(plan, transport: transport);

        Assert.Equal(asked, said.Any(line => line.StartsWith("ACTION", StringComparison.Ordinal)));
        Assert.Equal(asked ? "observed" : "inconclusive", fixture.Verdicts()["2"]);
        Assert.Contains("asked only with a value for {read}", PlanRenderer.Render(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void Human_InAChannel_ShowsItInThePlanAndRequiresIt()
    {
        var plan = ChannelPlan();

        Assert.Contains("ends on MESSAGE_CREATE in $CH1 by Operator on bot", PlanRenderer.Render(plan), StringComparison.Ordinal);
        Assert.Contains("Channels:CH1", plan.Requires);
    }

    [Fact]
    public async Task Human_Skipped_IsInconclusiveAndTheStepsThatNeedItAreNotSent()
    {
        var (fixture, _) = Fixture();
        fixture.Typed = _ => Task.FromResult<string?>(" Skip ");
        var transport = new ScriptedTransport(_ => Replies.Json(200, "{}"));

        await fixture.RunAsync(Plan(), transport: transport);

        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
        Assert.Equal("inconclusive", fixture.Verdicts()["2"]);
        Assert.Empty(transport.Requests);
        Assert.Equal("skipped", Outcome(Assert.Single(Human(fixture))));
    }

    [Fact]
    public async Task Human_NothingComes_TimesOutAfterFiveMinutesOfTheRunClock()
    {
        var (fixture, _) = Fixture();

        await fixture.RunAsync(Plan());

        var entry = Assert.Single(Human(fixture));
        Assert.Equal("timeout", Outcome(entry));
        Assert.True(entry["waited_ms"]!.GetValue<long>() >= 300_000);
        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
    }

    [Fact]
    public async Task Human_AnotherLineIsTyped_IsAskedAgainAndKeepsWaiting()
    {
        var (fixture, said) = Fixture();
        var lines = Channel.CreateUnbounded<string?>();
        lines.Writer.TryWrite("what?");
        lines.Writer.TryWrite("skip");
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);

        await fixture.RunAsync(Plan());

        Assert.Contains(said, line => line.Contains("still waiting", StringComparison.Ordinal));
        Assert.Equal("skipped", Outcome(Assert.Single(Human(fixture))));
    }

    [Fact]
    public async Task Human_EndedByEnter_NeedsNoDispatch()
    {
        var (fixture, _) = Fixture();
        fixture.Typed = _ => Task.FromResult<string?>(string.Empty);
        var plan = GatewayFixture.Plan(s => s.Step("1", "look").Human($"Look at {s.Channel("CH1")}", HumanCompletion.Enter()));

        await fixture.RunAsync(plan);

        Assert.Equal("observed", fixture.Verdicts()["1"]);
        Assert.Equal("done", Outcome(Assert.Single(Human(fixture))));
        Assert.DoesNotContain("Users:Operator", plan.Requires);
    }

    // MP-01N: an instruction that names what has no value is not asked, and nothing waits for it.
    [Fact]
    public async Task Human_ReferenceWithoutAValue_IsNotAskedAndIsInconclusive()
    {
        var (fixture, said) = Fixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var channel = s.OptionalChannel("Media");
            s.Step("1", "look").Human($"Look at {channel}", HumanCompletion.Enter());
        });

        await fixture.RunAsync(plan);

        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
        Assert.DoesNotContain(said, line => line.StartsWith("ACTION", StringComparison.Ordinal));
        Assert.Empty(Human(fixture));
    }

    [Fact]
    public async Task Human_Interrupted_StopsTheRunAndTheCleanupStillRuns()
    {
        var (fixture, _) = Fixture();
        using var interrupt = new CancellationTokenSource();
        fixture.Say = text =>
        {
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                interrupt.Cancel();
            }
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var room = s.TempTextChannel(s.Guild("G1"), "room");
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a message").Human($"Write in {room}", HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE")));
        });
        var transport = new ScriptedTransport(request =>
            request.Method == HttpMethod.Post ? Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""") : Replies.Json(200, "{}")
        );

        var run = fixture.Runner(transport: transport).RunAsync(plan, GatewayFixture.Settings(), interrupt.Token);
        var outcome = await fixture.Time.CompleteRealAsync(run, fixture.Transports.World);

        Assert.False(outcome.Completed);
        Assert.Equal("interrupted", Outcome(Assert.Single(Human(fixture))));
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
    }

    [Fact]
    public void Human_InstructionOfATemporaryChannel_ShowsItsLabelInThePlan()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var room = s.TempTextChannel(s.Guild("G1"), "room");
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a message").Human($"Write in {room}", HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE")));
        });

        var text = PlanRenderer.Render(plan);

        Assert.Contains("1    HUMAN \"Write in {channel}\"", text, StringComparison.Ordinal);
        Assert.Contains("ends on MESSAGE_CREATE by Operator on bot, 300 s at the most", text, StringComparison.Ordinal);
        Assert.Contains("1 human gesture(s)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Human_NoHandleConnected_IsAPlanError()
    {
        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s => s.Step("1", "x").Human($"Do it", HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE"))))
        );

        Assert.Contains("0 are connected", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Human_TwoHandlesConnectedAndNoneNamed_IsAPlanError()
    {
        static void Describe(ScenarioBuilder s, bool named)
        {
            var first = s.Gateway("first", GatewayIntents.Guilds);
            var second = s.Gateway("second", GatewayIntents.Guilds);
            s.Step("1.connect", "connect").Connect(first);
            s.Step("2.connect", "connect").Connect(second);
            var completion = HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE"));
            s.Step("3", "x").Human($"Do it", named ? completion.On(second) : completion);
        }

        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => Describe(s, named: false)));
        Assert.Equal("second", GatewayFixture.Plan(s => Describe(s, named: true)).Steps[^1].Human!.Completion.Handle!.Label);
    }

    [Fact]
    public async Task Human_LineTypedBeforeAnInstruction_DoesNotAnswerIt()
    {
        var (fixture, _) = Fixture();
        var lines = Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        fixture.DiscardTyped = () =>
        {
            while (lines.Reader.TryRead(out _)) { }
        };
        fixture.Say = text =>
        {
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                lines.Writer.TryWrite("skip");
            }
            else if (text.StartsWith("  -> ", StringComparison.Ordinal))
            {
                lines.Writer.TryWrite(string.Empty); // Enter, between two gestures
            }
        };
        lines.Writer.TryWrite(string.Empty); // Enter, before the first gesture
        var plan = GatewayFixture.Plan(s =>
        {
            s.Step("1", "look").Human($"Look", HumanCompletion.Enter());
            s.Step("2", "look again").Human($"Look again", HumanCompletion.Enter());
        });

        await fixture.RunAsync(plan);

        Assert.Equal(["skipped", "skipped"], Human(fixture).Select(Outcome));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriterConsole_Discard_DropsTheCompleteLinesAndKeepsWhatIsTypedAfter(bool aReadIsInFlight)
    {
        using var input = new BlockingCollection<string>();
        // The two lines typed before the discard are waited for, whatever the time their read takes; the read after them waits for
        // more. No real delay decides (MP-TEST-13): a late reading thread used to leave "second" to the next gesture.
        var typed = 2;
        var console = new GuardedConsole(
            new WriterConsole(
                TextWriter.Null,
                () => input.TryTake(out var line, Timeout.Infinite) ? line : null,
                read => typed-- > 0 && read.Wait(TestWait.Guard)
            ),
            () => null
        );
        if (aReadIsInFlight)
        {
            // Left by a gesture that ended on its dispatch.
            using var cancel = new CancellationTokenSource();
            var waiting = console.WaitLineAsync(cancel.Token);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }

        input.Add("first", TestContext.Current.CancellationToken);
        input.Add("second", TestContext.Current.CancellationToken);
        console.DiscardTypedLines();
        input.Add("after", TestContext.Current.CancellationToken);

        Assert.Equal("after", await console.WaitLineAsync(TestContext.Current.CancellationToken));
        input.CompleteAdding();
    }

    [Fact]
    public void WriterConsole_Discard_DecidesOnlyOnReadsWhoseThreadRuns()
    {
        // Many lines: without the wait for the thread, each read has its own chance to be judged before it runs.
        const int Lines = 100;
        var left = Lines;
        using var nothingMore = new ManualResetEventSlim();
        var statuses = new List<TaskStatus>();
        var console = new WriterConsole(
            TextWriter.Null,
            () =>
            {
                if (Interlocked.Decrement(ref left) >= 0)
                {
                    return "typed";
                }

                nothingMore.Wait(TestWait.Guard);
                return null;
            },
            read =>
            {
                statuses.Add(read.Status);
                return statuses.Count <= Lines && read.Wait(TestWait.Guard);
            }
        );

        console.DiscardTypedLines();
        nothingMore.Set();

        Assert.Null(console.ReadLine("confirm? "));
        Assert.Equal(Lines + 1, statuses.Count);
        Assert.DoesNotContain(statuses, status => status is TaskStatus.WaitingForActivation or TaskStatus.WaitingToRun);
    }

    [Fact]
    public void WriterConsole_DiscardAtTheEndOfTheInput_ReturnsAndTheEndStays()
    {
        var console = new WriterConsole(TextWriter.Null, () => null);

        console.DiscardTypedLines();

        Assert.Null(console.ReadLine("confirm? "));
    }

    [Fact]
    public async Task WriterConsole_WaitCancelled_TheNextReadGetsTheLineTypedAfter()
    {
        using var typed = new SemaphoreSlim(0);
        var reads = 0;
        var console = new WriterConsole(TextWriter.Null, () =>
        {
            reads++;
            typed.Wait(TimeSpan.FromSeconds(10));
            return "y";
        });
        using var cancel = new CancellationTokenSource();
        var waiting = console.WaitLineAsync(cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        typed.Release();
        var line = console.ReadLine("confirm? ");

        Assert.Equal("y", line);
        Assert.Equal(1, reads);
    }
}
