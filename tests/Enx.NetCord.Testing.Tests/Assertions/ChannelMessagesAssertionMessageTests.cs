using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>What the failure message of the assertions on a <see cref="ChannelMessages"/> says (M5-ERGO-01B).</summary>
public sealed class ChannelMessagesAssertionMessageTests
{
    private const string NothingNote = "Nothing the bot wrote is in this channel.";
    private const string DeferNote = "A deferred response is still loading";
    private const string SnapshotNote = "The assertion reads this snapshot only";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Failure(Action assertion) => Assert.Throws<FakeDiscordAssertionException>(assertion).Message;

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task Message_DescribesTheSentenceTheMessagesAndTheirMarks()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var command = general.Message("!roll", alice);
        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "You rolled 3",
                Embeds = [new EmbedProperties { Title = "d6" }],
                MessageReference = MessageReferenceProperties.Reply(command),
            },
            cancellationToken: Ct
        );
        var edited = await rest.SendMessageAsync(general.Id, "before", cancellationToken: Ct);
        await rest.ModifyMessageAsync(general.Id, edited.Id, o => o.Content = "after", cancellationToken: Ct);

        var messages = discord.Messages.In(general.Id);
        var message = Failure(() => messages.ShouldHaveSentOnce(m => m.Content == "after" || m.Content == "You rolled 3"));

        Assert.StartsWith(
            $"Expected the bot to have sent exactly one message in channel {general.Id} where m => m.Content == \"after\" || m.Content == \"You rolled 3\", but found 2.\n",
            message
        );
        Assert.Contains("\nMessages of the bot (2; * = match):\n", message);
        Assert.Contains($"\n* #2 {reply.Id} reply to {command}  You rolled 3; embeds: 1\n", message);
        Assert.Contains($"\n* #3 {edited.Id} [edited]  after\n", message);
        Assert.Contains($"\nOther messages (1):\n  #1 {command} by alice ({alice})  !roll\n", message);
        Assert.EndsWith("\nRefused requests: none", message);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task Message_WebhookAndInteraction_OnlyAnIncomingWebhookIsNamed()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "from the webhook" },
            cancellationToken: Ct
        );
        await discord
            .Interactions.SlashCommand("ping", guild.Member("alice"), general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);

        var message = Failure(() => discord.Messages.In(general.Id).ShouldNotHaveSent());

        Assert.Contains($" by webhook hook ({webhook.Id})  from the webhook", message);
        Assert.Single(message.Split("by webhook").Skip(1));
        Assert.DoesNotContain(SnapshotNote, message);
        Assert.DoesNotContain(NothingNote, message);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task Message_EmptyChannel_WritesTheSectionsAndTheNothingNote()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var message = Failure(() => discord.Messages.In(general.Id).ShouldHaveSent());

        Assert.Contains("\nMessages of the bot: none\nOther messages: none\nRefused requests: none\n\n", message);
        Assert.Contains(NothingNote, message);
        Assert.Contains(SnapshotNote, message);
        Assert.DoesNotContain(DeferNote, message);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task Message_DeferredResponse_ReplacesTheNothingNote()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        await discord
            .Interactions.SlashCommand("ping", guild.Member("alice"), general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct), cancellationToken: Ct);

        var message = Failure(() => discord.Messages.In(general.Id).ShouldHaveSentOnce());

        Assert.Contains(" [loading]  (no content)", message);
        Assert.Contains(DeferNote, message);
        Assert.Contains(SnapshotNote, message);
        Assert.DoesNotContain(NothingNote, message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("harness:channel-messages")]
    public async Task Message_RefusedRequest_IsListedWithItsBody(bool rateLimited)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test", botPermissions: default);
        var general = guild.TextChannel("general");
        if (rateLimited)
        {
            using var interception = discord.Rest.Intercept("POST /channels/{channel_id}/messages", RestEffect.RateLimited(1));
            var once = new RestRequestProperties { RateLimitHandling = RestRateLimitHandling.NoRetry };
            await Assert.ThrowsAsync<RestRateLimitedException>(() =>
                rest.SendMessageAsync(general.Id, "limited", once, cancellationToken: Ct)
            );
        }
        else
        {
            general.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
            await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(general.Id, "refused", cancellationToken: Ct));
        }

        var message = Failure(() => discord.Messages.In(general.Id).ShouldHaveSent(m => m.Content == "something else"));

        var status = rateLimited ? "429" : "403 (50013)";
        Assert.Contains($"\nRefused requests (1):\n  #1 POST /channels/{general.Id}/messages -> {status}  {{", message);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task Message_LongSections_KeepTheLastTenLines()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        for (var i = 1; i <= 12; i++)
        {
            general.Message($"other {i:00}", alice);
            await rest.SendMessageAsync(general.Id, $"bot {i:00}", cancellationToken: Ct);
        }

        var message = Failure(() => discord.Messages.In(general.Id).ShouldNotHaveSent());

        Assert.Contains("\nMessages of the bot (12; * = match):\n  … and 2 earlier\n* #6 ", message);
        Assert.Contains("\nOther messages (12):\n  … and 2 earlier\n  #5 ", message);
        Assert.DoesNotContain("bot 02", message);
        Assert.Contains("bot 12", message);
        Assert.DoesNotContain("other 02", message);
        Assert.Contains("other 12", message);
    }
}
