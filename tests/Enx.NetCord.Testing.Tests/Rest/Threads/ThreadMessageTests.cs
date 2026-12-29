using System.Net;
using Enx.NetCord.Testing.Tests.Assertions;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The messages of a thread, its counters, its deletion and what a thread refuses (ADR 0020, § 6), through the real client.</summary>
public sealed class ThreadMessageTests
{
    [Fact]
    [Parity(SendKey)]
    [Parity("GET /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    public async Task Messages_InAThread_AreSentReadEditedAndDeleted()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();

        var sent = await f.SendAsync(thread.Id, "v1");
        await f.Rest.ModifyMessageAsync(thread.Id, sent.Id, options => options.Content = "v2", cancellationToken: Ct);

        Assert.Equal(thread.Id, sent.ChannelId);
        Assert.Equal("v2", (await f.Rest.GetMessageAsync(thread.Id, sent.Id, cancellationToken: Ct)).Content);
        Assert.Equal(sent.Id, Assert.Single(await f.MessagesAsync(thread.Id)).Id);
        Assert.Equal(sent.Id, (await f.GetThreadAsync(thread.Id)).LastMessageId);

        await f.Rest.DeleteMessageAsync(thread.Id, sent.Id, cancellationToken: Ct);
        Assert.Empty(await f.MessagesAsync(thread.Id));
    }

    [Fact]
    [Parity(GetKey)]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    public async Task Counters_FollowTheMessagesAndTheTotalNeverGoesDown()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        var thread = await f.CreateThreadFromMessageAsync(origin);
        var first = (await f.SendAsync(thread.Id, "1")).Id;
        var second = (await f.SendAsync(thread.Id, "2")).Id;
        var third = (await f.SendAsync(thread.Id, "3")).Id;

        var full = await f.GetThreadAsync(thread.Id);
        await f.Rest.DeleteMessagesAsync(thread.Id, [first, second], cancellationToken: Ct);
        var emptied = await f.GetThreadAsync(thread.Id);

        // The starter message is neither counted here nor deleted by a bulk.
        Assert.Equal((3, 3), (full.MessageCount, full.TotalMessageSent));
        Assert.Equal((1, 3), (emptied.MessageCount, emptied.TotalMessageSent));
        Assert.Equal([third, origin], (await f.MessagesAsync(thread.Id)).Select(message => message.Id));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("50021")]
    public async Task StarterMessage_CannotBeDeletedEditedPinnedNorReactedTo()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        var thread = await f.CreateThreadFromMessageAsync(origin);

        await AssertRefusedAsync(HttpStatusCode.Forbidden, 50021, () =>
            f.Rest.DeleteMessageAsync(thread.Id, origin, cancellationToken: Ct)
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50021, () =>
            f.Rest.ModifyMessageAsync(thread.Id, origin, options => options.Content = "no", cancellationToken: Ct)
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50021, () => f.Rest.PinMessageAsync(thread.Id, origin, cancellationToken: Ct));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50021, () =>
            f.Rest.AddMessageReactionAsync(thread.Id, origin, new("👍"), cancellationToken: Ct)
        );

        Assert.Equal(origin, Assert.Single(await f.MessagesAsync(thread.Id)).Id);
        Assert.Equal("look", (await f.Rest.GetMessageAsync(f.General.Id, origin, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(SendKey)]
    public async Task SendMessage_ReplyInAThread_QuotesTheMessageOfTheThreadButNotTheStarter()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        var thread = await f.CreateThreadFromMessageAsync(origin);
        var first = (await f.SendAsync(thread.Id, "1")).Id;

        var reply = await f.Rest.SendMessageAsync(
            thread.Id,
            new MessageProperties { Content = "2", MessageReference = MessageReferenceProperties.Reply(first) },
            cancellationToken: Ct
        );

        Assert.Equal(first, reply.ReferencedMessage!.Id);
        // UR-215: the starter message is replied to and forwarded as a system message is.
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50035, () =>
            f.Rest.SendMessageAsync(
                thread.Id,
                new MessageProperties { Content = "3", MessageReference = MessageReferenceProperties.Reply(origin) },
                cancellationToken: Ct
            )
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50021, () =>
            f.Rest.SendMessageAsync(
                f.General.Id,
                new MessageProperties { MessageReference = MessageReferenceProperties.Forward(thread.Id, origin) },
                cancellationToken: Ct
            )
        );
    }

    [Fact]
    [Parity(SendKey)]
    public async Task SendMessage_ForwardOfAMessageWithAThread_LeavesHasThreadOnTheOriginalOnly()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        await f.CreateThreadFromMessageAsync(origin);

        var forward = await f.Rest.SendMessageAsync(
            f.General.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(f.General.Id, origin) },
            cancellationToken: Ct
        );

        Assert.True((await f.Rest.GetMessageAsync(f.General.Id, origin, cancellationToken: Ct)).Flags.HasFlag(MessageFlags.HasThread));
        // The snapshot has no thread of its own (hypothesis).
        Assert.False(Assert.Single(forward.MessageSnapshots).Message.Flags.HasFlag(MessageFlags.HasThread));
    }

    // UR-215: a thread has no position.
    [Fact]
    [Parity("PATCH /guilds/{guild_id}/channels")]
    public async Task ModifyGuildChannelPositions_OfAThread_IsIgnored()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();

        await f.Rest.ModifyGuildChannelPositionsAsync(
            f.Guild.Id,
            [new GuildChannelPositionProperties(thread.Id) { Position = 3 }],
            cancellationToken: Ct
        );

        var read = await f.GetThreadAsync(thread.Id);
        Assert.Equal(f.General.Id, read.ParentId);
        Assert.False(f.LastResponse().TryGetProperty("position", out _));
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages/pins")]
    [Parity("POST /channels/{channel_id}/typing")]
    public async Task ReactionsPinsAndTyping_WorkInAThread()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();
        var sent = (await f.SendAsync(thread.Id)).Id;

        await f.Rest.AddMessageReactionAsync(thread.Id, sent, new("👍"), cancellationToken: Ct);
        await f.Rest.PinMessageAsync(thread.Id, sent, cancellationToken: Ct);
        await f.Rest.TriggerTypingAsync(thread.Id, cancellationToken: Ct);

        var read = await f.Rest.GetMessageAsync(thread.Id, sent, cancellationToken: Ct);
        Assert.True(read.IsPinned);
        Assert.Equal(1, Assert.Single(read.Reactions).Count);

        var pins = new List<MessagePin>();
        await foreach (var pin in f.Rest.GetChannelPinsAsync(thread.Id, cancellationToken: Ct).WithCancellation(Ct))
        {
            pins.Add(pin);
        }

        Assert.Equal(sent, Assert.Single(pins).Message.Id);

        // The "pinned a message" system message is a message of the thread.
        var after = await f.GetThreadAsync(thread.Id);
        Assert.Equal((2, 2), (after.MessageCount, after.TotalMessageSent));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task Ban_WithMessageDeletion_PurgesTheThreadsToo()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        thread.Message("from alice", f.Alice);
        var kept = (await f.SendAsync(thread.Id, "from the bot")).Id;

        await f.Rest.BanGuildUserAsync(f.Guild.Id, f.Alice, 3600, cancellationToken: Ct);

        Assert.Equal(kept, Assert.Single(await f.MessagesAsync(thread.Id)).Id);
    }

    [Fact]
    [Parity(DeleteKey)]
    [Parity("10003")]
    public async Task DeleteChannel_Thread_ReturnsItRemovesItsMessagesAndKeepsTheOriginalMessageMarked()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        var thread = await f.CreateThreadFromMessageAsync(origin);
        var sent = (await f.SendAsync(thread.Id)).Id;

        var deleted = await f.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);

        Assert.Equal((thread.Id, "topic"), (deleted.Id, Assert.IsAssignableFrom<GuildThread>(deleted).Name));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => f.GetThreadAsync(thread.Id));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => f.Rest.GetMessageAsync(thread.Id, sent, cancellationToken: Ct));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => f.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct));
        var message = await f.Rest.GetMessageAsync(f.General.Id, origin, cancellationToken: Ct);
        Assert.Equal((MessageFlags)(1 << 5), message.Flags);
        Assert.Null(message.StartedThread);
    }

    [Fact]
    [Parity(DeleteKey)]
    public async Task DeleteChannel_ParentOfThreads_RemovesThem()
    {
        await using var f = ThreadTestContext.Create();
        var first = await f.CreateThreadAsync("first");
        var second = await f.CreateThreadAsync("second", ChannelType.PrivateGuildThread);
        var other = await f.Rest.CreateGuildThreadAsync(f.News.Id, new GuildThreadProperties("kept"), cancellationToken: Ct);

        await f.Rest.DeleteChannelAsync(f.General.Id, cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => f.GetThreadAsync(first.Id));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => f.GetThreadAsync(second.Id));
        Assert.Equal("kept", (await f.GetThreadAsync(other.Id)).Name);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/permissions/{overwrite_id}")]
    [Parity("DELETE /channels/{channel_id}/permissions/{overwrite_id}")]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("POST /channels/{channel_id}/webhooks")]
    [Parity("GET /channels/{channel_id}/webhooks")]
    [Parity("50024")]
    public async Task Thread_TakesNoOverwriteInviteNorWebhook()
    {
        // UR-215; the creation of a thread in a thread is in ThreadCreationTests.
        await using var f = ThreadTestContext.Create();
        var id = (await f.CreateThreadAsync()).Id;

        Func<Task>[] calls =
        [
            () =>
                f.Rest.ModifyGuildChannelPermissionsAsync(
                    id,
                    new PermissionOverwriteProperties(f.Guild.Id, PermissionOverwriteType.Role) { Denied = Permissions.SendMessages },
                    cancellationToken: Ct
                ),
            () => f.Rest.DeleteGuildChannelPermissionAsync(id, f.Guild.Id, cancellationToken: Ct),
            () => f.Rest.CreateGuildChannelInviteAsync(id, cancellationToken: Ct),
            () => f.Rest.GetGuildChannelInvitesAsync(id, cancellationToken: Ct),
            () => f.Rest.CreateWebhookAsync(id, new WebhookProperties("hook"), cancellationToken: Ct),
            () => f.Rest.GetChannelWebhooksAsync(id, cancellationToken: Ct),
        ];

        foreach (var call in calls)
        {
            await AssertRefusedAsync(HttpStatusCode.BadRequest, 50024, call);
        }
    }

    [Fact]
    public async Task ThreadFacts_WithAGatewayClient_DoNotStallTheDispatches()
    {
        await using var f = ThreadTestContext.Create();
        using var client = await GatewayFrameAssertionTestSupport.StartAsync(f.Discord);

        var thread = await f.CreateThreadAsync();
        var sent = await f.SendAsync(thread.Id, "in the thread");
        await f.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);
        await f.SendAsync(f.General.Id, "after");
        await f.Discord.Gateway.FlushAsync(Ct);

        // The system message of the parent, the message of the thread and the last one.
        Assert.Equal(3, f.Discord.Recorded.GatewayFrames.Count(frame => frame.EventName == "MESSAGE_CREATE"));
        Assert.NotEqual(thread.Id, sent.Id);
    }

    [Fact]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    public async Task Webhook_ThreadIdOfAThread_IsNotImplemented()
    {
        await using var f = ThreadTestContext.Create();
        var thread = (await f.CreateThreadAsync()).Id;
        var webhook = await f.Rest.CreateWebhookAsync(f.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var message = (await f.Rest.ExecuteWebhookAsync(webhook.Id, webhook.Token!, "sent", wait: true, cancellationToken: Ct))!.Id;

        Func<ulong, Task>[] calls =
        [
            id => f.Rest.ExecuteWebhookAsync(webhook.Id, webhook.Token!, "in", wait: true, threadId: id, cancellationToken: Ct),
            id => f.Rest.GetWebhookMessageAsync(webhook.Id, webhook.Token!, message, id, cancellationToken: Ct),
            id => f.Rest.ModifyWebhookMessageAsync(webhook.Id, webhook.Token!, message, m => m.Content = "new", id, cancellationToken: Ct),
            id => f.Rest.DeleteWebhookMessageAsync(webhook.Id, webhook.Token!, message, id, cancellationToken: Ct),
        ];

        foreach (var call in calls)
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => call(thread));
            await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => call(999));
        }
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyChannel_Thread_IsNotImplemented()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();

        Task Modify() => f.Rest.ModifyGuildChannelAsync(thread.Id, options => options.Name = "renamed", cancellationToken: Ct);

        await Assert.ThrowsAsync<NotSupportedException>(Modify);

        // An injected effect answers first, as for any route.
        using var rule = f.Discord.Rest.Intercept("PATCH /channels/{channel_id}", RestEffect.Error(HttpStatusCode.BadGateway));
        Assert.Equal(HttpStatusCode.BadGateway, (await Assert.ThrowsAsync<RestException>(Modify)).StatusCode);
    }
}
