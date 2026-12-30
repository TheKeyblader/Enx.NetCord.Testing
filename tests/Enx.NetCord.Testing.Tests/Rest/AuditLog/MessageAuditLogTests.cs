using System.Globalization;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>The entries of the message and pin routes, actions 72 to 75 (M4-REST-08B, ADR 0023), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class MessageAuditLogTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";
    private const string Delete = "DELETE /channels/{channel_id}/messages/{message_id}";
    private const string BulkDelete = "POST /channels/{channel_id}/messages/bulk-delete";
    private const string Pin = "PUT /channels/{channel_id}/messages/pins/{message_id}";
    private const string Unpin = "DELETE /channels/{channel_id}/messages/pins/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity(Delete)]
    public async Task DeleteMessageAsync_MessageOfAnotherUser_WritesAMessageDeleteAboutItsAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("buy now", alice);
        using var rest = discord.CreateRestClient();

        await rest.DeleteMessageAsync(general.Id, message, Reason("spam"), Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.MessageDelete, discord.ApplicationId, alice, "spam"),
            (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason!)
        );
        Assert.Empty(entry.Changes);
        Assert.Equal((general.Id, 1, null), (entry.Options!.ChannelId!.Value, entry.Options.Count!.Value, entry.Options.MessageId));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Delete)]
    public async Task DeleteMessageAsync_MessageOfAWebhook_WritesAMessageDeleteAboutTheWebhookWhichIsNoUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var message = await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "from a webhook" },
            wait: true,
            cancellationToken: Ct
        );

        await rest.DeleteMessageAsync(general.Id, message!.Id, cancellationToken: Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id), e => e.ActionType == AuditLogEvent.MessageDelete);
        Assert.Equal((discord.ApplicationId, webhook.Id), (entry.UserId!.Value, entry.TargetId!.Value));
        using var body = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/audit-logs", cancellationToken: Ct),
            Ct
        );
        Assert.Equal(
            [discord.ApplicationId.ToString(CultureInfo.InvariantCulture)],
            body.RootElement.GetProperty("users").EnumerateArray().Select(user => user.GetProperty("id").GetString())
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity(Delete)]
    public async Task DeleteMessageAsync_OwnMessageOfTheBot_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var message = await rest.SendMessageAsync(general.Id, "hello", cancellationToken: Ct);

        await rest.DeleteMessageAsync(general.Id, message.Id, Reason("oops"), Ct);

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(Delete)]
    [Parity(Pin)]
    [Parity(Unpin)]
    public async Task MessageGestures_InADirectMessage_WriteNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var theirs = dm.Message("hi", alice);
        using var rest = discord.CreateRestClient();
        var own = await rest.SendMessageAsync(dm.Id, "hello", cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.PinMessageAsync(dm.Id, theirs, cancellationToken: Ct);
        await rest.UnpinMessageAsync(dm.Id, theirs, cancellationToken: Ct);
        await rest.DeleteMessageAsync(dm.Id, own.Id, cancellationToken: Ct);

        var facts = Drain(subscription);
        Assert.Single(facts.OfType<MessageDeleted>());
        Assert.Equal(2, facts.OfType<ChannelPinsUpdated>().Count());
        Assert.Empty(facts.OfType<AuditLogEntryCreated>());
    }

    [Fact]
    [Parity(Route)]
    [Parity(Delete)]
    public async Task DeleteMessageAsync_InAThread_NamesTheThreadInItsOptions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").Thread("topic", ownerId: alice);
        var message = thread.Message("in the thread", alice);
        using var rest = discord.CreateRestClient();

        await rest.DeleteMessageAsync(thread.Id, message, cancellationToken: Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((thread.Id, alice), (entry.Options!.ChannelId!.Value, entry.TargetId!.Value));
    }

    [Fact]
    [Parity(Route)]
    [Parity(BulkDelete)]
    public async Task DeleteMessagesAsync_SeveralMessages_WritesOneEntryAboutTheChannelWithTheirCount()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = general.Message("one", alice);
        var second = general.Message("two", alice);
        using var rest = discord.CreateRestClient();
        var unknown = IdAt(VirtualTimeProvider.DefaultNow, 999);

        await rest.DeleteMessagesAsync(general.Id, [unknown, unknown - 1], cancellationToken: Ct); // nothing is deleted
        await rest.DeleteMessagesAsync(general.Id, [first, second, unknown], Reason("raid"), Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.MessageBulkDelete, discord.ApplicationId, general.Id, "raid"),
            (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason!)
        );
        Assert.Empty(entry.Changes);
        Assert.Equal((null, 2, null), (entry.Options!.ChannelId, entry.Options.Count!.Value, entry.Options.MessageId));
        Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Pin)]
    [Parity(Unpin)]
    public async Task PinAndUnpinMessageAsync_EachChange_WritesAnEntryAboutTheAuthorOfTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("rules", alice);
        using var rest = discord.CreateRestClient();

        await rest.PinMessageAsync(general.Id, message, Reason("keep"), Ct);
        await rest.PinMessageAsync(general.Id, message, cancellationToken: Ct); // already pinned
        await rest.UnpinMessageAsync(general.Id, message, Reason("drop"), Ct);
        await rest.UnpinMessageAsync(general.Id, message, cancellationToken: Ct); // not pinned

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [(AuditLogEvent.MessagePin, alice, "keep"), (AuditLogEvent.MessageUnpin, alice, "drop")],
            entries.Select(entry => (entry.ActionType, entry.TargetId!.Value, entry.Reason!))
        );
        Assert.All(entries, entry =>
        {
            Assert.Equal(discord.ApplicationId, entry.UserId!.Value);
            Assert.Empty(entry.Changes);
            Assert.Equal(
                (general.Id, message, null),
                (entry.Options!.ChannelId!.Value, entry.Options.MessageId!.Value, entry.Options.Count)
            );
        });
    }

    [Theory]
    [InlineData("delete", 0)]
    [InlineData("bulk", 0)]
    [InlineData("pin", 0)] // the ID of the system message
    [InlineData("pin", 1)] // the ID of the entry
    [InlineData("unpin", 0)]
    public async Task MessageWrites_IdGeneratorFails_WriteNothing(string operation, int allowedIds)
    {
        var ids = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at => allowed-- > 0 ? ids.Next(at) : throw new InvalidOperationException("No more IDs."));
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = general.Message("one", alice);
        var second = general.Message("two", alice);
        var pinned = general.Message("pinned", alice);
        using var rest = discord.CreateRestClient();
        await rest.PinMessageAsync(general.Id, pinned, cancellationToken: Ct);
        var lastMessageId = discord.State.FindChannel(general.Id)!.LastMessageId;
        using var subscription = discord.State.SubscribeGateway();

        allowed = allowedIds;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            operation switch
            {
                "delete" => rest.DeleteMessageAsync(general.Id, first, cancellationToken: Ct),
                "bulk" => rest.DeleteMessagesAsync(general.Id, [first, second], cancellationToken: Ct),
                "pin" => rest.PinMessageAsync(general.Id, first, cancellationToken: Ct),
                _ => rest.UnpinMessageAsync(general.Id, pinned, cancellationToken: Ct),
            }
        );

        Assert.Equal("No more IDs.", exception.Message);
        Assert.False(discord.State.FindMessage(general.Id, first)!.Pinned);
        Assert.True(discord.State.FindMessage(general.Id, pinned)!.Pinned);
        Assert.NotNull(discord.State.FindMessage(general.Id, second));
        Assert.Equal(lastMessageId, discord.State.FindChannel(general.Id)!.LastMessageId);
        Assert.Empty(Drain(subscription));
    }
}
