using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>discord.Messages.WaitForAsync</c> (M5-ERGO-01A, amendment 12E of ADR 0012).</summary>
public sealed class ChannelMessagesWaitTests
{
    // A guard for the waits only: they complete as soon as the change is committed, never on a timer.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_ConditionAlreadyTrue_Completes()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var messages = await discord.Messages.WaitForAsync(general.Id, c => c.All.Count == 0, Ct).WaitAsync(Guard, Ct);

        Assert.Equal(general.Id, messages.ChannelId);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("edit")]
    [InlineData("delete")]
    [InlineData("reaction")]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_ChangeOfTheChannel_WakesTheWait(string change)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var first = (await rest.SendMessageAsync(general.Id, "first", cancellationToken: Ct)).Id;
        var waiting = discord.Messages.WaitForAsync(
            general.Id,
            c =>
                change switch
                {
                    "create" => c.Sent.Count == 2,
                    "edit" => c.Sent is [{ Content: "edited" }],
                    "delete" => c.All.Count == 0,
                    _ => c.All is [{ Reactions.Count: 1 }],
                },
            Ct
        );
        Assert.False(waiting.IsCompleted);

        await (
            change switch
            {
                "create" => rest.SendMessageAsync(general.Id, "second", cancellationToken: Ct),
                "edit" => rest.ModifyMessageAsync(general.Id, first, o => o.Content = "edited", cancellationToken: Ct),
                "delete" => rest.DeleteMessageAsync(general.Id, first, cancellationToken: Ct),
                _ => rest.AddMessageReactionAsync(general.Id, first, new ReactionEmojiProperties("👍"), cancellationToken: Ct),
            }
        );

        await waiting.WaitAsync(Guard, Ct);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_HandlerThatSuspends_SeesItsReplyAfterTheBarrierMissedIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        client.MessageCreate += async message =>
        {
            if (message.Author.Id == alice)
            {
                await resume.Task;
                await message.ReplyAsync("done", cancellationToken: Ct);
            }
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var command = general.Message("!work", alice);
        await discord.Gateway.FlushAsync(Ct);
        discord.Messages.In(general.Id).ShouldNotHaveSent();
        var waiting = discord.Messages.WaitForAsync(general.Id, c => c.Sent.Count == 1, Ct);
        resume.SetResult();

        var reply = (await waiting.WaitAsync(Guard, Ct)).ShouldHaveSentOnce();
        Assert.Equal(("done", command), (reply.Content, reply.ReferencedMessage!.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_Canceled_ReportsTheStateAtTheCancellation(bool alreadyCanceled)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test", botPermissions: default);
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        general.Message("hello", guild.Member("alice"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task Refused() => Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(general.Id, "refused", cancellationToken: Ct));
        if (alreadyCanceled)
        {
            await Refused();
            await cancellation.CancelAsync();
        }

        var waiting = discord.Messages.WaitForAsync(general.Id, c => c.Sent.Count == 1, cancellation.Token);
        if (!alreadyCanceled)
        {
            // A refusal changes nothing in the state: it wakes no wait, and only the snapshot taken at the cancellation shows it.
            await Refused();
            Assert.False(waiting.IsCompleted);
            await cancellation.CancelAsync();
        }

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Guard, Ct));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.StartsWith($"The wait on channel {general.Id} was canceled before its condition held.\n\n", error.Message);
        Assert.Contains("Messages of the bot: none", error.Message);
        Assert.Contains("hello", error.Message);
        Assert.Contains($"POST /channels/{general.Id}/messages -> 403 (50013)", error.Message);
    }

    // The channel is deleted, then the test cancels, while the condition runs: the state at the cancellation can no longer be read.
    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_CanceledOnceTheChannelIsDeleted_ReportsTheLastSnapshotOfTheWait()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var general = discord.Seed.Guild("Test").TextChannel("general").Id;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var evaluating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var waiting = discord.Messages.WaitForAsync(
            general,
            c =>
            {
                // The first evaluation, on the calling thread, must not block: the channel is still empty.
                if (c.All.Count > 0)
                {
                    evaluating.TrySetResult();
                    resume.Wait(Guard, CancellationToken.None);
                }

                return false;
            },
            cancellation.Token
        );

        await rest.SendMessageAsync(general, "last seen", cancellationToken: Ct);
        await evaluating.Task.WaitAsync(Guard, Ct);
        await rest.DeleteChannelAsync(general, cancellationToken: Ct);
        await cancellation.CancelAsync();
        resume.Set();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Guard, Ct));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Contains("last seen", error.Message);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_FakeDisposedWhileWaiting_Fails()
    {
        var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general").Id;
        var waiting = discord.Messages.WaitForAsync(general, _ => false, Ct);

        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting.WaitAsync(Guard, Ct));
        Assert.Throws<ObjectDisposedException>(() =>
        {
            _ = discord.Messages.WaitForAsync(general, _ => true, Ct);
        });
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_ChannelDeletedWhileWaiting_Fails()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var general = discord.Seed.Guild("Test").TextChannel("general").Id;
        var waiting = discord.Messages.WaitForAsync(general, _ => false, Ct);

        await rest.DeleteChannelAsync(general, cancellationToken: Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => waiting.WaitAsync(Guard, Ct));
        Assert.Equal($"No channel of this fake has the ID {general}. It was deleted while the wait was pending.", error.Message);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_WrongArguments_FailTheCall()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentNullException>(() =>
        {
            _ = discord.Messages.WaitForAsync(42, null!, Ct);
        });
        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = discord.Messages.WaitForAsync(42, _ => true, Ct);
        });
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_ConditionThatThrows_FailsWithItsException()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general").Id;
        var thrown = new FormatException("mine");

        var error = await Assert.ThrowsAsync<FormatException>(() => discord.Messages.WaitForAsync(general, _ => throw thrown, Ct));

        Assert.Same(thrown, error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_Deadline_IsSeenByTheNextSnapshotOnly(bool advancedBeforeTheWait)
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Poll = new MessagePollProperties(
                    new MessagePollMediaProperties { Text = "Q" },
                    [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" })]
                ),
            },
            cancellationToken: Ct
        );
        if (advancedBeforeTheWait)
        {
            clock.Advance(TimeSpan.FromDays(30));
        }

        var waiting = discord.Messages.WaitForAsync(general.Id, c => c.All.Count == 2, Ct);
        if (!advancedBeforeTheWait)
        {
            clock.Advance(TimeSpan.FromDays(30));

            // Advancing the clock publishes nothing: the wait sleeps until the next operation, here a message elsewhere.
            Assert.False(waiting.IsCompleted);
            var other = guild.TextChannel("other");
            other.Message("wake", guild.Member("alice"));
        }

        var messages = await waiting.WaitAsync(Guard, Ct);
        Assert.Equal(46, (int)messages.All[1].Type);
    }

    // The signal is completed under the lock of the change: a waiter must neither run inside the call that made it, nor miss it.
    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_ConditionBlockingUntilTheBotsCallReturns_IsEvaluatedOnceTheCallReturned()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var callReturned = new ManualResetEventSlim();
        var evaluatedAfterTheCall = false;
        var waiting = discord.Messages.WaitForAsync(
            general.Id,
            c =>
            {
                if (c.Sent.Count == 0)
                {
                    return false;
                }

                // A waiter resumed synchronously by the change would block here inside the bot's call until the guard elapsed.
                evaluatedAfterTheCall = callReturned.Wait(Guard, CancellationToken.None);
                return true;
            },
            Ct
        );

        await rest.SendMessageAsync(general.Id, "hello", cancellationToken: Ct);
        callReturned.Set();

        await waiting.WaitAsync(Guard, Ct);
        Assert.True(evaluatedAfterTheCall);
    }

    // A change committed between the snapshot and the wait, here by the condition itself, completes the armed signal.
    [Fact]
    [Parity("harness:channel-messages")]
    public async Task WaitForAsync_ChangeWhileTheConditionRuns_IsNotMissed()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var evaluations = 0;

        var messages = await discord
            .Messages.WaitForAsync(
                general.Id,
                c =>
                {
                    if (evaluations++ == 0)
                    {
                        general.Message("meanwhile", alice);
                    }

                    return c.All.Count == 1;
                },
                Ct
            )
            .WaitAsync(Guard, Ct);

        Assert.Equal("meanwhile", Assert.Single(messages.All).Content);
        Assert.Equal(2, evaluations);
    }
}
