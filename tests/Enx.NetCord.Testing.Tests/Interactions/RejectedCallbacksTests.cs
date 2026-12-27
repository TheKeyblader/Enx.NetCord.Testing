using System.Net;
using System.Text;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// <c>InteractionResult.RejectedCallbacks</c> read in the state alone (M2-17, ADR 0007, amendment 07B, § 5): every refusal once, in the order
/// the fake refused it, whichever source decided it (the structural validation, an interception, a rule of the state, the inline entry);
/// <c>Callback.Entry</c> tells which entry received the accepted response; the waiters of an interaction are woken by a refusal and by the
/// removal of its channel.
/// </summary>
public sealed class RejectedCallbacksTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static readonly InteractionExecutionOptions Http = new() { Transport = InteractionTransport.Http };

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, FakeTimeProvider Clock, ulong Channel, ulong Alice) Seed()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        return (discord, clock, general.Id, guild.Member("alice"));
    }

    [Fact]
    [Parity("rule:rejected-callbacks")]
    [Parity("harness:direct-http-transport")]
    [Parity("40060")]
    public async Task RejectedCallbacks_EverySource_AppearsOnceInTheOrderTheFakeRefused()
    {
        var (discord, clock, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var empty = InteractionCallback.Message(new InteractionMessageProperties());

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    // 1. REST, structural validation (empty message: 50006), written by the pipeline before the handler.
                    clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id, i.Token, empty, cancellationToken: Ct)
                    );

                    // 2. REST, an interception, written by the pipeline before the handler.
                    clock.Advance(TimeSpan.FromMilliseconds(250));
                    using (discord.Rest.Intercept(CallbackRoute, RestEffect.Error(HttpStatusCode.Forbidden, 50001)))
                    {
                        await Assert.ThrowsAsync<RestException>(() =>
                            rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.DeferredMessage(), cancellationToken: Ct)
                        );
                    }

                    // 3. Inline, structural validation, written by the inline entry; the HTTP bot is never told.
                    clock.Advance(TimeSpan.FromMilliseconds(250));
                    Assert.Null(await i.SendResponseAsync(empty, cancellationToken: Ct));

                    // 4. Accepted through REST, then 5. refused by a rule of the state (40060), written by the mutation.
                    await rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("ok"), cancellationToken: Ct);
                    clock.Advance(TimeSpan.FromMilliseconds(250));
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("again"), cancellationToken: Ct)
                    );
                },
                Http,
                Ct
            );

        Assert.Equal(
            new (InteractionCallbackType?, HttpStatusCode, int, InteractionCallbackEntry, TimeSpan)[]
            {
                (
                    InteractionCallbackType.Message,
                    HttpStatusCode.BadRequest,
                    50006,
                    InteractionCallbackEntry.Rest,
                    TimeSpan.FromMilliseconds(250)
                ),
                (
                    InteractionCallbackType.DeferredMessage,
                    HttpStatusCode.Forbidden,
                    50001,
                    InteractionCallbackEntry.Rest,
                    TimeSpan.FromMilliseconds(500)
                ),
                (
                    InteractionCallbackType.Message,
                    HttpStatusCode.BadRequest,
                    50006,
                    InteractionCallbackEntry.Inline,
                    TimeSpan.FromMilliseconds(750)
                ),
                (
                    InteractionCallbackType.Message,
                    HttpStatusCode.BadRequest,
                    40060,
                    InteractionCallbackEntry.Rest,
                    TimeSpan.FromMilliseconds(1000)
                ),
            },
            result.RejectedCallbacks.Select(r => (r.Type, r.StatusCode, r.ErrorCode, r.Entry, r.Elapsed))
        );

        // An HTTP bot that answered through REST; the inline attempt is not a REST request.
        Assert.Equal(InteractionCallbackEntry.Rest, result.Callback!.Entry);
        Assert.Equal("ok", result.Response!.Content);
        discord.Recorded.ShouldHaveRequested(CallbackRoute);
        Assert.Equal(4, discord.Recorded.Requests.Count);
    }

    [Fact]
    [Parity("rule:rejected-callbacks")]
    [Parity("harness:direct-gateway-transport")]
    public async Task RejectedCallbacks_RefusedRequestsOfTheJournal_EachHaveTheirRefusal()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id,
                            i.Token,
                            InteractionCallback.Message(new InteractionMessageProperties()),
                            cancellationToken: Ct
                        )
                    );
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id,
                            i.Token + "x",
                            InteractionCallback.Message("foreign"),
                            cancellationToken: Ct
                        )
                    );
                    await i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct);
                    await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("again"), cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        // The journal is read first, then the state: every refused request it shows already has its refusal, with the same status and code.
        var refusedRequests = discord.Recorded.Requests.Where(r => (int)r.StatusCode! >= 400).ToList();
        var snapshot = discord.Interactions.TakeResult(result.InteractionId, rest);
        Assert.Equal(3, refusedRequests.Count);
        Assert.Equal(
            refusedRequests.Select(r => (r.StatusCode!.Value, r.ResponseBody!.Value.GetProperty("code").GetInt32())),
            snapshot.RejectedCallbacks.Select(r => (r.StatusCode, r.ErrorCode))
        );
        Assert.All(snapshot.RejectedCallbacks, r => Assert.Equal(InteractionCallbackEntry.Rest, r.Entry));
    }

    [Fact]
    [Parity("rule:rejected-callbacks")]
    [Parity("harness:direct-http-transport")]
    [Parity("50035")]
    public async Task RejectedCallbacks_InlineMultipartRefusedByValidation_KeepsTheTypeOfThePayload()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var file = new MemoryStream(Encoding.UTF8.GetBytes("a"));

        // A file makes NetCord send multipart; the embed title over 256 characters is refused by the structural validation (50035).
        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Embeds = [new EmbedProperties { Title = new string('x', 257) }],
                                Attachments = [new AttachmentProperties("a.txt", file)],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                Http,
                Ct
            );

        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            ((InteractionCallbackType?)InteractionCallbackType.Message, HttpStatusCode.BadRequest, 50035, InteractionCallbackEntry.Inline),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
        Assert.Null(result.Callback);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("rule:rejected-callbacks")]
    public async Task RespondInline_UnknownInteraction_KeepsNothing()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);

        discord.Interactions.RespondInline(
            result.InteractionId + 1000,
            "application/json",
            Encoding.UTF8.GetBytes("""{"type":4,"data":{}}""")
        );
        discord.Interactions.RespondInline(
            result.InteractionId + 1000,
            "application/json",
            Encoding.UTF8.GetBytes("""{"type":4,"data":{"content":"x"}}""")
        );

        Assert.Null(discord.State.FindInteraction(result.InteractionId + 1000));
        Assert.Empty(discord.State.GetInteractionOutcome(result.InteractionId)!.RefusedAttempts);
    }

    [Theory]
    [Parity("rule:rejected-callbacks")]
    [Parity("harness:direct-http-transport")]
    [Parity("harness:direct-gateway-transport")]
    [InlineData(InteractionTransport.Gateway, false, InteractionCallbackEntry.Rest)]
    [InlineData(InteractionTransport.Http, false, InteractionCallbackEntry.Inline)]
    [InlineData(InteractionTransport.Http, true, InteractionCallbackEntry.Rest)]
    public async Task Callback_Entry_TellsWhereTheResponseArrivedNotHowTheInteractionWasDelivered(
        InteractionTransport transport,
        bool throughRest,
        InteractionCallbackEntry expected
    )
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                    throughRest
                        ? rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("hi"), cancellationToken: Ct)
                        : i.SendResponseAsync(InteractionCallback.Message("hi"), cancellationToken: Ct),
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        Assert.Equal(expected, result.Callback!.Entry);
        Assert.Empty(result.RejectedCallbacks);
    }

    public static TheoryData<string> RefusalSources => ["rest-validation", "rest-state-rule", "inline-validation"];

    [Theory]
    [Parity("rule:rejected-callbacks")]
    [MemberData(nameof(RefusalSources))]
    public async Task WaitForAsync_RefusalKept_WakesTheWaiter(string source)
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        Interaction kept = null!;
        var created = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return source == "rest-state-rule"
                        ? i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct)
                        : Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var waiting = discord.Interactions.WaitForAsync(created.InteractionId, r => r.RejectedCallbacks.Count == 1, Ct);
        Assert.False(waiting.IsCompleted);

        switch (source)
        {
            case "inline-validation":
                discord.Interactions.RespondInline(kept.Id, "application/json", Encoding.UTF8.GetBytes("""{"type":4,"data":{}}"""));
                break;

            case "rest-validation":
                await Assert.ThrowsAsync<RestException>(() =>
                    rest.SendInteractionResponseAsync(
                        kept.Id,
                        kept.Token,
                        InteractionCallback.Message(new InteractionMessageProperties()),
                        cancellationToken: Ct
                    )
                );
                break;

            default:
                await Assert.ThrowsAsync<RestException>(() =>
                    rest.SendInteractionResponseAsync(kept.Id, kept.Token, InteractionCallback.Message("again"), cancellationToken: Ct)
                );
                break;
        }

        var woken = await waiting.WaitAsync(Guard, Ct);
        Assert.Single(woken.RejectedCallbacks);
    }

    [Fact]
    [Parity("rule:rejected-callbacks")]
    [Parity("rule:ephemeral")]
    public async Task WaitForAsync_ChannelDeleted_WakesTheWaiterWithoutTheResponse()
    {
        var (discord, _, _, _) = Seed();
        await using var _ = discord;
        var guild = discord.Seed.Guild("Tickets");
        var ticket = guild.TextChannel("ticket-42");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var closing = await discord
            .Interactions.SlashCommand("close", bob, ticket.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "Closing...", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        var waiting = discord.Interactions.WaitForAsync(closing.InteractionId, r => r.Response is null, Ct);
        Assert.False(waiting.IsCompleted);

        await rest.DeleteChannelAsync(ticket.Id, cancellationToken: Ct);

        var woken = await waiting.WaitAsync(Guard, Ct);
        Assert.Null(woken.Response);
        Assert.True(woken.Callback!.IsEphemeral);
        Assert.Empty(woken.RejectedCallbacks);
    }

    [Fact]
    [Parity("rule:rejected-callbacks")]
    public async Task WaitForAsync_ConditionAlreadyMet_ReturnsTheFirstSnapshot()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct), cancellationToken: Ct);

        var waited = await discord.Interactions.WaitForAsync(result.InteractionId, r => r.Callback is not null, Ct).WaitAsync(Guard, Ct);

        Assert.Equal("ok", waited.Response!.Content);
    }

    [Fact]
    public async Task WaitForAsync_Cancelled_AbandonsTheWait()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var waiting = discord.Interactions.WaitForAsync(result.InteractionId, r => r.Callback is not null, cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Guard, Ct));
    }
}
