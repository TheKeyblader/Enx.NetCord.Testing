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
    public async Task AddReaction_CustomEmoji_RawShapeHasThePartialEmoji()
    {
        // The bot receives its own reaction: hypothesis, to be confirmed (UR-089).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("vote", guild.Member("alice"));
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessageReactions);

        await discord
            .CreateRestClient()
            .AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", CustomEmojiId), cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_REACTION_ADD");

        Assert.Equal(
            ["user_id", "channel_id", "message_id", "guild_id", "member", "emoji", "message_author_id", "burst", "burst_colors", "type"],
            Names(d)
        );
        Assert.Equal(["id", "name"], Names(d.GetProperty("emoji")));
        Assert.Equal(Id(CustomEmojiId), d.GetProperty("emoji").GetProperty("id").GetString());
        Assert.Equal("wave", d.GetProperty("emoji").GetProperty("name").GetString());
        Assert.Equal(Id(discord.ApplicationId), d.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
    }

    [Fact, Parity("MESSAGE_REACTION_REMOVE"), Parity("MESSAGE_REACTION_REMOVE_ALL"), Parity("MESSAGE_REACTION_REMOVE_EMOJI")]
    public async Task RemoveReactions_GuildChannel_RemoveRemoveEmojiAndRemoveAllAreReceived()
    {
        // The removal of the bot's own reaction reaches its session: hypothesis, to be confirmed (UR-089).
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
