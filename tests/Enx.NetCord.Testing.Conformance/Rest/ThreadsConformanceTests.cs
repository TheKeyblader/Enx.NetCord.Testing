using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>Thread routes driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI contract.</summary>
[Trait("Category", "Conformance")]
public sealed class ThreadsConformanceTests
{
    private const string CreateKey = "POST /channels/{channel_id}/threads";
    private const string CreateFromMessageKey = "POST /channels/{channel_id}/messages/{message_id}/threads";
    private const string JoinKey = "PUT /channels/{channel_id}/thread-members/@me";
    private const string LeaveKey = "DELETE /channels/{channel_id}/thread-members/@me";
    private const string AddKey = "PUT /channels/{channel_id}/thread-members/{user_id}";
    private const string RemoveKey = "DELETE /channels/{channel_id}/thread-members/{user_id}";
    private const string GetMemberKey = "GET /channels/{channel_id}/thread-members/{user_id}";
    private const string ListKey = "GET /channels/{channel_id}/thread-members";
    private const string ModifyKey = "PATCH /channels/{channel_id}";
    private const string ActiveKey = "GET /guilds/{guild_id}/threads/active";
    private const string PublicArchivedKey = "GET /channels/{channel_id}/threads/archived/public";
    private const string PrivateArchivedKey = "GET /channels/{channel_id}/threads/archived/private";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(CreateKey)]
    [InlineData(ChannelType.PublicGuildThread)]
    [InlineData(ChannelType.PrivateGuildThread)]
    public async Task CreateGuildThreadAsync_Thread_Returns201AndConformsToTheContract(ChannelType type)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var thread = await rest.CreateGuildThreadAsync(
            general.Id,
            new GuildThreadProperties("t") { ChannelType = type },
            cancellationToken: Ct
        );

        ContractAssert.Conforms(discord, CreateKey);
        await rest.GetChannelAsync(thread.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
        await rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}");
    }

    [Fact]
    [Parity(ModifyKey)]
    public async Task ModifyGuildChannelAsync_ForumAndPost_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var forum = guild.ForumChannel("support");
        var tag = forum.Tag("bug", moderated: true);
        var post = forum.Post("t", "body", alice, options: new() { AppliedTagIds = [tag] });
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(
            forum.Id,
            options => options.DefaultReactionEmoji = EmojiProperties.Standard("👍"),
            cancellationToken: Ct
        );
        ContractAssert.Conforms(discord, ModifyKey);
        await rest.ModifyGuildChannelAsync(post.Id, options => options.Flags = ChannelFlags.Pinned, cancellationToken: Ct);
        ContractAssert.Conforms(discord, ModifyKey);
        await rest.GetChannelAsync(forum.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    public async Task CreateGuildThreadAsync_FromAMessage_ConformsWithTheMessagesThatShowIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var origin = general.Message("look", alice);
        general.Message("later", alice);
        using var rest = discord.CreateRestClient();

        var thread = await rest.CreateGuildThreadAsync(
            general.Id,
            origin,
            new GuildThreadFromMessageProperties("t"),
            cancellationToken: Ct
        );
        ContractAssert.Conforms(discord, CreateFromMessageKey);

        // The THREAD_CREATED message of the parent and the message with its thread, then the starter message of the thread.
        foreach (var channelId in new[] { general.Id, thread.Id })
        {
            await foreach (var _ in rest.GetMessagesAsync(channelId).WithCancellation(Ct)) { }

            ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages");
        }

        await rest.GetMessageAsync(thread.Id, origin, cancellationToken: Ct);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    [Parity("160004")]
    public async Task CreateGuildThreadAsync_Twice_Returns160004WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var origin = general.Message("look", guild.Member("alice"));
        general.ThreadFromMessage(origin, "once", guild.Member("bob"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildThreadAsync(general.Id, origin, new GuildThreadFromMessageProperties("t"), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 160004), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, CreateFromMessageKey);
    }

    [Theory]
    [Parity(JoinKey)]
    [Parity(LeaveKey)]
    [Parity(AddKey)]
    [Parity(RemoveKey)]
    [Parity(GetMemberKey)]
    [Parity(ListKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuildThreadUsers_EveryRoute_ConformsToTheContract(bool withMember)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("t", alice);
        using var rest = discord.CreateRestClient();

        await rest.JoinGuildThreadAsync(thread.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, JoinKey);
        await rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        ContractAssert.Conforms(discord, AddKey);
        await rest.GetGuildThreadUserAsync(thread.Id, bob, withMember, cancellationToken: Ct);
        ContractAssert.Conforms(discord, GetMemberKey);
        await foreach (var _ in rest.GetGuildThreadUsersAsync(thread.Id, new() { WithGuildUsers = withMember }).WithCancellation(Ct)) { }

        ContractAssert.Conforms(discord, ListKey);
        await rest.DeleteGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        ContractAssert.Conforms(discord, RemoveKey);
        await rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, LeaveKey);

        // The system messages of the addition and of the removal.
        await foreach (var _ in rest.GetMessagesAsync(thread.Id).WithCancellation(Ct)) { }

        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages");
    }

    [Theory]
    [Parity(ModifyKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyGuildChannelAsync_Thread_ConformsToTheContract(bool isPrivate)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var thread = isPrivate ? general.PrivateThread("t", alice) : general.Thread("t", alice);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(
            thread.Id,
            options => options.WithName("renamed").WithArchived(true).WithLocked(true),
            cancellationToken: Ct
        );

        ContractAssert.Conforms(discord, ModifyKey);
    }

    [Theory]
    [Parity(ActiveKey)]
    [Parity(PublicArchivedKey)]
    [Parity(PrivateArchivedKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuildThreadLists_EveryRoute_ConformsToTheContract(bool joined)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var open = general.Thread("open", alice);
        var closed = general.PrivateThread("closed", alice);
        using var rest = discord.CreateRestClient();
        if (joined)
        {
            await rest.JoinGuildThreadAsync(open.Id, cancellationToken: Ct);
            await rest.JoinGuildThreadAsync(closed.Id, cancellationToken: Ct);
        }

        await rest.ModifyGuildChannelAsync(closed.Id, options => options.Archived = true, cancellationToken: Ct);

        await rest.GetActiveGuildThreadsAsync(guild.Id, cancellationToken: Ct);
        ContractAssert.Conforms(discord, ActiveKey);
        await foreach (var _ in rest.GetPrivateArchivedGuildThreadsAsync(general.Id).WithCancellation(Ct)) { }

        ContractAssert.Conforms(discord, PrivateArchivedKey);
        await rest.ModifyGuildChannelAsync(open.Id, options => options.Archived = true, cancellationToken: Ct);
        await foreach (var _ in rest.GetPublicArchivedGuildThreadsAsync(general.Id).WithCancellation(Ct)) { }

        ContractAssert.Conforms(discord, PublicArchivedKey);
    }
}
