using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// When <see cref="FakeDiscordInteractions.WaitForAsync"/> is woken (M2-18; ADR 0007, amendment 07C): the signal is completed under the lock of
/// the change, with continuations that run asynchronously, so the condition of a waiter never runs inside the bot's call that made the change;
/// an accepted initial response wakes a waiter as a refused one does, through the REST route and through the inline entry.
/// </summary>
/// <remarks>
/// Two relays stand between a change and the waiter: the signal of the state (or of the journal) and the relay of the wait
/// (<c>WaitForSignalAsync</c>), each created with <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>. Either option alone resumes
/// the waiter on the pool, so these tests fail only when both are lost; <c>Architecture/AsynchronousContinuationsTests</c> checks each creation.
/// Without both, the condition runs inside the bot's call, and a waiter that reads the state before the change is written (the signal is raised
/// first) arms the next signal and misses the change: an accepted modal over HTTP, which publishes no message, is then never seen.
/// </remarks>
public sealed class WaitForAsyncWakeTests
{
    // A guard for the waits only: they complete as soon as the change is committed, never on a timer.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> BotCalls => new() { "rest-accepted", "rest-refused", "inline-accepted" };

    public static TheoryData<InteractionTransport, string> AcceptedResponses =>
        new()
        {
            { InteractionTransport.Gateway, "message" },
            { InteractionTransport.Gateway, "deferred" },
            { InteractionTransport.Gateway, "modal" },
            { InteractionTransport.Http, "message" },
            { InteractionTransport.Http, "deferred" },
            { InteractionTransport.Http, "modal" },
        };

    private static (FakeDiscord Discord, ulong Channel, ulong Alice) Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        return (discord, general.Id, guild.Member("alice"));
    }

    [Theory]
    [Parity("harness:interaction-result")]
    [MemberData(nameof(BotCalls))]
    public async Task WaitForAsync_ConditionBlockingUntilTheBotsCallReturns_IsEvaluatedOnceTheCallReturned(string call)
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var options = new InteractionExecutionOptions
        {
            Transport = call == "inline-accepted" ? InteractionTransport.Http : InteractionTransport.Gateway,
        };
        Interaction kept = null!;
        var created = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return call == "rest-refused"
                        ? i.SendResponseAsync(InteractionCallback.Message("first"), cancellationToken: Ct)
                        : Task.CompletedTask;
                },
                options,
                Ct
            );

        using var callReturned = new ManualResetEventSlim();
        var evaluatedAfterTheCall = false;
        var waiting = discord.Interactions.WaitForAsync(
            created.InteractionId,
            r =>
            {
                if (r.Callback is null || (call == "rest-refused" && r.RejectedCallbacks.Count == 0))
                {
                    return false;
                }

                // Blocks until the bot's call returned. A waiter resumed synchronously by the change would run here inside that call, under the
                // lock of the state: the call could not return, the guard would elapse and the wait would complete with false.
                evaluatedAfterTheCall = callReturned.Wait(Guard, CancellationToken.None);
                return true;
            },
            Ct
        );
        Assert.False(waiting.IsCompleted);

        if (call == "rest-refused")
        {
            await Assert.ThrowsAsync<RestException>(() =>
                kept.SendResponseAsync(InteractionCallback.Message("second"), cancellationToken: Ct)
            );
        }
        else
        {
            await kept.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        }

        callReturned.Set();

        var woken = await waiting.WaitAsync(Guard, Ct);
        Assert.True(evaluatedAfterTheCall);
        Assert.Equal(call == "rest-refused" ? "first" : "pong", woken.Response!.Content);
        Assert.Equal(call == "rest-refused" ? 1 : 0, woken.RejectedCallbacks.Count);
    }

    [Theory]
    [Parity("harness:interaction-result")]
    [Parity("harness:direct-http-transport")]
    [MemberData(nameof(AcceptedResponses))]
    public async Task WaitForAsync_InitialResponseAcceptedLater_WakesTheWaiter(InteractionTransport transport, string kind)
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        Interaction kept = null!;
        var silent = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return Task.CompletedTask;
                },
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        var waiting = discord.Interactions.WaitForAsync(silent.InteractionId, r => r.Callback is not null, Ct);
        Assert.False(waiting.IsCompleted);

        InteractionCallbackProperties callback = kind switch
        {
            "message" => InteractionCallback.Message("pong"),
            "deferred" => InteractionCallback.DeferredMessage(),
            _ => InteractionCallback.Modal(
                new ModalProperties("form", "Form", [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))])
            ),
        };
        await kept.SendResponseAsync(callback, cancellationToken: Ct);

        var woken = await waiting.WaitAsync(Guard, Ct);
        Assert.Empty(woken.RejectedCallbacks);
        Assert.Equal(
            transport == InteractionTransport.Http ? InteractionCallbackEntry.Inline : InteractionCallbackEntry.Rest,
            woken.Callback!.Entry
        );
        switch (kind)
        {
            case "message":
                Assert.Equal(InteractionCallbackType.Message, woken.Callback.Type);
                Assert.Equal("pong", woken.Response!.Content);
                break;

            case "deferred":
                Assert.True(woken.Callback.IsDeferred);
                Assert.True(woken.Response!.Flags.HasFlag(MessageFlags.Loading));
                break;

            default:
                Assert.Equal(InteractionCallbackType.Modal, woken.Callback.Type);
                Assert.Equal("form", woken.Modal!.CustomId);
                Assert.Null(woken.Response);
                break;
        }
    }
}
