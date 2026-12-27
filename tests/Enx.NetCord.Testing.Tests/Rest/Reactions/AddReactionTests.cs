using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Reactions;

public sealed class AddReactionTests
{
    private const ulong CustomEmojiId = 123456789012345678;

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_UnicodeEmoji_StoresItAndPublishesReactionAdded()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("react to me", alice);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.AddMessageReactionAsync(general.Id, message, "👍", cancellationToken: Ct);

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);
        var reaction = Assert.Single(read.Reactions);
        Assert.Equal("👍", reaction.Emoji.Name);
        Assert.Null(reaction.Emoji.Id);
        Assert.Equal((1, true, false), (reaction.Count, reaction.Me, reaction.MeBurst));
        Assert.Equal((1, 0), (reaction.CountDetails.Normal, reaction.CountDetails.Burst));
        var added = Assert.IsType<ReactionAdded>(Assert.Single(Drain(subscription)));
        Assert.Equal(
            (guild.Id, general.Id, message, alice, discord.ApplicationId),
            (added.GuildId, added.ChannelId, added.MessageId, added.MessageAuthorId, added.UserId)
        );
        Assert.Equal(new ReactionEmoji("👍", null), added.Emoji);
        Assert.False(added.Burst);
        Assert.Equal(discord.ApplicationId, added.Member?.UserId);
        discord.Recorded.ShouldHaveRequestedOnce($"PUT /channels/{general.Id}/messages/{message}/reactions/👍/@me");
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests.First(r => r.Method == "PUT").StatusCode);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_CustomEmoji_IsStoredByItsId()
    {
        // The name given is not compared with the emoji's (hypothesis, UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        guild.Emoji("wave", id: CustomEmojiId);
        using var rest = discord.CreateRestClient();

        await rest.AddMessageReactionAsync(
            general.Id,
            message,
            new ReactionEmojiProperties("renamed", CustomEmojiId),
            cancellationToken: Ct
        );
        await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", CustomEmojiId), cancellationToken: Ct);

        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Equal((CustomEmojiId, "wave"), (reaction.Emoji.Id, reaction.Emoji.Name));
        Assert.Equal(1, reaction.Count);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_AnimatedEmoji_WritesAnimatedOnTheReaction()
    {
        // `animated` written only when true is a hypothesis (UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        var still = guild.Emoji("still");
        var party = guild.Emoji("party", options: new() { Animated = true });
        using var rest = discord.CreateRestClient();

        await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("still", still), cancellationToken: Ct);
        await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("party", party), cancellationToken: Ct);

        using var document = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{message}");
        var reactions = document.RootElement.GetProperty("reactions");
        Assert.False(reactions[0].GetProperty("emoji").TryGetProperty("animated", out _));
        Assert.True(reactions[1].GetProperty("emoji").GetProperty("animated").GetBoolean());
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10014")]
    public async Task AddMessageReactionAsync_CurrencySymbol_Returns400UnknownEmoji()
    {
        // UR-140 (observed 2026-12-27 for €).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(general.Id, message, "€", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 10014);
        Assert.Empty(discord.State.FindMessage(general.Id, message)!.Reactions);
    }

    [Theory]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10014")]
    [InlineData("unknown")]
    [InlineData("unavailable")]
    [InlineData("guild without the bot")]
    public async Task AddMessageReactionAsync_CustomEmojiTheBotCannotUse_Returns400UnknownEmojiAndStoresNothing(string which)
    {
        // 400 for an unknown emoji is observed (UR-014); the two other refusals are a hypothesis (UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        var emoji = which switch
        {
            "unavailable" => guild.Emoji("wave", options: new() { Available = false }),
            "guild without the bot" => discord.Seed.Guild("Elsewhere", withBot: false).Emoji("wave"),
            _ => CustomEmojiId,
        };
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", emoji), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 10014);
        Assert.Empty(discord.State.FindMessage(general.Id, message)!.Reactions);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [InlineData("application")]
    [InlineData("other guild of the bot")]
    public async Task AddMessageReactionAsync_EmojiOfTheApplicationOrOfAnotherGuildOfTheBot_IsAccepted(string owner)
    {
        // Usability of a new reaction (ADR 0017, § 4; hypothesis, UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        var emoji = owner == "application" ? discord.Seed.ApplicationEmoji("wave") : discord.Seed.Guild("Other").Emoji("wave");
        using var rest = discord.CreateRestClient();

        await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", emoji), cancellationToken: Ct);

        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Equal(emoji, reaction.Emoji.Id);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_ReactionAlreadyOnTheMessage_IsJoinedWithoutLookingTheEmojiUp()
    {
        // The emoji cannot be used by the bot for a new reaction, yet the one a user started is joined (UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        var emoji = guild.Emoji("wave", options: new() { Available = false });
        general.Reaction(message, $"wave:{emoji}", alice);
        using var rest = discord.CreateRestClient();

        await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", emoji), cancellationToken: Ct);

        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Equal((2, true), (reaction.Count, reaction.Me));
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10014")]
    public async Task AddMessageReactionAsync_TwentyReactionsAndAnUnknownCustomEmoji_Returns10014BeforeTheLimit()
    {
        // The order between the two refusals is a hypothesis (UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("popular", alice);
        for (var i = 0; i < FakeDiscordState.MaxDistinctReactions; i++)
        {
            general.Reaction(message, char.ConvertFromUtf32(0x1F600 + i), alice);
        }

        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", CustomEmojiId), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 10014);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_SameEmojiTwice_Returns204AndCommitsOnce()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var message = await rest.SendMessageAsync(general.Id, "x", cancellationToken: Ct);
        await rest.AddMessageReactionAsync(general.Id, message.Id, "🔥", cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.AddMessageReactionAsync(general.Id, message.Id, "🔥", cancellationToken: Ct);

        Assert.Empty(Drain(subscription));
        Assert.Equal(1, Assert.Single((await rest.GetMessageAsync(general.Id, message.Id, cancellationToken: Ct)).Reactions).Count);
        Assert.All(discord.Recorded.Requests.Where(r => r.Method == "PUT"), r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_OtherUsersAlreadyReacted_AddsTheBotToTheCount()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        general.Reaction(message, "👍", alice);
        general.Reaction(message, "👍", guild.Member("bob"));
        using var rest = discord.CreateRestClient();

        var before = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        await rest.AddMessageReactionAsync(general.Id, message, "👍", cancellationToken: Ct);
        var after = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);

        Assert.Equal((2, false), (before.Count, before.Me));
        Assert.Equal((3, true), (after.Count, after.Me));
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_DirectMessageChannel_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();
        var dm = await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct);
        var sent = await rest.SendMessageAsync(dm.Id, "hi", cancellationToken: Ct);

        await rest.AddMessageReactionAsync(dm.Id, sent.Id, "👋", cancellationToken: Ct);

        Assert.Single((await rest.GetMessageAsync(dm.Id, sent.Id, cancellationToken: Ct)).Reactions);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("30010")]
    public async Task AddMessageReactionAsync_TwentyFirstDistinctEmoji_Returns403MaximumReactionsReached()
    {
        // Observed on Discord (UR-014): 403, and an emoji already on the message is still accepted.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("popular", alice);
        for (var i = 0; i < FakeDiscordState.MaxDistinctReactions; i++)
        {
            general.Reaction(message, char.ConvertFromUtf32(0x1F600 + i), alice);
        }

        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(general.Id, message, "🚀", cancellationToken: Ct)
        );
        await rest.AddMessageReactionAsync(general.Id, message, char.ConvertFromUtf32(0x1F600), cancellationToken: Ct);

        AssertError(exception, HttpStatusCode.Forbidden, 30010);
        var reactions = (await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions;
        Assert.Equal(FakeDiscordState.MaxDistinctReactions, reactions.Count);
        Assert.DoesNotContain(reactions, r => r.Emoji.Name == "🚀");
        Assert.Equal(2, Assert.Single(reactions, r => r.Emoji.Name == char.ConvertFromUtf32(0x1F600)).Count);
        Assert.IsType<ReactionAdded>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10003")]
    [Parity("10008")]
    [Parity("50001")]
    public async Task AddMessageReactionAsync_UnknownChannelMessageOrGuildTheBotIsNotIn_ReturnsTheMatchingError()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var secret = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        var hidden = secret.Message("hidden", discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        var unknownChannel = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(123456789, 1, "👍", cancellationToken: Ct)
        );
        var unknownMessage = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(general.Id, 424242, "👍", cancellationToken: Ct)
        );
        var forbidden = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(secret.Id, hidden, "👍", cancellationToken: Ct)
        );

        AssertError(unknownChannel, HttpStatusCode.NotFound, 10003);
        AssertError(unknownMessage, HttpStatusCode.NotFound, 10008);
        AssertError(forbidden, HttpStatusCode.Forbidden, 50001);
        Assert.Empty(discord.State.FindMessage(secret.Id, hidden)!.Reactions);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10008")]
    public async Task AddMessageReactionAsync_MessageOfAnotherChannel_Returns10008()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        var message = other.Message("elsewhere", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(general.Id, message, "👍", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10008);
        Assert.Empty(discord.State.FindMessage(other.Id, message)!.Reactions);
    }

    [Theory]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10014")]
    [InlineData("abc")]
    [InlineData("thumbsup")]
    [InlineData("1")]
    [InlineData(":123456789012345678")]
    [InlineData("wave:")]
    [InlineData("wave:abc")]
    [InlineData("wave:0")]
    [InlineData("a:wave:123456789012345678")]
    [InlineData("é")]
    [InlineData("日本")]
    [InlineData("𠀋")]
    public async Task SendRequest_PutWithASegmentThatIsNoEmoji_Returns400UnknownEmojiAndStoresNothing(string segment)
    {
        // 400 is observed (UR-014, é and a custom emoji that does not exist); refusing every letter (but ℹ, UR-140) is the
        // heuristic of UR-071.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Put,
                $"/channels/{general.Id}/messages/{message}/reactions/{segment}/@me",
                cancellationToken: Ct
            );
        });

        AssertError(exception, HttpStatusCode.BadRequest, 10014);
        Assert.Empty(discord.State.FindMessage(general.Id, message)!.Reactions);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10014")]
    public async Task Intercept_PutWithASegmentThatIsNoEmoji_ConsumesTheRuleBeforeTheEmojiIsJudged()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(
            "PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me",
            RestEffect.Error(HttpStatusCode.InternalServerError)
        );

        async Task<RestException> FailAsync() =>
            await Assert.ThrowsAsync<RestException>(async () =>
            {
                await using var stream = await rest.SendRequestAsync(
                    HttpMethod.Put,
                    $"/channels/{general.Id}/messages/{message}/reactions/{"abc"}/@me",
                    cancellationToken: Ct
                );
            });

        var injected = await FailAsync();
        var refused = await FailAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
        AssertError(refused, HttpStatusCode.BadRequest, 10014);
    }

    [Theory]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [InlineData("1️⃣")]
    [InlineData("👨‍👩‍👧‍👦")]
    [InlineData("🇫🇷")]
    [InlineData("❤️")]
    [InlineData("star_struck:123")]
    public async Task SendRequest_PutWithAUnicodeSequenceOrACustomEmoji_IsAccepted(string segment)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        guild.Emoji("star_struck", id: 123);
        using var rest = discord.CreateRestClient();

        await using var stream = await rest.SendRequestAsync(
            HttpMethod.Put,
            $"/channels/{general.Id}/messages/{message}/reactions/{segment}/@me",
            cancellationToken: Ct
        );

        Assert.Single(discord.State.FindMessage(general.Id, message)!.Reactions);
    }

    [Theory]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("10014")]
    [InlineData("\u2139")]
    [InlineData("\u2139\uFE0F")]
    public async Task AddMessageReactionAsync_InformationSource_IsAcceptedAlthoughItIsALetter(string emoji)
    {
        // UR-140 (observed 2026-12-27): Discord accepts U+2139, an emoji of the Unicode table although its category is a letter.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var message = await rest.SendMessageAsync(general.Id, "x", cancellationToken: Ct);

        await rest.AddMessageReactionAsync(general.Id, message.Id, emoji, cancellationToken: Ct);

        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message.Id, cancellationToken: Ct)).Reactions);
        Assert.Equal(emoji, reaction.Emoji.Name);
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task AddMessageReactionAsync_HeartWithAndWithoutTheVariationSelector_AreTwoReactions()
    {
        // Observed on Discord (UR-014).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var message = await rest.SendMessageAsync(general.Id, "x", cancellationToken: Ct);

        await rest.AddMessageReactionAsync(general.Id, message.Id, "\u2764", cancellationToken: Ct);
        await rest.AddMessageReactionAsync(general.Id, message.Id, "\u2764\uFE0F", cancellationToken: Ct);

        var reactions = (await rest.GetMessageAsync(general.Id, message.Id, cancellationToken: Ct)).Reactions;
        Assert.Equal(["\u2764", "\u2764\uFE0F"], reactions.Select(r => r.Emoji.Name));
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("50035")]
    public async Task SendRequest_PutWithMalformedIds_Returns50035BeforeLookingAtTheEmoji()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Put,
                $"/channels/{general.Id}/messages/{"abc"}/reactions/{"nope"}/@me",
                cancellationToken: Ct
            );
        });

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "message_id")).Code);
    }
}
