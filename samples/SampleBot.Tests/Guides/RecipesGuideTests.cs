using Enx.NetCord.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

// Exactly the usings the guide gives, in a namespace that imports nothing else of the repository.
namespace DocGuides;

/// <summary>
/// The C# snippets of <c>docs/guides/07-recipes.md</c>. This project has no access to the internals of the libraries: what
/// compiles here compiles for a reader.
/// </summary>
public sealed class RecipesGuideTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // "Tester une guilde Community".
    [Fact]
    public async Task CreateGuildChannelAsync_CommunityGuild_CreatesAndConvertsTheChannels()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Community", features: [GuildFeatures.Community, GuildFeatures.News]);
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var news = await rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct);
        var stage = await rest.CreateGuildChannelAsync(guild.Id, new("stage", ChannelType.StageGuildChannel), cancellationToken: Ct);
        var converted = await rest.ModifyGuildChannelAsync(
            general.Id,
            options => options.ChannelType = ChannelType.AnnouncementGuildChannel,
            cancellationToken: Ct
        );

        Assert.IsType<AnnouncementGuildChannel>(news);
        Assert.IsType<StageGuildChannel>(stage);
        Assert.IsType<AnnouncementGuildChannel>(converted);
    }

    // "Tester le refus, puis changer les fonctionnalités".
    [Fact]
    public async Task SetFeatures_NewsAfterARefusal_TheAnnouncementChannelIsCreated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test"); // no feature
        using var rest = discord.CreateRestClient();

        var error = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct)
        );
        Assert.Equal(50035, error.Error!.Code);

        guild.SetFeatures([GuildFeatures.News]);
        var news = await rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct);

        Assert.IsType<AnnouncementGuildChannel>(news);
    }

    // "Le seed n'est pas soumis à ces règles".
    [Fact]
    public async Task GetChannelAsync_ChannelsSeededWithoutFeature_ReturnsTheirTypes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test"); // no feature
        var news = guild.AnnouncementChannel("news");
        var stage = guild.StageChannel("stage");
        var media = guild.MediaChannel("media");
        using var rest = discord.CreateRestClient();

        Assert.IsType<AnnouncementGuildChannel>(await rest.GetChannelAsync(news.Id, cancellationToken: Ct));
        Assert.IsType<StageGuildChannel>(await rest.GetChannelAsync(stage.Id, cancellationToken: Ct));
        Assert.IsType<MediaForumGuildChannel>(await rest.GetChannelAsync(media.Id, cancellationToken: Ct));
    }

    // "Provoquer un 50013 Missing Permissions".
    [Fact]
    public async Task RestRequests_ReducedBotRoleOrRoleAboveIt_ReturnMissingPermissions()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var limited = discord.Seed.Guild("Limited", botPermissions: Permissions.ViewChannel | Permissions.SendMessages);
        var noPermission = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildRoleAsync(limited.Id, new() { Name = "helpers" }, cancellationToken: Ct)
        );
        Assert.Equal(50013, noPermission.Error!.Code);

        var guild = discord.Seed.Guild("Test"); // the bot is an administrator
        var alice = guild.Member("alice");
        var boss = guild.Role("boss", options: new() { AboveBot = true });
        var tooHigh = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddGuildUserRoleAsync(guild.Id, alice, boss, cancellationToken: Ct)
        );
        Assert.Equal(50013, tooHigh.Error!.Code);
    }

    // "Permissions par salon".
    [Fact]
    public async Task RestRequests_ChannelOverwrites_FollowTheOrderOfDiscord()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0); // the bot has what @everyone grants
        var category = guild.Category("staff");
        var desk = category.TextChannel("desk");
        var speakers = guild.Role("speakers");
        guild.SetMemberRoles(discord.ApplicationId, [speakers]);
        using var rest = discord.CreateRestClient();

        category.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages); // desk is synced: it follows
        var muted = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(desk.Id, new() { Content = "hello" }, cancellationToken: Ct)
        );
        Assert.Equal(50013, muted.Error!.Code);

        desk.SetPermissionOverwrite(speakers, allow: Permissions.SendMessages); // a role wins over @everyone
        await rest.SendMessageAsync(desk.Id, new() { Content = "hello" }, cancellationToken: Ct);

        desk.SetPermissionOverwrite(discord.ApplicationId, deny: Permissions.ViewChannel); // the member comes last
        var unseen = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(desk.Id, cancellationToken: Ct));
        Assert.Equal(50001, unseen.Error!.Code);
    }

    // "Messages".
    [Fact]
    public async Task RestRequests_WithoutHistoryAndMentionEveryone_HideRefuseAndNeutralize()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var question = general.Message("question", guild.Member("alice"));
        var moderators = guild.Role("moderators"); // not mentionable
        using var rest = discord.CreateRestClient();

        // @everyone grants both by default.
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ReadMessageHistory | Permissions.MentionEveryone);
        Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));

        var reply = new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(question) };
        var refused = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(general.Id, reply, cancellationToken: Ct));
        Assert.Equal(160002, refused.Error!.Code);

        var sent = await rest.SendMessageAsync(general.Id, new() { Content = $"@everyone <@&{moderators}>" }, cancellationToken: Ct);
        Assert.False(sent.MentionEveryone);
        Assert.Empty(sent.MentionedRoleIds);
    }

    // "Réagir avec un emoji personnalisé".
    [Fact]
    public async Task AddMessageReactionAsync_CustomEmojis_ReactsWithKnownOnesAndRefusesAnUnknownOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", alice);
        var wave = guild.Emoji("wave");
        using var rest = discord.CreateRestClient();

        await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", wave), cancellationToken: Ct);
        general.Reaction(message, $"wave:{wave}", alice);

        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Equal((wave, "wave"), (reaction.Emoji.Id, reaction.Emoji.Name));
        Assert.Equal(2, reaction.Count);

        var party = discord.Seed.ApplicationEmoji("party");
        await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("party", party), cancellationToken: Ct);

        Assert.Equal(2, (await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions.Count);

        // Unknown emoji: refused for the bot (REST) as for the seed.
        var error = await Assert.ThrowsAsync<RestException>(() =>
            rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("gone", 42), cancellationToken: Ct)
        );
        Assert.Equal(10014, error.Error!.Code);
        Assert.Throws<InvalidOperationException>(() => general.Reaction(message, "gone:42", alice));
    }

    // "Migrer un test existant".
    [Fact]
    public async Task Reaction_EmojiCreatedWithTheHardcodedId_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", alice);

        guild.Emoji("wave", id: 123456789012345678); // the line to add
        general.Reaction(message, "wave:123456789012345678", alice);

        // Not in the guide: the reaction carries the hard-coded ID.
        using var rest = discord.CreateRestClient();
        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Equal(123456789012345678UL, reaction.Emoji.Id);
    }
}
