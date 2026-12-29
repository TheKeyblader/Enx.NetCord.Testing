using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>
/// The permissions of threads (ADR 0020, § 4): those of the parent, <c>SEND_MESSAGES_IN_THREADS</c> in place of <c>SEND_MESSAGES</c>, and who
/// sees a private thread.
/// </summary>
public sealed class ThreadPermissionTests
{
    [Fact]
    [Parity(CreateKey)]
    [Parity("50013")]
    public async Task CreateGuildThread_Public_TakesCreatePublicThreads()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter & ~Permissions.CreatePublicThreads);
        f.Grant(Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.CreatePrivateThreads);
        var origin = f.General.Message("look", f.Alice);

        await Missing(() => f.CreateThreadAsync());
        await Missing(() => f.CreateThreadFromMessageAsync(origin));

        f.Grant(PublicWriter);
        await f.CreateThreadFromMessageAsync(origin);
        await f.CreateThreadAsync();
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50013")]
    public async Task CreateGuildThread_Private_TakesCreatePrivateThreads()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter);

        await Missing(() => f.CreateThreadAsync(type: ChannelType.PrivateGuildThread));
        await Missing(() => f.CreateThreadAsync(type: null));

        f.Grant(Permissions.ViewChannel | Permissions.CreatePrivateThreads);
        await f.CreateThreadAsync(type: ChannelType.PrivateGuildThread);
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50001")]
    public async Task CreateGuildThread_InAChannelTheBotDoesNotSee_Returns50001()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);

        await NoAccess(() => f.CreateThreadAsync());
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50013")]
    public async Task CreateGuildThread_CreatePublicThreadsDeniedByAnOverwriteOfTheParent_Returns50013()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.CreatePublicThreads);

        await Missing(() => f.CreateThreadAsync());
    }

    [Fact]
    [Parity(SendKey)]
    [Parity("50013")]
    public async Task SendMessage_InAThread_TakesSendMessagesInThreadsAndNotSendMessages()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter);
        var thread = f.General.Thread("topic", f.Alice);

        await f.SendAsync(thread.Id);

        f.Grant((PublicWriter & ~Permissions.SendMessagesInThreads) | Permissions.SendMessages);
        await Missing(() => f.SendAsync(thread.Id));
        await f.SendAsync(f.General.Id);
    }

    [Fact]
    [Parity(SendKey)]
    [Parity("50013")]
    public async Task SendMessage_InAThread_ReadsTheOverwritesOfTheParent()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter);
        var thread = f.General.Thread("topic", f.Alice);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessagesInThreads);

        await Missing(() => f.SendAsync(thread.Id));

        f.General.SetPermissionOverwrite(f.Guild.Id, allow: Permissions.SendMessagesInThreads);
        await f.SendAsync(thread.Id);
    }

    [Fact]
    [Parity(GetKey)]
    [Parity(SendKey)]
    [Parity("50001")]
    public async Task Thread_OfAChannelTheBotDoesNotSee_Returns50001()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter);
        var thread = f.General.Thread("topic", f.Alice);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);

        await NoAccess(() => f.GetThreadAsync(thread.Id));
        await NoAccess(() => f.SendAsync(thread.Id));
    }

    [Fact]
    [Parity(GetKey)]
    [Parity(SendKey)]
    [Parity("50001")]
    public async Task PrivateThread_IsSeenByItsMembersAndByWhoeverManagesThreads()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.CreatePrivateThreads);
        var others = f.General.PrivateThread("staff", f.Alice);
        var own = await f.CreateThreadAsync("mine", ChannelType.PrivateGuildThread);

        await NoAccess(() => f.GetThreadAsync(others.Id));
        await NoAccess(() => f.SendAsync(others.Id));
        await f.SendAsync(own.Id);

        f.Grant(PublicWriter | Permissions.ManageThreads);
        Assert.Equal("staff", (await f.GetThreadAsync(others.Id)).Name);
        await f.SendAsync(others.Id);
    }

    [Fact]
    [Parity(DeleteKey)]
    [Parity("50013")]
    public async Task DeleteChannel_Thread_TakesManageThreadsEvenForItsOwner()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.ManageChannels);
        var thread = await f.CreateThreadAsync();

        await Missing(() => f.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct));

        f.Grant(PublicWriter | Permissions.ManageThreads);
        await f.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => f.GetThreadAsync(thread.Id));
    }

    [Fact]
    [Parity(SendKey)]
    [Parity("50013")]
    public async Task SendMessage_InAThread_ImplicitPermissionsFollowSendMessagesInThreads()
    {
        // Attachments and embeds are implied by the permission to send: in a thread, the one of threads (T33).
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.AttachFiles);
        var thread = f.General.Thread("topic", f.Alice);

        var message = await f.Rest.SendMessageAsync(
            thread.Id,
            new MessageProperties { Attachments = [new AttachmentProperties("a.txt", new MemoryStream([1]))] },
            cancellationToken: Ct
        );

        Assert.Single(message.Attachments);
    }

    // The role says the opposite of the overwrite of the parent, so that only the parent gives the expected answer.
    [Theory]
    [Parity(SendKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMessage_InAThread_MentionsAndTtsFollowTheOverwritesOfTheParent(bool allowed)
    {
        const Permissions Filtered = Permissions.MentionEveryone | Permissions.SendTtsMessages;
        await using var f = ThreadTestContext.CreatePlain(allowed ? PublicWriter : PublicWriter | Filtered);
        var thread = f.General.Thread("topic", f.Alice);
        f.General.SetPermissionOverwrite(f.Guild.Id, allow: allowed ? Filtered : 0, deny: allowed ? 0 : Filtered);

        var message = await f.Rest.SendMessageAsync(
            thread.Id,
            new MessageProperties { Content = "@everyone", Tts = true },
            cancellationToken: Ct
        );

        Assert.Equal(allowed, message.MentionEveryone);
        Assert.Equal(allowed, message.IsTts);
    }

    [Fact]
    [Parity(SendKey)]
    public async Task SendMessage_InAThreadByTheAdministratorBot_IsNotJudged()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.PrivateThread("staff", f.Alice);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel | Permissions.SendMessagesInThreads);

        await f.SendAsync(thread.Id);
    }
}
