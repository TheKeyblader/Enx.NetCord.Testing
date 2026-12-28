using System.Net;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The permissions of the message routes (ADR 0019, § 2), through the real NetCord <see cref="RestClient"/>: what each route always requires,
/// what depends on the body or on the author of the message, and the callers that are not judged.
/// </summary>
public sealed class MessagePermissionTests
{
    private const string CreateKey = "POST /channels/{channel_id}/messages";

    private const Permissions Writer = Permissions.ViewChannel | Permissions.SendMessages;

    private const Permissions Reader = Writer | Permissions.ReadMessageHistory;

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RestMessage> SendAsync(Fixture f, MessageProperties message) =>
        f.Rest.SendMessageAsync(f.General.Id, message, cancellationToken: Ct);

    private static Task<RestMessage> SendAsync(Fixture f, string content = "hello") =>
        SendAsync(f, new MessageProperties { Content = content });

    private static int MessageCount(Fixture f) => f.Discord.State.ListMessages(StateCaller.Fixture, f.General.Id, 100).Value.Length;

    // ----- SEND_MESSAGES -------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(CreateKey)]
    [Parity("50013")]
    public async Task SendMessage_WithoutSendMessages_Returns50013BeforeTheBodyAndWritesNothing()
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.ReadMessageHistory);

        await Missing(() => SendAsync(f));
        await Missing(() => SendAsync(f, new MessageProperties()));

        Assert.Equal(0, MessageCount(f));

        f.Grant(Writer);
        Assert.Equal("hello", (await SendAsync(f)).Content);
    }

    [Theory]
    [Parity(CreateKey)]
    [Parity("50013")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMessage_SendMessagesDeniedByAnOverwrite_SparesTheAdministratorAndTheOwner(bool exemptByOwnership)
    {
        await using var f = Plain(Writer);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);
        await Missing(() => SendAsync(f));

        await using var discord = FakeDiscord.Create();
        var guild = exemptByOwnership
            ? discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0)
            : discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        Assert.Equal("hi", (await rest.SendMessageAsync(general.Id, new() { Content = "hi" }, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task SendMessage_RefusedPermission_DoesNotConsumeAnInterceptRuleNorPublish()
    {
        await using var f = Plain(Permissions.ViewChannel);
        using var rule = f.Discord.Rest.Intercept(CreateKey, RestEffect.Error(HttpStatusCode.InternalServerError));

        await Missing(() => SendAsync(f));

        f.Grant(Writer);
        var exception = await Assert.ThrowsAsync<RestException>(() => SendAsync(f));
        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Equal(0, MessageCount(f));
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task SendMessage_PermissionRemovedDuringADelay_IsJudgedAgainByTheOperation()
    {
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        await using var f = Plain(Writer, new FakeDiscordOptions { TimeProvider = armed });
        using var rule = f.Discord.Rest.Intercept(CreateKey, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var call = Missing(() => SendAsync(f));
        await armed.Armed.WaitAsync(Guard, Ct);
        f.Grant(Permissions.ViewChannel);
        clock.Advance(TimeSpan.FromSeconds(1));
        await call.WaitAsync(Guard, Ct);

        Assert.Equal(0, MessageCount(f));
    }

    // ----- What the body carries -----------------------------------------------------------------------------------------------------

    private static MessageProperties Carrying(string content) =>
        content switch
        {
            "embed" => new() { Embeds = [new EmbedProperties { Title = "news" }] },
            "file" => new() { Attachments = [new AttachmentProperties("pic.png", new MemoryStream([1]))] },
            "poll" => new()
            {
                Poll = new MessagePollProperties(new MessagePollMediaProperties { Text = "q?" }, [new(new() { Text = "yes" })]),
            },
            _ => new()
            {
                Flags = MessageFlags.IsVoiceMessage,
                Attachments = [new AttachmentProperties("voice-message.ogg", new MemoryStream([1]))],
            },
        };

    [Theory]
    [Parity(CreateKey)]
    [Parity("50013")]
    [InlineData("embed", Permissions.EmbedLinks)]
    [InlineData("file", Permissions.AttachFiles)]
    [InlineData("poll", Permissions.SendPolls)]
    [InlineData("voice", Permissions.SendVoiceMessages | Permissions.AttachFiles)]
    public async Task SendMessage_WithoutThePermissionOfItsContent_Returns50013AndWritesNothing(string content, Permissions needed)
    {
        await using var f = Plain(Writer);

        await Missing(() => SendAsync(f, Carrying(content)));
        Assert.Equal(0, MessageCount(f));

        f.Grant(Writer | needed);
        await SendAsync(f, Carrying(content));
        Assert.Equal(1, MessageCount(f));
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50013")]
    [Parity("50173")]
    public async Task SendMessage_VoiceWithAttachFilesButNotSendVoiceMessages_Returns50173AndWritesNothing()
    {
        await using var f = Plain(Writer | Permissions.AttachFiles);

        await AssertRefusedAsync(HttpStatusCode.Forbidden, 50173, () => SendAsync(f, Carrying("voice")));

        // Without ATTACH_FILES, the file is refused first.
        f.Grant(Writer | Permissions.SendVoiceMessages);
        await Missing(() => SendAsync(f, Carrying("voice")));
        Assert.Equal(0, MessageCount(f));

        f.Grant(Writer | Permissions.AttachFiles | Permissions.SendVoiceMessages);
        await SendAsync(f, Carrying("voice"));
        Assert.Equal(1, MessageCount(f));
    }

    [Theory]
    [Parity(CreateKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMessage_Tts_IsKeptOnlyWithSendTtsMessages(bool allowed)
    {
        await using var f = Plain(Reader | (allowed ? Permissions.SendTtsMessages : 0));

        var sent = await SendAsync(f, new MessageProperties { Content = "hello", Tts = true });

        Assert.Equal(allowed, sent.IsTts);
        Assert.Equal(allowed, (await f.Rest.GetMessageAsync(f.General.Id, sent.Id, cancellationToken: Ct)).IsTts);
    }

    // ----- Replies and forwards ------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(CreateKey)]
    [Parity("160002")]
    public async Task SendMessage_ReplyWithoutReadMessageHistory_Returns160002AndWritesNothing()
    {
        await using var f = Plain(Writer);
        var target = f.General.Message("question", f.Discord.ApplicationId);
        MessageProperties Reply() => new() { Content = "answer", MessageReference = MessageReferenceProperties.Reply(target) };

        await AssertRefusedAsync(HttpStatusCode.Forbidden, 160002, () => SendAsync(f, Reply()));
        Assert.Equal(1, MessageCount(f));

        f.Grant(Reader);
        Assert.Equal(target, (await SendAsync(f, Reply())).ReferencedMessage!.Id);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task SendMessage_ReferenceDroppedOrForwarded_NeedsNoReadMessageHistory()
    {
        await using var f = Plain(Writer);
        var target = f.General.Message("question", f.Discord.ApplicationId);

        var dropped = await SendAsync(
            f,
            new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(1, failIfNotExists: false) }
        );
        var forwarded = await SendAsync(
            f,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(f.General.Id, target) }
        );

        Assert.Null(dropped.ReferencedMessage);
        Assert.Equal("question", Assert.Single(forwarded.MessageSnapshots).Message.Content);
    }

    // ----- Reading -------------------------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("GET /channels/{channel_id}/messages")]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task GetMessages_WithoutReadMessageHistory_IsEmpty(bool readsHistory, int expected)
    {
        await using var f = Plain(Permissions.ViewChannel);
        f.General.Message("hello", f.Discord.ApplicationId);
        if (readsHistory)
        {
            f.General.SetPermissionOverwrite(f.Guild.Id, allow: Permissions.ReadMessageHistory);
        }

        Assert.Equal(expected, (await f.Rest.GetMessagesAsync(f.General.Id).ToListAsync(Ct)).Count);
        Assert.Equal(expected, (await f.Rest.GetMessagesAroundAsync(f.General.Id, 1, cancellationToken: Ct)).Count);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("50013")]
    public async Task GetMessage_WithoutReadMessageHistory_Returns50013BeforeTheMessage()
    {
        await using var f = Plain(Writer);
        var message = f.General.Message("hello", f.Discord.ApplicationId);

        await Missing(() => f.Rest.GetMessageAsync(f.General.Id, message, cancellationToken: Ct));
        await Missing(() => f.Rest.GetMessageAsync(f.General.Id, 1, cancellationToken: Ct));

        f.Grant(Reader);
        Assert.Equal("hello", (await f.Rest.GetMessageAsync(f.General.Id, message, cancellationToken: Ct)).Content);
    }

    // ----- Deleting ------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("50013")]
    public async Task DeleteMessage_OfAnotherAuthorWithoutManageMessages_Returns50013AndKeepsIt()
    {
        await using var f = Plain(Reader);
        var theirs = f.General.Message("theirs", f.Guild.Member("alice"));
        var mine = f.General.Message("mine", f.Discord.ApplicationId);

        await f.Rest.DeleteMessageAsync(f.General.Id, mine, cancellationToken: Ct);
        await Missing(() => f.Rest.DeleteMessageAsync(f.General.Id, theirs, cancellationToken: Ct));
        var unknown = await Assert.ThrowsAsync<RestException>(() => f.Rest.DeleteMessageAsync(f.General.Id, 1, cancellationToken: Ct));

        Assert.Equal(10008, unknown.Error!.Code);
        Assert.NotNull(f.Discord.State.FindMessage(f.General.Id, theirs));

        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageMessages);
        await f.Rest.DeleteMessageAsync(f.General.Id, theirs, cancellationToken: Ct);
        Assert.Null(f.Discord.State.FindMessage(f.General.Id, theirs));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("50013")]
    [Parity("50021")]
    public async Task DeleteMessage_SystemMessageOfAnotherAuthor_Returns50013BeforeTheTypeCheck()
    {
        await using var f = Plain(Reader);
        var theirs = f
            .Discord.State.CreateMessage(
                StateCaller.Fixture,
                new CreateMessageInput(f.General.Id, f.Guild.Member("alice"), string.Empty, Type: 21)
            )
            .Value.Id;
        Task Delete() => f.Rest.DeleteMessageAsync(f.General.Id, theirs, cancellationToken: Ct);

        await Missing(Delete);

        f.Grant(Reader | Permissions.ManageMessages);
        await AssertRefusedAsync(HttpStatusCode.Forbidden, 50021, Delete);
        Assert.NotNull(f.Discord.State.FindMessage(f.General.Id, theirs));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    [Parity("50013")]
    public async Task BulkDelete_WithoutManageMessages_Returns50013EvenForItsOwnMessages()
    {
        await using var f = Plain(Reader);
        ulong[] mine = [f.General.Message("a", f.Discord.ApplicationId), f.General.Message("b", f.Discord.ApplicationId)];

        await Missing(() => f.Rest.DeleteMessagesAsync(f.General.Id, mine, cancellationToken: Ct));
        Assert.Equal(2, MessageCount(f));

        f.Grant(Reader | Permissions.ManageMessages);
        await f.Rest.DeleteMessagesAsync(f.General.Id, mine, cancellationToken: Ct);
        Assert.Equal(0, MessageCount(f));
    }

    // ----- Editing -------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("50013")]
    public async Task ModifyMessage_FlagsOfAnotherAuthor_NeedManageMessages()
    {
        await using var f = Plain(Reader);
        var theirs = f.General.Message("https://example.com", f.Guild.Member("alice"));
        Task<RestMessage> Suppress() =>
            f.Rest.ModifyMessageAsync(f.General.Id, theirs, o => o.Flags = MessageFlags.SuppressEmbeds, cancellationToken: Ct);

        await Missing(Suppress);
        Assert.Equal(default, f.Discord.State.FindMessage(f.General.Id, theirs)!.Flags);

        f.Grant(Reader | Permissions.ManageMessages);
        Assert.Equal(MessageFlags.SuppressEmbeds, (await Suppress()).Flags);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("50013")]
    public async Task ModifyMessage_OwnMessage_NeedsOnlyThePermissionOfTheContentItSends()
    {
        // No SEND_MESSAGES: editing what the bot already sent does not send anything (a hypothesis).
        await using var f = Plain(Permissions.ViewChannel | Permissions.ReadMessageHistory);
        var mine = f.General.Message("mine", f.Discord.ApplicationId);
        Task<RestMessage> Modify(Action<MessageOptions> change) =>
            f.Rest.ModifyMessageAsync(f.General.Id, mine, change, cancellationToken: Ct);

        Assert.Equal("edited", (await Modify(o => o.Content = "edited")).Content);
        await Missing(() => Modify(o => o.Embeds = [new EmbedProperties { Title = "news" }]));
        await Missing(() => Modify(o => o.Attachments = [new AttachmentProperties("pic.png", new MemoryStream([1]))]));
        Assert.Empty((await Modify(o => o.Embeds = [])).Embeds);
        Assert.Empty(f.Discord.State.FindMessage(f.General.Id, mine)!.Attachments);

        f.Grant(Reader | Permissions.EmbedLinks | Permissions.AttachFiles);
        Assert.Single((await Modify(o => o.Embeds = [new EmbedProperties { Title = "news" }])).Embeds);
        Assert.Single((await Modify(o => o.Attachments = [new AttachmentProperties("pic.png", new MemoryStream([1]))])).Attachments);
    }

    // ----- Crossposting --------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    [Parity("50013")]
    public async Task Crosspost_NeedsSendMessagesAndManageMessagesForAnotherAuthor()
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.ManageMessages);
        var news = f.Guild.AnnouncementChannel("news");
        var mine = news.Message("mine", f.Discord.ApplicationId);
        var theirs = news.Message("theirs", f.Guild.Member("alice"));
        Task Crosspost(ulong message) => f.Rest.CrosspostMessageAsync(news.Id, message, cancellationToken: Ct);

        await Missing(() => Crosspost(mine));

        f.Grant(Writer);
        await Crosspost(mine);
        await Missing(() => Crosspost(theirs));
        Assert.Equal(default, f.Discord.State.FindMessage(news.Id, theirs)!.Flags);

        f.Grant(Writer | Permissions.ManageMessages);
        await Crosspost(theirs);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    [Parity("50013")]
    [Parity("50001")]
    public async Task Crosspost_OfAnotherAuthorInATextChannel_Returns50013BeforeTheChannelType()
    {
        await using var f = Plain(Writer);
        var theirs = f.General.Message("theirs", f.Guild.Member("alice"));
        Task Crosspost() => f.Rest.CrosspostMessageAsync(f.General.Id, theirs, cancellationToken: Ct);

        await Missing(Crosspost);

        f.Grant(Writer | Permissions.ManageMessages);
        await NoAccess(Crosspost);
    }

    // ----- Who is not judged ---------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(CreateKey)]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task MessageRoutes_InADirectMessage_AskNoPermission()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var theirs = dm.Message("hello", alice);
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            dm.Id,
            new()
            {
                Content = "@everyone",
                Tts = true,
                Embeds = [new EmbedProperties { Title = "news" }],
                MessageReference = MessageReferenceProperties.Reply(theirs),
            },
            cancellationToken: Ct
        );
        await rest.ModifyMessageAsync(dm.Id, theirs, o => o.Flags = MessageFlags.SuppressEmbeds, cancellationToken: Ct);

        Assert.True(sent.IsTts);
        Assert.True(sent.MentionEveryone);
        Assert.Equal(2, (await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct)).Count);
    }
}
