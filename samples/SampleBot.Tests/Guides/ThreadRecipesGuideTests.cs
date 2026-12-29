using Enx.NetCord.Testing;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

// Exactly the usings the guide gives, in a namespace that imports nothing else of the repository.
namespace DocGuides;

/// <summary>
/// The C# snippets of the threads and forums section of <c>docs/guides/07-recipes.md</c>. This project has no access to
/// the internals of the libraries: what compiles here compiles for a reader.
/// </summary>
public sealed class ThreadRecipesGuideTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // "Créer un fil ou un post", the seed.
    [Fact]
    public async Task GetChannelAsync_SeededThreadsAndPost_ReturnsTheirTypesTagsAndFirstMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var forum = guild.ForumChannel("support");
        var bug = forum.Tag("bug");

        var topic = general.Thread("topic", alice); // public
        var staff = general.PrivateThread("staff", alice);
        var post = forum.Post("Crash on startup", "It fails.", alice, options: new() { AppliedTagIds = [bug] });
        topic.Message("First!", alice);
        using var rest = discord.CreateRestClient();

        Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(topic.Id, cancellationToken: Ct));
        Assert.IsType<PrivateGuildThread>(await rest.GetChannelAsync(staff.Id, cancellationToken: Ct));
        var read = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(post.Id, cancellationToken: Ct));
        Assert.Equal([bug], read.AppliedTags!);
        Assert.Equal("It fails.", (await rest.GetMessageAsync(post.Id, post.Id, cancellationToken: Ct)).Content);
    }

    // "Créer un fil ou un post", through NetCord.
    [Fact]
    public async Task CreateThreadAsync_ThreadAndForumPost_AreCreatedByTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var forum = guild.ForumChannel("support");
        var bug = forum.Tag("bug");
        using var rest = discord.CreateRestClient();

        var thread = await rest.CreateGuildThreadAsync(
            general.Id,
            new GuildThreadProperties("release notes") { ChannelType = ChannelType.PublicGuildThread },
            cancellationToken: Ct
        );
        var post = await rest.CreateForumGuildThreadAsync(
            forum.Id,
            new ForumGuildThreadProperties("Known issue", new ForumGuildThreadMessageProperties { Content = "Details" })
            {
                AppliedTags = [bug],
            },
            cancellationToken: Ct
        );

        Assert.Equal((general.Id, discord.ApplicationId), (thread.ParentId, thread.OwnerId));
        Assert.Equal((forum.Id, "Details"), (post.ParentId, post.Message.Content));
        Assert.Equal([bug], post.AppliedTags!);
    }

    // "Qui voit quoi", the refusals.
    [Fact]
    public async Task GetChannelAsync_RestrictedBot_SeesOnlyWhatDiscordShows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var topic = general.Thread("topic", alice);
        var staff = general.PrivateThread("staff", alice);
        using var rest = discord.CreateRestClient();

        var unseen = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(staff.Id, cancellationToken: Ct));
        Assert.Equal(50001, unseen.Error!.Code);

        staff.AddMember(discord.ApplicationId);
        Assert.IsType<PrivateGuildThread>(await rest.GetChannelAsync(staff.Id, cancellationToken: Ct));

        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel); // the parent is hidden
        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(topic.Id, cancellationToken: Ct));
        Assert.Equal(50001, hidden.Error!.Code);
        Assert.Empty(await rest.GetActiveGuildThreadsAsync(guild.Id, cancellationToken: Ct));
    }

    // "Qui voit quoi", the access coming back.
    [Fact]
    public async Task RemovePermissionOverwrite_ParentSeenAgain_DispatchesThreadListSync()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var topic = general.Thread("topic", guild.Member("alice"));
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.Empty(client.Cache.Guilds[guild.Id].ActiveThreads);

        general.RemovePermissionOverwrite(guild.Id);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([topic.Id], client.Cache.Guilds[guild.Id].ActiveThreads.Keys);
        Assert.Single(discord.Recorded.GatewayFrames, frame => frame.EventName == "THREAD_LIST_SYNC");
    }

    // "Archivage et verrou".
    [Fact]
    public async Task ModifyAndSendMessageAsync_ArchivedThenLockedThread_AnswerLikeDiscord()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").Thread("topic", alice, options: new() { AutoArchiveDuration = 60 });
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(thread.Id, new() { Content = "v1" }, cancellationToken: Ct);

        clock.Advance(TimeSpan.FromMinutes(61));
        var read = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(thread.Id, cancellationToken: Ct));
        Assert.True(read.Metadata.Archived);

        var edit = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyMessageAsync(thread.Id, sent.Id, message => message.Content = "v2", cancellationToken: Ct)
        );
        Assert.Equal(50083, edit.Error!.Code);

        await rest.SendMessageAsync(thread.Id, new() { Content = "back" }, cancellationToken: Ct); // reopens it
        read = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(thread.Id, cancellationToken: Ct));
        Assert.False(read.Metadata.Archived);

        thread.Archive(locked: true);
        var locked = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(thread.Id, new() { Content = "again" }, cancellationToken: Ct)
        );
        Assert.Equal(160005, locked.Error!.Code);
    }

    // "Commande lancée dans un fil".
    [Fact]
    public async Task ExecuteAsync_SlashCommandInAPrivateThread_NeedsTheUserToBeAMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").PrivateThread("staff", guild.Member("bob"));
        Func<Interaction, Task> handler = async interaction =>
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("ping", alice, thread.Id).ExecuteAsync(handler, cancellationToken: Ct)
        );
        Assert.Contains($"thread.AddMember({alice})", refused.Message);

        thread.AddMember(alice);
        var result = await discord.Interactions.SlashCommand("ping", alice, thread.Id).ExecuteAsync(handler, cancellationToken: Ct);
        Assert.Equal("pong", result.Response!.Content);
    }

    // "Webhooks".
    [Fact]
    public async Task ExecuteWebhookAsync_ThreadIdAndThreadName_WritesInAThreadAndCreatesAPost()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var thread = general.Thread("topic", guild.Member("alice"));
        var forum = guild.ForumChannel("support");
        using var rest = discord.CreateRestClient();
        var hook = await rest.CreateWebhookAsync(general.Id, new("ci"), cancellationToken: Ct);
        var forumHook = await rest.CreateWebhookAsync(forum.Id, new("alerts"), cancellationToken: Ct);

        var inThread = await rest.ExecuteWebhookAsync(
            hook.Id,
            hook.Token,
            new WebhookMessageProperties { Content = "Build passed" },
            wait: true,
            threadId: thread.Id,
            cancellationToken: Ct
        );
        var post = await rest.ExecuteWebhookAsync(
            forumHook.Id,
            forumHook.Token,
            new WebhookMessageProperties { ThreadName = "Build failed", Content = "See the logs" },
            wait: true,
            cancellationToken: Ct
        );

        Assert.Equal(thread.Id, inThread!.ChannelId);
        var created = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(post!.ChannelId, cancellationToken: Ct));
        Assert.Equal((forum.Id, "Build failed", forumHook.Id), (created.ParentId, created.Name, created.OwnerId));
    }

    // "Pièges".
    [Fact]
    public async Task Archive_ThreadAlreadyDueForArchiving_Throws()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"), options: new() { AutoArchiveDuration = 60 });

        clock.Advance(TimeSpan.FromMinutes(61));

        Assert.Throws<InvalidOperationException>(() => thread.Archive());
    }
}
