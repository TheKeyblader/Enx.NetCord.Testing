using System.Text.Json;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <see cref="SeededMessageOptions.ReplyTo"/> and <see cref="SeededMessageOptions.MentionRepliedUser"/> (M1-06E, amendment 04M of
/// ADR 0004): the reply of another user, read back through the real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class SeedReplyTests
{
    private const string Route = "GET /channels/{channel_id}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SeededMessageOptions ReplyTo(ulong target, bool ping = true) => new() { ReplyTo = target, MentionRepliedUser = ping };

    private static async Task<JsonElement> RawMessageAsync(RestClient rest, ulong channelId, ulong messageId)
    {
        using var stream = await rest.SendRequestAsync(
            HttpMethod.Get,
            $"/channels/{channelId}/messages/{messageId}",
            cancellationToken: Ct
        );
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: Ct);
        return document.RootElement.Clone();
    }

    [Theory]
    [InlineData("text")]
    [InlineData("voice")]
    [InlineData("dm")]
    [Parity(Route)]
    public async Task Message_ReplyToOnEveryHandle_IsAReplyThatPingsTheAuthor(string kind)
    {
        await using var discord = FakeDiscord.Create();
        ulong channelId;
        ulong? guildId = null;
        ulong alice;
        ulong bob;
        Func<string, ulong, SeededMessageOptions?, ulong> send;
        if (kind == "dm")
        {
            alice = discord.Seed.User("alice");
            bob = discord.ApplicationId;
            var dm = discord.Seed.DMChannel(alice);
            (channelId, send) = (dm.Id, (content, author, options) => dm.Message(content, author, options: options));
        }
        else
        {
            var guild = discord.Seed.Guild("Test");
            (guildId, alice, bob) = (guild.Id, guild.Member("alice"), guild.Member("bob"));
            if (kind == "text")
            {
                var text = guild.TextChannel("general");
                (channelId, send) = (text.Id, (content, author, options) => text.Message(content, author, options: options));
            }
            else
            {
                var voice = guild.VoiceChannel("voice");
                (channelId, send) = (voice.Id, (content, author, options) => voice.Message(content, author, options: options));
            }
        }

        var question = send("question", alice, null);
        var reply = send("answer", bob, ReplyTo(question));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(channelId, reply, cancellationToken: Ct);
        var raw = await RawMessageAsync(rest, channelId, reply);

        Assert.Equal((MessageType.Reply, "answer"), (read.Type, read.Content));
        Assert.Equal((question, "question"), (read.ReferencedMessage!.Id, read.ReferencedMessage.Content));
        Assert.Equal([alice], read.MentionedUsers.Select(user => user.Id));

        var reference = raw.GetProperty("message_reference");
        Assert.Equal($"{question}", reference.GetProperty("message_id").GetString());
        Assert.Equal($"{channelId}", reference.GetProperty("channel_id").GetString());
        Assert.Equal(guildId?.ToString(), reference.TryGetProperty("guild_id", out var guildElement) ? guildElement.GetString() : null);
    }

    [Theory]
    [InlineData(true, "hi", new[] { "alice" })]
    [InlineData(true, "hi {bob}", new[] { "bob", "alice" })]
    [InlineData(true, "hi {alice} {bob}", new[] { "alice", "bob" })]
    [InlineData(false, "hi", new string[0])]
    [InlineData(false, "hi {bob}", new[] { "bob" })]
    [InlineData(false, "hi {alice}", new[] { "alice" })]
    [Parity(Route)]
    public async Task Message_ReplyTo_MentionsFollowTheContentThenThePing(bool ping, string content, string[] expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var question = general.Message("question", alice);
        var reply = general.Message(
            content.Replace("{alice}", $"<@{alice}>", StringComparison.Ordinal).Replace("{bob}", $"<@{bob}>", StringComparison.Ordinal),
            discord.ApplicationId,
            options: ReplyTo(question, ping)
        );
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);

        Assert.Equal(expected, read.MentionedUsers.Select(user => user.Username));
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_ReplyWithoutPing_KeepsTheRoleAndEveryoneMentionsOfTheContent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var role = guild.Role("Helpers");
        var question = general.Message("question", alice);
        var reply = general.Message($"@everyone <@&{role}>", guild.Member("bob"), options: ReplyTo(question, ping: false));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);

        Assert.Empty(read.MentionedUsers);
        Assert.Equal([role], read.MentionedRoleIds);
        Assert.True(read.MentionEveryone);
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_MentionRepliedUserWithoutReplyTo_IsAnOrdinaryMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message($"hi <@{alice}>", guild.Member("bob"), options: new() { MentionRepliedUser = false });
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.Equal(MessageType.Default, read.Type);
        Assert.Null(read.MessageReference);
        Assert.Null(read.ReferencedMessage);
        Assert.Equal([alice], read.MentionedUsers.Select(user => user.Id));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("deleted")]
    [InlineData("other-channel")]
    [InlineData("ephemeral")]
    public async Task Message_ReplyToATargetThatIsNotAMessageOfTheChannel_ThrowsAndWritesNothing(string kind)
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        ulong target;
        switch (kind)
        {
            case "unknown":
                target = 4242;
                break;
            case "deleted":
                target = general.Message("gone", alice);
                general.DeleteMessage(target);
                break;
            case "other-channel":
                target = guild.TextChannel("other").Message("elsewhere", alice);
                break;
            default:
                var result = await discord
                    .Interactions.SlashCommand("ping", alice, general.Id)
                    .ExecuteAsync(
                        i =>
                            i.SendResponseAsync(
                                InteractionCallback.Message(
                                    new InteractionMessageProperties { Content = "psst", Flags = MessageFlags.Ephemeral }
                                ),
                                cancellationToken: Ct
                            ),
                        cancellationToken: Ct
                    );
                target = result.Response!.Id;
                break;
        }

        var (calls, change) = (generator.Calls, discord.State.TakeProjection().LastChangeNumber);
        var requests = discord.Recorded.Requests.Count;

        var exception = Assert.Throws<InvalidOperationException>(() => general.Message("thanks", alice, options: ReplyTo(target)));

        Assert.Equal(
            $"Message {target} is not a message of channel {general.Id}: a reply targets an existing message of the same channel, and never an ephemeral one.",
            exception.Message
        );
        Assert.Equal((calls, change), (generator.Calls, discord.State.TakeProjection().LastChangeNumber));
        Assert.Equal(requests, discord.Recorded.Requests.Count);
    }

    [Fact]
    public async Task Message_ReplyToZero_ThrowsAndWritesNothing()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (calls, change) = (generator.Calls, discord.State.TakeProjection().LastChangeNumber);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => general.Message("thanks", alice, options: ReplyTo(0)));

        Assert.Equal("options", exception.ParamName);
        Assert.StartsWith("The message a reply targets has a nonzero ID.", exception.Message, StringComparison.Ordinal);
        Assert.Equal((calls, change), (generator.Calls, discord.State.TakeProjection().LastChangeNumber));
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_ReplyTargetDeletedAfterwards_KeepsTheTypeAndTheReferenceWithANullReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);
        var reply = general.Message("answer", guild.Member("bob"), options: ReplyTo(question));
        general.DeleteMessage(question);
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);
        var raw = await RawMessageAsync(rest, general.Id, reply);

        Assert.Equal((MessageType.Reply, question), (read.Type, read.MessageReference!.MessageId));
        Assert.Equal(JsonValueKind.Null, raw.GetProperty("referenced_message").ValueKind);
        Assert.Equal([alice], read.MentionedUsers.Select(user => user.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_ReplyBornPinned_IsAPinnedReplyWithNoSystemMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);
        var reply = general.Message("answer", alice, options: new() { ReplyTo = question, Pinned = true });
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);
        var messages = await rest.GetMessagesAsync(general.Id).ToListAsync(Ct);

        Assert.True(read.IsPinned);
        Assert.Equal(MessageType.Reply, read.Type);
        Assert.Equal([reply, question], messages.Select(message => message.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity(Route)]
    public async Task Message_ReplyOfTheBotWithComponents_KeepsBoth(bool componentsV2)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var question = general.Message("question", guild.Member("alice"));
        var reply = general.Message(
            componentsV2 ? string.Empty : "pick one",
            discord.ApplicationId,
            options: new()
            {
                ReplyTo = question,
                Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
                ComponentsV2 = componentsV2,
            }
        );
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);

        Assert.Equal(MessageType.Reply, read.Type);
        Assert.Equal(componentsV2, read.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.Single(read.Components);
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_ReplyWithAnExplicitId_IsDatedByItWhateverTheDateOfTheTarget()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);
        var older = StateTestSupport.IdAt(VirtualTimeProvider.DefaultNow - TimeSpan.FromDays(1), 1);
        general.Message("answer", alice, older, ReplyTo(question));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, older, cancellationToken: Ct);

        Assert.Equal((question, VirtualTimeProvider.DefaultNow - TimeSpan.FromDays(1)), (read.ReferencedMessage!.Id, read.CreatedAt));
    }

    // Hypothesis (UR-161): an edit without allowed mentions, of the seed or of the bot, keeps the choice of the reply.
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [Parity(Route)]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task EditOfASeededReply_KeepsItsPingChoice_WhateverBecameOfTheTarget(bool ping, bool targetDeleted, bool byTheBotsRoute)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);
        var author = byTheBotsRoute ? discord.ApplicationId : guild.Member("bob");
        var reply = general.Message("answer", author, options: ReplyTo(question, ping));
        if (targetDeleted)
        {
            general.DeleteMessage(question);
        }

        using var rest = discord.CreateRestClient();
        if (byTheBotsRoute)
        {
            await rest.ModifyMessageAsync(general.Id, reply, o => o.Content = "edited", cancellationToken: Ct);
        }
        else
        {
            general.EditMessage(reply, "edited");
        }

        var read = await rest.GetMessageAsync(general.Id, reply, cancellationToken: Ct);

        ulong[] expected = ping ? [alice] : [];
        Assert.Equal("edited", read.Content);
        Assert.Equal(expected, read.MentionedUsers.Select(user => user.Id));
    }

    // Hypothesis (UR-153): the state does not judge the author of the target, as for a reply sent through the route.
    [Fact]
    [Parity(Route)]
    public async Task Message_ReplyToOnesOwnMessage_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);
        using var rest = discord.CreateRestClient();

        var own = general.Message("bump", alice, options: ReplyTo(question));

        Assert.Equal([alice], (await rest.GetMessageAsync(general.Id, own, cancellationToken: Ct)).MentionedUsers.Select(user => user.Id));
    }

    // UR-153 (observed 2026-12-27 through the route, for the system message of a pin): the seed applies the same rule.
    [Fact]
    [Parity(Route)]
    public async Task Message_ReplyToASystemMessage_ThrowsAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);
        general.Pin(question, alice);
        using var rest = discord.CreateRestClient();
        var pinNotice = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Single(message =>
            message.Type == MessageType.MessagePinned
        );

        var change = discord.State.TakeProjection().LastChangeNumber;

        var exception = Assert.Throws<InvalidOperationException>(() => general.Message("noted", alice, options: ReplyTo(pinNotice.Id)));

        Assert.Equal($"Message {pinNotice.Id} is a system message: Discord refuses a reply to it.", exception.Message);
        Assert.Equal(change, discord.State.TakeProjection().LastChangeNumber);
    }

    [Fact]
    public async Task Message_ReplyInAGuildWithoutTheBot_IsStoredWithNoRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var question = general.Message("question", alice);

        var reply = general.Message("answer", guild.Member("bob"), options: ReplyTo(question));

        var stored = discord.State.FindMessage(general.Id, reply)!;
        Assert.Equal(question, stored.ReferencedMessage!.Id);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task Message_ReplyInAPrivateChannelWithoutTheBot_IsAReplyOfAParticipantOnly()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var carol = discord.Seed.User("carol");
        var between = discord.Seed.DMChannelBetween(alice, bob);
        var question = between.Message("question", alice);

        var reply = between.Message("answer", bob, options: ReplyTo(question));
        var (calls, change) = (generator.Calls, discord.State.TakeProjection().LastChangeNumber);
        var exception = Assert.Throws<InvalidOperationException>(() => between.Message("me too", carol, options: ReplyTo(question)));

        var stored = discord.State.FindMessage(between.Id, reply)!;
        Assert.Equal((question, between.Id), (stored.Reference!.MessageId, stored.Reference.ChannelId));
        Assert.Equal(question, stored.ReferencedMessage!.Id);
        Assert.Equal(
            $"The user is not a participant of private channel {between.Id}: the bot is not part of this channel, only its participants write, react or pin in it.",
            exception.Message
        );
        Assert.Equal((calls, change), (generator.Calls, discord.State.TakeProjection().LastChangeNumber));
        Assert.Empty(discord.Recorded.Requests);
    }

    // The example of amendment 04M.
    [Fact]
    [Parity(Route)]
    [Parity("message-content")]
    public async Task SeedReply_ToAnInteractionResponse_PingsTheBotButStaysHiddenWithoutMessageContent()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.GuildUsers }); // no MESSAGE_CONTENT
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var pong = (
            await discord
                .Interactions.SlashCommand("ping", alice, general.Id)
                .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct)
        )
            .Response!
            .Id;
        var thanks = general.Message("thanks", alice, options: new() { ReplyTo = pong });
        var quiet = general.Message("ok", alice, options: new() { ReplyTo = thanks, MentionRepliedUser = false });
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, thanks, cancellationToken: Ct);

        Assert.Equal((MessageType.Reply, pong, ""), (read.Type, read.ReferencedMessage!.Id, read.Content)); // pinged, yet hidden
        Assert.Contains(read.MentionedUsers, user => user.Id == discord.ApplicationId);
        Assert.Empty((await rest.GetMessageAsync(general.Id, quiet, cancellationToken: Ct)).MentionedUsers);
    }
}
