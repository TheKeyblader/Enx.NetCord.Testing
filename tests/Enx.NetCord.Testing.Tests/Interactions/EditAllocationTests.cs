using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// M4-REST-01I: an edit allocates every ID it needs (its new files, then the media of its components) before it writes anything, on each of the
/// paths that edit a message. A generator that fails halfway leaves the message as it was and dispatches nothing.
/// </summary>
public sealed class EditAllocationTests
{
    /// <summary>What <see cref="Rewrite"/> allocates: its file, the item of its gallery and its file component.</summary>
    private const int AllocatedIds = 3;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, int> Failures =>
        new MatrixTheoryData<string, int>(
            ["channel", "webhook", "update", "original", "followup", "deferred"],
            Enumerable.Range(0, AllocatedIds)
        );

    [Theory]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("callback:7")]
    [MemberData(nameof(Failures))]
    public async Task Edit_GeneratorFails_LeavesTheMessageAsItWas(string path, int allocatedBeforeTheFailure)
    {
        var ids = new FailingGenerator();
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();
        var judged = false;

        await OnEditOf(path, JudgeAsync);

        Assert.True(judged);

        async Task JudgeAsync(ulong messageId, Func<Task> edit)
        {
            var before = await ReadAsync(messageId);
            Drain(subscription);

            ids.Remaining = allocatedBeforeTheFailure;
            await Assert.ThrowsAnyAsync<InvalidOperationException>(edit);
            Assert.Equal(0, ids.Remaining);
            ids.Remaining = null;

            Assert.Empty(Drain(subscription));
            Assert.Equal(before.GetRawText(), (await ReadAsync(messageId)).GetRawText());

            // Nothing is left of the failed attempt: the same edit passes, a callback 7 still being the first response.
            await edit();
            Assert.IsType<MessageEdited>(Assert.Single(Drain(subscription)));
            AssertRewritten(await ReadAsync(messageId));
            judged = true;
        }

        async Task<JsonElement> ReadAsync(ulong messageId)
        {
            await rest.GetMessageAsync(general.Id, messageId, cancellationToken: Ct);
            return discord.Recorded.Requests[^1].ResponseBody!.Value;
        }

        async Task OnEditOf(string name, Func<ulong, Func<Task>, Task> judge)
        {
            var ping = discord.Interactions.SlashCommand("ping", alice, general.Id);
            switch (name)
            {
                case "channel":
                {
                    var sent = await rest.SendMessageAsync(general.Id, Panel<MessageProperties>(), cancellationToken: Ct);
                    await judge(sent.Id, () => rest.ModifyMessageAsync(general.Id, sent.Id, Rewrite, cancellationToken: Ct));
                    break;
                }

                case "webhook":
                {
                    var hook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
                    var sent = await rest.ExecuteWebhookAsync(
                        hook.Id,
                        hook.Token!,
                        Panel<WebhookMessageProperties>(),
                        wait: true,
                        cancellationToken: Ct
                    );
                    await judge(sent!.Id, () =>
                        rest.ModifyWebhookMessageAsync(hook.Id, hook.Token!, sent.Id, Rewrite, cancellationToken: Ct)
                    );
                    break;
                }

                case "update":
                {
                    var sent = await rest.SendMessageAsync(general.Id, Panel<MessageProperties>(), cancellationToken: Ct);
                    var result = await discord
                        .Interactions.Button("go", alice, sent.Id)
                        .ExecuteAsync(
                            i =>
                                judge(sent.Id, () =>
                                    i.SendResponseAsync(InteractionCallback.ModifyMessage(Rewrite), cancellationToken: Ct)
                                ),
                            cancellationToken: Ct
                        );
                    Assert.Empty(result.RejectedCallbacks);
                    break;
                }

                case "original":
                    await ping.ExecuteAsync(
                        async i =>
                        {
                            var callback = InteractionCallback.Message(Panel<InteractionMessageProperties>());
                            await i.SendResponseAsync(callback, cancellationToken: Ct);
                            var response = await i.GetResponseAsync(cancellationToken: Ct);
                            await judge(response.Id, () => i.ModifyResponseAsync(Rewrite, cancellationToken: Ct));
                        },
                        cancellationToken: Ct
                    );
                    break;

                case "followup":
                    await ping.ExecuteAsync(
                        async i =>
                        {
                            await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                            var sent = await i.SendFollowupMessageAsync(Panel<InteractionMessageProperties>(), cancellationToken: Ct);
                            await judge(sent.Id, () => i.ModifyFollowupMessageAsync(sent.Id, Rewrite, cancellationToken: Ct));
                        },
                        cancellationToken: Ct
                    );
                    break;

                // The first followup completes the loading response: it is an edit.
                case "deferred":
                    await ping.ExecuteAsync(
                        async i =>
                        {
                            await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                            var loading = await i.GetResponseAsync(cancellationToken: Ct);
                            await judge(loading.Id, () =>
                                i.SendFollowupMessageAsync(
                                    new InteractionMessageProperties
                                    {
                                        Attachments = [NewFile()],
                                        Components = Layout(),
                                        Flags = MessageFlags.IsComponentsV2,
                                    },
                                    cancellationToken: Ct
                                )
                            );
                        },
                        cancellationToken: Ct
                    );
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(name), name, null);
            }
        }
    }

    // A message with something to lose in each field an edit writes.
    private static T Panel<T>()
        where T : IMessageProperties, new() =>
        new()
        {
            Content = "panel",
            Embeds = [new EmbedProperties { Title = "embed" }],
            Attachments = [new AttachmentProperties("old.txt", new MemoryStream([1]))],
            Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
        };

    private static void Rewrite(MessageOptions message)
    {
        message.Content = string.Empty;
        message.Embeds = [];
        message.Attachments = [NewFile()];
        message.Components = Layout();
        message.Flags = MessageFlags.IsComponentsV2;
    }

    private static AttachmentProperties NewFile() => new("new.txt", new MemoryStream([1, 2]));

    private static IMessageComponentProperties[] Layout() =>
        [new MediaGalleryProperties([new("https://example.com/a.png")]), new FileDisplayProperties("attachment://new.txt")];

    private static void AssertRewritten(JsonElement message)
    {
        Assert.Equal((string.Empty, 0), (message.GetProperty("content").GetString(), message.GetProperty("embeds").GetArrayLength()));
        var attachment = Assert.Single(message.GetProperty("attachments").EnumerateArray());
        Assert.Equal("new.txt", attachment.GetProperty("filename").GetString());

        var components = message.GetProperty("components");
        var picture = components[0].GetProperty("items")[0].GetProperty("media");
        var file = components[1].GetProperty("file");
        Assert.Equal(attachment.GetProperty("id").GetString(), file.GetProperty("attachment_id").GetString());

        // The file first, then the media in document order.
        ulong[] allocated = [IdOf(attachment), IdOf(picture), IdOf(file)];
        Assert.Equal(allocated.Order(), allocated);
    }

    private static ulong IdOf(JsonElement element) =>
        ulong.Parse(element.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture);

    private static List<StateChange> Drain(ChangeSubscription subscription)
    {
        var changes = new List<StateChange>();
        while (subscription.Reader.TryRead(out var change))
        {
            changes.Add(change);
        }

        return changes;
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
