using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The emoji operations of the state (ADR 0017, M4-REST-04A): facts, order, refusals that write nothing.</summary>
public sealed class EmojiStateTests
{
    [Fact]
    public async Task CreateGuildEmoji_SecondEmoji_PublishesTheWholeListInCreationOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var first = guild.Emoji("wave");
        using var subscription = discord.State.SubscribeGateway();

        var created = discord.State.CreateGuildEmoji(
            StateCaller.Fixture,
            new CreateGuildEmojiInput(guild.Id, "party", CreatorId: alice, RoleIds: [guild.Id, guild.Id], Animated: true)
        );

        Assert.True(created.TryGetValue(out var emoji));
        var fact = Assert.IsType<GuildEmojisUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal(guild.Id, fact.GuildId);
        Assert.Equal([first, emoji.Id], fact.Emojis.Select(e => e.Id));
        Assert.Equal(emoji, fact.Emojis[1]);
        Assert.Equal((alice, "alice"), (emoji.Creator.Id, emoji.Creator.Username));
        Assert.Equal([guild.Id], emoji.RoleIds); // without duplicates
        Assert.Equal((true, true, (ulong?)guild.Id, (ulong?)null), (emoji.Animated, emoji.Available, emoji.GuildId, emoji.ApplicationId));
    }

    [Fact]
    public async Task CreateGuildEmoji_UnknownGuildCreatorOrRole_RefusesAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var otherRole = discord.Seed.Guild("Other").Role("elsewhere");
        using var subscription = discord.State.SubscribeGateway();

        var unknownGuild = discord.State.CreateGuildEmoji(StateCaller.Fixture, new CreateGuildEmojiInput(424242, "wave"));
        var unknownCreator = discord.State.CreateGuildEmoji(
            StateCaller.Fixture,
            new CreateGuildEmojiInput(guild.Id, "wave", CreatorId: 424242, RoleIds: [otherRole])
        );
        var unknownRole = discord.State.CreateGuildEmoji(
            StateCaller.Fixture,
            new CreateGuildEmojiInput(guild.Id, "wave", RoleIds: [guild.Id, otherRole])
        );

        Assert.Equal(StateFailureKind.UnknownGuild, unknownGuild.Failure.Kind);
        Assert.Equal((StateFailureKind.UnknownUser, 424242UL), (unknownCreator.Failure.Kind, unknownCreator.Failure.ResourceId));
        Assert.Equal((StateFailureKind.UnknownRole, otherRole), (unknownRole.Failure.Kind, unknownRole.Failure.ResourceId));
        Assert.Empty(Drain(subscription));
        Assert.True(discord.State.ListGuildEmojis(StateCaller.Fixture, guild.Id).TryGetValue(out var emojis));
        Assert.Empty(emojis);
    }

    [Fact]
    public async Task CreateApplicationEmoji_Valid_PublishesTheWholeListWithTheBotAsCreator()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.ApplicationEmoji("wave");
        using var subscription = discord.State.SubscribeGateway();

        var created = discord.State.CreateApplicationEmoji(
            StateCaller.Bot,
            new CreateApplicationEmojiInput(discord.ApplicationId, "party", Animated: true)
        );

        Assert.True(created.TryGetValue(out var emoji));
        Assert.Equal(discord.ApplicationId, emoji.Creator.Id);
        var fact = Assert.IsType<ApplicationEmojisUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal(discord.ApplicationId, fact.ApplicationId);
        Assert.Equal([first, emoji.Id], fact.Emojis.Select(e => e.Id));
    }

    [Fact]
    public async Task CreateApplicationEmoji_OtherApplicationOrTakenName_RefusesAndWritesNothing()
    {
        // Names unique per application and 10002 for an ID no application has (observed, UR-079).
        await using var discord = FakeDiscord.Create();
        discord.Seed.ApplicationEmoji("wave");
        using var subscription = discord.State.SubscribeGateway();

        var otherApplication = discord.State.CreateApplicationEmoji(StateCaller.Bot, new CreateApplicationEmojiInput(424242, "party"));
        var takenName = discord.State.CreateApplicationEmoji(
            StateCaller.Bot,
            new CreateApplicationEmojiInput(discord.ApplicationId, "wave")
        );

        Assert.Equal(StateFailureKind.UnknownApplication, otherApplication.Failure.Kind);
        Assert.Equal((StateFailureKind.DuplicateEmojiName, "wave"), (takenName.Failure.Kind, takenName.Failure.Name));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task CreateApplicationEmoji_Beyond2000_RefusesForEveryCaller()
    {
        await using var discord = FakeDiscord.Create();
        for (var i = 0; i < FakeDiscordState.MaxEmojisPerApplication; i++)
        {
            discord.Seed.ApplicationEmoji($"emoji_{i}");
        }

        var refused = discord.State.CreateApplicationEmoji(
            StateCaller.Fixture,
            new CreateApplicationEmojiInput(discord.ApplicationId, "one_too_many")
        );

        Assert.Equal(StateFailureKind.MaxApplicationEmojis, refused.Failure.Kind);
        Assert.Throws<InvalidOperationException>(() => discord.Seed.ApplicationEmoji("one_too_many"));
    }

    [Fact]
    public async Task UpdateAndDeleteGuildEmoji_PublishOneFactPerEffectiveChange()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("first");
        var second = guild.Role("second");
        var emoji = guild.Emoji("wave", options: new() { Roles = [first, second] });
        using var subscription = discord.State.SubscribeGateway();

        var unchanged = discord.State.UpdateGuildEmoji(
            StateCaller.Bot,
            new UpdateGuildEmojiInput(guild.Id, emoji, "wave", Change<IReadOnlyList<ulong>>.To([second, first]))
        );
        Assert.True(unchanged.IsSuccess);
        Assert.Empty(Drain(subscription));

        var renamed = discord.State.UpdateGuildEmoji(StateCaller.Bot, new UpdateGuildEmojiInput(guild.Id, emoji, "party"));
        Assert.True(renamed.IsSuccess);
        var update = Assert.IsType<GuildEmojisUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal("party", Assert.Single(update.Emojis).Name);

        Assert.True(discord.State.DeleteGuildEmoji(StateCaller.Bot, guild.Id, emoji).IsSuccess);
        Assert.Empty(Assert.IsType<GuildEmojisUpdated>(Assert.Single(Drain(subscription))).Emojis);
    }

    [Fact]
    public async Task Reactions_AfterTheEmojiIsDeleted_TheFactsSayTheEmojiDataIsGone()
    {
        // `name` may be null in MESSAGE_REACTION_ADD and _REMOVE after a deletion (emoji.mdx, UR-077): the Gateway writes it (M3-03E).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var message = general.Message("hello", alice);
        var emoji = guild.Emoji("wave");
        using var subscription = discord.State.SubscribeGateway();

        general.Reaction(message, $"wave:{emoji}", alice);
        Assert.False(Assert.IsType<ReactionAdded>(Assert.Single(Drain(subscription))).EmojiDeleted);
        Assert.True(discord.State.DeleteGuildEmoji(StateCaller.Bot, guild.Id, emoji).IsSuccess);
        Drain(subscription);

        general.Reaction(message, $"wave:{emoji}", bob);
        var added = Assert.IsType<ReactionAdded>(Assert.Single(Drain(subscription)));
        Assert.True(discord.State.RemoveReaction(StateCaller.Fixture, general.Id, message, new("wave", emoji), bob).Value);
        var removed = Assert.IsType<ReactionRemoved>(Assert.Single(Drain(subscription)));

        Assert.Equal((true, "wave"), (added.EmojiDeleted, added.Emoji.Name));
        Assert.True(removed.EmojiDeleted);
    }

    [Fact]
    public async Task ListGuildEmojis_GuildWithoutTheBot_IsMissingAccessForTheBotOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var emoji = guild.Emoji("wave");

        var asBot = discord.State.ListGuildEmojis(StateCaller.Bot, guild.Id);
        var asFixture = discord.State.ListGuildEmojis(StateCaller.Fixture, guild.Id);

        Assert.Equal(StateFailureKind.MissingAccess, asBot.Failure.Kind);
        Assert.True(asFixture.TryGetValue(out var emojis));
        Assert.Equal(emoji, Assert.Single(emojis).Id);
    }

    [Fact]
    public async Task AddReaction_EmojiOfAGuildWithoutTheBot_IsAcceptedForAnotherUserAndRefusedForTheBot()
    {
        // Usability of a new reaction, ADR 0017, § 4 (hypothesis, UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        var emoji = discord.Seed.Guild("Elsewhere", withBot: false).Emoji("wave");

        var asBot = discord.State.AddReaction(
            StateCaller.Bot,
            general.Id,
            message,
            new ReactionEmoji("wave", emoji),
            discord.ApplicationId,
            burst: false
        );
        general.Reaction(message, $"other:{emoji}", alice);

        Assert.Equal((StateFailureKind.UnknownEmoji, emoji), (asBot.Failure.Kind, asBot.Failure.ResourceId));
        var reaction = Assert.Single(discord.State.FindMessage(general.Id, message)!.Reactions);
        Assert.Equal("wave", reaction.Emoji.Name); // the emoji's name, not the one given
    }
}
