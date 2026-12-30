using System.Net; // HttpStatusCode, for the auto moderation recipe
using Enx.NetCord.Testing;
using Enx.NetCord.Testing.Rest; // RestEffect, for the auto moderation recipe
using Microsoft.Extensions.Time.Testing; // FakeTimeProvider, package Microsoft.Extensions.TimeProvider.Testing
using NetCord;
using NetCord.Gateway;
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

    // "Salons des règles et des mises à jour".
    [Fact]
    public async Task DeleteChannelAsync_RulesChannel_IsRefusedUntilTheGuildLeavesCommunity()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Community", features: [GuildFeatures.Community]);
        var rules = guild.TextChannel("rules");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildAsync(guild.Id, options => options.RulesChannelId = rules.Id, cancellationToken: Ct);

        var error = await Assert.ThrowsAsync<RestException>(() => rest.DeleteChannelAsync(rules.Id, cancellationToken: Ct));
        Assert.Equal(50074, error.Error!.Code);

        guild.SetFeatures([]);
        await rest.DeleteChannelAsync(rules.Id, cancellationToken: Ct);

        Assert.Null((await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).RulesChannelId);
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

    // "Envoyer un sondage et recevoir les votes", then "Terminer le sondage et lire le résultat" on the same setup.
    [Fact]
    public async Task EndMessagePollAsync_AfterVotes_SendsTheResultMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessagePolls }
        );
        var added = new List<(ulong User, int Answer)>();
        var removed = new List<(ulong User, int Answer)>();
        client.MessagePollVoteAdd += vote =>
        {
            added.Add((vote.UserId, vote.AnswerId));
            return default;
        };
        client.MessagePollVoteRemove += vote =>
        {
            removed.Add((vote.UserId, vote.AnswerId));
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var poll = await client.Rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Poll = new(new() { Text = "Lunch?" }, [new(new() { Text = "Pizza" }), new(new() { Text = "Sushi" })]) },
            cancellationToken: Ct
        );

        general.Vote(poll.Id, 1, alice);
        general.Vote(poll.Id, 2, bob);
        general.RemoveVote(poll.Id, 2, bob); // single choice: remove before voting again
        general.Vote(poll.Id, 1, bob);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(alice, 1), (bob, 2), (bob, 1)], added);
        Assert.Equal([(bob, 2)], removed);
        var voters = await client.Rest.GetMessagePollAnswerVotersAsync(general.Id, poll.Id, 1).ToListAsync(Ct);
        Assert.Equal([alice, bob], voters.Select(user => user.Id));

        Message? result = null;
        client.MessageCreate += message =>
        {
            if (message.Type == MessageType.PollResult)
            {
                result = message;
            }

            return default;
        };

        var ended = await client.Rest.EndMessagePollAsync(general.Id, poll.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.True(ended.Poll!.Results!.IsFinalized);
        Assert.Equal(2, Assert.Single(ended.Poll.Results.Answers).Count); // only the answers that have votes
        Assert.NotNull(result);
        Assert.Equal(poll.Id, result.MessageReference!.MessageId);
        var fields = Assert.Single(result.Embeds).Fields.ToDictionary(field => field.Name, field => field.Value);
        Assert.Equal("Pizza", fields["victor_answer_text"]);
        Assert.Equal("2", fields["total_votes"]);

        // The result message is in All, never in Sent: the bot did not write it as a message of its own.
        var messages = discord.Messages.In(general.Id);
        Assert.Contains(messages.All, message => message.Type == MessageType.PollResult);
        messages.ShouldHaveSentOnce();
    }

    // "Terminer le sondage et lire le résultat", the poll of a member.
    [Fact]
    public async Task EndPoll_PollOfAMember_EndsWhatTheBotCannot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var theirs = general.Message("", alice, options: new() { Poll = new(new() { Text = "Ship it?" }, [new(new() { Text = "Yes" })]) });
        using var rest = discord.CreateRestClient();

        var refused = await Assert.ThrowsAsync<RestException>(() => rest.EndMessagePollAsync(general.Id, theirs, cancellationToken: Ct));
        Assert.Equal(50005, refused.Error!.Code);

        general.EndPoll(theirs);

        var ended = await rest.GetMessageAsync(general.Id, theirs, cancellationToken: Ct);
        Assert.True(ended.Poll!.Results!.IsFinalized);
        Assert.Throws<InvalidOperationException>(() => general.Vote(theirs, 1, alice)); // the poll has ended
    }

    // "Échéance".
    [Fact]
    public async Task GetMessageAsync_PollPastItsExpiry_EndsItFirst()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Func<Interaction, Task> handler = interaction =>
            interaction.SendResponseAsync(
                InteractionCallback.Message(
                    new() { Poll = new(new() { Text = "Lunch?" }, [new(new() { Text = "Pizza" })]) { DurationInHours = 1 } }
                ),
                cancellationToken: Ct
            );
        var result = await discord.Interactions.SlashCommand("poll", alice, general.Id).ExecuteAsync(handler, cancellationToken: Ct);
        var poll = result.ShouldHaveRespondedWithMessage(m => m.Poll is not null);
        general.Vote(poll.Id, 1, alice);

        clock.Advance(TimeSpan.FromHours(2));
        await discord.Gateway.FlushAsync(Ct);
        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("MESSAGE_UPDATE"); // still open

        var ended = await client.Rest.GetMessageAsync(general.Id, poll.Id, cancellationToken: Ct); // ends it first
        await discord.Gateway.FlushAsync(Ct);

        Assert.True(ended.Poll!.Results!.IsFinalized);
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_UPDATE");
    }

    // "Ce qui est refusé".
    [Fact]
    public async Task PollRequests_EditEphemeralOrSecondChoice_AreRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        MessagePollProperties lunch = new(new() { Text = "Lunch?" }, [new(new() { Text = "Pizza" }), new(new() { Text = "Sushi" })]);
        var poll = await rest.SendMessageAsync(general.Id, new() { Poll = lunch }, cancellationToken: Ct);

        var edit = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyMessageAsync(general.Id, poll.Id, message => message.Content = "edited", cancellationToken: Ct)
        );
        Assert.Equal(520003, edit.Error!.Code);

        var ephemeral = await Assert.ThrowsAsync<RestException>(() =>
            discord
                .Interactions.SlashCommand("poll", alice, general.Id)
                .ExecuteAsync(
                    interaction =>
                        interaction.SendResponseAsync(
                            InteractionCallback.Message(new() { Poll = lunch, Flags = MessageFlags.Ephemeral }),
                            cancellationToken: Ct
                        ),
                    cancellationToken: Ct
                )
        );
        Assert.Equal(50035, ephemeral.Error!.Code);

        general.Vote(poll.Id, 1, alice);
        Assert.Throws<InvalidOperationException>(() => general.Vote(poll.Id, 2, alice)); // single choice
    }

    // "Savoir qui a invité qui".
    [Fact]
    public async Task GuildUserAdd_UsesComparedWithTheCache_FindsTheInviter()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ManageGuild);
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var general = guild.TextChannel("general");
        var fromAlice = general.Invite(alice);
        general.Invite(bob);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });

        // The bot under test: it remembers the uses, then looks for the invite whose uses went up.
        var uses = new Dictionary<string, int>();
        var invitedBy = new Dictionary<ulong, ulong>();
        client.GuildUserAdd += async member =>
        {
            foreach (var invite in await client.Rest.GetGuildInvitesAsync(member.GuildId, cancellationToken: Ct))
            {
                if (invite.Uses > uses.GetValueOrDefault(invite.Code))
                {
                    invitedBy[member.Id] = invite.Inviter!.Id;
                }

                uses[invite.Code] = invite.Uses!.Value;
            }
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        foreach (var invite in await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct))
        {
            uses[invite.Code] = invite.Uses!.Value;
        }

        var carol = guild.Member("carol", options: new() { InviteCode = fromAlice });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(alice, invitedBy[carol]);
    }

    // "Invitation épuisée ou révoquée".
    [Fact]
    public async Task InviteDelete_LastUseThenRevocation_IsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ManageGuild | Permissions.ManageChannels);
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var single = general.Invite(alice, new SeededInviteOptions { MaxUses = 1 });
        var other = general.Invite(alice);
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildInvites }
        );
        var events = new List<string>();
        client.InviteDelete += invite =>
        {
            events.Add($"delete {invite.InviteCode}");
            return default;
        };
        client.GuildUserAdd += member =>
        {
            events.Add("join");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.Member("bob", options: new() { InviteCode = single });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"delete {single}", "join"], events);
        var left = await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct);
        Assert.Equal([other], left.Select(invite => invite.Code));

        guild.DeleteInvite(other);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal($"delete {other}", events[^1]);
    }

    // "Invitation qui donne des rôles".
    [Fact]
    public async Task GuildUserAdd_InviteWithRoleIds_TheMemberJoinsWithTheRoles()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            botPermissions: Permissions.CreateInstantInvite | Permissions.ManageRoles | Permissions.ManageChannels
        );
        var player = guild.Role("player");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildInvites }
        );
        IReadOnlyList<ulong>? announced = null;
        client.InviteCreate += invite =>
        {
            announced = invite.RoleIds;
            return default;
        };
        IReadOnlyList<ulong>? joined = null;
        client.GuildUserAdd += member =>
        {
            joined = member.RoleIds;
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var invite = await client.Rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [player] },
            cancellationToken: Ct
        );
        guild.Member("bob", options: new() { InviteCode = invite.Code });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([player], announced!);
        Assert.Equal([player], joined!);
    }

    // "Réagir au début d'un événement".
    [Fact]
    public async Task GuildScheduledEventUpdate_EventStarted_MentionsTheSubscribers()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var lounge = guild.VoiceChannel("lounge");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });

        // The bot under test: it mentions the subscribers when an event starts.
        var announced = new HashSet<ulong>();
        client.GuildScheduledEventUpdate += async item =>
        {
            if (item.Status != GuildScheduledEventStatus.Active || !announced.Add(item.Id))
            {
                return;
            }

            var mentions = new List<string>();
            await foreach (var subscriber in client.Rest.GetGuildScheduledEventUsersAsync(item.GuildId, item.Id).WithCancellation(Ct))
            {
                mentions.Add($"<@{subscriber.User.Id}>");
            }

            await client.Rest.SendMessageAsync(
                general.Id,
                new() { Content = $"{item.Name} starts: {string.Join(' ', mentions)}" },
                cancellationToken: Ct
            );
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var night = lounge.ScheduledEvent("Game night", alice, clock.GetUtcNow().AddHours(1));
        guild.SubscribeToScheduledEvent(night, alice);
        guild.SubscribeToScheduledEvent(night, bob);
        guild.StartScheduledEvent(night);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal($"Game night starts: <@{alice}> <@{bob}>", Assert.Single(discord.Messages.In(general.Id).Sent).Content);
    }

    // "Événement externe et horloge".
    [Fact]
    public async Task GetGuildScheduledEventAsync_ExternalEventAtItsStartTime_IsActive()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var picnic = guild.ScheduledEvent(
            "Picnic",
            guild.Member("alice"),
            "The park",
            clock.GetUtcNow().AddHours(1),
            clock.GetUtcNow().AddHours(3)
        );
        using var rest = discord.CreateRestClient();

        clock.Advance(TimeSpan.FromHours(1));
        var started = await rest.GetGuildScheduledEventAsync(guild.Id, picnic, cancellationToken: Ct);

        Assert.Equal(GuildScheduledEventStatus.Active, started.Status);
    }

    // "Ouvrir et fermer une scène".
    [Fact]
    public async Task DeleteStageInstanceAsync_StageOpenedByItsEvent_CompletesTheEvent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            botPermissions: Permissions.ViewChannel
                | Permissions.Connect
                | Permissions.ManageChannels
                | Permissions.MuteUsers
                | Permissions.MoveUsers
                | Permissions.ManageEvents
        );
        var stage = guild.StageChannel("stage");
        var talk = stage.ScheduledEvent("Town hall", guild.Member("alice"), new DateTimeOffset(2030, 1, 1, 20, 0, 0, TimeSpan.Zero));
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.ModifyGuildScheduledEventAsync(
            guild.Id,
            talk,
            options => options.Status = GuildScheduledEventStatus.Active,
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("Town hall", Assert.Single(client.Cache.Guilds[guild.Id].StageInstances.Values).Topic);

        await client.Rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(client.Cache.Guilds[guild.Id].StageInstances);
        var ended = await client.Rest.GetGuildScheduledEventAsync(guild.Id, talk, cancellationToken: Ct);
        Assert.Equal(GuildScheduledEventStatus.Completed, ended.Status);
    }

    // "Tester un bot de modération automatique".
    [Fact]
    public async Task TriggerAutoModeration_BlockingRule_BlocksAlertsAndAllowsAnInjectedRefusal()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test"); // the bot is an administrator
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var log = guild.TextChannel("mod-log");
        using var client = discord.CreateGatewayClient(
            new()
            {
                Intents =
                    GatewayIntents.Guilds
                    | GatewayIntents.GuildMessages
                    | GatewayIntents.MessageContent
                    | GatewayIntents.AutoModerationExecution,
            }
        );
        var executed = new List<AutoModerationActionType>();
        client.AutoModerationActionExecution += execution =>
        {
            executed.Add(execution.Action.Type);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var rule = await client.Rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new(
                "No spoilers",
                AutoModerationRuleEventType.MessageSend,
                AutoModerationRuleTriggerType.Keyword,
                [
                    new(AutoModerationActionType.BlockMessage),
                    new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = log.Id } },
                ]
            )
            {
                Enabled = true,
                TriggerMetadata = new() { KeywordFilter = ["*spoiler*"] },
            },
            cancellationToken: Ct
        );

        var message = general.TriggerAutoModeration(rule.Id, "a big spoiler", alice, matchedKeyword: "*spoiler*");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Null(message); // blocked
        Assert.Equal([AutoModerationActionType.BlockMessage, AutoModerationActionType.SendAlertMessage], executed);
        Assert.Equal(MessageType.AutoModerationAction, Assert.Single(discord.Messages.In(log.Id).All).Type);

        using var blocked = discord.Rest.Intercept(
            "POST /channels/{channel_id}/messages",
            RestEffect.Error(HttpStatusCode.BadRequest, 200000)
        );
        var error = await Assert.ThrowsAsync<RestException>(() =>
            client.Rest.SendMessageAsync(general.Id, new() { Content = "a spoiler" }, cancellationToken: Ct)
        );
        Assert.Equal(200000, error.Error!.Code);
    }

    // "Le piège de la modification d'une règle".
    [Fact]
    public async Task ModifyAutoModerationRuleAsync_OneTriggerParameter_ReplacesTheWholeMetadata()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var rule = await rest.CreateAutoModerationRuleAsync(
            guild.Id,
            new(
                "Mentions",
                AutoModerationRuleEventType.MessageSend,
                AutoModerationRuleTriggerType.MentionSpam,
                [new(AutoModerationActionType.BlockMessage)]
            )
            {
                TriggerMetadata = new() { MentionTotalLimit = 5, MentionRaidProtectionEnabled = true },
            },
            cancellationToken: Ct
        );
        Assert.True(rule.TriggerMetadata.MentionRaidProtectionEnabled);

        var modified = await rest.ModifyAutoModerationRuleAsync(
            guild.Id,
            rule.Id,
            options => options.TriggerMetadata = new() { MentionTotalLimit = 10 },
            cancellationToken: Ct
        );

        Assert.False(modified.TriggerMetadata.MentionRaidProtectionEnabled);
    }

    // "La raison que le bot donne à un ban".
    [Fact]
    public async Task BanGuildUserAsync_WithAuditLogReason_IsInTheAuditLog()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.BanUsers | Permissions.ViewAuditLog);
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        await rest.BanGuildUserAsync(guild.Id, alice, properties: new() { AuditLogReason = "raid" }, cancellationToken: Ct);

        var entry = await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
        Assert.Equal(AuditLogEvent.GuildUserBanAdd, entry.ActionType);
        Assert.Equal(discord.ApplicationId, entry.UserId); // who did it
        Assert.Equal(alice, entry.TargetId); // to whom
        Assert.Equal("raid", entry.Reason);
    }

    // "Qui a supprimé ce message ?".
    [Fact]
    public async Task GuildAuditLogEntryCreate_TwoDeletionsByAModerator_ReportsThemOnce()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            botPermissions: Permissions.ViewChannel | Permissions.SendMessages | Permissions.ViewAuditLog
        );
        var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
        var general = guild.TextChannel("general");
        var log = guild.TextChannel("mod-log");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildModeration });

        // The bot under test: it reports who deleted a message.
        client.GuildAuditLogEntryCreate += async entry =>
        {
            if (entry.ActionType != AuditLogEvent.MessageDelete)
            {
                return;
            }

            await client.Rest.SendMessageAsync(
                log.Id,
                new() { Content = $"<@{entry.UserId}> deleted a message of <@{entry.TargetId}>: {entry.Reason}" },
                cancellationToken: Ct
            );
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        // Deleted by its author: no entry.
        general.DeleteMessage(general.Message("typo", alice), alice);

        // Two deletions by a moderator, close together: a single entry, and a single event.
        general.DeleteMessage(general.Message("buy now", alice), moderator, "spam");
        general.DeleteMessage(general.Message("buy now!", alice), moderator, "spam");
        await discord.Gateway.FlushAsync(Ct);

        var report = Assert.Single(discord.Messages.In(log.Id).Sent);
        Assert.Equal($"<@{moderator}> deleted a message of <@{alice}>: spam", report.Content);

        var entry = await client.Rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
        Assert.Equal(2, entry.Options!.Count);
    }

    // "Un geste du seed sans modérateur n'écrit rien".
    [Fact]
    public async Task Ban_WithoutModerator_WritesNoAuditLogEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (moderator, alice, bob) = (guild.Member("moderator"), guild.Member("alice"), guild.Member("bob"));
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, "spam"); // banned, but nothing in the audit log
        guild.Ban(bob, "raid", moderator);

        // Not in the guide: without it, nothing shows that the first gesture banned anyone.
        Assert.Equal("spam", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
        var entry = await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
        Assert.Equal(moderator, entry.UserId);
        Assert.Equal(bob, entry.TargetId);
        Assert.Equal("raid", entry.Reason);
    }
}
