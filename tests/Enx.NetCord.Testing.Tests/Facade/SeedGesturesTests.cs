using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <c>Typing</c>, <c>EditMessage</c>, <c>DeleteMessage</c> and <c>RemoveReaction</c> on the seeded channel handles (M1-06C, amendment
/// 04G of ADR 0004): gestures of a user other than the bot, read back through the real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class SeedGesturesTests
{
    private static readonly DateTimeOffset Now = VirtualTimeProvider.DefaultNow;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The message surface of one seeded handle, with a user who takes part in its channel.</summary>
    private sealed record Handle(
        ulong Id,
        ulong User,
        Func<string, ulong, ulong> Message,
        Action<ulong, string, ulong, bool> Reaction,
        Action<ulong> Typing,
        Action<ulong, string> EditMessage,
        Action<ulong> DeleteMessage,
        Action<ulong, string, ulong, bool> RemoveReaction
    );

    private static Handle Create(FakeDiscord discord, string kind)
    {
        if (kind is "dm" or "group")
        {
            var recipient = discord.Seed.User("alice");
            var channel = kind == "dm" ? discord.Seed.DMChannel(recipient) : discord.Seed.GroupDMChannel([recipient]);
            return Of(channel, recipient);
        }

        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        return kind switch
        {
            "text" => Of(guild.TextChannel("general"), alice),
            "announcement" => Of(guild.AnnouncementChannel("news"), alice),
            "voice" => Of(guild.VoiceChannel("voice"), alice),
            "stage" => Of(guild.StageChannel("stage"), alice),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    private static Handle Of(SeededTextChannel channel, ulong user) =>
        new(
            channel.Id,
            user,
            (content, author) => channel.Message(content, author),
            (message, emoji, userId, burst) => channel.Reaction(message, emoji, userId, burst),
            channel.Typing,
            channel.EditMessage,
            message => channel.DeleteMessage(message),
            (message, emoji, userId, burst) => channel.RemoveReaction(message, emoji, userId, burst)
        );

    private static Handle Of(SeededVoiceChannel channel, ulong user) =>
        new(
            channel.Id,
            user,
            (content, author) => channel.Message(content, author),
            (message, emoji, userId, burst) => channel.Reaction(message, emoji, userId, burst),
            channel.Typing,
            channel.EditMessage,
            message => channel.DeleteMessage(message),
            (message, emoji, userId, burst) => channel.RemoveReaction(message, emoji, userId, burst)
        );

    private static Handle Of(SeededDMChannel channel, ulong user) =>
        new(
            channel.Id,
            user,
            (content, author) => channel.Message(content, author),
            (message, emoji, userId, burst) => channel.Reaction(message, emoji, userId, burst),
            channel.Typing,
            channel.EditMessage,
            channel.DeleteMessage,
            (message, emoji, userId, burst) => channel.RemoveReaction(message, emoji, userId, burst)
        );

    // Unlike a drained subscription, the change number also sees the facts that are never queued (a channel without the bot).
    private static long LastChange(FakeDiscord discord) => discord.State.TakeProjection().LastChangeNumber;

    private static async Task<int> ErrorCodeOfAsync(Func<Task> request)
    {
        var exception = await Assert.ThrowsAsync<RestException>(request);
        return exception.Error!.Code;
    }

    [Theory]
    [InlineData("text")]
    [InlineData("announcement")]
    [InlineData("voice")]
    [InlineData("stage")]
    [InlineData("dm")]
    [InlineData("group")]
    public async Task Gestures_OnEveryHandle_ChangeTheStateWithNoRequestAndNoAllocatedId(string kind)
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        var clock = new FakeTimeProvider(Now);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator, TimeProvider = clock });
        var channel = Create(discord, kind);
        var kept = channel.Message("helo", channel.User);
        var spam = channel.Message("spam", channel.User);
        channel.Reaction(kept, "👍", channel.User, false);
        var calls = generator.Calls;
        clock.Advance(TimeSpan.FromMinutes(1));

        channel.Typing(channel.User);
        channel.EditMessage(kept, "hello");
        channel.RemoveReaction(kept, "👍", channel.User, false);
        channel.DeleteMessage(spam);

        Assert.Equal(calls, generator.Calls);
        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        var message = await rest.GetMessageAsync(channel.Id, kept, cancellationToken: Ct);
        Assert.Equal("hello", message.Content);
        Assert.Equal(clock.GetUtcNow(), message.EditedAt);
        Assert.Empty(message.Reactions);
        Assert.Equal(10008, await ErrorCodeOfAsync(() => rest.GetMessageAsync(channel.Id, spam, cancellationToken: Ct)));
    }

    [Fact]
    public async Task Gestures_InAGuildWithoutTheBot_AreAcceptedAndRestStaysForbidden()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var secret = guild.TextChannel("secret");
        var alice = guild.Member("alice");
        var message = secret.Message("helo", alice);
        secret.Reaction(message, "👍", alice);

        secret.Typing(alice);
        secret.EditMessage(message, "hello");
        secret.RemoveReaction(message, "👍", alice);
        Assert.Equal("hello", discord.State.FindMessage(secret.Id, message)!.Content);
        secret.DeleteMessage(message);

        Assert.Null(discord.State.FindMessage(secret.Id, message));
        using var rest = discord.CreateRestClient();
        Assert.Equal(50001, await ErrorCodeOfAsync(() => rest.GetMessageAsync(secret.Id, message, cancellationToken: Ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Gestures_InAChannelWithoutTheBot_AreAcceptedForItsParticipantsAndQueueNoFact(bool group)
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var channel = group ? discord.Seed.GroupDMChannel([alice, bob], withBot: false) : discord.Seed.DMChannelBetween(alice, bob);
        var message = channel.Message("helo", alice);
        channel.Reaction(message, "👍", bob);
        using var subscription = discord.State.SubscribeGateway();

        channel.Typing(bob);
        channel.EditMessage(message, "hello");
        channel.RemoveReaction(message, "👍", bob);
        Assert.Equal("hello", discord.State.FindMessage(channel.Id, message)!.Content);
        channel.DeleteMessage(message);

        Assert.Null(discord.State.FindMessage(channel.Id, message));
        Assert.Empty(Drain(subscription));
        using var rest = discord.CreateRestClient();
        Assert.Equal(50001, await ErrorCodeOfAsync(() => rest.GetMessageAsync(channel.Id, message, cancellationToken: Ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Gestures_OfTheBotOrAnOutsiderInAChannelWithoutTheBot_AreRefused(bool group)
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var mallory = discord.Seed.User("mallory");
        var channel = group ? discord.Seed.GroupDMChannel([alice, bob], withBot: false) : discord.Seed.DMChannelBetween(alice, bob);
        var message = channel.Message("hello", alice);
        var before = LastChange(discord);

        foreach (var userId in new[] { discord.ApplicationId, mallory })
        {
            var refused = Assert.Throws<InvalidOperationException>(() => channel.Typing(userId));
            Assert.Contains("the bot is not part of this channel", refused.Message, StringComparison.Ordinal);
        }

        var nothing = Assert.Throws<InvalidOperationException>(() => channel.RemoveReaction(message, "👍", discord.ApplicationId));
        Assert.Equal($"User {discord.ApplicationId} has no reaction 👍 on message {message}.", nothing.Message);
        Assert.Equal(before, LastChange(discord));
    }

    [Fact]
    public async Task Typing_ByAParticipantTheBotOrANonMember_PublishesOneFactPerCall()
    {
        var clock = new FakeTimeProvider(Now);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");
        var dm = discord.Seed.DMChannel(alice);
        using var subscription = discord.State.SubscribeGateway();

        general.Typing(alice);
        clock.Advance(TimeSpan.FromSeconds(5));
        general.Typing(alice);
        general.Typing(stranger);
        general.Typing(discord.ApplicationId);
        dm.Typing(alice);
        dm.Typing(discord.ApplicationId);

        var facts = Drain(subscription).Cast<TypingStarted>().ToList();
        Assert.Equal([alice, alice, stranger, discord.ApplicationId, alice, discord.ApplicationId], facts.Select(fact => fact.UserId));
        Assert.Equal((Now, Now.AddSeconds(5)), (facts[0].Timestamp, facts[1].Timestamp));
        Assert.NotNull(facts[0].Member);
        Assert.Null(facts[2].Member);
        Assert.Null(facts[4].Member);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task Typing_ByAnUnknownUserOrANonParticipant_ThrowsAndPublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = discord.Seed.User("alice");
        var mallory = discord.Seed.User("mallory");
        var dm = discord.Seed.DMChannel(alice);
        var group = discord.Seed.GroupDMChannel([alice]);
        using var subscription = discord.State.SubscribeGateway();

        var unknown = Assert.Throws<InvalidOperationException>(() => general.Typing(515151));
        Assert.Equal("User 515151 does not exist in this fake.", unknown.Message);
        foreach (var channel in new[] { dm, group })
        {
            var refused = Assert.Throws<InvalidOperationException>(() => channel.Typing(mallory));
            Assert.Contains("only the bot and the recipients", refused.Message, StringComparison.Ordinal);
        }

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Gestures_OnADeletedChannelOrALeftGroup_ThrowUnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        var group = discord.Seed.GroupDMChannel([alice]);
        var groupMessage = group.Message("hello", alice);
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);
        await rest.DeleteChannelAsync(group.Id, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        Action[] gestures =
        [
            () => general.Typing(alice),
            () => general.EditMessage(message, "x"),
            () => general.DeleteMessage(message),
            () => general.RemoveReaction(message, "👍", alice),
            () => group.Typing(alice),
            () => group.EditMessage(groupMessage, "x"),
            () => group.DeleteMessage(groupMessage),
            () => group.RemoveReaction(groupMessage, "👍", alice),
        ];
        foreach (var gesture in gestures)
        {
            var refused = Assert.Throws<InvalidOperationException>(gesture);
            Assert.StartsWith("Channel ", refused.Message, StringComparison.Ordinal);
            Assert.EndsWith(" does not exist in this fake.", refused.Message, StringComparison.Ordinal);
        }

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Gestures_OnAnUnknownMessageOrAMessageOfAnotherChannel_ThrowUnknownMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        var alice = guild.Member("alice");
        var elsewhere = other.Message("elsewhere", alice);
        other.Reaction(elsewhere, "👍", alice);
        using var subscription = discord.State.SubscribeGateway();

        foreach (var messageId in new[] { 424242UL, elsewhere })
        {
            Action[] gestures =
            [
                () => general.EditMessage(messageId, "x"),
                () => general.DeleteMessage(messageId),
                () => general.RemoveReaction(messageId, "👍", alice),
            ];
            foreach (var gesture in gestures)
            {
                var refused = Assert.Throws<InvalidOperationException>(gesture);
                Assert.Equal($"Message {messageId} does not exist in this fake.", refused.Message);
            }
        }

        Assert.Empty(Drain(subscription));
        Assert.Equal("elsewhere", discord.State.FindMessage(other.Id, elsewhere)!.Content);
    }

    [Fact]
    public async Task Gestures_WithANullOrMalformedArgument_ThrowBeforeAnythingElse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        Assert.Equal("content", Assert.Throws<ArgumentNullException>(() => general.EditMessage(1, null!)).ParamName);
        Assert.Equal("emoji", Assert.Throws<ArgumentNullException>(() => general.RemoveReaction(1, null!, 2)).ParamName);
        var removed = Assert.Throws<ArgumentException>(() => general.RemoveReaction(1, "abc", 2));
        var added = Assert.Throws<ArgumentException>(() => general.Reaction(1, "abc", 2));
        Assert.Equal((added.ParamName, added.Message), (removed.ParamName, removed.Message));
    }

    [Fact]
    public async Task Gestures_DisposedFake_ThrowObjectDisposedException()
    {
        var disposed = FakeDiscord.Create();
        var guild = disposed.Seed.Guild("Gone");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("x", alice);
        await disposed.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => general.Typing(alice));
        Assert.Throws<ObjectDisposedException>(() => general.EditMessage(message, "y"));
        Assert.Throws<ObjectDisposedException>(() => general.DeleteMessage(message));
        Assert.Throws<ObjectDisposedException>(() => general.RemoveReaction(message, "👍", alice));
    }

    [Fact]
    public async Task EditMessage_SameContentTwice_CountsBothTimesAndAdvancesTheEditedTimestamp()
    {
        var clock = new FakeTimeProvider(Now);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("same", alice);
        using var subscription = discord.State.SubscribeGateway();
        using var rest = discord.CreateRestClient();

        clock.Advance(TimeSpan.FromSeconds(1));
        general.EditMessage(message, "same");
        var first = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);
        clock.Advance(TimeSpan.FromSeconds(1));
        general.EditMessage(message, "same");
        var second = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.Equal((Now.AddSeconds(1), Now.AddSeconds(2)), (first.EditedAt, second.EditedAt));
        Assert.Equal(2, Drain(subscription).OfType<MessageEdited>().Count());
    }

    [Fact]
    public async Task EditMessage_AddingAMention_RebuildsTheMentionsAndKeepsThePinAndReactions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var message = general.Message("hello", alice);
        general.Reaction(message, "👍", bob);
        general.Pin(message, alice);

        general.EditMessage(message, $"hello <@{bob}>");

        using var rest = discord.CreateRestClient();
        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);
        Assert.Equal(bob, Assert.Single(read.MentionedUsers).Id);
        Assert.True(read.IsPinned);
        Assert.Single(read.Reactions);
    }

    [Fact]
    public async Task EditMessage_AMessageOfTheBot_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var message = dm.Message("mine", discord.ApplicationId);

        dm.EditMessage(message, "changed");

        using var rest = discord.CreateRestClient();
        Assert.Equal("changed", (await rest.GetMessageAsync(dm.Id, message, cancellationToken: Ct)).Content);
    }

    [Fact]
    public async Task EditMessage_ThatWouldLeaveTheMessageEmpty_ThrowsAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("only content", guild.Member("alice"));
        using var subscription = discord.State.SubscribeGateway();

        var refused = Assert.Throws<InvalidOperationException>(() => general.EditMessage(message, string.Empty));

        Assert.Equal(
            $"Message {message} would be left empty: a message keeps a content, an embed, an attachment, a component or a sticker.",
            refused.Message
        );
        Assert.Empty(Drain(subscription));
        Assert.Equal("only content", discord.State.FindMessage(general.Id, message)!.Content);
    }

    [Fact]
    public async Task EditMessage_AComponentsV2Message_RefusesAContentAndAcceptsAnEmptyOne()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var message = general.Message(
            string.Empty,
            discord.ApplicationId,
            options: new SeededMessageOptions { ComponentsV2 = true, Components = [new TextDisplayProperties("shown")] }
        );
        using var subscription = discord.State.SubscribeGateway();

        var refused = Assert.Throws<InvalidOperationException>(() => general.EditMessage(message, "text"));
        Assert.Equal(
            $"Message {message} is a Components V2 message: it shows only its components and cannot be given a content.",
            refused.Message
        );
        Assert.Empty(Drain(subscription));

        general.EditMessage(message, string.Empty);

        Assert.IsType<MessageEdited>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    public async Task DeleteMessage_APinnedMessage_LeavesThePinsWithNoPinsFact()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("rules", guild.Member("alice"), options: new SeededMessageOptions { Pinned = true });
        using var subscription = discord.State.SubscribeGateway();

        general.DeleteMessage(message);

        Assert.IsType<MessageDeleted>(Assert.Single(Drain(subscription)));
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct));
    }

    [Fact]
    public async Task DeleteMessage_SystemMessages_DeletesAPinNoticeAndRefusesANonDeletableType()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        general.Pin(general.Message("rules", alice), alice);
        var notice = discord.State.FindChannel(general.Id)!.LastMessageId!.Value;
        var recipientAdd = discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, alice, "added", Type: 1))
            .Value.Id;

        general.DeleteMessage(notice);
        var before = LastChange(discord);
        var refused = Assert.Throws<InvalidOperationException>(() => general.DeleteMessage(recipientAdd));

        Assert.Equal($"Message {recipientAdd} is a system message: this action does not apply to it.", refused.Message);
        Assert.Equal(before, LastChange(discord));
        Assert.Null(discord.State.FindMessage(general.Id, notice));
        Assert.NotNull(discord.State.FindMessage(general.Id, recipientAdd));
    }

    [Fact]
    public async Task DeleteMessage_TheResponseOfAnInteraction_LeavesTheOriginalResponseUnknown()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var code = 0;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async interaction =>
                {
                    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    var response = await interaction.GetResponseAsync(cancellationToken: Ct);
                    general.DeleteMessage(response.Id);
                    code = await ErrorCodeOfAsync(() => interaction.GetResponseAsync(cancellationToken: Ct));
                },
                cancellationToken: Ct
            );

        Assert.Equal(10008, code);
    }

    [Fact]
    public async Task Gestures_OnAnEphemeralResponse_ThrowUnknownMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var result = await discord
            .Interactions.SlashCommand("secret", alice, general.Id)
            .ExecuteAsync(
                interaction =>
                    interaction.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "psst", Flags = MessageFlags.Ephemeral }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        var message = result.Response!.Id;
        var before = LastChange(discord);

        var edit = Assert.Throws<InvalidOperationException>(() => general.EditMessage(message, "x"));
        var delete = Assert.Throws<InvalidOperationException>(() => general.DeleteMessage(message));
        var removal = Assert.Throws<InvalidOperationException>(() => general.RemoveReaction(message, "👍", alice));

        Assert.Equal($"Message {message} does not exist in this fake.", edit.Message);
        Assert.Equal(edit.Message, delete.Message);
        Assert.Equal(edit.Message, removal.Message);
        Assert.Equal(before, LastChange(discord));
    }

    [Fact]
    public async Task DeleteMessage_Twice_ThrowsTheSecondTime()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var message = dm.Message("mine", discord.ApplicationId);

        dm.DeleteMessage(message);
        var before = LastChange(discord);

        var refused = Assert.Throws<InvalidOperationException>(() => dm.DeleteMessage(message));
        Assert.Equal($"Message {message} does not exist in this fake.", refused.Message);
        Assert.Equal(before, LastChange(discord));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoveReaction_OfOneKind_LeavesTheOtherKindOfTheSameUser(bool burst)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        general.Reaction(message, "👍", alice);
        general.Reaction(message, "👍", alice, burst: true);
        using var rest = discord.CreateRestClient();

        general.RemoveReaction(message, "👍", alice, burst);

        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Equal((burst ? 1 : 0, burst ? 0 : 1), (reaction.CountDetails.Normal, reaction.CountDetails.Burst));
        var refused = Assert.Throws<InvalidOperationException>(() => general.RemoveReaction(message, "👍", alice, burst));
        var kind = burst ? "super reaction" : "reaction";
        Assert.Equal($"User {alice} has no {kind} 👍 on message {message}.", refused.Message);
    }

    [Fact]
    public async Task RemoveReaction_OfTheLastUser_RemovesTheEmojiAndThrowsTheSecondTime()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var message = general.Message("hello", alice);
        general.Reaction(message, "👍", alice);
        general.Reaction(message, "👍", bob);
        using var rest = discord.CreateRestClient();

        general.RemoveReaction(message, "👍", alice);
        Assert.Equal(1, Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions).Count);
        general.RemoveReaction(message, "👍", bob);
        using var subscription = discord.State.SubscribeGateway();

        Assert.Empty((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Throws<InvalidOperationException>(() => general.RemoveReaction(message, "👍", bob));
        Assert.Throws<InvalidOperationException>(() => general.RemoveReaction(message, "👍", 515151));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task RemoveReaction_OfAUserRemovedFromTheGuild_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        general.Reaction(message, "👍", alice);
        guild.RemoveMember(alice);

        general.RemoveReaction(message, "👍", alice);

        using var rest = discord.CreateRestClient();
        Assert.Empty((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
    }

    [Fact]
    public async Task RemoveReaction_CustomEmojiUnderAnotherName_RemovesTheOneWithThatId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        guild.Emoji("wave", id: 123456789012345678);
        general.Reaction(message, "wave:123456789012345678", alice);

        general.RemoveReaction(message, "renamed:123456789012345678", alice);

        using var rest = discord.CreateRestClient();
        Assert.Empty((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
    }
}
