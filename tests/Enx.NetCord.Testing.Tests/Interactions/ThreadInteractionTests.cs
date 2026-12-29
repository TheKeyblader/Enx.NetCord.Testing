using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Assertions;
using Enx.NetCord.Testing.Tests.Interactions.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Interactions and archived threads (ADR 0020, § 9; hypotheses T9 and T28, to confirm: UR-221, UR-231): none is invoked in an archived
/// thread, and a thread archived since takes the messages of the interaction, which unarchive it, but no edit.
/// </summary>
public sealed class ThreadInteractionTests
{
    private const string FollowupRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(FakeDiscord Discord, FakeTimeProvider Clock, SeededTextChannel Parent, SeededThread Thread, ulong Alice)
        : IAsyncDisposable
    {
        public ThreadSnapshot State => Discord.State.FindChannel(Thread.Id)!.Thread!;

        public InteractionRequest Ping => Discord.Interactions.SlashCommand("ping", Alice, Thread.Id);

        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    // Bob owns the thread; the bot is not in it.
    private static Fixture Seed(ISnowflakeGenerator? ids = null)
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock, SnowflakeGenerator = ids });
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Test", ownerId: bob);
        var parent = guild.TextChannel("general");
        var thread = parent.Thread("topic", bob, options: new() { AutoArchiveDuration = 60 });
        return new Fixture(discord, clock, parent, thread, guild.Member("alice"));
    }

    private static List<StateChange> Drain(ChangeSubscription subscription)
    {
        var changes = new List<StateChange>();
        while (subscription.Reader.TryRead(out var change))
        {
            changes.Add(change);
        }

        return changes;
    }

    private static InteractionMessageProperties Text(string content, bool ephemeral = false) =>
        new()
        {
            Content = content,
            Flags = ephemeral ? MessageFlags.Ephemeral : null,
            Components = [new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])],
        };

    private static Task RespondAsync(Interaction interaction, InteractionCallbackProperties callback) =>
        interaction.SendResponseAsync(callback, cancellationToken: Ct);

    // ----- No interaction in an archived thread -------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:3/button")]
    [Parity("interaction:4")]
    [Parity("interaction:5")]
    [InlineData("slash")]
    [InlineData("user")]
    [InlineData("message")]
    [InlineData("button")]
    [InlineData("autocomplete")]
    [InlineData("modal")]
    [InlineData("opened modal")]
    public async Task ExecuteAsync_InAnArchivedThread_IsRefusedUntilItIsUnarchived(string kind)
    {
        await using var f = Seed();
        var interactions = f.Discord.Interactions;
        var panel = (await f.Ping.ExecuteAsync(i => RespondAsync(i, InteractionCallback.Message(Text("panel"))), cancellationToken: Ct))
            .Response!
            .Id;
        var opened = await f.Ping.ExecuteAsync(
            i =>
                RespondAsync(
                    i,
                    InteractionCallback.Modal(
                        new ModalProperties(
                            "form",
                            "Form",
                            [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                        )
                    )
                ),
            cancellationToken: Ct
        );
        InteractionRequest Request() =>
            kind switch
            {
                "slash" => f.Ping,
                "user" => interactions.UserCommand("info", f.Alice, f.Thread.Id, f.Alice),
                "message" => interactions.MessageCommand("quote", f.Alice, panel),
                "button" => interactions.Button("confirm", f.Alice, panel),
                "autocomplete" => interactions.SlashCommand("ping", f.Alice, f.Thread.Id).Autocomplete("q", "a"),
                "modal" => interactions.ModalSubmit("form", f.Alice, f.Thread.Id),
                _ => interactions.ModalSubmit(opened).WithText("name", "x"),
            };
        var called = 0;
        Task HandleAsync(Interaction _)
        {
            called++;
            return Task.CompletedTask;
        }

        // Archived by its delay: nothing was read since, the pass of the invocation archives it.
        f.Clock.Advance(TimeSpan.FromHours(2));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Request().ExecuteAsync(HandleAsync, cancellationToken: Ct));

        Assert.Equal(
            $"The thread {f.Thread.Id} is archived: Discord takes no interaction in an archived thread. Unarchive it first, with thread.Unarchive() "
                + "or by sending a message in it. A thread archives itself after its auto-archive duration without a message.",
            refused.Message
        );
        Assert.Equal(0, called);

        // The remedy of the message.
        f.Thread.Unarchive();
        await Request().ExecuteAsync(HandleAsync, cancellationToken: Ct);
        Assert.Equal(1, called);
    }

    // ----- A thread archived since the interaction ----------------------------------------------------------------------------------

    [Theory]
    [Parity("callback:4")]
    [Parity("callback:5")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SendResponse_ThreadArchivedSince_UnarchivesItBeforeTheMessage(bool deferred, bool locked)
    {
        await using var f = Seed();
        using var subscription = f.Discord.State.SubscribeGateway();
        List<StateChange> changes = [];

        await f.Ping.ExecuteAsync(
            async i =>
            {
                f.Thread.Archive(locked);
                Drain(subscription);
                f.Clock.Advance(TimeSpan.FromSeconds(1));
                await RespondAsync(i, deferred ? InteractionCallback.DeferredMessage() : InteractionCallback.Message("pong"));
                changes = Drain(subscription);
            },
            cancellationToken: Ct
        );

        // The bot does not join (T9): no fact for a member.
        Assert.Collection(
            changes,
            c =>
            {
                var updated = Assert.IsType<ThreadUpdated>(c);
                Assert.True(updated.Unarchived);
                Assert.Equal((false, locked), (updated.Thread.Thread!.Archived, updated.Thread.Thread.Locked));
                Assert.Equal(f.Clock.GetUtcNow(), updated.Thread.Thread.ArchiveTimestamp);
            },
            c => Assert.IsType<MessageCreated>(c)
        );
        Assert.Equal((f.Clock.GetUtcNow(), 1), (f.State.LastActivityAt, f.State.MemberCount));
    }

    [Theory]
    [Parity("rule:followups")]
    [Parity(FollowupRoute)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SendFollowup_ThreadArchivedSince_UnarchivesItBeforeTheMessage(bool completesADefer, bool locked)
    {
        await using var f = Seed();
        using var subscription = f.Discord.State.SubscribeGateway();
        List<StateChange> changes = [];

        var result = await f.Ping.ExecuteAsync(
            async i =>
            {
                await RespondAsync(i, completesADefer ? InteractionCallback.DeferredMessage() : InteractionCallback.Message("pong"));
                f.Thread.Archive(locked);
                Drain(subscription);
                await i.SendFollowupMessageAsync("late", cancellationToken: Ct);
                changes = Drain(subscription);
            },
            cancellationToken: Ct
        );

        Assert.Collection(
            changes,
            c => Assert.True(Assert.IsType<ThreadUpdated>(c).Unarchived),
            c => Assert.Equal(completesADefer ? typeof(MessageEdited) : typeof(MessageCreated), c.GetType())
        );
        Assert.Equal((false, locked), (f.State.Archived, f.State.Locked));
        Assert.Equal("late", completesADefer ? result.Response!.Content : Assert.Single(result.Followups).Content);
    }

    // An ephemeral message is not in the thread: it neither unarchives it nor is stopped by its archiving.
    [Fact]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    [Parity(EditOriginalRoute)]
    public async Task EphemeralMessages_ThreadArchivedSince_LeaveItArchived()
    {
        await using var f = Seed();

        var result = await f.Ping.ExecuteAsync(
            async i =>
            {
                f.Thread.Archive();
                await RespondAsync(i, InteractionCallback.Message(Text("hidden", ephemeral: true)));
                await i.SendFollowupMessageAsync(Text("hidden too", ephemeral: true), cancellationToken: Ct);
                await i.ModifyResponseAsync(m => m.Content = "changed", cancellationToken: Ct);
            },
            cancellationToken: Ct
        );

        Assert.Equal("changed", result.Response!.Content);
        Assert.Single(result.Followups);
        Assert.True(f.State.Archived);
        Assert.Equal(0, f.State.MessageCount);
    }

    // threads.mdx: "Users cannot edit messages […] in archived threads. Messages can still be deleted."
    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("50083")]
    public async Task EditOfAMessage_ThreadArchivedSince_Returns50083AndItsDeletionWorks()
    {
        await using var f = Seed();

        var result = await f.Ping.ExecuteAsync(
            async i =>
            {
                await RespondAsync(i, InteractionCallback.Message("pong"));
                var followup = await i.SendFollowupMessageAsync("more", cancellationToken: Ct);
                f.Thread.Archive();

                await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, () =>
                    i.ModifyResponseAsync(m => m.Content = "changed", cancellationToken: Ct)
                );
                await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, () =>
                    i.ModifyFollowupMessageAsync(followup.Id, m => m.Content = "changed", cancellationToken: Ct)
                );
                await i.DeleteFollowupMessageAsync(followup.Id, cancellationToken: Ct);
            },
            cancellationToken: Ct
        );

        Assert.Equal("pong", result.Response!.Content);
        Assert.Empty(result.Followups);
        Assert.True(f.State.Archived);
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("callback:6")]
    [Parity("50083")]
    public async Task ModifyMessage_ThreadArchivedSince_Returns50083AndTheInteractionStaysOpen()
    {
        await using var f = Seed();
        var panel = (await f.Ping.ExecuteAsync(i => RespondAsync(i, InteractionCallback.Message(Text("panel"))), cancellationToken: Ct))
            .Response!
            .Id;

        var result = await f
            .Discord.Interactions.Button("confirm", f.Alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    f.Thread.Archive();
                    await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, () =>
                        RespondAsync(i, InteractionCallback.ModifyMessage(m => m.Content = "changed"))
                    );

                    // It writes nothing, so nothing refuses it.
                    await RespondAsync(i, InteractionCallback.DeferredModifyMessage);
                },
                cancellationToken: Ct
            );

        Assert.Equal(
            (HttpStatusCode.BadRequest, 50083),
            (Assert.Single(result.RejectedCallbacks).StatusCode, result.RejectedCallbacks[0].ErrorCode)
        );
        Assert.Equal("panel", result.Response!.Content);
        Assert.True(f.State.Archived);
    }

    [Theory]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MessageOfAnInteraction_GeneratorFailsOnItsAttachment_LeavesTheThreadArchived(bool followup)
    {
        var ids = new FailingGenerator();
        await using var f = Seed(ids);
        using var subscription = f.Discord.State.SubscribeGateway();

        var result = await f.Ping.ExecuteAsync(
            async i =>
            {
                if (followup)
                {
                    await RespondAsync(i, InteractionCallback.Message(Text("hidden", ephemeral: true)));
                }

                f.Thread.Archive();
                Drain(subscription);
                var message = new InteractionMessageProperties
                {
                    Content = "x",
                    Attachments = [new AttachmentProperties("a.txt", new MemoryStream([1]))],
                };

                // The ID of the message, then the failure on its attachment.
                ids.Remaining = 1;
                await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
                    followup
                        ? i.SendFollowupMessageAsync(message, cancellationToken: Ct)
                        : RespondAsync(i, InteractionCallback.Message(message))
                );
                Assert.Equal(0, ids.Remaining);
                ids.Remaining = null;
            },
            cancellationToken: Ct
        );

        Assert.Empty(Drain(subscription));
        Assert.True(f.State.Archived);
        Assert.Equal(followup, result.Callback is not null);
        Assert.Empty(result.Followups);
    }

    // ----- The other two paths ------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("harness:gateway-dispatch")]
    [Parity("THREAD_UPDATE")]
    public async Task DispatchAsync_InAThread_TheResponseUnarchivesItForTheClientToo()
    {
        await using var f = Seed();
        using var client = await GatewayFrameAssertionTestSupport.StartAsync(f.Discord);
        client.InteractionCreate += async interaction =>
        {
            f.Thread.Archive();
            await RespondAsync(interaction, InteractionCallback.Message("pong"));
            await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);
        };
        var before = f.Discord.Recorded.GatewayFrames.Count;

        var result = await f.Ping.DispatchAsync(Ct);
        await f.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal(("pong", "more"), (result.Response!.Content, Assert.Single(result.Followups).Content));
        Assert.Equal(
            ["INTERACTION_CREATE", "THREAD_UPDATE", "THREAD_UPDATE", "MESSAGE_CREATE", "MESSAGE_CREATE"],
            f.Discord.Recorded.GatewayFrames.Skip(before).Select(frame => frame.EventName).OfType<string>()
        );
        Assert.False(client.Cache.Guilds.Values.Single().ActiveThreads[f.Thread.Id].Metadata.Archived);

        f.Thread.Archive();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Ping.DispatchAsync(Ct));
    }

    // The bot is neither in the private thread nor a moderator: only what is addressed to its interaction reaches it (ADR 0020, § 8).
    [Fact]
    [Parity("harness:gateway-dispatch")]
    [Parity("THREAD_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    [Parity("rule:ephemeral")]
    public async Task DispatchAsync_InAPrivateThreadTheBotDoesNotSee_OnlyTheInteractionAndTheEphemeralAreDispatched()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        guild.SetRolePermissions(
            guild.Id,
            Permissions.ViewChannel | Permissions.SendMessagesInThreads | Permissions.UseApplicationCommands
        );
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").PrivateThread("secret", alice);
        const GatewayIntents Intents = GatewayFrameAssertionTestSupport.Messages | GatewayIntents.DirectMessages;
        using var client = await GatewayFrameAssertionTestSupport.StartAsync(discord, Intents);
        client.InteractionCreate += async interaction =>
        {
            thread.Archive();
            await RespondAsync(interaction, InteractionCallback.Message("pong"));
            await interaction.ModifyResponseAsync(m => m.Content = "changed", cancellationToken: Ct);
            await interaction.SendFollowupMessageAsync(Text("hidden", ephemeral: true), cancellationToken: Ct);
            await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);
        };
        var before = discord.Recorded.GatewayFrames.Count;

        var result = await discord.Interactions.SlashCommand("ping", alice, thread.Id).DispatchAsync(Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(("changed", 2), (result.Response!.Content, result.Followups.Count));
        Assert.False(discord.State.FindChannel(thread.Id)!.Thread!.Archived);
        var dispatched = discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null).ToList();
        Assert.Equal(["INTERACTION_CREATE", "MESSAGE_CREATE"], dispatched.Select(frame => frame.EventName));
        Assert.Equal("hidden", dispatched[1].Data!.Value.GetProperty("content").GetString());
    }

    // The followup is held until the test reads the inline response (ADR 0010, § 3), then judged with the thread as it is.
    [Fact]
    [Parity("hosting:http-interactions")]
    [Parity("rule:followups")]
    public async Task PostAsync_FollowupHeldWhileTheThreadIsArchived_UnarchivesItOnceReleased()
    {
        await using var f = Seed();
        await using var app = await HttpBotTestSupport.StartModulesAsync(f.Discord);
        IReadOnlyList<string> held = [];
        using var probe = new ClientProbe(app.GetTestServer().CreateHandler(), async interactionId =>
        {
            held = await HttpBotTestSupport.WaitForHeldAsync(f.Discord, interactionId);
            f.Thread.Archive();
        });
        using var http = probe.CreateClient();

        var result = await f
            .Discord.Interactions.SlashCommand("report", f.Alice, f.Thread.Id)
            .PostAsync(http, HttpBotTestSupport.EndpointUri, cancellationToken: Ct);
        result = await f
            .Discord.Interactions.WaitForAsync(result.InteractionId, r => r.Requests.Count == 2, Ct)
            .WaitAsync(HttpBotTestSupport.Guard, Ct);

        Assert.Equal([FollowupRoute], held);
        Assert.Equal(("Done", "And more"), (result.Response!.Content, Assert.Single(result.Followups).Content));
        Assert.Equal((false, 2, 1), (f.State.Archived, f.State.MessageCount, f.State.MemberCount));
    }

    // A message of the interaction that starts a thread shows it: writing there with a webhook wakes the waiter.
    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_WebhookWritesInTheThreadOfTheResponse_IsWoken()
    {
        await using var f = Seed();
        using var rest = f.Discord.CreateRestClient();
        var hook = await rest.CreateWebhookAsync(f.Parent.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var result = await f
            .Discord.Interactions.SlashCommand("ping", f.Alice, f.Parent.Id)
            .ExecuteAsync(i => RespondAsync(i, InteractionCallback.Message("pong")), cancellationToken: Ct);
        var thread = await rest.CreateGuildThreadAsync(
            f.Parent.Id,
            result.Response!.Id,
            new GuildThreadFromMessageProperties("about it"),
            cancellationToken: Ct
        );
        var waiting = f.Discord.Interactions.WaitForAsync(
            result.InteractionId,
            r => r.Response!.StartedThread is { MessageCount: > 0 },
            Ct
        );
        Assert.False(waiting.IsCompleted);

        await rest.ExecuteWebhookAsync(hook.Id, hook.Token, "in", threadId: thread.Id, cancellationToken: Ct);

        var seen = await waiting.WaitAsync(HttpBotTestSupport.Guard, Ct);
        Assert.Equal(1, seen.Response!.StartedThread!.MessageCount);
    }

    /// <summary>Gives the ordinary IDs until <see cref="Remaining"/> runs out, then throws.</summary>
    private sealed class FailingGenerator : ISnowflakeGenerator
    {
        private readonly DefaultSnowflakeGenerator _ids = new();

        public int? Remaining { get; set; }

        public ulong Next(DateTimeOffset timestamp)
        {
            if (Remaining == 0)
            {
                throw new InvalidOperationException("no more IDs");
            }

            Remaining--;
            return _ids.Next(timestamp);
        }
    }
}
