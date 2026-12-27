using System.Globalization;
using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The public reading API of an interaction (M2-03; ADR 0007, § 4): <see cref="FakeDiscordInteractions.GetResult"/> and
/// <see cref="FakeDiscordInteractions.WaitForAsync"/>, woken by every change of the interaction's messages, whoever makes it.
/// </summary>
public sealed class InteractionResultApiTests
{
    // A guard for the waits only: they complete as soon as the change is committed, never on a timer.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, SeededGuild Guild, SeededTextChannel Channel, ulong Alice) Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        return (discord, guild, general, alice);
    }

    private static async Task<(InteractionResult Result, Interaction Interaction)> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        InteractionCallbackProperties? callback
    )
    {
        Interaction kept = null!;
        var result = await discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return callback is null ? Task.CompletedTask : i.SendResponseAsync(callback, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        return (result, kept);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task GetResult_AfterLaterChanges_ReturnsAFreshSnapshotAndLeavesTheOldOneUnchanged()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);
        var fresh = discord.Interactions.GetResult(first.InteractionId);

        Assert.Empty(first.Followups);
        Assert.Equal("more", Assert.Single(fresh.Followups).Content);
        Assert.Equal((first.InteractionId, "pong"), (fresh.InteractionId, fresh.Response!.Content));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task GetResult_UnknownInteraction_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<InvalidOperationException>(() => discord.Interactions.GetResult(424242));
        await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Interactions.WaitForAsync(424242, _ => true, Ct));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task GetResultAndWaitForAsync_AfterDisposal_ThrowObjectDisposedException()
    {
        var (discord, _, channel, alice) = Seed();
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Interactions.GetResult(first.InteractionId));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => discord.Interactions.WaitForAsync(first.InteractionId, _ => true, Ct));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_NullCondition_ThrowsArgumentNullException()
    {
        var (discord, _, channel, alice) = Seed();
        await using var disposable = discord;
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        await Assert.ThrowsAsync<ArgumentNullException>(() => discord.Interactions.WaitForAsync(first.InteractionId, null!, Ct));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_ConditionAlreadyTrue_CompletesWithTheCurrentSnapshot()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var result = await discord.Interactions.WaitForAsync(first.InteractionId, r => r.Response is not null, Ct).WaitAsync(Guard, Ct);

        Assert.Equal("pong", result.Response!.Content);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    [Parity("rule:followup-after-defer")]
    public async Task WaitForAsync_DeferThenEditOutsideTheHandler_CompletesWhenTheResponseIsFilled()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (deferred, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.DeferredMessage());

        var shown = discord.Interactions.WaitForAsync(
            deferred.InteractionId,
            r => r.Response is { } m && !m.Flags.HasFlag(MessageFlags.Loading),
            Ct
        );
        Assert.False(shown.IsCompleted);

        await interaction.ModifyResponseAsync(m => m.Content = "ready", cancellationToken: Ct);

        Assert.Equal("ready", (await shown.WaitAsync(Guard, Ct)).Response!.Content);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    [Parity("rule:followups")]
    public async Task WaitForAsync_FollowupSentLater_CompletesWithIt()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, r => r.Followups.Count == 1, Ct);
        Assert.False(waiting.IsCompleted);

        await interaction.SendFollowupMessageAsync("later", cancellationToken: Ct);

        Assert.Equal("later", Assert.Single((await waiting.WaitAsync(Guard, Ct)).Followups).Content);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_ResponseEditedThroughTheChannelRoute_IsWoken()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, r => r.Response?.Content == "edited", Ct);
        Assert.False(waiting.IsCompleted);

        await rest.ModifyMessageAsync(channel.Id, first.Response!.Id, m => m.Content = "edited", cancellationToken: Ct);

        await waiting.WaitAsync(Guard, Ct);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_ResponseDeletedThroughTheChannelRoute_IsWoken()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, r => r.Response is null, Ct);
        Assert.False(waiting.IsCompleted);

        await rest.DeleteMessageAsync(channel.Id, first.Response!.Id, cancellationToken: Ct);

        Assert.NotNull((await waiting.WaitAsync(Guard, Ct)).Callback);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_FollowupsBulkDeletedThroughTheChannelRoute_IsWoken()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        var one = await interaction.SendFollowupMessageAsync("one", cancellationToken: Ct);
        var two = await interaction.SendFollowupMessageAsync("two", cancellationToken: Ct);

        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, r => r.Followups.Count == 0, Ct);
        Assert.False(waiting.IsCompleted);

        await rest.DeleteMessagesAsync(channel.Id, [one.Id, two.Id], cancellationToken: Ct);

        Assert.Equal("pong", (await waiting.WaitAsync(Guard, Ct)).Response!.Content);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_ReactionAddedThroughTheChannelRoute_IsWoken()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, r => r.Response?.Reactions.Count == 1, Ct);
        Assert.False(waiting.IsCompleted);

        await rest.AddMessageReactionAsync(channel.Id, first.Response!.Id, "👍", cancellationToken: Ct);

        await waiting.WaitAsync(Guard, Ct);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    [Parity("rule:ephemeral")]
    public async Task WaitForAsync_ChannelDeleted_IsWokenWithTheMessagesGone()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.Message(new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral })
        );
        await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);

        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, r => r.Response is null && r.Followups.Count == 0, Ct);
        Assert.False(waiting.IsCompleted);

        await rest.DeleteChannelAsync(channel.Id, cancellationToken: Ct);

        Assert.NotNull((await waiting.WaitAsync(Guard, Ct)).Callback);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_ResponseSentByAnotherTask_CompletesWithTheCallback()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (silent, interaction) = await RespondAsync(discord, alice, channel.Id, callback: null);

        var waiting = discord.Interactions.WaitForAsync(silent.InteractionId, r => r.Callback is not null, Ct);
        Assert.False(waiting.IsCompleted);

        await rest.SendInteractionResponseAsync(
            interaction.Id,
            interaction.Token,
            InteractionCallback.Message("late but fine"),
            cancellationToken: Ct
        );

        Assert.Equal("late but fine", (await waiting.WaitAsync(Guard, Ct)).Response!.Content);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_FakeDisposedWhileWaiting_FailsWithObjectDisposedException()
    {
        var (discord, _, channel, alice) = Seed();
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, _ => false, Ct);
        Assert.False(waiting.IsCompleted);

        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting.WaitAsync(Guard, Ct));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_FakeDisposedWhileWaiting_NeverResumesTheWaitInsideDisposeAsync()
    {
        var (discord, _, channel, alice) = Seed();
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, _ => false, Ct);
        var disposingThread = Environment.CurrentManagedThreadId;
        var insideDispose = 0;
        var ranInline = false;

        // A continuation that runs synchronously when the wait completes: inline in DisposeAsync only if the fake resumed the wait itself
        // (amendment 07C). The thread check rules out a pool thread that runs it while DisposeAsync is still on the test's thread.
        var observed = waiting.ContinueWith(
            _ => ranInline = Volatile.Read(ref insideDispose) == 1 && Environment.CurrentManagedThreadId == disposingThread,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

        Volatile.Write(ref insideDispose, 1);
        await discord.DisposeAsync();
        Volatile.Write(ref insideDispose, 0);

        await observed.WaitAsync(Guard, Ct);
        Assert.False(ranInline);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_TokenCanceledWhileWaiting_NeverResumesTheWaitInsideCancel()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, _ => false, cancellation.Token);
        var cancelingThread = Environment.CurrentManagedThreadId;
        var insideCancel = 0;
        var ranInline = false;
        var observed = waiting.ContinueWith(
            _ => ranInline = Volatile.Read(ref insideCancel) == 1 && Environment.CurrentManagedThreadId == cancelingThread,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

        Volatile.Write(ref insideCancel, 1);
        cancellation.Cancel();
        Volatile.Write(ref insideCancel, 0);

        await observed.WaitAsync(Guard, Ct);
        Assert.False(ranInline);
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(cancellation.Token, canceled.CancellationToken);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_TokenCanceled_FailsWithOperationCanceledException()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, _) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, _ => false, cancellation.Token);

        await cancellation.CancelAsync();

        // The exception carries the caller's token, not the one the fake links with its disposal.
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Guard, Ct));
        Assert.Equal(cancellation.Token, canceled.CancellationToken);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("50035")]
    public async Task SendResponseAsync_ParseAndListOfTheSameKind_Returns50035LikeTheMessageRoutes()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        // Hypothesis UR-042 (M2-03): the callback reads allowed_mentions with the rules of the message routes.
        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel.Id)
            .ExecuteAsync(
                async i =>
                {
                    using var body = new StringContent(
                        """{"type":4,"data":{"content":"hi","allowed_mentions":{"parse":["roles"],"roles":["ROLE"]}}}""".Replace(
                            "ROLE",
                            channel.Id.ToString(CultureInfo.InvariantCulture),
                            StringComparison.Ordinal
                        ),
                        Encoding.UTF8,
                        "application/json"
                    );
                    var refused = await Assert.ThrowsAsync<RestException>(async () =>
                    {
                        await using var stream = await rest.SendRequestAsync(
                            HttpMethod.Post,
                            body,
                            $"/interactions/{i.Id}/{i.Token}/callback",
                            cancellationToken: Ct
                        );
                    });
                    Assert.Equal(50035, refused.Error!.Code);
                    Assert.Equal(
                        "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE",
                        Assert.Single(FieldErrors(refused, "data", "allowed_mentions")).Code
                    );
                },
                cancellationToken: Ct
            );

        Assert.Null(result.Callback);
        Assert.Single(result.RejectedCallbacks);
    }
}
