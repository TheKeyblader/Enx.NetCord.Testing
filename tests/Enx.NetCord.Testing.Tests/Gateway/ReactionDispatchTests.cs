using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03A: <c>MESSAGE_REACTION_ADD</c>, <c>_REMOVE</c>, <c>_REMOVE_ALL</c> and <c>_REMOVE_EMOJI</c> translated from the reaction facts of the
/// state, received by the real NetCord <see cref="GatewayClient"/>, under <c>GUILD_MESSAGE_REACTIONS</c> or <c>DIRECT_MESSAGE_REACTIONS</c>.
/// </summary>
public sealed class ReactionDispatchTests
{
    private const ulong CustomEmojiId = 123_456_789_012_345_678;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("MESSAGE_REACTION_ADD")]
    public async Task SeedReaction_GuildMember_MessageReactionAddCarriesTheMemberAndTheAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var message = general.Message("vote", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageReactions });
        var added = new ConcurrentQueue<MessageReactionAddEventArgs>();
        client.MessageReactionAdd += args =>
        {
            added.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.Reaction(message, "👍", bob);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(added);
        Assert.Equal((bob, general.Id, message, guild.Id), (args.UserId, args.ChannelId, args.MessageId, args.GuildId!.Value));
        Assert.Equal(alice, args.MessageAuthorId);
        Assert.Equal("👍", args.Emoji.Name);
        Assert.Null(args.Emoji.Id);
        Assert.False(args.Burst);
        Assert.Equal(ReactionType.Normal, args.Type);
        Assert.Equal((bob, guild.Id, "bob"), (args.User!.Id, args.User.GuildId, args.User.Username));
    }

    [Fact, Parity("MESSAGE_REACTION_ADD")]
    public async Task Reactions_NormalThenSuper_BurstColorsIsNullForTheNormalOne()
    {
        // UR-089 (observed 2026-12-27): burst_colors is absent from a normal reaction, the bot's own included, so NetCord reads null. The colors
        // of a super reaction are not modeled: the list is there, empty.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("vote", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageReactions });
        var added = new ConcurrentQueue<MessageReactionAddEventArgs>();
        client.MessageReactionAdd += args =>
        {
            added.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.AddMessageReactionAsync(general.Id, message, "👍", cancellationToken: Ct);
        general.Reaction(message, "👍", alice, burst: true);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Collection(
            added,
            own =>
            {
                Assert.Equal((discord.ApplicationId, false, ReactionType.Normal), (own.UserId, own.Burst, own.Type));
                Assert.Null(own.BurstColors);
            },
            super =>
            {
                Assert.Equal((alice, true, ReactionType.Burst), (super.UserId, super.Burst, super.Type));
                Assert.Empty(super.BurstColors!);
            }
        );
    }

    [Fact, Parity("MESSAGE_REACTION_ADD")]
    public async Task Reactions_WebhookMessageThenOthers_OnlyTheWebhookOneHasNoMessageAuthor()
    {
        // A webhook is no user: message_author_id, optional in the docs, is omitted for its message (hypothesis, to be confirmed, UR-187). The
        // response to an interaction also has a webhook_id, but the bot is its author.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageReactions });
        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var hooked = await client.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "vote" },
            wait: true,
            cancellationToken: Ct
        );
        var ordinary = general.Message("vote", alice);
        var response = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);
        var added = new ConcurrentQueue<MessageReactionAddEventArgs>();
        client.MessageReactionAdd += args =>
        {
            added.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.Reaction(hooked!.Id, "👍", alice);
        general.Reaction(ordinary, "👍", alice);
        general.Reaction(response.Response!.Id, "👍", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [(hooked.Id, null), (ordinary, alice), (response.Response.Id, discord.ApplicationId)],
            added.Select(args => (args.MessageId, args.MessageAuthorId))
        );
        var frames = discord.Recorded.GatewayFrames.Where(f => f.EventName == "MESSAGE_REACTION_ADD");
        Assert.Equal([false, true, true], frames.Select(f => f.Data!.Value.TryGetProperty("message_author_id", out _)));
    }

    [Fact, Parity("MESSAGE_REACTION_ADD")]
    public async Task AddReaction_CustomEmoji_RawShapeHasThePartialEmoji()
    {
        // The bot receives its own reaction, with member and message_author_id, without burst_colors (observed on 2026-12-27, UR-089).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Emoji("wave", id: CustomEmojiId);
        var general = guild.TextChannel("general");
        var message = general.Message("vote", guild.Member("alice"));
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessageReactions);

        await discord
            .CreateRestClient()
            .AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", CustomEmojiId), cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_REACTION_ADD");

        Assert.Equal(
            ["user_id", "channel_id", "message_id", "guild_id", "member", "emoji", "message_author_id", "burst", "type"],
            Names(d)
        );
        Assert.Equal(["id", "name"], Names(d.GetProperty("emoji")));
        Assert.Equal(Id(CustomEmojiId), d.GetProperty("emoji").GetProperty("id").GetString());
        Assert.Equal("wave", d.GetProperty("emoji").GetProperty("name").GetString());
        Assert.Equal(Id(discord.ApplicationId), d.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
    }

    [Theory, Parity("MESSAGE_REACTION_ADD"), Parity("MESSAGE_REACTION_REMOVE"), Parity("MESSAGE_REACTION_REMOVE_EMOJI")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reactions_CustomEmoji_RawShapeHasAnimatedOnlyForAnAnimatedEmoji(bool animated)
    {
        // « animated will be returned for animated emoji » in the three events (emoji.mdx, « Custom Emoji Examples »). Its omission for a still
        // emoji, and the real name whatever the route names, are hypotheses, to be confirmed (UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Emoji("wave", id: CustomEmojiId, options: new() { Animated = animated });
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("vote", alice);
        using var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessageReactions);
        var otherName = new ReactionEmojiProperties("other", CustomEmojiId);

        await rest.AddMessageReactionAsync(general.Id, message, otherName, cancellationToken: Ct);
        var added = await ReceiveDispatchAsync(connection, "MESSAGE_REACTION_ADD");
        await rest.DeleteCurrentUserMessageReactionAsync(general.Id, message, otherName, cancellationToken: Ct);
        var removed = await ReceiveDispatchAsync(connection, "MESSAGE_REACTION_REMOVE");
        general.Reaction(message, $"other:{CustomEmojiId}", alice);
        await rest.DeleteAllMessageReactionsForEmojiAsync(general.Id, message, otherName, cancellationToken: Ct);
        var cleared = await ReceiveDispatchAsync(connection, "MESSAGE_REACTION_REMOVE_EMOJI");

        var expected = animated
            ? $$"""{"id":"{{CustomEmojiId}}","name":"wave","animated":true}"""
            : $$"""{"id":"{{CustomEmojiId}}","name":"wave"}""";
        Assert.All([added, removed, cleared], d => Assert.Equal(expected, d.GetProperty("emoji").GetRawText()));
    }

    [Fact, Parity("MESSAGE_REACTION_ADD"), Parity("MESSAGE_REACTION_REMOVE"), Parity("MESSAGE_REACTION_REMOVE_EMOJI")]
    public async Task Reactions_AnimatedAndStillEmojis_NetCordReadsAnimated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var party = guild.Emoji("party", options: new() { Animated = true });
        var wave = guild.Emoji("wave");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var message = general.Message("vote", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageReactions });
        var events = new ConcurrentQueue<(string Event, ulong? Id, string? Name, bool Animated)>();
        client.MessageReactionAdd += args =>
        {
            events.Enqueue(("add", args.Emoji.Id, args.Emoji.Name, args.Emoji.Animated));
            return default;
        };
        client.MessageReactionRemove += args =>
        {
            events.Enqueue(("remove", args.Emoji.Id, args.Emoji.Name, args.Emoji.Animated));
            return default;
        };
        client.MessageReactionRemoveEmoji += args =>
        {
            events.Enqueue(("clear", args.Emoji.Id, args.Emoji.Name, args.Emoji.Animated));
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        foreach (var (name, id) in new[] { ("party", party), ("wave", wave) })
        {
            general.Reaction(message, $"{name}:{id}", alice);
            general.Reaction(message, $"{name}:{id}", bob);
            general.RemoveReaction(message, $"{name}:{id}", alice);
            await client.Rest.DeleteAllMessageReactionsForEmojiAsync(
                general.Id,
                message,
                new ReactionEmojiProperties(name, id),
                cancellationToken: Ct
            );
        }

        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [
                ("add", party, "party", true),
                ("add", party, "party", true),
                ("remove", party, "party", true),
                ("clear", party, "party", true),
                ("add", wave, "wave", false),
                ("add", wave, "wave", false),
                ("remove", wave, "wave", false),
                ("clear", wave, "wave", false),
            ],
            events
        );
    }

    [Theory, Parity("MESSAGE_REACTION_ADD"), Parity("MESSAGE_REACTION_REMOVE"), Parity("MESSAGE_REACTION_REMOVE_EMOJI")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reactions_DeletedEmoji_NameIsNullInAddAndRemoveButKeptInRemoveEmoji(bool ofTheGuild)
    {
        // « name may be null when custom emoji data is not available (for example, if it was deleted from the guild) » in _ADD and _REMOVE
        // (emoji.mdx, « Custom Emoji Examples »), _REMOVE_EMOJI not being named: always null in the first two, kept in the third, and animated
        // kept in all, are hypotheses, to be confirmed (UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var emoji = ofTheGuild
            ? guild.Emoji("party", options: new() { Animated = true })
            : discord.Seed.ApplicationEmoji("party", options: new() { Animated = true });
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("vote", alice);
        general.Reaction(message, $"party:{emoji}", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageReactions });
        var events = new ConcurrentQueue<(string Event, ulong? Id, string? Name, bool Animated)>();
        client.MessageReactionAdd += args =>
        {
            events.Enqueue(("add", args.Emoji.Id, args.Emoji.Name, args.Emoji.Animated));
            return default;
        };
        client.MessageReactionRemove += args =>
        {
            events.Enqueue(("remove", args.Emoji.Id, args.Emoji.Name, args.Emoji.Animated));
            return default;
        };
        client.MessageReactionRemoveEmoji += args =>
        {
            events.Enqueue(("clear", args.Emoji.Id, args.Emoji.Name, args.Emoji.Animated));
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        if (ofTheGuild)
        {
            await client.Rest.DeleteGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct);
        }
        else
        {
            await client.Rest.DeleteApplicationEmojiAsync(discord.ApplicationId, emoji, cancellationToken: Ct);
        }

        var named = new ReactionEmojiProperties("party", emoji);
        await client.Rest.AddMessageReactionAsync(general.Id, message, named, cancellationToken: Ct);
        await client.Rest.DeleteCurrentUserMessageReactionAsync(general.Id, message, named, cancellationToken: Ct);
        await client.Rest.DeleteAllMessageReactionsForEmojiAsync(general.Id, message, named, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([("add", emoji, null, true), ("remove", emoji, null, true), ("clear", emoji, "party", true)], events);
    }

    [Fact, Parity("MESSAGE_REACTION_ADD"), Parity("MESSAGE_REACTION_REMOVE")]
    public async Task Reactions_DeletedEmoji_RawShapeWritesTheNullName()
    {
        // The second example of « Custom Emoji Examples » (emoji.mdx): { "id": "…", "name": null }.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Emoji("wave", id: CustomEmojiId);
        var general = guild.TextChannel("general");
        var message = general.Message("vote", guild.Member("alice"));
        general.Reaction(message, $"wave:{CustomEmojiId}", guild.Member("bob"));
        using var rest = discord.CreateRestClient();
        await rest.DeleteGuildEmojiAsync(guild.Id, CustomEmojiId, cancellationToken: Ct);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessageReactions);
        var named = new ReactionEmojiProperties("wave", CustomEmojiId);

        await rest.AddMessageReactionAsync(general.Id, message, named, cancellationToken: Ct);
        var added = await ReceiveDispatchAsync(connection, "MESSAGE_REACTION_ADD");
        await rest.DeleteCurrentUserMessageReactionAsync(general.Id, message, named, cancellationToken: Ct);
        var removed = await ReceiveDispatchAsync(connection, "MESSAGE_REACTION_REMOVE");

        Assert.All([added, removed], d =>
            Assert.Equal($$"""{"id":"{{CustomEmojiId}}","name":null}""", d.GetProperty("emoji").GetRawText())
        );
    }

    [Fact, Parity("MESSAGE_REACTION_REMOVE"), Parity("MESSAGE_REACTION_REMOVE_ALL"), Parity("MESSAGE_REACTION_REMOVE_EMOJI")]
    public async Task RemoveReactions_GuildChannel_RemoveRemoveEmojiAndRemoveAllAreReceived()
    {
        // The removal of the bot's own reaction reaches its session (observed on 2026-12-27, UR-089).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("vote", alice);
        general.Reaction(message, "👍", alice);
        general.Reaction(message, "🔥", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessageReactions });
        var events = new ConcurrentQueue<string>();
        client.MessageReactionRemove += args =>
        {
            events.Enqueue($"remove {args.UserId} {args.Emoji.Name} {args.GuildId}");
            return default;
        };
        client.MessageReactionRemoveEmoji += args =>
        {
            events.Enqueue($"emoji {args.MessageId} {args.Emoji.Name} {args.GuildId}");
            return default;
        };
        client.MessageReactionRemoveAll += args =>
        {
            events.Enqueue($"all {args.MessageId} {args.GuildId}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.AddMessageReactionAsync(general.Id, message, "👍", cancellationToken: Ct);
        await client.Rest.DeleteCurrentUserMessageReactionAsync(general.Id, message, "👍", cancellationToken: Ct);
        await client.Rest.DeleteAllMessageReactionsForEmojiAsync(general.Id, message, "👍", cancellationToken: Ct);
        await client.Rest.DeleteAllMessageReactionsAsync(general.Id, message, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [$"remove {discord.ApplicationId} 👍 {guild.Id}", $"emoji {message} 👍 {guild.Id}", $"all {message} {guild.Id}"],
            events
        );
    }

    [Fact, Parity("MESSAGE_REACTION_ADD"), Parity("intents-filter")]
    public async Task Reactions_GuildAndDm_FollowTheirOwnIntent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var dm = discord.Seed.DMChannel(alice);
        var inGuild = general.Message("guild", alice);
        var inDm = dm.Message("dm", alice);
        using var guildReactions = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessageReactions });
        using var dmReactions = discord.CreateGatewayClient(new() { Intents = GatewayIntents.DirectMessageReactions });
        var received = new ConcurrentQueue<(string Client, ulong MessageId, ulong? GuildId)>();
        guildReactions.MessageReactionAdd += args =>
        {
            received.Enqueue(("guild", args.MessageId, args.GuildId));
            return default;
        };
        dmReactions.MessageReactionAdd += args =>
        {
            received.Enqueue(("dm", args.MessageId, args.GuildId));
            return default;
        };
        await guildReactions.StartAsync(cancellationToken: Ct);
        await dmReactions.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(guildReactions, Ct);
        await discord.Gateway.WaitForReadyAsync(dmReactions, Ct);

        general.Reaction(inGuild, "👍", alice);
        dm.Reaction(inDm, "👍", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([("dm", inDm, null), ("guild", inGuild, guild.Id)], received.OrderBy(r => r.Client));
    }
}
