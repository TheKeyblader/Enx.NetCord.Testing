using System.Collections.Concurrent;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03A: <c>MESSAGE_CREATE</c>, <c>MESSAGE_UPDATE</c>, <c>MESSAGE_DELETE</c> and <c>MESSAGE_DELETE_BULK</c> translated from the facts of the
/// state, received by the real NetCord <see cref="GatewayClient"/>; ephemeral messages go to the bot without guild under
/// <c>DIRECT_MESSAGES</c> (ADR 0007, amendment 07B, § 2; UR-044). <c>MESSAGE_CONTENT</c> has its own tests (<see cref="MessageContentTests"/>).
/// </summary>
public sealed class MessageDispatchTests
{
    // Explicit guild IDs whose millisecond decides the shard: (id >> 22) % 2.
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private const GatewayIntents GuildMessages = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConcurrentQueue<Message> Collect(GatewayClient client, bool updates = false)
    {
        var messages = new ConcurrentQueue<Message>();
        if (updates)
        {
            client.MessageUpdate += message =>
            {
                messages.Enqueue(message);
                return default;
            };
        }
        else
        {
            client.MessageCreate += message =>
            {
                messages.Enqueue(message);
                return default;
            };
        }

        return messages;
    }

    [Fact, Parity("MESSAGE_CREATE")]
    public async Task SendMessage_GuildChannel_MessageCreateCarriesGuildAuthorMemberAndMentions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var created = Collect(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var sent = await client.Rest.SendMessageAsync(general.Id, $"hello <@{alice}>", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal(sent.Id, message.Id);
        Assert.Equal($"hello <@{alice}>", message.Content);
        Assert.Equal(guild.Id, message.GuildId);
        Assert.Same(client.Cache.Guilds[guild.Id], message.Guild);
        Assert.Equal(general.Id, message.Channel!.Id);
        var author = Assert.IsType<GuildUser>(message.Author);
        Assert.Equal((discord.ApplicationId, guild.Id), (author.Id, author.GuildId));
        var mentioned = Assert.IsType<GuildUser>(Assert.Single(message.MentionedUsers));
        Assert.Equal(alice, mentioned.Id);
    }

    [Fact, Parity("MESSAGE_CREATE")]
    public async Task SendMessage_EnforcedNonceSentTwice_OneMessageCreate()
    {
        // Discord returns the first message (observed, UR-129); that it dispatches nothing for the duplicate is a hypothesis.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var created = Collect(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var first = await client.Rest.SendMessageAsync(general.Id, new() { Content = "a", Nonce = 456 }, cancellationToken: Ct);
        await client.Rest.SendMessageAsync(general.Id, new() { Content = "b", Nonce = "456" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal((first.Id, "a", "456"), (message.Id, message.Content, message.Nonce));
    }

    [Fact, Parity("MESSAGE_CREATE")]
    public async Task SeedMessage_RawShape_HasTheExtraFieldsWithPartialMembers()
    {
        // gateway-events.mdx, « Message Create Extra Fields »: guild_id, member (partial: no user), mentions with a partial member.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var outsider = discord.Seed.User("outsider");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        var id = general.Message($"hi <@{discord.ApplicationId}> and <@{outsider}>", alice);
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        Assert.Equal(Id(id), d.GetProperty("id").GetString());
        Assert.Equal(Id(guild.Id), d.GetProperty("guild_id").GetString());
        Assert.Equal(Id(alice), d.GetProperty("author").GetProperty("id").GetString());
        var member = d.GetProperty("member");
        Assert.False(member.TryGetProperty("user", out _));
        Assert.Equal(
            [
                "nick",
                "avatar",
                "banner",
                "roles",
                "joined_at",
                "premium_since",
                "deaf",
                "mute",
                "flags",
                "pending",
                "communication_disabled_until",
            ],
            Names(member)
        );
        var mentions = d.GetProperty("mentions").EnumerateArray().ToArray();
        Assert.Equal([Id(discord.ApplicationId), Id(outsider)], mentions.Select(m => m.GetProperty("id").GetString()));
        Assert.False(mentions[0].GetProperty("member").TryGetProperty("user", out _));
        Assert.False(mentions[1].TryGetProperty("member", out _)); // not a member of the guild
        Assert.False(d.GetProperty("tts").GetBoolean());
    }

    [Fact, Parity("MESSAGE_CREATE")]
    public async Task SendReply_RawShape_ReferencedMessageNamesItsAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question?", alice);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        await discord
            .CreateRestClient()
            .SendMessageAsync(
                general.Id,
                new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(question) },
                cancellationToken: Ct
            );
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        Assert.Equal(Id(alice), d.GetProperty("referenced_message").GetProperty("author").GetProperty("id").GetString());
        Assert.Equal(Id(alice), Assert.Single(d.GetProperty("mentions").EnumerateArray()).GetProperty("id").GetString()); // the replied-to author
    }

    [Fact, Parity("MESSAGE_UPDATE")]
    public async Task ModifyMessage_MessageUpdateIsTheCompleteMessage()
    {
        // UR-017 (observed): MESSAGE_UPDATE carries the complete message.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var updated = Collect(client, updates: true);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sent = await client.Rest.SendMessageAsync(general.Id, "first", cancellationToken: Ct);

        await client.Rest.ModifyMessageAsync(general.Id, sent.Id, m => m.Content = "second", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(updated);
        Assert.Equal((sent.Id, "second"), (message.Id, message.Content));
        Assert.NotNull(message.EditedAt);
        Assert.Equal(discord.ApplicationId, message.Author.Id);
        Assert.Equal(guild.Id, message.GuildId);
    }

    [Fact, Parity("MESSAGE_UPDATE")]
    public async Task ModifyMessage_RawShape_TtsIsAlwaysFalse()
    {
        // gateway-events.mdx: "The value for tts will always be false in message updates".
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Content = "loud", Tts = true }, cancellationToken: Ct);
        Assert.True(sent.IsTts);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        await rest.ModifyMessageAsync(general.Id, sent.Id, m => m.Content = "quiet", cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_UPDATE");

        Assert.False(d.GetProperty("tts").GetBoolean());
        Assert.Equal("quiet", d.GetProperty("content").GetString());
        Assert.Equal(Id(guild.Id), d.GetProperty("guild_id").GetString());
        Assert.True(d.TryGetProperty("member", out _));
    }

    [Fact, Parity("MESSAGE_UPDATE")]
    public async Task ModifyWebhookMessage_MessageUpdateKeepsTheWebhookAuthorWithoutMember()
    {
        // gateway-events.mdx, « Message Create Extra Fields »: member is « Missing for […] messages from webhooks ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var updated = Collect(client, updates: true);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await client.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "first", Username = "Robin" },
            wait: true,
            cancellationToken: Ct
        );

        await client.Rest.ModifyWebhookMessageAsync(webhook.Id, webhook.Token, sent!.Id, m => m.Content = "second", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(updated);
        Assert.Equal((sent.Id, "second", guild.Id), (message.Id, message.Content, message.GuildId!.Value));
        Assert.Equal((webhook.Id, discord.ApplicationId), (message.WebhookId, message.ApplicationId));
        Assert.Equal((webhook.Id, "Robin"), (message.Author.Id, message.Author.Username));
        Assert.IsNotType<GuildUser>(message.Author);
        var frame = Assert.Single(discord.Recorded.GatewayFrames, f => f.EventName == "MESSAGE_UPDATE");
        Assert.False(frame.Data!.Value.TryGetProperty("member", out _));
    }

    [Fact, Parity("MESSAGE_UPDATE"), Parity("CHANNEL_PINS_UPDATE")]
    public async Task PinMessage_MessageUpdateShowsThePinAndChannelPinsUpdateFollowsTheFacts()
    {
        // UR-017: the pin produces MESSAGE_UPDATE (pinned) and CHANNEL_PINS_UPDATE; their order is asserted in PinDispatchTests.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var rules = general.Message("rules", guild.Member("alice"));
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var updated = Collect(client, updates: true);
        var pins = 0;
        client.ChannelPinsUpdate += _ =>
        {
            Interlocked.Increment(ref pins);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.PinMessageAsync(general.Id, rules, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(updated);
        Assert.Equal(rules, message.Id);
        Assert.True(message.IsPinned);
        Assert.Equal(1, Volatile.Read(ref pins));
    }

    [Fact, Parity("MESSAGE_DELETE")]
    public async Task DeleteMessage_GuildChannel_MessageDeleteIsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var deleted = new ConcurrentQueue<MessageDeleteEventArgs>();
        client.MessageDelete += args =>
        {
            deleted.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sent = await client.Rest.SendMessageAsync(general.Id, "oops", cancellationToken: Ct);

        await client.Rest.DeleteMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(deleted);
        Assert.Equal((sent.Id, general.Id, guild.Id), (args.MessageId, args.ChannelId, args.GuildId!.Value));
    }

    [Fact, Parity("MESSAGE_DELETE_BULK")]
    public async Task DeleteMessages_GuildChannel_MessageDeleteBulkListsTheDeletedIds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var a = general.Message("a", alice);
        var b = general.Message("b", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var deleted = new ConcurrentQueue<MessageDeleteBulkEventArgs>();
        client.MessageDeleteBulk += args =>
        {
            deleted.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.DeleteMessagesAsync(general.Id, [a, b], cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(deleted);
        Assert.Equal([a, b], args.MessageIds);
        Assert.Equal((general.Id, guild.Id), (args.ChannelId, args.GuildId!.Value));
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("intents-filter")]
    public async Task GuildMessage_WithoutGuildMessages_IsNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.DirectMessages });
        var created = Collect(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var start = client.SequenceNumber;

        var id = general.Message("hello", alice);
        general.Message("again", alice);
        await client.Rest.DeleteMessageAsync(general.Id, id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(created);
        Assert.Equal(start, client.SequenceNumber);
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("MESSAGE_DELETE"), Parity("intents-filter")]
    public async Task DmMessage_ReceivedUnderDirectMessagesOnly()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var guildOnly = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        using var direct = discord.CreateGatewayClient(new() { Intents = GatewayIntents.DirectMessages | GatewayIntents.MessageContent });
        var guildReceived = Collect(guildOnly);
        var directReceived = Collect(direct);
        var deleted = new ConcurrentQueue<MessageDeleteEventArgs>();
        direct.MessageDelete += args =>
        {
            deleted.Enqueue(args);
            return default;
        };
        await guildOnly.StartAsync(cancellationToken: Ct);
        await direct.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(guildOnly, Ct);
        await discord.Gateway.WaitForReadyAsync(direct, Ct);

        var id = dm.Message("psst", alice);
        var mine = await direct.Rest.SendMessageAsync(dm.Id, "hi", cancellationToken: Ct);
        await direct.Rest.DeleteMessageAsync(dm.Id, mine.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(guildReceived);
        Assert.Equal([id, mine.Id], directReceived.Select(m => m.Id));
        var first = directReceived.First();
        Assert.Null(first.GuildId);
        Assert.IsNotType<GuildUser>(first.Author);
        Assert.Equal(alice, first.Author.Id);
        var args = Assert.Single(deleted);
        Assert.Null(args.GuildId);
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("MESSAGE_UPDATE"), Parity("MESSAGE_DELETE"), Parity("rule:ephemeral")]
    public async Task EphemeralResponse_CreateEditDelete_ReachTheBotWithoutGuild()
    {
        // ADR 0007, amendment 07B, § 2 (UR-044): an ephemeral message goes to the bot under DIRECT_MESSAGES, without guild_id or member.
        // Documented for CREATE/UPDATE; MESSAGE_DELETE of an ephemeral and shard 0 are hypotheses, to be confirmed (UR-044).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.DirectMessages);

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    );
                    await i.ModifyResponseAsync(m => m.Content = "still secret", cancellationToken: Ct);
                    await i.DeleteResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        var created = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");
        var updated = await ReceiveDispatchAsync(connection, "MESSAGE_UPDATE");
        var deleted = await ReceiveDispatchAsync(connection, "MESSAGE_DELETE");

        foreach (var d in new[] { created, updated })
        {
            Assert.False(d.TryGetProperty("guild_id", out _));
            Assert.False(d.TryGetProperty("member", out _));
            Assert.Equal(64, d.GetProperty("flags").GetInt32() & 64);
            Assert.Equal(Id(general.Id), d.GetProperty("channel_id").GetString());
        }

        Assert.Equal("secret", created.GetProperty("content").GetString());
        Assert.Equal("still secret", updated.GetProperty("content").GetString());
        Assert.Equal(["id", "channel_id"], Names(deleted));
        Assert.Equal(created.GetProperty("id").GetString(), deleted.GetProperty("id").GetString());
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("intents-filter"), Parity("rule:ephemeral")]
    public async Task EphemeralResponse_WithGuildMessagesOnly_IsNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var created = Collect(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("public"), cancellationToken: Ct), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal("public", Assert.Single(created).Content);
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("shard-routing")]
    public async Task Messages_ShardedClient_GuildOnItsShardEphemeralAndDmOnShardZero()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Odd", id: OddGuildId);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var sharded = discord.CreateShardedGatewayClient(
            new() { TotalShardCount = 2, IntentsFactory = _ => GuildMessages | GatewayIntents.DirectMessages }
        );
        var received = new ConcurrentQueue<(int Shard, string Content)>();
        sharded.MessageCreate += (shard, message) =>
        {
            received.Enqueue((shard.Shard!.Value.Id, message.Content));
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        general.Message("guild", alice);
        dm.Message("dm", alice);
        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "ephemeral", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(0, "dm"), (0, "ephemeral"), (1, "guild")], received.Order());
    }
}
