using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Polls.PollTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Polls;

/// <summary>
/// Nothing ends a poll on a timer, yet nothing may show it open once it is due (ADR 0021, § 6): one test per row of the table "where the
/// pass runs" (<c>docs/technical/state.md</c>). Each one advances the clock and runs that operation only. The events of an expiry are
/// hypotheses, to confirm with UR-233.
/// </summary>
public sealed class PollExpiryTests
{
    private const string MessageKey = "GET /channels/{channel_id}/messages/{message_id}";

    private static readonly string[] EndEvents = ["MESSAGE_UPDATE", "MESSAGE_CREATE"];

    [Fact]
    [Parity(MessageKey)]
    public async Task ChannelOperation_Read_ShowsTheDuePollEndedWithItsExpiryUnchanged()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        f.Clock.Advance(TimeSpan.FromDays(3));

        var read = await f.GetAsync(sent.Id);

        Assert.True(read.Poll!.Results!.IsFinalized);
        Assert.Equal(Start.AddHours(1), read.Poll.ExpiresAt);
        Assert.Equal(MessageType.PollResult, (await f.MessagesAsync())[0].Type);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task ChannelOperation_Send_ComesAfterTheResultMessage()
    {
        await using var f = PollTestContext.Create();
        var poll = await f.SendPollAsync();
        f.Expire();

        var sent = await f.Rest.SendMessageAsync(f.General.Id, "later", cancellationToken: Ct);

        var messages = await f.MessagesAsync();
        Assert.Equal([sent.Id, messages[1].Id, poll.Id], messages.Select(message => message.Id));
        Assert.Equal(MessageType.PollResult, messages[1].Type);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannel_DuePoll_EndsItBeforeTheDeletion()
    {
        await using var f = PollTestContext.Create();
        await f.SendPollAsync();
        await f.ConnectAsync();
        var mark = f.Mark();
        f.Expire();

        await f.Rest.DeleteChannelAsync(f.General.Id, cancellationToken: Ct);

        Assert.Equal([.. EndEvents, "CHANNEL_DELETE"], await f.EventsSinceAsync(mark));
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/recipients/{user_id}")]
    public async Task RemoveGroupDmRecipient_DuePoll_EndsIt()
    {
        await using var f = PollTestContext.Create();
        var group = f.Discord.Seed.GroupDMChannel([f.Alice, f.Bob]);
        var poll = group.Message("", f.Alice, options: new() { Poll = Poll() });
        await f.ConnectAsync();
        var mark = f.Mark();
        f.Expire();

        await f.Rest.GroupDMChannelDeleteUserAsync(group.Id, f.Bob, cancellationToken: Ct);

        Assert.Equal(EndEvents, (await f.EventsSinceAsync(mark)).Take(2));
        Assert.True((await f.GetAsync(poll, group.Id)).Poll!.Results!.IsFinalized);
    }

    [Theory]
    [Parity("GET /guilds/{guild_id}/threads/active")]
    [Parity("GET /channels/{channel_id}/threads/archived/public")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreadLists_DuePoll_ShowTheResultAsTheLastMessageOfTheThread(bool archived)
    {
        await using var f = PollTestContext.Create();
        var thread = f.General.Thread("talk", f.Alice);
        var poll = thread.Message("", f.Alice, options: new() { Poll = Poll() });
        if (archived)
        {
            thread.Archive();
        }

        f.Expire();

        var threads = new List<GuildThread>();
        if (archived)
        {
            await foreach (var listed in f.Rest.GetPublicArchivedGuildThreadsAsync(f.General.Id).WithCancellation(Ct))
            {
                threads.Add(listed);
            }
        }
        else
        {
            threads.AddRange(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct));
        }

        Assert.True(Assert.Single(threads).LastMessageId > poll);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task InteractionGuild_DuePoll_ShowsTheResultAsTheLastMessage()
    {
        await using var f = PollTestContext.Create();
        var poll = await f.SendPollAsync();
        f.Expire();

        var projected = f.Discord.State.ProjectInteractionGuild(f.Guild.Id)!;

        Assert.True(projected.Channels.Single(channel => channel.Id == f.General.Id).LastMessageId > poll.Id);
    }

    [Fact]
    [Parity("interaction:3")]
    public async Task Interaction_ClickOnTheMessageOfADuePoll_ShowsItEnded()
    {
        await using var f = PollTestContext.Create();
        var message = f.General.Message(
            "",
            f.BotId,
            options: new() { Poll = Poll(), Components = [new ActionRowProperties([new ButtonProperties("a", "A", ButtonStyle.Primary)])] }
        );
        f.Expire();
        bool? finalized = null;

        await f
            .Discord.Interactions.Button("a", f.Alice, message)
            .ExecuteAsync(
                interaction =>
                {
                    finalized = ((global::NetCord.ButtonInteraction)interaction).Message.Poll!.Results!.IsFinalized;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.True(finalized);
    }

    [Fact]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    public async Task WebhookMessage_DuePoll_IsShownEnded()
    {
        await using var f = PollTestContext.Create();
        var webhook = await f.Rest.CreateWebhookAsync(f.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await f.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token!,
            new WebhookMessageProperties { Poll = Poll() },
            wait: true,
            cancellationToken: Ct
        );
        f.Expire();

        var read = await f.Rest.GetWebhookMessageAsync(webhook.Id, webhook.Token!, sent!.Id, cancellationToken: Ct);

        Assert.True(read.Poll!.Results!.IsFinalized);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    public async Task GuildChannels_DuePoll_ShowTheResultAsTheLastMessage()
    {
        await using var f = PollTestContext.Create();
        var poll = await f.SendPollAsync();
        f.Expire();

        var channels = await f.Rest.GetGuildChannelsAsync(f.Guild.Id, cancellationToken: Ct);

        var general = Assert.IsAssignableFrom<TextGuildChannel>(channels.Single(channel => channel.Id == f.General.Id));
        Assert.True(general.LastMessageId > poll.Id);
    }

    // The result is created by the pass of the ban, with the ID of its instant: the deletion of recent messages sees it.
    [Theory]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [InlineData(false, 3600, 0)]
    [InlineData(false, 0, 1)]
    [InlineData(true, 3600, 0)]
    [InlineData(true, 0, 1)]
    public async Task Ban_DuePollOfTheBannedUser_PurgesItsResultWithTheRecentMessages(bool bulk, int deleteSeconds, int results)
    {
        await using var f = PollTestContext.Create();
        f.General.Message("", f.Alice, options: new() { Poll = Poll() });
        f.Expire();

        if (bulk)
        {
            await f.Rest.BanGuildUsersAsync(f.Guild.Id, [f.Alice], deleteSeconds, cancellationToken: Ct);
        }
        else
        {
            await f.Rest.BanGuildUserAsync(f.Guild.Id, f.Alice, deleteSeconds, cancellationToken: Ct);
        }

        Assert.Equal(results, (await f.MessagesAsync()).Count(message => message.Type == MessageType.PollResult));
    }

    [Theory]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("GUILD_DELETE")]
    [InlineData("leave")]
    [InlineData("remove")]
    public async Task BotLeavingTheGuild_DuePoll_IsEndedBeforeTheGuildIsDeleted(string way)
    {
        await using var f = PollTestContext.Create();
        await f.SendPollAsync();
        await f.ConnectAsync();
        var mark = f.Mark();
        f.Expire();

        switch (way)
        {
            case "leave":
                await f.Rest.LeaveGuildAsync(f.Guild.Id, cancellationToken: Ct);
                break;
            default:
                f.Guild.RemoveMember(f.BotId);
                break;
        }

        var events = await f.EventsSinceAsync(mark);
        Assert.True(events.IndexOf("MESSAGE_CREATE") >= 0);
        Assert.True(events.IndexOf("MESSAGE_CREATE") < events.IndexOf("GUILD_DELETE"));
    }

    // The bot loses the view of the channel after the expiry: the end is published first, on what the bot saw until then.
    [Theory]
    [Parity("MESSAGE_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    [InlineData("role")]
    [InlineData("overwrite")]
    public async Task BotViewChange_DuePoll_IsEndedBeforeTheBotStopsSeeingTheChannel(string way)
    {
        await using var f = PollTestContext.Create(botPermissions: 0);
        f.General.Message("", f.Alice, options: new() { Poll = Poll() });
        await f.ConnectAsync();
        var mark = f.Mark();
        f.Expire();

        if (way == "role")
        {
            f.Guild.SetRolePermissions(f.Guild.Id, 0);
        }
        else
        {
            f.General.SetPermissionOverwrite(f.BotId, deny: Permissions.ViewChannel);
        }

        var events = await f.EventsSinceAsync(mark);
        Assert.Equal(EndEvents, events.Take(2));
        Assert.Contains(events.Skip(2), name => name is "CHANNEL_UPDATE" or "CHANNEL_DELETE" or "GUILD_ROLE_UPDATE");
        Assert.Equal(1, events.Count(name => name == "MESSAGE_CREATE"));
    }

    [Fact]
    [Parity("GUILD_CREATE")]
    public async Task BotJoiningTheGuild_DuePoll_IsShownEndedWithoutAnEventBefore()
    {
        await using var f = PollTestContext.Create();
        var elsewhere = f.Discord.Seed.Guild("Elsewhere", withBot: false);
        var channel = elsewhere.TextChannel("general");
        var poll = channel.Message("", elsewhere.Member("carol"), options: new() { Poll = Poll() });
        await f.ConnectAsync();
        var mark = f.Mark();
        f.Expire();

        elsewhere.Member(f.BotId);

        var events = await f.EventsSinceAsync(mark);
        Assert.Equal("GUILD_CREATE", events[0]);
        Assert.DoesNotContain("MESSAGE_UPDATE", events);
        Assert.DoesNotContain("MESSAGE_CREATE", events);
        Assert.True((await f.GetAsync(poll, channel.Id)).Poll!.Results!.IsFinalized);
    }

    [Fact]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    public async Task ExecuteWebhook_DuePoll_ComesAfterTheResultMessage()
    {
        await using var f = PollTestContext.Create();
        var webhook = await f.Rest.CreateWebhookAsync(f.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await f.SendPollAsync();
        await f.ConnectAsync();
        var mark = f.Mark();
        f.Expire();

        await f.Rest.ExecuteWebhookAsync(webhook.Id, webhook.Token!, new() { Content = "later" }, wait: true, cancellationToken: Ct);

        Assert.Equal([.. EndEvents, "MESSAGE_CREATE"], await f.EventsSinceAsync(mark));
    }

    [Fact]
    [Parity("GUILD_CREATE")]
    public async Task NewSession_DuePoll_IsAlreadyEndedInTheProjection()
    {
        await using var f = PollTestContext.Create();
        var poll = await f.SendPollAsync();
        f.Expire();

        await f.ConnectAsync();

        var guild = f.Discord.Recorded.GatewayFrames.Single(frame => frame.EventName == "GUILD_CREATE").Data!.Value;
        var general = guild.GetProperty("channels").EnumerateArray().Single(c => c.GetProperty("id").GetString() == $"{f.General.Id}");
        Assert.True(ulong.Parse(general.GetProperty("last_message_id").GetString()!) > poll.Id);
        Assert.DoesNotContain(f.Discord.Recorded.GatewayFrames, frame => frame.EventName is "MESSAGE_UPDATE" or "MESSAGE_CREATE");
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    public async Task OpenDm_DuePoll_ReportsTheResultAsTheLastMessage()
    {
        await using var f = PollTestContext.Create();
        var channel = await f.Rest.GetDMChannelAsync(f.Alice, cancellationToken: Ct);
        var poll = await f.SendPollAsync(channel.Id);
        f.Expire();

        var again = await f.Rest.GetDMChannelAsync(f.Alice, cancellationToken: Ct);

        Assert.True(again.LastMessageId > poll.Id);
    }

    [Fact]
    [Parity("MESSAGE_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task SetFeatures_DuePoll_PublishesTheEnd()
    {
        await using var f = PollTestContext.Create();
        await f.SendPollAsync();
        await f.ConnectAsync();
        var mark = f.Mark();
        f.Expire();

        f.Guild.SetFeatures(["COMMUNITY"]);

        Assert.Equal(EndEvents, (await f.EventsSinceAsync(mark)).Take(2));
    }

    // A poll that is not due, and a fake without a poll, publish nothing.
    [Fact]
    [Parity(MessageKey)]
    public async Task Read_BeforeTheExpiry_EndsNothing()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        f.Clock.Advance(TimeSpan.FromMinutes(59));

        var read = await f.GetAsync(sent.Id);

        Assert.False(read.Poll!.Results!.IsFinalized);
        Assert.Single(await f.MessagesAsync());
    }
}
