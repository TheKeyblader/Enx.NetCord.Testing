using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>
/// Nothing archives a thread on a timer, yet nothing may show it: what an operation renders or writes does not depend on whether the
/// thread was read before it (ADR 0020, § 5). Each test reaches a due thread by another way than the thread itself.
/// </summary>
public sealed class ThreadLazyArchivalTests
{
    private const string MessageKey = "GET /channels/{channel_id}/messages/{message_id}";

    [Theory]
    [Parity(MessageKey)]
    [Parity("GET /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/pins")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [InlineData("get")]
    [InlineData("list")]
    [InlineData("pins")]
    [InlineData("edit")]
    public async Task MessageOfTheParent_ShowsItsDueThreadArchived(string way)
    {
        await using var f = ThreadTestContext.Create();
        var origin = (await f.SendAsync(f.General.Id)).Id;
        await f.Rest.PinMessageAsync(f.General.Id, origin, cancellationToken: Ct);
        await f.CreateThreadFromMessageAsync(origin);
        f.Clock.Advance(TimeSpan.FromDays(2));

        var rendered = way switch
        {
            "get" => await f.Rest.GetMessageAsync(f.General.Id, origin, cancellationToken: Ct),
            "list" => (await f.MessagesAsync(f.General.Id)).Single(message => message.Id == origin),
            "pins" => await FirstPinAsync(f),
            _ => await f.Rest.ModifyMessageAsync(f.General.Id, origin, options => options.Content = "new", cancellationToken: Ct),
        };

        AssertArchived(rendered);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ChannelOptionOfACommandRunElsewhere_ShowsTheDueThreadArchived()
    {
        await using var f = ThreadTestContext.Create();
        var thread = (await f.CreateThreadAsync()).Id;
        f.Clock.Advance(TimeSpan.FromDays(2));
        Channel? chosen = null;

        await f
            .Discord.Interactions.SlashCommand("close", f.Alice, f.General.Id)
            .WithChannel("target", thread)
            .ExecuteAsync(
                i =>
                {
                    chosen = ((SlashCommandInteraction)i).Data.ResolvedData!.Channels![thread];
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.True(Assert.IsAssignableFrom<GuildThread>(chosen).Metadata.Archived);
    }

    // The thread is created by the seed, already archived, after its neighbour became due: the neighbour keeps the date it was due.
    [Theory]
    [Parity(CreateKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreadSeededArchived_DoesNotMoveTheArchivalOfADueOne(bool readInBetween)
    {
        await using var f = ThreadTestContext.Create();
        var hour = new SeededThreadOptions { AutoArchiveDuration = 60 };
        var old = f.General.Thread("old", f.Alice, options: hour).Id;
        f.Clock.Advance(TimeSpan.FromHours(2));
        if (readInBetween)
        {
            await f.GetThreadAsync(old);
        }

        var closed = f.General.Thread("closed", f.Alice, options: new SeededThreadOptions { Archived = true }).Id;

        Assert.Equal(Start.AddHours(1), (await f.GetThreadAsync(old)).Metadata.ArchiveTimestamp);
        Assert.Equal(Start.AddHours(2), (await f.GetThreadAsync(closed)).Metadata.ArchiveTimestamp);
    }

    [Theory]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [InlineData("get")]
    [InlineData("edit")]
    public async Task WebhookMessage_ShowsItsDueThreadArchived(string way)
    {
        await using var f = ThreadTestContext.Create();
        var webhook = await f.Rest.CreateWebhookAsync(f.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await f.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token!,
            new WebhookMessageProperties { Content = "from the hook" },
            wait: true,
            cancellationToken: Ct
        );
        await f.CreateThreadFromMessageAsync(sent!.Id);
        f.Clock.Advance(TimeSpan.FromDays(2));

        var rendered =
            way == "get"
                ? await f.Rest.GetWebhookMessageAsync(webhook.Id, webhook.Token!, sent.Id, cancellationToken: Ct)
                : await f.Rest.ModifyWebhookMessageAsync(
                    webhook.Id,
                    webhook.Token!,
                    sent.Id,
                    options => options.Content = "new",
                    cancellationToken: Ct
                );

        AssertArchived(rendered);
    }

    // The thread becomes due while the token of an interaction on its starter message still lives.
    [Theory]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    [Parity("interaction:3/button")]
    [InlineData("token")]
    [InlineData("result")]
    public async Task InteractionResponse_ShowsItsDueThreadArchived(string way)
    {
        await using var f = ThreadTestContext.Create();
        var panel = (
            await f.Rest.SendMessageAsync(
                f.General.Id,
                new MessageProperties { Components = [new ActionRowProperties([new ButtonProperties("ok", "Ok", ButtonStyle.Primary)])] },
                cancellationToken: Ct
            )
        ).Id;
        await f.CreateThreadFromMessageAsync(panel);
        f.Clock.Advance(TimeSpan.FromDays(1) - TimeSpan.FromMinutes(1));
        Interaction? received = null;
        var clicked = await f
            .Discord.Interactions.Button("ok", f.Alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    received = i;
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        Assert.False(clicked.Response!.StartedThread!.Metadata.Archived);
        f.Clock.Advance(TimeSpan.FromMinutes(2));

        var rendered =
            way == "token"
                ? await f.Rest.GetInteractionResponseAsync(f.Discord.ApplicationId, received!.Token, cancellationToken: Ct)
                : f.Discord.Interactions.GetResult(received!.Id).Response!;

        AssertArchived(rendered);
    }

    // A due thread is archived before the message is written, which then unarchives it (hypothesis T28, UR-231).
    [Theory]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("POST /interactions/{interaction_id}/{interaction_token}/callback")]
    [InlineData("followup")]
    [InlineData("response")]
    public async Task MessageOfAnInteraction_InADueThread_ArchivesItThenUnarchivesIt(string way)
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 }).Id;
        using var subscription = f.Discord.State.SubscribeGateway();
        f.Clock.Advance(TimeSpan.FromMinutes(60) - TimeSpan.FromSeconds(1));

        if (way == "followup")
        {
            var interaction = (await RespondAsync(f, thread, MessageFlags.Ephemeral)).Interaction;
            f.Clock.Advance(TimeSpan.FromSeconds(2));
            await f.Rest.SendInteractionFollowupMessageAsync(f.Discord.ApplicationId, interaction.Token, "late", cancellationToken: Ct);
        }
        else
        {
            await f
                .Discord.Interactions.SlashCommand("ping", f.Alice, thread)
                .ExecuteAsync(
                    async i =>
                    {
                        f.Clock.Advance(TimeSpan.FromSeconds(2));
                        await i.SendResponseAsync(InteractionCallback.Message("late"), cancellationToken: Ct);
                    },
                    cancellationToken: Ct
                );
        }

        var read = await f.GetThreadAsync(thread);
        Assert.False(read.Metadata.Archived);
        Assert.Equal(f.Clock.GetUtcNow(), read.Metadata.ArchiveTimestamp);

        var updates = new List<ThreadUpdated>();
        while (subscription.Reader.TryRead(out var change))
        {
            if (change is ThreadUpdated update)
            {
                updates.Add(update);
            }
        }

        Assert.Collection(
            updates,
            update => Assert.Equal((true, Start.AddHours(1)), (update.Thread.Thread!.Archived, update.Thread.Thread.ArchiveTimestamp)),
            update => Assert.Equal((false, true), (update.Thread.Thread!.Archived, update.Unarchived))
        );
    }

    // The thread of a response is part of the picture of the interaction: a wait on it wakes when it changes.
    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData("archived")]
    [InlineData("member added")]
    [InlineData("deleted")]
    public async Task WaitForAsync_OnTheThreadOfAResponse_WakesWhenItChanges(string change)
    {
        await using var f = ThreadTestContext.Create();
        var bob = f.Guild.Member("bob");
        var (interaction, response) = await RespondAsync(f, f.General.Id);
        var thread = (await f.CreateThreadFromMessageAsync(response)).Id;
        var waiting = f.Discord.Interactions.WaitForAsync(
            interaction.Id,
            r =>
                change switch
                {
                    "archived" => r.Response!.StartedThread!.Metadata.Archived,
                    "member added" => r.Response!.StartedThread!.UserCount == 2,
                    _ => r.Response!.StartedThread is null,
                },
            Ct
        );
        Assert.False(waiting.IsCompleted);

        await (
            change switch
            {
                "archived" => f.ModifyAsync(thread, options => options.Archived = true),
                "member added" => f.Rest.AddGuildThreadUserAsync(thread, bob, cancellationToken: Ct),
                _ => f.Rest.DeleteChannelAsync(thread, cancellationToken: Ct),
            }
        );

        await waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    // Neither the creation of the thread nor its counters have a thread fact of their own.
    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData("created")]
    [InlineData("message sent")]
    [InlineData("message deleted")]
    [InlineData("messages bulk deleted")]
    public async Task WaitForAsync_OnTheThreadOfAResponse_WakesWhenItAppearsOrItsCountersChange(string change)
    {
        await using var f = ThreadTestContext.Create();
        var (interaction, response) = await RespondAsync(f, f.General.Id);
        ulong[] sent = [];
        if (change != "created")
        {
            await f.CreateThreadFromMessageAsync(response);
            if (change != "message sent")
            {
                sent = [(await f.SendAsync(response)).Id, (await f.SendAsync(response)).Id];
            }
        }

        var waiting = f.Discord.Interactions.WaitForAsync(
            interaction.Id,
            r =>
                change switch
                {
                    "created" => r.Response!.StartedThread is not null,
                    "message sent" => r.Response!.StartedThread!.MessageCount == 1,
                    "message deleted" => r.Response!.StartedThread!.MessageCount == 1,
                    _ => r.Response!.StartedThread!.MessageCount == 0,
                },
            Ct
        );
        Assert.False(waiting.IsCompleted);

        switch (change)
        {
            case "created":
                await f.CreateThreadFromMessageAsync(response);
                break;
            case "message sent":
                await f.SendAsync(response);
                break;
            case "message deleted":
                await f.Rest.DeleteMessageAsync(response, sent[0], cancellationToken: Ct);
                break;
            default:
                await f.Rest.DeleteMessagesAsync(response, sent, cancellationToken: Ct);
                break;
        }

        await waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    // The picture which archives a due thread wakes the waits once, itself included, and the next one wakes nobody.
    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task Picture_WhichArchivesTheThreadOfItsResponse_DoesNotWakeItselfAgain()
    {
        await using var f = ThreadTestContext.Create();
        var (interaction, response) = await RespondAsync(f, f.General.Id);
        await f.CreateThreadFromMessageAsync(response);
        f.Clock.Advance(TimeSpan.FromDays(2));

        f.Discord.State.GetInteractionOutcome(interaction.Id, out var first);
        f.Discord.State.GetInteractionOutcome(interaction.Id, out var second);

        Assert.True(first.IsCompleted);
        Assert.False(second.IsCompleted);
    }

    private static async Task<(Interaction Interaction, ulong Response)> RespondAsync(
        ThreadTestContext f,
        ulong channelId,
        MessageFlags? flags = null
    )
    {
        Interaction? received = null;
        var result = await f
            .Discord.Interactions.SlashCommand("ping", f.Alice, channelId)
            .ExecuteAsync(
                async i =>
                {
                    received = i;
                    await i.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "pong", Flags = flags }),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        return (received!, result.Response!.Id);
    }

    private static async Task<RestMessage> FirstPinAsync(ThreadTestContext f)
    {
        await foreach (var pin in f.Rest.GetChannelPinsAsync(f.General.Id).WithCancellation(Ct))
        {
            return pin.Message;
        }

        throw new InvalidOperationException("No pin.");
    }

    private static void AssertArchived(RestMessage message)
    {
        var thread = message.StartedThread;
        Assert.NotNull(thread);
        Assert.True(thread.Metadata.Archived);
    }
}
